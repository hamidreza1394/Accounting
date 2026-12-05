import { useEffect, useMemo, useState } from 'react';
import { CircleAlert, X } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { useDocumentTitle } from '@/lib/router';
import { Alert } from '@/components/ui/Alert';
import { buttonVariants } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { FormField, Input } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { SearchableCombobox, type ComboboxOption } from '@/components/ui/SearchableCombobox';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { Link } from '@/lib/router';
import { useFormGuard } from '@/lib/formGuard';
import { useFormExit } from '@/features/hr/components/HrFormExit';
import { createImportCase, getActiveBusinessProfile, listImportCases, listProducts } from '../api/tradeClient';
import type { TradeBusinessProfileDetail } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { useLeaveTo } from '../components/useLeaveTo';
import { setImportCaseFlash } from '../lib/importCaseFlash';
import { invalidateImportCaseList } from '../lib/importCaseListRefresh';
import {
  buildImportCaseBody,
  importCaseLabels,
  validateImportCaseForm,
  type ImportCaseFormFieldErrors,
  type ImportCaseFormState,
} from '../lib/importCaseValidation';
import type { ImportCaseFieldKey } from '../lib/tradeErrors';
import { importCaseMessages, isForbiddenFailure, isModuleBlocked, mapImportCaseFailure, type TradeFailure } from '../lib/tradeErrors';

type Props = { onUnauthenticated: (error: unknown) => boolean };

type PickedProduct = { productId: string; code: string; name: string; hsCode: string | null };
type PickedCase = { id: string; caseNumberDisplay: string };

type ProfileState =
  | { status: 'loading' }
  | { status: 'error'; message: string }
  | { status: 'no-profile' }
  // The profile is only read to display the cap; the create endpoint never requires the
  // business-profile view permission, so a 403 still opens the form — without the cap display,
  // which the server enforces anyway (trade_profile_unavailable / the over-cap 400).
  | { status: 'ready'; profile: TradeBusinessProfileDetail | null };

/**
 * Creating an import case (`POST /trade/import-cases`). The item cap comes from the company's active profile
 * version shown on the page; the products and the replaced case are picked from real API results (server-side
 * search), never typed in. The summary and the confirm dialog precede the single submit; a double click cannot
 * create two cases.
 */
export function ImportCaseCreatePage({ onUnauthenticated }: Props) {
  const leaveTo = useLeaveTo();

  const [profileState, setProfileState] = useState<ProfileState>({ status: 'loading' });
  const [profileAttempt, setProfileAttempt] = useState(0);

  const [form, setForm] = useState<ImportCaseFormState>({
    caseNumber: '',
    replacesAnotherCase: false,
    replacementReason: '',
    replacementEvidenceReference: '',
  });
  const [pickedProducts, setPickedProducts] = useState<readonly PickedProduct[]>([]);
  const [replacedCase, setReplacedCase] = useState<PickedCase | null>(null);

  const [submitOpen, setSubmitOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [submitFailure, setSubmitFailure] = useState<TradeFailure<ImportCaseFieldKey> | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setProfileState({ status: 'loading' });
    getActiveBusinessProfile(controller.signal)
      .then((profile) => {
        if (controller.signal.aborted) return;
        setProfileState({ status: 'ready', profile });
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || onUnauthenticated(cause)) return;
        if (cause instanceof Error && 'status' in cause && (cause as { status?: unknown }).status === 404) {
          setProfileState({ status: 'no-profile' });
          return;
        }
        if (isForbiddenFailure(cause)) {
          // No business-profile view: the cap display hides, the form stays usable.
          setProfileState({ status: 'ready', profile: null });
          return;
        }
        setProfileState({ status: 'error', message: mapImportCaseFailure(cause).message });
      });
    return () => controller.abort();
  }, [profileAttempt, onUnauthenticated]);

  useDocumentTitle('پروندهٔ واردات جدید');
  usePageBreadcrumb([{ label: 'بازرگانی خارجی' }, { label: 'پرونده‌های واردات', to: '/trade/import-cases' }, { label: 'پروندهٔ جدید' }]);

  const clientIssues = useMemo<ImportCaseFormFieldErrors>(() => validateImportCaseForm(form), [form]);

  const profile = profileState.status === 'ready' ? profileState.profile : null;
  const cap = profile?.maxItemsPerCase ?? null;
  const capReached = cap !== null && pickedProducts.length >= cap;
  // A replacement without its picked case can only end in a 400: the submit waits for the real pick.
  const replacementIncomplete = form.replacesAnotherCase && replacedCase === null;
  const submitBlocked = Object.keys(clientIssues).length > 0 || replacementIncomplete;

  // The workspace guard mirrors the real lifecycle: anything entered or picked counts as dirty,
  // the running submit is saving and the last failure keeps the error status visible.
  const dirty =
    form.caseNumber.trim() !== '' ||
    pickedProducts.length > 0 ||
    form.replacesAnotherCase ||
    form.replacementReason.trim() !== '' ||
    form.replacementEvidenceReference.trim() !== '' ||
    replacedCase !== null;
  const guard = useFormGuard({ dirty, saving: submitting, errorMessage: submitFailure?.message ?? null, title: 'پروندهٔ واردات جدید' });
  const { requestExit, exitBlocked, exitDialog } = useFormExit(guard, () => leaveTo('/trade/import-cases'), 'پروندهٔ واردات جدید');

  const addProduct = (option: ComboboxOption | null) => {
    if (option === null || option.disabled || pickedProducts.some((product) => product.productId === option.value)) return;
    setPickedProducts((previous) => [...previous, { productId: option.value, code: option.code ?? '', name: option.label, hsCode: null }]);
  };

  const searchProducts = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listProducts(
      { ...(query === '' ? {} : { search: query }), isActive: true, page: 1, pageSize: 20 },
      signal,
    );
    const picked = new Set(pickedProducts.map((product) => product.productId));
    return response.items.map((product) => ({
      value: product.id,
      label: product.name,
      code: product.code,
      description: product.hsCode ? `${product.baseUnitCode} · ${product.hsCode}` : product.baseUnitCode,
      disabled: picked.has(product.id),
    }));
  };

  const searchCases = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listImportCases({ ...(query === '' ? {} : { search: query }), page: 1, pageSize: 20 }, signal);
    return response.items.map((row) => ({
      value: row.id,
      label: row.caseNumberDisplay,
      description: `${row.activeItemCount.toLocaleString('fa-IR')} کالا`,
    }));
  };

  const openSubmit = () => {
    if (submitBlocked || submitting) return;
    setSubmitFailure(null);
    setSubmitOpen(true);
  };

  const submit = async () => {
    if (submitting || profileState.status !== 'ready') return;
    const body = buildImportCaseBody(form, pickedProducts.map((product) => product.productId), replacedCase?.id ?? null);
    setSubmitting(true);
    setSubmitFailure(null);
    try {
      const detail = await createImportCase(body);
      setSubmitOpen(false);
      setImportCaseFlash(detail.id, form.replacesAnotherCase ? 'replacement-created' : 'created');
      invalidateImportCaseList();
      guard.markClean();
      leaveTo(`/trade/import-cases/${detail.id}`);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      setSubmitFailure(mapImportCaseFailure(cause));
    } finally {
      setSubmitting(false);
    }
  };

  if (profileState.status === 'loading') return <LoadingState label="در حال آماده‌سازی فرم پرونده…" />;
  if (isModuleBlocked(submitFailure)) {
    return <TradeModuleUnavailable reason={submitFailure?.kind === 'context-required' ? 'context' : 'module'} />;
  }
  if (submitFailure?.kind === 'forbidden') return <TradeForbidden />;
  if (profileState.status === 'error') {
    return <ErrorState message={profileState.message} onRetry={() => setProfileAttempt((value) => value + 1)} />;
  }
  if (profileState.status === 'no-profile') {
    return (
      <section role="status" className="mx-auto max-w-xl rounded-xl border border-dashed border-line bg-white p-8 text-center">
        <CircleAlert aria-hidden="true" className="mx-auto text-sub" size={40} />
        <h1 className="mt-3 text-xl font-extrabold text-title">ایجاد پرونده ممکن نیست</h1>
        <p className="mx-auto mt-2 max-w-md text-sm leading-7 text-sub">
          {importCaseMessages.profileUnavailable} سقف کالای هر پرونده از نسخهٔ فعال پروفایل این شرکت خوانده می‌شود.
        </p>
        <Link to="/trade/settings/profile" className={buttonVariants({ variant: 'outline', size: 'lg', className: 'mt-5' })}>
          رفتن به تنظیمات بازرگانی
        </Link>
      </section>
    );
  }

  return (
    <div className="space-y-5">
      <header className="space-y-2">
        <h1 className="text-2xl font-extrabold tracking-tight text-title">پروندهٔ واردات جدید</h1>
        <p className="max-w-3xl text-sm leading-7 text-sub">
          شمارهٔ پرونده در این شرکت یکتاست (نویسه‌ها با حروف بزرگ/کوچک و ارقام فارسی/لاتین یکسان مقایسه می‌شوند). سقف
          کالای این پرونده از نسخهٔ فعال پروفایل خوانده می‌شود و پس از ثبت‌سفارش، کالاهای پرونده قفل می‌شوند.
        </p>
      </header>

      {profile ? (
        <section aria-labelledby="case-profile-cap" className="rounded-xl border border-line bg-white p-4">
          <h2 id="case-profile-cap" className="text-sm font-bold text-ink">
            سقف کالای پرونده از پروفایل جاری
          </h2>
          <p className="mt-1 text-sm text-sub">
            نسخهٔ <bdi dir="ltr" className="font-mono">v{profile.profileVersion}</bdi> — سقف هر پرونده:{' '}
            <span className="font-bold text-teal-deep">{profile.maxItemsPerCase.toLocaleString('fa-IR')}</span> کالا؛ این
            مقدار در خود پرونده ثبت می‌شود و تغییر نسخه‌های بعدی پروفایل روی این پرونده اثر نمی‌گذارد.
          </p>
        </section>
      ) : null}

      {submitFailure && submitFailure.kind !== 'validation' && !submitOpen ? (
        <Alert tone="error">{submitFailure.message}</Alert>
      ) : null}

      <form
        onSubmit={(event) => {
          event.preventDefault();
          openSubmit();
        }}
        className="space-y-5"
      >
        <FormSection title="مشخصات پرونده">
          <FormField label="شمارهٔ پرونده" required error={clientIssues.caseNumber ?? submitFailure?.fieldErrors.caseNumber}>
            <Input
              value={form.caseNumber}
              maxLength={64}
              autoComplete="off"
              dir="auto"
              onChange={(event) => setForm((previous) => ({ ...previous, caseNumber: event.target.value }))}
            />
          </FormField>
        </FormSection>

        <FormSection title="کالاهای پرونده">
          <FormField
            label="افزودن کالا"
            hint="جست‌وجو در کالاهای فعال این شرکت؛ هر کالا فقط یک بار روی پرونده می‌آید"
            error={submitFailure?.fieldErrors.productIds}
          >
            <SearchableCombobox
              value={null}
              onChange={(_, option) => addProduct(option)}
              loadOptions={searchProducts}
              aria-label="جست‌وجو و انتخاب کالا"
              placeholder="کد یا نام کالا…"
              emptyText="کالایی با این عبارت پیدا نشد"
              loadingText="در حال جست‌وجوی کالا…"
              errorText="بارگذاری کالاهای این شرکت انجام نشد."
              retryLabel="تلاش دوباره"
              disabled={capReached}
              searchDelayMs={250}
            />
          </FormField>
          {capReached ? (
            <p role="alert" className="text-xs font-semibold text-warning">
              سقف کالای این پرونده ({cap?.toLocaleString('fa-IR')} کالا) پر شده است.
            </p>
          ) : null}
          {pickedProducts.length === 0 ? (
            <p className="text-sm text-sub">هنوز کالایی انتخاب نشده است؛ می‌توانید پرونده را بدون کالا ثبت و بعداً با دلیل اضافه کنید.</p>
          ) : (
            <ul aria-label="کالاهای انتخاب‌شده" className="space-y-2">
              {pickedProducts.map((product, index) => (
                <li
                  key={product.productId}
                  className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-line bg-white px-3 py-2"
                >
                  <span className="flex min-w-0 flex-wrap items-center gap-2 text-sm text-ink">
                    <span className="text-xs font-semibold text-sub">{(index + 1).toLocaleString('fa-IR')}.</span>
                    <bdi dir="ltr" className="font-mono text-xs">{product.code}</bdi>
                    <span className="truncate">{product.name}</span>
                  </span>
                  <button
                    type="button"
                    aria-label={`حذف ${product.name} از انتخاب‌ها`}
                    onClick={() => setPickedProducts((previous) => previous.filter((picked) => picked.productId !== product.productId))}
                    className="rounded-md p-1.5 text-sub hover:bg-cool hover:text-danger"
                  >
                    <X aria-hidden="true" size={16} />
                  </button>
                </li>
              ))}
            </ul>
          )}
          <p className="text-xs text-sub">
            انتخاب‌شده: {pickedProducts.length.toLocaleString('fa-IR')} کالا
            {profile ? ` از ${profile.maxItemsPerCase.toLocaleString('fa-IR')} کالا` : ''}
          </p>
        </FormSection>

        <FormSection title="پروندهٔ جایگزین">
          <label className="flex h-10 items-center gap-2 text-sm text-ink">
            <input
              type="checkbox"
              className="size-4 accent-teal-deep"
              checked={form.replacesAnotherCase}
              onChange={(event) => {
                setForm((previous) => ({ ...previous, replacesAnotherCase: event.target.checked }));
                if (!event.target.checked) setReplacedCase(null);
              }}
            />
            این پرونده جایگزین یک پروندهٔ دیگر می‌شود
          </label>
          {form.replacesAnotherCase ? (
            <div className="grid gap-4">
              <FormField label="پروندهٔ جایگزین‌شونده" hint="جست‌وجو در پرونده‌های همین شرکت" error={submitFailure?.fieldErrors.replacesImportCaseId}>
                <SearchableCombobox
                  value={replacedCase?.id ?? null}
                  selectedOption={replacedCase ? { value: replacedCase.id, label: replacedCase.caseNumberDisplay } : null}
                  onChange={(_, option) =>
                    setReplacedCase(option ? { id: option.value, caseNumberDisplay: option.label } : null)
                  }
                  loadOptions={searchCases}
                  aria-label="جست‌وجو و انتخاب پروندهٔ جایگزین‌شونده"
                  placeholder="شمارهٔ پرونده…"
                  emptyText="پرونده‌ای با این شماره پیدا نشد"
                  loadingText="در حال جست‌وجوی پرونده…"
                  errorText="بارگذاری پرونده‌های این شرکت انجام نشد."
                  retryLabel="تلاش دوباره"
                  searchDelayMs={250}
                />
              </FormField>
              <FormField
                label={importCaseLabels.replacementReason}
                required
                error={clientIssues.replacementReason ?? submitFailure?.fieldErrors.replacementReason}
              >
                <Input
                  value={form.replacementReason}
                  maxLength={500}
                  onChange={(event) => setForm((previous) => ({ ...previous, replacementReason: event.target.value }))}
                />
              </FormField>
              <FormField
                label={importCaseLabels.evidenceReference}
                required
                hint="ارجاعی قابل ردیابی به مدرک جایگزینی (مانند شمارهٔ نامه)"
                error={clientIssues.replacementEvidenceReference ?? submitFailure?.fieldErrors.replacementEvidenceReference}
              >
                <Input
                  value={form.replacementEvidenceReference}
                  maxLength={200}
                  dir="auto"
                  onChange={(event) => setForm((previous) => ({ ...previous, replacementEvidenceReference: event.target.value }))}
                />
              </FormField>
              <p className="text-xs text-sub">
                پروندهٔ جایگزین‌شونده هیچ تغییری نمی‌کند؛ فقط در پروندهٔ جدید به‌عنوان مبدأ جایگزینی ثبت می‌شود.
              </p>
            </div>
          ) : null}
        </FormSection>

        <div className="flex flex-wrap items-center justify-end gap-3">
          <button type="button" disabled={exitBlocked} onClick={requestExit} className={buttonVariants({ variant: 'outline' })}>
            انصراف
          </button>
          <button type="submit" className={buttonVariants()} disabled={submitBlocked}>
            بررسی و ثبت پرونده
          </button>
        </div>
      </form>

      {exitDialog}

      <ConfirmDialog
        open={submitOpen}
        title="ثبت پروندهٔ واردات"
        description="این پرونده پس از ثبت تغییرناپذیر نیست؛ کالاهای آن با دلیل و تاریخچه قابل تغییر می‌مانند."
        busy={submitting}
        confirmLabel="ثبت پرونده"
        onConfirm={submit}
        onCancel={() => {
          if (submitting) return;
          // The failure is kept on purpose: the field errors must survive back onto the form so the
          // user can fix them; the next submit attempt clears this state (see openSubmit/submit).
          setSubmitOpen(false);
        }}
      >
        <dl className="grid gap-3 text-sm">
          <div className="flex items-center justify-between gap-3">
            <dt className="text-sub">شمارهٔ پرونده</dt>
            <dd>
              <bdi dir="ltr" className="font-mono">{form.caseNumber.trim()}</bdi>
            </dd>
          </div>
          <div className="flex items-center justify-between gap-3">
            <dt className="text-sub">تعداد کالا</dt>
            <dd>{pickedProducts.length.toLocaleString('fa-IR')}</dd>
          </div>
          {profile ? (
            <div className="flex items-center justify-between gap-3">
              <dt className="text-sub">سقف کالا (نسخهٔ پروفایل v{profile.profileVersion})</dt>
              <dd>{profile.maxItemsPerCase.toLocaleString('fa-IR')}</dd>
            </div>
          ) : null}
          {form.replacesAnotherCase ? (
            <>
              <div className="flex items-center justify-between gap-3">
                <dt className="text-sub">جایگزین پرونده</dt>
                <dd>
                  <bdi dir="ltr" className="font-mono">{replacedCase?.caseNumberDisplay ?? 'انتخاب نشده'}</bdi>
                </dd>
              </div>
              <div className="flex items-center justify-between gap-3">
                <dt className="text-sub">مدرک جایگزینی</dt>
                <dd>{form.replacementEvidenceReference.trim() === '' ? 'ثبت نشده' : 'ثبت شده'}</dd>
              </div>
            </>
          ) : null}
        </dl>
        {submitFailure ? (
          <Alert tone="error">
            {submitFailure.kind === 'validation'
              ? 'برخی فیلدها نامعتبرند؛ خطاها را بررسی و اصلاح کنید.'
              : submitFailure.message}
          </Alert>
        ) : null}
      </ConfirmDialog>
    </div>
  );
}
