// E2E of the Infrastructure import fallback on /licensing/activation (D-142).
//
// The mandatory gate routes every unlicensed browser navigation to the activation page without
// credentials, and when the anonymous first-activation surface is off (the shipped default) that
// page renders the Infrastructure import fallback. This spec pins the recovery loop the CodeRabbit
// review asked for: the fallback carries the exact gate-admitted sign-in destination
// (/Account/Login?ReturnUrl=%2Flicensing%2Factivation), the sign-in form really opens (never a raw
// JSON denial), and a signed-in infrastructure operator lands back on the import surface. The
// /licensing/import endpoint itself stays Infrastructure-only server-side; nothing anonymous is
// opened by any of these steps.
//
// The browser host is a licensed installation (see lib/licensingPreflight.mjs), so the gate serves
// the page directly; the fallback screen and the recovery sign-in destination behave identically in
// every license state because the gate admits both paths before the license stage.
import { expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';

const state = JSON.parse(readFileSync(new URL('../.e2e-state.json', import.meta.url), 'utf8'));

// Every page records script errors; a silent React crash must not read as a green run.
test.beforeEach(async ({ page }) => {
  page.__errors = [];
  page.on('pageerror', (error) => page.__errors.push(error.message));
});

test.afterEach(async ({ page }) => {
  expect(page.__errors, `script errors on ${page.url()}`).toEqual([]);
});

const loginLink = 'a[href="/Account/Login?ReturnUrl=%2Flicensing%2Factivation"]';

test('the import fallback offers the infrastructure sign-in without requiring credentials to see the page', async ({ page }) => {
  await page.goto('/licensing/activation');

  await expect(page.getByRole('heading', { level: 1, name: 'فعال‌سازی مجوز فرانو' })).toBeVisible();
  const link = page.locator(loginLink);
  await expect(link).toBeVisible();

  // The link is the gate-admitted recovery destination: clicking it opens the sign-in form, never
  // a raw JSON denial and never an anonymous activation API.
  await link.click();
  await expect(page).toHaveURL(/\/Account\/Login\?ReturnUrl=%2Flicensing%2Factivation/i);
  await expect(page.locator('#ViewModel_Username')).toBeVisible();
  await expect(page.locator('#ViewModel_Password')).toBeVisible();
});

test('an infrastructure operator signs in through the fallback link and reaches the import surface', async ({ page }) => {
  await page.goto('/licensing/activation');
  await page.locator(loginLink).click();
  await expect(page).toHaveURL(/\/Account\/Login\?ReturnUrl=%2Flicensing%2Factivation/i);

  // The seeded installation master is the infrastructure operator; non-infrastructure accounts are
  // refused by the sign-in page itself while the installation has no usable license (D-142).
  await page.locator('#ViewModel_Username').fill(state.master.username);
  await page.locator('#ViewModel_Password').fill(state.master.password);
  await Promise.all([
    page.waitForNavigation({ waitUntil: 'load' }),
    page.locator('form.taraz-login-form button[type="submit"]').click(),
  ]);

  // The local ReturnUrl is honored: the operator lands back on the activation page with the
  // signed-envelope import form ready. The import endpoint still requires the Infrastructure
  // claim server-side; this only proves the operator can reach it.
  await expect(page).toHaveURL(/\/licensing\/activation$/i);
  await expect(page.getByRole('heading', { level: 1, name: 'فعال‌سازی مجوز فرانو' })).toBeVisible();
  // The redesigned import card: its heading, the Persian file chooser button over the native
  // file input (kept in the DOM for the browser file dialog), the paste box and the submit button.
  await expect(page.getByRole('heading', { level: 2, name: 'فعال‌سازی مجوز', exact: true })).toBeVisible();
  await expect(page.getByText(/فعال‌سازی مجوز فقط با حساب زیرساخت/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'انتخاب فایل' })).toBeVisible();
  await expect(page.locator('input[type="file"]')).toBeAttached();
  await expect(page.getByLabel('محتوای بسته مجوز')).toBeVisible();
  await expect(page.getByRole('button', { name: 'فعال‌سازی مجوز', exact: true })).toBeVisible();
});
