import { useEffect, useId, useRef, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { Button } from '@/components/ui/button';
import { attributeErrors, codeError, duplicated, faNumber, kindLabel, levelSum, limits, newKey, normalizeCode, sampleCode, type Attribute, type AttributeValue, type Layer } from '../model';
import { accent, addClass, inputClass, KindSegment, RemoveButton, Stepper } from './controls';

const focusable = 'button:not([disabled]), input:not([disabled]), select:not([disabled])';
const indents = ['', 'ms-4', 'ms-8', 'ms-12', 'ms-16', 'ms-20', 'ms-24', 'ms-28', 'ms-32', 'ms-36'];

export type AttributeDialogProps = {
  attribute: Attribute;
  autoCode: boolean;
  readOnly: boolean;
  /** An item variant already uses this attribute. */
  locked: boolean;
  onChange: (next: Attribute) => void;
  onConfirm: () => void;
  onCancel: () => void;
};

/** Values of a flat attribute, or the level structure of a tree attribute. */
export function AttributeDialog({ attribute, autoCode, readOnly, locked, onChange, onConfirm, onCancel }: AttributeDialogProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const cancelRef = useRef(onCancel);
  cancelRef.current = onCancel;

  useEffect(() => {
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    dialogRef.current?.focus();
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key === 'Escape') cancelRef.current();
    };
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      if (opener?.isConnected) opener.focus();
    };
  }, []);

  const trapFocus = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key !== 'Tab') return;
    const items = Array.from(dialogRef.current?.querySelectorAll<HTMLElement>(focusable) ?? []);
    const first = items[0];
    const last = items[items.length - 1];
    if (!first || !last) return;
    if (event.shiftKey && (document.activeElement === first || document.activeElement === dialogRef.current)) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  };

  const tree = attribute.isTree;
  const title = attribute.title.trim() || 'ویژگی بدون عنوان';
  // The attribute name is edited on the page, not here, so a missing name must not block this dialog.
  const error = attributeErrors({ ...attribute, title }, 0)[0] ?? '';
  const room = Math.max(0, attribute.length - levelSum(attribute.levels));
  // Saved levels and saved value codes of a used attribute are part of existing item codes.
  const frozen = readOnly || locked;
  const count = tree ? attribute.levels.length : attribute.values.length;
  const max = tree ? limits.treeLevels : limits.values;
  const full = count >= max || (tree && (frozen || room < 1));

  const setLevel = (key: string, patch: Partial<Layer>) =>
    onChange({ ...attribute, levels: attribute.levels.map((item) => (item.key === key ? { ...item, ...patch } : item)) });
  const setValue = (key: string, patch: Partial<AttributeValue>) =>
    onChange({ ...attribute, values: attribute.values.map((item) => (item.key === key ? { ...item, ...patch } : item)) });

  const add = () => {
    if (tree) {
      onChange({ ...attribute, levels: [...attribute.levels, { key: newKey(), id: null, title: '', kind: 'numeric', length: Math.min(2, room) }] });
      return;
    }
    let code = '';
    if (autoCode && attribute.kind === 'numeric') {
      const used = new Set(attribute.values.map((item) => normalizeCode(item.code)));
      let next = 1;
      while (used.has(sampleCode(attribute.length, 'numeric', next))) next += 1;
      code = sampleCode(attribute.length, 'numeric', next);
    }
    onChange({ ...attribute, values: [...attribute.values, { key: newKey(), id: null, title: '', code }] });
  };

  let addText = tree ? '+ افزودن لایه' : '+ افزودن مقدار';
  if (tree && frozen) addText = 'ساختار قفل است';
  else if (count >= max) addText = tree ? 'حداکثر ۱۰ لایه تعریف شده است' : `حداکثر ${faNumber(max)} مقدار تعریف شده است`;
  else if (tree && room < 1) addText = 'طول کد ویژگی پر شده است؛ برای لایه تازه آن را بیشتر کنید';

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-night/60 p-3">
      <div
        ref={dialogRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        onKeyDown={trapFocus}
        className="flex max-h-[calc(100dvh-1.5rem)] w-full max-w-4xl flex-col overflow-hidden rounded-3xl bg-wash-top shadow-2xl outline-none"
      >
        <header className="flex items-center gap-3 bg-linear-to-l from-night via-navy to-teal-deep px-5 py-4 text-white">
          <div className="min-w-0 flex-1">
            <h2 id={titleId} className="text-lg font-extrabold">{tree ? `ساختار درختی «${title}»` : `مقادیر «${title}»`}</h2>
            <p className="text-xs text-on-navy">
              {tree
                ? 'برای هر لایه عنوان، نوع و طول کد را مشخص کنید.'
                : `مقادیر مجاز و کد هرکدام (${kindLabel[attribute.kind]}، تا ${faNumber(attribute.length)} نویسه).`}
            </p>
          </div>
          <span className="rounded-full border border-white/25 bg-white/10 px-3 py-1 text-xs font-bold">
            {tree ? `${faNumber(count)} از ${faNumber(max)} لایه` : `${faNumber(count)} مقدار`}
          </span>
        </header>

        <div className="flex min-h-0 flex-1 flex-col gap-2.5 overflow-y-auto p-4">
          {tree ? (
            <p className="rounded-xl border border-line bg-white px-4 py-2 text-sm text-sub">
              مجموع طول کد: <b className="text-teal-deep">{faNumber(levelSum(attribute.levels))} از {faNumber(attribute.length)}</b>
            </p>
          ) : null}

          {tree
            ? attribute.levels.map((level, i) => (
                <div key={level.key} className={`flex flex-wrap items-center gap-2.5 rounded-2xl border border-line bg-white p-2.5 ${indents[i] ?? ''}`}>
                  <span aria-hidden="true" className={`flex size-9 items-center justify-center rounded-xl font-extrabold text-white ${accent(i).badge}`}>{faNumber(i + 1)}</span>
                  <input
                    className={`${inputClass} flex-1 basis-40`}
                    aria-label={`عنوان لایه درختی ${faNumber(i + 1)}`}
                    aria-invalid={!level.title.trim() || duplicated(attribute.levels.map((item) => item.title), level.title)}
                    placeholder={`عنوان لایه ${faNumber(i + 1)}`}
                    maxLength={limits.title}
                    readOnly={readOnly}
                    value={level.title}
                    onChange={(event) => setLevel(level.key, { title: event.target.value })}
                  />
                  <div className="w-60">
                    <KindSegment label={`نوع کد لایه درختی ${faNumber(i + 1)}`} value={level.kind} disabled={frozen} onChange={(kind) => setLevel(level.key, { kind })} />
                  </div>
                  <Stepper label={`طول کد لایه درختی ${faNumber(i + 1)}`} value={level.length} min={1} max={level.length + room} disabled={frozen} onChange={(length) => setLevel(level.key, { length })} />
                  <RemoveButton label={`حذف لایه درختی ${faNumber(i + 1)}`} disabled={frozen} onClick={() => onChange({ ...attribute, levels: attribute.levels.filter((item) => item.key !== level.key) })} />
                </div>
              ))
            : attribute.values.map((value, i) => {
                const saved = locked && value.id !== null;
                return (
                  <div key={value.key} className="flex items-center gap-2.5 rounded-2xl border border-line bg-white p-2.5">
                    <span aria-hidden="true" className={`flex size-9 shrink-0 items-center justify-center rounded-xl font-extrabold text-white ${accent(i).badge}`}>{faNumber(i + 1)}</span>
                    <input
                      className={`${inputClass} flex-1`}
                      aria-label={`عنوان مقدار ${faNumber(i + 1)}`}
                      aria-invalid={!value.title.trim() || duplicated(attribute.values.map((item) => item.title), value.title)}
                      placeholder="عنوان مقدار"
                      maxLength={limits.title}
                      readOnly={readOnly}
                      value={value.title}
                      onChange={(event) => setValue(value.key, { title: event.target.value })}
                    />
                    <input
                      className={`${inputClass} !w-28 text-center`}
                      dir="ltr"
                      aria-label={`کد مقدار ${faNumber(i + 1)}`}
                      aria-invalid={codeError(value.code, attribute.kind, attribute.length) !== '' || duplicated(attribute.values.map((item) => item.code), value.code)}
                      placeholder="کد"
                      readOnly={readOnly || saved}
                      value={value.code}
                      onChange={(event) => setValue(value.key, { code: normalizeCode(event.target.value) })}
                    />
                    <RemoveButton label={`حذف مقدار ${faNumber(i + 1)}`} disabled={readOnly || saved} onClick={() => onChange({ ...attribute, values: attribute.values.filter((item) => item.key !== value.key) })} />
                  </div>
                );
              })}
          <button type="button" className={`${addClass} shrink-0`} disabled={readOnly || full} onClick={add}>
            {addText}
          </button>
        </div>

        <footer className="flex flex-wrap items-center justify-end gap-2 border-t border-line bg-white px-5 py-3">
          {error && !readOnly ? <p role="alert" className="me-auto text-sm font-bold text-danger">{error}</p> : null}
          <Button type="button" variant="outline" size="lg" onClick={onCancel}>{readOnly ? 'بستن' : 'انصراف'}</Button>
          {readOnly ? null : (
            <Button type="button" size="lg" className="min-w-40" disabled={error !== ''} onClick={onConfirm}>تأیید</Button>
          )}
        </footer>
      </div>
    </div>,
    document.body,
  );
}
