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

/** Codes sold on this installation-level path; the server refuses every other one. */
const OFFERED = SUBSYSTEM_CATALOG.filter(entry => entry.code !== 'TRADE_IMPORT');
const labelOf = (code: string) => SUBSYSTEM_CATALOG.find(entry => entry.code === code)?.label ?? code;

type Props = {
  license: { id: string; number: string; rowVersion: string; subsystems: string[] };
  onClose: (changed: boolean) => void;
  onSavingChange?: (saving: boolean) => void;
};

/** Changes the subsystems of an issued installation-level license and hands out the new lock file (D-158). */
export function LicenseSubsystems({ license, onClose, onSavingChange }: Props) {
  const [selected, setSelected] = useState(license.subsystems);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const [unknown, setUnknown] = useState(false);
  // Codes of the signed license that cannot be sold here stay visible, so the operator can remove them.
  const unsupported = license.subsystems.filter(code => !OFFERED.some(entry => entry.code === code));
  const blocked = unsupported.filter(code => selected.includes(code));
  const added = selected.filter(code => !license.subsystems.includes(code));
  const removed = license.subsystems.filter(code => !selected.includes(code));

  function toggle(code: string, checked: boolean) {
    setError('');
    setSelected(checked ? [...selected, code] : selected.filter(item => item !== code));
  }

  function review() {
    if (blocked.length > 0) return setError('زیرسیستم‌های علامت‌خوردهٔ «پشتیبانی نمی‌شود» را بردارید؛ سرور قفل جدید را با آن‌ها نمی‌سازد.');
    if (added.length === 0 && removed.length === 0) return setError(messages.subsystems_unchanged!);
    setError('');
    setConfirming(true);
  }
  const path = `/api/vendor/licenses/${encodeURIComponent(license.id)}`;

  async function failureOf(response: Response): Promise<string> {
    if (response.status === 403) return 'برای این کار مجوز مدیریت و صدور لایسنس لازم است.';
    const code = ((await response.json().catch(() => null)) as { error?: string } | null)?.error ?? '';
    return messages[code] ?? `عملیات ناموفق بود (کد ${code || response.status}).`;
  }

  /** The stored lock stays available after a reload or a lost answer, not only right after a save. */
  const downloadButton = <Button type="button" variant={done ? 'default' : 'outline'} disabled={busy}
    onClick={() => void download()}>{done ? 'دریافت فایل قفل' : 'دریافت فایل قفل فعلی'}</Button>;

  async function save() {
    setBusy(true);
    onSavingChange?.(true);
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
      // The change may be stored; closing then reloads the list, so the next try starts from the real state.
      const lost = reason instanceof TypeError;
      if (lost) setUnknown(true);
      setError(!lost && reason instanceof Error ? reason.message : 'پاسخ سرور نرسید؛ شاید قفل ساخته شده باشد. فرم را ببندید و وضعیت لایسنس را در فهرست ببینید.');
    } finally {
      setBusy(false);
      setConfirming(false);
      onSavingChange?.(false);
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
    <fieldset disabled={busy || done || confirming} className="flex flex-wrap gap-4">
      {OFFERED.map(entry => <label key={entry.code} className="flex items-center gap-2 text-sm">
        <input type="checkbox" checked={selected.includes(entry.code)}
          onChange={event => toggle(entry.code, event.target.checked)} />
        {entry.label}
      </label>)}
      {unsupported.map(code => <label key={code} className="flex items-center gap-2 text-sm text-destructive">
        <input type="checkbox" checked={selected.includes(code)} disabled={!selected.includes(code)}
          onChange={event => toggle(code, event.target.checked)} />
        {labelOf(code)} (در این مسیر پشتیبانی نمی‌شود)
      </label>)}
    </fieldset>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {done && <p role="status" className="text-sm">قفل جدید ساخته شد. فایل را دریافت و در برنامهٔ مشتری وارد کنید؛ تا آن زمان برنامه با قفل قبلی کار می‌کند. زیرسیستمِ تازه‌اضافه‌شده باید برای هر شرکت در برنامهٔ مشتری هم فعال شود.</p>}
    {confirming && <div role="group" aria-label="تأیید تغییر زیرسیستم‌ها" className="space-y-1 rounded-md border border-border p-3 text-sm">
      {added.length > 0 && <p>اضافه می‌شود: <b>{added.map(labelOf).join('، ')}</b></p>}
      {removed.length > 0 && <p>حذف می‌شود: <b>{removed.map(labelOf).join('، ')}</b></p>}
      <p>لایسنس دوباره امضا و قفل جدید ساخته می‌شود.</p>
    </div>}
    <div className="flex flex-wrap gap-2">
      {!done && <Button type="button" disabled={busy || selected.length === 0} onClick={() => confirming ? void save() : review()}>
          {busy ? 'در حال ساخت قفل…' : confirming ? 'تأیید و ساخت قفل جدید' : 'ذخیره و ساخت قفل جدید'}</Button>}
      {!confirming && downloadButton}
      {confirming && !busy && <Button type="button" variant="outline" onClick={() => setConfirming(false)}>بازگشت و اصلاح</Button>}
      <Button type="button" variant="outline" disabled={busy} onClick={() => onClose(done || unknown)}>بستن</Button>
    </div>
  </section>;
}
