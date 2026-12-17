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

  it('reports a queued approval when the decision call is refused', async () => {
    const onCompleted = vi.fn();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      }
      if (url.endsWith('/decision')) return Promise.resolve(response({ error: 'forbidden' }, 403));
      return Promise.resolve(response({}, 404));
    }));

    render(<CustomerStatusDialog customer={customer} onClose={vi.fn()} onCompleted={onCompleted} />);
    fireEvent.click(screen.getByRole('button', { name: 'تعلیق مشتری' }));

    await vi.waitFor(() => expect(onCompleted).toHaveBeenCalled());
    expect(onCompleted.mock.calls[0]![0]).toContain('درخواست‌های تأیید');
    expect(onCompleted.mock.calls[0]![0]).not.toContain('تغییر کرد');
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
