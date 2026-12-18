using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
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
/// جمعاتُ الراحةِ الأسبوعية: تُمنَحُ «حاضر» لكلِّ موظفٍ نشطٍ من تاريخِ تعيينه،
/// وتتخطّى كلَّ يومٍ له سجلٌ سابقٌ أو بصمة، وتعودُ صفراً في الدورةِ الثانية.
/// </summary>
public sealed class HrFridayGrantTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public HrFridayGrantTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_hr_friday_{Guid.NewGuid():N}";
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
    public async Task ActiveEmployees_GetEveryFriday_SkippingExistingAndPunchedDays()
    {
        var a = await SeedEmployeeAsync("أحمد", new DateTime(2026, 11, 30), "Active");
        var b = await SeedEmployeeAsync("باسم", new DateTime(2026, 12, 10), "Active");
        var c = await SeedEmployeeAsync("خالد", new DateTime(2026, 12, 1), "Inactive");

        await using (var seed = Context())
        {
            seed.AttendanceRecords.Add(new AttendanceRecord
            {
                EmployeeId = a, CheckDate = new DateTime(2026, 12, 4),
                Status = "Present", Source = "Manual",
                FirstCheckIn = new DateTime(2026, 12, 4, 8, 0, 0),
                Notes = "راحة أسبوعية مدفوعة — الجمعة", CreatedAt = DateTime.Now
            });
            seed.AttendanceLogs.Add(new AttendanceLog
            {
                EmployeeId = b, Pin = "1002", PunchTime = new DateTime(2026, 12, 11, 9, 0, 0),
                PunchType = "In", SourceLogId = "zk:2:20261211090000:0", IsProcessed = true
            });
            await seed.SaveChangesAsync();
        }

        await using (var context = Context())
        {
            var hr = NewHr(context);
            var (created, employees) = await hr.EnsurePaidFridaysAsync(new DateTime(2026, 12, 13));
            Assert.Equal(1, created);
            Assert.Equal(2, employees);
        }

        await using (var verify = Context())
        {
            var friday = await verify.AttendanceRecords.AsNoTracking()
                .SingleAsync(r => r.EmployeeId == a && r.CheckDate == new DateTime(2026, 12, 11));
            Assert.Equal("Present", friday.Status);
            Assert.Equal("Friday", friday.Source);
            Assert.Equal(new DateTime(2026, 12, 11, 8, 0, 0), friday.FirstCheckIn);
            Assert.Null(friday.LastCheckOut);
            Assert.Equal(0, friday.WorkedMinutes);
            Assert.Contains("راحة أسبوعية مدفوعة", friday.Notes);

            Assert.False(await verify.AttendanceRecords.AsNoTracking()
                .AnyAsync(r => r.EmployeeId == b));
            Assert.False(await verify.AttendanceRecords.AsNoTracking()
                .AnyAsync(r => r.EmployeeId == c));

            Assert.True(await verify.AuditLogs.AsNoTracking()
                .AnyAsync(l => l.Action == "FridayGrant"));
        }
    }

    [MySqlFact]
    public async Task SecondRun_CreatesNothing()
    {
        await SeedEmployeeAsync("سامر", new DateTime(2026, 12, 1), "Active");

        await using (var context = Context())
        {
            var (first, _) = await NewHr(context).EnsurePaidFridaysAsync(new DateTime(2026, 12, 18));
            Assert.Equal(3, first);
        }

        await using (var context = Context())
        {
            var (second, _) = await NewHr(context).EnsurePaidFridaysAsync(new DateTime(2026, 12, 18));
            Assert.Equal(0, second);
            Assert.Equal(3, await context.AttendanceRecords.CountAsync());
        }
    }

    [MySqlFact]
    public async Task NextFriday_IsGranted_AndDraftPayrollRecomputed()
    {
        var employeeId = await SeedEmployeeAsync("ليلى", new DateTime(2026, 12, 1), "Active");

        int runId;
        await using (var seed = Context())
        {
            var run = new PayrollRun { Year = 2026, Month = 12, Status = "Draft", Currency = "USD" };
            seed.PayrollRuns.Add(run);
            await seed.SaveChangesAsync();
            runId = run.Id;

            seed.PayrollItems.Add(new PayrollItem
            {
                PayrollRunId = runId, EmployeeId = employeeId,
                BaseSalary = 300m, Net = 300m
            });
            await seed.SaveChangesAsync();
        }

        await using (var context = Context())
        {
            var (created, _) = await NewHr(context).EnsurePaidFridaysAsync(new DateTime(2026, 12, 18));
            Assert.Equal(3, created);

            Assert.True(await context.AttendanceRecords.AsNoTracking()
                .AnyAsync(r => r.EmployeeId == employeeId
                               && r.CheckDate == new DateTime(2026, 12, 18)
                               && r.Source == "Friday"));
        }

        await using (var verify = Context())
        {
            var item = await verify.PayrollItems.AsNoTracking().SingleAsync(i => i.PayrollRunId == runId);
            Assert.Equal(3, item.PresentDays);
        }
    }

    private HrService NewHr(AppDbContext context)
    {
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var audit = new AuditService(context, http, NullLogger<AuditService>.Instance);
        var branches = new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), http);
        var cashBoxes = new CashBoxService(
            context, new AccountingService(context), branches,
            NullLogger<CashBoxService>.Instance, audit);
        return new HrService(context, audit, cashBoxes);
    }

    private async Task<int> SeedEmployeeAsync(string name, DateTime hireDate, string status)
    {
        await using var context = Context();
        var employee = new Employee { FullName = name, HireDate = hireDate, Status = status };
        context.Employees.Add(employee);
        await context.SaveChangesAsync();
        return employee.Id;
    }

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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL Friday-grant tests.";
        }
    }
}
