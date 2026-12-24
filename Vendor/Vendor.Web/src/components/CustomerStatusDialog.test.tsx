import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { CustomerStatusDialog, type CustomerStatusDialogProps } from './CustomerStatusDialog';

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

const customer = {
  id: 'customer-1',
  displayName: 'شرکت نمونه',
  customerNumber: 'CUS-0001',
  status: 'Active',
  rowVersion: 'AQIDBAUG',
};

/** Contract URL of the pending-approval recovery the dialog relies on (customer resources). */
const PENDING_URL = '/api/vendor/approvals/pending/customer/customer-1';

type RenderOptions = Partial<CustomerStatusDialogProps>;

/**
 * Renders the real dialog with every host callback the page provides. The host owns the accepted
 * approval of a customer, so the dialog reports it through `onApprovalRetained` and asks for a list
 * refresh through `onCustomerChanged`.
 */
/**
 * The dialog checks the server for a Pending approval of the customer before anything can be
 * created, so its primary action starts disabled. This clicks it once that check has settled.
 */
async function clickPrimary(name: string) {
  const button = await screen.findByRole('button', { name });
  await vi.waitFor(() => expect(button).toBeEnabled());
  fireEvent.click(button);
}

function renderDialog(options: RenderOptions = {}) {
  const props: CustomerStatusDialogProps = {
    customer,
    generation: 1,
    retainedApproval: null,
    onClose: vi.fn(),
    onCompleted: vi.fn(),
    onApprovalRetained: vi.fn(),
    onCustomerChanged: vi.fn(),
    ...options,
  };
  const view = render(<CustomerStatusDialog {...props} />);
  return { ...view, props };
}

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

/**
 * D-109: one authorized Vendor operator requests and decides the status change. The dialog must
 * show the real outcome of both calls and never simulate a status it did not receive.
 */
describe('customer status dialog', () => {
  it('requests and decides the change with the same operator, then reports the server result', async () => {
    const onCompleted = vi.fn();
    const onApprovalRetained = vi.fn();
    const onCustomerChanged = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      }
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({ onCompleted, onApprovalRetained, onCustomerChanged });

    fireEvent.change(screen.getByLabelText(/دلیل/), { target: { value: 'عدم تسویه' } });
    await clickPrimary('غیرفعال‌کردن مشتری');

    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(onCompleted.mock.calls[0]![0]).toContain('تغییر کرد');
    expect(onCompleted.mock.calls[0]![1]).toBe('customer-1');
    expect(onCompleted.mock.calls[0]![2]).toBe(1);
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/status-change', expect.objectContaining({
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-1' },
      body: JSON.stringify({
        resourceType: 'customer',
        resourceId: 'customer-1',
        targetStatus: 'Suspended',
        rowVersion: 'AQIDBAUG',
      }),
    }));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-1/decision', expect.objectContaining({
      method: 'POST',
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'AQIDBAUG', comment: 'عدم تسویه' }),
    }));
    // The accepted approval is reported to the host first, then dropped once the server decided it,
    // and the committed change invalidates the list.
    expect(onApprovalRetained.mock.calls[0]).toEqual(['customer-1', { id: 'approval-1', rowVersion: 'AQIDBAUG' }]);
    expect(onApprovalRetained.mock.calls.at(-1)).toEqual(['customer-1', null]);
    expect(onCustomerChanged).toHaveBeenCalledWith('customer-1');
  });

  it('keeps the accepted approval and retries the same decision instead of requesting again', async () => {
    const onCompleted = vi.fn();
    let decisionCalls = 0;
    let statusChangeCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        statusChangeCalls += 1;
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) {
        decisionCalls += 1;
        return decisionCalls === 1
          ? Promise.resolve(response({ error: 'forbidden' }, 403))
          : Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      }
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({ onCompleted });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByRole('button', { name: 'تصمیم دوباره همین درخواست' })).toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();

    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(onCompleted.mock.calls[0]![0]).toContain('تغییر کرد');
    // One request, two decisions: the recovery reuses the accepted approval.
    expect(statusChangeCalls).toBe(1);
    expect(decisionCalls).toBe(2);
  });

  it('closes the request and asks for a refresh when the resource changed meanwhile', async () => {
    const onCompleted = vi.fn();
    const onApprovalRetained = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) {
        return Promise.resolve(response({ error: 'approval_resource_stale' }, 409));
      }
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    }));

    renderDialog({ onCompleted, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/درخواست قبلی بسته شد/)).toBeInTheDocument();
    // The approval cannot be decided any more, so no retry of the stale id is offered.
    expect(screen.queryByRole('button', { name: 'تصمیم دوباره همین درخواست' })).not.toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();
    expect(onApprovalRetained.mock.calls.at(-1)).toEqual(['customer-1', null]);
  });

  it('reconciles a concurrency conflict instead of claiming the request is closed', async () => {
    // VendorApprovalEndpoints answers `stale_approval_version` /
    // `stale_approval_or_resource_version` from the DbUpdateConcurrencyException catch blocks, i.e.
    // BEFORE `tx.CommitAsync`: the transaction rolls back and the approval stays Pending. Treating
    // those codes as terminal would report a closed request that still needs a decision. The lookup
    // returns the current RowVersion, so the retry is actually decidable.
    const onApprovalRetained = vi.fn();
    const onCompleted = vi.fn();
    const decisionBodies: { rowVersion?: string }[] = [];
    let requested = false;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        requested = true;
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) {
        decisionBodies.push(JSON.parse(String(init?.body)) as { rowVersion?: string });
        return decisionBodies.length === 1
          ? Promise.resolve(response({ error: 'stale_approval_or_resource_version' }, 409))
          : Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      }
      if (url === PENDING_URL) {
        // Before the request nothing is pending; after the rolled-back decision the approval
        // survived with a new RowVersion, so only the fresh one is decidable.
        return Promise.resolve(requested
          ? response({ id: 'approval-1', status: 'Pending', rowVersion: 'AQIDBAUL' })
          : response({ status: 'None' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({ onCompleted, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/درخواست هنوز در انتظار تصمیم است/)).toBeInTheDocument();
    expect(screen.queryByText(/درخواست قبلی بسته شد/)).not.toBeInTheDocument();
    expect(onApprovalRetained).toHaveBeenLastCalledWith('customer-1', { id: 'approval-1', rowVersion: 'AQIDBAUL' });

    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(decisionBodies.map(body => body.rowVersion)).toEqual(['AQIDBAUG', 'AQIDBAUL']);
  });

  it('explains reactivation for a suspended customer with its own wording', () => {
    renderDialog({ customer: { ...customer, status: 'Suspended' } });

    expect(screen.getByRole('button', { name: 'فعال‌کردن مجدد' })).toBeInTheDocument();
    const dialog = screen.getByRole('dialog', { name: 'فعال‌کردن مجدد مشتری' });
    expect(dialog.textContent).toContain('«غیرفعال»');
    expect(dialog.textContent).toContain('«فعال»');
  });
});

/**
 * The server commits an approval before it answers, and the answer may be lost. Recovery therefore
 * goes through the pending-approval contract of the resource, never through a second request: the
 * unique pending index of `VendorApprovalRequests` rejects one anyway.
 */
describe('customer status approval recovery', () => {
  it('continues the approval the host retained for this customer, without a second request', async () => {
    let statusChangeCalls = 0;
    const decisions: string[] = [];
    const onCompleted = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        statusChangeCalls += 1;
        return Promise.resolve(response({}, 500));
      }
      if (url.endsWith('/decision')) {
        decisions.push(url);
        return Promise.resolve(response({ id: 'approval-7', status: 'Approved' }));
      }
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({
      onCompleted,
      retainedApproval: { id: 'approval-7', rowVersion: 'AQIDBAUH' },
    });

    expect(await screen.findByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    await clickPrimary('تصمیم دوباره همین درخواست');

    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(decisions).toEqual(['/api/vendor/approvals/approval-7/decision']);
    expect(statusChangeCalls).toBe(0);
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-7/decision', expect.objectContaining({
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'AQIDBAUH' }),
    }));
  });

  it('recovers the approval the server committed when the creation answer is lost', async () => {
    const onApprovalRetained = vi.fn();
    const onCompleted = vi.fn();
    let statusChangeCalls = 0;
    const decisions: string[] = [];
    let requested = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        // The server commits the Pending approval, then the answer is lost.
        statusChangeCalls += 1;
        requested = true;
        return Promise.reject(new TypeError('connection reset'));
      }
      if (url === PENDING_URL) {
        return Promise.resolve(requested
          ? response({ id: 'approval-9', status: 'Pending', rowVersion: 'AQIDBAUJ' })
          : response({ status: 'None' }));
      }
      if (url.endsWith('/decision')) {
        decisions.push(url);
        return Promise.resolve(response({ id: 'approval-9', status: 'Approved' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({ onCompleted, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(PENDING_URL, expect.objectContaining({ credentials: 'same-origin' }));
    expect(onApprovalRetained).toHaveBeenCalledWith('customer-1', { id: 'approval-9', rowVersion: 'AQIDBAUJ' });

    // The operator continues the recovered approval; no second request is created.
    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(decisions).toEqual(['/api/vendor/approvals/approval-9/decision']);
    expect(statusChangeCalls).toBe(1);
  });

  it('never infers "nothing was created" from an empty pending lookup', async () => {
    // The POST may have committed and then been decided by another reviewer before the lookup runs.
    // An empty lookup therefore only means "nothing to recover here": the outcome stays uncertain and
    // the row is refreshed instead of telling the operator that no change happened.
    const onCustomerChanged = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') return Promise.reject(new TypeError('connection reset'));
      return Promise.resolve(response({ status: 'None' }));
    }));

    renderDialog({ onCustomerChanged });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/درخواست در انتظار تصمیمی وجود ندارد/)).toBeInTheDocument();
    expect(screen.queryByText(/درخواستی در سرور ثبت نشده است/)).not.toBeInTheDocument();
    // The lost request may have committed: the report must not sit under "the change did not happen".
    expect(screen.getByRole('alert')).toHaveTextContent('نتیجه قطعی نیست');
    expect(screen.queryByText('تغییر وضعیت انجام نشد')).not.toBeInTheDocument();
    expect(onCustomerChanged).toHaveBeenCalledWith('customer-1');
    // An explicit `None` allows a new attempt (the unique pending index protects against a duplicate),
    // but the dialog still never claims that the lost request did nothing.
    expect(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled();
  });

  it('turns approval_already_pending into the existing approval instead of a dead end', async () => {
    const onCompleted = vi.fn();
    let requested = false;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        // Another request of the same resource committed first: the unique pending index rejects this
        // one, and the lookup finds the approval that already exists.
        requested = true;
        return Promise.resolve(response({ error: 'approval_already_pending' }, 409));
      }
      if (url === PENDING_URL) {
        return Promise.resolve(requested
          ? response({ id: 'approval-3', status: 'Pending', rowVersion: 'AQIDBAUK' })
          : response({ status: 'None' }));
      }
      if (url.endsWith('/decision')) return Promise.resolve(response({ id: 'approval-3', status: 'Approved' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderDialog({ onCompleted });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    expect(screen.queryByText(/قابل بازیابی نیست/)).not.toBeInTheDocument();

    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/approval-3/decision', expect.objectContaining({
      method: 'POST',
    }));
  });

  it('continues the approval the server still holds when the dialog opens (reload or remount)', async () => {
    // The page keeps accepted approvals only in memory, and leaving the business sections unmounts it.
    // After a reload or a remount the opening lookup is the only way to find the Pending approval, and
    // it also delivers the RowVersion that makes the decision decidable.
    const onApprovalRetained = vi.fn();
    const onCompleted = vi.fn();
    const decisionBodies: { rowVersion?: string }[] = [];
    let statusChangeCalls = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        statusChangeCalls += 1;
        return Promise.resolve(response({ id: 'approval-new', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url === PENDING_URL) {
        return Promise.resolve(response({ id: 'approval-5', status: 'Pending', rowVersion: 'AQIDBAUM' }));
      }
      if (url.endsWith('/decision')) {
        decisionBodies.push(JSON.parse(String(init?.body)) as { rowVersion?: string });
        return Promise.resolve(response({ id: 'approval-5', status: 'Approved' }));
      }
      return Promise.resolve(response({}, 404));
    }));

    renderDialog({ onApprovalRetained, onCompleted });

    // Found before anything is attempted: the operator is told the request is continued, not repeated.
    expect(await screen.findByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    expect(onApprovalRetained).toHaveBeenCalledWith('customer-1', { id: 'approval-5', rowVersion: 'AQIDBAUM' });

    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(decisionBodies).toEqual([{ decision: 'Approved', rowVersion: 'AQIDBAUM' }]);
    expect(statusChangeCalls).toBe(0);
  });

  it('treats a lookup that proves nothing as unknown and never creates a request on it', async () => {
    // 404 means "resource absent or not addressable", not "no pending approval": the server may still
    // hold a request this account cannot see. Only an explicit `200 status: None` may allow creation.
    for (const answer of [() => response({}, 404), () => response({ error: 'forbidden' }, 403)]) {
      let statusChangeCalls = 0;
      vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
        if (url === '/api/vendor/approvals/status-change') {
          statusChangeCalls += 1;
          return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
        }
        if (url === PENDING_URL) return Promise.resolve(answer());
        return Promise.resolve(response({}, 404));
      }));

      const { unmount } = renderDialog();

      expect(await screen.findByText(/وضعیت درخواست نامشخص است/)).toBeInTheDocument();
      const recheck = screen.getByRole('button', { name: 'بررسی وضعیت درخواست' });
      await vi.waitFor(() => expect(recheck).toBeEnabled());
      fireEvent.click(recheck);
      await new Promise(resolve => setTimeout(resolve, 20));

      expect(statusChangeCalls).toBe(0);
      expect(screen.queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
      unmount();
    }
  });

  it('says that a foreign pending approval blocks this account instead of pretending nothing exists', async () => {
    // The lookup answers `PendingElsewhere` when another operator holds the pending approval of this
    // customer. A new request would only be rejected by the unique pending index, and the approval is
    // not ours to decide — so the dialog stops both and says why.
    let statusChangeCalls = 0;
    let requested = false;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        // Nothing was pending when the dialog opened; another operator's request committed first.
        statusChangeCalls += 1;
        requested = true;
        return Promise.resolve(response({ error: 'approval_already_pending' }, 409));
      }
      if (url === PENDING_URL) {
        return Promise.resolve(response({ status: requested ? 'PendingElsewhere' : 'None' }));
      }
      return Promise.resolve(response({}, 404));
    }));

    renderDialog();
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(
      'برای این مشتری درخواست تغییر وضعیت دیگری در انتظار تعیین تکلیف است و با حساب فعلی قابل بازیابی نیست. درخواست جدیدی ثبت نکنید.',
    )).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'تصمیم دوباره همین درخواست' })).not.toBeInTheDocument();
    // No create, no decision: the pending request of the other operator owns this customer.
    expect(statusChangeCalls).toBe(1);
    expect(screen.queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
  });

  it('offers the approvals page for a foreign pending approval only when it may be opened', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'PendingElsewhere' }));
      return Promise.resolve(response({}, 404));
    }));

    // Without the destination permission the handler is not provided: no dead link is rendered.
    const bare = renderDialog();
    expect(await screen.findByText(/درخواست جدیدی ثبت نکنید/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'درخواست‌های تأیید' })).not.toBeInTheDocument();
    bare.unmount();

    const onOpenApprovals = vi.fn();
    renderDialog({ onOpenApprovals });
    fireEvent.click(await screen.findByRole('button', { name: 'درخواست‌های تأیید' }));
    expect(onOpenApprovals).toHaveBeenCalledTimes(1);
  });

  it('never creates a request when the opening lookup reports another operator\'s request', async () => {
    let statusChangeCalls = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        statusChangeCalls += 1;
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'PendingElsewhere' }));
      return Promise.resolve(response({}, 404));
    }));

    renderDialog();
    expect(await screen.findByText(/درخواست جدیدی ثبت نکنید/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
    expect(statusChangeCalls).toBe(0);
  });

  it('treats decision inputs on a non-Pending answer as a broken contract', async () => {
    // `None`/`PendingElsewhere` must not carry `id`/`rowVersion`. If a server ever leaks them, the client
    // cannot tell which approval the id belongs to, so it falls back to "unknown" and creates nothing.
    for (const leaked of [
      { status: 'None', id: 'approval-9', rowVersion: 'AQIDBAUJ' },
      { status: 'PendingElsewhere', id: 'approval-9' },
      { status: 'PendingElsewhere', rowVersion: 'AQIDBAUJ' },
    ]) {
      let statusChangeCalls = 0;
      vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
        if (url === '/api/vendor/approvals/status-change') {
          statusChangeCalls += 1;
          return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
        }
        if (url === PENDING_URL) return Promise.resolve(response(leaked));
        return Promise.resolve(response({}, 404));
      }));

      const { unmount } = renderDialog();
      expect(await screen.findByText(/وضعیت درخواست نامشخص است/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
      expect(statusChangeCalls).toBe(0);
      unmount();
    }
  });

  it('treats a 404 of the decision as an unknown outcome instead of a closed request', async () => {
    // The decision endpoint answers 404 BEFORE it mutates anything (the operator may no longer address
    // the resource). The approval can still be Pending, so the client may not report it as closed; only
    // a lookup can tell, and here it finds the approval still waiting for a decision.
    const onApprovalRetained = vi.fn();
    const onCustomerChanged = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.resolve(response({}, 404));
      if (url === PENDING_URL) {
        return Promise.resolve(response({ id: 'approval-1', status: 'Pending', rowVersion: 'AQIDBAUG' }));
      }
      return Promise.resolve(response({}, 404));
    }));

    renderDialog({ onApprovalRetained, onCustomerChanged });

    // The opening lookup recovers the Pending approval; its decision answers 404.
    await clickPrimary('تصمیم دوباره همین درخواست');

    expect(await screen.findByText(/درخواست هنوز در انتظار تصمیم است/)).toBeInTheDocument();
    expect(screen.queryByText(/درخواست قبلی بسته شد/)).not.toBeInTheDocument();
    expect(screen.queryByText('تغییر وضعیت انجام نشد')).not.toBeInTheDocument();
    // The row is refreshed because the resource may have changed, but the approval is not dropped.
    expect(onCustomerChanged).toHaveBeenCalledWith('customer-1');
    expect(onApprovalRetained.mock.calls.at(-1)).toEqual(['customer-1', { id: 'approval-1', rowVersion: 'AQIDBAUG' }]);
  });

  it('keeps the approval and offers a retry when the lost decision answer is reconciled as pending', async () => {
    const onCustomerChanged = vi.fn();
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.reject(new TypeError('network down'));
      if (url === PENDING_URL) {
        return Promise.resolve(response({ id: 'approval-1', status: 'Pending', rowVersion: 'AQIDBAUG' }));
      }
      return Promise.resolve(response({}, 404));
    }));

    renderDialog({ onCompleted, onCustomerChanged });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/درخواست هنوز در انتظار تصمیم است/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تصمیم دوباره همین درخواست' })).toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();
    // Still Pending is not a change: the list is not invalidated.
    expect(onCustomerChanged).not.toHaveBeenCalled();
  });

  it('refreshes the list and reports an unknown outcome when the approval left Pending unseen', async () => {
    const onCustomerChanged = vi.fn();
    const onApprovalRetained = vi.fn();
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.reject(new TypeError('network down'));
      // No pending approval any more: it was decided, rejected or went stale — the client never saw it.
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    }));

    renderDialog({ onCompleted, onCustomerChanged, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');

    expect(await screen.findByText(/نتیجه نامشخص است/)).toBeInTheDocument();
    // The truth is only visible in the list and the audit trail, so the list is refetched.
    expect(onCustomerChanged).toHaveBeenCalledWith('customer-1');
    expect(onApprovalRetained.mock.calls.at(-1)).toEqual(['customer-1', null]);
    expect(onCompleted).not.toHaveBeenCalled();
    // No decision of a closed approval is offered again.
    expect(screen.queryByRole('button', { name: 'تصمیم دوباره همین درخواست' })).not.toBeInTheDocument();
  });
});

describe('customer status dialog generation guard', () => {
  it('invalidates the row for a superseded cycle without writing the retained approval', async () => {
    // A reconciliation can finish after its dialog cycle was closed. The customer may have changed on
    // the server, so the row is invalidated even then (idempotent, not order-sensitive). The retained
    // approval is cache instead: an older answer must not clear — or restore — the approval a newer
    // cycle owns, so only the current cycle writes it.
    const onApprovalRetained = vi.fn();
    const onCustomerChanged = vi.fn();
    let releaseLookup!: (value: ReturnType<typeof response>) => void;
    const heldLookup = new Promise<ReturnType<typeof response>>(resolve => {
      releaseLookup = resolve;
    });
    let lookups = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.reject(new TypeError('network down'));
      if (url === PENDING_URL) {
        lookups += 1;
        // The opening check answers immediately; the reconcile of the lost decision is held.
        return lookups === 1 ? Promise.resolve(response({ status: 'None' })) : heldLookup;
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const view = renderDialog({ generation: 1, onApprovalRetained, onCustomerChanged });
    await clickPrimary('غیرفعال‌کردن مشتری');
    expect(await screen.findByText('در حال ثبت…')).toBeInTheDocument();

    // Navigation closes the dialog (new generation) while the lookup is still running.
    view.rerender(
      <CustomerStatusDialog
        customer={customer}
        generation={2}
        retainedApproval={null}
        onClose={vi.fn()}
        onCompleted={vi.fn()}
        onApprovalRetained={onApprovalRetained}
        onCustomerChanged={onCustomerChanged}
      />,
    );

    // The lookup finds no Pending approval any more (explicit `None` from the server).
    releaseLookup(response({ status: 'None' }));
    await new Promise(resolve => setTimeout(resolve, 30));

    expect(onCustomerChanged).toHaveBeenCalledWith('customer-1');
    // No retention write of the obsolete cycle: it could have cleared the approval of a newer one.
    expect(onApprovalRetained).not.toHaveBeenCalledWith('customer-1', null);
    // The newer cycle keeps its own state: no obsolete notice, no busy state.
    expect(screen.queryByText(/نتیجه نامشخص است/)).not.toBeInTheDocument();
    expect(screen.queryByText('در حال ثبت…')).not.toBeInTheDocument();
  });

  it('never restores a decided approval from a late creation answer of an older cycle', async () => {
    // Cycle 1's creation answer is delayed; the operator leaves and returns, cycle 2 recovers the same
    // approval and decides it. Cycle 1's answer must not write the decided approval back into the
    // retained cache — the next open would otherwise skip its lookup and decide a dead approval.
    const onApprovalRetained = vi.fn();
    const decisions: string[] = [];
    let requested = false;
    let releaseRequest!: (value: ReturnType<typeof response>) => void;
    const held = new Promise<ReturnType<typeof response>>(resolve => {
      releaseRequest = resolve;
    });
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') return held;
      if (url === PENDING_URL) {
        // Cycle 1 starts with nothing pending; after its (delayed) request the approval exists.
        return Promise.resolve(requested
          ? response({ id: 'approval-1', status: 'Pending', rowVersion: 'AQIDBAUG' })
          : response({ status: 'None' }));
      }
      if (url.endsWith('/decision')) {
        decisions.push(url);
        return Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const view = renderDialog({ generation: 1, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');
    requested = true;

    // The dialog is closed and reopened for the same customer: a new cycle recovers and decides it.
    view.rerender(
      <CustomerStatusDialog
        customer={customer}
        generation={2}
        retainedApproval={null}
        onClose={vi.fn()}
        onCompleted={vi.fn()}
        onApprovalRetained={onApprovalRetained}
        onCustomerChanged={vi.fn()}
      />,
    );
    // Cycle 2 recovers the approval and the operator decides it there.
    await clickPrimary('تصمیم دوباره همین درخواست');
    await vi.waitFor(() => expect(decisions).toHaveLength(1));
    await vi.waitFor(() => expect(onApprovalRetained.mock.calls.at(-1)).toEqual(['customer-1', null]));

    // The late answer of cycle 1 arrives now.
    onApprovalRetained.mockClear();
    releaseRequest(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    expect(onApprovalRetained).not.toHaveBeenCalled();
    expect(decisions).toHaveLength(1);
  });

  it('drops every state update of a cycle that was superseded while the request was in flight', async () => {
    const onCompleted = vi.fn();
    const onApprovalRetained = vi.fn();
    let releaseRequest!: (value: ReturnType<typeof response>) => void;
    const held = new Promise<ReturnType<typeof response>>(resolve => {
      releaseRequest = resolve;
    });
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') return held;
      if (url.endsWith('/decision')) return Promise.resolve(response({ status: 'Approved' }));
      if (url === PENDING_URL) return Promise.resolve(response({ status: 'None' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const view = renderDialog({ onCompleted, onApprovalRetained });
    await clickPrimary('غیرفعال‌کردن مشتری');
    expect(await screen.findByText('در حال ثبت…')).toBeInTheDocument();

    // The host closed the dialog and opened the same customer again: a new generation.
    view.rerender(
      <CustomerStatusDialog
        customer={customer}
        generation={2}
        retainedApproval={null}
        onClose={vi.fn()}
        onCompleted={onCompleted}
        onApprovalRetained={onApprovalRetained}
        onCustomerChanged={vi.fn()}
      />,
    );
    expect(screen.queryByText('در حال ثبت…')).not.toBeInTheDocument();

    // The answer of the superseded cycle arrives now.
    releaseRequest(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    expect(onCompleted).not.toHaveBeenCalled();
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes('approval-old'))).toBe(false);
    // The cache is written only by the cycle that owns it: a late answer must not overwrite a newer
    // cycle's approval (which may already be decided). The next cycle recovers it from the server.
    expect(onApprovalRetained).not.toHaveBeenCalled();
    // The new cycle is idle and can run its own request.
    expect(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled();
  });
});
