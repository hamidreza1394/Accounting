import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { ApiError } from '@/api/client';
import { storageChanged } from '../storage/changes';
import { fa, latinDigits } from '../storage/formModel';
import { TabList } from '../storage/formParts';
import { Icon } from '../storage/icons';
import { assignItems, loadCatalog, loadWarehouses, warehouseErrors, type AssignResult, type CatalogItem, type WarehouseRow } from './api';
import '../storage/storage.css';

export type BulkAddDialogProps = {
  periodId: string;
  /** Warehouses already ticked when the dialog opens. */
  initial: readonly string[];
  /** Products already chosen, for «افزودن به انبارهای دیگر». */
  products?: readonly CatalogItem[];
  initialMode?: 'pick' | 'codes';
  onClose: () => void;
  onDone: (message: string) => void;
};

type Mode = 'pick' | 'codes';
type CodeRow = { code: string; location: string };

const unquote = (value: string) => {
  const cell = value.trim();
  return cell.length > 1 && cell.startsWith('"') && cell.endsWith('"') ? cell.slice(1, -1).replaceAll('""', '"').trim() : cell;
};

/**
 * One row per line: product code and an optional location. A line with a tab (pasted from Excel) is split by tabs only;
 * otherwise the first comma or semicolon ends the code and the rest is the location, punctuation included.
 */
export function parseCodeRows(value: string): CodeRow[] {
  return value
    .split(/\r?\n/)
    .map((line) => {
      if (line.includes('\t')) return line.split('\t').map((cell) => cell.trim());
      const [, code = '', rest = ''] = /^([^,;،]*)(?:[,;،](.*))?$/.exec(line) ?? [];
      return [unquote(code), unquote(rest.replace(/[\s,;،]+$/, ''))];
    })
    .filter((cells) => cells[0])
    .map((cells) => ({ code: latinDigits(cells[0]!), location: cells[1] ?? '' }));
}

export function BulkAddDialog({ periodId, initial, products = [], initialMode = 'pick', onClose, onDone }: BulkAddDialogProps) {
  const [mode, setMode] = useState<Mode>(initialMode);
  const [search, setSearch] = useState('');
  const [group, setGroup] = useState('');
  const [catalog, setCatalog] = useState<{ items: CatalogItem[]; total: number } | null>(null);
  const [warehouses, setWarehouses] = useState<WarehouseRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [chosen, setChosen] = useState<ReadonlyMap<string, CatalogItem>>(() => new Map(products.map((item) => [item.id, item])));
  const [targets, setTargets] = useState<ReadonlySet<string>>(() => new Set(initial));
  const [locations, setLocations] = useState<Record<string, string>>({});
  const [codes, setCodes] = useState('');
  const [preview, setPreview] = useState<AssignResult | null>(null);
  const [busy, setBusy] = useState(false);
  /** Set when some warehouses were written and a later request failed, so closing still reloads the opener. */
  const [partial, setPartial] = useState<string | null>(null);
  const dialog = useRef<HTMLDivElement>(null);
  /** Counts input changes, so a preview answered for older codes or warehouses is not shown. */
  const revision = useRef(0);
  const dropPreview = () => {
    revision.current += 1;
    setPreview(null);
  };
  const report = (reason: unknown) => setError(warehouseErrors(reason, false)[0] ?? null);

  // Focus goes into the dialog and back to what opened it.
  useEffect(() => {
    const from = document.activeElement as HTMLElement | null;
    dialog.current?.focus();
    return () => from?.focus();
  }, []);
  // The pressed button gets disabled while sending, which would drop the focus out of the dialog.
  useEffect(() => {
    if (busy) dialog.current?.focus();
  }, [busy]);
  useEffect(() => {
    loadWarehouses().then((data) => setWarehouses(data.items.filter((item) => item.status !== 'inactive')), report);
  }, []);
  useEffect(() => {
    let live = true;
    const timer = window.setTimeout(() => {
      loadCatalog(search).then(
        (next) => live && setCatalog(next),
        (reason: unknown) => live && report(reason),
      );
    }, 250);
    return () => {
      live = false;
      window.clearTimeout(timer);
    };
  }, [search]);

  const rows = parseCodeRows(codes);
  const whs = (warehouses ?? []).filter((item) => targets.has(item.id));
  const count = mode === 'pick' ? chosen.size : rows.length;
  const groups = [...new Set((catalog?.items ?? []).map((item) => item.group).filter(Boolean))].sort();
  const shown = (catalog?.items ?? []).filter((item) => !group || item.group === group);
  const toggle = <T,>(set: ReadonlySet<T>, value: T, on: boolean) => {
    const next = new Set(set);
    if (on) next.add(value);
    else next.delete(value);
    return next;
  };
  const pick = (items: CatalogItem[], on: boolean) => {
    dropPreview();
    setChosen((current) => {
      const next = new Map(current);
      for (const item of items) {
        if (on) next.set(item.id, item);
        else next.delete(item.id);
      }
      return next;
    });
  };

  const send = async (dry: boolean) => {
    if (busy || count === 0 || whs.length === 0) return;
    setBusy(true);
    setError(null);
    let written = 0;
    let added = 0;
    const asked = revision.current;
    try {
      let total: AssignResult = { added: 0, skipped: 0, unknownCodes: [] };
      // One location belongs to one warehouse, so each warehouse with its own location is its own request.
      const byLocation = new Map<string, string[]>();
      for (const warehouse of whs) {
        const location = mode === 'pick' ? (locations[warehouse.id] ?? '').trim() : '';
        byLocation.set(location, [...(byLocation.get(location) ?? []), warehouse.id]);
      }
      for (const [location, ids] of byLocation) {
        const items = mode === 'pick' ? [...chosen.keys()].map((productId) => ({ productId, location })) : rows;
        const result = await assignItems(periodId, ids, items, dry);
        if (!dry) {
          written += ids.length;
          added += result.added;
        }
        total = { added: total.added + result.added, skipped: total.skipped + result.skipped, unknownCodes: result.unknownCodes };
      }
      if (dry) {
        if (asked === revision.current) setPreview(total);
      } else {
        storageChanged();
        onDone(
          `${fa(total.added)} ارتباط تازه ثبت شد${total.skipped ? `، ${fa(total.skipped)} تکراری رد شد` : ''}${total.unknownCodes.length ? `، ${fa(total.unknownCodes.length)} کد تعریف نشده` : ''}.`,
        );
      }
    } catch (reason) {
      const problem = warehouseErrors(reason, true)[0] ?? null;
      // Without an answer from the server the request may still have been written.
      const unanswered = !dry && !(reason instanceof ApiError);
      if (written === 0) {
        setError(problem);
        if (unanswered) {
          // The request may have been written, so closing reloads the opener and repeats the warning there.
          setPartial(problem);
          storageChanged();
        }
      } else {
        const done = `فقط بخشی ثبت شد: ${fa(added)} ارتباط تازه در ${fa(written)} انبار؛ ${unanswered ? 'نتیجهٔ بقیه نامشخص است' : 'بقیه ثبت نشد'}.`;
        setPartial(done);
        setError(problem ? `${done} ${problem}` : done);
        storageChanged();
      }
    } finally {
      setBusy(false);
    }
  };

  // A request on its way cannot be taken back, so the dialog stays until its result is known.
  const close = () => {
    if (busy) return;
    if (partial) onDone(partial);
    else onClose();
  };

  const keys = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape') close();
    if (event.key !== 'Tab') return;
    // Focus stays inside the dialog.
    const items = [...event.currentTarget.querySelectorAll<HTMLElement>('input:not([disabled]), select, textarea, button:not([disabled])')];
    const edge = items[event.shiftKey ? 0 : items.length - 1];
    // The dialog itself holds the focus when it opens, and is outside the list above.
    if (document.activeElement !== edge && document.activeElement !== event.currentTarget) return;
    event.preventDefault();
    items[event.shiftKey ? items.length - 1 : 0]?.focus();
  };

  return (
    <div className="sc">
      <div className="fixed inset-0 z-50 flex items-start justify-center overflow-auto bg-black/45 px-3 py-10">
        <div ref={dialog} tabIndex={-1} role="dialog" aria-modal="true" aria-label="افزودن گروهی کالا به انبار" className="panel w-full max-w-5xl" onKeyDown={keys}>
          <header className="flex items-center gap-2 border-b border-[var(--sc-line)] px-4 py-3">
            <span className="text-[var(--sc-teal)]">
              <Icon name="package" size={20} />
            </span>
            <b className="flex-1 text-[15px]">افزودن گروهی کالا به انبار</b>
            <button type="button" className="tb" aria-label="بستن" disabled={busy} onClick={close}>
              <Icon name="x" size={16} />
            </button>
          </header>
          <TabList<Mode>
            label="روش افزودن"
            noShortcuts
            items={[
              { id: 'pick', label: 'انتخاب از فهرست کالا' },
              { id: 'codes', label: 'ورود کدها از Excel' },
            ]}
            value={mode}
            onSelect={(next) => {
              setMode(next);
              dropPreview();
            }}
          />
          <div className="flex flex-col gap-3 p-4">
            {error ? <Alert tone="error">{error}</Alert> : null}
            <div className="grid gap-4 md:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
              <div className="flex min-w-0 flex-col gap-2">
                <b>۱. کالاها</b>
                {mode === 'pick' ? (
                  <>
                    <div className="flex gap-2">
                      <input className="in" aria-label="جستجوی کالا" placeholder="کد یا عنوان کالا" maxLength={100} value={search} onChange={(event) => setSearch(event.target.value)} />
                      <select className="in w-44" aria-label="گروه کالا" value={group} onChange={(event) => setGroup(event.target.value)}>
                        <option value="">همهٔ گروه‌ها</option>
                        {groups.map((name) => (
                          <option key={name} value={name}>
                            {name}
                          </option>
                        ))}
                      </select>
                    </div>
                    {catalog === null ? (
                      error ? null : <LoadingState label="در حال دریافت کالاها…" />
                    ) : (
                      <div className="table scroll-x max-h-80 overflow-auto text-xs">
                        <table aria-label="کالاها" className="w-full border-collapse">
                          <thead>
                            <tr>
                              <th scope="col" className="th w-10">
                                <input type="checkbox" aria-label="انتخاب همهٔ کالاها" checked={shown.length > 0 && shown.every((item) => chosen.has(item.id))} onChange={(event) => pick(shown, event.target.checked)} />
                              </th>
                              <th scope="col" className="th">کد</th>
                              <th scope="col" className="th">عنوان</th>
                              <th scope="col" className="th">گروه</th>
                            </tr>
                          </thead>
                          <tbody>
                            {shown.map((item) => (
                              <tr key={item.id} className="row">
                                <td className="td">
                                  <input type="checkbox" aria-label={item.name} checked={chosen.has(item.id)} onChange={(event) => pick([item], event.target.checked)} />
                                </td>
                                <td className="td" dir="ltr">
                                  {item.code}
                                </td>
                                <td className="td">{item.name}</td>
                                <td className="td">{item.group || '—'}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                        {shown.length === 0 ? <div className="empty">کالایی پیدا نشد. کالاها در «بازرگانی» تعریف می‌شوند.</div> : null}
                      </div>
                    )}
                    {catalog && catalog.total > catalog.items.length ? (
                      <span className="muted text-xs">
                        {fa(catalog.items.length)} مورد اول از {fa(catalog.total)} نمایش داده شده؛ برای بقیه جستجو کنید.
                      </span>
                    ) : null}
                  </>
                ) : (
                  <>
                    <span className="muted text-xs">ستون «کد کالا» و در صورت نیاز ستون «محل» را از Excel کپی و اینجا بچسبانید؛ هر کالا در یک سطر.</span>
                    <textarea
                      className="in h-52 py-1.5"
                      dir="ltr"
                      aria-label="کدهای کالا"
                      value={codes}
                      onChange={(event) => {
                        setCodes(event.target.value);
                        dropPreview();
                      }}
                    />
                    <button type="button" className="btn self-start" disabled={busy || rows.length === 0 || whs.length === 0} onClick={() => void send(true)}>
                      پیش‌نمایش
                    </button>
                    {preview ? (
                      <div role="status" className="note text-xs">
                        <div>✓ {fa(preview.added)} ارتباط تازه آمادهٔ ثبت است.</div>
                        {preview.skipped ? <div>از قبل عضو است و رد می‌شود: {fa(preview.skipped)}</div> : null}
                        {preview.unknownCodes.length ? (
                          <div className="text-[var(--sc-danger)]">
                            کالا تعریف نشده: <bdi dir="ltr">{preview.unknownCodes.slice(0, 20).join(', ')}</bdi>
                          </div>
                        ) : null}
                      </div>
                    ) : null}
                  </>
                )}
              </div>
              <div className="flex min-w-0 flex-col gap-2">
                <b>{mode === 'pick' ? '۲. انبارها و محل' : '۲. انبارها'}</b>
                {warehouses === null ? (
                  error ? <ErrorState message={error} /> : <LoadingState label="در حال دریافت انبارها…" />
                ) : (
                  <div className="flex max-h-96 flex-col gap-1.5 overflow-auto">
                    {warehouses.map((warehouse) => (
                      <div key={warehouse.id} className="col-line gap-2">
                        <label>
                          <input
                            type="checkbox"
                            checked={targets.has(warehouse.id)}
                            onChange={(event) => {
                              dropPreview();
                              setTargets((current) => toggle(current, warehouse.id, event.target.checked));
                            }}
                          />
                          {warehouse.name}
                        </label>
                        {mode === 'pick' ? (
                          <input
                            className="in w-32"
                            aria-label={`محل در ${warehouse.name}`}
                            placeholder="بدون محل"
                            maxLength={100}
                            disabled={!targets.has(warehouse.id)}
                            value={locations[warehouse.id] ?? ''}
                            onChange={(event) => setLocations((current) => ({ ...current, [warehouse.id]: event.target.value }))}
                          />
                        ) : null}
                      </div>
                    ))}
                    {warehouses.length === 0 ? <div className="empty">هنوز انبار فعالی تعریف نشده است.</div> : null}
                  </div>
                )}
              </div>
            </div>
          </div>
          <footer className="flex flex-wrap items-center gap-2 border-t border-[var(--sc-line)] px-4 py-3">
            <span role="status" className="muted flex-1">
              {fa(count)} کالا × {fa(whs.length)} انبار = {fa(count * whs.length)} ارتباط؛ موارد تکراری رد می‌شوند.
            </span>
            <button type="button" className="btn pri" disabled={busy || count === 0 || whs.length === 0} onClick={() => void send(false)}>
              ثبت
            </button>
            <button type="button" className="btn" disabled={busy} onClick={close}>
              انصراف
            </button>
          </footer>
        </div>
      </div>
    </div>
  );
}
