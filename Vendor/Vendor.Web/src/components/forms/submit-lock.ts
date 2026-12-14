import { useCallback, useEffect, useRef, useState } from 'react';

type SubmitLock = {
  /** True while a submit is in flight; bind it to `disabled` on the action buttons. */
  busy: boolean;
  /** Synchronously claims the submit lock; `false` when a submit is already running. */
  acquire: () => boolean;
  /** Releases the lock (call from `finally`). */
  release: () => void;
};

// Single-slot registry (PR-C + review fix): the Vendor UI shows one business form at a time,
// and a pending submit must keep blocking even after its form unmounted — otherwise a draft
// restored in a remounted form would get a fresh, unlocked ref and could send a second POST
// while the first is still running. The release in the old instance's `finally` still unlocks
// the slot for the remounted form.
let inFlight = 0;
const listeners = new Set<() => void>();

function notify() {
  for (const listener of [...listeners]) listener();
}

/** True while any form submit is running (used to keep navigation from racing a save). */
export function hasSubmitInFlight(): boolean {
  return inFlight > 0;
}

/**
 * Submit lock for the Vendor business forms (PR-C). Unlike a plain `busy` state,
 * `acquire()` is synchronous and cannot be raced by two submit events fired in the same
 * tick (double click / Enter + click), so a mutation is never sent twice. The lock is
 * shared across remounts of the same single-form UI, so restoring a draft mid-save can
 * not start a second mutation either.
 */
export function useSubmitLock(): SubmitLock {
  const heldRef = useRef(false);
  // A form that mounts while a submit is still running joins the busy state instead of
  // presenting an enabled (but unowned) submit button.
  const [busy, setBusy] = useState(() => inFlight > 0);

  useEffect(() => {
    const listener = () => {
      if (!heldRef.current) setBusy(inFlight > 0);
    };
    listeners.add(listener);
    // A release may have fired between the first render and this subscription: resync now.
    setBusy(heldRef.current || inFlight > 0);
    return () => {
      listeners.delete(listener);
    };
  }, []);

  const acquire = useCallback(() => {
    if (heldRef.current || inFlight > 0) return false;
    heldRef.current = true;
    inFlight += 1;
    setBusy(true);
    notify();
    return true;
  }, []);

  const release = useCallback(() => {
    if (!heldRef.current) return;
    heldRef.current = false;
    inFlight -= 1;
    setBusy(false);
    notify();
  }, []);

  return { busy, acquire, release };
}
