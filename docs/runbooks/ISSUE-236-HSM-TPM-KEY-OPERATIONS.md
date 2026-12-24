# Runbook عملیات کلید HSM/TPM — Issue #236 / D-055

- **وضعیت پس از D-107:** الزام HSM برای امضای مرکزی Vendor superseded شده است؛ Vendor v1 پس از پیاده‌سازی و آزمون Windows CNG با AssuranceLevel=SoftwareProtected می‌تواند بدون HSM فعال شود. این Runbook HSM-specific برای مسیر سخت‌افزاری آینده نگه داشته می‌شود. Customer ACK و Customer offline-revocation همچنان تابع D-055/D-057 و تأمین backend امن/TPM خود هستند.
- **دامنه تاریخی:** کلیدهای مرکزی Vendor برای امضای بسته، لایسنس و revocation آفلاین، و کلید مستقل هر نصب مشتری برای ACK. از D-107 به بعد، این Runbook برای HSM آینده است؛ مسیر SoftwareProtected مرکزی Vendor در handoff D-107 تعریف شده و نباید این Runbook را به‌عنوان مانع HSM برای Vendor v1 تفسیر کرد.
- **اصل غیرقابل‌مذاکره:** کلید خصوصی هرگز export، serialize، backup به‌صورت فایل، commit، log یا داخل بستهٔ Provisioning نمی‌شود. SoftHSM و کلید آزمایشی هرگز Production نیستند. امضای SoftwareProtected طبق D-107 یک Provider تولیدی مستقل با CNG است، نه fallback به SoftHSM یا فایل کلید.
- **مبنای استقرار:** deployment-neutral؛ Vendor می‌تواند روی سرور اختصاصی یا میزبان ابری اجرا شود. این Runbook به Azure/AWS وابسته نیست.

## 1. نقش‌ها و تفکیک مسئولیت

| نقش | مسئولیت | ممنوعیت |
|---|---|---|
| Security Owner | تصویب Key Ceremony، rotation، revoke و بازیابی | دسترسی انفرادی به PIN یا مادهٔ کلید خصوصی |
| HSM Custodian A | کنترل فیزیکی/مدیریتی HSM و اجرای دستورهای مصوب | تأیید عملیات خودش |
| HSM Custodian B | شاهد مستقل و تأیید نفر دوم | استفاده از حساب اپراتور اول |
| Vendor Maker | ثبت درخواست صدور بسته/لایسنس | تأیید درخواست خودش |
| Vendor Checker | تأیید مستقل طبق Maker-Checker موجود | دسترسی به private key |
| Vendor Runtime Identity | فقط جست‌وجوی کلید مجاز و عملیات امضای لازم | مدیریت کلید، export، تغییر policy یا دسترسی مدیریتی HSM |
| Customer Installer Admin | اجرای ceremony محلی ACK و انتقال public key | انتقال private key به Vendor یا نصب دیگر |

دو نفر باید هویت یکدیگر را مستقل تأیید کنند. حساب مشترک، PIN مشترک بین اپراتورها، تأیید self-approval یا ثبت دستی تأیید پس از عملیات مجاز نیست.

## 2. تفکیک کلیدها و قرارداد PKCS#11

برای هر کلید یک KeyId یکتا و نسخه‌دار ثبت شود؛ نمونه‌های نام‌گذاری صرفاً الگو هستند:

- "vendor-package-YYYY-vN" — امضای بستهٔ Provisioning
- "vendor-license-YYYY-vN" — امضای لایسنس
- "vendor-revocation-YYYY-vN" — امضای snapshot ابطال آفلاین مشتری
- "customer-INSTALLATION-REFERENCE-ack-vN" — کلید ACK همان نصب، خارج از HSM مرکزی Vendor

کلیدهای بسته، لایسنس و revocation باید سه جفت‌کلید مستقل باشند، حتی اگر در یک HSM/partition قرار گیرند. کلید ACK هر نصب نیز مستقل است و هیچ‌گاه بین دو نصب کپی نمی‌شود. هیچ purpose مجاز به استفاده از KeyId purpose دیگر نیست.

برای private-key objectهای Vendor، Key Ceremony باید این ویژگی‌ها را تأیید کند:

- نوع کلید EC با منحنی P-256 و پارامتر DER مربوط به OID 1.2.840.10045.3.1.7.
- CKA_SIGN=true، CKA_SENSITIVE=true و CKA_EXTRACTABLE=false.
- CKA_ALWAYS_SENSITIVE=true و CKA_NEVER_EXTRACTABLE=true.
- CKA_LABEL و CKA_ID دقیقاً برابر KeyId نسخه‌دار باشند.
- عملیات مجاز Runtime فقط در حد نیاز امضا و خواندن metadata عمومی/صفات مجاز باشد؛ Runtime مجوز مدیریت token، ساخت/حذف کلید، wrap/unwrap یا export کلید نداشته باشد.
- Provider در محیط غیرتستی باید Hardware Slot و manufacturer/model دقیقاً allowlist‌شده را ببیند.

این Runbook دستور ساخت کلید را به CLI خاصی گره نمی‌زند؛ دستورهای واقعی باید از راهنمای همان HSM تأییدشده گرفته شوند. هرگز دستور یا ابزار ناشناخته‌ای را روی token عملیاتی اجرا نکنید.

## 3. پیش‌شرط‌های Key Ceremony

پیش از جلسه:

1. D-055 و Issue مربوط تصویب شده باشند؛ مدل HSM، firmware، مکان فیزیکی، پشتیبانی، HA/DR و هزینه به‌صورت مکتوب تصویب شده باشند.
2. HSM واقعی با firmware تأییدشده، serial/asset ثبت‌شده و slot سخت‌افزاری در دسترس باشد. SoftHSM برای این مرحله ممنوع است.
3. HSM در محیط ایزوله و تحت کنترل دو Custodian قرار گیرد؛ ساعت میزبان و audit logging بررسی شود.
4. هویت اپراتورها، مجوزهای دو نفره، نقش Runtime و روش امن تحویل PIN/credential آماده باشد.
5. Vendor trust store و مشتریان هدف، مسیر ثبت public key و rollback plan مشخص داشته باشند.
6. درخواست Ceremony شامل purpose، KeyId، محیط، token/partition، تاریخ شروع و پایان اعتبار، درخواست‌کننده و تأییدکننده باشد.

## 4. اجرای Key Ceremony برای Vendor

1. دو Custodian هویت، وضعیت فیزیکی/firmware و token/partition را با هم بررسی و ثبت کنند.
2. برای package، license و offline-revocation به‌صورت جداگانه سه جفت‌کلید ECDSA P-256 داخل HSM تولید شود؛ private key هر سه باید از ابتدا non-extractable باشد.
3. برای هر private key، KeyId جدید و غیرقابل‌استفادهٔ مجدد تعیین و به‌عنوان CKA_LABEL و CKA_ID ثبت شود.
4. با read-back صفات عمومی هر سه کلید، non-extractable بودن، حساسیت، مجوز sign و curve بررسی شود. اگر هر attribute قابل‌خواندن/تأیید نیست، کلید تا رفع ابهام فعال نشود.
5. فقط public key متناظر استخراج شود؛ fingerprint آن با ابزار مستقل محاسبه و توسط هر دو Custodian امضا/تأیید شود.
6. public key و KeyId در trust storeهای Vendor و مصرف‌کنندگان مجاز ثبت شود. هیچ private key یا backup حاوی private key از HSM خارج نشود.
7. Runtime identity فقط دسترسی لازم برای دو KeyId مجاز دریافت کند. دسترسی مدیریتی و عملیات کلید در اختیار Runtime قرار نگیرد.
8. آزمون sign/verify با payload تستی غیرحساس انجام شود؛ سپس هر دو Custodian نتیجه، fingerprint، KeyId، token model، firmware و زمان را در صورت‌جلسه ثبت کنند.
9. خروجی جلسه شامل public keys، fingerprints، تنظیمات غیرمحرمانه و صورت‌جلسه باشد؛ PIN، private key، token backup secret و دادهٔ حساس در گزارش ثبت نشود.


## 4.1. کلید مستقل snapshot ابطال آفلاین — Issue #214

- Vendor از IOfflineRevocationSigningProvider جدا از ILicenseSigningProvider و IProvisioningSigningProvider استفاده می‌کند.
- تنظیم کلید PKCS#11 از مسیر Signing:Pkcs11:OfflineRevocationKey:KeyId دریافت می‌شود و باید با دو KeyId دیگر متفاوت و نسخه‌دار باشد.
- Public key این purpose باید در trust set مستقل مصرف‌کنندهٔ revocation ثبت شود؛ قرار دادن آن فقط در trust set لایسنس مجاز نیست.
- Default provider برای revocation نیز unavailable/fail-closed است. فعال شدن PKCS#11 مستلزم provision شدن هر سه private-key object و verify شدن صفات هر سه است.
- این تفکیک فقط قابلیت امضا را فراهم می‌کند؛ صدور/ذخیره/توزیع snapshot ابطال و اتصال آن به Maker-Checker در Issue #214 مرحلهٔ جداگانه دارد.

## 5. کلید ACK در نصب مشتری — TPM/OS secure storage

1. کلید ACK روی همان نصب مشتری تولید شود؛ عملیات تولید و امضا باید محلی و بدون اتصال اینترنت/Vendor انجام شود.
2. در Windows از TPM/CNG یا backend محافظت‌شدهٔ سیستم‌عامل و در Linux از TPM2/PKCS#11 محلی یا secure keystore مورد تأیید استفاده شود؛ backend باید non-exportable بودن را اثبات کند.
3. اگر backend امن در دسترس نیست یا صفات non-exportable قابل اثبات نیست، ACK امضاشده فعال نشود و نصب fail-closed بماند.
4. KeyId یکتا و نسخه‌دار به installation reference متصل شود؛ کلید یک نصب برای نصب دیگر قابل استفاده نیست.
5. فقط public key و fingerprint از مسیر درخواست/پاسخ آفلاین ثبت‌شده به Trust Store مشتری و Vendor منتقل شود. private key هرگز ارسال یا backup فایل‌محور نشود.
6. امضای ACK با ECDSA P-256 روی بایت‌های canonical دقیق و بدون تماس شبکه انجام شود.
7. در تعویض مادربرد/TPM، خرابی OS keystore یا نصب مجددی که key handle را از بین می‌برد، کلید قبلی قابل بازیابی فرض نشود: نصب جدید باید کلید تازه بسازد، public key را دوباره enroll کند و KeyId قبلی revoke شود.

### فرمان فعلی Key Provisioning برای Windows

- در نسخهٔ Windows، اپراتور محلی با حسابی که باید مالک/دارندهٔ دسترسی کلید نصب باشد، فرمان زیر را اجرا می‌کند:
  `dotnet Server.dll --provisioning-ack-key create`
- با Software KSP باید پرچم `--confirm-software-provider-risk` هم داده شود؛ بدون آن کلیدی ساخته نمی‌شود و کد خروجی ۳ است.
- فرمان فقط روی Windows اجرا می‌شود و InstallationId را از تنظیمات معتبر نصب، ProviderName/KeyVersion/MachineKey را از بخش Provisioning:CustomerAcknowledgementSigning می‌خواند.
- خروجی فقط metadata و Base64 کلید عمومی SubjectPublicKeyInfo را چاپ می‌کند؛ private key هرگز export یا نمایش داده نمی‌شود. ایجاد کلید موجود با همان نسخه رد می‌شود؛ برای rotation باید KeyVersion جدید تعیین شود.
- این فرمان Enabled را تغییر نمی‌دهد. تا ثبت و تطبیق public key در Trust Store مشتری و Vendor و تأیید ceremony، گزینهٔ Enabled باید false بماند.
- Provider پیش‌فرض Microsoft Platform Crypto Provider است. اگر TPM/KSP موجود یا قابل‌استفاده نباشد، فرمان fail-closed می‌شود؛ انتخاب Microsoft Software Key Storage Provider فقط با تغییر صریح تنظیمات و پذیرش assurance پایین‌تر مجاز است.
- برای MachineKey=true، کلید را تحت identity سرویس اجرا/ایجاد کنید یا ACL دقیق کلید را طبق سیاست Windows تنظیم کنید؛ دسترسی Administrator عمومی یا حساب‌های غیرمرتبط اضافه نشود. پیکربندی نهایی ACL باید در آزمون استقرار واقعی تأیید شود.

## 6. PIN، credential و Runtime access

- PIN و credential فقط از Secret Store یا Environment امن همان میزبان به process تزریق شوند؛ هرگز در Git، appsettings tracked، command line، package، crash dump یا log قرار نگیرند.
- در Production، فایل Environment یا Secret Store باید ACL محدود به service identity داشته باشد؛ دسترسی خواندن/تغییر credential ثبت و بازبینی شود.
- Runtime identity مجوز sign-only و دسترسی به KeyIdهای تعیین‌شده داشته باشد. حساب Runtime مدیر HSM نباشد.
- تغییر PIN، reset token، unlock، تغییر ACL یا تنظیمات partition فقط در Ceremony جداگانه و با دو نفر انجام شود.
- در log فقط purpose، KeyId عمومی، نتیجه، correlation و زمان ثبت شود؛ payload، signature، PIN، private/public key bytes یا exception message حاوی مسیر/credential ثبت نشود.

## 7. Rotation و هم‌پوشانی Trust Store

1. پیش از rotation، purpose مشخص (package/license/offline-revocation/ACK)، KeyId جدید و بازهٔ اعتبار آن تصویب شود؛ کلید قدیمی حذف یا overwrite نشود.
2. جفت‌کلید جدید داخل HSM تولید و public key آن در Trust Storeهای Vendor و مشتریان هدف اضافه شود.
3. پیش از تغییر signer، verifierهای همهٔ مسیرهای مصرف باید هر دو KeyId جاری و جدید را بپذیرند.
4. signer به KeyId جدید تغییر کند؛ تست sign/verify واقعی و audit ثبت شود.
5. دورهٔ overlap تا پایان عمر artifactهای امضاشدهٔ قدیمی و فرصت توزیع آفلاین ادامه یابد. تاریخ پایان باید بر اساس چرخهٔ انتشار و نصب‌های آفلاین تصویب شود، نه حدس.
6. پس از اثبات پوشش، KeyId قدیمی revoke شود؛ public key قدیمی فقط برای اعتبارسنجی تاریخی/ممیزی نگهداری شود و برای امضای جدید قابل استفاده نباشد.
7. trust snapshot امضاشده و شماره‌نسخه‌دار برای نصب‌های آفلاین منتشر و دریافت آن‌ها در گزارش عملیاتی ثبت شود.

## 8. Revocation و رخداد compromise

در صورت افشای احتمالی، دسترسی غیرمجاز، فقدان کنترل HSM یا خروج غیرمجاز private key:

1. Incident Commander و Security Owner مطلع شوند؛ صدور جدید با KeyId مشکوک فوراً متوقف شود.
2. KeyId در Vendor trust policy به وضعیت revoked منتقل و هر تلاش امضا با آن رد شود.
3. جفت‌کلید جایگزین در Ceremony جدید ساخته شود؛ trust overlap فقط در حدی که امنیت اجازه می‌دهد حفظ شود.
4. trust/revocation snapshot امضاشده و نسخه‌دار تولید و از کانال‌های آنلاین و انتقال آفلاین توزیع شود.
5. نصب آفلاین تا دریافت trust update جدید باید با سیاست fail-closed عمل کند؛ عدم دریافت update نباید به معنی پذیرش خودکار کلید revoke‌شده باشد.
6. بازهٔ احتمالی compromise، artifactهای صادرشده، درخواست‌های pending و audit eventها بررسی شوند؛ هیچ payload یا private key در گزارش incident درج نشود.
7. بازیابی سرویس فقط پس از تأیید دو نفره، سلامت HSM، صحت trust store و آزمون sign/verify مجاز است.

## 9. Backup، Recovery و Disaster Recovery

### HSM Vendor

- Backup فقط با روش رسمی و پشتیبانی‌شدهٔ همان سازنده، داخل مرز امن HSM و تحت کنترل دو نفر انجام شود.
- اگر سازنده backup رمز‌شده/شکافتن دانش/کворوم را پشتیبانی می‌کند، تعداد Custodianها، محل رسانه، کنترل دسترسی، آزمون بازیابی و تاریخ انقضا ثبت شود.
- private key به PFX/PEM/DER یا فایل قابل‌حمل export نشود؛ اگر backup procedure نیازمند خروج private key به فایل باشد، آن روش برای این سامانه ممنوع است.
- Backup رمز‌شده در محل جدا از HSM اصلی و با دسترسی دو نفره نگهداری شود. رسانه و دسترسی‌ها دوره‌ای بازبینی شوند.
- Restore فقط در محیط بازیابی ایزوله و با دو Custodian انجام شود؛ پس از restore، fingerprint public key، KeyId، صفات non-extractable، policy و audit chain بررسی شود.
- اگر HSM/backup قابل بازیابی نیست، کلید جدید تولید و rotation/revocation انجام شود؛ کلید گمشده با software fallback جایگزین نشود.

### TPM/OS secure store مشتری

- private key غیرقابل‌استخراج TPM به‌صورت فایل backup نمی‌شود. روش recovery، re-enrollment نصب با کلید تازه است.
- از دیتابیس/فایل مشتری فقط public key، KeyId، metadata enrollment و trust state قابل backup هستند؛ این داده‌ها private key محسوب نمی‌شوند.
- restore یک backup قدیمی نباید باعث اعتماد مجدد به KeyId revoke‌شده شود؛ trust/revocation anchor باید از مسیر مستقل و نسخه‌دار به‌روز شود.

## 10. Health، alerting و پاسخ به Provider outage

- endpoint مانیتورینگ Vendor: /health/signing. وضعیت unhealthy یا HTTP 503 باید به alert عملیاتی تبدیل شود.
- مانیتورینگ باید availability، latency، timeout، خطای login، نبود token، نبود key، mismatch manufacturer/model، unsupported mechanism و شکست audit append را ثبت کند.
- alertها فقط شناسهٔ خطا، purpose، KeyId عمومی، correlation و زمان را نشان دهند؛ PIN، payload، signature و exception message خام ممنوع‌اند.
- در outage، هیچ امضای cache‌شده، software fallback یا کلید تستی استفاده نشود. درخواست صدور در وضعیت retry-safe باقی بماند و API پاسخ عمومی 503 بدهد.
- پس از بازگشت Provider، health probe، sign/verify تستی کنترل‌شده، audit append و وضعیت trust بررسی شود؛ سپس صدور با تأیید مسئول مجاز از سر گرفته شود.
- پایش /health/signing باید توسط ابزار مانیتورینگ مستقل استقرار انجام شود؛ خود endpoint به‌تنهایی notification ارسال نمی‌کند.

## 11. شواهد و فرم صورت‌جلسه

برای هر Ceremony/rotation/revoke/recovery یک رکورد غیرمحرمانه نگهداری شود:

- شناسهٔ Ceremony و Issue/Change request
- Purpose (package/license/customer-ack)، KeyId و نسخه
- نوع/مدل/firmware/token serial یا installation reference
- fingerprint public key و hash تنظیمات trust store
- صفات کلیدی تأییدشده (بدون مقادیر محرمانه)
- هویت دو Custodian، Maker و Checker و زمان UTC
- نتیجهٔ آزمون sign/verify و audit correlation
- تاریخ فعال‌سازی، پایان overlap و تاریخ revoke برنامه‌ریزی‌شده
- نتیجهٔ backup/restore drill و محل نگهداری امن آن (بدون secret)

**هرگز** PIN، private key، token backup secret، payload کامل، signature یا فایل حاوی key material را به صورت‌جلسه پیوست نکنید.

## 12. وضعیت اجرایی فعلی

- HSM واقعی خریداری/اجاره نشده و بودجهٔ فعلی صفر است؛ طبق D-107 این موضوع دیگر مانع Vendor v1 نیست، مشروط به پیاده‌سازی/تست SoftwareProtected. Provider فعلی تا آن زمان unavailable/fail-closed باقی می‌ماند.
- SoftHSM فقط برای Testing و CI یا مسیرهای مجاز Development/Staging طبق D-056 است؛ هیچ SoftHSM token به‌عنوان Provider Production استفاده نمی‌شود. SoftwareProtected تولیدی Vendor باید Windows CNG/Certificate Store باشد.
- مدل و سازندهٔ HSM، محل فیزیکی، HA/DR و قرارداد پشتیبانی هنوز انتخاب نشده‌اند؛ در نتیجه بخش‌های HSM این Runbook فعلاً **قابل اجرا نیستند**.
- Customer ACK production signing نیز تا پیاده‌سازی و اثبات backend غیرقابل‌استخراج TPM/OS و trust enrollment آفلاین فعال نمی‌شود.
- این سند راهنمای عملیاتی است؛ اجرای آن بدون HSM واقعی، دو Custodian و تأیید Security Owner مجاز نیست.

## 13. Customer offline-revocation TPM NV Extend index (D-057 / Issue #364)

این NV index با کلید امضای ACK یا کلید رمزنگاری/امضای TPM مشتری یکی نیست. کاربرد آن فقط ثبت hash-chain غیرقابل بازگشت برای وضعیت ابطال آفلاین است.

### 13.1 مشخصات index و مالکیت

- نوع NV index: TPM_NT_EXTEND، الگوریتم نام/هش SHA-256، اندازهٔ NV برابر 32 بایت.
- Index تازه باید «نانوشته» باشد (بیت `TPMA_NV_WRITTEN` صفر)؛ حالت اولیهٔ منطقی آن 32 بایت صفر است و runtime آن را `InitialAnchorDigest` می‌گیرد (`NvRead` روی Index نانوشتهٔ Extend طبق مشخصه با `TPM_RC_NV_UNINITIALIZED` شکست می‌خورد). Index دارای WRITTEN هنگام provisioning یعنی تازه نیست و fail-closed است؛ reset یا redefine مجاز نیست.
- Runtime فقط مجوز Read و Extend روی همان index را دریافت می‌کند. مجوز Owner/Platform برای Define/Undefine/ChangeAuth فقط در Ceremony اپراتور مجاز باقی می‌ماند.
- Authorization باید با TPM policy مناسب به هویت سرویس محدود شود؛ PIN/auth value در command line، appsettings، Git، log یا telemetry قرار نمی‌گیرد. تحویل secret از Windows Credential Manager/DPAPI سازمانی یا systemd credentials/secret manager انجام می‌شود.
- NV index باید از هر backup دیتابیس مشتری مستقل باشد. Backup دیتابیس شامل envelope و anchor digestهاست، نه NV state یا TPM authorization.

### 13.2 Ceremony تعریف index

1. دو Custodian مجاز هویت TPM، firmware، فعال‌بودن TPM 2.0، SHA-256 و دسترسی runtime را ثبت کنند.
2. index با handle رزروشده و ثبت‌شده در inventory سازمان تعریف شود؛ انتخاب handle نباید با indexهای موجود تداخل داشته باشد.
3. TPM_NT_EXTEND، SHA-256 و dataSize=32 و policyهای Read/Extend/عدم امکان حذف توسط runtime بررسی شوند.
4. یک مقدار آزمایشی غیرعملیاتی Extend شود؛ read-back باید دقیقاً با SHA-256 مقدار قبلی به‌علاوه extension data برابر باشد.
5. index عملیاتی فقط با مقدار صفر provision شود. پس از پذیرش اولین snapshot، هرگز به صفر برگردانده یا دوباره تعریف نمی‌شود.
6. handle، policy digest، fingerprint عمومی TPM، مدل/firmware، Custodianها و نتیجهٔ آزمون ثبت شود؛ هیچ auth value یا secret ثبت نشود.

#### ابزار Provisioning ویندوز

ابزار create-only در tools/TpmNvIndexProvisioner قرار دارد و در Template.sln build می‌شود. آن را فقط در نشست Administrator کنترل‌شده و با secret injection اجرا کنید:

- FARANOU_TPM_NV_AUTH_BASE64 الزامی است و مقدار auth تصادفی 1 تا 32 بایت برای index است.
- FARANOU_TPM_PLATFORM_AUTH_BASE64 در صورت تنظیم‌شدن Platform hierarchy auth لازم است؛ در غیر این صورت خالی می‌ماند.
- این دو مقدار را در command line یا PowerShell history قرار ندهید؛ از secret manager یا محیط اجرای موقت امن استفاده کنید.
- اجرا: dotnet run --project tools/TpmNvIndexProvisioner -- 0x1234
- ابزار فقط NvDefineSpace با Platform hierarchy را اجرا می‌کند، read-back ویژگی‌ها و نانوشته‌بودن (WRITTEN==0) را بررسی می‌کند و هیچ مسیر Undefine/Reset ندارد. اگر index از قبل تعریف شده باشد، عملیات باید fail شود.
- پس از provisioning، همان NV auth را از secret manager به Licensing:OfflineRevocation:Tpm:NvIndexAuthValueBase64 تزریق کنید و offset را در NvIndexOffset تنظیم کنید.

#### ابزار Provisioning لینوکس

برای Linux، ابزار scripts/provision-offline-revocation-nv-index.sh از tpm2-tools و فقط TCTI محلی /dev/tpmrm0 استفاده می‌کند. آن را با فایل‌های secret مدیریت‌شده اجرا کنید:

- FARANOU_TPM_PLATFORM_AUTH_BASE64 در این script استفاده نمی‌شود؛ مسیر Platform auth از فایل ورودی اول خوانده می‌شود.
- فایل اول Platform hierarchy authorization و فایل دوم NV index authorization خام هستند؛ فایل‌ها باید خارج از repo، با permission محدود و بدون newline ناخواسته نگهداری شوند.
- اجرا: bash scripts/provision-offline-revocation-nv-index.sh 0x1234 /secure/platform-auth.bin /secure/nv-index-auth.bin
- اسکریپت TPM2TOOLS_TCTI را به device:/dev/tpmrm0 محدود می‌کند، index را فقط define می‌کند، readback را بررسی می‌کند و هیچ دستور undefine/reset ندارد. مستندات رسمی: [tpm2_nvdefine](https://github.com/tpm2-software/tpm2-tools/blob/master/man/tpm2_nvdefine.1.md)، [tpm2_nvread](https://github.com/tpm2-software/tpm2-tools/blob/master/man/tpm2_nvread.1.md)، [Authorization Formatting](https://github.com/tpm2-software/tpm2-tools/blob/master/man/common/authorizations.md).
- پس از provisioning، مقدار index auth را از همان secret manager به Licensing:OfflineRevocation:Tpm:NvIndexAuthValueBase64 تزریق کنید. اسکریپت Linux نیز هنوز روی TPM سخت‌افزاری این پروژه اجرا/تأیید نشده است.

### 13.3 Runtime و Recovery

- Windows: adapter از TSS.MSR TbsDevice و TPM Base Services (TBS) استفاده می‌کند.
- Linux: StrictLinuxTpmDevice مستقیماً به /dev/tpmrm0 یا /dev/tpm0 متصل می‌شود؛ از LinuxTpmDevice کتابخانه استفاده نمی‌شود چون fallback به TCP simulator دارد.
- در هر دو پلتفرم هیچ TCP simulator، device fallback یا software fallback مجاز نیست.
- پیکربندی runtime از Licensing:OfflineRevocation:Tpm خوانده می‌شود: NvIndexOffset، NvIndexAuthValueBase64 و LinuxDevicePath. مقدار AuthValue فقط از secret injection محیط استقرار وارد شود؛ در appsettings/Git ثبت نشود.
- هر عملیات Extend باید current digest را بخواند، مقدار مورد انتظار را کنترل کند، دقیقاً یک NV_Extend انجام دهد و مقدار را مجدداً بخواند.
- Crash قبل از Extend با pending معتبر و TPM digest قبلی recover می‌شود؛ crash پس از Extend با TPM digest مورد انتظار finalize می‌شود. هر مقدار دیگر، missing pending، mismatch یا خطای TPM fail-closed است.
- TPM Clear، تعویض سخت‌افزار، حذف index یا فقدان authorization با تعریف index جدید و restore دیتابیس حل نمی‌شود. نصب باید وارد فرایند recovery/re-enrollment کنترل‌شده شود.
- قبل از Production، آزمون فیزیکی Windows 10/11، Windows Server و Linux، power-loss در هر crash window، restore backup قدیمی، TPM clear و عدم امکان Undefine توسط Runtime الزامی است.

### 13.4 وضعیت فعلی

- D-057 پذیرفته شده و migration/state store customer-side در شاخهٔ Issue #364 در حال پیاده‌سازی است.
- قرارداد NV Extend و default provider unavailable/fail-closed ثبت شده است.
- Adapter با Microsoft.TSS پیاده‌سازی شده است: Windows از TBS و Linux از device محلی strict استفاده می‌کند؛ LinuxTpmDevice کتابخانه استفاده نمی‌شود چون امکان fallback به simulator دارد. Runtime هیچ مسیر TCP یا simulator ندارد.
- ابزار create-only provisioning برای Windows/TBS و Linux/tpm2-tools اضافه شده است؛ provisioning واقعی، secret delivery/rotation و تست روی TPM سخت‌افزاری هنوز NotVerified هستند. تا آن زمان هیچ نصب Production نباید این کنترل را فعال یا ادعای anti-rollback سخت‌افزاری کند.

### 13.5 Customer runtime configuration contract

- License signer public keys: Licensing:TrustedLicenseKeys:<kid> = Base64 ECDSA P-256 SubjectPublicKeyInfo.
- Retired license signer IDs: Licensing:RetiredLicenseKeys:<kid> = true/false. A malformed flag is treated as untrusted.
- Offline revocation public keys: Licensing:OfflineRevocation:TrustedKeys:<keyId> = Base64 ECDSA P-256 SubjectPublicKeyInfo. This trust set is independent from license-signing keys.
- TPM configuration: Licensing:OfflineRevocation:Tpm:NvIndexOffset is the NV index offset (not the full 0x01xxxxxx handle); LinuxDevicePath is restricted to /dev/tpmrm0 or /dev/tpm0.
- Licensing:OfflineRevocation:Tpm:NvIndexAuthValueBase64 is a secret and must be injected from deployment secret management. Never store it in appsettings.json, user-secrets checked into a profile, command line, logs or Git.
- Server DI registers LicenseEnvelopeValidator and RevocationAwareLicenseEnvelopeValidator. A customer runtime call site must use RevocationAwareLicenseEnvelopeValidator, not LicenseEnvelopeValidator alone, to enforce revocation. If the TPM or current signed revocation snapshot is unavailable, the result is offline_revocation_unavailable and must not be treated as valid.
