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
    // The server, not the page, chooses the package of every company.
    expect(sent).toEqual([{}]);
  });

  it('explains in Persian when the server finds a company of the license without its package', async () => {
    const license = { id: 'l1', licenseNumber: 'LIC-1', status: 'Issued', customerId: 'c1', installationId: 'i1', formatVersion: 2, subsystems: [], companies: [{ descriptor: 'یک', modules: ['finance'] }, { descriptor: 'دو', modules: ['finance'] }] };
    vi.stubGlobal('fetch', vi.fn(async (input: string) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      if (url.endsWith('/activation-bundle/export')) return json({ error: 'activation_bundle_companies_incomplete' }, 409);
      return page([license]);
    }));
    URL.createObjectURL = vi.fn(() => 'blob:x');
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'فایل راه‌اندازی کامل لایسنس LIC-1' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('همهٔ شرکت‌های این لایسنس');
    expect(alert).not.toHaveTextContent('activation_bundle');
    expect(URL.createObjectURL).not.toHaveBeenCalled();
  });

  it('keeps the subsystem panel open while its save is pending, including the header back action', async () => {
    const license = { id: 'l1', licenseNumber: 'LIC-1', status: 'Issued', formatVersion: 1, rowVersion: 'r', subsystems: ['accounting'] };
    let answer: (response: Response) => void = () => {};
    let posted = false;
    vi.stubGlobal('fetch', vi.fn((input: string, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(json({ requestToken: 't' }));
      if (url === '/api/vendor/licenses/l1/subsystems' && init?.method === 'POST') {
        posted = true;
        return new Promise<Response>(resolve => { answer = resolve; });
      }
      return Promise.resolve(page([license]));
    }));

    render(<BusinessLists section="licenses" permissions={['vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'زیرسیستم‌های لایسنس LIC-1' }));
    fireEvent.click(screen.getByLabelText('فروش'));
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره و ساخت قفل جدید' }));
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و ساخت قفل جدید' }));

    await waitFor(() => expect(posted).toBe(true));
    const back = screen.getByRole('button', { name: 'بازگشت به فهرست' });
    expect(back).toBeDisabled();
    expect(screen.getByRole('region', { name: 'تغییر زیرسیستم‌ها' })).toBeInTheDocument();

    answer(json({}));
    await waitFor(() => expect(back).toBeEnabled());
    expect(screen.getByRole('status')).toHaveTextContent('قفل جدید ساخته شد');
  });
  it('reloads the license list after leaving the subsystem panel by the header button', async () => {
    const license = { id: 'l1', licenseNumber: 'LIC-1', status: 'Issued', formatVersion: 1, rowVersion: 'r', subsystems: ['accounting'] };
    let lists = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: string) => {
      if (String(input).includes('/licenses')) lists += 1;
      return page([license]);
    }));
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'زیرسیستم‌های لایسنس LIC-1' }));
    const before = lists;
    expect(before).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به فهرست' }));
    await waitFor(() => expect(lists).toBeGreaterThan(before));
  });

  it('does not navigate when a save answers after its form was left', async () => {
    let answer: (response: Response) => void = () => {};
    let posted = false;
    vi.stubGlobal('fetch', vi.fn((input: string, init?: RequestInit) => {
      if (String(input) === '/api/auth/antiforgery') return Promise.resolve(json({ requestToken: 't' }));
      if (init?.method === 'POST') { posted = true; return new Promise<Response>(resolve => { answer = resolve; }); }
      return Promise.resolve(page([]));
    }));
    const onFormRoute = vi.fn();
    const view = render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      routeForm={{ mode: 'new' }} onFormRoute={onFormRoute} />);
    fireEvent.change(await screen.findByLabelText('نام حقوقی'), { target: { value: 'شرکت دیر' } });
    fireEvent.click(screen.getByRole('radio', { name: /حقوقی/ }));
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));
    await waitFor(() => expect(posted).toBe(true));
    view.unmount();
    answer(json({ id: 'c1' }, 201));
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(onFormRoute).not.toHaveBeenCalled();
  });

  it.each([
    ['answer', () => json({ id: 'c9', rowVersion: 'r', legalName: 'دادهٔ کهنه', displayName: 'کهنه', customerNumber: 'CUS-9', customerType: 'Legal' })],
    ['error', () => json({}, 500)],
  ])('drops a late %s of an earlier visit to the same edit address', async (_, late) => {
    const pending: ((response: Response) => void)[] = [];
    vi.stubGlobal('fetch', vi.fn((input: string) => String(input) === '/api/vendor/customers/c9'
      ? new Promise<Response>(resolve => { pending.push(resolve); })
      : Promise.resolve(page([]))));
    const view = (routeForm: { mode: 'new' | 'edit'; recordId?: string }) =>
      <BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']} routeForm={routeForm} onFormRoute={() => {}} />;
    const { rerender } = render(view({ mode: 'edit', recordId: 'c9' }));
    rerender(view({ mode: 'new' }));
    rerender(view({ mode: 'edit', recordId: 'c9' }));
    await waitFor(() => expect(pending).toHaveLength(2));
    pending[0]!(late());
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(screen.queryByDisplayValue('دادهٔ کهنه')).not.toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reads the customer of an edit address again when the operator retries', async () => {
    let reads = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: string) => {
      if (String(input) !== '/api/vendor/customers/c9') return page([]);
      reads += 1;
      return reads === 1 ? json({}, 500)
        : json({ id: 'c9', rowVersion: 'r', legalName: 'شرکت ژرف', displayName: 'ژرف', customerNumber: 'CUS-9', customerType: 'Legal' });
    }));
    render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      routeForm={{ mode: 'edit', recordId: 'c9' }} onFormRoute={() => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: /تلاش دوباره/ }));
    expect(await screen.findByDisplayValue('شرکت ژرف')).toBeInTheDocument();
  });

  it('ignores a customer lookup that answers after the page is gone', async () => {
    let answer: (response: Response) => void = () => {};
    vi.stubGlobal('fetch', vi.fn((input: string) => String(input) === '/api/vendor/customers/c9'
      ? new Promise<Response>(resolve => { answer = resolve; })
      : Promise.resolve(page([]))));
    const onFormRoute = vi.fn();
    const view = render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      routeForm={{ mode: 'edit', recordId: 'c9' }} onFormRoute={onFormRoute} />);
    view.unmount();
    answer(json({ id: 'c9', rowVersion: 'r', legalName: 'شرکت ژرف', displayName: 'ژرف', customerNumber: 'CUS-9', customerType: 'Legal' }));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(onFormRoute).not.toHaveBeenCalled();
  });

  it('never reopens an earlier record when the address changes to a new form', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: string) => String(input) === '/api/vendor/customers/c9'
      ? json({ id: 'c9', rowVersion: 'r', legalName: 'شرکت ژرف', displayName: 'ژرف', customerNumber: 'CUS-9', customerType: 'Legal' })
      : page([])));
    const permissions = ['vendor.customers.read', 'vendor.customers.manage'];
    const view = (routeForm?: { mode: 'new' | 'edit'; recordId?: string }) =>
      <BusinessLists section="customers" permissions={permissions} {...(routeForm ? { routeForm } : {})} onFormRoute={() => {}} />;
    const { rerender } = render(view({ mode: 'edit', recordId: 'c9' }));
    expect(await screen.findByDisplayValue('شرکت ژرف')).toBeInTheDocument();
    // Directly from an open edit form, and again after closing it (Back, then «new»).
    for (const between of [false, true]) {
      if (between) {
        rerender(view({ mode: 'edit', recordId: 'c9' }));
        await screen.findByDisplayValue('شرکت ژرف');
        rerender(view());
      }
      rerender(view({ mode: 'new' }));
      expect(await screen.findByText('ثبت مشتری جدید')).toBeInTheDocument();
      expect(screen.queryByDisplayValue('شرکت ژرف')).not.toBeInTheDocument();
    }
  });

  it('sends an edit address that cannot be loaded back to its list', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => page([])));
    const onFormRoute = vi.fn();
    render(<BusinessLists section="installations" permissions={['vendor.installations.read', 'vendor.installations.manage']}
      routeForm={{ mode: 'edit', recordId: 'i9' }} onFormRoute={onFormRoute} />);
    await waitFor(() => expect(onFormRoute).toHaveBeenCalledWith(null));
    expect(screen.queryByRole('link', { name: 'باز کردن در تب جدید' })).not.toBeInTheDocument();
  });
});
