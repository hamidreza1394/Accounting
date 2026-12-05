import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Lock, Plus, RefreshCw, Trash2 } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { Alert } from '@/components/ui/Alert';
import { AuditTimeline, type AuditTimelineEvent } from '@/components/ui/AuditTimeline';
import { buttonVariants } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { DataTable, type DataTableColumn } from '@/components/ui/DataTable';
import { FormField, Input } from '@/components/ui/FormField';
import { SearchableCombobox, type ComboboxOption } from '@/components/ui/SearchableCombobox';
import { StatusBadge } from '@/components/ui/StatusBadge';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { useDocumentTitle, useParams } from '@/lib/router';
import { isAbortError } from '@/lib/staleGuard';
import { useTradeAccess } from '../access/TradeAccess';
import {
  addImportCaseItem,
  getImportCase,
  listProducts,
  removeImportCaseItem,
  replaceImportCaseItem,
} from '../api/tradeClient';
import type { ImportCaseChangeKind, ImportCaseDetail, ImportCaseHistoryEntry, ImportCaseItem } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { invalidateImportCaseList } from '../lib/importCaseListRefresh';
import { clearImportCaseFlash, importCaseFlashText, peekImportCaseFlash } from '../lib/importCaseFlash';
import { importCaseLimits, validateItemReason } from '../lib/importCaseValidation';
import type { ImportCaseFieldKey } from '../lib/tradeErrors';
import { isForbiddenFailure, isModuleBlocked, mapImportCaseFailure, type TradeFailure } from '../lib/tradeErrors';
import { formatTradeInstant } from '../lib/tradeFormat';

type Props = { onUnauthenticated: (error: unknown) => boolean };

type Dialog = { kind: 'add' } | { kind: 'replace'; line: number; currentCode: string } | { kind: 'remove'; line: number };

const changeKindLabels: Record<ImportCaseChangeKind, string> = {
  Added: 'افزودن کالا',
  Replaced: 'اصلاح کالا',
  Removed: 'حذف کالا',
};

const faNumber = new Intl.NumberFormat('fa-IR', { useGrouping: false });
const fa = (value: number): string => faNumber.format(value);

function toTimelineEvent(entry: ImportCaseHistoryEntry): AuditTimelineEvent {
  const line = `ردیف ${fa(entry.lineNumber)}`;
  const product = entry.newProduct ?? entry.previousProduct;
  const tone = entry.kind === 'Removed' ? 'danger' : entry.kind === 'Replaced' ? 'warning' : 'success';
  const icon =
    entry.kind === 'Removed' ? (
      <Trash2 size={17} />
    ) : entry.kind === 'Replaced' ? (
      <RefreshCw size={17} />
    ) : (
      <Plus size={17} />
    );
  const reason = entry.reason
    ? `دلیل: ${entry.reason}`
    : 'بدون دلیل (ثبت اولیهٔ کالاها هنگام ایجاد پرونده)';
  return {
    id: `history-${entry.sequence}`,
    label: `${changeKindLabels[entry.kind]} ${line} — ${reason}`,
    tone,
    icon,
    occurredAt: entry.occurredAtUtc,
    detail: product?.code ?? null,
  };
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-1">
      <dt className="text-xs font-semibold text-sub">{label}</dt>
      <dd className="min-h-6 text-sm text-ink">{children}</dd>
    </div>
  );
}

/**
 * The case detail (`GET /trade/import-cases/{id}`): the header facts, the active goods and the full
 * append-only change history. Every goods change carries a mandatory reason; a case that received an order
 * registration number shows its lock and offers no change actions (the server answers 409
 * `trade_items_locked` anyway — the UI only mirrors the state).
 */
export function ImportCaseDetailPage({ onUnauthenticated }: Props) {
  const { id = '' } = useParams();
  const access = useTradeAccess();
  const canUpdate = access.can('import-case.update');

  const [detail, setDetail] = useState<ImportCaseDetail | null>(null);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ImportCaseFieldKey> | null>(null);
  const [attempt, setAttempt] = useState(0);

  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [dialogReason, setDialogReason] = useState('');
  const [dialogProduct, setDialogProduct] = useState<ComboboxOption | null>(null);
  const [dialogReasonIssue, setDialogReasonIssue] = useState<string | null>(null);
  const [dialogFailure, setDialogFailure] = useState<TradeFailure<ImportCaseFieldKey> | null>(null);
  const [mutating, setMutating] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  // The product picker only serves the add/replace dialogs; the item endpoints themselves never
  // require the product view permission, so a 403 degrades to an explanation, not a broken dialog.
  const [productsForbidden, setProductsForbidden] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setFailure(null);
    getImportCase(id, controller.signal)
      .then((loaded) => {
        if (controller.signal.aborted) return;
        setDetail(loaded);
        // The one-shot message of the form page that navigated here (creation/replacement).
        const flashKind = peekImportCaseFlash(loaded.id);
        if (flashKind) {
          setNotice(importCaseFlashText[flashKind]);
          clearImportCaseFlash();
        }
        setLoading(false);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapImportCaseFailure(cause));
        setLoading(false);
      });
    return () => controller.abort();
  }, [id, attempt, onUnauthenticated]);

  useDocumentTitle('جزئیات پروندهٔ واردات');
  usePageBreadcrumb([
    { label: 'بازرگانی خارجی' },
    { label: 'پرونده‌های واردات', to: '/trade/import-cases' },
    { label: 'جزئیات پرونده' },
  ]);

  const items = useMemo(() => detail?.items ?? [], [detail]);
  const history = useMemo(() => [...(detail?.itemHistory ?? [])].reverse(), [detail]);
  const events = useMemo<readonly AuditTimelineEvent[]>(() => history.map(toTimelineEvent), [history]);

  const openDialog = (next: Dialog) => {
    setDialog(next);
    setDialogReason('');
    setDialogProduct(null);
    setDialogReasonIssue(null);
    setDialogFailure(null);
  };

  const searchProducts = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    try {
      const response = await listProducts(
        { ...(query === '' ? {} : { search: query }), isActive: true, page: 1, pageSize: 20 },
        signal,
      );
      setProductsForbidden(false);
      const current = items.map((item) => item.product.productId);
      return response.items.map((product) => ({
        value: product.id,
        label: product.name,
        code: product.code,
        description: product.hsCode ? `${product.baseUnitCode} · ${product.hsCode}` : product.baseUnitCode,
        disabled: current.includes(product.id),
      }));
    } catch (cause: unknown) {
      if (!isAbortError(cause) && isForbiddenFailure(cause)) setProductsForbidden(true);
      throw cause;
    }
  };

  const closeDialog = () => {
    if (mutating) return;
    setDialog(null);
    setDialogFailure(null);
  };

  const runMutation = async () => {
    if (!detail || !dialog || mutating) return;
    // The stale message dies with this attempt: a valid reason clears the previous issue (null),
    // an invalid one shows the current error — never both at once.
    const reasonIssue = validateItemReason(dialogReason);
    setDialogReasonIssue(reasonIssue ?? null);
    if (reasonIssue) {
      return;
    }
    const needsProduct = dialog.kind === 'add' || dialog.kind === 'replace';
    if (needsProduct && dialogProduct === null) {
      setDialogReasonIssue(null);
      setDialogFailure({
        kind: 'validation',
        message: 'کالای ردیف را انتخاب کنید.',
        fieldErrors: { productId: 'کالای ردیف را انتخاب کنید.' },
        status: null,
      });
      return;
    }

    setMutating(true);
    setDialogFailure(null);
    try {
      const updated =
        dialog.kind === 'add'
          ? await addImportCaseItem(detail.id, dialogProduct!.value, dialogReason.trim())
          : dialog.kind === 'replace'
            ? await replaceImportCaseItem(detail.id, dialog.line, dialogProduct!.value, dialogReason.trim())
            : await removeImportCaseItem(detail.id, dialog.line, dialogReason.trim());
      setDetail(updated);
      invalidateImportCaseList();
      setDialog(null);
      setNotice('تغییر کالاهای پرونده با ثبت دلیل و تاریخچه انجام شد.');
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      const mapped = mapImportCaseFailure(cause);
      if (mapped.status === 409) {
        // A 409 usually means another user changed the case first (lock or row version): reload in
        // the background so the lock banner and the action gates reflect the real server state; the
        // dialog stays open with the failure message.
        setAttempt((value) => value + 1);
      }
      setDialogFailure(mapped);
    } finally {
      setMutating(false);
    }
  };

  const dialogTitle =
    dialog?.kind === 'add'
      ? 'افزودن کالا به پرونده'
      : dialog?.kind === 'replace'
        ? `اصلاح کالای ردیف ${fa(dialog.line)}`
        : dialog?.kind === 'remove'
          ? `حذف کالای ردیف ${fa(dialog.line)}`
          : '';
  const dialogConfirmLabel = dialog?.kind === 'remove' ? 'حذف ردیف' : 'ثبت تغییر';

  if (loading) return <LoadingState label="در حال بارگذاری پرونده…" />;
  if (isModuleBlocked(failure)) return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  if (failure?.kind === 'forbidden') return <TradeForbidden />;
  if (failure || detail === null) {
    return <ErrorState message={failure?.message ?? 'دریافت پرونده انجام نشد.'} onRetry={() => setAttempt((value) => value + 1)} />;
  }

  const columns = [
    {
      key: 'line',
      header: 'ردیف',
      cell: (item: ImportCaseItem) => <span className="text-sm font-semibold text-ink">{fa(item.lineNumber)}</span>,
    },
    {
      key: 'code',
      header: 'کد کالا',
      cell: (item: ImportCaseItem) => (
        <bdi dir="ltr" className="whitespace-nowrap font-mono text-xs">
          {item.product.code}
        </bdi>
      ),
    },
    { key: 'name', header: 'نام کالا', cell: (item: ImportCaseItem) => <span className="text-sm text-ink">{item.product.name}</span> },
    {
      key: 'hs',
      header: 'کد تعرفه',
      cell: (item: ImportCaseItem) =>
        item.product.hsCode ? (
          <bdi dir="ltr" className="font-mono text-xs text-sub">
            {item.product.hsCode}
          </bdi>
        ) : (
          <span className="text-sub">—</span>
        ),
    },
    ...(canUpdate && !detail.areItemsLocked
      ? [
          {
            key: 'actions',
            header: 'عملیات',
            cell: (item: ImportCaseItem) => (
              <span className="flex flex-wrap gap-2">
                <button
                  type="button"
                  onClick={() => openDialog({ kind: 'replace', line: item.lineNumber, currentCode: item.product.code })}
                  className={buttonVariants({ variant: 'outline', size: 'sm' })}
                >
                  <RefreshCw aria-hidden="true" size={14} />
                  اصلاح
                </button>
                <button
                  type="button"
                  onClick={() => openDialog({ kind: 'remove', line: item.lineNumber })}
                  className={buttonVariants({ variant: 'outline', size: 'sm', className: 'text-danger' })}
                >
                  <Trash2 aria-hidden="true" size={14} />
                  حذف
                </button>
              </span>
            ),
          } satisfies DataTableColumn<ImportCaseItem>,
        ]
      : []),
  ] as readonly DataTableColumn<ImportCaseItem>[];

  return (
    <div className="space-y-5">
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="flex flex-wrap items-center gap-2 text-2xl font-extrabold tracking-tight text-title">
            <bdi dir="ltr" className="font-mono">{detail.caseNumberDisplay}</bdi>
            {detail.areItemsLocked ? (
              <span className="flex items-center gap-1.5 rounded-lg border border-warning/40 bg-warning-soft px-2 py-1 text-xs font-bold text-warning">
                <Lock aria-hidden="true" size={14} />
                کالاها قفل‌شده
              </span>
            ) : (
              <StatusBadge status="active" />
            )}
          </h1>
          <p className="mt-1 max-w-3xl text-sm leading-7 text-sub">
            پروندهٔ واردات این شرکت با نسخهٔ پروفایل <bdi dir="ltr" className="font-mono">v{detail.profileVersion}</bdi>؛
            هر تغییر کالا پس از ایجاد با دلیل ثبت و در تاریخچهٔ پایین صفحه نگه داشته می‌شود و هیچ تغییری حذف یا بازنویسی
            نمی‌شود.
          </p>
        </div>
        {canUpdate && !detail.areItemsLocked ? (
          <button type="button" onClick={() => openDialog({ kind: 'add' })} className={buttonVariants({ size: 'lg' })}>
            <Plus aria-hidden="true" />
            افزودن کالا
          </button>
        ) : null}
      </header>

      {notice ? <Alert tone="info">{notice}</Alert> : null}
      {detail.areItemsLocked ? (
        <Alert tone="warning">
          کالاهای این پرونده پس از ثبت‌سفارش قفل شده‌اند
          {detail.itemsLockedAtUtc ? ` (${formatTradeInstant(detail.itemsLockedAtUtc)})` : ''} و با هیچ مسیری قابل تغییر
          نیستند.
        </Alert>
      ) : null}

      <section aria-labelledby="case-facts" className="rounded-xl border border-line bg-white p-5">
        <h2 id="case-facts" className="text-base font-bold text-ink">
          خلاصهٔ پرونده
        </h2>
        <dl className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          <Field label="تعداد کالای فعال">
            {fa(detail.items.length)} از {fa(detail.maxItemsPerCase)}
          </Field>
          <Field label={`سقف کالا (نسخهٔ v${detail.profileVersion})`}>{fa(detail.maxItemsPerCase)}</Field>
          <Field label="تاریخ ایجاد">{formatTradeInstant(detail.createdAtUtc)}</Field>
          <Field label="وضعیت کالاها">{detail.areItemsLocked ? 'قفل‌شده پس از ثبت‌سفارش' : 'قابل تغییر'}</Field>
        </dl>
        {detail.replacesImportCaseId ? (
          <dl className="mt-4 grid gap-4 rounded-lg border border-line bg-cool p-4 sm:grid-cols-2">
            <Field label="جایگزین پروندهٔ قبلی">بله — این پرونده جایگزین یک پروندهٔ دیگر شده است</Field>
            <Field label="دلیل جایگزینی">{detail.replacementReason}</Field>
            <Field label="مدرک قابل ردیابی">
              <bdi dir="ltr" className="font-mono text-xs">{detail.replacementEvidenceReference}</bdi>
            </Field>
          </dl>
        ) : null}
      </section>

      <DataTable
        caption="کالاهای پرونده"
        columns={columns}
        rows={items}
        getRowKey={(item) => `line-${item.lineNumber}`}
        loading={false}
        error={null}
        emptyTitle="کالایی روی پرونده نیست"
        emptyDescription={
          canUpdate && !detail.areItemsLocked ? (
            'با «افزودن کالا» نخستین کالا را روی پرونده بگذارید.'
          ) : (
            'این پرونده در حال حاضر کالای فعالی ندارد.'
          )
        }
      />

      <section aria-labelledby="case-history" className="space-y-3">
        <h2 id="case-history" className="text-base font-bold text-ink">
          تاریخچهٔ تغییرات کالاها
        </h2>
        {events.length === 0 ? (
          <p className="rounded-xl border border-dashed border-line bg-white p-6 text-center text-sm text-sub">
            هنوز تغییری ثبت نشده است.
          </p>
        ) : (
          <AuditTimeline
            label="تاریخچهٔ تغییرات کالاهای پرونده"
            events={events}
            detailLabel="کد کالا"
            detailFallback="بدون کالا"
          />
        )}
      </section>

      <ConfirmDialog
        open={dialog !== null}
        title={dialogTitle}
        description={
          dialog?.kind === 'remove'
            ? 'ردیف حذف می‌شود اما شمارهٔ آن هرگز به کالای دیگری داده نمی‌شود و تاریخچه حفظ می‌ماند.'
            : 'هر تغییر کالا با دلیل در تاریخچهٔ پرونده ثبت می‌شود.'
        }
        busy={mutating}
        confirmLabel={dialogConfirmLabel}
        onConfirm={runMutation}
        onCancel={closeDialog}
      >
        {dialog?.kind === 'replace' ? (
          <p className="text-sm text-sub">
            کالای فعلی این ردیف: <bdi dir="ltr" className="font-mono text-xs">{dialog.currentCode}</bdi>
          </p>
        ) : null}
        {dialog?.kind !== 'remove' && dialog !== null ? (
          <FormField label="کالای ردیف" required error={dialogFailure?.fieldErrors.productId}>
            <SearchableCombobox
              value={dialogProduct?.value ?? null}
              selectedOption={dialogProduct}
              onChange={(_, option) => setDialogProduct(option)}
              loadOptions={searchProducts}
              aria-label="جست‌وجو و انتخاب کالای ردیف"
              placeholder="کد یا نام کالا…"
              emptyText="کالایی با این عبارت پیدا نشد"
              loadingText="در حال جست‌وجوی کالا…"
              errorText="بارگذاری کالاهای این شرکت انجام نشد."
              retryLabel="تلاش دوباره"
              searchDelayMs={250}
            />
          </FormField>
        ) : null}
        {dialog && dialog.kind !== 'remove' && productsForbidden ? (
          <Alert tone="warning">
            برای جست‌وجوی کالا مجوز «کالا — مشاهده» لازم است و این مجوز را ندارید؛ افزودن یا اصلاح ردیف بدون انتخاب
            کالا ممکن نیست. حذف ردیف بدون این مجوز هم کار می‌کند.
          </Alert>
        ) : null}
        <FormField
          label="دلیل تغییر"
          required
          hint={`حداکثر ${importCaseLimits.reason.toLocaleString('fa-IR')} نویسه`}
          error={dialogReasonIssue ?? dialogFailure?.fieldErrors.reason}
        >
          <Input value={dialogReason} maxLength={importCaseLimits.reason} onChange={(event) => setDialogReason(event.target.value)} />
        </FormField>
        {dialogFailure?.kind === 'validation' && Object.keys(dialogFailure.fieldErrors).length === 0 ? (
          <Alert tone="error">{dialogFailure.message}</Alert>
        ) : null}
        {dialogFailure && dialogFailure.kind !== 'validation' ? <Alert tone="error">{dialogFailure.message}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
