import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { formatPersianDate } from '@/lib/date';
import {
  checkFiles, getFiles, getStatus, getTransfer, startTransfer, stopTransfer,
  type CheckResult, type FilePage, type StorageStatus, type TransferState,
} from './api';

type Props = { onUnauthenticated: (error: unknown) => boolean };
type Tab = 'status' | 'files' | 'recycle';

const number = new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 1 });

export function sizeFa(bytes: number): string {
  const units = ['بایت', 'کیلوبایت', 'مگابایت', 'گیگابایت', 'ترابایت'];
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit += 1;
  }
  return `${number.format(value)} ${units[unit]}`;
}

const button = 'rounded-lg border border-line bg-white px-4 py-2 text-sm font-medium text-navy hover:bg-cool focus-visible:outline focus-visible:outline-2 focus-visible:outline-teal-deep disabled:opacity-50';
const primary = 'rounded-lg bg-teal-deep px-4 py-2 text-sm font-medium text-white focus-visible:outline focus-visible:outline-2 focus-visible:outline-gold disabled:opacity-50';
const card = 'rounded-xl border border-line bg-white p-4';
const cell = 'border-b border-line px-3 py-2 text-start';

/** The server sends UTC instants; the list shows the calendar date where the administrator is. */
const dateFa = (utc: string) => formatPersianDate(new Date(/[Zz]|[+-]\d\d:\d\d$/.test(utc) ? utc : `${utc}Z`).toLocaleDateString('en-CA'));

export function FileStoragePage({ onUnauthenticated }: Props) {
  const [tab, setTab] = useState<Tab>('status');
  const [status, setStatus] = useState<StorageStatus | null>(null);
  const [transfer, setTransfer] = useState<TransferState | null>(null);
  const [files, setFiles] = useState<FilePage | null>(null);
  const [page, setPage] = useState(1);
  const [check, setCheck] = useState<CheckResult | null>(null);
  const [confirmed, setConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);

  const fail = useCallback((cause: unknown) => {
    if ((cause as { name?: string } | null)?.name === 'AbortError' || onUnauthenticated(cause)) return;
    setError(cause instanceof ApiError && cause.status === 403
      ? 'فقط مدیر سیستم به این صفحه دسترسی دارد.'
      : 'انجام درخواست ممکن نشد. دوباره تلاش کنید.');
  }, [onUnauthenticated]);

  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      const [nextStatus, nextTransfer] = await Promise.all([getStatus(signal), getTransfer(signal)]);
      setStatus(nextStatus);
      setTransfer(nextTransfer);
      setError('');
    } catch (cause) {
      fail(cause);
    }
  }, [fail]);

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [load]);

  // While a transfer runs, its progress is read every two seconds.
  const running = transfer?.running ?? false;
  useEffect(() => {
    if (!running) return;
    const timer = window.setInterval(() => void load(), 2000);
    return () => window.clearInterval(timer);
  }, [running, load]);

  useEffect(() => {
    if (tab === 'status') return;
    const controller = new AbortController();
    setFiles(null);
    getFiles(tab === 'recycle', page, controller.signal).then(setFiles).catch(fail);
    return () => controller.abort();
  }, [tab, page, fail, attempt]);

  const act = async (work: () => Promise<void>) => {
    setBusy(true);
    setError('');
    try {
      await work();
    } catch (cause) {
      fail(cause);
    } finally {
      setBusy(false);
    }
  };

  const open = (next: Tab) => {
    setTab(next);
    setPage(1);
  };

  return (
    <div className="flex flex-col gap-4 p-4">
      <h1 className="text-xl font-bold text-navy">ذخیره‌سازی فایل‌ها</h1>
      {error && <Alert tone="error" action={<button type="button" className={button} onClick={() => { setError(''); setAttempt((n) => n + 1); void load(); }}>تلاش دوباره</button>}>{error}</Alert>}
      <div role="tablist" aria-label="بخش‌ها" className="flex gap-2">
        {([['status', 'وضعیت و انتقال'], ['files', 'فایل‌ها'], ['recycle', 'سطل بازیافت']] as const).map(([key, label]) => (
          <button key={key} type="button" role="tab" aria-selected={tab === key} className={tab === key ? primary : button} onClick={() => open(key)}>
            {label}
          </button>
        ))}
      </div>

      {tab === 'status' && !status && !error && <p role="status" className="text-sub">در حال خواندن…</p>}

      {tab === 'status' && status && (
        <>
          <section className={card}>
            <h2 className="mb-2 font-bold text-navy">وضعیت</h2>
            {!status.available && <Alert tone="error">پوشهٔ فایل‌ها در دسترس نیست. بارگذاری فایل تا رفع مشکل ممکن نیست.</Alert>}
            <dl className="grid gap-3 sm:grid-cols-3">
              <div>
                <dt className="text-sm text-sub">مسیر روی سرور</dt>
                <dd><bdi dir="ltr" className="break-all">{status.location}</bdi></dd>
              </div>
              <div>
                <dt className="text-sm text-sub">فضای خالی</dt>
                <dd>{status.freeBytes === null ? 'نامشخص' : sizeFa(status.freeBytes)}</dd>
              </div>
              <div>
                <dt className="text-sm text-sub">فایل‌های باقی‌مانده در دیتابیس</dt>
                <dd>{number.format(status.pending)}</dd>
              </div>
            </dl>
          </section>

          <section className={card}>
            <h2 className="mb-2 font-bold text-navy">مصرف هر شرکت</h2>
            {status.companies.length === 0 ? <p className="text-sub">هنوز فایلی ذخیره نشده است.</p> : (
              <div className="overflow-x-auto">
                <table className="w-full text-sm">
                  <thead><tr><th className={cell}>شرکت</th><th className={cell}>تعداد</th><th className={cell}>حجم</th><th className={cell}>در سطل بازیافت</th></tr></thead>
                  <tbody>
                    {status.companies.map((company) => (
                      <tr key={company.companyId}>
                        <td className={cell}>{company.name}</td>
                        <td className={cell}>{number.format(company.files)}</td>
                        <td className={cell}>{sizeFa(company.bytes)}</td>
                        <td className={cell}>{number.format(company.recycledFiles)} ({sizeFa(company.recycledBytes)})</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className={card}>
            <h2 className="mb-2 font-bold text-navy">انتقال فایل‌های دیتابیس به هارد سرور</h2>
            <p className="mb-3 text-sm text-sub">نسخهٔ داخل دیتابیس پاک نمی‌شود. انتقال را می‌توان متوقف کرد و دوباره اجرا کرد.</p>
            {!transfer?.running && (
              <label className="mb-3 flex items-center gap-2 text-sm">
                <input type="checkbox" checked={confirmed} onChange={(event) => setConfirmed(event.target.checked)} />
                از دیتابیس و پوشهٔ فایل‌ها پشتیبان گرفته‌ام.
              </label>
            )}
            {transfer?.running ? (
              <button type="button" className={button} disabled={busy} onClick={() => void act(async () => { await stopTransfer(transfer.runId!); await load(); })}>
                توقف انتقال
              </button>
            ) : (
              <button type="button" className={primary} disabled={busy || !confirmed || !status.available || status.pending === 0}
                onClick={() => void act(async () => { await startTransfer(); setConfirmed(false); await load(); })}>
                شروع انتقال
              </button>
            )}
            {transfer && (transfer.running || transfer.total > 0 || transfer.error) && (
              <div className="mt-3 flex flex-col gap-2 text-sm" aria-live="polite">
                <progress className="w-full" max={Math.max(transfer.total, 1)} value={transfer.moved + transfer.skipped + transfer.failed} aria-label="پیشرفت انتقال" />
                <p>
                  {transfer.running ? 'در حال انتقال' : 'پایان انتقال'}: منتقل‌شده {number.format(transfer.moved)}، ردشده {number.format(transfer.skipped)}،
                  {' '}ناموفق {number.format(transfer.failed)} از {number.format(transfer.total)}
                </p>
                {transfer.error && <Alert tone="error">{transfer.error}</Alert>}
                {transfer.reportPath && <p>گزارش تک‌تک فایل‌ها: <bdi dir="ltr" className="break-all">{transfer.reportPath}</bdi></p>}
                {transfer.problems.length > 0 && (
                  <ul className="flex flex-col gap-1">
                    {transfer.problems.map((item) => (
                      <li key={item.attachmentId} className="border-b border-line py-1">{item.kind}، <bdi>{item.name}</bdi>: {item.reason}</li>
                    ))}
                  </ul>
                )}
              </div>
            )}
          </section>

          <section className={card}>
            <h2 className="mb-2 font-bold text-navy">بررسی سلامت فایل‌ها</h2>
            <p className="mb-3 text-sm text-sub">هر فایل خوانده و با اثر ثبت‌شده مقایسه می‌شود. چیزی تغییر نمی‌کند.</p>
            <button type="button" className={button} disabled={busy} onClick={() => void act(async () => setCheck(await checkFiles()))}>
              {busy ? 'در حال بررسی…' : 'بررسی'}
            </button>
            {check && (
              <div className="mt-3 text-sm" aria-live="polite">
                {check.total === 0 ? <p>همهٔ فایل‌ها سالم‌اند.</p> : (
                  <>
                    <Alert tone="error">{number.format(check.total)} فایل مشکل دارد.</Alert>
                    <ul className="mt-2">
                      {check.problems.map((item) => <li key={item.fileId}>{item.company}، <bdi>{item.name}</bdi>: {item.problem}</li>)}
                    </ul>
                  </>
                )}
              </div>
            )}
          </section>
        </>
      )}

      {tab !== 'status' && (
        <section className={card}>
          {tab === 'recycle' && <p className="mb-2 text-sm text-sub">فایل‌ها ۳۰ روز پس از حذف، اگر هیچ ارجاعی نداشته باشند، پاک می‌شوند.</p>}
          {!files && !error && <p role="status" className="text-sub">در حال خواندن…</p>}
          {files && files.items.length === 0 && <p className="text-sub">فایلی نیست.</p>}
          {files && files.items.length > 0 && (
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead>
                  <tr>
                    <th className={cell}>نام فایل</th><th className={cell}>شرکت</th><th className={cell}>حجم</th><th className={cell}>تاریخ ثبت</th>
                    {tab === 'recycle' && <th className={cell}>پاک‌سازی از</th>}
                  </tr>
                </thead>
                <tbody>
                  {files.items.map((file) => (
                    <tr key={file.id}>
                      <td className={cell}><bdi>{file.name}</bdi></td>
                      <td className={cell}>{file.company}</td>
                      <td className={cell}>{sizeFa(file.size)}</td>
                      <td className={cell}>{dateFa(file.createdAtUtc)}</td>
                      {tab === 'recycle' && <td className={cell}>{file.purgeAfterUtc ? dateFa(file.purgeAfterUtc) : '—'}</td>}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {files && files.total > files.pageSize && (
            <div className="mt-3 flex items-center gap-3 text-sm">
              <button type="button" className={button} disabled={page === 1} onClick={() => setPage(page - 1)}>قبلی</button>
              <span>صفحهٔ {number.format(page)} از {number.format(Math.ceil(files.total / files.pageSize))}</span>
              <button type="button" className={button} disabled={page * files.pageSize >= files.total} onClick={() => setPage(page + 1)}>بعدی</button>
            </div>
          )}
        </section>
      )}
    </div>
  );
}
