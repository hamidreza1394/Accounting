// Trade test fixtures: builders for the real backend DTO shapes (see tradeTypes.ts and
// `Modules/Trade/Trade.Application/Parties/PartyDtos.cs`). A failure means the client or the
// documented contract drifted — never a made-up shape.

import type { PartyDetail, PartyListItem, PartyListResponse, ProductDetail, ProductListItem, ProductListResponse } from '../api/tradeTypes';

export const partyId = '3b1f5c70-1111-4000-8000-00000000a001';
export const otherPartyId = '3b1f5c70-2222-4000-8000-00000000a002';
export const rowVersion = 'AAAAAAAAB9I=';
export const freshRowVersion = 'AAAAAAAACdE=';

export function partyItem(overrides: Partial<PartyListItem> = {}): PartyListItem {
  return {
    id: partyId,
    code: 'P-001',
    legalName: 'شرکت بازرگانی نمونه',
    displayName: 'نمونه',
    countryCode: 'IR',
    isActive: true,
    roles: ['Importer', 'Seller'],
    rowVersion,
    ...overrides,
  };
}

export function partyList(items: readonly PartyListItem[], overrides: Partial<PartyListResponse> = {}): PartyListResponse {
  return { items, page: 1, pageSize: 20, totalCount: items.length, ...overrides };
}

export function partyDetail(overrides: Partial<PartyDetail> = {}): PartyDetail {
  return {
    ...partyItem(),
    legalIdentifier: '14001234567',
    createdAtUtc: '2026-11-01T08:30:00',
    updatedAtUtc: null,
    ...overrides,
  };
}

export const countriesBody = [
  { code: 'AE', nameFa: 'امارات متحدهٔ عربی', nameEn: 'United Arab Emirates' },
  { code: 'CN', nameFa: 'چین', nameEn: 'China' },
  { code: 'DE', nameFa: 'آلمان', nameEn: 'Germany' },
  { code: 'IR', nameFa: 'ایران', nameEn: 'Iran' },
];

/** The ProblemDetails of a 409/403 as the server sends it: Persian title and a machine code in `detail`. */
export const problem = (status: number, detail: string, title = 'عنوان فارسی') => ({ status, body: { title, status, detail } });

export const readWriteCapabilities = {
  available: true,
  accessMode: 'ReadWrite',
  permissions: ['trade.form.party.view', 'trade.form.party.create', 'trade.form.party.update'],
};

export const productId = '3b1f5c70-3333-4000-8000-00000000b001';
export const otherProductId = '3b1f5c70-4444-4000-8000-00000000b002';

export function productItem(overrides: Partial<ProductListItem> = {}): ProductListItem {
  return {
    id: productId,
    code: 'PRD-001',
    name: 'گندم دوروم',
    productGroupCode: 'GRAIN',
    hsCode: '1001.19',
    baseUnitCode: 'KGM',
    isActive: true,
    ...overrides,
  };
}

export function productList(items: readonly ProductListItem[], overrides: Partial<ProductListResponse> = {}): ProductListResponse {
  return { items, page: 1, pageSize: 20, totalCount: items.length, ...overrides };
}

export function productDetail(overrides: Partial<ProductDetail> = {}): ProductDetail {
  return { ...productItem(), rowVersion, createdAtUtc: '2026-11-01T08:30:00', updatedAtUtc: null, ...overrides };
}

export const unitsBody = [
  { code: 'KGM', nameFa: 'کیلوگرم', nameEn: 'Kilogram' },
  { code: 'MTR', nameFa: 'متر', nameEn: 'Metre' },
  { code: 'TNE', nameFa: 'تن', nameEn: 'Tonne' },
];

export const productCapabilities = {
  available: true,
  accessMode: 'ReadWrite',
  permissions: ['trade.form.product.view', 'trade.form.product.create', 'trade.form.product.update'],
};

// ---- Business profile (S3-1): shapes of `/trade/profile` and `/trade/profile/versions` ----

export const incotermsBody = [
  { code: 'EXW', nameFa: 'تحویل در محل فروشنده', nameEn: 'Ex Works', seaOnly: false },
  { code: 'FOB', nameFa: 'تحویل روی کشتی', nameEn: 'Free on Board', seaOnly: true },
  { code: 'CIF', nameFa: 'هزینه، بیمه و کرایه حمل', nameEn: 'Cost, Insurance and Freight', seaOnly: true },
];

export function businessProfile(
  overrides: Partial<import('../api/tradeTypes').TradeBusinessProfileDetail> = {},
): import('../api/tradeTypes').TradeBusinessProfileDetail {
  return {
    profileVersion: 1,
    maxItemsPerCase: 10,
    maxItemsPerProforma: 5,
    maxCurrentProformasPerCase: 1,
    allowProformaSellerChange: false,
    maxCurrentOrderRegistrationsPerCase: 1,
    allowedIncoterms: ['EXW', 'FOB', 'CIF'],
    isInitialVersion: true,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-01T08:00:00',
    ...overrides,
  };
}

export function businessProfileVersions(
  items: readonly import('../api/tradeTypes').TradeBusinessProfileVersionSummary[],
): import('../api/tradeTypes').TradeBusinessProfileVersionsResponse {
  return { versions: items };
}

export function businessProfileVersionSummary(
  overrides: Partial<import('../api/tradeTypes').TradeBusinessProfileVersionSummary> = {},
): import('../api/tradeTypes').TradeBusinessProfileVersionSummary {
  return {
    profileVersion: 1,
    maxItemsPerCase: 10,
    maxItemsPerProforma: 5,
    maxCurrentProformasPerCase: 1,
    maxCurrentOrderRegistrationsPerCase: 1,
    allowProformaSellerChange: false,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-01T08:00:00',
    ...overrides,
  };
}

// ---- Import cases (S3-2): shapes of `/trade/import-cases` ----

export const importCaseId = '3b1f5c70-7777-4000-8000-00000000e001';
export const otherImportCaseId = '3b1f5c70-8888-4000-8000-00000000e002';

function importCaseProductSnapshot(): import('../api/tradeTypes').ImportCaseProductSnapshot {
  return { productId, code: 'PRD-001', name: 'گندم دوروم', hsCode: '1001.19' };
}

export function importCaseSummary(
  overrides: Partial<import('../api/tradeTypes').ImportCaseSummary> = {},
): import('../api/tradeTypes').ImportCaseSummary {
  return {
    id: importCaseId,
    caseNumberDisplay: 'FM-3001',
    profileVersion: 1,
    maxItemsPerCase: 3,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-05T08:30:00',
    replacesImportCaseId: null,
    itemsLockedByOrderRegistrationId: null,
    activeItemCount: 1,
    ...overrides,
  };
}

export function importCaseList(
  items: readonly import('../api/tradeTypes').ImportCaseSummary[],
  overrides: Partial<import('../api/tradeTypes').ImportCaseListResponse> = {},
): import('../api/tradeTypes').ImportCaseListResponse {
  return { items, page: 1, pageSize: 20, totalCount: items.length, ...overrides };
}

export function importCaseHistoryEntry(
  overrides: Partial<import('../api/tradeTypes').ImportCaseHistoryEntry> = {},
): import('../api/tradeTypes').ImportCaseHistoryEntry {
  return {
    sequence: 2,
    kind: 'Replaced',
    lineNumber: 1,
    previousProduct: importCaseProductSnapshot(),
    newProduct: { ...importCaseProductSnapshot(), productId: otherProductId, code: 'PRD-002' },
    reason: 'کالای اشتباه بارگیری شد',
    occurredAtUtc: '2026-12-05T09:00:00',
    ...overrides,
  };
}

export function importCaseDetail(
  overrides: Partial<import('../api/tradeTypes').ImportCaseDetail> = {},
): import('../api/tradeTypes').ImportCaseDetail {
  return {
    id: importCaseId,
    caseNumberDisplay: 'FM-3001',
    profileVersion: 1,
    maxItemsPerCase: 3,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-05T08:30:00',
    replacesImportCaseId: null,
    replacementReason: null,
    replacementEvidenceReference: null,
    itemsLockedByOrderRegistrationId: null,
    itemsLockedAtUtc: null,
    areItemsLocked: false,
    items: [{ lineNumber: 1, product: importCaseProductSnapshot() }],
    itemHistory: [
      {
        sequence: 1,
        kind: 'Added',
        lineNumber: 1,
        previousProduct: null,
        newProduct: importCaseProductSnapshot(),
        reason: null,
        occurredAtUtc: '2026-12-05T08:30:00',
      },
    ],
    ...overrides,
  };
}

// ---- Proformas (S3-3): shapes of `/trade/proformas` ----

export const proformaId = '3b1f5c70-9999-4000-8000-00000000f001';
export const proformaRevisionId = '3b1f5c70-aaaa-4000-8000-00000000f002';

export function proformaSummary(
  overrides: Partial<import('../api/tradeTypes').ProformaSummary> = {},
): import('../api/tradeTypes').ProformaSummary {
  return {
    id: proformaId,
    proformaNumberDisplay: 'PF-1001',
    importCaseId,
    sellerPartyId: partyId,
    status: 'Draft',
    currentRevisionNumber: 1,
    validUntil: '2027-03-20',
    isExpired: false,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-06T08:30:00',
    updatedByUserId: null,
    updatedAtUtc: null,
    ...overrides,
  };
}

export function proformaList(
  items: readonly import('../api/tradeTypes').ProformaSummary[],
  overrides: Partial<import('../api/tradeTypes').ProformaListResponse> = {},
): import('../api/tradeTypes').ProformaListResponse {
  return { items, page: 1, pageSize: 20, totalCount: items.length, ...overrides };
}

export function proformaRevisionSummary(
  overrides: Partial<import('../api/tradeTypes').ProformaRevisionSummary> = {},
): import('../api/tradeTypes').ProformaRevisionSummary {
  return {
    id: proformaRevisionId,
    revisionNumber: 1,
    validUntil: '2027-03-20',
    isFinalized: false,
    reason: null,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-06T08:30:00',
    finalizedByUserId: null,
    finalizedAtUtc: null,
    ...overrides,
  };
}

export function proformaRevisionView(
  overrides: Partial<import('../api/tradeTypes').ProformaRevisionView> = {},
): import('../api/tradeTypes').ProformaRevisionView {
  return {
    id: proformaRevisionId,
    revisionNumber: 1,
    validUntil: '2027-03-20',
    currencyCode: 'USD',
    incotermCode: 'FOB',
    reason: null,
    isFinalized: false,
    createdByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
    createdAtUtc: '2026-12-06T08:30:00',
    finalizedByUserId: null,
    finalizedAtUtc: null,
    finalAmount: '1000',
    lines: [
      {
        lineNumber: 1,
        productId: '3b1f5c70-3333-4000-8000-00000000b001',
        hsCode: '1001.19',
        productName: 'گندم دوروم',
        tradeUnitCode: 'KGM',
        tradeQuantity: '1000',
        baseUnitCode: 'KGM',
        baseQuantity: '1000',
        unitPrice: '1',
      },
    ],
    stages: [{ stageNumber: 1, methodCode: 'TT', percent: '100', amount: '1000' }],
    ...overrides,
  };
}

export function proformaDetail(
  overrides: Partial<import('../api/tradeTypes').ProformaDetail> = {},
): import('../api/tradeTypes').ProformaDetail {
  return {
    ...proformaSummary(),
    revisions: [proformaRevisionSummary()],
    validityChanges: [],
    rowVersion,
    ...overrides,
  };
}

export const proformaCapabilities = {
  available: true,
  accessMode: 'ReadWrite',
  permissions: ['trade.form.proforma.view', 'trade.form.proforma.create', 'trade.form.proforma.update', 'trade.form.proforma.approve'],
};
