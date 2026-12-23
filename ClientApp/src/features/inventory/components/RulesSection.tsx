import type { Rules } from '../model';
import { Section, Switch } from './controls';
import type { SectionProps } from './LayersSection';

type Rule = { key: keyof Rules; label: string; hint: string };

const codeRules: readonly Rule[] = [
  { key: 'allowManualCode', label: 'اجازه ورود دستی کد', hint: 'کاربر می‌تواند کد خودکار را تغییر دهد.' },
  { key: 'lastLayerOnly', label: 'کالا فقط روی آخرین لایه تعریف شود', hint: 'در لایه‌های بالاتر فقط گروه تعریف می‌شود.' },
];
const nameRules: readonly Rule[] = [
  { key: 'uniqueName', label: 'نام فارسی کالا تکراری نباشد', hint: 'از ثبت دو کالا با نام فارسی یکسان جلوگیری می‌شود.' },
  { key: 'uniqueLatinName', label: 'نام انگلیسی کالا تکراری نباشد', hint: 'از ثبت دو کالا با نام انگلیسی یکسان جلوگیری می‌شود.' },
  { key: 'allowRenameWithTransactions', label: 'تغییر نام کالای دارای گردش مجاز است', hint: 'کد کالا ثابت می‌ماند و فقط نام اصلاح می‌شود.' },
];
const separators = [
  { value: '-', label: 'خط تیره (-)' },
  { value: '.', label: 'نقطه (.)' },
  { value: '/', label: 'ممیز (/)' },
  { value: '', label: 'بدون جداکننده' },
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
    <Section id="rules" icon="sliders" title="قواعد کدگذاری" subtitle="حرف فارسی در کد مجاز نیست؛ حروف کوچک و بزرگ انگلیسی یکی حساب می‌شوند.">
      <div className="rules">
        <div className="rule-box">
          <h3>قواعد کد</h3>
          <div className="rule">
            <div>
              <b className="block">جداکننده بخش‌ها</b>
              <span className="sub">بین لایه‌های کد</span>
            </div>
            <div className="pick">
              <select aria-label="جداکننده بخش‌ها" value={settings.separator} disabled={readOnly || locked} onChange={(event) => onChange({ ...settings, separator: event.target.value })}>
                {separators.map((item) => (
                  <option key={item.value} value={item.value}>{item.label}</option>
                ))}
              </select>
            </div>
          </div>
          {codeRules.map(toggle)}
        </div>
        <div className="rule-box">
          <h3>قواعد نام کالا</h3>
          {nameRules.map(toggle)}
        </div>
      </div>
    </Section>
  );
}
