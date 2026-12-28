import { cleanup, render } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests, tabSaveAndClose, useFormGuard } from './formGuard';

afterEach(() => {
  cleanup();
  resetFormsForTests();
});

function Form({ dirty, onSaveAndClose }: { dirty: boolean; onSaveAndClose?: () => void }) {
  useFormGuard({ dirty, ...(onSaveAndClose ? { onSaveAndClose } : {}) });
  return null;
}

describe('tabSaveAndClose', () => {
  it('is offered only when one unresolved form of the tab can save itself', () => {
    const save = vi.fn();
    const view = render(<Form dirty onSaveAndClose={save} />);
    tabSaveAndClose('single-page')?.();
    expect(save).toHaveBeenCalledOnce();

    view.rerender(
      <>
        <Form dirty onSaveAndClose={save} />
        <Form dirty />
      </>,
    );
    expect(tabSaveAndClose('single-page')).toBeNull();
  });
});
