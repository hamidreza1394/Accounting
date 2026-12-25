import { useId, useState } from 'react';
import type { CenterDraft, CenterOptions, Dock, DockPair } from './api';
import { dockProblem, fa, latinDigits, nextCode, pairProblem, phoneMessage, postalMessage, statusChoices } from './formModel';
import { EditGrid } from './EditGrid';
import { Section, TabList } from './formParts';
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
  const { draft, options, centerId, savedStatus, codeLocked, usedWarehouseIds, canDeactivate, canCreate, change, createWarehouse } = props;
  const [sub, setSub] = useState<Sub>('docks');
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
              { id: 'stores', label: 'انبار', count: draft.warehouseIds.length },
              { id: 'pairs', label: 'جایگاه–انبار', count: draft.dockPairs.length },
            ]}
          />
          <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${sub}`} className="flex min-w-0 flex-col gap-2.5">
            {sub === 'docks' ? (
              <EditGrid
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
              <EditGrid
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
        </div>
      </Section>
    </div>
  );
}
