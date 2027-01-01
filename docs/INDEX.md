# فهرست مستندات و ترتیب مطالعه

نقطه شروع همه Agentها و توسعه‌دهندگان. پیش از هر کار [`../AGENTS.md`](../AGENTS.md) را بخوانید.

## ترتیب منابع حقیقت (D-030)
۱) کد در Commit مبنا ← ۲) نتیجه CI/تست ← ۳) تصمیم صریح کارفرما ← ۴) PR ادغام‌شده/تاریخچه ← ۵) مستندات ← ۶) پیشنهاد Agentها. اختلاف کد با تصمیم تأییدشده «انحراف پیاده‌سازی» ثبت می‌شود.

## واژگان وضعیت
`Accepted` تصمیم پذیرفته‌شده؛ `Implemented` در کد هست؛ `Verified` با اجرای تست/CI شاهد دارد؛ `Proposed` پیشنهاد؛ `NeedsApproval` نیازمند تأیید کارفرما؛ `Deprecated` منسوخ؛ `Blocked` مسدود؛ `NotImplemented` در کد نیست. `Deferred` موکول‌شده؛ `Rejected` ردشده با دلیل (افزوده 2026-10-24).

## فهرست

| [AGENT_SKILL_LIBRARY.md](AGENT_SKILL_LIBRARY.md) | کتابخانه مهارت‌های مشترک Agentها و قواعد استفاده از VoltAgent |
| سند | کاربرد |
|---|---|
| [TRADE_MODULE.md](TRADE_MODULE.md) | معماری، امنیت چندشرکتی، استفاده مشترک از دوره‌های مالی، فرم‌ها، گزارش‌ها و مسیر استخراج ماژول بازرگانی (D-061/D-062) |
| [TRADE_S3_ARCHITECTURE.md](TRADE_S3_ARCHITECTURE.md) | مبنای پذیرفته‌شده S3 در D-086 و قرارداد Tenant/Company و استقرار مشترک/اختصاصی در D-087 |
| [DATABASE.md](DATABASE.md) و [database-migrations.md](database-migrations.md) | مدل منطقی و Schema فعلی/هدف، قواعد مالکیت پیش‌فرض Company-owned و اشتراک کنترل‌شده در D-105، قواعد Migration و انحراف پیاده‌سازی D-087 |
| [ACCESS_CONTROL_ARCHITECTURE.md](ACCESS_CONTROL_ARCHITECTURE.md) و [SECURITY.md](SECURITY.md) | قرارداد هویت، عضویت، authorization و جداسازی Tenant/Company؛ D-087 بر فرض تاریخی Company=Tenant مقدم است |
| [handoffs/ISSUE-397-s3-0-tenant-company-audit.md](handoffs/ISSUE-397-s3-0-tenant-company-audit.md) | ممیزی ایستای مدل Core/Trade، FK/unique index، WorkContext، Migration pipeline و بازبینی مالکیت V3.2 پس از D-087؛ اجرای زنده SQL Server هنوز لازم است |
| [handoffs/ISSUE-397-s3-0i-tenant-company-user-identity-matrix.md](handoffs/ISSUE-397-s3-0i-tenant-company-user-identity-matrix.md) | تکمیل ماتریس Tenant/Company/User پس از D-118؛ تفکیک هویت Tenant-scoped، عضویت Company-scoped، کلیدهای مرکب و وضعیت legacy؛ فقط طراحی و ممیزی Read-only |
| [handoffs/ISSUE-397-s3-0-gap-closure-g3-g6-owner-package-2026-11-24.md](handoffs/ISSUE-397-s3-0-gap-closure-g3-g6-owner-package-2026-11-24.md) | بستن شکاف‌های S3-0 (2026-11-24): G3 Verified، طبقه‌بندی G6/SP، بسته تصمیم مالک و گروه‌بندی کارهای بدون Schema |
| [TRADE_STATUS_MATRIX.md](TRADE_STATUS_MATRIX.md) | ماتریس وضعیت واقعی چهارلایهٔ Trade (طراحی، Domain، Persistence/API، UI/تست) با شاهد کد در `main@9809baf`، ثبت تناقض‌های مأموریت 2026-11-29 با مخزن (C-1..C-13) و یافته‌های جداسازی؛ فقط مستندات (2026-11-29) |
| [TRADE_S3_EXECUTION_DESIGN.md](TRADE_S3_EXECUTION_DESIGN.md) | طراحی اجرایی `Proposed` هستهٔ S3 (پروفایل، پرونده، Proforma و Revision، برنامهٔ پرداخت، تأیید دوم، ثبت‌سفارش، مجوزها، مدارک، تاریخچه) با قرارداد API، مجوز، Isolation، تست و طراحی UI؛ مجوز پیاده‌سازی نیست (2026-11-29) |
| [TRADE_TENANT_COMPANY_MIGRATION_PLAN.md](TRADE_TENANT_COMPANY_MIGRATION_PLAN.md) | طرح `Proposed` مهاجرت Tenant/Company در Trade روی `main@be4c0b4`: حقایق Core (Tenants، `Companies.TenantId`، فرمان Backfill)، مراحل P0–P4، طرح تست SQL Server (۱۳ سناریو)، وضعیت محیط و پرسش‌های باز مالک؛ بدون مجوز Schema/Migration/Backfill (2026-12-03) |
| [TRADE_S3_START_GATES.md](TRADE_S3_START_GATES.md) | ماتریس G0/G4/G5/G6، تحلیل هر مورد G4، حداقل زیرمجموعهٔ لازم برای شروع S3-1/S3-2، مانع هر قابلیت و تصمیم‌های نیازمند مالک؛ فقط تحلیل (2026-12-03) |
| [TRADE_STATUS_MATRIX_2026-12-03.md](TRADE_STATUS_MATRIX_2026-12-03.md) | اصلاح تاریخ‌دار خانه‌های کهنهٔ ماتریس وضعیت Trade روی `main@8fa9cec` (Entitlement، Core Tenant، Backfill، دو-Context)؛ فایل اصلی دست‌نخورده (2026-12-03) |
| [handoffs/ISSUE-UNNUMBERED-trade-proforma-validity-extension-event.md](handoffs/ISSUE-UNNUMBERED-trade-proforma-validity-extension-event.md) | رویداد Domain خالص تمدید تاریخ اعتبار Proforma با Scope صریح Tenant/Company (D-116)؛ بدون Schema/EF/API |
| [handoffs/ISSUE-UNNUMBERED-trade-business-profile-api-ui-2026-12-04.md](handoffs/ISSUE-UNNUMBERED-trade-business-profile-api-ui-2026-12-04.md) | مرحله اول مأموریت مالک: API و UI پروفایل فعالیت (S3-1) با مسیر شرکت‌محور N-5a، فرم مجوز جدید و تست‌ها |
| [handoffs/ISSUE-UNNUMBERED-trade-implementation-baseline-2026-12-04.md](handoffs/ISSUE-UNNUMBERED-trade-implementation-baseline-2026-12-04.md) | مرحله صفر مأموریت چندمرحله‌ای مالک: ماتریس وضعیت پس از #884، نقشهٔ وابستگی مراحل و ترتیب PRها (فقط مستندات) |
| [handoffs/ISSUE-UNNUMBERED-trade-import-case-api-ui-2026-12-05.md](handoffs/ISSUE-UNNUMBERED-trade-import-case-api-ui-2026-12-05.md) | مرحله دوم مأموریت مالک: API و UI پروندهٔ واردات (S3-2) با هفت Use Case روی Storeهای #884، مجوزهای موجود، تست‌های SQL Server و سه صفحهٔ فارسی RTL |
| [USER_ACCESS_MANAGEMENT.md](USER_ACCESS_MANAGEMENT.md) | طراحی و نقشه اجرایی مدیریت کاربران، سمت‌ها، گروه‌های دسترسی، مجوزهای جزئی، عضویت داخلی/بین‌شرکتی (D-078) و سوابق امنیتی (Issue #444) |
| [SUBSYSTEM_CATALOG.md](SUBSYSTEM_CATALOG.md) | کاتالوگ رسمی زیرسیستم‌های واقعی مخزن با شواهد کد، وضعیت، منو، کدهای مجوز و پیوند entitlement؛ مدل زیرسیستم/منو/فرم/عملیات در D-075 (Stage 2-A، Issue #444) |
| [MENU_FORM_CATALOG.md](MENU_FORM_CATALOG.md) | کاتالوگ درخت منو و همهٔ Routeهای واقعی با Parent/گیت/ترتیب؛ گارد ماشینی سازگاری منو↔روتر (Stage 2-B، Issue #444) |
| [PERMISSION_CATALOG.md](PERMISSION_CATALOG.md) | نگاشت کاربرد هر ۷۳ کد `PermissionDefinitions` به endpoint/فرم، تاکسونومی افعال عملیات، سطح hint کلاینت و قواعد نگهداری کاتالوگ (Stage 2-C، Issue #444) |
| [api/USER_ACCESS_MANAGEMENT_API.md](api/USER_ACCESS_MANAGEMENT_API.md) | قرارداد واقعی API مدیریت کاربران/دسترسی/نشست‌ها برای مصرف Frontend — استخراج‌شده از کد (Issue #444؛ به‌روزرسانی 2026-11-05) |
| [api/VENDOR_COMMAND_APPLY_API.md](api/VENDOR_COMMAND_APPLY_API.md) | قرارداد API تحویل فرمان عملیاتی Vendor سمت مشتری: معنای 200، `applied`/`replayed`، وضعیت `Validated` و کدهای خطا (D-134) |
| [api/VENDOR_OPERATIONAL_COMMANDS_API.md](api/VENDOR_OPERATIONAL_COMMANDS_API.md) | قرارداد API فاز ۱ صدور، مدیریت، خروجی آفلاین و چرخهٔ عمر فرمان‌های عملیاتی در سامانهٔ فروشنده (D-131 / D-134) |
| [handoffs/ISSUE-UNNUMBERED-vendor-operational-commands-phase1-2026-12-04.md](handoffs/ISSUE-UNNUMBERED-vendor-operational-commands-phase1-2026-12-04.md) | Handoff پیاده‌سازی فاز ۱ صدور و مدیریت فرمان‌های عملیاتی در Vendor (Backend، Migration، Signing Boundary، UI فارسی RTL و تست‌ها) |
| [VENDOR_UI_NAVIGATION.md](VENDOR_UI_NAVIGATION.md) | قرارداد واقعی Route، گیت مجوز، هفت گروه سایدبار، ماتریس مجوز صفحه‌به‌صفحه، مدیریت مشتری با یک اپراتور مجاز و چرخهٔ عمر Wizard پنل فروشنده (Hash-based Routing، Deep Link، 404/403، مجوز غایب = بسته، حفظ draft فقط در hop مجاز) پس از اصلاح ۲۰۲۶-۱۲-۱۷ |
| [handoffs/ISSUE-UNNUMBERED-vendor-navigation-routing-2026-12-16.md](handoffs/ISSUE-UNNUMBERED-vendor-navigation-routing-2026-12-16.md) | Handoff اصلاح ناوبری و Routing پنل Vendor: علت ریشه‌ای ماندن Wizard روی صفحهٔ دیگر، شواهد تست واقعی و تحلیل کد (بدون اجرای .NET) برای بخش‌های Signing/Installation/Trade |
| [handoffs/ISSUE-1057-businesslists-pending-save-guard.md](handoffs/ISSUE-1057-businesslists-pending-save-guard.md) | اصلاح Vendor-only خروج از پنل زیرسیستم‌های لایسنس هنگام ذخیرهٔ درحال انجام؛ گارد دکمهٔ بازگشت و تست regression |
| [docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md](VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md) | ماتریس تنظیمات واقعی و پیش‌فرض‌های چرخهٔ فرمان‌های عملیاتی (Issue #982) — مستخرج از منبع، fail-closed، ترتیب فعال‌سازی امن |
| [docs/VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md](VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md) | Runbook استیجینگ و فعال‌سازی کنترل‌شدهٔ قفل/بازگشایی (Key Ceremony، Trust، مسیر آنلاین/آفلاین، Recovery/Rollback، Restart/Expiry/Replay، Audit، آمادگی Production) |
| [handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md](handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md) | Handoff نهایی Issue #982: Gap Assessment، نگاشت ۳۰ سناریو به تست‌های موجود، وضعیت مهاجرت، و گزارش سه‌گانه Code Complete / Staging Verified / Production Ready |
| [handoffs/UNNUMBERED-vendor-license-configuration-phase1.md](handoffs/UNNUMBERED-vendor-license-configuration-phase1.md) | Handoff فاز ۱ پیکربندی محصول و لایسنس: شماره خودکار/Idempotency، کاتالوگ محصول، سقف پلن با دلیل و Audit، ۶ زیرسیستم با دروازه Trade (D-094)، فرم مرحله ۳ ویزارد و تست‌ها |
| [handoffs/USER-ACCESS-FRONTEND-HANDOFF.md](handoffs/USER-ACCESS-FRONTEND-HANDOFF.md) | نقشهٔ مصرف Frontend برای کاربران/دسترسی/نشست‌ها: نگاشت صفحه‌ها به API، خطاها، قابلیت‌های ناموجود و وضعیت PRهای Wave-1 (2026-11-05) |
| [`FRONTEND_API_CONTRACT_NEEDS.md`](FRONTEND_API_CONTRACT_NEEDS.md) | قراردادهای API پیشنهادی مورد نیاز UI مدیریت دسترسی (عضویت، `/me/permissions`، گزارش امنیتی، نشست‌ها، S2) برای Backend (Issue #444) |
| [ORGANIZATIONAL_STRUCTURE_DATA_MODEL.md](ORGANIZATIONAL_STRUCTURE_DATA_MODEL.md) | مرجع S2: طراحی پیاده‌سازی‌شده گزینه B (HR-ready) با D-072 (Accepted) — Entityها، Migration `20261104200301`، کاتالوگ `hr.*` و قرارداد API `/org/*`؛ Backend پیاده و UI در ادامه فاز ۴ |
| [`PROJECT_STATUS.md`](PROJECT_STATUS.md) | وضعیت تأییدشده فعلی |
| [`ROADMAP.md`](ROADMAP.md) | برنامه راه |
| [`ARCHITECTURE.md`](ARCHITECTURE.md) | معماری و جهت وابستگی |
| [`AI_INTEGRATION_ENGINE.md`](AI_INTEGRATION_ENGINE.md) | معماری و پیاده‌سازی فاز ۱ هسته مستقل AI، قرارداد Provider/Host/Tool/API/Form و مرزهای امنیتی (Issue #1084) |
| [AI_ASSISTANT_ARCHITECTURE.md](AI_ASSISTANT_ARCHITECTURE.md) | سند مادر تجربهٔ دستیار هوشمند سراسری و زمینه‌مند، متن/صوت، فرم، عملیات مجاز، گزارش و تحلیل، حسابداری، مغایرت‌گیری، هشدار و موتور اتصال‌پذیر (D-200..D-207) |
| [AI_ASSISTANT_CORE_DESIGN.md](AI_ASSISTANT_CORE_DESIGN.md) | جزئیات فنی Orchestrator، Context Pack، Domain Intelligence، Provider Adapter، Tool Catalog، RAG، Few-Shot، Semantic Model و Form Patch |
| [AI_ASSISTANT_IMPLEMENTATION_ROADMAP.md](AI_ASSISTANT_IMPLEMENTATION_ROADMAP.md) | نقشهٔ فازبندی Universal AI Core و Host Connector، وابستگی‌ها، معیارهای خروج و گیت‌های امنیتی (Proposed) |
| [handoffs/ISSUE-1083-universal-ai-implementation-roadmap.md](handoffs/ISSUE-1083-universal-ai-implementation-roadmap.md) | تحویل Roadmap و معیارهای پذیرش معماری دستیار هوشمند (#1083) |
| [handoffs/ISSUE-1089-ai-assistant-architecture.md](handoffs/ISSUE-1089-ai-assistant-architecture.md) | تحویل جزئیات فنی هسته و تصمیم‌های D-200 تا D-207؛ تجمیع‌شده در PR #1081 |
| [`WORK_CONTEXT_SELECTOR_UI.md`](WORK_CONTEXT_SELECTOR_UI.md) | طراحی بصری و رفتار صفحه انتخاب شرکت و دوره مالی (لوگو، فونت، مرور محصولات، اندازه‌گیری)؛ قرارداد تغییر مرکزی شرکت/دوره حین نشست و ۱۲ سناریوی پذیرش (D-076، Proposed) |
| [`DECISIONS.md`](DECISIONS.md) | ADRها D-001..D-121 در DECISIONS.md (D-119..D-121 Accepted، 2026-11-23: Party/Product در Trade Company-owned، Rename فیزیکی `TenantId→CompanyId` + `TenantId` واقعی، ترتیب Core سپس Trade؛ D-090 از Proposed به Accepted رفت؛ پیاده‌سازی همه NotImplemented؛ D-117 Accepted، 2026-11-23: مالکیت داده‌های پایه و Snapshot اطلاعات پایه، پرونده‌های بلندمدت Company-level، OriginFiscalPeriodId تاریخی و تغییرناپذیر، ادامه پرونده‌های Open، مشارکت پرونده در سال جدید، شماره‌گذاری و افتتاحیه؛ مدل فیزیکی و Migration همچنان NotImplemented؛ D-118 Accepted، 2026-11-23: هویت کاربران مشتری Tenant-scoped و Username یکتا در محدوده Tenant؛ پیاده‌سازی NotImplemented؛ D-114 و D-115 Accepted، 2026-11-20: مالکیت FiscalPeriod در محدوده Company و مسیریابی سمت سرور دیتابیس با مهاجرت کنترل‌شده؛ هر دو پیاده‌سازی NotImplemented؛ D-110..D-113 Accepted، 2026-11-20: Bootstrap مدیر اولیه؛ توپولوژی دیتابیس و routing؛ Endpoint اختصاصی بدون الزام دامنه؛ چرخه انتخاب/تغییر پروفایل استقرار؛ D-109 Accepted و Implemented/Verified پس از PR #724؛ D-108 Accepted و Implemented/CI-Verified پس از PR #722: پرداخت مستقل از صدور و گزارش مطالبات؛ D-107 Accepted: امضای SoftwareProtected مرکزی Vendor؛ D-106 Proposed؛ D-103 Accepted، 2026-11-17: Tenant در مرز CustomerAccount/فضای کاری؛ چند Company مستقل در یک Tenant؛ دامنه فقط lookup key برای Tenant + Company/CorporateGroup context؛ Cloud provisioning/registry و Dedicated installation config؛ Import و Backfill ایمن؛ پیاده‌سازی NotImplemented) (D-097..D-102 تصمیم‌های مالک در مأموریت S1-0، 2026-11-16: پشتیبانی/Update مستقل، انقضای Cloud، فعال‌سازی مجدد سخت‌افزاری، سقف نشست هم‌زمان، Update با تأیید مدیر مشتری، اطلاعیه و CRM سبک؛ D-087 `Accepted` 2026-11-14: Tenant مستقل از Company؛ پشتیبانی از دیتابیس مشترک و اختصاصی با مدل منطقی واحد؛ پیاده‌سازی و گذار Schema `NotImplemented`)؛ D-086 `Accepted` 2026-11-14: قواعد قابل تنظیم S3؛ D-085 `Proposed`+`NeedsApproval` 2026-11-13: گسترش D-084 به نوشتن Product) (D-084 `Accepted` 2026-11-13: نوشتن Party مستقل از دورهٔ مالی و الزام مجوز مشاهده) (D-080: P-1 گزینهٔ الف، P-2 و P-3 `Accepted`؛ فقط P-4 و P-5 `Proposed`+`NeedsApproval`؛ D-081 و D-082 `Accepted` 2026-11-13؛ D-083 `Proposed`+`NeedsApproval`)؛ D-076: قرارداد رسمی UI، چرخهٔ عمر تب‌های Workspace (Clean/Dirty/Saving/Error) و تغییر مرکزی شرکت/دورهٔ مالی (Proposed؛ NeedsApproval)؛ D-075: کاتالوگ زیرسیستم و مدل زیرسیستم/منو/فرم/عملیات (Proposed؛ Stage 2-A)؛ D-064: تفکیک مدیر سراسری نصب از مجوزهای عملیاتی شرکتی (Accepted؛ Issue #444)؛ D-065: معماری مصوب دسترسی چندشرکتی، دامنه و grant سال/دوره (Accepted؛ Issue #444)؛ D-059: entitlement مستقل Company/Module/Feature/Seat، add-on با amendment، bootstrap مدیر Offline و sync دوحالته؛ D-055 و D-056 جداگانه در اسناد اختصاصی Issue #236 (D-055: معماری PKCS#11؛ D-056: PKCS#11/SoftHSM برای Development/Staging؛ الزام HSM در Production فقط برای امضای License و Provisioning/Amendment مرکزی Vendor با D-107 superseded شده؛ امضای Vendor offline-revocation snapshot همچنان مشمول HSM واقعی Production طبق D-055 است؛ D-057: TPM 2.0 NV Extend hash-chain برای anti-rollback وضعیت ابطال آفلاین مشتری (Issue #364)؛ D-058: فعال‌سازی پایدار، هویت نصب ویندوز و کنترل server-side ابری (Issue #384)؛ مرز مشتری و برچسب‌های رابطه: D-037..D-040؛ مرز سامانه مرکزی، فعال‌سازی، هویت فروشنده و گذار: D-041..D-044؛ قرارداد لایسنس: D-045؛ امنیت و عملیات فروشنده: D-046؛ معماری اجرایی Vendor: D-047 (معماری Accepted؛ الزام امضای Production فقط برای License و Provisioning/Amendment مرکزی Vendor با D-107 superseded؛ امضای Vendor offline-revocation snapshot همچنان HSM واقعی Production طبق D-055 لازم دارد؛ پیاده‌سازی مرحله‌ای)؛ shadcn/ui: D-048؛ کتابخانه‌های جدول/نمودار/تاریخ، آفلاین‌بودن دارایی‌ها و قواعد طراحی/سرعت: D-049؛ استفادهٔ مشروط از بخش‌های رایگان KendoReact: D-050 |
| [`VENDOR_DEPLOYMENT_ARCHITECTURE.md`](VENDOR_DEPLOYMENT_ARCHITECTURE.md) | معماری Bootstrap مدیر اولیه، پروفایل‌های Shared/Dedicated، جدول توپولوژی‌های دیتابیس D-111 و روال انتقال/تغییر توپولوژی و Endpoint بدون الزام دامنه (D-110..D-113؛ قرارداد عملیاتی Routing/Migration در D-115 ثبت شده است و این سند فقط به آن ارجاع می‌دهد؛ تصمیم Accepted، پیاده‌سازی NotImplemented) |
| [`VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`](VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md) | نقشهٔ آمادگی استقرار محلی (Visual Studio 2026) و Windows Server برای Vendor با چهار سناریوی Endpoint، قرارداد تنظیمات `FARANO_VENDOR_`، Native Windows Service hosting در #787 و فرم setup اتصال DB توسعه‌ای در #797/#800؛ Issue #768؛ نصب و اجرای عملیاتی هنوز اثبات نشده است |
| [`VENDOR_PUBLISH_ARTIFACT.md`](VENDOR_PUBLISH_ARTIFACT.md) | بستهٔ انتشار مستقل Vendor (Windows `win-x64`): محتوای مجاز/ممنوع، ساخت، گارد مستقل Allow-list/`deps.json`/Secret، شواهد Inventory، نصب/ارتقا/Rollback و محدودیت‌ها (Issue #768 فاز ۴) |
| [`handoffs/ISSUE-768-vendor-stage0-audit-stage2-database-auto-upgrade.md`](handoffs/ISSUE-768-vendor-stage0-audit-stage2-database-auto-upgrade.md) | ممیزی مرحله صفر #768 (وضعیت واقعی `main`، PRها، Migrationهای Vendor/Customer، Windows Service/Publish/DB Upgrade/Provisioning) و فرود مرحله دوم D-136 با بستن شکاف گارد انتشار Vendor (۲۰۲۶-۱۲-۰۵) |
| [`handoffs/ISSUE-768-vendor-phase4-windows-publish-manifest.md`](handoffs/ISSUE-768-vendor-phase4-windows-publish-manifest.md) | handoff فاز ۴ #768: Policy و گارد مستقل انتشار Vendor، Job ویندوزی CI، ۴۸ آزمون واقعی گارد و موارد Pending Operational Verification |
| [`handoffs/ISSUE-768-vendor-phase2-5-readiness-plan.md`](handoffs/ISSUE-768-vendor-phase2-5-readiness-plan.md) | تحلیل آمادگی فازهای ۲..۵ #768: وضعیت واقعی PRها، شکاف‌های اثبات‌شده در کد، تحلیل وابستگی Cloud/Database Auto Upgrade، ماتریس استقلال و معیار پذیرش هر فاز |
| [`handoffs/ISSUE-768-vendor-phase1-local-stabilization.md`](handoffs/ISSUE-768-vendor-phase1-local-stabilization.md) | فاز ۱ Issue #768: تثبیت اجرای محلی Vendor با `UserSecretsId`، تشخیص fail-fast اقدام‌پذیر Development بدون اتصال دیتابیس، سه تست ایستا و راهنمای اجرای از صفر |
| [`handoffs/ISSUE-814-vendor-local-first-run.md`](handoffs/ISSUE-814-vendor-local-first-run.md) | تکمیل تجربه اجرای محلی Vendor، launch profile، فرم setup دیتابیس و راهنمای ساخت اولین مدیر با bootstrap امن (Issue #814؛ CI/اجرای عملیاتی در انتظار) |
| [`superpowers/specs/2026-11-26-vendor-development-database-setup-design.md`](superpowers/specs/2026-11-26-vendor-development-database-setup-design.md) | تصمیم طراحی فرم اتصال دیتابیس Vendor فقط در Development، حفاظت local-only و ذخیره per-user در Windows Credential Manager (Issue #797) |
| [`superpowers/specs/2026-11-27-vendor-db-provisioning-ownership-design.md`](superpowers/specs/2026-11-27-vendor-db-provisioning-ownership-design.md) | طراحی مالکیت دیتابیس Vendor (نشانهٔ مالکیت سه‌حالته، رکورد قصد راه‌اندازی و Recovery کنترل‌شدهٔ پنجرهٔ شکست) و Allow-list مقصد SQL (Issue #802؛ D-122 Proposed) |
| [`handoffs/ISSUE-802-vendor-db-ownership-safety.md`](handoffs/ISSUE-802-vendor-db-ownership-safety.md) | handoff PR-1 از مجموعهٔ راه‌اندازی خودکار دیتابیس Vendor: primitives مالکیت/مقصد/Recovery و نتایج واقعی Build/Test (Issue #802) |
| [`handoffs/ISSUE-802-vendor-db-provisioning-migrations.md`](handoffs/ISSUE-802-vendor-db-provisioning-migrations.md) | handoff PR-2 از مجموعهٔ راه‌اندازی خودکار دیتابیس Vendor: pipeline هفت‌مرحله‌ای، اجرای Migrationهای موجود، حفظ گذرواژهٔ Login موجود و Recovery کنترل‌شده (Issue #802) |
| [`handoffs/ISSUE-802-vendor-runtime-identity.md`](handoffs/ISSUE-802-vendor-runtime-identity.md) | handoff PR-3 از مجموعهٔ راه‌اندازی خودکار دیتابیس Vendor: ممیزی کامل هویت Runtime، رد mapping بین-دیتابیسی و ذخیرهٔ فقط اتصال Runtime (Issue #802) |
| [`handoffs/ISSUE-802-vendor-setup-endpoint-security.md`](handoffs/ISSUE-802-vendor-setup-endpoint-security.md) | handoff PR-4 از مجموعهٔ راه‌اندازی خودکار دیتابیس Vendor: Endpointهای inspect/provision، Bootstrap یک‌بارمصرف و Challenge اپراتور کنسولی (Issue #802) |
| [`handoffs/ISSUE-802-rtl-ui-and-docs.md`](handoffs/ISSUE-802-rtl-ui-and-docs.md) | handoff PR-5 از مجموعهٔ راه‌اندازی خودکار دیتابیس Vendor: رابط فارسی RTL جریان کامل راه‌اندازی (بازرسی، هفت مرحله، هویت Runtime) و مستندات نهایی (Issue #802) |
| [`handoffs/ISSUE-802-provisioning-outcome-http-status.md`](handoffs/ISSUE-802-provisioning-outcome-http-status.md) | قرارداد HTTP شکست Provisioning: پاسخ غیر 2xx، عدم افشای Runtime credentials در شکست و Regression matrix (Issue #802) |
| [`handoffs/ISSUE-809-vendor-setup-test-race.md`](handoffs/ISSUE-809-vendor-setup-test-race.md) | رفع race پاسخ دیررس آزمون اتصال با شروع Provisioning و جلوگیری از هم‌زمانی Save/Delete/Provisioning روی Credential Manager (Issue #809، PR #810) |
| [`handoffs/ISSUE-393-amendment-delivery-ack.md`](handoffs/ISSUE-393-amendment-delivery-ack.md) | رهگیری تحویل و ACK امضاشدهٔ Amendment طبق تصمیم S-B مالک: Migration additive، مهر IssuedSequence، سرویس تحویل با nonce اختصاصی و Endpoint M2M ACK با validator/trust store موجود (Issue #393) |

| [`handoffs/ISSUE-797-vendor-development-database-setup.md`](handoffs/ISSUE-797-vendor-development-database-setup.md) | handoff پیاده‌سازی فرم اتصال Vendor در Development و وضعیت بررسی CI (Issue #797) |
| [`LOCALHOST_WINDOWS_TEST_GUIDE.md`](LOCALHOST_WINDOWS_TEST_GUIDE.md) | راهنمای فارسی PowerShell برای تست محلی Vendor/Customer و Runtime Licensing؛ اجرای واقعی روی ماتریس Windows هنوز نیازمند تأیید مالک است |
| [`CORPORATE_GROUPS.md`](CORPORATE_GROUPS.md) | گروه شرکتی، گزارش تجمیعی/تلفیقی، مجوزها و نقشه راه (D-033..D-035) |
| [`CORPORATE_GROUPS_DATA_MODEL.md`](CORPORATE_GROUPS_DATA_MODEL.md) | جداول، کلیدها و راهبرد Migration گروه شرکتی |
| [`PRODUCT_REQUIREMENTS.md`](PRODUCT_REQUIREMENTS.md) | نیازمندی‌های محصول |
| [`REQUIREMENTS_TRACEABILITY.md`](REQUIREMENTS_TRACEABILITY.md) | ردیابی نیازمندی ← کد/تست |
| [`LICENSING.md`](LICENSING.md) | معماری و وضعیت لایسنس و فعال‌سازی |
| [`LICENSING_IMPLEMENTATION_PLAN.md`](LICENSING_IMPLEMENTATION_PLAN.md) | مرجع اجرایی D-059/D-060 و ترتیب Issues #389–#396 |
| [`handoffs/ISSUE-384-customer-license-import.md`](handoffs/ISSUE-384-customer-license-import.md) | وضعیت واقعی نصب هویت، persistence و import لایسنس مشتری پس از ادغام PRهای #386–#388 و کارهای runtime باقیمانده |
| [`handoffs/ISSUE-228-vendor-provisioning-state.md`](handoffs/ISSUE-228-vendor-provisioning-state.md) | وضعیت Vendor provisioning، binding لایسنس و شکاف CompanyReference در payload v2 |
| [`handoffs/ISSUE-393-vendor-addon-payload-builder.md`](handoffs/ISSUE-393-vendor-addon-payload-builder.md) | تحویل Vendor-only برای candidate افزایش ظرفیت شرکت/ماژول/Feature و تمدید مستقل support/update؛ بدون persistence، approval یا Customer-side changes (Issue #393) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-to-customer-first-license-cycle-handoff.md`](handoffs/ISSUE-UNNUMBERED-vendor-to-customer-first-license-cycle-handoff.md) | handoff به تیم Customer برای چرخهٔ اول لایسنس: قرارداد تحویل پاکت (PR #781 ادغام‌شده)، وضعیت واقعی Customer-side و شکاف‌ها، معیار پذیرش شش‌بندی (2026-11-23) |
| [`runbooks/FIRST-STAGING-LICENSE-CYCLE-EVIDENCE.md`](runbooks/FIRST-STAGING-LICENSE-CYCLE-EVIDENCE.md) | برگهٔ ثبت شواهد اجرای واقعی چرخهٔ اول Staging؛ توپولوژی موقت یک میزبان/دو سرویس/دو دیتابیس و تفکیک آن از آزمون دو میزبان |
| [`handoffs/ISSUE-UNNUMBERED-vendor-staging-readiness-evidence.md`](handoffs/ISSUE-UNNUMBERED-vendor-staging-readiness-evidence.md) | handoff اصلاح چک‌لیست G2، هم‌راستاسازی Runbook و برگهٔ شواهد چرخهٔ اول Staging (2026-11-23) |
| [`handoffs/ISSUE-401-trade-entitlement-handoff.md`](handoffs/ISSUE-401-trade-entitlement-handoff.md) | handoff به مسئول Trade: قرارداد entitlement شرکت‌محور `TRADE_IMPORT`، resolve CompanyReference، وضعیت واقعی زنجیره و تست‌های Company A/B؛ `DenyAllTradeModuleEntitlement` حفظ می‌شود (Issue #401) |
| [`handoffs/ISSUE-391-runtime-entitlement-enforcement.md`](handoffs/ISSUE-391-runtime-entitlement-enforcement.md) | وضعیت لایه تصمیم Entitlement، پل payload معتبر و blocker نگاشت CompanyReference در Issue #391 |
| [`handoffs/ISSUE-UNNUMBERED-vendor-stage1-entitlement-consumers-2026-11-22.md`](handoffs/ISSUE-UNNUMBERED-vendor-stage1-entitlement-consumers-2026-11-22.md) | مرحله ۱ Entitlement: اتصال `EntitlementPolicyEngine` به provisioning و amendment با Gate سیاستی ضد-لغو و گارد معماری؛ PR باز، در انتظار CI و بررسی مالک |
| [`LICENSING_DATA_MODEL.md`](LICENSING_DATA_MODEL.md) | ERD واقعی و پیشنهادی |
| [`LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md`](LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md) | طراحی `Proposed` License Subject، دورهٔ مستقل ماژول و سیاست Dedicated/Cloud (D-137): مغایرت‌های G1..G10 با شاهد کد، Payload v3 افزایشی، طرح Schema، ترتیب Rollout و OD-30..33 |
| [`ACCOUNTING_SCOPE_AUDIT.md`](ACCOUNTING_SCOPE_AUDIT.md) | ممیزی S3-0 وابستگی مالکیت/مجوز به `CompanyId` و برنامهٔ PR برای `AccountingScope` و مشتری حقیقی بدون Company صوری (D-141، `Proposed`) |
| [`CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md`](CUSTOMER_ACTIVATION_BOOTSTRAP_DESIGN.md) | طرح فعال‌سازی نخست بدون اپراتور در Customer با Runtime Gate روشن: موانع واقعی، مدل تهدید، گزینه‌ها، تقسیم PR و تصمیم‌های مالک (D-142، `Proposed`) |
| [`ACCOUNTING_SCOPE_MIGRATION_PLAN.md`](ACCOUNTING_SCOPE_MIGRATION_PLAN.md) | طرح کامل Migrationهای M1/M2 برای `AccountingScope` (Schema واقعی، DDL، Backfill، Rollback، ماتریس اثر، تقسیم PR)؛ فقط طراحی، `NeedsApproval`، بدون Migration اجراشده |
| [`LICENSING_WORKFLOWS.md`](LICENSING_WORKFLOWS.md) | گردش‌کارها |
| [`LICENSING_THREAT_MODEL.md`](LICENSING_THREAT_MODEL.md) | تهدیدها |
| [`DATABASE.md`](DATABASE.md), [`database-migrations.md`](database-migrations.md) | دیتابیس و Migration |
| [`FILE_STORAGE.md`](FILE_STORAGE.md) | ذخیرهٔ فایل‌ها روی هارد سرور: تنظیم پوشه، انتقال فایل‌های قدیمی، پشتیبان، بازیابی و بازگشت (D-177) |
| [`DATABASE_SETUP.md`](DATABASE_SETUP.md) | راه‌اندازی اولیه دیتابیس، محل و رمزنگاری تنظیمات اتصال، مهاجرت TarazAva ← Farano، فرمان `--settings` (D-036) |
| [`SECURITY.md`](SECURITY.md) | امنیت؛ شامل الزامات تغییر زمینه و جداسازی چندشرکتی (D-076، Proposed) |
| [`ERROR_HANDLING.md`](ERROR_HANDLING.md) |
| [`VENDOR_ERROR_HANDLING.md`](VENDOR_ERROR_HANDLING.md) | قرارداد خطای پایدار Vendor (فاز ۴): کاتالوگ کدها، نگاشت ساختاریافته، قرارداد پاسخ RFC 9457 با فیلدهای پایدار و correlationId، سیاست جداسازی Runtime/Setup/Migration، رفتار Frontend (۵xx curated، ۴xx page map) و تست‌های واحد |
 آرکیتکچر مدیریت خطای مشتری (Phase 1 + 2 + 3): قرارداد پاسخ Problem/JSON پایدار، کاتالوگ کدها، طبقه‌بندی ساختاری (TLS/Timeout/Network)، سیاست لاگ و حریم خصوصی، راهنمای افزودن خطا، و قرارداد فرانت‌اند واحد برای صفحات مشتری |
| [`VENDOR_BOOTSTRAP.md`](VENDOR_BOOTSTRAP.md) | راهنمای عملیاتی command-mode برای راه‌اندازی اولین مدیر Vendor، TOTP و بازیابی pending |
| [`runbooks/vendor-audit-checkpoint-recovery.md`](runbooks/vendor-audit-checkpoint-recovery.md) | رویهٔ provider-neutral برای checkpoint مستقل Audit، backup/restore و recovery؛ تا انتخاب مقصد واقعی، Production-ready نیست |
| [`runbooks/ISSUE-236-HSM-TPM-KEY-OPERATIONS.md`](runbooks/ISSUE-236-HSM-TPM-KEY-OPERATIONS.md) | Key Ceremony و عملیات HSM؛ الزام HSM برای امضای License و Provisioning/Amendment مرکزی Vendor با D-107 superseded است؛ امضای Vendor offline-revocation snapshot همچنان HSM واقعی Production طبق D-055 لازم دارد؛ آزمون TPM سخت‌افزاری Customer ACK طبق D-055 و TPM anti-rollback مشتری طبق D-057 جداگانه باقی می‌مانند |
| [`runbooks/ISSUE-236-CNG-KEY-CEREMONY-ROTATION.md`](runbooks/ISSUE-236-CNG-KEY-CEREMONY-ROTATION.md) | Runbook عملیاتی Key Ceremony و Rotation مسیر SoftwareProtected: ساخت دو کلید مجاز CNG P-256 غیرقابل‌Export با MachineKey، ACL هویت سرویس، استخراج SPKI با فرمان فقط‌خواندنی export-public، ثبت Trust Store، چک‌لیست پذیرش (Not Verified تا اجرا روی میزبان Windows هدف)، rotation با overlap و بازیابی رخداد fail-closed (D-107؛ Issue #236) |
| [`runbooks/FIRST-STAGING-LICENSE-CYCLE.md`](runbooks/FIRST-STAGING-LICENSE-CYCLE.md) | Runbook چرخهٔ اول لایسنس Staging: آماده‌سازی Vendor/Customer مستقل، کلید CNG (ارجاع به Runbook #236)، لایسنس شرکت‌محور TRADE_IMPORT، صادرات پاکت (PR #781 در main)، import و Runtime Gate فقط-Staging با تأیید مالک، Restart، ماتریس منفی و الگوی شواهد؛ تا اجرای واقعی همهٔ گام‌ها Not Run |
| [`TESTING.md`](TESTING.md) | تست |
| [`DEPLOYMENT.md`](DEPLOYMENT.md), [`DEVELOPMENT.md`](DEVELOPMENT.md) | استقرار و توسعه |
| [`CODING_STANDARDS.md`](CODING_STANDARDS.md) | استانداردها |
| [`UI_COMPONENTS.md`](UI_COMPONENTS.md) | هستهٔ قواعد UI: shadcn/ui، RTL فارسی، دسترس‌پذیری، runtime آفلاین، قانون محلی‌سازی دارایی‌ها و قواعد طراحی/سرعت/ویژوال (D-048، D-049)؛ الزامات رسمی UI-01..UI-15 و قرارداد چرخهٔ عمر تب‌ها (D-076، Proposed) |
| [`ADMIN_UI.md`](ADMIN_UI.md) | وضعیت کد ادغام‌شدهٔ رابط مدیریت سیستم در ClientApp، مسیرها، API client، تست‌ها و شکاف‌های واقعی Backend (Issues #461–#475) |
| [`UI_LIBRARIES.md`](UI_LIBRARIES.md) | مرجع کتابخانه‌ها: جدول/نمودار/تاریخ، استفادهٔ مشروط از KendoReact Free (D-050)، گزارش پیوت و راهنمای مهارت `ui-ux-pro-max`؛ هنگام انتخاب یا افزودن کتابخانه بخوان |
| [`REPOSITORY_AUDIT.md`](REPOSITORY_AUDIT.md) | ممیزی و ناهماهنگی‌ها |
| [`CLOUD_CONCURRENCY_READINESS.md`](CLOUD_CONCURRENCY_READINESS.md) | ممیزی آمادگی بار ابری؛ ظرفیت ۱۰۰ کاربر فعلاً تأیید نشده |
| [`AGENT_COORDINATION.md`](AGENT_COORDINATION.md), [`AGENT_START_PROMPT.md`](AGENT_START_PROMPT.md), [`prompts/`](prompts/), [`../CLAUDE.md`](../CLAUDE.md) | هماهنگی Agentها (شامل بخش «تقسیم کار بین Subagentهای Claude Code» و «Skill، Plugin و کنترل‌های قطعی»؛ تنظیمات Claude Code در [`../.claude/settings.json`](../.claude/settings.json)) |
| [`AGENT_REFERENCE.md`](AGENT_REFERENCE.md) | مرجع تکمیلی Claude Code منتقل‌شده از `CLAUDE.md` (بدون تغییر محتوا، 2026-10-27): جدول تیم Subagent، نحوهٔ فراخوانی، نگاشت گردش‌کار، جدول انتخاب Skill، کنترل‌های قطعی؛ فقط در صورت نیاز بخوان |
| [`prompts/CLOUD_CONCURRENCY_IMPLEMENTATION_PROMPT.md`](prompts/CLOUD_CONCURRENCY_IMPLEMENTATION_PROMPT.md) | پرامپ اجرایی Issue #49 برای آزمون بار و اصلاح مبتنی بر شواهد |
| [`../.claude/skills/faranou-senior-developer/SKILL.md`](../.claude/skills/faranou-senior-developer/SKILL.md) | Skill اصلی توسعه فرانو؛ فناوری، امنیت، تست و کنترل تغییرات |
| [`../.claude/skills/faranou-architecture-review/SKILL.md`](../.claude/skills/faranou-architecture-review/SKILL.md), [`../.claude/skills/faranou-security-multitenancy/SKILL.md`](../.claude/skills/faranou-security-multitenancy/SKILL.md), [`../.claude/skills/faranou-testing-quality/SKILL.md`](../.claude/skills/faranou-testing-quality/SKILL.md) | Skillهای بازبینی معماری، امنیت چندشرکتی و کیفیت/تست |
| [`../.claude/skills/faranou-ui-ux-design/SKILL.md`](../.claude/skills/faranou-ui-ux-design/SKILL.md), [`../.claude/skills/faranou-accounting-domain/SKILL.md`](../.claude/skills/faranou-accounting-domain/SKILL.md) | Skillهای طراحی UI فارسی RTL و دامنه حسابداری |
| [`../.claude/skills/dotnet-patterns/SKILL.md`](../.claude/skills/dotnet-patterns/SKILL.md), [`../.claude/skills/csharp-testing/SKILL.md`](../.claude/skills/csharp-testing/SKILL.md), [`../.claude/skills/api-design/SKILL.md`](../.claude/skills/api-design/SKILL.md) | Skillهای انتخابی ECC برای .NET، تست C# و API |
| [`../.claude/skills/react-patterns/SKILL.md`](../.claude/skills/react-patterns/SKILL.md), [`../.claude/skills/react-testing/SKILL.md`](../.claude/skills/react-testing/SKILL.md), [`../.claude/skills/e2e-testing/SKILL.md`](../.claude/skills/e2e-testing/SKILL.md) | Skillهای React، تست کلاینت و Playwright |
| [`../.claude/skills/change-impact/SKILL.md`](../.claude/skills/change-impact/SKILL.md), [`../.claude/skills/faranou-efcore-migrations/SKILL.md`](../.claude/skills/faranou-efcore-migrations/SKILL.md), [`../.claude/skills/faranou-architecture-decisions/SKILL.md`](../.claude/skills/faranou-architecture-decisions/SKILL.md) | تحلیل اثر تغییرات، Migrationهای EF Core و تصمیمات معماری |
| [`THIRD_PARTY_SKILLS.md`](THIRD_PARTY_SKILLS.md), [`../THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md), [`../third_party/MICROSOFT-TSS-LICENSE.txt`](../third_party/MICROSOFT-TSS-LICENSE.txt), [`../third_party/ECC-LICENSE.txt`](../third_party/ECC-LICENSE.txt), [`../third_party/UI-UX-PRO-MAX-LICENSE.txt`](../third_party/UI-UX-PRO-MAX-LICENSE.txt), [`../.claude/skills/ui-ux-pro-max/SKILL.md`](../.claude/skills/ui-ux-pro-max/SKILL.md) | منشأ، مجوز و قواعد نگهداری Skillها و کتابخانه‌های شخص ثالث |
| [`handoffs/ISSUE-632-vendor-ci-secret-redaction.md`](handoffs/ISSUE-632-vendor-ci-secret-redaction.md) | سخت‌سازی log و credential موقت SQL Server در Vendor CI (Issue #632) |
| [`handoffs/ISSUE-214-vendor-revocation-issuance.md`](handoffs/ISSUE-214-vendor-revocation-issuance.md) | Vendor-side snapshot امضاشده، sequence تراکنشی، maker-checker و export؛ PR #375 پس از Merge با CI تأیید شده است |
| [`handoffs/ISSUE-214-revocation-consumer-contract.md`](handoffs/ISSUE-214-revocation-consumer-contract.md) | مرز مستقل Customer-side revocation consumer/ACK و runtime enforcement؛ خارج از PR محدود به Vendor (#235/#364) |
| [`handoffs/ISSUE-236-provisioning-maker-checker.md`](handoffs/ISSUE-236-provisioning-maker-checker.md) | Vendor provisioning maker-checker، PKCS#11 و D-056 staged signing assurance؛ Production hardware تا provision واقعی fail-closed |
| [`handoffs/ISSUE-107-development-checkpoint-store.md`](handoffs/ISSUE-107-development-checkpoint-store.md) | Development/Test checkpoint file store و regression قفل چندپردازه‌ای Linux/Windows؛ نه Production sink |
| [`handoffs/ISSUE-107-vendor-audit-checkpoints.md`](handoffs/ISSUE-107-vendor-audit-checkpoints.md) | قرارداد و startup guard ممیزی؛ شکاف sink مستقل Production، credential separation و recovery |
| [`handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-13.md`](handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-13.md) | بازبینی SHA/CI جاری، PRهای باز، وضعیت شکاف‌های #107/#214/#228/#235/#236/#393 و موانع انسانی در 2026-11-13 |
| [`handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-15.md`](handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-15.md) | بازبینی main@53dd2، Mergeهای #649/#674، شواهد PR-head CI و تأیید تازهٔ post-merge با Run ID؛ وضعیت CompanyReference، signer، purchased add-ons و audit sink در 2026-11-15 |
| [`handoffs/ISSUE-228-vendor-status-after-pr683.md`](handoffs/ISSUE-228-vendor-status-after-pr683.md) | وضعیت post-merge #679/#680/#682/#683، صدور LicensePayload v2 و آماده‌سازی gated v5، شواهد CI و موانع #228/#392/#235/#393/#236/#107 (2026-11-16) |
| [`handoffs/ISSUE-698-vendor-company-provisioning-ack-errors.md`](handoffs/ISSUE-698-vendor-company-provisioning-ack-errors.md) | پذیرش چهار کد رد ثابت Company-bound از Customer v5 در Vendor؛ تست SQL Server برای state، FailureCode، Audit و retry (Issue #698) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-post-merge-reconcile-2026-11-18.md`](handoffs/ISSUE-UNNUMBERED-vendor-post-merge-reconcile-2026-11-18.md) | بازبینی پس از Merge #699/#700/#701، تأیید Jobهای PR #281/#282/#284 و ثبت موانع فعلی Vendor/Licensing در 2026-11-18 |
| [`handoffs/ISSUE-696-s1-0-vendor-licensing-docs.md`](handoffs/ISSUE-696-s1-0-vendor-licensing-docs.md) | ممیزی و هم‌ترازی مستندات Vendor/Licensing، ثبت ADRهای D-097..D-102 و OD-20..OD-26، نقشه اجرایی S1 و مالکیت حوزه‌های فنی/قواعد انتخاب عامل اجرایی (مأموریت S1-0؛ فقط مستندات) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-tenant-derived-view-correction.md`](handoffs/ISSUE-UNNUMBERED-vendor-tenant-derived-view-correction.md) | اصلاح محدودهٔ V1 D-103: حذف Tenant مستقل (Entity/Migration/API/مجوز/Maker-Checker) و حفظ نمایش مشتق‌شدهٔ فقط-خواندنی `VendorTenantView` از CustomerAccount با تست نگهبان scope؛ بدون تغییر Schema و بدون دوباره‌کاری قابلیت‌های main (2026-11-18) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-s1-a-status-determination.md`](handoffs/ISSUE-UNNUMBERED-vendor-s1-a-status-determination.md) | تعیین تکلیف هفت بند S1-a از سمت Vendor با کد/تست/CI واقعی: allow-list #699، ACK امضاشده/replay، مرز CompanyReference، Gate دوکلیدی بسته، تست دو میزبان، Blockerهای مالک و پیش‌نیازهای S1-e؛ بدون کد جدید (2026-11-18) |
| [`handoffs/ISSUE-228-vendor-lifecycle-readiness.md`](handoffs/ISSUE-228-vendor-lifecycle-readiness.md) | اصلاح نگاشت stateهای واقعی lifecycle Vendor، تفکیک تحویل/ACK و تست‌های رگرسیون readiness (2026-11-21) |
| [`handoffs/ISSUE-228-vendor-metrics-overview.md`](handoffs/ISSUE-228-vendor-metrics-overview.md) | endpoint تجمیعی فقط‌خواندنی داشبورد Vendor، مرز مجوز، عدم ذخیره پاسخ و آزمون SQL Server (2026-12-02) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-stage0-reaudit-2026-11-22.md`](handoffs/ISSUE-UNNUMBERED-vendor-stage0-reaudit-2026-11-22.md) | ممیزی مجدد مرحله ۰ مأموریت تکمیل Vendor روی `main@eba5e336` پس از ادغام PR #743: دروازهٔ Merge، وضعیت GitHub، ADRهای D-110..D-115 و شواهد کد هشت محور مأموریت؛ فقط مستندات (2026-11-22) |
| [`handoffs/ISSUE-768-vendor-deployment-readiness.md`](handoffs/ISSUE-768-vendor-deployment-readiness.md) | وضعیت و گام‌های باقی‌ماندهٔ آماده‌سازی Local/Remote Vendor، تنظیمات Host و DB، CNG و E2E؛ هیچ اجرای عملی روی میزبان کاربر ادعا نشده است (2026-11-23) |
| [`handoffs/ISSUE-768-vendor-windows-service-hosting-2026-11-25.md`](handoffs/ISSUE-768-vendor-windows-service-hosting-2026-11-25.md) | شواهد PR #787 برای Native Windows Service lifetime، اصلاح G2 allow-list، CI پس از Merge و شکاف نصب/ACL/آزمون Staging؛ Operationally Verified نیست (2026-11-25) |
| [`handoffs/ISSUE-768-vendor-local-test-helper.md`](handoffs/ISSUE-768-vendor-local-test-helper.md) | اسکریپت اجرای تست محلی Vendor با محیط هم‌ارز CI، رفتار واقعی --no-build و پاک‌سازی temp حتی در شکست (PR #868) |
| [`handoffs/ISSUE-UNNUMBERED-vendor-publish-guard-g2-2026-11-23.md`](handoffs/ISSUE-UNNUMBERED-vendor-publish-guard-g2-2026-11-23.md) | گارد G2 در D-041: allow-list خروجی واقعی Publish، اسکن فایل‌های مخفی/dotfile و PDB، تست‌های Bash/PowerShell و وضعیت تأیید CI/مالک (2026-11-23) |
| [`handoffs/ISSUE-UNNUMBERED-trade-tenant-company-owner-decisions-2026-11-23.md`](handoffs/ISSUE-UNNUMBERED-trade-tenant-company-owner-decisions-2026-11-23.md) | ثبت تصمیم‌های مالک Q-1..Q-4 (D-090، D-119..D-121)، وضعیت واقعی Core/Trade از سورس، مسیر Context، شکاف‌ها، نقشهٔ PRها و تست‌ها؛ فقط مستندات (2026-11-23) |
| [`handoffs/ISSUE-UNNUMBERED-trade-tenant-company-o1-o4-analysis-2026-11-23.md`](handoffs/ISSUE-UNNUMBERED-trade-tenant-company-o1-o4-analysis-2026-11-23.md) | ادامهٔ #784: وضعیت #780/#784، شواهد O-1 (Unknown برای داده نصب‌ها)، پیشنهاد expand→Backfill→contract بدون Staging، جدول Unique Indexها (O-2)، قرارداد Context (O-3)، سیاست O-4، نقشهٔ اصلاح‌شدهٔ C1..T2؛ همه `Proposed`؛ فقط مستندات |
| [`handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-23.md`](handoffs/ISSUE-UNNUMBERED-vendor-reconcile-2026-11-23.md) | ممیزی و همگام‌سازی وضعیت Vendor پس از Mergeهای 2026-11-23 (D-117، #767، #769، تعیین تکلیف #770/#771) با شواهد CI؛ تفکیک mapping/Apply پیاده‌شده از Bootstrap D-110 و Migration اجرانشده (PR #766) |
| [`handoffs/ISSUE-394-vendor-license-envelope-export.md`](handoffs/ISSUE-394-vendor-license-envelope-export.md) | برش Vendor-side #394: endpoint فقط-خواندنی صادرات پاکت لایسنس امضاشده (دقیقاً JSON ذخیره‌شده) با اعتبارسنجی fail-closed وضعیت/یکپارچگی/Trust/امضا/binding، Audit تراکنشی و چهار تست Integration SQL Server؛ بدون ادعای tracking تحویل/ACK |

| [`handoffs/ISSUE-444-membership-requests-ui.md`](handoffs/ISSUE-444-membership-requests-ui.md) | تحویل UI گردش درخواست عضویت بین‌شرکتی (درخواست‌های من و صف تأیید) و قرارداد API مورد نیاز از Backend (Issue #444) |
| [`handoffs/ISSUE-444-role-members-api.md`](handoffs/ISSUE-444-role-members-api.md) | تحویل Backend فهرست اعضای گروه دسترسی و انتقال اعضا (Issue #444، مورد ۳)؛ UI و RowVersion باقی‌مانده |
| [`handoffs/ISSUE-444-role-members-ui.md`](handoffs/ISSUE-444-role-members-ui.md) | تحویل UI فهرست اعضای گروه دسترسی و انتقال گروهی اعضا روی API ادغام‌شدهٔ #482 (Issue #444) |
| [`handoffs/ISSUE-485-security-audit-report-api.md`](handoffs/ISSUE-485-security-audit-report-api.md) | API گزارش صفحه‌بندی‌شده Audit امنیتی برای مدیر نصب؛ بدون IP و payload جزئیات |
| [`handoffs/ISSUE-507-security-audit-csv-export.md`](handoffs/ISSUE-507-security-audit-csv-export.md) | خروجی CSV محدود گزارش امنیتی با ثبت Audit، محدودیت حجم و جلوگیری از Formula Injection (Issue #507) |
| [`handoffs/ISSUE-515-csv-leading-control-characters.md`](handoffs/ISSUE-515-csv-leading-control-characters.md) | تکمیل خنثی‌سازی Tab/CR/LF در سلول‌های خروجی CSV (Issue #515) |
| [`handoffs/ISSUE-522-sensitive-identity-read-rate-limit.md`](handoffs/ISSUE-522-sensitive-identity-read-rate-limit.md) | اعمال سیاست نرخ حساس روی چهار endpoint خواندن اطلاعات هویتی (Issue #522) |
| [`handoffs/ISSUE-444-company-manager-delegation-ceiling.md`](handoffs/ISSUE-444-company-manager-delegation-ceiling.md) | مدیر شرکت، سقف تفویض مبتنی بر تصاحب، bootstrap امن تأیید عضویت و دفترچه فقط-خواندنی هم‌گروه (D-071، Issue #444 مرحله ۲) |
| [`handoffs/ISSUE-444-access-hardening-mission2.md`](handoffs/ISSUE-444-access-hardening-mission2.md) | راستی‌آزمایی مرحله اول مدیریت دسترسی‌ها (#538/#536/#481، قرارداد #510/#511، ممیزی #537) و تکمیل پوشش تست رفتاری 429 و مجوزدهی HTTP (Issue #444) |
| [`handoffs/ISSUE-511-me-permissions.md`](handoffs/ISSUE-511-me-permissions.md) | API مجوزهای کاربر جاری بر اساس شرکت فعال زمینه کاری همان نشست (Issue #511) |
| [`handoffs/ISSUE-512-security-audit-report-api.md`](handoffs/ISSUE-512-security-audit-report-api.md) | مرتب‌سازی امن، فهرست نوع رویداد، فهرست شرکت‌ها و قرارداد UTC؛ D-070 نگهداری Proposed (Issue #512) |
| [`handoffs/ISSUE-530-membership-search-loading-reset.md`](handoffs/ISSUE-530-membership-search-loading-reset.md) | رفع گیر کردن وضعیت بارگذاری جستجوی مقصد عضویت پس از پاک کردن query (Issue #530) |
| [`handoffs/ISSUE-510-membership-workflow-api.md`](handoffs/ISSUE-510-membership-workflow-api.md) | کشف مقصد محدود به CustomerBoundary، نقش‌های قابل واگذاری، فهرست تأییدکنندگان و تاریخچه درخواست (Issue #510) |
| [`handoffs/ISSUE-535-membership-workflow-positive-e2e.md`](handoffs/ISSUE-535-membership-workflow-positive-e2e.md) | تست E2E مسیر موفق گردش درخواست عضویت (تأیید، رد، حالت‌های امنیتی) روی مرورگر و SQL Server واقعی؛ فقط تست، بدون تغییر محصول (Issue #535) |
| [`handoffs/ISSUE-498-membership-permission-delegation-ceiling.md`](handoffs/ISSUE-498-membership-permission-delegation-ceiling.md) | enforce سقف واگذاری مجوز هنگام تأیید عضویت بین‌شرکتی؛ بدون Schema/Migration |
| [`handoffs/ISSUE-500-utc-kind-value-converter.md`](handoffs/ISSUE-500-utc-kind-value-converter.md) | EF ValueConverter برای فیلدهای DateTime دارای پسوند Utc؛ حفظ مقدار و عدم تغییر فیلدهای ساعت محلی قدیمی (Issue #500) |
| [`handoffs/ISSUE-496-role-membership-rowversion.md`](handoffs/ISSUE-496-role-membership-rowversion.md) | RowVersion SQL Server برای CompanyRole و UserCompanyMembership؛ مدیریت 409 و تست رقابت نویسنده‌ها (Issue #496) |
| [`handoffs/ISSUE-504-session-lifecycle-design.md`](handoffs/ISSUE-504-session-lifecycle-design.md) | ممیزی نشست فعلی، پیشنهاد UserSession/SessionId، ابطال مستقل و تصمیم‌های retention (D-069, Issue #504) |
| [`handoffs/ISSUE-492-customer-boundary-authz-tests.md`](handoffs/ISSUE-492-customer-boundary-authz-tests.md) | تست امنیتی endpointهای Customer Boundary operator؛ فقط Infrastructure، Anti-forgery و جلوگیری از reassignment |
| [`handoffs/ISSUE-494-company-user-directory-api.md`](handoffs/ISSUE-494-company-user-directory-api.md) | API فهرست کاربران در scope شرکت با مجوز users.list؛ بدون اطلاعات تماس/امنیتی |
| [`TIME_CONTRACT.md`](TIME_CONTRACT.md) | ممیزی و قرارداد زمان: `*Utc` در برابر ساعت محلی قدیمی سرور، قرارداد Frontend و پیشنهاد Backend (D-067) |
| [`handoffs/ISSUE-444-utc-time-contract.md`](handoffs/ISSUE-444-utc-time-contract.md) | تحویل یکپارچه‌سازی قرارداد زمان در ClientApp (Issue #444) |
| [`handoffs/ISSUE-444-jalali-date-picker.md`](handoffs/ISSUE-444-jalali-date-picker.md) | تحویل انتخابگر تاریخ شمسی (`JalaliDateField`) و ADR وابستگی D-068 (Issue #444) |
| [`handoffs/UNNUMBERED-ui-workspace-context-contracts.md`](handoffs/UNNUMBERED-ui-workspace-context-contracts.md) | تحویل مستندسازی قراردادهای UI، چرخهٔ عمر تب و تغییر زمینه (D-076، Proposed؛ بدون تغییر کد) |
| [`handoffs/ISSUE-444-security-audit-ui.md`](handoffs/ISSUE-444-security-audit-ui.md) | تحویل UI گزارش امنیت و سوابق مدیریتی روی API #487 (Issue #444، S7) |
| [`FRONTEND_API_CONTRACT_NEEDS.md`](FRONTEND_API_CONTRACT_NEEDS.md) | قراردادهای API پیشنهادی مورد نیاز UI مدیریت دسترسی (عضویت، `/me/permissions`، گزارش امنیتی، نشست‌ها، S2) برای Backend (Issue #444) |
| [`handoffs/ISSUE-444-ui-e2e-and-a11y.md`](handoffs/ISSUE-444-ui-e2e-and-a11y.md) | تحویل E2E و axe رابط مدیریت دسترسی (Issue #444، مرحلهٔ ۱۱؛ اجرا فقط در CI) |
| [`handoffs/ISSUE-444-company-user-directory-ui.md`](handoffs/ISSUE-444-company-user-directory-ui.md) | تحویل UI دفترچهٔ کاربران شرکت روی API #497 (Issue #444) |
| [`TIME_CONTRACT.md`](TIME_CONTRACT.md) | ممیزی و قرارداد زمان: `*Utc` در برابر ساعت محلی قدیمی سرور، قرارداد Frontend و پیشنهاد Backend (D-067) |
| [`handoffs/ISSUE-444-utc-time-contract.md`](handoffs/ISSUE-444-utc-time-contract.md) | تحویل یکپارچه‌سازی قرارداد زمان در ClientApp (Issue #444) |
| [`handoffs/ISSUE-444-security-audit-complete.md`](handoffs/ISSUE-444-security-audit-complete.md) | تکمیل UI گزارش امنیتی: فیلتر تاریخ شمسی، انتخاب کاربر/شرکت و قراردادهای API باقی‌مانده (Issue #444) |
| [`handoffs/ISSUE-467-login-history-logout-test.md`](handoffs/ISSUE-467-login-history-logout-test.md) | Regression test برای نمایش خروج موفق در سوابق ورود/خروج کاربر |
| [`WORK_LOG.md`](WORK_LOG.md), [`handoffs/`](handoffs/) | سوابق تحویل؛ [تحویل تجمیعی مدیریت کاربران و دسترسی‌ها](handoffs/ISSUE-444-admin-ui-completion.md)؛ [تحویل نقش‌ها و کاتالوگ مجوز](handoffs/ISSUE-475-roles-permission-catalog.md) |


- **D-061..D-063:** ماژول مستقل Trade، استفاده از FiscalPeriod مشترک و سیاست‌های اجرایی مالکیت Voyage، پرونده چنددوره‌ای، گزارش عملیاتی چندشرکتی موج اول و entitlement از S1 در `DECISIONS.md` و `TRADE_MODULE.md` ثبت شده‌اند.
- **Issue #399:** هم‌ترازی S0 و ممیزی foundation بازرگانی.


- **Issue #488 / D-066 Accepted (2026-11-08):** FiscalPeriod موجود = سال مالی؛ AccountingPeriod فرزند = دوره عملیاتی؛ تخصیص نقش Company/year و policy دوره‌ای طبق D-065/D-077. طراحی داده: [`FISCAL_ACCESS_DATA_MODEL.md`](FISCAL_ACCESS_DATA_MODEL.md)؛ handoff: [`handoffs/ISSUE-488-fiscal-grant-model-audit.md`](handoffs/ISSUE-488-fiscal-grant-model-audit.md). Runtime/Migration هنوز NotImplemented.
| [`handoffs/ISSUE-483-role-admin-positive-e2e.md`](handoffs/ISSUE-483-role-admin-positive-e2e.md) | E2E مثبت مدیر نصب برای API نقش‌ها روی سرور منتشرشده و SQL Server واقعی |


- **D-070 Accepted (2026-11-06):** نگهداری Audit با طبقه‌بندی ۱۲/۲۴/۳۶ ماه، Legal Hold و Archive چندلایه Cloud؛ اجرای Purge همچنان NotImplemented تا طراحی اجرایی و بررسی حقوقی.
- **D-073 Accepted (2026-11-06):** MFA، بازیابی/Reset رمز و ابطال مدیریتی نشست؛ پیاده‌سازی Customer هنوز ناقص است.
- **D-074 Accepted (2026-11-06):** ترکیب fail-closed مجوز عملیاتی و Entitlement در همه ماژول‌های مجوزدار؛ اتصال سراسری runtime هنوز کامل نیست.
- **Issue #556:** ثبت و هم‌ترازی ADRهای امنیت حساب، Audit retention و Entitlement؛ handoff: [ISSUE-556-security-decisions.md](handoffs/ISSUE-556-security-decisions.md).
- **Stage 2-A مأموریت تکمیلی #444 (2026-11-08):** کاتالوگ رسمی زیرسیستم‌ها: [SUBSYSTEM_CATALOG.md](SUBSYSTEM_CATALOG.md)؛ ADR پیشنهادی D-075؛ handoff مرحله دوم: [handoffs/ISSUE-444-stage-2.md](handoffs/ISSUE-444-stage-2.md).

- **D-077 Accepted (2026-11-08):** هویت User یک‌باره و پایدار است؛ تخصیص CompanyRole برای هر سال/دوره مستقل و فراخوانی دسترسی از سال دیگر به‌صورت کپی قابل بازبینی است. پیاده‌سازی NotImplemented و DDL تا رفع ابهام D-066 / Issue #488 مسدود است؛ handoff: [`handoffs/ISSUE-444-fiscal-year-user-access.md`](handoffs/ISSUE-444-fiscal-year-user-access.md).

- **D-078 Accepted (2026-11-09):** عضویت مدیر مجاز در Company خودش هنگام ایجاد کاربر خودکار Approved/Active می‌شود؛ عضویت بین‌شرکتی (از جمله هلدینگ به زیرمجموعه) نیازمند تأیید مدیر مقصد است؛ دسترسی سال/دوره عضویت جدید نیست. runtime تا ممیزی و تست `NotVerified`.
- **تحویل D-078:** [UNNUMBERED-company-membership-approval-scope.md](handoffs/UNNUMBERED-company-membership-approval-scope.md).

| [EXCEL_IMPORT_DESIGN.md](EXCEL_IMPORT_DESIGN.md) | طراحی پیشنهادی (`Proposed`؛ `NotImplemented`) Excel Import مرحله‌ای متعلق به Trade: موتور Mapping/اعتبارسنجی در `Trade.Application` و Parser در `Trade.Infrastructure`، Canonical Schema، Preview، سیاست ثبت، امنیت فایل و سقف‌های پیشنهادی، تعارض‌ها با اسناد موجود و EXC-1..EXC-17 (D-106، Issue #715) |
| [EXCEL_IMPORT_LIBRARY_COMPARISON.md](EXCEL_IMPORT_LIBRARY_COMPARISON.md) | مقایسهٔ کتابخانه‌های خواندن Excel با برچسب شواهد، ارزیابی ClosedXML 0.105.1 (گزینهٔ اول فعلی مالک، مشروط به Spike) و شواهد Spike 2 (`Proposed`؛ انتخاب = `NeedsApproval`؛ هیچ Package افزوده نشده؛ 2026-11-19) |

| [handoffs/ISSUE-393-s1-b-owner-decisions-2026-11-19.md](handoffs/ISSUE-393-s1-b-owner-decisions-2026-11-19.md) | تصمیم‌های مالک D-108 درباره استقلال پرداخت/صدور، Maker-Checker مستقل و گزارش مطالبات؛ D-107 درباره امضای SoftwareProtected و مرز TPM در Customer |
| [VENDOR_ONBOARDING_AND_PROVISIONING.md](VENDOR_ONBOARDING_AND_PROVISIONING.md) | ممیزی مرحله سوم مأموریت Vendor (2026-11-20): جدول وضعیت واقعی چرخه ثبت مشتری تا Provisioning/Bootstrap/Enrollment، تحلیل سه توپولوژی دیتابیس (فعال: یک DB برای هر Installation؛ دو گزینه دیگر Needs Owner Decision)، شکاف Needs-Owner-Decision انتخاب نام کاربری توسط مشتری و ثبت سلامت اتصال اولیه با LastSeenAtUtc |
| [ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md](ENTITLEMENT_ENFORCEMENT_CALLSITE_INVENTORY.md) | Inventory نقاط مصرف Entitlement در Customer Host و طرح اجرای Enforcement (S-D، 2026-11-22؛ Proposed): دو لایهٔ فعلی، جدول ۱۱ نقطه با file:line، بخش ۲.۱ ترتیب کنترل‌ها (Tenant→Company→RBAC→Entitlement)، قاعدهٔ ضد-تکرار، تفکیک مرکزی/پرهزینه و طرح E1..E4 بدون فعال‌سازی سیاست |
| [D099_HARDWARE_REACTIVATION_ACCEPTANCE.md](D099_HARDWARE_REACTIVATION_ACCEPTANCE.md) | D-099 فعال‌سازی مجدد سخت‌افزاری — پیش‌نیازها، معیارهای پذیرش آزمون‌پذیر با AC-8a/AC-8b مستقل (HardwareTpm fail-closed بدون fallback؛ SoftwareProtected فقط با انتخاب/تأیید صریح سطح) و ماتریس تست چهار سطحی mock/SoftHSM/CNG/سخت‌افزار واقعی (S-E، 2026-11-22؛ بدون ادعای Production readiness) |
| [AMENDMENT_ACK_CONTRACT_ANALYSIS.md](AMENDMENT_ACK_CONTRACT_ANALYSIS.md) | تحلیل قرارداد Signed ACK برای Amendment Delivery/ACK Tracking (#393/#394؛ S-B، 2026-11-22؛ Proposed): الگوی مرجع ACK provisioning، مقایسهٔ ۴ گزینه، رفتار Timeout/پیام تکراری/ACK ناسازگار (§۳.۱)، تقسیم مسئولیت، وابستگی #235 و سؤالات مالک |
| [LICENSE_RESOLUTION_CACHE_ADR_PROPOSAL.md](LICENSE_RESOLUTION_CACHE_ADR_PROPOSAL.md) | پیش‌نویس ADR Proposed cache نسخه‌دار رزولوشن لایسنس (#396؛ S-C، 2026-11-22): invariant بدون-cache فعلی، ۴ گزینه، پیشنهاد نهایی §۶ (تا Benchmark واقعی، بدون cache انتخاب بهتر است) و طرح تست با پیش‌فرض خاموش؛ ثبت هم‌زمان OD-28 (NeedsApproval) در LICENSING_OPEN_DECISIONS.md |
| [DECISION_PACKAGE_D100_SESSION_CAP.md](DECISION_PACKAGE_D100_SESSION_CAP.md) | بستهٔ تصمیم‌گیری مالک سقف کاربران هم‌زمان (D-100/OD-26؛ S-F، 2026-11-22؛ Proposed): ۵ گزینه با رد صریح گزینه‌های ممنوع، پیشنهاد مرحله‌ای G-1 با block-new و استثنای حساب master، با سؤال مالک |
| [DECISION_PACKAGE_CUSTOMERNUMBER_EDITABILITY.md](DECISION_PACKAGE_CUSTOMERNUMBER_EDITABILITY.md) | بستهٔ تصمیم‌گیری مالک ویرایش‌پذیری CustomerNumber (S-H، 2026-11-22؛ Proposed): شواهد binding و PUT بی‌قید فعلی، سه گزینه، تعریف «اولین وابستگی واقعی» (§۵.۱)، منع Rebind خودکار و سناریوهای داده ناقص (§۵.۲)؛ تغییر پس از binding به‌عنوان OD-29 (NeedsApproval) باز است |
| [`handoffs/ISSUE-795-vendor-sln-licensing-contracts.md`](handoffs/ISSUE-795-vendor-sln-licensing-contracts.md) | اصلاح فهرست Vendor.sln برای افزودن پروژهٔ ارجاع‌شدهٔ Licensing.Contracts (Issue #795) |
| [`handoffs/ISSUE-798-vendor-sln-project-configurations.md`](handoffs/ISSUE-798-vendor-sln-project-configurations.md) | اصلاح ردیف‌های پیکربندی Debug/Release پروژه‌های Vendor.sln و ثبت اصلاح تاریخ #795 (Issue #798) |
| [VENDOR_OPERATIONAL_READINESS_CHECKLIST.md](VENDOR_OPERATIONAL_READINESS_CHECKLIST.md) | چک‌لیست آمادگی عملیاتی Vendor؛ وضعیت Gate v5، Migration/Bootstrap D-110، Key Ceremony، Audit #107، Trust #235، G2 و Native Windows Service hosting در #787؛ نصب و شواهد عملیاتی هنوز لازم است و هیچ Gate باز نمی‌شود |
| [VENDOR_COMPLETION_MASTER_PLAN.md](VENDOR_COMPLETION_MASTER_PLAN.md) | طرح جامع تکمیل Vendor (2026-12-02، مبنای main@fbdf9a2e): ماتریس قابلیت‌های تکمیل‌شده با شاهد PR/Issue، وضعیت دقیق Issueهای #107..#401، مرز تلاقی با PR باز #853، نقشهٔ مراحل ۰–۱۴ مأموریت با معیار پذیرش، ریسک‌ها، Baseline واقعی Build/Test/Publish و فهرست Operational Pending |
| [VENDOR_CAPABILITY_STATUS_MATRIX.md](VENDOR_CAPABILITY_STATUS_MATRIX.md) | ماتریس وضعیت قابلیت‌های Vendor در ممیزی فاز صفر مأموریت تکمیل نهایی (2026-12-02، مبنا `main@d75c0283`)؛ هفت ستون کد/تست/UI/عملیاتی/Issue/کار باقی‌مانده با واژگان `Complete`/`Partially Complete`/`Blocked`/`Operational Pending`/`Not Implemented` |
| [MODULE_GATE_MATRIX.md](MODULE_GATE_MATRIX.md) | ماتریس Module Gate و جداسازی Tenant/Company بر اساس Registry و تست نگهبان؛ شکاف‌های شناخته‌شده و سناریوهای منفی با شاهد تست (2026-12-10، مبنا `main@73e1bf42`) |
| [handoffs/UNNUMBERED-vendor-final-completion-2026-12-02.md](handoffs/UNNUMBERED-vendor-final-completion-2026-12-02.md) | Handoff مأموریت تکمیل نهایی Vendor: جدول تک‌به‌تک ۱۳ یافتهٔ بازبینی PR #875 (۱۱ رفع‌شده، ۲ تعویق با دلیل)، فایل‌های تغییر‌یافته، اسکریپت استقرار `#768` و فهرست صریح آزمون‌های اجرانشده |
| [handoffs/ISSUE-UNNUMBERED-vendor-completion-master-plan.md](handoffs/ISSUE-UNNUMBERED-vendor-completion-master-plan.md) | اصلاح بازبینی مستقل طرح تکمیل Vendor: تفکیک HSM مخصوص offline-revocation از CNG مجاز D-107 و معیار Skipهای پلتفرمی در Baseline (2026-12-02) |

| [FISCAL_PERIOD_DATA_MODEL.md](FISCAL_PERIOD_DATA_MODEL.md) | مدل منطقی پیشنهادی مالکیت Company-level، Snapshot اطلاعات پایه در توپولوژی Company+FiscalPeriod، پرونده‌های بلندمدت، OriginFiscalPeriodId، مشارکت پرونده در سال جدید، شماره‌گذاری و افتتاحیه (D-117؛ Schema/Migration هنوز NotImplemented) |
| [INVENTORY_SETTINGS_DESIGN.md](INVENTORY_SETTINGS_DESIGN.md) | D-155: تنظیمات دوره‌ای Inventory، مالکیت کالا و ترکیب‌ها، شناسه‌های پایدار، ویژگی‌های مؤثر بر موجودی، دو روش ایجاد ترکیب، قفل پس از انتقال دوره؛ Accepted، فرم تنظیمات پیاده‌سازی‌شده؛ چند گیت تکمیلی در بخش 18 |

| سند | شرح |
|---|---|
| [handoffs/ISSUE-397-s3-0-owner-approval-d092-d094-2026-12-01.md](handoffs/ISSUE-397-s3-0-owner-approval-d092-d094-2026-12-01.md) | ثبت تأیید مالک D-092/OD-13 و D-094/OD-17؛ مرز تصمیم با اجرای Schema/Migration/Backfill و وضعیت G0/G4/G5/G6 (2026-12-01) |
| [PORT_OPERATIONS_LOGISTICS_DESIGN.md](PORT_OPERATIONS_LOGISTICS_DESIGN.md) | طرح پیشنهادی عملیات بندری و لجستیک Trade (Issue #855؛ Proposed؛ شامل بانک تعرفه رسمی/اختصاصی، ضریب تعدیل دستی سه‌سطحی با اولویت و Maker/Checker، محاسبه، صورتحساب واقعی، تخصیص، گیت‌های Tenant/Company و ابهام‌های مقرراتی) |
| [handoffs/ISSUE-855-port-operations-logistics-design.md](handoffs/ISSUE-855-port-operations-logistics-design.md) | گزارش بررسی read-only مخزن و اسناد تعرفه؛ بدون تغییر کد، Schema، Migration، API یا UI |


## افزوده‌های ۲۰۲۶-۱۲-۰۳ (PR #877)

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-UNNUMBERED-vendor-customer-lifecycle-2026-12-03.md](handoffs/ISSUE-UNNUMBERED-vendor-customer-lifecycle-2026-12-03.md) | تحویل اسلایس‌های قرارداد پیام‌های عملیاتی و اجرای Seat سمت Customer، با شواهد واقعی CI و فهرست کارهای باقی‌مانده |
| D-131، D-132، D-133 در [DECISIONS.md](DECISIONS.md) | قرارداد پیام‌های عملیاتی امضاشده؛ اجرای `MaxUsers` با block-new؛ مدل فنی `MaxConcurrentSessions` (بدون پیاده‌سازی) |

## افزوده‌های ۲۰۲۶-۱۲-۰۳ — Vendor ACK کدهای Seat

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-228-vendor-seat-acknowledgement-codes.md](handoffs/ISSUE-228-vendor-seat-acknowledgement-codes.md) | پذیرش چهار کد ثابت رد Seat در Vendor ACK؛ رد کدهای transient/operational و حفظ fail-closed |

## افزوده‌های ۲۰۲۶-۱۲-۰۳ (مرحلهٔ ۱ مأموریت چرخهٔ عمر Vendor↔Customer — PR بعدی)

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-UNNUMBERED-vendor-command-consumer.md](handoffs/ISSUE-UNNUMBERED-vendor-command-consumer.md) | تحویل مرحلهٔ ۱: مصرف‌کنندهٔ فرمان عملیاتی Vendor در Customer با Inbox پایدار، ایدمپوتنسی/Replay/ترتیب، لنگر اعتماد مستقل، پیش‌فرض خاموش و آزمون‌های InMemory/SQL Server؛ Migration `AddVendorOperationalCommandInbox` در ۲۰۲۶-۱۲-۰۴ تولید و روی SQL Server آزموده شد |
| D-134 در [DECISIONS.md](DECISIONS.md) | تصمیم مصرف فرمان (جدول اختصاصی، فقط فرمان پذیرفته‌شده، مسیر تراکنشی مشترک، ترتیب/بازپخش، لنگر اعتماد مستقل، پیش‌فرض خاموش) |

## افزوده‌های ۲۰۲۶-۱۲-۰۴ (Persistence S3-1/S3-2 — PR اول مأموریت مالک)

| سند | شرح |
|---|---|
| [handoffs/ISSUE-UNNUMBERED-trade-s3-persistence-profile-case-2026-12-04.md](handoffs/ISSUE-UNNUMBERED-trade-s3-persistence-profile-case-2026-12-04.md) | تحویل PR اول Persistence: پنج جدول جدید `trade` با دو شناسهٔ مستقل، دو Store، Migration با مسیر Down و تست‌های SQL Server؛ گیت‌ها باز می‌مانند و اجرا روی نصب عملیاتی ممنوع است |
| بخش ۱۷ در [TRADE_STATUS_MATRIX.md](TRADE_STATUS_MATRIX.md) | وضعیت چهارلایهٔ S3-1/S3-2 پس از این PR؛ API و UI NotImplemented؛ legacy بدون تغییر |


## افزودهٔ ۲۰۲۶-۱۲-۰۹ — ممیزی نهایی Vendor، مرحله صفر (#929)

| سند | کاربرد |
|---|---|
| [VENDOR_FINAL_COMPLETION_MATRIX.md](../VENDOR_FINAL_COMPLETION_MATRIX.md) | ممیزی مبتنی بر main@d5f7812 پس از #889/#923/#925/#927؛ وضعیت تفکیکی کد/تست/عملیات، ۲۳ Migration Vendor، گیت V3، gap مصرف، blockerها و ترتیب PRهای ۰–۹؛ بدون تغییر محصول |
| [VENDOR_FINAL_COMPLETION_REPORT.md](VENDOR_FINAL_COMPLETION_REPORT.md) | گزارش جاری مأموریت، تحویل مرحله صفر و نتایج واقعی؛ مراحل ۱–۹ اجرا نشده و آمادگی انتشار ادعا نمی‌شود |
| [handoffs/ISSUE-929-vendor-final-stage-zero-audit.md](handoffs/ISSUE-929-vendor-final-stage-zero-audit.md) | handoff ممیزی، محدودیت شاخه ثابت نشست و تست‌های اجراشده/نشده |
## افزودهٔ ۲۰۲۶-۱۲-۰۹ — راه‌انداز خودکار Development برای Trade

| سند | کاربرد |
|---|---|
| بخش «راه‌انداز خودکار محیط Development برای تست بازرگانی خارجی» در [DEVELOPMENT.md](DEVELOPMENT.md) | نحوهٔ اجرا، مراحل، قواعد ایمنی دیتابیس، HTTPS، کدهای خروج و محدودیت‌ها |
| [handoffs/ISSUE-UNNUMBERED-trade-dev-launcher.md](handoffs/ISSUE-UNNUMBERED-trade-dev-launcher.md) | تحویل: شواهد اجرا و تست، اجراشده/اجرانشده، ریسک‌ها |
## افزودهٔ ۲۰۲۶-۱۲-۰۹ — Customer Enforcement برای Payload v3

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-929-customer-v3-runtime-enforcement.md](handoffs/ISSUE-929-customer-v3-runtime-enforcement.md) | تحویل: فلگ `Licensing:SubjectEntitlementEnforcement:Enabled`، رفتار fail-closed، نتایج واقعی تست، بازبینی مستقل و اجرانشده‌ها |

## افزودهٔ ۲۰۲۶-۱۲-۱۱ — انتخاب زیرسیستم‌های Vendor (#963)

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-963-vendor-license-subsystem-selection.md](handoffs/ISSUE-963-vendor-license-subsystem-selection.md) | بازطراحی دو ستونهٔ انتخاب زیرسیستم در LicenseForm؛ حفظ شش کد تجاری، placeholder قابلیت‌های آینده بدون اعطای entitlement و وضعیت تست/CI |

## افزودهٔ ۲۰۲۶-۱۲-۱۶ — دامنهٔ Trade و انتخاب یکپارچهٔ ماژول (#988)

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-988-v3-allocation-draft-regression.md](handoffs/ISSUE-988-v3-allocation-draft-regression.md) | Regression در حفظ Draft تخصیص ماژول/قابلیت Company هنگام تغییر Subject یا خرید ماژول v3؛ اعتبارسنجی subset در زمان submit |
| [handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md](handoffs/ISSUE-988-trade-scope-and-unified-module-selection.md) | تصحیح ارجاع‌های نادرست D-094 به D-059 + قرارداد v2/v3 (بدون تغییر رفتار/error code) و یکپارچه‌سازی انتخاب ماژول/قابلیت v1/v2/v3 با کامپوننت مشترک `ModuleSelectionPanel`؛ نتایج تست و موارد خارج از دامنه |


## افزودهٔ ۲۰۲۶-۱۲-۱۹ — حذف Development License Bypass و CI پس از Merge #996

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md](handoffs/ISSUE-UNNUMBERED-development-license-bypass-removal.md) | ثبت وضعیت ادغام PR #996، CI واقعی روی main@76bc18c، شکست E2E در TPM-backed offline-revocation anchor و مرز پیگیری مستقل خارج از PR Vendor |

## افزودهٔ ۲۰۲۶-۱۲-۲۰ — بازیابی دیتابیس Vendor و مقاومت راه‌اندازی (#1026)

| سند | کاربرد |
|---|---|
| [handoffs/ISSUE-1026-database-recovery.md](handoffs/ISSUE-1026-database-recovery.md) | تحویل بازیابی گرافیکی اتصال دیتابیس پیش از ورود و مقاومت راه‌اندازی (#1026، تصمیم‌های Accepted D-145 و D-146؛ تفکیک کد اجراشدهٔ محلی از `C# build/tests & SQL Server tests are Not Verified locally`) |
| D-145 و D-146 در [DECISIONS.md](DECISIONS.md) | ADRهای بازیابی اتصال دیتابیس Vendor پیش از ورود و اصلاحیه‌های امنیتی/معماری بازبینی PR #1028 (Append-only) |
| [handoffs/ISSUE-1057-signing-probe-timeout-cancellation.md](handoffs/ISSUE-1057-signing-probe-timeout-cancellation.md) | اصلاح محدود timeout/cancellation در Vendor signing readiness probe، تست regression و اصلاح نوسان تست مالکیت دیتابیس که `.NET CI` را قرمز کرده بود (2026-12-27) |
