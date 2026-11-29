import { useMemo, useState } from 'react';
import {
  Grid,
  GridColumn,
  GridCsvExportButton,
  GridSearchBox,
  GridToolbar,
  GridToolbarSpacer,
  getSelectedState,
  type GridFilterChangeEvent,
  type GridPageChangeEvent,
  type GridRowClickEvent,
  type GridSelectionChangeEvent,
  type GridSortChangeEvent,
} from '@progress/kendo-react-grid';
import { RotateCcw, Table2 } from 'lucide-react';
import { FaranoKendoProvider } from '@/components/kendo/FaranoKendoProvider';
import { Alert } from '@/components/ui/Alert';
import { Badge } from '@/components/ui/Badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { KENDO_PILOT_COPY } from './copy';
import { SAMPLE_PILOT_ROWS, type PilotStatusLabel } from './sampleData';

type SortState = GridSortChangeEvent['sort'];
type FilterState = GridFilterChangeEvent['filter'];
type PageState = GridPageChangeEvent['page'];
type SelectState = GridSelectionChangeEvent['select'];

const DEFAULT_SORT: SortState = [{ field: 'id', dir: 'asc' }];
const EMPTY_FILTER: FilterState = { logic: 'and', filters: [] };
const DEFAULT_PAGE: PageState = { skip: 0, take: 5 };
const SEARCHABLE_FIELDS = [
  'requestCode',
  'title',
  'unitName',
  'category',
  'jalaliDate',
  'statusLabel',
];

const QUICK_STATUS_OPTIONS: readonly { readonly key: 'all' | PilotStatusLabel; readonly label: string }[] = [
  { key: 'all', label: KENDO_PILOT_COPY.quickFilters.all },
  { key: 'تأییدشده', label: KENDO_PILOT_COPY.quickFilters.approved },
  { key: 'در انتظار بررسی', label: KENDO_PILOT_COPY.quickFilters.pending },
  { key: 'پیش‌نویس', label: KENDO_PILOT_COPY.quickFilters.draft },
];

function formatPersianAmount(amount: number): string {
  return new Intl.NumberFormat('fa-IR').format(amount);
}

/**
 * Isolated technical pilot page for KendoReact Free Data Grid (ADR D-050).
 * Uses exclusively KendoReact Free Grid props so zero license warnings or watermarks occur.
 */
export function KendoGridPilotPage() {
  const [sort, setSort] = useState<SortState>(DEFAULT_SORT);
  const [filter, setFilter] = useState<FilterState>(EMPTY_FILTER);
  const [activeQuickStatus, setActiveQuickStatus] = useState<'all' | PilotStatusLabel>('all');
  const [page, setPage] = useState<PageState>(DEFAULT_PAGE);
  const [select, setSelect] = useState<SelectState>({});
  const [resetVersion, setResetVersion] = useState(0);

  const summary = useMemo(() => {
    const totalRows = SAMPLE_PILOT_ROWS.length;
    const approvedRows = SAMPLE_PILOT_ROWS.filter((row) => row.isApproved).length;
    const totalAmount = SAMPLE_PILOT_ROWS.reduce((acc, row) => acc + row.amountRials, 0);
    const selectedRow = SAMPLE_PILOT_ROWS.find((row) => Boolean(select[row.id]));
    return { totalRows, approvedRows, totalAmount, selectedRow };
  }, [select]);

  const handleSortChange = (event: GridSortChangeEvent) => {
    setSort(event.sort);
  };

  const handleFilterChange = (event: GridFilterChangeEvent) => {
    setFilter(event.filter);
    setActiveQuickStatus('all');
    setPage((prev) => ({ ...prev, skip: 0 }));
  };

  const handlePageChange = (event: GridPageChangeEvent) => {
    setPage(event.page);
  };

  const handleSelectionChange = (event: GridSelectionChangeEvent) => {
    const nextSelect = getSelectedState({
      event,
      selectedState: select,
      dataItemKey: 'id',
    });
    setSelect(nextSelect);
  };

  const handleRowClick = (event: GridRowClickEvent) => {
    const clickedRow = event.dataItem as (typeof SAMPLE_PILOT_ROWS)[number] | undefined;
    if (!clickedRow) {
      return;
    }
    setSelect((prev) => (prev[clickedRow.id] ? {} : { [clickedRow.id]: true }));
  };

  const handleQuickStatusFilter = (status: 'all' | PilotStatusLabel) => {
    setActiveQuickStatus(status);
    setPage((prev) => ({ ...prev, skip: 0 }));
    if (status === 'all') {
      setFilter(EMPTY_FILTER);
      return;
    }
    setFilter({
      logic: 'and',
      filters: [{ field: 'statusLabel', operator: 'eq', value: status }],
    });
  };

  const handleResetAll = () => {
    setSort(DEFAULT_SORT);
    setFilter(EMPTY_FILTER);
    setActiveQuickStatus('all');
    setPage(DEFAULT_PAGE);
    setSelect({});
    setResetVersion((prev) => prev + 1);
  };

  return (
    <div dir="rtl" className="mx-auto flex w-full max-w-7xl flex-col gap-5">
      <header className="flex flex-col gap-3 rounded-2xl border border-line bg-white p-5 shadow-xs">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-2.5">
            <span
              className="inline-flex size-10 items-center justify-center rounded-xl bg-navy text-white shadow-xs"
              aria-hidden="true"
            >
              <Table2 className="size-5" />
            </span>
            <div>
              <h1 className="text-lg font-bold text-navy sm:text-xl">
                {KENDO_PILOT_COPY.pageTitle}
              </h1>
              <p className="mt-0.5 text-sm text-sub">
                {KENDO_PILOT_COPY.pageSubtitle}
              </p>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Badge tone="success">{KENDO_PILOT_COPY.badges.freeTier}</Badge>
            <Badge tone="info">{KENDO_PILOT_COPY.badges.react19}</Badge>
            <Badge tone="neutral">{KENDO_PILOT_COPY.badges.offline}</Badge>
          </div>
        </div>

        <Alert tone="info">
          <strong className="font-semibold">{KENDO_PILOT_COPY.isolationNoticeTitle}: </strong>
          {KENDO_PILOT_COPY.isolationNoticeBody}
        </Alert>
      </header>

      <section
        aria-label="خلاصه داده‌های نمونه"
        className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4"
      >
        <Card size="sm">
          <CardHeader>
            <CardDescription>{KENDO_PILOT_COPY.metrics.totalRows}</CardDescription>
            <CardTitle className="text-xl font-bold text-navy">
              {formatPersianAmount(summary.totalRows)}
            </CardTitle>
          </CardHeader>
        </Card>

        <Card size="sm">
          <CardHeader>
            <CardDescription>{KENDO_PILOT_COPY.metrics.approvedRows}</CardDescription>
            <CardTitle className="text-xl font-bold text-success">
              {formatPersianAmount(summary.approvedRows)}
            </CardTitle>
          </CardHeader>
        </Card>

        <Card size="sm">
          <CardHeader>
            <CardDescription>{KENDO_PILOT_COPY.metrics.totalSampleAmount}</CardDescription>
            <CardTitle className="text-xl font-bold text-teal-deep tabular-nums">
              {formatPersianAmount(summary.totalAmount)}
            </CardTitle>
          </CardHeader>
        </Card>

        <Card size="sm">
          <CardHeader>
            <CardDescription>{KENDO_PILOT_COPY.metrics.selectedItem}</CardDescription>
            <CardTitle className="truncate text-sm font-semibold text-ink">
              {summary.selectedRow
                ? `${summary.selectedRow.requestCode} — ${summary.selectedRow.title}`
                : KENDO_PILOT_COPY.metrics.noSelection}
            </CardTitle>
          </CardHeader>
        </Card>
      </section>

      <Card>
        <CardHeader className="border-b border-line">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex flex-wrap items-center gap-2" role="group" aria-label={KENDO_PILOT_COPY.quickFilters.label}>
              <span className="text-xs font-semibold text-sub">
                {KENDO_PILOT_COPY.quickFilters.label}
              </span>
              {QUICK_STATUS_OPTIONS.map((option) => (
                <Button
                  key={option.key}
                  type="button"
                  size="sm"
                  variant={activeQuickStatus === option.key ? 'default' : 'outline'}
                  aria-pressed={activeQuickStatus === option.key}
                  onClick={() => handleQuickStatusFilter(option.key)}
                >
                  {option.label}
                </Button>
              ))}
            </div>

            <Button
              type="button"
              size="sm"
              variant="secondary"
              onClick={handleResetAll}
            >
              <RotateCcw className="size-3.5" aria-hidden="true" />
              {KENDO_PILOT_COPY.quickFilters.resetAll}
            </Button>
          </div>
        </CardHeader>

        <CardContent className="pt-4">
          <FaranoKendoProvider className="overflow-x-auto">
            <Grid
              key={resetVersion}
              data={[...SAMPLE_PILOT_ROWS]}
              dataItemKey="id"
              autoProcessData={true}
              sortable={{ allowUnsort: true, mode: 'single' }}
              sort={sort}
              onSortChange={handleSortChange}
              filterable={true}
              filter={filter}
              onFilterChange={handleFilterChange}
              searchFields={SEARCHABLE_FIELDS}
              onSearchChange={() => setPage((prev) => ({ ...prev, skip: 0 }))}
              pageable={{
                buttonCount: 5,
                info: true,
                type: 'numeric',
                pageSizes: [5, 10, 15],
                previousNext: true,
              }}
              skip={page.skip}
              take={page.take}
              onPageChange={handlePageChange}
              selectable={{
                enabled: true,
                mode: 'single',
                drag: false,
                cell: false,
              }}
              select={select}
              onSelectionChange={handleSelectionChange}
              onRowClick={handleRowClick}
              resizable={true}
              reorderable={true}
              scrollable="scrollable"
              csv={{
                fileName: 'farano-kendo-pilot-sample.csv',
                allPages: true,
              }}
            >
              <GridToolbar>
                <GridSearchBox />
                <GridToolbarSpacer />
                <GridCsvExportButton />
              </GridToolbar>

              <GridColumn
                field="requestCode"
                title={KENDO_PILOT_COPY.columns.requestCode}
                width="150px"
                minResizableWidth={120}
                filter="text"
                className="farano-kendo-ltr-cell"
              />
              <GridColumn
                field="title"
                title={KENDO_PILOT_COPY.columns.title}
                width="260px"
                minResizableWidth={180}
                filter="text"
              />
              <GridColumn
                field="unitName"
                title={KENDO_PILOT_COPY.columns.unitName}
                width="165px"
                minResizableWidth={130}
                filter="text"
              />
              <GridColumn
                field="category"
                title={KENDO_PILOT_COPY.columns.category}
                width="150px"
                minResizableWidth={120}
                filter="text"
              />
              <GridColumn
                field="jalaliDate"
                title={KENDO_PILOT_COPY.columns.jalaliDate}
                width="145px"
                minResizableWidth={120}
                filter="text"
                className="farano-kendo-ltr-cell"
              />
              <GridColumn
                field="itemCount"
                title={KENDO_PILOT_COPY.columns.itemCount}
                width="130px"
                minResizableWidth={100}
                filter="numeric"
                format="{0:n0}"
                className="farano-kendo-num-cell"
              />
              <GridColumn
                field="amountRials"
                title={KENDO_PILOT_COPY.columns.amountRials}
                width="185px"
                minResizableWidth={140}
                filter="numeric"
                format="{0:n0}"
                className="farano-kendo-num-cell"
              />
              <GridColumn
                field="statusLabel"
                title={KENDO_PILOT_COPY.columns.statusLabel}
                width="150px"
                minResizableWidth={120}
                filter="text"
              />
              <GridColumn
                field="isApproved"
                title={KENDO_PILOT_COPY.columns.isApproved}
                width="135px"
                minResizableWidth={110}
                filter="boolean"
              />
            </Grid>
          </FaranoKendoProvider>
        </CardContent>
      </Card>

      <Card size="sm">
        <CardHeader>
          <CardTitle className="text-sm font-semibold text-navy">
            {KENDO_PILOT_COPY.capabilitiesCard.title}
          </CardTitle>
        </CardHeader>
        <CardContent>
          <ul className="grid grid-cols-1 gap-2 text-xs text-sub sm:grid-cols-2">
            {KENDO_PILOT_COPY.capabilitiesCard.items.map((item) => (
              <li key={item} className="flex items-start gap-2">
                <span className="mt-1.5 size-1.5 shrink-0 rounded-full bg-teal" aria-hidden="true" />
                <span>{item}</span>
              </li>
            ))}
          </ul>
        </CardContent>
      </Card>
    </div>
  );
}
