import { useEffect, useState } from 'react';

export type WarehouseTabId = 'main' | 'items' | 'log' | 'audit' | 'chat' | 'notes' | 'files' | 'links' | 'proc';

let wanted: { warehouseId: string; tab: WarehouseTabId } | null = null;
const listeners = new Set<() => void>();

/** The list opens a form on one of its tabs («کالاها و جانمایی», «سوابق تغییرات»), also a form that is already open. */
export function requestFormTab(warehouseId: string, tab: WarehouseTabId): void {
  wanted = { warehouseId, tab };
  listeners.forEach((listener) => listener());
}

/** The tab of one warehouse form; a request is used once. */
export function useFormTab(warehouseId: string | null) {
  const [tab, setTab] = useState<WarehouseTabId>('main');
  useEffect(() => {
    const take = () => {
      if (!wanted || wanted.warehouseId !== warehouseId) return;
      setTab(wanted.tab);
      wanted = null;
    };
    take();
    listeners.add(take);
    return () => {
      listeners.delete(take);
    };
  }, [warehouseId]);
  return [tab, setTab] as const;
}
