/**
 * Server module codes (`CompanyModuleSubsystems` in Domain/CompanyModuleActivation.cs, 1:1 with the licensing
 * `LicenseSubsystemCodes`). Presentation-only: `/me/permissions` decides which of them are effectively enabled
 * (licensed AND activated for the company) and the server enforces every operation again.
 */
export const moduleCodes = {
  finance: 'finance',
  sales: 'sales',
  inventory: 'inventory',
  treasury: 'treasury',
  tradeImport: 'TRADE_IMPORT',
} as const;

export type ModuleCode = (typeof moduleCodes)[keyof typeof moduleCodes];

/**
 * Marks a navigation group of a subsystem that has NO server module code yet (payroll, fixed assets). Nothing can
 * enable it, so it stays hidden (fail-closed) until the server defines its code; no code is invented here.
 */
export const noModuleCode = 'unavailable' as const;

/** What a navigation group is backed by; `undefined` on a group means "not module-backed" (always shown). */
export type NavModule = ModuleCode | typeof noModuleCode;
