using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الاستيرادُ من «/ip/pool» كما يُختبَرُ على قاعدةٍ حقيقيةٍ: الحزَمُ تُعطى كما أجابتِ العلبةُ،
/// والكتابةُ تُسجَّلُ بأرقامِها لا بأرقامِ المتصفّحِ. الاختبارُ لا يفتحُ نفقاً — نقلُ النصِّ
/// الخامِ عملُ المتحكّمِ، وما هنا هو قرارُ اللوحةِ بما يُكتَبُ وبما لا يُكتَبُ.
/// </summary>
public sealed class IpamPoolImportTests
{
    private static IpamService Ipam(AppDbContext ctx) => new(ctx,
        new BranchScopeService(ctx, new MemoryCache(new MemoryCacheOptions()), new Microsoft.AspNetCore.Http.HttpContextAccessor()));

    private static RouterIpPool Row(string name, string ranges, string comment = "") =>
        new() { Name = name, Ranges = ranges, Comment = comment };

    private static async Task<int> TowerAsync(AppDbContext ctx, string name)
    {
        var tower = new TowerSite
        {
            Name = name,
            Code = $"TP-{Guid.NewGuid():N}"[..12],
            Region = "ريف دمشق",
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        ctx.TowerSites.Add(tower);
        await ctx.SaveChangesAsync();
        return tower.Id;
    }

    private static async Task<IpPool> AddPoolAsync(AppDbContext ctx, string name, string subnet,
        string rangeStart = null, string rangeEnd = null, string gateway = null)
    {
        var pool = new IpPool
        {
            Name = name,
            Subnet = subnet,
            RangeStart = rangeStart,
            RangeEnd = rangeEnd,
            Gateway = gateway,
            PoolType = "PPPoE",
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        ctx.IpPools.Add(pool);
        await ctx.SaveChangesAsync();
        return pool;
    }

    [MySqlFact]
    public async Task ImportedPoolsCarryRouterRangesSourceAndTower()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var tower = await TowerAsync(ctx, "برجُ اليادودةِ الشرقي");

        var result = await Ipam(ctx).ImportAsync(new[]
        {
            Row("pppoe-yadouda", "10.41.0.2-10.41.0.254", "بلوكُ PPPoE"),
            Row("dhcp-yadouda", "10.41.1.2-10.41.1.100")
        }, deviceId: 7, towerSiteId: tower, poolType: "PPPoE");

        Assert.Equal(2, result.Imported.Count);
        Assert.Empty(result.Skipped);

        var stored = await ctx.IpPools.OrderBy(p => p.Name).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, p =>
        {
            Assert.Equal(7, p.SourceRouterId);
            Assert.Equal(tower, p.TowerSiteId);
            Assert.NotNull(p.SyncedAt);
            Assert.Null(p.Gateway);
        });

        var pppoe = stored.Single(p => p.Name == "pppoe-yadouda");
        Assert.Equal("10.41.0.0/24", pppoe.Subnet);
        Assert.Equal("10.41.0.2", pppoe.RangeStart);
        Assert.Equal("10.41.0.254", pppoe.RangeEnd);
        OrdinalText.Has("10.41.0.2-10.41.0.254", pppoe.Notes);
        OrdinalText.Has("بلوكُ PPPoE", pppoe.Notes);

        // السعةُ المحسوبَةُ في الخطةِ هي ما تقيسُهُ اللوحةُ بعدَ الكتابةِ، لا رقمٌ آخرُ.
        // 253 لا 252: الشبكةُ .0 والبثُّ .255 خارجُ النافذةِ، ومدىُ الراوترِ يبدأُ من .2 فلا يُطرَحُ واحدٌ آخرَ.
        Assert.Equal(253, result.Imported.Single(i => i.Name == "pppoe-yadouda").Capacity);
        var usage = Json(JsonSerializer.Serialize(await Ipam(ctx).GetPoolUsage(pppoe.Id)));
        Assert.Equal(253, usage.GetProperty("Total").GetInt32());
        Assert.Equal(253, usage.GetProperty("Free").GetInt32());
    }

    [MySqlFact]
    public async Task SecondImportOfTheSameRowsWritesNothing()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var rows = new[] { Row("dhcp1", "10.42.0.2-10.42.0.100"), Row("dhcp2", "10.42.1.2-10.42.1.50") };
        var ipam = Ipam(ctx);

        var first = await ipam.ImportAsync(rows, deviceId: 3, towerSiteId: null, poolType: "Static");
        Assert.Equal(2, first.Imported.Count);

        var second = await ipam.ImportAsync(rows, deviceId: 3, towerSiteId: null, poolType: "Static");
        Assert.Empty(second.Imported);
        Assert.Equal(2, second.Skipped.Count);
        Assert.All(second.Skipped, s => Assert.Equal(IpamService.PlanDuplicate, s.Status));
        Assert.All(second.Skipped, s => OrdinalText.Has("لا كتابةَ", s.Reason));
        Assert.Equal(2, await ctx.IpPools.CountAsync());
    }

    [MySqlFact]
    public async Task OverlappingRouterPoolsAreDecidedByNameNotByArrival()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();

        // «b» مُرَّرَت أولاً في الطلبِ، و«a» تسبقُها أبجديّاً فتمسكُ المدى المتقاطعِ.
        var result = await Ipam(ctx).ImportAsync(new[]
        {
            Row("b-pool", "10.43.0.2-10.43.0.100"),
            Row("a-pool", "10.43.0.50-10.43.0.200")
        }, deviceId: null, towerSiteId: null, poolType: "PPPoE");

        var winner = Assert.Single(result.Imported);
        Assert.Equal("a-pool", winner.Name);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal("b-pool", skipped.Name);
        Assert.Equal(IpamService.PlanOverlap, skipped.Status);
        OrdinalText.Has("يتقاطعُ", skipped.Reason);

        var stored = Assert.Single(await ctx.IpPools.ToListAsync());
        Assert.Equal("10.43.0.50", stored.RangeStart);
        Assert.Equal("10.43.0.200", stored.RangeEnd);
    }

    [MySqlFact]
    public async Task InvalidAndUnknownTypeRequestsFailBeforeAnyWrite()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var ipam = Ipam(ctx);

        var badType = await Assert.ThrowsAsync<Exception>(() =>
            ipam.ImportAsync(new[] { Row("ok", "10.44.0.2-10.44.0.100") }, null, null, "BogusType"));
        OrdinalText.Has("غيرُ معروفٍ", badType.Message);

        var noRows = await Assert.ThrowsAsync<Exception>(() =>
            ipam.ImportAsync(Array.Empty<RouterIpPool>(), null, null, null));
        OrdinalText.Has("لم تُحدَّد", noRows.Message);

        Assert.False(await ctx.IpPools.AnyAsync());

        // الحزمُ المرفوضةُ حساباً تُسمّى في النتيجةِ ولا تكتبُ شيئاً.
        var result = await ipam.ImportAsync(new[] { Row("معكوسٌ", "10.45.0.200-10.45.0.2") }, null, null, null);
        Assert.Empty(result.Imported);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(IpamService.PlanInvalid, skipped.Status);
        Assert.False(await ctx.IpPools.AnyAsync());
    }

    [MySqlFact]
    public async Task RouterWindowBoundsBothNextFreeAndChosenAddress()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var pool = await AddPoolAsync(ctx, "نافذةٌ ضيقةٌ", "10.46.0.0/24", "10.46.0.10", "10.46.0.12",
            gateway: "10.46.0.11");
        var ipam = Ipam(ctx);

        Assert.Equal("10.46.0.10", await ipam.NextFreeAddress(pool.Id));
        await ipam.Assign(pool.Id, null, null, "اختبارُ النافذةِ", null);

        // البوابةُ داخلَ النافذةِ لا تُمنحُ، وإن كانَ الراوترُ كتبَها في المدى.
        Assert.Equal("10.46.0.12", await ipam.NextFreeAddress(pool.Id));
        await ipam.Assign(pool.Id, null, null, "اختبارُ البوابةِ", null);
        var exhausted = await Assert.ThrowsAsync<Exception>(() => ipam.NextFreeAddress(pool.Id));
        OrdinalText.Has("لا توجد عناوين حرة", exhausted.Message);

        // عنوانٌ داخلَ الـ CIDR لا في مدىِ الراوترِ: تخصيصُهُ مشتركٌ «مخصَّصٌ» لا يرفعُ جلسةً.
        var outside = await Assert.ThrowsAsync<Exception>(() =>
            ipam.Assign(pool.Id, null, null, "خارجُ المدىِ", null, "10.46.0.20"));
        OrdinalText.Has("خارج ما يمنحهُ الراوترُ", outside.Message);

        var gateway = await Assert.ThrowsAsync<Exception>(() =>
            ipam.Assign(pool.Id, null, null, "بوابةٌ", null, "10.46.0.11"));
        OrdinalText.Has("بوابة النطاق", gateway.Message);
    }

    [MySqlFact]
    public async Task ManualPoolWithoutRangeKeepsItsCidrBehaviourOnTheBoard()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var ipam = Ipam(ctx);

        var created = await ipam.CreatePool("مجمّعٌ يدويٌّ", "10.47.0.0/29", "10.47.0.1",
            null, null, null, "PPPoE", null, null);

        var row = BoardRow(await ipam.GetPoolBoardAsync(), created.Id);
        Assert.Equal("10.47.0.0/29", row.GetProperty("subnet").GetString());
        Assert.True(row.GetProperty("rangeStart").ValueKind is JsonValueKind.Null);
        Assert.Equal(6, row.GetProperty("total").GetInt32());
        Assert.True(row.GetProperty("capacityFault").ValueKind is JsonValueKind.Null);
        // البوابةُ لا تُخصَمُ من السعةِ بل تُتَجَاوَزُ عندَ المنحِ: الرقمُ على الشاشةِ ما يسعُ
        // المجمّعُ، والعنوانُ الذي لا يُمنَحُ تراهُ في «أولُ عنوانٍ حرٍّ».
        Assert.Equal(6, row.GetProperty("free").GetInt32());

        Assert.Equal("10.47.0.2", await ipam.NextFreeAddress(created.Id));
    }

    [MySqlFact]
    public async Task BrokenRangeIsReportedInsteadOfANumberFromBadMath()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var wrong = await AddPoolAsync(ctx, "مدىً خارجَ شبكتِهِ", "10.48.0.0/24", "10.49.0.2", "10.49.0.100");
        var tiny = await AddPoolAsync(ctx, "قناعٌ لا يتركُ شيئاً", "10.48.1.0/31");

        var board = await Ipam(ctx).GetPoolBoardAsync();
        var wrongRow = BoardRow(board, wrong.Id);
        Assert.True(wrongRow.GetProperty("total").ValueKind is JsonValueKind.Null);
        OrdinalText.Has("خارج الشبكة", wrongRow.GetProperty("capacityFault").GetString());

        var tinyRow = BoardRow(board, tiny.Id);
        Assert.Equal(0, tinyRow.GetProperty("total").GetInt32());
        OrdinalText.Has("لا يترك عناوين", tinyRow.GetProperty("capacityFault").GetString());

        var free = await AddPoolAsync(ctx, "قناعٌ بلا مدىً", "10.48.2.0/31");
        var usage = Json(JsonSerializer.Serialize(await Ipam(ctx).GetPoolUsage(free.Id)));
        Assert.Equal(0, usage.GetProperty("Total").GetInt32());
        OrdinalText.Has("لا يترك عناوين", usage.GetProperty("capacityFault").GetString());
    }

    [MySqlFact]
    public async Task DeletingTheRouterCardKeepsTheImportedPoolReadable()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var device = new MikroTikDevice
        {
            Name = "علبةٌ ستُحذف",
            Region = "ريف دمشق",
            IpAddress = "10.99.0.1",
            Username = "admin",
            Password = "x",
            IsEnabled = true,
            CreatedAt = DateTime.Now
        };
        ctx.MikroTikDevices.Add(device);
        await ctx.SaveChangesAsync();

        await Ipam(ctx).ImportAsync(new[] { Row("pppoe-x", "10.50.0.2-10.50.0.50") },
            device.Id, null, "PPPoE");
        var poolId = Assert.Single(await ctx.IpPools.ToListAsync()).Id;

        // لا مفتاحٌ خارجيٌّ من IpPools إلى البطاقةِ: حذفُها قرارٌ إداريٌّ ولا يمحو ما قُرِئَ منها.
        ctx.MikroTikDevices.Remove(device);
        await ctx.SaveChangesAsync();

        var surviving = await ctx.IpPools.AsNoTracking().SingleAsync(p => p.Id == poolId);
        Assert.Equal(device.Id, surviving.SourceRouterId);
        Assert.NotNull(surviving.SyncedAt);
    }

    private static JsonElement BoardRow(List<object> board, int poolId)
    {
        var root = Json(JsonSerializer.Serialize(board));
        foreach (var row in root.EnumerateArray())
            if (row.GetProperty("id").GetInt32() == poolId)
                return row;
        throw new InvalidOperationException($"لا صفَّ للمجمّعِ {poolId} في اللوحةِ");
    }

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL IP-pool import tests.";
        }
    }
}
