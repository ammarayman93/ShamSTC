using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الجرسُ الذي كانَ أسماءً صارَ رمزاً (#15 المرحلة ٣). إخفاؤهُ في الشريطِ ليس دليلاً:
/// الطلبُ يصلُ إلى البابِ من أيِّ يدٍ، والدليلُ الوحيدُ جوابُ البابِ نفسِهِ — ٤٠٣ لمن
/// لا يملكُ الرمزَ، وعبورٌ لمن يملكُهُ، ورفضٌ لتوكنِ بوابةِ العميلِ.
///
/// القياسُ هنا على الحاجزِ الحقيقيِّ (HasPermissionAttribute) لا على نصِّه: محقّقُ
/// الصلاحياتِ يسألُ قاعدةً رميةً بناها PermissionSeed، فأدوارُ الكتالوجِ هي المانحةُ لا
/// قائمةٌ يقرؤها الاختبارُ. والشقُّ الثاني عقدُ المنحِ نفسِهِ: كم سطراً للرمزِ، ولمنَ،
/// وهل تُعيدُ دورةُ إقلاعٍ ثانيةٍ كتابةَ ما كُتِبَ أو تُفسِدُ ما منَحَتْهُ يدٌ.
///
/// لا شيءَ هنا يمسُّ الإنتاجَ: قاعدةٌ باسمٍ فريدٍ لكلِّ تشغيلٍ تُنزَعُ في النهايةِ،
/// ولا جهازَ شبكةٍ ولا اتصالَ راديوٍ في أيِّ مسارٍ مختبَرٍ.
/// </summary>
public sealed class BellPermissionTests : IAsyncLifetime
{
    private const string BellCode = "dashboard.notifications";
    private const string PageCode = "dashboard.view";

    // قائمةُ الأدوارِ التي كانَ الحاجزُ النصّيُّ يُقرِعُ لها قبلَ الرمزِ: هي ذاتُها يجبُ
    // أن تبقى بعدَهُ — لا دورٌ يُحجَبُ ولا دورٌ يُضافُ.
    private static readonly string[] PreviouslyAllowed =
        { "Admin", "Accountant", "Support", "Employee", "Technician", "SalesPerson" };

    // القوالبُ الممنوحةُ في الكتالوجِ (بلا الإدارةِ، فإنّها تتجاوزُ الفحصَ بلا سطرٍ).
    private static readonly string[] GrantedTemplates =
        { "Employee", "Support", "Accountant", "Technician", "SalesPerson" };

    private static ServerVersion _serverVersion;

    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;
    private ServiceProvider _provider;

    public BellPermissionTests()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _adminConnectionString = new MySqlConnectionStringBuilder(server) { Database = "" }.ToString();
        _databaseName = $"shamstc_bell_{Guid.NewGuid():N}";
        _connectionString = new MySqlConnectionStringBuilder(server) { Database = _databaseName }.ToString();
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
            throw new InvalidOperationException("لم تُضبط SHAMSTC_TEST_MYSQL.");

        await using (var connection = new MySqlConnection(_adminConnectionString))
        {
            await connection.OpenAsync();
            await using var create = new MySqlCommand(
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
            await create.ExecuteNonQueryAsync();
        }

        _serverVersion ??= ServerVersion.AutoDetect(_connectionString);
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _serverVersion).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using (var db = Context())
        {
            await db.Database.EnsureCreatedAsync();
            PermissionSeed.Seed(db);
        }

        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton(_secrets);
        services.AddDbContext<AppDbContext>(o => o.UseMySql(_connectionString, _serverVersion));
        services.AddScoped<PermissionService>();
        _provider = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        _provider?.Dispose();
        if (string.IsNullOrEmpty(_databaseName)) return;
        await using var cleanup = new MySqlConnection(_adminConnectionString);
        await cleanup.OpenAsync();
        await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
        await drop.ExecuteNonQueryAsync();
    }

    // ==================== الكتالوجُ والمنحُ ====================

    /// <summary>
    /// الرمزُ بلا سطرٍ في الكتالوجِ حاجزٌ لا يُمنَحُ أبداً: شاشةُ الصلاحياتِ تُسمّي العقدَ،
    /// ومزامنةُ المنحِ تتخطّى ما لا تعرفُهُ بصمتٍ. سطرٌ واحدٌ لا اثنانِ، والمجموعةُ
    /// «system» حيثُ تُسمّى كلُّ بوابةِ لوحةٍ.
    /// </summary>
    [MySqlFact]
    public async Task Catalog_HoldsTheBellCode_Once()
    {
        await using var db = Context();
        Assert.Equal(1, await db.Permissions.CountAsync(p => p.Code == BellCode));
        Assert.Equal("system", await db.Permissions.Where(p => p.Code == BellCode)
            .Select(p => p.Group).SingleAsync());
    }

    /// <summary>
    /// من يقرَعُ الجرسَ الآنَ: خمسةُ قوالبَ، والإدارةُ سادسٌ بالتجاوزِ. لا سادسَ في
    /// المنحِ ولا رابعَ في القوالبِ — و«موظفُ المبيعاتِ» لا يأخذُ من الكتالوجِ غيرَ
    /// الجرسِ واستثناءينِ مسجَّلَينِ: «subscriptions.create» لأنَّ القائمةَ النصيَّةَ
    /// التي حوَّلَها الحاجزُ سمَّتْهُ صراحةً «Admin,Support,SalesPerson,Employee» (سطرُ
    /// «SubscriptionsController.Create» في سجلِّ التحويلِ)، و«sales.create» من م٦ من
    /// #422 لأنَّ بابَ البيعِ نفسِهِ كانَ نصُّهُ «Admin,Accountant,SalesPerson,Employee»
    /// (سطرُ «SalesController.Sell») — فالحارسُ الذي يسمّي يُلزِمُ صاحِبَ البابِ أن
    /// يُسمِّيَ هنا. المنحُ حفظُ يدٍ كانتْ داخلَ البابِ لا فتحُ بابٍ: من كانَ يقرعُ
    /// البيعَ يقرعُهُ، ولا واحدُ من هذينِ السطرَينِ يفتحُ ما لم يكنْ مفتوحاً.
    /// أمَّا «sales.invoice.create» فليس في يدِهِ: قائمةُ بابِ فاتورةِ البيعِ لم تسمِّ
    /// موظفَ المبيعاتِ قطُّ، وسطرُ هذا المنعِ أدنى، لأنَّ الفرقَ بينَ البابَينِ قرارٌ
    /// لا زخرفٌ.
    /// </summary>
    [MySqlFact]
    public async Task Grants_AreExactlyTheApprovedRoles_AndSalesPersonHoldsTheBellAndTheNamedDoor()
    {
        await using var db = Context();
        var roles = await RolesHoldingAsync(db, BellCode);
        Assert.Equal(
            GrantedTemplates.OrderBy(r => r, StringComparer.Ordinal),
            roles.OrderBy(r => r, StringComparer.Ordinal));

        var salesCodes = await CodesOfAsync(db, "SalesPerson");
        Assert.Equal(
            new[] { BellCode, "subscriptions.create", "sales.create" }.OrderBy(c => c, StringComparer.Ordinal),
            salesCodes.OrderBy(c => c, StringComparer.Ordinal));
        Assert.DoesNotContain(PageCode, salesCodes, StringComparer.Ordinal);
        Assert.DoesNotContain("sales.invoice.create", salesCodes, StringComparer.Ordinal);
    }

    /// <summary>
    /// إعادةُ التشغيلِ لا تُعيدُ الكتابةَ: دورةٌ ثانيةٌ من الكتالوجِ تُخرِجُ القاعدةَ كما
    /// أخذتْها — لا سطرَ مكرّرٌ ولا منحٌ ضائعٌ — ثم تُرمِّمُ ما نُزِعَ من قالبٍ لأنَّ
    /// القالبَ هو الحقيقةُ، لا لقطةٌ أُخِذَتْ عندَ الترقيةِ.
    /// </summary>
    [MySqlFact]
    public async Task Seed_RunsTwice_KeepsEveryGrantAndAddsNothing()
    {
        var bellId = await BellIdAsync();

        await using (var db = Context())
        {
            // منحٌ لا قالبَ لهُ: يدٌ أضافَتْهُ في قاعدةٍ عاملةٍ. المزامنةُ add-only فلا
            // تمسُّهُ، ولو حَذَفَتْهُ لكانَ الكتالوجُ يُعيدُ كتابةَ قرارِ المالكِ.
            db.RolePermissions.Add(new RolePermission { Role = "Supervisor", PermissionId = bellId });
            await db.SaveChangesAsync();
        }

        Dictionary<string, List<string>> before;
        int rowsBefore;
        await using (var db = Context())
        {
            before = await GrantsByRoleAsync(db);
            rowsBefore = await db.RolePermissions.CountAsync();
        }

        await using (var db = Context())
            PermissionSeed.Seed(db);

        await using (var db = Context())
        {
            Assert.Equal(before, await GrantsByRoleAsync(db));
            Assert.Equal(rowsBefore, await db.RolePermissions.CountAsync());

            var duplicates = await db.RolePermissions
                .GroupBy(rp => new { rp.Role, rp.PermissionId })
                .Where(g => g.Count() > 1)
                .Select(g => $"{g.Key.Role}#{g.Key.PermissionId}")
                .ToListAsync();
            Assert.Empty(duplicates);

            Assert.Equal(1, await db.Permissions.CountAsync(p => p.Code == BellCode));
            Assert.Contains("Supervisor", await RolesHoldingAsync(db, BellCode));
        }

        // والنزوعُ المباشرُ منَ الجدولِ (لا من الشاشةِ) يعودُ وحدَهُ مرّةً واحدةً في
        // الإقلاعِ التالي: فلا يبقى الجرسُ صامتاً في يدٍ منحَها الكتالوجُ.
        await using (var db = Context())
        {
            var gone = await db.RolePermissions
                .Where(rp => rp.Role == "Employee" && rp.PermissionId == bellId).ToListAsync();
            Assert.Single(gone);
            db.RolePermissions.RemoveRange(gone);
            await db.SaveChangesAsync();
        }

        await using (var db = Context())
            PermissionSeed.Seed(db);

        await using (var db = Context())
        {
            Assert.Equal(1, await db.RolePermissions
                .CountAsync(rp => rp.Role == "Employee" && rp.PermissionId == bellId));
            Assert.Contains("Employee", await RolesHoldingAsync(db, BellCode));
        }
    }

    // ==================== البابُ نفسُهُ ====================

    /// <summary>
    /// الأدوارُ الستةُ التي كانَ الحاجزُ النصّيُّ يقرَعُ لها: كلُّها تعبرُ الآنَ برمزٍ
    /// واحدٍ — «سلوكُها السابقُ محفوظاً» مقيساً على الكتالوجِ لا على نصٍّ في الاختبارِ.
    /// </summary>
    [MySqlFact]
    public async Task BellDoor_EveryPreviouslyAllowedRole_StillPasses()
    {
        foreach (var role in PreviouslyAllowed)
        {
            var userId = await StaffAsync($"bell_{role}", role);
            Assert.True(await GateAsync(userId, role) is null,
                $"دورُ {role} كانَ يقرَعُ الجرسَ في القائمةِ النصّيةِ، فصارَ مرفوضاً برمزِ الكتالوجِ.");
        }
    }

    /// <summary>
    /// خارجَ اللائحةِ يبقى خارجَها، والرفضُ ٤٠٣ لا ٢٠٠ فارغةً: الجرسُ الفارغُ يوهمُ
    /// صاحبَهُ أن لا شيءَ لديهِ، فيبقى العطلُ حيّاً في الظلامِ بدلَ أن يُرفَعَ باسمِهِ.
    /// </summary>
    [MySqlFact]
    public async Task BellDoor_RoleWithoutTheCode_IsRefusedWith403()
    {
        var userId = await StaffAsync("bell_supervisor", "Supervisor");

        var rejection = Assert.IsType<ObjectResult>(await GateAsync(userId, "Supervisor"));
        Assert.Equal(403, rejection.StatusCode);

        // والجوابُ يسمّي الرمزَ المطلوبَ: شاشةٌ تُخفي الجرسَ يجبُ أن تعرفَ أيَّ عقدٍ نُزِعَ.
        Assert.Contains(BellCode, JsonSerializer.Serialize(rejection.Value), StringComparison.Ordinal);
    }

    /// <summary>
    /// مَن يملكُ الدورُ الرمزَ تُرفَعُ عنهُ بيدِ الإدارةِ: تخصيصُ موظفٍ بـ«لا» يُسقطُ
    /// الجرسَ من فوره، فليستِ الصلاحيةُ علماً في الواجهةِ ولا سمةَ دورٍ مقفلةً.
    /// </summary>
    [MySqlFact]
    public async Task BellDoor_IndividualDenialOnAGrantedRole_IsRefused()
    {
        var userId = await StaffAsync("bell_revoked_employee", "Employee");
        Assert.True(await GateAsync(userId, "Employee") is null, "المنحُ القالبِيُّ لم يمرَّ أصلاً.");

        using (var scope = _provider.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<PermissionService>().SetUserPermissionsAsync(userId,
                new[] { new UserPermissionItem { Code = BellCode, IsGranted = false } });
        }

        var rejection = Assert.IsType<ObjectResult>(await GateAsync(userId, "Employee"));
        Assert.Equal(403, rejection.StatusCode);
    }

    /// <summary>
    /// توكنُ بوابةِ العميلِ لا يقرَعُ جرسَ الموظفينِ: الرفضُ قبلَ سؤالِ الكتالوجِ، لأنَّ
    /// معرّفَ العميلِ رقمٌ يصطدمُ بمعرّفِ موظفٍ في الاسمِ نفسِهِ — فحتّى بطاقةُ إدارةٍ
    /// تُقرَنُ بسمةِ عميلٍ تُرَدُّ.
    /// </summary>
    [MySqlFact]
    public async Task BellDoor_ClientToken_IsRefused_EvenOnAnAdminCard()
    {
        var userId = await StaffAsync("bell_admin", "Admin");
        Assert.True(await GateAsync(userId, "Admin") is null);
        Assert.IsType<ForbidResult>(await GateAsync(userId, "Admin", type: "client"));
    }

    /// <summary>
    /// بلا هويّةٍ لا جرسَ: ٤٠١ لا ٤٠٣، فالسؤالُ عن «مَن أنتَ» يسبقُ السؤالَ عن «ماذا لكَ».
    /// </summary>
    [MySqlFact]
    public async Task BellDoor_AnonymousRequest_IsUnauthorized()
    {
        Assert.IsType<UnauthorizedResult>(await GateAsync(null, null));
    }

    // ==================== الأداةُ ====================

    private AppDbContext Context() => new(_options, _secrets);

    /// <summary>
    /// البابُ كما يقرؤُهُ الطلبُ الداخلُ: وسيطُ MVC الحقيقيُّ فوقَ محقّقِ صلاحياتٍ يسألُ
    /// القاعدةَ، والجوابُ هو ردُّ البابِ لا نصُّه — الردُّ الفارغُ معنَاهُ «مُرّ».
    /// </summary>
    private async Task<IActionResult> GateAsync(int? userId, string role, string type = "employee")
    {
        using var scope = _provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = new ClaimsPrincipal(
            userId == null || role == null
                ? new ClaimsIdentity()
                : new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()),
                    new Claim(ClaimTypes.Role, role),
                    new Claim("Type", type),
                }, "TestAuth"));

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());
        await new HasPermissionAttribute(BellCode).OnAuthorizationAsync(filter);
        return filter.Result;
    }

    private async Task<int> StaffAsync(string username, string role)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = "not-a-real-hash",
            FullName = username,
            Role = role,
            Status = "Active",
            BranchScope = "All",
            CreatedAt = DateTime.Now,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> BellIdAsync()
    {
        await using var db = Context();
        return await db.Permissions.Where(p => p.Code == BellCode).Select(p => p.Id).SingleAsync();
    }

    private static async Task<List<string>> RolesHoldingAsync(AppDbContext db, string code) =>
        await db.RolePermissions.Where(rp => rp.Permission.Code == code)
            .Select(rp => rp.Role).Distinct().ToListAsync();

    private static async Task<List<string>> CodesOfAsync(AppDbContext db, string role) =>
        await db.RolePermissions.Where(rp => rp.Role == role)
            .Select(rp => rp.Permission.Code).ToListAsync();

    private static async Task<Dictionary<string, List<string>>> GrantsByRoleAsync(AppDbContext db) =>
        (await db.RolePermissions.Select(rp => new { rp.Role, Code = rp.Permission.Code }).ToListAsync())
            .GroupBy(x => x.Role ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Code).OrderBy(c => c, StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الجرسُ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
