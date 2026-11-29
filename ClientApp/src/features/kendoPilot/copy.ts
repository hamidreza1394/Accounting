/**
 * Centralized Persian user-facing copy for the KendoReact Free Grid pilot page
 * (UI-02, ADR D-050).
 */
export const KENDO_PILOT_COPY = {
  pageTitle: 'پایلوت جدول کندو (KendoReact Free)',
  pageSubtitle:
    'نمونه عملی و ایزوله جدول KendoReact Free با پشتیبانی کامل راست‌به‌چپ (RTL)، بومی‌سازی فارسی، هماهنگی با طراحی فرانو و بدون نیاز به کلید لایسنس تجاری (تصمیم معماری D-050).',
  isolationNoticeTitle: 'داده آزمایشی و ایزوله',
  isolationNoticeBody:
    'ردیف‌های این صفحه صرفاً داده‌های نمونه ساختگی برای ارزیابی فنی جدول هستند و هیچ ارتباطی با منطق حسابداری، API یا پایگاه‌داده واقعی ندارند.',
  badges: {
    freeTier: 'نسخه رایگان (KendoReact Free)',
    react19: 'سازگار با React 19 و Tailwind v4',
    offline: '۱۰۰٪ آفلاین (بدون CDN خارجی)',
  },
  metrics: {
    totalRows: 'کل ردیف‌های نمونه',
    approvedRows: 'ردیف‌های تأییدشده',
    totalSampleAmount: 'جمع مبالغ نمونه (ریال)',
    selectedItem: 'ردیف انتخاب‌شده فعلی',
    noSelection: 'هیچ ردیفی انتخاب نشده است (روی یک سطر کلیک کنید)',
  },
  quickFilters: {
    label: 'فیلتر سریع وضعیت:',
    all: 'همه وضعیت‌ها',
    approved: 'تأییدشده',
    pending: 'در انتظار بررسی',
    draft: 'پیش‌نویس',
    resetAll: 'بازنشانی فیلتر و مرتب‌سازی',
  },
  columns: {
    requestCode: 'کد رهگیری',
    title: 'عنوان درخواست نمونه',
    unitName: 'واحد سازمانی',
    category: 'دسته‌بندی',
    jalaliDate: 'تاریخ ثبت (شمسی)',
    itemCount: 'تعداد اقلام',
    amountRials: 'مبلغ برآوردی (ریال)',
    statusLabel: 'وضعیت',
    isApproved: 'تأیید نهایی',
  },
  capabilitiesCard: {
    title: 'قابلیت‌های فعال در نسخه رایگان (بدون کلید لایسنس)',
    items: [
      'مرتب‌سازی تک‌ستونی صعودی، نزولی و لغو مرتب‌سازی (Single-Column Sort)',
      'فیلتر ردیفی روی متن، عدد و وضعیت بولین به‌همراه جستجوی سراسری (GridSearchBox)',
      'صفحه‌بندی عددی با انتخاب تعداد ردیف در هر صفحه (Numeric Pager + Page Sizes)',
      'چیدمان راست‌به‌چپ (RTL)، فونت محلی وزیرمتن و ترجمه فارسی پیام‌های جدول',
      'تغییر اندازه و جابه‌جایی ستون‌ها، انتخاب تک‌ردیفی و خروجی CSV محلی',
    ],
  },
} as const;
