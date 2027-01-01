using System;
using System.Linq;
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
/// رقمُ الفاتورةِ هو مرجعُها في الدفترِ وفي فمِ الموظفِ وعلى الورقةِ: رقمٌ واحدٌ لفاتورتينِ
/// معناه دفعةٌ تُغلِقُ سنداً لم يُدفَعْ لهُ، ومطالبةٌ تجمعُ سطرَينِ باسمٍ واحدٍ ولا يميّزُهُما
/// المحاسبُ. الناسخُ (InvoiceService.NextNumber) يحرسُ نفسَهُ بالقراءةِ قبلَ الكتابةِ لا
/// بالمخزنِ، وتعليقُهُ في سطرِ 72 يعترفُ: «لا فهرس فريد في قاعدة البيانات يوقف ذلك» — فبابانِ
/// لا يتشاركانِ ChangeTracker (تجديدٌ من شاشةٍ + مؤقّتُ الفوترةِ، أو نسختاِ التطبيقِ نفسِها)
/// يقرآنِ الدفترَ خالياً ويقترحانِ الرقمَ نفسَه.
///
/// ثلاثُ طبقاتٍ تُغلَقُ هنا، والقياسُ على مخزنٍ حقيقيٍّ لا على النموذجِ وحدَه: الإعلانُ في
/// AppDbContextِ يصلُ MySQL فعلاً (سؤالُ information_schema عن NON_UNIQUE)، والمخزنُ يردُّ
/// التكرارَ برقمِ الخطأِ 1062 وباسمِ الفهرسِ نفسِه، والحاجزُ لا يتوسّعُ: رقمٌ مختلفٌ يمرُّ
/// والفراغُ (NULL) يتكرّرُ بلا حدٍّ كما في سطورِ ما قبلَ الوسمِ. الأختانِ الحديثتانِ
/// (SalesInvoice وPurchaseInvoice) مُعلَّقتا الرقمِ من قبلُ — هذا الفاتورةُ القديمةُ الأقدمُ.
/// </summary>
public sealed class InvoiceNumberUniquenessDbTests : IAsyncLifetime
{
    private string _server;
    private string _databaseName;
    private string _connectionString;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;
    private int _clientId;

    public async Task InitializeAsync()
    {
        _server = IsolatedMySqlGuard.ServerConnectionString();
        if (_server == null) return;

        _databaseName = $"shamstc_invnum_{Guid.NewGuid():N}";
        IsolatedMySqlGuard.RequireDatabase(_databaseName);

        var admin = new MySqlConnectionStringBuilder(_server) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci",
                connection);
            await command.ExecuteNonQueryAsync();
        }

        _connectionString = new MySqlConnectionStringBuilder(_server) { Database = _databaseName }.ToString();
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString)).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(),
            NullLogger<SecretProtector>.Instance);

        await using var ctx = new AppDbContext(_options, _secrets);
        await ctx.Database.EnsureCreatedAsync();

        var client = new Client
        {
            Username = "invnum@test",
            Password = "not-a-real-hash",
            FullName = "مشترِكُ رقمِ الفاتورةِ",
            Phone = "0900000001",
            Status = "Active",
            PaymentStatus = "Pending",
            CreatedAt = DateTime.Now,
        };
        ctx.Clients.Add(client);
        await ctx.SaveChangesAsync();
        _clientId = client.Id;
    }

    public async Task DisposeAsync()
    {
        if (_databaseName == null) return;
        var admin = new MySqlConnectionStringBuilder(_server) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", connection);
        await command.ExecuteNonQueryAsync();
    }

    private AppDbContext Ctx() => new(_options, _secrets);

    private static Invoice Inv(string number, int clientId) => new()
    {
        InvoiceNumber = number,
        ClientId = clientId,
        SubTotal = 100m,
        Tax = 0m,
        Discount = 0m,
        Total = 100m,
        Date = DateTime.Now,
        DueDate = DateTime.Now.AddDays(7),
        IsPaid = false,
        Status = "Pending",
    };

    // ===== الطبقتانِ النصّيتانِ: النموذجُ والمرقّعُ معاً =====

    [Fact]
    public void Model_DeclaresTheSameUniquenessAsItsSisters()
    {
        // الترقيةُ وحدها تُغفلُ قاعدةً جديدةً تنشأُ من النموذجِ مباشرةً (EnsureCreated).
        var model = Source("Data", "AppDbContext.cs");
        Assert.Contains("modelBuilder.Entity<Invoice>().HasIndex(i => i.InvoiceNumber).IsUnique()",
            model, StringComparison.Ordinal);

        // والاسمُ واحدٌ في الطبقتينِ: نموذجٌ يُولَّدُ لهُ IX_ وترقيةٌ تسألُ عن UX_ يعني
        // فهرسينِ على عمودٍ واحدٍ يُعادُ ترتيبُهُما مع كلِّ فاتورةٍ. القياسُ على اللوحَةِ
        // المعزولةِ (2026-12-31) أظهرَ أنَّ رسالةَ 1062 تحملُ اسمَ الفهرسِ، فالاسمُ
        // المشتركُ هو ما يجعلُ الرفضَ مقروءاً: «invoices.UX_Invoices_InvoiceNumber».
        Assert.Contains(".HasDatabaseName(\"UX_Invoices_InvoiceNumber\")", model,
            StringComparison.Ordinal);
        Assert.Contains("UX_Invoices_InvoiceNumber", Source("Data", "DatabaseUpgrader.cs"),
            StringComparison.Ordinal);

        // والطولُ مسمّىً في النموذجِ لا في المرقّعِ وحدَهُ: فرقُ النموذجِ (IMigrationsModelDiffer)
        // يسبقُ الكتلةَ اليدويةَ فيُصدِرُ «CREATE UNIQUE INDEX `UX_…» بنفسِهِ، وعلى لقطةٍ
        // تحملُ العمودَ longtext ردَّهُ MySQL 1170 يُسجَّلُ في قائمةِ الإخفاقِ — مقيسٌ
        // 2026-12-31: الفهرسُ يُبنى في النهايةِ بطولٍ من المرقّعِ، والبوابةُ حمراءُ بسطرٍ
        // واحدٍ لا يُذكرُ فيهِ اسمُ مَن ألقاهُ. بلا هذا الطولِ في النموذجِ تُصانُ القاعدةُ
        // الجديدةُ ويُسقِطُ المسارُ القديمُ نفسَهُ.
        Assert.Contains(".HasPrefixLength(64)", model, StringComparison.Ordinal);
    }

    [Fact]
    public void Upgrade_CountsTheLedgerBeforeBuildingTheIndex()
    {
        var upgrader = Source("Data", "DatabaseUpgrader.cs");

        Assert.Contains("UX_Invoices_InvoiceNumber", upgrader, StringComparison.Ordinal);
        // الفهرسُ الفريدُ على دفترٍ يحملُ تكراراً يفشلُ ويُبطئُ الإقلاعَ كلَّهُ، فالعدُّ أولاً،
        // والعدُّ يسألُ القطعةَ التي يفرِّقُ عليها الفهرسُ لا القيمةَ كلَّها: عمودٌ longtext
        // يُبنى مفتاحُهُ على بادئةٍ، فلو عُدَّتِ القيمةُ كلُّها لمرَّ رقمٌ يشاركُ غيرَهُ
        // بادئتَهُ ثمَّ ردَّ CREATE بالخطأِ 1062 بلا رسالةٍ عربيةٍ.
        Assert.Contains("AS k FROM Invoices WHERE InvoiceNumber IS NOT NULL",
            upgrader, StringComparison.Ordinal);
        Assert.Contains("GROUP BY k HAVING COUNT(*) > 1", upgrader, StringComparison.Ordinal);
        // المفتاحُ بطولٍ مسمّىً: بلاهُ يرفضُهُ MySQL بالخطأِ 1170 على longtext، وهو المقيسُ
        // حيّاً على لقطةِ المخططِ القديمةِ (2026-12-31) — فهرسٌ لا يُبنى وسجلُّ إخفاقٍ وحدهُ
        // يخبرُ، و«RestoredLegacyDatabaseUpgrade...» يُحمَرُ عليهِ.
        Assert.Contains("Indexed(\"Invoices\", \"InvoiceNumber\", invoiceKeyPrefix)", upgrader,
            StringComparison.Ordinal);
        Assert.Contains("LEFT(InvoiceNumber, {invoiceKeyPrefix})", upgrader, StringComparison.Ordinal);
        // والطولُ واحدٌ في الطبقتينِ مسمّىً بالرقمِ: إن اختلفَ الرَّقمانِ عدَّ المرقّعُ قطعةً
        // غيرَ التي يفرِّقُ عليها الفهرسُ، فتُكتَبُ الرسالةُ العربيةُ عن تكرارٍ لا يُحرَسُ
        // ويُترَكُ تكرارٌ عُدَّ ولم يُمسَكْ.
        Assert.Contains("const int invoiceKeyPrefix = 64;", upgrader, StringComparison.Ordinal);
        // الفراغُ («») تكرارٌ في MySQL لا استثناءٌ كما في NULL: لا يُبنى فهرسٌ فوقَ دفترٍ
        // فيه رقمٌ فارغٌ مرّتينِ، بل يُسجَّلُ العطلُ ويُمسَّكُ يدويّاً.
        Assert.Contains("الفهرسُ الفريدُ مؤجَّلٌ حتى تُصحَّحَ الدفاتر", upgrader, StringComparison.Ordinal);
    }

    // ===== الطبقةُ الثالثةُ: المخزنُ نفسُه =====

    /// <summary>
    /// السؤالُ على المخزنِ لا على الذاكرةِ: فهرسٌ في النموذجِ لم يصلُ الجدولَ يساوي صفرَ حمايةٍ.
    /// STATISTICS يجيبُ عن الاسمِ وعمودِهِ و NON_UNIQUE = صفرٍ، فالحارسُ فريدٌ لا مجرّدَ قراءةٍ.
    /// و«العمودُ طويلٌ» جزءٌ من الجوابِ لا تفصيلٌ: الطولُ 64 هو ما يجعلُ العبارةَ مقبولةً
    /// عندَ MySQL، وفهرسٌ بلا قطعةٍ على longtext لا يُبنى أصلاً — فالبوابةُ تقيسُ الشكلَ
    /// الذي يحمي، لا وجودَ اسمٍ في الكتالوجِ.
    /// </summary>
    [MySqlFact]
    public async Task FreshSchema_BuildsTheIndexAsUniqueOnTheColumn()
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT COLUMN_NAME, NON_UNIQUE, SUB_PART FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Invoices'
            AND INDEX_NAME = 'UX_Invoices_InvoiceNumber'";
        await using var reader = await command.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal("InvoiceNumber", reader.GetString(0));
        Assert.False(reader.GetInt64(1) != 0);
        // NULL هنا ليست صفرَ حمايةٍ بل انعدامَ عبارةٍ: بلا قطعةٍ يردُّ MySQL الفهرسَ 1170
        // فلا يُبنى، والكتالوجُ لا يخبرُ بشيءٍ — فالسؤالُ عن القيمةِ لا عن غيابِها.
        Assert.False(await reader.IsDBNullAsync(2));
        Assert.Equal(64L, reader.GetInt64(2));
        Assert.False(await reader.ReadAsync());
    }

    /// <summary>
    /// السباقُ كما يقعُ، لا كما يُتخيَّلُ: البابُ الثاني سألَ NextNumberَ فالرقمُ «شاغرٌ» في
    /// نظرِهِ، وبينَ سؤالِهِ وكتابةِ السطرِ حجزَ بابٌ آخرُ الرقمَ نفسَهُ في المخزنِ. بلا الفهرسِ
    /// يمرُّ السطرانِ، ومعَهُ يردُّ MySQL الخطأَ 1062 باسمِ الفهرسِ — لا خطأً عامّاً ولا عطلَ
    /// عمودٍ آخرَ — ولا يبقى إلا السطرُ الأولُ.
    /// </summary>
    [MySqlFact]
    public async Task ANumberThatLookedFree_IsRefusedOnceAnotherDoorTakesIt()
    {
        await using var proposing = Ctx();
        var number = await InvoiceService.NextNumber(proposing, "RACE", _clientId);

        await using (var winner = Ctx())
        {
            winner.Invoices.Add(Inv(number, _clientId));
            await winner.SaveChangesAsync();
        }

        proposing.Invoices.Add(Inv(number, _clientId));
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => proposing.SaveChangesAsync());

        var mysql = Assert.IsAssignableFrom<MySqlException>(refused.InnerException);
        Assert.Equal(1062, mysql.Number);
        Assert.Contains("UX_Invoices_InvoiceNumber", mysql.Message, StringComparison.Ordinal);

        await using var proof = Ctx();
        Assert.Equal(1, await proof.Invoices.CountAsync(i => i.InvoiceNumber == number));
    }

    /// <summary>
    /// الحاجزُ يردُّ التكرارَ وحدَهُ: رقمٌ مختلفٌ يمرُّ كما هوَ، و`null` تتكرَّرُ لأنَّ MySQLَ
    /// يستثنيها من الفهرسِ الفريدِ، فسطورُ ما قبلَ الوسمِ لا تُقصى ولا تُملَأ تخميناً. أمّا
    /// السلسلةُ الفارغةُ («») فقيمةٌ كغيرِها تُعَدُّ تكراراً — والفرقُ بينَهما هو ما يجعلُ
    /// عدَّ المرقّعِ يسألُ `IS NOT NULL` وحدهُ.
    /// بلا هذا السطرِ كان يصلحُ أيُّ فهرسٍ فريدٍ آخرَ أن يخضرَ الاختبارُ على حسابِ شاشةٍ تعمل.
    /// </summary>
    [MySqlFact]
    public async Task LegalVariants_StillPassTheGuardUntouched()
    {
        await using var ctx = Ctx();
        ctx.Invoices.Add(Inv("RACE-OK-0001", _clientId));
        ctx.Invoices.Add(Inv("RACE-OK-0002", _clientId));
        ctx.Invoices.Add(Inv(null, _clientId));
        ctx.Invoices.Add(Inv(null, _clientId));
        await ctx.SaveChangesAsync();

        await using var proof = Ctx();
        Assert.Equal(2, await proof.Invoices.CountAsync(i =>
            i.InvoiceNumber == "RACE-OK-0001" || i.InvoiceNumber == "RACE-OK-0002"));
        Assert.Equal(2, await proof.Invoices.CountAsync(i => i.InvoiceNumber == null));
    }

    private static string Source(params string[] parts)
    {
        var root = RepositoryRoot();
        var path = System.IO.Path.Combine(root, System.IO.Path.Combine(parts));
        Assert.True(System.IO.File.Exists(path), $"ملفٌّ مفقود: {path}");
        return System.IO.File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
        return directory.FullName;
    }

    /// <summary>
    /// «SHAMSTC_TEST_MYSQL» غيرُ مضبوطٍ يعني قياساً على لا شيءَ: السؤالُ عن NON_UNIQUE في
    /// information_schema يطلبُ مخزناً، فالSkipُ معلنٌ لا نجاحٌ صامتٌ.
    /// </summary>
    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الفهرسُ الفريدُ قياسٌ على مخزنٍ حقيقيٍّ لا على ذاكرةٍ.";
        }
    }
}
