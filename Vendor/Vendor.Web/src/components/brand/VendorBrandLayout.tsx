import * as React from 'react';
import { Building2, FileSignature, ServerCog, ShieldCheck } from 'lucide-react';
import { cn } from 'cn';
import { FaranoLogoGlyph } from './FaranoBrandMark';
import { BrandPanelSeam, EnterpriseSkylineGraphic } from './SetupIllustrations';

/**
 * Single source of the vendor brand identity for every public / authentication page
 * (first-run welcome, setup wizard, sign-in, MFA, forced password change, recovery).
 * Brand content is intentionally fixed so all pages look identical on the brand side;
 * each page supplies only its own task content through `children`.
 * Internal admin screens do not use this layout.
 */

/** Real control-plane capabilities only (see App navigation). Do not list features that are not implemented. */
const BRAND_CAPABILITIES = [
  { icon: Building2, label: 'مدیریت مشتریان و سازمان‌ها' },
  { icon: ServerCog, label: 'مدیریت نصب‌ها و مجوزها' },
  { icon: FileSignature, label: 'قرارداد و Provisioning امضاشده' },
  { icon: ShieldCheck, label: 'امنیت چندعاملی و دفتر ممیزی' },
] as const;

export const FARANOU_VENDOR_VERSION: string = __FARANOU_VENDOR_VERSION__;

export function VendorBrandPanel() {
  return (
    <aside className="fn-vbrand" aria-label="معرفی مرکز کنترل فرانو">
      <BrandPanelSeam />
      <div className="fn-vbrand-inner">
        <div className="fn-vbrand-logo">
          <div className="min-w-0 text-end">
            <strong className="fn-vbrand-name">فرانو</strong>
            <span dir="ltr" className="fn-vbrand-latin">
              FARANOU
            </span>
          </div>
          <span className="fn-vbrand-tile">
            <FaranoLogoGlyph className="size-full" />
          </span>
        </div>

        <div className="fn-vbrand-copy">
          <p className="fn-vbrand-title">مرکز کنترل فرانو</p>
          <p className="fn-vbrand-subtitle">مدیریت یکپارچه سازمان</p>
          <p className="fn-vbrand-lead">
            مدیریت مشتریان، نصب‌ها، مجوزها و امنیت سامانه در یک محیط مستقل و امن.
          </p>
        </div>

        <ul className="fn-vbrand-capabilities">
          {BRAND_CAPABILITIES.map(({ icon: Icon, label }) => (
            <li key={label}>
              <span className="fn-vbrand-capability-icon">
                <Icon className="size-[18px]" aria-hidden="true" />
              </span>
              <span>{label}</span>
            </li>
          ))}
        </ul>
      </div>

      <div className="fn-vbrand-art">
        <EnterpriseSkylineGraphic />
      </div>

      <footer className="fn-vbrand-footer">
        <span dir="ltr">FARANOU ENTERPRISE</span>
        <span aria-hidden="true" className="fn-vbrand-footer-sep" />
        <span>
          نسخهٔ <bdi dir="ltr">{FARANOU_VENDOR_VERSION}</bdi>
        </span>
      </footer>
    </aside>
  );
}

export function VendorBrandLayout({
  children,
  stageClassName,
}: {
  children: React.ReactNode;
  stageClassName?: string;
}) {
  return (
    <main className="fn-vlayout" dir="rtl">
      <VendorBrandPanel />
      <section className={cn('fn-vstage', stageClassName)}>
        <div className="fn-vstage-dots" aria-hidden="true" />
        {children}
      </section>
    </main>
  );
}
