import { describe, expect, it } from 'vitest';
import {
	activationErrorMessage,
	activationErrorMessages,
	activationStatusFallbacks,
	adminPasswordFormText,
	firstActivationText,
} from './firstActivationMessages';

/** Terms that must never reach a customer screen. */
const technicalTerms = ['Exception', 'Endpoint', 'Infrastructure', 'PKCS', 'Signing Provider', 'localhost', 'SqlException'];

function expectCustomerSafe(sentence: string) {
	for (const term of technicalTerms) expect(sentence).not.toContain(term);
	// No server code is ever echoed as the sentence itself.
	expect(sentence).not.toMatch(/\b[a-z]+_[a-z_]+\b/);
	expect(sentence).toMatch(/[\u0600-\u06FF]/);
}

function sentencesOf(table: Record<string, unknown>): string[] {
	return Object.values(table).flatMap((value) =>
		typeof value === 'function' ? [String((value as (argument: string) => unknown)('نمونه'))].map((item) => item.replace(/,/g, '')) : [String(value)]);
}

describe('activationErrorMessage', () => {
	it('maps every code of the activation endpoints to one Persian sentence', () => {
		for (const [code, sentence] of Object.entries(activationErrorMessages)) {
			expect(activationErrorMessage(400, code)).toBe(sentence);
			expectCustomerSafe(sentence);
		}
	});

	it('explains the refused activation of a server that lost its installation binding (409)', () => {
		const sentence = activationErrorMessage(409, 'installation_binding_missing');
		expect(sentence).toBe(activationErrorMessages.installation_binding_missing);
		expect(sentence).toContain('شناسهٔ نصب');
		expect(sentence).toContain('چیزی ذخیره نشد');
	});

	it('falls back by status without echoing an unknown code', () => {
		expect(activationErrorMessage(404)).toBe(activationStatusFallbacks.notFound);
		expect(activationErrorMessage(429)).toBe(activationErrorMessages.activation_rate_limited);
		expect(activationErrorMessage(503, 'some_unknown_code')).toBe(activationStatusFallbacks.serviceUnavailable);
		expect(activationErrorMessage(500, 'some_unknown_code')).toBe(activationStatusFallbacks.generic);
		expect(activationErrorMessage(500, 'some_unknown_code')).not.toContain('some_unknown_code');
	});
});

describe('first activation page text', () => {
	it('is Persian customer copy without technical terms', () => {
		for (const sentence of [...sentencesOf(firstActivationText), ...sentencesOf(adminPasswordFormText)]) {
			expectCustomerSafe(sentence);
		}
	});

	it('keeps the labels the password policy hint is inserted into', () => {
		expect(firstActivationText.passwordLabel('حداقل ۱۲ نویسه')).toBe('گذرواژه (حداقل ۱۲ نویسه)');
		expect(adminPasswordFormText.newPasswordLabel('حداقل ۱۲ نویسه')).toBe('گذرواژه جدید (حداقل ۱۲ نویسه)');
		expect(firstActivationText.issuedForCompany('شرکت آزمایشی')).toEqual(['این فایل برای شرکت ', 'شرکت آزمایشی', ' صادر شده است.']);
	});
});
