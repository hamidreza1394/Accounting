import { useEffect, useId, useSyncExternalStore } from 'react';

/**
 * Registry of forms holding edits that are not persisted yet (PR-C, Unsaved Changes Guard).
 *
 * Forms register through `useUnsavedChanges`; navigation hosts (the setup wizard's step
 * controls, the App section switcher) read the aggregate before leaving, and every dirty
 * registration also guards the browser `beforeunload` exit. The store is module-level on
 * purpose: forms unmount and remount across wizard steps and section switches, and the
 * guard must outlive any single component tree.
 */

const dirtyKeys = new Set<string>();
const listeners = new Set<() => void>();

function emit() {
  for (const listener of [...listeners]) listener();
}

/** Marks `key` dirty/clean. Used by `useUnsavedChanges`; exported for tests. */
export function setUnsavedDirty(key: string, dirty: boolean): void {
  const had = dirtyKeys.has(key);
  if (dirty && !had) {
    dirtyKeys.add(key);
    emit();
  } else if (!dirty && had) {
    dirtyKeys.delete(key);
    emit();
  }
}

/** True when at least one form currently holds unsaved changes. */
export function hasUnsavedChanges(): boolean {
  return dirtyKeys.size > 0;
}

/** Clears every registration (test isolation). */
export function clearUnsavedChanges(): void {
  if (dirtyKeys.size > 0) {
    dirtyKeys.clear();
    emit();
  }
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function snapshot(): number {
  return dirtyKeys.size;
}

/** Reactive count of dirty registrations (drives guard dialogs). */
export function useUnsavedChangesCount(): number {
  return useSyncExternalStore(subscribe, snapshot, snapshot);
}

/**
 * Registers the caller form's dirty state while mounted and, while dirty, asks the browser
 * to confirm before the page is exited (`beforeunload`). `key` is auto-generated, so any
 * number of form instances can coexist (including hidden wizard steps kept for drafts).
 */
export function useUnsavedChanges(dirty: boolean, providedKey?: string): void {
  const autoKey = useId();
  const key = providedKey ?? `unsaved-${autoKey}`;
  useEffect(() => {
    setUnsavedDirty(key, dirty);
    return () => setUnsavedDirty(key, false);
  }, [dirty, key]);

  useEffect(() => {
    if (!dirty) return undefined;
    const handler = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      // Legacy browsers only show the native prompt when returnValue is set.
      event.returnValue = '';
    };
    window.addEventListener('beforeunload', handler);
    return () => window.removeEventListener('beforeunload', handler);
  }, [dirty]);
}
