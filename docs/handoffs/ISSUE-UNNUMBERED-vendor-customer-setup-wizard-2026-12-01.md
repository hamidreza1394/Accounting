# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-customer-setup-wizard

- **Issue:** `UNNUMBERED` (مأموریت مستقیم کارفرما: «تکمیل و بازطراحی فرایند راه‌اندازی مشتری در Vendor فرانو» و متمم «حداقل اطلاعات اجباری»، به‌علاوهٔ دو افزودهٔ «یکپارچه‌سازی تقویم شمسی» و «زمان اعتبار نشست Vendor»)
- **Agent/مسئول:** Claude Code (Lead) با Subagentهای `backend-developer`، `frontend-developer`، `documentation-engineer`، `architect`، `security-reviewer` و `code-reviewer`
- **تاریخ:** 2026-12-01
- **وضعیت:** انجام‌شده در شاخه؛ دو تصمیم مالک باز است (پایین). Merge نشده است.

## هدف و معیارهای پذیرش
- [x] ویزارد ۸ مرحله‌ای با پیشرفت ذخیره‌شده در سرور و امکان ادامه (`VendorCustomerSetups`).
- [x] فرم‌های بهبودیافته: مشتری، قرارداد، لایسنس، نصب؛ برچسب «(اختیاری)»، نشانگر اجباری، خطای درون‌خطی فارسی، راهنمای کوتاه.
- [x] حداقل اطلاعات اجباری: فقط نوع و نام مشتری؛ بقیه اختیاری یا قابل تکمیل بعدی.
- [x] پروندهٔ مشتری با تب‌ها و خلاصه؛ دو وضعیت مستقل `softwareStatus` و `profileCompleteness`.
- [x] مراحل ۵ تا ۸ فقط از شاهد واقعی سرور؛ هیچ موفقیت ساختگی در UI.
- [x] شمارهٔ مشتری، کد نصب و شمارهٔ لایسنس خودکار (`CUS-`/`INS-`/`LIC-`) و تغییرناپذیری شماره مشتری و کد نصب.
- [x] بدون ورود دستی Hardware Fingerprint و Installation Key (تست دارد).
- [x] همهٔ تاریخ‌های Vendor با یک کامپوننت شمسی، انتخاب و تایپ دستی، بدون جابه‌جایی روز (افزودهٔ تقویم).
- [x] انقضای نشست پس از ۳۰ دقیقه عدم فعالیت با تمدید Sliding و پیام پایان نشست (افزودهٔ نشست؛ D-126).
- [x] تست‌ها، اسکرین‌شات، مستندات و PR بدون Merge.

## خلاصه تغییرات
- **نشست (D-126):** Cookie برنامه از ۱۵ دقیقهٔ مطلق به ۳۰ دقیقه عدم فعالیت با Sliding رفت؛ بدون افزایش عمر هیچ Token (Vendor فقط Cookie دارد). Security stamp هر ۱ دقیقه بررسی و `amr` حفظ می‌شود. پس از تغییر رمز و فعال‌سازی TOTP، نشست جاری با `RefreshSignInAsync` حفظ و نشست‌های دیگر باطل می‌شوند. کلاینت (`sessionMonitor`) با پاسخ 401 به صفحهٔ ورود برمی‌گردد و پیام «نشست شما پایان یافت» نشان می‌دهد؛ keep-alive فقط با تعامل واقعی کاربر.
- **تقویم شمسی:** `JalaliDateField` با تایپ دستی (ارقام فارسی/عربی/لاتین) و خطای درون‌خطی. جایگزینی `input type="date"` در فرم قرارداد، لایسنس و فروش. روز تاریخ‌ها با نیمه‌شب UTC و بدون جابه‌جایی. پیش‌فرض شروع قرارداد = روز محلی؛ پیش‌فرض شروع لایسنس = روز UTC (چون `VendorProvisioningLicenseResolver` مقدار `ValidFromUtc > now` را رد می‌کند).
- **بک‌اند ویزارد (D-127):** Migration افزایشی `20261201064250_VendorCustomerSetupWizard`؛ endpointهای `/api/vendor/customer-setups` و `GET /api/vendor/customers/{id}/summary`؛ نرمال‌سازی و اعتبارسنجی شناسه‌ها (رقم کنترل کد ملی)؛ شماره‌گذاری خودکار با تلاش مجدد.
- **رابط ویزارد:** `CustomerSetupWizard`، `CustomerProfile`، `CustomerSummary`؛ ورود از فهرست مشتریان و منو.
- **اصلاحات بازبینی:** اتصال لایسنس به نصب در شاهد مرحلهٔ ۵؛ `/complete` همهٔ مراحل حیاتی را دوباره می‌سنجد؛ کد `setup_provisioning_installation_mismatch`؛ سقف شمارهٔ صریح (۶ رقم) در برابر سقف تولید (۹ رقم)؛ جلوگیری از نشت کد ملی در Log هنگام تعارض Unique و Log ساخت‌یافته در catchهای تعارض.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authentication/`: `VendorSessionPolicy.cs` (جدید)، `VendorPasswordChangeEndpoints.cs`، `VendorAuthenticationEndpoints.cs`؛ و `Program.cs` — نشست.
- `Vendor/Vendor.Persistence/Domain/VendorCustomerSetup.cs` (جدید)، `VendorBusinessEntities.cs`، `VendorDbContext.cs`، `DependencyInjection.cs`، `Migrations/20261201064250_VendorCustomerSetupWizard*.cs`، Snapshot.
- `Vendor/Vendor.Host/Authorization/VendorCustomerSetupEndpoints.cs`، `VendorCustomerSetupRules.cs`، `VendorCustomerProfileRules.cs`، `VendorBusinessDetailRules.cs`، `VendorBusinessNumbering.cs`، `VendorUniqueConflictLog.cs` (جدید)، `VendorBusinessEndpoints.cs`.
- فقط افزودن Log (بدون تغییر رفتار): `VendorSalesEndpoints.cs`، `VendorProvisioningEndpoints.cs`، `VendorApprovalEndpoints.cs`، `Signing/VendorLicenseIssuanceService.cs`، `Signing/VendorLicenseAmendmentIssuanceService.cs`، `Signing/VendorOfflineRevocationIssuanceService.cs`.
- `Vendor/Vendor.Web/src/`: `CustomerSetupWizard.tsx`، `CustomerProfile.tsx`، `CustomerSummary.tsx`، `lib/customerSetup.ts`، `lib/customerProfile.ts`، `lib/vendorApi.ts`، `lib/sessionMonitor.ts`، `lib/jalali.ts`، `components/ui/JalaliDateField.tsx`، `components/forms/vendor-field.tsx`، چهار فرم، `BusinessLists.tsx`، `App.tsx`، `VendorSales.tsx`، `VendorApprovals.tsx`، `styles/index.css` و تست‌ها.
- `Vendor/Vendor.Host/wwwroot` — خروجی build کلاینت (طبق روال مخزن ردیابی می‌شود).
- `tests/Vendor.Host.Tests/`: `VendorSessionPolicyTests.cs`، `VendorCustomerSetupRulesTests.cs`، `VendorCustomerSetupHttpIntegrationTests.cs` (جدید)؛ `VendorAuthenticationSecurityTests.cs` و `VendorCustomerMutationHttpIntegrationTests.cs` (افزودن فیلدهای اجباری جدید به بدنه؛ هیچ Assertionی ضعیف نشد).
- `docs/DECISIONS.md` (D-126، D-127 و اصلاحیهٔ تاریخ‌دار D-127)، `docs/VENDOR_CUSTOMER_SETUP.md` (جدید)، `docs/SECURITY.md`، این handoff، `docs/WORK_LOG.md`، `docs/PROJECT_STATUS.md`.

## تصمیم‌های فنی
- **D-126:** انقضای عدم فعالیت ۳۰ دقیقه، Sliding، بدون سقف مطلق (سقف مطلق و «خروج از همهٔ دستگاه‌ها» تصمیم مالک است).
- **D-127:** ویزارد روی رکوردهای موجود ساخته می‌شود؛ Schema فقط افزایشی؛ وضعیت مراحل فقط از شاهد. اصلاحیهٔ پس از پیاده‌سازی (کدهای Audit با خط تیره، مرحلهٔ ۵ مطابق D-109، ارجاع D-113 به‌جای D-106 نادرست، شرط `AcknowledgedAtUtc` و …) به‌صورت بند تاریخ‌دار اضافه شد؛ متن تصمیم دست نخورد.
- **بدون تغییر:** Signer و کلید خصوصی، Runtime Gate، Provisioning v5 (بدون ارتقا به v6)، D-106، توپولوژی دیتابیس، CNG/Key Ceremony، SoftHSM.

## بررسی و آزمون (اجرای واقعی Lead، 2026-12-01، روی آخرین کد)
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Vendor.sln -c Release` | موفق | ۰ خطا |
| `dotnet test tests/Vendor.Host.Tests -c Release --no-build` با SQL Server 2022 واقعی (Docker محلی) | موفق | ۸۲۶ اجرا: ۸۰۷ پاس، ۰ شکست، ۱۹ Skip (وابسته به محیط: PKCS#11/SoftHSM، Windows CNG، ماتریس DevelopmentSetup) |
| `npm run typecheck` (Vendor.Web) | موفق | |
| `npx vitest run` (Vendor.Web) | موفق | ۲۳ فایل، ۲۳۸ تست، همه پاس |
| `npm run build` و بودجهٔ حجم | موفق | بزرگ‌ترین JS برابر 93913 بایت gzip (سقف 102400)؛ بزرگ‌ترین CSS برابر 14911 (سقف 20480) |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۶۶ از ۶۶ |
| `python3 scripts/check_static_assets.py` | موفق | PASS |
| `git diff --check` | موفق | |
| `dotnet ef migrations has-pending-model-changes` | موفق (توسط `backend-developer`) | «No changes have been made to the model since the last migration.» |
| CI گیت‌هاب | در انتظار | پس از Push بررسی می‌شود |
| `dotnet test Template.sln` (کل مخزن) | اجرا نشد | تغییری خارج از Vendor نیست؛ CI اجرا می‌کند |
| E2E با Backend واقعی در مرورگر | اجرا نشد | اسکرین‌شات‌ها با Chrome واقعی ولی پاسخ API شبیه‌سازی‌شده |
| `npm audit` | اجرا نشد | ۵ هشدار وابستگی Dev از پیش وجود داشت |

### اسکرین‌شات‌ها (Chrome واقعی، build نهایی، API شبیه‌سازی‌شده با دادهٔ فرضی)
- `docs/handoffs/assets/vendor-customer-setup-01-customer-list.png`
- `docs/handoffs/assets/vendor-customer-setup-02-wizard-step1-customer.png`
- `docs/handoffs/assets/vendor-customer-setup-03-customer-profile-summary.png`
- `docs/handoffs/assets/vendor-customer-setup-04-wizard-step4-installation.png`
- `docs/handoffs/assets/vendor-customer-setup-05-wizard-step5-issuance.png`
- `docs/handoffs/assets/vendor-customer-setup-06-license-form-jalali.png`
- `docs/handoffs/assets/vendor-customer-setup-07-jalali-calendar-open.png`
- `docs/handoffs/assets/vendor-customer-setup-08-jalali-typed-invalid.png`
- `docs/handoffs/assets/vendor-customer-setup-09-wizard-mobile-390.png`

## بازبینی‌ها
| بازبین | مدل | نتیجه |
|---|---|---|
| `architect` (طراحی قرارداد) | opus | ۴ مورد مسدودکننده در طراحی؛ همه پیش از پیاده‌سازی اصلاح شد |
| `security-reviewer` (نشست D-126) | opus | ۱ Medium (خروج پس از تغییر رمز/TOTP)؛ اصلاح شد و تست جهش‌یافته آن را ثابت کرد |
| `architect` (پیاده‌سازی) | opus | بدون Blocking؛ ۱ اصلاح کد و ۴ اصلاح مستند؛ همه انجام شد |
| `code-reviewer` | sonnet | بدون Blocking؛ ۴ Important و ۴ Medium/Low؛ همه اصلاح یا مستند شد |
| `security-reviewer` (پیاده‌سازی) | opus | بدون Critical/High؛ ۱ Medium (تصمیم مالک: PII) و ۴ Low؛ Lowها اصلاح شد |
| بازبینی دوباره امنیتی و معماری اصلاحات | opus | بدون Blocking؛ ۲ Low امنیتی و ۶ اصلاح متنی؛ همه انجام شد |

## امنیت، داده و سازگاری
- Migration فقط افزایشی است (ستون‌های nullable، جدول جدید، CHECKهای `IS NULL OR …`، ایندکس‌های یکتای فیلترشده روی ستون‌های تازه). فقط روی دیتابیس‌های آزمایشی موقت اعمال شد (Up → Down → Up). **روی هیچ دیتابیس واقعی اعمال نشده است.**
- تغییرات ناسازگار عمدی API: `customerType` در ایجاد مشتری، `deploymentType` در ایجاد نصب و `maxCompanies` در ایجاد لایسنس اجباری شد؛ شماره مشتری و کد نصب پس از ایجاد تغییرناپذیرند؛ `PUT` مشتری/قرارداد/نصب جایگزینی کامل فیلدهاست. تنها کلاینت فعلی (Vendor Web) به‌روز شده است.
- کد ملی و شناسه‌ها در Log، Audit و پیام خطا نمی‌آیند (تست دارد). در همهٔ محیط‌ها جز Development/Testing (Production، Staging و هر نام ناشناخته؛ Fail-closed) دو رویداد EF Core یعنی `CoreEventId.SaveChangesFailed` (دستهٔ `Microsoft.EntityFrameworkCore.Update`) و `RelationalEventId.CommandError` (دستهٔ `Microsoft.EntityFrameworkCore.Database.Command`) **در مبدأ** با `ConfigureWarnings(w => w.Ignore(...))` روی `VendorDbContext` غیرفعال می‌شوند (`VendorLoggingPrivacy`، از `Program.cs` با `builder.Services` اعمال می‌شود)؛ پس هیچ قاعدهٔ Logging، حتی قاعدهٔ مخصوص Provider (مثل `Logging:Console:LogLevel:Microsoft.EntityFrameworkCore=Trace`)، نمی‌تواند آن‌ها را برگرداند. فیلتر دسته‌ای قبلی (`AddFilter(..., None)`) با همین قاعدهٔ مخصوص Provider دور زده می‌شد (اثبات RED روی SQL Server واقعی). سایر رویدادها و دسته‌های EF Core عادی لاگ می‌شوند؛ در Development/Testing لاگ EF عادی است و `VendorUniqueConflictLog` فقط نام جدول و ایندکس را ثبت می‌کند. محدودیت: تضمین فقط برای مقصد `ILogger` است (`DiagnosticListener` و Interceptorها هنوز متن استثنا را می‌گیرند؛ Vendor هیچ‌کدام ثبت نکرده و هر ابزار EF آینده مثل OpenTelemetry باید آن را پاک‌سازی کند)، و فقط `VendorDbContext` پوشش داده می‌شود و اگر DbContext دیگری با داده حساس اضافه شود باید همین پیکربندی را بگیرد.
- کنترل دسترسی منبع‌محور مشتری، Anti-forgery و RowVersion روی همهٔ Mutationها؛ پیوند رکورد مشتری دیگر رد می‌شود (تست دارد).
- هیچ CDN، فونت یا آیکون بیرونی اضافه نشد.

## ریسک‌ها و کارهای باقی‌مانده
- **تصمیم مالک (NeedsApproval) — دادهٔ شخصی:** کد ملی، شناسهٔ ملی، ایمیل و تلفن برای هر دارندهٔ `CustomersRead`، از جمله در فهرست، بدون Mask برمی‌گردد و مشاهدهٔ آن Audit نمی‌شود. پیشنهاد: حذف از فهرست، Mask در جزئیات مگر با مجوز اختصاصی، Audit مشاهدهٔ کامل.
- **تصمیم مالک — لایسنس شرکت‌محور (payload v2):** تا Gate دوکلیدی v5 خاموش است، مرحلهٔ ۶ با `provisioning_company_reference_mapping_required` بسته می‌ماند و چنین راه‌اندازی‌ای به `Active` نمی‌رسد.
- **تصمیم مالک — نشست:** سقف مطلق نشست (مثلاً ۸ تا ۱۲ ساعت) و «خروج از همهٔ دستگاه‌ها» پیاده نشده است؛ خروج فعلی Cookie همان مرورگر را پاک می‌کند.
- **کاستی‌های کوچک:** نوار اقدام چسبان مرحلهٔ ۵ در اسکرین‌شات تمام‌صفحه روی محتوای پایین صفحه افتاده است (بررسی در مرورگر واقعی لازم)؛ ویزارد نگهبان «فرم ذخیره‌نشده» ندارد؛ وضعیت ویزارد LicenseId داخل payload درخواست Provisioning را با لایسنس ویزارد مقایسه نمی‌کند (فقط اطلاعاتی؛ D-097)؛ تب «تاریخچه و Audit» و تمدید/تعلیق/ابطال از پرونده خارج از دامنه است.
- **وابستگی شاخه:** این شاخه روی شاخهٔ PR #854 (و #853، #852) بنا شده است، چون کامپوننت‌های مشترک فرم (مثلاً `JalaliDateField`) هنوز در `main` نیستند. ترتیب ادغام: #852 ← #853 ← #854 ← این PR.

## شناسه‌های Git
- Branch: `feat/vendor-customer-setup-wizard`
- Commitها: `afd7879`، `1fe9484`، `fa590e7`، `c8fbf21`، `4e1fde7`، `651f1c6`، `f882d87` و Commit نهایی این تحویل
- Pull Request: #858 (base: `chore/vendor-provisioning-qa-docs`؛ Merge نشده)

## اصلاح یافته‌های CodeRabbit روی PR #853 (2026-12-02)
- **Logging (M4):** رویدادهای `SaveChangesFailed` و `CommandError` در Production و Staging در مبدأ غیرفعال‌اند (بخش «امنیت، داده و سازگاری» بالا). اثبات: RED روی SQL Server واقعی با قاعدهٔ مخصوص Provider؛ سپس GREEN؛ تست جهش ۵ شکست.
- **SelectField / Session Monitor / Wizard (8b، 7، 5):** هر کدام با تست‌هایی که روی کد قبلی شکست می‌خورند و روی کد جدید می‌گذرند.
- **تصمیم‌های مالک:** Deadlock/1205 خارج از دامنه؛ Payload قدیمی بدون `licenseId` Fail-closed و بدون Backfill؛ پاسخ پس از Commit در `/complete` بدون تغییر.
- **یافتهٔ 6 — دقت مبلغ قرارداد (Implemented، D-128، گزینهٔ C مصوب مالک):** خروجی API رشتهٔ اعشاری دقیق با دو رقم اعشار؛ ورودی هم JSON number قدیمی و هم رشتهٔ دقیق؛ Converter سمت سرور (`VendorExactDecimalJsonConverter`) و `lib/amount.ts` سمت کلاینت بدون `Number`؛ بیش از دو رقم اعشار، رشتهٔ نامعتبر و سرریز رد می‌شود (نه گرد). تست: `VendorExactDecimalJsonTests`، یک بلوک HTTP روی SQL Server واقعی، `amount.test.ts`، `ContractForm.test.tsx`، `CustomerProfile.test.tsx`. بدون تغییر Schema/Migration.
- **اعتبارسنجی واقعی:** `Vendor.Host.Tests` ۸۶۳ اجرا / ۸۴۴ موفق / ۰ شکست / ۱۹ Skip محیطی؛ `Vendor.Web` ۲۵۵ تست موفق، typecheck و build موفق؛ `vendor-ui` ۶۶/۶۶؛ CI روی `24c1a96e`: ۱۸ success و ۱ neutral (CodeRabbit).
- **بازبینی مستقل:** `security-reviewer` و `code-reviewer` روی `4bda8335..aba061c1`؛ نتیجه در گزارش نهایی ثبت می‌شود.
- **یافته‌های دور آخر بازبینی (2026-12-02، پس از Option C):** (الف) Converter مبلغ: نمایش توانی نادقیق (`1e-30`) دیگر بی‌صدا گرد نمی‌شود و `400` می‌گیرد. (ب) `parseAmount`: جداکنندهٔ هزارگان فقط در گروه‌های سه‌رقمی؛ `1250,50` رد می‌شود. (پ) `SelectField`: حرکت اشاره‌گر پس از حرکت کیبورد دیگر Tab را به انتخاب گزینهٔ Hover تبدیل نمی‌کند. (ت) `sessionMonitor`: ورودی قدیمی‌تر از پنجرهٔ Idle پس از شکست‌های پیاپی Keep-alive نشست را تمدید نمی‌کند. (ث) Wizard: اگر مشتری ثبت شود ولی شروع راه‌اندازی شکست بخورد، فرم مشتری حذف و فقط «تلاش دوباره برای شروع راه‌اندازی» نمایش داده می‌شود (مشتری دوم ساخته نمی‌شود). هر مورد با تستی که روی کد قبلی شکست می‌خورد. توضیح Program.cs اصلاح شد.
- **بدون تغییر عمدی (False Positive / خارج دامنه):** رشتهٔ CodeRabbit روی `CustomerForm` (پاک‌شدن شناسه‌های مشتری بدون نوع): سرور هر شناسهٔ وابسته به نوع را برای نوع تهی با `customer_type_mismatch` رد می‌کند (`VendorCustomerProfileRules.TryNormalize`، تست `NationalCodeIsRejectedForLegalAndUnknownTypes`)، پس چنین مشتری هرگز شناسهٔ ذخیره‌شده ندارد. کلید Space/Enter در type-ahead چندکلمه‌ای `SelectField` یک بهبود دسترس‌پذیری خارج از دامنه است.
