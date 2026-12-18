# ShamSTC

نظامُ إدارةٍ لمزوّدِ خدمةِ إنترنت: اشتراكاتٌ وفوترةٌ وصناديقُ ومحاسبةٌ، ومخزونٌ، ومواردُ بشريةٌ، وأسلاكٌ لاسلكيةٌ وأبراجٌ، ومزامنةٌ مع FreeRADIUS وأجهزةِ MikroTik، بواجهةٍ عربيةٍ RTL.

التوسيعُ الأفقيُّ في هذا النظامِ **بالفرعِ/المركزِ لا بالمستأجرِ**: القراءةُ الآليّةُ في هذه الدورةِ أعطَت صفرَ `HasQueryFilter` في المشروعِ كلِّهِ، وصفراً لكياناتِ شركةٍ/مستأجرٍ في `Data/AppDbContext.cs`، بينما أحدَ عشرَ ملفَّ نموذجٍ يحملُ `BranchId`. فجملةُ «متعدّدُ المستأجرينَ» كانتْ وصفاً لطموحِ التسويقِ لا للمخططِ، وصُحِّحَتْ لأنّهُ لا يجوزُ أن يقرأَ أحدُها فيُصدّقَ أنَّ شركةً لا ترى أخرى. الإثباتُ الموجودُ على المحورِ الحقيقيِّ في `BranchIsolationTests` (٨/٨)، والفارقُ بينَ المحورينِ موثّقٌ في [engineering-delivery/PRODUCTION-READINESS.md §٢](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/PRODUCTION-READINESS.md).

## المكدّسُ

| الطبقةُ | الأداةُ | الإصدارُ المقيسُ على هذه البيئةِ |
|---|---|---|
| الخلفيّةُ | ASP.NET Core / .NET | SDK 8.0.423 |
| الواجهةُ | React + TypeScript + Vite | Node v24.14.1، npm 11.11.0 |
| القاعدةُ | MySQL | 8.0.45 (خادمُ الاختبارِ المعزولُ) |
| المصادقةُ | JWT + BCrypt، مع إبطالٍ للجلساتِ القديمةِ | — |
| التكاملُ | FreeRADIUS، MikroTik API، علبُ راديو (airOS/RouterOS/Mimosa) | — |
| التشغيلُ | Docker Compose + Caddy/nginx + WireGuard | ملفاتُ `docker-compose*.yml` و`infra/` |

## التشغيلُ محليّاً

الخلفيّةُ مشروعٌ واحدٌ في الجذرِ (`ISPSystem.csproj`)، والواجهةُ في `frontend/`:

```bash
dotnet build -c Release
dotnet run -c Release            # يستقرأُ ConnectionStrings__DefaultConnection
cd frontend && npm ci && npm run dev
```

لا قيمةَ سرٍّ في المستودعِ: `appsettings.json` يبقي `DefaultConnection` فارغاً، والأسرارُ تُشرَبُ من متغيّراتِ البيئةِ بأسمائِها فقط — `ConnectionStrings__DefaultConnection`، `ConnectionStrings__RadiusConnection`، `RadiusServer__Secret`، `Jwt__Key`، `MikroTik__User`، `MikroTik__Pass`. خطواتُ التجهيزِ الكاملةِ (Docker، قاعدةٌ، RADIUS، HTTPS، جدرانٌ، نسخٌ احتياطيّةٌ) في [DEPLOY-AR.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DEPLOY-AR.md)، وقائمةُ التحقّقِ القصيرةُ في [DEPLOYMENT_CHECKLIST.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DEPLOYMENT_CHECKLIST.md).

## الاختباراتُ

نقطةُ دخولٍ واحدةٌ لا أكثر: `bash qa/run-tests.sh <target>` — التوضيحُ في [TESTING.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/TESTING.md). طبقةُ الكتابةِ كلُّها تعملُ على خادمِ MySQL معزولٍ داخلَ الحلقةِ الراجعةِ بقواعدَ رميّةٍ، ولا تلمسُ قاعدةَ تطويرٍ ولا إنتاجٍ.

## الخرائطُ والوثائقُ

| إن أردتَ | اقرأْ |
|---|---|
| بنيةُ الوحداتِ والحدودِ ومسارُ القرارِ | [engineering-delivery/ARCHITECTURE.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/ARCHITECTURE.md) |
| ما نُفِّذَ وقِيسَ في آخرِ دورةٍ هندسيّةٍ، ببصماتِ الملفاتِ وسجلاتِ التشغيلِ | [engineering-delivery/FINAL-REPORT.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/FINAL-REPORT.md) |
| البواباتُ الستَّ عشرةُ وحالةُ الجاهزيّةِ للنشرِ | [engineering-delivery/PRODUCTION-READINESS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/PRODUCTION-READINESS.md) |
| كتابةٌ من الشاشةِ إلى الصفِّ مُثبتةٌ في متصفحٍ حقيقيٍّ، وحدودُ تلكَ الإثباتِ | [engineering-delivery/E2E-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/E2E-RESULTS.md) §٩ |
| المخاطرُ المعروفةُ غيرُ المُغلَقةُ وقراراتُ المالكِ المعلَّقةُ | [engineering-delivery/REMAINING-RISKS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/REMAINING-RISKS.md) |
| سجلُّ التغييراتِ المُصدَرةِ | [CHANGELOG.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/CHANGELOG.md) |
| المخططُ والترقيةُ وقواعدُ الاختبارِ المعزولةُ | [DATABASE.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DATABASE.md) |
| عقدُ نقاطِ النهايةِ والحواجزُ عليها | [API.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/API.md) |
| حواجزُ الأمانِ بما قيسَ منها وبما لم يُقَسْ | [SECURITY.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/SECURITY.md) |
| التشغيلُ: الأعلامُ والعمّالُ والصحيّةُ والتعافي | [OPERATIONS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/OPERATIONS.md) |
| ربطُ L2TP وأجهزتُهُ | [README-L2TP.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/README-L2TP.md)، [MULTI_MIKROTIK_L2TP.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/MULTI_MIKROTIK_L2TP.md) |

## حارِسَانِ يُستَأنَسُ بهما قبلَ تعديلِ أيِّ شيءٍ

`qa/run-tests.sh` لا يمرُّ على قاعدةٍ حيّةٍ، و`IsolatedMySqlGuard` يرفضُ المضيفَ خارجَ `127.0.0.1`/`localhost`/`::1` واسمَ قاعدةٍ من أحدَ عشرَ اسماً محجوزاً ولا يقبلُ إلا بادئةَ `shamstc_`. وثانيهُما حارسُ البصمةِ: الملفاتُ المحميّةُ تُقاسُ بـ`sha256` أمامَ خطِّ الأساسِ، فأيُّ تعديلٍ فيها يظهرُ رقماً لا ملاحظةً.
