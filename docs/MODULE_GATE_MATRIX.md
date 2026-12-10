# ماتریس Module Gate و جداسازی Tenant/Company

- تاریخ: 2026-12-10 — مبنا: `main@73e1bf42`
- وضعیت: گزارش بررسی (بدون تغییر کد). منبع حقیقت کد است: `Server/Infrastructure/Access/ModuleEnforcementPolicy.cs` (Registry) و تست نگهبان `tests/Template.Tests/Architecture/ModuleEnforcementCoverageTests.cs`.
- نتیجهٔ بررسی: **شکاف اثبات‌شدهٔ جدیدی پیدا نشد**؛ تنها شکاف شناخته‌شده HR است (بند ۴). بنابراین کد تغییر نکرد.

## ۱) سطح‌های اعمال و مرجع تصمیم
همهٔ مسیرها یک تصمیم واحد دارند: `ModuleAccessPolicy.EvaluateAsync` ← `CompanyModuleActivationService.EvaluateModuleAccessAsync` (مجوز v1/v2/v3، فعال‌سازی شرکت، Dedicated/Cloud، Tenant از Context سرور). خطای ارزیابی همیشه Fail-closed (503 `module_evaluation_failed`).

| سطح | سازوکار | وضعیت |
|---|---|---|
| ۱ و ۲: HTTP | `CompanyModuleGateMiddleware` + `CompanyModuleEndpointMetadata`؛ مسیر زیر پیشوند ماژول بدون Gate ← 403 `module_policy_missing` | Implemented؛ تست نگهبان روی `EndpointDataSource` واقعی |
| ۳: سرویس مستقیم | `ITradeModuleEntitlement` در `PartyService`، `ProductService`، `ProformaService`، `ImportCaseService`، `TradeBusinessProfileService` | Implemented |
| Background/Export | هیچ Job یا Export متعلق به ماژول وجود ندارد؛ تنها دو HostedService (بررسی Migration و Snapshot توپولوژی) مستقل از ماژول و در Registry ثبت‌اند | تست نگهبان تضمین می‌کند سرویس جدید ثبت‌نشده شکست بخورد |
| UI | پنهان‌سازی منو؛ هرگز مرجع امنیتی نیست | — |

## ۲) نگاشت ماژول به مسیر
| ماژول | پیشوند | Endpoint امروز |
|---|---|---|
| `TRADE_IMPORT` | `/api/v1/trade` | دارد (Party، Product، Proforma، ImportCase، Profile، Reference) |
| `finance`، `sales`، `inventory`، `treasury` | `/api/v1/{کد}` | ندارد؛ پیشوند رزرو است و هر Endpoint جدید بدون Gate رد می‌شود |

## ۳) مسیرهای مستقل از ماژول و مجوز هر مسیر
این فهرست مستقل‌بودن از Entitlement ماژول را نشان می‌دهد، نه یکسان‌بودن احراز هویت همه مسیرها. گروه `/api/v1` به‌طور پیش‌فرض `RequireAuthorization` دارد و هر مسیر ممکن است سیاست دقیق‌تری داشته باشد.

- `GET /api/v1/licensing/status`: صریحاً `AllowAnonymous` است؛ وضعیت نصب/لایسنس را بدون CompanyAccessService یا Claim زیرساختی برمی‌گرداند و باید داده حداقلی و غیرمحرمانه ارائه کند.
- مسیرهای عملیاتی نصب/Provisioning و Import که در `ApiEndpoints` با `RequireClaim(AccountKind=Infrastructure)` مشخص شده‌اند، به حساب زیرساختی نیاز دارند؛ این قاعده را به کل گروه licensing تعمیم ندهید.
- مسیرهای شرکت‌محور مانند فهرست شرکت‌ها، overview و کاربران شرکت از کنترل عضویت/CompanyAccessService استفاده می‌کنند.
- مسیرهای مدیریت Tenant، کاربر، امنیت، کاتالوگ و نقش‌ها سیاست‌های endpoint-specific دارند؛ برای هر مسیر باید metadata و handler واقعی بررسی شود.

`session`، `antiforgery`، `me`، `context`، `companies`، `corporate-groups`، `operator/customer-boundaries`، `provisioning` و `licensing` در Registry از Entitlement ماژول مستقل‌اند؛ این طبقه‌بندی به‌تنهایی مجوز دسترسی ایجاد نمی‌کند.

## ۴) شکاف‌های شناخته‌شده (گزارش، نه تصمیم)
| مورد | وضعیت | اثر | تصمیم لازم |
|---|---|---|---|
| `/api/v1/companies/{id}/org` (HR) | `KnownGapPendingOwnerDecision` (سقف‌دار در تست) | ساختار سازمانی بدون Gate ماژول؛ فقط مجوز `hr.*` و عضویت شرکت | مالک: کد ماژول HR و اینکه در مجوز باشد یا نه |
| `IModuleScopeResolver` | نقطهٔ اتصال بدون پیاده‌سازی | فقط می‌تواند رد کند؛ تا Scope فردی (OD-31/D-141) هست Veto وجود ندارد | تصمیم مدل Individual Scope |
| `MaxConcurrentSessions` | NotImplemented در Runtime | سقف نشست هم‌زمان هنوز enforce نمی‌شود | تصمیم/پیاده‌سازی مستقل سقف نشست |
| Seat / `MaxUsers` | Implemented؛ opt-in با `Licensing:SeatEnforcement:Enabled` | هنگام Provisioning عضویت، سقف `MaxUsers` بررسی می‌شود؛ این قابلیت معادل سقف نشست هم‌زمان نیست | تأیید تنظیم و آزمون استقرار واقعی |

## ۵) ماتریس سناریوهای منفی و شاهد تست (روی `main`)
| سناریو | شاهد | وضعیت |
|---|---|---|
| ناشناس | `AnonymousGets401` در Access/Party/Product/Proforma/ImportCase/Profile/Reference | پوشش دارد |
| کاربر بدون مجوز | `MissingPermissionGets403TradeForbidden` (Party، Product، ImportCase، Profile، Proforma Reference) | پوشش دارد |
| ماژول خریداری‌نشده/غیرفعال | `ActivatedButNotEntitled_IsDenied`، `EntitledNotActivated_IsDenied`، `ProductionDenyAll...Gets403ModuleUnavailable` | پوشش دارد |
| انقضای Cloud فقط همان ماژول؛ Dedicated با پایان پشتیبانی | `Cloud_ExpiredModuleDeniesOnlyThatModule`، `Dedicated_ExpiredSupportNeverBlocksAccess` | پوشش دارد |
| شرکت دیگر (همان Tenant/کاربر) | `ACompanyOfTheSameTenantIsAsInvisible...`، `AnotherCompanyCannotReadOrWrite...`، `ACompanyWithCasesNeverServes...` | پوشش دارد |
| Tenant دیگر | `OtherTenantPartyIsInvisible...`، `OtherTenantProductIsInvisible...`، `CompanyModuleTradeEntitlementTests` (Cross-tenant)، SQL Server: `TradeTenantCompanyIsolation...` | پوشش دارد |
| شرکت بدون Tenant | `TradeTenantlessCompanyHttpTests` | پوشش دارد |
| دور زدن مستقیم API (حروف، `/` پایانی، `%69`، `//`) | `PathVariants_AreGatedExactlyLikeTheCanonicalPath` و `UngatedRouteUnderModulePrefix...` | پوشش دارد |
| Endpoint بی‌Gate زیر پیشوند ماژول | `EndpointUnderModulePrefixWithoutGateIsDeniedByRegistry` | پوشش دارد |
| غیرفعال‌سازی ماژول در HTTP | `TradeLicensedRuntimeHttpTests` (فعال‌سازی و سپس غیرفعال‌سازی `TRADE_IMPORT` برای شرکت) | پوشش دارد؛ این تست ابطال/لغو خود License را اثبات نمی‌کند |
| سرویس مستقیم/Background/Export | `DirectOperationServicesEnforceTheirModule...` و `EveryHostedServiceIsListed...` | این دو تست معماری، وابستگی سرویس و طبقه‌بندی HostedService را کنترل می‌کنند؛ به‌تنهایی اجرای فراخوانی مستقیمِ ردشده را اثبات نمی‌کنند. تست‌های منفی مستقیم باید جداگانه با نام و شاهد مستقل ثبت شوند |

## ۶) اثبات‌نشده (پیشنهاد کار بعدی، بدون ادعا)
- تست Module Gate با **مجوز V3 صادرشده توسط Vendor و ارزیابی‌شدهٔ واقعی** روی Host واقعی Customer تا Route بازرگانی. تست‌های `ModuleEnforcementHttpTests` و `TradeLicensedRuntimeHttpTests` مجوز را با Stub یا امضای خود تست می‌سازند. این کار نیازمند شرکت/عضویت/فعال‌سازی در DB و فرد دارای مجوز Trade است و در این گزارش انجام نشد.
- اجرای تست‌های SQL Server این ماتریس در این گزارش دوباره انجام نشد؛ شاهد، اجرای CI روی `main` است.
