const messages: Record<string, string> = {
  customer_has_revocation_record: 'این مشتری حذف نشد چون برای قفل او ابطال امضاشده ثبت شده است. برای توقف کار با او «غیرفعال‌کردن مشتری» را بزنید.',
  customer_has_payments: 'این مشتری حذف نشد چون پرداخت ثبت‌شده دارد. برای توقف کار با او «غیرفعال‌کردن مشتری» را بزنید.',
  customer_has_records: 'این مشتری حذف نشد چون رکوردهای او هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید و دوباره تلاش کنید.',
  customer_has_signed_contract: 'این مشتری حذف نشد چون قرارداد امضاشده دارد. برای توقف کار با او «غیرفعال‌کردن مشتری» را بزنید.',
  customer_has_pending_approval: 'برای این مشتری یک درخواست تأیید باز است؛ ابتدا آن را تأیید یا رد کنید.',
  stale_row_version: 'اطلاعات مشتری هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید و دوباره تلاش کنید.',
  invalid_antiforgery_token: 'نشست شما تازه نیست؛ صفحه را بارگذاری مجدد کنید.',
};

/** Asks for confirmation and deletes a customer. Returns null when the operator cancels. */
export async function confirmAndDeleteCustomer(
  id: string, name: string, rowVersion: string,
): Promise<{ deleted: boolean; unknown?: boolean; message: string } | null> {
  if (!window.confirm(`مشتری «${name}» برای همیشه حذف شود؟\nنصب‌ها، لایسنس‌ها و قفل‌های صادرشده، قراردادهای امضانشده و سفارش‌های بدون پرداخت او هم پاک می‌شوند. فایل قفلی که قبلاً به مشتری تحویل شده با این حذف از کار نمی‌افتد. این کار برگشت ندارد.`)) return null;
  const failed = (message: string) => ({ deleted: false, message });
  const unknown = { deleted: false, unknown: true, message: 'نتیجهٔ حذف معلوم نیست؛ ممکن است مشتری حذف شده باشد. اطلاعات تازه‌سازی شد؛ وضعیت را بررسی کنید.' };
  let sent = false;
  try {
    const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
    const token = tokenResponse.ok ? ((await tokenResponse.json()) as { requestToken?: string }).requestToken : undefined;
    if (!token) return failed('دریافت توکن امنیتی ناموفق بود؛ دوباره وارد شوید.');
    sent = true;
    const response = await fetch(`/api/vendor/customers/${encodeURIComponent(id)}/delete`, {
      method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
      body: JSON.stringify({ rowVersion }),
    });
    if (response.ok) return { deleted: true, message: `مشتری «${name}» حذف شد.` };
    if (response.status === 403) return failed('مجوز حذف این مشتری یا رکوردهای وابسته‌اش (نصب، لایسنس، قرارداد یا سفارش) را ندارید.');
    if (response.status === 404) return failed('این مشتری پیدا نشد؛ فهرست را تازه‌سازی کنید.');
    if (response.status >= 500) return unknown;
    const body = (await response.json().catch(() => null)) as { error?: string } | null;
    return failed(messages[body?.error ?? ''] ?? `حذف مشتری ناموفق بود (کد ${body?.error ?? response.status}).`);
  } catch {
    // The server may have deleted the customer before its answer was lost.
    return sent
      ? unknown
      : failed('ارتباط با سرور برقرار نشد؛ مشتری حذف نشده است.');
  }
}
