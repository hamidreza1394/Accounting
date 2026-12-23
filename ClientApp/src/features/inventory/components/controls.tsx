import type { ReactNode } from 'react';
import { faNumber, kindLabel, type CodeKind } from '../model';

/** Row accents, cycled; literal class names so Tailwind generates them. */
export const accents = [
  { badge: 'bg-navy', edge: 'border-s-navy', digits: 'text-navy border-t-navy' },
  { badge: 'bg-azure', edge: 'border-s-azure', digits: 'text-azure border-t-azure' },
  { badge: 'bg-teal-deep', edge: 'border-s-teal-deep', digits: 'text-teal-deep border-t-teal-deep' },
  { badge: 'bg-steel', edge: 'border-s-steel', digits: 'text-steel border-t-steel' },
] as const;

export const accent = (index: number) => accents[index % accents.length] ?? accents[0];

export const inputClass =
  'h-12 w-full min-w-0 rounded-xl border border-line bg-white px-3 font-bold text-ink outline-none transition-colors ' +
  'hover:border-teal focus-visible:ring-3 focus-visible:ring-teal-deep read-only:bg-cool ' +
  'aria-invalid:border-danger aria-invalid:bg-danger-soft';

export const addClass =
  'h-12 w-full rounded-2xl border-2 border-dashed border-teal/60 bg-teal-soft/50 font-extrabold text-teal-deep ' +
  'hover:bg-teal-soft focus-visible:ring-3 focus-visible:ring-teal-deep outline-none ' +
  'disabled:cursor-not-allowed disabled:opacity-50';

const stepButton =
  'size-11 bg-teal-soft text-lg font-bold text-teal-deep outline-none focus-visible:ring-3 focus-visible:ring-inset ' +
  'focus-visible:ring-teal-deep disabled:cursor-not-allowed disabled:opacity-40';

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
  return (
    <div role="group" aria-label={label} className="inline-flex w-fit items-center overflow-hidden rounded-xl border border-line bg-white">
      <button type="button" className={stepButton} aria-label={`کاهش ${label}`} disabled={disabled || value <= min} onClick={() => onChange(value - 1)}>
        −
      </button>
      <output className="w-10 text-center font-extrabold tabular-nums">{faNumber(value)}</output>
      <button type="button" className={stepButton} aria-label={`افزایش ${label}`} disabled={disabled || value >= max} onClick={() => onChange(value + 1)}>
        +
      </button>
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
    <div role="group" aria-label={label} className="flex w-full gap-1 rounded-xl border border-line bg-cool p-1">
      {kinds.map((kind) => (
        <button
          key={kind}
          type="button"
          aria-pressed={value === kind}
          disabled={disabled}
          onClick={() => onChange(kind)}
          className={
            'h-9 flex-1 whitespace-nowrap rounded-lg px-2 text-xs font-bold outline-none focus-visible:ring-3 focus-visible:ring-teal-deep ' +
            'disabled:cursor-not-allowed ' +
            (value === kind ? 'bg-teal-deep text-white disabled:opacity-60' : 'text-sub hover:bg-white disabled:opacity-40')
          }
        >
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
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      disabled={disabled}
      onClick={() => onChange(!checked)}
      className={
        'relative h-6 w-11 shrink-0 rounded-full outline-none transition-colors focus-visible:ring-3 focus-visible:ring-teal-deep ' +
        'focus-visible:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-40 ' +
        (checked ? 'bg-teal-deep' : 'bg-faint')
      }
    >
      <span
        aria-hidden="true"
        className={'absolute top-[3px] size-[18px] rounded-full bg-white transition-[inset-inline-start] motion-reduce:transition-none ' + (checked ? 'start-[23px]' : 'start-[3px]')}
      />
    </button>
  );
}

export function RemoveButton({ label, disabled = false, onClick }: { label: string; disabled?: boolean; onClick: () => void }) {
  return (
    <button
      type="button"
      aria-label={label}
      disabled={disabled}
      onClick={onClick}
      className="size-11 shrink-0 rounded-xl border border-danger/25 bg-white text-xl text-danger outline-none hover:bg-danger-soft focus-visible:ring-3 focus-visible:ring-danger disabled:cursor-not-allowed disabled:opacity-40"
    >
      ×
    </button>
  );
}

export function Section({ id, title, subtitle, count, children }: { id: string; title: string; subtitle: string; count?: string; children: ReactNode }) {
  return (
    <section id={id} aria-labelledby={`${id}-title`} className="scroll-mt-4 overflow-hidden rounded-3xl border border-line bg-white shadow-sm">
      <header className="flex flex-wrap items-center gap-3 border-b border-line bg-wash-top px-6 py-4">
        <div>
          <h2 id={`${id}-title`} className="text-lg font-extrabold text-title">{title}</h2>
          <p className="text-sm text-sub">{subtitle}</p>
        </div>
        {count ? <span className="ms-auto rounded-full border border-teal/30 bg-teal-soft px-3 py-1 text-sm font-bold text-teal-deep">{count}</span> : null}
      </header>
      <div className="flex flex-col gap-3 p-4 sm:p-5">{children}</div>
    </section>
  );
}
