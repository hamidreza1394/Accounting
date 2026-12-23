import { lazy, useContext } from 'react';
import { AppRouteDataContext } from '@/components/AppRoutes';
import { can } from '@/lib/permissions';
import type { Route } from '@/lib/router';
import { inventoryRouteTitle } from './routeCopy';

const LazyInventorySettingsPage = lazy(() =>
  import('./pages/InventorySettingsPage').then((module) => ({ default: module.InventorySettingsPage })),
);

/** Keyed by company and fiscal period, so settings of one context are never shown under another. */
function InventorySettingsRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  return (
    <LazyInventorySettingsPage
      key={`${data.context.company.id}:${data.context.fiscalPeriod.id}`}
      periodId={data.context.fiscalPeriod.id}
      companyName={data.context.company.name}
      canCreate={can(data.access, 'inventory.settings.create', data.context.company.id)}
      canEdit={can(data.access, 'inventory.settings.edit', data.context.company.id)}
      onUnauthenticated={data.onUnauthenticated}
    />
  );
}

export const inventoryRoutes: readonly Route[] = [
  { path: '/inventory/settings', element: InventorySettingsRoute, title: inventoryRouteTitle, permission: 'inventory.settings.view' },
];
