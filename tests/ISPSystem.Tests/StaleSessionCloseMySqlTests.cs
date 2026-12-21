using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// العبارةُ نفسها على MySQL رميةً (#256): الشرطُ في النصِّ المصدريِّ وعدٌ، وهو هنا
    /// قياسٌ. ثلاثُ حالاتٍ لا رابعَ لَها هي ما يفرقُ بينَ إغلاقٍ صحيحٍ وخطإٍ في الفوترةِ:
    /// سطرٌ صامتٌ مُثبَتُ الغيابِ يُغلَقُ بمفتاحِهِ، وسطرٌ تحدّثَ للتوّ يبقى مفتوحاً وإنْ
    /// كانَ عمرُهُ أياماً، وسطرٌ أُغلِقَ لا يُمَسُّ مرتينِ. ويُقاسُ ما لا يُصدَّقُ: أنَّ
    /// أخاَهُ على برجٍ آخرَ بنفسِ الاسمِ لم يُمَسَّ.
    /// </summary>
    public sealed class StaleSessionCloseMySqlTests : IAsyncLifetime
    {
        private readonly string _serverConnectionString;
        private readonly string _databaseName;
        private string _connectionString = "";

        public StaleSessionCloseMySqlTests()
        {
            _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
            _databaseName = $"shamstc_stale_test_{Guid.NewGuid():N}";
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

            _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = _databaseName }.ToString();
            await using var radius = new MySqlConnection(_connectionString);
            await radius.OpenAsync();
            foreach (var statement in RadiusSchemaStatements())
                await ExecuteAsync(radius, statement);
        }

        public async Task DisposeAsync()
        {
            if (string.IsNullOrEmpty(_connectionString)) return;
            var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
            await using var connection = new MySqlConnection(admin.ToString());
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        [MySqlFact]
        public async Task SilenceGuardedKeyedUpdate_ClosesOnlyTheProvenGhost()
        {
            var ghost = await InsertAsync("ghost@sham.net", "10.200.0.3", hoursAgo: 6, quietMinutesAgo: 40);
            var young = await InsertAsync("young@sham.net", "10.200.0.3", hoursAgo: 6, quietMinutesAgo: 2);
            var closed = await InsertAsync("closed@sham.net", "10.200.0.3", hoursAgo: 6, quietMinutesAgo: 40, stopMinutesAgo: 10);
            var sibling = await InsertAsync("ghost@sham.net", "10.200.0.4", hoursAgo: 30, quietMinutesAgo: 90);

            Assert.Equal(1, await Service().CloseGhostSessionAsync(ghost, Quiet));

            // الحيُّ لم يبلغِ المهلةَ، والمُغلَقُ لم يعدْ مفتوحاً — صفرٌ في الحالتينِ.
            Assert.Equal(0, await Service().CloseGhostSessionAsync(young, Quiet));
            Assert.Equal(0, await Service().CloseGhostSessionAsync(closed, Quiet));

            Assert.True(await IsClosedAsync(ghost));
            Assert.False(await IsClosedAsync(young));
            Assert.False(await IsClosedAsync(sibling), "السطرُ المفتوحُ على برجٍ آخرَ بنفسِ الاسمِ يُمَسُّ: القيدُ على الاسمِ لا على المفتاحِ.");

            Assert.Equal(StaleSessionPolicy.DefaultTerminateCause, await CauseAsync(ghost));

            // لا وقتٍ مخترعاً: الإغلاقُ لا يكتبُ عدّاداً لم يُرسَلْ من الراوترِ.
            Assert.Null(await SessionSecondsAsync(ghost));

            // إعادةُ الإغلاقِ لا تُضاعفُ شيئاً ولا تُغيّرُ السببَ.
            Assert.Equal(0, await Service().CloseGhostSessionAsync(ghost, Quiet));
            Assert.Equal(StaleSessionPolicy.DefaultTerminateCause, await CauseAsync(ghost));
        }

        [MySqlFact]
        public async Task TheCauseIsWrittenAsGivenAndAsSanitised()
        {
            var a = await InsertAsync("lost@sham.net", "10.200.0.3", hoursAgo: 4, quietMinutesAgo: 30);
            var b = await InsertAsync("arabic@sham.net", "10.200.0.3", hoursAgo: 4, quietMinutesAgo: 30);

            Assert.Equal(1, await Service().CloseGhostSessionAsync(a, Quiet, StaleSessionPolicy.LostCarrierCause));
            Assert.Equal(1, await Service().CloseGhostSessionAsync(b, Quiet, "جلسةٌ بائتةٌ"));

            Assert.Equal("Lost-Carrier", await CauseAsync(a));
            Assert.Equal(StaleSessionPolicy.DefaultTerminateCause, await CauseAsync(b));
        }

        [MySqlFact]
        public async Task TheDeadlineInTheClauseIsTheOnesClockNotTheCallers()
        {
            // صمتٌ أربعونَ دقيقةً بمهلةِ تسعينَ: العبارةُ تحملُ الشرطَ، فرجوعُ صفرٍ يعني
            // «لم يبلغِ المهلةَ» عندَ ساعةِ القاعدةِ — لا أنَّ الكتابةَ فشلتْ.
            var id = await InsertAsync("edge@sham.net", "10.200.0.3", hoursAgo: 5, quietMinutesAgo: 40);
            Assert.Equal(0, await Service().CloseGhostSessionAsync(id, 90));
            Assert.False(await IsClosedAsync(id));

            Assert.Equal(1, await Service().CloseGhostSessionAsync(id, 15));
            Assert.True(await IsClosedAsync(id));
        }

        [MySqlFact]
        public async Task ARowWithoutStartIsLeftOpen()
        {
            // بلا acctstarttime لا مهلةَ تُحسَبُ: لا إغلاقٌ على سطرٍ لا يعرفُ أحدٌ متى بدأَ.
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                "INSERT INTO radacct (username, acctsessionid, acctuniqueid, nasipaddress, acctstoptime) " +
                "VALUES ('nostart@sham.net', 'NS1', 'NS1', '10.200.0.3', NULL)");
            var id = await ScalarAsync(connection,
                "SELECT radacctid FROM radacct WHERE acctsessionid = 'NS1'");

            Assert.Equal(0, await Service().CloseGhostSessionAsync(id, Quiet));
            Assert.False(await IsClosedAsync(id));
        }

        [MySqlFact]
        public async Task TheOpenRowReaderCarriesTheSilenceClockAndOrder()
        {
            var old = await InsertAsync("a@sham.net", "10.200.0.3", hoursAgo: 9, quietMinutesAgo: 120);
            var fresh = await InsertAsync("b@sham.net", "10.200.0.3", hoursAgo: 1, quietMinutesAgo: 3);
            await InsertAsync("c@sham.net", "10.200.0.3", hoursAgo: 1, quietMinutesAgo: 3, stopMinutesAgo: 5);

            var rows = await Service().GetOpenRadacctRowsAsync(300);

            // المُغلَقةُ لا تُقرَأُ، والقيدُ على radacctid يعملُ، وacctupdatetime يصلُ.
            Assert.Equal(2, rows.Count);
            Assert.Equal(old, rows[0].Id);
            Assert.Equal(fresh, rows[1].Id);
            Assert.NotNull(rows[0].LastUpdate);
            Assert.True((Now() - rows[0].LastUpdate.Value).TotalMinutes > 100);
            Assert.True((Now() - rows[1].LastUpdate.Value).TotalMinutes < 10);
        }

        private static DateTime Now() => DateTime.Now;

        private const int Quiet = StaleSessionPolicy.DefaultStaleMinutes;

        private async Task<long> InsertAsync(
            string user, string nas, int hoursAgo, int quietMinutesAgo, int? stopMinutesAgo = null)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            var session = Guid.NewGuid().ToString("N");
            var stop = stopMinutesAgo.HasValue ? "NOW() - INTERVAL @m MINUTE" : "NULL";
            await using var command = new MySqlCommand(
                "INSERT INTO radacct (username, acctsessionid, acctuniqueid, nasipaddress, framedipaddress, " +
                "acctstarttime, acctupdatetime, acctstoptime) " +
                "VALUES (@u, @s, @s, @n, @i, NOW() - INTERVAL @h HOUR, NOW() - INTERVAL @q MINUTE, " + stop + ")", connection);
            command.Parameters.AddWithValue("@u", user);
            command.Parameters.AddWithValue("@s", session);
            command.Parameters.AddWithValue("@n", nas);
            command.Parameters.AddWithValue("@i", "10.10." + (Math.Abs(user.GetHashCode()) % 200) + ".7");
            command.Parameters.AddWithValue("@h", hoursAgo);
            command.Parameters.AddWithValue("@q", quietMinutesAgo);
            if (stopMinutesAgo.HasValue) command.Parameters.AddWithValue("@m", stopMinutesAgo.Value);
            await command.ExecuteNonQueryAsync();
            return await ScalarAsync(connection, "SELECT radacctid FROM radacct WHERE acctsessionid = @s",
                ("@s", session));
        }

        private async Task<bool> IsClosedAsync(long id)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return await ScalarAsync(connection,
                "SELECT CASE WHEN acctstoptime IS NULL THEN 0 ELSE 1 END FROM radacct WHERE radacctid = @i",
                ("@i", id)) == 1;
        }

        private async Task<string> CauseAsync(long id)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                "SELECT acctterminatecause FROM radacct WHERE radacctid = @i", connection);
            command.Parameters.AddWithValue("@i", id);
            var v = await command.ExecuteScalarAsync();
            return v is null or DBNull ? null : Convert.ToString(v);
        }

        private async Task<long?> SessionSecondsAsync(long id)
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                "SELECT acctsessiontime FROM radacct WHERE radacctid = @i", connection);
            command.Parameters.AddWithValue("@i", id);
            var v = await command.ExecuteScalarAsync();
            return v is null or DBNull ? null : Convert.ToInt64(v);
        }

        private RadiusService Service()
        {
            Assert.False(string.IsNullOrEmpty(_connectionString),
                "لم تُبنَ قاعدةُ الاختبارِ — لا قياسَ على عبارةٍ بلا جدولٍ.");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = _connectionString }).Build();
            return new RadiusService(configuration, NullLogger<RadiusService>.Instance);
        }

        /// <summary>مخططُ RADIUS حرفيّاً: radacct كما يخلقُهُ المشغّلُ، لا نسخةٌ مبسطةٌ تُخفي الفرقَ.</summary>
        private IEnumerable<string> RadiusSchemaStatements()
        {
            var path = Path.Combine(RepositoryRoot(), "radius", "database", "radius_schema.sql");
            var sql = File.ReadAllText(path).Replace("\r\n", "\n").Replace("USE isp_system;", $"USE `{_databaseName}`;");
            var kept = new List<string>();
            foreach (var line in sql.Split('\n'))
                if (!line.TrimStart().StartsWith("--")) kept.Add(line);
            var statements = new List<string>();
            foreach (var chunk in string.Join("\n", kept).Split(';'))
                if (chunk.Trim().Length > 0) statements.Add(chunk.Trim());
            return statements;
        }

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null &&
                   !File.Exists(Path.Combine(directory.FullName, "radius", "database", "radius_schema.sql")))
                directory = directory.Parent;
            return directory?.FullName ?? throw new FileNotFoundException("radius/database/radius_schema.sql");
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private static async Task<long> ScalarAsync(MySqlConnection connection, string sql,
            params (string name, object value)[] args)
        {
            await using var command = new MySqlCommand(sql, connection);
            foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
            return Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
        }

        private sealed class MySqlFactAttribute : FactAttribute
        {
            public MySqlFactAttribute()
            {
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                    Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL stale-session tests.";
            }
        }
    }
}
