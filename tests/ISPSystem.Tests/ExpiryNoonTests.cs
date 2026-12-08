using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// لحظةُ القطعِ رقمٌ في عمودٍ لا قرارٌ في النصِّ المكتوبِ: الحلقةُ تقطعُ حين `EndDate <= الآن`،
/// فمن كَتَبَ تاريخاً بلا ساعةٍ — مُنتقيُ الشاشةِ أو عمودُ «تاريخ الانتهاء» في ملفٍ — كتبَ
/// الفجرَ، فيُقطعُ المشتركَ قبلَ يومِهِ المرسومِ على البطاقةِ، وتقولُ الشاشةُ «يتبقى يومٌ»
/// وهوَ خارجُ الشبكةِ منذُ ستِّ عشرةَ ساعةٍ. الصانعُ هنا واحدٌ (<see cref="SubscriptionService.AtNoon"/>
/// وأخواتُها) لأنه إذا صارَ لكلِّ كاتبٍ حسابٌ للظهْرِ تحرّكَتِ اللحظةُ في ملفٍ وبقيتْ في آخرَ.
/// والحاجزُ يسألُ النصَّ المكتوبَ لا النيّةَ: أيُّ سطرٍ يولّدُ طابعاً من تاريخٍ عارٍ — `.Date`
/// أو `dto.EndDate` أو `ExpireDate` — فليفزَّ قبلَ أن يُكتَبَ في قاعدةٍ حيّةٍ.
/// </summary>
public sealed class ExpiryNoonTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public ExpiryNoonTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_expiry_noon_{Guid.NewGuid():N}";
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

        await using var context = Context();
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

    /// <summary>
    /// صفرُ الساعةِ وحدهُ «يومٌ بلا ساعةٍ». أما ساعةٌ كُتبت عمداً — من استيرادٍ أو من يدِ
    /// مشغّلٍ — فلا تُمَسُّ: إعادةُ كتابتِها ظهراً كذبٌ على ما رآهُ الراوترُ لحظةَ القطعِ.
    /// </summary>
    [Fact]
    public void OnlyABareDateMovesToNoon()
    {
        Assert.Equal(new DateTime(2026, 12, 20, 12, 0, 0),
            SubscriptionService.AtNoon(new DateTime(2026, 12, 20)));

        // منتصفُ الليلِ الصحيحُ (23:59:59 ليست صفرَ ساعةٍ) والظهْرُ المكتوبُ لا يُلمسانِ.
        Assert.Equal(new DateTime(2026, 12, 20, 23, 59, 0),
            SubscriptionService.AtNoon(new DateTime(2026, 12, 20, 23, 59, 0)));
        Assert.Equal(new DateTime(2026, 12, 20, 12, 0, 0),
            SubscriptionService.AtNoon(new DateTime(2026, 12, 20, 12, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 20, 8, 30, 0),
            SubscriptionService.AtNoon(new DateTime(2026, 12, 20, 8, 30, 0)));
    }

    /// <summary>
    /// الصانعتانِ القديمتانِ لا تزالانِ على الظهرِ: لو انزلقتْ إحداهما إلى `DateTime.Now`
    /// العاري عادَ القطعُ فجرَ اليومِ التالي مباشرةً، والشاشةُ تعدُّ أياماً لا ساعاتٍ.
    /// </summary>
    [Fact]
    public void TheTwoOldBuildersStillLandAtNoon()
    {
        Assert.Equal(new DateTime(2026, 12, 8, 9, 15, 0).Date.AddDays(30).AddHours(12),
            SubscriptionService.EndAtNoon(new DateTime(2026, 12, 8, 9, 15, 0), 30));

        // سطرٌ بلا أيامٍ يومٌ واحدٌ، لا صفرٌ: نهايةٌ تساوي البدايةِ قطعٌ في اللحظةِ نفسِها.
        Assert.Equal(TimeSpan.FromHours(12), SubscriptionService.EndAtNoon(DateTime.Now, 0).TimeOfDay);
        Assert.Equal(TimeSpan.FromHours(12), SubscriptionService.ExtendEndAtNoon(DateTime.Now.AddDays(5), 30).TimeOfDay);
        Assert.Equal(TimeSpan.FromHours(12), SubscriptionService.ExtendEndAtNoon(DateTime.Now.AddDays(-5), 30).TimeOfDay);
    }

    /// <summary>
    /// المرشّحُ سؤالٌ في القاعدةِ لا غربلةٌ بعدَ السحبِ: الجدولُ في الإنتاجِ ألفُ سطرٍ،
    /// ومن يقرأَهُ كلَّهُ ليتركْ صفينَ بنى لوحةً تتعثّرُ على نفسها. فليُطلَّ النصُّ المولَّدُ
    /// وليُقسْ على القاعدةِ لا على الذاكرةِ.
    /// </summary>
    [MySqlFact]
    public async Task TheMidnightFilterIsAnsweredByTheStore()
    {
        var clientId = await SeedClientAndPlanAsync();
        var today = DateTime.Now.Date;

        var bareFuture = await SeedSubscriptionAsync(clientId, today.AddDays(10));
        var barePast = await SeedSubscriptionAsync(clientId, today.AddDays(-10));
        var noonFuture = await SeedSubscriptionAsync(clientId, today.AddDays(10).AddHours(12));
        var oddFuture = await SeedSubscriptionAsync(clientId, today.AddDays(10).AddHours(23).AddMinutes(30));

        await using var context = Context();
        var predicate = SubscriptionService.EndsAtExactMidnight;

        var sql = context.Subscriptions.Where(predicate).ToQueryString();
        Assert.True(sql.Contains("WHERE", StringComparison.OrdinalIgnoreCase)
                    && sql.Contains("HOUR", StringComparison.OrdinalIgnoreCase),
            $"السؤالُ لا يصلُ إلى القاعدةِ، فيُقرأُ الجدولُ كلُّه في الذاكرةِ: {sql}");

        var midnight = await context.Subscriptions.Where(predicate)
            .Select(s => s.Id).ToListAsync();
        Assert.Equal(new[] { bareFuture, barePast }.OrderBy(x => x), midnight.OrderBy(x => x));

        // القطعُ الذي لم يحنْ بعدُ وحدَهُ قابلٌ للتحريكِ: ما مضى وقتُهُ شهادةٌ على انقطاعٍ
        // واقعٍ، وتحريكُ رقمِهِ يمدُّ خدمةً لم تُشترَ ولا يعيدُ اتصالاً مقطوعاً.
        var ahead = await context.Subscriptions.Where(predicate)
            .Where(s => s.EndDate > DateTime.Now)
            .Select(s => s.Id).ToListAsync();
        Assert.Equal(new[] { bareFuture }, ahead);

        // السطورُ ذاتُ الساعةِ المكتوبةِ لا تدخلُ السؤالَ من أصلِهِ.
        Assert.DoesNotContain(noonFuture, midnight);
        Assert.DoesNotContain(oddFuture, midnight);
    }

    /// <summary>
    /// لا كاتبَ جديداً للتاريخِ يولّدُ طابعاً من يومٍ عارٍ. الحاجزُ يرى العبارةَ المكتوبةَ:
    /// `dto.EndDate.Value` و`ExpireDate.Value` و`.Date` بلا ظهْرٍ كلّها فجرٌ مقنَّعٌ.
    /// والعمى يُعلَنُ: عدا السطورِ التي تلمسُ النهايةَ محصورٌ، وإلا مرَّ سؤالٌ لا يسألُ شيئاً.
    /// </summary>
    [Fact]
    public void NoWriterInventsAnEndDateWithoutAskingNoon()
    {
        var root = RepositoryRoot();
        var files = Directory
            .EnumerateFiles(Path.Combine(root, "Controllers"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "Services"), "*.cs", SearchOption.AllDirectories))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.True(files.Count > 40, $"الحاجزُ وجدَ {files.Count} ملفاً — الشجرةُ تغيّرتْ فلابدَّ من مراجعةِ السؤالِ.");

        var bareDateBuilders = new[]
        {
            @"dto\.EndDate\b", @"ExpireDate\b", @"\.Date\b", @"new\s+DateTime\s*\(",
        };

        var offenders = new List<string>();
        int seen = 0, guarded = 0;

        foreach (var file in files)
        {
            var source = StripCommentLines(File.ReadAllText(file));
            foreach (Match write in Regex.Matches(source, @"(?:^|[^\w])(?:\w+\.)?EndDate\s*=(?!=)\s*([^;\n]*)"))
            {
                seen++;
                var right = write.Groups[1].Value;
                if (right.Contains("AtNoon(", StringComparison.Ordinal))
                {
                    guarded++;
                    continue;
                }
                // قراءةُ سطرٍ محفوظٍ لا تأليفُ لحظةٍ، ومتغيّرٌ محليٌّ صُنِعَ في الملفِ نفسِهِ
                // وشهدَتْ لهُ بقيّةُ الاختباراتِ: الاثنانِ لا يولّدانِ فجراً من يومٍ عارٍ.
                if (Regex.IsMatch(right, @"^\s*\w+\.EndDate\s*$")) continue;
                if (Regex.IsMatch(right, @"^\s*\w+\s*$")) continue;

                if (bareDateBuilders.Any(p => Regex.IsMatch(right, p)))
                    offenders.Add($"{Path.GetFileName(file)}: {Collapse(right)}");
            }
        }

        Assert.True(seen >= 10,
            $"الحاجزُ عدَّ {seen} كتابةٍ لنهايةِ الاشتراكِ في الخادمِ — النطاقُ تغيّرَ فلا حكمَ معَ العمى.");
        Assert.True(guarded >= 4,
            $"أربعُ كتاباتٍ على الأقلِّ تمرُّ بصانِعِ الظهرِ؛ وجدتُ {guarded} — تفرّقتِ السبلُ فليُسألْ صاحبٌ واحدٌ.");

        Assert.True(offenders.Count == 0,
            "كاتبٌ يشتقُّ لحظةَ القطعِ من تاريخٍ عارٍ فيقطعُ فجراً لا ظهراً:\n" +
            string.Join("\n", offenders));
    }

    private AppDbContext Context() => new AppDbContext(_options!, _secrets!);

    private async Task<int> SeedClientAndPlanAsync()
    {
        await using var context = Context();
        var client = new Client
        {
            Username = $"noon-{Guid.NewGuid():N}"[..18] + "@sham.net",
            FullName = "شاكرُ الظهرِ",
            Phone = "0900000001"
        };
        var plan = new Plan
        {
            Name = "باقةٌ حيّةٌ",
            Speed = "20M",
            Price = 1m,
            DurationDays = 30,
            IsActive = true
        };
        context.Clients.Add(client);
        context.Plans.Add(plan);
        await context.SaveChangesAsync();
        return client.Id;
    }

    private async Task<int> SeedSubscriptionAsync(int clientId, DateTime end)
    {
        await using var context = Context();
        var planId = (await context.Plans.AsNoTracking().FirstAsync()).Id;
        var sub = new Subscription
        {
            ClientId = clientId,
            PlanId = planId,
            StartDate = end.AddDays(-30),
            EndDate = end,
            IsActive = true,
            Status = "Active",
            PaidAmount = 0
        };
        context.Subscriptions.Add(sub);
        await context.SaveChangesAsync();
        return sub.Id;
    }

    /// <summary>السطرُ المُعلَّقُ ليس كتابةً: التعليقاتُ تُقصُّ قبل السؤالِ.</summary>
    private static string StripCommentLines(string source) =>
        Regex.Replace(source, @"^\s*//.*$", string.Empty, RegexOptions.Multiline);

    private static string Collapse(string text) =>
        Regex.Replace(text.Trim(), @"\s+", " ");

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: سؤالُ الفجرِ والظهرِ قياسٌ على قاعدةٍ لا على ذاكرةٍ.";
        }
    }
}
