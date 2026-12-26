import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import {
  Activity,
  ArrowLeft,
  Building2,
  CreditCard,
  FileKey,
  Fingerprint,
  FolderOpen,
  KeyRound,
  LayoutDashboard,
  Loader2,
  LogOut,
  Menu,
  PanelRightClose,
  PanelRightOpen,
  RefreshCw,
  ReceiptText,
  Rocket,
  ShieldAlert,
  ShieldCheck,
  Terminal,
  Users,
  X,
  type LucideIcon,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import {
  FormField,
  InlineAlert,
  ModalDialog,
  PasswordInput,
  PasswordStrengthMeter,
  TextInput,
  type AlertVariant,
} from '@/components/ui/form-primitives';
import { SchemaUpdateNotice } from './SchemaUpdateNotice';
import { parseDatabaseFailure, type DatabaseFailureInfo } from './recovery/failureInfo';
import {
  VendorRouteAccessDenied,
  VendorRouteIncompleteTarget,
  VendorRouteNotFound,
} from './VendorRouteStates';
import { useVendorRoute } from '@/lib/useVendorRoute';
import {
  VENDOR_SECTION_LABELS,
  activeSidebarSection,
  canOpenSection,
  canOpenRoute,
  isBusinessSection,
  isIncompleteTarget,
  missingPermissionsForRoute,
  redirectsToQuickInstall,
  visibleNavGroups,
  type VendorSection,
} from '@/lib/vendorRoutes';
import { hasUnsavedChanges } from '@/lib/unsavedChanges';
import { UnsavedChangesDialog, UNSAVED_LEAVE_MESSAGE, useUnsavedNavigationGuard } from '@/components/forms/unsaved-changes-dialog';
import { FaranoBrandMark } from '@/components/brand/FaranoBrandMark';
import { VendorAuthShell } from './auth/VendorAuthShell';
import type { BootstrapStatusDto } from './auth/VendorOnboardingWizard';
import type { RecoveryTab, ResetFragmentContext } from './auth/VendorAccountRecovery';
import { evaluatePasswordClient, normalizeAsciiDigits, toPersianDigits } from '@/lib/persian';
import {
  SESSION_EXPIRED_MESSAGE,
  SESSION_EXPIRED_TITLE,
  startSessionMonitor,
} from '@/lib/sessionMonitor';

const TotpQrCode = lazy(() =>
  import('@/components/ui/totp-qr-code').then(module => ({ default: module.TotpQrCode })),
);
const BusinessLists = lazy(() =>
  import('./BusinessLists').then(module => ({ default: module.BusinessLists })),
);
const QuickInstall = lazy(() =>
  import('./QuickInstall').then(module => ({ default: module.QuickInstall })),
);
const VendorApprovals = lazy(() =>
  import('./VendorApprovals').then(module => ({ default: module.VendorApprovals })),
);
const VendorSales = lazy(() =>
  import('./VendorSales').then(module => ({ default: module.VendorSales })),
);
const VendorLifecycleReadiness = lazy(() =>
  import('./VendorLifecycleReadiness').then(module => ({ default: module.VendorLifecycleReadiness })),
);
const DatabaseFailurePanel = lazy(() =>
  import('./recovery/DatabaseFailurePanel').then(module => ({ default: module.DatabaseFailurePanel })),
);
const DatabaseRecoveryWizard = lazy(() =>
  import('./recovery/DatabaseRecoveryWizard').then(module => ({ default: module.DatabaseRecoveryWizard })),
);
const CustomerSetupWizard = lazy(() => import('./CustomerSetupWizard'));
const CustomerProfile = lazy(() => import('./CustomerProfile'));
const VendorSecurityCenter = lazy(() =>
  import('./VendorSecurityCenter').then(module => ({ default: module.VendorSecurityCenter })),
);
const VendorSecurityOperations = lazy(() =>
  import('./VendorSecurityOperations').then(module => ({ default: module.VendorSecurityOperations })),
);
const VendorLiveMetricsPanel = lazy(() =>
  import('./VendorLiveMetricsPanel').then(module => ({ default: module.VendorLiveMetricsPanel })),
);
const VendorOperationalCommands = lazy(() =>
  import('./VendorOperationalCommands').then(module => ({ default: module.VendorOperationalCommands })),
);
const VendorOnboardingWizard = lazy(() => import('./auth/VendorOnboardingWizard'));
const VendorAccountRecovery = lazy(() => import('./auth/VendorAccountRecovery'));

/**
 * Icon of every page. It lives in the shell (the route module stays free of React imports) but is
 * typed by `VendorSection`, so a new page cannot ship without a sidebar icon.
 */
const SECTION_ICONS: Readonly<Record<VendorSection, LucideIcon>> = {
  overview: LayoutDashboard,
  customers: Users,
  customerSetup: Rocket,
  customerProfile: FolderOpen,
  readiness: Activity,
  installations: Building2,
  contracts: CreditCard,
  licenses: FileKey,
  sales: ReceiptText,
  approvals: ShieldCheck,
  quickInstall: Rocket,
  operationalCommands: Terminal,
  security: KeyRound,
  securityOps: ShieldAlert,
};

type SecondFactorMethod = 'totp' | 'recovery-code';

export type LoginFlowState =
  | 'normal'
  | 'processing'
  | 'wrong-credentials'
  | 'account-disabled-or-locked'
  | 'mfa-required'
  | 'password-change-required'
  | 'network-or-server-error'
  | 'rate-limited'
  | 'authenticated';

type Admin = {
  userName?: string | null;
  fullName?: string | null;
  email?: string | null;
  totpEnabled?: boolean;
  totpDeviceCount?: number;
  passkeyCount?: number;
  recoveryCodesLeft?: number;
  mustChangePassword?: boolean;
  permissions?: string[];
};

type PasskeyRequestOptionsJson = Omit<
  PublicKeyCredentialRequestOptions,
  'challenge' | 'allowCredentials'
> & {
  challenge: string;
  allowCredentials?: Array<Omit<PublicKeyCredentialDescriptor, 'id'> & { id: string }>;
};

type PasskeyCreationOptionsJson = Omit<
  PublicKeyCredentialCreationOptions,
  'challenge' | 'user' | 'excludeCredentials'
> & {
  challenge: string;
  user: Omit<PublicKeyCredentialUserEntity, 'id'> & { id: string };
  excludeCredentials?: Array<Omit<PublicKeyCredentialDescriptor, 'id'> & { id: string }>;
};

type TotpSetup = { sharedKey: string; authenticatorUri: string };
type ApiErrorPayload = { error?: string; errorCode?: string; message?: string; userMessage?: string; title?: string };

/** Reads the stable code / the curated Persian text of an answer, across the legacy and contract shapes. */
function codeOf(payload: ApiErrorPayload): string {
  return typeof payload.errorCode === 'string' && payload.errorCode
    ? payload.errorCode
    : (typeof payload.error === 'string' ? payload.error : '');
}

function textOf(payload: ApiErrorPayload): string | undefined {
  // Legacy `error` may hold either the Persian message (auth replies) or the stable code
  // (business replies) — only plain text is ever used as a message.
  if (typeof payload.userMessage === 'string' && payload.userMessage) return payload.userMessage;
  if (typeof payload.title === 'string' && payload.title) return payload.title;
  if (typeof payload.message === 'string' && payload.message) return payload.message;
  const legacy = payload.error;
  if (typeof legacy === 'string' && legacy.trim() !== '' && /^[a-z][a-z0-9_]{2,63}$/.test(legacy) === false) return legacy;
  return undefined;
}

type ParsedAuthFailure = {
  state: LoginFlowState;
  variant: AlertVariant;
  title: string;
  message: string;
};

function classifyAuthPayload(status: number, payload: ApiErrorPayload): ParsedAuthFailure {
  if (status === 429) {
    return {
      state: 'rate-limited',
      variant: 'warning',
      title: 'محدودیت موقت تعداد تلاش‌ها',
      message:
        'تعداد تلاش‌های ورود بیش از حد مجاز بوده است. لطفاً یک دقیقه صبر کرده و سپس دوباره امتحان کنید.',
    };
  }

  if (status === 423 || codeOf(payload) === 'account_locked') {
    return {
      state: 'account-disabled-or-locked',
      variant: 'warning',
      title: 'حساب به‌صورت موقت قفل یا غیرفعال است',
      message:
        textOf(payload) ??
        'به دلیل تلاش‌های ناموفق متوالی، ورود به این حساب به مدت ۱۵ دقیقه مسدود شده است.',
    };
  }

  if (status === 403) {
    return {
      state: 'account-disabled-or-locked',
      variant: 'error',
      title: 'دسترسی حساب غیرفعال یا محدود شده است',
      message:
        textOf(payload) ??
        'این حساب مجوز ورود فعال به پنل مرکزی فروشنده را ندارد.',
    };
  }

  if (status === 401) {
    return {
      state: 'wrong-credentials',
      variant: 'error',
      title: 'اعتبارنامه تأیید نشد',
      message:
        'نام کاربری، رمز عبور یا کد تأیید دومرحله‌ای نادرست است، یا حساب مدیر هنوز فعال‌سازی نشده است.',
    };
  }

  const code = codeOf(payload);
  if (status === 503 && code.startsWith('schema_') && textOf(payload)) {
    return {
      state: 'network-or-server-error',
      variant: 'warning',
      title: 'دیتابیس آماده نیست',
      message: textOf(payload)!,
    };
  }

  if (status >= 500) {
    return {
      state: 'network-or-server-error',
      variant: 'error',
      title: 'خطای سرور مرکزی',
      message:
        'پاسخ معتبری از سرویس احراز هویت دریافت نشد. وضعیت اتصال سرور و دیتابیس را بررسی و دوباره تلاش کنید.',
    };
  }

  return {
    state: 'wrong-credentials',
    variant: 'error',
    title: 'درخواست انجام نشد',
    message:
      textOf(payload) ??
      'اطلاعات ارسالی معتبر نیست؛ ورودی‌ها را بررسی و دوباره تلاش کنید.',
  };
}

async function classifyApiFailure(response: Response): Promise<ParsedAuthFailure> {
  let payload: ApiErrorPayload = {};
  try {
    payload = (await response.json()) as ApiErrorPayload;
  } catch {
    payload = {};
  }
  return classifyAuthPayload(response.status, payload);
}

async function apiError(response: Response): Promise<string> {
  const classified = await classifyApiFailure(response);
  return classified.message;
}

function decodeBase64Url(value: string): ArrayBuffer {
  const normalized = value.replace(/-/g, '+').replace(/_/g, '/');
  const binary = atob(normalized + '='.repeat((4 - (normalized.length % 4)) % 4));
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes.buffer;
}

function encodeBase64Url(value: ArrayBuffer): string {
  const bytes = new Uint8Array(value);
  let binary = '';
  for (let i = 0; i < bytes.length; i++) {
    binary += String.fromCharCode(bytes[i]!);
  }
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function decodeCredentialDescriptors<
  T extends { id: string; type: PublicKeyCredentialType; transports?: AuthenticatorTransport[] },
>(items: T[] | undefined): PublicKeyCredentialDescriptor[] | undefined {
  return items?.map(item => ({
    id: decodeBase64Url(item.id),
    type: item.type,
    ...(item.transports ? { transports: item.transports } : {}),
  }));
}

function serializeAssertion(credential: PublicKeyCredential): string {
  const response = credential.response as AuthenticatorAssertionResponse;
  return JSON.stringify({
    id: credential.id,
    rawId: encodeBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment,
    response: {
      clientDataJSON: encodeBase64Url(response.clientDataJSON),
      authenticatorData: encodeBase64Url(response.authenticatorData),
      signature: encodeBase64Url(response.signature),
      userHandle: response.userHandle ? encodeBase64Url(response.userHandle) : null,
    },
    clientExtensionResults: credential.getClientExtensionResults(),
  });
}

function serializeAttestation(credential: PublicKeyCredential): string {
  const response = credential.response as AuthenticatorAttestationResponse;
  return JSON.stringify({
    id: credential.id,
    rawId: encodeBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment,
    response: {
      clientDataJSON: encodeBase64Url(response.clientDataJSON),
      attestationObject: encodeBase64Url(response.attestationObject),
      transports: response.getTransports?.() ?? [],
    },
    clientExtensionResults: credential.getClientExtensionResults(),
  });
}

function requireWebAuthn(): void {
  if (
    !window.isSecureContext ||
    !navigator.credentials ||
    typeof PublicKeyCredential === 'undefined'
  ) {
    throw new Error('ورود با کلید عبور فقط در مرورگر سازگار و اتصال امن HTTPS در دسترس است.');
  }
}

function parseUrlResetFragment(): ResetFragmentContext | null {
  if (typeof window === 'undefined' || !window.location.hash) {
    return null;
  }
  const raw = window.location.hash.replace(/^#/, '');
  const params = new URLSearchParams(raw);
  if (params.get('recovery') !== 'reset') {
    return null;
  }
  const userId = params.get('uid')?.trim() ?? '';
  const token = params.get('token')?.trim() ?? '';
  if (!userId || !token) {
    return null;
  }
  return { userId, token };
}

export default function App() {
  const [admin, setAdmin] = useState<Admin | null>(null);
  const [checking, setChecking] = useState(true);
  const [bootstrapStatus, setBootstrapStatus] = useState<BootstrapStatusDto | null>(null);
  const [unauthView, setUnauthView] = useState<'signin' | 'onboarding' | 'recovery'>('signin');
  const [recoveryTab, setRecoveryTab] = useState<RecoveryTab>('password');
  const [resetContext, setResetContext] = useState<ResetFragmentContext | null>(null);

  const [loginState, setLoginState] = useState<LoginFlowState>('normal');
  const [stepMode, setStepMode] = useState<'password' | 'mfa'>('password');
  const [secondFactorMethod, setSecondFactorMethod] = useState<SecondFactorMethod>('totp');

  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [recoveryCodeInput, setRecoveryCodeInput] = useState('');
  const [busy, setBusy] = useState(false);

  const [alertInfo, setAlertInfo] = useState<{
    variant: AlertVariant;
    title?: string;
    message: string;
  } | null>(null);
  const [notice, setNotice] = useState('');
  const [dbFailure, setDbFailure] = useState<DatabaseFailureInfo | null>(null);
  const [dbRecoveryOpen, setDbRecoveryOpen] = useState(false);

  const [navOpen, setNavOpen] = useState(false);
  const mobileMenuButtonRef = useRef<HTMLButtonElement | null>(null);
  // The mobile drawer is a modal surface: while it is open, Escape closes it exactly like the
  // scrim and the close button do. The keydown listener is attached only while the drawer is open
  // (with the drawer closed, Escape keeps its existing meaning — e.g. dialog cancel — untouched),
  // and the effect removes it again on every drawer close and on unmount, so no listener survives
  // the shell, fires twice or leaks.
  useEffect(() => {
    if (!navOpen) return undefined;
    // Both the drawer and a dialog opened on top of it (focus trap, unsaved-changes prompt) are
    // bubble-phase window listeners, so they fire in registration order — the drawer's runs first
    // and would see `defaultPrevented === false` before the dialog consumes the key. The drawer
    // therefore never decides synchronously: it lets every other handler run first and closes
    // itself only if, once the whole dispatch has settled, nobody claimed the key. A dialog above
    // the drawer keeps ownership (first Escape cancels the dialog, the drawer stays open); with
    // no consumer, the next Escape closes the drawer exactly as before.
    let closeTimer: number | undefined;
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      window.clearTimeout(closeTimer);
      closeTimer = window.setTimeout(() => {
        if (event.defaultPrevented) return;
        const sidebar = document.getElementById('vendor-sidebar');
        if (sidebar?.contains(document.activeElement)) {
          mobileMenuButtonRef.current?.focus();
        }
        setNavOpen(false);
      }, 0);
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => {
      window.clearTimeout(closeTimer);
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [navOpen]);
  // Desktop-only collapsed (icon rail) state. Non-sensitive per-viewer convenience:
  // storage may be empty or throw, so every access is guarded.
  const [navCollapsed, setNavCollapsed] = useState(() => {
    try {
      return window.localStorage.getItem('vendor.nav.collapsed') === '1';
    } catch {
      return false;
    }
  });
  const toggleNavCollapsed = useCallback(() => {
    setNavCollapsed(current => {
      const next = !current;
      try {
        window.localStorage.setItem('vendor.nav.collapsed', next ? '1' : '0');
      } catch {
        /* storage unavailable: the choice only lasts for this page view */
      }
      return next;
    });
  }, []);
  // The URL is the single source of truth for the visible page. Menu items, in-page buttons,
  // refresh, a pasted deep link and browser Back/Forward all end up here, so the rendered page,
  // the highlighted menu item and the address bar can never disagree.
  //
  // A browser-driven change (Back/Forward, a hand-edited URL) is deferred while a form holds
  // unsaved edits: the same UnsavedChangesDialog decides, and cancelling restores the address of
  // the page the operator stays on. The first render (a deep link) never defers.
  const {
    route,
    locationRevision,
    navigate,
    pendingExternal,
    acceptPending,
    rejectPending,
  } = useVendorRoute({ shouldDeferExternalChange: hasUnsavedChanges });
  const opensQuickInstall = redirectsToQuickInstall(route, admin?.permissions);
  const activeSection = opensQuickInstall ? 'quickInstall' : route.section;
  useEffect(() => {
    if (opensQuickInstall) navigate('quickInstall', {}, { replace: true });
  }, [opensQuickInstall, navigate]);
  // Opaque server ids of the customer the setup wizard / profile addresses. They travel in the URL
  // so a refresh or a shared link reopens the same customer instead of the overview.
  const customerTarget = useMemo(
    () => ({ customerId: route.customerId, setupId: route.setupId }),
    [route.customerId, route.setupId],
  );
  const [customerViewKey, setCustomerViewKey] = useState(0);
  // Customer pages are keyed by an explicit re-open AND by location changes the shell did not make
  // itself (Back/Forward, a pasted link). Jumping from one customer to another therefore mounts a
  // fresh page with only the new customer's state, while writing the ids of the record already on
  // screen back into the URL does not remount and does not drop the wizard's draft.
  const customerPageKey = `${locationRevision}:${customerViewKey}`;
  const goToSection = useCallback(
    (section: VendorSection, target: { customerId?: string; setupId?: string } = {}) => {
      navigate(section, target);
    },
    [navigate],
  );
  const replaceSectionTarget = useCallback(
    (section: VendorSection, target: { customerId?: string; setupId?: string }) => {
      navigate(section, target, { replace: true });
    },
    [navigate],
  );
  // Unsaved Changes Guard (PR-C): section switches are internal navigation and must warn
  // before a dirty form (or a retained wizard draft) is discarded.
  const navGuard = useUnsavedNavigationGuard();
  // `guard`/`cancel` are stable callbacks; the guard object itself is rebuilt on every render, so an
  // effect that depended on it would re-open the dialog on each render of a parked transition.
  const { guard: guardNavigation, cancel: cancelGuard } = navGuard;
  const externalDialogRef = useRef(false);
  // A parked browser transition goes through the very same dialog and the very same pending slot,
  // so a guarded Back press can never open a second prompt next to an internal navigation prompt.
  useEffect(() => {
    if (pendingExternal) {
      if (externalDialogRef.current) return;
      externalDialogRef.current = true;
      guardNavigation(acceptPending, UNSAVED_LEAVE_MESSAGE);
      return;
    }
    if (!externalDialogRef.current) return;
    // The parked transition is gone (the operator moved Forward again, or another action applied):
    // its dialog has nothing left to decide and must not stay on screen with a dead confirm button.
    externalDialogRef.current = false;
    cancelGuard();
  }, [pendingExternal, acceptPending, guardNavigation, cancelGuard]);
  const cancelNavigation = useCallback(() => {
    externalDialogRef.current = false;
    navGuard.cancel();
    // Dropping a parked browser transition also puts the address bar back on the rendered page.
    rejectPending();
  }, [navGuard, rejectPending]);
  const openCustomerSetup = useCallback((target: { customerId?: string; setupId?: string }) => {
    navGuard.guard(() => {
      setCustomerViewKey(key => key + 1);
      goToSection('customerSetup', target);
    }, UNSAVED_LEAVE_MESSAGE);
  }, [navGuard.guard, goToSection]);
  const openCustomerProfile = useCallback((customerId: string) => {
    navGuard.guard(() => {
      setCustomerViewKey(key => key + 1);
      goToSection('customerProfile', { customerId });
    }, UNSAVED_LEAVE_MESSAGE);
  }, [navGuard.guard, goToSection]);
  const [totpSetup, setTotpSetup] = useState<TotpSetup | null>(null);
  const [totpSetupCode, setTotpSetupCode] = useState('');
  const [regeneratedCodes, setRegeneratedCodes] = useState<string[] | null>(null);

  const [initialCurrentPassword, setInitialCurrentPassword] = useState('');
  const [initialNewPassword, setInitialNewPassword] = useState('');
  const [initialConfirmPassword, setInitialConfirmPassword] = useState('');

  const passwordInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    let active = true;

    const fragmentReset = parseUrlResetFragment();
    if (fragmentReset) {
      setResetContext(fragmentReset);
      setRecoveryTab('reset-confirm');
      setUnauthView('recovery');
      try {
        window.history.replaceState(
          null,
          '',
          window.location.pathname + window.location.search,
        );
        // replaceState fires no event; tell the router the address it rendered is gone so the
        // scrubbed recovery link never leaves the shell on an unknown-route page.
        window.dispatchEvent(
          typeof HashChangeEvent === 'function'
            ? new HashChangeEvent('hashchange')
            : new Event('hashchange'),
        );
      } catch {
        // Ignore history state errors in restricted test environments.
      }
    }

    (async () => {
      let initialDbFailure: DatabaseFailureInfo | null = null;
      try {
        const meResponse = await fetch('/api/auth/me', {
          credentials: 'same-origin',
          cache: 'no-store',
        });
        if (meResponse.ok && active) {
          const meData = (await meResponse.json()) as Admin;
          setAdmin(meData);
          setLoginState(
            meData.mustChangePassword ? 'password-change-required' : 'authenticated',
          );
          return;
        }
        if (meResponse && !meResponse.ok) {
          try {
            const meBody: unknown = await meResponse.json();
            initialDbFailure = parseDatabaseFailure(
              meResponse.status,
              meBody,
              meResponse.headers?.get?.('X-Correlation-Id'),
            );
          } catch {
            initialDbFailure = null;
          }
        }
      } catch {
        // Continue to bootstrap check if unauthenticated or offline.
      }

      try {
        const bootResponse = await fetch('/api/bootstrap/status', {
          credentials: 'same-origin',
          cache: 'no-store',
        });
        if (bootResponse && bootResponse.ok && active) {
          const bootData = (await bootResponse.json()) as BootstrapStatusDto;
          if (typeof bootData.requiresBootstrap === 'boolean') {
            setBootstrapStatus(bootData);
            if (bootData.requiresBootstrap && !fragmentReset) {
              setUnauthView('onboarding');
            }
          }
          if (initialDbFailure) {
            setDbFailure(initialDbFailure);
          }
        } else if (bootResponse && !bootResponse.ok && active) {
          let bootDbFailure: DatabaseFailureInfo | null = null;
          try {
            const bootBody: unknown = await bootResponse.json();
            bootDbFailure = parseDatabaseFailure(
              bootResponse.status,
              bootBody,
              bootResponse.headers?.get?.('X-Correlation-Id'),
            );
          } catch {
            bootDbFailure = null;
          }
          const effective = bootDbFailure ?? initialDbFailure;
          if (effective) {
            setDbFailure(effective);
          }
        }
      } catch {
        // Keep initial session-check DB failure visible even when bootstrap fails or json() throws.
        if (active && initialDbFailure) {
          setDbFailure(initialDbFailure);
        }
      } finally {
        if (active) {
          setChecking(false);
        }
      }
    })().finally(() => {
      if (active) {
        setChecking(false);
      }
    });

    return () => {
      active = false;
    };
  }, []);

  // One idle-timeout behaviour for every page and API call while an administrator is signed in
  // (server: VendorSessionPolicy, 30 minutes sliding). Expiry returns to sign-in with a message.
  const signedIn = admin !== null;
  useEffect(() => {
    if (!signedIn) return undefined;
    return startSessionMonitor({
      onExpired: () => {
        setAdmin(null);
        setStepMode('password');
        setSecondFactorMethod('totp');
        setLoginState('normal');
        setDbFailure(null);
        setUnauthView('signin');
        setPassword('');
        setCode('');
        setRecoveryCodeInput('');
        setTotpSetup(null);
        setRegeneratedCodes(null);
        setNavOpen(false);
        setNotice('');
        setAlertInfo({ variant: 'warning', title: SESSION_EXPIRED_TITLE, message: SESSION_EXPIRED_MESSAGE });
      },
    });
  }, [signedIn]);

  const fetchCsrfToken = useCallback(async (): Promise<string> => {
    const response = await fetch('/api/auth/antiforgery', {
      credentials: 'same-origin',
      cache: 'no-store',
    });
    if (!response.ok) {
      throw new Error('دریافت توکن امنیتی ضدجعل درخواست ناموفق بود.');
    }
    const data = (await response.json()) as { requestToken?: string };
    if (!data.requestToken) {
      throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');
    }
    return data.requestToken;
  }, []);

  async function submitSignIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;

    setBusy(true);
    setLoginState('processing');
    setDbFailure(null);
    setAlertInfo(null);
    setNotice('');

    try {
      const csrf = await fetchCsrfToken();

      if (stepMode === 'password') {
        const response = await fetch('/api/auth/password', {
          method: 'POST',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: {
            'Content-Type': 'application/json',
            'X-CSRF-TOKEN': csrf,
          },
          body: JSON.stringify({
            userName: userName.trim(),
            password,
          }),
        });

        if (!response.ok) {
          let failurePayload: ApiErrorPayload = {};
          try {
            failurePayload = (await response.json()) as ApiErrorPayload;
          } catch {
            failurePayload = {};
          }
          const failure = classifyAuthPayload(response.status, failurePayload);
          const dbInfo = parseDatabaseFailure(
            response.status,
            failurePayload,
            response.headers?.get?.('X-Correlation-Id'),
          );
          setLoginState(failure.state);
          setDbFailure(dbInfo);
          setAlertInfo(
            dbInfo
              ? null
              : { variant: failure.variant, title: failure.title, message: failure.message },
          );
          setPassword('');
          window.requestAnimationFrame(() => passwordInputRef.current?.focus());
          return;
        }

        const result = (await response.json()) as {
          requiresSecondFactor?: boolean;
          method?: string;
        };
        if (!result.requiresSecondFactor || result.method !== 'totp') {
          throw new Error('پاسخ احراز هویت با قرارداد امنیتی مورد انتظار سازگار نیست.');
        }

        setStepMode('mfa');
        setSecondFactorMethod('totp');
        setLoginState('mfa-required');
        setPassword('');
        setNotice('رمز عبور تأیید شد؛ اکنون عامل دوم احراز هویت را وارد کنید.');
        return;
      }

      // Second factor verification (TOTP or single-use Recovery Code)
      const endpoint =
        secondFactorMethod === 'totp'
          ? '/api/auth/totp/verify'
          : '/api/auth/recovery-code/verify';
      const payload =
        secondFactorMethod === 'totp'
          ? { code: normalizeAsciiDigits(code).trim() }
          : { recoveryCode: recoveryCodeInput.trim() };

      const verifyResponse = await fetch(endpoint, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify(payload),
      });

      if (!verifyResponse.ok) {
        // Two failures mean the submitted code is already burned: a 503 session_issue_failed (code
        // verified, durable session was not created) and a 401 totp_code_already_used (anti-replay
        // guard rejected a code that was valid earlier). Keeping the code in the form would invite
        // resubmissions that can never succeed, so it is cleared and the operator is told why.
        if (verifyResponse.status === 401 || verifyResponse.status === 503) {
          let failurePayload: ApiErrorPayload = {};
          try {
            failurePayload = (await verifyResponse.clone().json()) as ApiErrorPayload;
          } catch {
            failurePayload = {};
          }
          if (failurePayload.errorCode === 'session_issue_failed') {
            setCode('');
            setLoginState('mfa-required');
            setAlertInfo({
              variant: 'error',
              title: 'نشست امن ثبت نشد',
              message:
                'کد تأیید پذیرفته شد اما نشست امن سمت سرور ثبت نشد. این کد مصرف شده است؛ پس از پایان دورهٔ ۳۰ ثانیه‌ای، کد تازهٔ Authenticator را وارد کنید.',
            });
            return;
          }
          if (failurePayload.errorCode === 'totp_code_already_used') {
            setCode('');
            setLoginState('mfa-required');
            setAlertInfo({
              variant: 'error',
              title: 'این کد قبلاً استفاده شده است',
              message:
                'کد واردشده در تلاش قبلی مصرف شده است و دوباره پذیرفته نمی‌شود. پس از پایان دورهٔ ۳۰ ثانیه‌ای، کد تازهٔ Authenticator را وارد کنید.',
            });
            return;
          }
        }

        const failure = await classifyApiFailure(verifyResponse);
        setLoginState(failure.state === 'rate-limited' ? 'rate-limited' : 'mfa-required');
        setAlertInfo({
          variant: failure.variant,
          title: failure.title,
          message: failure.message,
        });
        return;
      }

      const meResponse = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!meResponse.ok) {
        setAdmin(null);
        setCode('');
        setRecoveryCodeInput('');
        throw new Error('نشست معتبر پس از تأیید عامل دوم ایجاد نشد؛ دوباره وارد شوید.');
      }

      const meData = (await meResponse.json()) as Admin;
      setCode('');
      setRecoveryCodeInput('');
      setLoginState(
        meData.mustChangePassword ? 'password-change-required' : 'authenticated',
      );
      setAdmin(meData);
    } catch (err) {
      setLoginState('network-or-server-error');
      setAlertInfo({
        variant: 'error',
        title: 'اختلال در ارتباط با سامانه',
        message:
          err instanceof Error && !err.message.includes('Failed to fetch')
            ? err.message
            : 'برقراری ارتباط با سرور مرکزی ممکن نشد. اتصال شبکه و وضعیت سرویس را بررسی کنید.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function passkeyLogin() {
    if (busy) return;
    setBusy(true);
    setLoginState('processing');
    setAlertInfo(null);
    setDbFailure(null);
    setNotice('');
    try {
      requireWebAuthn();
      const csrf = await fetchCsrfToken();
      const optionResponse = await fetch('/api/auth/passkey/options', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({ userName: userName.trim() || null }),
      });
      if (!optionResponse.ok) {
        throw new Error(await apiError(optionResponse));
      }
      const json = (await optionResponse.json()) as PasskeyRequestOptionsJson;
      const { challenge, allowCredentials, ...rest } = json;
      const options: PublicKeyCredentialRequestOptions = {
        ...rest,
        challenge: decodeBase64Url(challenge),
        ...(allowCredentials
          ? {
              allowCredentials: decodeCredentialDescriptors(
                allowCredentials as unknown as Array<{
                  id: string;
                  type: PublicKeyCredentialType;
                  transports?: AuthenticatorTransport[];
                }>,
              )!,
            }
          : {}),
      };
      const credential = await navigator.credentials.get({ publicKey: options });
      if (!credential || !(credential instanceof PublicKeyCredential)) {
        throw new Error('تأیید کلید عبور انجام نشد.');
      }
      const verify = await fetch('/api/auth/passkey/sign-in', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({ credentialJson: serializeAssertion(credential) }),
      });
      if (!verify.ok) {
        throw new Error(await apiError(verify));
      }
      const me = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!me.ok) {
        throw new Error('نشست معتبر پس از تأیید کلید عبور ایجاد نشد.');
      }
      const meData = (await me.json()) as Admin;
      setPassword('');
      setCode('');
      setLoginState(
        meData.mustChangePassword ? 'password-change-required' : 'authenticated',
      );
      setAdmin(meData);
    } catch (err) {
      setLoginState('normal');
      setDbFailure(null);
      setAlertInfo({
        variant: 'error',
        title: 'ورود با کلید عبور انجام نشد',
        message:
          err instanceof DOMException && err.name === 'NotAllowedError'
            ? 'درخواست کلید عبور لغو شد یا زمان آن پایان یافت.'
            : err instanceof Error
              ? err.message
              : 'ورود با کلید عبور ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function registerPasskey() {
    if (busy) return;
    setBusy(true);
    setAlertInfo(null);
    setNotice('');
    try {
      requireWebAuthn();
      const csrf = await fetchCsrfToken();
      const optionResponse = await fetch('/api/auth/passkey/creation-options', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!optionResponse.ok) {
        throw new Error(await apiError(optionResponse));
      }
      const json = (await optionResponse.json()) as PasskeyCreationOptionsJson;
      const { challenge, user, excludeCredentials, ...rest } = json;
      const options: PublicKeyCredentialCreationOptions = {
        ...rest,
        challenge: decodeBase64Url(challenge),
        user: { ...user, id: decodeBase64Url(user.id) },
        ...(excludeCredentials
          ? {
              excludeCredentials: decodeCredentialDescriptors(
                excludeCredentials as unknown as Array<{
                  id: string;
                  type: PublicKeyCredentialType;
                  transports?: AuthenticatorTransport[];
                }>,
              )!,
            }
          : {}),
      };
      const credential = await navigator.credentials.create({ publicKey: options });
      if (!credential || !(credential instanceof PublicKeyCredential)) {
        throw new Error('ثبت کلید عبور تکمیل نشد.');
      }
      const register = await fetch('/api/auth/passkey/register', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          credentialJson: serializeAttestation(credential),
          displayName: 'کلید عبور مرورگر',
        }),
      });
      if (!register.ok) {
        throw new Error(await apiError(register));
      }
      const me = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!me.ok) {
        throw new Error('نشست پس از ثبت کلید عبور معتبر نماند.');
      }
      setAdmin((await me.json()) as Admin);
      setNotice('کلید عبور با موفقیت ثبت شد.');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message:
          err instanceof DOMException && err.name === 'NotAllowedError'
            ? 'ثبت کلید عبور لغو شد یا زمان آن پایان یافت.'
            : err instanceof Error
              ? err.message
              : 'ثبت کلید عبور ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function startTotpSetup() {
    if (busy) return;
    setBusy(true);
    setAlertInfo(null);
    setNotice('');
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/totp/setup', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await apiError(response));
      }
      const data = (await response.json()) as TotpSetup;
      if (!data.sharedKey || !data.authenticatorUri) {
        throw new Error('اطلاعات راه‌اندازی احراز هویت ناقص است.');
      }
      setTotpSetup(data);
      setTotpSetupCode('');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message: err instanceof Error ? err.message : 'راه‌اندازی TOTP ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function confirmTotpSetup(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setAlertInfo(null);
    setNotice('');
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/totp/confirm', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({ code: normalizeAsciiDigits(totpSetupCode).trim() }),
      });
      if (!response.ok) {
        throw new Error(await apiError(response));
      }
      const me = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!me.ok) {
        setAdmin(null);
        setTotpSetup(null);
        setTotpSetupCode('');
        throw new Error('نشست معتبر پس از فعال‌سازی TOTP تأیید نشد؛ دوباره وارد شوید.');
      }
      setAdmin((await me.json()) as Admin);
      setTotpSetup(null);
      setTotpSetupCode('');
      setNotice('احراز هویت TOTP فعال شد. کلید مشترک را از این صفحه خارج نکنید.');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تأیید TOTP ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function regenerateRecoveryCodes() {
    if (busy) return;
    setBusy(true);
    setAlertInfo(null);
    setNotice('');
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/recovery-codes/regenerate', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await apiError(response));
      }
      const payload = (await response.json()) as { recoveryCodes: string[] };
      setRegeneratedCodes(payload.recoveryCodes);
      const me = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (me.ok) {
        setAdmin((await me.json()) as Admin);
      }
      setNotice('کدهای بازیابی جدید تولید شد؛ کدهای قبلی از این لحظه باطل هستند.');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تولید مجدد کدهای بازیابی انجام نشد.',
      });
    } finally {
      setBusy(false);
    }
  }

  const initialPasswordAssessment = useMemo(
    () =>
      evaluatePasswordClient(
        initialNewPassword,
        admin?.userName ?? '',
        admin?.email ?? '',
      ),
    [initialNewPassword, admin?.userName, admin?.email],
  );

  async function changeInitialPassword(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setAlertInfo(null);
    setNotice('');

    if (initialNewPassword !== initialConfirmPassword) {
      setAlertInfo({
        variant: 'error',
        message: 'تکرار گذرواژه با گذرواژه جدید یکسان نیست.',
      });
      return;
    }
    if (!initialPasswordAssessment.isValid) {
      setAlertInfo({
        variant: 'error',
        message: 'گذرواژه جدید باید دست‌کم ۱۴ نویسه و دارای تنوع کامل امنیتی باشد.',
      });
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/change-password', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          currentPassword: initialCurrentPassword,
          newPassword: initialNewPassword,
        }),
      });
      if (!response.ok) {
        throw new Error(await apiError(response));
      }
      const me = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!me.ok) {
        throw new Error(
          'گذرواژه تغییر کرد، اما بازیابی وضعیت نشست ناموفق بود. صفحه را دوباره بارگذاری کنید.',
        );
      }
      const meData = (await me.json()) as Admin;
      setAdmin(meData);
      setLoginState('authenticated');
      setInitialCurrentPassword('');
      setInitialNewPassword('');
      setInitialConfirmPassword('');
      setNotice('گذرواژه اولیه با موفقیت تغییر کرد. اکنون می‌توانید وارد فضای مدیریتی شوید.');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تغییر گذرواژه انجام نشد.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function logout() {
    setBusy(true);
    setAlertInfo(null);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/logout', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await apiError(response));
      }
      setAdmin(null);
      setStepMode('password');
      setSecondFactorMethod('totp');
      setLoginState('normal');
      setDbFailure(null);
      setPassword('');
      setCode('');
      setRecoveryCodeInput('');
      setTotpSetup(null);
      setNotice('با موفقیت از حساب مدیریتی خارج شدید.');
    } catch (err) {
      setAlertInfo({
        variant: 'error',
        message: err instanceof Error ? err.message : 'خروج انجام نشد.',
      });
    } finally {
      setBusy(false);
    }
  }

  if (checking) {
    return (
      <main className="fn-boot-screen" aria-live="polite" dir="rtl">
        <FaranoBrandMark size="lg" />
        <div className="flex items-center gap-2 text-sm font-semibold text-slate-600">
          <Loader2 className="size-4 animate-spin text-[#163554]" />
          <span>در حال بررسی نشست امن سامانه مرکزی…</span>
        </div>
      </main>
    );
  }

  if (!admin) {
    if (dbRecoveryOpen) {
      return (
        <Suspense
          fallback={
            <main className="fn-boot-screen" aria-live="polite" dir="rtl">
              <FaranoBrandMark size="md" />
              <p className="text-sm text-slate-600">در حال باز کردن ویزارد بازیابی دیتابیس…</p>
            </main>
          }
        >
          <DatabaseRecoveryWizard onClose={() => setDbRecoveryOpen(false)} />
        </Suspense>
      );
    }
    if (unauthView === 'onboarding' && bootstrapStatus?.requiresBootstrap) {
      return (
        <Suspense
          fallback={
            <main className="fn-boot-screen" aria-live="polite" dir="rtl">
              <FaranoBrandMark size="md" />
              <p className="text-sm text-slate-600">در حال آماده‌سازی محیط راه‌اندازی فرانو…</p>
            </main>
          }
        >
          <VendorOnboardingWizard
            status={bootstrapStatus}
            fetchCsrfToken={fetchCsrfToken}
            onCompleted={activatedAdmin => {
              setBootstrapStatus(prev =>
                prev ? { ...prev, requiresBootstrap: false, canBootstrap: false } : null,
              );
              setUnauthView('signin');
              setLoginState('authenticated');
              setAdmin(activatedAdmin);
            }}
            onSwitchToSignIn={() => setUnauthView('signin')}
          />
        </Suspense>
      );
    }

    if (unauthView === 'recovery') {
      return (
        <Suspense
          fallback={
            <main className="fn-boot-screen" aria-live="polite" dir="rtl">
              <FaranoBrandMark size="md" />
              <p className="text-sm text-slate-600">در حال بارگذاری مرکز بازیابی امن…</p>
            </main>
          }
        >
          <VendorAccountRecovery
            initialTab={recoveryTab}
            resetContext={resetContext}
            initialEmailConfigured={bootstrapStatus?.emailProviderConfigured}
            fetchCsrfToken={fetchCsrfToken}
            onBackToSignIn={() => {
              setResetContext(null);
              setUnauthView('signin');
            }}
            onPasswordResetSuccess={successNotice => {
              setResetContext(null);
              setUnauthView('signin');
              setStepMode('password');
              setLoginState('normal');
              setDbFailure(null);
              setAlertInfo(null);
              setNotice(successNotice);
            }}
          />
        </Suspense>
      );
    }

    return (
      <VendorAuthShell
        eyebrow="درگاه احراز هویت مدیران مرکزی"
        title={
          stepMode === 'password'
            ? 'به پنل مرکزی وارد شوید'
            : secondFactorMethod === 'totp'
              ? 'تأیید هویت دومرحله‌ای'
              : 'ورود با کد بازیابی یک‌بارمصرف'
        }
        subtitle={
          stepMode === 'password'
            ? 'اطلاعات حساب مدیر فروشنده را برای ایجاد نشست امن وارد کنید.'
            : secondFactorMethod === 'totp'
              ? `کد شش‌رقمی فعلی برنامه احراز هویت را برای «${userName}» وارد کنید.`
              : `یکی از کدهای بازیابی یک‌بارمصرف ذخیره‌شده برای «${userName}» را وارد نمایید.`
        }
        footerNote={
          <div className="space-y-3">
            {bootstrapStatus?.requiresBootstrap ? (
              <div className="fn-onboarding-banner">
                <div className="min-w-0">
                  <strong className="block text-xs font-extrabold text-slate-900">
                    سامانه هنوز راه‌اندازی اولیه نشده است
                  </strong>
                  <span className="block text-xs text-slate-600">
                    نخستین حساب مدیر مرکزی را از طریق ویزارد گرافیکی امن ایجاد کنید.
                  </span>
                </div>
                <Button
                  type="button"
                  size="sm"
                  onClick={() => {
                    setAlertInfo(null);
                    setUnauthView('onboarding');
                  }}
                  className="fn-primary-cta shrink-0"
                >
                  راه‌اندازی اولیه فرانو
                </Button>
              </div>
            ) : null}

            <div className="fn-security-strip">
              <ShieldCheck className="size-4 shrink-0 text-[#0f6a73]" aria-hidden="true" />
              <div className="min-w-0">
                <strong>نشست محافظت‌شده هم‌مبدأ</strong>
                <small>
                  کوکی HttpOnly با پیشوند __Host-، انقضای ۱۵ دقیقه‌ای و توکن ضدجعل درخواست در حافظه.
                </small>
              </div>
            </div>
            <p className="text-center text-[11px] text-slate-400">
              این درگاه صرفاً مختص مدیران مجاز سامانه مرکزی فروشنده فرانو است.
            </p>
          </div>
        }
      >
        <Card className="fn-surface-card" data-login-state={loginState}>
          <CardHeader>
            <CardTitle>
              {stepMode === 'password'
                ? 'ورود امن مدیر فروشنده'
                : secondFactorMethod === 'totp'
                  ? 'کد یک‌بارمصرف (TOTP)'
                  : 'کد بازیابی اضطراری MFA'}
            </CardTitle>
            <CardDescription>
              {stepMode === 'password'
                ? 'ورود فقط با حساب مدیر فعال و مجهز به احراز هویت چندعاملی امکان‌پذیر است.'
                : secondFactorMethod === 'totp'
                  ? 'کد ۶ رقمی برنامه Authenticator را وارد کنید.'
                  : 'کد بازیابی پس از یک‌بار مصرف به‌صورت خودکار باطل خواهد شد.'}
            </CardDescription>
          </CardHeader>

          <CardContent>
            <form className="space-y-4" onSubmit={submitSignIn}>
              {stepMode === 'password' ? (
                <>
                  <FormField id="username" label="نام کاربری یا ایمیل" required>
                    <TextInput
                      dir="auto"
                      autoComplete="username"
                      required
                      maxLength={256}
                      value={userName}
                      onChange={e => setUserName(e.target.value)}
                      placeholder="central.admin یا admin@company.example"
                      disabled={busy}
                    />
                  </FormField>

                  <FormField
                    id="password"
                    label="رمز عبور"
                    required
                    badge={
                      <button
                        type="button"
                        className="fn-link-btn text-xs"
                        onClick={() => {
                          setAlertInfo(null);
                          setNotice('');
                          setRecoveryTab('password');
                          setUnauthView('recovery');
                        }}
                      >
                        فراموشی رمز یا نام کاربری؟
                      </button>
                    }
                  >
                    <PasswordInput
                      ref={passwordInputRef}
                      autoComplete="current-password"
                      required
                      maxLength={1024}
                      value={password}
                      onChange={e => setPassword(e.target.value)}
                      placeholder="گذرواژه حساب مدیر"
                      disabled={busy}
                    />
                  </FormField>
                </>
              ) : secondFactorMethod === 'totp' ? (
                <>
                  <FormField
                    id="totp"
                    label="کد احراز هویت"
                    required
                    hint="کد ۶ رقمی برنامه Authenticator را وارد کنید."
                  >
                    <TextInput
                      dir="ltr"
                      autoComplete="one-time-code"
                      inputMode="numeric"
                      pattern="[0-9]{6}"
                      minLength={6}
                      maxLength={6}
                      required
                      value={code}
                      onChange={e =>
                        setCode(normalizeAsciiDigits(e.target.value).replace(/\D/g, '').slice(0, 6))
                      }
                      placeholder="123456"
                      className="text-center font-mono text-base tracking-[0.3em]"
                      disabled={busy}
                    />
                  </FormField>

                  <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                    <button
                      type="button"
                      className="fn-link-btn"
                      onClick={() => {
                        setStepMode('password');
                        setLoginState('normal');
                        setDbFailure(null);
                        setCode('');
                        setAlertInfo(null);
                        setNotice('');
                      }}
                    >
                      بازگشت به ورود
                    </button>
                    <button
                      type="button"
                      className="fn-link-btn"
                      onClick={() => {
                        setSecondFactorMethod('recovery-code');
                        setCode('');
                        setAlertInfo(null);
                        setNotice('');
                      }}
                    >
                      استفاده از کد بازیابی یک‌بارمصرف
                    </button>
                  </div>
                </>
              ) : (
                <>
                  <FormField
                    id="recovery-code"
                    label="کد بازیابی یک‌بارمصرف"
                    required
                    hint="کد ۱۰ نویسه‌ای ذخیره‌شده هنگام فعال‌سازی MFA (با یا بدون خط تیره)."
                  >
                    <TextInput
                      dir="ltr"
                      autoComplete="off"
                      required
                      maxLength={32}
                      value={recoveryCodeInput}
                      onChange={e => setRecoveryCodeInput(e.target.value.toUpperCase())}
                      placeholder="ABCD-EFGH-JK"
                      className="text-center font-mono tracking-widest"
                      disabled={busy}
                    />
                  </FormField>

                  <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                    <button
                      type="button"
                      className="fn-link-btn"
                      onClick={() => {
                        setSecondFactorMethod('totp');
                        setRecoveryCodeInput('');
                        setAlertInfo(null);
                      }}
                    >
                      بازگشت به کد ۶ رقمی TOTP
                    </button>
                    <button
                      type="button"
                      className="fn-link-btn"
                      onClick={() => {
                        setRecoveryTab('mfa');
                        setUnauthView('recovery');
                      }}
                    >
                      دسترسی به کد بازیابی ندارید؟
                    </button>
                  </div>
                </>
              )}

              {dbFailure && stepMode === 'password' && !alertInfo ? (
                <Suspense fallback={null}>
                  <DatabaseFailurePanel
                    info={dbFailure}
                    onOpenWizard={() => setDbRecoveryOpen(true)}
                  />
                </Suspense>
              ) : alertInfo ? (
                <InlineAlert variant={alertInfo.variant} title={alertInfo.title}>
                  {alertInfo.message}
                </InlineAlert>
              ) : null}

              {notice ? (
                <InlineAlert variant="info">
                  {notice}
                </InlineAlert>
              ) : null}

              <Button
                className="fn-primary-cta w-full"
                type="submit"
                size="lg"
                disabled={busy}
              >
                {busy ? (
                  <>
                    <Loader2 className="size-4 animate-spin" />
                    <span>در حال بررسی…</span>
                  </>
                ) : (
                  <>
                    <span>
                      {stepMode === 'password'
                        ? 'ادامه و تأیید هویت'
                        : 'تأیید و ورود به پنل'}
                    </span>
                    <ArrowLeft className="size-4 text-[#e5b962]" aria-hidden="true" />
                  </>
                )}
              </Button>

              {stepMode === 'password' ? (
                <div className="space-y-2.5 pt-1">
                  <div className="fn-divider">
                    <span>یا ورود بدون رمز عبور</span>
                  </div>
                  <Button
                    type="button"
                    variant="outline"
                    className="fn-secondary-cta w-full"
                    onClick={passkeyLogin}
                    disabled={busy}
                  >
                    <Fingerprint className="size-4 text-[#163554]" aria-hidden="true" />
                    <span>{busy ? 'در حال بررسی…' : 'ورود با کلید عبور (Passkey)'}</span>
                  </Button>
                </div>
              ) : null}
            </form>
          </CardContent>
        </Card>
      </VendorAuthShell>
    );
  }

  if (admin.mustChangePassword) {
    return (
      <VendorAuthShell
        eyebrow="اقدام امنیتی ضروری پیش از ورود"
        title="تغییر گذرواژه اولیه"
        subtitle="برای حفاظت از حساب مدیر، پیش از دسترسی به امکانات مدیریتی باید یک گذرواژه اختصاصی جدید تعیین کنید."
        wideForm
        footerNote={
          <p className="text-center text-[11px] text-slate-400">
            عملیات تغییر گذرواژه در زنجیره ممیزی سرور ثبت می‌شود؛ گذرواژه خام هرگز ذخیره یا لاگ نمی‌شود.
          </p>
        }
      >
        <Card className="fn-surface-card" data-login-state="password-change-required">
          <CardHeader>
            <CardTitle>تنظیم گذرواژه جدید</CardTitle>
            <CardDescription>
              تا تکمیل این مرحله، تمام APIهای عملیاتی پنل مرکزی در سمت سرور مسدود هستند.
            </CardDescription>
          </CardHeader>
          <CardContent>
            <form className="space-y-4" onSubmit={changeInitialPassword}>
              <FormField id="initial-current-password" label="گذرواژه فعلی" required>
                <PasswordInput
                  autoComplete="current-password"
                  required
                  maxLength={1024}
                  value={initialCurrentPassword}
                  onChange={e => setInitialCurrentPassword(e.target.value)}
                  disabled={busy}
                />
              </FormField>

              <div className="grid gap-4 sm:grid-cols-2">
                <FormField id="initial-new-password" label="گذرواژه جدید" required>
                  <PasswordInput
                    autoComplete="new-password"
                    required
                    minLength={14}
                    maxLength={1024}
                    value={initialNewPassword}
                    onChange={e => setInitialNewPassword(e.target.value)}
                    disabled={busy}
                  />
                </FormField>

                <FormField id="initial-confirm-password" label="تکرار گذرواژه جدید" required>
                  <PasswordInput
                    autoComplete="new-password"
                    required
                    minLength={14}
                    maxLength={1024}
                    value={initialConfirmPassword}
                    onChange={e => setInitialConfirmPassword(e.target.value)}
                    disabled={busy}
                  />
                </FormField>
              </div>

              <PasswordStrengthMeter assessment={initialPasswordAssessment} />

              {alertInfo ? (
                <InlineAlert variant={alertInfo.variant} title={alertInfo.title}>
                  {alertInfo.message}
                </InlineAlert>
              ) : null}

              {notice ? <InlineAlert variant="info">{notice}</InlineAlert> : null}

              <div className="flex flex-wrap items-center justify-between gap-3 pt-1">
                <Button type="button" variant="outline" onClick={logout} disabled={busy}>
                  خروج از حساب
                </Button>
                <Button
                  className="fn-primary-cta min-w-52"
                  type="submit"
                  size="lg"
                  disabled={busy}
                >
                  {busy ? (
                    <>
                      <Loader2 className="size-4 animate-spin" />
                      <span>در حال ذخیره…</span>
                    </>
                  ) : (
                    <span>تغییر گذرواژه و ادامه</span>
                  )}
                </Button>
              </div>
            </form>
          </CardContent>
        </Card>
      </VendorAuthShell>
    );
  }

  // The menu is a projection of the server-side permission claims, never a second source of
  // truth: a group without a single openable page is removed whole, and a page missing its read
  // permission is not rendered (a bookmark gets the access-denied page instead).
  const permissions = admin.permissions ?? [];
  const navGroups = visibleNavGroups(permissions);
  // A resumed wizard has no menu item of its own when «نصب سریع» replaces it; it belongs to the customers.
  const activeNavSection = activeSidebarSection(
    activeSection === 'customerSetup' && canOpenSection('quickInstall', permissions) ? 'customers' : activeSection);
  const sectionLabel = VENDOR_SECTION_LABELS[activeSection];
  const missingPermissions = missingPermissionsForRoute(route, permissions);

  return (
    <div className={'workspace ' + (navCollapsed ? 'nav-collapsed' : '')} dir="rtl">
      <aside id="vendor-sidebar" className={'sidebar ' + (navOpen ? 'sidebar-open' : '')}>
        <div className="sidebar-brand">
          <FaranoBrandMark size="sm" />
          <div className="min-w-0 sidebar-brand-text">
            <b>فرانو</b>
            <small>مرکز کنترل فروشنده</small>
          </div>
          <button
            className="mobile-close"
            aria-label="بستن منو"
            onClick={() => setNavOpen(false)}
          >
            <X />
          </button>
        </div>

        <p className="nav-caption nav-collapsible">فضای مدیریتی</p>
        <nav aria-label="منوی اصلی">
          {navGroups.map(({ group, sections }) => (
            <div key={group.id} className="nav-group" role="group" aria-label={group.label}>
              <p className="nav-group-title nav-collapsible" title={group.description}>
                {group.label}
              </p>
              {sections.map(section => {
                const Icon = SECTION_ICONS[section];
                const label = VENDOR_SECTION_LABELS[section];
                return (
                  <button
                    key={section}
                    className={'nav-item ' + (activeNavSection === section ? 'active' : '')}
                    aria-current={activeNavSection === section ? 'page' : undefined}
                    title={navCollapsed ? label : group.description}
                    onClick={() => navGuard.guard(() => {
                      if (section === 'customerSetup') {
                        // A fresh wizard, not the customer the previous URL addressed.
                        setCustomerViewKey(key => key + 1);
                      }
                      setTotpSetup(null);
                      setTotpSetupCode('');
                      goToSection(section);
                      setNavOpen(false);
                      setAlertInfo(null);
                      setNotice('');
                    }, UNSAVED_LEAVE_MESSAGE)}
                  >
                    <Icon size={18} aria-hidden="true" />
                    <span className="nav-label">{label}</span>
                    {activeNavSection === section && <span className="nav-dot" />}
                  </button>
                );
              })}
            </div>
          ))}
        </nav>

        <div className="sidebar-bottom nav-collapsible">
          FARANOU CONTROL PLANE
          <small>پنل عملیاتی فروشنده</small>
        </div>
      </aside>

      {navOpen && (
        <button className="scrim" aria-label="بستن منو" onClick={() => setNavOpen(false)} />
      )}

      <section className="main-area">
        <header className="topbar">
          <div className="top-title">
            <button
              ref={mobileMenuButtonRef}
              className="mobile-menu"
              aria-label="باز کردن منو"
              onClick={() => setNavOpen(true)}
            >
              <Menu />
            </button>
            <button
              type="button"
              className="nav-collapse-toggle"
              aria-label={navCollapsed ? 'باز کردن نوار کناری' : 'جمع کردن نوار کناری'}
              aria-controls="vendor-sidebar"
              aria-expanded={!navCollapsed}
              onClick={toggleNavCollapsed}
            >
              {navCollapsed ? <PanelRightOpen size={18} /> : <PanelRightClose size={18} />}
            </button>
            <div>
              <small>پنل فروشنده</small>
              <b>{route.notFound ? 'صفحه یافت نشد' : sectionLabel}</b>
            </div>
          </div>

          <div className="top-actions">
            <span className="secure">
              <i /> نشست امن MFA
            </span>
            <div className="avatar">
              {(admin.fullName ?? admin.userName ?? 'م').slice(0, 1).toUpperCase()}
            </div>
            <div className="admin-name">
              <b>{admin.fullName || admin.userName || 'مدیر فروشنده'}</b>
              <small>{admin.userName ?? 'مدیر سامانه مرکزی'}</small>
            </div>
            <Button variant="outline" size="sm" onClick={logout} disabled={busy}>
              <LogOut size={15} /> خروج
            </Button>
          </div>
        </header>

        <main className="dashboard">
          <SchemaUpdateNotice onApplied={() => window.setTimeout(() => window.location.reload(), 1500)} />
          {activeSection !== 'overview' && notice ? (
            <InlineAlert variant="success" className="mb-4">{notice}</InlineAlert>
          ) : null}
          {route.notFound ? (
            <VendorRouteNotFound onBackToOverview={() => goToSection('overview')} />
          ) : isIncompleteTarget(route) ? (
            <VendorRouteIncompleteTarget onBackToOverview={() => goToSection('overview')} />
          ) : !canOpenRoute(route, permissions) ? (
            <VendorRouteAccessDenied
              onBackToOverview={() => goToSection('overview')}
              missingPermissions={missingPermissions}
            />
          ) : activeSection === 'overview' ? (
            <>
              <div className="page-heading">
                <div>
                  <span className="eyebrow">خوش آمدید</span>
                  <h1>مرکز کنترل فرانو</h1>
                  <p>وضعیت کلی سامانه و مسیرهای مدیریتی در یک نگاه.</p>
                </div>
                <span className="preview-badge">وضعیت عملیاتی</span>
              </div>

              {alertInfo ? (
                <InlineAlert
                  variant={alertInfo.variant}
                  title={alertInfo.title}
                  className="mb-4"
                >
                  {alertInfo.message}
                </InlineAlert>
              ) : null}

              {notice ? (
                <InlineAlert variant="success" className="mb-4">
                  {notice}
                </InlineAlert>
              ) : null}

              {permissions.includes('vendor.customers.read') ? (
                <Suspense fallback={null}>
                  <VendorLiveMetricsPanel
                    permissions={permissions}
                    onNavigate={target => navGuard.guard(() => goToSection(target), UNSAVED_LEAVE_MESSAGE)}
                  />
                </Suspense>
              ) : null}

              <div className="readiness">
                <ShieldCheck />
                <div>
                  <b>وضعیت عملیاتی Vendor</b>
                  <p>
                    مدیریت مشتری، نصب، قرارداد و لایسنس؛ گردش درخواست راه‌اندازی نسخه ۴، تصمیم‌گیری مجوز-محور با ثبت Audit، خروجی بسته و دریافت پاسخ امضاشده در کنترل‌پلین پیاده‌سازی شده‌اند؛ طبق D-109 در Vendor v1 همان اپراتور مجاز می‌تواند درخواست را تصمیم‌گیری کند و دو اپراتور متفاوت پیش‌نیاز نیست. امضای Production fail-closed است تا Key Ceremony واقعی، ACL هویت سرویس، Trust Store، Rotation گواهی و آزمون بازیابی روی میزبان هدف تأیید شوند؛ طبق D-107 امضای SoftwareProtected با Windows CNG و Certificate Store (MachineKey غیرقابل‌استخراج) برای نسخه اول مجاز است، HSM/KMS خارجی پیش‌نیاز نیست و SoftwareProtected به‌تنهایی Production Ready نیست.
                  </p>
                </div>
                <span>آماده‌سازی عملیاتی</span>
              </div>

              <div className="metrics">
                <Card className="metric">
                  <CardContent>
                    <span>مدیریت تجاری</span>
                    <b className="green">فعال</b>
                    <small>مشتری، نصب، قرارداد و لایسنس</small>
                  </CardContent>
                </Card>
                <Card className="metric">
                  <CardContent>
                    <span>Provisioning v4</span>
                    <b>پیاده‌سازی شده</b>
                    <small>درخواست، بسته و دریافت ACK</small>
                  </CardContent>
                </Card>
                <Card className="metric">
                  <CardContent>
                    <span>تصمیم‌گیری درخواست‌ها</span>
                    <b className="green">فعال</b>
                    <small>کنترل مجوز و Audit؛ در V1 تک‌اپراتور مجاز است (D-109)</small>
                  </CardContent>
                </Card>
                <Card className="metric">
                  <CardContent>
                    <span>امضای Production</span>
                    <b>fail-closed</b>
                    <small>
                      تا تأیید کنترل‌های میزبان هدف؛ CNG/SoftwareProtected مجاز (D-107)؛ بدون fallback
                    </small>
                  </CardContent>
                </Card>
              </div>

              <div className="panels">
                <Card>
                  <CardHeader>
                    <CardTitle>جریان‌های اصلی Vendor</CardTitle>
                    <CardDescription>
                      مدیریت تجاری و گردش Provisioning در API اجرا می‌شوند؛ امضای Production طبق D-107 از Windows CNG/Certificate Store پشتیبانی می‌کند و تا تأیید Key Ceremony و Trust Store روی میزبان هدف fail-closed می‌ماند.
                    </CardDescription>
                  </CardHeader>
                  <CardContent>
                    <div className="roadmap-row">
                      <b>۰۱</b>
                      <span>
                        <strong>امنیت و مدیریت مدیران</strong>
                        <small>Bootstrap گرافیکی امن، MFA، Passkey و کنترل مجوز سمت سرور</small>
                      </span>
                      <em>فعال</em>
                    </div>
                    <div className="roadmap-row">
                      <b>۰۲</b>
                      <span>
                        <strong>مدیریت چرخه تجاری</strong>
                        <small>مشتری، نصب، قرارداد و metadata لایسنس با مجوز و RowVersion</small>
                      </span>
                      <em>فعال</em>
                    </div>
                    <div className="roadmap-row">
                      <b>۰۳</b>
                      <span>
                        <strong>راه‌اندازی امن مشتری</strong>
                        <small>بسته نسخه ۴، تصمیم‌گیری مجوز-محور و دریافت ACK امضاشده</small>
                      </span>
                      <em>پیاده‌سازی شده</em>
                    </div>
                  </CardContent>
                </Card>

                <Card>
                  <CardHeader>
                    <CardTitle>وضعیت امنیت حساب</CardTitle>
                    <CardDescription>اطلاعات نشست فعلی و عوامل بازیابی</CardDescription>
                  </CardHeader>
                  <CardContent>
                    <div className="account-row">
                      <span>نام کاربری</span>
                      <b dir="ltr">{admin.userName ?? '—'}</b>
                    </div>
                    <div className="account-row">
                      <span>احراز هویت TOTP</span>
                      <b>{admin.totpEnabled ? 'فعال' : 'نیازمند بررسی'}</b>
                    </div>
                    <div className="account-row">
                      <span>Passkey ثبت‌شده</span>
                      <b>{toPersianDigits(admin.passkeyCount ?? 0)}</b>
                    </div>
                    <div className="account-row">
                      <span>کدهای بازیابی باقی‌مانده</span>
                      <b>
                        {typeof admin.recoveryCodesLeft === 'number'
                          ? toPersianDigits(admin.recoveryCodesLeft)
                          : '—'}
                      </b>
                    </div>

                    <p className="security-foot">
                      <ShieldCheck size={16} /> مجوز تمام عملیات حساس به صورت مستقل در سرور بررسی می‌شود.
                    </p>

                    <div className="security-actions">
                      <Button
                        variant="outline"
                        onClick={() => {
                          setTotpSetup(null);
                          setTotpSetupCode('');
                          goToSection('security');
                        }}
                        disabled={busy}
                      >
                        <KeyRound size={16} /> مدیریت دستگاه‌ها و امنیت
                      </Button>
                      <Button variant="outline" onClick={registerPasskey} disabled={busy}>
                        <Fingerprint size={16} /> ثبت کلید عبور
                      </Button>
                      {!admin.totpEnabled ? (
                        <Button variant="outline" onClick={startTotpSetup} disabled={busy}>
                          <KeyRound size={16} /> راه‌اندازی TOTP
                        </Button>
                      ) : (
                        <Button
                          variant="outline"
                          onClick={regenerateRecoveryCodes}
                          disabled={busy}
                        >
                          <RefreshCw size={15} /> بازتولید کدهای بازیابی
                        </Button>
                      )}
                    </div>

                    {totpSetup && (
                      <div className="totp-setup">
                        <b>راه‌اندازی برنامهٔ احراز هویت</b>
                        <Suspense fallback={null}>
                          <TotpQrCode
                            authenticatorUri={totpSetup.authenticatorUri}
                            sharedKey={totpSetup.sharedKey}
                            accountLabel={admin.userName ?? undefined}
                          />
                        </Suspense>
                        <form className="space-y-3 pt-1" onSubmit={confirmTotpSetup}>
                          <FormField id="totp-setup-code" label="کد شش‌رقمی برای تأیید" required>
                            <TextInput
                              dir="ltr"
                              autoComplete="one-time-code"
                              inputMode="numeric"
                              pattern="[0-9]{6}"
                              minLength={6}
                              maxLength={6}
                              required
                              value={totpSetupCode}
                              onChange={e =>
                                setTotpSetupCode(
                                  normalizeAsciiDigits(e.target.value)
                                    .replace(/\D/g, '')
                                    .slice(0, 6),
                                )
                              }
                              disabled={busy}
                            />
                          </FormField>
                          <div className="flex flex-wrap gap-2">
                            <Button type="submit" disabled={busy}>
                              تأیید و فعال‌سازی TOTP
                            </Button>
                            <Button
                              type="button"
                              variant="ghost"
                              onClick={() => {
                                setTotpSetup(null);
                                setTotpSetupCode('');
                              }}
                              disabled={busy}
                            >
                              لغو
                            </Button>
                          </div>
                        </form>
                      </div>
                    )}
                  </CardContent>
                </Card>
              </div>

              <ModalDialog
                open={Boolean(regeneratedCodes)}
                onClose={() => setRegeneratedCodes(null)}
                title="کدهای بازیابی یک‌بارمصرف جدید"
                description="این کدها جایگزین کدهای قبلی شدند. پیش از بستن این پنجره، آن‌ها را در محل امن ذخیره کنید."
              >
                {regeneratedCodes ? (
                  <div className="space-y-4">
                    <div className="fn-recovery-grid" dir="ltr">
                      {regeneratedCodes.map(item => (
                        <code key={item} className="fn-recovery-chip">
                          {item}
                        </code>
                      ))}
                    </div>
                    <div className="flex items-center justify-between gap-2 text-xs text-slate-600">
                      <span className="inline-flex items-center gap-1.5">
                        <ShieldAlert className="size-4 text-amber-600" />
                        ذخیره روی سرور فقط به صورت هش SHA-256 انجام شد.
                      </span>
                      <Button type="button" onClick={() => setRegeneratedCodes(null)}>
                        ذخیره کردم، بستن
                      </Button>
                    </div>
                  </div>
                ) : null}
              </ModalDialog>

              <footer className="dashboard-footer">
                فرانو · گردش Provisioning و دریافت ACK امضاشده در کد پیاده‌سازی شده است؛ امضای Production طبق D-107 از Windows CNG/SoftwareProtected پشتیبانی می‌کند و تا تأیید Key Ceremony، Trust Store و ACL روی میزبان هدف fail-closed باقی می‌ماند.
              </footer>
            </>
          ) : activeSection === 'security' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری مرکز امنیت حساب…
                </p>
              }
            >
              <VendorSecurityCenter
                userName={admin.userName}
                email={admin.email}
                recoveryCodesLeft={admin.recoveryCodesLeft}
                permissions={permissions}
                onSignedOut={() => {
                  setAdmin(null);
                  setLoginState('normal');
                  setDbFailure(null);
                }}
                onProfileChanged={async () => {
                  const me = await fetch('/api/auth/me', {
                    credentials: 'same-origin',
                    cache: 'no-store',
                  });
                  if (me.ok) {
                    setAdmin((await me.json()) as Admin);
                  }
                }}
              />
            </Suspense>
          ) : activeSection === 'securityOps' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری عملیات امنیتی و ممیزی…
                </p>
              }
            >
              <VendorSecurityOperations permissions={permissions} />
            </Suspense>
          ) : activeSection === 'quickInstall' ? (
            <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">در حال بارگذاری…</p>}>
              <QuickInstall canSupport={['vendor.contracts.manage', 'vendor.contracts.read'].every(code => permissions.includes(code))} />
            </Suspense>
          ) : activeSection === 'approvals' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری درخواست‌های تأیید…
                </p>
              }
            >
              <VendorApprovals permissions={permissions} />
            </Suspense>
          ) : activeSection === 'sales' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری فروش و پرداخت…
                </p>
              }
            >
              <VendorSales permissions={permissions} />
            </Suspense>
          ) : activeSection === 'customerSetup' || activeSection === 'customerProfile' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری…
                </p>
              }
            >
              {activeSection === 'customerSetup' ? (
                <CustomerSetupWizard
                  key={customerPageKey}
                  permissions={permissions}
                  setupId={customerTarget.setupId}
                  customerId={customerTarget.customerId}
                  onExit={message => {
                    goToSection('customers');
                    setNotice(message ?? '');
                  }}
                  onNavigateSection={goToSection}
                  onOpenCustomer={openCustomerProfile}
                  onTargetResolved={target => replaceSectionTarget('customerSetup', target)}
                />
              ) : customerTarget.customerId ? (
                <CustomerProfile
                  key={customerPageKey}
                  customerId={customerTarget.customerId}
                  permissions={permissions}
                  onBack={() => goToSection('customers')}
                  onOpenApprovals={() => navGuard.guard(() => goToSection('approvals'), UNSAVED_LEAVE_MESSAGE)}
                  onOpenSetup={openCustomerSetup}
                />
              ) : null}
            </Suspense>
          ) : activeSection === 'operationalCommands' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری مدیریت فرمان‌های عملیاتی…
                </p>
              }
            >
              <VendorOperationalCommands permissions={permissions} />
            </Suspense>
          ) : activeSection === 'readiness' ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری وضعیت چرخه…
                </p>
              }
            >
              <VendorLifecycleReadiness permissions={permissions} />
            </Suspense>
          ) : isBusinessSection(activeSection) ? (
            <Suspense
              fallback={
                <p role="status" className="text-sm text-muted-foreground">
                  در حال بارگذاری بخش عملیاتی…
                </p>
              }
            >
              <BusinessLists
                // A business page renders only for its own section, so no page can inherit another
                // page's inline form or list rows.
                section={activeSection}
                permissions={permissions}
                {...(route.form ? { routeForm: route.recordId ? { mode: route.form, recordId: route.recordId } : { mode: route.form } } : {})}
                onFormRoute={target => navigate(activeSection,
                  target ? { form: target.mode, ...(target.recordId ? { recordId: target.recordId } : {}) } : {},
                  // The form page refines the current history entry, so Back keeps leaving the section as before.
                  { replace: true })}
                guardLeave={action => navGuard.guard(action, UNSAVED_LEAVE_MESSAGE)}
                onNavigateSection={(target, hopOptions) => navGuard.guard(() => {
                  // The form's prerequisite hop is recorded only after the guard accepted the move,
                  // so a cancelled dialog leaves no retained hop behind.
                  hopOptions?.onAccepted?.();
                  goToSection(target);
                }, UNSAVED_LEAVE_MESSAGE)}
                onOpenCustomer={openCustomerProfile}
                // The same guard as the section hop: an edited inline form must not disappear silently
                // just because the operator followed the "pending elsewhere" hint.
                onOpenApprovals={() => navGuard.guard(() => goToSection('approvals'), UNSAVED_LEAVE_MESSAGE)}
                onStartSetup={customerId => openCustomerSetup(customerId ? { customerId } : {})} />
            </Suspense>
          ) : (
            <VendorRouteNotFound onBackToOverview={() => goToSection('overview')} />
          )}
        </main>
      </section>

      <UnsavedChangesDialog open={navGuard.pending} message={navGuard.message}
        onConfirm={navGuard.confirm} onCancel={cancelNavigation} />
    </div>
  );
}
