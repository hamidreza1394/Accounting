// End-to-end verification of the KendoReact Free grid pilot row selection (ADR D-050) in a real
// browser. Runs only in CI (job "e2e"); never counted as passing before that run.
//
// Why a browser is required: KendoReact 18 computes row-click selection through its
// Draggable-based TableSelection layer, whose press/release handlers resolve the pressed and
// released targets with document.elementFromPoint — a layout API jsdom does not implement — so
// no honest jsdom interaction can reach the grid's selection handler. The vitest suite therefore
// covers filtering, search and the empty state, and this spec carries the selection assertions:
// single-row selection, replacing the selection, clearing it, and its compatibility with the
// search filter and numeric paging.
import { expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';

const state = JSON.parse(readFileSync(new URL('../.e2e-state.json', import.meta.url), 'utf8'));
const { admin } = state.users;

test.use({ timezoneId: 'Asia/Tehran' });

async function signIn(page, user) {
  await page.goto('/Account/Login');
  await page.locator('#ViewModel_Username').fill(user.username);
  await page.locator('#ViewModel_Password').fill(user.password);
  await Promise.all([
    page.waitForNavigation({ waitUntil: 'load' }),
    page.locator('form.taraz-login-form button[type="submit"]').click(),
  ]);
}

const SELECTED = (code, title) => `${code} — ${title}`;
const NO_SELECTION = 'هیچ ردیفی انتخاب نشده است (روی یک سطر کلیک کنید)';
const RESET_ALL = 'بازنشانی فیلتر و مرتب‌سازی';

test.describe('kendo grid pilot row selection', () => {
  test('row click selects the row, updates the summary card and the reset clears it', async ({ page }) => {
    await signIn(page, admin);
    await page.goto('/app/ui/kendo-grid-pilot');
    await expect(page.getByRole('heading', { level: 1, name: 'پایلوت جدول کندو (KendoReact Free)' })).toBeVisible();
    await expect(page.getByText(NO_SELECTION)).toBeVisible();

    // Clicking a row selects it and the «ردیف انتخاب‌شده فعلی» card names it.
    await page.getByText('SMP-1405-001').click();
    await expect(page.getByText(SELECTED('SMP-1405-001', 'تجهیز ایستگاه کاری تیم پشتیبانی فنی'))).toBeVisible();
    await expect(page.locator('.k-grid .k-table-tbody tr.k-selected')).toHaveCount(1);

    // Single-row selection: clicking another row replaces the selection.
    await page.getByText('SMP-1405-002').click();
    await expect(page.getByText(SELECTED('SMP-1405-002', 'تمدید گواهی امنیتی شبکه داخلی'))).toBeVisible();
    await expect(page.getByText(SELECTED('SMP-1405-001', 'تجهیز ایستگاه کاری تیم پشتیبانی فنی'))).toHaveCount(0);
    await expect(page.locator('.k-grid .k-table-tbody tr.k-selected')).toHaveCount(1);

    // «بازنشانی فیلتر و مرتب‌سازی» clears the selection with the rest of the grid state.
    await page.getByRole('button', { name: RESET_ALL }).click();
    await expect(page.getByText(NO_SELECTION)).toBeVisible();
    await expect(page.locator('.k-grid .k-table-tbody tr.k-selected')).toHaveCount(0);

    // The KendoReact Free tier keeps the page free of licensing watermarks in the browser too.
    await expect(page.locator('.k-watermark-overlay')).toHaveCount(0);
  });

  test('selection survives paging and works together with the search filter', async ({ page }) => {
    await signIn(page, admin);
    await page.goto('/app/ui/kendo-grid-pilot');
    await expect(page.getByRole('heading', { level: 1, name: 'پایلوت جدول کندو (KendoReact Free)' })).toBeVisible();

    // Select the first row, page away and back: the selection is keyed by the row id.
    await page.getByText('SMP-1405-001').click();
    await expect(page.getByText(SELECTED('SMP-1405-001', 'تجهیز ایستگاه کاری تیم پشتیبانی فنی'))).toBeVisible();
    const pager = page.locator('.k-grid-pager');
    await pager.getByRole('button', { name: /2/ }).click();
    await expect(page.getByText(/6 تا 10 از 12 ردیف/)).toBeVisible();
    await pager.getByRole('button', { name: /1/ }).click();
    await expect(page.getByText(/1 تا 5 از 12 ردیف/)).toBeVisible();
    await expect(page.getByText(SELECTED('SMP-1405-001', 'تجهیز ایستگاه کاری تیم پشتیبانی فنی'))).toBeVisible();
    await expect(page.locator('.k-grid .k-table-tbody tr.k-selected')).toHaveCount(1);

    // The selection works under the global search filter too (row SMP-1405-006 is the barcode reader).
    await page.getByPlaceholderText('جستجو در جدول...').fill('بارکدخوان');
    await expect(page.getByText('SMP-1405-006')).toBeVisible();
    await page.getByText('SMP-1405-006').click();
    await expect(page.getByText(SELECTED('SMP-1405-006', 'خرید بارکدخوان بی‌سیم برای سکوی تحویل'))).toBeVisible();
    await expect(page.locator('.k-grid .k-table-tbody tr.k-selected')).toHaveCount(1);
  });
});
