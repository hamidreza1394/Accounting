# تحویل: First Activation واقعی با Bundle ساخته‌شده از خروجی Vendor (V3)

- Issue: #929 (شمارهٔ مستقل ندارد)
- PR: وابسته به #953 (Base همان شاخهٔ #953 است تا helperهای `CustomerDatabase`/`IssueSequenceAsync` تکرار نشوند)؛ پس از ادغام #953 Base به `main` تغییر می‌کند.
- وضعیت (D-030): تست‌ها `Implemented`؛ رفتار D-142 همچنان `NeedsApproval`؛ `VendorV3IssuanceGate` بسته ماند.

## هدف
اثبات زنجیرهٔ «Vendor ← مجوز V3 صادرشده ← Bundle ← First Activation روی Customer تازه ← ذخیره ← Restart ← اعتبارسنجی مجدد» روی Customer Host واقعی (HTTP) و SQL Server واقعی، بدون Seed مجوز.

## تغییرات
- کد تولیدی: `Server/Infrastructure/Licensing/CustomerActivationService.cs` (دو Pre-check بدون Write). تست: `tests/Vendor.Host.Tests/VendorV3SubjectEntitlementTests.FirstActivation.cs` (۴ تست). هیچ Migration یا Schema تغییر نکرد.

## آنچه واقعی است
`VendorV3LicenseDraft` / `VendorLicensePayloadBuilder` / `VendorLicenseEnvelopeFactory` (مجوز)، `VendorOfflineRevocationSnapshotFactory` (اسنپ‌شات ابطال)، قرارداد و Canonical Serializer بستهٔ provisioning و Verifier سمت Customer، `LicenseEnvelopeValidator`، `SubjectEntitlementEnforcementPolicy`، `OfflineRevocationConsumer` (امضا، Trust، Sequence)، `CustomerActivationService`، تراکنش/applock روی SQL Server، `CustomerLicenseRuntimeEvaluator`، مسیر HTTP (`/api/v1/licensing/activation`، Anti-forgery، local-only، Rate limit).

## Stand-inهای اعلام‌شده (اثبات تولیدی محسوب نمی‌شوند)
1. اثبات هویت Windows CNG و metadata کلید نصب (سخت‌افزار؛ تست مستقل دارد).
2. وضعیت ابطال: Store درون‌حافظه‌ای مشترک بین Hostها (جایگزین Store پایدار/TPM) و یک `IActivationRevocationStep` تست که `OfflineRevocationConsumer` واقعی را صدا می‌زند. Applier واقعی در #949 است و هنوز در `main` نیست؛ بدون آن، Activation روی Host واقعی fail-closed (503) می‌شود.
3. امضاکنندهٔ Acknowledgement.
4. بستهٔ provisioning با امضاکنندهٔ هم‌قرارداد `IProvisioningSigningProvider` و همان Serializer ساخته می‌شود، نه از مسیر Approval دو‌نفره (که به دیتابیس Vendor نیاز دارد و تست dual-host مستقل دارد).
5. `CustomerActivationBundle` را هنوز هیچ کد Vendor تولید نمی‌کند؛ تست سه جزء امضاشده را سر هم می‌کند. این یک **شکاف محصولی** است (نیاز به تصمیم مالک).

## تست‌ها (SQL Server 2022 واقعی، کانتینر موقت)
| تست | پوشش |
|---|---|
| `FirstActivation_VendorIssuedBundle_ActivatesFreshCustomer_SurvivesRestart_IsIdempotent_AndLoginOnlyFollowsActivation` | نصب تازه (۰ مجوز/کاربر/شرکت) ← 503 روی Login ← Activation ← ۱ مجوز، ۱ کاربر، ۱ شرکت ← بدون Session ← تکرار Bundle بی‌اثر ← Restart ← تکمیل Enrollment ← Bundle دیگر `activation_closed` ← Restart ← Login فقط اکنون ← ردیف DB و `formatVersion=3` و `CompanyReference` Vendor |
| `FirstActivation_RejectedBundles_LeaveTheInstallationUnlicensed_AndNothingIsCreated` | ۱۲ حالت رد (Payload دست‌کاری، امضای خراب، کلید نامعتبر، ماژول نخریده، نصب دیگر، بستهٔ مجوز/Sequence/شرکت دیگر، امضای بستهٔ خراب، اسنپ‌شات با کلید ناموثق، JSON خراب، خالی) + شکست میانهٔ فرآیند (Revocation step) ← هیچ ردیفی ساخته نشد ← Bundle اصلی پس از آن فعال می‌شود |
| `FirstActivation_WrongInstallationOrMode_IsRefused_AndCloudNeverActivatesAnonymously` | نصب دیگر، `license_revoked` توسط اسنپ‌شات Vendor، Cloud ← `501 activation_cloud_blocked`؛ هیچ ردیفی ساخته نشد |
| `FirstActivation_PackageBeyondTheLicense_LeavesBootstrapPending_AndIsRecoverableWithACorrectPackage` | یافتهٔ زیر |

نتیجه: ۴ اجرا، ۴ موفق؛ کل کلاس `VendorV3SubjectEntitlementTests`: ۴۱ اجرا، ۴۱ موفق (پیش از اصلاح اتمیک؛ پس از اصلاح: ۴ تست جدید ۴/۴ و `FirstActivation*` در Template.Tests ۲۴/۲۴).

## اصلاح اتمیک (افزوده‌شده در همین PR)
یافتهٔ اولیه: بستهٔ فراتر از مجوز پس از Import مجوز رد می‌شد (`bootstrap_pending`). اصلاح: `CustomerActivationService` اکنون پیش از هر Write، (۱) `AreSubsystemsEntitled` (همان قاعدهٔ مرحلهٔ provisioning) و (۲) سقف `MaxCompanies` را بررسی می‌کند؛ رد با `provisioning_not_entitled_for_company` / `provisioning_company_capacity_exceeded` و هیچ ردیفی ساخته نمی‌شود، فاز `unlicensed` می‌ماند و Retry با Bundle معتبر موفق است (تست چهارم). تست‌های موجود `FirstActivation*` در Template.Tests: ۲۴/۲۴ موفق.
باقی‌ماندهٔ اتمیک بودن: Import مجوز و Apply بسته هنوز دو تراکنش جدا هستند؛ شکست زیرساختی (قطع DB/امضاکنندهٔ Ack) بین این دو همچنان `bootstrap_pending` می‌سازد (قابل بازیابی با همان مجوز). تراکنش واحد نیازمند تغییر معماری است و بدون تصمیم مالک انجام نشد.

## اجرا نشد / اثبات‌نشده
- Applier واقعی ابطال (#949) و Store پایدار/TPM در Activation؛ CNG واقعی (نیاز به Windows)؛ مسیر Approval دو‌نفرهٔ Vendor برای ساخت بسته؛ Backup/Restore پس از Activation؛ Cloud؛ مجوزهای Individual Scope (`activation_individual_scope_not_supported`).

## دستور اجرا
`dotnet run --project tests/Vendor.Host.Tests -c Release --no-build -- -method "*FirstActivation_*"` با `FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1`.
