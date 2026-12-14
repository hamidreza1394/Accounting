# طراحی اجرایی هستهٔ S3 بازرگانی خارجی — پرونده، Proforma، ثبت‌سفارش و UI

- **تاریخ:** 2026-11-29
- **مبنا:** `main@e20e02e1`
- **وضعیت سند:** `Proposed` (طراحی فنی Lead). این سند هیچ تصمیمی را `Accepted` نمی‌کند و مجوز ساخت Entity، جدول، Migration، API یا UI نیست. پیاده‌سازی فقط پس از بسته شدن گیت‌ها (بخش ۲) و در PRهای جدا شروع می‌شود.
- **هدف:** پس از تصمیم مالک و بسته شدن گیت‌ها، توسعه بدون طراحی دوباره شروع شود.
- **مراجع (تکرار نمی‌شوند):** `TRADE_S3_ARCHITECTURE.md` (مبنای کسب‌وکاری D-086)، `TRADE_DESIGN_V3_2.md` (Entityها و چرخه‌ها)، `handoffs/ISSUE-UNNUMBERED-trade-proforma-domain-design.md` (مدل مفهومی Proforma)، `TRADE_STATUS_MATRIX.md` (وضعیت واقعی)، `UI_COMPONENTS.md` (D-076، D-082)، بستهٔ تصمیم #823 و `handoffs/ISSUE-397-trade-owner-decisions-g5-proforma-2026-11-29.md`.
- **سازگاری با D-124 (Accepted، ثبت‌شده در `DECISIONS.md`):** هر جا این سند سقف عددی، قفل یا ویرایش را می‌گوید، مقدار و سیاست از پروفایل نسخه‌دار شرکت می‌آید و ثابت‌شده در کد نیست؛ فرم‌ها تا تأیید نهایی قابل‌ویرایش‌اند و پس از آن فقط با اصلاحیه/نسخهٔ جدید و تأیید شخص دوم (Maker ≠ Checker) تغییر می‌کنند؛ تغییر پروفایل نسخهٔ جدید تغییرناپذیر می‌سازد؛ سقف ۰ بدون تصمیم صریح مالک پذیرفته نمی‌شود. در تعارض، D-124 بر متن این سند مقدم است.
- **برچسب‌ها:** **[A]** مصوب با ADR؛ **[P]** پیشنهاد این سند؛ **[D]** منتظر تصمیم مالک (با شناسهٔ تصمیم).

---

## ۱. قواعد مشترک همهٔ بخش‌ها

### ۱.۱ مالکیت و جداسازی
- هر Entity عملیاتی `TenantId` و `CompanyId` مستقل دارد **[A]** (D-087، D-120). هر دو فقط از Context سمت سرور (`TradeCompanyAccessContext`) می‌آیند، نه از Query، Header یا Body **[A]** (D-013).
- فرزندان با FK مرکب شامل مالک ریشه به والد وصل می‌شوند **[P]** (الگوی `ProductIdentifier`).
- همهٔ Query/Commandها با فیلتر Company اجرا می‌شوند. رکورد Company دیگر همیشه 404 خالی برمی‌گرداند، نه 403 **[A]** (الگوی Party/Product).
- Trade به جدول‌های Core FK ندارد **[A]** (D-090). شناسهٔ کاربر (Actor، Approver) فقط Guid است.
- پرونده، Proforma و ثبت‌سفارش مستقل از دورهٔ مالی‌اند **[A]** (D-086 بند ۷). مسیر نوشتن آن‌ها `PeriodIndependent` است، مثل نوشتن Party و Product.

### ۱.۲ قرارداد API (همان الگوی Party و Product)
- مسیر: `/api/v1/trade/...`؛ Minimal API در `Server/Api/Trade`؛ هر Route با `RequireTradePermission(code, intent)` و نشانگر Gate.
- نوشتن: Anti-forgery، `Content-Type: application/json`، سقف اندازهٔ بدنه (`TradeJsonBody`)، `rowVersion` (base64) برای هم‌زمانی.
- پاسخ‌ها: `no-store`؛ خطا با `ProblemDetails` و `detail` ماشین‌خوان.
- کدهای خطای موجود که دوباره استفاده می‌شوند: `trade_forbidden`، `trade_context_required`، `trade_concurrency_conflict`، `trade_invalid_request_body`، `trade_unsupported_media_type`، `trade_request_too_large`.
- کدهای تازهٔ پیشنهادی **[P]**:

| کد | HTTP | زمان |
|---|---|---|
| `trade_import_case_number_duplicate` | 409 | شمارهٔ پرونده در همان Company تکراری |
| `trade_proforma_number_duplicate` | 409 | شمارهٔ Proforma در همان Company تکراری |
| `trade_order_registration_number_duplicate` | 409 | شمارهٔ ثبت‌سفارش در همان Company تکراری |
| `trade_proforma_cap_reached` | 409 | سقف Proformaهای جاری پرونده (`ImportCaseCurrentProformaCap.CapReached`) |
| `trade_profile_unavailable` | 409 | سقف یا نسخهٔ پروفایل پرونده نامعلوم (fail-closed) |
| `trade_proforma_expired_requires_approval` | 409 | Proforma منقضی بدون تأیید دوم برای ثبت‌سفارش |
| `trade_approval_self_forbidden` | 409 | تأییدکننده همان درخواست‌کننده است |
| `trade_items_locked` | 409 | تغییر کالا پس از دریافت شمارهٔ ثبت‌سفارش |
| `trade_validation_failed` | 400 | خطای اعتبارسنجی با فهرست فیلدها (کلیدهای فیلد، بدون بازتاب مقدار ورودی) |

### ۱.۳ هم‌زمانی، تاریخچه و حذف
- ریشهٔ هر Aggregate `RowVersion` دارد. درج فرزند یا رویداد، ریشه را صراحتاً لمس می‌کند تا `RowVersion` رقابت را بگیرد **[P]** (domain-design §۵ بند ۴).
- Revision، خط Revision، مرحلهٔ پرداخت Revision و رویدادها فقط INSERT می‌شوند **[A]** (D-116). کنترل با نبود mutator عمومی و رد `Modified`/`Deleted` در `SaveChanges` **[P]**.
- حذف فیزیکی ممنوع است. ابطال با دلیل و رویداد انجام می‌شود **[A]** (D-086).
- `SecurityAuditEvent` جایگزین تاریخچهٔ تجاری نیست **[A]**. تاریخچهٔ تجاری در جدول‌های رویداد Trade نگه داشته می‌شود.

### ۱.۴ مجوزها
کاتالوگ امروز این فرم‌ها را دارد (`TradePermissionCatalog`):

| فرم | view | create | update | approve | delete | close |
|---|---|---|---|---|---|---|
| `import-case` | ✓ | ✓ | ✓ | ✓ | — | ✓ |
| `proforma` | ✓ | ✓ | ✓ | ✓ | ✓ | — |

برای ثبت‌سفارش، مجوزهای ردیف و اسناد هنوز فرمی در کاتالوگ نیست. افزودن فرم‌های `order-registration`، `trade-permit` و `trade-document` در PR همان قابلیت و با Seed جدا انجام می‌شود **[P]** (طبق توضیح خود کاتالوگ: «فرم‌های بعدی مجوز را در Issue خودشان اضافه می‌کنند»).

---

## ۲. وابستگی‌ها و گیت‌ها

| بخش | Domain خالص (امروز مجاز) | Persistence/API/UI | تصمیم‌های لازم |
|---|---|---|---|
| پروفایل فعالیت (S3-1) | بله | G0، G4، G5 و گام‌های ۱ تا ۳ D-121 | جزئیات فیلدها (D-123 بند ۱۱ مصوب است) |
| پرونده و کالاها (S3-2) | بله | همان | OD-001 (OnHold)، قالب مدرک پروندهٔ جایگزین |
| Proforma، Revision، خط، پرداخت (S3-3) | بله، پس از A-1 | همان | رویدادهای سررسید، روز تقویمی |
| ثبت‌سفارش (S3-4) | بله | همان | OD-010 |
| مجوزهای ردیف | فقط پس از OD-019 | همان | OD-019 (فهرست انواع مجوز) |
| اسناد (S3-5) | فرادادهٔ خالص | همان + ذخیره‌ساز فایل | ذخیره‌ساز فایل، ظرفیت و Backup فایل |
| تأیید دوم | انجام‌شده (`TradeSecondApproval`) | همان | نقش تأییدکننده (پیشنهاد: `proforma.approve`) |
| انتخاب شرکت بدون دوره | — | بدون Schema | N-5b |

**اصل اجرایی:** تا بسته شدن گیت‌ها فقط Domain خالص بدون EF (N-4 گزینهٔ ۱) و تست آن ساخته می‌شود. هیچ داده یا فرم ساختگی ساخته نمی‌شود.

---

## ۳. طراحی هر بخش

### ۳.۱ پروفایل فعالیت (`TradeBusinessProfile`)
- **Domain:** `TradeBusinessProfileVersion` تغییرناپذیر با: `MaxItemsPerCase`، `MaxItemsPerProforma`، `MaxCurrentProformasPerCase`، `MaxCurrentOrderRegistrationsPerCase`، `SellerChangePolicy`، تنظیمات پایهٔ حمل و اسناد، `AllowedIncoterms` (`CompanyIncotermPolicy`)، `ProfileVersion` **[A]** (D-086 بند ۱، D-123 بندهای ۸ و ۱۱).
- **قواعد:** هر Company یک نسخهٔ فعال دارد؛ نسخهٔ جدید بر پرونده‌های قبلی اثر ندارد؛ پرونده نسخهٔ پروفایل را هنگام ایجاد ثبت می‌کند **[A]**.
- **Use Case:** `GetActiveProfile`، `PublishProfileVersion` (فقط مدیر بازرگانی).
- **API [P]:** `GET /api/v1/trade/profile`، `GET /api/v1/trade/profile/versions/{version}`، `POST /api/v1/trade/profile/versions`.
- **Permission [P]:** خواندن با `import-case.view`؛ انتشار با مجوز تازهٔ `trade.settings.profile.manage` (PR همان قابلیت).
- **Validation:** سقف‌ها عدد صحیح ≥ ۱؛ `AllowedIncoterms` زیرمجموعهٔ کاتالوگ و غیرخالی.
- **UI:** صفحهٔ «تنظیمات بازرگانی» با فرم بخش‌بندی‌شده و فهرست نسخه‌ها (فقط‌خواندنی برای نسخه‌های قدیم).
- **تست:** تغییرناپذیری نسخه؛ پرونده با نسخهٔ قدیم پس از انتشار نسخهٔ جدید همان سقف قدیم را می‌خواند؛ ماتریس تک‌کالا/چندکالا.

### ۳.۲ پرونده (`ImportCase`) و کالاهای پرونده (`ImportCaseItem`)
- **Domain:** `ImportCase { Id, TenantId, CompanyId, CaseNumber (TradeDocumentNumber), ProfileVersion, Status, ReplacesImportCaseId?, ReplacementReason?, ReplacementEvidenceRef?, Title, Notes, RowVersion }`؛ `ImportCaseItem { CaseId, ProductId, ProductCodeSnapshot, ProductNameSnapshot, HsCodeSnapshot, LineNumber }`؛ `ImportCaseItemChangeEvent` (append-only: کالای قبلی و جدید، کاربر، زمان، دلیل) **[A]** (D-086 بند ۴).
- **قواعد:**
  - شمارهٔ پرونده در همان Company یکتا؛ مقدار اصلی برای نمایش حفظ می‌شود **[A]**.
  - تعداد کالا ≤ `MaxItemsPerCase` نسخهٔ پروفایل پرونده **[A]**.
  - تغییر کالا فقط پیش از دریافت شمارهٔ ثبت‌سفارش و همیشه با رویداد **[A]**. پس از آن: `trade_items_locked`.
  - پروندهٔ جایگزین فقط با دلیل و ارجاع به مدرک **[A]** (D-123 بند ۱۰)؛ قالب مدرک **[D]**.
  - وضعیت کلی پرونده مستقل از وضعیت مجوز و ثبت‌سفارش است **[A]**. واژگان پیشنهادی **[P]**: `Open`، `Closed`، `Cancelled`؛ `OnHold` **[D]** (OD-001).
- **Use Caseها:** `CreateCase`، `UpdateCaseHeader`، `AddItem`، `ReplaceItem`، `RemoveItem` (فقط پیش از ثبت‌سفارش)، `CloseCase`، `CancelCase`، `CreateReplacementCase`، `ListCases`، `GetCase`.
- **API [P]:**

| متد و مسیر | مجوز | توضیح |
|---|---|---|
| `GET /import-cases?search=&status=&page=&pageSize=` | `import-case.view` | فهرست صفحه‌بندی‌شده؛ جست‌وجو با شمارهٔ پرونده و عنوان |
| `GET /import-cases/{id}` | `import-case.view` | جزئیات + خلاصهٔ Proformaها و ثبت‌سفارش |
| `POST /import-cases` | `import-case.create` | ایجاد؛ نسخهٔ پروفایل فعال ثبت می‌شود |
| `PUT /import-cases/{id}` | `import-case.update` | سرتیتر؛ با `rowVersion` |
| `POST /import-cases/{id}/items` و `PUT /…/items/{itemId}` و `DELETE /…/items/{itemId}` | `import-case.update` | با دلیل الزامی؛ رویداد ثبت می‌شود |
| `POST /import-cases/{id}/close` | `import-case.close` | |
| `POST /import-cases/{id}/replacement` | `import-case.create` | دلیل و ارجاع مدرک الزامی |
| `GET /import-cases/{id}/history` | `import-case.view` | رویدادهای پرونده و کالاها |

- **Isolation:** `ProductId` باید Product همان Company باشد؛ در غیر این صورت `trade_validation_failed` با کلید `productId` (بدون افشای وجود Product دیگر).
- **Validation:** شمارهٔ پرونده الزامی، حداکثر طول و قواعد `TradeDocumentNumber`؛ دلیل تغییر کالا الزامی و ≤ ۵۰۰ نویسه.
- **تست:** یکتایی شماره در دو Company و دو Tenant (SQL Server)؛ قفل کالا پس از ثبت‌سفارش از API؛ رویداد تغییر کالا؛ Product شرکت دیگر ⇒ رد؛ HTTP: ناشناس 401، بدون مجوز 403، شرکت دیگر 404، شناسهٔ جعلی در Body نادیده گرفته شود.

### ۳.۳ Proforma، Revision و خط کالا (HS Code)
- **Domain [P، بر پایهٔ domain-design §۲ و D-123]:**

```
Proforma (ریشه) { Id, TenantId, CompanyId, ImportCaseId (تغییرناپذیر), ProformaNumber, SellerPartyId (هویت؛ D-123 بند ۶),
                  ValidUntil (محل: A-1 [D]; پیشنهاد سرتیتر), Status, RowVersion }
 ├─ ProformaRevision (تغییرناپذیر) { RevisionNumber, ProformaDate, CurrencyCode (یک ارز؛ D-123 بند ۷), IncotermCode,
 │                                   OriginCountryCode, LoadingPort, DischargePort, PaymentMethodCode, TotalAmount,
 │                                   ShipmentAmount, FreightAmount, CreatedBy, CreatedAt, ChangeReason }
 │    ├─ ProformaLine { LineNumber, ProductId, ProductCodeSnapshot, ProductNameSnapshot, HsCodeSnapshot,
 │    │                 Quantity (TradeQuantitySnapshot), UnitCode, UnitPrice, LineAmount }
 │    └─ ProformaPaymentStage { StageNumber, Percent/Amount (PaymentPlan), DueTerm (PaymentDueTerm), EventOccurredOn? }
 └─ ProformaHistoryEvent (append-only) { EventType: ValidityExtended | ValidityShortened [D A-2] | Issued | Accepted | Cancelled, … }
```

- **قواعد:**
  - شمارهٔ Proforma در Company یکتا؛ تکرار به ‎/1 تبدیل نمی‌شود **[A]**.
  - تغییر فروشنده = Proforma جدید در همان پرونده؛ سیاست پروفایل مجاز بودن آن را تعیین می‌کند **[A]** (D-123 بند ۶).
  - تغییر شرایط تجاری = Revision جدید؛ نسخهٔ قبلی تغییرناپذیر **[A]**. فهرست دقیق فیلدهای «شرایط تجاری» **[D]** (A-3). `ProformaChangeClassifier` موجود محل همین تصمیم است.
  - تمدید اعتبار = رویداد، نه Revision؛ تأیید دوم و دلیل الزامی **[A]** (D-116 بند ۲، D-123 بندهای ۴ و ۱۲)؛ کنترل سقف با `ImportCaseCurrentProformaCap` **[A]**.
  - انقضا مشتق است (`ProformaValidity`) و ذخیره نمی‌شود **[A]**.
  - ایجاد Proforma جاری ⇒ `ImportCaseCurrentProformaCap.TryAdmitOneMore` **[A]**؛ تعداد خطوط ≤ `MaxItemsPerProforma` **[A]**.
  - همهٔ مبالغ یک Revision به همان ارز است **[A]**؛ Incoterm از `CompanyIncotermPolicy` **[A]**؛ روش پرداخت از کاتالوگ **[A]**.
  - هر خط کپی لحظه‌ای کد، نام و HS Code کالا را نگه می‌دارد تا ویرایش بعدی Product Revision ثبت‌شده را تغییر ندهد **[P]**.
  - HS Code امروز در `Product` متن آزاد تا ۱۶ نویسه است؛ قالب رسمی (مثلاً کد تعرفهٔ هشت‌رقمی) **[D]**. تا تصمیم، همان قاعدهٔ Product اعمال می‌شود.
  - فرمول مبالغ و تلورانس تناژ حدس زده نمی‌شود؛ مبالغ کل، محموله و کرایه مستقل ثبت می‌شوند **[A]** (TRADE_S3_ARCHITECTURE §۵).
- **Use Caseها:** `CreateProforma` (Revision ۱)، `CreateRevision`، `ChangeValidity` (تمدید؛ کوتاه‌کردن پس از A-2)، `ApproveValidityChange`، `IssueProforma`، `AcceptProforma`، `CancelProforma`، `ListProformas`، `GetProforma`، `GetRevision`، `CompareRevisions`.
- **API [P]:**

| متد و مسیر | مجوز |
|---|---|
| `GET /proformas?importCaseId=&status=&search=&validity=current\|expired&page=` | `proforma.view` |
| `GET /proformas/{id}` (سرتیتر، آخرین Revision، وضعیت اعتبار مشتق، خلاصهٔ رویدادها) | `proforma.view` |
| `GET /proformas/{id}/revisions` و `GET /proformas/{id}/revisions/{n}` | `proforma.view` |
| `POST /proformas` (بدنه شامل `importCaseId`، فروشنده، Revision ۱) | `proforma.create` |
| `POST /proformas/{id}/revisions` (Revision کامل، `changeReason`، `rowVersion` ریشه) | `proforma.update` |
| `POST /proformas/{id}/validity-changes` (درخواست؛ `newValidUntil`، `reason`) | `proforma.update` |
| `POST /proformas/{id}/validity-changes/{requestId}/approve` و `/reject` | `proforma.approve` |
| `POST /proformas/{id}/cancel` (دلیل) | `proforma.delete` (ابطال منطقی؛ حذف فیزیکی ندارد) |
| `GET /proformas/{id}/history` | `proforma.view` |

- **Isolation:** `ImportCaseId`، `SellerPartyId` و `ProductId` هر خط باید متعلق به همان Company باشند؛ رد با `trade_validation_failed` و کلید فیلد.
- **Validation:** ارز، Incoterm و روش پرداخت از کاتالوگ (`/reference/currencies|incoterms|payment-methods`، #825)؛ مقدار و قیمت مثبت؛ حداقل یک خط؛ مراحل پرداخت با `PaymentPlanCalculator` و `PaymentDueTerm`؛ `ValidUntil` تاریخ تقویمی.
- **تست:** تغییرناپذیری Revision (Unit و SQL Server)؛ رقابت دو Revision هم‌شماره (SQL Server)؛ سقف جاری و تمدید با معیارهای ۷ تا ۹ D-123 (۹ روی SQL Server)؛ تغییر فروشنده ⇒ Proforma جدید؛ ارز مختلط ⇒ رد؛ Incoterm خارج از فهرست شرکت ⇒ رد؛ HTTP Isolation مانند Party و Product.

### ۳.۴ برنامهٔ پرداخت و سررسید
- **Domain:** `PaymentPlan` و `PaymentPlanCalculator` موجود (تا ۱۲ مرحله) **[A]** (#710)؛ `PaymentDueTerm` با سه نوع **[A]** (D-123 بند ۹).
- **قواعد:** مبنا مبلغ نهایی فروشنده در همان Revision **[A]** (دستور مأموریت)؛ پرداخت خودکار یا اتصال بانکی در S3 نیست **[A]**؛ فهرست رویدادها و روز تقویمی یا کاری **[D]**؛ پیشنهاد: تاریخ سررسید مشتق و ذخیره‌نشده **[P]**.
- **Use Case:** بخشی از `CreateProforma`/`CreateRevision`؛ `RecordDueEventDate` (ثبت تاریخ وقوع رویداد دستی) با رویداد تاریخچه.
- **API [P]:** `POST /proformas/{id}/payment-events` (`eventCode`، `occurredOn`) با `proforma.update`.
- **UI:** جدول مراحل با ستون‌های درصد، مبلغ، نوع سررسید، تاریخ سررسید یا «در انتظار رویداد».
- **تست:** جمع درصدها و مبالغ (موجود)؛ سررسید هر سه نوع؛ رویداد ثبت‌نشده ⇒ بدون تاریخ؛ ارز مراحل = ارز Revision.

### ۳.۵ تأیید دوم (Maker-Checker)
- **Domain:** `TradeSecondApproval` موجود **[A]**. **[P]** Entity `TradeApprovalRequest { Id, TenantId, CompanyId, SubjectType, SubjectId, RequestedBy, RequestedAt, Payload (نوع‌دار برای هر SubjectType), Status: Pending | Approved | Rejected | Withdrawn, DecidedBy?, DecidedAt?, DecisionReason? }`.
- **قواعد:** اثر نهایی فقط پس از تأیید **[A]** (TRADE_S3_ARCHITECTURE §۱۰)؛ تأییدکننده ≠ درخواست‌کننده **[A]**؛ یک تأییدکننده **[A]**؛ نقش **[D]** (پیشنهاد `proforma.approve`). هنگام تأیید، همهٔ شرط‌ها (از جمله سقف جاری) دوباره در همان تراکنش بررسی می‌شوند، چون وضعیت ممکن است از زمان درخواست تغییر کرده باشد **[P]**.
- **کاربردهای S3:** تمدید یا کوتاه‌کردن اعتبار؛ ثبت‌سفارش از Proforma منقضی (D-123 بند ۳)؛ بقیه پس از OD-010.
- **API [P]:** `GET /approvals?status=pending&assignedToMe=true`، `POST /approvals/{id}/approve`، `POST /approvals/{id}/reject` (دلیل الزامی)، `POST /approvals/{id}/withdraw` (فقط درخواست‌کننده).
- **تست:** خودتأییدی ⇒ `trade_approval_self_forbidden`؛ تأیید پس از پر شدن سقف ⇒ `trade_proforma_cap_reached`؛ دو تأیید هم‌زمان ⇒ یکی موفق (SQL Server)؛ تأییدکنندهٔ شرکت دیگر ⇒ 404.

### ۳.۶ ثبت‌سفارش (`OrderRegistration`)
- **Domain:** `OrderRegistration { Id, TenantId, CompanyId, ProformaId (یکتا؛ D-104), ProformaRevisionId, RegistrationNumber, IssuedOn, ValidUntil, Status: Active | Expired (مشتق) | Cancelled, PermittedCustoms[] }`؛ `OrderRegistrationAmendment` (append-only) **[A]** (D-104، D-086 بند ۴).
- **قواعد:** یک‌به‌یک با Proforma **[A]**؛ همان شماره = Amendment، شمارهٔ جدید = رکورد جدید **[A]**؛ شماره در Company یکتا و پس از ابطال دوباره استفاده نمی‌شود **[A]**؛ ابطال پایانی **[A]**؛ ثبت از Proforma منقضی فقط با تأیید دوم و دلیل (`ProformaOrderRegistrationEligibility`) **[A]**؛ پس از ثبت، کالاهای پرونده قفل می‌شوند **[A]**؛ ثبت مجدد پس از ابطال با پروندهٔ جایگزین **[A]** (D-080 P-1)؛ آستانهٔ Maker-Checker برای اصلاح مبلغ **[D]** (OD-010). `OrderRegistration.ImportCaseId` ساخته نمی‌شود **[P]** (از زنجیرهٔ Proforma).
- **API [P]:** `GET /order-registrations?…`، `GET /order-registrations/{id}`، `POST /order-registrations` (`proformaId`، شماره، تاریخ‌ها؛ اگر Proforma منقضی است ⇒ درخواست تأیید)، `POST /order-registrations/{id}/amendments`، `POST /order-registrations/{id}/cancel`.
- **Permission [P]:** فرم تازهٔ `order-registration` (view، create، update، approve، close) در کاتالوگ.
- **تست:** Proforma دوم برای همان ثبت ⇒ رد؛ شمارهٔ تکراری ⇒ 409؛ ابطال و استفادهٔ دوبارهٔ شماره ⇒ رد؛ قفل کالا؛ Proforma منقضی بدون تأیید ⇒ `trade_proforma_expired_requires_approval`.

### ۳.۷ مجوزهای هر ردیف کالا
- **Domain [P، بر پایهٔ V3.2 §۶]:** `PermitType` و `PermitTypeRequirement` (دادهٔ مرجع)؛ `Permit { CaseId, ImportCaseItemId?, OrderRegistrationId?, PermitTypeCode, Status: NotRequested | Requested | UnderReview | Approved | Rejected | Expired, ReferenceNumber, IssuedOn, ValidUntil }` و رویدادهای آن.
- **قواعد:** رد مجوز پرونده را نمی‌بندد **[A]**؛ مجوز اقلام مختلف مستقل‌اند **[A]**؛ فهرست انواع مجوز و الزامات **[D]** (OD-019).
- **وضعیت:** تا OD-019 حتی Domain خالص ساخته نمی‌شود، چون فهرست بسته وجود ندارد.

### ۳.۸ مدارک پرونده (`TradeDocument`)
- **Domain [P]:** فراداده: `{ Id, TenantId, CompanyId, SubjectType (ImportCase | Proforma | OrderRegistration), SubjectId, DocumentTypeCode, FileName (امن), MimeType, SizeBytes, Sha256, StorageKey, Version, UploadedBy, UploadedAt }`؛ رویدادهای بارگذاری، دریافت و جایگزینی.
- **قواعد:** فایل بیرون از SQL Server **[A]**؛ فرمت‌های PDF، Word، Excel و تصویر **[A]**؛ نگهداری نامحدود **[A]**؛ دسترسی بر پایهٔ دسترسی به پرونده **[A]**؛ ذخیره‌ساز، ظرفیت و Backup فایل **[D]**.
- **API [P]:** `POST /documents` (multipart، سقف اندازه، بررسی امضای نوع فایل، نه فقط پسوند)، `GET /documents/{id}/content` (`Content-Disposition: attachment`، `no-store`)، `GET /import-cases/{id}/documents`.
- **تست:** دسترسی شرکت دیگر ⇒ 404؛ فایل با پسوند جعلی ⇒ رد؛ Hash ذخیره‌شده = Hash محتوا؛ نبود مسیر فایل در پاسخ.

### ۳.۹ طرف‌های تجاری (فروشنده و خریدار)
- **وضعیت:** Party و API آن موجود است **[A]** (D-084، D-119). Proforma فقط به `SellerPartyId` ارجاع می‌دهد و نقش «فروشنده» Party را بررسی می‌کند **[P]**. خریدار همان Company جاری است، مگر مالک خریدار جدا بخواهد **[D]**.
- **UI:** انتخاب فروشنده با جست‌وجوی سمت سرور روی `GET /parties` (D-082) و ایجاد سریع برای دارندهٔ `party.create`.

### ۳.۱۰ تاریخچهٔ عملیات
- **Domain:** رویدادهای نوع‌دار هر Aggregate (`ImportCaseItemChangeEvent`، `ProformaHistoryEvent`، `OrderRegistrationAmendment`، رویدادهای تأیید) با ستون‌های نوع‌دار، نه JSON آزاد **[P]** (domain-design §۲.۲).
- **API [P]:** `GET /import-cases/{id}/timeline`: ادغام فقط‌خواندنی رویدادهای پرونده، Proformaها، ثبت‌سفارش و تأییدها، مرتب با زمان، با شناسهٔ کاربر (نام کاربر از Core جداگانه Resolve می‌شود).
- **UI:** `AuditTimeline` موجود در `components/ui`.

### ۳.۱۱ ارتباط پرونده و Proforma
- **قواعد:** هر Proforma دقیقاً به یک پرونده متصل است و `ImportCaseId` پس از ثبت تغییر نمی‌کند **[A]**؛ چند Proforma در پرونده تا سقف جاری **[A]**؛ Proforma منقضی در شمارش نیست **[A]**؛ Proforma ابطال‌شده در شمارش نیست **[P]**.
- **تست:** انتقال Proforma به پروندهٔ دیگر از API ⇒ رد؛ پروندهٔ شرکت دیگر ⇒ رد.

---

## ۴. طراحی UI و UX

### ۴.۱ ناوبری
زیر گروه «بازرگانی خارجی» در Sidebar (UI-05):

```
بازرگانی خارجی
├─ پرونده‌های واردات      /trade/import-cases
├─ پیش‌فاکتورها           /trade/proformas
├─ ثبت‌سفارش‌ها           /trade/order-registrations
├─ در انتظار تأیید من     /trade/approvals          (فقط با مجوز approve)
├─ طرف‌های تجاری          /trade/parties            (موجود)
├─ کالاها                 /trade/products           (موجود)
└─ تنظیمات بازرگانی       /trade/settings/profile   (فقط مدیر)
```

هر صفحه در Workspace چندتب باز می‌شود و از قرارداد چرخهٔ عمر تب (Clean، Dirty، Saving، Error؛ `lib/formGuard.ts`) پیروی می‌کند.

### ۴.۲ فهرست پرونده‌ها
```
┌──────────────────────────────────────────────────────────────────────────┐
│ پرونده‌های واردات                                     [+ پروندهٔ جدید]   │
│ [جست‌وجو: شماره یا عنوان    ] [وضعیت ▾] [دارای Proforma منقضی ☐]          │
├───────────┬──────────────┬─────────┬────────────┬────────────┬───────────┤
│ شمارهٔ پرونده │ عنوان        │ وضعیت   │ Proforma جاری │ ثبت‌سفارش   │ آخرین تغییر│
├───────────┼──────────────┼─────────┼────────────┼────────────┼───────────┤
│ 1405-021  │ ذرت دامی      │ باز      │ ۱ از ۱      │ دارد        │ ۱۴۰۵/۰۹/۰۸ │
└───────────┴──────────────┴─────────┴────────────┴────────────┴───────────┘
                              صفحه‌بندی سمت سرور
```
- `DataTable` مشترک؛ جست‌وجو و فیلتر سمت سرور؛ وضعیت با `StatusBadge` (متن + آیکون، نه فقط رنگ).
- Empty State: «هنوز پرونده‌ای ثبت نشده است» + دکمهٔ ایجاد فقط با `import-case.create`.

### ۴.۳ صفحهٔ پرونده
```
┌──────────────────────────────────────────────────────────────────────────┐
│ پرونده 1405-021 · ذرت دامی   [باز]        [ویرایش] [بستن پرونده ▾]        │
│ نسخهٔ پروفایل: 3 · ایجاد: ۱۴۰۵/۰۸/۰۱                                        │
├──────────────────────────────────────────────────────────────────────────┤
│ (تب‌ها) کالاها | پیش‌فاکتورها | ثبت‌سفارش | مجوزها | مدارک | تاریخچه        │
├──────────────────────────────────────────────────────────────────────────┤
│ کالاها                                                [+ افزودن کالا]    │
│ ردیف │ کد کالا │ نام کالا   │ HS Code   │ عملیات                         │
│  ۱   │ P-102  │ ذرت دامی  │ 10059010 │ [تعویض] [حذف]                    │
│ ⓘ پس از دریافت شمارهٔ ثبت‌سفارش، تغییر کالا ممکن نیست.                    │
└──────────────────────────────────────────────────────────────────────────┘
```
- تب‌های داخلی با `ui/Tabs` (جدا از تب‌های Workspace؛ UI-09).
- تعویض یا حذف کالا: `ConfirmDialog` با فیلد دلیل الزامی.
- پس از ثبت‌سفارش: دکمه‌ها پنهان و پیام فقط‌خواندنی نمایش داده می‌شود.

### ۴.۴ فرم Proforma (ایجاد و Revision)
بخش‌ها با `FormSection` و فرم دوستونه در دسکتاپ، تک‌ستونه در موبایل:

1. **هویت:** پرونده (فقط‌خواندنی وقتی از صفحهٔ پرونده باز شود)، شمارهٔ Proforma، فروشنده (`SearchableCombobox` با جست‌وجوی سمت سرور و ایجاد سریع)، تاریخ Proforma (`JalaliDateField`)، تاریخ اعتبار.
2. **شرایط تجاری:** ارز، Incoterm (فقط فهرست مجاز شرکت)، کشور مبدأ، بندر بارگیری و تخلیه، روش پرداخت.
3. **ردیف‌های کالا:** جدول قابل ویرایش: کالا (جست‌وجو با کد یا نام)، HS Code (نمایش از کالا)، مقدار، واحد، فی، مبلغ ردیف. جمع ردیف‌ها در پایین جدول با ارز Revision.
4. **مبالغ:** مبلغ کل، مبلغ محموله، کرایه حمل (مستقل؛ بدون فرمول حدسی). اگر جمع ردیف‌ها با مبلغ کل متفاوت است، هشدار نمایشی (نه خطا) تا فرمول تصمیم شود.
5. **برنامهٔ پرداخت:** جدول مراحل؛ جمع درصد زنده؛ نوع سررسید با سه گزینه و فیلدهای وابسته.
6. **دلیل تغییر** (فقط در Revision؛ الزامی).

رفتارها: دکمهٔ ذخیره در `Saving` غیرفعال (جلوگیری از ارسال دوباره)؛ خطای سرور روی فیلد مربوط؛ Dirty بستن تب را با `ProblemTabsDialog` نگه می‌دارد؛ خطای 409 هم‌زمانی پیام «این پیش‌فاکتور در این فاصله تغییر کرده است» با دکمهٔ «بارگذاری دوباره» بدون از دست رفتن ورودی.

### ۴.۵ صفحهٔ Proforma و نمایش Revision
```
┌──────────────────────────────────────────────────────────────────────────┐
│ پیش‌فاکتور PI-7781 · فروشنده: ABC Trading   [جاری · معتبر تا ۱۴۰۵/۱۰/۰۵]  │
│ Revision 3 از 3 [▾ انتخاب Revision]   [مقایسه با Revision قبلی]            │
│ [Revision جدید] [تغییر اعتبار] [ثبت‌سفارش] [ابطال]                        │
├──────────────────────────────────────────────────────────────────────────┤
│ (تب‌ها) خلاصه | ردیف‌ها | برنامهٔ پرداخت | تاریخچه                           │
└──────────────────────────────────────────────────────────────────────────┘
```
- وضعیت اعتبار مشتق از سرور: «معتبر تا …»، «منقضی از …» (Badge با متن).
- Revision قدیمی کاملاً فقط‌خواندنی با نوار «شما Revision 2 را می‌بینید؛ Revision جاری 3 است».
- مقایسه: جدول دوستونه «قبلی/جدید» فقط برای فیلدهای تغییرکرده، با علامت افزوده/حذف‌شده برای ردیف‌ها.

### ۴.۶ تغییر اعتبار و تأیید دوم
- **درخواست‌کننده:** Dialog با تاریخ جدید، دلیل الزامی و پیام: «این تغییر پس از تأیید کاربر دیگر اعمال می‌شود.» اگر Proforma منقضی است و پرونده به سقف رسیده، سرور `trade_proforma_cap_reached` برمی‌گرداند و UI توضیح می‌دهد: «پرونده به سقف پیش‌فاکتورهای جاری رسیده است؛ تأیید دوم این محدودیت را برنمی‌دارد.»
- **تأییدکننده:** صفحهٔ «در انتظار تأیید من» با `DataTable`: موضوع، درخواست‌کننده، تاریخ، خلاصهٔ تغییر (قبلی ← جدید)، دلیل. دکمه‌های «تأیید» و «رد» (رد با دلیل الزامی) در `ConfirmDialog`. درخواست خودِ کاربر در این فهرست نمی‌آید.
- پس از تصمیم، رویداد در تب تاریخچه با نام هر دو کاربر دیده می‌شود.

### ۴.۷ تاریخچه
`AuditTimeline`: هر رویداد با آیکون نوع، عنوان فارسی، کاربر، زمان (تاریخ جلالی + ساعت تهران)، و جزئیات (قبلی ← جدید، دلیل). فیلتر بر اساس نوع رویداد.

### ۴.۸ وضعیت‌های UI (همهٔ صفحات)
| وضعیت | رفتار |
|---|---|
| Loading | اسکلت جدول یا فرم؛ بدون جابه‌جایی چیدمان |
| Empty | پیام فارسی + اقدام بعدی فقط اگر مجوز هست |
| Error | `Feedback` با پیام فارسی و «تلاش دوباره»؛ جزئیات فنی نمایش داده نمی‌شود |
| Validation Error | خطا کنار فیلد + خلاصه در بالای فرم با پرش به فیلد |
| Saving | دکمه غیرفعال با متن «در حال ذخیره…» |
| Success | پیام موفقیت و بازگشت به صفحهٔ مشاهده |
| Dirty | نشانگر تب و محافظت خروج (`formGuard`) |
| Permission Denied | `BlockedAccess`؛ دکمهٔ بدون مجوز نمایش داده نمی‌شود (UI-12) |
| Read Only | Revision قدیمی، پروندهٔ بسته، کالای قفل‌شده: فیلدها فقط‌خواندنی با توضیح علت |

### ۴.۹ استاندارد اجرا
React + TypeScript strict + Tailwind و کامپوننت‌های مشترک `components/ui` (`DataTable`، `FormField`، `FormSection`، `SearchableCombobox`، `JalaliDateField`، `ConfirmDialog`، `StatusBadge`، `AuditTimeline`، `Tabs`). بدون CDN و بدون کتابخانهٔ تازه بدون ADR (D-049، D-050). متن‌ها در ماژول متنی هم‌جوار فیچر (UI-02). ویژگی‌های منطقی RTL. Screenshot واقعی در هر PR UI.

---

## ۵. ترتیب PRها پس از بسته شدن گیت‌ها

| # | PR | پیش‌نیاز |
|---|---|---|
| 0 | انتخاب شرکت بدون دوره (N-5b) | تصمیم N-5b؛ بدون Schema |
| 1 | Domain خالص Proforma و Revision | A-1 |
| 2 | Domain خالص پرونده و کالاها | — (امروز مجاز؛ OnHold کنار گذاشته شود) |
| 3 | Persistence پروفایل و پرونده + API + HTTP و SQL Server | G0، G4، G5، گام‌های ۱ تا ۳ D-121 |
| 4 | UI پرونده | PR 3 |
| 5 | Persistence و API Proforma (سقف جاری تراکنشی، معیار ۹ D-123) | PR 3، A-1، A-3 |
| 6 | UI Proforma و Revision | PR 5 |
| 7 | تأیید دوم (درخواست، صندوق تأیید) | PR 5، نقش تأییدکننده |
| 8 | ثبت‌سفارش (API + UI) | PR 5، فرم کاتالوگ `order-registration` |
| 9 | مدارک | ذخیره‌ساز فایل |
| 10 | مجوزها | OD-019 |

هر PR: تست Unit، Integration روی SQL Server واقعی، HTTP امنیتی (401، 403، 404 شرکت دیگر، شناسهٔ جعلی، CSRF)، Regression، Screenshot برای UI.

## ۶. باز می‌ماند
~~A-1، A-2، A-3، P-5~~ **بسته شد (D-139، 2026-12-07):** A-1 تاریخ اعتبار فقط روی Revision؛ A-2 تمدید/کاهش اعتبار مجاز و تغییر پس از نهایی‌شدن Revision تازه می‌سازد (دلیل الزامی)؛ A-3 ویرایش Draft در همان Revision و تغییر شرایط تجاری پس از نهایی‌شدن Revision تازه؛ P-5 ثبت‌سفارش به `BasedOnProformaRevisionId`ِ دقیق و تغییرناپذیر. پیاده‌سازی Domain/Persistence/API/UI در شاخهٔ S3-3 انجام شد؛ تست Integration روی SQL Server و کنترل هم‌زمانی سقف (معیار ۹ D-123) در 2026-12-08 انجام شد؛ تأیید دوم (PR ۷) باز است. سایر موارد باز: OD-001، OD-010، OD-019، فهرست رویدادهای سررسید، روز تقویمی یا کاری، نقش تأییدکنندهٔ دوم، قالب HS Code، قالب مدرک پروندهٔ جایگزین، ذخیره‌ساز فایل، خریدار جدا از Company، G0، G4، G5، G6 و N-5b.
