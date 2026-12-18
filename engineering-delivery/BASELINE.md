# خط الأساس (البند ٢-١)

لقطةُ ما قبلَ أيِّ تعديلٍ، مُثبَّتةٌ بالأمرِ لا بالذاكرة. كلُّ رقمٍ هنا مخرَجُ أمرٍ نُفِّذَ على هذا الجهازِ بتاريخِ 2026-12-18.

## ١) المستودع والمسار

| العنصر | القيمة |
|---|---|
| مسارُ العملِ المحليِّ | `C:\Users\almed\source\repos\ammarayman93\ShamSTC` |
| الفرعُ عندَ خطِّ الأساسِ | `phase1-wireless` |
| فرعُ التطويرِ الذي فُتحَ لهذا التكليفِ | `dev/engineering-mandate-20261218` |
| `HEAD` | `86665bdf89ac09209833920268ee6df63bb52e91` — «fix: إبطالُ جلسةِ الموظفِ لحظةَ تخفيضِ صلاحياتِهِ أو حذفِه» (2026-12-18 03:23 +0300) |
| `main` المحليُّ | `f034f9b84352fdbf3e8b0ad6fb0910edca59e681` |
| `origin/main` | `f034f9b84352fdbf3e8b0ad6fb0910edca59e681` (متطابقٌ مع المحليِّ: لا التزاماتٍ منتظرةَ الرفعِ ولا متأخرةَ الجلبِ) |
| المسافةُ بين `HEAD` و`main` | 6 التزاماتٍ أمامَ `main`، وصفرٌ خلفَهُ |
| مخزونُ `git stash` | صفرُ مدخلاتٍ |
| عددُ الملفاتِ المتعقَّبةِ | 698 |
| الفروعُ البعيدةُ المقروءةُ | 4 |

وثائقُ المشروعِ التي قُرئتْ قبلَ التنفيذِ، واعتُمدتْ كقيودٍ حاكمةٍ: `AGENTS.md`، `CHANGELOG.md`، `docs/` (خطةُ المرحلةِ الأولى والثانيةِ لللاسلكي، حزمةُ التدقيقِ `scratch/engineering-audit-phase1/phase1-report.md`، خارطةُ الطريقِ التنفيذيةُ)، وتكليفُ المالكِ نفسه. لا تفترضُ أيُّ نتيجةٍ هنا أن تقريراً قديماً يصفُ الحالةَ الحاليةَ: كلُّ بندٍ أُعيدَ قياسُهُ.

## ٢) الأعمالُ غيرُ الملتزمةِ التي وُجدتْ قبلَ البدءِ

لم يكنِ العملُ نظيفاً عندَ خطِّ الأساسِ، وهذا ما وجبَ حفظُهُ لا مسحُهُ:

| الحالةُ عندَ خطِّ الأساسِ | الملفُّ |
|---|---|
| معدَّلٌ عن `HEAD` | `infra/wireguard/wg0.conf.template`: خمسةُ أسطرٍ زادتْ وسطرانِ نقصا |
| معدَّلٌ عن `HEAD` | `tests/ISPSystem.Tests/BranchScopeServiceTests.cs` |
| معدَّلٌ عن `HEAD` | `tests/ISPSystem.Tests/CustodyBehaviorTests.cs` |
| معدَّلٌ عن `HEAD` | `tests/ISPSystem.Tests/CustodyContractTests.cs` |
| جديدٌ غيرُ متعقَّبٍ | `phase1-nonarabic.txt` |
| جديدٌ غيرُ متعقَّبٍ | `tests/ISPSystem.Tests/CustodyHandoverTests.cs` |
| جديدٌ غيرُ متعقَّبٍ | `tests/ISPSystem.Tests/CustodyVisibilityBehaviorTests.cs` |
| جديدٌ غيرُ متعقَّبٍ | `tests/ISPSystem.Tests/HrFridayGrantTests.cs` |

أربعةُ ملفاتٍ منها من قائمةِ الملفاتِ المحميةِ الثمانيةِ، فبقيتْ كما هي. الفرقُ الكاملُ حُفظَ قبلَ أيِّ تعديلٍ في `scratch/mandate-baseline/dirty-worktree.patch`، ولا شيءَ من هذا العملِ حُذفَ أو استُبدلَ.

## ٣) النسخةُ المرجعيةُ الكاملةُ وبصماتُ الملفاتِ

- `scratch/mandate-baseline/baseline-manifest.json`: بصمةُ `sha256` لكلِّ ملفٍّ متعقَّبٍ موجودٍ على القرصِ (698 ملفاً) + بصمةُ `git` (blob sha1) لشجرةِ `HEAD` + حالةُ `git status` + قائمةُ الملفاتِ المحميةِ.
- `scratch/mandate-baseline/dirty-worktree.patch`: محتوى التعديلاتِ غيرِ الملتزمةِ حرفيّاً.
- `scratch/mandate-baseline/CustodyBehaviorTests.HEAD.cs`: نسخةٌ من اختبارٍ محميٍّ كما كانَ في `HEAD`، للمقارنةِ لا للاستبدالِ.
- `scratch/mandate-baseline/worktree-backup/`: نسخةُ قرصٍ للملفاتِ التي مُسَّتْ أثناءَ التحويلِ.
- `scratch/mandate-baseline/post-change-state.json`: البصماتُ بعدَ التنفيذِ، وهي مصدرُ جدولِ الحمايةِ في البندِ تالي.

## ٤) إثباتُ حمايةِ الملفاتِ الثمانيةِ

الأمرُ: `python scratch/mandate-baseline/capture_state.py` — يقارنُ `sha256` الحاليةَ ببصمةِ خطِّ الأساسِ حرفيّاً.

النتيجةُ المقاسةُ: **8/8 لم تتغيّر** (بقيتِ الملفاتُ الثلاثةُ المعدَّلةُ عن `HEAD` والأربعةُ غيرُ المتعقَّبةِ على حالتِها التي استُلمتْ بها):

| الملفُّ المحميُّ | البصمةُ (أولُ 16 خانةً) | الحالةُ |
|---|---|---|
| `infra/wireguard/wg0.conf.template` | `59f1247e5e7c337c` | لم تُمسَّ |
| `phase1-nonarabic.txt` | `53ee6b5c1cc0b1e0` | لم تُمسَّ |
| `tests/ISPSystem.Tests/BranchScopeServiceTests.cs` | `1a2f7e327db69f58` | لم تُمسَّ |
| `tests/ISPSystem.Tests/CustodyBehaviorTests.cs` | `0032025802712a62` | لم تُمسَّ |
| `tests/ISPSystem.Tests/CustodyContractTests.cs` | `18fbfa3b5530c3ca` | لم تُمسَّ |
| `tests/ISPSystem.Tests/CustodyHandoverTests.cs` | `e97721c6c812c47f` | لم تُمسَّ |
| `tests/ISPSystem.Tests/CustodyVisibilityBehaviorTests.cs` | `13bb1a38285cd943` | لم تُمسَّ |
| `tests/ISPSystem.Tests/HrFridayGrantTests.cs` | `46d50defb44622b2` | لم تُمسَّ |

لم يُحذَفْ اختبارٌ موجودٌ، ولم يُعطَّلْ، ولم يُستبدلْ باختبارٍ شكليٍّ. الاختباراتُ التي عُدِّلَتْ هذا التكليفَ كانتْ خارجَ القائمةِ المحميةِ، وكلُّ تعديلٍ فيها كانَ من نوعٍ واحدٍ: تحويلَ مقارنةِ النصِّ إلى مقارنةٍ ترتيبيّةٍ صريحةٍ، أو إصلاحَ عيبٍ في الماسحِ نفسِه موثَّقاً في `FINDINGS-AND-FIXES.md`.

## ٥) بيئةُ الأدواتِ والقواعدِ

| المكوّنُ | الإصدارُ المقاسُ | ملاحظة |
|---|---|---|
| .NET SDK | `8.0.423` | الهدفُ `net8.0` للمشروعِ وللاختباراتِ (`ISPSystem.csproj:4`، `tests/ISPSystem.Tests/ISPSystem.Tests.csproj:4`) |
| Node | `v24.14.1` | |
| npm | `11.11.0` | |
| Git | `2.55.0.windows.3` | |
| xUnit / حزمةُ تشغيلِ الاختباراتِ | `xunit 2.9.3` / `Microsoft.NET.Test.Sdk 17.14.1` | |
| MySQL (خطُّ الإنتاجِ في `docker-compose.yml`) | `mysql:8.0` | |
| MySQL الفعليُّ في بيئةِ الاختبارِ المعزولةِ | `8.0.45` | `mysqld.exe` أصليٌّ بلا حاويةٍ، `--bind-address=127.0.0.1 --port=3316`، مجلدُ بياناتٍ رميٌّ `qa/datadir-3316`، `--skip-log-bin`، حسابُ `root` بلا كلمةِ مرورٍ (خصائصُ مثبَّتةٌ باستعلامٍ مباشرٍ على الخادمِ المعزولِ) |
| Redis (تخطيطُ النشرِ) | `redis:7-alpine` | لم يُشغَّلْ في هذه الدورةِ: لا اختبارٍ يعتمدُ عليهِ |
| FreeRADIUS (تخطيطُ النشرِ) | `freeradius/freeradius-server:latest` من `radius/Dockerfile` | لم يُشغَّلْ في هذه الدورةِ. الوسمُ `latest` غيرُ مثبَّتٍ — مسجَّلٌ كخطرٍ في `REMAINING-RISKS.md` |
| الحاوياتُ القائمةُ على هذا الجهازِ | لا شيءَ (`docker ps` فارغٌ) | بيئةُ الاختبارِ كلُّها خارجُ Docker: لا لمسَ لحاويةِ الإنتاجِ ولا لمجلداتِهِ |

## ٦) ملفاتُ البناءِ والنشرِ كما وُجدتْ

- تخطيطُ النشرِ: `docker-compose.yml` + `docker-compose.l2tp.yml` + `docker-compose.lan-radius.yml`، بأحدَ عشرَ مجلداً معزولاً (`mysql_data`، `redis_data`، `radius_logs`، `dataprotection_keys`، `backend_backups` …).
- صورُ البناءِ المحليِّ: `Dockerfile` (الخلفيّة: `sdk:8.0-alpine` ثمّ `aspnet:8.0`)، `frontend/Dockerfile`، `radius/Dockerfile`، `analytics-service/Dockerfile`، `hr-zk-puller/Dockerfile`، `wa-bridge/Dockerfile`.
- لم يُنفَّذْ في هذه الدورةِ: `docker compose up/down`، ولا ترقيةِ قاعدةٍ قائمةٍ، ولا نشرٍ على `shamstc.tech`، ولا commit/push/merge (البندُ ٣ ممنوعٌ).

## ٧) حالةُ المخططِ عندَ خطِّ الأساسِ

قاعدةُ التطويرِ القائمةُ (المنفصلةُ على 127.0.0.1:3307) فيها 91 جدولاً ولا تحتوي جداولَ المرحلةِ الثانيةِ الأربعةَ، وهي أصغرُ مما ينتجُهُ `DatabaseUpgrader` من الشيفرةِ الحاليةِ؛ لذلكَ لم تُستخدَمْ قطُّ كسطحِ اختبارٍ، واستُبدلَتْ بقاعدةٍ معزولةٍ لكلِّ ملفِ اختبارٍ (`qa/isolated_mysql.py` + `IsolatedMySqlGuard`). هذا البندُ كانَ خ١ في تقريرِ التدقيقِ، وما زالَ صحيحاً كخطِّ أساسٍ للتطويرِ لا كتقريرِ حالةِ الإنتاجِ.
