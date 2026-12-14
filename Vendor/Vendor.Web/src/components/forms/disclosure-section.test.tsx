import { useState } from 'react';
import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { DisclosureSection } from './disclosure-section';
import { SetupModeContext } from '@/lib/setupMode';

function UncontrolledHarness({ hasError = false }: { hasError?: boolean }) {
  return (
    <DisclosureSection id="demo" title="اطلاعات تکمیلی" summary="۰ مورد تکمیل شده" hasError={hasError}>
      <label htmlFor="demo-field">نام رابط</label>
      <input id="demo-field" />
    </DisclosureSection>
  );
}

function ToggleHarness() {
  const [error, setError] = useState(false);
  return (
    <div>
      <button type="button" onClick={() => setError(true)}>ایجاد خطا</button>
      <DisclosureSection id="demo" title="اطلاعات تکمیلی" hasError={error}>
        <label htmlFor="demo-field">نام رابط</label>
        <input id="demo-field" />
      </DisclosureSection>
    </div>
  );
}

describe('DisclosureSection (الگوی «اطلاعات تکمیلی»)', () => {
  it('starts collapsed with the required fields outside and keeps children mounted', () => {
    render(<UncontrolledHarness />);
    const toggle = screen.getByRole('button', { name: /اطلاعات تکمیلی/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(toggle).toHaveAttribute('aria-controls', 'demo-content');
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveTextContent('۰ مورد تکمیل شده');
    // Collapsed content is hidden but mounted, so its values can never be lost.
    expect(screen.getByLabelText('نام رابط')).not.toBeVisible();
    expect(screen.getByLabelText('نام رابط')).toBeInTheDocument();
  });

  it('preserves typed values when the section is closed and reopened', () => {
    render(<UncontrolledHarness />);
    fireEvent.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    fireEvent.change(screen.getByLabelText('نام رابط'), { target: { value: 'علی رضایی' } });

    fireEvent.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    expect(screen.getByLabelText('نام رابط')).not.toBeVisible();

    fireEvent.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    expect(screen.getByLabelText('نام رابط')).toHaveValue('علی رضایی');
  });

  it('opens automatically when a hidden field starts reporting an error', () => {
    const { rerender } = render(<UncontrolledHarness />);
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'false');

    rerender(<UncontrolledHarness hasError />);
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByLabelText('نام رابط')).toBeVisible();
  });

  it('opens on mount when the section is restored with an error', () => {
    render(<UncontrolledHarness hasError />);
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'true');
  });

  it('does not fight the operator: a persisting error never re-opens a manually closed section', () => {
    render(<ToggleHarness />);
    fireEvent.click(screen.getByRole('button', { name: 'ایجاد خطا' }));
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'true');

    fireEvent.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'false');
    // The error badge stays visible on the closed header so nothing is silently hidden.
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveTextContent('خطا');
  });

  it('toggles with the keyboard and keeps correct RTL semantics', async () => {
    const user = userEvent.setup();
    const { container } = render(<UncontrolledHarness />);
    expect(container.firstElementChild).toHaveAttribute('dir', 'rtl');
    const toggle = screen.getByRole('button', { name: /اطلاعات تکمیلی/ });

    toggle.focus();
    expect(toggle).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');

    await user.keyboard('{Enter}');
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
  });
});

describe('DisclosureSection in setup modes (PR-D)', () => {
  it('Quick hides the block but keeps children mounted, and a field error reveals it', () => {
    const view = render(
      <SetupModeContext.Provider value="quick">
        <DisclosureSection id="m" title="اطلاعات تکمیلی"><input aria-label="فیلد" defaultValue="x" /></DisclosureSection>
      </SetupModeContext.Provider>,
    );
    expect(screen.queryByRole('button', { name: /اطلاعات تکمیلی/ })).toBeNull();
    expect(view.container.querySelector('input')).toHaveValue('x');

    view.rerender(
      <SetupModeContext.Provider value="quick">
        <DisclosureSection id="m" title="اطلاعات تکمیلی" hasError><input aria-label="فیلد" defaultValue="x" /></DisclosureSection>
      </SetupModeContext.Provider>,
    );
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByLabelText('فیلد')).toBeVisible();
  });

  it('Advanced opens the block by default', () => {
    render(
      <SetupModeContext.Provider value="advanced">
        <DisclosureSection id="m" title="اطلاعات تکمیلی"><input aria-label="فیلد" /></DisclosureSection>
      </SetupModeContext.Provider>,
    );
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByLabelText('فیلد')).toBeVisible();
  });
});

describe('DisclosureSection error-revealed visibility in Quick (PR-D review)', () => {
  function Corrected() {
    const [value, setValue] = useState('');
    const [error, setError] = useState(false);
    return (
      <SetupModeContext.Provider value="quick">
        <button type="button" onClick={() => setError(true)}>ارسال</button>
        <DisclosureSection id="m" title="اطلاعات تکمیلی" hasError={error}>
          <input aria-label="ایمیل" value={value} onChange={event => { setValue(event.target.value); setError(false); }} />
        </DisclosureSection>
      </SetupModeContext.Provider>
    );
  }

  it('keeps the revealed field visible while several characters are typed after the error clears', async () => {
    const user = userEvent.setup();
    render(<Corrected />);
    expect(screen.queryByLabelText('ایمیل')).not.toBeVisible();

    await user.click(screen.getByRole('button', { name: 'ارسال' }));
    const input = screen.getByLabelText('ایمیل');
    expect(input).toBeVisible();

    await user.type(input, 'a@example.com');
    expect(screen.getByLabelText('ایمیل')).toHaveValue('a@example.com');
    expect(screen.getByLabelText('ایمیل')).toBeVisible();

    // An explicit collapse ends the retained visibility.
    await user.click(screen.getByRole('button', { name: /اطلاعات تکمیلی/ }));
    expect(screen.queryByRole('button', { name: /اطلاعات تکمیلی/ })).toBeNull();
  });
});
