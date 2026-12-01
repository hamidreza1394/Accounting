import { useEffect, useId, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
import 'react-day-picker/style.css';
import { CalendarCheck, CalendarDays } from 'lucide-react';
import { cn } from 'cn';
import { JalaliDayPicker } from '@/components/ui/jalaliDayPicker';
import { formatJalaliLong, formatJalaliNumeric, isoToLocalDate, localDateToIso } from '@/lib/jalali';

/**
 * Persian (Jalali) date field for Vendor forms, adapted from ClientApp `ui/JalaliDateField` (D-049, D-068).
 * The value is always a Gregorian ISO calendar date (`yyyy-MM-dd`) or `''`; the Jalali calendar is only
 * presentation. No time and no time zone are involved. Never use a native `<input type="date">` instead:
 * it shows the browser's Gregorian calendar.
 *
 * The popup is a small in-place disclosure (not a portal/floating library) to keep the lazy form chunk
 * light: Escape and an outside click close it and focus returns to the trigger; it opens upwards when
 * there is not enough room below.
 */
export type JalaliDateFieldProps = {
  value: string;
  onChange: (value: string) => void;
  /** Earliest / latest selectable day (ISO); days outside are disabled. */
  min?: string | undefined;
  max?: string | undefined;
  placeholder?: string;
  disabled?: boolean;
  id?: string;
  'aria-describedby'?: string;
  'aria-invalid'?: boolean;
  required?: boolean;
  className?: string;
};

const FIRST_MONTH = new Date(1990, 0, 1);
const LAST_MONTH = new Date(2080, 11, 1);
const POPUP_HEIGHT_ESTIMATE = 400;

export function JalaliDateField({
  value,
  onChange,
  min,
  max,
  placeholder = 'انتخاب تاریخ',
  disabled = false,
  className,
  required,
  ...aria
}: JalaliDateFieldProps) {
  const [open, setOpen] = useState(false);
  const [openUpwards, setOpenUpwards] = useState(false);
  const wrapperRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const titleId = useId();
  const valueId = useId();
  const popupId = useId();
  const selected = value ? isoToLocalDate(value) : undefined;
  const minDate = min ? isoToLocalDate(min) : undefined;
  const maxDate = max ? isoToLocalDate(max) : undefined;
  const [month, setMonth] = useState<Date>(() => selected ?? new Date());

  function close(returnFocus: boolean) {
    setOpen(false);
    if (returnFocus) triggerRef.current?.focus();
  }

  function toggle() {
    if (open) {
      close(false);
      return;
    }
    setMonth(selected ?? minDate ?? new Date());
    const rect = triggerRef.current?.getBoundingClientRect();
    const spaceBelow = rect ? window.innerHeight - rect.bottom : POPUP_HEIGHT_ESTIMATE;
    setOpenUpwards(Boolean(rect) && spaceBelow < POPUP_HEIGHT_ESTIMATE && rect!.top > spaceBelow);
    setOpen(true);
  }

  useEffect(() => {
    if (!open) return undefined;
    function onPointerDown(event: PointerEvent) {
      if (wrapperRef.current && !wrapperRef.current.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  useEffect(() => {
    if (disabled) setOpen(false);
  }, [disabled]);

  function onPopupKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close(true);
    }
  }

  const today = new Date();
  today.setHours(12, 0, 0, 0);

  return (
    <div ref={wrapperRef} className="fn-date-field">
      <button
        ref={triggerRef}
        type="button"
        disabled={disabled}
        id={aria.id}
        onClick={toggle}
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? popupId : undefined}
        // The accessible name comes from the field label; the chosen day is part of the description.
        aria-describedby={[valueId, aria['aria-describedby']].filter(Boolean).join(' ')}
        aria-invalid={aria['aria-invalid']}
        aria-required={required}
        data-slot="jalali-date-trigger"
        className={cn('fn-input fn-date-trigger', !selected && 'fn-date-trigger-empty', className)}
      >
        <CalendarDays className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
        <span id={valueId} className="min-w-0 flex-1 truncate text-start">
          {selected ? formatJalaliLong(value) : placeholder}
        </span>
        {selected ? <span className="fn-date-numeric" aria-hidden="true">{formatJalaliNumeric(value)}</span> : null}
      </button>
      {open ? (
        <div
          id={popupId}
          role="dialog"
          aria-labelledby={titleId}
          dir="rtl"
          onKeyDown={onPopupKeyDown}
          className={cn('fn-date-popup', openUpwards && 'fn-date-popup-up')}
          style={{
            '--rdp-accent-color': 'var(--primary)',
            '--rdp-accent-background-color': 'var(--accent)',
            '--rdp-today-color': 'var(--gold-accent)',
          } as CSSProperties}
        >
          <h2 id={titleId} className="sr-only">انتخاب تاریخ شمسی</h2>
          <JalaliDayPicker
            mode="single"
            captionLayout="dropdown"
            navLayout="around"
            showOutsideDays
            autoFocus
            month={month}
            onMonthChange={setMonth}
            {...(selected ? { selected } : {})}
            startMonth={minDate ?? FIRST_MONTH}
            endMonth={maxDate ?? LAST_MONTH}
            disabled={[...(minDate ? [{ before: minDate }] : []), ...(maxDate ? [{ after: maxDate }] : [])]}
            onSelect={date => {
              // Ignore any stale selection callback after the field has been disabled.
              if (disabled || !date) return;
              onChange(localDateToIso(date));
              close(true);
            }}
          />
          <div className="fn-date-footer">
            <button type="button" className="fn-date-footer-btn" onClick={() => setMonth(today)}>
              <CalendarCheck className="size-3.5" aria-hidden="true" />
              برو به امروز
            </button>
            {selected ? <span className="fn-date-footer-value">{formatJalaliNumeric(value)}</span> : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
