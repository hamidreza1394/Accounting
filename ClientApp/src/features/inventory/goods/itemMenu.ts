import type { IconName } from '../storage/icons';
import { dateToIso } from '@/components/ui/JalaliDateField';
import { saleStopped, type Goods } from './api';

/** The tabs of the goods form that a menu may open directly. */
export const goodsLinkTabs = ['relations', 'audit', 'files'] as const;
export type GoodsLinkTab = (typeof goodsLinkTabs)[number];

const links: readonly [GoodsLinkTab, string, IconName][] = [
  ['relations', 'ارتباط‌ها', 'link'],
  ['audit', 'تاریخچه و سوابق', 'clock'],
  ['files', 'پیوست‌ها', 'clip'],
];

/** The menu entries of one item beyond the ordinary ones; `stop` is offered only where it can change something. */
export function goodsMenuExtras(item: Goods, openTab: (tab: GoodsLinkTab) => void, stop: (() => void) | null) {
  const stopped = saleStopped(item.stock.saleStop, dateToIso(new Date()));
  return [
    ...links.map(([tab, label, icon]) => ({ label, icon, run: () => openTab(tab) })),
    ...(stop && (item.canSell || item.stock.saleStop?.on)
      ? [{ label: stopped ? 'رفع توقف فروش…' : 'توقف فروش…', icon: (stopped ? 'check' : 'pause') as IconName, run: stop }]
      : []),
  ];
}
