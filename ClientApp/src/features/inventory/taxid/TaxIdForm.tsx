import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { JalaliDateField } from '@/components/ui/JalaliDateField';
import { useFormGuard } from '@/lib/formGuard';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { newUploadId, statusLabel } from '../storage/api';
import { storageChanged } from '../storage/changes';
import { fa, statusChoices } from '../storage/formModel';
import { RelatedGoods, taxRole } from '../goods/RelatedGoods';
import { TabList } from '../storage/formParts';
import { AuditTab, type HistoryState } from '../storage/FormTabs';
import { requestPrint } from '../../print/printModel';
import { useShortcuts } from '../storage/shortcuts';
import { statusActions, Toolbar } from '../storage/Toolbar';
import {
  changeTaxIdStatus,
  deleteTaxId,
  latinNumber,
  loadTaxId,
  loadTaxIdHistory,
  loadTaxIdOptions,
  saveTaxId,
  taxIdErrors,
  taxIdsRoute,
  taxKinds,
  type TaxId,
  type TaxIdDraft,
} from './api';
import { faCode, today } from './text';
import { LinkCombo } from '../goods/LinkCombo';
import '../storage/storage.css';

export type TaxIdFormProps = {
  /** Null for a new record. */
  taxId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'audit' | 'goods';

const blank = (): TaxIdDraft => ({
  code: '', title: '', kind: '', vatRate: '', issuedOn: today(), effectiveOn: '', expiresOn: '', status: 'active', statusReason: '',
});
const draftOf = (item: TaxId): TaxIdDraft => ({
  code: item.code, title: item.title, kind: item.kind, vatRate: item.vatRate, issuedOn: item.issuedOn,
  effectiveOn: item.effectiveOn, expiresOn: item.expiresOn, status: item.status, statusReason: item.statusReason,
});
const fields = (draft: TaxIdDraft) =>
  JSON.stringify([draft.code.trim(), draft.title.trim(), draft.kind, latinNumber(draft.vatRate), draft.issuedOn, draft.effectiveOn, draft.expiresOn]);
const sameStatus = (a: TaxIdDraft, b: TaxIdDraft) => a.status === b.status && a.statusReason.trim() === b.statusReason.trim();
/** True when the two drafts hold anything different: fields or status/reason. */
const differs = (a: TaxIdDraft, b: TaxIdDraft) => fields(a) !== fields(b) || !sameStatus(a, b);

/** What is wrong with the code while it is typed; empty when nothing is. */
function codeHint(code: string): string {
  const digits = latinNumber(code);
  if (!digits) return 'شناسهٔ ۱۳ رقمی و یکتا';
  if (!/^\d*$/.test(digits)) return 'فقط رقم وارد کنید.';
  return digits.length === 13 ? '' : `${fa(digits.length)} از ۱۳ رقم`;
}

export function TaxIdForm({ taxId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: TaxIdFormProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const location = useLocation();
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const copyFrom = new URLSearchParams(location.search).get('from');
  const deleteAsked = new URLSearchParams(location.search).has('delete');

  const [context, setContext] = useState<{ periodId: string; allowsWrites: boolean } | null>(null);
  const [record, setRecord] = useState<TaxId | null>(null);
  const [draft, setDraft] = useState<TaxIdDraft>(blank);
  const [baseline, setBaseline] = useState<TaxIdDraft>(draft);
  const [loadError, setLoadError] = useState('');
  const [errors, setErrors] = useState<string[]>([]);
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<TabId>('main');
  const [attempt, setAttempt] = useState(0);
  const [dialog, setDialog] = useState<'delete' | 'reload' | null>(null);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  /** `now`: close this tab; `whenHidden`: close it once the saved record's tab is in front. */
  const [closing, setClosing] = useState<'now' | 'whenHidden' | null>(null);
  const ids = useId();
  const createId = useRef(newUploadId());

  const dirty = differs(draft, baseline);
  const title = taxId ? `شناسه مالیاتی ${record?.title ?? ''}`.trim() : 'شناسه مالیاتی جدید';
  useDocumentTitle(title);
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  useFormGuard({ dirty: dirty && closing === null, saving: busy, errorMessage: errors[0] ?? null, title, onSaveAndClose });

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );

  const adopt = useCallback((item: TaxId) => {
    const value = draftOf(item);
    setRecord(item);
    setDraft(value);
    setBaseline(value);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const source = taxId ?? copyFrom;
    setLoadError('');
    const load: Promise<{ periodId: string; allowsWrites: boolean; item?: TaxId }> = source
      ? loadTaxId(source, controller.signal)
      : loadTaxIdOptions(controller.signal);
    load.then(
      (next) => {
        if (controller.signal.aborted) return;
        setContext({ periodId: next.periodId, allowsWrites: next.allowsWrites });
        if (!next.item) return;
        if (taxId) adopt(next.item);
        // A copy starts as a new, active record; the official code is unique and is typed again.
        else setDraft({ ...draftOf(next.item), code: '', status: 'active', statusReason: '' });
      },
      (error: unknown) => {
        if (!controller.signal.aborted && !failed(error)) setLoadError(taxIdErrors(error, false)[0] ?? 'خطا در دریافت اطلاعات.');
      },
    );
    return () => controller.abort();
  }, [taxId, copyFrom, attempt, adopt, failed]);

  const version = record?.rowVersion;
  useEffect(() => {
    if (!taxId) return undefined;
    const controller = new AbortController();
    loadTaxIdHistory(taxId, controller.signal).then(
      (entries) => !controller.signal.aborted && setHistory({ entries, error: null }),
      (error: unknown) => {
        if (!controller.signal.aborted && !failed(error)) setHistory({ entries: null, error: taxIdErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [taxId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(taxIdsRoute);
  }, [tabs, tabKey, navigate]);
  // Closed after the render that marked the form clean, so the guard does not ask.
  const activeKey = tabs?.state.activeKey;
  useEffect(() => {
    if (closing === null || busy) return;
    if (closing === 'whenHidden' && tabs && activeKey === tabKey) return;
    setClosing(null);
    closeThisTab();
  }, [closing, busy, activeKey, tabKey, tabs, closeThisTab]);

  const loaded = record !== null;
  useEffect(() => {
    if (tabs && tabKey !== null && activeKey !== tabKey) return;
    if (!deleteAsked || !loaded) return;
    if (canDelete && context?.allowsWrites) setDialog('delete');
    navigate(location.pathname, { replace: true });
  }, [deleteAsked, loaded, canDelete, context, location.pathname, navigate, tabs, tabKey, activeKey]);

  if (loadError && !record) return <ErrorState message={loadError} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!context || (taxId && !record)) return <LoadingState label="در حال دریافت شناسه مالیاتی…" />;

  const { periodId, allowsWrites } = context;
  const stored = record?.id ?? null;
  const writable = allowsWrites && (stored ? canEdit : canCreate);
  const change = (patch: Partial<TaxIdDraft>) => {
    setMessage('');
    setDraft((current) => ({ ...current, ...patch }));
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setMessage('');
    try {
      await action();
    } catch (error) {
      if (!failed(error)) setErrors(taxIdErrors(error, true));
    } finally {
      setBusy(false);
    }
  };

  const save = (after: After) =>
    run(async () => {
      let current = record;
      if (!current || fields(draft) !== fields(baseline)) {
        const missing = [
          latinNumber(draft.code).length !== 13 && 'شناسه (۱۳ رقم)',
          !draft.title.trim() && 'نام کالا و خدمات',
          !draft.kind && 'نوع',
          (draft.vatRate.trim() === '' || !Number.isFinite(Number(latinNumber(draft.vatRate)))) && 'ارزش افزوده',
        ].filter(Boolean);
        if (missing.length) {
          setTab('main');
          setErrors([`این موارد را درست وارد کنید: ${missing.join('، ')}.`]);
          return;
        }
      }
      if (draft.status !== 'active' && !draft.statusReason.trim()) {
        setTab('main');
        setErrors(['دلیل تغییر وضعیت را بنویسید.']);
        return;
      }
      let wrote = false;
      /** The record recovered after a create response was lost, if that happened in this call. */
      let recovered: TaxId | null = null;
      // Field changes take the create/update path; a status-only edit keeps writing to the status
      // endpoint below, exactly as before.
      if (!current || fields(draft) !== fields(baseline)) {
        try {
          current = (await saveTaxId(current?.id ?? null, periodId, current?.rowVersion ?? null, draft, createId.current)).item;
        } catch (error) {
          // The create was stored but its answer was lost: the stored record is taken over by the
          // request id, so no duplicate is ever created.
          if (!(error instanceof ApiError && error.problemCode === 'inventory_tax_id_already_created')) throw error;
          try {
            current = (await loadTaxId(createId.current)).item;
            recovered = current;
          } catch {
            // The outcome is ambiguous (the record exists, the read failed): say so plainly — the
            // request id keeps the next attempt idempotent.
            setErrors(['این شناسه در تلاش قبل ساخته شده بود اما بازیابی آن ناموفق ماند؛ هیچ ردیف تکراری ساخته نشده است. دوباره تلاش کنید.']);
            return;
          }
          // The user may have typed after the lost attempt: those newer edits are written over the
          // recovered record right away — an update carrying its rowVersion, never a second create —
          // so nothing typed is silently discarded by the recovery's own adopt below.
          if (differs(draft, draftOf(recovered))) {
            current = (await saveTaxId(recovered.id, periodId, recovered.rowVersion, draft, createId.current)).item;
          }
        }
        wrote = true;
        storageChanged();
        setRecord(current);
        // The status, if it was changed too, is still to be written.
        setBaseline({ ...draftOf(current) });
      }
      const storedDraft = draftOf(current);
      if (!sameStatus(draft, storedDraft)) {
        current = (await changeTaxIdStatus(current.id, periodId, current.rowVersion, draft.status, draft.statusReason)).item;
        wrote = true;
      }
      adopt(current);
      if (wrote) storageChanged();
      setMessage(wrote ? 'ذخیره شد.' : 'تغییری برای ذخیره نیست.');
      if (after === 'new') {
        if (!taxId) {
          createId.current = newUploadId();
          const next = blank();
          setRecord(null);
          setDraft(next);
          setBaseline(next);
          return;
        }
        openInNewTab(`${taxIdsRoute}/new`);
        return;
      }
      if (after === 'close') {
        setClosing('now');
        return;
      }
      if (!taxId) {
        navigate(`${taxIdsRoute}/${current.id}`);
        if (tabs) setClosing('whenHidden');
      }
    });
  saveAndClose.current = () => void save('close');

  const remove = () =>
    run(async () => {
      if (!record) return;
      await deleteTaxId(record.id, periodId, record.rowVersion);
      setDialog(null);
      setBaseline(draft);
      storageChanged();
      setClosing('now');
    });

  const reload = () => {
    setDialog(null);
    setErrors([]);
    setAttempt((value) => value + 1);
  };

  const noWrite = !allowsWrites ? 'دورهٔ مالی بسته است و فقط خواندنی است.' : !writable ? 'دسترسی لازم را ندارید.' : undefined;
  const stillNew = stored === null ? 'رکورد هنوز ذخیره نشده است.' : undefined;
  const canSave = allowsWrites && !busy && (writable || (stored !== null && canDeactivate));
  const hint = codeHint(draft.code);
  const readOnlyFields = !writable || busy;

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">دورهٔ مالی بسته است و فقط خواندنی است.</div> : null}
      {loadError && record ? (
        <Alert tone="error">
          <span className="block">{loadError}</span>
          <span className="block">رکورد بارگذاری‌شده حفظ شده است.</span>
          <button type="button" className="btn" onClick={() => setAttempt((value) => value + 1)}>تلاش دوباره</button>
        </Alert>
      ) : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error">
          {errors.map((text) => (
            <span key={text} className="block">{text}</span>
          ))}
        </Alert>
      ) : null}
      <div className="panel">
        <div className="hd">
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.title || 'شناسه مالیاتی جدید'}</h1>
            <div className="hd-meta">
              <span><bdi dir="ltr">{draft.code ? faCode(draft.code) : '—'}</bdi></span>
              <span>{statusLabel[draft.status]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[var(--sc-mark-soft)] px-2.5 py-1 text-xs text-[var(--sc-warn)]">ذخیره‌نشده</span> : null}
        </div>
        <div className="bar anchor">
          <Toolbar
            kind="form"
            label="فرمان‌های شناسه مالیاتی"
            actions={{
              new: { run: () => openInNewTab(`${taxIdsRoute}/new`), disabled: stored === null || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              save: { run: () => void save('stay'), disabled: !canSave },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${taxIdsRoute}/new?from=${stored}`), disabled: !stored || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: () => { setErrors([]); setDialog('delete'); }, disabled: !stored || !canDelete || !allowsWrites || busy, reason: stillNew ?? noWrite },
              print: { run: () => { requestPrint({ kind: 'tax-ids', ids: null, layoutId: 'card', recordId: stored }); navigate(`${taxIdsRoute}/print`); }, disabled: !stored },
              reload: { run: () => (dirty ? setDialog('reload') : reload()), disabled: !taxId || busy, reason: stillNew },
              back: { run: () => navigate(taxIdsRoute) },
              ...statusActions({
                stored: stored !== null,
                current: draft.status,
                locked: !allowsWrites || busy,
                allowed: (value) => canDeactivate || value === (record?.status ?? 'active'),
                choose: (value) => {
                  setTab('main');
                  change({ status: value, ...(value === 'active' ? { statusReason: '' } : {}) });
                },
              }),
            }}
          />
        </div>
      </div>
      <section className="panel min-h-[360px] min-w-0">
        <TabList<TabId>
          idBase={ids}
          label="بخش‌های شناسه مالیاتی"
          items={stored ? [{ id: 'main', label: 'اطلاعات اصلی' }, { id: 'audit', label: 'سوابق تغییرات' }, { id: 'goods', label: 'کالاهای مرتبط' }] : [{ id: 'main', label: 'اطلاعات اصلی' }]}
          value={tab}
          onSelect={setTab}
        />
        <div role="tabpanel" id={`${ids}-panel`} aria-labelledby={`${ids}-tab-${tab}`} className="px-[22px] py-[18px]">
          {tab === 'goods' && stored ? (
            <RelatedGoods match={taxRole(stored)} roleTitle="محل ارتباط" name="tax-id-goods" empty="این شناسه به کالایی وصل نشده است." onUnauthenticated={onUnauthenticated} />
          ) : tab === 'audit' ? (
            <AuditTab history={history} />
          ) : (
            <div className="fgrid">
              <div className="fl">
                <label className="req" htmlFor={`${ids}-code`}>شناسه</label>
                <input id={`${ids}-code`} className="in" dir="ltr" inputMode="numeric" maxLength={13} autoComplete="off" aria-required aria-describedby={`${ids}-code-hint`}
                  readOnly={readOnlyFields} value={draft.code} onChange={(event) => change({ code: event.target.value })} />
                <small id={`${ids}-code-hint`} role="status">{hint}</small>
              </div>
              <div className="fl">
                <label className="req" htmlFor={`${ids}-title`}>نام کالا و خدمات</label>
                <input id={`${ids}-title`} className="in" maxLength={300} aria-required readOnly={readOnlyFields} value={draft.title} onChange={(event) => change({ title: event.target.value })} />
              </div>
              <div className="fl">
                <span className="req">نوع</span>
                <LinkCombo label="نوع" required disabled={readOnlyFields} items={taxKinds.map(([id, title]) => ({ id, title }))}
                  value={draft.kind} onChange={(kind) => change({ kind })} />
              </div>
              <div className="fl">
                <label className="req" htmlFor={`${ids}-vat`}>ارزش افزوده (٪)</label>
                <input id={`${ids}-vat`} className="in" dir="ltr" inputMode="decimal" maxLength={6} aria-required readOnly={readOnlyFields} value={draft.vatRate} onChange={(event) => change({ vatRate: event.target.value })} />
              </div>
              <div className="fl">
                <span>وضعیت</span>
                <LinkCombo label="وضعیت" noClear disabled={!allowsWrites || busy || !canDeactivate || stored === null}
                  items={statusChoices.map((choice) => ({ id: choice.value, title: statusLabel[choice.value] }))} value={draft.status}
                  onChange={(id) => {
                    const value = statusChoices.find((choice) => choice.value === id)!.value;
                    change({ status: value, ...(value === 'active' ? { statusReason: '' } : {}) });
                  }} />
              </div>
              {draft.status !== 'active' ? (
                <div className="fl">
                  <label className="req" htmlFor={`${ids}-reason`}>دلیل وضعیت</label>
                  <input id={`${ids}-reason`} className="in" maxLength={500} aria-required disabled={!allowsWrites || busy || !canDeactivate || stored === null} value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
                </div>
              ) : null}
              {(
                [
                  ['issuedOn', 'تاریخ ایجاد'],
                  ['effectiveOn', 'تاریخ اجرا'],
                  ['expiresOn', 'تاریخ انقضا'],
                ] as const
              ).map(([key, label]) => (
                <div className="fl" key={key}>
                  <label htmlFor={`${ids}-${key}`}>{label}</label>
                  <JalaliDateField id={`${ids}-${key}`} disabled={readOnlyFields} value={draft[key]} onChange={(value) => change({ [key]: value })} clearLabel={`پاک‌کردن ${label}`} />
                </div>
              ))}
            </div>
          )}
        </div>
      </section>
      <p role="status" className={message ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>{message}</p>
      <ConfirmDialog open={dialog === 'reload'} tone="danger" title="بارگذاری مجدد" description="تغییرات ذخیره‌نشدهٔ این تب از بین می‌رود." confirmLabel="بارگذاری مجدد" cancelLabel="انصراف" onConfirm={reload} onCancel={() => setDialog(null)} />
      <ConfirmDialog open={dialog === 'delete'} tone="danger" title={`حذف شناسهٔ ${record ? faCode(record.code) : ''}`} description="این کار برگشت ندارد." confirmLabel="حذف" busy={busy} onConfirm={remove} onCancel={() => setDialog(null)}>
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
