import { useCallback, useContext, useEffect, useMemo, useRef, useState, useSyncExternalStore, type ChangeEvent, type KeyboardEvent, type PointerEvent } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { AppRouteDataContext } from '@/components/AppRoutes';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { formatDate } from '@/lib/format';
import { useFormGuard } from '@/lib/formGuard';
import { useNavigate } from '@/lib/router';
import { centersPrint } from '../inventory/storage/centersPrint';
import { useStorageChanges } from '../inventory/storage/changes';
import { copiedName, fa } from '../inventory/storage/formModel';
import { Icon, type IconName } from '../inventory/storage/icons';
import {
  clampPosition,
  placed,
  placementProblems,
  elementTypes,
  fieldKinds,
  inks,
  loadSharedPrintStore,
  pictureAccept,
  pictureTypes,
  PrintContextChangedError,
  pageSize,
  listGrouping,
  printLines,
  printPages,
  printScope,
  saveSharedPrintStore,
  standardDoc,
  subscribePrint,
  type ElementType,
  type FieldKind,
  type PrintDoc,
  type PrintCells,
  type PrintElement,
  type PrintProfile,
  type PrintLayout,
  type PrintStore,
  type SharedPrintStore,
} from './printModel';
import { PrintSheets } from './PrintSheets';
import { printText } from './text';
import { elementName, PrintPaper, type CardData, type PaperContext } from './PrintPaper';
import '../inventory/storage/storage.css';
import './print.css';

/** One undo step: the document and whether the list grouping was dropped with it. */
type Step = { doc: PrintDoc; dropped: object | null };

export type PrintDesignerProps = {
  /** Which records are printed; centers when not given. */
  profile?: PrintProfile;
  /** The company the layouts belong to; a save that would leave it is refused. */
  companyId: string;
  /** Saving the shared layouts needs the form's edit permission; viewing and printing do not. */
  canEdit: boolean;
  companyName: string;
  periodTitle: string;
  userName: string;
  storageKey: string;
  onUnauthenticated: (error: unknown) => boolean;
};

const tabs = [
  ['layouts', 'چاپ‌ها'],
  ['add', 'افزودن'],
  ['data', 'داده'],
  ['cols', 'ستون‌ها'],
  ['page', 'صفحه'],
  ['style', 'سبک'],
] as const;
type Tab = (typeof tabs)[number][0];
const maxPicture = 300 * 1024;

/** What a failed save says: the two shared-store clashes, refused content, and otherwise the form's own errors. */
function saveError(profile: PrintProfile, reason: unknown): string {
  if (reason instanceof ApiError) {
    if (reason.problemCode === 'inventory_print_template_changed') {
      return 'کاربر دیگری قالب‌های چاپ را تغییر داده است؛ برای دیدن آن، صفحه را تازه کنید.';
    }
    if (reason.problemCode === 'inventory_print_template_other_company') {
      return 'شرکت فعال عوض شده است؛ قالب‌های چاپ این شرکت برای شرکت دیگری ذخیره نمی‌شوند. صفحه را در شرکت درست باز کنید.';
    }
    if (reason.problemCode === 'inventory_print_template_invalid') {
      return 'قالب‌های این صفحه با ساختار قالب سرور سازگار نیستند؛ تصویرها و چاپ‌های قدیمی را بررسی کنید.';
    }
  }
  return profile.errors(reason, true)[0] ?? 'ذخیره نشد.';
}

/** Loads the company's shared layouts before the designer starts, so that nothing is edited over an unread set. */
export function PrintDesigner({ profile = centersPrint, ...props }: PrintDesignerProps) {
  const [shared, setShared] = useState<SharedPrintStore | null>(null);
  const [error, setError] = useState<string | null>(null);
  /** The company of this page changed: what is on screen belongs to another one, so it may not be printed. */
  const [blocked, setBlocked] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const { storageKey, companyId, onUnauthenticated } = props;
  // A print request may name a layout that was saved after this tab read the company's layouts, so it reads again.
  const wanted = useSyncExternalStore(subscribePrint, () => printScope(profile.kind).layoutId);
  const lastWanted = useRef(wanted);
  useEffect(() => {
    if (lastWanted.current === wanted) return;
    lastWanted.current = wanted;
    if (wanted) setAttempt((n) => n + 1);
  }, [wanted]);
  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    loadSharedPrintStore(storageKey, profile, companyId, controller.signal).then(
      (next) => {
        if (controller.signal.aborted) return;
        setBlocked(false);
        setShared(next);
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && onUnauthenticated(reason))) return;
        // A work context that moved is not an ordinary refresh failure: nothing of the old company is kept on screen.
        setBlocked(reason instanceof PrintContextChangedError);
        setError(reason instanceof PrintContextChangedError ? reason.message : (profile.errors(reason, false)[0] ?? null));
      },
    );
    return () => controller.abort();
    // The session callback is a new function on each render of the route and must not reload the layouts.
  }, [attempt, storageKey, profile, companyId]);

  // Only a first read that never arrived, or a page of another company, replaces the editor; a failed refresh keeps
  // it and what is typed in it.
  if (error && (!shared || blocked)) return <ErrorState message={error} onRetry={() => setAttempt((n) => n + 1)} />;
  if (!shared) return <LoadingState label="در حال آماده‌سازی چاپ…" />;
  return <Designer {...props} profile={profile} shared={shared} refreshError={error} onRefresh={() => setAttempt((n) => n + 1)} />;
}

function Designer({
  profile,
  shared,
  companyId,
  canEdit,
  companyName,
  periodTitle,
  userName,
  onUnauthenticated,
  refreshError,
  onRefresh,
}: PrintDesignerProps & { profile: PrintProfile; shared: SharedPrintStore; refreshError: string | null; onRefresh: () => void }) {
  const navigate = useNavigate();
  // The rows must still belong to the company this page was opened for: the session names the period it
  // expects, and a response that names another one is refused like a template of another company.
  const session = useContext(AppRouteDataContext);
  const [store, setStore] = useState<PrintStore>(shared.store);
  const version = useRef(shared.rowVersion);
  const [saving, setSaving] = useState(false);
  const [current, setCurrent] = useState(() => store.layouts.find((l) => l.id === printScope(profile.kind).layoutId)?.id ?? store.defaultId);
  const [past, setPast] = useState<Step[]>([]);
  const [future, setFuture] = useState<Step[]>([]);
  const [selected, setSelected] = useState<number | null>(null);
  const [tab, setTab] = useState<Tab>('layouts');
  const [zoom, setZoom] = useState(1);
  const [page, setPage] = useState(1);
  const [message, setMessage] = useState(() => {
    const notes: string[] = [];
    if (shared.unshared) {
      notes.push(
        canEdit
          ? 'قالب‌های این مرورگر هنوز برای شرکت ذخیره نشده‌اند؛ «ذخیرهٔ قالب» را بزنید.'
          : 'قالب‌های این مرورگر برای شرکت ذخیره نشده‌اند و ذخیرهٔ آن‌ها مجوز ویرایش می‌خواهد.',
      );
    }
    // A picture of an older template stays out of the saved layout, and the user is told which formats are kept.
    if (shared.unreadablePictures > 0) {
      notes.push(
        `${fa(shared.unreadablePictures)} تصویر از قالب‌های ذخیره‌شده با فرمت پشتیبانی‌نشده بود و کنار گذاشته شد؛ فقط PNG، JPEG، GIF و WebP پذیرفته می‌شود.`,
      );
    }
    return notes.join(' ');
  });
  const [data, setData] = useState<PrintCells[] | null>(null);
  const [recordId, setRecordId] = useState<string | null>(printScope(profile.kind).recordId);
  const [card, setCard] = useState<CardData | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [printing, setPrinting] = useState(false);
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const [copies, setCopies] = useState(1);
  const [job, setJob] = useState<{ layouts: PrintLayout[]; copies: number } | null>(null);
  // Layouts reach the company only through «ذخیرهٔ قالب», so unsaved work is guarded like any form.
  const [kept, setKept] = useState(() => JSON.stringify(store));
  useFormGuard({ dirty: JSON.stringify(store) !== kept, saving, title: 'طراحی چاپ' });
  // The company's layouts were read again: they are taken over only when nothing here is unsaved.
  const loaded = useRef(shared);
  useEffect(() => {
    if (loaded.current === shared) return;
    loaded.current = shared;
    if (JSON.stringify(store) !== kept) {
      // The refreshed layouts cannot be adopted over unsaved work; a pending copy of a layout this tab
      // has not seen must say so instead of silently waiting forever.
      if (printScope(profile.kind).action === 'copy') setMessage('برای کپی قالب درخواستی، تغییرهای ذخیره‌نشده را ذخیره یا بازگرداندن و صفحه را تازه کنید.');
      return;
    }
    version.current = shared.rowVersion;
    setStore(shared.store);
    setKept(JSON.stringify(shared.store));
    // The print that asked for the refresh names the layout it wants; it is there now, opened as a fresh layout so
    // that undo cannot reach into another one.
    const asked = printScope(profile.kind).layoutId;
    if (asked && shared.store.layouts.some((l) => l.id === asked)) open(asked);
  }, [shared, store, kept, profile.kind]);
  const request = useSyncExternalStore(subscribePrint, () => printScope(profile.kind));
  const handled = useRef(request);
  // The list's grouping leads until the user chooses another one here; a new print from the list brings it back.
  const [dropped, setDropped] = useState<typeof request | null>(null);
  const fromList = request.ids && request.groups && dropped !== request ? { ids: request.ids, groups: request.groups } : undefined;
  useEffect(() => {
    if (handled.current === request) return;
    handled.current = request;
    if (request.layoutId && store.layouts.some((l) => l.id === request.layoutId)) open(request.layoutId);
    if (request.recordId) setRecordId(request.recordId);
    setAttempt((n) => n + 1);
  });
  useStorageChanges(() => setAttempt((n) => n + 1));
  const drag = useRef<{ id: number; cx: number; cy: number; x: number; y: number; scale: number; before: PrintDoc; moved: boolean } | null>(null);

  // A sheet wider than the stage starts scaled down so that it is seen whole.
  const fitted = useRef(false);
  const fit = (stage: HTMLElement | null) => {
    if (!stage || fitted.current || stage.clientWidth === 0) return;
    fitted.current = true;
    const available = stage.clientWidth - 32;
    if (available < pageSize(doc).width) setZoom(Math.max(0.5, Math.floor((available / pageSize(doc).width) * 20) / 20));
  };

  const layout = store.layouts.find((l) => l.id === current) ?? store.layouts[0]!;
  const doc = layout.doc;

  // A signature or stamp that the first row of every sheet crosses is a placement the pagination cannot
  // dodge: it is named in the message area instead of being printed over silently.
  useEffect(() => {
    const problem = placementProblems(doc)[0];
    if (problem) setMessage(problem);
  }, [doc]);

  const fail = useCallback(
    (reason: unknown) => {
      if (reason instanceof UnauthenticatedError && onUnauthenticated(reason)) return;
      setError(profile.errors(reason, false)[0] ?? null);
    },
    [onUnauthenticated],
  );

  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    // The period is read when the request leaves, not when its answer lands: an answer of another
    // company must be refused even if the work context moved while it was in flight.
    const wantedPeriod = session?.context.fiscalPeriod.id ?? null;
    profile.loadRecords(controller.signal).then(
      (loaded) => {
        if (controller.signal.aborted) return;
        if (wantedPeriod && loaded.periodId !== wantedPeriod) {
          // The editor is replaced whole and nothing of the other company stays on screen — not even
          // across a retry: the records leave entirely (`null`, not an empty list) so the loading guard
          // applies and no row of the old period is drawn or printable while the read is in flight.
          setData(null);
          setError(new PrintContextChangedError().message);
          return;
        }
        setData(loaded.cells);
        setRecordId((id) => (loaded.cells.some((item) => item.id === id) ? id : (loaded.cells[0]?.id ?? null)));
      },
      (reason: unknown) => !controller.signal.aborted && fail(reason),
    );
    return () => controller.abort();
    // The session callback is a new function on each render of the route and must not reload the records.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt, fail, profile]);

  const needsCard = doc.kind === 'card' || job?.layouts.some((l) => l.doc.kind === 'card') === true;
  useEffect(() => {
    if (!needsCard || !recordId || !data) return;
    const controller = new AbortController();
    setCard(null);
    profile.loadCard(recordId, controller.signal).then(
      (next) => !controller.signal.aborted && setCard(next),
      (reason: unknown) => !controller.signal.aborted && fail(reason),
    );
    return () => controller.abort();
  }, [needsCard, recordId, data, fail, profile]);

  const cells = useMemo(() => {
    const scope = request.ids && new Set(request.ids);
    return (data ?? []).filter((item) => !scope || scope.has(item.id));
  }, [data, request]);

  const ready = job !== null && data !== null && (!needsCard || card !== null);

  const context: PaperContext = {
    company: companyName,
    period: periodTitle,
    user: userName,
    date: formatDate(new Date().toISOString().slice(0, 10)),
    logo: store.logo,
  };

  const setLayout = (patch: Partial<PrintDoc>) =>
    setStore((s) => ({ ...s, layouts: s.layouts.map((l) => (l.id === layout.id ? { ...l, doc: { ...l.doc, ...patch } } : l)) }));
  const commit = (patch: Partial<PrintDoc>) => {
    setPast((p) => [...p, { doc, dropped }].slice(-30));
    setFuture([]);
    setMessage('');
    setLayout(patch);
  };
  const open = (id: string) => {
    setCurrent(id);
    setPast([]);
    setFuture([]);
    setSelected(null);
    setPage(1);
    setMessage('');
  };
  const create = (name: string, next: PrintDoc) => {
    let n = 1;
    while (store.layouts.some((l) => l.id === `u${n}`)) n += 1;
    setStore((s) => ({ ...s, layouts: [...s.layouts, { id: `u${n}`, name, doc: next }] }));
    open(`u${n}`);
  };
  // «چاپ جدید» and «کپی از این چاپ» of the print dialog arrive here once, as an unsaved layout. A copy
  // waits until the layout it names has reached this tab — the designer's own layouts may be older than
  // the dialog's — so the open layout is never copied instead of the requested one.
  useEffect(() => {
    const action = request.action;
    if (!action) return;
    if (!request.layoutId) {
      delete request.action;
      return;
    }
    if (action === 'copy' && !store.layouts.some((l) => l.id === request.layoutId)) return;
    delete request.action;
    if (action === 'copy') {
      const source = store.layouts.find((l) => l.id === request.layoutId)!;
      create(copiedName(source.name, 100), structuredClone(source.doc));
    } else create('چاپ جدید', { ...standardDoc(profile), title: 'چاپ جدید', extras: [] });
  });

  const removeLayout = (id: string) => {
    const rest = store.layouts.filter((l) => l.id !== id);
    const removesCard = store.layouts.some((l) => l.id === id && l.doc.kind === 'card');
    // «چاپ شناسنامه» needs its own layout, and new layouts are always lists.
    if (rest.length === 0 || (removesCard && !rest.some((l) => l.doc.kind === 'card'))) {
      setMessage('آخرین چاپ شناسنامه حذف نمی‌شود.');
      return;
    }
    setStore((s) => ({ ...s, layouts: rest, defaultId: s.defaultId === id ? rest[0]!.id : s.defaultId }));
    if (id === current) open(rest[0]!.id);
  };

  const saveLayouts = () => {
    if (!canEdit) return;
    const sent = store;
    setSaving(true);
    saveSharedPrintStore(profile, sent, version.current, companyId).then(
      (next) => {
        version.current = next;
        setKept(JSON.stringify(sent));
        setSaving(false);
        setMessage('قالب‌ها برای همهٔ کاربران شرکت ذخیره شد.');
      },
      (reason: unknown) => {
        setSaving(false);
        if (reason instanceof UnauthenticatedError && onUnauthenticated(reason)) return;
        setMessage(saveError(profile, reason));
      },
    );
  };

  const { width, height } = pageSize(doc);
  const { lines, records } = printLines(cells, doc, fromList);
  const sheets = printPages(lines, doc);
  const shownPage = Math.min(page, sheets.length);

  const patchElement = (id: number, patch: Partial<PrintElement>) => commit({ extras: doc.extras.map((e) => (e.id === id ? { ...e, ...patch } : e)) });
  const addElement = (type: ElementType, extra: Partial<PrintElement> = {}) => {
    const id = Math.max(0, ...doc.extras.map((e) => e.id)) + 1;
    commit({
      extras: [
        ...doc.extras,
        {
          type,
          text: type === 'text' ? 'متن دلخواه' : type === 'sign' ? 'محل امضا' : '',
          x: 90 + (id % 5) * 24,
          y: Math.min(height - 140, 500 + (id % 4) * 30),
          w: type === 'qr' || type === 'stamp' ? 84 : 160,
          fs: 12,
          align: 'center',
          color: '#142f47',
          lock: false,
          ...extra,
          id,
        },
      ],
    });
    setSelected(id);
  };
  const clampAt = (element: PrintElement, x: number, y: number) => clampPosition(element, doc, x, y);
  const element = doc.extras.find((e) => e.id === selected) ?? null;

  const events = {
    selected,
    onSelect: setSelected,
    onDown: (event: PointerEvent<HTMLDivElement>, target: PrintElement) => {
      setSelected(target.id);
      if (target.lock) return;
      const node = event.currentTarget;
      node.setPointerCapture?.(event.pointerId);
      const scale = node.getBoundingClientRect().width / node.offsetWidth || 1;
      // Moves start where the element is drawn, which on a smaller sheet is not where it is stored.
      const at = placed(target, doc);
      drag.current = { id: target.id, cx: event.clientX, cy: event.clientY, x: at.x, y: at.y, scale, before: doc, moved: false };
    },
    onMove: (event: PointerEvent<HTMLDivElement>, target: PrintElement) => {
      const from = drag.current;
      if (!from || from.id !== target.id) return;
      from.moved = true;
      const at = clampAt(target, from.x + (event.clientX - from.cx) / from.scale, from.y + (event.clientY - from.cy) / from.scale);
      setLayout({ extras: doc.extras.map((e) => (e.id === target.id ? { ...e, ...at } : e)) });
    },
    // Also runs when the browser cancels the gesture, so no element stays stuck to the pointer.
    onUp: () => {
      const from = drag.current;
      drag.current = null;
      if (from?.moved) {
        setPast((p) => [...p, { doc: from.before, dropped }].slice(-30));
        setFuture([]);
      }
    },
    onKey: (event: KeyboardEvent<HTMLDivElement>, target: PrintElement) => {
      const step = { ArrowLeft: [-4, 0], ArrowRight: [4, 0], ArrowUp: [0, -4], ArrowDown: [0, 4] }[event.key];
      if (!step || target.lock) return;
      event.preventDefault();
      setSelected(target.id);
      const at = placed(target, doc);
      patchElement(target.id, clampAt(target, at.x + step[0]!, at.y + step[1]!));
    },
  };

  const readPicture = (event: ChangeEvent<HTMLInputElement>, done: (source: string) => void) => {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    // The same formats the server keeps, so nothing is added that the save would refuse.
    if (!(pictureTypes as readonly string[]).includes(file.type) || file.size > maxPicture) {
      setMessage('فقط تصویر PNG، JPEG، GIF یا WebP تا ۳۰۰ کیلوبایت پذیرفته می‌شود.');
      return;
    }
    const reader = new FileReader();
    reader.onload = () => done(String(reader.result));
    reader.readAsDataURL(file);
  };

  const check = <K extends keyof PrintDoc>(key: K, label: string) => (
    <label key={key} className="ck">
      <input type="checkbox" checked={doc[key] === true} onChange={(event) => commit({ [key]: event.target.checked } as Partial<PrintDoc>)} />
      {label}
    </label>
  );
  const barTool = (label: string, icon: IconName, run: () => void, off = false) => (
    <button type="button" className="tb" title={label} aria-label={label} disabled={off} onClick={run}>
      <Icon name={icon} size={20} />
    </button>
  );
  const move = <T,>(items: T[], index: number, delta: number): T[] | null => {
    const other = index + delta;
    if (other < 0 || other >= items.length) return null;
    const next = [...items];
    [next[index], next[other]] = [next[other]!, next[index]!];
    return next;
  };
  // Focus goes back to the button that opened the print dialog.
  const opener = useRef<HTMLElement | null>(null);
  useEffect(() => {
    if (!printing) return;
    const from = opener.current;
    return () => from?.focus();
  }, [printing]);
  const startPrint = () => {
    opener.current = document.activeElement as HTMLElement | null;
    setChosen(new Set([layout.id]));
    setPrinting(true);
  };

  if (error) return <ErrorState message={error} onRetry={() => setAttempt((n) => n + 1)} />;
  if (!data) return <LoadingState label="در حال آماده‌سازی چاپ…" />;

  return (
    <div className="sc pd">
      {refreshError ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={onRefresh}>تلاش دوباره</Button>}>
          {refreshError}
        </Alert>
      ) : null}
      <header className="pd-bar">
        <button type="button" className="btn exit" onClick={() => navigate(profile.listRoute)}>
          ✕ بستن و خروج
        </button>
        <span className="sep" />
        <h1 tabIndex={-1}>طراحی چاپ</h1>
        <select className="dk" aria-label="انتخاب چاپ" value={layout.id} onChange={(event) => open(event.target.value)}>
          {store.layouts.map((l) => (
            <option key={l.id} value={l.id}>
              {l.name}
            </option>
          ))}
        </select>
        <button
          type="button"
          className={store.defaultId === layout.id ? 'tb star on' : 'tb star'}
          aria-pressed={store.defaultId === layout.id}
          onClick={() => setStore((s) => ({ ...s, defaultId: layout.id }))}
        >
          ★ {store.defaultId === layout.id ? 'چاپ پیش‌فرض' : 'تعیین پیش‌فرض'}
        </button>
        <div className="grow" />
        {barTool(
          'واگرد',
          'undo',
          () => {
            const step = past[past.length - 1]!;
            setFuture((f) => [{ doc, dropped }, ...f]);
            setLayout(step.doc);
            setDropped(step.dropped as typeof request | null);
            setPast((p) => p.slice(0, -1));
          },
          past.length === 0,
        )}
        {barTool(
          'انجام دوباره',
          'redo',
          () => {
            const step = future[0]!;
            setPast((p) => [...p, { doc, dropped }]);
            setLayout(step.doc);
            setDropped(step.dropped as typeof request | null);
            setFuture((f) => f.slice(1));
          },
          future.length === 0,
        )}
        {barTool('خروجی PDF', 'export', () => {
          setMessage('در پنجرهٔ چاپ، مقصد «ذخیره به PDF» را انتخاب کنید.');
          setJob({ layouts: [layout], copies: 1 });
        })}
        <span className="sep" />
        <button type="button" className="tb" aria-label="کوچک‌نمایی" onClick={() => setZoom((z) => Math.max(0.5, z - 0.1))}>
          −
        </button>
        <span className="zoom">{fa(Math.round(zoom * 100))}٪</span>
        <button type="button" className="tb" aria-label="بزرگ‌نمایی" onClick={() => setZoom((z) => Math.min(1.6, z + 0.1))}>
          ＋
        </button>
        <span className="sep" />
        {canEdit ? (
          <button type="button" className="btn ghost" disabled={saving} onClick={saveLayouts}>
            ذخیرهٔ قالب
          </button>
        ) : (
          // Viewing and printing stay open for a reader; only the shared save needs the edit permission.
          <span className="muted small">ذخیرهٔ قالب مجوز ویرایش می‌خواهد.</span>
        )}
        <button type="button" className="btn gold" onClick={startPrint}>
          چاپ
        </button>
      </header>

      <div className="pd-body">
        <aside className="pd-side" aria-label="ابزار طراحی">
          <div role="tablist" aria-label="ابزارهای طراحی" className="pd-tabs">
            {tabs.map(([id, label], index) => (
              <button
                key={id}
                type="button"
                role="tab"
                className="tab"
                aria-selected={tab === id}
                tabIndex={tab === id ? 0 : -1}
                onClick={() => setTab(id)}
                onKeyDown={(event) => {
                  const step = { ArrowLeft: 1, ArrowRight: -1, Home: -index, End: tabs.length - 1 - index }[event.key];
                  if (step === undefined) return;
                  event.preventDefault();
                  const next = (index + step + tabs.length) % tabs.length;
                  setTab(tabs[next]![0]);
                  (event.currentTarget.parentElement?.children[next] as HTMLElement | undefined)?.focus();
                }}
              >
                {label}
              </button>
            ))}
          </div>
          <div role="tabpanel" className="pd-panel">
            {tab === 'layouts' ? (
              <>
                <div className="row-gap">
                  <button type="button" className="btn pri grow" onClick={() => create(`چاپ جدید ${fa(store.layouts.length + 1)}`, { ...standardDoc(profile), extras: [] })}>
                    ＋ چاپ جدید
                  </button>
                  <button type="button" className="btn grow" onClick={() => create(copiedName(layout.name, 100), structuredClone(doc))}>
                    کپی از همین
                  </button>
                </div>
                {store.layouts.map((l) => (
                  <div key={l.id} className={l.id === layout.id ? 'layout-item on' : 'layout-item'}>
                    <button type="button" className="mi" aria-pressed={l.id === layout.id} onClick={() => open(l.id)}>
                      <b>{l.name}</b>
                    </button>
                    <div className="row-gap">
                      <span className="muted small grow">
                        {l.doc.size} {l.doc.orient === 'p' ? 'عمودی' : 'افقی'}، {l.doc.kind === 'card' ? `تک‌${profile.noun}` : `${fa(l.doc.cols.filter((c) => c.on).length)} ستون`}
                      </span>
                      <button
                        type="button"
                        className={store.defaultId === l.id ? 'tb star on' : 'tb star'}
                        aria-label={`تعیین «${l.name}» به عنوان پیش‌فرض`}
                        aria-pressed={store.defaultId === l.id}
                        onClick={() => setStore((s) => ({ ...s, defaultId: l.id }))}
                      >
                        ★
                      </button>
                      <button type="button" className="tb danger" aria-label={`حذف ${l.name}`} disabled={store.layouts.length === 1} onClick={() => removeLayout(l.id)}>
                        <Icon name="x" size={14} />
                      </button>
                    </div>
                  </div>
                ))}
                <label className="l">
                  نام چاپ انتخاب‌شده
                  <input
                    className="in"
                    maxLength={60}
                    value={layout.name}
                    onChange={(event) => setStore((s) => ({ ...s, layouts: s.layouts.map((l) => (l.id === layout.id ? { ...l, name: event.target.value } : l)) }))}
                  />
                </label>
                <span className="muted small">ستارهٔ طلایی، چاپ پیش‌فرض است. تغییرات هر چاپ جدا نگه داشته می‌شود و با «ذخیرهٔ قالب» می‌ماند.</span>
              </>
            ) : null}

            {tab === 'add' ? (
              <>
                <b>عناصر</b>
                <div className="tiles">
                  {(Object.keys(elementTypes) as ElementType[])
                    .filter((type) => type !== 'field')
                    .map((type) => (
                      <button key={type} type="button" className="tile" onClick={() => addElement(type)}>
                        <span aria-hidden="true">{elementTypes[type].glyph}</span>
                        {elementTypes[type].label}
                      </button>
                    ))}
                </div>
                <b>فیلدهای خودکار</b>
                <div className="row-gap wrap">
                  {(Object.keys(fieldKinds) as FieldKind[]).map((field) => (
                    <button key={field} type="button" className="chip" onClick={() => addElement('field', { field, text: '' })}>
                      ＋ {fieldKinds[field]}
                    </button>
                  ))}
                </div>
                <label className="l">
                  لوگوی شرکت
                  <input type="file" accept={pictureAccept} onChange={(event) => readPicture(event, (logo) => setStore((s) => ({ ...s, logo })))} />
                </label>
              </>
            ) : null}

            {tab === 'data' ? (
              <>
                {doc.kind === 'card' ? (
                  <>
                    <label className="l">
                      {profile.noun}
                      <select className="in" value={recordId ?? ''} onChange={(event) => setRecordId(event.target.value)}>
                        {data.map((item) => (
                          <option key={item.id} value={item.id}>
                            {item.code} — {item.name}
                          </option>
                        ))}
                      </select>
                    </label>
                    <b>بخش‌های شناسنامه</b>
                    {Object.keys(profile.sections).map((id) => (
                      <label key={id} className="ck">
                        <input type="checkbox" checked={doc.sec[id] === true} onChange={(event) => commit({ sec: { ...doc.sec, [id]: event.target.checked } })} />
                        {profile.sections[id]}
                      </label>
                    ))}
                  </>
                ) : (
                  <>
                    <b>کدام رکوردها چاپ شوند؟</b>
                    {(['active', 'suspended', 'inactive'] as const).map((id) => (
                      <label key={id} className="ck">
                        <input type="checkbox" checked={doc.statuses[id]} onChange={(event) => commit({ statuses: { ...doc.statuses, [id]: event.target.checked } })} />
                        {id === 'active' ? 'فعال' : id === 'suspended' ? 'معلق' : 'غیرفعال'} ({fa(cells.filter((r) => r.statusId === id).length)})
                      </label>
                    ))}
                    <label className="l">
                      مرتب‌سازی بر اساس
                      <select className="in" value={doc.sortBy} disabled={fromList !== undefined} title={fromList ? printText.orderFromList : undefined} onChange={(event) => commit({ sortBy: event.target.value })}>
                        {profile.sortOptions.map(([value, label]) => (
                          <option key={value} value={value}>
                            {label}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label className="l">
                      گروه‌بندی
                      <select
                        className="in"
                        value={fromList ? listGrouping : doc.groupBy}
                        onChange={(event) => {
                          if (event.target.value === listGrouping) {
                            setPast((p) => [...p, { doc, dropped }].slice(-30));
                            setFuture([]);
                            return setDropped(null);
                          }
                          setDropped(request);
                          commit({ groupBy: event.target.value });
                        }}
                      >
                        {request.groups ? <option value={listGrouping}>{printText.followList}</option> : null}
                        <option value="">بدون گروه</option>
                        {profile.groupOptions.map(([value, label]) => (
                          <option key={value} value={value}>
                            {label}
                          </option>
                        ))}
                      </select>
                    </label>
                    {check('mark', 'نشانهٔ معلق و غیرفعال')}
                    {check('summary', 'خلاصهٔ آماری در پایان')}
                  </>
                )}
                {check('bw', 'پیش‌نمایش سیاه‌وسفید')}
              </>
            ) : null}

            {tab === 'cols' ? (
              <>
                {doc.cols.map((column, index) => {
                  const label = profile.columns[column.id] ?? '';
                  return (
                    <div key={column.id} className="pcol">
                      <div className="row-gap">
                        <label className="ck grow">
                          <input
                            type="checkbox"
                            checked={column.on}
                            onChange={(event) => {
                              if (!event.target.checked && doc.cols.filter((c) => c.on).length === 1) return;
                              commit({ cols: doc.cols.map((c) => (c.id === column.id ? { ...c, on: event.target.checked } : c)) });
                            }}
                          />
                          {label}
                        </label>
                        <button type="button" className="tb" aria-label={`${label} به بالا`} onClick={() => { const cols = move(doc.cols, index, -1); if (cols) commit({ cols }); }}>
                          ↑
                        </button>
                        <button type="button" className="tb" aria-label={`${label} به پایین`} onClick={() => { const cols = move(doc.cols, index, 1); if (cols) commit({ cols }); }}>
                          ↓
                        </button>
                      </div>
                      <input
                        type="range"
                        min={1}
                        max={6}
                        aria-label={`پهنای ${label}`}
                        value={column.w}
                        onChange={(event) => commit({ cols: doc.cols.map((c) => (c.id === column.id ? { ...c, w: Number(event.target.value) } : c)) })}
                      />
                    </div>
                  );
                })}
                <span className="muted small">نوار زیر هر ستون، پهنای آن را تعیین می‌کند.</span>
              </>
            ) : null}

            {tab === 'page' ? (
              <>
                <label className="l">
                  عنوان چاپ
                  <input className="in" maxLength={120} value={doc.title} onChange={(event) => commit({ title: event.target.value })} />
                </label>
                <label className="l">
                  کاغذ
                  <select className="in" value={doc.size} onChange={(event) => commit({ size: event.target.value as PrintDoc['size'] })}>
                    <option value="A4">A4</option>
                    <option value="A5">A5</option>
                  </select>
                </label>
                <label className="l">
                  جهت
                  <select className="in" value={doc.orient} onChange={(event) => commit({ orient: event.target.value as PrintDoc['orient'] })}>
                    <option value="p">عمودی</option>
                    <option value="l">افقی</option>
                  </select>
                </label>
                <label className="l">
                  حاشیه: {fa(doc.margin)} میلی‌متر
                  <input type="range" min={4} max={30} value={doc.margin} onChange={(event) => commit({ margin: Number(event.target.value) })} />
                </label>
                <label className="l">
                  متن واترمارک
                  <input className="in" maxLength={40} placeholder="مثلاً پیش‌نویس" value={doc.watermark} onChange={(event) => commit({ watermark: event.target.value })} />
                </label>
                <label className="l">
                  متن پاورقی
                  <input className="in" maxLength={120} value={doc.footer} onChange={(event) => commit({ footer: event.target.value })} />
                </label>
                {check('logo', 'لوگو')}
                {check('company', 'نام شرکت و دورهٔ مالی')}
                {check('date', 'تاریخ چاپ')}
                {check('user', 'نام چاپ‌کننده')}
                {check('pageNo', 'شمارهٔ صفحه')}
                {check('total', 'جمع تعداد رکوردها')}
              </>
            ) : null}

            {tab === 'style' ? (
              <>
                <label className="l">
                  سبک جدول
                  <select className="in" value={doc.theme} onChange={(event) => commit({ theme: event.target.value as PrintDoc['theme'] })}>
                    <option value="formal">رسمی</option>
                    <option value="minimal">ساده</option>
                    <option value="color">رنگی</option>
                  </select>
                </label>
                <b>رنگ اصلی</b>
                <div className="row-gap">
                  {inks.map(([color, label]) => (
                    <button key={color} type="button" className="sw" aria-label={label} aria-pressed={doc.accent === color} style={{ background: color }} onClick={() => commit({ accent: color })} />
                  ))}
                </div>
                <label className="l">
                  اندازهٔ قلم: {fa(doc.font)}
                  <input type="range" min={8} max={16} value={doc.font} onChange={(event) => commit({ font: Number(event.target.value) })} />
                </label>
                <label className="l">
                  ارتفاع سطر: {fa(doc.rowH)}
                  <input type="range" min={18} max={44} value={doc.rowH} onChange={(event) => commit({ rowH: Number(event.target.value) })} />
                </label>
                {check('zebra', 'سطرهای یک‌درمیان')}
                {check('borders', 'خط بین ستون‌ها')}
                {check('rowNo', 'ستون ردیف')}
                <button
                  type="button"
                  className="btn"
                  onClick={() => {
                    commit({ ...standardDoc(profile), kind: doc.kind });
                    setSelected(null);
                  }}
                >
                  بازگشت به قالب استاندارد
                </button>
              </>
            ) : null}
          </div>
        </aside>

        <main className="pd-stage" ref={fit}>
          <div className="pd-pager">
            <button type="button" className="tb" aria-label="صفحهٔ قبل" disabled={shownPage === 1} onClick={() => setPage(shownPage - 1)}>
              ‹
            </button>
            <span>
              صفحهٔ {fa(shownPage)} از {fa(sheets.length)}
            </span>
            <button type="button" className="tb" aria-label="صفحهٔ بعد" disabled={shownPage === sheets.length} onClick={() => setPage(shownPage + 1)}>
              ›
            </button>
          </div>
          <div className="ruler" style={{ width: width * zoom, backgroundSize: `${28.3 * zoom}px 9px, ${5.66 * zoom}px 4px` }} />
          <div dir="ltr" className="holder-zoom" style={{ width: width * zoom, height: height * zoom }}>
            <div className="scaled" style={{ transform: `scale(${zoom})` }}>
              <PrintPaper profile={profile} doc={doc} context={context} lines={sheets[shownPage - 1] ?? []} records={records} page={shownPage} pages={sheets.length} card={card} events={events} />
            </div>
          </div>
        </main>

        <aside className="pd-side end" aria-label="ویژگی‌ها و لایه‌ها">
          <div className="pd-panel">
            <b>ویژگی‌های مورد انتخابی</b>
            {!element ? <div className="pd-empty">روی یک مورد در صفحه کلیک کنید تا تنظیماتش اینجا بیاید. برای جابه‌جایی آن را بکشید.</div> : null}
            {element ? (
              <>
                {element.type === 'text' || element.type === 'sign' || element.type === 'qr' || element.type === 'bar' ? (
                  <label className="l">
                    متن
                    <textarea className="in" maxLength={300} value={element.text} onChange={(event) => patchElement(element.id, { text: event.target.value })} />
                  </label>
                ) : null}
                {element.type === 'image' ? (
                  <label className="l">
                    فایل تصویر
                    <input type="file" accept={pictureAccept} onChange={(event) => readPicture(event, (src) => patchElement(element.id, { src }))} />
                  </label>
                ) : null}
                <div className="xyz">
                  {(
                    [
                      ['x', 'از چپ'],
                      ['y', 'از بالا'],
                      ['w', 'پهنا'],
                    ] as const
                  ).map(([key, label]) => (
                    <label key={key} className="l">
                      {label}
                      <input
                        className="in"
                        type="number"
                        value={element[key]}
                        onChange={(event) => patchElement(element.id, { [key]: key === 'w' ? Math.max(40, Number(event.target.value)) : Number(event.target.value) })}
                      />
                    </label>
                  ))}
                </div>
                <label className="l">
                  اندازهٔ قلم
                  <input type="range" min={8} max={36} value={element.fs} onChange={(event) => patchElement(element.id, { fs: Number(event.target.value) })} />
                </label>
                <div className="row-gap">
                  {(
                    [
                      ['right', 'راست'],
                      ['center', 'وسط'],
                      ['left', 'چپ'],
                    ] as const
                  ).map(([align, label]) => (
                    <button key={align} type="button" className="btn grow" aria-pressed={element.align === align} onClick={() => patchElement(element.id, { align })}>
                      {label}
                    </button>
                  ))}
                  <button type="button" className="btn grow" aria-pressed={element.bold === true} onClick={() => patchElement(element.id, { bold: !element.bold })}>
                    پررنگ
                  </button>
                </div>
                <div className="row-gap">
                  {inks.map(([color, label]) => (
                    <button key={color} type="button" className="sw" aria-label={label} aria-pressed={element.color === color} style={{ background: color }} onClick={() => patchElement(element.id, { color })} />
                  ))}
                </div>
                <div className="row-gap">
                  <button type="button" className="btn grow" onClick={() => addElement(element.type, { ...element, x: element.x + 16, y: element.y + 16, lock: false })}>
                    تکثیر
                  </button>
                  <button type="button" className="btn grow" onClick={() => patchElement(element.id, { lock: !element.lock })}>
                    {element.lock ? 'بازکردن قفل' : 'قفل'}
                  </button>
                  <button
                    type="button"
                    className="btn grow danger"
                    onClick={() => {
                      commit({ extras: doc.extras.filter((e) => e.id !== element.id) });
                      setSelected(null);
                    }}
                  >
                    حذف
                  </button>
                </div>
              </>
            ) : null}
            <b className="layers-title">لایه‌ها</b>
            {doc.extras.map((e, index) => (
              <div key={e.id} className={selected === e.id ? 'layer on' : 'layer'}>
                <button type="button" className="mi" onClick={() => setSelected(e.id)}>
                  {elementName(e)}
                </button>
                <button type="button" className="tb" aria-label={`آوردن ${elementName(e)} به جلو`} onClick={() => { const extras = move(doc.extras, index, 1); if (extras) commit({ extras }); }}>
                  ↑
                </button>
                <button type="button" className="tb" aria-label={`بردن ${elementName(e)} به عقب`} onClick={() => { const extras = move(doc.extras, index, -1); if (extras) commit({ extras }); }}>
                  ↓
                </button>
              </div>
            ))}
            <div role="status" className="toast">
              {message}
            </div>
          </div>
        </aside>
      </div>

      {printing ? (
        <div className="pd-overlay">
          <div
            role="dialog"
            aria-modal="true"
            aria-label="تنظیمات چاپ"
            className="panel pd-dialog"
            onKeyDown={(event) => {
              if (event.key === 'Escape') setPrinting(false);
              if (event.key !== 'Tab') return;
              // Focus stays inside the dialog.
              const items = [...event.currentTarget.querySelectorAll<HTMLElement>('input, button:not([disabled])')];
              const edge = items[event.shiftKey ? 0 : items.length - 1];
              if (document.activeElement !== edge) return;
              event.preventDefault();
              items[event.shiftKey ? items.length - 1 : 0]?.focus();
            }}
          >
            <h2>چاپ</h2>
            <div className="choices">
              <b>کدام چاپ‌ها؟</b>
              {store.layouts.map((l) => (
                <label key={l.id} className="ck">
                  <input
                    type="checkbox"
                    checked={chosen.has(l.id)}
                    onChange={(event) => {
                      const next = new Set(chosen);
                      if (event.target.checked) next.add(l.id);
                      else next.delete(l.id);
                      setChosen(next);
                    }}
                  />
                  {l.name}
                  {store.defaultId === l.id ? <span className="mark">★ پیش‌فرض</span> : null}
                </label>
              ))}
            </div>
            <label className="l">
              تعداد نسخه
              <input className="in" type="number" min={1} max={20} autoFocus value={copies} onChange={(event) => setCopies(Math.min(20, Math.max(1, Number(event.target.value) || 1)))} />
            </label>
            <span className="muted">مقصد (چاپگر یا PDF) و چاپ دورو در پنجرهٔ چاپ مرورگر انتخاب می‌شود.</span>
            <span className="muted">
              {fa(chosen.size)} چاپ، از هر کدام {fa(copies)} نسخه
            </span>
            <div className="row-gap">
              <button
                type="button"
                className="btn pri grow"
                disabled={chosen.size === 0}
                onClick={() => {
                  setPrinting(false);
                  setJob({ layouts: store.layouts.filter((l) => chosen.has(l.id)), copies });
                }}
              >
                چاپ
              </button>
              <button type="button" className="btn grow" onClick={() => setPrinting(false)}>
                انصراف
              </button>
            </div>
          </div>
        </div>
      ) : null}

      {ready ? (
        <PrintSheets profile={profile} layouts={job.layouts} copies={job.copies} cells={cells} card={card} context={context} fromList={fromList} onDone={() => setJob(null)} />
      ) : null}
    </div>
  );
}
