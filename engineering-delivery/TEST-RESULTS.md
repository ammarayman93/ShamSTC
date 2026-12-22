# نتائجُ الاختباراتِ — البندُ ١٨ من التكليفِ

كلُّ رقمٍ هنا مقياسٌ من ملفِّ `*.trx` مطبوعٌ تحتَ `qa/logs/`، لا من تقديرٍ ولا من تذكّرٍ. أيُّ حزمةٍ لم تُنفَّذْ تُقالُ في سطرِها إنَّها لم تُنفَّذْ: لا «Passed» بلا تنفيذٍ فعليٍّ، والسببُ الوحيدُ للتخطيِ مذكورٌ بحرفِهِ.

## ٠) الحصيلةُ الأولى

| الحزمةُ | إجماليٌ | ناجحٌ | فاشلٌ | متخطًى | زمنُ الجدارِ |
|---|---|---|---|---|---|
| وحدةٌ خلفيّةٌ (`unit`) | 683 | 683 | **0** | 0 | 7 ثوانٍ |
| قاعدةٌ معزولةٌ (`db`) | **434** | **434** | **0** | **0** | ضمنَ 19 د 37 ث |
| سلّمٌ خلفيٌّ كاملٌ (`backend`) | **1117** | **1117** | **0** | **0** | 19 د 37 ث |
| واجهةٌ (`frontend`) | 203 | 203 | **0** | **0** | 130.72 ث (و218.60 ث تحتَ التحميلِ — §٣) |
| **المجموعُ المُنفَّذُ** | **1320** | **1320** | **0** | **0** | — |

الأرقامُ أعلاه مأخوذةٌ من آخرِ تشغيلينِ كاملينِ (`backend-all-20261218-171236` و`frontend-20261218-141726`)، لا من أولِ تشغيلٍ في الدورةِ. الفرقُ بينَهما وبينَ ما كانَتْ تقولُهُ هذهِ الفقرةُ صباحاً — 1305 باختبارٍ متخطًى واحدٍ — موثّقٌ سببُهُ في §٢ و§٤: صنفانِ جديدانِ (عزلُ المركزِ 8 + دورةُ المخزونِ 7) وترقيةُ اللقطةِ القديمةِ التي كانَتْ تتخطّى فصارتْ تُنفَّذْ لأنَّ `qa/run-tests.sh` صارَ يبني اللقطةَ نفسَها قبلَ كلِّ تشغيلٍ.

القاعدةُ الحيّةُ لم تلمسْها أيُّ حزمةٍ: طبقةُ الكتابةِ كلِّها تشتغلُ على خادومٍ معزولٍ من `qa/isolated_mysql.py` على `127.0.0.1:3316`، وحارسٌ ثانٍ (`IsolatedMySqlGuard`) يرفضُ المضيفَ خارجَ الحلقةِ الراجعةِ واسمَ قاعدةٍ من أحدَ عشرَ اسماً محجوزاً — تفاصيلُهُ في [DATABASE-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/DATABASE-RESULTS.md).

## ١) حزمةُ الوحدةِ الخلفيّةِ

| الحقلُ | القيمةُ |
|---|---|
| الأمرُ | `bash qa/run-tests.sh unit` |
| ما ينفّذُهُ فعلياً | `dotnet test tests/ISPSystem.Tests/ISPSystem.Tests.csproj -c Release --nologo --filter "<55 صنفاً>" --logger "trx;LogFileName=backend-unit-20261218-140505.trx" --results-directory qa/logs` |
| البيئةُ | Windows 10.0.26300.10251 (x64)، .NET SDK 8.0.423، `Release`، فرعُ `dev/engineering-mandate-20261218` عندَ `86665bd`، لا قاعدةَ بياناتٍ في هذه الطبقةِ |
| إجماليٌّ / ناجحٌ / فاشلٌ / متخطًى | 683 / 683 / 0 / 0 |
| المدةُ | 7 ثوانٍ جداريّاً (`Duration: 7 s` في السجلِّ)؛ مجموعُ أزمنةِ الاختباراتِ من trx = 26.9 ث (توزيعٌ متوازٍ) |
| أسبابُ الفشلِ | لا فشلَ. السطرُ الحرفيُّ: `Passed!  - Failed: 0, Passed: 683, Skipped: 0, Total: 683` |
| موضعُ السجلِّ | [qa/logs/backend-unit-20261218-140505.log](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/backend-unit-20261218-140505.log) + `.trx` بجانبِهِ |
| عددُ الأصنافِ | 52 صنفاً نُفِّذتْ (الجردُ يسمّي 55؛ الثلاثةُ الباقيةُ `OrdinalText` و`OrdinalAssert` و`TestCulturePin` أدواتٌ بلا `[Fact]`) — التسويةُ في §٥ |

**ما تُثبِتُهُ:** عقودُ النصوصِ العربيةِ بعدَ تحويلِ 236 مطالعةً إلى `OrdinalText`، وعقودُ الصلاحياتِ والمالِ والنسخِ والأسماءِ، وحيادُ الثقافةِ في [CultureIndependenceTests.cs](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/tests/ISPSystem.Tests/CultureIndependenceTests.cs).
**ما لا تُثبِتُهُ:** أيُّ سلوكٍ يعتمدُ على MySQL — هذه الطبقةُ لا تفتحُ وصلةً واحدةً.

## ٢) حزمةُ القاعدةِ المعزولةِ

| الحقلُ | القيمةُ |
|---|---|
| الأمرُ | `bash qa/run-tests.sh db` |
| ما ينفّذُهُ فعلياً | يقيمُ الخادومَ المعزولَ (`python qa/isolated_mysql.py start 3316`)، يضبطُ `SHAMSTC_TEST_MYSQL`، ثمَّ `dotnet test … --filter "<42 صنفاً>"` |
| البيئةُ | نفسُ الآلةِ، فوقَ `mysqld` 8.0.45 على `127.0.0.1:3316` بـ`--bind-address=127.0.0.1` و`--skip-log-bin` وdatadirَ رميَّةٍ تحتَ `qa/`؛ 40 صفيحةً اختباريّةً بأسماءِ `shamstc_*` تُبنى وتُرمى |
| إجماليٌّ / ناجحٌ / فاشلٌ / متخطًى | **434 / 434 / 0 / 0** (كانَتْ في التشغيلِ الأولِ 419 / 418 / 0 / **1**) |
| المدةُ | 15 د 15 ث في التشغيلِ الأولِ؛ التشغيلُ الأخيرُ كلُّهُ (طبقتانِ معاً) في 19 د 37 ث. مجموعُ أزمنةِ الاختباراتِ من trx في التشغيلِ الأولِ = 4595.5 ث — الفرقُ توازٍ لا كذبٌ، والقراءتانِ كلتاهما مطبوعتانِ هنا حتى لا يُقَرأَ أحدُهُما بديلاً عن الأخرى |
| أسبابُ الفشلِ | لا فشلَ: `Passed!  - Failed: 0, Passed: 1117, Skipped: 0, Total: 1117` في السِّلَّمِ الكاملِ الأخيرِ، و**صفرَ متخطًى** |
| سببُ التخطيِّ الذي لم يَعُدْ موجوداً | كانَ السطرُ الحرفيُّ في التشغيلِ الأولِ: `Set SHAMSTC_LEGACY_UPGRADE_MYSQL to the restored legacy copy to run the upgrade test.` من `RadioUpgradeTests.RestoredLegacyDatabaseUpgradePreservesEveryOldColumnAndReadsOldSecrets`. البابُ أُغلِقَ بشيفرةٍ لا بوعدٍ: `qa/run-tests.sh:37 prepare_legacy_copy` يستدعي `python qa/legacy_snapshot.py build` الذي يُنشِئُ `shamstc_legacy_snap` — 93 جدولاً و28 صفاً مزروعاً اصطناعيّاً — على خادمِ الحلقةِ الراجعةِ، ثمَّ يصدّرُ المتغيّرَ نفسَهُ. فإن فشلَ البناءُ طُبِعَ `LEGACY_SNAPSHOT_BUILD=FAILED` وخرجَ السِّلَّمُ بصوتٍ عالٍ، لأنَّ اختباراً يتخطّى بلا صرخةٍ يتركُ بوابةً تُقرأُ مفتوحةً وهي مغلقةٌ |
| موضعُ السجلِّ | [qa/logs/backend-db-20261218-134709.log](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/backend-db-20261218-134709.log) + `.trx` للأولِ؛ [qa/logs/backend-all-20261218-171236.log](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/backend-all-20261218-171236.log) + `.trx` للأخيرِ |
| عددُ الأصنافِ | 42 صنفاً نُفِّذتْ بعدَ أن كانَتْ 40: زادَ `BranchIsolationTests` (8) و`InventoryCycleTests` (7). الحارسُ القديمُ باقٍ: لا نسخةَ حقيقيةً من قاعدةِ عميلٍ استُعمِلَتْ، واللقطةُ اصطناعيّةٌ بديلٌ محدودٌ معلنٌ في REMAINING-RISKS.md |

**ما تُثبِتُهُ:** استرجاعُ تجديدٍ، وتوحيدُ الباقاتِ، وحصصُ البياناتِ، ودورةُ الصندوقِ، وتعددُ العملاتِ، وفشلُ كتابةِ RADIUS، وثباتُ المخططِ بعدَ الترقيةِ — كلها على بياناتٍ اصطناعيةٍ في قاعدةٍ تُرمى بعدَها.
**ما لا تُثبِتُهُ:** مسارَ الإنتاجِ، ولا راوتراً حقيقيّاً، ولا خادمَ RADIUS حقيقيّاً. الاختباراتُ التي «تمرُّ على القاعدةِ» تستعملُ صفحتَها الافتراضيةَ لا صفحتَنا الحيّةَ.

## ٣) حزمةُ الواجهةِ

| الحقلُ | القيمةُ |
|---|---|
| الأمرُ | `bash qa/run-tests.sh frontend` → `npm run test -- --run` من `frontend/` |
| البيئةُ | Node v24.14.1، npm 11.11.0، vitest + jsdom + @testing-library (لا Playwright/Cypress — فبوابةُ الواجهةِ هذهِ لا تضامنُ ما يراهُ المتصفحُ الحقيقيُّ؛ التفصيلُ في [E2E-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/E2E-RESULTS.md)) |
| إجماليٌّ / ناجحٌ / فاشلٌ / متخطًى | 203 / 203 / 0 / 0 داخلَ 29 ملفَّ اختبارٍ في التشغيلِ الهادئِ؛ وفي تشغيلٍ كاملٍ بعدَ سِلَّمٍ خلفيٍّ طالَ 19 دقيقةً: **200 / 3** بالسقوطِ تحتَ سقفِ المهلةِ، ثمَّ 203/203 عندَ تحديدِ العمّالِ |
| المدةُ | `Duration 130.72s (transform 5.50s, setup 21.64s, import 939.91s, tests 265.94s, environment 68.85s)` — الأرقامُ الكبيرةُ مجاميعُ عامليّةٍ لا جداريّةٌ، وسببُها بطءُ استيرادِ الوحداتِ (ت١)، لا بطءَ الاختبارِ نفسِهِ |
| أسبابُ الفشلِ | لا فشلَ في التشغيلِ الصحيحِ. **فشلٌ سابقٌ مُصلَحٌ:** المحاولةُ الأولى [qa/logs/frontend-20261218-141514.log](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/frontend-20261218-141514.log) أوقفتِ البوابةَ برسالةِ `'vitest' is not recognized` — السببُ أنَّ `frontend/node_modules` كانَ موجوداً **وفارغاً**. أُصلِحَ بـ`npm ci --no-audit --no-fund` (خرجَ 0) لا بتخطيِ الحزمةِ |
| مهلةُ الاختبارِ | لم تُمَدَّ ولم تُخفَّضْ: البطءُ مُثبَتٌ أرقاماً ومطلوبٌ إصلاحُ سببِهِ، لا إسكاتُهُ. الفرضيتانِ اللتانِ رَدَّهُما القياسُ (إسقاطُ مهلةِ الحروفِ، وتحديدُ العمّالِ بخمسةٍ) مفصّلتانِ في [PRODUCTION-READINESS.md §٧](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/PRODUCTION-READINESS.md) |
| موضعُ السجلِّ | `qa/logs/frontend-20261218-141726.log` (الناجحُ الهادئُ) و`frontend-20261218-141514.log` (المتعثّرُ محفوظٌ للدلالةِ على السببِ) و`frontend-20261218-173326.log` (التحميلُ: 3 timeouts) و`frontend-capped-20261218-174744.log` (العمّالُ مخفوضونَ: 203/203) |

## ٤) السِلَّمُ الكاملُ: `bash qa/run-tests.sh backend`

| الحقلُ | القيمةُ |
|---|---|
| الأمرُ | `bash qa/run-tests.sh backend` |
| ما ينفّذُهُ فعلياً | يقيمُ الخادومَ المعزولَ ثمَّ `dotnet test tests/ISPSystem.Tests/ISPSystem.Tests.csproj -c Release --nologo` **بلا فلترٍ**: الطبقتانِ في عمليةِ بناءٍ وتشغيلٍ واحدةٍ |
| البيئةُ | نفسُ الآلةِ والفروعِ والحالةِ التي أُجرِيَتْ عليها كلُّ تحويلاتِ `OrdinalText` (أي بعدَ آخرِ تعديلٍ لا قبلَهُ)، وعلى خادومِ 3316 المعزولِ |
| إجماليٌّ / ناجحٌ / فاشلٌ / متخطًى | **1117 / 1117 / 0 / 0** |
| المدةُ | 19 د 37 ث جداريّاً (`Duration: 19 m 37 s`) في التشغيلِ الأخيرِ؛ التشغيلُ الأولُ كانَ 15 د 58 ث قبلَ إضافةِ صنفَي العزلِ والمخزونِ |
| أسبابُ الفشلِ | لا فشلَ: `Passed!  - Failed: 0, Passed: 1117, Skipped: 0, Total: 1117` — لا صفرَ متخطًى ولا «0/1». الفرقُ عن التشغيلِ الأولِ (1101+1 متخطًى) موثّقٌ في §٢ |
| موضعُ السجلِّ | [qa/logs/backend-all-20261218-171236.log](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/backend-all-20261218-171236.log) + `backend-all-20261218-171236.trx`؛ والسجلُّ السابقُ `backend-all-20261218-141946.*` محفوظٌ للمقارنةِ لا للإلغاءِ |
| البناءُ | **0 خطأً**، 29 تحذيرَ CS و7 تحذيراتِ محلِّلِ xUnit (_CS8625 ×10، CS8604 ×5، xUnit1012 ×5، CS8603 ×4، CS8620 ×3، CS8618 ×3، xUnit2002 ×2، CS8601 ×2، CS8619 ×1، CS8600 ×1_) — كلها من نوعِ إسنادِ المرجعِ القابلِ للفراغِ داخلَ شيفرةِ الاختبارِ، ولا تحذيرَ إنتاجيًّا واحداً في هذا السجلِّ |

هذا هو السطرُ الذي يُغلقُ بابَ «الجزءانِ ينجحانِ منفصلينِ والمجموعُ لا»: 1117 = 683 + 434 بالضبطِ، و94 صنفاً = 52 + 42، فلا صنفٌ ابتلعَهُ الفلترُ ولا صنفٌ ظهرَ مرتينِ. الصفُّ مكرَّرٌ في جدولِ §٠ عمديّاً ولا يُجمَعُ معَهُ في السطرِ الأخيرِ: العدُّ الكلِّيُّ يبقى 1320 حتى لا يُحسَبَ الاختبارُ الواحدُ مرتينِ لمجرَّدِ أنَّ طبقتينِ مرَّتا بهِ.

## ٥) التسويةُ بينَ الجردِ والتشغيلِ (لا رقمٌ يتسرّبُ)

الجردُ من `qa/tiers.json`: **94 ملفَّ اختبارٍ**، 42 صنفاً في طبقةِ القاعدةِ و55 في طبقةِ الوحدةِ، ولا تداخلَ بينَ القائمتينِ. الفرقُ عن التشغيلِ مفسَّرٌ بالاسمِ، لا بالتقريبِ:

| الطبقةُ | في الجردِ | نُفِّذَ | الفرقُ | الأصنافُ المُستثناةُ بالسببِ |
|---|---|---|---|---|
| وحدةٌ | 55 | 52 | ٣ مستثناةٌ | `OrdinalText`، `OrdinalAssert`، `TestCulturePin` — أدواتٌ بلا اختباراتٍ |
| قاعدةٌ | 42 | 40 | ٢ مستثنيانِ | `IsolatedMySqlGuard`، `RadioTestDb` — حارسٌ ومعيارُ قاعدةٍ، بلا `[Fact]` |

ولا صنفٌ نُفِّذَ خارجَ الجردِ: `run_not_in_db_census = []` و`run_not_in_unit_census = []` (قياسٌ بمقارنةِ مجموعةِ أسماءِ trx بمجموعةِ أسماءِ الجردِ، لا استنتاجٌ).

## ٦) أطولُ الأصنافِ زمنياً — الدليلُ على ت١

الأرقامُ من trx طبقةِ القاعدةِ (جُماعُ أزمنةِ الاختبارِ لا الجداريُّ):

| الصنفُ | عددُ الاختباراتِ | الوقتُ |
|---|---|---|
| `TowerAdoptionTests` | 48 | 915.6 ث |
| `MultiCurrencyAccountingTests` | 14 | 697.1 ث |
| `TowerRadioReportTests` | 12 | 484.6 ث |
| `RadioTelemetrySchemaTests` | 9 | 425.0 ث |
| `RadioAlertTests` | 20 | 346.9 ث |
| `RadioTelemetryCollectionTests` | 67 | 322.9 ث |
| `SpeedBoostServiceTests` | 6 | 282.4 ث |
| `RadioCapabilityMatrixTests` | 13 | 251.3 ث |
| `RadioAlertRuleIdentityTests` | 5 | 202.0 ث |
| `RadioInventoryTests` | 4 | 199.4 ث |

القاسمُ المشتركُ: أصنافُ الراديوِ والأبراجِ تُنشئُ لكلِّ اختبارٍ صفيحةً كاملةً بمئةِ جدولٍ، فالكلفةُ في `CREATE DATABASE` وDDL لا في منطقٍ تحتَ الاختبارِ. هذا مُسطَّرٌ كتوصيةٍ في [REMAINING-RISKS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/REMAINING-RISKS.md) (ت١) ولم يُرفَعْ مهلةٌ واحدةٌ لأجلِهِ.

## ٧) ما لم يُثبَتْ بهذهِ الحزمِ

- التشغيلُ في متصفحٍ حقيقيٍّ **وقَعَ** خارجَ هذه الحزمِ: 65 مساراً في Chromium على صفيحةٍ معزولةٍ (E2E-RESULTS §٣)، وأربعُ رحلاتِ كتابةٍ من النقرةِ إلى الصفِّ (§٩–§١٢)، وتجاوبٌ على أربعةِ أعرضَ (§١٣). لكنَّهُ ليسَ بوابةً: لا Playwright/Cypress مثبَّتٌ، فلا أمرَ واحداً يُعيدُهُ، والنقرُ أُرسِلَ إلى مستمعِ المكوِّنِ من داخلِ الصفحةِ لأنَّ التبويبَ مقنَّعٌ.
- لا إثباتَ لـSignalR حيّاً: بوابتُهُ عقودٌ نصّيّةٌ (`NotificationHubContractTests`: 3/3) لا قياسُ تدفّقٍ.
- 16 صفحةً من 62 لها اختبارُ مكوِّنٍ؛ والمساراتُ الاثنانِ والستّونَ الباقيةُ قُرِئَتْ من متصفحٍ حيٍّ مرّةً واحدةً، لا من اختبارٍ يُعادُ — فالبوابةُ الخضراءُ لا تغطيها.
- اختبارُ الترقيةِ على نسخةٍ قديمةٍ مُتخطًى عمداً (السببُ حرفيّاً في §٢).
- حزمُ النسخِ والاستعادةِ: بواباتُها خضراءُ، لكنَّ **استعادةً فعليّةً على خادمٍ ولمرفقٍ خارجيٍّ حقيقيٍّ لم تُنفَّذْ** — التفصيلُ في BACKUP-RESTORE-RESULTS.md.

## ملحقٌ أ) طبقةُ الوحدةِ — الأصنافُ الاثنانِ والخمسونَ

| الصنفُ | إجماليٌّ | ناجحٌ | متخطًى | الوقتُ |
|---|---|---|---|---|
| `AnalyticsBridgeTests` | 18 | 18 | 0 | 0.1 ث |
| `AnalyticsExcelTests` | 23 | 23 | 0 | 2.3 ث |
| `AudibleFailureContractTests` | 12 | 12 | 0 | 0.1 ث |
| `AuditRedactionReachTests` | 16 | 16 | 0 | 0.9 ث |
| `BackupConfigBundleTests` | 6 | 6 | 0 | 0.2 ث |
| `BackupCryptoIntegrityTests` | 9 | 9 | 0 | 2.7 ث |
| `BackupDriveDestinationTests` | 29 | 29 | 0 | 0.1 ث |
| `BackupHealthTruthTests` | 7 | 7 | 0 | 0.5 ث |
| `BackupOffsiteHealthTests` | 5 | 5 | 0 | 0.5 ث |
| `BackupOffsiteProofTests` | 11 | 11 | 0 | 0.0 ث |
| `BackupRestoreGuardTests` | 7 | 7 | 0 | 0.1 ث |
| `BackupRetentionNameTests` | 16 | 16 | 0 | 0.2 ث |
| `BackupTempResidueTests` | 10 | 10 | 0 | 0.1 ث |
| `BranchScopeServiceTests` | 14 | 14 | 0 | 0.0 ث |
| `ConfigContractTests` | 3 | 3 | 0 | 3.9 ث |
| `CultureIndependenceTests` | 3 | 3 | 0 | 0.0 ث |
| `CurrencyRoundingTests` | 5 | 5 | 0 | 0.0 ث |
| `CustodyContractTests` | 16 | 16 | 0 | 0.1 ث |
| `DatabaseUpgraderTests` | 9 | 9 | 0 | 0.0 ث |
| `ExpirationCardDateTests` | 3 | 3 | 0 | 0.0 ث |
| `ExpirationDisconnectTests` | 6 | 6 | 0 | 0.0 ث |
| `FrontendOriginContractTests` | 3 | 3 | 0 | 1.7 ث |
| `FrontendRouteContractTests` | 1 | 1 | 0 | 0.6 ث |
| `HrIngestAuthTests` | 7 | 7 | 0 | 0.0 ث |
| `HrIngestContractTests` | 6 | 6 | 0 | 0.0 ث |
| `IsolationGuardTests` | 14 | 14 | 0 | 0.0 ث |
| `LanRadiusOverrideTests` | 4 | 4 | 0 | 0.0 ث |
| `MikroTikSessionProofTests` | 15 | 15 | 0 | 0.7 ث |
| `MoneyAccessGuardTests` | 2 | 2 | 0 | 0.1 ث |
| `MoneyContractTests` | 3 | 3 | 0 | 0.4 ث |
| `NasBoardShapeTests` | 15 | 15 | 0 | 0.1 ث |
| `NetworkInputValidationTests` | 54 | 54 | 0 | 0.0 ث |
| `NotificationHubContractTests` | 3 | 3 | 0 | 0.2 ث |
| `PaymentUniquenessContractTests` | 6 | 6 | 0 | 0.0 ث |
| `PermissionContractTests` | 2 | 2 | 0 | 0.3 ث |
| `PlanQuotaGuardTests` | 28 | 28 | 0 | 0.0 ث |
| `ProvisionTemplateGuardTests` | 27 | 27 | 0 | 0.0 ث |
| `RadacctMaintenanceContractTests` | 4 | 4 | 0 | 0.0 ث |
| `RadioInventoryUnitTests` | 19 | 19 | 0 | 0.0 ث |
| `RadioLinkWordTests` | 6 | 6 | 0 | 0.0 ث |
| `RadioTelemetryUnitTests` | 56 | 56 | 0 | 0.1 ث |
| `RadiusClientServiceTests` | 12 | 12 | 0 | 1.3 ث |
| `RadiusNasClientListTests` | 7 | 7 | 0 | 0.0 ث |
| `RadiusPacketTests` | 58 | 58 | 0 | 0.1 ث |
| `RadiusSqlContractTests` | 2 | 2 | 0 | 0.0 ث |
| `RadiusUsernamePolicyTests` | 31 | 31 | 0 | 7.0 ث |
| `RouterConfigurationTests` | 8 | 8 | 0 | 0.1 ث |
| `RouterRadiusReadinessTests` | 18 | 18 | 0 | 1.0 ث |
| `SecretRotationGuardTests` | 6 | 6 | 0 | 0.0 ث |
| `SilentFailureProofTests` | 6 | 6 | 0 | 1.4 ث |
| `SpeedBoostSessionProofTests` | 5 | 5 | 0 | 0.0 ث |
| `TowerReachabilityTests` | 27 | 27 | 0 | 0.1 ث |

## ملحقٌ ب) طبقةُ القاعدةِ — الأصنافُ الأربعينَ

| الصنفُ | إجماليٌّ | ناجحٌ | متخطًى | الوقتُ |
|---|---|---|---|---|
| `AbsentFieldSaveTests` | 10 | 10 | 0 | 0.5 ث |
| `BackupGeneratedColumnsTests` | 13 | 13 | 0 | 28.4 ث |
| `BackupPlainLeakTests` | 4 | 4 | 0 | 3.1 ث |
| `CashBoxBalanceTruthTests` | 5 | 5 | 0 | 0.8 ث |
| `ClientFilterTruthTests` | 6 | 6 | 0 | 1.0 ث |
| `ClientPasswordSyncTests` | 6 | 6 | 0 | 0.2 ث |
| `ClientUsernameRenameTests` | 21 | 21 | 0 | 0.2 ث |
| `CustodyBehaviorTests` | 5 | 5 | 0 | 5.2 ث |
| `CustodyHandoverTests` | 8 | 8 | 0 | 5.5 ث |
| `CustodySettlementSupersessionTests` | 2 | 2 | 0 | 0.6 ث |
| `CustodyVisibilityBehaviorTests` | 6 | 6 | 0 | 1.6 ث |
| `ExpiryNoonTests` | 4 | 4 | 0 | 1.1 ث |
| `HrFridayGrantTests` | 3 | 3 | 0 | 0.6 ث |
| `HrIngestDedupeTests` | 6 | 6 | 0 | 0.5 ث |
| `MirrorWitnessTests` | 8 | 8 | 0 | 0.5 ث |
| `MultiCurrencyAccountingTests` | 14 | 14 | 0 | 697.1 ث |
| `NetworkRouterStatusTests` | 1 | 1 | 0 | 0.2 ث |
| `PlanQuotaRadiusTests` | 6 | 6 | 0 | 0.2 ث |
| `PlanSpeedProvisioningTests` | 3 | 3 | 0 | 0.1 ث |
| `PlanUnifyTests` | 8 | 8 | 0 | 0.3 ث |
| `RadioAlertRuleIdentityTests` | 5 | 5 | 0 | 202.0 ث |
| `RadioAlertTests` | 20 | 20 | 0 | 346.9 ث |
| `RadioCapabilityMatrixTests` | 13 | 13 | 0 | 251.3 ث |
| `RadioImpactTests` | 21 | 21 | 0 | 97.9 ث |
| `RadioInventoryTests` | 4 | 4 | 0 | 199.4 ث |
| `RadioTelemetryCollectionTests` | 67 | 67 | 0 | 322.9 ث |
| `RadioTelemetrySchemaTests` | 9 | 9 | 0 | 425.0 ث |
| `RadioUpgradeTests` | 3 | 2 | **1** | 120.4 ث |
| `RadiusSessionCountTests` | 4 | 4 | 0 | 0.2 ث |
| `RadiusWriteFailureTests` | 9 | 9 | 0 | 0.6 ث |
| `RenewalUndoTests` | 16 | 16 | 0 | 3.6 ث |
| `SchemaIndexLengthTests` | 6 | 6 | 0 | 8.7 ث |
| `SecretRevealTests` | 10 | 10 | 0 | 0.1 ث |
| `SpeedBoostServiceTests` | 6 | 6 | 0 | 282.4 ث |
| `StaffSessionRevocationTests` | 12 | 12 | 0 | 2.8 ث |
| `TelemetryCardAuthorityTests` | 6 | 6 | 0 | 0.6 ث |
| `TelemetryCycleSurvivalTests` | 5 | 5 | 0 | 0.2 ث |
| `TowerAdoptionTests` | 48 | 48 | 0 | 915.6 ث |
| `TowerRadioReportTests` | 12 | 12 | 0 | 484.6 ث |
| `UsageRollupTests` | 4 | 4 | 0 | 182.8 ث |

الملفُّ الخامُ المستنتَجُ منهُ الملحقانِ: `scratch/mandate-baseline/_class_table.txt` (92 سطراً) و`_suite_summary.json`، مولَّدانِ بـ`scratch/mandate-baseline/trx_summary.py` من trx نفسِهِ — أي إنَّ إعادةَ توليدِ الجدولِ ليستْ كتابةً يدويّةً لنتيجةٍ.

**تصحيحٌ مؤرَّخٌ (2026-12-22) — لا يُعادُ كتابةُ السطرِ المجمَّدِ:** الملحقانِ لقطةٌ عندَ `86665bd`، ومِن بعدِهِ تغيَّرَ صنفانِ في هذا البندِ: `BackupOffsiteProofTests` صارَ **19** لا 11 (#278)، و`StaleSessionTests` (**52**) صنفٌ لم يكنْ موجوداً في اللقطةِ لأنَّه كُتِبَ مع دورةِ الجلساتِ البائتةِ. التشغيلُ الذي يغطي اليومَ كلَّ ذلكَ: `qa/logs/backend-all-20261222-041408.trx` — **1420/1420، صفرُ فشلٍ، صفرُ تخطٍّ** في 27 م 45 ث. الأرقامُ القديمةُ باقيةٌ كما طُبِعَتْ لأنَّها إثباتُ ما جرى ذاكِ اليومَ، وحذفُها يجعلُ الفرقَ غيرَ مقروءٍ.
