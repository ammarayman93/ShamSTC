using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// سقفُ الرّحلَاتِ للشاشةِ الأُولى: ما يفتحُهُ كلُّ موظّفٍ كلَّ يومٍ، فيُقاسُ عددُ أسئلتِهِ
/// إلى القاعدةِ لا طولُ نصِّه. العقدانِ معاً لا عقدٌ واحد: الرقمُ وحدَهُ يُجيدُ خنقَ
/// الشاشةِ باستعلامٍ واحدٍ خطأ، والصوابُ وحدَهُ لا يرى أنَّ القراءةَ تكرّرت عشرَ مرّات.
///
/// لذلك يُثبِتُ الأولُ أنَّ كلَّ رقمٍ على الشاشةِ يساوي ما يُحسَبُ من الجدولِ بوحدهِ — حسابٌ
/// في الذاكرةِ لا يستعملُ سطراً من الكودِ المُختبَر — ويُثبِتُ الثانيُ أنَّ الرحلَاتِ لا تزيدُ
/// على السقف. السقفُ كُتِبَ بعدَ القياسِ لا قبلَهُ، ومَن يخفّضُهُ يخفّضُهُ بسطرٍ في مراجعةٍ
/// لا بصمت، فلا يعودُ الرقمُ عادةً سرّيّةً لمن يضيفُ سؤالاً سادساً «لأنَّ اللوحةَ بطيئة».
///
/// البذرُ على قاعدةٍ رمّيّةٍ يبنيها EnsureCreated من نموذجِ التطبيق، وتواريخُهُ موضوعةٌ عندَ
/// الحدودِ الغادرةِ عمدًا: دفعةٌ أمسِ من الشهرِ نفسِه، وأُخرى آخرِ الشهرِ الماضي، واشتراكٌ
/// ينتهي اليومَ لا الآن، وفاتورةٌ متأخرةٌ لكنْ مدفوعة — لأنَّ كلَّ إعادةِ صياغةٍ للاستعلامِ
/// تسقطُ في واحدةٍ من هذه، لا في المتوسط.
/// </summary>
public sealed class DashboardQueryBudgetTests : IAsyncLifetime
{
    private const int ClientCount = 200;
    private const int SubsPerClient = 2;
    private const int PaymentCount = 900;
    private const int InvoiceCount = 600;
    private const int ExpenseCount = 150;

    /// <summary>نافذةُ «تنتهي قريباً» مقصودةٌ في البذرِ لا في اللوحةِ وحدَها.</summary>
    private const int ExpiryDays = 5;

    /// <summary>
    /// عددُ الرّحلَاتِ المسموحُ بهِ للوحةٍ كاملة، وهو المقيسُ لا المُتمنّى: قراءةُ الإعداداتِ،
    /// وقراءةُ نطاقِ الموظّفِ، ثم تجميعٌ واحدٌ لكلِّ جدولٍ تُعَدُّ أرقامُهُ (المشتركاتُ،
    /// الدفعاتُ، المصاريفُ، الفواتيرُ)، وعدُّ عميلٍ حيّ Distinct، ومجموعُ الباقاتِ،
    /// واللّائحَتانِ القصيرتانِ (منتهيةٌ وقادمةٌ). كلُّ رقمٍ فوقَ هذا العددِ سؤالٌ زائدٌ
    /// عن جدولٍ قُرِئَ في الطلبِ نفسِه، ومَن يكسرُهُ يزيدُ سطراً في هذا الشرحِ أو يُبرّرُهُ.
    /// </summary>
    private const int DashboardRoundCeiling = 11;

    /// <summary>
    /// المُقيَّدُ يدفعُ رحلةَ صلاحياتِ المراكزِ الإضافيةِ فوقَ لوحةِ المالك: القراءةُ الثانيةُ
    /// في النطاقِ لا في الشاشة، فلا تُدمَجُ بشيءٍ مِمّا فوقَها.
    ///
    /// وثلاثُ رحلاتٍ فوقَ ذلكَ لمحورِ الفاعلِ، مقيسةٌ 2026-12-26: صفُّ الموظفِ، ثم قواعدُ
    /// دورِهِ، ثم قواعدُ استثنائِهِ — مرّةً واحدةً للطلبِ كلِّهِ رغم أنَّ اللوحةَ تسألُ
    /// محوَرَينِ (الدفعَ ثم الفواتيرَ)، لأنَّ مجموعةَ الرموزِ محفوظةٌ في «ActorScopeService»
    /// بعمرِ الطلبِ. لو عادَت تتضاعفُ لكلِّ رمزٍ لكانَ السقفُ 16، وهو كسرٌ لا سِعرٌ.
    /// </summary>
    private const int RestrictedDashboardRoundCeiling = 15;

    /// <summary>
    /// المالكُ في هذهِ الوقائعِ موظفٌ له معرّفٌ لا مجهولٌ: «عملي أنا» سؤالُ يدٍ، ولا يدَ
    /// بلا صاحبٍ. واسمُهُ ثابتٌ لأنَّ الحارسَ يقرَأُ ما رأتهُ الشاشةُ لا ما وصلَ إليهِ
    /// الوصلةُ — «مَن فعَّلَ» عمودُ نقلٍ في اللائحةِ.
    /// </summary>
    private const string OwnerName = "مالكُ القياسِ";

    /// <summary>
    /// لوحةُ المالكِ بمعرّفٍ حقيقيٍّ لا تسيرُ على سقفٍ غيرَ سقفِ اللوحةِ: قراءةُ صفِّ
    /// الموظفِ في النطاقِ يدفعُها صاحبُ المعرّفِ كما يدفعُها القياسُ بلا هويّةٍ (مسارُ
    /// المشرفِ يسألُ مركزَ بيتِهِ على كلِّ حالٍ)، فبقيَ السقفُ واحداً — وهذا هو الغرضُ من
    /// الحارسِ: لو أضافَ المحورُ رحلةً لكسرَهُ، ولو زادتْ هويّةُ المالكِ جولةً لانفصلَ
    /// السقفانِ بصراحةٍ بدلَ أن يُتركا رقماً «تقريبيّاً».
    /// </summary>
    private const int OwnerDashboardRoundCeiling = DashboardRoundCeiling;

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _plainOptions;
    private ServerVersion? _version;
    private SecretProtector? _secrets;

    private int _branchB;
    private int _restrictedUserId;
    private int _ownerUserId;

    public DashboardQueryBudgetTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_perf_dash_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = _databaseName
        }.ToString();

        _version = ServerVersion.AutoDetect(_connectionString);
        _plainOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _version)
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var context = new AppDbContext(_plainOptions!, _secrets!);
        await context.Database.EnsureCreatedAsync();

        await SeedAsync(context);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    // ==================== القياس ====================

    /// <summary>
    /// شاشةٌ بعيونِها كلِّها: المتّصلون من لقطةٍ معطّلةِ الشبكةِ (MikroTik:Enabled=false)
    /// فلا يُطرَقُ راوترٌ في اختبارٍ أبداً، والجذرُ يقرأُ radacctَ غائباً فيُجيبُ فراغاً،
    /// والباقيُ كلُّهُ من القاعدةِ الحقّ.
    /// </summary>
    private async Task<Measurement> MeasureAsync(Func<DashboardController, Task<IActionResult>> call,
        int userId = 0, string role = "Admin", bool staffIdentity = true)
    {
        var counter = new QueryCounter();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MikroTik:Enabled"] = "false",
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<IMemoryCache>(new MemoryCache(new MemoryCacheOptions()));
        services.AddSingleton<SecretProtector>(_secrets!);
        services.AddDbContext<AppDbContext>(o => o
            .UseMySql(_connectionString, _version!)
            .AddInterceptors(counter));
        services.AddSingleton<SystemSettingService>(sp => new SystemSettingService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IMemoryCache>(),
            NullLogger<SystemSettingService>.Instance));
        services.AddSingleton<AlertService>(sp => new AlertService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<SystemSettingService>(),
            NullLogger<AlertService>.Instance));
        await using var provider = services.BuildServiceProvider();

        var cache = provider.GetRequiredService<IMemoryCache>();
        // توكنُ بوابةِ العميلِ يحملُ معرّفَ العميلِ لا الموظفِ: الورقةُ هي التي تُخبِرُ عن
        // صاحبِها، فلا يُختبَرُ «عملي أنا» بمحاكاةِ طلبٍ بلا توكنٍ بل بطلبٍ وصلَ فعلاً.
        var claims = staffIdentity
            ? new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, role),
            }
            : new Claim[]
            {
                new Claim(ClaimTypes.NameIdentifier, "77"),
                new Claim("Type", "client"),
                new Claim(ClaimTypes.Role, "Client"),
            };
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"))
        };

        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(_connectionString, _version!)
                .AddInterceptors(counter)
                .Options,
            _secrets!);

        var branches = new BranchScopeService(db, cache, new HttpContextAccessor { HttpContext = http });
        // SystemSettingService وAlertService يبنيانِ نطاقاً لكلِّ قراءةٍ كما في الإنتاج،
        // فالأمانةُ أن يُقرأا من مصنعِ النطاقاتِ لا من يدٍ يدوية.
        var controller = new DashboardController(
            db,
            new MikroTikService(config, NullLogger<MikroTikService>.Instance, db, cache,
                new RouterCircuitBreaker(config, NullLogger<RouterCircuitBreaker>.Instance)),
            new RadiusService(config, NullLogger<RadiusService>.Instance),
            branches,
            new ActorScopeService(branches, new PermissionService(db, cache)),
            provider.GetRequiredService<SystemSettingService>(),
            provider.GetRequiredService<AlertService>(),
            NullLogger<DashboardController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };

        var before = counter.RoundTrips;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var result = await call(controller);
        started.Stop();

        return new Measurement(counter.RoundTrips - before, counter, started.ElapsedMilliseconds,
            JsonSerializer.Serialize(Unwrap(result)));
    }

    private static object? Unwrap(IActionResult result) => result switch
    {
        OkObjectResult ok => ok.Value is ApiResponse<object> api ? api.Data : ok.Value,
        // والرسالةُ في جسمِ الرفضِ لا رقمُهُ وحدَهُ: «ردّت ٤٠٠» تُصحِّحُ سبباً وتُخطِئُ
        // آخرَ، فالحارسُ يسمّي ما قالَهُ البابُ للموظفِ لا ما سَكَتَ عنهُ.
        ObjectResult obj when obj.StatusCode is >= 400 => throw new InvalidOperationException(
            $"الشاشةُ ردّت بالرمزِ {obj.StatusCode} برسالةِ «{ReasonOf(obj.Value)}»: "
            + "خطأٌ في الحسابِ لا سقفٌ في القياس."),
        _ => (result as ObjectResult)?.Value,
    };

    private static string ReasonOf(object? payload) =>
        payload is ApiResponse<string> fail && !string.IsNullOrWhiteSpace(fail.Message)
            ? fail.Message
            : "بلا رسالةٍ";

    private sealed record Measurement(int Rounds, QueryCounter Counter, long Ms, string Json)
    {
        public string Blame(string what, int ceiling) =>
            $"{what} استهلكَ {Rounds} رحلةٍ إلى القاعدةِ في {Ms} مللي ثانيةٍ (السقفُ {ceiling}):\n"
            + Counter.DescribeReads();
    }

    // ==================== العقود ====================

    [MySqlFact]
    public async Task DashboardNumbers_MatchAnIndependentComputationOfTheSameRows()
    {
        var m = await MeasureAsync(c => c.GetDashboard());
        using var doc = JsonDocument.Parse(m.Json);
        var clients = doc.RootElement.GetProperty("clients");
        var financial = doc.RootElement.GetProperty("financial");
        var expected = await NumbersAsync(null, restricted: false);

        Assert.Equal(expected.TotalClients, clients.GetProperty("total").GetInt32());
        Assert.Equal(expected.ActiveClients, clients.GetProperty("active").GetInt32());
        Assert.Equal(expected.ExpiringToday, clients.GetProperty("expiringToday").GetInt32());
        Assert.Equal(expected.ExpiringSoon, clients.GetProperty("expiringSoon").GetInt32());
        Assert.Equal(expected.Expired, clients.GetProperty("expired").GetInt32());
        // والنافذةُ التي عُدَّ بها الرقمُ مسمّاةٌ في الجوابِ، لا في بالِ الشاشةِ: البذرُ
        // يجعلُها خمسةً، فلو كتبَتِ الواجهةُ ثلاثةً لكانَ العدُّ من خمسةٍ والتسميةُ ثلاثةً.
        Assert.Equal($"{ExpiryDays} أيام", clients.GetProperty("expiringSoonWindow").GetString());
        Assert.Equal(expected.TodayRevenue, financial.GetProperty("todayRevenue").GetDecimal());
        Assert.Equal(expected.MonthRevenue, financial.GetProperty("monthRevenue").GetDecimal());
        Assert.Equal(expected.MonthExpenses, financial.GetProperty("monthExpenses").GetDecimal());
        Assert.Equal(expected.PendingInvoices, financial.GetProperty("pendingInvoices").GetInt32());
        Assert.Equal(expected.OverdueInvoices, financial.GetProperty("overdueInvoices").GetInt32());
        Assert.Equal(expected.OverdueAmount, financial.GetProperty("overdueAmount").GetDecimal());
        Assert.Equal(expected.PlanRows, doc.RootElement.GetProperty("plans").GetArrayLength());
        Assert.Equal(5, doc.RootElement.GetProperty("recent").GetProperty("expiredClientsList").GetArrayLength());
    }

    /// <summary>
    /// عدّاداتُ الاشتراكاتِ الخمسةُ تعدُّ الجدولَ نفسَهُ خمسَ مرّاتٍ في كلِّ فتحِ شاشة،
    /// وثلاثةُ أرقامِ الفواتيرِ ثلاثةُ أسئلةٍ على جدولٍ واحد. الحارسُ هنا لا يُجمّلُ رقماً:
    /// هو الذي يمنعُ سؤالَ «وَزِّني على استعلامينِ إضافيّينِ لأنَّ الصفحةَ بطيئة».
    /// </summary>
    [MySqlFact]
    public async Task DashboardRounds_StayWithinTheMeasuredCeiling()
    {
        var m = await MeasureAsync(c => c.GetDashboard());
        Assert.True(m.Rounds <= DashboardRoundCeiling, m.Blame("لوحةُ التحكمِ", DashboardRoundCeiling));
    }

    /// <summary>
    /// المُقيَّدُ يقرَأُ دفترَ مالِهِ بمحورينِ لا واحدٍ: مركزُهُ أولاً، ثم يدُهُ مع ما بلا
    /// يدٍ (قرارُ «الفراغُ ظاهرٌ» في «ActorScopeService»). البذرُ يحملُ الأياديَ الثلاثَ
    /// لأنَّ بلا ذلكَ يمرُّ المحورُ على فراغٍ عامٍّ فيتساوى الصوابُ مع السهوِ.
    /// </summary>
    [MySqlFact]
    public async Task RestrictedDashboard_CountsOnlyItsOwnBranchAndStaysWithinCeiling()
    {
        var m = await MeasureAsync(c => c.GetDashboard(), _restrictedUserId, "Employee");
        var expected = await NumbersAsync(new[] { _branchB }, restricted: true,
            actorAxis: true, me: _restrictedUserId);
        using var doc = JsonDocument.Parse(m.Json);
        var clients = doc.RootElement.GetProperty("clients");

        Assert.Equal(expected.TotalClients, clients.GetProperty("total").GetInt32());
        Assert.Equal(expected.ExpiringSoon, clients.GetProperty("expiringSoon").GetInt32());
        Assert.Equal(expected.MonthRevenue, doc.RootElement.GetProperty("financial")
            .GetProperty("monthRevenue").GetDecimal());

        // الواقعةُ غيرُ فارغةٍ: لو كانَ كلُّ سندٍ في مركزِهِ بلا يدٍ لساوى الصوابُ المحسوبُ
        // بلا محورٍ، ومرَّ حذفُ «OR actor IS NULL» أخضرَ.
        var noActorAxis = await NumbersAsync(new[] { _branchB }, restricted: true);
        Assert.True(expected.MonthRevenue < noActorAxis.MonthRevenue,
            $"محورُ الصلاحيةِ لم يُحرّكْ رقماً: {expected.MonthRevenue} مقابل {noActorAxis.MonthRevenue}");
        Assert.True(expected.MonthRevenue > 0m, $"دفترُ المُقيَّدِ فرغَ: {expected.MonthRevenue}");

        Assert.True(m.Rounds <= RestrictedDashboardRoundCeiling,
            m.Blame("لوحةُ المُقيَّدِ", RestrictedDashboardRoundCeiling));
    }

    /// <summary>
    /// مفتاحٌ واحدٌ بمحملينِ: القياسُ على هويّتَينِ مختلفتَي الصلاحيةِ، والمطلوبُ فيهِما
    /// واحدٌ — المحورُ شرطٌ في الاستعلامِ لا سؤالٌ جديدٌ، فلا يزيدُ رحلةً ولا يبدّلُ رقماً
    /// في قسمٍ لا يدَ لسطرِهِ (العملاءُ، والمتصلونَ، والمصروفاتُ). أمّا ما لهُ يدٌ معلَنةٌ
    /// فيتبدّلُ قطعاً، وإلا كانَ المفتاحُ زينةً في العنوانِ لا مرشِّحاً في الدفترِ.
    /// </summary>
    [MySqlFact]
    public async Task PersonalAxis_AddsAConditionNotARoundtrip_AndCannotMoveAHandlessSection()
    {
        var identities = new (string What, int UserId, string Role, int Ceiling)[]
        {
            ("لوحةُ المالكِ", _ownerUserId, "Admin", OwnerDashboardRoundCeiling),
            ("لوحةُ المُقيَّدِ", _restrictedUserId, "Employee", RestrictedDashboardRoundCeiling),
        };

        foreach (var (what, userId, role, ceiling) in identities)
        {
            var branch = await MeasureAsync(c => c.GetDashboard(false), userId, role);
            var mine = await MeasureAsync(c => c.GetDashboard(true), userId, role);

            Assert.True(mine.Rounds <= ceiling, mine.Blame(what + " بمحورِ «عملي أنا»", ceiling));
            Assert.True(branch.Rounds == mine.Rounds,
                $"{what}: المفتاحُ بدّلَ عددَ الرّحلَاتِ من {branch.Rounds} إلى {mine.Rounds} — "
                + "والعقدُ أن يزيدَ شرطاً لا سؤالاً:\n" + mine.Counter.DescribeReads());

            using var b = JsonDocument.Parse(branch.Json);
            using var n = JsonDocument.Parse(mine.Json);

            // الجوابُ يسمّي محورَهُ، والافتتاحُ باقٍ هو «مركزِي» لا «يدِي».
            Assert.Equal("branch", b.RootElement.GetProperty("axis").GetString());
            Assert.Equal("mine", n.RootElement.GetProperty("axis").GetString());

            // أقسامٌ بلا فاعلٍ مُعلَنٍ: لا تتحرّكُ، وإلا تحرّكَ رقمٌ بلا سببٍ.
            Assert.Equal(Clients(b.RootElement, "total"), Clients(n.RootElement, "total"));
            Assert.Equal(Clients(b.RootElement, "online"), Clients(n.RootElement, "online"));
            Assert.Equal(Money(b.RootElement, "monthExpenses"), Money(n.RootElement, "monthExpenses"));

            // وأقسامُ اليدِ تتحرّكُ تحرّكاً صادقاً: أقلُّ لا صفرٌ، وإلا أُغلقَ البابُ لا حُصرَ.
            var handRevenue = Money(n.RootElement, "monthRevenue");
            var boardRevenue = Money(b.RootElement, "monthRevenue");
            Assert.True(handRevenue > 0m,
                $"{what}: محورُ اليدِ أفقرَ الدفترَ حتى صارَ صفرًا، والسقفُ كانَ {boardRevenue}");
            Assert.True(handRevenue < boardRevenue,
                $"{what}: إيرادُ «عملي أنا» يساوي إيرادَ المركزِ ({handRevenue}) — المفتاحُ لا يُرشِّحُ.");
            Assert.True(Clients(n.RootElement, "expiringSoon") < Clients(b.RootElement, "expiringSoon"),
                $"{what}: عدّادُ الاشتراكاتِ لم يتبدّلْ مع اليدِ.");
        }

        static int Clients(JsonElement root, string key) =>
            root.GetProperty("clients").GetProperty(key).GetInt32();
        static decimal Money(JsonElement root, string key) =>
            root.GetProperty("financial").GetProperty(key).GetDecimal();
    }

    /// <summary>
    /// الأرقامُ تحتَ المفتاحينِ تُحسَبُ من الصفوفِ نفسِها في الذاكرةِ لا من شيفرةِ الشاشةِ:
    /// الصوابُ المحسوبُ يحملُ اليدَ (يدي وحدَها هنا) والشاشةُ تُجيبُ مثلَهُ عدداً عدداً،
    /// في الباقاتِ والقوائمِ كما في الخلاصاتِ. و«مَن فعَّلَ» في اللائحةِ القصيرةِ اسمُ
    /// صاحبِ الجلسةِ لا اسمُ زميلِهِ: المحورُ يصلُ إلى السطرِ لا إلى الرقمِ وحدَهُ.
    /// </summary>
    [MySqlFact]
    public async Task PersonalAxis_MatchesAnIndependentComputationOfTheHandedRows()
    {
        var branch = await MeasureAsync(c => c.GetDashboard(false), _ownerUserId, "Admin");
        var mine = await MeasureAsync(c => c.GetDashboard(true), _ownerUserId, "Admin");

        using var b = JsonDocument.Parse(branch.Json);
        using var n = JsonDocument.Parse(mine.Json);

        AssertBoard(b.RootElement, await NumbersAsync(null, restricted: false));
        AssertBoard(n.RootElement, await NumbersAsync(null, restricted: false,
            handsAxis: true, me: _ownerUserId));

        // اللائحةُ المحصورةُ بخمسَةٍ لا تفلتُ من المحورِ: كلُّ سطرٍ فيها يدُهُ صاحبةُ
        // الجلسةِ، والاسمُ معها لا بعدَها — وإلا كانَ الحصرُ في العدِّ وحدهُ، وهو نصفُ عقدٍ.
        var list = n.RootElement.GetProperty("recent").GetProperty("expiredClientsList");
        Assert.True(list.GetArrayLength() > 0, mine.Json);
        foreach (var row in list.EnumerateArray())
            Assert.Equal(OwnerName, row.GetProperty("ActivatedBy").GetString());

        static void AssertBoard(JsonElement root, Numbers expected)
        {
            var clients = root.GetProperty("clients");
            var financial = root.GetProperty("financial");
            Assert.Equal(expected.TotalClients, clients.GetProperty("total").GetInt32());
            Assert.Equal(expected.ActiveClients, clients.GetProperty("active").GetInt32());
            Assert.Equal(expected.ExpiringToday, clients.GetProperty("expiringToday").GetInt32());
            Assert.Equal(expected.ExpiringSoon, clients.GetProperty("expiringSoon").GetInt32());
            Assert.Equal(expected.Expired, clients.GetProperty("expired").GetInt32());
            Assert.Equal(expected.TodayRevenue, financial.GetProperty("todayRevenue").GetDecimal());
            Assert.Equal(expected.MonthRevenue, financial.GetProperty("monthRevenue").GetDecimal());
            Assert.Equal(expected.MonthExpenses, financial.GetProperty("monthExpenses").GetDecimal());
            Assert.Equal(expected.PendingInvoices, financial.GetProperty("pendingInvoices").GetInt32());
            Assert.Equal(expected.OverdueInvoices, financial.GetProperty("overdueInvoices").GetInt32());
            Assert.Equal(expected.OverdueAmount, financial.GetProperty("overdueAmount").GetDecimal());
            Assert.Equal(expected.PlanRows, root.GetProperty("plans").GetArrayLength());
        }
    }

    /// <summary>
    /// بلا هويّةِ موظفٍ لا «يدِي» فارغةٌ تُعرَضُ: رفضٌ يسمّي محورَهُ. البديلُ — صفرٌ في
    /// بطاقةٍ بعنوانِ «عملي أنا» — يُخبِرُ صاحبَ البوابةِ أنَّ عملَهُ خلا، وهو ليسَ كذلك،
    /// وإنّما سؤالُهُ لا صاحبَ لهُ في هذه الورقةِ.
    /// </summary>
    [MySqlFact]
    public async Task PersonalAxis_RefusesARequestThatCarriesNoStaffIdentity()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MeasureAsync(c => c.GetDashboard(true), staffIdentity: false));

        Assert.Contains("400", ex.Message, StringComparison.Ordinal);
        Assert.Contains("محوَرُ «عملي أنا» يطلبُ هويّةَ موظفٍ", ex.Message, StringComparison.Ordinal);
    }

    [MySqlFact]
    public async Task NotificationsBell_RoundsWithinCeiling()
    {
        var m = await MeasureAsync(c => c.GetNotifications(), _restrictedUserId, "Employee");
        using var doc = JsonDocument.Parse(m.Json);
        Assert.True(doc.RootElement.GetArrayLength() <= 3, m.Json);
        // تسعٌ بعدَ محورِ الفاعلِ، مقيسةٌ 2026-12-26: ثلاثٌ منها قرارُ الاتساعِ (صفُّ
        // الموظفِ، قواعدُ دورِهِ، قواعدُ استثنائِهِ) لرمزٍ واحدٍ تطلبُهُ الجرسُ، لا لكلِّ
        // بندٍ من بنودِها — وإلا كانَ العددُ يمشي مع طولِ القائمةِ لا مع بابٍ واحدٍ.
        Assert.True(m.Rounds <= 9, m.Blame("جرسُ اللوحةِ", 9));
    }

    [MySqlFact]
    public async Task StatsSection_RoundsWithinCeiling()
    {
        var m = await MeasureAsync(c => c.GetStats());
        using var doc = JsonDocument.Parse(m.Json);
        Assert.True(doc.RootElement.GetProperty("totalRevenue").GetDecimal() > 0, m.Json);
        Assert.True(m.Rounds <= 5, m.Blame("إحصاءُ التقاريرِ", 5));
    }

    // ==================== خطةُ التنفيذ ====================

    /// <summary>
    /// الشهرُ نطاقٌ لا دالة: `MONTH(Date) = ...` لا يترك للخادمِ فهرساً يستعملُهُ ولو كانَ
    /// موجوداً، فيمسحُ جدولَ الدفعاتِ كلَّهُ كلَّ فتحِ شاشة. الحارسُ لا يقيسُ سرعةً تتبدّلُ
    /// مع حجمِ القاعدةِ وحظِّ المُحسِن، بل يسألُ سؤالاً واحدًا ثابتًا: هل الخطةُ ترى هذا
    /// الفهرسَ مرشَّحاً للاستعمال؟ الدالةُ تجيبُ «لا»، والنطاقُ يجيبُ «نعم» — وهذا كلُّ ما
    /// يريدهُ المصلِحُ أن يبقى صحيحاً بعدَ أن يعيدَ أحدٌ كتابةَ الاستعلامِ براحةٍ.
    /// </summary>
    [MySqlFact]
    public async Task MonthRangePredicate_StaysSargableOnTheIndexTheUpgraderInstalls()
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();

        // الفهرسُ كما يبنِيهِ DatabaseUpgraderُ على القاعدةِ الحيّةِ: عمودُ الحالةِ نصٌّ حرٌّ
        // في النموذج، فبلا طولٍ يرفضُهُ MySQL (1170) — وهو نفسُ السببِ الذي يجعلُ Upgraderَ
        // يقيسُ الأعمدةَ قبلَ أن يفتحَ فهرساً.
        await ExecuteAsync(connection,
            "CREATE INDEX IX_Payments_Date_Status ON Payments (Date, Status(32))");

        var ranged = await ExplainAsync(connection,
            "SELECT SUM(Amount) FROM Payments WHERE Status = 'Completed' "
            + "AND Date >= '2026-01-01' AND Date < '2026-02-01'");
        var dated = await ExplainAsync(connection,
            "SELECT SUM(Amount) FROM Payments WHERE Status = 'Completed' "
            + "AND MONTH(Date) = 1 AND YEAR(Date) = 2026");

        Assert.Contains("IX_Payments_Date_Status", ranged, StringComparison.Ordinal);
        Assert.DoesNotContain("IX_Payments_Date_Status", dated, StringComparison.Ordinal);
    }

    private static async Task<string> ExplainAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand("EXPLAIN " + sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("لا خطةَ للعرض: MySQL لم يُرجع سطراً لـ EXPLAIN.");

        var parts = new List<string>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            if (name is not ("possible_keys" or "key" or "type")) continue;
            parts.Add($"{name}={(reader.IsDBNull(i) ? "<null>" : reader.GetValue(i))}");
        }
        return string.Join(" ", parts);
    }

    // ==================== الصوابُ المحسوبُ وحدَهُ ====================

    private sealed record Numbers(int TotalClients, int ActiveClients, int ExpiringToday, int ExpiringSoon,
        int Expired, decimal TodayRevenue, decimal MonthRevenue, decimal MonthExpenses,
        int PendingInvoices, int OverdueInvoices, decimal OverdueAmount, int PlanRows);

    /// <summary>
    /// حسابٌ على الصفحةِ كلِّها في الذاكرة. النافذةُ مأخوذةٌ من الإعداداتِ المحفوظةِ لأنَّ
    /// اللوحةَ تقرأُها من هناك، و«now» هو ساعةُ التشغيلِ كما تفعلُ اللوحةُ — لا ساعةُ البذر،
    /// وإلا صارَ الفرقُ بينهما خطأً في الشيفرةِ لا في الاختبار.
    ///
    /// «actorAxis» هي محورُ الصلاحيةِ كما يقرّرُهُ الكتالوجُ (سطرٌ بلا يدٍ فظاهرٌ، أو يدي)،
    /// و«handsAxis» محورُ «عملي أنا» (يدي وحدَها: السطرُ بلا توقيعٍ ليس عملَ أحدٍ). وليسَا
    /// مفتاحاً واحداً لأنَّ الدفاترَ لا تتساوى: عدّاداتُ الاشتراكاتِ خارجَ الصلاحيةِ في
    /// الشاشةِ قرارٌ مكتوبٌ، فمسُّها هنا مثلُ مسِّ المصروفاتِ رقمٌ يتحرّكُ بلا صاحبٍ.
    /// الفراغُ في البذرِ هو الشاهدُ على الفرقِ: من حذفَ «OR actor IS NULL» تحرّكَ رقمُ
    /// المُقيَّدِ، ومن رحمَ «عملي أنا» الفراغَ تحرّكَ رقمُ المالكِ.
    /// </summary>
    private async Task<Numbers> NumbersAsync(int[]? branches, bool restricted,
        bool actorAxis = false, bool handsAxis = false, int? me = null)
    {
        await using var ctx = new AppDbContext(_plainOptions!, _secrets!);
        var now = DateTime.Now;
        var today = now.Date;
        var windowEnd = today.AddDays(ExpiryDays);

        var clients = await ctx.Clients.AsNoTracking().ToListAsync();
        var subs = await ctx.Subscriptions.AsNoTracking().ToListAsync();
        var pays = await ctx.Payments.AsNoTracking().ToListAsync();
        var invoices = await ctx.Invoices.AsNoTracking().ToListAsync();
        var expenses = await ctx.Expenses.AsNoTracking().ToListAsync();
        var plans = (await ctx.Plans.AsNoTracking().ToListAsync()).ToDictionary(p => p.Id, p => p.Name);
        var clientBranch = clients.ToDictionary(c => c.Id, c => c.BranchId);

        bool Mine(int? clientId)
        {
            if (!restricted) return true;
            var b = clientId != null && clientBranch.TryGetValue(clientId.Value, out var br) ? br : null;
            return b.HasValue && branches!.Contains(b.Value);
        }

        bool MineBranch(int? branchId) => !restricted || (branchId.HasValue && branches!.Contains(branchId.Value));

        // رقمٌ لا يملِكُهُ أيُّ صفٍّ في المستخدمينَ: «يدي» لا تُطابِقُ الفراغَ ولو سُرقَ
        // الرقمُ نفسُهُ، فلا يمرُّ سطرٌ لأنَّ يدَهُ خاليةٌ فتساوي يدَ معدومٍ.
        var myHand = me ?? -1;

        bool Hand(int? actor) => handsAxis
            ? actor == myHand
            : !actorAxis || actor == null || actor == myHand;

        // الاشتراكاتُ على محورِ اليدِ وحدَها في هذه الشاشةِ (البطاقةُ حالةُ خدمةٍ لا سطرٌ
        // في دفترٍ): لا «subscriptions.view.all» يوسّعُ عدّادَ اللوحةِ ولا «عملي أنا» يرحمُ
        // ما بلا توقيعٍ.
        bool SubHand(int? actor) => !handsAxis || actor == myHand;

        var scopedSubs = subs.Where(s => Mine(s.ClientId) && SubHand(s.ActivatedByUserId)).ToList();
        var monthPayments = pays.Where(p => Mine(p.ClientId) && Hand(p.CreatedByUserId)
            && p.Status == "Completed" && p.Date.Year == now.Year && p.Date.Month == now.Month).ToList();
        var myInvoices = invoices.Where(i => Mine(i.ClientId) && Hand(i.CreatedByUserId)).ToList();
        var overdue = myInvoices.Where(i => !i.IsPaid && i.DueDate < now).ToList();

        return new Numbers(
            TotalClients: clients.Count(c => MineBranch(c.BranchId)),
            ActiveClients: scopedSubs.Where(s => s.IsActive && s.EndDate > now)
                .Select(s => s.ClientId).Distinct().Count(),
            ExpiringToday: scopedSubs.Count(s => s.IsActive && s.EndDate >= today && s.EndDate < today.AddDays(1)),
            ExpiringSoon: scopedSubs.Count(s => s.IsActive && s.EndDate > now && s.EndDate <= windowEnd),
            Expired: scopedSubs.Count(s => !s.IsActive && s.EndDate < now),
            TodayRevenue: monthPayments.Where(p => p.Date >= today && p.Date < today.AddDays(1)).Sum(p => p.Amount),
            MonthRevenue: monthPayments.Sum(p => p.Amount),
            MonthExpenses: expenses.Where(e => MineBranch(e.BranchId)
                && e.Date.Year == now.Year && e.Date.Month == now.Month).Sum(e => e.BaseAmount ?? e.Amount),
            PendingInvoices: myInvoices.Count(i => !i.IsPaid && i.DueDate >= now),
            OverdueInvoices: overdue.Count,
            OverdueAmount: overdue.Sum(i => i.Total),
            PlanRows: scopedSubs.Where(s => s.IsActive && plans.ContainsKey(s.PlanId))
                .Select(s => plans[s.PlanId]).Distinct().Count());
    }

    // ==================== البذر ====================

    private async Task SeedAsync(AppDbContext ctx)
    {
        var seedNow = DateTime.Now;
        var today = seedNow.Date;
        var monthStart = new DateTime(seedNow.Year, seedNow.Month, 1);
        var lastDayOfPrevMonth = monthStart.AddDays(-1);

        var a = new Branch { Code = "PERF-A", Name = "مركزُ القياسِ ألف", City = "دمشق" };
        var b = new Branch { Code = "PERF-B", Name = "مركزُ القياسِ باء", City = "درعا" };
        ctx.Branches.AddRange(a, b);
        await ctx.SaveChangesAsync();
        _branchB = b.Id;

        var assigned = new User
        {
            Username = "perf-staff", FullName = "موظّفُ مركزٍ واحد", Role = "Employee",
            BranchId = b.Id, BranchScope = "Assigned"
        };
        // المالكُ صفةٌ لا مجهولٌ: «عملي أنا» يسألُ عن يدٍ في الطلبِ، واليدُ لا تكونُ رقماً
        // لا ورقةَ لهُ في المستخدمينَ — وإلا كانَ الاسمُ في اللائحةِ فراغاً بلا صاحبٍ.
        var owner = new User { Username = "perf-owner", FullName = OwnerName, Role = "Admin" };
        ctx.Users.AddRange(assigned, owner);

        var plans = new List<Plan>();
        for (var i = 0; i < 6; i++)
            plans.Add(new Plan { Name = $"باقةُ القياسِ {i}", Speed = $"{8 * (i + 1)}M", Price = 50_000m + i, DurationDays = 30 });
        ctx.Plans.AddRange(plans);
        await ctx.SaveChangesAsync();
        _restrictedUserId = assigned.Id;
        _ownerUserId = owner.Id;

        // ثلاثُ أيادٍ لا يدٌ واحدةٌ في البذرِ: المالكُ والموظفُ والفراغُ. اللوحةُ تحملُ
        // محورَينِ متعامدَينِ — صلاحيةٌ تُرخي («NULL = بلا صاحبٍ فظاهرٌ») ويدٌ تشتدُّ
        // («هذا عملي») — فبلا الثلاثةِ معاً يمرُّ أيُّ شرطٍ على أيُّ بذرٍ أخضرَ.
        // القوسانِ حولَ «n % 3» ضروريّانِ لا زينةٌ: «switch» يرتبطُ أوثقَ من «%»، فبلاهما
        // يُقرأُ النصُّ «n % (3 switch …)» وتغدو القيمةُ كلّها null — فيبدو البذرُ سليماً
        // ويغيبُ الفاعلُ عن كلِّ صفٍّ، وتُقيسُ الشاشةُ محوَراً على جدولٍ لا يدَ فيهِ.
        static int? Hand(int n, int mine, int other) => (n % 3) switch
        {
            0 => mine,
            1 => other,
            _ => (int?)null,
        };

        var clients = new List<Client>();
        for (var i = 0; i < ClientCount; i++)
        {
            clients.Add(new Client
            {
                Username = $"perf{i:D4}",
                FullName = $"عميلُ القياسِ {i}",
                Phone = $"09{i:D7}",
                Status = i % 7 == 0 ? "Suspended" : "Active",
                // عميلٌ بلا مركزٍ يبقى في القاعدةِ ليشهدَ أنَّ المُقيَّدَ لا يراهُ، وأنَّ
                // المالكَّ يراهُ: الفرقُ بينَ «لا فرعَ لهُ» و«ليسَ مركزِي» لا يظهرُ إلا هنا.
                BranchId = i % 11 == 0 ? null : (i % 2 == 0 ? a.Id : b.Id),
                CreatedAt = seedNow.AddDays(-i % 90)
            });
        }
        ctx.Clients.AddRange(clients);
        await ctx.SaveChangesAsync();

        var subs = new List<Subscription>();
        for (var i = 0; i < clients.Count; i++)
        {
            for (var k = 0; k < SubsPerClient; k++)
            {
                var n = i * SubsPerClient + k;
                subs.Add(new Subscription
                {
                    ClientId = clients[i].Id,
                    PlanId = plans[n % plans.Count].Id,
                    PaidAmount = 50_000m,
                    IsActive = n % 3 != 0,
                    Status = n % 3 != 0 ? "Active" : "Expired",
                    // يدُ المُفعِّلِ على العمودِ لا في بالِ البذرِ: هذا ما يقرَأُهُ
                    // «subscriptions.view.all» و«عملي أنا» معاً. والأساسُ رقمُ العميلِ لا
                    // رقمُ الصفِّ، لأنَّ modulo 3 مستعملٌ سلفاً في الحيِّ والمنتهي.
                    ActivatedByUserId = Hand(i, owner.Id, assigned.Id),
                    StartDate = seedNow.AddDays(-40 - n % 20),
                    EndDate = n switch
                    {
                        _ when n % 5 == 0 => seedNow.AddDays(2),        // داخلُ النافذةِ بعدَ الآن
                        _ when n % 5 == 1 => today.AddHours(23),       // اليومَ لا الآن
                        _ when n % 5 == 2 => seedNow.AddDays(40),      // بعدَ النافذةِ
                        _ when n % 5 == 3 => seedNow.AddDays(-1),      // منتهيةٌ ونيّتُها حيّة
                        _ => seedNow.AddDays(-60),
                    }
                });
            }
        }
        ctx.Subscriptions.AddRange(subs);

        var pays = new List<Payment>();
        for (var i = 0; i < PaymentCount; i++)
        {
            pays.Add(new Payment
            {
                ClientId = clients[i % clients.Count].Id,
                Amount = 100m + i,
                Status = i % 9 == 0 ? "Failed" : "Completed",
                PaymentMethod = "Cash",
                // القابِضُ لا المُلغِي: الأساسُ i/3 كي لا تتساوى اليدُ مع نمطِ الفشلِ
                // (i%9) ولا مع نمطِ التاريخِ (i%4) — وإلا قيسَ المحورُ على صفٍّ واحدٍ.
                CreatedByUserId = Hand(i / 3, owner.Id, assigned.Id),
                Date = i switch
                {
                    _ when i % 4 == 0 => today.AddHours(1 + i % 9),  // اليوم
                    _ when i % 4 == 1 => seedNow.AddDays(-1),        // أمسِ — شهرٌ غالباً
                    _ when i % 4 == 2 => lastDayOfPrevMonth,         // شهرٌ آخرُ بنفسِ الرقم
                    _ => monthStart.AddHours(3),                     // أولِ الشهرِ الجاري
                }
            });
        }
        ctx.Payments.AddRange(pays);

        var invoices = new List<Invoice>();
        for (var i = 0; i < InvoiceCount; i++)
        {
            invoices.Add(new Invoice
            {
                InvoiceNumber = $"P{i:D5}",
                ClientId = clients[i % clients.Count].Id,
                SubTotal = 200m + i,
                Total = 250m + i,
                Date = seedNow.AddDays(-i % 30),
                IsPaid = i % 3 == 0,
                Status = i % 3 == 0 ? "Paid" : "Pending",
                // الأساسُ i/2: لا نمطَ 3 في اليدِ يتساوى مع نمطِ السدادِ (i%3) ولا مع
                // استحقاقِ التأخيرِ (i%2)، فسطرُ المالكِ يبقى فيه المدفوعُ والمتأخرُ معاً.
                CreatedByUserId = Hand(i / 2, owner.Id, assigned.Id),
                DueDate = i % 2 == 0 ? seedNow.AddDays(-2) : seedNow.AddDays(9)
            });
        }
        ctx.Invoices.AddRange(invoices);

        var expenses = new List<Expense>();
        for (var i = 0; i < ExpenseCount; i++)
        {
            expenses.Add(new Expense
            {
                Amount = 1_000m + i,
                BaseAmount = i % 5 == 0 ? 1_000m + i : null,
                Reason = "مصروفُ قياسٍ",
                Category = "Equipment",
                BranchId = i % 3 == 0 ? a.Id : b.Id,
                Date = i % 6 == 0 ? lastDayOfPrevMonth : today.AddHours(i % 9)
            });
        }
        ctx.Expenses.AddRange(expenses);

        ctx.SystemSettings.Add(new SystemSetting
        {
            Key = "expiry_days",
            Value = ExpiryDays.ToString(),
            Description = "نافذةُ الاختبارِ",
            Group = "notifications"
        });

        await ctx.SaveChangesAsync();
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL dashboard budget tests.";
        }
    }
}
