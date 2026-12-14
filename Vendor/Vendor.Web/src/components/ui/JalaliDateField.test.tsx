import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { useState } from 'react';
import { JalaliDateField } from '@/components/ui/JalaliDateField';

beforeEach(() => { vi.useFakeTimers({ toFake: ['Date'] }); vi.setSystemTime(new Date(2026, 11, 1, 10)); }); // 1405/09/10
afterEach(() => { cleanup(); vi.useRealTimers(); });

function Harness({ initial = '', min, max, onChange, onValidityChange }: { initial?: string; min?: string; max?: string; onChange?: (value: string) => void; onValidityChange?: (valid: boolean) => void }) {
  const [value, setValue] = useState(initial);
  return <>
    <label htmlFor="date">تاریخ</label>
    <JalaliDateField id="date" value={value} min={min} max={max} onValidityChange={onValidityChange} onChange={next => { setValue(next); onChange?.(next); }} />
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

  it('shows an inline Persian error for a day that does not exist and keeps it as a draft (no parent report)', () => {
    const onChange = vi.fn();
    const onValidityChange = vi.fn();
    render(<Harness initial="2026-03-21" onChange={onChange} onValidityChange={onValidityChange} />);
    fireEvent.change(dateInput(), { target: { value: '1404/12/30' } });
    expect(onChange).not.toHaveBeenCalled();
    expect(onValidityChange).toHaveBeenLastCalledWith(false);
    fireEvent.blur(dateInput());
    expect(screen.getByRole('alert')).toHaveTextContent('این تاریخ در تقویم شمسی وجود ندارد.');
    expect(dateInput()).toHaveAttribute('aria-invalid', 'true');
    expect(dateInput().getAttribute('aria-describedby')).toContain(screen.getByRole('alert').id);
    expect(dateInput()).toHaveValue('1404/12/30');

    fireEvent.change(dateInput(), { target: { value: '1405/01/02' } });
    expect(onValidityChange).toHaveBeenLastCalledWith(true);
    expect(onChange).toHaveBeenLastCalledWith('2026-03-22');
  });

  it('never emits an empty value for invalid text in an optional field, but still emits it for a deliberate clear', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '1405/1' } });
    fireEvent.blur(dateInput());
    expect(onChange).not.toHaveBeenCalled();

    fireEvent.change(dateInput(), { target: { value: '1405/01/02' } });
    expect(onChange).toHaveBeenLastCalledWith('2026-03-22');
    fireEvent.change(dateInput(), { target: { value: '' } });
    expect(onChange).toHaveBeenLastCalledWith('');
  });

  it('reports valid again when the field is unmounted while holding invalid text', () => {
    const onValidityChange = vi.fn();
    const { unmount } = render(<Harness onValidityChange={onValidityChange} />);
    fireEvent.change(dateInput(), { target: { value: 'abc' } });
    expect(onValidityChange).toHaveBeenLastCalledWith(false);
    unmount();
    expect(onValidityChange).toHaveBeenLastCalledWith(true);
  });

  it('opens a usable calendar when max is before the default picker start (1990)', async () => {
    const onChange = vi.fn();
    render(<Harness max="1989-12-31" onChange={onChange} />);
    const dialog = await openPicker();
    expect(within(dialog).queryByText(/هیچ روزی برای انتخاب وجود ندارد/)).toBeNull();
    expect(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: /۱۰-ام دی ۱۳۶۸/ })).toBeEnabled();
    expect(within(dialog).getByRole('button', { name: /۱۱-ام دی ۱۳۶۸/ })).toBeDisabled();
    fireEvent.click(within(dialog).getByRole('button', { name: /۱۰-ام دی ۱۳۶۸/ }));
    expect(onChange).toHaveBeenLastCalledWith('1989-12-31');
  });

  it('accepts a typed date before 1990 when max allows it', () => {
    const onChange = vi.fn();
    render(<Harness max="1989-12-31" onChange={onChange} />);
    fireEvent.change(dateInput(), { target: { value: '۱۳۶۸/۰۱/۰۱' } });
    expect(onChange).toHaveBeenLastCalledWith('1989-03-21');
  });

  it('does not open an empty calendar when max is before min', () => {
    render(<Harness min="2026-04-10" max="2026-04-01" />);
    fireEvent.click(calendarButton());
    expect(screen.getByRole('status')).toHaveTextContent('هیچ روزی برای انتخاب وجود ندارد');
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


  it('releases an invalid draft when the field becomes disabled so a form is never locked by an uncorrectable field', () => {
    const validity: boolean[] = [];
    function Toggle() {
      const [disabled, setDisabled] = useState(false);
      return <>
        <button type="button" onClick={() => setDisabled(true)}>غیرفعال</button>
        <label htmlFor="date">تاریخ</label>
        <JalaliDateField id="date" value="" disabled={disabled} onChange={() => undefined} onValidityChange={valid => validity.push(valid)} />
      </>;
    }
    render(<Toggle />);
    fireEvent.change(dateInput(), { target: { value: '۱۴۰۵/۱۳/۴۰' } });
    expect(validity.at(-1)).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'غیرفعال' }));

    expect(validity.at(-1)).toBe(true);
    expect(dateInput()).toHaveValue('');
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('opens the calendar inside the allowed range when only max lies in the past', async () => {
    // max = 1379/01/01 (2000-03-20); today is far later. The calendar must show that month, not an empty grid.
    render(<Harness max="2000-03-20" />);
    const dialog = await openPicker();
    expect(within(dialog).getByRole('combobox', { name: 'سال را انتخاب کنید' })).toHaveDisplayValue('۱۳۷۹');
  });
});
