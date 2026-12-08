import { useEffect, useMemo, useState } from 'react';
import { Plus } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { buttonVariants } from '@/components/ui/button';
import { DataTable, type DataTableColumn } from '@/components/ui/DataTable';
import { FormField, Input, Select } from '@/components/ui/FormField';
import { StatusBadge } from '@/components/ui/StatusBadge';
import { Link } from '@/lib/router';
import { isAbortError } from '@/lib/staleGuard';
import { useTradeAccess } from '../access/TradeAccess';
import { listProformas } from '../api/tradeClient';
import type { ProformaSummary, ProformaValidityFilter } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { proformaStatusLabel, proformaStatusTone, proformaValidityLabels } from '../lib/tradeLabels';
import { useProformaListVersion } from '../lib/proformaListRefresh';
import type { ProformaFieldKey } from '../lib/tradeErrors';
import { isModuleBlocked, mapProformaFailure, type TradeFailure } from '../lib/tradeErrors';
import { formatTradeDate, formatTradeInstant } from '../lib/tradeFormat';

type Props = {
  onUnauthenticated: (error: unknown) => boolean;
  /** Debounce of the search box in milliseconds (tests shorten it). */
  searchDelayMs?: number;
};

const pageSizes = [10, 20, 50, 100] as const;
const defaultSearchDelayMs = 350;
const maxSearchLength = 100;
const validityOptions = ['All', 'Current', 'Expired'] as const;

/**
 * The Proforma list (`GET /trade/proformas`): server-side search on the normalized number, an
 * optional validity filter and paging; the server orders by number, so there is no client sorting.
 * A row opens the detail. The expired flag is derived by the server from the Tehran business date,
 * so the client never decides it from the browser clock.
 */
export function ProformasPage({ onUnauthenticated, searchDelayMs = defaultSearchDelayMs }: Props) {
  const access = useTradeAccess();
  const canCreate = access.can('proforma.create');
  const listVersion = useProformaListVersion();

  const [searchText, setSearchText] = useState('');
  const [search, setSearch] = useState('');
  const [validity, setValidity] = useState<ProformaValidityFilter>('All');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState<number>(20);
  const [data, setData] = useState<{ items: readonly ProformaSummary[]; totalCount: number } | null>(null);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const next = searchText.trim();
    if (next === search) return undefined;
    const timer = window.setTimeout(() => {
      setPage(1);
      setSearch(next);
    }, searchDelayMs);
    return () => window.clearTimeout(timer);
  }, [searchText, search, searchDelayMs]);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setFailure(null);
    listProformas(
      {
        ...(search === '' ? {} : { search }),
        validity,
        page,
        pageSize,
      },
      controller.signal,
    )
      .then((result) => {
        if (controller.signal.aborted) return;
        setData({ items: result.items, totalCount: result.totalCount });
        setLoading(false);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapProformaFailure(cause));
        setLoading(false);
      });
    return () => controller.abort();
  }, [search, validity, page, pageSize, attempt, listVersion, onUnauthenticated]);

  const columns = useMemo<readonly DataTableColumn<ProformaSummary>[]>(
    () => [
      {
        key: 'number',
        header: 'شمارهٔ پیش‌فاکتور',
        cell: (row) => (
          <bdi dir="ltr" className="whitespace-nowrap font-mono text-xs font-medium">
            {row.proformaNumberDisplay}
          </bdi>
        ),
      },
      {
        key: 'revision',
        header: 'نسخهٔ جاری',
        cell: (row) => <span className="text-sm text-ink">v{row.currentRevisionNumber}</span>,
      },
      {
        key: 'status',
        header: 'وضعیت',
        cell: (row) => <StatusBadge status={proformaStatusTone[row.status]}>{proformaStatusLabel[row.status]}</StatusBadge>,
      },
      {
        key: 'validUntil',
        header: 'تاریخ اعتبار',
        cell: (row) => (
          <span className={`text-sm ${row.isExpired ? 'font-semibold text-warning' : 'text-ink'}`}>
            {formatTradeDate(row.validUntil)}
          </span>
        ),
      },
      { key: 'createdAt', header: 'تاریخ ایجاد', cell: (row) => formatTradeInstant(row.createdAtUtc) },
    ],
    [],
  );

  usePageBreadcrumb([{ label: 'بازرگانی خارجی' }, { label: 'پیش‌فاکتورها' }]);

  if (isModuleBlocked(failure)) return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  if (failure?.kind === 'forbidden') return <TradeForbidden />;

  return (
    <div className="space-y-5">
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="text-2xl font-extrabold tracking-tight text-title">پیش‌فاکتورها</h1>
          <p className="mt-1 text-sm text-sub">
            پیش‌فاکتورهای این شرکت با نسخه‌های آن‌ها. تا نهایی‌شدن نسخهٔ جاری، در همان نسخه ویرایش می‌شود؛ پس از
            نهایی‌شدن هر تغییری با دلیل، نسخهٔ تازه‌ای می‌سازد و نسخه‌های پیشین تغییر نمی‌کنند.
          </p>
        </div>
        {canCreate ? (
          <Link to="/trade/proformas/new" className={buttonVariants({ size: 'lg' })}>
            <Plus aria-hidden="true" />
            پیش‌فاکتور جدید
          </Link>
        ) : null}
      </header>

      <form
        role="search"
        aria-label="جست‌وجوی پیش‌فاکتورها"
        onSubmit={(event) => event.preventDefault()}
        className="flex flex-wrap items-end gap-3 rounded-xl border border-line bg-white p-4"
      >
        <FormField label="جست‌وجو" hint="شمارهٔ پیش‌فاکتور" className="min-w-56 flex-1">
          <Input
            value={searchText}
            maxLength={maxSearchLength}
            autoComplete="off"
            dir="auto"
            onChange={(event) => setSearchText(event.target.value)}
          />
        </FormField>
        <FormField label="اعتبار" className="min-w-40">
          <Select
            value={validity}
            onChange={(event) => {
              setValidity(event.target.value as ProformaValidityFilter);
              setPage(1);
            }}
          >
            {validityOptions.map((option) => (
              <option key={option} value={option}>
                {proformaValidityLabels[option]}
              </option>
            ))}
          </Select>
        </FormField>
      </form>

      <DataTable
        caption="فهرست پیش‌فاکتورها"
        columns={columns}
        rows={data?.items ?? []}
        getRowKey={(row) => row.id}
        loading={loading}
        error={failure?.message ?? null}
        onRetry={() => setAttempt((value) => value + 1)}
        rowHref={(row) => `/trade/proformas/${row.id}`}
        emptyTitle="پیش‌فاکتوری پیدا نشد"
        emptyDescription={
          search !== '' || validity !== 'All' ? (
            'با جست‌وجوی فعلی پیش‌فاکتوری پیدا نشد.'
          ) : canCreate ? (
            <>
              هنوز پیش‌فاکتوری ثبت نشده است.{' '}
              <Link to="/trade/proformas/new" className="font-bold text-teal-deep underline">
                نخستین پیش‌فاکتور را ثبت کنید
              </Link>
            </>
          ) : (
            'هنوز پیش‌فاکتوری ثبت نشده است.'
          )
        }
        pagination={{
          page,
          pageSize,
          total: data?.totalCount ?? 0,
          pageSizeOptions: pageSizes,
          onPageChange: setPage,
          onPageSizeChange: (size) => {
            setPageSize(size);
            setPage(1);
          },
        }}
      />
    </div>
  );
}
