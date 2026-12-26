import { ApiError, apiUrl, getJson, sendJson } from '@/api/client';
import { ContractError } from '../api';
import { parseHistory, storageErrors, type Attachment, type CenterStatus, type Message, type Note } from '../storage/api';

const unitsPath = '/inventory/units';
export const unitsRoute = '/inventory/units';

export type UnitRow = {
  id: string;
  code: number;
  name: string;
  shortName: string;
  dimension: string;
  dimensionTitle: string;
  status: CenterStatus;
  statusReason: string;
  updatedAtUtc: string;
  rowVersion: string;
};
export type UnitList = { periodId: string; allowsWrites: boolean; items: UnitRow[] };
export type Dimension = { key: string; title: string };
export type UnitOptions = { periodId: string; allowsWrites: boolean; nextCode: number; dimensions: Dimension[] };
/** What the user edits; the server gives the code. */
export type UnitDraft = {
  name: string;
  shortName: string;
  dimension: string;
  status: CenterStatus;
  statusReason: string;
  notes: Note[];
  messages: Message[];
};
export type UnitDetail = UnitDraft & {
  periodId: string;
  allowsWrites: boolean;
  id: string;
  rowVersion: string;
  code: number;
  attachments: Attachment[];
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
function status(value: unknown): CenterStatus {
  if (value !== 'active' && value !== 'suspended' && value !== 'inactive') throw new ContractError();
  return value;
}

export async function loadUnits(signal?: AbortSignal): Promise<UnitList> {
  const body = record(await getJson(unitsPath, signal));
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    items: list(body['items']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        code: int(item['code']),
        name: text(item['name']),
        shortName: text(item['shortName']),
        dimension: text(item['dimension']),
        dimensionTitle: text(item['dimensionTitle']),
        status: status(item['status']),
        statusReason: text(item['statusReason']),
        updatedAtUtc: text(item['updatedAtUtc']),
        rowVersion: text(item['rowVersion']),
      };
    }),
  };
}

export async function loadUnitOptions(signal?: AbortSignal): Promise<UnitOptions> {
  const body = record(await getJson(`${unitsPath}/options`, signal));
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    nextCode: int(body['nextCode']),
    dimensions: list(body['dimensions']).map((entry) => {
      const item = record(entry);
      return { key: text(item['key']), title: text(item['title']) };
    }),
  };
}

function parseDetail(value: unknown): UnitDetail {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    id: text(body['id']),
    rowVersion: text(body['rowVersion']),
    code: int(body['code']),
    name: text(body['name']),
    shortName: text(body['shortName']),
    dimension: text(body['dimension']),
    status: status(body['status']),
    statusReason: text(body['statusReason']),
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
  };
}

const unitPath = (id: string) => `${unitsPath}/${encodeURIComponent(id)}`;

export const loadUnit = async (id: string, signal?: AbortSignal) => parseDetail(await getJson(unitPath(id), signal));
export const loadUnitHistory = async (id: string, signal?: AbortSignal) => parseHistory(await getJson(`${unitPath(id)}/history`, signal));

export async function saveUnit(
  id: string | null,
  periodId: string,
  rowVersion: string | null,
  draft: UnitDraft,
  /** The id a new record takes, so it can be found again when the answer is lost. */
  createId?: string,
): Promise<UnitDetail> {
  const body = {
    periodId,
    rowVersion,
    createId,
    name: draft.name,
    shortName: draft.shortName,
    dimension: draft.dimension,
    status: draft.status,
    statusReason: draft.statusReason,
    notes: draft.notes.map(({ id: noteId, title, text: noteText, isPinned }) => ({ id: noteId, title, text: noteText, isPinned })),
    // Sent messages never change, so only the new ones travel.
    messages: draft.messages.filter((message) => message.id === null).map((message) => ({ text: message.text })),
  };
  const response = await sendJson(id ? 'PUT' : 'POST', id ? unitPath(id) : unitsPath, body);
  return parseDetail(await response.json());
}

export async function changeUnitStatus(id: string, periodId: string, rowVersion: string, next: CenterStatus, reason: string): Promise<void> {
  await sendJson('POST', `${unitPath(id)}/status`, { periodId, rowVersion, status: next, reason });
}

export async function deleteUnit(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${unitPath(id)}/delete`, { periodId, rowVersion });
}

/** The module gate accepts JSON bodies only, so file bytes travel as base64. */
const base64 = (file: File) =>
  new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('file_read_failed'));
    reader.readAsDataURL(file);
  });

export async function importUnits(periodId: string, file: File): Promise<number> {
  const response = await sendJson('POST', `${unitsPath}/import`, { periodId, content: await base64(file) });
  return int(record(await response.json())['created']);
}

export const unitAttachmentUrl = (unitId: string, id: string) => apiUrl(`${unitPath(unitId)}/attachments/${encodeURIComponent(id)}`);

export async function uploadUnitAttachment(unitId: string, periodId: string, uploadId: string, file: File): Promise<void> {
  await sendJson('POST', `${unitPath(unitId)}/attachments`, { periodId, uploadId, name: file.name, content: await base64(file) });
}

export async function removeUnitAttachment(unitId: string, periodId: string, id: string): Promise<void> {
  try {
    await sendJson('POST', `${unitPath(unitId)}/attachments/${encodeURIComponent(id)}/delete`, { periodId });
  } catch (error) {
    // Already gone: an earlier attempt succeeded and its answer was lost.
    if (!(error instanceof ApiError && error.problemCode === 'storage_not_found')) throw error;
  }
}

/** Longest selection the server accepts in the address. */
export const maxCodeText = 1800;

/**
 * Codes as «first.bits», a base64url bitmap whose bit n means code first+n: short however the selection is
 * spread. A code is never used twice in a period.
 */
export function codeBitmap(codes: readonly number[]): string {
  const first = codes.reduce((low, code) => Math.min(low, code), codes[0] ?? 1);
  const bytes: number[] = [];
  for (const code of codes) {
    const bit = code - first;
    const at = Math.floor(bit / 8);
    while (bytes.length <= at) bytes.push(0);
    bytes[at] = bytes[at]! | (1 << (bit % 8));
  }
  // Built in pieces: one spread of a long bitmap would pass more arguments than an engine accepts.
  let binary = '';
  for (let at = 0; at < bytes.length; at += 4096) binary += String.fromCharCode(...bytes.slice(at, at + 4096));
  const text = btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${first}.${text}`;
}

/** FNV-1a of the unit ids in code order: the server refuses when the codes no longer name these units. */
export function identityCheck(rows: readonly { id: string; code: number }[]): string {
  let hash = 0x811c9dc5;
  for (const character of [...rows].sort((a, b) => a.code - b.code).map((row) => row.id).join(',')) {
    hash = Math.imul(hash ^ character.charCodeAt(0), 0x01000193) >>> 0;
  }
  return hash.toString(16).padStart(8, '0');
}

/** The period travels with the request: a list read in another period is refused, never exported from this one. */
export const unitExportUrl = (periodId: string, rows: readonly { id: string; code: number }[]) =>
  apiUrl(`${unitsPath}/export?periodId=${encodeURIComponent(periodId)}&codes=${codeBitmap(rows.map((row) => row.code))}&check=${identityCheck(rows)}`);
export const unitTemplateUrl = () => apiUrl(`${unitsPath}/import-template`);

const byCode: Record<string, string> = {
  inventory_duplicate_unit: 'واحد سنجش دیگری همین عنوان را دارد.',
  inventory_unit_in_use: 'واحد سنجش دارای سابقه (یادداشت، گفتگو یا پیوست) است و حذف نمی‌شود.',
  unit_deactivate_forbidden: 'شما مجوز تغییر وضعیت واحد سنجش را ندارید.',
  storage_attachment_limit: 'تعداد پیوست‌های این واحد به حد مجاز رسیده است.',
};

export function unitErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['unit'];
    if (validation) return validation;
    const known = reason.problemCode ? byCode[reason.problemCode] : undefined;
    if (known) return [known];
  }
  return storageErrors(reason, writing);
}
