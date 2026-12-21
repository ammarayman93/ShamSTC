using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// سقفُ الرّحلَاتِ في شاشةِ الراديو: بطاقةٌ تفصيليةٌ واحدةٌ تُفتحُ بضغطةٍ على سطر، وقائمةُ
/// الجردِ تُفتحُ عندَ كلِّ تصفية. ما يُرجى هنا أنَّ الأسماءَ المقابلةَ للمعرّفاتِ تُجمَعُ
/// مرّةً واحدةً لما هو موجودٌ في اليدِ أصلاً، فلا تُعادُ أسئلةُ «ما اسمُ البرجِ؟» و«ما اسمُ
/// الأبِ؟» و«أيُّ قالبٍ هذا؟» بعدَ أن جلبتْهُ الجولةُ نفسُها.
///
/// العددُ مأخوذٌ من معترضِ الأوامرِ لا من قراءةِ المصدر: ما يُجمَعُ في الذاكرةِ لا يُحسَبُ،
/// وما يُرسَلُ في رسالةٍ واحدةٍ برحلاتٍ متعددةٍ يُحسَبُ كما يشعرُ بهِ MySQL.
/// </summary>
public sealed class RadioDetailQueryBudgetTests : IAsyncLifetime
{
    private const int DeviceCount = 40;

    private string _server;
    private string _databaseName;
    private string _connectionString;
    private DbContextOptions<AppDbContext> _plainOptions;
    private SecretProtector _secrets;

    private int _towerA, _towerB, _clientId, _templateId;
    private int _parent, _device, _childA, _childB;

    public async Task InitializeAsync()
    {
        _server = IsolatedMySqlGuard.ServerConnectionString();
        if (_server == null) return;

        _databaseName = $"shamstc_detail_{Guid.NewGuid():N}";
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
        _plainOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString)).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(),
            NullLogger<SecretProtector>.Instance);

        await using var ctx = new AppDbContext(_plainOptions, _secrets);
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
        var towers = new List<TowerSite>
        {
            new TowerSite { Name = "برجُ الزبداني", Code = "TW-ZBD", Region = "ريف دمشق", CreatedAt = DateTime.Now },
            new TowerSite { Name = "برجُ صحنايا", Code = "TW-PHN", Region = "ريف دمشق", CreatedAt = DateTime.Now }
        };
        ctx.TowerSites.AddRange(towers);
        await ctx.SaveChangesAsync();
        _towerA = towers[0].Id;
        _towerB = towers[1].Id;

        var client = new Client { FullName = "مشتركُ_TEST", Username = "test_sub", Status = "Active" };
        ctx.Clients.Add(client);
        var template = new RadioCommandTemplate
        {
            Name = "قالبُ airOS", ReadPath = "/system/cfg", LoginPath = "/login", IsActive = true
        };
        ctx.RadioCommandTemplates.Add(template);
        await ctx.SaveChangesAsync();
        _clientId = client.Id;
        _templateId = template.Id;

        ctx.RadioDevices.Add(new RadioDevice
        {
            Name = "مرسِلُ الزبداني", Vendor = "MikroTik", Role = "Transmitter", Kind = "Sector",
            ManagementIp = "10.7.0.1", Port = 443, UseTls = true, Username = "admin", Password = "tx-secret",
            TowerSiteId = _towerA, TemplateId = _templateId, Status = "Online", CreatedAt = DateTime.Now
        });
        await ctx.SaveChangesAsync();
        _parent = ctx.RadioDevices.Single(d => d.Name == "مرسِلُ الزبداني").Id;

        ctx.RadioDevices.Add(new RadioDevice
        {
            Name = "مستقبِلُ الزبداني", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
            ManagementIp = "10.7.0.9", Port = 443, UseTls = true, Username = "admin", Password = "rx-secret",
            TowerSiteId = _towerA, ClientId = _clientId, ParentDeviceId = _parent, TemplateId = _templateId,
            Status = "Online", CreatedAt = DateTime.Now, FrequencyMHz = 5745, SignalDbm = -61
        });
        for (var i = 0; i < DeviceCount; i++)
        {
            ctx.RadioDevices.Add(new RadioDevice
            {
                Name = $"جهازٌ خارجَ البطاقة {i}", Vendor = "Generic", Role = "Transmitter", Kind = "PtP",
                ManagementIp = $"10.8.{i / 256}.{i % 256}", Port = 80, UseTls = false,
                TowerSiteId = i % 2 == 0 ? _towerA : _towerB, Status = "Unknown", CreatedAt = DateTime.Now
            });
        }
        await ctx.SaveChangesAsync();
        _device = ctx.RadioDevices.Single(d => d.Name == "مستقبِلُ الزبداني").Id;

        ctx.RadioDevices.AddRange(new[]
        {
            new RadioDevice
            {
                Name = "لقطةُ الجنوب", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
                ManagementIp = "10.7.0.21", Port = 443, UseTls = true, TowerSiteId = _towerB,
                ParentDeviceId = _device, Status = "Online", CreatedAt = DateTime.Now
            },
            new RadioDevice
            {
                Name = "لقطةُ الشمال", Vendor = "Ubiquiti", Role = "Receiver", Kind = "Dish",
                ManagementIp = "10.7.0.22", Port = 443, UseTls = true, TowerSiteId = _towerB,
                ParentDeviceId = _device, Status = "Unreachable", CreatedAt = DateTime.Now
            }
        });
        await ctx.SaveChangesAsync();
        _childA = ctx.RadioDevices.Single(d => d.Name == "لقطةُ الجنوب").Id;
        _childB = ctx.RadioDevices.Single(d => d.Name == "لقطةُ الشمال").Id;

        ctx.PtpLinks.Add(new PtpLink
        {
            Name = "الزبداني ← صحنايا", FromDeviceId = _parent, ToDeviceId = _device,
            FromTowerSiteId = _towerA, ToTowerSiteId = _towerB, LinkRole = "Backbone",
            Status = "Online", CreatedAt = DateTime.Now
        });
        await ctx.SaveChangesAsync();
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string>()).Build();

    private RadioControlService Service(AppDbContext ctx) => new(
        ctx,
        new AuditService(ctx, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
        Config(),
        new RouterCircuitBreaker(Config(), NullLogger<RouterCircuitBreaker>.Instance),
        NullLogger<RadioControlService>.Instance,
        new IRadioDriver[]
        {
            new RadioRouterOsDriver(TimeSpan.FromSeconds(1)),
            new RadioAirOsDriver(TimeSpan.FromSeconds(1)),
            new RadioMimosaDriver(TimeSpan.FromSeconds(1)),
            new RadioTemplateDriver(TimeSpan.FromSeconds(1))
        });

    private async Task<(int Rounds, QueryCounter Counter, T Result)> MeasureAsync<T>(
        Func<RadioControlService, Task<T>> call)
    {
        var counter = new QueryCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .AddInterceptors(counter).Options;
        await using var ctx = new AppDbContext(options, _secrets);
        var mark = counter.Mark();
        var result = await call(Service(ctx));
        return (counter.Since(mark), counter, result);
    }

    [MySqlFact]
    public async Task DetailCard_FitsTheRoundCeilingAndKeepsEveryName()
    {
        var (rounds, counter, detail) = await MeasureAsync(s => s.GetDetail(_device));

        // السقفُ بلا محتوى حجةٌ ناقصة: ما يُوفَّرُ من سؤالٍ يجبُ أن يبقى موجوداً على الشاشة.
        Assert.NotNull(detail);
        Assert.Equal("برجُ الزبداني", detail.Device.TowerSiteName);
        Assert.Equal("مشتركُ_TEST", detail.Device.ClientName);
        Assert.Equal("قالبُ airOS", detail.Device.TemplateName);
        Assert.Equal("مرسِلُ الزبداني", detail.Device.ParentDeviceName);
        Assert.Equal(_templateId, detail.Device.TemplateId);
        // لا سرَّ على البطاقةِ المفصّلةِ ولا على غيرها: وجودُ الحقلِ نفسِهِ خطأٌ لا تجاهلُه.
        Assert.DoesNotContain("Password", typeof(RadioDeviceResponse).GetProperties().Select(p => p.Name),
            StringComparer.Ordinal);

        Assert.Equal(2, detail.Children.Count);
        Assert.Equal(new[] { _childA, _childB }, detail.Children.Select(c => c.Id).ToArray());
        Assert.All(detail.Children, c => Assert.Equal("برجُ صحنايا", c.TowerSiteName));

        var link = Assert.Single(detail.PtpLinks);
        Assert.Equal("الزبداني ← صحنايا", link.Name);

        Assert.True(rounds <= DetailRoundCeiling,
            $"بطاقةٌ تفصيليةٌ واحدةٌ دفعت {rounds} رحلةً إلى القاعدة، وسقفُها {DetailRoundCeiling}."
            + Environment.NewLine + counter.DescribeReads());
    }

    [MySqlFact]
    public async Task InventoryList_FitsTheRoundCeilingForEveryRowAtOnce()
    {
        var (rounds, counter, rows) = await MeasureAsync(async s =>
        {
            var devices = await s.GetDevices(null, null, null, null);
            return await s.ShapeMany(devices);
        });

        Assert.Equal(DeviceCount + 4, rows.Count);

        // كلُّ بطاقةٍ وابنها: الاسمُ المقابِلُ من قاموسٍ واحدٍ لا من سؤالٍ لكلِّ سطر.
        var byId = rows.ToDictionary(r => r.Id);
        Assert.Equal("مرسِلُ الزبداني", byId[_device].ParentDeviceName);
        Assert.Equal("مستقبِلُ الزبداني", byId[_childA].ParentDeviceName);
        Assert.Equal("مستقبِلُ الزبداني", byId[_childB].ParentDeviceName);
        Assert.Null(byId[_parent].ParentDeviceName);
        Assert.Equal("قالبُ airOS", byId[_device].TemplateName);
        Assert.Equal("مشتركُ_TEST", byId[_device].ClientName);
        Assert.All(rows.Where(r => r.TowerSiteId != null),
            r => Assert.Contains(r.TowerSiteName, new[] { "برجُ الزبداني", "برجُ صحنايا" }, StringComparer.Ordinal));

        Assert.True(rounds <= ListRoundCeiling,
            $"جردٌ من {DeviceCount + 4} بطاقةٍ دفع {rounds} رحلةً، وسقفُه {ListRoundCeiling}."
            + Environment.NewLine + counter.DescribeReads());
    }

    private async Task<(int Rounds, QueryCounter Counter, RadioTelemetryStatusResponse Result)>
        MeasureStatusAsync(RadioTelemetryOptions options)
    {
        var counter = new QueryCounter();
        var measured = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .AddInterceptors(counter).Options;
        await using var ctx = new AppDbContext(measured, _secrets);
        var mark = counter.Mark();
        var result = await new RadioTelemetryService(ctx, null!, Options.Create(options),
            NullLogger<RadioTelemetryService>.Instance).StatusAsync(default);
        return (counter.Since(mark), counter, result);
    }

    /// <summary>
    /// بطاقةُ حالةِ جامعِ القياساتِ تُفتحُ مع شاشةِ التاريخِ لا مع دورةِ جمعٍ: كانت خمسةَ أسئلةٍ
    /// منها عدٌّ كاملٌ للعيّنات وسؤالانِ للتوقيتِ وحدَهُما، فصرْنَ سؤالاً واحداً على فهرسِ
    /// التوقيتِ وسؤالاً خفيفاً للبطاقات.
    /// </summary>
    [MySqlFact]
    public async Task TelemetryStatus_FitsTheRoundCeilingAndKeepsEveryNumber()
    {
        var empty = await MeasureStatusAsync(new RadioTelemetryOptions { IncludePending = true });
        // جدولٌ بلا عيّنةٍ بعد: لا استثناءَ ولا صفرٌ كاذبُ التوقيت.
        Assert.Equal(0L, empty.Result.StoredSamples);
        Assert.Null(empty.Result.OldestSample);
        Assert.Null(empty.Result.NewestSample);

        var first = DateTime.Now.AddDays(-3);
        await using (var ctx = new AppDbContext(_plainOptions, _secrets))
        {
            ctx.RadioMetricSamples.AddRange(new[]
            {
                new RadioMetricSample { DeviceId = _device, SampledAt = first, Outcome = "Read", IsUp = true, Source = "Telemetry" },
                new RadioMetricSample { DeviceId = _device, SampledAt = first.AddHours(9), Outcome = "Failed", IsUp = false, Source = "Telemetry" },
                new RadioMetricSample { DeviceId = _parent, SampledAt = first.AddDays(2), Outcome = "Read", IsUp = true, Source = "Telemetry" }
            });
            var knocked = await ctx.RadioDevices.FindAsync(_childA);
            knocked.TelemetryReadAt = first.AddMinutes(41);
            var rejected = await ctx.RadioDevices.FindAsync(_childB);
            rejected.Lifecycle = "Rejected";
            await ctx.SaveChangesAsync();
        }

        // ثلاثُ عيّناتٍ لا صفر: القياسُ السابقُ للعدِّ لم يمسَحْ ما بعده.
        var seeded = new RadioTelemetryOptions { IncludePending = true };
        var (rounds, counter, status) = await MeasureStatusAsync(seeded);

        Assert.Equal(3L, status.StoredSamples);
        Assert.Equal(Stamped(first), Stamped(status.OldestSample.Value));
        Assert.Equal(Stamped(first.AddDays(2)), Stamped(status.NewestSample.Value));
        // المرفوضُ لا يُجمَعُ ولو سُمِعَ بالمعلَّق: العدُّ يُطابِقُ ما ستسألُهُ الدورة.
        Assert.Equal(DeviceCount + 3, status.DevicesEligible);
        Assert.Equal(first.AddMinutes(41).Ticks / 10 * 10, Stamped(status.LastCycleAt.Value).Ticks);
        Assert.True(status.IntervalSeconds >= 30);

        Assert.True(rounds <= StatusRoundCeiling,
            $"بطاقةُ حالةِ القياسِ دفعت {rounds} رحلةً، وسقفُها {StatusRoundCeiling}."
            + Environment.NewLine + counter.DescribeReads());
    }

    // =========================================================
    // السقوفُ مقيسةٌ لا مقدَّرةٌ
    // =========================================================

    /// <summary>
    /// بطاقةٌ تفصيليةٌ واحدةٌ بعدَ جمعِ الأسماء: الجهازُ (Includeُ القالب) ← الأبُ ← الأبناءُ ←
    /// الوصلاتُ ← الأبراجُ ← اسمُ العميل. ستٌّ لا أكثر: ما كانَ Shapeُ يسألُهُ بعدَ ذلك
    /// (برجٌ وعميلٌ وأبٌ وقالبٌ ومعرّفُ قالبٍ من جديد) صارَ في اليد.
    /// </summary>
    private const int DetailRoundCeiling = 6;

    /// <summary>قائمةُ الجردِ أربعةُ أسئلةٍ بالجملةِ مهما بلغَت البطاقات: لا N+1 هنا.</summary>
    private const int ListRoundCeiling = 5;

    /// <summary>قناةُ mysql تُعيدُ ستَّ خاناتٍ من الميكروثانيةِ وتُطيلُ عُشرَها: المقارنةُ على ما يبقى.</summary>
    private static DateTime Stamped(DateTime at) => new(at.Ticks - at.Ticks % 10, at.Kind);

    /// <summary>
    /// سؤالانِ لا أكثر: مسحةٌ واحدةٌ تجمعُ أقدمَ عيّنةٍ وأحدثَها وعددها، وسؤالٌ بخمسةِ أعمدةٍ
    /// عن البطاقاتِ التي ستسألُها الدورةُ ومتى آخرُ جولةٍ عليها، وآخرُ جوابٍ بلغَ بطاقةً منها.
    /// </summary>
    private const int StatusRoundCeiling = 2;

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL radio query-budget tests.";
        }
    }
}
