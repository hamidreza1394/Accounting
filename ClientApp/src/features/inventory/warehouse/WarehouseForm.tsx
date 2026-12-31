import { useCallback, useContext, useEffect, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { StaleChanges } from '../storage/StaleChanges';
import type { CenterStatus } from '../storage/api';
import { DiscardDialog } from '../storage/DiscardDialog';
import { formatDate, formatDateTime } from '@/lib/format';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { contextChangedMessage, newUploadId, statusLabel, type HistoryEntry } from '../storage/api';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { copiedName, fa, reassignedCode, statusChoices } from '../storage/formModel';
import { RelatedGoods, warehouseRole } from '../goods/RelatedGoods';
import { GridTable, TabList } from '../storage/formParts';
import { OpenPicker } from '../storage/OpenPicker';
import { statusActions, Toolbar } from '../storage/Toolbar';
import { LockBar, useSectionLock } from '../storage/sectionLock';
import { ChatTab, FilesTab, NotesTab, type HistoryState, type PendingFile } from '../storage/FormTabs';
import { PrintDialog } from '../../print/PrintDialog';
import { warehousesPrint } from './print';
import {
  addWarehouseType,
  deleteWarehouse,
  loadWarehouse,
  loadWarehouseHistory,
  copyOfWarehouse,
  loadWarehouseOptions,
  loadWarehouses,
  removeWarehouseAttachment,
  saveWarehouse,
  uploadWarehouseAttachment,
  warehouseAttachmentUrl,
  warehouseErrors,
  warehousesRoute,
  type NegativeStock,
  type StockControl,
  type WarehouseDetail,
  type WarehouseDraft,
  type WarehouseItem,
  type WarehouseOptions,
} from './api';
import { BulkAddDialog } from './BulkAddDialog';
import { negativeStockLabel, stockControlLabel } from './print';
import { useFormTab, type WarehouseTabId } from './formTab';
import { ItemsTab } from './ItemsTab';
import { MainTab } from './MainTab';
import { useShortcuts } from '../storage/shortcuts';
import '../storage/storage.css';

export type WarehouseFormProps = {
  /** Null for a new warehouse. */
  warehouseId: string | null;
  /** Fiscal period the page header shows; a form that would write to another one refuses to open. */
  periodId?: string;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
const maxAttachmentBytes = 5 * 1024 * 1024;
const maxAttachments = 20;

export function blankWarehouse(code: string): WarehouseDraft {
  return {
    code,
    name: '',
    status: 'active',
    statusReason: '',
    type: 'product',
    storageCenterId: null,
    gln: '',
    externalCode: '',
    startDate: '',
    stockControl: 'follow',
    negativeStock: 'follow',
    sellable: true,
    tafsiliCode: '',
    tafsiliTitle: '',
    items: [],
    notes: [],
    messages: [],
  };
}

/** Only the fields the user edits, in one fixed order, so that two drafts can be compared. */
function draftOf(detail: WarehouseDetail): WarehouseDraft {
  const draft = blankWarehouse('');
  return Object.fromEntries(Object.keys(draft).map((key) => [key, detail[key as keyof WarehouseDraft]])) as WarehouseDraft;
}

/** The two inventory policies as the form shows them, so a conflict reads like the field it came from. */
const stockControlName = (value: unknown): string => stockControlLabel[value as StockControl] ?? '—';
const negativeStockName = (value: unknown): string => negativeStockLabel[value as NegativeStock] ?? '—';

const statusRows = (entries: HistoryEntry[]) =>
  entries.flatMap((entry, index) => {
    const changed = entry.changes.find((item) => item.field === 'وضعیت');
    if (!changed) return [];
    const reason = entry.changes.find((item) => item.field === 'دلیل وضعیت')?.new;
    return [{ key: String(index), at: entry.occurredAtUtc, from: changed.old || '—', to: changed.new, reason: reason || (changed.old ? '—' : 'تعریف انبار'), by: entry.userName }];
  });

export function WarehouseForm({ warehouseId, periodId: shellPeriodId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: WarehouseFormProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const location = useLocation();
  /** Set by the list's delete command: the record opens here and asks before it is removed. */
  const deleteAsked = new URLSearchParams(location.search).has('delete');
  /** The record a new form was asked to copy. */
  const copyFrom = new URLSearchParams(location.search).get('from');
  // A copy is not editable before its source has arrived, or the answer would replace what was typed meanwhile.
  const [copying, setCopying] = useState(copyFrom !== null);
  const [confirmReload, setConfirmReload] = useState(false);
  const [printing, setPrinting] = useState(false);
  const askDeleteRef = useRef<(() => void) | null>(null);
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);

  const [options, setOptions] = useState<WarehouseOptions | null>(null);
  const [detail, setDetail] = useState<WarehouseDetail | null>(null);
  const [draft, setDraft] = useState<WarehouseDraft>(() => blankWarehouse(''));
  const [baseline, setBaseline] = useState<WarehouseDraft>(() => blankWarehouse(''));
  const [loadError, setLoadError] = useState<string | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [stale, setStale] = useState<'changed' | 'gone' | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useFormTab(warehouseId);
  const [attempt, setAttempt] = useState(0);
  /** Changes when «ذخیره و جدید» starts another record in place, so typed chat and note text is dropped. */
  const [generation, setGeneration] = useState(0);
  /** The code is the suggested one, not one the user asked for. */
  const autoCode = useRef(true);
  const { locked, toggle: toggleLock } = useSectionLock(generation);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  const [confirming, setConfirming] = useState(false);
  const [picking, setPicking] = useState(false);
  const closePicker = useCallback(() => setPicking(false), []);
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState<PendingFile[]>([]);
  const [removed, setRemoved] = useState<string[]>([]);
  const [bulk, setBulk] = useState<{ mode: 'pick' | 'codes'; products: WarehouseItem[] } | null>(null);
  /** `now`: close this tab; `whenHidden`: close it once the record's own tab is active. */
  const [leaving, setLeaving] = useState<'now' | 'whenHidden' | null>(null);
  const [failure, setFailure] = useState<string | null>(null);

  const dirty = JSON.stringify(draft) !== JSON.stringify(baseline) || pending.length > 0 || removed.length > 0;
  const title = warehouseId ? `انبار ${detail?.name ?? ''}`.trim() : 'انبار جدید';
  useDocumentTitle(title);
  const incompleteMessage = draft.items.some((item) => !item.productId)
    ? 'اطلاعات لیست کامل نمی‌باشند. ردیف ناقصِ «کالاها» را با دکمهٔ حذف بردارید یا کامل کنید.'
    : null;
  const [unsentChat, setUnsentChat] = useState(false);
  const [unsentNote, setUnsentNote] = useState(false);
  const [discardFor, setDiscardFor] = useState<After | null>(null);
  // The save lives below the loading states, which hooks must not follow.
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  const guard = useFormGuard({ dirty: (dirty || unsentChat || unsentNote) && leaving === null, saving: busy, errorMessage: failure, title, blockedMessage: incompleteMessage, onSaveAndClose });

  /** The period this form was opened in; queued writes never follow another browser tab to a different one. */
  const openedPeriod = useRef<string | null>(shellPeriodId ?? null);
  /** Set once the fields are on screen; until then a refusal has to replace the loading state. */
  const ready = useRef(false);
  /** Set once the copied source is in the draft; until then a refused copy has to replace the loading state. */
  const copied = useRef(false);
  /** The record a «new» form has already stored, so reloading it does not blank the form. */
  const stored = useRef<string | null>(null);
  stored.current = detail?.id ?? null;

  const sameContext = useCallback((periodId: string) => {
    if (openedPeriod.current !== null && periodId !== openedPeriod.current) {
      setErrors([contextChangedMessage]);
      return false;
    }
    openedPeriod.current = periodId;
    return true;
  }, []);
  const adopt = useCallback(
    (next: WarehouseOptions) => {
      if (!sameContext(next.periodId)) return false;
      setOptions(next);
      return true;
    },
    [sameContext],
  );

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );

  /** Takes over what the server stored; files still waiting to be uploaded or removed are kept. */
  const rebase = useCallback((next: WarehouseDetail) => {
    const value = draftOf(next);
    setDetail(next);
    setDraft(value);
    setBaseline(value);
  }, []);

  /** Loading the newer version replaces the fields, but not the file work the server has not done yet. */
  const reload = useCallback((next: WarehouseDetail) => {
    rebase(next);
    const ids = new Set(next.attachments.map((item) => item.id));
    setPending((current) => current.filter((entry) => !ids.has(entry.id)));
    setRemoved((current) => current.filter((id) => ids.has(id)));
  }, [rebase]);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    setStale(null);
    setErrors([]);
    setFailure(null);
    const recordId = warehouseId ?? stored.current;
    const optionsRequest = loadWarehouseOptions(controller.signal);
    const detailRequest = recordId ? loadWarehouse(recordId, controller.signal) : Promise.resolve(null);
    // The options decide first: after a context change the record's result is ignored.
    detailRequest.catch(() => {});
    const refuse = () => {
      if (!ready.current || (copyFrom !== null && !copied.current)) setLoadError(contextChangedMessage);
    };
    optionsRequest
      .then((nextOptions) => {
        if (controller.signal.aborted) return undefined;
        if (!adopt(nextOptions)) return refuse();
        return detailRequest.then((nextDetail) => {
          if (controller.signal.aborted) return;
          if (nextDetail) {
            if (!sameContext(nextDetail.periodId)) return refuse();
            reload(nextDetail);
          } else {
            autoCode.current = true;
            const value = blankWarehouse(nextOptions.nextCode ?? '');
            setDraft(value);
            setBaseline(value);
            ready.current = true;
            if (!copyFrom) return undefined;
            return loadWarehouse(copyFrom, controller.signal).then((source) => {
              if (controller.signal.aborted) return;
              if (source.periodId !== nextOptions.periodId) {
                // The source was read in another period; its values would be saved into this period's record.
                setLoadError(contextChangedMessage);
                return;
              }
              setDraft({ ...copyOfWarehouse(draftOf(source), value.code), name: copiedName(source.name, 200) });
              copied.current = true;
              setCopying(false);
            });
          }
          ready.current = true;
          return undefined;
        });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setLoadError(warehouseErrors(error, false)[0] ?? null);
        setErrors(warehouseErrors(error, false));
      });
    return () => controller.abort();
  }, [warehouseId, attempt, failed, adopt, sameContext, reload]);

  // Centers and types may change in another tab; the edited draft is left alone.
  useStorageChanges(() => {
    loadWarehouseOptions().then(adopt, (error: unknown) => void failed(error));
  });

  const version = detail?.rowVersion;
  useEffect(() => {
    if (!warehouseId) return undefined;
    const controller = new AbortController();
    loadWarehouseHistory(warehouseId, controller.signal).then(
      (entries) => {
        if (!controller.signal.aborted) setHistory({ entries, error: null });
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setHistory({ entries: null, error: warehouseErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [warehouseId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(warehousesRoute);
  }, [tabs, tabKey, navigate]);

  // After a create the record opens in its own tab; the "new" tab closes once it is no longer active.
  const activeKey = tabs?.state.activeKey;
  useEffect(() => {
    if (leaving === null || busy) return;
    if (leaving === 'whenHidden' && tabs && activeKey === tabKey) return;
    setLeaving(null);
    closeThisTab();
  }, [leaving, busy, activeKey, tabKey, tabs, closeThisTab]);

  const loaded = detail !== null;
  useEffect(() => {
    // A hidden tab waits: navigating from it would take the screen back from the one in front.
    if (tabs && tabKey !== null && activeKey !== tabKey) return;
    if (!deleteAsked || !loaded || !askDeleteRef.current) return;
    askDeleteRef.current();
    navigate(location.pathname, { replace: true });
  }, [deleteAsked, loaded, location.pathname, navigate, tabs, tabKey, activeKey]);

  // A failed reload keeps the form, and with it the text not yet sent.
  if (loadError && !detail) return <ErrorState message={loadError} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!options || (warehouseId ? !detail : copying)) return <LoadingState label="در حال دریافت انبار…" />;

  const allowsWrites = detail?.allowsWrites ?? options.allowsWrites;
  const periodId = options.periodId;
  // After the first save the record exists, so what is written from now on needs the edit permission, not create.
  const storedId = warehouseId ?? detail?.id ?? null;
  const readOnly = !allowsWrites || !(storedId ? canEdit : canCreate) || stale !== null;
  const savedAttachments = (detail?.attachments ?? []).filter((item) => !removed.includes(item.id));
  const change = (patch: Partial<WarehouseDraft>) => {
    // A code the user typed (or picked) is theirs: a refreshed suggestion must not turn it back into «automatic».
    if (patch.code !== undefined) autoCode.current = false;
    setSaved(false);
    setMessage('');
    setDraft((current) => ({ ...current, ...patch }));
  };

  const report = (error: unknown) => {
    if (failed(error)) return;
    if (error instanceof ApiError && error.problemCode === 'inventory_concurrency_conflict') setStale('changed');
    else if (error instanceof ApiError && error.problemCode === 'storage_not_found') setStale('gone');
    else setErrors(warehouseErrors(error, true));
    setFailure(warehouseErrors(error, true)[0] ?? null);
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setFailure(null);
    setMessage('');
    setSaved(false);
    try {
      await action();
    } catch (error) {
      report(error);
    } finally {
      setBusy(false);
    }
  };

  /** Uploads and removals run after the record is saved; what fails stays pending. */
  const syncAttachments = async (id: string, deleted: Set<string>) => {
    for (const attachmentId of removed) {
      await removeWarehouseAttachment(id, periodId, attachmentId);
      deleted.add(attachmentId);
      setRemoved((current) => current.filter((item) => item !== attachmentId));
    }
    for (const item of pending) {
      await uploadWarehouseAttachment(id, periodId, item.id, item.file);
      setPending((current) => current.filter((entry) => entry.id !== item.id));
    }
  };

  const missing = [
    !draft.name.trim() && 'عنوان انبار',
    !draft.code && 'کد',
    // Required for a new warehouse and kept for a linked one; a stored warehouse without a center stays editable.
    !draft.storageCenterId && (!detail || detail.storageCenterId !== null) && 'مرکز نگهداری',
    draft.status !== 'active' && !draft.statusReason.trim() && 'دلیل تغییر وضعیت',
  ].filter(Boolean);

  const save = (after: After, discard = false) =>
    run(async () => {
      // Both leave this form: what was typed but not sent goes only if the user says so.
      if (after !== 'stay' && (unsentChat || unsentNote) && !discard) {
        setDiscardFor(after);
        return;
      }
      // A stored record with nothing changed has nothing to write.
      if (warehouseId && !dirty && !unsentChat && !unsentNote) {
        if (after === 'new') openInNewTab(`${warehousesRoute}/new`);
        else if (after === 'close') setLeaving('now');
        else setMessage('تغییری برای ذخیره نیست.');
        return;
      }
      if (incompleteMessage) {
        setTab('items');
        setErrors([incompleteMessage]);
        return;
      }
      if (missing.length > 0) {
        setTab('main');
        setErrors([`برای ذخیره این موارد را پر کنید: ${missing.join('، ')}`]);
        return;
      }
      // A new record whose files failed is already stored: saving again updates it instead of adding a second one.
      const id = warehouseId ?? detail?.id ?? null;
      // An untouched suggested code is left to the server, so two people who saw the same one both get saved.
      const auto = !id && autoCode.current;
      const result = await saveWarehouse(id, periodId, detail?.rowVersion ?? null, auto ? { ...draft, code: '' } : draft);
      const reassigned = auto && result.code !== draft.code ? reassignedCode(draft.code, result.code) : '';
      storageChanged();
      rebase(result);
      const hasFiles = pending.length > 0 || removed.length > 0;
      let stored = result;
      if (hasFiles) {
        const deleted = new Set<string>();
        let synced = false;
        try {
          await syncAttachments(result.id, deleted);
          synced = true;
          stored = await loadWarehouse(result.id);
          rebase(stored);
        } catch (error) {
          if (failed(error)) return;
          // The code that was stored instead is still news, even though the files did not all arrive.
          const problems = [
            reassigned,
            synced ? 'انبار و پیوست‌ها ذخیره شدند، ولی بارگذاری دوبارهٔ رکورد ناموفق بود.' : 'انبار ذخیره شد، ولی پیوست‌ها کامل ذخیره نشدند.',
            ...warehouseErrors(error, true),
          ].filter(Boolean);
          // Some changes may have reached the server, so the attachment list is read again.
          await loadWarehouse(result.id).then(
            (fresh) => {
              // The whole record, so fields, rowVersion and files all come from the same read.
              reload(fresh);
            },
            (reloadError: unknown) => {
              if (failed(reloadError)) return;
              rebase({ ...result, attachments: result.attachments.filter((item) => !deleted.has(item.id)) });
              problems.push('فهرست پیوست‌ها دوباره خوانده نشد؛ برای دیدن وضعیت واقعی، صفحه را تازه کنید.');
            },
          );
          setErrors(problems);
          return;
        }
      }
      if (warehouseId) {
        setSaved(true);
        setMessage('');
        if (after === 'new') openInNewTab(`${warehousesRoute}/new`);
        // Closed by the effect above, after the form is registered as clean.
        if (after === 'close') setLeaving('now');
        return;
      }
      if (after === 'new') {
        const next = await loadWarehouseOptions();
        autoCode.current = true;
        const value = blankWarehouse(adopt(next) ? (next.nextCode ?? '') : '');
        setDetail(null);
        setGeneration((current) => current + 1);
        setDraft(value);
        setBaseline(value);
        setSaved(true);
        setMessage(reassigned);
        setTab('main');
        return;
      }
      // Moving on would drop the unsent text, or hide that another code was stored, so the form stays where it is.
      if (reassigned || (after === 'stay' && (unsentChat || unsentNote))) {
        setSaved(true);
        setMessage(reassigned);
        return;
      }
      if (after === 'stay') navigate(`${warehousesRoute}/${stored.id}`);
      // Without tabs the record page simply replaces this one.
      if (after === 'stay' && !tabs) return;
      setLeaving(after === 'stay' ? 'whenHidden' : 'now');
    });
  saveAndClose.current = () => void save('close');

  const confirmDelete = () =>
    run(async () => {
      if (!detail) return;
      await deleteWarehouse(detail.id, periodId, detail.rowVersion);
      setConfirming(false);
      setBaseline(draft);
      setPending([]);
      setRemoved([]);
      storageChanged();
      closeThisTab();
    });

  const addType = async (name: string) => {
    let created = false;
    await run(async () => {
      const type = await addWarehouseType(periodId, name);
      setOptions((current) => (current ? { ...current, types: [...current.types, type] } : current));
      change({ type: type.key });
      created = true;
    });
    return created;
  };

  const checkChanges = () => {
    if (!detail) {
      setMessage('انبار هنوز ذخیره نشده است.');
      return;
    }
    void run(async () => {
      const fresh = await loadWarehouse(detail.id);
      if (fresh.rowVersion !== detail.rowVersion) setStale('changed');
      else setMessage('تغییری توسط دیگران ثبت نشده است.');
    });
  };

  const addFiles = (files: File[]) => {
    if (readOnly || busy) return;
    if (files.some((file) => file.size > maxAttachmentBytes || file.size === 0)) {
      setMessage('اندازهٔ هر پیوست حداکثر ۵ مگابایت است و فایل خالی پذیرفته نمی‌شود.');
    }
    const accepted = files
      .filter((file) => file.size > 0 && file.size <= maxAttachmentBytes)
      // The id stays with the file, so sending it again after a lost answer stores it once.
      .map((file) => ({ id: newUploadId(), file }));
    if (savedAttachments.length + pending.length + accepted.length > maxAttachments) {
      setMessage(`هر انبار حداکثر ${fa(maxAttachments)} پیوست دارد.`);
      return;
    }
    setPending((current) => [...current, ...accepted]);
  };
  const removeFile = (id: string) => {
    if (pending.some((item) => item.id === id)) setPending((current) => current.filter((item) => item.id !== id));
    else setRemoved((current) => [...current, id]);
  };

  /** The dialog writes at once, so the form must hold nothing unsaved. */
  const openBulk = (mode: 'pick' | 'codes', products: WarehouseItem[] = []) => {
    if (!options.canChooseProducts) {
      setMessage('برای انتخاب کالا به مجوز مشاهدهٔ کالا نیاز دارید.');
      return;
    }
    if (!detail || dirty) {
      setMessage('اول انبار را ذخیره کنید، سپس کالا اضافه کنید.');
      return;
    }
    setBulk({ mode, products });
  };

  const print = () => {
    if (!warehouseId) {
      setMessage('اول انبار را ذخیره کنید، سپس چاپ بگیرید.');
      return;
    }
    setPrinting(true);
  };

  const canSave = !readOnly && !busy;
  const section = tab === 'items' || tab === 'notes' || tab === 'files' ? tab : null;
  // Why writing is off, said on the buttons it turns off.
  const noWrite = !allowsWrites
    ? 'دورهٔ مالی بسته است و فقط خواندنی است.'
    : !(storedId ? canEdit : canCreate)
      ? `دسترسی ${storedId ? 'ویرایش' : 'ایجاد'} ندارید.`
      : stale !== null
        ? 'این رکورد در جای دیگری تغییر کرده است.'
        : undefined;
  const stillNew = warehouseId === null ? 'در حال تعریف رکورد جدید هستید.' : undefined;
  const discardAndReload = () => {
    setConfirmReload(false);
    setDraft(baseline);
    setPending([]);
    setRemoved([]);
    setUnsentChat(false);
    setUnsentNote(false);
    setGeneration((current) => current + 1);
    setAttempt((value) => value + 1);
  };
  askDeleteRef.current = canDelete && allowsWrites ? () => { setErrors([]); setConfirming(true); } : null;
  const status = statusChoices.find((choice) => choice.value === draft.status) ?? statusChoices[0]!;
  const typeTitle = options.types.find((item) => item.key === draft.type)?.title ?? '—';
  const entries = warehouseId ? history.entries : [];
  // Outside the multi-tab shell there is no pane key and the page is never hidden.
  const hidden = tabs !== null && tabKey !== null && tabs.state.activeKey !== tabKey;

  const tabItems: { id: WarehouseTabId; label: string; count?: number }[] = [
    { id: 'main', label: 'اطلاعات اصلی' },
    { id: 'items', label: 'کالاها و جانمایی', count: draft.items.length },
    { id: 'log', label: 'تاریخچهٔ وضعیت' },
    { id: 'audit', label: 'سوابق تغییرات' },
    { id: 'chat', label: 'مکالمات', ...(draft.messages.length ? { count: draft.messages.length } : {}) },
    { id: 'notes', label: 'یادداشت‌ها', ...(draft.notes.length ? { count: draft.notes.length } : {}) },
    { id: 'files', label: 'پیوست‌ها', ...(savedAttachments.length + pending.length ? { count: savedAttachments.length + pending.length } : {}) },
    { id: 'proc', label: 'فرآیندهای مرتبط' },
    { id: 'links', label: 'تفصیلی‌های مرتبط' },
    { id: 'goods', label: 'کالاهای تخصیص‌یافته' },
  ];
  // A record that is not stored yet shows only what can be filled in for it (and its goods).
  const shownTabs = warehouseId || detail ? tabItems : tabItems.filter((item) => item.id === 'main' || item.id === 'items' || item.id === 'notes' || item.id === 'links');

  const historyState = history.error ? (
    <Alert tone="error">{history.error}</Alert>
  ) : !entries ? (
    <LoadingState label="در حال دریافت سوابق…" />
  ) : null;

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? (
        <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">
          دورهٔ مالی بسته است. این انبار فقط خواندنی است.
        </div>
      ) : null}
      {stale === 'changed' ? (
        <Alert tone="warning" action={<Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>بارگذاری نسخهٔ تازه</Button>}>
          این انبار بعد از باز شدن این تب، در جای دیگری تغییر کرده است و تغییر شما ذخیره نشد.
          <StaleChanges
            mine={draft}
            load={async () => draftOf(await loadWarehouse(warehouseId ?? detail?.id ?? ''))}
            fields={[
              ['code', 'کد'],
              ['name', 'نام'],
              ['status', 'وضعیت', (value) => statusLabel[value as CenterStatus]],
              ['statusReason', 'دلیل وضعیت'],
              ['type', 'نوع انبار', (value) => options.types.find((item) => item.key === value)?.title ?? '—'],
              ['storageCenterId', 'مرکز نگهداری', (value) => options.centers.find((item) => item.id === value)?.name ?? '—'],
              ['gln', 'GLN'],
              ['externalCode', 'کد خارجی'],
              ['startDate', 'تاریخ شروع', (value) => formatDate(typeof value === 'string' ? value : null, '—')],
              ['sellable', 'قابل فروش'],
              ['stockControl', 'کنترل موجودی', (value) => stockControlName(value)],
              ['negativeStock', 'موجودی منفی', (value) => negativeStockName(value)],
              ['tafsiliCode', 'کد تفصیلی'],
              ['tafsiliTitle', 'عنوان تفصیلی'],
              ['items', 'کالاها'],
              ['notes', 'یادداشت‌ها'],
              ['messages', 'پیام‌ها'],
            ]}
          />
        </Alert>
      ) : null}
      {stale === 'gone' ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={() => { guard.markClean(); setBaseline(draft); setPending([]); setRemoved([]); closeThisTab(); }}>بستن تب</Button>}>
          این انبار حذف شده است.
        </Alert>
      ) : null}
      {errors.length > 0 && !confirming ? (
        <Alert tone="error" action={loadError ? <Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>تلاش دوباره</Button> : undefined}>
          {errors.map((line) => (
            <span key={line} className="block">
              {line}
            </span>
          ))}
        </Alert>
      ) : null}

      <div className="panel">
        <div className="hd">
          <span className="hd-badge" aria-hidden="true">{draft.code ? fa(draft.code) : '—'}</span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.name || 'انبار جدید'}</h1>
            <div className="hd-meta">
              <span>انبار ‹ اطلاعات پایه</span>
              <span>{typeTitle}</span>
              <span>{statusLabel[status.value]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[#fff6df] px-2.5 py-1 text-xs text-[var(--sc-warn)]">تغییرات ذخیره نشده</span> : null}
        </div>
        <div className="bar anchor">
          {picking ? (
            <OpenPicker
              label="انبارها"
              load={async (signal) => (await loadWarehouses(signal)).items}
              onOpen={(next) => {
                setPicking(false);
                openInNewTab(`${warehousesRoute}/${next}`);
              }}
              onNew={canCreate && allowsWrites ? () => openInNewTab(`${warehousesRoute}/new`) : undefined}
              onClose={closePicker}
            />
          ) : null}
          <Toolbar
            kind="form"
            label="عملیات فرم"
            actions={{
              open: { run: () => setPicking(true) },
              new: { run: () => openInNewTab(`${warehousesRoute}/new`), disabled: warehouseId === null || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              edit: {
                label: 'ویرایش بخش جاری',
                run: () => section && toggleLock(section),
                pressed: section !== null && !locked(section),
                disabled: section === null || readOnly,
                reason: section === null ? 'این زبانه مورد قفل‌شونده ندارد.' : noWrite,
              },
              save: { run: () => void save('stay'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${warehousesRoute}/new?from=${warehouseId}`), disabled: !warehouseId || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: () => { setErrors([]); setConfirming(true); }, disabled: !warehouseId || !canDelete || !allowsWrites || busy || stale !== null, reason: stillNew ?? noWrite },
              print: { run: print, disabled: !warehouseId },
              reload: { run: () => (dirty || unsentChat || unsentNote ? setConfirmReload(true) : setAttempt((value) => value + 1)), disabled: !warehouseId || busy, reason: stillNew },
              changes: { run: checkChanges },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              back: { run: () => navigate(warehousesRoute) },
              ...statusActions({
                stored: warehouseId !== null,
                current: draft.status,
                locked: readOnly || busy,
                allowed: (value) => canDeactivate || value === (detail?.status ?? 'active'),
                choose: (value) => {
                  setTab('main');
                  change({ status: value, ...(value === 'active' ? { statusReason: '' } : {}) });
                },
              }),
              help: { run: () => setMessage('فیلدهای ستاره‌دار الزامی‌اند. Ctrl+S ذخیره، Alt+Shift+N ذخیره و جدید، Alt+C ذخیره و بستن، Alt+N جدید، Alt+1 تا Alt+9 تب‌ها.') },
            }}
          />
          <span role="status" className={message ? 'text-[var(--sc-danger)]' : 'font-semibold text-[var(--sc-ok)]'}>
            {message || (saved ? 'ذخیره شد.' : '')}
          </span>
        </div>
      </div>

      <section className="panel min-h-[520px] min-w-0">
      <TabList<WarehouseTabId> label="بخش‌های فرم" items={shownTabs} value={tab} onSelect={setTab} />
      <div
        role="tabpanel"
        aria-label={tabItems.find((item) => item.id === tab)?.label}
        className="min-w-0 px-[22px] py-[18px]"
      >
          {section !== null && tab !== 'main' ? <LockBar title={section === 'files' ? 'پیوست‌ها' : section === 'notes' ? 'یادداشت‌ها' : 'اقلام'} locked={locked(section)} disabled={readOnly} onToggle={() => toggleLock(section)} /> : null}
          {tab === 'items' ? (
            <ItemsTab items={draft.items} change={(items) => change({ items })} readOnly={readOnly || busy || locked('items')} openBulk={openBulk} print={print} notify={setMessage} canChooseProducts={options.canChooseProducts} />
          ) : null}
          {tab === 'goods' && warehouseId ? (
            <RelatedGoods match={warehouseRole(warehouseId)} roleTitle="وضعیت در انبار" name="warehouse-goods" empty="کالایی به این انبار تخصیص داده نشده است." onUnauthenticated={onUnauthenticated} />
          ) : null}
          <fieldset disabled={readOnly || busy}>
            {tab === 'main' ? (
              <MainTab
                draft={draft}
                options={options}
                change={change}
                isNew={!warehouseId && !detail}
                canDeactivate={canDeactivate}
                canAddType={canCreate && !readOnly}
                addType={addType}
              />
            ) : null}
            {/* Kept mounted, so text that was not sent or saved survives a tab switch. */}
            <div key={`chat-${generation}`} hidden={tab !== 'chat'}>
              <ChatTab draft={draft} change={change} onUnsent={setUnsentChat} />
            </div>
            <div key={`notes-${generation}`} hidden={tab !== 'notes'} className="flex flex-col gap-4">
              <NotesTab draft={draft} change={change} notify={setMessage} onUnsent={setUnsentNote} locked={locked('notes')} />
            </div>
            {tab === 'files' ? <FilesTab canUpload={canEdit} locked={locked('files')} recordName="انبار" centerId={warehouseId ?? detail?.id ?? null} url={warehouseAttachmentUrl} saved={savedAttachments} pending={pending} onAdd={addFiles} onRemove={removeFile} /> : null}
          </fieldset>

          {tab === 'log'
            ? (historyState ?? (
                <GridTable
                  label="تاریخچهٔ وضعیت"
                  empty="وضعیتی ثبت نشده است."
                  rows={statusRows(entries ?? [])}
                  rowKey={(row) => row.key}
                  columns={[
                    { head: 'تاریخ', width: '', cell: (row) => formatDateTime(row.at) },
                    { head: 'از', width: '', cell: (row) => row.from },
                    { head: 'به', width: '', cell: (row) => row.to },
                    { head: 'دلیل', width: '', cell: (row) => row.reason },
                    { head: 'کاربر', width: '', cell: (row) => row.by },
                  ]}
                />
              ))
            : null}
          {tab === 'audit' ? (
            <div className="flex flex-col gap-3">
              <h2 className="font-bold">سابقهٔ سرپرستان</h2>
              <GridTable<never>
                label="سابقهٔ سرپرستان"
                empty="سرپرستی ثبت نشده است؛ پس از تعریف اشخاص فعال می‌شود."
                rows={[]}
                rowKey={() => ''}
                columns={['سرپرست', 'از تاریخ', 'تا تاریخ', 'ثبت‌کننده'].map((head) => ({ head, width: '', cell: () => null }))}
              />
              <h2 className="font-bold">تغییرات</h2>
              {historyState ?? (
                <GridTable
                  label="تغییرات"
                  empty="تغییری ثبت نشده است."
                  rows={(entries ?? []).flatMap((entry, at) => entry.changes.map((item, index) => ({ ...item, entry, key: `${at}-${index}` })))}
                  rowKey={(row) => row.key}
                  columns={[
                    { head: 'تاریخ', width: 'w-[18%]', cell: (row) => formatDateTime(row.entry.occurredAtUtc) },
                    { head: 'فیلد', width: 'w-[16%]', cell: (row) => <b>{row.field}</b> },
                    { head: 'پیشین', width: 'w-1/4', cell: (row) => row.old || '—' },
                    { head: 'تازه', width: 'w-1/4', cell: (row) => row.new || '—' },
                    { head: 'کاربر', width: 'w-[16%]', cell: (row) => row.entry.userName },
                  ]}
                />
              )}
            </div>
          ) : null}
          {tab === 'links' ? (
            <div className="flex flex-col gap-3">
              <div className="rounded-lg bg-[#fff6df] px-3 py-1.5 text-xs text-[var(--sc-warn)]">تفصیلی‌ها پس از ساخت حسابداری قابل انتخاب می‌شوند.</div>
              <GridTable<never>
                label="تفصیلی‌های مرتبط"
                empty="تفصیلی‌ای ثبت نشده است."
                rows={[]}
                rowKey={() => ''}
                columns={['ردیف', 'تفصیلی', 'نوع', 'وضعیت'].map((head) => ({ head, width: '', cell: () => null }))}
              />
            </div>
          ) : null}
          {tab === 'proc' ? <div className="rounded-lg bg-[#fff6df] px-3 py-1.5 text-xs text-[var(--sc-warn)]">فرآیندها هنوز در فرانو وجود ندارند.</div> : null}
        </div>
      </section>

      {bulk && detail && !hidden ? (
        <BulkAddDialog
          periodId={periodId}
          initial={bulk.products.length ? [] : [detail.id]}
          initialMode={bulk.mode}
          products={bulk.products.map((item) => ({ id: item.productId, code: item.code, name: item.name, group: item.group }))}
          onClose={() => setBulk(null)}
          onDone={(line) => {
            setBulk(null);
            setAttempt((value) => value + 1);
            setMessage(line);
          }}
        />
      ) : null}

      <DiscardDialog
        open={discardFor !== null}
        onConfirm={() => {
          const after = discardFor;
          setDiscardFor(null);
          if (after) void save(after, true);
        }}
        onCancel={() => setDiscardFor(null)}
      />

      {printing && warehouseId ? (
        <PrintDialog
          profile={warehousesPrint}
          layoutId="card"
          scopes={[
            { id: 'one', label: `همین ${warehousesPrint.noun}`, ids: [warehouseId], recordId: warehouseId },
            { id: 'all', label: 'همهٔ فهرست', ids: null, recordId: warehouseId },
          ]}
          onClose={() => setPrinting(false)}
        />
      ) : null}
      <ConfirmDialog
        open={confirmReload}
        title="بارگذاری مجدد"
        description="تغییرات ذخیره‌نشدهٔ این تب از بین می‌رود."
        confirmLabel="بارگذاری مجدد"
        cancelLabel="انصراف"
        tone="danger"
        onConfirm={discardAndReload}
        onCancel={() => setConfirmReload(false)}
      />
      <ConfirmDialog
        open={confirming}
        tone="danger"
        title={`حذف انبار «${detail?.name ?? ''}»`}
        description="این کار برگشت ندارد. انبار دارای کالا، تفصیلی، موجودی یا سند حذف نمی‌شود."
        confirmLabel="حذف"
        busy={busy}
        onConfirm={confirmDelete}
        onCancel={() => setConfirming(false)}
      >
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
