export type WarehouseTabId = 'main' | 'items' | 'log' | 'audit' | 'chat' | 'notes' | 'links' | 'proc';

let wanted: { warehouseId: string; tab: WarehouseTabId } | null = null;

/** The list opens a form on one of its tabs («کالاها و جانمایی», «سوابق تغییرات»). */
export function requestFormTab(warehouseId: string, tab: WarehouseTabId): void {
  wanted = { warehouseId, tab };
}

export function takeFormTab(warehouseId: string | null): WarehouseTabId {
  if (!wanted || wanted.warehouseId !== warehouseId) return 'main';
  const { tab } = wanted;
  wanted = null;
  return tab;
}
