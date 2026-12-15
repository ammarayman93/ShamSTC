using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عمودُ cashboxes.MainFlag المولَّدُ يمنع MySQL 8 من قبول قيمةٍ صريحةٍ فيه (الخطأ 3105)،
/// وعميلُ MariaDB في الإنتاج ينسخُه في INSERT إن لم يُطلب --complete-insertْ ثم يُرصفُه.
/// هذه الاختباراتُ تحرسُ ثلاثةَ عقودٍ: حذفُ العمودِ المولَّدِ وقيمتِه وحدَهما، عدمُ مسِّ
/// الأعمدةِ العاديةِ مثل radpostauth.authdate، وبقاءُ استعادةِ النسخِ القديمةِ كما هي.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class BackupGeneratedColumnsTests
{
    private static Dictionary<string, List<string>> Map(params (string Table, string[] Columns)[] entries)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, columns) in entries)
            map[table] = columns.ToList();
        return map;
    }

    [Fact]
    public void Rewrite_RemovesGeneratedColumnAndItsValueOnly()
    {
        var input = "INSERT INTO `cashboxes` (`Id`, `Code`, `Name`, `IsMain`, `MainFlag`) VALUES " +
                    "(1,'ACT','صندوق \\'الرئيسي\\'',1,1),(2,'SALES','فرع, (قوس);\\nسطر',0,NULL);";
        var expected = "INSERT INTO `cashboxes` (`Id`, `Code`, `Name`, `IsMain`) VALUES " +
                       "(1,'ACT','صندوق \\'الرئيسي\\'',1),(2,'SALES','فرع, (قوس);\\nسطر',0);";

        var actual = BackupService.RewriteGeneratedColumnInserts(
            input, Map(("cashboxes", new[] { "MainFlag" })));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rewrite_HandlesGeneratedColumnsFirstMiddleAndMultiple()
    {
        var input = "INSERT INTO `T` (`FlagA`,`Id`,`MainFlag`,`Note`) VALUES " +
                    "(1,10,0,'س'),(NULL,20,NULL,'ع');";
        var expected = "INSERT INTO `T` (`Id`, `Note`) VALUES (10,'س'),(20,'ع');";

        var actual = BackupService.RewriteGeneratedColumnInserts(
            input, Map(("t", new[] { "flagA", "MAINFLAG" })));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rewrite_LeavesTablesWithoutGeneratedColumnsUntouched()
    {
        var map = Map(("cashboxes", new[] { "MainFlag" }));
        var lines = new[]
        {
            "INSERT INTO `radpostauth` (`id`, `username`, `authdate`) VALUES (1,'x','2026-12-15 10:00:00');",
            "INSERT INTO `cashboxes` (`Id`, `Code`) VALUES (1,'ACT');",
            "CREATE TABLE `cashboxes` (`Id` int NOT NULL);",
            "/*!40000 ALTER TABLE `cashboxes` DISABLE KEYS */;",
            "INSERT INTO `orders` VALUES (5);",
            "-- تعليقٌ فيه INSERT INTO `cashboxes` (`MainFlag`) VALUES (1);"
        };

        foreach (var line in lines)
            Assert.Equal(line, BackupService.RewriteGeneratedColumnInserts(line, map));
    }

    [Fact]
    public void Rewrite_DoesNotStripDefaultGeneratedTimestampColumns()
    {
        var source = File.ReadAllText(RepoFile("Services", "BackupService.cs"));

        // EXTRA يحمل DEFAULT_GENERATED لعمودٍ زمنيٍّ عاديٍّ (authdate)، ففحصُ EXTRA
        // كان يحذفُ عموداً حقيقياً وبياناتِه من نصفِ النسخة.
        Assert.Contains("GENERATION_EXPRESSION", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EXTRA LIKE", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EXTRA =", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Rewrite_HandlesQuotesBackslashesCommasParensSemicolonsAndBinaryValues()
    {
        var input = "INSERT INTO `cashboxes` (`Id`, `Name`, `MainFlag`, `Note`) VALUES " +
                    "(1,'O''Brien',1,'a\\'b,c)d;e'),(2,'x\\\\',NULL,_binary 'z'),(3,'q',0,0xDEADBEEF);";
        var expected = "INSERT INTO `cashboxes` (`Id`, `Name`, `Note`) VALUES " +
                       "(1,'O''Brien','a\\'b,c)d;e'),(2,'x\\\\',_binary 'z'),(3,'q',0xDEADBEEF);";

        var actual = BackupService.RewriteGeneratedColumnInserts(
            input, Map(("cashboxes", new[] { "MainFlag" })));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rewrite_HandlesEscapedBacktickInColumnName()
    {
        var input = "INSERT INTO `T` (`Id`,`G``en`,`Note`) VALUES (1,2,'س');";
        var expected = "INSERT INTO `T` (`Id`, `Note`) VALUES (1,'س');";

        var actual = BackupService.RewriteGeneratedColumnInserts(
            input, Map(("T", new[] { "G`en" })));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Stream_RewritesMultiLineInsertAndLeavesOtherLinesIntact()
    {
        var input =
            "-- dump\n" +
            "INSERT INTO `cashboxes` (`Id`, `Name`, `MainFlag`) VALUES\n" +
            "(1,'أ, (ب);\\nج',1),\n" +
            "(2,'د',NULL);\n" +
            "INSERT INTO `radpostauth` (`id`, `authdate`) VALUES (9,'2026-01-01 00:00:00');\n";
        var expected =
            "-- dump\n" +
            "INSERT INTO `cashboxes` (`Id`, `Name`) VALUES \n" +
            "(1,'أ, (ب);\\nج'),\n" +
            "(2,'د');\n" +
            "INSERT INTO `radpostauth` (`id`, `authdate`) VALUES (9,'2026-01-01 00:00:00');\n";

        var output = await RunStreamAsync(input, Map(("cashboxes", new[] { "MainFlag" })));

        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Stream_FlushesUnterminatedGeneratedInsertAtEof()
    {
        var input = "INSERT INTO `cashboxes` (`Id`, `MainFlag`) VALUES\n(1,1)";
        var expected = "INSERT INTO `cashboxes` (`Id`) VALUES \n(1)\n";

        var output = await RunStreamAsync(input, Map(("cashboxes", new[] { "MainFlag" })));

        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Stream_IsByteForByteOnOldDumpsWithoutGeneratedColumns()
    {
        var input =
            "-- MySQL dump 10.13\n" +
            "CREATE TABLE `cashboxes` (`Id` int NOT NULL, `Code` varchar(255));\n" +
            "INSERT INTO `cashboxes` VALUES (1,'ACT');\n" +
            "INSERT INTO `radpostauth` (`id`, `authdate`) VALUES (1,'2026-11-24 08:36:56');\n";

        foreach (var map in new[]
                 {
                     new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
                     Map(("cashboxes", new[] { "MainFlag" }))
                 })
        {
            var output = await RunStreamAsync(input, map);
            Assert.Equal(input, output);
        }
    }

    [Fact]
    public void StartsGeneratedColumnInsert_MatchesOnlyGeneratedTables()
    {
        var map = Map(("cashboxes", new[] { "MainFlag" }));

        Assert.True(BackupService.StartsGeneratedColumnInsert(
            "INSERT INTO `cashboxes` (`Id`, `MainFlag`) VALUES (1,1);", map));
        Assert.False(BackupService.StartsGeneratedColumnInsert(
            "INSERT INTO `radpostauth` (`id`, `authdate`) VALUES (1,'x');", map));
        Assert.False(BackupService.StartsGeneratedColumnInsert("-- INSERT INTO `cashboxes` (", map));
        Assert.False(BackupService.StartsGeneratedColumnInsert("CREATE TABLE `cashboxes` (`Id` int);", map));
    }

    [MySqlFact]
    public async Task GeneratedColumnQuery_DetectsOnlyRealGeneratedColumns()
    {
        await using var db = await TempDatabase.CreateAsync();
        foreach (var sql in new[]
                 {
                     "CREATE TABLE `cashboxes` (" +
                     "`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, " +
                     "`IsMain` tinyint(1) NOT NULL DEFAULT 0, " +
                     "`MainFlag` tinyint GENERATED ALWAYS AS (IF(IsMain = 1, 1, NULL)) STORED)",
                     "CREATE TABLE `radpostauth` (" +
                     "`id` int NOT NULL PRIMARY KEY, " +
                     "`authdate` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP)",
                     "CREATE TABLE `plain` (`Id` int NOT NULL PRIMARY KEY)"
                 })
            await db.ExecuteAsync(sql);

        var map = await BackupService.GetGeneratedColumnsAsync(
            new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(db.ConnectionString));

        Assert.True(map.ContainsKey("cashboxes"), "الجدولُ ذو العمودِ المولَّدِ لم يُكتشف.");
        Assert.Equal(new[] { "MainFlag" }, map["cashboxes"]);
        Assert.False(map.ContainsKey("radpostauth"),
            "authdate عمودٌ زمنيٌّ عاديٌّ (DEFAULT_GENERATED) لا مولَّدٌ — حذفُه يفقد نصفَ البيانات.");
        Assert.False(map.ContainsKey("plain"));
    }

    [MySqlFact]
    public async Task BackupAndRestore_RoundTripsGeneratedAndTimestampTables()
    {
        await using var source = await TempDatabase.CreateAsync();
        await using var target = await TempDatabase.CreateAsync();
        foreach (var sql in new[]
                 {
                     "CREATE TABLE `cashboxes` (" +
                     "`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, " +
                     "`Code` varchar(64) NOT NULL, " +
                     "`Name` varchar(255) NULL, " +
                     "`Balance` decimal(18,2) NOT NULL, " +
                     "`IsActive` tinyint(1) NOT NULL, " +
                     "`IsMain` tinyint(1) NOT NULL, " +
                     "`Notes` longtext NULL, " +
                     "`MainFlag` tinyint GENERATED ALWAYS AS (IF(IsMain = 1 AND IsActive = 1, 1, NULL)) STORED, " +
                     "UNIQUE KEY `UQ_CashBoxes_OneMain` (`MainFlag`))",
                     "CREATE TABLE `radpostauth` (" +
                     "`id` int NOT NULL AUTO_INCREMENT PRIMARY KEY, " +
                     "`username` varchar(64) NOT NULL, " +
                     "`authdate` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP)",
                     "INSERT INTO `cashboxes` (`Code`,`Name`,`Balance`,`IsActive`,`IsMain`,`Notes`) VALUES " +
                     "('ACT','صندوق, (رئيسي);',98060.00,1,1,'سطر\\nثانٍ \\'مقتبس\\'')," +
                     "('SALES','فرع',0.00,1,0,NULL)",
                     "INSERT INTO `radpostauth` (`username`) VALUES ('sub-1'),('sub-2')"
                 })
            await source.ExecuteAsync(sql);

        var scratch = Path.Combine(Path.GetTempPath(), $"shamstc_gencols_{Guid.NewGuid():N}");
        var archive = Path.Combine(scratch, "archive");
        var download = Path.Combine(scratch, "download");
        var restoreArchive = Path.Combine(scratch, "restore-archive");
        Directory.CreateDirectory(archive);
        try
        {
            var sourceService = new BackupService(source.BackupConnectionString, archive);
            var dump = await sourceService.CreateBackupAsync(download);
            Assert.StartsWith(Path.GetFullPath(download), Path.GetFullPath(dump), StringComparison.OrdinalIgnoreCase);

            var dumpText = await File.ReadAllTextAsync(dump, Encoding.UTF8);
            var cashLine = dumpText.Split('\n').FirstOrDefault(l => l.StartsWith("INSERT INTO `cashboxes` (", StringComparison.Ordinal));
            Assert.NotNull(cashLine);
            var header = cashLine!.Substring(0, cashLine.IndexOf(") VALUES ", StringComparison.Ordinal) + 1);
            Assert.DoesNotContain("`MainFlag`", header, StringComparison.Ordinal);
            Assert.Contains("`Code`", header, StringComparison.Ordinal);

            var radLine = dumpText.Split('\n').FirstOrDefault(l => l.StartsWith("INSERT INTO `radpostauth` (", StringComparison.Ordinal));
            Assert.NotNull(radLine);
            Assert.Contains("`authdate`", radLine!.Substring(0, radLine.IndexOf(") VALUES ", StringComparison.Ordinal) + 1),
                StringComparison.Ordinal);

            var restoreService = new BackupService(target.BackupConnectionString, restoreArchive);
            await restoreService.RestoreBackupAsync(dump);

            Assert.Equal(
                await source.QueryStringsAsync(
                    "SELECT CONCAT_WS('|',Id,Code,HEX(Name),Balance,IsActive,IsMain,HEX(Notes),IFNULL(MainFlag,'N')) FROM cashboxes ORDER BY Id"),
                await target.QueryStringsAsync(
                    "SELECT CONCAT_WS('|',Id,Code,HEX(Name),Balance,IsActive,IsMain,HEX(Notes),IFNULL(MainFlag,'N')) FROM cashboxes ORDER BY Id"));
            Assert.Equal(
                await source.QueryStringsAsync(
                    "SELECT CONCAT_WS('|',id,username,UNIX_TIMESTAMP(authdate)) FROM radpostauth ORDER BY id"),
                await target.QueryStringsAsync(
                    "SELECT CONCAT_WS('|',id,username,UNIX_TIMESTAMP(authdate)) FROM radpostauth ORDER BY id"));
            Assert.Equal("2|N|2|2", Assert.Single(await target.QueryStringsAsync(
                "SELECT CONCAT((SELECT COUNT(*) FROM cashboxes),'|'," +
                "IFNULL((SELECT MAX(MainFlag) FROM cashboxes WHERE Code='SALES'),'N'),'|'," +
                "(SELECT COUNT(*) FROM radpostauth),'|',(SELECT COUNT(authdate) FROM radpostauth))")));
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch { /* مجلدٌ مؤقت */ }
        }
    }

    [MySqlFact]
    public async Task OldBackupWithoutGeneratedColumn_RestoresThenBootUpgradeCompletesSchema()
    {
        await using var db = await TempDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(db.ConnectionString, ServerVersion.AutoDetect(db.ConnectionString)).Options;
        var secrets = new SecretProtector(
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SecretProtector>.Instance);
        await using (var ensure = new AppDbContext(options, secrets))
            await ensure.Database.EnsureCreatedAsync();

        var legacyDump = Path.Combine(Path.GetTempPath(), $"shamstc_legacy_{Guid.NewGuid():N}.sql");
        var gzipUpload = Path.Combine(Path.GetTempPath(), $"shamstc_legacy_upload_{Guid.NewGuid():N}");
        var bytes = Encoding.UTF8.GetBytes(
            "-- MySQL dump 10.13\n" +
            "/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;\n" +
            "DROP TABLE IF EXISTS `cashboxes`;\n" +
            "CREATE TABLE `cashboxes` (\n" +
            "  `Id` int NOT NULL AUTO_INCREMENT,\n" +
            "  `Code` varchar(255) DEFAULT NULL,\n" +
            "  `Name` longtext,\n" +
            "  `AccountId` int DEFAULT NULL,\n" +
            "  `Balance` decimal(18,2) NOT NULL,\n" +
            "  `IsActive` tinyint(1) NOT NULL,\n" +
            "  `Notes` longtext,\n" +
            "  `CreatedAt` datetime(6) NOT NULL,\n" +
            "  `IsMain` tinyint(1) NOT NULL,\n" +
            "  `BranchId` int DEFAULT NULL,\n" +
            "  `CustodianUserId` int DEFAULT NULL,\n" +
            "  `Currency` varchar(8) NOT NULL DEFAULT 'SYP',\n" +
            "  PRIMARY KEY (`Id`)\n" +
            ");\n" +
            "INSERT INTO `cashboxes` VALUES (1,'ACT','صندوق التفعيلات',NULL,98060.00,1,NULL,'2026-11-29 10:36:22.372292',1,NULL,NULL,'SYP');\n" +
            "/*!40014 SET FOREIGN_KEY_CHECKS=@OLD_FOREIGN_KEY_CHECKS */;\n");
        await File.WriteAllBytesAsync(legacyDump, bytes);
        using (var input = File.Create(gzipUpload))
        using (var gz = new GZipStream(input, CompressionLevel.Optimal))
            await gz.WriteAsync(bytes);

        try
        {
            var service = new BackupService(db.BackupConnectionString, Path.GetTempPath());
            await service.RestoreBackupAsync(gzipUpload);

            Assert.Equal("1|ACT|1", Assert.Single(await db.QueryStringsAsync(
                "SELECT CONCAT_WS('|',COUNT(*),MAX(Code),SUM(IsMain)) FROM cashboxes")));
            Assert.Equal("0", Assert.Single(await db.QueryStringsAsync(
                "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() " +
                "AND TABLE_NAME='cashboxes' AND COLUMN_NAME='MainFlag'")));

            await using (var ctx = new AppDbContext(options, secrets))
            {
                DatabaseUpgrader.Upgrade(ctx);
                Assert.Empty(DatabaseUpgrader.Failures);
            }

            Assert.Equal("1|ACT|1|1", Assert.Single(await db.QueryStringsAsync(
                "SELECT CONCAT_WS('|',(SELECT COUNT(*) FROM cashboxes),MAX(Code),SUM(IsMain),IFNULL(MAX(MainFlag),-1)) FROM cashboxes")));
            var generated = Assert.Single(await db.QueryStringsAsync(
                "SELECT CONCAT(EXTRA,'|',GENERATION_EXPRESSION) FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='cashboxes' AND COLUMN_NAME='MainFlag'"));
            Assert.Contains("STORED GENERATED", generated, StringComparison.Ordinal);
            Assert.Contains("IsMain", generated, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var path in new[] { legacyDump, gzipUpload })
                try { if (File.Exists(path)) File.Delete(path); } catch { /* ملفٌ مؤقت */ }
        }
    }

    private static async Task<string> RunStreamAsync(string input, Dictionary<string, List<string>> map)
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var writer = new StringWriter { NewLine = "\n" };
        await BackupService.CopyDumpFilteringGeneratedColumnsAsync(source, writer, map);
        return writer.ToString();
    }

    private static string RepoFile(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانب الاختبار.");
        var candidate = Path.Combine(new[] { directory!.FullName }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقود: {candidate}");
        return candidate;
    }

    private sealed class TempDatabase : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _name;
        private bool _disposed;

        private TempDatabase(string adminConnectionString, string name, string connectionString)
        {
            _adminConnectionString = adminConnectionString;
            _name = name;
            ConnectionString = connectionString;
        }

        public string ConnectionString { get; }

        public string BackupConnectionString =>
            new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(ConnectionString).ConnectionString;

        public static async Task<TempDatabase> CreateAsync()
        {
            var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_backup_{Guid.NewGuid():N}";
            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }
            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            return new TempDatabase(admin.ToString(), name, connectionString);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<List<string>> QueryStringsAsync(string sql)
        {
            var rows = new List<string>();
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0)));
            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await using var connection = new MySqlConnection(_adminConnectionString);
                await connection.OpenAsync();
                await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_name}`", connection);
                await command.ExecuteNonQueryAsync();
            }
            catch { /* قاعدةٌ رمية */ }
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated backup/restore MySQL tests.";
        }
    }
}
