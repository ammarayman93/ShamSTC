using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;
using ISPSystem.backend.Controllers;

namespace ISPSystem.Tests;

/// <summary>
/// مفتاحُ السلوكِ وممرُّ السعرِ (#12/٦): «إعادةُ تقييمِ رفِّ السلعِ عندَ تغييرِ سعرِ
/// الصرفِ» مفتاحٌ حقيقيٌّ لا زينةٌ في اللوحة. التصميمُ (قرارُ ق١=أ) لا يخزِنُ ليرةً على
/// البطاقةِ إطلاقاً — الليرةُ تُحسبُ عندَ القراءةِ من سعرِ اليومِ، والحركاتُ والفواتيرُ
/// مجمَّدةٌ بسعرِ يومِها. فلا شيءَ يُعادُ تقييمُهُ، والمفتاحُ مُطفَأٌ بالأصلِ.
///
/// البوابةُ شقَّانِ: أنَّ المفتاحَ في الكتالوجِ كما تقرأُهُ اللوحةُ، وأنَّ تسجيلَ سعرٍ
/// لا يلمسُ رفّاً. والشقُّ الثاني يُثبَتُ بأثرِهِ لا بنصِّهِ: بصمةُ جدولِ البطاقاتِ كلها
/// قبلَ السعرِ و بعدَهُ، وليرةُ الشاشةِ تتحرَّكُ وحدها. ولو كانَ المفتاحُ مُفعَّلاً
/// وسُجِّلَ السعرُ بصمتٍ لصدَّقَ المُشغِّلُ أنَّ رفّاً تغيَّرَ ولم يتغيَّرْ شيءٌ — لذا
/// يُرفَضُ التسجيلُ نفسُهُ حتى يُطفَأَ، ويُثبَتُ هنا أنَّ الرفضَ لا يكتبُ سطراً.
/// </summary>
public class RateRepricingSwitchGuardTests
{
    // ==================== حارسُ قائمةِ المفاتيحِ ====================

    /// <summary>المفتاحُ في الكتالوجِ لا في جدولٍ يقرؤُهُ أحدٌ ولا شاشةٌ: نوعُهُ بولِيٌّ،
    /// وأصلُهُ مطفَأٌ، ومجموعَتُهُ لها تبويبٌ، وسطرٌ يسمِّي من يقرؤُهُ فعلاً.</summary>
    [Fact]
    public void TheSwitchIsDeclaredWhereThePanelReadsIt()
    {
        var descriptor = SettingsCatalog.Find(GoodsShelf.RateRepricingSwitchKey);

        Assert.NotNull(descriptor);
        Assert.Equal("goods_auto_update_on_rate_change", GoodsShelf.RateRepricingSwitchKey);
        Assert.Equal(SettingKind.Bool, descriptor!.Kind);
        Assert.Equal("goods", descriptor.Group);
        Assert.Contains(SettingsCatalog.InGroup("goods"), d => d.Key == descriptor.Key);
        Assert.Contains(SettingsCatalog.Groups, g => g.Key == "goods");
        Assert.False(string.IsNullOrWhiteSpace(descriptor.Label), "لا تسميةَ للمفتاحِ في اللوحةِ.");
        Assert.False(string.IsNullOrWhiteSpace(descriptor.Hint), "لا شرحَ لمن يقلبُهُ.");
        Assert.Contains("AccountingController", descriptor.UsedBy, StringComparison.Ordinal);
        Assert.Contains("/api/accounting/exchange-rates", descriptor.UsedBy, StringComparison.Ordinal);

        // مفتاحٌ لا سطرَ يقرأُهُ يُحفَظُ وينامُ — وهو داءُ اللوحةِ القديمةِ بعينِهِ.
        // القراءةُ هنا في موضعٍ واحدٍ: لو شذَّ مسلكٌ ثانٍ عن الحاجزِ صارَ «متى يُرفَضُ
        // السعرُ؟» سؤالاً عن الشيفرةِ لا عن المفتاحِ.
        var reads = File.ReadAllText(RepoFile("Controllers", "AccountingController.cs"))
            .Split(new[] { "RateRepricingSwitchKey" }, StringSplitOptions.None).Length - 1;
        Assert.Equal(1, reads);
    }

    /// <summary>قائمةُ المفاتيحِ كلُّها على نظامٍ واحدٍ: لا اسمٌ مكررٌ ولا مفتاحٌ بلا
    /// مجموعةٍ ولا قيمةٌ افتراضيةٌ لا تُقرَأُ بولِيّاً. ومجموعةٌ لا تُعرَضُ تُذكَرُ هنا
    /// صراحةً — «backup» محرَّرةٌ في تبويبِ النسخِ وحدَهُ (BackupDriveDestinationTests).</summary>
    [Fact]
    public void CatalogKeysAreUniqueAndEveryBoolHasAReadableDefault()
    {
        var hiddenGroups = new[] { "backup" };
        var all = SettingsCatalog.All;

        Assert.True(all.Count > 0);
        Assert.Empty(all.GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1));

        foreach (var descriptor in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Key), "مفتاحٌ بلا اسمٍ لا يُحفَظُ ولا يُقرَأُ.");
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Label), $"{descriptor.Key}: بلا تسميةٍ في اللوحةِ.");
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Group), $"{descriptor.Key}: بلا مجموعةٍ.");
            Assert.False(string.IsNullOrWhiteSpace(descriptor.UsedBy), $"{descriptor.Key}: لا سطرَ يقرأُهُ.");

            if (descriptor.Kind == SettingKind.Bool)
                Assert.True(descriptor.Default is "true" or "false",
                    $"{descriptor.Key}: الافتراضيُّ «{descriptor.Default}» لا يُقرَأُ تشغيلًا ولا تعطيلًا.");

            Assert.True(SettingsCatalog.Groups.Any(g => g.Key == descriptor.Group) ||
                        hiddenGroups.Contains(descriptor.Group, StringComparer.OrdinalIgnoreCase),
                        $"{descriptor.Key}: مجموعةٌ «{descriptor.Group}» لا تبويبَ لها ولا مُستَثناةٌ.");
        }
    }

    /// <summary>الرسالةُ تسمِّي ما قلبَهُ صاحبُها: مَن أشعلَ «إعادةُ تقييمِ رفِّ السلعِ…»
    /// ثم قرأَ رفضَ تسجيلِ السعرِ يجبُ أن يفهمَ أنَّهما السطرُ نفسُهُ، وأن يجدَ التبويبَ
    /// الذي يُطفِئُهُ. ومن كتَبَ رسالةً عامةً («السعرُ مرفوضٌ») تركَ المُشغِّلَ يسألُ السوقَ.</summary>
    [Fact]
    public void TheRefusalNamesTheSwitchTheOperatorJustToggled()
    {
        var descriptor = SettingsCatalog.Find(GoodsShelf.RateRepricingSwitchKey);
        Assert.NotNull(descriptor);

        var group = SettingsCatalog.Groups.Single(g => g.Key == descriptor!.Group);

        Assert.Contains(descriptor.Label, GoodsShelf.RateRepricingRefusal, StringComparison.Ordinal);
        Assert.Contains(group.Label, GoodsShelf.RateRepricingRefusal, StringComparison.Ordinal);
        OrdinalText.Has("مُفعَّلٌ", GoodsShelf.RateRepricingRefusal);

        // والشرحُ في اللوحةِ يقولُ ما سيحدُثُ قبلَ أن يُشعَلَ المفتاحُ، لا بعدَهُ.
        OrdinalText.Has("رُفِضَ", descriptor!.Hint);
    }

    /// <summary>حارسُ البوابةِ الثانيةِ: لا مسارَ كتابةٍ يلمسُ البطاقاتِ عندَ تسجيلِ سعرٍ.
    /// المتحكِّمُ كلُّهُ لا يذكرُ جدولَ السلعِ، والحاجزُ يسبقُ أولَ كتابةٍ في فعلِ السعرِ —
    /// فمَن أشعلَ المفتاحَ لم يُكتَبْ لهُ سطرٌ لاحقاً ثم رُدَّ طلبُهُ.</summary>
    [Fact]
    public void RecordingARateHasNoPathIntoTheShelf()
    {
        var source = StripComments(File.ReadAllText(RepoFile("Controllers", "AccountingController.cs")));

        Assert.DoesNotContain("Products", source, StringComparison.Ordinal);

        var body = Slice(source, "[HttpPost(\"exchange-rates\")]", "[HttpDelete(\"exchange-rates/{id}\")]");
        var guard = body.IndexOf("RateRepricingSwitchKey", StringComparison.Ordinal);
        Assert.True(guard >= 0, "لا حاجزَ للمفتاحِ في فعلِ تسجيلِ السعرِ.");
        Assert.True(body.IndexOf("SaveChangesAsync", StringComparison.Ordinal) > guard,
            "الحاجزُ بعدَ الكتابةِ: رُفِضَ الطلبُ وبقيَ السطرُ في الدفترِ.");
    }

    /// <summary>الكاتبُ الواحدُ للسعرِ: لو برَزَ سطرٌ ثانٍ يضيفُ أسعاراً (مُجَمِّعُ سوقٍ،
    /// بذرةُ قاعدةٍ) تخطّى حاجزَ المفتاحِ وكتبَ سعراً واللوحةُ تظنُّ أنَّ التسجيلَ موقوفٌ.</summary>
    [Fact]
    public void ThePanelRouteIsTheOnlyRateWriter()
    {
        var root = RepositoryRoot();
        var writers = Directory
            .GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(IsProjectSource)
            .Where(file => File.ReadAllText(file).Contains("ExchangeRates.Add", StringComparison.Ordinal))
            .ToList();

        var writer = Assert.Single(writers);
        Assert.Equal("AccountingController.cs", Path.GetFileName(writer));
    }

    // ==================== المسلكُ الحيُّ من اللوحةِ إلى الرفِّ ====================

    /// <summary>سعرُ اليومِ يُبدَّلُ (اثنا عشرَ ألفاً وثمانمئةٌ ← أربعةَ عشرَ ألفاً):
    /// ليرةُ البطاقةِ الدولاريَةِ على الشاشةِ تتحرَّكُ ٦٦٥٬٦٠٠ ← ٧٢٨٬٠٠٠، ودولارُها
    /// وأرقامُ بطاقتِها كلُّها لم تُمَسَّ بصمةً، والبطاقةُ الليرِيَّةُ لا تتحرَّكُ لأنَّ
    /// رقمَها ليرةٌ أصلاً. هذا هو قرارُ ق١=أ معمَّلًا: الليرةُ قراءةٌ لا عمودٌ.</summary>
    [MySqlFact]
    public async Task RecordingARateMovesEveryLiraAndNoCard()
    {
        await using var db = await RatePlate.CreateAsync();
        var router = await db.SeedCardAsync("ART-USD-RATE", "راوترٌ بالدولارِ", 40m, 52m, "USD");
        var lamp = await db.SeedCardAsync("ART-LIRA-RATE", "مصباحٌ بالليرةِ", 100_000m, 130_000m, null);
        await db.SeedRateAsync(DateTime.Today, MarketRate);

        var shelf = await db.CardAsync(router);
        Assert.Equal(665_600m, shelf.SellPriceSyp);      // ٥٢ × ١٢٬٨٠٠
        Assert.Equal(512_000m, shelf.CostPriceSyp);      // ٤٠ × ١٢٬٨٠٠
        var fingerprint = await db.CardsFingerprintAsync();

        var result = await db.PostRateAsync(new PostExchangeRateRequest
            { Currency = "USD", Rate = LaterRate, Source = "Manual" });

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(fingerprint, await db.CardsFingerprintAsync());

        var moved = await db.CardAsync(router);
        Assert.Equal(52m, moved.SellPrice);
        Assert.Equal(40m, moved.CostPrice);
        Assert.Equal(728_000m, moved.SellPriceSyp);      // ٥٢ × ١٤٬٠٠٠ — تحرَّكَتِ الليرةُ وحدَها
        Assert.Equal(130_000m, (await db.CardAsync(lamp)).SellPriceSyp);

        // إعادةُ التسجيلِ في اليومِ نفسِهِ تعديلٌ لا صفٌّ ثانٍ، وإلا كانَ «سعرُ اليومِ»
        // سؤالاً عن آخرِ مَن كتبَ لا عن اليومِ.
        Assert.Equal(1, await db.CountAsync(RateOfDaySql()));
        Assert.Equal(LaterRate, await db.ShelfRateAsync());
    }

    /// <summary>المفتاحُ مُشعَلٌ: تسجيلُ السعرِ يُرفَضُ برسالةٍ تسمِّيهِ، ولا سطرَ في
    /// الدفترِ ولا رفَّ يتحرَّكُ — والليرةُ المحسوبةُ تبقى على سعرِ اليومِ القديمِ لأنَّ
    /// السوقَ لم يُبدَّلْ. ثم يُطفَأُ من اللوحةِ فيمُرُّ التسجيلُ: المفتاحُ بابٌ لا عطلٌ.</summary>
    [MySqlFact]
    public async Task AnEnabledSwitchRefusesTheRateAndWritesNothing()
    {
        await using var db = await RatePlate.CreateAsync();
        var router = await db.SeedCardAsync("ART-USD-RATE", "راوترٌ بالدولارِ", 40m, 52m, "USD");
        await db.SeedRateAsync(DateTime.Today, MarketRate);

        var fingerprint = await db.CardsFingerprintAsync();

        Assert.IsType<OkObjectResult>(await db.ToggleSwitchAsync(true));

        var refusal = Assert.IsType<BadRequestObjectResult>(await db.PostRateAsync(
            new PostExchangeRateRequest { Currency = "USD", Rate = LaterRate, Source = "Manual" }));
        var body = Assert.IsType<ApiResponse<string>>(refusal.Value);
        Assert.False(body.Success);
        Assert.Equal(GoodsShelf.RateRepricingRefusal, body.Message);

        Assert.Equal(fingerprint, await db.CardsFingerprintAsync());
        Assert.Equal(MarketRate, await db.ShelfRateAsync());
        Assert.Equal(1, await db.CountAsync(RateOfDaySql()));
        Assert.Equal(665_600m, (await db.CardAsync(router)).SellPriceSyp);

        Assert.IsType<OkObjectResult>(await db.ToggleSwitchAsync(false));

        Assert.IsType<OkObjectResult>(await db.PostRateAsync(
            new PostExchangeRateRequest { Currency = "USD", Rate = LaterRate, Source = "Manual" }));
        Assert.Equal(LaterRate, await db.ShelfRateAsync());
        Assert.Equal(fingerprint, await db.CardsFingerprintAsync());
    }

    /// <summary>حذفُ السعرِ مسارُ كتابةٍ ثانٍ على الجدولِ نفسِهِ: البطاقاتُ لا تُمَسُّ،
    /// وما رحَّلَتَّهُ الحركاتُ بسعرِها يبقى. وبلا سعرٍ اليومَ تخرجُ ليرةُ البطاقةِ
    /// الدولاريَةِ null — «لا رقمَ بعدَ» لا صفرٌ يُقرأُ ثمنَ راوترٍ.</summary>
    [MySqlFact]
    public async Task DeletingARateLeavesEveryCardAlone()
    {
        await using var db = await RatePlate.CreateAsync();
        var router = await db.SeedCardAsync("ART-USD-RATE", "راوترٌ بالدولارِ", 40m, 52m, "USD");
        await db.SeedRateAsync(DateTime.Today, MarketRate);

        Assert.IsType<OkObjectResult>(await db.PostRateAsync(
            new PostExchangeRateRequest { Currency = "USD", Rate = LaterRate, Source = "Manual" }));

        var fingerprint = await db.CardsFingerprintAsync();
        var rateId = await db.RateIdAsync();

        Assert.IsType<OkObjectResult>(await db.DeleteRateAsync(rateId));

        Assert.Equal(fingerprint, await db.CardsFingerprintAsync());
        Assert.Equal(0m, await db.ShelfRateAsync());
        Assert.Null((await db.CardAsync(router)).SellPriceSyp);
        Assert.Equal(52m, (await db.CardAsync(router)).SellPrice);
    }

    // ==================== أدواتُ الملفِ ====================

    private const decimal MarketRate = 12_800m;
    private const decimal LaterRate = 14_000m;

    /// <summary>عدٌّ لسطرِ اليومِ وحدَهُ بالعملةِ المدروسةِ: سطرُ الأمسِ إن وُجِدَ
    /// شاهدٌ على التاريخِ لا على تكرارِ اليومِ.</summary>
    private static string RateOfDaySql()
    {
        var day = DateTime.Now.Date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var next = DateTime.Now.Date.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return $"SELECT COUNT(*) FROM ExchangeRates WHERE Currency = 'USD' " +
               $"AND EffectiveDate >= '{day}' AND EffectiveDate < '{next}'";
    }

    private static bool IsProjectSource(string file)
    {
        var path = file.Replace('\\', '/');
        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var cut in new[] { "/obj/", "/bin/", "/TestResults/", "/frontend/", "/tools/" })
            if (path.Contains(cut, StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Contains("/tests/", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>مقطعُ فعلٍ بين وسطينِ: الجسدُ لا الملفُ، لأنَّ «لا كتابةَ قبلَ الحاجزِ»
    /// خصلةُ هذا الفعلِ لا خصلةُ المتحكِّمِ كلِّهِ.</summary>
    private static string Slice(string source, string from, string until)
    {
        var start = source.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"مقطعٌ مفقودٌ: {from}");
        var end = source.IndexOf(until, start, StringComparison.Ordinal);
        Assert.True(end > start, $"نهايةُ المقطعِ مفقودةٌ: {until}");
        return source.Substring(start, end - start);
    }

    /// <summary>تعليقانِ لا تمريرٌ واحدٌ: «//» سطرٌ و«/* */» كتلةٌ، ومن مزَجَهُما في
    /// نمطٍ واحدٍ بـSingleline أكلَ أولُ «//» بقيَّةَ الملفِ فتُفقَدُ الوسومُ وتُقرأُ
    /// البوابةُ خاليةً وتُغلَبُ على باطلةٍ.</summary>
    private static string StripComments(string source) => System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(source, @"(?<![\w/])/\*.*?\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline),
        @"^\s*//.*$", string.Empty, System.Text.RegularExpressions.RegexOptions.Multiline);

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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL rate-switch tests.";
        }
    }

    /// <summary>صحنٌ فيه بطاقتانِ وسعرُ يومٍ ولوحةُ إعداداتٍ: السعرُ يُسجَّلُ من
    /// متحكِّمِ اللوحةِ نفسِهِ، والمفتاحُ يُقلَبُ من متحكِّمِ الإعداداتِ نفسِهِ — فلا
    /// إثباتَ على دالةٍ وسَطٍ نقرؤها نحنُ ويتركُها المستخدمُ خلفَهُ.</summary>
    private sealed class RatePlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private readonly ServiceProvider _root;
        private bool _disposed;

        private RatePlate(string adminConnectionString, string databaseName,
            DbContextOptions<AppDbContext> options, SecretProtector secrets, ServiceProvider root)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            Options = options;
            Secrets = secrets;
            _root = root;
        }

        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }

        public static async Task<RatePlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" };
            var name = $"shamstc_rate6_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin.ToString()))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(server) { Database = name }.ToString();
            var version = ServerVersion.AutoDetect(connectionString);
            var root = new ServiceCollection()
                .AddLogging(builder => builder.SetMinimumLevel(LogLevel.None))
                .AddMemoryCache()
                .AddSingleton<IHttpContextAccessor, HttpContextAccessor>()
                .AddSingleton<SecretProtector>(new SecretProtector(
                    new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance))
                .AddDbContext<AppDbContext>(options => options.UseMySql(connectionString, version))
                .AddSingleton<SystemSettingService>()
                .BuildServiceProvider();

            var plate = new RatePlate(admin.ToString(), name,
                new DbContextOptionsBuilder<AppDbContext>().UseMySql(connectionString, version).Options,
                root.GetRequiredService<SecretProtector>(), root);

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

        public AppDbContext CreateContext() => new(Options, Secrets);

        private BranchScopeService CreateBranches(AppDbContext context) =>
            new(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());

        private MaterialService CreateMaterials(AppDbContext context) =>
            new(context, new StockService(context, CreateBranches(context)), CreateBranches(context),
                CostWitnessKit.For(context));

        private AccountingController CreateAccounting(AppDbContext context)
        {
            var controller = new AccountingController(new AccountingService(context), context,
                new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
                _root.GetRequiredService<SystemSettingService>())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            return controller;
        }

        private SystemSettingsController CreateSettings(AppDbContext context) => new(context,
            _root.GetRequiredService<SystemSettingService>(),
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            null!, null!);

        public async Task<IActionResult> PostRateAsync(PostExchangeRateRequest request)
        {
            await using var context = CreateContext();
            return await CreateAccounting(context).PostExchangeRate(request);
        }

        public async Task<IActionResult> DeleteRateAsync(int id)
        {
            await using var context = CreateContext();
            return await CreateAccounting(context).DeleteExchangeRate(id);
        }

        /// <summary>قلبُ المفتاحِ كما تفعلُهُ اللوحةُ: حفظٌ دفعةً واحدةً، والحفظُ يُبطلُ
        /// نسخةَ القراءةِ — فلو تُرِكَت لقرأَ الاختبارُ سعراً قديمًا وصدَّقَ أحدُنا أنَّ
        /// المفتاحَ لا يعملُ.</summary>
        public async Task<IActionResult> ToggleSwitchAsync(bool on)
        {
            await using var context = CreateContext();
            return await CreateSettings(context).UpdateBulk(new BulkSettingsDto
            {
                Values = new Dictionary<string, string> { [GoodsShelf.RateRepricingSwitchKey] = on ? "true" : "false" }
            });
        }

        /// <summary>البطاقةُ كما تخرجُ من خدمةِ الموادِ: رقمُها المخزونُ وليرتُها
        /// المحسوبةُ عندَ القراءةِ — وهي الشاشةُ نفسُها، لا حسابٌ نعيدُ نظمَهُ هنا.</summary>
        public async Task<MaterialDto> CardAsync(int productId)
        {
            await using var context = CreateContext();
            return (await CreateMaterials(context).GetById(productId))!;
        }

        public async Task<decimal> ShelfRateAsync()
        {
            await using var context = CreateContext();
            return await GoodsShelf.RateAsync(context);
        }

        /// <summary>بصمةُ جدولِ البطاقاتِ كلِّهِ عموداً عموداً: «لم يُمَسَّ الرفُّ» دعوىً
        /// على كلِّ رقمٍ لا على رقمينِ اخترناهما، فعمودٌ يُضافُ غداً يدخلُ البصمةَ وحدهُ.</summary>
        public async Task<string> CardsFingerprintAsync()
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand("SELECT * FROM Products ORDER BY Id", connection);
            await using var reader = await command.ExecuteReaderAsync();

            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                var cells = new string[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    cells[i] = reader.IsDBNull(i)
                        ? "NULL"
                        : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
                }

                rows.Add(string.Join("|", cells));
            }

            return string.Join(";", rows);
        }

        public async Task<int> SeedCardAsync(string code, string name, decimal cost, decimal sell, string priceCurrency)
        {
            await using var context = CreateContext();
            var card = new Product
            {
                Code = code, Name = name, Unit = "قطعة",
                CostPrice = cost, SellPrice = sell,
                PriceCurrency = priceCurrency, Quantity = 0,
                IsActive = true, CreatedAt = DateTime.Now
            };
            context.Products.Add(card);
            await context.SaveChangesAsync();
            return card.Id;
        }

        public async Task SeedRateAsync(DateTime day, decimal rate)
        {
            await using var context = CreateContext();
            context.ExchangeRates.Add(new ExchangeRate
            {
                Currency = "USD", Rate = rate, EffectiveDate = day.Date.AddHours(12),
                Source = "Manual", CreatedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
        }

        /// <summary>سطرُ السعرِ الأحدثُ: الصحنُ يسجِّلُ سعراً واحداً، والسؤالُ هنا «أيُّ
        /// صفٍّ يمحُوهُ الحذفُ؟» لا «كم صفّاً؟» — فالعددُ يُثبَتُ بالعدِّ في الاختبارِ.</summary>
        public async Task<int> RateIdAsync() => (int)await ScalarLongAsync(
            "SELECT Id FROM ExchangeRates WHERE Currency = 'USD' ORDER BY EffectiveDate DESC LIMIT 1");

        public async Task<long> CountAsync(string sql) => await ScalarLongAsync(sql);

        private async Task<long> ScalarLongAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        }

        private async Task<MySqlConnection> OpenAsync()
        {
            var connection = new MySqlConnection(new MySqlConnectionStringBuilder(_adminConnectionString)
            {
                Database = _databaseName
            }.ToString());
            await connection.OpenAsync();
            return connection;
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
            _root.Dispose();
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }
    }
}
