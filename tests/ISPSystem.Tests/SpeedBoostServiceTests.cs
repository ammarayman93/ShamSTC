using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

public class SpeedBoostServiceTests
{
    [MySqlFact]
    public async Task CreateAsync_RollsBackRadiusAndBoostWhenVerificationFails()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();
        await database.SeedRateAsync("rollback-user", "5M/5M");
        await database.ExecuteAsync(
            "CREATE TRIGGER tamper_speed_boost_rate BEFORE INSERT ON radreply FOR EACH ROW " +
            "BEGIN " +
            "IF NEW.attribute = 'Mikrotik-Rate-Limit' AND NEW.value = '20M/20M' THEN " +
            "SET NEW.value = '21M/21M'; " +
            "END IF; " +
            "END");

        await using var context = database.CreateContext();
        var client = new Client
        {
            Username = "rollback-user",
            FullName = "Rollback Test",
            Status = "Active"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();
        var service = database.CreateService(context);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync(client.Id, "20M", 7, 0, null, null, "test"));

        Assert.Contains("قراءة التحقق", exception.Message);
        Assert.Equal(0, await context.SpeedBoosts.CountAsync());
        Assert.Equal("5M/5M", await database.ReadRateAsync("rollback-user"));
    }

    [MySqlFact]
    public async Task CreateAsync_ConcurrentPaidBoostsPreserveSharedCashBalance()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();

        await using var seed = database.CreateContext();
        var cashAccount = new Account
        {
            Code = "1101",
            Name = "Cash",
            Type = "Asset",
            IsActive = true,
            IsPostable = true
        };
        var revenueAccount = new Account
        {
            Code = "4-1-2",
            Name = "Speed Boost Revenue",
            Type = "Revenue",
            IsActive = true,
            IsPostable = true
        };
        seed.Accounts.AddRange(cashAccount, revenueAccount);
        await seed.SaveChangesAsync();
        seed.CashBoxes.Add(new CashBox
        {
            Code = "ACT",
            Name = "Activations",
            AccountId = cashAccount.Id,
            Balance = 50m,
            IsActive = true
        });
        var clients = Enumerable.Range(0, 6)
            .Select(i => new Client
            {
                Username = $"concurrent-boost-{i}",
                FullName = $"Concurrent Boost {i}",
                Status = "Active"
            })
            .ToList();
        seed.Clients.AddRange(clients);
        await seed.SaveChangesAsync();

        foreach (var client in clients)
            await database.SeedRateAsync(client.Username, "5M/5M");

        await database.ExecuteAsync(
            "CREATE TRIGGER slow_boost_invoice BEFORE INSERT ON Invoices FOR EACH ROW DO SLEEP(0.05)");
        await database.ExecuteAsync(
            "CREATE TRIGGER slow_boost_cash_movement BEFORE INSERT ON CashBoxTransactions FOR EACH ROW DO SLEEP(0.05)");

        var contexts = clients.Select(_ => database.CreateContext()).ToArray();
        try
        {
            foreach (var context in contexts)
                await context.CashBoxes.SingleAsync(b => b.Code == "ACT");

            var services = contexts.Select(database.CreateService).ToArray();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = services.Select((service, index) => Task.Run(async () =>
            {
                await start.Task;
                return await service.CreateAsync(
                    clients[index].Id, "20M", 7, 100m, null, null, "concurrent-test");
            })).ToArray();
            start.SetResult();

            var boosts = await Task.WhenAll(tasks);
            Assert.Equal(clients.Count, boosts.Length);
            Assert.All(boosts, written => Assert.Equal("Active", written.Boost.Status));
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }

        await using var verification = database.CreateContext();
        var box = await verification.CashBoxes.AsNoTracking().SingleAsync(b => b.Code == "ACT");
        Assert.Equal(650m, box.Balance);
        Assert.Equal(clients.Count, await verification.SpeedBoosts.CountAsync());
        Assert.Equal(clients.Count, await verification.Invoices.CountAsync());
        Assert.Equal(clients.Count, await verification.Payments.CountAsync());
        var movements = await verification.CashBoxTransactions.AsNoTracking()
            .OrderBy(t => t.BalanceAfter)
            .ToListAsync();
        Assert.Equal(clients.Count, movements.Count);
        Assert.Equal(
            Enumerable.Range(1, clients.Count).Select(i => 50m + (i * 100m)),
            movements.Select(t => t.BalanceAfter));
    }

    [MySqlFact]
    public async Task CreateAsync_RejectsNewBoostWhileExpiredActiveBoostAwaitsRestoration()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();
        await database.SeedRateAsync("expired-active-user", "20M/20M");

        await using var context = database.CreateContext();
        var client = new Client
        {
            Username = "expired-active-user",
            FullName = "Expired Active",
            Status = "Active"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();
        context.SpeedBoosts.Add(new SpeedBoost
        {
            ClientId = client.Id,
            Username = client.Username,
            FromRate = "5M/5M",
            ToRate = "20M/20M",
            Amount = 100m,
            StartsAt = DateTime.Now.AddDays(-7),
            ExpiresAt = DateTime.Now.AddMinutes(-5),
            Status = "Active"
        });
        await context.SaveChangesAsync();
        var service = database.CreateService(context);

        var exception = await Assert.ThrowsAsync<SpeedBoostRejectionException>(() =>
            service.CreateAsync(client.Id, "30M", 7, 100m, null, null, "test"));

        Assert.Contains("حان وقت رجوعه", exception.Message);
        Assert.Equal(1, await context.SpeedBoosts.CountAsync());
        Assert.Equal(0, await context.Invoices.CountAsync());
        Assert.Equal(0, await context.Payments.CountAsync());
        Assert.Equal(0, await context.CashBoxTransactions.CountAsync());
        Assert.Equal("20M/20M", await database.ReadRateAsync(client.Username));
    }

    [MySqlFact]
    public async Task CancelAsync_RollsBackRadiusWhenRestorationVerificationFails()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();
        await database.SeedRateAsync("restore-rollback-user", "20M/20M");
        await database.ExecuteAsync(
            "CREATE TRIGGER tamper_restore_rate BEFORE INSERT ON radreply FOR EACH ROW " +
            "BEGIN " +
            "IF NEW.attribute = 'Mikrotik-Rate-Limit' AND NEW.value = '5M/5M' THEN " +
            "SET NEW.value = '6M/6M'; " +
            "END IF; " +
            "END");

        await using var context = database.CreateContext();
        var client = new Client
        {
            Username = "restore-rollback-user",
            FullName = "Restore Rollback",
            Status = "Active"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();
        var boost = new SpeedBoost
        {
            ClientId = client.Id,
            Username = client.Username,
            FromRate = "5M/5M",
            ToRate = "20M/20M",
            StartsAt = DateTime.Now.AddDays(-1),
            ExpiresAt = DateTime.Now.AddDays(1),
            Status = "Active"
        };
        context.SpeedBoosts.Add(boost);
        await context.SaveChangesAsync();
        var service = database.CreateService(context);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CancelAsync(boost.Id, "test"));

        Assert.Contains("قراءة التحقق", exception.Message);
        Assert.Equal("20M/20M", await database.ReadRateAsync(client.Username));

        await using var verification = database.CreateContext();
        var stored = await verification.SpeedBoosts.AsNoTracking().SingleAsync();
        Assert.Equal("Active", stored.Status);
        Assert.Null(stored.EndedAt);
        Assert.Null(stored.EndedBy);
    }

    [MySqlFact]
    public async Task CancelAsync_RefusesToRestoreWhenLiveRateNoLongerMatchesBoost()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();
        await database.SeedRateAsync("rate-owner-user", "30M/30M");

        await using var context = database.CreateContext();
        var client = new Client
        {
            Username = "rate-owner-user",
            FullName = "Rate Owner",
            Status = "Active"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();
        var boost = new SpeedBoost
        {
            ClientId = client.Id,
            Username = client.Username,
            FromRate = "5M/5M",
            ToRate = "20M/20M",
            StartsAt = DateTime.Now.AddDays(-1),
            ExpiresAt = DateTime.Now.AddDays(1),
            Status = "Active"
        };
        context.SpeedBoosts.Add(boost);
        await context.SaveChangesAsync();
        var service = database.CreateService(context);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CancelAsync(boost.Id, "test"));

        Assert.Contains("يختلف عن حدّ الرفع", exception.Message);
        Assert.Equal("30M/30M", await database.ReadRateAsync(client.Username));

        await using var verification = database.CreateContext();
        var stored = await verification.SpeedBoosts.AsNoTracking().SingleAsync();
        Assert.Equal("Active", stored.Status);
        Assert.Null(stored.EndedAt);
    }

    [MySqlFact]
    public async Task ExpireDueAsync_CountsTheSessionsStillOnTheBoostedRate()
    {
        await using var database = await IsolatedMySql.CreateAsync();
        await database.CreateRadiusTableAsync();
        await database.SeedRateAsync("expired-boost-user", "20M/20M");

        await using var context = database.CreateContext();
        var client = new Client
        {
            Username = "expired-boost-user",
            FullName = "Expired Boost",
            Status = "Active"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();
        context.SpeedBoosts.Add(new SpeedBoost
        {
            ClientId = client.Id,
            Username = client.Username,
            FromRate = "5M/5M",
            ToRate = "20M/20M",
            StartsAt = DateTime.Now.AddDays(-8),
            ExpiresAt = DateTime.Now.AddDays(-1),
            Status = "Active"
        });
        await context.SaveChangesAsync();

        var service = database.CreateService(context);
        var (restored, stillOnBoost) = await service.ExpireDueAsync("test");

        // السقفُ رجعَ في radreply، ولا قناةَ إلى راوترٍ في هذا النشرِ: فالأمانةُ أن
        // تُسمِّيَ الجلسةَ «لم تُقرَأْ» لا أن تُحصِيَها خارجةً — وإلا صارَ الرجوعُ
        // نجاحاً أخضرَ ومشترِكٌ بلا فاتورةٍ على سرعةٍ مدفوعةٍ انقضتْ.
        Assert.Equal(1, restored);
        Assert.Single(stillOnBoost);
        Assert.Contains("expired-boost-user=Unknown", stillOnBoost);
        Assert.Equal("5M/5M", await database.ReadRateAsync(client.Username));

        await using var verification = database.CreateContext();
        var row = await verification.SpeedBoosts.AsNoTracking().SingleAsync();
        Assert.Equal("Expired", row.Status);
        Assert.NotNull(row.EndedAt);
    }

    private sealed class IsolatedMySql : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private IsolatedMySql(string adminConnectionString, string databaseName,
            string connectionString, DbContextOptions<AppDbContext> options, SecretProtector secrets)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            ConnectionString = connectionString;
            Options = options;
            Secrets = secrets;
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = connectionString,
                    ["ConnectionStrings:RadiusConnection"] = connectionString
                }).Build();
        }

        public string ConnectionString { get; }
        public DbContextOptions<AppDbContext> Options { get; }
        public SecretProtector Secrets { get; }
        public IConfiguration Configuration { get; }

        public static async Task<IsolatedMySql> CreateAsync()
        {
            var serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")!;
            var adminBuilder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = "" };
            var databaseName = $"shamstc_speedboost_test_{Guid.NewGuid():N}";

            await using var admin = new MySqlConnection(adminBuilder.ToString());
            await admin.OpenAsync();
            await ExecuteAsync(admin,
                $"CREATE DATABASE `{databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");

            var builder = new MySqlConnectionStringBuilder(serverConnectionString) { Database = databaseName };
            var connectionString = builder.ToString();
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
                .Options;
            var secrets = new SecretProtector(
                new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
            var database = new IsolatedMySql(
                adminBuilder.ToString(), databaseName, connectionString, options, secrets);

            try
            {
                await using var context = database.CreateContext();
                await context.Database.EnsureCreatedAsync();
                return database;
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() => new(Options, Secrets);

        public SpeedBoostService CreateService(AppDbContext context)
        {
            var branches = new BranchScopeService(
                context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor());
            var cashBoxes = new CashBoxService(
                context, new AccountingService(context), branches, NullLogger<CashBoxService>.Instance,
                new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
            var radius = new RadiusService(Configuration, NullLogger<RadiusService>.Instance);
            return new SpeedBoostService(context, radius, cashBoxes, branches);
        }

        public async Task CreateRadiusTableAsync()
        {
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                "CREATE TABLE radreply (username varchar(255) NOT NULL, attribute varchar(255) NOT NULL, " +
                "op varchar(16) NOT NULL, value text NULL, KEY username (username(32))) CHARACTER SET utf8mb4");
        }

        public async Task SeedRateAsync(string username, string rate)
        {
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                "INSERT INTO radreply (username, attribute, op, value) " +
                "VALUES (@username, 'Mikrotik-Rate-Limit', ':=', @rate)", connection);
            command.Parameters.AddWithValue("@username", username);
            command.Parameters.AddWithValue("@rate", rate);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<string?> ReadRateAsync(string username)
        {
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                "SELECT value FROM radreply WHERE username=@username AND attribute='Mikrotik-Rate-Limit'",
                connection);
            command.Parameters.AddWithValue("@username", username);
            return (await command.ExecuteScalarAsync())?.ToString();
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            await ExecuteAsync(connection, sql);
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await using var cleanup = new MySqlConnection(_adminConnectionString);
            await cleanup.OpenAsync();
            await ExecuteAsync(cleanup, $"DROP DATABASE IF EXISTS `{_databaseName}`");
        }

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL rollback test.";
        }
    }
}
