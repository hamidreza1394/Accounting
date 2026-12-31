import { useCallback, useContext, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { newUploadId, statusLabel } from '../storage/api';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { TabList } from '../storage/formParts';
import { AuditTab, type HistoryState } from '../storage/FormTabs';
import { requestPrint } from '../../print/printModel';
import { useShortcuts } from '../storage/shortcuts';
import { statusActions, Toolbar } from '../storage/Toolbar';
import { faCode } from '../taxid/text';
import {
  changeGoodsStatus,
  deleteGoods,
  goodsErrors,
  goodsFlags,
  goodsRoute,
  goodsTreeRoute,
  goodsTypes,
  groupChain,
  groupCode,
  loadGoods,
  loadGoodsHistory,
  loadGroups,
  loadLookups,
  measures,
  reserveLevels,
  saveGoods,
  stockProblem,
  valuations,
  type Goods,
  type GoodsData,
  type GoodsDraft,
  type GoodsSwitch,
  type GroupData,
  type Lookup,
  type LookupKind,
  type Stock,
} from './api';
import { GroupDialog, LookupDialog, lookupNames } from './dialogs';
import { goodsGaps } from './gaps';
import { BarcodePatterns } from './patterns';
import { Notes, Reorders, Substitutes } from './supply';
import { combinations } from './variants';
import { goodsLinkTabs } from './itemMenu';
import { Formulas } from './bom';
import { GoodsCurrencies } from './currency';
import { Relations } from './relations';
import { SaleStopCard } from './saleStop';
import { CombinationTaxIds, TaxSummary } from './tax';
import { SubsidiaryCard } from './subsidiary';
import { Conversation, Groupings, StatusHistory } from './talk';
import { LinkCombo, type ComboItem } from './LinkCombo';
import { Barcodes, ControlFactors, GoodsWarehouses, linkFactors, newFactor, PolicySection, SubUnits } from './stock';
import { GoodsAttachments, GoodsImages } from './files';
import { VariantsSection } from './variants';
import '../storage/storage.css';

export type GoodsFormProps = {
  /** Null for a new item. */
  goodsId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'stock' | 'tax' | 'currency' | 'subsidiary' | 'photos' | 'files' | 'relations' | 'audit' | 'groupings' | 'status' | 'chat' | 'processes';
type SubTab = 'tech' | 'units' | 'factors' | 'barcodes' | 'subs' | 'bom' | 'notes' | 'desc';
type Loaded = { data: GoodsData; groups: GroupData; lookups: Lookup[] };
type Dialog =
  | { kind: 'delete' | 'reload' }
  | { kind: 'first'; after: After; title: string }
  | { kind: 'group'; parentId: string | null; id: string | null }
  | { kind: 'lookup'; of: Exclude<LookupKind, 'barcode-pattern'>; id: string | null };

export const blankGoods = (groupId = ''): GoodsDraft => ({
  groupId, serial: '', title: '', latinTitle: '', externalCode: '', technicalNumber: '', kind: 'goods', unitId: '', natureId: '',
  valuation: 'average', valueClassId: '', reserveLevel: 'warehouse', taxId: '', taxTitle: '', taxGroupId: '', canBuy: false,
  canSell: false, canMake: false, isNonStock: false, hasSerialNumbers: false, hasExpiryDate: false, reservesByFactor: false,
  holdsOnReceipt: false, holdsOnIssue: false, technicalSpec: '', makerId: '', otherSpec: '', length: '', width: '',
  height: '', weight: '', extra1: '', extra2: '', description: '', variants: { attributes: [], combinations: [] },
  stock: { units: [], warehouses: [], factors: [], policy: null, barcodes: [], patterns: [], substitutes: [], reorders: [], notes: [], formulas: [], currency: null, saleStop: null, combinationTaxes: null, subsidiary: null, groupings: [] },
});
const draftKeys = Object.keys(blankGoods()) as (keyof GoodsDraft)[];
const draftOf = (item: Goods): GoodsDraft => Object.fromEntries(draftKeys.map((key) => [key, item[key]])) as GoodsDraft;
const fields = (draft: GoodsDraft) => JSON.stringify(draftKeys.map((key) => draft[key]));

/** Choices that cannot be true together are cleared as the other one is made. */
export function consistent(draft: GoodsDraft): GoodsDraft {
  const next = { ...draft };
  if (next.kind === 'service') Object.assign(next, { canMake: false, hasSerialNumbers: false, hasExpiryDate: false });
  if (next.reserveLevel === 'none') next.reservesByFactor = false;
  return next;
}
const blocked = (draft: GoodsDraft, key: GoodsSwitch) =>
  (key === 'canMake' && (draft.kind === 'service' || draft.isNonStock)) ||
  (key === 'isNonStock' && draft.canMake) ||
  ((key === 'hasSerialNumbers' || key === 'hasExpiryDate') && draft.kind === 'service') ||
  (key === 'reservesByFactor' && draft.reserveLevel === 'none');

const fixedItems = (list: readonly (readonly [string, string])[]): ComboItem[] => list.map(([id, title]) => ({ id, title }));

export function GoodsForm({ goodsId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: GoodsFormProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const location = useLocation();
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const query = new URLSearchParams(location.search);
  const copyFrom = query.get('from');
  const startGroup = query.get('group') ?? '';
  const deleteAsked = query.has('delete');

  const [loaded, setLoaded] = useState<Loaded | null>(null);
  const [record, setRecord] = useState<Goods | null>(null);
  // The record on screen for callbacks that must stay identity-stable; a recovered create puts its
  // record here, so a reload finds it without depending on the state in a callback's dependencies.
  const recordRef = useRef<Goods | null>(null);
  recordRef.current = record;
  const [draft, setDraft] = useState<GoodsDraft>(() => blankGoods(startGroup));
  const [baseline, setBaseline] = useState<GoodsDraft>(draft);
  const [status, setStatus] = useState<{ value: Goods['status']; reason: string }>({ value: 'active', reason: '' });
  const [loadError, setLoadError] = useState('');
  const [errors, setErrors] = useState<string[]>([]);
  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<TabId>('main');
  // A menu of the list or the tree may open the item straight at one of its tabs.
  const askedTab = goodsLinkTabs.find((id) => id === query.get('tab'));
  useEffect(() => {
    if (askedTab) setTab(askedTab);
  }, [askedTab]);
  const [sub, setSub] = useState<SubTab>('tech');
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  const [closing, setClosing] = useState<'now' | 'whenHidden' | null>(null);
  const ids = useId();
  const createId = useRef(newUploadId());
  const started = useRef(false);

  const dirty = fields(draft) !== fields(baseline) || (record !== null && (status.value !== record.status || status.reason !== record.statusReason));
  const title = goodsId ? `کالا ${record?.title ?? ''}`.trim() : 'کالای جدید';
  useDocumentTitle(title);
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  useFormGuard({ dirty: dirty && closing === null, saving: busy, errorMessage: errors[0] ?? null, title, onSaveAndClose });

  const failed = useCallback((error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error), [onUnauthenticated]);

  const adopt = useCallback((item: Goods) => {
    const value = draftOf(item);
    setRecord(item);
    setDraft(value);
    setBaseline(value);
    setStatus({ value: item.status, reason: item.statusReason });
  }, []);

  const load = useCallback(
    async (signal?: AbortSignal) => {
      const [data, groups, lookups] = await Promise.all([loadGoods(signal), loadGroups(signal), loadLookups(signal)]);
      return { data, groups, lookups };
    },
    [],
  );

  /** `replace`: the record on screen is taken from the server again; otherwise only the lists are refreshed. */
  const refresh = useCallback(
    (replace: boolean, signal?: AbortSignal) => {
      setLoadError('');
      load(signal).then(
        (next) => {
          if (signal?.aborted) return;
          setLoaded(next);
          // A recovered create makes the recovered record the record on screen, so a reload reads it
          // instead of the copy source the form started from. The record comes from a ref: putting it in
          // the dependencies would re-run the mount effect and reload for ever.
          const source = next.data.items.find((item) => item.id === (goodsId ?? recordRef.current?.id ?? copyFrom));
          if (goodsId && !source) {
            setLoadError('این کالا پیدا نشد.');
            return;
          }
          if (!replace || !source) return;
          if (goodsId || recordRef.current?.id === source.id) adopt(source);
          // A copy is a new item: what must be unique is typed again.
          else {
            // Barcodes belong to one item, so a copy starts without them.
            const copy = draftOf(source);
            setDraft({ ...copy, serial: '', title: '', latinTitle: '', externalCode: '', stock: { ...copy.stock, barcodes: [] } });
          }
        },
        (error: unknown) => {
          if (!signal?.aborted && !failed(error)) setLoadError(goodsErrors(error, false)[0] ?? 'خطا در دریافت اطلاعات.');
        },
      );
    },
    [load, goodsId, copyFrom, adopt, failed],
  );

  useEffect(() => {
    const controller = new AbortController();
    refresh(true, controller.signal);
    started.current = true;
    return () => controller.abort();
  }, [refresh]);
  // Another tab wrote a unit, a group or an item: the lists follow, what the user typed stays.
  useStorageChanges(useCallback(() => started.current && refresh(false), [refresh]));

  const version = record?.rowVersion;
  useEffect(() => {
    if (!goodsId) return undefined;
    const controller = new AbortController();
    loadGoodsHistory(goodsId, controller.signal).then(
      (entries) => !controller.signal.aborted && setHistory({ entries, error: null }),
      (error: unknown) => {
        if (!controller.signal.aborted && !failed(error)) setHistory({ entries: null, error: goodsErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
  }, [goodsId, version, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(goodsRoute);
  }, [tabs, tabKey, navigate]);
  const activeKey = tabs?.state.activeKey;
  useEffect(() => {
    if (closing === null || busy) return;
    if (closing === 'whenHidden' && tabs && activeKey === tabKey) return;
    setClosing(null);
    closeThisTab();
  }, [closing, busy, activeKey, tabKey, tabs, closeThisTab]);

  const isLoaded = record !== null;
  const allowsWrites = loaded?.data.allowsWrites === true;
  useEffect(() => {
    if (tabs && tabKey !== null && activeKey !== tabKey) return;
    if (!deleteAsked || !isLoaded) return;
    if (canDelete && allowsWrites) setDialog({ kind: 'delete' });
    navigate(location.pathname, { replace: true });
  }, [deleteAsked, isLoaded, canDelete, allowsWrites, location.pathname, navigate, tabs, tabKey, activeKey]);

  if (loadError && !record) return <ErrorState message={loadError} onRetry={() => refresh(true)} />;
  if (!loaded || (goodsId && !record)) return <LoadingState label="در حال دریافت کالا…" />;

  const { data, groups, lookups } = loaded;
  const periodId = data.periodId;
  const stored = record?.id ?? null;
  const writable = allowsWrites && data.settingsSaved && (stored ? canEdit : canCreate);
  const readOnly = !writable || busy;
  const change = (patch: Partial<GoodsDraft>) => {
    setMessage('');
    setDraft((current) => consistent({ ...current, ...patch }));
  };

  const changeStock = (patch: Partial<Stock>) => change({ stock: { ...draft.stock, ...patch } });

  const chain = draft.groupId ? groupChain(groups.groups, draft.groupId) : [];
  const group = chain[chain.length - 1];
  const hasChildren = !!group && groups.groups.some((entry) => entry.parentId === group.id);
  const lastLayer = !!group && !hasChildren && (group.isLastLayer || group.level >= groups.layers.length - 1 || data.items.some((item) => item.groupId === group.id));
  const deadGroup = chain.find((entry) => !entry.isActive);
  const code = !group
    ? ''
    : record && record.groupId === draft.groupId && record.serial === draft.serial
      ? record.code
      : [groupCode(groups, group.id), draft.serial].filter(Boolean).join(groups.separator);

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setMessage('');
    try {
      await action();
    } catch (error) {
      if (!failed(error)) setErrors(goodsErrors(error, true));
    } finally {
      setBusy(false);
    }
  };

  const save = (after: After, confirmed = false) =>
    run(async () => {
      let current = record;
      const changed = !current || fields(draft) !== fields(baseline);
      if (changed) {
        const missing = [
          !draft.groupId && 'گروه کالا',
          !draft.title.trim() && 'عنوان',
          !draft.unitId && 'واحد سنجش اصلی',
          !draft.natureId && 'ماهیت کالا',
          !goodsTypes.some(([key]) => draft[key]) && 'نوع کالا',
        ].filter(Boolean);
        if (missing.length) {
          setTab('main');
          setErrors([`این موارد را کامل کنید: ${missing.join('، ')}.`]);
          return;
        }
      }
      const problem = changed ? stockProblem(draft.stock) : null;
      if (problem) {
        // Open the section that holds the offending rows: the list that alone raises the same message.
        const lists = Object.entries(draft.stock).filter(([, rows]) => Array.isArray(rows));
        const none = Object.fromEntries(lists.map(([key]) => [key, []]));
        const [at = ''] = lists.find(([key, rows]) => stockProblem({ ...draft.stock, ...none, [key]: rows }) === problem) ?? [];
        const places: Record<string, SubTab> = { units: 'units', factors: 'factors', barcodes: 'barcodes', substitutes: 'subs', notes: 'notes' };
        const place = places[at];
        if (at === 'warehouses' || at === 'reorders') setTab('stock');
        else if (place) {
          setTab('main');
          setSub(place);
        }
        setErrors([problem]);
        return;
      }
      if (status.value !== 'active' && !status.reason.trim()) {
        setTab('main');
        setErrors(['دلیل تغییر وضعیت را بنویسید.']);
        return;
      }
      // The first item of a group that may still grow closes it to subgroups; the user agrees first.
      if (!confirmed && changed && group && !group.isLastLayer && group.level + 1 < groups.layers.length && record?.groupId !== group.id
        && !data.items.some((item) => item.groupId === group.id)) {
        setDialog({ kind: 'first', after, title: group.title });
        return;
      }
      let wrote = false;
      let recovered: Goods | null = null;
      if (changed) {
        const id = current?.id ?? createId.current;
        let next: GoodsData;
        try {
          next = await saveGoods(current?.id ?? null, periodId, current?.rowVersion ?? null, draft, createId.current);
        } catch (failure) {
          // A lost response after a committed create: the server holds this create id already. The stored
          // record — possibly carrying another user's later edit — is adopted exactly as it stands and this
          // draft is never forced onto it, so no intervening edit is overwritten; what the user typed stays
          // in the form for an explicit save. There is never a second create.
          if (current !== null || !(failure instanceof ApiError) || failure.status !== 409) throw failure;
          next = await loadGoods();
          recovered = next.items.find((item) => item.id === createId.current) ?? null;
          if (!recovered) throw failure;
        }
        setLoaded({ ...loaded, data: next });
        if (recovered) {
          current = recovered;
          storageChanged();
          setRecord(recovered);
          setBaseline(draftOf(recovered));
        } else {
          current = next.items.find((item) => item.id === id) ?? null;
          if (!current) throw new Error('saved_item_missing');
          wrote = true;
          storageChanged();
          setRecord(current);
          setBaseline(draftOf(current));
          setDraft(draftOf(current));
        }
      }
      if (!recovered && current && (status.value !== current.status || status.reason !== current.statusReason)) {
        const id = current.id;
        const next = await changeGoodsStatus(id, periodId, current.rowVersion, status.value, status.reason);
        setLoaded({ ...loaded, data: next });
        current = next.items.find((item) => item.id === id) ?? current;
        wrote = true;
        storageChanged();
      }
      if (recovered) {
        // The recovered record is the record; adopt would overwrite the draft the user still sees, so
        // what they typed stays in the form for an explicit save.
        setMessage('این کالا در تلاش قبل ساخته شده بود و بازیابی شد؛ پیش‌نویس روی آن نوشته نشد. برای ذخیرهٔ نوشته‌ها دوباره ذخیره کنید.');
        return;
      }
      if (!current) return;
      adopt(current);
      setMessage(wrote ? 'ذخیره شد.' : 'تغییری برای ذخیره نیست.');
      if (after === 'new') {
        if (!goodsId) {
          createId.current = newUploadId();
          const next = blankGoods(current.groupId);
          setRecord(null);
          setDraft(next);
          setBaseline(next);
          setStatus({ value: 'active', reason: '' });
          return;
        }
        openInNewTab(`${goodsRoute}/new?group=${current.groupId}`);
      } else if (after === 'close') {
        setClosing('now');
      } else if (!goodsId) {
        navigate(`${goodsRoute}/${current.id}`);
        if (tabs) setClosing('whenHidden');
      }
    });
  saveAndClose.current = () => void save('close');

  const remove = () =>
    run(async () => {
      if (!record) return;
      await deleteGoods(record.id, periodId, record.rowVersion);
      setDialog(null);
      setBaseline(draft);
      setStatus({ value: record.status, reason: record.statusReason });
      storageChanged();
      setClosing('now');
    });

  const reload = () => {
    setDialog(null);
    setErrors([]);
    refresh(true);
  };

  const noWrite = !allowsWrites ? 'دورهٔ مالی بسته است و فقط خواندنی است.' : !writable ? 'دسترسی لازم را ندارید.' : undefined;
  const stillNew = stored === null ? 'رکورد هنوز ذخیره نشده است.' : undefined;
  const canSave = allowsWrites && !busy && (writable || (stored !== null && canDeactivate));

  const lookupItems = (of: LookupKind) => lookups.filter((item) => item.kind === of);
  const lookupCombo = (of: Exclude<LookupKind, 'barcode-pattern'>, key: 'natureId' | 'taxGroupId' | 'valueClassId' | 'makerId', required = false) => (
    <LinkCombo
      label={lookupNames[of]}
      items={lookupItems(of)}
      value={draft[key]}
      required={required}
      disabled={readOnly}
      onChange={(value) => change({ [key]: value })}
      onNew={canCreate ? () => setDialog({ kind: 'lookup', of, id: null }) : undefined}
      onEdit={canEdit ? (id) => setDialog({ kind: 'lookup', of, id }) : undefined}
      onReload={() => refresh(false)}
    />
  );
  const field = (label: string, body: ReactNode, required = false, htmlFor?: string) => (
    <div className="fl">
      {htmlFor ? <label className={required ? 'req' : undefined} htmlFor={htmlFor}>{label}</label> : <span className={required ? 'req' : undefined}>{label}</span>}
      {body}
    </div>
  );
  const input = (key: 'title' | 'latinTitle' | 'technicalNumber' | 'externalCode' | 'technicalSpec' | 'otherSpec' | 'extra1' | 'extra2' | 'taxTitle',
    label: string, max: number, ltr = false, required = false) =>
    field(label, (
      <input id={`${ids}-${key}`} className="in" dir={ltr ? 'ltr' : undefined} maxLength={max} autoComplete="off" aria-required={required || undefined}
        readOnly={readOnly} value={draft[key]} onChange={(event) => change({ [key]: event.target.value })} />
    ), required, `${ids}-${key}`);
  const switches = (list: readonly (readonly [GoodsSwitch, string])[]) => (
    <div className="flex flex-wrap gap-2">
      {list.map(([key, label]) => (
        <label key={key} className="btn check-line">
          <input type="checkbox" checked={draft[key]} disabled={readOnly || blocked(draft, key)} onChange={(event) => change({ [key]: event.target.checked })} />
          {label}
        </label>
      ))}
    </div>
  );

  /** One combobox per coding layer: the chosen chain, then the next layer while the group may still grow. */
  const open = !group || (!group.isLastLayer && group.level + 1 < groups.layers.length);
  const layerCount = Math.min(groups.layers.length, chain.length + (open ? 1 : 0));
  const layerBar = (
    <section className="panel" aria-label="لایه‌های کالا">
      <div className="fgrid">
        {Array.from({ length: layerCount }, (_, index) => {
          const parent = index === 0 ? null : chain[index - 1]!.id;
          const layer = groups.layers[index]!;
          return (
            <div className="fl" key={index}>
              <span className={index === 0 ? 'req' : undefined}>{layer.title}</span>
              <LinkCombo
                label={layer.title}
                items={groups.groups.filter((entry) => entry.parentId === parent).map((entry) => ({ id: entry.id, title: entry.title, code: faCode(entry.code), isActive: entry.isActive }))}
                value={chain[index]?.id ?? ''}
                disabled={readOnly}
                onChange={(value) => change({ groupId: value || (parent ?? '') })}
                onNew={canCreate ? () => setDialog({ kind: 'group', parentId: parent, id: null }) : undefined}
                onEdit={canEdit ? (id) => setDialog({ kind: 'group', parentId: parent, id }) : undefined}
                onReload={() => refresh(false)}
              />
            </div>
          );
        })}
      </div>
      {groups.layers.length === 0 ? <div className="empty">ابتدا تنظیمات کدینگ کالا را ذخیره کنید.</div> : null}
    </section>
  );

  const steps: [string, boolean, string][] = [
    ['لایهٔ آخر', lastLayer, !group ? 'گروه کالا انتخاب نشده' : lastLayer ? `«${group.title}»` : `«${group.title}» هنوز لایهٔ آخر نیست`],
    ['ثبت کالا', stored !== null, stored ? 'ذخیره شده' : 'هنوز ذخیره نشده'],
    ['فعال بودن', stored !== null && record?.status === 'active' && !deadGroup,
      !stored ? 'پس از ذخیره' : deadGroup ? `گروه «${deadGroup.title}» غیرفعال است` : record?.status === 'active' ? 'کالا و گروه‌ها فعال‌اند' : `وضعیت کالا «${statusLabel[record!.status]}» است`],
  ];
  const ready = steps.every((step) => step[1]);

  const main = (
    <div className="flex flex-col gap-3">
      {layerBar}
      <div role="status" className="note">
        <strong>{ready ? 'در فرم‌های ورود اطلاعات دیده می‌شود' : 'هنوز در فرم‌های ورود اطلاعات دیده نمی‌شود'}</strong>
        <ol className="flex flex-wrap gap-4">
          {steps.map(([label, done, text]) => (
            <li key={label}>{done ? '✓' : '○'} {label}: <span className="muted">{text}</span></li>
          ))}
        </ol>
        {stored && record && goodsGaps(record).length ? <p>کمبودهای این کالا: {goodsGaps(record).join('، ')}.</p> : null}
      </div>
      <section className="panel" aria-label="شناسه و عنوان">
        <div className="fgrid">
          {field('کد', <input id={`${ids}-code`} className="in" dir="ltr" readOnly value={code ? faCode(code) : ''} placeholder="پس از انتخاب گروه" />, false, `${ids}-code`)}
          {data.serialEnabled && data.manualCodeAllowed
            ? field('ردیف کالا', <input id={`${ids}-serial`} className="in" dir="ltr" autoComplete="off" readOnly={readOnly} placeholder="خالی: خودکار" value={draft.serial}
                onChange={(event) => change({ serial: event.target.value })} />, false, `${ids}-serial`)
            : null}
          {input('title', 'عنوان', 200, false, true)}
          {input('latinTitle', 'عنوان انگلیسی', 200, true)}
          {field('واحد سنجش اصلی', (
            <LinkCombo label="واحد سنجش اصلی" items={data.units} value={draft.unitId} required disabled={readOnly} onChange={(unitId) => change({ unitId })}
              onNew={() => openInNewTab('/inventory/units/new')} onEdit={(id) => openInNewTab(`/inventory/units/${id}`)} onReload={() => refresh(false)} />
          ), true)}
          {input('technicalNumber', 'شماره فنی', 50, true)}
          {input('externalCode', 'کد مرجع خارجی', 40, true)}
        </div>
      </section>
      <section className="panel" aria-label="ماهیت و ارزش‌گذاری">
        <div className="fgrid">
          {field('کالا / خدمت', (
            <div className="seg" role="group" aria-label="کالا / خدمت">
              {([['goods', 'کالا'], ['service', 'خدمت']] as const).map(([key, label]) => (
                <button key={key} type="button" aria-pressed={draft.kind === key} disabled={readOnly} onClick={() => change({ kind: key })}>
                  {label}
                </button>
              ))}
            </div>
          ))}
          {field('ماهیت کالا', lookupCombo('nature', 'natureId', true), true)}
          {field('روش قیمت‌گذاری', <LinkCombo label="روش قیمت‌گذاری" items={fixedItems(valuations)} value={draft.valuation} noClear disabled={readOnly} onChange={(valuation) => change({ valuation })} />)}
          {field('نوع ارزش', lookupCombo('value-class', 'valueClassId'))}
          {field('سطح رزرو', <LinkCombo label="سطح رزرو" items={fixedItems(reserveLevels)} value={draft.reserveLevel} noClear disabled={readOnly} onChange={(reserveLevel) => change({ reserveLevel })} />)}
          {stored !== null && status.value !== 'active'
            ? field('دلیل وضعیت', <input id={`${ids}-reason`} className="in" maxLength={500} aria-required disabled={!canDeactivate} value={status.reason}
                onChange={(event) => setStatus({ ...status, reason: event.target.value })} />, true, `${ids}-reason`)
            : null}
        </div>
      </section>
      {draft.canSell || draft.stock.saleStop?.on ? (
        <SaleStopCard value={draft.stock.saleStop} onChange={(saleStop) => changeStock({ saleStop })} disabled={readOnly || !canDeactivate}
          attributes={data.attributes} variants={draft.variants} />
      ) : null}
      <section className="panel" aria-label="نوع کالا">
        <div className="fgrid">
          {field('نوع کالا', switches(goodsTypes), true)}
          {field('کنترل‌ها', switches(goodsFlags))}
        </div>
      </section>
      <section className="panel" aria-label="ویژگی‌ها و ترکیب‌ها">
        <VariantsSection attributes={data.attributes} value={draft.variants}
          onChange={(variants) => change({ variants, stock: { ...draft.stock, factors: linkFactors(draft.stock.factors, draft.variants, variants) } })} readOnly={readOnly} code={code}
          separator={groups.separator} units={data.units} unitId={draft.unitId}
          onOpenAttributes={() => openInNewTab('/inventory/attributes')} />
      </section>
      <section className="panel" aria-label="مشخصات">
        <TabList<SubTab> label="بخش‌های مشخصات" small items={[{ id: 'tech', label: 'مشخصات فنی' }, { id: 'units', label: 'واحدهای فرعی' }, { id: 'factors', label: 'عوامل کنترلی' }, { id: 'barcodes', label: 'بارکد' }, { id: 'subs', label: 'کالاهای جایگزین' }, { id: 'bom', label: 'اجزای کالا' }, { id: 'notes', label: 'یادداشت‌ها' }, { id: 'desc', label: 'شرح و سایر' }]} value={sub} onSelect={setSub} />
        <div className={sub === 'tech' || sub === 'desc' ? 'fgrid' : 'hidden'}>
          {sub === 'tech' ? (
            <>
              {measures.map(([key, label]) =>
                <div className="fl" key={key}>
                  <label htmlFor={`${ids}-${key}`}>{key === 'weight' ? `${label} (کیلوگرم)` : `${label} (سانتی‌متر)`}</label>
                  <input id={`${ids}-${key}`} className="in" dir="ltr" inputMode="decimal" maxLength={15} readOnly={readOnly} value={draft[key]} onChange={(event) => change({ [key]: event.target.value })} />
                </div>,
              )}
              {input('technicalSpec', 'مشخصه فنی', 500)}
              {field('سازنده', lookupCombo('maker', 'makerId'))}
            </>
          ) : sub !== 'desc' ? null : (
            <>
              {input('otherSpec', 'سایر مشخصات', 500)}
              {input('extra1', 'اختیاری ۱', 200)}
              {input('extra2', 'اختیاری ۲', 200)}
              {field('شرح مشخصات', <textarea id={`${ids}-description`} className="in" rows={3} maxLength={2000} readOnly={readOnly} value={draft.description}
                onChange={(event) => change({ description: event.target.value })} />, false, `${ids}-description`)}
            </>
          )}
        </div>
        {sub === 'barcodes' ? (
          <div className="flex flex-col gap-4 p-3">
            <BarcodePatterns value={draft.stock.patterns} onChange={(patterns) => changeStock({ patterns })} readOnly={readOnly}
              patterns={lookupItems('barcode-pattern')} attributes={data.attributes} periodId={periodId} canCreate={canCreate} canEdit={canEdit}
              onStored={(next) => setLoaded({ ...loaded, lookups: next })} onReload={() => refresh(false)} onUnauthenticated={onUnauthenticated} />
            <Barcodes rows={draft.stock.barcodes} onChange={(barcodes) => changeStock({ barcodes })} readOnly={readOnly} units={data.units}
              mainUnitId={draft.unitId} subUnits={draft.stock.units} attributes={data.attributes} variants={draft.variants} />
          </div>
        ) : null}
        {sub === 'subs' ? (
          <div className="p-3">
            <Substitutes rows={draft.stock.substitutes} onChange={(substitutes) => changeStock({ substitutes })} readOnly={readOnly} items={data.items}
              goodsId={stored} onOpen={(id) => openInNewTab(id ? `${goodsRoute}/${id}` : `${goodsRoute}/new`)} onReload={() => refresh(false)}
              combos={(combinations(data.attributes, draft.variants).rows ?? []).map((row) => ({ ids: row.map((entry) => entry.id), title: row.map((entry) => entry.title).join(' / ') }))} />
          </div>
        ) : null}
        {sub === 'bom' ? (
          <div className="p-3">
            <Formulas rows={draft.stock.formulas} onChange={(formulas) => changeStock({ formulas })} readOnly={readOnly} items={data.items}
              units={data.units} goodsId={stored} onOpen={(id) => openInNewTab(id ? `${goodsRoute}/${id}` : `${goodsRoute}/new`)} onReload={() => refresh(false)} />
          </div>
        ) : null}
        {sub === 'notes' ? (
          <div className="p-3">
            <Notes rows={draft.stock.notes} onChange={(notes) => changeStock({ notes })} readOnly={readOnly} />
          </div>
        ) : null}
        {sub === 'units' ? (
          <div className="p-3">
            <SubUnits rows={draft.stock.units} onChange={(units) => changeStock({ units })} readOnly={readOnly} units={data.units} mainUnitId={draft.unitId}
              onNewUnit={() => openInNewTab('/inventory/units/new')} onReload={() => refresh(false)} />
          </div>
        ) : null}
        {sub === 'factors' ? (
          <div className="p-3">
            <ControlFactors rows={draft.stock.factors} onChange={(factors) => changeStock({ factors })} readOnly={readOnly}
              items={[...lookupItems('control-factor'), ...data.attributes.filter((option) => draft.variants.attributes.some((entry) => entry.attributeId === option.id))]}
              onNew={canCreate ? () => setDialog({ kind: 'lookup', of: 'control-factor', id: null }) : undefined} onReload={() => refresh(false)} />
          </div>
        ) : null}
      </section>
    </div>
  );

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">دورهٔ مالی بسته است و فقط خواندنی است.</div> : null}
      {!data.settingsSaved ? <Alert tone="error">برای تعریف کالا ابتدا تنظیمات کدینگ کالا را ذخیره کنید.</Alert> : null}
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
            <h1 className="text-[19px] font-bold">{draft.title || 'کالای جدید'}</h1>
            <div className="hd-meta">
              <span><bdi dir="ltr">{code ? faCode(code) : '—'}</bdi></span>
              <span>{statusLabel[status.value]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[var(--sc-mark-soft)] px-2.5 py-1 text-xs text-[var(--sc-warn)]">ذخیره‌نشده</span> : null}
          <button type="button" className="btn" onClick={() => openInNewTab(goodsTreeRoute)}>درخت کالا</button>
        </div>
        <div className="bar anchor">
          <Toolbar
            kind="form"
            label="فرمان‌های کالا"
            actions={{
              new: { run: () => openInNewTab(`${goodsRoute}/new`), disabled: stored === null || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              save: { run: () => void save('stay'), disabled: !canSave },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${goodsRoute}/new?from=${stored}`), disabled: !stored || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: () => { setErrors([]); setDialog({ kind: 'delete' }); }, disabled: !stored || !canDelete || !allowsWrites || busy, reason: stillNew ?? noWrite },
              print: { run: () => { requestPrint({ kind: 'goods', ids: null, layoutId: 'card', recordId: stored }); navigate(`${goodsRoute}/print`); }, disabled: !stored },
              reload: { run: () => (dirty ? setDialog({ kind: 'reload' }) : reload()), disabled: busy },
              back: { run: () => navigate(goodsRoute) },
              ...statusActions({
                stored: stored !== null,
                current: status.value,
                locked: !allowsWrites || busy,
                allowed: (value) => canDeactivate || value === (record?.status ?? 'active'),
                choose: (value) => {
                  setTab('main');
                  setStatus({ value, reason: value === 'active' ? '' : status.reason });
                },
              }),
            }}
          />
        </div>
      </div>
      <section className="panel min-h-[360px] min-w-0">
        <TabList<TabId>
          idBase={ids}
          label="بخش‌های کالا"
          pill
          items={([
            ['main', 'اطلاعات اصلی', 'info', false],
            ['stock', 'انبار', 'warehouse', draft.stock.warehouses.length + draft.stock.units.length > 0],
            ['tax', 'اطلاعات مالیاتی', 'ledger', Boolean(draft.taxId)],
            ['currency', 'اطلاعات ارزی', 'tag', Boolean(draft.stock.currency)],
            ['subsidiary', 'اطلاعات تفصیلی', 'note', Boolean(draft.stock.subsidiary?.code || draft.stock.subsidiary?.title)],
            ['groupings', 'گروه‌بندی‌ها', 'tags', draft.stock.groupings.length > 0],
            ['photos', 'تصاویر', 'eye', false],
            ['files', 'پیوست‌ها', 'clip', false],
            ...(stored ? [['relations', 'ارتباط‌ها', 'link', false], ['audit', 'سوابق تغییرات', 'clock', false], ['status', 'تاریخچه وضعیت', 'check', false], ['chat', 'مکالمات', 'chat', false], ['processes', 'فرآیندهای مرتبط', 'flow', false]] as const : []),
          ] as const).map(([id, label, icon, dot]) => ({ id, label, icon, dot }))}
          value={tab}
          onSelect={setTab}
        />
        <div role="tabpanel" id={`${ids}-panel`} aria-labelledby={`${ids}-tab-${tab}`} className="px-[22px] py-[18px]">
          {tab === 'audit' ? (
            <AuditTab history={history} />
          ) : tab === 'stock' ? (
            <div className="flex flex-col gap-3">
              <GoodsWarehouses rows={draft.stock.warehouses} onChange={(warehouses) => changeStock({ warehouses })} readOnly={readOnly}
                warehouses={data.warehouses} onOpen={(id) => openInNewTab(id ? `/inventory/warehouses/${id}` : '/inventory/warehouses/new')} onReload={() => refresh(false)} />
              {/* A row entered before the item stopped holding stock stays reachable, so it can be removed. */}
              {(draft.kind === 'service' || draft.isNonStock) && draft.stock.reorders.length === 0 ? null : (
                <Reorders rows={draft.stock.reorders} onChange={(reorders) => changeStock({ reorders })} readOnly={readOnly} centers={data.centers}
                  onReload={() => refresh(false)} />
              )}
              {draft.kind === 'service' || draft.isNonStock ? null : (
                <PolicySection policy={draft.stock.policy} onChange={(policy) => changeStock({ policy })} readOnly={readOnly}
                  expiry={draft.hasExpiryDate} hasCombinations={draft.variants.attributes.some((entry) => entry.values.length > 0)} />
              )}
            </div>
          ) : tab === 'photos' || tab === 'files' ? (
            !stored ? (
              <div className="empty">برای افزودن تصویر و پیوست، ابتدا کالا را ذخیره کنید.</div>
            ) : tab === 'photos' ? (
              <GoodsImages goodsId={stored} periodId={periodId} canEdit={allowsWrites && canEdit} onUnauthenticated={onUnauthenticated}
                attributes={data.attributes} variants={record?.variants ?? draft.variants} />
            ) : (
              <GoodsAttachments goodsId={stored} periodId={periodId} canEdit={allowsWrites && canEdit} onUnauthenticated={onUnauthenticated} />
            )
          ) : tab === 'relations' ? (
            record ? <Relations item={record} data={data} lookups={lookups} onOpen={openInNewTab} /> : null
          ) : tab === 'currency' ? (
            <GoodsCurrencies unsaved={JSON.stringify(draft.stock.currency) !== JSON.stringify(baseline.stock.currency)} goodsId={stored} onOpen={openInNewTab} value={draft.stock.currency} onChange={(currency) => changeStock({ currency })} readOnly={readOnly}
              items={lookupItems('currency')} attributes={data.attributes} variants={draft.variants} canSell={draft.canSell}
              stockless={draft.kind === 'service' || draft.isNonStock}
              onNew={canCreate ? () => setDialog({ kind: 'lookup', of: 'currency', id: null }) : undefined}
              onEdit={canEdit ? (id) => setDialog({ kind: 'lookup', of: 'currency', id }) : undefined}
              onReload={() => refresh(false)} />
          ) : tab === 'groupings' ? (
            <Groupings items={lookupItems('grouping') as Lookup[]} value={draft.stock.groupings} onChange={(groupings) => changeStock({ groupings })}
              readOnly={readOnly} onNew={canCreate ? () => setDialog({ kind: 'lookup', of: 'grouping', id: null }) : undefined} />
          ) : tab === 'status' && stored ? (
            <StatusHistory goodsId={stored} onUnauthenticated={onUnauthenticated} />
          ) : tab === 'chat' && stored ? (
            <Conversation goodsId={stored} periodId={periodId} readOnly={readOnly} onUnauthenticated={onUnauthenticated} />
          ) : tab === 'processes' ? (
            <p className="muted">فرآیندی به این کالا مرتبط نیست.</p>
          ) : tab === 'subsidiary' ? (
            <SubsidiaryCard value={draft.stock.subsidiary} onChange={(subsidiary) => changeStock({ subsidiary })} readOnly={readOnly} />
          ) : tab === 'tax' ? (
            <div className="flex flex-col gap-3">
            <TaxSummary taxId={draft.taxId} taxIds={data.taxIds} details={data.taxDetails} />
            <div className="fgrid">
              {field('شناسه مالیاتی', (
                <LinkCombo label="شناسه مالیاتی" items={data.taxIds} value={draft.taxId} disabled={readOnly} onChange={(taxId) => change({ taxId })}
                  onNew={() => openInNewTab('/inventory/tax-ids/new')} onEdit={(id) => openInNewTab(`/inventory/tax-ids/${id}`)} onReload={() => refresh(false)} />
              ))}
              {input('taxTitle', 'عنوان مالیاتی کالا', 300)}
              {field('زیرگروه مالیاتی', lookupCombo('tax-group', 'taxGroupId'))}
            </div>
            <CombinationTaxIds value={draft.stock.combinationTaxes} onChange={(combinationTaxes) => changeStock({ combinationTaxes })}
              readOnly={readOnly} taxId={draft.taxId} taxIds={data.taxIds} details={data.taxDetails} attributes={data.attributes}
              variants={draft.variants} onReload={() => refresh(false)} />
            </div>
          ) : (
            main
          )}
        </div>
      </section>
      <p role="status" className={message ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>{message}</p>

      {dialog?.kind === 'group' ? (
        <GroupDialog
          data={groups}
          group={groups.groups.find((entry) => entry.id === dialog.id) ?? null}
          parentId={dialog.parentId}
          periodId={periodId}
          onUnauthenticated={onUnauthenticated}
          onClose={() => setDialog(null)}
          onSaved={(next, id) => {
            setLoaded({ ...loaded, groups: next });
            if (dialog.id === null) change({ groupId: id });
            setDialog(null);
            storageChanged();
          }}
        />
      ) : null}
      {dialog?.kind === 'lookup' ? (
        <LookupDialog
          kind={dialog.of}
          item={lookups.find((entry) => entry.id === dialog.id) ?? null}
          periodId={periodId}
          onUnauthenticated={onUnauthenticated}
          onClose={() => setDialog(null)}
          onSaved={(next, id) => {
            setLoaded({ ...loaded, lookups: next });
            if (dialog.id === null) {
              if (dialog.of === 'control-factor') changeStock({ factors: [...draft.stock.factors, newFactor(draft.stock.factors, id)] });
              else if (dialog.of === 'grouping') changeStock({ groupings: [...draft.stock.groupings, id] });
              else if (dialog.of !== 'currency') change({ [({ nature: 'natureId', 'tax-group': 'taxGroupId', 'value-class': 'valueClassId', maker: 'makerId' } as const)[dialog.of]]: id });
            }
            setDialog(null);
          }}
        />
      ) : null}
      <ConfirmDialog open={dialog?.kind === 'first'} title="اولین کالای این گروه"
        description={dialog?.kind === 'first' ? `با ثبت این کالا، گروه «${dialog.title}» دیگر زیرگروه نمی‌گیرد. ادامه می‌دهید؟` : ''}
        confirmLabel="ثبت کالا" onCancel={() => setDialog(null)}
        onConfirm={() => { if (dialog?.kind === 'first') { setDialog(null); void save(dialog.after, true); } }} />
      <ConfirmDialog open={dialog?.kind === 'reload'} tone="danger" title="بارگذاری مجدد" description="تغییرات ذخیره‌نشدهٔ این تب از بین می‌رود." confirmLabel="بارگذاری مجدد" cancelLabel="انصراف" onConfirm={reload} onCancel={() => setDialog(null)} />
      <ConfirmDialog open={dialog?.kind === 'delete'} tone="danger" title={`حذف کالای «${record?.title ?? ''}»`} description="این کار برگشت ندارد." confirmLabel="حذف" busy={busy} onConfirm={remove} onCancel={() => setDialog(null)}>
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
