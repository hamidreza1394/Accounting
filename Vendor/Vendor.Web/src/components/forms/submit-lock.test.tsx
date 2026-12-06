import { describe, expect, it } from 'vitest';
import { renderHook, act } from '@testing-library/react';
import { useSubmitLock } from './submit-lock';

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
});
