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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// التكافؤُ الحيُّ لأبوابِ السجلِّ (المرحلةُ 4أ ثمَّ 4ب فالطورُ ٥ من #15): الحارسُ النصيُّ
/// يقرَأُ الشجرةَ، وهذا يقرَأُ البابَ نفسَهُ بعدَ أن بناهُ الكتالوجُ. الأدوارُ السبعةُ تُقرَعُ بها
/// أبوابُ السجلِّ كلُّها، فلا بابٌ يُعلَنُ محوَّلًا وسلوكُهُ لم يُقسْ عليه. والعددُ يُقرَأُ من
/// «LedgerDoors» نفسِها في الأسفلِ لا من هذا الشرحِ، لئلا يهرمَ رقمٌ هنا مع كلِّ موجةٍ.
///
/// المقيسُ أربعةُ أمورٍ، والقرارُ كلُّهُ في «RoleListRatchetTests.LedgerDoors» لا في نسخةٍ
/// ثانيةٍ هنا: ١) منحُ القاعدةِ الحيَّةِ لكلِّ رمزٍ = الأدوارُ المسجَّلةُ ناقصةَ الإدارةِ،
/// فلا اتساعَ ولا تضييقَ. والبابُ يُقاسُ كما يُقرَعُ: الرموزُ داخلَ السمةِ الواحدةِ اتحادٌ
/// («OR» في «HasPermission»)، والسماتُ الراكَبةُ على الفعلِ الواحدِ تقاطعٌ («AllowMultiple»
/// عندَ MVC: كلُّ سمةٍ شرطٌ مستقلٌّ)، فسطرُ «And» في السجلِّ يُحاسَبُ بمَن يقرَعُ السماتِ
/// كلَّها لا بأحدِها. ٢) لكلِّ بابٍ × دورٍ: مَن كانَ يقرَعُ يعبرُ، ومَن لم يكن يُرفَضُ
/// ب٤٠٣ تسمي رموزَ بابِهِ. ٣) عقدُ العميلِ لم يتأثرْ: مجهولٌ ← ٤٠١، وتوكنُ بوابةٍ ← رفضٌ قبلَ
/// الكتالوجِ ولو كانتِ البطاقةُ بطاقةَ إدارةٍ. ٤) البابُ صارَ بيدِ شاشةِ الصلاحياتِ: «لا»
/// فرديةٌ تُغلِقُهُ عمّن منحتْهُ إيّاهُ القالبُ، و«نعم» فرديةٌ تفتحُهُ لمَن لا قالبَ لهُ.
///
/// قاعدةٌ رميةٌ واحدةٌ لكلِّ المصفوفةِ — لا دورةُ إنشاءِ مخططٍ زائدةٌ، ولا مسٌّ بالإنتاجِ:
/// الاسمُ فريدٌ لكلِّ تشغيلٍ وتُنزَعُ القاعدةُ في النهايةِ.
/// </summary>
public sealed class ConvertedDoorParityTests : IAsyncLifetime
{
    // الأدوارُ التي تُقرَعُ بها الأبوابُ: خمسةُ قوالبَ + الإدارةُ المتجاوزةُ + دورٌ خارجَ
    // الكتالوجِ يمثّلُ كلَّ من لا يملكُ رمزًا (كـ«مشرفٍ» يُنشؤُهُ مالكُ القاعدةِ).
    private static readonly string[] CatalogTemplates =
        { "Employee", "Support", "Accountant", "Technician", "SalesPerson" };

    private static readonly string[] ProbedRoles =
        { "Admin", "Employee", "Support", "Accountant", "Technician", "SalesPerson", "Supervisor" };

    /// <summary>
    /// سطرُ المنحِ في القوالبِ الخمسةِ: الرقمُ يُقرَأُ من جدولِ القرارِ في
    /// «RoleListRatchetTests» لا من نسخةٍ مستقلّةٍ هنا، لأنَّ ثلاثَ طبقاتٍ تقيسُ منحًا
    /// واحدًا. تحرَّكَ من ١١٧ إلى ١٢٢ (دفعةُ 4ب) ف١٢٥ (الدفعةُ الرابعةُ) ف١٢٩ (م٤ من #422:
    /// أربعةُ أبوابٍ كانتْ نصَّها يسمّي الموظفَ، فالمنحُ حفظُ يدٍ كانتْ داخلَها لا فتحُها)
    /// ف١٣٦ (م٥: خمسٌ للمحاسبِ واثنتانِ للموظفِ، كلُّها قوائمُ رفوفٍ كانتْ تسمّي صاحبَها)
    /// ف١٤٧ (م٦: خمسةٌ للمحاسبِ ومثلُها للنافذةِ وواحدٌ لموظفِ المبيعاتِ، وكلُّها أبوابُ
    /// مالٍ كانتْ نصَّ قائمتِها يسمّيه، وبابا الحذفِ فيها لا قالبَ لهما)
    /// ف١٤٨ (م٧: منحةٌ تقنيةٌ واحدةٌ لجردِ الشبكةِ، وحاجزُ الوصلاتِ سقَطَ بما يحملُهُ رمزا
    /// «ptp.view» و«ptp.manage» سلفًا، وبابا التحكمِ والاستيرادِ لا قالبَ لهما)
    /// ف١٥٢ (م٨: ثلاثُ منحٍ للبطاقةِ الجامعةِ — النافذةُ والدائرةُ والتقنيُّ — كانتْ داخلَ
    /// نصِّ الصنفِ، ومنحةٌ للموزّعينَ بيدِ المحاسبِ؛ وستَّةُ أبوابٍ سقَطَتْ بلا سطرٍ لأنَّ
    /// رموزَها لا قالبَ لهُا: أربعةٌ رموزُها جديدةٌ واثنتانِ — شرائحُ السرعةِ والإعداداتُ —
    /// رمزاهُما قائمانِ في الكتالوجِ بيدَ الإدارةِ وحدَها)
    /// ف١٥٥ (دمجُ شجرةِ #15 في هذا السجلِّ: ثلاثُ سطورٍ للمحاسبِ
    /// «cashboxes.custody.override» و«cashboxes.rate.override» و«cashboxes.scope.wide» هي
    /// أثرُ إلغاءِ التجاوزِ الضمنيِّ — من كانَ يعبرُ باسمِهِ يعبرُ برمزِهِ — لا يدٌ على بابٍ
    /// لم يعبرْهُ، و«ledger.import.undo» لا قالبَ لهُ كما كانَ بابُهُ).
    /// </summary>
    private static readonly int SeedGrantRows = RoleListRatchetTests.SeedGrantTotal;

    private static ServerVersion _serverVersion;

    private readonly string _adminConnectionString;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;
    private ServiceProvider _provider;

    public ConvertedDoorParityTests()
    {
        var server = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _adminConnectionString = new MySqlConnectionStringBuilder(server) { Database = "" }.ToString();
        _databaseName = $"shamstc_parity_{Guid.NewGuid():N}";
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

    /// <summary>
    /// المصفوفةُ كاملةٌ في تشغيلٍ واحدٍ: الفشلُ يُجمَعُ لا يُوقَفُ عندَ أولِهِ، فتُرى أبوابٌ
    /// انقلبتْ دفعةً واحدةً بدلَ جولةٍ لكلِّ بابٍ — وهو شرطُ المالكِ في عدمِ تكرارِ القاعدةِ.
    /// </summary>
    [MySqlFact]
    public async Task ConvertedDoors_LedgerMatrix_BehavesAsTheRecordedRoleLists()
    {
        var doors = RoleListRatchetTests.LedgerDoors;
        Assert.Equal(124, doors.Length);

        var failures = new List<string>();
        var gateCalls = 0;

        // ===== ١) منحُ القاعدةِ الحيَّةِ =====

        Dictionary<string, HashSet<string>> live;
        await using (var db = Context())
            live = await GrantsByRoleAsync(db);

        var templateRows = live
            .Where(kv => CatalogTemplates.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
            .Sum(kv => kv.Value.Count);
        Assert.Equal(SeedGrantRows, templateRows);

        // الأبوابُ ذاتُ السِمةِ البسيطةِ: حملةُ الرمزِ في القاعدةِ هم أصحابُ البابِ المسجَّلونَ.
        // بابُ السماتِ الراكَبةِ لا يُقاسُ رمزًا رمزًا لأنَّ يدَهُ تقاطعُ سِمةٍ مع سِمةٍ،
        // فيُترَكُ للحلقةِ العامةِ بعدَها.
        foreach (var code in doors.Where(d => d.Also is null && d.And is null).SelectMany(d => d.Codes)
                     .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal))
        {
            var holders = live
                .Where(kv => kv.Value.Contains(code, StringComparer.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var expected = HoldersOfRecordedRoles(code);

            if (!holders.SetEquals(expected))
                failures.Add($"رمزُ «{code}» في القاعدةِ بيدِ [{Join(holders)}] بدلَ [{Join(expected)}] — " +
                             "سجلُّ التحويلِ يسمّي أصحابًا غيرَ أصحابِ البابِ.");
        }

        // الأبوابُ ذاتُ الرمزينِ (OR): لا يُشتَقُّ أصحابُ الرمزِ الواحدِ من السجلِّ لأنَّ
        // القائمةَ المسجَّلةَ تجمعُ الرمزَيْنِ، فلا يُقاسُ إلا اتحادُهُما.
        foreach (var door in doors.Where(d => d.Also is not null || d.And is not null))
        {
            var stacks = StackedAttributes(door);
            var holders = live
                .Where(kv => stacks.All(attr => attr.Any(c => kv.Value.Contains(c, StringComparer.OrdinalIgnoreCase))))
                .Select(kv => kv.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var expected = RecordedOwners(door);
            if (!holders.SetEquals(expected))
                failures.Add($"بابُ «{door.File}:{door.Anchor}» برمزيهِ {StackedText(door)} في القاعدةِ " +
                             $"بيدِ [{Join(holders)}] بدلَ [{Join(expected)}] — unionٌ لا يساوي أصحابَ القائمةِ القديمةِ.");
        }

        // ===== ٢) البابُ لكلِّ دورٍ =====

        var users = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var role in ProbedRoles)
            users[role] = await StaffAsync($"parity_{role.ToLowerInvariant()}", role);

        foreach (var door in doors)
        {
            var where = $"{door.File}:{door.Anchor}";
            var recorded = door.RecordedRoles
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (var role in ProbedRoles)
            {
                gateCalls++;
                // البابُ كما يُقرَعُ في طلبٍ حقيقيٍّ: سِمةٌ ثمَّ سِمةٌ، وأولُ سمةٍ ترفضُ هي
                // التي تسمّي رموزَها في الجوابِ — لا السمةُ التي تليها ولا unionُ السمتينِ.
                var (result, rejecting) = await GateStackAsync(users[role], role, "employee", StackedAttributes(door));
                var wasAllowed = string.Equals(role, "Admin", StringComparison.Ordinal) ||
                                 recorded.Contains(role, StringComparer.Ordinal);

                if (wasAllowed && result is null) continue;

                if (!wasAllowed && result is ObjectResult rejection)
                {
                    if (rejection.StatusCode != 403)
                    {
                        failures.Add($"{where} دورُ «{role}»: رفضٌ برمزِ {rejection.StatusCode} لا ٤٠٣.");
                    }
                    else
                    {
                        var payload = JsonSerializer.Serialize(rejection.Value);
                        var unnamed = rejecting.Where(c => !Ordinally(payload, c)).ToList();
                        if (unnamed.Count > 0)
                            failures.Add($"{where} دورُ «{role}»: ٤٠٣ لا تسمي [{Join(unnamed)}] فلا تُدرَكُ في الشاشةِ.");
                    }

                    continue;
                }

                failures.Add($"{where} دورُ «{role}»: كانَ «{(wasAllowed ? "يدخلُ" : "يُرفَضُ")}" +
                             $"» والبابُ اليومَ {Describe(result)} — {door.RecordedRoles} ← {StackedText(door)}.");
            }
        }

        // ===== ٣) عقدُ العميلِ والمجهولِ =====

        foreach (var door in doors)
        {
            var where = $"{door.File}:{door.Anchor}";

            gateCalls += 2;
            var anonymous = await GateAsync(null, null, "employee", door.OrCodes);
            if (anonymous is not UnauthorizedResult)
                failures.Add($"{where} بلا هويَّةٍ: الجوابُ {Describe(anonymous)} لا ٤٠١.");

            var portal = await GateAsync(users["Admin"], "Admin", "client", door.OrCodes);
            if (portal is not ForbidResult)
                failures.Add($"{where} توكنُ بوابةِ العميلِ عبرَ إلى {StackedText(door)} بجوابِ {Describe(portal)}: " +
                             "عقدُ «Client» انقلبَ، والحاجزُ الأولُ نزَعَ أو أُجِّلَ.");
        }

        // ===== ٤) البابُ بيدِ شاشةِ الصلاحياتِ =====

        // (أ) Employee يقرَعُ «stock.transfer» بالقالبِ، فتُرفَعُ عنهُ بيدِ الإدارةِ.
        var transfer = doors.First(d => string.Equals(d.Code, "stock.transfer", StringComparison.Ordinal));
        Assert.True(await GateAsync(users["Employee"], "Employee", "employee", transfer.Codes) is null,
            "المنحُ القالبِيُّ لم يمرَّ أصلاً، فقياسُ الفرديِّ بلا معنى.");

        await DenyAsync(users["Employee"], transfer.Code);
        gateCalls++;
        var denied = await GateAsync(users["Employee"], "Employee", "employee", transfer.Codes);
        if (denied is not ObjectResult { StatusCode: 403 })
            failures.Add($"فرديٌّ: «لا» على «{transfer.Code}» لم تُغلِقِ البابَ عن Employee " +
                         $"({Describe(denied)}) — الرمزُ ما زالَ نصَّ دورٍ لا صلاحيةً.");

        // (ب) Supervisor لا قالبَ لهُ، فمنحُهُ الرمزَ من الشاشةِ يفتحُ بابًا واحدًا لا غيرَهُ.
        await GrantAsync(users["Supervisor"], "reports.view");
        gateCalls++;
        if (await GateAsync(users["Supervisor"], "Supervisor", "employee", "reports.view") is not null)
            failures.Add("فرديٌّ: «نعم» على «reports.view» لم تفتحِ البابَ للمشرفِ — الشاشةُ لا تُمنِحُ شيئًا.");

        gateCalls++;
        if (await GateAsync(users["Supervisor"], "Supervisor", "employee", "backup.manage") is not ObjectResult)
            failures.Add("فرديٌّ: منحُ «reports.view» تسرَّبَ إلى «backup.manage» — الرمزُ لم يعدْ مستقلًّا.");

        Assert.True(failures.Count == 0,
            $"التكافؤُ الحيُّ انخرَقَ في {failures.Count} من {gateCalls} قياسًا:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    // ==================== الأداةُ ====================

    private AppDbContext Context() => new(_options, _secrets);

    /// <summary>
    /// الأدوارُ التي سجلَها السجلُّ لهذا الرمزِ، بلا الإدارةِ فإنّها تتجاوزُ الفحصَ.
    /// </summary>
    private static HashSet<string> HoldersOfRecordedRoles(string code) =>
        RoleListRatchetTests.LedgerDoors
            .Where(d => string.Equals(d.Code, code, StringComparison.Ordinal))
            .SelectMany(d => d.RecordedRoles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(r => !string.Equals(r, "Admin", StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// أصحابُ بابٍ برمزَيْنِ: القائمةُ المسجَّلةُ هي الوحدةُ المقاسةُ، لأنَّ «OR» في السمةِ
    /// يجعلُ الرمزَ الواحدَ أوسعَ أو أضيقَ من البابِ — لا يُشتَقُّ من الرمزِ بل يُجمَعُ منها.
    /// </summary>
    private static HashSet<string> RecordedOwners(RoleListRatchetTests.Door door) =>
        door.RecordedRoles
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => !string.Equals(r, "Admin", StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>البابُ كما يقرؤُهُ الطلبُ الداخلُ: الحاجزُ الحقيقيُّ فوقَ محقّقٍ يسألُ القاعدةَ.</summary>
    private async Task<IActionResult> GateAsync(int? userId, string role, string type, params string[] codes)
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
        await new HasPermissionAttribute(codes).OnAuthorizationAsync(filter);
        return filter.Result;
    }

    /// <summary>
    /// أسطواناتُ البابِ كما يقرؤها MVC: سِمةُ الاتحادِ أولًا، ثمَّ سِمةٌ لكلِّ رمزٍ راكبٍ.
    /// الترتيبُ غيرُ مُختلَقٍ — فالحاجزُ يتوقّفُ عندَ أولِ سمةٍ ترفضُ، وما يُرفَعُ في الجوابِ
    /// هو رموزُها هي لا رموزُ البابِ كلِّها.
    /// </summary>
    private static string[][] StackedAttributes(RoleListRatchetTests.Door door) =>
        new[] { door.OrCodes }
            .Concat((door.And ?? Array.Empty<string>()).Select(c => new[] { c }))
            .ToArray();

    /// <summary>البابُ مرسومًا: أقواسٌ للسمةِ الواحدةِ، و«∧» بين السِمتينِ فلا يُقرَأُ unionًا.</summary>
    private static string StackedText(RoleListRatchetTests.Door door) =>
        string.Join(" ∧ ", StackedAttributes(door).Select(attr => "[" + string.Join(",", attr) + "]"));

    /// <summary>
    /// قرعُ البابِ سِمةً سِمةً: العبورُ عبورُ كلِّ سمةٍ، والرفضُ أوّلُ رفضٍ برمزِهِ المُسمَّى.
    /// لا يُجمَعُ الرموزُ في سِمةٍ واحدةٍ لأنَّ ذلكَ يفتحُ تقاطعًا بابًا — وهو ما منعَ التوسعةَ.
    /// </summary>
    private async Task<(IActionResult? Result, string[] RejectingCodes)> GateStackAsync(
        int? userId, string role, string type, string[][] stacks)
    {
        foreach (var codes in stacks)
        {
            var result = await GateAsync(userId, role, type, codes);
            if (result is not null) return (result, codes);
        }

        return (null, Array.Empty<string>());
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

    private async Task DenyAsync(int userId, string code) => await SetAsync(userId, code, false);

    private async Task GrantAsync(int userId, string code) => await SetAsync(userId, code, true);

    private async Task SetAsync(int userId, string code, bool granted)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PermissionService>().SetUserPermissionsAsync(userId,
            new[] { new UserPermissionItem { Code = code, IsGranted = granted } });
    }

    private static async Task<Dictionary<string, HashSet<string>>> GrantsByRoleAsync(AppDbContext db) =>
        (await db.RolePermissions.Select(rp => new { rp.Role, Code = rp.Permission.Code }).ToListAsync())
            .GroupBy(x => x.Role ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

    private static bool Ordinally(string? haystack, string needle) => OrdinalText.In(needle, haystack);

    private static string Join(IEnumerable<string> values) =>
        string.Join(",", values.OrderBy(v => v, StringComparer.OrdinalIgnoreCase));

    private static string Describe(IActionResult? result) =>
        result is null ? "عبورٌ" : result.GetType().Name;

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: التكافؤُ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
