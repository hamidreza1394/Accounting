import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { CustomerForm } from './CustomerForm';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

describe('Vendor customer form', () => {
  it('keeps native browser constraint validation enabled', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت مشتری' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('creates a commercial customer with a fresh antiforgery token', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-create' }))
      .mockResolvedValueOnce(response({ id: 'customer-1' }, 201));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-100' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenNthCalledWith(1, '/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/vendor/customers/', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-create' },
      body: JSON.stringify({ customerNumber: 'C-100', legalName: 'شرکت نمونه', displayName: 'نمونه' }),
    }));
    expect(onSaved).toHaveBeenCalledOnce();
  });

  it('sends the current RowVersion on a successful edit and notifies the parent', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-edit-ok' }))
      .mockResolvedValueOnce(response({ id: 'customer-1' }));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm initial={{
      id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-100',
      legalName: 'شرکت نمونه', displayName: 'نمونه',
    }} onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نام ویرایش‌شده' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/vendor/customers/customer-1', expect.objectContaining({
      method: 'PUT',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-edit-ok' },
      body: JSON.stringify({
        customerNumber: 'C-100', legalName: 'شرکت نمونه', displayName: 'نام ویرایش‌شده', rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('keeps existing record values in the inputs when editing starts', () => {
    render(<CustomerForm initial={{
      id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-100',
      legalName: 'شرکت نمونه', displayName: 'نمونه',
    }} onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByLabelText('شماره مشتری')).toHaveValue('C-100');
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت نمونه');
    expect(screen.getByLabelText('نام نمایشی')).toHaveValue('نمونه');
  });

  it('shows a stable duplicate-number conflict without exposing server details', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-create' }))
      .mockResolvedValueOnce(response({ error: 'customer_number_exists', detail: 'database internals' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-100' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('این شماره مشتری قبلاً ثبت شده است.');
    expect(screen.queryByText('database internals')).not.toBeInTheDocument();
  });

  it('explains invalid payload rejections without exposing server internals', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-invalid' }))
      .mockResolvedValueOnce(response({ error: 'invalid_customer', detail: 'sql trace' }, 400));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-400' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات مشتری معتبر نیست؛ فیلدها را بررسی کنید.');
    expect(screen.queryByText('sql trace')).not.toBeInTheDocument();
  });

  it('asks for re-authentication when the session is no longer valid', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-expired' }))
      .mockResolvedValueOnce(response({}, 401));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-401' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.');
  });

  it('does not submit a mutation when the antiforgery token is missing', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn().mockResolvedValueOnce(response({}));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-300' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('توکن امنیتی در پاسخ سرور وجود ندارد.');
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('shows an authorization message when the server rejects customer management', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-denied' }))
      .mockResolvedValueOnce(response({ error: 'forbidden' }, 403));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-200' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('حساب شما مجوز مدیریت مشتریان را ندارد.');
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('sends the current RowVersion when editing and explains stale conflicts', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-edit' }))
      .mockResolvedValueOnce(response({ error: 'stale_row_version' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm initial={{
      id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-100',
      legalName: 'شرکت نمونه', displayName: 'نمونه',
    }} onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نام جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات مشتری تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/vendor/customers/customer-1', expect.objectContaining({
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-edit' },
      body: JSON.stringify({
        customerNumber: 'C-100', legalName: 'شرکت نمونه', displayName: 'نام جدید', rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('does not start a second mutation while a save is already in flight', async () => {
    const onSaved = vi.fn();
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-busy' }))
      .mockImplementationOnce(() => gate.then(() => response({ id: 'customer-1' }, 201)));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-500' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });

    const submit = screen.getByRole('button', { name: 'ثبت مشتری' });
    fireEvent.click(submit);
    await waitFor(() => expect(submit).toBeDisabled());

    // A second click on the disabled/locked button must not queue another request.
    fireEvent.click(submit);
    release();

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(onSaved).toHaveBeenCalledOnce();
  });

  it('marks required fields and wires hints and errors for assistive technology', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByLabelText('شماره مشتری')).toBeRequired();
    expect(screen.getByLabelText('نام حقوقی')).toBeRequired();
    expect(screen.getByLabelText('نام نمایشی')).toBeRequired();
    expect(screen.getByLabelText('شماره مشتری')).toHaveAttribute('aria-describedby', 'customer-number-hint');
    expect(screen.getByLabelText('نام حقوقی')).toHaveAttribute('aria-describedby', 'customer-legal-name-hint');
    expect(screen.getByLabelText('نام نمایشی')).toHaveAttribute('aria-describedby', 'customer-display-name-hint');
    expect(document.getElementById('customer-number-hint')).toBeInTheDocument();
    expect(document.getElementById('customer-legal-name-hint')).toBeInTheDocument();
    expect(document.getElementById('customer-display-name-hint')).toBeInTheDocument();
    expect(screen.getByText(/الزامی/)).toBeInTheDocument();
  });
});
