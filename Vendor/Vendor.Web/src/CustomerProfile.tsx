import { lazy, Suspense, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { ArrowRight, LoaderCircle, Pencil, ShieldAlert } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { InlineAlert } from '@/components/ui/form-primitives';
import { CustomerStatusDialog, type CustomerStatusTarget } from '@/components/CustomerStatusDialog';
import { formatDateOnly, formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { PROFILE_FIELD_LABELS, customerTypeLabel } from '@/lib/customerProfile';
import { SETUP_STATUS_LABELS, SETUP_STEPS, labelOf, progressPercent, type SetupResponse } from '@/lib/customerSetup';
import { commonStatusMessage, getJson, isPageResponse } from '@/lib/vendorApi';
import { CustomerSummary } from './CustomerSummary';
import type { CustomerDraft } from './CustomerForm';
import { formatAmount } from '@/lib/amount';

const CustomerForm = lazy(() => import('./CustomerForm').then(module => ({ default: module.CustomerForm })));

type TabKey = 'summary' | 'info' | 'contracts' | 'licenses' | 'installations' | 'setup';
const TABS: { key: TabKey; label: string }[] = [
  { key: 'summary', label: 'خلاصه' },
  { key: 'info', label: 'اطلاعات مشتری' },
  { key: 'contracts', label: 'قراردادها' },
  { key: 'licenses', label: 'لایسنس‌ها' },
  { key: 'installations', label: 'نصب‌ها' },
  { key: 'setup', label: 'راه‌اندازی' },
];

type Props = {
  customerId: string;
  permissions: string[];
  onBack: () => void;
  /** Opens the setup wizard: resume a setup by id, or start/resume for this customer. */
  onOpenSetup: (target: { setupId?: string; customerId: string }) => void;
};

type Row = Record<string, unknown>;
type Column = { key: string; label: string; format?: (value: unknown, row: Row) => string; ltr?: boolean };

const STATUS_LABELS: Record<string, string> = {
  Active: 'فعال', Draft: 'پیش‌نویس', Suspended: 'تعلیق‌شده', Expired: 'منقضی', Revoked: 'لغوشده', Issued: 'صادرشده',
};
const CONTRACT_TYPE_LABELS: Record<string, string> = { Sale: 'فروش', Subscription: 'اشتراک', Support: 'پشتیبانی', Other: 'سایر' };
const DEPLOYMENT_LABELS: Record<string, string> = { Dedicated: 'اختصاصی', Cloud: 'ابری' };
const ENVIRONMENT_LABELS: Record<string, string> = { Production: 'عملیاتی', Staging: 'آزمایشی', Development: 'توسعه' };
const LICENSE_KIND_LABELS: Record<string, string> = { term: 'مدت‌دار', perpetual: 'دائمی' };

const text = (value: unknown) => (value === null || value === undefined || value === '' ? '—' : String(value));
const mapped = (map: Record<string, string>) => (value: unknown) => (typeof value === 'string' ? map[value] ?? value : '—');
const dateOnly = (value: unknown) => formatDateOnly(typeof value === 'string' ? value : null);
const dateTime = (value: unknown) => formatDateTime(typeof value === 'string' ? value : null);

const LIST_CONFIG: Record<'contracts' | 'licenses' | 'installations', { endpoint: string; permission: string; empty: string; columns: Column[] }> = {
  contracts: {
    endpoint: '/api/vendor/contracts/', permission: 'vendor.contracts.read', empty: 'بدون قرارداد',
    columns: [
      { key: 'contractNumber', label: 'شماره قرارداد', ltr: true },
      { key: 'title', label: 'عنوان' },
      { key: 'contractType', label: 'نوع', format: mapped(CONTRACT_TYPE_LABELS) },
      { key: 'status', label: 'وضعیت', format: mapped(STATUS_LABELS) },
      { key: 'startsAtUtc', label: 'شروع', format: dateOnly },
      { key: 'endsAtUtc', label: 'پایان', format: dateOnly },
      { key: 'amount', label: 'مبلغ', format: (value, row) => { const shown = formatAmount(value); return shown === null ? '—' : `${shown} ${text(row.currencyCode)}`; } },
    ],
  },
  licenses: {
    endpoint: '/api/vendor/licenses/', permission: 'vendor.licenses.read', empty: 'لایسنسی ثبت نشده است.',
    columns: [
      { key: 'licenseNumber', label: 'شماره لایسنس', ltr: true },
      { key: 'productCode', label: 'محصول', ltr: true },
      { key: 'licenseKind', label: 'نوع', format: mapped(LICENSE_KIND_LABELS) },
      { key: 'status', label: 'وضعیت', format: mapped(STATUS_LABELS) },
      { key: 'maxCompanies', label: 'سقف شرکت', format: value => typeof value === 'number' ? toPersianDigits(value) : '—' },
      { key: 'validFromUtc', label: 'شروع اعتبار', format: dateOnly },
      { key: 'validUntilUtc', label: 'پایان اعتبار', format: (value, row) => value ? dateOnly(value) : row.licenseKind === 'perpetual' ? 'دائمی' : '—' },
    ],
  },
  installations: {
    endpoint: '/api/vendor/installations/', permission: 'vendor.installations.read', empty: 'نصبی ثبت نشده است.',
    columns: [
      { key: 'installationCode', label: 'کد نصب', ltr: true },
      { key: 'name', label: 'نام نصب' },
      { key: 'deploymentType', label: 'نوع استقرار', format: value => typeof value === 'string' ? DEPLOYMENT_LABELS[value] ?? value : 'نامشخص' },
      { key: 'environment', label: 'محیط', format: mapped(ENVIRONMENT_LABELS) },
      { key: 'status', label: 'وضعیت', format: mapped(STATUS_LABELS) },
      { key: 'lastSeenAtUtc', label: 'آخرین مشاهده', format: dateTime },
    ],
  },
};

function useCustomerList(url: string | null) {
  const [rows, setRows] = useState<Row[] | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    if (!url) return;
    let active = true;
    setRows(null);
    setError('');
    getJson<unknown>(url, status => commonStatusMessage(status) ?? 'دریافت فهرست ناموفق بود.')
      .then(page => {
        if (!isPageResponse<Row>(page)) throw new Error('پاسخ فهرست با قرارداد صفحه‌بندی سازگار نیست.');
        if (active) setRows(page.items);
      })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'دریافت فهرست ناموفق بود.'); });
    return () => { active = false; };
  }, [url]);
  return { rows, error };
}

function RelatedList({ kind, customerId, permissions }: { kind: keyof typeof LIST_CONFIG; customerId: string; permissions: string[] }) {
  const config = LIST_CONFIG[kind];
  const allowed = permissions.includes(config.permission);
  const { rows, error } = useCustomerList(allowed ? `${config.endpoint}?customerId=${encodeURIComponent(customerId)}&page=1&pageSize=100` : null);
  if (!allowed) return <p className="text-sm text-muted-foreground">مجوز مشاهدهٔ این فهرست برای حساب شما فعال نیست.</p>;
  if (error) return <p role="alert" className="text-sm text-destructive">{error}</p>;
  if (!rows) return <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><LoaderCircle size={16} className="animate-spin" /> در حال دریافت…</p>;
  const own = rows.filter(row => row.customerId === customerId);
  if (own.length === 0) return <p className="text-sm font-semibold text-muted-foreground">{config.empty}</p>;
  return <div className="overflow-x-auto">
    <table className="w-full min-w-[600px] border-separate border-spacing-0 text-right text-sm">
      <thead><tr>{config.columns.map(column => <th key={column.key} scope="col" className="border-b border-border bg-muted/60 px-3 py-2 font-semibold text-muted-foreground">{column.label}</th>)}</tr></thead>
      <tbody>{own.map((row, index) => <tr key={String(row.id ?? index)}>
        {config.columns.map(column => <td key={column.key} className="border-b border-border px-3 py-2" {...(column.ltr ? { dir: 'ltr' } : {})}>
          {column.format ? column.format(row[column.key], row) : text(row[column.key])}
        </td>)}
      </tr>)}</tbody>
    </table>
  </div>;
}

const INFO_FIELDS: (keyof typeof PROFILE_FIELD_LABELS)[] = [
  'nationalId', 'registrationNumber', 'economicCode', 'nationalCode', 'contactName', 'contactTitle', 'phone', 'mobile',
  'email', 'financeEmail', 'supportEmail', 'country', 'province', 'city', 'address', 'postalCode', 'sitePhone', 'referralSource', 'notes',
];
const LTR_FIELDS = new Set(['nationalId', 'registrationNumber', 'economicCode', 'nationalCode', 'phone', 'mobile', 'email', 'financeEmail', 'supportEmail', 'postalCode', 'sitePhone']);

function CustomerInfo({ customer, canManage, onSaved }: { customer: CustomerDraft & { id: string }; canManage: boolean; onSaved: () => void }) {
  const [editing, setEditing] = useState(false);
  if (editing) {
    return <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>
      <CustomerForm initial={customer} onCancel={() => setEditing(false)} onSaved={() => { setEditing(false); onSaved(); }} />
    </Suspense>;
  }
  return <div className="space-y-4">
    <dl className="grid gap-3 text-sm sm:grid-cols-2 lg:grid-cols-3">
      <div><dt className="text-muted-foreground">نوع مشتری</dt><dd>{customerTypeLabel(customer.customerType)}</dd></div>
      <div><dt className="text-muted-foreground">شماره مشتری</dt><dd dir="ltr" className="text-start font-mono">{customer.customerNumber}</dd></div>
      <div><dt className="text-muted-foreground">نام</dt><dd>{customer.legalName}</dd></div>
      <div><dt className="text-muted-foreground">نام نمایشی</dt><dd>{customer.displayName}</dd></div>
      {INFO_FIELDS.filter(field => {
        if (customer.customerType === 'Legal') return field !== 'nationalCode';
        if (customer.customerType === 'Individual') return !['nationalId', 'registrationNumber', 'economicCode'].includes(field);
        return true;
      }).map(field => {
        const value = (customer as Record<string, unknown>)[field];
        return <div key={field} className={field === 'address' || field === 'notes' ? 'sm:col-span-2 lg:col-span-3' : ''}>
          <dt className="text-muted-foreground">{PROFILE_FIELD_LABELS[field]}</dt>
          <dd className={'whitespace-pre-line' + (LTR_FIELDS.has(field) ? ' text-start' : '')} {...(LTR_FIELDS.has(field) ? { dir: 'ltr' } : {})}>{text(value)}</dd>
        </div>;
      })}
    </dl>
    {canManage && <Button type="button" variant="outline" onClick={() => setEditing(true)}><Pencil size={15} /> ویرایش اطلاعات مشتری</Button>}
  </div>;
}

function SetupHistory({ customerId, canManage, onOpenSetup }: { customerId: string; canManage: boolean; onOpenSetup: Props['onOpenSetup'] }) {
  const { rows, error } = useCustomerList(`/api/vendor/customer-setups?customerId=${encodeURIComponent(customerId)}`);
  if (error) return <p role="alert" className="text-sm text-destructive">{error}</p>;
  if (!rows) return <p role="status" className="text-sm text-muted-foreground">در حال دریافت…</p>;
  const setups = rows as unknown as SetupResponse[];
  const hasOpen = setups.some(item => item.status === 'InProgress');
  return <div className="space-y-3">
    {setups.length === 0 ? <p className="text-sm text-muted-foreground">هنوز راه‌اندازی‌ای برای این مشتری ثبت نشده است.</p>
      : <ul className="grid gap-2">{setups.map(item => <li key={item.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-3 text-sm">
        <span>
          <b>{labelOf(SETUP_STATUS_LABELS, item.status)}</b>
          <span className="block text-xs text-muted-foreground">
            مرحلهٔ جاری: {toPersianDigits(item.currentStep)} ({SETUP_STEPS[item.currentStep - 1]?.title ?? '—'}) · پیشرفت تأییدشده: {toPersianDigits(progressPercent(item.verifiedSteps ?? []))}٪ · شروع {formatDateTime(item.createdAtUtc)}
            {item.completedAtUtc ? ` · تکمیل ${formatDateTime(item.completedAtUtc)}` : ''}
          </span>
        </span>
        <Button type="button" size="sm" variant={item.status === 'InProgress' ? 'default' : 'outline'} onClick={() => onOpenSetup({ setupId: item.id, customerId })}>
          {item.status === 'InProgress' ? 'ادامه راه‌اندازی' : 'مشاهده'}
        </Button>
      </li>)}</ul>}
    {!hasOpen && canManage && <Button type="button" variant="outline" onClick={() => onOpenSetup({ customerId })}>شروع راه‌اندازی جدید</Button>}
  </div>;
}

export function CustomerProfile({ customerId, permissions, onBack, onOpenSetup }: Props) {
  const canRead = permissions.includes('vendor.customers.read');
  const canManage = canRead && permissions.includes('vendor.customers.manage');
  const canRequestApprovals = permissions.includes('vendor.approvals.request');
  const canReviewApprovals = permissions.includes('vendor.approvals.review');
  const [tab, setTab] = useState<TabKey>('summary');
  const [customer, setCustomer] = useState<(CustomerDraft & { id: string; status?: string }) | null>(null);
  const [statusDialogCustomer, setStatusDialogCustomer] = useState<CustomerStatusTarget | null>(null);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');
  const [reload, setReload] = useState(0);
  const tabRefs = useRef<Record<string, HTMLButtonElement | null>>({});

  useEffect(() => {
    if (!canRead) return;
    let active = true;
    setError('');
    getJson<CustomerDraft & { id: string; status?: string }>(`/api/vendor/customers/${encodeURIComponent(customerId)}`,
      status => (status === 404 ? 'مشتری موردنظر یافت نشد.' : commonStatusMessage(status) ?? 'دریافت اطلاعات مشتری ناموفق بود.'))
      .then(next => { if (active) setCustomer(next); })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'دریافت اطلاعات مشتری ناموفق بود.'); });
    return () => { active = false; };
  }, [canRead, customerId, reload]);

  function onTabKeyDown(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    // RTL: ArrowLeft moves to the next tab, ArrowRight to the previous one.
    const keys: Record<string, number> = { ArrowLeft: 1, ArrowRight: -1 };
    let next = -1;
    if (event.key in keys) next = (index + keys[event.key]! + TABS.length) % TABS.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = TABS.length - 1;
    if (next < 0) return;
    event.preventDefault();
    const key = TABS[next]!.key;
    setTab(key);
    tabRefs.current[key]?.focus();
  }

  const title = customer ? `${customer.displayName}` : 'پروندهٔ مشتری';
  const customerStatus = customer?.status === 'Active' || customer?.status === 'Suspended' ? customer.status : null;
  const canChangeStatus = Boolean(canManage && canRequestApprovals && customerStatus && customer?.rowVersion);

  return <section className="space-y-5" dir="rtl" aria-labelledby="customer-profile-title">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <span className="eyebrow">پروندهٔ مشتری</span>
        <div className="mt-1 flex flex-wrap items-center gap-2">
          <h1 id="customer-profile-title" className="text-2xl font-bold text-[#193b57]">{title}</h1>
          {customerStatus && (
            <span className={customerStatus === 'Active' ? 'vw-badge vw-badge-success' : 'vw-badge vw-badge-warning'}>
              وضعیت مشتری: {STATUS_LABELS[customerStatus]}
            </span>
          )}
        </div>
        {customer && <p className="mt-1 text-sm text-muted-foreground">
          <bdi dir="ltr" className="font-mono">{customer.customerNumber}</bdi> · {customerTypeLabel(customer.customerType)}
        </p>}
      </div>
      <div className="flex flex-wrap gap-2">
        {canChangeStatus && customer && customerStatus && customer.rowVersion && (
          <Button
            type="button"
            variant="outline"
            className={customerStatus === 'Active' ? 'text-destructive' : undefined}
            onClick={() => setStatusDialogCustomer({
              id: customer.id,
              displayName: customer.displayName,
              customerNumber: customer.customerNumber,
              status: customerStatus,
              rowVersion: customer.rowVersion!,
            })}
          >
            <ShieldAlert size={16} />
            {customerStatus === 'Active' ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری'}
          </Button>
        )}
        <Button type="button" variant="outline" onClick={onBack}><ArrowRight size={16} /> بازگشت به فهرست مشتریان</Button>
      </div>
    </div>
    {!canRead && <p role="alert" className="text-sm text-destructive">مجوز مشاهدهٔ مشتریان برای این صفحه لازم است.</p>}
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <InlineAlert variant="success">{notice}</InlineAlert>}
    {canRead && <>
      <div role="tablist" aria-label="بخش‌های پروندهٔ مشتری" className="vw-tabs">
        {TABS.map((item, index) => <button key={item.key} type="button" role="tab" id={`customer-tab-${item.key}`}
          ref={element => { tabRefs.current[item.key] = element; }}
          aria-selected={tab === item.key} aria-controls={`customer-panel-${item.key}`} tabIndex={tab === item.key ? 0 : -1}
          className="vw-tab" onClick={() => setTab(item.key)} onKeyDown={event => onTabKeyDown(event, index)}>
          {item.label}
        </button>)}
      </div>
      <div role="tabpanel" id={`customer-panel-${tab}`} aria-labelledby={`customer-tab-${tab}`} tabIndex={0}>
        {tab === 'summary' && <CustomerSummary key={reload} customerId={customerId} canManage={canManage}
          onContinueSetup={setupId => onOpenSetup({ setupId, customerId })} onStartSetup={() => onOpenSetup({ customerId })} />}
        {tab !== 'summary' && <Card><CardContent className="pt-4">
          {tab === 'info' && (customer
            ? <CustomerInfo customer={customer} canManage={canManage} onSaved={() => setReload(value => value + 1)} />
            : !error && <p role="status" className="text-sm text-muted-foreground">در حال دریافت…</p>)}
          {(tab === 'contracts' || tab === 'licenses' || tab === 'installations') && <RelatedList kind={tab} customerId={customerId} permissions={permissions} />}
          {tab === 'setup' && <SetupHistory key={reload} customerId={customerId} canManage={canManage} onOpenSetup={onOpenSetup} />}
        </CardContent></Card>}
      </div>
      <p className="text-xs leading-6 text-muted-foreground">
        تعلیق و فعال‌سازی مجدد مشتری از مسیر رسمی تأیید و Audit (D-109) در دسترس است و هیچ مشتری حذف نمی‌شود. تب «تاریخچه و Audit» و عملیات تمدید/ابطال لایسنس از پرونده همچنان خارج از دامنهٔ این نسخه هستند.
      </p>
    </>}
    <CustomerStatusDialog
      customer={statusDialogCustomer}
      canReviewApprovals={canReviewApprovals}
      onClose={() => setStatusDialogCustomer(null)}
      onCompleted={message => {
        setStatusDialogCustomer(null);
        setNotice(message);
        setReload(value => value + 1);
      }}
    />
  </section>;
}

export default CustomerProfile;
