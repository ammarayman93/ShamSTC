using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Middleware;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بابُ «فكَّ القفلَ» بعدَ أن كانَ قراءةً تكتب. كانَ «POST /api/audit/auth/unlock» يحملُ
/// رمزَ «audit.view» في صنفِهِ — رمزٌ يُمنَحُ لِمَن يقرأُ دفترَ الدخولِ — ثمَّ يحذفُ سطرَ القفلِ
/// عن أيِّ حسابٍ يسمّيهِ الطالبُ، فصارَ صاحبُ الدفترِ يفتحُ قفلَ بطاقةِ المديرِ بيدِهِ ويعيدُ
/// للمخمِّنِ محاولتَهُ الثامنةَ. الإغلاقُ على محورينِ، وكلُّ محورٍ يُقاسُ على السطرِ في القاعدةِ
/// لا على جوابِ الدالةِ:
/// • حسابُ الموظفِ امتيازٌ: لا يفتحُهُ إلا مديرُ النظامِ، ولو كانَ الموظفُ في مراكزِ الطالبِ —
///   فمَن يملِكُ إعادةَ تعيينِ كلمةِ مرورِ زميلِهِ يملِكُ أن يفتحَ لهُ البابَ بعدَ كلِّ قفلٍ.
/// • حسابُ العميلِ يُقاسُ على الفرعِ المخزَّنِ لا على ما وصلَ في الطلبِ: المُقيَّدُ («Assigned»)
///   في مركزِهِ، والجارُ مغلقٌ عليهِ، والقفلُ الذي لا صفَّ خلفَهُ (عميلٌ حُذفَ) يُترَكُ للمديرِ
///   لأنَّ المركزَ مجهولٌ والكتابةُ هنا حذفٌ بالاسمِ.
/// • لا أثرَ جانبيَّ: صاحبُ «All» من الموظفينِ يفتحُ عملاءَ كلِّ المراكزِ كما كانَ، والمديرُ
///   يفتحُ كلَّ شيءٍ، والرفضُ لا يتركُ سطراً محذوفاً ولا سطراً في الدفترِ.
/// والرفضُ يُثبَتُ من وجهينِ: الرمزُ الذي يخرجُ منَ البابِ، والوَسيطُ الذي يقلبُ رفضَ الحارسِ
/// إلى 403 لا 500 («ScopeRefusalHttpContractTests» يقيسُ قلبَ الوسيطِ عامّاً، وهنا يُقاسُ أنَّ
/// بابَ القفلِ نفسِهِ هو الذي يرمي بهِ). أمّا رمزُ الكتالوجِ على البابِ فحارسُهُ نصِّيٌّ، لأنَّ
/// «HasPermission» يُنفَّذُ في مُرشِّحِ الإطارِ لا في نداءٍ مباشرٍ للمتحكّمِ.
/// </summary>
public sealed class UnlockDoorDbTests : IAsyncLifetime
{
    private const string HomeBranchCode = "ud-home";
    private const string ForeignBranchCode = "ud-foreign";

    private const string Clerk = "ud_clerk";
    private const string Boss = "ud_boss";
    private const string Wide = "ud_wide";

    private const string HomeClient = "ud_home_client";
    private const string ForeignClient = "ud_foreign_client";

    // قفلٌ بلا صفٍّ خلفَهُ: عميلٌ حُذفَ وبقيَ سطرُ القفلِ يتيمًا في «AuthLockouts».
    private const string OrphanLock = "ud_ghost_lock";

    // النصوصُ من مواضعِ الرفضِ نفسها، لا من تخمينِ القارئِ.
    private const string StaffRefusal = "فكّ قفل حسابات الموظفين متاح لمدير النظام فقط";
    private const string OrphanRefusal = "لا يُنسَبُ هذا الحسابُ إلى مركزٍ تراه، فلا يفكُّ قفلَهُ إلا مديرُ النظام";
    private const string ForeignRefusal = "حساب العميل خارج مراكزك المصرّح بها";

    private string _databaseName = "";
    private string _adminConnectionString = "";
    private string _connectionString = "";
    private ServerVersion? _serverVersion;
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private ServiceProvider? _root;

    private int _clerkId;
    private int _bossId;
    private int _wideId;

    public async Task InitializeAsync()
    {
        // الحاجزُ المشتركُ يسبقُ أيَّ اتصالٍ: القاعدةُ رَميَّةٌ على مضيفٍ محليٍّ، فلا كتابةَ
        // على قاعدةِ موظفينَ حيٍّ مهما شُرِبَ متغيّرُ البيئةِ من خادمٍ آخرَ.
        var server = IsolatedMySqlGuard.RequireServer();
        _databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_unlock_{Guid.NewGuid():N}");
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

        var home = await AddBranchAsync(HomeBranchCode);
        var foreign = await AddBranchAsync(ForeignBranchCode);

        _clerkId = await AddStaffAsync(Clerk, StaffRoles.Employee, "Assigned", home);
        _bossId = await AddStaffAsync(Boss, StaffRoles.Admin, "All", home);
        _wideId = await AddStaffAsync(Wide, StaffRoles.Employee, "All", home);

        await AddClientAsync(HomeClient, home);
        await AddClientAsync(ForeignClient, foreign);
        await AddLockoutAsync("client", OrphanLock);

        await using (var db = Context())
        {
            db.AuthLockouts.AddRange(
                Lockout("user", Boss), Lockout("user", Clerk), Lockout("user", Wide),
                Lockout("client", HomeClient), Lockout("client", ForeignClient));
            await db.SaveChangesAsync();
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

    // ==================================================================== القياسُ حيّاً

    /// <summary>
    /// بطاقةُ الموظفِ ليست عميلاً في مركزٍ: قفلُها الحارسُ الأخيرُ على حسابٍ تتكشّفُ عليهِ
    /// كلماتُ المرورِ والدورُ والصلاحياتُ، فلا يفتحُهُ إلا المديرُ — حتى بطاقةُ الطالبِ نفسِهِ.
    /// والقياسُ على السطرِ لا على الجوابِ: الرفضُ وحدَهُ لا يكفي إنْ كانَ الحذفُ قد جرى قبلَهُ.
    /// </summary>
    [MySqlFact]
    public async Task AClerk_NeverOpensAStaffLockout_NotEvenHisOwn()
    {
        using var plate = Scope();
        var door = Door(plate, Staff(_clerkId, Clerk, StaffRoles.Employee));

        var onBoss = await door.Unlock("user", Boss);
        Assert.Equal(403, StatusOf(onBoss));
        OrdinalText.Has(StaffRefusal, MessageOf(onBoss), "قفلُ بطاقةِ المديرِ");
        Assert.True(await LockedAsync("user", Boss), "موظفٌ فتحَ قفلَ المديرِ: القفلُ لم يكنْ حارسًا.");

        // نفسُ اليدِ على بطاقةِ صاحبِها: المحورُ الدورُ لا الملكيّةُ.
        var onSelf = await door.Unlock("user", Clerk);
        Assert.Equal(403, StatusOf(onSelf));
        Assert.True(await LockedAsync("user", Clerk), "فُتِحَ قفلُ الموظفِ بيدِهِ قبلَ أن تنقضيَ ربعُ ساعةٍ.");

        // والرفضُ لا يكتبُ في الدفترِ: سطرُ «AccountUnlocked» شاهدٌ على فعلٍ لا على محاولةٍ.
        Assert.Equal(0, await UnlockCountAsync());
    }

    /// <summary>
    /// قفلُ العميلِ على محورِ المركزِ: الجارُ مغلقٌ، واليتيمُ مغلقٌ، ومركزُ الطالبِ مفتوحٌ —
    /// والثلاثةُ تُقاسُ على سطرِ القفلِ بعدَ النداءِ.
    /// </summary>
    [MySqlFact]
    public async Task AClerk_UnlocksHisOwnCentreClient_AndIsRefusedTheOtherTwo()
    {
        using var plate = Scope();
        var door = Door(plate, Staff(_clerkId, Clerk, StaffRoles.Employee));

        // ١) خارجَ المركزِ: الحارسُ يرمي، والسطرُ يبقى.
        var thrown = await Assert.ThrowsAsync<BranchScopeException>(
            () => door.Unlock("client", ForeignClient));
        OrdinalText.Has(ForeignRefusal, thrown.Message, "رفضُ المركزِ الجارِ");
        Assert.True(await LockedAsync("client", ForeignClient), "فُتِحَ قفلُ عميلٍ في مركزٍ لا يراهُ الطالبُ.");

        // ٢) والرفضُ يصلُ إلى الشاشةِ 403 لا 500: الوسيطُ فوقَ البابِ نفسِهِ. الجسمُ على
        // السلكِ هروبٌ إلى «\uXXXX» (ترميزُ الإطارِ الافتراضيُّ في «ExceptionMiddleware»)،
        // فيُقرَأُ بعدَ فكِّ الهروبِ وإلا خضِرَ الحارسُ على حرفٍ لا تراهُ الشاشةُ.
        var (status, body) = await OverHttpAsync(
            Staff(_clerkId, Clerk, StaffRoles.Employee), d => d.Unlock("client", ForeignClient));
        Assert.Equal(403, status);
        var refusal = JsonDocument.Parse(body).RootElement;
        Assert.False(refusal.GetProperty("success").GetBoolean());
        OrdinalText.Has(ForeignRefusal, refusal.GetProperty("message").GetString(), "جسمُ الرفضِ على السلكِ");
        Assert.True(await LockedAsync("client", ForeignClient));

        // ٣) قفلٌ لا صفَّ خلفَهُ: المركزُ مجهولٌ، والحذفُ بالاسمِ لا يُترَكُ لمُقيَّدٍ.
        var orphan = await door.Unlock("client", OrphanLock);
        Assert.Equal(403, StatusOf(orphan));
        OrdinalText.Has(OrphanRefusal, MessageOf(orphan), "قفلٌ يتيمٌ");
        Assert.True(await LockedAsync("client", OrphanLock), "حُذِفَ قفلٌ لم يُثبَت أنَّ صاحبَهُ في مراكزِ الطالبِ.");

        // ٤) مركزُهُ: البابُ يعملُ كما كانَ، والدفترُ يسمّي صاحبَ القفلِ.
        var mine = await door.Unlock("client", HomeClient);
        Assert.Equal(200, StatusOf(mine));
        Assert.False(await LockedAsync("client", HomeClient), "قفلُ المركزِ لم يُفتَحْ: انسدَّ البابُ معَهُ.");
        Assert.Equal(1, await UnlockCountAsync());
        OrdinalText.Has(HomeClient, await LastUnlockNoteAsync(), "سطرُ الدفترِ");
    }

    /// <summary>
    /// الحارسُ لا يستمدُّ من الوعاءِ المحيطِ: القياسُ الحيُّ (2026-12-31) أظهرَ أنَّ
    /// «IHttpContextAccessor» يفرُغُ عندَ أوّلِ «await» خارجَ الأنبوبِ — «origin=System» و
    /// «unrestricted=True» — فلو قرأَ البابُ نطاقَهُ منهُ لانفتحَ كلُّ مركزٍ على لا شيءٍ
    /// وحُذِفَ سطرُ القفلِ بيدِ مَن لا يراهُ. هنا يُفرَّغُ المتتبِّعُ عمدًا، ويُقاسُ أنَّ الرفضَ
    /// باقٍ من ورقةِ الطلبِ، وأنَّ الصفَّ الذي يملكُهُ الطالبُ ما زالَ يُفتَحُ — فلا يكونُ
    /// الإغلاقُ مجرّدَ تعطيلَ للحارسِ عندَ أولِ فراغٍ.
    /// </summary>
    [MySqlFact]
    public async Task AnEmptyAmbientContext_NeitherWidensNorBreaksTheDoor()
    {
        using var plate = Scope();
        var door = Door(plate, Staff(_clerkId, Clerk, StaffRoles.Employee));

        var filled = await Assert.ThrowsAsync<BranchScopeException>(
            () => door.Unlock("client", ForeignClient));
        OrdinalText.Has(ForeignRefusal, filled.Message, "الرفضُ والمتتبِّعُ مملوءٌ");

        plate.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = null;

        var empty = await Assert.ThrowsAsync<BranchScopeException>(
            () => door.Unlock("client", ForeignClient));
        OrdinalText.Has(ForeignRefusal, empty.Message, "الرفضُ والمتتبِّعُ فارغٌ");
        Assert.True(await LockedAsync("client", ForeignClient),
            "وعاءٌ فارغٌ وسّعَ البابَ: فُتِحَ قفلُ جارٍ لا يراهُ الطالبُ.");

        var ghost = await door.Unlock("client", OrphanLock);
        Assert.Equal(403, StatusOf(ghost));
        OrdinalText.Has(OrphanRefusal, MessageOf(ghost), "اليتيمُ والمتتبِّعُ فارغٌ");
        Assert.True(await LockedAsync("client", OrphanLock));

        // ووجهُ البابِ لم ينسدَّ: مركزُهُ يفتحُهُ كما كانَ، فالقرارُ من الورقةِ لا من الوعاءِ.
        Assert.Equal(200, StatusOf(await door.Unlock("client", HomeClient)));
        Assert.False(await LockedAsync("client", HomeClient));
    }

    /// <summary>
    /// يدُ المديرِ لم تضقْ: بطاقةُ موظفٍ وقفلُ عميلٍ في مركزٍ لا يسكنُهُ — كلاهما يُفتحُ
    /// والدفترُ يشهدُ مرّتينِ. هذا وجهُ «لا أثرَ جانبيَّ» من الجهةِ الواسعةِ.
    /// </summary>
    [MySqlFact]
    public async Task TheAdmin_StillOpensEveryLockoutHeNames()
    {
        using var plate = Scope();
        var door = Door(plate, Staff(_bossId, Boss, StaffRoles.Admin));

        Assert.Equal(200, StatusOf(await door.Unlock("user", Boss)));
        Assert.Equal(200, StatusOf(await door.Unlock("client", ForeignClient)));

        Assert.False(await LockedAsync("user", Boss));
        Assert.False(await LockedAsync("client", ForeignClient));
        Assert.Equal(2, await UnlockCountAsync());
    }

    /// <summary>
    /// الحالةُ القديمةُ باقيةٌ: موظفٌ بنطاقِ «All» يملِكُ رمزَ البابِ ولا يملِكُ قرارَ التقييدِ،
    /// فلا يُغلقُ عليهِ مركزٌ — لأنَّ التقييدَ كلمةٌ صريحةٌ في العمودِ لا تخمينٌ على الفراغِ.
    /// أمّا بطاقةُ الموظفِ فلا تُفتَحُ لهُ: محورُ الامتيازِ مستقلٌّ عن محورِ المركزِ.
    /// </summary>
    [MySqlFact]
    public async Task AWideScopeEmployee_KeepsEveryClientCentre_LosesTheStaffAxis()
    {
        using var plate = Scope();
        var door = Door(plate, Staff(_wideId, Wide, StaffRoles.Employee));

        Assert.Equal(200, StatusOf(await door.Unlock("client", ForeignClient)));
        Assert.False(await LockedAsync("client", ForeignClient));

        Assert.Equal(403, StatusOf(await door.Unlock("user", Boss)));
        Assert.True(await LockedAsync("user", Boss));
        Assert.Equal(1, await UnlockCountAsync());
    }

    // ============================================================ الحارسُ يبقى في مكانِهِ

    /// <summary>
    /// حارسٌ لا يُختبَرُ يُحذَفُ بنسيانٍ في إعادةِ ترتيبٍ: هذا الفصلُ يُبقي شكلَ البابِ
    /// مراقَبًا حتى حينَ تُطفَأُ القاعدةُ — رمزُ الكتالوجِ على البابِ، والحارسُ الثلاثةُ قبلَ
    /// الحذفِ لا بعدَهُ، والمركزُ من الجدولِ لا من الطلبِ.
    /// </summary>
    [Fact]
    public void TheDoorKeepsItsGuardsBeforeTheDelete()
    {
        var code = Read("Controllers", "AuditController.cs");

        // رمزُ الكتالوجِ في الصنفِ وعلى البابِ: لا تحويلَ إلى «Admin» نصِّيٍّ ولا بوابةٍ بلا رمزٍ.
        OrdinalText.Has("[HasPermission(\"audit.view\")]", code, "بوابةُ الصنفِ");
        OrdinalText.Has("[HasPermission(\"users.manage\", \"clients.password.reset\")]", code, "بوابةُ البابِ");

        var body = Method(code, "[HttpPost(\"auth/unlock\")]");

        OrdinalText.Has("IsAdmin => PermissionService.IsAdminRole(User.FindFirstValue(ClaimTypes.Role))", code,
            "قراءةُ الدورِ من الورقةِ");
        OrdinalText.Has("NotAdminUnlocker(\"حسابات الموظفين\")", body, "حارسُ بطاقةِ الموظفِ");
        OrdinalText.Has("UnattributableUnlocker()", body, "حارسُ القفلِ اليتيمِ");
        OrdinalText.Has("EnsureVisible(scope, owner.BranchId, \"حساب العميل\")", body, "حارسُ المركزِ");

        // والمركزُ من الجدولِ لا من الطلبِ: لو قرأَ البابُ فرعاً في الاستعلامِ لكانَ الطالبُ
        // هو مَن يختارُ مركزَ القفلِ الذي يفتحُهُ.
        OrdinalText.Lacks("int? branchId", body, "لا مركزَ يصلُ معَ الطلبِ");
        OrdinalText.Lacks("Request.Query", body, "لا استعلامَ يقرَّرُ المحورَ");

        // والمحورُ من ورقةِ الطلبِ لا من المتتبِّعِ المحيطِ: القياسُ الحيُّ (2026-12-31) أظهرَ
        // أنَّ «CurrentAsync» بعدَ أوّلِ «await» خارجَ الأنبوبِ يُعيدُ نطاقاً غيرَ مُقيَّدٍ،
        // فبابٌ يحذفُ أقفالاً لا يملكُ أن يستمدَّ صلاحيَّتَهُ من وعاءٍ قد يفرُغُ.
        OrdinalText.Has("var scope = await _branches.ResolveAsync(User);", body,
            "النطاقُ من ورقةِ هذا الطلبِ");
        OrdinalText.Lacks("CurrentAsync()", body, "لا حارسَ يستمدُّ من المتتبِّعِ المحيطِ");

        var write = body.IndexOf("UnlockAsync(", StringComparison.Ordinal);
        Assert.True(write > 0, "لا كتابةَ في البابِ.");
        foreach (var guard in new[] { "NotAdminUnlocker(", "UnattributableUnlocker()", "EnsureVisible(" })
        {
            Assert.True(body.IndexOf(guard, StringComparison.Ordinal) < write,
                $"«{guard}» بعدَ الحذفِ: الرفضُ يتركُ أثرَهُ في القاعدةِ.");
        }
    }

    // ==================================================================== الصحنُ واليدانِ

    private AppDbContext Context() => new(_options!, _secrets!);

    private IServiceScope Scope() => _root!.CreateScope();

    /// <summary>
    /// المتحكّمُ وسياقُهُ في يدٍ واحدةٍ: متتبِّعُ الوعاءِ مُلآنٌ لأنَّ «AuditService» يسألُهُ عن
    /// عنوانِ الجارِ واسمِ الجلسةِ عندَ سطرِ الدفترِ، أمّا حارسُ المركزِ في البابِ فيقرأُ ورقةَ
    /// هذا الطلبِ نفسِها — والقياسُ أثبتَ أنَّ المتتبِّعَ يفرُغُ عندَ أوّلِ «await» خارجَ
    /// الأنبوبِ، فلو استمدَّ الحارسُ منهُ لجلسَ الموظفُ في كلِّ المراكزِ وخُضِّرَ الإثباتُ
    /// بلا سببٍ. الوعاءُ واحدٌ للجهتينِ، فلا قياسَ على موظفٍ يراهُ الحارسُ وآخرَ يراهُ البابُ.
    /// </summary>
    private AuditController Door(IServiceScope scope, ClaimsPrincipal user)
    {
        var ctx = new DefaultHttpContext { User = user };
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = ctx;
        return new AuditController(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<AuthSecurityService>(),
            scope.ServiceProvider.GetRequiredService<BranchScopeService>())
        {
            ControllerContext = new ControllerContext { HttpContext = ctx }
        };
    }

    /// <summary>
    /// اليدُ كما تصلُ بعدَ تحقّقٍ ناجحٍ: معرّفُ الموظفِ في «NameIdentifier» هو ما يبني النطاقَ،
    /// فبلاهُ يبقى الطالبُ مجهولاً فيُفتَحُ كلُّ شيءٍ. و«Type=employee» هي الورقةُ التي تطلبُها
    /// سياسةُ «Staff» في «Startup.cs»، فلا يقيسُ الحارسُ على Principalٍ لا يُصدِرُهُ الدخولُ.
    /// </summary>
    private static ClaimsPrincipal Staff(int userId, string name, string role) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Role, role),
            new Claim("Type", "employee")
        }, "TestAuth"));

    /// <summary>البابُ تحتَ «ExceptionMiddleware»: الرمزُ والجسمُ كما تقرأُهُما الشاشةُ.</summary>
    private async Task<(int Status, string Body)> OverHttpAsync(ClaimsPrincipal user,
        Func<AuditController, Task<IActionResult>> inside)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWebHostEnvironment>(new FakeEnvironment("Production"));

        var context = new DefaultHttpContext
        {
            User = user,
            RequestServices = services.BuildServiceProvider()
        };
        context.Response.Body = new MemoryStream();

        var middleware = new ExceptionMiddleware(
            async _ =>
            {
                using var plate = Scope();
                await inside(Door(plate, user));
            },
            NullLogger<ExceptionMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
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

    private async Task<bool> LockedAsync(string accountType, string username)
    {
        await using var db = Context();
        return await db.AuthLockouts.AsNoTracking()
            .AnyAsync(l => l.AccountType == accountType && l.Username == username);
    }

    private async Task<int> UnlockCountAsync()
    {
        await using var db = Context();
        return await db.AuditLogs.AsNoTracking().CountAsync(a => a.Action == "AccountUnlocked");
    }

    private async Task<string> LastUnlockNoteAsync()
    {
        await using var db = Context();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "AccountUnlocked")
            .OrderByDescending(a => a.Id)
            .Select(a => a.Details ?? "")
            .FirstOrDefaultAsync() ?? "";
    }

    private static AuthLockout Lockout(string accountType, string username) => new()
    {
        AccountType = accountType,
        Username = username,
        FailedAttempts = 8,
        LastFailureAt = DateTime.Now.AddMinutes(-2),
        LockedUntil = DateTime.Now.AddMinutes(15),
        LastIp = "10.20.30.40",
        UpdatedAt = DateTime.Now
    };

    private sealed class FakeEnvironment : IWebHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string ApplicationName { get; set; } = "ISPSystem";
        public string EnvironmentName { get; set; }
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = null!;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    // ==================================================================== البذرُ والبناءُ

    private async Task<int> AddBranchAsync(string code)
    {
        await using var db = Context();
        var branch = new Branch { Code = code, Name = code, City = "دمشق" };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    private async Task<int> AddStaffAsync(string username, string role, string scope, int? branchId)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = "not-a-real-hash",
            FullName = username,
            Role = role,
            Status = "Active",
            BranchScope = scope,
            BranchId = branchId,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task AddClientAsync(string username, int? branchId)
    {
        await using var db = Context();
        db.Clients.Add(new Client
        {
            Username = username,
            Password = "not-a-real-hash",
            FullName = username,
            Phone = "0900000000",
            Status = "Active",
            PaymentStatus = "Pending",
            BranchId = branchId,
            CreatedAt = DateTime.Now
        });
        await db.SaveChangesAsync();
    }

    private async Task AddLockoutAsync(string accountType, string username)
    {
        await using var db = Context();
        db.AuthLockouts.Add(Lockout(accountType, username));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// صحنٌ واحدٌ لكلِّ اختبارٍ: المتتبِّعون في الخدمةِ موصولونَ كما في «Startup».
    /// «RadiusService» فارغةٌ عمدًا: «UnlockAsync» لا يسألُ الراديوسَ، ولو سألَهُ لانكسرَ
    /// القياسُ لتغيّرِ العقدِ لا لإهمالِ البابِ.
    /// </summary>
    private ServiceProvider BuildPlate()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(UrlEncoder.Default);
        services.AddSingleton(new SecretProtector(new EphemeralDataProtectionProvider(),
            NullLogger<SecretProtector>.Instance));
        services.AddDbContext<AppDbContext>(options => options.UseMySql(_connectionString!, _serverVersion!));
        services.AddScoped<PasswordService>();
        services.AddScoped<PermissionService>();
        services.AddScoped<BranchScopeService>();
        services.AddScoped<AuditService>();
        services.AddScoped(provider => new AuthSecurityService(
            provider.GetRequiredService<AppDbContext>(),
            provider.GetRequiredService<PasswordService>(),
            radius: null!,
            provider.GetRequiredService<AuditService>(),
            NullLogger<AuthSecurityService>.Instance));

        return services.BuildServiceProvider();
    }

    // ==================================================================== حارسُ النصِّ

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }

    /// <summary>جسدُ البابِ من سطرِ الطريقِ إلى القوسِ المغلقِ الذي يوازنُ فتحَهُ.</summary>
    private static string Method(string code, string anchor)
    {
        var at = code.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, $"لم يُعثر على «{anchor}» — تحرَّكَتِ البوابةُ أم حُذِفَ الحارسُ؟");

        var open = code.IndexOf('{', at);
        Assert.True(open > at, $"لا جسدَ لـ«{anchor}»");

        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth == 0) return code[at..(i + 1)];
        }

        throw new InvalidOperationException($"جسدُ «{anchor}» غيرُ متوازنِ الأقواسِ");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: بابُ القفلِ يُقاسُ على سطرٍ في قاعدةٍ رَمِيَّةٍ لا على ذاكرةٍ.";
        }
    }
}
