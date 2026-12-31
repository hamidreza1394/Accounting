import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { kindLabel } from '../model';
import { statusLabel, type CenterStatus } from '../storage/api';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { fa, statusChoices } from '../storage/formModel';
import { TabList } from '../storage/formParts';
import { AuditTab, type HistoryState } from '../storage/FormTabs';
import { requestPrint } from '../../print/printModel';
import { useShortcuts } from '../storage/shortcuts';
import { statusActions, Toolbar } from '../storage/Toolbar';
import { faCode } from '../taxid/text';
import {
  attributeErrors,
  attributesRoute,
  changeValueStatus,
  deleteValue,
  loadAttributes,
  loadValueHistory,
  saveValue,
  type AttributeData,
  type ValueDraft,
} from './api';
import { chain, children, depthCount, findValue, fullCode, levelOf, nextCode, parents, pathTitle } from './tree';
import '../storage/storage.css';

export type AttributeFormProps = {
  /** Null for a new value. */
  valueId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'children' | 'audit';
type Draft = ValueDraft & { status: CenterStatus };

const blank: Draft = {
  attributeId: '', parentId: null, code: '', title: '', latinTitle: '', externalCode: '', note: '', isLastLayer: true, status: 'active',
};

function draftOf(data: AttributeData, id: string): Draft | null {
  const found = findValue(data.attributes, id);
  if (!found) return null;
  const { attribute, value } = found;
  return {
    attributeId: attribute.id, parentId: value.parentId, code: value.code, title: value.title, latinTitle: value.latinTitle,
    externalCode: value.externalCode, note: value.note, isLastLayer: !value.isGroup, status: value.status,
  };
}

/** A new value under a chosen place, with the next free number as its code. */
function placed(data: AttributeData, attributeId: string, parentId: string | null): Draft {
  const attribute = data.attributes.find((entry) => entry.id === attributeId);
  if (!attribute) return blank;
  const parent = parents(attribute).find((entry) => entry.id === parentId)?.id ?? null;
  const level = levelOf(attribute, chain(attribute, parent).length + 1);
  return { ...blank, attributeId, parentId: parent, code: nextCode(children(attribute, parent), level.kind, level.length) };
}

const fields = (draft: Draft) =>
  JSON.stringify([draft.attributeId, draft.parentId, draft.code.trim(), draft.title.trim(), draft.latinTitle.trim(), draft.externalCode.trim(), draft.note.trim(), draft.isLastLayer]);

export function AttributeForm({ valueId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: AttributeFormProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const location = useLocation();
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const query = new URLSearchParams(location.search);
  const copyFrom = query.get('from');
  const startAttribute = query.get('attribute');
  const startParent = query.get('parent');
  const deleteAsked = query.has('delete');

  const [data, setData] = useState<AttributeData | null>(null);
  const [draft, setDraft] = useState<Draft>(blank);
  const [baseline, setBaseline] = useState<Draft>(blank);
  const [loadError, setLoadError] = useState('');
  const [errors, setErrors] = useState<string[]>([]);
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<TabId>('main');
  const [attempt, setAttempt] = useState(0);
  const [dialog, setDialog] = useState<'delete' | 'reload' | null>(null);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  /** `now`: close this tab; `whenHidden`: close it once the saved record's tab is in front. */
  const [closing, setClosing] = useState<'now' | 'whenHidden' | null>(null);
  const ids = useId();

  const dirty = fields(draft) !== fields(baseline) || draft.status !== baseline.status;
  const stored = valueId && data ? findValue(data.attributes, valueId) : null;
  const title = valueId ? `ویژگی ${stored?.value.title ?? ''}`.trim() : 'ویژگی کالای جدید';
  useDocumentTitle(title);
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  useFormGuard({ dirty: dirty && closing === null, saving: busy, errorMessage: errors[0] ?? null, title, onSaveAndClose });

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );

  useEffect(() => {
    const controller = new AbortController();
    setLoadError('');
    loadAttributes(controller.signal).then(
      (next) => {
        if (controller.signal.aborted) return;
        let start: Draft = blank;
        if (valueId) {
          const found = draftOf(next, valueId);
          if (!found) {
            setData(null);
            setLoadError('این مورد دیگر وجود ندارد.');
            return;
          }
          start = found;
        } else if (copyFrom) {
          const source = draftOf(next, copyFrom);
          // A copy is a new, active value beside its source; code, title and reference are unique there.
          if (source) start = { ...placed(next, source.attributeId, source.parentId), title: source.title, latinTitle: source.latinTitle, note: source.note };
        } else {
          start = placed(next, startAttribute ?? next.attributes[0]?.id ?? '', startParent);
        }
        setData(next);
        setDraft(start);
        setBaseline(start);
      },
      (error: unknown) => {
        if (!controller.signal.aborted && !failed(error)) setLoadError(attributeErrors(error, false)[0] ?? 'خطا در دریافت اطلاعات.');
      },
    );
    return () => controller.abort();
  }, [valueId, copyFrom, startAttribute, startParent, attempt, failed]);

  // Another tab wrote something: an untouched form takes the new data.
  useStorageChanges(
    useCallback(() => {
      if (!dirty && !busy) setAttempt((value) => value + 1);
    }, [dirty, busy]),
  );

  const version = data?.rowVersion;
  useEffect(() => {
    if (!valueId) return undefined;
    const controller = new AbortController();
    loadValueHistory(valueId, controller.signal).then(
      (entries) => !controller.signal.aborted && setHistory({ entries, error: null }),
      (error: unknown) => {
        if (!controller.signal.aborted && !failed(error)) setHistory({ entries: null, error: attributeErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [valueId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(attributesRoute);
  }, [tabs, tabKey, navigate]);
  // Closed after the render that marked the form clean, so the guard does not ask.
  const activeKey = tabs?.state.activeKey;
  useEffect(() => {
    if (closing === null || busy) return;
    if (closing === 'whenHidden' && tabs && activeKey === tabKey) return;
    setClosing(null);
    closeThisTab();
  }, [closing, busy, activeKey, tabKey, tabs, closeThisTab]);

  const loaded = stored !== null && stored !== undefined;
  useEffect(() => {
    if (tabs && tabKey !== null && activeKey !== tabKey) return;
    if (!deleteAsked || !loaded) return;
    if (canDelete && data?.allowsWrites) setDialog('delete');
    navigate(location.pathname, { replace: true });
  }, [deleteAsked, loaded, canDelete, data, location.pathname, navigate, tabs, tabKey, activeKey]);

  if (loadError && !data) return <ErrorState message={loadError} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!data) return <LoadingState label="در حال دریافت ویژگی…" />;

  const { periodId, allowsWrites } = data;
  const attribute = data.attributes.find((entry) => entry.id === draft.attributeId) ?? null;
  const depth = attribute ? chain(attribute, draft.parentId).length + 1 : 1;
  const depths = attribute ? depthCount(attribute) : 1;
  const level = attribute ? levelOf(attribute, depth) : null;
  const kids = attribute && valueId ? children(attribute, valueId) : [];
  const deepest = depth >= depths;
  const lastLayer = deepest || (kids.length === 0 && draft.isLastLayer);
  const writable = allowsWrites && (valueId ? canEdit : canCreate);
  const readOnly = !writable || busy;
  const code = `${attribute ? fullCode(attribute, draft.parentId) : ''}${draft.code.trim()}`;

  const change = (patch: Partial<Draft>) => {
    setMessage('');
    setDraft((current) => ({ ...current, ...patch }));
  };
  const place = (attributeId: string, parentId: string | null) => {
    setMessage('');
    setDraft((current) => {
      const next = placed(data, attributeId, parentId);
      return { ...current, attributeId, parentId: next.parentId, code: next.code };
    });
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setMessage('');
    try {
      await action();
    } catch (error) {
      if (!failed(error)) setErrors(attributeErrors(error, true));
    } finally {
      setBusy(false);
    }
  };

  const save = (after: After) =>
    run(async () => {
      if (data.rowVersion === null) {
        setErrors(['ابتدا «تنظیمات کدینگ کالا و انبار» این دوره مالی را ذخیره کنید.']);
        return;
      }
      let next = data;
      let id = valueId;
      let wrote = false;
      if (!id || fields(draft) !== fields(baseline)) {
        const missing = [!attribute && 'لایه کدینگ', !draft.code.trim() && 'کد ویژگی', !draft.title.trim() && 'عنوان فارسی'].filter(Boolean);
        if (missing.length) {
          setTab('main');
          setErrors([`این موارد را وارد کنید: ${missing.join('، ')}.`]);
          return;
        }
        const { status: _status, ...values } = draft;
        next = await saveValue(id, periodId, next.rowVersion, { ...values, isLastLayer: lastLayer });
        wrote = true;
        if (!id) {
          // The server returns the stored code; the new value is the one that was not there before.
          const known = new Set(data.attributes.flatMap((entry) => entry.values.map((value) => value.id)));
          id = next.attributes.flatMap((entry) => entry.values).find((value) => !known.has(value.id))?.id ?? null;
        }
        // What is stored is taken over before the status write, so a refused status does not leave an old version.
        setData(next);
        const written = id ? draftOf(next, id) : null;
        if (written && valueId) setBaseline(written);
        storageChanged();
      }
      if (id && draft.status !== findValue(next.attributes, id)?.value.status) {
        next = await changeValueStatus(id, periodId, next.rowVersion, draft.status);
        wrote = true;
      }
      const saved = id ? draftOf(next, id) : null;
      setData(next);
      if (saved) {
        setDraft(saved);
        setBaseline(saved);
      }
      if (wrote) storageChanged();
      setMessage(wrote ? 'ذخیره شد.' : 'تغییری برای ذخیره نیست.');
      if (after === 'close') {
        setClosing('now');
      } else if (after === 'new') {
        if (valueId) {
          openInNewTab(`${attributesRoute}/new?attribute=${draft.attributeId}${draft.parentId ? `&parent=${draft.parentId}` : ''}`);
        } else {
          const fresh = placed(next, draft.attributeId, draft.parentId);
          setDraft(fresh);
          setBaseline(fresh);
        }
      } else if (!valueId && id) {
        navigate(`${attributesRoute}/${id}`);
        if (tabs) setClosing('whenHidden');
      }
    });
  saveAndClose.current = () => void save('close');

  const remove = () =>
    run(async () => {
      if (!valueId) return;
      await deleteValue(valueId, periodId, data.rowVersion);
      setDialog(null);
      setBaseline(draft);
      setClosing('now');
      storageChanged();
    });

  const reload = () => {
    setDialog(null);
    setErrors([]);
    setAttempt((value) => value + 1);
  };

  const noWrite = !allowsWrites ? 'دورهٔ مالی بسته است و فقط خواندنی است.' : !writable ? 'دسترسی لازم را ندارید.' : undefined;
  const stillNew = valueId ? undefined : 'رکورد هنوز ذخیره نشده است.';
  const canSave = allowsWrites && !busy && (writable || (valueId !== null && canDeactivate));
  const canHaveChild = !!stored && stored.value.isGroup && depth < depths;
  const newChild = () => openInNewTab(`${attributesRoute}/new?attribute=${draft.attributeId}&parent=${valueId}`);

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">دورهٔ مالی بسته است و فقط خواندنی است.</div> : null}
      {data.rowVersion === null ? <Alert tone="warning">ابتدا «تنظیمات کدینگ کالا و انبار» این دوره مالی را ذخیره کنید.</Alert> : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error">
          {errors.map((text) => (
            <span key={text} className="block">{text}</span>
          ))}
        </Alert>
      ) : null}
      <div className="panel">
        <div className="hd">
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.title || 'ویژگی کالای جدید'}</h1>
            <div className="hd-meta">
              <span><bdi dir="ltr">{code ? faCode(code) : '—'}</bdi></span>
              <span>{statusLabel[draft.status]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[var(--sc-mark-soft)] px-2.5 py-1 text-xs text-[var(--sc-warn)]">ذخیره‌نشده</span> : null}
          <button type="button" className="btn" disabled={!canHaveChild || !canCreate || !allowsWrites} onClick={newChild}>زیرمجموعهٔ جدید</button>
          <button type="button" className="btn" onClick={() => openInNewTab(`${attributesRoute}/tree`)}>نمای تمام درختی</button>
        </div>
        <div className="bar anchor">
          <Toolbar
            kind="form"
            label="فرمان‌های ویژگی کالا"
            actions={{
              new: { run: () => openInNewTab(`${attributesRoute}/new?attribute=${draft.attributeId}`), disabled: !valueId || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              save: { run: () => void save('stay'), disabled: !canSave },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${attributesRoute}/new?from=${valueId}`), disabled: !valueId || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: () => { setErrors([]); setDialog('delete'); }, disabled: !valueId || !canDelete || !allowsWrites || busy, reason: stillNew ?? noWrite },
              print: { run: () => { requestPrint({ kind: 'attributes', ids: null, layoutId: 'card', recordId: valueId }); navigate(`${attributesRoute}/print`); }, disabled: !valueId },
              reload: { run: () => (dirty ? setDialog('reload') : reload()), disabled: busy },
              back: { run: () => navigate(attributesRoute) },
              ...statusActions({
                stored: valueId !== null,
                current: draft.status,
                locked: !allowsWrites || busy,
                allowed: (value) => canDeactivate || value === (stored?.value.status ?? 'active'),
                choose: (value) => {
                  setTab('main');
                  change({ status: value });
                },
              }),
            }}
          />
        </div>
      </div>
      <section className="panel min-h-[360px] min-w-0">
        <TabList<TabId>
          idBase={ids}
          label="بخش‌های ویژگی کالا"
          items={
            valueId
              ? [{ id: 'main', label: 'اطلاعات اصلی' }, { id: 'children', label: 'زیرمجموعه‌ها', count: kids.length }, { id: 'audit', label: 'سوابق تغییرات' }]
              : [{ id: 'main', label: 'اطلاعات اصلی' }]
          }
          value={tab}
          onSelect={setTab}
        />
        <div role="tabpanel" id={`${ids}-panel`} aria-labelledby={`${ids}-tab-${tab}`} className="px-[22px] py-[18px]">
          {tab === 'audit' ? (
            <AuditTab history={history} />
          ) : tab === 'children' ? (
            kids.length === 0 ? (
              <p>زیرمجموعه‌ای ثبت نشده است.</p>
            ) : (
              <ul className="flex flex-col gap-1">
                {kids.map((kid) => (
                  <li key={kid.id}>
                    <button type="button" className="row-name" onClick={() => openInNewTab(`${attributesRoute}/${kid.id}`)}>
                      <bdi dir="ltr">{faCode(kid.code)}</bdi> — {kid.title}
                    </button>
                  </li>
                ))}
              </ul>
            )
          ) : (
            <div className="fgrid">
              <div className="fl">
                <label className="req" htmlFor={`${ids}-attribute`}>لایه کدینگ</label>
                <select id={`${ids}-attribute`} className="in" aria-required disabled={readOnly || valueId !== null} value={draft.attributeId}
                  onChange={(event) => place(event.target.value, null)}>
                  <option value="">انتخاب کنید</option>
                  {data.attributes.map((entry) => (
                    <option key={entry.id} value={entry.id}>{entry.title}</option>
                  ))}
                </select>
              </div>
              <div className="fl">
                <label htmlFor={`${ids}-parent`}>پیش کد</label>
                <select id={`${ids}-parent`} className="in" disabled={readOnly || valueId !== null || !attribute?.isTree} value={draft.parentId ?? ''}
                  onChange={(event) => place(draft.attributeId, event.target.value || null)}>
                  <option value="">بدون پیش کد (لایهٔ نخست)</option>
                  {attribute
                    ? (valueId ? chain(attribute, draft.parentId).slice(-1) : parents(attribute)).map((entry) => (
                        <option key={entry.id} value={entry.id}>{pathTitle(attribute, entry.id)}</option>
                      ))
                    : null}
                </select>
              </div>
              <div className="fl">
                <label className="req" htmlFor={`${ids}-code`}>کد ویژگی</label>
                <input id={`${ids}-code`} className="in" dir="ltr" autoComplete="off" maxLength={level?.length} aria-required aria-describedby={`${ids}-code-hint`}
                  readOnly={readOnly} value={draft.code} onChange={(event) => change({ code: event.target.value })} />
                <small id={`${ids}-code-hint`}>{level ? `${fa(level.length)} نویسه، ${kindLabel[level.kind]}` : ''}</small>
              </div>
              <div className="fl">
                <label className="req" htmlFor={`${ids}-title`}>عنوان فارسی</label>
                <input id={`${ids}-title`} className="in" maxLength={100} aria-required readOnly={readOnly} value={draft.title} onChange={(event) => change({ title: event.target.value })} />
              </div>
              <div className="fl">
                <label htmlFor={`${ids}-latin`}>عنوان انگلیسی</label>
                <input id={`${ids}-latin`} className="in" dir="ltr" maxLength={100} readOnly={readOnly} value={draft.latinTitle} onChange={(event) => change({ latinTitle: event.target.value })} />
              </div>
              <div className="fl">
                <label htmlFor={`${ids}-external`}>کد مرجع خارجی</label>
                <input id={`${ids}-external`} className="in" dir="ltr" maxLength={50} readOnly={readOnly} value={draft.externalCode} onChange={(event) => change({ externalCode: event.target.value })} />
              </div>
              <div className="fl">
                <label htmlFor={`${ids}-status`}>وضعیت</label>
                <select id={`${ids}-status`} className="in" disabled={!allowsWrites || busy || !canDeactivate || valueId === null} value={draft.status}
                  onChange={(event) => change({ status: statusChoices.find((choice) => choice.value === event.target.value)!.value })}>
                  {statusChoices.map((choice) => (
                    <option key={choice.value} value={choice.value}>{statusLabel[choice.value]}</option>
                  ))}
                </select>
              </div>
              <label className="full flex items-center gap-2">
                <input type="checkbox" checked={lastLayer} disabled={readOnly || deepest || kids.length > 0}
                  onChange={(event) => change({ isLastLayer: event.target.checked })} />
                لایهٔ آخر است (در کالا انتخاب می‌شود)
              </label>
              <div className="fl full">
                <label htmlFor={`${ids}-note`}>یادداشت</label>
                <textarea id={`${ids}-note`} className="in" rows={3} maxLength={1000} readOnly={readOnly} value={draft.note} onChange={(event) => change({ note: event.target.value })} />
              </div>
              {attribute ? (
                <div className="full">
                  <b>ساختار کد (از تنظیمات کدینگ)</b>
                  <ol className="flex flex-wrap gap-2 pt-1">
                    {Array.from({ length: depths }, (_, index) => {
                      const info = levelOf(attribute, index + 1);
                      return (
                        <li key={index} aria-current={index + 1 === depth ? 'step' : undefined}
                          className={index + 1 === depth ? 'rounded-lg border-2 border-[var(--sc-line)] bg-[var(--sc-mark-soft)] px-2.5 py-1' : 'rounded-lg border border-[var(--sc-line)] px-2.5 py-1'}>
                          {info.title}: {fa(info.length)} {kindLabel[info.kind]}
                        </li>
                      );
                    })}
                  </ol>
                  <p className="pt-2">کد کامل: <bdi dir="ltr" className="font-bold">{code ? faCode(code) : '—'}</bdi></p>
                </div>
              ) : (
                <p className="full">ویژگی‌ای تعریف نشده است؛ آن را در «تنظیمات کدینگ کالا و انبار» بسازید.</p>
              )}
            </div>
          )}
        </div>
      </section>
      <p role="status" className={message ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>{message}</p>
      <ConfirmDialog open={dialog === 'reload'} tone="danger" title="بارگذاری مجدد" description="تغییرات ذخیره‌نشدهٔ این تب از بین می‌رود." confirmLabel="بارگذاری مجدد" cancelLabel="انصراف" onConfirm={reload} onCancel={() => setDialog(null)} />
      <ConfirmDialog open={dialog === 'delete'} tone="danger" title={`حذف ${draft.title}`} description="این کار برگشت ندارد." confirmLabel="حذف" busy={busy} onConfirm={remove} onCancel={() => setDialog(null)}>
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
