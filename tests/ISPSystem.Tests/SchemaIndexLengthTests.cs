using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
/// الفهرسُ على عمودٍ نصٍّ لا يُقبلُ في MySQL بلا طولٍ مفتوحٍ: الخطأُ 1170
/// «BLOB/TEXT column … used in key specification without a key length» — وعلى قاعدةٍ فارغةٍ
/// يسقطُ به بناءُ المخططِ كلُّه، فيقلعُ التطبيقُ على نصفِ جدولٍ أو على لا جدولٍ.
/// المصدرانِ اثنانِ لا واحدٌ: نصٌّ صريحٌ في النموذجِ (HasColumnType) يُبنى به المخططُ،
/// ونصٌّ طويلٌ يضيفُهُ المرقّعُ نفسُهُ بـ ALTER على قاعدةٍ قائمةٍ — فالنموذجُ وحدهُ لا يكفي
/// شاهداً. لذلكَ يسألُ هذا الحاجزُ النموذجَ والمخزنَ والعبارةَ المكتوبةَ، ولا يكتفي بواحدٍ.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class SchemaIndexLengthTests : IAsyncLifetime
{
    private static readonly string[] TextTypes = { "tinytext", "text", "mediumtext", "longtext", "json" };

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public SchemaIndexLengthTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_index_length_{Guid.NewGuid():N}";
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

    /// <summary>
    /// السؤالُ الأولُ على النموذجِ لا على قاعدةٍ: هل فهرسٌ تحتَهُ نصٌّ غيرُ محدودٍ؟
    /// القياسُ قُدِّمَ على الافتراضِ: النصُّ بلا طولٍ تحتَ هذا المزوّدِ varchar(255) يقبلُ
    /// المفتوحَ بلا بادئةٍ، فالنصُّ الطويلُ لا يدخلُ المخططَ من النموذجِ إلا بنصٍّ صريحٍ
    /// (HasColumnType) — ومصدرُهُ الحقيقيُّ هو ALTER في المرقّعِ، وذلكَ يسألُهُ حاجزٌ آخرُ.
    /// عدُّ الفهارسِ هنا ليس حشواً: نموذجٌ لا يُحصي فهرساً يجعلُ السؤالَ أعمى، فالعمى يُعلنُ.
    /// </summary>
    [Fact]
    public void NoIndexInTheModelSitsOverUnboundedText()
    {
        using var db = ModelOnlyContext();
        var offenders = new List<string>();
        int indexedColumns = 0;

        foreach (var entityType in db.Model.GetEntityTypes())
        {
            foreach (var index in entityType.GetIndexes())
            {
                foreach (var property in index.Properties)
                {
                    indexedColumns++;
                    var column = property.GetColumnType() ?? string.Empty;
                    if (!TextTypes.Any(t => column.StartsWith(t, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (property.FindAnnotation("MySql:PrefixLength") != null) continue;
                    if (index.FindAnnotation("MySql:PrefixLength") != null) continue;
                    offenders.Add($"{entityType.ShortName()}.{property.Name} = {column} " +
                                  $"تحتَ فهرسِ ({string.Join(", ", index.Properties.Select(p => p.Name))})");
                }
            }
        }

        Assert.True(indexedColumns > 100,
            $"النموذجُ يُحصي {indexedColumns} عموداً مفهرساً فقط — السؤالُ أعمى ولا حكمَ معَ العمى.");
        Assert.True(offenders.Count == 0,
            "فهرسٌ على نصٍّ بلا طولٍ — قاعدةٌ فارغةٌ تُبنى فلا تُكملُ (MySQL 1170):\n" +
            string.Join("\n", offenders.Distinct().OrderBy(x => x, StringComparer.Ordinal)));
    }

    /// <summary>
    /// السؤالُ الثانيُ على المخزنِ نفسِهِ: قاعدةٌ رميةٌ أُنشئتْ من الصفرِ، هل بقيَ فيها مفتاحٌ
    /// على نصٍّ بلا طولٍ؟ البناءُ الناجحُ وحدهُ جوابٌ — فالخطأُ 1170 هنا يُجهضُ EnsureCreatedَ
    /// فيسقطُ الاختبارُ قبلَ السؤالِ، وذلكُ هو الدليلُ المطلوبُ لا حجابٌ عنهُ.
    /// </summary>
    [MySqlFact]
    public async Task AFreshlyCreatedDatabaseIndexesNoUnlengthedText()
    {
        var rows = await QueryAsync(
            "SELECT DISTINCT CONCAT(s.TABLE_NAME, '.', s.INDEX_NAME, '.', s.COLUMN_NAME, ' = ', c.DATA_TYPE) " +
            "FROM information_schema.STATISTICS s " +
            "JOIN information_schema.COLUMNS c ON c.TABLE_SCHEMA = s.TABLE_SCHEMA " +
            "AND c.TABLE_NAME = s.TABLE_NAME AND c.COLUMN_NAME = s.COLUMN_NAME " +
            "WHERE s.TABLE_SCHEMA = DATABASE() AND s.INDEX_NAME <> 'PRIMARY' " +
            "AND c.DATA_TYPE IN ('tinytext', 'text', 'mediumtext', 'longtext') AND s.SUB_PART IS NULL " +
            "ORDER BY 1");

        Assert.True(rows.Count == 0,
            "قاعدةٌ فارغةٌ قُبِلَ بناءُها وفيها فهرسٌ على نصٍّ بلا طولٍ — فالباني لم يُنفّذْ ما وعدَ:\n" +
            string.Join("\n", rows));
    }

    /// <summary>
    /// الترقيةُ على قاعدةٍ قديمةٍ تسألُ MySQLَ عن نوعِ العمودِ قبلَ أن تفتحَ لهُ فهرساً
    /// (<see cref="DatabaseUpgrader"/>: Indexed/PrefixTextColumns). الحاجزُ يقرأُ كلَّ عبارةِ
    /// فهرسٍ ينفّذُها المرقّعُ ويتأكّدُ أن لا عمودَ عارياً بينَ يديهِ: فالعمودُ الذي يضيفُهُ
    /// المرقّعُ بـ ALTER نصٌّ طويلٌ، وإنْ قالَ النموذجُ غيرَ ذلكَ، وسقوطُ العبارةِ صامتٌ في
    /// قائمةِ الإخفاقِ لا في الشاشةِ.
    /// </summary>
    [Fact]
    public void TheUpgraderNeverWritesAnIndexOverANameItHasNotMeasured()
    {
        var source = StripCommentLines(Source("Data", "DatabaseUpgrader.cs"));
        var offenders = new List<string>();
        var statements = Regex.Matches(source,
            @"Exec\([^;]*?\bCREATE\s+(?:UNIQUE\s+)?INDEX\b[^;]*?;", RegexOptions.IgnoreCase);

        Assert.True(statements.Count >= 4,
            $"الحاجزُ وجدَ {statements.Count} عبارةَ فهرسٍ في المرقّعِ — النطاقُ تغيّرَ فلابدَّ من مراجعةِ السؤالِ.");

        foreach (Match statement in statements)
        {
            var text = statement.Value;
            // قياسُ النوعِ مُفَوَّضٌ إلى دالٍّ: إما سؤالُ المخزنِ أو توسيعُ القائمةِ به.
            if (text.Contains("Indexed(", StringComparison.Ordinal)
                || text.Contains("PrefixTextColumns(", StringComparison.Ordinal))
                continue;

            int on = Regex.Match(text, @"\bON\b", RegexOptions.IgnoreCase).Index;
            Assert.True(on > 0, $"عبارةُ فهرسٍ بلا جدولٍ — {text.Trim()}");
            foreach (var token in ColumnTokens(text.Substring(on)))
            {
                if (token.Length == 0) continue;
                if (token.Contains('(')) continue;                       // طولٌ مكتوبٌ صراحةً
                if (!Regex.IsMatch(token.Trim('`'), @"^[A-Za-z_][A-Za-z0-9_]*$")) continue; // رمزٌ مولَّدٌ
                offenders.Add($"{token}  ⟵  {Collapse(text)}");
            }
        }

        Assert.True(offenders.Count == 0,
            "مرقّعُ المخططِ يفتحُ فهرساً على عمودٍ لم يسألْ عن نوعِه — قاعدةٌ قديمةٌ " +
            "ترفضُهُ بـ 1170 ويغيبُ الفهرسُ بلا جرسٍ:\n" +
            string.Join("\n", offenders));
    }

    /// <summary>رموزُ قائمةِ الأعمدةِ بعد ON، مقسومةٌ على الفواصلِ خارجَ الأقواسِ.</summary>
    private static List<string> ColumnTokens(string afterOn)
    {
        var tokens = new List<string>();
        int open = afterOn.IndexOf('(');
        if (open < 0) return tokens;

        int depth = 0, start = open + 1;
        for (int i = open; i < afterOn.Length; i++)
        {
            char c = afterOn[i];
            if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    tokens.Add(afterOn.Substring(start, i - start).Trim());
                    return tokens;
                }
            }
            else if (c == ',' && depth == 1)
            {
                tokens.Add(afterOn.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }
        return tokens;
    }

    private static string Collapse(string text)
        => Regex.Replace(text, @"\s+", " ").Trim();

    /// <summary>
    /// توسيعُ القائمةِ وحدَهُ، بلا مخزنٍ: الطولُ يلحقُ بالنصِ الطويلِ لا بغيرِه، ولا يلمسُ
    /// ما عُقِدَ لهُ طولٌ أصلاً، ولا يحذفُ ترتيباً ولا يقتطعُ الأقواسَ الحاضنةَ.
    /// </summary>
    [Fact]
    public void PrefixingTextColumnsLeavesEverythingElseAlone()
    {
        var longText = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Status", "Note" };
        bool IsText(string column) => longText.Contains(column);

        Assert.Equal("(Status(64))", DatabaseUpgrader.PrefixTextColumns("(Status)", IsText));
        Assert.Equal("(ClientId, Note(64))", DatabaseUpgrader.PrefixTextColumns("(ClientId, Note)", IsText));
        // طولٌ موجودٌ لا يُضاعَف، و DESC لا يسقطُ وراءَ القوسِ:
        Assert.Equal("(Status(32))", DatabaseUpgrader.PrefixTextColumns("(Status(32))", IsText));
        Assert.Equal("(Status(64) DESC, EndDate)",
            DatabaseUpgrader.PrefixTextColumns("(Status DESC, EndDate)", IsText));
        // العمودُ المقيّدُ طولهُ في المخزنِ لا يحتاجُ بادئةٍ ولو طالَ اسمُه:
        Assert.Equal("(`ReferenceNumber`)",
            DatabaseUpgrader.PrefixTextColumns("(`ReferenceNumber`)", IsText));
        // القائمةُ بلا قوسين تبقى بلا قوسين — لا يضيفُ المرقّعُ ما لم يُطلبْ منه:
        Assert.Equal("Note(64)", DatabaseUpgrader.PrefixTextColumns("Note", IsText));
        Assert.Equal("()", DatabaseUpgrader.PrefixTextColumns("()", IsText));
    }

    /// <summary>
    /// البرهانُ على المخزنِ نفسِهِ لا على تفسيرِه: جدولٌ رميٌّ عمودُهُ longtext، فالفهرسُ
    /// بلا طولٍ يُرفضُ 1170 (وهو الإجهاضُ الذي وُصِفَ)، والفهرسُ بالطولِ المقيسِ يُقبلُ.
    /// </summary>
    [MySqlFact]
    public async Task ThePrefixIsWhatMySqlAcceptsOverLongText()
    {
        await using (var probe = new MySqlConnection(_connectionString))
        {
            await probe.OpenAsync();
            await ExecuteAsync(probe, "CREATE TABLE IndexProbe (Id INT PRIMARY KEY, Status LONGTEXT NULL)");
        }

        var refused = await Record.ExceptionAsync(async () =>
        {
            await using var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE INDEX IX_IndexProbe_Status ON IndexProbe (Status)";
            await command.ExecuteNonQueryAsync();
        });

        Assert.NotNull(refused);
        var error = Assert.IsType<MySqlException>(refused);
        Assert.Equal(1170, error.Number);

        // الآنَ كما يفعلُ المرقّعُ: يُعاينُ نوعَ العمودِ ثمَ يفتحُ بالطولِ.
        var list = DatabaseUpgrader.PrefixTextColumns("(Status)",
            column => IsLongTextColumn(_databaseName, "IndexProbe", column));
        Assert.Equal("(Status(64))", list);

        await using var accepted = new MySqlConnection(_connectionString);
        await accepted.OpenAsync();
        await using var create = accepted.CreateCommand();
        create.CommandText = $"CREATE INDEX IX_IndexProbe_Status ON IndexProbe {list}";
        await create.ExecuteNonQueryAsync();
    }

    [MySqlFact]
    public async Task UpgraderAddsDiscoveryOwnershipAndPreservesDeletionAcrossRepeatedRuns()
    {
        await using var context = new AppDbContext(_options!, _secrets!);
        await context.Database.ExecuteSqlRawAsync("DROP TABLE DiscoveryOwnerships");

        DatabaseUpgrader.Upgrade(context);
        Assert.Empty(DatabaseUpgrader.Failures);
        var lengths = await QueryAsync(@"
            SELECT CONCAT(COLUMN_NAME, ':', CHARACTER_MAXIMUM_LENGTH)
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'DiscoveryOwnerships'
              AND COLUMN_NAME IN ('Kind', 'Identity') ORDER BY COLUMN_NAME");
        Assert.Equal(new[] { "Identity:96", "Kind:16" }, lengths);

        var owner = new ISPSystem.Models.DiscoveryOwnership
        {
            Kind = "Radio", Identity = "mac:02:00:00:00:00:01", TargetId = 999,
            TowerSiteId = 999, IsManual = true, IsSuppressed = true
        };
        context.DiscoveryOwnerships.Add(owner);
        await context.SaveChangesAsync();

        DatabaseUpgrader.Upgrade(context);
        Assert.Empty(DatabaseUpgrader.Failures);
        context.ChangeTracker.Clear();
        var retained = Assert.Single(await context.DiscoveryOwnerships.ToListAsync());
        Assert.Equal(owner.Id, retained.Id);
        Assert.True(retained.IsSuppressed);
        Assert.True(retained.IsManual);

        context.DiscoveryOwnerships.Add(new ISPSystem.Models.DiscoveryOwnership
        {
            Kind = retained.Kind, Identity = retained.Identity
        });
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(1062, Assert.IsType<MySqlException>(duplicate.InnerException).Number);
    }

    private static bool IsLongTextColumn(string database, string table, string column)
    {
        using var connection = new MySqlConnection(
            Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL"));
        connection.Open();
        using var command = connection.CreateCommand();
        // القاعدةُ الرمّيّةُ باسمِها الكاملِ: سلسلةُ الاتصالِ المجرَّدةُ بلا قاعدةٍ،
        // واختباراتٌ متوازيةٌ تملكُ جدولاً بهذا الاسمِ في قاعدةٍ أخرى.
        command.CommandText = @"SELECT DATA_TYPE FROM information_schema.columns
            WHERE TABLE_SCHEMA = @d AND TABLE_NAME = @t AND COLUMN_NAME = @c";
        command.Parameters.AddWithValue("d", database);
        command.Parameters.AddWithValue("t", table);
        command.Parameters.AddWithValue("c", column);
        var value = command.ExecuteScalar()?.ToString();
        return value is "longtext" or "mediumtext" or "text";
    }

    private static AppDbContext ModelOnlyContext()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL");
        // منفذٌ لا يسمعُ عليهِ أحدٌ قصداً: النموذجُ يُبنى بلا اتصالٍ، فإنْ لمسَ هذا
        // السياقَ رابطٌ لاحقاً سقطَ بصوتٍ عالٍ بدلَ أن يكتبَ في قاعدةٍ حيّةٍ على ٣٣٠٦.
        var connectionString = string.IsNullOrWhiteSpace(server)
            ? "Server=127.0.0.1;Port=1;Database=shamstc_model_probe;Uid=root;Pwd="
            : new MySqlConnectionStringBuilder(server) { Database = "shamstc_model_probe" }.ToString();

        // لا اتصالَ هنا: السؤالُ عن أنواعِ الأعمدةِ قرارُ النموذجِ، والنموذجُ يُبنى من
        // سلسلةِ الاتصالِ وإصدارِ الخادمِ لا من قاعدةٍ حيّةٍ.
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(connectionString, ServerVersion.Parse("8.0.32"))
            .Options;
        return new AppDbContext(options, new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));
    }

    private async Task<List<string>> QueryAsync(string sql)
    {
        var result = new List<string>();
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result.Add(reader.GetString(0));
        return result;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string StripCommentLines(string text)
        => string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: أنواعُ الأعمدةِ قياسٌ على مخزنٍ حقيقيٍّ لا على ذاكرةٍ.";
        }
    }
}
