import { useState } from 'react';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { normalizeSearchText } from '@/lib/search';
import { fa } from '../storage/formModel';
import type { WarehouseOption } from './api';
import '../storage/storage.css';

/** Several warehouses at once. Inactive ones show only on request, say why and cannot be ticked. */
export function WarehouseAllocationDialog({ warehouses, have = [], note, busy = false, error, onConfirm, onClose }: {
  warehouses: readonly WarehouseOption[];
  /** Already on the item; shown ticked and left as they are. */
  have?: readonly string[];
  note?: string;
  busy?: boolean;
  error?: string;
  onConfirm: (ids: string[]) => void;
  onClose: () => void;
}) {
  const [query, setQuery] = useState('');
  const [showOff, setShowOff] = useState(false);
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const wanted = normalizeSearchText(query);
  const shown = warehouses.filter((entry) => (showOff || entry.isActive || have.includes(entry.id))
    && (!wanted || normalizeSearchText(`${entry.title} ${entry.center}`).includes(wanted)));
  const free = shown.filter((entry) => entry.isActive && !have.includes(entry.id)).map((entry) => entry.id);
  const bulk = (keep: (id: string) => boolean) => setPicked((current) => new Set([...current].filter((id) => !free.includes(id)).concat(free.filter(keep))));

  return (
    <ConfirmDialog
      open
      title="تخصیص گروهی انبار"
      description={note ?? 'انبارهای تازه را انتخاب کنید.'}
      confirmLabel={picked.size ? `تخصیص ${fa(picked.size)} انبار` : 'تخصیص'}
      busy={busy}
      onCancel={onClose}
      onConfirm={() => {
        if (picked.size > 0) onConfirm([...picked]);
      }}
    >
      <div className="sc flex flex-col gap-2">
        <input className="in" aria-label="جستجوی انبار" placeholder="جستجو در عنوان، کد یا مرکز…" value={query} onChange={(event) => setQuery(event.target.value)} />
        <div className="flex flex-wrap gap-2">
          <button type="button" className="btn" onClick={() => bulk(() => true)}>انتخاب همه</button>
          <button type="button" className="btn" onClick={() => bulk(() => false)}>عدم انتخاب همه</button>
          <button type="button" className="btn" onClick={() => bulk((id) => !picked.has(id))}>معکوس کردن</button>
          {warehouses.some((entry) => !entry.isActive) ? (
            <button type="button" className="btn" aria-pressed={showOff} onClick={() => setShowOff(!showOff)}>غیرفعال‌ها</button>
          ) : null}
        </div>
        <ul className="max-h-64 overflow-auto rounded-xl border border-line bg-white p-2">
          {shown.map((entry) => (
            <li key={entry.id}>
              <label className="l" title={entry.isActive ? undefined : `«${entry.title}» غیرفعال است و قابل انتخاب نیست.`}>
                <input type="checkbox" checked={have.includes(entry.id) || picked.has(entry.id)} disabled={!entry.isActive || have.includes(entry.id)}
                  onChange={() => setPicked((current) => {
                    const next = new Set(current);
                    if (!next.delete(entry.id)) next.add(entry.id);
                    return next;
                  })} />
                {entry.title}
                {entry.center ? <span className="muted">{entry.center}</span> : null}
                {entry.isActive ? null : <span className="badge warn">غیرفعال</span>}
              </label>
            </li>
          ))}
          {shown.length === 0 ? <li className="empty">انباری پیدا نشد.</li> : null}
        </ul>
        {error ? <Alert tone="error">{error}</Alert> : null}
      </div>
    </ConfirmDialog>
  );
}
