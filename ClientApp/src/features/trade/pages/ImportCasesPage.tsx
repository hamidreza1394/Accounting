import { useEffect, useMemo, useState } from 'react';
import { Lock, Plus } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { buttonVariants } from '@/components/ui/button';
import { DataTable, type DataTableColumn } from '@/components/ui/DataTable';
import { FormField, Input } from '@/components/ui/FormField';
import { StatusBadge } from '@/components/ui/StatusBadge';
import { Link } from '@/lib/router';
import { isAbortError } from '@/lib/staleGuard';
import { useTradeAccess } from '../access/TradeAccess';
import { listImportCases } from '../api/tradeClient';
import type { ImportCaseSummary } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { useImportCaseListVersion } from '../lib/importCaseListRefresh';
import type { ImportCaseFieldKey } from '../lib/tradeErrors';
import { isModuleBlocked, mapImportCaseFailure, type TradeFailure } from '../lib/tradeErrors';
import { formatTradeInstant } from '../lib/tradeFormat';

type Props = {
  onUnauthenticated: (error: unknown) => boolean;
  /** Debounce of the search box in milliseconds (tests shorten it). */
  searchDelayMs?: number;
};

const pageSizes = [10, 20, 50, 100] as const;
const defaultSearchDelayMs = 350;
const maxSearchLength = 100;

/**
 * The import case list (`GET /trade/import-cases`): server-side search on the normalized case number and
 * paging; the server orders by number, so there is no client sorting. A row opens the details; the goods of
 * a case that received an order registration number are visibly locked.
 */
export function ImportCasesPage({ onUnauthenticated, searchDelayMs = defaultSearchDelayMs }: Props) {
  const access = useTradeAccess();
  const canCreate = access.can('import-case.create');
  const listVersion = useImportCaseListVersion();

  const [searchText, setSearchText] = useState('');
  const [search, setSearch] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState<number>(20);
  const [data, setData] = useState<{ items: readonly ImportCaseSummary[]; totalCount: number } | null>(null);
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ImportCaseFieldKey> | null>(null);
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
    listImportCases(
      {
        ...(search === '' ? {} : { search }),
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
        setFailure(mapImportCaseFailure(cause));
        setLoading(false);
      });
    return () => controller.abort();
  }, [search, page, pageSize, attempt, listVersion, onUnauthenticated]);

  const columns = useMemo<readonly DataTableColumn<ImportCaseSummary>[]>(
    () => [
      {
        key: 'caseNumber',
        header: 'شمارهٔ پرونده',
        cell: (row) => (
          <bdi dir="ltr" className="whitespace-nowrap font-mono text-xs font-medium">
            {row.caseNumberDisplay}
          </bdi>
        ),
      },
      {
        key: 'profileVersion',
        header: 'نسخهٔ پروفایل',
        cell: (row) => <span className="text-sm text-ink">v{row.profileVersion}</span>,
      },
      { key: 'itemCount', header: 'تعداد کالا', cell: (row) => <span className="text-sm text-ink">{row.activeItemCount.toLocaleString('fa-IR')}</span> },
      {
        key: 'lock',
        header: 'وضعیت کالاها',
        cell: (row) =>
          row.itemsLockedByOrderRegistrationId ? (
            <span className="flex items-center gap-1.5 text-xs font-semibold text-warning">
              <Lock aria-hidden="true" size={14} />
              قفل‌شده
            </span>
          ) : (
            <StatusBadge status="active" />
          ),
      },
      {
        key: 'replacement',
        header: 'جایگزین',
        // A replacement reference describes which case this one replaced; it is not the case's own
        // status, so it must not borrow the inactive badge.
        cell: (row) =>
          row.replacesImportCaseId ? (
            <span className="text-xs font-semibold text-sub">جایگزین پرونده‌ای دیگر</span>
          ) : (
            <span className="text-sub">—</span>
          ),
      },
      { key: 'createdAt', header: 'تاریخ ایجاد', cell: (row) => formatTradeInstant(row.createdAtUtc) },
    ],
    [],
  );

  usePageBreadcrumb([{ label: 'بازرگانی خارجی' }, { label: 'پرونده‌های واردات' }]);

  if (isModuleBlocked(failure)) return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  if (failure?.kind === 'forbidden') return <TradeForbidden />;

  return (
    <div className="space-y-5">
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="text-2xl font-extrabold tracking-tight text-title">پرونده‌های واردات</h1>
          <p className="mt-1 text-sm text-sub">
            پرونده‌های واردات این شرکت با کالاهای آن‌ها. پس از ثبت‌سفارش، کالاهای پرونده قفل می‌شوند و هر تغییری با
            دلیل ثبت می‌شود.
          </p>
        </div>
        {canCreate ? (
          <Link to="/trade/import-cases/new" className={buttonVariants({ size: 'lg' })}>
            <Plus aria-hidden="true" />
            پروندهٔ جدید
          </Link>
        ) : null}
      </header>

      <form
        role="search"
        aria-label="جست‌وجوی پرونده‌های واردات"
        onSubmit={(event) => event.preventDefault()}
        className="rounded-xl border border-line bg-white p-4"
      >
        <FormField label="جست‌وجو" hint="شمارهٔ پرونده">
          <Input
            value={searchText}
            maxLength={maxSearchLength}
            autoComplete="off"
            dir="auto"
            onChange={(event) => setSearchText(event.target.value)}
          />
        </FormField>
      </form>

      <DataTable
        caption="فهرست پرونده‌های واردات"
        columns={columns}
        rows={data?.items ?? []}
        getRowKey={(row) => row.id}
        loading={loading}
        error={failure?.message ?? null}
        onRetry={() => setAttempt((value) => value + 1)}
        rowHref={(row) => `/trade/import-cases/${row.id}`}
        emptyTitle="پرونده‌ای پیدا نشد"
        emptyDescription={
          search !== '' ? (
            'با جست‌وجوی فعلی پرونده‌ای پیدا نشد.'
          ) : canCreate ? (
            <>
              هنوز پرونده‌ای ثبت نشده است.{' '}
              <Link to="/trade/import-cases/new" className="font-bold text-teal-deep underline">
                نخستین پرونده را ثبت کنید
              </Link>
            </>
          ) : (
            'هنوز پرونده‌ای ثبت نشده است.'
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
