import { afterEach, describe, expect, it, vi } from 'vitest';
import { commonStatusMessage, sendJson, SIGNING_KEY_UNTRUSTED_MESSAGE, SIGNING_UNAVAILABLE_MESSAGE } from './vendorApi';

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});

function answer(status: number, body: unknown) {
  vi.stubGlobal('fetch', vi.fn(async (url: string) =>
    url === '/api/auth/antiforgery' ? json(200, { requestToken: 't' }) : json(status, body)));
}

const post = () => sendJson('/api/vendor/x', 'POST', {}, status => commonStatusMessage(status) ?? 'ناموفق');

describe('signer outage message', () => {
  afterEach(() => vi.unstubAllGlobals());

  it.each(['license_issuance_unavailable', 'provisioning_signing_unavailable'])(
    'names the signer for %s instead of the database outage text', async code => {
      answer(503, { error: code });
      await expect(post()).rejects.toThrow(SIGNING_UNAVAILABLE_MESSAGE);
    });

  it.each(['amendment_signing_key_untrusted', 'activation_bundle_revocation_key_untrusted'])(
    'names the signing trust for %s instead of the database outage text', async code => {
      answer(503, { error: code });
      await expect(post()).rejects.toThrow(SIGNING_KEY_UNTRUSTED_MESSAGE);
    });

  it('keeps the transport message for any other 503', async () => {
    answer(503, { error: 'something_else' });
    await expect(post()).rejects.toThrow(commonStatusMessage(503)!);
  });
});
