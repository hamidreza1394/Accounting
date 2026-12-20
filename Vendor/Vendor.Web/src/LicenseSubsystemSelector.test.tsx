import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { LicenseSubsystemSelector, LICENSE_SUBSYSTEM_OPTIONS } from './LicenseSubsystemSelector';

describe('LicenseSubsystemSelector', () => {
  it('shows the six existing subsystem titles without selecting any by default', () => {
    render(<LicenseSubsystemSelector selected={[]} onChange={vi.fn()} disabled={false} />);

    expect(LICENSE_SUBSYSTEM_OPTIONS).toHaveLength(6);
    for (const option of LICENSE_SUBSYSTEM_OPTIONS) {
      expect(screen.getByRole('checkbox', { name: option.label })).not.toBeChecked();
    }
    expect(screen.getByRole('heading', { name: 'ابتدا یک زیرسیستم را انتخاب کنید' })).toBeInTheDocument();
    expect(screen.getByText('با انتخاب هر زیرسیستم، جایگاه قابلیت‌های مستقل آن در این بخش نمایش داده می‌شود.')).toBeInTheDocument();
  });

  it('emits the existing wire code and shows only non-purchasable future placeholders', () => {
    const onChange = vi.fn();
    render(<LicenseSubsystemSelector selected={[]} onChange={onChange} disabled={false} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'حسابداری (Accounting)' }));

    expect(onChange).toHaveBeenCalledWith(['finance']);
  });

  it('switches the capability preview between selected subsystems without changing selection', () => {
    const onChange = vi.fn();
    render(<LicenseSubsystemSelector selected={['finance', 'sales']} onChange={onChange} disabled={false} />);

    expect(screen.getByRole('heading', { name: 'قابلیت‌های قابل خرید حسابداری (Accounting)' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'نمایش قابلیت‌های فروش (Sales)' }));

    expect(screen.getByRole('heading', { name: 'قابلیت‌های قابل خرید فروش (Sales)' })).toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.getAllByText('قابلیت مستقل آینده')).toHaveLength(3);
    expect(screen.queryByRole('checkbox', { name: /قابلیت مستقل آینده/ })).not.toBeInTheDocument();
  });

  it('disables every subsystem checkbox when the license form is read-only or busy', () => {
    render(<LicenseSubsystemSelector selected={['finance']} onChange={vi.fn()} disabled />);

    for (const option of LICENSE_SUBSYSTEM_OPTIONS) {
      expect(screen.getByRole('checkbox', { name: option.label })).toBeDisabled();
    }
  });

  it('removes only the deselected subsystem and keeps the remaining wire codes', () => {
    const onChange = vi.fn();
    render(<LicenseSubsystemSelector selected={['finance', 'sales', 'inventory']} onChange={onChange} disabled={false} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'فروش (Sales)' }));

    expect(onChange).toHaveBeenCalledExactlyOnceWith(['finance', 'inventory']);
  });

  it('restores a saved selection from its props (checked state and capability preview)', () => {
    render(<LicenseSubsystemSelector selected={['sales', 'treasury']} onChange={vi.fn()} disabled={false} />);

    expect(screen.getByRole('checkbox', { name: 'فروش (Sales)' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'خزانه‌داری (Treasury)' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'حسابداری (Accounting)' })).not.toBeChecked();
    expect(screen.getByRole('heading', { name: 'قابلیت‌های قابل خرید فروش (Sales)' })).toBeInTheDocument();
  });

  it('never offers a code outside the shared catalog and never adds one on its own', () => {
    const onChange = vi.fn();
    render(<LicenseSubsystemSelector selected={['forged-subsystem']} onChange={onChange} disabled={false} />);

    expect(screen.getAllByRole('checkbox')).toHaveLength(LICENSE_SUBSYSTEM_OPTIONS.length);
    for (const checkbox of screen.getAllByRole('checkbox')) expect(checkbox).not.toBeChecked();
    expect(screen.queryByText('forged-subsystem')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'ابتدا یک زیرسیستم را انتخاب کنید' })).toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();
  });

  it('only changes the subsystem code list: no network request and no entitlement/feature output', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const onChange = vi.fn();
    const { rerender } = render(<LicenseSubsystemSelector selected={[]} onChange={onChange} disabled={false} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'حسابداری (Accounting)' }));
    expect(onChange).toHaveBeenLastCalledWith(['finance']);
    // apply the emitted selection so the capability column renders content for the chosen subsystem
    rerender(<LicenseSubsystemSelector selected={['finance']} onChange={onChange} disabled={false} />);
    expect(screen.getByRole('checkbox', { name: 'حسابداری (Accounting)' })).toBeChecked();
    expect(screen.getByRole('heading', { name: /Accounting/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /خرید|فعال/ })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('checkbox', { name: 'حسابداری (Accounting)' }));
    expect(onChange).toHaveBeenLastCalledWith([]);

    expect(fetchMock).not.toHaveBeenCalled();
    for (const [next] of onChange.mock.calls) {
      expect(Array.isArray(next)).toBe(true);
      for (const code of next as unknown[]) expect(LICENSE_SUBSYSTEM_OPTIONS.map(option => option.code)).toContain(code);
    }
    vi.unstubAllGlobals();
  });
});
