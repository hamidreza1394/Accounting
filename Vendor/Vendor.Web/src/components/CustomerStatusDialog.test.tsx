import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { CustomerStatusDialog } from './CustomerStatusDialog';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const activeCustomer = {
  id: 'cust-1',
  displayName: 'شرکت آفتاب',
  customerNumber: 'CUS-0001',
  status: 'Active' as const,
  rowVersion: 'AQIDBAUGBwg=',
};

describe('CustomerStatusDialog (D-109)', () => {
  it('submits and immediately approves customer suspension as the same authorized operator', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'app-1', status: 'Pending', rowVersion: 'BQ==' }, 202));
      }
      if (url === '/api/vendor/approvals/app-1/decision') {
        return Promise.resolve(response({ id: 'app-1', status: 'Approved' }, 200));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const onCompleted = vi.fn();

    render(
      <CustomerStatusDialog
        customer={activeCustomer}
        canReviewApprovals
        onClose={vi.fn()}
        onCompleted={onCompleted}
      />,
    );

    expect(screen.getByText(/نصب‌ها و لایسنس‌های صادرشده به‌صورت خودکار ابطال یا حذف نمی‌شوند/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /حذف/ })).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/توضیح \/ دلیل تصمیم/), { target: { value: 'درخواست واحد مالی' } });
    fireEvent.click(screen.getByRole('button', { name: /ثبت و تأیید تعلیق/ }));

    await waitFor(() => expect(onCompleted).toHaveBeenCalledWith(expect.stringContaining('تعلیق‌شده')));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/status-change', expect.objectContaining({
      method: 'POST',
      body: JSON.stringify({ resourceType: 'customer', resourceId: 'cust-1', targetStatus: 'Suspended', rowVersion: 'AQIDBAUGBwg=' }),
    }));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/app-1/decision', expect.objectContaining({
      method: 'POST',
      body: JSON.stringify({ decision: 'Approved', rowVersion: 'BQ==', comment: 'درخواست واحد مالی' }),
    }));
  });

  it('keeps the pending request visible without duplicating when the immediate decision fails', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'app-9', status: 'Pending', rowVersion: 'BQ==' }, 202));
      }
      if (url === '/api/vendor/approvals/app-9/decision') {
        return Promise.resolve(response({ error: 'stale_row_version' }, 409));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <CustomerStatusDialog
        customer={activeCustomer}
        canReviewApprovals
        onClose={vi.fn()}
        onCompleted={vi.fn()}
      />,
    );

    fireEvent.click(screen.getByRole('button', { name: /ثبت و تأیید تعلیق/ }));
    expect(await screen.findByText(/درخواست تغییر وضعیت در صف «درخواست‌های تأیید» ثبت شد/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /ثبت و تأیید تعلیق/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'بستن و تازه‌سازی' })).toBeInTheDocument();
  });

  it('queues reactivation without immediate decision when reviewer permission is absent', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-2' }));
      if (url === '/api/vendor/approvals/status-change') {
        return Promise.resolve(response({ id: 'app-2', status: 'Pending', rowVersion: 'Bg==' }, 202));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const onCompleted = vi.fn();

    render(
      <CustomerStatusDialog
        customer={{ ...activeCustomer, status: 'Suspended' }}
        canReviewApprovals={false}
        onClose={vi.fn()}
        onCompleted={onCompleted}
      />,
    );

    expect(screen.queryByRole('button', { name: /ثبت و تأیید فعال‌سازی/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت درخواست تغییر وضعیت' }));

    await waitFor(() => expect(onCompleted).toHaveBeenCalledWith(expect.stringContaining('فعال‌سازی مجدد')));
    expect(fetchMock).not.toHaveBeenCalledWith(expect.stringContaining('/decision'), expect.anything());
  });
});
