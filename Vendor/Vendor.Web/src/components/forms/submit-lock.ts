import { useCallback, useRef, useState } from 'react';

type SubmitLock = {
  /** True while a submit is in flight; bind it to `disabled` on the action buttons. */
  busy: boolean;
  /** Synchronously claims the submit lock; `false` when a submit is already running. */
  acquire: () => boolean;
  /** Releases the lock (call from `finally`). */
  release: () => void;
};

/**
 * Ref-based submit lock for the Vendor business forms (PR-C). Unlike a plain `busy` state,
 * `acquire()` is synchronous and cannot be raced by two submit events fired in the same
 * tick (double click / Enter + click), so a mutation is never sent twice.
 */
export function useSubmitLock(): SubmitLock {
  const lockRef = useRef(false);
  const [busy, setBusy] = useState(false);

  const acquire = useCallback(() => {
    if (lockRef.current) return false;
    lockRef.current = true;
    setBusy(true);
    return true;
  }, []);

  const release = useCallback(() => {
    lockRef.current = false;
    setBusy(false);
  }, []);

  return { busy, acquire, release };
}
