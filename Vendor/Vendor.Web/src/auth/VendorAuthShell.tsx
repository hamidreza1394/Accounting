import * as React from 'react';
import { ShieldCheck } from 'lucide-react';
import { cn } from 'cn';
import { FaranoBrandMark, FaranoControlPlaneGraphic } from '@/components/brand/FaranoBrandMark';

type VendorAuthShellProps = {
  eyebrow: string;
  title: string;
  subtitle: string;
  brandBadge?: string;
  brandTitle?: React.ReactNode;
  brandDescription?: string;
  wideForm?: boolean;
  children: React.ReactNode;
  footerNote?: React.ReactNode;
};

export function VendorAuthShell({
  eyebrow,
  title,
  subtitle,
  brandBadge = 'مرکز فرماندهی و مجوزدهی فروشنده',
  brandTitle = (
    <>
      حاکمیت متمرکز،
      <br />
      <em>امنیت قابل ممیزی.</em>
    </>
  ),
  brandDescription = 'مدیریت یکپارچه مشتریان سازمانی، نصب‌های ابری و اختصاصی، قراردادها و لایسنس‌های امضاشده دیجیتال در یک مرز امنیتی کاملاً مستقل.',
  wideForm = false,
  children,
  footerNote,
}: VendorAuthShellProps) {
  return (
    <main className="fn-auth-shell" dir="rtl">
      <section className="fn-brand-panel" aria-label="معرفی سامانه مرکزی فرانو">
        <header className="fn-brand-header">
          <FaranoBrandMark size="md" />
          <div className="min-w-0">
            <strong className="block text-xl font-extrabold tracking-tight text-white">
              فرانو
            </strong>
            <span
              dir="ltr"
              className="mt-0.5 block text-[11px] font-semibold tracking-[0.14em] text-slate-300"
            >
              FARANOU · VENDOR CONTROL PLANE
            </span>
          </div>
        </header>

        <div className="fn-brand-body">
          <span className="fn-brand-eyebrow">
            <ShieldCheck className="size-4 text-[#e5b962]" aria-hidden="true" />
            <span>{brandBadge}</span>
          </span>

          <h1 className="fn-brand-headline">{brandTitle}</h1>
          <p className="fn-brand-lead">{brandDescription}</p>

          <FaranoControlPlaneGraphic />
        </div>

        <footer className="fn-brand-footer">
          <span dir="ltr" className="font-semibold tracking-wider text-slate-300">
            FARANOU ENTERPRISE
          </span>
          <span>مرز مستقل هویت و ممیزی فروشنده</span>
        </footer>
      </section>

      <section className="fn-form-panel">
        <div className={cn('fn-form-container', wideForm && 'fn-form-container-wide')}>
          <div className="fn-mobile-brand">
            <FaranoBrandMark size="sm" />
            <div className="min-w-0">
              <strong className="block text-base font-extrabold text-slate-900">فرانو</strong>
              <small className="block text-xs text-slate-500">پنل مرکزی مدیریت فروشنده</small>
            </div>
          </div>

          <header className="fn-form-heading">
            <span className="fn-form-eyebrow">{eyebrow}</span>
            <h2>{title}</h2>
            <p>{subtitle}</p>
          </header>

          {children}

          {footerNote ? <div className="mt-5">{footerNote}</div> : null}
        </div>
      </section>
    </main>
  );
}
