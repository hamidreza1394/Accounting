import { useId, useState } from 'react';
import type { CenterDraft, CenterOptions, Dock, DockPair } from './api';
import { dockProblem, fa, latinDigits, nextCode, pairProblem, phoneMessage, postalMessage } from './formModel';
import { EditGrid } from './EditGrid';
import { TabList } from './formParts';
import { Icon } from './icons';
import { LockBar } from './sectionLock';
import { RegionCombo, SpriteIcon } from './RegionCombo';

export type MainTabProps = {
  sub: CenterSub;
  setSub: (sub: CenterSub) => void;
  locked: boolean;
  toggleLock: () => void;
  draft: CenterDraft;
  options: CenterOptions;
  centerId: string | null;
  savedStatus: CenterDraft['status'];
  codeLocked: boolean;
  usedWarehouseIds: string[];
  canCreate: boolean;
  change: (patch: Partial<CenterDraft>) => void;
  notify: (message: string) => void;
  createWarehouse: (name: string) => Promise<boolean>;
  openRegions: () => void;
  reloadOptions: () => void;
};

export type CenterSub = 'docks' | 'stores' | 'pairs';
type Sub = CenterSub;
let dockSequence = 0;

export function MainTab(props: MainTabProps) {
  const { draft, options, centerId, savedStatus, codeLocked, usedWarehouseIds, canCreate, change, createWarehouse, openRegions, reloadOptions } = props;
  const { sub, setSub, locked, toggleLock } = props;
  const tabsId = useId();
  const [newStore, setNewStore] = useState('');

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
  const storeOf = (id: string) => options.warehouses.find((warehouse) => warehouse.id === id);

  const addDock = () => {
    dockSequence += 1;
    change({ docks: [...draft.docks, { key: `new-${dockSequence}`, id: null, name: '', isActive: true, isDefault: draft.docks.length === 0 }] });
  };
  const updateDock = (dock: Dock, patch: Partial<Dock>) => change({ docks: draft.docks.map((item) => (item === dock ? { ...item, ...patch } : item)) });
  const removeDock = (dock: Dock) => {
    const docks = draft.docks.filter((item) => item !== dock);
    // A link names its dock; it goes only when no other dock carries that name.
    const orphaned = dock.name !== '' && !docks.some((item) => item.name === dock.name);
    change({ docks, dockPairs: orphaned ? draft.dockPairs.filter((pair) => pair.dockName !== dock.name) : draft.dockPairs });
  };
  const updatePair = (pair: DockPair, patch: Partial<DockPair>) => change({ dockPairs: draft.dockPairs.map((item) => (item === pair ? { ...item, ...patch } : item)) });

  return (
    <div>
      <div className="fgrid">
        <div className="fl">
          <label className="req" htmlFor={codeId}>
            کد
          </label>
          <div className="flex min-w-0 gap-1.5">
            <input
              id={codeId}
              className="in flex-1"
              dir="ltr"
              inputMode="numeric"
              maxLength={options.codeLength}
              aria-invalid={!codeLocked && codeMessage !== ''}
              aria-required
              readOnly={codeLocked}
              title={codeLocked ? 'کدِ مرکزی که به انبار وصل است تغییر نمی‌کند.' : undefined}
              value={draft.code}
              onChange={(event) => change({ code: latinDigits(event.target.value).replace(/\D/g, '').slice(0, options.codeLength) })}
              onBlur={() => {
                if (!codeLocked && draft.code && draft.code.length < options.codeLength) change({ code: draft.code.padStart(options.codeLength, '0') });
              }}
            />
            {codeLocked ? (
              <span className="btn" role="img" aria-label="قفل: متصل به انبار" title="قفل: متصل به انبار">
                <Icon name="lock" size={16} />
              </span>
            ) : (
              <button type="button" className="btn" title="کد پیشنهادی" aria-label="کد پیشنهادی" onClick={() => change({ code: nextCode(others.map((center) => center.code), options.codeLength) ?? '' })}>
                <SpriteIcon id="reload" />
              </button>
            )}
          </div>
          <span role="status">{codeLocked ? '' : codeMessage}</span>
        </div>
        <div className="fl">
          <label className="req" htmlFor={`${codeId}-name`}>
            نام
          </label>
          <input id={`${codeId}-name`} className="in" maxLength={200} aria-required aria-invalid={nameMessage !== ''} value={draft.name} onChange={(event) => change({ name: event.target.value })} />
          <span role="status">{nameMessage}</span>
        </div>
        <div className="fl">
          <span className="req text-[12.5px] font-semibold" id={`${codeId}-region`}>
            بخش
          </span>
          <RegionCombo
            labelId={`${codeId}-region`}
            regions={options.regions}
            value={draft.regionId}
            onChange={(regionId) => change({ regionId })}
            onOpenRegions={openRegions}
            onReload={reloadOptions}
          />
        </div>
        <div className="fl">
          <label className="req" htmlFor={`${codeId}-phone`}>
            تلفن
          </label>
          <input id={`${codeId}-phone`} className="in" dir="ltr" inputMode="tel" aria-required value={draft.phone} onChange={(event) => change({ phone: event.target.value })} />
          <span role="status">{phoneMessage(draft.phone)}</span>
        </div>
        <div className="fl">
          <label htmlFor={`${codeId}-keeper`}>مسئول مرکز</label>
          <input id={`${codeId}-keeper`} className="in" maxLength={200} value={draft.keeperName} onChange={(event) => change({ keeperName: event.target.value })} />
        </div>
        <div className="fl">
          <label htmlFor={`${codeId}-postal`}>کد پستی</label>
          <input id={`${codeId}-postal`} className="in" dir="ltr" inputMode="numeric" value={draft.postalCode} onChange={(event) => change({ postalCode: event.target.value })} />
          <span role="status">{postalMessage(draft.postalCode)}</span>
        </div>
        <div className="fl full">
          <label className="req" htmlFor={`${codeId}-address`}>
            آدرس
          </label>
          <textarea id={`${codeId}-address`} className="in h-20 py-2" maxLength={1000} aria-required value={draft.address} onChange={(event) => change({ address: event.target.value })} />
        </div>
        {draft.status !== savedStatus && draft.status !== 'active' ? (
          <div className="fl full">
            <label className="req" htmlFor={`${codeId}-reason`}>
              دلیل تغییر وضعیت
            </label>
            <input id={`${codeId}-reason`} className="in" maxLength={500} aria-required value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
            {draft.status === 'suspended' ? <span className="note-line">مرکز معلق در سند جدید انتخاب نمی‌شود.</span> : null}
          </div>
        ) : null}
        {hasStock ? <p className="note-line full">تا وقتی موجودی صفر نشده، غیرفعال کردن ممکن نیست.</p> : null}
      </div>

      <section aria-label="انبار و جایگاه" className="mt-4 flex min-w-0 flex-col gap-2.5">
          <TabList<Sub>
            idBase={tabsId}
            label="انبار و جایگاه"
            small
            value={sub}
            onSelect={setSub}
            items={[
              { id: 'docks', label: 'جایگاه ارسال و دریافت', count: draft.docks.length },
              { id: 'stores', label: 'انبار', count: draft.warehouseIds.length },
              { id: 'pairs', label: 'جایگاه–انبار', count: draft.dockPairs.length },
            ]}
          />
          <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${sub}`} className="flex min-w-0 flex-col gap-2.5">
            <LockBar
              title={sub === 'docks' ? 'جایگاه ارسال و دریافت' : sub === 'stores' ? 'انبار' : 'جایگاه–انبار'}
              count={sub === 'docks' ? draft.docks.length : sub === 'stores' ? draft.warehouseIds.length : draft.dockPairs.length}
              locked={locked} disabled={false} onToggle={toggleLock} />
            {sub === 'docks' ? (
              <EditGrid
                readOnly={locked}
                label="جایگاه‌ها"
                noun="جایگاه"
                empty="جایگاهی ثبت نشده است."
                rows={draft.docks}
                onAdd={addDock}
                onRemove={removeDock}
                columns={[
                  { head: 'کد', width: 'w-[90px]', view: (dock) => fa(draft.docks.indexOf(dock) + 1), text: (dock) => fa(draft.docks.indexOf(dock) + 1) },
                  {
                    head: 'نام',
                    width: '',
                    view: (dock) => <b>{dock.name}</b>,
                    text: (dock) => dock.name,
                    problem: (dock) => dockProblem(draft, dock),
                    // A stored dock keeps its name, and so does one that a link already names.
                    edit: (dock) =>
                      dock.id === null && !(dock.name && draft.dockPairs.some((pair) => pair.dockName === dock.name)) ? (
                        <input className="in" aria-label="نام جایگاه" maxLength={100} value={dock.name} onChange={(event) => updateDock(dock, { name: event.target.value })} />
                      ) : undefined,
                  },
                  {
                    head: 'وضعیت',
                    width: 'w-[130px]',
                    view: (dock) => (dock.isActive ? 'فعال' : 'غیرفعال'),
                    text: (dock) => (dock.isActive ? 'فعال' : 'غیرفعال'),
                    edit: (dock) => (
                      <select
                        className="in"
                        aria-label="وضعیت جایگاه"
                        value={dock.isActive ? 'active' : 'inactive'}
                        onChange={(event) => updateDock(dock, event.target.value === 'active' ? { isActive: true } : { isActive: false, isDefault: false })}
                      >
                        <option value="active">فعال</option>
                        <option value="inactive">غیرفعال</option>
                      </select>
                    ),
                  },
                  {
                    head: 'پیش‌فرض',
                    width: 'w-[110px]',
                    view: (dock) => (dock.isDefault ? <span role="img" aria-label="پیش‌فرض"><Icon name="tick" size={16} stroke={2.5} /></span> : null),
                    edit: (dock) => (
                      <input
                        type="checkbox"
                        aria-label={`تعیین ${dock.name || 'جایگاه جدید'} به عنوان پیش‌فرض`}
                        disabled={!dock.isActive}
                        checked={dock.isDefault}
                        onChange={(event) => change({ docks: draft.docks.map((item) => ({ ...item, isDefault: item === dock && event.target.checked })) })}
                      />
                    ),
                  },
                ]}
              />
            ) : null}
            {sub === 'stores' ? (
              <>
                <span className="text-[11px] text-[#8595a5]">هر انبار فقط به یک مرکز وصل می‌شود. انبارِ دارای موجودی یا سند از مرکز جدا نمی‌شود.</span>
                <EditGrid
                  readOnly={locked}
                  label="انبارهای متصل"
                  noun="انبار"
                  empty="انباری ثبت نشده است."
                  rows={draft.warehouseIds}
                  onAdd={() => change({ warehouseIds: [...draft.warehouseIds, ''] })}
                  removeRefusal={(id) => (usedWarehouseIds.includes(id) ? 'موجودی یا سند دارد و جدا نمی‌شود' : null)}
                  onRemove={(id) =>
                    change({
                      warehouseIds: draft.warehouseIds.filter((item) => item !== id),
                      dockPairs: id ? draft.dockPairs.filter((pair) => pair.warehouseId !== id) : draft.dockPairs,
                    })
                  }
                  columns={[
                    {
                      head: 'کد',
                      width: 'w-[240px]',
                      view: (id) => <bdi dir="ltr">{fa(storeOf(id)?.code ?? '')}</bdi>,
                      text: (id) => fa(storeOf(id)?.code ?? ''),
                      problem: (id) => (id ? null : 'انبار الزامی است.'),
                      edit: (id) =>
                        id ? undefined : (
                          <select
                            className="in"
                            aria-label="انبار برای اتصال"
                            value=""
                            onChange={(event) => change({ warehouseIds: draft.warehouseIds.map((item) => (item === '' ? event.target.value : item)) })}
                          >
                            <option value="">انتخاب انبار…</option>
                            {options.warehouses
                              .filter((warehouse) => !draft.warehouseIds.includes(warehouse.id))
                              .map((warehouse) => {
                                const elsewhere = warehouse.storageCenterId !== null && warehouse.storageCenterId !== centerId;
                                const owner = options.centers.find((center) => center.id === warehouse.storageCenterId);
                                return (
                                  <option key={warehouse.id} value={warehouse.id} disabled={elsewhere}>
                                    {warehouse.code} — {warehouse.name}
                                    {elsewhere ? ` (وصل به ${owner?.name ?? 'مرکز دیگر'})` : ''}
                                  </option>
                                );
                              })}
                          </select>
                        ),
                    },
                    { head: 'نام', width: '', view: (id) => <b>{storeOf(id)?.name}</b>, text: (id) => storeOf(id)?.name ?? '' },
                  ]}
                />
                {canCreate ? (
                  <div className="flex flex-wrap gap-2">
                    <input className="in w-72" aria-label="عنوان انبار جدید" disabled={locked} placeholder="انبار در فهرست نیست؟ عنوان انبار جدید" maxLength={200} value={newStore} onChange={(event) => setNewStore(event.target.value)} />
                    <button
                      type="button"
                      className="btn"
                      disabled={locked || !newStore.trim()}
                      onClick={() => void createWarehouse(newStore).then((created) => (created ? setNewStore('') : undefined))}
                    >
                      تعریف انبار
                    </button>
                  </div>
                ) : null}
              </>
            ) : null}
            {sub === 'pairs' ? (
              <EditGrid
                readOnly={locked}
                label="اتصال جایگاه و انبار"
                noun="اتصال"
                empty="برای اتصال، اول انبار و جایگاه ثبت کنید."
                rows={draft.dockPairs}
                onAdd={() => change({ dockPairs: [...draft.dockPairs, { warehouseId: '', dockName: '' }] })}
                onRemove={(pair) => change({ dockPairs: draft.dockPairs.filter((item) => item !== pair) })}
                columns={[
                  {
                    head: 'انبار',
                    width: '',
                    view: (pair) => <b>{storeOf(pair.warehouseId)?.name}</b>,
                    text: (pair) => storeOf(pair.warehouseId)?.name ?? '',
                    problem: (pair) => (pair.warehouseId ? null : 'انبار الزامی است.'),
                    edit: (pair) => (
                      <select className="in" aria-label="انبار" value={pair.warehouseId} onChange={(event) => updatePair(pair, { warehouseId: event.target.value })}>
                        <option value="">انتخاب انبار…</option>
                        {draft.warehouseIds.filter(Boolean).map((id) => (
                          <option key={id} value={id}>
                            {storeOf(id)?.name}
                          </option>
                        ))}
                      </select>
                    ),
                  },
                  {
                    head: 'جایگاه ارسال و دریافت',
                    width: '',
                    view: (pair) => pair.dockName,
                    text: (pair) => pair.dockName,
                    problem: (pair) => (pair.dockName ? pairProblem(draft, pair) : 'جایگاه الزامی است.'),
                    edit: (pair) => (
                      <select className="in" aria-label="جایگاه" value={pair.dockName} onChange={(event) => updatePair(pair, { dockName: event.target.value })}>
                        <option value="">انتخاب جایگاه…</option>
                        {draft.docks
                          .filter((dock) => dock.name)
                          .map((dock) => (
                            <option key={dock.key} value={dock.name}>
                              {dock.name}
                            </option>
                          ))}
                      </select>
                    ),
                  },
                ]}
              />
            ) : null}
          </div>
      </section>
    </div>
  );
}
