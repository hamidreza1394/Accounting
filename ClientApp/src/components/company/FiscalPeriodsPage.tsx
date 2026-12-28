import { useEffect, useState, type FormEvent } from 'react';
import { ApiError, getJson, sendJson } from '../../api/client';
import { formatPersianDate } from '../../lib/date';
import { useFormGuard } from '../../lib/formGuard';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { Alert } from '../ui/Alert';
import { Button } from '../ui/button';
import { ConfirmDialog } from '../ui/ConfirmDialog';
import { DataTable, type DataTableColumn } from '../ui/DataTable';
import { FormField, Input } from '../ui/FormField';
import { JalaliDateField } from '../ui/JalaliDateField';

type Period = { id: string; title: string; startDate: string; endDate: string; status: 'open' | 'closed' | 'archived' };
type PeriodList = { periods: Period[]; canCreate: boolean; canClose: boolean };

type Props = {
  onUnauthenticated: (error: unknown) => boolean;
  /** The active work-context company: the page always manages its years. */
  companyId: string;
  companyName?: string;
  /** The year the work context is sitting in: closing it changes what the shell may offer. */
  selectedPeriodId?: string;
  /** Reloads the work context after the selected year was closed, so the read-only mode is shown; false = it could not be read. */
  onContextRefresh?: () => Promise<boolean>;
};

/** The last date the API accepts: the day after it does not exist, so no year can start there. */
const TerminalDate = '9999-12-31';

const statusLabel: Record<Period['status'], string> = { open: 'باز', closed: 'بسته', archived: 'بایگانی' };

const messageOf = (cause: unknown, fallback: string) => (cause instanceof ApiError ? cause.message : fallback);

/**
 * The fiscal years of the active company: list, create, close. The server decides every permission; the
 * flags only hide buttons. Closing cannot be undone here, so it asks first and names the year.
 */
export function FiscalPeriodsPage({
  onUnauthenticated,
  companyId,
  companyName,
  selectedPeriodId,
  onContextRefresh,
}: Props) {
  const path = `/admin/companies/${encodeURIComponent(companyId)}/fiscal-periods`;
  const [data, setData] = useState<PeriodList | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [title, setTitle] = useState('');
  const [startDate, setStartDate] = useState('');
  const [endDate, setEndDate] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [closing, setClosing] = useState<Period | null>(null);
  const [confirmingCreate, setConfirmingCreate] = useState(false);
  const [createFailed, setCreateFailed] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    setFailure(null);
    getJson(path, controller.signal)
      .then((result) => {
        if (!controller.signal.aborted) setData(result as PeriodList);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || onUnauthenticated(cause)) return;
        setData(null);
        setFailure(messageOf(cause, 'دریافت سال‌های مالی انجام نشد. لطفاً دوباره تلاش کنید.'));
      });
    return () => controller.abort();
  }, [path, attempt, onUnauthenticated]);

  // The workspace asks before closing the tab or changing context while the form holds input or a request runs.
  const unsaved = title !== '' || startDate !== '' || endDate !== '';
  useFormGuard({
    dirty: unsaved,
    saving: busy,
    errorMessage: createFailed && unsaved ? 'ایجاد سال مالی انجام نشد.' : null,
    title: 'ایجاد سال مالی',
  });

  usePageBreadcrumb([{ label: 'شرکت' }, { label: 'سال‌های مالی' }]);

  async function run(action: () => Promise<unknown>, done: string) {
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      await action();
      setNotice(done);
      setAttempt((value) => value + 1);
      return true;
    } catch (cause) {
      if (!onUnauthenticated(cause)) setError(messageOf(cause, 'عملیات انجام نشد. لطفاً دوباره تلاش کنید.'));
      // Someone else may have changed the years: show what is there now.
      setAttempt((value) => value + 1);
      return false;
    } finally {
      setBusy(false);
    }
  }

  // A year cannot be edited or deleted yet, so the dates are confirmed before it is created.
  function askToCreate(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    if (!title.trim() || !startDate || !endDate) {
      setError('عنوان، تاریخ شروع و تاریخ پایان را وارد کنید.');
      return;
    }
    setError(null);
    setConfirmingCreate(true);
  }

  async function create() {
    if (await run(() => sendJson('POST', path, { title: title.trim(), startDate, endDate }), `سال مالی «${title.trim()}» ایجاد شد.`)) {
      setTitle('');
      setStartDate('');
      setEndDate('');
      setCreateFailed(false);
    } else {
      setCreateFailed(true);
    }
    setConfirmingCreate(false);
  }

  async function close(period: Period) {
    const closed = await run(
      () => sendJson('POST', `${path}/${encodeURIComponent(period.id)}/close`),
      `سال مالی «${period.title}» بسته شد.`,
    );
    setClosing(null);
    // Closing the year the workspace sits in makes it read-only: the shell has to hear about it. A failed
    // refresh must not look like a failed close, and it must not take the workspace down.
    if (closed && period.id === selectedPeriodId && (await onContextRefresh?.()) === false) {
      setError('سال مالی بسته شد، اما وضعیت دسترسی تازه نشد. صفحه را دوباره بارگذاری کنید.');
    }
  }

  // The server keeps the calendar unbroken, so the next year starts the day after the last one ends; the field only
  // offers dates from there, so the refusal is not the first time the user hears about it.
  const lastEnd = data?.periods.map((period) => period.endDate).sort().at(-1);
  // A year may end on the last date the API accepts. The day after it has a five digit year, which neither the
  // date field nor the Persian formatter accepts, so the calendar simply has no next year instead.
  const calendarEnded = lastEnd === TerminalDate;
  const nextStart = lastEnd && !calendarEnded
    ? new Date(Date.parse(`${lastEnd}T00:00:00Z`) + 86_400_000).toISOString().slice(0, 10)
    : null;

  const columns: readonly DataTableColumn<Period>[] = [
    { key: 'title', header: 'عنوان', cell: (period) => period.title },
    { key: 'start', header: 'شروع', cell: (period) => formatPersianDate(period.startDate) },
    { key: 'end', header: 'پایان', cell: (period) => formatPersianDate(period.endDate) },
    { key: 'status', header: 'وضعیت', cell: (period) => statusLabel[period.status] },
    {
      key: 'actions',
      header: 'عملیات',
      cell: (period) =>
        data?.canClose && period.status === 'open' ? (
          <Button variant="outline" size="lg" aria-label={`بستن سال مالی ${period.title}`} onClick={() => setClosing(period)}>
            بستن سال
          </Button>
        ) : (
          '—'
        ),
    },
  ];

  return (
    <div className="space-y-5">
      <header className="space-y-2">
        <h1 className="text-2xl font-extrabold tracking-tight text-title">سال‌های مالی</h1>
        <p className="text-sm text-sub">
          سال‌های مالی {companyName ? `شرکت «${companyName}»` : 'شرکت انتخاب‌شده'}. سال بسته فقط خواندنی است.
        </p>
      </header>

      {failure ? <Alert tone="error">{failure}</Alert> : null}
      {error ? <Alert tone="error">{error}</Alert> : null}
      {notice ? <Alert tone="info">{notice}</Alert> : null}

      {data?.canCreate ? (
        <form aria-label="ایجاد سال مالی" onSubmit={askToCreate} noValidate className="grid gap-3 rounded-xl border border-line bg-white p-4 sm:grid-cols-4 sm:items-end">
          <FormField label="عنوان" required>
            <Input value={title} maxLength={100} autoComplete="off" onChange={(event) => setTitle(event.target.value)} />
          </FormField>
          <FormField label="تاریخ شروع" required>
            <JalaliDateField value={startDate} onChange={setStartDate} {...(nextStart ? { min: nextStart } : {})} />
          </FormField>
          <FormField label="تاریخ پایان" required>
            <JalaliDateField value={endDate} onChange={setEndDate} {...(startDate ? { min: startDate } : {})} />
          </FormField>
          <Button type="submit" size="lg" disabled={busy || calendarEnded}>
            ایجاد سال مالی
          </Button>
          {calendarEnded ? (
            <p className="text-xs text-sub sm:col-span-4">سال مالی تا {formatPersianDate(TerminalDate)} پر شده است؛ سال تازه‌ای پس از آن ممکن نیست.</p>
          ) : nextStart ? (
            <p className="text-xs text-sub sm:col-span-4">
              سال مالی تازه باید از {formatPersianDate(nextStart)} شروع شود؛ فاصلهٔ خالی بعداً پر نمی‌شود.
            </p>
          ) : null}
        </form>
      ) : null}

      {data ? (
        <DataTable caption="سال‌های مالی" columns={columns} rows={data.periods} getRowKey={(period) => period.id} emptyTitle="هنوز سال مالی ثبت نشده است." />
      ) : failure ? (
        <Button variant="outline" size="lg" onClick={() => setAttempt((value) => value + 1)}>
          تلاش دوباره
        </Button>
      ) : (
        <p role="status" className="text-sm text-sub">در حال دریافت…</p>
      )}

      <ConfirmDialog
        open={confirmingCreate}
        busy={busy}
        title={`ایجاد سال مالی «${title.trim()}»`}
        description={
          confirmingCreate
            ? `از ${formatPersianDate(startDate)} تا ${formatPersianDate(endDate)}. ویرایش یا حذف سال مالی فعلاً ممکن نیست؛ تاریخ‌ها را بررسی کنید.`
            : ''
        }
        confirmLabel="ایجاد"
        onConfirm={create}
        onCancel={() => setConfirmingCreate(false)}
      />

      <ConfirmDialog
        open={closing !== null}
        tone="danger"
        busy={busy}
        title={`بستن سال مالی «${closing?.title ?? ''}»`}
        description="پس از بستن، اطلاعات این سال فقط خواندنی می‌شود و بازکردن دوباره آن فعلاً ممکن نیست."
        confirmLabel="بستن سال"
        onConfirm={() => (closing ? close(closing) : undefined)}
        onCancel={() => setClosing(null)}
      />
    </div>
  );
}
