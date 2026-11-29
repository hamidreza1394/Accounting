import { createPortal } from 'react-dom';
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { Search, X } from 'lucide-react';
import { Button } from './button';
import { Input } from './FormField';
import { DataTable } from './DataTable';

export type LookupDialogColumn<T> = {
  key: string;
  header: ReactNode;
  cell: (row: T) => ReactNode;
  sortable?: boolean;
  align?: 'start' | 'end' | 'center';
  className?: string;
};

export type LookupDialogProps<T> = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  columns: readonly LookupDialogColumn<T>[];
  rows: readonly T[];
  getRowKey: (row: T) => string;
  loading?: boolean;
  error?: string | null;
  onRetry?: () => void;
  onSelect: (row: T) => void;
  searchPlaceholder?: string;
  searchValue?: string;
  onSearchChange?: (value: string) => void;
  emptyTitle?: string;
  emptyDescription?: ReactNode;
  pageSize?: number;
  page?: number;
  total?: number;
  onPageChange?: (page: number) => void;
};

export function LookupDialog<T>({
  open,
  onOpenChange,
  title,
  columns,
  rows,
  getRowKey,
  loading = false,
  error = null,
  onRetry,
  onSelect,
  searchPlaceholder = 'جست‌وجو…',
  searchValue,
  onSearchChange,
  emptyTitle = 'موردی پیدا نشد',
  emptyDescription,
  pageSize = 10,
  page = 1,
  total,
  onPageChange,
}: LookupDialogProps<T>) {
  const [internalQuery, setInternalQuery] = useState('');
  const query = searchValue ?? internalQuery;
  const setQuery = onSearchChange ?? setInternalQuery;
  const searchRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (open) {
      const t = window.setTimeout(() => searchRef.current?.focus(), 50);
      return () => window.clearTimeout(t);
    }
    return undefined;
  }, [open]);

  const handleSelect = useCallback(
    (row: T) => {
      onSelect(row);
      onOpenChange(false);
    },
    [onSelect, onOpenChange],
  );

  if (!open) return null;

  const totalCount = total ?? rows.length;
  const cols = [
    ...columns,
    {
      key: '__select__',
      header: 'انتخاب',
      cell: (row: T) => (
        <Button type="button" size="sm" onClick={() => handleSelect(row)}>
          انتخاب
        </Button>
      ),
      align: 'center' as const,
    },
  ];

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-night/60 p-4" onMouseDown={(e) => { if (e.target === e.currentTarget) onOpenChange(false); }}>
      <div className="w-full max-w-3xl rounded-xl border border-line bg-white p-6 shadow-xl">
        <h2 className="text-lg font-bold text-ink">{title}</h2>
        <div className="mt-3 space-y-3">
          <div className="relative">
            <Search aria-hidden="true" size={16} className="pointer-events-none absolute start-3 top-1/2 -translate-y-1/2 text-muted" />
            <Input
              ref={searchRef}
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder={searchPlaceholder}
              className="ps-9"
              aria-label={searchPlaceholder}
            />
            {query ? (
              <button
                type="button"
                onClick={() => setQuery('')}
                aria-label="پاک کردن جست‌وجو"
                className="absolute end-2 top-1/2 -translate-y-1/2 rounded p-1 text-muted hover:text-ink"
              >
                <X size={14} aria-hidden="true" />
              </button>
            ) : null}
          </div>
          <DataTable
            caption={title}
            columns={cols as any}
            rows={rows}
            getRowKey={getRowKey}
            loading={loading}
            error={error ?? null}
            {...(onRetry ? { onRetry } : {})}
            emptyTitle={emptyTitle}
            emptyDescription={emptyDescription}
            {...(onPageChange
              ? { pagination: { page, pageSize, total: totalCount, onPageChange } }
              : {})}
          />
        </div>
        <div className="mt-4 flex justify-end">
          <Button type="button" variant="outline" onClick={() => onOpenChange(false)}>
            بستن
          </Button>
        </div>
      </div>
    </div>,
    document.body,
  );
}
