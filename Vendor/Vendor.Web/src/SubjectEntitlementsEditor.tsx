import { useEffect, useRef, useState } from 'react';
import { Button } from '@/components/ui/button';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { toPersianDigits } from '@/lib/persian';
import {
  CapabilityControls, ModuleSelectionPanel, catalogEntry, emptyFeatureDraft,
} from './components/license/ModuleSelectionPanel';
import {
  CompanyEntitlementsEditor, featureCatalog, companyModuleOptions,
  type CompanyDraft, type CompanyFeature, type FeatureDraft,
} from './CompanyEntitlementsEditor';

export type SubjectKind = 'legal' | 'individual';
export type SubjectTermDates = {
  accessUntil: string;
  supportUntil: string;
  updatesUntil: string;
  supportUntilSpecified: boolean;
  updatesUntilSpecified: boolean;
};
export type SubjectDraft = {
  key: string;
  subjectReference?: string;
  subjectKind: SubjectKind;
  descriptor: string;
  modules: string[];
  moduleTerms: Record<string, SubjectTermDates>;
  features: FeatureDraft[];
};
export type SubjectResponse = {
  id: string;
  customerId: string;
  subjectReference: string;
  subjectKind: SubjectKind;
  descriptor: string | null;
  status: string;
  createdAtUtc: string;
  rowVersion: string;
  modules?: string[] | null;
  moduleTerms?: Array<{
    code: string;
    accessUntilUtc?: string | null;
    supportUntilUtc?: string | null;
    updatesUntilUtc?: string | null;
    supportUntilSpecified?: boolean;
    updatesUntilSpecified?: boolean;
  }> | null;
  features?: CompanyFeature[] | null;
};
export type SubjectEntitlementRequest = {
  subjectReference: string;
  subjectKind: SubjectKind;
  descriptor: string;
  modules: string[];
  moduleTerms: Array<{
    code: string;
    accessUntilUtc?: string | null;
    supportUntilUtc?: string | null;
    updatesUntilUtc?: string | null;
    accessUntilSpecified?: boolean;
    supportUntilSpecified?: boolean;
    updatesUntilSpecified?: boolean;
  }>;
  features?: CompanyFeature[] | null;
};

type PageResponse<T> = { items: T[]; hasNextPage: boolean; totalCount?: number };
type Props = {
  customerId: string;
  subjects: SubjectDraft[];
  companies: CompanyDraft[];
  onSubjectsChange: (next: SubjectDraft[]) => void;
  onCompaniesChange: (next: CompanyDraft[]) => void;
  deploymentModel: 'dedicated' | 'cloud' | null;
  disabled: boolean;
  maxCompanies: number | null;
  defaultMaxUsers?: number;
  onValidityChange?: (valid: boolean) => void;
};

const inputClass = 'h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50';
const emptyTerm = (): SubjectTermDates => ({
  accessUntil: '', supportUntil: '', updatesUntil: '', supportUntilSpecified: false, updatesUntilSpecified: false,
});

function utcDate(value: string): string | null {
  if (!value) return null;
  const parsed = new Date(`${value}T00:00:00.000Z`);
  return Number.isNaN(parsed.getTime()) ? null : parsed.toISOString();
}

function moduleLabel(code: string) {
  return companyModuleOptions.find(option => option.code === code)?.label ?? code;
}

export function subjectsFromResponse(subjects: SubjectResponse[], nextKey: () => string): SubjectDraft[] {
  return subjects.map(subject => ({
    key: nextKey(),
    subjectReference: subject.subjectReference,
    subjectKind: subject.subjectKind,
    descriptor: subject.descriptor ?? '',
    modules: Array.isArray(subject.modules) ? [...subject.modules] : [],
    moduleTerms: Object.fromEntries((subject.moduleTerms ?? []).map(term => [term.code, {
      accessUntil: term.accessUntilUtc?.slice(0, 10) ?? '',
      supportUntil: term.supportUntilUtc?.slice(0, 10) ?? '',
      updatesUntil: term.updatesUntilUtc?.slice(0, 10) ?? '',
      supportUntilSpecified: term.supportUntilSpecified === true,
      updatesUntilSpecified: term.updatesUntilSpecified === true,
    }])),
    features: (Array.isArray(subject.features) ? subject.features : []).map(feature => ({
      code: feature.code,
      type: featureCatalog.find(entry => entry.code === feature.code)?.type ?? feature.type,
      enabled: feature.enabled === true,
      maxCount: feature.maxCount == null ? '' : String(feature.maxCount),
      enumValue: feature.enumValue ?? '',
    })),
  }));
}

/** Builds the explicit v3 Subject section; the server remains authoritative for all validation. */
export function buildSubjectPayload(
  subjects: SubjectDraft[], deploymentModel: 'dedicated' | 'cloud' | null,
): { error: string } | { subjects: SubjectEntitlementRequest[] } {
  if (!deploymentModel) return { error: 'برای مجوز Subjectمحور، نصب دارای DeploymentType معتبر انتخاب کنید.' };
  if (subjects.length === 0) return { error: 'حداقل یک Subject خریداری‌شده لازم است.' };
  if (new Set(subjects.map(subject => subject.subjectReference)).size !== subjects.length) {
    return { error: 'Subject تکراری در فهرست مجاز نیست.' };
  }
  const result: SubjectEntitlementRequest[] = [];
  for (const [index, subject] of subjects.entries()) {
    const row = `Subject ${index + 1}`;
    const reference = subject.subjectReference?.trim() ?? '';
    const descriptor = subject.descriptor.trim() || row;
    if (!reference || !['legal', 'individual'].includes(subject.subjectKind)) {
      return { error: `${row}: Subject ذخیره‌شده معتبر نیست؛ فهرست را تازه‌سازی کنید.` };
    }
    if (descriptor.length > 200 || /[\u0000-\u001F\u007F-\u009F]/.test(descriptor)) {
      return { error: `${row}: شناسه توصیفی باید حداکثر ۲۰۰ نویسه و بدون نویسه کنترلی.` };
    }
    // An individual Subject may be registered with modules=[] and no Company before its
    // accounting scope exists (D-137/B10). This is a valid Draft/payload shape, not a grant
    // of runtime access; any Company allocation still has to be a subset of purchased rights.
    if (new Set(subject.modules).size !== subject.modules.length ||
        subject.modules.some(code => !companyModuleOptions.some(option => option.code === code))) {
      return { error: `${row}: ماژول‌های خریداری‌شده معتبر نیست.` };
    }
    const moduleTerms: SubjectEntitlementRequest['moduleTerms'] = [];
    for (const code of subject.modules) {
      const term = subject.moduleTerms[code] ?? emptyTerm();
      if (deploymentModel === 'cloud') {
        const accessUntilUtc = utcDate(term.accessUntil);
        if (!accessUntilUtc) return { error: `${row}: تاریخ پایان دسترسی ماژول ${moduleLabel(code)} الزامی است.` };
        const cloudTerm: SubjectEntitlementRequest['moduleTerms'][number] = {
          code, accessUntilUtc, accessUntilSpecified: true,
        };
        // Preserve optional Cloud service dates (including an explicit null) instead of silently
        // dropping them. If supplied they must equal accessUntil; the server validates that rule.
        if (term.supportUntil || term.supportUntilSpecified) {
          cloudTerm.supportUntilUtc = utcDate(term.supportUntil);
          cloudTerm.supportUntilSpecified = true;
        }
        if (term.updatesUntil || term.updatesUntilSpecified) {
          cloudTerm.updatesUntilUtc = utcDate(term.updatesUntil);
          cloudTerm.updatesUntilSpecified = true;
        }
        moduleTerms.push(cloudTerm);
      } else {
        moduleTerms.push({
          code,
          supportUntilUtc: utcDate(term.supportUntil),
          updatesUntilUtc: utcDate(term.updatesUntil),
          supportUntilSpecified: true,
          updatesUntilSpecified: true,
        });
      }
    }
    if (new Set(subject.features.map(feature => feature.code)).size !== subject.features.length) {
      return { error: `${row}: قابلیت تکراری مجاز نیست.` };
    }
    const features: NonNullable<SubjectEntitlementRequest['features']> = [];
    for (const feature of subject.features) {
      const entry = featureCatalog.find(item => item.code === feature.code);
      if (!entry || !subject.modules.includes(entry.module)) {
        return { error: `${row}: قابلیت ${feature.code} به ماژول خریداری‌شدهٔ همان Subject نیاز دارد.` };
      }
      if (entry.type === 'max_count') {
        const maxCount = Number(feature.maxCount);
        if (!/^\d+$/.test(feature.maxCount) || !Number.isSafeInteger(maxCount) || maxCount < 1) {
          return { error: `${row}: سقف «${entry.label}» باید عدد صحیح مثبت باشد.` };
        }
        features.push({ code: entry.code, type: 'max_count', maxCount });
      } else {
        features.push({ code: entry.code, type: 'enabled', enabled: feature.enabled });
      }
    }
    result.push({ subjectReference: reference, subjectKind: subject.subjectKind, descriptor, modules: subject.modules, moduleTerms, features });
  }
  return { subjects: result };
}

export function validateSubjectCompanyCardinality(subjects: SubjectDraft[], companies: CompanyDraft[]): string | null {
  const byReference = new Map(subjects.map(subject => [subject.subjectReference, subject]));
  for (const company of companies) {
    if (!company.subjectReference || !byReference.has(company.subjectReference)) {
      return 'هر Company باید دقیقاً به یک Subject انتخاب‌شده تعلق داشته باشد.';
    }
  }
  for (const subject of subjects) {
    const count = companies.filter(company => company.subjectReference === subject.subjectReference).length;
    if (subject.subjectKind === 'legal' && count !== 1) {
      return `Subject حقوقی «${subject.descriptor || subject.subjectReference}» باید دقیقاً یک Company داشته باشد.`;
    }
  }
  return null;
}

export function SubjectEntitlementsEditor({
  customerId, subjects, companies, onSubjectsChange, onCompaniesChange,
  deploymentModel, disabled, maxCompanies, defaultMaxUsers = 1, onValidityChange,
}: Props) {
  const counter = useRef(0);
  const subjectsRef = useRef(subjects);
  subjectsRef.current = subjects;
  const customerRef = useRef(customerId);
  customerRef.current = customerId;
  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);
  const { hasInvalidDate, bind } = useDateFieldValidity();
  const validityCallbackRef = useRef(onValidityChange);
  validityCallbackRef.current = onValidityChange;
  useEffect(() => { validityCallbackRef.current?.(!hasInvalidDate); }, [hasInvalidDate]);
  useEffect(() => () => validityCallbackRef.current?.(true), []);
  const [available, setAvailable] = useState<SubjectResponse[]>([]);
  const [page, setPage] = useState(1);
  const [hasNextPage, setHasNextPage] = useState(false);
  const [totalCount, setTotalCount] = useState(0);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [kind, setKind] = useState<SubjectKind>('legal');
  const [descriptor, setDescriptor] = useState('');
  const [creating, setCreating] = useState(false);
  const [pendingExisting, setPendingExisting] = useState('');

  useEffect(() => {
    if (!customerId) { setAvailable([]); return; }
    let active = true;
    setLoading(true);
    setError('');
    fetch(`/api/vendor/license-subjects/?customerId=${encodeURIComponent(customerId)}&page=${page}&pageSize=100`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('دریافت فهرست Subjectها ناموفق بود.');
      const body = await response.json() as PageResponse<SubjectResponse>;
      if (!Array.isArray(body.items)) throw new Error('پاسخ فهرست Subjectها معتبر نیست.');
      if (!active) return;
      setAvailable(body.items.filter(item => item.status === 'Active'));
      setHasNextPage(body.hasNextPage === true);
      setTotalCount(body.totalCount ?? body.items.length);
    }).catch(reason => {
      if (active) { setAvailable([]); setError(reason instanceof Error ? reason.message : 'دریافت Subjectها ناموفق بود.'); }
    }).finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [customerId, page]);

  function nextKey(prefix: string) {
    let candidate = '';
    do { counter.current += 1; candidate = `${prefix}-${counter.current}`; }
    while (subjectsRef.current.some(subject => subject.key === candidate));
    return candidate;
  }

  function update(key: string, patch: Partial<SubjectDraft>) {
    onSubjectsChange(subjects.map(subject => subject.key === key ? { ...subject, ...patch } : subject));
  }

  function addExisting() {
    const stored = available.find(item => item.subjectReference === pendingExisting);
    if (!stored || subjects.some(subject => subject.subjectReference === stored.subjectReference)) return;
    onSubjectsChange([...subjects, {
      key: nextKey('saved-subject'), subjectReference: stored.subjectReference,
      subjectKind: stored.subjectKind, descriptor: stored.descriptor ?? '', modules: [], moduleTerms: {}, features: [],
    }]);
    setPendingExisting('');
  }

  function appendSubject(stored: SubjectResponse) {
    // The POST may finish after the operator changed another Subject or added a Company. Append
    // to the latest draft, never the subjects array captured when the request started. A response
    // belonging to an obsolete customer or unmounted editor must never enter the current draft.
    if (!mountedRef.current || stored.customerId !== customerRef.current ||
        subjectsRef.current.some(subject => subject.subjectReference === stored.subjectReference)) return;
    const next = [...subjectsRef.current, {
      key: nextKey('saved-subject'), subjectReference: stored.subjectReference,
      subjectKind: stored.subjectKind, descriptor: stored.descriptor ?? '', modules: [], moduleTerms: {}, features: [],
    }];
    subjectsRef.current = next;
    onSubjectsChange(next);
  }

  /** «شخص حقوقی», then «شخص حقوقی ۲», … so subjects without an own description stay distinguishable. */
  function defaultDescriptor(): string {
    const base = kind === 'legal' ? 'شخص حقوقی' : 'شخص حقیقی';
    const used = new Set([...available, ...subjects].map(item => item.descriptor));
    // Only one page is loaded: beyond it, numbering starts after every stored subject.
    const morePages = page > 1 || hasNextPage;
    let candidate = morePages ? `${base} ${(totalCount + 1).toLocaleString('fa-IR')}` : base;
    for (let number = morePages ? totalCount + 2 : 2; used.has(candidate); number++) candidate = `${base} ${number.toLocaleString('fa-IR')}`;
    return candidate;
  }

  async function createSubject() {
    if (disabled || creating || !customerId) return;
    setCreating(true);
    setError('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      if (!tokenResponse.ok) throw new Error('دریافت توکن امنیتی ناموفق بود.');
      const token = await tokenResponse.json() as { requestToken?: string };
      if (!token.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');
      if (!mountedRef.current || customerId !== customerRef.current) return;
      const response = await fetch('/api/vendor/license-subjects/', {
        method: 'POST', credentials: 'same-origin', cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token.requestToken },
        body: JSON.stringify({ customerId, subjectKind: kind, descriptor: descriptor.trim() || defaultDescriptor() }),
      });
      if (!response.ok) {
        let code = '';
        try { code = ((await response.json()) as { error?: string }).error ?? ''; } catch { /* generic */ }
        throw new Error(code === 'invalid_license_subject' ? 'نوع یا شناسهٔ Subject معتبر نیست.' : 'ثبت Subject ناموفق بود.');
      }
      const stored = await response.json() as SubjectResponse;
      if (!mountedRef.current || stored.customerId !== customerRef.current) return;
      setAvailable(current => [stored, ...current.filter(item => item.subjectReference !== stored.subjectReference)]);
      appendSubject(stored);
      setDescriptor('');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ثبت Subject ناموفق بود.');
    } finally { setCreating(false); }
  }

  function removeSubject(key: string) {
    const removed = subjects.find(subject => subject.key === key);
    onSubjectsChange(subjects.filter(subject => subject.key !== key));
    onCompaniesChange(companies.filter(company => company.subjectReference !== removed?.subjectReference));
  }

  function updateFeature(subjectKey: string, code: string, patch: Partial<FeatureDraft>) {
    const subject = subjects.find(item => item.key === subjectKey);
    if (!subject) return;
    update(subjectKey, { features: subject.features.map(feature => feature.code === code ? { ...feature, ...patch } : feature) });
  }

  /**
   * Applies the panel's next purchased-module selection for one Subject. Adding a module seeds its
   * period entry; unchecking a module removes its term, its capabilities, and the same module from
   * every Company allocated from this Subject (the allocation can never exceed the purchase; the
   * payload builders and the server re-validate this rule independently).
   */
  function setModules(subjectKey: string, next: readonly string[]) {
    const subject = subjects.find(item => item.key === subjectKey);
    if (!subject) return;
    const removed = subject.modules.filter(code => !next.includes(code));
    const moduleTerms = { ...subject.moduleTerms };
    for (const code of removed) delete moduleTerms[code];
    for (const code of next) moduleTerms[code] ??= emptyTerm();
    onSubjectsChange(subjects.map(item => item.key === subjectKey ? {
      ...item,
      modules: [...next],
      moduleTerms,
      features: removed.length === 0
        ? item.features
        : item.features.filter(feature => !removed.includes(catalogEntry(feature.code)?.module ?? '')),
    } : item));
    // Preserve Company draft allocations and capabilities. Checked-but-unavailable modules
    // remain explicitly removable; buildCompanyPayload blocks submission until the allocation
    // is purchased again by the owner or removed by the operator.
  }

  function addFeature(subjectKey: string, code: string) {
    const entry = catalogEntry(code);
    if (!entry) return;
    onSubjectsChange(subjects.map(subject => subject.key === subjectKey && !subject.features.some(feature => feature.code === code)
      ? { ...subject, features: [...subject.features, emptyFeatureDraft(entry)] }
      : subject));
  }

  function removeFeature(subjectKey: string, code: string) {
    onSubjectsChange(subjects.map(subject => subject.key === subjectKey
      ? { ...subject, features: subject.features.filter(feature => feature.code !== code) }
      : subject));
  }

  const selectedReferences = new Set(subjects.map(subject => subject.subjectReference));
  const subjectOptions = [
    ...subjects.map(subject => ({
      value: subject.subjectReference ?? '',
      label: `${subject.descriptor || subject.subjectReference} (${subject.subjectKind})`,
      modules: subject.modules,
    })),
    ...available.filter(item => !selectedReferences.has(item.subjectReference)).map(item => ({
      value: item.subjectReference,
      label: `${item.descriptor || item.subjectReference} (${item.subjectKind})`,
      modules: (item.modules ?? []) as readonly string[],
    })),
  ].filter(option => option.value);

  return <section aria-labelledby="license-subjects-title" className="space-y-4 rounded-md border border-input p-3 md:col-span-2">
    <div className="space-y-1">
      <h3 id="license-subjects-title" className="text-sm font-semibold">Subjectهای خریداری‌شده (v3)</h3>
      <p className="text-xs leading-6 text-muted-foreground">
        Subject حقوقی باید دقیقاً یک Company داشته باشد؛ Subject حقیقی می‌تواند صفر یا چند Company داشته باشد. هیچ ارث‌بری یا انتقال خودکاری وجود ندارد.
      </p>
    </div>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    <div className="grid gap-3 rounded-md bg-muted/30 p-3 md:grid-cols-[1fr_2fr_auto]">
      <label className="space-y-1 text-sm">
        <span>نوع Subject جدید</span>
        <select className={inputClass} value={kind} onChange={event => setKind(event.target.value as SubjectKind)} disabled={disabled || creating}>
          <option value="legal">حقوقی (legal)</option>
          <option value="individual">حقیقی (individual)</option>
        </select>
      </label>
      <label className="space-y-1 text-sm">
        <span>شناسه توصیفی Subject جدید</span>
        <input className={inputClass} maxLength={200} placeholder="اختیاری" value={descriptor} onChange={event => setDescriptor(event.target.value)} disabled={disabled || creating} />
      </label>
      <Button type="button" variant="outline" disabled={disabled || creating || !customerId} onClick={createSubject}>
        {creating ? 'در حال ثبت…' : 'ثبت Subject'}
      </Button>
    </div>
    <div className="flex flex-wrap items-end gap-2">
      <label className="min-w-64 flex-1 space-y-1 text-sm">
        <span>افزودن Subject ذخیره‌شده</span>
        <select className={inputClass} value={pendingExisting} onChange={event => setPendingExisting(event.target.value)} disabled={disabled}>
          <option value="">انتخاب Subject…</option>
          {available.filter(item => !selectedReferences.has(item.subjectReference)).map(item => (
            <option key={item.subjectReference} value={item.subjectReference}>{item.descriptor || item.subjectReference} ({item.subjectKind})</option>
          ))}
        </select>
      </label>
      <Button type="button" size="sm" variant="outline" disabled={disabled || !pendingExisting} onClick={addExisting}>افزودن به لایسنس</Button>
      <Button type="button" size="sm" variant="ghost" disabled={disabled || loading || page === 1} onClick={() => setPage(current => current - 1)}>قبلی</Button>
      <Button type="button" size="sm" variant="ghost" disabled={disabled || loading || !hasNextPage} onClick={() => setPage(current => current + 1)}>بعدی</Button>
    </div>
    {subjects.length === 0 && (
      <div className="space-y-2 rounded-md border border-dashed border-input p-4 text-center">
        <p className="text-sm font-medium text-foreground">ماژول‌های خریداری‌شده و قابلیت‌های مستقل هر Subject، داخل کارت همان Subject انتخاب می‌شوند.</p>
        <p className="text-xs leading-6 text-muted-foreground">
          هنوز Subjectی به این لایسنس اضافه نشده است؛ برای انتخاب ماژول‌های خریداری‌شده ابتدا یک Subject ثبت کنید یا از Subjectهای ذخیره‌شده به لایسنس اضافه کنید.
          مالکیت هر انتخاب فقط برای همان Subject است و به Company یا Subject دیگری منتقل نمی‌شود.
        </p>
      </div>
    )}
    {subjects.map((subject, index) => {
      const entityLabel = `Subject ${index + 1}`;
      return <fieldset key={subject.key} className="space-y-3 rounded-md border border-input bg-muted/20 p-3" disabled={disabled}>
        <legend className="px-1 text-sm font-medium">Subject {index + 1} — {subject.subjectKind === 'legal' ? 'حقوقی' : 'حقیقی'}</legend>
        {subject.subjectReference && <code dir="ltr" className="block select-all break-all text-left text-xs">{subject.subjectReference}</code>}
        <label className="block space-y-1 text-sm">
          <span>شناسه توصیفی Subject {index + 1}</span>
          <input className={inputClass} maxLength={200} value={subject.descriptor} onChange={event => update(subject.key, { descriptor: event.target.value })} />
        </label>
        <ModuleSelectionPanel
          title={`ماژول‌های خریداری‌شده و قابلیت‌های مستقل ${entityLabel}`}
          description="ماژول‌های خریداری‌شدهٔ این Subject را انتخاب کنید؛ قابلیت‌های مستقل هر ماژول در پنل مقابل به همین Subject افزوده می‌شوند."
          listTitle="ماژول‌های خریداری‌شده"
          listHint="خرید هر Subject مستقل است؛ ماژول خریداری‌شده به Subject یا شرکت دیگری به ارث نمی‌رود."
          capabilityTitle="قابلیت‌های مستقل"
          capabilityHint="قابلیت‌های مستقل، جدا از خودِ ماژول خریداری می‌شوند."
          selected={subject.modules}
          onChange={next => setModules(subject.key, next)}
          disabled={disabled}
          moduleName={option => `${option.label} — ${entityLabel}`}
          viewName={option => `نمایش قابلیت‌های ${option.label} — ${entityLabel}`}
          emptyCapabilityTitle="ابتدا یک ماژول را انتخاب کنید"
          emptyCapabilityBody="با انتخاب هر ماژول خریداری‌شده، قابلیت‌های مستقل آن در این بخش نمایش داده می‌شوند."
          countLabel={count => `${toPersianDigits(count)} ماژول انتخاب‌شده`}
          className="space-y-3"
          renderCapabilities={active => (
            <CapabilityControls
              activeModule={active.code}
              features={subject.features}
              entityLabel={entityLabel}
              disabled={disabled}
              onAdd={code => addFeature(subject.key, code)}
              onPatch={(code, patch) => updateFeature(subject.key, code, patch)}
              onRemove={code => removeFeature(subject.key, code)}
            />
          )}
        />
        {subject.modules.map(code => {
          const term = subject.moduleTerms[code] ?? emptyTerm();
          return <div key={code} className="grid gap-3 rounded-md border border-dashed border-input p-3 md:grid-cols-3">
            <p className="text-sm font-medium md:col-span-3">دورهٔ ماژول {moduleLabel(code)}</p>
            {deploymentModel === 'cloud' && <label htmlFor={`subject-${subject.key}-${code}-access`} className="space-y-1 text-sm">
              <span>پایان دسترسی (الزامی)</span>
              <JalaliDateField id={`subject-${subject.key}-${code}-access`} required
                value={term.accessUntil} onValidityChange={bind(`${subject.key}-${code}-access`)}
                onChange={value => update(subject.key, { moduleTerms: { ...subject.moduleTerms, [code]: { ...term, accessUntil: value } } })} />
            </label>}
            <label htmlFor={`subject-${subject.key}-${code}-support`} className="space-y-1 text-sm">
              <span>پایان پشتیبانی (اختیاری)</span>
              <JalaliDateField id={`subject-${subject.key}-${code}-support`}
                value={term.supportUntil} onValidityChange={bind(`${subject.key}-${code}-support`)}
                onChange={value => update(subject.key, { moduleTerms: { ...subject.moduleTerms, [code]: {
                  ...term, supportUntil: value, supportUntilSpecified: value ? true : term.supportUntilSpecified,
                } } })} />
            </label>
            <label htmlFor={`subject-${subject.key}-${code}-updates`} className="space-y-1 text-sm">
              <span>پایان به‌روزرسانی (اختیاری)</span>
              <JalaliDateField id={`subject-${subject.key}-${code}-updates`}
                value={term.updatesUntil} onValidityChange={bind(`${subject.key}-${code}-updates`)}
                onChange={value => update(subject.key, { moduleTerms: { ...subject.moduleTerms, [code]: {
                  ...term, updatesUntil: value, updatesUntilSpecified: value ? true : term.updatesUntilSpecified,
                } } })} />
            </label>
          </div>;
        })}
        <Button type="button" size="sm" variant="outline" onClick={() => removeSubject(subject.key)}>حذف Subject</Button>
      </fieldset>;
    })}
    <CompanyEntitlementsEditor companies={companies} onChange={onCompaniesChange} disabled={disabled}
      maxCompanies={maxCompanies} defaultMaxUsers={defaultMaxUsers} subjects={subjectOptions} requireSubject />
  </section>;
}
