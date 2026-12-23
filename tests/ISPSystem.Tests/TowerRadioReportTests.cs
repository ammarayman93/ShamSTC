using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// إثباتُ «سجلٌّ واحدٌ لأجهزة البرج». الجردُ (نقطة الوصول وجهاز المشترك) يصف العلبة،
/// وبطاقةُ الراديو تعرف سبيلَ الدخول إليها — والقراءةُ وحدها تجمع بينهما بلا مفتاحٍ
/// ثانٍ في القاعدة. ما يُثبَت هنا هو ما لا يُرى بمجرّد أن الشاشة تعرض جدولاً:
/// بطاقةُ البرج تُنسب لبرجها، وبطاقةُ السطح تُنسب لسلسلة البرج الذي يُغذّي صاحبه،
/// وأبراجُ أخرى لا تتسرّب إلى التقرير، وسرُّ الدخول لا يمرّ من هذه القراءة إطلاقاً.
/// </summary>
public class TowerRadioReportTests
{
    [MySqlFact]
    public async Task Report_ListsTheTowerCardsAndTheCardStandingAtASubscriber()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج الميدان");
        var device = await db.AddDeviceAsync("CCR-MT-01");
        var ap = await db.AddApAsync(tower, " 172.16.10.5 ");
        var client = await db.AddClientAsync("أحمد سطّاح", deviceId: device);
        var cpe = await db.AddCpeAsync(client, ap, signal: -68);

        var sectorCard = await db.AddRadioAsync("برج — قطاع ١", towerId: tower,
            ip: "172.16.10.5", status: "Online", configReadAt: DateTime.Now.AddMinutes(-2));
        var roofCard = await db.AddRadioAsync("سطح أحمد — Rocket", clientId: client,
            ip: "192.168.1.20", status: "Unreachable");

        var report = await ReportAsync(db, tower);

        Assert.Equal(2, report.Radios.Count);

        var sector = report.Radios.Single(r => r.Id == sectorCard);
        var roof = report.Radios.Single(r => r.Id == roofCard);

        // المرسلُ ملكُ البرج، والمستقبلُ ملكُ صاحبِ السطح: المالكُ يُقرأ من البطاقة
        // نفسها، فلا تُختلق نسبةٌ ثانية تنحرف عن الجرد.
        Assert.Equal("Tower", sector.Owner);
        Assert.Null(sector.ClientId);
        Assert.Equal("Client", roof.Owner);
        Assert.Equal(client, roof.ClientId);
        Assert.Equal("أحمد سطّاح", roof.ClientName);

        // قراءةٌ قبل دقيقتين حيّةٌ؛ بطاقةٌ لم تُقرأ قطّ ليست حالةَ الآن ولو بدت أرقاماً.
        Assert.False(sector.IsStale);
        Assert.True(roof.IsStale);

        // مطابقةُ الجردِ بالبطاقة بلا عمود رابطة: العنوانُ نفسه داخل البرج نفسه.
        Assert.Equal(sectorCard, Assert.Single(report.AccessPoints).RadioDeviceId);
        // وجهازُ المشترك يُطابَق بصاحبه، ويُعرف راوترُه لأن فصلَ الجلسة يُوجَّه إليه وحده.
        var cpeRow = Assert.Single(report.Cpes);
        Assert.Equal(cpe, cpeRow.Id);
        Assert.Equal(roofCard, cpeRow.RadioDeviceId);
        Assert.Equal(device, cpeRow.ServerId);

        Assert.Equal(2, report.Summary.RadioCount);
        Assert.Equal(1, report.Summary.RadiosOnline);

        Assert.Contains(report.Health.Issues,
            i => i.Severity == "warning" && OrdinalText.In("سطح أحمد — Rocket", i.Message));
        Assert.Contains(report.Health.Issues, i => OrdinalText.In("بلا قراءة حيّة", i.Message));
    }

    [MySqlFact]
    public async Task Report_TurnsADeniedCardIntoAnErrorAnyoneCanActOn()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج صحنايا");
        await db.AddRadioAsync("برج صحنايا — Backhaul", towerId: tower,
            ip: "172.16.20.9", status: "Rejected");

        var report = await ReportAsync(db, tower);

        // الرفضُ ليس عطلَ جهازٍ بل بياناتِ دخولٍ بليت؛ الرسالةُ تقول ذلك باسم البطاقة
        // وعنوانها، وإلا دار الفني بين الراوتر والبرج وهو يبحث عن مستخدمٍ وكلمة مرور.
        var issue = Assert.Single(report.Health.Issues,
            i => i.Severity == "error" && OrdinalText.In("رُفض الدخول إليها", i.Message));
        OrdinalText.Has("برج صحنايا — Backhaul", issue.Message);
        OrdinalText.Has("172.16.20.9", issue.Message);
        Assert.True(report.Health.Errors >= 1);
    }

    [MySqlFact]
    public async Task Report_SaysOutLoudWhenInventoryHasNoReachableRegister()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج بلا سجل");
        await db.AddApAsync(tower, "172.16.30.5");

        // لا مشتركين هنا، فلا قائمةَ معرّفات تُبنى: المسارُ يجب أن يمرّ بلا رحلةٍ
        // تحمل `IN ()`، وأن يقول للناظر إن الجردَ يصف العلَب ولا أحد يتحكم بها.
        var report = await ReportAsync(db, tower);

        Assert.Empty(report.Radios);
        Assert.Equal(0, report.Summary.RadioCount);
        Assert.Contains(report.Health.Issues, i => OrdinalText.In("لا بطاقة وصول (راديو) مسجّلة", i.Message));
    }

    [MySqlFact]
    public async Task Report_KeepsAnotherTowersCardsOutOfThisTower()
    {
        await using var db = await TowerDb.CreateAsync();
        var here = await db.AddTowerAsync("برج المزة");
        var there = await db.AddTowerAsync("برج قاسيون");

        var hereAp = await db.AddApAsync(here, "172.16.90.5");
        var thereAp = await db.AddApAsync(there, "172.16.90.5");
        var thereClient = await db.AddClientAsync("سامر قاسيون");
        await db.AddCpeAsync(thereClient, thereAp, signal: -55);

        var mine = await db.AddRadioAsync("المزة — قطاع ٢", towerId: here, ip: "172.16.11.5");
        var theirs = await db.AddRadioAsync("قاسيون — قطاع ١", towerId: there, ip: "172.16.90.5");
        var theirsAtRoof = await db.AddRadioAsync("سطح سامر", clientId: thereClient, ip: "10.40.4.9");

        var report = await ReportAsync(db, here);

        // البرجُ لا يرى إلا نفسه: بطاقةُ برجٍ آخر ولا بطاقةُ مشتركٍ يخدمه غيرُه.
        var radio = Assert.Single(report.Radios);
        Assert.Equal(mine, radio.Id);
        Assert.DoesNotContain(report.Radios, r => r.Id == theirs || r.Id == theirsAtRoof);

        // عنوانُ نقطة وصول المزة يطابق بطاقةَ قاسيون رقمياً — والمطابقةُ داخل البرج
        // نفسه: علبةُ برجٍ لا تُنسَب لبرجٍ آخر لأن IPٍ تكرّر في الميدان.
        Assert.Equal(hereAp, Assert.Single(report.AccessPoints).Id);
        Assert.Null(Assert.Single(report.AccessPoints).RadioDeviceId);
    }

    [MySqlFact]
    public async Task Board_CountsCardsOnTheTowerAndCardsAtItsSubscribers()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج جرمانا");
        var ap = await db.AddApAsync(tower, "172.16.40.5");
        var client = await db.AddClientAsync("رامي جرمانا");
        await db.AddCpeAsync(client, ap, signal: -61);

        await db.AddRadioAsync("جرمانا — مرسل", towerId: tower, status: "Online");
        await db.AddRadioAsync("جرمانا — مستقبل رامي", clientId: client, status: "Unknown");
        await db.AddRadioAsync("مستقبلٌ في الهواء", status: "Online");

        var row = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);

        // عدُّ اللوحة يمشي مع التقرير حرفياً: ما يُعَدّ في السطر يظهر في الصفحة،
        // وبطاقةٌ بلا برجٍ وبلا صاحبٍ لا تُنسب إلى أحد.
        Assert.Equal(2, row.RadioCount);
        Assert.Equal(1, row.RadiosOnline);
    }

    [MySqlFact]
    public async Task Board_ARouterNobodyProbed_IsNotSoldAsOffline()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برجٌ لم يأتِهِ قياسٌ");
        await db.AddRouterAsync(tower, status: "Unknown", lastSeenAt: null);

        var row = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);

        // «أوفلاين» خبرٌ يرسلُ فنّيّاً إلى طريقٍ مقطوعٍ؛ بطاقةٌ لم تُفتَحْ مرّةً
        // لا تملكُ هذا الخبرَ، فالصادقُ وحدَهُ أنَّ الحكمَ لم يُقرأْ بعدُ.
        Assert.Equal("Unknown", row.Status);
        Assert.False(row.TelemetryEverRead);
        Assert.Equal(1, row.RouterCount);
        Assert.Equal(0, row.RoutersOnline);
        var router = Assert.Single((await ReportAsync(db, tower)).Routers);
        Assert.Equal("Unknown", router.Status);
        Assert.Null(router.LastSeenAt);
        Assert.Null(router.DeviceOnline);
        Assert.True(router.IsStale);
    }

    [MySqlFact]
    public async Task Board_LegacyOfflineIsUnreachableNotProofOfPhysicalOutage()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برجٌ قُرِئَ فوُجِدَ صامتاً");
        await db.AddRouterAsync(tower, status: "Offline", lastSeenAt: DateTime.Now);

        var row = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);

        // الحكم القديم لا يثبت انقطاعاً فعلياً لمجرد صمت SNMP.
        Assert.Equal("Unreachable", row.Status);
        Assert.True(row.TelemetryEverRead);
    }

    [MySqlFact]
    public async Task Board_AReadThatRanButCouldNotTell_IsStillUnread()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برجٌ فُحصَ ولم يُدرَكْ");
        await db.AddRouterAsync(tower, status: "Unknown", lastSeenAt: DateTime.Now.AddMinutes(-3));

        var row = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);

        // زمنٌ حديثٌ لا يصنعُ حكماً: الجولةُ جرى بها الزمنُ لا الجهازُ، فاللوحةُ
        // تقولُ «لم تُقرأَ» ولا تجعلُ الفحصَ الذي لم يُنتجْ خبراً خبراً.
        Assert.Equal("Unknown", row.Status);
        Assert.False(row.TelemetryEverRead);
        Assert.True(row.StaleTelemetry);
    }

    [MySqlFact]
    public async Task BoardAndReport_UseFreshApiSuccessAndKeepSnmpMetricsStale()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج له وصول API");
        var checkedAt = DateTime.Now.AddMinutes(-1);
        await AddReadingAsync(db, tower, "Offline", DateTime.Now.AddHours(-1), true, checkedAt);

        var board = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);
        var report = await ReportAsync(db, tower);
        var router = Assert.Single(report.Routers);

        Assert.Equal("Online", board.Status);
        Assert.Equal(1, board.RoutersOnline);
        Assert.True(board.StaleTelemetry);
        Assert.True(board.TelemetryEverRead);
        Assert.Equal(1, report.Summary.RoutersOnline);
        Assert.Equal("Online", router.Status);
        Assert.Equal("API", router.StatusSource);
        Assert.True(router.IsStale);
        Assert.False(router.ReachabilityIsStale);
        Assert.True(router.DeviceOnline);
        Assert.False(router.DeviceIsStale);
        Assert.Equal(router.DeviceLastCheckedAt, router.LastSeenAt);
        Assert.Equal(96d, router.CpuLoadPercent);
        Assert.Equal(92d, router.MemoryUsedPercent);
        Assert.Equal(12, router.ActiveSessions);
        Assert.Contains(report.Health.Issues, i => OrdinalText.In("مقاييس SNMP", i.Message));
        Assert.DoesNotContain(report.Health.Issues, i => i.Severity == "error"
            || OrdinalText.In("قرب التشبّع", i.Message) || OrdinalText.In("ذاكرة", i.Message));
    }

    [MySqlFact]
    public async Task BoardAndReport_ExpireBothPositiveAndNegativeReadings()
    {
        await using var db = await TowerDb.CreateAsync();
        foreach (var status in new[] { "Online", "Offline", "Unreachable", "ApiOnline" })
        {
            var tower = await db.AddTowerAsync("برج بقياس قديم " + status);
            await AddReadingAsync(db, tower, status, DateTime.Now.AddHours(-1),
                status != "Offline", DateTime.Now.AddHours(-2));

            var board = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);
            var report = await ReportAsync(db, tower);
            var router = Assert.Single(report.Routers);

            Assert.Equal("Unknown", board.Status);
            Assert.Equal(0, board.RoutersOnline);
            Assert.True(board.StaleTelemetry);
            Assert.Equal("Unknown", router.Status);
            Assert.Equal(0, report.Summary.RoutersOnline);
            Assert.True(router.ReachabilityIsStale);
            Assert.True(router.IsStale);
            Assert.True(router.DeviceIsStale);
            Assert.Null(router.DeviceOnline);
            Assert.Equal(96d, router.CpuLoadPercent);
            Assert.DoesNotContain(report.Health.Issues, i => i.Severity == "error"
                || OrdinalText.In("قرب التشبّع", i.Message));
        }
    }

    [MySqlFact]
    public async Task BoardAndReport_DoNotCountDisabledDevicesAsOnline()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برج جهازه معطّل");
        await AddReadingAsync(db, tower, "Online", DateTime.Now.AddMinutes(-1),
            true, DateTime.Now.AddMinutes(-1), enabled: false);

        var board = Assert.Single(await BoardAsync(db), r => r.Tower.Id == tower);
        var report = await ReportAsync(db, tower);
        var router = Assert.Single(report.Routers);

        Assert.Equal("Disabled", board.Status);
        Assert.Equal(0, board.RoutersOnline);
        Assert.Equal("Disabled", router.Status);
        Assert.Equal(0, report.Summary.RoutersOnline);
        Assert.False(router.DeviceEnabled);
        Assert.Null(router.DeviceOnline);
        Assert.True(router.IsStale);
    }

    private static async Task AddReadingAsync(TowerDb db, int tower, string status,
        DateTime seenAt, bool apiOnline, DateTime checkedAt, bool enabled = true)
    {
        var deviceId = await db.AddDeviceAsync("جهاز اختبار الوصول");
        var routerId = await db.AddRouterAsync(tower, status, seenAt);
        await using var context = db.CreateContext();
        var device = await context.MikroTikDevices.SingleAsync(d => d.Id == deviceId);
        device.IsOnline = apiOnline;
        device.LastCheckedAt = checkedAt;
        device.IsEnabled = enabled;
        var router = await context.NasRouters.SingleAsync(r => r.Id == routerId);
        router.MikroTikDeviceId = deviceId;
        router.CpuLoadPercent = 96;
        router.MemoryUsedPercent = 92;
        router.UptimeSeconds = 500;
        router.ActiveSessions = 12;
        await context.SaveChangesAsync();
    }

    // «تلمتريةٌ قديمةٌ» بلا عمرٍ لا تحملُ قراراً: أربعةُ أيامٍ غيرُ ستَّ عشرةَ دقيقةً،
    // والفارقُ بينهما يُرسِلُ فنّيّاً إلى برجٍ أو يُبقيهِ في مكانِه. اللوحةُ كانت
    // تُعطيَ نعم/لا وتتركُ القارئَ يخمِنُ كم مضى على آخرِ إجابةٍ فعليةٍ.
    [MySqlFact]
    public async Task Board_SaysHowOldTheLastRealReadingIsAndStaysSilentWhenNobodyAnswered()
    {
        await using var db = await TowerDb.CreateAsync();
        var quiet = await db.AddTowerAsync("برجٌ من قبلُ");
        var seenAt = DateTime.Now.AddHours(-2);
        await db.AddRouterAsync(quiet, "Online", seenAt);

        var answering = await db.AddTowerAsync("برجٌ يُجيبُ الآنَ");
        await db.AddRouterAsync(answering, "Online", DateTime.Now.AddMinutes(-1));

        var unread = await db.AddTowerAsync("برجٌ لم يُسألْ");
        await db.AddRouterAsync(unread, "Unknown", null);

        var rows = await BoardAsync(db);

        var old = Assert.Single(rows, r => r.Tower.Id == quiet);
        Assert.True(old.StaleTelemetry);
        Assert.NotNull(old.TelemetryAt);
        Assert.InRange(old.TelemetryAt!.Value, seenAt.AddSeconds(-5), seenAt.AddSeconds(5));
        Assert.InRange(old.TelemetryAgeMinutes!.Value, 119, 121);
        Assert.Equal("NAS", old.TelemetrySource);
        // قياسٌ بائتٌ لا يملكُ خبرَ الآنَ، فالحالةُ تبقى «لا أعرفَ» وإن وجدَ وقتٌ.
        Assert.Equal("Unknown", old.TelemetryState);

        var live = Assert.Single(rows, r => r.Tower.Id == answering);
        Assert.Equal("Online", live.TelemetryState);
        Assert.InRange(live.TelemetryAgeMinutes!.Value, 0, 1);

        var silent = Assert.Single(rows, r => r.Tower.Id == unread);
        Assert.Null(silent.TelemetryAt);
        Assert.Null(silent.TelemetryAgeMinutes);
        Assert.Equal("None", silent.TelemetrySource);
        Assert.Equal("Unknown", silent.TelemetryState);
    }

    // البرجُ قد يملكُ قناتينِ تسألانِهِ: ساعةُ SNMPٍ وساعةُ APIٍ. القراءةُ التي
    // يُعمرُها البرجُ هي الأحدثُ من إجابةٍ فعليةٍ — ومنسوبةً إلى قناةِ صاحبِها،
    // لأنَّ وقتَ فحصِ APIٍ لا يصحُّ أن يظهرَ كأنَّ الراوترَ تكلَّمَ.
    [MySqlFact]
    public async Task Report_ClockIsTheNewestRealAnswerAndNamesTheChannelThatGaveIt()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برجٌ له قناتانِ");
        await db.AddRouterAsync(tower, "Online", DateTime.Now.AddMinutes(-4));
        var apiChecked = DateTime.Now.AddMinutes(-1);
        await AddReadingAsync(db, tower, "Unreachable", DateTime.Now.AddHours(-3), true, apiChecked);

        var tele = (await ReportAsync(db, tower)).Telemetry;

        Assert.Equal(2, tele.RouterCount);
        Assert.Equal(2, tele.RoutersOnline);
        Assert.Equal("Online", tele.State);
        Assert.Equal("API", tele.Source);
        Assert.NotNull(tele.LastReadingAt);
        Assert.InRange(tele.LastReadingAt!.Value, apiChecked.AddSeconds(-5), apiChecked.AddSeconds(5));
        Assert.InRange(tele.AgeMinutes!.Value, 0, 2);
        // القناتانِ أجابتا عن الوصولِ، ولا واحدةٍ منهما أعطتْ مقاييسَ حيّةً:
        // الجمعُ بينَ الحكمينِ رقمٌ واحدٌ يختصرُ نصفَ الحقيقةِ إلى نصفٍ آخرَ.
        Assert.Equal(0, tele.LiveMetricRouters);
    }

    [MySqlFact]
    public async Task Report_CarriesNoDoorKeyFromTheRadioRegister()
    {
        await using var db = await TowerDb.CreateAsync();
        var tower = await db.AddTowerAsync("برجٌ له سرّ");
        await db.AddRadioAsync("برج — مرسل", towerId: tower, ip: "172.16.50.5",
            password: "لا-يخرج-من-هنا");

        // لو مرّ عمودُ كلمةِ المرورِ داخل الـ projection لانفّذ المزوّد مُحوِّلَ
        // التشفيرِ على SQL وسقط القيدُ كلُّه؛ فمجرّدُ نجاح القراءة إثباتٌ بأنّه لم يُلمَس.
        var report = await ReportAsync(db, tower);
        var radio = Assert.Single(report.Radios);

        // في القاعدة: مخفّرٌ لا نصٌّ. في الردّ: لا اسمه ولا قيمته.
        var raw = await db.ReadRawPasswordAsync(radio.Id);
        Assert.NotNull(raw);
        Assert.StartsWith(SecretProtector.Prefix, raw!);
        OrdinalText.Lacks("لا-يخرج-من-هنا", raw!);

        var leaky = typeof(TowerRadioDto).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase)
                     || p.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase)
                     || p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Name)
            .ToList();
        Assert.Empty(leaky);

        // لا قيمةَ نصّيّةٍ في البطاقة المقروءة تحمل السرّ، ولو تحت اسمٍ آخر.
        foreach (var value in StringsOf(radio))
            OrdinalText.Lacks("لا-يخرج-من-هنا", value);
    }

    private static IEnumerable<string> StringsOf(TowerRadioDto radio) =>
        typeof(TowerRadioDto).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string))
            .Select(p => (string?)p.GetValue(radio))
            .Where(v => v != null)!;

    private static async Task<TowerReportDto> ReportAsync(TowerDb db, int towerId)
    {
        await using var context = db.CreateContext();
        return await new TowerReportService(context).GetReport(towerId);
    }

    private static async Task<List<TowerBoardRowDto>> BoardAsync(TowerDb db)
    {
        await using var context = db.CreateContext();
        return await new TowerReportService(context).GetBoard();
    }

    private sealed class TowerDb : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private TowerDb(string adminConnectionString, string databaseName, string connectionString,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            ConnectionString = connectionString;
            Options = options;
            Secrets = secrets;
        }

        public string ConnectionString { get; }
        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<TowerDb> CreateAsync()
        {
            var serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var adminBuilder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = "" };
            var databaseName = $"shamstc_tower_test_{Guid.NewGuid():N}";

            await using var admin = new MySqlConnection(adminBuilder.ToString());
            await admin.OpenAsync();
            await ExecuteAsync(admin,
                $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");

            var builder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = databaseName };
            var connectionString = builder.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                .Options;
            var secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
            var database = new TowerDb(adminBuilder.ToString(), databaseName, connectionString, options, secrets);

            try
            {
                await using var context = database.CreateContext();
                await context.Database.EnsureCreatedAsync();
                return database;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public async Task<int> AddTowerAsync(string name)
        {
            await using var context = CreateContext();
            var tower = new TowerSite
            {
                Name = name,
                Code = $"TW-{Guid.NewGuid():N}"[..12],
                Region = "ريف دمشق",
                IsActive = true,
                CreatedAt = DateTime.Now
            };
            context.TowerSites.Add(tower);
            await context.SaveChangesAsync();
            return tower.Id;
        }

        public async Task<int> AddApAsync(int towerId, string managementIp)
        {
            await using var context = CreateContext();
            var ap = new AccessPoint
            {
                Name = "نقطة وصول",
                TowerSiteId = towerId,
                ManagementIp = managementIp,
                Status = "Online",
                LastSeenAt = DateTime.Now,
                CreatedAt = DateTime.Now
            };
            context.AccessPoints.Add(ap);
            await context.SaveChangesAsync();
            return ap.Id;
        }

        public async Task<int> AddRouterAsync(int towerId, string status, DateTime? lastSeenAt)
        {
            await using var context = CreateContext();
            var router = new NasRouter
            {
                Name = "راوتر البرج",
                TowerSiteId = towerId,
                Status = status,
                LastSeenAt = lastSeenAt,
                CreatedAt = DateTime.Now
            };
            context.NasRouters.Add(router);
            await context.SaveChangesAsync();
            return router.Id;
        }

        public async Task<int> AddDeviceAsync(string name)
        {
            await using var context = CreateContext();
            var device = new MikroTikDevice
            {
                Name = name,
                Region = "ريف دمشق",
                IpAddress = "10.200.0.9",
                IsEnabled = true,
                CreatedAt = DateTime.Now
            };
            context.MikroTikDevices.Add(device);
            await context.SaveChangesAsync();
            return device.Id;
        }

        public async Task<int> AddClientAsync(string fullName, int? deviceId = null)
        {
            await using var context = CreateContext();
            var client = new Client
            {
                Username = $"c-{Guid.NewGuid():N}"[..16],
                FullName = fullName,
                Password = "not-a-real-hash",
                Status = "Active",
                MikroTikServerId = deviceId,
                CreatedAt = DateTime.Now
            };
            context.Clients.Add(client);
            await context.SaveChangesAsync();
            return client.Id;
        }

        public async Task<int> AddCpeAsync(int clientId, int apId, double? signal)
        {
            await using var context = CreateContext();
            var cpe = new SubscriberCpe
            {
                ClientId = clientId,
                AccessPointId = apId,
                Model = "Rocket M",
                Status = "Online",
                SignalLevel = signal,
                LastSeenAt = DateTime.Now,
                InstalledAt = DateTime.Today.AddMonths(-2),
                CreatedAt = DateTime.Now
            };
            context.SubscriberCpes.Add(cpe);
            await context.SaveChangesAsync();
            return cpe.Id;
        }

        public async Task<int> AddRadioAsync(string name, int? towerId = null, int? clientId = null,
            string? ip = null, string status = "Unknown", DateTime? configReadAt = null,
            string? password = null)
        {
            await using var context = CreateContext();
            var radio = new RadioDevice
            {
                Name = name,
                Vendor = "Ubiquiti",
                Role = towerId != null ? "Transmitter" : "Receiver",
                Kind = towerId != null ? "Sector" : "CPE",
                ManagementIp = ip,
                Port = 443,
                Username = "reader",
                Password = password,
                TowerSiteId = towerId,
                ClientId = clientId,
                Status = status,
                LastSeenAt = configReadAt,
                ConfigReadAt = configReadAt,
                CreatedAt = DateTime.Now
            };
            context.RadioDevices.Add(radio);
            await context.SaveChangesAsync();
            return radio.Id;
        }

        /// <summary>
        /// القراءةُ بـ SQL خام: ما استقرّ في العمود فعلاً، لا ما فكّه المُحوِّل. اسمُ
        /// الجدولِ والعمودِ يُؤخذان من النموذج نفسه حتى لا يكذب الاختبارُ إن تغيّرا.
        /// </summary>
        public async Task<string?> ReadRawPasswordAsync(int radioId)
        {
            string table, column;
            await using (var probe = CreateContext())
            {
                var entity = probe.Model.FindEntityType(typeof(RadioDevice))!;
                table = entity.GetTableName()!;
                column = entity.FindProperty(nameof(RadioDevice.Password))!.GetColumnName()!;
            }

            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                $"SELECT `{column}` FROM `{table}` WHERE `Id` = @id", connection);
            command.Parameters.AddWithValue("@id", radioId);
            return (await command.ExecuteScalarAsync()) as string;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL tower-radio tests.";
        }
    }
}
