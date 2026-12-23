import { useState } from 'react';
import { Button } from '@/components/ui/button';
import { SUBSYSTEM_CATALOG } from '@/lib/subsystemCatalog';

const messages: Record<string, string> = {
  invalid_subsystems: 'حداقل یک زیرسیستم معتبر انتخاب کنید.',
  trade_requires_company_scope: 'بازرگانی فقط در لایسنس شرکت‌محور قابل فروش است.',
  subsystems_unchanged: 'تغییری در زیرسیستم‌ها ندادید.',
  subsystems_change_company_scoped: 'این لایسنس شرکت‌محور است؛ تغییر آن از مسیر Amendment انجام می‌شود.',
  amendment_pending: 'برای این لایسنس یک درخواست Amendment باز است؛ ابتدا تکلیف آن را روشن کنید.',
  stale_row_version: 'لایسنس هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید.',
  license_approval_pending: 'برای این لایسنس یک درخواست تأیید باز است (مثلاً ابطال)؛ ابتدا آن را تصمیم‌گیری کنید.',
  license_not_amendable: 'مشتری یا نصب این لایسنس فعال نیست؛ ابتدا آن را فعال کنید.',
  license_not_issued: 'فقط لایسنس صادرشده را می‌توان تغییر داد.',
  license_amendment_issuance_unavailable: 'امضا انجام نشد؛ سرویس امضا آماده نیست. وضعیت را در «آمادگی سامانه» ببینید.',
  amendment_signing_key_untrusted: 'کلید امضای لایسنس فعلی در فهرست کلیدهای معتبر سرور نیست.',
  amendment_signature_or_payload_invalid: 'لایسنس فعلی معتبر نیست یا منقضی شده است؛ ابتدا آن را تمدید کنید.',
};

type Props = {
  license: { id: string; number: string; rowVersion: string; subsystems: string[] };
  onClose: (changed: boolean) => void;
};

/** Changes the subsystems of an issued installation-level license and hands out the new lock file (D-158). */
export function LicenseSubsystems({ license, onClose }: Props) {
  const [selected, setSelected] = useState(license.subsystems);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState(false);
  const path = `/api/vendor/licenses/${encodeURIComponent(license.id)}`;

  async function failureOf(response: Response): Promise<string> {
    if (response.status === 403) return 'برای این کار مجوز مدیریت و صدور لایسنس لازم است.';
    const code = ((await response.json().catch(() => null)) as { error?: string } | null)?.error ?? '';
    return messages[code] ?? `عملیات ناموفق بود (کد ${code || response.status}).`;
  }

  async function save() {
    setBusy(true);
    setError('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      const token = tokenResponse.ok ? ((await tokenResponse.json()) as { requestToken?: string }).requestToken : undefined;
      if (!token) throw new Error('دریافت توکن امنیتی ناموفق بود؛ دوباره وارد شوید.');
      const response = await fetch(`${path}/subsystems`, {
        method: 'POST', credentials: 'same-origin', cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({ rowVersion: license.rowVersion, subsystems: selected }),
      });
      if (!response.ok) throw new Error(await failureOf(response));
      setDone(true);
    } catch (reason) {
      setError(reason instanceof Error && !(reason instanceof TypeError) ? reason.message : 'ارتباط با سرور برقرار نشد.');
    } finally {
      setBusy(false);
    }
  }

  async function download() {
    setError('');
    try {
      const response = await fetch(`${path}/envelope/export`, { credentials: 'same-origin', cache: 'no-store' });
      if (!response.ok) return setError(await failureOf(response));
      const link = document.createElement('a');
      link.href = URL.createObjectURL(new Blob([await response.text()], { type: 'application/json' }));
      link.download = `farano-lock-${license.number}.json`;
      link.click();
      URL.revokeObjectURL(link.href);
    } catch {
      setError('دریافت فایل قفل ناموفق بود.');
    }
  }

  return <section className="space-y-3 rounded-md border border-border p-4" aria-label="تغییر زیرسیستم‌ها">
    <h2 className="font-semibold">زیرسیستم‌های لایسنس <bdi dir="ltr">{license.number}</bdi></h2>
    <fieldset disabled={busy || done} className="flex flex-wrap gap-4">
      {SUBSYSTEM_CATALOG.filter(entry => entry.code !== 'TRADE_IMPORT').map(entry => <label key={entry.code} className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={selected.includes(entry.code)}
          onChange={event => setSelected(event.target.checked ? [...selected, entry.code] : selected.filter(code => code !== entry.code))} />
        {entry.label}
      </label>)}
    </fieldset>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {done && <p role="status" className="text-sm">قفل جدید ساخته شد. فایل را دریافت و در برنامهٔ مشتری وارد کنید؛ تا آن زمان برنامه با قفل قبلی کار می‌کند. زیرسیستمِ تازه‌اضافه‌شده باید برای هر شرکت در برنامهٔ مشتری هم فعال شود.</p>}
    <div className="flex flex-wrap gap-2">
      {done
        ? <Button type="button" onClick={() => void download()}>دریافت فایل قفل</Button>
        : <Button type="button" disabled={busy || selected.length === 0} onClick={() => void save()}>{busy ? 'در حال ساخت قفل…' : 'ذخیره و ساخت قفل جدید'}</Button>}
      <Button type="button" variant="outline" disabled={busy} onClick={() => onClose(done)}>بستن</Button>
    </div>
  </section>;
}
