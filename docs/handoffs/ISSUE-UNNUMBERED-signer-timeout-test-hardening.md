# تحویل: سخت‌سازی تست SignerTimeoutCancelsProviderAndFailsClosed (P5)

## خلاصه
تست `SignerTimeoutCancelsProviderAndFailsClosed` در اجرای کامل `Vendor.Host.Tests` یک بار شکست خورد (`Assert.True() Failure` پس از ۵٫۲ ثانیه)، ولی جداگانه ۱۵ از ۱۵ بار سبز بود. اجرای جداگانه شاهد پایداری نیست.

## وضعیت (D-030)
- ریشهٔ علت: **تأیید نشد** (Unconfirmed). کد محصول `ProvisioningSigningExecution.SignWithTimeoutAsync` بررسی شد: `SignAsync` همگام تا اولین await اجرا می‌شود و `Cancel()` پیش از بازگشت نتیجه فراخوانی می‌شود؛ شرط مسابقهٔ محصولی پیدا نشد.
- فرضیه: `Dispose` ثبت‌نام (`CancellationTokenRegistration`) در خود Provider می‌تواند callback ثبت‌شده را پیش از اجرا حذف کند. آزمایش تنش (۱۵۰۰ تکرار، بار CPU حدود ۲۲) **این فرضیه را بازتولید نکرد** (۰ خطا برای هر دو سبک).
- اقدام: Provider تست علاوه بر callback، در `catch (OperationCanceledException)` هم مشاهدهٔ لغو را ثبت می‌کند؛ انتظار با `TaskCompletionSource` (نه polling) و سقف ۳۰ ثانیه؛ پیام شکست شامل `providerStarted` برای تشخیص در صورت تکرار. قرارداد تست تضعیف نشد.
- این تغییر **رفع قطعی ادعا نمی‌شود**؛ تا اجرای مکرر کامل و CI پایدار، وضعیت «تحت پایش» است.

## تست‌ها
- اجرا شد: `ProvisioningSigningProviderContractTests` ×۳ (۵ تست، ۰ شکست)؛ تست هدف جداگانه ×۱۲ پیش از تغییر.
- اجرا نشد: تکرار کامل `Vendor.Host.Tests` پس از تغییر (در گزارش نهایی ثبت می‌شود).
