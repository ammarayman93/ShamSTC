# البنية (البند ٤)

وصفٌ لما هو كائنٌ، لا لما ينبغي أن يكونَ، بمسارِ ملفٍ أو رقمِ سطرٍ لكلِّ دعوى. الجردُ مقروءٌ من القرصِ بتاريخِ 2026-12-18: 69 متحكِّماً في `Controllers/`، 101 خدمةً في `Services/`، 56 نموذجاً في `Models/`، 81 صفحةً في `frontend/src/pages/`.

## ١) الوحداتُ ومسؤولياتُها

| الوحدةُ | الملفاتُ المرجعيةُ | ما تملكُهُ | ما لا تملكُهُ |
|---|---|---|---|
| الهويةُ والصلاحياتُ | `Controllers/AuthController.cs`، `Services/JwtService.cs`، `Services/UserService.cs`، `Services/PermissionService.cs`، `PermissionSeed.cs`، `Helpers/HasPermissionAttribute.cs` | إصدارُ JWT، كتالوجُ الصلاحياتِ، منحُ الأدوارِ، إبطالُ الجلسةِ عندَ تخفيضِ الدورِ أو حذفِ الحسابِ | قرارُ «مَن يرى ماذا» داخلَ الواجهةِ: القائمةُ تُخفى في `frontend/src/components/Layout.tsx` لكنَّ الحكمَ النهائيَّ على المرشِّحِ الخلفيِّ لا على الزرِّ |
| العملاءُ والاشتراكاتُ | `Controllers/ClientsController.cs`، `Services/ClientService.cs`، `Services/ExpirationService.cs`، `Services/SpeedBoostService.cs` | دورةُ الاشتراكِ، التجديدُ والتراجعُ عنهُ، الحصةُ والقطعُ | الماليةُ: لا تكتبُ قيوداً نقديةً مباشرةً |
| المالُ والفواتيرُ | `Controllers/FinancialController.cs`، `CashFlowController.cs`، `ExpensesController.cs`، `DashboardController.cs`، `Services/*Invoice*`، `Services/CustodyService.cs` | الفاتورةُ، الدفعُ، القيدُ النقديُّ، الصناديقُ والعهدةُ، التقاريرُ | الذرّيةُ العابرةُ للأنظمةِ: عملياتُ الشبكةِ الخارجيةِ لا تُدارى داخلَ المعاملاتِ الماليةِ |
| الراديوُ والأبراجُ | `Controllers/RadiosController.cs`، `Services/Radio*.cs`، `Services/TowerTelemetryWorker.cs`، `Services/IRadioDriver.cs` | جردُ العلبِ، القياساتُ، التنبيهاتُ، مصفوفةُ القدراتِ، التوجيهُ عبرَ مشغِّلي airOS/RouterOS | الكتابةُ للأجهزةِ: خلفَ بوابةِ `Radio:Control:Enabled` (افتراضياً `false`، [RadioControlService.cs:62](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/RadioControlService.cs#L62)) |
| RADIUSُ | `Services/Radius*.cs`، `Services/RadacctMaintenanceService.cs`، `radius/`، `Data/RadiusDbContext.cs` | التسجيلُ المحاسبيُّ، الاستعلاماتُ المتزامنةُ، إغلاقُ الجلساتِ الشبحيةِ، سياسةُ أسماءِ المستخدمين | قاعدةُ `radcheck/radacct` تُقرأُ بسياقٍ منفصلٍ عن سياقِ التطبيقِ |
| النسخُ والاستعادةُ | `Services/BackupService.cs`، `EncryptedBackupService.cs`، `BackupCrypto.cs`، `BackupHealthCheck.cs`، `BackupMaintenanceService.cs` | لقطةُ القاعدةِ، التشفيرُ، الاحتفاظُ، الرفعُ إلى الوجهةِ الخارجيةِ، صحَّةُ النسخِ، حارسُ الاستعادةِ | الوصولُ لمفاتيحِ الإنتاجِ: لا تُشغَّلُ دورةُ التكليفِ على نسخةٍ حقيقيةٍ |
| الموظفونَ والحضورُ | `Controllers/StaffController.cs`، `Services/Hr*.cs`، `Services/HrFridayGrantWorker.cs`، `hr-zk-puller/` | البصمةُ، الحضورُ، جمعةُ الموظفينَ المدفوعةُ، الرواتبُ | تغييرُ قواعدِ الاحتسابِ: محميةٌ بملفٍّ محظورِ التعديلِ (`HrFridayGrantTests.cs`) |
| الإشعاراتُ | `Hubs/NotificationHub.cs`، `Services/Notification*.cs`، `Startup.cs:394` | حارسُ توكنِ الحزمةِ، بثُّ الأحداثِ، مسارٌ واحدٌ `NotificationHub.HubPath` | عميلٌ فوريٌّ في الواجهةِ: لا يوجدُ `@microsoft/signalr`، فالواجهةُ تستطلعُ دورياً |
| التحليلاتُ | `analytics-service/`، `Services/UsageRollupService.cs` | تلخيصُ `radacct`، مقاييسُ IQR، تصديرُ Excel | التشغيلُ التلقائيُّ: `Analytics:RollupsEnabled` افتراضياً `false` ([UsageRollupService.cs:26](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/UsageRollupService.cs#L26)) |
| العزلُ بينَ الشركاتِ | حقولُ `TenantId`/المركزِ في النماذجِ، `Services/BranchScopeService.cs` | حصرُ رؤيةِ المركزِ للموظفِ غيرِ المديرِ | عزلٌ حقيقيٌّ متعددُ المستأجرينِ: لا مخططَ ولا اختبارَيِ شركتَينِ مستقلَّتَينِ بعدُ — البندُ ٥ ما زالَ مفتوحاً، ولا يُعتدُّ بوجودِ العمودِ دليلاً على العزلِ |

## ٢) خطُّ الطلبِ (Pipeline) كما هو مسجَّلٌ

[Startup.cs:569-624](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L569) بالترتيبِ:

1. `UseForwardedHeaders` — خلفَ وكيلٍ عكسيٍّ (Caddy/nginx).
2. `ExceptionMiddleware` (`Middleware/ExceptionMiddleware.cs`) — توحيدُ ردِّ الخطإِ ومنعُ تسرُّبِ الاستثناءِ.
3. `UseCors("AllowFrontend")`.
4. `ThrottleAuditMiddleware` — خنقُ المحاولاتِ وتسجيلُها.
5. `UseAuthentication` (JWT) ثمَ `UseAuthorization`.
6. `SecurityAuditMiddleware` — سجلُّ الأفعالِ الحسّاسَةِ (`Middleware/AuditSuppressor.cs` يستثني مساراتٍ معلومةً).
7. النقاطُ: المتحكِّماتُ + `/health/backup` (بلا مصادقةٍ اليومَ — قرارُ المالكِ مفتوحٌ) + `MapHub<NotificationHub>(NotificationHub.HubPath)`.

استخراجُ توكنِ الحزمةِ محصورٌ بمسارِ الحزمةِ نفسِهِ في [Startup.cs:394](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Startup.cs#L394) (`path.StartsWithSegments(NotificationHub.HubPath)`): لا يُقبَلُ توكنُ الاستعلامِ على أيِّ مسارٍ آخرَ، وهو صلحُ إ١.

## ٣) البياناتُ والمفاتيحُ

- سياقانِ: `Data/AppDbContext.cs` (نظامُ اللوحةِ) و`Data/RadiusDbContext.cs` (FreeRADIUS). قاعدةُ التطبيقِ لا تكتبُ في جداولِ الراديوِ عبرَ سياقِ اللوحةِ.
- `Data/EncryptedSecretConverter.cs` يشفِّرُ أسرارَ الأعمدةِ بمفتاحِ التطبيقِ؛ `SecretRotationGuardTests.cs` و`AuditRedactionReachTests.cs` تحرسانِ ألا يخرجَ سرٌّ في سجلٍّ أو ردٍّ.
- `Data/DatabaseUpgrader.cs` ينفذُ الترقيةَ عندَ الإقلاعِ (إنشاءٌ + ترقيةٌ + بذرٌ + تنظيفُ بياناتٍ) ويتابعُ الإقلاعَ رغمَ الفشلِ: هذا م٣ ما زالَ كما هو، لا ترقيةَ تشغيليةَ ذرّيةَ ولا خطةَ تراجعٍ موثَّقةٍ.
- مفاتيحُ حمايةِ البياناتِ في مجلدٍ معزولٍ (`dataprotection_keys`)؛ لا تُنشَرُ ولا تُقرَأُ في هذه الدورةِ.

## ٤) العُمالُ الخلفيونُ وبواباتُهم

| العاملُ | البوابةُ | الافتراضيُّ |
|---|---|---|
| `ExpirationService` | `Scheduling:Enabled` | يُقرأُ من الإعداداتِ |
| `BackupMaintenanceService` | `Backup:Encryption:Enabled` + `Backup:Offsite:Enabled` | التشفيرُ/الخارجيُّ قرارُ نشرٍ |
| `TowerTelemetryWorker` | `Telemetry:Enabled` | يُطفَأُ من الإعداداتِ |
| `RadioTelemetryWorker` | `Radio:Telemetry:Enabled` ([RadioTelemetryWorker.cs:44](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/RadioTelemetryWorker.cs#L44)) | `false` |
| `RadioControlService` (كتابةٌ للأجهزةِ) | `Radio:Control:Enabled` | `false` — لا أوامرَ كتابةٍ/إعادةِ تشغيلٍ/تحديثِ نظامٍ تشغيلٍ في هذا التكليفِ |
| `MikroTikDiscoveryWorker` | `MikroTikDiscovery:Enabled` | `false` |
| `UsageRollupService` | `Analytics:RollupsEnabled` | `false` |
| `QuotaGuardService` | `Quota:EnforceEnabled` ([QuotaGuardService.cs:45](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/QuotaGuardService.cs#L45)) | `false` — لأنَّهُ يقطعُ مشتركاً حيّاً |
| `RadacctMaintenanceService` | `RadacctMaintenance:IndexesEnabled` (true) و`PartitioningEnabled` (false) | الفهرسةُ تعملُ، والتقسيمُ قرارُ نشرٍ |
| `HrFridayGrantWorker` | بلا بوابةٍ | يعملُ دائماً، idempotent لكلِّ يومٍ له سجلٌّ أو بصمةٌ؛ لا مفتاحَ إيقافٍ لهُ — مسجَّلٌ في `REMAINING-RISKS.md` |
| `BillingAutomationJob` | `Billing:Enabled` ([BillingAutomationJob.cs:19](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/Services/BillingAutomationJob.cs#L19)) | `true` — العاملُ الوحيدُ في القائمةِ الذي يعملُ افتراضياً بلا تدخُّلٍ |

## ٥) الواجهةُ الأماميةُ

React + TypeScript + MUI، `frontend/src/pages/*` (81 صفحةً)، `apiClient` موحَّدٌ، اختباراتُ Vitest + Testing Library عبرَ `npm run test`. لا عميلَ SignalR: الإشعاراتُ استطلاعٌ دوريٌّ، لذلكَ لا تُثبَتُ الحيويةُ الفوريّةُ من الواجهةِ الحاليةِ.

## ٦) النشرُ

`docker-compose.yml` (13 خدمةً، 11 مجلداً معزولاً) + تتبعتانِ (`docker-compose.l2tp.yml`، `docker-compose.lan-radius.yml`)، وستةُ `Dockerfile`s. الراديوُ يعملُ بـ`network_mode: host` بلا NAT لحزمِ RADIUSِ (لا `ports:` ولا `networks:` معها). لا نشرَ ولا تشغيلَ حاوياتِ في دورةِ التكليفِ هذهِ.
