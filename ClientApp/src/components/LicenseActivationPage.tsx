import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import { apiGetRaw, apiPostJson } from '@/api/client';
import { isNetworkFailure, parseCustomerError } from '@/api/errorContract';
import { FirstActivationFlow, activationBootstrapHeader, type ActivationState } from '@/components/FirstActivationFlow';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { FormField, Input } from '@/components/ui/FormField';
import { ActivationCard } from '@/components/licensing/ActivationCard';
import { ActivationShell } from '@/components/licensing/ActivationShell';
import { LicenseStatusPanel, type StatusDetail, type StatusTile } from '@/components/licensing/LicenseStatusPanel';
import { SecurityAssuranceCard } from '@/components/licensing/SecurityAssuranceCard';
import { activationErrorMessages, bootstrapGateText } from '@/components/licensing/firstActivationMessages';
import {
        activationStatusMessages,
        importErrorMessage,
        licenseActivationPageTexts as text,
        licenseStateView,
        statusCheckingView,
        statusReasonLabel,
        statusUnknownView,
} from '@/components/licensing/licenseMessages';
import { formatDate } from '@/lib/format';

type AntiforgeryResponse = { headerName?: string; requestToken?: string };

type LicenseSummary = {
        licenseId?: string;
        sequence?: number;
        productCode?: string;
        licenseKind?: string;
        expiresAtUtc?: string;
        maxCompanies?: number;
        subsystems?: string[];
};

type LicensingStatus = {
        state?: string;
        deploymentMode?: string;
        status?: string;
        errorCode?: string;
        license?: LicenseSummary | null;
        resolvedAtUtc?: string;
        // D-169: effective Development runtime access, separate from the actual license state above.
        developmentTestBypassEnabled?: boolean;
};

type ImportResult = { alreadyInstalled?: boolean; status?: string };

const persianNumberFormat = new Intl.NumberFormat('fa-IR');
const persianNumber = (value: number) => persianNumberFormat.format(value);

/** The server rejects anything longer than this; checking client-side avoids a pointless upload. */
const MaximumEnvelopeChars = 300_000;

/** Exactly the destination the runtime gate admits for an operator while the install has no usable license (D-142). */
const operatorSignInHref = '/Account/Login?ReturnUrl=%2Flicensing%2Factivation';

const pageTitle = text.pageTitle;
const pageSubtitle = text.pageSubtitle;
const cardIntro = text.cardIntro;

/**
 * Route /licensing/activation. Anonymous first activation (D-142) is offered ONLY to a local browser
 * while the server reports the pristine/bootstrap window; a non-local browser never opens the
 * anonymous flow, but it also never loses the operator screen: the status panel, the sign-in link
 * and the authenticated import stay reachable, and the local-only guidance note explains where the
 * one-file activation must run. Feature off (404), any error or a completed install answers with the
 * operator screen as before.
 *
 * D-173: a local browser must additionally present the one-time activation bootstrap credential (the
 * content of a locally created token file) — a loopback request cannot be told apart from a
 * same-host port forwarder. Without or with a wrong credential the page shows the small local
 * credential gate below; the server reveals nothing about the installation phase to it.
 */
export function LicenseActivationPage() {
        const [first, setFirst] = useState<ActivationState | null | undefined>(undefined);
        const [anonymousClosed, setAnonymousClosed] = useState(false);
        const [remoteBrowser, setRemoteBrowser] = useState(false);
        const [bootstrapRequired, setBootstrapRequired] = useState(false);
        const [bootstrapToken, setBootstrapToken] = useState('');
        const [gateSubmission, setGateSubmission] = useState(0);
        const [gateAttempted, setGateAttempted] = useState(false);
        useEffect(() => {
                let cancelled = false;
                setFirst(undefined);
                setAnonymousClosed(false);
                setRemoteBrowser(false);
                setBootstrapRequired(false);
                apiGetRaw('/licensing/activation/state',
                        bootstrapToken ? { [activationBootstrapHeader]: bootstrapToken } : undefined).then((result) => {
                        if (cancelled) return;
                        const body = (result.body ?? {}) as ActivationState & { detail?: string };
                        // A non-local browser gets only { localClient: false } (the server never reveals the phase
                        // to it, L-1), so the anonymous flow is gated on the phase AND on being local. The operator
                        // screen remains the answer for that browser, with the local-only guidance next to the card.
                        const anonymousWindowOpen = (body.phase === 'unlicensed' || body.phase === 'bootstrap_pending') &&
                                body.localClient !== false;
                        setRemoteBrowser(result.ok && body.localClient === false);
                        setAnonymousClosed(result.status === 404);
                        setBootstrapRequired(result.status === 403 && body.detail === 'activation_bootstrap_required');
                        setFirst(result.ok && anonymousWindowOpen ? body : null);
                }).catch(() => { if (!cancelled) setFirst(null); });
                return () => { cancelled = true; };
        }, [bootstrapToken, gateSubmission]);
        if (first === undefined) {
                return (
                        <ActivationShell title={pageTitle} subtitle={pageSubtitle}>
                                <p role="status" className="rounded-2xl bg-white/90 p-6 text-center font-semibold text-title shadow-[0_12px_40px_rgb(8_52_130/0.12)]">
                                        در حال بررسی وضعیت نصب...
                                </p>
                        </ActivationShell>
                );
        }
        if (bootstrapRequired && !first) {
                return (
                        <BootstrapCredentialGate
                                showInvalid={gateAttempted && bootstrapRequired}
                                onSubmit={(token) => {
                                        setGateAttempted(token.trim() !== '');
                                        setBootstrapToken(token.trim());
                                        setGateSubmission((current) => current + 1);
                                }}
                        />
                );
        }
        if (first) return <FirstActivationFlow state={first} bootstrapToken={bootstrapToken} />;
        return <InfrastructureLicenseActivation anonymousClosed={anonymousClosed} remoteBrowser={remoteBrowser} />;
}

/** D-173: the local bootstrap credential gate — one field, one purpose, no phase information. */
function BootstrapCredentialGate({ showInvalid, onSubmit }: { showInvalid: boolean; onSubmit: (token: string) => void }) {
        const [token, setToken] = useState('');
        const [busy, setBusy] = useState(false);
        const [missing, setMissing] = useState(false);
        const gate = bootstrapGateText;
        return (
                <ActivationShell title={gate.title} subtitle={pageSubtitle}>
                        <form className="flex flex-col gap-4 rounded-[1.75rem] border border-white bg-white p-6 text-base leading-8 text-title shadow-[0_12px_40px_rgb(8_52_130/0.14)] sm:p-8"
                                onSubmit={(event) => {
                                        event.preventDefault();
                                        if (busy) return;
                                        if (!token.trim()) { setMissing(true); return; }
                                        setMissing(false);
                                        setBusy(true);
                                        try { onSubmit(token); } finally { setBusy(false); }
                                }}
                                aria-label={gate.title}>
                                <p>{gate.intro}</p>
                                <FormField label={gate.inputLabel} required>
                                        <Input id="activation-bootstrap-token" type="text" dir="ltr" autoComplete="off" spellCheck={false}
                                                maxLength={200} value={token} disabled={busy} placeholder={gate.inputPlaceholder}
                                                onChange={(event) => setToken(event.target.value)} />
                                </FormField>
                                {missing && <Alert tone="error">{gate.missing}</Alert>}
                                {showInvalid && <Alert tone="error">{activationErrorMessages.activation_bootstrap_required}</Alert>}
                                <Button type="submit" disabled={busy}>{busy ? gate.busy : gate.submit}</Button>
                                {/* Neither the operator sign-in nor the authenticated license import needs the
                                    anonymous first activation, so this gate must never hide them: a completed
                                    installation whose credential is already consumed still reaches its
                                    operator screen from here. */}
                                <p className="text-sm leading-7 text-sub">
                                        {gate.operatorHint}{' '}
                                        <a className="font-extrabold text-lic-blue underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-lic-navy/35"
                                                href={operatorSignInHref}>{gate.operatorAction}</a>
                                </p>
                        </form>
                </ActivationShell>
        );
}

/** The third fact of the summary strip: the expiry of an active license, otherwise the reason of the state. */
function thirdTileOf(status: LicensingStatus | null): StatusTile {
        if (status?.state === 'active') return { label: 'تاریخ انقضا', value: formatDate(status.license?.expiresAtUtc, '—'), ltr: true };
        return { label: 'علت وضعیت', value: statusReasonLabel(status?.errorCode, status?.state) };
}

/**
 * Facts of the license the server returned, shown as chips (no internal identifiers, no subsystem
 * codes). The server decides who receives the summary: the page only shows what came back, for
 * an active license and for a restricted one alike.
 */
function detailsOf(status: LicensingStatus | null): StatusDetail[] {
        if ((status?.state !== 'active' && status?.state !== 'restricted') || !status.license) return [];
        const details: StatusDetail[] = [];
        if (typeof status.license.maxCompanies === 'number') details.push({ label: 'سقف شرکت‌ها', value: persianNumber(status.license.maxCompanies) });
        const subsystemCount = status.license.subsystems?.length ?? 0;
        if (subsystemCount > 0) details.push({ label: 'تعداد زیرسیستم‌های مجاز', value: persianNumber(subsystemCount) });
        // An active license already shows its expiry in the summary strip.
        if (status.state === 'restricted' && status.license.expiresAtUtc) details.push({ label: 'تاریخ انقضا', value: formatDate(status.license.expiresAtUtc, '—') });
        return details;
}

/** The access note appears only when the server returned no license summary at all (not for a summary with empty optional fields). */
function detailsNoteOf(status: LicensingStatus | null): string | undefined {
        if ((status?.state === 'active' || status?.state === 'restricted') && !status.license) {
                return 'جزئیات مجوز فقط برای حساب زیرساخت نمایش داده می‌شود.';
        }
        // D-169: the state above stays the actual installed license; say explicitly when
        // Development runtime access is nevertheless open, so the two are never conflated.
        return status?.developmentTestBypassEnabled === true
                ? 'دسترسی اجرای توسعه (D-169) روشن است؛ وضعیت واقعی مجوز همان است که بالا نمایش داده شده است.'
                : undefined;
}

/** نمایش وضعیت مجوز و فعال‌سازی با فایل امضاشده (Issue #396؛ D-060/D-098). The server stays the authority on every check. */
function InfrastructureLicenseActivation({ anonymousClosed, remoteBrowser }: { anonymousClosed: boolean; remoteBrowser: boolean }) {
        const [status, setStatus] = useState<LicensingStatus | null>(null);
        const [statusLoaded, setStatusLoaded] = useState(false);
        const [statusError, setStatusError] = useState('');
        const [refreshing, setRefreshing] = useState(false);
        const [envelopeJson, setEnvelopeJson] = useState('');
        const [fileName, setFileName] = useState('');
        const [fileSize, setFileSize] = useState<number | null>(null);
        const [reading, setReading] = useState(false);
        const [fileError, setFileError] = useState('');
        const [pasteError, setPasteError] = useState('');
        const [requestToken, setRequestToken] = useState('');
        const [headerName, setHeaderName] = useState('X-XSRF-TOKEN');
        const [busy, setBusy] = useState(false);
        const [formError, setFormError] = useState('');
        const [reference, setReference] = useState('');
        const [result, setResult] = useState<ImportResult | null>(null);
        /** Monotonic revision of the envelope input; stale async work is dropped (see below). */
        const inputRevisionRef = useRef(0);
        /** Monotonic id of the newest status request; stale responses never overwrite newer ones. */
        const statusRequestRef = useRef(0);

        const loadStatus = useCallback(async () => {
                setStatusError('');
                setRefreshing(true);
                const requestId = ++statusRequestRef.current;
                try {
                        const response = await apiGetRaw('/licensing/status');
                        if (requestId !== statusRequestRef.current) return;
                        if (!response.ok) throw new Error(activationStatusMessages.statusLoadFailed);
                        setStatus((response.body ?? {}) as LicensingStatus);
                } catch (reason) {
                        if (requestId !== statusRequestRef.current) return;
                        setStatus(null);
                        // A failed fetch (TypeError) is a connection problem, not a server answer: keep
                        // the message in Persian instead of surfacing the raw browser error text.
                        setStatusError(isNetworkFailure(reason) ? activationStatusMessages.connection : activationStatusMessages.statusLoadFailed);
                } finally {
                        if (requestId === statusRequestRef.current) {
                                setStatusLoaded(true);
                                setRefreshing(false);
                        }
                }
        }, []);

        useEffect(() => {
                void loadStatus();
                let cancelled = false;
                // The runtime gate keeps only the /api/v1/licensing and /api/v1/provisioning prefixes
                // reachable in Unlicensed/Invalid/Restricted states. The provisioning-prefix token
                // endpoint returns the same antiforgery token, so the wizard stays usable in exactly
                // its recovery states without touching the owner-gated gate configuration.
                apiGetRaw('/provisioning/enrollment/antiforgery').then((tokenResult) => {
                        if (cancelled || !tokenResult.ok) return;
                        const body = (tokenResult.body ?? {}) as AntiforgeryResponse;
                        setRequestToken(body.requestToken ?? '');
                        setHeaderName(body.headerName ?? 'X-XSRF-TOKEN');
                }).catch(() => { /* the submit path reports the missing token explicitly */ });
                return () => { cancelled = true; };
        }, [loadStatus]);

        /** Forgets the current selection and every message about it; stale async reads are dropped by the revision. */
        function resetSelection() {
                ++inputRevisionRef.current;
                setEnvelopeJson('');
                setFileName('');
                setFileSize(null);
                setReading(false);
                setFileError('');
                setPasteError('');
                setFormError('');
                setReference('');
                setResult(null);
        }

        async function chooseFile(file: File | null) {
                // Invalidate the previous selection first: a malformed or oversized replacement must
                // never leave the earlier envelope eligible for submission.
                resetSelection();
                const revision = inputRevisionRef.current;
                if (!file) return;
                if (file.size > MaximumEnvelopeChars) {
                        setFileError(activationStatusMessages.fileTooLarge);
                        return;
                }
                setFileName(file.name);
                setFileSize(file.size);
                setReading(true);
                let text: string;
                try {
                        text = await file.text();
                } catch {
                        if (revision !== inputRevisionRef.current) return;
                        setReading(false);
                        setFileName('');
                        setFileSize(null);
                        setFileError(activationStatusMessages.invalidFile);
                        return;
                }
                if (revision !== inputRevisionRef.current) return;
                setReading(false);
                if (text.length > MaximumEnvelopeChars) {
                        setFileName('');
                        setFileSize(null);
                        setFileError(activationStatusMessages.fileTooLarge);
                        return;
                }
                try {
                        JSON.parse(text);
                } catch {
                        setFileName('');
                        setFileSize(null);
                        setFileError(activationStatusMessages.invalidFile);
                        return;
                }
                setEnvelopeJson(text);
        }

        function changePaste(value: string) {
                // A paste is a new input revision: a pending slow file read must never overwrite it
                // (and vice versa). Typing replaces a chosen file.
                resetSelection();
                setEnvelopeJson(value);
        }

        async function submit(event: FormEvent<HTMLFormElement>) {
                event.preventDefault();
                if (busy) return;
                const trimmed = envelopeJson.trim();
                if (!trimmed) {
                        setFormError(activationStatusMessages.nothingSelected);
                        return;
                }
                // Pasted content gets the same client-side checks as a selected file; the server
                // re-validates everything and stays fail-closed either way.
                const fromFile = fileName !== '';
                if (trimmed.length > MaximumEnvelopeChars) {
                        if (fromFile) setFileError(activationStatusMessages.fileTooLarge);
                        else setPasteError(activationStatusMessages.contentTooLarge);
                        return;
                }
                try {
                        JSON.parse(trimmed);
                } catch {
                        if (fromFile) setFileError(activationStatusMessages.invalidFile);
                        else setPasteError(activationStatusMessages.invalidContent);
                        return;
                }
                if (!requestToken) {
                        setFormError(activationStatusMessages.securityTokenMissing);
                        return;
                }
                setBusy(true);
                setFormError('');
                setFileError('');
                setPasteError('');
                setReference('');
                setResult(null);
                const submittedRevision = inputRevisionRef.current;
                try {
                        const response = await apiPostJson(
                                '/licensing/import',
                                { envelopeJson: trimmed },
                                { headerName, requestToken },
                        );
                        if (!response.ok) {
                                const parsed = parseCustomerError(response.status, response.body);
                                setReference(parsed.correlationId ?? '');
                                throw new ImportFailure(importErrorMessage(response.status, parsed.code));
                        }
                        const body = (response.body ?? {}) as ImportResult;
                        setResult(body);
                        // Only clear the form when the operator has not started entering a new envelope
                        // while the import was in flight.
                        if (submittedRevision === inputRevisionRef.current) {
                                setEnvelopeJson('');
                                setFileName('');
                                setFileSize(null);
                        }
                        await loadStatus();
                } catch (reason) {
                        // A failed fetch (TypeError) is a connection problem, not a server answer: show the
                        // Persian message instead of the browser error text.
                        setFormError(reason instanceof ImportFailure ? reason.message : activationStatusMessages.connection);
                } finally {
                        setBusy(false);
                }
        }

        const view = busy
                ? licenseStateView(status?.state, true)
                : statusError
                        ? statusUnknownView
                        : !statusLoaded
                                ? statusCheckingView
                                : licenseStateView(status?.state);
        const active = !busy && !statusError && status?.state === 'active';

        return (
                <ActivationShell
                        title={pageTitle}
                        subtitle={pageSubtitle}
                        headerAction={(
                                <>
                                        {/* The gate-admitted operator sign-in is always offered (E2E contract); the dashboard link joins it only for an active license. */}
                                        {active ? (
                                                <a className="rounded-lg px-3 py-2 font-semibold hover:bg-white/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-lic-gold" href="/app/">داشبورد</a>
                                        ) : null}
                                        <a className="rounded-lg px-3 py-2 font-semibold hover:bg-white/10 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-lic-gold" href={operatorSignInHref}>ورود با حساب اپراتور نصب</a>
                                </>
                        )}
                >
                        <div className="flex flex-col gap-6">
                                <LicenseStatusPanel
                                        view={view}
                                        deploymentMode={status?.deploymentMode}
                                        third={thirdTileOf(statusError ? null : status)}
                                        details={detailsOf(status)}
                                        note={detailsNoteOf(status)}
                                        refreshing={refreshing}
                                        onRefresh={() => void loadStatus()}
                                        error={statusError}
                                />
                                <div className="grid grid-cols-1 items-start gap-6 lg:grid-cols-[minmax(0,1fr)_18.5rem]">
                                        <ActivationCard
                                                intro={cardIntro}
                                                onSubmit={(event) => void submit(event)}
                                                file={{
                                                        fileName,
                                                        fileSize,
                                                        reading,
                                                        error: fileError,
                                                        disabled: busy,
                                                        onFileChosen: (file) => void chooseFile(file),
                                                        onClear: resetSelection,
                                                }}
                                                paste={{
                                                        value: fileName ? '' : envelopeJson,
                                                        onChange: changePaste,
                                                        error: pasteError,
                                                        disabled: busy,
                                                }}
                                                busy={busy}
                                                submitDisabled={reading}
                                                formError={formError}
                                                reference={reference}
                                                extra={(
                                                        <div className="flex flex-col gap-2 text-xs leading-6 text-sub">
                                                                {remoteBrowser && (
                                                                        <p role="note" className="font-semibold text-title">{text.remoteActivationNote}</p>
                                                                )}
                                                                {anonymousClosed && statusLoaded && status?.state !== 'active' && (
                                                                        <p role="note" className="font-semibold text-title">{text.anonymousClosedNote}</p>
                                                                )}
                                                                <p>{text.operatorNote}</p>
                                                        </div>
                                                )}
                                                success={result ? (result.alreadyInstalled ? activationStatusMessages.alreadyInstalled : activationStatusMessages.activated) : undefined}
                                        />
                                        <SecurityAssuranceCard />
                                </div>
                        </div>
                </ActivationShell>
        );
}

/** An import failure whose message is already customer-safe Persian (a thrown value never carries server text). */
class ImportFailure extends Error {}
