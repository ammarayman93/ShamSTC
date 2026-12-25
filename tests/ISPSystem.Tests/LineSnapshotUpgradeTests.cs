using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// المرحلةُ الأولى من #12: لقطةُ السطرِ. السطرُ في الفاتورةِ والشراءِ لا يحفظُ اليومَ
/// إلا الرقمَ، فبطاقةٌ ليرِيّةٌ في فاتورةٍ دولارِيّةٍ تُقسَمُ على سعرِ رأسِها ويصيرُ
/// «130,000 ليرة» مئةً وثلاثينَ ألفَ دولارٍ في كلِّ تقرير. الترقيةُ تضيفُ ثلاثةَ أعمدةٍ
/// `nullable`: `ExchangeRate` و`PriceSyp` على سطريِ المستندَينِ، و`PriceManualOverride`
/// على البطاقةِ. البرهانُ على نسخةٍ رَميَّةٍ لا على قاعدةٍ فارغةٍ: الأعمدةُ تُسقطُ ثمَّ
/// تعودُ، والصفُّ القديمُ يبقى رقمُهُ حرفاً بحرفٍ ولا تُخمَّنُ لهُ لقطةٌ، والترقيةُ
/// الثانيةُ لا تُغيّرُ بنيةً ولا بياناتٍ. وحاجزٌ آخرُ يضمنُ أن النموذجَ والمرقّعَ لا
/// ينفصلانِ: قاعدةٌ تبنيها EF يجبُ أن تُطابقَ قاعدةً رقّعَها المرقّعُ عموداً عموداً.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class LineSnapshotUpgradeTests
{
    private const string SalesItems = "SalesInvoiceItems";
    private const string PurchaseItems = "PurchaseInvoiceItems";

    private static readonly (string Table, string Column, string Type)[] SnapshotColumns =
    {
        (SalesItems, "ExchangeRate", "decimal(18,4)"),
        (SalesItems, "PriceSyp", "decimal(18,2)"),
        (PurchaseItems, "ExchangeRate", "decimal(18,4)"),
        (PurchaseItems, "PriceSyp", "decimal(18,2)"),
        ("Products", "PriceManualOverride", "tinyint(1)"),
    };

    /// <summary>
    /// نسخةٌ مُلقاةٌ: تُبنى القاعدةُ بالنموذجِ الحاليِّ ثمَّ تُسقطُ منها أعمدةُ اللقطةِ،
    /// فتصيرَ كقاعدةٍ لم تعرفْ #12 قطُّ — ولا يُترَكُ الاختبارُ يصفُّ عموداً موجوداً.
    /// </summary>
    [MySqlFact]
    public async Task SnapshotColumnsReturnNullableAndOldLinesKeepTheirNumbers()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedMixedHistoryAsync(db);

        var before = await HistoryProjectionAsync(db);
        // القياسُ على الفراغِ قياسٌ على لا شيء: سطرٌ من كلِّ قسمٍ مطلوبٌ قبلَ أيِّ
        // مقارنةٍ، وإلا مرَّ «لم يَتَغَيَّرْ شيءٌ» لأنَّ شيئاً لم يُسألْ عنهُ.
        Assert.Equal(7, before.Count);
        Assert.Contains(before, r => r.StartsWith("ART-LIRA|", StringComparison.Ordinal)
            && OrdinalText.In("130000.00|150000.00|<null>", r));
        Assert.Contains(before, r => r.StartsWith("ART-USD|", StringComparison.Ordinal)
            && OrdinalText.In("40.00|100.00|USD", r));

        await DropSnapshotColumnsAsync(db);
        foreach (var (table, column, _) in SnapshotColumns)
            Assert.True(string.IsNullOrEmpty(await ColumnTypeAsync(db, table, column)),
                $"{table}.{column} كانَ موجوداً قبلَ الإسقاطِ — السؤالُ لا يسألُ ترقيةً.");

        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column, type) in SnapshotColumns)
            Assert.Equal($"{type}|YES", await ColumnTypeAsync(db, table, column));

        // القديمُ لا يُمَسُّ: لا رقمٌ يتغيّرُ ولا لقطةٌ تُخمَّنُ لسطرٍ لم يوقّعْ عليها.
        Assert.Equal(before, await HistoryProjectionAsync(db));
        Assert.Equal("0", await db.ScalarAsync(
            $"SELECT COUNT(*) FROM {SalesItems} WHERE ExchangeRate IS NOT NULL OR PriceSyp IS NOT NULL"));
        Assert.Equal("0", await db.ScalarAsync(
            $"SELECT COUNT(*) FROM {PurchaseItems} WHERE ExchangeRate IS NOT NULL OR PriceSyp IS NOT NULL"));
        // ولا وسمَ يدٍ بالافتراضِ: بطاقةٌ لم تَمسّسْها يدٌ لا تُوسَمُ لأنَّ الترقيةَ مرَّتْ.
        Assert.Equal("0", await db.ScalarAsync(
            "SELECT COUNT(*) FROM Products WHERE PriceManualOverride IS NOT NULL"));

        // إعادةُ الترقيةِ: لا عبارةُ إخفاقٍ، ولا بنيةٌ تتحرّكُ، ولا صفٌّ يُعادُ تقييمُهُ.
        var schema = await SchemaFingerprintAsync(db);
        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }
        Assert.True(schema == await SchemaFingerprintAsync(db),
            "إعادةُ الترقيةِ غيّرت بنيةَ السطورِ والبطاقاتِ");
        Assert.Equal(before, await HistoryProjectionAsync(db));
    }

    /// <summary>
    /// النموذجُ والمرقّعُ مصدرانِ للمخططِ نفسِهِ: EF تبني من `HasPrecision`، والمرقّعُ
    /// يكتبُ DECIMAL(18,4)/(18,2)/TINYINT(1) نصّاً. انفصالُهما يعني أنَّ قاعدةً جديدةً
    /// تُقرأُ غيرَ القديمةِ — وبلا اتّساعٍ معلنٍ في النموذجِ تُبنى اللقطةُ DECIMAL(65,30).
    /// </summary>
    [MySqlFact]
    public async Task TheModelAndThePatcherAgreeOnEverySnapshotColumnType()
    {
        await using var upgraded = await RadioTestDb.CreateAsync();
        await DropSnapshotColumnsAsync(upgraded);
        using (var context = upgraded.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        await using var modeled = await RadioTestDb.CreateAsync();
        foreach (var (table, column, _) in SnapshotColumns)
        {
            var patched = await ColumnTypeAsync(upgraded, table, column);
            var built = await ColumnTypeAsync(modeled, table, column);
            Assert.False(string.IsNullOrEmpty(built),
                $"{table}.{column} ليس في مخططِ النموذجِ — HasPrecision أو الخاصيةُ غائبةٌ.");
            Assert.Equal(patched, built);
        }
    }

    /// <summary>بطاقتانِ: ليرِيّةٌ قديمةٌ (بلا وسمِ عملةٍ) ودولارِيّةٌ، وفاتورةُ بيعٍ وشراءٍ
    /// تخلطانِهما تحتَ رأسٍ واحدٍ بسعرِ يومٍ معلَنٍ — وهي الحالةُ التي لا لقطةَ لسطورِها.</summary>
    private static async Task SeedMixedHistoryAsync(RadioTestDb db)
    {
        await using var context = db.CreateContext();
        var liraCard = new Product
        {
            Code = "ART-LIRA", Name = "بطاقةٌ ليرِيّةٌ قديمة", Unit = "قطعة",
            CostPrice = 130000m, SellPrice = 150000m, PriceCurrency = null, Quantity = 4,
            IsActive = true, CreatedAt = new DateTime(2026, 3, 4, 9, 0, 0)
        };
        var usdRouter = new Product
        {
            Code = "ART-USD", Name = "راوترٌ دولارِيّ", Unit = "قطعة",
            CostPrice = 40m, SellPrice = 100m, PriceCurrency = "USD", Quantity = 6,
            IsActive = true, CreatedAt = new DateTime(2026, 3, 4, 9, 0, 0)
        };
        context.Products.AddRange(liraCard, usdRouter);

        context.SalesInvoices.Add(new SalesInvoice
        {
            InvoiceNumber = "INV-OLD-1", ClientName = "شارٍ قديم", Date = new DateTime(2026, 3, 9, 11, 0, 0),
            SubTotal = 130100m, Total = 130100m, PaidAmount = 130100m, PaymentStatus = "Paid",
            Currency = "USD", ExchangeRate = 15000m, TotalBase = 130100m * 15000m,
            Items = new List<SalesInvoiceItem>
            {
                new() { Product = usdRouter, ProductName = usdRouter.Name, ProductCode = usdRouter.Code,
                        Quantity = 1m, UnitPrice = 100m, LineTotal = 100m },
                new() { Product = liraCard, ProductName = liraCard.Name, ProductCode = liraCard.Code,
                        Quantity = 1m, UnitPrice = 130000m, LineTotal = 130000m },
            }
        });

        context.PurchaseInvoices.Add(new PurchaseInvoice
        {
            InvoiceNumber = "PUR-OLD-1", SupplierName = "مورّدٌ قديم", Date = new DateTime(2026, 3, 7, 10, 0, 0),
            SubTotal = 80m, Total = 80m, PaidAmount = 80m, PaymentStatus = "Paid",
            Currency = "USD", ExchangeRate = 15000m, TotalBase = 80m * 15000m,
            Items = new List<PurchaseInvoiceItem>
            {
                new() { Product = usdRouter, ProductName = usdRouter.Name, ProductCode = usdRouter.Code,
                        Quantity = 2m, UnitCost = 40m, LineTotal = 80m },
            }
        });

        await context.SaveChangesAsync();
    }

    private static async Task DropSnapshotColumnsAsync(RadioTestDb db)
    {
        await db.ExecuteAsync($"ALTER TABLE {SalesItems} DROP COLUMN ExchangeRate, DROP COLUMN PriceSyp");
        await db.ExecuteAsync($"ALTER TABLE {PurchaseItems} DROP COLUMN ExchangeRate, DROP COLUMN PriceSyp");
        await db.ExecuteAsync("ALTER TABLE Products DROP COLUMN PriceManualOverride");
    }

    /// <summary>قراءُ التاريخِ كلُّهُ: أرقامُ السطورِ القديمةُ ورأسُها وما على البطاقتينِ
    /// من أرقامٍ وعملةٍ — لا العمودُ الجديدُ وحدَهُ، لأنَّ «القديمُ لا يُمَسُّ» نفيٌ لكلِّ
    /// بابِ تقييمٍ لا لمشهدٍ واحدٍ. لا تُقرأُ اللقطةُ هنا: صفرُها أو فراغُها سؤالٌ آخرُ.</summary>
    private static async Task<List<string>> HistoryProjectionAsync(RadioTestDb db)
    {
        var rows = new List<string>();
        rows.AddRange(await db.QueryStringsAsync(
            @"SELECT CONCAT_WS('|', Code, Name, CAST(CostPrice AS CHAR), CAST(SellPrice AS CHAR),
                IFNULL(PriceCurrency, '<null>'), CAST(Quantity AS CHAR))
              FROM Products ORDER BY Id"));
        rows.AddRange(await db.QueryStringsAsync(
            @"SELECT CONCAT_WS('|', InvoiceNumber, Currency, CAST(ExchangeRate AS CHAR), CAST(Total AS CHAR), CAST(TotalBase AS CHAR))
              FROM SalesInvoices ORDER BY Id"));
        rows.AddRange(await db.QueryStringsAsync(
            $@"SELECT CONCAT_WS('|', SalesInvoiceId, ProductCode, CAST(Quantity AS CHAR),
                CAST(UnitPrice AS CHAR), CAST(LineTotal AS CHAR)) FROM {SalesItems} ORDER BY Id"));
        rows.AddRange(await db.QueryStringsAsync(
            @"SELECT CONCAT_WS('|', InvoiceNumber, Currency, CAST(ExchangeRate AS CHAR), CAST(Total AS CHAR), CAST(TotalBase AS CHAR))
              FROM PurchaseInvoices ORDER BY Id"));
        rows.AddRange(await db.QueryStringsAsync(
            $@"SELECT CONCAT_WS('|', PurchaseInvoiceId, ProductCode, CAST(Quantity AS CHAR),
                CAST(UnitCost AS CHAR), CAST(LineTotal AS CHAR)) FROM {PurchaseItems} ORDER BY Id"));
        return rows;
    }

    /// <summary>بنيةُ ما يُرقّعُ لا بنيةُ القاعدةِ كلِّها: الأعمدةُ الستةُ المطالبةُ بالعملاتِ
    /// على الجداولِ الثلاثةِ، لأنَّ الفهرسَ أو جدولَ الراديو ليسا سؤالَ هذه المرحلةِ.</summary>
    private static async Task<string> SchemaFingerprintAsync(RadioTestDb db)
        => string.Join(";", await db.QueryStringsAsync(
            @"SELECT CONCAT(TABLE_NAME, '.', COLUMN_NAME, '=', COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
              FROM information_schema.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE()
                AND ((TABLE_NAME IN ('SalesInvoiceItems', 'PurchaseInvoiceItems') AND COLUMN_NAME IN ('ExchangeRate', 'PriceSyp'))
                  OR (TABLE_NAME = 'Products' AND COLUMN_NAME IN ('PriceCurrency', 'PriceManualOverride')))
              ORDER BY TABLE_NAME, COLUMN_NAME"));

    private static async Task<string> ColumnTypeAsync(RadioTestDb db, string table, string column)
    {
        var rows = await db.QueryStringsAsync(
            $@"SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE) FROM information_schema.COLUMNS
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");
        return rows.Count == 0 ? "" : rows[0];
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: ترقيةُ المخططِ قياسٌ على مخزنٍ حقيقيٍّ لا على ذاكرةٍ.";
        }
    }
}
