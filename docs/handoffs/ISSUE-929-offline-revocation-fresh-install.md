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
1. **(بسته‌شده با اثبات روی شبیه‌ساز، `Implemented`؛ تأیید روی TPM سخت‌افزاری باز) خواندن NV ننوشته در `Tpm2NvExtendRollbackAnchor.ReadDigest`:** فرضیهٔ بازبین **تأیید شد**: روی `swtpm` (شبیه‌ساز TPM 2.0، اتصال سوکتی، آزمایش مستقل خارج از مخزن) پس از `NvDefineSpace` با ویژگی‌های Anchor (`TPM_NT.EXTEND`، `AUTHREAD`، `AUTHWRITE`، `PLATFORMCREATE`) و پیش از اولین Extend، `NvRead` با `TPM_RC_NV_UNINITIALIZED` (`0x14A`) شکست خورد؛ بعد از یک `NvExtend` همان `NvRead` digest را برگرداند. بدون اصلاح، نصب بکر روی TPM واقعی `Unavailable` (503 همیشگی) می‌شد. **اصلاح:** در `ReadDigest` پس از همان اعتبارسنجی فعلی `NvReadPublic`، اگر بیت `TPMA_NV_WRITTEN` (`0x20000000`) صفر باشد `TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest` (۶۴ صفر) برگردانده می‌شود؛ هر خطای دیگر و هر ویژگی نادرست همچنان `Unavailable` است. فقط یک seam داخلی (`internal` سازنده با `Func<Tpm2Device>` برای تست) اضافه شد؛ سازندهٔ عمومی، مسیر `/dev/tpmrm0`/`/dev/tpm0`، TBS و محدودیت مسیر دستگاه تغییر نکرد و Software fallback اضافه نشد. **تست:** کلاس جدید `Template.Tests.Licensing.Tpm2NvExtendRollbackAnchorSwtpmTests` (5 تست، `swtpm` را خودش با پورت آزاد بالا/پایین می‌آورد؛ اگر `swtpm` در PATH نباشد `Skip`): نصب بکر ⇒ digest صفر؛ Extend ⇒ digest تغییر و پایدار در اتصال بعدی و Extend دوم؛ Extend با digest قدیمی ⇒ رد؛ NV با ویژگی نادرست (بدون AUTHREAD) / از نوع غیر Extend / ناموجود ⇒ `Unavailable`. 5 اجرا، 5 موفق، 0 ناموفق، 0 Skip؛ با غیرفعال‌کردن موقت اصلاح، 2 تست ناموفق شد (اثبات رگرسیون). تست‌های قبلی `Tpm2NvExtendRollbackAnchorTests` 5/5 موفق. **محدودیت صریح:** `swtpm` شبیه‌ساز نرم‌افزاری است نه TPM سخت‌افزاری؛ مسیر دستگاه `/dev/tpmrm0` (و `StrictLinuxTpmDevice`) و TBS ویندوز **اجرا نشد** (`/dev/cuse` و `/dev/vtpmx` در محیط نیست). رفتار `TPMA_NV_WRITTEN` طبق مشخصه است ولی روی TPM سخت‌افزاری واقعی هنوز راستی‌آزمایی نشده.
1-الف. **یافتهٔ M-1 (Medium، بازبین امنیتی) و اصلاح:** `ReadDigest` فقط وجود چهار بیت لازم را می‌سنجید؛ با میان‌برِ `WRITTEN==0 ⇒ InitialAnchorDigest`، Index دارای `TPMA_NV_CLEAR_STCLEAR` (`0x08000000`) یا `ORDERLY` (`0x04000000`) پس از reboot به digest اولیه برمی‌گشت و rollback ممکن می‌شد. **اصلاح:** allow-list دقیق: `(attributes & ~WRITTEN) == EXTEND|AUTHWRITE|AUTHREAD|PLATFORMCREATE` (`0x40040044`)؛ هر بیت دیگر (از جمله WRITELOCKED، READLOCKED، READ_STCLEAR، NO_DA، POLICY_*، PPWRITE/OWNERWRITE و بیت‌های رزروشده) ⇒ `Unavailable` (fail-closed)؛ فقط بیت وضعیت `WRITTEN` مجاز به تفاوت است. همان allow-list در readback ابزار `tools/TpmNvIndexProvisioner/Program.cs` (build موفق، اجرا نشد: نیاز به TPM/TBS ویندوز) و در `scripts/provision-offline-revocation-nv-index.sh` (فقط `bash -n`؛ تجزیهٔ خروجی `tpm2_nvreadpublic` با `tpm2-tools` واقعی راستی‌آزمایی نشد چون ابزار در محیط نصب نیست؛ در صورت تفاوت قالب خروجی، اسکریپت fail-closed می‌شود). تست جدید روی `swtpm`: Index با `ClearStclear` ⇒ `Unavailable` و با `Orderly` ⇒ `Unavailable`. **اجرا نشد:** سناریوی NV ننوشته + ردیف DB با `Sequence>0` (نیاز به SQL Server واقعی)؛ فقط ذکر می‌شود. **نکتهٔ جانبی (در ادامه همین PR اصلاح شد، 2026-12-10):** ابزار Provisioner و اسکریپت بلافاصله پس از define، `NvRead`/`tpm2_nvread` انجام می‌دهند و طبق یافتهٔ ریسک ۱ روی Index نانوشتهٔ Extend با `TPM_RC_NV_UNINITIALIZED` شکست می‌خورند؛ نیاز به Issue/بازبینی جداگانه. نتیجهٔ تست‌ها: `Tpm2NvExtendRollbackAnchorSwtpmTests` 7 اجرا، 7 موفق، 0 ناموفق، 0 Skip؛ `Tpm2NvExtendRollbackAnchorTests` 5/5 موفق.
2. **(باز، `NeedsApproval`) Snapshot قدیمیِ منقضی‌نشده روی نصب بکر:** با ماهیت آفلاین قابل حذف کامل نیست و فقط با `ExpiresAtUtc` محدود می‌شود. پیشنهاد: تصمیم مالک/`architect` برای یک کف تازگی (مثلاً `IssuedAtUtc` نه قدیمی‌تر از لایسنس، یا Snapshot همراه Bundle امضاشدهٔ تازه) و ثبت ADR؛ اجرا نشد.
3. ثبت DI و Route و فراخوانی Applier پیش از Import در Bootstrap با Lead (خطوط ثبت در بالا).
4. Import با Section ناقص TPM هنوز هنگام resolve شدن `ICustomerLicenseEnvelopeValidator` در Endpoint import قدیمی می‌تواند استثنا بدهد (خارج از محدوده).
5. یافتهٔ F5 تصحیح: Anchor ثبت‌نشده توسط Store گرفته می‌شود و Import به `offline_revocation_unavailable` (503) می‌رسد.

## شناسه‌های Git
- Branch: claude/offline-revocation-fresh-install
- Commit: ندارد (Commit نشد)
- Pull Request: ندارد

## اصلاح ceremony (2026-12-10)
`tools/TpmNvIndexProvisioner/Program.cs` و `scripts/provision-offline-revocation-nv-index.sh` دیگر بعد از define، `NvRead`/`tpm2_nvread` انجام نمی‌دهند (روی Index نانوشتهٔ Extend با `TPM_RC_NV_UNINITIALIZED` شکست می‌خورد)؛ به‌جای آن نانوشته‌بودن (`WRITTEN==0`) را از `NvReadPublic`/`tpm2_nvreadpublic` راستی‌آزمایی می‌کنند و Index دارای WRITTEN را fail-closed رد می‌کنند. وضعیت: ابزار build موفق (0 خطا)، اسکریپت فقط `bash -n`؛ اجرا روی TPM/tpm2-tools واقعی **انجام نشد**.

## بازبینی CodeRabbit (2026-12-10) — چهار یافته، هر چهار معتبر
1. **ترتیب `WORK_LOG`:** گزارش‌های این PR به انتهای فایل منتقل شد؛ diff نسبت به main فقط افزودن است.
2. **parse ویژگی‌های NV در اسکریپت:** خروجی ساخت‌یافتهٔ `tpm2_nvreadpublic` چند جفت `friendly/value` دارد (از جمله `hash algorithm`) و parse قبلی `sha256` را برمی‌داشت و پس از define شکست می‌خورد. اکنون فقط `value` زیر کلید `attributes:` خوانده و ماسک عددی کامل `0x40040044` (به‌جز بیت WRITTEN) مقایسه می‌شود. parser با خروجی نمونهٔ ساخت‌یافته آزموده شد؛ با `tpm2-tools` واقعی **اجرا نشد**.
3. **audit پذیرش هنگام recovery:** `ApplyAsync` پس از لغو درخواست بین TPM Extend و finalize، در تکرار بعدی `AlreadyApplied` برمی‌گرداند ولی `OfflineRevocationSnapshotApplied` ثبت نمی‌شد. اکنون `EnsureAcceptedAuditAsync` در مسیرهای Applied/Already فقط در نبود رویداد قبلی همان digest ثبت می‌کند. محدودیت: بررسی‌ و درج اتمی نیست؛ در رقابت هم‌زمان نادرِ تکرار ممکن است، نبودِ رویداد ممکن نیست.
4. **entity قدیمیِ tracked در reread هم‌زمان:** store ردیف singleton را با tracking query می‌خواند؛ نمونهٔ قدیمی digest قدیمی داشت و با anchor نمی‌خواند و `StateUnavailable` به‌جای `AlreadyApplied` برمی‌گشت. قبل از reread نمونهٔ tracked جدا (`Detached`) می‌شود؛ مقایسهٔ anchor دست‌نخورده می‌ماند.
- تست‌های رگرسیون جدید: `ConcurrentApplyOfNewerSnapshot_AfterStaleRead_ReturnsAlreadyApplied_NotUnavailable` و `CancelledAfterExtend_RecoveredOnReplay_RecordsAcceptanceAuditExactlyOnce`. بدون اصلاح هر دو ناموفق (2/2 failed)، با اصلاح موفق. تست‌های مرتبط (OfflineRevocation، Tpm2NvExtend، Licensing) روی SQL Server واقعی: 59 اجرا، 59 موفق، 0 ناموفق، 0 Skip.
- **یافتهٔ تکمیلی (CodeRabbit، دور دوم):** فیلتر استثنای بررسی audit پذیرش، `DbException` (مثل `SqlException`) را نمی‌گرفت؛ اکنون شکست best-effort این بررسی هرگز نتیجهٔ commit‌شده را عوض نمی‌کند. تست مستقیم برای `SqlException` نوشته نشد (شبیه‌سازی آن روی SQL Server واقعی عملی نبود)؛ 25 تست OfflineRevocation همچنان موفق.
