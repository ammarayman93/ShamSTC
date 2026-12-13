using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بطاقةُ المايكروتيك كانت تُخضَرُّ وتُحمَرُّ بغيرِ سؤالٍ أحد: عاملُ التلمتريةِ يقرعُ البابَ 161
/// بـSNMP كلَ خمسٍ وأربعينَ ثانية، فإن سكَتَ جعلَ البطاقةَ «غيرَ متصل» ولو كانَ الراوترُ حيّاً
/// يُقرأُ من API، فإن أجابَ جعلَها «متصل» ولو كانَ منفذُ API مغلقاً أو السرُّ باطلاً. والعنوانُ
/// الذي يسبرُهُ هذا العاملُ ليس بالضرورةِ عنوانَ البطاقةِ: هوَ عنوانُ الـNAS في البرج. فاللوحةُ
/// تكذبُ بلسانِ بروتوكولٍ مجاور، والمشغّلُ يهرعُ ليُصلِحَ وصلةً سليمةً لأنَّ بطاقةً خضراءَ صارت
/// حمراءَ بينَ نظرتين. لذلكَ يُقاسُ هُنا ثلاثةُ أضلاعٍ: شيفرةٌ لا تُطيلُ يدَ السبرِ على حُكمِ
/// البطاقةِ، وقاعدةٌ بدورةِ سكونٍ حقيقيةٍ تُثبتُ أنَّ الخضراءَ بقيتْ خضراء، وواجهةٌ لا تروي
/// «غيرَ متصل» لبطاقةٍ لم يَسألْها فحصٌ قطّ.
/// </summary>
public sealed class TelemetryCardAuthorityTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public TelemetryCardAuthorityTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_card_authority_{Guid.NewGuid():N}";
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

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var context = new AppDbContext(_options!, _secrets!);
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [Fact]
    public void TelemetryWorkerNeverTouchesTheCardVerdict()
    {
        // لا ضلعَ في البطاقةِ لسطرٍ من SNMP: لو عادَ العاملُ وكتبَ «Offline» لأنَّ 161 سكَت،
        // لعادتِ اللوحةُ تكذبُ كلَ دورةٍ بلسانِ بروتوكولٍ لا يسألُ راوترَها.
        var code = StripCommentLines(Source("Services", "TowerTelemetryWorker.cs"));
        var offenders = new List<string>();

        foreach (Match hit in Regex.Matches(code,
                     @"\.MikroTikDevice\s*\??\.\s*(?<field>IsOnline|Status|LastCheckedAt|LastError)\s*=(?!=)"))
        {
            var line = code[..hit.Index].Count(c => c == '\n') + 1;
            offenders.Add($"{line} {hit.Value.Trim()}");
        }

        Assert.True(offenders.Count == 0,
            "عاملُ التلمتريةِ يحكمُ على بطاقةِ المايكروتيك من SNMP — والفحصُ هوَ صاحبُ الحُكم:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheApiProbeIsTheOnlyAuthorOfTheCardsBinaryVerdict()
    {
        // «متصل/غيرَ متصل» قرارٌ واحدٌ في الشيفرةِ كلِّها: ما طرَقَ بابَ API هوَ الذي يقولُ
        // هلِ انفتح. ولا يُقاسُ «LastError» هنا لأنَّ جهازَ الراديوِ يحملُ عموداً بهذا الاسمِ
        // من جدولِهِ هو؛ والمقيسُ اثرُ البطاقةِ نفسِها: حُكمُها ووقتُ سؤالِها ومسارُها عبرَ الربط.
        var offenders = new List<string>();
        foreach (var file in SourceFiles())
        {
            var relative = Relative(file);
            if (string.Equals(relative, "Services/MikroTikDeviceService.cs", StringComparison.OrdinalIgnoreCase))
                continue;
            // بطاقةُ جهازِ البصمةِ ليست بطاقةَ مايكروتيك: كاتبُ حُكمِها هوَ عاملُ السحبِ الذي
            // قرعَ 4370 فعلاً وأبلغَ بنتيجةِ قرعِه، لا عاملُ SNMP ولا لوحةٌ تُخمِّن. تُستثنى
            // البوابةُ وحدَها، ويبقى الحارسُ على كلِّ مسارٍ آخرَ يكتبُ «متصل/غير متصل».
            if (string.Equals(relative, "Controllers/HrIngestController.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            var code = StripCommentLines(File.ReadAllText(file));
            var patterns = new[]
            {
                @"\.(IsOnline|LastCheckedAt)\s*=(?!=)",
                @"\.MikroTikDevice\s*\??\.\s*(IsOnline|Status|LastCheckedAt|LastError)\s*=(?!=)",
            };
            foreach (var pattern in patterns)
            {
                foreach (Match hit in Regex.Matches(code, pattern))
                {
                    var line = code[..hit.Index].Count(c => c == '\n') + 1;
                    offenders.Add($"{relative}:{line} {hit.Value.Trim()}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "بطاقةٌ تغيّرَ حُكمَها بغيرُ فحصِ API — فالحالةُ شهادةٌ على بابٍ لم يُطرَق:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void TheProbeStillSpeaksForTheCardThroughTheApi()
    {
        // الحارسُ بلا ضلعٍ ثانٍ: إن صَمتَ الفحصُ عن كتابةِ الحالةِ فالحارسُ الأولُ صارَ وهمّاً
        // والبطاقةُ لا تتحرّكُ أبداً. هذا السطرُ يمنعُ «إصلاحاً» يكتفي بنزعِ يدِ العاملِ.
        var probe = Source("Services", "MikroTikDeviceService.cs");
        Assert.Contains("_mikroTik.TestConnectionAsync(device)", probe);
        Assert.Contains("device.IsOnline = true;", probe);
        Assert.Contains("device.IsOnline = false;", probe);

        // والمُولَّدُ حديثاً «Unknown» لا «Offline»: لم يُسألْ بعدُ، فلا يُعرضُ ساقطاً.
        Assert.Contains("device.Status = \"Unknown\";", probe);
    }

    [Fact]
    public void TheWorkerStillSpeaksForItsOwnRouterRow()
    {
        // الحكم على NAS يبقى مستقلاً، ولا تتحول مهلة SNMP إلى دليل انقطاع خدمة.
        var code = StripCommentLines(Source("Services", "TowerTelemetryWorker.cs"));
        Assert.DoesNotContain("router.Status = \"Offline\";", code);
        Assert.Contains("probe.Asked ? \"Unreachable\" : \"Unknown\"", code);
        Assert.Contains("router.LastSeenAt = DateTime.Now;", code);
        Assert.Contains("router.Status = TowerRouterStatus.ApiOnline;", code);
        Assert.DoesNotContain("DeviceType = \"NasRouter\"", code);
    }

    [Fact]
    public void ACardsNeverAskedIsNotShownAsDead()
    {
        // البطاقةُ التي لم يفتحْ أحدٌ عليها جلسةَ API لا تُروى «غيرَ متصل»: ذاك جوابُ فحصٍ
        // سألَ فردَّ بالرفض، أمَّا هذهِ فلم تُسأل. وُقيلَ ساقطةٌ هرَبَ المشغّلُ لوصلةٍ سليمة.
        // والوسامُ محايدٌ لا أحمرُ، ومشروطٌ بوقتِ الفحصِ لا بالحالةِ الافتراضيةِ وحدَها —
        // وإلا صارَ كلُّ «Unknown» أخضرَ. والترتيبُ يُقاسُ على الشيفرةِ لا على التعليقِ:
        // «لم يُفحص» لا بدَّ أن يسبقَ الوسامَ الأحمرَ وإلا لم يَرَهُ ناظرٌ.
        var board = Source("frontend", "src", "pages", "MikroTikDevices.tsx");
        var neutral = board.IndexOf("label=\"لم يُفحص\"", StringComparison.Ordinal);
        var dead = board.IndexOf("label=\"غير متصل\"", StringComparison.Ordinal);
        Assert.True(neutral > 0, "لا حالةَ «لم يُفحص» في لوحةِ الأجهزةِ — فالبطاقةُ الصامتةُ ساقطة.");
        Assert.True(neutral < dead, "«لم يُفحص» بعدَ «غيرَ متصل» فلا يراهُ أحدٌ.");
        Assert.Matches(@"!\s*d\.lastCheckedAt", board[..neutral]);
    }

    [MySqlFact]
    public async Task ASilentSnmpCycleLeavesTheCardVerdictAlone()
    {
        // الضلعُ العمليُّ: بطاقةٌ قالَ فحصُ API عنها «متصل» يجلسُ فوقَها سطرُ NAS يسبرُهُ العاملُ.
        // سكَتَ البرجُ على 161 — وهوَ هنا صامتٌ يقيناً — فحدّثَ سطرَهُ هوَ، ولم تمسسِ البطاقةُ.
        var probeTime = DateTime.Now.AddHours(-1);
        probeTime = new DateTime(probeTime.Ticks - probeTime.Ticks % TimeSpan.TicksPerSecond);

        var id = await SeedAsync(probeTime);

        var silence = await new SnmpClient(1, retries: 0)
            .GetAsync("127.0.0.1", "public", new[] { SnmpClient.OidSysUpTime });
        Assert.True(silence.Count == 0, "لم يجدُ الاختبارُ صمتاً على 161: SNMP حيٌّ هنا، فالفرعُ لا يُقاس.");

        var worker = new TowerTelemetryWorker(
            new OneContextScopeFactory(NewContext()),
            Options.Create(new TelemetryOptions
            {
                SnmpTimeoutMs = 1,
                PollCpeEveryCycles = 0,
                PollSessionsEveryCycles = 0
            }),
            NullLogger<TowerTelemetryWorker>.Instance);

        await worker.PollOnceAsync(CancellationToken.None);

        await using var reader = NewContext();
        var card = await reader.MikroTikDevices.AsNoTracking().SingleAsync(d => d.Id == id);
        Assert.True(card.IsOnline, "بطاقةٌ حيّةٌ احمرّتْ لأنَّ SNMP لم يُجبْ.");
        Assert.Equal("Online", card.Status);
        Assert.Equal(probeTime, card.LastCheckedAt);
        Assert.Null(card.LastError);
        Assert.Equal("HAM_ViLAT", card.RouterIdentity);

        // وسطرُ NAS نفسِهِ تغيّرُ في الدورةِ نفسِها: الحراسةُ على البطاقةِ لا على العامل.
        var row = await reader.NasRouters.AsNoTracking().SingleAsync(n => n.MikroTikDeviceId == id);
        Assert.Equal("Unreachable", row.Status);
        Assert.Null(row.LastSeenAt);
    }

    private async Task<int> SeedAsync(DateTime probeTime)
    {
        await using var context = NewContext();
        var device = new MikroTikDevice
        {
            Name = "Ham_vilat",
            Region = "Damascus",
            IpAddress = "10.200.0.3",
            VpnIp = "10.200.0.3",
            Username = "admin",
            Password = "unused-in-test",
            ServerMode = "PPPoE",
            IsEnabled = true,
            IsOnline = true,
            Status = "Online",
            RouterIdentity = "HAM_ViLAT",
            LastCheckedAt = probeTime
        };
        context.MikroTikDevices.Add(device);
        await context.SaveChangesAsync();

        context.NasRouters.Add(new NasRouter
        {
            Name = "Ham NAS",
            MikroTikDeviceId = device.Id,
            ManagementIp = "127.0.0.1",
            Status = "Unknown"
        });
        await context.SaveChangesAsync();
        return device.Id;
    }

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// مصنعُ نُسخٍ لا يمنحُ إلا سياقاً واحداً مملوكاً للاختبارِ: العاملُ يفتحُ «نسخةً» كلَ دورة
    /// وفي القاعدةِ الحقيقيةِ سياقٌ جديدٌ لكلِ نسخة، وهنا يبقى العملُ في سياقٍ واحدٍ حتى يُقرأَ
    /// أثرُ الدورةِ بعدَ حفظِها بلا سباقٍ على الاتصال.
    /// </summary>
    private sealed class OneContextScopeFactory : IServiceScopeFactory
    {
        private readonly IServiceProvider _provider;

        public OneContextScopeFactory(AppDbContext db)
            => _provider = new ServiceCollection().AddSingleton(db).BuildServiceProvider();

        public IServiceScope CreateScope() => new SharedScope(_provider);

        private sealed class SharedScope : IServiceScope
        {
            public SharedScope(IServiceProvider provider) => ServiceProvider = provider;
            public IServiceProvider ServiceProvider { get; }
            public void Dispose() { }
        }
    }

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    private static IEnumerable<string> SourceFiles()
        => Directory.EnumerateFiles(RepositoryRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !f.StartsWith(Path.Combine(RepositoryRoot(), "tests"), StringComparison.OrdinalIgnoreCase));

    private static string Relative(string file)
        => Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

    private static string StripCommentLines(string text)
        => string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع بجانب اختبارات ISPSystem.Tests.");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL card-authority tests.";
        }
    }
}
