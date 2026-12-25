import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { contextChangedMessage, newUploadId, statusLabel } from '../storage/api';
import { storageChanged } from '../storage/changes';
import { fa, statusChoices } from '../storage/formModel';
import { TabList } from '../storage/formParts';
import { AuditTab, ChatTab, FilesTab, NotesTab, ProcessTab, StatusLogTab, type HistoryState, type PendingFile } from '../storage/FormTabs';
import { Icon } from '../storage/icons';
import { requestPrint } from '../storage/printModel';
import { useShortcuts } from '../storage/shortcuts';
import { Toolbar } from '../storage/Toolbar';
import {
  deleteUnit,
  loadUnit,
  loadUnitHistory,
  loadUnitOptions,
  removeUnitAttachment,
  saveUnit,
  unitAttachmentUrl,
  unitErrors,
  unitsRoute,
  uploadUnitAttachment,
  type UnitDetail,
  type UnitDraft,
  type UnitOptions,
} from './api';
import '../storage/storage.css';

export type UnitFormProps = {
  /** Null for a new unit. */
  unitId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'log' | 'audit' | 'chat' | 'notes' | 'proc';
const maxAttachmentBytes = 5 * 1024 * 1024;
const maxAttachments = 20;

const blankDraft = (): UnitDraft => ({ name: '', shortName: '', dimension: '', status: 'active', statusReason: '', notes: [], messages: [] });
const draftOf = (detail: UnitDetail): UnitDraft => ({
  name: detail.name,
  shortName: detail.shortName,
  dimension: detail.dimension,
  status: detail.status,
  statusReason: detail.statusReason,
  notes: detail.notes,
  messages: detail.messages,
});

/** What the server would store, so spaces alone are not a change. */
const comparable = (draft: UnitDraft) =>
  JSON.stringify({ ...draft, name: draft.name.trim(), shortName: draft.shortName.trim(), statusReason: draft.statusReason.trim() });

export function UnitForm({ unitId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: UnitFormProps) {
  const navigate = useNavigate();
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const location = useLocation();
  /** Set by the list's delete command: the record opens here and asks before it is removed. */
  const deleteAsked = new URLSearchParams(location.search).has('delete');
  const askDeleteRef = useRef<(() => void) | null>(null);
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);

  const [options, setOptions] = useState<UnitOptions | null>(null);
  const [detail, setDetail] = useState<UnitDetail | null>(null);
  const [draft, setDraft] = useState<UnitDraft>(blankDraft);
  const [baseline, setBaseline] = useState<UnitDraft>(blankDraft);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [stale, setStale] = useState<'changed' | 'gone' | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<TabId>('main');
  const [attempt, setAttempt] = useState(0);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  const [dialog, setDialog] = useState<'delete' | null>(null);
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState<PendingFile[]>([]);
  const [removed, setRemoved] = useState<string[]>([]);
  /** Counts «ذخیره و جدید», so the editors kept mounted start empty for the next unit. */
  const [generation, setGeneration] = useState(0);
  const tabsId = useId();
  /** `now`: close this tab; `whenHidden`: close it once the record's own tab is active. */
  const [leaving, setLeaving] = useState<'now' | 'whenHidden' | null>(null);
  const [failure, setFailure] = useState<string | null>(null);

  const dirty = comparable(draft) !== comparable(baseline) || pending.length > 0 || removed.length > 0;
  const title = unitId ? `واحد سنجش ${detail?.name ?? ''}`.trim() : 'واحد سنجش جدید';
  useDocumentTitle(title);
  const [unsentChat, setUnsentChat] = useState(false);
  const [unsentNote, setUnsentNote] = useState(false);
  const guard = useFormGuard({ dirty: (dirty || unsentChat || unsentNote) && leaving === null, saving: busy, errorMessage: failure, title });

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );
  /** The record a «new» form has already stored, so reloading it does not blank the form. */
  const stored = useRef<string | null>(null);
  stored.current = detail?.id ?? null;
  /** The period this form was opened in; writes never follow another browser tab to a different one. */
  const openedPeriod = useRef<string | null>(null);
  /** The latest draft, so a late refresh can tell that the user typed in the meantime. */
  const latestDraft = useRef(draft);
  latestDraft.current = draft;

  /** Takes over what the server stored; files still waiting to be uploaded or removed are kept. */
  const rebase = useCallback((next: UnitDetail) => {
    const value = draftOf(next);
    setDetail(next);
    setDraft(value);
    setBaseline(value);
  }, []);
  const show = useCallback((next: UnitDetail) => {
    rebase(next);
    setPending([]);
    setRemoved([]);
  }, [rebase]);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    setStale(null);
    setErrors([]);
    setFailure(null);
    const recordId = unitId ?? stored.current;
    const draftAtStart = latestDraft.current;
    loadUnitOptions(controller.signal)
      .then(async (next) => {
        if (controller.signal.aborted) return;
        if (openedPeriod.current !== null && next.periodId !== openedPeriod.current) {
          setErrors([contextChangedMessage]);
          return;
        }
        openedPeriod.current = next.periodId;
        const record = recordId ? await loadUnit(recordId, controller.signal) : null;
        if (controller.signal.aborted) return;
        setOptions(next);
        if (!record) return;
        if (latestDraft.current !== draftAtStart) setMessage('هنگام تازه‌سازی تغییری دادید؛ نسخهٔ تازه جایگزین نشد.');
        else rebase(record);
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setLoadError(unitErrors(error, false)[0] ?? null);
        setErrors(unitErrors(error, false));
      });
    return () => controller.abort();
  }, [unitId, attempt, failed, rebase]);

  // History feeds its two tabs and the count on the tab.
  const version = detail?.rowVersion;
  useEffect(() => {
    if (!unitId) return undefined;
    const controller = new AbortController();
    loadUnitHistory(unitId, controller.signal).then(
      (entries) => {
        if (!controller.signal.aborted) setHistory({ entries, error: null });
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setHistory({ entries: null, error: unitErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [unitId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(unitsRoute);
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
  if (!options || (unitId && !detail)) return <LoadingState label="در حال دریافت واحد سنجش…" />;

  const allowsWrites = detail?.allowsWrites ?? options.allowsWrites;
  const periodId = options.periodId;
  const readOnly = !allowsWrites || !(unitId ? canEdit : canCreate) || stale !== null;
  const savedAttachments = (detail?.attachments ?? []).filter((item) => !removed.includes(item.id));
  const change = (patch: Partial<UnitDraft>) => {
    setSaved(false);
    setMessage('');
    setDraft((current) => ({ ...current, ...patch }));
  };

  const report = (error: unknown) => {
    if (failed(error)) return;
    if (error instanceof ApiError && error.problemCode === 'inventory_concurrency_conflict') setStale('changed');
    else if (error instanceof ApiError && error.problemCode === 'storage_not_found') setStale('gone');
    else setErrors(unitErrors(error, true));
    setFailure(unitErrors(error, true)[0] ?? null);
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
      await removeUnitAttachment(id, periodId, attachmentId);
      deleted.add(attachmentId);
      setRemoved((current) => current.filter((item) => item !== attachmentId));
    }
    for (const item of pending) {
      await uploadUnitAttachment(id, periodId, item.id, item.file);
      setPending((current) => current.filter((entry) => entry.id !== item.id));
    }
  };

  const missing = [
    !draft.name.trim() && 'عنوان',
    !draft.dimension && 'بعد سنجش',
    draft.status !== 'active' && !draft.statusReason.trim() && 'دلیل تغییر وضعیت',
  ].filter(Boolean);

  const save = (after: After) =>
    run(async () => {
      // Closing would drop the composers' text without asking.
      if (after === 'close' && (unsentChat || unsentNote)) {
        setErrors(['متن ارسال‌نشدهٔ گفتگو یا یادداشت دارید؛ پیش از ادامه آن را ثبت یا پاک کنید.']);
        return;
      }
      if (missing.length > 0) {
        setTab('main');
        setErrors([`برای ذخیره این موارد را پر کنید: ${missing.join('، ')}`]);
        return;
      }
      // A new record whose files failed is already stored: saving again updates it instead of adding a second one.
      const result = await saveUnit(unitId ?? detail?.id ?? null, periodId, detail?.rowVersion ?? null, draft);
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
          const problems = ['واحد ذخیره شد، ولی پیوست‌ها کامل ذخیره نشدند.', ...unitErrors(error, true)];
          // Some changes may have reached the server, so the attachment list is read again.
          await loadUnit(result.id).then(
            (fresh) => {
              rebase({ ...result, attachments: fresh.attachments });
              const uploaded = new Set(fresh.attachments.map((item) => item.id));
              setPending((current) => current.filter((entry) => !uploaded.has(entry.id)));
            },
            (reloadError: unknown) => {
              if (failed(reloadError)) return;
              rebase({ ...result, attachments: result.attachments.filter((item) => !deleted.has(item.id)) });
              problems.push('فهرست پیوست‌ها دوباره خوانده نشد؛ صفحه را تازه کنید.');
            },
          );
          setErrors(problems);
          setFailure(problems[0] ?? null);
          return;
        }
      }
      if (unitId) {
        show(hasFiles ? await loadUnit(unitId) : result);
        setSaved(true);
        setMessage('');
        if (after === 'new') navigate(`${unitsRoute}/new`);
        // Closed by the effect above, after the form is registered as clean.
        if (after === 'close') setLeaving('now');
        return;
      }
      if (after === 'new') {
        const next = await loadUnitOptions();
        // The unit is stored; only the empty form is withheld from another period.
        if (next.periodId !== openedPeriod.current) {
          setSaved(true);
        setMessage('');
          setErrors([contextChangedMessage]);
          return;
        }
        const value = blankDraft();
        setOptions(next);
        setDetail(null);
        setDraft(value);
        setBaseline(value);
        setPending([]);
        setRemoved([]);
        setGeneration((current) => current + 1);
        setSaved(true);
        setMessage('');
        setTab('main');
        return;
      }
      if (after === 'stay') navigate(`${unitsRoute}/${result.id}`);
      // Without tabs the record page simply replaces this one.
      if (after === 'stay' && !tabs) return;
      setLeaving(after === 'stay' ? 'whenHidden' : 'now');
    });

  const confirmDelete = () =>
    run(async () => {
      if (!detail) return;
      await deleteUnit(detail.id, periodId, detail.rowVersion);
      setDialog(null);
      setBaseline(draft);
      setPending([]);
      setRemoved([]);
      storageChanged();
      closeThisTab();
    });

  const addFiles = (files: File[]) => {
    if (readOnly) return;
    // Uploading needs the edit permission, also for a center that is being created.
    if (!canEdit) {
      setMessage('برای افزودن پیوست، مجوز ویرایش واحد سنجش لازم است.');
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
      setMessage(`هر واحد حداکثر ${fa(maxAttachments)} پیوست دارد.`);
      return;
    }
    setPending((current) => [...current, ...accepted]);
  };
  const removeFile = (id: string) => {
    if (pending.some((item) => item.id === id)) setPending((current) => current.filter((item) => item.id !== id));
    else setRemoved((current) => [...current, id]);
  };

  const canSave = !readOnly && !busy && (unitId === null || dirty);
  const savedStatus = detail?.status ?? 'active';
  const status = statusChoices.find((choice) => choice.value === draft.status) ?? statusChoices[0]!;
  const code = detail?.code ?? options.nextCode;
  const historyCount = history.entries?.reduce((sum, entry) => sum + entry.changes.length, 0) ?? 0;

  const askDelete = () => {
    setErrors([]);
    if (detail && (detail.notes.length || detail.messages.length || detail.attachments.length)) {
      setMessage('حذف نمی‌شود، چون این واحد سابقه (یادداشت، گفتگو یا پیوست) دارد.');
      return;
    }
    setDialog('delete');
  };
  askDeleteRef.current = canDelete && allowsWrites ? askDelete : null;

  const attachmentCount = savedAttachments.length + pending.length;
  const noteCount = draft.notes.length + attachmentCount;
  const tabItems: { id: TabId; label: string; count?: number }[] = [
    { id: 'main', label: 'اطلاعات اصلی' },
    { id: 'log', label: 'تاریخچهٔ وضعیت' },
    { id: 'audit', label: 'سوابق تغییرات', ...(historyCount ? { count: historyCount } : {}) },
    { id: 'chat', label: 'گفتگو', ...(draft.messages.length ? { count: draft.messages.length } : {}) },
    { id: 'notes', label: 'یادداشت و پیوست', ...(noteCount ? { count: noteCount } : {}) },
    { id: 'proc', label: 'فرآیندها' },
  ];
  const newRecordHistory: HistoryState = unitId ? history : { entries: [], error: null };

  return (
    <div className="sc" ref={root}>
      <span className="text-xs text-[var(--sc-muted)]">انبار ‹ اطلاعات پایه ‹ معرفی</span>

      {!allowsWrites ? (
        <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">
          دورهٔ مالی بسته است. این واحد فقط خواندنی است.
        </div>
      ) : null}
      {stale === 'changed' ? (
        <Alert tone="warning" action={<Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>بارگذاری نسخهٔ تازه</Button>}>
          این واحد بعد از باز شدن این تب، در جای دیگری تغییر کرده است و تغییر شما ذخیره نشد.
        </Alert>
      ) : null}
      {stale === 'gone' ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={() => { guard.markClean(); setBaseline(draft); setPending([]); setRemoved([]); closeThisTab(); }}>بستن تب</Button>}>
          این واحد حذف شده است.
        </Alert>
      ) : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error">
          {errors.map((text) => (
            <span key={text} className="block">
              {text}
            </span>
          ))}
        </Alert>
      ) : null}

      <div className="panel">
        <div className="hd">
          <span className="flex size-11 items-center justify-center rounded-xl bg-[var(--sc-tint)] text-[var(--sc-teal)]">
            <Icon name="boxes" size={22} />
          </span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.name || 'واحد سنجش جدید'}</h1>
            <div className="flex flex-wrap items-center gap-4 text-xs text-[var(--sc-muted)]">
              <span>کد {fa(code)}</span>
              <span className={`inline-flex items-center gap-1.5 sc-status-${status.value}`}>
                <Icon name={status.icon} size={14} stroke={2} />
                {statusLabel[status.value]}
              </span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[var(--sc-mark-soft)] px-2.5 py-1 text-xs text-[var(--sc-warn)]">تغییرات ذخیره نشده</span> : null}
        </div>
        <div className="bar">
          <Toolbar
            kind="form"
            label="عملیات فرم"
            actions={{
              new: { run: () => navigate(`${unitsRoute}/new`), disabled: unitId === null || !canCreate || !allowsWrites },
              save: { run: () => void save('stay'), disabled: !canSave },
              delete: { run: askDelete, disabled: !unitId || !canDelete || !allowsWrites || busy || stale !== null },
              print: { run: () => { requestPrint({ kind: 'units', ids: null, layoutId: 'card', recordId: unitId }); navigate(`${unitsRoute}/print`); }, disabled: !unitId },
              // Reading the record again would drop unsaved work, so it waits for a clean form.
              reload: { run: () => setAttempt((value) => value + 1), disabled: !unitId || dirty || unsentChat || unsentNote || busy },
              changes: { run: () => setMessage('اعلان جدیدی نیست.') },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              back: { run: () => navigate(unitsRoute) },
              help: { run: () => setMessage('فیلدهای ستاره‌دار الزامی‌اند. Ctrl+S ذخیره، Alt+Shift+N ذخیره و جدید، Alt+C ذخیره و بستن، Alt+N جدید، Alt+1 تا Alt+9 تب‌ها.') },
            }}
          />
        </div>
      </div>

      <section className="panel min-h-[420px] min-w-0">
        <TabList<TabId> idBase={tabsId} label="بخش‌های فرم" items={tabItems} value={tab} onSelect={setTab} />
        <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${tab}`} className="px-[22px] py-[18px]">
          <fieldset disabled={(readOnly || busy) && tab !== 'log' && tab !== 'audit'}>
            {tab === 'main' ? (
              <div className="grid max-w-3xl gap-3.5 md:grid-cols-2">
                <label className="l">
                  عنوان *
                  <input className="in" maxLength={100} value={draft.name} onChange={(event) => change({ name: event.target.value })} />
                </label>
                <label className="l">
                  عنوان اختصار
                  <input className="in" maxLength={20} value={draft.shortName} onChange={(event) => change({ shortName: event.target.value })} />
                </label>
                <label className="l">
                  بعد سنجش *
                  <select className="in" value={draft.dimension} onChange={(event) => change({ dimension: event.target.value })}>
                    <option value="">انتخاب بعد سنجش</option>
                    {options.dimensions.map((item) => (
                      <option key={item.key} value={item.key}>
                        {item.title}
                      </option>
                    ))}
                  </select>
                </label>
                <div className="flex flex-col gap-[5px]">
                  <span className="l">وضعیت</span>
                  <div className="seg" role="group" aria-label="وضعیت">
                    {statusChoices.map((choice) => (
                      <button
                        key={choice.value}
                        type="button"
                        aria-pressed={draft.status === choice.value}
                        disabled={!canDeactivate && choice.value !== savedStatus}
                        onClick={() => change({ status: choice.value })}
                      >
                        <Icon name={choice.icon} size={16} stroke={2} className={`sc-status-${choice.value}`} />
                        {choice.label}
                      </button>
                    ))}
                  </div>
                </div>
                {draft.status !== 'active' ? (
                  <label className="l md:col-span-2">
                    دلیل تغییر وضعیت *
                    <input className="in" maxLength={500} value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
                  </label>
                ) : null}
              </div>
            ) : null}
            {tab === 'log' ? <StatusLogTab history={newRecordHistory} noun="واحد" /> : null}
            {tab === 'audit' ? <AuditTab history={newRecordHistory} /> : null}
            {/* Kept mounted, so text that was not sent or saved survives a tab switch. */}
            <div key={`chat:${unitId}:${generation}`} hidden={tab !== 'chat'}>
              <ChatTab draft={draft} change={change} onUnsent={setUnsentChat} />
            </div>
            <div key={`notes:${unitId}:${generation}`} hidden={tab !== 'notes'} className="flex flex-col gap-5">
              <NotesTab draft={draft} change={change} notify={setMessage} onUnsent={setUnsentNote} />
              <FilesTab canUpload={canEdit} recordName="واحد سنجش" centerId={unitId ?? detail?.id ?? null} url={unitAttachmentUrl} saved={savedAttachments} pending={pending} onAdd={addFiles} onRemove={removeFile} />
            </div>
            {tab === 'proc' ? <ProcessTab noun="واحد" /> : null}
          </fieldset>
        </div>
      </section>

      <p role="status" className={message ? 'text-[var(--sc-danger)]' : saved ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>
        {message || (saved ? 'ذخیره شد.' : '')}
      </p>

      <ConfirmDialog
        open={dialog === 'delete'}
        tone="danger"
        title={`حذف واحد سنجش «${detail?.name ?? ''}»`}
        description="این واحد برای همیشه حذف می‌شود."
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
