import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import axe from 'axe-core';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { VendorSetupWelcome } from './VendorSetupWelcome';
import { VendorAuthShell } from './VendorAuthShell';

async function expectNoAxeViolations(container: HTMLElement) {
  const results = await axe.run(container, {
    // jsdom has no layout/pixel colors; contrast is checked in the real browser.
    rules: { 'color-contrast': { enabled: false } },
  });
  expect(results.violations).toEqual([]);
}

afterEach(() => cleanup());

describe('VendorSetupWelcome', () => {
  it('shows the three real setup steps and starts the wizard only through onStart', async () => {
    const onStart = vi.fn();
    const onSwitchToSignIn = vi.fn();
    const { container } = render(
      <VendorSetupWelcome canBootstrap onStart={onStart} onSwitchToSignIn={onSwitchToSignIn} />,
    );

    expect(screen.getByRole('heading', { level: 1, name: 'به فرانو خوش آمدید' })).toBeInTheDocument();
    const progress = screen.getByRole('list', { name: 'مراحل راه‌اندازی' });
    expect(within(progress).getAllByRole('listitem')).toHaveLength(3);
    expect(within(progress).getAllByRole('listitem')[0]).toHaveAttribute('aria-current', 'step');
    const steps = screen.getByRole('list', { name: 'شرح مراحل راه‌اندازی' });
    expect(within(steps).getByText('مشخصات مدیر مرکزی')).toBeInTheDocument();
    expect(within(steps).getByText('امنیت و احراز دومرحله‌ای')).toBeInTheDocument();
    expect(within(steps).getByText('ثبت نهایی و ممیزی')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /راه‌اندازی اولیه فرانو/ }));
    expect(onStart).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به صفحهٔ ورود مدیران' }));
    expect(onSwitchToSignIn).toHaveBeenCalledTimes(1);

    await expectNoAxeViolations(container);
  });

  it('keeps the start button disabled and shows the operator-secret warning when bootstrap is not allowed', () => {
    const onStart = vi.fn();
    render(<VendorSetupWelcome canBootstrap={false} onStart={onStart} onSwitchToSignIn={vi.fn()} />);

    const start = screen.getByRole('button', { name: /راه‌اندازی اولیه فرانو/ });
    expect(start).toBeDisabled();
    fireEvent.click(start);
    expect(onStart).not.toHaveBeenCalled();
    expect(screen.getByText('نیازمند تنظیم راز اپراتوری محیط عملیاتی')).toBeInTheDocument();
    expect(screen.getByText('FARANO_VENDOR_Bootstrap__Secret')).toBeInTheDocument();
  });
});

describe('shared vendor brand panel', () => {
  it('renders the same brand panel on the welcome screen and on task pages', () => {
    const { unmount } = render(
      <VendorSetupWelcome canBootstrap onStart={vi.fn()} onSwitchToSignIn={vi.fn()} />,
    );
    const welcomeBrand = screen.getByRole('complementary', { name: 'معرفی مرکز کنترل فرانو' }).textContent;
    unmount();

    render(
      <VendorAuthShell eyebrow="e" title="عنوان صفحه" subtitle="s">
        <p>محتوای اختصاصی صفحه</p>
      </VendorAuthShell>,
    );
    const shellBrand = screen.getByRole('complementary', { name: 'معرفی مرکز کنترل فرانو' });
    expect(shellBrand.textContent).toBe(welcomeBrand);
    expect(within(shellBrand).getByText('مرکز کنترل فرانو')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'عنوان صفحه' })).toBeInTheDocument();
    expect(screen.getByText('محتوای اختصاصی صفحه')).toBeInTheDocument();
  });
});
