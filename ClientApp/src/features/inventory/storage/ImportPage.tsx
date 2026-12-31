import { useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { storageChanged } from './changes';
import { fa } from './formModel';
import { fileBase64 } from '../warehouse/api';
import './storage.css';

export type ImportRow = { line: number; problem: string; cells: readonly string[] };

type Props = {
  /** The record being imported, as the user calls it. */
  noun: string;
  crumb: string;
  title: string;
  /** Titles of the values each row shows; the last one carries the check result. */
  columns: readonly string[];
  maxRows: number;
  templateUrl: string;
  check: (content: string) => Promise<ImportRow[]>;
  commit: (content: string, skip: number[]) => Promise<void>;
  errors: (failure: unknown, writing: boolean) => string[];
  onUnauthenticated: (error: UnauthenticatedError) => boolean;
};

/** The one Excel import of every list, in its own tab: take the sample file, check every row, then create the good ones. */
export function ImportPage({ noun, crumb, title, columns, maxRows, templateUrl, check, commit: create, errors: read, onUnauthenticated }: Props) {
  const [file, setFile] = useState<{ name: string; content: string } | null>(null);
  const [rows, setRows] = useState<ImportRow[]>([]);
  const [skip, setSkip] = useState<ReadonlySet<number>>(new Set());
  const [onlyBad, setOnlyBad] = useState(false);
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);
  const [done, setDone] = useState('');

  const good = rows.filter((row) => !row.problem);
  const chosen = good.filter((row) => !skip.has(row.line));
  const shown = onlyBad ? rows.filter((row) => row.problem) : rows;

  async function run(action: () => Promise<void>, writing: boolean) {
    setBusy(true);
    setErrors([]);
    setDone('');
    try {
      await action();
    } catch (failure) {
      if (failure instanceof UnauthenticatedError && onUnauthenticated(failure)) return;
      setErrors(read(failure, writing));
    } finally {
      setBusy(false);
    }
  }

  const pick = (picked: File) =>
    void run(async () => {
      setRows([]);
      setFile(null);
      const content = await fileBase64(picked);
      const checked = await check(content);
      setFile({ name: picked.name, content });
      setRows(checked);
      setSkip(new Set());
      setOnlyBad(false);
    }, false);

  const commit = () =>
    void run(async () => {
      if (!file) return;
      const left = rows.filter((row) => row.problem || skip.has(row.line)).map((row) => row.line);
      await create(file.content, left);
      storageChanged();
      setDone(`${fa(chosen.length)} ${noun} وارد شد.`);
      setFile(null);
      setRows([]);
    }, true);

  const toggle = (line: number) =>
    setSkip((current) => {
      const next = new Set(current);
      if (!next.delete(line)) next.add(line);
      return next;
    });

  return (
    <div className="sc flex flex-col gap-4" dir="rtl">
      <header>
        <p className="text-sm text-sub">{crumb}</p>
        <h1 className="text-xl font-bold text-navy">{title}</h1>
      </header>
      <ol className="list-inside list-decimal text-sm text-sub">
        <li>فایل نمونه را بگیرید و هر {noun} را در یک ردیف بنویسید (حداکثر {fa(maxRows)} ردیف).</li>
        <li>فایل را انتخاب کنید؛ همهٔ ردیف‌ها بررسی می‌شوند و چیزی ثبت نمی‌شود.</li>
        <li>ردیف‌های درست را وارد کنید. ردیف‌های خطادار کنار گذاشته می‌شوند.</li>
      </ol>
      <div className="flex flex-wrap items-center gap-2">
        <a className="btn" href={templateUrl} download>
          دریافت فایل نمونه
        </a>
        <label className="btn pri cursor-pointer focus-within:outline-3 focus-within:outline-teal-deep">
          {busy ? 'در حال بررسی…' : 'انتخاب فایل Excel'}
          <input
            type="file"
            accept=".xlsx"
            className="sr-only"
            disabled={busy}
            onChange={(event) => {
              const picked = event.target.files?.[0];
              event.target.value = '';
              if (picked) pick(picked);
            }}
          />
        </label>
        {file ? <bdi className="text-sm text-sub">{file.name}</bdi> : null}
      </div>
      {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      <p role="status" className="text-sm font-bold text-success">
        {done}
      </p>
      {rows.length > 0 ? (
        <>
          <div className="flex flex-wrap items-center gap-2 text-sm">
            <span>
              {fa(rows.length)} ردیف، {fa(good.length)} درست، {fa(rows.length - good.length)} خطادار
            </span>
            <button type="button" className="btn" aria-pressed={onlyBad} onClick={() => setOnlyBad(!onlyBad)}>
              فقط خطادارها
            </button>
            <button type="button" className="btn" onClick={() => setSkip(new Set())}>
              انتخاب همه
            </button>
            <button type="button" className="btn" onClick={() => setSkip(new Set(good.map((row) => row.line)))}>
              عدم انتخاب همه
            </button>
            <button type="button" className="btn" onClick={() => setSkip(new Set(good.filter((row) => !skip.has(row.line)).map((row) => row.line)))}>
              معکوس کردن
            </button>
            <button type="button" className="btn pri" disabled={busy || chosen.length === 0} onClick={commit}>
              ورود {fa(chosen.length)} {noun}
            </button>
          </div>
          <div className="overflow-x-auto rounded-xl border border-line bg-white">
            <table className="w-full text-sm">
              <thead>
                <tr className="text-start text-sub">
                  {['ورود', 'ردیف', ...columns].map((heading) => (
                    <th key={heading} scope="col" className="p-2 text-start">
                      {heading}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {shown.map((row) => (
                  <tr key={row.line} className="border-t border-line">
                    <td className="p-2">
                      <input
                        type="checkbox"
                        className="size-5"
                        aria-label={`ورود ردیف ${fa(row.line)}`}
                        disabled={Boolean(row.problem)}
                        checked={!row.problem && !skip.has(row.line)}
                        onChange={() => toggle(row.line)}
                      />
                    </td>
                    <td className="p-2">{fa(row.line)}</td>
                    {columns.map((heading, index) => (
                      <td key={heading} className="p-2">
                        <bdi>{row.cells[index]}</bdi>
                        {index === columns.length - 1 ? <p className={row.problem ? 'm-0 text-danger' : 'm-0 text-success'}>{row.problem || 'آمادهٔ ورود'}</p> : null}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      ) : null}
    </div>
  );
}
