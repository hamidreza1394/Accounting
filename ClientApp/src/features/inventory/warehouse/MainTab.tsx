import { useId, useState } from 'react';
import { JalaliDateField } from '@/components/ui/JalaliDateField';
import { latinDigits, fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { SpriteIcon } from '../storage/RegionCombo';
import type { NegativeStock, StockControl, WarehouseDraft, WarehouseOptions } from './api';
import { negativeStockLabel } from './print';

export type MainTabProps = {
  draft: WarehouseDraft;
  options: WarehouseOptions;
  change: (patch: Partial<WarehouseDraft>) => void;
  isNew: boolean;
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

export function MainTab({ draft, options, change, isNew, canDeactivate, canAddType, addType }: MainTabProps) {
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
    <div className="fgrid">
      <div className="fl">
        <label className="req" htmlFor={`${id}-code`}>
          کد
        </label>
        <div className="flex min-w-0 gap-1.5">
          <input
            id={`${id}-code`}
            className="in flex-1"
            dir="ltr"
            inputMode="numeric"
            aria-required
            title={`عدد، ${fa(options.codeLength)} رقم طبق تنظیمات`}
            maxLength={options.codeLength}
            value={draft.code}
            onChange={(event) => change({ code: latinDigits(event.target.value).replace(/\D/g, '') })}
          />
          <button type="button" className="btn" title="کد پیشنهادی" aria-label="کد پیشنهادی" disabled={!isNew || !options.nextCode} onClick={() => change({ code: options.nextCode ?? '' })}>
            <SpriteIcon id="reload" />
          </button>
        </div>
      </div>
      <div className="fl">
        <label className="req" htmlFor={`${id}-name`}>
          عنوان انبار
        </label>
        <input id={`${id}-name`} className="in" maxLength={200} aria-required value={draft.name} onChange={(event) => change({ name: event.target.value })} />
      </div>
      <div className="fl">
        <label className="req" htmlFor={`${id}-center`}>
          مرکز نگهداری کالا
        </label>
        <select id={`${id}-center`} className="in" aria-required title="فقط مراکز فعال" value={draft.storageCenterId ?? ''} onChange={(event) => change({ storageCenterId: event.target.value || null })}>
          <option value="">انتخاب کنید…</option>
          {centers.map((center) => (
            <option key={center.id} value={center.id}>
              {center.name}
            </option>
          ))}
        </select>
      </div>
      <div className="fl">
        <label className="req" htmlFor={`${id}-type`}>
          نوع انبار
        </label>
        <div className="flex min-w-0 gap-1.5">
          <select
            id={`${id}-type`}
            className="in flex-1"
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
          <div className="col-start-2 flex min-w-0 gap-1.5">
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
      <div className="fl">
        <label htmlFor={`${id}-keeper`}>سرپرست انبار</label>
        <select id={`${id}-keeper`} className="in" disabled title="پس از تعریف اشخاص فعال می‌شود">
          <option>—</option>
        </select>
      </div>
      <div className="fl">
        <label htmlFor={`${id}-start`}>شروع بهره‌برداری</label>
        <JalaliDateField id={`${id}-start`} value={draft.startDate} onChange={(startDate) => change({ startDate })} />
      </div>
      <div className="fl">
        <label htmlFor={`${id}-gln`}>GLN</label>
        <input id={`${id}-gln`} className="in" dir="ltr" inputMode="numeric" maxLength={13} title="۱۳ رقم با رقم کنترل" value={draft.gln} onChange={(event) => change({ gln: latinDigits(event.target.value).replace(/\D/g, '') })} />
      </div>
      <div className="fl">
        <label htmlFor={`${id}-external`}>کد بیرونی</label>
        <input id={`${id}-external`} className="in" dir="ltr" maxLength={50} value={draft.externalCode} onChange={(event) => change({ externalCode: event.target.value })} />
      </div>
      <div className="fl">
        <label htmlFor={`${id}-negative`}>موجودی منفی</label>
        <select id={`${id}-negative`} className="in" disabled={draft.stockControl === 'none'} value={draft.negativeStock} onChange={(event) => change({ negativeStock: event.target.value as NegativeStock })}>
          {Object.entries(negativeStockLabel).map(([value, label]) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </select>
      </div>
      <div className="fl">
        <span className="text-[12.5px] font-semibold">کنترل موجودی</span>
        <div className="seg" role="group" aria-label="کنترل موجودی">
          {stockControls.map(([value, label]) => (
            <button key={value} type="button" aria-pressed={draft.stockControl === value} onClick={() => change({ stockControl: value })}>
              {label}
            </button>
          ))}
        </div>
      </div>
      <label className="flex min-h-[38px] items-center gap-2 text-[12.5px] font-semibold">
        <input type="checkbox" checked={draft.sellable} onChange={(event) => change({ sellable: event.target.checked })} />
        موجودی قابل فروش
      </label>
      {draft.status !== 'active' ? (
        <div className="fl full">
          <label className="req" htmlFor={`${id}-reason`}>
            دلیل تغییر وضعیت
          </label>
          <input id={`${id}-reason`} className="in" maxLength={500} aria-required disabled={!canDeactivate} value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
        </div>
      ) : null}
    </div>
  );
}
