import { lazy, useContext } from 'react';
import { AppRouteDataContext } from '@/components/AppRoutes';
import { can } from '@/lib/permissions';
import { useLocation, useParams, type Route } from '@/lib/router';
import { centersPrint } from './storage/centersPrint';
import { scopePrintRequests } from '../print/printModel';
import { warehousesPrint } from './warehouse/print';
import { unitsPrint } from './unit/print';
import { taxIdsPrint } from './taxid/print';
import { goodsPrint } from './goods/print';
import { currenciesPrint, relationsPrint } from './goods/reportPrint';
import { attributesPrint } from './attribute/print';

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
const LazyWarehousesPage = lazy(() => import('./warehouse/WarehousesPage').then((module) => ({ default: module.WarehousesPage })));
const LazyWarehouseForm = lazy(() => import('./warehouse/WarehouseForm').then((module) => ({ default: module.WarehouseForm })));
const LazyUnitsPage = lazy(() => import('./unit/UnitsPage').then((module) => ({ default: module.UnitsPage })));
const LazyUnitForm = lazy(() => import('./unit/UnitForm').then((module) => ({ default: module.UnitForm })));
const LazyTaxIdsPage = lazy(() => import('./taxid/TaxIdsPage').then((module) => ({ default: module.TaxIdsPage })));
const LazyTaxIdForm = lazy(() => import('./taxid/TaxIdForm').then((module) => ({ default: module.TaxIdForm })));
const LazyGoodsPage = lazy(() => import('./goods/GoodsPage').then((module) => ({ default: module.GoodsPage })));
const LazyTaxIdImportPage = lazy(() => import('./taxid/TaxIdImportPage').then((module) => ({ default: module.TaxIdImportPage })));
const LazyGoodsImportPage = lazy(() => import('./goods/GoodsImportPage').then((module) => ({ default: module.GoodsImportPage })));
const LazyGoodsForm = lazy(() => import('./goods/GoodsForm').then((module) => ({ default: module.GoodsForm })));
const LazyGoodsTreePage = lazy(() => import('./goods/GoodsTreePage').then((module) => ({ default: module.GoodsTreePage })));
const LazyAttributesPage = lazy(() => import('./attribute/AttributesPage').then((module) => ({ default: module.AttributesPage })));
const LazyAttributeForm = lazy(() => import('./attribute/AttributeForm').then((module) => ({ default: module.AttributeForm })));
const LazyAttributeTreePage = lazy(() => import('./attribute/AttributeTreePage').then((module) => ({ default: module.AttributeTreePage })));
const LazyPrintDesigner = lazy(() => import('../print/PrintDesigner').then((module) => ({ default: module.PrintDesigner })));
const LazyRegionsPage = lazy(() => import('./storage/RegionsPage').then((module) => ({ default: module.RegionsPage })));

function useGoodsRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    canCreate: can(data.access, 'inventory.goods.create', companyId),
    canEdit: can(data.access, 'inventory.goods.edit', companyId),
    canDeactivate: can(data.access, 'inventory.goods.deactivate', companyId),
    canDelete: can(data.access, 'inventory.goods.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function GoodsRoute() {
  const { contextKey, ...props } = useGoodsRoute();
  return <LazyGoodsPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.goods:${contextKey.split(':')[0]}`} {...props} />;
}

function NewGoodsRoute() {
  const { contextKey, ...props } = useGoodsRoute();
  return <LazyGoodsForm key={`${contextKey}:${useLocation().search}`} goodsId={null} {...props} />;
}

function GoodsItemRoute() {
  const { contextKey, ...props } = useGoodsRoute();
  const goodsId = useParams()['goodsId'] ?? '';
  return <LazyGoodsForm key={`${contextKey}:${goodsId}`} goodsId={goodsId} {...props} />;
}

function GoodsImportRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, canCreate, onUnauthenticated } = useGoodsRoute();
  return (
    <LazyGoodsImportPage
      key={contextKey}
      periodId={data!.context.fiscalPeriod.id}
      canCreate={canCreate}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function GoodsTreeRoute() {
  const { contextKey, ...props } = useGoodsRoute();
  return <LazyGoodsTreePage key={contextKey} {...props} />;
}

function useStorageRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    periodId: data.context.fiscalPeriod.id,
    canCreate: can(data.access, 'inventory.storage-centers.create', companyId),
    canEdit: can(data.access, 'inventory.storage-centers.edit', companyId),
    canDeactivate: can(data.access, 'inventory.storage-centers.deactivate', companyId),
    canDelete: can(data.access, 'inventory.storage-centers.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function useWarehouseRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    periodId: data.context.fiscalPeriod.id,
    canCreate: can(data.access, 'inventory.warehouses.create', companyId),
    canEdit: can(data.access, 'inventory.warehouses.edit', companyId),
    canDeactivate: can(data.access, 'inventory.warehouses.deactivate', companyId),
    canDelete: can(data.access, 'inventory.warehouses.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function useUnitRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    canCreate: can(data.access, 'inventory.units.create', companyId),
    canEdit: can(data.access, 'inventory.units.edit', companyId),
    canDeactivate: can(data.access, 'inventory.units.deactivate', companyId),
    canDelete: can(data.access, 'inventory.units.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function UnitsRoute() {
  const { contextKey, ...props } = useUnitRoute();
  return <LazyUnitsPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.units:${contextKey.split(':')[0]}`} {...props} />;
}

function NewUnitRoute() {
  const { contextKey, ...props } = useUnitRoute();
  return <LazyUnitForm key={contextKey} unitId={null} {...props} />;
}

function UnitRoute() {
  const { contextKey, ...props } = useUnitRoute();
  const unitId = useParams()['unitId'] ?? '';
  return <LazyUnitForm key={`${contextKey}:${unitId}`} unitId={unitId} {...props} />;
}

function UnitPrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useUnitRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={unitsPrint}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.units.edit', data!.context.company.id)}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      storageKey={`farano.units:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function useTaxIdRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    canCreate: can(data.access, 'inventory.tax-ids.create', companyId),
    canEdit: can(data.access, 'inventory.tax-ids.edit', companyId),
    canDeactivate: can(data.access, 'inventory.tax-ids.deactivate', companyId),
    canDelete: can(data.access, 'inventory.tax-ids.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function useAttributeRoute() {
  const data = useContext(AppRouteDataContext);
  if (!data) throw new Error('AppRouteDataContext is missing above the inventory routes.');
  const companyId = data.context.company.id;
  scopePrintRequests(`${companyId}:${data.context.fiscalPeriod.id}`);
  return {
    contextKey: `${companyId}:${data.context.fiscalPeriod.id}`,
    canCreate: can(data.access, 'inventory.attributes.create', companyId),
    canEdit: can(data.access, 'inventory.attributes.edit', companyId),
    canDeactivate: can(data.access, 'inventory.attributes.deactivate', companyId),
    canDelete: can(data.access, 'inventory.attributes.delete', companyId),
    userName: data.session.username,
    onUnauthenticated: data.onUnauthenticated,
  };
}

function AttributesRoute() {
  const { contextKey, ...props } = useAttributeRoute();
  return <LazyAttributesPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.attributes:${contextKey.split(':')[0]}`} {...props} />;
}

function AttributeTreeRoute() {
  const { contextKey, canCreate, onUnauthenticated } = useAttributeRoute();
  return <LazyAttributeTreePage key={contextKey} canCreate={canCreate} onUnauthenticated={onUnauthenticated} />;
}

function NewAttributeRoute() {
  const { contextKey, ...props } = useAttributeRoute();
  const { search } = useLocation();
  return <LazyAttributeForm key={`${contextKey}:${search}`} valueId={null} {...props} />;
}

function AttributeRoute() {
  const { contextKey, ...props } = useAttributeRoute();
  const valueId = useParams()['valueId'] ?? '';
  return <LazyAttributeForm key={`${contextKey}:${valueId}`} valueId={valueId} {...props} />;
}

function AttributePrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useAttributeRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={attributesPrint}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.attributes.edit', data!.context.company.id)}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      storageKey={`farano.attributes:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function TaxIdsRoute() {
  const { contextKey, ...props } = useTaxIdRoute();
  return <LazyTaxIdsPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.taxIds:${contextKey.split(':')[0]}`} {...props} />;
}

function NewTaxIdRoute() {
  const { contextKey, ...props } = useTaxIdRoute();
  return <LazyTaxIdForm key={contextKey} taxId={null} {...props} />;
}

function TaxIdRoute() {
  const { contextKey, ...props } = useTaxIdRoute();
  const taxId = useParams()['taxId'] ?? '';
  return <LazyTaxIdForm key={`${contextKey}:${taxId}`} taxId={taxId} {...props} />;
}

function TaxIdImportRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, canCreate, onUnauthenticated } = useTaxIdRoute();
  return (
    <LazyTaxIdImportPage key={contextKey} periodId={data!.context.fiscalPeriod.id} canCreate={canCreate} onUnauthenticated={onUnauthenticated} />
  );
}

function TaxIdPrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useTaxIdRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={taxIdsPrint}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.tax-ids.edit', data!.context.company.id)}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      storageKey={`farano.taxIds:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function GoodsPrintRoute({ profile = goodsPrint }: { profile?: typeof goodsPrint }) {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useGoodsRoute();
  return (
    <LazyPrintDesigner
      key={`${contextKey}:${profile.kind}`}
      profile={profile}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.goods.edit', data!.context.company.id)}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      // Each report keeps its own layouts; one shared key would hand it the goods list's.
      storageKey={`farano.${{ goods: 'goods', 'goods-relations': 'goodsRelations', 'goods-currencies': 'goodsCurrencies' }[profile.kind as 'goods' | 'goods-relations' | 'goods-currencies']}:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

const GoodsRelationsPrintRoute = () => <GoodsPrintRoute profile={relationsPrint} />;
const GoodsCurrenciesPrintRoute = () => <GoodsPrintRoute profile={currenciesPrint} />;

/** The center form can also create a warehouse, which needs the warehouse permission. */
function useCanAddWarehouse() {
  const data = useContext(AppRouteDataContext);
  return data ? can(data.access, 'inventory.warehouses.create', data.context.company.id) : false;
}

function WarehousesRoute() {
  const { contextKey, ...props } = useWarehouseRoute();
  return <LazyWarehousesPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.warehouses:${contextKey.split(':')[0]}`} {...props} />;
}

function NewWarehouseRoute() {
  const { contextKey, ...props } = useWarehouseRoute();
  return <LazyWarehouseForm key={contextKey} warehouseId={null} {...props} />;
}

function WarehouseRoute() {
  const { contextKey, ...props } = useWarehouseRoute();
  const warehouseId = useParams()['warehouseId'] ?? '';
  return <LazyWarehouseForm key={`${contextKey}:${warehouseId}`} warehouseId={warehouseId} {...props} />;
}

function WarehousePrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useWarehouseRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={warehousesPrint}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.warehouses.edit', data!.context.company.id)}
      companyName={data!.context.company.name}
      periodTitle={data!.context.fiscalPeriod.title}
      userName={data!.session.fullName || data!.session.username}
      storageKey={`farano.warehouses:${data!.context.company.id}`}
      onUnauthenticated={onUnauthenticated}
    />
  );
}

function StorageCentersRoute() {
  const route = useStorageRoute();
  const { contextKey, ...props } = route;
  return <LazyStorageCentersPage key={contextKey} companyId={contextKey.split(':')[0]!} storageKey={`farano.storageCenters:${contextKey.split(':')[0]}`} {...props} />;
}

function NewStorageCenterRoute() {
  const { contextKey, ...props } = useStorageRoute();
  const canAddWarehouse = useCanAddWarehouse();
  return <LazyStorageCenterForm key={contextKey} centerId={null} canAddWarehouse={canAddWarehouse} {...props} />;
}

function StorageCenterRoute() {
  const { contextKey, ...props } = useStorageRoute();
  const centerId = useParams()['centerId'] ?? '';
  const canAddWarehouse = useCanAddWarehouse();
  return <LazyStorageCenterForm key={`${contextKey}:${centerId}`} centerId={centerId} canAddWarehouse={canAddWarehouse} {...props} />;
}

function PrintRoute() {
  const data = useContext(AppRouteDataContext);
  const { contextKey, onUnauthenticated } = useStorageRoute();
  return (
    <LazyPrintDesigner
      key={contextKey}
      profile={centersPrint}
      companyId={data!.context.company.id}
      canEdit={can(data!.access, 'inventory.storage-centers.edit', data!.context.company.id)}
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
  { path: '/inventory/warehouses', element: WarehousesRoute, title: 'انبارها', permission: 'inventory.warehouses.view' },
  { path: '/inventory/warehouses/new', element: NewWarehouseRoute, title: 'انبار جدید', permission: 'inventory.warehouses.create' },
  { path: '/inventory/warehouses/print', element: WarehousePrintRoute, title: 'طراحی چاپ انبارها', permission: 'inventory.warehouses.view' },
  { path: '/inventory/warehouses/:warehouseId', element: WarehouseRoute, title: 'انبار', permission: 'inventory.warehouses.view' },
  { path: '/inventory/units', element: UnitsRoute, title: 'واحدهای سنجش', permission: 'inventory.units.view' },
  { path: '/inventory/units/new', element: NewUnitRoute, title: 'واحد سنجش جدید', permission: 'inventory.units.create' },
  { path: '/inventory/units/print', element: UnitPrintRoute, title: 'طراحی چاپ واحدهای سنجش', permission: 'inventory.units.view' },
  { path: '/inventory/units/:unitId', element: UnitRoute, title: 'واحد سنجش', permission: 'inventory.units.view' },
  { path: '/inventory/goods', element: GoodsRoute, title: 'کالا و خدمات', permission: 'inventory.goods.view' },
  { path: '/inventory/goods/new', element: NewGoodsRoute, title: 'کالای جدید', permission: 'inventory.goods.create' },
  { path: '/inventory/goods/tree', element: GoodsTreeRoute, title: 'درخت کالا', permission: 'inventory.goods.view' },
  { path: '/inventory/goods/import', element: GoodsImportRoute, title: 'دریافت کالا از Excel', permission: 'inventory.goods.create' },
  { path: '/inventory/goods/print', element: GoodsPrintRoute, title: 'طراحی چاپ کالا', permission: 'inventory.goods.view' },
  { path: '/inventory/goods/relations-print', element: GoodsRelationsPrintRoute, title: 'چاپ ارتباط‌های کالا', permission: 'inventory.goods.view' },
  { path: '/inventory/goods/currencies-print', element: GoodsCurrenciesPrintRoute, title: 'چاپ ارزهای کالا', permission: 'inventory.goods.view' },
  { path: '/inventory/goods/:goodsId', element: GoodsItemRoute, title: 'کالا', permission: 'inventory.goods.view' },
  { path: '/inventory/tax-ids', element: TaxIdsRoute, title: 'شناسه مالیاتی', permission: 'inventory.tax-ids.view' },
  { path: '/inventory/tax-ids/new', element: NewTaxIdRoute, title: 'شناسه مالیاتی جدید', permission: 'inventory.tax-ids.create' },
  { path: '/inventory/tax-ids/import', element: TaxIdImportRoute, title: 'دریافت شناسه مالیاتی از Excel', permission: 'inventory.tax-ids.create' },
  { path: '/inventory/tax-ids/print', element: TaxIdPrintRoute, title: 'طراحی چاپ شناسه‌های مالیاتی', permission: 'inventory.tax-ids.view' },
  { path: '/inventory/tax-ids/:taxId', element: TaxIdRoute, title: 'شناسه مالیاتی', permission: 'inventory.tax-ids.view' },
  { path: '/inventory/regions', element: RegionsRoute, title: 'بخش‌های انبار', permission: 'inventory.storage-centers.view' },
  { path: '/inventory/attributes', element: AttributesRoute, title: 'ویژگی کالا', permission: 'inventory.attributes.view' },
  { path: '/inventory/attributes/tree', element: AttributeTreeRoute, title: 'نمای درختی ویژگی‌ها', permission: 'inventory.attributes.view' },
  { path: '/inventory/attributes/new', element: NewAttributeRoute, title: 'ویژگی کالای جدید', permission: 'inventory.attributes.create' },
  { path: '/inventory/attributes/print', element: AttributePrintRoute, title: 'طراحی چاپ ویژگی‌ها', permission: 'inventory.attributes.view' },
  { path: '/inventory/attributes/:valueId', element: AttributeRoute, title: 'ویژگی کالا', permission: 'inventory.attributes.view' },
  { path: '/inventory/settings', element: InventorySettingsRoute, title: 'تنظیمات انبار، کالا و ویژگی', permission: 'inventory.settings.view' },
];
