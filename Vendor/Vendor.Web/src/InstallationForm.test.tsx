import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { InstallationForm } from './InstallationForm';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const customerPage = {
  items: [{ id: 'customer-1', customerNumber: 'C-001', displayName: 'شرکت نمونه' }],
  page: 1, pageSize: 100, totalCount: 1, totalPages: 1,
  hasPreviousPage: false, hasNextPage: false,
};

describe('Vendor installation form', () => {
  it('places Save and Cancel in the shared sticky action bar inside the form', () => {
    const { container } = render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    const bar = container.querySelector('form .fn-form-actions') as HTMLElement;
    expect(bar).not.toBeNull();
    expect(bar).toContainElement(screen.getByRole('button', { name: 'ثبت نصب' }));
    expect(bar).toContainElement(screen.getByRole('button', { name: 'انصراف' }));
  });

  it('keeps native browser constraint validation enabled', () => {
    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت نصب' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('creates an installation with a real customer, default environment and fresh antiforgery token', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response(customerPage))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-install' }))
      .mockResolvedValueOnce(response({ id: 'installation-1' }, 201));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={onSaved} />);
    const customerSelect = await screen.findByRole('combobox', { name: 'مشتری تجاری' });
    expect(customerSelect).toHaveValue('customer-1');
    expect(screen.getByRole('combobox', { name: 'محیط نصب' })).toHaveValue('Production');
    fireEvent.change(screen.getByLabelText('کد نصب'), { target: { value: 'INST-001' } });
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب عملیاتی' } });
    fireEvent.click(screen.getByRole('radio', { name: /اختصاصی/ }));
    fireEvent.click(screen.getByRole('button', { name: 'ثبت نصب' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    expect(fetchMock).toHaveBeenNthCalledWith(3, '/api/vendor/installations/', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-install' },
      body: JSON.stringify({
        customerId: 'customer-1',
        installationCode: 'INST-001',
        name: 'نصب عملیاتی',
        environment: 'Production',
        deploymentType: 'Dedicated',
        domain: null, hostname: null, operatingSystem: null, productVersion: null, edition: null, notes: null,
      }),
    }));
  });

  it('does not allow creation when customer-read permission is absent', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers={false} onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByRole('alert')).toHaveTextContent('برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.');
    expect(screen.getByRole('button', { name: 'ثبت نصب' })).toBeDisabled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('sends the existing RowVersion on update and shows stale conflicts', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-update' }))
      .mockResolvedValueOnce(response({ error: 'stale_row_version' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      installationCode: 'INST-001', name: 'نصب قدیمی', environment: 'Staging', status: 'Active',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات نصب تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
    expect(fetchMock).toHaveBeenNthCalledWith(3, '/api/vendor/installations/installation-1', expect.objectContaining({
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-update' },
      body: JSON.stringify({
        installationCode: 'INST-001', name: 'نصب جدید', environment: 'Staging', rowVersion: 'AQIDBAUGBwg=',
        deploymentType: null,
        domain: null, hostname: null, operatingSystem: null, productVersion: null, edition: null, notes: null,
      }),
    }));
  });

  it('never offers a manual hardware fingerprint or installation key input', () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(customerPage)));
    const { container } = render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    const labels = Array.from(container.querySelectorAll('label, legend')).map(item => item.textContent ?? '');
    expect(labels.some(text => /اثر انگشت|fingerprint|کلید نصب|installation key/i.test(text))).toBe(false);
    const names = Array.from(container.querySelectorAll('input, textarea, select'))
      .map(item => `${item.getAttribute('name') ?? ''} ${item.id}`);
    expect(names.some(text => /fingerprint|hardware|installationkey|installation-key|secret/i.test(text))).toBe(false);
    expect(screen.getByText(/اثر انگشت سخت‌افزار و کلید نصب ورود دستی ندارند/)).toBeInTheDocument();
  });

  it('requires a deployment type for new installations, allows a blank code and sends optional metadata', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'installation-7', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    render(<InstallationForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001 — شرکت نمونه' }}
      onCancel={vi.fn()} onSaved={onSaved} />);

    expect(screen.getByText(/در صورت خالی‌بودن خودکار ساخته می‌شود \(مثلاً INS-0001-K7Q2M9XB\)/)).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /اختصاصی/ })).toBeRequired();
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'سرور مرکزی' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت نصب' }));
    // Native constraint validation blocks the submit until a deployment type is chosen.
    expect((screen.getByRole('radio', { name: /اختصاصی/ }) as HTMLInputElement).checkValidity()).toBe(false);
    expect(fetchMock).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('radio', { name: /ابری/ }));
    fireEvent.change(screen.getByLabelText('دامنه (اختیاری)'), { target: { value: 'erp.example.com' } });
    fireEvent.change(screen.getByLabelText('نسخهٔ محصول (اختیاری)'), { target: { value: '2.1.0' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت نصب' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith({ id: 'installation-7', rowVersion: 'AQ==' }));
    const body = JSON.parse(String((fetchMock.mock.calls[1]![1] as RequestInit).body));
    expect(body).toMatchObject({ customerId: 'customer-1', installationCode: '', name: 'سرور مرکزی', deploymentType: 'Cloud',
      domain: 'erp.example.com', productVersion: '2.1.0', hostname: null });
  });

  it('keeps the installation code read-only when editing', () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' })));
    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=', installationCode: 'INS-0001',
      name: 'نصب', environment: 'Production', status: 'Active', deploymentType: 'Dedicated',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByLabelText('کد نصب')).toHaveAttribute('readonly');
    expect(screen.getByRole('radio', { name: /اختصاصی/ })).toBeChecked();
  });

  it('maps installation_code_immutable to a Persian message', async () => {
    vi.stubGlobal('fetch', vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ error: 'installation_code_immutable' }, 400)));
    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQ==', installationCode: 'INS-0001',
      name: 'نصب', environment: 'Production', deploymentType: 'Cloud',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('کد نصب پس از ثبت قابل تغییر نیست');
  });

  it('fills the installation name from the customer until the operator types one', async () => {
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response(JSON.stringify({ items: [] }), { status: 200 }))));
    render(<InstallationForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001 — شرکت نمونه' }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);
    const name = screen.getByRole('textbox', { name: /نام نصب/ });
    await waitFor(() => expect(name).toHaveValue('نصب شرکت نمونه'));
    fireEvent.change(name, { target: { value: 'سرور مرکزی' } });
    expect(name).toHaveValue('سرور مرکزی');
  });
});
