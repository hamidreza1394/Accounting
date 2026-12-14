import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { SelectField, type SelectOption } from './SelectField';

afterEach(cleanup);

const options: SelectOption[] = [
  { value: 'a', label: 'الف', description: 'A-01' },
  { value: 'b', label: 'ب', disabled: true },
  { value: 'c', label: 'پ' },
  { value: 'd', label: 'ت' },
];

function Harness({ initial = '', disabled = false, onChange = vi.fn() }: { initial?: string; disabled?: boolean; onChange?: (value: string) => void }) {
  const [value, setValue] = useState(initial);
  return <>
    <label htmlFor="pick">انتخاب</label>
    <SelectField id="pick" value={value} options={options} placeholder="یکی را انتخاب کنید" disabled={disabled} required
      onChange={next => { setValue(next); onChange(next); }} />
    <button type="button">بیرون</button>
  </>;
}

const trigger = () => screen.getByRole('combobox', { name: 'انتخاب' });

describe('SelectField', () => {
  it('is a labelled select-only combobox showing the placeholder until a value is chosen', () => {
    render(<Harness />);
    expect(trigger()).toHaveAttribute('aria-haspopup', 'listbox');
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    expect(trigger()).toBeRequired();
    expect(trigger()).toHaveTextContent('یکی را انتخاب کنید');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
  });

  it('chooses an option with the mouse and closes', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.click(trigger());
    expect(trigger()).toHaveAttribute('aria-expanded', 'true');
    fireEvent.click(screen.getByRole('option', { name: /الف/ }));
    expect(onChange).toHaveBeenCalledWith('a');
    expect(trigger()).toHaveAttribute('data-value', 'a');
    expect(trigger()).toHaveTextContent('الفA-01');
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
  });

  it('moves with the arrow keys, skips disabled options and selects with Enter', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' });
    expect(trigger()).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: /الف/ }).id);
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' });
    expect(trigger()).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: 'پ' }).id);
    fireEvent.keyDown(trigger(), { key: 'End' });
    expect(trigger()).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: 'ت' }).id);
    fireEvent.keyDown(trigger(), { key: 'Enter' });
    expect(onChange).toHaveBeenLastCalledWith('d');
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
  });

  it('commits the active option when Tab leaves an open list, without blocking focus movement', () => {
    const onChange = vi.fn();
    render(<Harness initial="a" onChange={onChange} />);
    fireEvent.click(trigger());
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' }); // skips disabled «ب», lands on «پ»
    expect(trigger()).toHaveAttribute('aria-expanded', 'true');
    // fireEvent returns false when the handler called preventDefault: Tab must stay a normal focus move.
    const notPrevented = fireEvent.keyDown(trigger(), { key: 'Tab' });
    expect(notPrevented).toBe(true);
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith('c');
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    expect(trigger()).toHaveTextContent('پ');
  });

  it('does not turn an empty select into a choice when Tab leaves a list the user only opened or hovered', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.click(trigger()); // pre-activates the first enabled option
    fireEvent.pointerMove(screen.getByRole('option', { name: 'ت' }));
    fireEvent.keyDown(trigger(), { key: 'Tab' });
    expect(onChange).not.toHaveBeenCalled();
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    expect(trigger()).toHaveTextContent('یکی را انتخاب کنید');
  });

  it('does not commit an option that was only hovered after an earlier keyboard move', () => {
    const onChange = vi.fn();
    render(<Harness initial="a" onChange={onChange} />);
    fireEvent.click(trigger());
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' }); // keyboard activates 'پ' (skipping the disabled 'ب')
    fireEvent.pointerMove(screen.getByRole('option', { name: 'ت' })); // the pointer, not the user, now owns the highlight
    fireEvent.keyDown(trigger(), { key: 'Tab' });
    expect(onChange).not.toHaveBeenCalled();
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    expect(trigger()).toHaveTextContent('الف');
  });

  it('still commits the keyboard-activated option on Tab when the pointer has not moved', () => {
    const onChange = vi.fn();
    render(<Harness initial="a" onChange={onChange} />);
    fireEvent.click(trigger());
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' });
    fireEvent.keyDown(trigger(), { key: 'Tab' });
    expect(onChange).toHaveBeenCalledWith('c');
  });

  it('closes on Tab without changing anything when the active option is already selected', () => {
    const onChange = vi.fn();
    render(<Harness initial="a" onChange={onChange} />);
    fireEvent.click(trigger());
    fireEvent.keyDown(trigger(), { key: 'Tab' });
    expect(onChange).not.toHaveBeenCalled();
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
  });

  it('does nothing on Tab while the list is closed', () => {
    const onChange = vi.fn();
    render(<Harness initial="a" onChange={onChange} />);
    expect(fireEvent.keyDown(trigger(), { key: 'Tab' })).toBe(true);
    expect(onChange).not.toHaveBeenCalled();
  });

  it('never selects a disabled option', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.click(trigger());
    const disabledOption = screen.getByRole('option', { name: 'ب' });
    expect(disabledOption).toHaveAttribute('aria-disabled', 'true');
    fireEvent.click(disabledOption);
    expect(onChange).not.toHaveBeenCalled();
  });

  it('closes with Escape or an outside click and keeps the value', () => {
    render(<Harness initial="c" />);
    fireEvent.click(trigger());
    expect(screen.getByRole('option', { name: 'پ' })).toHaveAttribute('aria-selected', 'true');
    fireEvent.keyDown(trigger(), { key: 'Escape' });
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    fireEvent.click(trigger());
    fireEvent.pointerDown(screen.getByRole('button', { name: 'بیرون' }));
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
    expect(trigger()).toHaveAttribute('data-value', 'c');
  });

  it('jumps by typed letters', () => {
    const onChange = vi.fn();
    render(<Harness onChange={onChange} />);
    fireEvent.keyDown(trigger(), { key: 'ت' });
    expect(onChange).toHaveBeenCalledWith('d');
  });

  it('does not open while disabled', () => {
    render(<Harness disabled />);
    expect(trigger()).toBeDisabled();
    fireEvent.keyDown(trigger(), { key: 'ArrowDown' });
    expect(trigger()).toHaveAttribute('aria-expanded', 'false');
  });

  it('cycles through options sharing a first letter when the letter is repeated', () => {
    const repeated: SelectOption[] = [{ value: 'x1', label: 'سبز' }, { value: 'x2', label: 'سفید' }, { value: 'x3', label: 'قرمز' }];
    const onChange = vi.fn();
    render(<SelectField id="cycle" value="" options={repeated} placeholder="رنگ" onChange={onChange} />);
    const box = screen.getByRole('combobox');
    fireEvent.click(box);
    fireEvent.keyDown(box, { key: 'س' });
    expect(box).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: 'سفید' }).id);
    fireEvent.keyDown(box, { key: 'س' });
    expect(box).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: 'سبز' }).id);
  });

  it('names the listbox from the field label when a label id is given', () => {
    render(<>
      <label id="pick2-label" htmlFor="pick2">نصب مقصد</label>
      <SelectField id="pick2" labelId="pick2-label" value="" options={options} placeholder="انتخاب" onChange={vi.fn()} />
    </>);
    fireEvent.click(screen.getByRole('combobox', { name: 'نصب مقصد' }));
    expect(screen.getByRole('listbox', { name: 'نصب مقصد' })).toBeInTheDocument();
  });
});
