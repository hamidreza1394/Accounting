# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-command-consumer

- **Issue:** `UNNUMBERED` (مأموریت چرخهٔ عمر لایسنس Vendor↔Customer — مرحلهٔ ۱؛ Issues مرتبط #384، #394، #396)
- **Agent/مسئول:** Arena Agent (Agent Mode)
- **تاریخ:** 2026-12-03
- **وضعیت:** آمادهٔ بازبینی نهایی مالک — Migration تولید و روی SQL Server واقعی (محلی، دورریختنی) آزموده شد (بخش «دور Migration ۲۰۲۶-۱۲-۰۴»). نتیجهٔ CI روی کامیت نهایی در PR #882 ثبت می‌شود. بخش‌های قدیمی‌تر پایین، سابقهٔ تاریخی‌اند.

## هدف و معیارهای پذیرش

- [x] مصرف امضاشدهٔ فرمان `lock`/`unlock` در Customer با اعتبارسنجی امضا روی بایت‌های دقیق و canonical JSON (D-131).
- [x] Inbox پایدار `VendorOperationalCommandInbox` با ایدمپوتنسی (`CommandId`)، ضد‌بازپخش (`Nonce` به‌ازای نصب) و ترتیب اکیداً یکنوا (`Sequence` به‌ازای نصب)، هر سه با ایندکس یکتا در سطح دیتابیس.
- [x] تصمیم‌گیری در یک مسیر تراکنشی مشترک: `SERIALIZABLE` + `sp_getapplock` تراکنشی روی SQL Server؛ Deadlock/Lock Timeout ⇒ کد قابل‌تکرار بدون نوشتن.
- [x] رد شدن هیچ نمی‌نویسد (نه ردیف Inbox، نه Audit، نه مصرف ترتیب)؛ تحویل تکراری فقط از ردیف ذخیره‌شده پاسخ می‌گیرد.
- [x] لنگر اعتماد مستقل `Provisioning:TrustedVendorCommandKeys` + لغو صریح `Provisioning:RevokedVendorCommandKeys`؛ هیچ کلید واقعی در مخزن.
- [x] Endpoint فقط برای حساب زیرساخت، با Anti-forgery، rate-limit حساس و `no-store`؛ پاسخ بدون بازتاب متن پاکت.
- [x] پیش‌فرض خاموش (`Provisioning:VendorCommands:Enabled=false`)؛ در حالت خاموش هیچ فرمانی احراز/تفسیر/ذخیره نمی‌شود (پاسخ 503). نکته: Model Binding و Anti-forgery پیش از handler اجرا می‌شوند، پس بدنه/توکن نامعتبر می‌تواند پیش از 503 پاسخ 400 بدهد؛ «خوانده‌نشدن» یعنی نرسیدن پاکت به مصرف‌کننده.
- [x] آزمون واحد (InMemory) و آزمون زندهٔ SQL Server برای اعتبارسنجی، اتصال، ایدمپوتنسی، ترتیب و هم‌زمانی.
- [x] تولید Migration `20261204070514_AddVendorOperationalCommandInbox` با `dotnet ef migrations add` (۲۰۲۶-۱۲-۰۴، به دستور مالک).
- [x] به‌روزرسانی ثابت‌ها و `HAND_WRITTEN_SQL` در `scripts/generate_migrations.py` و سبزشدن گاردهای migration.

## خلاصه تغییرات

- **دامنه (Domain):** موجودیت `VendorOperationalCommandInbox` — فقط فرمان پذیرفته‌شده با شناسه، نصب، مرجع مشتری/شرکت، Tenant/Company حل‌شده، `Sequence`، `Nonce`، اکشن/کد دلیل/یادداشت/سند مرجع، لایسنس اختیاری، `VendorKeyId`، زمان صدور/انقضا، `PayloadSha256`، وضعیت `Validated`، زمان دریافت، `AppliedAtUtc` (تهی تا مرحلهٔ ۲) و `RowVersion`. پیلود خام و امضا ذخیره نمی‌شوند.
- **پیکربندی EF:** جدول `VendorOperationalCommandInbox`، ایندکس‌های یکتای `CommandId`، `(InstallationId, Nonce)`، `(InstallationId, Sequence)`، ایندکس `(TenantId, State)`، `RowVersion` و کلیدهای خارجی `Restrict` به `Tenants`/`Companies`؛ افزودن `DbSet` به `DatabaseContext`.
- **مصرف‌کننده (`Server/Infrastructure/VendorCommands`):**
  - `CustomerVendorCommandTrustStore` — خواندن SPKI کلید دستور از بخش اختصاصی پیکربندی با لغو صریح.
  - `CustomerVendorCommandVerifier` — امضا پیش از Parse، سپس اتصال به نصب/مرجع مشتری؛ طبقه‌بندی «منقضی» فقط روی بایت‌های احراز‌شده.
  - `VendorOperationalCommandConsumer` — تصمیم تراکنشی، ترتیب/بازپخش/ایدمپوتنسی، حل Tenant/Company، نوشتن Inbox + Audit در یک تراکنش، پاسخ Replay بدون اثر دوم.
  - `VendorCommandCodes` — جدول تک‌منبع کدهای پایدار (تفکیک کدهای قابل‌ارسال در Ack از کدهای انتقالی).
- **API:** `POST /api/v1/licensing/vendor-commands/apply` با احراز حساب زیرساخت و نگاشت کد به 200/400/403/409/503.
- **DI:** ثبت گزینه‌ها، TrustStore، Verifier و Consumer (Scoped) در `Server/Program.cs`.
- **تست‌ها:** `VendorOperationalCommandConsumerTests` (InMemory) و `Integration/VendorOperationalCommandSqlServerTests` (SQL Server زنده)؛ به‌روزرسانی `DatabaseModelTests` و `LegacyTenantIdEntityContractTests` برای جدول/ستون جدید.
- **مستندات:** D-134 در `docs/DECISIONS.md`، این handoff و خلاصهٔ `WORK_LOG`؛ به‌روزرسانی `INDEX` و ماتریس قابلیت‌ها در صورت نیاز.

## فایل‌های مهم تغییرکرده

- `Domain/VendorOperationalCommandInbox.cs` — موجودیت Inbox.
- `Infrastructure/Persistence/Configurations/VendorOperationalCommandInboxConfiguration.cs` — پیکربندی EF.
- `Infrastructure/Persistence/DatabaseContext.cs` — `DbSet` جدید.
- `Server/Infrastructure/VendorCommands/CustomerVendorCommandTrustStore.cs` — TrustStore فرمان.
- `Server/Infrastructure/VendorCommands/CustomerVendorCommandVerifier.cs` — احراز و اتصال.
- `Server/Infrastructure/VendorCommands/VendorOperationalCommandConsumer.cs` — مصرف‌کنندهٔ تراکنشی.
- `Server/Infrastructure/VendorCommands/VendorCommandCodes.cs` — کدهای پایدار.
- `Server/Api/ApiEndpoints.cs` — endpoint و نگاشت خطا.
- `Server/Api/SecurityAuditAdministrationEndpoints.cs` — برچسب فارسی رخداد `VendorCommandRecorded` در گزارش فعالیت مدیر نصب.
- `Server/Program.cs` — ثبت DI.
- `tests/Template.Tests/VendorOperationalCommandConsumerTests.cs` — ۲۵ آزمون واحد (ثبت `Validated`، پاسخ `applied=false`، مصرف‌نشدن ترتیب در رد، انقضا حین خواندن‌های اتصال، پذیرش، رد، Replay، ترتیب، Append-only، پاسخ به تحویل مجددِ پذیرفته‌شده پس از انقضا، انقضای پس از انتظار قفل پیش از Insert، و رد CompanyReferenceای که برای نصب دیگری provision شده)؛ مدل و ایندکس‌ها هم توسط `DatabaseModelTests` و `LegacyTenantIdEntityContractTests` بررسی می‌شوند.
- `tests/Template.Tests/Integration/VendorOperationalCommandSqlServerTests.cs` — ۸ آزمون SQL Server (از جمله هم‌پوشانی کنترل‌شدهٔ تحویل یکسان، هم‌پوشانی دو ترتیب، رد بدون نوشتن، و رد CompanyScope با نصبِ متفاوت روی SQL Server). آزمون هم‌پوشانی، قفل برنامه‌ای مصرف‌کننده را از یک تراکنش جداگانه نگه می‌دارد و پیش از آزادسازی قفل، با خواندن `sys.dm_tran_locks` ثابت می‌کند هر دو تحویل واقعاً در صفِ انتظارِ همان قفل برنامه‌ای‌اند (درخواست‌های `WAIT` روی منبع `APPLICATION` در همان دیتابیس)، نه صرفاً «هنوز تمام نشده‌اند»؛ بنابراین «هم‌زمانی» اثبات می‌شود نه فرض. آزادسازی منابعِ نگه‌دارندهٔ قفل در مسیر خطا و `finally`های تودرتو نیز اصلاح شد.
- `tests/Template.Tests/DatabaseModelTests.cs`، `tests/Template.Tests/LegacyTenantIdEntityContractTests.cs` — گاردهای مدل.
- `docs/DECISIONS.md` — D-134.

## تصمیم‌های فنی

- **جدول اختصاصی به‌جای جداول موجود:** `ProvisioningRequestClaims` (چرخهٔ Provisioning و رسید امضاشده) و `SecurityAuditEvents` (سند رخداد، نه وضعیت) برای ایدمپوتنسی فرمان مناسب نیستند؛ D-134 دلیل و پیامدها را ثبت می‌کند.
- **رد بدون نوشتن:** در این مرحله Ack امضاشده تولید نمی‌شود (مرحلهٔ ۳)، پس ذخیرهٔ رد فقط مصرف ترتیب و اثر جانبی می‌ساخت. نتیجه: «Rejected»/«Expired»/«Superseded» فعلاً وضعیت ذخیره‌شدهٔ Inbox نیستند.
- **ثبت غیر از اعمال است:** ردیف مرحلهٔ ۱ `Validated` با `AppliedAtUtc` تهی است و وضعیت قفل زمان اجرا نیست؛ فقط مرحلهٔ ۲ می‌تواند آن را در همان تراکنشِ اثر واقعی `Applied` کند.
- **طبقه‌بندی «منقضی»:** اعتبارسنج قرارداد همهٔ خطاهای پیلود را در `vendor_command_payload_invalid` جمع می‌کند؛ مصرف‌کننده فقط پس از موفقیت امضا (پیلود احراز‌شده) و با Parse محدود مجدد، کد پایدار `vendor_command_expired` را تولید می‌کند. این دوباره‌سازی اثر تصمیمی نیست و در D-134 ثبت شد.
- **کلید و لغو:** بخش پیکربندی مستقل از کلیدهای Provisioning/Ack، با پرچم لغو صریح تا کلیدی که برای Audit لازم است از اعتماد فعال خارج شود.
- **پیش‌فرض خاموش:** بدون فعال‌سازی صریح، مسیر Vendor→Customer باز نمی‌شود؛ در حالت خاموش هیچ فرمانی احراز، تفسیر یا ذخیره نمی‌شود و پاسخ 503 است. توجه: Model Binding و anti-forgery پیش از رسیدن به handler اجرا می‌شوند، پس بدنهٔ نامعتبر یا توکن نامعتبر می‌تواند پیش از آن 400 بدهد؛ ادعای «هیچ داده‌ای خوانده نمی‌شود» به همین معناست که هیچ داده‌ای به لایهٔ احراز/ذخیره نمی‌رسد.
- **ارتباط Ordinal امضا‌شده:** `CustomerReference`، `InstallationId`، `Nonce` و `CompanyReference` مقادیر امضا‌شده‌اند و باید بیت‌به‌بیت برابر بمانند. ستون‌های شناسه در مدل Unicode هستند (ستون غیر-Unicode کاراکتر بیرون از code page را با `?` جایگزین می‌کرد و شناسهٔ ذخیره‌شده با شناسهٔ امضا‌شده فرق می‌کرد) و مقایسهٔ تصمیم‌گیر در مصرف‌کننده Ordinal است؛ کولیشن دودویی ستون‌ها در پایان‌نوشت Migration مالک اعمال می‌شود.
- **پاسخ به تحویل تکراری پس از انقضا:** تحویل مجدد فرمانی که قبلاً پذیرفته شده، حتی پس از `ExpiresAtUtc`، از ردیف ذخیره‌شده پاسخ می‌گیرد (نه `vendor_command_expired`)، تا از دست رفتن پاسخ اولیه به رد دائمی تفسیر نشود؛ فقط تطابق کامل (Sequence/Nonce/digest/InstallationId/Action) این پاسخ را می‌دهد.
- **انقضا درون تراکنش:** مهلت فرمان پس از گرفتن قفل برنامه‌ای دوباره خوانده می‌شود؛ فرمانی که در صف قفل منقضی شده باشد هیچ نمی‌نویسد و ترتیب را مصرف نمی‌کند. پس از خواندن‌های اتصال و درست پیش از Stage کردن ردیف‌ها نیز مهلت با زمان تازه دوباره سنجیده می‌شود (بازبینی CodeRabbit، ۲۰۲۶-۱۲-۰۴).
- **لاگ خطای نوشتن:** `DbUpdateException` با شناسهٔ فرمان، نوع استثنا و شماره‌های خطای SQL (فقط عدد؛ مثلاً 2601/2627 برای نقض ایندکس یکتا) ثبت می‌شود؛ متن استثنا یا مقدار ستون‌ها هرگز لاگ نمی‌شود.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore/build/test Template.sln` (محلی) | اجرا نشده | `.NET SDK`، NuGet و SQL Server در این محیط در دسترس نیستند |
| بررسی نحوی C# با `tree-sitter` | موفق | بدون گره ERROR در فایل‌های تغییرکرده (فقط نحو، نه معنا) |
| `git diff --check` | موفق | بدون خطای whitespace |
| `python3 scripts/generate_migrations.py --check` | موفق | «The generated migrations are up to date.» — گاردهای مولد همچنان با Migration جاری هم‌خوان‌اند |
| `python3 scripts/verify_migration_model.py` | **ناموفق (انتظار می‌رود)** | مدل شامل `Domain.VendorOperationalCommandInbox` است ولی Snapshot/Designer مهاجرت جاری آن را ندارند؛ تا افزودن Migration توسط مالک، این گارد و `has-pending-model-changes` قرمز می‌مانند |
| `.NET CI` روی PR #882 | ناموفق و مورد انتظار | کامیت `283a011`: job `build-and-test` — `Restore`/`Build` موفق، `Test` ناموفق. کامیت `b8862a5`: total 2357، failed 331، succeeded 2018، skipped 8. کامیت `283a011`: total 2356، failed 330، succeeded 2018، skipped 8. هر دو: تمام آزمون‌های واحد Vendor command موفق؛ تنها شکست‌ها آزمون‌های Integration نیازمند دیتابیس‌اند. **علت واقعی:** EF Core 10 در `MigrateAsync` وقتی مدل تغییرِ ثبت‌نشده در Migration دارد `PendingModelChangesWarning` می‌دهد (این مخزن آن را سرکوب نمی‌کند)؛ چون `VendorOperationalCommandInbox` به مدل افزوده شده ولی Migration (تصمیم مالک) هنوز نیست، هم `EnsureSchemaAsync` (دیتابیس مشترک `FaranouTests`) و هم `MigrateAsync` هر آزمونِ جدای SQL Server شکست می‌خورد و در نتیجه همهٔ آزمون‌های وابسته به SQL Server رد می‌شوند. پیام «The database schema is out of date. 25 migration(s) are pending» و کدهای `LoginFailed`/`ServerUnreachable` در لاگ، خروجیِ آزمون‌های منفیِ DatabaseSetup/DatabaseMigrationHost هستند و علتِ این شکست‌ها نیستند. `secret-scan`، `client`، `publish-scripts`، `Semgrep` و `CodeQL` سبز؛ jobهای بعدی skip. پس از افزودن Migration باید سبز شود. |
| `Semgrep` / CodeQL | موفق | `Semgrep OSS`، `Semgrep scan` و `CodeQL` روی PR #882 سبز |
| بازبینی Greptile/CodeRabbit | اعمال شد | پنج یافتهٔ Greptile (پاسخ پس از انقضا، انقضای درون تراکنش، تطابق Ordinal، لاگ خطای نوشتن، هم‌پوشانی کنترل‌شدهٔ آزمون) و چهار یافتهٔ CodeRabbit (لاگ، متن handoff، ستون‌های Unicode شناسه‌های امضا‌شده، ضرورت Migration) در کامیت‌های `920291a` و بعدی اعمال یا پاسخ داده شد؛ مورد Migration همان تصمیم مالک است |
| بازبینی مجدد ۲۰۲۶-۱۲-۰۳ (این مأموریت) | اعمال شد | (۱) پاسخِ تحویلِ مجددِ پذیرفته‌شده پس از انقضا از ردیف ذخیره‌شده — کد موجود بود، آزمون واحد `AnAcceptedCommandRetriedAfterExpiryReturnsTheStoredSuccessWithoutRecordingAgain` افزوده شد. (۲) بازسنجی انقضا پس از انتظار قفل پیش از Insert — کد موجود بود، آزمون واحد `ACommandThatExpiresAfterTheLockWaitIsRejectedBeforeInsert` افزوده شد. (۳) تطابق Ordinal نصب در CompanyScope — `record.InstallationId` به projection افزوده و مقایسهٔ Ordinal شد؛ آزمون واحد `ACompanyReferenceProvisionedForAnotherInstallationIsRefused` و آزمون SQL `ACompanyScopeProvisionedForAnotherInstallationIsRefusedOnSqlServer`. (۴) Unicode در مدل انجام شده؛ Binary Collation در پایان‌نوشت Migration مالک (مسدود تا تولید مالک). (۵) لاگ خطای DB فقط با ILogger و شمارهٔ خطا (بدون Payload/امضا/متن حساس/PII) — بازبینی و تأیید شد. هم‌زمانی: اثبات انتظار واقعی دو تحویل با `sys.dm_tran_locks` (نه صرفاً «تمام‌نشده») + آزادسازی منابع قفل در مسیر خطا. مستندات handoff و شرح Endpoint خاموش (D-134 بند ۹) اصلاح شد. |
| بازبینی Greptile پس از push (۲۰۲۶-۱۲-۰۳ ۱۴:۴۴) | اعمال شد | یافتهٔ P1 «Company scope fills wrong field»: در helperِ `Envelope` آزمون SQL، آرگومان `companyReference` به‌صورت موضعی در `ReferenceDocument` می‌نشست و `CompanyReference` تهی می‌ماند، پس مصرف‌کننده بررسی‌های Company را رد می‌کرد و آزمون `ACompanyScopeProvisionedForAnotherInstallationIsRefusedOnSqlServer` پس از Migration در `Assert.False(result.Success)` شکست می‌خورد. اصلاح: `ReferenceDocument=null` و `CompanyReference: companyReference` پس از Nonce مطابق ترتیب record payload (کامیت `dea26e2`). helper واحد از پیش `CompanyReference` را درست تنظیم می‌کرد. |

## دور تکمیلی ۲۰۲۶-۱۲-۰۴ (رفع تعارض و Reviewهای باز PR #882)

- **همگام‌سازی:** `main@19bd07a` (PRهای #883 و #879) با Merge Commit `e5baf38` وارد شاخه شد؛ تنها تعارض `docs/WORK_LOG.md` بود و ورودی‌های هر دو طرف کامل حفظ شدند.
- **اصلاح خطا (`9470967`):** خواندن ردیف ذخیره‌شده برای فرمان منقضی اکنون زیر همان handler خطای Retryable است؛ 1205/1222 به `vendor_command_consumer_busy` تبدیل می‌شود. Replay موفق، خطاهای غیرقابل‌تکرار و `CancellationToken` بدون تغییرند.
- **اصلاح آزمون (`dea4c9a`):** ۸ آزمون واحد Vendor command مستقل از Migration شکست می‌خوردند؛ Contextهای Assert تنظیمات متفاوتی داشتند و EF Core برایشان Store جداگانهٔ InMemory می‌ساخت.
- **تصحیح سابقه:** عبارت قبلی «تمام آزمون‌های واحد Vendor command موفق» (جدول بالا و `WORK_LOG` ۲۰۲۶-۱۲-۰۳) نادرست بود؛ لاگ CI روی `b8862a5` هشت، روی `283a011` هفت و روی `7213fd0` هشت شکست در `VendorOperationalCommandConsumerTests` دارد.
- **مستندات:** D-134 بند ۲ (ارزیابی دوبارهٔ فرمان ردشده) و بند ۶ (Placeholderهای `<keyId>`) اصلاح شد.

| فرمان/آزمون (محلی، SDK 10.0.404 و SQL Server 2022 در Docker) | نتیجه |
|---|---|
| `dotnet build Template.sln -c Release` پس از Merge | موفق، ۰ خطا |
| `dotnet test --filter-class "Template.Tests.VendorOperationalCommand*"` (واحد) | ۲۵ اجرا، ۲۵ موفق |
| `VendorOperationalCommandSqlServerTests` با جایگزینی موقت و Commit‌نشدهٔ `MigrateAsync` با `EnsureCreatedAsync` | ۶ از ۶ موفق؛ با Consumer پیش از اصلاح فقط آزمون Lock Timeout مسیر Replay شکست خورد. این اجرا شاهد Migration نیست |
| کل Solution و گاردهای migration | نتیجه در ورودی ۲۰۲۶-۱۲-۰۴ `WORK_LOG` و توضیح PR |
| Deadlock واقعی (1205) روی SQL Server | اجرا نشده؛ فقط با `SqlException` ساختگی در آزمون واحد پوشش دارد |

### آنچه مالک باید پیش از Merge انجام دهد (Migration)

1. روی شاخهٔ `arena/c4bad6d8-accounting` و با ابزار واقعی EF Core: `dotnet ef migrations add AddVendorOperationalCommandInbox --project Infrastructure/Persistence/Infrastructure.Persistence.csproj --startup-project Server/Server.csproj`. فایل Migration، Designer و Snapshot دستی یا با Python ساخته یا ویرایش نمی‌شوند؛ `DbSet` حذف نمی‌شود.
2. پایان‌نوشت بازبینی‌شدهٔ کولیشن دودویی (D-134 بند ۵) برای ستون‌های `InstallationId`، `CustomerReference`، `CompanyReference` و `Nonce`. هشدار: SQL Server ستون دارای ایندکس را `ALTER COLUMN` نمی‌کند؛ ایندکس‌های یکتای `(InstallationId, Nonce)` و `(InstallationId, Sequence)` باید پیرامون آن حذف و دوباره ساخته شوند.
3. به‌روزرسانی `CURRENT_MIGRATION_*` و `HAND_WRITTEN_SQL` در `scripts/generate_migrations.py` و گاردهای وابسته.
4. اجرای `generate_migrations.py --check`، `verify_migration_model.py`، `dotnet ef migrations has-pending-model-changes` و کل تست‌ها روی SQL Server.

تا انجام این مراحل PR آمادهٔ Merge نیست. این ترتیب جایگزین عبارت «پس از Merge» در توضیح اولیهٔ PR است، زیرا Merge بدون Migration `main` را قرمز می‌کند.

## امنیت، داده و سازگاری

- هیچ کلید خصوصی، رمز، توکن یا دادهٔ مالی در کد/جدول/پاسخ نیست؛ فقط شناسه‌ها، کدهای پایدار، هش SHA-256 و لنگر `VendorKeyId`.
- دسترسی به رخداد: بدون امضای معتبر و بدون اتصال به نصب/مشتری/Tenant/شرکت، فرمان رد می‌شود؛ هیچ شناسهٔ ارسالی کلاینت مجوز نیست (D-013/D-087).
- هیچ دادهٔ حسابداری تغییر نمی‌کند و اثر زمان اجرا صفر است؛ اثر Lock مرحلهٔ ۲ است.
- Migration جدید فقط `Up`/`Down` جدول تازه است؛ داده‌ای برای backfill ندارد.
- سازگاری: هیچ تغییر ناسازگار در قراردادها/API موجود؛ مسیر جدید فقط افزوده است.

## ریسک‌ها و کارهای باقی‌مانده

- **Migration غایب است:** تا تولید و Push آن توسط مالک، CI `has-pending-model-changes` و `verify_migration_model.py` قرمز است؛ پس از آن ثابت‌های مولد و گاردهای migration اصلاح می‌شوند.
- **اثر زمان اجرا صفر است:** فرمان Lock تا مرحلهٔ ۲ فقط ثبت و Audit می‌شود.
- **ACK تولید نمی‌شود:** مرحلهٔ ۳.
- امکان پیاده‌سازی Vendor-side issuance در Vendor.Host و UI Operational Pending است.
- رفتار هنگام قطع برق/خطای مرگبار پس از commit: ردیف Inbox و Audit اتمیک‌اند؛ تحویل بعدی Replay می‌گیرد.
- آزمون SQL Server فقط در CI اجرا می‌شود؛ هر ادعای سبزی تا ثبت result همان run معتبر نیست.

## شناسه‌های Git

- Branch: `arena/c4bad6d8-accounting` (مبنا `main@e5b073cb1ec9caf43343ecea9d0d31eb942d4a67`)
- Commitهای این مأموریت: `de250c0` (تطابق Ordinal نصب + آزمون‌های واحد/SQL)، `032c3b6` (اصلاح مستندات و شرح Endpoint خاموش)، `dea26e2` (اصلاح یافتهٔ P1 Greptile در helper آزمون SQL) و commit مستنداتِ پس از آن. Migration هنوز تولید نشده است.
- Pull Request: #882 (`arena/c4bad6d8-accounting` → `main`)

## دور Migration ۲۰۲۶-۱۲-۰۴

این بخش جایگزین «آنچه مالک باید پیش از Merge انجام دهد» و ریسک «Migration غایب است» است.

### تغییرات

- Migration `20261204070514_AddVendorOperationalCommandInbox` (+ Designer و `DatabaseContextModelSnapshot`) با `dotnet ef` (ابزار 10.0.13، Runtime 10.0.15). تغییر قالب Snapshot خروجی خود ابزار است.
- Schema: جدول `VendorOperationalCommandInbox`، کلید اصلی، دو FK با `NO ACTION` به `Tenants`/`Companies`، سه ایندکس یکتا (`CommandId`، `(InstallationId, Nonce)`، `(InstallationId, Sequence)`)، دو ایندکس عادی (`CompanyId`، `(TenantId, State)`).
- تنها ویرایش دستی: `Latin1_General_BIN2` برای `InstallationId`، `CustomerReference`، `CompanyReference`، `Nonce` با حفظ نوع/طول/Nullability، پیش از ساخت ایندکس‌ها (پس حذف و ساخت دوبارهٔ ایندکس لازم نشد).
- `scripts/generate_migrations.py`: `DELTA_*`، `CURRENT_*`، `HAND_WRITTEN_SQL`، `PRODUCT_VERSION=10.0.15`.
- تست‌ها: فایل تازهٔ `VendorOperationalCommandInboxMigrationSqlServerTests` (۳ تست)، دو تست تازه در `VendorOperationalCommandSqlServerTests`، و افزودن Migration به تست کشف Migrationها.

### نتایج واقعی (محلی، SQL Server 2022 دورریختنی در Docker)

| بررسی | نتیجه |
|---|---|
| `generate_migrations.py --check`، `verify_migration_model.py` | موفق (۲۶ Migration، Up و Down) |
| چهار مجموعه تست گارد در `scripts/tests/` | ۳۲، ۳۲، ۲۲، ۱۸ موفق |
| `dotnet ef migrations has-pending-model-changes` | بدون تغییر ثبت‌نشده |
| `dotnet test Template.sln -c Release` | نتیجهٔ نهایی در `docs/WORK_LOG.md` |
| `dotnet test Vendor.sln -c Release` (متغیرها و نام کاتالوگ معادل CI) | ۱۰۳۵ تست: ۱۰۱۶ موفق، ۰ ناموفق، ۱۹ Skip (Windows و SoftHSM) |
| اسکریپت SQL ایدمپوتنت، دو بار اجرا با `sqlcmd` | موفق؛ هر چهار ستون `BIN2` |
| حذف موقت چهار دستور کولیشن (سپس بازگردانی) | ۳ تست تازه شکست خوردند؛ یعنی نبود کولیشن را می‌گیرند |

۳۲۸ شکست قبلی ناشی از نبود Migration/Snapshot بود (۳۱۸ مورد `PendingModelChangesWarning`)؛ پس از Migration واقعی در اجرای کامل هیچ‌کدام باقی نماند. تست‌ها از `MigrateAsync` استفاده می‌کنند و از `EnsureCreatedAsync` استفاده نشده است.

### ریسک‌های باقی‌مانده

- SQL Server فاصلهٔ انتهایی را در مقایسه نادیده می‌گیرد؛ قرارداد امضاشده فاصلهٔ انتهایی `InstallationId`/`CustomerReference` را رد نمی‌کند. رفتار Fail-closed است (پیشینی؛ تغییر قرارداد خارج از دامنه).
- `IdPattern` در `StructuralValidation` از `$` استفاده می‌کند و `\n` انتهایی را می‌پذیرد (پیشینی).
- کولیشن در مدل EF نیست؛ Migration بعدی روی این ستون‌ها باید آن را تکرار کند.
- `Down` سابقهٔ ضدبازپخش را حذف می‌کند (D-134، دامنهٔ بازگشت).
- Migration روی هیچ دیتابیس مشتری یا عملیاتی اجرا نشده است. تست‌های Windows/TPM محلی اجرا نشدند.

## دور اصلاح معنای وضعیت (۲۰۲۶-۱۲-۰۴)
- **نقص:** مرحلهٔ ۱ بدون اجرای هیچ Lock/Unlock، وضعیت `Applied`، `AppliedAtUtc`، رخداد `VendorCommandApplied` و پاسخ `applied=true` ثبت می‌کرد.
- **اصلاح:** وضعیت `Validated` (از قرارداد D-131)، `AppliedAtUtc` تهی، رخداد `VendorCommandRecorded`، پاسخ `applied=false` در تحویل اول و تکراری. شکل پاسخ، کدهای خطا، Sequence/Nonce و قرارداد امضاشده تغییر نکردند.
- **بدون Migration:** فقط مقدار رشته‌ای در ستون موجود؛ `has-pending-model-changes` بدون تغییر. جدول در هیچ دیتابیس مشتری ساخته نشده، پس ردیف `Applied` قدیمی برای تبدیل وجود ندارد. دیتابیس آزمایشی که پیش از این اصلاح فرمان ثبت کرده باشد ردیف `Applied` نادرست دارد.
- **باز برای مرحلهٔ ۲:** گارد فقط‌افزودنی Inbox با گذار `Validated`→`Applied` سازگار نیست؛ انقضای فرمان ثبت‌شده و ACK آن تصمیم می‌خواهد (D-134).
- **ادغام main:** `7e68193` (PR #881)؛ تعارض فقط `docs/INDEX.md` و `docs/WORK_LOG.md`؛ هر دو طرف حفظ شدند.


### آزمون‌های دور اصلاح وضعیت (محلی، SQL Server 2022 دورریختنی)
- اجراشده و موفق: آزمون‌های `*VendorOperationalCommand*` (۴۰ از ۴۰ پیش از اصلاحات بازبینی)؛ `Template.sln` و `Vendor.sln` (اعداد نهایی در `WORK_LOG` و PR)؛ `generate_migrations.py --check`، `verify_migration_model.py`، `scripts/tests/test_*.py`، `has-pending-model-changes`، `check_static_assets.py`.
- اجرانشده محلی: ClientApp، E2E، Publish، تست‌های Windows، Secret Scan و Semgrep (به CI سپرده شد).
- بازبینی مستقل: `architect`، `security-reviewer`، `code-reviewer`؛ بدون Critical/High. اعمال شد: آزمون رد داخل تراکنش، واژه‌ها و مستندات کهنه، پرسش‌های مرحلهٔ ۲. اعمال نشد: قید CHECK (نیازمند تغییر Schema؛ به مرحلهٔ ۲ سپرده شد).

## تأیید مالک برای معنای `applied` (۲۰۲۶-۱۲-۰۴)
مالک تغییر معنای `applied` در مرحلهٔ ۱ را تأیید کرد. متن قرارداد در D-134 بند ۸ و `docs/api/VENDOR_COMMAND_APPLY_API.md` ثبت شد. فقط مستندات تغییر کرد؛ مرحلهٔ ۲ و سایر بخش‌های Licensing دست‌نخورده‌اند.
