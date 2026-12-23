import { useCallback, useContext, useEffect, useState } from 'react';
import { ArrowRightLeft, FilePlus2, RefreshCw, Save, SaveAll, SaveOff, Trash2 } from 'lucide-react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { FormField, Input, Select, Textarea } from '@/components/ui/FormField';
import { Tabs } from '@/components/ui/Tabs';
import { useFormGuard } from '@/lib/formGuard';
import { formatDateTime } from '@/lib/format';
import { useDocumentTitle, useNavigate } from '@/lib/router';
import {
  addWarehouse,
  changeStatus,
  deleteCenter,
  loadCenter,
  loadHistory,
  loadOptions,
  saveCenter,
  statusLabel,
  storageErrors,
  type CenterDetail,
  type CenterDraft,
  type CenterOptions,
  type CenterStatus,
  type Dock,
  type HistoryEntry,
} from './api';
import { storageChanged, useStorageChanges } from './changes';
import { regionTree } from './regionTree';
import { centersRoute } from './StorageCentersPage';
import { StatusMark } from './StatusMark';

export type StorageCenterFormProps = {
  /** Null for a new center. */
  centerId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

const blank = (code: string): CenterDraft => ({
  code,
  name: '',
  regionId: null,
  keeperName: '',
  phone: '',
  postalCode: '',
  address: '',
  tafsiliCode: '',
  tafsiliTitle: '',
  warehouseIds: [],
  docks: [],
});

function draftOf(detail: CenterDetail): CenterDraft {
  const { code, name, regionId, keeperName, phone, postalCode, address, tafsiliCode, tafsiliTitle, warehouseIds, docks } = detail;
  return { code, name, regionId, keeperName, phone, postalCode, address, tafsiliCode, tafsiliTitle, warehouseIds, docks };
}

type After = 'stay' | 'new' | 'close';
let dockSequence = 0;

export function StorageCenterForm({ centerId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: StorageCenterFormProps) {
  const navigate = useNavigate();
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);

  const [options, setOptions] = useState<CenterOptions | null>(null);
  const [detail, setDetail] = useState<CenterDetail | null>(null);
  const [draft, setDraft] = useState<CenterDraft>(() => blank(''));
  const [baseline, setBaseline] = useState<CenterDraft>(() => blank(''));
  const [loadError, setLoadError] = useState<string | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [stale, setStale] = useState<'changed' | 'gone' | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState('main');
  const [attempt, setAttempt] = useState(0);
  const [history, setHistory] = useState<HistoryEntry[] | null>(null);
  const [historyError, setHistoryError] = useState<string | null>(null);
  const [dialog, setDialog] = useState<'status' | 'delete' | 'discard' | null>(null);
  const [nextStatus, setNextStatus] = useState<CenterStatus>('suspended');
  const [reason, setReason] = useState('');
  const [warehouseName, setWarehouseName] = useState('');
  /** `now`: close this tab; `whenHidden`: close it once the record's own tab is active. */
  const [leaving, setLeaving] = useState<'now' | 'whenHidden' | null>(null);

  const dirty = JSON.stringify(draft) !== JSON.stringify(baseline);
  const title = centerId ? `مرکز نگهداری ${detail?.name ?? ''}`.trim() : 'مرکز نگهداری جدید';
  useDocumentTitle(title);
  const guard = useFormGuard({ dirty: dirty && leaving === null, saving: busy, title });

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );

  const show = useCallback((next: CenterDetail) => {
    const value = draftOf(next);
    setDetail(next);
    setDraft(value);
    setBaseline(value);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    setStale(null);
    setErrors([]);
    Promise.all([loadOptions(controller.signal), centerId ? loadCenter(centerId, controller.signal) : Promise.resolve(null)]).then(
      ([nextOptions, nextDetail]) => {
        if (controller.signal.aborted) return;
        setOptions(nextOptions);
        if (nextDetail) show(nextDetail);
        else {
          const value = blank(nextOptions.nextCode ?? '');
          setDraft(value);
          setBaseline(value);
        }
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setLoadError(storageErrors(error, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [centerId, attempt, failed, show]);

  // Regions and warehouses may change in another tab; the edited draft is left alone.
  useStorageChanges(() => {
    loadOptions().then(setOptions, (error: unknown) => void failed(error));
  });

  const version = detail?.rowVersion;
  useEffect(() => {
    if (!centerId || (tab !== 'status' && tab !== 'history')) return undefined;
    const controller = new AbortController();
    setHistoryError(null);
    loadHistory(centerId, controller.signal).then(
      (next) => {
        if (!controller.signal.aborted) setHistory(next);
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setHistoryError(storageErrors(error, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [centerId, tab, version, failed]);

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

  if (loadError) return <ErrorState message={loadError} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!options || (centerId && !detail)) return <LoadingState label="در حال دریافت مرکز نگهداری…" />;

  const allowsWrites = detail?.allowsWrites ?? options.allowsWrites;
  const periodId = options.periodId;
  const readOnly = !allowsWrites || !(centerId ? canEdit : canCreate) || stale !== null;
  const codeLocked = detail?.codeLocked ?? false;
  const set = <K extends keyof CenterDraft>(key: K, value: CenterDraft[K]) => {
    setSaved(false);
    setDraft((current) => ({ ...current, [key]: value }));
  };

  const report = (error: unknown) => {
    if (failed(error)) return;
    if (error instanceof ApiError && error.problemCode === 'inventory_concurrency_conflict') setStale('changed');
    else if (error instanceof ApiError && error.problemCode === 'storage_not_found') setStale('gone');
    else setErrors(storageErrors(error, true));
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setSaved(false);
    try {
      await action();
    } catch (error) {
      report(error);
    } finally {
      setBusy(false);
    }
  };

  const save = (after: After) =>
    run(async () => {
      const result = await saveCenter(centerId, periodId, detail?.rowVersion ?? null, draft);
      storageChanged();
      if (centerId) {
        show(result);
        setSaved(true);
        if (after === 'new') navigate(`${centersRoute}/new`);
        // Closed by the effect below, after the form is registered as clean.
        if (after === 'close') setLeaving('now');
        return;
      }
      if (after === 'new') {
        const next = await loadOptions();
        const value = blank(next.nextCode ?? '');
        setOptions(next);
        setDraft(value);
        setBaseline(value);
        setSaved(true);
        setTab('main');
        return;
      }
      setBaseline(draft);
      if (after === 'stay') navigate(`${centersRoute}/${result.id}`);
      // Without tabs the record page simply replaces this one.
      if (after === 'stay' && !tabs) return;
      setLeaving(after === 'stay' ? 'whenHidden' : 'now');
    });

  const reload = () => {
    if (dirty && !stale) setDialog('discard');
    else setAttempt((value) => value + 1);
  };

  const confirmStatus = () =>
    run(async () => {
      if (!detail) return;
      const result = await changeStatus(detail.id, periodId, detail.rowVersion, nextStatus, reason);
      setDialog(null);
      storageChanged();
      show(result);
      setSaved(true);
    });

  const confirmDelete = () =>
    run(async () => {
      if (!detail) return;
      await deleteCenter(detail.id, periodId, detail.rowVersion);
      setDialog(null);
      setBaseline(draft);
      storageChanged();
      closeThisTab();
    });

  const createWarehouse = () =>
    run(async () => {
      const added = await addWarehouse(periodId, options.nextWarehouseCode ?? '', warehouseName);
      setWarehouseName('');
      setOptions(await loadOptions());
      set('warehouseIds', [...draft.warehouseIds, added.id]);
      storageChanged();
    });

  const setDock = (key: string, change: Partial<Dock>) =>
    set(
      'docks',
      draft.docks.map((dock) => {
        if (dock.key === key) return { ...dock, ...change };
        // Only one default dock.
        return change.isDefault ? { ...dock, isDefault: false } : dock;
      }),
    );

  const otherStatuses = (Object.keys(statusLabel) as CenterStatus[]).filter((value) => value !== detail?.status);
  const openStatus = () => {
    setErrors([]);
    setReason('');
    setNextStatus(otherStatuses[0] ?? 'active');
    setDialog('status');
  };

  const main = (
    <fieldset disabled={readOnly || busy} className="flex flex-col gap-6">
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        <FormField
          label="کد"
          required
          hint={codeLocked ? 'مرکز به انبار متصل است و کد قفل است.' : `${new Intl.NumberFormat('fa-IR').format(options.codeLength)} رقم`}
        >
          <Input dir="ltr" inputMode="numeric" maxLength={options.codeLength} readOnly={codeLocked} value={draft.code} onChange={(event) => set('code', event.target.value)} />
        </FormField>
        <FormField label="عنوان" required>
          <Input maxLength={200} value={draft.name} onChange={(event) => set('name', event.target.value)} />
        </FormField>
        <FormField label="بخش">
          <Select value={draft.regionId ?? ''} onChange={(event) => set('regionId', event.target.value || null)}>
            <option value="">بدون بخش</option>
            {regionTree(options.regions).map((region) => (
              <option key={region.id} value={region.id}>
                {region.path}
              </option>
            ))}
          </Select>
        </FormField>
        <FormField label="انباردار">
          <Input maxLength={200} value={draft.keeperName} onChange={(event) => set('keeperName', event.target.value)} />
        </FormField>
        <FormField label="تلفن" hint="با پیش‌شماره، مثل ۰۲۱-۸۸۱۲۳۴۵۶">
          <Input dir="ltr" inputMode="tel" value={draft.phone} onChange={(event) => set('phone', event.target.value)} />
        </FormField>
        <FormField label="کد پستی" hint="۱۰ رقم">
          <Input dir="ltr" inputMode="numeric" value={draft.postalCode} onChange={(event) => set('postalCode', event.target.value)} />
        </FormField>
        <FormField label="نشانی" className="md:col-span-2 xl:col-span-3">
          <Textarea maxLength={1000} value={draft.address} onChange={(event) => set('address', event.target.value)} />
        </FormField>
      </div>

      <section className="flex flex-col gap-2">
        <h2 className="font-bold text-ink">انبارهای مرکز</h2>
        {options.warehouses.length === 0 ? <p className="text-sm text-sub">هنوز انباری تعریف نشده است.</p> : null}
        <ul className="grid gap-1 md:grid-cols-2 xl:grid-cols-3">
          {options.warehouses.map((warehouse) => {
            const elsewhere = warehouse.storageCenterId !== null && warehouse.storageCenterId !== centerId;
            return (
              <li key={warehouse.id}>
                <label className="flex min-h-11 items-center gap-2 rounded-lg border border-line bg-white px-3 text-sm">
                  <input
                    type="checkbox"
                    disabled={elsewhere}
                    checked={draft.warehouseIds.includes(warehouse.id)}
                    onChange={(event) =>
                      set(
                        'warehouseIds',
                        event.target.checked ? [...draft.warehouseIds, warehouse.id] : draft.warehouseIds.filter((id) => id !== warehouse.id),
                      )
                    }
                  />
                  <bdi dir="ltr" className="tabular-nums">
                    {warehouse.code}
                  </bdi>
                  <span className="font-medium">{warehouse.name}</span>
                  {elsewhere ? <span className="text-xs text-sub">(متصل به مرکز دیگر)</span> : null}
                </label>
              </li>
            );
          })}
        </ul>
        {canCreate && !readOnly ? (
          <div className="flex max-w-md flex-wrap items-center gap-2">
            <Input aria-label="عنوان انبار جدید" placeholder="عنوان انبار جدید" className="flex-1" maxLength={200} value={warehouseName} onChange={(event) => setWarehouseName(event.target.value)} />
            <Button type="button" variant="outline" size="lg" disabled={!warehouseName.trim()} onClick={() => void createWarehouse()}>
              افزودن انبار
            </Button>
          </div>
        ) : null}
      </section>

      <section className="flex flex-col gap-2">
        <h2 className="font-bold text-ink">جایگاه‌ها</h2>
        {draft.docks.map((dock, index) => (
          <div key={dock.key} className="flex flex-wrap items-center gap-3">
            <Input aria-label={`عنوان جایگاه ${index + 1}`} className="max-w-xs" maxLength={200} value={dock.name} onChange={(event) => setDock(dock.key, { name: event.target.value })} />
            <label className="flex min-h-11 items-center gap-2 text-sm">
              <input type="checkbox" checked={dock.isDefault} onChange={(event) => setDock(dock.key, { isDefault: event.target.checked })} />
              پیش‌فرض
            </label>
            <label className="flex min-h-11 items-center gap-2 text-sm">
              <input type="checkbox" checked={dock.isActive} onChange={(event) => setDock(dock.key, { isActive: event.target.checked })} />
              فعال
            </label>
            <Button type="button" variant="ghost" size="icon" aria-label={`حذف جایگاه ${index + 1}`} onClick={() => set('docks', draft.docks.filter((item) => item.key !== dock.key))}>
              <Trash2 aria-hidden="true" />
            </Button>
          </div>
        ))}
        {!readOnly ? (
          <Button
            type="button"
            variant="outline"
            size="lg"
            className="self-start"
            onClick={() => set('docks', [...draft.docks, { key: `new-${(dockSequence += 1)}`, id: null, name: '', isActive: true, isDefault: false }])}
          >
            افزودن جایگاه
          </Button>
        ) : null}
      </section>
    </fieldset>
  );

  const tafsili = (
    <fieldset disabled={readOnly || busy} className="grid max-w-2xl gap-4 md:grid-cols-2">
      <FormField label="کد تفصیلی">
        <Input dir="ltr" maxLength={50} value={draft.tafsiliCode} onChange={(event) => set('tafsiliCode', event.target.value)} />
      </FormField>
      <FormField label="عنوان تفصیلی">
        <Input maxLength={200} value={draft.tafsiliTitle} onChange={(event) => set('tafsiliTitle', event.target.value)} />
      </FormField>
    </fieldset>
  );

  const historyTable = (statusOnly: boolean) => {
    if (historyError) return <Alert tone="error">{historyError}</Alert>;
    if (!history) return <LoadingState label="در حال دریافت سوابق…" />;
    const rows = history
      .filter((entry) => !statusOnly || entry.eventType === 'StorageCenterStatusChanged')
      .flatMap((entry, entryIndex) => entry.changes.map((change, index) => ({ ...change, entry, key: `${entryIndex}-${index}` })));
    if (rows.length === 0) return <p className="text-sm text-sub">سابقه‌ای ثبت نشده است.</p>;
    return (
      <div className="overflow-x-auto rounded-xl border border-line bg-white">
        <table className="w-full min-w-max text-sm md:min-w-full">
          <caption className="sr-only">{statusOnly ? 'تاریخچهٔ وضعیت' : 'سوابق تغییرات'}</caption>
          <thead>
            <tr>
              {['تاریخ', 'کاربر', 'فیلد', 'مقدار قبلی', 'مقدار جدید'].map((head) => (
                <th key={head} scope="col" className="border-b border-line bg-cool px-4 py-3 text-start font-semibold">
                  {head}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.key} className="border-b border-line last:border-b-0">
                <td className="px-4 py-2.5">{formatDateTime(row.entry.occurredAtUtc)}</td>
                <td className="px-4 py-2.5">{row.entry.userName}</td>
                <td className="px-4 py-2.5 font-medium">{row.field}</td>
                <td className="px-4 py-2.5">{row.old || '—'}</td>
                <td className="px-4 py-2.5">{row.new || '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    );
  };

  const canSave = !readOnly && !busy && (centerId === null || dirty);

  return (
    <div className="flex flex-col gap-4">
      <header className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="text-xl font-bold text-ink">{title}</h1>
          {detail ? <StatusMark status={detail.status} /> : null}
          {dirty ? <span className="text-sm font-medium text-warning">ذخیره نشده</span> : null}
        </div>
        <div role="toolbar" aria-label="عملیات مرکز نگهداری" className="flex flex-wrap gap-2">
          {canCreate && allowsWrites ? (
            <Button type="button" variant="outline" size="lg" onClick={() => navigate(`${centersRoute}/new`)}>
              <FilePlus2 aria-hidden="true" />
              جدید
            </Button>
          ) : null}
          <Button type="button" size="lg" disabled={!canSave} onClick={() => void save('stay')}>
            <Save aria-hidden="true" />
            ذخیره
          </Button>
          {canCreate ? (
            <Button type="button" variant="outline" size="lg" disabled={!canSave} onClick={() => void save('new')}>
              <SaveAll aria-hidden="true" />
              ذخیره و جدید
            </Button>
          ) : null}
          <Button type="button" variant="outline" size="lg" disabled={!canSave} onClick={() => void save('close')}>
            <SaveOff aria-hidden="true" />
            ذخیره و بستن
          </Button>
          {centerId && canDeactivate && allowsWrites ? (
            <Button type="button" variant="outline" size="lg" disabled={busy || dirty || stale !== null} title={dirty ? 'اول تغییرات را ذخیره کنید' : undefined} onClick={openStatus}>
              <ArrowRightLeft aria-hidden="true" />
              تغییر وضعیت
            </Button>
          ) : null}
          {centerId && canDelete && allowsWrites ? (
            <Button type="button" variant="destructive" size="lg" disabled={busy || stale !== null} onClick={() => { setErrors([]); setDialog('delete'); }}>
              <Trash2 aria-hidden="true" />
              حذف
            </Button>
          ) : null}
          <Button type="button" variant="ghost" size="lg" disabled={busy} onClick={reload}>
            <RefreshCw aria-hidden="true" />
            تازه‌سازی
          </Button>
        </div>
      </header>

      {!allowsWrites ? <Alert tone="info">دورهٔ مالی بسته است؛ اطلاعات فقط قابل مشاهده است.</Alert> : null}
      {detail?.status === 'suspended' ? <Alert tone="warning">این مرکز معلق است و سند جدید نمی‌پذیرد. {detail.statusReason}</Alert> : null}
      {detail?.status === 'inactive' ? <Alert tone="info">این مرکز غیرفعال است. {detail.statusReason}</Alert> : null}
      {stale === 'changed' ? (
        <Alert tone="warning" action={<Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>بارگذاری نسخهٔ تازه</Button>}>
          کاربر دیگری این مرکز را تغییر داده است و تغییر شما ذخیره نشد. با بارگذاری نسخهٔ تازه، نوشته‌های ذخیره‌نشدهٔ شما کنار می‌رود.
        </Alert>
      ) : null}
      {stale === 'gone' ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={() => { guard.markClean(); setBaseline(draft); closeThisTab(); }}>بستن تب</Button>}>
          این مرکز توسط کاربر دیگری حذف شده است.
        </Alert>
      ) : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error">
          {errors.map((message) => (
            <span key={message} className="block">
              {message}
            </span>
          ))}
        </Alert>
      ) : null}
      <p role="status" className={saved ? 'text-sm font-semibold text-success' : 'sr-only'}>
        {saved ? 'ذخیره شد.' : ''}
      </p>

      <Tabs
        label="بخش‌های فرم"
        value={tab}
        onValueChange={setTab}
        items={[
          { id: 'main', label: 'اطلاعات اصلی', content: main },
          { id: 'tafsili', label: 'اطلاعات تفصیلی', content: tafsili },
          ...(centerId
            ? [
                { id: 'status', label: 'تاریخچهٔ وضعیت', content: historyTable(true) },
                { id: 'history', label: 'سوابق تغییرات', content: historyTable(false) },
              ]
            : []),
        ]}
      />

      <ConfirmDialog
        open={dialog === 'status'}
        title="تغییر وضعیت مرکز"
        confirmLabel="تغییر وضعیت"
        busy={busy}
        onConfirm={confirmStatus}
        onCancel={() => setDialog(null)}
      >
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
        <FormField label="وضعیت جدید">
          <Select value={nextStatus} onChange={(event) => setNextStatus(event.target.value as CenterStatus)}>
            {otherStatuses.map((value) => (
              <option key={value} value={value}>
                {statusLabel[value]}
              </option>
            ))}
          </Select>
        </FormField>
        {nextStatus !== 'active' ? (
          <FormField label="دلیل" required>
            <Textarea maxLength={500} value={reason} onChange={(event) => setReason(event.target.value)} />
          </FormField>
        ) : null}
      </ConfirmDialog>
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
      <ConfirmDialog
        open={dialog === 'discard'}
        tone="danger"
        title="تغییرات ذخیره نشده است"
        description="با تازه‌سازی، تغییرات ذخیره‌نشده از بین می‌رود."
        confirmLabel="تازه‌سازی"
        onConfirm={() => {
          setDialog(null);
          setAttempt((value) => value + 1);
        }}
        onCancel={() => setDialog(null)}
      />
    </div>
  );
}
