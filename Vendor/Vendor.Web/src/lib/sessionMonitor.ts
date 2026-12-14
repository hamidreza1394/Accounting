/**
 * Vendor session idle-timeout monitor (client side).
 *
 * The server is the authority: the session cookie expires after 30 minutes without
 * authenticated activity and slides on every authenticated request (VendorSessionPolicy).
 * This monitor only makes that behaviour visible and consistent in the browser:
 *
 *  - Any `/api/` response 401 from a non sign-in endpoint means the session is no longer
 *    valid, so every page and form reacts the same way (return to sign-in with a message).
 *  - Real user interaction (keyboard, pointer, wheel, touch) while working on a page — for
 *    example filling a long form without saving — sends a throttled keep-alive so that working
 *    is never mistaken for inactivity. A tab nobody touches never pings.
 *  - Once 30 minutes pass with no server activity and no interaction, a probe (which the
 *    server never counts as activity) confirms the expiry so the user is redirected without
 *    having to click something first.
 *  - Several tabs share one cookie. A tab that sat untouched past 30 minutes only sends probes
 *    (another tab may keep the session alive); as soon as real input arrives in it again, it
 *    resumes renewing keep-alives, and an expired cookie still ends in the 401 sign-out.
 */

export const SESSION_IDLE_TIMEOUT_MS = 30 * 60 * 1000;
/** Keep-alive is sent at most this often, and only after real interaction. */
export const SESSION_KEEPALIVE_INTERVAL_MS = 5 * 60 * 1000;
export const SESSION_CHECK_INTERVAL_MS = 30 * 1000;
/** After a probe finds the session still alive (another tab is active), wait this long before the next. */
export const SESSION_PROBE_BACKOFF_MS = 5 * 60 * 1000;
/** Must match `VendorSessionPolicy.ProbeHeaderName` on the server. */
export const SESSION_PROBE_HEADER = 'X-Faranou-Session-Probe';

const SESSION_ENDPOINT = '/api/auth/me';
const EXPIRY_GRACE_MS = 5 * 1000;
const INTERACTION_EVENTS = ['keydown', 'pointerdown', 'wheel', 'touchstart'] as const;

/**
 * Endpoints whose 401 means "credentials rejected" or "not signed in yet", not an expired
 * session. Their own screens already handle that response.
 */
const SIGN_IN_FLOW_PATHS = [
  '/api/auth/password',
  '/api/auth/totp/verify',
  '/api/auth/recovery-code/verify',
  '/api/auth/passkey/options',
  '/api/auth/passkey/sign-in',
  '/api/auth/antiforgery',
  '/api/auth/logout',
  '/api/auth/recovery/',
  '/api/bootstrap/',
  SESSION_ENDPOINT,
];

export const SESSION_EXPIRED_TITLE = 'نشست شما پایان یافت';
export const SESSION_EXPIRED_MESSAGE =
  'برای حفظ امنیت، نشست پس از ۳۰ دقیقه عدم فعالیت یا تغییر اطلاعات امنیتی حساب پایان می‌یابد. لطفاً دوباره وارد شوید؛ اطلاعات ذخیره‌نشدهٔ فرم‌ها باید دوباره وارد شوند.';

export interface SessionMonitorOptions {
  onExpired: () => void;
  now?: () => number;
  /** Which interaction events count as user activity; default: only trusted (real) input. */
  isUserInput?: (event: Event) => boolean;
}

function requestPath(input: RequestInfo | URL): string | null {
  try {
    const raw =
      typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    const url = new URL(raw, window.location.origin);
    return url.origin === window.location.origin ? url.pathname : null;
  } catch {
    return null;
  }
}

function hasProbeHeader(input: RequestInfo | URL, init?: RequestInit): boolean {
  const fromInit = init?.headers ? new Headers(init.headers).has(SESSION_PROBE_HEADER) : false;
  const fromRequest =
    typeof input === 'object' && 'headers' in input && input.headers instanceof Headers
      ? input.headers.has(SESSION_PROBE_HEADER)
      : false;
  return fromInit || fromRequest;
}

/**
 * Signed acknowledgement imports are authenticated by the file's signing key, not the session;
 * their 401 means "untrusted signing key" and is shown by the import form itself.
 */
const SIGNED_ACKNOWLEDGEMENT_PATH = /\/acknowledgement$/;

export function isSessionGuardedPath(path: string): boolean {
  if (!path.startsWith('/api/')) return false;
  if (SIGNED_ACKNOWLEDGEMENT_PATH.test(path)) return false;
  return !SIGN_IN_FLOW_PATHS.some((prefix) =>
    prefix.endsWith('/') ? path.startsWith(prefix) : path === prefix,
  );
}

/**
 * Starts monitoring while an administrator is signed in. Returns a function that stops it and
 * restores the original `fetch`.
 */
export function startSessionMonitor({
  onExpired,
  now = Date.now,
  isUserInput = event => event.isTrusted,
}: SessionMonitorOptions): () => void {
  const originalFetch = window.fetch;
  let lastServerActivity = now();
  let lastInteraction = 0;
  let nextProbeAt = 0;
  let expired = false;
  let checking = false;

  const expire = () => {
    if (expired) return;
    expired = true;
    stop();
    onExpired();
  };

  const monitoredFetch: typeof window.fetch = async (input, init) => {
    const response = await originalFetch(input, init);
    const path = requestPath(input);
    if (!expired && path && path.startsWith('/api/') && !hasProbeHeader(input, init)) {
      if (response.status === 401 && isSessionGuardedPath(path)) {
        expire();
      } else if (response.status !== 401) {
        // An authenticated request renews the server-side idle window.
        lastServerActivity = now();
      }
    }
    return response;
  };
  window.fetch = monitoredFetch;

  const onInteraction = (event: Event) => {
    // Only real user input counts; script-dispatched events must not keep a session alive.
    if (!isUserInput(event)) return;
    lastInteraction = now();
  };
  for (const eventName of INTERACTION_EVENTS) {
    window.addEventListener(eventName, onInteraction, { passive: true, capture: true });
  }

  const check = async () => {
    if (expired || checking) return;
    const current = now();
    const idleFor = current - lastServerActivity;
    const interactedSinceActivity = lastInteraction > lastServerActivity;
    checking = true;
    try {
      // Input must also be recent: if keep-alives kept failing, an old keystroke must not renew the session
      // once the server answers again (the tab would outlive the 30-minute idle window untouched).
      const recentlyInteracted = current - lastInteraction < SESSION_IDLE_TIMEOUT_MS;
      if (interactedSinceActivity && recentlyInteracted && idleFor >= SESSION_KEEPALIVE_INTERVAL_MS) {
        // The user is working on the page: count it as activity. There is deliberately no upper bound on
        // idleFor: another tab may have kept the shared cookie alive while this one sat untouched past 30
        // minutes, and fresh input here must resume renewal. If the cookie really expired, this request
        // returns 401 and signs the user out, exactly as a probe would.
        const response = await originalFetch(SESSION_ENDPOINT, {
          credentials: 'same-origin',
          cache: 'no-store',
        });
        if (response.status === 401) expire();
        else if (response.ok) lastServerActivity = now();
        return;
      }

      if (idleFor >= SESSION_IDLE_TIMEOUT_MS + EXPIRY_GRACE_MS && current >= nextProbeAt) {
        // Confirm with the server without extending the session (another tab may still be
        // active). Network errors leave the state unchanged; the next request decides.
        const response = await originalFetch(SESSION_ENDPOINT, {
          credentials: 'same-origin',
          cache: 'no-store',
          headers: { [SESSION_PROBE_HEADER]: '1' },
        });
        if (response.status === 401) expire();
        else nextProbeAt = now() + SESSION_PROBE_BACKOFF_MS;
      }
    } catch {
      // Offline or transient failure: do not sign the user out on a guess.
    } finally {
      checking = false;
    }
  };
  const timer = window.setInterval(() => {
    void check();
  }, SESSION_CHECK_INTERVAL_MS);

  function stop() {
    window.clearInterval(timer);
    for (const eventName of INTERACTION_EVENTS) {
      window.removeEventListener(eventName, onInteraction, { capture: true });
    }
    if (window.fetch === monitoredFetch) {
      window.fetch = originalFetch;
    }
  }

  return () => {
    expired = true;
    stop();
  };
}
