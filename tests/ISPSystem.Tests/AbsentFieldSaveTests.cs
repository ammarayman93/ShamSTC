using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
using Microsoft.Extensions.Configuration;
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
            var cache = new MemoryCache(new MemoryCacheOptions());
            var branches = new BranchScopeService(context, cache, new HttpContextAccessor());
            var updated = await new SubscriptionService(context,
                    new ActorScopeService(branches, new PermissionService(context, cache)))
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

    // 🧭 المقعدُ نفسُهُ: الباقاتُ تُعرضُ مرتّبةً منذُ أعوامٍ لكنْ لا رقمَ في الشاشةِ
    // ولا يدَ عليهِ، فتصحيحُ «رتّبِ الباقاتِ» كان يعملُ في القاعدةِ وحدها. الحركةُ
    // هنا مقايضةٌ بين جارينِ تُعادُ بعدها الأرقامُ 1..ن — فباقاتُ الاستيرادِ كلُّها
    // على صفرٍ واحدٍ، ولو تُرِكتْ كذلكَ لبدَا أنَّ مَن فوقَ مَن ليس معلوماً.
    [MySqlFact]
    public async Task PlanListWithNoSeats_StillEndsUpNumberedOneToNAfterAMove()
    {
        var first = await AddPlanAsync("أُولى", null, sortOrder: 0);
        var second = await AddPlanAsync("ثانيةٌ", null, sortOrder: 0);
        var third = await AddPlanAsync("ثالثةٌ", null, sortOrder: 0);

        var body = Payload(await Plans().Move(second, "up"));
        Assert.True(body.GetProperty("moved").GetBoolean());
        Assert.Equal(1, body.GetProperty("rank").GetInt32());

        var rows = await SeatsAsync();
        Assert.Equal(new[] { second, first, third }, rows.Select(r => r.Id).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.SortOrder).ToArray());
    }

    [MySqlFact]
    public async Task MovingTheHeadOfTheList_SaysThereIsNothingAboveAndWritesNothing()
    {
        var head = await AddPlanAsync("في رأسِ القائمةِ", null, sortOrder: 1);
        var next = await AddPlanAsync("تحتَها", null, sortOrder: 2);

        var body = Payload(await Plans().Move(head, "up"));
        Assert.False(body.GetProperty("moved").GetBoolean());
        OrdinalText.Has("رأسِ القائمةِ", body.GetProperty("message").GetString());

        var rows = await SeatsAsync();
        Assert.Equal(new[] { head, next }, rows.Select(r => r.Id).ToArray());
        Assert.Equal(new[] { 1, 2 }, rows.Select(r => r.SortOrder).ToArray());
    }

    // 💡 الحالةُ وحدها تُقلَّبُ: إعادةُ كتابةِ الباقةِ كلِّها من سطرٍ قديمٍ تدهسُ ما
    // عدّلَهُ غيرُهُ، وهنا لا يمسُّ الطلبُ اسماً ولا سعراً ولا مقعداً ولا شرحاً.
    [MySqlFact]
    public async Task TurningAPlanOff_TouchesNoOtherColumn()
    {
        var id = await AddPlanAsync("باقَةٌ للنزولِ", "شرحٌ لا يمسُّهُ الإطفاءُ", sortOrder: 4);

        var body = Payload(await Plans().SetActive(id, value: false));
        Assert.True(body.GetProperty("changed").GetBoolean());

        var after = await ReadPlanAsync(id);
        Assert.False(after.IsActive);
        Assert.Equal("باقَةٌ للنزولِ", after.Name);
        Assert.Equal("شرحٌ لا يمسُّهُ الإطفاءُ", after.Description);
        Assert.Equal(4, after.SortOrder);
        Assert.Equal(80_000m, after.Price);
    }

    [MySqlFact]
    public async Task TogglingToTheStateAlreadyWritten_IsNotSoldAsAChange()
    {
        var id = await AddPlanAsync("باقَةٌ نشطةٌ", null, sortOrder: 1);

        var body = Payload(await Plans().SetActive(id, value: true));
        Assert.False(body.GetProperty("changed").GetBoolean());
        OrdinalText.Has("كانت نشطةً", body.GetProperty("message").GetString());
    }

    // 🧊 بطاقةٌ قديمةٌ لا تنكسُ قراراً: السعرُ والاسمُ لبطاقةِ التعديلِ، أمّا المقعدُ
    // والحالةُ فلكلِّهما كاتبٌ مستقلٌّ — فلو سُرِّبَا مع الحفظِ لأطفأَ موظفٌ باقةً
    // أعادَ زميلُهُ ترتيبَها أو نشَّطَها قبلَ لحظةٍ، بلا كلمةٍ ولا سجلٍّ.
    [MySqlFact]
    public async Task SavingAPlanCard_LeavesSeatAndStateToTheirOwnAuthors()
    {
        var id = await AddPlanAsync("باقَةٌ في رأسِ القائمةِ", "شرحٌ محفوظٌ", sortOrder: 1);

        await Plans().Update(id, new Plan
        {
            Name = "باقَةٌ بسعرٍ جديدٍ",
            Speed = "20M",
            Price = 95_000m,
            DurationDays = 30,
            IsActive = false,
            SortOrder = 99
        });

        var after = await ReadPlanAsync(id);
        Assert.True(after.IsActive);
        Assert.Equal(1, after.SortOrder);
        Assert.Equal("باقَةٌ بسعرٍ جديدٍ", after.Name);
        Assert.Equal(95_000m, after.Price);
        Assert.Equal("شرحٌ محفوظٌ", after.Description);
    }

    private AppDbContext Context() => new(_options!, _secrets!);

    private PlansController Plans()
    {
        var context = Context();
        // لا اتصالَ راديوسياً في إعداداتِ هذهِ الاختباراتِ: الحقنُ مطلوبٌ للبنيةِ لا للقياسِ،
        // فمسارُ الحفظِ الذي تُختبَرُ هنا لا يلمسُ بطاقةَ RADIUS من قريبٍ ولا بعيدٍ.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        return new PlansController(context,
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            new RadiusService(configuration, NullLogger<RadiusService>.Instance));
    }

    private static MaterialService Materials(AppDbContext context) =>
        new(context,
            new StockService(context, new BranchScopeService(context,
                new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor())),
            new BranchScopeService(context, new MemoryCache(new MemoryCacheOptions()), new HttpContextAccessor()),
            CostWitnessKit.For(context));

    private async Task<int> AddPlanAsync(string name, string? description, int sortOrder)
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

    private async Task<List<Plan>> SeatsAsync()
    {
        await using var context = Context();
        return await context.Plans.AsNoTracking()
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Id)
            .ToListAsync();
    }

    // الجسمُ مجهولُ الشكلِ (new { … })، فيُقَرَأُ كما يقرؤُهُ المتصفّحُ من JSON:
    // بلا هذا يصبحُ الاختبارُ امتحاناً لأسماءِ الحقولِ لا لسلوكِ الشاشةِ.
    private static JsonElement Payload(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(envelope.Success);
        return JsonSerializer.SerializeToElement(envelope.Data);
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
