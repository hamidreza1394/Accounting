import { useEffect, useRef } from 'react';

/**
 * Tabs stay mounted while hidden, so a list must hear that another tab changed the data.
 * In memory only: a refresh loads everything again anyway.
 */
const listeners = new Set<() => void>();

export function storageChanged(): void {
  for (const listener of [...listeners]) listener();
}

export function useStorageChanges(listener: () => void): void {
  const latest = useRef(listener);
  latest.current = listener;
  useEffect(() => {
    const run = () => latest.current();
    listeners.add(run);
    return () => void listeners.delete(run);
  }, []);
}
