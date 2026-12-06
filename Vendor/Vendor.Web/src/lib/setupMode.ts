import { createContext, useContext } from 'react';

/**
 * Quick / Advanced setup mode (PR-D). Purely presentational: it decides how much OPTIONAL
 * information the forms show. It never skips, hides or relaxes a server-evidence step
 * (issuance, provisioning, ACK) and it is not sent to the server.
 */
export type SetupMode = 'quick' | 'advanced';

export const DEFAULT_SETUP_MODE: SetupMode = 'quick';
export const SETUP_MODE_STORAGE_KEY = 'vendor.setup.mode';

export function isSetupMode(value: unknown): value is SetupMode {
  return value === 'quick' || value === 'advanced';
}

/** Reads the non-sensitive browser preference; anything unknown or unreadable falls back to Quick. */
export function readSetupMode(): SetupMode {
  try {
    const stored = window.localStorage.getItem(SETUP_MODE_STORAGE_KEY);
    return isSetupMode(stored) ? stored : DEFAULT_SETUP_MODE;
  } catch {
    return DEFAULT_SETUP_MODE;
  }
}

/** Stores only the literal mode name (no identifiers, no PII). Storage failures are ignored. */
export function writeSetupMode(mode: SetupMode): void {
  try {
    window.localStorage.setItem(SETUP_MODE_STORAGE_KEY, mode);
  } catch {
    // Restricted storage: the mode simply stays for this page session.
  }
}

/** `null` outside the setup wizard: standalone forms keep their PR-C behaviour. */
export const SetupModeContext = createContext<SetupMode | null>(null);

export function useSetupMode(): SetupMode | null {
  return useContext(SetupModeContext);
}
