import { afterEach, describe, expect, it, vi } from 'vitest';
import { renderHook } from '@testing-library/react';
import { clearUnsavedChanges, hasUnsavedChanges, useUnsavedChanges, useUnsavedChangesCount } from './unsavedChanges';

afterEach(() => {
  clearUnsavedChanges();
  vi.restoreAllMocks();
});

describe('unsaved changes registry', () => {
  it('aggregates every dirty form and clears its registration on unmount', () => {
    const first = renderHook(({ dirty }) => useUnsavedChanges(dirty), { initialProps: { dirty: false } });
    expect(hasUnsavedChanges()).toBe(false);

    first.rerender({ dirty: true });
    expect(hasUnsavedChanges()).toBe(true);

    const second = renderHook(() => useUnsavedChanges(true));
    first.rerender({ dirty: false });
    // The second form is still dirty, so the aggregate must stay true.
    expect(hasUnsavedChanges()).toBe(true);

    second.unmount();
    expect(hasUnsavedChanges()).toBe(false);
    first.unmount();
  });

  it('guards the browser exit with beforeunload only while the form is dirty', () => {
    const { rerender, unmount } = renderHook(({ dirty }) => useUnsavedChanges(dirty), { initialProps: { dirty: false } });

    let event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);

    rerender({ dirty: true });
    event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);

    rerender({ dirty: false });
    event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);

    unmount();
  });

  it('publishes a reactive count that guard dialogs can render from', () => {
    const watcher = renderHook(() => useUnsavedChangesCount());
    expect(watcher.result.current).toBe(0);

    const form = renderHook(({ dirty }) => useUnsavedChanges(dirty), { initialProps: { dirty: true } });
    expect(watcher.result.current).toBe(1);

    form.rerender({ dirty: false });
    expect(watcher.result.current).toBe(0);
  });
});
