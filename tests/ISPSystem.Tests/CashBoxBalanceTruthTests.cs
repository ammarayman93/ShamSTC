using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// رصيدُ الصندوقِ لا يُقرأُ من حركاتِهِ: كلُّ حركةٍ تزيدُهُ أو تُنقصُها لحظةَ كتابتِها، ولا سائلَ
/// بعدَها يسألُ الدفترَ. فحركةٌ حُذِفَت — أو سطرٌ بَقِيَ بعدَ أن خرجَ مالُهُ — يتركانِ الشاشةَ
/// تعرضُ عدداً لا يشهدُ عليهِ سطرٌ، والفرقُ صامتٌ لا جرسَ لهُ. الضلعُ الأولُ هنا إعادةُ احتسابٍ
/// من الحركاتِ نفسِها، والثاني صدقُ العددِ: صندوقٌ اختلطتْ عملتُهُ لا يُجمعُ — الليرةُ والدولارُ
/// في رقمٍ واحدٍ كذبٌ مُنسَّقٌ، فيُقالُ «لم تُحسَبْ» ولا تكتبُ المعاينةُ شيئاً قبلَ قرارِ الإدارةِ.
/// </summary>
public sealed class CashBoxBalanceTruthTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public CashBoxBalanceTruthTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_balance_truth_{Guid.NewGuid():N}";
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

    [MySqlFact]
    public async Task PreviewOnlyReadsAndApplyWritesTheSumOfMovements()
    {
        var boxId = await SeedBoxAsync("درجُ الدورةِ", "BOX-A", "SYP", storedBalance: 999_999m);
        await SeedMovementAsync(boxId, "In", 1_000m, "SYP");
        await SeedMovementAsync(boxId, "Out", 400m, "SYP");

        var preview = await AuditAsync(boxId, apply: false);
        Assert.Equal("منحرف", preview.Row.State);
        Assert.Equal(600m, preview.Row.Computed);
        Assert.Equal(999_399m, preview.Row.Delta);
        Assert.Equal(0, preview.Repaired);

        // المعاينةُ قراءةٌ: لا يمسُّ طلبٌ «هل يصحُّ هذا؟» مالاً في الصندوقِ.
        await using (var reader = NewContext())
            Assert.Equal(999_999m, (await reader.CashBoxes.SingleAsync(b => b.Id == boxId)).Balance);

        var applied = await AuditAsync(boxId, apply: true);
        Assert.Equal("سليم", applied.Row.State);
        Assert.Equal(1, applied.Repaired);

        await using (var reader = NewContext())
        {
            var box = await reader.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == boxId);
            Assert.Equal(600m, box.Balance);

            // الكتابةُ في المالِ بلا شاهدٍ كذبٌ ثانٍ: السجلُّ هو الذي يقولُ مَن بدّلَ ومَتى.
            Assert.True(await reader.AuditLogs.AnyAsync(a => a.Action == "RecomputeCashBoxBalance"
                                                            && a.EntityId == boxId),
                "صُحِّحَ رصيدٌ ولم يُترَكْ في سجلِّ التدقيقِ سطرٌ لهُ.");
        }

        // التصحيحُ مُكرَّرٌ لا يُغني: لا سطرَ ثانٍ في السجلِّ لما صارَ صحيحاً من قبلُ.
        var again = await AuditAsync(boxId, apply: true);
        Assert.Equal("سليم", again.Row.State);
        Assert.Equal(0, again.Repaired);
        await using var witness = NewContext();
        Assert.Equal(1, await witness.AuditLogs.CountAsync(a => a.Action == "RecomputeCashBoxBalance"));
    }

    [MySqlFact]
    public async Task AMovementlessBoxDoesNotKeepItsOldNumber()
    {
        var boxId = await SeedBoxAsync("درجٌ بلا حركاتٍ", "BOX-B", "SYP", storedBalance: 250m);

        var preview = await AuditAsync(boxId, apply: false);
        Assert.Equal("منحرف", preview.Row.State);
        Assert.Equal(0m, preview.Row.Computed);

        await AuditAsync(boxId, apply: true);
        await using var reader = NewContext();
        Assert.Equal(0m, (await reader.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == boxId)).Balance);
    }

    [MySqlFact]
    public async Task TwoCurrenciesInOneBoxAreNotGatheredIntoOneNumber()
    {
        var boxId = await SeedBoxAsync("درجٌ مختلطٌ", "BOX-C", "SYP", storedBalance: 1_005m);
        await SeedMovementAsync(boxId, "In", 1_000m, "SYP");
        await SeedMovementAsync(boxId, "In", 5m, "USD");

        var preview = await AuditAsync(boxId, apply: false);
        Assert.Equal("لم تُحسَبْ", preview.Row.State);
        Assert.Null(preview.Row.Computed);
        Assert.NotNull(preview.Row.Note);
        Assert.Equal(1, preview.Unresolved);

        var applied = await AuditAsync(boxId, apply: true);
        Assert.Equal(0, applied.Repaired);
        await using var reader = NewContext();
        Assert.Equal(1_005m,
            (await reader.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == boxId)).Balance);
    }

    [MySqlFact]
    public async Task ARowWhoseCurrencyIsTheBoxesOwnIsNotTheSameAsARowAgainstIt()
    {
        // الإلغاءُ حركةٌ معكوسةُ Directionِ لا سطرٌ يُحذَفُ: المجموعُ يراهُ فيصيرُ صفراً،
        // ولو جُمِعَ Amount وحدَهُ لبدا الصندوقُ قد ربِحَ ضعفَ ما ربِحَ.
        var boxId = await SeedBoxAsync("درجٌ أُلغِيَ قبضُهُ", "BOX-D", "SYP", storedBalance: 0m);
        await SeedMovementAsync(boxId, "In", 500m, "SYP");
        await SeedMovementAsync(boxId, "Out", 500m, "SYP");

        var preview = await AuditAsync(boxId, apply: false);
        Assert.Equal("سليم", preview.Row.State);
        Assert.Equal(0m, preview.Row.Computed);
        Assert.Equal(2, preview.Row.Movements);
    }

    [Fact]
    public void TheSumIsTakenByDirectionAndTheWriteIsGatedToAdmins()
    {
        // لا جمعَ على Amount وحدَهُ ولا قراءةَ من لقطةِ BalanceAfter: الاثنانِ يُعيدانِ
        // الرصيدَ كما كتبتَهُ لا كما تقولُ الحركاتُ.
        var service = StripCommentLines(Source("Services", "CashBoxService.cs"));
        var at = service.IndexOf("Task<object> AuditBalancesAsync", StringComparison.Ordinal);
        Assert.True(at > 0, "لا إعادةَ احتسابٍ من الحركاتِ في خدمةِ الصناديقِ.");
        var body = service[at..];
        Assert.Contains(@"Direction == ""In"" ? t.Amount : -t.Amount", body, StringComparison.Ordinal);
        Assert.DoesNotContain("BalanceAfter", body, StringComparison.Ordinal);

        var controller = StripCommentLines(Source("Controllers", "CashBoxesController.cs"));
        var route = controller.IndexOf("[HttpPost(\"audit-balances\")]", StringComparison.Ordinal);
        Assert.True(route > 0, "لا منفذَ لتدقيقِ أرصدةِ الصناديقِ.");
        Assert.Contains("[Authorize(Roles = \"Admin\")]", controller[route..(route + 220)],
            StringComparison.Ordinal);
    }

    private sealed class Row
    {
        public int BoxId { get; set; }
        public string? Code { get; set; }
        public string? Name { get; set; }
        public string? Currency { get; set; }
        public decimal Stored { get; set; }
        public decimal? Computed { get; set; }
        public decimal? Delta { get; set; }
        public int Movements { get; set; }
        public string? State { get; set; }
        public string? Note { get; set; }
    }

    /// <summary>جوابُ التدقيقِ كما يراهُ المتصلُ: أسطرُ الصناديقِ وخلاصةُ ما صُحِّحَ.</summary>
    private sealed class Audit
    {
        public required Row Row { get; set; }
        public int Repaired { get; set; }
        public int Drifting { get; set; }
        public int Unresolved { get; set; }
        public string? Message { get; set; }
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonRead =
        new() { PropertyNameCaseInsensitive = true };

    private async Task<Audit> AuditAsync(int boxId, bool apply)
    {
        await using var db = NewContext();
        // الدورانُ على JSONِ هو ما تقرأُهُ الشاشةُ لا حقولُ كائنٍ مجهولٍ في الذاكرةِ:
        // العقدُ نفسُهُ يُقاسُ عندَ الطلبِ وعندَ الاستجابةِ.
        var json = System.Text.Json.JsonSerializer.Serialize(await Service(db).AuditBalancesAsync(apply));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new Audit
        {
            Row = root.GetProperty("rows").EnumerateArray()
                .Select(e => e.Deserialize<Row>(JsonRead)!)
                .Single(r => r.BoxId == boxId),
            Repaired = root.GetProperty("repaired").GetInt32(),
            Drifting = root.GetProperty("drifting").GetInt32(),
            Unresolved = root.GetProperty("unresolved").GetInt32(),
            Message = root.GetProperty("message").GetString()
        };
    }

    private CashBoxService Service(AppDbContext db)
    {
        var branches = new BranchScopeService(
            db, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());
        return new CashBoxService(db, new AccountingService(db), branches,
            NullLogger<CashBoxService>.Instance,
            new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
    }

    private async Task<int> SeedBoxAsync(string name, string code, string currency, decimal storedBalance)
    {
        await using var db = NewContext();
        var box = new CashBox
        {
            Name = name,
            Code = code,
            Currency = currency,
            Balance = storedBalance,
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.CashBoxes.Add(box);
        await db.SaveChangesAsync();
        return box.Id;
    }

    private async Task SeedMovementAsync(int boxId, string direction, decimal amount, string currency)
    {
        await using var db = NewContext();
        db.CashBoxTransactions.Add(new CashBoxTransaction
        {
            CashBoxId = boxId,
            Direction = direction,
            Amount = amount,
            Currency = currency,
            BaseAmount = amount,
            Date = DateTime.Now,
            CreatedAt = DateTime.Now,
            ReferenceType = "Manual"
        });
        await db.SaveChangesAsync();
    }

    private AppDbContext NewContext() => new(_options!, _secrets!);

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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: تدقيقُ الأرصدةِ قياسٌ على حركةٍ حقيقيةٍ لا على ذاكرةٍ.";
        }
    }
}
