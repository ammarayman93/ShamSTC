using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// إثباتُ التلخيص (#121) على أسطُرٍ لها شكلُ ما يكتبه مولّدُ المحاكاة (#123): الجلسةُ
/// الممتدةُ عبر حدِّ مقطعٍ تُقرأ مرّتين ولا تُحصَى مرّتين، والجلسةُ المفتوحةُ تُختَمُ عند
/// آخرِ تحديثٍ لا عندَ «الآن»، واسمٌ بلا بطاقةٍ يستقرُّ في صفرٍ لا في بطاقةِ غيرِه.
/// الأرقامُ هنا محسوبةٌ يدوياً على ثمانيةِ أسطرَ ثابتة، فأيُّ انحرافٍ في التقطيعِ يظهرُ
/// فرقاً في المجموعِ ولا يختفي خلفَ متوسّطٍ عام.
/// </summary>
public class UsageRollupTests
{
    private static readonly DateTime Day1 = new DateTime(2026, 11, 20);
    private static readonly DateTime Day2 = new DateTime(2026, 11, 21);

    // النافذةُ محاذاتٌ للساعات: من 10:00 اليومِ الأولِ إلى نهايةِ الثاني، ومقطعُها ستُّ
    // ساعاتٍ حتى يقَعَ سطرٌ واحدٌ على حدِّ المقطعِ (16:00) ويُمتَحَنُ العدُّ المزدوج.
    private static readonly DateTime From = Day1.AddHours(10);
    private static readonly DateTime To = Day2.AddHours(23);

    private const long ExpectedOnlineSeconds = 3600 + 7200 + 3600 + 1800 + 0 + 1800 + 2400 + 0;
    private const long ExpectedBytesIn = 1000 + 3000 + 500 + 100 + 4242 + 200 + 400 + 10;
    private const long ExpectedBytesOut = 2000 + 6000 + 700 + 100 + 909 + 200 + 400 + 20;
    private const int ExpectedBuckets = 9;
    private const int ExpectedDayRows = 5;

    [MySqlFact]
    public async Task EightSessions_RollIntoNineBuckets_WithExactProration()
    {
        await using var db = await RollupDb.CreateAsync();

        var messages = new List<string>();
        var summary = await db.RunAsync(m => messages.Add(m));

        // السطورُ تُقرأ أكثرَ من مرّةٍ (المفتوحةُ تُعادُ في كلِ مقطعٍ تلامسُه، والممتدّةُ
        // عبرَ حدِّ المقطعِ مرّتَين) ولا تُحصَى إلّا مرّةً: لو تبعَ العدُّ القراءةَ
        // لضُوعفَ نصفُ استهلاكٍ كاملٍ بصمتٍ لا يُرى. عدُُّ القراءةِ هنا حدٌّ أدنى لا رقمٌ.
        Assert.StartsWith("نافذة 38س | ", summary);
        Assert.EndsWith("| 9 صفاً ساعياً | 5 صفاً يومياً", summary);
        var parts = summary.Split(" | ");
        Assert.True(int.Parse(parts[1].Split(' ')[0]) >= 8,
            $"كلُّ سطرٍ من الثمانيةِ يُقرأُ مرّةً على الأقل، والواقعُ «{summary}»");

        var totals = await db.HourTotalsAsync();
        Assert.Equal(ExpectedBuckets, totals.Buckets);
        AssertWithin(totals.OnlineSeconds, ExpectedOnlineSeconds);
        AssertWithin(totals.BytesIn, ExpectedBytesIn);
        AssertWithin(totals.BytesOut, ExpectedBytesOut);
        Assert.Equal(7, totals.Sessions);            // سطرُ الحافةِ لا يُعدُّ: بدؤُه خارجُ النافذة

        // ساعةٌ كاملةٌ من جلسةٍ ممتدّة: 3600 ثانيةً من R2 وحدها، بلا عدِّ جلسةٍ جديدة.
        var mid = await db.BucketAsync(Day1.AddHours(11), 1);
        AssertWithin(mid.OnlineSeconds, 3600);
        AssertWithin(mid.BytesIn, 1500);
        AssertWithin(mid.BytesOut, 3000);
        Assert.Equal(0, mid.Sessions);

        // الساعةُ الأولى تجمعُ جلسةً كاملةً وربعَ ممتدّةٍ وذيلَ حافةٍ قبلَها.
        var open = await db.BucketAsync(Day1.AddHours(10), 1);
        AssertWithin(open.OnlineSeconds, 3600 + 1800 + 1800);
        Assert.Equal(2, open.Sessions);

        // القطعُ عند حدِّ المقطعِ لا عند حدِّ الساعة: 15:40–16:20 نصفانِ في ساعتين.
        var beforeEdge = await db.BucketAsync(Day1.AddHours(15), 1);
        var afterEdge = await db.BucketAsync(Day1.AddHours(16), 1);
        AssertWithin(beforeEdge.OnlineSeconds + afterEdge.OnlineSeconds, 2400);
        Assert.Equal(1, beforeEdge.Sessions + afterEdge.Sessions);
    }

    [MySqlFact]
    public async Task OpenSession_StopsAtLastUpdate_NotAtNow()
    {
        await using var db = await RollupDb.CreateAsync();
        await db.RunAsync(_ => { });

        // R3 مفتوحةٌ (بلا acctstoptime) آخرُ تحديثٍ لها 15:00: لو مُدّت إلى «الآن»
        // لكانت الساعةُ الحاليةُ داخلَ الرقمِ ولو مضتْ عليها أيام.
        var bucket = await db.BucketAsync(Day1.AddHours(14), 2);
        AssertWithin(bucket.OnlineSeconds, 3600);
        AssertWithin(bucket.BytesIn, 500);
    }

    [MySqlFact]
    public async Task UnknownUsername_RollsIntoClientZero_NotNeighbour()
    {
        await using var db = await RollupDb.CreateAsync();
        await db.RunAsync(_ => { });

        var ghost = await db.BucketAsync(Day2.AddHours(9), 0);
        AssertWithin(ghost.OnlineSeconds, 1800);
        Assert.Equal(1, ghost.Sessions);

        Assert.Equal(0, await db.BucketSecondsAsync(Day2.AddHours(9), 1));
    }

    [MySqlFact]
    public async Task DailyEqualsHourly_AndRebuildIsIdempotent()
    {
        await using var db = await RollupDb.CreateAsync();
        await db.RunAsync(_ => { });

        var hours = await db.HourTotalsAsync();
        var days = await db.DayTotalsAsync();
        Assert.Equal(ExpectedBuckets, hours.Buckets);
        Assert.Equal(ExpectedDayRows, days.Buckets);                  // يومانِ × بطاقاتِهما
        Assert.Equal(hours.OnlineSeconds, days.OnlineSeconds);
        Assert.Equal(hours.BytesIn, days.BytesIn);
        Assert.Equal(hours.BytesOut, days.BytesOut);
        Assert.Equal(hours.Sessions, days.Sessions);

        // إعادةُ البناءِ ثانيةً لا تُضاعف: الحذفُ يسبقُ الكتابةَ في كلِ مقطع.
        await db.RunAsync(_ => { });
        var again = await db.HourTotalsAsync();
        Assert.Equal(hours.Buckets, again.Buckets);
        Assert.Equal(hours.OnlineSeconds, again.OnlineSeconds);
        Assert.Equal(hours.BytesIn, again.BytesIn);
    }

    private static void AssertWithin(long actual, long expected)
        => Assert.True(Math.Abs(actual - expected) <= 2,
            $"المتوقّعُ {expected} والثابتُ {actual} — الفرقُ أكبرَ من تدويرِ الثواني");

    private sealed record Totals(long Buckets, long OnlineSeconds, long BytesIn, long BytesOut, long Sessions);

    private sealed class RollupDb : IAsyncDisposable
    {
        private readonly string _serverConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        private bool _disposed;

        private RollupDb(string serverConnectionString, string databaseName, string connectionString)
        {
            _serverConnectionString = serverConnectionString;
            _databaseName = databaseName;
            _connectionString = connectionString;
        }

        public static async Task<RollupDb> CreateAsync()
        {
            var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var adminBuilder = new MySqlConnectionStringBuilder(server) { Database = "" };
            var databaseName = $"shamstc_rollup_test_{Guid.NewGuid():N}";

            await using (var admin = new MySqlConnection(adminBuilder.ToString()))
            {
                await admin.OpenAsync();
                await ExecAsync(admin,
                    $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = databaseName }.ToString();
            var db = new RollupDb(adminBuilder.ToString(), databaseName, connectionString);
            try
            {
                var options = new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                    .Options;
                var secrets = new SecretProtector(
                    new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
                await using (var context = new AppDbContext(options, secrets))
                {
                    await context.Database.EnsureCreatedAsync();      // Clients + UsageHourly + UsageDaily
                }
                await db.CreateRadacctFromShippedSchemaAsync();
                await db.SeedSessionsAsync();
                return db;
            }
            catch
            {
                await db.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// radacct من ملفِ النشرِ نفسِه لا من نسخةٍ داخلِ الاختبار: ينجو البرهانُ من
        /// أن يتغيّر المخطّطُ فيجدَ الاختبارُ جدولاً لا يعرفُه التطبيق.
        /// </summary>
        private async Task CreateRadacctFromShippedSchemaAsync()
        {
            var statement = RadacctDdlFromRepo();
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();
            await ExecAsync(conn, statement);
        }

        internal static string RadacctDdlFromRepo()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            string? path = null;
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "radius", "database", "radius_schema.sql");
                if (File.Exists(candidate)) { path = candidate; break; }
                dir = dir.Parent;
            }
            Assert.NotNull(path);

            var sql = File.ReadAllText(path);
            var match = Regex.Matches(sql, @"CREATE TABLE[^;]+;", RegexOptions.IgnoreCase | RegexOptions.Singleline)
                .Cast<Match>()
                .FirstOrDefault(m => Regex.IsMatch(m.Value, @"EXISTS\s+`?radacct`?\s*\(", RegexOptions.IgnoreCase));
            Assert.True(match != null, "لم تُعثر على عبارة CREATE TABLE radacct في مخطّطِ RADIUS");
            return match.Value.TrimEnd(';');
        }

        private async Task SeedSessionsAsync()
        {
            const string insert = @"INSERT INTO radacct
                (acctsessionid, acctuniqueid, username, nasipaddress, acctstarttime,
                 acctupdatetime, acctstoptime, acctsessiontime, acctinputoctets, acctoutputoctets)
                VALUES (@s,@u,@n,@i,@st,@up,@sp,@sec,@in,@out)";

            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();

            // (معرّفٌ, مستخدمٌ, وصلةٌ, بدايةٌ, إيقافٌ, تحديثٌ, ثوانٍ, سحبٌ, دفعٌ)
            var rows = new (string Id, string User, string Nas, DateTime Start, DateTime? Stop,
                             DateTime? Update, long Sec, long In, long Out)[]
            {
                ("R1", "synth0001@sham.net", "10.50.0.1", Day1.AddHours(10), Day1.AddHours(11), Day1.AddHours(11), 3600, 1000, 2000),
                ("R2", "synth0001@sham.net", "10.50.0.1", Day1.AddHours(10).AddMinutes(30), Day1.AddHours(12).AddMinutes(30), Day1.AddHours(12).AddMinutes(30), 7200, 3000, 6000),
                ("R3", "synth0002@sham.net", "10.50.0.2", Day1.AddHours(14), null, Day1.AddHours(15), 3600, 500, 700),
                ("R4", "synth-ghost-0@sham.net", "10.50.0.1", Day2.AddHours(9), Day2.AddHours(9).AddMinutes(30), Day2.AddHours(9).AddMinutes(30), 1800, 100, 100),
                ("R5", "synth0001@sham.net", "10.50.0.1", Day2.AddHours(16).AddMinutes(30), Day2.AddHours(16).AddMinutes(30), Day2.AddHours(16).AddMinutes(30), 0, 4242, 909),
                ("R6", "synth0001@sham.net", "10.50.0.1", Day1.AddHours(9), Day1.AddHours(10).AddMinutes(30), Day1.AddHours(10).AddMinutes(30), 5400, 600, 600),
                ("R7", "synth0001@sham.net", "10.50.0.1", Day1.AddHours(15).AddMinutes(40), Day1.AddHours(16).AddMinutes(20), Day1.AddHours(16).AddMinutes(20), 2400, 400, 400),
                // صفرُ ثانيةٍ على حدِّ المقطعِ بالضبطِ (16:00): السطرُ صحيحٌ في radacct،
                // ومجّانيٌّ في القراءةِ إن كان شرطُ النافذةِ «بعدَ» لا «مِنَ».
                ("R8", "synth0002@sham.net", "10.50.0.2", Day2.AddHours(16), Day2.AddHours(16), Day2.AddHours(16), 0, 10, 20),
            };

            foreach (var r in rows)
            {
                await using var cmd = new MySqlCommand(insert, conn) { CommandTimeout = 120 };
                cmd.Parameters.AddWithValue("@s", $"SYNTH-ROLL-{r.Id}");
                cmd.Parameters.AddWithValue("@u", r.Id.PadRight(32, '0'));
                cmd.Parameters.AddWithValue("@n", r.User);
                cmd.Parameters.AddWithValue("@i", r.Nas);
                cmd.Parameters.AddWithValue("@st", r.Start);
                cmd.Parameters.AddWithValue("@up", (object?)r.Update ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@sp", (object?)r.Stop ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@sec", r.Sec);
                cmd.Parameters.AddWithValue("@in", r.In);
                cmd.Parameters.AddWithValue("@out", r.Out);
                await cmd.ExecuteNonQueryAsync();
            }
        }

        public async Task<string> RunAsync(Action<string> report)
        {
            var options = new AnalyticsOptions { RollupsEnabled = true, ChunkHours = 6 };
            var clientIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["synth0001"] = 1,
                ["synth0002"] = 2,
            };
            return await UsageRollupService.RunAsync(_connectionString, _connectionString, clientIds,
                options, From, To, report, CancellationToken.None);
        }

        public async Task<Totals> HourTotalsAsync() => await TotalsAsync("UsageHourly", "BucketAt", From, To);
        public async Task<Totals> DayTotalsAsync() => await TotalsAsync("UsageDaily", "Day", From.Date, To.Date.AddDays(1));

        private async Task<Totals> TotalsAsync(string table, string at, DateTime from, DateTime to)
        {
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new MySqlCommand(
                $@"SELECT COUNT(*), COALESCE(SUM(OnlineSeconds),0), COALESCE(SUM(BytesIn),0),
                          COALESCE(SUM(BytesOut),0), COALESCE(SUM(Sessions),0)
                   FROM {table} WHERE {at} >= @from AND {at} < @to", conn);
            cmd.Parameters.AddWithValue("@from", from);
            cmd.Parameters.AddWithValue("@to", to);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            return new Totals(r.GetInt64(0), Convert.ToInt64(r.GetValue(1)),
                Convert.ToInt64(r.GetValue(2)), Convert.ToInt64(r.GetValue(3)),
                Convert.ToInt32(r.GetValue(4)));
        }

        public async Task<Totals> BucketAsync(DateTime bucket, int clientId)
        {
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new MySqlCommand(
                @"SELECT COUNT(*), COALESCE(SUM(OnlineSeconds),0), COALESCE(SUM(BytesIn),0),
                         COALESCE(SUM(BytesOut),0), COALESCE(SUM(Sessions),0)
                  FROM UsageHourly WHERE BucketAt = @b AND ClientId = @c", conn);
            cmd.Parameters.AddWithValue("@b", bucket);
            cmd.Parameters.AddWithValue("@c", clientId);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            return new Totals(r.GetInt64(0), Convert.ToInt64(r.GetValue(1)),
                Convert.ToInt64(r.GetValue(2)), Convert.ToInt64(r.GetValue(3)),
                Convert.ToInt32(r.GetValue(4)));
        }

        public async Task<long> BucketSecondsAsync(DateTime bucket, int clientId)
            => (await BucketAsync(bucket, clientId)).OnlineSeconds;

        private static async Task ExecAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var admin = new MySqlConnection(_serverConnectionString);
            await admin.OpenAsync();
            await ExecAsync(admin, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL usage-rollup tests.";
        }
    }
}
