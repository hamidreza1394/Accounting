# قرارداد API تحویل فرمان عملیاتی Vendor (Customer)

- **وضعیت:** پیاده‌سازی شده و opt-in است. ثبت record-only (D-134) حفظ شده؛ اجرای واقعی Lock/Unlock و تولید ACK v2 فقط با `Provisioning:VendorCommands:ExecuteCommands=true` فعال می‌شوند. هر دو سوئیچ `Enabled` و `ExecuteCommands` به‌طور پیش‌فرض `false` هستند؛ این قرارداد به‌معنای فعال‌سازی محیطی نیست.
- **تصمیم مرجع:** D-134 در [`../DECISIONS.md`](../DECISIONS.md)؛ قرارداد پیام امضاشده: D-131.
- **کد:** `Server/Api/ApiEndpoints.cs` (`ApplyVendorCommandAsync`)، `Server/Infrastructure/VendorCommands/`.

## `POST /api/v1/licensing/vendor-commands/apply`

نام `apply` فقط نام نقطهٔ تحویل است و ادعای اجرای فرمان نیست.

| موضوع | قرارداد |
|---|---|
| دسترسی | نشست Cookie با حساب زیرساخت (`AccountKind=Infrastructure`) |
| Anti-forgery | الزامی (هدر `X-XSRF-TOKEN`) |
| Rate limit | سیاست `api-sensitive`؛ عبور از سقف → 429 |
| فعال‌سازی | `Provisioning:VendorCommands:Enabled` و `Provisioning:VendorCommands:ExecuteCommands`، هر دو پیش‌فرض `false`؛ اولی مصرف‌کننده را روشن می‌کند و دومی اجرای واقعی/ACK v2 و enforcement قفل را فعال می‌کند |
| Cache | `Cache-Control: no-store` برای پاسخ‌هایی که handler پس از پذیرش Anti-forgery می‌سازد |
| بدنه | پاکت امضاشدهٔ D-131: `formatVersion`، `keyId`، `algorithm`، `payloadJson`، `signatureBase64` |

## پاسخ موفق (200)

در حالت record-only (`Enabled=true`, `ExecuteCommands=false`):

```json
{ "applied": false, "replayed": false }
```

با اجرای واقعی (`Enabled=true`, `ExecuteCommands=true`)، پاسخ موفق شامل وضعیت ثبت‌شده و ACK احتمالی نیز هست:

```json
{
  "applied": true,
  "replayed": false,
  "state": "Applied",
  "acknowledgement": {
    "formatVersion": 2,
    "keyId": "customer-ack-v1",
    "algorithm": "ECDSA-P256-SHA256",
    "acknowledgementJson": "<canonical ACK v2 JSON>",
    "signatureBase64": "<base64 signature>"
  }
}
```

- در record-only، `applied` همیشه `false` است؛ موفقیت یعنی پاکت ثبت شده، نه اجرای Lock/Unlock.
- در اجرای واقعی، `applied=true` فقط پس از commit شدن اثر فرمان و وضعیت `Applied` برمی‌گردد. در Replay، پاسخ از وضعیت ذخیره‌شده خبر می‌دهد و اثر را دوباره اجرا نمی‌کند. اگر امضاکنندهٔ ACK در دسترس نباشد، `acknowledgement` می‌تواند `null` باشد؛ پیش از staging باید امضاکننده و trust آماده باشند.
- `replayed` فقط نشان‌دهندهٔ تحویل یکسانِ قبلی (`true`) یا نخستین تحویل (`false`) است. تحویل مجدد کاملاً یکسان، حتی پس از انقضای فرمان، پاسخ ذخیره‌شده را می‌دهد مشروط بر اینکه کلید امضا هنوز معتمد و لغونشده باشد.
- فرمان record-only که با `State=Validated` ذخیره شده، با Replay پس از روشن‌کردن execution به `Applied` ارتقا نمی‌یابد؛ برای اجرای واقعی فرمان جدید با sequence بالاتر لازم است.
- مصرف‌کننده نباید از HTTP 200، `replayed` یا وجود فرمان ذخیره‌شده به‌تنهایی وضعیت قفل را نتیجه بگیرد.

## وضعیت ذخیره‌شده

| وضعیت | معنا |
|---|---|
| `Validated` | فرمان احراز، اعتبارسنجی و ثبت شده و هنوز اجرا نشده؛ `AppliedAtUtc` تهی است. رخداد Audit: `VendorCommandRecorded` |
| `Applied` | اثر واقعی Lock/Unlock با موفقیت commit شده و `AppliedAtUtc` ثبت شده است. |
| `Failed` | تلاش اجرای واقعی شکست خورده است؛ این وضعیت Lock محسوب نمی‌شود و تحت شرایط retry می‌تواند دوباره پردازش شود. |

وضعیت واقعی قفل نصب یا شرکت فقط از فرمان‌های `Applied` استخراج می‌شود؛ فرمان‌های `Validated` اثر کنترلی ندارند. در record-only، فرمان دارای `LicenseId` به `InstalledLicenses` bind نمی‌شود؛ بررسی نصب و حداقل `LicenseSequence` فقط هنگام اجرای واقعی انجام می‌شود و فقط ردیف `Current` نصب‌شده را می‌پذیرد (ردیف `Superseded` فقط تاریخچهٔ حسابرسی است و هرگز مجوز اجرا نمی‌دهد).

`GET /api/v1/licensing/vendor-commands/status` در JSON برای هر فرمان `state` (از property کدی `State`) را می‌دهد و فیلد `applied` را در فهرست وضعیت ندارد. `applied` در پاسخ `POST .../apply` است؛ برای مشاهدهٔ `state` و نتیجهٔ apply، پاسخ هر endpoint را جداگانه بررسی کنید.

## خطاها

پاسخ‌های خطای handler `application/problem+json` هستند و کد پایدار در `detail` می‌آید؛ 429 نیز `problem+json` است. 401/403 احراز و 400 ناشی از بدنهٔ نامعتبر کد پایدار ندارند. فرمان ردشده ذخیره نمی‌شود و `sequence` مصرف نمی‌کند.

| HTTP | `detail` |
|---|---|
| 400 | `vendor_command_envelope_invalid`، `vendor_command_signature_invalid`، `vendor_command_trusted_key_invalid`، `vendor_command_payload_invalid`، `vendor_command_payload_noncanonical`؛ همچنین Anti-forgery یا بدنهٔ نامعتبر (بدون کد) |
| 401 / 403 | ناشناس / حساب غیرزیرساخت |
| 403 | `vendor_command_expired`، `vendor_command_binding_mismatch` (نصب یا مشتری دیگر، نبود هویت نصب `Current` در دیتابیس، Tenant ناموجود/غیرفعال، `companyReference` بدون نگاشت، محتوای متفاوت برای همان `commandId`؛ یا، در execution، نبود ردیف `Current` با همان `LicenseId` یا `LicenseSequence` کافی) |
| 409 | `vendor_command_sequence_invalid`، `vendor_command_replay_detected`، `vendor_command_consumer_busy`، `vendor_command_persistence_conflict` |
| 429 | سقف نرخ |
| 503 | `vendor_command_consumer_not_configured` (خاموش، یا `InstallationId` پیکربندی‌نشده/نامعتبر)، `vendor_command_apply_failed` (اثر اجرایی ناموفق). `vendor_command_internal_error` نیز به 503 نگاشت شده ولی در مسیر عادی فعلی تولید نمی‌شود |

`vendor_command_consumer_busy` و `vendor_command_persistence_conflict` نتیجهٔ نهایی نیستند و همان پاکت دوباره قابل تحویل است.
