import { useEffect, useState, type DragEvent } from 'react';
import { LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { formatDateTime } from '@/lib/format';
import { attachmentUrl, type Attachment, type CenterDraft, type CenterRef, type HistoryEntry, type Note } from './api';
import { fa, latinDigits } from './formModel';
import { GridTable } from './formParts';
import { Icon } from './icons';

const when = (value: string | null) => (value ? formatDateTime(value) : 'امروز');

export type HistoryState = { entries: HistoryEntry[] | null; error: string | null };

export function StatusLogTab({ history, noun = 'مرکز' }: { history: HistoryState; noun?: string }) {
  if (history.error) return <Alert tone="error">{history.error}</Alert>;
  if (!history.entries) return <LoadingState label="در حال دریافت سوابق…" />;
  const rows = history.entries.flatMap((entry, index) => {
    const status = entry.changes.find((change) => change.field === 'وضعیت' && change.old);
    if (!status) return [];
    const reason = entry.changes.find((change) => change.field === 'دلیل وضعیت')?.new;
    return [{ key: String(index), from: status.old, to: status.new, by: entry.userName, at: entry.occurredAtUtc, memo: reason || '—' }];
  });
  return (
    <GridTable
      label="تاریخچهٔ وضعیت"
      empty={`وضعیت این ${noun} هنوز تغییر نکرده است.`}
      rows={rows}
      rowKey={(row) => row.key}
      columns={[
        { head: 'وضعیت مبدأ', width: '', cell: (row) => row.from },
        { head: 'وضعیت مقصد', width: '', cell: (row) => row.to },
        { head: 'عملیات گردش کار', width: '', cell: () => 'تغییر وضعیت' },
        { head: 'انجام‌دهنده', width: '', cell: (row) => row.by },
        { head: 'تاریخ تغییر', width: '', cell: (row) => formatDateTime(row.at) },
        { head: 'انجام‌شده توسط', width: '', cell: (row) => row.by },
        { head: 'توضیحات', width: '', cell: (row) => row.memo },
      ]}
    />
  );
}

export function AuditTab({ history }: { history: HistoryState }) {
  if (history.error) return <Alert tone="error">{history.error}</Alert>;
  if (!history.entries) return <LoadingState label="در حال دریافت سوابق…" />;
  const rows = history.entries.flatMap((entry, entryIndex) =>
    entry.changes.map((change, index) => ({ ...change, entry, key: `${entryIndex}-${index}` })),
  );
  return (
    <GridTable
      label="سوابق تغییرات"
      empty="تغییری ثبت نشده است."
      rows={rows}
      rowKey={(row) => row.key}
      columns={[
        { head: 'تاریخ', width: 'w-[18%]', cell: (row) => formatDateTime(row.entry.occurredAtUtc) },
        { head: 'کاربر', width: 'w-[16%]', cell: (row) => row.entry.userName },
        { head: 'فیلد', width: 'w-[16%]', cell: (row) => <b>{row.field}</b> },
        { head: 'مقدار قبلی', width: 'w-1/4', cell: (row) => <span className="text-[#5f7080]">{row.old || '—'}</span> },
        { head: 'مقدار جدید', width: 'w-1/4', cell: (row) => row.new || '—' },
      ]}
    />
  );
}

type DraftProps = { draft: CenterDraft; change: (patch: Partial<CenterDraft>) => void };
/** Chat and notes are the same for every record that keeps them. */
type TalkProps = {
  draft: Pick<CenterDraft, 'messages' | 'notes'>;
  change: (patch: Partial<Pick<CenterDraft, 'messages' | 'notes'>>) => void;
  /** Text typed but not yet added to the record; closing the tab would lose it. */
  onUnsent?: (unsent: boolean) => void;
};

function useUnsent(unsent: boolean, report: TalkProps['onUnsent']) {
  useEffect(() => {
    report?.(unsent);
    return () => report?.(false);
  }, [unsent, report]);
}
let localSequence = 0;
const localKey = () => `new-${(localSequence += 1)}`;

export function ChatTab({ draft, change, onUnsent }: TalkProps) {
  const [text, setText] = useState('');
  useUnsent(text.trim() !== '', onUnsent);
  const send = () => {
    if (!text.trim()) return;
    change({ messages: [...draft.messages, { key: localKey(), id: null, text: text.trim(), author: 'کاربر فعلی', createdAtUtc: null }] });
    setText('');
  };
  return (
    <div className="flex flex-col gap-2.5">
      {draft.messages.map((message) => (
        <div key={message.key} className="max-w-[70%] self-start rounded-xl bg-[#eaf5f6] px-3 py-1.5">
          <div className="whitespace-pre-wrap">{message.text}</div>
          <div className="text-[11px] text-[var(--sc-muted)]">
            {message.author}، {when(message.createdAtUtc)}
          </div>
        </div>
      ))}
      {draft.messages.length === 0 ? <div className="empty">گفتگویی نیست. اولین پیام را بنویسید.</div> : null}
      <div className="flex gap-2">
        <input
          className="in"
          aria-label="پیام"
          placeholder="پیام خود را بنویسید…"
          maxLength={1000}
          value={text}
          onChange={(event) => setText(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === 'Enter') send();
          }}
        />
        <button type="button" className="btn pri" onClick={send}>
          ارسال
        </button>
      </div>
    </div>
  );
}

export function NotesTab({ draft, change, notify, onUnsent, locked = false }: TalkProps & { notify: (message: string) => void; locked?: boolean }) {
  const [title, setTitle] = useState('');
  const [text, setText] = useState('');
  const [editing, setEditing] = useState<string | null>(null);
  const [search, setSearch] = useState('');
  // Opening a note for editing only copies it: that is unsent once it differs from what is saved.
  const saved = draft.notes.find((note) => note.key === editing);
  useUnsent(saved ? title !== saved.title || text !== saved.text : title.trim() !== '' || text.trim() !== '', onUnsent);
  const reset = () => {
    setTitle('');
    setText('');
    setEditing(null);
  };
  const save = () => {
    if (!title.trim() && !text.trim()) {
      notify('عنوان یا متن یادداشت را بنویسید.');
      return;
    }
    const data = { title: title.trim() || 'بدون عنوان', text };
    change({
      notes: editing
        ? draft.notes.map((note) => (note.key === editing ? { ...note, ...data } : note))
        : [...draft.notes, { key: localKey(), id: null, ...data, isPinned: false, author: 'کاربر فعلی', createdAtUtc: null }],
    });
    reset();
  };
  const shown = draft.notes
    .filter((note) => !search || `${note.title} ${note.text}`.includes(search))
    .sort((a, b) => Number(b.isPinned) - Number(a.isPinned));
  const pin = (target: Note) => change({ notes: draft.notes.map((note) => (note.key === target.key ? { ...note, isPinned: !note.isPinned } : note)) });

  return (
    <div className="flex flex-col gap-3">
      <fieldset disabled={locked} className="flex flex-col gap-2 rounded-[10px] border border-[var(--sc-line)] bg-[#f8fafb] p-3">
        <input className="in" aria-label="عنوان یادداشت" placeholder="عنوان یادداشت" maxLength={200} value={title} onChange={(event) => setTitle(event.target.value)} />
        <textarea className="in h-[70px] py-1.5" aria-label="متن یادداشت" placeholder="متن یادداشت را بنویسید…" maxLength={2000} value={text} onChange={(event) => setText(event.target.value)} />
        <div className="flex items-center gap-2">
          <button type="button" className="btn pri" onClick={save}>
            {editing ? 'ثبت تغییر یادداشت' : 'افزودن یادداشت'}
          </button>
          <button type="button" className="btn" onClick={reset}>
            انصراف
          </button>
        </div>
      </fieldset>
      <input className="in max-w-xs" aria-label="جستجوی یادداشت" placeholder="جستجو در یادداشت‌ها" value={search} onChange={(event) => setSearch(event.target.value)} />
      {shown.map((note) => (
        <article key={note.key} className={note.isPinned ? 'note pinned' : 'note'}>
          <div className="flex items-center gap-1">
            <b className="flex-1">{note.title}</b>
            <span className="text-[11px] text-[var(--sc-muted)]">
              {note.author}، {when(note.createdAtUtc)}
            </span>
            <button
              type="button"
              className={note.isPinned ? 'tb text-[#d9a24b]' : 'tb text-[#9fb6c6]'}
              aria-label={note.isPinned ? 'برداشتن سنجاق' : 'سنجاق کردن'}
              aria-pressed={note.isPinned}
              disabled={locked}
              onClick={() => pin(note)}
            >
              <Icon name="star" size={16} />
            </button>
            <button
              type="button"
              className="tb"
              aria-label={`ویرایش یادداشت ${note.title}`}
              disabled={locked}
              onClick={() => {
                setEditing(note.key);
                setTitle(note.title);
                setText(note.text);
              }}
            >
              ویرایش
            </button>
            <button type="button" className="tb text-[var(--sc-danger)]" aria-label={`حذف یادداشت ${note.title}`} disabled={locked} onClick={() => change({ notes: draft.notes.filter((item) => item.key !== note.key) })}>
              حذف
            </button>
          </div>
          <div className="whitespace-pre-wrap">{note.text}</div>
        </article>
      ))}
      {shown.length === 0 ? <div className="empty">یادداشتی نیست. از کادر بالا اولین یادداشت را ثبت کنید.</div> : null}
    </div>
  );
}

export type PendingFile = { id: string; file: File };

export function FilesTab({
  canUpload: permitted,
  locked = false,
  recordName = 'مرکز نگهداری',
  centerId,
  url = attachmentUrl,
  saved,
  pending,
  onAdd,
  onRemove,
}: {
  /** Uploading needs the edit permission, also for a record that is being created. */
  canUpload: boolean;
  locked?: boolean;
  recordName?: string;
  centerId: string | null;
  url?: (recordId: string, attachmentId: string) => string;
  saved: Attachment[];
  pending: PendingFile[];
  onAdd: (files: File[]) => void;
  onRemove: (id: string) => void;
}) {
  const rows = [
    ...saved.map((item) => ({ ...item, stored: true })),
    ...pending.map((item) => ({ id: item.id, name: item.file.name, size: item.file.size, stored: false })),
  ];
  const canUpload = permitted && !locked;
  const drop = (event: DragEvent) => {
    event.preventDefault();
    if (canUpload) onAdd(Array.from(event.dataTransfer.files));
  };
  return (
    <div className="flex flex-col gap-3">
      <label className="drop" onDragOver={(event) => event.preventDefault()} onDrop={drop}>
        فایل را اینجا رها کنید یا برای انتخاب کلیک کنید
        <input
          type="file"
          multiple
          disabled={!canUpload}
          className="mx-auto mt-2 block"
          onChange={(event) => {
            onAdd(Array.from(event.target.files ?? []));
            event.target.value = '';
          }}
        />
      </label>
      {permitted ? null : <p className="text-xs text-[var(--sc-warn)]">برای افزودن پیوست، مجوز ویرایش {recordName} لازم است.</p>}
      {rows.map((row) => (
        <div key={row.id} className="flex items-center gap-2.5 rounded-lg border border-[var(--sc-line)] px-3 py-1.5">
          <span className="tag" dir="ltr">
            {(row.name.split('.').pop() ?? '').slice(0, 4)}
          </span>
          <b className="min-w-0 flex-1 truncate">
            {row.stored && centerId ? (
              <a href={url(centerId, row.id)} download>
                {row.name}
              </a>
            ) : (
              row.name
            )}
          </b>
          {row.stored ? null : <span className="text-[11px] text-[var(--sc-warn)]">با ذخیره بارگذاری می‌شود</span>}
          <span className="text-[var(--sc-muted)]">{fa(Math.max(1, Math.round(row.size / 1024)))} کیلوبایت</span>
          <button type="button" className="tb text-[var(--sc-danger)]" aria-label={`حذف پیوست ${row.name}`} disabled={locked} onClick={() => onRemove(row.id)}>
            حذف
          </button>
        </div>
      ))}
    </div>
  );
}

export function ProcessTab({ noun = 'مرکز' }: { noun?: string }) {
  const heads = ['شناسهٔ فرآیند', 'مشخصه', 'عنوان', 'نام فرآیند', 'زمان شروع', 'زمان پایان', 'نسخه'];
  return (
    <div className="table scroll-x text-xs">
      <div className="grid min-w-[640px] grid-cols-7">
        {heads.map((head) => (
          <span key={head} className="th">
            {head}
          </span>
        ))}
        {heads.map((head) => (
          <div key={head} className="p-1">
            <input className="in" aria-label={`فیلتر ${head}`} disabled />
          </div>
        ))}
      </div>
      <div className="empty">فرآیندی به این {noun} وصل نشده است.</div>
    </div>
  );
}

export function TafsiliTab({ draft, change, parents, enabled, setEnabled }: DraftProps & { parents: CenterRef[]; enabled: boolean; setEnabled: (value: boolean) => void }) {
  return (
    <div className="flex flex-col gap-3.5">
      <label className="flex items-center gap-2 font-bold">
        <input type="checkbox" checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
        برای این مرکز تفصیلی ساخته شود
      </label>
      {enabled ? (
        <div className="grid gap-3.5 md:grid-cols-3">
          <label className="l">
            کد *
            <input className="in" dir="ltr" maxLength={20} value={draft.tafsiliCode} onChange={(event) => change({ tafsiliCode: latinDigits(event.target.value) })} />
          </label>
          <label className="l">
            عنوان *
            <input className="in" maxLength={200} value={draft.tafsiliTitle} onChange={(event) => change({ tafsiliTitle: event.target.value })} />
          </label>
          <label className="l">
            عنوان به زبان دوم
            <input className="in" dir="ltr" maxLength={200} value={draft.tafsiliSecondTitle} onChange={(event) => change({ tafsiliSecondTitle: event.target.value })} />
          </label>
          <label className="l">
            شمارهٔ طبقه‌بندی
            <input className="in" dir="ltr" maxLength={20} value={draft.tafsiliClassification} onChange={(event) => change({ tafsiliClassification: event.target.value })} />
          </label>
          <label className="l">
            تفصیلی پدر
            <select className="in" value={draft.tafsiliParentCode} onChange={(event) => change({ tafsiliParentCode: event.target.value })}>
              <option value="">بدون پدر</option>
              {parents.map((parent) => (
                <option key={parent.id} value={parent.tafsiliCode}>
                  {fa(parent.tafsiliCode)} — {parent.tafsiliTitle}
                </option>
              ))}
            </select>
          </label>
          <label className="l">
            ارز پیش‌فرض
            <select className="in" value={draft.tafsiliCurrency} onChange={(event) => change({ tafsiliCurrency: event.target.value })}>
              <option value="">انتخاب نشده</option>
              <option value="irr">ریال</option>
              <option value="usd">دلار</option>
              <option value="eur">یورو</option>
            </select>
          </label>
        </div>
      ) : null}
    </div>
  );
}

/** The related detail accounts. Farano has no detail-account register yet, so the list stays empty. */
/** The warehouses that use this center, as last read from the server (not the unsaved draft). */
export function RelatedWarehouses({ warehouses, onOpen }: { warehouses: { id: string; code: string; name: string }[]; onOpen: (id: string) => void }) {
  return (
    <section className="flex flex-col gap-2">
      <h3 className="text-xs font-bold">انبارهای مرتبط</h3>
      <GridTable
        label="انبارهای مرتبط"
        empty="هیچ انباری به این مرکز وصل نیست."
        rows={warehouses}
        rowKey={(row) => row.id}
        columns={[
          { head: 'کد انبار', width: 'w-32', cell: (row) => <bdi dir="ltr">{row.code}</bdi> },
          { head: 'نام انبار', width: '', cell: (row) => row.name },
          {
            head: 'عملیات',
            width: 'w-28',
            cell: (row) => (
              <button type="button" className="btn" aria-label={`باز کردن انبار ${row.name}`} onClick={() => onOpen(row.id)}>
                باز کردن
              </button>
            ),
          },
        ]}
      />
    </section>
  );
}

export function LinksTab() {
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <select className="in w-80" aria-label="انتخاب تفصیلی" disabled>
          <option>انتخاب تفصیلی برای افزودن…</option>
        </select>
        <button type="button" className="btn pri" disabled>
          افزودن تفصیلی
        </button>
        <div className="flex-1" />
        <input className="in w-60" aria-label="جستجوی تفصیلی" placeholder="جستجو در کد یا عنوان" disabled />
      </div>
      <GridTable<never>
        label="تفصیلی‌های مرتبط"
        empty="تفصیلی‌ای پیدا نشد. دفتر تفصیلی هنوز در برنامه راه‌اندازی نشده است."
        rows={[]}
        rowKey={() => ''}
        columns={['کد تفصیلی', 'عنوان تفصیلی', 'نوع تفصیل', 'پیش‌فرض', 'عملیات'].map((head) => ({ head, width: '', cell: () => null }))}
      />
    </div>
  );
}

