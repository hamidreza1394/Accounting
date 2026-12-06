import { describe, expect, it } from 'vitest';
import { renderHook, act } from '@testing-library/react';
import { useSubmitLock, hasSubmitInFlight } from './submit-lock';

describe('useSubmitLock', () => {
  it('blocks a second acquire while a submit is running, even in the same tick', () => {
    const { result } = renderHook(() => useSubmitLock());
    expect(result.current.busy).toBe(false);

    let first = false;
    let second = true;
    act(() => {
      // Two synchronous submit events (double click / Enter + click) must not both enter.
      first = result.current.acquire();
      second = result.current.acquire();
    });
    expect(first).toBe(true);
    expect(second).toBe(false);
    expect(result.current.busy).toBe(true);

    act(() => result.current.release());
    expect(result.current.busy).toBe(false);

    let third = false;
    act(() => { third = result.current.acquire(); });
    expect(third).toBe(true);
    act(() => result.current.release());
  });

  it('keeps the lock across a form remount so a restored draft cannot double-submit', () => {
    // The first form starts a submit and unmounts while it is still in flight…
    const first = renderHook(() => useSubmitLock());
    act(() => { expect(first.result.current.acquire()).toBe(true); });
    expect(hasSubmitInFlight()).toBe(true);
    first.unmount();

    // …and the remounted form (restored draft) must join the busy state, not send a 2nd POST.
    const second = renderHook(() => useSubmitLock());
    expect(second.result.current.busy).toBe(true);
    let acquired = true;
    act(() => { acquired = second.result.current.acquire(); });
    expect(acquired).toBe(false);

    // The old instance's `finally` release frees the slot for the remounted form.
    act(() => { first.result.current.release(); });
    expect(second.result.current.busy).toBe(false);
    act(() => { expect(second.result.current.acquire()).toBe(true); });
    act(() => { second.result.current.release(); });
    expect(hasSubmitInFlight()).toBe(false);
  });
});
