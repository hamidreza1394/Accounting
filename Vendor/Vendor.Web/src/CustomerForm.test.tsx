import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { CustomerForm } from './CustomerForm';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const emptyProfile = {
  nationalId: null, registrationNumber: null, economicCode: null, nationalCode: null,
  contactName: null, contactTitle: null, phone: null, mobile: null, email: null, financeEmail: null, supportEmail: null,
  country: null, province: null, city: null, address: null, postalCode: null, sitePhone: null,
  notes: null, referralSource: null,
};

function postedBody(fetchMock: ReturnType<typeof vi.fn>) {
  const call = fetchMock.mock.calls.find(([, init]) => (init as RequestInit | undefined)?.method === 'POST' || (init as RequestInit | undefined)?.method === 'PUT');
  return call ? JSON.parse(String((call[1] as RequestInit).body)) : undefined;
}

function fillRequired(type: 'حقوقی' | 'حقیقی' = 'حقوقی') {
  fireEvent.click(screen.getByLabelText(type));
  fireEvent.change(screen.getByLabelText(type === 'حقوقی' ? 'نام حقوقی' : 'نام و نام خانوادگی'), { target: { value: 'شرکت نمونه' } });
  fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
}

describe('Vendor customer form', () => {
  it('keeps native browser constraint validation enabled', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت مشتری' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('keeps Save, Cancel and the form error together in the shared sticky action bar', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(response({})));
    const { container } = render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    const bar = container.querySelector('form .fn-form-actions') as HTMLElement;
    expect(bar).not.toBeNull();
    expect(bar).toContainElement(screen.getByRole('button', { name: 'ثبت مشتری' }));
    expect(bar).toContainElement(screen.getByRole('button', { name: 'انصراف' }));

    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));
    expect(bar).toContainElement(await screen.findByRole('alert'));
  });

  it('creates a commercial customer with a fresh antiforgery token and returns the new id', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-create' }))
      .mockResolvedValueOnce(response({ id: 'customer-1', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-100' } });
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(onSaved).toHaveBeenCalledWith({ id: 'customer-1', rowVersion: 'AQ==' });
    expect(fetchMock).toHaveBeenNthCalledWith(1, '/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/vendor/customers/', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-create' },
      body: JSON.stringify({
        customerNumber: 'C-100', legalName: 'شرکت نمونه', displayName: 'نمونه', customerType: 'Legal', ...emptyProfile,
      }),
    }));
  });

  it('allows a blank customer number on create and explains that the server generates it', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'customer-2' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    const onSaved = vi.fn();
    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);

    expect(screen.getByText('در صورت خالی‌بودن خودکار ساخته می‌شود (مثلاً CUS-0001).')).toBeInTheDocument();
    expect(screen.getByLabelText('شماره مشتری')).not.toBeRequired();
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(postedBody(fetchMock).customerNumber).toBe('');
  });

  it('defaults the display name to the legal name until the operator edits it', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت الف' } });
    expect(screen.getByLabelText('نام نمایشی')).toHaveValue('شرکت الف');
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'الف' } });
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت الف ب' } });
    expect(screen.getByLabelText('نام نمایشی')).toHaveValue('الف');
  });

  it('shows identifiers conditionally on the customer type and marks optional fields', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.queryByLabelText('شناسهٔ ملی (اختیاری)')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('کد ملی (اختیاری)')).not.toBeInTheDocument();
    expect(screen.getByText('برای ورود شناسه‌ها ابتدا نوع مشتری را انتخاب کنید.')).toBeInTheDocument();

    fireEvent.click(screen.getByLabelText('حقوقی'));
    expect(screen.getByLabelText('شناسهٔ ملی (اختیاری)')).toBeInTheDocument();
    expect(screen.getByLabelText('شمارهٔ ثبت (اختیاری)')).toBeInTheDocument();
    expect(screen.getByLabelText('کد اقتصادی (اختیاری)')).toBeInTheDocument();
    expect(screen.queryByLabelText('کد ملی (اختیاری)')).not.toBeInTheDocument();
    expect(screen.getByLabelText('نام حقوقی')).toBeRequired();

    fireEvent.click(screen.getByLabelText('حقیقی'));
    expect(screen.getByLabelText('کد ملی (اختیاری)')).toBeInTheDocument();
    expect(screen.queryByLabelText('شناسهٔ ملی (اختیاری)')).not.toBeInTheDocument();
    expect(screen.getByLabelText('نام و نام خانوادگی')).toBeInTheDocument();
    for (const label of ['ایمیل (اختیاری)', 'موبایل (اختیاری)', 'استان (اختیاری)', 'کد پستی (اختیاری)', 'یادداشت (اختیاری)', 'نحوهٔ آشنایی (اختیاری)']) {
      expect(screen.getByLabelText(label)).not.toBeRequired();
    }
  });

  it('normalizes Persian digits and never sends identifiers of the other customer type', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'customer-3' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);

    fireEvent.click(screen.getByLabelText('حقوقی'));
    fireEvent.change(screen.getByLabelText('شناسهٔ ملی (اختیاری)'), { target: { value: '۱۲۳۴۵۶۷۸۹۰۱' } });
    fillRequired('حقیقی');
    fireEvent.change(screen.getByLabelText('کد ملی (اختیاری)'), { target: { value: '۰۰۱۳۵۴۲۴۱۹' } });
    fireEvent.change(screen.getByLabelText('کد پستی (اختیاری)'), { target: { value: '۱۲۳۴۵۶۷۸۹۰' } });
    fireEvent.change(screen.getByLabelText('موبایل (اختیاری)'), { target: { value: ' ۰۹۱۲۱۲۳۴۵۶۷ ' } });
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'CUS-۰۰۷' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    const body = postedBody(fetchMock);
    expect(body.customerType).toBe('Individual');
    expect(body.nationalCode).toBe('0013542419');
    expect(body.postalCode).toBe('1234567890');
    expect(body.mobile).toBe('09121234567');
    expect(body.customerNumber).toBe('CUS-007');
    expect(body.nationalId).toBeNull();
  });

  it('rejects an invalid national code inline before any request', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fillRequired('حقیقی');
    fireEvent.change(screen.getByLabelText('کد ملی (اختیاری)'), { target: { value: '۱۲۳۴۵۶۷۸۹۰' } });
    fireEvent.change(screen.getByLabelText('ایمیل (اختیاری)'), { target: { value: 'not-an-email' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(screen.getByText('کد ملی معتبر نیست؛ رقم کنترل آن را بررسی کنید.')).toBeInTheDocument();
    expect(screen.getByText('نشانی ایمیل معتبر نیست؛ مثال: name@example.com')).toBeInTheDocument();
    expect(screen.getByLabelText('کد ملی (اختیاری)')).toHaveAttribute('aria-invalid', 'true');
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('maps a server field validation error to the field without echoing the value', async () => {
    vi.stubGlobal('fetch', vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ error: 'invalid_customer', field: 'postalCode', reason: 'invalid' }, 400)));
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByText('کد پستی معتبر نیست.')).toBeInTheDocument();
    expect(screen.getByText('اطلاعات مشتری معتبر نیست؛ فیلدها را بررسی کنید.')).toBeInTheDocument();
  });

  it.each([
    ['customer_national_id_exists', 409, 'مشتری دیگری با همین شناسهٔ ملی ثبت شده است.'],
    ['customer_national_code_exists', 409, 'مشتری دیگری با همین کد ملی ثبت شده است.'],
    ['customer_number_immutable', 400, 'شماره مشتری پس از ثبت قابل تغییر نیست'],
  ])('maps server error %s to Persian', async (code, status, text) => {
    vi.stubGlobal('fetch', vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ error: code }, status)));
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));
    expect(await screen.findByText(new RegExp(text))).toBeInTheDocument();
  });

  it('shows a stable duplicate-number conflict without exposing server details', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-create' }))
      .mockResolvedValueOnce(response({ error: 'customer_number_exists', detail: 'database internals' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره مشتری'), { target: { value: 'C-100' } });
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect((await screen.findAllByRole('alert')).map(item => item.textContent).join(' ')).toContain('این شماره مشتری قبلاً ثبت شده است.');
    expect(screen.queryByText('database internals')).not.toBeInTheDocument();
  });

  it('does not submit a mutation when the antiforgery token is missing', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn().mockResolvedValueOnce(response({}));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fillRequired();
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
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('حساب شما مجوز مدیریت مشتریان را ندارد.');
    expect(onSaved).not.toHaveBeenCalled();
  });

  it('keeps the customer number read-only when editing, sends RowVersion and explains stale conflicts', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf-edit' }))
      .mockResolvedValueOnce(response({ error: 'stale_row_version' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm initial={{
      id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-100',
      legalName: 'شرکت نمونه', displayName: 'نمونه',
    }} onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByLabelText('شماره مشتری')).toHaveAttribute('readonly');
    expect(screen.getByText('نوع این مشتری قدیمی «نامشخص» است؛ در صورت انتخاب، ذخیره می‌شود.')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نام جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات مشتری تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/vendor/customers/customer-1', expect.objectContaining({
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-edit' },
      body: JSON.stringify({
        customerNumber: 'C-100', legalName: 'شرکت نمونه', displayName: 'نام جدید', rowVersion: 'AQIDBAUGBwg=',
        customerType: null, ...emptyProfile,
      }),
    }));
  });
});
