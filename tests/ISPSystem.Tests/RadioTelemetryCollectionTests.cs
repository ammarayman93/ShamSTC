using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ جامعِ القياسات: البوابةُ مغلقةٌ في كلِّ سطحٍ تُقرأُ منه، والمغلقةُ لا تفتحُ نطاقَ
/// خدمةٍ ولا تكتبُ سطراً. الدورةُ واحدةٌ بعدَ واحدةٍ لا اثنتانِ تتداخلانِ على بطاقةٍ واحدة،
/// والفشلُ يُضاعفُ الانتظارَ حتى أربعةِ أضعافٍ لا إلى ما لا نهاية.
///
/// أكثرُ ما هنا قرارٌ حسابيٌّ خالصٌ بلا مخزن: أيُّ بطاقةٍ تُسألُ وفي أيِّ دورة، وأيُّ عيّنةٍ
/// تقعُ في أيِّ دلوٍ وكم يُحسَبُ منها متوسطاً، وحدودُ النافذةِ التي تطلبُها الشاشة. أمّا
/// الحفظُ والحذفُ والتلخيصُ فأسئلتُها على قاعدةٍ رميٍّ: نوعُ العمودِ وحدُّ الدفعَةِ قرارُ
/// MySQL لا قرارُ الذاكرة، ولا يُثبَتُ إلا بالمخزنِ الذي سيعملُ عليه التطبيق.
/// </summary>
public sealed class RadioTelemetryCollectionTests
{
    // =========================================================
    // البوابةُ المغلقة
    // =========================================================

    [Fact]
    public void TelemetryGateIsClosedInEverySurfaceThatOffersIt()
    {
        Assert.False(new RadioTelemetryOptions().Enabled);

        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("appsettings.json")));
        Assert.False(doc.RootElement.GetProperty("Radio").GetProperty("Telemetry")
            .GetProperty("Enabled").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("Radio").GetProperty("Control")
            .GetProperty("Enabled").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("Radio").GetProperty("Telemetry")
            .GetProperty("TargetDeviceIds").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("Radio").GetProperty("Telemetry")
            .GetProperty("TargetTowerIds").GetArrayLength());

        OrdinalText.Has("Radio__Telemetry__Enabled: ${RADIO_TELEMETRY_ENABLED:-false}",
            File.ReadAllText(RepoFile("docker-compose.yml")));
        OrdinalText.Has("RADIO_TELEMETRY_ENABLED=false", File.ReadAllText(RepoFile(".env.example")));
    }

    [Fact]
    public async Task ADisabledCollectorNeverOpensAServiceScope()
    {
        var factory = new CountingScopeFactory();
        var worker = Probe(factory, new RadioTelemetryOptions());

        await worker.RunAsync(CancellationToken.None);

        Assert.Equal(0, factory.Created);
        Assert.Equal(0, worker.Cycle);
    }

    [Fact]
    public async Task AnEnabledCollectorReachesTheServiceAndOutlivesAFailingCycle()
    {
        var factory = new CountingScopeFactory();
        using var stopping = new CancellationTokenSource();
        // الإلغاءُ أثناءَ الدورةِ هو بعينِهِ ما يفعلُهُ إيقافُ الخدمةِ في الواقع، فيُطوى
        // السجّادُ بعدَ جولةٍ واحدةٍ بلا انتظارٍ في الاختبار.
        factory.OnCreate = () => stopping.Cancel();

        var worker = Probe(factory, new RadioTelemetryOptions { Enabled = true, IntervalSeconds = 30 });
        await worker.RunAsync(stopping.Token);

        Assert.Equal(1, factory.Created);
        Assert.Equal(1, worker.Cycle);
    }

    [Fact]
    public void CyclesRunOneAfterTheOtherNeverTwoOnTheSameCard()
    {
        var body = StripCommentLines(File.ReadAllText(RepoFile("Services", "RadioTelemetryWorker.cs")));

        OrdinalText.Has("await RunCycleAsync(stoppingToken);", body);
        OrdinalText.Lacks("Task.WhenAll", body);
        OrdinalText.Lacks("Task.Run(", body);

        var gate = body.IndexOf("if (!_options.Enabled)", StringComparison.Ordinal);
        var scope = body.IndexOf("_scopeFactory.CreateScope()", StringComparison.Ordinal);
        Assert.True(gate >= 0 && scope > gate,
            "البوابةُ لم تُطفِئْ قبلَ أولِ نطاقِ خدمةٍ — جامعٌ مطفأٌ يسألُ العلَبَ رغمَ الإطفاءِ.");
    }

    // =========================================================
    // الإيقاعُ والانتظار
    // =========================================================

    [Theory]
    [InlineData(0, 300)]
    [InlineData(1, 600)]
    [InlineData(2, 1200)]
    [InlineData(9, 1200)]
    public void AFailingStreakDoublesTheWaitUntilFourCycles(int failStreak, int expected)
        => Assert.Equal(expected, RadioTelemetryWorker.NextDelaySeconds(300, failStreak));

    [Fact]
    public void ASecondLongIntervalIsFlooredAtThirty()
    {
        Assert.Equal(30, Probe(new CountingScopeFactory(), new RadioTelemetryOptions { IntervalSeconds = 5 })
            .IntervalSeconds);
        Assert.Equal(120, RadioTelemetryWorker.NextDelaySeconds(5, 8));
    }

    [Theory]
    [InlineData(1, 12, true)]
    [InlineData(12, 12, false)]
    [InlineData(13, 12, true)]
    [InlineData(25, 12, true)]
    [InlineData(0, 12, true)]
    [InlineData(7, 1, true)]
    [InlineData(7, 0, true)]
    public void CadenceCountsFromTheFirstCycleNotTheLast(int cycle, int every, bool expected)
        => Assert.Equal(expected, RadioTelemetryWorker.IsFirstOf(cycle, every));

    // =========================================================
    // من تُسألُ وفي أيِّ دورة
    // =========================================================

    [Fact]
    public void ACardWithNoAddressOrOutsideTheInventoryIsNeverAsked()
    {
        var options = new RadioTelemetryOptions();

        Assert.False(RadioTelemetryService.IsEligible(new RadioDevice { Lifecycle = "Approved" }, options));
        Assert.False(RadioTelemetryService.IsEligible(
            new RadioDevice { ManagementIp = "   ", Lifecycle = "Approved" }, options));
        Assert.False(RadioTelemetryService.IsEligible(
            new RadioDevice { ManagementIp = "10.5.4.61", Lifecycle = "Rejected" }, options));
        Assert.False(RadioTelemetryService.IsEligible(null!, options));
    }

    [Fact]
    public void APendingCardJoinsTheRoundOnlyWhenTheOperatorSaysSo()
    {
        var pending = new RadioDevice { ManagementIp = "10.5.4.61", Lifecycle = "Pending" };

        Assert.False(RadioTelemetryService.IsEligible(pending, new RadioTelemetryOptions()));
        Assert.True(RadioTelemetryService.IsEligible(pending, new RadioTelemetryOptions { IncludePending = true }));
        Assert.True(RadioTelemetryService.IsEligible(
            new RadioDevice { ManagementIp = "10.5.4.61", Lifecycle = "approved" }, new RadioTelemetryOptions()));
    }

    [Fact]
    public void ADeviceAllowlistExcludesEveryOtherCard()
    {
        var options = new RadioTelemetryOptions { TargetDeviceIds = new[] { 8 } };
        var devices = new[]
        {
            new RadioDevice { Id = 8, ManagementIp = "10.5.4.61", Lifecycle = "Approved" },
            new RadioDevice { Id = 9, ManagementIp = "10.5.4.62", Lifecycle = "Approved" }
        };

        Assert.Equal(new[] { 8 }, devices.Where(d => RadioTelemetryService.IsEligible(d, options))
            .Select(d => d.Id));
    }

    [Fact]
    public void ATowerAllowlistExcludesOtherTowersAndUnassignedCards()
    {
        var options = new RadioTelemetryOptions { TargetTowerIds = new[] { 3 } };
        var devices = new[]
        {
            new RadioDevice { Id = 8, TowerSiteId = 3, ManagementIp = "10.5.4.61", Lifecycle = "Approved" },
            new RadioDevice { Id = 9, TowerSiteId = 4, ManagementIp = "10.5.4.62", Lifecycle = "Approved" },
            new RadioDevice { Id = 10, ManagementIp = "10.5.4.63", Lifecycle = "Approved" }
        };

        Assert.Equal(new[] { 8 }, devices.Where(d => RadioTelemetryService.IsEligible(d, options))
            .Select(d => d.Id));
    }

    [Fact]
    public void DeviceAndTowerAllowlistsFormAUnionNotAnIntersection()
    {
        var options = new RadioTelemetryOptions { TargetDeviceIds = new[] { 8 }, TargetTowerIds = new[] { 3 } };
        var devices = new[]
        {
            new RadioDevice { Id = 8, TowerSiteId = 4, ManagementIp = "10.5.4.61", Lifecycle = "Approved" },
            new RadioDevice { Id = 9, TowerSiteId = 3, ManagementIp = "10.5.4.62", Lifecycle = "Approved" },
            new RadioDevice { Id = 10, TowerSiteId = 4, ManagementIp = "10.5.4.63", Lifecycle = "Approved" }
        };

        Assert.Equal(new[] { 8, 9 }, devices.Where(d => RadioTelemetryService.IsEligible(d, options))
            .Select(d => d.Id));
    }

    [Fact]
    public void EmptyAllowlistsPreserveTheExistingInventoryRules()
    {
        var options = new RadioTelemetryOptions();
        var devices = new[]
        {
            new RadioDevice { Id = 8, TowerSiteId = 3, ManagementIp = "10.5.4.61", Lifecycle = "Approved" },
            new RadioDevice { Id = 9, ManagementIp = "10.5.4.62", Lifecycle = "Approved" },
            new RadioDevice { Id = 10, ManagementIp = "10.5.4.63", Lifecycle = "Pending" }
        };

        Assert.Empty(options.TargetDeviceIds);
        Assert.Empty(options.TargetTowerIds);
        Assert.Equal(new[] { 8, 9 }, devices.Where(d => RadioTelemetryService.IsEligible(d, options))
            .Select(d => d.Id));
    }

    [Theory]
    [InlineData("Rejected", "10.5.4.61")]
    [InlineData("Pending", "10.5.4.61")]
    [InlineData("Approved", "")]
    public void AnAllowlistedCardStillNeedsToBeEligible(string lifecycle, string address)
    {
        var options = new RadioTelemetryOptions { TargetDeviceIds = new[] { 8 }, TargetTowerIds = new[] { 3 } };
        Assert.False(RadioTelemetryService.IsEligible(new RadioDevice
        {
            Id = 8, TowerSiteId = 3, ManagementIp = address, Lifecycle = lifecycle
        }, options));
    }

    [Fact]
    public void IncludingPendingCardsDoesNotExpandAnExplicitAllowlist()
    {
        var options = new RadioTelemetryOptions { TargetDeviceIds = new[] { 8 }, IncludePending = true };
        Assert.True(RadioTelemetryService.IsEligible(new RadioDevice
        {
            Id = 8, ManagementIp = "10.5.4.61", Lifecycle = "Pending"
        }, options));
        Assert.False(RadioTelemetryService.IsEligible(new RadioDevice
        {
            Id = 9, ManagementIp = "10.5.4.62", Lifecycle = "Pending"
        }, options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TargetListsBindFromCommaSeparatedValuesOrArrays(bool arrays)
    {
        var values = arrays
            ? new Dictionary<string, string?>
            {
                ["Radio:Telemetry:TargetDeviceIds:0"] = "8",
                ["Radio:Telemetry:TargetDeviceIds:1"] = "9",
                ["Radio:Telemetry:TargetDeviceIds:2"] = "8",
                ["Radio:Telemetry:TargetTowerIds:0"] = "3",
                ["Radio:Telemetry:TargetTowerIds:1"] = "4"
            }
            : new Dictionary<string, string?>
            {
                ["Radio:Telemetry:TargetDeviceIds"] = " 8, 9,8 ",
                ["Radio:Telemetry:TargetTowerIds"] = "3,4"
            };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.Configure<RadioTelemetryOptions>(configuration.GetSection("Radio:Telemetry"));
        services.PostConfigure<RadioTelemetryOptions>(options =>
            options.BindTargets(configuration.GetSection("Radio:Telemetry")));
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<RadioTelemetryOptions>>().Value;

        Assert.Equal(new[] { 8, 9 }, options.TargetDeviceIds);
        Assert.Equal(new[] { 3, 4 }, options.TargetTowerIds);
        Assert.False(options.Enabled);
    }

    [Fact]
    public void AScalarOverrideDoesNotKeepArrayTargetsFromAnotherConfigurationSource()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TargetDeviceIds:0"] = "9" })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TargetDeviceIds"] = "8" })
            .Build();
        var options = new RadioTelemetryOptions();

        options.BindTargets(configuration);

        Assert.Equal(new[] { 8 }, options.TargetDeviceIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" , ")]
    public void EmptyTargetValuesLeaveBothAllowlistsEmpty(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TargetDeviceIds"] = value, ["TargetTowerIds"] = value
        }).Build();
        var options = new RadioTelemetryOptions();

        options.BindTargets(configuration);

        Assert.Empty(options.TargetDeviceIds);
        Assert.Empty(options.TargetTowerIds);
    }

    [Theory]
    [InlineData("TargetDeviceIds", "8,غير صالح")]
    [InlineData("TargetDeviceIds", "8,0")]
    [InlineData("TargetTowerIds", "-1")]
    [InlineData("TargetTowerIds", "2147483648")]
    public void InvalidTargetValuesAreRejectedInsteadOfOpeningCollectionToEveryCard(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [key] = value
        }).Build();

        Assert.Throws<InvalidOperationException>(() => new RadioTelemetryOptions().BindTargets(configuration));
    }

    [Theory]
    [InlineData("CPE", 1, true)]
    [InlineData("CPE", 2, false)]
    [InlineData("CPE", 3, false)]
    [InlineData("CPE", 4, true)]
    [InlineData("cpe", 2, false)]
    [InlineData("PtP", 2, true)]
    [InlineData("Sector", 3, true)]
    public void SubscriberRadiosAreAskedSlowerThanTheBackhaulTheyFeed(string kind, int cycle, bool expected)
        => Assert.Equal(expected, RadioTelemetryService.IsDue(cycle, new RadioDevice { Kind = kind },
            new RadioTelemetryOptions { CpeEveryCycles = 3 }));

    [Fact]
    public void ACycleCountedFromZeroStillAsksOnce()
        => Assert.True(RadioTelemetryService.IsDue(0, new RadioDevice { Kind = "CPE" },
            new RadioTelemetryOptions { CpeEveryCycles = 3 }));

    // =========================================================
    // السطرُ الذي يُودَعُ في التاريخ
    // =========================================================

    [Fact]
    public void ASilentCardStoresTheKindOfFaultNotItsWords()
    {
        var at = new DateTime(2026, 12, 16, 9, 30, 0, DateTimeKind.Local);

        var sample = RadioTelemetryService.ToSample(new RadioControlService.RadioCycleRead
        {
            DeviceId = 7,
            Outcome = "Failed",
            ErrorKind = "Timeout",
            DurationMs = 12_000
        }, at);

        Assert.False(sample.IsUp);
        Assert.Equal("Timeout", sample.ErrorKind);
        Assert.Equal("Telemetry", sample.Source);
        Assert.Equal(at, sample.SampledAt);
        Assert.Null(sample.SignalDbm);
        Assert.Null(sample.Firmware);
    }

    [Fact]
    public void ACardAwaitingSetupIsRecordedAsItselfNotAsAnAnswer()
    {
        var sample = RadioTelemetryService.ToSample(new RadioControlService.RadioCycleRead
        {
            DeviceId = 4,
            Outcome = "NeedsConfig",
            ErrorKind = "NeedsConfig"
        }, DateTime.Now);

        Assert.Equal("NeedsConfig", sample.Outcome);
        Assert.False(sample.IsUp);
    }

    [Fact]
    public void ReadNumbersAreCopiedAsTheyArriveWithTheirBlanks()
    {
        var sample = RadioTelemetryService.ToSample(new RadioControlService.RadioCycleRead
        {
            DeviceId = 2,
            Outcome = "Read",
            DurationMs = 180,
            Settings = new RadioSettings { SignalDbm = -63.5, ConnectedClients = 0, CpuLoadPercent = 12.0 }
        }, DateTime.Now);

        Assert.True(sample.IsUp);
        Assert.Null(sample.ErrorKind);
        Assert.Equal(-63.5, sample.SignalDbm);
        Assert.Equal(12.0, sample.CpuLoadPercent);
        // صفرُ المشتركين رقمٌ لا فراغ: علبةٌ بلا ضيوفٍ غيرُ علبةٍ لم تقلْ كم عندها.
        Assert.Equal(0, sample.ConnectedClients);
        Assert.Null(sample.NoiseDbm);
    }

    [Fact]
    public void AVersionLongerThanTheColumnIsCutRatherThanRefusingTheRow()
    {
        var sample = RadioTelemetryService.ToSample(new RadioControlService.RadioCycleRead
        {
            DeviceId = 3,
            Outcome = "Read",
            Settings = new RadioSettings { Firmware = "airOS-" + new string('x', 90) }
        }, DateTime.Now);

        Assert.NotNull(sample.Firmware);
        Assert.True(sample.Firmware!.Length <= 64,
            $"نسخةٌ بطولِ {sample.Firmware!.Length} حرفاً تُسقِطُ السطرَ عند الكتابة.");
        Assert.StartsWith("airOS-", sample.Firmware);
    }

    // =========================================================
    // النوافذُ والدلاء
    // =========================================================

    [Theory]
    [InlineData("1h", 60, 1)]
    [InlineData("24h", 1440, 15)]
    [InlineData("7d", 10080, 120)]
    [InlineData("30d", 43200, 1440)]
    [InlineData("", 1440, 15)]
    [InlineData("week", 1440, 15)]
    [InlineData("1H", 60, 1)]
    public void EveryWindowBringsABucketSizeThatKeepsTheChartReadable(string window, int minutesBack, int step)
    {
        var now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Local);

        var (from, stepMinutes) = RadioTelemetryService.ResolveWindow(window, now);

        Assert.Equal(minutesBack, (int)(now - from).TotalMinutes);
        Assert.Equal(step, stepMinutes);
    }

    [Fact]
    public void ARowIsSnappedToItsBucketBoundaryNotToItsOwnMinute()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var step = TimeSpan.FromMinutes(15);

        Assert.Equal(from, RadioTelemetryService.BucketStart(from, from, step));
        Assert.Equal(from.AddMinutes(45), RadioTelemetryService.BucketStart(from.AddMinutes(59), from, step));
        Assert.Equal(from, RadioTelemetryService.BucketStart(from.AddHours(-3), from, step));
    }

    [Fact]
    public void HoursThatWereNeverAskedShowAsGapsNotAsZeroes()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var rows = new List<RadioMetricSample>
        {
            Row(from.AddMinutes(5), signal: -60),
            Row(from.AddMinutes(45), signal: -70)
        };

        var points = RadioTelemetryService.Bucketize(rows, from, from.AddHours(2), 15);

        Assert.Equal(9, points.Count);
        Assert.Equal(7, points.Count(p => p.Samples == 0));
        Assert.All(points.Where(p => p.Samples == 0), p =>
        {
            Assert.Null(p.SignalDbm);
            Assert.Null(p.IsUp);
            Assert.Null(p.ConnectedClients);
        });

        var filled = points.Where(p => p.Samples > 0).ToList();
        Assert.Equal(new[] { from, from.AddMinutes(45) }, filled.Select(p => p.At).ToArray());
        Assert.Equal(-60, filled[0].SignalDbm);
        Assert.Equal(-70, filled[1].SignalDbm);
    }

    [Fact]
    public void AnUnknownMeasurementFallsOutOfTheAverageInsteadOfJoiningItAsZero()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var rows = new List<RadioMetricSample>
        {
            Row(from, signal: -60),
            Row(from.AddMinutes(1), signal: null),
            Row(from.AddMinutes(2), signal: null)
        };

        var bucket = Assert.Single(RadioTelemetryService.Bucketize(rows, from, from.AddMinutes(2), 15));

        Assert.Equal(3, bucket.Samples);
        Assert.Equal(-60, bucket.SignalDbm);
        Assert.Null(bucket.NoiseDbm);
    }

    [Fact]
    public void ACardThatOnlyAwaitsSetupIsNotDrawnAsAnOutage()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var rows = new List<RadioMetricSample>
        {
            Row(from, outcome: "NeedsConfig", up: false, signal: -88, clients: 4)
        };

        var bucket = Assert.Single(RadioTelemetryService.Bucketize(rows, from, from, 15));

        Assert.Equal(1, bucket.Samples);
        Assert.Null(bucket.IsUp);
        Assert.Null(bucket.ConnectedClients);
        Assert.Equal(-88, bucket.SignalDbm);
    }

    [Fact]
    public void OneAnswerInABucketIsEnoughToCallTheCardAlive()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var rows = new List<RadioMetricSample>
        {
            Row(from, outcome: "Failed", up: false, clients: 30),
            Row(from.AddMinutes(4), outcome: "Read", up: true, clients: 12)
        };

        var bucket = Assert.Single(RadioTelemetryService.Bucketize(rows, from, from.AddMinutes(4), 15));

        Assert.True(bucket.IsUp!.Value);
        // الذروةُ هي ما يُخطَّطُ له: زحمةُ الساعةِ الثامنةِ تختفي في المتوسطِ وتبقى في القمة.
        Assert.Equal(30, bucket.ConnectedClients);
    }

    [Fact]
    public void ABucketOfNothingButSilenceIsDownNotUnknown()
    {
        var from = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Local);
        var rows = new List<RadioMetricSample>
        {
            Row(from, outcome: "Failed", up: false),
            Row(from.AddMinutes(3), outcome: "Failed", up: false)
        };

        var bucket = Assert.Single(RadioTelemetryService.Bucketize(rows, from, from.AddMinutes(3), 15));

        Assert.False(bucket.IsUp!.Value);
        Assert.Equal(2, bucket.Samples);
        // سكونٌ تامٌّ لا يُرسمُ «لا مشتركين»: العلبةُ لم تُجِبْ عن العددِ في الجولةِ كلِّها،
        // والرقمُ صفرٌ هنا شهادةُ فراغٍ لم تُطرَقْ لها علبة.
        Assert.Null(bucket.ConnectedClients);
    }

    // =========================================================
    // على قاعدةٍ رميٍّ: الحفظُ والحذفُ والتلخيصُ
    // =========================================================

    [MySqlFact]
    public async Task AnAllowlistIsAppliedBeforeTheDriverCanReadAnyCard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var selected = await AddDeviceAsync(ctx, "داخلُ النطاق", "10.5.4.61");
        var outside = await AddDeviceAsync(ctx, "خارجُ النطاق", "10.5.4.62");
        foreach (var device in new[] { selected, outside })
        {
            device.Username = "اختبار";
            device.Password = "اختبار";
        }
        await ctx.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Radio:MaxParallelReads"] = "1"
        }).Build();
        var driver = new RecordingDriver();
        var radio = new RadioControlService(ctx, null!, configuration,
            new RouterCircuitBreaker(configuration, NullLogger<RouterCircuitBreaker>.Instance),
            NullLogger<RadioControlService>.Instance, new IRadioDriver[] { driver });
        var options = new RadioTelemetryOptions { TargetDeviceIds = new[] { selected.Id } };
        var service = new RadioTelemetryService(ctx, radio, Options.Create(options),
            NullLogger<RadioTelemetryService>.Instance);

        var summary = await service.CollectOnceAsync(1, CancellationToken.None);

        Assert.Equal(new[] { selected.Id }, driver.ReadIds);
        Assert.Equal(1, summary.Asked);
        Assert.Equal(1, summary.Stored);
        Assert.Null(outside.ConfigReadAt);
        Assert.Null(outside.TelemetryReadAt);
        Assert.Equal(selected.Id, Assert.Single(ctx.RadioMetricSamples).DeviceId);

        driver.ReadIds.Clear();
        options.TargetDeviceIds = new[] { int.MaxValue };
        summary = await service.CollectOnceAsync(2, CancellationToken.None);

        Assert.Empty(driver.ReadIds);
        Assert.Equal(0, summary.Asked);
        Assert.Equal(0, summary.Stored);
    }

    [MySqlFact]
    public async Task RepeatingOneCycleAtOneInstantWritesTheHistoryOnce()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var device = await AddDeviceAsync(ctx, "برجُ الاختبار", "10.5.4.61");
        var service = Service(ctx, new RadioTelemetryOptions());

        var now = DateTime.Now;
        var asked = new List<RadioControlService.RadioCycleRead>
        {
            new() { DeviceId = device.Id, Outcome = "Read", DurationMs = 140 }
        };
        var exempt = new List<RadioControlService.RadioCycleRead>
        {
            new() { DeviceId = device.Id, Outcome = "Skipped", ErrorKind = "Unreachable" }
        };

        Assert.Equal(1, await service.StoreAsync(asked, now, CancellationToken.None));
        // القيدُ الفريدُ (بطاقةٌ، لحظةٌ) يستقبلُ إعادةَ الدورةِ بلا أثر: لا صفٌّ ثانٍ ولا
        // استثناءٌ يُسكِتُ الجولةَ كلَّها. والمستثناةُ من أصلِها لا شهيدةَ لها في التاريخ.
        Assert.Equal(0, await service.StoreAsync(asked, now, CancellationToken.None));
        Assert.Equal(0, await service.StoreAsync(exempt, now.AddHours(1), CancellationToken.None));

        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM RadioMetricSamples"));
        Assert.Equal("Read", await db.ScalarAsync("SELECT Outcome FROM RadioMetricSamples"));
    }

    [MySqlFact]
    public async Task RetentionTakesTheAgedRowsInBatchesAndLeavesWhatIsStillYoung()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var device = await AddDeviceAsync(ctx, "برجُ الاحتفاظ", "10.5.4.62");

        // ثوانٍ تفصلُ العيناتِ القديمة: الفهرسُ الفريدُ (الجهاز، اللحظة) لا يحتملُ لحظةً مكرّرة،
        // والدفعُ بدُفعاتٍ لا يُختبرُ على سطرٍ واحد.
        var aged = DateTime.Now.AddDays(-31);
        for (var i = 0; i < 250; i++)
            ctx.RadioMetricSamples.Add(NewSample(device.Id, aged.AddSeconds(i), "Failed", false));
        ctx.RadioMetricSamples.Add(NewSample(device.Id, DateTime.Now.AddDays(-2), "Read", true));
        await ctx.SaveChangesAsync();

        // دفعةٌ واحدةٌ في كلِّ سباق: الحذفُ الكبيرُ مرّةً واحدةً يقفلُ الجدول، والسقفُ
        // يؤجّلُ الباقيَ إلى دورةٍ قادمةٍ بدلَ أن يُطيلَ المعاملةَ الحالية.
        Assert.Equal(100, (await Service(ctx, new RadioTelemetryOptions
        {
            SampleRetentionDays = 30, DeleteBatchSize = 100, TrimMaxBatches = 1
        }).TrimAsync(CancellationToken.None)).Samples);
        Assert.Equal("151", await db.ScalarAsync("SELECT COUNT(*) FROM RadioMetricSamples"));

        Assert.Equal(150, (await Service(ctx, new RadioTelemetryOptions
        {
            SampleRetentionDays = 30, DeleteBatchSize = 100, TrimMaxBatches = 20
        }).TrimAsync(CancellationToken.None)).Samples);
        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM RadioMetricSamples"));
        Assert.Equal("Read", await db.ScalarAsync("SELECT Outcome FROM RadioMetricSamples"));
    }

    [MySqlFact]
    public async Task AClosedAlertAgesOutWhileAnOpenOneKeepsItsGround()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var device = await AddDeviceAsync(ctx, "برجُ التنبيه", "10.5.4.63");

        ctx.RadioAlerts.Add(new RadioAlert
        {
            DeviceId = device.Id, Kind = "signal", Status = "Closed", CloseReason = "Recovered",
            StartedAt = DateTime.Now.AddDays(-120), ClosedAt = DateTime.Now.AddDays(-119)
        });
        ctx.RadioAlerts.Add(new RadioAlert
        {
            DeviceId = device.Id, Kind = "cpu", Status = "Closed", CloseReason = "Manual",
            StartedAt = DateTime.Now.AddDays(-10), ClosedAt = DateTime.Now.AddDays(-9)
        });
        ctx.RadioAlerts.Add(new RadioAlert
        {
            DeviceId = device.Id, Kind = "unreachable", Status = "Open", ActiveKey = device.Id + "|<null>",
            StartedAt = DateTime.Now.AddDays(-120)
        });
        await ctx.SaveChangesAsync();

        var removed = (await Service(ctx, new RadioTelemetryOptions
        {
            ClosedAlertRetentionDays = 90
        }).TrimAsync(CancellationToken.None)).Alerts;

        Assert.Equal(1, removed);
        // الشاهدُ الذي لم يُغلَقْ بعدُ لا يُمسّ، والمغلقُ حديثاً يبقى في تاريخِ الأسطول.
        Assert.Equal(new[] { "Closed|Manual", "Open|" },
            await db.QueryStringsAsync("SELECT CONCAT(Status, '|', IFNULL(CloseReason, '')) FROM RadioAlerts ORDER BY Id"));
    }

    [MySqlFact]
    public async Task AvailabilityCountsTheQuestionsAskedNotTheSilenceThatWasNeverBroken()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var live = await AddDeviceAsync(ctx, "وصلةٌ حيّة", "10.5.4.64");
        var unprepared = await AddDeviceAsync(ctx, "بطاقةٌ لم تُجهَّز", "10.5.4.65");

        // لحظةٌ بميكروثانيتِها لا بعُشرِها: العمودُ يقرّبُ ما دونَ الستِّ خانات، فالتوقيتُ
        // المُبذَرُ يجبُ أن يكونَ هو التوقيتُ الذي يرجعُ من المخزنِ حرفيّاً.
        var upAt = Stamped(DateTime.Now.AddDays(-6));
        var downAt = Stamped(DateTime.Now.AddDays(-4));
        for (var i = 0; i < 6; i++)
            ctx.RadioMetricSamples.Add(NewSample(live.Id, upAt.AddMinutes(i), "Read", true));
        for (var i = 0; i < 2; i++)
            ctx.RadioMetricSamples.Add(NewSample(live.Id, downAt.AddMinutes(i), "Failed", false));
        // لم تُطرَحْ على الهواء: لا تدخلُ في التوفّرِ ولا تصنعُ هبوطاً، ولو كانت آخرَ سطرٍ في البطاقة.
        ctx.RadioMetricSamples.Add(NewSample(live.Id, DateTime.Now.AddMinutes(-5), "NeedsConfig", false));
        ctx.RadioMetricSamples.Add(NewSample(unprepared.Id, DateTime.Now.AddDays(-2), "NeedsConfig", false));
        // وما خرجَ من النافذةِ لا يُحسَبُ ولا يُمحى: عيّنةٌ قبلَ أربعينَ يوماً شاهدٌ على شهرٍ آخر.
        ctx.RadioMetricSamples.Add(NewSample(live.Id, DateTime.Now.AddDays(-40), "Failed", false));
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await Service(ctx, new RadioTelemetryOptions()).RollupAsync(CancellationToken.None));

        Assert.Equal(75.0, live.Availability30d);
        Assert.Equal(upAt.AddMinutes(5), live.LastUpAt);
        Assert.Equal(downAt.AddMinutes(1), live.LastDownAt);
        Assert.Null(unprepared.Availability30d);
        Assert.Null(unprepared.LastUpAt);
    }

    [MySqlFact]
    public async Task ASeriesAskedForOneCardDoesNotBorrowTheHistoryOfAnother()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var first = await AddDeviceAsync(ctx, "برجٌ أول", "10.5.4.66");
        var second = await AddDeviceAsync(ctx, "برجٌ ثانٍ", "10.5.4.67");

        var now = DateTime.Now;
        for (var i = 0; i < 5; i++)
        {
            ctx.RadioMetricSamples.Add(NewSample(first.Id, now.AddMinutes(-10 * i), "Read", true, -60 - i));
            ctx.RadioMetricSamples.Add(NewSample(second.Id, now.AddMinutes(-10 * i), "Failed", false));
        }
        // خارجُ النافذةِ لا يُحمَّلُ على الشاشة: ساعةٌ طُلِبَت لا شهرٌ جرى سحبُه.
        ctx.RadioMetricSamples.Add(NewSample(first.Id, now.AddHours(-3), "Read", true));
        await ctx.SaveChangesAsync();

        var series = await Service(ctx, new RadioTelemetryOptions()).SeriesAsync(first.Id, "1h", CancellationToken.None);

        Assert.Equal(first.Id, series.DeviceId);
        Assert.Equal("برجٌ أول", series.DeviceName);
        Assert.Equal("1h", series.Window);
        Assert.Equal(5, series.Samples);
        Assert.Equal(1, series.StepMinutes);
        Assert.True(series.EmptyBuckets > 0);
        Assert.Contains(series.Points, p => p.SignalDbm != null);
    }

    [MySqlFact]
    public async Task TheStatusCardCountsWhatWillActuallyBeAsked()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        await AddDeviceAsync(ctx, "معتمدةٌ بعنوان", "10.5.4.68");
        await AddDeviceAsync(ctx, "منتظرةٌ مراجعة", null, "Pending");
        await AddDeviceAsync(ctx, "معتمدةٌ بلا عنوان", null);
        var device = await AddDeviceAsync(ctx, "قيدُ القياس", "10.5.4.69");
        ctx.RadioMetricSamples.Add(NewSample(device.Id, DateTime.Now.AddDays(-3), "Read", true));
        ctx.RadioMetricSamples.Add(NewSample(device.Id, DateTime.Now.AddDays(-1), "Failed", false));
        await ctx.SaveChangesAsync();

        var status = await Service(ctx, new RadioTelemetryOptions()).StatusAsync(CancellationToken.None);

        Assert.False(status.Enabled);
        // الجامعُ مطفوءٌ بالإعدادِ، فالجملةُ تسمّي المفتاحَ ولا تكتفي بنفيِ الحركةِ.
        Assert.Equal(RadioTelemetryService.StateOff, status.State);
        Assert.Contains("Radio:Telemetry:Enabled=false", status.Note, StringComparison.Ordinal);
        Assert.Equal(300, status.IntervalSeconds);
        Assert.Equal(30, status.SampleRetentionDays);
        Assert.Equal(90, status.ClosedAlertRetentionDays);
        Assert.Equal(2, status.DevicesEligible);
        Assert.Equal(2L, status.StoredSamples);
        Assert.NotNull(status.OldestSample);
        Assert.NotNull(status.NewestSample);
        Assert.True(status.OldestSample < status.NewestSample);
    }

    // =========================================================
    // أدواتُ الاختبار
    // =========================================================

    private static ProbeWorker Probe(CountingScopeFactory factory, RadioTelemetryOptions options)
        => new(factory, Options.Create(options), NullLogger<RadioTelemetryWorker>.Instance);

    /// <summary>
    /// العمودُ datetime(6) يحفظُ الميكروثانيةَ ويُطيلُ عُشرَها: ما يُقرأُ من المخزنِ أدقُّ ما
    /// فيه ستُّ خانات، فالتوقيتُ المقصودُ يُقارَنُ على ما يبقى لا على ما تَعِدُ به الذاكرة.
    /// </summary>
    private static DateTime Stamped(DateTime at) => new(at.Ticks - at.Ticks % 10, at.Kind);

    private static RadioTelemetryService Service(AppDbContext context, RadioTelemetryOptions options)
        => new(context, null!, Options.Create(options), NullLogger<RadioTelemetryService>.Instance);

    private static async Task<RadioDevice> AddDeviceAsync(AppDbContext context, string name, string? ip,
        string lifecycle = "Approved")
    {
        var device = new RadioDevice { Name = name, ManagementIp = ip, Vendor = "Ubiquiti", Lifecycle = lifecycle };
        context.RadioDevices.Add(device);
        await context.SaveChangesAsync();
        return device;
    }

    private static RadioMetricSample NewSample(int deviceId, DateTime at, string outcome, bool up,
        double? signal = null)
        => new()
        {
            DeviceId = deviceId,
            SampledAt = at,
            Outcome = outcome,
            IsUp = up,
            ErrorKind = up ? null : outcome == "NeedsConfig" ? "NeedsConfig" : "Unreachable",
            DurationMs = up ? 150 : 12_000,
            Source = "Telemetry",
            SignalDbm = signal
        };

    private static RadioMetricSample Row(DateTime at, string outcome = "Read", bool up = true,
        double? signal = null, int? clients = null)
        => new()
        {
            DeviceId = 1,
            SampledAt = at,
            Outcome = outcome,
            IsUp = up,
            SignalDbm = signal,
            ConnectedClients = clients
        };

    private static string StripCommentLines(string source) => string.Join("\n", source
        .Replace("\r\n", "\n")
        .Split('\n')
        .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }

    private sealed class RecordingDriver : IRadioDriver
    {
        public string Name => "اختبار";
        public List<int> ReadIds { get; } = new();
        public bool Handles(string vendor) => true;

        public Task<RadioSettings> ReadAsync(RadioTarget target, CancellationToken ct)
        {
            ReadIds.Add(target.Id);
            return Task.FromResult(new RadioSettings { SignalDbm = -60 });
        }

        public Task<RadioSettings> ApplyAsync(RadioTarget target, RadioSettings desired, CancellationToken ct)
            => throw new InvalidOperationException("لا كتابة في اختبار الجمع.");

        public Task<RadioSettings> SetRadioEnabledAsync(RadioTarget target, bool enabled, CancellationToken ct)
            => throw new InvalidOperationException("لا كتابة في اختبار الجمع.");
    }

    private sealed class ProbeWorker : RadioTelemetryWorker
    {
        public ProbeWorker(IServiceScopeFactory scopeFactory, IOptions<RadioTelemetryOptions> options,
            ILogger<RadioTelemetryWorker> logger) : base(scopeFactory, options, logger)
        {
        }

        public Task RunAsync(CancellationToken ct) => ExecuteAsync(ct);
    }

    private sealed class CountingScopeFactory : IServiceScopeFactory
    {
        public int Created { get; private set; }
        public Action? OnCreate { get; set; }

        public IServiceScope CreateScope()
        {
            Created++;
            OnCreate?.Invoke();
            return new EmptyScope();
        }

        private sealed class EmptyScope : IServiceScope, IAsyncDisposable
        {
            public IServiceProvider ServiceProvider { get; } = new EmptyProvider();

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class EmptyProvider : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL telemetry-collection tests.";
        }
    }
}
