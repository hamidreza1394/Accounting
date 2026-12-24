import { lazy, useContext } from 'react';
import { AppRouteDataContext } from '@/components/AppRoutes';
import { can } from '@/lib/permissions';
import { useParams, type Route } from '@/lib/router';
import { centersPrint } from './storage/centersPrint';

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

const LazyStorageCentersPage = lazy(() =>
  import('./storage/StorageCentersPage').then((module) => ({ default: module.StorageCentersPage })),
);
const LazyStorageCenterForm = lazy(() =>
  import('./storage/StorageCenterForm').then((module) => ({ default: module.StorageCenterForm })),
);
const LazyPrintDesigner = lazy(() => import('./storage/PrintDesigner').then((module) => ({ default: module.PrintDesigner })));
const LazyRegionsPage = lazy(() => import('./storage/RegionsPage').then((module) => ({ default: module.RegionsPage })));

function useStorageRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    canCreate: can(data.access, 'inventory.storage-centers.create', companyId),
    canEdit: can(data.access, 'inventory.storage-centers.edit', companyId),
    canDeactivate: can(data.access, 'inventory.storage-centers.deactivate', companyId),
    canDelete: can(data.access, 'inventory.storage-centers.delete', companyId),
    onUnauthenticated: data.onUnauthenticated,
  };
}

function StorageCentersRoute() {
  const route = useStorageRoute();
  const { contextKey, ...props } = route;
  return <LazyStorageCentersPage key={contextKey} storageKey={`farano.storageCenters:${contextKey.split(':')[0]}`} {...props} />;
}

function NewStorageCenterRoute() {
  const { contextKey, ...props } = useStorageRoute();
  return <LazyStorageCenterForm key={contextKey} centerId={null} {...props} />;
}

function StorageCenterRoute() {
  const { contextKey, ...props } = useStorageRoute();
  const centerId = useParams()['centerId'] ?? '';
  return <LazyStorageCenterForm key={`${contextKey}:${centerId}`} centerId={centerId} {...props} />;
}

function PrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useStorageRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={centersPrint}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      storageKey={`farano.storageCenters:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function RegionsRoute() {
  const { contextKey, ...props } = useStorageRoute();
  return <LazyRegionsPage key={contextKey} {...props} />;
}

export const inventoryRoutes: readonly Route[] = [
  { path: '/inventory/storage-centers', element: StorageCentersRoute, title: 'مراکز نگهداری کالا', permission: 'inventory.storage-centers.view' },
  { path: '/inventory/storage-centers/new', element: NewStorageCenterRoute, title: 'مرکز نگهداری جدید', permission: 'inventory.storage-centers.create' },
  { path: '/inventory/storage-centers/print', element: PrintRoute, title: 'طراحی چاپ مراکز', permission: 'inventory.storage-centers.view' },
  { path: '/inventory/storage-centers/:centerId', element: StorageCenterRoute, title: 'مرکز نگهداری', permission: 'inventory.storage-centers.view' },
  { path: '/inventory/regions', element: RegionsRoute, title: 'بخش‌های انبار', permission: 'inventory.storage-centers.view' },
  { path: '/inventory/settings', element: InventorySettingsRoute, title: 'تنظیمات انبار، کالا و ویژگی', permission: 'inventory.settings.view' },
];
