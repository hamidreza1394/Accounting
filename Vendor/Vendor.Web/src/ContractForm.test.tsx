import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ContractForm } from './ContractForm';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const customerPage = {
  items: [{ id: 'customer-1', customerNumber: 'C-001', displayName: 'شرکت نمونه' }],
  page: 1, pageSize: 100, totalCount: 1, totalPages: 1,
  hasPreviousPage: false, hasNextPage: false,
};

describe('Vendor contract form', () => {
  it('places Save and Cancel in the shared sticky action bar inside the form', () => {
    const { container } = render(<ContractForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    const bar = container.querySelector('form .fn-form-actions') as HTMLElement;
    expect(bar).not.toBeNull();
    expect(bar).toContainElement(screen.getByRole('button', { name: 'ثبت قرارداد' }));
    expect(bar).toContainElement(screen.getByRole('button', { name: 'انصراف' }));
  });

  it('keeps native browser constraint validation enabled', () => {
    render(<ContractForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت قرارداد' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('creates a Draft contract with a real customer, UTC dates, and a fresh antiforgery token', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response(customerPage))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-contract' }))
      .mockResolvedValueOnce(response({ id: 'contract-1', status: 'Draft' }, 201));
    vi.stubGlobal('fetch', fetchMock);

    render(<ContractForm canReadCustomers onCancel={vi.fn()} onSaved={onSaved} />);
    const customerSelect = await screen.findByRole('combobox', { name: 'مشتری تجاری' });
    await waitFor(() => expect(customerSelect).toHaveValue('customer-1'));
    expect(await screen.findByRole('combobox', { name: 'ارز قرارداد' })).toHaveValue('IRR');
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-001' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
    fireEvent.change(screen.getByLabelText('تاریخ پایان (اختیاری)'), { target: { value: '1406/08/04' } });
    fireEvent.change(await screen.findByRole('combobox', { name: 'ارز قرارداد' }), { target: { value: 'IRR' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت قرارداد' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenNthCalledWith(2, '/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    expect(fetchMock).toHaveBeenNthCalledWith(3, '/api/vendor/contracts/', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-contract' },
      body: JSON.stringify({
        customerId: 'customer-1',
        contractNumber: 'CTR-001',
        startsAtUtc: '2026-10-27T00:00:00.000Z',
        endsAtUtc: '2027-10-26T00:00:00.000Z',
        currencyCode: 'IRR',
        title: null, contractType: null, signedAtUtc: null, amount: null, notes: null,
      }),
    }));
  });

  it('preserves an existing currency outside the common quick-select list', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({
      customerNumber: 'C-001', displayName: 'شرکت نمونه',
    })));

    render(<ContractForm initial={{
      id: 'contract-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      contractNumber: 'CTR-001', startsAtUtc: '2026-01-01T00:00:00Z', endsAtUtc: '',
      currencyCode: 'CAD', status: 'Draft',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    const currencySelect = await screen.findByRole('combobox', { name: 'ارز قرارداد' });
    expect(currencySelect).toHaveValue('CAD');
    expect(screen.getByRole('option', { name: 'ارز فعلی ثبت‌شده (CAD)' })).toBeInTheDocument();
  });

  it('does not allow creation without customer-read permission or with reversed dates', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<ContractForm canReadCustomers={false} onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByRole('alert')).toHaveTextContent('برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.');
    expect(screen.getByRole('button', { name: 'ثبت قرارداد' })).toBeDisabled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('sends the existing RowVersion when editing and explains stale conflicts', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-contract-edit' }))
      .mockResolvedValueOnce(response({ error: 'stale_row_version' }, 409));
    vi.stubGlobal('fetch', fetchMock);

    render(<ContractForm initial={{
      id: 'contract-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      contractNumber: 'CTR-001', startsAtUtc: '2026-01-01T00:00:00Z', endsAtUtc: '',
      currencyCode: 'IRR', status: 'Draft',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-002' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('قرارداد تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
    expect(fetchMock).toHaveBeenNthCalledWith(3, '/api/vendor/contracts/contract-1', expect.objectContaining({
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-contract-edit' },
      body: JSON.stringify({
        contractNumber: 'CTR-002',
        startsAtUtc: '2026-01-01T00:00:00.000Z',
        endsAtUtc: null,
        currencyCode: 'IRR',
        title: null, contractType: null, signedAtUtc: null, amount: null, notes: null,
        rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('sends the optional title, type, signing date, amount and notes with Persian digits normalized', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'contract-9', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);

    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001 — شرکت نمونه' }}
      onCancel={vi.fn()} onSaved={onSaved} />);
    expect(screen.getByText('C-001 — شرکت نمونه')).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'مشتری تجاری' })).not.toBeInTheDocument();
    // The optional fields live inside the «اطلاعات تکمیلی» disclosure (PR-C); open it first.
    fireEvent.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
    fireEvent.change(screen.getByLabelText('عنوان قرارداد (اختیاری)'), { target: { value: ' قرارداد فروش ' } });
    fireEvent.change(screen.getByRole('combobox', { name: 'نوع قرارداد (اختیاری)' }), { target: { value: 'Sale' } });
    fireEvent.change(screen.getByLabelText('تاریخ امضا (اختیاری)'), { target: { value: '۱۴۰۵/۰۸/۰۱' } });
    fireEvent.change(screen.getByLabelText('مبلغ قرارداد (اختیاری)'), { target: { value: '۱٬۲۵۰٬۰۰۰' } });
    fireEvent.change(screen.getByLabelText('یادداشت قرارداد (اختیاری)'), { target: { value: 'یادداشت' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت قرارداد' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledWith({ id: 'contract-9', rowVersion: 'AQ==' }));
    const body = JSON.parse(String((fetchMock.mock.calls[1]![1] as RequestInit).body));
    expect(body).toMatchObject({
      customerId: 'customer-1', contractNumber: 'CTR-9', title: 'قرارداد فروش', contractType: 'Sale',
      signedAtUtc: '2026-10-23T00:00:00.000Z', amount: '1250000', notes: 'یادداشت',
    });
  });

  it('rejects a negative or malformed amount before sending', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }} onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
    fireEvent.change(screen.getByLabelText('مبلغ قرارداد (اختیاری)'), { target: { value: '-5' } });
    expect(screen.getByText('مبلغ معتبر نیست.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت قرارداد' }));
    expect(await screen.findByText('مبلغ قرارداد باید عددی بزرگ‌تر یا مساوی صفر با حداکثر دو رقم اعشار باشد.')).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
  });
  it('sends an amount beyond double precision as an exact string, never through a JS number', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'contract-10', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }} onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-10' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
    fireEvent.change(screen.getByLabelText('مبلغ قرارداد (اختیاری)'), { target: { value: '9007199254740993.01' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت قرارداد' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    const rawBody = String((fetchMock.mock.calls[1]![1] as RequestInit).body);
    expect(rawBody).toContain('"amount":"9007199254740993.01"');
    expect(JSON.parse(rawBody).amount).toBe('9007199254740993.01');
  });

  it('rejects more than two fractional digits instead of rounding', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }} onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
    fireEvent.change(screen.getByLabelText('مبلغ قرارداد (اختیاری)'), { target: { value: '12.345' } });
    expect(screen.getByText('مبلغ معتبر نیست.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ثبت قرارداد' }));
    expect(await screen.findByText('مبلغ قرارداد باید عددی بزرگ‌تر یا مساوی صفر با حداکثر دو رقم اعشار باشد.')).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it.each([
    ['exact server string', '1250000.50', '1250000.50'],
    ['legacy JSON number', 1250000, '1250000'],
  ])('prefills the amount from a %s', (_label, initialAmount, expected) => {
    render(<ContractForm canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()}
      initial={{ id: 'c1', customerId: 'customer-1', contractNumber: 'CTR-1', startsAtUtc: '2026-10-01', endsAtUtc: '',
        currencyCode: 'IRR', rowVersion: 'AQ==', amount: initialAmount as never }} />);
    expect(screen.getByLabelText('مبلغ قرارداد (اختیاری)')).toHaveValue(expected);
  });

  it('blocks Save while an optional date holds invalid text and works after fixing or clearing it', () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({ customerNumber: 'C-001', displayName: 'شرکت نمونه' })));
    render(<ContractForm initial={{
      id: 'contract-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=',
      contractNumber: 'CTR-001', startsAtUtc: '2026-01-01T00:00:00Z', endsAtUtc: '',
      currencyCode: 'IRR', status: 'Draft',
    }} canReadCustomers onCancel={vi.fn()} onSaved={vi.fn()} />);

    const save = screen.getByRole('button', { name: 'ذخیره تغییرات' });
    const signed = screen.getByLabelText('تاریخ امضا (اختیاری)');
    expect(save).toBeEnabled();

    fireEvent.change(signed, { target: { value: '1405/13/40' } });
    expect(save).toBeDisabled();
    fireEvent.change(signed, { target: { value: '1405/02/03' } });
    expect(save).toBeEnabled();
    fireEvent.change(signed, { target: { value: 'خراب' } });
    expect(save).toBeDisabled();
    fireEvent.change(signed, { target: { value: '' } });
    expect(save).toBeEnabled();
  });
});
