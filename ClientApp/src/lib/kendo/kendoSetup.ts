import { load, loadMessages } from '@progress/kendo-react-intl';

export const FARANO_KENDO_LANGUAGE = 'fa-IR';
export const FARANO_KENDO_LOCALE = 'fa';

/**
 * Minimal local Unicode CLDR data for `fa` (`fa-IR`) so `@progress/kendo-react-intl`
 * formats numbers, currencies (`IRR` / ریال), percentages, and dates offline with zero
 * external network requests or multi-megabyte CLDR bundles (ADR D-049, D-050).
 */
const FA_IR_CLDR_SUPPLEMENTAL = {
  supplemental: {
    likelySubtags: {
      fa: 'fa-Arab-IR',
    },
    weekData: {
      firstDay: { IR: 'sat' },
      weekendStart: { IR: 'thu' },
      weekendEnd: { IR: 'fri' },
    },
    currencyData: {
      region: {
        IR: [{ IRR: { _from: '1932-03-21' } }],
      },
      fractions: {
        IRR: { _digits: '0', _rounding: '0' },
      },
    },
  },
};

const FA_IR_CLDR_NUMBERS = {
  main: {
    fa: {
      identity: {
        language: 'fa',
        territory: 'IR',
      },
      numbers: {
        'symbols-numberSystem-latn': {
          decimal: '٫',
          group: '٬',
          list: '؛',
          percentSign: '٪',
          plusSign: '+',
          minusSign: '−',
          exponential: 'E',
          superscriptingExponent: '×',
          perMille: '؉',
          infinity: '∞',
          nan: 'ناعدد',
          timeSeparator: ':',
          approximatelySign: '~',
        },
        'decimalFormats-numberSystem-latn': {
          standard: '#,##0.###',
        },
        'scientificFormats-numberSystem-latn': {
          standard: '#E0',
        },
        'percentFormats-numberSystem-latn': {
          standard: '#,##0%',
        },
        'currencyFormats-numberSystem-latn': {
          standard: '#,##0 ¤',
          accounting: '#,##0 ¤;(#,##0) ¤',
          'unitPattern-count-one': '{0} {1}',
          'unitPattern-count-other': '{0} {1}',
        },
        currencies: {
          IRR: {
            displayName: 'ریال ایران',
            'displayName-count-one': 'ریال ایران',
            'displayName-count-other': 'ریال ایران',
            symbol: 'ریال',
            'symbol-alt-narrow': 'ریال',
          },
          USD: {
            displayName: 'دلار آمریکا',
            'displayName-count-one': 'دلار آمریکا',
            'displayName-count-other': 'دلار آمریکا',
            symbol: '$',
            'symbol-alt-narrow': '$',
          },
          EUR: {
            displayName: 'یورو',
            'displayName-count-one': 'یورو',
            'displayName-count-other': 'یورو',
            symbol: '€',
            'symbol-alt-narrow': '€',
          },
        },
      },
    },
  },
};

const FA_IR_CLDR_DATES = {
  main: {
    fa: {
      identity: {
        language: 'fa',
        territory: 'IR',
      },
      dates: {
        timeZoneNames: {
          gmtFormat: 'GMT{0}',
          gmtZeroFormat: 'GMT',
        },
        calendars: {
          gregorian: {
            months: {
              format: {
                abbreviated: {
                  1: 'ژانویه',
                  2: 'فوریه',
                  3: 'مارس',
                  4: 'آوریل',
                  5: 'مه',
                  6: 'ژوئن',
                  7: 'ژوئیه',
                  8: 'اوت',
                  9: 'سپتامبر',
                  10: 'اکتبر',
                  11: 'نوامبر',
                  12: 'دسامبر',
                },
                narrow: {
                  1: 'ژ',
                  2: 'ف',
                  3: 'م',
                  4: 'آ',
                  5: 'م',
                  6: 'ژ',
                  7: 'ژ',
                  8: 'ا',
                  9: 'س',
                  10: 'ا',
                  11: 'ن',
                  12: 'د',
                },
                wide: {
                  1: 'ژانویه',
                  2: 'فوریه',
                  3: 'مارس',
                  4: 'آوریل',
                  5: 'مه',
                  6: 'ژوئن',
                  7: 'ژوئیه',
                  8: 'اوت',
                  9: 'سپتامبر',
                  10: 'اکتبر',
                  11: 'نوامبر',
                  12: 'دسامبر',
                },
              },
              'stand-alone': {
                abbreviated: {
                  1: 'ژانویه',
                  2: 'فوریه',
                  3: 'مارس',
                  4: 'آوریل',
                  5: 'مه',
                  6: 'ژوئن',
                  7: 'ژوئیه',
                  8: 'اوت',
                  9: 'سپتامبر',
                  10: 'اکتبر',
                  11: 'نوامبر',
                  12: 'دسامبر',
                },
                narrow: {
                  1: 'ژ',
                  2: 'ف',
                  3: 'م',
                  4: 'آ',
                  5: 'م',
                  6: 'ژ',
                  7: 'ژ',
                  8: 'ا',
                  9: 'س',
                  10: 'ا',
                  11: 'ن',
                  12: 'د',
                },
                wide: {
                  1: 'ژانویه',
                  2: 'فوریه',
                  3: 'مارس',
                  4: 'آوریل',
                  5: 'مه',
                  6: 'ژوئن',
                  7: 'ژوئیه',
                  8: 'اوت',
                  9: 'سپتامبر',
                  10: 'اکتبر',
                  11: 'نوامبر',
                  12: 'دسامبر',
                },
              },
            },
            days: {
              format: {
                abbreviated: {
                  sun: 'یکشنبه',
                  mon: 'دوشنبه',
                  tue: 'سه‌شنبه',
                  wed: 'چهارشنبه',
                  thu: 'پنجشنبه',
                  fri: 'جمعه',
                  sat: 'شنبه',
                },
                narrow: {
                  sun: 'ی',
                  mon: 'د',
                  tue: 'س',
                  wed: 'چ',
                  thu: 'پ',
                  fri: 'ج',
                  sat: 'ش',
                },
                short: {
                  sun: '۱ش',
                  mon: '۲ش',
                  tue: '۳ش',
                  wed: '۴ش',
                  thu: '۵ش',
                  fri: 'ج',
                  sat: 'ش',
                },
                wide: {
                  sun: 'یکشنبه',
                  mon: 'دوشنبه',
                  tue: 'سه‌شنبه',
                  wed: 'چهارشنبه',
                  thu: 'پنجشنبه',
                  fri: 'جمعه',
                  sat: 'شنبه',
                },
              },
              'stand-alone': {
                abbreviated: {
                  sun: 'یکشنبه',
                  mon: 'دوشنبه',
                  tue: 'سه‌شنبه',
                  wed: 'چهارشنبه',
                  thu: 'پنجشنبه',
                  fri: 'جمعه',
                  sat: 'شنبه',
                },
                narrow: {
                  sun: 'ی',
                  mon: 'د',
                  tue: 'س',
                  wed: 'چ',
                  thu: 'پ',
                  fri: 'ج',
                  sat: 'ش',
                },
                short: {
                  sun: '۱ش',
                  mon: '۲ش',
                  tue: '۳ش',
                  wed: '۴ش',
                  thu: '۵ش',
                  fri: 'ج',
                  sat: 'ش',
                },
                wide: {
                  sun: 'یکشنبه',
                  mon: 'دوشنبه',
                  tue: 'سه‌شنبه',
                  wed: 'چهارشنبه',
                  thu: 'پنجشنبه',
                  fri: 'جمعه',
                  sat: 'شنبه',
                },
              },
            },
            quarters: {
              format: {
                abbreviated: { 1: 'س‌م۱', 2: 'س‌م۲', 3: 'س‌م۳', 4: 'س‌م۴' },
                narrow: { 1: '۱', 2: '۲', 3: '۳', 4: '۴' },
                wide: { 1: 'سه‌ماهه اول', 2: 'سه‌ماهه دوم', 3: 'سه‌ماهه سوم', 4: 'سه‌ماهه چهارم' },
              },
              'stand-alone': {
                abbreviated: { 1: 'س‌م۱', 2: 'س‌م۲', 3: 'س‌م۳', 4: 'س‌م۴' },
                narrow: { 1: '۱', 2: '۲', 3: '۳', 4: '۴' },
                wide: { 1: 'سه‌ماهه اول', 2: 'سه‌ماهه دوم', 3: 'سه‌ماهه سوم', 4: 'سه‌ماهه چهارم' },
              },
            },
            dayPeriods: {
              format: {
                abbreviated: { am: 'ق.ظ.', pm: 'ب.ظ.' },
                narrow: { am: 'ق', pm: 'ب' },
                wide: { am: 'قبل‌ازظهر', pm: 'بعدازظهر' },
              },
              'stand-alone': {
                abbreviated: { am: 'ق.ظ.', pm: 'ب.ظ.' },
                narrow: { am: 'ق', pm: 'ب' },
                wide: { am: 'قبل‌ازظهر', pm: 'بعدازظهر' },
              },
            },
            eras: {
              eraNames: { 0: 'قبل از میلاد', 1: 'میلادی' },
              eraAbbr: { 0: 'ق.م.', 1: 'م.' },
              eraNarrow: { 0: 'ق', 1: 'م' },
            },
            dateFormats: {
              full: 'EEEE d MMMM y',
              long: 'd MMMM y',
              medium: 'y/M/d',
              short: 'y/M/d',
            },
            timeFormats: {
              full: 'H:mm:ss (zzzz)',
              long: 'H:mm:ss (z)',
              medium: 'H:mm:ss',
              short: 'H:mm',
            },
            dateTimeFormats: {
              full: '{1}، ساعت {0}',
              long: '{1}، ساعت {0}',
              medium: '{1}، {0}',
              short: '{1}، {0}',
              availableFormats: {
                d: 'd',
                MMMd: 'd MMM',
                MMMMd: 'd MMMM',
                yM: 'y/M',
                yMd: 'y/M/d',
                yMMM: 'MMM y',
                yMMMM: 'MMMM y',
              },
            },
          },
        },
        fields: {
          year: { displayName: 'سال' },
          month: { displayName: 'ماه' },
          day: { displayName: 'روز' },
          hour: { displayName: 'ساعت' },
          minute: { displayName: 'دقیقه' },
          second: { displayName: 'ثانیه' },
        },
      },
    },
  },
};

/**
 * Centralized Persian (`fa-IR`) localization dictionary for KendoReact Free components
 * (`Grid`, `Pager`, `Filter`, `DropDownList`, `NumericTextBox`).
 */
export const FARANO_KENDO_FA_IR_MESSAGES = {
  grid: {
    noRecords: 'هیچ ردیفی مطابق فیلترهای انتخابی یافت نشد.',
    pagerInfo: '{0} تا {1} از {2} ردیف',
    pagerItemsPerPage: 'ردیف در هر صفحه',
    pagerFirstPage: 'رفتن به صفحه اول',
    pagerPreviousPage: 'رفتن به صفحه قبل',
    pagerNextPage: 'رفتن به صفحه بعد',
    pagerLastPage: 'رفتن به صفحه آخر',
    pagerPage: 'صفحه',
    pagerOf: 'از',
    pagerTotalPages: '{0}',
    pagerPageNumberLabel: 'شماره صفحه',
    pagerPageSizeAriaLabel: 'تعداد ردیف در هر صفحه',
    pagerMoreButtonLabel: 'صفحات بیشتر',
    filterApplyButton: 'اعمال فیلتر',
    filterClearButton: 'پاک کردن فیلتر',
    filterClearAllButton: 'پاک کردن همه فیلترها',
    filterResetButton: 'بازنشانی',
    filterSubmitButton: 'فیلتر',
    filterTitle: 'فیلتر ستون',
    filterAriaLabel: 'فیلتر ستون',
    filterChooseOperator: 'انتخاب عملگر فیلتر',
    filterEqOperator: 'برابر باشد با',
    filterNotEqOperator: 'مخالف باشد با',
    filterIsNullOperator: 'تهی (Null) باشد',
    filterIsNotNullOperator: 'تهی (Null) نباشد',
    filterIsEmptyOperator: 'خالی باشد',
    filterIsNotEmptyOperator: 'خالی نباشد',
    filterStartsWithOperator: 'شروع شود با',
    filterContainsOperator: 'شامل باشد',
    filterNotContainsOperator: 'شامل نباشد',
    filterEndsWithOperator: 'پایان یابد با',
    filterGteOperator: 'بزرگ‌تر یا مساوی',
    filterGtOperator: 'بزرگ‌تر از',
    filterLteOperator: 'کوچک‌تر یا مساوی',
    filterLtOperator: 'کوچک‌تر از',
    filterIsTrue: 'بله',
    filterIsFalse: 'خیر',
    filterBooleanAll: '(همه)',
    filterAfterOrEqualOperator: 'در تاریخ یا بعد از',
    filterAfterOperator: 'بعد از تاریخ',
    filterBeforeOperator: 'قبل از تاریخ',
    filterBeforeOrEqualOperator: 'در تاریخ یا قبل از',
    filterAndLogic: 'و',
    filterOrLogic: 'یا',
    filterCheckAll: 'انتخاب همه',
    filterSelectAll: 'انتخاب همه',
    filterSelectedItems: 'مورد انتخاب‌شده',
    sortAscending: 'مرتب‌سازی صعودی',
    sortDescending: 'مرتب‌سازی نزولی',
    sortClearButton: 'حذف مرتب‌سازی',
    sortApplyButton: 'تأیید',
    sortAriaLabel: 'قابل مرتب‌سازی',
    searchPlaceholder: 'جستجو در جدول...',
    searchboxPlaceholder: 'جستجو در جدول...',
    exportCSV: 'خروجی CSV',
    gridAriaLabel: 'جدول داده‌ها',
    selectRow: 'انتخاب ردیف',
    editDialogTitle: 'ویرایش ردیف',
    editDialogSaveButtonTitle: 'ذخیره',
    editDialogCancelButtonTitle: 'انصراف',
  },
  pager: {
    info: '{0} تا {1} از {2} ردیف',
    itemsPerPage: 'ردیف در هر صفحه',
    firstPage: 'رفتن به صفحه اول',
    previousPage: 'رفتن به صفحه قبل',
    nextPage: 'رفتن به صفحه بعد',
    lastPage: 'رفتن به صفحه آخر',
    page: 'صفحه',
    of: 'از',
    totalPages: '{0}',
    pageNumberLabel: 'شماره صفحه',
    pageLabel: 'صفحه {0}',
    pageSelection: 'انتخاب صفحه',
    pageSizeAriaLabel: 'تعداد ردیف در هر صفحه',
    ariaLabel: 'صفحه‌بندی جدول',
    ariaRoleDescription: 'نوار صفحه‌بندی',
    moreButtonLabel: 'صفحات بیشتر',
    mobileSelect: 'انتخاب صفحه',
  },
  filter: {
    eqOperator: 'برابر باشد با',
    notEqOperator: 'مخالف باشد با',
    isNullOperator: 'تهی باشد',
    isNotNullOperator: 'تهی نباشد',
    isEmptyOperator: 'خالی باشد',
    isNotEmptyOperator: 'خالی نباشد',
    startsWithOperator: 'شروع شود با',
    containsOperator: 'شامل باشد',
    notContainsOperator: 'شامل نباشد',
    endsWithOperator: 'پایان یابد با',
    gteOperator: 'بزرگ‌تر یا مساوی',
    gtOperator: 'بزرگ‌تر از',
    lteOperator: 'کوچک‌تر یا مساوی',
    ltOperator: 'کوچک‌تر از',
    isTrue: 'بله',
    isFalse: 'خیر',
    afterOrEqualOperator: 'در تاریخ یا بعد از',
    afterOperator: 'بعد از تاریخ',
    beforeOperator: 'قبل از تاریخ',
    beforeOrEqualOperator: 'در تاریخ یا قبل از',
    andLogic: 'و',
    orLogic: 'یا',
    close: 'بستن',
    ariaLabel: 'فیلتر',
    textFilterAriaLabel: 'فیلتر متنی',
    numericFilterAriaLabel: 'فیلتر عددی',
    dateFilterAriaLabel: 'فیلتر تاریخ',
    enumFilterDropdownAriaLabel: 'انتخاب وضعیت فیلتر',
    expressionOperatorDropdownAriaLabel: 'انتخاب عملگر فیلتر',
  },
  dropdowns: {
    nodata: 'موردی یافت نشد.',
    clear: 'پاک کردن',
    dropDownListArrowBtnAriaLabel: 'باز کردن فهرست انتخاب',
    comboArrowBtnAriaLabelExpand: 'باز کردن فهرست',
    comboArrowBtnAriaLabelCollapse: 'بستن فهرست',
    listAriaLabel: 'فهرست گزینه‌ها',
    selectAllText: 'انتخاب همه',
  },
  numerictextbox: {
    increment: 'افزایش مقدار',
    decrement: 'کاهش مقدار',
  },
} as const;

let configured = false;

/**
 * Idempotently registers Farano's local Persian (`fa-IR`) messages and `fa` CLDR locale
 * for KendoReact Free components. Safe to call in tests and across multiple mounts.
 */
export function ensureFaranoKendoSetup(): void {
  if (configured) {
    return;
  }
  load(
    FA_IR_CLDR_SUPPLEMENTAL,
    FA_IR_CLDR_NUMBERS,
    FA_IR_CLDR_DATES,
  );
  loadMessages(FARANO_KENDO_FA_IR_MESSAGES, FARANO_KENDO_LANGUAGE);
  configured = true;
}
