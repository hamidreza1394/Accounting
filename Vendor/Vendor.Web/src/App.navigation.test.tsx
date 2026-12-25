import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import App from './App';

// The setup wizard and the provisioning form are large, stateful pages. These tests assert the
// shell's routing contract, so they are replaced with minimal stand-ins that keep the one
// behaviour the shell depends on: an exit/hop hook that asks the shell to change section.
vi.mock('./CustomerSetupWizard', async () => {
  const React = await import('react');
  return {
    default: ({
      onExit,
      onTargetResolved,
    }: {
      onExit?: (message?: string) => void;
      onTargetResolved?: (target: { customerId: string; setupId: string }) => void;
    }) => {
      const [legalName, setLegalName] = React.useState('');
      return (
        <div>
          <h1>راه‌اندازی مشتری جدید</h1>
          <p>مرحله‌های راه‌اندازی مشتری</p>
          <label>
            نام حقوقی
            <input value={legalName} onChange={event => setLegalName(event.target.value)} />
          </label>
          <button type="button" onClick={() => onTargetResolved?.({ customerId: 'customer-new', setupId: 'setup-new' })}>
            ثبت مشتری و ادامه
          </button>
          <button type="button" onClick={() => onExit?.('خروج از راه‌اندازی')}>
            خروج از راه‌اندازی مشتری
          </button>
        </div>
      );
    },
  };
});

vi.mock('./CustomerProfile', async () => {
  const React = await import('react');
  return {
    default: ({ customerId }: { customerId: string }) => {
      const [draft, setDraft] = React.useState('');
      return (
        <div>
          <h1>پروندهٔ مشتری</h1>
          <p>شناسه پرونده: {customerId}</p>
          <label>
            یادداشت ویرایش
            <input value={draft} onChange={event => setDraft(event.target.value)} />
          </label>
        </div>
      );
    },
  };
});

vi.mock('./ProvisioningForm', async () => {
  const React = await import('react');
  return {
    ProvisioningForm: ({
      customerName,
      onNavigateSection,
    }: {
      customerName: string;
      onNavigateSection?: (section: 'installations' | 'licenses') => void;
    }) => {
      const [companyName, setCompanyName] = React.useState('');
      return (
        <div>
          <h2>تنظیم راه‌اندازی مشتری</h2>
          <p>هدف راه‌اندازی: {customerName}</p>
          <label>
            نام شرکت حسابداری
            <input value={companyName} onChange={event => setCompanyName(event.target.value)} />
          </label>
          <button type="button" onClick={() => onNavigateSection?.('installations')}>
            رفتن به مدیریت نصب‌ها
          </button>
        </div>
      );
    },
  };
});

const ALL_PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.installations.read',
  'vendor.installations.manage',
  'vendor.licenses.read',
  'vendor.licenses.manage',
  'vendor.contracts.read',
  'vendor.contracts.manage',
  'vendor.payments.read',
  'vendor.approvals.read',
  'vendor.operational-commands.read',
];

function response(body: unknown, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => JSON.stringify(body),
  };
}

function page(items: Record<string, unknown>[]) {
  return {
    items,
    page: 1,
    pageSize: 25,
    totalCount: items.length,
    totalPages: items.length ? 1 : 0,
    hasPreviousPage: false,
    hasNextPage: false,
  };
}

const ROWS: Record<string, Record<string, unknown>> = {
  customers: {
    id: 'customer-1',
    rowVersion: 'AQIDBAUGBwg=',
    customerNumber: 'C-001',
    legalName: 'شرکت نمونه',
    displayName: 'نمونه',
    status: 'Active',
    createdAtUtc: '2026-10-27T08:00:00Z',
  },
  installations: {
    id: 'installation-1',
    customerId: 'customer-1',
    installationCode: 'INS-001',
    name: 'نصب عملیاتی',
    environment: 'Production',
    status: 'Active',
    rowVersion: 'AQIDBAUGBwg=',
    createdAtUtc: '2026-10-27T08:00:00Z',
    lastSeenAtUtc: null,
  },
  licenses: {
    id: 'license-1',
    licenseNumber: 'LIC-001',
    productCode: 'FARANOU',
    licenseKind: 'term',
    subsystems: ['ACCOUNTING'],
    companies: [],
    maxCompanies: 1,
    status: 'Draft',
    validFromUtc: '2026-10-27T08:00:00Z',
    validUntilUtc: '2027-10-27T08:00:00Z',
  },
  contracts: {
    id: 'contract-1',
    contractNumber: 'CON-001',
    status: 'Draft',
    startsAtUtc: '2026-10-27T08:00:00Z',
    endsAtUtc: '2027-10-27T08:00:00Z',
    currencyCode: 'IRR',
  },
};

function installApi(permissions: string[] = ALL_PERMISSIONS) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/api/auth/me') {
      return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions }));
    }
    for (const section of Object.keys(ROWS)) {
      if (url.startsWith(`/api/vendor/${section}/`)) {
        return Promise.resolve(response(page([ROWS[section]!])));
      }
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function navItem(name: string): HTMLElement {
  const nav = screen.getByRole('navigation', { name: 'منوی اصلی' });
  return within(nav).getByRole('button', { name });
}

/** Customer row writes are reached through the row's overflow menu. */
async function chooseCustomerAction(customerName: string, action: string) {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${customerName}` }));
  const menu = await screen.findByRole('menu', { name: `عملیات مشتری ${customerName}` });
  fireEvent.click(within(menu).getByRole('menuitem', { name: action }));
}

beforeEach(() => {
  window.history.replaceState(null, '', '/');
});

afterEach(() => {
  cleanup();
  window.history.replaceState(null, '', '/');
});

describe('Vendor shell routing', () => {
  it('changes both the rendered page and the URL when a sidebar item is chosen', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/customers');
    expect(navItem('مشتریان تجاری')).toHaveAttribute('aria-current', 'page');

    fireEvent.click(navItem('نصب‌ها'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/installations');
    expect(navItem('نصب‌ها')).toHaveAttribute('aria-current', 'page');
    expect(navItem('مشتریان تجاری')).not.toHaveAttribute('aria-current');

    // Only the new page may be on screen; the previous page must be gone.
    expect(screen.queryByRole('heading', { name: 'مشتریان تجاری' })).not.toBeInTheDocument();
    expect(screen.queryByText('C-001')).not.toBeInTheDocument();
    expect(await screen.findByText('INS-001')).toBeInTheDocument();
  });

  it('renders the page addressed by a deep link (refresh / bookmarked URL)', async () => {
    window.history.replaceState(null, '', '/#/licenses');
    installApi();
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'مجوزها و لایسنس‌ها' })).toBeInTheDocument();
    expect(await screen.findByText('LIC-001')).toBeInTheDocument();
    expect(navItem('مجوزها و لایسنس‌ها')).toHaveAttribute('aria-current', 'page');
    // The overview must not flash or stay mounted next to the deep-linked page.
    expect(screen.queryByRole('heading', { name: 'مرکز کنترل فرانو' })).not.toBeInTheDocument();
  });

  it('renders the customer profile deep link with the customer it addresses', async () => {
    window.history.replaceState(null, '', '/#/customer-profile?customerId=customer-42');
    installApi();
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'پروندهٔ مشتری' })).toBeInTheDocument();
    expect(screen.getByText(/customer-42/)).toBeInTheDocument();
  });

  it('shows a real 404 page for an unknown route instead of a blank shell', async () => {
    const fetchMock = installApi();
    window.history.replaceState(null, '', '/#/no-such-page');
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'صفحه یافت نشد' })).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'منوی اصلی' })).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalledWith(
      expect.stringContaining('/api/vendor/'),
      expect.anything(),
    );

    // The recovery deep link the auth flow consumes is not an unknown page.
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به نمای کلی' }));
    expect(await screen.findByRole('heading', { name: 'مرکز کنترل فرانو' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/');
  });

  it('refuses a permission-gated page reached by URL instead of rendering it', async () => {
    const fetchMock = installApi(['vendor.customers.read']);
    window.history.replaceState(null, '', '/#/approvals');
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalledWith(
      expect.stringContaining('/api/vendor/approvals'),
      expect.anything(),
    );
    expect(screen.queryByRole('button', { name: 'درخواست‌های تأیید' })).not.toBeInTheDocument();
  });

  it('moves with browser Back and Forward across visited pages', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    fireEvent.click(navItem('نصب‌ها'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();

    window.history.back();
    await waitFor(() => expect(window.location.hash).toBe('#/customers'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    expect(navItem('مشتریان تجاری')).toHaveAttribute('aria-current', 'page');

    window.history.forward();
    await waitFor(() => expect(window.location.hash).toBe('#/installations'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
  });

  it('does not leave the customer setup wizard on an unrelated section', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    expect(await screen.findByRole('heading', { name: 'تنظیم راه‌اندازی مشتری' })).toBeInTheDocument();

    fireEvent.click(navItem('نصب‌ها'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'تنظیم راه‌اندازی مشتری' })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'نام شرکت حسابداری' })).not.toBeInTheDocument();
    expect(window.location.hash).toBe('#/installations');
  });

  it('keeps the setup form mounted only for the prerequisite hop it started', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    const companyName = await screen.findByRole('textbox', { name: 'نام شرکت حسابداری' });
    fireEvent.change(companyName, { target: { value: 'شرکت در حال راه‌اندازی' } });

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به مدیریت نصب‌ها' }));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'نام شرکت حسابداری' })).toHaveValue(
      'شرکت در حال راه‌اندازی',
    );

    // Returning to the page the form belongs to keeps the same draft.
    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'نام شرکت حسابداری' })).toHaveValue(
      'شرکت در حال راه‌اندازی',
    );

    // Any other section is ordinary navigation: the retained form must go away.
    fireEvent.click(navItem('مجوزها و لایسنس‌ها'));
    expect(await screen.findByRole('heading', { name: 'مجوزها و لایسنس‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'نام شرکت حسابداری' })).not.toBeInTheDocument();
  });

  it('unmounts the setup wizard when another section is chosen', async () => {
    installApi();
    window.history.replaceState(null, '', '/#/customer-setup');
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'راه‌اندازی مشتری جدید' })).toBeInTheDocument();

    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    expect(screen.queryByText('مرحله‌های راه‌اندازی مشتری')).not.toBeInTheDocument();
  });

  it('gives every sidebar item its own URL and logs no console error while switching pages', async () => {
    // Only real errors count: React's test-harness "not wrapped in act" notices are produced by the
    // test runner itself, not by the shell.
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
    const realErrors: string[] = [];
    consoleError.mockImplementation((...args: unknown[]) => {
      const message = args.map(arg => String(arg)).join(' ');
      if (!/not wrapped in act|ReactDOMTestUtils/.test(message)) realErrors.push(message);
    });
    installApi();
    render(<App />);

    const nav = await screen.findByRole('navigation', { name: 'منوی اصلی' });
    const items = within(nav).getAllByRole('button');
    const visited = new Set<string>();
    for (const item of items) {
      fireEvent.click(item);
      await waitFor(() => expect(item).toHaveAttribute('aria-current', 'page'));
      visited.add(window.location.hash);
    }

    // One distinct address per menu item: no two pages share a URL.
    expect(visited.size).toBe(items.length);
    expect(visited.has('#/')).toBe(true);
    expect(realErrors).toEqual([]);
    consoleError.mockRestore();
  });

  it('recovers from an unknown or forbidden URL by choosing a menu item', async () => {
    installApi(['vendor.customers.read']);
    window.history.replaceState(null, '', '/#/approvals');
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).toBeInTheDocument();

    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/customers');
    expect(screen.queryByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).not.toBeInTheDocument();
  });

  it('mounts a fresh page when the URL jumps to another customer', async () => {
    window.history.replaceState(null, '', '/#/customer-profile?customerId=customer-a');
    installApi();
    render(<App />);

    expect(await screen.findByText(/شناسه پرونده: customer-a/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('یادداشت ویرایش'), { target: { value: 'پیش‌نویس A' } });

    // A pasted link / Back-Forward to another customer must not reuse the previous editor state.
    window.location.hash = '#/customer-profile?customerId=customer-b';
    expect(await screen.findByText(/شناسه پرونده: customer-b/)).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText('یادداشت ویرایش')).toHaveValue(''));
  });

  it('writes the created setup ids into the URL without remounting the wizard', async () => {
    window.history.replaceState(null, '', '/#/customer-setup');
    installApi();
    render(<App />);

    const legalName = await screen.findByLabelText('نام حقوقی');
    fireEvent.change(legalName, { target: { value: 'شرکت در حال ثبت' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری و ادامه' }));

    await waitFor(() =>
      expect(window.location.hash).toBe('#/customer-setup?customerId=customer-new&setupId=setup-new'),
    );
    // The draft survives: only the address was refined, the page was not remounted.
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت در حال ثبت');
  });

  it('does not re-open the setup form on a later sidebar visit to the prerequisite section', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    expect(await screen.findByRole('heading', { name: 'تنظیم راه‌اندازی مشتری' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به مدیریت نصب‌ها' }));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();

    // The excursion is finished: this visit was a plain sidebar choice, not a form request.
    fireEvent.click(navItem('نصب‌ها'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'تنظیم راه‌اندازی مشتری' })).not.toBeInTheDocument();
  });

  it('guards a browser Back that would discard unsaved edits and restores the address on cancel', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت مشتری' }));
    const legalName = await screen.findByLabelText('نام حقوقی');
    fireEvent.change(legalName, { target: { value: 'شرکت در حال ویرایش' } });
    expect(window.location.hash).toBe('#/customers?form=new');

    // Back is a real navigation of the browser, not a shell action: it must ask as well.
    window.history.back();
    const dialog = await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    // The page and the address stay where the operator was until they answer.
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت در حال ویرایش');

    fireEvent.click(within(dialog).getByRole('button', { name: 'ماندن و بررسی' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument());
    expect(window.location.hash).toBe('#/customers?form=new');
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت در حال ویرایش');
  });

  it('applies the guarded browser Back only after the operator confirms losing the edits', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت مشتری' }));
    fireEvent.change(await screen.findByLabelText('نام حقوقی'), { target: { value: 'شرکت در حال ویرایش' } });

    window.history.back();
    const dialog = await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));

    // The confirmed transition lands on the page the browser addressed, with its own menu state.
    expect(await screen.findByRole('heading', { name: 'مرکز کنترل فرانو' })).toBeInTheDocument();
    // The entry the browser went back to was the bare page, created before the shell wrote a fragment.
    expect(window.location.hash).toBe('');
    expect(navItem('نمای کلی')).toHaveAttribute('aria-current', 'page');
    expect(screen.queryByLabelText('نام حقوقی')).not.toBeInTheDocument();
  });

  it('closes the navigation prompt when the parked transition disappears', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت مشتری' }));
    fireEvent.change(await screen.findByLabelText('نام حقوقی'), { target: { value: 'شرکت در حال ویرایش' } });

    window.history.back();
    await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });

    // Forward returns the address to the page that is already rendered, so there is nothing left to
    // decide; a prompt with a confirm button that does nothing must not stay on screen.
    window.history.forward();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument());
    expect(window.location.hash).toBe('#/customers?form=new');
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت در حال ویرایش');
  });

  it('opens an existing setup with read-only permission but refuses to start a new one', async () => {
    installApi(['vendor.customers.read']);

    window.history.replaceState(null, '', '/#/customer-setup?setupId=setup-1');
    const { unmount } = render(<App />);
    expect(await screen.findByRole('heading', { name: 'راه‌اندازی مشتری جدید' })).toBeInTheDocument();
    unmount();

    // The bare route creates a setup on the server (POST), so read alone may not open it.
    window.history.replaceState(null, '', '/#/customer-setup');
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'راه‌اندازی مشتری جدید' })).not.toBeInTheDocument();
  });

  it('keeps tracking an in-flight installation status change across sections', async () => {
    const statusChange: { resolve?: (value: ReturnType<typeof response>) => void } = {};
    const pendingStatus = new Promise<ReturnType<typeof response>>(resolve => { statusChange.resolve = resolve; });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: [...ALL_PERMISSIONS, 'vendor.approvals.request'] }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
      if (url === '/api/vendor/approvals/status-change' && init?.method === 'POST') return pendingStatus;
      if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response(page([ROWS.installations!])));
      if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(page([ROWS.customers!])));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'نصب‌ها' }));
    const suspend = await screen.findByRole('button', { name: 'تعلیق نصب نصب عملیاتی' });
    fireEvent.click(suspend);
    await waitFor(() => expect(suspend).toHaveTextContent('در حال ثبت…'));
    expect(suspend).toBeDisabled();

    // Leaving and returning must not offer the same write again while the first one is in flight.
    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    fireEvent.click(navItem('نصب‌ها'));
    const again = await screen.findByRole('button', { name: /تعلیق نصب نصب عملیاتی|در حال ثبت/ });
    expect(again).toBeDisabled();
    expect(again).toHaveTextContent('در حال ثبت…');

    // Once the server answers, the write finishes and the action becomes available again.
    statusChange.resolve?.(response({}));
    await waitFor(() => expect(screen.getByRole('button', { name: 'تعلیق نصب نصب عملیاتی' })).toBeEnabled());
  });
});
