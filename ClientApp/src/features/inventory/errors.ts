import { ApiError } from '@/api/client';
import { isNetworkFailure } from '@/api/errorContract';
import { ContractError, TimeoutError } from './api';
import { inventoryCopy } from './copy';

const byCode: Record<string, string> = {
  inventory_concurrency_conflict: inventoryCopy.errors.concurrency,
  inventory_structure_locked: inventoryCopy.errors.structureLocked,
  inventory_request_too_large: inventoryCopy.errors.tooLarge,
  inventory_context_changed: inventoryCopy.errors.contextChanged,
  module_unavailable: inventoryCopy.errors.moduleUnavailable,
  module_period_read_only: inventoryCopy.errors.periodReadOnly,
  module_context_required: inventoryCopy.errors.contextRequired,
  module_evaluation_failed: inventoryCopy.errors.evaluationFailed,
};

const offline = (): boolean => typeof navigator !== 'undefined' && navigator.onLine === false;

export const offlineBeforeSend = inventoryCopy.errors.offlineBeforeSend;

export const contextChanged = byCode['inventory_context_changed'] as string;

/** The most precise Persian reason that can be proven from the failure; never a browser or server internal text. */
export function errorMessages(reason: unknown, action: 'load' | 'save'): string[] {
  // An unreadable answer to a save says nothing about whether it was stored.
  if (reason instanceof TimeoutError || (action === 'save' && (reason instanceof ContractError || reason instanceof SyntaxError))) {
    return [
      action === 'save'
        ? inventoryCopy.errors.saveOutcomeUnknown
        : inventoryCopy.errors.loadTimeout,
    ];
  }
  if (reason instanceof ContractError) return [reason.message];
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['settings'];
    if (validation) return validation;
    const known = reason.problemCode ? byCode[reason.problemCode] : undefined;
    if (known) return [known];
    // The server message names the locked attribute.
    if (reason.problemCode === 'inventory_attribute_locked') return [reason.message];
    if (reason.status === 403) {
      return [action === 'save' ? inventoryCopy.errors.cannotSave : inventoryCopy.errors.cannotView];
    }
    if (reason.status >= 500) return [inventoryCopy.errors.server];
    if (reason.status === 429) return [inventoryCopy.errors.tooManyRequests];
    return [reason.message];
  }
  if (isNetworkFailure(reason)) {
    if (action === 'save') return [inventoryCopy.errors.connectionLostOnSave];
    return [offline() ? inventoryCopy.errors.offline : inventoryCopy.errors.unreachable];
  }
  return [action === 'save' ? inventoryCopy.errors.saveFailed : inventoryCopy.errors.loadFailed];
}
