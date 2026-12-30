import { afterEach, describe, expect, it } from 'vitest';
import { loadUserPreferences, savePreferences } from '../storage/listModel';

afterEach(() => window.localStorage.clear());

describe('loadUserPreferences', () => {
  it('does not hand one user the columns another left in this browser', () => {
    const ids = ['code', 'name'];
    const mine = loadUserPreferences('k', 'first', ids, []);
    savePreferences('k', { ...mine, order: ['name', 'code'], hidden: ['code'] });

    expect(loadUserPreferences('k', 'first', ids, []).hidden).toEqual(['code']);
    const other = loadUserPreferences('k', 'second', ids, []);
    expect(other.order).toEqual(ids);
    expect(other.hidden).toEqual([]);
  });
});
