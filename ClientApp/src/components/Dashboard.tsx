import {
  BookOpen,
  Building2,
  CalendarDays,
  CheckCircle2,
  ChevronLeft,
  FileText,
  Info,
  LineChart,
  Megaphone,
  Monitor,
  Settings,
  Zap,
  type LucideIcon,
} from 'lucide-react';
import type { SelectedContext, Session } from '../api/types';
import { formatPersianDate } from '../lib/date';
import { CompanyOverviewPanel } from './CompanyOverviewPanel';

type DashboardProps = {
  session: Session;
  context: SelectedContext;
  onUnauthenticated: (error: unknown) => boolean;
};

type Shortcut = { label: string; icon: LucideIcon };

/**
 * The reference design lists four frequent shortcuts. None of them has a routed page yet (D-081: an active
 * item appears only together with its real route), so they are rendered as honest, non-interactive entries.
 */
const shortcuts: Shortcut[] = [
  { label: 'سند جدید', icon: FileText },
  { label: 'گزارش‌های مالی', icon: LineChart },
  { label: 'تنظیمات شرکت', icon: Settings },
  { label: 'راهنمای کاربری', icon: BookOpen },
];

export function Dashboard({ session, context, onUnauthenticated }: DashboardProps) {
  const period = context.fiscalPeriod;
  const readOnly = period.accessMode === 'readOnly';

  return (
    <div className="fd-dashboard">
      <section aria-labelledby="dashboard-welcome-title" className="fd-banner">
        <img
          src="/images/dashboard-tehran-milad.jpg"
          alt=""
          aria-hidden="true"
          decoding="async"
          fetchPriority="high"
          className="fd-banner__photo"
        />
        <div className="fd-banner__shade" aria-hidden="true" />
        <div className="fd-banner__swoosh" aria-hidden="true" />

        <div className="fd-banner__content">
          <h1 id="dashboard-welcome-title" className="fd-banner__title">
            به نرم‌افزار حسابداری <span className="fd-gold">فرانو</span> خوش آمدید
          </h1>
          <div className="fd-banner__tagline">
            <span className="fd-banner__rule" aria-hidden="true" />
            <p>مدیریت هوشمند، رشد پایدار</p>
            <span className="fd-banner__rule fd-banner__rule--end" aria-hidden="true" />
          </div>

          <div className="fd-banner__cards">
            <div className="fd-context-card">
              <span className="fd-context-card__icon" aria-hidden="true">
                <Building2 size={42} strokeWidth={1.7} />
              </span>
              <div className="fd-context-card__text">
                <p>شرکت فعلی</p>
                <strong title={context.company.name}>{context.company.name}</strong>
              </div>
            </div>
            <div className="fd-context-card">
              <span className="fd-context-card__icon" aria-hidden="true">
                <CalendarDays size={42} strokeWidth={1.7} />
              </span>
              <div className="fd-context-card__text">
                <p>سال مالی جاری</p>
                <strong title={period.title}>{period.title}</strong>
                <small>
                  {formatPersianDate(period.startDate)} تا {formatPersianDate(period.endDate)}
                </small>
              </div>
            </div>
          </div>

          <div className={'fd-system-status' + (readOnly ? ' fd-system-status--readonly' : '')} role="status">
            <span>وضعیت سیستم:</span>
            <strong>{readOnly ? 'فقط مشاهده و گزارش‌گیری' : 'آماده به کار'}</strong>
            <span className="fd-system-status__icon" aria-hidden="true">
              <CheckCircle2 size={30} />
            </span>
          </div>
        </div>
      </section>

      <section aria-label="اطلاعات و دسترسی‌های داشبورد" className="fd-panels">
        <article className="fd-panel" aria-labelledby="fd-shortcuts-title">
          <header className="fd-panel__head">
            <Zap size={26} aria-hidden="true" className="fd-panel__head-icon fd-panel__head-icon--bolt" />
            <h2 id="fd-shortcuts-title">میانبرهای پرکاربرد</h2>
          </header>
          <ul className="fd-shortcuts">
            {shortcuts.map(({ label, icon: Icon }) => (
              <li key={label} className="fd-shortcut">
                <Icon size={24} aria-hidden="true" className="fd-shortcut__icon" />
                <span className="fd-shortcut__label">{label}</span>
                <span className="fd-shortcut__soon">به‌زودی<span className="sr-only"> (غیرفعال)</span></span>
                <ChevronLeft size={16} aria-hidden="true" className="fd-shortcut__chevron" />
              </li>
            ))}
          </ul>
        </article>

        <article className="fd-panel" aria-labelledby="fd-announcements-title">
          <header className="fd-panel__head">
            <Megaphone size={26} aria-hidden="true" className="fd-panel__head-icon" />
            <h2 id="fd-announcements-title">اطلاعیه‌ها</h2>
          </header>
          <div className="fd-announcement">
            <span className="fd-announcement__icon" aria-hidden="true">
              <Info size={34} strokeWidth={2.4} />
            </span>
            <h3>به فرانو خوش آمدید</h3>
            <p>اطلاعیه‌ای برای نمایش وجود ندارد.</p>
            <small>پیام‌های سامانه در این بخش نمایش داده خواهند شد.</small>
          </div>
        </article>

        <article className="fd-panel" aria-labelledby="fd-workplace-title">
          <header className="fd-panel__head">
            <Monitor size={26} aria-hidden="true" className="fd-panel__head-icon" />
            <h2 id="fd-workplace-title">اطلاعات محیط کاری</h2>
          </header>
          <dl className="fd-workplace">
            <div>
              <dt>نام کاربر:</dt>
              <dd>{session.fullName}</dd>
            </div>
            <div>
              <dt>نام شرکت:</dt>
              <dd>{context.company.name}</dd>
            </div>
            <div>
              <dt>نام کاربری:</dt>
              <dd dir="ltr">{session.username}</dd>
            </div>
            <div>
              <dt>نقش در شرکت:</dt>
              <dd>{context.company.roleName}</dd>
            </div>
            <div>
              <dt>وضعیت دوره:</dt>
              <dd className={readOnly ? 'fd-state fd-state--warn' : 'fd-state fd-state--ok'}>
                <span className="fd-dot" aria-hidden="true" />
                {readOnly ? 'فقط مشاهده' : 'فعال'}
              </dd>
            </div>
          </dl>
          <p className="fd-workplace__note">
            <CheckCircle2 size={20} aria-hidden="true" />
            اطلاعات شرکت و دوره از سرور دریافت شده است.
          </p>
        </article>
      </section>

      <section aria-labelledby="company-data-title" className="fd-overview">
        <header className="fd-overview__head">
          <h2 id="company-data-title">اطلاعات شرکت و دوره‌های مالی</h2>
          <p>اطلاعات معتبر دریافت‌شده از سامانه</p>
        </header>
        <div className="fd-overview__body">
          <CompanyOverviewPanel
            companyId={context.company.id}
            currentPeriodId={period.id}
            onUnauthenticated={onUnauthenticated}
          />
        </div>
      </section>
    </div>
  );
}
