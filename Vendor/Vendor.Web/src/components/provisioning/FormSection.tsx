import type { ReactNode } from 'react';
import { Check } from 'lucide-react';
import { toPersianDigits } from '@/lib/persian';

export type SectionStatus = 'complete' | 'incomplete' | 'error';

export type SectionSummary = {
  id: string;
  title: string;
  status: SectionStatus;
};

const statusText: Record<SectionStatus, string> = {
  complete: 'کامل',
  incomplete: 'ناقص',
  error: 'نیازمند اصلاح',
};

type FormSectionProps = {
  id: string;
  step: number;
  title: string;
  description: string;
  status: SectionStatus;
  children: ReactNode;
};

/** One numbered card of the provisioning form. The heading is focusable so the step list can jump to it. */
export function FormSection({ id, step, title, description, status, children }: FormSectionProps) {
  const headingId = `${id}-title`;
  return <section id={id} aria-labelledby={headingId} className="fn-form-section" data-status={status}>
    <header className="fn-form-section-header">
      <span className="fn-step-badge" data-status={status} aria-hidden="true">
        {status === 'complete' ? <Check className="size-4 stroke-[3]" /> : toPersianDigits(step)}
      </span>
      <div className="min-w-0 flex-1">
        <h3 id={headingId} tabIndex={-1} className="fn-form-section-title">{title}</h3>
        <p className="fn-form-section-description">{description}</p>
      </div>
      <span className="fn-section-status" data-status={status}>{statusText[status]}</span>
    </header>
    <div className="fn-form-section-body">{children}</div>
  </section>;
}

type StepsProps = {
  sections: readonly SectionSummary[];
};

/**
 * Compact progress list. The current step is the first section that is not complete; each item jumps
 * to its section heading. Status is also given in text, never by colour alone.
 */
export function ProvisioningSteps({ sections }: StepsProps) {
  const completed = sections.filter(section => section.status === 'complete').length;
  const currentIndex = sections.findIndex(section => section.status !== 'complete');
  return <nav aria-label="مراحل تنظیم راه‌اندازی" className="fn-steps">
    <p className="fn-steps-summary" aria-live="polite">
      {toPersianDigits(completed)} از {toPersianDigits(sections.length)} بخش کامل است
    </p>
    <ol className="fn-steps-list">
      {sections.map((section, index) => <li key={section.id}>
        <a href={`#${section.id}`} className="fn-steps-item" data-status={section.status}
          aria-current={index === currentIndex ? 'step' : undefined}
          onClick={event => {
            event.preventDefault();
            const heading = document.getElementById(`${section.id}-title`);
            heading?.focus();
            if (heading && typeof heading.scrollIntoView === 'function') heading.scrollIntoView({ block: 'start', behavior: 'smooth' });
          }}>
          <span className="fn-step-badge" data-status={section.status} aria-hidden="true">
            {section.status === 'complete' ? <Check className="size-3.5 stroke-[3]" /> : toPersianDigits(index + 1)}
          </span>
          <span className="min-w-0">
            <span className="block truncate font-medium">{section.title}</span>
            <span className="block text-xs text-muted-foreground">{statusText[section.status]}</span>
          </span>
        </a>
      </li>)}
    </ol>
  </nav>;
}
