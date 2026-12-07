using System;
using System.IO;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.backend.Controllers;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// البطاقةُ التي تُفتحُ لتصحّحَ سعراً ثمَّ تُغلَقُ تظنُّ أنَّ لا شيءَ تغيّر، فتُرسلُ ما في
/// خانتِها فقط. كانَ الخادمُ يكتبُ «كما جاءَ» حرفيّاً: الوصفُ الذي كتَبَهُ موظفٌ أو استيرادٌ
/// يُمحى بمجرّدِ فتحِ بطاقةِ الباقةِ، والرقمُ التسلسليُّ الذي تثبُتُ بهِ كفالةٌ يذهبُ معَ
/// حفظِ المادة، والمقعدُ الذي تُرتَّبُ عليهِ الباقاتُ يسقطُ إلى آخرِ القائمةِ لأنَّ صفرَها
/// «لم يُرسَل» لا «رتبةٌ صفر». والحُكمُ في الاشتراكِ لا يُقسَمُ نصفينِ: علَمٌ يقولُ «عامِلٌ»
/// وحالةٌ تقولُ «منتهٍ» تعني شاشةً تفرحُ وأخرى تعدُّ المشتركَ من رحلِ الأحياء.
/// كلُّ قياسٍ هنا على قاعدةٍ رميةٍ: الحقلُ الغائبُ يُترَكُ حيثُ هو، والفراغُ الصريحُ وحدهُ
/// طلبُ مسحٍ — والاثنانِ يُقاسانِ لا يُفترَضَان.
/// </summary>
public sealed class AbsentFieldSaveTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public AbsentFieldSaveTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_absent_field_{Guid.NewGuid():N}";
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
    public async Task PlanCardThatSendsNoDescription_KeepsTheWrittenExplanation()
    {
        var id = await AddPlanAsync("باقَةٌ مشروحةٌ",
            "شرحٌ كتَبَهُ استيرادُ radius.sy — لا تملكُ البطاقةُ حقَّ مسحِهِ", sortOrder: 3);

        var result = await Plans().Update(id, new Plan
        {
            Name = "باقَةٌ مشروحةٌ",
            Speed = "20M",
            Price = 90_000m,
            DurationDays = 30,
            IsActive = true,
            // الوصفُ غائبٌ لأنَّ بطاقةَ الباقةِ لا تعرضُهُ أصلاً، وترتيبُها صفرٌ لأنَّ
            // الشاشةَ لا تحسبُهُ: الاثنانِ «لم يُرسَلا» لا «امسحاهُ».
            Description = null,
            SortOrder = 0
        });

        Assert.IsType<OkObjectResult>(result);
        var plan = await ReadPlanAsync(id);
        Assert.Equal("شرحٌ كتَبَهُ استيرادُ radius.sy — لا تملكُ البطاقةُ حقَّ مسحِهِ", plan.Description);
        Assert.Equal(3, plan.SortOrder);
        Assert.Equal(90_000m, plan.Price);
    }

    [MySqlFact]
    public async Task PlanCardThatClearsDescriptionOnPurpose_IsHeard()
    {
        var id = await AddPlanAsync("باقَةٌ صافيةٌ", "شرحٌ أرادَ موظفٌ مسحَهُ", sortOrder: 2);

        await Plans().Update(id, new Plan
        {
            Name = "باقَةٌ صافيةٌ",
            Speed = "16M",
            Price = 50_000m,
            DurationDays = 30,
            IsActive = true,
            Description = "",
            SortOrder = 0
        });

        var kept = await ReadPlanAsync(id);
        Assert.Equal("", kept.Description ?? "");
    }

    [MySqlFact]
    public async Task MaterialCardThatSendsNoSerial_KeepsTheFactoryNumber()
    {
        var (context, productId) = await AddProductAsync("راوتر", "SN-8899-AA");
        await using (context.ConfigureAwait(false))
        {
            var services = Materials(context);
            var dto = new UpdateMaterialDto
            {
                Name = "راوتر معدَّلُ الاسمِ",
                Unit = "قطعة",
                // بطاقةُ المادةِ في الواجهةِ لا تُعرضُ الرقمَ التسلسليَّ، فما لا يُرسَلُ
                // كانَ يُمحى عندَ كلِّ تصحيحِ اسمٍ — ويذهبُ معَهُ رقمُ الكفالةِ.
                SerialNumber = null
            };

            await services.Update(productId, dto);
        }

        await using var read = Context();
        var product = await read.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        Assert.Equal("SN-8899-AA", product.SerialNumber);
        Assert.Equal("راوتر معدَّلُ الاسمِ", product.Name);
    }

    [MySqlFact]
    public async Task MaterialCardThatClearsSerialOnPurpose_IsHeard()
    {
        var (context, productId) = await AddProductAsync("راوتر", "SN-77-BB");
        await using (context.ConfigureAwait(false))
        {
            await Materials(context).Update(productId, new UpdateMaterialDto
            {
                Name = "راوتر",
                Unit = "قطعة",
                SerialNumber = ""
            });
        }

        await using var read = Context();
        var product = await read.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        Assert.True(string.IsNullOrEmpty(product.SerialNumber));
    }

    [MySqlFact]
    public async Task SubscriptionUpdate_WritesTheVerdictTogetherWithTheFlag()
    {
        int clientId, planId, subscriptionId;
        await using (var context = Context())
        {
            var client = new Client { Username = "sub-flag@sham.net", FullName = "أحمد", Phone = "0900000000" };
            context.Clients.Add(client);
            var plan = new Plan { Name = "باقَةٌ حيَّةٌ", Speed = "20M", Price = 1m, DurationDays = 30, IsActive = true };
            context.Plans.Add(plan);
            await context.SaveChangesAsync();
            clientId = client.Id;
            planId = plan.Id;

            var dying = new Subscription
            {
                ClientId = clientId,
                PlanId = planId,
                StartDate = DateTime.Now.AddMonths(-2),
                EndDate = DateTime.Now.AddDays(-20),
                IsActive = false,
                Status = "Expired",
                QuotaUsedBytes = 123_456_789L,
                QuotaCutAt = DateTime.Now.AddDays(-9),
                QuotaCheckedAt = DateTime.Now.AddHours(-3)
            };
            context.Subscriptions.Add(dying);
            await context.SaveChangesAsync();
            subscriptionId = dying.Id;
        }

        await using (var context = Context())
        {
            var updated = await new SubscriptionService(context)
                .Update(subscriptionId, new UpdateSubscriptionDto { UserId = clientId, PlanId = planId, Days = 30 });
            Assert.NotNull(updated);
        }

        await using (var context = Context())
        {
            var sub = await context.Subscriptions.AsNoTracking().SingleAsync(s => s.Id == subscriptionId);
            // لا نصفَ حُكمٍ في صفٍّ واحدٍ: عامِلٌ بالعلَمِ ومنتهٍ بالحالةِ كانَ يُنزِلُ
            // المشتركَ من عدَّاداتِ الأحياءِ وهوَ على الشبكةِ.
            Assert.True(sub.IsActive);
            Assert.Equal("Active", sub.Status);
            // دورةٌ جديدةٌ: عدٌّ لا يُورَثُ من دورةٍ قُطِعَت فيها الحصةُ.
            Assert.Null(sub.QuotaCutAt);
            Assert.Null(sub.QuotaUsedBytes);
            Assert.True(sub.EndDate > DateTime.Now);
        }
    }

    private AppDbContext Context() => new(_options!, _secrets!);

    private PlansController Plans()
    {
        var context = Context();
        return new PlansController(context,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
    }

    private static MaterialService Materials(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()));

    private async Task<int> AddPlanAsync(string name, string description, int sortOrder)
    {
        await using var context = Context();
        var plan = new Plan
        {
            Name = name,
            Speed = "20M",
            Price = 80_000m,
            DurationDays = 30,
            IsActive = true,
            Description = description,
            SortOrder = sortOrder
        };
        context.Plans.Add(plan);
        await context.SaveChangesAsync();
        return plan.Id;
    }

    private async Task<Plan> ReadPlanAsync(int id)
    {
        await using var context = Context();
        return await context.Plans.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    private async Task<(AppDbContext Context, int ProductId)> AddProductAsync(string name, string serial)
    {
        var context = Context();
        var product = new Product
        {
            Name = name,
            Code = $"T{Guid.NewGuid():N}"[..12],
            Unit = "قطعة",
            SerialNumber = serial,
            IsActive = true,
            PriceCurrency = "SYP"
        };
        context.Products.Add(product);
        await context.SaveChangesAsync();
        return (context, product.Id);
    }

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
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL absent-field tests.";
        }
    }
}
