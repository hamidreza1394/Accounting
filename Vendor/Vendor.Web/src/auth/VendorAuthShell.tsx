import * as React from 'react';
import { cn } from 'cn';
import { VendorBrandLayout } from '@/components/brand/VendorBrandLayout';

type VendorAuthShellProps = {
  eyebrow: string;
  title: string;
  subtitle: string;
  wideForm?: boolean;
  children: React.ReactNode;
  footerNote?: React.ReactNode;
};

/**
 * Task page inside the shared vendor brand layout (sign-in, MFA, forced password change,
 * recovery, setup wizard steps). The brand side comes from VendorBrandLayout and is identical
 * on every page; only the heading and the task content below differ.
 */
export function VendorAuthShell({
  eyebrow,
  title,
  subtitle,
  wideForm = false,
  children,
  footerNote,
}: VendorAuthShellProps) {
  return (
    <VendorBrandLayout stageClassName="fn-form-panel">
      <div className={cn('fn-form-container', wideForm && 'fn-form-container-wide')}>
        <header className="fn-form-heading">
          <span className="fn-form-eyebrow">{eyebrow}</span>
          <h1>{title}</h1>
          <p>{subtitle}</p>
        </header>

        {children}

        {footerNote ? <div className="mt-5">{footerNote}</div> : null}
      </div>
    </VendorBrandLayout>
  );
}
