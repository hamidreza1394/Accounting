import { act, type ReactNode } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, describe, expect, it } from 'vitest';

import { TotpQrCode } from './totp-qr-code';

const SECRET = 'JBSWY3DPEHPK3PXP';
const flags = globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean | undefined };

/** Resolves on the first DOM commit, before React has run the mount effects of that commit. */
function renderUntilCommitted(container: HTMLElement, node: ReactNode) {
  const root = createRoot(container);
  const committed = new Promise<void>(resolve => {
    const observer = new MutationObserver(() => {
      observer.disconnect();
      resolve();
    });
    observer.observe(container, { childList: true, subtree: true });
  });
  root.render(node);
  return { root, committed };
}

describe('TotpQrCode', () => {
  const previous = flags.IS_REACT_ACT_ENVIRONMENT;

  afterEach(() => {
    flags.IS_REACT_ACT_ENVIRONMENT = previous;
    document.body.innerHTML = '';
  });

  it('keeps the key revealed when the click arrives before the mount effects have run', async () => {
    flags.IS_REACT_ACT_ENVIRONMENT = false;
    const container = document.body.appendChild(document.createElement('div'));
    const { root, committed } = renderUntilCommitted(
      container,
      <TotpQrCode sharedKey={SECRET} authenticatorUri={`otpauth://totp/x?secret=${SECRET}`} />,
    );
    await committed;

    flags.IS_REACT_ACT_ENVIRONMENT = true;
    await act(async () => {
      container.querySelector<HTMLButtonElement>('button[aria-label="نمایش موقت کلید احراز هویت"]')!.click();
    });

    expect(container.textContent).toContain(SECRET);
    await act(async () => root.unmount());
  });

  it('masks the key again when the enrollment secret changes', async () => {
    flags.IS_REACT_ACT_ENVIRONMENT = true;
    const container = document.body.appendChild(document.createElement('div'));
    const root = createRoot(container);
    await act(async () => root.render(<TotpQrCode sharedKey={SECRET} authenticatorUri="otpauth://totp/a" />));
    await act(async () => {
      container.querySelector<HTMLButtonElement>('button[aria-label="نمایش موقت کلید احراز هویت"]')!.click();
    });
    expect(container.textContent).toContain(SECRET);

    await act(async () => root.render(<TotpQrCode sharedKey="KRSXG5CTMVRXEZLU" authenticatorUri="otpauth://totp/b" />));

    expect(container.textContent).not.toContain('KRSXG5CTMVRXEZLU');
    expect(container.textContent).not.toContain(SECRET);
    await act(async () => root.unmount());
  });
});
