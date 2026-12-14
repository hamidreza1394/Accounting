import { describe, expect, it, vi, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { OperationalCommandsPage } from './OperationalCommandsPage';

function jsonResponse(body: unknown, status = 200) {
	return new Response(JSON.stringify(body), {
		status,
		headers: { 'Content-Type': 'application/json' },
	});
}

describe('OperationalCommandsPage', () => {
	afterEach(() => {
		vi.unstubAllGlobals();
	});

	it('loads server operational lock status, applies a signed Vendor command with CSRF, and exposes signed ACK download', async () => {
		const user = userEvent.setup();
		let appliedBody: Record<string, unknown> | null = null;
		let appliedCsrfHeader: string | null = null;

		const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const method = init?.method ?? 'GET';

			if (url.includes('/api/v1/licensing/vendor-commands/status')) {
				return jsonResponse({
					enabled: true,
					executeCommands: true,
					deploymentMode: 'Dedicated',
					operationalControl: {
						installationId: 'ins-01',
						installationLocked: false,
						companyLocked: false,
						isLocked: false,
						lockScope: null,
						activeCompanyLocks: [],
					},
					commands: [
						{
							commandId: '11111111-1111-4111-8111-111111111111',
							installationId: 'ins-01',
							customerReference: 'cus-01',
							companyReference: null,
							sequence: 1,
							action: 'lock',
							reasonCode: 'non_payment',
							state: 'Applied',
							issuedAtUtc: '2026-12-04T10:00:00Z',
							expiresAtUtc: '2026-12-05T10:00:00Z',
							receivedAtUtc: '2026-12-04T10:01:00Z',
							appliedAtUtc: '2026-12-04T10:01:01Z',
							processingMilliseconds: 24,
							acknowledgementResult: 'Applied',
							hasSignedAcknowledgement: true,
						},
					],
				});
			}

			if (url.includes('/api/v1/provisioning/enrollment/antiforgery')) {
				return jsonResponse({ headerName: 'X-CSRF-TOKEN', requestToken: 'tok-123' });
			}

			if (url.includes('/api/v1/licensing/vendor-commands/apply') && method === 'POST') {
				appliedBody = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
				const headers = new Headers(init?.headers);
				appliedCsrfHeader = headers.get('X-CSRF-TOKEN');
				return jsonResponse({
					applied: true,
					replayed: false,
					state: 'Applied',
					acknowledgement: {
						formatVersion: 2,
						keyId: 'customer-ack-1',
						algorithm: 'ECDSA-P256-SHA256',
						acknowledgementJson: '{}',
						signatureBase64: 'AAAA',
					},
				});
			}

			return jsonResponse({}, 404);
		});
		vi.stubGlobal('fetch', fetchMock);

		render(<OperationalCommandsPage />);

		expect(await screen.findByText(/نصب فعال \(بدون قفل عملیاتی\)/)).toBeInTheDocument();
		expect(await screen.findByText(/دانلود رسید \(Applied\)/)).toBeInTheDocument();

		const textarea = screen.getByLabelText(/متن پاکت امضاشده/);
		await user.click(textarea);
		await user.paste('{"formatVersion":1,"keyId":"vendor-1","algorithm":"ECDSA-P256-SHA256","payloadJson":"{}","signatureBase64":"BBBB"}');
		await user.click(screen.getByRole('button', { name: /راستی‌آزمایی و اعمال فرمان/ }));

		await waitFor(() => expect(appliedBody).toEqual({
			formatVersion: 1,
			keyId: 'vendor-1',
			algorithm: 'ECDSA-P256-SHA256',
			payloadJson: '{}',
			signatureBase64: 'BBBB',
		}));
		expect(appliedCsrfHeader).toBe('tok-123');
		expect(await screen.findByRole('button', { name: /دانلود رسید امضاشده \(ACK JSON\)/ })).toBeInTheDocument();
	});
});
