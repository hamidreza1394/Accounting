import { formatDateTime } from '@/lib/format';
import { dateToIso } from '@/components/ui/JalaliDateField';
import { statusLabel } from '../storage/api';
import { faCode } from '../taxid/text';
import { goodsTypes, groupPathText, reserveLevels, valuations, type Goods, type GoodsData, type GroupData, type Lookup, saleStopped } from './api';

const named = (list: readonly (readonly [string, string])[], key: string) => list.find(([id]) => id === key)?.[1] ?? '';
const titled = (list: readonly { id: string; title: string }[], id: string) => list.find((item) => item.id === id)?.title ?? '';

/** The words a list row and a printed row show for one item. */
export function goodsCells(item: Goods, data: GoodsData, groups: GroupData, lookups: readonly Lookup[]) {
  return {
    code: faCode(item.code),
    name: item.title,
    group: groupPathText(groups.groups, item.groupId),
    latin: item.latinTitle,
    unit: titled(data.units, item.unitId),
    kind: item.kind === 'service' ? 'خدمت' : 'کالا',
    types: goodsTypes.filter(([key]) => item[key]).map(([, label]) => label).join('، '),
    nature: titled(lookups, item.natureId),
    valuation: named(valuations, item.valuation),
    reserve: named(reserveLevels, item.reserveLevel),
    tax: titled(data.taxIds, item.taxId),
    technical: item.technicalNumber,
    external: item.externalCode,
    status: statusLabel[item.status],
    stop: saleStopped(item.stock.saleStop, dateToIso(new Date())) ? 'متوقف' : '',
    mod: formatDateTime(item.updatedAtUtc),
  };
}
