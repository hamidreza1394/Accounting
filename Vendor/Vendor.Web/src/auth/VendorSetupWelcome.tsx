import { ArrowLeft, Info, KeyRound, ShieldCheck, UserRound } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { InlineAlert } from '@/components/ui/form-primitives';
import { SetupHeroIllustration } from '@/components/brand/SetupIllustrations';
import { VendorBrandLayout } from '@/components/brand/VendorBrandLayout';
import { toPersianDigits } from '@/lib/persian';

/**
 * First-run welcome screen of the vendor control plane (wizard step 0).
 * Presentation only: the parent wizard owns state, validation and every API call.
 * Every capability listed here exists in the control plane today; nothing is decorative-only.
 */

const SETUP_STEPS = [
  {
    step: 1,
    icon: UserRound,
    title: 'مشخصات مدیر مرکزی',
    description: 'نام، ایمیل سازمانی، نام کاربری و گذرواژهٔ حداقل ۱۴ نویسه‌ای؛ بدون رمز پیش‌فرض.',
  },
  {
    step: 2,
    icon: KeyRound,
    title: 'امنیت و احراز دومرحله‌ای',
    description: 'اتصال برنامهٔ Authenticator با QR محلی و دریافت ۸ کد بازیابی یک‌بارمصرف.',
  },
  {
    step: 3,
    icon: ShieldCheck,
    title: 'ثبت نهایی و ممیزی',
    description: 'اعطای نقش SuperAdmin با قفل تراکنشی و ثبت در زنجیرهٔ هش ممیزی.',
  },
] as const;

export function VendorSetupWelcome({
  canBootstrap,
  onStart,
  onSwitchToSignIn,
}: {
  canBootstrap: boolean;
  onStart: () => void;
  onSwitchToSignIn: () => void;
}) {
  return (
    <VendorBrandLayout stageClassName="fn-welcome-stage">
      <div className="fn-welcome-stage-inner">
        <SetupHeroIllustration />

        <header className="fn-welcome-heading">
          <h1>
            به <span className="fn-welcome-accent">فرانو</span> خوش آمدید
          </h1>
          <p>برای شروع مدیریت سامانه، حساب مدیر مرکزی خود را ایجاد کنید.</p>
        </header>

        <div className="fn-welcome-card">
          <div className="fn-welcome-card-head">
            <div className="fn-welcome-card-title">
              <h2>آماده‌سازی حساب مدیر ارشد مرکزی</h2>
              <p>
                هنوز هیچ مدیر فعالی ثبت نشده است. این فرایند فقط یک‌بار اجرا می‌شود و پس از تکمیل،
                به‌صورت خودکار و دائمی بسته می‌شود.
              </p>
            </div>

            <ol className="fn-welcome-progress" aria-label="مراحل راه‌اندازی">
              {SETUP_STEPS.map(({ step, title }) => (
                <li
                  key={step}
                  className={step === 1 ? 'is-next' : undefined}
                  aria-current={step === 1 ? 'step' : undefined}
                >
                  <span className="fn-welcome-progress-dot">{toPersianDigits(step)}</span>
                  <span className="sr-only">{title}</span>
                </li>
              ))}
            </ol>
          </div>

          {!canBootstrap ? (
            <InlineAlert variant="warning" title="نیازمند تنظیم راز اپراتوری محیط عملیاتی">
              <p>
                برای جلوگیری از ثبت‌نام غیرمجاز در محیط‌های شبکه‌ای یا Production (مطابق سیاست امنیتی
                D-047)، پیش از اجرای راه‌اندازی گرافیکی متغیر محیطی{' '}
                <code dir="ltr" className="rounded bg-amber-100/80 px-1.5 py-0.5 font-mono text-[11px]">
                  FARANO_VENDOR_Bootstrap__Secret
                </code>{' '}
                را با یک مقدار تصادفی حداقل ۳۲ بایتی در پیکربندی سرویس تنظیم و سرویس را بازراه‌اندازی کنید.
              </p>
            </InlineAlert>
          ) : null}

          <ul className="fn-welcome-steps" aria-label="شرح مراحل راه‌اندازی">
            {SETUP_STEPS.map(({ step, icon: Icon, title, description }) => (
              <li key={step} className="fn-welcome-step">
                <span className="fn-welcome-step-icon">
                  <Icon className="size-6" strokeWidth={1.6} aria-hidden="true" />
                </span>
                <strong>
                  <span className="sr-only">{`گام ${toPersianDigits(step)}: `}</span>
                  {title}
                </strong>
                <p>{description}</p>
              </li>
            ))}
          </ul>

          <Button
            type="button"
            size="lg"
            disabled={!canBootstrap}
            onClick={onStart}
            className="fn-welcome-cta"
          >
            <span>راه‌اندازی اولیه فرانو</span>
            <ArrowLeft className="size-5" aria-hidden="true" />
          </Button>
        </div>

        <footer className="fn-welcome-footer">
          <p>
            <Info className="size-4 shrink-0" aria-hidden="true" />
            <span>اگر مدیر مرکزی پیش‌تر در گره دیگری ایجاد شده است، از صفحهٔ ورود استفاده کنید.</span>
          </p>
          <span aria-hidden="true" className="fn-welcome-footer-rule" />
          <button type="button" className="fn-link-btn" onClick={onSwitchToSignIn}>
            رفتن به صفحهٔ ورود مدیران
          </button>
        </footer>
      </div>
    </VendorBrandLayout>
  );
}
