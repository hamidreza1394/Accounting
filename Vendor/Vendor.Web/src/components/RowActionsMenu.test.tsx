import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { menuPosition, RowActionsMenu } from './RowActionsMenu';

function renderMenu(onSelect = vi.fn()) {
  const view = render(<div style={{ overflow: 'hidden' }} data-testid="wrapper">
    <RowActionsMenu triggerLabel="عملیات" items={[{ id: 'a', label: 'اول', onSelect }, { id: 'b', label: 'دوم', onSelect: vi.fn() }]} />
  </div>);
  fireEvent.click(screen.getByRole('button', { name: 'عملیات' }));
  return view;
}

describe('RowActionsMenu', () => {
  afterEach(cleanup);

  it('renders the popup outside any clipping ancestor', () => {
    renderMenu();
    const menu = screen.getByRole('menu', { name: 'عملیات' });
    expect(screen.getByTestId('wrapper')).not.toContainElement(menu);
    expect(menu.parentElement).toBe(document.body);
    expect(menu).toHaveClass('fixed', 'vw-menu');
  });

  it('keeps a press inside the popup as inside, and closes on an outside press, Escape and Tab', () => {
    const onSelect = vi.fn();
    renderMenu(onSelect);
    fireEvent.mouseDown(screen.getByRole('menuitem', { name: 'اول' }));
    fireEvent.click(screen.getByRole('menuitem', { name: 'اول' }));
    expect(onSelect).toHaveBeenCalledOnce();

    const trigger = screen.getByRole('button', { name: 'عملیات' });
    fireEvent.click(trigger);
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();

    fireEvent.click(trigger);
    fireEvent.keyDown(screen.getByRole('menu'), { key: 'End' });
    expect(screen.getByRole('menuitem', { name: 'دوم' })).toHaveFocus();
    fireEvent.keyDown(screen.getByRole('menu'), { key: 'Escape' });
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();

    fireEvent.click(trigger);
    fireEvent.keyDown(screen.getByRole('menu'), { key: 'Tab' });
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('opens below, flips up without room, and stays inside the viewport', () => {
    expect(menuPosition({ top: 100, bottom: 130, right: 500 }, 200, 150, 1000, 800)).toEqual({ top: 134, left: 300 });
    expect(menuPosition({ top: 700, bottom: 730, right: 500 }, 200, 150, 1000, 800)).toEqual({ top: 546, left: 300 });
    expect(menuPosition({ top: 10, bottom: 40, right: 100 }, 200, 150, 1000, 800).left).toBe(8);
    expect(menuPosition({ top: 10, bottom: 40, right: 1100 }, 200, 150, 1000, 800).left).toBe(792);
    // A trigger moved below the viewport while scrolling must not leave the menu clipped.
    expect(menuPosition({ top: 900, bottom: 930, right: 500 }, 200, 150, 1000, 800).top).toBe(642);
    // Too tall for either side: pinned to the top margin, where it scrolls.
    expect(menuPosition({ top: 100, bottom: 130, right: 500 }, 200, 900, 1000, 800).top).toBe(8);
  });

  it.each([
    ['below the window', () => ({ top: window.innerHeight + 10, bottom: window.innerHeight + 40, left: 60, right: 100 })],
    ['left of the window', () => ({ top: 100, bottom: 130, left: -80, right: -40 })],
    ['behind the edge of the scrolling table', () => ({ top: 100, bottom: 130, left: 10, right: 50 })],
  ])('closes when scrolling takes its row %s', (_, position) => {
    renderMenu();
    const trigger = screen.getByRole('button', { name: 'عملیات' });
    const bounds = vi.spyOn(trigger, 'getBoundingClientRect');
    vi.spyOn(screen.getByTestId('wrapper'), 'getBoundingClientRect')
      .mockReturnValue({ top: 0, bottom: 600, left: 200, right: 900 } as DOMRect);
    bounds.mockReturnValue({ top: 100, bottom: 130, left: 300, right: 340 } as DOMRect);
    fireEvent.scroll(window);
    expect(screen.getByRole('menu')).toBeInTheDocument();
    bounds.mockReturnValue(position() as DOMRect);
    fireEvent.scroll(window);
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });
});
