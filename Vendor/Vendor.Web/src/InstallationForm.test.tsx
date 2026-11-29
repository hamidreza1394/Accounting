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
      }),
    }));
  });

  it('sends the current RowVersion on a successful edit and notifies the parent', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-edit-ok' }))
      .mockResolvedValueOnce(response({ id: 'installation-1' }));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      installationCode: 'INST-001', name: 'نصب قدیمی', environment: 'Staging', status: 'Active',
    }} canReadCustomers onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب ویرایش‌شده' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenNthCalledWith(3, '/api/vendor/installations/installation-1', expect.objectContaining({
      method: 'PUT',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-edit-ok' },
      body: JSON.stringify({
        installationCode: 'INST-001', name: 'نصب ویرایش‌شده', environment: 'Staging', rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('shows the installation status as read-only information and never sends it in the payload', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-status' }))
      .mockResolvedValueOnce(response({ id: 'installation-1' }));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      installationCode: 'INST-001', name: 'نصب قدیمی', environment: 'Staging', status: 'Active',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByText('فعال')).toBeInTheDocument();
    expect(screen.getByText(/این فرم وضعیت نصب را تغییر نمی‌دهد/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نام جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));

    const putCall = fetchMock.mock.calls[2]!;
    const body = JSON.parse((putCall[1] as RequestInit).body as string) as Record<string, unknown>;
    expect(body.status).toBeUndefined();
    expect(body.rowVersion).toBe('AQIDBAUGBwg=');
  });

  it('keeps existing record values in the inputs when editing starts', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm initial={{
      id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      installationCode: 'INST-001', name: 'نصب قدیمی', environment: 'Staging', status: 'Active',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByLabelText('کد نصب')).toHaveValue('INST-001');
    expect(screen.getByLabelText('نام نصب')).toHaveValue('نصب قدیمی');
    expect(screen.getByRole('combobox', { name: 'محیط نصب' })).toHaveValue('Staging');
    expect(await screen.findByText(/شرکت نمونه/)).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('does not allow creation when customer-read permission is absent', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers={false} onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByRole('alert')).toHaveTextContent('برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.');
    expect(screen.getByRole('button', { name: 'ثبت نصب' })).toBeDisabled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('keeps submission locked while the customer list is loading and after a failed load', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(response({}, 500));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    const submit = screen.getByRole('button', { name: 'ثبت نصب' });
    expect(submit).toBeDisabled();
    expect(await screen.findByRole('alert')).toHaveTextContent('خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.');
    expect(submit).toBeDisabled();
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('explains invalid payload rejections without exposing server internals', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response(customerPage))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-invalid' }))
      .mockResolvedValueOnce(response({ error: 'invalid_installation', detail: 'sql trace' }, 400));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    await screen.findByRole('combobox', { name: 'مشتری تجاری' });
    fireEvent.change(screen.getByLabelText('کد نصب'), { target: { value: 'INST-400' } });
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب عملیاتی' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت نصب' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات نصب معتبر نیست؛ فیلدها را بررسی کنید.');
    expect(screen.queryByText('sql trace')).not.toBeInTheDocument();
  });

  it('asks for re-authentication when the session is no longer valid', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response(customerPage))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-expired' }))
      .mockResolvedValueOnce(response({}, 401));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    await screen.findByRole('combobox', { name: 'مشتری تجاری' });
    fireEvent.change(screen.getByLabelText('کد نصب'), { target: { value: 'INST-401' } });
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب عملیاتی' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت نصب' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.');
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
      }),
    }));
  });

  it('does not start a second mutation while a save is already in flight', async () => {
    const onSaved = vi.fn();
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response(customerPage))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-busy' }))
      .mockImplementationOnce(() => gate.then(() => response({ id: 'installation-1' }, 201)));
    vi.stubGlobal('fetch', fetchMock);

    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={onSaved} />);
    await screen.findByRole('combobox', { name: 'مشتری تجاری' });
    fireEvent.change(screen.getByLabelText('کد نصب'), { target: { value: 'INST-500' } });
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'نصب عملیاتی' } });

    const submit = screen.getByRole('button', { name: 'ثبت نصب' });
    fireEvent.click(submit);
    await waitFor(() => expect(submit).toBeDisabled());

    fireEvent.click(submit);
    release();

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    expect(onSaved).toHaveBeenCalledOnce();
  });

  it('marks required fields and wires hints for assistive technology', () => {
    render(<InstallationForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByLabelText('کد نصب')).toBeRequired();
    expect(screen.getByLabelText('نام نصب')).toBeRequired();
    expect(screen.getByLabelText('کد نصب')).toHaveAttribute('aria-describedby', 'installation-code-hint');
    expect(screen.getByLabelText('نام نصب')).toHaveAttribute('aria-describedby', 'installation-name-hint');
    expect(document.getElementById('installation-code-hint')).toBeInTheDocument();
    expect(document.getElementById('installation-name-hint')).toBeInTheDocument();
    expect(screen.getByText(/الزامی/)).toBeInTheDocument();
  });
});
