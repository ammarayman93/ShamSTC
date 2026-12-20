using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// سقفُ الوقتِ في الجولةِ الشاملة: علبةٌ صامتةٌ واحدةٌ لا يجوزُ أن تُعلّقَ الشاشةَ حتى
/// يُبطِلَها الموظف، ولا يجوزُ في الوقتِ نفسِهِ أن يُكتبَ إلغاءُ طلبِ الموظفِ عطلاً في
/// بطاقةٍ حيّة. السقفُ هنا هو «مهلةُ الوصلةِ + ثلاثِ ثوانٍ» نفسُها التي يضعُها الجامعُ
/// منذ كانَ انتظارٌ بلا ختمٍ أخباراً كاذبةً في سجلِّ الانقطاع.
///
/// القياسُ على قاعدةٍ رميٍّ لا على نصِّ المصدر: التحويلُ إلى «عطلِ وصلةٍ» هو ما يجعلُ
/// القاطعَ يتذكّر، وذلكَ سلوكٌ لا يُثبَتُ إلا بتنفيذِ سلوكٍ.
/// </summary>
public sealed class RadioRefreshDeadlineTests
{
    private const int TimeoutSeconds = 2;
    private const int GraceSeconds = 3;
    private const int BudgetSeconds = TimeoutSeconds + GraceSeconds;

    private static IConfiguration Config(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string>
        {
            ["Radio:TimeoutSeconds"] = TimeoutSeconds.ToString(),
            ["Radio:MaxParallelReads"] = "4",
            ["MikroTik:FailThreshold"] = "1",
            ["MikroTik:BreakSeconds"] = "600",
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static AuditService Audit(AppDbContext context) =>
        new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

    private static RadioControlService Service(AppDbContext context, RouterCircuitBreaker breaker) =>
        new(context, Audit(context), Config(), breaker, NullLogger<RadioControlService>.Instance,
            new IRadioDriver[] { new QuickDriver(), new SilentDriver() });

    // =========================================================
    // السقفُ نفسُهُ في المسارين
    // =========================================================

    [Fact]
    public void BothSweepPathsCutEveryBoxAtTheSameDeadline()
    {
        var body = System.IO.File.ReadAllText(RepoFile("Services", "RadioControlService.cs"));

        // «CancelAfter(budget)» مرّةٌ لكلِّ جولةٍ تقرأُ علبة: التحديثُ الشاملُ والجامع.
        // واحدةٌ منهما فقط تعني أنَّ صمتَ العلبةِ يُحسَبُ في مسارٍ ولا يُحسَبُ في الآخر.
        var cuts = Regex.Matches(body, "deviceToken\\.CancelAfter\\(budget\\)").Count;
        Assert.True(cuts >= 2,
            $"المهلةُ لكلِّ علبةٍ موجودةٌ {cuts} مرّةٍ في المصدر، والمطلوبُ مرّتانِ على الأقلّ "
            + "(الجولةُ الشاملةُ ودورةُ الجمع).");
    }

    // =========================================================
    // العلبةُ الصامتة
    // =========================================================

    [MySqlFact]
    public async Task ASilentBoxIsCutOffAtTheDeadlineAndSaysSoOnTheCard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var breaker = new RouterCircuitBreaker(Config(), NullLogger<RouterCircuitBreaker>.Instance);

        using var ctx = db.CreateContext();
        var svc = Service(ctx, breaker);
        var live = await svc.Create(Card("مقسمُ الزبداني", "MikroTik", "10.9.1.1"));
        var dead = await svc.Create(Card("برجُ صحنايا", "Ubiquiti", "10.9.1.9"));

        var sw = Stopwatch.StartNew();
        var rows = await svc.Refresh(null, null, CancellationToken.None);
        sw.Stop();

        // الحدُّ الأعلى هو المطالبة؛ الحدُّ الأدنى يُثبتُ أنَّ السقفَ حقيقيٌّ لا أنَّ
        // العلبةَ لم تُسأل أصلاً.
        Assert.True(sw.Elapsed.TotalSeconds >= BudgetSeconds - 1,
            $"الجولةُ انتهت بعد {sw.Elapsed.TotalSeconds:0.##} ثانيةٍ قبلَ أن يبلغَ سقفُ "
            + $"{BudgetSeconds} ثانيةً — لم تُختبَرِ المهلة.");
        Assert.True(sw.Elapsed.TotalSeconds <= BudgetSeconds + 10,
            $"الجولةُ استغرقت {sw.Elapsed.TotalSeconds:0.##} ثانيةً على علبةٍ صامتةٍ واحدة، "
            + $"وسقفُها {BudgetSeconds} ثانية.");

        var deadRow = rows.Single(r => r.Id == dead.Id);
        Assert.False(deadRow.Ok);
        Assert.Equal("Unreachable", deadRow.Status);
        Assert.Contains("انتهت مهلةُ قراءةِ", deadRow.Message, StringComparison.Ordinal);
        Assert.Contains(dead.Name, deadRow.Message, StringComparison.Ordinal);
        Assert.Contains($"{BudgetSeconds} ثانية", deadRow.Message, StringComparison.Ordinal);

        var liveRow = rows.Single(r => r.Id == live.Id);
        Assert.True(liveRow.Ok);
        Assert.Equal(5745, liveRow.FrequencyMHz);

        // البطاقةُ تُحفَظُ كما رأتها الجولة: الحيّةُ بصورتها، والصامتةُ بوصفِ صمتِها.
        using var check = db.CreateContext();
        var savedDead = await check.RadioDevices.AsNoTracking().SingleAsync(d => d.Id == dead.Id);
        Assert.Equal("Unreachable", savedDead.Status);
        Assert.Contains("انتهت مهلةُ قراءةِ", savedDead.LastError, StringComparison.Ordinal);
        // «رفضٌ» تعني «صحّح البطاقة وهي حيّة»، والصمتُ يعني «البرجُ ميّت» — فلا تُخلَطَا.
        Assert.DoesNotContain("رفض", savedDead.LastError, StringComparison.Ordinal);

        var savedLive = await check.RadioDevices.AsNoTracking().SingleAsync(d => d.Id == live.Id);
        Assert.Equal("Online", savedLive.Status);
        Assert.Equal(5745, savedLive.FrequencyMHz);
        Assert.Equal(-62, savedLive.SignalDbm);
        Assert.NotNull(savedLive.ConfigReadAt);
    }

    [MySqlFact]
    public async Task ABoxThatMissedTheDeadlineIsNotKnockedOnAgainNextSweep()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var breaker = new RouterCircuitBreaker(Config(), NullLogger<RouterCircuitBreaker>.Instance);

        using var ctx = db.CreateContext();
        var svc = Service(ctx, breaker);
        await svc.Create(Card("مقسمُ الزبداني", "MikroTik", "10.9.2.1"));
        var dead = await svc.Create(Card("برجُ صحنايا", "Ubiquiti", "10.9.2.9"));

        await svc.Refresh(null, null, CancellationToken.None);

        var sw = Stopwatch.StartNew();
        var second = await svc.Refresh(null, null, CancellationToken.None);
        sw.Stop();

        // هذه هي ثمرةُ التحويلِ إلى «عطلِ وصلةٍ»: القاطعُ يتذكّر، فلا تُدفَعِ المهلةُ
        // مرّةً ثانيةً في كلِّ ضغطةِ زرّ.
        Assert.True(sw.Elapsed.TotalSeconds < BudgetSeconds,
            $"الجولةُ الثانيةُ انتظرت {sw.Elapsed.TotalSeconds:0.##} ثانيةً: القاطعُ لم يعلمْ "
            + "بصمتِ العلبة، فتُعادُ المهلةُ في كلِّ تحديث.");

        var row = second.Single(r => r.Id == dead.Id);
        Assert.False(row.Ok);
        Assert.Equal("Unreachable", row.Status);
        Assert.Contains("مستثنى مؤقتاً", row.Message, StringComparison.Ordinal);
    }

    [MySqlFact]
    public async Task ACanceledSweepIsNotWrittenUpAsADeviceFault()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var breaker = new RouterCircuitBreaker(Config(), NullLogger<RouterCircuitBreaker>.Instance);

        using var ctx = db.CreateContext();
        var svc = Service(ctx, breaker);
        var live = await svc.Create(Card("مقسمُ الزبداني", "MikroTik", "10.9.3.1"));
        var dead = await svc.Create(Card("برجُ صحنايا", "Ubiquiti", "10.9.3.9"));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => svc.Refresh(null, null, cts.Token));

        // إلغاءُ الموظفِ قرارُ شاشةٍ لا عطلُ علبة: لا صورةَ ولا وسماً في القاعدة.
        using var check = db.CreateContext();
        var saved = await check.RadioDevices.AsNoTracking()
            .Where(d => d.Id == live.Id || d.Id == dead.Id)
            .ToDictionaryAsync(d => d.Id, d => d.Status);
        Assert.Equal("Unknown", saved[live.Id]);
        Assert.Equal("Unknown", saved[dead.Id]);
        Assert.Equal(0, await check.AuditLogs.CountAsync(a => a.Action == "RadioRefresh"));
    }

    // =========================================================
    // العُدة
    // =========================================================

    private static RadioDevice Card(string name, string vendor, string ip) => new RadioDevice
    {
        Name = name,
        Vendor = vendor,
        Role = "Transmitter",
        Kind = "PtP",
        ManagementIp = ip,
        Port = 443,
        UseTls = true,
        Username = "admin",
        Password = "radio-secret"
    };

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "ISPSystem.csproj")))
            dir = System.IO.Path.GetDirectoryName(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        return System.IO.Path.Combine(new[] { dir ?? AppContext.BaseDirectory }.Concat(parts).ToArray());
    }

    /// <summary>علبةٌ تُجيبُ فوراً: الخطُّ المرجعيُّ الذي يثبتُ أنَّ السقفَ لا يلمسُ الحيّ.</summary>
    private sealed class QuickDriver : IRadioDriver
    {
        public string Name => "QuickTest";

        public bool Handles(string vendor) => vendor == "MikroTik";

        public Task<RadioSettings> ReadAsync(RadioTarget target, CancellationToken ct) =>
            Task.FromResult(new RadioSettings
            {
                RadioEnabled = true,
                FrequencyMHz = 5745,
                ChannelWidthMHz = 40,
                TxPowerDbm = 24,
                Ssid = "SHAM-TEST",
                SignalDbm = -62,
                NoiseDbm = -96,
                SnrDb = 34,
                ConnectedClients = 7,
                Firmware = "8.7.2",
                UptimeSeconds = 3600
            });

        public Task<RadioSettings> ApplyAsync(RadioTarget target, RadioSettings desired, CancellationToken ct)
            => ReadAsync(target, ct);

        public Task<RadioSettings> SetRadioEnabledAsync(RadioTarget target, bool enabled, CancellationToken ct)
            => ReadAsync(target, ct);
    }

    /// <summary>علبةٌ صامتةٌ تماماً: لا تنهي الوصلة، بل تنتظرُ مَن يقفلُها لها.</summary>
    private sealed class SilentDriver : IRadioDriver
    {
        public string Name => "SilentTest";

        public bool Handles(string vendor) => vendor == "Ubiquiti";

        public async Task<RadioSettings> ReadAsync(RadioTarget target, CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new RadioSettings();
        }

        public Task<RadioSettings> ApplyAsync(RadioTarget target, RadioSettings desired, CancellationToken ct)
            => ReadAsync(target, ct);

        public Task<RadioSettings> SetRadioEnabledAsync(RadioTarget target, bool enabled, CancellationToken ct)
            => ReadAsync(target, ct);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL radio deadline tests.";
        }
    }
}
