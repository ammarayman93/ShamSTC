using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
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
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الطورُ السابعُ من #15: تحريرُ قالبِ دورٍ يسريَ في الطلبِ التالي، لا بعدَ خمسِ دقائقَ ولا
/// بعدَ إعادةِ نشرٍ. قبلَ هذا الطورِ كانَ كاتبُ «RolePermissions» الوحيدُ هو
/// «PermissionSeed.SyncRolePermissions» الإضافيَّ، فتحريرُ الشاشةِ قرارُ إعداداتٍ لا قرارُ طلبٍ.
///
/// المقيسُ أربعةُ أمورٍ على قاعدةٍ رميةٍ: ١) الكاشُ بائتٌ حقّاً — من غيَّرَ المنحَ في القرصِ لا
/// يراهُ الحارسُ في الطلباتِ التالية، فلا يُصلَحُ عيبٌ لم يُقَسْ. ٢) البوابةُ الجديدةُ تُسقطُ
/// قوائمَ حامليِ الدورِ كلِّهِم فتُقرَأُ القائمةُ من أولِ طلبٍ، وتُسمُّي عددَ الأيدي التي
/// أُسقِطَتْ فلا يبقى التحريرُ دعوى بلا شاهدٍ. ٣) الجلسةُ لا تُبطَلُ (ق٥=ج من قراراتِ المالكِ):
/// البطاقةُ تُقرَأُ من صفِّ الموظفِ لا من جدولِ المنحِ، فتغييرُ قالبٍ لا يمسُّ العمودَ ولا
/// البصمةَ ولا يُخرِجُ موظفاً من دخلِهِ. ٤) الرفضُ قرارٌ كاملٌ: دورٌ خارجَ الكتالوجِ، و«Admin»
/// بأيِّ رسمٍ، ورمزٌ لا تعريفَ لهُ، وقائمةٌ غائبةٌ — تُرَدُّ كلها بلا سطرٍ ناقصٍ ولا نصفِ كتابةٍ.
///
/// والحدُّ مقسٌّ عليهِ لا متجاهَلٌ: البذرُ إضافيٌّ، فما ينزعُهُ التحريرُ يعودُ عندَ أولِ
/// إقلاعٍ بعدَ النشرِ. الاختبارُ الأخيرُ يسمِّي هذا بعينِهِ كي لا يُقرَأَ التحريرُ «قراراً
/// أبديّاً»، والحلُّ موثَّقٌ في docs/authorization.md لا مخبَّأٌ في الشيفرةِ.
/// </summary>
public sealed class RoleTemplateWriteDbTests : IAsyncLifetime
{
    /// <summary>
    /// عددُ أزواجِ (دور ↔ صلاحيةٍ) التي يزرعُها الكتالوجُ: مأخوذٌ من جدولِ الحارسِ، لا من
    /// رقمٍ يُعادُ كتابتُهُ هنا. كلُّ ما في هذه الطبقةِ يُقاسُ على قالبٍ حيٍّ، فلو تُرِكَ
    /// الرقمُ منفصلاً عن «GrantCountBaseline» لتحرَّكَ أحدُهما في التزامٍ وسقطَ الآخرُ.
    /// </summary>
    private static readonly int SeededGrants = RoleListRatchetTests.SeedGrantTotal;

    /// <summary>حجمُ قالبِ الموظفِ ثمَّ الدعمِ — من الجدولِ نفسِهِ، لا من مقياسٍ ثانٍ.</summary>
    private static readonly int EmployeeGrants = RoleListRatchetTests.GrantCountBaseline[StaffRoles.Employee];
    private static readonly int SupportGrants = RoleListRatchetTests.GrantCountBaseline[StaffRoles.Support];

    private const string Email = "template-probe@example.test";
    private const string UntouchedHash = "placeholder-not-a-real-hash";

    /// <summary>صلاحيةٌ في قالبِ الموظفِ يومَ القياسِ: إن زالَتِ القائمةُ وجبَ أن يُغلَقَ بابُها.</summary>
    private const string EmployeeDoorCode = "stock.transfer";

    private static ServerVersion _serverVersion;

    private string _adminConnectionString = "";
    private string _databaseName = "";
    private string _connectionString = "";
    private readonly string _jwtKey;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;
    private ServiceProvider _root;

    public RoleTemplateWriteDbTests()
    {
        _jwtKey = Convert.ToBase64String(Guid.NewGuid().ToByteArray()
            .Concat(Guid.NewGuid().ToByteArray()).ToArray());
    }

    public async Task InitializeAsync()
    {
        var server = IsolatedMySqlGuard.RequireServer();
        _databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_tpl_{Guid.NewGuid():N}");
        _adminConnectionString = new MySqlConnectionStringBuilder(server) { Database = "" }.ToString();
        _connectionString = new MySqlConnectionStringBuilder(server) { Database = _databaseName }.ToString();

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

        _root = BuildPlate();
    }

    public async Task DisposeAsync()
    {
        _root?.Dispose();
        if (string.IsNullOrWhiteSpace(_databaseName)) return;
        await using var cleanup = new MySqlConnection(_adminConnectionString);
        await cleanup.OpenAsync();
        await using var drop = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", cleanup);
        await drop.ExecuteNonQueryAsync();
    }

    // ====================================================== ١) العِدَّةُ: الكاشُ بائتٌ مقيسٌ لا مفترضٌ

    /// <summary>
    /// الشقُّ الذي بلاهُ هذا الطورُ، مُثبَتاً قبلَ أن يُدَّعى شفاؤُهُ: من محَا منحَ الموظفِ في
    /// القرصِ يدَياً بقيَ الحارسُ يفتحُ أبوابَ القالبِ كلَّها — أحدًا وثلاثينَ بابًا — في
    /// الطلباتِ التاليةِ. المقارنةُ مع
    /// سؤالٍ خامٍ على نفسِ اللوحةِ تُغلقُ التفسيرَ البديلَ — «ربَّما لا منحَ للموظفِ أصلاً» —
    /// فالقرصُ يقولُ صفراً والذاكرةُ تقولُ أحدًا وثلاثينَ في اللحظةِ نفسِها.
    /// </summary>
    [MySqlFact]
    public async Task SilentTemplateChange_IsNotVisible_ToTheGuard_OnTheNextRequests()
    {
        var id = await StaffAsync("tpl_stale", StaffRoles.Employee);

        var warmed = await EffectiveAsync(id);
        Assert.Equal(EmployeeGrants, warmed.Count);

        await using (var db = Context())
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM RolePermissions WHERE Role = 'Employee'");

        Assert.Equal(0, await GrantCountAsync(StaffRoles.Employee));

        // والذاكرةُ تُصرُّ على القديمِ حتى يسقطَ مفتاحُهُ: هذا هو الفرقُ بينَ «قرارُ نشرٍ»
        // و«قرارُ شاشةٍ»، وهوَ ثمانيَ تسعينَ مرةً من كلِّ مئةِ طلبٍ لمن خُفِّضَ قالبُهُ.
        var stale = await EffectiveAsync(id);
        Assert.Equal(EmployeeGrants, stale.Count);
        Assert.Contains(EmployeeDoorCode, stale, StringComparer.Ordinal);
        Assert.True(CacheHolds(id), "لم يُدفأْ مفتاحُ القائمةِ: قياسُ البُطلانِ يقيسُ قراءةً لا كاشاً.");

        var dropped = await InvalidateRoleAsync(StaffRoles.Employee);
        Assert.True(dropped >= 1, "لا يدَ أُسقِطَتْ قائمتُها مع أنَّ حاملَينِ للدورِ على اللوحةِ.");
        Assert.False(CacheHolds(id), "سقطَ الدورُ من القرصِ وبقيَ مفتاحُهُ في الذاكرةِ.");

        Assert.Empty(await EffectiveAsync(id));
    }

    // ====================================================== ٢) البوابةُ: السريانُ في الطلبِ التالي

    /// <summary>
    /// التحريرُ من بابِهِ: تُستبدَلُ القائمةُ، وتُسقطُ أيديَ حامليِ الدورِ كلِّهِم دونَ غيرِهم،
    /// فتقرَأُ الشاشةُ الجديدَ من أولِ طلبٍ، ويُغلَقُ بابُ الدورِ القديمِ عندَ الحاجزِ نفسِهِ
    /// الذي يقرؤُهُ الطلبُ الداخلُ لا في جوابِ الشاشةِ وحدَهُ. والدورُ الآخرُ لا يُمسُّ:
    /// «Support» يبقى لهُ قالبُهُ، فالإسقاطُ بالدورِ لا بمسحِ الذاكرةِ كلِّها.
    /// </summary>
    [MySqlFact]
    public async Task SetRoleTemplate_SyncsTheNextRequest_AndDropsOnlyThatRolesHolders()
    {
        var kept = await StaffAsync("tpl_kept", StaffRoles.Support);
        var moved = await StaffAsync("tpl_moved", StaffRoles.Employee);

        Assert.Equal(EmployeeGrants, (await EffectiveAsync(moved)).Count);
        var supportBefore = Sorted(await EffectiveAsync(kept));
        Assert.Equal(SupportGrants, supportBefore.Count);

        // الرمزُ مرسَلٌ مرّتينِ وبمسافةٍ وبفارغٍ: الشاشةُ تُرسِلُ ما في صناديقِها كما هو،
        // فمن أضافَ خانةٍ مرتينِ في قائمةٍ يدويةٍ لا يجبُ أن يُرفَضَ ولا أن يُمنَحَ مرّتينِ.
        using var scope = _root.CreateScope();
        var dropped = await scope.ServiceProvider.GetRequiredService<PermissionService>()
            .SetRoleTemplateAsync(StaffRoles.Employee,
                new[] { EmployeeDoorCode, " " + EmployeeDoorCode + " ", "", EmployeeDoorCode });

        Assert.True(dropped >= 1, "البوابةُ تُخرِجُ عدداً من الأيدي صفرَ مع أنَّ الموظفَ حاملٌ للدورِ.");
        Assert.False(CacheHolds(moved), "قالبُ الموظفِ تبدَّلَ ومفتاحُ قائمتِهِ لم يسقطْ.");

        var after = await EffectiveAsync(moved);
        Assert.Equal(new[] { EmployeeDoorCode }, after.ToArray());
        Assert.Equal(new[] { EmployeeDoorCode }, await GrantsAsync(StaffRoles.Employee));

        // والبابُ المحوَّلُ يُغلَقُ عندَ الحاجزِ نفسِهِ لا في جوابِ الشاشةِ فقط.
        var gate = await GateAsync(moved, StaffRoles.Employee, "stock.view");
        Assert.True(gate is ObjectResult { StatusCode: 403 },
            "صلاحيةٌ نزَعَها القالبُ ما زالتْ تفتحُ البابَ: " + Describe(gate));
        Assert.True(await GateAsync(moved, StaffRoles.Employee, EmployeeDoorCode) is null,
            "صلاحيةٌ منحَها القالبُ بقيَ بابُها مغلقاً: التحريرُ لا يُقرَأُ عندَ الحاجزِ.");

        // وقالبُ الدورِ الآخرِ لم يتأثرْ: الإسقاطُ بالدورِ لا بمسحِ الذاكرةِ كلِّها.
        Assert.Equal(supportBefore, Sorted(await EffectiveAsync(kept)));
        Assert.Equal(SupportGrants, await GrantCountAsync(StaffRoles.Support));
    }

    // ====================================================== ٣) ق٥=ج: الجلسةُ حيّةٌ بلا إبطالٍ

    /// <summary>
    /// هذا هو الفرقُ بينَ الإبطالِ الذي طُلبَ وبينَ الذي رُفِضَ (ق٥=ج): نزعُ صلاحيةٍ قرارٌ على
    /// القالبِ لا على البطاقةِ، فلا يخرُجُ موظفٌ من دخلِهِ ولا يُطرَدُ من نفسِهِ. البصمةُ هي
    /// الاسمِ والدورِ والحالةِ والمركزِ ونطاقِهِ — لا شيءُ منها في جدولِ المنحِ — فالسبيلُ
    /// لإبطالِ جلسةٍ من هنا هو مسُّ صفِّ الموظفِ، والقياسُ أنَّهُ لم يُمَسَّ: الورقةُ تُقبَلُ
    /// بعدَ التحريرِ كما قُبلَتْ قبلَهُ، والصفُّ حرفاً بحرفٍ.
    /// </summary>
    [MySqlFact]
    public async Task SetRoleTemplate_LeavesTheLiveSessionLive_AndTheCardByteIdentical()
    {
        var id = await StaffAsync("tpl_session", StaffRoles.Employee);
        var before = await CardAsync("tpl_session");
        var stampBefore = JwtService.SessionStamp(before);
        var paper = PaperOf(before);

        using (var warm = _root.CreateScope())
        {
            var beforeVerdict = await warm.ServiceProvider
                .GetRequiredService<StaffSessionAuthority>().VerifyAsync(paper);
            Assert.Equal(StaffSessionAuthority.Fate.Live, beforeVerdict.Fate);
            Assert.Equal(id, beforeVerdict.UserId);
        }

        using (var scope = _root.CreateScope())
            await scope.ServiceProvider.GetRequiredService<PermissionService>()
                .SetRoleTemplateAsync(StaffRoles.Employee, new[] { EmployeeDoorCode });

        var after = await CardAsync("tpl_session");
        Assert.Equal(stampBefore, JwtService.SessionStamp(after));
        Assert.Equal(before.Role, after.Role);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.BranchId, after.BranchId);
        Assert.Equal(before.BranchScope, after.BranchScope);
        Assert.Equal(before.Password, after.Password);
        Assert.Equal(UntouchedHash, after.Password);

        using var recheck = _root.CreateScope();
        var verdict = await recheck.ServiceProvider
            .GetRequiredService<StaffSessionAuthority>().VerifyAsync(paper);
        Assert.Equal(StaffSessionAuthority.Fate.Live, verdict.Fate);
        Assert.Equal(id, verdict.UserId);
    }

    // ====================================================== ٤) الرفضُ قرارٌ كاملٌ بلا نصفِ كتابةٍ

    /// <summary>
    /// أربعةُ أحكامٍ قبلَ أيِّ سطرٍ، والمقيسُ اثنانِ منها في كلِّ حالةٍ: الرمزُ المجهولُ رفضٌ
    /// لا تجاهلٌ (قالبُ الدورِ يُصَدَّقُ، فمن أرسلَ «clients.revew» يظنُّ أنَّهُ منحَها
    /// والموظفُ لا يفتحُ باباً)، والرفضُ لا يتركُ نصفَ كتابةٍ (الترتيبُ في الدالةِ هوَ الفرقُ
    /// بينَ «لم تُكتَبْ» و«كُتِبَ بعضُها»). ورسمُ الدورِ لا يحمي الإدارةَ: « ADMIN\t» هي
    /// الإدارةُ، ولو قُبِلَ قالبٌ عليها كانَ وهماً يكتبُهُ مديرٌ ثم يقرؤُهُ الحارسُ جاحداً.
    /// </summary>
    [MySqlFact]
    public async Task SetRoleTemplate_RefusesOffCatalogue_AndWritesNothingOnEveryRefusal()
    {
        var untouched = await GrantsAsync(StaffRoles.Employee);
        Assert.Equal(EmployeeGrants, untouched.Count);

        // الأسماءُ المقيسةُ بلا حركاتٍ: سطرُ السجلِّ والرسالةُ يُقارَنانِ ترتيبياً،
        // والحركةُ تسقطُ من المطابقةِ لا من المعنى.
        var cases = new (string Role, IReadOnlyCollection<string> Codes, string Named)[]
        {
            ("Supervisor", new[] { EmployeeDoorCode }, "Supervisor"),
            ("Client", new[] { EmployeeDoorCode }, "Client"),
            ("", new[] { EmployeeDoorCode }, "يسأل"),
            (StaffRoles.Admin, new[] { EmployeeDoorCode }, "تتجاوز"),
            (" ADMIN\t", new[] { EmployeeDoorCode }, "تتجاوز"),
            (StaffRoles.Employee, new[] { "clients.revew", EmployeeDoorCode }, "clients.revew"),
        };

        foreach (var (role, codes, named) in cases)
        {
            using var scope = _root.CreateScope();
            var ex = await Record.ExceptionAsync(() => scope.ServiceProvider
                .GetRequiredService<PermissionService>().SetRoleTemplateAsync(role, codes));

            Assert.True(ex is InvalidOperationException,
                "قالبٌ رُفِضَ بعطلٍ لا بقرارٍ للدورِ «" + StaffRoles.Quoted(role) + "»: " +
                (ex?.GetType().Name ?? "لا استثناءَ"));
            Assert.Contains(named, ex!.Message, StringComparison.Ordinal);

            Assert.Equal(untouched, await GrantsAsync(StaffRoles.Employee));
        }

        // والقائمةُ الغائبةُ قرارٌ لا قرارَ لهُ: فارغةٌ مرسلةٌ صراحةً تعني «لا منحَ للدورِ»،
        // أمّا انعدامُ القائمةِ كلِّها فإهمالُ حقلٍ في الجسمِ لا يُفَسَّرُ أبداً نزْعاً.
        IReadOnlyCollection<string>? absent = null;
        using (var scope = _root.CreateScope())
        {
            var nullEx = await Record.ExceptionAsync(() => scope.ServiceProvider
                .GetRequiredService<PermissionService>().SetRoleTemplateAsync(StaffRoles.Employee, absent!));
            Assert.True(nullEx is InvalidOperationException, "قائمةٌ غائبةٌ مرَّتْ بلا رفضٍ.");
            Assert.Contains("فارسل", nullEx!.Message, StringComparison.Ordinal);
        }
        Assert.Equal(untouched, await GrantsAsync(StaffRoles.Employee));
    }

    /// <summary>
    /// القائمةُ الفارغةُ قرارٌ مُسمًّى: صفرُ منحٍ للدورِ تُغلِقُ أبوابَهُ كلَّها على حاملِهِ،
    /// وتبقى الإدارةُ متجاوزةً لأنَّ تجاوزَها ليسَ منحاً في هذا الجدولِ. لو قُرِئَتِ الفراغُ
    /// «لم يُرسَلْ شيءٌ» لكانَ أنزلُ دوراً إلى لا شيءِ سهوَ لوحةِ مفاتيحَ في شاشةٍ.
    /// </summary>
    [MySqlFact]
    public async Task SetRoleTemplate_EmptyList_IsADecision_NotAnIgnoredField()
    {
        var id = await StaffAsync("tpl_empty", StaffRoles.Employee);
        var admin = await StaffAsync("tpl_admin", StaffRoles.Admin);

        using (var scope = _root.CreateScope())
            await scope.ServiceProvider.GetRequiredService<PermissionService>()
                .SetRoleTemplateAsync(StaffRoles.Employee, Array.Empty<string>());

        Assert.Equal(0, await GrantCountAsync(StaffRoles.Employee));
        var closed = await GateAsync(id, StaffRoles.Employee, EmployeeDoorCode);
        Assert.True(closed is ObjectResult { StatusCode: 403 },
            "قالبٌ أُفرِغَ عنوةً وبابُهُ ما زالَ مفتوحاً: " + Describe(closed));

        // ولا يتسرَّبُ النزْعُ إلى دورٍ آخرَ ولا إلى تجاوزِ الإدارةِ.
        Assert.Equal(SupportGrants, await GrantCountAsync(StaffRoles.Support));
        Assert.True(await GateAsync(admin, StaffRoles.Admin, EmployeeDoorCode) is null,
            "تجاوزُ الإدارةِ اختَفَى مع قالبِ الموظفِ: النزعُ تعدَّى صفَّهُ.");
    }

    // ====================================================== ٥) حدودُ الدورِ الخامِ: المسافةُ البادئةُ تُحسَبُ

    /// <summary>
    /// المطابقةُ في الذاكرةِ لا في SQL لأنَّ تسويةَ القرصِ أعمى عن طرفٍ من ثلاثةٍ:
    /// «utf8mb4_unicode_ci» تتغاضى عن المسافاتِ الأخيرةِ ولا تتغاضى عن البادئةِ، فسؤالٌ
    /// «Support» لا يردُّ صفَّ « Support» — والصفُّ كذلكَ في الإنتاجِ، وورقتُهُ تُقرَأُ
    /// «Support». فلو جالَ الإسقاطُ على SQL لَبقيتْ ذاكرةُ ذلكَ الموظفِ شهادةً بقالبٍ مضى،
    /// وهوَ عيبُ الطورِ الثالثِ داخلَ أداةِ الإصلاحِ. والدورُ الفارغُ لا يمسحُ الذاكرةَ كلَّها.
    /// </summary>
    [MySqlFact]
    public async Task InvalidateRole_CountsEverySpellingOfTheRole_AndRefusesABlank()
    {
        var spellings = new[]
        {
            StaffRoles.Support, " Support", "Support ", "SUPPORT", "support\u200B"
        };

        var ids = new List<int>();
        for (var i = 0; i < spellings.Length; i++)
        {
            var id = await StaffAsync($"tpl_dirty_{i}", spellings[i]);
            await EffectiveAsync(id);
            Assert.True(CacheHolds(id), "لم يُدفَّأْ مفتاحُ «" + spellings[i] + "» فلا يُقاسُ سقوطُهُ.");
            ids.Add(id);
        }

        var bystander = await StaffAsync("tpl_bystander", StaffRoles.Employee);
        await EffectiveAsync(bystander);

        Assert.Equal(0, await InvalidateRoleAsync("   "));
        Assert.True(CacheHolds(bystander), "دورٌ فارغٌ مسحَ ذاكرةَ غيرِهِ.");

        var dropped = await InvalidateRoleAsync(" support\u200B");
        Assert.Equal(spellings.Length, dropped);
        foreach (var id in ids)
            Assert.False(CacheHolds(id), "سقطَ القالبُ وبقيتْ قائمةُ حاملٍ برسمٍ وسِخٍ.");
        Assert.True(CacheHolds(bystander), "الموظفُ دُفِعَ ثمنَ تحريرِ التقنيِّ: الإسقاطُ تجاوزَ الدورَ.");
    }

    // ====================================================== ٦) حذفُ البطاقةِ يُسقِطُ دفترَها

    /// <summary>
    /// «perm:user:{Id}» يعيشُ بعدَ موتِ الصفِّ خمسَ دقائقَ، والحارسُ يسألُ القائمةَ بالمعرّفِ:
    /// نطاقُ المركزِ كانَ يُسقَطُ وحدَهُ فيُغلَقُ المركزُ ويُترَكُ الدفترُ مفتوحاً لمن يحملُ
    /// رقمَهُ — في مسارِ استعادةٍ أو إدراجٍ بمفتاحٍ صريحٍ. المطلوبُ صفرُ بقايا لا صفرُ قراءةٍ.
    /// </summary>
    [MySqlFact]
    public async Task DeleteStaff_DropsTheCachedListOfTheDeadCard()
    {
        var id = await StaffAsync("tpl_deleted", StaffRoles.Employee);
        Assert.Equal(EmployeeGrants, (await EffectiveAsync(id)).Count);
        Assert.True(CacheHolds(id), "لم تُدفَّأْ قائمةٌ أصلاً: لا شيءَ في القياسِ أن تُسقَطَ.");

        using var scope = _root.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<UserService>().Delete(id));

        Assert.False(CacheHolds(id), "البطاقةُ حُذِفَتْ وقائمتُها المحسوبةُ لها بقيَتْ في الذاكرةِ.");
    }

    // ====================================================== ٧) البابُ: كتابةٌ مُنسوبةٌ ورفضٌ مُسمًّى

    /// <summary>
    /// البابُ لا الخدمةُ وحدَها: كلُّ كتابةٍ تُنسَبُ في سجلِّ الأمانِ مع قائمتِها وعددِ الأيدي،
    /// ومن نزَعَ صلاحيةً ثم أنكرَ يجبُ أن يوجدَ سطرٌ يقولُ متى ومَن وبكم. والرفضُ لا يسبقُهُ
    /// سطرُ نجاحٍ ولا يليهِ كتابةٌ، ورسالتُهُ تصلُ الشاشةَ نصّاً لا رمزَ 500 يسمي عطلاً ما كانَ
    /// عطلاً — لأنَّ «LogRejection» يمسحُ المتتبِّعَ، فلو أُعيدَ البناءُ بعدَ الرفضِ لكانَ في
    /// القرصِ صلاحياتٌ شبحيةٌ وشاهدٌ بريءٌ.
    /// </summary>
    [MySqlFact]
    public async Task PermissionDoor_WritesAndAudits_OnRefusalAnswersFourHundred_AndWritesNothing()
    {
        await StaffAsync("tpl_door_witness", StaffRoles.Employee);

        using (var scope = _root.CreateScope())
        {
            var result = await Door(scope).SetRolePermissions(StaffRoles.Technician,
                new SetRolePermissionsDto { Permissions = new List<string> { "radio.view" } });

            Assert.Equal(200, StatusOf(result));
            var body = Assert.IsAssignableFrom<ApiResponse<object>>(((OkObjectResult) result).Value);
            var json = JsonSerializer.Serialize(body.Data);
            Assert.Contains("radio.view", json, StringComparison.Ordinal);
            Assert.Contains("invalidatedUsers", json, StringComparison.Ordinal);
            Assert.Contains("سَرَى", body.Message, StringComparison.Ordinal);
        }

        Assert.Equal(new[] { "radio.view" }, await GrantsAsync(StaffRoles.Technician));

        using (var scope = _root.CreateScope())
        {
            var refused = await Door(scope).SetRolePermissions("SuperAdmin",
                new SetRolePermissionsDto { Permissions = new List<string> { "radio.view" } });

            Assert.Equal(400, StatusOf(refused));
            Assert.Contains("SuperAdmin", MessageOf(refused), StringComparison.Ordinal);
        }

        var rows = await AuditAsync("RoleTemplateWrite");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Success", rows[0].Outcome);
        Assert.Contains("Technician", rows[0].Details ?? "", StringComparison.Ordinal);
        Assert.Equal("Denied", rows[1].Outcome);
        Assert.Contains("SuperAdmin", rows[1].Details ?? "", StringComparison.Ordinal);

        // ولا دورَ آخرَ مسَّتهُ الرفضةُ: قالبُ الموظفِ كما بذرَهُ الكتالوجُ.
        Assert.Equal(EmployeeGrants, await GrantCountAsync(StaffRoles.Employee));
    }

    // ====================================================== ٨) الحدُّ: البذرُ إضافيٌّ، فما نُزِعَ عادَ عندَ الإقلاعِ

    /// <summary>
    /// لا يُقالُ للمالكِ «التحريرُ أبديٌّ»، فيُقاسُ: «SyncRolePermissions» لا يحذفُ منحاً
    /// موجودةً في قالبِ البذرِ، فتدويرُ الحاويةِ يعيدُ كلَّ ما نزعتَهُ الشاشةُ ويترُكُ كلَّ ما
    /// أثبتَتْهُ. الاختيارُ على «stock.view» عمدٌ: رمزٌ ليسَ في قالبِ التقنيِّ أصلاً، فيُرى
    /// الاتجاهانِ في شاهدٍ واحدٍ — النازعُ يعودُ والمُثبَتُ يبقى. التحريرُ يسري فورَهُ ويبقى
    /// حتى أولِ إقلاعٍ بعدَ النشرِ، وهذا حكمُ البوابةِ لا عيبُها، ويُسمَّى في
    /// docs/authorization.md، فالحلُّ الحقيقيُّ قرارُ مالكٍ على البذارِ لا حذفُ سطرٍ من
    /// الشيفرةِ يخسرُ عليهِ منحاً في الإنتاجِ.
    /// </summary>
    [MySqlFact]
    public async Task PermissionSeed_ReturnsWhatTheEditRemoved_AtTheNextBoot()
    {
        const string addedOutsideTheSeed = "stock.view";
        var seeded = await GrantsAsync(StaffRoles.Technician);
        // الحجمُ يُقرَأُ من أساسِ الحارسِ لا من حرفٍ هنا: كلُّ موجةٍ تزيدُ قالبَ التقنيِّ
        // سطرًا تزيدُهُ هناك، وهذا الشاهدُ يقيسُ الاتجاهينِ لا العددَ.
        Assert.Equal(RoleListRatchetTests.GrantCountBaseline["Technician"], seeded.Count);
        Assert.DoesNotContain(addedOutsideTheSeed, seeded, StringComparer.Ordinal);

        using (var scope = _root.CreateScope())
            await scope.ServiceProvider.GetRequiredService<PermissionService>()
                .SetRoleTemplateAsync(StaffRoles.Technician, new[] { addedOutsideTheSeed });

        Assert.Equal(new[] { addedOutsideTheSeed }, await GrantsAsync(StaffRoles.Technician));

        await using (var boot = Context()) PermissionSeed.Seed(boot);

        var afterBoot = await GrantsAsync(StaffRoles.Technician);
        // القالبُ كلُّهُ عادَ، والسطرُ المُثبتُ خارجَهُ بقيَ: البذرُ إضافيٌّ فلا خسارةَ في
        // الاتجاهينِ — و«+1» هنا هو السطرُ الخارجيُّ لا منحةٌ جديدةٌ من الكتالوجِ.
        Assert.Equal(RoleListRatchetTests.GrantCountBaseline["Technician"] + 1, afterBoot.Count);
        foreach (var code in seeded)
            Assert.Contains(code, afterBoot, StringComparer.Ordinal);
        Assert.Contains(addedOutsideTheSeed, afterBoot, StringComparer.Ordinal);
    }

    // ====================================================== أدواتُ القياسِ

    private AppDbContext Context() => new(_options, _secrets);

    private static List<string> Sorted(IEnumerable<string> codes) =>
        codes.OrderBy(c => c, StringComparer.Ordinal).ToList();

    // الانتظارُ داخلَ نطاقِ النافذةِ لا بعدَ الخروجِ منها: من رجعَ بالمهمّةِ غيرَ منتظرةٍ
    // أُسقِطَ نطاقُها مع «using» قبلَ أن يقرَأَ أحدٌ استعلامَها، فقرأَ سياقاً مُهلَكاً.
    private async Task<HashSet<string>> EffectiveAsync(int userId)
    {
        using var scope = _root.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PermissionService>()
            .GetEffectivePermissionsAsync(userId);
    }

    private async Task<int> InvalidateRoleAsync(string role)
    {
        using var scope = _root.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PermissionService>().InvalidateRoleAsync(role);
    }

    /// <summary>
    /// المفتاحُ نفسُهُ الذي يستعملُهُ الحارسُ: الذاكرةُ واحدةٌ في اللوحةِ، فسؤالُها شهادةٌ
    /// مباشرةٌ على أنَّ الإبطالَ وقعَ — لا على أنَّ الجوابَ تبدَّلَ لسببٍ آخرَ.
    /// </summary>
    private bool CacheHolds(int userId) =>
        _root.GetRequiredService<IMemoryCache>().TryGetValue($"perm:user:{userId}", out _);

    /// <summary>البابُ كما يقرؤُهُ الطلبُ الداخلُ: الحاجزُ الحقيقيُّ فوقَ محقّقٍ يسألُ القرصَ.</summary>
    private async Task<IActionResult?> GateAsync(int userId, string role, string code)
    {
        using var scope = _root.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, role),
            new Claim("Type", "employee"),
        }, "TestAuth"));

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());
        await new HasPermissionAttribute(code).OnAuthorizationAsync(filter);
        return filter.Result;
    }

    private static string Describe(IActionResult? result) =>
        result is null ? "عبورٌ" : result.GetType().Name;

    private PermissionsController Door(IServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<PermissionService>(),
            scope.ServiceProvider.GetRequiredService<BranchScopeService>(),
            scope.ServiceProvider.GetRequiredService<AuditService>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "1"),
                        new Claim(ClaimTypes.Name, "tpl_director"),
                        new Claim(ClaimTypes.Role, StaffRoles.Admin),
                        new Claim("Type", "employee"),
                    }, "TestAuth"))
                }
            }
        };

    private async Task<List<AuditLog>> AuditAsync(string action)
    {
        await using var db = Context();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == action)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }

    private async Task<User> CardAsync(string username)
    {
        await using var db = Context();
        return await db.Users.AsNoTracking().FirstAsync(u => u.Username == username);
    }

    private async Task<List<string>> GrantsAsync(string role)
    {
        await using var db = Context();
        return await db.RolePermissions.AsNoTracking()
            .Where(r => r.Role == role)
            .Select(r => r.Permission.Code)
            .ToListAsync();
    }

    private async Task<int> GrantCountAsync(string role) => (await GrantsAsync(role)).Count;

    /// <summary>ورقةٌ كما تصلُ إلى البابِ: توقيعٌ بمفتاحِ اللوحةِ ثم تحقّقٌ ببارامتراتِ القناةِ.</summary>
    private ClaimsPrincipal PaperOf(User card)
    {
        var token = new JwtService(Config()).GenerateToken(card);
        var paper = new JwtSecurityTokenHandler().ValidateToken(token,
            JwtService.ValidationParameters(_jwtKey, JwtService.DefaultIssuer, JwtService.DefaultAudience),
            out _);

        Assert.True(paper.Identity?.IsAuthenticated, "لم تُقبلِ الورقةُ في قناةِ التحقّقِ");
        return paper;
    }

    private IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Jwt:Key"] = _jwtKey,
            ["Jwt:Issuer"] = JwtService.DefaultIssuer,
            ["Jwt:Audience"] = JwtService.DefaultAudience,
            ["Jwt:SessionHours"] = "5"
        })
        .Build();

    private async Task<int> StaffAsync(string username, string role)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = UntouchedHash,
            FullName = "موظفُ قياسِ القالبِ " + username,
            Phone = "0900000000",
            Email = Email,
            Role = role,
            Status = "Active",
            BranchId = null,
            BranchScope = "All",
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private ServiceProvider BuildPlate()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton<SecretProtector>(
            new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance));
        services.AddDbContext<AppDbContext>(options => options.UseMySql(_connectionString, _serverVersion));
        services.AddScoped<PasswordService>();
        services.AddScoped<PermissionService>();
        services.AddScoped<BranchScopeService>();
        services.AddScoped<AuditService>();
        services.AddScoped<StaffSessionAuthority>();
        services.AddScoped<UserService>(provider => new UserService(
            provider.GetRequiredService<AppDbContext>(),
            provider.GetRequiredService<PasswordService>(),
            provider.GetRequiredService<AuditService>(),
            radius: null!,
            mikroTik: null!,
            provider.GetRequiredService<PermissionService>(),
            provider.GetRequiredService<BranchScopeService>(),
            NullLogger<UserService>.Instance));

        return services.BuildServiceProvider();
    }

    private static int StatusOf(IActionResult result) => result switch
    {
        OkObjectResult ok => ok.StatusCode ?? 200,
        ObjectResult obj => obj.StatusCode ?? 200,
        StatusCodeResult code => code.StatusCode,
        _ => 0
    };

    private static string MessageOf(IActionResult result)
        => (result as ObjectResult)?.Value is ApiResponse<string> body ? body.Message : "";

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: سريانُ قالبِ الدورِ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
