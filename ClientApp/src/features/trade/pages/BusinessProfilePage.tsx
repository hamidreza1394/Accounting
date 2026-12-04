import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Plus, RefreshCw } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { useDocumentTitle } from '@/lib/router';
import { Alert } from '@/components/ui/Alert';
import { buttonVariants } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { DataTable, type DataTableColumn } from '@/components/ui/DataTable';
import { FormField, Input } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { StatusBadge } from '@/components/ui/StatusBadge';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { useTradeAccess } from '../access/TradeAccess';
import { getActiveBusinessProfile, listBusinessProfileVersions, publishBusinessProfileVersion } from '../api/tradeClient';
import type { TradeBusinessProfileDetail, TradeBusinessProfileVersionSummary } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { useIncoterms } from '../components/useIncoterms';
import { isModuleBlocked, mapProfileFailure, type ProfileFieldKey, type TradeFailure } from '../lib/tradeErrors';
import { formatTradeInstant } from '../lib/tradeFormat';

type Props = { onUnauthenticated: (error: unknown) => boolean };

type Draft = {
  maxItemsPerCase: string;
  maxItemsPerProforma: string;
  maxCurrentProformasPerCase: string;
  allowProformaSellerChange: boolean;
  maxCurrentOrderRegistrationsPerCase: string;
  allowedIncoterms: ReadonlySet<string>;
};

const faNumber = new Intl.NumberFormat('fa-IR', { useGrouping: false });

function fa(value: number): string {
  return faNumber.format(value);
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-1">
      <dt className="text-xs font-semibold text-sub">{label}</dt>
      <dd className="min-h-6 text-sm text-ink">{children}</dd>
    </div>
  );
}

type NumericCapKey =
  | 'maxItemsPerCase'
  | 'maxItemsPerProforma'
  | 'maxCurrentProformasPerCase'
  | 'maxCurrentOrderRegistrationsPerCase';

type CapLabels = { key: NumericCapKey; label: string; hint: string };

const caps: readonly CapLabels[] = [
  { key: 'maxItemsPerCase', label: 'سقف کالای هر پرونده', hint: 'بیشترین تعداد کالایی که یک پرونده می‌تواند داشته باشد' },
  { key: 'maxItemsPerProforma', label: 'سقف کالای هر پیش‌فاکتور', hint: 'مستقل از سقف کالای پرونده' },
  { key: 'maxCurrentProformasPerCase', label: 'سقف پیش‌فاکتورهای جاری هر پرونده', hint: 'پیش‌فاکتور منقضی در شمارش جاری نیست' },
  { key: 'maxCurrentOrderRegistrationsPerCase', label: 'سقف ثبت‌سفارش‌های جاری هر پرونده', hint: 'ثبت‌سفارش ابطال‌شده در شمارش جاری نیست' },
];

function draftNumber(draft: Draft, key: NumericCapKey): number | null {
  const raw = draft[key].trim();
  if (!/^\d+$/.test(raw)) return null;
  const value = Number(raw);
  return value >= 1 ? value : null;
}

/**
 * The foreign-trade settings page (`GET /trade/profile`, `GET /trade/profile/versions`). Published versions are
 * immutable (S3-1, D-124 item 3): the only write is publishing the next version, which never changes earlier
 * cases or versions. The publish dialog shows the diff against the current version before the explicit confirm.
 */
export function BusinessProfilePage({ onUnauthenticated }: Props) {
  const access = useTradeAccess();
  const canPublish = access.can('business-profile.create');
  const incoterms = useIncoterms(onUnauthenticated);

  const [active, setActive] = useState<TradeBusinessProfileDetail | null>(null);
  const [versions, setVersions] = useState<readonly TradeBusinessProfileVersionSummary[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ProfileFieldKey> | null>(null);
  const [attempt, setAttempt] = useState(0);

  const [publishOpen, setPublishOpen] = useState(false);
  const [publishing, setPublishing] = useState(false);
  const [publishFailure, setPublishFailure] = useState<TradeFailure<ProfileFieldKey> | null>(null);
  const [flash, setFlash] = useState<string | null>(null);

  const [draft, setDraft] = useState<Draft>({
    maxItemsPerCase: '',
    maxItemsPerProforma: '',
    maxCurrentProformasPerCase: '',
    allowProformaSellerChange: false,
    maxCurrentOrderRegistrationsPerCase: '',
    allowedIncoterms: new Set<string>(),
  });

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setFailure(null);
    // Both reads are independent: an active profile 404 and a version list answer together form the page.
    Promise.all([
      getActiveBusinessProfile(controller.signal).then(
        (profile) => profile,
        (cause: unknown) => cause,
      ),
      listBusinessProfileVersions(controller.signal).then(
        (response) => response.versions,
        (cause: unknown) => cause,
      ),
    ]).then(([profileOrError, versionsOrError]) => {
      if (controller.signal.aborted) return;
      const profileError = profileOrError instanceof Error ? profileOrError : null;
      const versionsError = versionsOrError instanceof Error ? versionsOrError : null;
      // An expired session is the shell's business (the same handler the publish path uses);
      // both reads share it, so one handled 401 is enough — a retry could never recover it.
      if (profileError && onUnauthenticated(profileError)) return;
      if (versionsError && onUnauthenticated(versionsError)) return;
      if (profileError && !isNotFound(profileError)) {
        setFailure(mapProfileFailure(profileError));
        setLoading(false);
        return;
      }
      if (versionsError && !isNotFound(versionsError)) {
        setFailure(mapProfileFailure(versionsError));
        setLoading(false);
        return;
      }
      setActive(profileError ? null : (profileOrError as TradeBusinessProfileDetail));
      setVersions(versionsError ? [] : (versionsOrError as readonly TradeBusinessProfileVersionSummary[]));
      setLoading(false);
    });
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  useDocumentTitle('تنظیمات بازرگانی');
  usePageBreadcrumb([{ label: 'بازرگانی خارجی' }, { label: 'تنظیمات بازرگانی' }]);

  const openPublish = () => {
    setPublishFailure(null);
    setDraft({
      maxItemsPerCase: active ? String(active.maxItemsPerCase) : '',
      maxItemsPerProforma: active ? String(active.maxItemsPerProforma) : '',
      maxCurrentProformasPerCase: active ? String(active.maxCurrentProformasPerCase) : '',
      allowProformaSellerChange: active?.allowProformaSellerChange ?? false,
      maxCurrentOrderRegistrationsPerCase: active ? String(active.maxCurrentOrderRegistrationsPerCase) : '',
      allowedIncoterms: new Set(active?.allowedIncoterms ?? []),
    });
    setPublishOpen(true);
  };

  const toggleIncoterm = (code: string) => {
    setDraft((previous) => {
      const next = new Set(previous.allowedIncoterms);
      if (next.has(code)) next.delete(code);
      else next.add(code);
      return { ...previous, allowedIncoterms: next };
    });
  };

  const clientIssues = useMemo(() => {
    const issues: Partial<Record<ProfileFieldKey, string>> = {};
    for (const cap of caps) {
      if (draftNumber(draft, cap.key) === null) {
        issues[cap.key] = 'عددی صحیح و حداقل ۱ وارد کنید.';
      }
    }
    if (draft.allowedIncoterms.size === 0) {
      issues.allowedIncoterms = 'حداقل یک قاعدهٔ اینکوترمز را انتخاب کنید.';
    }
    return issues;
  }, [draft]);

  const diffRows = useMemo(() => {
    if (!active) return [];
    const rows: { label: string; from: string; to: string }[] = [];
    for (const cap of caps) {
      const next = draftNumber(draft, cap.key);
      if (next !== null && next !== active[cap.key]) {
        rows.push({ label: cap.label, from: fa(active[cap.key]), to: fa(next) });
      }
    }
    if (draft.allowProformaSellerChange !== active.allowProformaSellerChange) {
      rows.push({
        label: 'امکان تغییر فروشنده در پرونده',
        from: active.allowProformaSellerChange ? 'مجاز' : 'غیرمجاز',
        to: draft.allowProformaSellerChange ? 'مجاز' : 'غیرمجاز',
      });
    }
    const from = active.allowedIncoterms;
    const to = incoterms.incoterms.map((item) => item.code).filter((code) => draft.allowedIncoterms.has(code));
    const added = to.filter((code) => !from.includes(code));
    const removed = from.filter((code) => !to.includes(code));
    if (added.length > 0 || removed.length > 0) {
      const nameOf = (code: string) => incoterms.incoterms.find((item) => item.code === code)?.nameFa ?? code;
      rows.push({
        label: 'اینکوترمزهای مجاز',
        from: from.map(nameOf).join('، ') || '—',
        to: to.map(nameOf).join('، ') || '—',
      });
    }
    return rows;
  }, [active, draft, incoterms.incoterms]);

  const publish = async () => {
    // The submitted Incoterm list is the draft filtered through the catalog, so publishing
    // before the catalog is ready would silently send an empty list. The catalog retry and
    // the cancel stay available inside the dialog.
    if (incoterms.status !== 'ready' || Object.keys(clientIssues).length > 0 || publishing) return;
    setPublishing(true);
    setPublishFailure(null);
    try {
      const published = await publishBusinessProfileVersion({
        maxItemsPerCase: draftNumber(draft, 'maxItemsPerCase')!,
        maxItemsPerProforma: draftNumber(draft, 'maxItemsPerProforma')!,
        maxCurrentProformasPerCase: draftNumber(draft, 'maxCurrentProformasPerCase')!,
        allowProformaSellerChange: draft.allowProformaSellerChange,
        maxCurrentOrderRegistrationsPerCase: draftNumber(draft, 'maxCurrentOrderRegistrationsPerCase')!,
        allowedIncoterms: incoterms.incoterms
          .map((item) => item.code)
          .filter((code) => draft.allowedIncoterms.has(code)),
      });
      setPublishOpen(false);
      setFlash(`نسخهٔ ${fa(published.profileVersion)} پروفایل منتشر شد و نسخه‌های قبلی بدون تغییر ماندند.`);
      setAttempt((value) => value + 1);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      setPublishFailure(mapProfileFailure(cause));
    } finally {
      setPublishing(false);
    }
  };

  const historyColumns = useMemo<readonly DataTableColumn<TradeBusinessProfileVersionSummary>[]>(
    () => [
      {
        key: 'version',
        header: 'نسخه',
        cell: (row) => (
          <span className="flex items-center gap-2">
            <bdi dir="ltr" className="font-mono text-xs">
              v{row.profileVersion}
            </bdi>
            {active?.profileVersion === row.profileVersion ? <StatusBadge status="active" /> : null}
          </span>
        ),
      },
      { key: 'itemsPerCase', header: 'سقف کالای پرونده', cell: (row) => fa(row.maxItemsPerCase) },
      { key: 'itemsPerProforma', header: 'سقف کالای پیش‌فاکتور', cell: (row) => fa(row.maxItemsPerProforma) },
      { key: 'proformaCap', header: 'سقف پیش‌فاکتور جاری', cell: (row) => fa(row.maxCurrentProformasPerCase) },
      { key: 'orderCap', header: 'سقف ثبت‌سفارش جاری', cell: (row) => fa(row.maxCurrentOrderRegistrationsPerCase) },
      {
        key: 'sellerChange',
        header: 'تغییر فروشنده',
        cell: (row) => <StatusBadge status={row.allowProformaSellerChange ? 'active' : 'inactive'} />,
      },
      { key: 'createdAt', header: 'تاریخ انتشار', cell: (row) => formatTradeInstant(row.createdAtUtc) },
    ],
    [active?.profileVersion],
  );

  if (loading) return <LoadingState label="در حال بارگذاری تنظیمات بازرگانی…" />;
  if (isModuleBlocked(failure)) return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  if (failure?.kind === 'forbidden') return <TradeForbidden />;
  if (failure || versions === null) {
    return <ErrorState message={failure?.message ?? 'دریافت تنظیمات بازرگانی انجام نشد.'} onRetry={() => setAttempt((value) => value + 1)} />;
  }

  const noProfile = active === null;

  return (
    <div className="space-y-5">
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="text-2xl font-extrabold tracking-tight text-title">تنظیمات بازرگانی</h1>
          <p className="mt-1 max-w-2xl text-sm leading-7 text-sub">
            سقف‌ها و سیاست‌های فعالیت بازرگانی این شرکت. هر نسخه پس از انتشار تغییرناپذیر است؛ تغییرها با انتشار
            نسخهٔ جدید اعمال می‌شوند و هیچ‌گاه روی پرونده‌های قبلی اثر نمی‌گذارند.
          </p>
        </div>
        {canPublish ? (
          <button type="button" onClick={openPublish} className={buttonVariants({ size: 'lg' })}>
            <Plus aria-hidden="true" />
            {noProfile ? 'انتشار نسخهٔ نخست' : 'انتشار نسخهٔ جدید'}
          </button>
        ) : null}
      </header>

      {flash ? <Alert tone="info">{flash}</Alert> : null}

      {noProfile ? (
        <section role="status" className="rounded-xl border border-dashed border-line bg-white p-8 text-center">
          <h2 className="text-lg font-extrabold text-title">هنوز پروفایلی منتشر نشده است</h2>
          <p className="mx-auto mt-2 max-w-lg text-sm leading-7 text-sub">
            تا پیش از نخستین انتشار، ایجاد پروندهٔ واردات در این شرکت ممکن نیست؛ سقف‌ها از نسخهٔ پروفایل
            ثبت‌شده در هر پرونده خوانده می‌شوند.
          </p>
          {canPublish ? (
            <button type="button" onClick={openPublish} className={buttonVariants({ variant: 'outline', size: 'lg', className: 'mt-5' })}>
              انتشار نسخهٔ نخست
            </button>
          ) : null}
        </section>
      ) : (
        <section aria-labelledby="profile-current" className="rounded-xl border border-line bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <h2 id="profile-current" className="text-base font-bold text-ink">
              نسخهٔ جاری: <bdi dir="ltr" className="font-mono">v{active.profileVersion}</bdi>
            </h2>
            <span className="text-xs text-sub">
              انتشار: {formatTradeInstant(active.createdAtUtc)}
            </span>
          </div>
          <dl className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            {caps.map((cap) => (
              <Field key={cap.key} label={cap.label}>
                <span title={cap.hint}>{fa(active[cap.key])}</span>
              </Field>
            ))}
            <Field label="امکان تغییر فروشنده در پرونده">
              <StatusBadge status={active.allowProformaSellerChange ? 'active' : 'inactive'} />
            </Field>
          </dl>
          <div className="mt-4">
            <p className="text-xs font-semibold text-sub">قواعد اینکوترمز مجاز (Incoterms 2020)</p>
            <ul className="mt-2 flex flex-wrap gap-1.5">
              {active.allowedIncoterms.map((code) => (
                <li key={code}>
                  <bdi
                    dir="ltr"
                    className="inline-block rounded-md bg-cool px-2 py-1 font-mono text-xs text-ink"
                    title={incoterms.incoterms.find((item) => item.code === code)?.nameFa}
                  >
                    {code}
                  </bdi>
                </li>
              ))}
            </ul>
          </div>
        </section>
      )}

      <DataTable
        caption="تاریخچهٔ نسخه‌های پروفایل"
        columns={historyColumns}
        rows={versions}
        getRowKey={(row) => `v${row.profileVersion}`}
        loading={false}
        error={null}
        emptyTitle="نسخه‌ای منتشر نشده است"
        emptyDescription="پس از نخستین انتشار، تاریخچهٔ نسخه‌ها اینجا نمایش داده می‌شود."
      />

      <ConfirmDialog
        open={publishOpen}
        title={noProfile ? 'انتشار نسخهٔ نخست پروفایل' : `انتشار نسخهٔ ${(active?.profileVersion ?? 0) + 1} پروفایل`}
        description={
          noProfile
            ? 'این نخستین نسخهٔ پروفایل این شرکت است و پس از انتشار تغییرناپذیر خواهد بود.'
            : 'این نسخه پس از انتشار تغییرناپذیر است و روی پرونده‌های قبلی اثر نمی‌گذارد.'
        }
        busy={publishing}
        confirmLabel="انتشار نسخه"
        onConfirm={publish}
        onCancel={() => {
          if (publishing) return;
          setPublishOpen(false);
          setPublishFailure(null);
        }}
      >
        <FormSection title="سقف‌ها و سیاست‌ها">
          {caps.map((cap) => (
            <FormField
              key={cap.key}
              label={cap.label}
              required
              error={clientIssues[cap.key as ProfileFieldKey] ?? publishFailure?.fieldErrors[cap.key as ProfileFieldKey]}
            >
              <Input
                type="number"
                min={1}
                step={1}
                inputMode="numeric"
                value={draft[cap.key]}
                onChange={(event) =>
                  setDraft((previous) => ({ ...previous, [cap.key]: event.target.value }))
                }
              />
            </FormField>
          ))}
          <FormField label="امکان تغییر فروشنده در پرونده" hint="با انتشار نسخهٔ جدید؛ تغییر فروشنده همیشه با پیش‌فاکتور جدید انجام می‌شود">
            <label className="flex h-10 items-center gap-2 text-sm text-ink">
              <input
                type="checkbox"
                className="size-4 accent-teal-deep"
                checked={draft.allowProformaSellerChange}
                onChange={(event) => setDraft((previous) => ({ ...previous, allowProformaSellerChange: event.target.checked }))}
              />
              تغییر فروشنده مجاز است
            </label>
          </FormField>
        </FormSection>
        <FormSection title="قواعد اینکوترمز مجاز">
          {incoterms.status === 'loading' ? (
            <p className="text-sm text-sub">در حال بارگذاری کاتالوگ اینکوترمز…</p>
          ) : incoterms.status === 'error' ? (
            <div className="flex items-center justify-between gap-3 rounded-lg border border-line bg-cool p-3">
              <p className="text-sm text-ink">بارگذاری کاتالوگ اینکوترمز انجام نشد.</p>
              <button type="button" onClick={incoterms.retry} className={buttonVariants({ variant: 'outline' })}>
                <RefreshCw aria-hidden="true" />
                تلاش دوباره
              </button>
            </div>
          ) : (
            <fieldset className="mt-1">
              <legend className="sr-only">انتخاب قواعد اینکوترمز مجاز</legend>
              <ul className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
                {incoterms.incoterms.map((item) => (
                  <li key={item.code}>
                    <label className="flex h-9 items-center gap-2 rounded-lg border border-line bg-white px-2 text-sm text-ink">
                      <input
                        type="checkbox"
                        className="size-4 accent-teal-deep"
                        checked={draft.allowedIncoterms.has(item.code)}
                        onChange={() => toggleIncoterm(item.code)}
                      />
                      <bdi dir="ltr" className="font-mono text-xs">{item.code}</bdi>
                      <span className="truncate text-xs text-sub">{item.nameFa}</span>
                    </label>
                  </li>
                ))}
              </ul>
              {clientIssues.allowedIncoterms ? (
                <p role="alert" className="mt-2 text-xs font-semibold text-danger">{clientIssues.allowedIncoterms}</p>
              ) : null}
            </fieldset>
          )}
          {publishFailure?.fieldErrors.allowedIncoterms ? (
            <div className="sm:col-span-2">
              <p role="alert" className="text-xs font-semibold text-danger">
                {publishFailure.fieldErrors.allowedIncoterms}
              </p>
            </div>
          ) : null}
        </FormSection>
        {active ? (
          <FormSection title="تغییرها نسبت به نسخهٔ جاری">
            {diffRows.length === 0 ? (
              <p className="text-sm text-sub">تغییری نسبت به نسخهٔ جاری وارد نشده است؛ انتشار نسخهٔ یکسان لازم نیست.</p>
            ) : (
              <table className="w-full text-sm">
                <caption className="sr-only">تغییرها نسبت به نسخهٔ جاری</caption>
                <thead>
                  <tr className="text-xs text-sub">
                    <th scope="col" className="pb-2 text-start font-semibold">تنظیم</th>
                    <th scope="col" className="pb-2 text-start font-semibold">مقدار فعلی</th>
                    <th scope="col" className="pb-2 text-start font-semibold">مقدار جدید</th>
                  </tr>
                </thead>
                <tbody>
                  {diffRows.map((row) => (
                    <tr key={row.label} className="border-t border-line">
                      <th scope="row" className="py-2 text-start font-medium text-ink">{row.label}</th>
                      <td className="py-2 text-sub">{row.from}</td>
                      <td className="py-2 font-semibold text-teal-deep">{row.to}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </FormSection>
        ) : null}
        {publishFailure ? (
          <Alert tone="error">
            {publishFailure.kind === 'validation'
              ? 'برخی فیلدها نامعتبرند؛ خطاها را بررسی و اصلاح کنید.'
              : publishFailure.message}
          </Alert>
        ) : null}
      </ConfirmDialog>
    </div>
  );
}

function isNotFound(error: Error): boolean {
  // The shared ApiError carries the status; an unknown error type is treated as a real failure.
  return 'status' in error && (error as { status?: unknown }).status === 404;
}
