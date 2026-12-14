import { useEffect, useRef, useState, type ReactNode } from 'react';
import { ChevronDown } from 'lucide-react';
import { useSetupMode } from '@/lib/setupMode';

type DisclosureSectionProps = {
  /** Stable id base for the toggle and content elements. */
  id: string;
  title: string;
  description?: ReactNode;
  /** Compact status shown on the closed header, e.g. «۲ مورد تکمیل شده». */
  summary?: ReactNode;
  defaultOpen?: boolean;
  /**
   * Opens the section automatically when a field inside it reports an error, so a hidden
   * field's message is never invisible. Only the false→true transition (or an initial
   * `true`) opens it; a persistent error does not fight an operator who closed the section.
   */
  hasError?: boolean;
  children: ReactNode;
};

/**
 * The shared «اطلاعات تکمیلی» (progressive disclosure) block for the Vendor business forms.
 *
 * Only OPTIONAL fields belong inside: legal, security and required fields stay visible in
 * the main flow. Children stay mounted while collapsed (`hidden`), so every value —
 * controlled or not — survives opening and closing the section; collapse only removes the
 * whitespace from the initial view.
 */
export function DisclosureSection({ id, title, description, summary, defaultOpen = false, hasError = false, children }: DisclosureSectionProps) {
  const contentId = `${id}-content`;
  const titleId = `${id}-title`;
  const descriptionId = `${id}-description`;
  const summaryId = `${id}-summary`;
  // Inside the setup wizard (PR-D): Advanced opens the optional block, Quick keeps it out of the
  // way. Outside the wizard `mode` is null and the PR-C behaviour is unchanged.
  const mode = useSetupMode();
  const [open, setOpen] = useState(defaultOpen || hasError || mode === 'advanced');

  useEffect(() => {
    if (hasError) {
      setOpen(true);
      setRevealedByError(true);
    }
  }, [hasError]);

  // An explicit mode switch re-applies that mode's default; a later manual toggle still wins.
  const previousMode = useRef(mode);
  useEffect(() => {
    if (previousMode.current === mode) return;
    previousMode.current = mode;
    setRevealedByError(false);
    if (mode !== null) setOpen(mode === 'advanced' || hasError);
  }, [mode, hasError]);

  // Quick mode shows essentials only. Children stay mounted (values survive, nothing is lost), and a
  // field error still reveals the section so a hidden field's message is never invisible.
  // Error-revealed visibility is retained while the operator corrects the field (the field error
  // clears on the first keystroke); it ends on an explicit collapse or a mode switch.
  const [revealedByError, setRevealedByError] = useState(hasError);
  const quickHidden = mode === 'quick' && !hasError && !revealedByError;

  return (
    <section aria-labelledby={titleId} dir="rtl" hidden={quickHidden} data-setup-mode={mode ?? undefined}
      className="min-w-0 rounded-md border border-border">
      <h3 className="m-0">
        <button
          type="button"
          id={titleId}
          aria-expanded={open}
          aria-controls={contentId}
          className="flex w-full flex-wrap items-center gap-2 rounded-md px-3 py-2.5 text-start text-sm font-semibold text-[#193b57] outline-none hover:bg-muted/50 focus-visible:ring-2 focus-visible:ring-ring/50 sm:px-4"
          onClick={() => {
            if (open) setRevealedByError(false);
            setOpen(current => !current);
          }}
        >
          <ChevronDown
            size={16}
            aria-hidden="true"
            className={'shrink-0 transition-transform ' + (open ? 'rotate-180' : '')}
          />
          <span className="min-w-0 flex-1">{title}</span>
          {summary && !open && (
            <span id={summaryId} className="text-xs font-normal text-muted-foreground">{summary}</span>
          )}
          {hasError && (
            <span className="rounded-full bg-destructive/10 px-2 py-0.5 text-xs font-normal text-destructive">خطا</span>
          )}
        </button>
      </h3>
      {description && (
        <p id={descriptionId} className="border-t border-border px-3 py-2 text-xs leading-6 text-muted-foreground sm:px-4">
          {description}
        </p>
      )}
      <div id={contentId} hidden={!open} className="space-y-4 border-t border-border px-3 py-3 sm:px-4 sm:py-4">
        {children}
      </div>
    </section>
  );
}
