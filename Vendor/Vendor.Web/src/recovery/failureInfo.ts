export interface DatabaseFailureInfo {
  code: string;
  userMessage: string;
  suggestedAction: string;
  correlationId?: string;
}

const DB_CODE_PREFIXES = [
  'database_',
  'schema_',
  'migration_',
  'ddl_',
  'network_',
  'connection_',
  'destructive_',
];
const LEGACY_SCHEMA_CODES = new Set([
  'schema_update_required',
  'schema_review_required',
  'schema_update_in_progress',
]);

const DEFAULT_USER_MESSAGE =
  'اتصال یا ساختار دیتابیس Vendor قابل استفاده نیست؛ اتصال دیتابیس یا مجوزهای آن را بررسی و بازیابی کنید.';
const DEFAULT_SUGGESTED_ACTION =
  'ویزارد بازیابی اتصال دیتابیس را فقط از مرورگر همین سرور (localhost) و با کد امنیتی چاپ‌شده در کنسول سرویس باز کنید.';

/**
 * Recognises ONLY real structured database/schema/migration failure responses (status 5xx with a stable
 * catalog errorCode/code). Legacy { error: 'schema_update_required' } payloads without errorCode return null
 * so their existing Persian InlineAlert is preserved without ever showing raw legacy codes.
 * Never reads SQL raw text (detail), never uses connection strings or passwords.
 */
export function parseDatabaseFailure(
  status: number,
  payload: unknown,
  headerCorrelationId?: string | null,
): DatabaseFailureInfo | null {
  if (!(status >= 500 && status < 600)) return null;
  if (payload === null || typeof payload !== 'object' || Array.isArray(payload)) return null;

  const record = payload as Record<string, unknown>;
  const errorCodeField = typeof record.errorCode === 'string' ? record.errorCode.trim() : '';
  const codeField = typeof record.code === 'string' ? record.code.trim() : '';
  const code = errorCodeField || codeField;
  if (!code || LEGACY_SCHEMA_CODES.has(code) || !DB_CODE_PREFIXES.some(prefix => code.startsWith(prefix))) return null;

  const userMessage =
    typeof record.userMessage === 'string' && record.userMessage.trim().length > 0
      ? record.userMessage
      : DEFAULT_USER_MESSAGE;
  const suggestedAction =
    typeof record.suggestedAction === 'string' && record.suggestedAction.trim().length > 0
      ? record.suggestedAction
      : DEFAULT_SUGGESTED_ACTION;

  const bodyCorrelation =
    typeof record.correlationId === 'string' && record.correlationId.trim().length > 0
      ? record.correlationId
      : undefined;
  const headerCorrelation =
    typeof headerCorrelationId === 'string' && headerCorrelationId.trim().length > 0
      ? headerCorrelationId
      : undefined;
  const correlationId = bodyCorrelation ?? headerCorrelation;

  return correlationId ? { code, userMessage, suggestedAction, correlationId } : { code, userMessage, suggestedAction };
}
