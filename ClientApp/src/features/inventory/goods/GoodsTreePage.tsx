import { useCallback, useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useLocation, useNavigate } from '@/lib/router';
import { statusLabel } from '../storage/api';
import { goodsMenuExtras } from './itemMenu';
import { SaleStopDialog } from './saleStopDialog';
import { ContextMenu, menuPoint, type MenuItem, type MenuPoint } from '../storage/ContextMenu';
import { Icon, type IconName } from '../storage/icons';
import { downloadCsv, fold, toCsv } from '../storage/listModel';
import { requestPrint } from '../../print/printModel';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { fa } from '../storage/formModel';
import { faCode } from '../taxid/text';
import {
  changeGroupStatus,
  deleteGroup,
  goodsErrors,
  goodsRoute,
  groupChain,
  loadGoods,
  loadGroups,
  loadLookups,
  saveGroup,
  type Goods,
  type GoodsData,
  type GoodsGroup,
  type GroupData,
  type Lookup,
} from './api';
import { BulkGroupsDialog, GroupDialog } from './dialogs';
import { gapBranches, gapText } from './gaps';
import { LinkCombo } from './LinkCombo';
import '../storage/storage.css';

export type GoodsTreePageProps = {
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type Dialog =
  | { kind: 'group'; parentId: string | null; id: string | null }
  | { kind: 'bulk'; parentId: string }
  | { kind: 'gaps' }
  | { kind: 'info' | 'delete'; group: GoodsGroup };

/** The entries under each key, in their order. */
function indexBy<K, T>(list: readonly T[], key: (entry: T) => K): ReadonlyMap<K, T[]> {
  const index = new Map<K, T[]>();
  for (const entry of list) {
    const found = index.get(key(entry));
    if (found) found.push(entry);
    else index.set(key(entry), [entry]);
  }
  return index;
}

/** The goods coding tree: groups are defined layer by layer and items sit under the last layer. */
export function GoodsTreePage({ canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: GoodsTreePageProps) {
  const openInNewTab = useOpenInNewTab();
  const navigate = useNavigate();
  const [menu, setMenu] = useState<{ id: string; at: MenuPoint } | null>(null);
  const [notice, setNotice] = useState('');
  const [data, setData] = useState<{ goods: GoodsData; groups: GroupData; lookups: readonly Lookup[] } | null>(null);
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);
  const [search, setSearch] = useState('');
  const [closed, setClosed] = useState<ReadonlySet<string>>(new Set());
  const [picked, setPicked] = useState<string | null>(null);
  /** The layer the tree was last opened to; empty after a single branch was opened or closed by hand. */
  const [depth, setDepth] = useState('all');
  /** The goods list opens the tree with `?gaps=1` to finish the branches. */
  const askedGaps = new URLSearchParams(useLocation().search).get('gaps') === '1';
  const [dialog, setDialog] = useState<Dialog | null>(askedGaps ? { kind: 'gaps' } : null);
  const [busy, setBusy] = useState(false);
  const [stopping, setStopping] = useState<string | null>(null);
  const root = useRef<HTMLDivElement>(null);

  useStorageChanges(useCallback(() => setAttempt((value) => value + 1), []));
  useEffect(() => {
    const controller = new AbortController();
    setError('');
    Promise.all([loadGoods(controller.signal), loadGroups(controller.signal), loadLookups(controller.signal)]).then(
      ([goods, groups, lookups]) => !controller.signal.aborted && setData({ goods, groups, lookups }),
      (failure: unknown) => {
        if (controller.signal.aborted || (failure instanceof UnauthenticatedError && onUnauthenticated(failure))) return;
        setError(goodsErrors(failure, false)[0] ?? '');
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  if (error && !data) return <ErrorState message={error} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!data) return <LoadingState label="در حال دریافت درخت کالا…" />;

  const { goods, groups, lookups } = data;
  const periodId = groups.periodId;
  const writes = groups.allowsWrites && groups.settingsSaved;
  const needle = fold(search);
  const byParent = indexBy(groups.groups, (group) => group.parentId);
  const byGroup = indexBy(goods.items, (item) => item.groupId);
  const childGroups = (parentId: string | null) => byParent.get(parentId) ?? [];
  const itemsOf = (groupId: string) => byGroup.get(groupId) ?? [];
  const hit = (...texts: string[]) => !needle || texts.some((text) => fold(text).includes(needle));
  /** A group is shown when it, or anything under it, matches. */
  const seen = (group: GoodsGroup): boolean =>
    hit(group.title, group.code, group.latinTitle) ||
    itemsOf(group.id).some((item) => hit(item.title, item.code, item.latinTitle)) ||
    childGroups(group.id).some(seen);

  const toggle = (id: string) => {
    const next = new Set(closed);
    if (!next.delete(id)) next.add(id);
    setClosed(next);
    setDepth('');
  };
  /** Groups above `depth` are open; 1 shows the roots only. */
  const openTo = (level: number) => {
    setClosed(new Set(groups.groups.filter((group) => group.level >= level).map((group) => group.id)));
    setDepth(String(level));
  };
  const openAll = () => {
    setClosed(new Set());
    setDepth('all');
  };
  const newItem = (groupId: string) => openInNewTab(`${goodsRoute}/new?group=${groupId}`);
  const openItem = (id: string) => openInNewTab(`${goodsRoute}/${id}`);

  const write = async (action: () => Promise<GroupData>, keepDialog = false) => {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      const next = await action();
      setData({ goods, groups: next, lookups });
      if (!keepDialog) setDialog(null);
      storageChanged();
    } catch (failure) {
      if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, true)[0] ?? '');
    } finally {
      setBusy(false);
    }
  };

  const copyText = (text: string) => {
    const refused = () => setNotice('مرورگر اجازهٔ رونوشت نداد.');
    if (!navigator.clipboard) return refused();
    navigator.clipboard.writeText(text).then(() => setNotice('رونوشت شد.'), refused);
  };
  const fullCode = (group: GoodsGroup) => groupChain(groups.groups, group.id).map((entry) => entry.code).join(groups.separator);
  /** The group and everything under it. */
  const branch = (id: string): string[] => [id, ...childGroups(id).flatMap((child) => branch(child.id))];
  const branchItems = (id: string) => branch(id).flatMap(itemsOf);
  const printItems = (items: readonly Goods[], layoutId: string | null, recordId: string | null) => {
    requestPrint({ kind: 'goods', ids: items.map((item) => item.id), layoutId, recordId });
    navigate(`${goodsRoute}/print`);
  };
  const exportBranch = (group: GoodsGroup) => {
    const items = branchItems(group.id);
    if (items.length === 0) return setNotice('در این شاخه کالایی برای خروجی نیست.');
    downloadCsv('goods-branch.csv', toCsv(['کد', 'عنوان', 'کالا / خدمت', 'وضعیت'],
      items.map((item) => [item.code, item.title, item.kind === 'service' ? 'خدمت' : 'کالا', statusLabel[item.status]])));
    setNotice(`${fa(items.length)} کالا در فایل CSV (قابل بازکردن در Excel) ذخیره شد.`);
  };
  const toggleBranch = (id: string, open: boolean) => {
    const next = new Set(closed);
    for (const entry of branch(id)) {
      if (open) next.delete(entry);
      else next.add(entry);
    }
    setClosed(next);
    setDepth('');
  };
  const what = (group: GoodsGroup) => {
    const kids = childGroups(group.id);
    const items = itemsOf(group.id);
    return {
      edit: writes && canEdit,
      grow: writes && canCreate && !group.isLastLayer && items.length === 0 && group.level + 1 < groups.layers.length,
      item: canCreate && goods.allowsWrites && kids.length === 0 && groupChain(groups.groups, group.id).every((entry) => entry.isActive),
      status: writes && canDeactivate,
      remove: writes && canDelete && kids.length === 0 && items.length === 0,
      parent: kids.length > 0 || items.length > 0,
    };
  };
  const gaps = gapBranches(groups.groups, goods.items, groups.layers.length);
  const gapOf = new Map(gaps.map((entry) => [entry.group.id, entry.gap]));
  const makeLast = (group: GoodsGroup) => void write(() => saveGroup(group.id, periodId, group.rowVersion, group.parentId,
    { code: group.code, title: group.title, latinTitle: group.latinTitle, isLastLayer: true }, group.id), true);
  const unitTitle = (id: string) => goods.units.find((unit) => unit.id === id)?.title ?? '';
  const natureTitle = (id: string) => lookups.find((entry) => entry.id === id)?.title ?? '';
  /** The whole tree in the approved print window: the items in tree order, each under the path of its group. */
  const printTree = () => {
    const ids: string[] = [];
    const paths: Record<string, string> = {};
    const visit = (group: GoodsGroup, above: string) => {
      const path = above ? `${above} ‹ ${group.title}` : group.title;
      childGroups(group.id).forEach((child) => visit(child, path));
      for (const item of itemsOf(group.id)) {
        ids.push(item.id);
        paths[item.id] = path;
      }
    };
    childGroups(null).forEach((group) => visit(group, ''));
    if (ids.length === 0) return setNotice('هنوز کالایی برای چاپ نیست.');
    requestPrint({ kind: 'goods', ids, layoutId: null, recordId: null, groups: paths });
    navigate(`${goodsRoute}/print`);
  };
  const askDelete = (group: GoodsGroup) => {
    setError('');
    setDialog({ kind: 'delete', group });
  };
  const flip = (group: GoodsGroup) => void write(() => changeGroupStatus(group.id, periodId, group.rowVersion, !group.isActive));
  const groupItems = (group: GoodsGroup): MenuItem[] => {
    const may = what(group);
    const edit = () => setDialog({ kind: 'group', parentId: group.parentId, id: group.id });
    const list: (MenuItem | false)[] = [
      may.edit && { label: 'ویرایش', icon: 'edit', run: edit },
      may.grow && { label: 'زیرگروه جدید', icon: 'plus', run: () => setDialog({ kind: 'group', parentId: group.id, id: null }) },
      may.grow && { label: 'ساخت گروهی زیرگروه‌ها', icon: 'rows', run: () => setDialog({ kind: 'bulk', parentId: group.id }) },
      may.item && { label: 'کالای جدید', icon: 'new', run: () => newItem(group.id) },
      may.parent && { label: 'بازکردن کل شاخه', icon: 'chev', run: () => toggleBranch(group.id, true) },
      may.parent && { label: 'بستن کل شاخه', icon: 'rows', run: () => toggleBranch(group.id, false) },
      // A group with subgroups cannot take items, and one with items cannot take subgroups.
      may.edit && !may.parent && group.level < groups.layers.length && {
        label: group.isLastLayer ? 'برداشتن «لایهٔ آخر»' : 'این لایهٔ آخر است',
        icon: 'flow',
        run: () => void write(() => saveGroup(group.id, periodId, group.rowVersion, group.parentId,
          { code: group.code, title: group.title, latinTitle: group.latinTitle, isLastLayer: !group.isLastLayer }, group.id)),
      },
      { label: 'اطلاعات شاخه', icon: 'help', run: () => setDialog({ kind: 'info', group }) },
      { label: 'رونوشت کد', icon: 'clip', run: () => copyText(fullCode(group)) },
      { label: 'نمایش کالاهای شاخه در فهرست', icon: 'rows', run: () => openInNewTab(`${goodsRoute}?group=${group.id}`) },
      {
        label: 'چاپ کالاهای شاخه', icon: 'print',
        run: () => (branchItems(group.id).length ? printItems(branchItems(group.id), null, null) : setNotice('در این شاخه کالایی برای چاپ نیست.')),
      },
      { label: 'خروجی Excel شاخه', icon: 'export', run: () => exportBranch(group) },
      may.status && { label: group.isActive ? 'غیرفعال کردن' : 'فعال کردن', icon: group.isActive ? 'pause' : 'check', run: () => flip(group) },
      may.remove && { label: 'حذف', icon: 'trash', run: () => askDelete(group), danger: true },
    ];
    return list.filter((entry): entry is MenuItem => entry !== false);
  };
  const itemItems = (item: Goods): MenuItem[] => {
    const list: (MenuItem | false)[] = [
      { label: canEdit && goods.allowsWrites ? 'ویرایش' : 'مشاهده', icon: 'edit', run: () => openItem(item.id) },
      canCreate && goods.allowsWrites && { label: 'کالای جدید در همین گروه', icon: 'new', run: () => newItem(item.groupId) },
      canCreate && goods.allowsWrites && { label: 'کپی', icon: 'copy', run: () => openInNewTab(`${goodsRoute}/new?from=${item.id}`) },
      { label: 'رونوشت کد و عنوان', icon: 'clip', run: () => copyText(`${item.code}\t${item.title}`) },
      { label: 'چاپ شناسنامه', icon: 'print', run: () => printItems([item], 'card', item.id) },
      ...goodsMenuExtras(item, (tab) => openInNewTab(`${goodsRoute}/${item.id}?tab=${tab}`),
        canDeactivate && goods.allowsWrites ? () => setStopping(item.id) : null),
    ];
    return list.filter((entry): entry is MenuItem => entry !== false);
  };

  const act = (label: string, icon: IconName, run: () => void) => (
    <button type="button" className="ib" aria-label={label} title={label} disabled={busy}
      onClick={(event) => { event.stopPropagation(); run(); }}>
      <Icon name={icon} size={16} />
    </button>
  );
  const rowProps = (id: string, level: number, run: () => void, canRun = true) => ({
    tabIndex: 0,
    'aria-level': level,
    'aria-selected': picked === id,
    title: canRun ? 'برای ویرایش دوبار کلیک کنید' : undefined,
    onClick: () => setPicked(id),
    onDoubleClick: () => { if (canRun) run(); },
    onContextMenu: (event: MouseEvent<HTMLTableRowElement>) => {
      event.preventDefault();
      setPicked(id);
      setMenu({ id, at: menuPoint(event) });
    },
  });

  // Touch and keyboard users reach the right-click menu through this button.
  const more = (id: string, title: string) => (
    <button type="button" className="ib" aria-haspopup="menu" aria-label={`عملیات بیشتر ${title}`} title="عملیات بیشتر"
      onClick={(event) => { event.stopPropagation(); setPicked(id); setMenu({ id, at: menuPoint(event) }); }}>
      <Icon name="more" size={16} />
    </button>
  );

  const rows: ReactNode[] = [];
  /** The connector lines before a row: one column for each ancestor under the root, then the elbow of the row itself. */
  const guides = (rails: readonly boolean[]) =>
    rails.map((more, at) => (
      <i key={at} aria-hidden="true" className={at < rails.length - 1 ? (more ? 'guide v' : 'guide') : more ? 'guide el' : 'guide el end'} />
    ));
  /** `rails` says, for every level under the root, whether that branch has another row further down. */
  const itemRow = (item: Goods, level: number, rails: readonly boolean[]) => (
    <tr key={item.id} {...rowProps(item.id, level + 1, () => openItem(item.id))} className={item.status === 'inactive' ? 'off' : undefined}
      onKeyDown={(event) => { if (event.key === 'Enter' && event.target === event.currentTarget) openItem(item.id); }}>
      <td><span className="att-indent">{guides(rails)}<span className="att-gap" /><Icon name="tag" size={15} />{item.title}</span></td>
      <td><bdi dir="ltr">{faCode(item.code)}</bdi></td>
      <td>{item.kind === 'service' ? 'خدمت' : 'کالا'}</td>
      <td>{unitTitle(item.unitId)}</td>
      <td>{natureTitle(item.natureId)}</td>
      <td>{statusLabel[item.status]}</td>
      <td>{more(item.id, item.title)}</td>
    </tr>
  );
  const walk = (group: GoodsGroup, rails: readonly boolean[]) => {
    if (needle && !seen(group)) return;
    const kids = childGroups(group.id);
    const items = itemsOf(group.id);
    const open = needle !== '' || !closed.has(group.id);
    // The server numbers the levels from zero: a root sits in the first coding layer.
    const layer = groups.layers[group.level]?.title ?? '';
    const edit = () => setDialog({ kind: 'group', parentId: group.parentId, id: group.id });
    const may = what(group);
    rows.push(
      <tr key={group.id} {...rowProps(group.id, group.level + 1, edit, canEdit && writes)} aria-expanded={kids.length || items.length ? open : undefined}
        className={`lay${group.level % 5}${group.isActive ? '' : ' off'}`}
        onKeyDown={(event) => {
          if (event.target !== event.currentTarget) return;
          if (event.key === 'Enter' && canEdit && writes) edit();
          // Right to left: the left arrow opens.
          if ((event.key === 'ArrowLeft' && !open) || (event.key === 'ArrowRight' && open)) toggle(group.id);
        }}>
        <td>
          <span className="att-indent">
            {guides(rails)}
            {kids.length || items.length
              ? (
                <button type="button" className="ib" aria-label={`${open ? 'بستن' : 'بازکردن'} ${group.title}`}
                  onClick={(event) => { event.stopPropagation(); toggle(group.id); }}>
                  {open ? '−' : '+'}
                </button>
              )
              : <span className="att-gap" />}
            <span className="lay-icon"><Icon name={group.isLastLayer ? 'box' : 'folder'} size={17} /></span>
            <strong>{group.title}</strong>
            <span className="n" title={kids.length ? 'تعداد زیرگروه' : 'تعداد کالا'}>{fa(kids.length || items.length)}</span>
            {gapOf.has(group.id) ? <span className="gap-tag" title={gapText[gapOf.get(group.id)!]}>ناتمام</span> : null}
          </span>
        </td>
        <td><bdi dir="ltr">{faCode(groupChain(groups.groups, group.id).map((entry) => entry.code).join(groups.separator))}</bdi></td>
        <td><span className="lay-chip">{layer}</span></td>
        <td />
        <td />
        <td>{group.isActive ? 'فعال' : 'غیرفعال'}</td>
        <td>
          {may.grow ? act(`زیرگروه جدید ${group.title}`, 'plus', () => setDialog({ kind: 'group', parentId: group.id, id: null })) : null}
          {may.item ? act(`کالای جدید در ${group.title}`, 'new', () => newItem(group.id)) : null}
          {may.edit ? act(`ویرایش ${group.title}`, 'edit', edit) : null}
          {may.status ? act(`${group.isActive ? 'غیرفعال' : 'فعال'} کردن ${group.title}`, group.isActive ? 'pause' : 'check', () => flip(group)) : null}
          {may.remove ? act(`حذف ${group.title}`, 'trash', () => askDelete(group)) : null}
          {more(group.id, group.title)}
        </td>
      </tr>,
    );
    if (!open) return;
    const shownKids = needle ? kids.filter(seen) : kids;
    const shownItems = items.filter((item) => hit(item.title, item.code, item.latinTitle));
    const total = shownKids.length + shownItems.length;
    shownKids.forEach((child, at) => walk(child, [...rails, at < total - 1]));
    shownItems.forEach((item, at) => rows.push(itemRow(item, group.level + 1, [...rails, shownKids.length + at < total - 1])));
  };
  childGroups(null).forEach((group) => walk(group, []));

  return (
    <div className="sc ls" ref={root}>
      {error && dialog === null ? <Alert tone="error">{error}</Alert> : null}
      <p role="status" className={notice ? 'font-semibold' : 'sr-only'}>{notice}</p>
      <div className="panel">
        <div className="hd">
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="page-title">درخت کالا</h1>
            <span className="crumb">انبار ‹ اطلاعات پایه ‹ کالا و خدمات · {fa(groups.groups.length)} گروه · {fa(goods.items.length)} کالا</span>
          </div>
          <div className="grow" />
          <input className="in" aria-label="جستجو در درخت" placeholder="جستجوی نام یا کد" value={search} onChange={(event) => setSearch(event.target.value)} />
          <LinkCombo label="نمایش تا" noClear value={depth}
            items={[{ id: 'all', title: 'همهٔ لایه‌ها و کالاها' }, ...groups.layers.map((layer, index) => ({ id: String(index + 1), title: layer.title }))]}
            onChange={(value) => (value === 'all' ? openAll() : openTo(Number(value)))} />
          <div role="group" aria-label="نمایش تا لایه" className="seg">
            {groups.layers.map((layer, index) => (
              <button key={index} type="button" title={layer.title} aria-label={`نمایش تا ${layer.title}`} onClick={() => openTo(index + 1)}>
                {fa(index + 1)}
              </button>
            ))}
            <button type="button" onClick={openAll}>همه</button>
          </div>
          {gaps.length ? (
            <button type="button" className="btn" onClick={() => { setError(''); setDialog({ kind: 'gaps' }); }}>شاخه‌های ناتمام ({fa(gaps.length)})</button>
          ) : null}
          {writes && canCreate ? (
            <button type="button" className="btn pri" onClick={() => setDialog({ kind: 'group', parentId: null, id: null })}>
              {groups.layers[0]?.title ?? 'گروه'} جدید
            </button>
          ) : null}
          <button type="button" className="btn" onClick={() => openInNewTab(goodsRoute)}>فهرست کالا</button>
          <button type="button" className="btn" onClick={printTree}><Icon name="print" size={16} />چاپ درختی</button>
        </div>
        {!groups.settingsSaved ? <div className="empty">برای تعریف درخت ابتدا تنظیمات کدینگ کالا را ذخیره کنید.</div> : null}
        <div className="table-scroll">
          <table className="att-tree att-stack" role="treegrid" aria-label="درخت کالا">
            <thead>
              <tr>
                <th>عنوان</th>
                <th>کد</th>
                <th>لایه</th>
                <th>واحد</th>
                <th>ماهیت</th>
                <th>وضعیت</th>
                <th aria-label="عملیات" />
              </tr>
            </thead>
            <tbody>{rows}</tbody>
          </table>
          {rows.length === 0 ? <div className="empty">{groups.groups.length === 0 ? 'هنوز گروهی تعریف نشده است.' : 'موردی پیدا نشد.'}</div> : null}
        </div>
      </div>
      {(() => {
        if (!menu) return null;
        const group = groups.groups.find((entry) => entry.id === menu.id);
        const item = group ? undefined : goods.items.find((entry) => entry.id === menu.id);
        if (!group && !item) return null;
        return (
          <ContextMenu key={`${menu.id}:${menu.at.x}:${menu.at.y}`} at={menu.at} title={(group ?? item)!.title}
            code={faCode(group ? fullCode(group) : item!.code)} items={group ? groupItems(group) : itemItems(item!)} onClose={() => setMenu(null)} />
        );
      })()}
      {stopping ? <SaleStopDialog goodsIds={[stopping]} onClose={() => setStopping(null)} onUnauthenticated={onUnauthenticated} /> : null}
      {dialog?.kind === 'bulk' ? (
        <BulkGroupsDialog
          data={groups}
          parentId={dialog.parentId}
          periodId={periodId}
          onUnauthenticated={onUnauthenticated}
          onClose={() => {
            setDialog(null);
            storageChanged();
          }}
          onSaved={(next) => setData({ goods, groups: next, lookups })}
        />
      ) : null}
      <ConfirmDialog open={dialog?.kind === 'gaps'} title="شاخه‌های ناتمام درخت کالا" confirmLabel="بستن"
        onCancel={() => setDialog(null)} onConfirm={() => setDialog(null)}>
        <p>{gaps.length ? `از این ${fa(gaps.length)} شاخه هنوز چیزی به فرم‌های ورود اطلاعات نمی‌رسد.` : 'همهٔ شاخه‌های فعال کالا دارند.'}</p>
        {error ? <Alert tone="error">{error}</Alert> : null}
        <ul className="gap-list">
          {gaps.map(({ group, gap }) => {
            const may = what(group);
            const next = groups.layers[group.level]?.title;
            return (
              <li key={group.id}>
                <span>
                  <b>{group.title}</b>
                  <small>{groupChain(groups.groups, group.id).map((entry) => entry.title).join(' ‹ ')} · <bdi dir="ltr">{faCode(fullCode(group))}</bdi> · {gapText[gap]}</small>
                </span>
                {gap === 'nolast' && may.edit ? <button type="button" className="btn" disabled={busy} onClick={() => makeLast(group)}>لایهٔ آخر شود</button> : null}
                {gap === 'nogood' && may.item ? <button type="button" className="btn" onClick={() => newItem(group.id)}>تعریف کالا</button> : null}
                {may.grow && next ? <button type="button" className="btn" onClick={() => setDialog({ kind: 'group', parentId: group.id, id: null })}>تعریف {next}</button> : null}
              </li>
            );
          })}
        </ul>
      </ConfirmDialog>
      <ConfirmDialog open={dialog?.kind === 'info'} title={dialog?.kind === 'info' ? `اطلاعات «${dialog.group.title}»` : ''}
        confirmLabel="بستن" onCancel={() => setDialog(null)} onConfirm={() => setDialog(null)}>
        {dialog?.kind === 'info' ? (
          <dl className="branch-info">
            <dt>مسیر</dt><dd>{groupChain(groups.groups, dialog.group.id).map((entry) => entry.title).join(' ‹ ')}</dd>
            <dt>کد</dt><dd><bdi dir="ltr">{faCode(fullCode(dialog.group))}</bdi></dd>
            <dt>لایه</dt><dd>{groups.layers[dialog.group.level - 1]?.title}</dd>
            <dt>زیرگروه‌ها</dt><dd>{fa(branch(dialog.group.id).length - 1)}</dd>
            <dt>کالاهای شاخه</dt><dd>{fa(branchItems(dialog.group.id).length)}</dd>
          </dl>
        ) : null}
      </ConfirmDialog>
      {dialog?.kind === 'group' ? (
        <GroupDialog
          data={groups}
          group={groups.groups.find((entry) => entry.id === dialog.id) ?? null}
          parentId={dialog.parentId}
          periodId={periodId}
          onUnauthenticated={onUnauthenticated}
          onClose={() => setDialog(null)}
          onSaved={(next) => {
            setData({ goods, groups: next, lookups });
            setDialog(null);
            storageChanged();
          }}
        />
      ) : null}
      <ConfirmDialog open={dialog?.kind === 'delete'} tone="danger" title={dialog?.kind === 'delete' ? `حذف «${dialog.group.title}»` : ''}
        description="این کار برگشت ندارد." confirmLabel="حذف" busy={busy} onCancel={() => setDialog(null)}
        onConfirm={() => { if (dialog?.kind === 'delete') void write(() => deleteGroup(dialog.group.id, periodId, dialog.group.rowVersion)); }}>
        {error ? <Alert tone="error">{error}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
