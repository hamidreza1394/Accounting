import { ApiError } from '@/api/client';
import { isNetworkFailure } from '@/api/errorContract';
import { ContractError, TimeoutError } from './api';

const byCode: Record<string, string> = {
  inventory_concurrency_conflict: 'کاربر دیگری تنظیمات را تغییر داده است؛ اطلاعات تازه را بارگذاری کنید.',
  inventory_code_length_locked: 'مرکز نگهداری یا انبار تعریف شده است و طول کد آن‌ها قابل تغییر نیست.',
  inventory_structure_locked: 'به‌دلیل استفاده از ساختار در کالاهای ثبت‌شده، این تغییر مجاز نیست.',
  inventory_request_too_large: 'حجم تنظیمات ارسالی بیش از حد مجاز است.',
  inventory_context_changed: 'شرکت یا دوره مالی فعال تغییر کرده است؛ صفحه را تازه کنید.',
  module_unavailable: 'زیرسیستم انبار برای این شرکت فعال نیست.',
  module_period_read_only: 'تنظیمات دوره مالی بسته فقط قابل مشاهده است.',
  module_context_required: 'ابتدا شرکت و دوره مالی را انتخاب کنید.',
  module_evaluation_failed: 'بررسی وضعیت زیرسیستم انبار انجام نشد. کمی بعد دوباره تلاش کنید.',
};

const offline = (): boolean => typeof navigator !== 'undefined' && navigator.onLine === false;

export const offlineBeforeSend = 'اینترنت شما قطع است؛ درخواست ارسال نشد.';

export const contextChanged = byCode['inventory_context_changed'] as string;

/** The most precise Persian reason that can be proven from the failure; never a browser or server internal text. */
export function errorMessages(reason: unknown, action: 'load' | 'save'): string[] {
  // An unreadable answer to a save says nothing about whether it was stored.
  if (reason instanceof TimeoutError || (action === 'save' && (reason instanceof ContractError || reason instanceof SyntaxError))) {
    return [
      action === 'save'
        ? 'نتیجه ذخیره مشخص نیست؛ صفحه را تازه کنید و وضعیت تنظیمات را بررسی کنید.'
        : 'سرور به‌موقع پاسخ نداد. کمی بعد دوباره تلاش کنید.',
    ];
  }
  if (reason instanceof ContractError) return [reason.message];
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['settings'];
    if (validation) return validation;
    const known = reason.problemCode ? byCode[reason.problemCode] : undefined;
    if (known) return [known];
    // The server message names the locked attribute.
    if (reason.problemCode === 'inventory_attribute_locked') return [reason.message];
    if (reason.status === 403) {
      return [action === 'save' ? 'شما اجازه ذخیره تنظیمات انبار را ندارید.' : 'شما اجازه مشاهده تنظیمات انبار را ندارید.'];
    }
    if (reason.status >= 500) return ['خطای سرور رخ داد؛ صفحه را تازه کنید و وضعیت ذخیره را بررسی کنید.'];
    if (reason.status === 429) return ['تعداد درخواست‌ها زیاد است؛ یک دقیقه صبر کنید و دوباره تلاش کنید.'];
    return [reason.message];
  }
  if (isNetworkFailure(reason)) {
    if (action === 'save') return ['ارتباط قطع شد و نتیجه ذخیره مشخص نیست؛ پس از اتصال، صفحه را تازه کنید و بررسی کنید.'];
    return [offline() ? 'اینترنت شما قطع است.' : 'ارتباط با سرور برقرار نشد. کمی بعد دوباره تلاش کنید.'];
  }
  return [action === 'save' ? 'ذخیره انجام نشد؛ صفحه را تازه کنید و دوباره تلاش کنید.' : 'دریافت تنظیمات انجام نشد؛ صفحه را تازه کنید.'];
}
