import { groupChain, type Goods, type GoodsGroup } from './api';

export type BranchGap = 'nolast' | 'nogood';

export const gapText: Record<BranchGap, string> = { nolast: 'لایهٔ آخر مشخص نیست', nogood: 'کالایی تعریف نشده' };

/** The active ends of the tree that give no item to the document forms. */
export function gapBranches(groups: readonly GoodsGroup[], items: readonly Pick<Goods, 'groupId'>[], layers: number) {
  const parents = new Set(groups.map((group) => group.parentId));
  const used = new Set(items.map((item) => item.groupId));
  return groups
    .filter((group) => !parents.has(group.id) && !used.has(group.id) && groupChain(groups, group.id).every((entry) => entry.isActive))
    .map((group) => ({ group, gap: (group.isLastLayer || group.level >= layers ? 'nogood' : 'nolast') as BranchGap }));
}

/** What a saved item still lacks; a picture is not judged here, because files are not part of the item. */
export function goodsGaps(item: Goods): string[] {
  const rules: [boolean, string][] = [
    [item.stock.barcodes.length === 0, 'بارکد ندارد'],
    [item.canSell && !item.taxId && !item.stock.combinationTaxes?.rows.length, 'شناسه مالیاتی ندارد'],
    [!item.isNonStock && item.kind !== 'service' && item.stock.warehouses.length === 0, 'به انباری وصل نیست'],
  ];
  return rules.filter(([lacks]) => lacks).map(([, text]) => text);
}
