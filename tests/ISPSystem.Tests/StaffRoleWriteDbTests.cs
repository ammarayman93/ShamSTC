using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using ISPSystem.backend.Controllers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الطورُ الثاني على القاعدةِ الحقيقيةِ: ما يستقرُّ في عمودِ الدورِ بعدَ أن تمرَّ
/// الكتابةُ ببوّابتِها، وما لا يستقرُّ حينَ تُرفَضُ. الاختباراتُ هنا لا تقرؤُ ما رجَعَتَهُ
/// الدوالُ بل ما في الصفِّ: «TryCanonical» وحدَها لا تُثبتُ أنَّ «ADMIN» لم يبقَ «ADMIN»
/// مخزَّناً، والمتتبِّعُ قد يُرينا ما أردناهُ لا ما جرى.
///
/// والقسمُ السابعُ من هذا الطورِ هوَ الطورُ الثالثُ على العمودِ القديمِ نفسِهِ: قراءةُ
/// صفٍّ كُتِبَ برسمٍ لا يقبلُهُ الكتالوجُ — الورقةُ الصادرةُ عنهُ والحارسُ الذي يقبلُها
/// والقالبُ الذي يُسألُ باسمِه. لا ترقيةَ فيهِ ولا تصحيحَ بياناتٍ، بل إثباتٌ أنَّ الرسمَ
/// تبدَّلَ عندَ الحدودِ وحدها.
///
/// لذلك كلُّ اختبارٍ قاعدةٌ رميةٌ باسمٍ فريدٍ (xUnit يبني النسخةَ من هذا الصنفِ لكلِّ
/// اختبارٍ)، تُقامُ بـ«EnsureCreated» ثم تُبذَرُ ببذارِ الصلاحياتِ ثم تُسقَطُ في
/// النهايةِ. لا الإنتاجَ يُمسُّ ولا قاعدةُ موظفيهِ: لا ترقيةَ ولا «ALTER» ولا سطرَ منحٍ
/// حقيقيٍّ يُحذفُ — وما يُحذَفُ في اختبارِ المزامنةِ منحيٌّ اصطناعيٌّ على نسخةٍ رميةٍ.
/// </summary>
public sealed class StaffRoleWriteDbTests : IAsyncLifetime
{
    /// <summary>كلمةُ مرورٍ قياسيّةٌ لا تُستعمَلُ للدخولِ: المطلوبُ أن يُرفَضَ سطرُ الأمانِ أن يذكرَها.</summary>
    private const string Password = "Kh4twa-Tajribiyya-9";
    private const string Email = "role-probe@example.test";

    /// <summary>
    /// ما يستقرُّ في عمودِ «Password» للصفوفِ التي تُبنى مباشرةً: ليست كلمةَ مرورٍ ولا
    /// بصمةً صالحةً، بل علامةٌ تُميَّزُ بها البطاقةُ التي لم تُمسَّ. فمقارنةُ العمودِ
    /// بها إثباتٌ أنَّ الرفضَ لم يتركْ كتابةً من وراءِ ظهرِهِ، لا أنَّ النصَّ الوصلَ لا
    /// يزالُ في مكانِهِ.
    /// </summary>
    private const string UntouchedHash = "placeholder-not-a-real-hash";

    /// <summary>
    /// نصُّ بابِ المراكزِ كما يخرجُ منَ المتحكّمِ لا كما يُتوقَّعُ منهُ: الرفضُ يسمّي
    /// بابَهُ، فخمسةُ أبوابٍ تُقابَلُ بسطرٍ واحدٍ لا بأربعِ رسائلِ مختلفةٍ.
    /// </summary>
    private const string BranchDoorMessage = "إسناد المراكز وتوسيع نطاقها متاح لمدير النظام فقط";

    /// <summary>
    /// عددُ أزواجِ (دور ↔ صلاحيةِ) التي يزرعُها الكتالوجُ: مأخوذٌ من جدولِ الحارسِ
    /// («RoleListRatchetTests.SeedGrantTotal») لا من رقمٍ هنا — طبقتُ الكتابةِ تقيسُ
    /// القاعدةَ الرميَّةَ بعدَ البذرِ، والرقمُ إن تُرِكَ منفصلاً سبقَ أحدُهُما الآخرَ في
    /// التزامٍ، فنزلَ الفحصُ إلى صرخةٍ بلا عنوانٍ.
    /// </summary>
    private static readonly int SeededGrants = RoleListRatchetTests.SeedGrantTotal;

    private static ServerVersion _serverVersion;

    private string _adminConnectionString = "";
    private string _databaseName = "";
    private string _connectionString = "";
    private readonly string _jwtKey;
    private DbContextOptions<AppDbContext> _options;
    private SecretProtector _secrets;
    private ServiceProvider _root;

    public StaffRoleWriteDbTests()
    {
        _jwtKey = Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray());
    }

    public async Task InitializeAsync()
    {
        // الحاجزُ المشتركُ يسبقُ أيَّ اتصالٍ: مضيفٌ ليس حلقةً راجعةً، أو اسمُ قاعدةٍ
        // محجوزٌ لحيّةٍ أو نظاميّةٍ، يقعُ قبلَ بناءِ سلاسلِ الاتصالِ لا بعدَهُ — فالبوابةُ
        // تُقرِّرُ أينَ يُكتبُ، والكتابةُ لم تبدأ بعد.
        var server = IsolatedMySqlGuard.RequireServer();
        _databaseName = IsolatedMySqlGuard.RequireDatabase($"shamstc_role_{Guid.NewGuid():N}");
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

    // ====================================================== ١) بوابةُ الإنشاءِ: UserService.Create

    /// <summary>
    /// كلُّ دورٍ معتمدٍ يُخزَّنُ برسمِ الكتالوجِ من أيِّ يدٍ وصلَ — ولو مُبطَّناً بمسافاتٍ
    /// أو محرفٍ لا يُرى. الرسمُ الواحدُ هو ما تُقارِنُهُ «[Authorize(Roles=…)]» المتحفّظةُ
    /// بحالِها، فحرفٌ زائدٌ في العمودِ موظفٌ بلا أبوابٍ لا موظفٌ ناقصُ صلاحيةٍ.
    /// </summary>
    [MySqlTheory]
    [InlineData(StaffRoles.Admin)]
    [InlineData(StaffRoles.Accountant)]
    [InlineData(StaffRoles.Employee)]
    [InlineData(StaffRoles.Support)]
    [InlineData(StaffRoles.Technician)]
    [InlineData(StaffRoles.SalesPerson)]
    public async Task Create_EveryApprovedRole_StoresOnlyTheCanonicalSpelling(string canonical)
    {
        var at = 0;
        foreach (var raw in Spellings(canonical))
        {
            var username = $"wr_c{at}_{canonical.ToLowerInvariant()}";
            at++;

            var created = await CreateAsync(username, raw);
            Assert.Equal(canonical, created.Role);
            Assert.Equal(canonical, await StoredRoleAsync(username));
        }
    }

    /// <summary>
    /// البابُ مغلقٌ لا مائلٌ: مجهولٌ يُرفَضُ برمزِ 400، ولا صفَّ للموظفِ بعدَهُ، ولا
    /// خفضٌ إلى «Employee» يساوي رفضاً ونجاحاً في شاشةٍ واحدةٍ. والرفضُ من «Client»
    /// هو البابُ الذي كانَ مفتوحاً نصّاً — مشتركٌ ببطاقةِ موظفٍ لا قالبَ لهُ ولا عملَ لها.
    /// </summary>
    [MySqlFact]
    public async Task Create_RefusesUnknownRoles_StoresNothing_AndNamesTheRefusal()
    {
        var refused = new[]
        {
            "Client", "client", "CLIENT", "SuperAdmin", "superadmin",
            "Supervisor", "Adminn", "Admin\u200Bx", "", "   ", (string)null
        };

        foreach (var raw in refused)
        {
            var username = $"wr_refused_{Array.IndexOf(refused, raw)}";
            var before = await UserCountAsync();

            var ex = await Record.ExceptionAsync(() => CreateAsync(username, raw));

            Assert.True(ex != null, $"«{StaffRoles.Quoted(raw)}» كانَ يجبُ أن تُرفَضَ عندَ الإنشاءِ");
            Assert.Equal(400, Rejection.StatusOf(ex));
            Assert.Contains(StaffRoles.Quoted(raw), ex.Message, StringComparison.Ordinal);
            foreach (var name in StaffRoles.Catalog)
                Assert.Contains(name, ex.Message, StringComparison.Ordinal);

            Assert.Null(await StoredRoleAsync(username));
            Assert.Equal(before, await UserCountAsync());
        }

        // والرفضُ كلُّهُ مشهودٌ عليهِ في سجلِّ الأمانِ: مرةٌ لكلِّ محاولةٍ، بلا سرٍّ وبلا بطاقةٍ.
        var rows = await AuditAsync("Users/Create/RoleRejected");
        Assert.Equal(refused.Length, rows.Count);
        foreach (var row in rows)
        {
            Assert.Equal("Denied", row.Outcome);
            Assert.DoesNotContain(Password, row.Details ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain(Email, row.Details ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("wr_refused_", row.Details ?? "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// حقلٌ غائبٌ غيرُ حقلٍ فارغٍ: «CreateUserDto.Role» يولدُ على «Employee»، فمن أرسلَ
    /// بطاقةً بلا دورٍ لم يُرسلْ دوراً مجهولاً. لو كانَ هذا يرفضُ لانكسرتْ شاشةٌ تُرسِلُ
    /// ما في حقولِها فقط — والعقدُ القائمُ يجبُ أن يبقى قائماً.
    /// </summary>
    [MySqlFact]
    public async Task Create_WithoutAnyRoleField_KeepsTheDocumentedDefault()
    {
        var created = await CreateAsync("wr_default_employee", role: null, omitRole: true);

        Assert.Equal(StaffRoles.Employee, created.Role);
        Assert.Equal(StaffRoles.Employee, await StoredRoleAsync("wr_default_employee"));
    }

    // ====================================================== ٢) بوابةُ التعديلِ: UserService.Update

    [MySqlTheory]
    [InlineData(StaffRoles.Admin)]
    [InlineData(StaffRoles.Accountant)]
    [InlineData(StaffRoles.Employee)]
    [InlineData(StaffRoles.Support)]
    [InlineData(StaffRoles.Technician)]
    [InlineData(StaffRoles.SalesPerson)]
    public async Task Update_EveryApprovedRole_StoresOnlyTheCanonicalSpelling(string canonical)
    {
        var id = await StaffAsync("wr_up_card", StaffRoles.Employee);

        foreach (var raw in Spellings(canonical))
        {
            var updated = await UpdateAsync(id, new UpdateUserDto
            {
                FullName = "موظفُ قياسِ الدورِ",
                Phone = "0900000000",
                Email = Email,
                Role = raw,
                Status = "Active"
            });

            Assert.NotNull(updated);
            Assert.Equal(canonical, updated.Role);
            Assert.Equal(canonical, await StoredRoleAsync("wr_up_card"));
        }
    }

    /// <summary>
    /// الرفضُ قرارٌ على الطلبِ كلِّهِ لا على حقلٍ فيهِ: «SaveChanges» التاليةُ ليستْ هي
    /// الحفظَ الوحيدَ في المسارِ، فسطرُ الأمانِ الذي يكتُبُهُ الحارسُ يحفظُ معهُ ما على
    /// المتتبِّعِ من تعديلاتٍ. إنْ تأخّرَ قرارُ الدورِ عن رأسِ الدالةِ مضى تغييرُ الاسمِ
    /// والهاتفِ مع دورٍ مرفوضٍ — بطاقةٌ نصفُها مقبولٌ ونصفُها مرفوضٌ لا يقولُ بها أحدٌ.
    /// </summary>
    [MySqlFact]
    public async Task Update_RefusedRole_LeavesNoPartialWrite_OnTheCard()
    {
        var id = await StaffAsync("wr_partial", StaffRoles.Employee, fullName: "الاسمُ المسجَّلُ");

        var ex = await Record.ExceptionAsync(() => UpdateAsync(id, new UpdateUserDto
        {
            FullName = "اسمٌ لا يجبُ أن يبقى",
            Phone = "0911111111",
            Email = "changed@example.test",
            Role = "SuperAdmin",
            Status = "Inactive"
        }));

        Assert.True(ex != null, "دورٌ مجهولٌ عندَ التعديلِ كانَ يجبُ أن يُرفَضَ");
        Assert.Equal(400, Rejection.StatusOf(ex));

        var card = await CardAsync("wr_partial");
        Assert.Equal(StaffRoles.Employee, card.Role);
        Assert.Equal("الاسمُ المسجَّلُ", card.FullName);
        Assert.Equal("0900000000", card.Phone);
        Assert.Equal(Email, card.Email);
        Assert.Equal("Active", card.Status);

        // والرفضُ لا يُغلقُ البطاقةَ: تعديلٌ معتمدٌ بعدَهُ يمرُّ كما كانَ يمرُّ.
        Assert.NotNull(await UpdateAsync(id, new UpdateUserDto
        {
            FullName = "الاسمُ المسجَّلُ",
            Phone = "0900000000",
            Email = Email,
            Role = "support",
            Status = "Active"
        }));
        Assert.Equal(StaffRoles.Support, await StoredRoleAsync("wr_partial"));
    }

    /// <summary>
    /// الدورُ الغائبُ أو المسافةُ وحدَها لا تلمسُ العمودَ: عقدُ شاشةِ «تعديل موظفٍ» الذي
    /// يُرسِلُ البطاقةَ كلَّها يبقى كما هو، ومن يُرسِلُ « admin » مع بطاقةِ مديرٍ لا يُستَجدُّ
    /// لهُ دورٌ — الرسمُ يتوحَّدُ، والقرارُ لا يتغيَّرُ.
    /// </summary>
    [MySqlFact]
    public async Task Update_AbsentOrBlankRole_DoesNotTouchTheStoredRole()
    {
        var id = await StaffAsync("wr_blank", StaffRoles.Technician);

        foreach (var untouched in new[] { (string)null, "", "   " })
        {
            var updated = await UpdateAsync(id, new UpdateUserDto
            {
                FullName = "تحريرٌ بلا دورٍ",
                Phone = "0900000000",
                Email = Email,
                Role = untouched,
                Status = "Active"
            });

            Assert.NotNull(updated);
            Assert.Equal(StaffRoles.Technician, await StoredRoleAsync("wr_blank"));
        }

        // والرسمُ الوصلُ المُبطَّنُ بدورٍ معروفٍ يُخزَّنُ نظيفاً ولا يرفُضُ.
        Assert.NotNull(await UpdateAsync(id, new UpdateUserDto
        {
            FullName = "تحريرٌ بدورٍ مُبطَّنٍ",
            Phone = "0900000000",
            Email = Email,
            Role = "  TECHNICIAN\t",
            Status = "Active"
        }));
        Assert.Equal(StaffRoles.Technician, await StoredRoleAsync("wr_blank"));
    }

    // ====================================================== ٣) منفذُ التسجيلِ: AuthController.Register

    /// <summary>
    /// الاستثناءُ التشغيليُّ باقٍ: أولُ حسابٍ على قاعدةٍ فاضيةٍ مديرٌ دائماً — حتى لو طلبَ
    /// «Employee» — فهو يدُ التجهيزِ لا يدُ المديرِ، ومن يقلعُ قاعدةً بلا مالكٍ لا يملِكُ
    /// شيئاً. ومنعُ سواهُ على قاعدةٍ فيها موظفونَ لم يبرحْ مكانَهُ.
    /// </summary>
    [MySqlFact]
    public async Task Register_OnAnEmptyDatabase_BootstrapsTheOwner_AsAdmin()
    {
        using var scope = _root.CreateScope();
        var result = await AuthControllerOf(scope, Anonymous()).Register(new RegisterDto
        {
            Username = "wr_first_owner",
            Password = Password,
            FullName = "مالكُ التجهيزِ",
            Role = "Employee"
        });

        Assert.Equal(200, StatusOf(result));
        Assert.Equal(StaffRoles.Admin, await StoredRoleAsync("wr_first_owner"));
    }

    [MySqlFact]
    public async Task Register_Anonymous_OnANonEmptyDatabase_IsRefused_AndStoresNothing()
    {
        await StaffAsync("wr_reg_owner", StaffRoles.Admin);
        var before = await UserCountAsync();

        using var scope = _root.CreateScope();
        var result = await AuthControllerOf(scope, Anonymous()).Register(new RegisterDto
        {
            Username = "wr_reg_intruder",
            Password = Password,
            FullName = "داخلٌ بلا هويّةٍ",
            Role = "Admin"
        });

        Assert.Equal(403, StatusOf(result));
        Assert.Null(await StoredRoleAsync("wr_reg_intruder"));
        Assert.Equal(before, await UserCountAsync());

        // الحاجزُ القديمُ لم يتحرّكْ: نفسُ الطلبِ بمديرٍ مسجَّلٍ يمرُّ.
        using var asAdmin = _root.CreateScope();
        Assert.Equal(200, StatusOf(await AuthControllerOf(asAdmin, Admin()).Register(new RegisterDto
        {
            Username = "wr_reg_intruder",
            Password = Password,
            FullName = "داخلٌ بلا هويّةٍ",
            Role = StaffRoles.Support
        })));
        Assert.Equal(StaffRoles.Support, await StoredRoleAsync("wr_reg_intruder"));
    }

    /// <summary>
    /// المديرُ يقرّرُ الدورَ، والكتالوجُ يقرّرُ الرسمَ: ستةُ أدوارٍ بأربعةِ عشرَ طلباً
    /// لا يخرجُ منها صفٌّ بحرفٍ وصلَ كما هو. والمجهولُ — «Client» و«SuperAdmin» أولاً —
    /// يُردُّ برمزِ الطلبِ الفاسدِ قبلَ أن يُبنى الصفُّ، فلا بطاقةَ يتيمةً ولا دورٌ
    /// لا قالبَ لهُ، والسجلُّ يسمّي الدورَ ولا يسمّي صاحبَ البطاقةِ ولا كلمةِ سرِّها.
    /// </summary>
    [MySqlFact]
    public async Task Register_AsAdmin_StoresCanonicalRoles_AndRefusesTheUnknownOnes()
    {
        await StaffAsync("wr_reg_admin", StaffRoles.Admin);

        var at = 0;
        foreach (var canonical in StaffRoles.Catalog)
        {
            foreach (var raw in new[] { canonical.ToLowerInvariant(), "  " + canonical.ToUpperInvariant() + "\u200B" })
            {
                var username = $"wr_reg_{at++}_{canonical.ToLowerInvariant()}";
                using var scope = _root.CreateScope();
                var result = await AuthControllerOf(scope, Admin()).Register(new RegisterDto
                {
                    Username = username,
                    Password = Password,
                    FullName = "موظفُ التسجيلِ",
                    Role = raw
                });

                Assert.Equal(200, StatusOf(result));
                Assert.Equal(canonical, await StoredRoleAsync(username));
            }
        }

        foreach (var rejected in new[] { "Client", "SuperAdmin", "Supervisor", "Adminn", "" })
        {
            var username = $"wr_reg_bad_{Array.IndexOf(new[] { "Client", "SuperAdmin", "Supervisor", "Adminn", "" }, rejected)}";
            var before = await UserCountAsync();

            using var scope = _root.CreateScope();
            var result = await AuthControllerOf(scope, Admin()).Register(new RegisterDto
            {
                Username = username,
                Password = Password,
                FullName = "موظفٌ لا يجبُ أن يولدَ",
                Role = rejected
            });

            Assert.Equal(400, StatusOf(result));
            Assert.Contains(StaffRoles.Quoted(rejected), MessageOf(result), StringComparison.Ordinal);
            Assert.Null(await StoredRoleAsync(username));
            Assert.Equal(before, await UserCountAsync());
        }

        var rows = await AuditAsync("RegisterRoleRejected");
        Assert.Equal(5, rows.Count);
        foreach (var row in rows)
        {
            Assert.Equal("Denied", row.Outcome);
            Assert.DoesNotContain(Password, row.Details ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("wr_reg_bad_", row.Details ?? "", StringComparison.Ordinal);
        }
    }

    // ====================================================== ٤) البابُ لا الخدمةُ: منعُ التصعيدِ

    /// <summary>
    /// «users.manage» تحريرُ بطاقةٍ لا صناعةُ مالكٍ: لا دورٌ، ولا كلمةُ مرورٍ، ولا
    /// صلاحياتٌ، ولا بطاقةُ مديرٍ — أربعةُ أبوابِ الامتيازِ تُغلَقُ بأربعةِ وثلاثينَ،
    /// والاسمُ وحدَهُ على بطاقةِ موظفٍ يبقى مرخَّصاً وإلا صارَ الحارسُ قفلاً على الشاشةِ.
    /// </summary>
    [MySqlFact]
    public async Task UsersUpdate_ByPrivilegedNonAdmin_IsRefused_OnEveryPrivilegeDoor()
    {
        var target = await StaffAsync("wr_esc_target", StaffRoles.Employee);
        var adminCard = await StaffAsync("wr_esc_admin", StaffRoles.Admin);

        using var scope = _root.CreateScope();
        var controller = ControllerOf(scope, "staff", StaffRoles.Employee);

        var attempts = new (string Why, UpdateUserDto Dto)[]
        {
            ("ترقيةُ الدورِ", new UpdateUserDto { FullName = "اسمٌ", Role = StaffRoles.Admin }),
            ("كلمةُ مرورٍ", new UpdateUserDto { FullName = "اسمٌ", Password = "MustChange99!" }),
            ("صلاحياتٌ", new UpdateUserDto
            {
                FullName = "اسمٌ",
                Permissions = new List<UserPermissionInputDto>
                    { new() { Code = "users.manage", IsGranted = true } }
            }),
            ("بطاقةُ مديرٍ", new UpdateUserDto { FullName = "اسمٌ", Role = StaffRoles.Admin })
        };

        Assert.Equal(403, StatusOf(await controller.Update(adminCard, attempts[3].Dto)));

        for (var i = 0; i < 3; i++)
        {
            var result = await controller.Update(target, attempts[i].Dto);
            Assert.True(StatusOf(result) == 403, $"مسموحٌ بما ليسَ للموظفِ: {attempts[i].Why}");
        }

        // والبابُ مفتوحٌ حيثُ لا امتيازَ: الاسمُ وحدَهُ برسمٍ مُبطَّنٍ لدورٍ هو المخزَّنُ.
        var nameOnly = await controller.Update(target, new UpdateUserDto
        {
            FullName = "اسمٌ مُحرَّرٌ",
            Role = " employee ",
            Status = "Active"
        });
        Assert.Equal(200, StatusOf(nameOnly));
        Assert.Equal(StaffRoles.Employee, await StoredRoleAsync("wr_esc_target"));
        Assert.Equal("اسمٌ مُحرَّرٌ", (await CardAsync("wr_esc_target")).FullName);

        // ولا كتابةَ من وراءِ الرفضِ: بطاقةُ المديرِ بقيتْ كما هي دوراً واسماً، وكلمةُ
        // السرِّ على علامتِها لم تُبَدَّلْ — الحرسُ في المتحكّمِ يسبقُ الخدمةَ، فالرفضُ
        // قرارٌ لا نصفُ تنفيذٍ.
        var adminRow = await CardAsync("wr_esc_admin");
        Assert.Equal(StaffRoles.Admin, adminRow.Role);
        Assert.Equal("موظفُ التجهيزِ wr_esc_admin", adminRow.FullName);
        Assert.Equal(UntouchedHash, adminRow.Password);
        Assert.Equal(UntouchedHash, (await CardAsync("wr_esc_target")).Password);
    }

    /// <summary>
    /// البابُ الخامسُ على البطاقةِ نفسِها: محورُ المراكزِ. «users.manage» تحريرُ بطاقةٍ لا
    /// صناعةُ نطاقٍ — فبطاقةٌ نُقلَتْ إلى مركزٍ صارتْ ترى دفاترَهُ، و«All» يرفعُ الحصرَ عن
    /// المنصةِ كلِّها، وتفويضٌ واحدٌ زائدٌ يفتحُ باباً أُغلقَ بيدِ المديرِ، وسحبُ القائمةِ
    /// كلِّها يُطفئُ مركزاً يعملُ صاحبُهُ عليهِ اليومَ. خمسةُ أبوابٍ تُغلَقُ بأربعٍ وثلاثينَ،
    /// والصدىُ كما هو مخزَّنٌ يمرُّ لأنَّ شاشةَ الموظفينِ تُرسِلُ المحورَ مع كلِّ تحريرٍ:
    /// الحارسُ على الفارقِ لا على الوجودِ، وإلا انقلبَ القفلُ قفلاً على الاسمِ والهاتفِ أيضاً.
    /// </summary>
    [MySqlFact]
    public async Task UsersUpdate_ByPrivilegedNonAdmin_IsRefused_OnEveryBranchDoor()
    {
        var home = await BranchAsync("ax-home");
        var foreign = await BranchAsync("ax-foreign");
        var delegated = await BranchAsync("ax-delegated");
        var target = await ScopedStaffAsync("wr_axis_target", StaffRoles.Employee,
            home, "Assigned", new[] { delegated });

        using var scope = _root.CreateScope();
        var clerk = ControllerOf(scope, "staff", StaffRoles.Employee);

        var attempts = new (string Why, UpdateUserDto Dto)[]
        {
            ("نقلٌ إلى مركزٍ آخرِ", new UpdateUserDto { FullName = "اسمٌ", BranchId = foreign }),
            ("تفريغُ المركزِ الأصلي", new UpdateUserDto { FullName = "اسمٌ", BranchId = 0 }),
            ("توسيعُ النطاقِ", new UpdateUserDto { FullName = "اسمٌ", BranchScope = "All" }),
            ("إسنادُ مركزٍ زائدٍ", new UpdateUserDto
            { FullName = "اسمٌ", BranchIds = new List<int> { delegated, foreign } }),
            ("سحبُ التفويضِ كلِّهِ", new UpdateUserDto { FullName = "اسمٌ", BranchIds = new List<int>() })
        };

        foreach (var (why, dto) in attempts)
        {
            var result = await clerk.Update(target, dto);
            Assert.True(StatusOf(result) == 403, $"مسموحٌ بما ليسَ للموظفِ: {why}");
            // والرفضُ يسمّي بابَهُ: من طُرِدَ وهو يُحرِّرُ المراكزَ لا يُطلَبُ منهُ أن يستنتجَ.
            OrdinalText.Has(BranchDoorMessage, MessageOf(result), why);
        }

        // ولا كتابةَ من وراءِ الرفضِ: العمودانِ وسطرُ التفويضِ وبقيةُ البطاقةِ كما كانتْ
        // حرفيّاً — الحرسُ في المتحكّمِ يسبقُ الخدمةَ، فلا تسقطُ النسخةُ المحفوظةُ من
        // نطاقِ البطاقةِ لأنَّ الكتابةَ لم تقعْ أصلاً.
        var untouched = await CardAsync("wr_axis_target");
        Assert.Equal(home, untouched.BranchId);
        Assert.Equal("Assigned", untouched.BranchScope);
        Assert.Equal("موظفُ التجهيزِ wr_axis_target", untouched.FullName);
        Assert.Equal(new[] { delegated }, await DelegatedAsync(target));
        Assert.Equal(UntouchedHash, untouched.Password);

        // والصدىُ يمرُّ: الاسمُ وحدَهُ مع المحورِ كما تقرأُهُ الشاشةُ، بمسافاتٍ وحالةٍ
        // رابعةٍ لا تُحسَبُ — «assigned » و«Assigned» نطاقٌ واحدٌ، والمكرَّرُ وغيرُ الرقمِ
        // لا يُكتبانِ أصلاً فلا يُعَدّانِ تحريكاً.
        var echo = StatusOf(await clerk.Update(target, new UpdateUserDto
        {
            FullName = "اسمٌ مُحرَّرٌ",
            BranchId = home,
            BranchScope = " assigned ",
            BranchIds = new List<int> { delegated, delegated, -3 }
        }));
        Assert.Equal(200, echo);
        var edited = await CardAsync("wr_axis_target");
        Assert.Equal("اسمٌ مُحرَّرٌ", edited.FullName);
        Assert.Equal(home, edited.BranchId);
        Assert.Equal("Assigned", edited.BranchScope);
        Assert.Equal(new[] { delegated }, await DelegatedAsync(target));

        // والمديرُ يعملُ حيثُ رُدَّ الموظفُ: البابُ للمالكِ مفتوحٌ، فلا انقلبَ الحرسُ قفلاً
        // على الإعدادِ نفسِهِ الذي وُضِعَ ليحميَهُ.
        Assert.Equal(200, StatusOf(await ControllerOf(scope, "boss", StaffRoles.Admin)
            .Update(target, new UpdateUserDto
            {
                FullName = "اسمٌ مُحرَّرٌ",
                BranchId = foreign,
                BranchScope = "All",
                BranchIds = new List<int>()
            })));
        var moved = await CardAsync("wr_axis_target");
        Assert.Equal(foreign, moved.BranchId);
        Assert.Equal("All", moved.BranchScope);
        Assert.Empty(await DelegatedAsync(target));
    }

    /// <summary>
    /// مديرٌ يطلبُ دوراً خارجَ الكتالوجِ يُخبَرُ عن دورِهِ لا عن عطلٍ في النظامِ:
    /// بدونِ رسمِ الرفضِ يصيرُ القرارُ 500 في شاشةٍ تعرضُ «خطأٌ داخليٌّ» وتعيدُ المحاولة.
    /// </summary>
    [MySqlFact]
    public async Task UsersUpdate_ByAdmin_WithAnUnknownRole_AnswersFourHundred_NotFiveHundred()
    {
        var id = await StaffAsync("wr_admin_gate", StaffRoles.Employee);

        using var scope = _root.CreateScope();
        var result = await ControllerOf(scope, "boss", StaffRoles.Admin)
            .Update(id, new UpdateUserDto { FullName = "اسمٌ", Role = "SuperAdmin" });

        Assert.Equal(400, StatusOf(result));
        Assert.Contains(StaffRoles.Quoted("SuperAdmin"), MessageOf(result), StringComparison.Ordinal);
        Assert.Contains("دورٌ غيرُ معتمدٍ", MessageOf(result), StringComparison.Ordinal);
        Assert.Equal(StaffRoles.Employee, await StoredRoleAsync("wr_admin_gate"));

        // والمديرُ يعملُ بعدَ الرفضِ: لا المتتبِّعُ انكسرَ ولا البابُ انسدَّ.
        Assert.Equal(200, StatusOf(await ControllerOf(scope, "boss", StaffRoles.Admin)
            .Update(id, new UpdateUserDto { FullName = "اسمٌ", Role = "ACCOUNTANT" })));
        Assert.Equal(StaffRoles.Accountant, await StoredRoleAsync("wr_admin_gate"));
    }

    // ====================================================== ٥) المزامنةُ: البذرُ مرّتينِ لا يحذفُ ولا يكرّرُ

    /// <summary>
    /// البذرُ يجري كلَّ إقلاعٍ، فلا يزيـدُ ما وجدَهُ ولا ينقصُ ما منحَهُ أحدٌ: المجموعةُ
    /// قبلَ الدورةِ الثانيةِ هي نفسُها بعدَها صفاً صفاً، ولا زوجٌ تكرّرَ.
    /// </summary>
    [MySqlFact]
    public async Task PermissionSeed_Reruns_AddNothingDropNothingRepeatNothing()
    {
        var before = await GrantsAsync();
        Assert.Equal(SeededGrants, before.Count);

        await using (var db = Context()) PermissionSeed.Seed(db);
        await using (var again = Context()) PermissionSeed.Seed(again);

        var after = await GrantsAsync();
        Assert.Equal(before, after);
        Assert.Empty(after.GroupBy(g => g, StringComparer.Ordinal).Where(g => g.Count() > 1));
    }

    /// <summary>
    /// العيبُ الذي جاءَ هذا الطورُ ليُغلقَهُ، مُعادٌ على قاعدةٍ رميةٍ: صفٌّ قديمٌ بـ«employee»
    /// بحرفٍ صغيرٍ كانَ «موجوداً» في مجموعةِ المقارنةِ الحسّاسةِ وحدها، فتطلبُ المزامنةُ
    /// إدراجَ «Employee» عليهِ، فيصطدمُ مفتاحُ UNIQUE بأيّةِ قاعدةٍ لا تُميِّزُ الأحرفَ،
    /// فتُلغى «SaveChanges» كلُّها ويبتلعُها «Seed» في صمتٍ — والمنحُ الناقصةُ لبقيةِ
    /// الأدوارِ في تلكَ الدورةِ لا تُبلَغُ عنهُ أبداً. الرسمُ الواحدُ للقراءةِ والكتابةِ
    /// يُبقي الصفَّ القديمَ كما هو (مبدأُ الإضافةِ فقط) ويُتمُّ ما نقصَ.
    /// </summary>
    [MySqlFact]
    public async Task PermissionSeed_LegacyLowercaseRow_DoesNotSwallowTheRestOfTheSync()
    {
        await using (var db = Context())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE RolePermissions SET Role = 'employee' WHERE Role = 'Employee' LIMIT 5");
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM RolePermissions WHERE Role = 'Technician' LIMIT 2");
        }

        // الرقمُ يُقرأُ من القالبِ المجمَّدِ لا من حرفٍ منقوشٍ: موجةُ م٨ زادتِ الفنيَّ رمزاً
        // (البطاقةُ الجامعةُ كانت تسمِّيهِ نصاً)، فأساسُ «ثمانيةٍ» صارَ كاذباً على السطرينِ
        // معاً. الصفةُ المُثبَتةُ هي الصفةُ الأولى: سطرانِ مقطوعانِ يرجعانِ لا يزيدانِ.
        int technicianBaseline = RoleListRatchetTests.GrantCountBaseline["Technician"];
        Assert.Equal(5, (await RoleValuesAsync()).Count(r => r == "employee"));
        Assert.Equal(technicianBaseline - 2, await GrantCountAsync("Technician"));

        await using (var reseed = Context()) PermissionSeed.Seed(reseed);

        // الناقصُ عادَ، والقديمُ لم يُمسَّ: لا حذْفٌ ولا إعادةُ تسميةٍ لصفٍّ قائمٍ.
        Assert.Equal(technicianBaseline, await GrantCountAsync("Technician"));
        Assert.Equal(SeededGrants, (await RoleValuesAsync()).Count);
        Assert.Equal(5, (await RoleValuesAsync()).Count(r => r == "employee"));
        Assert.Empty((await GrantsAsync()).GroupBy(g => g, StringComparer.Ordinal).Where(g => g.Count() > 1));

        // والقوائمُ الحسّاسةُ للحالِ في الطبقاتِ الأخرى تقرأُ الاثنينِ معاً، فلا منحٌ
        // اختفى لأنَّ أحداً كتبَ اسمَ الدورِ صغيراً قبلَ هذا الطورِ.
        var employeeGrants = await GrantCodesAsync("Employee");
        Assert.Equal(RoleListRatchetTests.GrantCountBaseline["Employee"], employeeGrants.Count);
    }

    /// <summary>
    /// خمسةُ قوالبَ بأحجامِها المقيسةِ، ولا قالبَ لمديرٍ ولا لقاسمٍ ولا لأدوارِ البوابةِ:
    /// المنحُ هنا قرارٌ لا توليدٌ، ومن يغيّرُها يغيّرُ الوصولَ في الإنتاجِ.
    /// </summary>
    [MySqlFact]
    public async Task PermissionSeed_LeavesTheFiveRoleTemplates_UntaggedAndUnchanged()
    {
        var expected = new Dictionary<string, int>(RoleListRatchetTests.GrantCountBaseline, StringComparer.Ordinal);

        foreach (var (role, count) in expected)
            Assert.Equal(count, await GrantCountAsync(role));

        Assert.Equal(SeededGrants, (await RoleValuesAsync()).Count);
        Assert.Equal(0, await GrantCountAsync(StaffRoles.Admin));
        Assert.Equal(0, await GrantCountAsync("Client"));
        Assert.Equal(0, await GrantCountAsync("SuperAdmin"));
    }

    /// <summary>
    /// الفرضيةُ نفسها مقاسةٌ لا مفترضةٍ: مفتاحُ (Role, PermissionId) على هذه اللوحةِ لا
    /// يميّزُ الأحرفَ، فـ«eMpLoYeE» صدمَةٌ لا صفٌّ ثانٍ. لو زالَ هذا يوماً — قاعدةٌ بحرفٍ
    /// حسّاسٍ أو فهرسٌ ثنائيٌّ — تبدّلَ سببُ العيبِ لا شكلُ الإصلاحِ، ويظهرُ هنا قبلَ أن
    /// يظهرَ في إقلاعِ الإنتاجِ.
    /// </summary>
    [MySqlFact]
    public async Task RolePermissionUniqueKey_IsCaseInsensitive_OnThisPlate()
    {
        await using var db = Context();
        var pair = await db.RolePermissions.AsNoTracking().OrderBy(r => r.Id).FirstAsync();

        var ex = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO RolePermissions (Role, PermissionId) VALUES ('eMpLoYeE', @pid)",
            new MySqlParameter("@pid", pair.PermissionId)));

        Assert.True(ex is MySqlException mysql && mysql.Number == 1062,
            "لم تُرفَضْ نسخةٌ بحروفٍ صغيرةٍ على المفتاحِ الفريدِ: " + (ex?.GetType().Name ?? "لا استثناءَ"));
        Assert.Equal(SeededGrants, (await RoleValuesAsync()).Count);
    }

    // ====================================================== ٦) الحصيلةُ: لا رسمَ خارجَ الكتالوجِ

    /// <summary>
    /// الأبوابُ الثلاثةُ في جلسةٍ واحدةٍ، بكلِّ رسمٍ ممكنٍ: ما يستقرُّ في العمودِ إما
    /// كتالوجٌ برسمِهِ أو لا شيءَ. هذا هو المعنى التشغيليُّ لـ«لا مسارَ بديلَ يتجاوزُ
    /// التحققَ» — لا مقروءُ الشيفرةِ، بل مكتوبُ القاعدةِ بعدَ كلِّ رحلةٍ.
    /// </summary>
    [MySqlFact]
    public async Task EveryWritePathTogether_StoresNothingOutsideTheCatalogue()
    {
        foreach (var canonical in StaffRoles.Catalog)
        {
            var at = 0;
            foreach (var raw in Spellings(canonical))
                await CreateAsync($"inv_c{at++}_{canonical.ToLowerInvariant()}", raw);

            var id = await StaffAsync($"inv_u_{canonical.ToLowerInvariant()}", StaffRoles.Employee);
            await UpdateAsync(id, new UpdateUserDto
            {
                FullName = "موظفُ الحصيدِ",
                Phone = "0900000000",
                Email = Email,
                Role = canonical + "\u200B",
                Status = "Active"
            });
        }

        await StaffAsync("inv_admin", StaffRoles.Admin);
        using var scope = _root.CreateScope();
        foreach (var canonical in StaffRoles.Catalog)
        {
            var result = await AuthControllerOf(scope, Admin()).Register(new RegisterDto
            {
                Username = $"inv_r_{canonical.ToLowerInvariant()}",
                Password = Password,
                FullName = "موظفُ الحصيدِ",
                Role = "  " + canonical.ToUpperInvariant() + " "
            });
            Assert.Equal(200, StatusOf(result));
        }

        await using var db = Context();
        var stored = await db.Users.AsNoTracking().Select(u => u.Role).ToListAsync();

        Assert.True(stored.Count >= 25, "لم تُمسَّ الأبوابُ الثلاثةُ كلُّها: " + stored.Count);
        foreach (var role in stored)
        {
            Assert.True(StaffRoles.Catalog.Contains(role, StringComparer.Ordinal),
                "دورٌ مخزَّنٌ خارجَ الكتالوجِ أو برسمٍ غيرِ معتمدٍ: «" + role + "»");
            Assert.Equal(StaffRoles.Normalize(role), role);
        }
    }

    // ====================================================== ٧) حدودُ القراءةِ: الورقةُ والقالبُ

    /// <summary>
    /// الطورُ الثالثُ على قاعدةٍ حقيقيةٍ: صفٌّ قديمٌ كُتِبَ دورُهُ برسمٍ لا يقبلُهُ
    /// الكتالوجُ — من زمنٍ كانتِ الكتابةُ فيهِ مفتوحةً — لا يُصلَحُ هنا، بل تُقرأُ نفسُهُ.
    /// الشهادةُ مطلوبةٌ في الاتجاهينِ معاً، لأنَّ أحدهُما يُغري بالخطإِ في الآخرِ: الورقةُ
    /// الصادرةُ عنهُ تحملُ الرسمَ المعتمدَ فتفتحُ أبوابَ دورِها (لا «صلاحياتٌ بلا أبوابٍ»)،
    /// وختمُها يُطابِقُ ما يحسبُهُ الحارسُ من العمودِ الخامِ فلا تُسحَبُ جلسةٌ حيّةٌ بحرفٍ
    /// (لا «إصلاحٌ» بطردٍ صامتٍ). ولا كتابةَ في العمودِ: بقيَ كما كانَ شاهداً على الاستطلاعِ.
    /// </summary>
    [MySqlTheory]
    [InlineData(StaffRoles.Admin)]
    [InlineData(StaffRoles.Accountant)]
    [InlineData(StaffRoles.Employee)]
    [InlineData(StaffRoles.Support)]
    [InlineData(StaffRoles.Technician)]
    [InlineData(StaffRoles.SalesPerson)]
    public async Task Read_LegacySpelling_IssuesCanonicalPaper_AndKeepsTheSessionLive(string canonical)
    {
        var at = 0;
        foreach (var raw in Spellings(canonical))
        {
            var username = $"rd_{at++}_{canonical.ToLowerInvariant()}";
            var id = await StaffAsync(username, raw);

            var card = await CardAsync(username);
            // العمودُ لم يُمسَّ: حدودُ القراءةِ تُطابِقُ الرسمَ ولا تُبدِّلُ المخزَّنَ،
            // فلو وصلَ هنا رسمٌ آخرُ لكانَ التطبيعُ تسلَّلَ إلى الكتابةِ خفيةً.
            Assert.Equal(raw, card.Role);

            var paper = PaperOf(card);
            var role = paper.FindFirstValue(ClaimTypes.Role);

            Assert.Equal(canonical, role);
            Assert.True(paper.IsInRole(canonical),
                "بابُ «" + canonical + "» مُغلَقٌ على ورقةٍ صدرتْ من صفٍّ كُتِبَ «" + raw + "»");
            Assert.Equal(canonical == StaffRoles.Admin, PermissionService.IsAdminRole(role));

            using var scope = _root.CreateScope();
            var verdict = await scope.ServiceProvider
                .GetRequiredService<StaffSessionAuthority>().VerifyAsync(paper);

            Assert.Equal(StaffSessionAuthority.Fate.Live, verdict.Fate);
            Assert.Equal(id, verdict.UserId);
        }
    }

    /// <summary>
    /// الدورُ الواحدُ قالبٌ واحدٌ مهما كُتِبَ اسمُهُ: الشاشةُ تسألُ برسمِ السائلِ، فقبلَ
    /// الوصلِ كانَ «  EMPLOYEE\t» يسألُ عن دورٍ لا يعرفُهُ أحدٌ فيرجِعُ خالياً لموظفٍ لهُ
    /// ثلاثونَ باباً. المقارنةُ مجموعتُهُنَّ لا عددُهنَّ: تبادلُ منحٍ بينَ دورينِ يُبقي
    /// العددَ كما هو ويقلِبُ الوصولَ، والرتيبُ وحدهُ يراهُ.
    /// </summary>
    [MySqlTheory]
    [InlineData(StaffRoles.Admin)]
    [InlineData(StaffRoles.Accountant)]
    [InlineData(StaffRoles.Employee)]
    [InlineData(StaffRoles.Support)]
    [InlineData(StaffRoles.Technician)]
    [InlineData(StaffRoles.SalesPerson)]
    public async Task Read_EverySpelling_AsksTheTemplate_GetsTheSameTemplate(string canonical)
    {
        using var scope = _root.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<PermissionService>();

        var baseline = await permissions.GetRolePermissionCodesAsync(canonical);
        Assert.NotEmpty(baseline);

        // والقالبُ المعتمدُ نفسُهُ هو ما في الجدولِ: المديرُ لا قالبَ لهُ فتنفردُ لهُ
        // الشيفرةُ بكلِّ الصلاحياتِ، وغيرُهُ يُسألُ عن منحِهِ حرفاً بحرف.
        var stored = canonical == StaffRoles.Admin
            ? await AllPermissionCodesAsync()
            : await GrantCodesAsync(canonical);
        Assert.Equal(Sorted(stored), Sorted(baseline));

        foreach (var raw in Spellings(canonical))
            Assert.Equal(Sorted(baseline), Sorted(await permissions.GetRolePermissionCodesAsync(raw)));
    }

    /// <summary>
    /// الشقُّ مقيسٌ على اللوحةِ لا محكيٌّ: تسويةُ هذه القاعدةِ تُساوي الأحرفَ وتُهمِلُ
    /// المسافاتِ الطرفيةَ، أمّا البادئةُ فلا تُهمَلُ ومحرفُ التنسيقِ لا يُرى هناك أصلاً.
    /// فمن سألَ الجدولَ بالرسمِ الخامِ — وهو السؤالُ الذي كانَ يقفُ في «PermissionService»
    /// قبلَ الوصلِ — سمعَ جوابَ دورٍ لا وجودَ لهُ، والصفُّ أمامَ عينِهِ باسمِهِ المعتمدِ.
    /// </summary>
    [MySqlFact]
    public async Task Read_RawQuestion_OnThisCollation_IsNotTheCanonicalQuestion()
    {
        var raw = "  " + StaffRoles.Employee.ToUpperInvariant() + "\t";

        // السؤالُ القديمُ حرفاً بحرفٍ: لا صفَّ لم يُعرَّفْ، مع أنَّ منحَ الموظفِ في
        // الجدولِ باسمِهِ المعتمدِ. هذا هو الجوابُ الذي كانَ يصلُ إلى الشاشةِ.
        Assert.Empty(await RawQuestionAsync(raw));

        Assert.Equal(RoleListRatchetTests.GrantCountBaseline[StaffRoles.Employee],
            (await GrantCodesAsync(StaffRoles.Employee)).Count);

        using var scope = _root.CreateScope();
        var asked = await scope.ServiceProvider
            .GetRequiredService<PermissionService>().GetRolePermissionCodesAsync(raw);

        Assert.Equal(RoleListRatchetTests.GrantCountBaseline[StaffRoles.Employee], Sorted(asked).Count);
        Assert.Equal(Sorted(await GrantCodesAsync(StaffRoles.Employee)), Sorted(asked));
    }

    /// <summary>
    /// لا قالبَ يُختَرعُ لمن لا دورَ لهُ: فراغٌ ويتيمٌ يسألانِ فلا يرجعُ شيءُ — لا
    /// «Employee» يُقذَفُ إليهِ السائلُ لأنَّ اسمَهُ كُتِبَ خطأً، ولا صلاحياتُ مديرٍ يقرؤُها
    /// متسامحٌ في رسمٍ يشبهُ «ADMIN» ولا هو هو. الاتساعُ هنا تسريبٌ بحرفٍ واحدٍ.
    /// </summary>
    [MySqlFact]
    public async Task Read_NoTemplateIsInvented_ForBlankAndOrphanRoles()
    {
        using var scope = _root.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<PermissionService>();

        var askew = new[] { "", "   ", "\u200B", (string) null, "SuperAdmin", "admin2", "Client", "مدير" };
        foreach (var ask in askew)
        {
            Assert.False(StaffRoles.IsKnown(ask ?? ""), "يتيمٌ في قائمةِ الأسئلةِ: «" + ask + "»");
            Assert.Empty(await permissions.GetRolePermissionCodesAsync(ask));
        }
    }

    /// <summary>
    /// الحالةُ التي وقفتْ عليها نظريةُ التكافؤِ، فسمُّتها هنا لا إخفاؤُها: « ADMIN\t» في
    /// العمودِ — دورٌ معنيُّهُ مديرٌ ورسمُهُ وسِخٌ. قبلَ الوصلِ كانَ نصفَ مديرٍ: لا بابَ
    /// يفتحُ لهُ ولا قالبَ يجيبُ عنهُ. والطورُ الثالثُ يقرؤُهُ مديرٍ في الموضعينِ معاً،
    /// لا لأنَّ سلطةً أُضيفتْ — لا صلاحيةً دخلتْ قالباً ولا دوراً خرجَ عن الكتالوجِ — بل
    /// لأنَّ الطورَ الثاني قضى عندَ الكتابةِ أنَّ هذا الرسمَ «Admin». عددُ هذه الصفوفِ في
    /// الإنتاجِ يُعرَفُ من الاستطلاعِ قبلَ أيِّ نافذةٍ، لا من هنا.
    /// </summary>
    [MySqlFact]
    public async Task Read_PaddedAdmin_IsTheSameRole_AtTheDoor_AndOnTheScreen()
    {
        var raw = " ADMIN\t";

        // السؤالُ القديمُ جوابُهُ الفراغُ، مع أنَّ الاسمَ في القلبِ اسمُ المديرِ.
        Assert.Empty(await RawQuestionAsync(raw));

        var all = Sorted(await AllPermissionCodesAsync());
        using var scope = _root.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<PermissionService>();

        Assert.Equal(all, Sorted(await permissions.GetRolePermissionCodesAsync(raw)));
        Assert.Equal(all, Sorted(await permissions.GetRolePermissionCodesAsync(StaffRoles.Admin)));

        // والورقةُ الصادرةُ عن الصفِّ نفسه تُوقَّعُ بالرسمِ المعتمدِ، فيكونُ البابُ والمرشّحُ
        // والحارسُ جواباً واحداً لدورٍ واحدٍ — ولا جلسةَ تُسحَبُ لأنَّ اليدَ كتبتْ مسافةً.
        var id = await StaffAsync("rd_padded_admin", raw);
        var card = await CardAsync("rd_padded_admin");
        Assert.Equal(raw, card.Role);

        // والسائلُ من العمودِ لا من الورقةِ: تسعةٌ من ثلاثةَ عشرَ موضعاً تسألُ «IsAdminRole»
        // الخامَ، فكانَ « ADMIN\t» يجحدُ المديريةَ عندَها كلِّها بينما بابُ الدورِ مفتوحٌ
        // من الورقةِ — نصفُ سلطةٍ لا نصفُ مديرٍ. التسويةُ عندَ التعريفِ وحدَهُ، فلا العمودُ
        // مُمِسَّ ولا نطاقٌ يملكُ قاعدةً ثانيةً للمقارنةِ.
        Assert.True(PermissionService.IsAdminRole(card.Role));

        var resolved = await scope.ServiceProvider
            .GetRequiredService<BranchScopeService>().ResolveAsync(id, card.Role);
        Assert.True(resolved.Unrestricted);

        var paper = PaperOf(await CardAsync("rd_padded_admin"));
        Assert.Equal(StaffRoles.Admin, paper.FindFirstValue(ClaimTypes.Role));
        Assert.True(paper.IsInRole(StaffRoles.Admin));

        var verdict = await scope.ServiceProvider
            .GetRequiredService<StaffSessionAuthority>().VerifyAsync(paper);
        Assert.Equal(StaffSessionAuthority.Fate.Live, verdict.Fate);
        Assert.Equal(id, verdict.UserId);
    }

    /// <summary>
    /// المقيسُ عندَ حارسِ الطلبِ لا عندَ شاشةِ الصلاحياتِ: «EffectiveAsync» هو الذي يُجيبُ عن
    /// «[HasPermission]»، وكانَ يسألُ جدولَ المنحِ بالرسمِ الخامِ بينما الورقةُ الموقَّعةُ
    /// تحملُ رسمَ الكتالوجِ — فمن خُزِّنَ «  employee» فُتِحَت لهُ الأبوابُ باسمِ الموظفِ
    /// وأُغلِقَتْ من داخلِها بقائمةٍ فارغةٍ: صلاحيٌّ عندَ البابِ ممنوعٌ عندَ التنفيذِ. بعدَ
    /// الوصلِ بطاقتا دورٍ واحدٍ تتساويانِ حساباً حرفاً بحرفٍ، ولا واحدةٍ زادتْ ولا نقصَتْ.
    /// </summary>
    [MySqlFact]
    public async Task Enforcement_DirtySpelling_ReceivesExactlyWhatTheCanonicalCardReceives()
    {
        var raw = "  " + StaffRoles.Employee.ToLowerInvariant();

        // السؤالُ القديمُ على هذهِ التسويةِ: لا صفَّ، مع أنَّ منحَ الموظفِ باسمِهِ المعتمدِ.
        Assert.Empty(await RawQuestionAsync(raw));

        var dirty = await StaffAsync("rd_enf_dirty", raw);
        var clean = await StaffAsync("rd_enf_clean", StaffRoles.Employee);

        using var scope = _root.CreateScope();
        var permissions = scope.ServiceProvider.GetRequiredService<PermissionService>();

        var template = Sorted(await GrantCodesAsync(StaffRoles.Employee));
        Assert.Equal(RoleListRatchetTests.GrantCountBaseline[StaffRoles.Employee], template.Count);

        var fromClean = Sorted((await permissions.GetEffectivePermissionsAsync(clean)).ToList());
        var fromDirty = Sorted((await permissions.GetEffectivePermissionsAsync(dirty)).ToList());
        Assert.Equal(template, fromClean);
        Assert.Equal(template, fromDirty);

        // ولا اتساعَ بحرفٍ: ما خرجَ عن قالبِ الموظفِ مرفوضٌ على الرسمينِ معاً.
        var outside = (await AllPermissionCodesAsync())
            .Where(c => !template.Contains(c, StringComparer.Ordinal))
            .OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(outside);
        Assert.False(await permissions.HasAsync(clean, outside[0]));
        Assert.False(await permissions.HasAsync(dirty, outside[0]));
    }

    // ====================================================== أدواتُ القياسِ

    private static IEnumerable<string> Spellings(string canonical) => new[]
    {
        canonical,
        canonical.ToLowerInvariant(),
        "  " + canonical.ToUpperInvariant() + "\t",
        canonical + "\u200B"
    };

    private AppDbContext Context() => new(_options, _secrets);

    /// <summary>
    /// الورقةُ كما تصلُ إلى البابِ: توقيعٌ بمفتاحِ اللوحةِ ثم تحقّقٌ ببارامتراتِ القناةِ
    /// نفسِها، فلا قياسَ على يدٍ تبني ادّعاءاتٍ لا يُنتجُها المُصدِرُ.
    /// </summary>
    private ClaimsPrincipal PaperOf(User card)
    {
        var token = new JwtService(Config()).GenerateToken(card);
        var paper = new JwtSecurityTokenHandler().ValidateToken(token,
            JwtService.ValidationParameters(_jwtKey, JwtService.DefaultIssuer, JwtService.DefaultAudience),
            out _);

        Assert.True(paper.Identity?.IsAuthenticated, "لم تُقبلِ الورقةُ في قناةِ التحقّقِ");
        return paper;
    }

    private static List<string> Sorted(List<string> codes) =>
        codes.OrderBy(c => c, StringComparer.Ordinal).ToList();

    private async Task<List<string>> AllPermissionCodesAsync()
    {
        await using var db = Context();
        return await db.Permissions.AsNoTracking().Select(p => p.Code).ToListAsync();
    }

    /// <summary>
    /// السؤالُ كما كانَ يُطرَحُ قبلَ الوصلِ: الرسمُ الخامُ يصلُ إلى «Where» كما كُتِبَ،
    /// فيُجيبُ المُجمِّعُ بحساسيةِ التسويةِ لا برسمِ الكتالوجِ.
    /// </summary>
    private async Task<List<string>> RawQuestionAsync(string role)
    {
        await using var db = Context();
        return await db.RolePermissions.AsNoTracking()
            .Where(r => r.Role == role)
            .Select(r => r.Permission.Code)
            .ToListAsync();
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

    /// <summary>
    /// صحنٌ واحدٌ لكلِّ اختبارٍ: نفسُ ما يبنيهِ Startupُ للطلباتِ في الإنتاجِ في نطاقِ
    /// الموظفينِ، بلا متحكّماتٍ مسجَّلةٍ ولا عمّالٍ يسألونَ أجهزةً حقيقيةً. RadiusService و
    /// MikroTikService فارغتانِ عمدًا: لا مسارَ الدورِ يلمسُهُما، ولو لمسَهُما لانكسرَ
    /// الاختبارُ لا لإهمالِنا بل لتغيّرِ العقدِ.
    /// </summary>
    private ServiceProvider BuildPlate()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddMemoryCache();
        services.AddHttpContextAccessor();
        services.AddSingleton(UrlEncoder.Default);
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

    private async Task<User> CreateAsync(string username, string role, bool omitRole = false)
    {
        using var scope = _root.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<UserService>();
        var dto = new CreateUserDto
        {
            Username = username,
            Password = Password,
            FullName = "موظفُ القياسِ " + username,
            Phone = "0900000000",
            Email = Email,
            Status = "Active",
            BranchId = null,
            BranchScope = "All"
        };
        if (!omitRole) dto.Role = role;
        return await service.Create(dto);
    }

    private async Task<User> UpdateAsync(int id, UpdateUserDto dto)
    {
        using var scope = _root.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserService>().Update(id, dto);
    }

    private async Task<User> CardAsync(string username)
    {
        await using var db = Context();
        return await db.Users.AsNoTracking().FirstAsync(u => u.Username == username);
    }

    /// <summary>
    /// الدورُ كما في العمودِ لا كما في اليدِ: nullٌ وحدهُ يعني أنَّ الصفَّ لم يُنشَأْ،
    /// وغيْرُهُ يُقارَنُ بالمُثاليَّ مقارنةً حسّاسةً بالرسمِ.
    /// </summary>
    private async Task<string> StoredRoleAsync(string username)
    {
        await using var db = Context();
        return await db.Users.AsNoTracking()
            .Where(u => u.Username == username)
            .Select(u => u.Role)
            .SingleOrDefaultAsync();
    }

    private async Task<int> UserCountAsync()
    {
        await using var db = Context();
        return await db.Users.CountAsync();
    }

    /// <summary>بطاقةُ إنشاءٍ مباشرةٌ بلا حارسٍ: للترتيبِ الذي يحتاجُ مديرًا قائمًا قبل الطلب.</summary>
    private async Task<int> StaffAsync(string username, string role, string fullName = null)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = UntouchedHash,
            FullName = fullName ?? "موظفُ التجهيزِ " + username,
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

    /// <summary>مركزٌ رَميٌّ باسمٍ مسمّى: القياسُ على محورِ المراكزِ يحتاجُ مركزينِ لا صفراً.</summary>
    private async Task<int> BranchAsync(string code)
    {
        await using var db = Context();
        var branch = new Branch
        {
            Code = code,
            Name = "مركزُ " + code,
            City = "قياسٌ",
            IsActive = true,
            CreatedAt = DateTime.Now
        };
        db.Branches.Add(branch);
        await db.SaveChangesAsync();
        return branch.Id;
    }

    /// <summary>بطاقةٌ بمحورٍ معلومٍ: فرعٌ أمُّ ونطاقٌ صريحٌ وقائمةُ تفويضٍ — لا فراغٌ يُفسَّرُ.</summary>
    private async Task<int> ScopedStaffAsync(string username, string role, int? branchId,
        string branchScope, IEnumerable<int> delegated)
    {
        await using var db = Context();
        var user = new User
        {
            Username = username,
            Password = UntouchedHash,
            FullName = "موظفُ التجهيزِ " + username,
            Phone = "0900000000",
            Email = Email,
            Role = role,
            Status = "Active",
            BranchId = branchId,
            BranchScope = branchScope,
            CreatedAt = DateTime.Now
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        foreach (var b in delegated)
            db.UserBranchAccesses.Add(new UserBranchAccess
            {
                UserId = user.Id,
                BranchId = b,
                CreatedAt = DateTime.Now
            });
        await db.SaveChangesAsync();
        return user.Id;
    }

    /// <summary>تفويضُ البطاقةِ كما في القرصِ لا كما في الطلبِ: القائمةُ مرتَّبةٌ يقارَنُ بها ما تراه الشاشةُ.</summary>
    private async Task<List<int>> DelegatedAsync(int userId)
    {
        await using var db = Context();
        return await db.UserBranchAccesses.AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => a.BranchId)
            .OrderBy(b => b)
            .ToListAsync();
    }

    private async Task<List<AuditLog>> AuditAsync(string action)
    {
        await using var db = Context();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == action)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }

    private async Task<List<string>> GrantsAsync()
    {
        await using var db = Context();
        return (await db.RolePermissions.AsNoTracking()
                .Select(r => new { r.Role, Code = r.Permission.Code })
                .ToListAsync())
            .Select(x => x.Role + "\u0001" + x.Code)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<string>> RoleValuesAsync()
    {
        await using var db = Context();
        return await db.RolePermissions.AsNoTracking().Select(r => r.Role).ToListAsync();
    }

    private async Task<int> GrantCountAsync(string role)
    {
        await using var db = Context();
        // العدُّ بالرسمِ لا بحساسيةِ القاعدةِ: السؤالُ «كم منحةً لدورِ الموظفِ؟» واحدٌ في
        // الطبقاتِ كلِّها، والرسمُ المعتمدُ هو ما تُقارَنُ بهِ الكتالوجاتُ.
        return (await RoleValuesAsync()).Count(r => StaffRoles.Normalize(r) == role);
    }

    private async Task<List<string>> GrantCodesAsync(string role)
    {
        await using var db = Context();
        var ids = await db.RolePermissions.AsNoTracking()
            .Where(r => r.Role == role)
            .Select(r => r.PermissionId)
            .ToListAsync();
        return await db.Permissions.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => p.Code)
            .ToListAsync();
    }

    private static UsersController ControllerOf(IServiceScope scope, string name, string role)
        => new(scope.ServiceProvider.GetRequiredService<UserService>(),
               scope.ServiceProvider.GetRequiredService<BranchScopeService>())
        {
            ControllerContext = new ControllerContext { HttpContext = Request(name, role) }
        };

    private AuthController AuthControllerOf(IServiceScope scope, ClaimsPrincipal user)
        => new(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            new JwtService(Config()),
            new PasswordService(),
            scope.ServiceProvider.GetRequiredService<PermissionService>(),
            scope.ServiceProvider.GetRequiredService<AuditService>(),
            null!, null!, null!,
            NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
        };

    private static HttpContext Request(string name, string role)
        => new DefaultHttpContext { User = Principal(name, role) };

    private static ClaimsPrincipal Principal(string name, string role)
        => new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Role, role)
        }, "TestAuth"));

    private static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());

    /// <summary>يدُ المديرِ كما تُرجِعُها القناةُ بعدَ تحقّقٍ ناجحٍ: اسمٌ ودورٌ وحصّةٌ مُثبتةٌ.</summary>
    private static ClaimsPrincipal Admin() => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.Name, "wr_director"),
        new Claim(ClaimTypes.Role, StaffRoles.Admin)
    }, "TestAuth"));

    /// <summary>رمزُ الحالةِ كما يقرؤُهُ المُضيفُ: «Ok» و«BadRequest» و«StatusCode» صنفٌ واحدٌ.</summary>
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
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: رسمُ الدورِ المخزَّنَ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }

    private sealed class MySqlTheoryAttribute : TheoryAttribute
    {
        public MySqlTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: رسمُ الدورِ المخزَّنَ يُقاسُ على قاعدةٍ رميةٍ لا على ذاكرةٍ.";
        }
    }
}
