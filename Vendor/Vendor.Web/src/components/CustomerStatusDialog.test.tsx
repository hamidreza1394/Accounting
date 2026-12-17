import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { CustomerStatusDialog } from './CustomerStatusDialog';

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
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);

    fireEvent.change(screen.getByLabelText(/دلیل/), { target: { value: 'عدم تسویه' } });
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(onCompleted.mock.calls[0]![0]).toContain('تغییر کرد');
    expect(onCompleted.mock.calls[0]![1]).toBe('customer-1');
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
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    expect(await screen.findByRole('button', { name: 'تصمیم دوباره همین درخواست' })).toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'تصمیم دوباره همین درخواست' }));
    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(onCompleted.mock.calls[0]![0]).toContain('تغییر کرد');
    // One request, two decisions: the recovery reuses the accepted approval.
    expect(statusChangeCalls).toBe(1);
    expect(decisionCalls).toBe(2);
  });

  it('closes the request and asks for a refresh when the resource changed meanwhile', async () => {
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) {
        return Promise.resolve(response({ error: 'approval_resource_stale' }, 409));
      }
      return Promise.resolve(response({}, 404));
    }));

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    expect(await screen.findByText(/درخواست قبلی بسته شد/)).toBeInTheDocument();
    // The approval cannot be decided any more, so no retry of the stale id is offered.
    expect(screen.queryByRole('button', { name: 'تصمیم دوباره همین درخواست' })).not.toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();
  });

  it('reports an unknown outcome when the decision answer is lost', async () => {
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.reject(new TypeError('network down'));
      return Promise.resolve(response({}, 404));
    }));

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    expect(await screen.findByText(/نتیجه نامشخص است/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تصمیم دوباره همین درخواست' })).toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();
  });

  it('explains a pending approval instead of retrying blindly', async () => {
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      return Promise.resolve(response({ error: 'approval_already_pending' }, 409));
    }));

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    expect(await screen.findByText(/در انتظار تصمیم ثبت شده است/)).toBeInTheDocument();
    expect(onCompleted).not.toHaveBeenCalled();
  });

  it('offers reactivation for a suspended customer with its own wording', () => {
    render(<CustomerStatusDialog
      customer={{ ...customer, status: 'Suspended' }}
      onClose={vi.fn()}
      onCompleted={vi.fn()}
    />);

    expect(screen.getByRole('button', { name: 'فعال‌سازی مجدد' })).toBeInTheDocument();
    const dialog = screen.getByRole('dialog', { name: 'فعال‌سازی مجدد مشتری' });
    expect(dialog.textContent).toContain('«تعلیق‌شده»');
    expect(dialog.textContent).toContain('«فعال»');
  });
});
