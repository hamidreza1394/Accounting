import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ProvisioningForm } from './ProvisioningForm';

// The default fiscal period follows "today"; pin the clock (Date only) so expectations are stable.
// 2026-10-28 is 1405/08/06, so the default period is 1405/01/01 – 1405/12/29 (2026-03-21 – 2027-03-20).
beforeEach(() => { vi.useFakeTimers({ toFake: ['Date'] }); vi.setSystemTime(new Date(2026, 9, 28, 10)); });
afterEach(() => { cleanup(); vi.useRealTimers(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

const textbox = (name: string) => screen.getByRole('textbox', { name });

const combobox = (name: string) => screen.getByRole('combobox', { name });
async function chooseOption(name: string, option: string | RegExp) {
  fireEvent.click(combobox(name));
  fireEvent.click(await screen.findByRole('option', { name: option }));
}
/** A valid form is reviewed first; the second button sends it. */
async function submitWithReview() {
  fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
  const confirm = await screen.findByRole('button', { name: /ثبت نهایی درخواست راه‌اندازی/ });
  await waitFor(() => expect(confirm).toBeEnabled());
  fireEvent.click(confirm);
}

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

describe('Vendor customer provisioning form', () => {
  // 0 = the create response carries no rowVersion, so nothing can be approved automatically.
  it.each([200, 503, 0])('approves a new request by itself and closes only when the decision answered %i successfully', async decisionStatus => {
    let created = false;
    let decided = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: created ? [{
          id: 'provision-1', requestId: 'request-1', status: 'AwaitingSigner',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64),
        }] : [] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf-provisioning' });
      if (url === '/api/vendor/provisioning-requests/' && init?.method === 'POST') {
        created = true;
        return response({ id: 'provision-1', status: 'AwaitingSigner', ...(decisionStatus ? { rowVersion: 'AQ==' } : {}) }, 201);
      }
      if (url === '/api/vendor/provisioning-requests/provision-1/approval-request') {
        return response({ id: 'approval-1', status: 'Pending', rowVersion: 'Ag==' }, 202);
      }
      if (url === '/api/vendor/approvals/approval-1/decision') {
        decided = true;
        return response(decisionStatus === 200 ? { id: 'approval-1' } : { error: 'service_unavailable' }, decisionStatus);
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValueOnce('request-1').mockReturnValue('request-2') });

    const onSaved = vi.fn();
    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه" onCancel={vi.fn()} onSaved={onSaved} canRequestApproval />);

    const form = screen.getByRole('button', { name: 'بررسی پیش از ثبت' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');

    await waitFor(() => expect(combobox('نصب مقصد')).toHaveAttribute('data-value', 'install-1'));
    await waitFor(() => expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', 'license-1'));
    expect(combobox('نوع شرکت')).toHaveAttribute('data-value', 'independent');
    await waitFor(() => expect(screen.getByLabelText('مالی')).toBeChecked());

    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت حسابداری نمونه' } });
    fireEvent.change(textbox('نام کاربری مدیر اولیه'), { target: { value: 'initial-admin' } });
    fireEvent.change(textbox('ایمیل مدیر اولیه'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByLabelText('فروش'));
    await submitWithReview();

    if (decisionStatus) await waitFor(() => expect(decided).toBe(true));
    if (decisionStatus === 200) await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    else {
      expect(await screen.findByRole('alert')).toBeInTheDocument();
      expect(onSaved).not.toHaveBeenCalled();
      if (!decisionStatus) expect(decided).toBe(false);
    }
  });

  it('submits only setup metadata with antiforgery and shows the truthful awaiting-signer state', async () => {
    let created = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: created ? [{
          id: 'provision-1', requestId: 'request-1', status: 'AwaitingSigner',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64),
        }] : [] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf-provisioning' });
      if (url === '/api/vendor/provisioning-requests/' && init?.method === 'POST') {
        created = true;
        return response({ id: 'provision-1', status: 'AwaitingSigner' }, 201);
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValueOnce('request-1').mockReturnValue('request-2') });

    const onSaved = vi.fn();
    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه" onCancel={vi.fn()} onSaved={onSaved} />);

    const form = screen.getByRole('button', { name: 'بررسی پیش از ثبت' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');

    await waitFor(() => expect(combobox('نصب مقصد')).toHaveAttribute('data-value', 'install-1'));
    await waitFor(() => expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', 'license-1'));
    expect(combobox('نوع شرکت')).toHaveAttribute('data-value', 'independent');
    await waitFor(() => expect(screen.getByLabelText('مالی')).toBeChecked());

    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت حسابداری نمونه' } });
    fireEvent.change(textbox('نام کاربری مدیر اولیه'), { target: { value: 'initial-admin' } });
    fireEvent.change(textbox('ایمیل مدیر اولیه'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByLabelText('فروش'));
    await submitWithReview();

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    await screen.findByText('در انتظار پیکربندی امن امضا');

    const post = fetchMock.mock.calls.find(([url, init]) =>
      String(url) === '/api/vendor/provisioning-requests/' && init?.method === 'POST');
    expect(post).toBeDefined();
    const init = post?.[1] as RequestInit;
    expect(init.headers).toEqual({
      'Content-Type': 'application/json',
      'X-CSRF-TOKEN': 'csrf-provisioning',
    });
    const body = JSON.parse(String(init.body)) as Record<string, unknown>;
    expect(body).toMatchObject({
      requestId: 'request-1',
      customerId: 'customer-1',
      installationId: 'install-1',
      licenseId: 'license-1',
      companyName: 'شرکت حسابداری نمونه',
      companyType: 'independent',
      initialAdminUserName: 'initial-admin',
      initialAdminEmail: 'admin@example.com',
      subsystems: ['finance'],
      fiscalPeriodTitle: 'سال مالی ۱۴۰۵',
      fiscalPeriodStartDate: '2026-03-21',
      fiscalPeriodEndDate: '2027-03-20',
      parentCompanyReference: null,
    });
    expect(body).not.toHaveProperty('password');
    expect(body).not.toHaveProperty('passwordHash');
    expect(screen.getByText(/هنوز بسته‌ای امضا یا به مشتری تحویل نشده/)).toBeInTheDocument();
  });

  it('requires a parent-company reference for a subsidiary and sends it in schema v2 metadata', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') return response({ items: [] });
      if (url === '/api/vendor/provisioning-requests/eligible-parents?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          requestId: 'a0b1c2d3-e4f5-4678-9012-abcdefabcdef',
          companyName: 'شرکت مادر نمونه',
          companyType: 'parent',
          confirmedAtUtc: '2026-10-29T11:00:00Z',
        }] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf-subsidiary' });
      if (url === '/api/vendor/provisioning-requests/' && init?.method === 'POST') {
        return response({ id: 'provision-2', status: 'AwaitingSigner' }, 201);
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('request-subsidiary') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} />);
    await waitFor(() => expect(combobox('نصب مقصد')).toHaveAttribute('data-value', 'install-1'));
    await waitFor(() => expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', 'license-1'));
    await waitFor(() => expect(screen.getByLabelText('مالی')).toBeChecked());
    await chooseOption('نوع شرکت', /^تابعه/);
    expect(combobox('شرکت مادر تأییدشده در همین نصب')).toBeRequired();
    await waitFor(() => expect(combobox('شرکت مادر تأییدشده در همین نصب')).toBeEnabled());
    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت تابعه نمونه' } });
    fireEvent.change(textbox('نام کاربری مدیر اولیه'), { target: { value: 'initial-admin' } });
    fireEvent.change(textbox('ایمیل مدیر اولیه'), { target: { value: 'admin@example.com' } });
    await chooseOption('شرکت مادر تأییدشده در همین نصب', /شرکت مادر نمونه/);
    expect(combobox('شرکت مادر تأییدشده در همین نصب')).toHaveAttribute('data-value', 'a0b1c2d3-e4f5-4678-9012-abcdefabcdef');
    await submitWithReview();

    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/vendor/provisioning-requests/', expect.objectContaining({ method: 'POST' })));
    const post = fetchMock.mock.calls.find(([url, init]) =>
      String(url) === '/api/vendor/provisioning-requests/' && init?.method === 'POST');
    const body = JSON.parse(String((post?.[1] as RequestInit).body)) as Record<string, unknown>;
    expect(body).toMatchObject({
      licenseId: 'license-1',
      subsystems: null,
      companyType: 'subsidiary',
      parentCompanyReference: 'a0b1c2d3-e4f5-4678-9012-abcdefabcdef',
      fiscalPeriodTitle: 'سال مالی ۱۴۰۵',
      fiscalPeriodStartDate: '2026-03-21',
      fiscalPeriodEndDate: '2027-03-20',
    });
  });

  it('requests and approves provisioning as the same authorized operator without a second-user queue step', async () => {
    let approvalRequested = false;
    let approvalDecided = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [{
          id: 'provision-1', requestId: 'request-1', status: approvalDecided ? 'PendingDelivery' : 'AwaitingSigner',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64), rowVersion: 'AQIDBAUGBwg=',
          approvalStatus: approvalDecided ? null : approvalRequested ? 'Pending' : null,
        }] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf-approval' });
      if (url === '/api/vendor/provisioning-requests/provision-1/approval-request' && init?.method === 'POST') {
        approvalRequested = true;
        return response({ id: 'approval-1', status: 'Pending', rowVersion: 'CAcGBQQDAgE=' }, 202);
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        approvalDecided = true;
        return response({ id: 'approval-1', status: 'Approved' });
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} canRequestApproval />);

    fireEvent.click(await screen.findByRole('button', { name: 'تأیید و امضای بسته' }));
    await screen.findByText(/درخواست توسط همین کاربر مجاز تأیید شد/);
    // Wait for the refreshed server list to report PendingDelivery before asserting the action is gone.
    expect(await screen.findByText('آماده تحویل؛ هنوز تأیید مشتری ثبت نشده')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'تأیید و امضای بسته' })).not.toBeInTheDocument();

    const post = fetchMock.mock.calls.find(([url, init]) =>
      String(url) === '/api/vendor/provisioning-requests/provision-1/approval-request' && init?.method === 'POST');
    expect(post).toBeDefined();
    const init = post?.[1] as RequestInit;
    expect(init.headers).toEqual({
      'Content-Type': 'application/json',
      'X-CSRF-TOKEN': 'csrf-approval',
    });
    expect(JSON.parse(String(init.body))).toEqual({ rowVersion: 'AQIDBAUGBwg=' });
    const decision = fetchMock.mock.calls.find(([url, requestInit]) =>
      String(url) === '/api/vendor/approvals/approval-1/decision' && requestInit?.method === 'POST');
    expect(decision).toBeDefined();
    expect(JSON.parse(String((decision?.[1] as RequestInit).body))).toEqual({
      decision: 'Approved', rowVersion: 'CAcGBQQDAgE=',
      comment: 'تأیید درخواست راه‌اندازی توسط همان اپراتور مجاز',
    });
  });

  it('resumes the same pending provisioning approval after an antiforgery outage without creating a duplicate', async () => {
    let antiforgeryAttempts = 0;
    let approvalDecided = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{ licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU', sequence: 7, subsystems: ['finance'] }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [{
          id: 'provision-1', requestId: 'request-1', status: approvalDecided ? 'PendingDelivery' : 'AwaitingSigner',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64), rowVersion: 'AQIDBAUGBwg=',
          approvalStatus: approvalDecided ? null : 'Pending',
          pendingApprovalId: approvalDecided ? null : 'approval-1',
          pendingApprovalRowVersion: approvalDecided ? null : 'CAcGBQQDAgE=',
        }] });
      }
      if (url === '/api/auth/antiforgery') {
        antiforgeryAttempts++;
        return antiforgeryAttempts === 1
          ? response({ error: 'temporarily_unavailable' }, 503)
          : response({ requestToken: 'csrf-approval' });
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        approvalDecided = true;
        return response({ id: 'approval-1', status: 'Approved' });
      }
      if (url === '/api/vendor/provisioning-requests/provision-1/approval-request' && init?.method === 'POST') {
        throw new Error('A pending approval must be resumed, not recreated.');
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} canRequestApproval />);

    const resume = await screen.findByRole('button', { name: 'ادامه تأیید و امضای بسته' });
    fireEvent.click(resume);
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    fireEvent.click(await screen.findByRole('button', { name: 'ادامه تأیید و امضای بسته' }));
    expect(await screen.findByText('آماده تحویل؛ هنوز تأیید مشتری ثبت نشده')).toBeInTheDocument();
    expect(fetchMock.mock.calls.filter(([url, init]) =>
      String(url) === '/api/vendor/provisioning-requests/provision-1/approval-request' && init?.method === 'POST')).toHaveLength(0);
    expect(fetchMock.mock.calls.filter(([url, init]) =>
      String(url) === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST')).toHaveLength(1);
  });

  it('exports only a signed PendingDelivery package through the antiforgery-protected endpoint', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [{
          id: 'provision-1', requestId: 'request-1', status: 'PendingDelivery',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64), rowVersion: 'AQIDBAUGBwg=',
        }] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf-export' });
      if (url === '/api/vendor/provisioning-requests/provision-1/package/export' && init?.method === 'POST') {
        return response({
          formatVersion: 1, keyId: 'vendor-key-v1', algorithm: 'ECDSA-P256-SHA256',
          payloadJson: '{"schemaVersion":1}', signatureBase64: 'c2lnbmF0dXJl',
        });
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });
    const OriginalURL = globalThis.URL;
    class TestURL extends OriginalURL {
      static override createObjectURL = vi.fn((_blob: Blob | MediaSource) => 'blob:provisioning-package');
      static override revokeObjectURL = vi.fn((_url: string) => undefined);
    }
    vi.stubGlobal('URL', TestURL);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);

    fireEvent.click(await screen.findByRole('button', { name: 'دانلود بستهٔ امضاشده' }));
    await screen.findByText(/بستهٔ امضاشده صادر و برای انتقال آفلاین دانلود شد/);

    const post = fetchMock.mock.calls.find(([url, init]) =>
      String(url) === '/api/vendor/provisioning-requests/provision-1/package/export' && init?.method === 'POST');
    expect(post).toBeDefined();
    const init = post?.[1] as RequestInit;
    expect(init.headers).toEqual({
      'Content-Type': 'application/json',
      'X-CSRF-TOKEN': 'csrf-export',
    });
    expect(JSON.parse(String(init.body))).toEqual({});
    expect(TestURL.createObjectURL).toHaveBeenCalledOnce();
    expect(click).toHaveBeenCalledOnce();
  });
  describe('customer acknowledgement file upload', () => {
    const envelope = {
      formatVersion: 1, keyId: 'customer-ack-key-1', algorithm: 'ECDSA-P256-SHA256',
      acknowledgementJson: '{"schemaVersion":1,"result":"Applied"}', signatureBase64: 'c2lnbmF0dXJl',
    };

    function mockLists(uploadResponse?: () => ReturnType<typeof response>, status = 'PendingDelivery') {
      const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
          return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
        }
        if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
          return response({ items: [{
            licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
            sequence: 7, subsystems: ['finance', 'sales'],
          }] });
        }
        if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
          return response({ items: [{
            id: 'provision-1', requestId: 'a0b1c2d3-e4f5-4678-9012-abcdefabcdef', status,
            createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
            payloadSha256: 'a'.repeat(64), rowVersion: 'AQIDBAUGBwg=',
          }] });
        }
        if (url === '/api/vendor/provisioning-requests/a0b1c2d3-e4f5-4678-9012-abcdefabcdef/acknowledgement' && init?.method === 'POST' && uploadResponse) {
          return uploadResponse();
        }
        throw new Error(`Unexpected request: ${url}`);
      });
      vi.stubGlobal('fetch', fetchMock);
      vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });
      return fetchMock;
    }

    const label = 'ثبت فایل پاسخ مشتری برای a0b1c2d3-e4f5-4678-9012-abcdefabcdef';

    it('posts the signed file to the machine route without browser antiforgery and reports success', async () => {
      const fetchMock = mockLists(() => response({ status: 'Confirmed', repeated: false }));
      render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);

      const file = new File([JSON.stringify(envelope)], 'ack.json', { type: 'application/json' });
      fireEvent.change(await screen.findByLabelText(label), { target: { files: [file] } });

      await screen.findByText(/فایل پاسخ مشتری با کلید مورد اعتماد تأیید و ثبت شد/);
      const post = fetchMock.mock.calls.find(([url]) => String(url).endsWith('/acknowledgement'));
      const init = post?.[1] as RequestInit;
      expect(init.headers).toEqual({ 'Content-Type': 'application/json' });
      expect(init.cache).toBe('no-store');
      expect(JSON.parse(String(init.body))).toEqual(envelope);
    });

    it('says an exact retry was already recorded', async () => {
      mockLists(() => response({ status: 'Confirmed', repeated: true }));
      render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);

      fireEvent.change(await screen.findByLabelText(label), {
        target: { files: [new File([JSON.stringify(envelope)], 'ack.json')] },
      });

      await screen.findByText(/این فایل پاسخ قبلاً ثبت شده بود/);
    });

    it('maps a rejected signature, an untrusted key and a conflicting second answer to clear messages', async () => {
      let next: () => ReturnType<typeof response> = () => response({ error: 'provisioning_acknowledgement_signature_invalid' }, 400);
      mockLists(() => next());
      render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);
      const input = await screen.findByLabelText(label);
      const pick = () => fireEvent.change(input, { target: { files: [new File([JSON.stringify(envelope)], 'ack.json')] } });

      pick();
      await screen.findByText(/امضای فایل پاسخ معتبر نیست/);

      next = () => response({}, 401);
      pick();
      await screen.findByText(/در فهرست کلیدهای مورد اعتماد Vendor نیست/);

      next = () => response({ error: 'provisioning_acknowledgement_conflict' }, 409);
      pick();
      await screen.findByText(/پاسخ دیگری قبلاً ثبت شده و قابل جایگزینی نیست/);
    });

    it('rejects a non-JSON file, a wrong structure and an oversized file before any request is sent', async () => {
      const fetchMock = mockLists(() => response({}));
      render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);
      const input = await screen.findByLabelText(label);

      fireEvent.change(input, { target: { files: [new File(['not json'], 'ack.json')] } });
      await screen.findByText('فایل پاسخ مشتری JSON معتبر نیست.');

      fireEvent.change(input, { target: { files: [new File([JSON.stringify({ keyId: 1 })], 'ack.json')] } });
      await screen.findByText('ساختار فایل پاسخ مشتری معتبر نیست.');

      fireEvent.change(input, { target: { files: [new File(['x'.repeat(64 * 1024 + 1)], 'ack.json')] } });
      await screen.findByText('حجم فایل پاسخ مشتری بیش از حد مجاز است.');

      expect(fetchMock.mock.calls.some(([url]) => String(url).endsWith('/acknowledgement'))).toBe(false);
    });

    it('does not offer the upload without the export permission or before the package is delivered', async () => {
      mockLists(undefined, 'AwaitingSigner');
      const { unmount } = render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);
      await screen.findByText('در انتظار پیکربندی امن امضا');
      expect(screen.queryByLabelText(label)).not.toBeInTheDocument();
      unmount();

      mockLists();
      render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
        onCancel={vi.fn()} onSaved={vi.fn()} />);
      await screen.findByText(/آماده تحویل/);
      expect(screen.queryByLabelText(label)).not.toBeInTheDocument();
    });
  });

  it('offers only active installations and selects the first active installation by default', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [
          { id: 'install-disabled', installationCode: 'INSTALL-OFF', name: 'نصب غیرفعال', status: 'Inactive' },
          { id: 'install-active', installationCode: 'INSTALL-ON', name: 'نصب فعال', status: 'Active' },
        ] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-active') {
        return response({ items: [{
          licenseId: 'license-active', licenseNumber: 'LIC-ACTIVE', productCode: 'FARANOU',
          sequence: 2, subsystems: ['finance'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [] });
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    const installationSelect = await screen.findByRole('combobox', { name: 'نصب مقصد' });
    await waitFor(() => expect(installationSelect).toHaveAttribute('data-value', 'install-active'));
    fireEvent.click(installationSelect);
    expect(screen.queryByRole('option', { name: /نصب غیرفعال/ })).not.toBeInTheDocument();
    expect(screen.getByRole('option', { name: /نصب فعال/ })).toBeInTheDocument();
  });

  it('shows the verified customer outcome and acknowledgement time in the request history', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({ items: [{
          licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU',
          sequence: 7, subsystems: ['finance', 'sales'],
        }] });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [{
          id: 'provision-1',
          requestId: 'request-1',
          status: 'Confirmed',
          createdAtUtc: '2026-10-29T10:00:00Z',
          updatedAtUtc: '2026-10-29T11:00:00Z',
          confirmedAtUtc: '2026-10-29T11:00:00Z',
          acknowledgementResult: 'Applied',
          acknowledgedAtUtc: '2026-10-29T11:00:00Z',
          payloadSha256: 'a'.repeat(64),
        }] });
      }
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    await screen.findByText('تأییدشده توسط مصرف‌کننده مشتری');
    expect(screen.getByText('راه‌اندازی توسط مشتری اعمال شد')).toBeInTheDocument();
    const expectedTime = new Intl.DateTimeFormat('fa-IR', {
      dateStyle: 'medium',
      timeStyle: 'short',
    }).format(new Date('2026-10-29T11:00:00Z'));
    expect(screen.getByText(expectedTime)).toBeInTheDocument();
  });

  it('shows company-scoped signed licenses as blocked until trusted CompanyReference mapping exists', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100') {
        return response({ items: [{ id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' }] });
      }
      if (url === '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1') {
        return response({
          items: [],
          blockedItems: [{
            licenseNumber: 'LIC-COMPANY-001',
            productCode: 'FARANOU',
            reason: 'company_reference_mapping_required',
          }],
        });
      }
      if (url === '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10') {
        return response({ items: [] });
      }
      throw new Error('Unexpected request: ' + url);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('unused-request-id') });

    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    await screen.findByText(/نگاشت مورداعتماد CompanyReference به شرکت محلی/);
    expect(screen.getByText('LIC-COMPANY-001')).toBeInTheDocument();
    expect(screen.queryByText('برای این نصب لایسنس امضاشده، فعال و معتبر پیدا نشد.')).not.toBeInTheDocument();
    expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', '');
    // The save button explains instead of silently staying disabled: submitting lists the missing
    // license and sends nothing to the server.
    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    expect(await screen.findByText('پیش از ثبت، این موارد را کامل یا اصلاح کنید')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'لایسنس' })).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/vendor/provisioning-requests/')).toBe(false);
  });


  it('blocks review while a fiscal-period date holds invalid text and works after fixing it', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => response({ items: [] })));
    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه" onCancel={vi.fn()} onSaved={vi.fn()} />);

    const review = screen.getByRole('button', { name: 'بررسی پیش از ثبت' });
    const start = await screen.findByLabelText(/تاریخ شروع دوره مالی/);
    await waitFor(() => expect(review).toBeEnabled());

    fireEvent.change(start, { target: { value: '1405/02/31x' } });
    expect(review).toBeDisabled();
    fireEvent.change(start, { target: { value: '1405/01/01' } });
    expect(review).toBeEnabled();
  });
});

describe('Default company name of the provisioning form', () => {
  const field = () => textbox('نام شرکت حسابداری');
  const form = (customerName: string) =>
    <ProvisioningForm customerId="customer-1" customerName={customerName} onCancel={vi.fn()} onSaved={vi.fn()} />;
  beforeEach(() => vi.stubGlobal('fetch', vi.fn(async () => response({ items: [] }))));

  it('keeps a name that itself contains a dash separator', () => {
    render(form('الف — ب'));
    expect(field()).toHaveValue('الف — ب');
  });

  it('fills the field once the name arrives, unless the user already typed one', () => {
    const view = render(form(''));
    expect(field()).toHaveValue('');
    view.rerender(form('شرکت دیررس'));
    expect(field()).toHaveValue('شرکت دیررس');

    fireEvent.change(field(), { target: { value: 'نام دلخواه' } });
    view.rerender(form('نام دیگر'));
    expect(field()).toHaveValue('نام دلخواه');
  });
});

describe('Signed package download', () => {
  it('does not save an incomplete package as a downloaded file', async () => {
    const createObjectURL = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:x');
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/provisioning-requests?')) {
        return response({ items: [{
          id: 'provision-1', requestId: 'request-1', status: 'PendingDelivery',
          createdAtUtc: '2026-10-28T12:00:00Z', updatedAtUtc: '2026-10-28T12:00:00Z',
          payloadSha256: 'a'.repeat(64), rowVersion: 'AQ==',
        }] });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 't' });
      if (url.endsWith('/package/export')) return response({ formatVersion: 1 });
      return response({ items: [] });
    }));
    render(<ProvisioningForm customerId="customer-1" customerName="مشتری نمونه"
      onCancel={vi.fn()} onSaved={vi.fn()} canExportPackage />);

    fireEvent.click(await screen.findByRole('button', { name: 'دانلود بستهٔ امضاشده' }));
    expect(await screen.findByText(/ناقص یا ناخوانا دریافت شد/)).toBeInTheDocument();
    expect(createObjectURL).not.toHaveBeenCalled();
  });
});
