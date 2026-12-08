import { useEffect, useMemo, useState } from 'react';
import { CircleAlert } from 'lucide-react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { useDocumentTitle } from '@/lib/router';
import { Alert } from '@/components/ui/Alert';
import { Button, buttonVariants } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { FormField, Input } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { LoadingState } from '@/components/Feedback';
import { Link } from '@/lib/router';
import { useFormGuard } from '@/lib/formGuard';
import { useFormExit } from '@/features/hr/components/HrFormExit';
import { isAbortError } from '@/lib/staleGuard';
import {
  createProforma,
  getActiveBusinessProfile,
  getBusinessProfileVersion,
  getImportCase,
  listCurrencies,
  listImportCases,
  listIncoterms,
  listPaymentMethods,
  listParties,
  listProducts,
} from '../api/tradeClient';
import type { ComboboxOption } from '@/components/ui/SearchableCombobox';
import type { TradeBusinessProfileDetail } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { ProformaFormFields, type ProformaPickerLists } from '../components/ProformaFormFields';
import { useLeaveTo } from '../components/useLeaveTo';
import { setProformaFlash } from '../lib/proformaFlash';
import { invalidateProformaList } from '../lib/proformaListRefresh';
import {
  buildCreateProformaBody,
  emptyProformaTerms,
  proformaLimits,
  validateProformaTerms,
  type ProformaTermsDraft,
} from '../lib/proformaValidation';
import type { ProformaFieldKey } from '../lib/tradeErrors';
import { isForbiddenFailure, isModuleBlocked, mapProformaFailure, type TradeFailure } from '../lib/tradeErrors';

type Props = { onUnauthenticated: (error: unknown) => boolean };

const emptyLists: ProformaPickerLists = {
  products: [],
  currencies: [],
  incoterms: [],
  paymentMethods: [],
  allowedIncoterms: null,
};

/**
 * Creating a Proforma (`POST /trade/proformas`). The number is unique per company in its normalized form;
 * the case, the seller and every line product are picked from real API results (server-side search), never
 * typed in. The page reads the company's active profile only to show the per-Proforma item cap and the
 * allowed Incoterms; the create endpoint itself does not require the business-profile view permission, so a
 * 403 there still opens the form.
 */
export function ProformaCreatePage({ onUnauthenticated }: Props) {
  const leaveTo = useLeaveTo();

  const [profile, setProfile] = useState<TradeBusinessProfileDetail | null>(null);
  const [profileStatus, setProfileStatus] = useState<'loading' | 'ready' | 'no-profile' | 'error'>('loading');
  const [profileMessage, setProfileMessage] = useState<string | null>(null);
  const [profileAttempt, setProfileAttempt] = useState(0);
  const [lists, setLists] = useState<ProformaPickerLists>(emptyLists);
  const [listsAttempt, setListsAttempt] = useState(0);
  const [listsFailed, setListsFailed] = useState(false);
  const [caseProfile, setCaseProfile] = useState<TradeBusinessProfileDetail | null>(null);

  const [proformaNumber, setProformaNumber] = useState('');
  const [pickedCaseId, setPickedCaseId] = useState<string | null>(null);
  const [pickedCase, setPickedCase] = useState<ComboboxOption | null>(null);
  const [pickedSeller, setPickedSeller] = useState<ComboboxOption | null>(null);
  const [terms, setTerms] = useState<ProformaTermsDraft>(emptyProformaTerms);

  const [submitOpen, setSubmitOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [failure, setFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setProfileStatus('loading');
    getActiveBusinessProfile(controller.signal)
      .then((loaded) => {
        if (controller.signal.aborted) return;
        setProfile(loaded);
        setProfileStatus('ready');
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        if (isForbiddenFailure(cause)) {
          // The create endpoint never requires the business-profile view; the form stays usable without the cap.
          setProfileStatus('ready');
          return;
        }
        if (cause instanceof Error && 'status' in cause && (cause as { status?: unknown }).status === 404) {
          setProfileStatus('no-profile');
          return;
        }
        setProfileStatus('error');
        setProfileMessage(mapProformaFailure(cause).message);
      });
    return () => controller.abort();
  }, [profileAttempt, onUnauthenticated]);

  useEffect(() => {
    const controller = new AbortController();
    setListsFailed(false);
    const failed = (cause: unknown) => {
      if (!controller.signal.aborted && !isAbortError(cause) && !onUnauthenticated(cause)) setListsFailed(true);
      return [] as const;
    };
    Promise.all([
      listCurrencies(controller.signal).catch(failed),
      listIncoterms(controller.signal).catch(failed),
      listPaymentMethods(controller.signal).catch(failed),
    ])
      .then(([currencies, incoterms, paymentMethods]) => {
        if (controller.signal.aborted) return;
        setLists((current) => ({ ...current, currencies, incoterms, paymentMethods }));
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, [listsAttempt, onUnauthenticated]);

  useDocumentTitle('پیش‌فاکتور جدید');
  usePageBreadcrumb([
    { label: 'بازرگانی خارجی' },
    { label: 'پیش‌فاکتورها', to: '/trade/proformas' },
    { label: 'پیش‌فاکتور جدید' },
  ]);

  // The server applies the profile version recorded on the case, so the form does too once a case is picked.
  useEffect(() => {
    setCaseProfile(null);
    if (pickedCaseId === null) return;
    const controller = new AbortController();
    getImportCase(pickedCaseId, controller.signal)
      .then((importCase) => getBusinessProfileVersion(importCase.profileVersion, controller.signal))
      .then((loaded) => {
        if (!controller.signal.aborted) setCaseProfile(loaded);
      })
      .catch((cause: unknown) => {
        // Without the recorded version the form applies no limit of its own; the server still does.
        if (!controller.signal.aborted && !isAbortError(cause)) onUnauthenticated(cause);
      });
    return () => controller.abort();
  }, [pickedCaseId, onUnauthenticated]);

  const limits = pickedCaseId === null ? profile : caseProfile;
  const maxItems = limits?.maxItemsPerProforma ?? null;
  const termsErrors = useMemo(() => validateProformaTerms(terms, maxItems), [terms, maxItems]);
  const numberError = proformaNumber.trim() === '' ? 'شمارهٔ پیش‌فاکتور الزامی است.' : undefined;
  const caseError = pickedCaseId === null ? 'پروندهٔ واردات الزامی است.' : undefined;
  const sellerError = pickedSeller === null ? 'فروشنده الزامی است.' : undefined;
  const submitBlocked =
    numberError !== undefined || caseError !== undefined || sellerError !== undefined || Object.keys(termsErrors).length > 0;

  const dirty =
    proformaNumber.trim() !== '' ||
    pickedCaseId !== null ||
    pickedSeller !== null ||
    terms.validUntil !== '' ||
    terms.currencyCode !== '' ||
    terms.incotermCode !== '' ||
    terms.lines.length > 0 ||
    terms.finalAmount !== '' ||
    terms.stages.length > 0;
  const guard = useFormGuard({ dirty, saving: submitting, errorMessage: failure?.message ?? null, title: 'پیش‌فاکتور جدید' });
  const { requestExit, exitBlocked, exitDialog } = useFormExit(guard, () => leaveTo('/trade/proformas'), 'پیش‌فاکتور جدید');

  const searchCases = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listImportCases({ ...(query === '' ? {} : { search: query }), page: 1, pageSize: 20 }, signal);
    return response.items.map((row) => ({
      value: row.id,
      label: row.caseNumberDisplay,
      description: `${row.activeItemCount.toLocaleString('fa-IR')} کالا`,
    }));
  };

  const searchSellers = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listParties(
      { ...(query === '' ? {} : { search: query }), role: 'Seller', isActive: true, page: 1, pageSize: 20 },
      signal,
    );
    return response.items.map((party) => ({
      value: party.id,
      label: party.displayName ?? party.legalName,
      code: party.code,
      ...(party.countryCode === null ? {} : { description: party.countryCode }),
    }));
  };

  const searchProducts = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listProducts(
      { ...(query === '' ? {} : { search: query }), isActive: true, page: 1, pageSize: 20 },
      signal,
    );
    // The picked rows stay disabled, so a product can never enter twice.
    // The form takes the picked product's unit and tariff code from these results.
    setLists((current) => ({
      ...current,
      products: [...current.products.filter((known) => !response.items.some((item) => item.id === known.id)), ...response.items],
    }));
    const picked = new Set(terms.lines.map((line) => line.productId));
    return response.items.map((product) => ({
      value: product.id,
      label: product.name,
      code: product.code,
      description: product.hsCode ? `${product.baseUnitCode} · ${product.hsCode}` : product.baseUnitCode,
      disabled: picked.has(product.id),
    }));
  };

  const updateTerms = (patch: Partial<ProformaTermsDraft>) => {
    // A field message belongs to the values that were sent; an edit retires it.
    setFailure((current) => (current?.kind === 'validation' ? null : current));
    setTerms((current) => ({ ...current, ...patch }));
  };

  const submit = async () => {
    if (submitting || pickedCaseId === null || pickedSeller === null || submitBlocked) return;
    setSubmitting(true);
    setFailure(null);
    try {
      const detail = await createProforma(
        buildCreateProformaBody(
          { importCaseId: pickedCaseId, proformaNumber: proformaNumber.trim(), sellerPartyId: pickedSeller.value },
          terms,
        ),
      );
      setSubmitOpen(false);
      setProformaFlash(detail.id, 'created');
      invalidateProformaList();
      guard.markClean();
      leaveTo(`/trade/proformas/${detail.id}`);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      setSubmitOpen(false);
      setFailure(mapProformaFailure(cause));
    } finally {
      setSubmitting(false);
    }
  };

  if (profileStatus === 'loading') return <LoadingState label="در حال آماده‌سازی فرم پیش‌فاکتور…" />;
  if (isModuleBlocked(failure)) {
    return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  }
  if (failure?.kind === 'forbidden') return <TradeForbidden />;
  if (profileStatus === 'error') {
    return (
      <div className="space-y-4">
        <h1 className="text-2xl font-extrabold tracking-tight text-title">پیش‌فاکتور جدید</h1>
        <Alert tone="error">{profileMessage}</Alert>
        <Button type="button" variant="outline" size="lg" onClick={() => setProfileAttempt((value) => value + 1)}>
          تلاش دوباره
        </Button>
      </div>
    );
  }
  if (profileStatus === 'no-profile') {
    return (
      <section role="status" className="mx-auto max-w-xl rounded-xl border border-dashed border-line bg-white p-8 text-center">
        <CircleAlert aria-hidden="true" className="mx-auto text-sub" size={40} />
        <h1 className="mt-3 text-xl font-extrabold text-title">ایجاد پیش‌فاکتور ممکن نیست</h1>
        <p className="mx-auto mt-2 max-w-md text-sm leading-7 text-sub">
          نسخهٔ فعال پروفایل فعالیت بازرگانی این شرکت پیدا نشد؛ سقف کالا و فهرست Incotermهای مجاز روی پیش‌فاکتور از
          همان نسخه خوانده می‌شود. ابتدا تنظیمات بازرگانی را منتشر کنید.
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
        <h1 className="text-2xl font-extrabold tracking-tight text-title">پیش‌فاکتور جدید</h1>
        <p className="max-w-3xl text-sm leading-7 text-sub">
          شمارهٔ پیش‌فاکتور در این شرکت یکتاست (حروف بزرگ/کوچک و ارقام فارسی/لاتین یکسان مقایسه می‌شوند). تا نهایی‌شدن،
          نسخهٔ جاری در همان نسخه ویرایش می‌شود.
          {maxItems !== null ? ` بیشترین تعداد کالای هر پیش‌فاکتور در این شرکت: ${maxItems.toLocaleString('fa-IR')} ردیف است.` : ''}
        </p>
      </header>

      {failure ? <Alert tone="error">{failure.message}</Alert> : null}
      {listsFailed ? (
        <div className="space-y-2">
          <Alert tone="error">بارگیری فهرست ارز، Incoterm یا روش پرداخت ناموفق بود.</Alert>
          <Button type="button" variant="outline" onClick={() => setListsAttempt((value) => value + 1)}>
            بارگیری دوبارهٔ فهرست‌ها
          </Button>
        </div>
      ) : null}
      {caseError || sellerError ? <Alert tone="error">{caseError ?? sellerError}</Alert> : null}

      <form
        onSubmit={(event) => {
          event.preventDefault();
          if (!submitBlocked) setSubmitOpen(true);
        }}
        className="space-y-5"
      >
        <FormSection title="شمارهٔ پیش‌فاکتور" description="شمارهٔ روی نسخهٔ نخست؛ نسخه‌های بعدی همین شماره را دارند.">
          <FormField label="شمارهٔ پیش‌فاکتور" required error={numberError ?? failure?.fieldErrors.proformaNumber}>
            <Input
              value={proformaNumber}
              maxLength={proformaLimits.proformaNumber}
              autoComplete="off"
              dir="auto"
              disabled={submitting}
              onChange={(event) => setProformaNumber(event.target.value)}
            />
          </FormField>
        </FormSection>

        <ProformaFormFields
          terms={terms}
          errors={termsErrors}
          serverErrors={failure?.fieldErrors}
          disabled={submitting}
          lists={{
            ...lists,
            allowedIncoterms: limits ? new Set(limits.allowedIncoterms) : null,
          }}
          productSearch={searchProducts}
          caseSearch={searchCases}
          sellerSearch={searchSellers}
          pickedCaseId={pickedCaseId}
          pickedCase={pickedCase}
          onPickedCaseChange={(_, option) => {
            setPickedCase(option);
            setPickedCaseId(option?.value ?? null);
          }}
          pickedSeller={pickedSeller}
          onPickedSellerChange={(_, option) => setPickedSeller(option)}
          onChange={updateTerms}
        />

        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" size="lg" disabled={submitting || submitBlocked}>
            {submitting ? 'در حال ثبت…' : 'ثبت پیش‌فاکتور'}
          </Button>
          <Button type="button" variant="outline" size="lg" disabled={exitBlocked} onClick={requestExit}>
            انصراف
          </Button>
          {exitBlocked ? <span className="text-xs text-sub">ذخیره در حال انجام است؛ تا پایان عملیات امکان انصراف نیست.</span> : null}
        </div>
      </form>
      {exitDialog}
      <ConfirmDialog
        open={submitOpen}
        title="ثبت پیش‌فاکتور"
        description="با ثبت، نخستین نسخهٔ این پیش‌فاکتور به‌صورت پیش‌نویس ایجاد می‌شود و می‌توانید آن را ویرایش کنید یا نهایی کنید."
        confirmLabel={submitting ? 'در حال ثبت…' : 'ثبت'}
        cancelLabel="بازگشت به ویرایش"
        busy={submitting}
        onConfirm={submit}
        onCancel={() => setSubmitOpen(false)}
      />
    </div>
  );
}
