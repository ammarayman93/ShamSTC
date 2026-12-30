using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// رصيدٌ لا مصدرَ لهُ لا يُعتمَدُ: ورقةُ جردٍ تاريخيةٌ تُثبِتُ يومَ العدِّ لا يومَ الإدخالِ (#12/٢).
///
/// استيرادُ ShamTechPOS كتبَ في 30/11 أرصدةً باسمِهِ، والجردُ الفعليُّ كانَ في 18/11 — اثنا
/// عشرَ يوماً من الحركةِ تُنسَبُ إلى رفٍّ لم يُرَدَّ عليهِ سؤالٌ: من أينَ هذا الرقمُ؟ والمحرِّكُ
/// كانَ يقرأُ البطاقةَ ولا يسألُ السجلَّ، فأيُّ تسويةٍ لاحقةٍ تبني على أساسٍ لا شاهدَ لهُ.
///
/// الورقةُ هنا لا تُمحِي ولا تُبدِّلُ: نسبتُها حركةٌ قائمةٌ كتابةٌ في عمودينِ فارغينِ
/// (ReferenceId وSourceLineId)، وتاريخُ العدِّ يسبقُ تاريخَ الإدخالِ في صفٍّ واحدٍ، والسطرُ
/// الذي لا يفسِّرُ رصيدَ الرفِّ يُرفَضُ بسببٍ مسمّى ولا يُعتمَدُ نصفَ اعتمادٍ. ومن راجعَ
/// نفسَهُ بعدَ يومٍ لا يجدُ رصيدَهُ مرّتينِ، ومن فكَّ النسبةَ بقيَتِ الحركةُ كمّا هي.
/// </summary>
public class HistoricalStockCountTests
{
    private static readonly DateTime CountDate = new DateTime(2026, 11, 18);
    private const string RouterCard = "ART-COUNT-ROUTER";
    private const string LampCard = "ART-COUNT-LAMP";
    private const string CableCard = "ART-COUNT-CABLE";

    private static readonly string[] CountTables = { "StockCountDocuments", "StockCountLines" };

    // العقدُ مكتوبُ اليدِ: النوعُ وقابليةُ الفراغِ والقيمةُ الافتراضيّةُ كما تُقرؤُها القاعدةُ.
    // «-» تعني لا افتراضيّاً — والنموذجُ لا يضعُ افتراضيّاً لعمودٍ منطقيٍّ، فمن كتبَهُ في
    // المرقّعِ اختلفَتِ القاعدتانِ بصمتٍ لا برقمٍ.
    private static readonly (string Table, string Column, string Spec)[] CountContract =
    {
        ("StockCountDocuments", "DocumentNumber", "varchar(32)|YES|-"),
        ("StockCountDocuments", "CountDate", "datetime(6)|NO|-"),
        ("StockCountDocuments", "EnteredAt", "datetime(6)|NO|-"),
        ("StockCountDocuments", "Scope", "varchar(16)|YES|-"),
        ("StockCountDocuments", "SourceReference", "varchar(96)|YES|-"),
        ("StockCountDocuments", "Status", "varchar(16)|YES|-"),
        ("StockCountDocuments", "WarehouseId", "int|YES|-"),
        ("StockCountDocuments", "ApprovedBy", "int|YES|-"),
        ("StockCountDocuments", "ApprovedAt", "datetime(6)|YES|-"),
        ("StockCountDocuments", "Notes", "longtext|YES|-"),
        ("StockCountLines", "StockCountDocumentId", "int|NO|-"),
        ("StockCountLines", "ProductId", "int|NO|-"),
        ("StockCountLines", "WarehouseId", "int|NO|-"),
        ("StockCountLines", "Quantity", "decimal(18,3)|NO|-"),
        ("StockCountLines", "UnitCost", "decimal(18,2)|YES|-"),
        ("StockCountLines", "CostSource", "varchar(16)|YES|-"),
        ("StockCountLines", "SourceVerified", "tinyint(1)|NO|-"),
    };

    private static readonly (string Table, string Column, string Rule)[] CountDeleteRules =
    {
        ("StockCountLines", "StockCountDocumentId", "RESTRICT"),
        ("StockCountLines", "ProductId", "RESTRICT"),
        ("StockCountLines", "WarehouseId", "RESTRICT"),
        ("StockCountDocuments", "WarehouseId", "SET NULL"),
    };

    /// <summary>الورقةُ تُرسَمُ من حركةِ الاستيرادِ لا من البطاقةِ: «ما عُدَّ» هوَ ما خرجَ منَ
    /// الملفِّ إلى السجلِّ، والبطاقةُ الحيّةُ قد تكونُ عدَّلَها أحدٌ بعدَ العدِّ.</summary>
    [MySqlFact]
    public async Task DraftIsDrawnFromTheImportMovementNotFromTheCard()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");

        var line = Assert.Single(draft.Lines);
        Assert.Equal(12m, line.CountedQuantity);
        Assert.Equal(12m, line.ShelfQuantity);
        Assert.Equal(1, line.MovementCount);
        Assert.True(line.SourceVerified);
        Assert.Null(line.RejectionReason);
        Assert.Equal("Card", line.CostSource);
        Assert.Equal(30m, line.UnitCost);
        Assert.Equal(1, draft.VerifiedLines);
        Assert.Equal(0, draft.UnverifiedLines);
    }

    /// <summary>رفٌّ لا يُنتِجُهُ سجلُّهُ سطرٌ مرفوضٌ بسببٍ مسمّى، والورقةُ كلُّها لا تُوقَّعُ
    /// بسطرٍ واحدٍ غامضٍ: نصفُ تسويةٍ معتمدةٍ أخطرُ على الميزانِ من تسويةٍ معلَّقةٍ.</summary>
    [MySqlFact]
    public async Task UnexplainableShelfIsRefusedByNameNotSilently()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        // يدٌ في القاعدةِ تُنقصُ الرفَّ بلا حركةٍ: هذا بعينِهِ الرصيدُ الذي لا يفسِّرُهُ مصدرٌ.
        await db.ExecuteAsync($"UPDATE ProductStocks SET Quantity = Quantity - 1 WHERE ProductId = " +
            $"(SELECT Id FROM Products WHERE Code = '{RouterCard}')");

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");

        var line = Assert.Single(draft.Lines);
        Assert.False(line.SourceVerified);
        Assert.Equal("سجلُّ الحركةِ لا يُنتِجُ رصيدَ الرفِّ", line.RejectionReason);
        Assert.Equal(1, draft.UnverifiedLines);

        var error = await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(draft, userId: null));
        Assert.Contains("بلا مصدرٍ مُفسَّرٍ", error.Message);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
    }

    /// <summary>النسبةُ تُثبِتُ ولا تُغيِّرُ: العمودانِ يمتلئانِ، والكمّيَةُ والتاريخُ والاتجاهُ
    /// تبقى حرفياً كما كتبَها الاستيرادُ — لا عكسَ ولا إعادةَ كتابةٍ لبياناتٍ سابقةٍ.</summary>
    [MySqlFact]
    public async Task AttributionLinksTheMovementWithoutTouchingItsNumbers()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var before = await db.MovementRowAsync(RouterCard);
        Assert.Null(before.ReferenceId);
        Assert.Null(before.SourceLineId);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var documentId = await db.CreateCount().ApproveBaselineAsync(draft, userId: null);

        var after = await db.MovementRowAsync(RouterCard);
        Assert.Equal(before.Quantity, after.Quantity);
        Assert.Equal(before.Date, after.Date);
        Assert.Equal(before.Direction, after.Direction);
        Assert.Equal("Import", after.ReferenceType);
        Assert.Equal(documentId, after.ReferenceId);
        Assert.NotNull(after.SourceLineId);

        // الورقةُ تحملُ تاريخَ العدِّ لا ساعةَ الإدخالِ: الفرقُ اثنا عشرَ يوماً من الحركةِ
        // لا يُقرأُ من أيِّ عمودٍ آخرَ، ومن خلطَهما بنى رصيدَ 18/11 ببيعِ 29/11.
        var stored = await db.ScalarAsync($"SELECT DATE_FORMAT(CountDate, '%Y-%m-%d') FROM StockCountDocuments WHERE Id = {documentId}");
        Assert.Equal("2026-11-18", stored);
        Assert.Equal("Approved", await db.ScalarAsync($"SELECT Status FROM StockCountDocuments WHERE Id = {documentId}"));
        Assert.Equal(1, await db.CountAsync("StockCountLines"));
    }

    /// <summary>لا يُحسَبُ الرصيدُ مرّتينِ: بعدَ اعتمادِ الورقةِ لا يبقى للاستيرادِ صاحبٌ
    /// فارغٌ يُنسَبُ إليهِ، ومن حاولَ ثانيةً يُرفَضُ بلفظِ الازدواجِ لا بصمتِ التحديثِ.</summary>
    [MySqlFact]
    public async Task ApprovedSourceIsNeverCountedTwice()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var first = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        await count.ApproveBaselineAsync(first, userId: null);

        var again = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var line = Assert.Single(again.Lines);
        Assert.False(line.SourceVerified);
        Assert.Contains("لا يُحسَبُ الرصيدُ مرّتينِ", line.RejectionReason);

        await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(again, userId: null));
        Assert.Equal(1, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>التراجعُ عنِ الورقةِ يُمحُو نسبتَها لا أثرَ الحركةِ: العمودانِ يفرغانِ وتبقى
    /// الكمّيَةُ والتاريخُ، فالسجلُّ شاهدٌ لا مسودّةٌ تُعادُ رسمُها.</summary>
    [MySqlFact]
    public async Task UnattributionClearsTheLinkAndKeepsTheMovement()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        var documentId = await count.ApproveBaselineAsync(draft, userId: null);

        var released = await db.CreateCount().UnattributeAsync(documentId);

        Assert.Equal(1, released);
        var movement = await db.MovementRowAsync(RouterCard);
        Assert.Null(movement.ReferenceId);
        Assert.Null(movement.SourceLineId);
        Assert.Equal(12m, movement.Quantity);
        Assert.Equal("Draft", await db.ScalarAsync($"SELECT Status FROM StockCountDocuments WHERE Id = {documentId}"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>جوابُ السؤالِ الذي لا تسألُهُ المنصةُ اليومَ: كم على الرفِّ نهايةَ يومِ العدِّ،
    /// وما دخلَ وخرجَ بعدَهُ، وكم بقِيَ عندَ مساءِ كلِّ يومٍ — والعددُ يُنسَبُ إلى الورقةِ.</summary>
    [MySqlFact]
    public async Task BalanceTrailAnswersEveryDayAfterTheCount()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var routerId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        await count.ApproveBaselineAsync(draft, userId: null);

        // صادرٌ بعدَ العدِّ بسبعةِ أيامٍ: لا بدَّ أنْ يظهرَ يومَهُ لا يومَ الورقةِ.
        await db.PostOutAsync(routerId, warehouseId, 5m, new DateTime(2026, 11, 25));
        await db.PostOutAsync(routerId, warehouseId, 2m, new DateTime(2026, 11, 27));

        var trail = await db.CreateCount().GetBalanceTrailAsync(routerId, warehouseId, CountDate,
            new DateTime(2026, 11, 30));

        Assert.Equal(12m, trail.OpeningQuantity);
        Assert.Contains("ورقةُ جردٍ", trail.OpeningSource);
        Assert.Equal(new[] { new DateTime(2026, 11, 25), new DateTime(2026, 11, 27) },
            trail.Days.Select(d => d.Date).ToArray());
        Assert.Equal(5m, trail.Days[0].OutQty);
        Assert.Equal(7m, trail.Days[0].Closing);
        Assert.Equal(2m, trail.Days[1].OutQty);
        Assert.Equal(5m, trail.Days[1].Closing);
        Assert.Equal(5m, trail.ClosingQuantity);
    }

    /// <summary>مسردُ الثمنِ المجهولِ يسمّي رفوفاً لا ثمنَ لها ولا يخترعُ لها واحداً: قيمةُ
    /// المخزونِ وربحُ العامِ كلاهما يُبنى على هذا الفراغِ، ومن ملأَهُ بصفرٍ قرَأَ بضاعةً مجاناً.</summary>
    [MySqlFact]
    public async Task CostGapRegisterNamesUnpricedShelvesOnly()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(LampCard, quantity: 7m, cost: 0m, asOf: CountDate);

        var gaps = await db.CreateCount().GetCostGapsAsync();

        var gap = Assert.Single(gaps);
        Assert.Equal(LampCard, gap.Code);
        Assert.Equal(7m, gap.Quantity);

        var draft = await db.CreateCount().AnalyzeBaselineAsync(CountDate, "ShamTechPOS backup 30/11");
        Assert.Equal(2, draft.Lines.Count);
        Assert.Equal(1, draft.UnpricedLines);
        Assert.Contains(draft.Lines, l => l.Code == LampCard && l.CostSource == "Unpriced" && l.UnitCost == null);
        Assert.Contains(draft.Lines, l => l.Code == RouterCard && l.SourceVerified);
    }

    /// <summary>لوحةُ المطابقةِ تُعرِضُ الثلاثةَ ولا تمزجُها: السجلُّ يقولُ اثنتي عشرةَ،
    /// والرفُّ إحدى عشرةَ بيدٍ في القاعدةِ، والبطاقةُ اثنتا عشرةَ، والورقةُ غائبةٌ فتُسمّى
    /// غائبةً. من مزجَ الأرقامَ أعادَ الرفَّ إلى السجلِّ بصمتٍ وسمّاهُ تسويةً.</summary>
    [MySqlFact]
    public async Task TheBoardSeparatesLedgerShelfAndSheet()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.ExecuteAsync($"UPDATE ProductStocks SET Quantity = Quantity - 1 WHERE ProductId = " +
            $"(SELECT Id FROM Products WHERE Code = '{RouterCard}')");

        var board = await db.CreateSettlement().GetDifferencesAsync(CountDate);

        var line = Assert.Single(board.Rows);
        Assert.Equal(12m, line.LedgerQuantity);
        Assert.Equal(11m, line.ShelfQuantity);
        Assert.Equal(12m, line.CardQuantity);
        Assert.Null(line.CountedQuantity);
        Assert.Equal(-1m, line.ShelfLedgerGap);
        Assert.Equal(0m, line.SheetLedgerGap);
        Assert.Equal("لا ورقةَ، والرفُّ لا يُنتِجُهُ السجلُّ", line.Cause);

        // لا يدَ تُطلَبُ هنا: الفروقةُ بينَ الرفِّ والسجلِّ صدعٌ في المصدرِ لا قرارُ عدٍّ،
        // فتسويتُها بحركةٍ تُخرِجُ السؤالَ من السجلِّ بدلَ أن تجيبَ عنهُ.
        Assert.False(line.Actionable);
        Assert.Equal(1, board.UnexplainedRows);
        Assert.Equal(0, board.CountedRows);
        Assert.Equal(1m, board.GapUnits);
    }

    /// <summary>رفٌّ بكمّيَةٍ ولا حركةَ حولَهُ يُسمّى باسمِهِ: «لا فروقةَ» عليهِ كذبةٌ، لأنَّ
    /// السجلَّ لا يعلمُ عنهُ شيئاً فيصيرُ الصفرُ رقمينِ متساويينِ لا غيابَ دليلٍ.</summary>
    [MySqlFact]
    public async Task AShelfWithNoLedgerIsNamedNotFlattened()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 0m, asOf: CountDate);

        // السجلُّ يُمحى من المنصّةِ لا من الشاشةِ: هذا بعينِهِ الرفُّ الذي بقيَ بعدَ ترحيلٍ
        // لم تُبقِ حركةً تشرحُهُ — البطاقةُ تقرَأُ خمسةً والدفترُ لا يقولُ شيئاً.
        await db.ExecuteAsync($"DELETE FROM MaterialMovements WHERE ProductId = " +
            $"(SELECT Id FROM Products WHERE Code = '{LampCard}')");

        var board = await db.CreateSettlement().GetDifferencesAsync(CountDate);

        var naked = board.Rows.Single(r => r.Code == LampCard);
        Assert.Equal(0m, naked.LedgerQuantity);
        Assert.Equal(5m, naked.ShelfQuantity);
        Assert.Equal(5m, naked.CardQuantity);
        Assert.Equal(5m, naked.ShelfLedgerGap);
        Assert.Equal("رفٌّ لا سجلَّ لهُ", naked.Cause);
        Assert.False(naked.Actionable);

        var withLedger = board.Rows.Single(r => r.Code == RouterCard);
        Assert.Equal("لا ورقةَ جردٍ", withLedger.Cause);
        Assert.Equal(1, board.UnexplainedRows);
    }

    /// <summary>الورقةُ حين تُرفَعُ تُغلِقُ سطرَها بيدٍ تسمّي ورقَتَها: حركةُ صادرٍ واحدةٌ
    /// «تسويةُ جردٍ» لا تعديلُ صفٍّ، والبطاقةُ تمشي معَ الرفِّ، والحركةُ الأصليةُ تبقى كما
    /// هيَ — لا عكسَ ولا محوَ رقمٍ سابقٍ.</summary>
    [MySqlFact]
    public async Task ASheetClosesItsLineWithAWitnessedMovement()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11 موقَّعةٌ");
        // العدُّ على الورقةِ ثمانيَ قطعٍ: الرقمُ يُصحَّحُ في مسوّدةِ الشاشةِ لا في السجلِّ.
        draft.Lines[0].CountedQuantity = 8m;
        await count.ApproveBaselineAsync(draft, userId: null);

        // الساعةُ الماضيَّةُ تُقرَأُ ولا تُغلَقُ: الرفُّ عندَ مساءِ 18/11 اثنتا عشرةَ كما قرَأَهُ
        // السجلُّ يومَئذٍ، والورقةُ ثمانيَ — الفروقةُ ثابتةٌ لكنَّ اليدَ عليها مرفوضةٌ، لأنَّ
        // حركةَ اليومِ لا تصلحُ رقمَ الأمسِ بل تُثبِتُ رقمَ اليومِ.
        var then = await db.CreateSettlement().GetDifferencesAsync(CountDate);
        var past = Assert.Single(then.Rows);
        Assert.Equal(8m, past.CountedQuantity);
        Assert.Equal(12m, past.LedgerQuantity);
        Assert.Equal(12m, past.LedgerAtSheetDate);
        Assert.Equal(12m, past.ShelfQuantity);
        Assert.Equal(-4m, past.SheetLedgerGap);
        Assert.Equal("الورقةُ لا تُطابِقُ دفترَ مساءِها", past.Cause);
        Assert.False(past.Actionable);

        var board = await db.CreateSettlement().GetDifferencesAsync();
        var line = Assert.Single(board.Rows);
        Assert.Equal(-4m, line.SheetLedgerGap);
        Assert.True(line.Actionable);

        var productId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();
        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = productId,
            WarehouseId = warehouseId,
            CountedQuantity = 8m,
            Reason = $"تسويةٌ على ورقةِ جردٍ {line.CountDocumentNumber}",
        }, userId: null);

        Assert.Equal(12m, settled.Before);
        Assert.Equal(8m, settled.After);
        Assert.Equal(-4m, settled.Delta);
        Assert.Single(settled.MovementIds);

        Assert.Equal(8m, await db.ShelfQuantityAsync(RouterCard));
        Assert.Equal(8m, (await db.CardQuantityAsync(RouterCard)));
        // القياسُ لا يُنسخُ من نصِّ العمودِ: المقياسُ قد يتّسعُ مرّةً أخرى، والرقمُ هوَ
        // المطلوبُ — حركةٌ خارجةٌ بأربعةٍ لا سطرٌ يُقارَنُ بحرفٍ.
        var adjust = await db.ScalarAsync(
            "SELECT CONCAT(Direction, '|', CAST(Quantity AS CHAR)) FROM MaterialMovements " +
            "WHERE ReferenceType = 'Adjust' ORDER BY Id DESC LIMIT 1");
        Assert.StartsWith("Out|", adjust, StringComparison.Ordinal);
        Assert.Equal(4m, decimal.Parse(adjust.Substring(4), CultureInfo.InvariantCulture));

        // الحركةُ تحملُ السببَ الذي كُتِبَ، لا نصَّاً عامًا: من قرَأَ الدفترَ بعدَ سنةٍ يجبُ
        // أن يجدَ الورقةَ التي أوجبتَهُ.
        Assert.Equal($"تسويةٌ على ورقةِ جردٍ {line.CountDocumentNumber}", await db.ScalarAsync(
            "SELECT Notes FROM MaterialMovements WHERE ReferenceType = 'Adjust' ORDER BY Id DESC LIMIT 1"));

        // السطرُ القديمُ لم يُمسَّ: كمّيَتُهُ وتاريخُهُ واتجاهُهُ كما كتبَها الاستيرادُ.
        var original = await db.MovementRowAsync(RouterCard);
        Assert.Equal(12m, original.Quantity);
        Assert.Equal("In", original.Direction);
        Assert.Equal("Import", original.ReferenceType);
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));

        // المطابقةُ الثانيةُ على الرقمِ نفسِهِ لا تخترعُ حركةً: «تمَّتْ» بلا فرقٍ كذبٌ على الدفترِ.
        var again = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = productId,
            WarehouseId = warehouseId,
            CountedQuantity = 8m,
            Reason = "محاولةٌ ثانيةٌ على رفٍّ مطابقٍ",
        }, userId: null);
        Assert.Empty(again.MovementIds);
        Assert.Equal(0m, again.Delta);
        Assert.Equal("الرفُّ يقرَأُ الرقمَ نفسَهُ — لا حركةَ تُكتَبُ", again.Message);
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));

        // اللوحةُ الحيَّةُ انغلقتْ: السجلُّ والرفُّ والورقةُ قرأوا ثمانيةً، فلا سطراً يبقى
        // مطالبًا بيدٍ بعدَ أن كُتِبَتْ حركتُها.
        var closed = await db.CreateSettlement().GetDifferencesAsync();
        var final = Assert.Single(closed.Rows);
        Assert.Equal(8m, final.LedgerQuantity);
        Assert.Equal(8m, final.ShelfQuantity);
        Assert.Equal("لا فروقةَ", final.Cause);
        Assert.False(final.Actionable);
        Assert.Equal(0, closed.GappedRows);
        Assert.Equal(0, closed.UnexplainedRows);

        // أمّا عندَ مساءِ 18/11 فتبقى الفروقةُ مُعلَنةً: الحركةُ التي كُتِبَتِ اليومَ لا
        // تُبدِّلُ ما كانَ، والماضي يُقرَأُ كما وقَعَ لا كما أُصِّلَ بعدَهُ.
        var history = await db.CreateSettlement().GetDifferencesAsync(CountDate);
        var stillOpen = Assert.Single(history.Rows);
        Assert.Equal(-4m, stillOpen.SheetLedgerGap);
        Assert.Equal("الورقةُ لا تُطابِقُ دفترَ مساءِها", stillOpen.Cause);
        Assert.False(stillOpen.Actionable);
        Assert.Equal(1, history.GappedRows);
    }

    /// <summary>الصادرُ بعدَ الورقةِ تحرَّكَ في الرفِّ وفي الدفترِ معاً، فلا يُعادُ عدُّه
    /// فروقةً: من قارنَ ورقةَ 18/11 بسجلِّ اليومِ طلبَ ردَّ ما بيعَ إلى الرفِّ، وهوَ عينُ
    /// العدِّ المزدوجِ الذي تجيءُ الورقةُ لتمنعَهُ.</summary>
    [MySqlFact]
    public async Task ALaterMovementIsNotReCountedAsASheetDiscrepancy()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var routerId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var count = db.CreateCount();
        await count.ApproveBaselineAsync(await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11 موقَّعةٌ"),
            userId: null);
        await db.PostOutAsync(routerId, warehouseId, 5m, new DateTime(2026, 11, 25));

        var board = await db.CreateSettlement().GetDifferencesAsync();
        var line = Assert.Single(board.Rows);
        Assert.Equal(7m, line.LedgerQuantity);
        Assert.Equal(7m, line.ShelfQuantity);
        Assert.Equal(12m, line.CountedQuantity);
        Assert.Equal(12m, line.LedgerAtSheetDate);
        Assert.Equal(0m, line.SheetLedgerGap);
        Assert.Equal("لا فروقةَ", line.Cause);
        Assert.False(line.Actionable);
        Assert.Equal(0, board.GappedRows);
        Assert.Equal(0, board.UnattributedRows);
    }

    /// <summary>شكلُ البياناتِ الحيّةِ في التكليفِ: الملفُّ دُخِلَ 30/11 وهوَ يصوِّرُ رفَّ
    /// 18/11، فلا تُقرَأُ حركتُهُ حركةً بعدَ العدِّ. نسبتُها إلى الورقةِ هيَ ما يُسقطُها عن
    /// التسريةِ، ومن سرّاها ضاعَفَ المخزونَ ضعفَينِ في لوحةٍ واحدةٍ.</summary>
    [MySqlFact]
    public async Task ABaselineEnteredAfterTheCountDayIsNotCountedTwice()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: new DateTime(2026, 11, 30));
        var routerId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "نسخةُ ShamTechPOS 30/11");
        await count.ApproveBaselineAsync(draft, userId: null);
        await db.PostOutAsync(routerId, warehouseId, 4m, new DateTime(2026, 12, 20));

        var line = Assert.Single((await db.CreateSettlement().GetDifferencesAsync()).Rows);
        Assert.Equal(8m, line.ShelfQuantity);
        Assert.Equal(12m, line.LedgerAtSheetDate);
        Assert.Equal(0m, line.SheetLedgerGap);
        Assert.Equal("لا فروقةَ", line.Cause);
        Assert.False(line.Actionable);
        // الحركتانِ باقيتانِ كما كُتِبَتا: لا عكسَ ولا إعادةَ نسبةٍ من طريقِ القراءةِ.
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));
        Assert.Equal("Approved", await db.ScalarAsync("SELECT Status FROM StockCountDocuments ORDER BY Id DESC LIMIT 1"));
    }

    /// <summary>استيرادٌ ثانٍ لم تُنسَبْ ورقَتَهُ: اللوحةُ تسمّي السؤالَ ولا تطلُبُ يدًا تُغلِقُهُ
    /// بحركةٍ. عكسُ ذلكَ يجعلُ المطابقةَ اليدويّةَ الباقيةَ عملًا مستقلًّا (الضابطُ ٦) تُبادُ
    /// بنقرةِ «تسويةٍ» تُثبِتُ رقمًا لا يعرفُ أحدٌ من أينَ جاءَ.</summary>
    [MySqlFact]
    public async Task AnUnattributedImportAfterTheSheetDemandsAttributionNotAMovement()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        await count.ApproveBaselineAsync(await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11 موقَّعةٌ"),
            userId: null);
        await db.SeedMoreImportAsync(RouterCard, 5m, new DateTime(2026, 12, 5));

        var board = await db.CreateSettlement().GetDifferencesAsync();
        var line = Assert.Single(board.Rows);
        Assert.Equal(17m, line.ShelfQuantity);
        Assert.Equal(12m, line.CountedQuantity);
        Assert.Equal(StockSettlementService.UnattributedImportCause, line.Cause);
        Assert.False(line.Actionable);
        Assert.Equal(1, board.UnattributedRows);
        // الاستيرادانِ باقيانِ بحجمِهِما: اللوحةُ تسمّي السؤالَ ولا تُمحِيهِ بحركةٍ.
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));
    }

    /// <summary>الشهادةُ لا تُؤخَذُ ممَّنْ يطلبُ الاعتمادَ: مسودّةٌ مرسولةٌ يدويًا تُنكرُ
    /// وجودَ سطرٍ بلا مصدرٍ، وتحملُ ثمنًا لم تسألْ عنهُ بطاقةٌ، وتُنسِبُ رصيدًا لا حركةَ لهُ.
    /// المحرِّكُ يعيدُ القراءةَ من السجلِّ، والورقةُ لا تُكتَبُ إلا بما شهدَ عليهِ الدفترُ.</summary>
    [MySqlFact]
    public async Task AHandWrittenDraftCannotGrantWhatTheServerNeverVerified()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.ExecuteAsync($"UPDATE ProductStocks SET Quantity = Quantity - 1 WHERE ProductId = " +
            $"(SELECT Id FROM Products WHERE Code = '{RouterCard}')");

        var forged = new StockCountDraftDto
        {
            CountDate = CountDate,
            SourceReference = "ورقةٌ لا شاهدَ لها",
            UnverifiedLines = 0,
            VerifiedLines = 1,
        };
        forged.Lines.Add(new StockCountDraftLineDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 12m,
            SourceVerified = true,
            CostSource = "Card",
            UnitCost = 999m,
        });

        var error = await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(forged, userId: null));

        Assert.Contains("بلا مصدرٍ مُفسَّرٍ", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(0, await db.CountAsync("StockCountLines"));
    }

    /// <summary>سطرٌ لا حركةَ لهُ في هذا الرفِّ، وثمنٌ مُرسَلٌ معَ الطلبِ، وتاريخُ عدٍّ لم
    /// يأتِ: ثلاثةُ أبوابٍ تُغلَقُ بالاسمِ، فلا يدخلُ الميزانَ رقمٌ لا يُعرَفُ من أينَ جاؤُ.</summary>
    [MySqlFact]
    public async Task ADraftLineIsWitnessedAgainstTheLedgerBeforeItIsStored()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var productId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var unknownWarehouse = new StockCountDraftDto
        {
            CountDate = CountDate,
            SourceReference = "ورقةُ 18/11 موقَّعةٌ",
        };
        unknownWarehouse.Lines.Add(new StockCountDraftLineDto
        {
            ProductId = productId, WarehouseId = warehouseId + 77, CountedQuantity = 12m,
        });
        var orphan = await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(unknownWarehouse, userId: null));
        Assert.Contains("لا حركةَ استيرادٍ", orphan.Message, StringComparison.Ordinal);

        var future = new StockCountDraftDto
        {
            CountDate = DateTime.Today.AddDays(3),
            SourceReference = "ورقةٌ من الغدِ",
        };
        future.Lines.Add(new StockCountDraftLineDto
        {
            ProductId = productId, WarehouseId = warehouseId, CountedQuantity = 12m,
        });
        var ahead = await Assert.ThrowsAsync<Exception>(() =>
            db.CreateCount().ApproveBaselineAsync(future, userId: null));
        Assert.Contains("لم يأتِ بعدُ", ahead.Message, StringComparison.Ordinal);

        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));

        // الثمنُ من البطاقةِ لا من الجسدِ المُرسَلِ: 999 في الطلبِ لا تدخلُ الورقةَ،
        // والعدُّ وحدَهُ ما يقبلُ التصحيحَ بيدٍ.
        var cheap = new StockCountDraftDto { CountDate = CountDate, SourceReference = "ورقةُ 18/11 موقَّعةٌ" };
        cheap.Lines.Add(new StockCountDraftLineDto
        {
            ProductId = productId, WarehouseId = warehouseId, CountedQuantity = 8m,
            CostSource = "Card", UnitCost = 999m,
        });
        var documentId = await db.CreateCount().ApproveBaselineAsync(cheap, userId: null);

        Assert.Equal("30.00", await db.ScalarAsync(
            $"SELECT CAST(UnitCost AS CHAR) FROM StockCountLines WHERE StockCountDocumentId = {documentId}"));
        Assert.Equal("Card", await db.ScalarAsync(
            $"SELECT CostSource FROM StockCountLines WHERE StockCountDocumentId = {documentId}"));
        Assert.Equal(1, await db.CountAsync("StockCountLines"));
    }

    /// <summary>ورقةُ العدِّ مئةٌ واثنتا عشرةَ مادةً لا تُعَدُّ حقلًا حقلًا: الملفُّ يملأُ
    /// الرقمَ والدفترُ يمنحُ الشهادةَ، والبابُ كلُّهُ قراءةٌ — لا مستندَ ولا نسبةَ ولا حركةَ
    /// قبلَ أن يقرَأَ بشرٌ ما فُعِلَ بالملفِّ سطراً سطراً.</summary>
    [MySqlFact]
    public async Task ASheetFileIsPreviewedAgainstTheLedgerAndWritesNothing()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var sheet = StockCountSheetParser.Parse("count-18-11.csv",
            Csv($"الرمز,الكمية\r\n{RouterCard},10\r\n"));
        var draft = await db.CreateCount().ApplySheetAsync(CountDate, "ورقةُ العدِّ 18/11", sheet);

        var line = Assert.Single(draft.Lines);
        Assert.Equal(10m, line.CountedQuantity);
        Assert.Equal(12m, line.ShelfQuantity);
        Assert.True(line.SourceVerified);
        Assert.Equal(1, draft.FileRows);
        Assert.Equal(1, draft.FileApplied);

        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(0, await db.CountAsync("StockCountLines"));
        Assert.Equal(1, await db.CountAsync("MaterialMovements"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>رمزٌ في الملفِّ لا رفَّ لهُ حركةُ استيرادٍ: سطرٌ يُسمّى بالاسمِ ولا يُختلَعُ
    /// لهُ مكانٌ في الورقةِ، فعددٌ بلا شاهدٍ هوَ السؤالُ الذي جاءَ الجردُ ليجيبَ عنهُ.</summary>
    [MySqlFact]
    public async Task ASheetRowWithoutAShelfIsNamedNotInvented()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var sheet = StockCountSheetParser.Parse("count.csv",
            Csv($"الرمز,الكمية\r\nZZ-GHOST,7\r\n{RouterCard},10\r\n"));
        var draft = await db.CreateCount().ApplySheetAsync(CountDate, "ورقةُ العدِّ 18/11", sheet);

        Assert.Equal(2, draft.FileRows);
        Assert.Equal(1, draft.FileApplied);
        Assert.Single(draft.Lines);
        Assert.Equal(10m, draft.Lines[0].CountedQuantity);
        Assert.Contains(draft.FileNotes, note => note.Contains("ZZ-GHOST", StringComparison.Ordinal)
            && note.Contains("لا رفَّ لهُ حركةُ استيرادٍ", StringComparison.Ordinal));
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
    }

    /// <summary>الرمزُ نفسُهُ مرّتينِ في ورقةٍ واحدةٍ: الأولُ يُقرَأُ والثانيُ خطأٌ مسمّى.
    /// جمعُ السطرينِ رفٌّ واحدٌ يضاعفُ المخزونَ، وتجاهلُ الثاني صمتٌ حيثُ يجبُ السؤالُ.</summary>
    [MySqlFact]
    public async Task ADuplicateCodeInOneSheetIsNotCountedTwice()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var sheet = StockCountSheetParser.Parse("count.csv",
            Csv($"الرمز,الكمية\r\n{RouterCard},10\r\n{RouterCard},4\r\n"));
        var draft = await db.CreateCount().ApplySheetAsync(CountDate, "ورقةُ العدِّ 18/11", sheet);

        Assert.Equal(1, draft.FileApplied);
        Assert.Equal(10m, Assert.Single(draft.Lines).CountedQuantity);
        Assert.Equal(10m, draft.TotalUnits);
        Assert.Contains(draft.FileNotes, note => note.Contains("مرّتينِ", StringComparison.Ordinal));
    }

    /// <summary>الثمنُ ليسَ من ورقةِ العدِّ: عمودُ السعرِ يُعلَنُ متجاهَلًا، والاعتمادُ بعدَ
    /// ذلكَ يأخذُ ثمنَ البطاقةِ بسندِهِ — فلا يصيرُ تخمينٌ في خليّةٍ شاهدًا في الميزانِ.</summary>
    [MySqlFact]
    public async Task ASheetPriceColumnIsAnnouncedAndNeverStored()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var sheet = StockCountSheetParser.Parse("count.csv",
            Csv($"الرمز,الكمية,سعر الشراء\r\n{RouterCard},10,999.50\r\n"));
        var draft = await db.CreateCount().ApplySheetAsync(CountDate, "ورقةُ العدِّ 18/11", sheet);

        Assert.Contains(draft.FileNotes, note => note.Contains("لا تُثَمِّنُ", StringComparison.Ordinal));
        Assert.Equal(30m, draft.Lines[0].UnitCost);
        Assert.Equal(10m, draft.Lines[0].CountedQuantity);

        await db.CreateCount().ApproveBaselineAsync(draft, userId: null);
        Assert.Equal("30.00", await db.ScalarAsync(
            "SELECT CAST(UnitCost AS CHAR) FROM StockCountLines LIMIT 1"));
    }

    /// <summary>الملفُّ من Excel كما يسلّمُهُ صاحبُهُ لا نصٌّ يُلصَقُ: القارئُ واحدٌ والعقدُ
    /// واحدٌ، فلو انقلبتِ الأعمدةُ في الخلاءِ لانقلبتِ الورقةُ بصمتٍ.</summary>
    [MySqlFact]
    public async Task AnXlsxSheetFillsTheDraftByTheSameContract()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        using var package = new OfficeOpenXml.ExcelPackage();
        var page = package.Workbook.Worksheets.Add("الجرد");
        page.Cells[1, 1].Value = "الرمز";
        page.Cells[1, 2].Value = "الكمية";
        page.Cells[2, 1].Value = RouterCard;
        page.Cells[2, 2].Value = 7.5m;

        var draft = await db.CreateCount().ApplySheetAsync(CountDate, "ورقةُ Excel",
            StockCountSheetParser.Parse("count.xlsx", package.GetAsByteArray()));

        Assert.Equal(1, draft.FileApplied);
        Assert.Equal(7.5m, Assert.Single(draft.Lines).CountedQuantity);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
    }

    /// <summary>عددُ الملفِّ إذا وُقِّعَ يترُكُ فجوتَهُ على اللوحةِ: عشرةٌ في الورقةِ وثنتا
    /// عشرةَ في الدفترِ سؤالٌ مفتوحٌ بيدٍ تسمّي سببَها، لا رقمٌ يُمحى ليطابقَ.</summary>
    [MySqlFact]
    public async Task AFileCountLeavesItsGapOnTheBoardForAHumanHand()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.ApplySheetAsync(CountDate, "ملفُّ الجردِ",
            StockCountSheetParser.Parse("count.csv", Csv($"الرمز,الكمية\r\n{RouterCard},10\r\n")));
        await count.ApproveBaselineAsync(draft, userId: null);

        var board = await db.CreateSettlement().GetDifferencesAsync();
        var line = Assert.Single(board.Rows);
        Assert.Equal(10m, line.CountedQuantity);
        Assert.Equal(12m, line.LedgerAtSheetDate);
        Assert.Equal(-2m, line.SheetLedgerGap);
        Assert.Equal("الورقةُ لا تُطابِقُ دفترَ مساءِها", line.Cause);
        Assert.True(line.Actionable);
        Assert.Equal(1, await db.CountAsync("MaterialMovements"));
    }

    /// <summary>ثلاثةُ أبوابَ أمامَ ملفٍّ لا يُقرَأُ: رمزٌ بلا كمّيَةٍ، وصيغةٌ قديمةٌ، وعددٌ
    /// بأرقامٍ عربيةٍ. الأولانِ يُعلَنُ عنهما بالاسمِ لأنَّ الملفَّ الناقصَ سؤالٌ لا خطأُ
    /// مشغّلٍ، والثالثُ قراءةٌ لأنَّ خليةً منسوخةً قد تحملُ «١٢» لا «12».</summary>
    [Fact]
    public void TheSheetReaderNamesWhatItRefusedToRead()
    {
        var noCode = Assert.Throws<ArgumentException>(() =>
            StockCountSheetParser.Parse("count.csv", Csv("الاسم,الكمية\r\nراوترٌ,10\r\n")));
        Assert.Contains("الرمزُ", noCode.Message, StringComparison.Ordinal);

        var legacy = Assert.Throws<ArgumentException>(() =>
            StockCountSheetParser.Parse("count.xls", Csv("الرمز,الكمية\r\nR-1,10\r\n")));
        Assert.Contains(".xls", legacy.Message, StringComparison.Ordinal);

        var arabicDigits = StockCountSheetParser.Parse("count.csv",
            Csv("الرمز,الكمية\r\nR-1,١٢٫٥\r\n"));
        Assert.Equal(12.5m, Assert.Single(arabicDigits.Rows).Quantity);
        Assert.Null(Assert.Single(arabicDigits.Rows).Error);
    }

    /// <summary>ملفٌّ نصّيٌّ كما يُصدِّرُهُ المكتبُ بالعربيةِ: UTF-8 بلا وسومٍ، وفواصلُ لاتينيةٌ.</summary>
    private static byte[] Csv(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    /// <summary>بابٌ لا يُغلِقُ سطرًا بلا سببٍ: الفروقةُ تُغلَقُ بورقةٍ تُسمّى، ومن حفظَ
    /// الرقمَ بلا شاهدٍ أستحدثَ تاريخًا لا تسويةً.</summary>
    [MySqlFact]
    public async Task AGappedLineIsRefusedUntilItsWitnessIsNamed()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var productId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var error = await Assert.ThrowsAsync<Exception>(() => db.CreateSettlement().SettleAsync(
            new StockSettleRequestDto
            {
                ProductId = productId, WarehouseId = warehouseId, CountedQuantity = 9m, Reason = "   ",
            }, userId: null));
        Assert.Contains("بلا سببٍ مسمّى", error.Message, StringComparison.Ordinal);
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
        Assert.Equal(1, await db.CountAsync("MaterialMovements"));
    }

    /// <summary>لا بابَ للاعتمادِ الجمليِّ: كلُّ منفذِ كتابةٍ يأخذُ سطرًا واحدًا بسببٍ واحدٍ،
    /// ولا مُرسَلٌ يحملُ قائمةَ فروقاتٍ تُوقَّعُ بنقرةٍ. الحارسُ يقرأُ التوقيعَ لا الشاشةَ،
    /// فلو فُتِحَ بابُ «اعتمدِ الكلَّ» لاحقًا حمُرَ هنا قبلَ أن يحمُرَ في الميزانِ.</summary>
    [Fact]
    public void TheSettlementDoorsAreSingleLineAndGuarded()
    {
        var writes = typeof(StockSettlementController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes(typeof(HttpPostAttribute), inherit: false).Any())
            .ToList();

        Assert.NotEmpty(writes);
        foreach (var method in writes)
        {
            var codes = method.GetCustomAttributes(typeof(HasPermissionAttribute), inherit: false)
                .Cast<HasPermissionAttribute>()
                .SelectMany(permCodes)
                .ToList();
            Assert.Contains("stock.adjust", codes);

            // المُرسَلُ هوَ النموذجُ الذي تحملُهُ الشاشةُ؛ التاريخُ والنصُّ والمعرّفُ
            // معاملاتٌ في المسارِ لا جسدُ الطلبِ، فلا تُحسَبُ أبواباً جمليّةً. والملفُّ
            // المرفوعُ حاملٌ لا جسدٌ: لو أُحصِيَ كعقدِ طلبٍ لانقلبَ بابُ المسودّةِ بابَ
            // قائمةِ سطورٍ، ومنعَ الانعكاسُ أن يرى النموذجَ الحقيقيَّ خلفَهُ.
            var body = method.GetParameters()
                .Select(p => p.ParameterType)
                .FirstOrDefault(t => t.Namespace != null
                    && !t.Namespace.StartsWith("System", StringComparison.Ordinal)
                    && !t.Namespace.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
                ?? typeof(void);

            if (body != typeof(void))
            {
                Assert.True(body.Name.EndsWith("Dto", StringComparison.Ordinal),
                    $"{method.Name}: لا يُغلَقُ سطرٌ بلا نموذجٍ مسمّى");
            }

            // قائمةُ سطورٍ تُرسَلُ للكتابةِ = اعتمادٌ جمليٌّ بغيرِ اسمِهِ، وورقةُ الجردِ
            // هيَ الحالةُ الوحيدةُ لأنَّ كلَّ سطرٍ فِيها مُسمّى المصدرُ قبلَ الإرسالِ.
            var lists = body.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType.IsGenericType
                    && p.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
                .Select(p => p.Name)
                .ToList();
            Assert.True(lists.Count == 0 || body == typeof(StockCountDraftDto),
                $"{body.Name}: منفذُ كتابةٍ يأخذُ قائمةَ سطورٍ");
        }

        // بابُ التسويةِ نفسُهُ سطرٌ واحدٌ: مادةٌ ورفٌّ ورقمٌ وسببٌ — لا أكثرَ.
        var settle = typeof(StockSettleRequestDto).GetProperties().Select(p => p.Name).OrderBy(n => n);
        Assert.Equal(new[] { "CountedQuantity", "ProductId", "Reason", "WarehouseId" }, settle);
    }

    /// <summary>الرموزُ خاصّةٌ بلا عامِلٍ عامٍّ، فتُقرَأُ بالانعكاسِ لا بالمِناداةِ.</summary>
    private static IEnumerable<string> permCodes(HasPermissionAttribute attribute) =>
        (string[])typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(attribute)!;

    /// <summary>العقدُ مسمّىٌ حرفياً لا منسوخٌ من أحدِ الطرفَينِ: لو قُسَّ النموذجُ مقابلَ
    /// المرقّعِ لانقلبَ الحاجزُ شاهداً زوراً يُبرِّئُ نفسَهُ حين يتغيّرُ الطرفانِ معاً — وهوَ ما
    /// حدثَ بالتمامِ في هذهِ الورقةِ، إذ مرَّ أخضرَ على «DEFAULT 0» لا يبنيهِ النموذجُ لأنَّ
    /// المرقّعَ يبني جدولاً ناقصاً من النموذجِ لا من نصِّهِ. الآنَ الاتّساعُ مكتوبٌ رقماً:
    /// من بدَّلَ HasPrecision حمَرَ المقياسُ، وعلى قاعدةٍ لا تعرفُ الجدولَينِ تُبنى الورقةُ
    /// بمخطَّطِ الإنتاجِ نفسِهِ فلا تُقرَأُ تسويةُ المعزولةِ غيرَ التي تُكتَبُ على الحيّةِ.</summary>
    [MySqlFact]
    public async Task ThePatcherBuildsWhatTheModelDescribes()
    {
        await using var modeled = await CountPlate.CreateAsync();
        await using var upgraded = await CountPlate.CreateAsync();

        await upgraded.DropCountTablesAsync();
        foreach (var table in CountTables)
            Assert.True("0" == await upgraded.ScalarAsync(
                    "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() " +
                    $"AND TABLE_NAME = '{table}'"),
                $"{table} كانَ موجوداً قبلَ النداءِ — السؤالُ لا يسألُ ترقيةً.");

        using (var context = upgraded.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column, spec) in CountContract)
        {
            Assert.Equal(spec, await modeled.ColumnSpecAsync(table, column));
            Assert.Equal(spec, await upgraded.ColumnSpecAsync(table, column));
        }

        // الفهرسُ الفريدُ معنى الورقةِ لا زينةُ أدائِها: سطرانِ لمادةٍ في رفٍّ واحدٍ
        // في وثيقةٍ واحدةٍ رصيدٌ يُعدُّ مرّتينِ — فيُسمَّى القيدُ ويُطلَبُ لا يُقارَنُ بهدوءٍ.
        foreach (var table in CountTables)
            Assert.Equal(await modeled.UniqueKeysAsync(table), await upgraded.UniqueKeysAsync(table));
        Assert.Contains("IX_StockCountLines_StockCountDocumentId_ProductId_WarehouseId",
            await upgraded.UniqueKeysAsync("StockCountLines"));

        // الحذفُ لا يُمحِي الشاهدَ: سطرُ الجردِ يتبعُ وثيقَتَهُ ومادتَهُ ورفَّهُ بالتقييدِ،
        // ورأسُ الورقةِ يُطلِقُ مستودعَهُ إلى الفراغِ. لو انقلبت واحدةٌ إلى CASCADE مُحِيَت
        // شهادةُ رصيدٍ بحذفِ بطاقةٍ، وهوَ عينُ ما جاءت هذهِ الورقةُ لتمنعَهُ.
        foreach (var (table, column, rule) in CountDeleteRules)
        {
            Assert.Equal(rule, await modeled.DeleteRuleAsync(table, column));
            Assert.Equal(rule, await upgraded.DeleteRuleAsync(table, column));
        }
    }

    /// <summary>
    /// التسويةُ حركةٌ في الرفِّ وقيدٌ في الدفترِ، لا حركةٌ وحدَها: مخزونٌ يهبطُ بلا مقابلٍ
    /// يُخرجُ الميزانَ من يدينِ تلمسانِ بعضَهما، وربحُ العامِ لا يُلمَسُ لأنَّ أحداً لم يبعْ.
    /// القيمةُ تُقرَأُ من لقطةِ ثمنِ الحركةِ لا من بطاقةٍ قد تُبدَّلُ بعدَ التوقيعِ، ومن لا
    /// ثمنَ لهُ يُعلَنُ بلا قيدٍ ولا يُختلَعُ لهُ رقمٌ.
    ///
    /// والبطاقةُ الدولاريّةُ لا تُرحَّلُ بدولاراتِها: الدفترُ يقرَأُ الليرةَ، فالثمنُ يُترجَمُ
    /// بسعرٍ موثَّقٍ، ويُسجَّلُ سعرُهُ وتاريخُهُ ويدُهُ في بيانِ القيدِ — فالمبلغُ وحدهُ
    /// رقمٌ بلا شاهدٍ، ومن راجَعَ الميزانَ بعدَ سنةٍ يسألُ بأيِّ سوقٍ جِيءَ بهذا.
    /// </summary>
    [MySqlFact]
    public async Task ASettledShelfBooksItsValueOnTheCountDifferenceAccount()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedRateAsync("USD", 15000m, DateTime.Now.Date, "مصرفٌ");

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11 موقَّعةٌ");
        draft.Lines[0].CountedQuantity = 8m;
        await count.ApproveBaselineAsync(draft, userId: null);

        var line = Assert.Single((await db.CreateSettlement().GetDifferencesAsync()).Rows);
        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 8m,
            Reason = $"تسويةٌ على ورقةِ جردٍ {line.CountDocumentNumber}",
        }, userId: null);

        // أربعُ قطعٍ بثلاثينَ دولاراً = مئةٌ وعشرونَ دولاراً = مليونٌ وثمانمئةُ ألفِ ليرةٍ
        // بسعرٍ موثَّقٍ: الدفترُ لا يقرَأُ المئةَ والعشرينَ ليرةً ولا يقرَأُ الدولاراتِ أصلاً.
        Assert.Equal("Posted", settled.JournalStatus);
        Assert.Equal(1800000m, settled.JournalAmount);
        Assert.Contains("فروقاتِ الجردِ", settled.Message, StringComparison.Ordinal);
        Assert.Contains("ليرةً", settled.Message, StringComparison.Ordinal);

        var posted = await PostedAsync(db, settled.JournalReference);
        // أربعُ قطعٍ خرجَت بثمنِ ثلاثينَ: فروقاتُ الجردِ مدينٌ والمخزونُ دائنٌ، لا تكلفةُ بيعٍ.
        Assert.Equal((1800000m, 0m), posted["1501"]);
        Assert.Equal((0m, 1800000m), posted["1201"]);
        Assert.False(posted.ContainsKey("5101"));

        // الدفترُ يقرَأُ الحركةَ نفسَها لا نسختَها: لا قيدٌ ثانٍ للسطرِ نفسِهِ.
        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));

        // القيدُ يسمِّي حالَ ثمنِهِ في بيانِهِ: بطاقةٌ لا شاهدَ لرقمِها تُكتبُ في الدفترِ
        // بلا شهادةٍ، فلو خرجَ القيدُ صامتاً قرأَهُ المحاسبُ رقمًا مؤكداً وهوَ ليسَ لهُ أصلٌ.
        var description = await db.ScalarAsync(
            "SELECT Description FROM JournalEntries WHERE ReferenceNumber = '" + settled.JournalReference + "'") ?? "";
        Assert.Contains("يقينُ الثمنِ: مجهولةٍ", description, StringComparison.Ordinal);
        // شاهدُ الترجمةِ في جسمِ القيدِ لا في ذاكرةِ الشاشةِ: السعرُ والعملةُ واليدُ.
        Assert.Contains("بسعرِ", description, StringComparison.Ordinal);
        Assert.Contains("ليرةً لكلِّ ", description, StringComparison.Ordinal);
        Assert.Contains("بتاريخِ", description, StringComparison.Ordinal);
        Assert.Contains("مصدرِهِ", description, StringComparison.Ordinal);
        Assert.Contains("مصرفٌ", description, StringComparison.Ordinal);
    }

    [MySqlFact]
    public async Task ASettlementThatFillsTheShelfReturnsTheEntryToItsOtherSide()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedRateAsync("USD", 15000m, DateTime.Now.Date, "مصرفٌ");

        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 15m,
            Reason = "ورقةُ عدٍّ زادتِ الرفَّ بقطعةٍ بعدَ الجردِ",
        }, userId: null);

        Assert.Equal(3m, settled.Delta);
        Assert.Equal("Posted", settled.JournalStatus);
        var posted = await PostedAsync(db, settled.JournalReference);
        // ثلاثُ قطعٍ دخلَت بثمنِ ثلاثينَ دولاراً: المخزونُ مدينٌ والفروقاتُ دائنةٌ، والليرةُ
        // في الطرفينِ لأنَّ الدفترَ لا يملكُ خانةً بدولارٍ.
        Assert.Equal((1350000m, 0m), posted["1201"]);
        Assert.Equal((0m, 1350000m), posted["1501"]);
    }

    [MySqlFact]
    public async Task AnUnpricedSettlementMovesTheShelfAndRefusesToInventALedgerNumber()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 0m, asOf: CountDate);

        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(LampCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 3m,
            Reason = "ورقةُ عدٍّ بلا ثمنٍ مدوَّنٍ على البطاقةِ",
        }, userId: null);

        // الإشارةُ معنىً لا زينةٌ: سالبٌ نقصَ الرفُّ، فلو قُلبَت لقرأَ الدفترُ العكسَ.
        Assert.Equal(-2m, settled.Delta);
        Assert.Equal("Skipped", settled.JournalStatus);
        Assert.Contains("لا يُختلَعُ", settled.Message, StringComparison.Ordinal);
        // العلّةُ تُسمَّى من الدفترِ لا من الشاشةِ: ثمنٌ غائبٌ لا سعرُ صرفٍ غائبٌ، والعلاجُ
        // في الأولى إدخالُ التكلفةِ لا تسجيلُ سوقٍ.
        Assert.Contains("ثمنُ المادةِ غيرُ مُدوَّنٍ", settled.JournalReason, StringComparison.Ordinal);
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));
        // الرفُّ تحرَّكَ مع ذلكَ: المطاردةُ المحاسبيّةُ لا تعاقبُ العدَّ بتعليقِهِ.
        Assert.Equal(3m, await db.ShelfQuantityAsync(LampCard));
    }

    /// <summary>
    /// البطاقةُ بدولارٍ والسوقُ غيرُ مُدوَّنٍ: الرفُّ يتحرَّكُ لأنَّ العدَّ وقعَ، والدفترُ
    /// لا يعلمُ لأنَّ الترجمةَ لم يقعْ. جمعُ ثلاثينَ «دولاراً» في خانةٍ تقرأُها الميزانيّةُ
    /// ليرةً ليسَ خطأً في التقريبِ بل فسادٌ في اللغةِ: مئةٌ وعشرونَ دولاراً تُقرَأُ مئةً
    /// وعشرينَ ليرةً، والفرقُ يُغلَقُ بعدَ سنةٍ بتسويةٍ ثانيةٍ لا يصدّقُها أحدٌ.
    /// </summary>
    [MySqlFact]
    public async Task AForeignShelfWaitsForADocumentedRateBeforeTheLedger()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 8m,
            Reason = "ورقةُ عدٍّ على بطاقةٍ دولاريّةٍ بلا سوقٍ مُدوَّنٍ",
        }, userId: null);

        Assert.Equal(-4m, settled.Delta);
        Assert.Equal("Skipped", settled.JournalStatus);
        Assert.Contains("ولا سعرَ صرفٍ موثَّقاً", settled.JournalReason, StringComparison.Ordinal);
        // لا رقمَ بعملةٍ أجنبيّةٍ في خانةٍ ليريّةٍ: الصفرُ أصدقُ من مئةٍ وعشرينَ «ليرةً».
        Assert.Equal(0m, settled.JournalAmount);
        Assert.Contains("لا ليرةَ تُختلَعُ", settled.Message, StringComparison.Ordinal);
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));
        Assert.Equal(8m, await db.ShelfQuantityAsync(RouterCard));

        // والعلّةُ تُقرَأُ في السجلِّ بعدَ شهرٍ لا على الشاشةِ وحدها: من راجَعَ يجدُ اليدَ
        // الناقصةَ باسمِها، لا رفًّا تحرَّكَ ودفترًا صامتًا.
        var note = await db.ScalarAsync(
            "SELECT Details FROM AuditLogs WHERE Action = 'StockSettlement' ORDER BY Id DESC LIMIT 1") ?? "";
        Assert.Contains("ولا سعرَ صرفٍ موثَّقاً", note, StringComparison.Ordinal);

        // وبمجرَّدِ أن يُدوَّلَ السوقُ تسيرُ التسويةُ نفسُها: الحاجزُ سؤالٌ لا بابٌ مُغلقٌ.
        await db.SeedRateAsync("USD", 15000m, DateTime.Now.Date, "مصرفٌ");
        var after = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 7m,
            Reason = "تسويةٌ ثانيةٌ بعدَ تسجيلِ سعرِ الصرفِ",
        }, userId: null);

        Assert.Equal("Posted", after.JournalStatus);
        Assert.Equal(450000m, after.JournalAmount);
        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));
    }

    /// <summary>ثلاثةُ صفوفٍ في سجلِّ الأسعارِ لا تصلحُ شهادةً: رقمٌ بلا يدٍ سمَّتَّهُ،
    /// وسوقٌ لم يأتِ بعدُ (تاريخُهُ غداً)، وسعرٌ صفرٌ لا يترجمُ شيئاً. والحارسُ يقرَأُ
    /// الثلاثةَ لا واحداً منها، وإلا صارَ «صفٌّ موجودٌ» إذناً بترحيلِ ما لا شاهدَ عليهِ.
    /// وما يبقى بعدَ الرفضِ الثلاثةِ سعرٌ ماضٍ موثَّقٌ — لا أحدثُ رقمٍ كُتِبَ.</summary>
    [MySqlFact]
    public async Task ARateWithoutAHandOrADateOrANumberIsNotDocumentation()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var productId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();
        var today = DateTime.Now.Date;

        var settleTo = async (decimal counted, string reason) => await db.CreateSettlement().SettleAsync(
            new StockSettleRequestDto
            {
                ProductId = productId,
                WarehouseId = warehouseId,
                CountedQuantity = counted,
                Reason = reason,
            }, userId: null);

        // (١) رقمٌ بلا مصدرٍ: صفٌّ مملوءٌ بالمسافاتِ لا يسمِّي يدًا.
        await db.SeedRateAsync("USD", 15000m, today, "   ");
        var faceless = await settleTo(8m, "عدٌّ على سوقٍ بلا مصدرٍ مُدوَّنٍ");
        Assert.Equal("Skipped", faceless.JournalStatus);
        Assert.Contains("ولا سعرَ صرفٍ موثَّقاً", faceless.JournalReason, StringComparison.Ordinal);
        Assert.Equal(0m, faceless.JournalAmount);

        // (٢) سوقٌ بتاريخٍ لم يأتِ: غَدٌ لا يُترجَمُ بهِ اليومُ، ولو كانَ مُوقَّعاً.
        await db.SeedRateAsync("USD", 15000m, today.AddDays(1), "مصرفٌ");
        var unborn = await settleTo(7m, "عدٌّ بسوقٍ مُستقبليٍّ");
        Assert.Equal("Skipped", unborn.JournalStatus);
        Assert.Contains("ولا سعرَ صرفٍ موثَّقاً", unborn.JournalReason, StringComparison.Ordinal);

        // (٣) صفرٌ لا يترجمُ شيئاً: ضربٌ بصفْرٍ يُمحِي المخزونَ من الميزانِ صامتًا.
        await db.SeedRateAsync("USD", 0m, today.AddDays(-2), "مصرفٌ");
        var worthless = await settleTo(6m, "عدٌّ بسوقٍ صفرٍ");
        Assert.Equal("Skipped", worthless.JournalStatus);
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));
        Assert.Equal(6m, await db.ShelfQuantityAsync(RouterCard));

        // (٤) وهنا يصلحُ الشاهدُ: أمسٌ لا غدٌ، واثنا عشرَ ألفاً لا صفْرٌ، ويدٌ تسمِّي نفسَها.
        //     القيدُ يُترجَمُ بهِ لا بغدِياتِ الخمسةَ عشرَ ألفاً التي تُرِكت فوقَهُ.
        await db.SeedRateAsync("USD", 12000m, today.AddDays(-1), "صرَّافٌ");
        var documented = await settleTo(5m, "عدٌّ بسوقٍ موثَّقٍ");
        Assert.Equal("Posted", documented.JournalStatus);
        Assert.Equal(360000m, documented.JournalAmount);
        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM JournalEntries"));

        var description = await db.ScalarAsync(
            "SELECT Description FROM JournalEntries WHERE ReferenceNumber = '" + documented.JournalReference + "'") ?? "";
        Assert.Contains("صرَّافٌ", description, StringComparison.Ordinal);
        Assert.Contains(today.AddDays(-1).ToString("yyyy/MM/dd"), description, StringComparison.Ordinal);
    }

    /// <summary>بطاقةٌ ليريّةٌ لا تسألُ السوقَ: رقمُها ليرةٌ أصلاً، فضربُها في سعرِ اليومِ
    /// يُضاعِفُ المخزونَ بلا سببٍ — وهوَ عينُ ما منعَهُ رفُّ البطاقةِ حينَ لم يخزَنْ ليرتَهُ.
    /// هذا شاهدٌ موجبٌ: الحاجزُ على الأجنبيةِ وحدَها، لا على كلِّ تسويةٍ فيها ثمنٌ.</summary>
    [MySqlFact]
    public async Task ALiraCardBooksItsLedgerWithoutAskingTheMarket()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(LampCard, quantity: 12m, cost: 40m, asOf: CountDate,
            currency: InvoiceCurrency.Base);

        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM ExchangeRates"));

        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(LampCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 9m,
            Reason = "ورقةُ عدٍّ على بطاقةٍ ليريّةٍ",
        }, userId: null);

        // ثلاثُ قطعٍ بأربعينَ ليرةً: أربعٌ وأربعونَ في الدفترِ لا أربعٌ وأربعونَ مضروبةٌ بسوقٍ.
        Assert.Equal("Posted", settled.JournalStatus);
        Assert.Equal(120m, settled.JournalAmount);
        var posted = await PostedAsync(db, settled.JournalReference);
        Assert.Equal((120m, 0m), posted["1501"]);
        Assert.Equal((0m, 120m), posted["1201"]);
        Assert.Null(settled.JournalReason);

        // ولا شاهدَ على سوقٍ في قيدٍ لم يسألْ سوقاً: العبارةُ تُصدِقُ ما فعلَتْهُ.
        var description = await db.ScalarAsync(
            "SELECT Description FROM JournalEntries WHERE ReferenceNumber = '" + settled.JournalReference + "'") ?? "";
        Assert.DoesNotContain("بسعرِ", description, StringComparison.Ordinal);
    }


    /// <summary>
    /// «لم تُعَدَّ» حالةٌ مسمّاةٌ لا صفرٌ بالنقلِ: سطرٌ تُرِكَ بلا رقمٍ يخرجُ من الورقةِ ولا
    /// يخرجُ من السؤالِ — لا سطرَ لهُ ولا نسبةٌ لحركتِهِ ولا رفٌّ يفرغُ. والفارقُ بينَ هذا
    /// وبينَ صفرٍ تكتبُهُ يدٌ حركةُ صادرٍ كاملةٌ، فلا يُقرَّرُ بخلوِّ خانةٍ.
    /// </summary>
    [MySqlFact]
    public async Task AUncountedLineIsLeftOutOfTheSheetAndStaysAQuestion()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 10m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11 فيها رفٌّ لم يقفْ عليهُ أحدٌ");
        Assert.Equal(2, draft.Lines.Count);
        // مسوّدةُ المحرِّكِ مرقومةُ الأسطرِ كلِّها: الفراغُ تصنعُهُ يدٌ تمحو خليةً، ولا يخترعُهُ
        // الدفترُ — فالفارقُ بينَ «لا رقمَ عندَ صاحبِهِ» و«صفرٌ» لا يظهرُ إلّا بعدَ المسِّ.
        Assert.Equal(0, draft.UncountedLines);

        draft.Lines.Single(l => l.Code == RouterCard).CountedQuantity = 8m;
        draft.Lines.Single(l => l.Code == LampCard).CountedQuantity = null;
        var documentId = await count.ApproveBaselineAsync(draft, userId: null);

        var routerId = await db.CardIdAsync(RouterCard);
        var lampId = await db.CardIdAsync(LampCard);

        Assert.Equal(1, await db.CountAsync("StockCountLines"));
        Assert.Equal("8.000", await db.ScalarAsync(
            $"SELECT CAST(Quantity AS CHAR) FROM StockCountLines WHERE ProductId = {routerId}"));
        // سطرٌ لم يُعَدَّ لا يدخلُ الورقةَ: لا رقمٌ في الدفترِ ولا شهادةٌ عليهِ.
        Assert.Equal("0", await db.ScalarAsync(
            $"SELECT COUNT(*) FROM StockCountLines WHERE ProductId = {lampId}"));
        // النسبةُ للمَعْدودِ وحدَهُ: حركةُ الاستيرادِ الثانيةُ تبقى بلا صاحبٍ تسألُ، فلو نُسِبَت
        // لسطرٍ لا رقمَ لهُ لصارَ الفراغُ في الخانةِ شاهدًا في الميزانِ.
        Assert.Equal("1", await db.ScalarAsync($"SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' " +
            $"AND ProductId = {routerId} AND ReferenceId = {documentId}"));
        Assert.Equal("0", await db.ScalarAsync($"SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' " +
            $"AND ProductId = {lampId} AND ReferenceId IS NOT NULL"));

        // الورقةُ تُعلنُ ناقصَها: من قرَأَها بعدَ سنةٍ عرفَ أنَّ رفّاً تُرِكَ، لا أنَّ رفّاً كانَ صفراً.
        var notes = await db.ScalarAsync($"SELECT Notes FROM StockCountDocuments WHERE Id = {documentId}") ?? "";
        Assert.Contains("سطورٌ مَعْدودةٌ: 1", notes, StringComparison.Ordinal);
        Assert.Contains("سطورٌ تُرِكَت بلا عددٍ: 1", notes, StringComparison.Ordinal);
        Assert.Contains("وحداتٌ: 8", notes, StringComparison.Ordinal);

        await using (var context = db.CreateContext())
        {
            var witness = await context.AuditLogs.AsNoTracking()
                .SingleAsync(a => a.Action == "StockCountApproved" && a.EntityId == documentId);
            Assert.Contains("تُرِكَ 1 سطراً بلا عددٍ", witness.Details, StringComparison.Ordinal);
        }

        // الرفُّ لم يُمسَّ: خانةٌ فارغةٌ لا تُصدِرُ صادرًا.
        Assert.Equal(5m, await db.ShelfQuantityAsync(LampCard));
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));

        // اللوحةُ تفرُقُ بينَهما: المَعْدودُ فروقةٌ تُغلَقُ بيدٍ، والتاركُ رقمًا سؤالٌ لا زرٌّ.
        var board = await db.CreateSettlement().GetDifferencesAsync();
        var router = board.Rows.Single(r => r.Code == RouterCard);
        var lamp = board.Rows.Single(r => r.Code == LampCard);
        Assert.Equal(8m, router.CountedQuantity);
        Assert.True(router.Actionable);
        Assert.Null(lamp.CountedQuantity);
        Assert.Equal("لا ورقةَ جردٍ", lamp.Cause);
        Assert.False(lamp.Actionable);
        Assert.Equal(1, board.CountedRows);
    }

    /// <summary>صفرٌ تكتبُهُ يدٌ قرارٌ: يدخلُ الورقةَ رقماً ويُنسَبُ عليهِ الرفُّ وتُغلَقُ لهُ
    /// الفروقةُ. الشرطُ أن تمرَّ الحالةُ الشرعيّةُ لا أن تُرفَضَ كلُّ خانةٍ ناقصةٍ، وإلا كانَ
    /// الحارسُ منعَ الجردِ لا منعَ الاختراعِ.</summary>
    [MySqlFact]
    public async Task AZeroWrittenByHandIsAQuantityThatSignsItsShelf()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ورقةُ 18/11: الرفُّ خلا");
        draft.Lines[0].CountedQuantity = 0m;
        var documentId = await count.ApproveBaselineAsync(draft, userId: null);

        Assert.Equal("0.000", await db.ScalarAsync(
            "SELECT CAST(Quantity AS CHAR) FROM StockCountLines LIMIT 1"));
        var notes = await db.ScalarAsync($"SELECT Notes FROM StockCountDocuments WHERE Id = {documentId}") ?? "";
        // الصفرُ يُحسَبُ وحدةً ولا يُحسَبُ سطراً مُعرَّضًا: «وحداتٌ: 0» معَ «سطورٌ مَعْدودةٌ: 1»
        // هيَ العبارةُ التي تفرُقُ عن «سطورٌ تُرِكَت بلا عددٍ: 1».
        Assert.Contains("سطورٌ مَعْدودةٌ: 1", notes, StringComparison.Ordinal);
        Assert.Contains("وحداتٌ: 0", notes, StringComparison.Ordinal);
        Assert.Contains("سطورٌ تُرِكَت بلا عددٍ: 0", notes, StringComparison.Ordinal);
        Assert.Equal("1", await db.ScalarAsync($"SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' " +
            $"AND ReferenceId = {documentId}"));

        var board = await db.CreateSettlement().GetDifferencesAsync();
        var row = Assert.Single(board.Rows);
        Assert.Equal(0m, row.CountedQuantity);
        Assert.Equal(-12m, row.SheetLedgerGap);
        Assert.Equal("الورقةُ لا تُطابِقُ دفترَ مساءِها", row.Cause);
        Assert.True(row.Actionable);
        Assert.Equal(1, board.CountedRows);

        // والقرارُ يُنفَّذُ: رفٌّ أُعلِنَ خاليًا يفرغُ حركةً لا محوَ صفٍّ.
        var settled = await db.CreateSettlement().SettleAsync(new StockSettleRequestDto
        {
            ProductId = await db.CardIdAsync(RouterCard),
            WarehouseId = await db.MainWarehouseIdAsync(),
            CountedQuantity = 0m,
            Reason = "ورقةُ جردٍ: الرفُّ خلا",
        }, userId: null);
        Assert.Equal(-12m, settled.Delta);
        Assert.Equal(0m, settled.After);
        Assert.Equal(0m, await db.ShelfQuantityAsync(RouterCard));
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));
    }

    /// <summary>ورقةٌ كلُّ أسطرِها بلا رقمٍ لا تُوقَّعُ: اعتمادُها يملأُ الدفترَ بسطورٍ لا رقمَ
    /// لها، والاعتمادُ بلا رقمٍ توقيعٌ على ورقةٍ فارغةٍ.</summary>
    [MySqlFact]
    public async Task ASheetOfNothingButBlanksRefusesItsOwnSignature()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 10m, asOf: CountDate);

        var count = db.CreateCount();
        var draft = await count.AnalyzeBaselineAsync(CountDate, "ورقةٌ بيضاءُ");
        foreach (var line in draft.Lines) line.CountedQuantity = null;

        var error = await Assert.ThrowsAsync<Exception>(() => count.ApproveBaselineAsync(draft, userId: null));
        Assert.Contains("لا سطرَ مَعْدودَ في الورقةِ", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(0, await db.CountAsync("StockCountLines"));
        Assert.Equal(2, await db.CountAsync("MaterialMovements"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
        Assert.Equal(5m, await db.ShelfQuantityAsync(LampCard));
    }

    /// <summary>مسوّدةٌ مُحوَّرةٌ لا تُقرَأُ كما كُتِبَت: سطرانِ لرفٍّ واحدٍ رصيدٌ يُعتمَدُ
    /// مرّتينِ، وعددٌ سالبٌ رفٌّ لا يُعَدُّ دونَ صفرٍ — والاثنانِ يمشيانِ إلى الدفترِ لو
    /// صدَّقَ المحرِّكُ ما أرسَلَهُ الجسدُ.</summary>
    [MySqlFact]
    public async Task ADuplicateOrNegativeCountOnADraftIsRefusedBeforeItIsStored()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);

        var count = db.CreateCount();
        var doubled = await count.AnalyzeBaselineAsync(CountDate, "ورقةٌ فيها رفٌّ مرّتينِ");
        var first = doubled.Lines[0];
        doubled.Lines.Add(new StockCountDraftLineDto
        {
            ProductId = first.ProductId, WarehouseId = first.WarehouseId,
            Code = first.Code, Name = first.Name, CountedQuantity = 3m,
        });
        var twin = await Assert.ThrowsAsync<Exception>(() => count.ApproveBaselineAsync(doubled, userId: null));
        Assert.Contains("سطرانِ لمادةٍ واحدةٍ", twin.Message, StringComparison.Ordinal);

        var negative = await count.AnalyzeBaselineAsync(CountDate, "ورقةٌ بسالبٍ");
        negative.Lines[0].CountedQuantity = -1m;
        var minus = await Assert.ThrowsAsync<Exception>(() => count.ApproveBaselineAsync(negative, userId: null));
        Assert.Contains("لا كمّيَةَ عدٍّ سالبةً", minus.Message, StringComparison.Ordinal);

        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
    }

    /// <summary>بابُ التسويةِ لا يقرَأُ الخانةَ الفارغةَ صفراً: من أرسلَ رفًّا بلا رقمٍ
    /// كانَ يفرغُ مخزونَهُ بيدٍ لم تكتبْ شيئاً، والكمّيَةُ السالبةُ لا معنى لها على رفٍّ.</summary>
    [MySqlFact]
    public async Task ASettlementWithNoNumberRefusesToEmptyTheShelf()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var productId = await db.CardIdAsync(RouterCard);
        var warehouseId = await db.MainWarehouseIdAsync();

        var blank = await Assert.ThrowsAsync<Exception>(() => db.CreateSettlement().SettleAsync(
            new StockSettleRequestDto
            {
                ProductId = productId, WarehouseId = warehouseId, CountedQuantity = null,
                Reason = "محاولةٌ بإرسالِ خانةٍ فارغةٍ",
            }, userId: null));
        Assert.Contains("لا تُغلَقُ فروقةٌ بلا كمّيَةٍ مكتوبةٍ", blank.Message, StringComparison.Ordinal);

        var minus = await Assert.ThrowsAsync<Exception>(() => db.CreateSettlement().SettleAsync(
            new StockSettleRequestDto
            {
                ProductId = productId, WarehouseId = warehouseId, CountedQuantity = -3m,
                Reason = "محاولةٌ بعددٍ تحتَ الصفرِ",
            }, userId: null));
        Assert.Contains("لا يُعَدُّ رفٌّ بكمّيَةٍ سالبةٍ", minus.Message, StringComparison.Ordinal);

        Assert.Equal(12m, await db.ShelfQuantityAsync(RouterCard));
        Assert.Equal(1, await db.CountAsync("MaterialMovements"));
        Assert.Equal(0, await db.CountAsync("JournalEntries"));
    }

    /// <summary>الفراغُ على السلكِ فراغٌ في النموذجِ: «لم تُعَدَّ» يمشي nullًاً من الشاشةِ،
    /// لا صفرًا يصنعُهُ النقلُ. والحالةُ الشرعيّةُ تمرُّ — صفرٌ مكتوبٌ يبقى رقماً، وغيابُ
    /// الحقلِ كلِّهِ يبقى سؤالاً.</summary>
    [Fact]
    public void ANullCountedQuantityStaysNullOnTheWireAndZeroStaysZero()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var sheet = JsonSerializer.Deserialize<StockCountDraftDto>(
            "{\"countDate\":\"2026-11-18\",\"sourceReference\":\"ورقةٌ موقَّعةٌ\",\"lines\":["
            + "{\"productId\":7,\"warehouseId\":3,\"countedQuantity\":null},"
            + "{\"productId\":8,\"warehouseId\":3}]}", options);

        Assert.Null(sheet.Lines[0].CountedQuantity);
        Assert.Null(sheet.Lines[1].CountedQuantity);

        Assert.Null(JsonSerializer.Deserialize<StockSettleRequestDto>(
            "{\"productId\":7,\"warehouseId\":3,\"reason\":\"ورقةٌ\",\"countedQuantity\":null}",
            options).CountedQuantity);
        Assert.Equal(0m, JsonSerializer.Deserialize<StockSettleRequestDto>(
            "{\"productId\":7,\"warehouseId\":3,\"reason\":\"ورقةٌ\",\"countedQuantity\":0}",
            options).CountedQuantity!.Value);

        // واليدُ التي تكتبُ صفرًا تُرسِلُ صفراً، والتي تُمحو خانَتُها تُرسِلُ nullًاً لا 0:
        // لو سقطَ الحقلُ من الجسدِ لانقلَبَ القرارُ إلى غيابٍ، والعكسُ إلى قرارٍ.
        Assert.Contains("\"countedQuantity\":null",
            JsonSerializer.Serialize(new StockSettleRequestDto
            {
                ProductId = 7, WarehouseId = 3, Reason = "رفٌّ لم يُعَدَّ", CountedQuantity = null,
            }, options), StringComparison.Ordinal);
    }

    /// <summary>
    /// ورقةُ الجردِ تُقرَأُ وتُوقَّعُ داخلَ مراكزِ صاحبِها: رفٌّ في فرعٍ آخرَ لا يظهرُ سطرًا
    /// في المسوّدةِ، ولا ثمنُهُ في مسردِ الفجواتِ، ولا مسارُ رصيدِهِ في صفحةِ السؤالِ. الحارسُ
    /// في القراءةِ لا في الكتابةِ وحدَها، لأنَّ مسوّدَةً تُعرِضُ ما لا يراهُ الموظفُ تسريبٌ
    /// قبلَ أن تكونَ خطأَ رقمٍ.
    /// </summary>
    [MySqlFact]
    public async Task ACountDraftIsDrawnOnlyFromTheShelvesTheSessionSees()
    {
        await using var db = await CountPlate.CreateAsync();
        // رفٌّ للشركةِ كلِّها (لا مركزَ لهُ) ورفٌّ في طرطوسَ: المقيَّدُ يرى الأولَ ولا يرى
        // الثانيَ — عهدُ الرفِّ بلا مركزٍ أنَّهُ لكلِّ من في الشركةِ، لا لطرطوسَ وحدَها.
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        await db.SeedImportedCardAsync(CableCard, quantity: 4m, cost: 0m, asOf: CountDate);
        var homs = await db.AddBranchAsync("HOM", "فرعُ حمصَ");
        var tartus = await db.AddBranchAsync("TAR", "فرعُ طرطوسَ");
        var tartusShelf = await db.AddWarehouseAsync("WH-TAR", "مخزنُ طرطوسَ", tartus);
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 0m, asOf: CountDate,
            warehouseId: tartusShelf);

        var owner = db.CreateCount();
        var ownerDraft = await owner.AnalyzeBaselineAsync(CountDate, "ورقةُ المالكِ");
        Assert.Equal(3, ownerDraft.Lines.Count);
        // والفجواتُ عندَهُ ثلاثةُ رفوفٍ، ثمنُها لا يُدرى على اثنينِ منها.
        Assert.Equal(2, (await owner.GetCostGapsAsync()).Count);

        var clerk = await db.AddStaffAsync("homs-clerk", "Employee", "Assigned", homs);
        db.ActAs(clerk, "Employee");
        var scoped = db.CreateCount();

        var draft = await scoped.AnalyzeBaselineAsync(CountDate, "ورقةُ موظفِ حمصَ");
        Assert.Equal(new[] { RouterCard, CableCard }, draft.Lines.Select(l => l.Code).ToArray());

        var gaps = await scoped.GetCostGapsAsync();
        var gap = Assert.Single(gaps);
        Assert.Equal(CableCard, gap.Code);

        // رفٌّ لا تراهُ فلا تُقرَأُ حركاتُهُ: صفحةُ المسارِ دفترٌ كاملٌ لا رقمٌ واحدٌ.
        var lampId = await db.CardIdAsync(LampCard);
        await Assert.ThrowsAsync<BranchScopeException>(() =>
            scoped.GetBalanceTrailAsync(lampId, tartusShelf, CountDate, null));
        // والرفُّ المرئيُّ يُجيبُ كما كانَ: الحارسُ يسدُّ البابَ لا يهدمُ الدكّةَ.
        var routerId = await db.CardIdAsync(RouterCard);
        var trail = await scoped.GetBalanceTrailAsync(routerId, await db.MainWarehouseIdAsync(),
            CountDate, null);
        Assert.Equal(12m, trail.OpeningQuantity);
    }

    /// <summary>لا توقيعَ ولا فكَّ لنسبةٍ على رفٍّ خارجَ المركزِ: المسوّدةُ لو حملَها موظفٌ
    /// من فرعٍ آخرَ تُرفَضُ بسببٍ يُسمِّي المستودعَ، والورقةُ المعتمدةُ لا تُفرَجُ نسبتُها
    /// بيدٍ لا تملُكُ قراءةَ سطرها. الرفضُ 403 لا «لا حركةَ استيرادٍ»: من قرَأَ الدفترَ بعدَ
    /// شهرٍ يجبُ أن يعرفَ أيَّ يدٍ رُدَّتْ ولماذا.</summary>
    [MySqlFact]
    public async Task ASheetNeitherSignsNorUnlinksAShelfOutsideItsBranch()
    {
        await using var db = await CountPlate.CreateAsync();
        await db.SeedImportedCardAsync(RouterCard, quantity: 12m, cost: 30m, asOf: CountDate);
        var homs = await db.AddBranchAsync("HOM", "فرعُ حمصَ");
        var tartus = await db.AddBranchAsync("TAR", "فرعُ طرطوسَ");
        var tartusShelf = await db.AddWarehouseAsync("WH-TAR", "مخزنُ طرطوسَ", tartus);
        await db.SeedImportedCardAsync(LampCard, quantity: 5m, cost: 10m, asOf: CountDate,
            warehouseId: tartusShelf);

        // مسوّدةُ المالكِ: رفٌّ للشركةِ ورفٌّ طرطوسيٌّ، والاثنانِ بمصدرٍ مُفسَّرٍ — فأيُّ
        // رفضٍ بعدَ ذلكَ على الرفِّ لا على الشهادةِ.
        var owner = db.CreateCount();
        var ownerDraft = await owner.AnalyzeBaselineAsync(CountDate, "ورقةُ المالكِ");
        Assert.Equal(2, ownerDraft.Lines.Count);
        Assert.All(ownerDraft.Lines, l => Assert.True(l.SourceVerified));

        var clerk = await db.AddStaffAsync("homs-clerk", "Employee", "Assigned", homs);
        db.ActAs(clerk, "Employee");
        var scoped = db.CreateCount();

        // مسوّدةٌ مُهرَّبةٌ من شاشةِ المالكِ: السطرُ الطرطوسيُّ رقمُهُ صحيحٌ ومصدرُهُ مُفسَّرٌ،
        // ومعَ ذلكَ لا يمرُّ — والحارسُ هنا قبلَ أيِّ كتابةٍ، فلا ورقةَ نصفُها في الدفترِ.
        var forged = await scoped.AnalyzeBaselineAsync(CountDate, "ورقةُ موظفِ حمصَ");
        Assert.Single(forged.Lines);
        forged.Lines.Add(ownerDraft.Lines.Single(l => l.Code == LampCard));
        var denied = await Assert.ThrowsAsync<BranchScopeException>(() =>
            scoped.ApproveBaselineAsync(forged, userId: null));
        Assert.Contains("ليس ضمن مراكزك", denied.Message, StringComparison.Ordinal);
        Assert.Equal(0, await db.CountAsync("StockCountDocuments"));
        Assert.Equal("0", await db.ScalarAsync(
            "SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceId IS NOT NULL"));

        // المالكُ يوقِّعُ رفَّ طرطوسَ: سطرانِ ونسبتانِ، والورقةُ تصيرُ بعدَ ذلكَ مِلكَ من يرى
        // سطرَها لا مِلكَ من وقَّعَها.
        db.ClearSession();
        var documentId = await owner.ApproveBaselineAsync(ownerDraft, userId: null);
        Assert.Equal(2, await db.CountAsync("StockCountLines"));
        Assert.Equal("2", await db.ScalarAsync(
            "SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' AND ReferenceId IS NOT NULL"));

        // وفكُّ النسبةِ كتابةٌ في دفترِ ذلكَ الرفِّ: لا يُطلَقُ ما نُسِبَ بيدٍ لا تقرَأُهُ.
        db.ActAs(clerk, "Employee");
        var unlink = await Assert.ThrowsAsync<BranchScopeException>(() => scoped.UnattributeAsync(documentId));
        Assert.Contains("ليس ضمن مراكزك", unlink.Message, StringComparison.Ordinal);
        Assert.Equal("2", await db.ScalarAsync(
            "SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' AND ReferenceId IS NOT NULL"));

        // صاحبُ المركزِ يفتَحُ ورقَتَهُ: الحالةُ الشرعيّةُ تمرُّ، والحارسُ لا يُغلقُ الجردَ على
        // من وقفَ على الرفِّ فعلًا.
        db.ClearSession();
        Assert.Equal(2, await owner.UnattributeAsync(documentId));
        Assert.Equal("0", await db.ScalarAsync(
            "SELECT COUNT(*) FROM MaterialMovements WHERE ReferenceType = 'Import' AND ReferenceId IS NOT NULL"));
    }

    /// <summary>الحارسُ في عقدِ البابِ لا في ذاكرةِ من كتَبَهُ: ورقةُ الجردِ تسمعُ نطاقَ
    /// صاحبِها من الجلسةِ، فأيُّ بابٍ يُفتَحُ بلا BranchScopeService يُعيدُ الرفوفَ كلَّها
        /// إلى كلِّ يدٍ، وهوَ عينُ ما سدَّتْهُ هذهِ الورقةُ.</summary>
    [Fact]
    public void TheCountServiceIsBuiltHearingItsBranchScope()
    {
        var ctor = Assert.Single(typeof(StockCountService).GetConstructors());
        Assert.Contains(ctor.GetParameters(), p => p.ParameterType == typeof(BranchScopeService));
    }

    private async Task<Dictionary<string, (decimal Debit, decimal Credit)>> PostedAsync(
        CountPlate db, string reference)
    {
        await using var context = db.CreateContext();
        var rows = await context.JournalEntryLines.AsNoTracking()
            .Where(l => l.JournalEntry.ReferenceNumber == reference)
            .Join(context.Accounts, l => l.AccountId, a => a.Id, (l, a) =>
                new { a.Code, l.Debit, l.Credit })
            .ToListAsync();

        var map = new Dictionary<string, (decimal Debit, decimal Credit)>();
        foreach (var row in rows)
        {
            var found = map.TryGetValue(row.Code, out var acc) ? acc : (0m, 0m);
            map[row.Code] = (found.Item1 + row.Debit, found.Item2 + row.Credit);
        }
        return map;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الجردُ صفحةٌ في قاعدةٍ لا في ذاكرة.";
        }
    }

    /// <summary>لوحةٌ رَمِيّةٌ بمصدرٍ واحدٍ: الاستيرادُ يُخلِّفُ حركةً واحدةً لكلِّ مادةٍ،
    /// واليدُ في القاعدةِ هي ما يكسرُ التطابقَ لأنَّ الورقةَ تُسألُ عنهُ لا عن البطاقةِ.</summary>
    private sealed class CountPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly string _connectionString;
        // الجلسةُ والخزانةُ واحدةٌ لكلِّ خدماتِ اللوحةِ: النطاقُ يُسمَعُ من HttpContext كما
        // في الإنتاجِ، فلو أُعطِيَ كلُّ بابٍ وصولاً جديداً لأقرأَ كلٌّ منهُ عالَمًا غيرَ
        // الذي قرَأَهُ صاحبُهُ وصارَ الإثباتُ على نسخةٍ من البابِ لا يفتَحُها أحدٌ.
        private readonly HttpContextAccessor _http = new();
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private bool _disposed;

        private CountPlate(string admin, string databaseName, string connectionString,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = admin;
            _databaseName = databaseName;
            _connectionString = connectionString;
            Options = options;
            Secrets = secrets;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<CountPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_count_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await using var command = new MySqlCommand(
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
                await command.ExecuteNonQueryAsync();
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new CountPlate(
                admin.ToString(), name, connectionString,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                // دليلُ الحساباتِ يُزرَعُ كما يُزرَعُ عندَ الإقلاعِ: بلا 1201 و1501 يسقطُ
                // قيدُ التسويةِ على الحسابِ المجهولِ، فيُقرأُ عطلُ المنطقِ عطلَ بيئةٍ.
                await new AccountingService(context).InitializeDefaultChartOfAccountsAsync();
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, _cache, _http);

        public StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        public AuditService CreateAudit(AppDbContext context) =>
            new(context, _http, NullLogger<AuditService>.Instance);

        public StockCountService CreateCount()
        {
            var context = CreateContext();
            return new StockCountService(context, CreateAudit(context), CreateBranches(context));
        }

        /// <summary>يدٌ تحملُ هويّةَ موظفٍ في مركزٍ: النطاقُ يُسمَعُ من الجلسةِ كما في
        /// الطلبِ الحقيقيِّ، فالحاجزُ يُختبَرُ حيثُ يعملُ لا حيثُ يُستَحضَرُ.</summary>
        public void ActAs(int userId, string role)
        {
            var identity = new System.Security.Claims.ClaimsIdentity(new[]
            {
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier,
                    userId.ToString()),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, $"staff-{userId}"),
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, role),
            }, "TestAuth");
            _http.HttpContext = new DefaultHttpContext { User = new System.Security.Claims.ClaimsPrincipal(identity) };
        }

        /// <summary>بلا جلسةٍ: المالكُ واليدُ النظاميّةُ — النطاقُ مفتوحٌ، والورقةُ تُقرَأُ
        /// كلَّها. هذا وجهُ القراءةِ القديمُ، ولا يُثبَتُ حاجزٌ إلّا بعدَ إثباتِ ما يترُكُهُ.</summary>
        public void ClearSession() => _http.HttpContext = null;

        public async Task<int> AddBranchAsync(string code, string name)
        {
            await using var context = CreateContext();
            var branch = new Branch { Code = code, Name = name, IsActive = true, CreatedAt = DateTime.Now };
            context.Branches.Add(branch);
            await context.SaveChangesAsync();
            return branch.Id;
        }

        public async Task<int> AddWarehouseAsync(string code, string name, int? branchId)
        {
            await using var context = CreateContext();
            var warehouse = new Warehouse
            {
                Code = code, Name = name, BranchId = branchId,
                IsMain = false, IsActive = true, CreatedAt = DateTime.Now,
            };
            context.Warehouses.Add(warehouse);
            await context.SaveChangesAsync();
            return warehouse.Id;
        }

        public async Task<int> AddStaffAsync(string username, string role, string scope, int? branchId)
        {
            await using var context = CreateContext();
            var user = new User
            {
                Username = username, Password = "not-a-real-hash", FullName = username,
                Role = role, Status = "Active", BranchScope = scope, BranchId = branchId,
                CreatedAt = DateTime.Now,
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            return user.Id;
        }

        public StockSettlementService CreateSettlement()
        {
            var context = CreateContext();
            return new StockSettlementService(context, CreateStock(context),
                CreateBranches(context), CreateAudit(context), new AccountingService(context),
                NullLogger<StockSettlementService>.Instance);
        }

        /// <summary>بطاقةٌ دخلَتِ الرفَّ باسمِ الاستيرادِ: الطريقُ الشرعيُّ وحدَهُ، لأنَّ صِفراً
        /// يُكتَبُ في ProductStocks بيدِهِ رصيدٌ لا حركةَ لهُ — وهوَ ما تجيءُ الورقةُ
        /// لتكشفَهُ لا لتُعيدَهُ. والعملةُ تُسمَّى هنا: بطاقةٌ دولاريّةٌ تسألُ السوقَ عندَ
        /// الترحيلِ، وأخرى ليريّةٌ رقمُها رقمُ الدفترِ فلا تُضرَبُ في شيءٍ.</summary>
        public async Task SeedImportedCardAsync(string code, decimal quantity, decimal cost, DateTime asOf,
            int? warehouseId = null, string currency = "USD")
        {
            await using var context = CreateContext();
            var product = new Product
            {
                Code = code, Name = "مادةُ الجردِ", Unit = "قطعة",
                CostPrice = cost, SellPrice = 100m, PriceCurrency = currency,
                Quantity = 0, IsActive = true, CreatedAt = DateTime.Now,
            };
            context.Products.Add(product);
            await context.SaveChangesAsync();

            product.Quantity = quantity;
            await CreateStock(context).AlignToAsync(product, warehouseId, "Import",
                "رصيدٌ من استيرادِ ShamTechPOS", null, adoptLegacy: false);
            await context.SaveChangesAsync();

            await ExecuteAsync($"UPDATE MaterialMovements SET Date = '{asOf:yyyy-MM-dd HH:mm:ss}' " +
                $"WHERE ProductId = {product.Id} AND ReferenceType = 'Import'");
        }

        /// <summary>سعرُ صرفٍ كما يسجّلُهُ الدفترُ: رقمٌ ليومٍ بيدٍ سمَّت من أينَ جاءَ.
        /// اليدُ جزءٌ من السعرِ لا زينةٌ عليه، وصفٌّ بلا مصدرٍ رقمٌ في الهواءِ لا شهادةٌ
        /// في سجلٍّ — وبلاهُ يبقى الدولارُ دولاراً لا يدخلُ دفترَ الليرةِ.</summary>
        public async Task SeedRateAsync(string currency, decimal rate, DateTime effectiveDate, string source)
        {
            await using var context = CreateContext();
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = currency, Rate = rate, EffectiveDate = effectiveDate,
                Source = source, CreatedBy = "count-test", CreatedAt = DateTime.Now,
            });
            await context.SaveChangesAsync();
        }

        /// <summary>ملفٌّ ثانٍ دخلَ بعدَ الورقةِ: البطاقةُ تزيدُ والرفُّ يمشي معَها بحركةِ
        /// استيرادٍ لا صاحبَ لها — وهوَ سؤالُ النسبةِ الباقيةِ عملًا مستقلًّا، لا فروقةُ عدٍّ.</summary>
        public async Task SeedMoreImportAsync(string code, decimal quantity, DateTime asOf)
        {
            await using var context = CreateContext();
            var product = await context.Products.SingleAsync(p => p.Code == code);
            product.Quantity += quantity;
            await CreateStock(context).AlignToAsync(product, null, "Import",
                "ملفُّ ShamTechPOS ثانٍ", null, adoptLegacy: false);
            await context.SaveChangesAsync();

            await ExecuteAsync($"UPDATE MaterialMovements SET Date = '{asOf:yyyy-MM-dd HH:mm:ss}' " +
                $"WHERE ProductId = {product.Id} AND ReferenceType = 'Import' AND ReferenceId IS NULL");
        }

        public async Task PostOutAsync(int productId, int warehouseId, decimal quantity, DateTime asOf)
        {
            await using var context = CreateContext();
            var product = await context.Products.SingleAsync(p => p.Id == productId);
            await CreateStock(context).PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = warehouseId,
                Direction = "Out",
                Quantity = quantity,
                ReferenceType = "Manual",
                Notes = "صادرٌ بعدَ الجردِ",
                EnforceAvailability = true,
                AsOfDate = asOf,
            });
            await context.SaveChangesAsync();
        }

        public async Task<int> CardIdAsync(string code)
        {
            await using var context = CreateContext();
            return await context.Products.Where(p => p.Code == code).Select(p => p.Id).SingleAsync();
        }

        public async Task<int> MainWarehouseIdAsync()
        {
            await using var context = CreateContext();
            return (await CreateStock(context).GetMainWarehouseAsync()).Id;
        }

        public async Task<decimal> ShelfQuantityAsync(string code)
        {
            await using var context = CreateContext();
            var id = await CardIdAsync(code);
            return await context.ProductStocks.Where(s => s.ProductId == id).SumAsync(s => s.Quantity);
        }

        public async Task<decimal> CardQuantityAsync(string code)
        {
            await using var context = CreateContext();
            return await context.Products.Where(p => p.Code == code).Select(p => p.Quantity).SingleAsync();
        }

        public async Task<(decimal Quantity, DateTime Date, string Direction, string ReferenceType,
            int? ReferenceId, int? SourceLineId)> MovementRowAsync(string code)
        {
            var raw = await ScalarAsync(
                "SELECT CONCAT(IFNULL(CAST(m.Quantity AS CHAR), 'NULL'), '|', " +
                "DATE_FORMAT(m.Date, '%Y-%m-%d %H:%i:%s'), '|', m.Direction, '|', m.ReferenceType, '|', " +
                "IFNULL(m.ReferenceId, 'NULL'), '|', IFNULL(m.SourceLineId, 'NULL')) " +
                $"FROM MaterialMovements m JOIN Products p ON p.Id = m.ProductId WHERE p.Code = '{code}' " +
                "AND m.ReferenceType = 'Import' LIMIT 1");
            var parts = raw.Split('|');
            return (
                decimal.Parse(parts[0], CultureInfo.InvariantCulture),
                DateTime.Parse(parts[1], CultureInfo.InvariantCulture),
                parts[2], parts[3],
                parts[4] == "NULL" ? null : int.Parse(parts[4], CultureInfo.InvariantCulture),
                parts[5] == "NULL" ? null : int.Parse(parts[5], CultureInfo.InvariantCulture));
        }

        public async Task<int> CountAsync(string table) =>
            int.Parse(await ScalarAsync($"SELECT COUNT(*) FROM {table}"), CultureInfo.InvariantCulture);

        public async Task<string> ScalarAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToString(await command.ExecuteScalarAsync());
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        /// <summary>إسقاطُ الجدولَينِ في اتصالٍ واحدٍ: «FOREIGN_KEY_CHECKS» اسمُها جلسةٌ،
        /// فمن أسقَطَ في اتصالٍ وأعادَ الفحصَ في آخرَ تركَ الربطَ يمنعُ الإسقاطَ — والقياسُ
        /// حينَها يسقطُ هو لا البياناتُ.</summary>
        public async Task DropCountTablesAsync()
        {
            await using var connection = await OpenAsync();
            await using (var off = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 0", connection))
                await off.ExecuteNonQueryAsync();
            foreach (var table in CountTables)
            {
                await using var drop = new MySqlCommand($"DROP TABLE IF EXISTS `{table}`", connection);
                await drop.ExecuteNonQueryAsync();
            }
            await using var on = new MySqlCommand("SET FOREIGN_KEY_CHECKS = 1", connection);
            await on.ExecuteNonQueryAsync();
        }

        /// <summary>الاتّساعُ كما تقرؤُهُ القاعدةُ: النوعُ وقابليةُ الفراغِ والافتراضيُّ —
        /// ثلاثةُها معاً، لأنَّ «decimal» بلا دقّتِهِ رقمٌ آخرُ لا يُفرَّقُ عن (65,30).</summary>
        public async Task<string> ColumnSpecAsync(string table, string column) =>
            await ScalarAsync("SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '-')) " +
                "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");

        /// <summary>مفاتيحُ التفرُّدِ باسمِها وترتيبِ أعمدتِها: «موجودٌ» لا تكفي، فعمودٌ
        /// زائدٌ أو تسلسلٌ مقلوبٌ يُبطلُ قيدَ العدِّ الواحدِ.</summary>
        public async Task<string> UniqueKeysAsync(string table) =>
            await ScalarAsync("SELECT GROUP_CONCAT(CONCAT(INDEX_NAME, ':', SEQ_IN_INDEX, ':', COLUMN_NAME) " +
                "ORDER BY INDEX_NAME, SEQ_IN_INDEX) FROM information_schema.STATISTICS " +
                "WHERE TABLE_SCHEMA = DATABASE() " +
                $"AND TABLE_NAME = '{table}' AND NON_UNIQUE = 0 AND INDEX_NAME <> 'PRIMARY'") ?? "";

        /// <summary>قاعدةُ الحذفِ لا وجودُ الربطِ وحدَهُ: «RESTRICT» معنى الورقةِ لا زينةُ
        /// أدائِها، فربطٌ يحذفُ بصمتٍ أوراقَ الجردِ كلَّما حذفتَ مادةً هو ضدُّ ما جاءتْ لهُ.
        /// لا صفٌّ = لا ربطَ على العمودِ أصلاً، والاختبارُ يقرأُ «NO-FOREIGN-KEY» لا فراغاً.</summary>
        public async Task<string> DeleteRuleAsync(string table, string column)
        {
            var rule = await ScalarAsync(
                "SELECT rc.DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS rc " +
                "JOIN information_schema.KEY_COLUMN_USAGE kcu " +
                "ON kcu.CONSTRAINT_SCHEMA = rc.CONSTRAINT_SCHEMA AND kcu.CONSTRAINT_NAME = rc.CONSTRAINT_NAME " +
                "WHERE rc.CONSTRAINT_SCHEMA = DATABASE() " +
                $"AND kcu.TABLE_NAME = '{table}' AND kcu.COLUMN_NAME = '{column}'");
            return string.IsNullOrEmpty(rule) ? "NO-FOREIGN-KEY" : rule;
        }

        private async Task<MySqlConnection> OpenAsync()
        {
            var connection = new MySqlConnection(_connectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
            await command.ExecuteNonQueryAsync();
        }
    }
}
