# قرارداد API تحویل فرمان عملیاتی Vendor (Customer)

- **وضعیت:** `Accepted` (معنای پاسخ، تأیید مالک ۲۰۲۶-۱۲-۰۴). فقط مرحلهٔ ۱ (ثبت) پیاده شده است (وضعیت شاهد طبق D-134 و CI همان PR)؛ اجرای Lock/Unlock (مرحلهٔ ۲) و ACK (مرحلهٔ ۳) `NotImplemented`.
- **تصمیم مرجع:** D-134 در [`../DECISIONS.md`](../DECISIONS.md)؛ قرارداد پیام امضاشده: D-131.
- **کد:** `Server/Api/ApiEndpoints.cs` (`ApplyVendorCommandAsync`)، `Server/Infrastructure/VendorCommands/`.

## `POST /api/v1/licensing/vendor-commands/apply`

نام `apply` فقط نام نقطهٔ تحویل است و ادعای اجرای فرمان نیست.

| موضوع | قرارداد |
|---|---|
| دسترسی | نشست Cookie با حساب زیرساخت (`AccountKind=Infrastructure`) |
| Anti-forgery | الزامی (هدر `X-XSRF-TOKEN`) |
| Rate limit | سیاست `api-sensitive`؛ عبور از سقف → 429 |
| فعال‌سازی | `Provisioning:VendorCommands:Enabled`، پیش‌فرض `false` |
| Cache | `Cache-Control: no-store` برای پاسخ‌هایی که handler پس از پذیرش Anti-forgery می‌سازد |
| بدنه | پاکت امضاشدهٔ D-131: `formatVersion`، `keyId`، `algorithm`، `payloadJson`، `signatureBase64` |

## پاسخ موفق (200)

```json
{ "applied": false, "replayed": false }
```

- **200 یعنی فرمان با موفقیت ثبت شده است**، نه اینکه Lock/Unlock اجرا شده است.
- `applied`: در مرحلهٔ ۱ الزاماً `false` است، هم در تحویل اولیه و هم در Replay.
- `replayed`: فقط می‌گوید این تحویل تکرار فرمانی است که قبلاً ثبت شده (`true`) یا تحویل نخست آن (`false`)؛ دربارهٔ اجرا چیزی نمی‌گوید. تحویل مجدد کاملاً یکسان، حتی پس از انقضای فرمان، `replayed=true` می‌گیرد، به شرط آنکه کلید امضا هنوز معتمد و لغونشده باشد.
- مصرف‌کنندهٔ API نباید از 200، `replayed` یا وجود فرمان ثبت‌شده وضعیت قفل را نتیجه بگیرد.

## وضعیت ذخیره‌شده

| وضعیت | معنا |
|---|---|
| `Validated` | فرمان احراز، اعتبارسنجی و ثبت شده و هنوز اجرا نشده؛ `AppliedAtUtc` تهی است. رخداد Audit: `VendorCommandRecorded` |
| `Applied` | فقط پس از اجرای واقعی اثر فرمان در مرحلهٔ ۲، همراه `AppliedAtUtc`؛ مرحلهٔ ۱ هرگز آن را نمی‌نویسد |

وضعیت واقعی قفل نصب یا شرکت از فرمان‌های `Validated` استخراج نمی‌شود.

## خطاها

پاسخ‌های خطای handler `application/problem+json` هستند و کد پایدار در `detail` می‌آید؛ 429 نیز `problem+json` است. 401/403 احراز و 400 ناشی از بدنهٔ نامعتبر کد پایدار ندارند. فرمان ردشده ذخیره نمی‌شود و `sequence` مصرف نمی‌کند.

| HTTP | `detail` |
|---|---|
| 400 | `vendor_command_envelope_invalid`، `vendor_command_signature_invalid`، `vendor_command_trusted_key_invalid`، `vendor_command_payload_invalid`، `vendor_command_payload_noncanonical`؛ همچنین Anti-forgery یا بدنهٔ نامعتبر (بدون کد) |
| 401 / 403 | ناشناس / حساب غیرزیرساخت |
| 403 | `vendor_command_expired`، `vendor_command_binding_mismatch` (نصب یا مشتری دیگر، نبود هویت نصب `Current` در دیتابیس، Tenant ناموجود یا غیرفعال، `companyReference` بدون نگاشت، یا همان `commandId` با محتوای متفاوت) |
| 409 | `vendor_command_sequence_invalid`، `vendor_command_replay_detected`، `vendor_command_consumer_busy`، `vendor_command_persistence_conflict` |
| 429 | سقف نرخ |
| 503 | `vendor_command_consumer_not_configured` (خاموش، یا `InstallationId` پیکربندی‌نشده/نامعتبر). `vendor_command_internal_error` نیز به 503 نگاشت شده ولی اکنون تولید نمی‌شود |

`vendor_command_consumer_busy` و `vendor_command_persistence_conflict` نتیجهٔ نهایی نیستند و همان پاکت دوباره قابل تحویل است.
