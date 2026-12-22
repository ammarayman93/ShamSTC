# database-down.md — القاعدةُ ساقطةٌ واللوحةُ 502

**علامةُ الخطرِ:** اللوحةُ تردُّ «خطأُ خادمٍ» أو 502، و`/health` ليس `Healthy`، ودخولُ
الموظفينَ يفشلُ. وفي الراديوسِ بالتبعيةِ: المصادقةُ تُرفضُ لأنَّ `rlm_sql` لا يجدُ
`radcheck` — فالحادثُ هنا مزدوجٌ بطبيعتِهِ، والاتصالُ بالمستخدمينَ يُبنى على هذا.

الحجمُ المعنيُّ `shamstc_mysql_data` (اسمُ المشروعِ يسبقُ اسمَ الحجمِ، فنسخةٌ في دليلٍ
آخرَ تُنتجُ `isp_mysql_data`). فوقَهُ `mem_limit: 2g` و`stop_grace_period: 60s`
(`docker-compose.yml:98,101`).

## ١) الدقيقةُ الأولى: ثلاثةُ أوامرَ تفرزُ الأسبابَ الأربعةَ

```bash
docker inspect -f '{{.State.Status}} oom={{.State.OOMKilled}} exit={{.State.ExitCode}}' isp_mysql
df -h /                      # القرصُ ممتلئٌ؟
docker logs --tail=50 isp_mysql 2>&1 | tail -50
```

| ما رأيتَ | السببُ الأرجحُ | اذهبْ إلى |
|---|---|---|
| `oom=true` | الحِملُ تجاوزَ 2g | §٣ |
| القرصُ 100% أو `No space left on device` في السجلِّ | binlog أو slow.log أو سجلاتُ حاوياتٍ | §٢ |
| `unknown variable` أو `Different lower_case_table_names settings` | أمرُ الإقلاعِ تغيّرَ | §٤ |
| الخدمةُ تعملُ لكنْ `mysqladmin ping` يبطؤُ ويقطعُ | استعلامٌ محبوسٌ لا موتٌ | §٥ |

فحصٌ واحدٌ يفصلُ «ميتةٌ» عن «بطيئةٌ»:

```bash
time docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysqladmin ping'
```

`mysqld is alive` في أقلَّ من ثانيتينِ = العمليةُ حيّةٌ، فالبحثُ في الاستعلاماتِ لا في
الحاويةِ.

## ٢) القرصُ الممتلئُ — التكرارُ الأكثرُ حدوثاً هنا

قِيسَ على هذا السيرفرِ: مجلدُ `/var/lib/mysql` وصلَ **4.6 غيغابايتٍ**، منها **3.93** سطورٌ
ثنائيةٌ بعمرٍ افتراضيٍّ ثلاثينَ يوماً، بمعدلِ ~300 ميغابايتٍ يومياً، على قرصٍ 96 غيغابايتٍ.
المعالجةُ صارتْ في التكوينِ: `--binlog-expire-logs-seconds=${MYSQL_BINLOG_EXPIRE_SECONDS:-604800}`
(سبعةُ أيامٍ، `docker-compose.yml:56`)، وقِيسَ أثرُها 2026-12-20: عندَ إعادةِ الخَلقِ نقّتْ
MySQL المجلدَ إلى **3.5 غيغابايتٍ** من نفسها.

الفحصُ لا الافتراضُ:

```bash
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" du -sh /var/lib/mysql'
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "select @@binlog_expire_logs_seconds"'
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "show binary logs"' | tail -5
du -sh /var/lib/docker/volumes/*_mysql_data/_data/slow.log 2>/dev/null
docker system df
```

ثلاثةُ ملاحظاتَ تُنقذُ وقتاً:
- `performance_schema.binlog` غيرُ موجودٍ في هذهِ الصورةِ؛ `show binary logs` هو السبيلُ.
- `slow.log` يسكنُ **داخلَ الحجمِ**، فلا يمسُّهُ سقفُ سجلاتِ دوكرِ (json-file 20m×3) ولا
  يدورُ إلا بـ`/etc/logrotate.d/shamstc-mysql` على المضيفِ. إن رأيتَهُ يكبُرُ فذلكَ يعني أنَّ
  ملفَّ الدورانِ رُفِضَ — وlogrotate يرفضُ بصمتٍ كلَّ تكوينٍ mode 0664 أو فيه `\r`،
  ويرفضُ الدورانَ في أبٍ mode 1777 بلا سطرِ `su root root` (كانَ الأبُ 1777 حتى #249 في
  2026-12-22، والسطرُ بقيَ حارساً لو رجَعَتِ الصلاحياتُ مع إعادةِ خَلقِ الحجمِ). الفحصُ:
  `logrotate -d -v /etc/logrotate.d/shamstc-mysql` يجبُ أن يطبعَ «Handling 1 logs» بلا سطرِ تجاهلٍ.
- تفريغُ القرصِ بـ`docker system prune` يحذفُ صوراً وقد يحذفُ طبقةَ الدفعِ الخارجيِّ؛
  لا تلمسْهُ وقتَ حادثٍ، واحذفْ ملفاً واحداً محدّدَ الاسمِ أو ارفعِ السقفَ مؤقتاً.

**حاجزٌ لا يُكسَرُ:** لا `docker compose down -v` ولا حذفَ حجمٍ «لتفريغِ مساحةٍ». الحجمُ
هو القاعدةُ كلُّها، وحلقةُ مفاتيحِ التشفيرِ في حجمٍ مجاورٍ (`shamstc_dataprotection_keys`).

## ٣) القتلُ بنفادِ الذاكرةِ

`OOMKilled=true` يعني النواةَ قتلتْ `mysqld` لا أنَّ MySQL تعطلتْ. السجلُّ عندَئذٍ صامتٌ أو
يقطعُ mid-write، ودليلُكَ النهائيُّ في سجلِّ المضيفِ:

```bash
dmesg -T | grep -iE 'out of memory|killed process' | tail -6
free -m
docker stats --no-stream | head -13
```

الترتيبُ الآمنُ للإرجاعِ: أوقفْ ما يكتبُ (backend أولاً لا mysql)، ثمَّ
`docker compose up -d mysql` وانتظرْ `healthy`، ثم backend، ثمَّ تحقّقْ. إن تكرّرَ القتلُ
فالسببُ إمّا المجمّعُ (تكوينُنا: `--innodb-buffer-pool-size=${INNODB_BUFFER_POOL_SIZE:-1073741824}`،
أي 1g داخلَ سقفِ 2g) أو صلاتٌ مفتوحةٌ أكثرَ من اللازمِ
(`--max-connections=${MYSQL_MAX_CONNECTIONS:-500}`). قبلَ أيِّ رفعٍ أو خفضٍ اقرأِ
[mysql-memory.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/mysql-memory.md)
واقِسِ الاستخدامَ الفعليَّ: القياسُ السابقُ أظهرَ 95% من المجمّعِ فارغاً و`Max_used_connections`
= 38، فلا تشغّلْ حلاً غيرَ مقيسٍ على جثةِ حادثٍ.

## ٤) لم تقلعْ أصلاً: أمرُ الإقلاعِ والتهيئةُ الأولى

ثلاثةُ أخطاءَ في هذا الملفِ تُنتجُ حاويةً في حلقةِ إعادةٍ بلا رسالةٍ مفيدةٍ:

1. **`lower_case_table_names`**: القيمةُ تُخزَنُ في الحجمِ عندَ أوَّلِ تهيئةٍ. تغييرُ
   `MYSQL_LOWER_CASE_TABLE_NAMES` بعدَ ذلكَ يمنعُ الإقلاعَ برسالةِ اختلافِ الإعداداتِ.
   رجّعِ القيمةَ إلى ما كُتِبَ في الحجمِ، ولا تغيّرْها على حجمٍ حيٍّ. (الفارقُ بينَ مخططٍ
   صغيرِ الأسماءِ وكبيرِها موثّقٌ في `Scripts/restore-dump.sh` §٥ وفي DEPLOY-AR §9.1.)
2. **`unknown variable`**: سطرُ `command:` مكتوبٌ بحروفٍ لا تقبلُها هذهِ النسخةُ (الواصلاتُ
   لا الحدودُ السفلى، والقيمةُ بلا مسافةٍ بعدَ `=`). أخرجْ آخرَ سطرٍ أضفتَهُ وابدأْ منهُ.
3. **`DB_ROOT_PASSWORD` تغيّرَ ولم تُعَدْ خلقِ الحاويةِ**: فحصُ الصحةِ مبنيٌّ من `.env` عندَ
   الخَلقِ (`docker-compose.yml:89`)، فالسرُّ الجديدُ في الملفِ مع حاويةٍ قديمةٍ =
   `unhealthy` أبديٌّ. والعكسُ صحيحٌ: تدويرُ الجذرِ يستلزمُ
   `docker compose --profile tls up -d --force-recreate mysql` (وهو ما يفعَلُهُ
   `Scripts/rotate-secrets.sh` في مقطعِهِ الأخيرِ).

فحصُ الأسماءِ قبلَ إلقاءِ اللومِ على صورةٍ:

```bash
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "select @@lower_case_table_names, @@version, @@datadir"'
```

## ٥) حيّةٌ لكنْ لا تُجيبُ

`Threads_connected` قريبٌ من السقفِ أو استعلامٌ واحدٌ يحبسُ البقيةَ:

```bash
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "show status where variable_name in (\"Threads_connected\",\"Threads_running\",\"Max_used_connections\")"'
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "select id,user,db,command,time,state,left(info,90) from information_schema.processlist where command<>\"Sleep\" order by time desc limit 10"'
```

اقرأِ `time` بالثواني و`state`. قتلُ استعلامٍ واحدٍ (`kill <id>`) قرارٌ مختلفٌ عن قتلِ
الاتصالِ كلِّهِ: `information_schema.processlist` يُظهرُ مَن يملكُ كلَّ اتصالٍ، فقتلُ
اتصالِ الباكندِ يعني انقطاعَ كلِّ طلبٍ جارٍ في اللوحةِ. لا تستعملْ
`mysqladmin processlist | kill` في حلقةٍ.

لماذا حدثَ؟ السجلُّ البطيءُ هنا هو الشاهدُ: استعلامٌ فوقَ ثانيتينِ يُكتَبُ في `slow.log`
(`--long-query-time=2`). آخرُ 30 سطراً فيه تسمي البابَ المتعَبَ — لا تُطفئِ السجلَّ
لتخفيفِ الحملِ، فأنتَ تُطفئُ الشاهدَ لا الجانيَ.

## ٦) متى تُعلَنُ الصحةُ رجعتْ

```bash
docker compose ps | grep -E 'mysql|backend|radius'
curl -s http://127.0.0.1:8080/health
docker exec isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system -e "select count(*) from clients; select count(*) from radacct where acctstoptime is null"'
```

ثلاثةُ شروطَ لا واحدٌ: `healthy` للحاويةِ، و`Healthy` لـ`/health` (فحصُ `database`
وسمُ live)، وعددٌ غيرُ صفريٍّ في الجداولِ المفصليّةِ. ثمَّ — لأنَّ التحديثَ الدوريَ للمحاسبةِ
كلَّ 60 ثانيةً — يجبُ أن يتحرّكَ `max(acctupdatetime)` خلالَ دقيقةٍ بلا تدخٍّ منكَ؛ إنْ لم
يتحرّكِ فالراديوسُ لم يُعِدِ الاتصالَ بالقاعدةِ وراجعْ
[radius-down.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-down.md).

انتبهْ لفخِّينِ في الإعلانِ:
- فحصُ صحةِ الراديوسِ يعتبرُ الحاويةَ سليمةً إذا ردَّ `Access-Accept` **أو** `Access-Reject`
  (`docker-compose.yml:185`)، أي أنَّ الراديوسَ «سليمٌ» في اللوحةِ ومصادقةُ الجميعِ مرفوضةٌ في آنٍ.
- `docker compose restart backend` لا يقرأُ `.env` من جديدٍ؛ إنْ كنتَ قد بدّلتَ سلسلةَ
  الاتصالِ فاستعملِ الخَلقَ لا التشغيلَ.

## ٧) الاستعادةُ من نقطةٍ زمنيةٍ

النسخُ الليليةُ مشفّرةٌ (`backup_*.sql.gz.enc`) والدفعُ خارجيٌّ إلى `drive:shamstc-backups`.
لفقدانِ صفقاتٍ بعدَ آخرِ نسخةٍ، السبيلُ: نسخةٌ كاملةٌ + سطورٌ ثنائيةٌ من `binlog` بعدَها.
مدى النافذةِ = `@@binlog_expire_logs_seconds` (604800 = سبعةُ أيامٍ، قِيسَ حيّاً 2026-12-20).
الخطواتُ موثّقةٌ في [backup-restore.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/backup-restore.md) §٦؛
لا تُجرَّبْ على الإنتاجِ أولَ مرةٍ، فقد أُثبِتَت الاستعادةُ على حاويةٍ عابرةٍ 2026-12-20
وليسَ على قاعدةٍ حيّةٍ بعدَ.

## ٨) لا تفعلْ

- لا `FLUSH PRIVILEGES` ولا `ALTER USER` وقتَ الحادثِ: نصفُ تدويرٍ يتركُ القاعدةَ على سرٍّ
  و`.env` على آخرَ، وهو أسوأُ من الحادثِ كلِّهِ (`Scripts/rotate-secrets.sh` مرتّبٌ لمنعِ هذا).
- لا تُغيّرْ صلاحياتِ `/var/lib/docker/volumes/shamstc_mysql_data/_data` **وقتَ الحادثِ**.
  التغييرُ يستحقُّ نافذةً مستقلةً، لا سطرَ علاجٍ في حادثٍ — وقد نُفِّذَ في نافذةٍ من نوعٍ
  أصغرَ مما كانَ متوقّعاً، وأُغلِقَ البندُ #249 بتاريخِ 2026-12-22: `chmod 750` على المجلدِ
  وحدَهُ، غيرُ recursive، لا `chown` ولا إعادةَ خَلقٍ. قبلَهُ `drwxrwxrwt 8 999 systemd-journal`،
  بعدَهُ `drwxr-x--- 8 999 systemd-journal`، والملكيةُ لم تتحرّكْ.
  لا حاجزَ مالكٍ كانَ يُخافُ منهُ: `daemon.json` لا يذكرُ `userns-remap`، ومقيمُ
  `/proc/<pid of mysqld>/status` هو `Uid: 999 999 999 999`، و`id mysql` داخلَ الحاويةِ
  يقولُ uid=999، وإدخالاتُ المجلدِ الـ295 (ستةُ مجلداتٍ ومئتانِ وثلاثةٌ وثمانونَ ملفّاً)
  كلُّها 999:999 بلا استثناءٍ، فمن يملكُ المجلدَ لا يقطعُهُ تغييرُ وضعٍ عن ملفٍّ مفتوحٍ.
  الفحوصُ الستّةُ بعدَ التغييرِ أخضرُ: `ls -ld` خارجاً وداخلَ الحاويةِ، `SELECT 1`،
  `/health` = 200، `isp_mysql Up (healthy)`، و`restarts=0` منذَ 2026-12-22T00:38Z أيْ لم
  يُعَدِ الخَلقُ، وسجلُّ أخطاءَ خالٍ. برهانُ الكتابةِ لا القراءةِ وحدَها: `FLUSH BINARY LOGS`
  بعدَ التغييرِ أنتجَ `binlog.000016` (157 بايتاً، `-rw-r-----` لمالكٍ 999) وحدّثَ
  `binlog.index`؛ و`find … ! -type l -perm -0002` بعدَ المجلدِ فارغٌ؛ و`logrotate -d -v
  /etc/logrotate.d/shamstc-mysql` بعدَ التغييرِ يطبعُ «Handling 1 logs» بلا سطرِ تجاهلٍ.
- لا تُعدِ التشغيلَ بالقوّةِ (`docker kill isp_mysql`) قبلَ محاولةِ
  `docker compose stop -t 90 mysql`: `stop_grace_period: 60s` موجودٌ لأنَّ محرّكَ InnoDB يحتاجُ
  إغلاقاً نظيفاً، والقتلُ يوقظُ تعافياً طويلاً عندَ الإقلاعِ.
