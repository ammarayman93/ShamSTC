using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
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
/// حارسُ العقدِ (#12/٨): البطاقةُ لا تخزِنُ ليرةً — لا في نموذجِ EF ولا في القرصِ ولا في
/// نصِّ الشيفرةِ. القرارُ (ق١=أ) أنَّ الليرةَ قراءةٌ من سعرِ اليومِ، والحركاتُ والفواتيرُ
/// مجمَّدةٌ بلقطتِها، فمَن أضافَ عمودَ «SellPriceSyp» على Products لاحقاً ظنَّهُ أصلحَ
/// البطاقةَ وقد بدأَ للتوِّ تاريخاً من الأرقامِ اليتيمةِ: لا يُرى كسرُهُ في يومِ إضافتِهِ،
/// بل في ميزانِ عامٍ لاحقٍ لا يسألُهُ أحدٌ.
///
/// الطبقاتُ أربعٌ لأنَّ الكسرَ يأتي من أيِّها: نموذجُ الكيانِ (حارسٌ بلا قاعدةٍ ولا اتصالٍ،
/// فيُرى في أيِّ تشغيلٍ سريعٍ)، ومخطَّطُ INFORMATION_SCHEMA الحيُّ (عمودٌ أُضيفَ بـALTER
/// يدويٍّ لا مرورَ لهُ في النموذجِ)، وموضعُ الاستعمالُ الواحدُ لليرةِ (قراءةٌ وكتابةٌ في
/// MaterialService وحدَهُ، فمسلكٌ ثانٍ يحسبُها بسعرٍ آخرَ يُخلِفُ وعدَ الشاشةِ)، والوثيقةُ
/// (عقدٌ لا يقرؤهُ أحدٌ كعقدٍ يُعادُ كسرُهُ بثقةٍ).
/// </summary>
public sealed class CardLiraColumnGuardTests
{
    // ==================== طبقةُ النموذجِ: لا اتصالَ ولا قاعدةَ ====================

    /// <summary>بطاقةُ المادة رقمانِ وعملَةٌ ووسمٌ: لا خاصيةً اسمُها يحملُ «Syp». العمودُ
    /// الليرِيُّ على البطاقةِ لا يكسرُ حساباً واحداً بل يُبطِلُ سببَ القرارِ كلِّهِ، فلا
    /// يُترَكُ لمراجعةِ شيفرةٍ تقرأُ سطراً واحداً في ملفٍ من أربعٍ وستينَ سطراً.</summary>
    [Fact]
    public void TheCardModelCarriesNoLiraProperty()
    {
        using var context = ModelPlate();
        var card = context.Model.FindEntityType(typeof(Product))!;
        Assert.NotNull(card);

        var names = card.GetProperties().Select(p => p.Name).ToList();
        Assert.Contains("CostPrice", names);
        Assert.Contains("SellPrice", names);
        Assert.Contains("PriceCurrency", names);
        Assert.Contains("PriceManualOverride", names);

        Assert.Empty(names.Where(n => n.Contains("Syp", StringComparison.OrdinalIgnoreCase)));
        Assert.Empty(names.Where(n => n.Contains("Lira", StringComparison.OrdinalIgnoreCase)));
        // رقمٌ واحدٌ لكلِّ حقلٍ في العمودِ، لا نسخةٌ ليرِيَّةٌ موازيةٌ تُحدَّثُ نصفَ مرةٍ.
        Assert.Equal(2, names.Count(n => n.EndsWith("Price", StringComparison.Ordinal) && !n.Contains("Manual")));
    }

    /// <summary>اللقطةُ مكانُها سطرُ المستندِ: لو رحلَتِ الليرةُ إلى البطاقةِ لكانتِ
    /// الفاتورةُ القديمةُ تُقرأُ بسوقِ اليومِ، وهو ما منعَهُ القرارُ في وجهِهِ الآخرِ.
    /// الحارسُ يثبتُ وجودَ العمودينِ لا عدمَ وجودِهما، وإلا كانَ الصمتُ في «لا عمودَ على
    /// البطاقةِ» نجاحاً زائفاً لأنَّ أحداً نسيَ العمودينِ حيثُ يجبانِ.</summary>
    [Fact]
    public void TheSnapshotColumnsLiveOnTheInvoiceLines()
    {
        using var context = ModelPlate();

        foreach (var type in new[] { typeof(SalesInvoiceItem), typeof(PurchaseInvoiceItem) })
        {
            var entity = context.Model.FindEntityType(type)!;
            Assert.NotNull(entity);
            var names = entity.GetProperties().Select(p => p.Name).ToList();
            Assert.Contains("PriceSyp", names);
            Assert.Contains("ExchangeRate", names);

            // لا لقطةَ مقروءةٌ من عمودٍ غيرِ مَضبوطِ الدقّةِ: ١٨,٢ لليرةِ و١٨,٤ للسعرِ،
            // وهي الدقّةُ التي وقَّعَ بها المرقِّعُ في DatabaseUpgrader.
            Assert.Equal(18, entity.FindProperty("PriceSyp")!.GetPrecision());
            Assert.Equal(2, entity.FindProperty("PriceSyp")!.GetScale());
            Assert.Equal(18, entity.FindProperty("ExchangeRate")!.GetPrecision());
            Assert.Equal(4, entity.FindProperty("ExchangeRate")!.GetScale());
        }
    }

    // ==================== طبقةُ الشيفرةِ: موضعٌ واحدٌ لكلِّ حسابٍ ====================

    /// <summary>نصُّ بطاقةِ المادةِ نفسُهُ لا يذكرُ ليرةً: الحارسُ الانعكاسيُّ يرى النموذجَ
    /// بعدَ بنائِهِ، وهذا يرى الوعدَ قبلَ بنائِهِ — تعليقُ «عمودٌ ليرِيٌّ قادمٌ» في الملفِ
    /// يُقرأُ عقدًا في مراجعةٍ لاحقةٍ، ولا شيءَ فيهِ يُخزَّنُ.</summary>
    [Fact]
    public void TheCardSourceNeverNamesALiraColumn()
    {
        var source = StripComments(File.ReadAllText(RepoFile("Models", "Product.cs")));
        Assert.DoesNotContain("Syp", source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PriceManualOverride", source, StringComparison.Ordinal);
    }

    /// <summary>اليرقانِ الحسابيانِ لهما أبوابٌ معدودةٌ بأسمائِها في الشيفرةِ الحيّةِ:
    /// `ShelfPriceLira` عندَ قراءةِ البطاقةِ (سطرانِ في `MaterialService`)، و`PriceFromLira`
    /// عندَ كتابةِ اليدِ (سطرانِ في `MaterialService`) وعندَ ردِّ لقطةٍ مُجمَّدةٍ إلى عملةِ
    /// البطاقةِ (سطرٌ في `SalesInvoiceService` على مسارِ الإلغاءِ). البابانِ لا سيّانِ عندَ
    /// الحارسِ، لكنَّهما مختلفانِ عندَ الحسابِ: بابُ البطاقةِ يقرَأُ سوقَ اللحظةِ، وبابُ
    /// الفاتورةِ يقرَأُ سعرَ المستندِ المخزونَ معَهُ — فلا يُفتحُ ثالثٌ بسكونةٍ. مسلكٌ جديدٌ
    /// يحسبُ الليرةَ بسعرِ لحظةٍ غيرِ التي رأَتها الشاشةُ، فيبقى رقمانِ مختلفانِ باسمٍ واحدٍ.</summary>
    [Fact]
    public void TheLiraHelpersHaveCountedDoorsEach()
    {
        AssertLiraHelperDoors("ShelfPriceLira(", ("Services/MaterialService.cs", 2));
        AssertLiraHelperDoors("PriceFromLira(",
            ("Services/MaterialService.cs", 2),
            ("Services/SalesInvoiceService.cs", 1));
    }

    /// <summary>بابُ اليدِ الليريّةِ هو تحديثُ البطاقةِ لا إنشاؤُها: البطاقةُ الجديدةُ تُسعَّرُ
    /// بعملةِها، واليدُ الليريّةُ تحتاجُ سوقاً محفوظاً تُترَجَمُ منهُ (حاجزُ الخدمةِ نفسِهِ).
    /// والأرقامُ اختياريةٌ: فراغُ الطلبِ «لم تُكتَبْ يدٌ» لا «صِفرٌ ليرةٍ»، ومن قرأَ null
    /// صفرًا أسقَطَ ثمنَ رفٍّ كاملٍ بصمتِ الإرسالِ.</summary>
    [Fact]
    public void TheHandDoorIsTheUpdateDtoAndItsNumbersAreOptional()
    {
        var source = File.ReadAllText(RepoFile("DTOs", "MaterialDtos.cs"));
        var created = Slice(source, "public class CreateMaterialDto", "public class UpdateMaterialDto");
        Assert.DoesNotContain("Syp", created, StringComparison.Ordinal);

        var updated = Slice(source, "public class UpdateMaterialDto", "public class AdjustStockDto");
        Assert.Contains("public decimal? CostPriceSyp { get; set; }", updated, StringComparison.Ordinal);
        Assert.Contains("public decimal? SellPriceSyp { get; set; }", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("public decimal CostPriceSyp", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("public decimal SellPriceSyp", updated, StringComparison.Ordinal);
    }

    /// <summary>ترقيةُ المخطَّطِ تضيفُ اللقطةَ لجدولَي الأسطرِ فقط، ولا تُضيفُ عمودَ ليرةٍ
    /// إلى البطاقةِ: مرقِّعٌ يضيفُ «Syp» إلى Products لاحقاً يملأُ القرصَ بما يمنعُهُ
    /// النموذجُ، فتبقى القاعدةُ مُرقّاةٌ والشيفرةُ تقرأُ غيرَها — وهو وجهُ الكسرِ الذي لا
    /// تراهُ اختباراتُ EnsureCreated.</summary>
    [Fact]
    public void TheUpgraderAddsLiraColumnsToLineTablesOnly()
    {
        var source = File.ReadAllText(RepoFile("Data", "DatabaseUpgrader.cs"));

        var tables = Regex.Matches(source, "AddLineSnapshotColumns\\(\"([^\"]+)\"\\)")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "SalesInvoiceItems", "PurchaseInvoiceItems" }, tables);

        // اللقطةُ كلُّها في كتلةٍ واحدةٍ مُسمّاةٍ: لا يُضافُ عمودُ ليرةٍ في أيِّ خطوةٍ
        // أخرى من المرقِّعِ (خطوةٌ نايِمةٌ في فرعٍ تالٍ تُرقِّي Products بلا علمٍ).
        var block = Slice(source, "void AddLineSnapshotColumns(string table)", "وسمُ اليدِ على البطاقةِ");
        Assert.Contains("ADD COLUMN PriceSyp DECIMAL(18,2) NULL", block, StringComparison.Ordinal);
        Assert.Contains("ADD COLUMN ExchangeRate DECIMAL(18,4) NULL", block, StringComparison.Ordinal);

        var rest = source.Replace(block, string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("PriceSyp", rest, StringComparison.Ordinal);
        Assert.Empty(Regex.Matches(rest, "ADD COLUMN\\s+`?\\w*Syp"));

        // وسمُ اليدِ على البطاقةِ موجودٌ، وهو كلُّ ما تضيفُهُ الترقيةُ إليها في هذا العقدِ.
        Assert.Contains("ADD COLUMN PriceManualOverride", source, StringComparison.Ordinal);
    }

    // ==================== طبقةُ القرصِ الحيِّ ====================

    /// <summary>لا عمودَ في Products اسمُهُ فيه «Syp» ولا «Lira»، ولا «PriceSyp» بينَ
    /// أعمدةِ البطاقةِ — والجدولانِ الموقَّعانِ يحملانِ اللقطةَ فعلاً. السؤالُ عن
    /// INFORMATION_SCHEMA لا عن النموذجِ لأنَّ الترقيةَ قد تجري على قاعدةٍ أُضيفَ إليها
    /// عمودٌ بيدٍ، والنموذجُ لا يسألُ القرصَ عن رأيِهِ.</summary>
    [MySqlFact]
    public async Task TheSavedSchemaHasNoLiraColumnOnCards()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await using (var context = db.CreateContext())
        {
            context.Products.Add(new Product
            {
                Code = "ART-GUARD-CARD", Name = "بطاقةُ حارسٍ", Unit = "قطعة",
                CostPrice = 40m, SellPrice = 52m, PriceCurrency = "USD",
                Quantity = 1, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        var cardColumns = await ColumnsOfAsync(db, "Products");
        Assert.NotEmpty(cardColumns);
        Assert.Empty(cardColumns.Where(c => c.Contains("Syp", StringComparison.OrdinalIgnoreCase)));
        Assert.Empty(cardColumns.Where(c => c.Contains("Lira", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("PriceManualOverride", cardColumns);

        foreach (var table in new[] { "SalesInvoiceItems", "PurchaseInvoiceItems" })
        {
            var columns = await ColumnsOfAsync(db, table);
            Assert.Contains("PriceSyp", columns);
            Assert.Contains("ExchangeRate", columns);
        }
    }

    /// <summary>سطرُ Products الخامُ بعدَ يدٍ ليريّةٍ: لا اسمَ عمودٍ ليرِيٍّ ولا قيمةَ
    /// ليرِيَّةٌ مختبئةٌ في خانةٍ أخرى (لا ١٥٦٠٠٠ ولا ١٥٦٠٣٢). رقمُ الدولارِ ووسمُ اليدِ
    /// هما كلُّ ما بقيَ، ثم يتغيَّرُ السوقُ فتتحركُ ليرةُ القراءةِ وحدَها ويبقى الصفُّ
    /// بصمتِهِ — وهو قولُ القرارِ لا قولُ التعليقِ، لأنَّ البصمةَ تُقرأُ من القرصِ.</summary>
    [MySqlFact]
    public async Task AHandLiraPriceLeavesNoLiraBytesOnTheRow()
    {
        await using var db = await RadioTestDb.CreateAsync();
        int id;
        await using (var context = db.CreateContext())
        {
            var card = new Product
            {
                Code = "ART-GUARD-HAND", Name = "راوترٌ بيدٍ ليريّةٍ", Unit = "قطعة",
                CostPrice = 40m, SellPrice = 52m, PriceCurrency = "USD",
                Quantity = 1, MinStockAlert = 5, IsActive = true, CreatedAt = DateTime.Now
            };
            context.Products.Add(card);
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD", Rate = MorningRate, EffectiveDate = DateTime.Now, Source = "Manual"
            });
            await context.SaveChangesAsync();
            id = card.Id;
        }

        await using (var context = db.CreateContext())
        {
            var saved = await Materials(context).Update(id, new UpdateMaterialDto
            {
                Name = "راوترٌ بيدٍ ليريّةٍ",
                SellPriceSyp = 156_000m
            });
            Assert.Equal(12.19m, saved.SellPrice);           // ١٥٦٠٠٠ ÷ ١٢٬٨٠٠ = ١٢٫١٨٧٥ ← ١٢٫١٩
            Assert.Equal(156_032.00m, saved.SellPriceSyp);    // الليرةُ تُقرأُ من الدولارِ المخزونِ
            Assert.True(saved.PriceManualOverride);
        }

        var connectionString = ConnectionString(db);
        var before = await RowFingerprintAsync(connectionString, id);
        Assert.Contains("SellPrice=12.19", before, StringComparison.Ordinal);
        // TINYINT(1) يقرؤهُ السائقُ booleanاً: الوسمُ حاضرٌ في القرصِ لا في الجوابِ فقط.
        Assert.Contains("PriceManualOverride=True", before, StringComparison.Ordinal);
        Assert.DoesNotContain("156000", before, StringComparison.Ordinal);
        Assert.DoesNotContain("156032", before, StringComparison.Ordinal);
        Assert.DoesNotContain("Syp", before, StringComparison.OrdinalIgnoreCase);

        await using (var context = db.CreateContext())
        {
            // السوقُ يتحرَّكُ بتحديثِ صفِّ اليومِ لا بإدراجِ غدٍ: RateAsync لا يرى إلا ما
            // EffectiveDate < نهايةِ اليومِ، فالصفُّ المؤجَّلُ كان يبقى مختفياً عن الرفِّ
            // حسبَ ساعةِ التشغيلِ — بوابةٌ تفشلُ مساءً وتنجحُ صباحاً ليست بوابةً.
            var todaysRate = await context.ExchangeRates
                .Where(r => r.Currency == "USD")
                .OrderByDescending(r => r.EffectiveDate)
                .FirstAsync();
            todaysRate.Rate = 13_000m;
            await context.SaveChangesAsync();

            var reRated = await Materials(context).GetById(id);
            Assert.Equal(12.19m, reRated.SellPrice);
            Assert.Equal(158_470.00m, reRated.SellPriceSyp);  // ١٢٫١٩ × ١٣٬٠٠٠ — القراءةُ وحدَها تحرَّكَت
        }

        Assert.Equal(before, await RowFingerprintAsync(connectionString, id));
    }

    // ==================== طبقةُ الوثيقةِ ====================

    /// <summary>العقدُ المكتوبُ يطابقُ العقدَ المنفَّذَ: DATABASE.md تسمّي الأعمدةَ
    /// الباقيةَ على البطاقةِ وتنفي العمودَ الليرِيَّ، وAPI.md تسمّي البابَ الذي يرفُضُ
    /// المفتاحَ المشعَلَ والمكوِّنَ الذي يرسمُ السطرَينِ. وثيقةٌ تُخبِرُ بعمودٍ لا وجودَ
    /// لهُ أخطرُ من لا وثيقةٍ: عليها يُبنى قرارُ نافذةِ نشرٍ.</summary>
    [Fact]
    public void TheDocsTellTheSameContractTheModelEnforces()
    {
        var database = File.ReadAllText(RepoFile("DATABASE.md"));
        Assert.Contains("لا عمودَ ليرِيَّ على", database, StringComparison.Ordinal);
        Assert.Contains("PriceManualOverride", database, StringComparison.Ordinal);

        var cardRow = database.Split('\n').Single(l => l.StartsWith("| `Products` |", StringComparison.Ordinal));
        Assert.DoesNotContain("Syp", cardRow, StringComparison.OrdinalIgnoreCase);

        var api = File.ReadAllText(RepoFile("API.md"));
        Assert.Contains("goods_auto_update_on_rate_change", api, StringComparison.Ordinal);
        Assert.Contains("PriceMirror", api, StringComparison.Ordinal);
        Assert.Contains("CostPriceSyp", api, StringComparison.Ordinal);
    }

    // ==================== أدواتُ الطبقاتِ ====================

    private const decimal MorningRate = 12_800m;

    /// <summary>سياقٌ يُبنى من نصِّ اتصالٍ لا من قاعدةَ: النموذجُ يُحمَّلُ بالكسلِ ولا
    /// يُفتَحُ اتصالٌ عندَ سؤالِ `Model`، فيبقى الحارسُ في طبقةِ unit السريعَةِ لا في
    /// صفيحةِ MySQL.</summary>
    private static AppDbContext ModelPlate()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql("Server=localhost;Database=unused;User=test", new MySqlServerVersion(new Version(8, 0, 36)))
            .Options;
        return new AppDbContext(options,
            new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));
    }

    /// <summary>الأبوابُ مسمّاةٌ عدداً وموضعاً: كلُّ ملفٍ ينادي النداءَ يُذكَرُ معَ عددِ
    /// أسطرِهِ، فلا يفتحُ طورٌ باباً رابعَ بزيادةِ رقمٍ في قائمةٍ ولا بسكونةٍ. النداءُ
    /// يُحسَبُ مُوصلاً بـ`GoodsPricing.` فلا يُحسَبَ تعريفُهُ في Helpers نداءً، والاختباراتُ
    /// مستثناةٌ لأنَّ دعاءَها قياسٌ لا مسلكُ تشغيلٍ.</summary>
    private static void AssertLiraHelperDoors(string helper, params (string File, int Calls)[] doors)
    {
        var root = RepositoryRoot();
        var pattern = Regex.Escape("GoodsPricing." + helper);
        var found = Directory
            .GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(IsProjectSource)
            .Select(file => (path: Normalize(file.Substring(root.Length).TrimStart('/', '\\')),
                             calls: Regex.Matches(File.ReadAllText(file), pattern).Count))
            .Where(h => h.calls > 0)
            .OrderBy(h => h.path, StringComparer.Ordinal)
            .ToList();

        var expected = doors
            .Select(d => (path: Normalize(d.File), calls: d.Calls))
            .OrderBy(d => d.path, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected, found);
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static string ConnectionString(RadioTestDb db)
    {
        using var context = db.CreateContext();
        return context.Database.GetConnectionString()
               ?? throw new InvalidOperationException("لا نصَّ اتصالٍ للسياقِ المعزولِ.");
    }

    private static Task<List<string>> ColumnsOfAsync(RadioTestDb db, string table) =>
        db.QueryStringsAsync(
            $"SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
            $"AND TABLE_NAME = '{table}' ORDER BY ORDINAL_POSITION");

    /// <summary>بصمةُ صفٍّ كاملٍ: اسمُ العمودِ وقيمتُهُ كما يراهُما القرصُ، لكلِّ الأعمدةِ
    /// بلا قائمةٍ يدويّةٍ — لأنَّ القائمةَ اليدويّةَ تتوقَفُ عندَ اليومِ الذي كُتِبَت فيهِ،
    /// وعمودُ الغدِ هو ما يجيئُ سائلًا.</summary>
    private static async Task<string> RowFingerprintAsync(string connectionString, int id)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand($"SELECT * FROM Products WHERE Id = {id}", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "البطاقةُ غائبةٌ عن القرصِ.");

        var cells = new List<string>();
        for (var i = 0; i < reader.FieldCount; i++)
            cells.Add($"{reader.GetName(i)}={(reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))}");
        return string.Join(";", cells);
    }

    private static MaterialService Materials(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
            CostWitnessKit.For(context));

    private static bool IsProjectSource(string file)
    {
        var path = Normalize(file);
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var cut in new[] { "/obj/", "/bin/", "/TestResults/", "/frontend/", "/tools/" })
            if (path.Contains(cut, StringComparison.OrdinalIgnoreCase)) return false;
        return !path.Contains("/tests/", StringComparison.OrdinalIgnoreCase);
    }

    private static string Slice(string source, string from, string until)
    {
        var start = source.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"مقطعٌ مفقودٌ: {from}");
        var end = source.IndexOf(until, start, StringComparison.Ordinal);
        Assert.True(end > start, $"نهايةُ المقطعِ مفقودةٌ: {until}");
        return source.Substring(start, end - start);
    }

    /// <summary>تعليقانِ لا تمريرٌ واحدٌ: كتلةُ `/* */` بسطرٍ واحدٍ ثم أسطرُ `//`، ومن مزَجَ
    /// الوسومِ في نمطٍ واحدٍ بـSingleline أكلَ أولُ «//» بقيَّةَ الملفِ.</summary>
    private static string StripComments(string source) => Regex.Replace(
        Regex.Replace(source, @"(?<![\w/])/\*.*?\*/", string.Empty, RegexOptions.Singleline),
        @"^\s*//.*$", string.Empty, RegexOptions.Multiline);

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقودٌ: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبارِ.");
        return directory!.FullName;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL card-lira contract guards.";
        }
    }
}
