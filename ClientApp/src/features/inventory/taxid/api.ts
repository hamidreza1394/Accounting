import { ApiError, apiUrl, getJson, sendJson } from '@/api/client';
import { ContractError } from '../api';
import { parseHistory, storageErrors, type CenterStatus, type HistoryEntry } from '../storage/api';

const path = '/inventory/tax-ids';
export const taxIdsRoute = '/inventory/tax-ids';

export const taxKinds = [
  ['privateDomestic', 'اختصاصی داخل'],
  ['privateImported', 'اختصاصی وارداتی'],
  ['privateService', 'اختصاصی خدمت'],
  ['publicDomestic', 'عمومی داخل'],
  ['publicImported', 'عمومی وارداتی'],
  ['publicService', 'عمومی خدمت'],
] as const;

/** What the user edits. Dates are ISO calendar dates, or empty. */
export type TaxIdDraft = {
  code: string;
  title: string;
  kind: string;
  vatRate: string;
  issuedOn: string;
  effectiveOn: string;
  expiresOn: string;
  status: CenterStatus;
  statusReason: string;
};
export type TaxId = TaxIdDraft & { id: string; kindTitle: string; updatedAtUtc: string; rowVersion: string };
export type TaxIdList = { periodId: string; allowsWrites: boolean; items: TaxId[] };
export type TaxIdDetail = { periodId: string; allowsWrites: boolean; item: TaxId };

type Json = Record<string, unknown>;
function record(value: unknown): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new ContractError();
  return value as Json;
}
function text(value: unknown): string {
  if (typeof value !== 'string') throw new ContractError();
  return value;
}
function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new ContractError();
  return value;
}
const date = (value: unknown) => (value === null ? '' : text(value));

function parseTaxId(value: unknown): TaxId {
  const item = record(value);
  const status = item['status'];
  if (status !== 'active' && status !== 'suspended' && status !== 'inactive') throw new ContractError();
  const rate = item['vatRate'];
  if (typeof rate !== 'number') throw new ContractError();
  return {
    id: text(item['id']),
    code: text(item['code']),
    title: text(item['title']),
    kind: text(item['kind']),
    kindTitle: text(item['kindTitle']),
    vatRate: String(rate),
    status,
    statusReason: text(item['statusReason']),
    issuedOn: date(item['issuedOn']),
    effectiveOn: date(item['effectiveOn']),
    expiresOn: date(item['expiresOn']),
    updatedAtUtc: text(item['updatedAtUtc']),
    rowVersion: text(item['rowVersion']),
  };
}

export async function loadTaxIds(signal?: AbortSignal): Promise<TaxIdList> {
  const body = record(await getJson(path, signal));
  const items = body['items'];
  if (!Array.isArray(items)) throw new ContractError();
  return { periodId: text(body['periodId']), allowsWrites: flag(body['allowsWrites']), items: items.map(parseTaxId) };
}

/** What a new form needs; it reads no identifier, so the create permission is enough. */
export async function loadTaxIdOptions(signal?: AbortSignal): Promise<{ periodId: string; allowsWrites: boolean }> {
  const body = record(await getJson(`${path}/options`, signal));
  return { periodId: text(body['periodId']), allowsWrites: flag(body['allowsWrites']) };
}

function parseDetail(value: unknown): TaxIdDetail {
  const body = record(value);
  return { periodId: text(body['periodId']), allowsWrites: flag(body['allowsWrites']), item: parseTaxId(body['item']) };
}

const one = (id: string) => `${path}/${encodeURIComponent(id)}`;

export const loadTaxId = async (id: string, signal?: AbortSignal) => parseDetail(await getJson(one(id), signal));
export const loadTaxIdHistory = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${one(id)}/history`, signal));

/** `id` null creates a record under `createId`, so a repeated create is recognised. */
export async function saveTaxId(id: string | null, periodId: string, rowVersion: string | null, draft: TaxIdDraft, createId: string): Promise<TaxIdDetail> {
  const body = {
    periodId,
    id: id ? null : createId,
    rowVersion,
    code: draft.code,
    title: draft.title,
    kind: draft.kind,
    vatRate: draft.vatRate.trim() === '' ? null : Number(latinNumber(draft.vatRate)),
    issuedOn: draft.issuedOn || null,
    effectiveOn: draft.effectiveOn || null,
    expiresOn: draft.expiresOn || null,
  };
  const response = await sendJson(id ? 'PUT' : 'POST', id ? one(id) : path, body);
  return parseDetail(await response.json());
}

export async function changeTaxIdStatus(id: string, periodId: string, rowVersion: string, next: CenterStatus, reason: string): Promise<TaxIdDetail> {
  const response = await sendJson('POST', `${one(id)}/status`, { periodId, rowVersion, status: next, reason });
  return parseDetail(await response.json());
}

export async function deleteTaxId(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${one(id)}/delete`, { periodId, rowVersion });
}

export async function checkTaxIdImport(periodId: string, content: string): Promise<{ line: number; problem: string; cells: string[] }[]> {
  const rows = record(await (await sendJson('POST', `${path}/import`, { periodId, content, preview: true })).json())['rows'];
  if (!Array.isArray(rows)) throw new ContractError();
  return rows.map((entry) => {
    const row = record(entry);
    return { line: Number(row['row']), problem: String(row['problem'] ?? ''), cells: [String(row['code']), String(row['kind']), String(row['title'])] };
  });
}

export async function importTaxIds(periodId: string, content: string, skip: number[]): Promise<void> {
  await sendJson('POST', `${path}/import`, { periodId, content, preview: false, skip });
}

/** The most rows an export address may name; «all rows» names none. */
export const maxExportSelection = 100;
export const taxIdExportUrl = (ids: readonly string[]) =>
  apiUrl(`${path}/export${ids.length ? `?${ids.map((id) => `id=${encodeURIComponent(id)}`).join('&')}` : ''}`);
export const taxIdTemplateUrl = () => apiUrl(`${path}/import-template`);

/** Persian and Arabic digits and the Persian decimal mark as a plain number text. */
export const latinNumber = (value: string) =>
  value
    .trim()
    .replace(/[۰-۹]/g, (digit) => String('۰۱۲۳۴۵۶۷۸۹'.indexOf(digit)))
    .replace(/[٠-٩]/g, (digit) => String('٠١٢٣٤٥٦٧٨٩'.indexOf(digit)))
    .replace('٫', '.');

export function taxIdErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['taxId'];
    if (validation) return validation;
    if (reason.problemCode === 'inventory_tax_id_code_taken') return ['این شناسه قبلاً ثبت شده است.'];
    if (reason.problemCode === 'inventory_tax_id_already_created') return ['این درخواست پیش‌تر ثبت شده است.'];
  }
  return storageErrors(reason, writing);
}
