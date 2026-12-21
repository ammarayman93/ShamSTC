# جدولٌ يمتلئُ ولا يُقلُّ: radpostauth وradacct

للمؤشرِ العامِّ: [README.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/README.md)
وللقرصِ الممتلئِ سبباً: [database-down.md §٢](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/database-down.md).

هذا الدليلُ لا يبدأُ بـ«احذفْ»: يبدأُ بما يُعرَفُ قبلَ الحذفِ — أيُّ جدولٍ يمتلئُ، وهل
لأرقامِهِ قارئٌ، وما البابُ الذي يُلَجُ منه للتحكّمِ به. الفهرسةُ والتقسيمُ هنا قرارانِ
على قاعدةِ الإنتاجِ، لا على نسخةٍ جرّبيةٍ (كذلك تقولُ بطاقةُ الإعداداتِ في
`Controllers/SystemSettingsController.cs:170-175`).

## ١) القياسُ أوّلاً — ومن أينَ يُقرأُ

الأرقامُ أدناه مقيسةٌ على `179.67.210.56` بتاريخِ **2026-12-21**، وهي نقطةُ مقارنةٍ لا
حالةٌ دائمةٌ؛ أعدِ السؤالَ قبلَ أيِّ قرارٍ:

```bash
Q="select table_name, table_rows,
          round(data_length/1048576) data_mb, round(index_length/1048576) idx_mb
   from information_schema.tables
   where table_schema='isp_system' and table_name in ('radpostauth','radacct','radcheck','nas')
   order by data_length desc"
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system' <<< "$Q"

# كم سطراً دخلَ الجدولَ في آخرِ أربعٍ وعشرينَ ساعةً؟
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system \
  -e "select count(*) from radpostauth where authdate > now() - interval 24 hour"'
```

القياسُ المأخوذُ (2026-12-21):

| الجدولُ | صفوفٌ | بيانات | فهارس | ملاحظةٌ |
|---|---|---|---|---|
| `radpostauth` | 823,901 | 63 ميغابايت | 42 | 107,932 سطراً في 24 ساعة (~108 ألف/يوم) |
| `radacct` | 36,502 | 15 | 20 | جلساتٌ مُغلقةٌ ومفتوحةٌ معاً |
| `radcheck` | 1,281 | — | — | بياناتٌ تعملُ، لا سجلٌّ |

العمرُ: أقدمُ سطرٍ في `radpostauth` كانَ 2026-12-05 16:40:17 وأحدثُها 2026-12-21 01:18:19.
هذا ليس «كلَّ التاريخِ»: الجدولُ كانَ يُقلَّمُ، والقطعُ الذي يراه عاملُ الصيانةِ ليلتَهُ
(انظرْ §٣) يتركُ النافذةَ التي تراها هنا.

`table_rows` في InnoDB تقديرٌ لا عدٌّ؛ إن أردتَ رقماً يُبنى عليه قرارٌ فعدَّ Count(*)
على النافذةِ الزمنيةِ، لا على الجدولِ كلِّهِ.

وسطرُ `radacct` يحتاجُ تفصيلاً واحداً: من الأسطرِ **278 بلا `acctstoptime`** صباحَ
2026-12-21، وعادتِ القراءةُ نفسُها بعدَ ثلاثِ ساعاتٍ فوجدَتْ **304** — أيْ أنَّ العددَ يتحرّكُ
معَ الدخولِ والخروجِ ولا يصفُ كارثةً. المسألةُ ليستَ تقسيمَاً ولا امتلاءَ قرصٍ، بل إغلاقٌ:
جلسةٌ لم يصلْ Stop لَها تحجزُ حدَّ الجلسةِ الواحدةِ في `radcheck` وتُخرِبُ رقمَ «المتصلين»
وتُنقِصُ الفوترةَ. الحلقةُ التي تَجْرُدُها ثمَّ تُغلِقُ المؤكَّدَ منها بروايةِ الراوترِ نفسِهِ
موثّقةٌ في
[stale-sessions.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/stale-sessions.md)،
لا في هذا الدليلِ.

## ٢) ما في الجدولِ فعلاً — ولماذا لا يُخيفُ أحداً

`radpostauth` يكتبُهُ FreeRADIUS بعدَ **كلِّ** محاولةِ مصادقةٍ، قبولاً أو رفضاً.
الأعمدةُ أربعةٌ (`radius/database/radius_schema.sql:91-99`): `id`، `username`، `pass`،
`reply`، `authdate`.

- **`pass` لا يحفظُ كلمةَ المرورِ**. بناءُ الصورةِ يستبدلُ قالبَ
  `'%{%{User-Password}:-%{Chap-Password}}'` بثابتٍ `'SQL-Removed'`
  (`radius/Dockerfile:24-33`)، ويُفشِلُ البناءَ إن لم يجدِ القالبَ — فلا يعودُ التسريبُ
  صامتاً في نسخةٍ قادمةٍ. السطرُ المماثلُ في `radius/entrypoint.sh:131-140` طبقةٌ
  احتياطيةٌ عندَ الإقلاعِ: بعدَ استبدالِ البناءِ لا تجدُ ما تُبدّلُهُ، فتعليقُها الذي
  يقولُ «قيمةُ نوعِ الحزمةِ» لا يصفُ ما في العمودِ. لا شيءَ في المنصّةِ يقرأُ العمودَ.
- **`reply` هو النافعُ**: Access-Accept أو Access-Reject. منه يُعرَفُ «مَن حاولَ وفشلَ».
- **`authdate` هو العمودُ الوحيدُ في القاعدةِ كلِّها من نوعِ TIMESTAMP** (مقيسٌ عبرَ
  `information_schema`، والمدوّنُ في `docker-compose.yml:58-62`). لذلكَ هو الوحيدُ الذي
  يمسُّهُ تحويلُ المنطقةِ الزمنيةِ: قبلَ تصحيحِ 2026-12-09 كانت خَتماتُهُ تُقرأُ ناقصةً
  ثلاثَ ساعاتٍ، وبعدهُ صارت على وقتِ دمشقَ الحقيقيِّ. أثرُ هذا على الحذفِ أدناه: قطعُ
  «قبلَ مئةٍ وثمانينَ يوماً» يتزحزحُ ثلاثَ ساعاتٍ بينَ قراءةٍ وأخرى — لا يُغيّرُ قراراً،
  لكنَّهُ يفسّرُ لماذا لا يتطابقُ عدَّانِ في يومينِ.

## ٣) ثلاثةُ مفاتيحَ لا واحدٌ — وأينَ يقرؤُهُ كلٌّ منها

الخلطُ بينَها هو ما يجعلُ المشغّلَ يُطفئُ شيئاً وهو يريدُ شيئاً آخرَ. كلُّها في
`Services/RadacctMaintenanceService.cs`، تدورُ كلَّ ليلةٍ عندَ `RunHour:RunMinute` =
**02:00** بتوقيتِ الحاويةِ (`appsettings.json:88-89`):

| المفتاحُ | ما يلمسُ | الافتراضيُّ | من أينَ يُضبَطُ على الإنتاجِ |
|---|---|---|---|
| `Radacct:IndexesEnabled` | فهارسُ `radacct` الثلاثة | true | `.env` → `RADACCT_INDEXES_ENABLED` (`docker-compose.yml:348`) |
| `Radacct:PartitioningEnabled` | **تقسيمُ `radacct`** شهرياً، ثمَّ إنشاءُ أقسامِ الشهورِ | false | `.env` → `RADACCT_PARTITIONING_ENABLED` (`docker-compose.yml:349`) |
| `Radacct:KeepMonths` | حذفُ أقسامِ `radacct` القديمةِ (`DROP PARTITION`) | 0 = بلا حذفٍ | **لا يُقرأُ من `.env`** — في `appsettings.json:86` فقط |
| `Radacct:PostauthKeepDays` | تقليمُ **`radpostauth`** بالحذفِ المُدفعَجِ | 0 في الشيفرةِ، **180** في الملفِ | **لا يُقرأُ من `.env`** — في `appsettings.json:87` فقط |

هذا فرقٌ يجبُ أن يُعرفَ قبلَ أيِّ «غيّرْنَا القيمةَ في `.env`»: المقطعانِ الأخيرانِ
مكتوبانِ داخلَ الصورةِ، فالتعديلُ في `.env` لا يسري عليهما ولا يُنبِّهُ أنَّه لم يسرِ
(`RADACCT_KEEP_MONTHS` مثلاً مذكورٌ كتعليقٍ في `.env.example:336` ولا يقرؤُهُ compose
إطلاقاً). أمّا تسريبُهما كمتغيرَيْ بيئةٍ فعملٌ في `docker-compose.yml` يُختبرُ محليّاً
ثمَّ يُنشَرُ — لا يُنتظرُ منه حادثٌ.

مسارانِ غيرُ التقليمِ للقرصِ الممتلئِ أسرعُ وأقلُّ خطراً: عمرُ binlog (سبعةُ أيامٍ،
`docker-compose.yml:56`) وتفصيلُ سجلِّ المحاسبةِ داخلَ حاويةِ الراديوس
([radius-down.md §٨](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-down.md):
166 ميغابايت/يومٍ لراوترٍ واحدٍ، قِيسَ 2026-12-10).

## ٤) الخياراتُ الثلاثةُ — وما يترتّبُ على كلٍّ منها

### أ) التقليمُ بالأيامِ (الحالةُ الحاليةُ: 180 يوماً)

العاملُ يفعلُ هذا وحدَهُ (`RadacctMaintenanceService.cs:255-285`): يبني فهرسَ
`radpostauth_authdate_idx` إن لم يكنْ موجوداً — بلاهُ يتحوّلُ كلُّ حذفٍ إلى مسحٍ كاملٍ
للجدولِ — ثمَّ `DELETE ... WHERE authdate < @cutoff LIMIT 5000` أربعَ مئةَ دفعةٍ كحدٍّ
أعلى، بينَ كلٍّ منها 200 ميلي ثانيةٍ. السقفُ ثابتٌ عمداً: بلاهُ تصيرُ صيانةُ الليلِ
معمرّاً يلتهمُ الوصلةَ والوقتَ.

- المدى: 400 × 5,000 = **مئتا ألفِ سطرٍ في الليلةِ**. بمقياسِ 108 آلاف/يومٍ هذا يكفي
  للاستقرارِ على النافذةِ، لكنَّهُ لا يكفي لتقطيعِ تأخّرٍ طويلٍ: جدولٌ تضخَّمَ سنةً قبلَ
  تفعيلِ التقليمِ يحتاجُ ليالٍ معدودةً، أو مسارَ ب).
- يُقالُ في التقريرِ عددُ الماحي: ابحثْ عن «قلّمت radpostauth» في
  `docker logs --since 26h isp_backend | grep -a radpostauth`.
- الثمنُ الخفيُّ: حذفٌ صفّاً صفّاً يُكتبُ في binlog بصيغةِ الصفوفِ، أي ~600 ألفِ حدثٍ
  لأربعِ سنواتٍ من السجلِّ. على نافذةٍ شهريةٍ هذا مقبولٌ؛ على تقطيعٍ تاريخيٍّ كبيرٍ فـب)
  أرخصُ بكثيرٍ.

### ب) التقسيمُ الشهريُّ لجدولِ المحاسبةِ والمصادقةِ

مقسَّمٌ واحدٌ جاهزٌ في المستودعِ: `database/radacct-partition-manual.sql` لـ`radacct`
(خطواتُهُ هي ما يفعلُ المسارُ الآليُّ عندَ `PartitioningEnabled=true`: مفتاحٌ أساسيٌّ
`radacctid, acctstarttime` ثمَّ `PARTITION BY RANGE (TO_DAYS(acctstarttime))` مع
`p_history` و`p_future`). **لا يوجدُ ملفٌ مكافئٌ لـ`radpostauth`** — والتقسيمُ هنا يدويٌّ:

```sql
-- radpostauth: مفتاحٌ أساسيٌّ يضمُّ عمودَ التقسيمِ، ثم أقسامٌ شهريةٌ.
-- القيدُ في MySQL: كلُّ مفتاحٍ فريدٍ يجبُ أن يحويَ عمودَ التقسيمِ؛ id وحدهُ لا يكفي.
ALTER TABLE radpostauth DROP PRIMARY KEY, ADD PRIMARY KEY (id, authdate);
ALTER TABLE radpostauth PARTITION BY RANGE (TO_DAYS(authdate)) (
  PARTITION p_history VALUES LESS THAN (TO_DAYS('2026-01-01')),
  PARTITION p202601   VALUES LESS THAN (TO_DAYS('2026-02-01')),
  PARTITION p202602   VALUES LESS THAN (TO_DAYS('2026-03-01')),
  PARTITION p202603   VALUES LESS THAN (TO_DAYS('2026-04-01')),
  PARTITION p202604   VALUES LESS THAN (TO_DAYS('2026-05-01')),
  PARTITION p202605   VALUES LESS THAN (TO_DAYS('2026-06-01')),
  PARTITION p202606   VALUES LESS THAN (TO_DAYS('2026-07-01')),
  PARTITION p202607   VALUES LESS THAN (TO_DAYS('2026-08-01')),
  PARTITION p202608   VALUES LESS THAN (TO_DAYS('2026-09-01')),
  PARTITION p202609   VALUES LESS THAN (TO_DAYS('2026-10-01')),
  PARTITION p202610   VALUES LESS THAN (TO_DAYS('2026-11-01')),
  PARTITION p202611   VALUES LESS THAN (TO_DAYS('2026-12-01')),
  PARTITION p202612   VALUES LESS THAN (TO_DAYS('2027-01-01')),
  PARTITION p_future  VALUES LESS THAN (MAXVALUE)
);
```

بعدهُ يصيرُ «الحذفُ» `ALTER TABLE radpostauth DROP PARTITION p202601;` — لحظيٌّ، لا
يمرُّ عبرَ صفوفٍ، ولا يملأُ binlog. الترتيبُ مقصودٌ: **خُذْ نسخةً مشفّرةً قبلَ كلِّ
`DROP PARTITION`** فالحذفُ بهِ نهائيٌّ ولا رجعةَ فيهِ إلا من نسخةٍ
([backup-restore.md §٧](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/backup-restore.md)).

ما يجبُ أن تعرفَهُ قبلَ الضغطِ:

- أولُ `ALTER` يعيدُ بناءَ الجدولِ كلِّهِ (63+42 ميغابايتٍ هنا — دقائق)، وقفلُ كتابةٍ
  على الجدولِ في أثنائِهِ. في نافذةٍ هادئةٍ، لا وقتَ ذروةِ مصادقةٍ.
- مساحةُ الفهارسِ لا تتقلّصُ بالضرورةِ بعدَ الحذفِ؛ قرصُ InnoDB لا يرجعُ إلى النظامِ.
  إن كانَ الهدفُ مكاناً لا نظاماً، فمساحةُ الجدولِ القديمةُ تبقى محجوزةً بعدَ التقليمِ.
- عاملُ الصيانةِ **لا يقسّمُ `radpostauth` ولا يُنشئُ لهُ أقسامَ الشهورِ**:
  `EnsureMonthlyPartitionsAsync` و`DropOldPartitionsAsync` كلاهما على `radacct`
  (`RadacctMaintenanceService.cs:198-246`). تقسيمُ `radpostauth` يدويٌّ دائماً، فمَن
  فعّلَ `PartitioningEnabled` وظنَّ أنَّ جدولَ المصادقةِ صارَ مقسَّماً فقدْ أخطأَ الجدولَ.
- بعدَ التقسيمِ يدويّاً يبقى `PostauthKeepDays` عاملاً على الجدولِ المقسَّمِ (حذفٌ
  مُدفعَجٌ بمفتاحٍ جديدٍ) — لا ضررَ، لكنَّهُ يعملُ عملَ `DROP PARTITION` البطيءِ. إن
  اخترتَ ب) فاجعلِ التقليمَ بالأيامِ سقفاً احتياطياً لا الأداةَ الأولى.

### ج) أرشفةٌ ثمَّ قطعٌ

إن كانَ السؤالُ «هل نحتاجُ هذا السجلَّ أصلاً؟» لا «كيفَ نحذفُهُ؟»: صدّرِ النافذةَ
القديمَةَ إلى ملفٍ، ثمَّ اقطعْها.

```bash
# تصديرُ ما قبلَ نافذةٍ محددةٍ (لا يمسُّ البياناتِ الحيّةَ)
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" \
  mysqldump --no-create-info --skip-triggers --complete-insert --where="authdate < \"2026-07-01\"" \
  isp_system radpostauth' | gzip > /root/radpostauth_before_2026-07.sql.gz
```

الملفُ الناتجُ يحفظُ `username` و`reply` و`authdate` — أي سجلَّاً لمحاولاتِ الدخولِ، وهو
بياناتٌ حسّاسةٌ اسميّاً: لا يُرفَعُ إلى Drive كما هو بلا تشفيرٍ، ولا يُترَكُ في `/root`
بصلاحيةٍ مفتوحةٍ (`chmod 600`)، ولا يمرُّ عبرَ قناةٍ عامةٍ. المسارُ الآمنُ أن تُبقيَهُ
داخلَ families النسخِ المشفّرةِ أو أن تستغنِيَ عنهُ: المنصّةُ لا تستعلمُ من هذا الجدولِ
في أيِّ شاشةٍ، فالأرشفةُ هنا اختيارُ مُدقِّقٍ لا حاجةُ نظامٍ.

## ٥) إن تعذّرَ انتظارُ دورةِ الليلِ — قطعٌ يدويٌّ آمنٌ

على قاعدةِ الإنتاجِ، من داخلِ حاويةِ mysql (المستخدمُ الصلاحيةُ لهُ: `isp_user` يملكُ
القاعدةَ؛ `radius_user` لا يملكُ إلا DML — `infra/mysql/01-radius-user.sh:32` — فلا يصلحُ
لـ`ALTER` ولا لبناءِ الفهرسِ):

```bash
# 1) الفهرسُ قبلَ أيِّ حذفٍ — إن كانَ غائباً
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system' <<'SQL'
show index from radpostauth;
SQL
# غابَ radpostauth_authdate_idx؟ ابنِهِ أولاً (دقائقُ على 800 ألفِ سطرٍ، وقفلُ كتابةٍ):
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql isp_system \
  -e "create index radpostauth_authdate_idx on radpostauth (authdate)"'

# 2) عدٌّ بلا حذفٍ: كم سطراً خارجَ النافذةِ؟
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system \
  -e "select count(*) from radpostauth where authdate < now() - interval 180 day"'

# 3) قطعٌ مُدفعَجٌ بيدِكَ، بنفسِ أرقامِ العاملِ (5,000 وراحةٌ قصيرة)
for i in $(seq 1 40); do
  n=$(docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system -e \
      "delete from radpostauth where authdate < now() - interval 180 day limit 5000; select row_count();"')
  echo "دفعة $i: $n سطرًا"
  [ "$n" -lt 5000 ] && break
  sleep 1
done
```

`sleep 1` بينَ الدفعاتِ ليسَ زينةً: `radpostauth` يكتبُ فيهِ الراديوسُ لحظةً بلحظةٍ،
والحذفُ الطويلُ بلا فاصلٍ يقفُ في وجهِ ادخالِ سطورِ المصادقةِ. لا تُوسّعِ الدفعةَ إلى
«احذفِ الكلَّ بجملةٍ واحدةٍ» — معاملةٌ واحدةٌ على 600 ألفِ سطرٍ تعني قفلاً مطوّلاً
وفراغاً في undo يمسُّ مصادقةَ المشترِكينَ في تلكَ الدقائقِ.

## ٦) التأكّدُ بعدَ القطعِ

```bash
# هل عادَ الرقمُ إلى النافذةِ المتوقعةِ؟
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system \
  -e "select min(authdate), max(authdate), count(*) from radpostauth"'
# هل دورةُ الليلِ القادمةِ ستجدُ عملاً قليلاً؟ (تقريرُ الصيانةِ في اللوجِ)
docker logs --since 26h isp_backend 2>&1 | grep -a "صيانة radacct" | tail -3
# هل المصادقةُ الحيّةُ لم تتأثّر؟ (الرفضُ الطبيعيُّ مشتركٌ منتهٍ، لا صفرٌ ولا انفجارٌ)
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system \
  -e "select reply, count(*) from radpostauth where authdate > now() - interval 10 minute group by reply"'
df -h /
```

لا تتوقّعْ من `df -h` قفزةً: حذفُ صفوفٍ من InnoDB لا يحرّرُ القرصَ إلى النظامِ، فمساحةُ
الملفِ تبقى محجوزةً. إن كانَ القرصُ هو الضغطَ الحقيقيَّ فالحلُّ في `DROP PARTITION` على
جدولٍ مقسَّمٍ (ب)، أو في binlog وسجلِّ المحاسبةِ التفصيليِّ (§٣)، لا في حذفٍ صفّيٍّ.

## ٧) ما لا يُفعَلُ

- لا `TRUNCATE radpostauth` «لتفريغِ المكانِ سريعاً»: يمحُو سجلَّ محاولاتِ الدخولِ كلَّهِ
  — وهو الشاهدُ الوحيدُ على «مَن جرَّبَ أسماءَ مخمَّنةً». هذا قرارُ مالكٍ، لا تسريعُ حادثٍ.
- لا `DROP PARTITION p_history`: في `radacct` هو كلُّ ما قبلَ التحويلِ، ومصمّمٌ كي لا
  يُمَسَّ (`RadacctMaintenanceService.cs:151-154`؛ كذلكَ تشرحُهُ البطاقةُ في الشاشةِ).
- لا قرارَ تقسيمٍ من نسخةٍ تجريبيةٍ إلى الإنتاجِ: أولُ `ALTER` يعيدُ بناءَ الجدولِ كلِّهِ
  ويغيّرُ قيدَ `acctuniqueid` من فريدٍ إلى عاديٍّ — سلوكٌ معروفٌ ومقصودٌ، لكنَّهُ يُقرأُ
  مرّةً واحدةً على بياناتٍ حيّةٍ.
- لا «تدويرُ الأسرارِ» كعلاجٍ لمشكلةِ حجمٍ: هذا الدليلُ قرصٌ، وذاك
  [secret-rotation.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/secret-rotation.md).
- لا حذفٌ بلا فهرسٍ على `authdate`، ولا نسخةَ قبلَ `DROP PARTITION`، ولا قياسٌ على
  `table_rows` التقديريِّ حينَ يُرادُ رقماً يُبنى عليهِ قرارٌ.
