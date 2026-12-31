import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { statusLabel } from '../storage/api';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { fa } from '../storage/formModel';
import { fold } from '../storage/listModel';
import { faCode } from '../taxid/text';
import {
  changeGroupStatus,
  deleteGroup,
  goodsErrors,
  goodsRoute,
  groupChain,
  loadGoods,
  loadGroups,
  type Goods,
  type GoodsData,
  type GoodsGroup,
  type GroupData,
} from './api';
import { GroupDialog } from './dialogs';
import '../storage/storage.css';

export type GoodsTreePageProps = {
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type Dialog = { kind: 'group'; parentId: string | null; id: string | null } | { kind: 'delete'; group: GoodsGroup };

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
  const [data, setData] = useState<{ goods: GoodsData; groups: GroupData } | null>(null);
  const [error, setError] = useState('');
  const [attempt, setAttempt] = useState(0);
  const [search, setSearch] = useState('');
  const [closed, setClosed] = useState<ReadonlySet<string>>(new Set());
  const [picked, setPicked] = useState<string | null>(null);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [busy, setBusy] = useState(false);
  const root = useRef<HTMLDivElement>(null);

  useStorageChanges(useCallback(() => setAttempt((value) => value + 1), []));
  useEffect(() => {
    const controller = new AbortController();
    setError('');
    Promise.all([loadGoods(controller.signal), loadGroups(controller.signal)]).then(
      ([goods, groups]) => !controller.signal.aborted && setData({ goods, groups }),
      (failure: unknown) => {
        if (controller.signal.aborted || (failure instanceof UnauthenticatedError && onUnauthenticated(failure))) return;
        setError(goodsErrors(failure, false)[0] ?? '');
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  if (error && !data) return <ErrorState message={error} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!data) return <LoadingState label="در حال دریافت درخت کالا…" />;

  const { goods, groups } = data;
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
  };
  /** Groups above `depth` are open; 1 shows the roots only. */
  const openTo = (depth: number) => setClosed(new Set(groups.groups.filter((group) => group.level >= depth).map((group) => group.id)));
  const newItem = (groupId: string) => openInNewTab(`${goodsRoute}/new?group=${groupId}`);
  const openItem = (id: string) => openInNewTab(`${goodsRoute}/${id}`);

  const write = async (action: () => Promise<GroupData>) => {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      const next = await action();
      setData({ goods, groups: next });
      setDialog(null);
      storageChanged();
    } catch (failure) {
      if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, true)[0] ?? '');
    } finally {
      setBusy(false);
    }
  };

  const act = (label: string, mark: string, run: () => void) => (
    <button type="button" className="ib" aria-label={label} title={label} disabled={busy}
      onClick={(event) => { event.stopPropagation(); run(); }}>
      {mark}
    </button>
  );
  const rowProps = (id: string, level: number, run: () => void, canRun = true) => ({
    tabIndex: 0,
    'aria-level': level,
    'aria-selected': picked === id,
    title: canRun ? 'برای ویرایش دوبار کلیک کنید' : undefined,
    onClick: () => setPicked(id),
    onDoubleClick: () => { if (canRun) run(); },
  });

  const rows: ReactNode[] = [];
  const itemRow = (item: Goods, level: number) => (
    <tr key={item.id} {...rowProps(item.id, level + 1, () => openItem(item.id))} className={item.status === 'inactive' ? 'off' : undefined}
      onKeyDown={(event) => { if (event.key === 'Enter' && event.target === event.currentTarget) openItem(item.id); }}>
      <td><span className={`att-indent att-l${Math.min(level, 10)}`}><span className="att-gap" />{item.title}</span></td>
      <td><bdi dir="ltr">{faCode(item.code)}</bdi></td>
      <td>{item.kind === 'service' ? 'خدمت' : 'کالا'}</td>
      <td>{statusLabel[item.status]}</td>
      <td />
    </tr>
  );
  const walk = (group: GoodsGroup) => {
    if (needle && !seen(group)) return;
    const kids = childGroups(group.id);
    const items = itemsOf(group.id);
    const open = needle !== '' || !closed.has(group.id);
    // The server numbers the levels from zero: a root sits in the first coding layer.
    const layer = groups.layers[group.level]?.title ?? '';
    const edit = () => setDialog({ kind: 'group', parentId: group.parentId, id: group.id });
    const canGrow = !group.isLastLayer && items.length === 0 && group.level + 1 < groups.layers.length;
    const takesItems = kids.length === 0 && groupChain(groups.groups, group.id).every((entry) => entry.isActive);
    rows.push(
      <tr key={group.id} {...rowProps(group.id, group.level + 1, edit, canEdit && writes)} aria-expanded={kids.length || items.length ? open : undefined}
        className={group.isActive ? undefined : 'off'}
        onKeyDown={(event) => {
          if (event.target !== event.currentTarget) return;
          if (event.key === 'Enter' && canEdit && writes) edit();
          // Right to left: the left arrow opens.
          if ((event.key === 'ArrowLeft' && !open) || (event.key === 'ArrowRight' && open)) toggle(group.id);
        }}>
        <td>
          <span className={`att-indent att-l${Math.min(group.level, 10)}`}>
            {kids.length || items.length
              ? act(`${open ? 'بستن' : 'بازکردن'} ${group.title}`, open ? '−' : '+', () => toggle(group.id))
              : <span className="att-gap" />}
            <strong>{group.title}</strong>
            <span className="n">{fa(kids.length || items.length)}</span>
          </span>
        </td>
        <td><bdi dir="ltr">{faCode(groupChain(groups.groups, group.id).map((entry) => entry.code).join(groups.separator))}</bdi></td>
        <td>{layer}</td>
        <td>{group.isActive ? 'فعال' : 'غیرفعال'}</td>
        <td>
          {writes && canCreate && canGrow ? act(`زیرگروه جدید ${group.title}`, '＋', () => setDialog({ kind: 'group', parentId: group.id, id: null })) : null}
          {canCreate && goods.allowsWrites && takesItems ? act(`کالای جدید در ${group.title}`, '＋کالا', () => newItem(group.id)) : null}
          {writes && canEdit ? act(`ویرایش ${group.title}`, '✎', edit) : null}
          {writes && canDeactivate
            ? act(`${group.isActive ? 'غیرفعال' : 'فعال'} کردن ${group.title}`, group.isActive ? '⏸' : '▶',
                () => void write(() => changeGroupStatus(group.id, periodId, group.rowVersion, !group.isActive)))
            : null}
          {writes && canDelete && kids.length === 0 && items.length === 0 ? act(`حذف ${group.title}`, '✕', () => { setError(''); setDialog({ kind: 'delete', group }); }) : null}
        </td>
      </tr>,
    );
    if (!open) return;
    kids.forEach(walk);
    items.filter((item) => hit(item.title, item.code, item.latinTitle)).forEach((item) => rows.push(itemRow(item, group.level + 1)));
  };
  childGroups(null).forEach(walk);

  return (
    <div className="sc ls" ref={root}>
      {error && dialog === null ? <Alert tone="error">{error}</Alert> : null}
      <div className="panel">
        <div className="hd">
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="page-title">درخت کالا</h1>
            <span className="crumb">انبار ‹ اطلاعات پایه ‹ کالا و خدمات</span>
          </div>
          <div className="grow" />
          <input className="in" aria-label="جستجو در درخت" placeholder="جستجوی نام یا کد" value={search} onChange={(event) => setSearch(event.target.value)} />
          <div role="group" aria-label="نمایش تا لایه" className="seg">
            {groups.layers.map((layer, index) => (
              <button key={index} type="button" title={layer.title} aria-label={`نمایش تا ${layer.title}`} onClick={() => openTo(index + 1)}>
                {fa(index + 1)}
              </button>
            ))}
            <button type="button" onClick={() => setClosed(new Set())}>همه</button>
          </div>
          {writes && canCreate ? (
            <button type="button" className="btn pri" onClick={() => setDialog({ kind: 'group', parentId: null, id: null })}>
              {groups.layers[0]?.title ?? 'گروه'} جدید
            </button>
          ) : null}
          <button type="button" className="btn" onClick={() => openInNewTab(goodsRoute)}>فهرست کالا</button>
        </div>
        {!groups.settingsSaved ? <div className="empty">برای تعریف درخت ابتدا تنظیمات کدینگ کالا را ذخیره کنید.</div> : null}
        <div className="table-scroll">
          <table className="att-tree" role="treegrid" aria-label="درخت کالا">
            <thead>
              <tr>
                <th>عنوان</th>
                <th>کد</th>
                <th>لایه</th>
                <th>وضعیت</th>
                <th aria-label="عملیات" />
              </tr>
            </thead>
            <tbody>{rows}</tbody>
          </table>
          {rows.length === 0 ? <div className="empty">{groups.groups.length === 0 ? 'هنوز گروهی تعریف نشده است.' : 'موردی پیدا نشد.'}</div> : null}
        </div>
      </div>
      {dialog?.kind === 'group' ? (
        <GroupDialog
          data={groups}
          group={groups.groups.find((entry) => entry.id === dialog.id) ?? null}
          parentId={dialog.parentId}
          periodId={periodId}
          onUnauthenticated={onUnauthenticated}
          onClose={() => setDialog(null)}
          onSaved={(next) => {
            setData({ goods, groups: next });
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
