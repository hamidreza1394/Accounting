import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { ArrowLeft, ArrowRight, Ban, CheckCircle2, Circle, CircleDot, ExternalLink, LoaderCircle, RefreshCw, Save } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { InlineAlert, ModalDialog } from '@/components/ui/form-primitives';
import { ManagedSelect, type SelectOption } from '@/components/forms/managed-select';
import { SetupModeContext, readSetupMode, writeSetupMode, type SetupMode } from '@/lib/setupMode';
import { UnsavedChangesDialog, UNSAVED_LEAVE_MESSAGE, UNSAVED_STEP_LOSS_MESSAGE, UNSAVED_STEP_MESSAGE, useUnsavedNavigationGuard } from '@/components/forms/unsaved-changes-dialog';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { CustomerSetupGroupNav } from './CustomerSetupGroupNav';
import { deriveSetupGroups, deriveStepState } from '@/lib/customerSetupGroups';
import { toPersianDigits } from '@/lib/persian';
import { formatDateOnly, formatDateTime } from '@/lib/jalali';
import {
  SELECTION_CHANGED_MESSAGE, SETUP_STATUS_LABELS, SETUP_STEPS, STALE_SETUP_MESSAGE, isStepVerified, issuanceRequestErrorMessage, labelOf,
  progressPercent, setupErrorMessage, unverifiedStepsMessage, type SetupResponse,
} from '@/lib/customerSetup';
import { VendorApiError, commonStatusMessage, correlationIdOf, getJson, isPageResponse, sendJson, type PageResponse, type SavedRecord } from '@/lib/vendorApi';
import { CorrelationReference } from '@/components/ui/CorrelationReference';
import type { CustomerDraft, CustomerFormDraft } from './CustomerForm';
import type { ContractFormDraft } from './ContractForm';
import type { InstallationFormDraft } from './InstallationForm';
import type { LicenseDraft, LicenseFormDraft } from './LicenseForm';

const CustomerForm = lazy(() => import('./CustomerForm').then(module => ({ default: module.CustomerForm })));
const ContractForm = lazy(() => import('./ContractForm').then(module => ({ default: module.ContractForm })));
const LicenseForm = lazy(() => import('./LicenseForm').then(module => ({ default: module.LicenseForm })));
const InstallationForm = lazy(() => import('./InstallationForm').then(module => ({ default: module.InstallationForm })));
const ProvisioningForm = lazy(() => import('./ProvisioningForm').then(module => ({ default: module.ProvisioningForm })));

/**
 * Publishes the live height of the sticky wizard chrome (header + stepper) and footer as CSS variables on the
 * wizard root, so nested sticky bars (the provisioning step list, a step form's own action bar) and heading
 * scroll margins can sit exactly below / above them instead of hard-coded guesses.
 */
function useWizardChromeMetrics(
  rootRef: RefObject<HTMLElement | null>,
  chromeRef: RefObject<HTMLElement | null>,
  footerRef: RefObject<HTMLElement | null>,
  watch: readonly unknown[],
) {
  useLayoutEffect(() => {
    const root = rootRef.current;
    if (!root) return;
    const publish = (name: string, element: HTMLElement | null) => {
      if (element) root.style.setProperty(name, `${Math.ceil(element.getBoundingClientRect().height)}px`);
      else root.style.removeProperty(name);
    };
    const update = () => {
      publish('--vw-chrome-h', chromeRef.current);
      publish('--vw-footer-h', footerRef.current);
    };
    update();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(update);
    if (chromeRef.current) observer.observe(chromeRef.current);
    if (footerRef.current) observer.observe(footerRef.current);
    return () => observer.disconnect();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, watch);
}

export type WizardNavigationTarget = 'approvals' | 'licenses' | 'installations' | 'customers';

type Props = {
  permissions: string[];
  /** Resume this setup. */
  setupId?: string | undefined;
  /** Resume the open setup of this customer, or start one for it. */
  customerId?: string | undefined;
  onExit: (notice?: string) => void;
  onNavigateSection?: (section: WizardNavigationTarget) => void;
  onOpenCustomer?: (customerId: string) => void;
  /**
   * Reports the customer/setup this wizard is now working on (a freshly created customer, or a
   * resumed open setup). The shell writes those ids into the URL so a refresh or a shared link
   * reopens the same setup instead of an empty wizard.
   */
  onTargetResolved?: (target: { customerId: string; setupId: string }) => void;
};

type Customer = CustomerDraft & { id: string; status?: string };
type ContractRow = { id: string; customerId: string; contractNumber: string; status: string; title?: string | null };
type LicenseRow = LicenseDraft & { id: string; status: string; lastIssuedSequence?: number };
type PendingSetupApproval = { id: string; status: 'Pending'; rowVersion: string };
type InstallationRow = { id: string; customerId: string; installationCode: string; name: string; status: string; deploymentType?: string | null };
type ProvisioningRow = {
  id: string; customerId: string; installationId: string; requestId: string; status: string;
  createdAtUtc: string; confirmedAtUtc?: string | null; failureCode?: string | null; approvalStatus?: string | null;
};

const LICENSE_STATUS_LABELS: Record<string, string> = {
  Draft: 'پیش‌نویس', Issued: 'صادرشده', Revoked: 'لغوشده', Active: 'فعال', Expired: 'منقضی', Suspended: 'تعلیق‌شده',
};
const PROVISIONING_STATUS_LABELS: Record<string, string> = {
  AwaitingSigner: 'در انتظار تأیید و امضای سرور',
  PendingDelivery: 'بستهٔ امضاشده آماده تحویل؛ پاسخ مشتری هنوز ثبت نشده',
  Confirmed: 'پاسخ مشتری ثبت شده',
  Failed: 'ناموفق؛ نیازمند بررسی',
};

function setupFromUnknown(value: unknown): SetupResponse {
  const setup = value as SetupResponse;
  if (!setup || typeof setup.id !== 'string' || typeof setup.rowVersion !== 'string' || !Array.isArray(setup.verifiedSteps)) {
    throw new Error('پاسخ سرور برای راه‌اندازی با قرارداد سازگار نیست.');
  }
  return setup;
}

function clampStep(step: number) {
  return Math.min(8, Math.max(1, Number.isInteger(step) ? step : 1));
}

function errorMessageOf(reason: unknown, fallback: string) {
  return reason instanceof Error && reason.message ? reason.message : fallback;
}

function correlationFrom(reason: unknown): string | null {
  return reason instanceof VendorApiError ? correlationIdOf(reason.body) : null;
}

export function CustomerSetupWizard({ permissions, setupId, customerId, onExit, onNavigateSection, onOpenCustomer, onTargetResolved }: Props) {
  const canReadCustomers = permissions.includes('vendor.customers.read');
  // Licenses already sent to automatic issuance; kept here because the step unmounts on navigation.
  const autoIssuedLicenses = useRef(new Set<string>());
  // One automatic license-to-installation binding per pair, kept here for the same reason.
  const bindingAttempts = useRef(new Map<string, BindingAttempt>());
  const canManage = permissions.includes('vendor.customers.manage') && canReadCustomers;
  const canReadContracts = permissions.includes('vendor.contracts.read');
  const canManageContracts = permissions.includes('vendor.contracts.manage');
  const canReadLicenses = permissions.includes('vendor.licenses.read');
  const canManageLicenses = permissions.includes('vendor.licenses.manage');
  const canIssueLicenses = permissions.includes('vendor.licenses.issue');
  const canReadInstallations = permissions.includes('vendor.installations.read');
  const canManageInstallations = permissions.includes('vendor.installations.manage');
  const canProvision = canManage && canManageInstallations && canReadInstallations;

  const [setup, setSetup] = useState<SetupResponse | null>(null);
  const [viewStep, setViewStep] = useState(1);
  const [customer, setCustomer] = useState<Customer | null>(null);
  const [loading, setLoading] = useState(Boolean(setupId || customerId));
  const [busy, setBusy] = useState(false);
  const [errorInfo, setErrorInfo] = useState<{ message: string; correlationId: string | null }>({ message: '', correlationId: null });
  const setError = (message: string, correlationId: string | null = null) => setErrorInfo({ message, correlationId });
  const setErrorFrom = (reason: unknown, fallback: string) => setError(errorMessageOf(reason, fallback), correlationFrom(reason));
  const [notice, setNotice] = useState('');
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [editingCustomer, setEditingCustomer] = useState(false);
  // Quick / Advanced (PR-D): presentation only, a non-sensitive browser preference (never sent to the server).
  const [mode, setMode] = useState<SetupMode>(readSetupMode);
  const changeMode = useCallback((next: SetupMode) => { setMode(next); writeSetupMode(next); }, []);
  // Quick mode keeps the optional contract form behind one explicit click.
  const [contractRevealed, setContractRevealed] = useState(false);
  /** Records that were created but whose link to the setup failed; kept so Retry never creates a duplicate. */
  const [unlinked, setUnlinked] = useState<Partial<Record<RecordKind, string>>>({});
  // Unsaved step-3 (license) draft: the form remounts on every step change, so the wizard keeps
  // the operator's selections and feeds them back as `initialDraft` (D-127 selection continuity).
  const [licenseDraft, setLicenseDraft] = useState<LicenseFormDraft | null>(null);
  const updateLicenseDraft = useCallback((draft: LicenseFormDraft) => setLicenseDraft(draft), []);
  // Same retention for the customer/contract/installation create forms (PR-C): the typed values
  // survive stepping away and back, and their `touched` flags drive the unsaved-changes guard.
  const [stepDrafts, setStepDrafts] = useState<{
    customer?: CustomerFormDraft;
    contract?: ContractFormDraft;
    installation?: InstallationFormDraft;
  }>({});
  const updateCustomerDraft = useCallback((draft: CustomerFormDraft) => setStepDrafts(prev => ({ ...prev, customer: draft })), []);
  const updateContractDraft = useCallback((draft: ContractFormDraft) => setStepDrafts(prev => ({ ...prev, contract: draft })), []);
  const updateInstallationDraft = useCallback((draft: InstallationFormDraft) => setStepDrafts(prev => ({ ...prev, installation: draft })), []);
  /** Marks the retained draft of a saved form as committed: the values stay (an edit typed while
   * the save was in flight must survive an older completion), only the unsaved flag drops. */
  const clearStepDraft = useCallback((kind: 'customer' | 'contract' | 'installation') => {
    setStepDrafts(prev => {
      if (kind === 'customer' && prev.customer) return { ...prev, customer: { ...prev.customer, touched: false } };
      if (kind === 'contract' && prev.contract) return { ...prev, contract: { ...prev.contract, touched: false } };
      if (kind === 'installation' && prev.installation) return { ...prev, installation: { ...prev.installation, touched: false } };
      return prev;
    });
  }, []);
  /** A customer that was saved while starting its setup failed; retry starts only the setup, never a 2nd customer. */
  const [pendingCustomerId, setPendingCustomerId] = useState<string | null>(null);
  /** Bumped after a create so the "existing records" lists reload and include the new row. */
  const [recordsReload, setRecordsReload] = useState(0);
  // Refresh the issuance step's independent license snapshot after a binding edit is saved.
  const [licenseBindingRevision, setLicenseBindingRevision] = useState(0);
  const notifyLicenseBindingChanged = useCallback(() => setLicenseBindingRevision(value => value + 1), []);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const rootRef = useRef<HTMLElement>(null);
  const chromeRef = useRef<HTMLDivElement>(null);
  const footerRef = useRef<HTMLDivElement>(null);
  const firstRender = useRef(true);

  const readOnly = !setup ? !canManage : setup.status !== 'InProgress' || !canManage;

  // Unsaved Changes Guard (PR-C): retained drafts count as unsaved even after their form
  // unmounted, so leaving the wizard (or the page) warns before they are discarded.
  const hasDraftEdits = stepDrafts.customer?.touched === true || stepDrafts.contract?.touched === true ||
    stepDrafts.installation?.touched === true || licenseDraft?.touched === true;
  useUnsavedChanges(hasDraftEdits, 'customer-setup-drafts');
  const navGuard = useUnsavedNavigationGuard();
  const customerLabel = customer ? [customer.customerNumber, customer.displayName].filter(Boolean).join(' — ') : (setup?.customerId ?? '');

  /** Mirror of `setup` for reconciliation inside callbacks; only `applySetup` ever writes it. */
  const setupRef = useRef<SetupResponse | null>(null);
  /** Mirror of `viewStep` so a stale create completion can tell whether the operator moved on. */
  const viewStepRef = useRef(viewStep);
  viewStepRef.current = viewStep;
  /** Bumped on every authoritative apply so an in-flight refresh can detect a newer local save. */
  const setupEpochRef = useRef(0);
  const applySetup = useCallback((next: SetupResponse, moveToCurrent = true) => {
    const previous = setupRef.current;
    setupRef.current = next;
    setupEpochRef.current += 1;
    setSetup(next);
    // Reconcile the retained license draft with ANY authoritative reference change (local link,
    // refresh, stale-reload from another session). Only inherited values follow the setup; an
    // explicit operator choice — including an explicit clear — is preserved (provenance is
    // published by the form as contractTouched/installationTouched).
    if (previous) {
      if ((previous.contractId ?? null) !== (next.contractId ?? null)) {
        const inheritedFrom = previous.contractId ?? null;
        setLicenseDraft(draft => (draft && draft.contractTouched !== true &&
            (draft.contractId ?? null) === inheritedFrom)
          ? { ...draft, contractId: next.contractId ?? null }
          : draft);
      }
      if ((previous.installationId ?? null) !== (next.installationId ?? null)) {
        const inheritedFrom = previous.installationId ?? null;
        setLicenseDraft(draft => (draft && draft.installationTouched !== true &&
            (draft.installationId ?? null) === inheritedFrom)
          ? { ...draft, installationId: next.installationId ?? null }
          : draft);
      }
    }
    if (moveToCurrent) setViewStep(clampStep(next.currentStep));
  }, []);

  const loadSetupById = useCallback(async (id: string) => {
    const next = setupFromUnknown(await getJson<unknown>(`/api/vendor/customer-setups/${encodeURIComponent(id)}`, setupErrorMessage));
    return next;
  }, []);

  // Keep the address of the page equal to the record it is showing: after creating the customer and
  // the setup, the ids exist only in memory and a refresh would otherwise reopen an empty wizard.
  useEffect(() => {
    if (!onTargetResolved) return;
    if (!setup?.id || !setup.customerId) return;
    if (setup.id === setupId && setup.customerId === customerId) return;
    onTargetResolved({ customerId: setup.customerId, setupId: setup.id });
  }, [onTargetResolved, setup?.id, setup?.customerId, setupId, customerId]);

  // Bootstrap: resume by id, resume/start for a customer, or start with a new customer at step 1.
  useEffect(() => {
    let active = true;
    // The ids may be exactly the setup this wizard already holds: the shell writes them into the URL
    // after a create (see `onTargetResolved`). Re-bootstrapping then issues a GET whose response can
    // overtake a newer save and reapply the old step/RowVersion, so it is skipped.
    const loaded = setupRef.current;
    if (loaded && (setupId
      ? loaded.id === setupId
      : Boolean(customerId) && loaded.customerId === customerId && loaded.status === 'InProgress')) {
      setLoading(false);
      return () => { active = false; };
    }
    async function bootstrap() {
      if (!setupId && !customerId) { setLoading(false); return; }
      setLoading(true);
      setError('');
      // Any authoritative apply (a save, a link, a cancel) after this point makes the response below
      // stale; `applySetup` bumps the epoch, so a late GET can never overwrite newer progress.
      const epoch = setupEpochRef.current;
      const stillCurrent = () => active && epoch === setupEpochRef.current;
      try {
        if (setupId) {
          const next = await loadSetupById(setupId);
          if (stillCurrent()) applySetup(next);
          return;
        }
        const page = await getJson<unknown>(
          `/api/vendor/customer-setups?customerId=${encodeURIComponent(customerId!)}&status=InProgress`, setupErrorMessage);
        const open = isPageResponse<SetupResponse>(page) ? page.items.find(item => item.status === 'InProgress') : undefined;
        if (!stillCurrent()) return;
        if (open) {
          applySetup(setupFromUnknown(open));
          setNotice('راه‌اندازی باز این مشتری ادامه داده شد.');
          return;
        }
        if (!canManage) throw new Error('برای شروع راه‌اندازی، مجوز مدیریت مشتریان لازم است.');
        const created = await createSetup(customerId!);
        if (stillCurrent() && created) applySetup(created);
      } catch (reason) {
        if (stillCurrent()) setErrorFrom(reason, 'دریافت وضعیت راه‌اندازی ناموفق بود.');
      } finally {
        if (active) setLoading(false);
      }
    }
    void bootstrap();
    return () => { active = false; };
    // createSetup only uses stable helpers; re-running on its identity would re-create setups.
  }, [setupId, customerId, canManage, applySetup, loadSetupById]);

  // Load the customer row for labels and editing.
  const currentCustomerId = setup?.customerId;
  const [customerReload, setCustomerReload] = useState(0);
  useEffect(() => {
    if (!currentCustomerId || !canReadCustomers) return;
    let active = true;
    getJson<Customer>(`/api/vendor/customers/${encodeURIComponent(currentCustomerId)}`, status => commonStatusMessage(status) ?? 'دریافت اطلاعات مشتری ناموفق بود.')
      .then(next => { if (active) setCustomer(next); })
      .catch(() => { if (active) setCustomer(null); });
    return () => { active = false; };
  }, [currentCustomerId, canReadCustomers, customerReload]);

  useEffect(() => {
    if (firstRender.current) { firstRender.current = false; return; }
    headingRef.current?.focus();
  }, [viewStep]);

  /** POST create; on 409 setup_in_progress resume the existing open setup instead. */
  async function createSetup(forCustomerId: string): Promise<SetupResponse | null> {
    try {
      return setupFromUnknown(await sendJson<unknown>('/api/vendor/customer-setups', 'POST', { customerId: forCustomerId }, setupErrorMessage));
    } catch (reason) {
      if (reason instanceof VendorApiError && reason.status === 409 && reason.code === 'setup_in_progress' && typeof reason.body.setupId === 'string') {
        setNotice('برای این مشتری یک راه‌اندازی باز وجود داشت؛ همان ادامه داده می‌شود.');
        return await loadSetupById(reason.body.setupId);
      }
      throw reason;
    }
  }

  async function refreshSetup() {
    if (!setup) return;
    const epoch = setupEpochRef.current;
    try {
      const next = await loadSetupById(setup.id);
      // A save (or any other authoritative apply) completed while this refresh was in flight:
      // its response predates that write and must not revert it with a stale row.
      if (epoch !== setupEpochRef.current) return;
      applySetup(next, false);
    } catch (reason) {
      setErrorFrom(reason, 'دریافت وضعیت راه‌اندازی ناموفق بود.');
    }
  }

  type SetupPatch = Partial<Pick<SetupResponse, 'currentStep' | 'contractSkipped' | 'contractId' | 'licenseId' | 'installationId' | 'provisioningRequestId'>>;

  /** PUT the full progress body with the current RowVersion. Returns the saved setup or null on failure. */
  async function saveSetup(patch: SetupPatch, base: SetupResponse | null = setup, options?: { advanceViewStep?: boolean; originStep?: number }): Promise<SetupResponse | null> {
    if (!base) return null;
    setBusy(true);
    setError('');
    try {
      // The persisted step only moves forward; "Back" is local navigation and never saved (F2).
      const body = {
        currentStep: clampStep(Math.max(base.currentStep, patch.currentStep ?? base.currentStep)),
        contractSkipped: patch.contractSkipped ?? base.contractSkipped,
        contractId: patch.contractId !== undefined ? patch.contractId : base.contractId,
        licenseId: patch.licenseId !== undefined ? patch.licenseId : base.licenseId,
        installationId: patch.installationId !== undefined ? patch.installationId : base.installationId,
        provisioningRequestId: patch.provisioningRequestId !== undefined ? patch.provisioningRequestId : base.provisioningRequestId,
        rowVersion: base.rowVersion,
      };
      const next = setupFromUnknown(await sendJson<unknown>(`/api/vendor/customer-setups/${encodeURIComponent(base.id)}`, 'PUT', body, setupErrorMessage));
      applySetup(next, false);
      // A confirmed step change made while this PUT was in flight must not be overridden.
      const stillOnOrigin = options?.originStep === undefined || options.originStep === viewStepRef.current;
      if (patch.currentStep !== undefined && options?.advanceViewStep !== false && stillOnOrigin) setViewStep(clampStep(patch.currentStep));
      return next;
    } catch (reason) {
      if (reason instanceof VendorApiError && reason.status === 409 && reason.code === 'stale_row_version') {
        try { applySetup(await loadSetupById(base.id), false); } catch { /* keep the stale message */ }
        setError(STALE_SETUP_MESSAGE);
      } else {
        setErrorFrom(reason, 'ذخیرهٔ پیشرفت راه‌اندازی ناموفق بود.');
      }
      return null;
    } finally {
      setBusy(false);
    }
  }

  async function customerCreated(saved?: SavedRecord) {
    if (!saved?.id) { setError('شناسهٔ مشتری جدید در پاسخ سرور نبود؛ از فهرست مشتریان راه‌اندازی را ادامه دهید.'); return; }
    setPendingCustomerId(saved.id);
    await startSetupFor(saved.id);
  }

  /** Creates (or resumes) the setup of an already-saved customer. Safe to retry: it never creates a customer. */
  async function startSetupFor(customerIdToStart: string) {
    setBusy(true);
    setError('');
    let created: SetupResponse | null = null;
    try {
      created = await createSetup(customerIdToStart);
    } catch (reason) {
      setErrorFrom(reason, 'شروع راه‌اندازی ناموفق بود.');
    } finally {
      setBusy(false);
    }
    if (!created) return;
    setPendingCustomerId(null);
    applySetup(created);
    if (created.currentStep < 2) await saveSetup({ currentStep: 2 }, created);
  }

  async function postAction(action: 'complete' | 'cancel') {
    if (!setup) return;
    setBusy(true);
    setError('');
    try {
      const next = setupFromUnknown(await sendJson<unknown>(
        `/api/vendor/customer-setups/${encodeURIComponent(setup.id)}/${action}`, 'POST', { rowVersion: setup.rowVersion }, setupErrorMessage));
      applySetup(next, false);
      setConfirmCancel(false);
      if (action === 'complete') setNotice('راه‌اندازی مشتری تکمیل شد. وضعیت «فعال» از پاسخ امضاشدهٔ مشتری محاسبه شده است.');
      else onExit('راه‌اندازی لغو شد. مشتری و رکوردهای مرتبط حذف یا غیرفعال نشدند.');
    } catch (reason) {
      setConfirmCancel(false);
      if (reason instanceof VendorApiError && reason.status === 409 &&
          (reason.code === 'stale_row_version' || reason.code === 'setup_step_not_satisfied')) {
        let reloaded: SetupResponse | null = null;
        try { reloaded = await loadSetupById(setup.id); applySetup(reloaded, false); } catch { /* keep the generic message */ }
        if (reason.code === 'setup_step_not_satisfied') {
          setError(unverifiedStepsMessage(reloaded?.verifiedSteps ?? setup.verifiedSteps));
          return;
        }
      }
      setErrorFrom(reason, action === 'complete' ? 'تکمیل راه‌اندازی ناموفق بود.' : 'لغو راه‌اندازی ناموفق بود.');
    } finally {
      setBusy(false);
    }
  }

  /** A different installation invalidates the provisioning link, so it is cleared in the same PUT (F1). */
  async function linkInstallation(id: string): Promise<SetupResponse | null> {
    if (!setup) return null;
    return await saveSetup(id === setup.installationId ? { installationId: id } : { installationId: id, provisioningRequestId: null });
  }

  /** Links an existing record to the setup (one PUT) and advances exactly as before on success.
   * `fromViewStep` is the step the create form lived on: a stale completion must not yank the
   * operator away from the step they moved to while the POST was in flight. */
  async function linkRecord(kind: RecordKind, id: string, fromViewStep?: number): Promise<SetupResponse | null> {
    const originStep = viewStepRef.current;
    const advanceViewStep = fromViewStep === undefined || fromViewStep === originStep;
    const next = kind === 'contract' ? await saveSetup({ contractId: id, contractSkipped: false, currentStep: 3 }, setup, { advanceViewStep, originStep })
      : kind === 'license' ? await saveSetup({ licenseId: id, currentStep: 4 }, setup, { advanceViewStep, originStep })
        : await linkInstallation(id);
    // A successful link (from a retry or from the list) settles any pending record of this kind.
    if (next) setUnlinked(current => { const rest = { ...current }; delete rest[kind]; return rest; });
    return next;
  }

  /** Called by a create form: remember the new id first, so a failed link can be retried without re-creating. */
  async function linkCreatedRecord(kind: RecordKind, saved?: SavedRecord, fromViewStep?: number) {
    if (!saved?.id) { setError(`شناسهٔ ${RECORD_NOUN[kind]} در پاسخ سرور نبود؛ آن را از «انتخاب از موارد موجود» متصل کنید.`); return; }
    setRecordsReload(value => value + 1);
    setUnlinked(current => ({ ...current, [kind]: saved.id }));
    await linkRecord(kind, saved.id, fromViewStep);
  }

  async function saveAndContinue() {
    if (!setup) return;
    await saveSetup({ currentStep: Math.min(8, viewStep + 1) });
  }

  async function saveForLater() {
    if (!setup) { onExit(); return; }
    const saved = await saveSetup({ currentStep: viewStep });
    if (saved) onExit('پیشرفت راه‌اندازی ذخیره شد؛ از پروندهٔ مشتری یا فهرست مشتریان می‌توانید آن را ادامه دهید.');
  }

  const furthestStep = Math.max(setup?.currentStep ?? 1, viewStep);
  const percent = progressPercent(setup?.verifiedSteps ?? []);
  const currentDefinition = SETUP_STEPS[viewStep - 1]!;
  const fixedCustomer = setup ? { id: setup.customerId, label: customerLabel } : undefined;
  // Does the step currently on screen keep its typed values across step changes (create/link forms
  // with draft retention)? Edit-mode forms and step 6+ do not, so their warning must not promise it.
  const stepValuesRetained = viewStep === 1 ? (!setup && !pendingCustomerId)
    : viewStep === 2 ? !setup?.contractId
      : viewStep === 3 ? !setup?.licenseId
        : viewStep === 4 ? !setup?.installationId
          : false;
  const stepGuardMessage = stepValuesRetained ? UNSAVED_STEP_MESSAGE : UNSAVED_STEP_LOSS_MESSAGE;

  useWizardChromeMetrics(rootRef, chromeRef, footerRef, [loading, Boolean(setup), viewStep]);
  const stepCount = SETUP_STEPS.length;
  // Group state is derived from the real step state on every render; there is no separate group state.
  const grouping = deriveSetupGroups(setup, viewStep);
  const viewStepState = deriveStepState(setup, currentDefinition);
  const isStepReachable = (step: number) => (Boolean(setup) ? step <= furthestStep : step === 1);

  return <section ref={rootRef} className={'vw-setup space-y-5' + (setup ? ' vw-setup-has-footer' : '')} dir="rtl" aria-labelledby="customer-setup-title">
    {/* Sticky chrome: header + progress + stepper stay under the page header in every step. */}
    <div ref={chromeRef} className="vw-setup-chrome">
      <div className="vw-setup-head">
        <h1 id="customer-setup-title" className="vw-setup-title">
          <span className="eyebrow">راه‌اندازی مشتری</span>
          <span>{setup ? `راه‌اندازی ${customerLabel || 'مشتری'}` : 'راه‌اندازی مشتری جدید'}</span>
        </h1>
        <div className="vw-setup-mode" role="group" aria-label="حالت راه‌اندازی">
          {(['quick', 'advanced'] as const).map(option => <button key={option} type="button"
            aria-pressed={mode === option} onClick={() => changeMode(option)}
            title={option === 'quick' ? 'فقط اطلاعات ضروری نمایش داده می‌شود' : 'اطلاعات تکمیلی هم در دسترس است'}>
            {option === 'quick' ? 'سریع' : 'پیشرفته'}
          </button>)}
        </div>
        {!loading && <span className="vw-setup-current" aria-hidden="true">
          مرحلهٔ {toPersianDigits(viewStep)} از {toPersianDigits(stepCount)}
          {grouping.activeGroupIndex > 0 && <> · گروه {toPersianDigits(grouping.activeGroupIndex)} از {toPersianDigits(grouping.groupCount)}</>}
          {' '}· {toPersianDigits(percent)}٪ تأییدشده
        </span>}
      </div>
      {!loading && <>
        <div className="vw-setup-bar" role="progressbar" aria-label="پیشرفت راه‌اندازی مشتری"
          aria-valuetext={`${toPersianDigits(percent)} درصد از مراحل حیاتی در سرور تأیید شده است`}
          aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent}>
          <div style={{ width: `${percent}%` }} />
        </div>
        <CustomerSetupGroupNav snapshot={grouping} currentStep={viewStep} disabled={busy} isReachable={isStepReachable}
          onSelectStep={step => navGuard.guard(() => { setViewStep(step); setError(''); }, stepGuardMessage)} />
        <nav aria-label="مراحل راه‌اندازی مشتری">
          <ol className="vw-setup-steps">
            {SETUP_STEPS.map(item => {
              // One derivation for stepper, group navigator and body text: an explicit contract skip is never "verified".
              const stepState = deriveStepState(setup, item);
              const verified = stepState === 'verified';
              const skipped = stepState === 'skipped';
              const state = verified ? 'تأییدشده در سرور' : skipped ? 'بدون قرارداد' : item.step === viewStep ? 'مرحلهٔ جاری' : 'انجام نشده';
              const reachable = isStepReachable(item.step);
              return <li key={item.step}>
                <button type="button" className="vw-setup-step" aria-current={item.step === viewStep ? 'step' : undefined}
                  data-verified={verified ? 'true' : 'false'} disabled={!reachable || busy}
                  onClick={() => navGuard.guard(() => { setViewStep(item.step); setError(''); }, stepGuardMessage)}
                  aria-label={`مرحلهٔ ${toPersianDigits(item.step)}: ${item.title} — ${state}${item.critical ? '' : ' (اختیاری)'}`}>
                  <span aria-hidden="true" className="vw-setup-step-icon">
                    {verified ? <CheckCircle2 size={18} className="text-[#146c43]" /> : item.step === viewStep ? <CircleDot size={18} className="text-primary" /> : <Circle size={18} className="text-muted-foreground" />}
                  </span>
                  <span className="vw-setup-step-text">
                    <b>{toPersianDigits(item.step)}. {item.title}</b>
                    <small>{state}{item.critical ? '' : ' · اختیاری'}</small>
                  </span>
                </button>
              </li>;
            })}
          </ol>
        </nav>
      </>}
    </div>

    <div className="flex flex-wrap items-start justify-between gap-3">
      <p className="max-w-3xl text-sm leading-7 text-muted-foreground">
        ذخیرهٔ هر مرحله فقط پیشرفت را ثبت می‌کند و هیچ لایسنس، نصب یا Provisioningی را فعال نمی‌کند.
        علامت «تأییدشده» فقط از سوابق واقعی سرور می‌آید.
      </p>
      <div className="flex flex-wrap gap-2">
        {setup && onOpenCustomer && <Button type="button" variant="outline"
          onClick={() => onOpenCustomer(setup.customerId)}>پروندهٔ مشتری</Button>}
        {setup && <Button type="button" variant="outline" onClick={() => void refreshSetup()} disabled={busy || loading}><RefreshCw size={16} /> بررسی دوباره از سرور</Button>}
      </div>
    </div>

    {errorInfo.message && <InlineAlert variant="error">{errorInfo.message}{errorInfo.correlationId && <CorrelationReference correlationId={errorInfo.correlationId} />}</InlineAlert>}
    {notice && <InlineAlert variant="info">{notice}</InlineAlert>}
    {!canManage && <InlineAlert variant="warning">برای ثبت و ادامهٔ راه‌اندازی، مجوز مشاهده و مدیریت مشتریان لازم است؛ این صفحه فقط-خواندنی است.</InlineAlert>}
    {setup && setup.status !== 'InProgress' && (
      <InlineAlert variant={setup.status === 'Completed' ? 'success' : 'warning'} title={`وضعیت راه‌اندازی: ${labelOf(SETUP_STATUS_LABELS, setup.status)}`}>
        {setup.status === 'Completed'
          ? `این راه‌اندازی در ${formatDateTime(setup.completedAtUtc)} تکمیل شده است و دیگر قابل تغییر نیست.`
          : 'این راه‌اندازی لغو شده است؛ رکوردهای مرتبط دست‌نخورده باقی مانده‌اند. برای ادامه، راه‌اندازی تازه‌ای از پروندهٔ مشتری شروع کنید.'}
      </InlineAlert>
    )}

    {loading ? <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><LoaderCircle className="animate-spin" size={18} /> در حال دریافت وضعیت راه‌اندازی…</p> : <>
      <Card className="vw-setup-body overflow-visible">
        <CardHeader className="border-b">
          <CardTitle>
            <h2 ref={headingRef} tabIndex={-1} className="outline-none">مرحلهٔ {toPersianDigits(viewStep)}: {currentDefinition.title}</h2>
          </CardTitle>
          <CardDescription>
            {currentDefinition.description}{' '}
            {viewStepState === 'verified'
              ? <span className="font-semibold text-[#146c43]">این مرحله در سرور تأیید شده است.</span>
              : viewStepState === 'skipped'
                ? <span className="font-semibold">این مرحلهٔ اختیاری رد شده است (بدون قرارداد)؛ تأییدشده شمرده نمی‌شود.</span>
                : <span className="font-semibold">این مرحله هنوز در سرور تأیید نشده است.</span>}
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-4 pt-4">
          <SetupModeContext.Provider value={mode}>
          <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>
            {viewStep === 1 && (!setup
              ? (pendingCustomerId
                ? <InlineAlert variant="warning" title="مشتری ثبت شد اما راه‌اندازی شروع نشد"
                    action={<Button type="button" disabled={busy} onClick={() => { void startSetupFor(pendingCustomerId); }}>تلاش دوباره برای شروع راه‌اندازی</Button>}>
                    مشتری در سرور وجود دارد و دوباره ساخته نمی‌شود. شروع راه‌اندازی را دوباره امتحان کنید یا راه‌اندازی را از فهرست مشتریان ادامه دهید.
                  </InlineAlert>
                : canManage
                ? <CustomerForm createLabel="ثبت مشتری و ادامه" onCancel={() => onExit()}
                    {...(stepDrafts.customer ? { initialDraft: stepDrafts.customer } : {})}
                    onDraftChange={updateCustomerDraft}
                    onSaved={saved => { clearStepDraft('customer'); void customerCreated(saved); }} />
                : <p className="text-sm text-muted-foreground">برای ثبت مشتری جدید مجوز مدیریت مشتریان لازم است.</p>)
              : editingCustomer && customer && !readOnly
                ? <CustomerForm initial={customer} onCancel={() => setEditingCustomer(false)}
                    onSaved={() => { setEditingCustomer(false); setCustomerReload(value => value + 1); setNotice('اطلاعات مشتری به‌روزرسانی شد.'); }} />
                : <CustomerStepSummary customer={customer} customerLabel={customerLabel}
                    {...(!readOnly && customer ? { onEdit: () => setEditingCustomer(true) } : {})} />)}

            {viewStep === 2 && setup && mode === 'quick' && !contractRevealed && !setup.contractId && !unlinked.contract && !stepDrafts.contract?.touched
              && <div className="space-y-3 rounded-md border border-dashed border-border p-4" data-testid="quick-contract-card">
                <p className="text-sm leading-7">
                  در حالت سریع، قرارداد اختیاری است و نبود آن «بدون قرارداد» نمایش داده می‌شود. برای ثبت یا اتصال قرارداد، آن را اضافه کنید یا به حالت پیشرفته بروید.
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button type="button" disabled={readOnly || busy}
                    onClick={() => navGuard.guard(() => void saveSetup({ contractSkipped: true, contractId: null, currentStep: 3 }), stepGuardMessage)}>ادامه بدون قرارداد</Button>
                  <Button type="button" variant="outline" disabled={readOnly || busy} onClick={() => setContractRevealed(true)}>افزودن یا اتصال قرارداد</Button>
                </div>
              </div>}

            {viewStep === 2 && setup && !(mode === 'quick' && !contractRevealed && !setup.contractId && !unlinked.contract && !stepDrafts.contract?.touched) && <RecordStep
              kind="contract" setup={setup} readOnly={readOnly || busy} customerId={setup.customerId}
              linkedId={setup.contractId} canRead={canReadContracts} canManage={canManageContracts}
              listUrl={`/api/vendor/contracts/?customerId=${encodeURIComponent(setup.customerId)}&page=1&pageSize=100`}
              optionLabel={(row: ContractRow) => `${row.contractNumber}${row.title ? ` — ${row.title}` : ''} (${labelOf(LICENSE_STATUS_LABELS, row.status, row.status)})`}
              pendingId={unlinked.contract} onRetryLink={() => { if (unlinked.contract) void linkRecord('contract', unlinked.contract); }}
              reloadKey={recordsReload} busy={busy}
              onLink={id => void linkRecord('contract', id)}
              extra={!readOnly && <div className="flex flex-wrap items-center gap-2 rounded-md border border-dashed border-border p-3">
                <p className="flex-1 text-sm text-muted-foreground">قرارداد اختیاری است؛ نبود آن همه‌جا «بدون قرارداد» نمایش داده می‌شود.</p>
                <Button type="button" variant="outline" disabled={busy}
                  onClick={() => navGuard.guard(() => void saveSetup({ contractSkipped: true, contractId: null, currentStep: 3 }), stepGuardMessage)}>ادامه بدون قرارداد</Button>
              </div>}
              renderCreate={cancel => <ContractForm canReadCustomers={canReadCustomers} {...(fixedCustomer ? { fixedCustomer } : {})}
                {...(stepDrafts.contract ? { initialDraft: stepDrafts.contract } : {})}
                onDraftChange={updateContractDraft}
                createLabel="ثبت قرارداد و ادامه" onCancel={cancel}
                onSaved={saved => { clearStepDraft('contract'); void linkCreatedRecord('contract', saved, viewStep); }} />}
            />}

            {viewStep === 3 && setup && <RecordStep
              kind="license" setup={setup} readOnly={readOnly || busy} customerId={setup.customerId}
              linkedId={setup.licenseId} canRead={canReadLicenses} canManage={canManageLicenses && canReadCustomers}
              listUrl={`/api/vendor/licenses/?customerId=${encodeURIComponent(setup.customerId)}&page=1&pageSize=100`}
              optionLabel={(row: LicenseRow) => `${row.licenseNumber} — ${row.productCode} (${labelOf(LICENSE_STATUS_LABELS, row.status, row.status)})`}
              pendingId={unlinked.license} onRetryLink={() => { if (unlinked.license) void linkRecord('license', unlinked.license); }}
              reloadKey={recordsReload} busy={busy}
              onLink={id => void linkRecord('license', id)}
              renderCreate={cancel => <LicenseForm canReadCustomers={canReadCustomers} canReadContracts={canReadContracts}
                canReadInstallations={canReadInstallations} {...(fixedCustomer ? { fixedCustomer } : {})}
                initialContractId={setup.contractId} initialInstallationId={setup.installationId}
                {...(licenseDraft ? { initialDraft: licenseDraft } : {})}
                onDraftChange={updateLicenseDraft}
                createLabel="ثبت لایسنس پیش‌نویس و ادامه" onCancel={cancel}
                onSaved={saved => { setLicenseDraft(prev => prev ? { ...prev, touched: false } : prev); void linkCreatedRecord('license', saved, viewStep); }} />}
            />}

            {viewStep === 4 && setup && <>
              <RecordStep key={setup.installationId ?? 'no-installation'}
                kind="installation" setup={setup} readOnly={readOnly || busy} customerId={setup.customerId}
                linkedId={setup.installationId} canRead={canReadInstallations} canManage={canManageInstallations}
                listUrl={`/api/vendor/installations/?customerId=${encodeURIComponent(setup.customerId)}&page=1&pageSize=100`}
                optionLabel={(row: InstallationRow) => `${row.installationCode} — ${row.name}`}
                pendingId={unlinked.installation} onRetryLink={() => { if (unlinked.installation) void linkRecord('installation', unlinked.installation); }}
                reloadKey={recordsReload} busy={busy}
                onLink={id => void linkRecord('installation', id)}
                renderCreate={cancel => <InstallationForm canReadCustomers={canReadCustomers} {...(fixedCustomer ? { fixedCustomer } : {})}
                  {...(stepDrafts.installation ? { initialDraft: stepDrafts.installation } : {})}
                  onDraftChange={updateInstallationDraft}
                  createLabel="ثبت نصب" onCancel={cancel}
                  onSaved={saved => { clearStepDraft('installation'); void linkCreatedRecord('installation', saved, viewStep); }} />}
              />
              {setup.installationId && setup.licenseId && <LicenseBindingCheck setup={setup} readOnly={readOnly}
                canRead={canReadLicenses} canManage={canManageLicenses} permissions={permissions}
                onBindingChanged={notifyLicenseBindingChanged} onRefreshSetup={refreshSetup} attempts={bindingAttempts.current} />}
            </>}

            {viewStep === 5 && setup && setup.installationId && setup.licenseId &&
              <LicenseBindingCheck setup={setup} readOnly={readOnly}
                canRead={canReadLicenses} canManage={canManageLicenses} permissions={permissions}
                onBindingChanged={notifyLicenseBindingChanged} onRefreshSetup={refreshSetup} attempts={bindingAttempts.current} />}
            {viewStep === 5 && setup && <IssuanceStep setup={setup} readOnly={readOnly} canRead={canReadLicenses}
              canIssue={canIssueLicenses} onRefresh={() => void refreshSetup()}
              licenseBindingRevision={licenseBindingRevision} autoIssued={autoIssuedLicenses.current} />}

            {viewStep >= 6 && setup && <ProvisioningStep step={viewStep} setup={setup} readOnly={readOnly || busy}
              canProvision={canProvision} canRequestApproval={permissions.includes('vendor.approvals.request')}
              canExportPackage={canReadCustomers && canReadInstallations} customerLabel={customerLabel} customerOwnName={customer?.displayName ?? ''}
              onLink={id => void saveSetup({ provisioningRequestId: id })}
              {...(onNavigateSection ? { onNavigate: (target: WizardNavigationTarget) => navGuard.guard(() => onNavigateSection(target), UNSAVED_LEAVE_MESSAGE) } : {})}
              onRefresh={() => void refreshSetup()}>
              {viewStep === 8 && <div className="space-y-2 rounded-md border border-border p-3">
                <p className="text-sm leading-7">
                  «تکمیل راه‌اندازی» فقط وقتی فعال است که سرور پاسخ امضاشدهٔ موفق مشتری را تأیید کرده باشد (مرحلهٔ ۸).
                </p>
                <Button type="button" disabled={readOnly || busy || !isStepVerified(setup, 8)} onClick={() => void postAction('complete')}>
                  <CheckCircle2 size={16} /> تکمیل راه‌اندازی
                </Button>
                {!isStepVerified(setup, 8) && <p className="text-xs text-muted-foreground">مرحلهٔ ۸ هنوز در سرور تأیید نشده است؛ دکمهٔ تکمیل غیرفعال است.</p>}
              </div>}
            </ProvisioningStep>}
          </Suspense>
          </SetupModeContext.Provider>
        </CardContent>
      </Card>

      {setup && <div ref={footerRef} className="fn-form-actions vw-setup-footer">
        <Button type="button" variant="outline" disabled={viewStep <= 1 || busy}
          onClick={() => navGuard.guard(() => { setViewStep(step => Math.max(1, step - 1)); setError(''); }, stepGuardMessage)}>
          <ArrowRight size={16} /> بازگشت
        </Button>
        {viewStep < 8 && <Button type="button" disabled={readOnly || busy}
          onClick={() => navGuard.guard(() => void saveAndContinue(), stepGuardMessage)}>
          ذخیره و ادامه <ArrowLeft size={16} />
        </Button>}
        <Button type="button" variant="outline" disabled={busy}
          onClick={() => navGuard.guard(() => { if (readOnly) onExit(); else void saveForLater(); }, UNSAVED_LEAVE_MESSAGE)}>
          <Save size={16} /> {readOnly ? 'بازگشت به فهرست' : 'ذخیره و ادامه بعداً'}
        </Button>
        {!readOnly && <Button type="button" variant="outline" className="ms-auto text-destructive" disabled={busy} onClick={() => setConfirmCancel(true)}>
          <Ban size={16} /> لغو راه‌اندازی
        </Button>}
        {busy && <span role="status" className="flex items-center gap-1 text-xs text-muted-foreground"><LoaderCircle size={14} className="animate-spin" /> در حال ذخیره…</span>}
      </div>}
    </>}

    <UnsavedChangesDialog open={navGuard.pending} message={navGuard.message}
      onConfirm={navGuard.confirm} onCancel={navGuard.cancel} />

    <ModalDialog open={confirmCancel} onClose={() => setConfirmCancel(false)} title="لغو راه‌اندازی مشتری"
      description="فقط این راه‌اندازی بسته می‌شود. مشتری، قرارداد، لایسنس، نصب و درخواست‌های Provisioning مرتبط حذف یا غیرفعال نمی‌شوند و در جای خود باقی می‌مانند.">
      <div className="flex flex-wrap justify-end gap-2">
        <Button type="button" variant="outline" onClick={() => setConfirmCancel(false)} disabled={busy}>انصراف</Button>
        <Button type="button" variant="destructive" onClick={() => void postAction('cancel')} disabled={busy}>بله، راه‌اندازی لغو شود</Button>
      </div>
    </ModalDialog>
  </section>;
}

function CustomerStepSummary({ customer, customerLabel, onEdit }: { customer: Customer | null; customerLabel: string; onEdit?: () => void }) {
  return <div className="space-y-3">
    <InlineAlert variant="success">مشتری ثبت شده است: <bdi>{customerLabel}</bdi></InlineAlert>
    {customer && <dl className="grid gap-2 text-sm sm:grid-cols-2">
      <div><dt className="text-muted-foreground">نام</dt><dd>{customer.legalName}</dd></div>
      <div><dt className="text-muted-foreground">شماره مشتری</dt><dd dir="ltr" className="text-start font-mono">{customer.customerNumber}</dd></div>
    </dl>}
    <p className="text-xs leading-6 text-muted-foreground">اطلاعات تکمیلی مشتری اختیاری است و هر زمان از پروندهٔ مشتری قابل تکمیل است.</p>
    {onEdit && <Button type="button" variant="outline" onClick={onEdit}>ویرایش اطلاعات مشتری</Button>}
  </div>;
}

type RecordKind = 'contract' | 'license' | 'installation';
const RECORD_NOUN: Record<RecordKind, string> = { contract: 'قرارداد', license: 'لایسنس', installation: 'نصب' };

type RecordStepProps<Row extends { id: string; customerId: string }> = {
  kind: RecordKind;
  setup: SetupResponse;
  readOnly: boolean;
  customerId: string;
  linkedId: string | null;
  canRead: boolean;
  canManage: boolean;
  listUrl: string;
  optionLabel: (row: Row) => string;
  onLink: (id: string) => void;
  /** A record created in this session whose link to the setup failed; offered for retry instead of a new create. */
  pendingId?: string | undefined;
  onRetryLink?: () => void;
  /** Changes after a create so the existing-records list reloads. */
  reloadKey?: number;
  /** True while a setup save is running; the retry action is disabled then. */
  busy?: boolean;
  /** Renders the create form; `cancel` switches back to picking an existing record. */
  renderCreate: (cancel: () => void) => React.ReactNode;
  extra?: React.ReactNode;
};

const RECORD_TEXT = {
  contract: { noun: 'قرارداد', createTab: 'ثبت قرارداد جدید', none: 'قراردادی برای این مشتری ثبت نشده است.' },
  license: { noun: 'لایسنس', createTab: 'ثبت لایسنس جدید', none: 'لایسنسی برای این مشتری ثبت نشده است.' },
  installation: { noun: 'نصب', createTab: 'ثبت نصب جدید', none: 'نصبی برای این مشتری ثبت نشده است.' },
} as const;

/** Create-or-pick panel for steps 2–4. The linked record and its status come from the server list. */
function RecordStep<Row extends { id: string; customerId: string }>({
  kind, readOnly, customerId, linkedId, canRead, canManage, listUrl, optionLabel, onLink, renderCreate, extra,
  pendingId, onRetryLink, reloadKey = 0, busy = false,
}: RecordStepProps<Row>) {
  const text = RECORD_TEXT[kind];
  const [mode, setMode] = useState<'create' | 'existing'>(linkedId ? 'existing' : 'create');
  const [rows, setRows] = useState<Row[]>([]);
  const [selected, setSelected] = useState(linkedId ?? '');
  const [loadErrorInfo, setLoadErrorInfo] = useState<{ message: string; correlationId: string | null }>({ message: '', correlationId: null });
  const setLoadError = (message: string, correlationId: string | null = null) => setLoadErrorInfo({ message, correlationId });
  const setLoadErrorFrom = (reason: unknown, fallback: string) => setLoadError(errorMessageOf(reason, fallback), correlationFrom(reason));
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    if (!canRead) return;
    let active = true;
    setLoading(true);
    setLoadError('');
    getJson<PageResponse<Row>>(listUrl, status => commonStatusMessage(status) ?? `دریافت فهرست ${text.noun}‌ها ناموفق بود.`)
      .then(page => {
        if (!active) return;
        if (!isPageResponse<Row>(page)) throw new Error('پاسخ فهرست با قرارداد صفحه‌بندی سازگار نیست.');
          const own = page.items.filter(item => item.customerId === customerId);
        setRows(own);
        setSelected(current => current || linkedId || own.find(item => item.id === pendingId)?.id || own[0]?.id || '');
      }).catch(reason => { if (active) setLoadErrorFrom(reason, 'دریافت فهرست ناموفق بود.'); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [canRead, customerId, linkedId, listUrl, text.noun, reloadKey, pendingId]);

  const linked = rows.find(row => row.id === linkedId);
  // A reload (e.g. after a stale-version retry) may show the record is already linked: then nothing is pending.
  const pendingOpen = pendingId && pendingId !== linkedId ? pendingId : undefined;
  const pending = pendingOpen ? rows.find(row => row.id === pendingOpen) : undefined;
  const options: SelectOption[] = rows.map(row => ({ value: row.id, label: optionLabel(row) }));

  return <div className="space-y-4">
    {linkedId && <InlineAlert variant="success" title={`${text.noun} متصل به این راه‌اندازی`}>
      <bdi>{linked ? optionLabel(linked) : linkedId}</bdi>
    </InlineAlert>}
    {!readOnly && <>
      <div role="radiogroup" aria-label={`روش انتخاب ${text.noun}`} className="flex flex-wrap gap-4 text-sm">
        <label className="flex min-h-11 items-center gap-2">
          <input type="radio" name={`${kind}-mode`} checked={mode === 'create'} onChange={() => setMode('create')} />
          {text.createTab}
        </label>
        <label className="flex min-h-11 items-center gap-2">
          <input type="radio" name={`${kind}-mode`} checked={mode === 'existing'} onChange={() => setMode('existing')} />
          انتخاب از موارد موجود
        </label>
      </div>
      {pendingOpen && <InlineAlert variant="warning" title={`${text.noun} ثبت شد اما به راه‌اندازی متصل نشد`}
        action={<Button type="button" disabled={busy} onClick={() => onRetryLink?.()}>تلاش دوباره برای اتصال</Button>}>
        {pending ? <bdi>{optionLabel(pending)}</bdi> : 'رکورد ساخته‌شده'} در سرور وجود دارد و دوباره ساخته نمی‌شود.
        اتصال را دوباره امتحان کنید یا آن را از «انتخاب از موارد موجود» متصل کنید.
      </InlineAlert>}
      {mode === 'create'
        ? (pendingOpen ? null : canManage
          ? <Suspense fallback={<p role="status" className="text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>{renderCreate(() => setMode('existing'))}</Suspense>
          : <p className="text-sm text-muted-foreground">مجوز ثبت {text.noun} برای حساب شما فعال نیست.</p>)
        : !canRead ? <p className="text-sm text-muted-foreground">مجوز مشاهدهٔ فهرست {text.noun}‌ها برای حساب شما فعال نیست.</p>
        : loading ? <p role="status" className="text-sm text-muted-foreground">در حال دریافت فهرست…</p>
        : loadErrorInfo.message ? <p role="alert" className="text-sm text-destructive">{loadErrorInfo.message}{loadErrorInfo.correlationId && <CorrelationReference correlationId={loadErrorInfo.correlationId} />}</p>
        : rows.length === 0 ? <p className="text-sm text-muted-foreground">{text.none}</p>
        : <div className="flex flex-wrap items-end gap-2">
          <div className="min-w-[240px] flex-1">
            <ManagedSelect name={`setup-${kind}`} label={`${text.noun} موجود این مشتری`} options={options} value={selected} onValueChange={setSelected} />
          </div>
          <Button type="button" disabled={!selected} onClick={() => onLink(selected)}>اتصال به راه‌اندازی</Button>
        </div>}
    </>}
    {extra}
  </div>;
}

function bindingErrorMessage(status: number, code: string): string {
  if (code === 'installation_license_exists') return 'برای این نصب لایسنس دیگری ثبت شده است.';
  if (code === 'stale_row_version') return 'لایسنس هم‌زمان تغییر کرده است.';
  if (code === 'license_not_editable_after_draft') return 'این لایسنس دیگر پیش‌نویس نیست.';
  if (code === 'setup_selection_changed') return SELECTION_CHANGED_MESSAGE;
  if (code === 'installation_inactive') return 'این نصب غیرفعال است؛ آن را فعال کنید یا در مرحلهٔ ۴ نصب دیگری انتخاب کنید.';
  if (code === 'installation_customer_mismatch') return 'این نصب دیگر برای این مشتری وجود ندارد؛ در مرحلهٔ ۴ نصب دیگری انتخاب کنید.';
  return commonStatusMessage(status) ?? 'اتصال لایسنس به نصب ناموفق بود.';
}

/** The existing license update with only the installation filled in; every other field is sent back as read.
 * The setup is named so the server can refuse if it no longer selects this installation. */
/** One automatic binding request, remembered across remounts of the step. */
type BindingAttempt = { request: Promise<unknown>; version: LicenseRow['rowVersion']; succeeded: boolean };

function bindLicense(license: LicenseRow, installationId: string, setupId: string): Promise<unknown> {
  return sendJson(`/api/vendor/licenses/${encodeURIComponent(license.id)}`, 'PUT', {
    contractId: license.contractId,
    installationId,
    licenseNumber: license.licenseNumber,
    productCode: license.productCode,
    licenseKind: license.licenseKind,
    maxCompanies: license.maxCompanies,
    ...(license.companies ? { companies: license.companies } : { subsystems: license.subsystems }),
    graceDays: license.graceDays,
    validFromUtc: license.validFromUtc,
    validUntilUtc: license.validUntilUtc,
    rowVersion: license.rowVersion,
    setupId,
  }, bindingErrorMessage);
}

/**
 * Issued license payloads are bound to an installation, so a Draft license must reference the setup's
 * installation before issuance. An unissued draft without any installation is bound automatically, once;
 * a license that already points elsewhere is only changed by the operator through the edit form.
 */
function LicenseBindingCheck({ setup, readOnly, canRead, canManage, permissions, onBindingChanged, onRefreshSetup, attempts }: {
  setup: SetupResponse; readOnly: boolean; canRead: boolean; canManage: boolean; permissions: string[];
  onBindingChanged: () => void; onRefreshSetup: () => Promise<void>; attempts: Map<string, BindingAttempt>;
}) {
  const [license, setLicense] = useState<LicenseRow | null>(null);
  const [editing, setEditing] = useState(false);
  const [reload, setReload] = useState(0);
  const [failure, setFailure] = useState('');
  const [loadFailed, setLoadFailed] = useState(false);
  useEffect(() => {
    if (!canRead || !setup.licenseId) return;
    let active = true;
    getJson<LicenseRow>(`/api/vendor/licenses/${encodeURIComponent(setup.licenseId)}`, status => commonStatusMessage(status) ?? 'دریافت لایسنس ناموفق بود.')
      .then(next => { if (active) { setLicense(next); setLoadFailed(false); if (next.installationId === setup.installationId) onBindingChanged(); } })
      .catch(() => { if (active) { setLicense(null); setLoadFailed(true); } });
    return () => { active = false; };
  }, [canRead, setup.licenseId, reload]);

  // A v3 draft cannot exist without an installation, so it is left to the form.
  const automatic = !readOnly && canManage && Boolean(setup.installationId) && license !== null &&
    license.id === setup.licenseId && license.status === 'Draft' && !license.installationId &&
    !license.lastIssuedSequence && license.formatVersion !== 3 && Boolean(license.rowVersion);
  const attemptKey = automatic ? `${license.id}:${setup.installationId}` : '';
  // Kept apart from attemptKey: a failed license read empties that one, and a retry must still find the attempt.
  const lastAttemptKey = useRef('');
  useEffect(() => {
    if (!attemptKey) return;
    let active = true;
    setFailure('');
    lastAttemptKey.current = attemptKey;
    let attempt = attempts.get(attemptKey);
    // A binding that succeeded and was cleared again shows up as a newer, unbound version of the license.
    if (!attempt || (attempt.succeeded && attempt.version !== license!.rowVersion)) {
      const sent: BindingAttempt = { version: license!.rowVersion, succeeded: false,
        request: bindLicense(license!, setup.installationId!, setup.id) };
      sent.request.then(() => { sent.succeeded = true; }, () => {});
      attempts.set(attemptKey, attempt = sent);
    }
    attempt.request.then(
      () => { if (active) { setReload(value => value + 1); onBindingChanged(); } },
      (reason: unknown) => {
        if (!active) return;
        setFailure(errorMessageOf(reason, 'اتصال لایسنس به نصب ناموفق بود.'));
        // An identical request may have bound it first; only the server's own record can say so.
        if (reason instanceof VendorApiError && reason.code === 'stale_row_version') setReload(value => value + 1);
      });
    return () => { active = false; };
    // Keyed by the pair alone: a re-render must never send the update again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attemptKey]);

  async function retry() {
    const key = lastAttemptKey.current;
    setFailure('');
    setLoadFailed(false);
    // Both are read again before anything is sent: the setup may select another installation by now,
    // and the retry must carry the license's current version.
    setLicense(null);
    await onRefreshSetup();
    attempts.delete(key);
    setReload(value => value + 1);
  }

  if (loadFailed) {
    return <InlineAlert variant="error" title="وضعیت لایسنس خوانده نشد"
      action={<Button type="button" size="sm" variant="outline" onClick={() => void retry()}>تلاش دوباره</Button>}>اتصال لایسنس به نصب بررسی نشد.</InlineAlert>;
  }
  if (!license || license.installationId === setup.installationId) return null;
  if (license.status !== 'Draft') {
    return <InlineAlert variant="warning">لایسنس متصل به نصب دیگری صادر شده است؛ برای این نصب لایسنس پیش‌نویس جداگانه‌ای ثبت و متصل کنید.</InlineAlert>;
  }
  if (automatic && !failure && !editing) {
    return <p role="status" className="text-sm text-muted-foreground">در حال اتصال لایسنس به این نصب…</p>;
  }
  return <div className="space-y-3">
    {failure
      ? <InlineAlert variant="error" title="اتصال خودکار لایسنس به این نصب ناموفق بود"
          action={<Button type="button" size="sm" variant="outline" onClick={() => void retry()}>تلاش دوباره</Button>}>{failure}</InlineAlert>
      : <InlineAlert variant="warning" title="لایسنس هنوز به این نصب متصل نیست">
          لایسنس صادرشده به یک نصب مشخص گره می‌خورد؛ پیش از درخواست صدور، لایسنس پیش‌نویس را به همین نصب متصل کنید.
        </InlineAlert>}
    {!readOnly && canManage && !editing && <Button type="button" variant="outline" onClick={() => setEditing(true)}>اتصال لایسنس پیش‌نویس به این نصب</Button>}
    {editing && <LicenseForm initial={{ ...license, installationId: setup.installationId }} setupId={setup.id}
      canReadCustomers={permissions.includes('vendor.customers.read')} canReadContracts={permissions.includes('vendor.contracts.read')}
      canReadInstallations={permissions.includes('vendor.installations.read')}
      onCancel={() => { setEditing(false); setReload(value => value + 1); void onRefreshSetup(); }} onSaved={() => { setEditing(false); setReload(value => value + 1); onBindingChanged(); }} />}
  </div>;
}

function IssuanceStep({ setup, readOnly, canRead, canIssue, onRefresh, licenseBindingRevision, autoIssued }: {
  setup: SetupResponse; readOnly: boolean; canRead: boolean; canIssue: boolean; onRefresh: () => void;
  licenseBindingRevision: number; autoIssued: Set<string>;
}) {
  const [license, setLicense] = useState<LicenseRow | null>(null);
  const [pendingApproval, setPendingApproval] = useState<PendingSetupApproval | null>(null);
  const [errorInfo, setErrorInfo] = useState<{ message: string; correlationId: string | null }>({ message: '', correlationId: null });
  const setError = (message: string, correlationId: string | null = null) => setErrorInfo({ message, correlationId });
  const setErrorFrom = (reason: unknown, fallback: string) => setError(errorMessageOf(reason, fallback), correlationFrom(reason));
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [reload, setReload] = useState(0);
  const verified = isStepVerified(setup, 5);
  const installationMatches = Boolean(setup.installationId && license?.installationId === setup.installationId);
  // Sent with the request and the decision, so the server signs only what an open setup still selects.
  const selectionGuard = setup.status === 'InProgress' ? { setupId: setup.id } : {};

  async function getPendingApproval(licenseId: string): Promise<PendingSetupApproval | null> {
    const response = await fetch(
      `/api/vendor/approvals/pending/license/${encodeURIComponent(licenseId)}`,
      { credentials: 'same-origin', cache: 'no-store' },
    );
    if (response.status === 404) return null;
    if (!response.ok) throw new Error(commonStatusMessage(response.status) ?? 'بازیابی درخواست تأیید ناموفق بود.');
    // The lookup answers `None` when nothing is pending for this license, and `PendingElsewhere` when
    // another operator already requested it; neither is recoverable here (and neither is a 404).
    const body = await response.json() as PendingSetupApproval | { status?: unknown };
    if (body.status === 'None' || body.status === 'PendingElsewhere') return null;
    if (body.status !== 'Pending' || !('id' in body) || !body.id ||
        !('rowVersion' in body) || !body.rowVersion) {
      throw new Error('پاسخ بازیابی درخواست تأیید با قرارداد سرور سازگار نیست.');
    }
    return body;
  }

  async function reloadLicenseState(licenseId: string) {
    const nextLicense = await getJson<LicenseRow>(
      `/api/vendor/licenses/${encodeURIComponent(licenseId)}`,
      status => commonStatusMessage(status) ?? 'دریافت لایسنس ناموفق بود.',
    );
    setLicense(nextLicense);
    const pending = canIssue ? await getPendingApproval(licenseId) : null;
    setPendingApproval(pending);
    return { license: nextLicense, pending };
  }

  useEffect(() => {
    if (!canRead || !setup.licenseId) {
      setLicense(null);
      setPendingApproval(null);
      return;
    }
    let active = true;
    async function load() {
      try {
        const nextLicense = await getJson<LicenseRow>(
          `/api/vendor/licenses/${encodeURIComponent(setup.licenseId!)}`,
          status => commonStatusMessage(status) ?? 'دریافت لایسنس ناموفق بود.',
        );
        const pending = canIssue ? await getPendingApproval(nextLicense.id) : null;
        if (active) {
          setLicense(nextLicense);
          setPendingApproval(pending);
        }
      } catch (reason) {
        if (active) setErrorFrom(reason, 'بازیابی وضعیت لایسنس ناموفق بود.');
      }
    }
    void load();
    return () => { active = false; };
  }, [canRead, canIssue, setup.licenseId, reload, licenseBindingRevision]);

  // Approval is automatic: a draft bound to this installation is issued without a click.
  // One attempt only; after a failure the button below is the explicit retry.
  const issuing = useRef(false);
  useEffect(() => {
    if (readOnly || !canIssue || !installationMatches || license?.status !== 'Draft' || !license.rowVersion) return;
    if (autoIssued.has(license.id)) return;
    autoIssued.add(license.id);
    void requestIssuance();
  });

  async function requestIssuance() {
    if (!license?.rowVersion || !canIssue || busy || issuing.current) return;
    if (!setup.installationId || license.installationId !== setup.installationId) {
      setError('نصب لایسنس با نصب این راه‌اندازی یکسان نیست؛ ابتدا اتصال لایسنس پیش‌نویس را در مرحلهٔ نصب اصلاح کنید.');
      return;
    }

    issuing.current = true;
    setBusy(true);
    setError('');
    setMessage('');
    try {
      let approval = pendingApproval;
      if (!approval) {
        try {
          approval = await sendJson<PendingSetupApproval>(
            `/api/vendor/licenses/${encodeURIComponent(license.id)}/approval-request`, 'POST',
            { action: 'issue', rowVersion: license.rowVersion, ...selectionGuard }, issuanceRequestErrorMessage);
        } catch (reason) {
          // A request may have committed even if its response was lost. Recover that exact row.
          const recovered = await getPendingApproval(license.id);
          if (!recovered) throw reason;
          approval = recovered;
        }
        if (!approval.id || !approval.rowVersion) {
          throw new Error('درخواست صدور ثبت شد، اما شناسهٔ تصمیم سرور دریافت نشد؛ وضعیت را تازه‌سازی کنید.');
        }
        setPendingApproval(approval);
      }

      // Re-read the authoritative pending row before deciding. A lost prior response may mean
      // the server already completed issuance, in which case there is no Pending row to decide.
      const currentPending = await getPendingApproval(license.id);
      if (!currentPending) {
        const refreshed = await reloadLicenseState(license.id);
        if (refreshed.license.status === 'Issued' && Number.isSafeInteger(refreshed.license.lastIssuedSequence) && (refreshed.license.lastIssuedSequence ?? 0) > 0) {
          setMessage('صدور لایسنس قبلاً در سرور تکمیل شده است.');
          onRefresh();
          return;
        }
        throw new Error('درخواست تأیید بازیابی نشد؛ وضعیت لایسنس را بررسی کنید.');
      }
      approval = currentPending;
      setPendingApproval(currentPending);

      await sendJson(
        `/api/vendor/approvals/${encodeURIComponent(approval.id)}/decision`, 'POST',
        { decision: 'Approved', rowVersion: approval.rowVersion, comment: 'تأیید صدور در جریان راه‌اندازی مشتری توسط همان اپراتور مجاز', ...selectionGuard },
        issuanceRequestErrorMessage);
      setPendingApproval(null);
      setMessage('درخواست صدور توسط همین کاربر مجاز تأیید شد؛ امضای لایسنس در سرور انجام شد.');
      await reloadLicenseState(license.id);
      onRefresh();
    } catch (reason) {
      try {
        const refreshed = await reloadLicenseState(license.id);
        if (refreshed.license.status === 'Issued' && Number.isSafeInteger(refreshed.license.lastIssuedSequence) && (refreshed.license.lastIssuedSequence ?? 0) > 0) {
          setPendingApproval(null);
          setMessage('صدور لایسنس در سرور تکمیل شده است؛ وضعیت با موفقیت بازیابی شد.');
          setError('');
          onRefresh();
          return;
        }
      } catch {
        // Preserve the original actionable error; the next explicit retry reloads server state.
      }
      setErrorFrom(reason, 'درخواست و تأیید صدور لایسنس ناموفق بود.');
      if (reason instanceof VendorApiError && reason.code === 'setup_selection_changed') onRefresh();
    } finally {
      issuing.current = false;
      setBusy(false);
    }
  }

  if (!setup.licenseId) return <InlineAlert variant="warning">ابتدا در مرحلهٔ ۳ لایسنس را ثبت یا متصل کنید.</InlineAlert>;
  return <div className="space-y-4">
    <InlineAlert variant={verified ? 'success' : 'info'} title={verified ? 'لایسنس صادر شده است (تأیید سرور)' : 'لایسنس هنوز صادر نشده است'}>
      در Vendor v1 همان اپراتور مجاز درخواست صدور را ثبت و تصمیم‌گیری می‌کند؛ تأیید کاربر دوم لازم نیست. امضا و ثبت وضعیت نهایی فقط در سرور انجام می‌شود.
    </InlineAlert>
    {!canRead ? <p className="text-sm text-muted-foreground">مجوز مشاهدهٔ لایسنس‌ها برای نمایش جزئیات لازم است.</p>
      : license && <dl className="grid gap-2 text-sm sm:grid-cols-3">
        <div><dt className="text-muted-foreground">شماره لایسنس</dt><dd dir="ltr" className="text-start font-mono">{license.licenseNumber}</dd></div>
        <div><dt className="text-muted-foreground">وضعیت در سرور</dt><dd>{labelOf(LICENSE_STATUS_LABELS, license.status, license.status)}</dd></div>
        <div><dt className="text-muted-foreground">آخرین نسخهٔ صادرشده</dt><dd className="tabular-nums">{toPersianDigits(license.lastIssuedSequence ?? 0)}</dd></div>
        <div><dt className="text-muted-foreground">شروع اعتبار</dt><dd>{formatDateOnly(license.validFromUtc)}</dd></div>
        <div><dt className="text-muted-foreground">پایان اعتبار</dt><dd>{license.validUntilUtc ? formatDateOnly(license.validUntilUtc) : 'دائمی'}</dd></div>
      </dl>}
    {errorInfo.message && <p role="alert" className="text-sm text-destructive">{errorInfo.message}{errorInfo.correlationId && <CorrelationReference correlationId={errorInfo.correlationId} />}</p>}
    {message && <p role="status" className="text-sm text-muted-foreground">{message}</p>}
    {!installationMatches && license?.status === 'Draft' && <InlineAlert variant="warning">
      اتصال نصب این لایسنس با نصب راه‌اندازی یکسان نیست. صدور تا اصلاح اتصال متوقف است؛ گزینهٔ اصلاح اتصال در بخش نصب در دسترس است.
    </InlineAlert>}
    <div className="flex flex-wrap gap-2">
      {!verified && !readOnly && license?.status === 'Draft' && (canIssue
        ? installationMatches
          ? <Button type="button" disabled={busy} onClick={() => void requestIssuance()}>
            {busy ? 'در حال پردازش…' : pendingApproval ? 'ادامه تأیید صدور لایسنس' : 'درخواست و تأیید صدور لایسنس'}
          </Button>
          : <p className="text-sm text-muted-foreground">ابتدا اتصال لایسنس به نصب همین راه‌اندازی را اصلاح کنید.</p>
        : <p className="text-sm text-muted-foreground">مجوز درخواست صدور لایسنس برای حساب شما فعال نیست.</p>)}
      <Button type="button" variant="outline" onClick={() => { setReload(value => value + 1); onRefresh(); }}><RefreshCw size={15} /> بررسی دوباره وضعیت</Button>
    </div>
  </div>;
}

const PROVISIONING_STEP_TEXT: Record<number, string> = {
  6: 'درخواست راه‌اندازی (Provisioning) را برای همین نصب در فرم زیر ثبت کنید و سپس آن را به این راه‌اندازی متصل کنید.',
  7: 'همان اپراتور مجاز درخواست راه‌اندازی را تأیید می‌کند؛ پس از امضای سرور، بستهٔ امضاشده را از همان فرم صادر و به مشتری تحویل دهید.',
  8: 'فایل پاسخ امضاشدهٔ مشتری را در فرم Provisioning بارگذاری کنید. فقط پاسخ موفق (Applied یا AlreadyApplied) این مرحله را کامل می‌کند.',
};

function ProvisioningStep({ step, setup, readOnly, canProvision, canRequestApproval, canExportPackage, customerLabel, customerOwnName, onLink, onNavigate, onRefresh, children }: {
  step: number; setup: SetupResponse; readOnly: boolean; canProvision: boolean; canRequestApproval: boolean; canExportPackage: boolean;
  customerLabel: string; customerOwnName: string; onLink: (id: string) => void; onNavigate?: (section: WizardNavigationTarget) => void; onRefresh: () => void;
  children?: React.ReactNode;
}) {
  const [rows, setRows] = useState<ProvisioningRow[]>([]);
  const [errorInfo, setErrorInfo] = useState<{ message: string; correlationId: string | null }>({ message: '', correlationId: null });
  const setError = (message: string, correlationId: string | null = null) => setErrorInfo({ message, correlationId });
  const setErrorFrom = (reason: unknown, fallback: string) => setError(errorMessageOf(reason, fallback), correlationFrom(reason));
  const [loading, setLoading] = useState(false);
  const [showForm, setShowForm] = useState(false);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    if (!setup.installationId) { setRows([]); return; }
    let active = true;
    setLoading(true);
    setError('');
    getJson<PageResponse<ProvisioningRow>>(`/api/vendor/provisioning-requests?customerId=${encodeURIComponent(setup.customerId)}&page=1&pageSize=100`, status => commonStatusMessage(status) ?? 'دریافت درخواست‌های راه‌اندازی ناموفق بود.')
      .then(page => {
        if (!isPageResponse<ProvisioningRow>(page)) throw new Error('پاسخ فهرست درخواست‌ها با قرارداد سازگار نیست.');
        if (active) setRows(page.items.filter(item => item.customerId === setup.customerId && item.installationId === setup.installationId));
      })
      .catch(reason => { if (active) setErrorFrom(reason, 'دریافت درخواست‌های راه‌اندازی ناموفق بود.'); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [setup.customerId, setup.installationId, reload]);

  const stepStates = [6, 7, 8].map(item => ({ step: item, verified: isStepVerified(setup, item) }));

  if (!setup.installationId) return <InlineAlert variant="warning">ابتدا در مرحلهٔ ۴ نصب را ثبت یا متصل کنید.</InlineAlert>;
  return <div className="space-y-4">
    <p className="text-sm leading-7">{PROVISIONING_STEP_TEXT[step]}</p>
    <ul className="grid gap-2 sm:grid-cols-3" aria-label="وضعیت مراحل ۶ تا ۸ از سرور">
      {stepStates.map(item => <li key={item.step} className={'vw-badge ' + (item.verified ? 'vw-badge-success' : 'vw-badge-info')}>
        {item.verified ? <CheckCircle2 size={14} aria-hidden="true" /> : <Circle size={14} aria-hidden="true" />}
        مرحلهٔ {toPersianDigits(item.step)}: {item.verified ? 'تأییدشده در سرور' : 'تأیید نشده'}
      </li>)}
    </ul>
    <div className="space-y-2">
      <h3 className="text-sm font-semibold">درخواست‌های راه‌اندازی همین نصب</h3>
      {loading ? <p role="status" className="text-sm text-muted-foreground">در حال دریافت…</p>
        : errorInfo.message ? <p role="alert" className="text-sm text-destructive">{errorInfo.message}{errorInfo.correlationId && <CorrelationReference correlationId={errorInfo.correlationId} />}</p>
        : rows.length === 0 ? <p className="text-sm text-muted-foreground">هنوز درخواست راه‌اندازی برای این نصب ثبت نشده است.</p>
        : <ul className="grid gap-2">
          {rows.map(row => {
            const linked = row.id === setup.provisioningRequestId;
            return <li key={row.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-3 text-sm">
              <span className="min-w-0">
                <b dir="ltr" className="font-mono text-xs">{row.requestId}</b>
                <span className="block text-xs text-muted-foreground">
                  {labelOf(PROVISIONING_STATUS_LABELS, row.status, row.status)} · ثبت {formatDateTime(row.createdAtUtc)}
                  {row.approvalStatus === 'Pending' ? ' · در انتظار تأیید' : ''}
                </span>
              </span>
              {linked ? <span className="vw-badge vw-badge-success"><CheckCircle2 size={14} aria-hidden="true" /> متصل به این راه‌اندازی</span>
                : !readOnly && <Button type="button" size="sm" variant="outline" onClick={() => onLink(row.id)}>اتصال به این راه‌اندازی</Button>}
            </li>;
          })}
        </ul>}
    </div>
    <div className="flex flex-wrap gap-2">
      {canProvision && !readOnly && <Button type="button" variant="outline" onClick={() => setShowForm(value => !value)} aria-expanded={showForm}>
        {showForm ? 'بستن فرم Provisioning' : 'باز کردن فرم Provisioning (ثبت، تأیید، بسته و پاسخ مشتری)'}
      </Button>}
      <Button type="button" variant="outline" onClick={() => { setReload(value => value + 1); onRefresh(); }}><RefreshCw size={15} /> بررسی دوباره وضعیت</Button>
      {onNavigate && <Button type="button" variant="outline" onClick={() => onNavigate('approvals')}><ExternalLink size={15} /> درخواست‌های تأیید</Button>}
    </div>
    {!canProvision && <p className="text-sm text-muted-foreground">برای کار با فرم Provisioning مجوز مدیریت مشتری و نصب لازم است.</p>}
    {showForm && canProvision && <ProvisioningForm customerId={setup.customerId} customerName={customerLabel} defaultCompanyName={customerOwnName}
      canRequestApproval={canRequestApproval} canExportPackage={canExportPackage}
      onCancel={() => setShowForm(false)} onSaved={() => setReload(value => value + 1)}
      {...(onNavigate ? { onNavigateSection: (section: 'installations' | 'licenses') => onNavigate(section) } : {})} />}
    {children}
  </div>;
}

export default CustomerSetupWizard;
