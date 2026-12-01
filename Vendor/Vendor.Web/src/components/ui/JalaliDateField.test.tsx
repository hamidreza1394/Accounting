import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { JalaliDateField } from '@/components/ui/JalaliDateField';

beforeEach(() => { vi.useFakeTimers({ toFake: ['Date'] }); vi.setSystemTime(new Date(2026, 11, 1, 10)); }); // 1405/09/10
afterEach(() => { cleanup(); vi.useRealTimers(); });

function Harness({ initial = '', min, onChange }: { initial?: string; min?: string; onChange?: (value: string) => void }) {
  const [value, setValue] = useState(initial);
  return <>
    <label htmlFor="date">تاریخ</label>
    <JalaliDateField id="date" value={value} min={min} onChange={next => { setValue(next); onChange?.(next); }} />
  </>;
}

async function openPicker() {
  fireEvent.click(screen.getByRole('button', { name: 'تاریخ' }));
  return screen.findByRole('dialog', { name: 'انتخاب تاریخ شمسی' });
}

describe('JalaliDateField', () => {
  it('shows the value as a Persian Jalali date and never renders a native date input', () => {
    const { container } = render(<Harness initial="2026-03-21" />);
    const trigger = screen.getByRole('button', { name: 'تاریخ' });
    expect(trigger).toHaveTextContent('۱ فروردین ۱۴۰۵');
    expect(trigger).toHaveAccessibleDescription(/۱ فروردین ۱۴۰۵/);
    expect(container.querySelector('input[type="date"]')).toBeNull();
  });

  it('opens a Jalali month with Persian digits, month/year dropdowns and previous/next navigation', async () => {
    render(<Harness initial="2026-03-21" />);
    const dialog = await openPicker();
    expect(within(dialog).getByRole('combobox', { name: 'ماه را انتخاب کنید' })).toHaveDisplayValue('فروردین');
    expect(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' })).toHaveDisplayValue('۱۴۰۵');
    expect(within(dialog).getByRole('button', { name: /۳۱-ام فروردین ۱۴۰۵/ })).toBeInTheDocument();

    fireEvent.click(within(dialog).getByRole('button', { name: 'رفتن به ماه بعد' }));
    expect(within(dialog).getByRole('combobox', { name: 'ماه را انتخاب کنید' })).toHaveDisplayValue('اردیبهشت');
    fireEvent.click(within(dialog).getByRole('button', { name: 'رفتن به ماه قبل' }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'رفتن به ماه قبل' }));
    expect(within(dialog).getByRole('combobox', { name: 'ماه را انتخاب کنید' })).toHaveDisplayValue('اسفند');
    expect(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' })).toHaveDisplayValue('۱۴۰۴');
  });

  it('jumps quickly to another year and shows a leap Esfand with 30 days', async () => {
    render(<Harness initial="2026-03-21" />);
    const dialog = await openPicker();
    fireEvent.change(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' }), { target: { value: '1408' } });
    fireEvent.change(within(dialog).getByRole('combobox', { name: 'ماه را انتخاب کنید' }), { target: { value: '11' } });
    expect(within(dialog).getByRole('button', { name: /۳۰-ام اسفند ۱۴۰۸/ })).toBeInTheDocument();
  });

  it('returns a Gregorian ISO value for the chosen Jalali day', async () => {
    const onChange = vi.fn();
    render(<Harness initial="2026-03-21" onChange={onChange} />);
    const dialog = await openPicker();
    fireEvent.click(within(dialog).getByRole('button', { name: /۱۳-ام فروردین ۱۴۰۵/ }));
    expect(onChange).toHaveBeenCalledWith('2026-04-02');
    expect(screen.getByRole('button', { name: 'تاریخ' })).toHaveTextContent('۱۳ فروردین ۱۴۰۵');
  });

  it('goes back to today without changing the value', async () => {
    const onChange = vi.fn();
    render(<Harness initial="2020-03-20" onChange={onChange} />);
    const dialog = await openPicker();
    fireEvent.click(within(dialog).getByRole('button', { name: 'برو به امروز' }));
    expect(within(dialog).getByRole('combobox', { name: 'ماه را انتخاب کنید' })).toHaveDisplayValue('آذر');
    expect(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' })).toHaveDisplayValue('۱۴۰۵');
    expect(onChange).not.toHaveBeenCalled();
  });

  it('disables days before min', async () => {
    render(<Harness initial="2026-04-04" min="2026-04-04" />);
    const dialog = await openPicker();
    expect(within(dialog).getByRole('button', { name: /۱۴-ام فروردین ۱۴۰۵/ })).toBeDisabled();
    expect(within(dialog).getByRole('button', { name: /۱۶-ام فروردین ۱۴۰۵/ })).toBeEnabled();
  });

  it('shows a placeholder when empty and is keyboard reachable', () => {
    render(<Harness />);
    const trigger = screen.getByRole('button', { name: 'تاریخ' });
    expect(trigger).toHaveTextContent('انتخاب تاریخ');
    trigger.focus();
    expect(trigger).toHaveFocus();
  });
});

describe('JalaliDateField popup behaviour', () => {
  it('closes with Escape and returns focus to the trigger', async () => {
    render(<Harness initial="2026-03-21" />);
    const dialog = await openPicker();
    expect(screen.getByRole('button', { name: 'تاریخ' })).toHaveAttribute('aria-expanded', 'true');
    fireEvent.keyDown(dialog, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تاریخ' })).toHaveFocus();
    expect(screen.getByRole('button', { name: 'تاریخ' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('closes the popup when the field becomes disabled', async () => {
    const onChange = vi.fn();
    const field = (disabled: boolean) => <>
      <label htmlFor="date">تاریخ</label>
      <JalaliDateField id="date" value="2026-03-21" onChange={onChange} disabled={disabled} />
    </>;
    const { rerender } = render(field(false));
    await openPicker();

    rerender(field(true));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تاریخ' })).toBeDisabled();
    expect(onChange).not.toHaveBeenCalled();
  });

  it('closes on an outside click and focuses the selected day when opened', async () => {
    render(<><Harness initial="2026-03-21" /><p>بیرون</p></>);
    await openPicker();
    expect(screen.getByRole('button', { name: /۱-ام فروردین ۱۴۰۵، انتخاب شده/ })).toHaveFocus();
    fireEvent.pointerDown(screen.getByText('بیرون'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});
