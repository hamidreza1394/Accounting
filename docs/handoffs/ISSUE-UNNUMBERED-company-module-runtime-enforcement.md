# تحویل فنی: اعمال سه‌لایهٔ دسترسی ماژول‌های شرکت در زمان اجرا، پالایش `/api/v1/me/permissions` و جایگزینی کنترل‌شدهٔ `DenyAllTradeModuleEntitlement`

## خلاصه اجرایی
این برش (گام ۴ نقشهٔ راه جداسازی مستأجر و فعال‌سازی ماژول‌های شرکت بر پایهٔ PRهای `#871`، `#872` و `#873`) اعمال بلادرنگ و بدون کشِ فرمول زیر را در هر سه لایهٔ زمان اجرا تکمیل می‌کند:

```text
EffectiveModuleEnabled(companyId, subsystemCode)
  = LicenseUsable
    && LicenseEntitles(companyId, subsystemCode)
    && CompanyModuleActivation(companyId, subsystemCode).IsEnabled
```

در کنار این سه لایه، پاسخ `GET /api/v1/me/permissions` وضعیت مؤثر ماژول‌های شرکت فعال و کدهای مجوز پالایش‌شده با ماژول‌های فعال را بدون شکستن قراردادهای کلاینت/E2E بازمی‌گرداند (صرفاً راهنمای UI طبق `D-071`) و پیاده‌سازی نگه‌دارندهٔ `DenyAllTradeModuleEntitlement` به‌صورت کنترل‌شده با `CompanyModuleTradeEntitlement` واقعی جایگزین شده است.

## معماری اعمال سه‌لایه (Defense in Depth)
1. **لایهٔ ۱ — میان‌افزار خط لولهٔ HTTP (`CompanyModuleGateMiddleware`):**
   - پس از `UseAuthorization()` ثبت شده و روی تمام مسیرهای دارای `TradeGateMarker` یا `CompanyModuleEndpointMetadata` هدرهای `Cache-Control: no-store` و `Pragma: no-cache` را اعمال و مرز مستأجر (`TrustedTenantResolver`) را بررسی می‌کند (`Unresolved` -> `404 NotFound`).
   - برای Endpointهای عمومی ماژول (`CompanyModuleEndpointMetadata`) پیش از ورود به هندلر: سازگاری متد HTTP با `Intent`، اعتبارسنجی `application/json` (`415`) و توکن ضدجعل CSRF (`400`) در عملیات نوشتن، احراز هویت کاربر (`401`)، زمینهٔ کاری یا عضویت شرکت (`409` / `404`)، باز بودن دورهٔ مالی در عملیات نوشتن (`409`) و ارزیابی بلادرنگ `CompanyModuleActivationService.EvaluateModuleAccessAsync` (`403 module_unavailable`) را اجرا و زمینهٔ تأییدشده را با کلید خصوصی غیرقابل‌جعل در `HttpContext.Items` ذخیره می‌کند.
2. **لایهٔ ۲ — فیلتر Endpoint (`CompanyModuleEndpointFilter` + `.RequireCompanyModule(...)` و `TradeAccessFilter`):**
   - `.RequireCompanyModule(...)` در زمان راه‌اندازی تطابق پیشوند مجوز عملیاتی با `subsystemCode` را اعتبارسنجی می‌کند.
   - `CompanyModuleEndpointFilter` حتی اگر خارج از میان‌افزار فراخوانی شود، بررسی لایهٔ ۱ را fail-closed تکرار کرده و سپس مجوز عملیاتی RBAC را از `CompanyAccessService.HasPermissionAsync` استعلام می‌کند (`403 module_forbidden`).
   - در زیرسیستم بازرگانی (`TRADE_IMPORT`)، `TradeAccessFilter` -> `TradeAccessGate` ابتدا `ITradeModuleEntitlement` (`CompanyModuleTradeEntitlement`) و سپس مجوزهای عملیاتی `trade.*` را بررسی می‌کند.
3. **لایهٔ ۳ — محافظ سرویس دامنه/کاربرد (`CompanyModuleServiceGuard` + `PartyService` / `ProductService`):**
   - `CompanyModuleServiceGuard` در لایهٔ سرویس‌های Core، مرز مستأجر، دسترسی شرکت، وضعیت لایسنس + فعال‌سازی شرکت و مجوز RBAC را مستقل از HTTP بررسی می‌کند.
   - `PartyService` و `ProductService` در `Trade.Application` وابستگی اجباری `ITradeModuleEntitlement` دریافت کرده و پیش از هر عملیات خواندن یا نوشتن (`ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`) فعال بودن `TRADE_IMPORT` را برای `context.TenantId` بررسی می‌کنند (`ModuleUnavailable` -> `403 trade_module_unavailable`).

## رفتار حالت `Restricted` و عدم کش
- در هر فراخوانی، پاکت امضاشدهٔ لایسنس از مسیر `ICustomerLicenseRuntimeEvaluator` (شامل امضا، اتصال نصب، زنجیرهٔ اعتماد، زمان و ابطال آفلاین) و ردیف `CompanyModuleActivations` بدون هیچ کش درون‌حافظه‌ای خوانده می‌شود.
- در وضعیت `LicenseStatus.Restricted`:
  - همهٔ عملیات نوشتن (`isWriteIntent = true`) با `license_restricted` رد می‌شوند.
  - در استقرار `Dedicated` خواندن برای شرکت‌های دارای سقف لایسنس و فعال‌سازی معتبر مجاز می‌ماند (`D-059 §7` / `D-098`)، اما در استقرار `Cloud` خواندن نیز پس از پایان مهلت با `license_cloud_expired` مسدود می‌شود.

## تفکیک مجوزهای خام نقش از مجوزهای مؤثر راهنمای UI (`GET /api/v1/me/permissions`)
- `CompanyAccessService.GetGrantedPermissionCodesAsync` طبق `D-074 §1` بدون تغییر باقی مانده و همچنان حقیقت خام مجوزهای اعطاشده به نقش‌های شرکت را برمی‌گرداند تا صفحات مدیریت نقش‌ها دچار پنهان‌سازی گمراه‌کننده نشوند.
- `CompanyModulePermissionClassifier` پیشوندهای ماژولی (`finance.*` -> `finance`, `sales.*` -> `sales`, `inventory.*` -> `inventory`, `treasury.*` -> `treasury`, `trade.*` -> `TRADE_IMPORT`) را تشخیص می‌دهد و مجوزهای هسته (`users.*`, `roles.*`, `hr.*`, `corporate-groups.*`, `consolidation.*`, `reporting.*` و ...) را بدون تغییر عبور می‌دهد.
- `GET /api/v1/me/permissions`:
  - مرز `TrustedTenantResolver` را بررسی می‌کند.
  - مجوزهای متعلق به زیرسیستم‌های غیرفعال را از `company.permissionCodes` حذف می‌کند.
  - فیلدهای افزایشی و سازگار با عقب `company.enabledModules` و `company.modules` (صرفاً وضعیت بولین هر زیرسیستم، بدون افشای `updatedByUserId`، `changeReason`، `rowVersion` یا `denyCode`) را بازمی‌گرداند.

## فایل‌های کلیدی تغییریافته
- `Server/Infrastructure/Access/CompanyModulePermissionClassifier.cs`
- `Server/Infrastructure/Access/CompanyModuleActivationService.cs`
- `Server/Infrastructure/Access/CompanyModuleRuntimeGate.cs`
- `Server/Infrastructure/Trade/CompanyModuleTradeEntitlement.cs` (و حذف `DenyAllTradeModuleEntitlement.cs`)
- `Modules/Trade/Trade.Application/Parties/{PartyDtos.cs,PartyService.cs}` و `Products/{ProductDtos.cs,ProductService.cs}`
- `Server/Api/Trade/{TradePartyEndpoints.cs,TradeProductEndpoints.cs}`
- `Server/Api/MePermissionsEndpoints.cs` و `Server/Program.cs`
- تست‌ها: `CompanyModuleTradeEntitlementTests.cs`، `CompanyModuleRuntimeGateTests.cs`، `Integration/TradeLicensedRuntimeHttpTests.cs` و به‌روزرسانی `TradeEndpointGateTests.cs`، `MePermissionsEndpointTests.cs`، `TradePartyServiceTests.cs` و `TradeProductServiceTests.cs`

## بازگشت‌پذیری (Rollback)
این برش هیچ تغییر Schema یا مهاجرت دیتابیس جدیدی ندارد؛ بازگردانی کامیت این PR بدون نیاز به `Down` مهاجرت، کد زمان اجرا را به وضعیت PR `#873` برمی‌گرداند.
