import { ApiError, apiUrl, getJson, sendJson } from '@/api/client';
import { ContractError } from '../api';
import type { CodeKind } from '../model';
import { parseHistory, storageErrors, type CenterStatus, type HistoryEntry } from '../storage/api';

const path = '/inventory/attributes';
export const attributesRoute = '/inventory/attributes';

export type AttributeLevel = { title: string; kind: CodeKind; length: number };
export type AttributeValue = {
  id: string;
  parentId: string | null;
  code: string;
  title: string;
  latinTitle: string;
  externalCode: string;
  status: CenterStatus;
  isGroup: boolean;
  note: string;
};
export type Attribute = {
  id: string;
  title: string;
  kind: CodeKind;
  length: number;
  isTree: boolean;
  levels: AttributeLevel[];
  values: AttributeValue[];
};
/** `rowVersion` is that of the coding settings; null while they are not saved for this period. */
export type AttributeData = { periodId: string; allowsWrites: boolean; rowVersion: string | null; attributes: Attribute[] };
export type ValueDraft = {
  attributeId: string;
  parentId: string | null;
  code: string;
  title: string;
  latinTitle: string;
  externalCode: string;
  note: string;
  isLastLayer: boolean;
};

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
function int(value: unknown): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new ContractError();
  return value;
}
function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new ContractError();
  return value;
}
function codeKind(value: unknown): CodeKind {
  if (value !== 'numeric' && value !== 'alpha' && value !== 'alphanumeric') throw new ContractError();
  return value;
}

function parseValue(value: unknown): AttributeValue {
  const item = record(value);
  const status = item['status'];
  if (status !== 'active' && status !== 'suspended' && status !== 'inactive') throw new ContractError();
  return {
    id: text(item['id']),
    parentId: item['parentId'] === null ? null : text(item['parentId']),
    code: text(item['code']),
    title: text(item['title']),
    latinTitle: text(item['latinTitle']),
    externalCode: text(item['externalCode']),
    status,
    isGroup: flag(item['isGroup']),
    note: text(item['note']),
  };
}

function parseAttribute(value: unknown): Attribute {
  const item = record(value);
  return {
    id: text(item['id']),
    title: text(item['title']),
    kind: codeKind(item['kind']),
    length: int(item['length']),
    isTree: flag(item['isTree']),
    levels: list(item['levels']).map((level) => {
      const l = record(level);
      return { title: text(l['title']), kind: codeKind(l['kind']), length: int(l['length']) };
    }),
    values: list(item['values']).map(parseValue),
  };
}

export function parseAttributes(value: unknown): AttributeData {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    rowVersion: body['rowVersion'] === null ? null : text(body['rowVersion']),
    attributes: list(body['attributes']).map(parseAttribute),
  };
}

const value = (id: string) => `${path}/values/${encodeURIComponent(id)}`;
const written = async (method: 'POST' | 'PUT', url: string, body: unknown) => parseAttributes(await (await sendJson(method, url, body)).json());

export const loadAttributes = async (signal?: AbortSignal) => parseAttributes(await getJson(path, signal));
export const loadValueHistory = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${value(id)}/history`, signal));

/** `id` null adds a new value. Every write answers with the whole list under its new version. */
export const saveValue = (id: string | null, periodId: string, rowVersion: string | null, draft: ValueDraft) =>
  written(id ? 'PUT' : 'POST', id ? value(id) : `${path}/values`, { periodId, rowVersion, ...draft });
export const changeValueStatus = (id: string, periodId: string, rowVersion: string | null, status: CenterStatus) =>
  written('POST', `${value(id)}/status`, { periodId, rowVersion, status });
export const deleteValue = (id: string, periodId: string, rowVersion: string | null) =>
  written('POST', `${value(id)}/delete`, { periodId, rowVersion });

export async function importValues(periodId: string, rowVersion: string | null, file: File): Promise<number> {
  const content = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '');
    reader.onerror = () => reject(new Error('file_read_failed'));
    reader.readAsDataURL(file);
  });
  const after = await written('POST', `${path}/import`, { periodId, rowVersion, content });
  return after.attributes.reduce((sum, attribute) => sum + attribute.values.length, 0);
}

export const maxExportSelection = 100;
export const attributeExportUrl = (ids: readonly string[]) =>
  apiUrl(`${path}/export${ids.length ? `?${ids.map((id) => `id=${encodeURIComponent(id)}`).join('&')}` : ''}`);
export const attributeTemplateUrl = () => apiUrl(`${path}/import-template`);

export function attributeErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['attributeValue'];
    if (validation) return validation;
    if (reason.problemCode === 'inventory_settings_not_saved') return ['ابتدا «تنظیمات کدینگ کالا و انبار» این دوره مالی را ذخیره کنید.'];
    if (reason.problemCode === 'inventory_attribute_value_has_children') return ['زیرمجموعه دارد؛ ابتدا آن‌ها را حذف کنید.'];
  }
  return storageErrors(reason, writing);
}
