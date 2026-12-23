import type { Rules } from '../model';
import { Section, Switch } from './controls';
import type { SectionProps } from './LayersSection';
import { inventoryCopy } from '../copy';

type Rule = { key: keyof Rules; label: string; hint: string };

const codeRules: readonly Rule[] = [
  { key: 'allowManualCode', ...inventoryCopy.rules.allowManualCode },
  { key: 'lastLayerOnly', ...inventoryCopy.rules.lastLayerOnly },
];
const nameRules: readonly Rule[] = [
  { key: 'uniqueName', ...inventoryCopy.rules.uniqueName },
  { key: 'uniqueLatinName', ...inventoryCopy.rules.uniqueLatinName },
  { key: 'allowRenameWithTransactions', ...inventoryCopy.rules.allowRename },
];
const separators = [
  { value: '-', label: inventoryCopy.rules.separators.dash },
  { value: '.', label: inventoryCopy.rules.separators.dot },
  { value: '/', label: inventoryCopy.rules.separators.slash },
  { value: '', label: inventoryCopy.rules.separators.none },
];

export function RulesSection({ settings, onChange, readOnly, locked }: SectionProps) {
  const toggle = (rule: Rule) => (
    <div key={rule.key} className="rule">
      <div>
        <b className="block">{rule.label}</b>
        <span className="sub">{rule.hint}</span>
      </div>
      <Switch
        label={rule.label}
        checked={settings.rules[rule.key]}
        disabled={readOnly}
        onChange={(value) => onChange({ ...settings, rules: { ...settings.rules, [rule.key]: value } })}
      />
    </div>
  );

  return (
    <Section id="rules" icon="sliders" title={inventoryCopy.rules.title} subtitle={inventoryCopy.rules.subtitle}>
      <div className="rules">
        <div className="rule-box">
          <h3>{inventoryCopy.rules.codeGroup}</h3>
          <div className="rule">
            <div>
              <b className="block">{inventoryCopy.rules.separator}</b>
              <span className="sub">{inventoryCopy.rules.separatorHint}</span>
            </div>
            <div className="pick">
              <select aria-label={inventoryCopy.rules.separator} value={settings.separator} disabled={readOnly || locked} onChange={(event) => onChange({ ...settings, separator: event.target.value })}>
                {separators.map((item) => (
                  <option key={item.value} value={item.value}>{item.label}</option>
                ))}
              </select>
            </div>
          </div>
          {codeRules.map(toggle)}
        </div>
        <div className="rule-box">
          <h3>{inventoryCopy.rules.nameGroup}</h3>
          {nameRules.map(toggle)}
        </div>
      </div>
    </Section>
  );
}
