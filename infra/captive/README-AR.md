# بوابة الـ Hotspot (Captive Portal) — عربي

صفحتان جاهزتان تُرفعان على الراوتر نفسه ولا تعملان داخل الواجهة React:

| ملف | متى تظهر |
| --- | --- |
| `hotspot/login.html` | عند محاولة الدخول إلى الإنترنت (اسم مستخدم + كلمة مرور) |
| `hotspot/status.html` | بعد نجاح الاتصال أو من "حالة الاتصال" في المتصفح |

## 1) رفع الملفات على الراوتر

لا تنسخ فوق مجلد `hotspot` الافتراضي (فيه صفحات الراوتر الأصلية). اعمل مجلد خاص بك،
مثلاً `hs-sham`:

من الطرفية عبر WinSCP أو:

```text
/file upload address=https://your-server/path/hotspot/login.html name=hs-sham/login.html
/file upload address=https://your-server/path/hotspot/status.html name=hs-sham/status.html
```

أو من WinSCP: افتح `/` وأنشئ مجلد `hs-sham` ثم ضع الملفين داخله بالأسماء نفسها
(`login.html` و`status.html` — أسماء ثابتة لا تُغيَّر).

## 2) تعريف الملف بـ HotSpot Profile

الخاصية الصحيحة في RouterOS الحديث هي `html-directory-override` (لا وجود لخاصية
`html-source` — من يجرّبها يحصل على `no such property`):

```text
/ip hotspot profile print where default-name="default"
/ip hotspot profile set [find default-name=default] html-directory-override=hs-sham
```

طبّقها على الـ profile الذي يستخدمه الـ hotspot فعلياً عندك (تحقق أولاً من
`/ip hotspot print detail` → عمود `profile`). لا تغيّر `login-by` ولا `tls-mode` ولا
`html-cellular-*` — هذي مواضع حساسة على الشبكة الحيّة.

## 3) أسماء الحقول (مهمة جداً)

الراوتر يتوقع تحديداً:

- حقلا `username` و`password` في الـ POST
- حقل مخفي `dst` يحمل `$(link-orig)` وهو ما يُرجع المشترك إلى الصفحة التي طلبها بعد الدخول
- حقل مخفي `popup`

لهذا لا تغيّر `name="username"` و`name="password"` و`name="dst"` في `login.html`، وإلا
يفشل الدخول برسالة `invalid account name or password` حتى لو كانت البيانات صحيحة.

## 4) ما لا يجب وضعه في هذه الصفحات

- **لا** كلمة مرور ولا سر ولا رقم حساب في أي ملف هنا.
- **لا** موارد خارجية (CDN أو خطوط): المشترك غير مسجَّل بعد، فالراوتر يحجب كل طلب خارجي
  قبل النجاح، وأي رابط خارجي يجعل الصفحة تظهر مكسورة. لهذا كل الـ CSS والـ JS inline.
- **لا** متغيرات غير موثّقة. الصفحة تستخدم فقط:
  `identity, username, mac, ip, error, link-login-only, link-orig, link-status, link-logout,
  uptime, session-time-left(+secs), session-timeout(+secs), bytes-in-nice, bytes-out-nice`.

## 5) قبل التشغيل على الشبكة الحيّة

1. عدّل رقم الدعم في `login.html` (النص الحالي `0900 000 000` placeholder).
2. جرّبها على راوتر اختبار أو على profile مؤقت غير مربوط على الجمهور.
3. اختبر ثلاث حالات: دخول صحيح، كلمة مرور غلط (تظهر رسالة عربية)، وحساب منتهي المدة
   (`expired on time` أو رسالة الانتهاء القادمة من RADIUS).
4. تأكد أن `hotspot` interface ما زال يعمل على الوضع الافتراضي عندك قبل التحويل،
   وراقب سجل `/log print where topics~"hotspot"` بعد التطبيق.

## 6) رجوع سريع

لإلغاء الصفحات المخصصة والعودة لصفحات الراوتر الأصلية:

```text
/ip hotspot profile set [find default-name=default] html-directory-override=""
```

الملفات في `/hs-sham/` لا تؤثر ما لم يُشر إليها الـ profile، فتحذفها أو تبقى بلا أثر.
