import { useContext, useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { UnauthenticatedError } from '@/api/client';
import { AppRouteDataContext } from '@/components/AppRoutes';
import { PaneTabKeyContext, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { formatDate } from '@/lib/format';
import { useNavigate } from '@/lib/router';
import { fa } from '../inventory/storage/formModel';
import { buildFile, download, outFileName, outFormats, outTable, type OutFormat } from './exporters';
import { printText } from './text';
import { PrintPaper, type CardData, type PaperContext } from './PrintPaper';
import { PrintSheets } from './PrintSheets';
import { loadSharedPrintStore, PrintContextChangedError, pageSize, printLines, printPages, requestPrint, type PrintCells, type PrintProfile, type PrintStore } from './printModel';
import '../inventory/storage/storage.css';
import './print.css';

/** Which records can be chosen for printing; `ids: null` is every record of the profile. */
export type PrintChoice = { id: string; label: string; ids: string[] | null; recordId: string | null; groups?: Readonly<Record<string, string>> | undefined };

type Props = {
  profile: PrintProfile;
  /** Where an earlier version kept layouts in this browser; a form leaves it to the company default. */
  storageKey?: string;
  /** The company the layouts must belong to; a form leaves it to the work context. */
  companyId?: string;
  /** The first one is used until another is chosen. */
  scopes: readonly PrintChoice[];
  /** Opens with this layout instead of the company's default one. */
  layoutId?: string | null;
  onClose: () => void;
};

const browserKeys = { centers: 'farano.storageCenters', warehouses: 'farano.warehouses', units: 'farano.units', 'tax-ids': 'farano.taxIds', attributes: 'farano.attributes', goods: 'farano.goods', 'goods-relations': 'farano.goodsRelations', 'goods-currencies': 'farano.goodsCurrencies' } as const;

/** «چاپ» of every form and list: the overview of the approved design, then «چاپ و خروجی». */
export function PrintDialog({ profile, storageKey: given, companyId: givenCompany, scopes, layoutId = null, onClose }: Props) {
  const session = useContext(AppRouteDataContext);
  const navigate = useNavigate();
  const [store, setStore] = useState<PrintStore | null>(null);
  const [records, setRecords] = useState<PrintCells[] | null>(null);
  const [card, setCard] = useState<{ id: string; data: CardData } | null>(null);
  const [error, setError] = useState<string | null>(null);
  // A card that did not load says nothing about the list layouts, so it is kept apart.
  const [cardError, setCardError] = useState<string | null>(null);
  const [current, setCurrent] = useState<string | null>(null);
  const [mode, setMode] = useState<'pick' | 'out'>('pick');
  const [scopeId, setScopeId] = useState(scopes[0]!.id);
  const [zoom, setZoom] = useState(1);
  const [page, setPage] = useState(1);
  const [printing, setPrinting] = useState(false);
  const [busy, setBusy] = useState<OutFormat | null>(null);
  const [notice, setNotice] = useState('');
  // A failed first read (or card) can be repeated without closing the dialog; the card repeats alone,
  // so a recovered card is never masked by a failed reread of the already accepted shared data.
  const [attempt, setAttempt] = useState(0);
  const [cardAttempt, setCardAttempt] = useState(0);
  const dialog = useRef<HTMLDivElement>(null);
  const companyId = givenCompany ?? session?.context.company.id ?? '';
  const storageKey = given ?? `${browserKeys[profile.kind]}:${companyId}`;
  // The dialog hangs from <body>, outside its pane: while its own workspace tab is hidden it must not
  // cover the active tab's page or keep answering its keys.
  const tabs = useOptionalWorkspaceTabs();
  const paneKey = useContext(PaneTabKeyContext);
  const tabActive = !tabs || paneKey === null || tabs.state.activeKey === paneKey;

  const fail = (reason: unknown, show = setError) => {
    if (reason instanceof UnauthenticatedError && session?.onUnauthenticated(reason)) return;
    show(reason instanceof PrintContextChangedError ? reason.message : (profile.errors(reason, false)[0] ?? printText.loadFailed));
  };

  useEffect(() => {
    const controller = new AbortController();
    // The period the page was opened for decides here: a response that names another period was answered
    // for another company, whatever its templates passed.
    const wantedPeriod = session?.context.fiscalPeriod.id ?? null;
    Promise.all([loadSharedPrintStore(storageKey, profile, companyId, controller.signal), profile.loadRecords(controller.signal)])
      .then(([shared, loaded]) => {
        if (controller.signal.aborted) return;
        if (wantedPeriod && loaded.periodId !== wantedPeriod) throw new PrintContextChangedError();
        setStore(shared.store);
        setRecords(loaded.cells);
      })
      // The refusal of the records' period arrives here like any other failure of the two reads.
      .catch((reason: unknown) => {
        if (!controller.signal.aborted) fail(reason);
      });
    return () => controller.abort();
    // Loaded per opening and per explicit retry; the callbacks of a render must not reload it.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [storageKey, profile, companyId, attempt]);

  const layout = store ? (store.layouts.find((l) => l.id === (current ?? layoutId ?? store.defaultId)) ?? store.layouts[0]!) : null;
  const scope = scopes.find((s) => s.id === scopeId) ?? scopes[0]!;
  const wanted = scope.ids && new Set(scope.ids);
  const cells = (records ?? []).filter((r) => !wanted || wanted.has(r.id));
  // A grouped list prints in its own order under its own headings, here as in the designer.
  const fromList = scope.ids && scope.groups ? { ids: scope.ids, groups: scope.groups } : undefined;
  const recordId = scope.recordId ?? cells[0]?.id ?? null;
  const isCard = layout?.doc.kind === 'card';
  const cardData = isCard && card?.id === recordId ? card.data : null;
  const ready = layout !== null && records !== null && (!isCard || cardData !== null);

  useEffect(() => {
    if (!isCard || !recordId || !records) return;
    const controller = new AbortController();
    setCardError(null);
    profile.loadCard(recordId, controller.signal).then(
      (data) => !controller.signal.aborted && setCard({ id: recordId, data }),
      (reason: unknown) => !controller.signal.aborted && fail(reason, setCardError),
    );
    return () => controller.abort();
  }, [isCard, recordId, records, profile, cardAttempt]);

  // The opener is the control that opened the dialog: it is captured once per opening and takes the
  // focus back when the dialog finally closes — not after the round trips of its own workspace tab.
  const opener = useRef<HTMLElement | null>(null);
  useEffect(() => {
    // The dialog is (re)created when its tab becomes active again, so focus follows `tabActive`, not
    // only the first mount.
    if (!tabActive) return;
    opener.current ??= document.activeElement as HTMLElement | null;
    dialog.current?.focus();
  }, [tabActive]);
  useEffect(() => {
    // Switching modes replaces every control of the dialog: focus returns to its container instead of
    // falling to the body when the button that opened the new mode unmounts.
    dialog.current?.focus();
  }, [mode]);
  useEffect(() => () => opener.current?.focus?.(), []);
  useEffect(() => {
    // A natively disabled format button drops its focus to the body: the container takes it back so
    // Tab keeps cycling inside the dialog while the export runs.
    if (busy !== null) dialog.current?.focus();
  }, [busy]);
  useEffect(() => {
    // A hidden tab's dialog answers no keys; its pane is not on screen.
    if (!tabActive) return;
    const key = (event: KeyboardEvent) => {
      // Tab stays inside the modal.
      if (event.key === 'Tab' && dialog.current) {
        const stops = [...dialog.current.querySelectorAll<HTMLElement>('button:not(:disabled), select:not(:disabled), input:not(:disabled), [href], [tabindex="0"]')];
        const at = stops.indexOf(document.activeElement as HTMLElement);
        const next = event.shiftKey ? (at <= 0 ? stops.length - 1 : -1) : at === stops.length - 1 ? 0 : -1;
        if (next < 0 || stops.length === 0) return;
        event.preventDefault();
        stops[next]!.focus();
        return;
      }
      if (event.key !== 'Escape') return;
      event.stopPropagation();
      onClose();
    };
    window.addEventListener('keydown', key, true);
    return () => window.removeEventListener('keydown', key, true);
  }, [onClose, tabActive]);

  const context: PaperContext = {
    company: session?.context.company.name ?? '',
    period: session?.context.fiscalPeriod.title ?? '',
    user: session ? session.session.fullName || session.session.username : '',
    date: formatDate(new Date().toISOString().slice(0, 10)),
    logo: store?.logo ?? '',
  };

  const printed = layout ? printLines(cells, layout.doc, fromList) : null;
  const sheets = layout && printed ? printPages(printed.lines, layout.doc) : [[]];
  const shown = Math.min(page, sheets.length);
  // A card needs a record; an empty scope has none, and that is not «still loading».
  const empty = layout !== null && records !== null && (isCard ? !recordId : printed!.records.length === 0);
  const usable = ready && !empty;

  const toDesigner = (action?: 'new' | 'copy') => {
    requestPrint({ kind: profile.kind, ids: scope.ids, layoutId: layout?.id ?? null, recordId, action, ...(scope.groups ? { groups: scope.groups } : {}) });
    onClose();
    navigate(`${profile.listRoute}/print`);
  };

  const save = async (format: OutFormat) => {
    setBusy(format);
    setNotice('');
    try {
      const table = outTable(profile, layout!.doc, cells, cardData, context, fromList);
      download(outFileName(table.title, format), await buildFile(format, table));
      setNotice(printText.fileReady);
    } catch {
      setNotice(printText.fileFailed);
    } finally {
      setBusy(null);
    }
  };

  const paper = (index: number) => (
    <PrintPaper
      profile={profile}
      doc={layout!.doc}
      context={context}
      lines={sheets[index]!}
      records={printed!.records}
      page={index + 1}
      pages={sheets.length}
      card={cardData}
    />
  );
  const scaled = (index: number, factor: number) => {
    const size = pageSize(layout!.doc);
    return (
      <div key={index} className="holder-zoom" style={{ width: size.width * factor, height: size.height * factor }}>
        <div className="scaled" dir="ltr" style={{ transform: `scale(${factor})`, width: size.width }}>
          {paper(index)}
        </div>
      </div>
    );
  };
  // The overview draws its preview at half scale; the label names the scale that is really on screen.
  const drawn = mode === 'pick' ? 0.5 * zoom : zoom;
  const zoomTools = (
    <>
      <button type="button" className="tb" aria-label={printText.zoomOut} disabled={zoom <= 0.5} onClick={() => setZoom((z) => Math.max(0.5, z - 0.25))}>
        −
      </button>
      <button type="button" className="tb zoom" aria-label={printText.zoomSize} onClick={() => setZoom(1)}>
        {fa(Math.round(drawn * 100))}٪
      </button>
      <button type="button" className="tb" aria-label={printText.zoomIn} disabled={zoom >= 3} onClick={() => setZoom((z) => Math.min(3, z + 0.25))}>
        +
      </button>
    </>
  );
  const picker = (
    <select className="in" aria-label={printText.scope} value={scope.id} onChange={(event) => { setScopeId(event.target.value); setPage(1); }}>
      {scopes.map((s) => (
        <option key={s.id} value={s.id}>
          {s.label}
        </option>
      ))}
    </select>
  );
  const problem = error ?? (isCard ? cardError : null);
  const retry = () => {
    // Which read is on screen decides: the shared error outranks the card's, and the two are never
    // compared by their text — equal texts must not send a shared failure to the card's retry.
    if (error === null && cardError !== null) {
      setCardAttempt((n) => n + 1);
      return;
    }
    // The shared read repeats from scratch: the previously accepted layouts and records leave the
    // screen until the replacement answers, so nothing stale can be printed or exported in between.
    setStore(null);
    setRecords(null);
    setError(null);
    setAttempt((n) => n + 1);
  };
  const status = problem ? (
    <>
      <p role="alert">{problem}</p>
      <button type="button" className="po-link" onClick={retry}>
        {printText.retry}
      </button>
    </>
  ) : empty ? (
    <p role="status">{printText.nothingToPrint}</p>
  ) : !ready ? (
    <p role="status">{printText.preparing}</p>
  ) : null;

  return createPortal(
    tabActive ? (
      <div className="sc po">
      <div ref={dialog} tabIndex={-1} role="dialog" aria-modal="true" data-tab-dialog={paneKey ?? undefined} aria-label={mode === 'pick' ? printText.pickTitle : printText.outTitle} className={mode === 'pick' ? 'po-pick' : 'po-out'}>
        {mode === 'pick' ? (
          <>
            <header className="po-head">
              <h2>{printText.pickTitle}</h2>
              <button type="button" className="tb" aria-label={printText.close} onClick={onClose}>
                ✕
              </button>
            </header>
            <div className="po-body">
              <nav className="po-list" aria-label={printText.layouts}>
                <ul>
                  {store?.layouts.map((l) => (
                    <li key={l.id}>
                      <button type="button" className={l.id === layout?.id ? 'po-item on' : 'po-item'} aria-pressed={l.id === layout?.id} onClick={() => { setCurrent(l.id); setPage(1); }}>
                        <span>{l.name}</span>
                        {l.id === store.defaultId ? <b aria-label={printText.defaultStar}>★</b> : null}
                      </button>
                    </li>
                  ))}
                </ul>
                <button type="button" className="po-link" disabled={!store} onClick={() => toDesigner('new')}>
                  {printText.newPrint}
                </button>
              </nav>
              <section className="po-preview" aria-label={printText.preview}>
                <div className="po-view">{status ?? scaled(shown - 1, drawn)}</div>
                <div className="po-tools">
                  {zoomTools}
                  {sheets.length > 1 ? (
                    <>
                      <button type="button" className="tb" aria-label={printText.previousPage} disabled={shown <= 1} onClick={() => setPage(shown - 1)}>
                        ›
                      </button>
                      <button type="button" className="tb" aria-label={printText.nextPage} disabled={shown >= sheets.length} onClick={() => setPage(shown + 1)}>
                        ‹
                      </button>
                    </>
                  ) : null}
                  {usable ? <small>{printText.pageOf(shown, sheets.length)}</small> : null}
                </div>
              </section>
            </div>
            <footer className="po-foot">
              <button type="button" className="po-link" disabled={!store} onClick={() => toDesigner('copy')}>
                {printText.copyThis}
              </button>
              {scopes.length > 1 ? picker : null}
              <span className="grow" />
              <button type="button" className="btn" disabled={!store} onClick={() => toDesigner()}>
                {printText.design}
              </button>
              <button type="button" className="btn pri" disabled={!usable} onClick={() => { setMode('out'); setNotice(''); }}>
                {printText.outTitle}
              </button>
            </footer>
          </>
        ) : store && layout ? (
          <>
            <header className="po-bar">
              <button type="button" className="btn exit" onClick={onClose}>
                {printText.closeAndExit}
              </button>
              <button type="button" className="btn" onClick={() => setMode('pick')}>
                {printText.back}
              </button>
              <select className="in" aria-label={printText.layoutSelect} value={layout!.id} onChange={(event) => { setCurrent(event.target.value); setPage(1); }}>
                {store!.layouts.map((l) => (
                  <option key={l.id} value={l.id}>
                    {l.name}
                  </option>
                ))}
              </select>
              <span className="grow" />
              {zoomTools}
              <button type="button" className="btn" onClick={() => toDesigner()}>
                {printText.designPrint}
              </button>
              <button type="button" className="btn pri" disabled={!usable || printing} onClick={() => setPrinting(true)}>
                {printText.printToPrinter}
              </button>
            </header>
            <div className="po-bar po-formats">
              {outFormats.map(([id, label, hint]) => (
                <button key={id} type="button" className="btn" title={hint} disabled={!usable || busy !== null} onClick={() => void save(id)}>
                  {label}
                </button>
              ))}
              <span className="grow" />
              <label className="row-gap">
                محدوده
                {picker}
              </label>
            </div>
            <p className="po-hint" role="status">
              {notice || printText.formatsHint}
            </p>
            <div className="po-pages" role="region" aria-label={printText.pagesRegion} tabIndex={0}>{status ?? sheets.map((_, index) => scaled(index, zoom))}</div>
          </>
        ) : (
          // The retry of the shared read empties the layouts: the output view shows the preparing
          // status until the replacement answers, instead of dereferencing the absent layout. The
          // controls that need no layouts stay, so the view can still be closed or left.
          <>
            <header className="po-bar">
              <button type="button" className="btn exit" onClick={onClose}>
                {printText.closeAndExit}
              </button>
              <button type="button" className="btn" onClick={() => setMode('pick')}>
                {printText.back}
              </button>
              <span className="grow" />
            </header>
            <div className="po-pages" role="region" aria-label={printText.pagesRegion} tabIndex={0}>{status}</div>
          </>
        )}
      </div>
      {printing && usable ? (
        <PrintSheets profile={profile} layouts={[layout!]} copies={1} cells={cells} card={cardData} context={context} fromList={fromList} onDone={() => setPrinting(false)} />
      ) : null}
      </div>
    ) : null,
    document.body,
  );
}
