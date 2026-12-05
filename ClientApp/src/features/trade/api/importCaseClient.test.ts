import { describe, expect, it } from 'vitest';
import { ApiError } from '@/api/client';
import { TradeContractError, parseImportCaseDetail, parseImportCaseListResponse } from './tradeTypes';
import { addImportCaseItem, createImportCase, getImportCase, listImportCases, removeImportCaseItem, replaceImportCaseItem } from './tradeClient';
import { importCaseDetail, importCaseId, importCaseList, importCaseSummary, otherProductId, problem, productId } from '../test/tradeFixtures';
import { stubTradeApi } from '../test/tradeTestUtils';

const createBody = {
  caseNumber: 'FM-3001',
  productIds: [productId],
  replacesImportCaseId: null,
  replacementReason: null,
  replacementEvidenceReference: null,
};

describe('import case client reads', () => {
  it('sends exactly the documented list query and nothing ownership-related', async () => {
    const { calls } = stubTradeApi({ 'GET /api/v1/trade/import-cases': { status: 200, body: importCaseList([importCaseSummary()]) } });
    await listImportCases({ search: 'fm-3001', page: 2, pageSize: 50 });
    await listImportCases({ page: 1, pageSize: 20 });
    expect(calls[0]?.url.search).toBe(`?search=${encodeURIComponent('fm-3001')}&page=2&pageSize=50`);
    expect(calls[1]?.url.search).toBe('?page=1&pageSize=20');
    expect(calls.map((call) => call.url.search).join('')).not.toMatch(/tenant|company/i);
  });

  it('reads one case by an encoded id and parses the detail with its history', async () => {
    const { calls } = stubTradeApi({ [`GET /api/v1/trade/import-cases/${importCaseId}`]: { status: 200, body: importCaseDetail() } });
    const detail = await getImportCase(importCaseId);
    expect(detail.caseNumberDisplay).toBe('FM-3001');
    expect(detail.itemHistory[0]?.kind).toBe('Added');
    expect(detail.itemHistory[0]?.reason).toBeNull();
    expect(calls[0]?.url.pathname).toBe(`/api/v1/trade/import-cases/${importCaseId}`);
  });

  it('rejects an unknown change kind or a malformed row as a contract error', () => {
    expect(() => parseImportCaseDetail({ ...importCaseDetail(), itemHistory: [{ ...importCaseDetail().itemHistory[0], kind: 'Edited' }] })).toThrow(
      TradeContractError,
    );
    expect(() => parseImportCaseListResponse({ items: [{}], page: 1, pageSize: 1, totalCount: 1 })).toThrow(TradeContractError);
    expect(() => parseImportCaseListResponse(null)).toThrow(TradeContractError);
    expect(() => parseImportCaseDetail({ ...importCaseDetail(), items: [{ lineNumber: 0, product: null }] })).toThrow(TradeContractError);
  });

  it('maps a foreign or missing case to a 404 ApiError with no body', async () => {
    stubTradeApi({ [`GET /api/v1/trade/import-cases/${importCaseId}`]: { status: 404 } });
    const notFound = await getImportCase(importCaseId).catch((cause: unknown) => cause);
    expect(notFound).toBeInstanceOf(ApiError);
    expect((notFound as ApiError).status).toBe(404);
  });
});

describe('import case client writes', () => {
  it('POSTs the create body field by field with the anti-forgery header and parses the 201 detail', async () => {
    const { calls } = stubTradeApi({ 'POST /api/v1/trade/import-cases': { status: 201, body: importCaseDetail() } });
    const created = await createImportCase({ ...createBody, productIds: [productId, otherProductId] });
    expect(created.caseNumberDisplay).toBe('FM-3001');
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.headers['X-XSRF-TOKEN']).toBe('token');
    expect(post?.body).toEqual({ ...createBody, productIds: [productId, otherProductId] });
    expect(post?.body).not.toHaveProperty('tenantId');
    expect(post?.body).not.toHaveProperty('maxItemsPerCase');
  });

  it('POSTs the replacement fields only when the case replaces another one', async () => {
    const { calls } = stubTradeApi({ 'POST /api/v1/trade/import-cases': { status: 201, body: importCaseDetail() } });
    await createImportCase({
      caseNumber: 'FM-3002',
      productIds: [],
      replacesImportCaseId: importCaseSummary().id,
      replacementReason: 'خطای شماره در سامانه',
      replacementEvidenceReference: 'letter/2026/077',
    });
    const post = calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({
      caseNumber: 'FM-3002',
      productIds: [],
      replacesImportCaseId: importCaseSummary().id,
      replacementReason: 'خطای شماره در سامانه',
      replacementEvidenceReference: 'letter/2026/077',
    });
  });

  it('sends the item changes to the line routes with the mandatory reason', async () => {
    const { calls } = stubTradeApi({
      [`POST /api/v1/trade/import-cases/${importCaseId}/items`]: { status: 200, body: importCaseDetail() },
      [`PUT /api/v1/trade/import-cases/${importCaseId}/items/1`]: { status: 200, body: importCaseDetail() },
      [`DELETE /api/v1/trade/import-cases/${importCaseId}/items/1`]: { status: 200, body: importCaseDetail() },
    });
    await addImportCaseItem(importCaseId, productId, 'کالای فراموش‌شده');
    await replaceImportCaseItem(importCaseId, 1, otherProductId, 'کالای اشتباه بارگیری شد');
    await removeImportCaseItem(importCaseId, 1, 'کالا از پرونده حذف شد');
    const post = calls.find((call) => call.method === 'POST');
    const put = calls.find((call) => call.method === 'PUT');
    const remove = calls.find((call) => call.method === 'DELETE');
    expect(post?.body).toEqual({ productId, reason: 'کالای فراموش‌شده' });
    expect(put?.url.pathname).toBe(`/api/v1/trade/import-cases/${importCaseId}/items/1`);
    expect(put?.body).toEqual({ productId: otherProductId, reason: 'کالای اشتباه بارگیری شد' });
    expect(remove?.body).toEqual({ reason: 'کالا از پرونده حذف شد' });
  });

  it('surfaces the business 409s with their machine codes', async () => {
    stubTradeApi({ 'POST /api/v1/trade/import-cases': problem(409, 'trade_import_case_number_duplicate') });
    const duplicate = (await createImportCase(createBody).catch((cause: unknown) => cause)) as ApiError;
    expect(duplicate.status).toBe(409);
    expect(duplicate.problemCode).toBe('trade_import_case_number_duplicate');

    stubTradeApi({ [`POST /api/v1/trade/import-cases/${importCaseId}/items`]: problem(409, 'trade_items_locked') });
    const locked = (await addImportCaseItem(importCaseId, productId, 'دلیل').catch((cause: unknown) => cause)) as ApiError;
    expect(locked.problemCode).toBe('trade_items_locked');

    stubTradeApi({ 'POST /api/v1/trade/import-cases': problem(409, 'trade_profile_unavailable') });
    const noProfile = (await createImportCase(createBody).catch((cause: unknown) => cause)) as ApiError;
    expect(noProfile.problemCode).toBe('trade_profile_unavailable');
  });
});
