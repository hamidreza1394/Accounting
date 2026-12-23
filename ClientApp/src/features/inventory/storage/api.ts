import { ApiError, getJson, sendJson } from '@/api/client';
import { isNetworkFailure } from '@/api/errorContract';
import { ContractError } from '../api';

const centersPath = '/inventory/storage-centers';

export type CenterStatus = 'active' | 'suspended' | 'inactive';
export const statusLabel: Record<CenterStatus, string> = { active: 'فعال', suspended: 'معلق', inactive: 'غیرفعال' };

export type Region = { id: string; parentId: string | null; name: string; rowVersion: string };
export type Warehouse = { id: string; code: string; name: string; storageCenterId: string | null };
export type Dock = { key: string; id: string | null; name: string; isActive: boolean; isDefault: boolean };
export type CenterRow = {
  id: string;
  code: string;
  name: string;
  status: CenterStatus;
  regionId: string | null;
  keeperName: string;
  phone: string;
  warehouseCount: number;
  updatedAtUtc: string;
};
export type CenterList = { periodId: string; allowsWrites: boolean; items: CenterRow[]; regions: Region[] };
export type CenterOptions = {
  periodId: string;
  allowsWrites: boolean;
  codeLength: number;
  nextCode: string | null;
  nextWarehouseCode: string | null;
  warehouseCodeLength: number;
  regions: Region[];
  warehouses: Warehouse[];
};
/** What the user edits. */
export type CenterDraft = {
  code: string;
  name: string;
  regionId: string | null;
  keeperName: string;
  phone: string;
  postalCode: string;
  address: string;
  tafsiliCode: string;
  tafsiliTitle: string;
  warehouseIds: string[];
  docks: Dock[];
};
export type CenterDetail = CenterDraft & {
  id: string;
  periodId: string;
  allowsWrites: boolean;
  rowVersion: string;
  codeLocked: boolean;
  status: CenterStatus;
  statusReason: string;
  createdAtUtc: string;
  updatedAtUtc: string;
};
export type HistoryEntry = {
  occurredAtUtc: string;
  userName: string;
  eventType: string;
  changes: { field: string; old: string; new: string }[];
};

type Json = Record<string, unknown>;

function record(value: unknown): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new ContractError();
  return value as Json;
}
function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new ContractError();
  return value;
}
function text(value: unknown): string {
  if (typeof value !== 'string') throw new ContractError();
  return value;
}
function int(value: unknown): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new ContractError();
  return value;
}
function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new ContractError();
  return value;
}
const optionalText = (value: unknown): string | null => (value === null || value === undefined ? null : text(value));
function status(value: unknown): CenterStatus {
  if (value !== 'active' && value !== 'suspended' && value !== 'inactive') throw new ContractError();
  return value;
}

function region(value: unknown): Region {
  const item = record(value);
  return { id: text(item['id']), parentId: optionalText(item['parentId']), name: text(item['name']), rowVersion: text(item['rowVersion']) };
}
function warehouse(value: unknown): Warehouse {
  const item = record(value);
  return { id: text(item['id']), code: text(item['code']), name: text(item['name']), storageCenterId: optionalText(item['storageCenterId']) };
}

export function parseList(value: unknown): CenterList {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    regions: list(body['regions']).map(region),
    items: list(body['items']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        code: text(item['code']),
        name: text(item['name']),
        status: status(item['status']),
        regionId: optionalText(item['regionId']),
        keeperName: text(item['keeperName']),
        phone: text(item['phone']),
        warehouseCount: int(item['warehouseCount']),
        updatedAtUtc: text(item['updatedAtUtc']),
      };
    }),
  };
}

export function parseOptions(value: unknown): CenterOptions {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    codeLength: int(body['codeLength']),
    nextCode: optionalText(body['nextCode']),
    nextWarehouseCode: optionalText(body['nextWarehouseCode']),
    warehouseCodeLength: int(body['warehouseCodeLength']),
    regions: list(body['regions']).map(region),
    warehouses: list(body['warehouses']).map(warehouse),
  };
}

export function parseDetail(value: unknown): CenterDetail {
  const body = record(value);
  return {
    id: text(body['id']),
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    rowVersion: text(body['rowVersion']),
    code: text(body['code']),
    codeLocked: flag(body['codeLocked']),
    name: text(body['name']),
    status: status(body['status']),
    statusReason: text(body['statusReason']),
    regionId: optionalText(body['regionId']),
    keeperName: text(body['keeperName']),
    phone: text(body['phone']),
    postalCode: text(body['postalCode']),
    address: text(body['address']),
    tafsiliCode: text(body['tafsiliCode']),
    tafsiliTitle: text(body['tafsiliTitle']),
    warehouseIds: list(body['warehouseIds']).map(text),
    docks: list(body['docks']).map((entry) => {
      const item = record(entry);
      const id = text(item['id']);
      return { key: id, id, name: text(item['name']), isActive: flag(item['isActive']), isDefault: flag(item['isDefault']) };
    }),
    createdAtUtc: text(body['createdAtUtc']),
    updatedAtUtc: text(body['updatedAtUtc']),
  };
}

function parseHistory(value: unknown): HistoryEntry[] {
  return list(value).map((entry) => {
    const item = record(entry);
    return {
      occurredAtUtc: text(item['occurredAtUtc']),
      userName: text(item['userName']),
      eventType: text(item['eventType']),
      changes: list(item['changes']).map((change) => {
        const row = record(change);
        return { field: text(row['field']), old: text(row['old']), new: text(row['new']) };
      }),
    };
  });
}

export const loadCenters = async (signal?: AbortSignal) => parseList(await getJson(centersPath, signal));
export const loadOptions = async (signal?: AbortSignal) => parseOptions(await getJson(`${centersPath}/options`, signal));
export const loadCenter = async (id: string, signal?: AbortSignal) =>
  parseDetail(await getJson(`${centersPath}/${encodeURIComponent(id)}`, signal));
export const loadHistory = async (id: string, signal?: AbortSignal) =>
  parseHistory(await getJson(`${centersPath}/${encodeURIComponent(id)}/history`, signal));

export async function saveCenter(
  id: string | null,
  periodId: string,
  rowVersion: string | null,
  draft: CenterDraft,
): Promise<CenterDetail> {
  const body = {
    periodId,
    rowVersion,
    ...draft,
    docks: draft.docks.map(({ key: _key, ...dock }) => dock),
  };
  const response = await sendJson(id ? 'PUT' : 'POST', id ? `${centersPath}/${encodeURIComponent(id)}` : centersPath, body);
  return parseDetail(await response.json());
}

export async function changeStatus(
  id: string,
  periodId: string,
  rowVersion: string,
  next: CenterStatus,
  reason: string,
): Promise<CenterDetail> {
  const response = await sendJson('POST', `${centersPath}/${encodeURIComponent(id)}/status`, {
    periodId,
    rowVersion,
    status: next,
    reason,
  });
  return parseDetail(await response.json());
}

export async function deleteCenter(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${centersPath}/${encodeURIComponent(id)}/delete`, { periodId, rowVersion });
}

export async function addRegion(periodId: string, name: string, parentId: string | null): Promise<void> {
  await sendJson('POST', '/inventory/regions', { periodId, name, parentId });
}
export async function renameRegion(periodId: string, target: Region, name: string): Promise<void> {
  await sendJson('PUT', `/inventory/regions/${encodeURIComponent(target.id)}`, { periodId, name, rowVersion: target.rowVersion });
}
export async function deleteRegion(periodId: string, target: Region): Promise<void> {
  await sendJson('POST', `/inventory/regions/${encodeURIComponent(target.id)}/delete`, { periodId, rowVersion: target.rowVersion });
}
export async function addWarehouse(periodId: string, code: string, name: string): Promise<Warehouse> {
  const response = await sendJson('POST', '/inventory/warehouses', { periodId, code, name });
  return warehouse(await response.json());
}

/** Codes of the server whose Persian text the client owns; other refusals use the fallback of the status. */
const byCode: Record<string, string> = {
  inventory_concurrency_conflict: 'کاربر دیگری این اطلاعات را تغییر داده است؛ نسخهٔ تازه را بارگذاری کنید.',
  inventory_context_changed: 'شرکت یا دوره مالی فعال تغییر کرده است؛ صفحه را تازه کنید.',
  storage_warehouse_taken: 'یکی از انبارهای انتخاب‌شده به مرکز دیگری متصل است.',
  storage_warehouse_in_use: 'انباری که موجودی یا سند دارد از مرکز جدا نمی‌شود.',
  storage_code_locked: 'مرکز به انبار متصل است و کد آن قابل تغییر نیست.',
  storage_duplicate_code: 'مرکز دیگری همین کد را دارد.',
  storage_duplicate_name: 'مرکز دیگری همین عنوان را دارد.',
  storage_duplicate_region: 'در همین سطح بخشی با این عنوان هست.',
  storage_duplicate_warehouse: 'انبار دیگری همین کد یا عنوان را دارد.',
  storage_center_in_use: 'مرکز دارای انبار، جایگاه یا تفصیلی است و حذف نمی‌شود.',
  storage_center_has_stock: 'مرکز موجودی یا سند دارد و غیرفعال نمی‌شود.',
  storage_region_in_use: 'بخش دارای زیربخش یا مرکز نگهداری است و حذف نمی‌شود.',
  storage_not_found: 'مورد پیدا نشد؛ شاید کاربر دیگری آن را حذف کرده است.',
  module_unavailable: 'زیرسیستم انبار برای این شرکت فعال نیست.',
  module_period_read_only: 'دورهٔ مالی بسته است؛ اطلاعات فقط قابل مشاهده است.',
  module_context_required: 'ابتدا شرکت و دوره مالی را انتخاب کنید.',
};

/** Persian messages of a failed request; never a browser or server internal text. */
export function storageErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['center'];
    if (validation) return validation;
    const known = reason.problemCode ? byCode[reason.problemCode] : undefined;
    if (known) return [known];
    if (reason.status === 403) return ['شما اجازهٔ این کار را ندارید.'];
    if (reason.status === 429) return ['تعداد درخواست‌ها زیاد است؛ کمی صبر کنید.'];
    return [reason.message];
  }
  if (writing) return ['نتیجهٔ ذخیره مشخص نیست؛ صفحه را تازه کنید و بررسی کنید.'];
  if (reason instanceof ContractError) return [reason.message];
  return [isNetworkFailure(reason) ? 'ارتباط با سرور برقرار نشد.' : 'دریافت اطلاعات انجام نشد.'];
}
