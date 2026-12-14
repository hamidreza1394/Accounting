import { FlaskConical, PackageX, ShieldAlert } from 'lucide-react';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { buttonVariants } from '@/components/ui/button';
import { Link } from '@/lib/router';
import { tradeTexts } from '../lib/tradeLabels';
import { useTradeAccess, type TradePermission } from '../access/TradeAccess';
import type { ReactNode } from 'react';

/**
 * Honest hint of the temporary, Development-only commercial-license bypass of Trade: while the
 * server reports it active, every Trade page says that no commercial license controls the module.
 * Purely informational — the server still authorizes every single request.
 */
export function TradeDevelopmentBypassBanner() {
  return (
    <div
      role="status"
      data-testid="trade-development-bypass-banner"
      className="mx-auto mb-4 flex max-w-5xl items-start gap-3 rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-900"
    >
      <FlaskConical aria-hidden="true" className="mt-0.5 shrink-0" size={18} />
      <div>
        <p className="font-bold">{tradeTexts.developmentBypassTitle}</p>
        <p className="mt-1 leading-6">{tradeTexts.developmentBypassBody}</p>
      </div>
    </div>
  );
}

/** The friendly state for «the Trade module cannot be used here» (not licensed, or no valid work context). */
export function TradeModuleUnavailable({ reason = 'module' }: { reason?: 'module' | 'context' }) {
  return (
    <section role="status" className="mx-auto max-w-xl rounded-xl border border-line bg-white p-8 text-center">
      <PackageX aria-hidden="true" className="mx-auto text-sub" size={40} />
      <h1 className="mt-3 text-xl font-extrabold text-title">{tradeTexts.moduleUnavailableTitle}</h1>
      <p className="mt-2 text-sm leading-7 text-sub">
        {reason === 'context' ? tradeTexts.contextRequiredBody : tradeTexts.moduleUnavailableBody}
      </p>
      <Link to="/" className={buttonVariants({ variant: 'outline', size: 'lg', className: 'mt-5' })}>
        بازگشت به داشبورد
      </Link>
    </section>
  );
}

/** The panel for a missing permission. */
export function TradeForbidden() {
  return (
    <section role="alert" className="mx-auto max-w-xl rounded-xl border border-line bg-white p-8 text-center">
      <ShieldAlert aria-hidden="true" className="mx-auto text-sub" size={40} />
      <h1 className="mt-3 text-xl font-extrabold text-title">{tradeTexts.forbiddenTitle}</h1>
      <p className="mt-2 text-sm leading-7 text-sub">{tradeTexts.forbiddenBody}</p>
      <Link to="/" className={buttonVariants({ variant: 'outline', size: 'lg', className: 'mt-5' })}>
        بازگشت به داشبورد
      </Link>
    </section>
  );
}

/**
 * The route guard of every Trade page: fail-closed on the capabilities hint (loading, error,
 * module unavailable, missing permission). The server still authorizes every request.
 */
export function TradeRouteGuard({ permission, children }: { permission: TradePermission; children: ReactNode }) {
  const access = useTradeAccess();
  const banner = access.developmentBypass ? <TradeDevelopmentBypassBanner /> : null;
  if (access.status === 'loading') return <LoadingState label={tradeTexts.loadingAccess} />;
  if (access.status === 'error') return <ErrorState message={tradeTexts.capabilitiesError} onRetry={access.retry} />;
  if (access.status === 'unavailable') return <TradeModuleUnavailable reason={access.unavailableReason ?? 'module'} />;
  if (!access.can(permission)) return <>{banner}<TradeForbidden /></>;
  return (
    <>
      {banner}
      {children}
    </>
  );
}
