// Trade API client (Party and Product slices). Every function maps 1:1 onto a real endpoint under
// `/api/v1/trade` (`Server/Api/Trade/*`). Reads use the shared same-origin GET helper (`same-origin`,
// `no-store`, 401 -> UnauthenticatedError, errors
// through the shared `getJson`, so a 409 exposes its machine code as `ApiError.problemCode`); writes
// reuse the shared `sendJson`, which fetches the anti-forgery token and sends it in the header.
// The company and the fiscal period are never sent: the server takes both from the work context
// (D-013); nothing tenant-related travels in a path, query or body.

import { getJson, sendJson } from '@/api/client';
import {
  parseCountries,
  parseImportCaseDetail,
  parseImportCaseListResponse,
  parseIncoterms,
  parsePartyDetail,
  parsePartyListResponse,
  parseProductDetail,
  parseProductListResponse,
  parseCurrencies,
  parsePaymentMethods,
  parseProformaComparison,
  parseProformaDetail,
  parseProformaListResponse,
  parseProformaRevisionDetail,
  parseProformaRevisionListResponse,
  parseTradeBusinessProfileDetail,
  parseTradeBusinessProfileVersions,
  parseTradeCapabilities,
  parseUnits,
  type ChangeProformaValidityBody,
  type CreateImportCaseBody,
  type CurrencyRef,
  type CreateProformaBody,
  type CreateProformaRevisionBody,
  type CountryRef,
  type FinalizeProformaBody,
  type ImportCaseDetail,
  type ImportCaseListResponse,
  type IncotermRef,
  type PartyDetail,
  type PartyListResponse,
  type PartyRole,
  type PartyWriteBody,
  type PaymentMethodRef,
  type ProductDetail,
  type ProductListResponse,
  type ProductWriteBody,
  type ProformaComparison,
  type ProformaDetail,
  type ProformaListResponse,
  type ProformaRevisionDetail,
  type ProformaRevisionListResponse,
  type PublishProfileBody,
  type TradeBusinessProfileDetail,
  type TradeBusinessProfileVersionsResponse,
  type TradeCapabilities,
  type UnitRef,
  type UpdateProformaDraftBody,
} from './tradeTypes';

const tradeGet = (path: string, signal?: AbortSignal): Promise<unknown> => getJson(`/trade${path}`, signal);

function query(params: Record<string, string | number | boolean | undefined>): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') search.set(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : '';
}

/** `GET /trade/capabilities`: the only source of Trade permission hints; the server stays authoritative. */
export async function getTradeCapabilities(signal?: AbortSignal): Promise<TradeCapabilities> {
  return parseTradeCapabilities(await tradeGet('/capabilities', signal));
}

/** Query of `GET /trade/parties`; the server clamps `page`/`pageSize` and validates `role`. */
export type PartyQuery = {
  search?: string;
  role?: PartyRole;
  isActive?: boolean;
  page: number;
  pageSize: number;
};

export async function listParties(queryValues: PartyQuery, signal?: AbortSignal): Promise<PartyListResponse> {
  const path = `/parties${query({
    search: queryValues.search,
    role: queryValues.role,
    isActive: queryValues.isActive,
    page: queryValues.page,
    pageSize: queryValues.pageSize,
  })}`;
  return parsePartyListResponse(await tradeGet(path, signal));
}

/** 404 with an empty body for a missing, other-tenant or deleted party (the same answer for all three). */
export async function getParty(partyId: string, signal?: AbortSignal): Promise<PartyDetail> {
  return parsePartyDetail(await tradeGet(`/parties/${encodeURIComponent(partyId)}`, signal));
}

function writeBody(body: PartyWriteBody): Record<string, unknown> {
  // Field by field (never a spread), so no stray field of a form state can reach the server.
  return {
    code: body.code,
    legalName: body.legalName,
    displayName: body.displayName,
    legalIdentifier: body.legalIdentifier,
    countryCode: body.countryCode,
    roles: [...body.roles],
  };
}

/** `POST /trade/parties` -> 201 with the created detail. */
export async function createParty(body: PartyWriteBody): Promise<PartyDetail> {
  const response = await sendJson('POST', '/trade/parties', writeBody(body));
  return parsePartyDetail(await response.json());
}

/** `PUT /trade/parties/{id}` -> 200 with the updated detail. `rowVersion` is the base64 token of the last read. */
export async function updateParty(partyId: string, body: PartyWriteBody, rowVersion: string): Promise<PartyDetail> {
  const response = await sendJson('PUT', `/trade/parties/${encodeURIComponent(partyId)}`, { ...writeBody(body), rowVersion });
  return parsePartyDetail(await response.json());
}

/** `GET /trade/reference/countries` -> every country with its ISO code and Persian/English names. */
export async function listCountries(signal?: AbortSignal): Promise<readonly CountryRef[]> {
  return parseCountries(await tradeGet('/reference/countries', signal));
}

/** Query of `GET /trade/products`; the server clamps `page`/`pageSize` and validates the rest. */
export type ProductQuery = {
  search?: string;
  isActive?: boolean;
  page: number;
  pageSize: number;
};

export async function listProducts(queryValues: ProductQuery, signal?: AbortSignal): Promise<ProductListResponse> {
  const path = `/products${query({
    search: queryValues.search,
    isActive: queryValues.isActive,
    page: queryValues.page,
    pageSize: queryValues.pageSize,
  })}`;
  return parseProductListResponse(await tradeGet(path, signal));
}

/** 404 with an empty body for a missing, other-tenant or deleted product (the same answer for all three). */
export async function getProduct(productId: string, signal?: AbortSignal): Promise<ProductDetail> {
  return parseProductDetail(await tradeGet(`/products/${encodeURIComponent(productId)}`, signal));
}

function productWriteBody(body: ProductWriteBody): Record<string, unknown> {
  // Field by field (never a spread); `isActive` and any tenant field are never sent.
  return {
    code: body.code,
    name: body.name,
    productGroupCode: body.productGroupCode,
    hsCode: body.hsCode,
    baseUnitCode: body.baseUnitCode,
  };
}

/** `POST /trade/products` -> 201 with the created detail. */
export async function createProduct(body: ProductWriteBody): Promise<ProductDetail> {
  const response = await sendJson('POST', '/trade/products', productWriteBody(body));
  return parseProductDetail(await response.json());
}

/** `PUT /trade/products/{id}` -> 200 with the updated detail. `rowVersion` is the base64 token of the last read. */
export async function updateProduct(productId: string, body: ProductWriteBody, rowVersion: string): Promise<ProductDetail> {
  const response = await sendJson('PUT', `/trade/products/${encodeURIComponent(productId)}`, { ...productWriteBody(body), rowVersion });
  return parseProductDetail(await response.json());
}

/** `GET /trade/reference/units` -> every unit of measure with its code and Persian/English names. */
export async function listUnits(signal?: AbortSignal): Promise<readonly UnitRef[]> {
  return parseUnits(await tradeGet('/reference/units', signal));
}

/** `GET /trade/reference/incoterms` -> every ICC Incoterms 2020 rule in catalog order. */
export async function listIncoterms(signal?: AbortSignal): Promise<readonly IncotermRef[]> {
  return parseIncoterms(await tradeGet('/reference/incoterms', signal));
}

/** `GET /trade/profile`: the highest published version of the active company; 404 when none was published yet. */
export async function getActiveBusinessProfile(signal?: AbortSignal): Promise<TradeBusinessProfileDetail> {
  return parseTradeBusinessProfileDetail(await tradeGet('/profile', signal));
}

/** `GET /trade/profile/versions`: every published version, lowest version first. */
export async function listBusinessProfileVersions(signal?: AbortSignal): Promise<TradeBusinessProfileVersionsResponse> {
  return parseTradeBusinessProfileVersions(await tradeGet('/profile/versions', signal));
}

/** `GET /trade/profile/versions/{version}`: one specific version; 404 for a foreign company or a missing one. */
export async function getBusinessProfileVersion(version: number, signal?: AbortSignal): Promise<TradeBusinessProfileDetail> {
  return parseTradeBusinessProfileDetail(await tradeGet(`/profile/versions/${encodeURIComponent(version)}`, signal));
}

function publishProfileBody(body: PublishProfileBody): Record<string, unknown> {
  // Field by field (never a spread); no version number: the server derives it from the active version.
  return {
    maxItemsPerCase: body.maxItemsPerCase,
    maxItemsPerProforma: body.maxItemsPerProforma,
    maxCurrentProformasPerCase: body.maxCurrentProformasPerCase,
    allowProformaSellerChange: body.allowProformaSellerChange,
    maxCurrentOrderRegistrationsPerCase: body.maxCurrentOrderRegistrationsPerCase,
    allowedIncoterms: [...body.allowedIncoterms],
  };
}

/**
 * `POST /trade/profile/versions` -> 200 with the published version. A concurrent publish loses with
 * `trade_profile_version_duplicate` (409) exposed as `ApiError.problemCode`.
 */
export async function publishBusinessProfileVersion(body: PublishProfileBody): Promise<TradeBusinessProfileDetail> {
  const response = await sendJson('POST', '/trade/profile/versions', publishProfileBody(body));
  return parseTradeBusinessProfileDetail(await response.json());
}

export type ImportCaseQuery = {
  search?: string;
  page: number;
  pageSize: number;
};

/** `GET /trade/import-cases`: the company's cases, server-side search on the normalized number and paging. */
export async function listImportCases(queryValues: ImportCaseQuery, signal?: AbortSignal): Promise<ImportCaseListResponse> {
  const path = `/import-cases${query({
    search: queryValues.search,
    page: queryValues.page,
    pageSize: queryValues.pageSize,
  })}`;
  return parseImportCaseListResponse(await tradeGet(path, signal));
}

/** 404 with an empty body for a missing case, a foreign company or an unreproducible stored state. */
export async function getImportCase(importCaseId: string, signal?: AbortSignal): Promise<ImportCaseDetail> {
  return parseImportCaseDetail(await tradeGet(`/import-cases/${encodeURIComponent(importCaseId)}`, signal));
}

function createImportCaseBody(body: CreateImportCaseBody): Record<string, unknown> {
  // Field by field (never a spread); no tenant, company or cap: the server resolves and reads them.
  return {
    caseNumber: body.caseNumber,
    productIds: [...body.productIds],
    replacesImportCaseId: body.replacesImportCaseId,
    replacementReason: body.replacementReason,
    replacementEvidenceReference: body.replacementEvidenceReference,
  };
}

/**
 * `POST /trade/import-cases` -> 201 with the created detail. A duplicate normalized number answers 409
 * `trade_import_case_number_duplicate`; a company without an active profile answers 409
 * `trade_profile_unavailable`; both are exposed as `ApiError.problemCode`.
 */
export async function createImportCase(body: CreateImportCaseBody): Promise<ImportCaseDetail> {
  const response = await sendJson('POST', '/trade/import-cases', createImportCaseBody(body));
  return parseImportCaseDetail(await response.json());
}

/** `POST /trade/import-cases/{id}/items` -> 200 with the updated detail; a locked case answers 409 `trade_items_locked`. */
export async function addImportCaseItem(importCaseId: string, productId: string, reason: string): Promise<ImportCaseDetail> {
  const response = await sendJson('POST', `/trade/import-cases/${encodeURIComponent(importCaseId)}/items`, {
    productId,
    reason,
  });
  return parseImportCaseDetail(await response.json());
}

/** `PUT /trade/import-cases/{id}/items/{line}` -> 200 with the updated detail; the line keeps its number. */
export async function replaceImportCaseItem(importCaseId: string, lineNumber: number, productId: string, reason: string): Promise<ImportCaseDetail> {
  const response = await sendJson('PUT', `/trade/import-cases/${encodeURIComponent(importCaseId)}/items/${encodeURIComponent(lineNumber)}`, {
    productId,
    reason,
  });
  return parseImportCaseDetail(await response.json());
}

/** `DELETE /trade/import-cases/{id}/items/{line}` -> 200 with the updated detail; the line number is never reused. */
export async function removeImportCaseItem(importCaseId: string, lineNumber: number, reason: string): Promise<ImportCaseDetail> {
  const response = await sendJson('DELETE', `/trade/import-cases/${encodeURIComponent(importCaseId)}/items/${encodeURIComponent(lineNumber)}`, {
    reason,
  });
  return parseImportCaseDetail(await response.json());
}

// ---------------------------------------------------------------------------
// Proforma (S3-3). Every function maps 1:1 onto a real endpoint under `/api/v1/trade/proformas`.
// ---------------------------------------------------------------------------

export type ProformaQuery = {
  search?: string;
  importCaseId?: string;
  validity?: 'All' | 'Current' | 'Expired';
  page: number;
  pageSize: number;
};

/**
 * `GET /trade/proformas`: the company's Proformas, server-side search on the normalized number and
 * paging. A missing/other-company Proforma is a 404 with an empty body.
 */
export async function listProformas(queryValues: ProformaQuery, signal?: AbortSignal): Promise<ProformaListResponse> {
  const path = `/proformas${query({
    search: queryValues.search,
    importCaseId: queryValues.importCaseId,
    validity: queryValues.validity,
    page: queryValues.page,
    pageSize: queryValues.pageSize,
  })}`;
  return parseProformaListResponse(await tradeGet(path, signal));
}

/** `GET /trade/proformas/{id}`; 404 with an empty body for a missing or foreign Proforma. */
export async function getProforma(proformaId: string, signal?: AbortSignal): Promise<ProformaDetail> {
  return parseProformaDetail(await tradeGet(`/proformas/${encodeURIComponent(proformaId)}`, signal));
}

/** `GET /trade/proformas/{id}/revisions`: every Revision, oldest first. */
export async function listProformaRevisions(proformaId: string, signal?: AbortSignal): Promise<ProformaRevisionListResponse> {
  return parseProformaRevisionListResponse(await tradeGet(`/proformas/${encodeURIComponent(proformaId)}/revisions`, signal));
}

/** `GET /trade/proformas/{id}/revisions/{revisionNumber}`: one Revision with its lines and stages. */
export async function getProformaRevision(
  proformaId: string,
  revisionNumber: number,
  signal?: AbortSignal,
): Promise<ProformaRevisionDetail> {
  return parseProformaRevisionDetail(
    await tradeGet(`/proformas/${encodeURIComponent(proformaId)}/revisions/${encodeURIComponent(revisionNumber)}`, signal),
  );
}

/** `GET /trade/proformas/{id}/revisions/{from}/compare/{to}`: both Revisions and the changed field names. */
export async function compareProformaRevisions(
  proformaId: string,
  fromRevisionNumber: number,
  toRevisionNumber: number,
  signal?: AbortSignal,
): Promise<ProformaComparison> {
  return parseProformaComparison(
    await tradeGet(
      `/proformas/${encodeURIComponent(proformaId)}/revisions/${encodeURIComponent(fromRevisionNumber)}/compare/${encodeURIComponent(toRevisionNumber)}`,
      signal,
    ),
  );
}

function proformaWriteBody(body: CreateProformaBody): Record<string, unknown> {
  // Field by field (never a spread); no tenant, company or item cap ever travels.
  return {
    importCaseId: body.importCaseId,
    proformaNumber: body.proformaNumber,
    sellerPartyId: body.sellerPartyId,
    validUntil: body.validUntil,
    currencyCode: body.currencyCode,
    incotermCode: body.incotermCode,
    lines: body.lines.map((line) => ({
      productId: line.productId,
      quantity: line.quantity,
      unitCode: line.unitCode,
      unitPrice: line.unitPrice,
    })),
    finalAmount: body.finalAmount,
    stages: body.stages.map((stage) => ({
      methodCode: stage.methodCode,
      percent: stage.percent,
      amount: stage.amount,
    })),
  };
}

/**
 * `POST /trade/proformas` -> 201 with the created detail. A duplicate normalized number answers 409
 * `trade_proforma_number_duplicate`; a case without an active profile answers 409
 * `trade_profile_unavailable`; both are exposed as `ApiError.problemCode`.
 */
export async function createProforma(body: CreateProformaBody): Promise<ProformaDetail> {
  const response = await sendJson('POST', '/trade/proformas', proformaWriteBody(body));
  return parseProformaDetail(await response.json());
}

/**
 * `PUT /trade/proformas/{id}` -> 200 with the updated detail. Only the current Draft Revision changes
 * (A-3); `rowVersion` is the base64 token of the last read.
 */
export async function updateProformaDraft(proformaId: string, body: UpdateProformaDraftBody): Promise<ProformaDetail> {
  const response = await sendJson('PUT', `/trade/proformas/${encodeURIComponent(proformaId)}`, {
    validUntil: body.validUntil,
    currencyCode: body.currencyCode,
    incotermCode: body.incotermCode,
    lines: body.lines.map((line) => ({
      productId: line.productId,
      quantity: line.quantity,
      unitCode: line.unitCode,
      unitPrice: line.unitPrice,
    })),
    finalAmount: body.finalAmount,
    stages: body.stages.map((stage) => ({
      methodCode: stage.methodCode,
      percent: stage.percent,
      amount: stage.amount,
    })),
    ...(body.validityChangeReason === undefined ? {} : { validityChangeReason: body.validityChangeReason }),
    rowVersion: body.rowVersion,
  });
  return parseProformaDetail(await response.json());
}

/** `POST /trade/proformas/{id}/finalize` -> 200 with the updated detail; the Revision becomes immutable (A-3). */
export async function finalizeProforma(proformaId: string, body: FinalizeProformaBody): Promise<ProformaDetail> {
  const response = await sendJson('POST', `/trade/proformas/${encodeURIComponent(proformaId)}/finalize`, {
    rowVersion: body.rowVersion,
  });
  return parseProformaDetail(await response.json());
}

/** `POST /trade/proformas/{id}/revisions` -> 200 with the updated detail; the reason is mandatory (A-2/A-3). */
export async function createProformaRevision(proformaId: string, body: CreateProformaRevisionBody): Promise<ProformaDetail> {
  const response = await sendJson('POST', `/trade/proformas/${encodeURIComponent(proformaId)}/revisions`, {
    validUntil: body.validUntil,
    currencyCode: body.currencyCode,
    incotermCode: body.incotermCode,
    lines: body.lines.map((line) => ({
      productId: line.productId,
      quantity: line.quantity,
      unitCode: line.unitCode,
      unitPrice: line.unitPrice,
    })),
    finalAmount: body.finalAmount,
    stages: body.stages.map((stage) => ({
      methodCode: stage.methodCode,
      percent: stage.percent,
      amount: stage.amount,
    })),
    changeReason: body.changeReason,
    rowVersion: body.rowVersion,
  });
  return parseProformaDetail(await response.json());
}

/** `POST /trade/proformas/{id}/validity-changes` -> 200 with the updated detail; the reason is mandatory (A-2). */
export async function changeProformaValidity(proformaId: string, body: ChangeProformaValidityBody): Promise<ProformaDetail> {
  const response = await sendJson('POST', `/trade/proformas/${encodeURIComponent(proformaId)}/validity-changes`, {
    validUntil: body.validUntil,
    reason: body.reason,
    rowVersion: body.rowVersion,
  });
  return parseProformaDetail(await response.json());
}

/** `GET /trade/reference/currencies` -> every currency with its ISO code, minor units and names. */
export async function listCurrencies(signal?: AbortSignal): Promise<readonly CurrencyRef[]> {
  return parseCurrencies(await tradeGet('/reference/currencies', signal));
}

/** `GET /trade/reference/payment-methods` -> the five accepted settlement methods in catalog order. */
export async function listPaymentMethods(signal?: AbortSignal): Promise<readonly PaymentMethodRef[]> {
  return parsePaymentMethods(await tradeGet('/reference/payment-methods', signal));
}
