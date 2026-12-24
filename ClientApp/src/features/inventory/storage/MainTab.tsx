import { useId, useState } from 'react';
import type { CenterDraft, CenterOptions, Dock } from './api';
import { fa, latinDigits, nextCode, phoneMessage, postalMessage, statusChoices } from './formModel';
import { GridTable, Section, TabList } from './formParts';
import { Icon } from './icons';
import { regionTree } from './regionTree';

export type MainTabProps = {
  draft: CenterDraft;
  options: CenterOptions;
  centerId: string | null;
  savedStatus: CenterDraft['status'];
  codeLocked: boolean;
  usedWarehouseIds: string[];
  canDeactivate: boolean;
  canCreate: boolean;
  change: (patch: Partial<CenterDraft>) => void;
  notify: (message: string) => void;
  createWarehouse: (name: string) => Promise<boolean>;
};

type Sub = 'docks' | 'stores' | 'pairs';
let dockSequence = 0;

export function MainTab(props: MainTabProps) {
  const { draft, options, centerId, savedStatus, codeLocked, usedWarehouseIds, canDeactivate, canCreate, change, notify, createWarehouse } = props;
  const [sub, setSub] = useState<Sub>('docks');
  const tabsId = useId();
  const [dockName, setDockName] = useState('');
  const [storeId, setStoreId] = useState('');
  const [newStore, setNewStore] = useState('');
  const [pairStore, setPairStore] = useState('');
  const [pairDock, setPairDock] = useState('');

  const others = options.centers.filter((center) => center.id !== centerId);
  const codeTaken = others.some((center) => Number(center.code) === Number(draft.code));
  const codeMessage = !draft.code
    ? 'کد را وارد کنید.'
    : !/^\d+$/.test(draft.code)
      ? 'کد فقط رقم باشد.'
      : draft.code.length !== options.codeLength
        ? `طول کد باید ${fa(options.codeLength)} رقم باشد.`
        : codeTaken
          ? 'این کد تکراری است.'
          : '';
  const codeId = useId();
  const hasStock = usedWarehouseIds.length > 0;
  const nameMessage =
    draft.name && others.some((center) => center.name.trim() === draft.name.trim()) ? 'مرکزی با این نام وجود دارد.' : '';
  const stores = draft.warehouseIds.flatMap((id) => options.warehouses.filter((warehouse) => warehouse.id === id));

  const addDock = () => {
    const name = dockName.trim();
    if (!name || draft.docks.some((dock) => dock.name === name)) {
      notify('نام جایگاه خالی یا تکراری است.');
      return;
    }
    dockSequence += 1;
    change({ docks: [...draft.docks, { key: `new-${dockSequence}`, id: null, name, isActive: true, isDefault: draft.docks.length === 0 }] });
    setDockName('');
  };
  const removeDock = (dock: Dock) =>
    change({ docks: draft.docks.filter((item) => item !== dock), dockPairs: draft.dockPairs.filter((pair) => pair.dockName !== dock.name) });

  const addStore = () => {
    if (!storeId) {
      notify('یک انبارِ وصل‌نشده انتخاب کنید.');
      return;
    }
    change({ warehouseIds: [...draft.warehouseIds, storeId] });
    setStoreId('');
  };

  const addPair = () => {
    // An endpoint removed on another sub-tab must not be linked.
    const gone = !draft.warehouseIds.includes(pairStore) || !draft.docks.some((dock) => dock.name === pairDock);
    if (!pairStore || !pairDock || gone || draft.dockPairs.some((pair) => pair.warehouseId === pairStore && pair.dockName === pairDock)) {
      notify('انبار و جایگاهِ غیرتکراری انتخاب کنید.');
      return;
    }
    change({ dockPairs: [...draft.dockPairs, { warehouseId: pairStore, dockName: pairDock }] });
    setPairStore('');
    setPairDock('');
  };

  return (
    <div>
      <Section
        title="مشخصات مرکز"
        note={codeLocked ? 'کدِ مرکزی که به انبار وصل است تغییر نمی‌کند.' : 'کد را سیستم پیشنهاد می‌دهد و می‌توانید تغییرش دهید.'}
      >
        <div className="g12">
          <div className="col-span-3 flex flex-col gap-[3px]">
            <label className="l" htmlFor={codeId}>
              کد *
            </label>
            <div className="flex gap-1.5">
              <input
                id={codeId}
                className="in flex-1"
                dir="ltr"
                inputMode="numeric"
                maxLength={options.codeLength}
                aria-invalid={!codeLocked && codeMessage !== ''}
                readOnly={codeLocked}
                value={draft.code}
                onChange={(event) => change({ code: latinDigits(event.target.value).replace(/\D/g, '').slice(0, options.codeLength) })}
                onBlur={() => {
                  if (!codeLocked && draft.code && draft.code.length < options.codeLength)
                    change({ code: draft.code.padStart(options.codeLength, '0') });
                }}
              />
              <button
                type="button"
                className="btn"
                title="کد خودکار"
                aria-label="کد خودکار"
                disabled={codeLocked}
                onClick={() => change({ code: nextCode(others.map((center) => center.code), options.codeLength) ?? '' })}
              >
                <Icon name="reload" size={16} />
              </button>
            </div>
            <span role="status" className={!codeLocked && codeMessage ? 'text-[11px] text-[var(--sc-danger)]' : 'text-[11px] text-[var(--sc-muted)]'}>
              {codeLocked ? 'قفل: متصل به انبار' : codeMessage || `${fa(options.codeLength)} رقمی، طبق تنظیمات انبار`}
            </span>
          </div>
          <div className="col-span-5 flex flex-col gap-[3px]">
            <label className="l">
              نام *
              <input className="in" maxLength={200} aria-invalid={nameMessage !== ''} value={draft.name} onChange={(event) => change({ name: event.target.value })} />
            </label>
            <span role="status" className="text-[11px] text-[var(--sc-danger)]">
              {nameMessage}
            </span>
          </div>
          <label className="l col-span-4">
            مسئول مرکز (پیشنهادی)
            <input className="in" maxLength={200} value={draft.keeperName} onChange={(event) => change({ keeperName: event.target.value })} />
          </label>
          <div className="col-span-12 flex flex-col gap-[5px]">
            <span className="l">وضعیت</span>
            <div className="seg" role="group" aria-label="وضعیت">
              {statusChoices.map((choice) => (
                <button
                  key={choice.value}
                  type="button"
                  aria-pressed={draft.status === choice.value}
                  disabled={(choice.value === 'inactive' && hasStock) || (!canDeactivate && choice.value !== savedStatus)}
                  onClick={() => change({ status: choice.value })}
                >
                  <Icon name={choice.icon} size={16} stroke={2} className={`sc-status-${choice.value}`} />
                  {choice.label}
                </button>
              ))}
            </div>
            {draft.status === 'suspended' ? <span className="text-[11px] text-[var(--sc-warn)]">مرکز معلق در سند جدید انتخاب نمی‌شود.</span> : null}
            {hasStock ? <span className="text-[11px] text-[var(--sc-warn)]">تا وقتی موجودی صفر نشده، غیرفعال کردن ممکن نیست.</span> : null}
            {draft.status !== savedStatus && draft.status !== 'active' ? (
              <label className="l">
                دلیل تغییر وضعیت *
                <input className="in" maxLength={500} value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
              </label>
            ) : null}
          </div>
        </div>
      </Section>

      <Section title="موقعیت و تماس" note="این اطلاعات در چاپ شناسنامه و حواله‌ها می‌آید.">
        <div className="g12">
          <label className="l col-span-12">
            بخش *
            <select className="in" value={draft.regionId ?? ''} onChange={(event) => change({ regionId: event.target.value || null })}>
              <option value="">انتخاب بخش</option>
              {regionTree(options.regions).map((region) => (
                <option key={region.id} value={region.id}>
                  {region.path.replaceAll(' / ', ' ‹ ')}
                </option>
              ))}
            </select>
          </label>
          <div className="col-span-7 flex flex-col gap-[3px]">
            <label className="l">
              تلفن *
              <input className="in" dir="ltr" inputMode="tel" value={draft.phone} onChange={(event) => change({ phone: event.target.value })} />
            </label>
            <span role="status" className="text-[11px] text-[var(--sc-danger)]">
              {phoneMessage(draft.phone)}
            </span>
          </div>
          <div className="col-span-5 flex flex-col gap-[3px]">
            <label className="l">
              کد پستی
              <input className="in" dir="ltr" inputMode="numeric" value={draft.postalCode} onChange={(event) => change({ postalCode: event.target.value })} />
            </label>
            <span role="status" className="text-[11px] text-[var(--sc-danger)]">
              {postalMessage(draft.postalCode)}
            </span>
          </div>
          <label className="l col-span-12">
            آدرس *
            <textarea className="in h-16 py-2" maxLength={1000} value={draft.address} onChange={(event) => change({ address: event.target.value })} />
          </label>
        </div>
      </Section>

      <Section title="انبار و جایگاه" note="اختیاری است و بعداً هم می‌شود تکمیلش کرد.">
        <div className="flex min-w-0 flex-col gap-2.5">
          <TabList<Sub>
            idBase={tabsId}
            label="انبار و جایگاه"
            small
            value={sub}
            onSelect={setSub}
            items={[
              { id: 'docks', label: 'جایگاه ارسال و دریافت', count: draft.docks.length },
              { id: 'stores', label: 'انبار', count: stores.length },
              { id: 'pairs', label: 'جایگاه–انبار', count: draft.dockPairs.length },
            ]}
          />
          <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${sub}`} className="flex min-w-0 flex-col gap-2.5">
            {sub === 'docks' ? (
              <>
                <div className="flex flex-wrap gap-2">
                  <input className="in w-72" aria-label="نام جایگاه" placeholder="نام جایگاه ارسال و دریافت" maxLength={100} value={dockName} onChange={(event) => setDockName(event.target.value)} />
                  <button type="button" className="btn" onClick={addDock}>
                    <Icon name="plus" size={15} />
                    افزودن جایگاه
                  </button>
                </div>
                <GridTable
                  label="جایگاه‌ها"
                  empty="جایگاهی ثبت نشده است."
                  rows={draft.docks}
                  rowKey={(dock) => dock.key}
                  columns={[
                    { head: 'کد', width: 'w-[90px]', cell: (dock) => fa(draft.docks.indexOf(dock) + 1) },
                    { head: 'نام', width: '', cell: (dock) => <b>{dock.name}</b> },
                    {
                      head: 'وضعیت',
                      width: 'w-[110px]',
                      cell: (dock) => (
                        <button
                          type="button"
                          className="tb"
                          onClick={() => change({ docks: draft.docks.map((item) => (item === dock ? { ...item, isActive: !item.isActive, isDefault: false } : item)) })}
                        >
                          {dock.isActive ? 'فعال' : 'غیرفعال'}
                        </button>
                      ),
                    },
                    {
                      head: 'پیش‌فرض',
                      width: 'w-[110px]',
                      cell: (dock) => (
                        <button
                          type="button"
                          className={dock.isDefault ? 'tb text-[#d9a24b]' : 'tb text-[#b9c7d3]'}
                          title="تعیین پیش‌فرض"
                          aria-label={`تعیین ${dock.name} به عنوان پیش‌فرض`}
                          aria-pressed={dock.isDefault}
                          onClick={() => {
                            if (dock.isActive) change({ docks: draft.docks.map((item) => ({ ...item, isDefault: item === dock })) });
                          }}
                        >
                          <Icon name="star" size={16} />
                        </button>
                      ),
                    },
                    {
                      head: 'حذف',
                      width: 'w-[60px]',
                      cell: (dock) => (
                        <button type="button" className="tb text-[var(--sc-danger)]" aria-label={`حذف جایگاه ${dock.name}`} onClick={() => removeDock(dock)}>
                          <Icon name="x" size={16} />
                        </button>
                      ),
                    },
                  ]}
                />
              </>
            ) : null}
            {sub === 'stores' ? (
              <>
                <div className="flex flex-wrap gap-2">
                  <select className="in w-80" aria-label="انبار برای اتصال" value={storeId} onChange={(event) => setStoreId(event.target.value)}>
                    <option value="">انتخاب انبار…</option>
                    {options.warehouses
                      .filter((warehouse) => !draft.warehouseIds.includes(warehouse.id))
                      .map((warehouse) => {
                        const elsewhere = warehouse.storageCenterId !== null && warehouse.storageCenterId !== centerId;
                        const owner = options.centers.find((center) => center.id === warehouse.storageCenterId);
                        return (
                          <option key={warehouse.id} value={warehouse.id} disabled={elsewhere}>
                            {warehouse.name}
                            {elsewhere ? ` (وصل به ${owner?.name ?? 'مرکز دیگر'})` : ''}
                          </option>
                        );
                      })}
                  </select>
                  <button type="button" className="btn" onClick={addStore}>
                    <Icon name="plus" size={15} />
                    اتصال انبار
                  </button>
                </div>
                <span className="text-[11px] text-[#8595a5]">هر انبار فقط به یک مرکز وصل می‌شود. انبارِ دارای موجودی یا سند از مرکز جدا نمی‌شود.</span>
                <GridTable
                  label="انبارهای متصل"
                  empty="انباری ثبت نشده است."
                  rows={stores}
                  rowKey={(store) => store.id}
                  columns={[
                    { head: 'کد', width: 'w-[110px]', cell: (store) => <bdi dir="ltr">{fa(store.code)}</bdi> },
                    { head: 'نام', width: '', cell: (store) => <b>{store.name}</b> },
                    {
                      head: 'حذف',
                      width: 'w-[60px]',
                      cell: (store) => {
                        const used = usedWarehouseIds.includes(store.id);
                        return (
                          <button
                            type="button"
                            className="tb text-[var(--sc-danger)]"
                            aria-label={`قطع اتصال انبار ${store.name}`}
                            title={used ? 'موجودی یا سند دارد و جدا نمی‌شود' : 'قطع اتصال'}
                            disabled={used}
                            onClick={() =>
                              change({
                                warehouseIds: draft.warehouseIds.filter((id) => id !== store.id),
                                dockPairs: draft.dockPairs.filter((pair) => pair.warehouseId !== store.id),
                              })
                            }
                          >
                            <Icon name="x" size={16} />
                          </button>
                        );
                      },
                    },
                  ]}
                />
                {canCreate ? (
                  <div className="flex flex-wrap gap-2">
                    <input className="in w-72" aria-label="عنوان انبار جدید" placeholder="انبار در فهرست نیست؟ عنوان انبار جدید" maxLength={200} value={newStore} onChange={(event) => setNewStore(event.target.value)} />
                    <button
                      type="button"
                      className="btn"
                      disabled={!newStore.trim()}
                      onClick={() => void createWarehouse(newStore).then((created) => (created ? setNewStore('') : undefined))}
                    >
                      تعریف انبار
                    </button>
                  </div>
                ) : null}
              </>
            ) : null}
            {sub === 'pairs' ? (
              <>
                <div className="flex flex-wrap gap-2">
                  <select className="in w-60" aria-label="انبار" value={pairStore} onChange={(event) => setPairStore(event.target.value)}>
                    <option value="">انتخاب انبار…</option>
                    {stores.map((store) => (
                      <option key={store.id} value={store.id}>
                        {store.name}
                      </option>
                    ))}
                  </select>
                  <select className="in w-60" aria-label="جایگاه" value={pairDock} onChange={(event) => setPairDock(event.target.value)}>
                    <option value="">انتخاب جایگاه…</option>
                    {draft.docks.map((dock) => (
                      <option key={dock.key} value={dock.name}>
                        {dock.name}
                      </option>
                    ))}
                  </select>
                  <button type="button" className="btn" onClick={addPair}>
                    <Icon name="plus" size={15} />
                    اتصال
                  </button>
                </div>
                <GridTable
                  label="اتصال جایگاه و انبار"
                  empty="برای اتصال، اول انبار و جایگاه ثبت کنید."
                  rows={draft.dockPairs}
                  rowKey={(pair) => `${pair.warehouseId}|${pair.dockName}`}
                  columns={[
                    { head: 'انبار', width: '', cell: (pair) => <b>{options.warehouses.find((item) => item.id === pair.warehouseId)?.name}</b> },
                    { head: 'جایگاه ارسال و دریافت', width: '', cell: (pair) => pair.dockName },
                    {
                      head: 'حذف',
                      width: 'w-[60px]',
                      cell: (pair) => (
                        <button type="button" className="tb text-[var(--sc-danger)]" aria-label={`حذف اتصال ${pair.dockName}`} onClick={() => change({ dockPairs: draft.dockPairs.filter((item) => item !== pair) })}>
                          <Icon name="x" size={16} />
                        </button>
                      ),
                    },
                  ]}
                />
              </>
            ) : null}
          </div>
        </div>
      </Section>
    </div>
  );
}
