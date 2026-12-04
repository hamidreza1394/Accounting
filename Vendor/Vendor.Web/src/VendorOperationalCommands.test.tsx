import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { VendorOperationalCommands } from './VendorOperationalCommands';

function jsonResponse(body: unknown, status = 200, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

const sampleSummary = {
  generatedAtUtc: '2026-12-04T10:00:00Z',
  totalCount: 3,
  issuedCount: 1,
  deliveredCount: 1,
  expiredCount: 1,
  supersededCount: 0,
  lockCount: 2,
  unlockCount: 1,
  signerConfigured: true,
  trustedKeyCount: 1,
  readyToIssue: true,
};

const activeCommand = {
  id: '11111111-1111-1111-1111-111111111111',
  commandId: 'aaaa1111-2222-3333-4444-555566667777',
  customerId: 'c1111111-1111-1111-1111-111111111111',
  customerReference: 'CUS-0001',
  customerDisplayName: 'شرکت آلفا',
  installationId: 'i1111111-1111-1111-1111-111111111111',
  installationCode: 'INS-0001',
  installationName: 'نصب مرکزی تهران',
  companyReference: null,
  licenseId: null,
  licenseSequence: null,
  sequence: 1,
  action: 'lock' as const,
  persistedStatus: 'Issued',
  effectiveStatus: 'Issued',
  isExpired: false,
  isSuperseded: false,
  reasonCode: 'non_payment',
  referenceDocument: 'INV-1405-01',
  keyId: 'vendor-opcmd-2026-v1',
  issuedByUserName: 'central_admin',
  issuedAtUtc: '2026-12-04T09:00:00Z',
  expiresAtUtc: '2026-12-05T09:00:00Z',
  lastExportedAtUtc: null,
  exportCount: 0,
  deliveredAtUtc: null,
  supersededAtUtc: null,
  canExport: true,
  canMarkDelivered: true,
  canSupersede: true,
  rowVersion: 'AAAAAAAAAAE=',
};

const expiredCommand = {
  ...activeCommand,
  id: '22222222-2222-2222-2222-222222222222',
  commandId: 'bbbb1111-2222-3333-4444-555566667777',
  sequence: 2,
  action: 'unlock' as const,
  effectiveStatus: 'Expired',
  isExpired: true,
  canExport: false,
  canMarkDelivered: false,
  canSupersede: false,
  reasonCode: 'payment_settled',
  referenceDocument: 'RCPT-1405-02',
};

const activeDetail = {
  ...activeCommand,
  customerLegalName: 'شرکت تجاری آلفا سهامی خاص',
  reasonNote: 'بدهی معوق بیش از ۶۰ روز',
  payloadSha256: 'a'.repeat(64),
  algorithm: 'ECDSA-P256-SHA256',
  issuedByUserId: 'u1111111-1111-1111-1111-111111111111',
  supersededByCommandId: null,
  history: [
    {
      id: 'h1',
      eventType: 'Issued',
      fromStatus: null,
      toStatus: 'Issued',
      actorUserId: 'u1111111-1111-1111-1111-111111111111',
      actorUserName: 'central_admin',
      note: 'بدهی معوق بیش از ۶۰ روز',
      correlationId: 'corr-1',
      occurredAtUtc: '2026-12-04T09:00:00Z',
    },
  ],
};

afterEach(() => {
  vi.restoreAllMocks();
});

describe('VendorOperationalCommands (Phase 1)', () => {
  it('blocks access cleanly when vendor.operational-commands.read is missing', () => {
    render(<VendorOperationalCommands permissions={[]} />);
    expect(screen.getByText('دسترسی مجاز نیست')).toBeInTheDocument();
  });

  it('loads summary KPIs, applies search/status/action filters, and shows detail history & expiry warnings', async () => {
    const user = userEvent.setup();
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/api/vendor/operational-commands/summary')) {
        return jsonResponse({ ...sampleSummary, readyToIssue: false, signerConfigured: false });
      }
      if (url.includes(`/api/vendor/operational-commands/${expiredCommand.id}`)) {
        return jsonResponse({
          ...expiredCommand,
          customerLegalName: 'شرکت تجاری آلفا',
          reasonNote: null,
          payloadSha256: 'b'.repeat(64),
          algorithm: 'ECDSA-P256-SHA256',
          issuedByUserId: 'u1',
          supersededByCommandId: null,
          history: activeDetail.history,
        });
      }
      if (url.includes('/api/vendor/operational-commands?')) {
        return jsonResponse({
          items: [activeCommand, expiredCommand],
          page: 1,
          pageSize: 25,
          totalCount: 2,
          totalPages: 1,
          hasPreviousPage: false,
          hasNextPage: false,
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorOperationalCommands permissions={['vendor.operational-commands.read']} />);

    // Honest fail-closed signer warning appears when summary.readyToIssue is false.
    expect(
      await screen.findByText('امضای فرمان‌های عملیاتی در حالت Fail-Closed غیرفعال است'),
    ).toBeInTheDocument();

    // Both commands appear; expired command's download button is disabled.
    expect(screen.getByText('INV-1405-01')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'دانلود فایل فرمان 1' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'دانلود فایل فرمان 2' })).toBeDisabled();

    // Issue CTA is hidden when operator only has read permission.
    expect(screen.queryByRole('button', { name: /صدور فرمان جدید/ })).not.toBeInTheDocument();

    // Filter by action=lock and search
    await user.selectOptions(screen.getByLabelText('نوع فرمان'), 'lock');
    await user.type(screen.getByLabelText('جستجو'), 'CUS-0001');
    await user.click(screen.getByRole('button', { name: /اعمال جستجو/ }));

    await waitFor(() => {
      const listCalls = fetchMock.mock.calls
        .map(call => String(call[0]))
        .filter(url => url.includes('/api/vendor/operational-commands?'));
      expect(listCalls.some(url => url.includes('action=lock') && url.includes('search=CUS-0001'))).toBe(true);
    });

    // Open expired command detail modal -> shows expiry warning and history.
    await user.click(screen.getByRole('button', { name: 'جزئیات فرمان 2' }));
    expect(await screen.findByText('هشدار انقضای فرمان')).toBeInTheDocument();
    expect(screen.getByText('تاریخچه تغییر وضعیت')).toBeInTheDocument();
    expect(screen.getByText('صدور و امضای فرمان')).toBeInTheDocument();
  });

  it('runs the multi-step issuance wizard with confirmation, duplicate-submit guard, and offline export', async () => {
    const user = userEvent.setup();
    let issuePostCount = 0;
    let exportPostCount = 0;

    const createObjectUrlSpy = vi.fn(() => 'blob:test-command');
    const revokeObjectUrlSpy = vi.fn();
    Object.defineProperty(URL, 'createObjectURL', { value: createObjectUrlSpy, configurable: true });
    Object.defineProperty(URL, 'revokeObjectURL', { value: revokeObjectUrlSpy, configurable: true });

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';

      if (url === '/api/auth/antiforgery') {
        return jsonResponse({ requestToken: 'csrf-token-123' });
      }
      if (url.includes('/api/vendor/operational-commands/summary')) {
        return jsonResponse(sampleSummary);
      }
      if (url.includes('/api/vendor/operational-commands/targets')) {
        const hasCustomer = url.includes('customerId=');
        const hasInstall = url.includes('installationId=');
        return jsonResponse({
          customers: [
            {
              id: activeCommand.customerId,
              customerNumber: 'CUS-0001',
              displayName: 'شرکت آلفا',
              legalName: 'شرکت تجاری آلفا',
              status: 'Active',
            },
          ],
          installations: hasCustomer
            ? [
                {
                  id: activeCommand.installationId,
                  customerId: activeCommand.customerId,
                  installationCode: 'INS-0001',
                  name: 'نصب مرکزی تهران',
                  environment: 'Production',
                  status: 'Active',
                },
              ]
            : [],
          licenses: hasInstall
            ? [
                {
                  id: 'lic-1',
                  licenseNumber: 'LIC-0001',
                  productCode: 'farano-accounting',
                  lastIssuedSequence: 1,
                  status: 'Issued',
                },
              ]
            : [],
          companies: [],
          openCommands: hasInstall
            ? [
                {
                  id: activeCommand.id,
                  commandId: activeCommand.commandId,
                  sequence: 1,
                  action: 'lock',
                  status: 'Issued',
                  companyReference: null,
                  expiresAtUtc: activeCommand.expiresAtUtc,
                },
              ]
            : [],
          standardReasonCodes: ['non_payment', 'payment_settled'],
          defaultLifetimeHours: 24,
          maxLifetimeHours: 72,
          signerConfigured: true,
          trustedKeyCount: 1,
          readyToIssue: true,
        });
      }
      if (url === '/api/vendor/operational-commands' && method === 'POST') {
        issuePostCount += 1;
        // Slight delay to verify duplicate-submit guard
        await new Promise(resolve => setTimeout(resolve, 40));
        return jsonResponse({ ...activeDetail, sequence: 2 }, 201);
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}/export`) && method === 'POST') {
        exportPostCount += 1;
        return new Response('{"formatVersion":1}', {
          status: 200,
          headers: {
            'Content-Type': 'application/json; charset=utf-8',
            'Content-Disposition': 'attachment; filename="faranou-command-INS-0001-seq2.json"',
          },
        });
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}`) && method === 'GET') {
        return jsonResponse({ ...activeDetail, sequence: 2, exportCount: exportPostCount });
      }
      if (url.includes('/api/vendor/operational-commands?')) {
        return jsonResponse({
          items: [activeCommand],
          page: 1,
          pageSize: 25,
          totalCount: 1,
          totalPages: 1,
          hasPreviousPage: false,
          hasNextPage: false,
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorOperationalCommands
        permissions={['vendor.operational-commands.read', 'vendor.operational-commands.issue']}
      />,
    );

    const openBtn = await screen.findByRole('button', { name: /صدور فرمان جدید/ });
    await user.click(openBtn);

    const dialog = await screen.findByRole('dialog');
    // Step 1 validation fails if customer is not chosen
    await user.click(within(dialog).getByRole('button', { name: 'مرحله بعد' }));
    expect(within(dialog).getByText('انتخاب مشتری الزامی است.')).toBeInTheDocument();

    // Select customer and installation
    await user.selectOptions(within(dialog).getByLabelText(/مشتری تجاری/), activeCommand.customerId);
    await waitFor(() =>
      expect(within(dialog).getByLabelText(/نصب هدف/)).not.toBeDisabled(),
    );
    await user.selectOptions(within(dialog).getByLabelText(/نصب هدف/), activeCommand.installationId);

    // Open-command warning appears and allows explicit supersede opt-in
    expect(await within(dialog).findByText('فرمان باز فعال در این محدوده وجود دارد')).toBeInTheDocument();
    await user.click(
      within(dialog).getByLabelText(/فرمان‌های باز قبلی این محدوده به‌صورت هم‌زمان جایگزین/),
    );

    // Advance to Step 2
    await user.click(within(dialog).getByRole('button', { name: 'مرحله بعد' }));
    expect(within(dialog).getByText('نوع فرمان عملیاتی')).toBeInTheDocument();

    // Advance to Step 3 (Preview & Sensitive Confirmation)
    await user.click(within(dialog).getByRole('button', { name: 'مرحله بعد' }));
    const submitBtn = within(dialog).getByRole('button', { name: /امضا و صدور نهایی فرمان/ });
    expect(submitBtn).toBeDisabled();

    // Confirm sensitive checkbox
    await user.click(
      within(dialog).getByLabelText(/صحت هدف، نوع فرمان و دلیل را بررسی کرده‌ام/),
    );
    expect(submitBtn).toBeEnabled();

    // Rapid double click triggers ONLY one POST
    await Promise.all([user.click(submitBtn), user.click(submitBtn)]);

    await waitFor(() => expect(issuePostCount).toBe(1));

    // After issuance, detail modal opens and allows downloading the signed offline file
    const downloadBtn = await screen.findByRole('button', { name: /دانلود فایل فرمان امضاشده/ });
    await user.click(downloadBtn);

    await waitFor(() => expect(exportPostCount).toBe(1));
    expect(createObjectUrlSpy).toHaveBeenCalledTimes(1);
    expect(
      await screen.findByText(/توجه: دانلود فایل به‌معنای اعمال سمت مشتری نیست/),
    ).toBeInTheDocument();
  });

  it('supports truthful mark-delivered and supersede transitions with CSRF and rowVersion', async () => {
    const user = userEvent.setup();
    let deliveredBody: Record<string, unknown> | null = null;
    let supersededBody: Record<string, unknown> | null = null;
    let currentStatus = 'Issued';

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';

      if (url === '/api/auth/antiforgery') {
        return jsonResponse({ requestToken: 'csrf-transition' });
      }
      if (url.includes('/api/vendor/operational-commands/summary')) {
        return jsonResponse(sampleSummary);
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}/deliver`) && method === 'POST') {
        deliveredBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        currentStatus = 'Delivered';
        return jsonResponse({
          id: activeCommand.id,
          commandId: activeCommand.commandId,
          persistedStatus: 'Delivered',
          effectiveStatus: 'Delivered',
          canExport: true,
          canMarkDelivered: false,
          canSupersede: true,
          rowVersion: 'AAAAAAAAAAI=',
        });
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}/supersede`) && method === 'POST') {
        supersededBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        currentStatus = 'Superseded';
        return jsonResponse({
          id: activeCommand.id,
          commandId: activeCommand.commandId,
          persistedStatus: 'Superseded',
          effectiveStatus: 'Superseded',
          canExport: false,
          canMarkDelivered: false,
          canSupersede: false,
          rowVersion: 'AAAAAAAAAAM=',
        });
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}`) && method === 'GET') {
        return jsonResponse({
          ...activeDetail,
          persistedStatus: currentStatus,
          effectiveStatus: currentStatus,
          isSuperseded: currentStatus === 'Superseded',
          canExport: currentStatus !== 'Superseded',
          canMarkDelivered: currentStatus === 'Issued',
          canSupersede: currentStatus !== 'Superseded',
          rowVersion: currentStatus === 'Delivered' ? 'AAAAAAAAAAI=' : activeDetail.rowVersion,
        });
      }
      if (url.includes('/api/vendor/operational-commands?')) {
        return jsonResponse({
          items: [activeCommand],
          page: 1,
          pageSize: 25,
          totalCount: 1,
          totalPages: 1,
          hasPreviousPage: false,
          hasNextPage: false,
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorOperationalCommands
        permissions={['vendor.operational-commands.read', 'vendor.operational-commands.issue']}
      />,
    );

    await user.click(await screen.findByRole('button', { name: 'جزئیات فرمان 1' }));
    const dialog = await screen.findByRole('dialog');

    await user.type(within(dialog).getByLabelText(/یادداشت عملیات تحویل یا ابطال/), 'تحویل در تیکت ۴۵');
    await user.click(within(dialog).getByRole('button', { name: /ثبت تحویل به مشتری/ }));

    await waitFor(() => expect(deliveredBody).toEqual({
      rowVersion: 'AAAAAAAAAAE=',
      note: 'تحویل در تیکت ۴۵',
    }));

    // Now supersede with explicit confirmation
    await user.click(within(dialog).getByRole('button', { name: /جایگزینی \/ ابطال در پنل/ }));
    await user.click(within(dialog).getByRole('button', { name: 'تأیید ابطال/جایگزینی' }));

    await waitFor(() => expect(supersededBody).toEqual({
      rowVersion: 'AAAAAAAAAAI=',
      note: null,
    }));
  });

  it('displays installation/company/failure reports, ACK execution details, audit chain, and offline ACK import', async () => {
    const user = userEvent.setup();
    let importedAckPayload: Record<string, unknown> | null = null;

    const richSummary = {
      ...sampleSummary,
      appliedCount: 2,
      failedCount: 1,
      rejectedCount: 0,
      averageExecutionMilliseconds: 37,
      averageDeliveryLatencySeconds: 12,
      averageAckLatencySeconds: 25,
      installationStatuses: [
        {
          installationId: activeCommand.installationId,
          installationCode: activeCommand.installationCode,
          installationName: activeCommand.installationName,
          customerDisplayName: activeCommand.customerDisplayName,
          effectiveControlState: 'Locked',
          totalCommands: 3,
          appliedCommands: 2,
          pendingCommands: 1,
          failedCommands: 0,
          lastCommandAtUtc: activeCommand.issuedAtUtc,
        },
      ],
      companyStatuses: [
        {
          installationId: activeCommand.installationId,
          installationCode: activeCommand.installationCode,
          customerDisplayName: activeCommand.customerDisplayName,
          companyReference: 'company-alpha-001',
          effectiveControlState: 'Locked',
          totalCommands: 1,
          appliedCommands: 1,
          lastCommandAtUtc: activeCommand.issuedAtUtc,
        },
      ],
      failureReasons: [
        { errorCode: 'vendor_command_apply_failed', count: 1 },
      ],
    };

    const detailWithAck = {
      ...activeDetail,
      canImportAcknowledgement: true,
      hasSignedAcknowledgement: true,
      acknowledgementId: '99999999-9999-4999-8999-999999999999',
      acknowledgementTenantId: '88888888-8888-4888-8888-888888888888',
      acknowledgementKeyId: 'customer-ack-key-1',
      acknowledgementResult: 'Applied',
      processingMilliseconds: 37,
      acknowledgedAtUtc: '2026-12-04T11:05:00Z',
    };

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/auth/antiforgery') return jsonResponse({ requestToken: 'csrf-ack' });
      if (url.includes('/api/vendor/operational-commands/summary')) return jsonResponse(richSummary);
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}/audit`)) {
        return jsonResponse({
          items: [
            {
              id: 'audit-1',
              actionCode: 'vendor.operational-command.acknowledged',
              actorUserId: null,
              correlationId: 'corr-1',
              eventHash: 'abcdef0123456789abcdef0123456789',
              previousHash: '00000000000000000000000000000000',
              occurredAtUtc: '2026-12-04T11:05:00Z',
            },
          ],
        });
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}/acknowledgement/import`) && method === 'POST') {
        importedAckPayload = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        return jsonResponse({ persistedStatus: 'Applied', replayed: false });
      }
      if (url.includes(`/api/vendor/operational-commands/${activeCommand.id}`) && method === 'GET') {
        return jsonResponse(detailWithAck);
      }
      if (url.includes('/api/vendor/operational-commands?')) {
        return jsonResponse({
          items: [activeCommand],
          page: 1,
          pageSize: 25,
          totalCount: 1,
          totalPages: 1,
          hasPreviousPage: false,
          hasNextPage: false,
        });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorOperationalCommands
        permissions={['vendor.operational-commands.read', 'vendor.operational-commands.issue']}
      />,
    );

    expect(await screen.findByText(/گزارش‌های وضعیت، زمان‌بندی اجرا و دلایل خطا/)).toBeInTheDocument();
    expect(await screen.findByText('قفل‌شده')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'وضعیت به تفکیک شرکت' }));
    expect(await screen.findByText('company-alpha-001')).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'دلایل خطا و ردشدن' }));
    expect(await screen.findByText(/خطای داخلی هنگام اجرای فرمان سمت مشتری/)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'جزئیات فرمان 1' }));
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('customer-ack-key-1')).toBeInTheDocument();
    expect(await within(dialog).findByText('vendor.operational-command.acknowledged')).toBeInTheDocument();

    const ackInput = within(dialog).getByLabelText('متن JSON رسید امضاشده مشتری');
    await user.click(ackInput);
    await user.paste('{"formatVersion":2,"keyId":"customer-ack-key-1","algorithm":"ECDSA-P256-SHA256","acknowledgementJson":"{}","signatureBase64":"AAAA"}');
    await user.click(within(dialog).getByRole('button', { name: /راستی‌آزمایی و ثبت رسید امضاشده/ }));

    await waitFor(() => expect(importedAckPayload).toEqual({
      formatVersion: 2,
      keyId: 'customer-ack-key-1',
      algorithm: 'ECDSA-P256-SHA256',
      acknowledgementJson: '{}',
      signatureBase64: 'AAAA',
    }));
  });
});
