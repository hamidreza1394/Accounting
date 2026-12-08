import { describe, expect, it } from 'vitest';
import { ApiError } from '@/api/client';
import { TradeContractError, parseProformaComparison, parseProformaDetail, parseProformaListResponse, parseProformaRevisionDetail } from './tradeTypes';
import {
  changeProformaValidity,
  compareProformaRevisions,
  createProforma,
  createProformaRevision,
  finalizeProforma,
  getProforma,
  getProformaRevision,
  listProformaRevisions,
  listProformas,
  updateProformaDraft,
} from './tradeClient';
import {
  proformaCapabilities,
  proformaDetail,
  proformaId,
  proformaList,
  proformaRevisionId,
  proformaRevisionSummary,
  proformaRevisionView,
  proformaSummary,
  rowVersion,
} from '../test/tradeFixtures';
import { capabilitiesRoute, stubTradeApi } from '../test/tradeTestUtils';

const listQuery = { page: 1, pageSize: 20 };

describe('proforma client reads', () => {
  it('sends the documented list query and parses the rows', async () => {
    const { calls } = stubTradeApi({
      ...capabilitiesRoute(proformaCapabilities),
      'GET /api/v1/trade/proformas': { status: 200, body: proformaList([proformaSummary()]) },
    });
    const response = await listProformas({ ...listQuery, search: 'PF-1', validity: 'Current' });
    expect(response.totalCount).toBe(1);
    expect(response.items[0]?.status).toBe('Draft');
    expect(calls[0]?.url.search).toBe(`?search=PF-1&validity=Current&page=1&pageSize=20`);
    expect(calls[0]?.url.search).not.toMatch(/tenant|company/i);
  });

  it('reads one proforma and parses the detail with its row version', async () => {
    stubTradeApi({ [`GET /api/v1/trade/proformas/${proformaId}`]: { status: 200, body: proformaDetail() } });
    const detail = await getProforma(proformaId);
    expect(detail.proformaNumberDisplay).toBe('PF-1001');
    expect(detail.rowVersion).toBe(rowVersion);
    expect(detail.revisions).toHaveLength(1);
    expect(() => parseProformaDetail({ ...proformaDetail(), status: 'Nope' })).toThrow(TradeContractError);
    expect(() => parseProformaDetail({ ...proformaDetail(), validUntil: '2027/03/20' })).toThrow(TradeContractError);
  });

  it('reads the revisions and one revision', async () => {
    stubTradeApi({
      [`GET /api/v1/trade/proformas/${proformaId}/revisions`]: {
        status: 200,
        body: { items: [proformaRevisionSummary()] },
      },
      [`GET /api/v1/trade/proformas/${proformaId}/revisions/1`]: {
        status: 200,
        body: { revision: proformaRevisionView() },
      },
    });
    const history = await listProformaRevisions(proformaId);
    expect(history.items[0]?.revisionNumber).toBe(1);
    const revision = await getProformaRevision(proformaId, 1);
    expect(revision.revision.lines[0]?.tradeQuantity).toBe('1000');
    expect(revision.revision.stages[0]?.methodCode).toBe('TT');
    expect(() => parseProformaRevisionDetail({ revision: { ...proformaRevisionView(), isFinalized: 'no' } })).toThrow(TradeContractError);
  });

  it('compares two revisions and names the changed fields', async () => {
    stubTradeApi({
      [`GET /api/v1/trade/proformas/${proformaId}/revisions/1/compare/2`]: {
        status: 200,
        body: {
          proformaId,
          fromRevisionId: proformaRevisionId,
          fromRevisionNumber: 1,
          toRevisionId: '3b1f5c70-bbbb-4000-8000-00000000f003',
          toRevisionNumber: 2,
          changedFields: ['validUntil'],
          from: proformaRevisionView(),
          to: proformaRevisionView({ revisionNumber: 2, validUntil: '2027-06-20' }),
        },
      },
    });
    const comparison = await compareProformaRevisions(proformaId, 1, 2);
    expect(comparison.changedFields).toEqual(['validUntil']);
    expect(() => parseProformaComparison({ ...comparison, changedFields: 'validUntil' })).toThrow(TradeContractError);
  });

  it('rejects a list row with an unknown status or a malformed body', () => {
    expect(() => parseProformaListResponse({ items: [{ ...proformaSummary(), status: 'X' }], page: 1, pageSize: 1, totalCount: 1 })).toThrow(TradeContractError);
    expect(() => parseProformaListResponse(null)).toThrow(TradeContractError);
  });
});

describe('proforma client writes', () => {
  it('creates with the documented body: no tenant, company or cap ever travels', async () => {
    const { writes } = stubTradeApi({
      ...capabilitiesRoute(proformaCapabilities),
      'POST /api/v1/trade/proformas': { status: 201, body: proformaDetail() },
    });
    await createProforma({
      importCaseId: '3b1f5c70-7777-4000-8000-00000000e001',
      proformaNumber: 'PF-1001',
      sellerPartyId: '3b1f5c70-1111-4000-8000-00000000a001',
      validUntil: '2027-03-20',
      currencyCode: 'USD',
      incotermCode: 'FOB',
      lines: [{ productId: '3b1f5c70-3333-4000-8000-00000000b001', quantity: '1000', unitCode: 'KGM', unitPrice: '1' }],
      finalAmount: '1000',
      stages: [{ methodCode: 'TT', percent: '100', amount: null }],
    });
    const body = writes()[0]?.body as Record<string, unknown>;
    expect(body).toMatchObject({ proformaNumber: 'PF-1001', currencyCode: 'USD', incotermCode: 'FOB' });
    expect(JSON.stringify(body)).not.toMatch(/tenant|company|maxItems/i);
  });

  it('sends the row version of the read on draft edit, finalize, revision and validity change', async () => {
    const { writes } = stubTradeApi({
      ...capabilitiesRoute(proformaCapabilities),
      [`PUT /api/v1/trade/proformas/${proformaId}`]: { status: 200, body: proformaDetail() },
      [`POST /api/v1/trade/proformas/${proformaId}/finalize`]: { status: 200, body: proformaDetail({ status: 'Finalized' }) },
      [`POST /api/v1/trade/proformas/${proformaId}/revisions`]: { status: 200, body: proformaDetail({ currentRevisionNumber: 2 }) },
      [`POST /api/v1/trade/proformas/${proformaId}/validity-changes`]: { status: 200, body: proformaDetail() },
    });
    const terms = {
      validUntil: '2027-03-20',
      currencyCode: 'USD',
      incotermCode: 'FOB',
      lines: [{ productId: '3b1f5c70-3333-4000-8000-00000000b001', quantity: '1000', unitCode: 'KGM', unitPrice: '1' }],
      finalAmount: '1000',
      stages: [{ methodCode: 'TT', percent: '100', amount: null }],
    } as const;

    await updateProformaDraft(proformaId, { ...terms, rowVersion });
    await finalizeProforma(proformaId, { rowVersion });
    await createProformaRevision(proformaId, { ...terms, changeReason: 'اصلاح شرایط', rowVersion });
    await changeProformaValidity(proformaId, { validUntil: '2027-06-20', reason: 'تمدید', rowVersion });

    const bodies = writes().map((call) => call.body as Record<string, unknown>);
    expect(bodies).toHaveLength(4);
    for (const body of bodies) expect(body.rowVersion).toBe(rowVersion);
    expect(bodies[2]).toMatchObject({ changeReason: 'اصلاح شرایط' });
    expect(bodies[3]).toMatchObject({ reason: 'تمدید', validUntil: '2027-06-20' });
    expect(bodies[1]).toEqual({ rowVersion });
  });

  it('exposes the 409 machine codes as ApiError.problemCode', async () => {
    stubTradeApi({ 'POST /api/v1/trade/proformas': { status: 409, body: { title: 'تکراری', status: 409, detail: 'trade_proforma_number_duplicate' } } });
    const cause = await createProforma({
      importCaseId: '3b1f5c70-7777-4000-8000-00000000e001',
      proformaNumber: 'PF-1001',
      sellerPartyId: '3b1f5c70-1111-4000-8000-00000000a001',
      validUntil: '2027-03-20',
      currencyCode: 'USD',
      incotermCode: null,
      lines: [{ productId: '3b1f5c70-3333-4000-8000-00000000b001', quantity: '1', unitCode: 'KGM', unitPrice: '1' }],
      finalAmount: '1',
      stages: [{ methodCode: 'TT', percent: '100', amount: null }],
    }).catch((error: unknown) => error);
    expect(cause).toBeInstanceOf(ApiError);
    expect((cause as ApiError).problemCode).toBe('trade_proforma_number_duplicate');
  });
});
