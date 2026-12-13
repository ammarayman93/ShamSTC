using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Controllers;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بوابةُ الآلاتِ التي يدفعُ إليها عاملُ السحب بصماتِ جهازِ ZKTeco. أهمُّ ما يُقاسُ هنا
/// ثلاثُ دعاوى: أنَّ الدفعةَ نفسَها لا تُسجَّلُ مرتين (فالدورةُ القادمةُ تقرأُ ما سُجِّل
/// وتُسقطُ المكرَّر)، وأنَّ بصمةَ PIN لا يطابقُ موظفاً تُحفَظُ ولا تُرمى، وأنَّ بلاغَ
/// دورةٍ فاشلةٍ يُطفئُ «متصل» ويكتبُ السببَ ولا يمحو «آخر ظهور» — فالشاشةُ تعرفُ متى
/// رُئيَ الجهازُ آخرَ مرّة، لا متى بلّغَ عنه العاملُ فقط. والمفتاحُ يُقاسُ في الوجوهِ
/// الثلاثة: مضبوطٌ صحيح، ومضبوطٌ خطأ، وغيرُ مضبوطٍ أصلاً (يُغلقُ البابَ 503).
/// </summary>
public sealed class HrIngestDedupeTests : IAsyncLifetime
{
    private const string IngestKey = "0123456789abcdef0123456789abcdef";

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public HrIngestDedupeTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_hr_ingest_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = _databaseName
        }.ToString();

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using var context = Context();
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [MySqlFact]
    public async Task SameBatchTwice_SavesOnce_AndUnmatchedPinIsKept()
    {
        var deviceId = await SeedDeviceAsync("جهازُ المكتب");
        await SeedEmployeeAsync("موظفٌ مربوطٌ", "1001");

        var batch = new[]
        {
            Punch("1001", 8, "In", "zk:1:20261212080000:0"),
            Punch("1001", 16, "Out", "zk:1:20261212160000:1"),
            Punch("9999", 9, "In", "zk:9:20261212090000:0")
        };

        var first = await IngestAsync(IngestKey, IngestKey, deviceId, batch);
        var firstData = DataOf(first);
        Assert.Equal(3, firstData.GetProperty("saved").GetInt32());
        Assert.Equal(1, firstData.GetProperty("unmatched").GetInt32());

        var second = await IngestAsync(IngestKey, IngestKey, deviceId, batch);
        var secondData = DataOf(second);
        Assert.Equal(0, secondData.GetProperty("saved").GetInt32());
        Assert.Equal(3, secondData.GetProperty("skipped").GetInt32());

        await using var context = Context();
        Assert.Equal(3, await context.AttendanceLogs.CountAsync());
        Assert.Equal(2, await context.AttendanceLogs.CountAsync(l => l.EmployeeId != null));
        Assert.Equal(1, await context.AttendanceLogs.CountAsync(l => l.EmployeeId == null));

        var device = await context.FingerprintDevices.AsNoTracking().SingleAsync(d => d.Id == deviceId);
        Assert.True(device.IsOnline);
        Assert.NotNull(device.LastSeenAt);
        Assert.Null(device.LastError);
    }

    [MySqlFact]
    public async Task WrongKey_IsRejected_AndNothingIsWritten()
    {
        var deviceId = await SeedDeviceAsync("جهازٌ محجوبٌ");

        var result = await IngestAsync(IngestKey, "ffffffffffffffffffffffffffffffff", deviceId,
            new[] { Punch("1001", 8, "In", "zk:1:20261212080000:0") });

        var denied = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, denied.StatusCode);

        await using var context = Context();
        Assert.Equal(0, await context.AttendanceLogs.CountAsync());
    }

    [MySqlFact]
    public async Task UnconfiguredKey_ClosesTheGate_With503()
    {
        var deviceId = await SeedDeviceAsync("جهازٌ بلا مفتاحٍ");

        var result = await IngestAsync("", IngestKey, deviceId,
            new[] { Punch("1001", 8, "In", "zk:1:20261212080000:0") });

        var closed = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, closed.StatusCode);

        await using var context = Context();
        Assert.Equal(0, await context.AttendanceLogs.CountAsync());
    }

    [MySqlFact]
    public async Task PunchWithoutExternalId_IsRejected()
    {
        var deviceId = await SeedDeviceAsync("جهازٌ بلا معرّفِ سجل");

        var result = await IngestAsync(IngestKey, IngestKey, deviceId,
            new[] { Punch("1001", 8, "In", externalId: null) });

        Assert.IsType<BadRequestObjectResult>(result);

        await using var context = Context();
        Assert.Equal(0, await context.AttendanceLogs.CountAsync());
    }

    [MySqlFact]
    public async Task FailedCycle_TurnsOffOnline_KeepsLastSeenAndWritesReason()
    {
        var deviceId = await SeedDeviceAsync("جهازُ الدورةِ الفاشلة");
        await IngestAsync(IngestKey, IngestKey, deviceId,
            new[] { Punch("1001", 8, "In", "zk:1:20261212080000:0") });

        DateTime? seenBefore;
        await using (var context = Context())
        {
            seenBefore = (await context.FingerprintDevices.AsNoTracking()
                .SingleAsync(d => d.Id == deviceId)).LastSeenAt;
        }
        Assert.NotNull(seenBefore);

        var controller = NewController(IngestKey, IngestKey);
        var result = await controller.ReportStatus(new IngestDeviceStatusDto
        {
            DeviceId = deviceId,
            Ok = false,
            Message = "تعذَّر الوصول إلى 10.0.0.201:4370 — الجهاز غير مرئي عبر النفق"
        });
        Assert.IsType<OkObjectResult>(result);

        await using var after = Context();
        var device = await after.FingerprintDevices.AsNoTracking().SingleAsync(d => d.Id == deviceId);
        Assert.False(device.IsOnline);
        Assert.Equal(seenBefore, device.LastSeenAt);
        Assert.Contains("10.0.0.201:4370", device.LastError);
    }

    [MySqlFact]
    public async Task DevicesList_ExposesAddressesButNeverCredentials()
    {
        await SeedDeviceAsync("جهازُ القائمة");

        await using var context = Context();
        context.FingerprintDevices.Add(new FingerprintDevice
        {
            Name = "جهازُ الدفع",
            Protocol = "Push",
            IpAddress = "10.0.0.202",
            IsActive = true
        });
        await context.SaveChangesAsync();

        var controller = NewController(IngestKey, IngestKey);
        var result = await controller.GetPullableDevices();

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.GetProperty("Data").GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.True(items[0].GetProperty("pullable").GetBoolean());
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<IActionResult> IngestAsync(string configuredKey, string providedKey,
        int deviceId, IEnumerable<PunchDto> punches)
    {
        var controller = NewController(configuredKey, providedKey);
        return await controller.IngestPunches(new SaveIngestPunchesDto
        {
            DeviceId = deviceId,
            Punches = punches.ToList()
        });
    }

    private static JsonElement DataOf(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("Data").Clone();
    }

    private HrIngestController NewController(string configuredKey, string providedKey)
    {
        var context = Context();
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var audit = new AuditService(context, http, NullLogger<AuditService>.Instance);
        var branches = new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), http);
        var cashBoxes = new CashBoxService(
            context, new AccountingService(context), branches,
            NullLogger<CashBoxService>.Instance, audit);
        var hr = new HrService(context, audit, cashBoxes);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["HrIngest:Key"] = configuredKey })
            .Build();

        var controller = new HrIngestController(context, hr, config);
        var request = new DefaultHttpContext();
        if (providedKey != null)
            request.Request.Headers[HrIngestAuth.HeaderName] = providedKey;
        controller.ControllerContext = new ControllerContext { HttpContext = request };
        return controller;
    }

    private async Task<int> SeedDeviceAsync(string name)
    {
        await using var context = Context();
        var device = new FingerprintDevice
        {
            Name = name,
            Protocol = "Pull",
            IpAddress = "10.0.0.201",
            Port = 4370,
            ApiPassword = "12345",
            IsActive = true
        };
        context.FingerprintDevices.Add(device);
        await context.SaveChangesAsync();
        return device.Id;
    }

    private async Task SeedEmployeeAsync(string name, string pin)
    {
        await using var context = Context();
        context.Employees.Add(new Employee
        {
            FullName = name,
            FingerprintPin = pin,
            HireDate = DateTime.Today,
            Status = "Active"
        });
        await context.SaveChangesAsync();
    }

    private static PunchDto Punch(string pin, int hour, string type, string? externalId) => new()
    {
        Pin = pin,
        Time = new DateTime(2026, 12, 12, hour, 0, 0),
        Type = type,
        ExternalId = externalId
    };

    private AppDbContext Context() => new(_options!, _secrets!);

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL HR ingest tests.";
        }
    }
}
