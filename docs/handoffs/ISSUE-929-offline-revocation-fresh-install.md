# تحویل وظیفه — ISSUE-929-offline-revocation-fresh-install

- **Issue:** #929 (P4)
- **Agent/مسئول:** backend-developer (Claude)
- **تاریخ:** 2026-12-09
- **وضعیت:** انجام‌شده برای محدودهٔ P4؛ دو ریسک باز (۱ و ۲ در پایین) `NeedsApproval` هستند.

## هدف و معیارهای پذیرش
- [x] مسیر Production برای اعمال Snapshot ابطال آفلاین امضاشده روی نصب تازه و نصب موجود (`ICustomerOfflineRevocationApplier`).
- [x] امضا، Trust، تازگی، sequence و anti-rollback با همان قواعد `OfflineRevocationListValidator`/Store؛ fail-closed در هر گام.
- [x] نبود/خرابی Anchor (TPM) با کد کنترل‌شده `offline_revocation_anchor_unavailable` و بدون Stack trace.
- [x] ابطال فقط محدودکننده است؛ هیچ داده مشتری حذف نمی‌شود. Audit بدون داده حساس.
- [ ] اجرای واقعی تست‌ها روی SQL Server: **اجرا نشد** (پورت 14333 رد شد؛ Docker daemon در دسترس نیست).

## خلاصه تغییرات
- `CustomerOfflineRevocationApplier` (سرویس Scoped) با دو سربار: `ApplyAsync(string envelopeJson, Guid? actor)` و `ApplyAsync(OfflineRevocationListEnvelope, Guid? actor)` (برای Bundle).
- ترتیب: کلیدها/Anchor با resolve تنبل (خطای ساخت DI یا TPM نامعتبر ⇒ کد کنترل‌شده، نه 500) ← خواندن Anchor ← کلید مورد اعتماد ← اعتبارسنجی امضا/ساختار/تازگی ← مقایسه با state جاری (برابر و همان digest ⇒ idempotent؛ کوچک‌تر/برابر ناهمسان ⇒ `offline_revocation_sequence_invalid`) ← `OfflineRevocationConsumer.ApplyAsync` (TPM-anchored store).
- پس از بازبینی امنیتی مستقل: Audit با `CancellationToken.None` ذخیره می‌شود؛ `actorKind` (`Infrastructure` یا `InstallationAdministrator`) در DetailsJson ثبت می‌شود؛ هنگام رد شدن توسط Store، state دوباره خوانده می‌شود و اگر sequence و digest برابر بودند `AlreadyApplied` برمی‌گردد (Apply هم‌زمان یک Snapshot).
- Endpoint مستقل `POST /api/v1/licensing/offline-revocation` (Infrastructure، Anti-forgery، `ApiSensitive`، `no-store`)؛ actor اختیاری (به‌دلیل نبود NameIdentifier در Principal زیرساخت، یافتهٔ F3).
- مسیر `/api/v1/licensing` از قبل در Allow-list Gate است.

## کدهای خطا
`offline_revocation_envelope_invalid` (400)، `offline_revocation_key_unknown` (400)، `offline_revocation_signature_invalid` (400)، `offline_revocation_payload_invalid` (400؛ شامل منقضی/آینده/اعتبار بیش از 365 روز)، `offline_revocation_sequence_invalid` (409)، `offline_revocation_anchor_unavailable` (503)، `offline_revocation_state_unavailable` (503؛ ناسازگاری DB/TPM، رقابت، قفل)، `offline_revocation_trusted_key_invalid` (503).

## فرض اعتماد نصب تازه (Baseline)
بدون state قبلی، Snapshot فقط وقتی پذیرفته می‌شود که با کلید `Licensing:OfflineRevocation:TrustedKeys` امضا شده باشد، منقضی نباشد و Anchor قابل‌خواندن و در digest اولیه (یا سازگار با ردیف DB) باشد. هیچ مسیر unsigned/نرم‌افزاری/Bypass نیست. **ریسک باقی‌مانده:** Snapshot قدیمی ولی هنوز منقضی‌نشدهٔ معتبر می‌تواند روی نصب بکر بنشیند و ابطال بعدی را پنهان کند؛ این ریسک آفلاین ذاتی است و با `ExpiresAtUtc` (حداکثر 365 روز) محدود می‌شود (D-054).

## Anchor و نبود TPM
Provider نرم‌افزاری مجاز برای **Anchor ابطال** وجود ندارد و D-057 آن را ممنوع می‌کند (Software provider رضایت‌محور فقط برای کلید هویت نصب D-058 است). پس نصب بدون TPM/غیر Windows-Linux-TPM نمی‌تواند Import کند (OD-27 باز). چیزی اختراع نشد.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/CustomerOfflineRevocationApplier.cs` — سرویس، نتیجه، و `AddCustomerOfflineRevocationApplier()`
- `Server/Api/CustomerOfflineRevocationEndpoints.cs` — `MapCustomerOfflineRevocationEndpoints(this RouteGroupBuilder)`
- `tests/Template.Tests/Integration/CustomerOfflineRevocationApplierSqlServerTests.cs` — 8 تست زنجیرهٔ واقعی (SQL Server، Store، Consumer، Validator، Import، Evaluator؛ Anchor درون‌حافظه‌ای با پروتکل واقعی NV Extend)
- ثبت در Program.cs و Map کردن Route **انجام نشد** (مالک دیگر):
  `builder.Services.AddCustomerOfflineRevocationApplier();` و در گروه `/api/v1`: `api.MapCustomerOfflineRevocationEndpoints();`

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ ADR ویرایش نشد. اگر Lead بخواهد قرارداد API جدید و فرض Baseline ثبت شود، ADR لازم است.
- Interface فقط چون سه مصرف‌کننده (Import، Endpoint، Bootstrap) دارد و برای تست/DI مرز باریک می‌دهد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Server/Server.csproj -c Release --no-restore` | موفق | 0 خطا |
| `dotnet test tests/Template.Tests/Template.Tests.csproj -c Release --filter-class ...CustomerOfflineRevocationApplierSqlServerTests --filter-class ...CustomerOfflineRevocationEndpointTests` (SQL Server واقعی) | موفق، کد خروج 0 | اجرا: 17، موفق: 17، ناموفق: 0، رد‌شده (skipped): 0 |
| سایر تست‌ها / `check_static_assets.py` | اجرا نشد | خارج از محدوده |

تفکیک ۱۷ تست: ۱۰ تست SQL Server (۸ تست اصلی + تست Apply هم‌زمان یک Snapshot + تست Audit/actorKind؛ ۸ تست اصلی پس از اصلاح fixture توسط Lead با `ProviderName = 'Microsoft Platform Crypto Provider'` روی SQL واقعی ۸/۸ پاس شدند) و ۷ تست Endpoint روی TestServer محلی (ناشناس ⇒ 401، `AccountKind=User` ⇒ 403، بدون Anti-forgery ⇒ 400 و Applier فراخوانی نمی‌شود؛ نگاشت ۴ کد خطا به 400/409/503؛ موفقیت ⇒ 200). در تست Endpoint، Applier یک جایگزین شمارنده است و رفتار واقعی Applier در تست‌های SQL پوشش داده شده است. Route در تست محلی Map شده و Program.cs/ApiEndpoints.cs دست‌نخورده‌اند. Anchor درون‌حافظه‌ای فقط پروتکل را می‌آزماید و شاهد TPM سخت‌افزاری نیست.

## امنیت، داده و سازگاری
بدون Migration. Audit: `OfflineRevocationSnapshotApplied/Rejected` با sequence، digest و errorCode؛ بدون محتوای Snapshot/کلید. Log فقط نوع Exception.

## ریسک‌ها و کارهای باقی‌مانده
1. **(باز، `NeedsApproval`) خواندن NV ننوشته در `Tpm2NvExtendRollbackAnchor.ReadDigestAsync`:** یافتهٔ بازبین امنیتی؛ رفتار Anchor روی NV Index تعریف‌شده ولی هنوز Extend‌نشده بررسی/اثبات نشده است. این کد دست نخورد، چون بدون شبیه‌ساز TPM یا TPM واقعی قابل راستی‌آزمایی نیست. پیشنهاد: بازبینی `security-reviewer` به‌همراه تست روی `swtpm`/TPM واقعی و تعیین صریح اینکه NV ننوشته ⇒ digest اولیه (صفر) یا `Unavailable`.
2. **(باز، `NeedsApproval`) Snapshot قدیمیِ منقضی‌نشده روی نصب بکر:** با ماهیت آفلاین قابل حذف کامل نیست و فقط با `ExpiresAtUtc` محدود می‌شود. پیشنهاد: تصمیم مالک/`architect` برای یک کف تازگی (مثلاً `IssuedAtUtc` نه قدیمی‌تر از لایسنس، یا Snapshot همراه Bundle امضاشدهٔ تازه) و ثبت ADR؛ اجرا نشد.
3. ثبت DI و Route و فراخوانی Applier پیش از Import در Bootstrap با Lead (خطوط ثبت در بالا).
4. Import با Section ناقص TPM هنوز هنگام resolve شدن `ICustomerLicenseEnvelopeValidator` در Endpoint import قدیمی می‌تواند استثنا بدهد (خارج از محدوده).
5. یافتهٔ F5 تصحیح: Anchor ثبت‌نشده توسط Store گرفته می‌شود و Import به `offline_revocation_unavailable` (503) می‌رسد.

## شناسه‌های Git
- Branch: claude/offline-revocation-fresh-install
- Commit: ندارد (Commit نشد)
- Pull Request: ندارد
