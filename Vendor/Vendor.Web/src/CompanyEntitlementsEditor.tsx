import { useRef } from 'react';
import { Button } from '@/components/ui/button';
import { toPersianDigits } from '@/lib/persian';
import {
  CapabilityControls, FEATURE_CATALOG, LICENSE_MODULE_OPTIONS, ModuleSelectionPanel,
  catalogEntry, emptyFeatureDraft,
  type FeatureDraft, type FeatureType,
} from './components/license/ModuleSelectionPanel';

export type { FeatureDraft, FeatureType };

export type CompanyFeature = {
  code: string;
  type: FeatureType;
  enabled?: boolean | null;
  maxCount?: number | null;
  enumValue?: string | null;
};

/** Shape of a company entitlement inside the API response. */
export type CompanyEntitlementResponse = {
  companyReference: string;
  descriptor: string;
  modules?: string[] | null;
  maxUsers?: number | null;
  features?: CompanyFeature[] | null;
  subjectReference?: string | null;
};

/** Shape of a company entitlement inside create/update request bodies. */
export type CompanyEntitlementRequest = {
  companyReference?: string;
  descriptor: string;
  modules: string[];
  maxUsers: number;
  features: CompanyFeature[];
  subjectReference?: string;
};

export type CompanyDraft = {
  key: string;
  companyReference?: string;
  descriptor: string;
  modules: string[];
  maxUsers: string;
  features: FeatureDraft[];
  subjectReference?: string;
};

/** The six commercial modules as the company-scoped editors need them (code + label). */
export const companyModuleOptions = LICENSE_MODULE_OPTIONS.map(({ code, label }) => ({ code, label }));

/** Re-export of the shared capability catalog (single source for v2 and v3). */
export const featureCatalog = FEATURE_CATALOG;

const descriptorMaxLength = 200;
const maxUsersLimit = 1_000_000;
// eslint-disable-next-line no-control-regex
const controlChars = /[\u0000-\u001F\u007F-\u009F]/;

function moduleLabel(code: string) {
  return companyModuleOptions.find(option => option.code === code)?.label ?? code;
}

export function companiesFromResponse(
  companies: CompanyEntitlementResponse[], nextKey: () => string,
): CompanyDraft[] {
  return companies.map(company => ({
    key: nextKey(),
    companyReference: company.companyReference,
    descriptor: company.descriptor ?? '',
    modules: Array.isArray(company.modules) ? [...company.modules] : [],
    maxUsers: company.maxUsers == null ? '' : String(company.maxUsers),
    ...(company.subjectReference ? { subjectReference: company.subjectReference } : {}),
    features: (Array.isArray(company.features) ? company.features : []).map(feature => ({
      code: feature.code,
      type: catalogEntry(feature.code)?.type ?? feature.type,
      enabled: feature.enabled === true,
      maxCount: feature.maxCount == null ? '' : String(feature.maxCount),
      enumValue: feature.enumValue ?? '',
    })),
  }));
}

function parsePositiveInteger(value: string): number | null {
  const trimmed = value.trim();
  if (!/^\d+$/.test(trimmed)) return null;
  const parsed = Number(trimmed);
  return Number.isSafeInteger(parsed) ? parsed : null;
}

/** Returns a Persian message for the first problem found, or the request payload. */
export function buildCompanyPayload(
  companies: CompanyDraft[],
  requireSubject = false,
  subjects?: readonly { subjectReference?: string; modules: readonly string[] }[],
): { error: string } | { companies: CompanyEntitlementRequest[] } {
  if (companies.length === 0 && !requireSubject) return { error: 'برای لایسنس شرکت‌محور حداقل یک شرکت لازم است.' };
  const result: CompanyEntitlementRequest[] = [];
  for (const [index, company] of companies.entries()) {
    const row = `شرکت ${index + 1}`;
    // The descriptor is only a label on the lock file; a blank one gets the row name.
    const descriptor = company.descriptor.trim() || row;
    const subjectReference = company.subjectReference?.trim() ?? '';
    if (requireSubject && !subjectReference) {
      return { error: `${row}: Subject مالک این Company را انتخاب کنید.` };
    }
    if (requireSubject && subjects) {
      const owner = subjects.find(subject => subject.subjectReference === subjectReference);
      if (!owner) return { error: `${row}: Subject مالک Company معتبر نیست.` };
      const unavailable = company.modules.filter(code => !owner.modules.includes(code));
      if (unavailable.length > 0) {
        return { error: `${row}: ماژول‌های تخصیص‌یافته باید در خرید Subject مالک نیز وجود داشته باشند.` };
      }
    }
    if (descriptor.length > descriptorMaxLength || controlChars.test(descriptor)) {
      return { error: `${row}: شناسه توصیفی باید حداکثر ${descriptorMaxLength} نویسه و بدون نویسه کنترلی.` };
    }
    const maxUsers = parsePositiveInteger(company.maxUsers);
    if (maxUsers === null || maxUsers < 1 || maxUsers > maxUsersLimit) {
      return { error: `${row}: حداکثر کاربر باید عدد صحیح بین ۱ تا ۱٬۰۰۰٬۰۰۰ باشد.` };
    }
    if (new Set(company.modules).size !== company.modules.length ||
        company.modules.some(code => !companyModuleOptions.some(option => option.code === code))) {
      return { error: `${row}: ماژول‌های انتخاب‌شده معتبر نیست.` };
    }
    if (new Set(company.features.map(feature => feature.code)).size !== company.features.length) {
      return { error: `${row}: قابلیت تکراری مجاز نیست.` };
    }
    const features: CompanyFeature[] = [];
    for (const feature of company.features) {
      const entry = catalogEntry(feature.code);
      if (!entry) return { error: `${row}: قابلیت ${feature.code} در فهرست مجاز نیست.` };
      if (!company.modules.includes(entry.module)) {
        return { error: `${row}: قابلیت ${entry.label} به ماژول ${moduleLabel(entry.module)} نیاز دارد؛ ابتدا آن ماژول را انتخاب کنید.` };
      }
      if (entry.type === 'max_count') {
        const maxCount = parsePositiveInteger(feature.maxCount);
        if (maxCount === null || maxCount < 1) {
          return { error: `${row}: سقف «${entry.label}» باید عدد صحیح مثبت باشد.` };
        }
        features.push({ code: entry.code, type: 'max_count', maxCount });
      } else {
        features.push({ code: entry.code, type: 'enabled', enabled: feature.enabled });
      }
    }
    result.push({
      ...(company.companyReference ? { companyReference: company.companyReference } : {}),
      ...(subjectReference ? { subjectReference } : {}),
      descriptor,
      modules: company.modules,
      maxUsers,
      features,
    });
  }
  return { companies: result };
}

const inputClass = 'h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50';

export function CompanyEntitlementsReadOnly({ companies }: { companies: CompanyEntitlementResponse[] }) {
  return <section aria-labelledby="license-companies-readonly-title" className="space-y-3 rounded-md border border-input p-3">
    <h3 id="license-companies-readonly-title" className="text-sm font-semibold">شرکت‌های لایسنس (فقط‌خواندنی)</h3>
    <p className="text-xs leading-6 text-muted-foreground">
      شناسه توصیفی فقط برای شناسایی توسط اپراتور است و هیچ مفهوم مالکیتی ندارد. مجوزهای نهایی هر شرکت فقط در محتوای امضاشده نگهداری می‌شود.
    </p>
    <ul className="space-y-2">
      {companies.map(company => <li key={company.companyReference} className="rounded-md border border-input bg-muted/40 p-2 text-sm">
        <div dir="auto">{company.descriptor}</div>
        <div className="text-xs text-muted-foreground">شناسه مرجع (opaque، تولیدشده توسط Vendor):</div>
        <code dir="ltr" className="block select-all break-all text-left text-xs">{company.companyReference}</code>
        {company.subjectReference && <div className="mt-1 text-xs text-muted-foreground" dir="ltr">Subject: {company.subjectReference}</div>}
      </li>)}
    </ul>
  </section>;
}

type EditorProps = {
  companies: CompanyDraft[];
  onChange: (next: CompanyDraft[]) => void;
  disabled: boolean;
  maxCompanies: number | null;
  /**
   * Initial per-company user limit for newly added companies; comes from the license plan
   * (`license-defaults`) so the first value is never an arbitrary literal. Falls back to 1 when
   * the plan is unavailable (e.g. offline/legacy flows).
   */
  defaultMaxUsers?: number;
  /**
   * Blocks only the add-company action (not the whole editor) — the create form sets it while
   * `license-defaults` is still loading so a row is never seeded with the fallback user limit
   * instead of the plan's configured default.
   */
  addDisabled?: boolean;
  /** v3 ownership selector; omitted for the legacy v2 company-scoped editor. */
  subjects?: ReadonlyArray<{ value: string; label: string; modules?: readonly string[] }>;
  requireSubject?: boolean;
};

export function CompanyEntitlementsEditor({
  companies, onChange, disabled, maxCompanies, defaultMaxUsers = 1, addDisabled = false,
  subjects = [], requireSubject = false,
}: EditorProps) {
  const counter = useRef(0);

  function newKey() {
    // A restored draft may already carry new-company-N keys; the allocator must never hand
    // out a key that is still in use (key-based update/remove would then hit two rows).
    let candidate = '';
    do {
      counter.current += 1;
      candidate = `new-company-${counter.current}`;
    } while (companies.some(company => company.key === candidate));
    return candidate;
  }

  function ownedModules(subjectReference: string | undefined): readonly string[] | null {
    if (!requireSubject) return null;
    const subject = subjects.find(item => item.value === (subjectReference ?? ''));
    return subject?.modules ?? null;
  }

  function update(key: string, patch: Partial<CompanyDraft>) {
    onChange(companies.map(company => {
      if (company.key !== key) return company;
      const merged = { ...company, ...patch };
      // Keep the operator's draft when changing owners. Unavailable checked modules remain
      // removable in the panel, and buildCompanyPayload rejects any allocation not purchased
      // by the selected Subject before a v3 request can be sent.
      return merged;
    }));
  }

  function updateFeature(key: string, code: string, patch: Partial<FeatureDraft>) {
    onChange(companies.map(company => company.key === key
      ? { ...company, features: company.features.map(feature => feature.code === code ? { ...feature, ...patch } : feature) }
      : company));
  }

  /** Applies the panel's next module selection; unchecking a module also removes its capabilities. */
  function setModules(key: string, next: readonly string[]) {
    const current = companies.find(company => company.key === key)?.modules ?? [];
    const removed = current.filter(code => !next.includes(code));
    onChange(companies.map(company => {
      if (company.key !== key) return company;
      return {
        ...company,
        modules: [...next],
        features: removed.length === 0
          ? company.features
          : company.features.filter(feature => !removed.includes(catalogEntry(feature.code)?.module ?? '')),
      };
    }));
  }

  function addFeature(key: string, code: string) {
    const entry = catalogEntry(code);
    if (!entry) return;
    onChange(companies.map(company => company.key === key && !company.features.some(feature => feature.code === code)
      ? { ...company, features: [...company.features, emptyFeatureDraft(entry)] }
      : company));
  }

  function removeFeature(key: string, code: string) {
    onChange(companies.map(company => company.key === key
      ? { ...company, features: company.features.filter(feature => feature.code !== code) }
      : company));
  }

  const addCompanyButton = (
    <Button type="button" size="sm" variant="outline" disabled={disabled || addDisabled}
      onClick={() => onChange([...companies, {
        key: newKey(), descriptor: '', modules: [], maxUsers: String(defaultMaxUsers), features: [],
        ...(requireSubject ? { subjectReference: '' } : {}),
      }])}>
      افزودن شرکت
    </Button>
  );

  return <section aria-labelledby="license-companies-title" className="space-y-3 rounded-md border border-input p-3 md:col-span-2">
    <h3 id="license-companies-title" className="text-sm font-semibold">شرکت‌های لایسنس</h3>
    <p className="text-xs leading-6 text-muted-foreground">
      شناسه توصیفی فقط برای شناسایی توسط اپراتور است و هیچ مفهوم مالکیتی ندارد. شناسه مرجع پس از ذخیره توسط Vendor تولید می‌شود.
    </p>
    {maxCompanies !== null && companies.length > maxCompanies && (
      <p role="status" className="text-xs leading-6 text-amber-700">
        تعداد شرکت‌ها از «حداکثر شرکت» ({maxCompanies}) بیشتر است؛ سرور این درخواست را رد خواهد کرد.
      </p>
    )}
    {companies.length === 0 && (
      <div className="space-y-2 rounded-md border border-dashed border-input p-4 text-center">
        <p className="text-sm font-medium text-foreground">ماژول‌ها و قابلیت‌های هر شرکت، داخل کارت همان شرکت انتخاب می‌شوند.</p>
        <p className="text-xs leading-6 text-muted-foreground">
          هنوز شرکتی اضافه نشده است؛ برای انتخاب ماژول‌ها ابتدا یک شرکت اضافه کنید. این انتخاب‌ها در سطح نصب ثبت نمی‌شوند و مالکیت هر انتخاب فقط برای همان شرکت است.
        </p>
        {addCompanyButton}
      </div>
    )}
    {companies.map((company, index) => {
      const id = company.key;
      const entityLabel = `شرکت ${index + 1}`;
      const purchased = ownedModules(company.subjectReference);
      return <fieldset key={company.key} className="space-y-3 rounded-md border border-input bg-muted/20 p-3" disabled={disabled}>
        <legend className="px-1 text-sm font-medium">شرکت {index + 1}</legend>
        {company.companyReference && <div className="space-y-1">
          <span className="text-xs text-muted-foreground">شناسه مرجع (opaque، تولیدشده توسط Vendor)</span>
          <code dir="ltr" className="block select-all break-all text-left text-xs">{company.companyReference}</code>
        </div>}
        {requireSubject && <div className="space-y-2">
          <label htmlFor={`${id}-subject`} className="text-sm font-medium">Subject مالک Company {index + 1}</label>
          <select id={`${id}-subject`} className={inputClass} value={company.subjectReference ?? ''}
            onChange={event => update(company.key, { subjectReference: event.target.value })}>
            <option value="">انتخاب Subject…</option>
            {subjects.map(subject => <option key={subject.value} value={subject.value}>{subject.label}</option>)}
          </select>
        </div>}
        <div className="grid gap-3 md:grid-cols-2">
          <div className="space-y-2">
            <label htmlFor={`${id}-descriptor`} className="text-sm font-medium">شناسه توصیفی شرکت {index + 1}</label>
            <input id={`${id}-descriptor`} maxLength={descriptorMaxLength} autoComplete="off" dir="auto" placeholder="اختیاری"
              className={inputClass} value={company.descriptor}
              onChange={event => update(company.key, { descriptor: event.target.value })} />
          </div>
          <div className="space-y-2">
            <label htmlFor={`${id}-max-users`} className="text-sm font-medium">حداکثر کاربر شرکت {index + 1}</label>
            <input id={`${id}-max-users`} type="number" inputMode="numeric" aria-required="true" className={inputClass}
              value={company.maxUsers} onChange={event => update(company.key, { maxUsers: event.target.value })} />
          </div>
        </div>
        <ModuleSelectionPanel
          title={`ماژول‌ها و قابلیت‌های مستقل ${entityLabel}`}
          description="ماژول‌های این شرکت را انتخاب کنید؛ قابلیت‌های مستقل هر ماژول در پنل مقابل به همین شرکت افزوده می‌شوند."
          listTitle="ماژول‌های این شرکت"
          listHint="هر شرکت مالکیت مستقل انتخاب‌های خودش را دارد؛ انتخابی بین شرکت‌ها به ارث نمی‌رود."
          capabilityTitle="قابلیت‌های مستقل"
          capabilityHint="قابلیت‌های مستقل، جدا از خودِ ماژول خریداری یا فعال می‌شوند."
          selected={company.modules}
          onChange={next => setModules(company.key, next)}
          disabled={disabled}
          moduleName={option => `${option.label} — ${entityLabel}`}
          viewName={option => `نمایش قابلیت‌های ${option.label} — ${entityLabel}`}
          unavailableReason={option => {
            if (purchased === null) {
              return requireSubject ? 'برای انتخاب این ماژول، ابتدا Subject مالک این شرکت را انتخاب کنید.' : null;
            }
            return purchased.includes(option.code) ? null : 'این ماژول در خرید Subject مالک این شرکت نیست.';
          }}
          emptyCapabilityTitle="ابتدا یک ماژول را انتخاب کنید"
          emptyCapabilityBody="با انتخاب هر ماژول، قابلیت‌های مستقل آن در این بخش نمایش داده می‌شوند."
          countLabel={count => `${toPersianDigits(count)} ماژول انتخاب‌شده`}
          className="space-y-3"
          renderCapabilities={active => (
            <CapabilityControls
              activeModule={active.code}
              features={company.features}
              entityLabel={entityLabel}
              disabled={disabled}
              onAdd={code => addFeature(company.key, code)}
              onPatch={(code, patch) => updateFeature(company.key, code, patch)}
              onRemove={code => removeFeature(company.key, code)}
            />
          )}
        />
        <Button type="button" size="sm" variant="outline" aria-label={`حذف شرکت ${index + 1}`}
          onClick={() => onChange(companies.filter(item => item.key !== company.key))}>حذف شرکت</Button>
      </fieldset>;
    })}
    {companies.length > 0 && addCompanyButton}
  </section>;
}
