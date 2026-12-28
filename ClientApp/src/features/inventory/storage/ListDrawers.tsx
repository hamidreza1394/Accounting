import { useEffect, useState, type ReactNode } from 'react';
import { loadCenter, storageErrors, type CenterDetail } from './api';
import { fa } from './formModel';
import { Icon } from './icons';
import {
  operators,
  type ColumnSpec,
  type Condition,
  type ListRow,
  type Operator,
  type Preferences,
  type SavedFilter,
} from './listModel';
import { loadSharedPrintStore, type PrintProfile, type PrintStore } from './printModel';

export function Drawer({ label, title, lead, onClose, children }: { label: string; title: string; lead?: ReactNode; onClose: () => void; children: ReactNode }) {
  useEffect(() => {
    const close = (event: KeyboardEvent) => event.key === 'Escape' && onClose();
    document.addEventListener('keydown', close);
    return () => document.removeEventListener('keydown', close);
  }, [onClose]);
  return (
    <aside aria-label={label} className="drawer">
      <div className="drawer-head">
        {lead}
        <h2>{title}</h2>
        <button type="button" className="tb" aria-label="بستن" onClick={onClose}>
          <Icon name="x" size={16} />
        </button>
      </div>
      {children}
    </aside>
  );
}

export function FilterDrawer({
  columns,
  fields,
  on,
  logic,
  conditions,
  saved,
  onClose,
  onChange,
  onSaved,
}: {
  columns: ColumnSpec;
  /** The columns a condition can name; the first one starts a new condition. */
  fields: readonly string[];
  on: boolean;
  logic: 'and' | 'or';
  conditions: Condition[];
  saved: SavedFilter[];
  onClose: () => void;
  onChange: (next: { on?: boolean; logic?: 'and' | 'or'; conditions?: Condition[] }) => void;
  onSaved: (filters: SavedFilter[]) => void;
}) {
  const [picked, setPicked] = useState('');
  const [name, setName] = useState('');
  const [message, setMessage] = useState('');
  const update = (id: number, patch: Partial<Condition>) =>
    onChange({ conditions: conditions.map((c) => (c.id === id ? { ...c, ...patch } : c)) });
  return (
    <Drawer label="فیلتر پیشرفته" title="فیلتر پیشرفته" onClose={onClose}>
      <label className="check-line">
        <input type="checkbox" checked={on} onChange={(event) => onChange({ on: event.target.checked })} />
        فیلتر فعال باشد
      </label>
      <div className="check-line">
        <span>سازگار با</span>
        <select className="in narrow" aria-label="ترکیب شرط‌ها" value={logic} onChange={(event) => onChange({ logic: event.target.value as 'and' | 'or' })}>
          <option value="and">همهٔ</option>
          <option value="or">هر یک از</option>
        </select>
        <span>شرط‌ها</span>
      </div>
      {conditions.map((c, index) => (
        <div key={c.id} className="cond" role="group" aria-label={`شرط ${new Intl.NumberFormat('fa-IR').format(index + 1)}`}>
          <select className="in" aria-label="ستون" value={c.field} onChange={(event) => update(c.id, { field: event.target.value })}>
            {fields.map((id) => (
              <option key={id} value={id}>
                {columns[id]!.label}
              </option>
            ))}
          </select>
          <select className="in" aria-label="عملگر" value={c.op} onChange={(event) => update(c.id, { op: event.target.value as Operator })}>
            {operators.map(([id, label]) => (
              <option key={id} value={id}>
                {label}
              </option>
            ))}
          </select>
          <button type="button" className="tb danger" aria-label="حذف شرط" onClick={() => onChange({ conditions: conditions.filter((x) => x.id !== c.id) })}>
            <Icon name="x" size={15} />
          </button>
          <input className="in wide" aria-label="مقدار" placeholder="مقدار" value={c.value} onChange={(event) => update(c.id, { value: event.target.value })} />
        </div>
      ))}
      <button
        type="button"
        className="btn"
        onClick={() => onChange({ conditions: [...conditions, { id: Math.max(0, ...conditions.map((c) => c.id)) + 1, field: fields[0]!, op: 'has', value: '' }] })}
      >
        ＋ افزودن شرط
      </button>
      <div className="drawer-section">
        <b>فیلترهای ذخیره‌شده</b>
        <div className="row-gap">
          <select
            className="in"
            aria-label="فیلتر ذخیره‌شده"
            value={picked}
            onChange={(event) => {
              setPicked(event.target.value);
              const filter = saved.find((f) => f.name === event.target.value);
              if (filter) onChange({ on: true, logic: filter.logic, conditions: filter.conditions });
            }}
          >
            <option value="">انتخاب…</option>
            {saved.map((f) => (
              <option key={f.name} value={f.name}>
                {f.name}
              </option>
            ))}
          </select>
          <button
            type="button"
            className="btn"
            disabled={!picked}
            onClick={() => {
              onSaved(saved.filter((f) => f.name !== picked));
              setPicked('');
            }}
          >
            حذف
          </button>
        </div>
        <div className="row-gap">
          <input className="in" aria-label="نام فیلتر" placeholder="نام فیلتر جدید" maxLength={60} value={name} onChange={(event) => setName(event.target.value)} />
          <button
            type="button"
            className="btn pri"
            onClick={() => {
              const trimmed = name.trim();
              if (!trimmed) {
                setMessage('برای ذخیره، نام فیلتر را بنویسید.');
                return;
              }
              onSaved([...saved.filter((f) => f.name !== trimmed), { name: trimmed, logic, conditions }]);
              setPicked(trimmed);
              setName('');
              setMessage(`فیلتر «${trimmed}» ذخیره شد.`);
            }}
          >
            ذخیره
          </button>
        </div>
        <div role="status" className="muted">
          {message}
        </div>
      </div>
    </Drawer>
  );
}

export function ColumnsDrawer({
  columns,
  preferences,
  onClose,
  onChange,
  onReset,
}: {
  columns: ColumnSpec;
  preferences: Preferences;
  onClose: () => void;
  onChange: (patch: Partial<Preferences>) => void;
  onReset: () => void;
}) {
  const { order, hidden, layouts } = preferences;
  const [name, setName] = useState('');
  const swap = (index: number, delta: number) => {
    const next = [...order];
    const other = index + delta;
    const a = next[index];
    const b = next[other];
    if (!a || !b) return;
    next[index] = b;
    next[other] = a;
    onChange({ order: next });
  };
  return (
    <Drawer label="انتخاب ستون‌ها" title="ستون‌ها" onClose={onClose}>
      {order.map((id, index) => (
        <div key={id} className="col-line">
          <label>
            <input
              type="checkbox"
              checked={!hidden.includes(id)}
              onChange={(event) => {
                if (!event.target.checked && order.length - hidden.length === 1) return;
                onChange({ hidden: event.target.checked ? hidden.filter((x) => x !== id) : [...hidden, id] });
              }}
            />
            {columns[id]!.label}
          </label>
          <button type="button" className="tb" aria-label={`${columns[id]!.label} به بالا`} disabled={index === 0} onClick={() => swap(index, -1)}>
            ↑
          </button>
          <button type="button" className="tb" aria-label={`${columns[id]!.label} به پایین`} disabled={index === order.length - 1} onClick={() => swap(index, 1)}>
            ↓
          </button>
        </div>
      ))}
      <button type="button" className="btn" onClick={onReset}>
        بازگشت به پیش‌فرض
      </button>
      <div className="drawer-section">
        <b>چیدمان‌های ذخیره‌شده</b>
        {layouts.map((layout) => (
          <div key={layout.name} className="row-gap">
            <button type="button" className="mi" onClick={() => onChange({ order: layout.order, hidden: layout.hidden })}>
              <Icon name="columns" size={15} />
              {layout.name}
            </button>
            <button type="button" className="tb" aria-label={`حذف چیدمان ${layout.name}`} onClick={() => onChange({ layouts: layouts.filter((x) => x.name !== layout.name) })}>
              <Icon name="x" size={14} />
            </button>
          </div>
        ))}
        <div className="row-gap">
          <input className="in" aria-label="نام چیدمان" placeholder="نام چیدمان" maxLength={60} value={name} onChange={(event) => setName(event.target.value)} />
          <button
            type="button"
            className="btn pri"
            disabled={!name.trim()}
            onClick={() => {
              onChange({ layouts: [...layouts.filter((l) => l.name !== name.trim()), { name: name.trim(), order, hidden }] });
              setName('');
            }}
          >
            ذخیره
          </button>
        </div>
      </div>
    </Drawer>
  );
}

export function DetailDrawer({ row, onClose, onEdit }: { row: ListRow; onClose: () => void; onEdit: () => void }) {
  const [detail, setDetail] = useState<CenterDetail | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    const controller = new AbortController();
    setDetail(null);
    setError('');
    loadCenter(row.id, controller.signal).then(
      (next) => !controller.signal.aborted && setDetail(next),
      (reason: unknown) => !controller.signal.aborted && setError(storageErrors(reason, false)[0] ?? ''),
    );
    return () => controller.abort();
  }, [row.id, row.source.rowVersion]);
  return (
    <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
      <dl className="facts">
        <dt>وضعیت</dt>
        <dd>{row.status}</dd>
        <dt>بخش</dt>
        <dd>{row.region}</dd>
        <dt>تلفن</dt>
        <dd>{row.phone}</dd>
        {detail?.keeperName ? (
          <>
            <dt>انباردار</dt>
            <dd>{detail.keeperName}</dd>
          </>
        ) : null}
      </dl>
      {error ? <div role="alert">{error}</div> : null}
      {!detail && !error ? <span className="muted">در حال دریافت…</span> : null}
      {detail ? (
        <>
          <h3>یادداشت‌ها</h3>
          {detail.notes.length === 0 ? <span className="muted">یادداشتی ثبت نشده است.</span> : null}
          {detail.notes.map((note) => (
            <div key={note.key} className={note.isPinned ? 'note pinned' : 'note'}>
              <b>{note.title}</b>
              <div>{note.text}</div>
            </div>
          ))}
          <h3>تفصیلی مرکز</h3>
          {detail.tafsiliCode || detail.tafsiliTitle ? (
            <div className="note row-gap">
              <span className="tag">{fa(detail.tafsiliCode)}</span>
              <span>{detail.tafsiliTitle}</span>
            </div>
          ) : (
            <span className="muted">تفصیلی ثبت نشده است.</span>
          )}
        </>
      ) : null}
      <button type="button" className="btn pri" onClick={onEdit}>
        <Icon name="edit" size={15} />
        ویرایش
      </button>
    </Drawer>
  );
}

export function PrintDrawer({ profile, storageKey, companyId, onClose, onPrint, onDesign }: {
  profile: PrintProfile;
  storageKey: string;
  /** The layouts read here must belong to this company; another company's prints are never offered. */
  companyId: string;
  onClose: () => void;
  onPrint: (layoutId: string) => void;
  onDesign: () => void;
}) {
  const [store, setStore] = useState<PrintStore | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    loadSharedPrintStore(storageKey, profile, companyId, controller.signal).then(
      (next) => !controller.signal.aborted && setStore(next.store),
      () => !controller.signal.aborted && setFailed(true),
    );
    return () => controller.abort();
  }, [storageKey, profile, companyId]);
  return (
    <Drawer label="انتخاب چاپ" title="کدام چاپ؟" onClose={onClose}>
      {failed ? <p role="alert">فهرست چاپ‌ها دریافت نشد؛ دوباره باز کنید.</p> : !store ? <p role="status">در حال دریافت چاپ‌ها…</p> : null}
      {store?.layouts.map((layout) => (
        <button key={layout.id} type="button" className="btn print-choice" onClick={() => onPrint(layout.id)}>
          <b>{layout.name}</b>
          {layout.id === store.defaultId ? <span className="mark">★ پیش‌فرض</span> : null}
        </button>
      ))}
      <button type="button" className="btn" onClick={onDesign}>
        مدیریت و طراحی چاپ‌ها
      </button>
    </Drawer>
  );
}
