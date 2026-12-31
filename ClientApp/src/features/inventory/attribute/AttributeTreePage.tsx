import { useCallback, useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { statusLabel } from '../storage/api';
import { useStorageChanges } from '../storage/changes';
import { fa } from '../storage/formModel';
import { fold } from '../storage/listModel';
import { faCode } from '../taxid/text';
import { attributeErrors, attributesRoute, loadAttributes, type Attribute, type AttributeData, type AttributeValue } from './api';
import { chain, children, depthCount, levelOf } from './tree';
import '../storage/storage.css';

export type AttributeTreePageProps = {
  /** UI hint; the server authorizes every request again. */
  canCreate: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

/** All attributes with their layers as one tree; double-click or Enter opens a value for editing. */
export function AttributeTreePage({ canCreate, onUnauthenticated }: AttributeTreePageProps) {
  const openInNewTab = useOpenInNewTab();
  const [data, setData] = useState<AttributeData | null>(null);
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [closed, setClosed] = useState<ReadonlySet<string>>(new Set());
  const [picked, setPicked] = useState<string | null>(null);
  const root = useRef<HTMLDivElement>(null);
  /** The one row that Tab reaches; the arrows move it. */
  const [active, setActive] = useState<string | null>(null);

  useStorageChanges(useCallback(() => setAttempt((value) => value + 1), []));
  useEffect(() => {
    const controller = new AbortController();
    setError('');
    loadAttributes(controller.signal).then(
      (next) => !controller.signal.aborted && setData(next),
      (failure: unknown) => {
        if (controller.signal.aborted || (failure instanceof UnauthenticatedError && onUnauthenticated(failure))) return;
        setError(attributeErrors(failure, false)[0] ?? '');
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  if (error && !data) return <ErrorState message={error} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!data) return <LoadingState label="در حال دریافت درخت ویژگی‌ها…" />;

  const needle = fold(search);
  const filtering = needle !== '' || status !== '';
  const matches = (value: AttributeValue) =>
    (!status || value.status === status) &&
    (!needle || [value.code, value.title, value.latinTitle, value.externalCode].some((text) => fold(text).includes(needle)));
  /** A value is shown when it matches or leads to a match. */
  const seen = (attribute: Attribute, value: AttributeValue): boolean =>
    matches(value) || children(attribute, value.id).some((child) => seen(attribute, child));

  const toggle = (key: string) => {
    const next = new Set(closed);
    if (!next.delete(key)) next.add(key);
    setClosed(next);
  };
  const deepest = Math.max(1, ...data.attributes.map(depthCount));
  /** Levels up to `depth` are shown; 0 closes every attribute. */
  const openTo = (depth: number) =>
    setClosed(
      new Set(
        data.attributes.flatMap((attribute) =>
          depth === 0 ? [attribute.id] : attribute.values.filter((value) => chain(attribute, value.id).length >= depth).map((value) => value.id),
        ),
      ),
    );
  // A row that filtering or closing hid gives its place to the first one.
  const shownKeys = data.attributes.flatMap((attribute) => {
    const keys: string[] = [];
    const visit = (value: AttributeValue) => {
      if (filtering && !seen(attribute, value)) return;
      keys.push(value.id);
      if (filtering || !closed.has(value.id)) children(attribute, value.id).forEach(visit);
    };
    const top = children(attribute, null).filter((value) => !filtering || seen(attribute, value));
    if (filtering && top.length === 0) return keys;
    keys.push(attribute.id);
    if (filtering || !closed.has(attribute.id)) top.forEach(visit);
    return keys;
  });
  const current = active !== null && shownKeys.includes(active) ? active : (shownKeys[0] ?? null);
  const stop = (key: string) => (key === current ? 0 : -1);
  /** Up and down move between rows; right to left, the left arrow opens and the right one closes. */
  const rowKeys = (event: KeyboardEvent<HTMLTableRowElement>, key: string, expandable: boolean, open: boolean) => {
    if (event.target !== event.currentTarget) return;
    const next = event.key === 'ArrowDown' ? event.currentTarget.nextElementSibling : event.key === 'ArrowUp' ? event.currentTarget.previousElementSibling : null;
    if (next instanceof HTMLElement) {
      event.preventDefault();
      next.focus();
    }
    if (expandable && ((event.key === 'ArrowLeft' && !open) || (event.key === 'ArrowRight' && open))) toggle(key);
  };
  const twist = (key: string, open: boolean, label: string) => (
    <button type="button" className="ib" tabIndex={stop(key)} aria-label={`${open ? 'بستن' : 'بازکردن'} ${label}`} onClick={() => toggle(key)}>
      {open ? '−' : '+'}
    </button>
  );
  const edit = (id: string) => openInNewTab(`${attributesRoute}/${id}`);
  const create = (attributeId: string, parentId?: string) =>
    openInNewTab(`${attributesRoute}/new?attribute=${attributeId}${parentId ? `&parent=${parentId}` : ''}`);
  const writes = data.allowsWrites && canCreate && data.rowVersion !== null;

  const rows: ReactNode[] = [];
  const walk = (attribute: Attribute, value: AttributeValue, level: number) => {
    if (filtering && !seen(attribute, value)) return;
    const kids = children(attribute, value.id);
    const open = filtering || !closed.has(value.id);
    rows.push(
      <tr
        key={value.id}
        tabIndex={stop(value.id)}
        onFocus={() => setActive(value.id)}
        role="row"
        aria-level={level + 1}
        aria-selected={picked === value.id}
        aria-expanded={kids.length ? open : undefined}
        className={value.status === 'inactive' ? 'off' : undefined}
        title="برای ویرایش دوبار کلیک کنید"
        onClick={() => setPicked(value.id)}
        onDoubleClick={() => edit(value.id)}
        onKeyDown={(event) => {
          if (event.target === event.currentTarget && event.key === 'Enter') edit(value.id);
          rowKeys(event, value.id, kids.length > 0, open);
        }}
      >
        <td>
          <span className={`att-indent att-l${Math.min(level, 10)}`}>
            {kids.length ? twist(value.id, open, value.title) : <span className="att-gap" />}
            {value.title}
          </span>
        </td>
        <td><bdi dir="ltr">{faCode(value.code)}</bdi></td>
        <td>{levelOf(attribute, level).title}</td>
        <td><bdi dir="ltr">{value.latinTitle || '—'}</bdi></td>
        <td>{statusLabel[value.status]}</td>
        <td>
          <button type="button" className="ib" tabIndex={stop(value.id)} aria-label={`بازکردن رکورد ${value.title}`} title="بازکردن رکورد" onClick={(event) => { event.stopPropagation(); edit(value.id); }}>
            ✎
          </button>
          {writes && value.isGroup && level < depthCount(attribute) ? (
            <button type="button" className="ib" tabIndex={stop(value.id)} aria-label={`زیرمجموعهٔ جدید ${value.title}`} title="زیرمجموعهٔ جدید" onClick={(event) => { event.stopPropagation(); create(attribute.id, value.id); }}>
              ＋
            </button>
          ) : null}
        </td>
      </tr>,
    );
    if (open) kids.forEach((kid) => walk(attribute, kid, level + 1));
  };
  for (const attribute of data.attributes) {
    const top = children(attribute, null).filter((value) => !filtering || seen(attribute, value));
    if (filtering && top.length === 0) continue;
    const open = filtering || !closed.has(attribute.id);
    rows.push(
      <tr
        key={attribute.id}
        className="att-head"
        aria-level={1}
        aria-expanded={open}
        tabIndex={stop(attribute.id)}
        onFocus={() => setActive(attribute.id)}
        onKeyDown={(event) => rowKeys(event, attribute.id, true, open)}
      >
        <th scope="rowgroup" colSpan={5}>
          <span className="att-indent att-l0">
            {twist(attribute.id, open, attribute.title)}
            {attribute.title}
            <span className="n">{fa(attribute.values.length)}</span>
          </span>
        </th>
        <td>
          {writes ? (
            <button type="button" className="ib" tabIndex={stop(attribute.id)} aria-label={`مقدار جدید ${attribute.title}`} title="مقدار جدید" onClick={() => create(attribute.id)}>
              ＋
            </button>
          ) : null}
        </td>
      </tr>,
    );
    if (open) top.forEach((value) => walk(attribute, value, 1));
  }

  return (
    <div className="sc ls" ref={root}>
      <div className="panel">
        <div className="hd">
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="page-title">نمای درختی ویژگی‌ها</h1>
            <span className="crumb">انبار ‹ اطلاعات پایه ‹ ویژگی کالا</span>
          </div>
          <div className="grow" />
          <input className="in" aria-label="جستجو در درخت" placeholder="جستجو در کد یا عنوان" value={search} onChange={(event) => setSearch(event.target.value)} />
          <select className="in" aria-label="وضعیت" value={status} onChange={(event) => setStatus(event.target.value)}>
            <option value="">همهٔ وضعیت‌ها</option>
            {Object.entries(statusLabel).map(([key, label]) => (
              <option key={key} value={key}>{label}</option>
            ))}
          </select>
          <select className="in" aria-label="نمایش تا لایه" value="" onChange={(event) => openTo(Number(event.target.value))}>
            <option value="" disabled>نمایش تا…</option>
            <option value="0">همه بسته</option>
            {Array.from({ length: deepest }, (_, index) => (
              <option key={index} value={index + 1}>{`لایهٔ ${fa(index + 1)}`}</option>
            ))}
          </select>
          <button type="button" className="btn" onClick={() => openInNewTab(attributesRoute)}>فهرست ویژگی‌ها</button>
        </div>
        <div className="table-scroll">
          <table className="att-tree" role="treegrid" aria-label="درخت ویژگی‌ها">
            <thead>
              <tr>
                <th>عنوان</th>
                <th>کد</th>
                <th>لایه</th>
                <th>انگلیسی</th>
                <th>وضعیت</th>
                <th aria-label="عملیات" />
              </tr>
            </thead>
            <tbody>{rows}</tbody>
          </table>
          {rows.length === 0 ? <div className="empty">{data.attributes.length === 0 ? 'ویژگی‌ای تعریف نشده است.' : 'موردی پیدا نشد.'}</div> : null}
        </div>
      </div>
    </div>
  );
}
