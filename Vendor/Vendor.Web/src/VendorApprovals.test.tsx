import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';import { VendorApprovals } from './VendorApprovals';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

describe('Vendor approval queue', () => {
  it('reviews a pending request with a fresh antiforgery token and refreshes the queue', async () => {
    const approval = {
      id: 'approval-1',
      resourceType: 'installation',
      resourceId: 'installation-1',
      targetStatus: 'Suspended',
      requestedByUserId: 'requester-1',
      requestedAtUtc: '2026-10-27T08:00:00Z',
      status: 'Pending',
      rowVersion: 'AQIDBAUGBwg=',
    };
    let listCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        listCalls += 1;
        return Promise.resolve(response({
          items: listCalls === 1 ? [approval] : [],
          page: 1, pageSize: 100, totalCount: listCalls === 1 ? 1 : 0,
          totalPages: listCalls === 1 ? 1 : 0, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-approval' }));
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST')
        return Promise.resolve(response({ ...approval, status: 'Approved' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review']} />);
    expect(await screen.findByText('تعلیق')).toBeInTheDocument();
    expect(screen.getByText('مدیر مجاز می‌تواند درخواست ثبت‌شده را خودش تأیید یا رد کند.')).toBeInTheDocument();

    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-1' }));
    expect(await screen.findByRole('status')).toHaveTextContent('درخواست تأیید و تغییر وضعیت اعمال شد.');
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-1/decision', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-approval' },
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'AQIDBAUGBwg=', comment: null }),
    }));
    expect(await screen.findByText('درخواست در انتظاری وجود ندارد.')).toBeInTheDocument();
    expect(fetchMock.mock.calls.filter(([url, init]) => String(url).includes('/decision') && init?.method === 'POST')).toHaveLength(1);
  });

  it('renders payment verification requests with their dedicated labels and reviews them', async () => {
    const paymentApproval = {
      id: 'approval-2',
      resourceType: 'salesOrderPayment',
      resourceId: 'payment-9',
      targetStatus: 'Verified',
      requestedByUserId: 'requester-2',
      requestedAtUtc: '2026-11-20T10:00:00Z',
      status: 'Pending',
      rowVersion: 'AQIDBAUGBwg=',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        return Promise.resolve(response({
          items: [paymentApproval],
          page: 1, pageSize: 100, totalCount: 1,
          totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-payment' }));
      if (url === '/api/vendor/approvals/approval-2/decision' && init?.method === 'POST')
        return Promise.resolve(response({ ...paymentApproval, status: 'Approved' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review']} />);
    expect(await screen.findByText('پرداخت سفارش')).toBeInTheDocument();
    expect(screen.getByText('تأیید پرداخت')).toBeInTheDocument();
    expect(screen.queryByText('نصب')).not.toBeInTheDocument();

    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-2' }));
    expect(await screen.findByRole('status')).toHaveTextContent('درخواست تأیید و تغییر وضعیت اعمال شد.');
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-2/decision', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-payment' },
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'AQIDBAUGBwg=', comment: null }),
    }));
  });

  it('previews amendments from the approvals list without license-read detail access', async () => {
    const amendmentSnapshot = JSON.stringify({ deploymentModel: 'dedicated', maxCompanies: 5,
      draft: {
        subjects: [{ subjectReference: 'subject-0001', subjectKind: 'individual', descriptor: 'شخص حقیقی', modules: ['finance'],
          moduleTerms: [{ code: 'finance', supportUntilUtc: null, updatesUntilUtc: null }],
          features: [{ code: 'enabled-feature', type: 'enabled', enabled: false }] }],
        companies: [{ companyReference: 'company-0001', subjectReference: 'subject-0001', descriptor: 'شرکت تخصیص‌یافته',
          modules: ['finance'], maxUsers: 3, features: [{ code: 'max-feature', type: 'max_count', maxCount: 7 }] }],
      } });
    const amendmentApproval = {
      id: 'approval-3',
      resourceType: 'licenseAmendment',
      resourceId: 'amendment-7',
      targetStatus: 'Issued',
      requestedByUserId: 'requester-3',
      requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending',
      rowVersion: 'AQIDBAUGBwg=',
      baseSequence: 4,
      reason: 'افزودن محدوده فردی',
      requestedEntitlementsJson: amendmentSnapshot,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        return Promise.resolve(response({
          items: [amendmentApproval],
          page: 1, pageSize: 100, totalCount: 1,
          totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-amendment' }));
      if (url === '/api/vendor/approvals/approval-3/decision' && init?.method === 'POST')
        return Promise.resolve(response({ ...amendmentApproval, status: 'Approved' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review', 'vendor.licenses.issue']} />);
    expect(await screen.findByText('Amendment لایسنس')).toBeInTheDocument();
    expect(screen.getByText('صدور Amendment')).toBeInTheDocument();
    expect(screen.queryByText('نصب')).not.toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-3' }));
    expect(await screen.findByText('پیش‌نمایش کامل Amendment')).toBeInTheDocument();
    expect(screen.getByText('BaseSequence')).toBeInTheDocument();
    expect(screen.getByText('افزودن محدوده فردی')).toBeInTheDocument();
    expect(screen.getByText(/شخص حقیقی/)).toBeInTheDocument();
    expect(screen.getAllByText(/subject-0001/)).toHaveLength(2);
    expect(screen.getByText(/customer_enforcement_not_ready/)).toBeInTheDocument();
    expect(screen.getByText(/enabled-feature — غیرفعال/)).toBeInTheDocument();
    expect(screen.getByText(/max-feature — سقف=7/)).toBeInTheDocument();
    expect(screen.getByText(/شرکت تخصیص‌یافته/)).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes('/license-amendment-requests/'))).toBe(false);
    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-3' }));
    const finalConfirm = await screen.findByRole('button', { name: 'تأیید نهایی' });
    expect(fetchMock.mock.calls.filter(([url, init]) => String(url).includes('/decision') && init?.method === 'POST')).toHaveLength(0);
    fireEvent.click(finalConfirm);
    fireEvent.click(finalConfirm);
    expect(await screen.findByRole('status')).toHaveTextContent('درخواست تأیید و تغییر وضعیت اعمال شد.');
    expect(fetchMock.mock.calls.filter(([url, init]) => String(url).includes('/decision') && init?.method === 'POST')).toHaveLength(1);
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-3/decision', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-amendment' },
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'AQIDBAUGBwg=', comment: null }),
    }));
  });

  it('does not render amendment details when the server redacts them for a read-only caller', async () => {
    const approval = {
      id: 'approval-redacted', resourceType: 'licenseAmendment', resourceId: 'amendment-redacted',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=', baseSequence: null, reason: null,
      requestedEntitlementsJson: null,
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/approvals/?')) return Promise.resolve(response({
        items: [approval], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    }));
    render(<VendorApprovals permissions={['vendor.approvals.read']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-redacted' }));
    expect(await screen.findByText('Snapshot این درخواست در دسترس نیست.')).toBeInTheDocument();
    expect(screen.queryByText(/subject-0001/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تأیید درخواست approval-redacted' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'رد درخواست approval-redacted' })).toBeDisabled();
  });

  it('does not mislabel a redacted snapshot as legacy for a fully permissioned caller', async () => {
    const approval = {
      id: 'approval-out-of-scope', resourceType: 'licenseAmendment', resourceId: 'amendment-out-of-scope',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=', baseSequence: null, reason: null,
      requestedEntitlementsJson: null,
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/approvals/?')) return Promise.resolve(response({
        items: [approval], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    }));
    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-out-of-scope' }));
    expect(await screen.findByText('Snapshot این درخواست در دسترس نیست.')).toBeInTheDocument();
    expect(screen.queryByText(/این Amendment قدیمی Snapshot v3 ندارد/)).not.toBeInTheDocument();
    expect(screen.queryByText(/subject-0001/)).not.toBeInTheDocument();
  });

  it('keeps amendment controls disabled when review permission exists without issuance permission', async () => {
    const approval = {
      id: 'approval-no-issue', resourceType: 'licenseAmendment', resourceId: 'amendment-no-issue',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=', baseSequence: null, reason: null,
      requestedEntitlementsJson: null,
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/approvals/?')) return Promise.resolve(response({
        items: [approval], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    }));
    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-no-issue' }));
    expect(await screen.findByText('Snapshot این درخواست در دسترس نیست.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تأیید درخواست approval-no-issue' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'رد درخواست approval-no-issue' })).toBeDisabled();
  });

  it('blocks approval but allows rejection of a structurally invalid nested snapshot', async () => {
    const approval = {
      id: 'approval-invalid', resourceType: 'licenseAmendment', resourceId: 'amendment-invalid',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=', baseSequence: 2, reason: 'snapshot corruption',
      requestedEntitlementsJson: JSON.stringify({ deploymentModel: 'cloud', maxCompanies: 1,
        draft: { subjects: [{ subjectReference: 'subject-1', subjectKind: 'legal', modules: ['finance'],
          moduleTerms: [{ code: 'finance', accessUntilUtc: null }], features: [] }],
          companies: [{ companyReference: 'company-1', subjectReference: 'subject-1', modules: ['finance'],
            maxUsers: 1, features: 'not-an-array' }] } }),
    };
    let listCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        listCalls += 1;
        return Promise.resolve(response({ items: listCalls === 1 ? [approval] : [], page: 1, pageSize: 25,
          totalCount: listCalls === 1 ? 1 : 0, totalPages: listCalls === 1 ? 1 : 0, hasPreviousPage: false, hasNextPage: false }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-invalid' }));
      if (url === '/api/vendor/approvals/approval-invalid/decision' && init?.method === 'POST')
        return Promise.resolve(response({ ...approval, status: 'Rejected' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review', 'vendor.licenses.issue']} />);

    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-invalid' }));
    expect(screen.getAllByRole('alert').some(element => element.textContent?.includes('Snapshot ثبت‌شده معتبر نیست'))).toBe(true);
    expect(screen.getByRole('button', { name: 'تأیید درخواست approval-invalid' })).toBeDisabled();
    const reject = screen.getByRole('button', { name: 'رد درخواست approval-invalid' });
    expect(reject).toBeEnabled();
    fireEvent.click(reject);
    const finalConfirm = await screen.findByRole('button', { name: 'تأیید نهایی' });
    expect(finalConfirm).toBeEnabled();
    fireEvent.click(finalConfirm);
    expect(await screen.findByRole('status')).toHaveTextContent('درخواست رد شد.');
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-invalid/decision', expect.objectContaining({
      body: JSON.stringify({ decision: 'Rejected', rowVersion: 'AQIDBAUGBwg=', comment: null }),
    }));
  });

  it('renders the invalid-snapshot alert instead of throwing for a null Company entry', async () => {
    const approval = {
      id: 'approval-null-company', resourceType: 'licenseAmendment', resourceId: 'amendment-null-company',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=',
      requestedEntitlementsJson: JSON.stringify({ deploymentModel: 'cloud', maxCompanies: 1,
        draft: { subjects: [], companies: [null] } }),
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/approvals/?')) return Promise.resolve(response({
        items: [approval], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    }));
    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-null-company' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Snapshot ثبت‌شده معتبر نیست');
    expect(screen.getByRole('button', { name: 'تأیید درخواست approval-null-company' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'رد درخواست approval-null-company' })).toBeEnabled();
  });

  it('drops a stale confirmation when the pending approval version changes', async () => {
    const approval = {
      id: 'approval-stale', resourceType: 'licenseAmendment', resourceId: 'amendment-stale',
      targetStatus: 'Issued', requestedByUserId: 'requester', requestedAtUtc: '2026-11-20T11:00:00Z',
      status: 'Pending', rowVersion: 'AQIDBAUGBwg=',
      requestedEntitlementsJson: JSON.stringify({ deploymentModel: 'dedicated', maxCompanies: 1,
        draft: { subjects: [{ subjectReference: 'subject-1', subjectKind: 'individual', descriptor: 'فرد',
          modules: [], moduleTerms: [], features: [] }], companies: [] } }),
    };
    let listCalls = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/approvals/?')) {
        listCalls += 1;
        return Promise.resolve(response({ items: [{ ...approval, rowVersion: listCalls === 1 ? 'AQIDBAUGBwg=' : 'CQkJCAo=' }],
          page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false }));
      }
      return Promise.resolve(response({}, 404));
    }));
    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'پیش‌نمایش Amendment approval-stale' }));
    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-stale' }));
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });

  it('shows a specific Persian message when license signing is unavailable and keeps the request retryable', async () => {
    const approval = {
      id: 'approval-3', resourceType: 'installation', resourceId: 'installation-3', targetStatus: 'Active',
      requestedByUserId: 'requester-1', requestedAtUtc: '2026-12-11T08:00:00Z', status: 'Pending', rowVersion: 'AQIDBAUGBwg=',
    };
    let decisions = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        return Promise.resolve(response({
          items: [approval], page: 1, pageSize: 100, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-approval' }));
      if (url === '/api/vendor/approvals/approval-3/decision' && init?.method === 'POST') {
        decisions += 1;
        return Promise.resolve(response({ error: 'license_issuance_unavailable' }, 503));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-3' }));

    expect(await screen.findByText(/امضای دیجیتال لایسنس انجام نشد/)).toBeInTheDocument();
    expect(screen.queryByText('عملیات انجام نشد؛ وضعیت درخواست را تازه‌سازی کنید.')).not.toBeInTheDocument();
    // The request is still listed (not Approved) and the approve button is still usable for a retry.
    const retry = await screen.findByRole('button', { name: 'تأیید درخواست approval-3' });
    expect(retry).toBeEnabled();
    fireEvent.click(retry);
    await waitFor(() => expect(decisions).toBe(2));
  });

  it('tells the operator what to do when the open setup selects another installation', async () => {
    const approval = {
      id: 'approval-4', resourceType: 'installation', resourceId: 'installation-4', targetStatus: 'Active',
      requestedByUserId: 'requester-1', requestedAtUtc: '2026-12-11T08:00:00Z', status: 'Pending', rowVersion: 'AQIDBAUGBwg=',
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/approvals/?')) {
        return Promise.resolve(response({
          items: [approval], page: 1, pageSize: 100, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-approval' }));
      if (url === '/api/vendor/approvals/approval-4/decision' && init?.method === 'POST') {
        return Promise.resolve(response({ error: 'setup_selection_changed' }, 409));
      }
      return Promise.resolve(response({}, 404));
    }));

    render(<VendorApprovals permissions={['vendor.approvals.read', 'vendor.approvals.review']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'تأیید درخواست approval-4' }));

    expect(await screen.findByText(/نصبی غیر از نصب این لایسنس را انتخاب کرده است؛ چیزی صادر نشد/)).toBeInTheDocument();
  });
});
