# عقدُ الـAPI (البندُ ٢٠)

خريطةُ ما يقدّمُهُ الخادمُ للأمامِ وللأجهزةٍ، بلا أسرارَ: لا توكنَ، ولا كلمةَ مرورٍ، ولا سلسلةَ اتصالٍ.
الأرقامُ مأخوذةٌ من `qa/logs/swagger-browser-plate.json` (تفريغُ Swagger من صفيحةٍ حيّةٍ) ومن
العدِّ الآليِّ في `Controllers/`، لا من الذاكرةِ.

## ١) العنوانُ الأساسُ: من أينَ يُقرأُ المسارُ

| البيئةُ | ما تستخدمُهُ الواجهةُ | المصدرُ |
|---|---|---|
| إنتاجٌ | `/api` نسبياً خلفَ nginx | السطرُ الأخيرُ في `frontend/src/services/api.ts` |
| تطويرٌ | `http://localhost:5000/api` مطلقاً | `import.meta.env.DEV` في `frontend/src/services/api.ts:6-7` |
| تطويرٌ ببديلٍ صريحٍ | `VITE_API_BASE_URL` | نفسُ السطرِ، ويسبقُ كلَّ افتراضٍ |

**قيدُ بيئةِ تطويرٍ معروفٌ**: `frontend/vite.config.ts` يعرّفُ توجيهِ `/api` إلى `127.0.0.1:5050`، لكنَّ
نداءاتِ التطويرِ لا تمرُّ بالتوجيهِ لأنَّ العنوانَ مطلقٌ. النتيجةُ المقيسةُ: إذا لم يكنِ الخادمُ على
`5000` بعينِهِ جمّدَتِ الشاشةُ ستّينَ ثانيةً ثمَّ أخطأتْ بـ«شبكةٌ غيرُ معروفةٍ». لا يغيّرُ هذا سلوكَ
الإنتاجِ، لكنَّهُ يجعلُ «أيَّ منفذٍ آخرَ» فخّاً لمن يُقلِعُ الخادمَ بيدِهِ.

## ٢) الغلافُ: ثلاثُ حقولَ لا رابعَ لها

كلُّ نقطةِ أعمالٍ تُرجِعُ `ApiResponse<T>` (`Helpers/ApiResponse.cs`) بترميزِ JSON ذي المفاتيحِ
المبدوءةِ بحرفٍ صغيرٍ:

```json
{ "success": true, "message": "Success", "data": [] }
```

- النجاحُ: `Ok(ApiResponse<T>.Ok(data, "رسالةٌ عربيّةٌ"))` — **٤٨٩ موضعاً** في ٦٩ متحكِّماً.
- الرفضُ العمليُّ: `BadRequest(ApiResponse<string>.Fail(ex.Message))` — **٤٦١ موضعاً**. الرسالةُ
  عربيّةٌ وتسمي السببَ، لأنَّ الواجهةَ تعرضُ `message` كما هو.
- الأرقامُ الدلاليّةُ: ٢٠٠ للنجاحِ، ٤٠٠ لرفضِ العملِ، ٤٠٣ لرفضِ النطاقِ
  (`BranchScopeException` يُترجَمُ إلى ٤٠٣ برسالتِهِ العربيّةِ في `Middleware/ExceptionMiddleware.cs`،
  لا ٥٠٠)، ٤٠١/٤٠٣ من طبقةِ الإذنِ، ٥٠٠ للاستثناءِ غيرِ المعالَجِ بعبارةِ «حدثَ خطأٌ داخليٌّ في النظامِ»
  (تفاصيلُ الاستثناءِ تُضافُ في التطويرِ فقط).
- الأشكالُ الثلاثةُ لبياناتِ القائمةِ (مباشرةٌ، أو `data.items`، أو `data.rows`/`data.list`) قائمةٌ
  فعليّاً؛ أيُّ عميلٍ جديدٍ يجبُ أن يتحمّلَها كما يفعلُ `rows()` في `qa/browser_seed.py`، وإلا قرأَ
  «لا شيءَ» على صفيحةٍ فيها صفوفٌ.

## ٣) حجمُ السطحِ: ٤٨٤ عمليةً على ٣٨١ مساراً

عدٌّ من تفريغِ Swagger للصفيحةِ الحيّةِ (`GET /swagger/v1/swagger.json`، لا من الوصفِ):

| المقياسُ | القيمةُ |
|---|---|
| مساراتٌ معلَنةٌ | **٣٨١** |
| عملياتٌ | **٤٨٤** |
| التوزيعُ | `GET` ٢٢٥ · `POST` ١٧٥ · `PUT` ٤٢ · `DELETE` ٤١ · `PATCH` ١ |
| متحكِّمٌ في `Controllers/` | **٦٩** |
| وسومٌ (tags) | **٦٨** |
| أكبرُ المجموعاتِ | Radios ٣٥ · Clients ٢٦ · NetworkInventory ٢٢ · Accounting ٢٠ · Analytics ١٣ · Materials ١٢ · MikroTikDevices ١٢ · HrPayroll ١١ · MikroTik ١١ · Radius ١١ |

إعادةُ توليدِ الخريطةِ (تطويرٌ فقط — Swagger مقفلٌ في الإنتاجِ عمداً كي لا تُنشَرَ خريطةُ الـAPI):

```bash
curl -s http://localhost:5000/swagger/v1/swagger.json -o qa/logs/swagger-browser-plate.json
```

## ٤) المصادقةُ والإذنُ: البابُ مُغلَقٌ بالافتراضِ

- **الحملةُ**: `Authorization: Bearer <jwt>`. لا كوكيزَ، لذلكَ `AllowCredentials` مع قائمةِ أصولٍ
  مضبوطةٍ لا مع `*`.
- **سياسةُ الافتراضِ**: `FallbackPolicy = RequireAuthenticatedUser()` — كلُّ نهايةٍ بلا صفةٍ تُطلَبُ
  منها دخولٌ، فلا بابَ يُترَكُ مفتوحاً بالسَّهو لمتحكِّمٍ جديدٍ.
- **المفتوحةُ صراحةً**: ٧ نداءاتِ `[AllowAnonymous]` في ٤ ملفاتٍ فقط: `api/auth/login`،
  `api/auth/client/login`، `api/auth/register`، فحصُ رابطِ التفعيلِ، التفعيلُ، حالةُ المخططِ
  `api/schema/status`، وساحبُ المواردِ البشريّةِ (لهُ مصادقتُهُ الخاصّةُ).
- **فصلُ الموظفِ عن العميلِ**: سياسةُ `Staff` تشترطُ `Claim "Type" = "employee"`، لأنَّ توكنَ بوابةِ
  العميلِ يحملُ الدورَ `Client` فيرضي `[Authorize]` الخاليَ من الأدوارِ — قياساً وصلَ توكنُ عميلٍ واحدٌ
  إلى ٣٩ نقطةَ موظفينَ قبلَ هذا الحاجزِ.
- **الأدوارُ**: `AdminOnly`، `AccountantOnly` (Admin أو Accountant)، و١٤٨ حاجزَ
  `[HasPermission("…")]` موزّعةٌ على ٢٩ ملفَّ متحكِّمٍ. كلُّ رمزِ صلاحيةٍ يجبُ أن يكونَ مُعلَناً في
  الكتالوجِ (`PermissionContractTests`).
- **الإبطالُ الحيُّ**: `OnTokenValidated` يسألُ الجدولَ في كلِّ طلبٍ (`StaffSessionAuthority`)، فمن
  حُذفَ أو خُفِّضَ سقطتْ ورقتُهُ على أيِّ نسخةٍ لا عندَ انتهاءِ مدةِ التوكنِ (`Jwt:SessionHours`).

## ٥) الوسائطُ بترتيبِها، والترتيبُ هنا عقدٌ

```
UseForwardedHeaders → ExceptionMiddleware → UseRouting → UseCors("AllowFrontend")
  → ThrottleAuditMiddleware → UseIpRateLimiting → UseAuthentication → UseAuthorization
  → SecurityAuditMiddleware → BackupHealthRestrictionMiddleware → endpoints
    ( /health · /health/backup · MapControllers · /hubs/notifications )
```

- `UseForwardedHeaders` أولاً: بلا قبولِ `X-Forwarded-For` من nginx تُنسَبُ كلُّ الطلباتِ إلى عنوانِ
  الحاويةِ، فيصيرُ الحدُّ ضيّقاً على الشرعيّينَ جميعاً. الثقةُ ممنوحةٌ للحلقةِ الراجعةِ وشبكاتِها
  الخاصّةِ فقط.
- `ThrottleAuditMiddleware` **قبلَ** المقيِّدِ: الطلبُ المقصوصُ لا ينزلُ لأسفلَ، فأيُّ سجلٍّ بعدَهُ لا
  يُستدعى — وكانَ طوفانُ ٤٢٩ يمرُّ بلا أثرٍ.
- `UseIpRateLimiting` **بعدَ** CORS: حتى تصلَ ٤٢٩ إلى الواجهةِ كرمزٍ مفهومٍ لا كـ«شبكةٍ غيرِ معروفةٍ».
- `/health` و`/health/backup` مفتوحتانِ `AllowAnonymous` لأنَّ فحصَ الحاويةِ لا يحملُ توكناً؛
  إغلاقُهُما يجعلُ الحاويةَ «غيرَ صحيحةٍ» بلا عطلٍ حقيقيٍّ. أمّا `/health/backup` فمقيّدٌ بعدَ ذلكَ
  بـ`BackupHealthRestrictionMiddleware` ([Startup.cs:619](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L619)):
  طرفيٌّ محليٌّ أو عنوانٌ في `Backup:HealthAllowedIps`، وإلّا 404 — لا 401، فوجودُ البابِ نفسِهِ لا يُعلَنُ.
- الترتيبُ لهُ وجهانِ: `UseForwardedHeaders` في أعلى الوسائطِ، والحاجزُ بعدَهُ — فالعنوانُ الذي
  يسألُهُ الحاجزُ قد يكونُ من ترويسةٍ لا من الاتصالِ. التفصيلُ والمِقياسُ في
  [docs/runbooks/security-incident.md §٨](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) (البندُ 250).

## ٦) حدودُ المعدّلِ المطبَّقةُ

| القاعدةُ | الحدُّ |
|---|---|
| كلُّ المساراتِ | ٦٠٠/دقيقة |
| `api/auth/login` | ٥/دقيقة |
| `api/auth/client/login` | ٥/دقيقة |
| `api/client-portal/change-password` | ٥/خمسِ دقائقِ |
| `api/client-portal/activation` و`activation/check` | ٢٠/خمسِ دقائقِ |

شرطٌ كي تعملَ القواعدُ: `EnableEndpointRateLimiting = true`. بدونِهِ تتجاهلُ المكتبةُ كلَّ قاعدةٍ
مرتبطةٍ بمسارٍ — قياساً أعطَتِ العشرونَ محاولةَ دخولٍ الخاطئةُ ٤٠١ عشراً **بلا ٤٢٩ واحدةٍ**.
المخزنُ داخلَ العمليّةِ (`AddInMemoryRateLimiting`)، فنسختانِ من الحاويةِ حدّانِ مستقلّانِ.

## ٧) الإشعارُ اللحظيُّ

`MapHub<NotificationHub>("/hubs/notifications")`، والمسارُ من مصدرٍ واحدٍ (`NotificationHub.HubPath`)
يقرؤهُ الحارسُ والوسيطُ معاً. التوكنُ يُقرأُ من `?access_token=` لهذا المسارِ وحدَهُ في
`OnMessageReceived`، والحاجزُ مُختبَرٌ: المركزُ ليس مفتوحاً للمجهولِ ولا لتوكناتِ العملاءِ
(`NotificationHubContractTests` 3/3). **ولم يُقسْ تدفّقٌ حيٌّ**: الواجهةُ لا تضمُنُ عميلَ SignalR،
وهذا مُعلَنٌ كنقيضِ الادّعاءِ لا كدليلِ عملٍ.

## ٨) كيف تُثبَتُ العلاقةُ بينَ الواجهةِ والخادمِ

لا تُصدَّقُ قائمةٌ يدويّةٌ؛ البواباتُ تقرأُ الكودَ:

| الصنفُ | ما يقطعُ بهِ |
|---|---|
| `FrontendRouteContractTests` (1/1) | لا مسارَ في الواجهةِ يستدعي نقطةَ نهايةٍ لا يعرفُها الخادمُ |
| `FrontendOriginContractTests` (3/3) | أصلُ الطلبِ وعناوينُ التطويرِ لا تُخبّئُ إخفاقاً |
| `ConfigContractTests` (3/3) | مفاتيحُ الإعدادِ التي تقرأُها الشيفرةُ معلَنةٌ في الملفاتِ |
| `AudibleFailureContractTests` (12/12) | كلُّ فشلِ اتصالٍ يصلُ الشاشةَ مسموعاً |
| `SilentFailureProofTests` (6/6) | لا `.catch(() => {})` يُسكِتُ خطأً ماليّاً |
| `NetworkInputValidationTests` (54/54) | ما يدخلُ من الشبكةِ مُتحقَّقٌ منهُ قبلَ اللمسِ |

## ٩) قواعدُ إضافةِ نقطةٍ جديدةٍ

1. غلافٌ واحدٌ: `ApiResponse<T>`، ورسالةُ الرفضِ عربيّةٌ تسمي السببَ والبابَ الذي يحتاجُهُ.
2. `[Authorize]` + `[HasPermission(...)]` من كتالوجٍ مُعلَنٍ؛ لا اعتمادَ على إخفاءِ الزرِّ في الواجهةِ.
3. قراءةُ النطاقِ من الخدمةِ لا من معاملَةِ الطلبِ: المُعرِّفُ من خارجِ نطاقِ الموظفِ **مرفوضٌ ٤٠٣**،
   لا صفحةٌ فارغةٌ تُقنِعُ بأنَّ البياناتِ غيرُ موجودةٍ.
4. عمليةُ مالٍ لا تُعلِنُ نجاحاً قبلَ قراءةِ الصفِّ من القاعدةِ (`MoneyContractTests`).
5. `[AllowAnonymous]` قرارٌ مكتوبٌ صراحةً، لا نتيجةُ نسيانِ صفةٍ.
6. لا قيمةَ سرٍّ في ردٍّ ولا في سجلٍّ: سطورُ التدقيقِ تحملُ الأطوالَ لا القيمَ
   (`AuditRedactionReachTests`).
