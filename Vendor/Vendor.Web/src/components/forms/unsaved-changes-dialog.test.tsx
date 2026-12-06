import { useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { UnsavedChangesDialog, useUnsavedNavigationGuard } from './unsaved-changes-dialog';
import { clearUnsavedChanges, setUnsavedDirty } from '@/lib/unsavedChanges';

afterEach(() => {
  cleanup();
  clearUnsavedChanges();
});

function Harness({ onConfirm = vi.fn(), onCancel = vi.fn() }: { onConfirm?: () => void; onCancel?: () => void }) {
  const [open, setOpen] = useState(false);
  return <>
    <button type="button" onClick={() => setOpen(true)}>باز کردن</button>
    <button type="button">دکمهٔ بیرون از پنجره</button>
    <UnsavedChangesDialog open={open} message="پیام آزمون"
      onConfirm={() => { setOpen(false); onConfirm(); }} onCancel={() => { setOpen(false); onCancel(); }} />
  </>;
}

describe('UnsavedChangesDialog focus management', () => {
  it('moves focus to the safe action, traps Tab / Shift+Tab, cancels on Escape and restores focus', async () => {
    const user = userEvent.setup();
    const onCancel = vi.fn();
    render(<Harness onCancel={onCancel} />);

    const opener = screen.getByRole('button', { name: 'باز کردن' });
    await user.click(opener);
    const stay = screen.getByRole('button', { name: 'ماندن و بررسی' });
    const close = screen.getByRole('button', { name: 'بستن پنجره' });
    const proceed = screen.getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' });
    const outside = screen.getByRole('button', { name: 'دکمهٔ بیرون از پنجره' });

    // Focus lands on the safe default, not on the destructive action.
    expect(stay).toHaveFocus();

    // Tab cycles inside the dialog and never reaches the page behind it.
    await user.tab();
    expect(proceed).toHaveFocus();
    await user.tab();
    expect(close).toHaveFocus();
    await user.tab();
    expect(close).not.toHaveFocus();
    expect(outside).not.toHaveFocus();
    expect(stay.closest('[role="dialog"]')!.contains(document.activeElement)).toBe(true);

    await user.tab({ shift: true });
    expect(stay.closest('[role="dialog"]')!.contains(document.activeElement)).toBe(true);
    expect(outside).not.toHaveFocus();

    // Escape maps to cancel, and focus returns to the control that opened the dialog.
    await user.keyboard('{Escape}');
    expect(onCancel).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(opener).toHaveFocus();
  });

  it('wraps Shift+Tab from the first control to the last one', async () => {
    const user = userEvent.setup();
    render(<Harness />);
    await user.click(screen.getByRole('button', { name: 'باز کردن' }));
    const close = screen.getByRole('button', { name: 'بستن پنجره' });
    // Header close button is the first focusable control; stay is autofocused after it.
    close.focus();
    await user.tab({ shift: true });
    expect(screen.getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' })).toHaveFocus();
  });
});

describe('leave confirmation (interaction)', () => {
  function Host({ nested, navigate }: { nested?: boolean; navigate: () => void }) {
    const outer = useUnsavedNavigationGuard();
    const inner = useUnsavedNavigationGuard();
    return <>
      <button type="button" onClick={() => outer.guard(() => (nested ? inner.guard(navigate) : navigate()))}>برو</button>
      <UnsavedChangesDialog open={outer.pending} message={outer.message} onConfirm={outer.confirm} onCancel={outer.cancel} />
      <UnsavedChangesDialog open={inner.pending} message="تأیید دوم" onConfirm={inner.confirm} onCancel={inner.cancel} />
    </>;
  }

  it('does not navigate when the user stays, and navigates exactly once after one confirmation', async () => {
    const user = userEvent.setup();
    const navigate = vi.fn();
    setUnsavedDirty('form-a', true);
    render(<Host navigate={navigate} />);

    await user.click(screen.getByRole('button', { name: 'برو' }));
    expect(navigate).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'ماندن و بررسی' }));
    expect(navigate).not.toHaveBeenCalled();
    expect(screen.queryByRole('dialog')).toBeNull();

    await user.click(screen.getByRole('button', { name: 'برو' }));
    await user.click(screen.getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    expect(navigate).toHaveBeenCalledTimes(1);
  });

  it('asks only once when a confirmed navigation passes through a second guard', async () => {
    const user = userEvent.setup();
    const navigate = vi.fn();
    setUnsavedDirty('form-a', true);
    render(<Host nested navigate={navigate} />);

    await user.click(screen.getByRole('button', { name: 'برو' }));
    await user.click(screen.getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));

    // One confirmation approves the whole navigation: no second dialog, one navigation.
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(navigate).toHaveBeenCalledTimes(1);
  });

  it('still warns for an independent navigation after the approved one finished', async () => {
    const user = userEvent.setup();
    const navigate = vi.fn();
    setUnsavedDirty('form-a', true);
    render(<Host navigate={navigate} />);

    await user.click(screen.getByRole('button', { name: 'برو' }));
    await user.click(screen.getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    await user.click(screen.getByRole('button', { name: 'برو' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(navigate).toHaveBeenCalledTimes(1);
  });
});
