import type { ReactNode } from 'react';
import { IntlProvider, LocalizationProvider } from '@progress/kendo-react-intl';
import {
  FARANO_KENDO_LANGUAGE,
  FARANO_KENDO_LOCALE,
  ensureFaranoKendoSetup,
} from '@/lib/kendo/kendoSetup';
import { cn } from '@/lib/utils';
import '@/styles/kendo-farano.css';

ensureFaranoKendoSetup();

export type FaranoKendoProviderProps = {
  children: ReactNode;
  className?: string;
};

/**
 * Shared KendoReact Free boundary for Farano (ADR D-050):
 * - Lazily pulls in local Kendo Default theme CSS + Farano Navy/Teal/Gold token overrides
 * - Configures Persian (`fa-IR`) localization messages and `fa` CLDR formatting offline
 * - Enforces explicit RTL container direction (`dir="rtl"`)
 */
export function FaranoKendoProvider({ children, className }: FaranoKendoProviderProps) {
  return (
    <LocalizationProvider language={FARANO_KENDO_LANGUAGE}>
      <IntlProvider locale={FARANO_KENDO_LOCALE}>
        <div dir="rtl" className={cn('farano-kendo-surface', className)}>
          {children}
        </div>
      </IntlProvider>
    </LocalizationProvider>
  );
}
