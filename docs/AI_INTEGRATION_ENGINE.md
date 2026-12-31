# Universal AI Integration Engine — معماری و پیاده‌سازی فاز ۱

- **Issue:** [#1084](https://github.com/hamidreza1394/Accounting/issues/1084)
- **وضعیت کد:** `Implemented` در شاخه کاری؛ **وضعیت اجرا:** `.NET CI` روی commit `c2d00c1` موفق است — [run `52714752474`](https://github.com/hamidreza1394/Accounting/actions/runs/52714752474). اجرای محلی .NET در sandbox انجام نشده است.
- **مبنای طراحی:** Modular Monolith و جهت وابستگی موجود در [`ARCHITECTURE.md`](ARCHITECTURE.md)؛ سند Proposed مربوط به PR #1081 به‌تنهایی مجوز Provider واقعی یا endpoint جدید نیست.

## ۱. مرز و جهت وابستگی

پروژهٔ `Modules/AI/AI.Core` هستهٔ مستقل و provider-neutral است:

```text
Server ───────▶ AI.Core
Template.Tests ─▶ AI.Core
AI.Core ───────▶ فقط BCL / System.Text.Json
```

`AI.Core.csproj` هیچ `ProjectReference` و هیچ `PackageReference` ندارد و به `Server`، `Domain`، EF Core، `DbContext`، entityهای فرانو یا SDK شرکت/مدل خاصی وابسته نیست. `Server` فقط مصرف‌کنندهٔ قراردادهاست. تست‌ها در پروژهٔ موجود `Template.Tests` قرار دارند تا پروژه و shard test جدید و change در baseline Skip معرفی نشود.

## ۲. قراردادهای پیاده‌شده

| مرز | قرارداد و مسیر | مسئولیت فاز ۱ |
|---|---|---|
| Provider | `Abstractions/IAiProvider.cs` و مدل‌های `AiProviderRequest`/`AiProviderResponse` | درخواست/پاسخ خنثی از vendor، capability، usage، tool proposal و correlation |
| Registry / Resolution | `Registry/AiProviderRegistry.cs` و `AiProviderResolver.cs` | ثبت صریح provider/model، اولویت، enabled، انتخاب بر اساس capability و fail-closed |
| Orchestration | `Engine/AiEngine.cs` | ساخت request از catalog، timeout، cancellation و validation پاسخ |
| Host | `Host/IHostConnector.cs` و `Host/AiHostContext.cs` | resolving هویت و scope معتبر و re-authorization در لحظه اجرا |
| Tool | `Tools/AiToolCatalog.cs`، `IAiToolExecutor.cs` و metadata نوع‌دار | schema ورودی/خروجی، allowlist سمت سرور و اجرای فقط Read در این فاز |
| External API | `ExternalApi/` | connection/operation allowlist، adapter contract، validation پاسخ و projection بدون URL دلخواه |
| Form | `Host/AiFormContext.cs`، `Host/AiFormContextValidator.cs` و `HostConnectorGuard` | شناسه/نسخه فرم، فیلدهای مجاز، نوع/عنوان/الزام/قواعد، مقادیر جاری و read-only؛ validation fail-closed |
| Errors | `Errors/` | کدهای stable snake_case، typed exceptions و normalization بدون کپی متن exception |
| Options | `Configuration/` | Options Pattern برای host، credential reference، endpoint/model و validation |

هیچ Provider SDK، HTTP client واقعی، endpoint مکالمه، UI، persistence، migration یا ابزار مالی افزوده نشده است.

## ۳. مرز اعتماد و امنیت

1. **Host authority:** `TenantId`، `CompanyId`، `FiscalPeriodId`، کاربر جاری و permissions فقط از `IHostConnector` و سرویس‌های معتبر سمت سرور resolve می‌شوند. این مقادیر در `AiEngineRequest`، `AiProviderRequest` و `AiToolCall` وجود ندارند.
2. **Tool allowlist:** مدل فقط تعریف‌های Read ثبت‌شده را دریافت می‌کند. `AiToolCatalog` قبل از executor، schema و host authorization را بررسی می‌کند. R4 در ثبت رد می‌شود و Draft/Write/External در فاز ۱ اجرا نمی‌شوند؛ metadata آن‌ها فقط برای مرز آینده و fail-closed است.
3. **No arbitrary execution:** قرارداد executor فقط به سرویس‌های رسمی host ارجاع می‌دهد. هیچ API برای SQL، shell، filesystem یا اجرای کد مدل وجود ندارد.
4. **External API:** `ExternalApiRequest` فقط `ConnectionId` و `OperationId` می‌پذیرد؛ URL و credential در آن نیست. مقصد فقط در options سروری است. registry operationهای ثبت‌شده را enforce می‌کند و پاسخ خارجی قبل از projection اعتبارسنجی می‌شود.
5. **Endpoint policy:** external endpoint باید HTTPS باشد و userinfo، query، fragment، localhost و IPهای loopback/private/link-local را رد می‌کند. در این فاز هیچ درخواست شبکه‌ای انجام نمی‌شود. adapter واقعی آینده باید DNS resolution و هر redirect را دوباره و قبل از اتصال بررسی کند؛ این الزام باقی‌ماندهٔ امنیتی است، نه ادعای Verified.
6. **Form context:** `HostConnectorGuard.ResolveFormContextAsync` metadata و current values را از host معتبر می‌گیرد و نسخه، field definitions و مقادیر را fail-closed validation می‌کند. دادهٔ کلاینت/مدل هرگز منبع مجوز نیست و `IsReadOnly` بخشی از قرارداد است.
7. **Secrets:** options فقط `CredentialReference` به User Secrets/Secret Store/Environment می‌پذیرد. مقدار secret در source، configuration tracked، log یا تست وجود ندارد. `ToString` endpoint و credential reference را redact می‌کند.
8. **Errors:** `AiErrorNormalizer` پیام خروجی را فقط از `AiErrorCatalog` می‌سازد؛ متن exception، payload یا provider internals کپی نمی‌شوند.

## ۴. Options و DI

بخش `Ai` توسط `Server/Infrastructure/AI/AiCoreServiceCollectionExtensions.cs` با Options Pattern bind و `ValidateOnStart` می‌شود. ثبت‌های موجود فقط options، provider registry/resolver و external connection registry هستند. `IHostConnector` و adapterهای واقعی در این فاز ثبت نمی‌شوند؛ host باید آن‌ها را صریح و با lifetime سازگار ثبت کند و سپس engine/catalog/client را compose کند. این fail-closed است: نبود host یا adapter به معنی اجرای عملیات نیست.

نمونهٔ ساختاری (مقادیر واقعی و secret در User Secrets/Secret Store):

```json
{
  "Ai": {
    "DefaultProviderId": "example-provider",
    "DefaultModelId": "example-model",
    "Providers": [
      {
        "ProviderId": "example-provider",
        "ModelId": "example-model",
        "BaseUrl": "https://provider.example/v1",
        "CredentialReference": "example-secret-reference",
        "Timeout": "00:00:30"
      }
    ],
    "ExternalApiConnections": []
  }
}
```

## ۵. آزمون‌های قرارداد

فایل‌های `tests/Template.Tests/AI/` Fake Provider، Fake Host، Fake Tool Executor و Fake API Adapter را بدون اینترنت، API Key و دیتابیس واقعی استفاده می‌کنند و سناریوهای زیر را پوشش می‌دهند:

- registration، duplicate، priority، disabled، resolution و unsupported capability،
- malformed provider response و tool arguments،
- provider/tool/external timeout و caller cancellation، از جمله adapterهایی که token را نادیده می‌گیرند،
- invalid input، reserved context keys، unauthorized host، malformed output و adapter exception،
- read-only/write/R4 policy، fiscal-period scope، form metadata، endpoint/SSRF policy و redaction،
- Unicode/integer/date-time field rules، repeated schema rules، immutable registration snapshots،
- architecture dependency و publish allow-list.

**نتیجهٔ اجرا:** `.NET CI` روی `c2d00c1` موفق بود ([run `52714752474`](https://github.com/hamidreza1394/Accounting/actions/runs/52714752474))؛ Build، هر دو Test shard، Publish، Windows Publish، E2E، Client، Scripts، Secret Scan و skipped-test identity gate سبز بودند. `dotnet restore/build/test` محلی در sandbox اجرا نشده است؛ tree-sitter فقط syntax check است.

## ۶. باقی‌مانده و ریسک‌ها

- شواهد CI بالا مربوط به کد `c2d00c1` است؛ هر تغییر کد بعدی باید روی runner دارای .NET 10 دوباره اجرا شود.
- تولید adapter واقعی Provider/HTTP، Host Connector فرانو و toolهای تجاری در فازهای بعدی است؛ هیچ اتصال زنده یا دادهٔ واقعی ارسال نشده است.
- کنترل DNS/redirect در adapter واقعی خارجی هنوز باید پیاده‌سازی و تست شود؛ core فعلی هیچ HTTP clientی ندارد.
- اجرای Draft/Write و جریان confirmation مالی عمداً `NotImplemented` است.
