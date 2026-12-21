# العملياتُ والنشرُ — OPERATIONS.md

وثيقةُ من يديرُ النظامَ لا من يقرأُ الشيفرةَ: الأوامرُ الحرفيّةُ، والألواحُ المعزولةُ، والأعلامُ الافتراضيّةُ، والعمالُ العشرةُ، وما يظهرُ حينَ تسقطُ قطعةٌ. كلُّ رقمٍ هنا قُرِئَ من ملفٍ أو من خادمٍ حيٍّ معزولٍ بتاريخِ 2026-12-18؛ وكلُّ اسمِ مفتاحٍ أُرفِقَ بقيمتِه الحسّاسةِ مكتوبٌ **اسمُهُ وحدَهُ**.

الشقيقةُ: [DATABASE.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DATABASE.md) للقواعدِ الأربعِ وحارسِها، و[API.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/API.md) لعقدِ الأسطحِ، و[SECURITY.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/SECURITY.md) للأبوابِ، و[DEPLOY-AR.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DEPLOY-AR.md) لخطواتِ النشرِ على الخادومِ.

## ١) نقطةُ الدخولِ الواحدةُ

```bash
bash qa/run-tests.sh census     # يعيدُ توليدَ qa/tiers.json (تصنيفُ كلِّ صنفِ اختبارٍ)
bash qa/run-tests.sh unit       # الطبقةُ الخاليةُ من القاعدةِ (لا تحتاجُ خادمًا)
bash qa/run-tests.sh db         # يقيمُ الخادمَ المعزولَ أولاً ثم طبقةَ القاعدةِ
bash qa/run-tests.sh backend    # المجموعةُ الخلفيّةُ كاملةً (1117 نتيجةً)
bash qa/run-tests.sh frontend   # اختباراتُ الواجهةِ (vitest --run)
bash qa/run-tests.sh all        # الخلفيّةُ ثم الواجهةُ
```

المُخرَجُ دائماً وجهانِ: نصٌّ على الشاشةِ في `qa/logs/backend-<tier>-<ts>.log`، وملفُ `.trx` باسمٍ نفسِهِ في `qa/logs/` يحملُ توقيتَ كلِّ نتيجةٍ. لا بوابةَ تُعلَنُ خضراءَ بلا هذينِ الملفينِ؛ ومن يدّعي رقماً بلا سجلٍّ فقد ادّعى شيئاً لا يُعادُ إنتاجُهُ.

ما يفعلُهُ `start_isolated` بالترتيبِ:
1. `python qa/isolated_mysql.py status` — إن كانَ الخادمُ وصولاً على `127.0.0.1:3316` لا يُعادُ إقلاعُهُ.
2. وإلّا `python qa/isolated_mysql.py start 3316` — بياناتُهُ في `qa/datadir-3316`، بجذرٍ بلا كلمةِ مرورٍ، وعلى الحلقةِ المغلقةِ وحدَها.
3. يُصدِّرُ `SHAMSTC_TEST_MYSQL` (الخادمُ + `Connect Timeout=60`).
4. `python qa/legacy_snapshot.py build` ثم يُصدِّرُ `SHAMSTC_LEGACY_UPGRADE_MYSQL`.

البندُ 4 مضافٌ لهذا الدورةِ لسببٍ مباشرٍ: اختبارُ ترقيةِ نسخةٍ قديمةٍ كان `[LegacyCopyFact]` فيتخطّى بصمتٍ في كلِّ تشغيلٍ كاملٍ لأنَّ متغيّرَ البيئةِ لم يضبطْهُ أحدٌ. اليومَ تُبنى اللقطةُ قبلَ كلِّ تشغيلٍ (93 جدولاً، 16 معبّأةٌ اصطناعيّاً، 77 فارغةٌ، 28 صفاً — القياسُ في `qa/logs/legacy-snapshot-<ts>.log`)؛ والتسلسلُ إلزاميٌّ لأنَّ الاختبارَ يرقّي اللقطةَ نفسَها، فإعادةُ التشغيلِ بلا إعادةِ البناءِ تقرأُ مخططاً مُرقّى وتفشلُ. ولو فشلَ البناءُ يطبعُ المُشغّلُ `LEGACY_SNAPSHOT_BUILD=FAILED` على stderr: تخطٍّ بلا سببٍ مكتوبٍ بوابةٌ لم تُقسْ، لا بوابةٌ خضراءُ.

ملاحظةُ تصميمٍ لا تجميلٍ: `legacy_snapshot.py` يرفضُ أيَّ مضيفٍ غيرِ حلقيٍّ في سلسلتيِ الاتصالِ (`require_loopback`)، ويقرأُ المخططَ بـ`--no-data` فلا يمرُّ صِفْرُ صفٍّ من قاعدةِ التطويرِ؛ وإن تعذّرَ الوصولُ إلى 3307 رجَعَ إلى `qa/legacy-schema-dump.sql` المحفوظِ، فلا يتعطّلُ المصبُّ بسبب حاويةٍ متوقفةٍ.

## ٢) الألواحُ التي تُدارُ عليها الاختباراتُ

| اللوحُ | الخادمُ | الدورُ | كيفَ يُقامُ |
|---|---|---|---|
| لوحُ البواباتِ | `127.0.0.1:3316` (عمليةُ mysqld محليةٌ، لا حاويةَ) | قواعدُ `shamstc_*` رميةٌ لكلُّ اختبارٍ | `bash qa/run-tests.sh db` |
| قاعدةُ التطويرِ | `127.0.0.1:3307` (`isp_system`) | مصدرُ مخططِ الترقيةِ القديمةِ فقط | container قائمٌ، لا تكتبُ فيهِ الأدواتُ |
| لوحُ المتصفحِ | `127.0.0.1:3316` قاعدتَا `shamstc_browser_demo` و`shamstc_browser_radius` | فتحُ المساراتِ في متصفحٍ حقيقيٍّ | `qa/browser-plate.env` + `qa/browser_seed.py` |
| الإنتاجُ | حاوياتُ `docker-compose.yml` | لا يُلمَسُ من هذهِ الأدواتِ | قرارُ نشرٍ صريحٌ من المالكِ |

لوحُ المتصفحِ يعملُ ببياناتٍ اصطناعيةٍ بالكاملِ (`Seed:AllowDemoAccounts=true`)، وخادمُ التطبيقاتِ على `:5000`، وVite على `:5173`. كلماتُ مرورِ حساباتِ العرضِ مكتوبةٌ صراحةً في البذرةِ لأنَّها fixture لا سرٌّ، ولا تُستعملُ أبداً على خادومٍ حقيقيٍّ.

## ٣) الخادمُ المعزولُ: ما قِيَسَ عليهِ

من `qa/isolated_mysql.py` ومن `show variables` الحيِّ:

| الضبطُ | القيمةُ | السببُ |
|---|---|---|
| إصدارُ الخادمِ | 8.0.45 | نفسُ السلسلةِ التي يعملُ عليها الإنتاجُ |
| `bind` | `127.0.0.1` فقط، و`--mysqlx=0` | لا منفذَ لأحدٍ خارجَ الطرفيةِ |
| `innodb_buffer_pool_size` | 1G | طبقةُ القاعدةِ تفتحُ قواعدَ رميةً متعددةً في اللحظةِ نفسِها |
| `innodb_flush_log_at_trx_commit` | 0 و`innodb-flush-method=unbuffered` | لوحُ اختبارٍ: لا ضمانَ تحمّلٍ، والسرعةُ مطلوبةٌ |
| `skip-log-bin` | مفعّلٌ | لا حاجةَ لسجلٍّ ثنائيٍّ، وهو يُبطئُ إنشاءَ الجداولِ |
| `max_connections` | 400 | القياسُ: `Max_used_connections` = 142 في التشغيلِ الكاملِ، و`Connection_errors_max_connections` = 0 |
| `thread_cache_size` | 12 (= عددِ المنطقيةِ) | xUnit يشغّلُ 12 مجموعةً متوازيةً |
| `back_log` | 400، و`host_cache_size` 528، و`skip_name_resolve` **OFF** | تركتُها كما في الإنتاجِ كي لا يخضرَ اختبارٌ بسبب تسهيلٍ لا يعرفُهُ الخادومُ الحيُّ |

زمنُ الاتصالِ مقيسٌ بأربعِ مراحلَ في [qa/logs/latency-probe-20261218.txt](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/qa/logs/latency-probe-20261218.txt): خاملٌ (وسيطٌ 88 م.ث، أقصى 137)؛ تحتَ تشغيلٍ كاملٍ باثني عشرَ اتصالاً متزامناً (361-510)؛ تحتَ عاصفةِ DDL اصطناعيةٍ (12×120 جدولاً) مع حِملِ معالِجٍ (وسيطٌ 124، أقصى 153). لا مرحلةَ تجاوزتْ ثانيةً — وهذا ما يقلبُ فرضيةً كانت ستُغلِقُ التحقيقَ: تعثّرُ `Connect Timeout expired` الوحيدُ في التشغيلِ الكاملِ ليس بطأً في قبولِ الخادمِ، فهو محليٌّ في ضغطِ جدولةِ عمليةِ الاختبارِ نفسِها. المعالجةُ سقفُ انتظارٍ صريحٌ (60 ث) لا خفضُ عتبةِ فشلٍ، والدليلُ إعادةُ قياسِ الصنفِ منفرداً: 13/13 في 1 د 8 ث.

## ٤) الأعلامُ التشغيليّةُ: ما هو مُشعَلٌ وما هو مُطفأٌ

قُرِئَت من `appsettings.json` (القيمُ الظاهرةُ هي الافتراضيّاتُ في المستودعِ؛ الإنتاجُ يضبطُها بمتغيّراتِ `__` ):

| المفتاحُ | الافتراضيُّ | ما يُلغيهِ الإطفاءُ |
|---|---|---|
| `Scheduling:Enabled` | **true** | عمالُ الانتهاءِ والتجديدِ |
| `Scheduling:DisconnectOnExpiry` | **false** | لا قطعَ لمشتركٍ حيٍّ بأمرٍ تلقائيٍّ — قرارٌ صريحٌ من المالكِ |
| `Telemetry:Enabled` | **true** | جامعُ حالةِ الأبراجِ (دورةٌ كلُّ `Telemetry:IntervalSeconds` = 45) |
| `Billing:Enabled` + `RunHour`/`RunMinute` | **true** على 01:30 | الفوترةُ الدوريّةُ و`Billing:RenewalInvoiceDaysAhead` = 7 |
| `Backup:CreateDaily` + `MinIntervalHours` | **true** / 20 | دورةُ النسخِ الليليّةُ |
| `Backup:RetentionDays` / `EncryptedKeepCount` | 30 / 30 | الاحتفاظُ بعددِ الأيامِ ثم بالنسخِ المشفّرةِ |
| `Backup:Encryption:Enabled` | **false** | التشفيرُ لا يُشعَلُ بكتابةِ اسمِ المفتاحِ وحدَهِ |
| `Backup:DeletePlainAfterEncrypt` | **false** | النسخةُ الصريحةُ لا تُحذَفُ تلقائيّاً |
| `Backup:IncludeServerConfig` | **true** | حزمةُ `env` داخلَ النسخةِ المشفّرةِ |
| `Backup/Offsite:Enabled` | **false** | الدفعُ الخارجيُّ (rclone) |
| `Analytics:RollupsEnabled` | **false** | تلخيصُ الجلساتِ؛ اللوحاتُ تقرأُ `radacct` مباشرةً |
| `Quota:EnforceEnabled` | **false** | رقيبُ الحِصصِ (يقطعُ مشتركاً، لذلكَ يُدارُ صراحةً) |
| `MikroTikDiscovery:Enabled` | **false** | مسحُ جيرانِ الراوتراتِ |
| `Radio:Control:Enabled` | **false** | أيُّ أمرٍ يخرجُ إلى بطاقةِ راديوٍ |
| `Radio:Telemetry:Enabled` | **false** | جامعُ قياساتِ الراديو |
| `Radacct:IndexesEnabled` / `PartitioningEnabled` | **true** / **false** | فهارسُ الجلساتِ / التقسيمُ (خطوةٌ بنيويّةٌ تحتاجُ قراراً) |
| `Perf:MoneyIndexesEnabled` / `MoneyColumnsNormalized` | **false** | هجرةُ أعمدةِ المالِ |
| `Accounting:GoodsUsdCutoverEnabled` / `PayrollUsdCutoverEnabled` | **false** | تحويلُ التسعيرِ إلى الدولارِ |
| `Seed:AllowDemoAccounts` | **false** | حساباتُ العرضِ لا تُبنى على خادومٍ حيٍّ |
| `Secrets:RevealEnabled` | **false** | بابُ كشفِ الأسرارِ (تفصيلُهُ في SECURITY.md §٥) |
| `MikroTik:Enabled` | **false** | كلُّ ما يلمسُ الراوتراتِ |
| `Radio:AllowInsecureHttp` | **true** | القبولُ بمنفذٍ 80 بلا TLS — مُطفَأٌ افتراضياً في التحكّمِ (`Radio:Control:Enabled=false`) |
| `Radio:AllowLoopbackTargets` | **false** | لا عنوانُ `127.x` لجهازِ راديوٍ |
| `Radius:Reconcile:Enabled` / `Radius:Reconcile:AutoRepair` | **false** / **false** | جردُ الانحرافِ بين اللوحةِ و`radcheck` / اليدُ التي تُصلِحُهُ (بابانِ لا بابٌ واحدٌ، لأنَّ الإصلاحَ `Auth-Type Reject` على ناسٍ حقيقيّينَ) |
| `Radius:StaleSessions:Enabled` / `Radius:StaleSessions:AutoClose` | **false** / **false** | جردُ أسطرِ `radacct` المفتوحةِ بلا نهايةٍ / الإغلاقُ بمفتاحِ السطرِ بعدَ إثباتِ العلبةِ غيابَ الجلسةِ. السقفُ ثابتٌ: `MaxCloses` = 200 و`AlertAt` = 50 و`StaleMinutes` = 15 ([docs/runbooks/stale-sessions.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/stale-sessions.md)) |
| `Jwt:SessionHours` | 5 | عمرُ التوكنِ |

القاعدةُ التي تحكمُ القائمةَ كلَّها: كلُّ ما يغيّرُ حالةً في العالمِ الحقيقيِّ (يقطعُ مشتركاً، يأمُرُ راديوًا، يمسحُ راوترًا، ينقلُ مالاً) يبدأُ **مطفوّاً**، وكلُّ ما يقرأُ فقط يعملُ. التشغيلُ بمتغيّرِ بيئةٍ مثل `Quota__EnforceEnabled=true`، ومن يُشعّلُ بنداً في القائمةِ أعلاه يكتبُ في السجلِّ ماذا أشعلَ ولِمَ.

## ٥) العمالُ الخلفيونَ الثلاثةَ عشرَ

المُسجَّلونَ في [Startup.cs:136-168](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L136):

| العاملُ | بوابةُ الإشعالِ | دورتُهُ | إن تعثّرَ |
|---|---|---|---|
| `ExpirationService` | `Scheduling:Enabled` | انتهائاتٌ وتجديداتٌ | لا يعملُ شيءٌ تلقائيّاً؛ القطعُ يحتاجُ `DisconnectOnExpiry` |
| `BackupMaintenanceService` | `Backup:CreateDaily`، فاصلُ `MinIntervalHours` | نسخةٌ + تشفيرٌ + دفعٌ خارجيٌّ + احتفاظٌ | `BackupHealthCheck` يسمّي السببَ، والصحّةُ تصيرُ Unhealthy/Degraded |
| `TowerTelemetryWorker` | `Telemetry:Enabled` (true) | كلُّ `Telemetry:IntervalSeconds` = 45 ث | تُعطى البطاقةُ حالةَ «لا أعرفُ» لا «متصلٌ» |
| `MikroTikDiscoveryWorker` | `MikroTikDiscovery:Enabled` (false) | كلُّ `IntervalMinutes` = 5، و`MaxParallelRouters` = 3 | لا اكتسابَ أجهزةٍ، واللوحةُ تقرأُ ما هو مسجَّلٌ فقط |
| `BillingAutomationJob` | `Billing:Enabled` (true) | 01:30 | فاتورةٌ لم تصدرْ → تُرى في اللوحةِ لا في صمتٍ |
| `RadacctMaintenanceService` | `Radacct:IndexesEnabled` (true) | 02:00 | فهارسُ/تنظيفُ الجلساتِ يتأخّرُ؛ `PostauthKeepDays` = 180 من `appsettings.json` لا من `.env` (الفجوةُ موثّقةٌ في [docs/runbooks/radpostauth-partitioning.md §٣](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radpostauth-partitioning.md)) |
| `UsageRollupService` | `Analytics:RollupsEnabled` (false) | كلُّ `Analytics:IntervalMinutes` = 15 singleton مُشغَّلٌ من نفسِ النسخةِ | `/api/analytics/rebuild` يستدعي العاملَ نفسَهُ لا نسخةً ثانيةَ من الحالةِ |
| `QuotaGuardService` | `Quota:EnforceEnabled` (false) | كلُّ `Quota:IntervalMinutes` = 5 | لا قطعَ بالحِصةِ؛ `SendCoaDisconnect` يحتاجُ قراراً ثانياً |
| `HrFridayGrantWorker` | بلا بوابةٍ — فاصلٌ ثابتٌ 6 ساعاتٍ | جمعاتُ «حاضر» | idempotent: كلُّ يومٍ له سجلٌّ أو بصمةٌ يُتخطّى، وإعادةُ تشغيلِ الحاويةِ لا تُضاعفُ شيئاً |
| `RadioTelemetryWorker` | `Radio:Telemetry:Enabled` (false) | كلُّ `IntervalSeconds` = 300، مع تصفيةِ `TargetDeviceIds`/`TargetTowerIds` | لا عيناتٍ جديدةً؛ الاحتفاظُ 30 يوماً للقياساتِ و90 للتنبيهاتِ المغلقةِ |
| `OutboxRetryWorker` | بوابةُ القناةِ في الإعداداتِ (`messaging_*`)؛ لا بوابةَ بيئةٍ للإشعالِ | كلُّ `Messaging:Retry:SweepMinutes` = 5 د، 45 ث الأولى | لا شيءَ يخسَرُ: سطرٌ يبقى Pending حتى الدورةِ التالية، والتقاعدُ بـ`RetireAfterHours` = 72 ساعةً يُغلِقُ بالسببِ لا بالحذفِ (`docs/runbooks/outbox-stuck-messages.md`) |
| `RadiusReconcileWorker` | بوابتانِ: `Radius:Reconcile:Enabled` (false) للجردِ و`AutoRepair` (false) لليدِ | كلُّ `Radius:Reconcile:IntervalMinutes` = 60 د، 45 ث الأولى، وسقفُ `MaxRepairs` = 20 في الدورةِ | دورةٌ تسقطُ لا تُسقِطُ الحاويةَ: الانحرافُ باقٍ في القاعدةِ يُقرَأُ الدورةَ القادمةَ (`docs/runbooks/radius-drift-reconcile.md`) |
| `StaleSessionWorker` | بوابتانِ: `Radius:StaleSessions:Enabled` (false) للجردِ و`AutoClose` (false) للإغلاقِ | كلُّ `Radius:StaleSessions:IntervalMinutes` = 10 د، 45 ث الأولى، و`ScanRows` = 300 و`MaxCloses` = 200 و`AlertAt` = 50 | لا إغلاقَ بلا جوابٍ من العلبةِ: صامتٌ لم تُجِبْ علبتُهُ يُترَكُ ويُذكَرُ في `auditlogs` بسببِهِ وساعتِهِ (`docs/runbooks/stale-sessions.md`) |

قاعدةُ العملِ: عاملٌ يلمسُ العالمَ الخارجيَّ لا يُشعَّلُ بضربةِ نشرٍ، وعاملٌ يقرّرُ مالاً يجبُ أن يكونَ الإثباتُ عليهِ في البوابةِ قبلَ الإشعالِ (انظرْ `HrFridayGrantTests` و`UsageRollupTests`).

## ٦) الفحصُ الصحّيُّ وماذا يرى السائلُ

| المسارُ | الدخولُ | ما يقولُ |
|---|---|---|
| `/health` | مجهولٌ (AllowAnonymous صراحةً) | فحصُ `database` (وسمُ live) فقط — حياةُ القاعدةِ |
| `/health/backup` | مجهولٌ (AllowAnonymous)، لكنَّهُ طرفيٌّ محليٌّ أو عنوانٌ في `Backup:HealthAllowedIps` وإلّا 404 ([Middleware/BackupHealthRestrictionMiddleware.cs:27-43](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Middleware/BackupHealthRestrictionMiddleware.cs#L27)) | `BackupHealthCheck`: عمرُ أحدثِ نسخةٍ، حجمٌ صفرٌ، تشفيرٌ مُشعَلٌ بلا ملفٍ مشفّرٍ، فشلُ الدفعِ الخارجيِّ. **انتبهْ**: حتى يُنشَر نقلُ الحاجزِ إلى رأسِ المسارِ (2026-12-21، البندُ 250) يبقى القرارُ على عنوانٍ قد تكونُ ترويسةٌ كتبَتْهُ لا اتصالٌ — التفصيلُ في [docs/runbooks/security-incident.md §٨](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) |
| `/api/schema/status` | مجهولٌ | حالةُ مخططِ `DatabaseUpgrader`: هل رُقّيَ، وكم فشلَ من 2123 عبارةٍ |

السببُ الواحدُ لإظهارِ هذينِ المسارينَ بلا توكنٍ: فحصُ `docker-compose healthcheck` لا يحملُ ورقةَ دخولٍ، ولو أُغلقَا لصارت الحاويةُ «مريضةً» بلا عطلٍ. السقفُ أن ما يُعلَنُ للعالمِ يجبُ أن يكونَ قراراً لا سهواً — لذلكَ مكتوبٌ هنا وفي SECURITY.md.

فشلُ الإقلاعِ لا يضيعُ: `Program.cs` يلفُّ التهيئةَ ويستدعي `DatabaseUpgrader.RecordStartupFailure(ex)`، و`UseContentRoot(AppContext.BaseDirectory)` يضمنُ أن تُقرأَ الملفاتُ من مجلدِ النشرِ لا من مجلدِ الاستدعاءِ — ومن يقلعُ من systemd بـ`WorkingDirectory` مختلفٍ لا يفقدُ `appsettings.json`.

قائمةُ تحذيراتِ الإقلاعِ (`_startupWarnings`) تُبنى حينَ يتناقضُ الإعدادُ مع نفسِهِ، مثلُ أن يطلبَ المالكُ دفعاً خارجيّاً (`Backup:Offsite:Enabled=true`) مع إطفاءِ التشفيرِ — عندها لا يُدفعُ شيءٌ أبداً، فالنظامُ يسمّي التناقضَ عندَ الإقلاعِ بدلَ أن يُظهرَ «نسخةً ناجحةً» كلَّ ليلةٍ.

## ٧) النسخُ والاستعادةُ والأمانُ حولَهما

مفاتيحُ مجموعةِ النسخِ (قيمُها لا تُطبَعُ): `Backup:Directory`، `RetentionDays`، `CreateDaily`، `MinIntervalHours`، `EncryptedKeepCount`، `DeletePlainAfterEncrypt`، `IncludeKeyRing`، `IncludeServerConfig`، `ConfigRoot`، `HealthMaxAgeHours` (36)، `Backup:Encryption:Enabled|Verify|Passphrase|PassphraseFile`، و`Backup:Offsite:Enabled|Tool|Remote|KeepCount`.

الفحوصُ الحيّةُ التي تُديرُها البواباتُ: `BackupHealthTruthTests` (كلُّ حكمٍ يحملُ شاهدَ الدفعِ الخارجيِّ)، `BackupPlainLeakTests` (وسيطةُ التفريغِ لا تكتبُ خارجَ المجلدِ)، وحارسُ الاستعادةِ الذي يرفضُ استعادةَ نسخةٍ بلا بصمةٍ مطابقةٍ. قرارُ `DeletePlainAfterEncrypt=false` مقصودٌ: حذفُ الصريحةِ قبلَ إثباتِ أنَّ المشفّرةَ تُفتحُ يخسرُ الاثنينِ.

قبلَ أيِّ تشغيلٍ على خادومٍ حيٍّ، وبترتيبٍ لا يُكسَرُ:
1. نسخةٌ يدويّةٌ خارجُ دورةِ العمالِ + تحققٌ من حجمِها (لا حجمَ صفرَ).
2. قراءةُ `/api/schema/status` للتأكدِ أنَّ المخططَ مُرقّى وأنَّ `Failures` فارغةٌ.
3. أمرُ التدويرِ إن لزمَ: `rotate-secrets.sh` بلا `--apply` يطبعُ خطةً فقط؛ مع `--apply` يغيّرُ كلماتِ مرورٍ حقيقيةً — لا يُجرى إلا بأمرٍ صريحٍ وبلا ضغطِ ساعاتِ الذروةِ.

## ٨) طبولوجيا الحاوياتِ كما هي في المستودعِ

`docker-compose.yml` — **11 حاويةً**: `isp_mysql` (mysql:8.0)، `isp_redis` (redis:7-alpine)، `isp_radius` (بناءٌ محليٌّ، `network_mode: host` بلا NAT لحزمِ RADIUS ومنفذِ CoA 3799)، `isp_backend` (shamstc-api:latest)، `isp_analytics` (shamstc-analytics:latest)، `isp_zk_puller` (shamstc-zk-puller:latest، host بلا منافذِ)، `isp_evolution_db` (postgres:16-alpine)، `isp_evolution`، `isp_wa_bridge`، `isp_frontend`، `isp_caddy` (caddy:2-alpine).

المنافذُ المنشورةُ — وكلُّها على `127.0.0.1` ما عدا الحافةَ:

| الحاويةُ | النشرُ |
|---|---|
| `isp_mysql` | `127.0.0.1:${MYSQL_PUBLISH_PORT:-3309}:3306` |
| `isp_redis` | `127.0.0.1:${REDIS_PUBLISH_PORT:-6379}:6379` |
| `isp_backend` | `127.0.0.1:${BACKEND_PUBLISH_PORT:-5000}:5000` |
| `isp_evolution` | `127.0.0.1:${EVOLUTION_PUBLISH_PORT:-8081}:8080` |
| `isp_frontend` | `${WEB_PUBLISH_BIND:-0.0.0.0}:${WEB_PUBLISH_PORT:-8080}:8080` |
| `isp_caddy` | `80:80` و`443:443` |

`isp_analytics` بلا منفذٍ منشورٍ عمداً (لا سبيلَ إلى 8000 من خارجِ الشبكةِ الداخليةِ)، و`isp_radius` و`isp_zk_puller` بوضعِ المضيفِ لأنَّ Docker يرفضُ `ports:` مع `network_mode: host`. القاعدةُ المستخلصةُ: إذا أردتَ منفذاً جديداً فاضبطْهُ على `127.0.0.1` أولاً، ثم قرّرْ مَن يمرُّ عبرَ الحافةِ — `WEB_PUBLISH_BIND=127.0.0.1` عندَ الوقوفِ خلفَ caddy كي لا تخرجَ الواجهةُ HTTP صريحاً جوارَ HTTPS.

## ٩) عِللٌ قياسيّةٌ وحلُولُها المجرّبةُ

| العَرَضُ | السببُ المُثبَتُ | العلاجُ |
|---|---|---|
| أولُ نداءِ API من المتصفحِ المعلَّمِ يتوقفُ 60 ث ثم يفشلُ | `frontend/vite.config.ts:17-23` يوجّهُ الوكيلَ إلى `127.0.0.1:5050` بينما `frontend/src/services/api.ts:6-7` يضعُ الأساسَ على `http://localhost:5000/api`؛ الخداعُ أنَّ axios يتجاوزُ الوكيلَ في التطويرِ فيذهبُ إلى 5000، ومن يفتحُ `/api` مباشرةً على 5173 يعلقُ على 5050 | شغّلِ الخادمَ على المنفذينِ أو وحّدِ الرقمَ؛ الوثيقةُ تسمّي العطبَ لأنَّ «التطبيقُ بطيءٌ» تشخيصٌ كاذبٌ يضيّعُ ساعاتٍ |
| `vitest is not recognized` | مجلدُ `node_modules` فارغٌ بعدَ تنظيفٍ | `npm ci` داخلَ `frontend/` ثم `bash qa/run-tests.sh frontend` |
| تحذيرُ `mysql: Switching to the default character set 'utf8mb4'` | الطرفيةُ على ترميزِ cp720 العربيةِ | تحذيرٌ لا عطلٌ؛ لا يُقرأُ منه شيءٌ، وتُضافُ `--default-character-set=utf8mb4` حينَ يلزمُ |
| العربيةُ في مخرَجِ الطرفيةِ غيرُ مقروءةٍ | ترميزُ نافذةِ konsol على Windows | اكتبِ النتائجِ في ملفٍ بترميزِ UTF-8 (كلُّ سجلاتِ `qa/logs/`) ثم اقرأْها بالأدواتِ لا بـ`cat` |
| `qa/instance.json` يقولُ pid غيرُ الذي يملكُ المنفذَ | الملفُ كتبتْهُ عمليةُ إقلاعٍ قديمةٌ؛ القياسُ: يسجّلُ 49536 بينما `netstat` يُظهرُ من يملكُ 3316 فعلاً | صدّقِ الشبكةَ: `netstat -ano | grep 3316`، ثم أعدِ `python qa/isolated_mysql.py start` |
| صنفٌ واحدٌ يفشلُ بـ`Connect Timeout expired` ثم ينجحُ منفرداً | ضغطُ جدولةٍ داخلَ مضيفِ الاختباراتِ (12 مجموعةً متوازيةً، مجموعُ مددٍ 5776 ث في جداريةِ 1198 ث) | سقفُ انتظارٍ 60 ث في `SHAMSTC_TEST_MYSQL` + إعادةُ تشغيلٍ كاملةٍ للإثباتِ؛ التفاصيلُ في §٣ وفي ملفِ القياسِ |
| ضجيجُ `SecretProtector` في سجلاتِ لقطةٍ مستعادةٍ | مفاتيحُ DataProtection ليست مع النسخةِ | متوقعٌ على لقطةٍ؛ لا يُقرأُ سرٌّ من نسخةٍ مستعادةٍ بمفاتيحَ أخرى |
| «شاشةٌ بيضاءُ» عندَ رابطٍ عميقٍ مثلَ `/clients/edit/7` | `base: './'` في Vite يجعلُ الأصولَ تُطلبُ من مسارٍ أبويٍّ و`try_files` تُعيدُ index.html بدلَ السكربتِ | `base: '/'` مضبوطٌ حالياً؛ الشرحُ مكتوبٌ فوقَ السطرِ في `vite.config.ts` |

## ١٠) لا يُفعَلُ من هذهِ الأدواتِ إلا بأمرٍ صريحٍ

1. النشرُ على الخادومِ الحيِّ (بناءٌ، صورةً، إعادةَ حاويةٍ) — لا يُجرى إلا بكلمةِ المالكِ وبعدَ خضرةِ البواباتِ.
2. `ALTER`/`DROP` على قاعدةِ الإنتاجِ، وتشغيلُ `DatabaseUpgrader` عليها خارجَ دورةِ الإقلاعِ.
3. `rotate-secrets.sh --apply`، لأنَّهُ يغيّرُ كلماتِ مرورٍ حقيقيةً ويعيدُ خلقَ مستعملي MySQL.
4. إشعالُ `Quota:EnforceEnabled` أو `Scheduling:DisconnectOnExpiry` أو `Radio:Control:Enabled` بلا إثباتٍ على لوحٍ — كلُّ واحدٍ يقطَعُ أو يأمُرُ في العالمِ الحقيقيِّ.
5. طباعةُ قيمةِ سرٍّ في سجلٍّ أو ردٍّ أو وثيقةٍ؛ الجردُ باسمِ المفتاحِ وطولِهِ لا بنصِّهِ.
6. قراءةُ بياناتِ مشتركينَ حقيقيينَ في اختبارٍ — البذرةُ اصطناعيةٌ والحارسُ (`IsolationGuardTests`، 14/14) يرفضُ أسماءَ القواعدِ الحيّةِ.

## ١١) متى عُدِّلتَ شيئاً: قائمةُ ما قبلَ الإعلانِ

- `bash qa/run-tests.sh unit` ثم `db` (لا تُعلَنْ نتيجةً من طبقةٍ واحدةٍ وتسمّيَها كلَّ النظامِ).
- غيَّرتَ الواجهةَ؟ `bash qa/run-tests.sh frontend` ثم افتحِ المسارَ في متصفحٍ حقيقيٍّ (الطريقةُ موثّقةٌ في [E2E-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/E2E-RESULTS.md)).
- غيَّرتَ مخططاً؟ `DatabaseUpgrader` يعملُ مرّتينِ متتاليتينِ على لقطةٍ، والثانيةُ يجبُ أن تكونَ بلا أثرٍ.
- غيَّرتَ سلوكَ المالِ أو العهدةِ أو المواردِ البشريةِ؟ لا تُغيّرْ قبلَ إثباتٍ: الصنفُ المعنيُّ + `MultiCurrencyAccountingTests` أو `Custody*` أو `Hr*`.
- لا بناءً أخضرَ يعني نظاماً صحيحاً: البناءُ يثبتُ الترجمةَ فقط.

## ١٢) قناةُ الإنذارِ التشغيليِّ: من قرصٍ وشهادةٍ إلى رقمٍ واحدٍ

الأعطالُ التي تُسقطُ اللوحةَ نفسَها لا تُخبِرُ عنها اللوحةُ: قرصٌ يمتلئُ فتسقطُ MySQL،
وشهادةٌ تنتهي فتُغلَقُ بوابةُ العميلِ. الحلقةُ هنا صغيرةٌ: فحصٌ على المضيفِ → `Scripts/notify-wa.sh`
→ `docker exec` داخلَ `isp_wa_bridge` → `/notify` → رقمُ المشغّلِ وحدَهُ.

| الحلقةُ | ما يثبُتُ بالمصدرِ |
|---|---|
| `wa-bridge/bridge.py` (`/notify`) | القرارُ على `client_address` لا على ترويسةٍ (#250 نفسُهُ)، سقفٌ يوميٌّ 40 وفجواتٌ للمستوياتِ (0/600/3600 ث) وبصمةُ نصٍّ لساعةٍ، والإنذارُ في رأسِ الطابورِ لا في آخرِهِ، والرسالةُ الأطولُ من `MAX_TEXT` تُردُّ 400 معَ عدٍّ في `/health` (`oversize_refused`) لأنَّ الإلقاءَ ليس تأجيلاً، ولا رقمَ للمشغّلِ في أيِّ ردٍّ |
| `wa-bridge/notify_cli.py` | يركبُ داخلَ صورةِ الجسرِ: `BRIDGE_TOKEN` من بيئةِ الحاويةِ فلا يظهرُ في `ps` ولا في سجلِّ cron، والنصُّ من stdin فلا تُخرِبُهُ الاقتباساتُ |
| `Scripts/notify-wa.sh` | بلا حاويةٍ عاملةٍ يخرجُ 1 بصوتٍ عالٍ — الفحصُ الذي لا يصلُ يجبُ أن يُرى مفشولاً لا ناجحاً |
| `Scripts/cert-expiry-check.sh` | يسألُ الطرفَ الحيَّ (`openssl s_client`) لا ملفاتِ Caddy: ملفٌ جديدٌ لم يُحمَّلْ شهادةٌ ميتةٌ عندَ البابِ |
| `Scripts/disk-check.sh` | `df -P` و`df -Pi` معاً: مساحةٌ حرةٌ كافيةٌ وعقدَ inodes ممتلئٌ يمنعُ الكتابةَ مثلَها، ولا يحذفُ شيئاً أبداً |
| `Scripts/check-radius-rejects.sh` | يعدُّ من `radpostauth` بنافذةٍ زمنيةٍ ثمَّ يُصنِّفُ الرفضَ أربعةَ أصنافٍ، ولا يحكمُ بالمجموعِ إلا معَ `--total-gate` وبسقفٍ واحدٍ 6,000 تحذيراً لا حرجَ معه: 2,478 رفضاً في الساعةِ خطُّ أساسٍ مقيسٌ، والعطلُ هو الرفضُ لحسابٍ سارٍ (8 في الساعةِ) — `SELECT` واحدٌ لا كتابةَ في `radcheck`، ولا حكمَ حين تسقطُ القاعدةُ (خروجٌ 3) |
| `Scripts/audit-weekly-review.sh` | عينٌ على `AuditLogs` وحدَها (أربعَ عشرةَ عدّةً في أنبوبِ stdin واحدٍ، 126 مللي ثانيةً لكلِّ جولةٍ): تفصلُ البصمةَ الآليّةَ عن اليدِ البشريّةِ لأنَّ 76% من الأسطرِ بصَّامةٌ، وتُحصِي الكشفَ الحسّاسَ بفاعلِهِ والسطرَ بلا اسمٍ خارجَ الكتّابِ الآليّينَ وقيمةَ `Outcome` خارجَ العقدِ، وتصحو على أيِّ قيمةِ سرٍّ بقيَتْ في `Details` عدّاً بلا نصٍّ — الملخّصُ محدودٌ بـ3,900 حرفٍ لأنَّ الجسرَ يلقي ما زادَ على 4,000 ولا يُرجِعُهُ أبداً، ولا حكمَ حين تسقطُ القاعدةُ (خروجٌ 3) |

الحارسُ `WaAlertGuardTests` (ستةَ عشرَ فحصاً) يقرأُ الملفاتَ المصدريّةَ نفسها، لأنَّ الخطأَ في
هذهِ القناةِ صامتٌ: لا اختبارَ وحدةٍ آخرَ يلمسُ رقمَ مشغّلٍ ولا قرصَ مضيفٍ. وسلوكُ البابِ
نفسِهِ مقيسٌ في `wa-bridge/test_notify.py` — ثلاثةٌ وثلاثونَ اختباراً خارجَ بوابةِ dotnet (تُجرى وحدها:
`cd wa-bridge && python -X utf8 test_notify.py`).

ما لا يفعَلُهُ النظامُ: لا ينشرُ منفذاً للجسرِ على المضيفِ، ولا يوسّعُ `WA_NOTIFY_NETS`
(حلقةُ الوصولِ فقط)، ولا يحذفُ ملفاً ليُفرِّغَ قرصاً، ولا يجدّدُ شهادةً. التركيبُ وجدولةُ
الفحوصِ ورموزُ الخروجِ في [docs/runbooks/monitoring-alerts.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/monitoring-alerts.md).
