import { useEffect, useState } from 'react';
import { Building2, CalendarDays, Info } from 'lucide-react';
import { useStaleGuard } from '@/lib/staleGuard';
import { getCompanyOverview } from '../api/client';
import type { CompanyOverview } from '../api/types';
import { formatPersianDate } from '../lib/date';
import { periodPillClass, periodStatusLabel } from '../lib/fiscalStatus';
import { EmptyState, ErrorState, LoadingState } from './Feedback';
import { Card } from './ui/card';

type OverviewState =
  | { kind: 'loading' }
  | { kind: 'error'; message: string }
  | { kind: 'ready'; overview: CompanyOverview };

type CompanyOverviewPanelProps = {
  companyId: string;
  /** The fiscal period the user entered; it is marked in the list. */
  currentPeriodId: string;
  onUnauthenticated: (error: unknown) => boolean;
};

/**
 * The real data of one company, as returned by the server for the signed-in user. The
 * server decides whether the company may be accessed; this component never assumes it.
 */
export function CompanyOverviewPanel({ companyId, currentPeriodId, onUnauthenticated }: CompanyOverviewPanelProps) {
  const [state, setState] = useState<OverviewState>({ kind: 'loading' });
  const [attempt, setAttempt] = useState(0);
  // A late overview of the previous company must never enter the new dashboard (PR 4).
  const scope = useStaleGuard(companyId);

  useEffect(() => {
    const controller = new AbortController();
    const { token, isCurrent } = scope;
    setState({ kind: 'loading' });

    getCompanyOverview(companyId, controller.signal)
      .then((overview) => {
        if (controller.signal.aborted || !isCurrent(token)) return;
        setState({ kind: 'ready', overview });
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || onUnauthenticated(error)) {
          return;
        }
        setState({
          kind: 'error',
          message: error instanceof Error ? error.message : 'دریافت اطلاعات شرکت با خطا مواجه شد.',
        });
      });

    return () => controller.abort();
  }, [companyId, attempt, onUnauthenticated, scope]);

  if (state.kind === 'loading') {
    return <LoadingState label="در حال دریافت اطلاعات شرکت…" />;
  }

  if (state.kind === 'error') {
    return <ErrorState message={state.message} onRetry={() => setAttempt((value) => value + 1)} />;
  }

  const { company, fiscalPeriods } = state.overview;

  return (
    <div className="faranou-company-overview flex flex-col gap-4">
      <section aria-labelledby="company-heading" className="faranou-overview-company">
        <Card className="faranou-overview-card gap-0 rounded-2xl border border-line bg-white p-5 shadow-sm ring-0">
        <h2 id="company-heading" className="text-lg font-bold text-navy"><Building2 size={20} aria-hidden="true" />
          {company.name}
        </h2>
        <dl className="faranou-overview-company-meta mt-4 grid gap-4 text-sm sm:grid-cols-2">
          <div>
            <dt className="text-muted">نقش شما در این شرکت</dt>
            <dd className="mt-1 font-medium">{company.roleName}</dd>
          </div>
          <div>
            <dt className="text-muted">شناسه ملی</dt>
            <dd className="mt-1 font-medium">
              {company.nationalId ? <bdi dir="ltr">{company.nationalId}</bdi> : '—'}
            </dd>
          </div>
        </dl>
        </Card>
      </section>

      <section aria-labelledby="periods-heading" className="faranou-overview-periods">
        <Card className="faranou-overview-card faranou-overview-card--periods gap-0 rounded-2xl border border-line bg-white p-5 shadow-sm ring-0">
        <h2 id="periods-heading" className="text-lg font-bold text-navy"><CalendarDays size={20} aria-hidden="true" />
          دوره‌های مالی
        </h2>

        {fiscalPeriods.length === 0 ? (
          <div className="mt-4">
            <EmptyState title="هنوز دوره مالی برای این شرکت ثبت نشده است.">
              پس از تعریف دوره مالی، فهرست آن در این بخش نمایش داده می‌شود.
            </EmptyState>
          </div>
        ) : (
          <>
          {/* Small screens: one card per period instead of a horizontally scrolling table. */}
          <ul className="faranou-overview-period-list mt-4 flex flex-col gap-3 sm:hidden" aria-label="دوره‌های مالی">
            {fiscalPeriods.map((period) => (
              <li key={period.id} className="faranou-overview-period-card rounded-xl border border-line p-4 text-sm">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-medium">
                    {period.title}
                    {period.id === currentPeriodId ? <span className="ms-2 text-xs font-semibold text-teal">(دوره جاری)</span> : null}
                  </span>
                  <span className={`rounded-full px-2.5 py-1 text-xs font-medium ${periodPillClass[period.status]}`}>
                    {periodStatusLabel[period.status]}
                  </span>
                </div>
                <p className="mt-2 text-muted tabular-nums">
                  {formatPersianDate(period.startDate)} تا {formatPersianDate(period.endDate)}
                </p>
              </li>
            ))}
          </ul>
          <div className="faranou-overview-period-table mt-4 hidden overflow-x-auto sm:block">
            <table className="w-full border-collapse text-sm">
              <caption className="sr-only">دوره‌های مالی {company.name}</caption>
              <thead>
                <tr className="border-b border-line text-start text-muted">
                  <th scope="col" className="py-2 pe-4 font-medium">عنوان</th>
                  <th scope="col" className="py-2 pe-4 font-medium">تاریخ شروع</th>
                  <th scope="col" className="py-2 pe-4 font-medium">تاریخ پایان</th>
                  <th scope="col" className="py-2 font-medium">وضعیت</th>
                </tr>
              </thead>
              <tbody>
                {fiscalPeriods.map((period) => (
                  <tr key={period.id} className="border-b border-line/70 last:border-0">
                    <td className="py-3 pe-4 font-medium">
                      {period.title}
                      {period.id === currentPeriodId ? <span className="ms-2 text-xs font-semibold text-teal">(دوره جاری)</span> : null}
                    </td>
                    <td className="py-3 pe-4 tabular-nums">{formatPersianDate(period.startDate)}</td>
                    <td className="py-3 pe-4 tabular-nums">{formatPersianDate(period.endDate)}</td>
                    <td className="py-3">
                      <span className={`rounded-full px-2.5 py-1 text-xs font-medium ${periodPillClass[period.status]}`}>
                        {periodStatusLabel[period.status]}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          </>
        )}
        </Card>
      </section>

      <section aria-labelledby="modules-heading" className="faranou-overview-module-status rounded-2xl border border-gold/40 bg-warning-soft p-5 text-sm">
        <h2 id="modules-heading" className="font-bold text-warning"><Info size={18} aria-hidden="true" />
          وضعیت ماژول‌های حسابداری
        </h2>
        <p className="mt-2 text-ink">
          اسناد حسابداری، سرفصل حساب‌ها و گزارش‌های مالی هنوز پیاده‌سازی نشده‌اند؛ به همین دلیل هیچ آمار مالی در این
          داشبورد نمایش داده نمی‌شود.
        </p>
      </section>
    </div>
  );
}
