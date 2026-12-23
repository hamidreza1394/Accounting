import { duplicated, faNumber, levelSum, limits, newKey, type Attribute } from '../model';
import { accent, Headings, KindSegment, RemoveButton, Section, Stepper, Switch } from './controls';
import type { SectionProps } from './LayersSection';
import { inventoryCopy } from '../copy';

const shownItems = 5;

export function AttributesSection({ settings, onChange, readOnly, lockedIds, onOpen }: Omit<SectionProps, 'locked'> & { lockedIds: string[]; onOpen: (key: string) => void }) {
  const update = (key: string, patch: Partial<Attribute>) =>
    onChange({ ...settings, attributes: settings.attributes.map((item) => (item.key === key ? { ...item, ...patch } : item)) });

  return (
    <Section id="attrs" icon="tag" title={inventoryCopy.attributes.title} subtitle={inventoryCopy.attributes.subtitle} count={inventoryCopy.attributes.count(faNumber(settings.attributes.length), faNumber(limits.attributes))}>
      {settings.attributes.length === 0 ? (
        <p className="sub">{inventoryCopy.attributes.empty}</p>
      ) : (
        <Headings grid="attrs" names={inventoryCopy.attributes.headings} />
      )}
      <ol className="stack" aria-label={inventoryCopy.attributes.list}>
        {settings.attributes.map((attribute, i) => {
          const number = faNumber(i + 1);
          // Each attribute is frozen on its own, once an item variant uses it.
          const frozen = readOnly || (attribute.id !== null && lockedIds.includes(attribute.id));
          const tree = attribute.isTree;
          const items = tree ? attribute.levels : attribute.values;
          const minLength = tree ? Math.max(1, levelSum(attribute.levels)) : 1;
          return (
            <li key={attribute.key} className="row cols attrs" data-c={accent(i)}>
              <span className="num" aria-hidden="true">{number}</span>
              <div className="grow">
                <input
                  type="text"
                  aria-label={inventoryCopy.attributes.nameLabel(number)}
                  aria-invalid={!attribute.title.trim() || duplicated(settings.attributes.map((item) => item.title), attribute.title)}
                  placeholder={inventoryCopy.attributes.namePlaceholder}
                  maxLength={limits.title}
                  readOnly={readOnly}
                  value={attribute.title}
                  onChange={(event) => update(attribute.key, { title: event.target.value })}
                />
              </div>
              <div className="kind">
                {tree ? (
                  <span className="sub">{inventoryCopy.attributes.kindPerLevel}</span>
                ) : (
                  <KindSegment label={inventoryCopy.attributes.kindLabel(number)} value={attribute.kind} disabled={frozen} onChange={(kind) => update(attribute.key, { kind })} />
                )}
              </div>
              <Stepper label={inventoryCopy.attributes.lengthLabel(number)} value={attribute.length} min={minLength} max={limits.attributeLength} disabled={frozen} onChange={(length) => update(attribute.key, { length })} />
              <Switch
                label={inventoryCopy.attributes.treeSwitch(number)}
                checked={tree}
                disabled={frozen}
                onChange={(isTree) =>
                  update(attribute.key, { isTree, length: isTree ? Math.max(attribute.length, levelSum(attribute.levels)) : attribute.length })
                }
              />
              <div className="items grow">
                <button type="button" className={tree ? 'edit tree' : 'edit'} onClick={() => onOpen(attribute.key)}>
                  {tree ? (items.length ? inventoryCopy.attributes.editTree : inventoryCopy.attributes.defineTree) : inventoryCopy.attributes.values(faNumber(items.length))}
                </button>
                {items.slice(0, shownItems).map((item, index) => (
                  <span key={item.key} className="items">
                    {tree && index > 0 ? <span aria-hidden="true" className="arrow">‹</span> : null}
                    <span className={tree ? 'tag tree' : 'tag'}>{item.title || inventoryCopy.common.untitled}</span>
                  </span>
                ))}
                {items.length === 0 ? <span className="mini">{tree ? inventoryCopy.attributes.noLevels : inventoryCopy.attributes.noValues}</span> : null}
                {items.length > shownItems ? <span className="mini">+{faNumber(items.length - shownItems)}</span> : null}
              </div>
              <RemoveButton
                label={inventoryCopy.attributes.removeLabel(number)}
                disabled={frozen}
                onClick={() => onChange({ ...settings, attributes: settings.attributes.filter((item) => item.key !== attribute.key) })}
              />
            </li>
          );
        })}
      </ol>
      <button
        type="button"
        className="add"
        disabled={readOnly || settings.attributes.length >= limits.attributes}
        onClick={() =>
          onChange({
            ...settings,
            attributes: [...settings.attributes, { key: newKey(), id: null, title: '', kind: 'numeric', length: 2, isTree: false, values: [], levels: [] }],
          })
        }
      >
        {inventoryCopy.attributes.add}
      </button>
    </Section>
  );
}
