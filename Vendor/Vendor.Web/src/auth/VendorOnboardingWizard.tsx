import * as React from 'react';
import {
  ArrowLeft,
  ArrowRight,
  Check,
  CheckCircle2,
  Copy,
  Download,
  KeyRound,
  Loader2,
  Lock,
  Mail,
  ShieldCheck,
  UserCheck,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import {
  CheckboxField,
  FormField,
  InlineAlert,
  PasswordInput,
  PasswordStrengthMeter,
  ProvisioningStageList,
  TextInput,
  WizardStepper,
  type ProvisioningStageView,
} from '@/components/ui/form-primitives';
import { TotpQrCode } from '@/components/ui/totp-qr-code';
import { FaranoBrandMark } from '@/components/brand/FaranoBrandMark';
import {
  evaluatePasswordClient,
  normalizeAsciiDigits,
  suggestUserNameFromIdentity,
  toPersianDigits,
  validateUserNameClient,
} from '@/lib/persian';
import { VendorAuthShell } from './VendorAuthShell';

export type BootstrapStatusDto = {
  requiresBootstrap: boolean;
  canBootstrap: boolean;
  requiresOperatorSecret: boolean;
  deploymentPosture: string;
  emailProviderConfigured: boolean;
};

export type AuthenticatedVendorAdmin = {
  userName?: string | null;
  fullName?: string | null;
  email?: string | null;
  totpEnabled?: boolean;
  passkeyCount?: number;
  recoveryCodesLeft?: number;
  mustChangePassword?: boolean;
  permissions?: string[];
};

type AccountSetupApiResponse = {
  userName: string;
  fullName: string;
  email: string;
  sharedKey: string;
  authenticatorUri: string;
  recoveryCodes: string[];
  emailVerificationSupported: boolean;
};

type CompleteBootstrapApiResponse = {
  completed: boolean;
  authenticated: boolean;
  userName: string;
  fullName: string;
  email: string;
  recoveryCodesRemaining: number;
  stages: Array<{ key: string; status: string; completedAtUtc: string }>;
};

const WIZARD_STEPS = [
  { step: 1, title: 'اطلاعات مدیر مرکزی', subtitle: 'هویت و گذرواژه قوی' },
  { step: 2, title: 'امنیت و MFA', subtitle: 'TOTP و کدهای بازیابی' },
  { step: 3, title: 'ایجاد و ممیزی', subtitle: 'نهایی‌سازی در سرور' },
  { step: 4, title: 'پایان موفق', subtitle: 'ورود به مرکز کنترل' },
] as const;

const INITIAL_STAGES: ProvisioningStageView[] = [
  {
    key: 'validate_input',
    title: 'اعتبارسنجی نهایی اطلاعات و سیاست امنیتی',
    detail: 'بررسی یکتایی حساب، امضای نشست راه‌اندازی و قفل تراکنشی SQL Server',
    status: 'pending',
  },
  {
    key: 'create_admin',
    title: 'ایجاد مدیر مرکزی و تخصیص نقش Vendor.SuperAdmin',
    detail: 'تخصیص کاتالوگ کامل مجوزهای مدیریتی سامانه مرکزی فروشنده',
    status: 'pending',
  },
  {
    key: 'register_security',
    title: 'ثبت احراز هویت دومرحله‌ای و کدهای بازیابی هش‌شده',
    detail: 'فعال‌سازی TOTP تأییدشده و ذخیرهٔ SHA-256 کدهای یک‌بارمصرف',
    status: 'pending',
  },
  {
    key: 'finalize_bootstrap',
    title: 'نهایی‌سازی راه‌اندازی اولیه و صدور نشست امن',
    detail: 'بستن دائمی مسیر Bootstrap، ثبت زنجیره ممیزی و ایجاد کوکی نشست MFA',
    status: 'pending',
  },
];

async function parseErrorMessage(response: Response, fallback: string): Promise<string> {
  if (response.status === 429) {
    return 'تعداد درخواست‌ها بیش از حد مجاز است؛ کمی صبر کنید و دوباره تلاش کنید.';
  }
  try {
    const body = (await response.json()) as { error?: string; message?: string };
    return body.error ?? body.message ?? fallback;
  } catch {
    return fallback;
  }
}

export function VendorOnboardingWizard({
  status,
  fetchCsrfToken,
  onCompleted,
  onSwitchToSignIn,
}: {
  status: BootstrapStatusDto;
  fetchCsrfToken: () => Promise<string>;
  onCompleted: (admin: AuthenticatedVendorAdmin) => void;
  onSwitchToSignIn: () => void;
}) {
  const [step, setStep] = React.useState<0 | 1 | 2 | 3 | 4>(0);
  const [fullName, setFullName] = React.useState('');
  const [email, setEmail] = React.useState('');
  const [userName, setUserName] = React.useState('');
  const [userNameTouched, setUserNameTouched] = React.useState(false);
  const [operatorSecret, setOperatorSecret] = React.useState('');
  const [password, setPassword] = React.useState('');
  const [confirmPassword, setConfirmPassword] = React.useState('');

  const [userNameCheckState, setUserNameCheckState] = React.useState<
    'idle' | 'checking' | 'available' | 'unavailable' | 'invalid'
  >('idle');
  const [userNameHintMessage, setUserNameHintMessage] = React.useState('');

  const [setupData, setSetupData] = React.useState<AccountSetupApiResponse | null>(null);
  const [totpCode, setTotpCode] = React.useState('');
  const [recoverySavedConfirmed, setRecoverySavedConfirmed] = React.useState(false);
  const [copiedCodes, setCopiedCodes] = React.useState(false);

  const [stages, setStages] = React.useState<ProvisioningStageView[]>(INITIAL_STAGES);
  const [finalAdmin, setFinalAdmin] = React.useState<AuthenticatedVendorAdmin | null>(null);
  const [finalSummary, setFinalSummary] = React.useState<CompleteBootstrapApiResponse | null>(null);

  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState('');
  const [submittedStep1, setSubmittedStep1] = React.useState(false);

  // Auto-suggest username from email/fullName until the admin manually edits the username input.
  React.useEffect(() => {
    if (userNameTouched) return;
    const suggestion = suggestUserNameFromIdentity(fullName, email);
    if (suggestion) {
      setUserName(suggestion);
    }
  }, [fullName, email, userNameTouched]);

  // Debounced live username validity + server availability check during Step 1.
  React.useEffect(() => {
    if (step !== 1) return undefined;
    const trimmed = userName.trim();
    if (!trimmed) {
      setUserNameCheckState('idle');
      setUserNameHintMessage('');
      return undefined;
    }

    const clientCheck = validateUserNameClient(trimmed);
    if (!clientCheck.valid) {
      setUserNameCheckState('invalid');
      setUserNameHintMessage(clientCheck.message ?? 'نام کاربری معتبر نیست.');
      return undefined;
    }

    let cancelled = false;
    setUserNameCheckState('checking');
    setUserNameHintMessage('در حال بررسی در دسترس بودن نام کاربری…');

    const timer = window.setTimeout(async () => {
      try {
        const csrf = await fetchCsrfToken();
        const res = await fetch('/api/bootstrap/check-username', {
          method: 'POST',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: {
            'Content-Type': 'application/json',
            'X-CSRF-TOKEN': csrf,
          },
          body: JSON.stringify({
            userName: trimmed,
            fullName: fullName.trim(),
            email: email.trim(),
          }),
        });
        if (cancelled) return;
        if (!res.ok) {
          setUserNameCheckState('idle');
          setUserNameHintMessage('');
          return;
        }
        const payload = (await res.json()) as {
          valid: boolean;
          available: boolean;
          reasonCode?: string | null;
        };
        if (!payload.valid) {
          setUserNameCheckState('invalid');
          setUserNameHintMessage('قالب نام کاربری مجاز نیست یا رزروشده است.');
        } else if (payload.available) {
          setUserNameCheckState('available');
          setUserNameHintMessage('نام کاربری معتبر و قابل ثبت است.');
        } else {
          setUserNameCheckState('unavailable');
          setUserNameHintMessage('این نام کاربری قبلاً رزرو شده است.');
        }
      } catch {
        if (!cancelled) {
          setUserNameCheckState('idle');
          setUserNameHintMessage('');
        }
      }
    }, 320);

    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [step, userName, fullName, email, fetchCsrfToken]);

  const passwordAssessment = React.useMemo(
    () => evaluatePasswordClient(password, userName, email),
    [password, userName, email],
  );

  const fullNameError =
    submittedStep1 && fullName.trim().length < 2
      ? 'نام و نام خانوادگی مدیر مرکزی را وارد کنید (حداقل ۲ نویسه).'
      : null;

  const emailError =
    submittedStep1 && !/^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(email.trim())
      ? 'یک نشانی ایمیل سازمانی معتبر وارد کنید.'
      : null;

  const userNameValidation = validateUserNameClient(userName);
  const userNameError =
    submittedStep1 && !userNameValidation.valid
      ? userNameValidation.message ?? 'نام کاربری معتبر نیست.'
      : userNameCheckState === 'unavailable'
        ? 'این نام کاربری قابل استفاده نیست؛ گزینهٔ دیگری انتخاب کنید.'
        : null;

  const passwordError =
    submittedStep1 && !passwordAssessment.isValid
      ? 'گذرواژه انتخابی همهٔ الزامات امنیتی مدیر مرکزی را برآورده نمی‌کند.'
      : null;

  const confirmPasswordError =
    (submittedStep1 || confirmPassword.length > 0) && password !== confirmPassword
      ? 'تکرار گذرواژه با گذرواژه واردشده یکسان نیست.'
      : null;

  const operatorSecretError =
    submittedStep1 && status.requiresOperatorSecret && operatorSecret.trim().length < 32
      ? 'راز راه‌اندازی سرور (حداقل ۳۲ بایت) الزامی است.'
      : null;

  async function submitStep1(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setSubmittedStep1(true);
    setError('');

    if (
      fullName.trim().length < 2 ||
      !/^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/.test(email.trim()) ||
      !userNameValidation.valid ||
      userNameCheckState === 'unavailable' ||
      !passwordAssessment.isValid ||
      password !== confirmPassword ||
      (status.requiresOperatorSecret && operatorSecret.trim().length < 32)
    ) {
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch('/api/bootstrap/account', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          fullName: fullName.trim(),
          userName: userNameValidation.normalized,
          email: email.trim(),
          password,
          confirmPassword,
          operatorSecret: status.requiresOperatorSecret ? operatorSecret : null,
        }),
      });

      if (!response.ok) {
        throw new Error(await parseErrorMessage(response, 'ثبت اولیه اطلاعات حساب انجام نشد.'));
      }

      const data = (await response.json()) as AccountSetupApiResponse;
      setSetupData(data);
      setTotpCode('');
      setRecoverySavedConfirmed(false);
      setStep(2);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'ارتباط با سرور برقرار نشد.');
    } finally {
      setBusy(false);
    }
  }

  const runRealServerFinalization = React.useCallback(async () => {
    setBusy(true);
    setError('');
    setStages(prev =>
      prev.map((item, idx) => ({
        ...item,
        status: idx === 0 ? 'running' : 'pending',
      })),
    );

    try {
      const csrf = await fetchCsrfToken();
      const completeResponse = await fetch('/api/bootstrap/complete', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({}),
      });

      if (!completeResponse.ok) {
        throw new Error(
          await parseErrorMessage(
            completeResponse,
            'نهایی‌سازی تراکنشی حساب مدیر مرکزی انجام نشد.',
          ),
        );
      }

      const completePayload = (await completeResponse.json()) as CompleteBootstrapApiResponse;
      const completedKeys = new Set(
        completePayload.stages
          .filter(stage => stage.status === 'completed')
          .map(stage => stage.key),
      );

      setStages(prev =>
        prev.map(stage => ({
          ...stage,
          status: completedKeys.has(stage.key) ? 'completed' : stage.status,
        })),
      );

      const meResponse = await fetch('/api/auth/me', {
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!meResponse.ok) {
        throw new Error('حساب ایجاد شد اما بازیابی نشست احراز هویت‌شده ناموفق بود.');
      }

      const meAdmin = (await meResponse.json()) as AuthenticatedVendorAdmin;
      setFinalSummary(completePayload);
      setFinalAdmin(meAdmin);
      // Clear transient secrets from memory as soon as provisioning completes.
      setPassword('');
      setConfirmPassword('');
      setOperatorSecret('');
      setSetupData(null);
      setStep(4);
    } catch (err) {
      setStages(prev =>
        prev.map(stage =>
          stage.status === 'running' ? { ...stage, status: 'failed' } : stage,
        ),
      );
      setError(
        err instanceof Error
          ? err.message
          : 'نهایی‌سازی راه‌اندازی با خطا متوقف شد و تغییرات بازگردانی شدند.',
      );
    } finally {
      setBusy(false);
    }
  }, [fetchCsrfToken]);

  async function submitStep2(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !setupData) return;
    setError('');

    const normalizedTotp = normalizeAsciiDigits(totpCode).replace(/\D/g, '');
    if (normalizedTotp.length !== 6) {
      setError('کد شش‌رقمی برنامه احراز هویت را وارد کنید.');
      return;
    }
    if (!recoverySavedConfirmed) {
      setError('لطفاً ابتدا ذخیره‌سازی امن کدهای بازیابی یک‌بارمصرف را تأیید کنید.');
      return;
    }

    setBusy(true);
    try {
      const csrf = await fetchCsrfToken();
      const verifyResponse = await fetch('/api/bootstrap/verify-mfa', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': csrf,
        },
        body: JSON.stringify({
          code: normalizedTotp,
          recoveryCodesSaved: true,
        }),
      });

      if (!verifyResponse.ok) {
        throw new Error(
          await parseErrorMessage(
            verifyResponse,
            'کد تأیید دومرحله‌ای پذیرفته نشد؛ کد فعلی برنامه Authenticator را بررسی کنید.',
          ),
        );
      }

      setStep(3);
      await runRealServerFinalization();
    } catch (err) {
      setBusy(false);
      setError(err instanceof Error ? err.message : 'تأیید احراز هویت دومرحله‌ای انجام نشد.');
    }
  }

  async function copyRecoveryCodes() {
    if (!setupData) return;
    try {
      await navigator.clipboard.writeText(setupData.recoveryCodes.join('\n'));
      setCopiedCodes(true);
      window.setTimeout(() => setCopiedCodes(false), 2200);
    } catch {
      setCopiedCodes(false);
    }
  }

  function downloadRecoveryCodes() {
    if (!setupData) return;
    const content = [
      'FARANOU VENDOR CONTROL PLANE — MFA RECOVERY CODES',
      `Account: ${setupData.userName} (${setupData.email})`,
      'Keep these single-use codes in an encrypted password vault or offline safe.',
      'Each code works once and is stored only as a cryptographic SHA-256 hash on the server.',
      '',
      ...setupData.recoveryCodes.map((code, index) => `${index + 1}. ${code}`),
      '',
    ].join('\r\n');
    const blob = new Blob([content], { type: 'text/plain;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = `faranou-vendor-recovery-codes-${setupData.userName}.txt`;
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    URL.revokeObjectURL(url);
  }

  if (step === 0) {
    return (
      <VendorAuthShell
        eyebrow="گام آغازین استقرار سامانه فروشنده"
        title="به فرانو خوش آمدید"
        subtitle="برای شروع مدیریت سامانه، حساب مدیر مرکزی خود را ایجاد کنید."
        brandBadge="راه‌اندازی امن و بدون نیاز به خط فرمان"
        brandTitle={
          <>
            آغاز رسمی
            <br />
            <em>مرکز کنترل فرانو.</em>
          </>
        }
        wideForm
        footerNote={
          <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-500">
            <span>اگر مدیر مرکزی در گره دیگری ایجاد شده است:</span>
            <button type="button" className="fn-link-btn" onClick={onSwitchToSignIn}>
              رفتن به صفحهٔ ورود مدیران
            </button>
          </div>
        }
      >
        <Card className="fn-surface-card">
          <CardHeader className="border-b border-slate-100 pb-4">
            <div className="flex items-center gap-3">
              <FaranoBrandMark size="sm" className="border-slate-200" />
              <div className="min-w-0">
                <CardTitle className="text-base font-extrabold text-slate-900">
                  آماده‌سازی اولیه حساب مدیر ارشد مرکزی
                </CardTitle>
                <CardDescription className="text-xs leading-6 text-slate-600">
                  هنوز هیچ مدیر فعالی در پایگاه‌داده ثبت نشده است. این فرآیند فقط یک‌بار اجرا می‌شود و بلافاصله پس از تکمیل، به صورت خودکار و دائمی بسته خواهد شد.
                </CardDescription>
              </div>
            </div>
          </CardHeader>

          <CardContent className="space-y-4 pt-5">
            {!status.canBootstrap ? (
              <InlineAlert
                variant="warning"
                title="نیازمند تنظیم راز اپراتوری محیط عملیاتی"
              >
                <p>
                  برای جلوگیری از ثبت‌نام غیرمجاز در محیط‌های شبکه‌ای یا Production (مطابق سیاست امنیتی D-047)، پیش از اجرای راه‌اندازی گرافیکی متغیر محیطی{' '}
                  <code dir="ltr" className="rounded bg-amber-100/80 px-1.5 py-0.5 font-mono text-[11px]">
                    FARANO_VENDOR_Bootstrap__Secret
                  </code>{' '}
                  را با یک مقدار تصادفی حداقل ۳۲ بایتی در پیکربندی سرویس تنظیم و سرویس را بازراه‌اندازی کنید.
                </p>
              </InlineAlert>
            ) : null}

            <div className="grid gap-3 sm:grid-cols-3">
              <div className="fn-feature-tile">
                <UserCheck className="size-4 text-[#163554]" aria-hidden="true" />
                <strong>۱. هویت اختصاصی</strong>
                <p>تعریف نام کاربری، ایمیل سازمانی و گذرواژهٔ حداقل ۱۴ نویسه‌ای بدون رمز پیش‌فرض</p>
              </div>
              <div className="fn-feature-tile">
                <KeyRound className="size-4 text-[#163554]" aria-hidden="true" />
                <strong>۲. امنیت دومرحله‌ای</strong>
                <p>اتصال برنامه Authenticator با QR محلی و دریافت ۸ کد بازیابی یک‌بارمصرف</p>
              </div>
              <div className="fn-feature-tile">
                <ShieldCheck className="size-4 text-[#163554]" aria-hidden="true" />
                <strong>۳. ثبت تراکنشی و ممیزی</strong>
                <p>اعطای نقش SuperAdmin با قفل اتمیک دیتابیس و ثبت در زنجیرهٔ هش ممیزی</p>
              </div>
            </div>

            <Button
              type="button"
              size="lg"
              disabled={!status.canBootstrap}
              onClick={() => setStep(1)}
              className="fn-primary-cta w-full"
            >
              <span>راه‌اندازی اولیه فرانو</span>
              <ArrowLeft className="size-4 text-[#e5b962]" aria-hidden="true" />
            </Button>
          </CardContent>
        </Card>
      </VendorAuthShell>
    );
  }

  return (
    <VendorAuthShell
      eyebrow={`راه‌اندازی اولیه فرانو · گام ${toPersianDigits(step)} از ۴`}
      title={
        step === 1
          ? 'تعریف حساب مدیر مرکزی'
          : step === 2
            ? 'تنظیم احراز هویت دومرحله‌ای (MFA)'
            : step === 3
              ? 'نهایی‌سازی حساب در سرور مرکزی'
              : 'حساب مدیر مرکزی آمادهٔ بهره‌برداری است'
      }
      subtitle={
        step === 1
          ? 'مشخصات هویتی و گذرواژهٔ اختصاصی خود را تعیین کنید.'
          : step === 2
            ? 'برنامهٔ احراز هویت را متصل کرده و کدهای بازیابی اضطراری را در مکان امن ذخیره نمایید.'
            : step === 3
              ? 'مراحل ایجاد حساب، ثبت تنظیمات امنیتی و قفل دائمی Bootstrap در حال اجرا روی سرور است.'
              : 'نشست امن چندعاملی شما برقرار شد؛ اکنون می‌توانید وارد مرکز کنترل فرانو شوید.'
      }
      wideForm
    >
      <div className="space-y-4">
        <WizardStepper steps={WIZARD_STEPS} currentStep={step} />

        {error ? (
          <InlineAlert variant="error" title="خطا در فرآیند راه‌اندازی">
            {error}
          </InlineAlert>
        ) : null}

        {step === 1 ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>اطلاعات پایه و اعتبارنامهٔ ورود</CardTitle>
              <CardDescription>
                نام کاربری به صورت هوشمند از ایمیل پیشنهاد می‌شود و در هر زمان قابل ویرایش است.
              </CardDescription>
            </CardHeader>
            <CardContent>
              <form className="space-y-4" onSubmit={submitStep1} noValidate>
                {status.requiresOperatorSecret ? (
                  <FormField
                    id="bootstrap-operator-secret"
                    label="راز راه‌اندازی اپراتور سرور"
                    required
                    error={operatorSecretError}
                    hint="مقدار متغیر FARANO_VENDOR_Bootstrap__Secret که توسط تیم زیرساخت روی سرور تنظیم شده است."
                  >
                    <PasswordInput
                      autoComplete="off"
                      value={operatorSecret}
                      onChange={e => setOperatorSecret(e.target.value)}
                      placeholder="حداقل ۳۲ بایت راز یک‌بارمصرف استقرار"
                      disabled={busy}
                    />
                  </FormField>
                ) : null}

                <div className="grid gap-4 sm:grid-cols-2">
                  <FormField
                    id="bootstrap-fullname"
                    label="نام و نام خانوادگی"
                    required
                    error={fullNameError}
                  >
                    <TextInput
                      dir="rtl"
                      autoComplete="name"
                      maxLength={120}
                      value={fullName}
                      onChange={e => setFullName(e.target.value)}
                      placeholder="مثال: علی احمدی"
                      disabled={busy}
                    />
                  </FormField>

                  <FormField
                    id="bootstrap-email"
                    label="نشانی ایمیل سازمانی"
                    required
                    error={emailError}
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
                </div>

                <FormField
                  id="bootstrap-username"
                  label="نام کاربری مدیر مرکزی"
                  required
                  error={userNameError}
                  hint={
                    userNameHintMessage ||
                    'حروف انگلیسی، ارقام و نقطه یا خط تیره مجاز است (۳ تا ۶۴ نویسه).'
                  }
                  badge={
                    userNameCheckState === 'checking' ? (
                      <span className="inline-flex items-center gap-1 text-[11px] text-slate-500">
                        <Loader2 className="size-3 animate-spin" />
                        در حال بررسی…
                      </span>
                    ) : userNameCheckState === 'available' ? (
                      <span className="inline-flex items-center gap-1 text-[11px] font-semibold text-[#146c43]">
                        <Check className="size-3" />
                        آزاد و معتبر
                      </span>
                    ) : null
                  }
                >
                  <TextInput
                    dir="ltr"
                    autoComplete="username"
                    maxLength={64}
                    value={userName}
                    onChange={e => {
                      setUserNameTouched(true);
                      setUserName(e.target.value);
                    }}
                    placeholder="central.admin"
                    disabled={busy}
                  />
                </FormField>

                <div className="grid gap-4 sm:grid-cols-2">
                  <FormField
                    id="bootstrap-password"
                    label="گذرواژهٔ مدیر مرکزی"
                    required
                    error={passwordError}
                  >
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={password}
                      onChange={e => setPassword(e.target.value)}
                      placeholder="حداقل ۱۴ نویسه"
                      disabled={busy}
                    />
                  </FormField>

                  <FormField
                    id="bootstrap-confirm-password"
                    label="تکرار گذرواژه"
                    required
                    error={confirmPasswordError}
                  >
                    <PasswordInput
                      autoComplete="new-password"
                      maxLength={1024}
                      value={confirmPassword}
                      onChange={e => setConfirmPassword(e.target.value)}
                      placeholder="تکرار دقیق گذرواژه"
                      disabled={busy}
                      toggleLabelShow="نمایش تکرار رمز عبور"
                      toggleLabelHide="پنهان کردن تکرار رمز عبور"
                    />
                  </FormField>
                </div>

                <PasswordStrengthMeter assessment={passwordAssessment} />

                <div className="flex flex-wrap items-center justify-between gap-3 pt-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => {
                      setError('');
                      setStep(0);
                    }}
                    disabled={busy}
                  >
                    <ArrowRight className="size-4" />
                    <span>بازگشت</span>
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
                        <span>در حال ثبت امن…</span>
                      </>
                    ) : (
                      <>
                        <span>ذخیره و تنظیم MFA</span>
                        <ArrowLeft className="size-4 text-[#e5b962]" />
                      </>
                    )}
                  </Button>
                </div>
              </form>
            </CardContent>
          </Card>
        ) : null}

        {step === 2 && setupData ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>فعال‌سازی احراز هویت دومرحله‌ای (TOTP) و کدهای بازیابی</CardTitle>
              <CardDescription>
                ورود به مرکز کنترل فروشنده بدون عامل دوم امکان‌پذیر نیست. در صورت تعویض یا مفقودی گوشی، کدهای بازیابی تنها راه ورود مستقیم شما هستند.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-5">
              <TotpQrCode
                authenticatorUri={setupData.authenticatorUri}
                sharedKey={setupData.sharedKey}
                accountLabel={`${setupData.userName} · ${setupData.email}`}
              />

              <div className="fn-recovery-vault">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <strong className="block text-xs font-extrabold text-slate-900">
                      کدهای بازیابی یک‌بارمصرف (۸ کد اختصاصی)
                    </strong>
                    <span className="text-[11px] text-slate-600">
                      هر کد فقط یک‌بار قابل استفاده است و روی سرور صرفاً به صورت هش SHA-256 ذخیره می‌شود.
                    </span>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      onClick={copyRecoveryCodes}
                    >
                      {copiedCodes ? (
                        <Check className="size-3.5 text-[#146c43]" />
                      ) : (
                        <Copy className="size-3.5" />
                      )}
                      <span>{copiedCodes ? 'کپی شد' : 'کپی همه'}</span>
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      onClick={downloadRecoveryCodes}
                    >
                      <Download className="size-3.5" />
                      <span>دانلود فایل متنی</span>
                    </Button>
                  </div>
                </div>

                <div className="fn-recovery-grid" dir="ltr">
                  {setupData.recoveryCodes.map(code => (
                    <code key={code} className="fn-recovery-chip">
                      {code}
                    </code>
                  ))}
                </div>
              </div>

              <InlineAlert
                variant="info"
                title={
                  setupData.emailVerificationSupported
                    ? 'کانال ایمیل سازمانی فعال است'
                    : 'یادداشت وضعیت کانال ایمیل در این محیط'
                }
              >
                {setupData.emailVerificationSupported ? (
                  <span>
                    سرویس ارسال ایمیل پیکربندی شده و برای اعلان‌های امنیتی و بازیابی رمز عبور در دسترس است.
                  </span>
                ) : (
                  <span>
                    سرویس ارسال ایمیل (SMTP) هنوز در این سرور پیکربندی نشده است؛ بنابراین احراز هویت TOTP آفلاین و کدهای بازیابی بالا مرجع اصلی امنیت حساب شما هستند.
                  </span>
                )}
              </InlineAlert>

              <form className="space-y-4" onSubmit={submitStep2} noValidate>
                <CheckboxField
                  id="confirm-recovery-saved"
                  checked={recoverySavedConfirmed}
                  onCheckedChange={setRecoverySavedConfirmed}
                  disabled={busy}
                  label="کدهای بازیابی یک‌بارمصرف را در گاوصندوق رمز یا محل امن خارج از این مرورگر ذخیره کرده‌ام."
                  description="پس از پایان این مرحله، کدهای خام دیگر هرگز نمایش داده نخواهند شد."
                />

                <FormField
                  id="bootstrap-totp-code"
                  label="کد شش‌رقمی برنامه احراز هویت"
                  required
                  hint="کد ۶ رقمی فعلی نمایش‌داده‌شده در برنامه Authenticator را وارد کنید (ارقام فارسی و انگلیسی هر دو پذیرفته می‌شوند)."
                >
                  <TextInput
                    dir="ltr"
                    inputMode="numeric"
                    autoComplete="one-time-code"
                    maxLength={6}
                    value={totpCode}
                    onChange={e =>
                      setTotpCode(normalizeAsciiDigits(e.target.value).replace(/\D/g, '').slice(0, 6))
                    }
                    placeholder="123456"
                    className="text-center font-mono text-base tracking-[0.3em]"
                    disabled={busy}
                  />
                </FormField>

                <div className="flex flex-wrap items-center justify-between gap-3 pt-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => {
                      setError('');
                      setStep(1);
                    }}
                    disabled={busy}
                  >
                    <ArrowRight className="size-4" />
                    <span>اصلاح مشخصات حساب</span>
                  </Button>

                  <Button
                    type="submit"
                    size="lg"
                    disabled={busy}
                    className="fn-primary-cta min-w-56"
                  >
                    {busy ? (
                      <>
                        <Loader2 className="size-4 animate-spin" />
                        <span>در حال تأیید و نهایی‌سازی…</span>
                      </>
                    ) : (
                      <>
                        <span>تأیید MFA و ایجاد نهایی حساب</span>
                        <ArrowLeft className="size-4 text-[#e5b962]" />
                      </>
                    )}
                  </Button>
                </div>
              </form>
            </CardContent>
          </Card>
        ) : null}

        {step === 3 ? (
          <Card className="fn-surface-card">
            <CardHeader>
              <CardTitle>وضعیت اجرای عملیات راه‌اندازی در سرور</CardTitle>
              <CardDescription>
                گزارش زیر مستقیماً وضعیت واقعی تراکنش پایگاه‌داده و سرویس Bootstrap را نمایش می‌دهد.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4">
              <ProvisioningStageList stages={stages} />

              {!busy && error ? (
                <div className="flex flex-wrap justify-end gap-2 pt-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => {
                      setError('');
                      setStep(1);
                    }}
                  >
                    بازگشت به مرحله اول
                  </Button>
                  <Button
                    type="button"
                    onClick={() => void runRealServerFinalization()}
                    className="fn-primary-cta"
                  >
                    تلاش مجدد نهایی‌سازی
                  </Button>
                </div>
              ) : null}
            </CardContent>
          </Card>
        ) : null}

        {step === 4 ? (
          <Card className="fn-surface-card">
            <CardHeader className="border-b border-slate-100 pb-4">
              <div className="flex items-center gap-3">
                <span className="grid size-11 shrink-0 place-items-center rounded-xl bg-emerald-50 text-[#146c43] ring-1 ring-emerald-200">
                  <CheckCircle2 className="size-6" />
                </span>
                <div className="min-w-0">
                  <CardTitle className="text-base font-extrabold text-slate-900">
                    راه‌اندازی اولیه فرانو با موفقیت تکمیل شد
                  </CardTitle>
                  <CardDescription className="text-xs leading-6 text-slate-600">
                    حساب مدیر مرکزی فعال شد، رویدادهای امنیتی در دفتر ممیزی ثبت گردید و نشست احراز هویت‌شدهٔ شما برقرار است.
                  </CardDescription>
                </div>
              </div>
            </CardHeader>
            <CardContent className="space-y-5 pt-5">
              <dl className="fn-summary-list">
                <div className="fn-summary-row">
                  <dt>نام مدیر مرکزی</dt>
                  <dd>{finalSummary?.fullName || finalAdmin?.fullName || fullName}</dd>
                </div>
                <div className="fn-summary-row">
                  <dt>نام کاربری ثبت‌شده</dt>
                  <dd dir="ltr" className="font-mono font-bold text-[#163554]">
                    {finalSummary?.userName || finalAdmin?.userName}
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>ایمیل سازمانی</dt>
                  <dd dir="ltr" className="font-mono">
                    {finalSummary?.email || finalAdmin?.email}
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>نقش و سطح دسترسی</dt>
                  <dd>
                    <span className="inline-flex items-center gap-1.5 rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-bold text-slate-800">
                      <Lock className="size-3 text-[#163554]" />
                      مدیر ارشد مرکزی (Vendor.SuperAdmin)
                    </span>
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>وضعیت امنیتی حساب</dt>
                  <dd className="text-[#146c43] font-bold">
                    TOTP فعال · {toPersianDigits(finalSummary?.recoveryCodesRemaining ?? 8)} کد بازیابی آماده
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>مسیر راه‌اندازی اولیه</dt>
                  <dd className="inline-flex items-center gap-1.5 text-slate-700">
                    <Mail className="size-3.5 text-slate-400" />
                    به‌صورت دائمی مسدود و در زنجیره ممیزی ثبت شد
                  </dd>
                </div>
              </dl>

              <Button
                type="button"
                size="lg"
                onClick={() => {
                  if (finalAdmin) {
                    onCompleted(finalAdmin);
                  }
                }}
                className="fn-primary-cta w-full"
              >
                <span>ورود به مرکز کنترل فرانو</span>
                <ArrowLeft className="size-4 text-[#e5b962]" />
              </Button>
            </CardContent>
          </Card>
        ) : null}
      </div>
    </VendorAuthShell>
  );
}

export default VendorOnboardingWizard;
