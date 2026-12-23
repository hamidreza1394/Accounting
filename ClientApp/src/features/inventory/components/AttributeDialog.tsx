import { useEffect, useId, useLayoutEffect, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { attributeErrors, codeError, duplicated, faNumber, kindLabel, levelSum, limits, newKey, normalizeCode, sampleCode, type Attribute, type AttributeValue, type Layer } from '../model';
import { accent, Icon, KindSegment, RemoveButton, Stepper } from './controls';
import { inventoryCopy } from '../copy';

const focusable = 'button:not([disabled]), input:not([disabled]), select:not([disabled])';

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
  // The dialog belongs to its workspace tab: inside the pane it is hidden with the page, and its draft stays.
  const anchorRef = useRef<HTMLSpanElement>(null);
  const [host, setHost] = useState<HTMLElement | null>(null);
  useLayoutEffect(() => {
    setHost(anchorRef.current?.closest<HTMLElement>('[data-tab-pane]') ?? document.body);
  }, []);

  useEffect(() => {
    if (!host) return undefined;
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    dialogRef.current?.focus();
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key === 'Escape' && !host.hidden) cancelRef.current();
    };
    document.addEventListener('keydown', onKeyDown);
    // The shell focuses the page heading when the tab comes back; take the focus back into the modal after that.
    let refocus: number | undefined;
    const observer = new MutationObserver(() => {
      if (!host.hidden) refocus = window.setTimeout(() => dialogRef.current?.focus(), 0);
    });
    observer.observe(host, { attributes: true, attributeFilter: ['hidden'] });
    return () => {
      observer.disconnect();
      window.clearTimeout(refocus);
      document.removeEventListener('keydown', onKeyDown);
      if (opener?.isConnected) opener.focus();
    };
  }, [host]);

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
  const title = attribute.title.trim() || inventoryCopy.dialog.untitled;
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

  let addText: string = tree ? inventoryCopy.dialog.addLevel : inventoryCopy.dialog.addValue;
  if (tree && frozen) addText = inventoryCopy.dialog.structureLocked;
  else if (count >= max) addText = tree ? inventoryCopy.dialog.maxLevels : inventoryCopy.dialog.maxValues(faNumber(max));
  else if (tree && room < 1) addText = inventoryCopy.dialog.codeFull;

  const dialog = (
    <div className="inv veil">
      <div ref={dialogRef} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} onKeyDown={trapFocus} className="dialog">
        <header className="dialog-head">
          <span className="dialog-icon"><Icon name="tree" size={23} /></span>
          <div>
            <h2 id={titleId}>{tree ? inventoryCopy.dialog.treeTitle(title) : inventoryCopy.dialog.valuesTitle(title)}</h2>
            <p>
              {tree
                ? inventoryCopy.dialog.treeHint
                : inventoryCopy.dialog.valuesHint(kindLabel[attribute.kind], faNumber(attribute.length))}
            </p>
          </div>
          <span className="glass">{tree ? inventoryCopy.dialog.levelCount(faNumber(count), faNumber(max)) : inventoryCopy.dialog.valueCount(faNumber(count))}</span>
          <button type="button" className="glassbtn square" aria-label={inventoryCopy.dialog.close} onClick={onCancel}>×</button>
        </header>

        <div className="dialog-body">
          <div className="stack">
            {tree ? (
              <div className="path">
                <div className="items">
                  {attribute.levels.map((level, i) => (
                    <span key={level.key} className="items">
                      {i > 0 ? <span aria-hidden="true" className="arrow">‹</span> : null}
                      <span className="tag tree">{level.title.trim() || inventoryCopy.dialog.levelName(faNumber(i + 1))}</span>
                    </span>
                  ))}
                </div>
                <span className="sub">{inventoryCopy.dialog.totalLength} <b>{inventoryCopy.dialog.ofLength(faNumber(levelSum(attribute.levels)), faNumber(attribute.length))}</b></span>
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
                        aria-label={inventoryCopy.dialog.levelTitleLabel(faNumber(i + 1))}
                        aria-invalid={!level.title.trim() || duplicated(attribute.levels.map((item) => item.title), level.title)}
                        placeholder={inventoryCopy.dialog.levelTitlePlaceholder(faNumber(i + 1))}
                        maxLength={limits.title}
                        readOnly={readOnly}
                        value={level.title}
                        onChange={(event) => setLevel(level.key, { title: event.target.value })}
                      />
                      <KindSegment label={inventoryCopy.dialog.levelKindLabel(faNumber(i + 1))} value={level.kind} disabled={frozen} onChange={(kind) => setLevel(level.key, { kind })} />
                      <Stepper label={inventoryCopy.dialog.levelLengthLabel(faNumber(i + 1))} value={level.length} min={1} max={level.length + room} disabled={frozen} onChange={(length) => setLevel(level.key, { length })} />
                      <RemoveButton label={inventoryCopy.dialog.removeLevel(faNumber(i + 1))} disabled={frozen} onClick={() => remove({ ...attribute, levels: attribute.levels.filter((item) => item.key !== level.key) })} />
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
                        aria-label={inventoryCopy.dialog.valueTitleLabel(faNumber(i + 1))}
                        aria-invalid={!value.title.trim() || duplicated(attribute.values.map((item) => item.title), value.title)}
                        placeholder={inventoryCopy.dialog.valueTitlePlaceholder}
                        maxLength={limits.title}
                        readOnly={readOnly}
                        value={value.title}
                        onChange={(event) => setValue(value.key, { title: event.target.value })}
                      />
                      <input
                        type="text"
                        className="code"
                        dir="ltr"
                        aria-label={inventoryCopy.dialog.valueCodeLabel(faNumber(i + 1))}
                        aria-invalid={codeError(value.code, attribute.kind, attribute.length) !== '' || duplicated(attribute.values.map((item) => item.code), value.code)}
                        placeholder={inventoryCopy.dialog.codePlaceholder}
                        readOnly={readOnly || saved}
                        value={value.code}
                        onChange={(event) => setValue(value.key, { code: normalizeCode(event.target.value) })}
                      />
                      <RemoveButton label={inventoryCopy.dialog.removeValue(faNumber(i + 1))} disabled={readOnly || saved} onClick={() => remove({ ...attribute, values: attribute.values.filter((item) => item.key !== value.key) })} />
                    </div>
                  );
                })}
            <button type="button" className="add" disabled={readOnly || full} onClick={add}>{addText}</button>
          </div>
        </div>

        <footer className="dialog-foot">
          {error && !readOnly ? <span role="alert">{error}</span> : null}
          <button type="button" className="ghost" onClick={onCancel}>{readOnly ? inventoryCopy.dialog.closeReadOnly : inventoryCopy.common.cancel}</button>
          {readOnly ? null : <button type="button" className="primary" disabled={error !== ''} onClick={onConfirm}>{inventoryCopy.dialog.confirm}</button>}
        </footer>
      </div>
    </div>
  );

  return (
    <>
      <span ref={anchorRef} hidden />
      {host ? createPortal(dialog, host) : null}
    </>
  );
}
