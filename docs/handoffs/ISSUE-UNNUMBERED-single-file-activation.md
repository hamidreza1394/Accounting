# تحویل وظیفه — ISSUE-UNNUMBERED-single-file-activation

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude Code (پیاده‌سازی سمت مشتری)؛ مستندات: `documentation-engineer`
- **تاریخ:** 2026-12-24
- **وضعیت:** ناقص (فقط سمت مشتری؛ برش Vendor باقی است؛ Commit نشده)

## هدف و معیارهای پذیرش
- [ ] مشتری سرور تازه را فقط با یک فایل و تعریف مدیر خود فعال کند (کد سمت مشتری نوشته شد؛ Vendor هنوز v6 صادر نمی‌کند؛ Windows و مرورگر آزموده نشده).
- [ ] لایسنس دائمی روی سرور اختصاصی با کهنه‌شدن فهرست ابطال متوقف نشود (کد و تست سمت مشتری؛ Vendor هنوز `deploymentModel` را برای v2 امضا نمی‌کند).
- [ ] Cloud: مالک به بعد موکول کرد.

## خلاصه تغییرات
- D-165: تحمل Snapshot منقضی برای `perpetual` + `dedicated` امضاشده؛ `deploymentModel` اختیاری در v2.
- D-166: بستهٔ v6، endpoint `inspect`، مدیر محلی، پذیرش هویت، `installation-binding.json`، `vendor-trust.json`، ساخت خودکار کلیدهای محلی.
- فعال‌سازی: امضای فهرست ابطال و توان امضای ACK پیش از نخستین نوشتن بررسی می‌شود؛ فهرست قدیمی‌تر از وضعیت پذیرفته‌شده بی‌اثر است؛ خطای موقت ارزیابی لایسنس در اعمال بسته ذخیره نمی‌شود.
- نصاب و به‌روزرسان: بدون شناسهٔ ساختگی، حفظ Trust در ارتقا، بازنشانی مالکیت و ACL پوشهٔ داده، پنجرهٔ ۱۴ روزهٔ فعال‌سازی.

## فایل‌های مهم تغییرکرده
- `Licensing.Contracts/` — `ExpiredRevocationSnapshotTolerance.cs` (جدید)، اعتبارسنج v6، قواعد revision و `deploymentModel`.
- `Server/Infrastructure/Licensing/` — `CustomerActivationService.cs`، `InstallationBindingStore.cs`، `InstallationIdentityRecoveryService.cs`، `ActivationKeyProvisioner.cs`، `VendorTrustFile.cs`، مسیر ابطال.
- `Server/Infrastructure/Provisioning/`، `Server/Api/LicensingActivationEndpoints.cs`، `Server/Program.cs`، `ModuleEnforcementPolicy.cs` (یک ثبت برای سرویس بازیابی).
- `Infrastructure/Persistence/TpmAnchoredOfflineRevocationStateStore.cs` — پذیرش فهرست منقضی برای لایسنس مشمول.
- `ClientApp/src/components/FirstActivationFlow.tsx`؛ `deploy/`؛ `scripts/publish.*`؛ تست‌ها.
- مستندات: `docs/DECISIONS.md`، `docs/WORK_LOG.md`، `docs/CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md`، `docs/DEPLOYMENT.md` و این فایل.

## تصمیم‌های فنی
- D-165 و D-166 در `docs/DECISIONS.md`. تأییدهای مالک (2026-12-24، در گفتگو): پذیرش هویت؛ کلید نرم‌افزاری ابطال در Production (برش Vendor، کلید جدا)؛ توقف‌نکردن لایسنس دائمی اختصاصی؛ Cloud بعداً.

## بررسی و آزمون
نتایج به گزارش Lead؛ عامل مستندسازی آن‌ها را دوباره اجرا نکرده است.

| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `Template.Tests` | موفق: ۳۱۰۹ مورد، ۳۰۷۹ موفق، ۰ ناموفق، ۳۰ ردشده | |
| `Licensing.Contracts.Tests` | موفق: ۴۹۳ از ۴۹۳ | |
| تست‌های Python در `deploy/windows/tests` | موفق: ۳۶ از ۳۶ | فقط قرارداد متن اسکریپت |
| `Vendor.Host.Tests` | ۱۶۹۷ مورد، ۱۶۳۶ موفق، ۰ ناموفق، ۶۱ ردشده | **پیش از** آخرین تغییر یک‌خطی `ModuleEnforcementPolicy`؛ پس از آن اجرا نشده |
| Vitest (اجرای قبلی) | ناموفق: ۱۵۸۴ موفق، ۳ ناموفق | سه تست خروجی CSV؛ بدون این تغییرات هم ناموفق‌اند |
| هر رفتار Windows (نصاب، CNG، TPM، DPAPI، `icacls`) و اسکریپت Smoke | اجرا نشده | |
| بررسی در مرورگر | اجرا نشده | |

بازبینی دوم و اجرای نهایی: `security-reviewer` دو بار بخش‌های اصلاح‌شده را دوباره دید؛ مورد مهم باقی‌ماندهٔ کد ندارد. اجرای نهایی Lead روی SQL Server: Release build هر دو Solution موفق؛ Template.Tests ۳۱۱۹ (۳۰۸۹ موفق، ۰ ناموفق، ۳۰ رد‌شده)؛ Licensing.Contracts.Tests ۴۹۳/۴۹۳؛ Vendor.Host.Tests ۱۶۹۷ (۱۶۳۶ موفق، ۰ ناموفق، ۶۱ رد‌شده)؛ check_static_assets و git diff --check موفق. Vitest (گزارش پیاده‌ساز) ۱۵۸۸: ۱۵۸۵ موفق، ۳ ناموفق CSV که روی نسخهٔ پایه هم رخ می‌دهد. اجرا نشد: هر رفتار Windows و بررسی مرورگر. باقی‌مانده (nit): فرمان کنسول `WindowsCngLicenseInstallationKeyCommand` هنوز کلید نرم‌افزاری را خودکار می‌سازد (رفتار قبلی، مغایر D-058)؛ تغییر `-DataPath` بدون `DataDirectory` قبلی، binding را در پوشهٔ پیش‌فرض جا می‌گذارد.

## امنیت، داده و سازگاری
- تغییر حساس در احراز نخستین (ناشناس)، اعتماد امضا و fail-closed ابطال؛ بازبینی امنیتی و معماری لازم است.
- ابطال پس از صدور برای لایسنس دائمی اختصاصی تا ورود فهرست تازه‌تر اثر ندارد (D-165).
- فایل فعال‌سازی می‌تواند سرور خام را تصاحب کند (D-166)؛ کنترل‌ها: Loopback و پنجرهٔ ۱۴ روزه.
- Migration و تغییر Schema دیتابیس ندارد؛ قرارداد Payload (v2) و Provisioning (v6) تغییر کرده است.

## ریسک‌ها و کارهای باقی‌مانده
**تعهدات برش Vendor (`NotImplemented`):**
1. ثبت کلید عمومی ACK مشتری با تأیید اپراتور.
2. امضای `deploymentModel` برای دائمی اختصاصی و صدور مجدد موجودها، پس از ارتقای برنامهٔ مشتری. **v1 نمی‌تواند این فیلد را داشته باشد**؛ لایسنس دائمی v1 مشمول استثنا نیست و باید به‌صورت v2 یا v3 صادر شود.
3. صدور v6: allow-listها، قواعد درخواست، یک بسته در هر فایل، کنترل نسخهٔ برنامهٔ مشتری.
4. خروجی Trust (فقط عمومی، kidها فقط افزوده می‌شوند).
5. در «نصب سریع»، دائمی انتخاب صریح باشد (پیش‌فرض یک سال می‌ماند).
6. کلید CNG مستقل برای ابطال، ensure-current برای Snapshot و Migration سمت Vendor.

**محدودیت‌های شناخته‌شده:**
- v6 فقط از مسیر نخستین فعال‌سازی.
- سقف per-IP پنج درخواست در دقیقه بین state، inspect و activate مشترک است.
- نصب مجدد Windows و تغییر سخت‌افزار آزموده نشده: anchor مبتنی بر DPAPI fail-closed می‌شود؛ anchor مبتنی بر TPM ممکن است پس از نصب مجدد بماند؛ روی ماشین بدون TPM تغییر سخت‌افزار تشخیص داده نمی‌شود؛ عقب‌بردن ساعت می‌تواند برنامه را متوقف کند. بنابراین «کار تا تعویض Windows یا سخت‌افزار» هنوز ادعای اثبات‌شده نیست.

## شناسه‌های Git
- Branch: `claude/single-file-activation` (مبنا `232113d2`)
- Commit: ندارد
- Pull Request: ندارد

## پیگیری بازبینی PR #1049 (2026-12-24)

- **انجام شد:** هر ۱۶ ترد باز بررسی و اصلاح شد (تصمیم‌ها: پیوست دوم D-166 در `docs/DECISIONS.md`).
- **تغییر رفتار برای اپراتور:** `--provisioning-ack-key create` با Software KSP پرچم `--confirm-software-provider-risk` می‌خواهد؛ نصاب `Licensing:DataDirectory` نسبی را رد می‌کند؛ ساخت کاربر هنگام فعال‌سازی چند لحظه رد می‌شود.
- **آزمون محلی:** نتیجهٔ دقیق در توضیح PR و CI همان SHA. Windows PowerShell 5.1 و رفتار CNG/TPM محلی اجرا نشده‌اند.
- **وابستگی:** PR #1047 هنوز باز است؛ ادغام #1049 پیش از آن مجاز نیست.

## 2026-12-25 — آماده‌سازی #1047 برای `main` (`UNNUMBERED`، D-165/D-166)

- `main` در شاخه ادغام شد؛ شماره‌های تصمیم لایسنس از D-163/D-164 به D-165/D-166 تغییر کرد (شماره‌های قبلی در `main` مربوط به انبارند). کد `Vendor` برابر `main` است، به‌جز انتظار `beforeAll` در `App.navGroups.test.tsx`.
- دو ایراد نصاب ویندوز رفع شد: جداکنندهٔ پایانی مسیر داده، و بازنویسی مجوزها روی پوشهٔ مشترک. محدودیت‌ها در `docs/DEPLOYMENT.md`.
- آزمون: قرارداد نصاب روی Linux با PowerShell 7؛ نتیجهٔ عددی و CI در PR. Windows PowerShell 5.1 و نصب واقعی روی Windows اجرا نشد.
- باز مانده (Low): سنجش سخت‌گیرانهٔ `vendor-trust.json` نصب‌شده، قفل فعال‌سازی در صفحهٔ Razor ویرایش کاربر، اختلاف احتمالی `DataDirectory` بسته با `DataPath` در نصب تازه.
