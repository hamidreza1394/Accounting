import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { CustomerForm } from './CustomerForm';
import { ContractForm } from './ContractForm';
import { InstallationForm } from './InstallationForm';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

function disclosureToggle() {
  return screen.getByRole('button', { name: /اطلاعات تکمیلی/ });
}

describe('CustomerForm progressive disclosure and guards (PR-C)', () => {
  it('shows only the essential fields first and preserves optional values across toggling', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);

    // Essential fields stay visible; optional ones start collapsed but mounted.
    expect(screen.getByLabelText('نام حقوقی')).toBeVisible();
    expect(screen.getByLabelText('نام رابط (اختیاری)')).not.toBeVisible();
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'false');

    fireEvent.click(disclosureToggle());
    fireEvent.change(screen.getByLabelText('نام رابط (اختیاری)'), { target: { value: 'علی رضایی' } });
    fireEvent.click(disclosureToggle());
    expect(screen.getByLabelText('نام رابط (اختیاری)')).not.toBeVisible();
    // The closed header summarizes what is already filled.
    expect(screen.getByText('۱ مورد تکمیل شده')).toBeInTheDocument();

    fireEvent.click(disclosureToggle());
    expect(screen.getByLabelText('نام رابط (اختیاری)')).toHaveValue('علی رضایی');
  });

  it('opens the section automatically when the server rejects a hidden field', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ error: 'invalid_customer', field: 'email', reason: 'too_long' }, 400));
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.click(screen.getByLabelText('حقوقی'));
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'false');

    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری' }));

    // The field error appears first; the disclosure then reveals the hidden field automatically.
    await screen.findByText('ایمیل بیش از اندازهٔ مجاز است.');
    await waitFor(() => expect(screen.getByText('ایمیل بیش از اندازهٔ مجاز است.')).toBeVisible());
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'true');
  });

  it('sends exactly one mutation when submit is fired twice in the same tick', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'customer-9', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    const onSaved = vi.fn();

    render(<CustomerForm onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.click(screen.getByLabelText('حقوقی'));
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.change(screen.getByLabelText('نام نمایشی'), { target: { value: 'نمونه' } });

    const form = screen.getByRole('button', { name: 'ثبت مشتری' }).closest('form')!;
    fireEvent.submit(form);
    fireEvent.submit(form);

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    const posts = fetchMock.mock.calls.filter(([, init]) => (init as RequestInit | undefined)?.method === 'POST');
    expect(posts).toHaveLength(1);
  });

  it('guards the browser exit only while the form has unsaved edits', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);

    let event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);

    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
  });

  it('keeps the form and its fields in RTL Persian', () => {
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByLabelText('نام حقوقی').closest('[dir="rtl"]')).not.toBeNull();
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveTextContent('اطلاعات تکمیلی');
  });
});

describe('ContractForm inline validation and guards (PR-C)', () => {
  it('shows the reversed-date error inline next to the field and blocks save', () => {
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-1' } });
    fireEvent.change(screen.getByLabelText('تاریخ پایان (اختیاری)'), { target: { value: '1406/08/04' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1407/08/05' } });

    expect(screen.getByText('تاریخ پایان نباید پیش از تاریخ شروع باشد.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'ثبت قرارداد' })).toBeDisabled();
  });

  it('opens the disclosure when a restored draft carries an error in a hidden field', () => {
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={vi.fn()}
      initialDraft={{
        customerId: 'customer-1', contractNumber: 'CTR-2', startsAtUtc: '2026-10-27', endsAtUtc: '2027-10-26',
        currencyCode: 'IRR', title: '', contractType: '', signedAtUtc: '2028-01-01', amount: '', notes: '', touched: false,
      }} />);

    // The signing date sits in the collapsed «اطلاعات تکمیلی» section; its error must reveal it.
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByText('تاریخ امضا نباید پس از تاریخ پایان قرارداد باشد.')).toBeVisible();
    expect(screen.getByRole('button', { name: 'ثبت قرارداد' })).toBeDisabled();
  });

  it('sends exactly one mutation when submit is fired twice in the same tick', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ requestToken: 'csrf' }))
      .mockResolvedValueOnce(response({ id: 'contract-9', rowVersion: 'AQ==' }, 201));
    vi.stubGlobal('fetch', fetchMock);
    const onSaved = vi.fn();

    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });

    const form = screen.getByRole('button', { name: 'ثبت قرارداد' }).closest('form')!;
    fireEvent.submit(form);
    fireEvent.submit(form);

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    const posts = fetchMock.mock.calls.filter(([, init]) => (init as RequestInit | undefined)?.method === 'POST');
    expect(posts).toHaveLength(1);
  });

  it('ignores a retained draft that belongs to a different fixed customer', () => {
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-B', label: 'C-002' }}
      onCancel={vi.fn()} onSaved={vi.fn()}
      initialDraft={{
        customerId: 'customer-A', contractNumber: 'CTR-OTHER', startsAtUtc: '2026-10-27', endsAtUtc: '2027-10-26',
        currencyCode: 'EUR', title: 'قرارداد مشتری دیگر', contractType: '', signedAtUtc: '', amount: '999', notes: '', touched: true,
      }} />);

    // The foreign draft must not leak: the form starts from its own defaults, not the other customer's values.
    expect(screen.getByLabelText('شماره قرارداد')).toHaveValue('');
    expect(screen.getByLabelText('عنوان قرارداد (اختیاری)')).toHaveValue('');
    expect(screen.getByLabelText('مبلغ قرارداد (اختیاری)')).toHaveValue('');
  });

  it('keeps the contract amount visible outside the collapsible section', () => {
    render(<ContractForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByLabelText('مبلغ قرارداد (اختیاری)')).toBeVisible();
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'false');
  });
});

describe('InstallationForm hidden-field validation (PR-C)', () => {
  it('reveals the section, shows the inline error and blocks submit for an invalid hidden metadata field', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<InstallationForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'false');
    // Fill every required field first: the submit button must be enabled, so the click really
    // reaches the `domainError` guard instead of being swallowed by a disabled button.
    fireEvent.change(screen.getByLabelText('نام نصب'), { target: { value: 'Main server' } });
    fireEvent.click(screen.getAllByRole('radio')[0]!);
    fireEvent.change(screen.getByLabelText('دامنه (اختیاری)'), { target: { value: 'bad host.example' } });

    // The failing field is hidden by default: its error must reveal the section, not hide the cause.
    expect(disclosureToggle()).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByText('این مقدار نباید شامل فاصله یا نیم‌فاصله باشد.')).toBeVisible();

    const submit = screen.getByRole('button', { name: /ثبت/ });
    expect(submit).toBeEnabled();
    fireEvent.click(submit);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('rejects a zero-width non-joiner (half-space) in the domain and hostname but keeps app-server valid', () => {
    vi.stubGlobal('fetch', vi.fn());
    render(<InstallationForm canReadCustomers fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);
    const hostname = screen.getByLabelText('نام میزبان (Hostname) (اختیاری)');

    fireEvent.change(hostname, { target: { value: 'app-server' } });
    expect(screen.queryByText('این مقدار نباید شامل فاصله یا نیم‌فاصله باشد.')).toBeNull();

    fireEvent.change(hostname, { target: { value: 'app\u200cserver' } });
    expect(screen.getByText('این مقدار نباید شامل فاصله یا نیم‌فاصله باشد.')).toBeVisible();
  });
});
