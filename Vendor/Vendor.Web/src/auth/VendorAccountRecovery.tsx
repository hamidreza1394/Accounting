import * as React from 'react';
import {
  ArrowLeft,
  ArrowRight,
  KeyRound,
  Loader2,
  Mail,
  ShieldAlert,
  UserSearch,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import {
  FormField,
  InlineAlert,
  PasswordInput,
  PasswordStrengthMeter,
  TextInput,
} from '@/components/ui/form-primitives';
import { evaluatePasswordClient } from '@/lib/persian';
import { VendorAuthShell } from './VendorAuthShell';

export type RecoveryTab = 'password' | 'email-otp' | 'username' | 'mfa' | 'owner-emergency' | 'reset-confirm';

export type ResetFragmentContext = {
  userId: string;
  token: string;
};

async function readRecoveryFailure(
  response: Response,
  fallback: string,
): Promise<{ code: string; message: string }> {
  if (response.status === 429) {
    return {
      code: '',
      message: 'تعداد درخواست‌های بازیابی بیش از سقف مجاز است؛ لطفاً یک دقیقه صبر کنید.',
    };
  }
  try {
    const body = (await response.json()) as {
      error?: string;
      errorCode?: string;
      message?: string;
      userMessage?: string;
      title?: string;
    };
    const message =
      (typeof body.userMessage === 'string' && body.userMessage) ||
      (typeof body.title === 'string' && body.title) ||
      ((typeof body.error === 'string' && body.error.trim() !== '' && /^[a-z][a-z0-9_]{2,63}$/.test(body.error) === false) ? body.error : null) ||
      body.message ||
      fallback;
    // The stable, machine-readable code from the contract body (or a legacy snake_case error).
    const code =
      typeof body.errorCode === 'string' && body.errorCode
        ? body.errorCode
        : typeof body.error === 'string' && /^[a-z][a-z0-9_]{2,63}$/.test(body.error)
          ? body.error
          : '';
    return { code, message };
  } catch {
    return { code: '', message: fallback };
  }
}

async function readRecoveryError(response: Response, fallback: string): Promise<string> {
  const { message } = await readRecoveryFailure(response, fallback);
  return message;
}

export function VendorAccountRecovery({
  initialTab = 'password',
  resetContext,
  initialEmailConfigured,
  fetchCsrfToken,
  onBackToSignIn,
  onPasswordResetSuccess,
}: {
  initialTab?: RecoveryTab | undefined;
  resetContext?: ResetFragmentContext | null | undefined;
  initialEmailConfigured?: boolean | undefined;
  fetchCsrfToken: () => Promise<string>;
  onBackToSignIn: () => void;
  onPasswordResetSuccess: (noticeMessage: string) => void;
}) {
  const [tab, setTab] = React.useState<RecoveryTab>(
    resetContext ? 'reset-confirm' : initialTab,
  );
  const [emailConfigured, setEmailConfigured] = React.useState<boolean>(
    initialEmailConfigured ?? false,
  );
  const [loadingCapabilities, setLoadingCapabilities] = React.useState(
    initialEmailConfigured === undefined,
  );

  const [email, setEmail] = React.useState('');
  const [otpCode, setOtpCode] = React.useState('');
  const [otpRequested, setOtpRequested] = React.useState(false);
  const [ownerIdentity, setOwnerIdentity] = React.useState('');
  const [emergencyKey, setEmergencyKey] = React.useState('');
  const [rotateMfaCodes, setRotateMfaCodes] = React.useState(false);
  const [issuedEmergencyMfaCodes, setIssuedEmergencyMfaCodes] = React.useState<string[] | null>(null);
  const [newPassword, setNewPassword] = React.useState('');
  const [confirmPassword, setConfirmPassword] = React.useState('');
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState('');
  const [successMessage, setSuccessMessage] = React.useState('');

  React.useEffect(() => {
    if (initialEmailConfigured !== undefined) return undefined;
    let active = true;
    fetch('/api/auth/recovery/capabilities', {
      credentials: 'same-origin',
      cache: 'no-store',
    })
      .then(async res => {
        if (!res.ok || !active) return;
        const body = (await res.json()) as { emailProviderConfigured?: boolean };
        setEmailConfigured(Boolean(body.emailProviderConfigured));
      })
      .catch(() => {})
      .finally(() => {
        if (active) setLoadingCapabilities(false);
      });
    return () => {
      active = false;
    };
  }, [initialEmailConfigured]);

  const passwordAssessment = React.useMemo(
    () => evaluatePasswordClient(newPassword),
    [newPassword],
  );

  async function submitEmailFlow(
    event: React.FormEvent<HTMLFormElement>,
    kind: 'password' | 'username',
  ) {
    event.preventDefault();
    if (busy) return;
    setError('');
    setSuccessMessage('');

    const trimmedEmail = email.trim();
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(trimmedEmail)) {
      setError('لطفاً نشانی ایمیل معتبر سازمانی وارد کنید.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const endpoint =
        kind === 'password'
          ? '/api/auth/recovery/password/request'
          : '/api/auth/recovery/username';

      const response = await fetch(endpoint, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({ email: trimmedEmail }),
      });

      if (response.status === 503) {
        const { code, message } = await readRecoveryFailure(
          response,
          'سرویس ارسال ایمیل در این محیط پیکربندی نشده است.',
        );
        // Only a genuine "email not configured" answer disables the email recovery form; a 503 that
        // comes from a transient database or transport failure must show the error and keep the form.
        if (code === 'email_provider_unconfigured' || code === 'email_not_configured') {
          setEmailConfigured(false);
        }
        throw new Error(message);
      }

      if (!response.ok) {
        throw new Error(await readRecoveryError(response, 'ثبت درخواست بازیابی انجام نشد.'));
      }

      setSuccessMessage(
        kind === 'password'
          ? 'در صورت وجود حساب مدیر فعال با این ایمیل، پیوند یک‌بارمصرف بازنشانی رمز عبور (با اعتبار ۱۵ دقیقه) ارسال شد. صندوق ورودی خود را بررسی کنید.'
          : 'در صورت وجود حساب مدیر فعال با این ایمیل، یادآوری نام کاربری به نشانی ثبت‌شده ارسال شد.',
      );
      setEmail('');
    } catch (err) {
      setError(err instanceof Error ? err.message : 'ارتباط با سرور برقرار نشد.');
    } finally {
      setBusy(false);
    }
  }

  async function submitPasswordResetConfirm(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !resetContext) return;
    setError('');
    setSuccessMessage('');

    if (!passwordAssessment.isValid) {
      setError('گذرواژه جدید همهٔ الزامات امنیتی سامانه مرکزی را برآورده نمی‌کند.');
      return;
    }
    if (newPassword !== confirmPassword) {
      setError('تکرار گذرواژه جدید با گذرواژه واردشده مطابقت ندارد.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/recovery/password/confirm', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          userId: resetContext.userId,
          token: resetContext.token,
          newPassword,
          confirmPassword,
        }),
      });

      if (!response.ok) {
        throw new Error(
          await readRecoveryError(
            response,
            'پیوند بازیابی نامعتبر، منقضی یا قبلاً استفاده شده است.',
          ),
        );
      }

      setNewPassword('');
      setConfirmPassword('');
      onPasswordResetSuccess(
        'گذرواژه شما با موفقیت بازنشانی شد و تمام نشست‌های قبلی باطل گردید. اکنون با گذرواژه جدید و عامل دوم (MFA) وارد شوید.',
      );
    } catch (err) {
      setError(err instanceof Error ? err.message : 'بازنشانی گذرواژه انجام نشد.');
    } finally {
      setBusy(false);
    }
  }

  async function requestEmailOtp(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setError('');
    setSuccessMessage('');

    const trimmedEmail = email.trim();
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(trimmedEmail)) {
      setError('لطفاً نشانی ایمیل معتبر سازمانی وارد کنید.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/recovery/email-otp/request', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({ email: trimmedEmail }),
      });

      if (response.status === 503) {
        const { code, message } = await readRecoveryFailure(
          response,
          'سرویس ارسال ایمیل در این محیط پیکربندی نشده است.',
        );
        // Only a genuine "email not configured" answer disables the email recovery form; a 503 that
        // comes from a transient database or transport failure must show the error and keep the form.
        if (code === 'email_provider_unconfigured' || code === 'email_not_configured') {
          setEmailConfigured(false);
        }
        throw new Error(message);
      }
      if (!response.ok) {
        throw new Error(await readRecoveryError(response, 'ارسال کد یک‌بارمصرف انجام نشد.'));
      }

      setOtpRequested(true);
      setSuccessMessage(
        'در صورت وجود حساب فعال با این نشانی، کد شش‌رقمی یک‌بارمصرف (معتبر به مدت ۱۰ دقیقه) ارسال شد.',
      );
    } catch (err) {
      setError(err instanceof Error ? err.message : 'ارتباط با سرور برقرار نشد.');
    } finally {
      setBusy(false);
    }
  }

  async function submitEmailOtpComplete(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setError('');
    setSuccessMessage('');

    if (!passwordAssessment.isValid) {
      setError('گذرواژه جدید همهٔ الزامات امنیتی سامانه مرکزی را برآورده نمی‌کند.');
      return;
    }
    if (newPassword !== confirmPassword) {
      setError('تکرار گذرواژه جدید با گذرواژه واردشده مطابقت ندارد.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/recovery/email-otp/complete', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          email: email.trim(),
          otpCode: otpCode.trim(),
          newPassword,
          confirmPassword,
        }),
      });

      if (!response.ok) {
        throw new Error(await readRecoveryError(response, 'کد یک‌بارمصرف نامعتبر یا منقضی شده است.'));
      }

      setOtpCode('');
      setNewPassword('');
      setConfirmPassword('');
      setOtpRequested(false);
      onPasswordResetSuccess(
        'گذرواژه با کد یک‌بارمصرف ایمیل بازنشانی شد و نشست‌های قبلی باطل گردید. اکنون با گذرواژه جدید و عامل دوم (MFA) وارد شوید.',
      );
    } catch (err) {
      setError(err instanceof Error ? err.message : 'تأیید کد یک‌بارمصرف انجام نشد.');
    } finally {
      setBusy(false);
    }
  }

  async function submitOwnerEmergency(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setError('');
    setSuccessMessage('');

    if (!passwordAssessment.isValid) {
      setError('گذرواژه جدید همهٔ الزامات امنیتی سامانه مرکزی را برآورده نمی‌کند.');
      return;
    }
    if (newPassword !== confirmPassword) {
      setError('تکرار گذرواژه جدید با گذرواژه واردشده مطابقت ندارد.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/auth/recovery/owner-emergency/complete', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          userNameOrEmail: ownerIdentity.trim(),
          emergencyRecoveryKey: emergencyKey.trim(),
          newPassword,
          confirmPassword,
          rotateMfaRecoveryCodes: rotateMfaCodes,
        }),
      });

      if (!response.ok) {
        throw new Error(await readRecoveryError(response, 'کلید بازیابی اضطراری مالک نامعتبر، منقضی یا ابطال شده است.'));
      }

      const payload = (await response.json()) as { recoveryCodes?: string[] | null };
      setEmergencyKey('');
      setNewPassword('');
      setConfirmPassword('');

      if (payload.recoveryCodes && payload.recoveryCodes.length > 0) {
        setIssuedEmergencyMfaCodes(payload.recoveryCodes);
        setSuccessMessage(
          'بازیابی اضطراری مالک با موفقیت انجام شد. کدهای یک‌بارمصرف MFA زیر فقط همین یک بار نمایش داده می‌شوند؛ آن‌ها را ذخیره کنید و سپس وارد شوید.',
        );
      } else {
        onPasswordResetSuccess(
          'بازیابی اضطراری مالک با موفقیت انجام شد، قفل حساب باز گردید و نشست‌های قبلی باطل شدند.',
        );
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'بازیابی اضطراری مالک انجام نشد.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <VendorAuthShell
      eyebrow="مرکز بازیابی امن اعتبارنامه"
      title={
        tab === 'reset-confirm'
          ? 'تعیین گذرواژه جدید'
          : 'بازیابی دسترسی حساب مدیر'
      }
      subtitle={
        tab === 'reset-confirm'
          ? 'پیوند یک‌بارمصرف شما بررسی می‌شود. پس از ذخیره، این توکن بلافاصله باطل خواهد شد.'
          : 'مسیر بازیابی متناسب با نوع اعتبارنامه خود را انتخاب کنید. هیچ عملیات بازیابی بدون ثبت در دفتر ممیزی انجام نمی‌شود.'
      }
      wideForm
      footerNote={
        <div className="flex items-center justify-between text-xs text-slate-500">
          <span>بازگشت به درگاه اصلی ورود مدیران</span>
          <button type="button" className="fn-link-btn" onClick={onBackToSignIn}>
            صفحهٔ ورود به پنل مرکزی
          </button>
        </div>
      }
    >
      <div className="space-y-4">
        {tab !== 'reset-confirm' ? (
          <div className="fn-tab-strip" role="tablist" aria-label="روش‌های بازیابی حساب">
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'password'}
              className={`fn-tab-btn ${tab === 'password' ? 'fn-tab-btn-active' : ''}`}
              onClick={() => {
                setTab('password');
                setError('');
                setSuccessMessage('');
              }}
            >
              <KeyRound className="size-3.5" />
              <span>بازیابی رمز عبور</span>
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'email-otp'}
              className={`fn-tab-btn ${tab === 'email-otp' ? 'fn-tab-btn-active' : ''}`}
              onClick={() => {
                setTab('email-otp');
                setError('');
                setSuccessMessage('');
              }}
            >
              <Mail className="size-3.5" />
              <span>کد یک‌بارمصرف ایمیل</span>
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'username'}
              className={`fn-tab-btn ${tab === 'username' ? 'fn-tab-btn-active' : ''}`}
              onClick={() => {
                setTab('username');
                setError('');
                setSuccessMessage('');
              }}
            >
              <UserSearch className="size-3.5" />
              <span>یادآوری نام کاربری</span>
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'mfa'}
              className={`fn-tab-btn ${tab === 'mfa' ? 'fn-tab-btn-active' : ''}`}
              onClick={() => {
                setTab('mfa');
                setError('');
                setSuccessMessage('');
              }}
            >
              <ShieldAlert className="size-3.5" />
              <span>بازیابی عامل دوم (MFA)</span>
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'owner-emergency'}
              className={`fn-tab-btn ${tab === 'owner-emergency' ? 'fn-tab-btn-active' : ''}`}
              onClick={() => {
                setTab('owner-emergency');
                setError('');
                setSuccessMessage('');
              }}
            >
              <ShieldAlert className="size-3.5" />
              <span>بازیابی اضطراری مالک</span>
            </button>
          </div>
        ) : null}

        {error ? (
          <InlineAlert variant="error" title="امکان ادامه درخواست وجود ندارد">
            {error}
          </InlineAlert>
        ) : null}

        {successMessage ? (
          <InlineAlert variant="success" title="درخواست ثبت شد">
            {successMessage}
          </InlineAlert>
        ) : null}

        {(tab === 'password' || tab === 'username') ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>
                {tab === 'password'
                  ? 'درخواست پیوند یک‌بارمصرف بازنشانی رمز عبور'
                  : 'ارسال یادآوری نام کاربری به ایمیل ثبت‌شده'}
              </CardTitle>
              <CardDescription>
                {tab === 'password'
                  ? 'توکن بازیابی دارای ۲۵۶ بیت آنتروپی تصادفی، اعتبار ۱۵ دقیقه‌ای و مصرف یک‌بار است و هرگز MFA حساب شما را غیرفعال نمی‌کند.'
                  : 'برای جلوگیری از افشای فهرست مدیران، پاسخ سامانه برای ایمیل‌های موجود و ناموجود یکسان است.'}
              </CardDescription>
            </CardHeader>

            <CardContent className="space-y-4">
              {loadingCapabilities ? (
                <p role="status" className="text-xs text-slate-500">
                  در حال بررسی وضعیت سرویس ارسال ایمیل…
                </p>
              ) : !emailConfigured ? (
                <div className="space-y-4">
                  <InlineAlert
                    variant="warning"
                    title="سرویس ارسال ایمیل در این محیط پیکربندی نشده است"
                  >
                    <p>
                      در حال حاضر هیچ سرویس SMTP فعالی روی سرور فروشنده تنظیم نشده است؛ بنابراین سامانه به جای شبیه‌سازی غیرواقعی، ارسال ایمیل خودکار را متوقف نگه داشته است.
                    </p>
                  </InlineAlert>

                  <div className="rounded-xl border border-slate-200 bg-slate-50/90 p-4 text-xs leading-7 text-slate-700 space-y-2">
                    <strong className="block text-slate-900">
                      مسیرهای امن جایگزین در محیط فعلی:
                    </strong>
                    <ul className="list-disc space-y-1.5 pe-5">
                      <li>
                        <strong>ورود با کلید عبور (Passkey):</strong> اگر پیش‌تر Passkey روی مرورگر یا کلید امنیتی خود ثبت کرده‌اید، بدون نیاز به رمز عبور مستقیماً از صفحهٔ ورود وارد شوید.
                      </li>
                      <li>
                        <strong>پیکربندی کانال ایمیل سازمانی:</strong> مدیر زیرساخت می‌تواند متغیرهای{' '}
                        <code dir="ltr" className="rounded bg-white px-1.5 py-0.5 font-mono text-[11px] ring-1 ring-slate-200">
                          FARANO_VENDOR_Email__Enabled=true
                        </code>{' '}
                        و مشخصات{' '}
                        <code dir="ltr" className="rounded bg-white px-1.5 py-0.5 font-mono text-[11px] ring-1 ring-slate-200">
                          SmtpHost / FromAddress
                        </code>{' '}
                        را روی سرویس تنظیم کند تا بازیابی ایمیلی فعال شود.
                      </li>
                      <li>
                        <strong>محیط‌های آفلاین / ایزوله:</strong> از رویهٔ کنترل‌شدهٔ تیم امنیت زیرساخت با ثبت کامل در جدول ممیزی استفاده نمایید.
                      </li>
                    </ul>
                  </div>

                  <div className="flex justify-start">
                    <Button type="button" variant="outline" onClick={onBackToSignIn}>
                      <ArrowRight className="size-4" />
                      <span>بازگشت به صفحهٔ ورود</span>
                    </Button>
                  </div>
                </div>
              ) : (
                <form
                  className="space-y-4"
                  onSubmit={event => void submitEmailFlow(event, tab)}
                  noValidate
                >
                  <FormField
                    id="recovery-email"
                    label="نشانی ایمیل ثبت‌شده مدیر"
                    required
                    hint="فقط ایمیل سازمانی مرتبط با حساب مدیر مرکزی پذیرفته می‌شود."
                  >
                    <TextInput
                      type="email"
                      dir="ltr"
                      autoComplete="email"
                      maxLength={256}
                      value={email}
                      onChange={e => setEmail(e.target.value)}
                      placeholder="admin@company.example"
                      disabled={busy}
                    />
                  </FormField>

                  <div className="flex flex-wrap items-center justify-between gap-3 pt-1">
                    <Button
                      type="button"
                      variant="outline"
                      onClick={onBackToSignIn}
                      disabled={busy}
                    >
                      <ArrowRight className="size-4" />
                      <span>انصراف</span>
                    </Button>

                    <Button
                      type="submit"
                      size="lg"
                      disabled={busy}
                      className="fn-primary-cta min-w-52"
                    >
                      {busy ? (
                        <>
                          <Loader2 className="size-4 animate-spin" />
                          <span>در حال ثبت درخواست…</span>
                        </>
                      ) : (
                        <>
                          <Mail className="size-4" />
                          <span>
                            {tab === 'password'
                              ? 'ارسال پیوند بازنشانی یک‌بارمصرف'
                              : 'ارسال یادآوری نام کاربری'}
                          </span>
                        </>
                      )}
                    </Button>
                  </div>
                </form>
              )}
            </CardContent>
          </Card>
        ) : null}

        {tab === 'mfa' ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>بازیابی دسترسی در صورت عدم دسترسی به برنامه Authenticator</CardTitle>
              <CardDescription>
                بر اساس سیاست امنیتی فرانو، بازنشانی رمز عبور هرگز عامل دوم (MFA) را حذف نمی‌کند.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4 text-xs leading-7 text-slate-700">
              <div className="rounded-xl border border-slate-200 bg-slate-50 p-4 space-y-2.5">
                <strong className="block text-sm text-slate-900">
                  ۱. ورود با کد بازیابی یک‌بارمصرف (Recovery Code)
                </strong>
                <p>
                  در صفحهٔ ورود، ابتدا نام کاربری و گذرواژه خود را وارد کنید. در مرحلهٔ دوم، گزینهٔ{' '}
                  <strong>«استفاده از کد بازیابی یک‌بارمصرف»</strong> را انتخاب کرده و یکی از ۸ کد ذخیره‌شده هنگام راه‌اندازی (مانند{' '}
                  <code dir="ltr" className="rounded bg-white px-1.5 py-0.5 font-mono ring-1 ring-slate-200">
                    ABCD-EFGH-JK
                  </code>
                  ) را وارد کنید. آن کد پس از مصرف به‌صورت خودکار باطل و در دفتر ممیزی ثبت می‌شود.
                </p>
              </div>

              <div className="rounded-xl border border-slate-200 bg-slate-50 p-4 space-y-2.5">
                <strong className="block text-sm text-slate-900">
                  ۲. ورود با کلید عبور سخت‌افزاری یا مرورگر (Passkey)
                </strong>
                <p>
                  اگر قبلاً در بخش «وضعیت امنیت حساب» یک کلید عبور (WebAuthn Passkey) ثبت کرده‌اید، کلید عبور به‌تنهایی یک عامل رمزنگاری‌شدهٔ چندعاملی محسوب می‌شود و بدون نیاز به کد TOTP وارد پنل خواهید شد.
                </p>
              </div>

              <div className="rounded-xl border border-amber-200 bg-amber-50/70 p-4 space-y-2">
                <strong className="block text-sm text-amber-950">
                  ۳. رویه اضطراری در صورت فقدان هم‌زمان دستگاه MFA و تمام کدهای بازیابی
                </strong>
                <p className="text-amber-900">
                  برای جلوگیری از تصاحب حساب از طریق وب عمومی، بازنشانی کامل MFA مدیر ارشد از طریق فرم ناشناس اینترنتی مجاز نیست. در صورت وجود مدیر ارشد فعال دوم، چرخش کنترل‌شده از مسیر حاکمیتی انجام می‌شود؛ در غیر این صورت، عملیات بازیابی اضطراری صرفاً توسط اپراتور مجاز زیرساخت روی میزبان سرور و با ثبت رخداد ممیزی انجام می‌گیرد.
                </p>
              </div>

              <div className="flex justify-between pt-1">
                <Button type="button" onClick={onBackToSignIn} className="fn-primary-cta">
                  <span>بازگشت به ورود و استفاده از کد بازیابی</span>
                  <ArrowLeft className="size-4 text-[#e5b962]" />
                </Button>
              </div>
            </CardContent>
          </Card>
        ) : null}

        {tab === 'email-otp' ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>بازیابی گذرواژه با کد یک‌بارمصرف ایمیل (۱۰ دقیقه)</CardTitle>
              <CardDescription>
                کد شش‌رقمی با نمک تصادفی و هش SHA-256 ذخیره می‌شود، حداکثر ۱۰ دقیقه اعتبار دارد، پس از اولین مصرف باطل می‌گردد و هرگز MFA حساب را غیرفعال نمی‌کند.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4">
              {!emailConfigured && !loadingCapabilities ? (
                <InlineAlert variant="warning" title="سرویس ارسال ایمیل در این محیط پیکربندی نشده است">
                  برای استفاده از کد یک‌بارمصرف ایمیل، ابتدا باید تنظیمات SMTP در بخش «تنظیمات امنیتی و SMTP» فعال شود یا از «بازیابی اضطراری مالک» / Passkey استفاده کنید.
                </InlineAlert>
              ) : !otpRequested ? (
                <form className="space-y-4" onSubmit={requestEmailOtp} noValidate>
                  <FormField id="otp-recovery-email" label="نشانی ایمیل ثبت‌شده مدیر" required>
                    <TextInput
                      type="email"
                      dir="ltr"
                      autoComplete="email"
                      maxLength={256}
                      value={email}
                      onChange={e => setEmail(e.target.value)}
                      placeholder="admin@company.example"
                      disabled={busy}
                    />
                  </FormField>
                  <div className="flex flex-wrap items-center justify-between gap-3">
                    <Button type="button" variant="outline" onClick={onBackToSignIn} disabled={busy}>
                      انصراف
                    </Button>
                    <Button type="submit" disabled={busy} className="fn-primary-cta">
                      {busy ? <Loader2 className="size-4 animate-spin" /> : <Mail className="size-4" />}
                      <span>دریافت کد یک‌بارمصرف ۱۰ دقیقه‌ای</span>
                    </Button>
                  </div>
                </form>
              ) : (
                <form className="space-y-4" onSubmit={submitEmailOtpComplete} noValidate>
                  <FormField id="otp-recovery-code" label="کد شش‌رقمی یک‌بارمصرف ایمیل" required>
                    <TextInput
                      dir="ltr"
                      inputMode="numeric"
                      autoComplete="one-time-code"
                      maxLength={6}
                      value={otpCode}
                      onChange={e => setOtpCode(e.target.value)}
                      placeholder="123456"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="otp-new-password" label="گذرواژه جدید" required>
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={newPassword}
                      onChange={e => setNewPassword(e.target.value)}
                      placeholder="حداقل ۱۴ نویسه"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="otp-confirm-password" label="تکرار گذرواژه جدید" required>
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={confirmPassword}
                      onChange={e => setConfirmPassword(e.target.value)}
                      placeholder="تکرار دقیق گذرواژه جدید"
                      disabled={busy}
                    />
                  </FormField>
                  <PasswordStrengthMeter assessment={passwordAssessment} />
                  <div className="flex flex-wrap items-center justify-between gap-3">
                    <Button type="button" variant="outline" onClick={() => setOtpRequested(false)} disabled={busy}>
                      تغییر ایمیل / ارسال مجدد
                    </Button>
                    <Button type="submit" disabled={busy || otpCode.trim().length < 6} className="fn-primary-cta">
                      تأیید کد و ذخیره گذرواژه جدید
                    </Button>
                  </div>
                </form>
              )}
            </CardContent>
          </Card>
        ) : null}

        {tab === 'owner-emergency' ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>بازیابی اضطراری مالک (بدون کلید ثابت یا Backdoor)</CardTitle>
              <CardDescription>
                ویژه حساب مالک / SuperAdmin با استفاده از کلید یک‌بارمصرف قابل‌ابطال صادرشده از داخل پنل یا دستور کنسول محلی سرور (<code dir="ltr">issue-owner-recovery</code>).
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4">
              {issuedEmergencyMfaCodes ? (
                <div className="space-y-4">
                  <div className="grid grid-cols-2 gap-2 rounded-xl border border-amber-200 bg-amber-50/70 p-4" dir="ltr">
                    {issuedEmergencyMfaCodes.map(code => (
                      <code key={code} className="rounded bg-white px-2.5 py-1.5 text-center font-mono text-xs font-semibold text-slate-900 ring-1 ring-amber-200">
                        {code}
                      </code>
                    ))}
                  </div>
                  <div className="flex justify-end">
                    <Button
                      type="button"
                      className="fn-primary-cta"
                      onClick={() => {
                        setIssuedEmergencyMfaCodes(null);
                        onPasswordResetSuccess('بازیابی اضطراری مالک تکمیل شد. اکنون با گذرواژه جدید و یکی از کدهای بازیابی MFA وارد شوید.');
                      }}
                    >
                      ذخیره کردم؛ انتقال به صفحه ورود
                    </Button>
                  </div>
                </div>
              ) : (
                <form className="space-y-4" onSubmit={submitOwnerEmergency} noValidate>
                  <FormField id="owner-emergency-identity" label="نام کاربری یا ایمیل مالک (SuperAdmin)" required>
                    <TextInput
                      dir="ltr"
                      autoComplete="username"
                      maxLength={256}
                      value={ownerIdentity}
                      onChange={e => setOwnerIdentity(e.target.value)}
                      placeholder="owner-admin"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField
                    id="owner-emergency-key"
                    label="کلید یک‌بارمصرف اضطراری مالک"
                    required
                    hint="فرمت کلید: OWNR-XXXX-XXXX-XXXX-XXXX-XXXX"
                  >
                    <TextInput
                      dir="ltr"
                      autoComplete="off"
                      maxLength={40}
                      value={emergencyKey}
                      onChange={e => setEmergencyKey(e.target.value)}
                      placeholder="OWNR-XXXX-XXXX-XXXX-XXXX-XXXX"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="owner-new-password" label="گذرواژه جدید" required>
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={newPassword}
                      onChange={e => setNewPassword(e.target.value)}
                      placeholder="حداقل ۱۴ نویسه"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="owner-confirm-password" label="تکرار گذرواژه جدید" required>
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={confirmPassword}
                      onChange={e => setConfirmPassword(e.target.value)}
                      placeholder="تکرار دقیق گذرواژه جدید"
                      disabled={busy}
                    />
                  </FormField>
                  <PasswordStrengthMeter assessment={passwordAssessment} />
                  <label className="flex items-start gap-2.5 rounded-xl border border-slate-200 bg-slate-50 p-3 text-xs leading-6 text-slate-700 cursor-pointer">
                    <input
                      type="checkbox"
                      className="mt-1"
                      checked={rotateMfaCodes}
                      onChange={e => setRotateMfaCodes(e.target.checked)}
                      disabled={busy}
                    />
                    <span>
                      در صورت فقدان هم‌زمان همه گوشی‌های Authenticator، یک مجموعه جدید از کدهای یک‌بارمصرف MFA صادر شود (بدون غیرفعال‌سازی MFA).
                    </span>
                  </label>
                  <div className="flex flex-wrap items-center justify-between gap-3">
                    <Button type="button" variant="outline" onClick={onBackToSignIn} disabled={busy}>
                      انصراف
                    </Button>
                    <Button type="submit" disabled={busy} className="fn-primary-cta">
                      اجرای بازیابی اضطراری مالک
                    </Button>
                  </div>
                </form>
              )}
            </CardContent>
          </Card>
        ) : null}

        {tab === 'reset-confirm' && resetContext ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>ثبت گذرواژهٔ جدید برای حساب مدیر</CardTitle>
              <CardDescription>
                پس از ثبت موفق، این پیوند یک‌بارمصرف غیرفعال شده و کلیه نشست‌های قبلی باطل می‌شوند.
              </CardDescription>
            </CardHeader>
            <CardContent>
              <form className="space-y-4" onSubmit={submitPasswordResetConfirm} noValidate>
                <FormField id="reset-new-password" label="گذرواژه جدید" required>
                  <PasswordInput
                    autoComplete="new-password"
                    maxLength={1024}
                    value={newPassword}
                    onChange={e => setNewPassword(e.target.value)}
                    placeholder="حداقل ۱۴ نویسه"
                    disabled={busy}
                  />
                </FormField>

                <FormField id="reset-confirm-password" label="تکرار گذرواژه جدید" required>
                  <PasswordInput
                    autoComplete="new-password"
                    maxLength={1024}
                    value={confirmPassword}
                    onChange={e => setConfirmPassword(e.target.value)}
                    placeholder="تکرار دقیق گذرواژه جدید"
                    disabled={busy}
                  />
                </FormField>

                <PasswordStrengthMeter assessment={passwordAssessment} />

                <div className="flex flex-wrap items-center justify-between gap-3 pt-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={onBackToSignIn}
                    disabled={busy}
                  >
                    انصراف و بازگشت
                  </Button>
                  <Button
                    type="submit"
                    size="lg"
                    disabled={busy}
                    className="fn-primary-cta min-w-52"
                  >
                    {busy ? (
                      <>
                        <Loader2 className="size-4 animate-spin" />
                        <span>در حال ذخیره امن…</span>
                      </>
                    ) : (
                      <>
                        <span>ذخیره گذرواژه جدید</span>
                        <ArrowLeft className="size-4 text-[#e5b962]" />
                      </>
                    )}
                  </Button>
                </div>
              </form>
            </CardContent>
          </Card>
        ) : null}
      </div>
    </VendorAuthShell>
  );
}

export default VendorAccountRecovery;
