# گزارش جاری مأموریت تکمیل نهایی Vendor

تاریخ: 2026-12-09 — Issue [#929](https://github.com/hamidreza1394/Accounting/issues/929).

> **این گزارش نهاییِ موفقیت مأموریت نیست.** فقط مرحله صفر تحویل شده/در مسیر بررسی است؛ مراحل ۱–۹ اجرا نشده‌اند. Vendor آماده انتشار اعلام نمی‌شود. مرجع تفصیلی وضعیت، وابستگی‌ها و معیار پذیرش: [VENDOR_FINAL_COMPLETION_MATRIX.md](../VENDOR_FINAL_COMPLETION_MATRIX.md).

## وضعیت مرحله‌ها و تحویل Git

| مرحله | وضعیت این مأموریت | PR / Commit / CI |
|---|---|---|
| ۰ — ممیزی | ممیزی کد، تاریخچه، Issue، Migration و baseline محلی انجام شد؛ پذیرش PR تابع CI است | [PR #930](https://github.com/hamidreza1394/Accounting/pull/930)، OPEN؛ Commit محتوای ممیزی `e63382da3342210835994f94f3418f1f43673eee`؛ شاخه `arena/07f9a300-accounting`؛ ثبت شناسه‌ها در Commit مستنداتی بعدی |
| ۱ — Licensing V3 | شروع نشده / Blocked | PR جدید ندارد؛ #923/#925 شواهد قبلی‌اند، نه PR مرحله ۱ این مأموریت؛ گیت V3 و آمادگی Customer باز نشده‌اند |
| ۲ — Provisioning | شروع نشده؛ وابسته به خروج مرحله ۱ | PR جدید ندارد؛ Wizard/ACK موجود بازسازی نمی‌شود |
| ۳ — Amendment | شروع نشده؛ تصمیم کاهش/Deployment لازم است | PR جدید ندارد |
| ۴ — Security/Audit | شروع نشده؛ sink مستقل Production تعیین/provision نشده | PR جدید ندارد |
| ۵ — Signing/Revocation | شروع نشده؛ عملیات هدف Not Verified | PR جدید ندارد |
| ۶ — Usage/Commands | شروع نشده؛ Usage اجرایی و سیاست session cap باقی است | PR جدید ندارد؛ #889 به نام این مأموریت دوباره تحویل نمی‌شود |
| ۷ — Deployment | شروع نشده؛ دسترسی/مجوز Staging لازم است | PR جدید ندارد |
| ۸ — UX | شروع نشده؛ browser واقعی همه مسیرها اجرا نشده | PR جدید ندارد |
| ۹ — تست/رفع regression نهایی | شروع نشده | PR جدید ندارد؛ این گزارش جای PR کد/تست نهایی نیست |

محدودیت شاخه: این نشست فقط شاخه ثابت بالا را مجاز می‌داند؛ ساخت/تعویض شاخه برای مراحل مستقل ممکن نیست. پس از تحویل مرحله صفر، ادامه با نشست دارای شاخه مجاز مستقل و رفع پیش‌نیازهای مرحله ۱ لازم است. هیچ Merge یا push روی main انجام نمی‌شود.

## وضعیت قابلیت‌ها

| گروه | وضعیت واقعی مبنا و مسئله باقی‌مانده |
|---|---|
| Licensing V3 | مدل Subject/Company، Draft، validator، Snapshot و Revision پیاده شده؛ صدور واقعی `customer_enforcement_not_ready`؛ Customer runtime تنها v1/v2 می‌پذیرد |
| حقیقی بدون Company | خرید/Draft بدون Company موجود؛ Runtime مستقل حسابداری/AccountingScope تکمیل نشده؛ تصمیم‌های OD-34/35 و گذار Core مستقل لازم است |
| Provisioning | Wizard هشت‌مرحله‌ای و signed package/ACK موجود؛ v5 gate بسته؛ trust/bootstrap/شبکه و شواهد Staging باقی است |
| Amendment | درخواست/تحویل/ACK موجود؛ V3 پشت گیت؛ کاهش حق و تغییر Deployment عمداً رد می‌شود و مسیر مصوب جدید می‌خواهد |
| امنیت | MFA/TOTP/Passkey/Recovery/Session/Permission و Audit chain موجود؛ آزمون عملیاتی و sink مستقل #107 باقی است |
| امضا/ابطال | CNG مرکزی و مسیر Snapshot ابطال موجود؛ Key Ceremony، ACL، trust، rotation و recovery واقعی Not Verified؛ CNG مرکزی نیاز اجباری HSM خارجی ندارد |
| فرمان عملیاتی | برش Lock/Unlock و ACK در #889 ادغام شده؛ بازسازی نشده؛ دو میزبان واقعی Staging Not Verified |
| Usage | قرارداد signed report موجود؛ collector/intake/persistence/dashboard مصرف واقعی در مسیرهای بررسی‌شده یافت نشد؛ metrics Vendor مصرف Customer نیست |
| سقف نشست | MaxConcurrentSessions قرارداد ساختاری دارد؛ با MaxUsers مستقل و enforcement آن پیاده نشده |
| استقرار | Schema guard، CLI، Windows Service hosting و package guard موجود؛ نصب/backup/restore/دو میزبان واقعی تأیید نشده |
| UX | React فارسی RTL و تست کامپوننت موجود؛ شواهد مرورگر قبلی محدود به API fixture است؛ پذیرش جامع live-backend باقی است |

## مبنا و شواهد CI قبلی

- `origin/main` = `d5f78127059758347f1e303583ffd86d4c91df61`؛ ۱۲/۱۲ Check Run موفق: [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/48224339193)، [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/48224339322)، [CodeQL](https://github.com/hamidreza1394/Accounting/actions/runs/48224338828).
- آخرین Vendor CI کد مرتبط: [48163771180](https://github.com/hamidreza1394/Accounting/actions/runs/48163771180)، روی `570407e00b0159d42f5e0e38c5438470a03fab4b`؛ همراه سایر workflowها ۱۷/۱۷ Check Run موفق. Vendor CI روی SHA مستنداتی main اجرا نشده، چون path-filter دارد.
- PRهای بررسی‌شده: [#889](https://github.com/hamidreza1394/Accounting/pull/889)، [#923](https://github.com/hamidreza1394/Accounting/pull/923)، [#925](https://github.com/hamidreza1394/Accounting/pull/925)، [#927](https://github.com/hamidreza1394/Accounting/pull/927)، همگی MERGED.
- Required statusها از API rules خوانده شد: `secret-scan`، `client`، `build-and-test`، `publish-scripts`. هیچ تنظیم CI/Required Status تغییر نکرد.

## CI و بازبینی PR مرحله صفر

- PR مستقل این مرحله: [#930](https://github.com/hamidreza1394/Accounting/pull/930)، متصل به #929؛ هیچ PR مرحله بعد ایجاد نشد.
- نخستین اجرای CI روی Commit ممیزی `e63382d` آغاز شد: [.NET CI 48232992459](https://github.com/hamidreza1394/Accounting/actions/runs/48232992459)، [Semgrep 48232992458](https://github.com/hamidreza1394/Accounting/actions/runs/48232992458)، [CodeQL 48232989605](https://github.com/hamidreza1394/Accounting/actions/runs/48232989605).
- اجراهای نخست بالا با push ثبت شناسه‌ها superseded شدند؛ نتیجه آن‌ها به HEAD جدید نسبت داده نمی‌شود.
- **نتیجه مشاهده‌شده روی `481435eb1bc72e56525bf50a90577f804642fa72`: هر چهار check الزامی و هر ۱۲ job در GitHub Actions موفق شدند**؛ [.NET CI 48233050850](https://github.com/hamidreza1394/Accounting/actions/runs/48233050850) شامل Build/Test، migration/model guard، Linux/Windows publish و E2E؛ [Semgrep 48233050921](https://github.com/hamidreza1394/Accounting/actions/runs/48233050921)؛ [CodeQL 48233045814](https://github.com/hamidreza1394/Accounting/actions/runs/48233045814). همراه CodeQL aggregate، Semgrep OSS و CodeRabbit، خروجی `gh pr checks 930` در این مشاهده ۱۵ check موفق داشت.
- نتیجه Backend job: **۲۸۸۴ total، ۲۸۷۶ succeeded، صفر failed، ۸ skipped**. این ۸ مورد موفق حساب نمی‌شوند. دریافت full log به مقصد storage خارج allowlist محیط redirect و ناموفق شد؛ annotation رسمی GitHub تعداد را تأیید می‌کند، اما دلیل تک‌به‌تک Skipها در این نشست **Not Verified** است؛ از حدس «همه پلتفرمی‌اند» خودداری شد. بررسی log/TRX توسط محیط دارای دسترسی پیش از پذیرش انتشار لازم است. هیچ Skip در این PR اضافه نشد.
- هشدارهای analyzer موجود در CI شامل IDE0011، CA1720، CA1850، CA1304/CA1305/CA1311 و nullable در `Licensing.Contracts/StructuralValidation.cs:168` هستند؛ فایل‌های مربوط در این PR تغییر نکردند. مورد nullable بازبینی شد: مسیر `Add` بعد از موفقیت `IsValidCompanyReference` است که null را رد می‌کند، ولی قرارداد flow annotation ندارد؛ بدون ادعای اصلاح، برای مرحله ۹ ثبت شد. هشدارهای culture/hash/style نیز در مرحله ۹ متناسب با دامنه بررسی شوند؛ تحلیل‌گر خاموش نشد.
- ثبت این نتیجه و یافته بازبینی در Commit صرفاً مستنداتی بعدی، CI را دوباره روی HEAD تازه راه می‌اندازد؛ نتیجه بالا **فقط برای SHA تصریح‌شده** است. تعیین تکلیف HEAD آخر پیش از پایان نشست از GitHub دنبال می‌شود و در PR/تحویل نهایی با SHA ثبت خواهد شد.
- Vendor CI طبق path filter برای diff صرفاً مستنداتی اجرا نمی‌شود؛ workflow/required checks برای وادارکردن اجرا دست‌کاری نشد. هیچ تأیید مستقل انسانی یا مجوز Merge ادعا نمی‌شود.

## تست‌ها و Build اجراشده در این نشست

| بررسی | نتیجه |
|---|---|
| نصب locked وابستگی Vendor.Web | موفق؛ `npm ci --no-fund --no-audit` |
| TypeScript | `npm run typecheck` موفق |
| Component/Unit frontend | `npm test`: **۴۰۲/۴۰۲ موفق در ۳۶ فایل** |
| Frontend production bundling | `npm exec vite build -- --outDir /tmp/vendor-audit/web-build` موفق؛ بدون تغییر دارایی‌های tracked |
| Runtime dependency audit | `npm audit --omit=dev --audit-level=high`: صفر vulnerability گزارش‌شده در این scope |
| Local static assets | `python3 scripts/check_static_assets.py` موفق |
| Publish guard fixtures | `python3 -m unittest discover -s Vendor/deploy/windows/tests -p 'test_*.py' -v`: **۴۸/۴۸ موفق** |
| Migration inventory ایستا | ۲۳ Migration Vendor؛ همه Designer دارند؛ نام تکراری CreateTable در Upهای استخراج‌شده پیدا نشد؛ اجرای SQL/model validation تازه نیست |
| .NET restore/build/test، EF CLI، SQL Server، CNG/PowerShell | اجرا نشده؛ ابزار/محیط محلی موجود نیست؛ به CI قبلی به‌عنوان اجرای محلی استناد نمی‌شود |
| Browser E2E/Screenshot تازه | اجرا نشده؛ مرحله صفر فقط ممیزی است و هیچ صفحه تغییر نکرد؛ تصاویر #923/#927 سابقه‌اند، نه Screenshot این مأموریت |

هشدارهای baseline: React `act(...)` و jsdom navigation/canvas چاپ شدند؛ با وجود موفقیت تست، در مرحله UX/Regression باید ریشه‌یابی شوند. هیچ warning خاموش، assertion ضعیف یا تست حذف نشد. Vendor.Web فعلاً lint script ندارد؛ اجرای lint ادعا نمی‌شود.

## مشکلات حل‌شده در این تحویل

- تشخیص و تفکیک کدهای موجود از کار باقی‌مانده؛ جلوگیری از ساخت مجدد Operational Commands، Subject/Revision و Wizard.
- اصلاح برداشت از وضعیت PRهای ادغام‌شده و متن تاریخی Issueهای signer/maker-checker.
- ثبت اختلاف درخواست کاهش/Deployment با invariant فعلی و وابستگی مستقیم صدور V3 به Customer enforcement.
- تفکیک CI موفق، کد موجود، تست local، تست مرورگر fixture و تأیید واقعی Production.
- یافته CodeRabbit درباره جاافتادن هشدار batching اسکریپت Migration با `Vendor/README.md:263–268` و کد Migration تطبیق داده شد؛ خطای تاریخی SQL Server 2022 با `IssuedSequence`، مسیر دستی کنترل‌شده و الزامات backup/تأیید مالک به ماتریس اضافه شد. هیچ اجرای SQL تازه یا رفع باگ runtime ادعا نمی‌شود.
- هیچ باگ runtime در مرحله صفر اصلاح نشده؛ مشکلات بالا از جنس ممیزی و جلوگیری از تحویل نادرست‌اند.

## مشکلات باقی‌مانده، وابستگی‌های Customer و عملیات

1. **شاخه مستقل مرحله بعد** در نشست مجاز؛ این شاخه فقط PR مرحله صفر را حمل می‌کند.
2. **Customer V3 parser/resolver/module-feature enforcement** و آزمون/rollout مصوب؛ بازکردن گیت بدون شواهد ممنوع.
3. **Individual AccountingScope و OD-34/35**؛ تغییر Core/Trade خارج از PR Vendor و نیازمند طرح مستقل.
4. **#235/#392/#394/#396:** trust distribution، bootstrap، فعال‌سازی/sync و اجرای شبکه‌ای واقعی با ACK؛ v5 gate حفظ شود.
5. **#107:** مقصد مستقل Audit با credential، retention و failure domain مستقل، alerting و recovery drill.
6. **#236:** Windows target، service identity/ACL، CNG ceremony، validity، rotation/overlap/recovery؛ بدون Secret در repository/CI/chat.
7. **Usage/session policy:** collector و intake واقعی، persistence و UI، بدون داده جعلی یا ادغام session cap با user cap.
8. **#768:** دو میزبان Staging، backup/restore، SQL/schema و Windows Service واقعی؛ DB اصلی Customer/Production بدون مجوز تغییر نکند.
9. **SQL script و CI debt:** شکست مستند اجرای script در Migration `20261128161909`، دلیل دقیق هشت Skip و warningهای analyzer؛ جزئیات در بخش CI و بخش ۳ ماتریس. موفقیت `database update`/CI مجوز نادیده‌گرفتن شکست مسیر script نیست.

## وضعیت Staging / Production / Not Verified

- **Staging: Not Verified**؛ هیچ نصب Windows، آزمون دو ماشین، TLS واقعی، ceremony یا restore drill در این نشست اجرا نشد.
- **Production: Not Ready / Not Verified**؛ نه deployment، نه تغییر تنظیم، نه Migration، نه کلید واقعی، نه فعال‌سازی gate انجام شد.
- **Not Verified:** وضعیت Schema نصب واقعی، Service Identity/ACL، Data Protection durable، Backup/Restore، rotation/compromise، retention sink مستقل، Customer v3 runtime، browser E2E با Backend واقعی.
- **امنیت و داده:** diff این مرحله فقط مستندات است؛ هیچ API، Entity، Schema، Migration، Permission، کلید، secret یا فایل داده مشتری تغییر نمی‌کند.

## اقدام بعدی

ابتدا PR مرحله صفر و چهار check اجباری آن تعیین تکلیف شوند. سپس در شاخه مجاز مستقل، مرحله ۱ از همین ماتریس آغاز شود؛ پیش از تغییر، main/PR/Issue و مالکیت فایل دوباره بررسی گردد. رفع blockerهای rollout/قرارداد/زیرساخت با تصمیم و شواهد مالک لازم است، نه تأیید دوباره برای فعالیت‌های عادی داخل دامنه. پذیرش PR ممیزی به معنی بستن Issueهای عملیاتی یا تکمیل کل مأموریت نیست.

## ادامه اجرایی — به‌روزرسانی پس از ادغام #930

وضعیت جدول بالای این سند، تصویر زمان ممیزی مرحله صفر است و «مراحل ۱–۹ اجرا نشده‌اند» دیگر به‌عنوان وضعیت زنده خوانده نشود. PR #930 ادغام شده؛ نشست فعلی روی شاخه مجاز و active `arena/afecdde9-accounting` از مبنای `ba5e2f5f81e829d8bc2959e94d0559429e754bf2` کار می‌کند. PR #931 باز و دست‌نخورده است.

قاعدهٔ جاری: وابستگی V3 Customer فقط صدور/مصرف و اعمال واقعی entitlement V3 را متوقف می‌کند. کارهای Provisioning/Wizard، Amendment موجود، Security/Audit code، Signing validation، قرارداد Usage، استقرار CI، UX و Regression که به آن وابسته نیستند باید پیش بروند؛ ترتیب مراحل مجوز متوقف‌کردن کار مستقل نیست. breakdown عملیاتی هر مرحله و مرز آن با blockerها در بخش ۸ `VENDOR_FINAL_COMPLETION_MATRIX.md` آمده است.

### تغییر واقعی و تست این ادامه

- **مرحله ۸ (بخشی):** Sidebar فقط گروهی را نشان می‌دهد که دست‌کم یک route واقعی و permission-checked داشته باشد؛ placeholder گروه را زنده نمی‌کند؛ route ناشناخته fail-closed است؛ عضویت شخصی self-service مجاز باقی می‌ماند. وضعیت Sidebar موجود حفظ شد. Trade capability revalidate می‌شود هر ۶۰ ثانیه در tab فعال و در بازگشت به tab کهنه؛ تا refresh UI fail-closed می‌شود و API Server همچنان منبع نهایی مجوز است.
- **مرحله ۹ (بخشی):** پاسخ CSV تستی با بایت خام ساخته می‌شود تا رفتار `Blob` ناقص jsdom موجب false negative نشود؛ تست امنیتی حذف یا تضعیف نشده است.
- Backend مجوز Runtime، Migration، Signing، Usage pipeline و صدور License در این ادامه تغییر نکرده‌اند؛ دو regression assertion در تست‌های C# افزوده شد: expiry پشتیبانی به‌تنهایی وضعیت نرم‌افزار را متوقف نمی‌کند، و `MaxConcurrentSessions` مستقل از `MaxUsers` می‌ماند. این تست‌های C# به‌صورت محلی اجرا نشده‌اند و نیازمند GitHub CI هستند. این‌ها نه تکمیل pipeline ادعا می‌شوند نه گیت را تغییر می‌دهند.

| بررسی | نتیجه این ادامه |
|---|---|
| تست‌های هدفمند CSV | ۴۴/۴۴، ۲ فایل موفق |
| تست‌های Sidebar/AppShell/Trade integration و CSV | ۱۲۹/۱۲۹، ۶ فایل موفق |
| Client suite کامل | ۱۴۳۶/۱۴۳۶، ۱۲۴ فایل موفق |
| TypeScript typecheck | موفق |
| Client production build | موفق؛ هشدار resolve نشدن فونت Vazirmatn برای runtime و chunk/CSS بزرگ باقی است |
| `npm run check:offline` | موفق؛ ۱۰۴ منبع محلی موجود، اسکن static منبع خارجی نیافت |
| تست C# expiry Support و استقلال MaxConcurrentSessions | اضافه شده‌اند؛ به‌دلیل نبود .NET SDK محلی اجرا نشده‌اند، نتیجه نامعلوم است |
| `git diff --check` | موفق |
| .NET Build/Test، SQL/EF، Windows/CNG، CI جدید، Browser E2E واقعی | اجرا نشده؛ .NET SDK/محیط هدف محلی موجود نیست؛ باید در GitHub CI یا محیط مجاز انجام شود |

کل مأموریت Vendor همچنان **ناقص** است: V3 issuance gate بسته می‌ماند، Customer enforcement/rollout، trust/Usage intake durable، sink Audit مستقل و اجرای Windows/SQL/Staging هنوز شاهد لازم ندارند. CI سبز یا تست fixture به‌تنهایی Production Readiness نیست. برای این تغییرات PR جدید ساخته نشده: نشست تنها branch ثابت `arena/afecdde9-accounting` را مجاز می‌داند و نمی‌توان از یک head چند PR مرحله‌ای مستقل به main ساخت؛ ساخت/تعویض branch دیگر برای دورزدن محدودیت مجاز نیست. تغییرات روی همین شاخه حفظ می‌شوند تا توپولوژی/مجوز لازم برای PRهای جدا فراهم شود. PR #931 دست‌نخورده مانده است.
