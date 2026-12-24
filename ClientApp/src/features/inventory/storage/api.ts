import { ApiError, apiUrl, getJson, sendJson } from '@/api/client';
import { isNetworkFailure } from '@/api/errorContract';
import { ContractError } from '../api';

const centersPath = '/inventory/storage-centers';

export type CenterStatus = 'active' | 'suspended' | 'inactive';
export const statusLabel: Record<CenterStatus, string> = { active: 'فعال', suspended: 'معلق', inactive: 'غیرفعال' };

export type RegionType = 'country' | 'province' | 'county' | 'city';
export type RegionFields = {
  name: string;
  type: RegionType;
  code: string;
  secondName: string;
  abbreviation: string;
  phonePrefix: string;
  assetCode: string;
};
export type Region = RegionFields & { id: string; parentId: string | null; rowVersion: string };
export type Warehouse = { id: string; code: string; name: string; storageCenterId: string | null };
export type CenterRef = { id: string; code: string; name: string; tafsiliCode: string; tafsiliTitle: string };
export type Dock = { key: string; id: string | null; name: string; isActive: boolean; isDefault: boolean };
/** Which dock serves which warehouse of the center. */
export type DockPair = { warehouseId: string; dockName: string };
export type Note = { key: string; id: string | null; title: string; text: string; isPinned: boolean; author: string; createdAtUtc: string | null };
export type Message = { key: string; id: string | null; text: string; author: string; createdAtUtc: string | null };
export type Attachment = { id: string; name: string; size: number };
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
  statusReason: string;
  defaultDock: string;
  rowVersion: string;
  address: string;
};
export type CenterList = { periodId: string; allowsWrites: boolean; items: CenterRow[]; regions: Region[] };
export type CenterOptions = {
  periodId: string;
  allowsWrites: boolean;
  codeLength: number;
  codeLengthLocked: boolean;
  nextCode: string | null;
  nextWarehouseCode: string | null;
  warehouseCodeLength: number;
  regions: Region[];
  warehouses: Warehouse[];
  centers: CenterRef[];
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
  tafsiliSecondTitle: string;
  tafsiliClassification: string;
  tafsiliParentCode: string;
  tafsiliCurrency: string;
  status: CenterStatus;
  statusReason: string;
  warehouseIds: string[];
  docks: Dock[];
  dockPairs: DockPair[];
  notes: Note[];
  messages: Message[];
};
export type CenterDetail = CenterDraft & {
  id: string;
  periodId: string;
  allowsWrites: boolean;
  rowVersion: string;
  codeLocked: boolean;
  usedWarehouseIds: string[];
  attachments: Attachment[];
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

export function record(value: unknown): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new ContractError();
  return value as Json;
}
export function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new ContractError();
  return value;
}
export function text(value: unknown): string {
  if (typeof value !== 'string') throw new ContractError();
  return value;
}
export function int(value: unknown): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new ContractError();
  return value;
}
export function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new ContractError();
  return value;
}
export const optionalText = (value: unknown): string | null => (value === null || value === undefined ? null : text(value));
export function status(value: unknown): CenterStatus {
  if (value !== 'active' && value !== 'suspended' && value !== 'inactive') throw new ContractError();
  return value;
}

function region(value: unknown): Region {
  const item = record(value);
  const type = text(item['type']);
  if (type !== 'country' && type !== 'province' && type !== 'county' && type !== 'city') throw new ContractError();
  return {
    id: text(item['id']),
    parentId: optionalText(item['parentId']),
    name: text(item['name']),
    type,
    code: text(item['code']),
    secondName: text(item['secondName']),
    abbreviation: text(item['abbreviation']),
    phonePrefix: text(item['phonePrefix']),
    assetCode: text(item['assetCode']),
    rowVersion: text(item['rowVersion']),
  };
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
        statusReason: text(item['statusReason']),
        defaultDock: text(item['defaultDock']),
        rowVersion: text(item['rowVersion']),
        address: text(item['address']),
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
    codeLengthLocked: flag(body['codeLengthLocked']),
    nextCode: optionalText(body['nextCode']),
    nextWarehouseCode: optionalText(body['nextWarehouseCode']),
    warehouseCodeLength: int(body['warehouseCodeLength']),
    regions: list(body['regions']).map(region),
    warehouses: list(body['warehouses']).map(warehouse),
    centers: list(body['centers']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        code: text(item['code']),
        name: text(item['name']),
        tafsiliCode: text(item['tafsiliCode']),
        tafsiliTitle: text(item['tafsiliTitle']),
      };
    }),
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
    tafsiliSecondTitle: text(body['tafsiliSecondTitle']),
    tafsiliClassification: text(body['tafsiliClassification']),
    tafsiliParentCode: text(body['tafsiliParentCode']),
    tafsiliCurrency: text(body['tafsiliCurrency']),
    usedWarehouseIds: list(body['usedWarehouseIds']).map(text),
    dockPairs: list(body['dockPairs']).map((entry) => {
      const item = record(entry);
      return { warehouseId: text(item['warehouseId']), dockName: text(item['dockName']) };
    }),
    notes: list(body['notes']).map((entry) => {
      const item = record(entry);
      const id = text(item['id']);
      return {
        key: id,
        id,
        title: text(item['title']),
        text: text(item['text']),
        isPinned: flag(item['isPinned']),
        author: text(item['author']),
        createdAtUtc: text(item['createdAtUtc']),
      };
    }),
    messages: list(body['messages']).map((entry) => {
      const item = record(entry);
      const id = text(item['id']);
      return { key: id, id, text: text(item['text']), author: text(item['author']), createdAtUtc: text(item['createdAtUtc']) };
    }),
    attachments: list(body['attachments']).map((entry) => {
      const item = record(entry);
      return { id: text(item['id']), name: text(item['name']), size: int(item['size']) };
    }),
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

export function parseHistory(value: unknown): HistoryEntry[] {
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
    // The hyphen is only a reading aid; the server takes ten digits.
    postalCode: draft.postalCode.replaceAll('-', ''),
    docks: draft.docks.map(({ key: _key, ...dock }) => dock),
    notes: draft.notes.map(({ id, title, text, isPinned }) => ({ id, title, text, isPinned })),
    // Sent messages never change, so only the new ones travel.
    messages: draft.messages.filter((message) => message.id === null).map(({ text }) => ({ text })),
  };
  const response = await sendJson(id ? 'PUT' : 'POST', id ? `${centersPath}/${encodeURIComponent(id)}` : centersPath, body);
  return parseDetail(await response.json());
}

const attachmentPath = (centerId: string, id: string) =>
  `${centersPath}/${encodeURIComponent(centerId)}/attachments/${encodeURIComponent(id)}`;
export const attachmentUrl = (centerId: string, id: string) => apiUrl(attachmentPath(centerId, id));
export async function uploadAttachment(centerId: string, periodId: string, uploadId: string, file: File): Promise<void> {
  // The module gate accepts JSON bodies only, so the bytes travel as base64.
  const content = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('file_read_failed'));
    reader.readAsDataURL(file);
  });
  await sendJson('POST', `${centersPath}/${encodeURIComponent(centerId)}/attachments`, { periodId, uploadId, name: file.name, content });
}
/** A random UUID. `crypto.randomUUID` is missing when the application is served over plain HTTP. */
export function newUploadId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 0x0f) | 0x40;
  bytes[8] = (bytes[8]! & 0x3f) | 0x80;
  const hex = Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

export async function removeAttachment(centerId: string, periodId: string, id: string): Promise<void> {
  try {
    await sendJson('POST', `${attachmentPath(centerId, id)}/delete`, { periodId });
  } catch (error) {
    // Already gone: an earlier attempt succeeded and its answer was lost.
    if (!(error instanceof ApiError && error.problemCode === 'storage_not_found')) throw error;
  }
}

export const centerTemplateUrl = () => apiUrl(`${centersPath}/import-template`);
export async function importCenters(periodId: string, file: File): Promise<number> {
  // The module gate accepts JSON bodies only, so the bytes travel as base64.
  const content = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('file_read_failed'));
    reader.readAsDataURL(file);
  });
  const body = record(await (await sendJson('POST', `${centersPath}/import`, { periodId, content })).json());
  return int(body['created']);
}

export async function changeStatus(id: string, periodId: string, rowVersion: string, status: CenterStatus, reason: string): Promise<void> {
  await sendJson('POST', `${centersPath}/${encodeURIComponent(id)}/status`, { periodId, rowVersion, status, reason });
}

export async function deleteCenter(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${centersPath}/${encodeURIComponent(id)}/delete`, { periodId, rowVersion });
}

/** A region without an id is created under `parentId`; an existing one keeps its parent. */
export async function saveRegion(periodId: string, parentId: string | null, fields: RegionFields, existing: Region | null): Promise<Region> {
  const body = { periodId, ...fields };
  const response = existing
    ? await sendJson('PUT', `/inventory/regions/${encodeURIComponent(existing.id)}`, { ...body, rowVersion: existing.rowVersion })
    : await sendJson('POST', '/inventory/regions', { ...body, parentId });
  return region(await response.json());
}
export async function deleteRegion(periodId: string, target: Region): Promise<void> {
  await sendJson('POST', `/inventory/regions/${encodeURIComponent(target.id)}/delete`, { periodId, rowVersion: target.rowVersion });
}
export async function addWarehouse(periodId: string, code: string, name: string): Promise<Warehouse> {
  const response = await sendJson('POST', '/inventory/warehouses', { periodId, code, name });
  return warehouse(await response.json());
}

export const contextChangedMessage = 'شرکت یا دوره مالی فعال تغییر کرده است؛ صفحه را تازه کنید.';

/** Codes of the server whose Persian text the client owns; other refusals use the fallback of the status. */
const byCode: Record<string, string> = {
  inventory_concurrency_conflict: 'کاربر دیگری این اطلاعات را تغییر داده است؛ نسخهٔ تازه را بارگذاری کنید.',
  inventory_context_changed: contextChangedMessage,
  storage_warehouse_taken: 'یکی از انبارهای انتخاب‌شده به مرکز دیگری متصل است.',
  storage_warehouse_in_use: 'انباری که موجودی یا سند دارد از مرکز جدا نمی‌شود.',
  storage_code_locked: 'مرکز به انبار متصل است و کد آن قابل تغییر نیست.',
  storage_duplicate_code: 'مرکز دیگری همین کد را دارد.',
  storage_duplicate_name: 'مرکز دیگری همین عنوان را دارد.',
  storage_duplicate_region: 'در همین سطح بخشی با این عنوان هست.',
  storage_duplicate_warehouse: 'انبار دیگری همین کد یا عنوان را دارد.',
  storage_duplicate_warehouse_type: 'این نوع انبار از قبل هست.',
  warehouse_products_forbidden: 'برای انتخاب کالا به مجوز مشاهدهٔ کالا نیاز دارید.',
  warehouse_deactivate_forbidden: 'شما مجوز تغییر وضعیت انبار را ندارید.',
  storage_center_in_use: 'مرکز دارای انبار، جایگاه، تفصیلی یا سابقه (یادداشت، گفتگو یا پیوست) است و حذف نمی‌شود.',
  storage_center_has_stock: 'مرکز موجودی یا سند دارد و غیرفعال نمی‌شود.',
  storage_deactivate_forbidden: 'شما مجوز تغییر وضعیت مرکز را ندارید.',
  storage_attachment_too_large: 'اندازهٔ هر پیوست حداکثر ۵ مگابایت است.',
  storage_attachment_limit: 'تعداد پیوست‌های این مرکز به حد مجاز رسیده است.',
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
