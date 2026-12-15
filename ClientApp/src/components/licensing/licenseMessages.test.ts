import { describe, expect, it } from 'vitest';
import {
	activationStatusMessages,
	deploymentLabel,
	importErrorMessage,
	licenseStateView,
	statusCheckingView,
	statusReasonLabel,
	statusUnknownView,
	unknownStatusReason,
} from './licenseMessages';

/** Terms that must never reach a customer screen (mission section 4). */
const technicalTerms = [
	'license_missing', 'No file chosen', 'fail-closed', 'revocation-aware', 'Installation Identity',
	'PKCS#11', 'Signing Provider', 'Infrastructure', 'Exception', 'Endpoint', 'Audit', 'Sequence',
];

function expectCustomerSafe(text: string) {
	for (const term of technicalTerms) expect(text).not.toContain(term);
	expect(text).not.toMatch(/\b[a-z]+_[a-z_]+\b/);
}

describe('licenseStateView', () => {
	it('describes the unlicensed state with the soft red warning copy', () => {
		const view = licenseStateView('unlicensed');
		expect(view.tone).toBe('danger-soft');
		expect(view.title).toBe('مجوز فعال نیست');
		expect(view.description).toBe('مجوز معتبری برای این نصب شناسایی نشده است. برای فعال‌سازی، فایل مجوز صادرشده را ارائه کنید.');
		expect(view.licenseStatusLabel).toBe('فاقد مجوز معتبر');
		expect(view.activationLabel).toBe('غیرفعال');
	});

	it('describes the active state as a success', () => {
		const view = licenseStateView('active');
		expect(view.tone).toBe('success');
		expect(view.title).toBe('مجوز با موفقیت فعال شد');
		expect(view.activationLabel).toBe('فعال');
		expect(view.licenseStatusLabel).toBe('دارای مجوز معتبر');
	});

	it('describes restricted and invalid states distinctly', () => {
		expect(licenseStateView('restricted').tone).toBe('warning');
		expect(licenseStateView('restricted').title).toBe('مجوز محدود شده است');
		expect(licenseStateView('invalid').tone).toBe('danger');
		expect(licenseStateView('invalid').title).toBe('مجوز نامعتبر است');
	});

	it('shows the loading copy while a license is being activated, whatever the stored state is', () => {
		const view = licenseStateView('unlicensed', true);
		expect(view.tone).toBe('progress');
		expect(view.title).toBe('در حال بررسی و فعال‌سازی مجوز...');
	});

	it('treats an unknown or missing state as unlicensed instead of echoing it', () => {
		expect(licenseStateView(undefined).title).toBe('مجوز فعال نیست');
		expect(licenseStateView('weird_internal_state').title).toBe('مجوز فعال نیست');
	});

	it('never contains technical wording', () => {
		for (const state of ['active', 'restricted', 'unlicensed', 'invalid', undefined]) {
			const view = licenseStateView(state);
			for (const text of [view.title, view.description, view.licenseStatusLabel, view.activationLabel]) expectCustomerSafe(text);
		}
	});
});

describe('checking and unknown views', () => {
	it('show neutral copy while the status is loading or unreadable, never "no license"', () => {
		expect(statusCheckingView.tone).toBe('progress');
		expect(statusCheckingView.title).toBe('در حال دریافت وضعیت مجوز...');
		expect(statusUnknownView.tone).toBe('warning');
		expect(statusUnknownView.title).toBe('وضعیت مجوز نامشخص است');
		for (const view of [statusCheckingView, statusUnknownView]) {
			for (const text of [view.title, view.description, view.licenseStatusLabel, view.activationLabel]) expectCustomerSafe(text);
		}
	});
});

describe('statusReasonLabel', () => {
	it('turns internal status codes into Persian reasons', () => {
		expect(statusReasonLabel('license_missing')).toBe('مجوز یافت نشد');
		expect(statusReasonLabel('license_revoked')).toBe('مجوز ابطال شده است');
		expect(statusReasonLabel('license_cloud_expired')).toBe('مجوز منقضی شده است');
		expect(statusReasonLabel('signature_invalid')).toBe('مجوز معتبر نیست');
		expect(statusReasonLabel('license_state_unavailable')).toBe('وضعیت مجوز در دسترس نیست');
	});

	it('falls back to a Persian sentence for unknown codes and never echoes the code', () => {
		const label = statusReasonLabel('brand_new_internal_code');
		expect(label).toBe('نیاز به بررسی');
		expect(label).not.toContain('brand_new_internal_code');
	});

	it('reports "license not found" only for a confirmed unlicensed state or an explicit code', () => {
		expect(statusReasonLabel(undefined, 'unlicensed')).toBe('مجوز یافت نشد');
		expect(statusReasonLabel(null, 'unlicensed')).toBe('مجوز یافت نشد');
		expect(statusReasonLabel('license_missing')).toBe('مجوز یافت نشد');
	});

	it('keeps an unknown or absent state distinct from a missing license', () => {
		for (const state of [undefined, null, '', 'something-new']) {
			const label = statusReasonLabel(undefined, state);
			expect(label).toBe('وضعیت مجوز مشخص نیست');
			expect(label).not.toBe('مجوز یافت نشد');
		}
		expect(statusReasonLabel(undefined)).toBe('وضعیت مجوز مشخص نیست');
		expect(statusReasonLabel(null)).toBe('وضعیت مجوز مشخص نیست');
		expect(unknownStatusReason).toBe('وضعیت مجوز مشخص نیست');
	});

	it('explains restricted, invalid and active states even without a code', () => {
		expect(statusReasonLabel(undefined, 'restricted')).toBe('دسترسی محدود شده است');
		expect(statusReasonLabel(undefined, 'invalid')).toBe('مجوز معتبر نیست');
		expect(statusReasonLabel(undefined, 'active')).toBe('مجوز معتبر است');
		expect(statusReasonLabel(undefined, 'active')).not.toBe('مجوز یافت نشد');
	});

	it('prefers an explicit server code over the state, and marks an unrecognised code for review', () => {
		expect(statusReasonLabel('license_revoked', 'invalid')).toBe('مجوز ابطال شده است');
		expect(statusReasonLabel('brand_new_internal_code', 'unlicensed')).toBe('نیاز به بررسی');
	});

	it('keeps every reason customer safe', () => {
		for (const state of [undefined, 'unlicensed', 'invalid', 'restricted', 'active']) expectCustomerSafe(statusReasonLabel(undefined, state));
	});
});

describe('deploymentLabel', () => {
	it('uses the Persian installation kinds', () => {
		expect(deploymentLabel('dedicated')).toBe('اختصاصی');
		expect(deploymentLabel('cloud')).toBe('اشتراکی');
		expect(deploymentLabel('anything-else')).toBe('نامشخص');
		expect(deploymentLabel(undefined)).toBe('نامشخص');
	});
});

describe('importErrorMessage', () => {
	it('maps access failures to the permission message', () => {
		expect(importErrorMessage(401)).toBe('برای انجام این عملیات، دسترسی لازم را ندارید.');
		expect(importErrorMessage(403)).toBe('برای انجام این عملیات، دسترسی لازم را ندارید.');
	});

	it('maps an unavailable security service without technical wording', () => {
		const message = importErrorMessage(503);
		expect(message).toContain('سرویس‌های امنیتی نصب');
		expectCustomerSafe(message);
	});

	it('maps stable server codes to Persian guidance', () => {
		expect(importErrorMessage(409, 'license_sequence_replay_or_downgrade')).toMatch(/قدیمی‌تر یا تکراری/);
		expect(importErrorMessage(400, 'envelope_invalid')).toBe(activationStatusMessages.invalidFile);
	});

	it('never echoes an unknown server code', () => {
		const message = importErrorMessage(500, 'some_unmapped_server_code');
		expect(message).not.toContain('some_unmapped_server_code');
		expectCustomerSafe(message);
	});

	it('keeps every mapped message customer-safe', () => {
		const codes = [
			'license_import_busy', 'license_import_conflict', 'license_import_concurrency_conflict',
			'license_sequence_replay_or_downgrade', 'license_id_change_requires_reactivation',
			'installation_identity_changed_reactivation_required', 'license_audit_unavailable',
			'installation_identity_proof_unavailable', 'offline_revocation_unavailable', 'envelope_invalid',
		];
		for (const code of codes) expectCustomerSafe(importErrorMessage(400, code));
	});
});

describe('activationStatusMessages', () => {
	it('carries the exact Persian copy of the specification', () => {
		expect(activationStatusMessages.invalidFile).toBe('فایل انتخاب‌شده معتبر نیست. لطفاً فایل مجوز صحیح را انتخاب کنید.');
		expect(activationStatusMessages.connection).toBe('ارتباط با سرور برقرار نشد. لطفاً دوباره تلاش کنید.');
		expect(activationStatusMessages.noAccess).toBe('برای انجام این عملیات، دسترسی لازم را ندارید.');
		expect(activationStatusMessages.activating).toBe('در حال بررسی و فعال‌سازی مجوز...');
	});
});
