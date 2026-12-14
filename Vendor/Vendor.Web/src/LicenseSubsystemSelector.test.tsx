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
});
