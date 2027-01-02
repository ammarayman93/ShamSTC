using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.backend.Controllers;
using ISPSystem.Controllers;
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
/// بابٌ ثانٍ للمصروفِ لم تقرَعْهُ شاشةٌ قطُّ: «POST /api/expenses» كانَ محروساً بقائمةٍ
/// نصيَّةٍ «Admin,Accountant,Employee»، بينما الطريقُ الذي تستخدمُهُ صفحةُ الماليةِ فعلًا
/// («/financial/expense») محروسٌ برمزٍ «expenses.create» منذَ الطورِ ٤، وكلاهُما ينادي
/// «ExpenseService.Create» نفسه. أيُّ قرارٍ في شاشةِ الأدوارِ يُغلِقُ طريقاً ويفتحُ الآخرَ،
/// والمقيسُ هنا ثلاثةُ أشياءَ: أنَّ الحارسَ رمزٌ على الطريقَيْنِ، أنَّ اليدَ الثالثةَ لم تكنْ
/// شاشةً بل مساراً خلفيَّاً، وأنَّ الشاشةَ صارَ بيدِها أن تفتحَ البابَ وتُغلِقَهُ بلا شيفرةٍ.
/// السجلُّ في «RoleListRatchetTests» يسمِّي العقدَ الجديدَ {Admin, Accountant} لا رقمَهُ فقط.
/// ومن دمجِ 2027-01-02 زادَتْ على هذا البابِ سِمةٌ ثانيةٌ برمزِ المسارِ الخلفيِّ وحدَهُ،
/// فالقِياسُ هنا على السماتِ كلِّها: سِمةٌ تُقرَأُ وحدها بابٌ يظنُّ الحارسُ أنَّهُ مغلقٌ.
/// </summary>
public sealed class ExpenseWriteDoorDbTests : IAsyncLifetime
{
    private const string CreateCode = "expenses.create";
    private const string VoucherCode = "expenses.voucher.create";

    private static readonly string[] ProbedRoles =
        { "Admin", "Employee", "Support", "Accountant", "Technician", "SalesPerson", "Supervisor" };

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private ServerVersion? _serverVersion;
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private ServiceProvider? _provider;

    public ExpenseWriteDoorDbTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_exp_{Guid.NewGuid():N}";
    }

    // ==================== ١) الحارسُ رمزٌ على الطريقَيْنِ ====================

    /// <summary>
    /// قِياسٌ على السمةِ لا على النصِّ: «params string[]» تُقرَأُ من الحقلِ الخاصِّ، فالحارسُ
    /// الذي يُطبَّقُ فعليًّا هو المسمَّى لا المكتوبُ في التعليقِ. الرمزُ المشتركُ على
    /// الطريقَيْنِ هو العقدُ: قرارٌ واحدٌ في شاشةٍ واحدةٍ يُغلِقُ المسارَيْنِ معًا. فوقَ
    /// «/api/expenses» سِمتانِ راكبتانِ («AllowMultiple = true» = AND)، والثانيةُ تسمِّي
    /// المسارَ الخلفيَّ وحدَهُ فسحبُها يُضيِّقُ ولا يُوسِّعُ — فمُقرَأُ السِمةِ الأولى
    /// وحدَها يتركُ سِمةً تُغلَقُ بها الشاشةُ بلا شاهدٍ.
    /// </summary>
    [Fact]
    public void BothExpenseWritePaths_GuardTheSameCatalogCode()
    {
        var api = AttributeCodesOf(typeof(ExpensesController), "Add");
        var financial = AttributeCodesOf(typeof(FinancialController), "AddExpense");

        // سِمتانِ لا سِمةٌ واحدةٌ برمزَيْنِ: التكديسُ عندَ MVC شرطٌ مستقلٌّ (AND) و«params»
        // داخلَ السِمةِ اتحادٌ (OR)، فشكلُ البابِ جزءٌ من العقدِ لا تفصيلٌ في سطرِهِ.
        Assert.Equal(2, api.Length);
        Assert.Equal(new[] { CreateCode }, Assert.Single(financial));

        Assert.Contains(CreateCode, api[0].Concat(api[1]), StringComparer.Ordinal);
        Assert.Equal(new[] { CreateCode, VoucherCode },
            api.SelectMany(a => a).OrderBy(c => c, StringComparer.Ordinal));
    }

    /// <summary>
    /// لا قائمةَ دورٍ بقيَتْ فوقَ البابِ: «Authorize(Roles» على فعلٍ ماليٍّ لا تُغلَقُ من
    /// شاشةِ الأدوارِ، ومن يُزَلْ من قالبِ الدورِ يظلُّ يعبرُ حتى يُعادَ بناءُ النظامِ.
    /// </summary>
    [Fact]
    public void ExpensePostBlock_KeepsNoRoleText()
    {
        var source = StripComments(File.ReadAllText(RepoFile("Controllers", "ExpensesController.cs")));
        var block = GuardBlock(source, "Add");

        Assert.True(block.Contains($"[HasPermission(\"{CreateCode}\")]", StringComparison.Ordinal),
            "بابُ «POST /api/expenses» لا يسمِّي رمزَ الكتالوجِ، فلا قرارَ في الشاشةِ يُغلِقُهُ.");
        Assert.DoesNotContain("[Authorize(Roles", block, StringComparison.Ordinal);
    }

    /// <summary>
    /// الكتابةُ لا تُدرَكُ من البابِ وحدَهُ: «ExpenseService.Create» منفذٌ واحدٌ، فمَن يبنِ
    /// منفذاً ثالثاً في خدمةٍ أخرى يخرُجُ عن الرمزِ في صمتٍ. القياسُ عددُ مواضعِ النداءِ في
    /// المتحكِّماتِ: بابانِ محروسانِ لا ثالثَ لَهما.
    /// </summary>
    [Fact]
    public void ExpenseWrite_HasExactlyTheTwoGuardedCallSites()
    {
        var callers = new List<string>();
        foreach (var file in Directory.GetFiles(RepoDir("Controllers"), "*.cs"))
        {
            var hits = System.Text.RegularExpressions.Regex
                .Matches(StripComments(File.ReadAllText(file)), @"_expenses\.Create\(").Count;
            if (hits > 0) callers.Add($"{Path.GetFileName(file)}×{hits}");
        }

        Assert.Equal("ExpensesController.cs×1,FinancialController.cs×1",
            string.Join(",", callers.OrderBy(c => c, StringComparer.Ordinal)));
    }

    // ==================== ٢) اليدُ الثالثةُ لم تكنْ شاشةً ====================

    /// <summary>
    /// التضييقُ يحتاجُ شاهداً: من يزيلْ يداً يعملُ بها موظفٌ كسرَ الشاشةَ لا أمنَها. الواجهةُ
    /// كلُّها لا تذكُرُ مسارَ «/expenses» (قيسَ على «frontend/src» كلِّهِ)، وتقرَعُ الطريقَ
    /// المحروسَ برمزٍ — فاليدُ التي خرجَتْ كانتْ نصًّا في قائمةِ دورٍ لا زرّاً في شاشةٍ.
    /// </summary>
    [Fact]
    public void NoScreenCallsThisPath_TheLiveOneIsTheGuardedEndpoint()
    {
        var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "frontend", "src"), "*.*",
                SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(files.Count > 40, $"لم تُقرأِ الواجهةُ كما يُفترضُ ({files.Count} ملفًا).");

        var callers = files
            .Where(f => StripTypeComments(File.ReadAllText(f)).Contains("/expenses", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(callers.Count == 0,
            "شاشةٌ تقرَعُ «/api/expenses»، فتقييدُ البابِ يكسرُ عملَها لا يُغلِقُ مساراً ميتاً: "
            + string.Join("، ", callers));

        var financial = files
            .Select(f => StripTypeComments(File.ReadAllText(f)))
            .Any(t => t.Contains("/financial/expense", StringComparison.Ordinal));
        Assert.True(financial,
            "زالتِ الطريقةُ التي تسمِّيها صفحةُ الماليةِ، فلا معنى لمقارنةِ البابَيْنِ.");
    }

    // ==================== ٣) الأيدِي الحيَّةُ والشاشةُ ====================

    /// <summary>
    /// المصفوفةُ في قاعدةٍ واحدةٍ: لا يدٌ تعبرُ اليومَ لم تكنْ مقرَّرةً في السجلِّ، والرمزُ في
    /// القاعدةِ بيدِ المحاسبِ وحدَهُ (والإدارةُ تتجاوزُ بالفحصِ لا بالمنحِ). ثمَّ قرارُ الشاشةِ:
    /// منحٌ فرديٌّ يفتحُ البابَ لمَن لا قالبَ لهُ، ونزعٌ يُغلِقُهُ — وهوَ الفرقُ بينَ رمزٍ
    /// وحاجزِ دورٍ نصٍّ لا تُطيلُ الشاشةُ يدَهُ.
    /// </summary>
    [MySqlFact]
    [Trait("Layer", "db")]
    public async Task LiveHands_MatchTheRecordedDoor_TheScreenOpensAndCloses()
    {
        await using (var db = Context())
        {
            var holders = await db.RolePermissions
                .Where(r => r.Permission.Code == CreateCode)
                .Select(r => r.Role)
                .ToListAsync();

            Assert.Equal("Accountant", string.Join(",", holders
                .Where(h => !string.Equals(h, "Admin", StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => h, StringComparer.OrdinalIgnoreCase)));
        }

        var users = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var role in ProbedRoles)
            users[role] = await StaffAsync(role);

        foreach (var role in ProbedRoles)
        {
            var expected = string.Equals(role, "Admin", StringComparison.Ordinal)
                           || string.Equals(role, "Accountant", StringComparison.Ordinal);
            var result = await GateAsync(users[role], role);

            if (expected)
                Assert.True(result is null, $"«{role}»: السجلُّ يقولُ يعبرُ والبابُ ردَّ {Describe(result)}.");
            else
            {
                var refusal = Assert.IsType<ObjectResult>(result);
                Assert.Equal(403, refusal.StatusCode);
                Assert.Contains(CreateCode, NamesRequired(refusal), StringComparer.Ordinal);
            }
        }

        // بوابةٌ بلا هويَّةٍ: ٤٠١ قبلَ الكتالوجِ، وسندُ العميلِ لا يعبرُ إلى بابِ موظفٍ.
        Assert.IsType<UnauthorizedResult>(await GateAsync(null, null));
        Assert.IsType<ForbidResult>(await GateAsync(users["Admin"], "Admin", "client"));

        var clerk = users["Employee"];
        await SetAsync(clerk, granted: true);
        Assert.True(await GateAsync(clerk, "Employee") is null,
            "منحٌ فرديٌّ من الشاشةِ لم يفتحِ البابَ، فالرمزُ ما زالَ نصَّ دورٍ لا صلاحيةً.");

        await SetAsync(clerk, granted: false);
        Assert.IsType<ObjectResult>(await GateAsync(clerk, "Employee"));
    }

    // ==================== الأداةُ ====================

    private AppDbContext Context() => new(_options!, _secrets!);

    private static string[] NamesRequired(ObjectResult refusal)
    {
        var payload = refusal.Value!.GetType().GetProperty("required")?.GetValue(refusal.Value)
            as string[] ?? Array.Empty<string>();
        return payload;
    }

    private static string Describe(IActionResult? result) => result switch
    {
        null => "عبورٌ",
        UnauthorizedResult _ => "٤٠١",
        ForbidResult _ => "حاجزُ العميلِ",
        ObjectResult obj => $"{obj.StatusCode}",
        _ => result.GetType().Name
    };

    /// <summary>الحارسُ الحقيقيُّ فوقَ محقّقٍ يسألُ القاعدةَ الحيَّةَ، لا نسخةٌ مختبريَّةٌ منهُ.</summary>
    private async Task<IActionResult?> GateAsync(int? userId, string? role, string type = "employee")
    {
        using var scope = _provider!.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = userId == null || role == null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()),
                new Claim(ClaimTypes.Role, role),
                new Claim("Type", type),
            }, "TestAuth"));

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());
        await new HasPermissionAttribute(CreateCode).OnAuthorizationAsync(filter);
        return filter.Result;
    }

    private async Task<int> StaffAsync(string role)
    {
        await using var db = Context();
        var user = new User
        {
            Username = $"exp{Guid.NewGuid():N}".Substring(0, 24),
            Password = "not-a-real-hash",
            FullName = $"يدُ قياسٍ من {role}",
            Role = role,
            Status = "Active",
            BranchScope = "All",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task SetAsync(int userId, bool granted)
    {
        using var scope = _provider!.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PermissionService>().SetUserPermissionsAsync(userId,
            new[] { new UserPermissionItem { Code = CreateCode, IsGranted = granted } });
    }

    /// <summary>
    /// رموزُ كلِّ سِمةٍ فوقَ الفعلِ في سطرٍ مستقلٍّ: «AllowMultiple = true» في
    /// «HasPermissionAttribute»، فـ«GetCustomAttribute» المفردُ يرمي
    /// «AmbiguousMatchException» على بابٍ راكبِ السماتِ، وقراءةُ الأولى وحدَها تُخفي سِمةً
    /// تُغلَقُ بها الشاشةُ. الشكلُ الجمعِيُّ (سِمةٌ برمزَيْنِ) لا يُقرَأُ تكديسًا.
    /// </summary>
    private static string[][] AttributeCodesOf(Type controller, string action)
    {
        var method = controller.GetMethod(action);
        Assert.NotNull(method);
        var codesField = typeof(HasPermissionAttribute)
            .GetField("_codes", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var attributes = method!.GetCustomAttributes<HasPermissionAttribute>(inherit: false).ToList();
        Assert.NotEmpty(attributes);
        return attributes.Select(a => (string[])codesField.GetValue(a)!).ToArray();
    }

    /// <summary>وسومُ الفعلِ كما تقفُ فوقَ إعلانِهِ: الحارسُ يُقرَأُ من الشيفرةِ لا من ذاكرةٍ.</summary>
    private static string GuardBlock(string source, string action)
    {
        var lines = source.Split('\n');
        var pattern = $@"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+{action}\s*\(";
        var index = Array.FindIndex(lines,
            l => System.Text.RegularExpressions.Regex.IsMatch(l, pattern));
        Assert.True(index >= 0, $"لا فعلَ باسمِ «{action}» في الملفِ: تغيَّرَ الاسمُ أم الصنفُ؟");

        var collected = new List<string>();
        for (var i = index - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("[", StringComparison.Ordinal)) break;
            collected.Insert(0, trimmed);
        }

        Assert.True(collected.Count > 0,
            $"لا وسومَ فوقَ «{action}»: الحارسُ زالَ أو نزَلَ تحتَ الإعلانِ فلا يُطبَّقُ.");
        return string.Join("\n", collected);
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقودٌ: {candidate}");
        return candidate;
    }

    private static string RepoDir(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(Directory.Exists(candidate), $"مجلَّدٌ مفقودٌ: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlocks = System.Text.RegularExpressions.Regex.Replace(source, @"/\*.*?\*/", "",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(withoutBlocks, @"//[^\n]*", "");
    }

    /// <summary>شروحُ TypeScript خارجةٌ: تعليقٌ يذكرُ مساراً ليسَ نداءً في الشاشةِ.</summary>
    private static string StripTypeComments(string source)
    {
        var withoutBlocks = System.Text.RegularExpressions.Regex.Replace(source, @"/\*.*?\*/", "",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(withoutBlocks, @"//[^\n]*", "");
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;

        IsolatedMySqlGuard.RequireDatabase(_databaseName);

        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await using var create = new MySqlCommand(
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", connection);
            await create.ExecuteNonQueryAsync();
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = _databaseName
        }.ToString();

        _serverVersion = ServerVersion.AutoDetect(_connectionString);
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _serverVersion).Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        await using (var db = Context())
        {
            await db.Database.EnsureCreatedAsync();
            PermissionSeed.Seed(db);
            await db.SaveChangesAsync();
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
        if (string.IsNullOrEmpty(_connectionString)) return;

        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", connection);
        await drop.ExecuteNonQueryAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: الأيدِي تُقاسُ على كتالوجٍ حيٍّ لا على نصٍّ.";
        }
    }
}
