using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests;

public sealed class TowerReachabilityTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0);

    [Theory]
    [InlineData("Offline")]
    [InlineData("Unreachable")]
    [InlineData("Unknown")]
    public void FreshApiSuccessWinsOverSilentSnmpWithoutRefreshingMetrics(string nasStatus)
    {
        var reading = TowerRouterStatus.Resolve(nasStatus, Now.AddHours(-1),
            true, Now.AddMinutes(-1), true, Now);

        Assert.Equal("Online", reading.Status);
        Assert.Equal("API", reading.Source);
        Assert.Equal(Now.AddMinutes(-1), reading.LastSeenAt);
        Assert.True(reading.IsStale);
        Assert.False(reading.ReachabilityIsStale);
        Assert.True(reading.DeviceOnline);
        Assert.False(reading.DeviceIsStale);
        Assert.True(reading.TelemetryEverRead);
    }

    [Theory]
    [InlineData("Online", true)]
    [InlineData("Offline", false)]
    [InlineData("Unreachable", false)]
    [InlineData("ApiOnline", true)]
    [InlineData("SnmpOnline", true)]
    public void ExpiredReadingsCannotClaimCurrentOnlineOrOffline(string nasStatus, bool apiOnline)
    {
        var reading = TowerRouterStatus.Resolve(nasStatus, Now.AddMinutes(-20),
            apiOnline, Now.AddMinutes(-30), true, Now);

        Assert.Equal("Unknown", reading.Status);
        Assert.Equal("None", reading.Source);
        Assert.True(reading.IsStale);
        Assert.True(reading.ReachabilityIsStale);
        Assert.True(reading.DeviceIsStale);
        Assert.Null(reading.DeviceOnline);
        Assert.Equal(Now.AddMinutes(-20), reading.LastSeenAt);
        Assert.True(reading.TelemetryEverRead);
    }

    [Fact]
    public void InitialUnknownHasNoSuccessfulObservation()
    {
        var reading = TowerRouterStatus.Resolve("Unknown", null, false, null, true, Now);

        Assert.Equal("Unknown", reading.Status);
        Assert.False(reading.TelemetryEverRead);
        Assert.Null(reading.LastSeenAt);
        Assert.Null(reading.DeviceOnline);
        Assert.True(reading.IsStale);
    }

    [Fact]
    public void FailedApiAttemptIsNotLastSeen()
    {
        var reading = TowerRouterStatus.Resolve("Unreachable", Now.AddHours(-1),
            false, Now, true, Now);

        Assert.Equal("Unreachable", reading.Status);
        Assert.Equal("API", reading.Source);
        Assert.Equal(Now.AddHours(-1), reading.LastSeenAt);
        Assert.False(reading.ReachabilityIsStale);
        Assert.False(reading.DeviceOnline);
    }

    [Fact]
    public void CurrentSnmpSuccessSurvivesApiFailure()
    {
        var reading = TowerRouterStatus.Resolve("Online", Now.AddSeconds(-20),
            false, Now, true, Now);

        Assert.Equal("Online", reading.Status);
        Assert.Equal("SNMP", reading.Source);
        Assert.False(reading.IsStale);
        Assert.Equal(Now.AddSeconds(-20), reading.LastSeenAt);
        Assert.False(reading.DeviceOnline);
    }

    [Fact]
    public void LaterApiFailureSupersedesCachedApiSuccessButDoesNotAlterLastSeen()
    {
        var reading = TowerRouterStatus.Resolve(TowerRouterStatus.ApiOnline, Now.AddMinutes(-1),
            false, Now, true, Now);

        Assert.Equal("Unreachable", reading.Status);
        Assert.Equal(Now.AddMinutes(-1), reading.LastSeenAt);
        Assert.True(reading.IsStale);
    }

    [Fact]
    public void DisabledDeviceCannotContributeFreshReachability()
    {
        var reading = TowerRouterStatus.Resolve("Online", Now, true, Now, false, Now);

        Assert.Equal("Disabled", reading.Status);
        Assert.True(reading.IsStale);
        Assert.True(reading.ReachabilityIsStale);
        Assert.True(reading.DeviceIsStale);
        Assert.Null(reading.DeviceOnline);
    }

    [Fact]
    public void FreshnessHasABoundedWindowAndRejectsFutureTimestamps()
    {
        Assert.True(TowerRouterStatus.IsFresh(Now.AddMinutes(-15), Now));
        Assert.False(TowerRouterStatus.IsFresh(Now.AddMinutes(-15).AddTicks(-1), Now));
        Assert.False(TowerRouterStatus.IsFresh(Now.AddTicks(1), Now));
        Assert.False(TowerRouterStatus.IsFresh(null, Now));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 7)]
    [InlineData(false, 0)]
    [InlineData(false, 7)]
    public async Task SessionQueryRunsWhetherSnmpIsSilentOrCannotBeAsked(bool asked, int sessions)
    {
        var router = Router();
        var before = DateTime.Now;
        var calls = 0;
        await Worker().PollRouterAsync(router, () => Silent(asked), () =>
        {
            calls++;
            return Task.FromResult<int?>(sessions);
        }, CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Equal(sessions, router.ActiveSessions);
        Assert.Equal(TowerRouterStatus.ApiOnline, router.Status);
        Assert.InRange(router.LastSeenAt!.Value, before, DateTime.Now);
        Assert.Equal(96d, router.CpuLoadPercent);
        Assert.Equal(92d, router.MemoryUsedPercent);
        Assert.Equal(500L, router.UptimeSeconds);
        Assert.False(router.MikroTikDevice.IsOnline);
        Assert.Null(router.MikroTikDevice.LastCheckedAt);
        Assert.Equal("Unknown", router.MikroTikDevice.Status);
        Assert.True(Reading(router).IsStale);
        Assert.Equal("Online", Reading(router).Status);
    }

    [Fact]
    public async Task FreshCardSuccessSurvivesSnmpSilenceWithoutInventingAnAttemptTime()
    {
        var router = Router();
        var checkedAt = DateTime.Now.AddMinutes(-2);
        router.MikroTikDevice.IsOnline = true;
        router.MikroTikDevice.Status = "Online";
        router.MikroTikDevice.LastCheckedAt = checkedAt;

        await Worker().PollRouterAsync(router, () => Silent(true), null!, CancellationToken.None);

        Assert.Equal(TowerRouterStatus.ApiOnline, router.Status);
        Assert.Equal(checkedAt, router.LastSeenAt);
        Assert.Equal(checkedAt, router.MikroTikDevice.LastCheckedAt);
        Assert.True(router.MikroTikDevice.IsOnline);
        Assert.True(Reading(router).IsStale);
    }

    [Fact]
    public async Task CachedSessionSuccessDoesNotRenewItselfOnLaterSilentCycles()
    {
        var router = Router();
        var worker = Worker();
        await worker.PollRouterAsync(router, () => Silent(true),
            () => Task.FromResult<int?>(4), CancellationToken.None);
        var seen = router.LastSeenAt;

        await worker.PollRouterAsync(router, () => Silent(true), null!, CancellationToken.None);
        Assert.Equal(TowerRouterStatus.ApiOnline, router.Status);
        Assert.Equal(seen, router.LastSeenAt);

        router.LastSeenAt = DateTime.Now.AddMinutes(-20);
        await Worker().PollRouterAsync(router, () => Silent(true), null!, CancellationToken.None);
        Assert.Equal("Unreachable", router.Status);
        Assert.Equal("Unknown", Reading(router).Status);
    }

    [Fact]
    public async Task InterveningSnmpSuccessDoesNotEraseFreshSessionEvidence()
    {
        var router = Router();
        var worker = Worker();
        await worker.PollRouterAsync(router, () => Silent(true),
            () => Task.FromResult<int?>(4), CancellationToken.None);
        var apiSeen = router.LastSeenAt;

        await worker.PollRouterAsync(router,
            () => Task.FromResult(new TowerTelemetryWorker.SnmpProbe
            {
                Asked = true,
                Values = new Dictionary<string, SnmpValue>
                {
                    [SnmpClient.OidSysUpTime] = Number(12300),
                    [SnmpClient.OidMikrotikCpuLoad] = Number(27),
                    [SnmpClient.OidMikrotikMemUsed] = Number(20),
                    [SnmpClient.OidMikrotikMemTotal] = Number(100)
                }
            }), null!, CancellationToken.None);
        Assert.Equal("Online", router.Status);

        await worker.PollRouterAsync(router, () => Silent(true), null!, CancellationToken.None);
        Assert.Equal(TowerRouterStatus.ApiOnline, router.Status);
        Assert.Equal(apiSeen, router.LastSeenAt);
        Assert.True(Reading(router).IsStale);
        Assert.Equal(27d, router.CpuLoadPercent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedOrMissingSessionResultDoesNotEraseMetricsOrAdvanceLastSeen(bool throws)
    {
        var router = Router();
        var seen = router.LastSeenAt;
        await Worker().PollRouterAsync(router, () => Silent(true), () => throws
            ? Task.FromException<int?>(new InvalidOperationException("تعذّرت قراءة الجلسات"))
            : Task.FromResult<int?>(null), CancellationToken.None);

        Assert.Equal("Unreachable", router.Status);
        Assert.Equal(seen, router.LastSeenAt);
        Assert.Equal(12, router.ActiveSessions);
        Assert.Equal(96d, router.CpuLoadPercent);
        Assert.Null(router.MikroTikDevice.LastCheckedAt);
        Assert.Equal("Unknown", Reading(router).Status);
    }

    [Fact]
    public async Task DisabledDeviceSkipsBothQuestionsAndRetainsLastMetrics()
    {
        var router = Router();
        router.MikroTikDevice.IsEnabled = false;
        var seen = router.LastSeenAt;
        var calls = 0;
        await Worker().PollRouterAsync(router, () =>
        {
            calls++;
            return Silent(true);
        }, () =>
        {
            calls++;
            return Task.FromResult<int?>(0);
        }, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal("Disabled", router.Status);
        Assert.Equal(seen, router.LastSeenAt);
        Assert.Equal(96d, router.CpuLoadPercent);
        Assert.Equal(12, router.ActiveSessions);
    }

    [Fact]
    public async Task CompleteSnmpReadingUpdatesOnlyNasMetricsEvenIfApiFails()
    {
        var router = Router();
        var values = new Dictionary<string, SnmpValue>
        {
            [SnmpClient.OidSysUpTime] = Number(12300),
            [SnmpClient.OidMikrotikCpuLoad] = Number(27),
            [SnmpClient.OidMikrotikMemUsed] = Number(20),
            [SnmpClient.OidMikrotikMemTotal] = Number(100)
        };
        await Worker().PollRouterAsync(router,
            () => Task.FromResult(new TowerTelemetryWorker.SnmpProbe { Asked = true, Values = values }),
            () => Task.FromException<int?>(new InvalidOperationException("فشل API")), CancellationToken.None);

        Assert.Equal("Online", router.Status);
        Assert.Equal(27d, router.CpuLoadPercent);
        Assert.Equal(20d, router.MemoryUsedPercent);
        Assert.Equal(123L, router.UptimeSeconds);
        Assert.False(Reading(router).IsStale);
        Assert.False(router.MikroTikDevice.IsOnline);
        Assert.Null(router.MikroTikDevice.LastCheckedAt);
    }

    [Fact]
    public async Task PartialSnmpReadingKeepsMissingMetricsStale()
    {
        var router = Router();
        await Worker().PollRouterAsync(router,
            () => Task.FromResult(new TowerTelemetryWorker.SnmpProbe
            {
                Asked = true,
                Values = new Dictionary<string, SnmpValue> { [SnmpClient.OidSysUpTime] = Number(12300) }
            }), null!, CancellationToken.None);

        Assert.Equal(TowerRouterStatus.SnmpOnline, router.Status);
        Assert.Equal(96d, router.CpuLoadPercent);
        Assert.Equal(92d, router.MemoryUsedPercent);
        Assert.Equal("Online", Reading(router).Status);
        Assert.True(Reading(router).IsStale);
    }

    [Fact]
    public async Task CancellationFromSessionQueryPropagatesWithoutInventingSuccess()
    {
        var router = Router();
        var seen = router.LastSeenAt;
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker().PollRouterAsync(router,
            () => Silent(true), () =>
            {
                cts.Cancel();
                return Task.FromCanceled<int?>(cts.Token);
            }, cts.Token));

        Assert.Equal(seen, router.LastSeenAt);
        Assert.Equal(12, router.ActiveSessions);
    }

    private static TowerTelemetryWorker Worker() => new(null!, Options.Create(new TelemetryOptions()),
        NullLogger<TowerTelemetryWorker>.Instance);

    private static Task<TowerTelemetryWorker.SnmpProbe> Silent(bool asked)
        => Task.FromResult(new TowerTelemetryWorker.SnmpProbe { Asked = asked });

    private static SnmpValue Number(long value) => new() { Type = SnmpValueType.Integer, Integer = value };

    private static TowerRouterStatus Reading(NasRouter router)
        => TowerRouterStatus.Resolve(router.Status, router.LastSeenAt, router.MikroTikDevice.IsOnline,
            router.MikroTikDevice.LastCheckedAt, router.MikroTikDevice.IsEnabled, DateTime.Now);

    private static NasRouter Router() => new()
    {
        Name = "راوتر الاختبار",
        MikroTikDeviceId = 1,
        MikroTikDevice = new MikroTikDevice { Id = 1, IsEnabled = true },
        Status = "Online",
        LastSeenAt = DateTime.Now.AddHours(-1),
        CpuLoadPercent = 96,
        MemoryUsedPercent = 92,
        UptimeSeconds = 500,
        ActiveSessions = 12
    };
}
