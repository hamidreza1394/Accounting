import type { Attribute, AttributeValue } from './api';
import type { CodeKind } from '../model';

/** The values from the first level down to this one. */
export function chain(attribute: Attribute, id: string | null): AttributeValue[] {
  const found: AttributeValue[] = [];
  for (let next = id; next !== null && found.length <= attribute.values.length;) {
    const value = attribute.values.find((entry) => entry.id === next);
    if (!value) break;
    found.unshift(value);
    next = value.parentId;
  }
  return found;
}

export const depthCount = (attribute: Attribute) => (attribute.isTree && attribute.levels.length > 0 ? attribute.levels.length : 1);

/** Title, kind and length of the codes of a level (1 based). */
export function levelOf(attribute: Attribute, level: number): { title: string; kind: CodeKind; length: number } {
  return (attribute.isTree ? attribute.levels[level - 1] : undefined) ?? { title: 'مقدار', kind: attribute.kind, length: attribute.length };
}

export const children = (attribute: Attribute, id: string | null) => attribute.values.filter((value) => value.parentId === id);

export const pathTitle = (attribute: Attribute, id: string | null) =>
  chain(attribute, id)
    .map((value) => value.title)
    .join(' ‹ ');

export const fullCode = (attribute: Attribute, id: string | null) =>
  chain(attribute, id)
    .map((value) => value.code)
    .join('');

/** Values that can take a child: groups above the deepest level. */
export const parents = (attribute: Attribute) =>
  attribute.isTree
    ? attribute.values.filter((value) => value.isGroup && chain(attribute, value.id).length < attribute.levels.length)
    : [];

export function findValue(attributes: readonly Attribute[], id: string): { attribute: Attribute; value: AttributeValue } | null {
  for (const attribute of attributes) {
    const value = attribute.values.find((entry) => entry.id === id);
    if (value) return { attribute, value };
  }
  return null;
}

/** The next number after the siblings; letters are left to the user. */
export function nextCode(siblings: readonly AttributeValue[], kind: CodeKind, length: number): string {
  if (kind !== 'numeric') return '';
  const used = siblings.map((value) => Number(value.code)).filter(Number.isInteger);
  const next = String(Math.max(0, ...used) + 1);
  return next.length > length ? '' : next.padStart(length, '0');
}
