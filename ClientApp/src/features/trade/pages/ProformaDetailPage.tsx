import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Lock, Plus, RefreshCw } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { toAsciiDigits } from '@/lib/digits';
import { useDocumentTitle, useParams } from '@/lib/router';
import { Alert } from '@/components/ui/Alert';
import { Button, buttonVariants } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { DataTable, type DataTableColumn } from '@/components/ui/DataTable';
import { FormField, Input } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { JalaliDateField } from '@/components/ui/JalaliDateField';
import { Tabs } from '@/components/ui/Tabs';
import { StatusBadge } from '@/components/ui/StatusBadge';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { Link } from '@/lib/router';
import { isAbortError } from '@/lib/staleGuard';
import { useTradeAccess } from '../access/TradeAccess';
import {
  changeProformaValidity,
  compareProformaRevisions,
  finalizeProforma,
  getProforma,
  getProformaRevision,
  listProformaRevisions,
} from '../api/tradeClient';
import type {
  ProformaDetail,
  ProformaRevisionDetail,
  ProformaRevisionSummary,
  ProformaStatus,
} from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { clearProformaFlash, proformaFlashText, peekProformaFlash, type ProformaFlashKind } from '../lib/proformaFlash';
import { invalidateProformaList, useProformaListVersion } from '../lib/proformaListRefresh';
import { paymentMethodLabel, proformaStatusLabel, proformaStatusTone } from '../lib/tradeLabels';
import type { ProformaFieldKey } from '../lib/tradeErrors';
import { isModuleBlocked, mapProformaFailure, type TradeFailure } from '../lib/tradeErrors';
import { formatTradeDate, formatTradeDecimal, formatTradeInstant } from '../lib/tradeFormat';

type Props = { onUnauthenticated: (error: unknown) => boolean };

type TabId = 'current' | 'history' | 'compare';

const faNumber = new Intl.NumberFormat('fa-IR', { useGrouping: false });
const fa = (value: number): string => faNumber.format(value);

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-1">
      <dt className="text-xs font-semibold text-sub">{label}</dt>
      <dd className="min-h-6 text-sm text-ink">{children}</dd>
    </div>
  );
}

function TermsTable({ revision }: { revision: NonNullable<ProformaRevisionDetail['revision']> }) {
  const lineColumns = useMemo<readonly DataTableColumn<NonNullable<ProformaRevisionDetail['revision']>['lines'][number]>[]>(
    () => [
      { key: 'line', header: 'ردیف', cell: (line) => fa(line.lineNumber) },
      { key: 'product', header: 'کالا', cell: (line) => line.productName },
      { key: 'hsCode', header: 'کد تعرفه', cell: (line) => (line.hsCode ? <bdi dir="ltr" className="font-mono text-xs">{line.hsCode}</bdi> : '—') },
      { key: 'quantity', header: 'مقدار', cell: (line) => <bdi dir="ltr">{formatTradeDecimal(line.tradeQuantity)} {line.tradeUnitCode}</bdi> },
      { key: 'unitPrice', header: 'فیٔ واحد', cell: (line) => <bdi dir="ltr">{formatTradeDecimal(line.unitPrice)}</bdi> },
    ],
    [],
  );
  const stageColumns = useMemo<readonly DataTableColumn<NonNullable<ProformaRevisionDetail['revision']>['stages'][number]>[]>(
    () => [
      { key: 'stage', header: 'مرحله', cell: (stage) => fa(stage.stageNumber) },
      { key: 'method', header: 'روش پرداخت', cell: (stage) => paymentMethodLabel(stage.methodCode) },
      { key: 'percent', header: 'درصد', cell: (stage) => (stage.percent === null ? '—' : <bdi dir="ltr">{formatTradeDecimal(stage.percent)}٪</bdi>) },
      { key: 'amount', header: 'مبلغ', cell: (stage) => <bdi dir="ltr">{formatTradeDecimal(stage.amount)}</bdi> },
    ],
    [],
  );
  return (
    <div className="space-y-4">
      <dl className="grid gap-3 rounded-xl border border-line bg-white p-4 sm:grid-cols-2 lg:grid-cols-4">
        <Field label="نسخه">{fa(revision.revisionNumber)}</Field>
        <Field label="تاریخ اعتبار">{formatTradeDate(revision.validUntil)}</Field>
        <Field label="ارز">{revision.currencyCode}</Field>
        <Field label="Incoterm">{revision.incotermCode ?? '—'}</Field>
        <Field label="مبلغ نهایی"><bdi dir="ltr">{formatTradeDecimal(revision.finalAmount)}</bdi></Field>
        <Field label="وضعیت">
          <StatusBadge status={revision.isFinalized ? 'active' : 'inactive'}>
            {revision.isFinalized ? 'نهایی‌شده' : 'پیش‌نویس'}
          </StatusBadge>
        </Field>
        <Field label="ایجادکننده">{revision.createdByUserId}</Field>
        <Field label="تاریخ ایجاد">{formatTradeInstant(revision.createdAtUtc)}</Field>
        {revision.reason ? <Field label="دلیل تغییر">{revision.reason}</Field> : null}
        {revision.finalizedAtUtc ? <Field label="تاریخ نهایی‌شدن">{formatTradeInstant(revision.finalizedAtUtc)}</Field> : null}
      </dl>
      <DataTable
        caption={`کالاهای نسخهٔ ${fa(revision.revisionNumber)}`}
        columns={lineColumns}
        rows={revision.lines}
        getRowKey={(line) => String(line.lineNumber)}
        emptyTitle="ردیفی ثبت نشده است"
      />
      <DataTable
        caption={`برنامهٔ پرداخت نسخهٔ ${fa(revision.revisionNumber)}`}
        columns={stageColumns}
        rows={revision.stages}
        getRowKey={(stage) => String(stage.stageNumber)}
        emptyTitle="مرحله‌ای ثبت نشده است"
      />
    </div>
  );
}

const comparedFieldLabels: Record<string, string> = {
  validUntil: 'تاریخ اعتبار',
  currencyCode: 'ارز',
  incotermCode: 'Incoterm',
  finalAmount: 'مبلغ نهایی',
  lines: 'ردیف‌های کالا',
  paymentPlan: 'برنامهٔ پرداخت',
};

function ValidityChangeTable({ changes, revisions }: { changes: ProformaDetail['validityChanges']; revisions: ProformaDetail['revisions'] }) {
  if (changes.length === 0) return null;
  return (
    <div className="overflow-x-auto rounded-xl border border-line bg-white">
      <table className="w-full text-sm">
        <caption className="px-3 py-2 text-start font-bold text-ink">تغییرات تاریخ اعتبار پیش‌نویس</caption>
        <thead className="bg-cool/40">
          <tr>
            {['نسخه', 'تاریخ پیشین', 'تاریخ تازه', 'دلیل', 'کاربر', 'زمان'].map((title) => (
              <th key={title} scope="col" className="px-3 py-2 text-start font-semibold">{title}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {changes.map((change, index) => {
            const revision = revisions.find((candidate) => candidate.id === change.revisionId);
            return (
              <tr key={index}>
                <td className="px-3 py-2">{revision ? fa(revision.revisionNumber) : '—'}</td>
                <td className="px-3 py-2">{formatTradeDate(change.previousValidUntil)}</td>
                <td className="px-3 py-2">{formatTradeDate(change.newValidUntil)}</td>
                <td className="px-3 py-2">{change.reason}</td>
                <td className="px-3 py-2"><bdi dir="ltr" className="font-mono text-xs">{change.changedByUserId}</bdi></td>
                <td className="px-3 py-2">{formatTradeInstant(change.changedAtUtc)}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

function RevisionRow({ revision, current }: { revision: ProformaRevisionSummary; current: boolean }) {
  return (
    <tr>
      <td>{fa(revision.revisionNumber)}</td>
      <td>{formatTradeDate(revision.validUntil)}</td>
      <td>
        <StatusBadge status={revision.isFinalized ? 'active' : 'inactive'}>
          {revision.isFinalized ? 'نهایی‌شده' : 'پیش‌نویس'}
        </StatusBadge>
      </td>
      <td>{revision.reason ?? '—'}</td>
      <td>{formatTradeInstant(revision.createdAtUtc)}</td>
      <td>{current ? <span className="text-xs font-bold text-teal-deep">نسخهٔ جاری</span> : null}</td>
    </tr>
  );
}

/**
 * The Proforma detail (`GET /trade/proformas/{id}`, `/revisions`, `/revisions/{n}`, `/revisions/{from}/compare/{to}`):
 * the header facts, the current Revision's lines and payment plan, the full revision history and a comparison of
 * two Revisions. A Draft can be edited and finalized; a finalized Proforma can get a new Revision (with a
 * mandatory reason) or a validity change (with a mandatory reason). Earlier Revisions stay untouched.
 */
export function ProformaDetailPage({ onUnauthenticated }: Props) {
  const { id = '' } = useParams();
  const access = useTradeAccess();
  const canUpdate = access.can('proforma.update');
  const canApprove = access.can('proforma.approve');

  const [detail, setDetail] = useState<ProformaDetail | null>(null);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);
  const [attempt, setAttempt] = useState(0);
  // Bumped after a write so the Revision history and the current Revision are re-read without a full page reload.
  const [revisionsAttempt, setRevisionsAttempt] = useState(0);

  const [tab, setTab] = useState<TabId>('current');
  const [currentRevision, setCurrentRevision] = useState<ProformaRevisionDetail | null>(null);
  const [history, setHistory] = useState<readonly ProformaRevisionSummary[]>([]);

  const [compareFrom, setCompareFrom] = useState<string>('');
  const [compareTo, setCompareTo] = useState<string>('');
  const [comparison, setComparison] = useState<Awaited<ReturnType<typeof compareProformaRevisions>> | null>(null);
  const [compareFailure, setCompareFailure] = useState<string | null>(null);
  // Only the newest comparison request may write its answer.
  const compareRequest = useRef(0);

  // The row version of the terms on screen, and the one captured when a confirmation was opened: a background
  // re-read must never let the user confirm something they have not seen.
  const [termsVersion, setTermsVersion] = useState<string | null>(null);
  const [reviewedVersion, setReviewedVersion] = useState('');
  const [finalizeOpen, setFinalizeOpen] = useState(false);
  const [mutating, setMutating] = useState(false);
  const [mutateFailure, setMutateFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);
  const [validityOpen, setValidityOpen] = useState(false);
  const [validityDate, setValidityDate] = useState('');
  const [validityReason, setValidityReason] = useState('');
  const [notice, setNotice] = useState<string | null>(null);

  // A write on another workspace pane leaves this one mounted with an old RowVersion; re-read it then.
  const dataVersion = useProformaListVersion();
  const shownId = useRef<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    if (shownId.current !== id) setLoading(true);
    setFailure(null);
    getProforma(id, controller.signal)
      .then((loaded) => {
        if (controller.signal.aborted) return;
        shownId.current = id;
        setDetail(loaded);
        const flashKind = peekProformaFlash(loaded.id);
        if (flashKind) {
          setNotice(proformaFlashText[flashKind]);
          clearProformaFlash();
        }
        setLoading(false);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapProformaFailure(cause));
        setLoading(false);
      });
    return () => controller.abort();
  }, [id, attempt, dataVersion, onUnauthenticated]);

  useEffect(() => {
    if (detail === null) return;
    const controller = new AbortController();
    listProformaRevisions(id, controller.signal)
      .then((response) => {
        if (controller.signal.aborted) return;
        setHistory(response.items);
        const currentNumber = detail.currentRevisionNumber;
        setCompareFrom(String(currentNumber));
        setCompareTo(String(Math.max(1, currentNumber - 1)));
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapProformaFailure(cause));
      });
    return () => controller.abort();
  }, [id, detail, revisionsAttempt, onUnauthenticated]);

  useEffect(() => {
    if (detail === null || history.length === 0) return;
    const controller = new AbortController();
    getProformaRevision(id, detail.currentRevisionNumber, controller.signal)
      .then((response) => {
        if (controller.signal.aborted) return;
        setCurrentRevision(response);
        setTermsVersion(detail.rowVersion);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapProformaFailure(cause));
      });
    return () => controller.abort();
  }, [id, detail, history.length, revisionsAttempt, onUnauthenticated]);

  // A comparison belongs to the data it was read from: a re-read drops it, including an answer still on its way.
  useEffect(() => {
    compareRequest.current += 1;
    setComparison(null);
    setCompareFailure(null);
  }, [id, attempt, dataVersion]);

  useDocumentTitle('جزئیات پیش‌فاکتور');
  usePageBreadcrumb([
    { label: 'بازرگانی خارجی' },
    { label: 'پیش‌فاکتورها', to: '/trade/proformas' },
    { label: 'جزئیات پیش‌فاکتور' },
  ]);

  const status: ProformaStatus | null = detail?.status ?? null;
  const isDraft = status === 'Draft';
  const isFinalized = status === 'Finalized';

  const runMutation = async (action: () => Promise<ProformaDetail>, flashKind: ProformaFlashKind) => {
    if (mutating) return;
    setMutating(true);
    setMutateFailure(null);
    try {
      const fresh = await action();
      setDetail(fresh);
      setNotice(proformaFlashText[flashKind]);
      invalidateProformaList();
      // Re-read the Revisions too: a finalization changes the current Revision's audit and immutability.
      setRevisionsAttempt((value) => value + 1);
      setFinalizeOpen(false);
      setValidityOpen(false);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      // The open dialog stays, shows the refusal and keeps what was typed.
      setMutateFailure(mapProformaFailure(cause));
    } finally {
      setMutating(false);
    }
  };

  const closeDialogs = () => {
    setFinalizeOpen(false);
    setValidityOpen(false);
    // A conflict means the screen is old: closing the dialog re-reads it.
    if (mutateFailure?.kind === 'concurrency') {
      setMutateFailure(null);
      setNotice('این پیش‌فاکتور تغییر کرده بود؛ اطلاعات تازه بارگیری شد. پیش از ادامه آن را بازبینی کنید.');
      setAttempt((value) => value + 1);
    }
  };

  const submitCompare = async () => {
    if (compareFrom === '' || compareTo === '' || compareFrom === compareTo) return;
    const request = ++compareRequest.current;
    setCompareFailure(null);
    setComparison(null);
    try {
      const answer = await compareProformaRevisions(id, Number(compareFrom), Number(compareTo));
      if (request === compareRequest.current) setComparison(answer);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause) || request !== compareRequest.current) return;
      setCompareFailure(mapProformaFailure(cause).message);
    }
  };

  if (loading) return <LoadingState label="در حال دریافت پیش‌فاکتور…" />;
  if (isModuleBlocked(failure)) {
    return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  }
  if (failure?.kind === 'forbidden') return <TradeForbidden />;
  if (failure || detail === null) {
    return <ErrorState message={failure?.message ?? 'پیش‌فاکتور پیدا نشد.'} onRetry={() => setAttempt((value) => value + 1)} />;
  }

  const tabItems = [
    {
      id: 'current' as const,
      label: 'نسخهٔ جاری',
      content: currentRevision ? (
        <TermsTable revision={currentRevision.revision} />
      ) : (
        <LoadingState label="در حال دریافت نسخهٔ جاری…" />
      ),
    },
    {
      id: 'history' as const,
      label: 'نسخه‌ها',
      content: (
        <div className="space-y-4">
        <div className="overflow-x-auto rounded-xl border border-line bg-white">
          <table className="w-full min-w-[640px] text-sm">
            <thead className="border-b border-line bg-cool/40 text-xs text-sub">
              <tr>
                <th className="px-3 py-2 text-start font-semibold">نسخه</th>
                <th className="px-3 py-2 text-start font-semibold">تاریخ اعتبار</th>
                <th className="px-3 py-2 text-start font-semibold">وضعیت</th>
                <th className="px-3 py-2 text-start font-semibold">دلیل تغییر</th>
                <th className="px-3 py-2 text-start font-semibold">تاریخ ایجاد</th>
                <th className="px-3 py-2 text-start font-semibold"></th>
              </tr>
            </thead>
            <tbody>
              {history.map((revision) => (
                <RevisionRow key={revision.id} revision={revision} current={revision.revisionNumber === detail.currentRevisionNumber} />
              ))}
            </tbody>
          </table>
        </div>
        <ValidityChangeTable changes={detail.validityChanges} revisions={detail.revisions} />
        </div>
      ),
    },
    {
      id: 'compare' as const,
      label: 'مقایسهٔ نسخه‌ها',
      content: (
        <div className="space-y-4">
          <div className="flex flex-wrap items-end gap-3 rounded-xl border border-line bg-white p-4">
            <FormField label="نسخهٔ مبدأ">
              <Input
                value={compareFrom}
                dir="ltr"
                inputMode="numeric"
                disabled={mutating}
                onChange={(event) => setCompareFrom(toAsciiDigits(event.target.value).replace(/[^\d]/g, ''))}
              />
            </FormField>
            <FormField label="نسخهٔ مقصد">
              <Input
                value={compareTo}
                dir="ltr"
                inputMode="numeric"
                disabled={mutating}
                onChange={(event) => setCompareTo(toAsciiDigits(event.target.value).replace(/[^\d]/g, ''))}
              />
            </FormField>
            <Button type="button" variant="outline" size="lg" disabled={mutating || history.length < 2} onClick={submitCompare}>
              مقایسه
            </Button>
            {history.length === 1 ? <p className="w-full text-xs text-sub">برای مقایسه دست‌کم دو نسخه لازم است.</p> : null}
          </div>
          {compareFailure ? <Alert tone="error">{compareFailure}</Alert> : null}
          {comparison ? (
            <>
              <Alert tone="info">
                زمینه‌های متفاوت: {comparison.changedFields.length === 0 ? 'بدون تفاوت' : comparison.changedFields.map((field) => comparedFieldLabels[field] ?? field).join('، ')}
              </Alert>
              <div className="grid gap-4 lg:grid-cols-2">
                <section className="min-w-0">
                  <h3 className="mb-2 text-sm font-bold text-ink">نسخهٔ {fa(comparison.fromRevisionNumber)}</h3>
                  <TermsTable revision={comparison.from} />
                </section>
                <section className="min-w-0">
                  <h3 className="mb-2 text-sm font-bold text-ink">نسخهٔ {fa(comparison.toRevisionNumber)}</h3>
                  <TermsTable revision={comparison.to} />
                </section>
              </div>
            </>
          ) : null}
        </div>
      ),
    },
  ];

  return (
    <div className="space-y-5">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-2xl font-extrabold tracking-tight text-title">
            <bdi dir="ltr" className="font-mono text-lg">{detail.proformaNumberDisplay}</bdi>
          </h1>
          <p className="mt-1 text-sm text-sub">
            پروندهٔ واردات: <Link to={`/trade/import-cases/${detail.importCaseId}`} className="font-medium text-teal-deep underline">{detail.importCaseId}</Link>
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {isDraft && canUpdate ? (
            <Link to={`/trade/proformas/${detail.id}/edit`} className={buttonVariants({ variant: 'outline', size: 'lg' })}>
              <RefreshCw aria-hidden="true" />
              ویرایش نسخهٔ پیش‌نویس
            </Link>
          ) : null}
          {isDraft && canApprove ? (
            <Button type="button" size="lg" disabled={termsVersion !== detail.rowVersion}
              onClick={() => {
                setReviewedVersion(detail.rowVersion);
                setMutateFailure(null);
                setFinalizeOpen(true);
              }}
            >
              نهایی‌کردن نسخهٔ جاری
            </Button>
          ) : null}
          {isFinalized && canUpdate ? (
            <>
              <Link to={`/trade/proformas/${detail.id}/revisions/new`} className={buttonVariants({ variant: 'outline', size: 'lg' })}>
                <Plus aria-hidden="true" />
                نسخهٔ جدید
              </Link>
              <Button type="button" variant="outline" size="lg" disabled={termsVersion !== detail.rowVersion} onClick={() => {
                  setReviewedVersion(detail.rowVersion);
                  setValidityDate(detail.validUntil);
                  setValidityReason('');
                  setMutateFailure(null);
                  setValidityOpen(true);
                }}
              >
                تغییر اعتبار
              </Button>
            </>
          ) : null}
        </div>
      </header>

      {notice ? <Alert tone="info">{notice}</Alert> : null}
      {mutateFailure && !finalizeOpen && !validityOpen ? <Alert tone="error">{mutateFailure.message}</Alert> : null}

      <dl className="grid gap-3 rounded-xl border border-line bg-white p-4 sm:grid-cols-2 lg:grid-cols-4">
        <Field label="وضعیت">
          <StatusBadge status={proformaStatusTone[detail.status]}>{proformaStatusLabel[detail.status]}</StatusBadge>
        </Field>
        <Field label="نسخهٔ جاری">{fa(detail.currentRevisionNumber)}</Field>
        <Field label="تاریخ اعتبار">{formatTradeDate(detail.validUntil)}</Field>
        <Field label="اعتبار">
          {detail.isExpired ? <span className="font-semibold text-warning">منقضی</span> : <span className="text-teal-deep">جاری</span>}
        </Field>
        <Field label="ایجادکننده">{detail.createdByUserId}</Field>
        <Field label="تاریخ ایجاد">{formatTradeInstant(detail.createdAtUtc)}</Field>
        <Field label="آخرین تغییر">{formatTradeInstant(detail.updatedAtUtc)}</Field>
        <Field label="فروشنده">{detail.sellerPartyId}</Field>
      </dl>

      {isFinalized ? (
        <p className="flex items-center gap-2 rounded-xl border border-line bg-cool/40 px-4 py-3 text-sm text-sub">
          <Lock aria-hidden="true" size={16} />
          نسخهٔ جاری نهایی شده و تغییرناپذیر است؛ هر تغییری نسخهٔ تازه‌ای می‌سازد.
        </p>
      ) : null}

      <Tabs label="نمایش پیش‌فاکتور" items={tabItems} value={tab} onValueChange={(next) => setTab(next as TabId)} />

      <ConfirmDialog
        open={finalizeOpen}
        title="نهایی‌کردن نسخهٔ جاری"
        description="پس از نهایی‌شدن، این نسخه تغییرناپذیر می‌شود و دیگر در همان نسخه ویرایش نمی‌شود؛ تغییرات بعدی با دلیل، نسخهٔ تازه‌ای می‌سازند."
        confirmLabel={mutating ? 'در حال نهایی‌کردن…' : 'نهایی‌کردن'}
        cancelLabel="بازگشت"
        tone="danger"
        busy={mutating}
        onConfirm={() => runMutation(() => finalizeProforma(detail.id, { rowVersion: reviewedVersion }), 'finalized')}
        onCancel={closeDialogs}
      >
        {mutateFailure ? (
          <Alert tone="error">{[mutateFailure.message, ...Object.values(mutateFailure.fieldErrors)].join(' ')}</Alert>
        ) : null}
      </ConfirmDialog>

      <ConfirmDialog
        open={validityOpen}
        title="تغییر تاریخ اعتبار"
        description="تغییر اعتبار پس از نهایی‌شدن، نسخهٔ تازه‌ای با همان شرایط تجاری و دلیل ثبت‌شده می‌سازد."
        confirmLabel={mutating ? 'در حال ثبت…' : 'ثبت تغییر اعتبار'}
        cancelLabel="بازگشت"
        busy={mutating}
        onConfirm={() =>
          runMutation(
            () => changeProformaValidity(detail.id, { validUntil: validityDate, reason: validityReason.trim(), rowVersion: reviewedVersion }),
            'validity-changed',
          )
        }
        onCancel={closeDialogs}
      >
        {mutateFailure ? (
          // Fields without an input of their own here (changeReason, status) are spelled out in the alert.
          <Alert tone="error">
            {[
              mutateFailure.message,
              ...Object.entries(mutateFailure.fieldErrors)
                .filter(([field]) => field !== 'validUntil' && field !== 'reason')
                .map(([, message]) => message),
            ].join(' ')}
          </Alert>
        ) : null}
        <FormSection title="تاریخ اعتبار و دلیل" description="دلیل الزامی است و همراه نسخهٔ تازه ثبت می‌شود.">
          <FormField label="تاریخ اعتبار" required error={mutateFailure?.fieldErrors.validUntil}>
            <JalaliDateField value={validityDate} onChange={setValidityDate} disabled={mutating} />
          </FormField>
          <FormField label="دلیل" required error={mutateFailure?.fieldErrors.reason}>
            <Input value={validityReason} maxLength={500} disabled={mutating} onChange={(event) => setValidityReason(event.target.value)} />
          </FormField>
        </FormSection>
      </ConfirmDialog>
    </div>
  );
}
