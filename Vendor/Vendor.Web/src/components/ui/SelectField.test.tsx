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
});
