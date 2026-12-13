using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using ISPSystem.backend.Controllers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «وحّدْ مسمّى الباقةِ لأهلِ أربعِ ميغا» جملةُ مُشغِّلٍ بريئةٌ، وأثرُها على مئاتِ البطاقاتِ
/// دفعةً واحدة. القياسُ هنا على قاعدةٍ رميةٍ بمخطّطِ النشرِ: مجموعةُ السرعةِ تُقَرَأُ من
/// radreply لا من دفترِ الباقاتِ (لأنَّ تغييرَ الحِملِ من شاشةِ المشتركِ لا يلمسُ اشتراكاً)،
/// والحاكمُ هو ما تراهُ الشاشةُ لا آخرُ سطرٍ في الجدولِ، والمعاينةُ لا تحسمُ شيئاً،
/// والاسمُ وحدهُ لا يبدّلُ حِملًا حيًّا إلا بأمرٍ صريح.
/// </summary>
public sealed class PlanUnifyTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private IConfiguration _configuration = new ConfigurationBuilder().Build();

    public PlanUnifyTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_plan_unify_{Guid.NewGuid():N}";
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

        // البطاقةُ في القاعدةِ نفسِها: التوحيدُ بالسرعةِ قراءةٌ من radreply، فدونَها لا يكونُ
        // الاختبارُ قياساً للسلوكِ بل تمثيلاً على ذاكرةِ الخدمةِ.
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["ConnectionStrings:RadiusConnection"] = _connectionString,
        }).Build();

        await using (var context = Context())
        {
            await context.Database.EnsureCreatedAsync();
        }

        await ExecuteAsync(
            "CREATE TABLE radreply (id INT AUTO_INCREMENT PRIMARY KEY, username VARCHAR(255) NOT NULL, " +
            "attribute VARCHAR(64) NOT NULL, op VARCHAR(11) NOT NULL, value TEXT NULL, " +
            "KEY username (username(64))) CHARACTER SET utf8mb4");
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    // ===== مجموعةُ السرعةِ تُقاسُ من البطاقةِ =====

    [MySqlFact]
    public async Task TheSpeedGroupsAreTheCardNotTheNotebook()
    {
        await SeedRadreplyAsync("four-a@sham.net", "4M");
        await SeedRadreplyAsync("four-b@sham.net", "4M");
        await SeedRadreplyAsync("two-way@sham.net", "4M/4M");

        var payload = Payload(await Controller().SpeedGroups());
        var items = payload.GetProperty("items").EnumerateArray().ToList();

        // سطرٌ واحدٌ لكلِّ سرعةٍ عندَ الراوترِ، وعدّادُهُ كم بطاقةً تحملُها — «4M» و«4M/4M»
        // سرعتانِ منفصلتانِ ولو بدتا متقاربتينِ في القراءة.
        Assert.Equal(2, items.Count);
        Assert.Equal(1, Count(items, "4M"));
        Assert.Equal(1, Count(items, "4M/4M"));
        Assert.Equal(2, items.Single(i => i.GetProperty("speed").GetString() == "4M")
            .GetProperty("subscribers").GetInt32());
        Assert.Equal(3, payload.GetProperty("total").GetInt32());
    }

    // ===== المعاينةُ قرارُ قراءةٍ لا قرارُ كتابةٍ =====

    [MySqlFact]
    public async Task APreviewWritesNeitherTheLedgerNorTheCard()
    {
        var oldPlan = await SeedPlanAsync("باقةٌ قديمةٌ", "4M");
        var target = await SeedPlanAsync("أربعُ ميغا (موحَّدةٌ)", "4M");
        var client = await SeedClientAsync("preview-man", oldPlan.Id, "4M");

        var payload = Payload(await Controller().UnifyClients(target.Id,
            new PlansController.UnifyPlanDto { Speed = "4M" }));

        Assert.Equal(1, payload.GetProperty("matched").GetInt32());
        Assert.Equal(1, payload.GetProperty("willChange").GetInt32());
        Assert.Equal(0, payload.GetProperty("changed").GetInt32());
        Assert.Equal(oldPlan.Id, await PlanOfAsync(client.Id));
        Assert.Equal("4M", await RateOfAsync(client.Username!));
    }

    // ===== الاشتراكُ الحاكمُ وحدَهُ يبرحُ باقتَهُ =====

    [MySqlFact]
    public async Task UnifyingRelabelsTheGoverningSubscriptionAndKeepsTheHistory()
    {
        var deadPlan = await SeedPlanAsync("باقةُ عامٍ رحلَ", "2M");
        var livePlan = await SeedPlanAsync("باقةٌ حيّةٌ", "4M");
        var target = await SeedPlanAsync("أهلُ أربعِ ميغا", "4M");

        var client = await SeedClientAsync("two-rows", livePlan.Id, "4M");
        await using (var context = Context())
        {
            context.Subscriptions.Add(new Subscription
            {
                ClientId = client.Id,
                PlanId = deadPlan.Id,
                StartDate = DateTime.Now.AddDays(-400),
                EndDate = DateTime.Now.AddDays(-370),
                IsActive = false,
                Status = "Expired",
                PaidAmount = 0m,
                RenewedAt = DateTime.Now.AddDays(-400)
            });
            await context.SaveChangesAsync();
        }

        var payload = Payload(await Controller().UnifyClients(target.Id,
            new PlansController.UnifyPlanDto { ClientIds = new List<int> { client.Id }, Preview = false }));

        Assert.Equal(1, payload.GetProperty("changed").GetInt32());
        Assert.Equal(target.Id, await PlanOfAsync(client.Id));

        // سطرُ التاريخِ حيثُ هو: لو أُعيدَتِ البطاقةُ القديمةُ إلى باقةِ اليومِ لصارَ ما
        // قبضَهُ المحاسبُ قبلَ سنةٍ يقرؤُهُ شاشةُ الباقةِ فيُحسَبُ مرّتين.
        await using var check = Context();
        var expired = await check.Subscriptions.SingleAsync(s => s.ClientId == client.Id && !s.IsActive);
        Assert.Equal(deadPlan.Id, expired.PlanId);
    }

    // ===== التسميةُ لا تلمسُ الحِملَ، والدفعُ أمرٌ صريحٌ =====

    [MySqlFact]
    public async Task NamingAloneLeavesTheLiveLoadAlone()
    {
        var oldPlan = await SeedPlanAsync("باقةٌ بلا اسمٍ موحَّدٍ", "10M");
        var target = await SeedPlanAsync("أربعُ ميغا (موحَّدةٌ)", "4M");
        var client = await SeedClientAsync("stay-put", oldPlan.Id, "8M");

        await Controller().UnifyClients(target.Id, new PlansController.UnifyPlanDto
        {
            ClientIds = new List<int> { client.Id }, Preview = false
        });

        Assert.Equal("8M", await RateOfAsync(client.Username!));
    }

    [MySqlFact]
    public async Task AnOrderedPushRewritesEveryCardToThePlanSpeed()
    {
        var oldPlan = await SeedPlanAsync("باقاتٌ متفرّقةٌ", "10M");
        var target = await SeedPlanAsync("ستٌّ ميغا", "6M");
        var first = await SeedClientAsync("push-one", oldPlan.Id, "4M");
        var second = await SeedClientAsync("push-two", oldPlan.Id, "10M");

        var payload = Payload(await Controller().UnifyClients(target.Id, new PlansController.UnifyPlanDto
        {
            ClientIds = new List<int> { first.Id, second.Id }, Preview = false, PushRadius = true
        }));

        Assert.Equal(2, payload.GetProperty("changed").GetInt32());
        var written = RadiusService.NormalizeRateOrThrow("6M");
        Assert.Equal(written, await RateOfAsync(first.Username!));
        Assert.Equal(written, await RateOfAsync(second.Username!));
    }

    [MySqlFact]
    public async Task APlanWithNoWrittenSpeedRefusesToPushABlank()
    {
        var oldPlan = await SeedPlanAsync("باقةٌ قديمةٌ", "4M");
        var nameless = await SeedPlanAsync("باقةٌ بسرعةٍ منسيّةٍ", "");
        var client = await SeedClientAsync("no-speed", oldPlan.Id, "4M");

        var result = await Controller().UnifyClients(nameless.Id, new PlansController.UnifyPlanDto
        {
            ClientIds = new List<int> { client.Id }, Preview = false, PushRadius = true
        });

        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(result);
        Assert.Equal("4M", await RateOfAsync(client.Username!));
    }

    // ===== بطاقةٌ في الراديوسِ لا صاحبَ لها في الدفترِ =====

    [MySqlFact]
    public async Task ARealmlessCardStillFindsItsClientInTheLedger()
    {
        var oldPlan = await SeedPlanAsync("باقةٌ قديمةٌ", "4M");
        var target = await SeedPlanAsync("أربعُ ميغا (موحَّدةٌ)", "4M");
        var client = await SeedClientAsync("realmless", oldPlan.Id, "4M");

        // البطاقةُ كُتِبَت مجرَّدةً من realm كما يكتبُها بعضُ الراوتراتِ، والدفترُ يحملُ
        // الاسمَ كاملًا: من قابلَ الحرفينِ فقط قالَ «لا أحدَ على أربعِ ميغا» وأطفأَ الشاشةَ.
        await ClearRatesAsync(client.Username!);
        await SeedRadreplyAsync(RadiusService.IdentityKey(client.Username!), "4M");

        var payload = Payload(await Controller().UnifyClients(target.Id,
            new PlansController.UnifyPlanDto { Speed = "4M" }));

        Assert.Equal(1, payload.GetProperty("matched").GetInt32());
    }

    [MySqlFact]
    public async Task CardsWithNoLedgerOwnerAreReportedAsZeroNotGuessed()
    {
        var target = await SeedPlanAsync("أربعُ ميغا (موحَّدةٌ)", "4M");
        await SeedRadreplyAsync("ghost-card@sham.net", "4M");

        var payload = Payload(await Controller().UnifyClients(target.Id,
            new PlansController.UnifyPlanDto { Speed = "4M" }));

        Assert.Equal(0, payload.GetProperty("matched").GetInt32());
        Assert.Equal(0, payload.GetProperty("willChange").GetInt32());
    }

    // ===== العتادُ =====

    private AppDbContext Context() => new(_options!, _secrets!);

    private PlansController Controller()
    {
        var context = Context();
        return new PlansController(context,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            new RadiusService(_configuration, NullLogger<RadiusService>.Instance));
    }

    private async Task<Plan> SeedPlanAsync(string name, string speed)
    {
        await using var context = Context();
        var plan = new Plan
        {
            Name = name,
            Speed = speed,
            Price = 100_000m,
            DurationDays = 30,
            IsActive = true
        };
        context.Plans.Add(plan);
        await context.SaveChangesAsync();
        return plan;
    }

    private async Task<Client> SeedClientAsync(string tag, int planId, string rate)
    {
        await using var context = Context();
        var username = $"{tag}-{Guid.NewGuid():N}"[..20] + "@sham.net";
        var client = new Client
        {
            Username = username,
            FullName = "مشترَكُ التوحيدِ",
            Phone = "0900000007",
            Status = "Active",
            PaymentStatus = "Paid"
        };
        context.Clients.Add(client);
        await context.SaveChangesAsync();

        context.Subscriptions.Add(new Subscription
        {
            ClientId = client.Id,
            PlanId = planId,
            StartDate = DateTime.Now.AddDays(-10),
            EndDate = DateTime.Now.AddDays(20),
            IsActive = true,
            Status = "Active",
            PaidAmount = 0m,
            RenewedAt = DateTime.Now.AddDays(-10)
        });
        await context.SaveChangesAsync();

        await SeedRadreplyAsync(username, rate);
        return client;
    }

    private async Task SeedRadreplyAsync(string username, string rate)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using (var clear = new MySqlCommand(
            "DELETE FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit'", connection))
        {
            clear.Parameters.AddWithValue("@u", username);
            await clear.ExecuteNonQueryAsync();
        }
        await using var insert = new MySqlCommand(
            "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@v)", connection);
        insert.Parameters.AddWithValue("@u", username);
        insert.Parameters.AddWithValue("@v", rate);
        await insert.ExecuteNonQueryAsync();
    }

    private async Task ClearRatesAsync(string username)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var cmd = new MySqlCommand(
            "DELETE FROM radreply WHERE username=@u OR username=@k", connection);
        cmd.Parameters.AddWithValue("@u", username);
        cmd.Parameters.AddWithValue("@k", RadiusService.IdentityKey(username));
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<int> PlanOfAsync(int clientId)
    {
        await using var context = Context();
        return await context.Subscriptions
            .Where(s => s.ClientId == clientId)
            .OrderByDescending(s => s.IsActive).ThenByDescending(s => s.EndDate)
            .Select(s => s.PlanId).FirstAsync();
    }

    private async Task<string?> RateOfAsync(string username)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var cmd = new MySqlCommand(
            "SELECT value FROM radreply WHERE username=@u AND attribute='Mikrotik-Rate-Limit' LIMIT 1", connection);
        cmd.Parameters.AddWithValue("@u", username);
        var value = await cmd.ExecuteScalarAsync();
        return value as string;
    }

    // الجسمُ مجهولُ الشكلِ فيُقَرَأُ كما يقرؤُهُ المتصفّحُ من JSON: الاختبارُ على أسماءِ
    // الحقولِ يحمي الرقمَ الذي تراهُ الشاشةُ، لا على أشكالِ الكودِ.
    private static JsonElement Payload(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(envelope.Success, envelope.Message);
        return JsonSerializer.SerializeToElement(envelope.Data);
    }

    private static int Count(List<JsonElement> items, string speed) =>
        items.Count(i => i.GetProperty("speed").GetString() == speed);

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var cmd = new MySqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: التوحيدُ قياسٌ على بطاقةٍ وقاعدةٍ رميةٍ معاً.";
        }
    }
}
