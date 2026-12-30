using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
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
/// لكلِّ بابٍ يُحرِّكُ المخزونَ سياسةٌ مكتوبةٌ، ولثمنِ الصادرِ شاهدٌ لا ثمنُ المبيعِ (#21/٤).
///
/// البابُ كانَ كلمةً حرَّةً: «ReferenceType» يُملَأُ بما اتّفقَ، والسجلُّ يعرضُ ما كُتِبَ
/// كما كُتِبَ، فلا أحدَ يسألُ أيُّ قيدٍ يقفُ خلفَ هذا السطرِ — ومن فتحَ باباً جديداً لم
/// يسمَعْ بهِ أحدٌ أضافَ رصيداً لا مصدرَ لهُ، وهوَ بعينِهِ ما قالَ المالكُ لا يُعتمَدُ.
/// السجلُّ اليومَ مصدرٌ واحدٌ: اسمُ البابِ وسياسَتُهُ وشاهدُهُ، والكتابةُ ببابٍ غيرِ
/// مُسجَّلٍ تُرفَضُ قبلَ أن تلمسَ رقماً.
///
/// وأمّا ثمنُ السطرِ فكانَ ثمنَ المبيعِ لا ثمنَ الشراءِ: حركةٌ صادرَةٌ كُتِبَ فيها
/// «unitPrice» تقرَأُ رفّاً خرجَ بثمنِهِ الذي بُيِعَ بهِ، فربحُ الفترةِ هامشٌ مُكرَّرٌ
/// وقيمةُ المخزونِ سوقٌ لا رفٌّ. والبطاقةُ التي لا ثمنَ لَها تُترَكُ بلا رقمٍ، والصفرُ
/// فيها جهلٌ لا مجانٌ، والراجعُ من تحويلٍ يحملُ لقطةَ ما خرجَ لا بطاقةَ اليومِ.
///
/// الفجوةُ المعلنَةُ ليست تسويةً: أبوابٌ «Unposted» تحرَّكُ فيها القيمةُ ولا يقرَأُ
/// الدفترُ لها شاهداً، وسدُّها قيدٌ مختلَعٌ — وهوَ قرارُ صاحبِ العملِ، لا قرارُ هذا الملفِّ.
/// </summary>
public class StockDoorPolicyTests
{
    /// <summary>كلُّ حرفٍ يُحرِّكُ رفّاً من شيفرةِ الإنتاجِ يجبُ أن يجِدَ بابَهُ مُسمّى،
    /// وإلا كانَ الحارسُ يحمي قائمةً لا واقعاً: نمطٌ جديدٌ في Services/ يُرفَضُ هنا
    /// بلا قاعدةٍ ولا اتصالٍ، فيُرى الكسرُ في أولِ تشغيلٍ لا في ميزانِ عامٍ لاحقٍ.</summary>
    [Fact]
    public void EveryDoorTheProductionCodeWritesIsNamedInTheRegister()
    {
        var written = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Services"), "*.cs"))
        {
            foreach (var door in WrittenDoors(File.ReadAllText(file))) written.Add(door);
        }

        Assert.True(written.Count >= 10,
            $"لم يُقرَأْ من الأبوابِ إلا {written.Count} — القارئُ انكسرَ لا الشيفرةُ نظيفةٌ.");

        var registered = StockDoors.All.Select(d => d.Name).ToList();
        var missing = written.Where(name => !registered.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.Empty(missing);
    }

    /// <summary>السياسةُ نفسها عقدٌ لا تعليقٌ حرٌّ: كلُّ بابٍ لهُ وسمٌ وشاهدٌ وكلمةٌ،
    /// والأبوابُ التي بلا قيدٍ قائمةٌ بأسمائِها — فمن أرادَ باباً جديداً «Unposted»
    /// كتبَهُ هنا علناً، لم يُصبِحْ فجوةً لم يلحظْها أحدٍ.</summary>
    [Fact]
    public void TheRegisterStatesItsUnpostedGapsByNameAndNothingElseJoinsThem()
    {
        Assert.All(StockDoors.All, door =>
        {
            Assert.False(string.IsNullOrWhiteSpace(door.Label));
            Assert.False(string.IsNullOrWhiteSpace(door.Witness));
            Assert.False(string.IsNullOrWhiteSpace(StockDoors.PolicyWord(door.Policy)));
        });

        // وسمانِ متشابهانِ شاشةٌ تقرَأُ باباً واحدًا حيثُ كانَ اثنانِ بمالينِ مختلفينِ.
        var labels = StockDoors.All.Select(d => d.Label).ToList();
        Assert.Equal(labels.Count, labels.Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(new[]
        {
            "CardAdjust", "Import", "Manual", "Opening", "Purchase", "PurchaseCancel", "Sale", "SaleCancel"
        }, StockDoors.Unposted.Select(d => d.Name).ToArray());

        // المستندُ وحدهُ ما يُلزِمُ الدفترَ، والتوزيعُ بينَ رفّينِ لا يُلزِمُ شيئاً لأنَّ
        // الإجماليَّ لم يتحرَّك: لو ساوى الحارسُ «Transfer» بـ«SalesInvoice» لانتظرَ
        // الدفترُ قيداً لا وجهَ لهُ، ولو ساوى العكسَ لمرَّ رفٌّ بلا شاهدٍ.
        Assert.Equal(new[] { "PurchaseInvoice", "PurchaseInvoiceCancel", "SalesInvoice", "SalesInvoiceCancel" },
            StockDoors.All.Where(d => d.Policy == LedgerPolicy.Document)
                .Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Reconcile", "Transfer", "TransferUndo" },
            StockDoors.All.Where(d => d.Policy == LedgerPolicy.Redistribution)
                .Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Adjust" },
            StockDoors.All.Where(d => d.Policy == LedgerPolicy.CountDifference)
                .Select(d => d.Name).ToArray());
    }

    /// <summary>من لا يعرفُ الدفترَ لا يفتحُ باباً يَعِدُ بقيدٍ: «Adjust» سياسةُهُ
    /// 1501 مقابلَ 1201، فكتبَهُ من لا يحملُ AccountingService جعلَ في السجلِّ بابَيْنِ
    /// باسمٍ واحدٍ وسياستينِ — والميزانُ يقرَأُ الاسمَ لا النيّةَ. الحارسُ يقرَأُ الملفاتِ
    /// كما تُقرَأُ الشيفرةُ في المراجعةِ: كلُّ بابٍ يَعِدُ بقيدٍ لا يُكتَبُ إلا حيثُ يُعرَفُ
    /// الدفترُ، ومن أرادَ تسويةً صامتةً فلهُ بابٌ يسمّي صمتَهُ («CardAdjust»).</summary>
    [Fact]
    public void AFileThatDoesNotKnowTheLedger_NeverWritesADoorThatPromisesAJournal()
    {
        var journaling = new[] { LedgerPolicy.Document, LedgerPolicy.CountDifference };
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Services"), "*.cs"))
        {
            var source = File.ReadAllText(file);
            if (source.Contains("AccountingService", StringComparison.Ordinal)) continue;

            foreach (var door in WrittenDoors(source))
            {
                var registered = StockDoors.Find(door);
                if (registered != null && journaling.Contains(registered.Policy))
                    offenders.Add($"{Path.GetFileName(file)}:{door} ({StockDoors.PolicyWord(registered.Policy)})");
            }
        }

        Assert.True(offenders.Count == 0,
            "أبوابٌ تَعِدُ بقيدٍ كَتَبَتْها ملفاتٌ لا تعرفُ الدفترَ: " + string.Join("، ", offenders));
    }

    /// <summary>ثمنٌ لا عملةَ لهُ قرينٌ لا شاهدٌ: «PostAsync» كانَ يورِّثُ كلَّ رقمٍ
    /// عملَةَ البطاقةِ، ففاتورةٌ ليريةٌ على بطاقةٍ دولاريةٍ كتَبَت في السجلِّ «دولاراً»
    /// لرقمٍ ليرٍ وقيَمَتِهِ الميزانيةُ بأربعةَ عشرَ ضعفِهِ. العقدُ اليومَ: كلُّ سطرِ
    /// حركةٍ يكتبُ ثمنًا يسمّي عملتَهُ هو، ولا استثناءَ ولا توريثٌ صامتٌ.</summary>
    [Fact]
    public void EveryPostingThatWritesACost_NamesTheCurrencyOfThatCost()
    {
        var bare = new List<string>();

        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Services"), "*.cs"))
        {
            var source = File.ReadAllText(file);
            foreach (var posting in StockPostingBlocks(source))
            {
                if (posting.Contains("UnitCost", StringComparison.Ordinal)
                    && !posting.Contains("CostCurrency", StringComparison.Ordinal))
                    bare.Add(Path.GetFileName(file));
            }
        }

        Assert.True(bare.Count == 0,
            "حركاتٌ تكتبُ ثمنًا بلا عملةٍ مسمّاةٍ: " + string.Join("، ", bare));

        // والإرثُ الصامتُ نفسُهُ لو رجعَ أعادَ الرمزَ الذي حارسُهُ هنا: لا «??» يُخمِّنُ
        // عملَةَ البطاقةِ لرقمٍ جاءَ من مستندٍ بعملةٍ أخرى. الحارسُ يسمُّ الصيغةَ القديمةَ
        // بعينِها، فـ«(p.CostCurrency ?? "")» في مُسمِّي العملةِ سؤالٌ عن مدخلٍ لا تخمينٌ.
        var stock = File.ReadAllText(Path.Combine(RepositoryRoot(), "Services", "StockService.cs"));
        Assert.DoesNotContain("p.CostCurrency ?? Helpers.GoodsPricing", stock, StringComparison.Ordinal);
    }

    /// <summary>ثمنُ الوحدةِ ما دفعَهُ البائعُ لا ما أخذَهُ: سطرُ البيعِ المباشرِ يحملُ
    /// تكلفةَ البطاقةِ، والصادرُ المجهولُ يبقى مجهولاً — لا صفرًا يُحسَبُ ربحاً.</summary>
    [MySqlFact]
    public async Task TheSaleDoorRecordsWhatItPaidNotWhatItTook()
    {
        await using var db = await DoorPlate.CreateAsync();
        var priced = await db.AddCardAsync("بطاقةُ الثمنِ", cost: 40m, sell: 52m, quantity: 6m);
        var blind = await db.AddCardAsync("بطاقةٌ بلا ثمنٍ", cost: 0m, sell: 90m, quantity: 4m);

        await using (var context = db.CreateContext())
        {
            await db.CreateSales(context).Sell(new CreateSaleDto
            {
                ProductId = priced, Quantity = 2m, Notes = "بيعٌ من شاشةِ الصنفِ"
            });
            await db.CreateSales(context).Sell(new CreateSaleDto
            {
                ProductId = blind, Quantity = 1m, Notes = "بطاقةٌ لم يُسجَّلْ ثمنُها"
            });
            await context.SaveChangesAsync();
        }

        await using (var after = db.CreateContext())
        {
            var pricedLine = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "Sale" && m.ProductId == priced).ToListAsync());
            Assert.Equal(40m, pricedLine.UnitCost);
            Assert.Equal("USD", pricedLine.CostCurrency);
            Assert.NotEqual(52m, pricedLine.UnitCost);

            // المجهولُ غائبٌ لا صفرٌ: «لا ثمنَ مُدوَّنٍ» سؤالٌ، و«ثمنُهُ صفرٌ» جوابٌ كاذبٌ.
            var blindLine = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "Sale" && m.ProductId == blind).ToListAsync());
            Assert.Null(blindLine.UnitCost);
        }
    }

    /// <summary>بابٌ لا سياسةَ لهُ لا يُكتَبُ: الحارسُ قبلَ الرفِّ لا بعدَهُ، فلا يبقى
    /// سطرٌ في السجلِّ يسألُهُ المحاسبُ يومَ إغلاقِ عامٍ ولا يجدُ لهُ صاحباً.</summary>
    [MySqlFact]
    public async Task AnUnregisteredDoorIsRefusedBeforeItTouchesANumber()
    {
        await using var db = await DoorPlate.CreateAsync();
        var cardId = await db.AddCardAsync("بابٌ مجهولٌ", cost: 25m, sell: 33m, quantity: 0m);

        await using (var context = db.CreateContext())
        {
            var card = await context.Products.SingleAsync(p => p.Id == cardId);
            var movementsBefore = await context.MaterialMovements.CountAsync();

            var refused = await Record.ExceptionAsync(() =>
                db.CreateStock(context).PostAsync(new StockPosting
                {
                    Product = card, Direction = "In", Quantity = 5m, ReferenceType = "Neighbourhood"
                }));

            Assert.NotNull(refused);
            Assert.IsAssignableFrom<ArgumentException>(refused);
            OrdinalText.Has("بابُ حركةِ مخزونٍ", refused.Message);
            OrdinalText.Has("Neighbourhood", refused.Message);
            OrdinalText.Has("StockDoors", refused.Message);

            // الرفضُ لم يُخرِجْ سطراً ولم يلمسْ بطاقةً: لا في المتتبِّعِ ولا على القرصِ.
            Assert.DoesNotContain(context.ChangeTracker.Entries<MaterialMovement>(),
                e => e.State == EntityState.Added);
            await context.SaveChangesAsync();
            Assert.Equal(movementsBefore, await context.MaterialMovements.CountAsync());
            Assert.Equal(0m, (await context.Products.SingleAsync(p => p.Id == cardId)).Quantity);
        }
    }

    /// <summary>التراجعُ عن تحويلٍ يردُّ اللقطةَ كما كُتِبَت: ثمنَ يومَ خرجَ الرفُّ لا
    /// ثمنَ بطاقةٍ أُعيدَ تسعيرُها بعدَهُ، وعملَتَها لا عملةَ البطاقةِ اليومِ.</summary>
    [MySqlFact]
    public async Task ATransferUndoCarriesTheSnapshotOfTheLineNotTheCardOfToday()
    {
        await using var db = await DoorPlate.CreateAsync();
        var cardId = await db.AddCardAsync("لوحةُ التحويلِ", cost: 100m, sell: 140m, quantity: 10m);
        var main = await db.MainWarehouseIdAsync();
        var annex = await db.AddWarehouseAsync("WH-DOOR-ANNEX", "مستودعُ البابِ");

        await using (var context = db.CreateContext())
        {
            var ticket = await db.CreateStock(context).TransferAsync(new TransferStockDto
            {
                FromWarehouseId = main,
                ToWarehouseId = annex,
                Items = new List<TransferLineDto> { new() { ProductId = cardId, Quantity = 3m } }
            }, userId: null);
            await context.SaveChangesAsync();

            // البطاقةُ تُعادُ تسعيرُها بينَ التحويلِ والتراجعِ: من ردَّ ببطاقةِ اليومِ ردَّ
            // رفّاً برقمٍ لم يقرَأْهُ السطرُ الذي عَكَسَهُ.
            var card = await context.Products.SingleAsync(p => p.Id == cardId);
            card.CostPrice = 999m;
            await context.SaveChangesAsync();

            await db.CreateStock(context).UndoTransferAsync(ticket.Id, "موظفُ الاختبارِ");
            await context.SaveChangesAsync();
        }

        await using (var after = db.CreateContext())
        {
            var undone = await after.MaterialMovements
                .Where(m => m.ReferenceType == "TransferUndo").ToListAsync();
            Assert.Equal(2, undone.Count);
            Assert.All(undone, m =>
            {
                Assert.Equal(100m, m.UnitCost);
                Assert.Equal("USD", m.CostCurrency);
            });
            Assert.DoesNotContain(undone, m => m.UnitCost == 999m);
        }
    }

    /// <summary>الترميمُ يسمّي يدَهُ ولا يختلِعُ ثمنَاً: السطرُ الذي يردُمُ فجوةَ السجلِّ
    /// يحملُ اسمَ من ضغطَ «ترميم»، وبلا رقمٍ في عمودِ التكلفةِ لأنَّ لا أحدَ شهدَ رقماً.</summary>
    [MySqlFact]
    public async Task AReconciledGapNamesTheHandAndLeavesItsCostUnknown()
    {
        await using var db = await DoorPlate.CreateAsync();
        var cardId = await db.AddCardAsync("فجوةُ السجلِ", cost: 70m, sell: 80m, quantity: 0m);
        var main = await db.MainWarehouseIdAsync();
        var hand = await db.AddHandAsync("mustaqim");

        // رفٌّ يقرَأُ سبعةً والسجلُّ صفرٌ: فجوةٌ يكتبُها ترميمٌ، واليدُ التي أمرَت لهُ.
        await using (var context = db.CreateContext())
        {
            context.ProductStocks.Add(new ProductStock
            {
                ProductId = cardId, WarehouseId = main, Quantity = 7m, UpdatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        await using (var context = db.CreateContext())
        {
            var report = await db.CreateStock(context).ReconcileAsync(apply: true, take: 500, userId: hand);
            await context.SaveChangesAsync();
            Assert.True(report.Repaired >= 1);
        }

        await using (var after = db.CreateContext())
        {
            // سطرانِ لا واحدٌ: إعادةُ توزيعٍ تُساوي الرفوفَ بالبطاقةِ، وردمُ فجوةِ السجلِّ
            // يشرحُ الرصيدَ بلا تغييرِهِ — والاثنانِ من يدٍ واحدةٍ، والفرقُ بينَهما الثمنُ.
            var rows = await after.MaterialMovements
                .Where(m => m.ReferenceType == "Reconcile").ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, m => Assert.Equal(hand, m.CreatedBy));

            // الردمُ لا يشهدُ ثمنًا: لم يشتَرِهِ مستندٌ ولم تبعْهُ فاتورةٌ، فرقمُ البطاقةِ
            // عليهِ تخمينٌ يقرَأُهُ القارئُ بعدَ عامٍ شاهداً.
            var filler = Assert.Single(rows, m => m.UnitCost == null);
            OrdinalText.Has("ترميم فجوة السجل", filler.Notes);

            var redistributed = Assert.Single(rows, m => m.UnitCost != null);
            Assert.Equal(70m, redistributed.UnitCost);

            // والشاشةُ تسمّي صاحبَ السطرِ لا «النظامَ» عن عملٍ أمرَ بهِ إنسانٌ.
            var listed = await db.CreateStock(after).GetMovementsAsync(productId: cardId);
            Assert.All(listed, m => Assert.Equal("mustaqim", m.CreatedByName));
        }
    }

    /// <summary>بابٌ قديمٌ في السجلِّ لا تُعيدُ الشاشةُ رمزَهُ كما هو وتوهِمُ بأنَّهُ معروفٌ:
    /// القراءةُ لا ترفضُ (السجلُّ شاهدٌ لا طلبُ كتابةٍ)، لكنَّها تُسمّيهِ غيرَ مُسجَّلٍ.</summary>
    [MySqlFact]
    public async Task AHistoricRowWithNoDoorNameIsShownAsAnUnnamedDoor()
    {
        await using var db = await DoorPlate.CreateAsync();
        var cardId = await db.AddCardAsync("بابٌ تاريخيٌّ", cost: 10m, sell: 20m, quantity: 0m);
        var main = await db.MainWarehouseIdAsync();

        await using (var context = db.CreateContext())
        {
            context.MaterialMovements.Add(new MaterialMovement
            {
                ProductId = cardId, WarehouseId = main, Direction = "In", Quantity = 4m,
                BalanceAfter = 4m, ReferenceType = "LegacyBox", Date = DateTime.Now,
                CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        await using (var after = db.CreateContext())
        {
            var listed = await db.CreateStock(after).GetMovementsAsync(productId: cardId);
            var row = Assert.Single(listed);
            OrdinalText.Has("بابٌ غيرُ مُسجَّلٍ", row.ReferenceLabel);
            OrdinalText.Has("LegacyBox", row.ReferenceLabel);
        }
    }

    /// <summary>رقمٌ كتَبَهُ إنسانٌ لا تُورَّثُ لهُ عملةُ البطاقةِ: البطاقةُ دولاريةٌ
    /// والورقةُ التي نُقِلَ عنها الرقمُ ليريةٌ، ومن سكتَ عن العملةِ رُفِضَ سطرُهُ باسمِهِ
    /// قبلَ أن يلمسَ رفًّا — لا سطرٌ يقرَأُهُ الميزانُ ليرةً فيُضاعِفُ ما هوَ دولارٌ.</summary>
    [MySqlFact]
    public async Task AManualCostIsWrittenOnlyWithTheCurrencyItWasPaidIn()
    {
        await using var db = await DoorPlate.CreateAsync();
        var cardId = await db.AddCardAsync("ثمنٌ بلا لسانٍ", cost: 40m, sell: 52m, quantity: 10m);
        var main = await db.MainWarehouseIdAsync();

        await using (var context = db.CreateContext())
        {
            var before = await context.MaterialMovements.CountAsync();

            var refused = await Record.ExceptionAsync(() =>
                db.CreateStock(context).ManualMovementAsync(new ManualStockDto
                {
                    ProductId = cardId, WarehouseId = main, Direction = "In", Quantity = 2m, UnitCost = 12_500m
                }, userId: null));

            Assert.NotNull(refused);
            OrdinalText.Has("بعملةٍ لا اسمَ لَها", refused.Message);

            // والعملةُ المجهولةُ رفضٌ باسمِها لا ليرةٌ بالنيابةِ عن صاحبِها.
            var unknown = await Record.ExceptionAsync(() =>
                db.CreateStock(context).ManualMovementAsync(new ManualStockDto
                {
                    ProductId = cardId, WarehouseId = main, Direction = "In", Quantity = 2m,
                    UnitCost = 12_500m, CostCurrency = "syr"
                }, userId: null));
            Assert.NotNull(unknown);
            OrdinalText.Has("عملة غير معروفة", unknown.Message);

            // لا رفَّ تحرَّكُ ولا بطاقةُ ماسَت ولا سطرَ في المتتبِّعِ: الرفضُ قبلَ الرقمِ.
            Assert.DoesNotContain(context.ChangeTracker.Entries<MaterialMovement>(),
                e => e.State == EntityState.Added);
            await context.SaveChangesAsync();
            Assert.Equal(before, await context.MaterialMovements.CountAsync());
            Assert.Equal(10m, (await context.Products.SingleAsync(p => p.Id == cardId)).Quantity);
        }

        // الليرةُ المسمّاةُ تُحفَظُ ليرةً وإن كانتِ البطاقةُ دولاريةً: الشهادةُ للمدفوعِ
        // لا للرفِّ الذي يُسعَّرُ اليومَ.
        await using (var context = db.CreateContext())
        {
            await db.CreateStock(context).ManualMovementAsync(new ManualStockDto
            {
                ProductId = cardId, WarehouseId = main, Direction = "In", Quantity = 2m,
                UnitCost = 12_500m, CostCurrency = "SYP"
            }, userId: null);
            await context.SaveChangesAsync();
        }

        // ومَن تركَ المربَّعَ فارغًا أُخذَ رقمُهُ من البطاقةِ فحملَ عملتَها — لا عملتَها
        // ضمنيةً تُختلَعُ عندَ القراءةِ.
        await using (var context = db.CreateContext())
        {
            await db.CreateStock(context).ManualMovementAsync(new ManualStockDto
            {
                ProductId = cardId, WarehouseId = main, Direction = "Out", Quantity = 1m
            }, userId: null);
            await context.SaveChangesAsync();
        }

        await using (var after = db.CreateContext())
        {
            var paid = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "Manual" && m.Direction == "In").ToListAsync());
            Assert.Equal(12_500m, paid.UnitCost);
            Assert.Equal("SYP", paid.CostCurrency);

            var fromCard = Assert.Single(await after.MaterialMovements
                .Where(m => m.ReferenceType == "Manual" && m.Direction == "Out").ToListAsync());
            Assert.Equal(40m, fromCard.UnitCost);
            Assert.Equal("USD", fromCard.CostCurrency);
        }
    }

    // ==================== القاعدةُ الرمية ====================

    private sealed class DoorPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly SecretProtector _secrets;
        private bool _disposed;

        private DoorPlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            _options = options;
            _secrets = secrets;
        }

        public static async Task<DoorPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_door_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var plate = new DoorPlate(admin.ToString(), name,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options,
                new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(_options, _secrets);

        private BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

        public StockService CreateStock(AppDbContext context) => new(context, CreateBranches(context));

        private MaterialService CreateMaterials(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context), CostWitnessKit.For(context));

        public SaleService CreateSales(AppDbContext context) =>
            new(context, CreateStock(context), CreateBranches(context));

        public async Task<int> MainWarehouseIdAsync()
        {
            await using var context = CreateContext();
            return (await CreateStock(context).GetMainWarehouseAsync()).Id;
        }

        /// <summary>بطاقةٌ بالبطاقةِ نفسِها لا بالشاشةِ: البطاقةُ الدولاريّةُ هي الحالةُ
        /// التي يخلطُ فيها الرقمُ عملتَهُ بعملَةِ بطاقتِهِ.</summary>
        public async Task<int> AddCardAsync(string code, decimal cost, decimal sell, decimal quantity)
        {
            await using var context = CreateContext();
            var card = new Product
            {
                Code = code, Name = code, Unit = "قطعة", CostPrice = cost, SellPrice = sell,
                PriceCurrency = "USD", Quantity = quantity, IsActive = true,
                CostConfidence = cost > 0m ? "Confirmed" : null, CreatedAt = DateTime.Now
            };
            context.Products.Add(card);
            await context.SaveChangesAsync();

            if (quantity > 0m)
            {
                var shelf = await CreateStock(context).GetMainWarehouseAsync();
                context.ProductStocks.Add(new ProductStock
                {
                    ProductId = card.Id, WarehouseId = shelf.Id, Quantity = quantity
                });
                await context.SaveChangesAsync();
            }

            return card.Id;
        }

        public async Task<int> AddWarehouseAsync(string code, string name)
        {
            await using var context = CreateContext();
            return (await CreateStock(context).CreateWarehouseAsync(
                new CreateWarehouseDto { Code = code, Name = name })).Id;
        }

        public async Task<int> AddHandAsync(string username)
        {
            await using var context = CreateContext();
            var user = new User
            {
                Username = username, FullName = username, Role = "Accountant", Status = "Active",
                BranchScope = "All", CreatedAt = DateTime.Now
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            return user.Id;
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL stock-door policy tests.";
        }
    }

    /// <summary>أسماءُ الأبوابِ التي يكتبُها ملفٌّ: الإسنادُ المباشرُ، ووسمُ المرجعِ
    /// الثابتُ، والوسيطُ في «AlignToAsync» — ثلاثةُ مواضعَ يُطلَقُ فيها الاسمُ بلا ذكرِ
    /// اسمِهِ، ومن قرَأَ واحداً منهُا حسَبَ أبوابَ الفواتيرِ ونسيَ الاستيرادَ والتسويةَ.</summary>
    private static IEnumerable<string> WrittenDoors(string source)
    {
        foreach (var pattern in new[]
        {
            @"ReferenceType\s*=\s*""([A-Za-z][A-Za-z0-9_]*)""",
            @"\w*Reference\w*\s*=\s*""([A-Za-z][A-Za-z0-9_]*)""",
            @"AlignToAsync\([^;{]*?""([A-Za-z][A-Za-z0-9_]*)"""
        })
        {
            foreach (var match in Regex.Matches(source, pattern).Cast<Match>())
                yield return match.Groups[1].Value;
        }
    }

    /// <summary>متونُ «new StockPosting {...}» بترميزِ الأقواسِ: المجرَّدُ من كلِّ سطرٍ
    /// يقرَأُ «UnitCost» فيملأُ «CostCurrency» من ثلاثةِ أسطرٍ بعدَهُ ولا يراهُ.</summary>
    private static IEnumerable<string> StockPostingBlocks(string source)
    {
        const string marker = "new StockPosting";
        var at = 0;
        while ((at = source.IndexOf(marker, at, StringComparison.Ordinal)) >= 0)
        {
            var open = source.IndexOf('{', at);
            if (open < 0) yield break;

            var depth = 0;
            var i = open;
            for (; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) break;
            }

            yield return source.Substring(open, i - open + 1);
            at = i;
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "لم يُعثَرْ على جذرِ المستودعِ من مجلَدِ الاختبارِ.");
        return directory.FullName;
    }
}
