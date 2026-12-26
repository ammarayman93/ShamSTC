using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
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
/// «غيِّرْ سرعةَ العميلِ» جملةُ نافذةٍ، وأثرُها ثلاثةُ دفاترَ لا دفترٌ واحدٌ: البطاقةُ في
/// radreply، والباقةُ في الاشتراكِ، والجلسةُ الحيّةُ في الراوترِ. الذي كانَ يكتبُ الأولَى
/// وحدَها يُصدِّقُهُ الموظفُ أخضرَ على الشاشةِ، ثم يعودُ كلُّ تحصيلٍ أو تجديدٍ ويقرأُ
/// سرعةَ الباقةِ القديمةِ من الدفترِ فيُنزلُ السقفَ الذي رَفَعَهُ للتوِّ — فتصيرُ اللوحةُ
/// هي التي كذبتْ. لذلكَ يُقاسُ هنا ثلاثتُها: الحدُّ المكتوبُ، ورقمُ الباقةِ في البطاقةِ،
/// وتاريخُ الانتهاءِ الذي لا يمسُّهُ أحدٌ لأنَّ الإجراءَ سقفٌ لا فاتورةٌ.
/// والبابُ مغلقٌ أمامَ النافذةِ: رفعُ السقفِ قرارُ إدارةٍ، والموظفُ الذي يبيعُ رفعاً
/// مدفوعاً لهُ بابُهُ الخاصُّ (speed-boost) بسندِهِ ومحاسبَتِهِ.
/// </summary>
public sealed class ClientSpeedPlanTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private IConfiguration _configuration = new ConfigurationBuilder().Build();

    public ClientSpeedPlanTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_speed_plan_{Guid.NewGuid():N}";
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

        // البطاقةُ في القاعدةِ نفسِها: بلا radreply لا يكونُ الحكمُ على السقفِ الحيِّ
        // قياساً بل تمثيلاً على ذاكرةِ الخدمةِ.
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["ConnectionStrings:RadiusConnection"] = _connectionString,
            // لا راوترَ في هذهِ الجولةِ: الفصلُ عن قائمةٍ لا تُقرَأُ يُصنَّفُ «لم تُقرَأْ»،
            // والاختبارُ هنا عن الدفترِ والبطاقةِ لا عن قطعِ اتصالِ أحدٍ.
            ["MikroTik:Enabled"] = "false",
            ["MikroTik:Ip"] = "127.0.0.1",
            ["MikroTik:User"] = "proof",
            ["MikroTik:Pass"] = "proof-only",
            ["MikroTik:ApiPort"] = "8728",
            ["MikroTik:Timeout"] = "1000",
            ["MikroTik:ConnectTimeout"] = "500",
            ["MikroTik:Attempts"] = "1",
            ["MikroTik:FailThreshold"] = "50",
            ["MikroTik:ServerMode"] = "PPPoE",
        }).Build();

        await using (var context = NewContext())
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

    // ===== السرعةُ باقةٌ لا قلمٌ =====

    [MySqlFact]
    public async Task ARateChangeMovesTheCardWithThePlanAndKeepsTheDatesAlone()
    {
        var oldPlan = await SeedPlanAsync("أربعُ ميغا", "4M");
        var newPlan = await SeedPlanAsync("عشرونَ ميغا", "20M/5M");
        var ends = new DateTime(2026, 6, 1, 12, 0, 0);
        var client = await SeedClientAsync("رافعُ السقفِ", oldPlan.Id, ends);
        await SeedRadreplyAsync(client.Username!, "4M/4M");

        var payload = Payload(await Controller().UpdateSpeed(client.Id,
            new UpdateSpeedDto { PlanId = newPlan.Id }));

        // الحدُّ الذي يراهُ الراوترُ عندَ أولِ اتصالٍ بعدَ اليومِ، لا ما كتبتْهُ اليدُ حرّاً.
        Assert.Equal("20M/5M", payload.GetProperty("appliedRate").GetString());
        Assert.Equal(newPlan.Id, payload.GetProperty("planId").GetInt32());
        Assert.Equal("عشرونَ ميغا", payload.GetProperty("planName").GetString());
        Assert.True(payload.GetProperty("planRelabeled").GetBoolean());

        await using (var connection = new MySqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            Assert.Equal("20M/5M", await ScalarAsync(connection,
                "SELECT value FROM radreply WHERE attribute='Mikrotik-Rate-Limit' LIMIT 1"));
            // سطرٌ واحدٌ للسقفِ: DELETE ثم INSERT لا UPDATE — وإلا قرأَ الراوترُ أولَ سطرٍ
            // وبقِيَ الثاني شاهداً على حدٍّ غادرَهُ المشتركُ.
            Assert.Equal("1", await ScalarAsync(connection,
                "SELECT COUNT(*) FROM radreply WHERE attribute='Mikrotik-Rate-Limit'"));
        }

        await using var db = NewContext();
        var sub = await db.Subscriptions.AsNoTracking().SingleAsync(s => s.ClientId == client.Id);
        Assert.Equal(newPlan.Id, sub.PlanId);
        // الإجراءُ سقفٌ لا فاتورةٌ: لا تجديدٌ ولا مدٌّ ليومٍ ولا إعادةُ حسابِ مبلغٍ مقبوضٍ.
        Assert.Equal(ends, sub.EndDate);
        Assert.Equal(1_000m, sub.PaidAmount);
        Assert.Equal("Active", sub.Status);
    }

    [MySqlFact]
    public async Task ANumberWithoutAPlanIsRefusedBeforeAnythingMoves()
    {
        var oldPlan = await SeedPlanAsync("أربعُ ميغا", "4M");
        var client = await SeedClientAsync("بلا باقةٍ", oldPlan.Id, new DateTime(2026, 6, 1));
        await SeedRadreplyAsync(client.Username!, "4M/4M");

        // جسدٌ قديمٌ بالمعنى نفسِهِ («سرعةٌ حرّةٌ») صارَ مرفوضاً: لو قَبِلَ البابُ الرقمَ
        // لقالَ «تمَّ» وكتبَ سقفاً لا باقةَ لهُ، ثم محاهُ أولُ تحصيلٍ.
        var result = await Controller().UpdateSpeed(client.Id, new UpdateSpeedDto());
        var failure = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("اخترْ باقةً", FailureMessage(failure));

        await using (var connection = new MySqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            Assert.Equal("4M/4M", await ScalarAsync(connection,
                "SELECT value FROM radreply WHERE attribute='Mikrotik-Rate-Limit' LIMIT 1"));
        }
        await using var db = NewContext();
        Assert.Equal(oldPlan.Id, (await db.Subscriptions.AsNoTracking()
            .SingleAsync(s => s.ClientId == client.Id)).PlanId);
    }

    [MySqlFact]
    public async Task APlanThatIsNotInTheNotebookRefusesAndNamesItself()
    {
        var oldPlan = await SeedPlanAsync("أربعُ ميغا", "4M");
        var client = await SeedClientAsync("باقةٌ وهميةٌ", oldPlan.Id, new DateTime(2026, 6, 1));
        await SeedRadreplyAsync(client.Username!, "4M/4M");

        var failure = Assert.IsType<BadRequestObjectResult>(await Controller().UpdateSpeed(
            client.Id, new UpdateSpeedDto { PlanId = 987_654 }));
        Assert.Contains("لا باقةَ برقمِ", FailureMessage(failure));

        await using (var connection = new MySqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            Assert.Equal("4M/4M", await ScalarAsync(connection,
                "SELECT value FROM radreply WHERE attribute='Mikrotik-Rate-Limit' LIMIT 1"));
        }
    }

    [MySqlFact]
    public async Task APlanWithNoWrittenSpeedRefusesToPushABlank()
    {
        var oldPlan = await SeedPlanAsync("أربعُ ميغا", "4M");
        var mutePlan = await SeedPlanAsync("باقةٌ مهملةٌ", "");
        var client = await SeedClientAsync("بلا سرعةٍ", oldPlan.Id, new DateTime(2026, 6, 1));
        await SeedRadreplyAsync(client.Username!, "4M/4M");

        // سطرٌ فارغٌ في radreply بابٌ مفتوحٌ لا سقفٌ: الرفضُ هنا أصدقُ من «تمَّ».
        var failure = Assert.IsType<BadRequestObjectResult>(await Controller().UpdateSpeed(
            client.Id, new UpdateSpeedDto { PlanId = mutePlan.Id }));
        Assert.Contains("بلا سرعةٍ مكتوبةٍ", FailureMessage(failure));

        await using (var connection = new MySqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            Assert.Equal("4M/4M", await ScalarAsync(connection,
                "SELECT value FROM radreply WHERE attribute='Mikrotik-Rate-Limit' LIMIT 1"));
        }
        await using var db = NewContext();
        Assert.Equal(oldPlan.Id, (await db.Subscriptions.AsNoTracking()
            .SingleAsync(s => s.ClientId == client.Id)).PlanId);
    }

    // ===== البابُ =====

    [Fact]
    public void SpeedChangeIsAnAdminDoorNotADeskOne()
    {
        var action = typeof(ClientsController)
            .GetMethod(nameof(ClientsController.UpdateSpeed))!;

        // الموظفُ الذي كانَ على قائمةِ الأدوارِ غادرَها: بقيَ سطرٌ واحدٌ باسمِ الإدارةِ،
        // فالحواجزُ في الكودِ تُقَرَأُ ولا تُفترَضُ.
        var roles = action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Select(a => a.Roles).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        Assert.Contains("Admin", roles);
        Assert.DoesNotContain(roles, r => r.Split(',').Contains("Employee", StringComparer.OrdinalIgnoreCase));

        // الرمزُ معلنٌ في الكتالوجِ (PermissionSeed.cs)، فالبابُ مزدوجٌ: دورٌ وصلاحيةٌ.
        Assert.Contains("clients.speed", action.GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .SelectMany(permCodes));
    }

    // ===== العتادُ =====

    /// <summary>الرموزُ خاصّةٌ بلا عامِلٍ عامٍّ، فتُقرَأُ بالانعكاسِ لا بالمِناداةِ.</summary>
    private static IEnumerable<string> permCodes(HasPermissionAttribute attribute) =>
        (string[])typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(attribute)!;

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private ClientsController Controller()
    {
        var context = NewContext();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var branches = new BranchScopeService(context, cache, new HttpContextAccessor());
        // بلا هويّةِ موظفٍ يبقى محورُ الفاعلِ واسعاً: المُختبَرُ هنا الباقةُ والسرعةُ.
        var actors = new ActorScopeService(branches, new PermissionService(context, cache));
        var radius = new RadiusService(_configuration, NullLogger<RadiusService>.Instance);
        var mikroTik = new MikroTikService(
            _configuration,
            NullLogger<MikroTikService>.Instance,
            context,
            cache,
            new RouterCircuitBreaker(_configuration, NullLogger<RouterCircuitBreaker>.Instance));

        // بلا هويّةِ موظفٍ يكونُ النطاقُ واسعاً: الحارسُ هنا على الدفترِ والبطاقةِ،
        // وحارسُ المركزِ لهُ اختبارُهُ، وحارسُ الدورِ فوقَ هذا البابِ بالانعكاسِ.
        return new ClientsController(
            null!,
            context,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            radius,
            new SubscriptionService(context, actors),
            null!,
            mikroTik,
            null!,
            null!,
            branches,
            null!,
            null!,
            NullLogger<ClientsController>.Instance);
    }

    private async Task<Plan> SeedPlanAsync(string name, string speed)
    {
        await using var db = NewContext();
        var plan = new Plan
        {
            Name = name,
            Speed = speed,
            Price = 100_000m,
            DurationDays = 30,
            IsActive = true
        };
        db.Plans.Add(plan);
        await db.SaveChangesAsync();
        return plan;
    }

    private async Task<Client> SeedClientAsync(string tag, int planId, DateTime end)
    {
        await using var db = NewContext();
        var client = new Client
        {
            Username = $"{tag}-{Guid.NewGuid():N}"[..20] + "@sham.net",
            FullName = "مشترَكُ السرعةِ",
            Phone = "0900000007",
            Status = "Active",
            PaymentStatus = "Paid",
            CreatedAt = DateTime.Now,
        };
        db.Clients.Add(client);
        // المفتاحُ المولَّدُ لا يُعرَفُ قبلَ الكتابة، فدفعةٌ واحدةٌ تحملُ العميلَ واشتراكَهُ
        // تتركُ في الاشتراكِ صفراً لا عميلَ به.
        await db.SaveChangesAsync();
        db.Subscriptions.Add(new Subscription
        {
            ClientId = client.Id,
            PlanId = planId,
            StartDate = end.AddDays(-30),
            EndDate = end,
            IsActive = true,
            Status = "Active",
            PaidAmount = 1_000m,
        });
        await db.SaveChangesAsync();
        return client;
    }

    private async Task SeedRadreplyAsync(string username, string rate)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "INSERT INTO radreply (username, attribute, op, value) VALUES (@u,'Mikrotik-Rate-Limit',':=',@s)",
            connection);
        command.Parameters.AddWithValue("@u", username);
        command.Parameters.AddWithValue("@s", rate);
        await command.ExecuteNonQueryAsync();
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value?.ToString() ?? "";
    }

    private static JsonElement Payload(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(body.Success, JsonSerializer.Serialize(body));
        return JsonSerializer.SerializeToElement(body.Data);
    }

    private static string FailureMessage(BadRequestObjectResult failure) =>
        Assert.IsType<ApiResponse<string>>(failure.Value).Message;

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: تغييرُ السرعةِ قياسٌ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
