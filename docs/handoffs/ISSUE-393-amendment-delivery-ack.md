# Issue #393 — رهگیری تحویل و ACK امضاشدهٔ Amendment (تصمیم S-B)

**وضعیت:** پیاده‌سازی Vendor-only در PR جاری؛ منتظر CI و بازبینی.
**Issue:** https://github.com/hamidreza1394/Accounting/issues/393
**مبنای شاخه:** `main@0766208fa663c09e745d45abc372d0a5033eb5ea`
**تصمیم مالک:** کامنت S-B در Issue #393 (2026-11-24) — گزینهٔ A، ذخیرهٔ metadata روی همان ردیف درخواست، بدون جدول ACK جدا و بدون پروتکل امضای دوم.

## قرارداد پذیرفته‌شدهٔ مالک

- بازاستفاده از `CustomerProvisioningAcknowledgementEnvelope`، validator canonical و `ProvisioningAcknowledgementTrustStore`؛ بدون broker یا trust store موازی.
- هر ACK به پنجگانهٔ زیر bind است: شناسهٔ درخواست Amendment، nonce مخصوص همان تحویل، SHA-256 payload امضاشدهٔ دقیق، `CustomerReference` و `InstallationCode`. LicenseId و Sequence در خود payload امضاشده bind هستند.
- metadata تحویل/ACK فقط روی ردیف `VendorLicenseAmendmentRequest` ذخیره می‌شود؛ پاکت کامل ACK هرگز persist نمی‌شود.
- فقط اولین ACK پذیرفته می‌شود؛ retry امضاشدهٔ دقیق idempotent است؛ digest متفاوت = Conflict؛ ACK نامعتبر/ناموثق/ناهمسان هرگز وضعیت را جلو نمی‌برد.
- `Delivered` از `Applied` تفکیک شده؛ `Applied` فقط با ACK امضاشدهٔ `Applied`/`AlreadyApplied`؛ ACK امضاشدهٔ `Rejected` با کد مجاز، رد نهایی است؛ شکست انتقال هرگز رد مشتری تلقی نمی‌شود.
- وضعیت و Audit Event در یک تراکنش ثبت می‌شوند.

## پیاده‌سازی

- **Migration `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement`** (additive): ده ستون nullable جدید (`IssuedSequence`, `DeliveredNonce`, `DeliveredPayloadSha256`, `DeliveredAtUtc`, `AcknowledgementSha256`, `AcknowledgementKeyId`, `AcknowledgementResult`, `AcknowledgementErrorCode`, `CustomerProcessedAtUtc`, `AcknowledgedAtUtc`)، گسترش CHECK Constraint وضعیت با `Delivered`/`Applied`، افزودن `Delivered` به فیلتر ایندکس یکتای «یک amendment فعال برای هر خط خرید»، **Backfill قابل‌اثبات `IssuedSequence` برای درخواست‌های قدیمی `Issued`** و **سیاست Down صریح و fail-closed** (بخش «اصلاحات بازبینی» پایین).
- **صادر شدن:** `VendorLicenseAmendmentIssuanceService.IssueApprovedAsync` اکنون `IssuedSequence` را در همان تراکنش صدور مهر می‌کند تا تحویل و هر ACK به پاکت امضاشدهٔ دقیقِ همان درخواست bind شود؛ صدور موازی بعدی همان لایسنس هرگز برای این درخواست تحویل گرفته نمی‌شود.
- **قواعد خالص** `VendorLicenseAmendmentAcknowledgementRules`: گیت تحویل/صدور مجدد/پذیرش ACK، شکل nonce، جدول نتیجهٔ ACK (Applied/AlreadyApplied → `Applied`؛ Rejected با کد مجاز → `Rejected` با `amendment_ack_rejected`) و allowlist بستهٔ کدهای رد مشتری مطابق کدهای واقعی `CustomerLicenseImportService` (fail-closed برای هر کد ناشناخته).
- **سرویس تحویل** `VendorLicenseAmendmentDeliveryService` (در تراکنش caller): اثبات یکپارچگی پاکت ذخیره‌شده (hash payload + KeyId + Algorithm) پیش از هر export، تولید nonce اختصاصی، مهر تحویل اول، و export مجدد idempotent با همان بایت‌ها و همان nonce.
- **Endpointهای جدید:**
  - `POST /api/vendor/license-amendment-requests/{id}/delivery` — اپراتور دارای `LicensesIssue` + antiforgery؛ پاسخ `no-store` با پاکت، nonce و hash payload.
  - `POST /api/vendor/license-amendment-requests/{id:guid}/acknowledgement` — machine-to-machine، `AllowAnonymous` + سیاست rate limit `provisioning-acknowledgement`؛ اعتبارسنجی با trust store و validator موجود؛ اولین ACK برنده؛ retry دقیق idempotent؛ digest متفاوت 409؛ **کلید ناشناخته در Trust Store با 401 پیش از هر دسترسی دیتابیس** و پاکت ناقص/ناهمسان/نامعتبر 400 — در هر دو حالت هیچ تغییر وضعیتی رخ نمی‌دهد؛ رویدادهای Audit `vendor.amendment.acknowledgement-confirmed/-rejected/-retried` در همان تراکنش.
- **Allowlist endpointهای عمومی** در `VendorPermissionAuthorizationTests` با مسیر M2M جدید گسترش یافت.

## Regression و شواهد

- قواعد خالص: ۸ تست جدید (گیت‌های وضعیت، شکل nonce، جدول نتیجه، allowlist رد، blocking Delivered).
- SQL Server گیت‌دار (`FARANO_VENDOR_TEST_SQLSERVER`): ۸ تست — مهر تحویل و export مجدد idempotent با شمارش Audit، رد تحویل در وضعیت‌های دیگر، fail-closed پاکت دستکاری‌شده، **تحویل هم‌زمان تکراری که به یک مهر + یک export idempotent سری‌ می‌شود (بدون deadlock)**، چرخهٔ کامل ACK امضاشدهٔ Applied با retry idempotent، رد ACK متعارض و حفظ نتیجهٔ اول، بی‌اثری ACK نامعتبر/ناموثق/ناهمسان روی وضعیت، رد نهایی ACK امضاشدهٔ Rejected، و بلاک‌بودن درخواست دوم برای همان خط خرید در وضعیت Delivered.
- Migration گیت‌دار SQL Server: ۳ تست جدید — (۱) اجرای Up روی دیتابیس واقعی با دادهٔ قدیمی (migrate تا migration قبلی، درج ردیف‌های قدیمی بدون `IssuedSequence`، سپس migrate تا آخر) و تأیید Backfill قابل‌اثبات + fail-closed برای دادهٔ مبهم؛ (۲) رد Down با THROW 51000 وقتی شاهد ACK امضاشدهٔ مشتری وجود دارد و دست‌نخوردن کامل دیتابیس؛ (۳) Down بدون شواهد ACK که ردیف‌های `Delivered` را به `Issued` پایین می‌آورد و ستون‌های تحویل/ACK را حذف می‌کند.
- Endpoint بدون دیتابیس: ۴۰۱ کلید ناموثق پیش از هر دسترسی دیتابیس و ۴۰۰ پاکت ناقص.
- اجرای محلی بدون SDK: محیط این شاخه .NET SDK ندارد؛ Build/تست‌های .NET فقط با CI اجرا می‌شوند و نتایجشان صرفاً از همان‌جا گزارش می‌شود. تست differ snapshot EF روی CI سبز است.
- هیچ ادعای موفقیت CI پیش از سبز شدن چک‌های واقعی ثبت نمی‌شود.

## اصلاحات بازبینی (2026-11-29 — یافته‌های بازبینی مستقل و CodeRabbit)

- **A1 — درخواست‌های قدیمی `Issued` بدون `IssuedSequence`:** Migration اکنون Backfill **قابل‌اثبات** اجرا می‌کند: هر پاکت amendment (`Sequence >= 2`) دقیقاً حاصل یک صدور موفق amendment است و پیش از این Migration تنها وضعیتی که چنین پاکتی دارد `Issued` است (قبل از Migration هیچ `Delivered`/`Applied` وجود نداشت)؛ پس در هر لایسنس تعداد پاکت‌ها با تعداد درخواست‌های `Issued` برابر است و هر دو، همان توالی زمانی صدور را توصیف می‌کنند. مقدار فقط زمانی نوشته می‌شود که شمارش دو طرف برابر باشد و (تک‌جفتی بودن لایسنس، یا جفت‌شدن بر اساس ترتیب زمان صدور همراه با برابری زمان‌های ثبت‌شدهٔ همان تراکنش صدور — `UpdatedAtUtc` درخواست و `CreatedAtUtc` پاکت از یک مقدار `TimeProvider` می‌آیند) برقرار باشد؛ در غیر این صورت ردیف `NULL` می‌ماند و تحویل با `amendment_envelope_missing` fail-closed می‌شود. **هیچ دادهٔ تاریخی حذف یا تغییر نمی‌کند؛ فقط ستونی که پیش‌تر وجود نداشت پر می‌شود. هیچ حدس زدن از `LastIssuedSequence` انجام نمی‌شود.**
- **Remediation برای باقی‌ماندهٔ مبهم:** ردیف‌های `Issued` با `IssuedSequence = NULL` پس از Backfill تحویل‌پذیر نیستند و خط خریدشان را بلاک می‌کنند. سیاست: فقط با تأیید مالک، از روی پاکت امضاشدهٔ واقعی همان درخواست (بررسی دستی `VendorSignedLicenseEnvelopes(LicenseId, Sequence)` با `UpdatedAtUtc` صدور) مقدار با یک UPDATE Audit‌شدهٔ دستی پر شود، یا درخواست با تصمیم مالک به `Failed` بسته شود. این حالت نیازمند ناهنجاری داده یا انحراف ساعت بیش از ۶۰ ثانیه بین چند صدور هم‌زمان یک لایسنس است و انتظار نمی‌رود در دادهٔ واقعی رخ دهد.
- **A2 — سیاست Down:** پیش از هر تغییر Schema، اگر هر ردیفی شاهد ACK امضاشدهٔ مشتری (`AcknowledgementSha256`/`AcknowledgementResult`) یا وضعیت `Applied` داشته باشد، Down با `THROW 51000` رد می‌شود و دیتابیس دست‌نخورده می‌ماند (اثبات: تست Migration). ردیف‌های `Delivered` بدون شواهد به `Issued` پایین می‌آیند تا CHECK و ایندکس یکتای قدیمی برقرار بماند؛ metadata تحویل با حذف ستون‌ها از بین می‌رود و تحویل مجددِ پس از ارتقا nonce تازه می‌سازد که برای ACKهای متصل به nonce قبلی fail-closed است. ادعای قبلی «Down کاملاً بازگشت‌پذیر» حذف شد.
- **A3 — ترتیب تراکنش و هم‌زمانی:** Endpoint تحویل حالا ردیف را داخل تراکنش `Serializable` با `UPDLOCK` می‌خواند؛ تحویل هم‌زمان تکراری در همین خواندن سری می‌شود و پس از commit اول، همان export idempotent را با 200 می‌دهد (به‌جای 409/500). Handler هم اکنون `StatusCode` سرویس را رعایت می‌کند. Endpoint ACK با همین الگو خوانده می‌شود تا دو ACK هم‌زمان به‌جای deadlock، طبق قرارداد «اولین برنده» پاسخ دهند.
- **A4 — پایداری digest:** digest تکرار ACK اکنون روی بایت‌های دقیق دریافتی (`AcknowledgementJson` + `KeyId`) محاسبه می‌شود، نه باز-serialization مدل؛ retry امضاشدهٔ دقیق همیشه همان digest را می‌دهد و نتیجه مستقل از تغییر شکل serializer/مدل است.
- **A5 — مستندات HTTP:** تفکیک 401 (کلید ناشناخته، پیش از دیتابیس) از 400 (پاکت ناقص/ناهمسان/نامعتبر) در این handoff و `WORK_LOG` اصلاح شد.

## اصلاحات بازبینی — دور دوم (2026-11-29، یافته‌های CodeRabbit روی commitهای اصلاحی)

- **Trust scope اولیه (Major؛ سپس سخت‌سازی 2026-11-30):** اصلاح اولیه در PR #811 کلید Amendment را به CustomerReference محدود کرد، اما این برای Customer دارای چند Installation کافی نبود و مسیر Provisioning ACK نیز هنوز فقط KeyId را resolve می‌کرد. PR #839 این شکاف را با `AllowedInstallations[]` می‌بندد: هر کلید فقط برای زوج دقیق `(CustomerReference, InstallationCode)` مجاز است و هر دو endpoint Provisioning/Amendment از `IsTrustedForInstallation` استفاده می‌کنند. این follow-up تا CI و Merge تأیید نشده، Verified محسوب نمی‌شود.
- **Bind به شناسه‌های زمان تحویل (Major):** ACK قبلاً با مقدارهای `CustomerNumber`/`InstallationCode` جاری ردیف‌ها مقایسه می‌شد؛ ویرایش این دو بعد از تحویل، ACK آفلاینِ در صف را بی‌اثر می‌کرد. اکنون زمان تحویل، `DeliveredCustomerNumber` (nvarchar(32)) و `DeliveredInstallationCode` (nvarchar(64)) روی همان ردیف مهر می‌شود و همهٔ bindهای ACK (شامل retry) به همین مقدارها انجام می‌گیرد. دو ستون جدید nullable در Migration و Down اضافه شد؛ سناریو با تست SQL پوشش داده شد.
- **تأیید امضا پیش از شاخهٔ retry:** digest تکرار فقط `AcknowledgementJson`+`KeyId` را پوشش می‌دهد و شامل Signature نیست؛ ارسالِ همان بایت‌ها با امضای نامعتبر قبلاً رویداد Audit «acknowledgement-retried» و 200 می‌گرفت. اکنون retry ابتدا از validator کامل عبور می‌کند؛ ارسال ناتأییدشده با 400 رد می‌شود بدون هیچ Audit و بدون تغییر وضعیت. retry دقیقِ معتبر همچنان idempotent است.
- **no-store روی همهٔ مسیرها:** هر دو handler اکنون در ابتدای اجرا `Cache-Control: no-store` را تنظیم می‌کنند تا مسیرهای خطای زودهنگام (400/401/403/404/409) هم طبق سیاست `docs/SECURITY.md` بدون cache پاسخ بگیرند؛ نوشتن‌های تکراری بعدی حذف شد.
- **استثنای tie در Backfill (Major):** اگر دو درخواست `Issued` یک لایسنس همان `UpdatedAtUtc` را داشته باشند، tie-break با `Id` می‌توانست جفت‌سازی غلط بسازد در حالی که همهٔ DATEDIFFها پاس می‌شدند. اکنون CTE `IssuanceTimeSpread` تعداد timestamp متمایز هر لایسنس را می‌شمارد و لایسنسِ دارای tie به‌طور کامل از Backfill خارج می‌شود (fail-closed؛ سناریوی «TIED» در تست Migration پوشش داده شد).
- **تست‌ها:** ادعای تست بلاک خط خرید حالا inner `SqlException` را باز کرده و عدد خطای duplicate-key (2601/2627) را الزامی می‌کند؛ سه تست SQL جدید (کلید بدون mapping، bind به شناسه‌های زمان تحویل با rename ردیف‌ها، retry با امضای نامعتبر)؛ فیکسچرها اکنون در شکست setup هم دیتابیس را drop و منابع را آزاد می‌کنند و پیش از DROP DATABASE، connection pool خود فیکسچر را خالی می‌کنند تا DROP در اجراهای محلی مکرر رد نشود؛ پاکسازی با token مستقل از لغو تست اجرا می‌شود.
- **الزام پیکربندی:** راه‌اندازیِ intake ACK اصلاحیه اکنون نیازمند scope صریح مشتری برای هر کلید در Trust Store است؛ بدون آن هیچ ACK پذیرفته نمی‌شود (سیاست fail-closed، پیش از انتشار اولیه).

## مرز تغییر

فقط `Vendor/Vendor.Persistence` (entity، DbContext، Migration، snapshot)، `Vendor/Vendor.Host` (قواعد، سرویس تحویل، دو endpoint، ثبت DI، مهر IssuedSequence)، تست‌های Vendor و مستندات. هیچ تغییر در `Server/**`، Customer DB، transport مشتری (#235/#394)، Key Ceremony یا فعال‌سازی `Licensing:RuntimeGate:Enabled` (باید `false` بماند) انجام نشده است. تولید/انتقال ACK سمت مشتری خارج از این PR است.


## 2026-11-30 — Trust key محدود به زوج Customer/Installation (PR #839؛ CI pending)

- **علت:** customer-only scope مانع استفاده از کلید یک Installation برای ACK مربوط به Installation دیگر همان Customer نمی‌شد؛ provisioning ACK نیز key-to-target scope نداشت.
- **اصلاح:** Trust Store اکنون `AllowedInstallations[]` را به‌صورت فهرست زوج‌های دقیق نگه می‌دارد. `IsTrustedForInstallation` تطبیق ordinal زوج را انجام می‌دهد؛ scope ناقص/تکراری رد و scope خالی fail-closed است. هر دو مسیر ACK از همین کنترل استفاده می‌کنند.
- **Regression:** تست واحد برای زوج‌های مجاز، cross-pair، key خالی/لغوشده و scope تکراری/ناقص؛ تست SQL Server برای رد کلید یک Installation روی Installation دیگر در همان Customer در هر دو مسیر؛ تست no-store برای پاسخ 401.
- **سازگاری استقرار:** تنظیمات قدیمی `AllowedCustomerReferences` باید به `AllowedInstallations[]` تبدیل شوند؛ تا ثبت زوج دقیق، ACK با 401 رد می‌شود. هیچ private key یا Customer code در این PR نیست.
- **اعتبارسنجی:** PR #839 باز است؛ CI نهایی و تست SQL Server در انتظارند. اجرای محلی .NET/SQL Server ادعا نمی‌شود.
