import { useId, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { newUploadId } from '../storage/api';
import { fa } from '../storage/formModel';
import { latinNumber } from '../taxid/api';
import { goodsErrors, groupPathText, saveGroup, saveLookup, type GoodsGroup, type GroupData, type Lookup, type LookupKind } from './api';

export const lookupNames: Record<LookupKind, string> = {
  nature: 'ماهیت کالا',
  'tax-group': 'زیرگروه مالیاتی',
  'value-class': 'نوع ارزش',
  maker: 'سازنده',
  'control-factor': 'عامل کنترل موجودی',
  'barcode-pattern': 'الگوی بارکد',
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
          const items = await saveLookup(item?.id ?? null, periodId, item?.rowVersion ?? '', { kind, title, isActive }, createId);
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
  const layer = data.layers[level - 1];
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
  const level = group?.level ?? (parentId ? (data.groups.find((g) => g.id === parentId)?.level ?? 0) + 1 : 1);
  const layer = data.layers[level - 1];
  const deepest = level >= data.layers.length;
  const [draft, setDraft] = useState(() => ({
    code: group?.code ?? suggestCode(data, parentId, level),
    title: group?.title ?? '',
    latinTitle: group?.latinTitle ?? '',
    isLastLayer: group?.isLastLayer ?? deepest,
  }));
  const [createId] = useState(newUploadId);
  const { busy, error, run } = useWrite(onUnauthenticated);
  const id = useId();
  const layerName = layer?.title ?? `لایهٔ ${fa(level)}`;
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
          const next = await saveGroup(group?.id ?? null, periodId, group?.rowVersion ?? null, parentId, { ...draft, code }, createId);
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
        <input id={`${id}-title`} className="in" maxLength={200} value={draft.title} onChange={(event) => setDraft({ ...draft, title: event.target.value })} />
      </label>
      <label className="l" htmlFor={`${id}-latin`}>
        عنوان انگلیسی
        <input id={`${id}-latin`} className="in" dir="ltr" maxLength={200} value={draft.latinTitle} onChange={(event) => setDraft({ ...draft, latinTitle: event.target.value })} />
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
