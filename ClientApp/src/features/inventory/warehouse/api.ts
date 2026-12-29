import { ApiError, apiUrl, getJson, sendJson } from '@/api/client';
import { ContractError } from '../api';
import {
  flag,
  int,
  list,
  optionalText,
  parseHistory,
  record,
  status,
  storageErrors,
  text,
  type Attachment,
  type CenterStatus,
  type Message,
  type Note,
} from '../storage/api';

export const warehousesPath = '/inventory/warehouses';
export const warehousesRoute = '/inventory/warehouses';

export type StockControl = 'follow' | 'controlled' | 'none';
export type NegativeStock = 'follow' | 'block' | 'warn' | 'allow';

export type WarehouseRow = {
  id: string;
  code: string;
  name: string;
  status: CenterStatus;
  statusReason: string;
  type: string;
  typeTitle: string;
  storageCenterId: string | null;
  centerName: string;
  itemCount: number;
  externalCode: string;
  gln: string;
  startDate: string | null;
  updatedAtUtc: string;
  rowVersion: string;
};
export type WarehouseList = { periodId: string; allowsWrites: boolean; items: WarehouseRow[] };
export type WarehouseOptions = {
  periodId: string;
  allowsWrites: boolean;
  codeLength: number;
  nextCode: string | null;
  centers: { id: string; code: string; name: string; status: CenterStatus }[];
  types: { key: string; title: string }[];
  canChooseProducts: boolean;
};
export type WarehouseItem = {
  /** Given to a row added here, so it keeps its identity before and after a product is chosen; never sent. */
  key?: string;
  productId: string;
  code: string;
  name: string;
  group: string;
  location: string;
  /** Kept as typed, so a half-written number is not lost. */
  minQuantity: string;
  maxQuantity: string;
  otherWarehouses: string[];
};
/** What the user edits. */
export type WarehouseDraft = {
  code: string;
  name: string;
  status: CenterStatus;
  statusReason: string;
  type: string;
  storageCenterId: string | null;
  gln: string;
  externalCode: string;
  startDate: string;
  stockControl: StockControl;
  negativeStock: NegativeStock;
  sellable: boolean;
  tafsiliCode: string;
  tafsiliTitle: string;
  items: WarehouseItem[];
  notes: Note[];
  messages: Message[];
};
export type WarehouseDetail = WarehouseDraft & {
  id: string;
  periodId: string;
  allowsWrites: boolean;
  rowVersion: string;
  inUse: boolean;
  attachments: Attachment[];
  createdAtUtc: string;
  updatedAtUtc: string;
};
/** The server leaves the name empty for someone without the product view permission. */
export const itemName = (item: { name: string }) => item.name || 'کالا (بدون مجوز مشاهده)';
export type CatalogItem = { id: string; code: string; name: string; group: string };
export type AssignRow = { productId?: string; code?: string; location: string };
export type AssignResult = { added: number; skipped: number; unknownCodes: string[] };

const amount = (value: unknown): string => {
  if (value === null || value === undefined) return '';
  if (typeof value !== 'number') throw new ContractError();
  return String(value);
};
function oneOf<T extends string>(value: unknown, allowed: readonly T[]): T {
  const found = allowed.find((item) => item === value);
  if (found === undefined) throw new ContractError();
  return found;
}

export function parseWarehouseList(value: unknown): WarehouseList {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    items: list(body['items']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        code: text(item['code']),
        name: text(item['name']),
        status: status(item['status']),
        statusReason: text(item['statusReason']),
        type: text(item['type']),
        typeTitle: text(item['typeTitle']),
        storageCenterId: optionalText(item['storageCenterId']),
        centerName: text(item['centerName']),
        itemCount: int(item['itemCount']),
        externalCode: text(item['externalCode']),
        gln: text(item['gln']),
        startDate: optionalText(item['startDate']),
        updatedAtUtc: text(item['updatedAtUtc']),
        rowVersion: text(item['rowVersion']),
      };
    }),
  };
}

export function parseWarehouseOptions(value: unknown): WarehouseOptions {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    codeLength: int(body['codeLength']),
    nextCode: optionalText(body['nextCode']),
    centers: list(body['centers']).map((entry) => {
      const item = record(entry);
      return { id: text(item['id']), code: text(item['code']), name: text(item['name']), status: status(item['status']) };
    }),
    types: list(body['types']).map((entry) => {
      const item = record(entry);
      return { key: text(item['key']), title: text(item['title']) };
    }),
    canChooseProducts: flag(body['canChooseProducts']),
  };
}

export function parseWarehouse(value: unknown): WarehouseDetail {
  const body = record(value);
  return {
    id: text(body['id']),
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    rowVersion: text(body['rowVersion']),
    code: text(body['code']),
    name: text(body['name']),
    status: status(body['status']),
    statusReason: text(body['statusReason']),
    type: text(body['type']),
    storageCenterId: optionalText(body['storageCenterId']),
    gln: text(body['gln']),
    externalCode: text(body['externalCode']),
    startDate: optionalText(body['startDate']) ?? '',
    stockControl: oneOf(body['stockControl'], ['follow', 'controlled', 'none'] as const),
    negativeStock: oneOf(body['negativeStock'], ['follow', 'block', 'warn', 'allow'] as const),
    sellable: flag(body['sellable']),
    tafsiliCode: text(body['tafsiliCode']),
    tafsiliTitle: text(body['tafsiliTitle']),
    inUse: flag(body['inUse']),
    items: list(body['items']).map((entry) => {
      const item = record(entry);
      return {
        productId: text(item['productId']),
        code: text(item['code']),
        name: text(item['name']),
        group: text(item['group']),
        location: text(item['location']),
        minQuantity: amount(item['minQuantity']),
        maxQuantity: amount(item['maxQuantity']),
        otherWarehouses: list(item['otherWarehouses']).map(text),
      };
    }),
    notes: list(body['notes']).map((entry) => {
      const item = record(entry);
      const id = text(item['id']);
      return { key: id, id, title: text(item['title']), text: text(item['text']), isPinned: flag(item['isPinned']), author: text(item['author']), createdAtUtc: text(item['createdAtUtc']) };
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
    createdAtUtc: text(body['createdAtUtc']),
    updatedAtUtc: text(body['updatedAtUtc']),
  };
}

const at = (id: string) => `${warehousesPath}/${encodeURIComponent(id)}`;

export const loadWarehouses = async (signal?: AbortSignal) => parseWarehouseList(await getJson(warehousesPath, signal));
export const loadWarehouseOptions = async (signal?: AbortSignal) => parseWarehouseOptions(await getJson(`${warehousesPath}/options`, signal));
export const loadWarehouse = async (id: string, signal?: AbortSignal) => parseWarehouse(await getJson(at(id), signal));
export const loadWarehouseHistory = async (id: string, signal?: AbortSignal) => parseHistory(await getJson(`${at(id)}/history`, signal));

export async function saveWarehouse(id: string | null, periodId: string, rowVersion: string | null, draft: WarehouseDraft): Promise<WarehouseDetail> {
  const quantity = (value: string) => (value.trim() === '' ? null : Number(value));
  const { startDate, items, notes, messages, ...fields } = draft;
  const body = {
    periodId,
    rowVersion,
    ...fields,
    // These two can be cleared, so they say that the value is meant.
    centerSet: true,
    startDateSet: true,
    startDate: startDate || null,
    items: items.map((item) => ({
      productId: item.productId,
      location: item.location,
      minQuantity: quantity(item.minQuantity),
      maxQuantity: quantity(item.maxQuantity),
    })),
    notes: notes.map(({ id: noteId, title, text: noteText, isPinned }) => ({ id: noteId, title, text: noteText, isPinned })),
    messages: messages.filter((message) => message.id === null).map(({ text: messageText }) => ({ text: messageText })),
  };
  const response = await sendJson(id ? 'PUT' : 'POST', id ? at(id) : warehousesPath, body);
  return parseWarehouse(await response.json());
}

/** A new warehouse from another one: its settings and items, never its notes, messages or identifiers. */
/** A copy starts as a new, active warehouse: identifiers, notes and messages stay with the original. */
export function copyOfWarehouse(draft: WarehouseDraft, code: string): WarehouseDraft {
  return {
    ...draft,
    code,
    name: `${draft.name} (کپی)`,
    status: 'active',
    statusReason: '',
    gln: '',
    externalCode: '',
    tafsiliCode: '',
    tafsiliTitle: '',
    notes: [],
    messages: [],
    // The server leaves the source warehouse out of its own «other warehouses» list, but the copy is a new
    // warehouse, so the source is one of the warehouses that hold these products.
    items: draft.items.map((item) => ({ ...item, otherWarehouses: [...item.otherWarehouses, draft.name] })),
  };
}

export async function changeWarehouseStatus(id: string, periodId: string, rowVersion: string, next: CenterStatus, reason: string): Promise<void> {
  await sendJson('POST', `${at(id)}/status`, { periodId, rowVersion, status: next, reason });
}
export async function deleteWarehouse(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${at(id)}/delete`, { periodId, rowVersion });
}
export async function addWarehouseType(periodId: string, name: string): Promise<{ key: string; title: string }> {
  const item = record(await (await sendJson('POST', `${warehousesPath}/types`, { periodId, name })).json());
  return { key: text(item['key']), title: text(item['title']) };
}
export async function loadCatalog(search: string): Promise<{ items: CatalogItem[]; total: number }> {
  const body = record(await (await sendJson('POST', `${warehousesPath}/items-catalog`, { search })).json());
  return {
    total: int(body['total']),
    items: list(body['items']).map((entry) => {
      const item = record(entry);
      return { id: text(item['id']), code: text(item['code']), name: text(item['name']), group: text(item['group']) };
    }),
  };
}
export async function assignItems(periodId: string, warehouseIds: string[], items: AssignRow[], preview: boolean): Promise<AssignResult> {
  const body = record(await (await sendJson('POST', `${warehousesPath}/items`, { periodId, warehouseIds, items, preview })).json());
  return { added: int(body['added']), skipped: int(body['skipped']), unknownCodes: list(body['unknownCodes']).map(text) };
}

export function fileBase64(file: File): Promise<string> {
  // The module gate accepts JSON bodies only, so the bytes travel as base64.
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('file_read_failed'));
    reader.readAsDataURL(file);
  });
}
export async function importWarehouses(periodId: string, file: File): Promise<number> {
  const content = await fileBase64(file);
  const body = record(await (await sendJson('POST', `${warehousesPath}/import`, { periodId, content })).json());
  return int(body['created']);
}

export const exportUrl = (ids: readonly string[], except: readonly string[] = []) => {
  const query = [...ids.map((id) => `id=${encodeURIComponent(id)}`), ...except.map((id) => `except=${encodeURIComponent(id)}`)].join('&');
  return apiUrl(`${warehousesPath}/export${query ? `?${query}` : ''}`);
};
export const templateUrl = () => apiUrl(`${warehousesPath}/import-template`);

/** The browser downloads it with the session cookie; the server names the file. */
export function download(url: string): void {
  const link = document.createElement('a');
  link.href = url;
  link.download = '';
  link.click();
}

export const attachmentPathOf = (warehouseId: string, id: string) => `${at(warehouseId)}/attachments/${encodeURIComponent(id)}`;
export const warehouseAttachmentUrl = (warehouseId: string, id: string) => apiUrl(attachmentPathOf(warehouseId, id));
export async function uploadWarehouseAttachment(warehouseId: string, periodId: string, uploadId: string, file: File): Promise<void> {
  await sendJson('POST', `${at(warehouseId)}/attachments`, { periodId, uploadId, name: file.name, content: await fileBase64(file) });
}
export async function removeWarehouseAttachment(warehouseId: string, periodId: string, id: string): Promise<void> {
  try {
    await sendJson('POST', `${attachmentPathOf(warehouseId, id)}/delete`, { periodId });
  } catch (error) {
    // Already gone: an earlier attempt succeeded and its answer was lost.
    if (!(error instanceof ApiError && error.problemCode === 'storage_not_found')) throw error;
  }
}

export const warehouseErrors = (reason: unknown, writing: boolean): string[] => {
  const known = (reason as { problemCode?: string }).problemCode;
  // These two codes are shared with the centers, where they speak about a center.
  if (known === 'storage_warehouse_in_use') return ['انباری که موجودی یا سند دارد غیرفعال یا از مرکز جدا نمی‌شود.'];
  if (known === 'storage_attachment_limit') return ['تعداد پیوست‌های این انبار به حد مجاز رسیده است.'];
  if (known === 'storage_center_edit_forbidden') return ['تغییر یا برداشتن مرکز نگهداری انبار به مجوز ویرایش مراکز نگهداری نیاز دارد.'];
  return storageErrors(reason, writing);
};
