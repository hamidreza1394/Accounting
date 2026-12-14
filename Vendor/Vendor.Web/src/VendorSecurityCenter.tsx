import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import {
  Check,
  Copy,
  Fingerprint,
  KeyRound,
  Loader2,
  Pencil,
  Plus,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  Smartphone,
  Trash2,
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
import { TotpQrCode } from '@/components/ui/totp-qr-code';
import { formatDateTime } from '@/lib/jalali';
import { evaluatePasswordClient, normalizeAsciiDigits, toPersianDigits } from '@/lib/persian';
import { commonStatusMessage, fetchAntiforgeryToken, GET_INIT, readErrorBody } from '@/lib/vendorApi';

export type TotpDeviceItem = {
  id: string;
  deviceName: string;
  isEnabled: boolean;
  createdAtUtc: string;
  lastUsedAtUtc: string | null;
  rowVersion: string;
};

export type PasskeyItem = {
  credentialId: string;
  name: string;
  createdAtUtc: string;
  isBackedUp: boolean;
  isBackupEligible: boolean;
  isUserVerified: boolean;
  transports: string[];
};

export type ActiveAdminSessionItem = {
  id: string;
  isCurrent: boolean;
  isActive: boolean;
  status: string;
  authMethod: string;
  clientIpMasked: string | null;
  browserSummary: string;
  createdAtUtc: string;
  lastSeenAtUtc: string;
  expiresAtUtc: string;
  revokedAtUtc: string | null;
  revokeReason: string | null;
};

type OwnerEmergencyKitStatus = {
  hasActiveEmergencyKey: boolean;
  activeKit: {
    id: string;
    channel: string;
    issuedAtUtc: string;
    expiresAtUtc: string;
  } | null;
};

type PendingTotpEnrollment = {
  pendingId: string;
  deviceName: string;
  sharedKey: string;
  authenticatorUri: string;
  expiresInSeconds: number;
};

type PasskeyCreationOptionsPayload = Omit<
  PublicKeyCredentialCreationOptions,
  'challenge' | 'user' | 'excludeCredentials'
> & {
  challenge: string;
  user: Omit<PublicKeyCredentialUserEntity, 'id'> & { id: string };
  excludeCredentials?: Array<Omit<PublicKeyCredentialDescriptor, 'id'> & { id: string }>;
};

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

async function parseErrorMessage(response: Response, fallback: string): Promise<string> {
  let body = await readErrorBody(response);
  if (typeof body.userMessage === 'string' && body.userMessage.trim()) {
    return body.userMessage;
  }
  if (typeof body.message === 'string' && body.message.trim()) {
    return body.message;
  }
  if (typeof body.errorCode === 'string' && body.errorCode.trim()) {
    body = { ...body, error: body.errorCode };
  }
  if (typeof body.error === 'string') {
    if (body.error === 'last_factor') {
      return 'حذف آخرین عامل معتبر احراز هویت دومرحله‌ای مجاز نیست. ابتدا یک برنامه Authenticator یا کلید عبور جایگزین ثبت کنید.';
    }
    if (body.error === 'duplicate_device_name') {
      return 'دستگاه فعال دیگری با همین نام وجود دارد. نام متمایزی وارد کنید.';
    }
    if (body.error === 'max_devices_reached') {
      return 'به سقف مجاز تعداد دستگاه‌های احراز هویت برای این حساب رسیده‌اید.';
    }
    if (body.error === 'concurrency_conflict') {
      return 'اطلاعات این مورد هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید.';
    }
  }
  return commonStatusMessage(response.status) ?? fallback;
}

export function VendorSecurityCenter({
  userName,
  email,
  recoveryCodesLeft,
  permissions,
  onSignedOut,
  onProfileChanged,
}: {
  userName?: string | null | undefined;
  email?: string | null | undefined;
  recoveryCodesLeft?: number | undefined;
  permissions?: string[] | undefined;
  onSignedOut?: (() => void) | undefined;
  onProfileChanged: () => Promise<void>;
}) {
  const canManageAdmins = Boolean(permissions?.includes('vendor.administrators.manage'));
  const [devices, setDevices] = useState<TotpDeviceItem[]>([]);
  const [maxDevices, setMaxDevices] = useState(8);
  const [passkeys, setPasskeys] = useState<PasskeyItem[]>([]);
  const [sessions, setSessions] = useState<ActiveAdminSessionItem[]>([]);
  const [idleTimeoutMinutes, setIdleTimeoutMinutes] = useState(30);
  const [ownerKitStatus, setOwnerKitStatus] = useState<OwnerEmergencyKitStatus | null>(null);
  const [freshOwnerKey, setFreshOwnerKey] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState<{ variant: AlertVariant; message: string } | null>(null);

  // Add TOTP enrollment state (kept strictly in transient component state; cleared on unmount)
  const [addTotpModalOpen, setAddTotpModalOpen] = useState(false);
  const [newDeviceName, setNewDeviceName] = useState('');
  const [pendingEnrollment, setPendingEnrollment] = useState<PendingTotpEnrollment | null>(null);
  const [confirmCode, setConfirmCode] = useState('');

  // Rename / Remove TOTP device modals
  const [renamingDevice, setRenamingDevice] = useState<TotpDeviceItem | null>(null);
  const [renameDeviceValue, setRenameDeviceValue] = useState('');
  const [removingDevice, setRemovingDevice] = useState<TotpDeviceItem | null>(null);

  // Passkey registration / rename / remove modals
  const [addPasskeyModalOpen, setAddPasskeyModalOpen] = useState(false);
  const [newPasskeyName, setNewPasskeyName] = useState('');
  const [renamingPasskey, setRenamingPasskey] = useState<PasskeyItem | null>(null);
  const [renamePasskeyValue, setRenamePasskeyValue] = useState('');
  const [removingPasskey, setRemovingPasskey] = useState<PasskeyItem | null>(null);

  // Recovery codes modal
  const [confirmRegenerateOpen, setConfirmRegenerateOpen] = useState(false);
  const [freshRecoveryCodes, setFreshRecoveryCodes] = useState<string[] | null>(null);
  const [copiedRecoveryCodes, setCopiedRecoveryCodes] = useState(false);

  // Password change state
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');

  const loadSecurityData = useCallback(async () => {
    setLoading(true);
    try {
      const [totpRes, passkeyRes, sessionsRes, ownerKitRes] = await Promise.all([
        fetch('/api/auth/authenticators', GET_INIT),
        fetch('/api/auth/passkeys', GET_INIT),
        fetch('/api/auth/sessions', GET_INIT).catch(() => null),
        canManageAdmins
          ? fetch('/api/admin/security/owner-recovery/status', GET_INIT).catch(() => null)
          : Promise.resolve(null),
      ]);

      if (!totpRes.ok) {
        throw new Error(await parseErrorMessage(totpRes, 'بارگذاری فهرست Authenticatorها ناموفق بود.'));
      }
      if (!passkeyRes.ok) {
        throw new Error(await parseErrorMessage(passkeyRes, 'بارگذاری فهرست کلیدهای عبور ناموفق بود.'));
      }

      const totpBody = (await totpRes.json()) as {
        devices?: TotpDeviceItem[];
        maxDevices?: number;
      };
      const passkeyBody = (await passkeyRes.json()) as {
        passkeys?: PasskeyItem[];
      };

      setDevices(totpBody.devices ?? []);
      setMaxDevices(totpBody.maxDevices ?? 8);
      setPasskeys(passkeyBody.passkeys ?? []);

      if (sessionsRes?.ok) {
        const sessionsBody = (await sessionsRes.json()) as {
          idleTimeoutMinutes?: number;
          items?: ActiveAdminSessionItem[];
        };
        setIdleTimeoutMinutes(sessionsBody.idleTimeoutMinutes ?? 30);
        setSessions(sessionsBody.items ?? []);
      }

      if (ownerKitRes?.ok) {
        setOwnerKitStatus((await ownerKitRes.json()) as OwnerEmergencyKitStatus);
      }
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'بارگذاری اطلاعات امنیتی حساب انجام نشد.',
      });
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadSecurityData();
    return () => {
      // Clear any transient secret material immediately on unmount / section change.
      setPendingEnrollment(null);
      setFreshRecoveryCodes(null);
      setFreshOwnerKey(null);
    };
  }, [loadSecurityData]);

  async function handleRevokeSession(sessionId: string) {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const response = await fetch(`/api/auth/sessions/${encodeURIComponent(sessionId)}`, {
        method: 'DELETE',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await parseErrorMessage(response, 'خاتمه نشست انجام نشد.'));
      }
      const body = (await response.json()) as { signedOutCurrent?: boolean };
      if (body.signedOutCurrent) {
        onSignedOut?.();
        return;
      }
      setFeedback({ variant: 'success', message: 'نشست انتخابی با موفقیت باطل شد.' });
      await loadSecurityData();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'خاتمه نشست انجام نشد.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleRevokeOtherSessions() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const response = await fetch('/api/auth/sessions/revoke-others', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await parseErrorMessage(response, 'ابطال سایر نشست‌ها انجام نشد.'));
      }
      const body = (await response.json()) as { revokedCount?: number };
      setFeedback({
        variant: 'success',
        message: `${toPersianDigits(body.revokedCount ?? 0)} نشست فعال دیگر با موفقیت باطل شد.`,
      });
      await loadSecurityData();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'ابطال سایر نشست‌ها انجام نشد.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleIssueOwnerEmergencyKit() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const response = await fetch('/api/admin/security/owner-recovery/issue', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await parseErrorMessage(response, 'صدور کیت بازیابی اضطراری مالک انجام نشد.'));
      }
      const body = (await response.json()) as { emergencyRecoveryKey: string };
      setFreshOwnerKey(body.emergencyRecoveryKey);
      setFeedback({
        variant: 'warning',
        message: 'کلید یک‌بارمصرف اضطراری مالک صادر شد و فقط همین یک‌بار نمایش داده می‌شود. آن را در مکان فیزیکی امن نگهداری کنید.',
      });
      await loadSecurityData();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'صدور کیت اضطراری ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleRevokeOwnerEmergencyKit() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const response = await fetch('/api/admin/security/owner-recovery/revoke', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!response.ok) {
        throw new Error(await parseErrorMessage(response, 'ابطال کیت بازیابی اضطراری انجام نشد.'));
      }
      setFreshOwnerKey(null);
      setFeedback({ variant: 'success', message: 'کلید بازیابی اضطراری فعال باطل شد.' });
      await loadSecurityData();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'ابطال کیت اضطراری ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  const totalActiveFactors = devices.length + passkeys.length;

  function closeAddTotpModal() {
    setAddTotpModalOpen(false);
    setPendingEnrollment(null);
    setNewDeviceName('');
    setConfirmCode('');
  }

  async function handleStartTotpEnrollment(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const trimmed = newDeviceName.trim();
    if (trimmed.length < 2) {
      setFeedback({ variant: 'error', message: 'نام دستگاه باید دست‌کم ۲ نویسه داشته باشد.' });
      return;
    }

    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/auth/authenticators/setup', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({ deviceName: trimmed }),
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'آغاز ثبت دستگاه جدید انجام نشد.'));
      }
      const data = (await res.json()) as PendingTotpEnrollment;
      setPendingEnrollment(data);
      setConfirmCode('');
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'آغاز ثبت دستگاه جدید ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleConfirmTotpEnrollment(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !pendingEnrollment) return;

    const cleanCode = normalizeAsciiDigits(confirmCode).replace(/\D/g, '');
    if (cleanCode.length !== 6) {
      setFeedback({ variant: 'error', message: 'کد شش‌رقمی تولیدشده در برنامه Authenticator را وارد کنید.' });
      return;
    }

    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/auth/authenticators/confirm', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          pendingId: pendingEnrollment.pendingId,
          code: cleanCode,
        }),
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'تأیید کد شش‌رقمی انجام نشد.'));
      }
      const body = (await res.json()) as {
        enabled: boolean;
        initialRecoveryCodes?: string[] | null;
      };
      const enrolledName = pendingEnrollment.deviceName;
      closeAddTotpModal();
      if (body.initialRecoveryCodes && body.initialRecoveryCodes.length > 0) {
        setFreshRecoveryCodes(body.initialRecoveryCodes);
      }
      await Promise.all([loadSecurityData(), onProfileChanged()]);
      setFeedback({
        variant: 'success',
        message: `برنامه احراز هویت «${enrolledName}» با کلید مستقل فعال شد.`,
      });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تأیید برنامه احراز هویت انجام نشد.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRenameTotpDevice(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !renamingDevice) return;
    const trimmed = renameDeviceValue.trim();
    if (trimmed.length < 2) {
      setFeedback({ variant: 'error', message: 'نام دستگاه باید بین ۲ تا ۱۰۰ نویسه باشد.' });
      return;
    }

    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch(`/api/auth/authenticators/${renamingDevice.id}/rename`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          deviceName: trimmed,
          rowVersion: renamingDevice.rowVersion,
        }),
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'تغییر نام دستگاه انجام نشد.'));
      }
      setRenamingDevice(null);
      setRenameDeviceValue('');
      await loadSecurityData();
      setFeedback({ variant: 'success', message: 'نام دستگاه احراز هویت به‌روزرسانی شد.' });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تغییر نام دستگاه ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRemoveTotpDevice() {
    if (busy || !removingDevice) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const query = removingDevice.rowVersion
        ? `?rowVersion=${encodeURIComponent(removingDevice.rowVersion)}`
        : '';
      const res = await fetch(`/api/auth/authenticators/${removingDevice.id}${query}`, {
        method: 'DELETE',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'حذف دستگاه احراز هویت انجام نشد.'));
      }
      const removedLabel = removingDevice.deviceName;
      setRemovingDevice(null);
      await Promise.all([loadSecurityData(), onProfileChanged()]);
      setFeedback({
        variant: 'success',
        message: `دستگاه «${removedLabel}» حذف شد؛ سایر گوشی‌های ثبت‌شده بدون تغییر فعال هستند.`,
      });
    } catch (err) {
      setRemovingDevice(null);
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'حذف دستگاه ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRegisterPasskey(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    if (!window.isSecureContext || typeof window.PublicKeyCredential === 'undefined' || !navigator.credentials) {
      setFeedback({
        variant: 'error',
        message: 'مرورگر فعلی یا بستر اتصال از استاندارد WebAuthn / Passkey روی HTTPS پشتیبانی نمی‌کند.',
      });
      return;
    }

    const displayName = newPasskeyName.trim() || 'کلید عبور مدیر';
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const optionsRes = await fetch('/api/auth/passkey/creation-options', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!optionsRes.ok) {
        throw new Error(await parseErrorMessage(optionsRes, 'دریافت چالش ثبت کلید عبور انجام نشد.'));
      }
      const { excludeCredentials: rawExcluded, ...restOptions } =
        (await optionsRes.json()) as PasskeyCreationOptionsPayload;
      const publicKey: PublicKeyCredentialCreationOptions = {
        ...restOptions,
        challenge: decodeBase64Url(restOptions.challenge),
        user: {
          ...restOptions.user,
          id: decodeBase64Url(restOptions.user.id),
        },
        ...(rawExcluded
          ? {
              excludeCredentials: rawExcluded.map(item => ({
                id: decodeBase64Url(item.id),
                type: item.type,
                ...(item.transports ? { transports: item.transports } : {}),
              })),
            }
          : {}),
      };

      const credential = (await navigator.credentials.create({ publicKey })) as PublicKeyCredential | null;
      if (!credential) {
        throw new Error('فرآیند ثبت کلید عبور در مرورگر لغو شد.');
      }

      const registerCsrf = await fetchAntiforgeryToken();
      const registerRes = await fetch('/api/auth/passkey/register', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': registerCsrf },
        body: JSON.stringify({
          credentialJson: serializeAttestation(credential),
          displayName,
        }),
      });
      if (!registerRes.ok) {
        throw new Error(await parseErrorMessage(registerRes, 'ثبت نهایی کلید عبور در سرور تأیید نشد.'));
      }

      setAddPasskeyModalOpen(false);
      setNewPasskeyName('');
      await Promise.all([loadSecurityData(), onProfileChanged()]);
      setFeedback({ variant: 'success', message: `کلید عبور «${displayName}» با موفقیت ثبت شد.` });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'ثبت کلید عبور ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRenamePasskey(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !renamingPasskey) return;
    const trimmed = renamePasskeyValue.trim();
    if (trimmed.length < 2) {
      setFeedback({ variant: 'error', message: 'نام کلید عبور باید دست‌کم ۲ نویسه باشد.' });
      return;
    }

    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch(
        `/api/auth/passkeys/${encodeURIComponent(renamingPasskey.credentialId)}/rename`,
        {
          method: 'POST',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
          body: JSON.stringify({ name: trimmed }),
        },
      );
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'تغییر نام کلید عبور انجام نشد.'));
      }
      setRenamingPasskey(null);
      setRenamePasskeyValue('');
      await loadSecurityData();
      setFeedback({ variant: 'success', message: 'نام کلید عبور به‌روزرسانی شد.' });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تغییر نام کلید عبور ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRemovePasskey() {
    if (busy || !removingPasskey) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch(
        `/api/auth/passkeys/${encodeURIComponent(removingPasskey.credentialId)}`,
        {
          method: 'DELETE',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: { 'X-CSRF-TOKEN': csrf },
        },
      );
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'حذف کلید عبور انجام نشد.'));
      }
      const label = removingPasskey.name;
      setRemovingPasskey(null);
      await Promise.all([loadSecurityData(), onProfileChanged()]);
      setFeedback({ variant: 'success', message: `کلید عبور «${label}» لغو و حذف شد.` });
    } catch (err) {
      setRemovingPasskey(null);
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'حذف کلید عبور ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function handleRegenerateRecoveryCodes() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/auth/recovery-codes/regenerate', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'بازتولید کدهای بازیابی انجام نشد.'));
      }
      const body = (await res.json()) as { recoveryCodes: string[] };
      setConfirmRegenerateOpen(false);
      setFreshRecoveryCodes(body.recoveryCodes);
      setCopiedRecoveryCodes(false);
      await onProfileChanged();
      setFeedback({
        variant: 'success',
        message: 'کدهای بازیابی یک‌بارمصرف جدید صادر شد و تمام کدهای قبلی باطل گردید.',
      });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'بازتولید کدهای بازیابی ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  const passwordAssessment = useMemo(
    () => evaluatePasswordClient(newPassword, userName ?? '', email ?? ''),
    [newPassword, userName, email],
  );

  async function handleChangePassword(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setFeedback(null);

    if (newPassword !== confirmPassword) {
      setFeedback({ variant: 'error', message: 'تکرار گذرواژه جدید با گذرواژه واردشده یکسان نیست.' });
      return;
    }
    if (!passwordAssessment.isValid) {
      setFeedback({
        variant: 'error',
        message: 'گذرواژه جدید باید دست‌کم ۱۴ نویسه و دارای حروف بزرگ، کوچک، عدد و نماد باشد.',
      });
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/auth/change-password', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({ currentPassword, newPassword }),
      });
      if (!res.ok) {
        throw new Error(await parseErrorMessage(res, 'تغییر گذرواژه انجام نشد؛ گذرواژه فعلی را بررسی کنید.'));
      }
      setCurrentPassword('');
      setNewPassword('');
      setConfirmPassword('');
      await onProfileChanged();
      setFeedback({
        variant: 'success',
        message: 'گذرواژه حساب شما تغییر یافت و نشست‌های دیگر به صورت خودکار باطل می‌شوند.',
      });
    } catch (err) {
      setFeedback({
        variant: 'error',
        message: err instanceof Error ? err.message : 'تغییر گذرواژه ناموفق بود.',
      });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="vendor-security-center-heading" dir="rtl" className="space-y-5">
      <div className="page-heading">
        <div>
          <span className="eyebrow">حفاظت چندلایه حساب مدیر</span>
          <h1 id="vendor-security-center-heading">امنیت حساب و دستگاه‌های احراز هویت</h1>
          <p>
            مدیریت مستقل گوشی‌های Authenticator، کلیدهای عبور WebAuthn / Passkey، کدهای بازیابی یک‌بارمصرف و گذرواژه حساب.
          </p>
        </div>
        <Button type="button" variant="outline" size="sm" onClick={() => void loadSecurityData()} disabled={loading || busy}>
          <RefreshCw className={`size-4 ${loading ? 'animate-spin' : ''}`} />
          <span>تازه‌سازی وضعیت</span>
        </Button>
      </div>

      {feedback ? (
        <InlineAlert variant={feedback.variant}>{feedback.message}</InlineAlert>
      ) : null}

      <div className="metrics">
        <Card className="metric">
          <CardContent>
            <span>گوشی‌های Authenticator فعال</span>
            <b className="green">{toPersianDigits(devices.length)}</b>
            <small>سقف مجاز: {toPersianDigits(maxDevices)} دستگاه مستقل</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>کلیدهای عبور (Passkey)</span>
            <b>{toPersianDigits(passkeys.length)}</b>
            <small>ورود ضد فیشینگ WebAuthn</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>کدهای بازیابی باقی‌مانده</span>
            <b className={(recoveryCodesLeft ?? 0) <= 2 ? 'text-amber-700' : 'green'}>
              {typeof recoveryCodesLeft === 'number' ? toPersianDigits(recoveryCodesLeft) : '—'}
            </b>
            <small>ذخیره‌شده صرفاً به صورت هش SHA-256</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>حفاظت آخرین عامل</span>
            <b className="green">فعال</b>
            <small>مجموع عوامل فعال: {toPersianDigits(totalActiveFactors)}</small>
          </CardContent>
        </Card>
      </div>

      {/* 1. Multi-Authenticator (TOTP per phone) */}
      <Card>
        <CardHeader className="flex flex-row flex-wrap items-start justify-between gap-3">
          <div>
            <CardTitle className="flex items-center gap-2">
              <Smartphone className="size-5 text-[#163554]" aria-hidden="true" />
              <span>برنامه‌های احراز هویت دومرحله‌ای (Multi-Authenticator)</span>
            </CardTitle>
            <CardDescription>
              هر گوشی کلید TOTP رمزنگاری‌شده و مستقل خود را دارد؛ در صورت مفقود شدن یک گوشی، فقط همان دستگاه را بدون اختلال در سایر گوشی‌ها حذف کنید.
            </CardDescription>
          </div>
          <Button
            type="button"
            onClick={() => {
              setFeedback(null);
              setPendingEnrollment(null);
              setNewDeviceName('');
              setConfirmCode('');
              setAddTotpModalOpen(true);
            }}
            disabled={busy || devices.length >= maxDevices}
          >
            <Plus className="size-4" />
            <span>افزودن گوشی جدید</span>
          </Button>
        </CardHeader>
        <CardContent>
          {loading ? (
            <div className="flex items-center gap-2 py-6 text-sm text-slate-600" role="status">
              <Loader2 className="size-4 animate-spin" />
              <span>در حال دریافت فهرست دستگاه‌های احراز هویت…</span>
            </div>
          ) : devices.length === 0 ? (
            <div className="rounded-xl border border-dashed border-slate-300 bg-slate-50/70 p-5 text-sm text-slate-600">
              هنوز هیچ برنامه Authenticator مستقلی روی این حساب فعال نشده است. با دکمهٔ «افزودن گوشی جدید» نخستین دستگاه خود را ثبت کنید.
            </div>
          ) : (
            <div className="divide-y divide-slate-200 rounded-xl border border-slate-200">
              {devices.map(device => {
                const isOnlyFactor = totalActiveFactors <= 1;
                return (
                  <div
                    key={device.id}
                    className="flex flex-wrap items-center justify-between gap-3 p-4"
                    data-testid="totp-device-row"
                  >
                    <div className="min-w-0 space-y-1">
                      <div className="flex flex-wrap items-center gap-2">
                        <strong className="text-sm font-bold text-slate-900">{device.deviceName}</strong>
                        <span className="rounded-full bg-emerald-50 px-2.5 py-0.5 text-[11px] font-semibold text-emerald-800">
                          فعال
                        </span>
                      </div>
                      <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-slate-500">
                        <span>تاریخ ثبت: {formatDateTime(device.createdAtUtc)}</span>
                        <span>
                          آخرین استفاده:{' '}
                          {device.lastUsedAtUtc
                            ? formatDateTime(device.lastUsedAtUtc)
                            : 'هنوز برای ورود استفاده نشده'}
                        </span>
                      </div>
                    </div>

                    <div className="flex flex-wrap items-center gap-2">
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => {
                          setRenamingDevice(device);
                          setRenameDeviceValue(device.deviceName);
                        }}
                        disabled={busy}
                        aria-label={`تغییر نام ${device.deviceName}`}
                      >
                        <Pencil className="size-3.5" />
                        <span>تغییر نام</span>
                      </Button>
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => setRemovingDevice(device)}
                        disabled={busy || isOnlyFactor}
                        title={
                          isOnlyFactor
                            ? 'حذف تنها عامل احراز هویت معتبر مجاز نیست؛ ابتدا دستگاه جایگزین ثبت کنید.'
                            : undefined
                        }
                        aria-label={`حذف ${device.deviceName}`}
                      >
                        <Trash2 className="size-3.5 text-rose-700" />
                        <span>حذف دستگاه</span>
                      </Button>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
          {totalActiveFactors <= 1 ? (
            <p className="mt-3 flex items-center gap-1.5 text-xs text-slate-600">
              <ShieldCheck className="size-4 shrink-0 text-[#0f6a73]" aria-hidden="true" />
              <span>
                پیشنهاد امنیتی: یک گوشی پشتیبان یا کلید عبور (Passkey) دوم ثبت کنید تا در صورت تعویض گوشی، بدون نیاز به بازیابی اضطراری وارد شوید.
              </span>
            </p>
          ) : null}
        </CardContent>
      </Card>

      {/* 2. WebAuthn Passkeys */}
      <Card>
        <CardHeader className="flex flex-row flex-wrap items-start justify-between gap-3">
          <div>
            <CardTitle className="flex items-center gap-2">
              <Fingerprint className="size-5 text-[#163554]" aria-hidden="true" />
              <span>کلیدهای عبور بدون رمز (Passkeys / WebAuthn)</span>
            </CardTitle>
            <CardDescription>
              کلیدهای سخت‌افزاری (YubiKey) یا زیست‌سنجی دستگاه (Windows Hello / Touch ID) مقاوم در برابر فیشینگ.
            </CardDescription>
          </div>
          <Button
            type="button"
            variant="outline"
            onClick={() => {
              setFeedback(null);
              setNewPasskeyName('');
              setAddPasskeyModalOpen(true);
            }}
            disabled={busy || passkeys.length >= 5}
          >
            <Plus className="size-4" />
            <span>ثبت کلید عبور جدید</span>
          </Button>
        </CardHeader>
        <CardContent>
          {loading ? (
            <div className="flex items-center gap-2 py-4 text-sm text-slate-600">
              <Loader2 className="size-4 animate-spin" />
              <span>در حال بارگذاری کلیدهای عبور…</span>
            </div>
          ) : passkeys.length === 0 ? (
            <div className="rounded-xl border border-dashed border-slate-300 bg-slate-50/70 p-5 text-sm text-slate-600">
              کلید عبوری برای این حساب ثبت نشده است. در صورت پشتیبانی مرورگر و HTTPS می‌توانید تا ۵ کلید عبور ثبت کنید.
            </div>
          ) : (
            <div className="divide-y divide-slate-200 rounded-xl border border-slate-200">
              {passkeys.map(pk => {
                const isOnlyFactor = totalActiveFactors <= 1;
                return (
                  <div
                    key={pk.credentialId}
                    className="flex flex-wrap items-center justify-between gap-3 p-4"
                    data-testid="passkey-row"
                  >
                    <div className="min-w-0 space-y-1">
                      <div className="flex flex-wrap items-center gap-2">
                        <strong className="text-sm font-bold text-slate-900">{pk.name}</strong>
                        {pk.isUserVerified ? (
                          <span className="rounded-full bg-sky-50 px-2.5 py-0.5 text-[11px] font-semibold text-sky-800">
                            تأیید هویت کاربر (UV)
                          </span>
                        ) : null}
                        {pk.isBackedUp ? (
                          <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-[11px] font-medium text-slate-700">
                            همگام‌سازی‌شده
                          </span>
                        ) : (
                          <span className="rounded-full bg-amber-50 px-2.5 py-0.5 text-[11px] font-medium text-amber-800">
                            مقید به سخت‌افزار
                          </span>
                        )}
                      </div>
                      <p className="text-xs text-slate-500">
                        تاریخ ثبت: {formatDateTime(pk.createdAtUtc)}
                      </p>
                    </div>

                    <div className="flex flex-wrap items-center gap-2">
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => {
                          setRenamingPasskey(pk);
                          setRenamePasskeyValue(pk.name);
                        }}
                        disabled={busy}
                        aria-label={`تغییر نام کلید عبور ${pk.name}`}
                      >
                        <Pencil className="size-3.5" />
                        <span>تغییر نام</span>
                      </Button>
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        onClick={() => setRemovingPasskey(pk)}
                        disabled={busy || isOnlyFactor}
                        aria-label={`حذف کلید عبور ${pk.name}`}
                      >
                        <Trash2 className="size-3.5 text-rose-700" />
                        <span>حذف</span>
                      </Button>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </CardContent>
      </Card>

      {/* 3. Recovery Codes & Password Rotation */}
      <div className="panels">
        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2">
              <KeyRound className="size-5 text-[#163554]" aria-hidden="true" />
              <span>کدهای بازیابی یک‌بارمصرف MFA</span>
            </CardTitle>
            <CardDescription>
              برای مواقعی که به هیچ‌یک از گوشی‌های Authenticator دسترسی ندارید. هر کد فقط یک‌بار قابل استفاده است.
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="account-row">
              <span>تعداد کدهای معتبر باقی‌مانده</span>
              <b>
                {typeof recoveryCodesLeft === 'number'
                  ? `${toPersianDigits(recoveryCodesLeft)} کد`
                  : 'بررسی‌نشده'}
              </b>
            </div>
            {(recoveryCodesLeft ?? 8) <= 2 ? (
              <InlineAlert variant="warning">
                تعداد کدهای بازیابی شما رو به اتمام است. توصیه می‌شود همین حالا مجموعهٔ جدیدی تولید و در گاوصندوق رمز ذخیره کنید.
              </InlineAlert>
            ) : null}
            <Button
              type="button"
              variant="outline"
              onClick={() => setConfirmRegenerateOpen(true)}
              disabled={busy || devices.length === 0}
            >
              <RefreshCw className="size-4" />
              <span>بازتولید کدهای بازیابی یک‌بارمصرف</span>
            </Button>
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>تغییر گذرواژه حساب مدیر</CardTitle>
            <CardDescription>
              با تغییر گذرواژه، مهر امنیتی (Security Stamp) چرخش یافته و سایر نشست‌های باز باطل می‌شوند.
            </CardDescription>
          </CardHeader>
          <CardContent>
            <form className="space-y-3.5" onSubmit={handleChangePassword}>
              <FormField id="sec-current-password" label="گذرواژه فعلی" required>
                <PasswordInput
                  autoComplete="current-password"
                  required
                  maxLength={1024}
                  value={currentPassword}
                  onChange={e => setCurrentPassword(e.target.value)}
                  disabled={busy}
                />
              </FormField>
              <FormField id="sec-new-password" label="گذرواژه جدید" required>
                <PasswordInput
                  autoComplete="new-password"
                  required
                  minLength={14}
                  maxLength={1024}
                  value={newPassword}
                  onChange={e => setNewPassword(e.target.value)}
                  disabled={busy}
                />
              </FormField>
              <FormField id="sec-confirm-password" label="تکرار گذرواژه جدید" required>
                <PasswordInput
                  autoComplete="new-password"
                  required
                  minLength={14}
                  maxLength={1024}
                  value={confirmPassword}
                  onChange={e => setConfirmPassword(e.target.value)}
                  disabled={busy}
                />
              </FormField>
              {newPassword.length > 0 ? (
                <PasswordStrengthMeter assessment={passwordAssessment} />
              ) : null}
              <Button type="submit" disabled={busy}>
                {busy ? 'در حال ذخیره…' : 'ذخیره گذرواژه جدید'}
              </Button>
            </form>
          </CardContent>
        </Card>
      </div>

      {/* 4. Active Server-Side Sessions (PR-6) */}
      <Card>
        <CardHeader className="flex flex-row flex-wrap items-start justify-between gap-3">
          <div>
            <CardTitle className="flex items-center gap-2">
              <ShieldCheck className="size-5 text-[#163554]" aria-hidden="true" />
              <span>نشست‌های فعال و مدیریت نشست‌ها</span>
            </CardTitle>
            <CardDescription>
              هر ورود MFA یک شناسه نشست سمت سرور ایجاد می‌کند. نشست‌ها پس از {toPersianDigits(idleTimeoutMinutes)} دقیقه عدم فعالیت منقضی می‌شوند و با حساب‌های زیرساختی دیتابیس تداخلی ندارند.
            </CardDescription>
          </div>
          {sessions.filter(item => item.isActive && !item.isCurrent).length > 0 ? (
            <Button type="button" variant="outline" onClick={() => void handleRevokeOtherSessions()} disabled={busy}>
              خروج از همه نشست‌های دیگر
            </Button>
          ) : null}
        </CardHeader>
        <CardContent>
          {sessions.length === 0 ? (
            <p className="text-sm text-slate-500">هیچ نشست ثبت‌شده‌ای برای نمایش وجود ندارد.</p>
          ) : (
            <div className="table-wrap">
              <table className="vendor-table">
                <thead>
                  <tr>
                    <th scope="col">مرورگر / دستگاه</th>
                    <th scope="col">روش احراز هویت</th>
                    <th scope="col">نشانی IP (پوشش‌دار)</th>
                    <th scope="col">شروع نشست</th>
                    <th scope="col">آخرین فعالیت</th>
                    <th scope="col">وضعیت</th>
                    <th scope="col">عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {sessions.map(session => (
                    <tr key={session.id}>
                      <td className="font-medium text-slate-900">
                        {session.browserSummary}
                        {session.isCurrent ? (
                          <span className="status ok ms-2">نشست فعلی</span>
                        ) : null}
                      </td>
                      <td dir="ltr">{session.authMethod}</td>
                      <td dir="ltr">{session.clientIpMasked ?? '—'}</td>
                      <td>{formatDateTime(session.createdAtUtc)}</td>
                      <td>{formatDateTime(session.lastSeenAtUtc)}</td>
                      <td>
                        <span className={session.isActive ? 'status ok' : 'status'}>
                          {session.status === 'Active'
                            ? 'فعال'
                            : session.status === 'Revoked'
                              ? 'باطل‌شده'
                              : 'منقضی'}
                        </span>
                      </td>
                      <td>
                        {session.isActive ? (
                          <Button
                            type="button"
                            variant="outline"
                            size="sm"
                            onClick={() => void handleRevokeSession(session.id)}
                            disabled={busy}
                          >
                            {session.isCurrent ? 'خروج از این نشست' : 'خاتمه نشست'}
                          </Button>
                        ) : (
                          <span className="text-xs text-slate-400">—</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </CardContent>
      </Card>

      {/* 5. Owner Emergency Recovery Kit (PR-3, SuperAdmin only) */}
      {canManageAdmins ? (
        <Card>
          <CardHeader className="flex flex-row flex-wrap items-start justify-between gap-3">
            <div>
              <CardTitle className="flex items-center gap-2">
                <ShieldAlert className="size-5 text-amber-700" aria-hidden="true" />
                <span>کیت بازیابی اضطراری مالک (بدون کلید ثابت یا Backdoor)</span>
              </CardTitle>
              <CardDescription>
                صدور کلید یک‌بارمصرف ۱۲۰ بیتی با نمک و هش SHA-256 برای مواقع بحرانی قفل حساب مالک یا فقدان هم‌زمان همه گوشی‌ها. این کلید قابل ابطال آنی و کاملاً قابل ممیزی است.
              </CardDescription>
            </div>
            <div className="flex flex-wrap gap-2">
              {ownerKitStatus?.hasActiveEmergencyKey ? (
                <Button type="button" variant="outline" onClick={() => void handleRevokeOwnerEmergencyKit()} disabled={busy}>
                  ابطال کلید اضطراری فعال
                </Button>
              ) : null}
              <Button type="button" onClick={() => void handleIssueOwnerEmergencyKit()} disabled={busy}>
                {ownerKitStatus?.hasActiveEmergencyKey ? 'صدور کلید جایگزین جدید' : 'صدور کلید بازیابی اضطراری مالک'}
              </Button>
            </div>
          </CardHeader>
          <CardContent className="space-y-3">
            {freshOwnerKey ? (
              <div className="rounded-xl border border-amber-300 bg-amber-50/80 p-4 space-y-2">
                <p className="text-xs font-semibold text-amber-950">
                  کلید زیر فقط همین یک‌بار نمایش داده می‌شود و متن خام آن هرگز در پایگاه داده ذخیره نشده است:
                </p>
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <code dir="ltr" className="rounded bg-white px-3 py-2 font-mono text-sm font-bold text-slate-900 ring-1 ring-amber-300">
                    {freshOwnerKey}
                  </code>
                  <Button type="button" variant="outline" size="sm" onClick={() => setFreshOwnerKey(null)}>
                    پنهان‌سازی کلید از صفحه
                  </Button>
                </div>
              </div>
            ) : null}
            <p className="text-xs text-slate-600">
              {ownerKitStatus?.hasActiveEmergencyKey && ownerKitStatus.activeKit
                ? `وضعیت فعلی: یک کلید اضطراری فعال تا تاریخ ${formatDateTime(ownerKitStatus.activeKit.expiresAtUtc)} ثبت شده است.`
                : 'وضعیت فعلی: هیچ کلید اضطراری فعالی ثبت نشده است (امکان صدور از پنل یا از طریق دستور کنسول سرور issue-owner-recovery وجود دارد).'}
            </p>
          </CardContent>
        </Card>
      ) : null}

      {/* Add TOTP Device Modal */}
      <ModalDialog
        open={addTotpModalOpen}
        onClose={closeAddTotpModal}
        title="ثبت برنامه احراز هویت (Authenticator) جدید"
        description={
          pendingEnrollment
            ? `رمزینه زیر صرفاً یک‌بار برای «${pendingEnrollment.deviceName}» نمایش داده می‌شود.`
            : 'یک نام مشخص برای گوشی یا ابزار احراز هویت وارد کنید تا در آینده به سادگی قابل تشخیص باشد.'
        }
      >
        {!pendingEnrollment ? (
          <form className="space-y-4" onSubmit={handleStartTotpEnrollment}>
            <FormField
              id="new-totp-device-name"
              label="نام دستگاه"
              required
              hint="مثال: گوشی اصلی، آیفون کاری، تبلت پشتیبان"
            >
              <TextInput
                required
                minLength={2}
                maxLength={100}
                value={newDeviceName}
                onChange={e => setNewDeviceName(e.target.value)}
                placeholder="مثال: گوشی پشتیبان"
                disabled={busy}
              />
            </FormField>
            <div className="flex justify-end gap-2">
              <Button type="button" variant="ghost" onClick={closeAddTotpModal} disabled={busy}>
                انصراف
              </Button>
              <Button type="submit" disabled={busy}>
                {busy ? 'در حال ایجاد کلید مستقل…' : 'ادامه و نمایش رمزینه QR'}
              </Button>
            </div>
          </form>
        ) : (
          <form className="space-y-4" onSubmit={handleConfirmTotpEnrollment}>
            <TotpQrCode
              authenticatorUri={pendingEnrollment.authenticatorUri}
              sharedKey={pendingEnrollment.sharedKey}
              accountLabel={`${userName ?? ''} (${pendingEnrollment.deviceName})`}
            />
            <FormField
              id="confirm-new-totp-code"
              label="کد شش‌رقمی تولیدشده روی همین گوشی"
              required
            >
              <TextInput
                dir="ltr"
                autoComplete="one-time-code"
                inputMode="numeric"
                pattern="[0-9]{6}"
                minLength={6}
                maxLength={6}
                required
                value={confirmCode}
                onChange={e =>
                  setConfirmCode(normalizeAsciiDigits(e.target.value).replace(/\D/g, '').slice(0, 6))
                }
                placeholder="123456"
                className="text-center font-mono tracking-[0.3em]"
                disabled={busy}
              />
            </FormField>
            <div className="flex justify-end gap-2">
              <Button type="button" variant="ghost" onClick={closeAddTotpModal} disabled={busy}>
                لغو و پاک‌سازی کلید
              </Button>
              <Button type="submit" disabled={busy}>
                {busy ? 'در حال تأیید…' : 'تأیید و فعال‌سازی دستگاه'}
              </Button>
            </div>
          </form>
        )}
      </ModalDialog>

      {/* Rename TOTP Modal */}
      <ModalDialog
        open={Boolean(renamingDevice)}
        onClose={() => setRenamingDevice(null)}
        title="تغییر نام دستگاه احراز هویت"
        description="تغییر نام، کلید امنیتی دستگاه را تغییر نمی‌دهد و نیازی به اسکن مجدد نیست."
      >
        <form className="space-y-4" onSubmit={handleRenameTotpDevice}>
          <FormField id="rename-totp-input" label="نام جدید دستگاه" required>
            <TextInput
              required
              minLength={2}
              maxLength={100}
              value={renameDeviceValue}
              onChange={e => setRenameDeviceValue(e.target.value)}
              disabled={busy}
            />
          </FormField>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="ghost" onClick={() => setRenamingDevice(null)} disabled={busy}>
              انصراف
            </Button>
            <Button type="submit" disabled={busy}>
              ذخیره نام جدید
            </Button>
          </div>
        </form>
      </ModalDialog>

      {/* Remove TOTP Confirmation Modal */}
      <ModalDialog
        open={Boolean(removingDevice)}
        onClose={() => setRemovingDevice(null)}
        title="حذف مستقل دستگاه احراز هویت"
        description={
          removingDevice
            ? `آیا از حذف «${removingDevice.deviceName}» اطمینان دارید؟ کدهای این گوشی بلافاصله بی‌اعتبار می‌شوند، اما سایر گوشی‌ها و کلیدهای عبور شما فعال باقی می‌مانند.`
            : ''
        }
      >
        <div className="flex justify-end gap-2 pt-2">
          <Button type="button" variant="ghost" onClick={() => setRemovingDevice(null)} disabled={busy}>
            انصراف
          </Button>
          <Button type="button" variant="destructive" onClick={() => void handleRemoveTotpDevice()} disabled={busy}>
            {busy ? 'در حال حذف…' : 'بله، این دستگاه حذف شود'}
          </Button>
        </div>
      </ModalDialog>

      {/* Add Passkey Modal */}
      <ModalDialog
        open={addPasskeyModalOpen}
        onClose={() => setAddPasskeyModalOpen(false)}
        title="ثبت کلید عبور (Passkey) جدید"
        description="یک نام توصیفی برای کلید امنیتی یا زیست‌سنجی دستگاه وارد کنید."
      >
        <form className="space-y-4" onSubmit={handleRegisterPasskey}>
          <FormField id="new-passkey-name" label="نام نمایشی کلید عبور" required>
            <TextInput
              required
              minLength={2}
              maxLength={100}
              value={newPasskeyName}
              onChange={e => setNewPasskeyName(e.target.value)}
              placeholder="مثال: YubiKey 5C اصلی یا Windows Hello لپ‌تاپ"
              disabled={busy}
            />
          </FormField>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="ghost" onClick={() => setAddPasskeyModalOpen(false)} disabled={busy}>
              انصراف
            </Button>
            <Button type="submit" disabled={busy}>
              {busy ? 'در انتظار تأیید مرورگر…' : 'ادامه و ثبت در مرورگر'}
            </Button>
          </div>
        </form>
      </ModalDialog>

      {/* Rename Passkey Modal */}
      <ModalDialog
        open={Boolean(renamingPasskey)}
        onClose={() => setRenamingPasskey(null)}
        title="تغییر نام کلید عبور"
      >
        <form className="space-y-4" onSubmit={handleRenamePasskey}>
          <FormField id="rename-passkey-input" label="نام جدید کلید عبور" required>
            <TextInput
              required
              minLength={2}
              maxLength={100}
              value={renamePasskeyValue}
              onChange={e => setRenamePasskeyValue(e.target.value)}
              disabled={busy}
            />
          </FormField>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="ghost" onClick={() => setRenamingPasskey(null)} disabled={busy}>
              انصراف
            </Button>
            <Button type="submit" disabled={busy}>
              ذخیره نام
            </Button>
          </div>
        </form>
      </ModalDialog>

      {/* Remove Passkey Confirmation Modal */}
      <ModalDialog
        open={Boolean(removingPasskey)}
        onClose={() => setRemovingPasskey(null)}
        title="لغو کلید عبور"
        description={
          removingPasskey
            ? `آیا از لغو و حذف کلید عبور «${removingPasskey.name}» مطمئن هستید؟`
            : ''
        }
      >
        <div className="flex justify-end gap-2 pt-2">
          <Button type="button" variant="ghost" onClick={() => setRemovingPasskey(null)} disabled={busy}>
            انصراف
          </Button>
          <Button type="button" variant="destructive" onClick={() => void handleRemovePasskey()} disabled={busy}>
            بله، کلید عبور حذف شود
          </Button>
        </div>
      </ModalDialog>

      {/* Confirm Recovery Code Regeneration */}
      <ModalDialog
        open={confirmRegenerateOpen}
        onClose={() => setConfirmRegenerateOpen(false)}
        title="بازتولید کدهای بازیابی یک‌بارمصرف"
        description="با صدور مجموعه جدید، تمام کدهای بازیابی قبلی بلافاصله از درجه اعتبار ساقط می‌شوند."
      >
        <div className="flex justify-end gap-2 pt-2">
          <Button type="button" variant="ghost" onClick={() => setConfirmRegenerateOpen(false)} disabled={busy}>
            انصراف
          </Button>
          <Button type="button" onClick={() => void handleRegenerateRecoveryCodes()} disabled={busy}>
            {busy ? 'در حال تولید…' : 'تأیید و صدور کدهای جدید'}
          </Button>
        </div>
      </ModalDialog>

      {/* Show Newly Generated Recovery Codes Once */}
      <ModalDialog
        open={Boolean(freshRecoveryCodes)}
        onClose={() => setFreshRecoveryCodes(null)}
        title="کدهای بازیابی یک‌بارمصرف جدید"
        description="این کدها فقط همین یک‌بار نمایش داده می‌شوند. پیش از بستن پنجره، آن‌ها را در مدیریت رمز امن ذخیره کنید."
      >
        {freshRecoveryCodes ? (
          <div className="space-y-4">
            <div className="fn-recovery-grid" dir="ltr">
              {freshRecoveryCodes.map(code => (
                <code key={code} className="fn-recovery-chip">
                  {code}
                </code>
              ))}
            </div>
            <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-600">
              <span className="inline-flex items-center gap-1.5">
                <ShieldAlert className="size-4 text-amber-600" />
                ذخیره روی سرور فقط به صورت هش SHA-256 انجام شد.
              </span>
              <div className="flex items-center gap-2">
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  onClick={async () => {
                    try {
                      await navigator.clipboard.writeText(freshRecoveryCodes.join('\n'));
                      setCopiedRecoveryCodes(true);
                    } catch {
                      setCopiedRecoveryCodes(false);
                    }
                  }}
                >
                  {copiedRecoveryCodes ? <Check className="size-3.5" /> : <Copy className="size-3.5" />}
                  <span>{copiedRecoveryCodes ? 'کپی شد' : 'کپی همه'}</span>
                </Button>
                <Button type="button" onClick={() => setFreshRecoveryCodes(null)}>
                  ذخیره کردم، بستن
                </Button>
              </div>
            </div>
          </div>
        ) : null}
      </ModalDialog>
    </section>
  );
}
