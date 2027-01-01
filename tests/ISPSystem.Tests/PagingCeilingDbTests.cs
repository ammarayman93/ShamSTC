using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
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
/// حجمُ الصفحةِ رقمٌ في سلسلةِ الاستعلامِ، لا خانةُ نموذجٍ يردُ منها: «pageSize» يصلُ من
/// عنوانِ الطلبِ إلى «Take» مباشرةً في عشرةِ أبوابَ للقراءةِ. بلا حارسٍ ثلاثةُ أفعالٍ تقعُ
/// فعلاً على مخزنٍ حقيقيٍّ لا نظريّاً: «0» صفحةٌ فارغةٌ تُقرأ أنَّ السجلَ ضاع، و«-5» استثناءٌ
/// من MySQL لأنَّ LIMIT السالبَ مرفوضٌ فيردُ ٥٠٠ على طلبٍ خاطئٍ، و«ألفٌ ومئةُ ألفٍ» جدولٌ
/// كاملٌ إلى الذاكرةِ في مسحةٍ واحدةٍ — والمرءُ لا يريدُ صفحةً بل تصديراً، والتصديرُ بابٌ آخر.
///
/// الاختبارٌ يسألُ أربعةَ أبوابٍ من طبقتينِ لا باباً واحداً: «GetWallet» يرجعُ قائمةً
/// عارياً فلا يُرى فيهِ إلا عددُ الصفوفِ، و«GetAll» في المنتجاتِ يرجعُ
/// «{ total, page, pageSize, data }» فالسقفُ يُرى مأكوداً في الجوابِ كما في القراءةِ — لأنَّ
/// الوهمَ الذي تُصدّقُهُ الشاشةُ نصفُ العطلِ، و«List» في عروضِ الأسعارِ و«Recent» في حركةِ
/// الصناديقِ يدخلانِ من بابٍ حسِبَ صاحبُهُ أنَّ «Math.Min» حارسٌ، وهوَ لا يحرسُ إلا السقفَ:
/// السالبُ يعبرُهُ كما هوَ لأنَّ أصغرَ الرقمينِ هوَ السالبُ نفسُهُ.
///
/// ضابطٌ معكوسٌ معَ كلِّ عطلٍ: رقمٌ سليمٌ (١٠٠ في الأولى، ١٠ في الثانيةِ والثالثةِ، ٧ في
/// الرابعةِ) يمرُّ كما هوَ، والسقفُ المحليُّ في الرابعةِ (١٠٠) لا يتوسّعُ — وإلا كانَ
/// الإصلاحُ تقليمَ شاشةٍ تعملُ لا ردَّ طلبٍ خارجٍ عن العقد.
/// </summary>
public sealed class PagingCeilingDbTests : IAsyncLifetime
{
    /// <summary>أكثرُ من حجمِ الافتراضيِّ (٥٠) وأقلُّ من السقفِ: الفرقُ يُرى بعدِّ الصفوفِ لا بسقفٍ نظريٍّ.</summary>
    private const int WalletRows = 120;

    /// <summary>أكثرُ من حجمِ الافتراضيِّ في المنتجاتِ (٢٠) بصفوفٍ، فيصيرَ التهامُ الجدولِ عدداً.</summary>
    private const int ProductRows = 25;

    /// <summary>عروضُ أسعارٍ أكثرُ من الافتراضيِّ (٢٠): الصفحتانِ تملآنِها، فالفراغُ عطلٌ لا قلّةُ مادةٍ.</summary>
    private const int QuotationRows = 30;

    /// <summary>حركاتُ صندوقٍ تتجاوزُ سقفَ البابِ الرابعِ (١٠٠): التوسّعُ بعدَ الإصلاحِ يظهرُ عدداً.</summary>
    private const int CashFlowRows = 130;

    private string _server;
    private string _databaseName;
    private string _connectionString;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;

    private int _resellerId;
    private int _cashBoxId;

    public async Task InitializeAsync()
    {
        _server = IsolatedMySqlGuard.ServerConnectionString();
        if (_server == null) return;

        _databaseName = $"shamstc_paging_{Guid.NewGuid():N}";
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
        await SeedAsync(ctx);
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

    private async Task SeedAsync(AppDbContext ctx)
    {
        var reseller = new Reseller
        {
            Name = "موزعُ الاختبار",
            CommissionPercent = 5m,
            Balance = WalletRows,
            IsActive = true,
            CreatedAt = DateTime.Now,
        };
        ctx.Resellers.Add(reseller);
        await ctx.SaveChangesAsync();
        _resellerId = reseller.Id;

        var now = DateTime.Now;
        var ledger = new List<WalletTransaction>(WalletRows);
        for (var i = 1; i <= WalletRows; i++)
        {
            ledger.Add(new WalletTransaction
            {
                ResellerId = _resellerId,
                Type = "Commission",
                Direction = "In",
                Amount = 1m,
                BalanceAfter = i,
                ReferenceType = "Manual",
                CreatedAt = now.AddMinutes(i),
            });
        }
        ctx.WalletTransactions.AddRange(ledger);

        for (var i = 1; i <= ProductRows; i++)
        {
            ctx.Products.Add(new Product
            {
                Code = $"PG-{i:D4}",
                Name = $"مادةُ الاختبارِ {i}",
                Unit = "قطعة",
                ModelNumber = $"M-{i:D4}",
                CostPrice = 10m,
                SellPrice = 15m,
                Quantity = 1m,
                IsActive = true,
                CreatedAt = now.AddMinutes(i),
            });
        }

        for (var i = 1; i <= QuotationRows; i++)
        {
            ctx.Quotations.Add(new Quotation
            {
                Number = $"Q-{i:D4}",
                ClientName = $"زبونُ الاختبارِ {i}",
                Date = now.AddDays(-i),
                Total = i * 5m,
                Status = "Draft",
                Currency = "USD",
                CreatedAt = now.AddMinutes(i),
            });
        }

        // صندوقٌ وحدهُ يكفي: بابُ «Recent» لا يسألُ إلا حركاتِ الصناديقِ، والنطاقُ هنا
        // غيرُ مقروءٍ (مستخدمٌ مجهولٌ = كلُّ الصناديقِ مرئيةٌ)، فالحركاتُ كلُّها في المتناولِ.
        var box = new CashBox
        {
            Code = "BX-QA",
            Name = "صندوقُ الاختبارِ",
            Currency = "SYP",
            Balance = CashFlowRows,
            IsActive = true,
            CreatedAt = now,
        };
        ctx.CashBoxes.Add(box);
        await ctx.SaveChangesAsync();
        _cashBoxId = box.Id;

        for (var i = 1; i <= CashFlowRows; i++)
        {
            ctx.CashBoxTransactions.Add(new CashBoxTransaction
            {
                CashBoxId = _cashBoxId,
                Direction = i % 2 == 0 ? "In" : "Out",
                Amount = 1m,
                BaseAmount = 1m,
                Currency = "SYP",
                ReferenceType = "Manual",
                Date = now.AddMinutes(i),
                CreatedAt = now.AddMinutes(i),
            });
        }

        await ctx.SaveChangesAsync();
    }

    private AppDbContext NewContext() => new(_options, _secrets);

    private ResellerService WalletDoor() => new(NewContext());

    private ProductService ProductDoor()
    {
        var ctx = NewContext();
        var http = new HttpContextAccessor();
        var branches = new BranchScopeService(ctx, new MemoryCache(new MemoryCacheOptions()), http);
        var audit = new AuditService(ctx, http, NullLogger<AuditService>.Instance);
        return new ProductService(ctx, new StockService(ctx, branches), new CostProvenanceService(ctx, audit));
    }

    private QuotationService QuotationDoor()
    {
        var ctx = NewContext();
        var http = new HttpContextAccessor();
        var branches = new BranchScopeService(ctx, new MemoryCache(new MemoryCacheOptions()), http);
        var audit = new AuditService(ctx, http, NullLogger<AuditService>.Instance);
        return new QuotationService(ctx, audit, branches);
    }

    private CashFlowController CashFlowDoor()
    {
        var ctx = NewContext();
        var http = new HttpContextAccessor();
        return new CashFlowController(ctx,
            new BranchScopeService(ctx, new MemoryCache(new MemoryCacheOptions()), http));
    }

    /// <summary>عددُ صفوفِ «data» كما خرجتْ من البابِ لا كما طُلبتْ: الجوابُ قائمةٌ داخلَ غلافٍ موحّدٍ.</summary>
    private static int Rows(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ApiResponse<object>>(ok.Value);
        return Assert.IsAssignableFrom<System.Collections.IEnumerable>(body.Data).Cast<object>().Count();
    }

    // ===== البابُ الأولُ: محفظةُ موزّعٍ ترجعُ قائمةً بلا إجابةٍ مكتوبة =====

    /// <summary>
    /// «pageSize=0» لا تعني «لا تُرجعْ شيئاً» في عنوانِ طلبٍ: المتصفّحُ يبعثُها حين لا يملأُ
    /// أحدٌ الخانةَ، والشاشةُ تُصدّقُ الصفحةَ الفارغةَ وتقولُ «لا حركاتٍ». المرجوُّ هوَ ما كتبتُهُ
    /// في التوقيعِ: صفحتي الافتراضيةُ بخمسينَ حركةً.
    /// </summary>
    [MySqlFact]
    public async Task Wallet_ZeroPageSize_AnswersTheDefaultPageNotAnEmptyOne()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, 1, 0);

        Assert.Equal(50, rows.Count);
    }

    /// <summary>
    /// المنفى السالبُ: MySQL يرفضُ «LIMIT -5» فلا صفحةَ ولا رسالةَ، بل استثناءٌ يعبرُ إلى
    /// الوسيطِ فيصيرُ ٥٠٠. الطلبُ الخاطئُ عنوانٌ فاسدٌ، والعنوانُ الفاسدُ يُجابُ لا يُسقَطُ.
    /// </summary>
    [MySqlFact]
    public async Task Wallet_NegativePageSize_AnswersInsteadOfThrowing()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, 1, -5);

        Assert.Equal(50, rows.Count);
    }

    /// <summary>
    /// الطلبُ الأكبرُ من السقفِ لا يُكافَأُ بالدفعةِ كلِّها: مئةٌ وعشرونَ حركةً في يدٍ تطلبُ
    /// ألفينِ تُرجعُ خمسينَ، ويبقى المجموعُ في القاعدةِ لا في الذاكرةِ.
    /// </summary>
    [MySqlFact]
    public async Task Wallet_OversizedPageSize_ReadsAPageNotTheWholeLedger()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, 1, 2000);

        Assert.Equal(50, rows.Count);
        Assert.True(rows.Count < WalletRows,
            $"رجعتِ السجلُّ كلُّهُ ({rows.Count} من {WalletRows}) إلى الذاكرةِ بطلبٍ واحد.");
    }

    /// <summary>رقمٌ سليمٌ تحتَ السقفِ لا يُمَسُّ: الإصلاحُ ردُّ المتطرِّفِ لا تقليمُ العاملِ.</summary>
    [MySqlFact]
    public async Task Wallet_LegalPageSize_PassesThroughUntouched()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, 1, 100);

        Assert.Equal(100, rows.Count);
    }

    /// <summary>«page=0» قفزةٌ سالبةٌ في OFFSET: الاستثناءُ نفسُهُ بوجهٍ ثانٍ، والصفحةُ الأولى هي الجواب.</summary>
    [MySqlFact]
    public async Task Wallet_ZeroPageNumber_AnswersTheFirstPage()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, 0, 10);

        Assert.Equal(10, rows.Count);
        Assert.Equal(WalletRows, rows[0].BalanceAfter);
    }

    /// <summary>
    /// الوجهُ الثالثُ للعطلِ نفسِهِ ولا يراهُ أحدٌ في «page=0»: الضربُ في «(page - 1) * pageSize»
    /// يُحسَبُ في int، و«page=٢٬١٤٧٬٤٨٣٬٦٤٧» بحجمِ مئةٍ يُعطي رقمًا أطولَ من مدى int فيلتفُّ
    /// إلى «-١٠٠». النتيجةُ LIMIT/OFFSET سالبةٌ يرفضُها MySQL، أي ٥٠٠ على طلبٍ لا يريدُ إلا
    /// صفحةً بعيدةً — والحارسُ الموجودُ يحرسُ الأسفلَ («page» السالبَ) ولا يحرسُ الأعلى.
    /// </summary>
    [MySqlFact]
    public async Task Wallet_ExtremePageNumber_AnswersAnEmptyPageInsteadOfThrowing()
    {
        var rows = await WalletDoor().GetWallet(_resellerId, int.MaxValue, 100);

        Assert.Empty(rows);
    }

    // ===== البابُ الثانيُ: قائمةُ المنتجاتِ تُؤكّدُ حجمَها في الجوابِ =====

    private static (int total, int page, int pageSize, int dataCount) Read(object payload)
    {
        var e = JsonSerializer.SerializeToElement(payload);
        return (e.GetProperty("total").GetInt32(),
                e.GetProperty("page").GetInt32(),
                e.GetProperty("pageSize").GetInt32(),
                e.GetProperty("data").GetArrayLength());
    }

    /// <summary>
    /// هنا يُرى الكذبُ مرتينِ: «Take» يبتلعُ البطاقاتِ كلَّها، و«pageSize: 5000» يعودُ في الجوابِ
    /// فتبني عليهِ الشاشةُ عدَّادَ الصفحاتِ وتُثبِتُ أنَّ المادةَ في صفحةٍ واحدة. السقفُ يصحّحُ
    /// الموضعينِ معاً، و«total» يبقى هوَ هوَ — الحارسُ يُقلِّمُ القراءةَ لا عدَّ المجموعِ.
    /// </summary>
    [MySqlFact]
    public async Task Products_OversizedPageSize_EchoesTheDefaultItActuallyRead()
    {
        var read = Read(await ProductDoor().GetAll(null, 1, 5000));

        Assert.Equal(20, read.pageSize);
        Assert.Equal(20, read.dataCount);
        Assert.Equal(ProductRows, read.total);
    }

    /// <summary>«pageSize=0» في الجوابِ يُصدِّقُهُ المتصفّحُ «لا عناصرَ في الصفحةِ» رغمَ وجودِها.</summary>
    [MySqlFact]
    public async Task Products_ZeroPageSize_EchoesTheDefaultItActuallyRead()
    {
        var read = Read(await ProductDoor().GetAll(null, 1, 0));

        Assert.Equal(20, read.pageSize);
        Assert.Equal(20, read.dataCount);
    }

    /// <summary>«page=0» يرجعُ في الجوابِ فتغيبُ الصفحةُ الأولى عن الترقيمِ كلِّهِ.</summary>
    [MySqlFact]
    public async Task Products_ZeroPageNumber_EchoesTheFirstPage()
    {
        var read = Read(await ProductDoor().GetAll(null, 0, 10));

        Assert.Equal(1, read.page);
        Assert.Equal(10, read.dataCount);
    }

    /// <summary>اقترانٌ سليمٌ (ص ٢ وحجمُ ١٠) لا يتغيَّرُ حرفاً — والمرجعُ «total» ثابتٌ.</summary>
    [MySqlFact]
    public async Task Products_LegalPair_PassesThroughUntouched()
    {
        var read = Read(await ProductDoor().GetAll(null, 2, 10));

        Assert.Equal(2, read.page);
        Assert.Equal(10, read.pageSize);
        Assert.Equal(10, read.dataCount);
        Assert.Equal(ProductRows, read.total);
    }

    /// <summary>
    /// ضابطٌ للصفحةِ البعيدةِ السليمةِ: ص ١٠٠٠ بحجمِ ١٠ فوقَ ٢٥ بطاقةً طلبٌ خارجَ السجلِ لا
    /// داخلَهُ، وجوابُهُ صفحةٌ فارغةٌ بـ«total» صادقٍ — لا استثناءٌ ولا صفرٌ في المجموعِ. هذا
    /// هوَ السلوكُ المرجوُّ الذي يجبُ أنْ يبقى بعدَ سدِّ الانفجارِ الحسابيِّ، وإلا كانَ السدُّ
    /// قدْ قتَلَ ترقيماً يعملُ من أجلِ رقمٍ لا يطلبُهُ أحدٌ.
    /// </summary>
    [MySqlFact]
    public async Task Products_PageBeyondTheLedger_IsAnEmptyPageNotAnError()
    {
        var read = Read(await ProductDoor().GetAll(null, 1000, 10));

        Assert.Equal(0, read.dataCount);
        Assert.Equal(ProductRows, read.total);
    }

    /// <summary>«page» الأقصى مع حجمٍ سليمٍ: الالتفافُ نفسُهُ في بابٍ يرجعُ الغلافَ الموحَّدَ.</summary>
    [MySqlFact]
    public async Task Products_ExtremePageNumber_AnswersAnEmptyPageInsteadOfThrowing()
    {
        var read = Read(await ProductDoor().GetAll(null, int.MaxValue, 200));

        Assert.Equal(0, read.dataCount);
        Assert.Equal(ProductRows, read.total);
    }

    // ===== البابُ الثالثُ: «Math.Min» عندَ البابِ يحرسُ السقفَ وحدَهُ =====

    /// <summary>
    /// بابُ عروضِ الأسعارِ ظَنَّ نفسَهُ محروساً: «Controllers/QuotationsController.cs:44» يردُّ
    /// «Math.Min(pageSize, 100)» — وهوَ سقفٌ لا حاجزُ سالبٍ، فـ«-5» تعبرُهُ كما هيَ لأنَّ
    ///Minimumَها هوَ «-5». النتيجةُ على القاعدةِ لا في النظرِ: LIMIT سالبةٌ فاستثناءٌ ف٥٠٠.
    /// </summary>
    [MySqlFact]
    public async Task Quotations_NegativePageSize_AnswersInsteadOfThrowing()
    {
        var read = Read(await QuotationDoor().List(null, null, 1, -5));

        Assert.Equal(20, read.pageSize);
        Assert.Equal(20, read.dataCount);
    }

    /// <summary>«pageSize=0» عندَ عرضِ السعرِ: ثلاثونَ عرضاً في القاعدةِ وصفرةٌ في الجوابِ.</summary>
    [MySqlFact]
    public async Task Quotations_ZeroPageSize_EchoesTheDefaultItActuallyRead()
    {
        var read = Read(await QuotationDoor().List(null, null, 1, 0));

        Assert.Equal(20, read.pageSize);
        Assert.Equal(20, read.dataCount);
        Assert.Equal(QuotationRows, read.total);
    }

    /// <summary>اقترانٌ سليمٌ عندَ البابِ الثالثِ لا يمسُّهُ الحارسُ: ص ٢ بحجمِ ١٠ من ثلاثينَ.</summary>
    [MySqlFact]
    public async Task Quotations_LegalPair_PassesThroughUntouched()
    {
        var read = Read(await QuotationDoor().List(null, null, 2, 10));

        Assert.Equal(2, read.page);
        Assert.Equal(10, read.pageSize);
        Assert.Equal(10, read.dataCount);
        Assert.Equal(QuotationRows, read.total);
    }

    /// <summary>
    /// صيغةٌ ثانيةٌ للعطلِ في بابٍ يظنُّ نفسَهُ محروساً: «Math.Max(1, page) - 1» تحرسُ الأسفلَ
    /// نصّاً وتتركُ الأعلى ينفجرُ — وحينَ يلتفُّ الجداءُ إلى «-٢٠٠» فلا «Math.Max» يمسُّهُ بعدَ
    /// ذلكَ لأنَّهُ صارَ خارجَ الحسابِ لا داخلَهُ. البابُ هنا خدمةٌ لا متحكّماً، فالتنويعُ ليسَ
    /// حبراً على ورقٍ بل ثلاثةُ مواضعَ أخرى في الشجرةِ (عروضُ الأسعارِ والطلباتُ ودفعُ شام كاش).
    /// </summary>
    [MySqlFact]
    public async Task Quotations_ExtremePageNumber_AnswersAnEmptyPageInsteadOfThrowing()
    {
        var read = Read(await QuotationDoor().List(null, null, int.MaxValue, 100));

        Assert.Equal(0, read.dataCount);
        Assert.Equal(QuotationRows, read.total);
    }

    // ===== البابُ الرابعُ: «take» في أكشنِ متحكّمٍ لا في خدمةٍ وسطى =====

    /// <summary>
    /// «Controllers/CashFlowController.cs» يردُّ «Math.Min(take, 100)» ويحسبُ نفسَهُ محروساً:
    /// السقفُ موجودٌ والأسفلُ غائبٌ، فـ«-5» أصغرُ من مئةٍ وتمرُّ إلى LIMIT كما هيَ. والبابُ هنا
    /// أكشنٌ يقرأُ على القاعدةِ مباشرةً لا خدمةٌ وسطى، فطبقتا العقدِ ممثّلتانِ لا مستثناتانِ.
    /// </summary>
    [MySqlFact]
    public async Task CashFlow_NegativeTake_AnswersInsteadOfThrowing()
    {
        Assert.Equal(30, Rows(await CashFlowDoor().Recent(-5)));
    }

    /// <summary>«take=0» لا استثناءَ فيها لكنْ صفحةٌ فارغةٌ تُقرأ أنَّ دفترَ النقدةِ لم يتحرّك.</summary>
    [MySqlFact]
    public async Task CashFlow_ZeroTake_AnswersTheDefaultItActuallyRead()
    {
        Assert.Equal(30, Rows(await CashFlowDoor().Recent(0)));
    }

    /// <summary>رقمٌ سليمٌ (٧) يمرُّ كما هوَ: الحارسُ يردُّ المتطرّفَ إلى الافتراضيِّ ولا يُقلِّمُ العاملَ.</summary>
    [MySqlFact]
    public async Task CashFlow_LegalTake_PassesThroughUntouched()
    {
        Assert.Equal(7, Rows(await CashFlowDoor().Recent(7)));
    }

    /// <summary>
    /// ضابطٌ معكوسٌ ثانٍ: السقفُ المحليُّ (١٠٠) لم يتوسّعْ إلى سقفِ الأداةِ (١٠٠٠). طلبٌ بخمسمئةٍ
    /// يظلُّ يردُّ مئةً، وإلا كانَ الإصلاحُ قد فتحَ باباً كانَ مُغلقاً على جدولِ الحركاتِ.
    /// </summary>
    [MySqlFact]
    public async Task CashFlow_LocalCeiling_IsNotLoosened()
    {
        Assert.Equal(100, Rows(await CashFlowDoor().Recent(500)));
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: السقفُ قياسٌ على LIMIT حقيقيٍّ لا على ذاكرةٍ.";
        }
    }
}
