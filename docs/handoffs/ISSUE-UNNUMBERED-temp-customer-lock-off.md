# تحویل وظیفه — ISSUE-UNNUMBERED-temp-customer-lock-off

- **Issue:** `UNNUMBERED` (دستور مستقیم مالک، 2026-12-25)؛ تصمیم D-169
- **Agent/مسئول:** Arena Agent (بازبینی و اصلاح PR #1054)
- **تاریخ:** 2026-12-26
- **وضعیت:** انجام‌شده، در انتظار بررسی و چک‌های PR #1054 (نتیجهٔ CI پس از push در همین PR به‌روز می‌شود؛ اجرای .NET در sandbox این عامل ممکن نبود و ادعای موفقیت محلی نمی‌شود)

## هدف و معیارهای پذیرش
- [x] برنامهٔ مشتری در Development بدون لایسنس نصب‌شده اجرا و تست شود (دسترسی مؤثر، نه لایسنس جعلی).
- [x] وضعیت واقعی لایسنس نصب‌شده هیچ‌جا `Active` جعل نشود؛ payload اعتبارسنجی‌شده فقط از لایسنس واقعی بیاید.
- [x] کنترل صندلی (`MaxUsers`) از bypass جدا بماند: با لایسنس معتبر سقف واقعی اعمال شود، بی‌لایسنس، در صورت روشن‌بودن enforcement صندلی، fail-closed بماند؛ enforcement صندلی opt-in است (`Licensing:SeatEnforcement:Enabled`، پیش‌فرض خاموش) و bypass آن را تغییر نمی‌دهد.
- [x] وضعیت ماندگار فعال‌سازی ماژول حقیقت ذخیره‌شده را گزارش کند و نوشتن آن به لایسنس واقعی مقید بماند.
- [x] وضعیت فعال‌سازی اولیه بی‌تغییر بماند (`RecoveryRequired` همچنان بازیابی است).
- [x] کلید خارج از Development در startup رد شود و پیش‌فرض همه‌جا خاموش باشد.

## خلاصه تغییرات
- `LicenseRuntimeStateService` دیگر با کلید روشن، سینتتیک `Active`/`null` برنمی‌گرداند؛ همیشه وضعیت و payload واقعی را ارزیابی می‌کند و دسترسی مؤثر Development را فقط در فلگ جدا‌ی `DevelopmentTestBypassEnabled` حمل می‌کند.
- گیت زمان‌اجرا (`LicenseRuntimeGateMiddleware`) با کلید روشن، پس از مرحلهٔ قفل عملیاتی، عبور می‌کند؛ ثبت آن حالا گارد startup دارد: کلید فقط با شواهد صریح `Development` (پارامتر `isDevelopment` از `Program.cs`) پذیرفته است و در غیر این صورت host بالا نمی‌آید.
- ورود شرکت: با کلید روشن، حساب شرکت با اعتبارسنجی واقعی رمز/عضویت/نقش وارد می‌شود (دسترسی مؤثر صریح)، بدون اینکه وضعیت لایسنس جایی معتبر گزارش شود.
- ماژول‌ها: `EvaluateModuleAccessAsync`/`EvaluateFeatureAccessAsync` با کلید روشن دسترسی مؤثر Development می‌دهند (با حفظ بررسی شرکت/مستأجر)، اما `IsLicenseEntitled`، `LicenseDenyCode`، `IsActivatedInCompany` و `IsEffectivelyEnabled` همیشه حقیقت لایسنس/ردیف ذخیره‌شده‌اند و فلگ جدا‌ی `IsDevelopmentBypassAccessible` دسترسی مؤثر را نشان می‌دهد. نوشتن فعال‌سازی (`SetModuleActivationAsync`) هیچ bypass ندارد.
- `GET /api/v1/licensing/status` وضعیت واقعی را گزارش می‌کند و `developmentTestBypassEnabled` را جدا برمی‌گرداند؛ صفحهٔ فعال‌سازی همین تفکیک را به کاربر می‌گوید.
- کنترل صندلی دست نخورده است (فقط مستندسازی استقلال آن افزوده شد): enforcement ذاتاً opt-in است (`Licensing:SeatEnforcement:Enabled=false` پیش‌فرض یعنی بدون اعمال سقف، مثل قبل از D-169). وقتی روشن باشد، سقف از payload واقعی می‌آید، نبود/ابطال لایسنس = deny، و bypass نه payload می‌سازد نه صندلی نامحدود.
- کانفیگ: پیش‌فرض `false` در `appsettings.json`؛ روشن فقط در دو پروفایل `launchSettings.json`. راه‌انداز `Start-TradeDevelopment.ps1` با `--no-launch-profile` اجرا می‌کند و `launchSettings.json` را نمی‌خواند؛ مقدار مؤثرش متغیر محیطی ارث‌برده‌شدهٔ نشست است (پایین).

## روشن کردن دوبارهٔ قفل (تست خود قفل سمت مشتری)
ادغام در `main` به‌تنهایی قفل را برنمی‌گرداند، چون `launchSettings.json` روی `main` هم کلید را روشن دارد. مقدار مؤثر اجرای در دست را صریحاً خاموش و برنامه را از نو راه بیندازید:

- اجرای پروفایل (`dotnet run`/Visual Studio): مقدار `Licensing__RuntimeGate__DevelopmentTestBypass` را در `launchSettings.json` در هر دو پروفایل روی `false` بگذارید.
- `scripts/Start-TradeDevelopment.ps1`: این اسکریپت با `--no-launch-profile` سرور را اجرا می‌کند، `launchSettings.json` را نمی‌خواند و کلید را خودش تنظیم نمی‌کند؛ مقدار ارث‌برده‌شدهٔ نشست ملاک است (تنظیم‌نشده یعنی `false`). پیش از اجرا در همان نشست:
  فقط یکی از این دو را اجرا کنید (اجرای هر دو یعنی مقدار دوم برنده است):

  تست قفل:
  ```powershell
  $env:Licensing__RuntimeGate__DevelopmentTestBypass = "false"
  ```

  تست بدون لایسنس با راه‌انداز:
  ```powershell
  $env:Licensing__RuntimeGate__DevelopmentTestBypass = "true"
  ```

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/LicenseRuntimeStateService.cs` — وضعیت واقعی + فلگ جدا.
- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` — عبور گیت زمان‌اجرا با کلید و گارد startup محیط.
- `Server/Infrastructure/Licensing/LicenseRuntimeGateOptions.cs` — تعریف کلید و تفکیک مفهومی.
- `Server/Infrastructure/Access/CompanyModuleActivationService.cs` — دسترسی مؤثر جدا، گزارش ماندگار حقیقی، نوشتن بدون bypass.
- `Server/Api/CompanyModuleAdministrationEndpoints.cs`، `Server/Api/MePermissionsEndpoints.cs` — پروجکشن فلگ جدا؛ `enabledModules` بر اساس دسترسی مؤثر.
- `Server/Pages/Account/Login.cshtml.cs` — پذیرش ورود شرکت با دسترسی مؤثر Development.
- `Server/Api/ApiEndpoints.cs` — استاتوس لایسنس واقعی + فلگ جدا.
- `Server/Program.cs` — پاس‌دادن `IsDevelopment()` به گارد.
- `Server/appsettings.json` (پیش‌فرض خاموش)، `Server/Properties/launchSettings.json` (روشن محلی).
- `ClientApp/src/api/types.ts`، `ClientApp/src/lib/useCompanyPermissions.ts`، `ClientApp/src/components/LicenseActivationPage.tsx` — مصرف فلگ جدا و پیام تفکیک.
- تست‌ها: `tests/Template.Tests/Licensing/DevelopmentTestBypassTests.cs`، `tests/Template.Tests/DevelopmentBypassModuleActivationTests.cs`، `tests/Template.Tests/Integration/DevelopmentTestBypassHttpTests.cs`، افزوده‌های `LoginAuthenticationTests` و تست‌های کلاینت.
- مستندات: `docs/DECISIONS.md` (D-169)، `docs/DEVELOPMENT.md`، `docs/WORK_LOG.md` و همین گزارش.

## تصمیم‌های فنی
- جداسازی «دسترسی مؤثر Development» از «اعتبار لایسنس نصب‌شده» (D-169)؛ جایگزین‌ها و پیامدها در ADR ‏D-169.
- کنترل صندلی (opt-in و پیش‌فرض خاموش) و نوشتن فعال‌سازی عمداً bypass ندارند؛ اگر لایسنس معتبری نصب باشد هر دو مثل حالت عادی کار می‌کنند و نبود/ابطال لایسنس، در صورت روشن‌بودن enforcement صندلی، fail-closed می‌ماند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet build/test` محلی | اجرا نشده | در sandbox این عامل SDK/.NET و دسترسی NuGet وجود ندارد (`dotnet: command not found` و مسدودبودن feed)؛ نتیجهٔ واقعی از CI گیت‌هاب PR #1054 خوانده می‌شود و در توضیح PR ثبت خواهد شد. |
| `npx tsc --noEmit` (ClientApp) | موفق | خروج 0 |
| `npx vitest run` روی `currentPermissionsModules`/`useCompanyPermissions`/`LicenseActivationPage` | موفق، ۶۶/۶۶ | شامل تست فلگ جدا‌ی bypass در parser و هوک |
| `python3 scripts/check_static_assets.py` | موفق | `PASS: no remote CDN asset references found...` |

## امنیت، داده و سازگاری
- هیچ Migration یا تغییر اسکیمایی؛ هیچ ردیف لایسنس/فعال‌سازی/هویت نصب ساخته یا تغییر داده نمی‌شود.
- اعتبارسنجی امضا، trust، مقیدگی نصب و ابطال دست نخورده؛ `ValidatedPayload` جعل یا حذف نمی‌شود.
- احراز هویت، عضویت، نقش، مجوز و جداسازی شرکت/مستأجر بی‌تغییر؛ قفل عملیاتی Vendor همچنان قبل از bypass اعمال می‌شود.
- کلید خارج از Development در startup رد می‌شود؛ پیش‌فرض تولید خاموش است.

## ریسک‌ها و کارهای باقی‌مانده
- موقت است: پس از تکمیل قفل سمت Vendor، کلید، کد وابسته و تست‌های آن حذف شوند (چک‌لیست بازگشت در ADR ‏D-169).
- هر اجرای محلی با پروفایل‌های `launchSettings.json` بدون قفل است؛ برای تست نصب قفل باید آن را خاموش کرد (بالا).
- اجرای دستی روی Windows و تست سرتاسری مرورگر در این محیط انجام نشده؛ پوشش HTTP با هاست تست واقعی (`DevelopmentTestBypassHttpTests`) و CI جای آن را نمی‌گیرد ولی شواهد محیطی در CI ثبت می‌شود.

## شناسه‌های Git
- Branch: `claude/temp-customer-lock-off` (سر PR #1054)؛ کار روی شاخهٔ جلسهٔ Arena انجام و همان کامیت به شاخهٔ PR پوش می‌شود.
- Pull Request: #1054
