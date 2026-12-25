import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { BusinessLists } from './BusinessLists';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});
const page = (items: unknown[]) => json({ items, page: 1, pageSize: 25, totalCount: items.length, totalPages: 1, hasPreviousPage: false, hasNextPage: false });

describe('record forms on their own page', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

  it('replaces the list, offers back and a new-tab link, and returns to the list', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => page([])));
    const onFormRoute = vi.fn();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      routeForm={{ mode: 'new' }} onFormRoute={onFormRoute} />);
    expect(await screen.findByLabelText('نام حقوقی')).toBeInTheDocument();
    expect(screen.queryByRole('searchbox')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'باز کردن در تب جدید' })).toHaveAttribute('href', '#/customers?form=new');
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به فهرست' }));
    expect(screen.getByRole('searchbox')).toBeInTheDocument();
    expect(onFormRoute).toHaveBeenLastCalledWith(null);
  });

  it('opens an edit address by reading that one customer', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: string) => String(input) === '/api/vendor/customers/c9'
      ? json({ id: 'c9', rowVersion: 'r', legalName: 'شرکت ژرف', displayName: 'ژرف', customerNumber: 'CUS-9', customerType: 'Legal' })
      : page([])));
    render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      routeForm={{ mode: 'edit', recordId: 'c9' }} onFormRoute={() => {}} />);
    expect(await screen.findByDisplayValue('شرکت ژرف')).toBeInTheDocument();
    expect(screen.getByText('ویرایش مشتری')).toBeInTheDocument();
  });

  it('shows the company modules of a license and downloads its full activation file', async () => {
    const license = { id: 'l1', licenseNumber: 'LIC-1', status: 'Issued', customerId: 'c1', installationId: 'i1', formatVersion: 2, subsystems: [], companies: [{ descriptor: 'آزمون', modules: ['finance', 'inventory'] }] };
    const sent: unknown[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      if (url.startsWith('/api/vendor/provisioning-requests?')) return json({ items: [
        { id: 'p-new', installationId: 'i1', status: 'PendingDelivery' },
        { id: 'p-other', installationId: 'i2', status: 'PendingDelivery' },
      ] });
      if (url === '/api/vendor/licenses/l1/activation-bundle/export') { sent.push(JSON.parse(String(init?.body))); return json({ licenseEnvelopeJson: '{}' }); }
      return page([license]);
    }));
    URL.createObjectURL = vi.fn(() => 'blob:x');
    URL.revokeObjectURL = vi.fn();
    const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue']} />);
    expect(await screen.findByText('مالی، انبار')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'فایل راه‌اندازی کامل لایسنس LIC-1' }));
    await waitFor(() => expect(clicked).toHaveBeenCalled());
    expect(sent).toEqual([{ provisioningRequestIds: ['p-new'] }]);
  });

  it('does not build a file that would leave a company of the license without its package', async () => {
    const license = { id: 'l1', licenseNumber: 'LIC-1', status: 'Issued', customerId: 'c1', installationId: 'i1', formatVersion: 2, subsystems: [], companies: [{ descriptor: 'یک', modules: ['finance'] }, { descriptor: 'دو', modules: ['finance'] }] };
    const posted: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === 'POST') posted.push(url);
      if (url.startsWith('/api/vendor/provisioning-requests?')) return json({ items: [{ id: 'p1', installationId: 'i1', status: 'PendingDelivery' }] });
      return page([license]);
    }));
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'فایل راه‌اندازی کامل لایسنس LIC-1' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('بستهٔ امضاشدهٔ همهٔ شرکت‌ها');
    expect(posted).toEqual([]);
  });
});
