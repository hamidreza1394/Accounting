// Global pre-flight: the browser host is a fresh server process, and the mandatory gate keeps
// every sign-in 503 fail-closed when its license evaluation regresses. Without this check that
// regression surfaced as 48 identical sign-in timeouts with the cause hidden behind them; it
// now aborts the suite in seconds with the stable licensing status errorCode in the message.
// Read-only: it never writes state and it weakens nothing — the gate itself stays mandatory.
const statusUrl = 'http://localhost:5090/api/v1/licensing/status';

export default async function globalLicensingPreflight() {
  let response;
  try {
    response = await fetch(statusUrl, { headers: { Accept: 'application/json' } });
  } catch (error) {
    throw new Error(`The browser host licensing status endpoint did not answer (${statusUrl}): ${error}`);
  }

  if (response.status !== 200) {
    throw new Error(`The browser host licensing status endpoint answered HTTP ${response.status}.`);
  }

  const status = await response.json();
  if (status.state !== 'active') {
    throw new Error(
      `The browser host is not licensed (state=${status.state}, errorCode=${status.errorCode ?? '<none>'}, `
      + `deploymentMode=${status.deploymentMode}). The mandatory gate would refuse every sign-in. `
      + `Full status: ${JSON.stringify(status)}`,
    );
  }
}
