import { getJson, sendJson } from '@/api/client';
import { newKey, type Attribute, type CodeKind, type CodingSettings, type Layer, type SettingsSnapshot } from './model';
import { inventoryCopy } from './copy';

const path = '/inventory/settings';
export const requestTimeoutMs = 30_000;

/** The server answered with something that is not the documented shape. */
export class ContractError extends Error {
  constructor() {
    super(inventoryCopy.errors.unreadableAnswer);
    this.name = 'ContractError';
  }
}

/** No answer within {@link requestTimeoutMs}; for a save the outcome is unknown. */
export class TimeoutError extends Error {
  constructor() {
    super('timeout');
    this.name = 'TimeoutError';
  }
}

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
function kind(value: unknown): CodeKind {
  if (value !== 'numeric' && value !== 'alpha' && value !== 'alphanumeric') throw new ContractError();
  return value;
}
const optionalText = (value: unknown): string | null => (value === null || value === undefined ? null : text(value));

function layer(value: unknown): Layer {
  const item = record(value);
  return { key: newKey(), id: optionalText(item['id']), title: text(item['title']), kind: kind(item['kind']), length: int(item['length']) };
}

function attribute(value: unknown): Attribute {
  const item = record(value);
  return {
    ...layer(item),
    isTree: flag(item['isTree']),
    values: list(item['values'] ?? []).map((entry) => {
      const row = record(entry);
      return { key: newKey(), id: optionalText(row['id']), title: text(row['title']), code: text(row['code']) };
    }),
    levels: list(item['levels'] ?? []).map(layer),
  };
}

export function parseSnapshot(value: unknown): SettingsSnapshot {
  const body = record(value);
  const settings = record(body['settings']);
  const serial = record(settings['itemSerial']);
  const rules = record(settings['rules']);
  return {
    settings: {
      separator: text(settings['separator']),
      autoCode: flag(settings['autoCode']),
      itemSerial: { enabled: flag(serial['enabled']), kind: kind(serial['kind']), length: int(serial['length']) },
      warehouseCodeLength: int(settings['warehouseCodeLength']),
      storageCenterCodeLength: int(settings['storageCenterCodeLength']),
      rules: {
        allowManualCode: flag(rules['allowManualCode']),
        uniqueName: flag(rules['uniqueName']),
        uniqueLatinName: flag(rules['uniqueLatinName']),
        allowRenameWithTransactions: flag(rules['allowRenameWithTransactions']),
        lastLayerOnly: flag(rules['lastLayerOnly']),
      },
      layers: list(settings['layers']).map(layer),
      attributes: list(settings['attributes']).map(attribute),
    },
    saved: flag(body['saved']),
    rowVersion: optionalText(body['rowVersion']),
    copiedFromPeriodTitle: optionalText(body['copiedFromPeriodTitle']),
    copiedFromRowVersion: optionalText(body['copiedFromRowVersion']),
    locked: flag(body['locked']),
    lockedAttributeIds: list(body['lockedAttributeIds']).map(text),
    allowsWrites: flag(body['allowsWrites']),
    periodTitle: text(body['periodTitle']),
    periodId: text(body['periodId']),
  };
}

/** The request body: the client-only row keys never leave the browser. */
export function toRequest(settings: CodingSettings, rowVersion: string | null, periodId = '', copiedFromRowVersion: string | null = null): unknown {
  const bare = <T extends { key: string }>({ key: _key, ...rest }: T) => rest;
  return {
    rowVersion,
    periodId,
    copiedFromRowVersion,
    settings: {
      ...settings,
      layers: settings.layers.map(bare),
      attributes: settings.attributes.map((item) => ({
        ...bare(item),
        values: item.isTree ? [] : item.values.map(bare),
        levels: item.isTree ? item.levels.map(bare) : [],
      })),
    },
  };
}

/** Covers the whole exchange, body included; the request itself is aborted when the time is up. */
function withTimeout<T>(work: (signal: AbortSignal) => Promise<T>, outer?: AbortSignal): Promise<T> {
  const controller = new AbortController();
  const abort = () => controller.abort();
  outer?.addEventListener('abort', abort);
  return new Promise<T>((resolve, reject) => {
    const timer = window.setTimeout(() => {
      reject(new TimeoutError());
      abort();
    }, requestTimeoutMs);
    work(controller.signal).then(resolve, reject).finally(() => {
      window.clearTimeout(timer);
      outer?.removeEventListener('abort', abort);
    });
  });
}

export async function loadSettings(signal?: AbortSignal): Promise<SettingsSnapshot> {
  return parseSnapshot(await withTimeout((own) => getJson(path, own), signal));
}

/** The first save of a period creates its settings (POST); later ones edit them (PUT). Each has its own permission. */
export async function saveSettings(settings: CodingSettings, { saved, rowVersion, periodId, copiedFromRowVersion }: SettingsSnapshot): Promise<SettingsSnapshot> {
  return parseSnapshot(await withTimeout(async (signal) => {
    const response = await sendJson(saved ? 'PUT' : 'POST', path, toRequest(settings, rowVersion, periodId, copiedFromRowVersion), signal);
    return response.json() as Promise<unknown>;
  }));
}
