export type PilotStatusLabel = 'تأییدشده' | 'در انتظار بررسی' | 'پیش‌نویس';

export interface KendoPilotRow {
  readonly id: number;
  readonly requestCode: string;
  readonly title: string;
  readonly unitName: string;
  readonly category: string;
  readonly jalaliDate: string;
  readonly itemCount: number;
  readonly amountRials: number;
  readonly statusLabel: PilotStatusLabel;
  readonly isApproved: boolean;
}

/**
 * Isolated synthetic dataset for the KendoReact Free Grid technical pilot (ADR D-050).
 * Contains no real accounting records, ledger entries, or backend contracts.
 */
export const SAMPLE_PILOT_ROWS: readonly KendoPilotRow[] = [
  {
    id: 101,
    requestCode: 'SMP-1405-001',
    title: 'تجهیز ایستگاه کاری تیم پشتیبانی فنی',
    unitName: 'فناوری اطلاعات',
    category: 'تجهیزات اداری',
    jalaliDate: '1405/01/18',
    itemCount: 4,
    amountRials: 485000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 102,
    requestCode: 'SMP-1405-002',
    title: 'تمدید گواهی امنیتی شبکه داخلی',
    unitName: 'امنیت و زیرساخت',
    category: 'نرم‌افزار و شبکه',
    jalaliDate: '1405/01/22',
    itemCount: 1,
    amountRials: 190000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 103,
    requestCode: 'SMP-1405-003',
    title: 'تأمین ملزومات مصرفی بایگانی مرکزی',
    unitName: 'امور اداری',
    category: 'ملزومات مصرفی',
    jalaliDate: '1405/01/27',
    itemCount: 12,
    amountRials: 64000000,
    statusLabel: 'در انتظار بررسی',
    isApproved: false,
  },
  {
    id: 104,
    requestCode: 'SMP-1405-004',
    title: 'بازبینی دوره‌ای سیستم تهویه اتاق سرور',
    unitName: 'تأسیسات و نگهداری',
    category: 'خدمات فنی',
    jalaliDate: '1405/02/03',
    itemCount: 2,
    amountRials: 135000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 105,
    requestCode: 'SMP-1405-005',
    title: 'برگزاری کارگاه آموزشی استانداردهای مستندسازی',
    unitName: 'سرمایه انسانی',
    category: 'آموزش',
    jalaliDate: '1405/02/09',
    itemCount: 1,
    amountRials: 92000000,
    statusLabel: 'پیش‌نویس',
    isApproved: false,
  },
  {
    id: 106,
    requestCode: 'SMP-1405-006',
    title: 'خرید بارکدخوان بی‌سیم برای سکوی تحویل',
    unitName: 'لجستیک و تدارکات',
    category: 'تجهیزات اداری',
    jalaliDate: '1405/02/14',
    itemCount: 3,
    amountRials: 216000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 107,
    requestCode: 'SMP-1405-007',
    title: 'چاپ دفترچه راهنمای ایمنی محیط کار',
    unitName: 'ایمنی و بهداشت',
    category: 'چاپ و انتشارات',
    jalaliDate: '1405/02/19',
    itemCount: 50,
    amountRials: 47500000,
    statusLabel: 'در انتظار بررسی',
    isApproved: false,
  },
  {
    id: 108,
    requestCode: 'SMP-1405-008',
    title: 'ارتقای حافظه سرور آزمایشی کنترل کیفیت',
    unitName: 'فناوری اطلاعات',
    category: 'نرم‌افزار و شبکه',
    jalaliDate: '1405/02/25',
    itemCount: 4,
    amountRials: 320000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 109,
    requestCode: 'SMP-1405-009',
    title: 'سرویس دوره‌ای ناوگان توزیع شهری',
    unitName: 'لجستیک و تدارکات',
    category: 'خدمات فنی',
    jalaliDate: '1405/03/02',
    itemCount: 5,
    amountRials: 275000000,
    statusLabel: 'در انتظار بررسی',
    isApproved: false,
  },
  {
    id: 110,
    requestCode: 'SMP-1405-010',
    title: 'تهیه صندلی ارگونومیک سالن جلسات',
    unitName: 'امور اداری',
    category: 'تجهیزات اداری',
    jalaliDate: '1405/03/08',
    itemCount: 8,
    amountRials: 384000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 111,
    requestCode: 'SMP-1405-011',
    title: 'تهیه کیت کمک‌های اولیه واحدهای ستادی',
    unitName: 'ایمنی و بهداشت',
    category: 'ملزومات مصرفی',
    jalaliDate: '1405/03/12',
    itemCount: 10,
    amountRials: 58000000,
    statusLabel: 'تأییدشده',
    isApproved: true,
  },
  {
    id: 112,
    requestCode: 'SMP-1405-012',
    title: 'بازطراحی تابلوهای راهنمای طبقات ساختمان مرکزی',
    unitName: 'امور اداری',
    category: 'چاپ و انتشارات',
    jalaliDate: '1405/03/17',
    itemCount: 15,
    amountRials: 81000000,
    statusLabel: 'پیش‌نویس',
    isApproved: false,
  },
];
