import { useEffect, useId, useRef, type CSSProperties, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { attributeErrors, codeError, duplicated, faNumber, kindLabel, levelSum, limits, newKey, normalizeCode, sampleCode, type Attribute, type AttributeValue, type Layer } from '../model';
import { accent, Icon, KindSegment, RemoveButton, Stepper } from './controls';

const focusable = 'button:not([disabled]), input:not([disabled]), select:not([disabled])';

export type AttributeDialogProps = {
  attribute: Attribute;
  /** The workspace tab that owns the dialog, although it is drawn outside of it. */
  tabKey?: string | undefined;
  autoCode: boolean;
  readOnly: boolean;
  /** An item variant already uses this attribute. */
  locked: boolean;
  onChange: (next: Attribute) => void;
  onConfirm: () => void;
  onCancel: () => void;
};

/** Values of a flat attribute, or the level structure of a tree attribute. */
export function AttributeDialog({ attribute, tabKey, autoCode, readOnly, locked, onChange, onConfirm, onCancel }: AttributeDialogProps) {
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

  // The pressed button disappears with its row; keep the focus inside the modal dialog.
  const remove = (next: Attribute) => {
    onChange(next);
    dialogRef.current?.focus();
  };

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
      const candidate = sampleCode(attribute.length, 'numeric', next);
      // No automatic code of this length is left: the user types one or enlarges the code.
      if (candidate.length <= attribute.length) code = candidate;
    }
    onChange({ ...attribute, values: [...attribute.values, { key: newKey(), id: null, title: '', code }] });
  };

  let addText = tree ? '+ افزودن لایه' : '+ افزودن مقدار';
  if (tree && frozen) addText = 'ساختار قفل است';
  else if (count >= max) addText = tree ? 'حداکثر ۱۰ لایه تعریف شده است' : `حداکثر ${faNumber(max)} مقدار تعریف شده است`;
  else if (tree && room < 1) addText = 'طول کد ویژگی پر شده است؛ برای لایه تازه آن را بیشتر کنید';

  return createPortal(
    <div className="inv veil">
      <div ref={dialogRef} data-tab-dialog={tabKey} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} onKeyDown={trapFocus} className="dialog">
        <header className="dialog-head">
          <span className="dialog-icon"><Icon name="tree" size={23} /></span>
          <div>
            <h2 id={titleId}>{tree ? `ساختار درختی «${title}»` : `مقادیر «${title}»`}</h2>
            <p>
              {tree
                ? 'برای هر لایه عنوان، نوع و طول کد را مشخص کنید.'
                : `مقادیر مجاز و کد هرکدام (${kindLabel[attribute.kind]}، تا ${faNumber(attribute.length)} نویسه).`}
            </p>
          </div>
          <span className="glass">{tree ? `${faNumber(count)} از ${faNumber(max)} لایه` : `${faNumber(count)} مقدار`}</span>
          <button type="button" className="glassbtn square" aria-label="بستن بدون اعمال تغییر" onClick={onCancel}>×</button>
        </header>

        <div className="dialog-body">
          <div className="stack">
            {tree ? (
              <div className="path">
                <div className="items">
                  {attribute.levels.map((level, i) => (
                    <span key={level.key} className="items">
                      {i > 0 ? <span aria-hidden="true" className="arrow">‹</span> : null}
                      <span className="tag tree">{level.title.trim() || `لایه ${faNumber(i + 1)}`}</span>
                    </span>
                  ))}
                </div>
                <span className="sub">مجموع طول کد: <b>{faNumber(levelSum(attribute.levels))} از {faNumber(attribute.length)}</b></span>
              </div>
            ) : null}

            {tree
              ? attribute.levels.map((level, i) => (
                  <div key={level.key} className="branch" style={{ '--depth': i } as CSSProperties}>
                    {i > 0 ? <span className="elbow" aria-hidden="true" /> : null}
                    <div className="node" data-c={accent(i)}>
                      <span aria-hidden="true" className="num small">{faNumber(i + 1)}</span>
                      <input
                        type="text"
                        aria-label={`عنوان لایه درختی ${faNumber(i + 1)}`}
                        aria-invalid={!level.title.trim() || duplicated(attribute.levels.map((item) => item.title), level.title)}
                        placeholder={`عنوان لایه ${faNumber(i + 1)}`}
                        maxLength={limits.title}
                        readOnly={readOnly}
                        value={level.title}
                        onChange={(event) => setLevel(level.key, { title: event.target.value })}
                      />
                      <KindSegment label={`نوع کد لایه درختی ${faNumber(i + 1)}`} value={level.kind} disabled={frozen} onChange={(kind) => setLevel(level.key, { kind })} />
                      <Stepper label={`طول کد لایه درختی ${faNumber(i + 1)}`} value={level.length} min={1} max={level.length + room} disabled={frozen} onChange={(length) => setLevel(level.key, { length })} />
                      <RemoveButton label={`حذف لایه درختی ${faNumber(i + 1)}`} disabled={frozen} onClick={() => remove({ ...attribute, levels: attribute.levels.filter((item) => item.key !== level.key) })} />
                    </div>
                  </div>
                ))
              : attribute.values.map((value, i) => {
                  const saved = locked && value.id !== null;
                  return (
                    <div key={value.key} className="node" data-c={accent(i)}>
                      <span aria-hidden="true" className="num small">{faNumber(i + 1)}</span>
                      <input
                        type="text"
                        aria-label={`عنوان مقدار ${faNumber(i + 1)}`}
                        aria-invalid={!value.title.trim() || duplicated(attribute.values.map((item) => item.title), value.title)}
                        placeholder="عنوان مقدار"
                        maxLength={limits.title}
                        readOnly={readOnly}
                        value={value.title}
                        onChange={(event) => setValue(value.key, { title: event.target.value })}
                      />
                      <input
                        type="text"
                        className="code"
                        dir="ltr"
                        aria-label={`کد مقدار ${faNumber(i + 1)}`}
                        aria-invalid={codeError(value.code, attribute.kind, attribute.length) !== '' || duplicated(attribute.values.map((item) => item.code), value.code)}
                        placeholder="کد"
                        readOnly={readOnly || saved}
                        value={value.code}
                        onChange={(event) => setValue(value.key, { code: normalizeCode(event.target.value) })}
                      />
                      <RemoveButton label={`حذف مقدار ${faNumber(i + 1)}`} disabled={readOnly || saved} onClick={() => remove({ ...attribute, values: attribute.values.filter((item) => item.key !== value.key) })} />
                    </div>
                  );
                })}
            <button type="button" className="add" disabled={readOnly || full} onClick={add}>{addText}</button>
          </div>
        </div>

        <footer className="dialog-foot">
          {error && !readOnly ? <span role="alert">{error}</span> : null}
          <button type="button" className="ghost" onClick={onCancel}>{readOnly ? 'بستن' : 'انصراف'}</button>
          {readOnly ? null : <button type="button" className="primary" disabled={error !== ''} onClick={onConfirm}>تأیید</button>}
        </footer>
      </div>
    </div>,
    document.body,
  );
}
