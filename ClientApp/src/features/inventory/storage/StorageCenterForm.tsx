import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { StaleChanges } from './StaleChanges';
import type { CenterStatus } from './api';
import { DiscardDialog } from './DiscardDialog';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import {
  addWarehouse,
  contextChangedMessage,
  deleteCenter,
  loadCenter,
  loadCenters,
  loadHistory,
  loadOptions,
  newUploadId,
  removeAttachment,
  saveCenter,
  statusLabel,
  storageErrors,
  uploadAttachment,
  type CenterDetail,
  type CenterDraft,
  type CenterOptions,
} from './api';
import { storageChanged, useStorageChanges } from './changes';
import { blankDraft, copiedName, draftOf, fa, incompleteLists, missingFields, reassignedCode, statusChoices } from './formModel';
import { TabList } from './formParts';
import { statusActions, Toolbar } from './Toolbar';
import { LockBar, useSectionLock } from './sectionLock';
import { AuditTab, ChatTab, FilesTab, LinksTab, NotesTab, ProcessTab, RelatedWarehouses, StatusLogTab, TafsiliTab, type HistoryState, type PendingFile } from './FormTabs';
import { MainTab, type CenterSub } from './MainTab';
import { OpenPicker } from './OpenPicker';
import { regionTree } from './regionTree';
import { centersRoute } from './StorageCentersPage';
import { PrintDialog } from '../../print/PrintDialog';
import { centersPrint } from './centersPrint';
import { useShortcuts } from './shortcuts';
import './storage.css';

export type StorageCenterFormProps = {
  /** Null for a new center. */
  centerId: string | null;
  /** Fiscal period the page header shows; a form that would write to another one refuses to open. */
  periodId?: string;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  /** Creating a warehouse from here needs the warehouse permission; defaults to `canCreate`. */
  canAddWarehouse?: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'log' | 'audit' | 'chat' | 'notes' | 'files' | 'proc' | 'taf' | 'links';
const maxAttachmentBytes = 5 * 1024 * 1024;
const maxAttachments = 20;

export function StorageCenterForm({ centerId, periodId: shellPeriodId, canCreate, canEdit, canDeactivate, canDelete, canAddWarehouse, onUnauthenticated }: StorageCenterFormProps) {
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

  const [options, setOptions] = useState<CenterOptions | null>(null);
  const [detail, setDetail] = useState<CenterDetail | null>(null);
  const [draft, setDraft] = useState<CenterDraft>(() => blankDraft(''));
  const [baseline, setBaseline] = useState<CenterDraft>(() => blankDraft(''));
  const [loadError, setLoadError] = useState<string | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [stale, setStale] = useState<'changed' | 'gone' | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [sub, setSub] = useState<CenterSub>('docks');
  const [tab, setTab] = useState<TabId>('main');
  const [attempt, setAttempt] = useState(0);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  const [dialog, setDialog] = useState<'delete' | null>(null);
  const [message, setMessage] = useState('');
  const [tafsiliOn, setTafsiliOn] = useState(false);
  const [pending, setPending] = useState<PendingFile[]>([]);
  const [removed, setRemoved] = useState<string[]>([]);
  /** Counts «ذخیره و جدید», so the editors kept mounted start empty for the next center. */
  const [generation, setGeneration] = useState(0);
  /** The code is the suggested one, not one the user asked for. */
  const autoCode = useRef(true);
  const { locked, toggle: toggleLock } = useSectionLock(generation);
  const tabsId = useId();
  /** `now`: close this tab; `whenHidden`: close it once the record's own tab is active. */
  const [leaving, setLeaving] = useState<'now' | 'whenHidden' | null>(null);

  const dirty = JSON.stringify(draft) !== JSON.stringify(baseline) || pending.length > 0 || removed.length > 0;
  const title = centerId ? `مرکز نگهداری ${detail?.name ?? ''}`.trim() : 'مرکز نگهداری جدید';
  useDocumentTitle(title);
  const [failure, setFailure] = useState<string | null>(null);
  const unfinished = incompleteLists(draft);
  const incompleteMessage = unfinished.length > 0 ? `اطلاعات لیست کامل نمی‌باشند. ردیف ناقصِ «${unfinished.join('»، «')}» را با دکمهٔ حذف بردارید یا کامل کنید.` : null;
  const [unsentChat, setUnsentChat] = useState(false);
  const [unsentNote, setUnsentNote] = useState(false);
  const [discardFor, setDiscardFor] = useState<After | null>(null);
  // The save lives below the loading states, which hooks must not follow.
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  const guard = useFormGuard({ dirty: (dirty || unsentChat || unsentNote) && leaving === null, saving: busy, errorMessage: failure, title, blockedMessage: incompleteMessage, onSaveAndClose });

  /** The period this form was opened in; queued writes never follow another browser tab to a different one. */
  const openedPeriod = useRef<string | null>(shellPeriodId ?? null);
  const hasOptions = useRef(false);
  /** Set once the copied source is in the draft; until then a refused copy has to replace the loading state. */
  const copied = useRef(false);
  /** The record a «new» form has already stored, so reloading it does not blank the form. */
  const stored = useRef<string | null>(null);
  stored.current = detail?.id ?? null;

  const adopt = useCallback((next: CenterOptions) => {
    if (openedPeriod.current !== null && next.periodId !== openedPeriod.current) {
      setErrors([contextChangedMessage]);
      return false;
    }
    openedPeriod.current = next.periodId;
    hasOptions.current = true;
    setOptions(next);
    return true;
  }, []);

  const [picking, setPicking] = useState(false);
  const closePicker = useCallback(() => setPicking(false), []);
  /** Reads the lists again without touching what is typed in the form. */
  const reloadOptions = () => {
    void loadOptions()
      .then(adopt)
      .catch((error: unknown) => {
        if (!(error instanceof UnauthenticatedError && onUnauthenticated(error))) setMessage('بارگذاری مجدد انجام نشد.');
      });
  };

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );

  /** Takes over what the server stored; files still waiting to be uploaded or removed are kept. */
  const rebase = useCallback((next: CenterDetail) => {
    const value = draftOf(next);
    setDetail(next);
    setDraft(value);
    setBaseline(value);
    setTafsiliOn(value.tafsiliCode !== '' || value.tafsiliTitle !== '');
  }, []);

  const show = useCallback((next: CenterDetail) => {
    rebase(next);
    setPending([]);
    setRemoved([]);
  }, [rebase]);

  /** Loading the newer version replaces the fields, but not the file work the server has not done yet. */
  const reload = useCallback((next: CenterDetail) => {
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
    const recordId = centerId ?? stored.current;
    const optionsRequest = loadOptions(controller.signal);
    const detailRequest = recordId ? loadCenter(recordId, controller.signal) : Promise.resolve(null);
    // The options decide first: after a context change the record is not read in the other company at all.
    detailRequest.catch(() => {});
    optionsRequest
      .then((nextOptions) => {
        if (controller.signal.aborted) return undefined;
        if (!adopt(nextOptions)) {
          // Nothing to keep on screen yet, or a copy that never arrived, so the reason replaces the loading state.
          if (!hasOptions.current || (copyFrom !== null && !copied.current)) setLoadError(contextChangedMessage);
          return undefined;
        }
        return detailRequest.then((nextDetail) => {
          if (controller.signal.aborted) return;
          if (nextDetail) reload(nextDetail);
          else {
            autoCode.current = true;
            const value = blankDraft(nextOptions.nextCode ?? '');
            setDraft(value);
            setBaseline(value);
            if (!copyFrom) return undefined;
            return loadCenter(copyFrom, controller.signal).then((source) => {
              if (controller.signal.aborted) return;
              if (source.periodId !== nextOptions.periodId) {
                // The source was read in another period; its values would be saved into this period's record.
                setLoadError(contextChangedMessage);
                return;
              }
              const original = draftOf(source);
              // A warehouse belongs to one center only; notes and messages belong to the original.
              setDraft({
                ...original,
                code: value.code,
                name: copiedName(original.name, 200),
                status: 'active',
                statusReason: '',
                tafsiliCode: '',
                tafsiliTitle: '',
                tafsiliSecondTitle: '',
                tafsiliClassification: '',
                tafsiliParentCode: '',
                tafsiliCurrency: '',
                warehouseIds: [],
                dockPairs: [],
                docks: original.docks.map((dock) => ({ ...dock, id: null })),
                notes: [],
                messages: [],
              });
              copied.current = true;
              setCopying(false);
            });
          }
          return undefined;
        });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setLoadError(storageErrors(error, false)[0] ?? null);
        setErrors(storageErrors(error, false));
      });
    return () => controller.abort();
  }, [centerId, attempt, failed, adopt, reload]);

  // Regions and warehouses may change in another tab; the edited draft is left alone.
  useStorageChanges(() => {
    loadOptions().then(adopt, (error: unknown) => void failed(error));
  });

  // History feeds its two tabs, the count on the tab and the "last change" of the side panel.
  const version = detail?.rowVersion;
  useEffect(() => {
    if (!centerId) return undefined;
    const controller = new AbortController();
    loadHistory(centerId, controller.signal).then(
      (entries) => {
        if (!controller.signal.aborted) setHistory({ entries, error: null });
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setHistory({ entries: null, error: storageErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [centerId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(centersRoute);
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
  if (!options || (centerId ? !detail : copying)) return <LoadingState label="در حال دریافت مرکز نگهداری…" />;

  const allowsWrites = detail?.allowsWrites ?? options.allowsWrites;
  const periodId = options.periodId;
  // After the first save the record exists, so what is written from now on needs the edit permission, not create.
  const storedId = centerId ?? detail?.id ?? null;
  const readOnly = !allowsWrites || !(storedId ? canEdit : canCreate) || stale !== null;
  const codeLocked = detail?.codeLocked ?? false;
  const usedWarehouseIds = detail?.usedWarehouseIds ?? [];
  const savedAttachments = (detail?.attachments ?? []).filter((item) => !removed.includes(item.id));
  const change = (patch: Partial<CenterDraft>) => {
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
    else setErrors(storageErrors(error, true));
    setFailure(storageErrors(error, true)[0] ?? null);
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
  const syncAttachments = async (id: string, periodId: string, deleted: Set<string>) => {
    for (const attachmentId of removed) {
      await removeAttachment(id, periodId, attachmentId);
      deleted.add(attachmentId);
      setRemoved((current) => current.filter((item) => item !== attachmentId));
    }
    for (const item of pending) {
      await uploadAttachment(id, periodId, item.id, item.file);
      setPending((current) => current.filter((entry) => entry.id !== item.id));
    }
  };

  const missing = missingFields(draft);

  const save = (after: After, discard = false) =>
    run(async () => {
      // Both leave this form: what was typed but not sent goes only if the user says so.
      if (after !== 'stay' && (unsentChat || unsentNote) && !discard) {
        setDiscardFor(after);
        return;
      }
      // A stored record with nothing changed has nothing to write.
      if (centerId && !dirty && !unsentChat && !unsentNote) {
        if (after === 'new') openInNewTab(`${centersRoute}/new`);
        else if (after === 'close') setLeaving('now');
        else setMessage('تغییری برای ذخیره نیست.');
        return;
      }
      if (incompleteMessage) {
        setTab('main');
        setErrors([incompleteMessage]);
        return;
      }
      if (missing.length > 0) {
        setTab('main');
        setErrors([`برای ذخیره این موارد را پر کنید: ${missing.join('، ')}`]);
        return;
      }
      if (tafsiliOn && (!draft.tafsiliCode.trim() || !draft.tafsiliTitle.trim())) {
        setTab('taf');
        setErrors(['تفصیلی فعال شده است؛ کد و عنوان آن را بنویسید یا آن را خاموش کنید.']);
        return;
      }
      // A new record whose files failed is already stored: saving again updates it instead of adding a second one.
      const id = centerId ?? detail?.id ?? null;
      // An untouched suggested code is left to the server, so two people who saw the same one both get saved.
      const auto = !id && autoCode.current;
      const result = await saveCenter(id, periodId, detail?.rowVersion ?? null, auto ? { ...draft, code: '' } : draft);
      const reassigned = auto && result.code !== draft.code ? reassignedCode(draft.code, result.code) : '';
      storageChanged();
      // Stored: whatever fails from here on, a retry must update this record with its new version.
      rebase(result);
      const hasFiles = pending.length > 0 || removed.length > 0;
      if (hasFiles) {
        const deleted = new Set<string>();
        try {
          await syncAttachments(result.id, periodId, deleted);
        } catch (error) {
          if (failed(error)) return;
          // The code that was stored instead is still news, even though the files did not all arrive.
          const problems = [reassigned, 'مرکز ذخیره شد، ولی پیوست‌ها کامل ذخیره نشدند.', ...storageErrors(error, true)].filter(Boolean);
          // Some changes may have reached the server, so the attachment list is read again.
          await loadCenter(result.id).then(
            (fresh) => {
              rebase({ ...result, attachments: fresh.attachments });
              const stored = new Set(fresh.attachments.map((item) => item.id));
              setPending((current) => current.filter((entry) => !stored.has(entry.id)));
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
      if (centerId) {
        show(hasFiles ? await loadCenter(centerId) : result);
        setSaved(true);
        setMessage('');
        if (after === 'new') openInNewTab(`${centersRoute}/new`);
        // Closed by the effect below, after the form is registered as clean.
        if (after === 'close') setLeaving('now');
        return;
      }
      if (after === 'new') {
        const next = await loadOptions();
        autoCode.current = true;
        const value = blankDraft(adopt(next) ? next.nextCode ?? '' : '');
        setDetail(null);
        setDraft(value);
        setBaseline(value);
        setTafsiliOn(false);
        setGeneration((current) => current + 1);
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
      if (after === 'stay') navigate(`${centersRoute}/${result.id}`);
      // Without tabs the record page simply replaces this one.
      if (after === 'stay' && !tabs) return;
      setLeaving(after === 'stay' ? 'whenHidden' : 'now');
    });
  saveAndClose.current = () => void save('close');

  const confirmDelete = () =>
    run(async () => {
      if (!detail) return;
      await deleteCenter(detail.id, periodId, detail.rowVersion);
      setDialog(null);
      setBaseline(draft);
      setPending([]);
      setRemoved([]);
      storageChanged();
      closeThisTab();
    });

  const createWarehouse = async (name: string) => {
    let created = false;
    await run(async () => {
      const added = await addWarehouse(periodId, options.nextWarehouseCode ?? '', name);
      // The warehouse exists now; a failed refresh must not make the user create it again.
      change({ warehouseIds: [...draft.warehouseIds.filter(Boolean), added.id] });
      setOptions((current) => (current ? { ...current, warehouses: [...current.warehouses, added] } : current));
      storageChanged();
      created = true;
      adopt(await loadOptions());
    });
    return created;
  };

  const addFiles = (files: File[]) => {
    if (readOnly) return;
    // Uploading needs the edit permission, also for a center that is being created.
    if (!canEdit) {
      setMessage('برای افزودن پیوست، مجوز ویرایش مرکز نگهداری لازم است.');
      return;
    }
    if (busy) {
      setMessage('تا پایان ذخیره صبر کنید و دوباره فایل را اضافه کنید.');
      return;
    }
    if (files.some((file) => file.size > maxAttachmentBytes || file.size === 0)) {
      setMessage('اندازهٔ هر پیوست حداکثر ۵ مگابایت است و فایل خالی پذیرفته نمی‌شود.');
    }
    const accepted = files
      .filter((file) => file.size > 0 && file.size <= maxAttachmentBytes)
      // The id stays with the file, so sending it again after a lost answer stores it once.
      .map((file) => ({ id: newUploadId(), file }));
    if (savedAttachments.length + pending.length + accepted.length > maxAttachments) {
      setMessage(`هر مرکز حداکثر ${fa(maxAttachments)} پیوست دارد.`);
      return;
    }
    setPending((current) => [...current, ...accepted]);
  };
  const removeFile = (id: string) => {
    if (pending.some((item) => item.id === id)) setPending((current) => current.filter((item) => item.id !== id));
    else setRemoved((current) => [...current, id]);
  };

  const setTafsili = (value: boolean) => {
    setTafsiliOn(value);
    change(
      value
        ? { tafsiliTitle: draft.tafsiliTitle || draft.name }
        : { tafsiliCode: '', tafsiliTitle: '', tafsiliSecondTitle: '', tafsiliClassification: '', tafsiliParentCode: '', tafsiliCurrency: '' },
    );
  };

  const canSave = !readOnly && !busy;
  const section = tab === 'main' ? `grid-${sub}` : tab === 'notes' || tab === 'files' || tab === 'taf' ? tab : null;
  // Why writing is off, said on the buttons it turns off.
  const noWrite = !allowsWrites
    ? 'دورهٔ مالی بسته است و فقط خواندنی است.'
    : !(storedId ? canEdit : canCreate)
      ? `دسترسی ${storedId ? 'ویرایش' : 'ایجاد'} ندارید.`
      : stale !== null
        ? 'این رکورد در جای دیگری تغییر کرده است.'
        : undefined;
  const stillNew = centerId === null ? 'در حال تعریف رکورد جدید هستید.' : undefined;
  const discardAndReload = () => {
    setConfirmReload(false);
    setDraft(baseline);
    // The toggle belongs to the fields that are restored, not to what was typed.
    setTafsiliOn(baseline.tafsiliCode !== '' || baseline.tafsiliTitle !== '');
    setPending([]);
    setRemoved([]);
    setUnsentChat(false);
    setUnsentNote(false);
    setGeneration((current) => current + 1);
    setAttempt((value) => value + 1);
  };
  const savedStatus = detail?.status ?? 'active';
  const status = statusChoices.find((choice) => choice.value === draft.status) ?? statusChoices[0]!;
  const region = regionTree(options.regions).find((item) => item.id === draft.regionId);
  const historyCount = history.entries?.reduce((sum, entry) => sum + entry.changes.length, 0) ?? 0;
  const hasDependents =
    detail !== null &&
    (detail.warehouseIds.length > 0 || detail.docks.length > 0 || detail.tafsiliCode !== '' || detail.tafsiliTitle !== '' ||
      detail.notes.length > 0 || detail.messages.length > 0 || detail.attachments.length > 0);

  const askDelete = () => {
    setErrors([]);
    if (hasDependents) {
      const parts = [
        detail.warehouseIds.length > 0 && 'انبارِ متصل',
        detail.docks.length > 0 && 'جایگاه',
        (detail.tafsiliCode || detail.tafsiliTitle) && 'تفصیلی',
        (detail.notes.length || detail.messages.length || detail.attachments.length) > 0 && 'سابقه (یادداشت، گفتگو یا پیوست)',
      ].filter(Boolean);
      setMessage(`حذف نمی‌شود، چون این مرکز این وابسته‌ها را دارد: ${parts.join('، ')}.`);
      return;
    }
    setDialog('delete');
  };

  askDeleteRef.current = canDelete && allowsWrites ? askDelete : null;

  const tabItems: { id: TabId; label: string; count?: number }[] = [
    { id: 'main', label: 'اطلاعات اصلی' },
    { id: 'log', label: 'تاریخچهٔ وضعیت' },
    { id: 'audit', label: 'سوابق تغییرات', ...(historyCount ? { count: historyCount } : {}) },
    { id: 'chat', label: 'مکالمات', ...(draft.messages.length ? { count: draft.messages.length } : {}) },
    { id: 'notes', label: 'یادداشت‌ها', ...(draft.notes.length ? { count: draft.notes.length } : {}) },
    { id: 'files', label: 'پیوست‌ها', ...(savedAttachments.length + pending.length ? { count: savedAttachments.length + pending.length } : {}) },
    { id: 'proc', label: 'فرآیندهای مرتبط' },
    { id: 'taf', label: 'اطلاعات تفصیلی' },
    { id: 'links', label: 'تفصیلی‌های مرتبط' },
  ];
  // A record that is not stored yet shows only what can be filled in for it.
  const shownTabs = centerId || detail ? tabItems : tabItems.filter((item) => item.id === 'main' || item.id === 'notes' || item.id === 'links');
  const newRecordHistory: HistoryState = centerId ? history : { entries: [], error: null };

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? (
        <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">
          دورهٔ مالی بسته است. این مرکز فقط خواندنی است.
        </div>
      ) : null}
      {stale === 'changed' ? (
        <Alert tone="warning" action={<Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>بارگذاری نسخهٔ تازه</Button>}>
          این مرکز بعد از باز شدن این تب، در جای دیگری تغییر کرده است و تغییر شما ذخیره نشد.
          <StaleChanges
            mine={draft}
            load={async () => draftOf(await loadCenter(centerId ?? detail?.id ?? ''))}
            fields={[
              ['code', 'کد'],
              ['name', 'نام'],
              ['status', 'وضعیت', (value) => statusLabel[value as CenterStatus]],
              ['statusReason', 'دلیل وضعیت'],
              ['regionId', 'بخش', (value) => regionTree(options.regions).find((item) => item.id === value)?.name ?? '—'],
              ['keeperName', 'انباردار'],
              ['phone', 'تلفن'],
              ['postalCode', 'کد پستی'],
              ['address', 'نشانی'],
              ['tafsiliCode', 'کد تفصیلی'],
              ['tafsiliTitle', 'عنوان تفصیلی'],
              ['tafsiliSecondTitle', 'عنوان تفصیلی دوم'],
              ['tafsiliClassification', 'طبقه‌بندی تفصیلی'],
              ['tafsiliParentCode', 'کد تفصیلی بالاتر'],
              ['tafsiliCurrency', 'ارز تفصیلی'],
              ['warehouseIds', 'انبارهای مرکز'],
              ['docks', 'بارانداز‌ها'],
              ['dockPairs', 'اتصال بارانداز به انبار'],
              ['notes', 'یادداشت‌ها'],
              ['messages', 'پیام‌ها'],
            ]}
          />
        </Alert>
      ) : null}
      {stale === 'gone' ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={() => { guard.markClean(); setBaseline(draft); setPending([]); setRemoved([]); closeThisTab(); }}>بستن تب</Button>}>
          این مرکز حذف شده است.
        </Alert>
      ) : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error" action={loadError ? <Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>تلاش دوباره</Button> : undefined}>
          {errors.map((text) => (
            <span key={text} className="block">
              {text}
            </span>
          ))}
        </Alert>
      ) : null}

      <div className="panel">
        <div className="hd">
          <span className="hd-badge" aria-hidden="true">{draft.code ? fa(draft.code) : '—'}</span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.name || 'مرکز نگهداری جدید'}</h1>
            <div className="hd-meta">
              <span>انبار ‹ اطلاعات پایه</span>
              <span>کد {draft.code ? fa(draft.code) : '—'}</span>
              <span>{region ? region.path.replaceAll(' / ', ' ‹ ') : 'بدون بخش'}</span>
              <span>{statusLabel[status.value]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[#fff6df] px-2.5 py-1 text-xs text-[var(--sc-warn)]">تغییرات ذخیره نشده</span> : null}
        </div>
        <div className="bar anchor">
          {picking ? (
            <OpenPicker
              label="مراکز نگهداری"
              load={async (signal) => (await loadCenters(signal)).items}
              onOpen={(id) => {
                setPicking(false);
                openInNewTab(`${centersRoute}/${id}`);
              }}
              onNew={canCreate && allowsWrites ? () => openInNewTab(`${centersRoute}/new`) : undefined}
              onClose={closePicker}
            />
          ) : null}
          <Toolbar
            kind="form"
            label="عملیات فرم"
            actions={{
              open: { run: () => setPicking(true) },
              new: { run: () => openInNewTab(`${centersRoute}/new`), disabled: centerId === null || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              edit: {
                label: 'ویرایش بخش جاری',
                run: () => section && toggleLock(section),
                pressed: section !== null && !locked(section),
                disabled: section === null || readOnly,
                reason: section === null ? 'این زبانه مورد قفل‌شونده ندارد.' : noWrite,
              },
              save: { run: () => void save('stay'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${centersRoute}/new?from=${centerId}`), disabled: !centerId || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: askDelete, disabled: !centerId || !canDelete || !allowsWrites || busy || stale !== null, reason: stillNew ?? noWrite },
              print: { run: () => setPrinting(true), disabled: !centerId, pressed: printing },
              reload: { run: () => (dirty || unsentChat || unsentNote ? setConfirmReload(true) : setAttempt((value) => value + 1)), disabled: !centerId || busy, reason: stillNew },
              changes: { run: () => setMessage('اعلان جدیدی نیست.') },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              back: { run: () => navigate(centersRoute) },
              ...statusActions({
                stored: centerId !== null,
                current: draft.status,
                locked: readOnly || busy,
                allowed: (value) => (canDeactivate || value === savedStatus) && !(value === 'inactive' && usedWarehouseIds.length > 0),
                choose: (value) => {
                  setTab('main');
                  change({ status: value });
                },
              }),
              help: { run: () => setMessage('فیلدهای ستاره‌دار الزامی‌اند. Ctrl+S ذخیره، Alt+Shift+N ذخیره و جدید، Alt+C ذخیره و بستن، Alt+N جدید، Alt+1 تا Alt+9 تب‌ها.') },
            }}
          />
        </div>
      </div>

      <div className="flex flex-col">
        <section className="panel min-h-[640px] min-w-0">
          <TabList<TabId> idBase={tabsId} label="بخش‌های فرم" items={shownTabs} value={tab} onSelect={setTab} />
          <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${tab}`} className="px-[22px] py-[18px]">
            {section !== null && tab !== 'main' ? <LockBar title={section === 'files' ? 'پیوست‌ها' : section === 'notes' ? 'یادداشت‌ها' : section === 'taf' ? 'اطلاعات تفصیلی' : 'اقلام'} locked={locked(section)} disabled={readOnly} onToggle={() => toggleLock(section)} /> : null}
            <fieldset disabled={(readOnly || busy) && tab !== 'log' && tab !== 'audit'}>
              {tab === 'main' ? (
                <MainTab
                  sub={sub}
                  setSub={setSub}
                  locked={locked(`grid-${sub}`)}
                  toggleLock={() => toggleLock(`grid-${sub}`)}
                  draft={draft}
                  options={options}
                  centerId={centerId}
                  savedStatus={savedStatus}
                  codeLocked={codeLocked}
                  usedWarehouseIds={usedWarehouseIds}
                  canCreate={(canAddWarehouse ?? canCreate) && !readOnly}
                  change={change}
                  notify={setMessage}
                  createWarehouse={createWarehouse}
                  openRegions={() => navigate('/inventory/regions')}
                  reloadOptions={reloadOptions}
                />
              ) : null}
              {tab === 'log' ? <StatusLogTab history={newRecordHistory} /> : null}
              {tab === 'audit' ? <AuditTab history={newRecordHistory} /> : null}
              {/* Kept mounted, so text that was not sent or saved survives a tab switch. */}
              <div key={`chat:${centerId}:${generation}`} hidden={tab !== 'chat'}>
                <ChatTab draft={draft} change={change} onUnsent={setUnsentChat} />
              </div>
              <div key={`notes:${centerId}:${generation}`} hidden={tab !== 'notes'}>
                <NotesTab draft={draft} change={change} notify={setMessage} onUnsent={setUnsentNote} locked={locked('notes')} />
              </div>
              {tab === 'files' ? <FilesTab canUpload={canEdit} locked={locked('files')} centerId={centerId ?? detail?.id ?? null} saved={savedAttachments} pending={pending} onAdd={addFiles} onRemove={removeFile} /> : null}
              {tab === 'taf' ? (
                <fieldset disabled={locked('taf')}>
                <TafsiliTab
                  draft={draft}
                  change={change}
                  enabled={tafsiliOn}
                  setEnabled={setTafsili}
                  parents={options.centers.filter((item) => item.id !== centerId && item.tafsiliCode !== '')}
                />
                </fieldset>
              ) : null}
              {tab === 'links' ? <LinksTab /> : null}
            </fieldset>
            {/* Outside the fieldset: opening a related record changes nothing, so it works in a read-only form too. */}
            {tab === 'proc' ? (
              <div className="flex flex-col gap-4">
                <RelatedWarehouses
                  warehouses={options.warehouses.filter((warehouse) => detail?.warehouseIds.includes(warehouse.id))}
                  onOpen={(id) => openInNewTab(`/inventory/warehouses/${id}`)}
                />
                <ProcessTab />
              </div>
            ) : null}
          </div>
        </section>

      </div>

      <p role="status" className={message ? 'text-[var(--sc-danger)]' : saved ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>
        {message || (saved ? 'ذخیره شد.' : '')}
      </p>

      <DiscardDialog
        open={discardFor !== null}
        onConfirm={() => {
          const after = discardFor;
          setDiscardFor(null);
          if (after) void save(after, true);
        }}
        onCancel={() => setDiscardFor(null)}
      />

      {printing && centerId ? (
        <PrintDialog
          profile={centersPrint}
          layoutId="card"
          scopes={[
            { id: 'one', label: `همین ${centersPrint.noun}`, ids: [centerId], recordId: centerId },
            { id: 'all', label: 'همهٔ فهرست', ids: null, recordId: centerId },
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
        open={dialog === 'delete'}
        tone="danger"
        title={`حذف مرکز «${detail?.name ?? ''}»`}
        description="این مرکز برای همیشه حذف می‌شود."
        confirmLabel="حذف"
        busy={busy}
        onConfirm={confirmDelete}
        onCancel={() => setDialog(null)}
      >
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
