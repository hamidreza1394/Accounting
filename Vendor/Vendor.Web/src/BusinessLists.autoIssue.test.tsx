import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { BusinessLists } from './BusinessLists';

// The form has its own tests; here only what the list does after a successful save matters.
vi.mock('./LicenseForm', () => ({
  LicenseForm: ({ onSaved }: { onSaved: (saved?: { id?: string }) => void }) =>
    <>
      <button type="button" onClick={() => onSaved({ id: 'license-9' })}>ذخیرهٔ فرم</button>
      <button type="button" onClick={() => onSaved()}>ذخیرهٔ بدون شناسه</button>
    </>,
}));

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

const response = (body: unknown, status = 200) =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) });

const allowed = ['vendor.customers.read', 'vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue',
];

function stub({ installationId = 'installation-1' as string | null, decisionStatus = 200 } = {}) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL, _init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return response({ requestToken: 't' });
    if (url === '/api/vendor/licenses/license-9') return response({ installationId, status: 'Draft', rowVersion: 'AQ==' });
    if (url === '/api/vendor/approvals/pending/license/license-9') return response({ status: 'None' });
    if (url === '/api/vendor/licenses/license-9/approval-request') return response({ id: 'approval-9', status: 'Pending', rowVersion: 'Ag==' }, 202);
    if (url === '/api/vendor/approvals/approval-9/decision') {
      return response(decisionStatus === 200 ? { id: 'approval-9' } : { error: 'license_envelope_signing_key_untrusted' }, decisionStatus);
    }
    if (url.startsWith('/api/vendor/licenses/?')) {
      return response({ items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false });
    }
    return response({}, 404);
  });
  vi.stubGlobal('fetch', fetchMock);
  return (path: string) => fetchMock.mock.calls.some(([url]) => String(url) === path);
}

async function saveNewLicense(permissions = allowed) {
  render(<BusinessLists section="licenses" permissions={permissions} />);
  fireEvent.click(await screen.findByRole('button', { name: 'ثبت لایسنس' }));
  fireEvent.click(await screen.findByRole('button', { name: 'ذخیرهٔ فرم' }));
}

describe('automatic issuance after saving a license from the list (D-159)', () => {
  it('requests, approves and reports the issued license', async () => {
    const called = stub();
    await saveNewLicense();
    expect(await screen.findByText('لایسنس ثبت، تأیید و صادر شد.')).toBeInTheDocument();
    expect(called('/api/vendor/approvals/approval-9/decision')).toBe(true);
  });

  it('says the license is saved but not issued when the decision fails', async () => {
    stub({ decisionStatus: 409 });
    await saveNewLicense();
    expect(await screen.findByText(/لایسنس ثبت شد ولی صدور خودکار ناموفق بود: .*Trust/)).toBeInTheDocument();
    expect(screen.queryByText('لایسنس ثبت، تأیید و صادر شد.')).not.toBeInTheDocument();
  });

  it('leaves a license without an installation as a draft and sends no request', async () => {
    const called = stub({ installationId: null });
    await saveNewLicense();
    expect(await screen.findByText(/برای صدور، نصب آن را مشخص کنید/)).toBeInTheDocument();
    expect(called('/api/vendor/licenses/license-9/approval-request')).toBe(false);
  });

  it('only saves the draft when the session may not issue', async () => {
    const called = stub();
    await saveNewLicense(allowed.filter(code => code !== 'vendor.licenses.issue'));
    expect(await screen.findByText('لایسنس پیش‌نویس ثبت شد.')).toBeInTheDocument();
    await waitFor(() => expect(called('/api/vendor/licenses/license-9')).toBe(false));
  });

  it('says so when the created license has no readable id', async () => {
    stub();
    render(<BusinessLists section="licenses" permissions={allowed} />);
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت لایسنس' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ذخیرهٔ بدون شناسه' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('صدور خودکار انجام نشد');
  });

  it('does not show a late failure on another section', async () => {
    stub({ decisionStatus: 409 });
    const { rerender } = render(<BusinessLists section="licenses" permissions={allowed} />);
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت لایسنس' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ذخیرهٔ فرم' }));
    rerender(<BusinessLists section="customers" permissions={allowed} />);
    await waitFor(() => expect(vi.mocked(fetch).mock.calls.some(([url]) => String(url).endsWith('/decision'))).toBe(true));
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(screen.queryByText(/صدور خودکار ناموفق بود/)).not.toBeInTheDocument();
  });

  it('issues a saved draft from its row and keeps the failure of another license', async () => {
    stub({ decisionStatus: 409 });
    const inner = vi.mocked(fetch).getMockImplementation()!;
    vi.mocked(fetch).mockImplementation(async (input, init) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/licenses/?')) {
        return response({
          items: [{ id: 'license-7', licenseNumber: 'LIC-7', status: 'Draft', rowVersion: 'AQ==' }],
          page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }) as unknown as Response;
      }
      if (url === '/api/vendor/licenses/license-7') return response({ installationId: 'i', status: 'Issued', rowVersion: 'AQ==' }) as unknown as Response;
      return inner(input, init);
    });
    await saveNewLicense();
    await screen.findByText(/صدور خودکار ناموفق بود/);

    fireEvent.click(await screen.findByRole('button', { name: 'صدور لایسنس LIC-7' }));
    expect(await screen.findByText('لایسنس ثبت، تأیید و صادر شد.')).toBeInTheDocument();
    expect(screen.getByText(/صدور خودکار ناموفق بود/)).toBeInTheDocument();
  });
});
