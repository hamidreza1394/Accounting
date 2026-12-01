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

const calendarButton = () => screen.getByRole('button', { name: 'باز کردن تقویم شمسی' });
const dateInput = () => screen.getByRole('textbox', { name: 'تاریخ' });

async function openPicker() {
  fireEvent.click(calendarButton());
  return screen.findByRole('dialog', { name: 'انتخاب تاریخ شمسی' });
}

describe('JalaliDateField', () => {
  it('shows the value as a Persian Jalali date and never renders a native date input', () => {
    const { container } = render(<Harness initial="2026-03-21" />);
    expect(dateInput()).toHaveValue('۱۴۰۵/۰۱/۰۱');
    expect(dateInput()).toHaveAccessibleDescription(/۱ فروردین ۱۴۰۵/);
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
    expect(dateInput()).toHaveValue('۱۴۰۵/۰۱/۱۳');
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
    expect(dateInput()).toHaveAttribute('placeholder', '۱۴۰۵/۰۱/۰۱');
    expect(dateInput()).toHaveAccessibleDescription(/تاریخی انتخاب نشده است/);
    dateInput().focus();
    expect(dateInput()).toHaveFocus();
  });
});

describe('JalaliDateField typed input', () => {
  it('accepts a typed Jalali day with Persian digits and reports the Gregorian ISO day', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '۱۴۰۵/۰۹/۱۰' } });
    expect(onChange).toHaveBeenLastCalledWith('2026-12-01');
    fireEvent.blur(dateInput());
    expect(dateInput()).toHaveValue('۱۴۰۵/۰۹/۱۰');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('normalizes Latin digits and short parts on blur', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '1405-1-5' } });
    fireEvent.blur(dateInput());
    expect(onChange).toHaveBeenLastCalledWith('2026-03-25');
    expect(dateInput()).toHaveValue('۱۴۰۵/۰۱/۰۵');
  });

  it('shows an inline Persian error for a day that does not exist and clears the value', () => {
    const onChange = vi.fn();
    render(<Harness initial="2026-03-21" onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '1404/12/30' } });
    expect(onChange).toHaveBeenLastCalledWith('');
    fireEvent.blur(dateInput());
    expect(screen.getByRole('alert')).toHaveTextContent('این تاریخ در تقویم شمسی وجود ندارد.');
    expect(dateInput()).toHaveAttribute('aria-invalid', 'true');
  });

  it('explains the expected format for incomplete text', () => {
    render(<Harness />);
    fireEvent.change(dateInput(), { target: { value: '1405/09' } });
    fireEvent.blur(dateInput());
    expect(screen.getByRole('alert')).toHaveTextContent('سال/ماه/روز');
  });

  it('rejects a typed day before min with the limit in the message', () => {
    const onChange = vi.fn();
    render(<Harness min="2026-04-04" onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '1405/01/10' } });
    fireEvent.blur(dateInput());
    expect(onChange).not.toHaveBeenCalledWith('2026-03-30');
    expect(screen.getByRole('alert')).toHaveTextContent('تاریخ نباید پیش از ۱۵ فروردین ۱۴۰۵ باشد.');
  });

  it('clearing the text clears the value without an error', () => {
    const onChange = vi.fn();
    render(<Harness initial="2026-03-21" onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '' } });
    fireEvent.blur(dateInput());
    expect(onChange).toHaveBeenLastCalledWith('');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('JalaliDateField popup behaviour', () => {
  it('closes with Escape and returns focus to the trigger', async () => {
    render(<Harness initial="2026-03-21" />);
    const dialog = await openPicker();
    expect(calendarButton()).toHaveAttribute('aria-expanded', 'true');
    fireEvent.keyDown(dialog, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(calendarButton()).toHaveFocus();
    expect(calendarButton()).toHaveAttribute('aria-expanded', 'false');
  });

  it('closes on an outside click and focuses the selected day when opened', async () => {
    render(<><Harness initial="2026-03-21" /><p>بیرون</p></>);
    await openPicker();
    expect(screen.getByRole('button', { name: /۱-ام فروردین ۱۴۰۵، انتخاب شده/ })).toHaveFocus();
    fireEvent.pointerDown(screen.getByText('بیرون'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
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
    expect(dateInput()).toBeDisabled();
    expect(calendarButton()).toBeDisabled();
    expect(onChange).not.toHaveBeenCalled();
  });

});
