import { lazy, Suspense, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { ArrowRight, LoaderCircle, Pencil } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { formatDateOnly, formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { PROFILE_FIELD_LABELS, customerTypeLabel } from '@/lib/customerProfile';
import { SETUP_STATUS_LABELS, SETUP_STEPS, labelOf, progressPercent, type SetupResponse } from '@/lib/customerSetup';
import { commonStatusMessage, getJson, isPageResponse } from '@/lib/vendorApi';
import { CustomerSummary } from './CustomerSummary';
import { confirmAndDeleteCustomer } from '@/lib/deleteCustomer';
import { confirmLockInstallation } from '@/lib/confirmInstallation';
import type { CustomerDraft } from './CustomerForm';
import { formatAmount } from '@/lib/amount';
import { CustomerStatusDialog, type CustomerStatusApproval, type CustomerStatusTarget } from '@/components/CustomerStatusDialog';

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
  onOpenApprovals?: () => void;
  /** Opens the setup wizard: resume a setup by id, or start/resume for this customer. */
  onOpenSetup: (target: { setupId?: string; customerId: string }) => void;
};

/** D-173: the persisted installation-confirmation state of the customer («وضعیت نصب قفل»). */
type LockInstallationState = { lockInstallationStatus?: 'Confirmed' | 'Unconfirmed'; lockInstallationEvidencePresent?: boolean | null };
type CustomerRecord = CustomerDraft & { id: string; status?: string } & LockInstallationState;

const lockInstallationStatusLabels: Record<string, string> = {
  Confirmed: 'تأیید شده',
  Unconfirmed: 'تأیید نشده',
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

function CustomerInfo({ customer, canManage, editingCustomer, onEdit, onCancel, onSaved }: { customer: CustomerDraft & { id: string }; canManage: boolean; editingCustomer: (CustomerDraft & { id: string }) | null; onEdit: () => void; onCancel: () => void; onSaved: () => void }) {
  if (editingCustomer) {
    return <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>
      <CustomerForm initial={editingCustomer} onCancel={onCancel} onSaved={onSaved} />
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
    {canManage && <Button type="button" variant="outline" onClick={onEdit}><Pencil size={15} /> ویرایش اطلاعات مشتری</Button>}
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

export function CustomerProfile(props: Props) { return <CustomerProfileContent key={props.customerId} {...props} />; }

function CustomerProfileContent({ customerId, permissions, onBack, onOpenSetup, onOpenApprovals }: Props) {
  const canRead = permissions.includes('vendor.customers.read');
  const canManage = canRead && permissions.includes('vendor.customers.manage');
  const canManageInstallations = permissions.includes('vendor.installations.manage');
  const [tab, setTab] = useState<TabKey>('summary');
  const [customer, setCustomer] = useState<CustomerRecord | null>(null);
  const [error, setError] = useState('');
  const [reload, setReload] = useState(0);
  const [customerLoading, setCustomerLoading] = useState(true);
  const [editingCustomer, setEditingCustomer] = useState<(CustomerDraft & { id: string }) | null>(null);
  const [statusTarget, setStatusTarget] = useState<CustomerStatusTarget | null>(null);
  const [retainedApproval, setRetainedApproval] = useState<CustomerStatusApproval | null>(null);
  const [notice, setNotice] = useState('');
  const statusGenerationRef = useRef(0);
  const [statusGeneration, setStatusGeneration] = useState(0);
  const tabRefs = useRef<Record<string, HTMLButtonElement | null>>({});

  useEffect(() => {
    if (!canRead) return;
    let active = true;
    setError('');
    getJson<CustomerRecord>(`/api/vendor/customers/${encodeURIComponent(customerId)}`,
      status => (status === 404 ? 'مشتری موردنظر یافت نشد.' : commonStatusMessage(status) ?? 'دریافت اطلاعات مشتری ناموفق بود.'))
      .then(next => { if (active) setCustomer(next); })
      .catch(reason => { if (active) setError(reason instanceof Error ? reason.message : 'دریافت اطلاعات مشتری ناموفق بود.'); })
      .finally(() => { if (active) setCustomerLoading(false); });
    return () => { active = false; };
  }, [canRead, customerId, reload]);

  useEffect(() => {
    if (canManage && permissions.includes('vendor.approvals.request')) return;
    statusGenerationRef.current += 1;
    setStatusGeneration(statusGenerationRef.current);
    setStatusTarget(null);
  }, [canManage, permissions.includes('vendor.approvals.request')]);

  function closeStatus() {
    const next = ++statusGenerationRef.current;
    setStatusGeneration(next);
    setStatusTarget(null);
  }
  function refreshCustomer() {
    setCustomerLoading(true);
    setReload(value => value + 1);
  }
  async function deleteCustomer() {
    if (!customer?.rowVersion) return;
    const result = await confirmAndDeleteCustomer(customer.id, customer.displayName, customer.rowVersion);
    if (!result) return;
    if (result.deleted) onBack();
    else {
      if (result.unknown) refreshCustomer();
      setNotice(result.message);
    }
  }
  async function confirmInstallation() {
    if (!customer?.rowVersion) return;
    const result = await confirmLockInstallation(customer.id, customer.displayName, customer.rowVersion);
    if (!result) return;
    if (result.confirmed) {
      setNotice(result.message);
      refreshCustomer();
    } else {
      if (result.unknown) refreshCustomer();
      setNotice(result.message);
    }
  }
  function openStatus() {
    if (!customer || !customer.rowVersion || !customer.status || editingCustomer || customerLoading || error) return;
    const next = ++statusGenerationRef.current;
    setStatusGeneration(next);
    setNotice('');
    setStatusTarget({ id: customer.id, displayName: customer.displayName, customerNumber: customer.customerNumber, status: customer.status, rowVersion: customer.rowVersion });
  }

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

  return <section className="space-y-5" dir="rtl" aria-labelledby="customer-profile-title">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <span className="eyebrow">پروندهٔ مشتری</span>
        <h1 id="customer-profile-title" className="mt-1 text-2xl font-bold text-[#193b57]">{title}</h1>
        {customer && <p className="mt-1 text-sm text-muted-foreground">
          <bdi dir="ltr" className="font-mono">{customer.customerNumber}</bdi> · {customerTypeLabel(customer.customerType)} · وضعیت مشتری: {customer.status === 'Suspended' ? 'غیرفعال' : labelOf(STATUS_LABELS, customer.status)} · وضعیت نصب قفل: {labelOf(lockInstallationStatusLabels, customer.lockInstallationStatus ?? 'Unconfirmed')}
        </p>}
      </div>
      <div className="flex flex-wrap gap-2">
        {canManage && permissions.includes('vendor.approvals.request') && customer && (customer.status === 'Active' || customer.status === 'Suspended') &&
          <Button type="button" variant="outline" disabled={!customer.rowVersion || Boolean(statusTarget) || Boolean(editingCustomer) || customerLoading || Boolean(error)} onClick={openStatus}>{customer.status === 'Active' ? 'غیرفعال‌کردن مشتری' : 'فعال‌کردن مجدد مشتری'}</Button>}
        {canManageInstallations && customer?.rowVersion && customer.lockInstallationStatus !== 'Confirmed' && customer.lockInstallationEvidencePresent === true &&
          <Button type="button" disabled={Boolean(editingCustomer) || Boolean(statusTarget) || customerLoading || Boolean(error)} onClick={() => void confirmInstallation()}>تأیید نصب قفل</Button>}
        {canRead && customer && <Button type="button" variant="outline" disabled={Boolean(editingCustomer) || Boolean(statusTarget) || customerLoading} onClick={refreshCustomer}>تازه‌سازی اطلاعات مشتری</Button>}
        {canManage && customer?.rowVersion && <Button type="button" variant="outline" disabled={customer.lockInstallationStatus === 'Confirmed' || Boolean(editingCustomer) || Boolean(statusTarget) || customerLoading || Boolean(error)} {...(customer.lockInstallationStatus === 'Confirmed' ? { title: 'نصب قفل این مشتری تأیید شده است و امکان حذف آن وجود ندارد.' } : {})} onClick={() => void deleteCustomer()}>حذف مشتری</Button>}
        <Button type="button" variant="outline" onClick={onBack}><ArrowRight size={16} /> بازگشت به فهرست مشتریان</Button>
      </div>
    </div>
    {!canRead && <p role="alert" className="text-sm text-destructive">مجوز مشاهدهٔ مشتریان برای این صفحه لازم است.</p>}
    {customerLoading && customer && <p role="status" className="text-sm">در حال دریافت آخرین وضعیت مشتری…</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {error && <div role="alert" className="text-sm text-destructive"><p>{error}</p><Button type="button" variant="outline" onClick={refreshCustomer}>تلاش دوباره</Button></div>}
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
        {tab === 'summary' && <CustomerSummary customerId={customerId} canManage={canManage}
          onContinueSetup={setupId => onOpenSetup({ setupId, customerId })} onStartSetup={() => onOpenSetup({ customerId })} />}
        <div hidden={tab === 'summary'}><Card><CardContent className="pt-4">
          {customer && <div hidden={tab !== 'info'}><CustomerInfo customer={customer} canManage={canManage && !statusTarget && !customerLoading && !error} editingCustomer={editingCustomer} onEdit={() => { if (!customerLoading && !error && !statusTarget) setEditingCustomer(customer); }} onCancel={() => setEditingCustomer(null)} onSaved={() => { setEditingCustomer(null); refreshCustomer(); }} /></div>}
          {tab === 'info' && (!customer
            && !error && <p role="status" className="text-sm text-muted-foreground">در حال دریافت…</p>)}
          {(tab === 'contracts' || tab === 'licenses' || tab === 'installations') && <RelatedList kind={tab} customerId={customerId} permissions={permissions} />}
          {tab === 'setup' && <SetupHistory customerId={customerId} canManage={canManage} onOpenSetup={onOpenSetup} />}
        </CardContent></Card></div>
      </div>
      <p className="text-xs leading-6 text-muted-foreground">
        تاریخچه و عملیات تمدید و ابطال در این پرونده در دسترس نیستند؛ رویدادها در سرور ثبت می‌شوند.
      </p>
    </>}
    <CustomerStatusDialog customer={canManage && permissions.includes('vendor.approvals.request') ? statusTarget : null}
      generation={statusGeneration} retainedApproval={retainedApproval} onClose={closeStatus}
      {...(permissions.includes('vendor.approvals.read') && onOpenApprovals ? { onOpenApprovals } : {})}
      onApprovalRetained={(id, approval) => { if (id === customerId) setRetainedApproval(approval); }}
      onCustomerChanged={id => { if (id === customerId) refreshCustomer(); }}
      onCompleted={(message, id, generation) => {
        if (id !== customerId || generation !== statusGenerationRef.current) return;
        setNotice(message);
        closeStatus();
      }} />
  </section>;
}

export default CustomerProfile;
