import { ApiError, getJson, sendJson } from '@/api/client';
import { ContractError } from '../api';
import { parseHistory, storageErrors, type CenterStatus, type HistoryEntry } from '../storage/api';
import { latinNumber } from '../taxid/api';

const path = '/inventory/goods';
const groupPath = '/inventory/goods-groups';
const lookupPath = '/inventory/goods-lookups';
export const goodsRoute = '/inventory/goods';
export const goodsTreeRoute = '/inventory/goods/tree';

export const valuations = [
  ['average', 'میانگین'],
  ['fifo', 'اولین صادره از اولین وارده (FIFO)'],
  ['specific', 'شناسایی ویژه'],
  ['standard', 'استاندارد'],
] as const;
export const reserveLevels = [
  ['warehouse', 'انبار'],
  ['center', 'مرکز نگهداری'],
  ['none', 'رزرو ندارد'],
] as const;
export const goodsTypes = [
  ['canBuy', 'خریدنی'],
  ['canSell', 'قابل فروش'],
  ['canMake', 'ساختنی'],
  ['isNonStock', 'غیرموجودی'],
] as const;
export const goodsFlags = [
  ['hasSerialNumbers', 'دارای سریال'],
  ['hasExpiryDate', 'تاریخ مصرف'],
  ['reservesByFactor', 'رزرو بر اساس عامل'],
  ['holdsOnReceipt', 'معلق در اسناد ورودی'],
  ['holdsOnIssue', 'معلق در اسناد خروجی'],
] as const;
export const measures = [
  ['length', 'طول'],
  ['width', 'عرض'],
  ['height', 'ارتفاع'],
  ['weight', 'وزن'],
] as const;

export type GoodsSwitch = (typeof goodsTypes)[number][0] | (typeof goodsFlags)[number][0];
const textKeys = [
  'serial', 'title', 'latinTitle', 'externalCode', 'technicalNumber', 'kind', 'valuation', 'reserveLevel', 'taxTitle',
  'technicalSpec', 'otherSpec', 'extra1', 'extra2', 'description',
] as const;
const linkKeys = ['groupId', 'unitId', 'natureId', 'valueClassId', 'taxId', 'taxGroupId', 'makerId'] as const;

/** What the user edits. An unset link or measure is an empty text. */
export type GoodsDraft = Record<(typeof textKeys)[number] | (typeof linkKeys)[number] | (typeof measures)[number][0], string> &
  Record<GoodsSwitch, boolean> & { variants: Variants };
/** `status` is the server's number: 0 active, 1 suspended, 2 inactive. A combination not listed is active with the item's unit. */
export type Combination = { values: string[]; status: number; unitId: string | null };
export type Variants = { attributes: { attributeId: string; values: string[] }[]; combinations: Combination[] };
export type AttributeValue = { id: string; parentId: string | null; code: string; title: string; isActive: boolean; isGroup: boolean };
export type AttributeOption = { id: string; title: string; values: AttributeValue[] };
export const maxCombinations = 200;
export const combinationStatuses = [{ id: '0', title: 'فعال' }, { id: '1', title: 'معلق' }, { id: '2', title: 'غیرفعال' }];
export type Goods = GoodsDraft & {
  id: string;
  code: string;
  status: CenterStatus;
  statusReason: string;
  updatedAtUtc: string;
  rowVersion: string;
};
export type Option = { id: string; title: string; isActive: boolean };
export type GoodsData = {
  periodId: string;
  allowsWrites: boolean;
  settingsSaved: boolean;
  serialEnabled: boolean;
  manualCodeAllowed: boolean;
  items: Goods[];
  units: Option[];
  taxIds: Option[];
  attributes: AttributeOption[];
};
export type GoodsGroup = {
  id: string;
  parentId: string | null;
  level: number;
  code: string;
  title: string;
  latinTitle: string;
  isLastLayer: boolean;
  isActive: boolean;
  rowVersion: string;
};
export type GoodsLayer = { title: string; kind: string; length: number };
export type GroupData = {
  periodId: string;
  allowsWrites: boolean;
  settingsSaved: boolean;
  separator: string;
  layers: GoodsLayer[];
  groups: GoodsGroup[];
};
export type LookupKind = 'nature' | 'tax-group' | 'value-class' | 'maker';
export type Lookup = Option & { kind: LookupKind; rowVersion: string };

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
function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new ContractError();
  return value;
}
function count(value: unknown): number {
  if (typeof value !== 'number') throw new ContractError();
  return value;
}
const link = (value: unknown) => (value === null ? '' : text(value));
const measure = (value: unknown) => (value === null ? '' : String(count(value)));

function parseStatus(value: unknown): CenterStatus {
  if (value !== 'active' && value !== 'suspended' && value !== 'inactive') throw new ContractError();
  return value;
}

function parseVariants(value: unknown): Variants {
  const body = record(value);
  return {
    attributes: list(body['attributes']).map((entry) => {
      const chosen = record(entry);
      return { attributeId: text(chosen['attributeId']), values: list(chosen['values']).map(text) };
    }),
    combinations: list(body['combinations']).map((entry) => {
      const combination = record(entry);
      return {
        values: list(combination['values']).map(text),
        status: count(combination['status']),
        unitId: combination['unitId'] === null ? null : text(combination['unitId']),
      };
    }),
  };
}

const parseAttribute = (value: unknown): AttributeOption => {
  const option = record(value);
  return {
    id: text(option['id']),
    title: text(option['title']),
    values: list(option['values']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        parentId: item['parentId'] === null ? null : text(item['parentId']),
        code: text(item['code']),
        title: text(item['title']),
        isActive: flag(item['isActive']),
        isGroup: flag(item['isGroup']),
      };
    }),
  };
};

function parseGoods(value: unknown): Goods {
  const item = record(value);
  const draft = {} as GoodsDraft;
  for (const key of textKeys) draft[key] = text(item[key]);
  for (const key of linkKeys) draft[key] = link(item[key]);
  for (const [key] of measures) draft[key] = measure(item[key]);
  for (const [key] of [...goodsTypes, ...goodsFlags]) draft[key] = flag(item[key]);
  return {
    ...draft,
    variants: parseVariants(item['variants']),
    id: text(item['id']),
    code: text(item['code']),
    status: parseStatus(item['status']),
    statusReason: text(item['statusReason']),
    updatedAtUtc: text(item['updatedAtUtc']),
    rowVersion: text(item['rowVersion']),
  };
}

const parseOption = (value: unknown): Option => {
  const item = record(value);
  return { id: text(item['id']), title: text(item['title']), isActive: flag(item['isActive']) };
};

function parseData(value: unknown): GoodsData {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    settingsSaved: flag(body['settingsSaved']),
    serialEnabled: flag(body['serialEnabled']),
    manualCodeAllowed: flag(body['manualCodeAllowed']),
    items: list(body['items']).map(parseGoods),
    units: list(body['units']).map(parseOption),
    taxIds: list(body['taxIds']).map(parseOption),
    attributes: list(body['attributes']).map(parseAttribute),
  };
}

function parseGroups(value: unknown): GroupData {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    settingsSaved: flag(body['settingsSaved']),
    separator: text(body['separator']),
    layers: list(body['layers']).map((entry) => {
      const layer = record(entry);
      return { title: text(layer['title']), kind: text(layer['kind']), length: count(layer['length']) };
    }),
    groups: list(body['groups']).map((entry) => {
      const group = record(entry);
      return {
        id: text(group['id']),
        parentId: group['parentId'] === null ? null : text(group['parentId']),
        level: count(group['level']),
        code: text(group['code']),
        title: text(group['title']),
        latinTitle: text(group['latinTitle']),
        isLastLayer: flag(group['isLastLayer']),
        isActive: flag(group['isActive']),
        rowVersion: text(group['rowVersion']),
      };
    }),
  };
}

function parseLookups(value: unknown): Lookup[] {
  return list(record(value)['items']).map((entry) => {
    const item = record(entry);
    const kind = text(item['kind']);
    if (kind !== 'nature' && kind !== 'tax-group' && kind !== 'value-class' && kind !== 'maker') throw new ContractError();
    return { ...parseOption(entry), kind, rowVersion: text(item['rowVersion']) };
  });
}

const one = (base: string, id: string) => `${base}/${encodeURIComponent(id)}`;

export const loadGoods = async (signal?: AbortSignal) => parseData(await getJson(path, signal));
export const loadGroups = async (signal?: AbortSignal) => parseGroups(await getJson(groupPath, signal));
export const loadLookups = async (signal?: AbortSignal) => parseLookups(await getJson(lookupPath, signal));
export const loadGoodsHistory = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${one(path, id)}/history`, signal));

const orNull = (value: string) => value || null;
const numberOrNull = (value: string) => (value.trim() === '' ? null : Number(latinNumber(value)));

/** `id` null creates the item under `createId`, so a repeated create cannot make a second one. */
export async function saveGoods(id: string | null, periodId: string, rowVersion: string | null, draft: GoodsDraft, createId: string): Promise<GoodsData> {
  const body: Json = { periodId, id: id ? null : createId, rowVersion };
  for (const key of textKeys) body[key] = draft[key];
  for (const key of linkKeys) body[key] = orNull(draft[key]);
  for (const [key] of measures) body[key] = numberOrNull(draft[key]);
  for (const [key] of [...goodsTypes, ...goodsFlags]) body[key] = draft[key];
  body['variants'] = draft.variants;
  return parseData(await (await sendJson(id ? 'PUT' : 'POST', id ? one(path, id) : path, body)).json());
}

export async function changeGoodsStatus(id: string, periodId: string, rowVersion: string, status: CenterStatus, reason: string): Promise<GoodsData> {
  return parseData(await (await sendJson('POST', `${one(path, id)}/status`, { periodId, rowVersion, status, reason })).json());
}

export async function deleteGoods(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${one(path, id)}/delete`, { periodId, rowVersion });
}

export type GroupDraft = { code: string; title: string; latinTitle: string; isLastLayer: boolean };

export async function saveGroup(
  id: string | null,
  periodId: string,
  rowVersion: string | null,
  parentId: string | null,
  draft: GroupDraft,
  createId: string,
): Promise<GroupData> {
  const body = { periodId, id: id ? null : createId, parentId, rowVersion, ...draft };
  return parseGroups(await (await sendJson(id ? 'PUT' : 'POST', id ? one(groupPath, id) : groupPath, body)).json());
}

export async function changeGroupStatus(id: string, periodId: string, rowVersion: string, isActive: boolean): Promise<GroupData> {
  return parseGroups(await (await sendJson('POST', `${one(groupPath, id)}/status`, { periodId, rowVersion, isActive })).json());
}

export async function deleteGroup(id: string, periodId: string, rowVersion: string): Promise<GroupData> {
  return parseGroups(await (await sendJson('POST', `${one(groupPath, id)}/delete`, { periodId, rowVersion })).json());
}

export async function saveLookup(
  id: string | null,
  periodId: string,
  rowVersion: string,
  value: { kind: LookupKind; title: string; isActive: boolean },
  createId: string,
): Promise<Lookup[]> {
  const body = { periodId, id: id ? null : createId, rowVersion, ...value };
  return parseLookups(await (await sendJson(id ? 'PUT' : 'POST', id ? one(lookupPath, id) : lookupPath, body)).json());
}

/** The group and its ancestors, root first. */
/** One lookup per loaded list, shared by every row and tree node that asks for a path. */
const groupsById = new WeakMap<readonly GoodsGroup[], ReadonlyMap<string, GoodsGroup>>();

export function groupChain(groups: readonly GoodsGroup[], id: string): GoodsGroup[] {
  let byId = groupsById.get(groups);
  if (!byId) groupsById.set(groups, (byId = new Map(groups.map((group) => [group.id, group]))));
  const chain: GoodsGroup[] = [];
  for (let group = byId.get(id); group; group = group.parentId ? byId.get(group.parentId) : undefined) chain.unshift(group);
  return chain;
}

export const groupPathText = (groups: readonly GoodsGroup[], id: string) =>
  groupChain(groups, id).map((group) => group.title).join(' ‹ ');
export const groupCode = (data: Pick<GroupData, 'groups' | 'separator'>, id: string) =>
  groupChain(data.groups, id).map((group) => group.code).join(data.separator);

export function goodsErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['goods'] ?? reason.fieldErrors?.['goodsGroup'];
    if (validation) return validation;
    // The server names the record that is in the way, so its own words are shown.
    if (reason.problemCode?.startsWith('inventory_goods_')) return [reason.message];
  }
  return storageErrors(reason, writing);
}
