import { useEffect, useRef, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { newUploadId } from '../storage/api';
import { Alert } from '@/components/ui/Alert';
import { faNumber } from '../model';
import {
  documentValues, goodsErrors, maxPatternRows, patternKinds, patternLength, patternModes, patternProblem, patternSpecs, saveLookup,
  type AttributeOption, type BarcodePattern, type Lookup, type PatternPart, type PatternValue,
} from './api';
import { LinkCombo } from './LinkCombo';
import { RelatedGoods } from './RelatedGoods';

const replace = <Row,>(rows: readonly Row[], index: number, patch: Partial<Row>) =>
  rows.map((row, at) => (at === index ? { ...row, ...patch } : row));

const newPart: PatternPart = { length: '1', kind: 'spec', spec: '', attributeId: '', mode: '', text: '' };
const newValue: PatternValue = { type: '', from: '', to: '' };

function PatternEditor({ item, patterns, attributes, periodId, onSaved, onClose, onUnauthenticated }: {
  item: Lookup | null;
  patterns: readonly Lookup[];
  attributes: readonly AttributeOption[];
  periodId: string;
  onSaved: (items: Lookup[], id: string) => void;
  onClose: () => void;
  onUnauthenticated: (error: unknown) => boolean;
}) {
  const nextCode = () => String(Math.max(0, ...patterns.map((entry) => Number(entry.pattern?.code)).filter(Number.isInteger)) + 1).padStart(3, '0');
  const [title, setTitle] = useState(item?.title ?? '');
  const [isActive, setActive] = useState(item?.isActive ?? true);
  const [value, setValue] = useState<BarcodePattern>(() => item?.pattern ?? { code: nextCode(), once: false, note: '', parts: [], values: [] });
  const [createId] = useState(newUploadId);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const heading = useRef<HTMLElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const [showGoods, setShowGoods] = useState(false);
  const change = (patch: Partial<BarcodePattern>) => setValue((current) => ({ ...current, ...patch }));
  const part = (index: number, patch: Partial<PatternPart>) => change({ parts: replace(value.parts, index, patch) });
  const row = (index: number, patch: Partial<PatternValue>) => change({ values: replace(value.values, index, patch) });

  const save = async () => {
    const problem = !title.trim() ? '«نام الگو» را وارد کنید.' : patternProblem(value);
    setError(problem ?? '');
    if (problem || busy) return;
    setBusy(true);
    try {
      const items = await saveLookup(item?.id ?? null, periodId, item?.rowVersion ?? '', { kind: 'barcode-pattern', title, isActive, pattern: value }, createId);
      onSaved(items, item?.id ?? createId);
    } catch (failure) {
      if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, true).join(' '));
      setBusy(false);
    }
  };

  const titleText = item ? 'ویرایش الگوی بارکد' : 'الگوی بارکد جدید';
  let position = 1;
  return (
    <section className="panel flex flex-col gap-3 p-3" aria-label={titleText}>
      <strong ref={heading} tabIndex={-1}>{titleText}</strong>
      <div className="flex flex-wrap items-end gap-3">
        <label className="l">کد الگو<input className="in narrow" dir="ltr" maxLength={20} value={value.code} onChange={(event) => change({ code: event.target.value })} /></label>
        <label className="l">نام الگو<input className="in" maxLength={100} value={title} onChange={(event) => setTitle(event.target.value)} /></label>
        <label className="l">توضیحات<input className="in" maxLength={500} value={value.note} onChange={(event) => change({ note: event.target.value })} /></label>
        <label className="check-line"><input type="checkbox" checked={value.once} onChange={(event) => change({ once: event.target.checked })} />یک‌بارمصرف</label>
        {item ? <label className="check-line"><input type="checkbox" checked={isActive} onChange={(event) => setActive(event.target.checked)} />فعال</label> : null}
      </div>

      <p role="status" className="note">
        طول کل: {faNumber(patternLength(value.parts))}
        {value.parts.map((entry, index) => {
          const length = Number(entry.length) || 0;
          const from = position;
          position += length;
          const name = entry.kind === 'spec' ? entry.spec : entry.kind === 'attr' ? attributes.find((option) => option.id === entry.attributeId)?.title : entry.text;
          return <span key={index} className="ms-3">{name || '—'} (رقم {faNumber(from)}{length > 1 ? ` تا ${faNumber(from + length - 1)}` : ''})</span>;
        })}
      </p>

      <fieldset className="flex flex-col gap-2">
        <legend className="font-semibold">اجزای الگو</legend>
        {value.parts.map((entry, index) => (
          <div key={index} className="flex flex-wrap items-center gap-2">
            <input className="in narrow" dir="ltr" inputMode="numeric" maxLength={3} aria-label={`طول جزء ${faNumber(index + 1)}`} value={entry.length}
              onChange={(event) => part(index, { length: event.target.value })} />
            <LinkCombo label={`نوع جزء ${faNumber(index + 1)}`} items={patternKinds} value={entry.kind} noClear
              onChange={(kind) => part(index, { ...newPart, length: entry.length, kind })} />
            {entry.kind === 'spec' ? (
              <LinkCombo label={`مشخصه جزء ${faNumber(index + 1)}`} items={patternSpecs} value={entry.spec} onChange={(spec) => part(index, { spec })} />
            ) : entry.kind === 'attr' ? (
              <LinkCombo label={`ویژگی جزء ${faNumber(index + 1)}`} items={attributes.map(({ id, title: name }) => ({ id, title: name }))} value={entry.attributeId}
                onChange={(attributeId) => part(index, { attributeId })} />
            ) : (
              <>
                {entry.kind === 'desc' ? (
                  <LinkCombo label={`نوع مقدار جزء ${faNumber(index + 1)}`} items={patternModes} value={entry.mode} onChange={(mode) => part(index, { mode })} />
                ) : null}
                <input className="in" maxLength={200} aria-label={`${entry.kind === 'desc' ? 'مقدار' : 'شرح'} جزء ${faNumber(index + 1)}`} value={entry.text}
                  onChange={(event) => part(index, { text: event.target.value })} />
              </>
            )}
            <button type="button" className="btn" aria-label={`بالا بردن جزء ${faNumber(index + 1)}`} disabled={index === 0}
              onClick={() => change({ parts: value.parts.map((other, at) => (at === index - 1 ? entry : at === index ? value.parts[index - 1]! : other)) })}>↑</button>
            <button type="button" className="btn" aria-label={`حذف جزء ${faNumber(index + 1)}`} onClick={() => change({ parts: value.parts.filter((_, at) => at !== index) })}>حذف</button>
          </div>
        ))}
        <div><button type="button" className="btn" disabled={value.parts.length >= maxPatternRows} onClick={() => change({ parts: [...value.parts, newPart] })}>+ جزء الگو</button></div>
      </fieldset>

      <fieldset className="flex flex-col gap-2">
        <legend className="font-semibold">مقداردهی اسناد</legend>
        {value.values.map((entry, index) => (
          <div key={index} className="flex flex-wrap items-center gap-2">
            <LinkCombo label={`نوع مقداردهی ${faNumber(index + 1)}`} items={documentValues} value={entry.type} onChange={(type) => row(index, { type })} />
            {([['from', 'از رقم'], ['to', 'تا رقم']] as const).map(([key, name]) => (
              <input key={key} className="in narrow" dir="ltr" inputMode="numeric" maxLength={4} placeholder={name} aria-label={`${name} ردیف ${faNumber(index + 1)}`}
                value={entry[key]} onChange={(event) => row(index, { [key]: event.target.value })} />
            ))}
            <button type="button" className="btn" aria-label={`حذف مقداردهی ${faNumber(index + 1)}`} onClick={() => change({ values: value.values.filter((_, at) => at !== index) })}>حذف</button>
          </div>
        ))}
        <div><button type="button" className="btn" disabled={value.values.length >= maxPatternRows} onClick={() => change({ values: [...value.values, newValue] })}>+ مقداردهی</button></div>
      </fieldset>

      {item ? (
        <div className="flex flex-col gap-2">
          <div><button type="button" className="btn" aria-expanded={showGoods} onClick={() => setShowGoods(!showGoods)}>کالاهای این الگو</button></div>
          {showGoods ? (
            <RelatedGoods match={(goods) => (goods.stock.patterns.includes(item.id) ? 'الگوی بارکد' : null)} roleTitle="ارتباط" name="pattern-goods"
              empty="این الگو هنوز به کالای ذخیره‌شده‌ای وصل نشده است." onUnauthenticated={onUnauthenticated} />
          ) : null}
        </div>
      ) : null}

      {error ? <Alert tone="error">{error}</Alert> : null}
      <div className="flex gap-2">
        <button type="button" className="btn" disabled={busy} onClick={() => void save()}>ذخیرهٔ الگو</button>
        <button type="button" className="btn" disabled={busy} onClick={onClose}>بستن الگو</button>
      </div>
    </section>
  );
}

/** The patterns of the item's barcodes. A pattern is shared by the company and saved on its own. */
export function BarcodePatterns({ value, onChange, readOnly, patterns, attributes, periodId, canCreate, canEdit, onStored, onReload, onUnauthenticated }: {
  value: readonly string[];
  onChange: (next: string[]) => void;
  readOnly: boolean;
  patterns: readonly Lookup[];
  attributes: readonly AttributeOption[];
  periodId: string;
  canCreate: boolean;
  canEdit: boolean;
  /** Every list of the goods form, as the server returned it after a pattern was saved. */
  onStored: (items: Lookup[]) => void;
  onReload: () => void;
  onUnauthenticated: (error: unknown) => boolean;
}) {
  /** The row whose pattern is being written; `id` null is a new one. */
  const [editing, setEditing] = useState<{ row: number; id: string | null; key: string } | null>(null);
  const root = useRef<HTMLDivElement>(null);
  /** The row whose box takes the focus back once the editor is gone. */
  const back = useRef<number | null>(null);
  useEffect(() => {
    if (editing || back.current === null) return;
    root.current?.querySelectorAll<HTMLInputElement>('input[role="combobox"]')[back.current]?.focus();
    back.current = null;
  }, [editing]);
  const open = (row: number, id: string | null) => setEditing({ row, id, key: newUploadId() });
  const close = () => {
    back.current = editing?.row ?? null;
    setEditing(null);
  };
  return (
    <div ref={root} className="flex flex-col gap-2">
      <strong>الگوی بارکد</strong>
      {value.length === 0 ? <div className="empty">الگویی برای این کالا انتخاب نشده است.</div> : null}
      {value.map((id, index) => (
        <div key={index} className="flex flex-wrap items-center gap-2">
          <LinkCombo label={`الگوی بارکد ${faNumber(index + 1)}`} items={patterns.filter((entry) => entry.id === id || !value.includes(entry.id))
            .map((entry) => ({ id: entry.id, title: entry.title, code: entry.pattern?.code ?? '', isActive: entry.isActive }))}
            value={id} disabled={readOnly} onChange={(next) => onChange(value.map((other, at) => (at === index ? next : other)))}
            onNew={canCreate ? () => open(index, null) : undefined}
            onEdit={canEdit ? (chosen) => open(index, chosen) : undefined} onReload={onReload} />
          <button type="button" className="btn" aria-label={`حذف الگوی ${faNumber(index + 1)}`} disabled={readOnly}
            onClick={() => {
              // Only the edited row closes its editor; a row above it shifts it up.
              setEditing((current) => (!current || current.row === index ? null : current.row > index ? { ...current, row: current.row - 1 } : current));
              onChange(value.filter((_, at) => at !== index));
            }}>حذف</button>
        </div>
      ))}
      <div><button type="button" className="btn" disabled={readOnly || value.includes('')} onClick={() => onChange([...value, ''])}>+ الگوی بارکد</button></div>
      {editing ? (
        <PatternEditor key={editing.key} item={patterns.find((entry) => entry.id === editing.id) ?? null} patterns={patterns}
          attributes={attributes} periodId={periodId} onClose={close} onUnauthenticated={onUnauthenticated}
          onSaved={(items, id) => {
            onStored(items);
            if (!value.includes(id)) onChange(value.map((other, at) => (at === editing.row ? id : other)));
            close();
          }} />
      ) : null}
    </div>
  );
}
