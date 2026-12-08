import { useEffect, useMemo, useState } from 'react';
import { usePageBreadcrumb } from '@/components/shell/PageBreadcrumb';
import { useDocumentTitle, useParams } from '@/lib/router';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { FormField, Textarea } from '@/components/ui/FormField';
import { FormSection } from '@/components/ui/FormSection';
import { LoadingState } from '@/components/Feedback';
import { useFormGuard } from '@/lib/formGuard';
import { useFormExit } from '@/features/hr/components/HrFormExit';
import { isAbortError } from '@/lib/staleGuard';
import type { ComboboxOption } from '@/components/ui/SearchableCombobox';
import {
  createProformaRevision,
  getBusinessProfileVersion,
  getImportCase,
  getParty,
  getProforma,
  getProformaRevision,
  listCurrencies,
  listImportCases,
  listIncoterms,
  listPaymentMethods,
  listParties,
  listProducts,
} from '../api/tradeClient';
import type { ProformaDetail, TradeBusinessProfileDetail } from '../api/tradeTypes';
import { TradeForbidden, TradeModuleUnavailable } from '../components/TradeStates';
import { ProformaFormFields, type ProformaPickerLists } from '../components/ProformaFormFields';
import { useLeaveTo } from '../components/useLeaveTo';
import { setProformaFlash } from '../lib/proformaFlash';
import { invalidateProformaList } from '../lib/proformaListRefresh';
import {
  buildProformaTerms,
  emptyProformaTerms,
  proformaLimits,
  termsFromRevision,
  validateProformaTerms,
  type ProformaTermsDraft,
} from '../lib/proformaValidation';
import type { ProformaFieldKey } from '../lib/tradeErrors';
import { isModuleBlocked, mapProformaFailure, type TradeFailure } from '../lib/tradeErrors';

type Props = { onUnauthenticated: (error: unknown) => boolean };

const emptyLists: ProformaPickerLists = {
  products: [],
  currencies: [],
  incoterms: [],
  paymentMethods: [],
  allowedIncoterms: null,
};

/**
 * Creating a new Revision of a finalized Proforma (`POST /trade/proformas/{id}/revisions`, A-2/A-3): the full
 * effective terms of the new Revision plus a mandatory reason. Earlier Revisions stay untouched; the new Revision
 * starts as a Draft and can be edited or finalized.
 */
export function ProformaRevisionPage({ onUnauthenticated }: Props) {
  const { id = '' } = useParams();
  const leaveTo = useLeaveTo();

  const [detail, setDetail] = useState<ProformaDetail | null>(null);
  const [terms, setTerms] = useState<ProformaTermsDraft>(emptyProformaTerms);
  // The stored terms the form started from; only a difference from them is an unsaved change.
  const [baseline, setBaseline] = useState<ProformaTermsDraft>(emptyProformaTerms);
  const [profile, setProfile] = useState<TradeBusinessProfileDetail | null>(null);
  const [lists, setLists] = useState<ProformaPickerLists>(emptyLists);
  const [caseLabel, setCaseLabel] = useState('');
  const [sellerLabel, setSellerLabel] = useState('');
  const [reason, setReason] = useState('');
  const [loading, setLoading] = useState(true);
  const [failure, setFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);
  const [attempt, setAttempt] = useState(0);

  const [submitOpen, setSubmitOpen] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [submitFailure, setSubmitFailure] = useState<TradeFailure<ProformaFieldKey> | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setFailure(null);
    getProforma(id, controller.signal)
      .then(async (loaded) => {
        if (controller.signal.aborted) return;
        setDetail(loaded);
        const [revision, importCase, seller] = await Promise.all([
          getProformaRevision(id, loaded.currentRevisionNumber, controller.signal),
          getImportCase(loaded.importCaseId, controller.signal).catch(() => null),
          getParty(loaded.sellerPartyId, controller.signal).catch(() => null),
        ]);
        // The limits are those of the profile version recorded on the case; without the right to read it, the
        // server alone enforces them.
        const recorded = importCase
          ? await getBusinessProfileVersion(importCase.profileVersion, controller.signal).catch(() => null)
          : null;
        if (controller.signal.aborted) return;
        setProfile(recorded);
        const stored = termsFromRevision(revision.revision);
        setTerms(stored);
        setBaseline(stored);
        setCaseLabel(importCase?.caseNumberDisplay ?? loaded.importCaseId);
        setSellerLabel(seller ? (seller.displayName ?? seller.legalName) : loaded.sellerPartyId);
        setLoading(false);
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setFailure(mapProformaFailure(cause));
        setLoading(false);
      });
    return () => controller.abort();
  }, [id, attempt, onUnauthenticated]);

  useEffect(() => {
    const controller = new AbortController();
    Promise.all([
      listCurrencies(controller.signal).catch(() => [] as const),
      listIncoterms(controller.signal).catch(() => [] as const),
      listPaymentMethods(controller.signal).catch(() => [] as const),
    ])
      .then(([currencies, incoterms, paymentMethods]) => {
        if (controller.signal.aborted) return;
        setLists((current) => ({ ...current, currencies, incoterms, paymentMethods }));
      })
      .catch(() => undefined);
    return () => controller.abort();
  }, [onUnauthenticated]);

  useDocumentTitle('نسخهٔ جدید پیش‌فاکتور');
  usePageBreadcrumb([
    { label: 'بازرگانی خارجی' },
    { label: 'پیش‌فاکتورها', to: '/trade/proformas' },
    { label: 'نسخهٔ جدید' },
  ]);

  const maxItems = profile?.maxItemsPerProforma ?? null;
  const errors = useMemo(() => validateProformaTerms(terms, maxItems), [terms, maxItems]);
  const reasonError = reason.trim() === '' ? 'دلیل تغییر الزامی است.' : undefined;
  const blocked = Object.keys(errors).length > 0 || reasonError !== undefined || detail === null;

  const dirty = JSON.stringify(terms) !== JSON.stringify(baseline) || reason.trim() !== '';
  const guard = useFormGuard({ dirty, saving: submitting, errorMessage: submitFailure?.message ?? null, title: 'نسخهٔ جدید پیش‌فاکتور' });
  const { requestExit, exitBlocked, exitDialog } = useFormExit(guard, () => leaveTo(`/trade/proformas/${id}`), 'نسخهٔ جدید پیش‌فاکتور');

  const searchCases = async (query: string, signal: AbortSignal): Promise<readonly ComboboxOption[]> => {
    const response = await listImportCases({ ...(query === '' ? {} : { search: query }), page: 1, pageSize: 20 }, signal);
    return response.items.map((row) => ({ value: row.id, label: row.caseNumberDisplay }));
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

  const submit = async () => {
    if (submitting || detail === null || blocked) return;
    setSubmitting(true);
    setSubmitFailure(null);
    try {
      const body = {
        ...buildProformaTerms(terms),
        changeReason: reason.trim(),
        rowVersion: detail.rowVersion,
      };
      const fresh = await createProformaRevision(id, body);
      setSubmitOpen(false);
      setProformaFlash(fresh.id, 'revision-created');
      invalidateProformaList();
      guard.markClean();
      leaveTo(`/trade/proformas/${fresh.id}`);
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      setSubmitOpen(false);
      setSubmitFailure(mapProformaFailure(cause));
    } finally {
      setSubmitting(false);
    }
  };

  if (loading) return <LoadingState label="در حال دریافت پیش‌فاکتور…" />;
  if (isModuleBlocked(failure)) {
    return <TradeModuleUnavailable reason={failure?.kind === 'context-required' ? 'context' : 'module'} />;
  }
  if (failure?.kind === 'forbidden') return <TradeForbidden />;
  if (failure || detail === null) {
    return (
      <div className="space-y-4">
        <Alert tone="error">{failure?.message ?? 'پیش‌فاکتور پیدا نشد.'}</Alert>
        <Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>
          تلاش دوباره
        </Button>
      </div>
    );
  }
  if (detail.status !== 'Finalized') {
    return (
      <Alert tone="warning">
        نسخهٔ جاری هنوز نهایی نشده است؛ تا نهایی‌شدن تغییر در همان نسخه ثبت می‌شود و نسخهٔ تازه ساخته نمی‌شود.
      </Alert>
    );
  }

  return (
    <div className="space-y-5">
      <header className="space-y-2">
        <h1 className="text-2xl font-extrabold tracking-tight text-title">نسخهٔ جدید پیش‌فاکتور</h1>
        <p className="max-w-3xl text-sm leading-7 text-sub">
          <bdi dir="ltr" className="font-mono">{detail.proformaNumberDisplay}</bdi> — نسخهٔ جاری {detail.currentRevisionNumber.toLocaleString('fa-IR')} نهایی شده و تغییرناپذیر است.
          نسخهٔ تازه با دلیل ثبت می‌شود و خود پیش‌نویس است.
        </p>
      </header>

      {submitFailure ? <Alert tone="error">{submitFailure.message}</Alert> : null}

      <form
        onSubmit={(event) => {
          event.preventDefault();
          if (!blocked) setSubmitOpen(true);
        }}
        className="space-y-5"
      >
        <ProformaFormFields
          terms={terms}
          errors={errors}
          serverErrors={submitFailure?.fieldErrors}
          disabled={submitting}
          lists={{ ...lists, allowedIncoterms: profile ? new Set(profile.allowedIncoterms) : null }}
          productSearch={searchProducts}
          caseSearch={searchCases}
          sellerSearch={searchSellers}
          pickedCaseId={detail.importCaseId}
          pickedCase={{ value: detail.importCaseId, label: caseLabel }}
          onPickedCaseChange={() => undefined}
          pickedSeller={{ value: detail.sellerPartyId, label: sellerLabel }}
          onPickedSellerChange={() => undefined}
          onChange={(patch) => {
            // A field message belongs to the values that were sent; an edit retires it.
            setSubmitFailure((current) => (current?.kind === 'validation' ? null : current));
            setTerms((current) => ({ ...current, ...patch }));
          }}
        />

        <FormSection title="دلیل تغییر" description="الزامی؛ همراه نسخهٔ تازه در تاریخچه ثبت می‌شود و قابل حذف نیست.">
          <FormField label="دلیل تغییر" required error={reasonError ?? submitFailure?.fieldErrors.changeReason}>
            <Textarea
              value={reason}
              maxLength={proformaLimits.reason}
              disabled={submitting}
              onChange={(event) => setReason(event.target.value)}
            />
          </FormField>
        </FormSection>

        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" size="lg" disabled={submitting || blocked}>
            {submitting ? 'در حال ثبت…' : 'ثبت نسخهٔ جدید'}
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
        title="ثبت نسخهٔ جدید"
        description="نسخهٔ تازه با شرایط واردشده و دلیل ثبت‌شده ساخته می‌شود و پیش‌نویس است؛ نسخه‌های پیشین تغییر نمی‌کنند."
        confirmLabel={submitting ? 'در حال ثبت…' : 'ثبت نسخهٔ جدید'}
        cancelLabel="بازگشت به ویرایش"
        busy={submitting}
        onConfirm={submit}
        onCancel={() => setSubmitOpen(false)}
      />
    </div>
  );
}
