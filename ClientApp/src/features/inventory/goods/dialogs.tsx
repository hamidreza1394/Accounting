import { useId, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { newUploadId } from '../storage/api';
import { fa } from '../storage/formModel';
import { latinNumber } from '../taxid/api';
import { goodsErrors, groupPathText, loadGroups, loadLookups, saveGroup, saveLookup, type GoodsGroup, type GroupData, type GroupDraft, type Lookup, type LookupKind } from './api';

export const lookupNames: Record<LookupKind, string> = {
  nature: 'ماهیت کالا',
  'tax-group': 'زیرگروه مالیاتی',
  'value-class': 'نوع ارزش',
  maker: 'سازنده',
  'control-factor': 'عامل کنترل موجودی',
  'barcode-pattern': 'الگوی بارکد',
  currency: 'ارز',
  grouping: 'گروه‌بندی',
};

type Common = { periodId: string; onClose: () => void; onUnauthenticated: (error: unknown) => boolean };

/** One write of a small dialog: the dialog stays open and shows what the server refused. */
function useWrite(onUnauthenticated: (error: unknown) => boolean) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const run = async (write: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      await write();
    } catch (failure) {
      if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, true).join(' '));
    } finally {
      setBusy(false);
    }
  };
  return { busy, error, run };
}

export function LookupDialog({
  kind,
  item,
  periodId,
  onSaved,
  onClose,
  onUnauthenticated,
}: Common & { kind: LookupKind; item: Lookup | null; onSaved: (items: Lookup[], id: string) => void }) {
  const [title, setTitle] = useState(item?.title ?? '');
  const [isActive, setActive] = useState(item?.isActive ?? true);
  const [createId] = useState(newUploadId);
  // What the lost create carried: the anchor that tells the user's later typing apart from another
  // user's intervening edit on the stored record.
  const lostCreate = useRef<{ title: string; isActive: boolean } | null>(null);
  const { busy, error, run } = useWrite(onUnauthenticated);
  const id = useId();
  return (
    <ConfirmDialog
      open
      title={item ? `ویرایش ${lookupNames[kind]}` : `${lookupNames[kind]} جدید`}
      confirmLabel="ذخیره"
      busy={busy}
      onCancel={onClose}
      onConfirm={() =>
        void run(async () => {
          let items: Lookup[];
          try {
            items = await saveLookup(item?.id ?? null, periodId, item?.rowVersion ?? '', { kind, title, isActive }, createId);
          } catch (failure) {
            // A lost response after a committed create: the server holds this create id. The stored lookup
            // is adopted exactly as it stands; only what the user typed after the lost attempt is written,
            // as an update — never a second create. The anchor is what the lost attempt carried, so an
            // edit another user made in between is never mistaken for the user's newer typing.
            if (item !== null || !(failure instanceof ApiError) || failure.status !== 409) throw failure;
            const lost = lostCreate.current ?? { title, isActive };
            lostCreate.current = lost;
            const list = await loadLookups();
            const kept = list.find((entry) => entry.id === createId) ?? null;
            if (!kept) throw failure;
            if (title !== lost.title || isActive !== lost.isActive) {
              items = await saveLookup(kept.id, periodId, kept.rowVersion, { kind, title, isActive }, createId);
              lostCreate.current = null;
            } else {
              items = list;
            }
          }
          onSaved(items, item?.id ?? createId);
        })
      }
    >
      <div className="sc flex flex-col gap-2">
      <label className="l" htmlFor={id}>
        عنوان
        <input id={id} className="in" maxLength={100} value={title} onChange={(event) => setTitle(event.target.value)} />
      </label>
      {item ? (
        <label className="check-line">
          <input type="checkbox" checked={isActive} onChange={(event) => setActive(event.target.checked)} />
          فعال
        </label>
      ) : null}
      {error ? <Alert tone="error">{error}</Alert> : null}
      </div>
    </ConfirmDialog>
  );
}

/** The next free numeric code beside its siblings; letters are left to the user. */
export function suggestCode(data: GroupData, parentId: string | null, level: number): string {
  // The server numbers the levels from zero: a root sits in the first coding layer.
  const layer = data.layers[level];
  if (!layer || layer.kind.toLowerCase() !== 'numeric') return '';
  const used = data.groups.filter((group) => group.parentId === parentId).map((group) => Number(group.code)).filter(Number.isInteger);
  const next = String(Math.max(0, ...used) + 1);
  return next.length > layer.length ? '' : next.padStart(layer.length, '0');
}

export function GroupDialog({
  data,
  group,
  parentId,
  periodId,
  onSaved,
  onClose,
  onUnauthenticated,
}: Common & { data: GroupData; group: GoodsGroup | null; parentId: string | null; onSaved: (data: GroupData, id: string) => void }) {
  // The server numbers the levels from zero: a root sits in the first coding layer.
  const level = group?.level ?? (parentId ? (data.groups.find((g) => g.id === parentId)?.level ?? -1) + 1 : 0);
  const layer = data.layers[level];
  const deepest = level >= data.layers.length - 1;
  const [draft, setDraft] = useState(() => ({
    code: group?.code ?? suggestCode(data, parentId, level),
    title: group?.title ?? '',
    latinTitle: group?.latinTitle ?? '',
    isLastLayer: group?.isLastLayer ?? deepest,
  }));
  const [createId] = useState(newUploadId);
  // What the lost create carried: the anchor that tells the user's later typing apart from another
  // user's intervening edit on the stored group.
  const lostCreate = useRef<GroupDraft | null>(null);
  const { busy, error, run } = useWrite(onUnauthenticated);
  const id = useId();
  const layerName = layer?.title ?? `لایهٔ ${fa(level + 1)}`;
  return (
    <ConfirmDialog
      open
      title={group ? `ویرایش ${layerName}` : `${layerName} جدید`}
      description={parentId ? `زیر «${groupPathText(data.groups, parentId)}»` : 'در ریشهٔ درخت کالا'}
      confirmLabel="ذخیره"
      busy={busy}
      onCancel={onClose}
      onConfirm={() =>
        void run(async () => {
          const code = latinNumber(draft.code).toUpperCase();
          let next: GroupData;
          try {
            next = await saveGroup(group?.id ?? null, periodId, group?.rowVersion ?? null, parentId, { ...draft, code }, createId);
          } catch (failure) {
            // A lost response after a committed create: the server holds this create id. The stored group
            // is adopted exactly as it stands; only what the user typed after the lost attempt is written,
            // as an update — never a second create. The anchor is what the lost attempt carried, so an
            // edit another user made in between is never mistaken for the user's newer typing.
            if (group !== null || !(failure instanceof ApiError) || failure.status !== 409) throw failure;
            const lost = lostCreate.current ?? { ...draft, code };
            lostCreate.current = lost;
            const list = await loadGroups();
            const kept = list.groups.find((entry) => entry.id === createId) ?? null;
            if (!kept) throw failure;
            const current = { ...draft, code };
            if (current.code !== lost.code || current.title !== lost.title || current.latinTitle !== lost.latinTitle
              || current.isLastLayer !== lost.isLastLayer) {
              next = await saveGroup(kept.id, periodId, kept.rowVersion, parentId, current, createId);
              lostCreate.current = null;
            } else {
              next = list;
            }
          }
          onSaved(next, group?.id ?? createId);
        })
      }
    >
      <div className="sc flex flex-col gap-2">
      <label className="l" htmlFor={`${id}-code`}>
        {layer ? `کد (${fa(layer.length)} نویسه)` : 'کد'}
        <input id={`${id}-code`} className="in" dir="ltr" maxLength={layer?.length} autoComplete="off" value={draft.code} onChange={(event) => setDraft({ ...draft, code: event.target.value })} />
      </label>
      <label className="l" htmlFor={`${id}-title`}>
        عنوان
        <input id={`${id}-title`} className="in" maxLength={100} value={draft.title} onChange={(event) => setDraft({ ...draft, title: event.target.value })} />
      </label>
      <label className="l" htmlFor={`${id}-latin`}>
        عنوان انگلیسی
        <input id={`${id}-latin`} className="in" dir="ltr" maxLength={100} value={draft.latinTitle} onChange={(event) => setDraft({ ...draft, latinTitle: event.target.value })} />
      </label>
      <label className="check-line">
        <input type="checkbox" checked={draft.isLastLayer} disabled={deepest} onChange={(event) => setDraft({ ...draft, isLastLayer: event.target.checked })} />
        این لایهٔ آخر است
      </label>
      {error ? <Alert tone="error">{error}</Alert> : null}
      </div>
    </ConfirmDialog>
  );
}

/** Several subgroups of one group at once: one title per line, each saved on its own with the next free code. */
export function BulkGroupsDialog({
  data,
  parentId,
  periodId,
  onSaved,
  onClose,
  onUnauthenticated,
}: Common & { data: GroupData; parentId: string; onSaved: (data: GroupData) => void }) {
  const level = (data.groups.find((group) => group.id === parentId)?.level ?? 0) + 1;
  const layerName = data.layers[level - 1]?.title ?? `لایهٔ ${fa(level)}`;
  const [text, setText] = useState('');
  const [done, setDone] = useState(0);
  const { busy, error, run } = useWrite(onUnauthenticated);
  const id = useId();
  const titles = text.split('\n').map((line) => line.trim()).filter(Boolean);
  const first = suggestCode(data, parentId, level);
  const canNumber = first !== '';
  // Refused before the first write, so a long list is not left half made.
  const tooMany = canNumber && String(Number(first) + titles.length - 1).length > first.length;
  return (
    <ConfirmDialog
      open
      title={`ساخت گروهی ${layerName}`}
      description={`زیر «${groupPathText(data.groups, parentId)}»؛ هر عنوان در یک سطر.`}
      confirmLabel={titles.length ? `ساخت ${fa(titles.length)} مورد` : 'ساخت'}
      busy={busy}
      onCancel={onClose}
      onConfirm={() => {
        if (titles.length === 0 || !canNumber || tooMany) return;
        void run(async () => {
          let current = data;
          let saved = 0;
          try {
            for (const title of titles) {
              current = await saveGroup(null, periodId, null, parentId,
                { code: suggestCode(current, parentId, level), title, latinTitle: '', isLastLayer: level >= current.layers.length }, newUploadId());
              saved += 1;
              setDone((value) => value + 1);
              onSaved(current);
            }
          } catch (failure) {
            // The saved lines leave the box, so trying again does not add them twice.
            setText(titles.slice(saved).join('\n'));
            throw failure;
          }
          onClose();
        });
      }}
    >
      <div className="sc flex flex-col gap-2">
        <label className="l" htmlFor={id}>
          عنوان‌ها
          <textarea id={id} className="in" rows={6} value={text} readOnly={busy} onChange={(event) => setText(event.target.value)} />
        </label>
        <p role="status">{done ? `${fa(done)} مورد ساخته شد.` : ''}</p>
        {canNumber ? null : <Alert tone="error">برای این لایه کد خودکار ساخته نمی‌شود؛ زیرگروه‌ها را تک‌تک و با کد دلخواه بسازید.</Alert>}
        {tooMany ? <Alert tone="error">کدهای باقی‌ماندهٔ این لایه برای همهٔ سطرها کافی نیست.</Alert> : null}
        {error ? <Alert tone="error">{error}</Alert> : null}
      </div>
    </ConfirmDialog>
  );
}
