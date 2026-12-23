import { useEffect, useRef, type ReactNode } from 'react';
import { faNumber, kindLabel, type CodeKind } from '../model';
import { inventoryCopy } from '../copy';

/** Row accent: one of the ten named colours of `styles/inventory-settings.css`. */
export const accent = (index: number): string => String(index % 10);

const iconPaths = {
  box: <><path d="M12 3 4 7v10l8 4 8-4V7l-8-4z" /><path d="m4 7 8 4 8-4M12 11v10" /></>,
  layers: <><path d="M12 3 3 8l9 5 9-5-9-5z" /><path d="m3 13 9 5 9-5" /></>,
  tag: <><path d="M4 4h7l9 9-7 7-9-9V4z" /><circle cx="8.5" cy="8.5" r="1.5" /></>,
  sliders: <><path d="M4 7h10M18 7h2M4 17h4M12 17h8" /><circle cx="16" cy="7" r="2" /><circle cx="10" cy="17" r="2" /></>,
  tree: <><rect x="14" y="3" width="7" height="5" rx="1.5" /><rect x="3" y="10" width="7" height="5" rx="1.5" /><rect x="3" y="17" width="7" height="5" rx="1.5" /><path d="M17 8v11.5h-7M17 12.5h-7" /></>,
} as const;

export type IconName = keyof typeof iconPaths;

export function Icon({ name, size = 22 }: { name: IconName; size?: number }) {
  return (
    <svg aria-hidden="true" width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      {iconPaths[name]}
    </svg>
  );
}

export function Stepper({
  label,
  value,
  min,
  max,
  disabled = false,
  onChange,
}: {
  /** What the number is, for the accessible names of the buttons. */
  label: string;
  value: number;
  min: number;
  max: number;
  disabled?: boolean;
  onChange: (value: number) => void;
}) {
  const group = useRef<HTMLDivElement>(null);
  const pressed = useRef(false);
  // A button that reaches its bound is disabled and would drop the keyboard focus; the other one takes it.
  useEffect(() => {
    if (!pressed.current) return;
    pressed.current = false;
    const [less, more] = group.current?.querySelectorAll('button') ?? [];
    if (value <= min) more?.focus();
    else if (value >= max) less?.focus();
  }, [value, min, max]);
  const step = (next: number) => {
    pressed.current = true;
    onChange(next);
  };

  return (
    <div ref={group} role="group" aria-label={label} className="step">
      <button type="button" aria-label={inventoryCopy.stepper.decrease(label)} disabled={disabled || value <= min} onClick={() => step(value - 1)}>−</button>
      <output>{faNumber(value)}</output>
      <button type="button" aria-label={inventoryCopy.stepper.increase(label)} disabled={disabled || value >= max} onClick={() => step(value + 1)}>+</button>
    </div>
  );
}

const kinds: readonly CodeKind[] = ['numeric', 'alpha', 'alphanumeric'];

export function KindSegment({
  label,
  value,
  disabled = false,
  onChange,
}: {
  label: string;
  value: CodeKind;
  disabled?: boolean;
  onChange: (value: CodeKind) => void;
}) {
  return (
    <div role="group" aria-label={label} className="seg">
      {kinds.map((kind) => (
        <button key={kind} type="button" aria-pressed={value === kind} disabled={disabled} onClick={() => onChange(kind)}>
          {kindLabel[kind]}
        </button>
      ))}
    </div>
  );
}

export function Switch({
  label,
  checked,
  disabled = false,
  onChange,
}: {
  label: string;
  checked: boolean;
  disabled?: boolean;
  onChange: (checked: boolean) => void;
}) {
  return <button type="button" role="switch" aria-checked={checked} aria-label={label} disabled={disabled} onClick={() => onChange(!checked)} className="switch" />;
}

export function RemoveButton({ label, disabled = false, onClick }: { label: string; disabled?: boolean; onClick: () => void }) {
  return <button type="button" className="del" aria-label={label} disabled={disabled} onClick={onClick}>×</button>;
}

/** Whether the system assigns the next code of a part, or the user types it. */
export function AutoBadge({ automatic }: { automatic: boolean }) {
  return <span className={`badge ${automatic ? 'auto' : 'manual'}`}>{automatic ? inventoryCopy.badge.automatic : inventoryCopy.badge.manual}</span>;
}

/** Column headings of the wide layout; every control carries its own accessible name. */
export function Headings({ grid, names }: { grid: 'layers' | 'attrs'; names: readonly string[] }) {
  return <div className="th-wrap" aria-hidden="true"><div className={`cols ${grid} th`}>{names.map((name) => <span key={name}>{name}</span>)}</div></div>;
}

export function Section({ id, icon, title, subtitle, count, children }: { id: string; icon: IconName; title: string; subtitle: string; count?: string; children: ReactNode }) {
  return (
    <section id={id} aria-labelledby={`${id}-title`} className="card">
      <header className="head">
        <span className="ico"><Icon name={icon} /></span>
        <div>
          <h2 id={`${id}-title`}>{title}</h2>
          <div className="sub">{subtitle}</div>
        </div>
        {count ? <span className="pill">{count}</span> : null}
      </header>
      <div className="body"><div className="stack">{children}</div></div>
    </section>
  );
}
