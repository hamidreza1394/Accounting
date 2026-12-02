import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  SESSION_CHECK_INTERVAL_MS,
  SESSION_IDLE_TIMEOUT_MS,
  SESSION_PROBE_HEADER,
  isSessionGuardedPath,
  startSessionMonitor,
} from './sessionMonitor';

const MINUTE = 60 * 1000;

describe('sessionMonitor', () => {
  let clock = 0;
  let serverStatus = 200;
  let fetchMock: ReturnType<typeof vi.fn>;
  let originalFetch: typeof window.fetch;

  const advance = async (ms: number) => {
    clock += ms;
    await vi.advanceTimersByTimeAsync(ms);
  };

  beforeEach(() => {
    vi.useFakeTimers();
    clock = 0;
    serverStatus = 200;
    originalFetch = window.fetch;
    fetchMock = vi.fn(async () => new Response('{}', { status: serverStatus }));
    window.fetch = fetchMock as unknown as typeof window.fetch;
  });

  afterEach(() => {
    window.fetch = originalFetch;
    vi.useRealTimers();
  });

  // jsdom cannot create trusted events, so tests opt in to treating dispatched input as real.
  const start = (onExpired = vi.fn(), trustDispatched = true) => ({
    onExpired,
    stop: startSessionMonitor({
      onExpired,
      now: () => clock,
      ...(trustDispatched ? { isUserInput: () => true } : {}),
    }),
  });

  const probeCalls = () =>
    fetchMock.mock.calls.filter(([, init]) =>
      new Headers((init as RequestInit | undefined)?.headers).has(SESSION_PROBE_HEADER),
    );

  it('treats any 401 from a business API as session expiry, once', async () => {
    const { onExpired, stop } = start();
    serverStatus = 401;
    await window.fetch('/api/vendor/customers');
    await window.fetch('/api/vendor/licenses');
    expect(onExpired).toHaveBeenCalledTimes(1);
    stop();
  });

  it('does not treat sign-in failures or signed acknowledgement rejections as expiry', async () => {
    const { onExpired, stop } = start();
    serverStatus = 401;
    await window.fetch('/api/auth/password', { method: 'POST' });
    await window.fetch('/api/auth/totp/verify', { method: 'POST' });
    await window.fetch('/api/auth/recovery/password/request', { method: 'POST' });
    await window.fetch('/api/vendor/provisioning-requests/abc/acknowledgement', { method: 'POST' });
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('classifies guarded paths', () => {
    expect(isSessionGuardedPath('/api/vendor/customers')).toBe(true);
    expect(isSessionGuardedPath('/api/auth/change-password')).toBe(true);
    expect(isSessionGuardedPath('/api/auth/me')).toBe(false);
    expect(isSessionGuardedPath('/api/bootstrap/status')).toBe(false);
    expect(isSessionGuardedPath('/assets/app.js')).toBe(false);
  });

  it('confirms expiry with a non-renewing probe after 30 minutes without activity', async () => {
    const { onExpired, stop } = start();

    await advance(29 * MINUTE);
    expect(fetchMock).not.toHaveBeenCalled();

    serverStatus = 401;
    await advance(SESSION_IDLE_TIMEOUT_MS - 29 * MINUTE + SESSION_CHECK_INTERVAL_MS);
    expect(probeCalls().length).toBeGreaterThan(0);
    expect(onExpired).toHaveBeenCalledTimes(1);
    stop();
  });

  it('keeps probing without signing out while another tab keeps the session alive', async () => {
    const { onExpired, stop } = start();
    await advance(SESSION_IDLE_TIMEOUT_MS + 2 * MINUTE);
    expect(probeCalls().length).toBeGreaterThan(0);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('counts API activity: the idle window restarts from the last successful request', async () => {
    const { onExpired, stop } = start();
    await advance(20 * MINUTE);
    await window.fetch('/api/vendor/customers');

    await advance(25 * MINUTE);
    expect(probeCalls()).toHaveLength(0);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('sends a renewing keep-alive while the user interacts, so working on a form never expires', async () => {
    const { onExpired, stop } = start();

    // Ninety minutes of typing in a form without saving.
    for (let i = 0; i < 18; i++) {
      await advance(5 * MINUTE);
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));
    }
    await advance(SESSION_CHECK_INTERVAL_MS);

    const keepAlives = fetchMock.mock.calls.filter(
      ([url, init]) =>
        url === '/api/auth/me' &&
        !new Headers((init as RequestInit | undefined)?.headers).has(SESSION_PROBE_HEADER),
    );
    expect(keepAlives.length).toBeGreaterThanOrEqual(8);
    expect(probeCalls()).toHaveLength(0);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  const renewingCalls = () =>
    fetchMock.mock.calls.filter(
      ([url, init]) =>
        url === '/api/auth/me' &&
        !new Headers((init as RequestInit | undefined)?.headers).has(SESSION_PROBE_HEADER),
    );

  it('resumes renewal when the user types again after a successful post-threshold probe (multi-tab)', async () => {
    const { onExpired, stop } = start();

    // This tab is untouched for 32 minutes while another tab keeps the shared cookie alive: the probe succeeds.
    await advance(SESSION_IDLE_TIMEOUT_MS + 2 * MINUTE);
    expect(probeCalls().length).toBeGreaterThan(0);
    expect(renewingCalls()).toHaveLength(0);

    // The user returns to this tab and works on a long form for 40 minutes without saving.
    for (let i = 0; i < 8; i++) {
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));
      await advance(5 * MINUTE + SESSION_CHECK_INTERVAL_MS);
    }

    // Typing is counted as activity again, so this tab itself renews the cookie even if the other tab stops.
    // (A keep-alive needs 5 minutes since the last server activity, so 40 minutes of typing yields several.)
    expect(renewingCalls().length).toBeGreaterThanOrEqual(3);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('signs out promptly when the user returns after the cookie really expired', async () => {
    const { onExpired, stop } = start();
    await advance(SESSION_IDLE_TIMEOUT_MS + 2 * MINUTE);
    expect(onExpired).not.toHaveBeenCalled();

    // The other tab stopped renewing and the cookie lapsed; the first interaction after returning finds out.
    serverStatus = 401;
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));
    await advance(SESSION_CHECK_INTERVAL_MS);
    expect(onExpired).toHaveBeenCalledTimes(1);
    stop();
  });

  it('does not renew from input older than the idle window after keep-alives kept failing', async () => {
    const { onExpired, stop } = start();
    await advance(MINUTE);
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));

    // The server rejects keep-alives for longer than the idle window (no successful activity is recorded),
    // so interactedSinceActivity stays true while the only input is now stale.
    serverStatus = 500;
    // Step in check-interval increments so every check sees a realistic clock.
    for (let elapsed = 0; elapsed < SESSION_IDLE_TIMEOUT_MS + 5 * MINUTE; elapsed += SESSION_CHECK_INTERVAL_MS) {
      await advance(SESSION_CHECK_INTERVAL_MS);
    }
    const callsWhileFailing = renewingCalls().length;
    expect(callsWhileFailing).toBeGreaterThan(0); // keep-alives were attempted while the input was fresh

    // The server recovers; nobody touched the tab, so nothing may renew the session.
    serverStatus = 200;
    for (let elapsed = 0; elapsed < 10 * MINUTE; elapsed += SESSION_CHECK_INTERVAL_MS) {
      await advance(SESSION_CHECK_INTERVAL_MS);
    }
    expect(renewingCalls()).toHaveLength(callsWhileFailing);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('never renews from a tab nobody touches, however long the other tab keeps the session alive', async () => {
    const { onExpired, stop } = start();
    await advance(3 * 60 * MINUTE);
    expect(probeCalls().length).toBeGreaterThan(0);
    expect(renewingCalls()).toHaveLength(0);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('ignores script-dispatched (untrusted) input by default', async () => {
    const { stop } = start(vi.fn(), false);
    for (let i = 0; i < 6; i++) {
      await advance(5 * MINUTE);
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));
    }
    const keepAlives = fetchMock.mock.calls.filter(
      ([, init]) => !new Headers((init as RequestInit | undefined)?.headers).has(SESSION_PROBE_HEADER),
    );
    expect(keepAlives).toHaveLength(0);
    stop();
  });

  it('backs off probing while another tab keeps the session alive', async () => {
    const { stop } = start();
    await advance(SESSION_IDLE_TIMEOUT_MS + 6 * MINUTE);
    // One probe after the idle window, then at most one more after the 5-minute backoff.
    expect(probeCalls().length).toBeLessThanOrEqual(2);
    expect(probeCalls().length).toBeGreaterThanOrEqual(1);
    stop();
  });

  it('does not ping the server for an untouched tab before the idle window ends', async () => {
    const { stop } = start();
    await advance(SESSION_IDLE_TIMEOUT_MS - MINUTE);
    expect(fetchMock).not.toHaveBeenCalled();
    stop();
  });

  it('does not sign out on network errors', async () => {
    const { onExpired, stop } = start();
    fetchMock.mockRejectedValue(new TypeError('offline'));
    await advance(SESSION_IDLE_TIMEOUT_MS + 2 * MINUTE);
    expect(onExpired).not.toHaveBeenCalled();
    stop();
  });

  it('restores the original fetch when stopped', () => {
    const { stop } = start();
    expect(window.fetch).not.toBe(fetchMock);
    stop();
    expect(window.fetch).toBe(fetchMock);
  });
});
