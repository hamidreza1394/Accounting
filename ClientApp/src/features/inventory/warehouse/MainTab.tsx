import { useId, useState, type ReactNode } from 'react';
import { JalaliDateField } from '@/components/ui/JalaliDateField';
import { statusLabel } from '../storage/api';
import { latinDigits, fa, statusChoices } from '../storage/formModel';
import { Icon, type IconName } from '../storage/icons';
import type { NegativeStock, StockControl, WarehouseDraft, WarehouseOptions } from './api';
import { negativeStockLabel } from './print';

export type MainTabProps = {
  draft: WarehouseDraft;
  options: WarehouseOptions;
  change: (patch: Partial<WarehouseDraft>) => void;
  isNew: boolean;
  savedStatus: WarehouseDraft['status'];
  canDeactivate: boolean;
  canAddType: boolean;
  addType: (name: string) => Promise<boolean>;
};

const stockControls: [StockControl, string][] = [
  ['follow', 'پیروی از تنظیمات'],
  ['controlled', 'کنترل شود'],
  ['none', 'بدون کنترل'],
];
/** Goods of these types are normally not sold from where they lie. */
const notSellable = ['waste', 'returns', 'consignment', 'quarantine'];

function Card({ title, icon, wide, children }: { title: string; icon: IconName; wide?: boolean; children: ReactNode }) {
  return (
    <section className={wide ? 'panel md:col-span-2' : 'panel'}>
      <h2 className="flex items-center gap-2 border-b border-[var(--sc-soft)] px-4 py-2.5 text-[13.5px] font-bold">
        <span className="text-[var(--sc-teal)]">
          <Icon name={icon} size={17} />
        </span>
        {title}
      </h2>
      <div className="px-4 py-3.5">{children}</div>
    </section>
  );
}

export function MainTab({ draft, options, change, isNew, savedStatus, canDeactivate, canAddType, addType }: MainTabProps) {
  // Workspace tabs keep every open form mounted, so the ids belong to this one.
  const id = useId();
  const [typeOpen, setTypeOpen] = useState(false);
  const [typeName, setTypeName] = useState('');
  const createType = () => {
    if (!typeName.trim()) return;
    void addType(typeName.trim()).then((created) => {
      if (!created) return;
      setTypeName('');
      setTypeOpen(false);
    });
  };
  const centers = options.centers.filter((center) => center.status === 'active' || center.id === draft.storageCenterId);

  return (
    <div className="grid grid-cols-1 gap-3.5 md:grid-cols-2">
      <Card title="مشخصات انبار" icon="warehouse">
        <div className="g12">
          <label className="l md:col-span-8">
            عنوان انبار *
            <input className="in" maxLength={200} aria-required value={draft.name} onChange={(event) => change({ name: event.target.value })} />
          </label>
          <div className="l md:col-span-4">
            <label htmlFor={`${id}-code`}>کد *</label>
            <div className="flex gap-1">
              <input
                id={`${id}-code`}
                className="in"
                dir="ltr"
                inputMode="numeric"
                aria-required
                maxLength={options.codeLength}
                value={draft.code}
                onChange={(event) => change({ code: latinDigits(event.target.value).replace(/\D/g, '') })}
              />
              <button type="button" className="btn" title="کد خودکار" aria-label="کد خودکار" disabled={!isNew || !options.nextCode} onClick={() => change({ code: options.nextCode ?? '' })}>
                <Icon name="reload" />
              </button>
            </div>
            <span className="text-[11px] font-normal text-[var(--sc-muted)]">عدد، {fa(options.codeLength)} رقم طبق تنظیمات</span>
          </div>
          <div className="l md:col-span-6">
            <label htmlFor={`${id}-type`}>نوع انبار *</label>
            <div className="flex gap-1">
              <select
                id={`${id}-type`}
                className="in"
                value={draft.type}
                onChange={(event) => {
                  const type = event.target.value;
                  change({
                    type,
                    // Only a new warehouse takes the usual policy of its type; a stored one keeps what was decided.
                    ...(isNew ? { sellable: !notSellable.includes(type), stockControl: type === 'service' ? 'none' : 'follow' } : {}),
                  });
                }}
              >
                {options.types.map((type) => (
                  <option key={type.key} value={type.key}>
                    {type.title}
                  </option>
                ))}
              </select>
              <button type="button" className="btn" title="تعریف نوع انبار" aria-label="تعریف نوع انبار" aria-expanded={typeOpen} disabled={!canAddType} onClick={() => setTypeOpen((open) => !open)}>
                <Icon name="plus" />
              </button>
            </div>
            {typeOpen ? (
              <div className="flex gap-1">
                <input
                  className="in"
                  aria-label="عنوان نوع انبار"
                  placeholder="عنوان"
                  maxLength={100}
                  value={typeName}
                  onChange={(event) => setTypeName(event.target.value)}
                  onKeyDown={(event) => {
                    if (event.key === 'Enter') createType();
                  }}
                />
                <button type="button" className="btn" aria-label="ثبت نوع" onClick={createType}>
                  <Icon name="check" />
                </button>
              </div>
            ) : null}
          </div>
          <div className="l md:col-span-6">
            وضعیت
            <div className="seg" role="group" aria-label="وضعیت">
              {statusChoices.map((choice) => (
                <button
                  key={choice.value}
                  type="button"
                  aria-pressed={draft.status === choice.value}
                  disabled={!canDeactivate && choice.value !== savedStatus}
                  onClick={() => change({ status: choice.value, ...(choice.value === 'active' ? { statusReason: '' } : {}) })}
                >
                  <Icon name={choice.icon} size={14} />
                  {statusLabel[choice.value]}
                </button>
              ))}
            </div>
          </div>
          {draft.status !== 'active' ? (
            <label className="l md:col-span-12">
              دلیل تغییر وضعیت *
              <input className="in" maxLength={500} aria-required disabled={!canDeactivate} value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
            </label>
          ) : null}
          <label className="l md:col-span-12">
            مرکز نگهداری کالا *
            <select className="in" aria-required value={draft.storageCenterId ?? ''} onChange={(event) => change({ storageCenterId: event.target.value || null })}>
              <option value="">انتخاب کنید…</option>
              {centers.map((center) => (
                <option key={center.id} value={center.id}>
                  {center.name}
                </option>
              ))}
            </select>
            <span className="text-[11px] font-normal text-[var(--sc-muted)]">فقط مراکز فعال</span>
          </label>
        </div>
      </Card>

      <Card title="مسئول و شناسه‌ها" icon="info">
        <div className="g12">
          <label className="l md:col-span-12">
            سرپرست انبار
            <select className="in" disabled>
              <option>پس از تعریف اشخاص فعال می‌شود</option>
            </select>
          </label>
          <label className="l md:col-span-6">
            GLN
            <input className="in" dir="ltr" inputMode="numeric" maxLength={13} value={draft.gln} onChange={(event) => change({ gln: latinDigits(event.target.value).replace(/\D/g, '') })} />
            <span className="text-[11px] font-normal text-[var(--sc-muted)]">۱۳ رقم با رقم کنترل</span>
          </label>
          <label className="l md:col-span-6">
            کد در سیستم بیرونی
            <input className="in" dir="ltr" maxLength={50} value={draft.externalCode} onChange={(event) => change({ externalCode: event.target.value })} />
            <span className="text-[11px] font-normal text-[var(--sc-muted)]">مانند فراپیام</span>
          </label>
          <div className="l md:col-span-6">
            <label htmlFor={`${id}-start`}>تاریخ شروع بهره‌برداری</label>
            <JalaliDateField id={`${id}-start`} value={draft.startDate} onChange={(startDate) => change({ startDate })} />
            <span className="text-[11px] font-normal text-[var(--sc-muted)]">پیش از آن سند ثبت نمی‌شود</span>
          </div>
        </div>
      </Card>

      <Card title="سیاست موجودی و فروش" icon="gear" wide>
        <div className="g12">
          <div className="l md:col-span-5">
            کنترل موجودی
            <div className="seg" role="group" aria-label="کنترل موجودی">
              {stockControls.map(([value, label]) => (
                <button key={value} type="button" aria-pressed={draft.stockControl === value} onClick={() => change({ stockControl: value })}>
                  {label}
                </button>
              ))}
            </div>
          </div>
          <label className="l md:col-span-4">
            اگر موجودی منفی شود
            <select className="in" disabled={draft.stockControl === 'none'} value={draft.negativeStock} onChange={(event) => change({ negativeStock: event.target.value as NegativeStock })}>
              {Object.entries(negativeStockLabel).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </label>
          <label className="flex items-center gap-2 self-end pb-2 md:col-span-3">
            <input type="checkbox" checked={draft.sellable} onChange={(event) => change({ sellable: event.target.checked })} />
            موجودی قابل فروش
          </label>
          <div className="rounded-lg bg-[#fff6df] px-3 py-1.5 text-xs text-[var(--sc-warn)] md:col-span-12">
            {draft.stockControl === 'none'
              ? 'در این انبار موجودی کنترل نمی‌شود و ثبت خروج هیچ‌وقت متوقف نمی‌شود.'
              : 'تنظیم اختصاصی هر کالا بر انبار، و انبار بر تنظیمات مقدم است. اعمال این سیاست با فرم‌های رسید و حواله فعال می‌شود.'}
          </div>
        </div>
      </Card>
    </div>
  );
}
