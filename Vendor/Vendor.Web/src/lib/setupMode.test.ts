import { afterEach, describe, expect, it, vi } from 'vitest';
import { DEFAULT_SETUP_MODE, SETUP_MODE_STORAGE_KEY, readSetupMode, writeSetupMode } from './setupMode';

afterEach(() => {
  window.localStorage.clear();
  vi.restoreAllMocks();
});

describe('setup mode preference', () => {
  it('defaults to Quick and ignores unknown stored values', () => {
    expect(DEFAULT_SETUP_MODE).toBe('quick');
    expect(readSetupMode()).toBe('quick');
    window.localStorage.setItem(SETUP_MODE_STORAGE_KEY, 'something-else');
    expect(readSetupMode()).toBe('quick');
  });

  it('stores only the literal mode name', () => {
    writeSetupMode('advanced');
    expect(readSetupMode()).toBe('advanced');
    expect(window.localStorage.length).toBe(1);
    expect(window.localStorage.getItem(SETUP_MODE_STORAGE_KEY)).toBe('advanced');
  });

  it('survives unavailable storage', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('denied'); });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('denied'); });
    expect(readSetupMode()).toBe('quick');
    expect(() => writeSetupMode('advanced')).not.toThrow();
  });
});
