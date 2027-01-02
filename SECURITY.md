# الأمانُ والصلاحياتُ — SECURITY.md

قُرِئَت كلُّ رقمٍ هنا من الشيفرةِ أو من قاعدةٍ رميةٍ أو من بوابةِ اختبارٍ، بتاريخِ 2026-12-18 — خلا عدِّي الحواجزِ والأبوابِ المفتوحةِ في §١ و§٣، أُعيدَت قراءتُهما 2026-12-29 على شجرةِ `feat/permissions-dashboard-20261225` بأوامرِ §٢ من `docs/dashboard-permissions-plan.md`. لا مفتاحَ JWT، ولا كلمةَ مرورٍ، ولا سلسلةَ اتصالٍ، ولا بصمةَ RADIUS في هذه الوثيقةِ ولا في أيِّ ملفٍّ من المستودعِ؛ حيث يلزمُ الذكرُ ذُكِرَ اسمُ المفتاحِ وحدُهُ. ما ليس مقيساً مكتوبٌ «لم يُقسْ» — لا «نجحَ».

الوثائقُ الشقيقةُ: تفاصيلُ بواباتِ الأمانِ في [engineering-delivery/SECURITY-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/SECURITY-RESULTS.md)، وسجلُّ ما هو مفتوحٌ في [engineering-delivery/REMAINING-RISKS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/REMAINING-RISKS.md)، وعقدُ الأسطحِ في [API.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/API.md).

## ١) الحصيلةُ المقيسةُ

| الطبقةُ | ما قِيَسَ | القيمةُ |
|---|---|---|
| بواباتُ الأمانِ | 16 صنفاً في [SECURITY-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/SECURITY-RESULTS.md) | **212 / 212** |
| عزلُ المركزِ | `BranchIsolationTests` على قاعدةٍ رميةٍ بمركزينِ اصطناعيينِ | **8 / 8** |
| حواجزُ الصلاحياتِ | نداءاتُ `[HasPermission(...)]` في `Controllers/` | **242** في **48 ملفَّ متحكِّمٍ** من 69 |
| الأبوابُ المفتوحةُ | `[AllowAnonymous]` في `Controllers/` | **8** في **4 ملفاتٍ** |
| كلماتُ المرورِ | بنيةُ البصمةِ في `users` و`clients` على اللوحِ الرميّ | **$2a$11$** وطولُها **60** (5 صفوفٍ و6 صفوفٍ اصطناعيةٍ) |
| أسطحُ الشبكةِ | قواعدُ الحدِّ المرتبطةُ بمسارٍ | **6** (واحدةٌ عامّةٌ و5 خاصّةٌ) |

الـ 212 لا تُثبِتُ وجودَ الشاشةِ، بل ملكيةَ القرارِ: أيُّ بابٍ يسمّي رمزَ صلاحيةٍ، ومن يملكْ رمزاً يُرفَضْ بغيرِهِ، ومن لا يملكْ لا يرى.

## ٢) الدخولُ: التوكنُ يولدُ ميّتاً عندَ أولِ خطأٍ في المفتاحِ

من [Startup.cs:373-398](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L373) و[Services/JwtService.cs:96-119](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/JwtService.cs#L96):

| القاعدةُ | التنفيذُ | لِمَ هي كذلكَ |
|---|---|---|
| المفتاحُ لا يُقبلُ ناقصاً | `JwtService.RequireSigningKey` يرمي قبلَ الإقلاعِ إن كانَ أقلَّ من **32** حرفاً | إعدادُ قناةِ التحقّقِ يُستدعى متأخّراً عندَ أولِ طلبٍ؛ من يقلعُ بمفتاحٍ ناقصٍ يُغلقُ الأبوابَ في وجهِ كلِّ موظفٍ بلا سببٍ مسموعٍ |
| المُصدِرُ والمستقبِلُ مُتحقَّقٌ منهما | `ValidateIssuer` + `ValidateAudience` + `ValidateLifetime` + `ValidateIssuerSigningKey` | ورقةٌ موقّعةٌ بصحيحٍ لكن لمستقبِلٍ آخرَ ليست ورقةَ هذا النظامِ |
| لا سِماحَ بالتأخيرِ | `ClockSkew = TimeSpan.Zero` | الانحرافُ الافتراضيُّ (5 دقائقَ) نافذةُ إعادةِ استخدامٍ لتوكنٍ منتهٍ |
| مدةُ الجلسةِ | `Jwt:SessionHours` (افتراضيٌّ **5** في `appsettings.json`) | سياسةُ العملِ لا رقمٌ ثابتٌ؛ مفتاحٌ واحدٌ يقرّرُ |
| توكنُ المركزِ في الاستعلامِ | `OnMessageReceived` يقرأُ `access_token` **فقط** عندما يكونُ المسارُ `NotificationHub.HubPath` | لو قُبِلَ الاستعلامُ على كلِّ مسارٍ لَسَقَطَ التوكنُ في سجلاتِ الوسائطِ والـ Referer |
| إبطالٌ فوريٌّ | `StaffSessionAuthority.GuardTokenValidatedAsync` + ختمُ الطابعِ الزمنيِّ على بطاقةِ الموظفِ | التحقّقُ من التوقيعِ لا يسألُ «هل ما زالَ صاحبُها موظفاً؟» |

الإبطالُ مقيسٌ باثنتي عشرةَ حالةٍ في `StaffSessionRevocationTests`: تخفيضُ الدورِ، الحذفُ، الإيقافُ، التوكنُ الجديدُ لا يحملُ بقاياَ دورٍ سابقٍ، الزملاءُ لا تتقطّعُ جلساتُهم، النسخةُ الثانيةُ من الخدمةِ لا تخدمُ بقائمةِ مديرينَ قديمةٍ، توكنُ العميلِ لا يلمسُهُ حاجزُ الموظفينَ، والتوكنُ القديمُ بلا ختمٍ لا يُرحَمُ.

الوجهةُ الوحيدةُ التي يدخلُ منها التوكنُ من عنوانِ الصفحةِ هي مسارُ الـ Hub؛ والـ Hubُ نفسُهُ مغلقٌ بـ `[Authorize(Roles = "Admin,Accountant,Support,Employee,Technician,SalesPerson")]` في [Hubs/NotificationHub.cs:15](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Hubs/NotificationHub.cs#L15) — كان مفتوحاً، فمجرّدُ معرفةِ العنوانِ تكفي لصيدِ إشعاراتِ الجميعِ.

## ٣) الصلاحياتُ: الحاجزُ في الخادمِ لا في الزرِّ

- **الافتراضُ إغلاقٌ**: `FallbackPolicy = RequireAuthenticatedUser` ([Startup.cs:429](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L429)). بابٌ لم يُذكَرْ لا يفتحُ، لا «لم يُختبَرْ بعدَ».
- **ثلاثُ سياساتٍ**: `AdminOnly` (دورُ Admin)، `AccountantOnly` (Admin أو Accountant)، `Staff` (الادّعاءُ `Type = employee`) — والـ 242 حاجزاً تُبنى على رموزِ الكتالوجِ، لا على أسماءِ الأدوارِ.
- **ثمانيةُ أبوابَ مفتوحةٍ، ولا تاسعَ**: `api/auth/login`، `api/auth/client/login`، `api/auth/register`،
  تحقّقُ الخطوةِ الثانيةِ `api/auth/2fa/verify` (الجلسةُ لم تُصدَرْ بعد، فمنعُ المجهولِ عليهِ منعٌ
  للدخولِ نفسِهِ وسقفُهُ حدُّ IP لا صلاحيةٌ)، فحصُ رابطِ التفعيلِ، التفعيلُ، حالةُ المخططِ، وساحبُ
  المواردِ البشريةِ `api/hr/ingest` (مفتاحُهُ من البيئةِ لا من القاعدةِ، والعقدُ محروسٌ في
  `HrIngestContractTests`). أمّا فحصُ إقلاعِ الحاويةِ فمسموحٌ على نقطتَي النهايةِ بـ`.AllowAnonymous()` في [Startup.cs:651-658](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC-permissions/Startup.cs#L651) لا بصفةٍ، لأنَّ الفاحِصَ لا يحملُ توكنَاً — و`/health/backup` مُقيَّدٌ بالحلقةِ الراجعةِ قبلَهُ.
  القياسُ 2026-12-29: `grep -rn "\[AllowAnonymous\]" Controllers --include=*.cs` ← 8 في 4 ملفاتٍ
  (`AuthController` 4، `ClientPortalController` 2، `HrIngestController` صنفٌ كلُّهُ، `SchemaStatusController` 1).
- **عقدُ الكتالوجِ**: كلُّ رمزِ صلاحيةٍ يُذكرُ في أيِّ مكانٍ يجبُ أن يكونَ مُعلَناً في الكتالوجِ (`PermissionCodes_NamedAnywhere_AreDeclaredInTheCatalog`)، والتجاوزُ الإداريُّ مقيسٌ على الضفتينِ (`AdminBypass_ExistsOnBothSidesOfTheGate`) — فلا «صلاحيةٌ خفيّةٌ» يقرأُها جانبٌ ويتجاهلُها الآخرُ.
- **المالُ**: نقاطُ المالِ تحملُ الحواجزَ على الرموزِ نفسِها التي تسمّيها قائمةُ الواجهةِ، وكلُّ قراءةٍ ماليّةٍ إمّا حاجزٌ أو استثناءٌ مكتوبٌ باسمِهِ (`EveryMoneyReadingAction_EitherCarriesAGateOrIsNamedHere`).
- **الحاجزُ الأعمى الذي صُحّحَ**: كانَ ماسحُ `GuardCodes` يقطعُ نافذةَ القراءةِ عندَ أولِ `}`، ف`{id}` داخلَ `[HttpGet("{id}")]` كانت تُخفي حارسَ `users.view` عن الفحصِ — بوابةٌ تظنُّ أنها ترى. مُصلَحٌ بالبدءِ من `)]`، والدليلُ في [FINDINGS-AND-FIXES.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/FINDINGS-AND-FIXES.md) بندَ ل٢.

الواجهةُ تُخفي الأزرارَ، وهذا تزيينٌ لا حماية: الاختباراتُ تُثبِتُ القرارَ من الطريقينِ — القائمةُ المرشَّحةُ والمنفذُ بمعرّفٍ مباشرٍ — لأنَّ التاريخَ يقولُ إنَّ المنفذَ المباشرَ كانَ يفتحُ ما تُغلقُهُ القائمةُ.

## ٤) كلماتُ المرورِ والمحاولاتُ

| البندُ | القيمةُ المقيسةُ | المصدرُ |
|---|---|---|
| الخوارزميةُ | bcrypt بصيغةِ `$2a$11$`، طولُ البصمةِ 60 حرفاً | قراءةُ بادئةِ العمودِ في `users` و`clients` على اللوحِ الرميّ (لا قيمَ ولا بصماتٍ كاملةً) |
| المكتبةُ | BCrypt.Net-Next 4.0.3 | [ISPSystem.csproj:23](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/ISPSystem.csproj#L23) |
| بصمةٌ تالفةٌ في القاعدةِ | الدخولُ مرفوضٌ، والسجلُّ يسمّي البطاقةَ المكسورةَ | [Services/PasswordService.cs:34-42](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/PasswordService.cs#L34) — «خطأٌ في كلمةِ المرور» هنا كذبةٌ: العطلُ في القاعدةِ لا من صاحبِ الحسابِ، والعدّادُ لا يُثقَلُ بذنبٍ ليسَ ذنبَهُ |
| قفلُ التخمينِ | **8** محاولاتٍ موزّعةٌ على نافذةِ **60** دقيقةً تقفلُ الحسابَ **15** دقيقةً | [Services/AuthSecurityService.cs:28-30](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/AuthSecurityService.cs#L28) |
| عطلُ جدولِ القفلِ | الدخولُ يمرُّ والسجلُّ يسمّي العطلَ | قاعدةُ الملفِ: حارسٌ لا يعملُ وصمتٌ في السجلِّ أضرُّ من قفلٍ كاذبٍ — ولا يجوزُ أن يُظَنَّ البابُ مؤصداً وهو مفتوحٌ |
| روابطُ التفعيلِ | تُخزَّنُ ببصمتِها لا بمفتاحِها؛ **72** ساعةً افتراضاً وسقفُها **336**؛ تُستهلكُ مرةً واحدةً | [Services/AuthSecurityService.cs:32-33](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/AuthSecurityService.cs#L32) |
| كلمةُ مرورِ المشتركِ في RADIUS | تُكتَبُ في `Cleartext-Password` لأنَّ هذا ما يقبلُـهُ FreeRADIUS لتسجيلِ الدخولِ | قيدٌ في البنيةِ لا سهوٌ؛ لذلكَ تغييرُها من بوابةِ العميلِ محصورٌ بـ**5** محاولاتٍ كلَّ خمسِ دقائقَ |
| البابُ الثاني (TOTP) — 4.5 | **اختياريٌّ لكلِّ موظفٍ**: من لم يُفعّلْهُ يدخلُ ببابٍ واحدٍ، ولا مفتاحَ في الإعداداتِ يُجبرُ أحداً | [Services/TwoFactorService.cs:101](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L101) — حالةُ البابِ تُقرَأُ عندَ الدخولِ (`IsEnabledAsync`) لا في مسارِ الإذنِ ولا في أيِّ طلبٍ آخرَ، وحارسُ «لم يسألْ فأدخلْ» مقيسٌ في `AnAccountThatNeverAsked_StillEntersWithOneDoor` |
| سرُّ الرمزِ | **160** بتّاً (20 بايتاً، Base32): أدنى ما توجبُهُ RFC 4226 هو 128 والمُوصى بهِ 160، أي طولُ مدخَلِ SHA-1؛ محفوظٌ في `UserTwoFactors.SecretCipher` ببادئةِ `dp:v1:` أي بمفاتيحِ حمايةِ التطبيقاتِ؛ يخرجُ نصّاً مرةً واحدةً في جوابِ `2fa/setup` لصاحبِ الجلسةِ وحدَهُ، ولا يُقرأُ من أيِّ منفذٍ آخرَ ولا يُكتَبُ في سجلٍّ | [Services/TotpService.cs:36](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TotpService.cs#L36) و[Services/TwoFactorService.cs:180](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L180) — لذلكَ SQLُ بصلاحيةِ المالكِ لا يُخرجُ رمزَ أحدٍ من القاعدةِ، ولا تُنقَلَ بطاقةٌ بين بيئتينِ بنسخِ سطرٍ |
| نافذةُ الرمزِ | **6** أرقامٍ كلَّ **30** ثانيةً، بتحمّلِ **±** خطوةٍ واحدةٍ، والخطوةُ التي استُعمِلَتْ لا تُعيدُ الدخولَ (`LastUsedStep`) | [Services/TotpService.cs:24-30](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TotpService.cs#L24) و[Services/TwoFactorService.cs:431](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L431)؛ المقارنةُ ب`FixedTimeEquals`، والخوارزميةُ محروسةٌ بأشعارِ RFC 6238 الحرفيّةِ في `TotpVectorTests` |
| ورقةُ الطلبِ | تُقرأُ ببصمتِها (`SHA-256`)، وتموتُ بـ**5** دقائقِ أو **5** رموزٍ خاطئةٍ أو بإصدارِ ورقةٍ أحدثَ منها | [Services/TwoFactorService.cs:39-42](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L39) |
| عدّادُ قفلِ الرمزِ | سطرٌ مستقلٌّ في `AuthLockouts` بمفتاحِ `totp`، بنفسِ سقفِ كلمةِ السرِّ (8 محاولاتٍ في 60 دقيقةً تُفضي إلى قفلٍ 15 دقيقةً)، فلا يُثقَلُ عدّادُ الكلمةِ برمزٍ كُتِبَ خطأً ولا العكسُ | [Services/TwoFactorService.cs:53](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L53) لمفتاحِ العدّادِ، و[Services/AuthSecurityService.cs:28-30](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/AuthSecurityService.cs#L28) لأسقفِه المشتركةِ |
| البابُ الحسّاسُ يحتاجُ جلسةً حديثةً | **15** دقيقةً من آخرِ دخولٍ في المواضعِ الأربعةِ: بدءُ التجهيزِ ([`:145`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L145)) وتأكيدُهُ ([`:191`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L191)) وإلغاءُ البابِ ([`:239`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L239)) وتجديدُ الرموزِ ([`:273`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L273))، والرفضُ يُسجَّلُ بأسمِ العمليةِ | [Services/TwoFactorService.cs:50-502](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L50) — جلسةٌ مسروقةٌ منذَ ساعاتٍ لا تنزعُ البابَ عن حسابٍ؛ والمقارنةُ بساعةِ الخادمِ المحليّةِ لأنَّ `LastLogin` مكتوبٌ بها، فمزجُ UTC كانَ يجعلُ كلَّ دخولٍ «قديماً» على سيرفرِ +03 |
| رموزُ الاسترجاعِ | **10** رموزٌ تُعرَضُ مرةً واحدةً عندَ التفعيلِ، لا تُخزَّنُ قيمَها بل بصماتُها (`SHA-256` على الصيغةِ المطبّعةِ)، أبجديةٌ 31 رمزاً بلا I و L و O و 0 و 1، والاختيارُ من العشوائياتِ بلا تحيّزٍ (≈ 50 بتّاً)، تُستهلكُ واحدةٌ واحدةٌ، و«جدِّدْ رموزَكَ» عندَ **3** | [Services/TwoFactorService.cs:44-61](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L44) ومولِّدُها في [`:614`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/TwoFactorService.cs#L614) — إعادةُ الإصدارِ تقتلُ كلَّ ما كُتِبَ قبلَها (`RegeneratingTheSheet_KillsEveryCodeWrittenBefore`) |
| كسرُ قفلِ البابِ الثاني | لا منفذَ API ولا زرَّ أدمنَ: مسارٌ بصلاحيةِ قاعدةٍ مع نسخةٍ صغيرةٍ قبلَ الكتابةِ | [docs/runbooks/security-incident.md §١١](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) — لوحةٌ بسبعةِ موظفينَ لا تُقامَرُ بإقفالٍ، لكنَّ الفتحَ بيدِ من يملكُ القاعدةَ لا بيدِ الشاشةِ |
| الحدُّ التصاعديُّ بالاسمِ — 4.6 | **٣** عثراتٍ على **الاسمِ** تسألُ سؤالاً قبلَ أن تُقرَأَ الكلمةُ، لا على العنوانِ: خلفَ CGNAT جارٌ بريءٌ لا يُقفلُ. السقفُ `LoginGuard:CaptchaAtFailures` (٣ افتراضاً؛ صفرٌ أو أقلُّ يُطفِئُ الحدَّ) | [Services/LoginCaptchaService.cs:37](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L37) للسقفِ، و[`:84`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L84) لشرطِ `IsRequired` الذي يقرأُ `LockState.Attempts` لا `RemoteIpAddress` — والمفتاحُ نفسُ صفِّ `AuthLockouts` الذي يقفلُ البابَ (`user`/`client`) |
| ورقةُ التحدّي | سؤالٌ حسابيٌّ محليٌّ لا نداءَ خارجيَّ (لا Google): جمعٌ أو طرحٌ بين ١١–٩٩، وضربٌ بين ٢–٩ فقط — رقمَانِ من رقمينِ في الضربِ ٨١ خانةً للتخمينِ، والصفرُ والواحدُ يُبطِلانِ السؤالَ؛ يُرسَمُ SVG مشوَّشاً، والجوابُ **لا يُخزَّنُ** والورقةُ تُقرأُ ببصمتِها | [Services/LoginCaptchaService.cs:200-216](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L200) للمولِّدِ، و[`:223`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L223) للرسمِ، و`LoginCaptchas.TokenHash VARCHAR(64)` |
| عمرُها واستهلاكُها | ٥ دقائقَ، وخمسةُ جواباتٍ خاطئةٍ تُميتُها، وجوابٌ صحٌّ يُغلِقُها فلا تُعادُ، ولا تُقبَلُ على اسمٍ غيرِ اسمِها، وورقةٌ جديدةٌ تدفنُ الحيّةَ وتُبرِئُ نفسها من الورقةِ القديمةِ | [`:40`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L40) و[`:43`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L43) للسقفينِ، و[`VerifyAsync:152`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L152) للبوابةِ |
| الجوابُ المرفوضُ لا يُثقِلُ | 400 و`stage:"retry"`، والعدُّ يبقى حيثُ كانَ: عثرةُ الصورةِ لا تُعَدُّ عثرةَ سرٍّ، ولا تُسجَّلُ الكلمةُ في السجلِّ | الإثباتُ `RefusingToAnswer_DoesNotFeedThePasswordCounter` — ثلاثةُ `LoginFailed` وثلاثةُ `LoginCaptchaRequired` و`LockedUntil` فارغةٌ |
| حدُّ IP لم يزُح | ٥/دقيقةٍ على `api/auth/login` و`api/auth/client/login` باقٍ كما هو (2.3): الحدُّ التصاعديُّ طبقةٌ **فوقَهُ** لا بدلٌ منهُ | [Services/ApiRateLimiting.cs](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/ApiRateLimiting.cs) و`ApiRateLimitingTests.RulesAreNumberedAsAgreed` |
| الأرقامُ كما تُكتَبُ | «٧» و«7» سواءٌ عندَ البابِ، فلا يُعَدَّ جوابٌ صحٌّ عثرةً لأنَّ الجوالَ كتبَ هنديةً | [`ParseDigits:271`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L271)، والإثباتُ `ArabicIndicDigits_AreTheSameNumberToTheDoor` |
| ما لا تدّعيهِ الورقةُ | التسميةُ في SVG تحملُ السؤالَ نصّاً (`aria-label`) لقرّاءِ الشاشةِ، فالسلَّمُ يرفعُ كلفةَ الآلةِ ولا يحجبُ عن قارئٍ؛ الجدارُ الباقي ٨ عثراتٍ/١٥ دقيقةً | [`RenderSvg:227`](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/LoginCaptchaService.cs#L227) — صراحةٌ مقصودةٌ لا سهوٌ، ومن حجبَهُ انقطعَ دخولُ المكفوفينَ |
| لا شاشةَ بعدُ تَسألُ | الواجهةُ تقرأُ `message` وحدَهُ من جوابِ الدخولِ (`frontend/src/pages/Login.tsx:144`)، و`AuthContext.tsx:98` يرمي حمولةَ `data` كلها: فلا خانةَ جوابٍ ولا عرضَ SVG. والسقفُ في المستودعِ **٣** ([appsettings.json:217](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/appsettings.json#L217)) وفي الطبقةِ `LoginGuard__CaptchaAtFailures: ${LOGIN_GUARD_CAPTCHA_AT_FAILURES:-3}` — أي أنَّ نشرَ الخلفيّةِ وحدَها يفتحُ باباً يسألُ سؤالاً لا تُريهِ الشاشةُ، فيبقى صاحبُهُ موصولاً بلا مخرجٍ حتى تسقطَ العدّةُ بنافذةِ الستّينَ دقيقةً | شرطُ النافذةِ: إمّا `LOGIN_GUARD_CAPTCHA_AT_FAILURES=0` في `.env` مع هذا النشرِ، وإمّا خطوةُ الواجهةِ في نفسِ النافذةِ. ما قيسَهُ هذا السطرُ شجرةُ العملِ لا الإنتاجَ، و`data.captcha` يصلُ للمتصفّحِ ولا يقرأُهُ أحدٌ |

سطورُ 4.6 محروسةٌ بـ**14** بوابةً في `LoginCaptchaTests`: **2** حسابٌ بلا قاعدةٍ (السقفُ يجيءُ من
البابِ وسخامُ النصِّ يسقطُ على ٣؛ والسلَّمُ يقرأُ العثراتِ لا العنوانَ، فبابٌ مقفولٌ لا ورقةَ لهُ)
و**12** على قاعدةٍ معزولةٍ — من بينها سطرُ التكليفِ حرفيّاً: ثلاثُ عثراتٍ على اسمٍ ← سؤالٌ، والجارُ
على `10.0.0.9` نفسِها يدخلُ ولا يُسألُ ولا يتركُ صفّاً في `AuthLockouts`، وورقةُ الجارِ لا تفتحُ بابَ
الجارةِ، والقفلُ البائدُ أعلى من الحدِّ، والترقيةُ تُعيدُ بناءَ الجدولِ وتُخرِجُ من
`information_schema` اثني عشرَ عموداً بأطوالِها وأربعةَ فهارسَ بأُحادِيّاتِها بلا عمودِ جوابٍ.

كلماتُ مرورِ اللوحةِ والموظفينَ bcrypt: لا يفتحُها بابُ كشفِ الأسرارِ ولا تُكشفُ أصلاً، والسبيلُ إعادةُ التعيينِ من الشاشةِ.

سطورُ البابِ الثاني محروسةٌ بـ**36** بوابةً جديدةً: **19** منها حسابٌ بلا قاعدةٍ ولا بيئةٍ
(`TotpVectorTests`) تسمي اللحظاتِ الستَّ من جدولِ RFC 6238 حرفيّاً وتقيسُ قسمةَ الوقتِ
و`LastUsedStep` وتطبيعَ رموزِ الاسترجاعِ و«لا توكنَ قبلَ الرمزِ»، و**17** على قاعدةٍ معزولةٍ
(`TwoFactorTests`) تسمّي الرحلةَ خطوةً خطوةً: التجهيزُ لا يجعلُ الحسابَ ذا بابينِ قبلَ رمزٍ حيٍّ، والرمزُ الصحيحُ يُنفِقُ خطوتَهُ فلا تُعادُ، والورقةُ القديمةُ تموتُ ما إن تُصدَرَ أخرى، وعطلُ فكِّ التشفيرِ في السيرفرِ لا يُحمَلُ في ذمّةِ صاحبِ الحسابِ قفلاً ولا يمنعُ رمزَ استرجاعٍ، وحسابٌ وُقفَ أثناءَ الرحلةِ لا يعودُ باباً، وحذفُ الموظفِ يأخذُ البابَ ورموزَهُ فتبقى ورقةُ الطلبِ العالقةُ بلا منفذٍ يفتحُها.

## ٥) الأسرارُ: لا في السجلِّ، ولا في المخرجاتِ، ولا في اليدِ

| الحارسُ | ما يُثبِتُهُ |
|---|---|
| `SecretProtector` | أسرارُ الأجهزةِ (راديو، MikroTik، بصمة، وصلات PTP) تُحفَظُ مشفّرةً بمفاتيحِ حمايةِ التطبيقاتِ؛ مسارُ المفاتيحِ `DataProtection:KeyPath` والعبورُ من مفتاحِ البيئةِ |
| `Secrets:RevealEnabled` | **false** افتراضياً: كشفُ السرِّ قراءةٌ في مفتاحٍ حيٍّ، فدورُ الأدمنِ في الشاشةِ وحدَهُ لا يجعلُ البابَ مفتوحاً في الخادمِ. الإطفاءُ مسموعٌ: `/api/secrets/state` يسمّي المفتاحَ، والرفضُ يذكرُ اسمَ المتغيّرِ والبابَ الذي يحتاجُهُ |
| `SecretRevealTests` (10/10) | يكشفُ الصفَّ المطلوبَ وحدَهُ، والغائبُ «مفقودٌ» لا «سرٌّ فارغٌ»، وقاعدةُ RADIUS غيرُ المقروءةِ تُرفَضُ بوصفِها غيرَ مقروءةٍ، وكلُّ مسارِ كشفٍ إداريٌّ ومُقيَّدٌ بحاجزٍ، و**لا قائمةَ تُرجِعُ خاصيّةَ سرٍّ في أيِّ مكانٍ** |
| `AuditRedactionReachTests` (16/16) | أسماءُ اعتمادٍ مركّبةٌ تُقنَّعُ، وقيمتانِ خلفَ تسميةٍ واحدةٍ تُقنَّعانِ معاً، والجارُ القريبُ للسرِّ يبقى ظاهراً حتى لا يفسُدَ التشخيصُ، وتغييرُ كلمةِ مرورِ موظفٍ يتركُ شاهداً يحملُ الطولَ لا النصَّ |
| `SecretRotationGuardTests` (6/6) | سكربتُ التدويرِ لا يغيّرُ شيئاً بلا `--apply`، **ولا يطبعُ قيمةَ سرٍّ أبداً**، ويُحدّثُ مستعملي MySQL قبلَ كتابةِ `.env`، ويحفظُ سرَّ RADIUS داخلَ سقفِ العمودِ، ويدوّرُ `root` أخيراً |

`appsettings.json` في المستودعِ لا يحملُ قيمةَ سرٍّ: `Jwt:Key` فارغٌ، و`ConnectionStrings:*` تُبنى من متغيّراتِ `DB_HOST`/`DB_PORT`/`DB_NAME`/`DB_USER`/`DB_PASSWORD` عندَ الإقلاعِ، و`Backup:Encryption:Passphrase` فارغٌ. القاعدةُ ساريةٌ على الوثائقِ أيضاً: لا بياناتِ مشتركينَ ولا أسماءَ حقيقيةٍ في `engineering-delivery/`.

## ٦) الحدودُ والطلباتُ الساقطةُ

من [Services/ApiRateLimiting.cs](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/ApiRateLimiting.cs) — الحدُّ داخلَ الإطارِ مباشرةً بعدَ أن حُذفتِ الحزمةُ الخارجيةُ (2.3، 2026-12-22):

|السلةُ| مفتاحُها | السقفُ | السببُ |
|---|---|---|---|
| هويّةٌ دخلَتْ | `Type`+`nameid` من التوكنِ | 300/دقيقة | الواجهةُ تستهلكُ أكثرَ من 100 في تصفّحٍ عاديٍّ؛ والحدُّ لم يعدْ مربوطاً بالعنوانِ لأنَّ خلفَ CGNAT مشتركينَ كثراً |
| عنوانٌ بلا توكنٍ | IP | 600/دقيقة | نقاطُ الصحةِ وبوابةُ العميلِ قبلَ الدخولِ — بلا هويّةٍ تُعَدُّ عليها |
| `*/api/auth/login` | IP | 5/دقيقة | الحاجزُ ضدَّ تجربةِ الكلماتِ السرّيّةِ يبقى ضيّقاً، ومعناهُ ما قبلَ المصادقةِ |
| `*/api/auth/client/login` | IP | 5/دقيقة | بوابةُ العميلِ تخمينٌ ثانٍ؛ بلا قاعدتِهِ تخضعُ للعامِّ 600 |
| `*/api/client-portal/change-password` | IP | 5/خمسِ دقائقِ | توكنٌ مسروقٌ + بلا حدٍّ = تخمينٌ على مهلٍ، والنجاحُ يبدّلُ كلمةَ الإنترنتِ نفسِها |
| `*/api/client-portal/activation` | IP | 20/خمسِ دقائقِ | رابطٌ مفتوحٌ بلا دخولٍ، وتوكنُهُ عشوائيٌّ فلا يُخمَنُ |
| `*/api/client-portal/activation/check` | IP | 20/خمسِ دقائقِ | سلةٌ مستقلةٌ لأنَّهُ نقطةٌ في الرحلةِ غيرَ إرسالِ الكلمةِ |

البواباتُ نافذةٌ منزلقةٌ بأربعةِ أجزاءٍ، وسقوفُ المرورِ نافذةٌ ثابتةٌ. 429 تحملُ رسالةً عربيةً في غلافِ `ApiResponse` و«Retry-After» عندَ البواباتِ وحدَها، والترويسةُ معرَّضةٌ في CORS لأنَّ `api.ts` تقرأُها.

الحقيقةُ التي كادتْ تضيعُ: بلا `EnableEndpointRateLimiting = true` كانتِ الحزمةُ الخارجيةُ تتجاهلُ كلَّ قاعدةٍ مرتبطةٍ بمسارٍ — قياساً، عشرونَ محاولةَ دخولٍ خاطئةٍ أعطتْ 401 عشراً **بلا 429 واحدةٍ**. الشرطُ زالَ بزوالِ الحزمةِ، والاختباراتُ الآنَ تقيسُ القطعَ نفسَهُ لا وجودَ الإعدادِ.

ترتيبُ الوسائطِ موثّقٌ لسببٍ لا للزينةِ ([Startup.cs:587-617](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L587)): `ExceptionMiddleware` ثم `UseRouting` ثم `UseCors` ثم `ThrottleAuditMiddleware` **قبلَ** المصادقةِ والحدِّ (الطلبُ المقصوصُ لا ينزلُ لأسفلَ، فأيُّ سجلٍّ موصولٍ بعدَهُ لا يُستدعى — وكانَ الطوفانُ يمرُّ بلا أثرٍ)، ثم `UseAuthentication()` ف`UseRateLimiter()` ف`UseAuthorization()` — المصادقةِ والحدِّ لأنَّ `context.User` قبلَها فارغٌ فتصيرُ كلُّ الهويّاتِ سلةً واحدةً، وقبلَ الإذنِ لئلا يدفعَ المرفوضُ ثمنَ قرارِ الصلاحياتِ، ثم `SecurityAuditMiddleware` بعدَ القرارِ ليسجّلَ 401/403 فعليّاً. الموضعُ محروسٌ في `ApiRateLimitingTests.StartupWiresTheInBoxLimiterAfterAuthentication`.

**مفتوحٌ ومُعلَنٌ**: العدّادُ داخلَ العمليةِ (لا Redis — التكليفُ يمنعُ وسيطاً بلا ضمانِ عزلِ المفاتيحِ، والذاكرةُ هنا فارغةٌ فكانَ `LRU` سيُطيحُ بالعداداتِ تحتَ الطوفانِ). نسختانِ من الحاويةِ = حدّانِ مستقلّانِ، وإعادةُ تشغيلٍ = عدٌّ من الصفرِ. سلّةُ العدِّ حالةُ مرورٍ لا دليلٌ أمنيٌّ: الدليلُ (قفلُ ثمانيِ محاولاتٍ في `AuthSecurityService`، وسجلُّ التدقيقِ) في القاعدةِ.

## ٧) طبقةُ الحافةِ: CORS والرؤوسُ والشهاداتُ

| الضبطُ | القيمةُ | أينَ |
|---|---|---|
| CORS | أصولٌ مسمّىةٌ من `Cors:Origins` مع `AllowCredentials`؛ `*` يُطابَقُ بلا اعتماداتٍ ويولّدُ تحذيرَ إقلاعٍ إن لم تكنِ البيئةُ تطويريّةً | [Startup.cs:350-368](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L350) |
| `X-Content-Type-Options` | `nosniff` always | [frontend/security-headers.conf](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/security-headers.conf) |
| `X-Frame-Options` | `SAMEORIGIN` — لا زراعةَ لصفحةِ دخولٍ في إطارٍ خارجيٍّ | نفسُ الملفِ |
| `Referrer-Policy` | `strict-origin-when-cross-origin` | نفسُ الملفِ |
| `Permissions-Policy` | `camera=(self)` (ماسحُ الباركودِ حيٌّ) والباقي مُطفأٌ | نفسُ الملفِ |
| CSP | `default-src 'self'`؛ و`script-src 'self'` **بلا** `'unsafe-inline'` (الاستثناءُ نُقلَ إلى `frontend/public/font-loader.js` خارجيٍّ، قيسَ 2026-12-21)؛ و`style-src` وحدَهُ يحملُ `'unsafe-inline'` مع `fonts.googleapis.com`؛ و`connect-src` يحملُ `ws:` و`wss:`، و`img-src`/`frame-src` تحملانِ `blob:` | [frontend/security-headers.conf:38](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/security-headers.conf#L38) |
| HSTS | `max-age=31536000; includeSubDomains` — مفعولٌ خلفَ Caddy على HTTPS، ومتجاهَلٌ على 8080 صريحاً | نفسُ الملفِ |
| `server_tokens` | off؛ و`client_max_body_size` = 20M | [frontend/nginx.conf:21](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/nginx.conf#L21) |
| `KnownNetworks` | تُقرأُ من إعدادٍ حتى لا يُخدَعَ `RemoteIpAddress` بترويسةٍ مزيفةٍ | [Startup.cs:445-454](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L445) |
| منافذُ الحاوياتِ | كلُّ منشورٍ مقيّدٌ بـ`127.0.0.1` ما عدا الواجهةَ: MySQL على `127.0.0.1:${MYSQL_PUBLISH_PORT:-3309}` ([docker-compose.yml:77-78](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L77))، Redis `:116-117`، الخلفيّةُ 5000 `:207-208`، evolution `:584-585`؛ والواجهةُ تخرجُ على `${WEB_PUBLISH_BIND:-0.0.0.0}:8080` (`:646-649`) فإغلاقُها إلى loopback قرارُ نشرٍ لا شيفرةٍ (الخيارُ موثّقٌ في التعليقِ نفسِهِ)؛ وcaddy وحدَهُ يفتحُ 80/443 (`:682-684`)؛ و`isp_analytics` بلا منفذٍ منشورٍ | [docker-compose.yml:77-78](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L77) |

`'unsafe-inline'` لم تبقَ في `script-src`: كانَ سببُها معالِجَ `onload` مضمّناً في
`index.html` ينقلُ رابطَ الخطوطِ من `media="print"` إلى `all`، فاستُخرِجَ إلى
[frontend/public/font-loader.js](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/public/font-loader.js)
يُحمَّلُ بـ`<script src="/font-loader.js" defer>` — صفرُ معالِجٍ مضمّنٍ في
[index.html](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/index.html)
(قيسَ 2026-12-21)، فأيُّ حقنِ سكربتٍ مضمّنٍ من ردِّ خادمٍ أو من حقلِ اسمٍ يرفضُهُ
المتصفحُ عندَ `script-src 'self'`.
أمّا `style-src` فاستثنائُها معلومُ السببِ: مكتبةُ التنسيقِ MUI تكتبُ خصائصَ نمطٍ
مضمّنةً على العقدِ، فبدونِها يفقدُ التطبيقُ تنسيقَهُ — ثغرةٌ معلَنةٌ بمفعولِها لا سهوٌ،
وحارسُ `SecurityHeadersGuardTests` يربطُ كلَّ `'unsafe-inline'` في السياسةِ بـ`style-src`
وحدهُ ويسقطُ إن رجعتْ إلى `script-src` أو لم تُرفَعْ الترويسةُ بـ`always`.

## ٨) العزلُ بينَ المراكزِ: ما يُثبَتُ وما لا يُدّعى

التكليفُ يقولُ «لا تعتبرُ وجودَ TenantId في Entity دليلاً على تطبيقِ العزلِ فعلياً». المقيسُ هنا:

| المُثبَتُ | بمَ؟ |
|---|---|
| القراءةُ محصورةٌ بمركزِ الموظفِ والمالكُ يرى الكلَّ | `BranchIsolationTests` — 8/8 على قاعدةٍ رميةٍ بمركزينِ اصطناعيينِ (حمصٌ وطرطوسٌ) |
| النطاقُ يُسمَعُ من `HttpContext` لا من وسيطٍ في التوقيعِ | نفسُ الصنفِ: بلا حقنِ جلسةٍ حقيقيةٍ يرجعُ النطاقُ مفتوحاً، والاختبارُ يحقنُها كي لا يخضرَ كاذباً |
| نطاقُ الفرعِ يُطبَّقُ في الخدمةِ لا في القائمةِ | `BranchScopeServiceTests` (14/14) |
| رؤيةُ العهدةِ مربوطةٌ بالحاملِ والمشرفينَ في الخادمِ | `CustodyVisibility_IsBoundToHolderAndSupervisorsInTheServer` |
| توكنُ العميلِ لا يمرُّ من حاجزِ الموظفينِ | `ClientToken_IsNotRevokedByTheStaffGuard` |
| قاعدةُ الاختبارِ لا تكونُ حيّةً أبداً | `IsolationGuardTests` (14/14) و`qa/isolated_mysql.py` |

**غيرُ مُدّعى**: لا يوجدُ في المخططِ عمودُ شركةٍ واحدٌ يُرشَّحُ عليه كلُّ استعلامٍ — المحاورُ الأربعةُ الموجودةُ فعلاً هي المركزُ والعهدَةُ والموزّعُ والدورُ. إثباتُ ذلكَ ليس قراءةَ متصفحٍ بل ثامنُ إثباتاتِ الصنفِ نفسِهِ: `Schema_HasNoTenantAxis_BranchCustodyAndResellerAreTheRealOnes` يعدُّ أعمدةَ الصفيحةِ من `information_schema` فيجدُ صفرَ عمودٍ باسمِ `TenantId`/`CompanyId`/`OrganizationId`/`OrgId`/`RealmId`، ويُثبِتُ وجودَ `clients.BranchId` و`cashboxes.BranchId` و`warehouses.BranchId` و`users.BranchId` و`users.BranchScope` و`cashboxes.CustodianUserId` و`clients.ResellerId`. ولا إثباتَ أن كلَّ استعلامَ LINQ يضيفُ المرشِّحَ: الحاجزُ كتابةٌ في الخدمةِ لا فلترٌ عامٌّ في EF، والبوابةُ تحكمُ على المساراتِ والحواجزِ لا على نصوصِ الاستعلاماتِ.

## ٩) ما هو مفتوحٌ فعلاً (لا يُغلَقُ بالوعدِ)

| الرقمُ | المفتوحُ | حالتهُ اليومَ |
|---|---|---|
| ص٣ | `/health/backup` بلا دخولٍ | **أُغلِقَ في 1.1** (التزامُ 9532771): [Middleware/BackupHealthRestrictionMiddleware.cs:27-43](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Middleware/BackupHealthRestrictionMiddleware.cs#L27) يردُّ 404 لكلِّ عنوانٍ ليسَ طرفيّاً محليّاً ولا في `Backup:HealthAllowedIps`. `AllowAnonymous()` بقيَ مقصوداً لأنَّ فحصَ الحاويةِ لا يحملُ توكناً. **الباقي نشرٌ لا شيفرةٌ**: كانَ القرارُ يقعُ على عنوانٍ تكتبُهُ ترويسةٌ — `UseForwardedHeaders()` يسبقُ الحاجزَ و`KnownNetworks` تحملُ `172.16/12` و`192.168/16`، فمَن داخلَ شبكةِ دوكرَ يكتبُ `X-Forwarded-For: 127.0.0.1` فيُحسبَ طرفيّاً (البعيدُ لا يقدرُ: عنوانُ نقلِهِ غيرُ موثوقٍ فلا تُقرأُ ترويستُهُ). رُفِعَ الحاجزُ إلى رأسِ المسارِ قبلَ الترويساتِ المنقولةِ ([Startup.cs:587](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L587) و[:590](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L590)) في 2026-12-21، وحارسُ الترتيبِ والخرقِ `BackupHealthOrderGuardTests`؛ النشرُ لم يتمْ، فالترويسةُ ما زالتْ تفتحُ البابَ على الحيِّ. التفصيلُ والقياسُ في [docs/runbooks/security-incident.md §٨](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) والبندُ رقم 250 |
| م٨ | شهاداتُ TLS على بطاقاتِ الراديو | لم تُقسْ من هذهِ البيئةِ: لا وصولَ إلى أبراجِ الإنتاجِ، والقراءةُ الحيّةُ كانت عبرَ النفقِ على منفذٍ 80 في أجهزةٍ لم تُثبَتْ شهادتُها. والمرشِّحُ أن `Radio:AllowInsecureHttp` **true** افتراضياً ([Services/RadioControlService.cs:63](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/RadioControlService.cs#L63)) أي أنَّ البطاقةَ تُقبلُ بلا TLS؛ البابُ مُطفأٌ من أصلِهِ بـ`Radio:Control:Enabled=false`، لكنْ من يُشعّلُ التحكّمَ يقرأُ اعتماداتٍ على HTTP ما لم يفعِلِ TLS لكلِّ بطاقةٍ |
| — | `root@%` وكلماتُ مرورٍ موحّدةٌ على الخادومِ الحيِّ | رُصِدَت في قياسِ 2026-12-18 على الإنتاجِ (انظرْ REMAINING-RISKS.md)؛ **لم تُعَدِ القراءةُ اليومَ** لأنَّ التكليفَ يمنعُ الاتصالَ بالإنتاجِ في هذهِ الدورةِ |
| — | عدّادُ الحدودِ داخلَ العمليةِ | مذكورٌ في §٦؛ ليس ثغرةً مقفلةً ولا مُعلَنةً كنجاحٍ |
| — | تدفّقُ الإشعاراتِ اللحظيُّ حيّاً | لا مقيسَ: لا متصفّحَ اختبارٍ حيًّا ولا خادمَ إشارةٍ — المركزُ مُغلَقٌ بسلطاتٍ ومقاسٌ بـ3 بواباتِ عقدٍ |
| — | البابُ الثاني بلا شاشةٍ (4.5) | المنافذُ الستةُ عاملةٌ ومحروسةٌ، أمّا الواجهةُ فلا تعرفُ `twoFactorRequired`: لا شاشةَ رمزٍ بعدَ الدخولِ ولا بطاقةَ QR للتجهيزِ. النتيجةُ أنَّ التفعيلَ اليومَ بمنفذِ API فقط، فلا بابَ ثانٍ لموظفٍ لا يفتحُ Swagger. لا تُكتَبُ واجهةٌ وهميةٌ لئلا تُقرأَ كإنجازٍ |
| — | الحدُّ التصاعديُّ بلا شاشةٍ (4.6) | السلَّمُ يعملُ من الخادمِ ومنفذاً البابَينِ محروسانِ بـ14 بوابةً، لكنَّ الواجهةَ تقرأُ `message` وحدهُ من الرفضِ (`frontend/src/pages/Login.tsx:144`) و`AuthContext.tsx:98` يرمي حمولةَ `data` كلَّها: فلا عرضَ لسؤالٍ ولا خانةَ جوابٍ. والسقفُ في المستودعِ ٣، فنافذةٌ تنشرُ الخلفيّةَ وحدَها تُبقي موظفاً أخطأَ ثلاثَ مرّاتٍ بلا مخرجٍ حتى تسقطَ العدّةُ بنافذةِ الستّينَ دقيقةٍ (`AuthSecurityService.FailureWindow`). إمّا `LOGIN_GUARD_CAPTCHA_AT_FAILURES=0` في `.env` مع هذا النشرِ، وإمّا خطوةُ الواجهةِ في نفسِ النافذةِ — قرارُ المالكِ لا قرارُ الشيفرةِ، ولا تُكتَبُ واجهةٌ وهميةٌ |
| — | توكنٌ صدرَ قبلَ التفعيلِ لا يموتُ بتفعيلٍ | ختمُ الجلسةِ يبنيهِ [Services/JwtService.cs:64-76](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/JwtService.cs#L64) من الاسمِ والدورِ والحالةِ والمركزِ ونطاقِهِ — حالةُ البابِ الثاني ليستْ فيهِ، فتثبيتُ بابٍ أو نزعُهُ لا يُبطِلُ جلسةً سابقةً. إبطالُ الجلساتِ بيدِ `Users.Status` وحدَهُ، ومسارُ «اعزلْ ثمَّ أعدْ» موثّقٌ في دليلِ الحادثِ §١١ مع ثمنِهِ (يُوقِفُ الموظفَ عن العملِ كلِّهِ) |
| — | تدويرُ الأسرارِ على الخادومِ الحيِّ | `rotate-secrets.sh` محروسٌ بستِّ بواباتٍ، وتنفيذُهُ يغيّرُ كلماتِ مرورٍ حقيقيةً — لا يُجرى إلا بأمرٍ صريحٍ |

## ١٠) ما لم يُختبَرْ في الأمانِ

| البندُ | لِمَ بقيَ مفتوحاً |
|---|---|
| مسحُ ثغراتٍ آليٌّ (OWASP ZAP/Nuclei) | لا أداةَ مثبّتةٌ، وتشغيلُها على الإنتاجِ ممنوعٌ بلا إذنٍ |
| اختبارُ قوةِ كلماتِ المرورِ الحيّةِ | يتطلّبُ قراءةَ بياناتِ موظفينَ حقيقيينَ — ممنوعٌ في التكليفِ |
| شهادةُ TLS وسلسلةُ الثقةُ على النطاقِ العامِ | نشرٌ خارجُ نطاقِ هذهِ الدورةِ |
| 429 حيّاً خلفَ الحافةِ | القياسُ على وسيطِ التطبيقِ؛ الطبقةُ العازلةُ قد تُعيدُ الترتيبَ ولم تُفتّشْ |
| السلَّمُ والورقةُ حيّاً خلفَ الحافةِ | المقيسُ في `LoginCaptchaTests` على وسيطِ التطبيقِ مباشرةً: لم يُقسْ على الإنتاجِ أنَّ `nginx` لا يقطعُ 400 ولا أنَّ SVG يصلُ كما رُسمَ، ولا كلفةُ الآلةِ فعليّةً على سؤالٍ من رقمينِ — والحاجزُ المقيسُ وحدَهُ ما بعدَ الورقةِ: ٨ عثراتٍ/١٥ دقيقةً |
| SSRF / XXE /Deserialization | لا مسحُ رموزٍ مخصّصٌ لهنَّ؛ المقيسُ هو حقولُ الدخولِ والمساراتُ الماليّةُ والسجلُّ |
| صلاحياتُ نظامِ الملفاتِ داخلَ الحاويةِ | لا وصولَ إلى طابِقِ الإنتاجِ من هذهِ البيئةِ |
| تجهيزُ TOTP مع تطبيقِ جوالٍ حقيقيٍّ | الخوارزميةُ محروسةٌ بأشعارِ RFC 6238 الحرفيّةِ وبصحيفِ Base32، لكنَّ لا بطاقةَ صُدِّرَتْ في جوالٍ ولا انحرافَ ساعةٍ قِيسَ على الإنتاجِ — نافذةُ ± خطوةٍ واحدةٍ افتراضٌ هندسيٌّ لم يُختبَرْ ميدانيّاً بعدُ |

## ١١) قواعدُ من يضيفُ باباً أو حقلاً حسّاساً

1. بابٌ جديدٌ لا يحتاجُ إذناً؟ لا تفعِلْ شيئاً: `FallbackPolicy` تُغلقُهُ، ومن يفتَحُهُ فعلاً يكتبُ `[AllowAnonymous]` ويسمّ سببَهُ في السطرِ.
2. رمزُ صلاحيةٍ جديدٌ يُعلَنُ في الكتالوجِ أولاً، ثم يوضعُ على الحاجزِ — وإلّا سقطَ في `PermissionCodes_NamedAnywhere_AreDeclaredInTheCatalog`.
3. حقولُ المالِ تُقفلُ بنفسِ الرموزِ التي تسمّيها قائمةُ الواجهةِ، لا برمزٍ جديدٍ مخترعٍ.
4. حقلُ سرٍّ جديدٌ: لا يظهَرُ في قائمةٍ، ولا في السجلِّ، ولا في رسالةِ خطأٍ؛ يُختَبَرُ بـ«سطورُ التدقيقِ تحملُ الأطوالَ لا القيمَ» ويُضافُ إلى قائمةِ التنقيحِ.
5. مسارٌ عامٌّ جديدٌ له سقفٌ في `GeneralRules`، وإلّا ورِثَ 600/دقيقة.
6. كلُّ إصلاحٍ أمنيٍّ هنا جاءَ مع بوابةٍ تقيسُهُ؛ إصلاحٌ بلا قياسٍ يُترَكُ مفتوحاً في الوثيقةِ لا مُغلَقاً بالكلامِ.

## ١٢) بابُ الإعلامِ عن ثغرةٍ (#241 / 4.12)

الملفُ الخدميُّ [frontend/public/.well-known/security.txt](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/public/.well-known/security.txt) يُبنَى معِ الواجهةِ ويُخدَّمُ على `https://shamstc.tech/.well-known/security.txt` (RFC 9116، بدونِ ترويسةٍ ولا دخولٍ). قُيودُهُ محروسةٌ بـ`SecurityTxtGuardTests` (خمسةُ حواجزِ): `Contact:` موجودٌ و`mailto:` بصيغةِ بريدٍ صالحٍ (RFC 5322) وليسَ قالبَ مثالٍ، و`Canonical:` httpsٌ باسمِ مضيفٍ، و`Expires:` مستقبلٌ بأجلِ مراجعةٍ لا يقلُّ عن ثلاثينَ يوماً، وألّا يقعَ المسارُ خلفَ كتلةِ `proxy_pass` في nginx (وإلا ردَّتِ الخلفيةُ خطأَ واجهةِ برمجةٍ بدلَ البريدِ)، وألّا يُسقِطَهُ `frontend/.dockerignore` من سياقِ البناءِ.

**قناةُ الإبلاغِ حالياً بريدٌ خارجيٌّ**: `Contact:` هو `shamtech002@gmail.com` بقرارِ المالكِ (2026-12-21)، لأنَّ قياسَ 2026-12-20 لا يسجّلُ MX لـ`shamstc.tech` (SOA فقط) فلا صندوقَ `security@` يصلُ إليهِ أحدٌ بعدُ. الحارسُ لا يربطُ البريدَ بنطاقِ المنصّةِ ربطاً أبديّاً؛ الذي يربطُهُ هو شرطُ النشرِ في [DEPLOY-AR.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DEPLOY-AR.md): إن كانَ `Contact:` على `shamstc.tech` تُحقُّ MX ووجودُ الصندوقِ قبلَ بناءِ الواجهةِ، وإن كانَ خارجيّاً فلا حاجةَ. عندَ إنشاءِ التحويلِ يُبدَّلُ السطرُ هنا وفي الملفِ وفي §٦ و§١٠ من دليلِ الحادثِ.
الثمنُ المترتّبُ على عنوانٍ منشورٍ علناً في بريدٍ عامٍّ: **فلترةُ السبامِ و2FA إلزاميَّانِ على الصندوقِ**، والإبلاغُ قد يحتملُ أدلّةً لا تُترَكُ في صندوقٍ مفتاحُهُ ضعيفٌ. لا حقلَ `Encryption:` لأنَّ لا مفتاحَ عاماً منشوراً، ولا زعمَ بسياسةِ مكافآتٍ لأنَّ لا سياسةٍ مكتوبةٍ.

مسارُ الملفِ من المستودعِ إلى القرصِ مقيسٌ (2026-12-21): `npm run build` في الواجهةِ يُخرِجُ `dist/.well-known/security.txt` بحجمِ **397 بايتٍ** بلا سطرِ CR واحدٍ وينتهي بفاصلِ سطرٍ، فـ`try_files $uri` في [frontend/nginx.conf:127-129](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/frontend/nginx.conf#L127) يجدُهُ على القرصِ ويخدِمُهُ بـ`text/plain` من `mime.types` — لا حاجةَ إلى بابٍ خاصٍّ في nginx ولا إلى تعديلِ الصورةِ.

ما يُفعَلُ عندَ ورودِ بلاغٍ موثوقٍ: [docs/runbooks/security-incident.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) — الدليلُ يسبقُ أيَّ تدويرٍ، لأنَّ الأدلّةَ تسبقُ الإصلاحَ.
