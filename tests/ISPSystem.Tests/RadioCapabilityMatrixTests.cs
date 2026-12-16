using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ مصفوفةِ القدرات: المشاهدةُ تُثبتُ الوجودَ ولا تُثبتُ العَدَم، والقرارُ المكتوبُ وحدهُ
/// يقولُ «لا». لا قدرةً تُعرضُ مدعومةً بلا شاهد، ولا نسخةً تُرفَعُ لأن الشاشةَ وجدتْها أقدم.
///
/// النصفُ الأولُ من الملفِ قرارٌ حسابيٌّ خالصٌ: أيُّ سطرٍ يصفُ هذه التركيبة، وهل «٨٫٧٫١٤»
/// أكبرُ من «٨٫٧٫٩» فعلاً لا كتابةً، وما الذي يقرؤه محللُ الخريطةِ حين يكون نصفُها كلاماً.
/// النصفُ الثاني على قاعدةٍ رميٍّ لأنَّ الكتابةَ نفسها هي المُختبَرة: سطرٌ واحدٌ لكلِّ تركيبة،
/// ومصدرٌ لا يُقلَب، واسمُ مَن قرّر.
/// </summary>
public sealed class RadioCapabilityMatrixTests
{
    private const int User = 777;

    // =========================================================
    // المطابقةُ والمقارنةُ خالصتان
    // =========================================================

    [Fact]
    public void TheExactCombinationWinsThenTheModelThenTheVendor()
    {
        var vendor = Row("Ubiquiti", "*", "*", "{\"read\":\"yes\"}");
        var model = Row("Ubiquiti", "PowerBeam", "*", "{\"signal\":\"yes\"}");
        var exact = Row("Ubiquiti", "PowerBeam", "v8.7.14", "{\"noise\":\"yes\"}");
        var rows = new List<RadioFirmwareCapability> { vendor, model, exact };

        Assert.Same(exact, FirmwareCapabilityService.Pick(rows, "Ubiquiti", "PowerBeam", "v8.7.14"));
        Assert.Same(model, FirmwareCapabilityService.Pick(rows, "Ubiquiti", "PowerBeam", "v9.0"));
        Assert.Same(vendor, FirmwareCapabilityService.Pick(rows, "Ubiquiti", "Rocket", "v8.7.14"));
        Assert.Same(vendor, FirmwareCapabilityService.Pick(rows, " ubiquiti ", null, "  "));
        Assert.Null(FirmwareCapabilityService.Pick(rows, "MikroTik", "PowerBeam", "v8.7.14"));
        Assert.Null(FirmwareCapabilityService.Pick(null, "Ubiquiti", "PowerBeam", "v8.7.14"));
        Assert.Null(FirmwareCapabilityService.Pick(new List<RadioFirmwareCapability>(), "Ubiquiti", null, null));
    }

    [Fact]
    public void TheReferenceIsTheRecommendedBuildAndOnlyThenTheBaseline()
    {
        Assert.Null(FirmwareCapabilityService.Reference(null));
        Assert.Equal("v8.7.14", FirmwareCapabilityService.Reference(
            Row("Ubiquiti", "PowerBeam", "v8.7.14", null, recommended: true, baseline: "v8.7.9")));
        Assert.Equal("v8.7.9", FirmwareCapabilityService.Reference(
            Row("Ubiquiti", "PowerBeam", "v8.7.14", null, recommended: false, baseline: "v8.7.9")));
        // موصىً بها بلا نسخةٍ مكتوبةٍ لا تُعطي مرجعاً، والمرجعُ الفارغُ سؤالٌ مفتوحٌ لا رقم.
        Assert.Null(FirmwareCapabilityService.Reference(Row("Ubiquiti", "PowerBeam", null, null, recommended: true)));
        Assert.Null(FirmwareCapabilityService.Reference(Row("Ubiquiti", "PowerBeam", "v1", null)));
    }

    [Fact]
    public void TheFeatureMapReadsYesAndNoAndNothingElse()
    {
        Assert.Empty(FirmwareCapabilityService.ParseFeatures(null));
        Assert.Empty(FirmwareCapabilityService.ParseFeatures("   "));
        Assert.Empty(FirmwareCapabilityService.ParseFeatures("ليس خريطة"));
        Assert.Empty(FirmwareCapabilityService.ParseFeatures("[1,2,3]"));
        Assert.Empty(FirmwareCapabilityService.ParseFeatures("\"نصٌّ لا أكثر\""));

        var map = FirmwareCapabilityService.ParseFeatures(
            "{\"SIGNAL\":\" YES \",\"noise\":\"no\",\"cpu\":true,\"memory\":false,\"snr\":\"maybe\",\"uptime\":null,\"txpower\":{\"a\":1}}");

        Assert.Equal("yes", map["signal"]);
        Assert.Equal("no", map["noise"]);
        Assert.Equal("yes", map["cpu"]);
        Assert.Equal("no", map["memory"]);
        // قيمةٌ ثالثةٌ ليست جواباً: تُترَكُ مجهولةً ولا تُقلَبُ مدعومةً بحرفٍ زائدٍ في الملف.
        Assert.False(map.ContainsKey("snr"));
        Assert.False(map.ContainsKey("uptime"));
        Assert.False(map.ContainsKey("txpower"));
    }

    [Fact]
    public void BuildsCompareAsNumbersNotAsSpelling()
    {
        Assert.Equal(1, FirmwareCapabilityService.CompareVersions("8.7.14", "8.7.9"));
        Assert.Equal(-1, FirmwareCapabilityService.CompareVersions("8.7.9", "8.7.14"));
        Assert.Equal(0, FirmwareCapabilityService.CompareVersions("v8.7.9", "8.7.9"));
        Assert.Equal(0, FirmwareCapabilityService.CompareVersions("8.7", "8.7.0"));
        Assert.Equal(1, FirmwareCapabilityService.CompareVersions("8.7.1", "8.7"));
        Assert.Equal(-1, FirmwareCapabilityService.CompareVersions("10.2", "10.10"));
        Assert.Equal(1, FirmwareCapabilityService.CompareVersions("9", "8.9.9"));
        Assert.Null(FirmwareCapabilityService.CompareVersions(null, "8.7.9"));
        Assert.Null(FirmwareCapabilityService.CompareVersions("بلا رقم", "8.7.9"));
        Assert.Null(FirmwareCapabilityService.CompareVersions("", ""));
    }

    [Fact]
    public void FiveStatesAreFiveStatesAndTheUnreadIsNotTheUpdated()
    {
        Assert.Equal("Unreported", FirmwareCapabilityService.Classify(null, "v8.7.14"));
        Assert.Equal("Unreported", FirmwareCapabilityService.Classify("   ", "v8.7.14"));
        Assert.Equal("Unknown", FirmwareCapabilityService.Classify("v8.7.9", null));
        Assert.Equal("Current", FirmwareCapabilityService.Classify("v8.7.14", "8.7.14"));
        Assert.Equal("Behind", FirmwareCapabilityService.Classify("8.7.9", "8.7.14"));
        Assert.Equal("Ahead", FirmwareCapabilityService.Classify("9.0", "8.7.14"));
        // رقمٌ لا يُقارَنُ يبقى مجهولاً ولا يُعلَنُ محدَّثاً.
        Assert.Equal("Unknown", FirmwareCapabilityService.Classify("نسخةٌ تجريبية", "8.7.14"));
    }

    [Fact]
    public void AColumnWithANumberIsTheOnlyThingThatProvesAnAnswer()
    {
        var empty = FirmwareCapabilityService.Answered(null);
        Assert.Empty(empty);

        var silent = FirmwareCapabilityService.Answered(new RadioMetricSample { Outcome = "Failed" });
        Assert.True(silent["read"]);
        Assert.False(silent["signal"]);
        Assert.False(silent["clients"]);

        var loud = FirmwareCapabilityService.Answered(new RadioMetricSample
        {
            Outcome = "Read",
            SignalDbm = -61,
            NoiseDbm = -97,
            SnrDb = 36,
            CpuLoadPercent = 12,
            MemoryUsedPercent = 44,
            UptimeSeconds = 86400,
            TrafficInBytes = 0,
            ConnectedClients = 0,
            TxPowerDbm = 21,
            FrequencyMHz = 5745
        });

        Assert.All(FirmwareCapabilityService.Features, feature => Assert.True(loud[feature]));
        // صفرُ الحركةِ و صفرُ العلَبِ جوابانِ لا صمت: العمودُ مُلِئَ، والقدرةُ عليه ثابتة.
        Assert.True(loud["traffic"]);
        Assert.True(loud["clients"]);
    }

    [Fact]
    public void TheQuestionIsLimitedToWhatTheCollectorCanAsk()
    {
        Assert.Equal(FirmwareCapabilityService.Features.Distinct().Count(), FirmwareCapabilityService.Features.Length);
        Assert.Contains("signal", FirmwareCapabilityService.Features);
        Assert.Contains("read", FirmwareCapabilityService.Features);
        Assert.DoesNotContain("firmware", FirmwareCapabilityService.Features);
        Assert.DoesNotContain("gps", FirmwareCapabilityService.Features);
    }

    // =========================================================
    // رفضٌ بلا مخزن: الطلبُ الفاسدُ لا يصلُ إلى الجدول
    // =========================================================

    [Fact]
    public async Task AnImpossibleCapabilityRowIsRefusedBeforeAnyWrite()
    {
        var svc = Matrix(null!);

        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpsertAsync(null, User, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpsertAsync(
            new RadioFirmwareCapabilityInput { Vendor = "  " }, User, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpsertAsync(
            new RadioFirmwareCapabilityInput { Vendor = new string('ع', 25) }, User, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.UpsertAsync(
            new RadioFirmwareCapabilityInput
            {
                Vendor = "Ubiquiti",
                Model = new string('م', 97),
                FirmwareVersion = "v1"
            }, User, CancellationToken.None));

        // المشاهدةُ بلا بطاقةٍ أو بلا جوابٍ لا تكتبُ شيئاً ولا تحتاجُ إلى قاعدة.
        Assert.False(await svc.ObserveAsync(null, new Dictionary<string, bool> { ["read"] = true }, CancellationToken.None));
        Assert.False(await svc.ObserveAsync(new RadioDevice { Name = "بطاقة", Vendor = "Ubiquiti", Firmware = "v1" },
            new Dictionary<string, bool>(), CancellationToken.None));
        Assert.False(await svc.ObserveAsync(new RadioDevice { Name = "بطاقةٌ بلا مشغّل", Firmware = "v1" },
            new Dictionary<string, bool> { ["read"] = true }, CancellationToken.None));
        Assert.False(await svc.ObserveAsync(new RadioDevice { Name = "بطاقةٌ بلا نسخة", Vendor = "Ubiquiti" },
            new Dictionary<string, bool> { ["read"] = true }, CancellationToken.None));
    }

    // =========================================================
    // الكتابةُ على مخزنٍ رمي
    // =========================================================

    [MySqlFact]
    public async Task WatchingACardProvesPresenceAndNeverProvesAbsence()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Matrix(ctx);

        var card = new RadioDevice { Name = "بطاقةُ المشاهدة", Vendor = "Ubiquiti", Model = "PowerBeam", Firmware = "v8.7.13" };
        ctx.RadioDevices.Add(card);
        await ctx.SaveChangesAsync();

        var answers = new Dictionary<string, bool>
        {
            ["read"] = true,
            ["signal"] = true,
            ["noise"] = false,
            ["gps"] = true,
            [""] = true,
            ["SIGNAL"] = true
        };

        Assert.True(await svc.ObserveAsync(card, answers, CancellationToken.None));

        var row = Assert.Single(await ctx.RadioFirmwareCapabilities.ToListAsync());
        Assert.Equal("Observed", row.Source);
        Assert.Equal("Ubiquiti", row.Vendor);
        Assert.Equal("PowerBeam", row.Model);
        Assert.Equal("v8.7.13", row.FirmwareVersion);
        Assert.Null(row.VerifiedByUserId);
        Says("بطاقةُ المشاهدة", row.Evidence);

        var map = FirmwareCapabilityService.ParseFeatures(row.Features);
        Assert.Equal("yes", map["read"]);
        Assert.Equal("yes", map["signal"]);
        // السكوتُ في عيّنةٍ ليس دليلاً: لم تُسأَل، أو سُئِلت ولم تُجِب — والفرقُ قرارُ مشغّل.
        Assert.False(map.ContainsKey("noise"));
        Assert.False(map.ContainsKey("gps"));
        Assert.Equal(2, map.Count);

        // الإجابةُ نفسُها مرةً ثانيةً لا تُحدِّثُ سطراً ولا تُنتِجُ شاهداً ثانياً.
        Assert.False(await svc.ObserveAsync(card, answers, CancellationToken.None));
        Assert.Single(await ctx.RadioFirmwareCapabilities.ToListAsync());

        Assert.True(await svc.ObserveAsync(card, new Dictionary<string, bool> { ["clients"] = true }, CancellationToken.None));
        Assert.Equal(3, FirmwareCapabilityService.ParseFeatures(row.Features).Count);
    }

    [MySqlFact]
    public async Task ABlankModelIsStoredAsAWildCardAndTheWrittenWordOverridesIt()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Matrix(ctx);

        var card = new RadioDevice { Name = "بطاقةٌ بلا طراز", Vendor = "MikroTik", Model = "  ", Firmware = "7.24" };
        ctx.RadioDevices.Add(card);
        await ctx.SaveChangesAsync();

        Assert.True(await svc.ObserveAsync(card, new Dictionary<string, bool> { ["read"] = true }, CancellationToken.None));
        var row = Assert.Single(await ctx.RadioFirmwareCapabilities.ToListAsync());
        Assert.Equal("*", row.Model);

        // المشاهدةُ لا تمسحُ قراراً مكتوباً ولا تتجاهلُ النسخةَ التي كُتِبَت لها.
        var written = await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "MikroTik", Model = null, FirmwareVersion = "7.24",
            Features = new Dictionary<string, string> { ["txpower"] = "no" }
        }, User, CancellationToken.None);

        Assert.Equal(row.Id, written.Id);
        Assert.Equal("Manual", written.Source);
        Assert.Equal(User, written.VerifiedByUserId);
        Assert.NotNull(written.VerifiedAt);
        Assert.Equal("no", FirmwareCapabilityService.ParseFeatures(written.Features)["txpower"]);
        Assert.Equal("yes", FirmwareCapabilityService.ParseFeatures(written.Features)["read"]);
    }

    [MySqlFact]
    public async Task TheMatrixAnswersForOneCombinationAndStaysSilentForAnother()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Matrix(ctx);

        await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "Ubiquiti", Model = "PowerBeam", FirmwareVersion = "v8.7.14",
            Features = new Dictionary<string, string> { ["read"] = "yes", ["signal"] = "yes", ["noise"] = "no" },
            Evidence = "وثيقةُ المصنعِ صفحةٌ ١٢", Recommended = true
        }, User, CancellationToken.None);

        // سطرُ الطرازِ بكلِّ نسخه: مرجعٌ مكتوبٌ بلا نسخةٍ موصىً بها، وقدرةٌ لا يملكُ سطرُ المشغّلِ عنها حكماً.
        await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "Ubiquiti", Model = "PowerBeam",
            Features = new Dictionary<string, string> { ["snr"] = "yes", ["noise"] = "yes" },
            BaselineVersion = "v8.7.11"
        }, User, CancellationToken.None);

        await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "Ubiquiti",
            Features = new Dictionary<string, string> { ["cpu"] = "yes" }
        }, User, CancellationToken.None);

        var exact = await svc.MatchAsync("Ubiquiti", "PowerBeam", "v8.7.14", CancellationToken.None);
        Assert.True(exact.Matched);
        Assert.Equal("firmware", exact.MatchLevel);
        Assert.Equal("Manual", exact.Source);
        Assert.Equal("وثيقةُ المصنعِ صفحةٌ ١٢", exact.Evidence);
        Assert.Equal("v8.7.14", exact.Reference);
        Assert.True(exact.Recommended);
        Assert.Equal("yes", exact.Capabilities["signal"]);
        Assert.Equal("no", exact.Capabilities["noise"]);
        Assert.DoesNotContain("signal", exact.Unproven);
        Assert.Contains("noise", exact.Unproven);
        // المجهولُ مجهولٌ: لم تملأْهُ يدٌ ولا علبة، فلا يُعرَضُ مدعوماً ولا منفيّاً.
        Assert.Null(exact.Capabilities["cpu"]);
        Assert.Contains("cpu", exact.Unproven);
        Assert.Equal(FirmwareCapabilityService.Features.Length - 2, exact.Unproven.Count);

        // الأدقُّ هو الحكَم: نسخةُ الطرازِ تُجابُ من سطرِها، لا من سطرٍ عامٍّ أوسعَ وأخفّ.
        Assert.Equal(2, exact.Capabilities.Count(x => x.Value == "yes"));

        // طبقةٌ أقلَّ دقّةً تجيبُ بما ثبَتَ عليها وحدَها، ومرجعُها المرجعُ المكتوبُ لا الموصى به.
        var sameModel = await svc.MatchAsync("Ubiquiti", "PowerBeam", "v9.1", CancellationToken.None);
        Assert.True(sameModel.Matched);
        Assert.Equal("model", sameModel.MatchLevel);
        Assert.False(sameModel.Recommended);
        Assert.Equal("v8.7.11", sameModel.BaselineVersion);
        Assert.Equal("v8.7.11", sameModel.Reference);
        Assert.Equal("yes", sameModel.Capabilities["snr"]);
        Assert.Equal("yes", sameModel.Capabilities["noise"]);
        Assert.Null(sameModel.Capabilities["cpu"]);
        Assert.Equal(FirmwareCapabilityService.Features.Length - 2, sameModel.Unproven.Count);

        // طبقةُ المشغّلِ كلِّه: ما لم يُثبَت عليه يبقى مجهولاً ولو ثبتَ على طرازٍ منه.
        var sameVendor = await svc.MatchAsync("Ubiquiti", "Rocket", "v1", CancellationToken.None);
        Assert.True(sameVendor.Matched);
        Assert.Equal("vendor", sameVendor.MatchLevel);
        Assert.Equal("yes", sameVendor.Capabilities["cpu"]);
        Assert.Null(sameVendor.Capabilities["signal"]);
        Assert.Null(sameVendor.Reference);
        Assert.Equal(FirmwareCapabilityService.Features.Length - 1, sameVendor.Unproven.Count);

        // تركيبةٌ لا سطرَ لها البتّة: صمتٌ كاملٌ لا قدراتٌ مفتوحة.
        var stranger = await svc.MatchAsync("MikroTik", "LHG", "7.24", CancellationToken.None);
        Assert.False(stranger.Matched);
        Assert.Equal("none", stranger.MatchLevel);
        Assert.All(FirmwareCapabilityService.Features, f => Assert.Null(stranger.Capabilities[f]));
        Assert.Equal(FirmwareCapabilityService.Features.Length, stranger.Unproven.Count);
        Assert.Null(stranger.Reference);
        Assert.Null(stranger.Source);
    }

    [MySqlFact]
    public async Task TheFleetSeparatesTheUnreadFromTheCurrentAndTheBehind()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Matrix(ctx);

        await ctx.RadioDevices.AddRangeAsync
        (
            Card("رأسٌ محدَّث", "Ubiquiti", "PowerBeam", "v8.7.14"),
            Card("وسيطٌ متأخّر", "Ubiquiti", "PowerBeam", "v8.7.9"),
            Card("طرفٌ سبق", "Ubiquiti", "PowerBeam", "v9.1.2"),
            Card("لم تُقرأ قطّ", "Ubiquiti", "PowerBeam", null),
            Card("بلا سطرٍ في المصفوفة", "Cambium", "ePMP", "v4.3")
        );
        await ctx.SaveChangesAsync();

        await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "Ubiquiti", Model = "PowerBeam", FirmwareVersion = "v8.7.14", Recommended = true,
            Features = new Dictionary<string, string> { ["read"] = "yes", ["signal"] = "yes", ["noise"] = "no" }
        }, User, CancellationToken.None);

        // سطرُ الطرازِ يحملُ المرجعَ الذي يُقاسُ إليه ما عدا النسخةَ الموصى بها بعينِها: بلا هذا
        // السطرِ لا «متأخّرَ» ولا «سبقَ»، لأنَّ المطابقةَ لا تركبُ من نسخةٍ إلى أخرى وحدَها.
        await svc.UpsertAsync(new RadioFirmwareCapabilityInput
        {
            Vendor = "Ubiquiti", Model = "PowerBeam", BaselineVersion = "v8.7.14",
            Features = new Dictionary<string, string> { ["read"] = "yes", ["signal"] = "yes", ["noise"] = "no" }
        }, User, CancellationToken.None);

        var fleet = await svc.FleetAsync(CancellationToken.None);
        Assert.Equal(5, fleet.Count);

        Assert.Equal("Current", fleet.Single(f => f.Name == "رأسٌ محدَّث").State);
        Assert.Equal("Behind", fleet.Single(f => f.Name == "وسيطٌ متأخّر").State);
        Assert.Equal("Ahead", fleet.Single(f => f.Name == "طرفٌ سبق").State);
        Assert.Equal("Unreported", fleet.Single(f => f.Name == "لم تُقرأ قطّ").State);
        Assert.Equal("Unknown", fleet.Single(f => f.Name == "بلا سطرٍ في المصفوفة").State);

        var current = fleet.Single(f => f.Name == "رأسٌ محدَّث");
        Assert.True(current.Matched);
        Assert.True(current.IsRecommendedRow);
        Assert.Equal("v8.7.14", current.Recommended);
        Assert.Equal("Manual", current.Source);
        Assert.Equal(2, current.Proven);
        Assert.Equal(1, current.Denied);
        Assert.Equal(FirmwareCapabilityService.Features.Length - 3, current.Unknown);

        // سطرٌ غيرُ موصىً بها مرجعُهُ السطرُ نفسُهُ: الحالةُ تُنسَبُ إلى المرجعِ لا إلى شهرةِ النسخة.
        var behind = fleet.Single(f => f.Name == "وسيطٌ متأخّر");
        Assert.False(behind.IsRecommendedRow);
        Assert.Equal("v8.7.14", behind.Recommended);
        Assert.True(behind.Matched);

        // تركيبةٌ لا سطرَ لها مجهولةٌ كلُّ قدراتِها، لا «مدعومةٌ لأنَّ أحداً لم يقل العكس».
        var orphan = fleet.Single(f => f.Name == "بلا سطرٍ في المصفوفة");
        Assert.False(orphan.Matched);
        Assert.Equal(0, orphan.Proven);
        Assert.Equal(0, orphan.Denied);
        Assert.Equal(FirmwareCapabilityService.Features.Length, orphan.Unknown);
        Assert.Null(orphan.Recommended);

        var gaps = await svc.GapsAsync(CancellationToken.None);
        Assert.Equal(FirmwareCapabilityService.Features.ToList(), gaps.Tracked);
        Assert.Equal(2, gaps.Profiles.Count);

        var ubiquiti = gaps.Profiles.Single(p => p.Vendor == "Ubiquiti");
        Assert.Equal("PowerBeam", ubiquiti.Model);
        Assert.Equal(4, ubiquiti.Devices);
        Assert.Equal(3, ubiquiti.Firmwares);
        Assert.Equal(1, ubiquiti.Behind);
        Assert.Equal(1, ubiquiti.Unreported);
        Assert.Equal(1, ubiquiti.Denied);

        var cambium = gaps.Profiles.Single(p => p.Vendor == "Cambium");
        Assert.Equal(1, cambium.Devices);
        Assert.Equal(FirmwareCapabilityService.Features.Length, cambium.Unknown);
        Assert.Equal(0, cambium.Behind);
    }

    [MySqlFact]
    public async Task TheCycleProvesOnlyTheNewestReadingOfEveryCard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Matrix(ctx);

        var answering = Card("بطاقةٌ تجيبُ كلَّ مرة", "Ubiquiti", "PowerBeam", "v9.0");
        // العلبةُ ترقّت بعدَ العيّنات: العمودُ الحيُّ «v9.1» لا يملكُ أن يشهدَ على جوابٍ سابق.
        var oldBuild = Card("بطاقةٌ ترقّت", "Ubiquiti", "Rocket", "v9.1");
        var silent = Card("بطاقةٌ لم تُجِب", "Cambium", "ePMP", "v4.3");
        await ctx.RadioDevices.AddRangeAsync(answering, oldBuild, silent);
        await ctx.SaveChangesAsync();

        var at = DateTime.Now;

        ctx.RadioMetricSamples.AddRange(new[]
        {
            Sample(answering.Id, at.AddMinutes(-20), signal: -58, noise: -95, clients: 9, firmware: "v9.0"),
            Sample(answering.Id, at.AddMinutes(-5), signal: -61, firmware: "v9.0"),
            Sample(oldBuild.Id, at.AddMinutes(-25), signal: -70, firmware: "v8.7.13"),
            Sample(oldBuild.Id, at.AddMinutes(-2), signal: -66, firmware: "v8.7.14"),
            new RadioMetricSample { DeviceId = silent.Id, SampledAt = at.AddMinutes(-1), Outcome = "Failed", IsUp = false }
        });
        await ctx.SaveChangesAsync();

        Assert.Equal(2, await svc.ObserveLatestAsync(TimeSpan.FromMinutes(30), CancellationToken.None));

        var rows = await ctx.RadioFirmwareCapabilities.ToListAsync();
        Assert.Equal(2, rows.Count);

        // سطرٌ واحدٌ لكلِّ بطاقةٍ مجيبةٍ بنسختِها لحظةَ الجواب، بمشاهدةٍ لا بقرار.
        var fresh = rows.Single(r => r.Model == "PowerBeam");
        Assert.Equal("Observed", fresh.Source);
        Assert.Equal("v9.0", fresh.FirmwareVersion);
        Assert.Null(fresh.VerifiedByUserId);
        Says("بطاقةٌ تجيبُ كلَّ مرة", fresh.Evidence);

        var freshMap = FirmwareCapabilityService.ParseFeatures(fresh.Features);
        Assert.Equal("yes", freshMap["read"]);
        Assert.Equal("yes", freshMap["signal"]);
        // ضجيجُ العيّنةِ الأقدمِ وعلَبُها لم يُسألا في الأحدث: الدورةُ تشهدُ بآخرِ جوابٍ لا بقديمِه،
        // فمئةُ قراءةٍ للبطاقةِ نفسِها شاهدٌ واحدٌ لا مئة.
        Assert.False(freshMap.ContainsKey("noise"));
        Assert.False(freshMap.ContainsKey("clients"));
        Assert.Equal(2, freshMap.Count);

        // النسخةُ صاحبةُ الجوابِ هي المدوَّنةُ في السطر: لا الأقدمُ ولا العمودُ الحيُّ بعدَ الترقية.
        var upgraded = rows.Single(r => r.Model == "Rocket");
        Assert.Equal("v8.7.14", upgraded.FirmwareVersion);
        Assert.DoesNotContain(rows, r => r.FirmwareVersion == "v8.7.13");
        Assert.DoesNotContain(rows, r => r.FirmwareVersion == "v9.1");

        // البطاقةُ التي لم تُجِبْ لا تُثبِتُ قدرةً ولا تُثبِتُ جهلاً.
        Assert.DoesNotContain(rows, r => r.Vendor == "Cambium");

        // الجوابُ نفسُهُ مرةً ثانيةً لا شاهدَ له ولا سطراً: لا تضخيمَ بلا معلومةٍ جديدة.
        Assert.Equal(0, await svc.ObserveLatestAsync(TimeSpan.FromMinutes(30), CancellationToken.None));
        Assert.Equal(2, (await ctx.RadioFirmwareCapabilities.CountAsync()));

        // النافذةُ الضيّقةُ لا ترى ما قبلَها.
        Assert.Equal(0, await svc.ObserveLatestAsync(TimeSpan.FromSeconds(1), CancellationToken.None));

        // ثم أجابتِ الساكتةُ الآن: السالبُ لا يُلغي النافذةَ بل يردُّها إلى عشرِ دقائقَ الافتراض،
        // فلا تُعادُ كتابةُ تاريخٍ كلِّهِ ولا يسقطُ شاهدُ هذه الجولة.
        ctx.RadioMetricSamples.Add(Sample(silent.Id, DateTime.Now, signal: -73, firmware: "v4.3"));
        await ctx.SaveChangesAsync();
        Assert.Equal(1, await svc.ObserveLatestAsync(TimeSpan.FromMinutes(-1), CancellationToken.None));

        var late = await ctx.RadioFirmwareCapabilities.SingleAsync(r => r.Vendor == "Cambium");
        Assert.Equal("v4.3", late.FirmwareVersion);

        // النافذةُ الفارغةُ ليست «بلا حدّ» بل هي الافتراضُ نفسُهُ: ولا شيءَ جديدٌ بعدَ الجولةِ الأخيرة.
        Assert.Equal(0, await svc.ObserveLatestAsync(TimeSpan.Zero, CancellationToken.None));
    }

    /// <summary>
    /// مطابقةٌ حرفيةٌ لا ثقافية: «Contains» في xUnit تطلبُ IndexOf الافتراضية التي تزنُ
    /// التشكيلَ بميزانِ الثقافة، فتُفلِتُها حركةٌ زائدةٌ وتُحسَبُ شاهداً غائباً وهو موجود.
    /// </summary>
    private static bool In(string actual, string expected)
        => actual != null && expected != null && actual.IndexOf(expected, StringComparison.Ordinal) >= 0;

    private static void Says(string expected, string actual)
        => Assert.True(In(actual, expected), $"لا يوجدُ «{expected}» في «{actual}»");

    private static RadioDevice Card(string name, string vendor, string model, string? firmware)
        => new()
        {
            Name = name, Vendor = vendor, Model = model, Firmware = firmware,
            Kind = "PtP", Role = "Transmitter", Lifecycle = "Approved", Status = "Online"
        };

    private static RadioMetricSample Sample(int deviceId, DateTime at, double? signal = null, double? noise = null,
        int? clients = null, string? firmware = null)
        => new()
        {
            DeviceId = deviceId,
            SampledAt = at,
            Outcome = "Read",
            IsUp = true,
            SignalDbm = signal,
            NoiseDbm = noise,
            ConnectedClients = clients,
            Firmware = firmware,
            Source = "Telemetry"
        };

    private static RadioFirmwareCapability Row(string vendor, string? model, string? firmware, string? features,
        bool recommended = false, string? baseline = null)
        => new()
        {
            Vendor = vendor, Model = model, FirmwareVersion = firmware, Features = features,
            Recommended = recommended, BaselineVersion = baseline, Source = "Manual"
        };

    private static FirmwareCapabilityService Matrix(AppDbContext context) =>
        new(context, NullLogger<FirmwareCapabilityService>.Instance);

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL capability-matrix tests.";
        }
    }
}
