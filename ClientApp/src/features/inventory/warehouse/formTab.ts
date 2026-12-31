import { useEffect, useState } from 'react';

export type WarehouseTabId = 'main' | 'items' | 'log' | 'audit' | 'chat' | 'notes' | 'files' | 'links' | 'proc' | 'goods';

let wanted: { warehouseId: string; tab: WarehouseTabId } | null = null;

/**
 * The list opens a form on one of its tabs («کالاها و جانمایی», «سوابق تغییرات»). Such a command always opens a new
 * workspace tab, so only the form that mounts next takes the request; a form already open keeps its own tab.
 */
export function requestFormTab(warehouseId: string, tab: WarehouseTabId): void {
  wanted = { warehouseId, tab };
}

/** The tab of one warehouse form; a request is used once. */
export function useFormTab(warehouseId: string | null) {
  const [tab, setTab] = useState<WarehouseTabId>('main');
  useEffect(() => {
    if (!wanted || wanted.warehouseId !== warehouseId) return;
    setTab(wanted.tab);
    wanted = null;
  }, [warehouseId]);
  return [tab, setTab] as const;
}
