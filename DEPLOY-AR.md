# دليل التشغيل — نصب وترقية ShamSTC

هذا الملف للسيرفر الحقيقي فقط. للتجربة المحلية الخاملة (بلا راديو ولا فوترة ولا مساند)
استعمل `Scripts/run-local-safe.sh`، ولا تشغّله فوق نسخة من قاعدة الإنتاج.

## 1) ما الذي يُشغَّل

| الحاوية | المنفذ على المضيف | ملاحظة |
| --- | --- | --- |
| `isp_mysql` | `127.0.0.1:3309` | مطبوع على الحلقة المحلية فقط، لا على الإنترنت |
| `isp_redis` | `127.0.0.1:6379` | `requirepass` من `.env` |
| `isp_radius` | 1812/1813 و3799 على شبكة المضيف | `network_mode: host` عمداً: لا NAT لحزم RADIUS |
| `isp_backend` | `127.0.0.1:5000` | لا يدخله المتصفح مباشرة |
| `isp_frontend` | `8080` | Nginx: يقدّم الواجهة ويحوّل `/api` و `/hubs` إلى الباكند |
| `isp_caddy` | 80 و443 | اختياري (`--profile tls`): شهادة وتجديد أمام `isp_frontend` (§7) |

المتصفح يرى الواجهة على `http://<SERVER>:8080` وحدها.

### 1.1) طبقة nginx: ما ضُبط ولمَ (frontend/nginx.conf)

خمس نقاط لا تُستنتج من قراءة الملف، وكلها كانت مكسورة فعلياً:

- **`resolver 127.0.0.11` + اسم الحاوية في متغيّر** — بلا ذلك يقرأ nginx عنوان
  `isp_backend` مرة واحدة عند تحميل الإعداد. كان يعني شيئين: `docker compose restart
  backend` (أو إعادة إنشائها بعنوان جديد) يترك الواجهة تردّ **502** حتى تُعاد تشغيل
  الواجهة هي الأخرى، وإن لم تكن حاوية الـ API قائمة لحظة الإقلاع **فشل إقلاع nginx أصلاً**.
  مع متغيّر في `proxy_pass` يصير الحلّ عند كل طلب (صالح داخل حاوية دوكر على شبكة
  المشروع فقط — لا عند تشغيل nginx خارجها).
- **`Connection: upgrade` كانت تُرسل لكل نداء `/api/`** — لا ترقية في REST؛ صارت
  سلسلة فارغة تُبقي الاتصال حيّاً بين النداءات بدل قطعه لكل طلب.
- **`Cache-Control: no-cache` على `index.html`** — اسمها بلا بصمة (hash)، فتخزينها عند
  المتصفح يعني أن كل نشر يكسر المستخدمين: روابطها تشير إلى مقاطع `assets/*.js` حُذفت
  من الصورة الجديدة، فالمصير شاشة بيضاء حتى يستعمل المرء Ctrl+F5. أما مقاطع `assets/`
  فتبقى `immutable, 1y` لأن اسم الملف نفسه يحمل بصمة محتواها. (`try_files` يوصل إلى `index.html` بإعادة توجيه
  داخلية، لذا `location = /index.html` يسري على كل مسار SPA لا على `/` وحده.)
- **نوع `webmanifest` مُضاف** — `mime.types` لا يعرفه، فيُخدَّم `application/octet-stream`
  ويرفضه كروم (يشترط JSON) فلا يظهر «تثبيت التطبيق» أصلاً.
- **رؤوس الأمان تُعاد داخل `location /assets/`** — في nginx، وجود أي `add_header` في
  الموقع يُلغي وراثة رؤوس `http` كلها، فكان `nosniff` يسقط عن ملفات JS.

**لم يُتحقّق بـ `nginx -t`**: محرّك دوكر على هذا الجهاز لا يستجيب (500 على `/version`)
ولن يُعاد تشغيله عملاً بشرطك. التحقق تمّ قراءةً ومطابقةً لقواعد الوراثة في nginx.
على السيرفر، أول خطوة بعد تعديل هذا الملف:
`docker run --rm -v "$PWD/frontend/nginx.conf:/etc/nginx/nginx.conf:ro" nginx:1.27-alpine nginx -t`

## 2) التجهيز مرّة واحدة

```bash
bash Scripts/new-env.sh          # .env بأسرار عشوائية (6 مفاتيح) وصلاحيات 600
bash Scripts/preflight.sh        # قراءة فقط: يحجز قبل الإقلاع لا بعده
docker compose config --quiet    # يفشل إن نقص مفتاح إلزامي — بلا طباعة أي سر
```

`Scripts/new-env.sh` يولّد `DB_PASSWORD` و`DB_ROOT_PASSWORD` و`REDIS_PASSWORD` و
`RADIUS_DB_PASSWORD` و`JWT_KEY` و`RADIUS_SHARED_SECRET`، ويترك ما تُعرفه أنت فقط:
`MIKROTIK_USER`/`MIKROTIK_PASS` (سرّ الراوتر الحقيقي لا يُختَرع) و`CORS_ORIGIN_0`
(بعد معرفة النطاق) و`CORS_ORIGIN_1=https://localhost` (إن كان هناك APK — §8) و
`BACKUP_ENCRYPTION_PASSPHRASE` (إن فُعّل تشفير النسخ).

`Scripts/preflight.sh` يفحص ما يُفشل الإقلاع أو يكسر الشبكة بصمت بعد ساعة: محرّك
دوكر حيّ، كل مفتاح ⚑ معبّأ ولا شيء منه قيمةٌ تبدأ بـ`#` (مصيدة التعليق أعلاه)،
طول `JWT_KEY` وخلوّ `RADIUS_SHARED_SECRET` من الفراغ، المنافذ 1812/1813/3799 UDP
حرّة (RADIUS على شبكة المضيف: إن كانت مشغولة لا يدخل أحد)، أن القاعدة وRedis والباكند
ما زالت مربوطة بـ127.0.0.1، وأن `INNODB_BUFFER_POOL_SIZE` أقل من الرام، ومساحة القرص،
وحاجز CORS الخاص بالتطبيق. رقم الخروج غير صفري = أصلح قبل `up`. يمكنه فحص ملف آخر:
`ENV_FILE=.env.staging bash Scripts/preflight.sh`.

**لا تضع التعليق في آخر سطر فارغ في `.env`** — قياسٌ على compose v5.3.0:
`KEY=val   # نص` تعطي `val`، أما `KEY=   # نص` فتعطي القيمة `# نص` نفسها، و`:?` تسكت
كأن السرّ موجود (لهذا كل مفتاح فارغ في `.env.example` تعليقُه في السطر فوقه).

قبل الإقلاع تحقّق من أربعة أشياء تحديداً:
- `JWT_KEY` لا `JWT_SECRET`: ملف `.env` القديم كان فيه `JWT_SECRET` فلا يقرأه compose.
- `RADIUS_SHARED_SECRET` يساوي حرفياً الـ secret في كل راوتر مايكروتيك، وإلا لا يدخل أحد.
- `INNODB_BUFFER_POOL_SIZE` ≈ 50% من رام السيرفر.
- `RADIUS_DB_PASSWORD`: المستخدم الذي يسمع على شبكة الراوترات لم يعد root —
  يُنشأ تلقائياً من `infra/mysql/01-radius-user.sh` عند **أول** تهيئة لحجم mysql
  (صلاحية DML على قاعدة واحدة، بلا DDL ولا GRANT OPTION). على قاعدة موجودة:
  `docker compose exec -T mysql sh -c 'sh /docker-entrypoint-initdb.d/01-radius-user.sh'`
  ثم `docker compose restart radius`، وتحقّق بـ
  `SHOW GRANTS FOR 'radius_user'@'%';` — سطر واحد `SELECT,INSERT,UPDATE,DELETE`.
- جداول RADIUS (`radcheck`/`radreply`/`radacct`/`radpostauth`/`nas`/`nasreload` …) تنشأ من
  `radius/database/radius_schema.sql` عبر `infra/mysql/03-radius-schema.sh` عند **أول**
  تهيئةٍ لحجم mysql. على قاعدةٍ موجودةٍ لا يعمل وحده:
  `docker compose exec -T mysql sh -c 'sh /docker-entrypoint-initdb.d/03-radius-schema.sh'`.
  بلا جداولٍ تقلع حاوية الراديوس وتقول «Ready to process requests» ثم ترفض كل حزمةٍ
  بصمتٍ لا سطر فيه — ولهذا صار الإنشاء تلقائياً لا خطوةً في دليلٍ يُقرأ مرةً واحدة.
  حصرُ المسارِ بين علامتَي اقتباسٍ لازمٌ: تنفيذُهُ عارياً من Git Bash يُعيدُ ترجمةَ
  المسارِ إلى `C:/Program Files/Git/...` فلا يجدُهُ داخل الحاوية.
- `nasreload` ليس زينةً: استعلاما عدّ الجلسات الأصليان في `rlm_sql` يعملان
  `LEFT OUTER JOIN nasreload`، فغيابُ الجدولِ خطأٌ (1146) يجعل الوحدةَ ترجع FAIL
  وتقرأهُ النواةُ «لا حدَّ» — أي أنّ `Simultaneous-Use` المكتوب في كل بطاقةٍ لا يُطبَّق
  ويُقبلُ الخطُّ الثاني بصمت. قياسٌ 2026-12-02: دخولٌ ثانٍ وسطرٌ مفتوحٌ في `radacct`
  كان Access-Accept بلا الجدولِ وAccess-Reject معه. الجدولُ يبقى فارغاً في الوضع
  الطبيعي، وملف `Scripts/preflight.sh` (§9) يصرّخُ إن كان الحدُّ مكتوباً والجدولُ مفقوداً.
  العلاجُ على قاعدةٍ موجودةٍ إعادةُ تنفيذِ السطرِ أعلاه — بلا إعادةِ إقلاع.
- الفئةُ نفسُها على مستوى العمودِ: استعلاماتُ الحزمةِ تسمّي 63 زوجاً من «جدولٍ وعمودٍ»
  (قائمةٌ في `radius/database/radius_sql_contract.txt`، مستخرجةٌ 2026-12-02 من
  `mods-config/sql/main/mysql/queries.conf` بعدَ تمريرِ الثلاثةِ والعشرينَ استعلاماً على
  `EXPLAIN` فوقَ قاعدةٍ من مخططِنا — صفرُ أخطاءَ). العمودُ الناقصُ خطأٌ (1054) يُقرأُ
  «لا نتيجةً» مثلَ الجدولِ الناقصِ تماماً، فيبقى التطبيقُ أخضرَ والقرارُ معطَّلاً.
  الفحصُ في `Scripts/preflight.sh` (§9)، والوفاءُ بالعقدِ اختبارٌ في
  `tests/ISPSystem.Tests/RadiusSqlContractTests.cs`. انتبهْ للعلاجِ: قاعدةٌ جاءتْ من
  أداةٍ أخرى لا تُصلَحُ بإعادةِ تطبيقِ الملفِّ، لأنَّ `CREATE TABLE IF NOT EXISTS` يتخطى
  الجدولَ الموجودَ ولا يزدُ عموداً — فاللازمُ `ALTER TABLE ... ADD COLUMN` للأعمدةِ
  التي سماها الفحصُ.

إعادة تشغيل الحاويات بعد أي تعديل في `.env`: `docker compose up -d`.

## 3) أول إقلاع

```bash
docker compose up -d --build
docker compose ps
curl -fsS http://127.0.0.1:5000/health
```

ثم أنشئ أول مدير — `POST /api/auth/register` يقبل إنشاء مدير فقط ما دام جدول `Users`
فاضياً، وبعدها يُغلق الحاجز ويحتاج توكن مدير:

```bash
curl -X POST http://127.0.0.1:5000/api/auth/register \
  -H 'content-type: application/json' \
  -d '{"username":"admin","password":"<كلمة-قوية>","fullName":"مدير النظام"}'
```

لا حسابات افتراضية: `Seed:AllowDemoAccounts=false` في `appsettings.json`، فلا `admin123`
ولا عملاء تجريبيين على الإنتاج. تفقّد المخطط بعد أول إقلاع من `GET /api/schema/status`
(يتطلب توكن مدير) أو من شاشة الإعدادات.

## 4) الترقية

```bash
# 1) نسخة قبل أي شيء
curl -X POST http://127.0.0.1:5000/api/backup/run -H "Authorization: Bearer <TOKEN>"
# 2) الكود الجديد
git pull
# 3) إعادة البناء والإقلاع — المخطط يُرقّى تلقائياً عند الإقلاع (Data/DatabaseUpgrader.cs)
docker compose build backend frontend && docker compose up -d
# 4) تحقّق
docker compose logs --tail=80 backend
curl -fsS http://127.0.0.1:5000/health
```

الرجوع للخلف: أوقف الباكند، ثم `POST /api/backup/restore` بملف النسخة، أو
`docker compose down` بدون `-v` (المجلّدات `mysql_data` و`dataprotection_keys` و`backend_backups`
منفصلة عن الصورة؛ `-v` يحذفها عمداً فيمحو البيانات وحلقة المفاتيح).

**لا تعِد تشغيل Docker أو الـ VM الذي يحضن الحاويات وقت ذروة المشتركين**: إعادة التشغيل
تُنزل mysqld و redis و freeradius و l2tp دفعة واحدة، فينقطع كل من على الشبكة.

## 5) أعلام خطر قبل التشغيل على الإنتاج

| المفتاح | الافتراضي | إن تركته مفعّلاً على قاعدة غير حية |
| --- | --- | --- |
| `Scheduling:Enabled` | `true` | يُجري حلقة المنتهين كل دورة: `Auth-Type:=Reject` في radcheck، وإغلاق الجلسة في radacct، ورسالة الانتهاء. الجلسةُ الحيّة تبقى حيّةً حتى يعيد العميل الاتصال |
| `Scheduling:DisconnectOnExpiry` | `false` | يرفع الحلقةَ درجةً: يُرسل Disconnect-Request إلى راوتر العميلِ نفسه فينقطع المشتركُ الحيّ فوراً. مُطفأٌ لأن أثره ميدانيّ — سرٌّ خاطئٌ أو راوترٌ صامتٌ يقطع ناساً بلا فائدة |
| `Billing:Enabled` | `true` | يُصدر فواتير تجديد |
| `MikroTik:Enabled` | `false` | يفتح API الراوتر المركزي ويكتب عليه — شغّله بعد تسجيل الأجهزة |
| `Telemetry:Enabled` | `true` | يستطلع الراوترات بـ SNMP (المجتمع الافتراضي `public`) |
| `Radio:Control:Enabled` | `false` | يفتح الكتابة على الهواء من شاشة «أجهزة الراديو»: تردد وقدرة وفصل ووصل لكل بطاقة. يُرفع وقت الصيانة ويُطفأ بعده — ولهذا لا يُخزَّن في قاعدة الإعدادات |
| `Radio:AllowLoopbackTargets` | `false` | يقبل عنوان `127.x` في بطاقة جهاز، فتكتب المنصة على نفسها ظناً أنها علبة. للتجربة على راديوٍ وهمي فقط |

## 6) ربط المايكروتيك و RADIUS

كل بند هنا مُثبت على محاكي RouterOS (TCP 8728) وقاطع Dynamic Authorization (UDP) كلاهما
`127.0.0.1` — لم يُلْمَس أي راوتر حيّ:

- **الفصل يرسل Disconnect-Request (Code 40)** على UDP 3799، لا CoA-Request (43). بالـ 43 كانت
  الراوترات تردّ CoA-ACK دون أن تفصل أحداً، فتُعلن الجلسة مفصولة وهي حيّة.
- **مَن يرسل الحزمة**: زرّ «فصل الجلسة» في شاشة التحكم يرسلها دائماً؛ أمّا حلقة المنتهين
  فترسلها عن `Client.MikroTikServerId` — أي راوترِ هذا العميل لا أولَ راوترٍ يردّ — فقط حين
  يرفع المديرُ `Scheduling:DisconnectOnExpiry`. مُطفأةً يبقى الفصلُ عند أول إعادة اتصال
  (رفضُ radcheck)، لأن حزمةً بسعرٍ خاطئٍ تقطع بيتاً كاملاً ويظنّ صاحبُه أن اشتراكه انتهى.
- **لكل راوتر سرّه**: الحزمة تُوقَّع بـ `MikroTikDevices.RadiusSecret`، ومصادق ردّ الراوتر
  يُتحقَّق منه قبل أي إعلان نجاح. سرّ لا يطابق = صمتٌ عندنا يُترجم «لم يردّ الراوتر على
  UDP 3799 — منفذ مسدود أو سرّ RADIUS غير متطابق»، ولا يصل أبداً كـ «تم الفصل».
- **`read_clients = no`** (`radius/entrypoint.sh:81`): جدول `nas` لا يحكم المصادقة الآن،
  فFreeRADIUS يقبل كل العملاء بالسرّ الواحد `RADIUS_SHARED_SECRET` من `clients.conf`. أسرار
  الأجهزة الفرديّة نافذة لـ CoA وحدها. لتحويلها إلى مرجع للمصادقة أيضاً، وبهذا الترتيب:
  1. صفحة «أجهزة MikroTik» ← زر «تسجيل في nas»، وراجع تقرير كل جهاز (مصدر السرّ يجب أن
     يكون «جهاز»، والتعارض مع السرّ العام مبلَّغاً عنه).
  2. تأكّد أن السرّ المكتوب **داخل الراوتر نفسه** هو المسجَّل عندنا — لا يمكن قراءته من الجهاز.
  3. ثم `read_clients = yes` في `mods-available/sql` وأعد تحميل radius.
  الخطوة 3 تُرفض عندها مصادقة كل راوتر سرّه مختلف فعلياً — فلا تسبقها.
- **الراوتر الميت لا يعلّق الطلبات**: `ConnectTimeout × Attempts` لكل محاولة، و`MaxParallel`
  فحصاً متوازياً (ثمانية أجهزة أحدها صامت = زمن جهاز واحد لا مجموعها)، وبعد `FailThreshold`
  فشل متتابع يُستثنى الجهاز `BreakSeconds` وتظهر «مستثنى مؤقتاً … إعادة المحاولة خلال N ثانية».
- **يبقى على الحيّ**: أن ينفذ UDP 3799 من مضيف التطبيق إلى كل راوتر، مثال بقاعدة على الجهاز
  `/ip firewall filter add chain=input protocol=udp dst-port=3799 src-address=<مضيف التطبيق> action=accept place-before=0`،
  وأن يقبل الراوتر Dynamic Authorization من ذلك العنوان (تُثبتها محاولة فصل واحدة تظهر في
  التقرير كـ ACK لا كصمت).
- **`radpostauth` لا يحفظ كلمة المرور**: كان استعلامُ الحزمةِ نفسِها يكتب في عمود `pass`
  النصَّ الصريحَ من `%{User-Password}` — قياسٌ 2026-12-01: طولُ العمودِ كطولِ السرِّ وأولُ
  حروفه مطابقةٌ له. `radius/Dockerfile` يستبدلُ ذلك التعبيرَ بعلامةِ `SQL-Removed` ثابتة،
  ويُفشِلُ البناءَ إن لم يجدِ النصَّ ليُبدِله (فلا يعودَ التسريبُ صامتاً في نسخةِ حزمةٍ
  قادمة). السجلُّ يبقى كما هو: اسمٌ ونوعُ الردِّ (Access-Accept / Access-Reject) ووقتٌ —
  وهذا ما يكفي لكشفِ محاولةِ دخولٍ متكرّرة. قاعدةٌ عملتْ قبلَ الإصلاحِ تُنظَّف مرةً واحدة،
  و`preflight.sh` (§9) يخبرُكَ إن بقي فيها سطرٌ كذلك — السؤالُ `LIMIT 5` لا عدٌّ كاملٌ
  لأنَّ الجدولَ يكبرُ مع كلِّ محاولةِ دخول:
  `docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system' <<< "UPDATE radpostauth SET pass='SQL-Removed' WHERE pass <> '' AND pass <> 'SQL-Removed';"`
  (لا شيءَ في التطبيقِ يقرأ العمودَ أصلاً، والبناءُ لا يعيدُ كتابةَ القديمِ من نفسِه).
- **توقيعُ الحزمَ بابٌ، لا قرارٌ مُسبق**: `RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR` (في `.env`،
  وافتراضِيُّه `no` = سلوكُ الصورةِ اليوم حرفيّاً) يقلبُ `require_message_authenticator` في
  `clients.conf` المولَّدِ وفي `radiusd.conf` معاً. مقيسٌ على الحزمةِ المحليّة 2026-12-01
  بحزمةٍ يدويّةٍ بلا Message-Authenticator: مع `no` وصلت Access-Accept، ومع `yes` سقَطَت
  بصفتِها «Insecure packet … Packet does not contain required Message-Authenticator».
  الرفعُ إلى `yes` يُزيلُ تحذير BlastRADIUS من السجل، ويقطعُ كلَّ راوترٍ لا يوقّع
  Access-Request — فلا تُرفَعْ قبلَ أن تُجرّبَ راوتراً حيّاً من أسطولِك.

## 6.1) أجهزة الراديو (#148): ما يفتح وما يُغلَق

شاشة «أجهزة الراديو» تقرأ من أربع لهجاتٍ جاهزة — RouterOS API (8728)، airOS بجلستيه
(rpc و cgi-ap)، Mimosa REST — ولهجةٍ خامسة عبر «قالب أوامر» يُحرَّره المشغّل نفسه لكامبيوم
وتاكارديا والصيني. كلٌّ منها مُثبت على علَبٍ وهمية؛ لا موجةٌ حيّة لُمست:

- **البوابة**: `Radio__Control__Enabled=false` افتراضياً. القراءة والجولة و«قوالب الأوامر»
  تعمل بلا البوابة؛ التنفيذ والقدرة والفصل والوصل تُرفض بالعربية وتقول اسم المفتاح. ترفعه
  من البيئة لنافذة صيانة ثم تُطفئه — لا يمرّ عبر شاشة الإعدادات كي لا يبقى مفتوحاً بعد الصيانة.
- **الأسرار**: كلمة مرور كل بطاقة تُخزَّن مشفّرة (Data Protection) ولا ترجع في أي ردّ؛ الردود
  تحمل `hasPassword` فقط. استضف البطاقات على شبكة إدارة داخلية. الصلاحيتان هما `radio.view`
  للقراءة و`radio.manage` للكتابة (تنفيذ/قدرة/فصل ووصل/قوالب) — لا صلاحية ثالثة باسم
  `radio.apply` في النظام، فمن لا `radio.manage` عنده تُرفض كتابتُه بالعربية.
- **من شاشة البرج**: «برج 360» يعرض بطاقات الراديو الموصولة به — ما سُجِّل للبرج مباشرة
  وما سُجِّل لمشتركٍ يخدمه — وزرّ «التحكم بالراديو» يفتح `/radios?towerId=…` على أجهزة
  ذلك البرج وحده. فصلُ جلسة مشتركٍ من جدول أجهزة البرج يمرّ بـ `POST /api/device-control/disconnect`
  (المدير فقط، لأن الحزمة تُسقط جلسة حيّة) ويُوجَّه إلى `MikroTikServerId` لصاحب الجلسة.
- **العنوان**: حارسُ عناوين يرفض `127.x` (و`localhost`) في بطاقة جهاز إلا مع
  `Radio__AllowLoopbackTargets=true`، ويرفض http الصريح على عنوانٍ عام إلا مع
  `Radio__AllowInsecureHttp=true` (مفعّلٌ افتراضياً للعناوين الداخلية).
- **على الراوتر نفسه**: RouterOS يحتاج `api` من IP Service على المنفذ المسجَّل في البطاقة،
  وairOS/Mimosa تحتاج حساب قراءةٍ لا حساب admin حيث أمكن. رسالة البطاقة الميتة تذكر المنفذ
  الذي جُرِّب فعلاً، لا رقماً ثابتاً.
- **قالبان جاهزان للتحرير**: عند أول إنشاءٍ للجدول يظهر «قالب JSON عام» و«قالب نموذج HTML»
  بمفردات المتغيّرات المثبَتة (`${frequency} ${width} ${power} ${ssid} ${enabled}`) ومساراتٍ
  فارغةٍ **عن قصد** — لم يُتحقَّق عنوانٌ على علبةٍ حيّة، والكذبُ بعنوانٍ يجعل الشاشة تقول
  «نجح» وهي لم تقرأ شيئاً. لذلك تُريه الشاشة «لا مسار قراءة في القالب» حتى يملأها من دليل
  الجهاز. حذفُ قالبٍ لا يُعيده الإقلاع التالي (الحارسُ أن يكون الجدول فارغاً كلّه).

## 6.2) أبوابُ البيئة: ما كان مسمّراً في الصورة

مفاتيحُ يقرؤها الكود ولا بابَ لها في النشر؛ كانت قيمتُها تسكن الصورة، فتغييرُها يعني إعادة
بناء. صارت كلها في `.env`، وقيمُها المكتوبة هي افتراضيات `appsettings` **حرفياً** — فمن لا
يضبط شيئاً لا يتغيّر له سلوك:

| الباب (`.env`) | يقرؤه | الافتراضي |
|---|---|---|
| `SCHEDULING_ENABLED` | حلقةُ المنتهين (`Auth-Type:=Reject` + إغلاق radacct) | `true` |
| `SCHEDULING_DISCONNECT_ON_EXPIRY` | حزمةُ الفصل (Disconnect-Request) عند الانتهاء — قطعٌ فعليٌّ للمشترك الحيّ | `false` |
| `BILLING_ENABLED` | إصدار فواتير التجديد ليلاً | `true` |
| `TELEMETRY_ENABLED` / `TELEMETRY_INTERVAL_SECONDS` / `TELEMETRY_SNMP_TIMEOUT_MS` / `TELEMETRY_POLL_CPE_EVERY_CYCLES` / `TELEMETRY_POLL_SESSIONS_EVERY_CYCLES` | حلقة قياس الأبراج وإيقاعها | `true` / 45 / 1500 / 4 / 3 |
| `TELEMETRY_SNMP_COMMUNITY` | مجتمع SNMP — «public» يعرفه كل جهاز | `public` |
| `MIKROTIK_DISCOVERY_ENABLED` / `MIKROTIK_DISCOVERY_INTERVAL_MINUTES` / `MIKROTIK_DISCOVERY_MAX_PARALLEL` | مسح جيران الراوترات (#144) | `false` / 5 / 3 |
| `MIKROTIK_TIMEOUT_MS` / `MIKROTIK_CONNECT_TIMEOUT_MS` / `MIKROTIK_ATTEMPTS` / `MIKROTIK_MAX_PARALLEL` | صبرُ المنصة على الراوتر | 10000 / 5000 / 2 / 6 |
| `MIKROTIK_FAIL_THRESHOLD` / `MIKROTIK_BREAK_SECONDS` | قاطعُ الدائرة: كم زلّةٍ قبل «ميت» وكم صمتٍ بعده | 3 / 60 |
| `RADIUS_HOST` / `RADIUS_ACCT_PORT` / `RADIUS_TIMEOUT_SECONDS` / `RADIUS_RETRIES` | أين خادم RADIUS وكم ينتظر | `host.docker.internal` / 1813 / 5 / 3 |
| `RADIUS_DEBUG` (compose، لا التطبيق) | وضع `-X` في حاوية FreeRADIUS: يطبع كل حزمةٍ وكل كلمة مرورٍ فيها | `no` |
| `RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR` (compose) | إلزامُ NAS بتوقيعِ Access-Request بـ Message-Authenticator | `no` |
| `RADACCT_INDEXES_ENABLED` / `RADACCT_PARTITIONING_ENABLED` / `ANALYTICS_ROLLUPS_ENABLED` | DDL وتلخيصات على جداول حيّة | `true` / `false` / `false` |
| `BACKUP_HEALTH_MAX_AGE_HOURS` | بعد كم ساعة صمتٍ يشتكي `/health` | 36 |
| `BACKUP_ENCRYPTION_PASSPHRASE_FILE` | كلمة التشفير من ملفٍ بدل البيئة | فارغ (المضبوط في `BACKUP_ENCRYPTION_PASSPHRASE` مقدَّم) |
| `SEED_ALLOW_DEMO_ACCOUNTS` | إنشاء admin/admin123 عند الإقلاع | `false` |
| `JWT_SESSION_HOURS` | عمر جلسة الموظف | 5 |
| `RADIO_MAX_PARALLEL_READS` | كم علبةً تُقرأ في الجولة دفعةً واحدة | 6 |

ملاحظتان قبل لمس العمود الأيمن: `RADIUS_HOST` في `appsettings` هو `isp_radius` (حاويةٌ على
شبكة النشر)، وcompose يضبطه على `host.docker.internal` لأن FreeRADIUS هنا يعمل على شبكة
المضيف — هذا فرقٌ مقصودٌ لا سهو. والكتابةُ على الراوتر (فصل/وصل/تردد) لا تفتحها هذه الأبواب؛
تفتحها `MIKROTIK_ENABLED` و`RADIO_CONTROL_ENABLED` وحدهما، وكلتاهما `false` افتراضياً.
`Scripts/preflight.sh` يقرأ أخطرها ويصرخ: حساباتٌ تجريبية على سيرفرٍ حيّ، بوابة راديو مفتوحة،
بطاقاتٌ على حلقة الإرجاع، ومهلةُ نسخٍ أطول من ثلاثة أيام، ومخطَّطُ RADIUSَ ناقصاً في القاعدة
(§9) — لأن ناقصاً يعني رفضاً لكل حزمةٍ بلا سطرِ خطأٍ واحد.

## 7) HTTPS (caddy — اختياري، بلا إعادة بناء صورة)

الواجهة تخرج HTTP صريحاً على 8080 والتوكن يُنقل بلا TLS — هذا القسم هو الحل، وأدواته
جاهزة في المستودع لكنّها **لم تُجرَّب على مضيف حيّ** (لا نطاق بعد، ولا حاويات تشتغل):

```bash
# 1) نقطة DNS A نحو IP السيرفر قبل أي شيء (شهادة Let's encrypt تُطلب من الإنترنت)
# 2) في .env:
SITE_DOMAIN=isp.example.net
WEB_PUBLISH_BIND=127.0.0.1        # فلا يبقى HTTP مفتوحاً جوار HTTPS
CORS_ORIGIN_0=https://isp.example.net   # إن كانت هناك بوابة/تطبيق ينادي الـ API من أصل آخر
# 3) الإشعال
docker compose --profile tls up -d
docker compose logs --tail=40 caddy      # يطلب الشهادة ويُجدّدها بنفسه
curl -I https://$SITE_DOMAIN             # 200 + لا إعادة توجيه إلى http
```

- قبلَ انتظارِ الشهادةِ تحقّقْ أنَّ النطاقَ يُحلُّ فعلاً إلى IP السيرفرِ الجديدِ
  (`nslookup اسمُ النطاق` من جهازٍ خارج الشبكة): السيرفرُ الملغى يبقى في DNS نقطةً
  ميتةً، فيطلبُ caddy شهادةً لعنوانٍ لا يردُّ ويفشلُ بما يبدو timeout لا خطأَ نطاقٍ قديم.
- caddy يمرّر كل شيء إلى `isp_frontend:8080`، ونفس الملف يحوّل `/api` و`/hubs` إلى الباكند،
  فالتطبيق لا يحتاج أي تغيير. `flush_interval -1` مضمّن في `infra/caddy/Caddyfile` حتى
  لا يحتجز جرس SignalR والتقارير الطويلة.
- الراوترات لا تمرّ من caddy: RADIUS على UDP 1812/1813 (مصادقة) و3799 (فصل) إلى المضيف
  مباشرة. مفتوحة في السّيرفر: 80، 443، 1812/1813/3799/udp من شبكات الراوترات فقط.
- `UseForwardedHeaders` مضبوط في التطبيق (الشبكة الحلقية + 10/8 + 172.16/12 + 192.168/16)
  فحدّ الطلبات وسجل التدقيق يريان IP الزائر الحقيقي لا IP الحاوية، و`UseHsts()` يعمل خارج
  التطوير. لا تُضِف بروكسيات أخرى أمام caddy بلا إضافة عنوانها إلى تلك الشبكات.

## 8) CORS (من يملك حق نداء الـ API من المتصفح)

كانت قائمة أصل مكتوبة في الكود بعدة عناوين localhost. أصبحت `Cors:Origins` من الإعداد
(`Startup.cs`)، مثبتٌ بالقياس على التطبيق الحيّ:

| الحالة | النتيجة المقيسة |
| --- | --- |
| `Cors__Origins__0=https://isp.sham.net` | preflight يمرّ وأصله يُعاد في `Access-Control-Allow-Origin` |
| أصل غير مسجَّل (`https://evil.example.com`) | 204 بلا `Allow-Origin` → المتصفح يرفض النداء |
| القائمة غير مضبوطة خارج التطوير | يعمل + سطر `warn: ISPSystem.Startup` يطلب ضبطها |

- **أصل تطبيق APK هو `https://localhost`** (لا `http://`): Capacitor يخدم حزمتَه المحلية
  داخل الـ WebView بمخطط https واسم مضيف localhost. مسموح ضمن القائمة الافتراضية، لكن
  **الضبط يستبدلها لا يضيف إليها**: بمجرد تعبئة `CORS_ORIGIN_0` تسقط عناوين localhost
  كلها، فيجب `CORS_ORIGIN_1=https://localhost` وإلا صمتت كل نداءات التطبيق عند preflight.
- **مفهرَسة حصراً**: `Cors__Origins='a,b'` لا تعمل — قياساً رُفض `https://csv.test`
  وبقيت القائمة الافتراضية. كل أصل في متغيّر مستقل (`CORS_ORIGIN_0/1/2` في `.env`).
- خلف nginx/caddy النداءات نفسية الأصل (`/api/`) فلا تحتاج شيئاً. تحتاجها فقط عند بوابة على
  أصل مستقل أو تطبيق APK يستدعي النطاق مباشرة.
- `*` مقصود بها `AllowAnyOrigin` ويُطبع عندها سطر تحذير في السجل، لأنها لا تُجمع مع
  `AllowCredentials` (التوكن هنا في `Authorization` لا في كوكيز، فلا شيء يضيع بإزالتها).

## 9) سيرفر VPS من الصفر (الترتيب الذي يُجرَّبه)

0. **نظامُ التشغيلِ أوّلاً**: لا شيءَ في القائمةِ يعملُ وخادمٌ بلا نظامٍ — لا عنوانَ IP،
   لا منفذَ SSH، ولا قرصاً فيه docker. من لوحة Hostinger: VPS ← خادمُك ←
   Settings ← *Change OS* ← Ubuntu 24.04 (أو Debian 12)، ثم كلمةُ مرورِ root **من نفسِك
   وفي اللوحةِ وحدَها** (لا تُرسَلُ في محادثةٍ ولا تُكتبُ في ملفٍ متتبَّع)، وبعدها
   `bash Scripts/vps-setup.sh` على السيرفر. إن ظلّتِ اللوحةُ تقول `state: initial`
   بلا IPv4 فالتجهيزُ لم يكتمل عندَ المضيفِ — ticketٌ للدعمِ لا أمرُ shell على جهازِك.
1. **الحجم**: 2 vCPU / 4 GB / 80 GB SSD يكفي لبضع مئات المشتركين في البداية
   (حزمة KVM 2 عند Hostinger = 2 vCPU / 8 GB / 100 GB، فعلى هذا الحجم
   `INNODB_BUFFER_POOL_SIZE≈4G` وهو المكتوبُ في `.env.example`). على 4 GB اجعله `≈2G`:
   الأعلىَ من الرامِ يعني حاويةَ mysql تُقتلُ بـ OOM بعدَ ساعةٍ من الذروةِ لا خطأً واضحاً.
2. **إقفال المنافذ** قبل أول `up`: SSH فقط (22، بمفتاح و`PasswordAuthentication no`)، 80، 443.
   لا تفتح 3309 ولا 5000 ولا 8080 على الإنترنت — الثلاثة مطبوعة على 127.0.0.1 في compose
   إلا 8080 الذي يُقفل بـ `WEB_PUBLISH_BIND=127.0.0.1` عند استخدام caddy.
3. **الراديوس**: 1812/1813/3799 udp تُفتح من شبكات الراوترات حصراً (`RADIUS_ALLOWED_CLIENTS`
   هي المرجع، لا 0.0.0.0/0). والراوترات خلف NAT عند المواقع؟ فلا منافذ عامة لها:
   نفق WireGuard من `infra/wireguard/` يوصل التطبيق بالراوترات، والفصل يسري من داخله.
   **على سيرفرٍ عامٍّ (Hostinger مثلاً) لا تُفتحِ الثلاثة للإنترنت إطلاقاً**: النفقُ هو
   مسارُ الوصولِ — L2TP كما في `MULTI_MIKROTIK_L2TP.md` أو WireGuard — فيصبحُ
   `MIKROTIK_IP` عنوانَ الراوترِ داخلَ النفقِ (10.50.0.x)، و`RADIUS_ALLOWED_CLIENTS`
   شبكةَ النفقِ نفسها لا شبكةَ الموقعِ، وإلا بقيَ كلُّ راوترٍ يردُّ «Access-Reject من
   مجهول» أو صمتاً. ثم من المنصةِ نفسها، بهذا الترتيبِ لا غير:
   شاشةُ «أجهزة MikroTik» ← أضفْ كلَّ راوترٍ بعنوانِ النفقِ وسرِّ RADIUS المكتوبِ عندَه
   ← «افحص» (يجب أن يظهرَ اسمُ الجهازُ وإصدارُ RouterOS، لا «تمّ الاتصال» وحدها)
   ← «تسجيلٌ في nas». بلا هذهِ الخطوةِ لا فصلَ ولا قراءَةَ جلسةٍ صحيحةً ولو كانتْ
   كلُّ مفاتيحِ البيئةِ سليمةً: المصادقةُ تمرُّ بالسرِّ العامِ (`read_clients = no`)، أما
   الراوترُ غيرُ المسجَّلٍ فتبقى أوامرُ Dynamic Authorization بلا سرٍّ فرديٍّ تُوقَّعُ به،
   فتُعلَنُ «لم يردَّ الراوتر على UDP 3799» لا «تمّ الفصل» (§6).
4. **الأسرار**: `bash Scripts/new-env.sh` (لا `cp` ثم تعبئة يدوية — السبب في §2)،
   ثم `bash Scripts/preflight.sh` ثم `docker compose config --quiet`. الملف الناتج
   صلاحياته 600 تلقائياً، والفحص يقرأ `.env` ولا يكتب فيه ولا يُشغّل أي حاوية.
5. **الإقلاع**: `docker compose up -d --build` ← `docker compose ps` ←
   `curl -fsS http://127.0.0.1:5000/health` ← أول مدير (§3) ← `https://نطاقك`.
6. **اسمع تحذيرات الإقلاع قبل أن تشتكي من سلوك**:
   `docker compose logs --tail=80 backend | grep -i warn` — أكثر ما يظهر عادة
   `warn: ISPSystem.Startup` أن `Cors:Origins` غير مضبوطة (§8).
7. **النسخ قبل أول مشترك**: فعّل التشفير والدفع الخارجي من `infra/backups/README-AR.md`
   (الحلقة `keyring_*` تُغلّف مشفّرة؛ نسخة قاعدة بلا الحلقة = أسرار لا تُفتح).
8. **المراقبة**: `BACKUP_CREATE_DAILY=true` + فحص `/health` من خارج السيرفر كل دقيقتين.

### 9.1) سيرفرٌ جديدٌ من نسخةٍ قديمة (ما يحدث فعلاً عند ضياعِ القاعدة)

الترتيبُ لا الاختصار: كلُّ خطوةٍ هنا مُثبَتةٌ على قواعدَ رَميٍّ تحت `C:/tmp`، لا على إنتاج.

```bash
# 1) الكودُ والأسرار
git clone <المستودع> && cd <المستودع>
bash Scripts/new-env.sh
# 2) النسخُ من الوجهةِ الخارجية إلى قرصِ السيرفر
rclone copy drive:shamstc-backups /root/restore --include "backup_*.enc" --include "keyring_*.enc"
# 3) الإشعالُ بلا دورةٍ ليليةٍ أولاً — حتى لا تُدفنَ حالةٌ فارغةٌ فوقَ ما ستستعيده
BACKUP_CREATE_DAILY=false docker compose -f docker-compose.yml \
  -f infra/rclone/docker-compose.offsite.yml up -d --build
# 4) الاستعادةُ من النسخةِ المشفَّرةِ بعدَ تنزيلِها إلى السيرفر:
curl -H "Authorization: Bearer <token>" -F "file=@/root/restore/backup_20261128_013000.sql.gz.enc" \
  http://127.0.0.1:5000/api/backup/restore-encrypted
# 5) إعادةُ الإشعالِ بالنسخِ الدوريِّ ثم الفحصُ العام
docker compose -f docker-compose.yml -f infra/rclone/docker-compose.offsite.yml up -d
bash Scripts/preflight.sh
```

`git clone` ينشرُ آخرَ commitٍ لا عملَك الجاري: قارنْ قبلَها بـ
`git status --short | wc -l`، فإن كانَ الرقمُ أكبرَ من صفرٍ فانسُ الشجرةَ كما هيَ من
جهازِك بـ `bash Scripts/sync-to-vps.sh root@IP --apply --setup` (لا يرسلُ `.env` ولا نسخِ
القاعدةِ ولا `node_modules`، ولا يحذفُ شيئاً على السيرفر). مع `--setup` ينقلُ الشجرةَ ثم
يشغّلُ `new-env.sh` و`vps-setup.sh --apply --drive` على السيرفرِ في الأمرِ نفسِه؛ وإن كانَ
 بيدِك ملفُ نسخةٍ قديمٍ تُريدُ إقامتَها على الاستضافةِ الجديدةِ فأضِف `--seed نسخة.sql.gz`
 فيرفعُها إلى `Backups/` ويستعيدُها ثم يعيدُ إقلاعَ الواجهةِ الخلفيةِ لتجريَ ترقيةُ المخطط (#162).

ولقاعدةٍ بلا تشفيرٍ (نسخةُ `.sql` عاريةٌ من مجلدِ النسخِ أو من لوحةِ الاستضافة):

```bash
gunzip -c backup_20261128_013000.sql.gz | docker compose exec -T mysql sh -c \
  'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -u root "$MYSQL_DATABASE"'
```

ونفسُ النتيجةِ بأمرٍ واحدٍ يرتّبُ الخطواتِ بدلَ سطرٍ تُرتجلُ فيهِ — فحصٌ أولاً، ثم نسخةُ
أمانٍ للهدفِ، ثم استيرادٌ، ثم عدٌّ:

```bash
bash Scripts/restore-dump.sh backup_20261124_083656.sql.gz           # خطةٌ فقط: لا يلمسُ شيئاً
bash Scripts/restore-dump.sh backup_20261124_083656.sql.gz --apply   # أمانٌ في Backups/pre-restore ثم استيرادٌ ثم مقارنةٌ
```

لا يقبلُ `.enc` (لها `restore-encrypted`)، ولا يمسُ قاعدةً غيرَ المسماةِ بـ `--db` (وأصلُها
`DB_NAME` من `.env`)، ولا يقرأُ كلمةَ المرورِ من سطرِ الأوامر (`MYSQL_PWD` فقط)، ويتوقَّفُ
إن كانَ الملفُّ مكتوباً لقاعدةٍ باسمٍ آخرَ لأنَّ سطرَ `USE` فيه ينقلُ الكتابةَ إلى غيرِ ما
تنظرُ فيهِ. واللوحةُ من جهتِها صارتْ تقرأُ `.sql` و`.sql.gz` معاً: الضغطُ يُكتشفُ ببصمةِ
الثنائيِّ لا بالاسمِ، لأنَّ الملفَّ المرفوعَ يصلُ إلى الخادمِ بلا امتدادٍ.

سببانِ يجعلانه استعادةً ناقصةً إن أُهملَا: `DataProtection__KeyPath` في `.env` الجديدة
مفاتيحُهُ غيرُ مفاتيحِ القاعدةِ القديمة، فكلماتُ مرورِ الراوتراتِ و`radius_secret`
تبقى مقفلةً حتى بعدَ رجوعِ الجداولِ — فاعيدُ رفعَ حزمةِ الحلقةِ (`keyring_*.enc`) أو
أعدْ كتابةَ الأسرارِ بعدَ الاستعادة (§4 من `infra/backups/README-AR.md`). والثاني أن
نسخةً أقدمَ من الكودِ الجاريِ تعني جداولَ في النموذجِ لا في القاعدةِ (`EnsureCreated`
لا يبني شيئاً فوقَ قاعدةٍ فيها جدولٌ واحد)؛ الترقيةُ تبنى ما تعرفُ بناءَهُ، وما لا تعرفُهُ
يظهرُ سطرًا في `GET /api/schema/status` باسمِ الجدولِ الناقصِ لا شاشةً بيضاءَ عند أولِ
محاولةِ دخولٍ (`Data/DatabaseUpgrader.cs`). والفرقُ العمليُّ أنَّ الترقيةَ تجري عندَ
الإقلاعِ لا أثناءَ الطلبِ: استعادةُ نسخةِ 2026-11-24 في قاعدةٍ حيَّةٍ أرجعتِ الصفوفَ كلها
ثم ردَّتِ الدخولُ `Unknown column 'u.BranchId'`، وإعادةُ إشعالِ التطبيقِ وحدَها كفيلةٌ
بأنْ يمشِيَ الدخولُ — فرتّبْ: استعادةٌ، ثم إقلاعٌ، ثم دخولٌ. رسالةُ `/api/backup/restore`
تقولُ هذا نصّاً كي لا يظنَّ صاحبُ اللوحةِ أنَّ الاستعادةَ فشلتْ.

وحالةُ الحروفِ في الأسماءِ فرقٌ لا يُستهانُ بهِ عند النقلِ بين الأنظمة: MySQL على ويندوز
يخزّنُ الأسماءَ صغيرةً ويغضُّ الطرفَ عن الكبيرةِ (`lower_case_table_names=1`)، وعلى لينكس
الأسماءُ حسّاسةٌ الافتراضُ (`=0`). نسخةٌ مأخوذةٌ من سيرفرٍ ويندوزيٍّ تُستعادُ على لينكس
= جداولُ «موجودةٌ» بحالةِ حروفٍ أخرى ونداءاتُ التطبيقِ كلها PascalCase تفشل. الحلُّ قبلَ
أولِ تهيئةٍ للحجمِ لا بعدَهُ (القيمةُ تُجمَّدُ وقتَ `initdb` وتُعنَّتُ في القاموسِ الداخلي):

```yaml
  mysql:
    command:
      - --lower-case-table-names=1      # فقط على حجمٍ جديدٍ؛ على حجمٍ قائمٍ لن يقلعَ MySQL
```

و`Scripts/preflight.sh` يسألُ عن هذا تحديداً إن وجدَ الحاويةَ قائمةً. ملاحظةٌ أخيرةٌ لا
تُقالُ في العادةِ: الاستعادةُ تُرجعُ اسمَ الأدمنِ القديمِ مع كلمةِ مرورِهِ القديمةِ —
فالهاشُ داخلَ النسخَةِ، ولا بابَ خلفيّ ولا إعادةَ تعيينٍ بلا توكنِ مديرٍ حيّ.

### 9.2) الرفعُ التلقائيُّ اليوميُّ إلى Google Drive

أمرٌ واحدٌ في كلِّ مرةٍ بدلَ عشرِ خطواتٍ متفرقة:

```bash
bash Scripts/drive-setup.sh --install   # rclone على المضيف (الحاويةُ لا تحويها)
bash Scripts/drive-setup.sh             # فحصٌ: ماذا ينقصُ قبلَ أن يعملَ الرفع؟
bash Scripts/drive-setup.sh --apply     # يكتب مفاتيحَ .env غيرَ السرّية (600)
bash Scripts/drive-setup.sh --test      # رفعٌ حقيقيٌّ لملفٍ تجريبيٍّ ثم حذفُه
docker compose -f docker-compose.yml -f infra/rclone/docker-compose.offsite.yml up -d
```

ما بعدها لا يُلمَس: الدورةُ كلَّ 24 ساعةً في `BackupMaintenanceService` (لا cron ولا
systemd)، والتشفيرُ شرطُ الدفعِ (`EncryptedBackupService.OffsiteEnabled`)، والرفعُ
`rclone copyto` يتبعُهُ تحققٌ بالمقارنةِ لا بالمجاملة، والاحتفاظُ `BACKUP_OFFSITE_KEEP`
يمسحُ من الوجهةِ أسماءَ النسخِ وحدها. التوكنُ وأختُهُ لا يُكتبانِ في مستودعٍ ولا في
ملفِ compose — إمّا `RCLONE_CONFIG_DRIVE_TOKEN` في `.env` أو `rclone.conf` مركوبٌ
للقراءةِ فقط. التفاصيلُ والتحققُ من كلِّ مفتاحٍ: `infra/backups/README-AR.md §3ج`.

**كيف تعرفُ أنَ الدفعَ يحدثُ فعلاً، من غيرِ أن تفتحَ Drive؟** حالةٌ واحدةٌ تُقرأُ من
موضعَينِ (`GET /api/backup/status` → `offsiteState`، و`/health` → مفتاحُ `offsite`
في بياناتِ فحصِ النسخ)، وهي تُفرِّقُ بينَ «مضبوطٌ» و«يعمل»:

| الحالة | معناها | حكمُ الفحصِ |
|---|---|---|
| `off` | لم يُطلبْ دفعٌ خارجيّ | لا يتكلّم |
| `blocked-no-encryption` | `BACKUP_OFFSITE_ENABLED=yes` والتشفيرُ مطفأٌ — شرطُ الدفعِ غيرُ محقَّقٍ فلا تخرجُ نسخةٌ أبداً | Degraded |
| `waiting` | مضبوطٌ ومُهيَّأٌ، ولم يعملِ الخطُّ بعدُ في هذه الجلسة (التطبيقُ أُشعِلَ للتوّ) | Degraded |
| `pushing` | دُفعَتِ النسخةُ في آخرِ تشغيلٍ ورُوجِعَ عليها بالمقارنةِ لا بالمجاملة | Healthy |
| `failing` | فشلَ الدفعُ أو لم يُدفعْ شيءٌ مع نجاحِ النسخَةِ | Unhealthy |

السببُ أنَ الصمتَ كانَ يُقرأُ نجاحاً: الفحصُ القديمُ كانَ يحكمُ على عمرِ الملفِ المحليِّ
وحده، فينامُ المديرُ و`Backup:Offsite:Enabled=yes` مكتوبٌ في `.env` والوجهةُ فارغةٌ منذَ
شهرٍ — والآنَ `waiting` و`blocked-no-encryption` صوتٌ مسموعٌ قبلَ أن تحتاجَ النسخةَ فعلاً.
القياسُ في `tests/ISPSystem.Tests/BackupOffsiteHealthTests.cs` (خمسةُ اختباراتٍ على حالةٍ
محمولةٍ في الذاكرةِ، لا قاعدةَ فيها ولا rclone).

### 9.3) سحبُ نسخةِ السيرفرِ القديمِ إلى جهازِك (سحابةُ Hostinger)

طريقانِ لا يتقاطعانِ، والاثنانِ بالقراءةِ فقط — لا يستدعي أيُّهما `snapshot/restore`
لأنَّ الاسترجاعَ بلقطةٍ يمحو قرصَ السيرفرِ كلَّه، وهو قرارٌ يُتّخذُ في اللوحةِ بيدَيك:

```bash
export HOSTINGER_API_TOKEN=<مفتاحُ اللوحة: API & Settings بنطاقِ VPS>
bash Scripts/hostinger-pull.sh              # سيرفراتي + اللقطاتُ + النسخُ الدورية (GET فقط)
bash Scripts/hostinger-pull.sh --vps <id>   # سيرفرٌ واحدٌ بالتفصيل

bash Scripts/hostinger-pull.sh --dump root@IP              # mysqldump حيّ → ~/Downloads/*.sql.gz
bash Scripts/hostinger-pull.sh --pull root@IP:/root/x.sql.gz   # ملفٌّ موجودٌ على السيرفر
```

الوجهانِ الآمنانِ للسحبِ لا يختلفانِ في الأثرِ على السيرفر: يُجرَّبُ أولاً
`docker compose exec -T mysql mysqldump --single-transaction` (لا يقفلُ جداولِ InnoDB
فلا يتعطّلُ الدخولُ أثناءَه)، وإن لم يُخرجْ شيئاً يُعادُ بـ mysqldump من المضيفِ نفسه.
في الحالتين تُقرأُ كلمةُ مرورِ الجذرِ من بيئةِ الحاويةِ على السيرفرِ
(`MYSQL_ROOT_PASSWORD`)، فلا تمرُّ إلى جهازِك ولا تدخلُ سطرَ أوامرٍ عندك.

وصلَ الملفُ؟ لا تُصدّقْ حجمَه، اسألْه:

```bash
bash Scripts/dump-check.sh ملف.sql.gz              # من أين جاء؟ وما عددُ صفوفِ كلِّ جدول؟
bash Scripts/dump-check.sh ملف.sql.gz --import     # استيرادٌ في قاعدةٍ رميَّةٍ ثم حذفُها
bash Scripts/dump-check.sh --grab isp_portal       # اسحبِ القاعدةَ من سيرفرٍ حيٍّ ثم افحصها
MYSQL_PORT=3307 bash Scripts/dump-check.sh --grab isp_portal   # سيرفرُ حاويةٍ على منفذٍ آخر
```

`--grab` لا يعرفُ كلمةَ المرورِ: يأخذُها من `MYSQL_PASSWORD` في البيئة، وإن لم تكن
مضبوطةً سألَكَ mysql نفسُها على الطرفية — فلا تدخلُ في ملفٍ ولا في سجلِّ أوامر.

**إن كانَ السيرفرُ القديمُ ملغىً** — وهو حالُ كلِّ اشتراكٍ لم يُجدَّد — فالسؤالُ لا
يُجابُ بـ SSH بل بتدقيقِ الحسابِ كلِّه، وكلُّ ما فيه قراءةٌ بلا كتابة:

```bash
bash Scripts/hostinger-pull.sh                                        # اللقطاتُ والنسخُ لكلِّ سيرفرٍ حيّ
# ومن داخلِ جلسةِ اللوحةِ في متصفّحك:
#   /api/resources/api/v2/resources?limit=200                          ← كلُ ما على الحسابِ بنوعِه وحالتِه
#   /api/resources/api/v2/resources?state[]=canceled &  ?state[]=deleted
#   /api/billing/jwt/v2/customer/subscriptions?per_page=100
```

حسابٌ لا يُرجعُ فيهِ `canceled` ولا `deleted` شيئاً، ولا لقطاتٍ ولا نسخَ دوريةٍ على
السيرفرِ الجديدِ، وعنوانُ النطاقِ القديمُ لا يردُّ على منفذٍ واحدٍ = لا نسخةَ عندَ
المضيفِ إطلاقاً: قرصُ السيرفرِ الملغى يُمحى عندَ الإلغاءِ لا عندَ الانتهاءِ. لا سبيلَ
إذنَ إلى تذاكرِ الدعمِ (اذكرْ عنوانَ السيرفرِ القديمِ ومعرّفَ الطلبِ وتاريخَ الانتهاءِ)
ولا إلى ما دفعَ التطبيقُ نفسُه خارجاً قبلَ الإلغاءِ: Google Drive بـ
`Scripts/drive-setup.sh`، أو مجلدُ `Backups/` على جهازٍ كانَ يشاركُه، أو تصديرٌ يدويٌّ
من phpMyAdmin حفظتَه يوماً. وقبلَ حكمِ الضياعِ اسألْ قاعدتَينِ محليّتَينِ بـ `--grab`:
ويندوزَ على 3306 والحاويةَ على 3307 — فكثيراً ما نُسخَ الإنتاجُ إلى الجهازِ مرةً وبقي.

`dump-check` يقرأُ رأسَ الـ dump فيقولُ `-- Host: 127.0.0.1` إن كانت النسخةَ محليةً
لا نسخةَ الإنتاجِ — وهي التفصيلةُ التي تُضيّعُ ساعةً عند كلِّ استرجاع. ثم يعدُّ
الصفوفَ من نصِّ `INSERT` قبلَ أن يلمسَ سيرفراً، ويكشفُ أسماءَ الجداولِ الصغيرة
(نسخةُ ويندوز) لتنبيهٍ واحدٍ مذكورٍ في §9.1. ما لا يقدّمُ حسابَ صفوفٍ دقيقاً يقولُه
بـ«~» ولا يدّعيَ اليقين.

## 10) تطبيق الجوال (APK واحد للبوابتين)

الـ APK ليس بوابة ثانية: `frontend/dist` نفسه (نفس شيفرة React، لا نسخة «موبايل»
منفصلة) يُغلَّف بحزمة أندرويد عبر Capacitor. `Login.tsx` يوجّه وحده: دخول موظف →
`/dashboard`، دخول مشترك → `/portal`، و`PrivateRoute` يمنع كل بوابة على الأخرى.

**البناء** — السكربت `Scripts/build-apk.sh` يفعل الخطوات الأربع بترتيبها ويتحقق منها:

```bash
API=https://نطاقك/api bash Scripts/build-apk.sh
# الناتج: frontend/android/app/build/outputs/apk/debug/app-debug.apk
```

ومن يريد يده على كل خطوة، فهي هذه (من مجلد `frontend`):

```bash
VITE_API_BASE_URL=https://نطاقك/api npm run build   # الخبز يتم وقت البناء
npx cap sync android                                 # dist → assets/public + capacitor.config.json
cd android && ./gradlew.bat assembleDebug
```

- **`VITE_API_BASE_URL` تُخبز وقت البناء**: لا يقرأها أندرويد من `.env` السيرفر. بلا هذه
  القيمة يبقى الأساس `/api` النسبي، الذي داخل الـ WebView يشير إلى `https://localhost/api`
  — أي إلى الحزمة المحلية نفسها — فكل نداء يفشل بصمت. اكتب النطاق كاملاً قبل البناء.
- **أصل التطبيق `https://localhost`**: أضِفه إلى CORS (§8) لا `http://localhost`.
- **المتطلبات المقيسة على هذا الجهاز**: Android SDK فيه `platforms/android-36`
  (`compileSdk=36`، `minSdk=24`)، و**JDK 21 لا 17**: `:capacitor-android` يصرّح
  `sourceCompatibility 21`، فمع `JAVA_HOME` عالمي على jdk-17 يفشل Gradle برسالة
  غامضة بعد دقائق (`Java compilation initialization error / invalid source release: 21`).
  `Scripts/build-apk.sh` يقيس إصدار `JAVA_HOME` ويتحوّل إلى JBR 21 المضمّن في Android
  Studio إن كان أقدم. `android/local.properties` يجب أن يشير إلى مجلد الـ SDK
  (ملف محلي، خارج git).
- **`dl.google.com` لا يُرجع شيئاً من هذه الشبكة** (404 لكل قطعة، حتى للنسخ المخبّرة
  محلياً)، لذلك أُضيفت مرآتان عامتان بعد `google()` في `android/build.gradle` — للجذر
  ولمشاريع node_modules معاً (`:capacitor-android` يعلن كتلته الخاصة فيطلب AGP مرة أخرى).
- **build-tools**: AGP 8.13 يطلب 35.0.0 افتراضياً، وهي غير مثبّتة هنا وتنزيلها محجوب،
  فيُفرض ما هو مثبّت (`36.1.0`) من `android/build.gradle`. على جهاز بـ 35.0.0 الحقيقية:
  `BUILD_TOOLS_VERSION=35.0.0` أو احذف الإجراء كله.
- **الأيقونة والشارة**: `frontend/assets/icon.png` (1024) و`splash.png` (2732) تُنتجان
  منها كل الكثافات بـ `npx capacitor-assets generate --android`. الأيقونة الحالية مكبَّرة
  من `public/favicon.png` (256 بكسل) فتظهر ناعمة على الشاشات عالية الكثافة؛ استبدلها
  بأصل 1024 حقيقي ثم أعد التوليد.
- **debug ≠ توزيع**: `app-debug.apk` موقّع بمفتاح التصحيح العام (debug keystore) المعروف
  لكل مطوّري أندرويد، فيُصلح للتجربة على أجهزة الفريق فقط. لتوزيعه على المشتركين يلزم
  توقيع release (§10.1)، ولا تُرفَع نسخة debug إلى متجر إطلاقاً.

### 10.1) توقيع نسخة التوزيع

```bash
keytool -genkeypair -v -keystore shamstc-release.keystore -alias shamstc \
        -keyalg RSA -keysize 2048 -validity 10000
```

ثم `android/keystore.properties` (خارج git: `*.keystore` و`keystore.properties`
مُستثناة) بالحقول `storeFile / storePassword / keyAlias / keyPassword`، و`app/build.gradle`
يقرأها ويوقّع إن وُجدت. **كلمة مرور keystore لا تُستعاد**: من ضاعت لا يستطيع رفع تحديث
لنفس التطبيق، لأن المتجر يطابق بصمة المفتاح لا اسم الحزمة.

## 11) PWA: نفس البناء يُثبَّت من المتصفح

`public/manifest.webmanifest` + وسوم `index.html` تجعل الموقع قابلاً للتثبيت (Chrome
على أندرويد: «إضافة إلى الشاشة الرئيسية»). لا service worker: لا توجد بيانات مخزَّنة
يحتاج الأمر إبطالَها، والتثبيت وحده لا يتطلبه. الـ APK يبقى الأفضل للمشتركين
(أيقونة، لا شريط عناوين، و`https://localhost` أصلٌ ثابت لا يتغير بتغيير النطاق).

## 12) خدمة التحليلات المصاحبة (بايثون — اختيارية بالكامل)

ما بعد التلخيص (#121): الجداولُ الساعية/اليومية تبقي الأرقامَ في متناول اللوحة، وهنا
تجلس حاويةُ FastAPI/pandas تحسب ما لا يحسنه SQL — التوزيعَ الكميّ (p50/p95/p99) وذروةَ
الساعة وتمهيدَ المنحنيات. لا تُقلَع إلا بصراحةٍ، والجسرُ في الخلفية معطّلٌ افتراضياً.

**لماذا لا تُقرأ من المتصفح مباشرةً؟** لأن الخدمة لا تعرف أحداً: تعرف فقط أن هذا
الطلبَ مُوقَّعٌ بالتوكن الداخلي، وأن هذا النطاقَ مسموحٌ به. أمّا مَن المتكلّم وماذا
يرى — فذلك عملُ `.NET` وحده، فهو الذي يملك البطاقةَ والصلاحياتِ والنطاق.

### 12.1) التشغيل

```bash
# 1) في .env: ولّد السرّين واملأهما
#    ANALYTICS_INTERNAL_TOKEN=$(openssl rand -hex 32)
#    ANALYTICS_DB_PASSWORD=$(openssl rand -hex 24)
#    ANALYTICS_SERVICE_ENABLED=true
# 2) إن كانت القاعدة قائمةً أصلاً: أنشئ مستخدم القراءة قبل الإشعال
docker compose exec -T mysql sh /docker-entrypoint-initdb.d/02-analytics-user.sh
# 3) الإشعال — profile منفصل، فلا تتغيّر كتلةُ من لا يريد الطبقة
docker compose build analytics && docker compose --profile analytics up -d
```

التحققُ من مكانين: داخل الحاوية `GET :8000/live` (حياتها هي)، ومن المتصفّح
`GET /api/analytics/service` (أن الجسر يراها). هذه الثانية تمرّ بكل بوابة الموظف،
فهي البرهانُ لا تلك.

محلياً بلا حاوية: `analytics-service/README.md` (§ التشغيل محلياً) يشغّلها بـ venv على
`127.0.0.1:8000`، ثم تُمرَّر للخلفية متغيّراتٌ ثلاثة في البيئة —
`ANALYTICS_INTERNAL_TOKEN` و`Analytics__Service__Enabled=true` و
`Analytics__Service__BaseUrl` — لا في `appsettings`: السرُّ في ملفٍ متتبَّعٍ سرٌّ منشور.
على قاعدةِ إنتاج: لا تُشغَّل الطبقةُ قبل إنشاء `analytics_ro`، فافتراضيُ الاتصالِ root
وهو يظهرُ تحذيراً في `/health` لا عطلاً.

القياسُ الحيُّ بعدَ الإشعال (هذا الجهاز، ٢٠٢٦‑١٢‑٠٢): صورةٌ بـ ٧٢٧ ميغابايتٍ تُقلعُ
`isp_analytics` بلا منفذٍ على المضيف، وفتحةُ حياتِها خضراء، وسجلُّها يسمّي وصولَهُ
`analytics_ro@mysql:3306/isp_system`. سبعُ نقاطِ `/api/analytics/service/*` تردُّ ٢٠٠
وبلا توكنٍ ٤٠١، وفي `…/service` نفسِهِ `available: true` و`readOnly: true` و
`db.reachable: true` — لا في `/health` (تلك حياةُ التطبيقِ والقاعدةِ لا عيونُ الطبقةِ
المصاحبة). وتصديرُ Excel ملفٌّ حقيقيّ بـ ٤٢٥٨ بايتٍ بـ MIME الورقةِ، و`POST
/api/analytics/rebuild` ٢٠٠ برسمٍ لطولِ النافذة. لا يظهرُ في شيءٍ من ذلك سرٌّ: مسحٌ على
`dsn|password|root@|3306|3307|analytics_ro` في كلِّ الأجوبة = صفر. الأصفارُ التي تراها
الرسومُ هنا أصفارُ قاعدةٍ ليس فيها `radacct` بعدُ — لا خطأُ وصل؛ القاعدةُ الحيّةُ
تُظهرُ منحنياتِها كما هي.

`Scripts/preflight.sh` (§10) يسألُ عن هذا البابِ بثلاثِ حالاتِه: مُطفأٌ فيقولُ
مقصودٌ لا عطل، ومفتوحٌ بلا حاويةٍ فيحذّرُ من ٥٠٢ ويسمّي أمرَ الإشعال، ومفتوحٌ
بـ `analytics_ro` ناقصٍ فيحذّرُ من أصفارٍ على شاشةٍ خضراء. يقرأُ البابَ من الحاويةِ
الحيّةِ لا من `.env`، لأنَّ ما في الملفِ قد لا هو ما رُئيَ عندَ الإقلاع.

### 12.2) ما يضمنه الإقلاع

- بلا `ANALYTICS_INTERNAL_TOKEN` (أو أقصر من 32) **ترفض الحاويةُ الإقلاع** برسالة
  عربيةٍ في السجل: لا «تعمل وترفض كلَّ طلب» — الأصعب تشخيصاً.
- الجلسةُ تُفرض `READ ONLY` على مستوى MySQL، وكلُّ نصِّ استعلامٍ يمرّ بحارسٍ يرفض
  أيَّ كتابةٍ أو حروفٍ زائدة، فالمحاولةُ تُرفض ثلاث مرات: الصلاحيةُ، والجلسةُ، والنصّ.
- لا `ports:` لخدمة analytics في compose: لا سبيلَ إليها من خارج `isp_network`،
  ولا docs ولا CORS ولا جلسات.
- التوكنُ لا يسير في أيِّ ردٍّ للمتصفّح، وسلسلةُ الاتصال (`dsn`) تُخفى في الجسر قبل
  أن تخرج من `.NET` — البرهانُ في `C:/tmp/verify_analytics_bridge.py`: 33 تحقّقاً
  منها «الردُّ لا يحوي 3307» و«القاعدةُ بعد الجسر كما قبله حرفياً».

### 12.3) الأعطال وكيف تكلّمك

| الحالة | ما تراه | المعنى |
|---|---|---|
| الطبقة معطّلة | 503 `Analytics:Service:Enabled=false` | لا شيء مكسور — لم تُطلب |
| بلا توكن في البيئة | 503 `ANALYTICS_INTERNAL_TOKEN` | الخلفية لا تحمل السرّ الداخلي |
| حاويةٌ ميتة/عنوانٌ خطأ | 503 `تعذّر الوصولُ إلى خدمة التحليلات على <url>` | الشبكةُ لا الاستهلاك |
| مهلة | 504 `انتهت مهلةُ الوصول…` | ارفع `ANALYTICS_SERVICE_TIMEOUT` أو ضيّق المدة |
| بلا `analytics.view` | 403 يسمّي الصلاحية | بوابةُ الموظف، لا عطل |
| قاعدةٌ بعيدة/مقفلة | 503 `تعذّرت القراءةُ من قاعدة البيانات: <سبب>` | المنفذ/الصلاحية/الجدول |

الفرقُ بين «لا بيانات» و«لا وصول» هو الفصلُ في الجسر: اللوحةُ التي تخلطهما تكذبُ بصمت.

### 12.4) نقاط الـ API

- `GET /api/analytics/service` — صحةُ الطبقة (بلا `dsn`، مع تحذيرات المشغّل).
- `GET /api/analytics/service/hourly?from=&to=&branchId=&clientId=` — منحىً ساعيٌّ
  بمجموعاته وتوزيعه. المدةُ إلى سنةٍ كحدٍّ أقصى، والرفضُ قبل الرحلة.
- `GET /api/analytics/service/daily?days=&branchId=&clientId=` — مثيلُها اليومي.
- `GET /api/analytics/service/anomalies/usage?days=&branchId=&clientId=` — راياتُ من
  خرجَ على عادةِ أيّامِه هو (#124)؛ يومانِ أقلَّ مدةٍ لأنَّ وسيطاً من يومٍ واحدٍ ليس أساساً.
- `GET /api/analytics/service/anomalies/sessions?hours=&branchId=&clientId=` — الأنماطُ
  الأربعةُ من `radacct` مباشرةً؛ الافتراضيُّ أسبوعانِ (336 ساعة).
- `GET /api/analytics/service/churn/model?days=&branchId=` — نموذجُ الانقطاعِ بأوزانِه
  ومقاييسِه وانقسامِه الزمنيّ (#125)؛ لا درجةَ بطاقةٍ فيهِ.
- `GET /api/analytics/service/churn/scores?days=&branchId=&clientId=` — درجاتُ المقطعِ
  الأحدثِ بأسبابِها؛ `clientId` هنا عرضٌ لا مرشّحُ تدريب (§12.7).

الكلُّ خلف `Policy = "Staff"` + `analytics.view`، والنطاقُ يُترجَم من بطاقة المستخدم
إلى `unrestricted`/`branch_ids` في الرحلة — التصفيةُ تُطبَّق مرّةً في `.NET` ومرّةً
ثانيةً في SQL بايثون، لا مرّةً واحدةَ ويُفترض بها الصدق.

### 12.5) مولّدُ بيانات المحاكاة (#123) — على قاعدةٍ رَميٍّ فقط

للتلخيصِ (#121) والخدمةِ المصاحبةِ (#122) أن يُجرَّبا بأرقامٍ تشبه الحقيقةَ قبلَ أن
يُجرَّبا على حقيقتها. المولّدُ يكتبُ في `radacct` وحده، ولا يُشغَّلُ إلّا على قاعدةٍ
لا يخسرُها أحدٌ:

```bash
# قاعدةٌ رَميٌّ على منفذِ التطويرِ المحليّ (3307)، بلا سرٍّ في سطرِ الأوامر
export SYNTH_DB_PASSWORD='...'          # أو DB_PASSWORD أو MYSQL_PWD — لا غيرُها
python analytics-service/synthetic.py --database isp_synth --host 127.0.0.1 --port 3307 \
       --days 30 --users 40 --anomalies --seed 7
python analytics-service/synthetic.py --database isp_synth --host 127.0.0.1 --port 3307 --report
python analytics-service/synthetic.py --database isp_synth --purge 2612011530
```

الأربعُ الطبقاتِ التي ترفضُ قبلَ أن تكتب (`analytics-service/README.md` § مولّدُ
المحاكاة): قالبُ اسمِ الرميِ، ثم `SELECT DATABASE()` من السيرفرِ لا من طلبِنا، ثم
الأسماءُ المحميّةُ (قائمةُ الكودِ + كلُّ `DB_NAME` في `.env`)، ثم ختمُ `SYNTH-<stamp>`
في كلِّ سطرٍ ليكونَ المحوُ `DELETE … LIKE` مطابقاً لا حصراً بتاريخٍ يُخمَّن. والتجاوزُ
المقصودُ عن قالبِ الاسمِ يحتاجُ مفتاحَينِ معاً:
`--allow-any-database --confirm <الاسمَ نفسَه>`.

- **على قاعدةِ إنتاجٍ: لا يعمل، ولا يُحاوَل.** `isp_system` واسمُ `.env` مرفوضانِ
  رفضاً صريحاً مهما بدتِ الصلاحيّاتُ محدودةً — الكتابةُ في `radacct` الحيّةِ تعني
  فاتورةً وألواحاً وشكوى مشترك.
- `--report` و`--purge` قراءةٌ وحذفٌ لما خُتمَ به؛ لا يمسّانِ سطوراً كتبها المحاسبُ حقاً.
- بلا جدولِ `radacct` في الهدفِ ترفضُ بجملةٍ عربيةٍ تسمّي الملفَ الذي يطبّقُ المخطّطَ
  (`radius/database/radius_schema.sql`)، لا بانهيارِ اتصالٍ إنجليزيّ.
- البرهانُ على الجهازِ لا في الورقة: `analytics-service/tests/test_synthetic_guard.py`
  (٣٨ تحقّقاً) و`tests/ISPSystem.Tests/UsageRollupTests.cs` — الثاني يُلخّصُ أسطراً
  بهذا الشكلِ عبرَ محرّكِ التلخيصِ الحقيقيّ ويقارنُ الثواني والبايتاتِ سلّةً سلّة.

### 12.6) كشفُ الشاذِّ (#124) — قراءةٌ ولا شيءَ غيرُها

المسارانِ الجديدانِ في الحاويةِ نفسِها وبالبوابةِ نفسِها؛ لا عامِلَ جديدَ ولا جدولَ
يكتبُ في أحد. ما يحتاجُه المشغّلُ معرفتُه قرارانِ لا أكثر:

- **من أين تُقرأ الأنماط.** `usage` من `UsageDaily` (سطرٌ في اليومِ للبطاقةِ، لا ألفُ
  جلسة)، و`sessions` من `radacct` مباشرةً لأنَّ flap وstale زمنيّانِ لا مجاميع: مئةُ
  جلسةٍ قصيرةٍ تساوي في التلخيصِ جلسةً واحدةً طويلة، والفرقُ هو السؤالُ المطروح.
  فالأخيرُ يحتاجُ `radacct` على القاعدةِ التي يشيرُ إليها `ANALYTICS_DB_NAME`؛ في النشرِ
  المرفقِ هي القاعدةُ نفسُها (`infra/mysql/03-radius-schema.sh`)، وإن فصلتَها فاذكرِ
  اسمَها هناك — والرفضُ عندَها عربيٌّ يسمّي الجدولَ لا رسمٌ فارغ.
- **الجلساتُ المفتوحةُ تُقرأ كلُّها** مهما بَلَغَ عمرُها (`OR a.acctstoptime IS NULL`)،
  لأنَّ مطلوبَ `stale` هو الجلسةُ التي نسِيَها المحاسبُ منذَ أسبوعٍ بالضبط. لهذا يَسَعُ
  الاستعلامُ صفوفاً أقدمَ من النافذةِ المرسلةِ بـ`hours`، وليسَ تسريباً: النطاقُ لا
  يُتجاوَزُ، وسقفُ `ANALYTICS_MAX_ROWS` ما زالَ فوقَهما ويُعلَنُ في `truncated` حينَ يقطع.

عمرُ القراءةِ لا يتغيّرُ بشيءٍ هنا: لا جلسةَ كتابةٍ تُفتَحُ، وكلُّ نصٍّ يصلُ السائقَ
يمرُّ بحارسِ `assert_select_only` قبلَ التنفيذ (`tests/test_anomaly.py` يرفضُ `DELETE`
ولو جاءَ من نقطةِ نهايةٍ غيرِ متوقَّعة).

**الإثباتُ المقيسُ** في `analytics-service/README.md` (§ كشفُ الشاذِّ): 214 راياً على
4128 جلسةٍ محاكاةٍ بأسماءِ أنماطِها الأربعة، و11 راياً على 273 صفاً لثلاثَ عشرةَ
بطاقةً، و`ghost` من 18 إلى صفرَ لمّا حُصِرَ النطاقُ بمركزٍ واحد. الجسرُ في `.NET`
ممتَحَنٌ وحدهُ بـ`tests/ISPSystem.Tests/AnalyticsBridgeTests.cs` (١٨ تحقّقاً): الرابطُ
يحملُ أرقامَ مراكزَ لا هويّات، والتضييقُ يُضَيِّقُ ولا يُوسِّع، والتوكنُ في ترويسةٍ
لا في عنوانٍ يُقرأ من سجلِّ وسيط، والعطلُ يرجعُ بجملةِ الـ sidecar العربيةِ ورمزِه.

### 12.7) نموذجُ انقطاعِ الاشتراك (#125) — رقمٌ معَ دليلِه لا رقمٌ وحده

مسارَانِ جديدانِ في الحاويةِ نفسِها، والقراءةُ نفسُها (`UsageDaily`)، وبلا أيِّ
كتابةٍ أو عامِلٍ أو جدولٍ جديد. ما يحتاجُ المشغّلُ معرفتَه أربعةُ قرارات:

- **التسميةُ مرئيةٌ لا مخفيّة.** «انقطعَ» تعني: نشاطٌ في نافذةِ نظرٍ (`observation_days`،
  45 يوماً افتراضياً) ثم صفرُ ثانيةٍ وصفرُ جلسةٍ في نافذةِ حكمٍ (`label_days`، 21 يوماً)
  بعدَ المقطع. لا عمودَ `retained` في القاعدةِ ولا نيةَ في إضافتِه؛ النافذتانِ بارامترانِ
  يُراجَعانِ، لأنَّ الرأيَ الذي لا يُراجَعُ لا يُناقَشُ بل يُنفَّذ.
- **الانقسامُ زمنيٌّ، والماضي فقط يُعلِّم.** `splitAt` قيمةُ مقطعٍ لا فهرسَ سطر، وكلُّ
  سمةٍ تُحسَبُ من `[cutoff-obs+1, cutoff]` دونَ أن تتنفّسَ هواءَ المستقبل. البطاقةُ
  تظهرُ في عدّةِ مقاطعَ، وتوزيعُها العشوائيُّ على التدريبِ والاختبارِ يرفعُ الرقمَ ولا
  يحسّنُ التنبّؤَ — وهذا الفرقُ هو كلُّ ما في اللوحة.
- **البطاقةُ في الطلبِ عرضٌ لا مرشّحُ تدريب.** `client_id` لا يدخلُ SQL في هذينِ
  المسارينِ إطلاقاً: النموذجُ يتدرّبُ على السكّانِ في النطاقِ ثم يُدرِّجُ البطاقةَ
  المطلوبَةَ، لأنَّ حصرَ القراءةِ بمشتركٍ واحدٍ يتركُ عيّنةً بحجمِ واحدٍ ومقاييسَ
  لا معنى لها. الردُّ يقولُ ذلكَ صراحةً في `trainedOn`.
- **لا يُثنى على النموذجِ بلا أساس.** معَ كلِّ مقياسٍ يرجعُ `baseRate` ومرجعانِ
  ساذجانِ (`daysSinceLastAlone` و`majorityClass`)؛ وإنْ كانتْ AUCُ المدرَّبِ أدنى من
  AUCِ «أطولُ صمتٍ أعلى خطراً» اشتعلَ تحذيرٌ في `warnings` بدلَ أن تُتركَ لوحةٌ جميلةٌ
  تُقرأُ ثقةً. `tenureDays` يُعرَضُ ولا يوزَنُ: عمرُ البطاقةِ يزيدُ معَ التقويمِ لا معَ
  السلوك، ووزنٌ عليهِ يُزيحُ احتمالَ الكلِّ ولا يُغيّرُ ترتيبَهم.

التكرارُ مضمونٌ بلا بذرةٍ عشوائيّة: انحدارٌ لوجستيّ كاملُ الدفعةِ بأوزانٍ صفرٍ
ابتدائياً، فلا يختلفُ رقمٌ بينَ تشغيلينِ على السطورِ نفسِها (`randomSeed: null`
معلَنٌ في `model.hyper`).

**عندَ التشغيلِ على قاعدةٍ حقيقية**: مدّةٌ لا تتّسعُ للنافذتينِ تُرفضُ بـ400 قبلَ الرحلةِ
الأولى (`days < observation_days + label_days`)، والمناطقُ التي لم تنقطعْ فيها بطاقةٌ
ترجعُ `single_class` بسببٍ عربيٍّ لا برسمةٍ فارغة، ومركزٌ لا سطورَ تلخيصٍ لهُ يرجعُ
`no_data`. بناءُ `UsageDaily` شرطُ الأرقامِ كلِّها — بلا عاملِ التلخيصِ (#121) لا تاريخَ
يُقسَمُ زمنياً، والرفضُ يسمّي ذلكَ في `too_few_samples`.

**الإثباتُ المقيسُ** في `analytics-service/README.md` (§ نموذجُ الانقطاع): 32 بطاقةً ×
120 يوماً على قاعدةٍ رَميٍّ، وثمانيةُ انقطاعاتَ محقونةٍ بتواريخَ متدرّجةٍ → انقسامٌ
`2026-10-28`، وAUC قياسٌ `0.9633` بدقّةٍ `1.0` واسترجاعٍ `0.8667` و`brier 0.0228`،
و`8/8` إصاباتٍ بلا كاذبةٍ واحدة، وتحذيرُ المرجعِ الساذجِ مشتعلُ لأنه أسرعُ منه
(`0.9959`)، وتشغيلانِ متتاليانِ يُرجعانِ الأوزانَ والمقاييسَ حرفيّاً. المولّدُ نفسُه
لا يحقنُ انقطاعاً (`--anomalies` للشذوذِ وحدهُ)، فالإثباتُ يحذفُ سطورَ `UsageDaily`
للمنقطعاتِ صراحةً — وهو ما يراهُ المشغّلُ حينَ يسكنُ المشتركُ فعلاً. لا شيءَ من هذا
يُقرِّرُ اتصالاً بمشتركٍ ولا فاتورةً؛ القرارُ في `.NET` والشاشةِ كما كانَ دائماً.

### 12.8) شاشةُ التحليلِ وتصديرُ Excel (#126) — حقُّ النظرِ وحقُّ الملفِ حقّان

`/analytics` في واجهةِ الموظفينَ قرصٌ جديدٌ في القائمةِ يظهرُ لمن معهُ `analytics.view`
فقط، وخمسُ تبويباتٍ (الاستهلاكُ، شذوذُ الاستهلاكِ، أنماطُ الجلساتِ، انقطاعُ الاشتراكِ،
الخدمةُ) تقرأُ المساراتِ نفسَها التي في §12.4 و§12.6 و§12.7 بلا حسابٍ في المتصفّحِ:
كلُّ رقمٍ على الشاشةِ هو ما حسبتْهُ pandas، والصفحةُ تُسمّيهِ فقط. هذا قرارٌ لا تفصيلٌ —
لو أعادتِ الواجهةُ جمعَ يومٍ لكانَ في اللوحةِ مسارٌ ثانٍ قد يختلفُ عن الملفِ المُصدَّرِ
من الردِّ نفسِه، ولا شيءَ يمسكُ ذلكَ الاختلافَ لاحقاً.

**نقطةُ التصديرِ**: `GET /api/analytics/service/export?kind=…` وترجعُ ملفاً
(`application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`) لا JSON. خلفَ
`Staff` و`HasPermission` مرّتينِ: `analytics.view` **و** `analytics.export` — فالقادرُ
على النظرِ ليس بالضرورةِ القادرَ على حملِ القاعدةِ في ظرفٍ. الصلاحيةُ الجديدةُ مُعلَنةٌ
في `PermissionSeed` وممنوحةٌ لـ `Accountant` وحدَها (المديرُ يمرُّ بتجاوزِ الصلاحياتِ)،
وكلُّ ملفٍ يُبنى يدخلُ سجلَّ التدقيقِ بسطرِ `AnalyticsExport` بمَن بناهُ وبالنوعِ
والنطاقِ والنافذةِ وحجمِ الملفِ بالبايتِ. المصنِّفُ `AnalyticsExcelService` (EPPlus، رخصةٌ غيرُ تجاريّةٍ صريحةٌ في
الباني): ورقةُ أسطرٍ + ورقةُ «ملخّصٍ»، وللانقطاعِ ورقتا مقاييسَ وأوزانٍ؛ الأرقامُ تُكتبُ
أرقاماً لا نصّاً فيصيرُ `SUM` ممكناً، والورقُ RTL، والعنوانُ في آخرِ عمودٍ هو «التفسيرُ»
لأنَّ القراءةَ العربيةَ تبدأُ من اليمينِ.

**ما يجبُ أن يعرفَهُ المشغّلُ**:
- الفارغُ يُصدَّرُ ولا يُرفَضُ: «لم تسقطْ بطاقةٌ في النطاقِ» نتيجةُ قراءةٍ تُترَكُ في
  الملفِ بأسماءِ أعمدتِهِ وصفْرِ أسطرٍ، لا في الحوارِ فقط. وكذلكَ `truncated: true`
  يُكتَبُ في ورقةِ الملخّصِ لأنَّ الملفَ الناقصَ الذي لا يقولُ عن نفسِهِ يُقرأُ كاملاً.
- عنوانُ قاعدةِ البياناتِ لا يصلُ الملفَ: الجسرُ يُمرّرُ `Masked`/`PublicData` قبلَ
  الباني، والاختبارُ يفتحُ البايتاتِ ويسألُ عن `10.0.0.5` و`root@` فلا يجدهما. اسمُ
  الملفِ `sham-analytics-<kind>-<yyyyMMddHHmm>.xlsx` بالثقافةِ الجامدةِ لا بأرقامٍ
  عربيّةٍ تكسرُها بعضُ أنظمةِ الملفاتِ، والصفحةُ تحفظُ هذا الاسمَ من `Content-Disposition`
  حينَ تقرأُهُ؛ ولو سقطَ الاسمُ بنتِ هوّاءَ باسمٍ فيه الساعةُ ذاتُها، لا باسمٍ ثابتٍ
  يجعلُ من ملفَّينِ في يومٍ واحدٍ نسخةً واحدةً.
- بلا الخدمةِ المصاحبةِ ترجعُ الشاشةُ الجملةَ العربيةَ من الجسرِ (503 معطّلةٌ، 504
  مهلةٌ) لا رسمةً فارغةً؛ وكذلكَ رفضُ التصديرِ يُقرأُ من جسمِ الـ blob لأنَّ axios
  يطلبُهُ ملفاً.
- التصديرُ قراءةٌ فقط: لا سطرَ `HttpPost` على تلكَ النقطةِ ولا كتابةَ في أيِّ جدولٍ،
  والرحلةُ تُغلَقُ بنفسِ ما يُغلَقُ بهِ عرضُ التبويبِ (`days`/`hours`/`branchId`/`clientId`).

**البوابةُ مضاعفةٌ عمداً**: القائمةُ تُخفي القرصَ بـ `canSee(['analytics.view'])`،
والصفحةُ نفسُها ترفضُ قبلَ أيِّ رحلةٍ، والمصنِّفُ لا يُنشئُ شيئاً بلا الصلاحيةِ الثانيةِ.
من جلسَ على رابطٍ مباشرٍ برمزٍ ناقصٍ يرى تنبيهاً عربياً ولا يرى رقماً — والشريطُ العلويُّ
لا يُعطِي نطاقاً أوسعَ من `BranchScope`: منتقى المركزِ داخلَ ما أُذِنَ له به، وتضييقُ
البطاقةِ تضييقٌ لا توسيعٌ.

## 13) لم يُحسم بعد (قراراته، لا نواقص)

- #15/#16 تأكيد ترقية المرحلة 4 على القاعدة الحية وتحويل أعمدة longtext إلى VARCHAR.
- #26 أسرار متتبَّعة في `radius/config` وتاريخ git — تدويرها قراره وحده.
- #56 `SslMode` الصريح في سلسلة الاتصال.
- أيقونة التطبيق مُولَّدة (87 ملف مipmap/splash من `frontend/assets/icon.png`)، لكن
  الأصل نفسه مكبَّر من `public/favicon.png` (256×256): يلزم أصل 1024×1024 حقيقي قبل
  التوزيع الرسمي، وإلا تبدو الأيقونة ناعمة على الشاشات عالية الكثافة (§10).
- الـ APK لم يُثبَّت على هاتف ولم يُجرَّب على جهاز: البناء والتوقيع ومحتوى الحزمة
  مُتحقَّق منها آلياً (`aapt2 dump badging` + `assets/public`)، لكن تجربة الدخول
  والفوترة على شاشة محمولة ما زالت يدوية — ابدأ بـ `adb install -r` على جهاز اختبار.
- الحزمة كلها غير مُودَعة في git (`DEPLOY-AR.md` و`infra/` و`Scripts/` و`frontend/android/`)؛
  الإيداع قراره بعد مراجعة `git status`، فبعض ما ظهر فيه حذف مقصود وبعضه ليس كذلك.
