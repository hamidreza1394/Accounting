const messages: Record<string, string> = {
  installation_evidence_missing: 'برای این مشتری مدرک نصب معتبری ثبت نشده است؛ تأیید نصب بدون مدرک انجام نمی‌شود.',
  customer_archived: 'این مشتری از فهرست مشتریان فعال خارج شده است؛ تأیید نصب برای آن ممکن نیست.',
  stale_row_version: 'اطلاعات مشتری هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید و دوباره تلاش کنید.',
  invalid_antiforgery_token: 'نشست شما تازه نیست؛ صفحه را بارگذاری مجدد کنید.',
  invalid_row_version: 'نسخه اطلاعات مشتری نامعتبر است؛ فهرست را تازه‌سازی کنید.',
};

/** Asks for confirmation and records the operator's installation confirmation. Returns null when the operator cancels. */
export async function confirmLockInstallation(
  id: string, name: string, rowVersion: string,
): Promise<{ confirmed: boolean; unknown?: boolean; message: string } | null> {
  if (!window.confirm(`نصب قفل برای مشتری «${name}» تأیید شود؟\nاین کار برگشت ندارد؛ پس از تأیید، امکان حذف این مشتری از فهرست فعال وجود نخواهد داشت.`)) return null;
  const failed = (message: string) => ({ confirmed: false, message });
  const unknown = { confirmed: false, unknown: true, message: 'نتیجهٔ تأیید معلوم نیست؛ اطلاعات تازه‌سازی شد؛ وضعیت را بررسی کنید.' };
  let sent = false;
  try {
    const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
    const token = tokenResponse.ok ? ((await tokenResponse.json()) as { requestToken?: string }).requestToken : undefined;
    if (!token) return failed('دریافت توکن امنیتی ناموفق بود؛ دوباره وارد شوید.');
    sent = true;
    const response = await fetch(`/api/vendor/customers/${encodeURIComponent(id)}/confirm-lock-installation`, {
      method: 'POST', credentials: 'same-origin', cache: 'no-store',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
      body: JSON.stringify({ rowVersion }),
    });
    if (response.ok) return { confirmed: true, message: `نصب قفل مشتری «${name}» تأیید شد و برای همیشه ثبت شد.` };
    if (response.status === 403) return failed('مجوز تأیید نصب را ندارید؛ مجوز مدیریت نصب‌ها لازم است.');
    if (response.status === 404) return failed('این مشتری پیدا نشد؛ فهرست را تازه‌سازی کنید.');
    if (response.status >= 500) return unknown;
    const body = (await response.json().catch(() => null)) as { error?: string } | null;
    return failed(messages[body?.error ?? ''] ?? `تأیید نصب ناموفق بود (کد ${body?.error ?? response.status}).`);
  } catch {
    return sent
      ? unknown
      : failed('ارتباط با سرور برقرار نشد؛ تأییدی ثبت نشد.');
  }
}
