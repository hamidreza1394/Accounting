import { useRef, useState } from 'react';
import { fa, latinDigits } from '../storage/formModel';
import { SearchableCombobox } from '@/components/ui/SearchableCombobox';
import { EditGrid, matchesFind, type EditColumn, type GridFind } from '../storage/EditGrid';
import { Icon } from '../storage/icons';
import { itemName, loadCatalog, type CatalogItem, type WarehouseItem } from './api';

export type ItemsTabProps = {
  items: WarehouseItem[];
  change: (items: WarehouseItem[]) => void;
  readOnly: boolean;
  /** Opens the bulk dialog; `products` preselects items for «افزودن به انبارهای دیگر». */
  openBulk: (mode: 'pick' | 'codes', products?: WarehouseItem[]) => void;
  print: () => void;
  notify: (message: string) => void;
  /** Without it products cannot be read, so no row can be added. */
  canChooseProducts: boolean;
};

/** Numbers the rows added in the grid. */
let addedRows = 0;

const gridLocked = 'اکنون ردیف‌ها تغییر نمی‌کنند.';

const extraColumns = [
  ['place', 'محل'],
  ['limits', 'حداقل / حداکثر'],
  ['others', 'انبارهای دیگر'],
] as const;

/** A cell that starts like a formula is quoted, so a spreadsheet never runs it. */
const cell = (value: string) => `"${(/^[=+\-@\t\r]/.test(value) ? `'${value}` : value).replaceAll('"', '""')}"`;

export function itemsCsv(items: readonly WarehouseItem[]): string {
  const head = ['کد کالا', 'عنوان کالا', 'محل', 'حداقل', 'حداکثر'];
  const rows = items.map((item) => [item.code, item.name, item.location, item.minQuantity, item.maxQuantity]);
  return `\uFEFF${[head, ...rows].map((row) => row.map(cell).join(',')).join('\r\n')}`;
}

export function ItemsTab({ items, change, readOnly, openBulk, print, notify, canChooseProducts }: ItemsTabProps) {
  const [useLocations, setUseLocations] = useState(true);
  /** `null` means every item of the warehouse. */
  const [place, setPlace] = useState<string | null>(null);
  /** Places named here before an item was put in them; a place is stored only through its items. */
  const [added, setAdded] = useState<string[]>(() => [...new Set(items.map((item) => item.location).filter(Boolean))]);
  const [naming, setNaming] = useState<{ old: string | null; name: string } | null>(null);
  const [find, setFind] = useState<GridFind>(null);
  /** The row whose location is being typed stays on screen until the field is left. */
  const [moving, setMoving] = useState<WarehouseItem | null>(null);
  /** The catalog entries offered last, so a choice brings its code and name. */
  const offered = useRef(new Map<string, CatalogItem>());
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const [hidden, setHidden] = useState<ReadonlySet<string>>(new Set());
  const [columnsOpen, setColumnsOpen] = useState(false);

  const places = [...new Set([...items.map((item) => item.location).filter(Boolean), ...added])].sort((a, b) => a.localeCompare(b, 'fa'));
  // A row without a product blocks saving, so no place filter may hide it: it stays on screen until it is completed
  // or removed, in every view, exactly as the search never hides an unfinished row.
  const unfinished = (item: WarehouseItem) => !item.productId;
  const listedAt = (item: WarehouseItem, name: string | null) =>
    name === null || !useLocations || item.location === name || unfinished(item);
  const inPlace = items.filter((item) => listedAt(item, place) || item === moving);
  /** The number of rows the place shows, so the badge and the table never disagree. */
  const countAt = (name: string | null) => items.filter((item) => listedAt(item, name) || item === moving).length;
  const show = (id: string) => !hidden.has(id) && (id !== 'place' || useLocations);
  /** Matched by identity: blank rows all have an empty product id. */
  const patch = (row: WarehouseItem, next: Partial<WarehouseItem>) =>
    change(items.map((item) => (item === row ? { ...item, ...next } : item)));

  const loadProducts = async (query: string) => {
    const found = (await loadCatalog(query)).items.filter((product) => !items.some((item) => item.productId === product.id));
    for (const product of found) offered.current.set(product.id, product);
    return found.map((product) => ({ value: product.id, code: product.code, label: product.name }));
  };
  const pickProduct = (row: WarehouseItem, id: string | null) => {
    const product = id ? offered.current.get(id) : undefined;
    if (product) patch(row, { productId: product.id, code: product.code, name: product.name, group: product.group });
  };
  const addRow = () =>
    change([...items, { key: `new-${++addedRows}`, productId: '', code: '', name: '', group: '', location: place ?? '', minQuantity: '', maxQuantity: '', otherWarehouses: [] }]);
  const quantity = (item: WarehouseItem, key: 'minQuantity' | 'maxQuantity') => (
    <input
      key={key}
      className="in w-20"
      dir="ltr"
      inputMode="decimal"
      aria-label={`${key === 'minQuantity' ? 'حداقل' : 'حداکثر'} ${item.productId ? itemName(item) : 'ردیف جدید'}`}
      disabled={readOnly}
      value={item[key]}
      onChange={(event) => {
        const value = latinDigits(event.target.value).replace('٫', '.');
        if (/^(\d{1,9}(\.\d{0,3})?)?$/.test(value)) patch(item, { [key]: value });
      }}
    />
  );
  const title = (item: WarehouseItem) => (item.productId ? itemName(item) : '');

  const columns: EditColumn<WarehouseItem>[] = [
    {
      head: 'انتخاب',
      width: 'w-10',
      view: (item, isReadOnly) =>
        item.productId ? (
          <input
            type="checkbox"
            aria-label={itemName(item)}
            checked={picked.has(item.productId)}
            disabled={isReadOnly}
            onChange={(event) => {
              const next = new Set(picked);
              if (event.target.checked) next.add(item.productId);
              else next.delete(item.productId);
              setPicked(next);
            }}
          />
        ) : null,
    },
    { head: 'کد کالا', width: 'w-[110px]', view: (item) => <bdi dir="ltr">{item.code}</bdi>, text: (item) => item.code },
    {
      head: 'عنوان کالا',
      width: '',
      view: (item) => <b>{title(item)}</b>,
      text: title,
      problem: (item) => (item.productId ? null : 'کالا الزامی است.'),
      edit: (item) =>
        item.productId || readOnly ? undefined : (
          <SearchableCombobox floating aria-label="انتخاب کالا" placeholder="کد یا نام کالا" value={null} loadOptions={loadProducts} onChange={(id) => pickProduct(item, id)} />
        ),
    },
    ...(show('place')
      ? [
          {
            head: 'محل',
            width: 'w-[140px]',
            view: (item: WarehouseItem) => item.location || '—',
            text: (item: WarehouseItem) => item.location,
            edit: (item: WarehouseItem) => (
              <input className="in" aria-label={`محل ${title(item) || 'ردیف جدید'}`} maxLength={100} disabled={readOnly} value={item.location} onBlur={() => setMoving(null)} onChange={(event) => {
                const next = { ...item, location: event.target.value };
                setMoving(next);
                change(items.map((other) => (other === item ? next : other)));
              }} />
            ),
          },
        ]
      : []),
    ...(show('limits')
      ? [
          {
            head: 'حداقل / حداکثر',
            width: 'w-[190px]',
            view: (item: WarehouseItem) => (
              <span className="flex items-center gap-1">
                {quantity(item, 'minQuantity')}
                {quantity(item, 'maxQuantity')}
              </span>
            ),
          },
        ]
      : []),
    ...(show('others')
      ? [{ head: 'انبارهای دیگر', width: 'w-[140px]', view: (item: WarehouseItem) => item.otherWarehouses.join('، ') || '—', text: (item: WarehouseItem) => item.otherWarehouses.join(' ') }]
      : []),
    {
      head: 'عملیات',
      width: 'w-[56px]',
      header: <span className="sr-only">عملیات</span>,
      view: (item) =>
        item.productId ? (
          <button type="button" className="ib" aria-label={`افزودن ${itemName(item)} به انبارهای دیگر`} title="افزودن به انبارهای دیگر" disabled={readOnly} onClick={() => openBulk('pick', [item])}>
            <Icon name="plus" />
          </button>
        ) : null,
    },
  ];
  const shown = inPlace.filter((item) => matchesFind(columns, item, find));
  const shownIds = shown.map((item) => item.productId).filter(Boolean);
  // Moving and removing touch only selected rows that are on screen: another place or a search never hides a change.
  const chosen = shown.filter((item) => item.productId && picked.has(item.productId));
  const isChosen = new Set(chosen);
  /** Select-all needs the rows the search left, so it is added once they are known. */
  columns[0]!.header = (
    <input
      type="checkbox"
      aria-label="انتخاب همهٔ کالاها"
      checked={shownIds.length > 0 && shownIds.every((id) => picked.has(id))}
      disabled={readOnly}
      onChange={(event) => {
        const next = new Set(picked);
        for (const id of shownIds) {
          if (event.target.checked) next.add(id);
          else next.delete(id);
        }
        setPicked(next);
      }}
    />
  );

  const saveName = () => {
    if (!naming || readOnly) return;
    const name = naming.name.trim();
    if (!name) return;
    if (naming.old === null) {
      setAdded((current) => [...current, name]);
    } else {
      change(items.map((item) => (item.location === naming.old ? { ...item, location: name } : item)));
      setAdded((current) => current.map((entry) => (entry === naming.old ? name : entry)));
    }
    setPlace(name);
    setNaming(null);
  };
  const removePlace = () => {
    if (place === null) return;
    change(items.map((item) => (item.location === place ? { ...item, location: '' } : item)));
    setAdded((current) => current.filter((entry) => entry !== place));
    setPlace(null);
  };
  const move = (target: string) => {
    change(items.map((item) => (isChosen.has(item) ? { ...item, location: target } : item)));
    notify(`${fa(chosen.length)} کالا جابه‌جا شد؛ با «ذخیره» ثبت می‌شود.`);
  };
  const download = () => {
    const url = URL.createObjectURL(new Blob([itemsCsv(shown)], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'warehouse-items.csv';
    link.click();
    URL.revokeObjectURL(url);
  };

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-5">
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={useLocations} onChange={(event) => setUseLocations(event.target.checked)} />
          استفاده از جانمایی
        </label>
        {['کالا در سطح میانی', 'هر کالا در چند محل'].map((label) => (
          <label key={label} className="flex items-center gap-2 opacity-60" title="در مرحلهٔ بعد">
            <input type="checkbox" disabled />
            {label}
          </label>
        ))}
      </div>
      <div className="flex flex-col gap-3 lg:flex-row">
        {useLocations ? (
          <div className="panel flex flex-col gap-1 p-2 lg:w-60">
            {[null, ...places].map((name) => (
              <button key={name ?? ''} type="button" className="mi" aria-pressed={place === name} onClick={() => setPlace(name)}>
                <span className={place === name ? 'flex-1 font-bold' : 'flex-1'}>{name ?? 'همهٔ کالاهای انبار'}</span>
                <span className="n">{fa(countAt(name))}</span>
              </button>
            ))}
            <div className="flex gap-1 border-t border-[var(--sc-line)] pt-1">
              <button type="button" className="ib" aria-label="افزودن محل" title="افزودن محل" disabled={readOnly} onClick={() => setNaming({ old: null, name: '' })}>
                <Icon name="plus" />
                محل
              </button>
              <button type="button" className="ib" aria-label="ویرایش محل" title="ویرایش محل" disabled={readOnly || place === null} onClick={() => setNaming({ old: place, name: place ?? '' })}>
                <Icon name="edit" />
              </button>
              <button type="button" className="ib danger" aria-label="حذف محل" title="حذف محل" disabled={readOnly || place === null} onClick={removePlace}>
                <Icon name="trash" />
              </button>
            </div>
            {naming ? (
              <div className="flex gap-1">
                <input
                  className="in"
                  aria-label="نام محل"
                  maxLength={100}
                  value={naming.name}
                  disabled={readOnly}
                  onChange={(event) => setNaming({ ...naming, name: event.target.value })}
                  onKeyDown={(event) => {
                    if (event.key === 'Enter') saveName();
                    if (event.key === 'Escape') setNaming(null);
                  }}
                />
                <button type="button" className="btn" aria-label="ثبت محل" disabled={readOnly} onClick={saveName}>
                  <Icon name="check" />
                </button>
              </div>
            ) : null}
          </div>
        ) : null}
        <div className="panel min-w-0 flex-1">
          <div className="bar" role="toolbar" aria-label="عملیات کالاهای انبار">
            <button type="button" className="btn pri" disabled={readOnly} onClick={() => openBulk('pick')}>
              <Icon name="package" size={17} />
              افزودن گروهی کالا
            </button>
            {useLocations ? (
              <label className="flex items-center gap-1">
                <Icon name="boxes" />
                <select className="in w-36" aria-label="انتقال به محل دیگر" disabled={readOnly || chosen.length === 0} value="" onChange={(event) => move(event.target.value === 'none' ? '' : event.target.value.slice(3))}>
                  <option value="">انتقال محل</option>
                  <option value="none">بدون محل</option>
                  {places.map((name) => (
                    // Prefixed, so no place name can be taken for one of the two entries above.
                    <option key={name} value={`at:${name}`}>
                      {name}
                    </option>
                  ))}
                </select>
              </label>
            ) : null}
            <button
              type="button"
              className="ib"
              title="برداشتن از انبار"
              disabled={readOnly || chosen.length === 0}
              onClick={() => {
                change(items.filter((item) => !isChosen.has(item)));
                setPicked(new Set());
              }}
            >
              <Icon name="x" />
              برداشتن
            </button>
            <span className="flex-1" />
            <button type="button" className="ib" aria-label="خروجی Excel" title="خروجی Excel" disabled={shown.length === 0} onClick={download}>
              <Icon name="export" />
            </button>
            <button type="button" className="ib" aria-label="ورود از Excel" title="ورود از Excel" disabled={readOnly} onClick={() => openBulk('codes')}>
              <Icon name="import" />
            </button>
            <button type="button" className="ib" aria-label="ستون‌ها" title="ستون‌ها" aria-expanded={columnsOpen} onClick={() => setColumnsOpen((open) => !open)}>
              <Icon name="columns" />
            </button>
            <button type="button" className="ib" aria-label="چاپ" title="چاپ" onClick={print}>
              <Icon name="print" />
            </button>
          </div>
          {columnsOpen ? (
            <div className="flex flex-wrap gap-4 px-3 py-1.5" role="group" aria-label="ستون‌های کالا">
              {extraColumns.map(([id, label]) => (
                <label key={id} className="flex items-center gap-1.5">
                  <input
                    type="checkbox"
                    checked={!hidden.has(id)}
                    onChange={(event) => {
                      const next = new Set(hidden);
                      if (event.target.checked) next.delete(id);
                      else {
                        next.add(id);
                        // A search left on the column that is going away would match no completed
                        // row at all; the search returns to all columns.
                        if (find?.column === label) setFind(null);
                      }
                      setHidden(next);
                    }}
                  />
                  {label}
                </label>
              ))}
            </div>
          ) : null}
          <div className="p-2">
            <EditGrid
              key={place ?? ''}
              label="کالاهای انبار"
              noun="کالا"
              empty={items.length === 0 ? 'هنوز کالایی در این انبار نیست.' : 'کالایی در این محل نیست.'}
              columns={columns}
              rows={inPlace}
              rowKey={(item) => item.key ?? item.productId}
              find={find}
              onFind={setFind}
              addRefusal={readOnly ? gridLocked : canChooseProducts ? null : 'برای انتخاب کالا به مجوز مشاهدهٔ کالا نیاز دارید.'}
              removeRefusal={() => (readOnly ? gridLocked : null)}
              readOnly={readOnly}
              onAdd={addRow}
              onRemove={(item) => {
                change(items.filter((other) => other !== item));
                setPicked((current) => new Set([...current].filter((id) => id !== item.productId)));
              }}
            />
          </div>
          <div className="px-3 py-1.5 text-xs text-[var(--sc-muted)]">{fa(shown.length)} کالا</div>
        </div>
      </div>
    </div>
  );
}
