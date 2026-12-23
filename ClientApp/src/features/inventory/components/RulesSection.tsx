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
    <li key={rule.key} className="flex items-center gap-3 border-t border-line px-4 py-3">
      <span className="flex-1">
        <b className="block">{rule.label}</b>
        <span className="text-sm text-sub">{rule.hint}</span>
      </span>
      <Switch
        label={rule.label}
        checked={settings.rules[rule.key]}
        disabled={readOnly}
        onChange={(value) => onChange({ ...settings, rules: { ...settings.rules, [rule.key]: value } })}
      />
    </li>
  );

  return (
    <Section id="rules" title="قواعد کدگذاری" subtitle="حرف فارسی در کد مجاز نیست؛ حروف کوچک و بزرگ انگلیسی یکی حساب می‌شوند.">
      <div className="grid items-start gap-3 md:grid-cols-2">
        <div className="overflow-hidden rounded-2xl border border-line">
          <h3 className="bg-teal-soft px-4 py-2 text-sm font-bold text-teal-deep">قواعد کد</h3>
          <ul>
            <li className="flex flex-wrap items-center gap-3 border-t border-line px-4 py-3">
              <span className="flex-1">
                <b className="block">جداکننده بخش‌ها</b>
                <span className="text-sm text-sub">بین لایه‌های کد</span>
              </span>
              <select
                aria-label="جداکننده بخش‌ها"
                className="h-11 rounded-xl border border-line bg-white px-3 outline-none focus-visible:ring-3 focus-visible:ring-teal-deep disabled:opacity-50"
                value={settings.separator}
                disabled={readOnly || locked}
                onChange={(event) => onChange({ ...settings, separator: event.target.value })}
              >
                {separators.map((item) => (
                  <option key={item.value} value={item.value}>{item.label}</option>
                ))}
              </select>
            </li>
            {codeRules.map(toggle)}
          </ul>
        </div>
        <div className="overflow-hidden rounded-2xl border border-line">
          <h3 className="bg-teal-soft px-4 py-2 text-sm font-bold text-teal-deep">قواعد نام کالا</h3>
          <ul>{nameRules.map(toggle)}</ul>
        </div>
      </div>
    </Section>
  );
}
