import { DateLib, DayPicker, type DayPickerLocale, type DayPickerProps } from 'react-day-picker';
import { faIR as jalaliFaIR } from 'date-fns-jalali/locale/fa-IR';
import {
  addDays, addMonths, addWeeks, addYears, differenceInCalendarDays, differenceInCalendarMonths,
  eachMonthOfInterval, eachYearOfInterval, endOfISOWeek, endOfMonth, endOfWeek, endOfYear, format,
  getISOWeek, getMonth, getWeek, getYear, isAfter, isBefore, isDate, isSameDay, isSameMonth, isSameYear,
  max, min, newDate, setMonth, setYear, startOfDay, startOfISOWeek, startOfMonth, startOfWeek, startOfYear,
} from 'date-fns-jalali';

/**
 * Jalali DayPicker with a tree-shakable date library.
 *
 * `react-day-picker/persian` builds its DateLib from `import * as dateFnsJalali`, which pulls the whole of
 * date-fns-jalali (~75 KB gzip) into the bundle. This module passes the same Jalali overrides as named
 * imports (exactly the methods DateLib delegates), with the same Persian defaults as that component:
 * `faIR` locale, RTL, Eastern Arabic-Indic (Persian) digits and short weekday names.
 */
const jalaliOverrides = {
  addDays, addMonths, addWeeks, addYears, differenceInCalendarDays, differenceInCalendarMonths,
  eachMonthOfInterval, eachYearOfInterval, endOfISOWeek, endOfMonth, endOfWeek, endOfYear, format,
  getISOWeek, getMonth, getWeek, getYear, isAfter, isBefore, isDate, isSameDay, isSameMonth, isSameYear,
  max, min, newDate, setMonth, setYear, startOfDay, startOfISOWeek, startOfMonth, startOfWeek, startOfYear,
} as ConstructorParameters<typeof DateLib>[1];

/** Same Persian labels as react-day-picker's `faIRJalali`, formatted with the DateLib passed in. */
const faIR: DayPickerLocale = {
  ...jalaliFaIR,
  labels: {
    labelDayButton: (date, modifiers, _options, lib) => {
      let label = (lib ?? jalaliDateLib).format(date, 'PPPP');
      if (modifiers.today) label = `امروز، ${label}`;
      if (modifiers.selected) label = `${label}، انتخاب شده`;
      return label;
    },
    labelMonthDropdown: 'ماه را انتخاب کنید',
    labelYearDropdown: 'سال را انتخاب کنید',
    labelNext: 'رفتن به ماه بعد',
    labelPrevious: 'رفتن به ماه قبل',
    labelWeekNumber: weekNumber => `هفته ${weekNumber}`,
    labelGridcell: (date, modifiers, _options, lib) => {
      const label = (lib ?? jalaliDateLib).format(date, 'PPPP');
      return modifiers?.today ? `امروز، ${label}` : label;
    },
    labelGrid: (date, _options, lib) => (lib ?? jalaliDateLib).formatMonthYear(date),
    labelNav: 'نوار ناوبری',
    labelWeekNumberHeader: 'شماره هفته',
    labelWeekday: (date, _options, lib) => (lib ?? jalaliDateLib).format(date, 'cccc'),
  },
};

const jalaliDateLib: DateLib = new DateLib({ locale: faIR, numerals: 'arabext' }, jalaliOverrides);

/** `locale`, `dateLib`, `numerals` and `dir` are fixed by this component. */
export function JalaliDayPicker(props: DayPickerProps) {
  return <DayPicker
    {...props}
    locale={faIR}
    numerals="arabext"
    dir="rtl"
    dateLib={jalaliDateLib}
    formatters={{ formatWeekdayName: date => jalaliDateLib.format(date, 'ccccc'), ...props.formatters }}
  />;
}
