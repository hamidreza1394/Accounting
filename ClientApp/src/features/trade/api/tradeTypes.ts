// Real DTOs of the Trade API, copied field by field from
// `Modules/Trade/Trade.Application/Parties/PartyDtos.cs`, `Server/Api/Trade/TradeEndpoints.cs` and
// `TradeReferenceEndpoints.cs`. Nothing is invented: when the backend grows, this file grows with it.
// Roles arrive as the NAMES of the `PartyRole` enum; the Persian labels live in `lib/tradeLabels.ts`.

/** Thrown when a response does not match the documented contract; the page shows an error state. */
export class TradeContractError extends Error {
  constructor(part: string) {
    super(`Trade API contract mismatch: ${part}`);
    this.name = 'TradeContractError';
  }
}

/** The members of `Faranou.Modules.Trade.Domain.Parties.PartyRole`, in enum order (the exact names the API speaks). */
export const partyRoles = [
  'Importer',
  'Seller',
  'FxBroker',
  'Carrier',
  'Bank',
  'Beneficiary',
  'Inspector',
  'VesselAgent',
  'LivestockSupport',
] as const;
export type PartyRole = (typeof partyRoles)[number];

export type TradeAccessMode = 'ReadWrite' | 'ReadOnly';

/** `GET /trade/capabilities`: the Trade permission codes of the ACTIVE company (empty unless `available`). */
export type TradeCapabilities = {
  available: boolean;
  accessMode: TradeAccessMode;
  permissions: readonly string[];
  /** True only while the temporary Development-only commercial-license bypass of Trade is active (server-controlled hint). */
  developmentBypass: boolean;
};

export type PartyListItem = {
  id: string;
  code: string;
  legalName: string;
  displayName: string | null;
  countryCode: string | null;
  isActive: boolean;
  roles: readonly PartyRole[];
  rowVersion: string;
};

export type PartyListResponse = { items: readonly PartyListItem[]; page: number; pageSize: number; totalCount: number };

export type PartyDetail = PartyListItem & {
  /** Only the detail DTO carries it; it must never reach a URL, a log or an error text. */
  legalIdentifier: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
};

export type CountryRef = { code: string; nameFa: string; nameEn: string };

/** A unit of measure of the reference list (`GET /trade/reference/units`). */
export type UnitRef = { code: string; nameFa: string; nameEn: string };

/** Mirrors `ProductListItem` (`Modules/Trade/Trade.Application/Products/ProductDtos.cs`). */
export type ProductListItem = {
  id: string;
  code: string;
  name: string;
  productGroupCode: string | null;
  /** Text on purpose: formatting and leading zeroes matter. */
  hsCode: string | null;
  baseUnitCode: string;
  isActive: boolean;
};

export type ProductListResponse = { items: readonly ProductListItem[]; page: number; pageSize: number; totalCount: number };

/** The detail adds the row version (base64, for the concurrency token) and the audit instants; no user ids. */
export type ProductDetail = ProductListItem & {
  rowVersion: string;
  createdAtUtc: string;
  updatedAtUtc: string | null;
};

/** The create/update body. `isActive` is not editable (D-083); `rowVersion` (base64) is mandatory on update only. */
export type ProductWriteBody = {
  code: string;
  name: string;
  productGroupCode: string | null;
  hsCode: string | null;
  baseUnitCode: string;
};

/** The create/update body. `rowVersion` (base64) is mandatory on update only. */
export type PartyWriteBody = {
  code: string;
  legalName: string;
  displayName: string | null;
  legalIdentifier: string | null;
  countryCode: string | null;
  roles: readonly PartyRole[];
};

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function asObject(value: unknown, what: string): Record<string, unknown> {
  if (!isObject(value)) throw new TradeContractError(what);
  return value;
}

function readString(value: Record<string, unknown>, key: string, what: string): string {
  const field = value[key];
  if (typeof field !== 'string' || field === '') throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readOptionalString(value: Record<string, unknown>, key: string, what: string): string | null {
  const field = value[key];
  if (field === null || field === undefined) return null;
  if (typeof field !== 'string') throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readBoolean(value: Record<string, unknown>, key: string, what: string): boolean {
  const field = value[key];
  if (typeof field !== 'boolean') throw new TradeContractError(`${what}.${key}`);
  return field;
}

/** Missing key reads as false (older servers), a present key must be a real boolean. */
function readOptionalBoolean(value: Record<string, unknown>, key: string, what: string): boolean {
  const field = value[key];
  if (field === undefined || field === null) return false;
  if (typeof field !== 'boolean') throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readInt(value: Record<string, unknown>, key: string, what: string): number {
  const field = value[key];
  if (typeof field !== 'number' || !Number.isInteger(field)) throw new TradeContractError(`${what}.${key}`);
  return field;
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function readGuid(value: Record<string, unknown>, key: string, what: string): string {
  const field = readString(value, key, what);
  if (!guidPattern.test(field)) throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readInstant(value: Record<string, unknown>, key: string, what: string): string {
  const field = readString(value, key, what);
  if (Number.isNaN(new Date(field).getTime())) throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readOptionalInstant(value: Record<string, unknown>, key: string, what: string): string | null {
  const field = value[key];
  if (field === null || field === undefined) return null;
  if (typeof field !== 'string' || Number.isNaN(new Date(field).getTime())) throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readRoles(value: Record<string, unknown>, what: string): readonly PartyRole[] {
  const field = value['roles'];
  if (!Array.isArray(field)) throw new TradeContractError(`${what}.roles`);
  return field.map((role): PartyRole => {
    if (typeof role !== 'string' || !(partyRoles as readonly string[]).includes(role)) throw new TradeContractError(`${what}.roles`);
    return role as PartyRole;
  });
}

export function parseTradeCapabilities(body: unknown): TradeCapabilities {
  const what = 'capabilities';
  const value = asObject(body, what);
  const mode = readString(value, 'accessMode', what);
  if (mode !== 'ReadWrite' && mode !== 'ReadOnly') throw new TradeContractError(`${what}.accessMode`);
  const permissions = value['permissions'];
  if (!Array.isArray(permissions) || permissions.some((code) => typeof code !== 'string')) {
    throw new TradeContractError(`${what}.permissions`);
  }
  return {
    available: readBoolean(value, 'available', what),
    accessMode: mode,
    permissions: permissions as string[],
    developmentBypass: readOptionalBoolean(value, 'developmentBypass', what),
  };
}

function parsePartyListItem(body: unknown, what: string): PartyListItem {
  const value = asObject(body, what);
  return {
    id: readGuid(value, 'id', what),
    code: readString(value, 'code', what),
    legalName: readString(value, 'legalName', what),
    displayName: readOptionalString(value, 'displayName', what),
    countryCode: readOptionalString(value, 'countryCode', what),
    isActive: readBoolean(value, 'isActive', what),
    roles: readRoles(value, what),
    rowVersion: readString(value, 'rowVersion', what),
  };
}

export function parsePartyListResponse(body: unknown): PartyListResponse {
  const what = 'partyList';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  return {
    items: items.map((item, index) => parsePartyListItem(item, `${what}.items[${index}]`)),
    page: readInt(value, 'page', what),
    pageSize: readInt(value, 'pageSize', what),
    totalCount: readInt(value, 'totalCount', what),
  };
}

export function parsePartyDetail(body: unknown): PartyDetail {
  const what = 'party';
  const value = asObject(body, what);
  return {
    ...parsePartyListItem(body, what),
    legalIdentifier: readOptionalString(value, 'legalIdentifier', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    updatedAtUtc: readOptionalInstant(value, 'updatedAtUtc', what),
  };
}

export function parseCountries(body: unknown): readonly CountryRef[] {
  if (!Array.isArray(body)) throw new TradeContractError('countries');
  return body.map((item, index) => {
    const what = `countries[${index}]`;
    const value = asObject(item, what);
    return {
      code: readString(value, 'code', what),
      nameFa: readString(value, 'nameFa', what),
      nameEn: readString(value, 'nameEn', what),
    };
  });
}

export function parseUnits(body: unknown): readonly UnitRef[] {
  if (!Array.isArray(body)) throw new TradeContractError('units');
  return body.map((item, index) => {
    const what = `units[${index}]`;
    const value = asObject(item, what);
    return {
      code: readString(value, 'code', what),
      nameFa: readString(value, 'nameFa', what),
      nameEn: readString(value, 'nameEn', what),
    };
  });
}

function parseProductListItem(body: unknown, what: string): ProductListItem {
  const value = asObject(body, what);
  return {
    id: readGuid(value, 'id', what),
    code: readString(value, 'code', what),
    name: readString(value, 'name', what),
    productGroupCode: readOptionalString(value, 'productGroupCode', what),
    hsCode: readOptionalString(value, 'hsCode', what),
    baseUnitCode: readString(value, 'baseUnitCode', what),
    isActive: readBoolean(value, 'isActive', what),
  };
}

export function parseProductListResponse(body: unknown): ProductListResponse {
  const what = 'productList';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  return {
    items: items.map((item, index) => parseProductListItem(item, `${what}.items[${index}]`)),
    page: readInt(value, 'page', what),
    pageSize: readInt(value, 'pageSize', what),
    totalCount: readInt(value, 'totalCount', what),
  };
}

export function parseProductDetail(body: unknown): ProductDetail {
  const what = 'product';
  const value = asObject(body, what);
  return {
    ...parseProductListItem(body, what),
    rowVersion: readString(value, 'rowVersion', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    updatedAtUtc: readOptionalInstant(value, 'updatedAtUtc', what),
  };
}

/** A rule of the ICC Incoterms 2020 catalog (`GET /trade/reference/incoterms`). */
export type IncotermRef = { code: string; nameFa: string; nameEn: string; seaOnly: boolean };

export function parseIncoterms(body: unknown): readonly IncotermRef[] {
  if (!Array.isArray(body)) throw new TradeContractError('incoterms');
  return body.map((item, index) => {
    const what = `incoterms[${index}]`;
    const value = asObject(item, what);
    return {
      code: readString(value, 'code', what),
      nameFa: readString(value, 'nameFa', what),
      nameEn: readString(value, 'nameEn', what),
      seaOnly: readBoolean(value, 'seaOnly', what),
    };
  });
}

/**
 * One published business profile version (`GET /trade/profile`). The version is immutable (S3-1, D-124
 * item 3): there is no update or delete, so this DTO carries no row version.
 */
export type TradeBusinessProfileDetail = {
  profileVersion: number;
  maxItemsPerCase: number;
  maxItemsPerProforma: number;
  maxCurrentProformasPerCase: number;
  allowProformaSellerChange: boolean;
  maxCurrentOrderRegistrationsPerCase: number;
  /** Canonical catalog codes in catalog order. */
  allowedIncoterms: readonly string[];
  isInitialVersion: boolean;
  createdByUserId: string;
  createdAtUtc: string;
};

/** History row of one version: the settings without the Incoterm list. */
export type TradeBusinessProfileVersionSummary = {
  profileVersion: number;
  maxItemsPerCase: number;
  maxItemsPerProforma: number;
  maxCurrentProformasPerCase: number;
  maxCurrentOrderRegistrationsPerCase: number;
  allowProformaSellerChange: boolean;
  createdByUserId: string;
  createdAtUtc: string;
};

export type TradeBusinessProfileVersionsResponse = { versions: readonly TradeBusinessProfileVersionSummary[] };

/** The publish body. The version number is derived by the server (active + 1) and is never sent. */
export type PublishProfileBody = {
  maxItemsPerCase: number;
  maxItemsPerProforma: number;
  maxCurrentProformasPerCase: number;
  allowProformaSellerChange: boolean;
  maxCurrentOrderRegistrationsPerCase: number;
  allowedIncoterms: readonly string[];
};

export function parseTradeBusinessProfileDetail(body: unknown): TradeBusinessProfileDetail {
  const what = 'businessProfile';
  const value = asObject(body, what);
  const incoterms = value['allowedIncoterms'];
  if (!Array.isArray(incoterms) || incoterms.some((code) => typeof code !== 'string' || code === '')) {
    throw new TradeContractError(`${what}.allowedIncoterms`);
  }
  return {
    profileVersion: readInt(value, 'profileVersion', what),
    maxItemsPerCase: readInt(value, 'maxItemsPerCase', what),
    maxItemsPerProforma: readInt(value, 'maxItemsPerProforma', what),
    maxCurrentProformasPerCase: readInt(value, 'maxCurrentProformasPerCase', what),
    allowProformaSellerChange: readBoolean(value, 'allowProformaSellerChange', what),
    maxCurrentOrderRegistrationsPerCase: readInt(value, 'maxCurrentOrderRegistrationsPerCase', what),
    allowedIncoterms: incoterms as readonly string[],
    isInitialVersion: readBoolean(value, 'isInitialVersion', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
  };
}

export function parseTradeBusinessProfileVersions(body: unknown): TradeBusinessProfileVersionsResponse {
  const what = 'businessProfileVersions';
  const value = asObject(body, what);
  const versions = value['versions'];
  if (!Array.isArray(versions)) throw new TradeContractError(`${what}.versions`);
  return {
    versions: versions.map((item, index) => {
      const row = asObject(item, `${what}.versions[${index}]`);
      return {
        profileVersion: readInt(row, 'profileVersion', what),
        maxItemsPerCase: readInt(row, 'maxItemsPerCase', what),
        maxItemsPerProforma: readInt(row, 'maxItemsPerProforma', what),
        maxCurrentProformasPerCase: readInt(row, 'maxCurrentProformasPerCase', what),
        maxCurrentOrderRegistrationsPerCase: readInt(row, 'maxCurrentOrderRegistrationsPerCase', what),
        allowProformaSellerChange: readBoolean(row, 'allowProformaSellerChange', what),
        createdByUserId: readGuid(row, 'createdByUserId', what),
        createdAtUtc: readInstant(row, 'createdAtUtc', what),
      };
    }),
  };
}

/** One product snapshot stored on a case line (`ImportCaseProductView`); the case keeps what was agreed. */
export type ImportCaseProductSnapshot = {
  productId: string;
  code: string;
  name: string;
  hsCode: string | null;
};

/** One active line of an import case. */
export type ImportCaseItem = {
  lineNumber: number;
  product: ImportCaseProductSnapshot;
};

/** The names of `ImportCaseItemChangeKind`; the server sends the exact enum name. */
export const importCaseChangeKinds = ['Added', 'Replaced', 'Removed'] as const;
export type ImportCaseChangeKind = (typeof importCaseChangeKinds)[number];

/** One append-only change of the goods (`ImportCaseHistoryEntryView`). */
export type ImportCaseHistoryEntry = {
  sequence: number;
  kind: ImportCaseChangeKind;
  lineNumber: number;
  previousProduct: ImportCaseProductSnapshot | null;
  newProduct: ImportCaseProductSnapshot | null;
  /** Empty only for the lines put on the case when it was created. */
  reason: string | null;
  occurredAtUtc: string;
};

/** The light list row (`ImportCaseSummary` of the store port). */
export type ImportCaseSummary = {
  id: string;
  caseNumberDisplay: string;
  profileVersion: number;
  maxItemsPerCase: number;
  createdByUserId: string;
  createdAtUtc: string;
  replacesImportCaseId: string | null;
  itemsLockedByOrderRegistrationId: string | null;
  activeItemCount: number;
};

export type ImportCaseListResponse = { items: readonly ImportCaseSummary[]; page: number; pageSize: number; totalCount: number };

/** The detail of one case: the header facts, the active lines and the full change history. */
export type ImportCaseDetail = {
  id: string;
  caseNumberDisplay: string;
  profileVersion: number;
  maxItemsPerCase: number;
  createdByUserId: string;
  createdAtUtc: string;
  replacesImportCaseId: string | null;
  replacementReason: string | null;
  replacementEvidenceReference: string | null;
  itemsLockedByOrderRegistrationId: string | null;
  itemsLockedAtUtc: string | null;
  areItemsLocked: boolean;
  items: readonly ImportCaseItem[];
  itemHistory: readonly ImportCaseHistoryEntry[];
};

/** The create body. The tenant/company and the item cap are never sent: the server resolves both. */
export type CreateImportCaseBody = {
  caseNumber: string;
  productIds: readonly string[];
  replacesImportCaseId: string | null;
  replacementReason: string | null;
  replacementEvidenceReference: string | null;
};

function parseProductSnapshot(value: unknown, what: string): ImportCaseProductSnapshot {
  const row = asObject(value, what);
  return {
    productId: readGuid(row, 'productId', what),
    code: readString(row, 'code', what),
    name: readString(row, 'name', what),
    hsCode: readOptionalString(row, 'hsCode', what),
  };
}

function parseHistoryEntry(body: unknown, what: string): ImportCaseHistoryEntry {
  const value = asObject(body, what);
  const kind = readString(value, 'kind', what);
  if (!(importCaseChangeKinds as readonly string[]).includes(kind)) throw new TradeContractError(`${what}.kind`);
  return {
    sequence: readInt(value, 'sequence', what),
    kind: kind as ImportCaseChangeKind,
    lineNumber: readInt(value, 'lineNumber', what),
    previousProduct:
      value['previousProduct'] === null || value['previousProduct'] === undefined
        ? null
        : parseProductSnapshot(value['previousProduct'], `${what}.previousProduct`),
    newProduct:
      value['newProduct'] === null || value['newProduct'] === undefined
        ? null
        : parseProductSnapshot(value['newProduct'], `${what}.newProduct`),
    reason: readOptionalString(value, 'reason', what),
    occurredAtUtc: readInstant(value, 'occurredAtUtc', what),
  };
}

function parseImportCaseSummary(body: unknown, what: string): ImportCaseSummary {
  const value = asObject(body, what);
  return {
    id: readGuid(value, 'id', what),
    caseNumberDisplay: readString(value, 'caseNumberDisplay', what),
    profileVersion: readInt(value, 'profileVersion', what),
    maxItemsPerCase: readInt(value, 'maxItemsPerCase', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    replacesImportCaseId: readOptionalString(value, 'replacesImportCaseId', what),
    itemsLockedByOrderRegistrationId: readOptionalString(value, 'itemsLockedByOrderRegistrationId', what),
    activeItemCount: readInt(value, 'activeItemCount', what),
  };
}

export function parseImportCaseListResponse(body: unknown): ImportCaseListResponse {
  const what = 'importCaseList';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  return {
    items: items.map((item, index) => parseImportCaseSummary(item, `${what}.items[${index}]`)),
    page: readInt(value, 'page', what),
    pageSize: readInt(value, 'pageSize', what),
    totalCount: readInt(value, 'totalCount', what),
  };
}

export function parseImportCaseDetail(body: unknown): ImportCaseDetail {
  const what = 'importCase';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  const history = value['itemHistory'];
  if (!Array.isArray(history)) throw new TradeContractError(`${what}.itemHistory`);
  return {
    id: readGuid(value, 'id', what),
    caseNumberDisplay: readString(value, 'caseNumberDisplay', what),
    profileVersion: readInt(value, 'profileVersion', what),
    maxItemsPerCase: readInt(value, 'maxItemsPerCase', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    replacesImportCaseId: readOptionalString(value, 'replacesImportCaseId', what),
    replacementReason: readOptionalString(value, 'replacementReason', what),
    replacementEvidenceReference: readOptionalString(value, 'replacementEvidenceReference', what),
    itemsLockedByOrderRegistrationId: readOptionalString(value, 'itemsLockedByOrderRegistrationId', what),
    itemsLockedAtUtc: readOptionalInstant(value, 'itemsLockedAtUtc', what),
    areItemsLocked: readBoolean(value, 'areItemsLocked', what),
    items: items.map((item, index) => {
      const row = asObject(item, `${what}.items[${index}]`);
      return { lineNumber: readInt(row, 'lineNumber', what), product: parseProductSnapshot(row['product'], `${what}.items[${index}].product`) };
    }),
    itemHistory: history.map((entry, index) => parseHistoryEntry(entry, `${what}.itemHistory[${index}]`)),
  };
}

// ---------------------------------------------------------------------------
// Proforma (S3-3; owner decisions A-1, A-2, A-3 and P-5). Every field is copied
// from `Modules/Trade/Trade.Application/Proformas/ProformaDtos.cs` and
// `Server/Api/Trade/TradeProformaEndpoints.cs`; nothing is invented.
// ---------------------------------------------------------------------------

/** The names of `ProformaStatus`; the server sends the exact enum name (A-3: Draft or Finalized only). */
export const proformaStatuses = ['Draft', 'Finalized'] as const;
export type ProformaStatus = (typeof proformaStatuses)[number];

/** The names of `ProformaValidityFilter`, in enum order. */
export const proformaValidityFilters = ['All', 'Current', 'Expired'] as const;
export type ProformaValidityFilter = (typeof proformaValidityFilters)[number];

/** A server decimal kept as its digits. A JavaScript Number would round it silently, so it is never converted. */
export type DecimalText = string;

/** One goods line as served to the client: the stored snapshot, not the live master data. */
export type ProformaLineView = {
  lineNumber: number;
  productId: string;
  hsCode: string | null;
  productName: string;
  tradeUnitCode: string;
  tradeQuantity: DecimalText;
  baseUnitCode: string;
  baseQuantity: DecimalText;
  unitPrice: DecimalText;
};

export type ProformaPaymentStageView = {
  stageNumber: number;
  methodCode: string;
  percent: DecimalText | null;
  amount: DecimalText;
};

/** One Revision as served to the client: identity, terms, validity and finalization audit (A-1, P-5). */
export type ProformaRevisionView = {
  id: string;
  revisionNumber: number;
  validUntil: string;
  currencyCode: string;
  incotermCode: string | null;
  reason: string | null;
  isFinalized: boolean;
  createdByUserId: string;
  createdAtUtc: string;
  finalizedByUserId: string | null;
  finalizedAtUtc: string | null;
  finalAmount: DecimalText;
  lines: readonly ProformaLineView[];
  stages: readonly ProformaPaymentStageView[];
};

/** Summary of one Revision in a history list; carries no lines or stages. */
export type ProformaRevisionSummary = {
  id: string;
  revisionNumber: number;
  validUntil: string;
  isFinalized: boolean;
  reason: string | null;
  createdByUserId: string;
  createdAtUtc: string;
  finalizedByUserId: string | null;
  finalizedAtUtc: string | null;
};

/** The light list row of one Proforma: the header facts and the current Revision's validity. */
export type ProformaSummary = {
  id: string;
  proformaNumberDisplay: string;
  importCaseId: string;
  sellerPartyId: string;
  status: ProformaStatus;
  currentRevisionNumber: number;
  validUntil: string;
  isExpired: boolean;
  createdByUserId: string;
  createdAtUtc: string;
  updatedByUserId: string | null;
  updatedAtUtc: string | null;
};

export type ProformaListResponse = { items: readonly ProformaSummary[]; page: number; pageSize: number; totalCount: number };

/** The detail of one Proforma: the header facts, the derived validity, every Revision and the root RowVersion. */
/** One recorded change of a Draft Revision's validity date (the Revision itself stays the same). */
export type ProformaValidityChange = {
  revisionId: string;
  previousValidUntil: string;
  newValidUntil: string;
  reason: string;
  changedByUserId: string;
  changedAtUtc: string;
};

export type ProformaDetail = ProformaSummary & {
  revisions: readonly ProformaRevisionSummary[];
  validityChanges: readonly ProformaValidityChange[];
  /** Base64 root RowVersion of this read; the next write must send it back (empty only if the store could not read it). */
  rowVersion: string;
};

export type ProformaRevisionDetail = { revision: ProformaRevisionView };
export type ProformaRevisionListResponse = { items: readonly ProformaRevisionSummary[] };

/** A comparison of two Revisions: both full Revisions and the names of the fields that differ. */
export type ProformaComparison = {
  proformaId: string;
  fromRevisionId: string;
  fromRevisionNumber: number;
  toRevisionId: string;
  toRevisionNumber: number;
  changedFields: readonly string[];
  from: ProformaRevisionView;
  to: ProformaRevisionView;
};

/** One goods line of a write body. `productId` is picked from the real product list, never typed in. */
export type ProformaLineInput = {
  productId: string;
  quantity: DecimalText;
  unitCode: string;
  unitPrice: DecimalText;
};

export type ProformaPaymentStageInput = {
  methodCode: string;
  percent: DecimalText | null;
  amount: DecimalText | null;
};

/** The create body. The tenant, company, item cap and Incoterm allow-list are never sent. */
export type CreateProformaBody = {
  importCaseId: string;
  proformaNumber: string;
  sellerPartyId: string;
  validUntil: string;
  currencyCode: string;
  incotermCode: string | null;
  lines: readonly ProformaLineInput[];
  finalAmount: DecimalText;
  stages: readonly ProformaPaymentStageInput[];
};

/** Draft edit body (A-3): the effective commercial information of the current Revision. */
export type UpdateProformaDraftBody = Omit<CreateProformaBody, 'importCaseId' | 'proformaNumber' | 'sellerPartyId'> & {
  rowVersion: string;
  /** Mandatory only when `validUntil` differs from the stored Draft date. */
  validityChangeReason?: string;
};

/** New-Revision body: the full effective terms plus the mandatory reason (A-2/A-3). */
export type CreateProformaRevisionBody = UpdateProformaDraftBody & { changeReason: string };

/** Validity change after finalization: the new date and the mandatory reason (A-2). */
export type ChangeProformaValidityBody = { validUntil: string; reason: string; rowVersion: string };

/** Finalize body: only the root row version the finalization was based on (A-3). */
export type FinalizeProformaBody = { rowVersion: string };

function readDate(value: Record<string, unknown>, key: string, what: string): string {
  const field = readString(value, key, what);
  // A DateOnly travels as "yyyy-MM-dd"; a time part or a non-date means the contract is broken.
  if (!/^\d{4}-\d{2}-\d{2}$/.test(field) || Number.isNaN(new Date(`${field}T00:00:00Z`).getTime())) {
    throw new TradeContractError(`${what}.${key}`);
  }
  return field;
}

function readStatus(value: Record<string, unknown>, what: string): ProformaStatus {
  const field = readString(value, 'status', what);
  if (!(proformaStatuses as readonly string[]).includes(field)) throw new TradeContractError(`${what}.status`);
  return field as ProformaStatus;
}

function readOptionalDecimal(value: Record<string, unknown>, key: string, what: string): DecimalText | null {
  const field = value[key];
  if (field === null || field === undefined) return null;
  // The server writes decimals as strings; a JSON number would already have been rounded by JSON.parse.
  if (typeof field !== 'string' || !/^-?\d+(\.\d+)?$/.test(field)) throw new TradeContractError(`${what}.${key}`);
  return field;
}

function readDecimal(value: Record<string, unknown>, key: string, what: string): DecimalText {
  const field = readOptionalDecimal(value, key, what);
  if (field === null) throw new TradeContractError(`${what}.${key}`);
  return field;
}

function parseProformaLine(body: unknown, what: string): ProformaLineView {
  const value = asObject(body, what);
  return {
    lineNumber: readInt(value, 'lineNumber', what),
    productId: readGuid(value, 'productId', what),
    hsCode: readOptionalString(value, 'hsCode', what),
    productName: readString(value, 'productName', what),
    tradeUnitCode: readString(value, 'tradeUnitCode', what),
    tradeQuantity: readDecimal(value, 'tradeQuantity', what),
    baseUnitCode: readString(value, 'baseUnitCode', what),
    baseQuantity: readDecimal(value, 'baseQuantity', what),
    unitPrice: readDecimal(value, 'unitPrice', what),
  };
}

function parsePaymentStage(body: unknown, what: string): ProformaPaymentStageView {
  const value = asObject(body, what);
  return {
    stageNumber: readInt(value, 'stageNumber', what),
    methodCode: readString(value, 'methodCode', what),
    percent: readOptionalDecimal(value, 'percent', what),
    amount: readDecimal(value, 'amount', what),
  };
}

function parseRevisionView(body: unknown, what: string): ProformaRevisionView {
  const value = asObject(body, what);
  const lines = value['lines'];
  const stages = value['stages'];
  if (!Array.isArray(lines)) throw new TradeContractError(`${what}.lines`);
  if (!Array.isArray(stages)) throw new TradeContractError(`${what}.stages`);
  return {
    id: readGuid(value, 'id', what),
    revisionNumber: readInt(value, 'revisionNumber', what),
    validUntil: readDate(value, 'validUntil', what),
    currencyCode: readString(value, 'currencyCode', what),
    incotermCode: readOptionalString(value, 'incotermCode', what),
    reason: readOptionalString(value, 'reason', what),
    isFinalized: readBoolean(value, 'isFinalized', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    finalizedByUserId: readOptionalString(value, 'finalizedByUserId', what),
    finalizedAtUtc: readOptionalInstant(value, 'finalizedAtUtc', what),
    finalAmount: readDecimal(value, 'finalAmount', what),
    lines: lines.map((line, index) => parseProformaLine(line, `${what}.lines[${index}]`)),
    stages: stages.map((stage, index) => parsePaymentStage(stage, `${what}.stages[${index}]`)),
  };
}

function parseRevisionSummary(body: unknown, what: string): ProformaRevisionSummary {
  const value = asObject(body, what);
  return {
    id: readGuid(value, 'id', what),
    revisionNumber: readInt(value, 'revisionNumber', what),
    validUntil: readDate(value, 'validUntil', what),
    isFinalized: readBoolean(value, 'isFinalized', what),
    reason: readOptionalString(value, 'reason', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    finalizedByUserId: readOptionalString(value, 'finalizedByUserId', what),
    finalizedAtUtc: readOptionalInstant(value, 'finalizedAtUtc', what),
  };
}

function parseProformaSummary(body: unknown, what: string): ProformaSummary {
  const value = asObject(body, what);
  return {
    id: readGuid(value, 'id', what),
    proformaNumberDisplay: readString(value, 'proformaNumberDisplay', what),
    importCaseId: readGuid(value, 'importCaseId', what),
    sellerPartyId: readGuid(value, 'sellerPartyId', what),
    status: readStatus(value, what),
    currentRevisionNumber: readInt(value, 'currentRevisionNumber', what),
    validUntil: readDate(value, 'validUntil', what),
    isExpired: readBoolean(value, 'isExpired', what),
    createdByUserId: readGuid(value, 'createdByUserId', what),
    createdAtUtc: readInstant(value, 'createdAtUtc', what),
    updatedByUserId: readOptionalString(value, 'updatedByUserId', what),
    updatedAtUtc: readOptionalInstant(value, 'updatedAtUtc', what),
  };
}

export function parseProformaListResponse(body: unknown): ProformaListResponse {
  const what = 'proformaList';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  return {
    items: items.map((item, index) => parseProformaSummary(item, `${what}.items[${index}]`)),
    page: readInt(value, 'page', what),
    pageSize: readInt(value, 'pageSize', what),
    totalCount: readInt(value, 'totalCount', what),
  };
}

function parseValidityChange(body: unknown, what: string): ProformaValidityChange {
  const value = asObject(body, what);
  return {
    revisionId: readGuid(value, 'revisionId', what),
    previousValidUntil: readString(value, 'previousValidUntil', what),
    newValidUntil: readString(value, 'newValidUntil', what),
    reason: readString(value, 'reason', what),
    changedByUserId: readGuid(value, 'changedByUserId', what),
    changedAtUtc: readString(value, 'changedAtUtc', what),
  };
}

export function parseProformaDetail(body: unknown): ProformaDetail {
  const what = 'proforma';
  const value = asObject(body, what);
  const revisions = value['revisions'];
  if (!Array.isArray(revisions)) throw new TradeContractError(`${what}.revisions`);
  const validityChanges = value['validityChanges'];
  if (!Array.isArray(validityChanges)) throw new TradeContractError(`${what}.validityChanges`);
  return {
    ...parseProformaSummary(body, what),
    validityChanges: validityChanges.map((change, index) => parseValidityChange(change, `${what}.validityChanges[${index}]`)),
    revisions: revisions.map((revision, index) => parseRevisionSummary(revision, `${what}.revisions[${index}]`)),
    rowVersion: readString(value, 'rowVersion', what),
  };
}

export function parseProformaRevisionDetail(body: unknown): ProformaRevisionDetail {
  const what = 'proformaRevision';
  const value = asObject(body, what);
  return { revision: parseRevisionView(value['revision'], `${what}.revision`) };
}

export function parseProformaRevisionListResponse(body: unknown): ProformaRevisionListResponse {
  const what = 'proformaRevisions';
  const value = asObject(body, what);
  const items = value['items'];
  if (!Array.isArray(items)) throw new TradeContractError(`${what}.items`);
  return { items: items.map((item, index) => parseRevisionSummary(item, `${what}.items[${index}]`)) };
}

export function parseProformaComparison(body: unknown): ProformaComparison {
  const what = 'proformaComparison';
  const value = asObject(body, what);
  const changedFields = value['changedFields'];
  if (!Array.isArray(changedFields) || changedFields.some((field) => typeof field !== 'string')) {
    throw new TradeContractError(`${what}.changedFields`);
  }
  return {
    proformaId: readGuid(value, 'proformaId', what),
    fromRevisionId: readGuid(value, 'fromRevisionId', what),
    fromRevisionNumber: readInt(value, 'fromRevisionNumber', what),
    toRevisionId: readGuid(value, 'toRevisionId', what),
    toRevisionNumber: readInt(value, 'toRevisionNumber', what),
    changedFields: changedFields as string[],
    from: parseRevisionView(value['from'], `${what}.from`),
    to: parseRevisionView(value['to'], `${what}.to`),
  };
}

/** A currency of the reference list (`GET /trade/reference/currencies`). */
export type CurrencyRef = { code: string; nameFa: string; nameEn: string; minorUnits: number };

/** A payment method of the reference list (`GET /trade/reference/payment-methods`). */
export type PaymentMethodRef = { code: string; nameFa: string; nameEn: string };

export function parseCurrencies(body: unknown): readonly CurrencyRef[] {
  if (!Array.isArray(body)) throw new TradeContractError('currencies');
  return body.map((item, index) => {
    const what = `currencies[${index}]`;
    const value = asObject(item, what);
    return {
      code: readString(value, 'code', what),
      nameFa: readString(value, 'nameFa', what),
      nameEn: readString(value, 'nameEn', what),
      minorUnits: readInt(value, 'minorUnits', what),
    };
  });
}

export function parsePaymentMethods(body: unknown): readonly PaymentMethodRef[] {
  if (!Array.isArray(body)) throw new TradeContractError('paymentMethods');
  return body.map((item, index) => {
    const what = `paymentMethods[${index}]`;
    const value = asObject(item, what);
    return {
      code: readString(value, 'code', what),
      nameFa: readString(value, 'nameFa', what),
      nameEn: readString(value, 'nameEn', what),
    };
  });
}
