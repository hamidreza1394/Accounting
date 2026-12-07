import {
  BarChart3,
  BookOpen,
  Boxes,
  Building2,
  CalendarDays,
  CheckCircle2,
  CircleHelp,
  FileText,
  Megaphone,
  Package,
  ShieldCheck,
  ShoppingCart,
  Wallet,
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

type ModuleItem = { label: string; description: string; icon: LucideIcon; tone: string };
const modules: ModuleItem[] = [
  { label: 'حسابداری', description: 'اسناد و دفاتر مالی', icon: BookOpen, tone: 'violet' },
  { label: 'انبار', description: 'کالا و موجودی', icon: Boxes, tone: 'cyan' },
  { label: 'فروش', description: 'فاکتور و مشتریان', icon: ShoppingCart, tone: 'blue' },
  { label: 'خزانه‌داری', description: 'دریافت و پرداخت', icon: Wallet, tone: 'amber' },
  { label: 'بازرگانی خارجی', description: 'پرونده‌ها و عملیات واردات', icon: Package, tone: 'teal' },
  { label: 'گزارش‌ها', description: 'گزارش‌های مدیریتی', icon: BarChart3, tone: 'indigo' },
];

export function Dashboard({ session, context, onUnauthenticated }: DashboardProps) {
  const period = context.fiscalPeriod;
  const readOnly = period.accessMode === 'readOnly';

  return (
    <div className="faranou-dashboard-reference flex flex-col gap-4 sm:gap-5">
      <section
        aria-labelledby="dashboard-welcome-title"
        className="faranou-welcome faranou-welcome--milad faranou-welcome--reference relative isolate flex min-h-[360px] items-center overflow-hidden rounded-[24px] border px-6 py-7 text-white sm:px-10 xl:px-12"
      >
        <img
          src="/images/dashboard-tehran-panorama.svg"
          alt=""
          aria-hidden="true"
          decoding="async"
          fetchPriority="high"
          className="faranou-welcome-image"
        />
        <div className="faranou-welcome-shade" />
        <div className="faranou-welcome-ribbon" aria-hidden="true" />
        <div className="relative z-10 w-full max-w-[760px] text-right">
          <h1 id="dashboard-welcome-title" className="text-3xl font-black leading-[1.65] tracking-tight sm:text-4xl xl:text-[42px]">
            به نرم‌افزار حسابداری <span className="faranou-gold-word">فرانو</span> خوش آمدید
          </h1>
          <div className="faranou-welcome-tagline mt-2 flex items-center justify-start gap-3 sm:gap-5">
            <span className="h-px w-12 sm:w-20" aria-hidden="true" />
            <p className="text-base font-extrabold sm:text-xl">مدیریت هوشمند، رشد پایدار</p>
            <span className="h-px w-12 sm:w-20" aria-hidden="true" />
          </div>

          <div className="mt-7 flex flex-wrap items-stretch justify-start gap-3 sm:gap-5">
            <div className="faranou-hero-context-card min-w-[190px] flex-1 sm:max-w-[270px]">
              <CalendarDays size={34} aria-hidden="true" />
              <div className="min-w-0">
                <p>سال مالی جاری</p>
                <strong>{period.title}</strong>
                <small>{formatPersianDate(period.startDate)} تا {formatPersianDate(period.endDate)}</small>
              </div>
            </div>
            <div className="faranou-hero-context-card min-w-[190px] flex-1 sm:max-w-[270px]">
              <Building2 size={36} aria-hidden="true" />
              <div className="min-w-0">
                <p>شرکت فعلی</p>
                <strong className="truncate">{context.company.name}</strong>
                <small>{context.company.roleName}</small>
              </div>
            </div>
          </div>

          <div className={'faranou-hero-status mt-5 inline-flex items-center gap-3 ' + (readOnly ? 'faranou-hero-status--readonly' : '')}>
            <span className="faranou-hero-status-icon">
              <CheckCircle2 size={27} aria-hidden="true" />
            </span>
            <span>وضعیت دوره مالی:</span>
            <strong>{readOnly ? 'فقط مشاهده و گزارش‌گیری' : 'دوره باز'}</strong>
          </div>
        </div>
      </section>

      <section
        aria-labelledby="company-data-title"
        className="faranou-company-data-glass relative isolate overflow-hidden rounded-[24px] border border-white/80 shadow-[0_14px_40px_rgba(14,79,155,.18)]"
      >
        <div className="faranou-company-data-glass__glow" aria-hidden="true" />
        <div className="relative z-10 flex flex-wrap items-center justify-between gap-2 border-b border-white/50 px-5 py-4 sm:px-6">
          <div>
            <h2 id="company-data-title" className="text-sm font-extrabold text-navy">
              اطلاعات شرکت و دوره‌های مالی
            </h2>
            <p className="mt-1 text-[11px] text-muted">اطلاعات معتبر دریافت‌شده از سامانه</p>
          </div>
          <span className="inline-flex items-center gap-1.5 rounded-full border border-emerald-200/80 bg-emerald-50/90 px-3 py-1 text-[10px] font-bold text-success shadow-sm">
            <CheckCircle2 size={13} />
            متصل به داده واقعی
          </span>
        </div>
        <div className="relative z-10 p-3 sm:p-5">
          <CompanyOverviewPanel
            companyId={context.company.id}
            currentPeriodId={period.id}
            onUnauthenticated={onUnauthenticated}
          />
        </div>
      </section>

      <section aria-label="اطلاعات و دسترسی‌های داشبورد" className="faranou-reference-panels grid gap-3 xl:grid-cols-3" dir="rtl">
        <article className="faranou-reference-panel">
          <header className="faranou-reference-panel-heading">
            <h2>اطلاعات محیط کاری</h2>
            <ShieldCheck size={26} aria-hidden="true" />
          </header>
          <dl className="faranou-workplace-details">
            <div><dt>نام کاربر:</dt><dd>{session.fullName}</dd></div>
            <div><dt>نام شرکت:</dt><dd>{context.company.name}</dd></div>
            <div><dt>نام کاربری:</dt><dd dir="ltr">{session.username}</dd></div>
            <div><dt>نقش در شرکت:</dt><dd>{context.company.roleName}</dd></div>
            <div><dt>وضعیت دوره:</dt><dd className={readOnly ? 'text-amber-700' : 'text-emerald-700'}>{readOnly ? 'فقط مشاهده' : 'فعال'}</dd></div>
          </dl>
          <div className="faranou-reference-panel-note">
            <ShieldCheck size={18} aria-hidden="true" />
            اطلاعات شرکت و دوره از سرور دریافت شده است.
          </div>
        </article>

        <article className="faranou-reference-panel">
          <header className="faranou-reference-panel-heading">
            <h2>اطلاعیه‌ها</h2>
            <Megaphone size={27} aria-hidden="true" />
          </header>
          <div className="faranou-announcement-empty">
            <span className="faranou-announcement-icon"><Megaphone size={31} aria-hidden="true" /></span>
            <h3>به فرانو خوش آمدید</h3>
            <p>اطلاعیه‌ای برای نمایش وجود ندارد.</p>
            <small>پیام‌های سامانه در این بخش نمایش داده خواهند شد.</small>
          </div>
        </article>

        <article className="faranou-reference-panel">
          <header className="faranou-reference-panel-heading">
            <h2>میانبرهای پرکاربرد</h2>
            <FileText size={26} aria-hidden="true" />
          </header>
          <div className="faranou-reference-shortcuts">
            {modules.map(({ label, icon: Icon }) => (
              <div key={label} className="faranou-reference-shortcut" aria-disabled="true">
                <span>{label}</span>
                <Icon size={22} aria-hidden="true" />
                <small>در حال توسعه</small>
              </div>
            ))}
          </div>
        </article>
      </section>



      <div className="flex flex-wrap items-center justify-between gap-2 px-1 text-[10px] text-muted">
        <span className="inline-flex items-center gap-1.5">
          <ShieldCheck size={13} className="text-success" />
          اطلاعات شرکت و دوره از سرور دریافت می‌شود.
        </span>
        <span className="inline-flex items-center gap-1.5">
          <CircleHelp size={13} />
          میانبرهای غیرفعال تا زمان تکمیل ماژول‌ها مشخص شده‌اند.
        </span>
      </div>
    </div>
  );
}
