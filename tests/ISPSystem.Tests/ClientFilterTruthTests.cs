using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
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
/// فلترٌ لا يُسألُ عنهُ الدفترُ كلُّهُ بل الصفحةُ الممسوحةُ فقط: «منتهون» تعني عندئذٍ ما وقعَ
/// في عشرِ صفوفٍ لا ما في المركزِ كلِّهِ، فيقرأُ الموظفُ «3 من 500» ويظنُّ أنَّ نصفَ أهلِ
/// برجِهِ قد غادرَ، ويرفعُ تقريراً لا يصدّقُهُ أحدٌ. فالاشتراكُ والباقةُ شرطٌ في القاعدةِ
/// قبلَ الترقيمِ، والعدّادُ عددُ المطابقينَ كلِّهِم لا عددُ ما عُرضَ.
/// والباقةُ حاكمُها البطاقةُ الجاريةُ لا أيُّ سطرٍ مرَّ على الاسمِ: تجديدٌ يتركُ سطراً
/// قديماً، ومن عدَّه ضمنَ أهلِ باقةٍ غادرَها قبلَ عامٍ أفسدَ قائمةَ رفعِ السرعةِ.
/// أمّا الاتصالُ فليس عموداً في جدولٍ، بل جوابُ راوترٍ وسطرٌ في radacct لحظةَ الطلبِ،
/// فيُصفَّى في الذاكرةِ حيثُ يحكمُ فيهِ كاتبٌ واحدٌ. وهنا فرقٌ لا
/// يُتسامحُ فيهِ: «لا أحدَ متصلٌ» قياسٌ، و«لم نستطعْ أن نعرفَ» اعترافٌ — فحيثُ سكتَ
/// الراوترُ ولم تُقرأَ الجلساتُ يُقالُ «لم تُقرأْ»، ولا يُكتَبُ على ألفِ اسمٍ أنَّ أصحابَها
/// رحلوا لأنَّ أحداً لم يسألْ أحداً.
/// </summary>
public sealed class ClientFilterTruthTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;

    public ClientFilterTruthTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_client_filters_{Guid.NewGuid():N}";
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

        await using var context = NewContext();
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
    public async Task SubscriptionFilterCountsTheWholeNotebookNotTheSweptPage()
    {
        var plan = await SeedPlanAsync("باقةُ الدورةِ");
        // عشرونَ اسماً سارٍ وخمسةٌ منتهٍ: لو فُلتِرَ بعدَ سحبِ الصفحةِ لكانَ «منتهٍ»
        // يردُ صفرينِ في الصفحةِ الثانيةِ لأنَّ أهلَهُ كلَّهم سبقوهُ في الترتيبِ.
        for (var i = 0; i < 25; i++)
        {
            var clientId = await SeedClientAsync($"sub{i:D2}");
            await SeedSubscriptionAsync(clientId, plan,
                active: i < 20,
                end: i < 20 ? DateTime.Now.AddDays(30) : DateTime.Now.AddDays(-15));
        }

        var page = await QueryAsync(new ClientQuery { Subscription = "Active", Page = 2, PageSize = 10 });
        Assert.Equal(20, page.Root.GetProperty("total").GetInt32());
        Assert.Equal(10, page.Rows.GetArrayLength());
        foreach (var row in page.Rows.EnumerateArray())
            Assert.True(row.GetProperty("ActiveSubscription").GetProperty("IsActive").GetBoolean());

        // لا سبيلَ إلى اسمٍ بلا بطاقةٍ من بابِ «لا شيءَ هنا»: الكلُّ يُعدُّ، واللاشيءَ
        // نفسُهُ قائمةٌ لها حدٌّ لا غيابٌ.
        var expired = await QueryAsync(new ClientQuery { Subscription = "Expired" });
        Assert.Equal(5, expired.Root.GetProperty("total").GetInt32());

        var none = await QueryAsync(new ClientQuery { Subscription = "None" });
        Assert.Equal(0, none.Root.GetProperty("total").GetInt32());
    }

    [MySqlFact]
    public async Task PlanFilterFollowsTheGoverningCardAndNotAnyRowOncePassed()
    {
        var old = await SeedPlanAsync("باقةٌ غادرَها");
        var current = await SeedPlanAsync("باقةٌ هو فيها");
        var newer = await SeedPlanAsync("بطاقتانِ منتهيتانِ");

        // سطرٌ قديمٌ وسطرٌ جارٍ: التجديدُ يضيفُ ولا يمسحُ، فأيُّ سطرٍ يُعدُّ صاحبَهُ
        // في باقةٍ رحلَ عنها قبلَ عامٍ يُدخلُهُ قائمةَ من لم يدفعْ بعدُ.
        var gone = await SeedClientAsync("رحلَ");
        await SeedSubscriptionAsync(gone, old, active: false, end: DateTime.Now.AddDays(-400));
        await SeedSubscriptionAsync(gone, current, active: true, end: DateTime.Now.AddDays(20));

        var staying = await SeedClientAsync("باقٍ");
        await SeedSubscriptionAsync(staying, old, active: true, end: DateTime.Now.AddDays(9));

        var twoDead = await SeedClientAsync("بطاقتانِ");
        await SeedSubscriptionAsync(twoDead, old, active: false, end: DateTime.Now.AddDays(-90));
        await SeedSubscriptionAsync(twoDead, newer, active: false, end: DateTime.Now.AddDays(-5));

        var inCurrent = await QueryAsync(new ClientQuery { PlanId = current });
        Assert.Equal(1, inCurrent.Root.GetProperty("total").GetInt32());
        Assert.Equal("رحلَ", inCurrent.Rows[0].GetProperty("FullName").GetString());

        // الباقونَ في الأقدمِ من كانَ جارِيَهُ هناك لا من مرَّ بهِ: عدٌّ بأهلِ كلِّ باقةٍ
        // يُصلحُ قائمةَ التنبيهِ وإلا نبَّهَ من جددَ بالأمسِ.
        var inOld = await QueryAsync(new ClientQuery { PlanId = old });
        Assert.Equal(1, inOld.Root.GetProperty("total").GetInt32());
        Assert.Equal("باقٍ", inOld.Rows[0].GetProperty("FullName").GetString());

        var inNewer = await QueryAsync(new ClientQuery { PlanId = newer });
        Assert.Equal(1, inNewer.Root.GetProperty("total").GetInt32());
        Assert.Equal("بطاقتانِ", inNewer.Rows[0].GetProperty("FullName").GetString());
    }

    [MySqlFact]
    public async Task APlanThatNeverWasAPlanIsRefusedNotAnsweredWithAnEmptyTable()
    {
        await SeedClientAsync("وحيدٌ");

        // «لا عملاءَ على الباقةِ 4242» تقنعُ الموظفَ أنَّ باقتَهُ خلتْ من الناسِ،
        // وهي لم تكنْ باقةً قطَّ. السؤالُ عن اسمٍ لا في الدفترِ جوابُهُ رفضٌ لا فراغٌ.
        var result = await Controller().GetAll(new ClientQuery { PlanId = 4242 });

        var denial = Assert.IsType<BadRequestObjectResult>(result);
        var body = Assert.IsType<ApiResponse<string>>(denial.Value);
        OrdinalText.Has("غير موجودة في الدفتر", body.Message);
    }

    [MySqlFact]
    public async Task AWrongFilterWordIsRefusedInsteadOfSilentlyReturningEveryone()
    {
        await SeedClientAsync("وحيدٌ");

        // «كلُّ شيءٍ» و«لا شيءٍ» قراءتانِ متضادتانِ للكلمةِ نفسِها لو مرَّتْ:
        // الواجهةُ التي ترسلُ خطأً إملائيّاً تحصلُ على الجدولِ كلِّهِ وتظنُّهُ الفلترَ.
        foreach (var query in new[]
        {
            new ClientQuery { Subscription = "weird" },
            new ClientQuery { Connection = "weird" },
        })
        {
            var result = await Controller().GetAll(query);
            var denial = Assert.IsType<BadRequestObjectResult>(result);
            var body = Assert.IsType<ApiResponse<string>>(denial.Value);
            Assert.False(string.IsNullOrWhiteSpace(body.Message));
        }
    }

    [MySqlFact]
    public async Task ReadSessionsSeparateTheConnectedFromTheGoneAcrossPages()
    {
        var plan = await SeedPlanAsync("باقةٌ حيّةٌ");
        var names = new[] { "متصلٌ", "رحلَ", "غابَ", "سكتَ", "عادَ" };
        foreach (var name in names)
        {
            var clientId = await SeedClientAsync(name);
            await SeedSubscriptionAsync(clientId, plan, active: true, end: DateTime.Now.AddDays(30));
        }

        await CreateRadacctAsync();
        await OpenSessionAsync("متصلٌ");

        var online = await QueryAsync(new ClientQuery { Connection = "online" });
        Assert.Equal(1, online.Root.GetProperty("total").GetInt32());
        Assert.Equal("online", online.Rows[0].GetProperty("ConnectionState").GetString());

        // الفلترُ والعمودُ كاتبٌ واحدٌ: لو بنى كلٌّ منهُما حكمَهُ لقالَ «متصلونَ أحدَ
        // عشرَ» وعدَّ العمودُ اثنيَ عشرَ، فرتبةُ الاسمِ في الردِّ تُقرأُ لا تُفترَضُ.
        var offline = await QueryAsync(new ClientQuery { Connection = "offline", Page = 2, PageSize = 2 });
        Assert.Equal(4, offline.Root.GetProperty("total").GetInt32());
        Assert.Equal(2, offline.Rows.GetArrayLength());
        foreach (var row in offline.Rows.EnumerateArray())
            Assert.Equal("offline", row.GetProperty("ConnectionState").GetString());

        var unread = await QueryAsync(new ClientQuery { Connection = "unread" });
        Assert.Equal(0, unread.Root.GetProperty("total").GetInt32());

        // القياسُ نفسهُ في البطاقةِ المفردةِ: شاشةُ العميلِ والجدولُ لا يتفارقانِ.
        var id = online.Rows[0].GetProperty("Id").GetInt32();
        await using (var reader = NewContext())
        {
            var detail = Assert.IsType<OkObjectResult>(await Controller().GetById(id));
            var json = JsonSerializer.Serialize(((ApiResponse<object>)detail.Value!).Data);
            using var doc = JsonDocument.Parse(json);
            Assert.Equal("online", doc.RootElement.GetProperty("ConnectionState").GetString());
        }
    }

    [MySqlFact]
    public async Task SilenceFromBothSourcesIsCalledUnreadAndNeverOffline()
    {
        // لا radacct هنا والراوترُ مُطفأٌ: لا أحدَ يستطيعُ أن يقولَ شيئاً عن ألفِ اسمٍ.
        // الشاشةُ التي تكتفي بـ«غيرُ متصلٍ» تُقفلُ على موظفٍ بابَ أن يبحثَ عن السببِ.
        var plan = await SeedPlanAsync("باقةٌ صامتةٌ");
        for (var i = 0; i < 4; i++)
        {
            var clientId = await SeedClientAsync($"ساكتٌ{i}");
            await SeedSubscriptionAsync(clientId, plan, active: true, end: DateTime.Now.AddDays(30));
        }

        var unread = await QueryAsync(new ClientQuery { Connection = "unread" });
        Assert.Equal(4, unread.Root.GetProperty("total").GetInt32());
        foreach (var row in unread.Rows.EnumerateArray())
        {
            Assert.Equal("unread", row.GetProperty("ConnectionState").GetString());
            Assert.False(row.GetProperty("IsOnline").GetBoolean());
        }

        Assert.Equal(0, (await QueryAsync(new ClientQuery { Connection = "online" }))
            .Root.GetProperty("total").GetInt32());
        Assert.Equal(0, (await QueryAsync(new ClientQuery { Connection = "offline" }))
            .Root.GetProperty("total").GetInt32());
    }

    private record Page(JsonElement Root, JsonElement Rows);

    private async Task<Page> QueryAsync(ClientQuery query)
    {
        var result = await Controller().GetAll(query);
        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(body.Success, JsonSerializer.Serialize(body));

        var doc = JsonDocument.Parse(JsonSerializer.Serialize(body.Data));
        return new Page(doc.RootElement, doc.RootElement.GetProperty("data"));
    }

    private ClientsController Controller()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["ConnectionStrings:RadiusConnection"] = _connectionString,
            // لا راوترَ في هذهِ الجولةِ: القراءةُ التي تُحدِّدُ الحكمَ هنا radacct
            // وحدَها، فأيُّ اتصالٍ حقيقيٍ بالمايكروتيك يُلغي معنى «لم تُقرأْ».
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

        var context = NewContext();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var branches = new BranchScopeService(context, cache, new HttpContextAccessor());
        // الفاعلُ هنا بلا هويّةٍ أيضاً، فالقائمةُ تُختبَرُ على الدفترِ كلِّهِ لا على يدِ مَن قبضَ.
        var actors = new ActorScopeService(branches, new PermissionService(context, cache));
        var radius = new RadiusService(configuration, NullLogger<RadiusService>.Instance);
        var mikroTik = new MikroTikService(
            configuration,
            NullLogger<MikroTikService>.Instance,
            context,
            cache,
            new RouterCircuitBreaker(configuration, NullLogger<RouterCircuitBreaker>.Instance));

        // بلا هويّةِ موظفٍ يكونُ النطاقُ واسعاً: القراءةُ هنا تُختبَرُ على الدفترِ كلِّهِ،
        // وحارسُ المركزِ لهُ اختبارُهُ في غيرِ هذا المكانِ.
        return new ClientsController(
            null!,
            context,
            null!,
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

    private AppDbContext NewContext() => new(_options!, _secrets!);

    private async Task<int> SeedPlanAsync(string name)
    {
        await using var db = NewContext();
        var plan = new Plan { Name = name, Speed = "10M/10M", Price = 1_000m, DurationDays = 30, IsActive = true };
        db.Plans.Add(plan);
        await db.SaveChangesAsync();
        return plan.Id;
    }

    private async Task<int> SeedClientAsync(string fullName)
    {
        await using var db = NewContext();
        var client = new Client
        {
            Username = $"u{Math.Abs(fullName.GetHashCode()):x}",
            FullName = fullName,
            Status = "Active",
            CreatedAt = DateTime.Now,
        };
        db.Clients.Add(client);
        await db.SaveChangesAsync();
        return client.Id;
    }

    private async Task SeedSubscriptionAsync(int clientId, int planId, bool active, DateTime end)
    {
        await using var db = NewContext();
        db.Subscriptions.Add(new Subscription
        {
            ClientId = clientId,
            PlanId = planId,
            StartDate = end.AddDays(-30),
            EndDate = end,
            IsActive = active,
            Status = active ? "Active" : "Expired",
            PaidAmount = 1_000m,
        });
        await db.SaveChangesAsync();
    }

    private async Task CreateRadacctAsync()
    {
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, @"
            CREATE TABLE radacct (
                radacctid bigint NOT NULL AUTO_INCREMENT PRIMARY KEY,
                username varchar(64) NOT NULL,
                framedipaddress varchar(64) NULL,
                callingstationid varchar(64) NULL,
                acctstarttime datetime NULL,
                nasipaddress varchar(64) NULL,
                acctsessionid varchar(64) NULL,
                acctstoptime datetime NULL
            ) CHARACTER SET utf8mb4");
    }

    private async Task OpenSessionAsync(string fullName)
    {
        string username;
        await using (var db = NewContext())
            username = (await db.Clients.AsNoTracking().SingleAsync(c => c.FullName == fullName)).Username;

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            $"INSERT INTO radacct (username, framedipaddress, callingstationid, acctstarttime, nasipaddress, acctsessionid) " +
            $"VALUES ('{username}', '10.10.0.9', 'AA:BB:CC:00:00:01', '2026-01-01 08:00:00', '10.0.0.1', 'proof-session')");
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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: فلاترُ العملاءِ قياسٌ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
