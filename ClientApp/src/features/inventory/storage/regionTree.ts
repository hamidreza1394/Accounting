import type { Region } from './api';

export type RegionNode = Region & { depth: number; path: string; hasChildren: boolean };

/** The regions in tree order; `path` is the full name from the root. */
export function regionTree(regions: readonly Region[]): RegionNode[] {
  const result: RegionNode[] = [];
  const walk = (parentId: string | null, depth: number, prefix: string) => {
    for (const item of regions.filter((region) => region.parentId === parentId)) {
      const path = prefix ? `${prefix} / ${item.name}` : item.name;
      result.push({ ...item, depth, path, hasChildren: regions.some((region) => region.parentId === item.id) });
      walk(item.id, depth + 1, path);
    }
  };
  walk(null, 0, '');
  return result;
}
