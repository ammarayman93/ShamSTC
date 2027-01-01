using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.Helpers;
using Microsoft.IdentityModel.Tokens;
using ISPSystem.Repositories;
using ISPSystem.Middleware;
using ISPSystem.Hubs;
using ISPSystem.Models;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging;

namespace ISPSystem
{
    public class Startup
    {
        /// <summary>
        /// تحذيرات تُجمع هنا وتُطبع في Configure: المِضيف يُنشئ Startup قبل أن تُبنى حاوية
        /// الخدمات الخاصة به، فـ ILoggerFactory لا تُطلب في البنّاء (تجربتها تُفشل الإقلاع).
        /// </summary>
        private readonly List<string> _startupWarnings = new List<string>();

        public Startup(IConfiguration configuration, IWebHostEnvironment env)
        {
            Configuration = configuration;
            Env = env;
        }

        public IConfiguration Configuration { get; }

        /// <summary>تفرّق بين بيئة التطوير والإنتاج في تحذيرات الإعداد الصامتة.</summary>
        private readonly IWebHostEnvironment Env;

        public void ConfigureServices(IServiceCollection services)
        {
            // كثير من الـ controllers يعيد كيانات EF مباشرة، ومعها مراجع الذهاب-الإياب
            // (subscription.client.subscriptions...) فيصل عمق التداخل إلى حد .NET
            // (32 مستوى) فتتضخّم الاستجابة إلى ميغابايتات أو يرفض المُسلسِل الدورة
            // ويقطع الاتصال. تجاهل المرجع الراجع يحصر الحجم ويبقي الحقل الأمامي كما هو.
            services.AddControllers()
                .AddJsonOptions(options =>
                    options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles)
                // التحقق بالـ attributes (Required/MaxLength/Range) كان يقطع الطلب قبل الـ controller
                // ويعيد ValidationProblemDetails بلا حقل message، فتكتفي الواجهة برسالتها العامة
                // بدل العربية المكتوبة في الـ DTO نفسه («اسم الموظف مطلوب»).
                .ConfigureApiBehaviorOptions(options =>
                {
                    options.InvalidModelStateResponseFactory = ctx =>
                    {
                        var first = ctx.ModelState
                            .Where(kv => kv.Value != null)
                            .SelectMany(kv => kv.Value.Errors)
                            .Select(e => e.ErrorMessage)
                            .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))
                            ?? "بيانات الطلب غير صالحة";
                        return new BadRequestObjectResult(ApiResponse<string>.Fail(first));
                    };
                });

            // ========================================
            // Data Protection — حلقة مفاتيح دائمة لتشفير أسرار الأجهزة في قاعدة البيانات.
            // المجلد محفوظ في volume (dataprotection_keys) فلا تضيع المفاتيح بإعادة بناء الحاوية.
            // ========================================
            // حلقة المفاتيح + حمايتها الاختيارية بشهادة X509 (انظر Services/DataProtectionSetup.cs)
            // القائمةُ تُنطَقُ في Configure عبرَ ILoggerFactory: تحذيرُ المفاتيحِ لا يُمحى في stdout.
            services.AddPersistentKeyRing(Configuration, _startupWarnings);
            services.AddSingleton<SecretProtector>();

            // ========================================
            // ✅ إعدادات MySQL - متوافقة مع Docker
            // ========================================
            var connectionString = GetConnectionString();

            if (string.IsNullOrEmpty(connectionString))
            {
                throw new Exception("Connection string is empty. Please check your configuration.");
            }

            try
            {
                // AutoDetect يفتح اتصالاً فعلياً: قاعدة ميتة أو بطيئة كانت ترمي من داخل
                // ConfigureServices أي قبل try في Program.cs، فتموت العملية بلا أي نقطة تُقرأ.
                // هنا نثبّت على 8.0 ونبقي الإقلاع، والفشل يُعلَن في GET /api/schema/status.
                ServerVersion serverVersion;
                try
                {
                    serverVersion = ServerVersion.AutoDetect(connectionString);
                }
                catch (Exception detectEx)
                {
                    serverVersion = ServerVersion.Parse("8.0.0");
                    DatabaseUpgrader.RecordStartupFailure(detectEx);
                    Console.WriteLine($"⚠️ تعذّر اكتشاف إصدار MySQL ({detectEx.GetType().Name}) — تثبيت 8.0.0 والمتابعة");
                }

                services.AddDbContext<AppDbContext>(options =>
                    options.UseMySql(connectionString, serverVersion));

                // بدون طباعة نص الاتصال: كان يطبع كلمة المرور في اللوجات
                var safeServer = new MySqlConnectionStringBuilder(connectionString).Server;
                Console.WriteLine($"✅ MySQL configured (server={safeServer})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ MySQL Connection Failed: {ex.Message}");
                throw;
            }

            // ========================================
            // ✅ تسجيل جميع الخدمات
            // ========================================

            // Hosted Services
            services.AddHostedService<ExpirationService>();
            services.AddHostedService<BackupMaintenanceService>();
            services.AddHostedService<TowerTelemetryWorker>();
            // اكتشافُ أجهزة المايكروتيك الجديدة: مُطفأٌ افتراضاً، فكل دورةٍ تسأل
            // كلَّ راوترٍ عن جيرانه — سلوكُ شبكةٍ يُدار صراحةً لا ضريبةٌ صامتة.
            services.AddHostedService<MikroTikDiscoveryWorker>();
            services.AddHostedService<BillingAutomationJob>();
services.AddHostedService<RadacctMaintenanceService>();
// التلخيص التحليلي: يعمل فقط حين يُفعَّل صراحةً — أولُ بناءٍ يمسح نافذةً كاملة من الساعات.
// مسجَّلٌ singleton ثم مضيفاً من نفس النسخة: /api/analytics/rebuild يستدعي العامل نفسه،
// وإلا كان للوحة نسخةٌ ثانيةُ الحالةٍ عن الحلقة الخلفية.
services.AddSingleton<UsageRollupService>();
services.AddHostedService(sp => sp.GetRequiredService<UsageRollupService>());
// رقيبُ الحِصص: مُطفأٌ افتراضياً لأنَّهُ يقطعُ مشتركاً حيّاً لا يُلخِّصُ أرقاماً.
services.AddHostedService<QuotaGuardService>();
// جمعاتُ الراحةِ الأسبوعية: «حاضر» لكلِّ موظفٍ نشطٍ من تاريخِ تعيينه، يتخطّى
// كلَّ يومٍ له سجلٌ أو بصمة — فإعادةُ تشغيلِ الحاويةِ لا تُضاعفُ شيئاً.
services.AddHostedService<HrFridayGrantWorker>();
            // جامعُ قياساتِ الراديو: مُطفأٌ افتراضياً — كلُّ دورةٍ تسألُ علباً على الهواء،
            // فقرارُ تشغيلِهِ من البيئةِ لا من ضربةِ نشر.
            services.AddHostedService<RadioTelemetryWorker>();
            // صندوقُ الرسائلِ الخارجة: إعادةُ محاولةٍ بسقفٍ وسَلَّمِ انتظارٍ، ثمَّ إغلاقُ ما
            // انقضتْ صلاحيتُهُ — فلا يبقى معلَّقاً شهوراً كما فعلَ 99 سطراً من عصرِ الرابطِ.
            services.AddHostedService<OutboxRetryWorker>();
            // مُصالحةُ اللوحةِ مع RADIUS: كاتبُ الشبكةِ الواحدُ يُحذِّرُ حين يفشلُ سطرٌ ولا أحدَ
            // يعودُ خلفَ التحذيرِ، فالحلقةُ هي ما يُغلقُ تلكَ الدائرةَ. مُطفأةٌ افتراضياً
            // (Radius:Reconcile:Enabled) ويدُ الإصلاحِ مطفأةٌ وحدَها (AutoRepair) — أولُ جردٍ يُقرَأُ.
            services.AddHostedService<RadiusReconcileWorker>();
            // جالِبُ الجلساتِ البائتةِ: مُطفأٌ باباً ويداً (Radius:StaleSessions:Enabled /
            // :AutoClose). السبب أنَّ ما خلفَ البابِ سطرُ محاسبةٍ يُغلَقُ وحياةُ مشتركٍ على
            // الشاشةِ: أولُ دورةٍ جردٌ يُقرَأُ من /api/radius/stale-sessions، والإغلاقُ
            // لا يقعُ إلا على سطرٍ أثبتتِ العلبةُ نفسُها أنَّ صاحبَهُ ليسَ عندها.
            services.AddHostedService<StaleSessionWorker>();

            // Singleton Services
            services.AddSingleton<JwtService>();
            services.AddSingleton<PdfService>();
            // singleton لا scoped: يقرؤه عاملُ الفواتير واللوحة في كل طلب، ففتحه نطاقاً
            // جديداً لكل سطرٍ منه رحلةَ DbContext زائدة. هو نفسه يجلب نطاقه عند الحاجة.
            services.AddSingleton<SystemSettingService>();
            services.AddScoped<MikroTikService>();
            services.AddSingleton<PasswordService>();

            // Scoped Services
            services.AddScoped<UserService>();
            services.AddScoped<RadiusService>();
            // مُصالحةُ RADIUS نطاقاً: تقرأُ DbContext مرةً في الدورةِ، والعاملُ الخلفيُّ
            // يفتحُ نطاقَهُ بنفسِهِ كما يفعلُ رقيبُ الحِصصِ.
            services.AddScoped<RadiusReconcileService>();
            // مُثبِتُ الحضورِ على العلبةِ: طبقةُ سؤالٍ واحدةٌ (PPP/HotSpot + ARP) يستعملُها
            // الجردُ اليدويُّ والحلقةُ الخلفيةُ معاً، فلا يُغلَقُ سطرٌ برأيِ شاشةٍ ولا برأيٍ
            // ثانٍ مختلفٍ عن رأيِ اللوحةِ.
            services.AddScoped<INasPresenceProbe, MikroTikNasPresenceProbe>();
            services.AddScoped<StaleSessionService>();
            services.AddScoped<RadiusClientService>();
            services.AddScoped<AuditService>();
            services.AddScoped<InvoiceService>();
            services.AddScoped<ReceivablesService>();
            services.AddScoped<SaleService>();
            services.AddScoped<PaymentService>();
            services.AddScoped<SubscriptionService>();
            // كاتبُ الشبكةِ الواحدُ لدورةِ الاشتراكِ: التفعيلُ والتحصيلُ والسدادُ كلُّهم
            // من هذهِ الدالةِ، فلا يمدّدَ مسارٌ التاريخَ في القاعدةِ ويتركْ بطاقةَ RADIUS موصدةً.
            services.AddScoped<SubscriptionProvisioningService>();
            // التراجعُ عن تجديدٍ بالخطأِ لا يمشي على التخمينِ بل على لقطةِ التجديدِ
            // نفسِها: الفاتورةُ والحركةُ والتاريخُ السابقُ كلُّها معرّفاتٌ في تلكَ اللقطةِ.
            services.AddScoped<SubscriptionRenewalService>();
            services.AddScoped<NotificationService>();
            services.AddScoped<ITicketService,TicketService>();
            services.AddScoped<ProductService>();
            services.AddScoped<PurchaseService>();
            services.AddScoped<MikroTikDeviceService>();
            // القوالبُ والاكتشافُ فوق طبقة الأجهزة نفسها: البطاقةُ تُنشأ بمسارها
            // الواحد فيُزامَن جدول nas، لا بنسخةٍ ثانيةٍ من منطق الحفظ.
            services.AddScoped<MikroTikProvisionService>();
            services.AddScoped<MikroTikDiscoveryService>();
            services.AddScoped<AccountService>();
            services.AddScoped<AccountingService>();
            services.AddScoped<LedgerImportService>();
            services.AddScoped<SubscriberImportService>();
            services.AddScoped<CashBoxService>();
            services.AddScoped<SettlementService>();
            services.AddScoped<StockService>();
            services.AddScoped<PermissionService>();
            // حارسُ الجلسةِ يُطلَبُ داخلَ قناةِ التحقّقِ منَ التوكن، فحياتُهُ حياةُ الطلبِ
            // لأنّهُ يسألُ قاعدةَ بياناتِ هذا الطلبِ عن بطاقةِ الموظفِ الحيّة.
            services.AddScoped<StaffSessionAuthority>();
            services.AddScoped<MaterialService>();
            services.AddScoped<PosImportService>();
            services.AddScoped<ExpenseService>();
            services.AddScoped<PurchaseInvoiceService>();
            services.AddScoped<SalesInvoiceService>();
            services.AddScoped<StockCountService>();
            // لوحةُ المطابقةِ: تقرأُ السجلَّ والرفَّ والورقةَ وتُظهرُ الفروقةَ سطرًا سطرًا،
            // ولا تُغلِقُ شيئاً من نفسِها — الإغلاقُ حركةٌ تكتبُها يدٌ تسمّي ورقَتَها.
            services.AddScoped<StockSettlementService>();
            // شاهدُ التكلفةِ: كلُّ مسارٍ يكتبُ ثمنَ البطاقةِ يمرّ بهِ، فلا يُسمَّى رقمٌ
            // «مؤكداً» إلاَّ بمَن كتبَهُ وبمستندِهِ. حياتُهُ حياةُ الطلبِ لأنَّهُ يكتبُ في
            // نفسِ سياقِ البطاقةِ التي عُدِّلتْ ولا يسبقُ حفظَها.
            services.AddScoped<CostProvenanceService>();
            // قارئُ هامشِ البضاعةِ: لا يكتبُ شيئاً، يقرَأُ لقطاتِ السطورِ ويقينَها المُجمَّدَ
            // ويفصلُ المؤكَّدَ من المعلَّقِ — فربحٌ لا يُدرَكُ من أيِّ يدٍ جاءَ رقمُهُ ليس
            // قراراً يُوقَّعُ عليهِ، بل قراءةٌ تُعرَضُ بحالِها.
            services.AddScoped<GoodsMarginService>();
            // نطاق المراكز: تُحلّ مرةً واحدة لكل طلب وتُخبَّأ، فتقرأها الخدمات والكنترولرات معاً.
            services.AddScoped<BranchScopeService>();
            // محورُ الفاعلِ: عقدٌ واحدٌ للفواتيرِ والاشتراكاتِ والدفعاتِ، يُبنى على نطاقِ
            // المراكزِ وصلاحياتِ الكتالوجِ — لا يُستنسخُ في كلِّ خدمةٍ لئلا تتباينَ
            // القائمةُ والسطرُ بمعرّفٍ مباشرٍ (الفجوةُ الشهيرةُ التي تُغلقُ باباً وتفتحُ آخرَ).
            services.AddScoped<ActorScopeService>();
            services.AddScoped<DeviceControlService>();
            services.AddSingleton<RadiusCoaService>();
            // قاطع الدائرة حالةٌ مشتركة بين الطلبات: راوترٌ ميت يُستثنى مرة، لا يُعاد
            // طرق بابه في كل طلب من كل مستخدم.
            services.AddSingleton<RouterCircuitBreaker>();
            services.AddSingleton<RadiusNasRegistry>();
            services.Configure<TelemetryOptions>(Configuration.GetSection("Telemetry"));
            services.Configure<MikroTikDiscoveryOptions>(Configuration.GetSection("MikroTikDiscovery"));
            services.Configure<BillingOptions>(Configuration.GetSection("Billing"));
services.Configure<RadacctMaintenanceOptions>(Configuration.GetSection("Radacct"));
            services.Configure<AnalyticsOptions>(Configuration.GetSection("Analytics"));
            services.Configure<RadioTelemetryOptions>(Configuration.GetSection("Radio:Telemetry"));
            services.PostConfigure<RadioTelemetryOptions>(options =>
                options.BindTargets(Configuration.GetSection("Radio:Telemetry")));
            // جسرُ خدمة التحليلات المصاحبة (Python): معطّلٌ حتى يقول المشغّلُ غير ذلك،
            // والتوكنُ من البيئة لا من هذا الملف — سرٌّ في git يساوي سرّاً منشوراً.
            services.Configure<AnalyticsServiceOptions>(Configuration.GetSection("Analytics:Service"));
            services.AddHttpClient<AnalyticsServiceClient>((sp, http) =>
            {
                var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AnalyticsServiceOptions>>().Value;
                http.Timeout = TimeSpan.FromSeconds(o.TimeoutSeconds < 1 ? 15 : o.TimeoutSeconds);
            });
            // ورقةُ Excel تُبنى من ردِّ الجسرِ نفسِهِ: حالةٌ بلا حالةٍ في ذاكرتِها،
            // فتسجيلُها singleton لا scoped — لا شيءَ فيها يُنسَبُ إلى مستخدمٍ واحد.
            services.AddSingleton<AnalyticsExcelService>();
            services.AddScoped<IpamService>();
            services.AddScoped<RadiusSessionService>();
            services.AddScoped<SpeedBoostService>();
            services.AddScoped<ResellerService>();
            services.AddScoped<NetworkInventoryService>();
            // قراءةُ التجهيزاتِ من الراوترِ تُبرِجُهُ، فتحتاجُ البطاقةَ والمُجمِّعَ معاً
            // في طلبٍ واحد — لا عاملةٌ في الخلفيةِ تُابرِجُ بعدَ أن يغلقَ المشغّلُ الصفحة.
            services.AddScoped<TowerAdoptionService>();
            services.AddScoped<NetworkTrafficService>();
            services.AddScoped<TowerReportService>();
            services.AddScoped<PtpLinkService>();
            // مشغّلات الراديو: كائنٌ لكل ماركة، بلا حالةٍ تُذكر غير مهلةٍ واحدة تُقرأ
            // مرةً من الإعدادات. قالبُ الأوامر آخرُ القائمة لأنه يقبل كل ماركة، فيكون
            // ملجأً لمن لا مشغّل له لا بديلاً عمن له مشغّل.
            services.AddSingleton<IRadioDriver[]>(sp =>
            {
                var timeout = TimeSpan.FromSeconds(
                    Math.Clamp(sp.GetRequiredService<IConfiguration>().GetValue<int?>("Radio:TimeoutSeconds") ?? 12, 2, 120));
                return new IRadioDriver[]
                {
                    new RadioRouterOsDriver(timeout),
                    new RadioAirOsDriver(timeout),
                    new RadioMimosaDriver(timeout),
                    new RadioTemplateDriver(timeout)
                };
            });
            services.AddScoped<RadioControlService>();
            // تاريخُ القياساتِ يقرأُ من البطاقةِ نفسها: scopedٌ كالجامعِ صاحبِهِ، لا حالةٌ
            // مشتركةٌ تعيشُ عمرَ العملية.
            services.AddScoped<RadioTelemetryService>();
            // محرّكُ التنبيهاتِ يقرأُ التاريخَ ولا يسألُ العلَبَ شيئاً: scopedٌ كصاحبِهِ،
            // تُديرُهُ الجولةُ دورياً وتفتحُهُ الشاشةُ عند الطلب.
            services.AddScoped<RadioAlertService>();
            services.AddScoped<FirmwareCapabilityService>();
            // دائرةُ الأثرِ رسمٌ في الذاكرة من سجلِّ الوصلِ وحده: لا كتابةَ فيها ولا أمر.
            services.AddScoped<RadioBlastRadiusService>();
            services.AddScoped<OpsBoardService>();
            services.AddScoped<TaskBoardService>();
            services.AddScoped<HrService>();
            // القفل + روابط التفعيل + إعادة تعيين كلمة الزبون بمسار واحد
            services.AddScoped<AuthSecurityService>();

            // البابُ الثاني اختيارُ كلِّ موظفٍ وحدَه (البند 4.5): سرٌّ مشفَّرٌ وعشرةُ رموزِ استرجاع
            services.AddScoped<TwoFactorService>();

            // الحدُّ التصاعديُّ على الدخول بالاسم (البند 4.6): سؤالٌ حسابيٌّ محليٌّ بعد ثلاثِ
            // عثراتٍ، لا reCAPTCHA ولا طرفٌ ثالثٌ — والجيرانُ على IPٍ واحدٍ لا يُعاقَبونَ.
            services.AddScoped<LoginCaptchaService>();

            // بوابة العميل: طلبات شراء وتركيب (تُقرأ من كيان مستقل لا من فاتورة)
            services.AddScoped<ClientOrderService>();
            services.AddScoped<InstallationRequestService>();
            services.AddScoped<QuotationService>();
            // سداد شام كاش من البوابة: السطر وعدٌ معلَّق لا قبض، وتأكيدُه يمرّ بالمسارَين
            // اللذَين تعرفهما الدفاتر (تجديد الاشتراك وتحويل الطلب) لا بمحرّك مالٍ ثالث.
            services.AddScoped<ShamCashPaymentService>();
            // دليل العملاء: توثيق الهوية + كشف المكرّرين ودمجهم (الدمجة قابلة للتراجع)
            services.AddScoped<ClientDirectoryService>();

            // صندوق الرسائل الخارجة (واتساب): يفتح نطاقه بنفسه ولا يشارك أحدًا DbContext،
            // لأن رسالةَ ترحيبٍ تُكتب بعد حفظ العميل لا داخل معاملته. اسمُ الـ HttpClient
            // لا يُضبط فيه إلا المهلة — والمهلةُ في الخدمة نفسها.
            services.AddScoped<MessagingService>();
            services.AddHttpClient("messaging");

            // التنبيهات الداخلية (خلل الأبراج): كالرسائل تفتح نطاقها بنفسها، فالحلقةُ
            // الخلفية تُناديها بعد حفظ الحالة ولا تُشارِكُها DbContext الدورة.
            services.AddScoped<AlertService>();

            // SignalR
            services.AddSignalR();

            // Repositories
            services.AddScoped(typeof(IRepository<>), typeof(Repository<>));

            // HTTP Context
            services.AddHttpContextAccessor();

            // تسجيل إعدادات RADIUS Server
            services.Configure<RadiusServerConfig>(
                Configuration.GetSection("RadiusServer"));

            // CORS
            // قائمة localhost المضمّنة كانت كل شيء: بوابة على نطاق حقيقي أو WebView التطبيق
            // كانا يُرفضان بصمتٍ بعد preflight. أصل WebView التطبيق https://localhost لا http://
            // (Capacitor يخدم حزمتَه المحلية بمخطط https واسم مضيف localhost)، فهو أصل مستقل
            // عن نطاق السيرفر ويُسجَّل صراحة. الأصول من Cors:Origins —
            // منفصلة بالبيئة (Cors__Origins__0=https://…) بلا إعادة بناء.
            var corsOrigins = (Configuration.GetSection("Cors:Origins").Get<string[]>() ?? new string[0])
                .Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToArray();

            if (corsOrigins.Length == 0)
            {
                corsOrigins = new[]
                {
                    "http://localhost:5173", "http://localhost:5174", "http://localhost:3000",
                    "http://localhost:4200", "http://localhost:5000", "http://localhost:8080",
                    "http://localhost:80", "http://localhost", "https://localhost",
                    // «localhost» و«127.0.0.1» مضيفان مختلفان عند المتصفح: من يفتح
                    // الواجهة على 127.0.0.1:5173 وهو يظنها بوابة التطوير تُرفض طلباته
                    // بصمتٍ بعد preflight، فلا سطر خطأ في الواجهة ولا في السيرفر.
                    "http://127.0.0.1:5173", "http://127.0.0.1:5174", "http://127.0.0.1:3000",
                    "http://127.0.0.1:4200", "http://127.0.0.1:5000", "http://127.0.0.1:8080",
                    "http://127.0.0.1", "https://127.0.0.1",
                };
                if (!Env.IsDevelopment())
                    _startupWarnings.Add(
                        "Cors:Origins غير مضبوط — المسموح عناوين localhost فقط، فأي بوابة على نطاق "
                        + "حقيقي أو تطبيق APK سيُرفض عند preflight. أضف Cors__Origins__0=https://نطاقك");
            }

            // CORS في الإنتاج: تحذير إن وُجد http:// (لا https://) — التوكنات تسافر مكشوفة.
            if (!Env.IsDevelopment())
            {
                var httpOrigins = corsOrigins.Where(o => o.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    && !o.Contains("localhost") && !o.Contains("127.0.0.1")).ToArray();
                if (httpOrigins.Length > 0)
                    _startupWarnings.Add(
                        $"Cors:Origins يحتوي عناوين http:// في الإنتاج ({string.Join(", ", httpOrigins)}) — "
                        + "التوكنات تسافر مكشوفة. غيّرها إلى https://");
            }

            // الدفعُ الخارجي لا يعمل إلا فوق نسخةٍ مشفّرة — ملفٌّ صريحٌ في Google Drive
            // يساوي قاعدةَ البيانات كلَّها بيد من سرق التوكن. فمن رفع Offsite ونسي
            // Encryption يرى «نسخة ناجحة» كلَّ ليلة بلا رفعٍ ولا شكوى أبداً.
            if (Configuration.GetValue("Backup:Offsite:Enabled", false) &&
                !Configuration.GetValue("Backup:Encryption:Enabled", false))
                _startupWarnings.Add(
                    "Backup:Offsite:Enabled=true مع Backup:Encryption:Enabled=false — لن يُدفع شيء "
                    + "إلى الوجهة الخارجية (النسخ الصريحة لا تُرفع). فعّل Backup__Encryption__Enabled "
                    + "ومعها Passphrase، أو أطفئ Offsite");

            services.AddCors(options =>
            {
                options.AddPolicy("AllowFrontend", builder =>
                {
                    // AllowAnyOrigin + AllowCredentials غير قانونين في ASP.NET، ومن يختار *
                    // يفعلها عن علم (لا كوكيز في هذا النظام: التوكن في Authorization header).
                    if (corsOrigins.Contains("*"))
                    {
                        builder.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
                        if (!Env.IsDevelopment())
                            _startupWarnings.Add("Cors:Origins = * — أي موقع يستطيع نداء الـ API. لا يُنصح به على الإنتاج");
                    }
                    else
                    {
                        builder.WithOrigins(corsOrigins)
                            .AllowAnyHeader()
                            .AllowAnyMethod()
                            // الواجهةُ تقرأُ «Retry-After» من 429 لتقولَ كم تنتظرُ؛ بلاهُ
                            // يبقى الرمزُ ظاهراً والترويسةُ مقروءةً للمتصفّحِ فقط لا للكودِ.
                            .WithExposedHeaders("Retry-After")
                            .AllowCredentials();
                    }
                });
            });

            // JWT Authentication
            // المفتاحُ يُقرأُ هنا ويُبنى التحقّقُ من قانونٍ واحدٍ في JwtService: من فحصَ
            // في مكانٍ وبنى المعاييرَ في آخرَ اختلفا عندَ أوَّلِ إعادةِ كتابة.
            var jwtKey = Configuration["Jwt:Key"];
            // الفحصُ هنا لا داخلَ إعدادِ القناةِ وحدَه: إعدادُ خياراتِ التحقّقِ يُستدعى
            // متأخّراً عندَ أوَّلِ طلب، ومن يقلعُ بمفتاحٍ ناقصٍ يقلعُ ليُغلقَ الأبوابَ في
            // وجهِ كلِّ موظفٍ بلا سببٍ مسموع.
            JwtService.RequireSigningKey(jwtKey);
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = JwtService.ValidationParameters(
                    jwtKey, Configuration["Jwt:Issuer"], Configuration["Jwt:Audience"]);

                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments(NotificationHub.HubPath))
                        {
                            context.Token = accessToken;
                        }
                        return Task.CompletedTask;
                    },
                    // التوقيعُ وحدَهُ يقولُ «هذهِ ورقةُ النظامِ»، ولا يقولُ إنَّ صاحبَها ما
                    // زالَ موظفاً ولا إنَّ دورَهُ ما زالَ هو: الحارسُ يسألُ الجدولَ في كلِّ
                    // طلبٍ، فمن حُذفَ أو خُفِّضَتْ صلاحياتُهُ سقطتْ ورقتُهُ على أيِّ نسخة.
                    OnTokenValidated = StaffSessionAuthority.GuardTokenValidatedAsync
                };
            });

            services.AddSingleton(new BackupService(
                connectionString,
                Configuration["Backup:Directory"],
                Configuration.GetValue("Backup:RetentionDays", 30)));
            services.AddSingleton<EncryptedBackupService>();

            // Authorization Policies
            services.AddAuthorization(options =>
            {
                options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
                options.AddPolicy("AccountantOnly", policy => policy.RequireRole("Admin", "Accountant"));

                // توكن بوابة العميل يحمل ClaimTypes.Role="Client" فيرضي [Authorize] الخالي
                // من الأدوار: قياساً وصل توكن عميل واحد إلى 39 نقطة موظفين منها /api/clients
                // و/api/users/{id} و/api/mikrotik-devices. سياسة Staff تشترط نوع الموظف في
                // التوكن نفسه، فلا تنفع لعبة الأدوار ولا تتأثر بإضافة أدوار جديدة لاحقاً.
                options.AddPolicy("Staff", policy => policy.RequireClaim("Type", "employee"));

                // لا نقطةَ مفتوحةَ بالسَّهو: كانت كلُّ نهايةٍ بلا صفةٍ تُخدَم للعالم،
                // فأيُّ controllerٍ جديدٍ يُنسى بلا [Authorize] بابٌ خلفَ عنوانٍ معروف.
                // المفتوحةُ عمداً تُعلَن بنفسها: [AllowAnonymous] على الدخول والتسجيل
                // وصحةِ الحاوية، لا على غيابه.
                options.FallbackPolicy = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .Build();
            });

            // ذاكرةٌ داخليةٌ للخدماتِ التي تُخزّنُ نطاقَ الفرعِ والصلاحياتِ والإعداداتِ — لا
            // للحدّاسِ: سلالُ حدودِ الطلباتِ في Services/ApiRateLimiting.cs تُبنى من نوعِ
            // السلةِ نفسِها ولا تسألُ هذا المخزنَ.
            services.AddMemoryCache();

            // واجهة nginx أمامية تمرر X-Forwarded-For (frontend/nginx.conf). بدون قبولها
            // تُنسب كل طلبات الموظفين والعملاء إلى عنوان الحاوية نفسها، فيصبح الحد أدناه
            // حداً واحداً مشتركاً على كل النظام. الثقة تُمنع لعناوين الشبكة الخاصة فقط
            // (منفذ الباكوند منشور على 127.0.0.1 في docker-compose فلا يصله متصفح مباشرة).
            services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownProxies.Clear();
                options.KnownNetworks.Clear();
                options.KnownProxies.Add(IPAddress.Loopback);
                options.KnownProxies.Add(IPAddress.IPv6Loopback);
                foreach (var range in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" })
                {
                    var parts = range.Split('/');
                    options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
                        IPAddress.Parse(parts[0]), int.Parse(parts[1])));
                }
            });

            // حدودُ الطلباتِ: سلةٌ لكلِ هويّةٍ (300/دقيقةٍ) وسلةٌ لكلِ عنوانٍ بلا توكنٍ
            // (600/دقيقةٍ) وبواباتٌ ضيّقةٌ بالعنوانِ لما قبلَ المصادقةِ. الأرقامُ وحدُها في
            // Services/ApiRateLimiting.cs، والوسيطُ مركّبٌ بعدَ UseAuthentication() لأنَّ
            // معرّفَ التوكنِ لا يوجدُ قبلَهُ.
            services.AddRateLimiter(ApiRateLimiting.Configure);

            // Health Checks: /health = حياة (قاعدة البيانات)، /health/backup = النسخ
            services.AddHealthChecks()
                .AddCheck<DatabaseHealthCheck>("database", tags: new[] { "live" })
                .AddCheck<BackupHealthCheck>("backup", tags: new[] { "backup" }, timeout: TimeSpan.FromSeconds(5));

            // Swagger
            services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
                {
                    Title = "ISP System API",
                    Version = "v2",
                    Description = "API for Internet Service Provider Management System"
                });

                c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
                    Scheme = "Bearer",
                    BearerFormat = "JWT",
                    In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                    Description = "Enter 'Bearer' followed by your token"
                });

                c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
                {
                    {
                        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                        {
                            Reference = new Microsoft.OpenApi.Models.OpenApiReference
                            {
                                Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                                Id = "Bearer"
                            }
                        },
                        new string[] {}
                    }
                });
            });
        }

        // ========================================
        // ✅ دالة مساعدة للحصول على سلسلة الاتصال
        // ========================================
        private string GetConnectionString()
        {
            // 1. محاولة قراءة من appsettings.json
            var connectionString = Configuration.GetConnectionString("DefaultConnection");

            if (!string.IsNullOrEmpty(connectionString))
            {
                Console.WriteLine($"✅ Using connection string from appsettings.json");
                return connectionString;
            }

            // 2. محاولة قراءة من متغيرات البيئة (Docker)
            var host = Environment.GetEnvironmentVariable("DB_HOST") ?? "mysql";
            var database = Environment.GetEnvironmentVariable("DB_NAME") ?? "isp_system";
            var user = Environment.GetEnvironmentVariable("DB_USER") ?? "isp_user";
            var password = Environment.GetEnvironmentVariable("DB_PASSWORD");
            var port = Environment.GetEnvironmentVariable("DB_PORT") ?? "3306";

            if (string.IsNullOrEmpty(password))
            {
                throw new InvalidOperationException(
                    "DB_PASSWORD غير مضبوط ولا توجد ConnectionStrings:DefaultConnection في الإعدادات.");
            }

            connectionString = $"Server={host};Port={port};Database={database};User={user};Password={password};";
            Console.WriteLine($"✅ Using connection string from environment variables");
            return connectionString;
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            foreach (var warning in _startupWarnings)
            {
                app.ApplicationServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("ISPSystem.Startup").LogWarning("{StartupWarning}", warning);
            }

            // /health/backup حسّاس — لا يُكشفُ إلا للـ loopback + عنوانٍ مصرّحٍ به.
            // موضعُهُ هنا هو الإصلاحُ نفسَهُ (#250): UseForwardedHeaders يستبدلُ
            // Connection.RemoteIpAddress بما في ترويسةِ X-Forwarded-For متى جاءَ المُرسِلُ
            // من KnownNetworks (10/8 و172.16/12 و192.168/16 — أي حاويةٍ على شبكةِ دوكر)،
            // فالحاجزُ بعدَهُ كانَ يقرأُ العنوانَ الذي يكتبُهُ الطالبُ: سطرُ
            // «X-Forwarded-For: 127.0.0.1» من أيِّ جارٍ في الشبكةِ كانَ يفتحُ حالةَ النسخِ.
            // قبلَهُ يبقى العنوانُ هو طرفَ TCP الحقيقيَّ فلا يفتحُ إلا لمن وصلَ فعلاً من
            // loopback أو من Backup:HealthAllowedIps. البرهانُ في BackupHealthOrderGuardTests.
            app.UseMiddleware<BackupHealthRestrictionMiddleware>();

            // يجب أن يسبق أي وسيط يعتمد على عنوان العميل (الحدّ من الطلبات وسجل التدقيق).
            app.UseForwardedHeaders();

            if (env.IsDevelopment())
            {
                app.UseDeveloperExceptionPage();
            }
            else
            {
                // لا معالج /error: الاستثناءات يعالجها ExceptionMiddleware ويسجّلها،
                // وإعادة التنفيذ على مسار غير موجود كانت تبدّل الخطأ الحقيقي بـ 404.
                app.UseHsts();
            }

            app.UseMiddleware<ExceptionMiddleware>();
            app.UseRouting();
            app.UseCors("AllowFrontend");
            // قبل الوسيط المقيِّد لا بعده: حين يقطع الحدّ الطلبَ لا ينزل لأسفل، فأي
            // سجلٍّ موصولٍ بعده لا يُستدعى — وكان الطوفان يمرّ بلا أثر.
            app.UseMiddleware<ThrottleAuditMiddleware>();
            app.UseAuthentication();
            // الحدُّ بعدَ المصادقةِ لا قبلَها: سلةُ المستخدمِ تُبنى من معرّفِ التوكنِ، و
            // context.User لا يوجدُ إلا بعدَ UseAuthentication(). ما بقيَ بعدَ CORS حتى
            // تصلَ 429 إلى الواجهةِ رمزاً مفهوماً بدلَ «شبكةٍ غيرِ معروفةٍ»، وما بقيَ بعدَ
            // ThrottleAuditMiddleware لأنَّ الطلبَ المقصوصَ لا ينزلُ لأسفلَ. والثمنُ الذي
            // قُبِلَ عمداً: كلُّ طلبٍ يدفعُ تحقّقَ التوقيعِ قبلَ القطعِ — وهو HMAC رخيصٌ،
            // وسؤالُ الجدولِ في الحارسِ لا يقعُ إلا لتوكنٍ موقّعٍ فعلاً فلا يتضخّمُ بالهجومِ.
            app.UseRateLimiter();
            app.UseAuthorization();
            // يسجّل 401/403 في سجل التدقيق بعد أن تقرر الإذن/التوكن، وقبل أن يقرأها أحد
            app.UseMiddleware<SecurityAuditMiddleware>();

            // Swagger: في التطوير فقط. في الإنتاج يبقى مغلقاً حتى لا تُنشر خريطة الـ API كاملة.
            if (env.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI(c =>
                {
                    c.SwaggerEndpoint("/swagger/v1/swagger.json", "ISP System API V2");
                    c.RoutePrefix = "swagger";
                    c.DocExpansion(Swashbuckle.AspNetCore.SwaggerUI.DocExpansion.None);
                });
            }

            // المقيّدُ إلى حالةِ النسخِ رُفِعَ إلى رأسِ المسارِ (أعلى Configure) لأنَّ
            // موضِعَهُ هو الحكمُ في عنوانِ العميلِ — لا تُعيدْهُ إلى ما بعدَ UseForwardedHeaders.
            app.UseEndpoints(endpoints =>
            {
                // الصحةُ تُعلَن مفتوحةً صراحةً: سياسةُ الافتراضِ تطلب دخولا، وفحصُ
                // الحاوية (docker-compose healthcheck) لا يحمل توكناً — لو أُغلق
                // لصارت الحاوية «غير صحيحة» بلا عطلٍ حقيقيّ.
                endpoints.MapHealthChecks("/health", new HealthCheckOptions
                {
                    Predicate = r => r.Tags?.Contains("live") == true
                }).AllowAnonymous();
                endpoints.MapHealthChecks("/health/backup", new HealthCheckOptions
                {
                    Predicate = r => r.Tags?.Contains("backup") == true
                }).AllowAnonymous();
                endpoints.MapControllers();
                // المسارُ من المصدرِ الواحدِ NotificationHub.HubPath: قرأَ الحارسُ مساراً حرفيّاً
                // قديماً وسمعتِ الخريطةُ اسمَ الحزمةِ الصحيحةِ، فكانَ كلُّ توكنٍ في الاستعلامِ على
                // المسارِ الصحيحِ غيرَ مقروءٍ — 401 لمن يحملُ ورقةً سليمةً.
                endpoints.MapHub<NotificationHub>(NotificationHub.HubPath);
            });
        }
    }
}