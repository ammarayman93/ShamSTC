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
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// مرآةُ الدفترِ كانتْ تنكسرُ بلا شاهدٍ يُعدُّ: حينَ يتعثّرُ ترحيلُ قيدِ تكلفةِ المبيعاتِ
/// أو مقابلِ الشراءِ أو حركةِ الصندوقِ، كانَ السطرُ يُدرَجُ في جدولِ السجلِّ بيدِ الخدمةِ
/// نفسها. والإدراجةُ اليدويةُ لا تسمّي حالةً فلا يعدُّها عدّادُ «الفشلِ» في شاشةِ التدقيقِ،
/// ولا تسمّي سبباً فيبقى «فشلَ الترحيلُ» وحدهُ والسببُ يسكنُ سجلَّ الخادمِ إلى أنْ يُمحى
/// بإعادةِ تشغيلٍ. وبقيَ الضلعُ الثالثُ أخطرَ لأنّهُ في مسارِ الفاتورةِ لا في مسارِ الصندوقِ:
/// كتابةٌ غيرُ مغلّفةٍ ببابٍ، فلو أخطأتْ لكانَ خطأُ الشاهدِ أجهضَ فاتورةً صحيحةً.
/// لذلكَ تُقاسُ هنا شيفرةٌ وقاعدةٌ: لا يدَ تكتبُ السجلَّ خارجَ <c>AuditService</c>، وكلُّ
/// شاهدِ مرآةٍ يمرُّ بالبابِ بالسببِ والحالةِ، وMySQL رَميٌّ يُثبِتُ أنَّ السطرَ حيٌّ بعدَ
/// التزامِ المعاملةِ، وأنّهُ يرحلُ معَ التراجعِ ولا يرحلُ المالُ معَ كسرِ الكتابةِ.
/// </summary>
public sealed class MirrorWitnessTests : IAsyncLifetime
{
    /// <summary>مواضعُ كسرِ المرآةِ الثلاثةُ: كلُّ واحدةٍ تسمّي كيانَها لتُعرَفَ الوثيقةُ من السطرِ.</summary>
    private static readonly (string File, string Entity)[] MirrorSites =
    {
        ("Services/CashBoxService.cs", "CashBoxTransaction"),
        ("Services/SalesInvoiceService.cs", "SalesInvoiceCOGS"),
        ("Services/PurchaseInvoiceService.cs", "PurchaseInvoicePayable"),
    };

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public MirrorWitnessTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_mirror_witness_{Guid.NewGuid():N}";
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
    public void OnlyTheAuditDoorOpensTheAuditTable()
    {
        // البابُ هو النافذةُ الوحيدةُ إلى جدولِ السجلِّ: فيهِ تُقطَعُ الحقولُ عندَ حدِّ
        // العمودِ، ويُصحا السطرُ من الأسرارِ، وتُسمّى الحالةُ، ويبتلعُ الكاتبُ خطأَهُ.
        // أيُّ إدراجةٍ بيدِ خدمةٍ أخرى تعنيَ سطرًا لا حالةَ لهُ ولا سببَ — وهوَ ما كانَ.
        var offenders = new List<string>();
        foreach (var file in SourceFiles())
        {
            var relative = Relative(file);
            if (string.Equals(relative, "Services/AuditService.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            var code = StripCommentLines(File.ReadAllText(file));
            foreach (var pattern in new[]
            {
                @"AuditLogs\s*\.\s*(?:Add|AddRange|Update|UpdateRange|Remove|RemoveRange)\s*\(",
                @"\bnew\s+AuditLog\b",
                @"(?i)INSERT\s+INTO\s*""?`?Audit",
            })
            {
                foreach (Match hit in Regex.Matches(code, pattern))
                {
                    var line = code[..hit.Index].Count(c => c == '\n') + 1;
                    offenders.Add($"{relative}:{line} {hit.Value.Trim()}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "سطرُ تدقيقٍ يُكتبُ بغيرِ AuditService — فلا حالةٌ ولا سببٌ ولا حجابٌ:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("Services/CashBoxService.cs", "CashBoxTransaction")]
    [InlineData("Services/SalesInvoiceService.cs", "SalesInvoiceCOGS")]
    [InlineData("Services/PurchaseInvoiceService.cs", "PurchaseInvoicePayable")]
    public void EveryMirrorBreakIsWitnessedThroughTheDoorWithCauseAndOutcome(string file, string entity)
    {
        var code = File.ReadAllText(Path.Combine(RepositoryRoot(),
            file.Replace('/', Path.DirectorySeparatorChar)));

        var witness = Regex.Match(code,
            @"_audit\.Log\(\s*""JournalMirrorFailed""\s*,\s*""" + Regex.Escape(entity) + @"""(?<call>[\s\S]{0,400}?)\);");
        Assert.True(witness.Success,
            $"لا شاهدَ مرآةً باسمِ «{entity}» في {file}: فشلُ الترحيلِ يُمحى ولا يُعدُّ.");

        // السببُ داخلَ السطرِ لا في سجلَّ الخادمِ وحدَهُ: شاشةُ التدقيقِ تُفتحُ للناظرِ بعدَ
        // أسبوع، وسجلُّ الحاويةِ تدورُ عليهِ الريحُ.
        Assert.Contains("ex.Message", witness.Groups["call"].Value);

        // والحالةُ صراحةً «Failed»: فالمتغيّرُ الافتراضيُّ «Success» ولو تُرِكَ لكانَ
        // «فشلٌ» أخضرَ في عدّادِ الفشلِ، وهوَ بالضبطِ ما أبقَى هذهِ الفجوةَ ثلاثَ جولاتٍ.
        Assert.EndsWith("\"Failed\"", witness.Groups["call"].Value.Trim());

        // والأثرُ الكاملُ يبقى في السجلِّ: البابُ يلتقطُ الرسالةَ، والمتتبّعُ يلتقطُ
        // المكدّسَ — لا واحدٌ بدلَ الآخرِ.
        var before = code[..witness.Index];
        Assert.Contains("catch", before);
        Assert.Contains("_logger.LogError(ex,", before);
    }

    [Fact]
    public void FailureScreensCountByOutcomeSoTheDoorMustNameIt()
    {
        // عدّادُ الشاشةِ لا يعدُّ السطورَ بل الحالاتِ: «Failed» و«Denied»، فسطرٌ بلا
        // حالةٍ لا تَرَهُ الشاشةُ ولو كانَ نصّهُ «فشلَ الترحيلُ» صريحاً.
        var reader = Source("Controllers", "AuditController.cs");
        Assert.Contains("a.Outcome == \"Failed\"", reader);

        // والبابُ لا يفتَرِضُ الفشلَ لأحدٍ: افتراضُهُ نجاحٌ، فمن لا يسمّي ينجو صامتاً.
        var door = Source("Services", "AuditService.cs");
        Assert.Contains("string outcome = \"Success\"", door);
    }

    [MySqlFact]
    public async Task WitnessOfALedgerFailureInsideTheMoneyTransactionSurvivesTheCommit()
    {
        // هذهِ صورةُ فاتورةِ بيعٍ تحفظُ نفسَها ثمَ تنكسرُ عندَ ترحيلِ التكلفةِ: الشاهدُ
        // يُكتبُ داخلَ المعاملةِ المفتوحةِ، فبقاؤهُ بعدَ الالتزامِ ليسَ مفروغاً منهُ —
        // لو فتحَ البابُ وصلاً آخرَ من نفسِهِ لانقسمَ المالُ بينَ وصلةٍ تلتزمُ ووصلةٍ تُترَكُ،
        // ولصارَ الشاهدُ الذي كُتِبَ للحراسةِ سببَ الانقسامِ.
        var causeText = "";
        await using (var context = NewContext())
        {
            var ledger = new AccountingService(context);
            await ledger.InitializeDefaultChartOfAccountsAsync();

            await using var tx = await context.Database.BeginTransactionAsync();
            await Post(ledger, "MIRROR-WITNESS-1");

            var failed = false;
            try
            {
                await Post(ledger, "MIRROR-WITNESS-1");
            }
            catch (Exception ex)
            {
                failed = true;
                causeText = ex.Message;
                await Door(context).Log("JournalMirrorFailed", "SalesInvoiceCOGS", 7,
                    $"تكلفةُ مبيعاتِ الفاتورةِ لم تُرحَّلْ إلى دفترِ القيدِ: {ex.Message}", "Failed");
            }

            Assert.True(failed, "لم يفشلْ الترحيلُ المكرّرُ: لا شيءَ يُقاسُ هنا.");
            await tx.CommitAsync();
        }

        await using (var reader = NewContext())
        {
            var row = Assert.Single(await reader.AuditLogs.AsNoTracking().ToListAsync());
            Assert.Equal("JournalMirrorFailed", row.Action);
            Assert.Equal("SalesInvoiceCOGS", row.Entity);
            Assert.Equal("Failed", row.Outcome);
            Assert.NotNull(row.Details);
            Assert.Contains("لم تُرحَّلْ", row.Details);
            Assert.Contains(causeText, row.Details);
        }
    }

    [MySqlFact]
    public async Task ABrokenAuditWriteNeverAbortsTheMoneyTransaction()
    {
        // الكتابةُ إذا تعذّرَ تمشي والمالُ أمامَها: جدولُ السجلِّ نفسِهِ محذوفٌ هنا، وهوَ
        // أقصىُ ما يُصابُ بهِ البابُ. لو تعدّى الاستثناءُ لكانتِ الفاتورةُ تُلغى لأنَّ
        // الشاهدَ لم يُكتَبْ — قلبَ الأولويّةِ، ولذلكَ يبقى الضلعُ مُقاساً لا موثوقاً.
        await DropAuditTableAsync();

        await using (var context = NewContext())
        {
            await using var tx = await context.Database.BeginTransactionAsync();
            context.Clients.Add(new Client { Username = "mirror-money-survivor", FullName = "باقٍ" });
            await context.SaveChangesAsync();

            var thrown = await Record.ExceptionAsync(() => Door(context).Log(
                "JournalMirrorFailed", "SalesInvoiceCOGS", 9, "سببٌ بلا جدولٍ", "Failed"));

            Assert.Null(thrown);
            await tx.CommitAsync();
        }

        await using (var reader = NewContext())
        {
            Assert.Equal(1, await reader.Clients
                .CountAsync(c => c.Username == "mirror-money-survivor"));
        }
    }

    [MySqlFact]
    public async Task ARolledBackTransactionTakesItsWitnessWithIt()
    {
        // لا شاهدَ على مالٍ لم يقعْ: المعاملةُ تراجعُ فالسطرُ راجعٌ معَها. لو بقيَ لعدّتْهُ
        // الشاشةُ كسرَ مرآةٍ في فاتورةٍ لا وجودَ لها، وهوَ إنذارٌ كاذبٌ بثمنٍ حقيقيٍ.
        await using (var context = NewContext())
        {
            await using var tx = await context.Database.BeginTransactionAsync();
            await Door(context).Log("JournalMirrorFailed", "PurchaseInvoicePayable", 11,
                "مقابلُ فاتورةِ الشراءِ لم يُرحَّلْ إلى دفترِ القيدِ: تراجعٌ", "Failed");
            await tx.RollbackAsync();
        }

        await using (var reader = NewContext())
        {
            Assert.Empty(await reader.AuditLogs.AsNoTracking().ToListAsync());
        }
    }

    private static async Task Post(AccountingService ledger, string reference)
        => await ledger.PostJournalEntryAsync(
            "قيدُ مرآةٍ للاختبارِ",
            new Dictionary<string, decimal> { ["1201"] = 100m },
            new Dictionary<string, decimal> { ["4101"] = 100m },
            DateTime.Now, "auto:sales", reference);

    private static AuditService Door(AppDbContext context)
        => new(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private async Task DropAuditTableAsync()
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using (var probe = new MySqlCommand(
            "SELECT TABLE_NAME FROM information_schema.TABLES "
            + "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME LIKE '%udit%' LIMIT 1", connection))
        {
            var table = Convert.ToString(await probe.ExecuteScalarAsync());
            Assert.False(string.IsNullOrEmpty(table), "لم يُعثر على جدولِ السجلِّ في القاعدةِ الرَميَّةِ.");
            await using var drop = new MySqlCommand($"DROP TABLE `{table}`", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL mirror-witness tests.";
        }
    }
}
