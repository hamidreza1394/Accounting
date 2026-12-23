import { useCallback, useEffect, useState } from 'react';
import { Plus, RefreshCw, SquarePen } from 'lucide-react';
import { UnauthenticatedError } from '@/api/client';
import { EmptyState, ErrorState, LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { Input, Select } from '@/components/ui/FormField';
import { toAsciiDigits } from '@/lib/digits';
import { formatDateTime } from '@/lib/format';
import { useNavigate } from '@/lib/router';
import { cn } from '@/lib/utils';
import { loadCenters, statusLabel, storageErrors, type CenterList, type CenterStatus } from './api';
import { useStorageChanges } from './changes';
import { regionTree } from './regionTree';
import { StatusMark } from './StatusMark';

export const centersRoute = '/inventory/storage-centers';

export type StorageCentersPageProps = {
  /** UI hint; the server authorizes every request again. */
  canCreate: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

const fold = (value: string) => toAsciiDigits(value).replace(/ي/g, 'ی').replace(/ك/g, 'ک').trim().toLocaleLowerCase('fa');
const faNumber = new Intl.NumberFormat('fa-IR');

export function StorageCentersPage({ canCreate, onUnauthenticated }: StorageCentersPageProps) {
  const navigate = useNavigate();
  const [data, setData] = useState<CenterList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<CenterStatus | ''>('');
  const [selected, setSelected] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const reload = useCallback(() => setAttempt((value) => value + 1), []);
  useStorageChanges(reload);

  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    loadCenters(controller.signal).then(
      (next) => {
        if (!controller.signal.aborted) setData(next);
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && onUnauthenticated(reason))) return;
        setError(storageErrors(reason, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  const paths = new Map(regionTree(data?.regions ?? []).map((node) => [node.id, node.path]));
  const needle = fold(search);
  const rows = (data?.items ?? []).filter(
    (row) =>
      (status === '' || row.status === status) &&
      (needle === '' || fold(`${row.code} ${row.name} ${row.keeperName} ${paths.get(row.regionId ?? '') ?? ''}`).includes(needle)),
  );
  const open = (id: string) => navigate(`${centersRoute}/${id}`);

  return (
    <div className="flex flex-col gap-4">
      <header className="flex flex-wrap items-center justify-between gap-3">
        <h1 className="text-xl font-bold text-ink">مراکز نگهداری کالا</h1>
        <div className="flex flex-wrap gap-2">
          {canCreate && data?.allowsWrites ? (
            <Button type="button" size="lg" onClick={() => navigate(`${centersRoute}/new`)}>
              <Plus aria-hidden="true" />
              جدید
            </Button>
          ) : null}
          <Button type="button" variant="outline" size="lg" disabled={!selected} onClick={() => selected && open(selected)}>
            <SquarePen aria-hidden="true" />
            باز کردن
          </Button>
          <Button type="button" variant="outline" size="lg" onClick={reload}>
            <RefreshCw aria-hidden="true" />
            تازه‌سازی
          </Button>
        </div>
      </header>

      {data && !data.allowsWrites ? <Alert tone="info">دورهٔ مالی بسته است؛ اطلاعات فقط قابل مشاهده است.</Alert> : null}

      <div className="flex flex-wrap gap-2">
        <Input
          aria-label="جستجو در مراکز"
          className="max-w-sm"
          placeholder="جستجو: کد، عنوان، انباردار، بخش"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
        <Select aria-label="وضعیت" className="w-auto" value={status} onChange={(event) => setStatus(event.target.value as CenterStatus | '')}>
          <option value="">همهٔ وضعیت‌ها</option>
          {Object.entries(statusLabel).map(([value, label]) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </Select>
      </div>

      {error ? <ErrorState message={error} onRetry={reload} /> : null}
      {!data && !error ? <LoadingState label="در حال دریافت مراکز…" /> : null}
      {data && rows.length === 0 ? (
        <EmptyState title={data.items.length === 0 ? 'هنوز مرکزی تعریف نشده است' : 'موردی پیدا نشد'}>
          {data.items.length === 0 ? 'با دکمهٔ «جدید» اولین مرکز نگهداری را تعریف کنید.' : 'جستجو یا وضعیت را تغییر دهید.'}
        </EmptyState>
      ) : null}
      {data && rows.length > 0 ? (
        <div className="overflow-x-auto rounded-xl border border-line bg-white">
          <table className="w-full min-w-max border-collapse text-sm md:min-w-full">
            <caption className="sr-only">فهرست مراکز نگهداری کالا؛ برای ویرایش دوبار کلیک کنید</caption>
            <thead>
              <tr>
                {['کد', 'عنوان', 'وضعیت', 'بخش', 'انباردار', 'تلفن', 'تعداد انبار', 'آخرین تغییر'].map((title) => (
                  <th key={title} scope="col" className="border-b border-line bg-cool px-4 py-3 text-start font-semibold text-ink">
                    {title}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr
                  key={row.id}
                  aria-selected={selected === row.id}
                  onClick={() => setSelected(row.id)}
                  onDoubleClick={() => open(row.id)}
                  className={cn(
                    'cursor-pointer border-b border-line last:border-b-0',
                    selected === row.id ? 'bg-cool shadow-[inset_-4px_0_0_var(--color-teal-deep)]' : 'hover:bg-cool/60',
                    row.status === 'inactive' && 'text-sub',
                  )}
                >
                  <td className="px-4 py-3 tabular-nums">
                    <bdi dir="ltr">{row.code}</bdi>
                  </td>
                  <td className="px-4 py-3">
                    <button
                      type="button"
                      className="rounded text-start font-semibold outline-none focus-visible:ring-2 focus-visible:ring-gold"
                      onClick={() => setSelected(row.id)}
                      onKeyDown={(event) => {
                        if (event.key === 'Enter') {
                          event.preventDefault();
                          open(row.id);
                        }
                      }}
                    >
                      {row.name}
                    </button>
                  </td>
                  <td className="px-4 py-3">
                    <StatusMark status={row.status} />
                  </td>
                  <td className="px-4 py-3">{paths.get(row.regionId ?? '') ?? '—'}</td>
                  <td className="px-4 py-3">{row.keeperName || '—'}</td>
                  <td className="px-4 py-3">{row.phone ? <bdi dir="ltr">{row.phone}</bdi> : '—'}</td>
                  <td className="px-4 py-3 tabular-nums">{faNumber.format(row.warehouseCount)}</td>
                  <td className="px-4 py-3">{formatDateTime(row.updatedAtUtc)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </div>
  );
}
