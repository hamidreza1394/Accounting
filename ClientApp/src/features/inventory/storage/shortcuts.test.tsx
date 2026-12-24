import { fireEvent, render, screen } from '@testing-library/react';
import { useRef } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { useShortcuts, withKeys } from './shortcuts';

function Screen({ remove, save, disabled = false, dialog = false }: { remove: () => void; save: () => void; disabled?: boolean; dialog?: boolean }) {
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  return (
    <div ref={root}>
      <button type="button" data-shortcut="delete" onClick={remove}>
        حذف
      </button>
      <button type="button" data-shortcut="save" disabled={disabled} onClick={save}>
        ذخیره
      </button>
      <input aria-label="جستجو" data-shortcut="search" />
      {dialog ? <div role="dialog" aria-modal="true" /> : null}
    </div>
  );
}

describe('keyboard shortcuts', () => {
  it('runs a command by its physical key, also with a Persian layout', () => {
    const remove = vi.fn();
    render(<Screen remove={remove} save={vi.fn()} />);

    const handled = !fireEvent.keyDown(window, { key: 'ی', code: 'KeyD', ctrlKey: true });
    fireEvent.keyDown(window, { key: '/', code: 'Slash', altKey: true });

    expect(handled).toBe(true);
    expect(remove).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('textbox', { name: 'جستجو' })).toHaveFocus();
    expect(withKeys('حذف', 'delete')).toBe('حذف (Ctrl+D)');
  });

  it('does not run a disabled command, but still keeps the browser dialog away', () => {
    const save = vi.fn();
    render(<Screen remove={vi.fn()} save={save} disabled />);

    const handled = !fireEvent.keyDown(window, { code: 'KeyS', ctrlKey: true });

    expect(handled).toBe(true);
    expect(save).not.toHaveBeenCalled();
  });

  it('is silent while a dialog is open, on a held key and on AltGr', () => {
    const remove = vi.fn();
    const view = render(<Screen remove={remove} save={vi.fn()} dialog />);
    // The command does not run, and the browser's own action is still kept away.
    expect(fireEvent.keyDown(window, { code: 'KeyD', ctrlKey: true })).toBe(false);
    view.rerender(<Screen remove={remove} save={vi.fn()} />);

    fireEvent.keyDown(window, { code: 'KeyD', ctrlKey: true, repeat: true });
    fireEvent.keyDown(window, { code: 'KeyD', ctrlKey: true, altKey: true });

    expect(remove).not.toHaveBeenCalled();
  });
});
