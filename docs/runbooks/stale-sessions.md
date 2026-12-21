# الجلساتُ البائتةُ: أسطرُ radacct بلا Stop — جردٌ أوّلٌ، وإغلاقٌ بإثباتٍ من العلبةِ

البندُ 2.6 من الدفعةِ الثالثةِ (#256). سطرُ `radacct` بلا `acctstoptime` يعني أنَّ الراديوسَ
لم يسمَعِ الانقطاعَ، لا أنَّ الجلسةَ منقطعةٌ. هو ليس زينةً في جدولٍ: الخطُّ الشبحيُّ يحجزُ
`Simultaneous-Use` (93 حساباً بقيتْ محجوزةَ الحدِّ اثنتي عشرةَ ليلةً حتى سألَ المالكُ)،
ويرفَعُ رقمَ «المتصلين» على الشاشةِ، ويترُكُ العدَّادَ بلا زمنٍ. بالمقابلِ إغلاقُ سطرٍ
جلستُهُ حيّةٌ شطبُ وقتٍ في الفوترةِ و«غيرُ متصلٍ» أمامَ مشتركٍ يبحرُ الآنَ — فالخطأُ
مكلِّفٌ في الاتجاهينِ، والحلُّ ليسَ `UPDATE` على الاسمِ.

الجالِبُ إذنْ لا يُغلِقُ بالصمتِ: الصمتُ يُرشِّحُ للسؤالِ، والجوابُ من الراوترِ نفسِهِ
(جلساتُ PPP/HotSpot + ARP) هو ما يُغلِقُ. ومن لم تُعرَفْ علبتُهُ أو لم تُجِبْ يبقى سطرُهُ
مفتوحاً ويُكتَبَ سببُ ذلكَ في auditlogs.

## ١) علامةُ الخطرِ: كيف تُجرِّدُ بلا أن تكتبَ؟

```bash
# جردٌ لا أكثرُ: البابُ لا يُفتَحُ من هنا، واليدُ خلفَ AutoClose في البيئةِ.
# قِيسَ 2026-12-21 أنَّ /api/Radius/stale-sessions=401 بلا توكنٍ، فالبابُ محميٌّ قبلَ النشرِ.
TOKEN="…"   # توكنُ موظفٍ بدورِ Admin، لا سرٌّ يُكتَبُ في ملفٍ
curl -s -H "Authorization: Bearer $TOKEN" \
  "http://127.0.0.1:8080/api/Radius/stale-sessions?take=100" | python3 -m json.tool

# أو قراءةُ ما فعلتْهُ آخرُ دوراتِ العاملِ (سطرٌ لكلِّ دورةٍ بعدَ Enabled=true)
docker logs isp_app --since 60m 2>&1 | grep -a "الجلساتُ البائتةُ" | tail -8
```

الحقولُ التي تُحكِمُ الحكمَ: `RadiusReachable` (إن كانتْ `false` فكلُّ ما تحتَها مجهولٌ لا
صفرٌ)، `MikroTikEnabled` (بـ`false` لا سطرَ يُثبَتُ غيابُهُ إطلاقاً)، `Findings` عدٌّ لكلِّ
حُكمٍ، `Ghosts`، `Closed`، `SilentUnproven`، `RowsOmitted`، `SkippedByCeiling`، وسطرٌ
لكلِّ علبةٍ في `RouterSummaries` (هل سألناها؟ هل أجابت؟ كم جلسةً عندَها؟)، و`Rows[]`
بسبعينَ سطرٍ غيرِ حيٍّ كحدٍّ أعلى مع `Verdict` و`Reason` و`QuietMinutes` بالعربيةِ كما
تُعرَضُ.

## ٢) الهيستوغرامُ الذي ثبّتَ العتبةَ — قراءةٌ فقط على الإنتاجِ 2026-12-21

```bash
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system -e "
select
  count(*) open_rows,
  sum(coalesce(acctupdatetime,acctstarttime) <= now() - interval 5 minute)  ge5,
  sum(coalesce(acctupdatetime,acctstarttime) <= now() - interval 15 minute) ge15,
  sum(coalesce(acctupdatetime,acctstarttime) <= now() - interval 60 minute) ge60,
  max(timestampdiff(minute, coalesce(acctupdatetime,acctstarttime), now())) max_quiet,
  min(acctupdatetime) oldest_update, now() at_probe
from radacct where acctstoptime is null"'
```

| ما قِيسَ | القيمةُ |
|---|---|
| أسطرٌ مفتوحةٌ | **304** (كانتْ 278 عندَ تشخيصِ #255 فجرَ اليومِ نفسِهِ — تتراكمُ بلا حارسٍ) |
| صمتٌ ≥ 5 د / ≥ 15 د / ≥ 60 د | **0 / 0 / 0** |
| أقصى صمتٍ مرصودٍ | **1 دقيقةٌ** |
| `min(acctupdatetime)` لحظةَ السؤالِ | 07:47:49 مقابلَ `now()` = 07:48:52 |
| التقسيمُ على العلبِ | 10.200.0.3 → 213 · 10.200.0.5 → 46 · 10.200.0.4 → 45 |
| حساباتٌ تحملُ سطرينِ مفتوحينِ | **0** (فلا تكرارَ يفسدُ العدَّ) |
| `acctinterval` المكتوبُ في الأسطرِ | 60 → 299 · 61 → 4 · NULL → 1 |

هذا الجدولُ ينقضُ فرضيةً كانتْ في تعليقاتِ الشيفرةِ: بروفايلاتُ البوابةِ عندَنا
`radius-interim-update=received`، أيْ أنَّ العلبةَ تُرسِلُ التحديثَ الدوريَّ الذي *يمنحُها إيّاهُ
Access-Accept*، لا تحديثاً عندَ كلِّ حركةٍ. وبما أنَّ `Acct-Interim-Interval=60` موجودٌ فعلياً
في 303 من 304 سطراً (299 تكتبُ 60 وأربعةٌ تكتبُ 61)، فالمحاسبةُ تصلُ **بالوقتِ** لا بالحركةِ — وصمتٌ خمسَ عشرةَ دقيقةً
علامةُ انقطاعٍ حقيقيةٍ لا مجرَّدُ هدوءِ مستخدمٍ. لذلكَ العتبةُ 15 دقيقةً = خمسةُ أضعافِ
إيقاعِ المحاسبةِ المقيسِ، ولا تُبلَعُ بتأخّرِ سطرٍ أو باثنينِ.

ومعَ ذلكَ العتبةُ عتبةُ **سؤالٍ** لا عتبةَ **إغلاقٍ**: السطورُ الصامتةُ ليستْ أمناً، إذْ
يكفي أنَّ نفقَ برجٍ سقطَ ليصمتَ كلُّ سطرٍ عليهِ وجلساتُ أصحابِهِ حيّةٌ على الهواءِ — وهذا
هو نفسُ ما أبقَى 304 أسطرَ مفتوحةً بلا خطأٍ واحدٍ في اللوحةِ.

## ٣) ما الذي يقرّرُهُ الجالِبُ؟

العاملُ `StaleSessionWorker` ([Services/StaleSessionWorker.cs](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/StaleSessionWorker.cs))
يبدأُ بعدَ 45 ثانيةً من الإقلاعِ ثمَّ كلَّ `Radius:StaleSessions:IntervalMinutes` (10 د)
ينادي `RunAsync(_autoClose)`. القرارُ نفسُهُ في
[Services/StaleSessionPolicy.cs](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/StaleSessionPolicy.cs)
بلا قاعدةٍ ولا شبكةٍ، وهو الترتيبُ لا الرقمُ ما يمنعُ الخطأَ:

1. **لا بطاقةَ NASٍ لهذا العنوانِ** → `unknown-nas`: لا أحدَ يُسأَلُ، فلا إغلاقَ.
2. **العلبةُ لم تُجِبْ** → `unproven`: نصفُ جوابٍ ليس جواباً (جلساتُ PPPoE وحدها أو ARP
   وحدهُ لا تُثبِتُ غياباً)، فالصمتُ هنا جهلُنا لا روايةُ الراوترِ.
3. **العلبةُ تحملُ الجلسةَ** → `live`، مهما بلغَ عمرُ السطرِ: اسمُ المستخدمِ (بعدَ تجريدِ
   الـrealm) أو عنوانُهُ في ARP أو `acctsessionid` — حضورٌ واحدٌ يُبطِلُ الاستنتاجَ.
4. **بدأتْ بعدَ لحظةِ السؤالِ** → `racing`: الجوابُ لا يغطّيها، تُعادُ الدورةُ القادمةَ.
5. **أحدثُ من المهلةِ** → `young`؛ **بلا `acctstarttime`** → `no-start` (العمرُ مجهولٌ).
6. **أجابتْ ولا أثرَ عندَها + صمتٌ ≥ `StaleMinutes`** → `ghost`: وهو الحكمُ الوحيدُ
   الذي لهُ يدٌ، والكتابةُ `acctstoptime=NOW()` و`acctterminatecause` بمفتاحِ السطرِ.

لا إنشاءَ جلسةٍ، ولا حذفَ سطرٍ، ولا كتابةَ `acctsessiontime`: من يكتبُ مدةً عندَ الإغلاقِ
يُحاسبُ مشتركاً على وقتٍ لم يُمضِه. العبارةُ تحملُ شروطَها داخلَها (`acctstoptime IS NULL`
وصمتُ المهلةِ **بساعةِ القاعدةِ**، لا بساعةِ الحاويةِ)، فرجوعُ صفرٍ يعني أنَّ الشبكةَ سبقتْنا
بسطرِ Stop — «لم يُغلَقْ منّا» لا «فشلتِ الكتابةُ».

ثلاثةُ حواجزَ قبلَ أيِّ كتابةٍ: **الجردُ أولاً** (`apply=false` يخرجُ قبلَ أن تلمسَ اليدُ
سطراً)، **السقفُ** (`MaxCloses`، والباقي `SkippedByCeiling` لا يُلغى بل تُدرِكُهُ الدورةُ
القادمةُ)، و**التسميةُ** (لا يُغلَقُ اسمٌ، بل `radacctid`).

## ٤) المفاتيحُ

| المفتاحُ | الافتراضيُّ | معناهُ |
|---|---|---|
| `RADIUS_STALE_ENABLED` | **false** | هل تُجرَّدُ الدورةُ أصلاً؟ مطفأٌ = سطرُ تحذيرٍ في اللوجِ لا صمتٌ |
| `RADIUS_STALE_AUTO_CLOSE` | **false** | هل تمدُّ اليدُ؟ مفتوحٌ مع مغلقٍ = جردٌ كلَّ عشرِ دقائقَ بلا كتابةٍ |
| `RADIUS_STALE_INTERVAL_MINUTES` | 10 | دورةُ العاملِ، مقصوصةٌ على ≥5 |
| `RADIUS_STALE_QUIET_MINUTES` | 15 | دقائقُ الصمتِ التي تُرشِّحُ للسؤالِ، مقصوصةٌ على 1–1440 |
| `RADIUS_STALE_MAX_CLOSES` | 200 | سقفُ الإغلاقاتِ في الدورةِ، مقصوصٌ على 0–**200** في الكودِ |
| `RADIUS_STALE_ALERT_AT` | 50 | عددُ الإغلاقاتِ الذي يرفعُ تنبيهاً، مقصوصٌ على ≥1 |
| `RADIUS_STALE_SCAN_ROWS` | 300 | كم سطراً مفتوحاً تُقرَأُ في الدورةِ، مقصوصٌ على ≤500 |
| `RADIUS_STALE_TERMINATE_CAUSE` | `Stale-Timeout` | القيمةُ المكتوبةُ في `acctterminatecause` |

الافتراضيُّ `false` في البابَينِ معاً في أربعةِ مواضعَ: `appsettings.json` و
`docker-compose.yml` (`:-false`) و`.env.example` و`GetValue(..., false)` في الكودِ — فخطأُ
طباعةٍ في `.env` لا يُشرِّعُ يداً كاتبةً. السقوفُ في الكودِ لا في النصِّ، لأنَّ قيمةً فاحشةً
في البيئةِ يجبُ أن تُقَصَّ ولا تُترَكَ تُغلِقُ مئةَ ألفِ سطرٍ أو تُغرِقُ RouterOS
بـ«max number of connections».

`RADIUS_STALE_TERMINATE_CAUSE` تمرُّ بتنظيفٍ صارمٍ: حروفٌ لاتينيةٌ وأرقامٌ و`-` و`_` فقط،
ودونَ 33 حرفاً، وإلا عادتْ إلى الافتراضِ `Stale-Timeout`. السببُ أنَّ العمودَ يُقارَنُ نصّاً في
الاستعلاماتِ، وصيغةٌ فيها مسافةٌ أو حرفٌ عربيٌّ تُخرِجُ سطورَنا من كلِّ عدٍّ لاحقٍ بلا
خطأٍ واحدٍ في السجلِّ. التنظيفُ اليدويُّ السابقُ (المهمةُ #55) كتبَ `Lost-Carrier` على 233
سطراً، فمن أرادَ توحيدَ السببِ في قاعدةٍ فيها الصيغتَينِ يسمّيهِ هنا — لا بنصٍّ مضمّنٍ.

## ٥) التنبيهُ والفحصُ بعدَ أيِّ تغييرٍ

الفورةُ (≥ `AlertAt` إغلاقاً في دورةٍ) تكتُبُ سطرَ `auditlogs` بحالةِ `Warning`،
وسطراً في اللوجِ، ولا تُنادي بنفسِها: `/notify` على جسرِ واتسابٍ حلقيٌّ (loopback-only)
لا يصلُ من داخلِ التطبيقِ، فالرسالةُ تسمّي الأمرَ الذي يناديهِ المشغّلُ:

```bash
bash Scripts/notify-wa.sh critical "جلساتٌ بائتةٌ: 60 إغلاقاً في دورة"
```

طبقةُ السياسةِ والدورةِ والأبوابُ تُقاسُ بالتطفيرِ لا بالمُصادقةِ:

```bash
dotnet test tests/ISPSystem.Tests/ISPSystem.Tests.csproj -c Release \
  --filter "FullyQualifiedName~StaleSessionTests"
```

المتوقّعُ: أحكامُ السياسةِ صرفةً (لا إغلاقَ بلا جوابٍ، الصمتُ من `acctupdatetime` لا من
البدايةِ، الساعةُ الراجعةُ صفرُ صمتٍ، السقفُ مقصوصٌ على 200، وسببُ إنهاءٍ غيرُ آمنٍ يعودُ
للافتراضِ)، وحواجزُ نصّيّةٌ تقرأُ `Startup.cs` و`RadiusController.cs` و`appsettings.json`
و`docker-compose.yml` و`.env.example` وهذا الدليلَ نفسَهُ. طبقةُ القاعدةِ منعزلةٌ (أيُّ
ملفٍ فيه `MySqlFact` ينقلُهُ `qa/tier_census.py` إلى طبقةِ `db`):

```bash
qa/run-tests.sh unit
qa/run-tests.sh db    # tests/ISPSystem.Tests/StaleSessionTests.cs — إغلاقٌ بمفتاحٍ مشروطٍ
```

اختبارُ القاعدةِ يُثبِتُ أنَّ العبارةَ لا تلمسُ الأخَ: سطرٌ ثانٍ بنفسِ المستخدمِ على NASٍ
آخرَ يبقى مفتوحاً، و`acctsessiontime` يبقى `NULL` بعدَ الإغلاقِ، وإعادةُ الكرّةِ على السطرِ
نفسِهِ ترجعُ صفرَاً، والمهلةُ في العبارةِ تُقرَأُ من ساعةِ القاعدةِ لا من ساعةِ المستدعي.

على السيرفرِ، سطرٌ واحدٌ يحكمُ على الدورةِ الأولى بعدَ الإقلاعِ:

```bash
docker logs isp_app --since 30m 2>&1 | grep -a "الجلساتُ البائتةُ"
```

الصيغةُ: `N سطراً مفتوحاً | M حياً | G شبحاً | C أُغلِقَ | S صامتاً بلا إثباتٍ | U NASٌ
غيرُ مسجَّلٍ | P بلا جوابٍ`. غيابُ السطرِ مع `RADIUS_STALE_ENABLED=true` معناه أنَّ
الحلقةَ لم تَدُرْ — والإنذارُ هنا صمتٌ لا رسالةُ فشلٍ.

## ٦) التراجعُ

الإطفاءُ الكاملُ بلا إعادةِ بناءٍ:

```bash
# القيمةُ في .env لا تسري بـ restart، لكنَّها تُقرَأُ عندَ إعادةِ الخَلقِ
sed -i 's/^RADIUS_STALE_ENABLED=.*/RADIUS_STALE_ENABLED=false/' .env
sed -i 's/^RADIUS_STALE_AUTO_CLOSE=.*/RADIUS_STALE_AUTO_CLOSE=false/' .env
docker compose up -d --force-recreate app
```

كلُّ دورةٍ تركتْ أثراً في `auditlogs` بالفعلِ `StaleSessions`: عددُ الأسطرِ، والشبحُ
المُثبَتُ، والمُغلَقُ، والسقفُ، والمتعثّرُ، والصامتُ بلا إثباتٍ بعينِهِ. للتراجعِ عن سطرٍ
معينٍ — وهو القرارُ الوحيدُ الذي لا تُرجِعُهُ اللوحةُ — الافتحْ سطرَ الإغلاقِ وخذْ
`radacctid` من العيّنةِ، ثمَّ أعِدْ فتحَ ذلكَ السطرِ وحدَهُ:

```sql
UPDATE radacct SET acctstoptime = NULL, acctterminatecause = ''
 WHERE radacctid = <المفتاحُ من auditlogs> AND acctterminatecause = 'Stale-Timeout';
```

مفتاحٌ واحدٌ وشرطُ السببِ معاً: بلا شرطِ السببِ قد تُعيدُ فتحَ سطرٍ أغلقَهُ الراوترُ
بنفسِهِ (Stop حقيقيٌّ)، وذلكَ تزويرُ جلسةٍ لم تعدْ موجودةً. وبعدَ أيِّ إعادةِ فتحٍ يُعادُ الجردُ
`/api/Radius/stale-sessions` للتأكّدِ أنَّ السطرَ عادَ إلى `live` أو `unproven` لا إلى
`ghost` من جديدٍ.

## ٧) ما لا يفعلُهُ هذا الدليلُ

- لا يُشرِّعُ اليدَ بضربةِ نشرٍ: البابانِ `false` في المستودعِ، وفتحُ
  `RADIUS_STALE_AUTO_CLOSE` على الإنتاجِ قرارُ مالكٍ بعدَ قراءةِ جردٍ واحدٍ علناً — ومعَهُ
  يُفتَحُ `MikroTik:Enabled` وإلا فكلُّ شبحٍ `unproven` ولن يُغلَقَ شيءٌ أبداً.
- لا يلمسُ `Acct-Interim-Interval=60` على الراوتراتِ ولا في `radius/entrypoint.sh`: هو
  الصحيحُ، وهو مصدرُ هذا الهيستوغرامِ.
- لا يُعيدُ كتابةَ `acctsessiontime` ولا البايتاتِ، ولا يمسُّ `Subscriptions` ولا الفواتيرَ:
  قراءةٌ صِرْفةٌ هناك وكتابةٌ في `radacct` وحدَها.
- لا يُغلقُ 304 أسطرٍ دفعةً واحدةً: السقفُ 200 لكلِّ دورةٍ، والأقدمُ أولاً، والباقي
  ينتظرُ لا يُلغى.
- لا يُلغي مهمةَ `Stale-Timeout` اليدويةَ ولا يُصلِحُ سببَ غيابِ Stop (نفقٌ، راوترٌ لا
  يُرسِلُ، حاويةٌ أُعيِدَ خَلقُها) — تلكَ طبقةُ [radius-down.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-down.md)
  §٧ (لا مستمعَ CoA على UDP/3799 قِيسَ 2026-12-18، فالقطعُ عن بُعدٍ ليسَ الطريقَ اليومَ).

الشقيقةُ: [radius-drift-reconcile.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-drift-reconcile.md)
للمصالحةِ التي تلمسُ `radcheck` لا `radacct`،
و[radpostauth-partitioning.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radpostauth-partitioning.md)
لحجمِ جداولِ المحاسبةِ،
و[OPERATIONS.md §٥](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/OPERATIONS.md)
لجدولِ العمالِ والأبوابِ.
