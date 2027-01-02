using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الكتالوجُ صارَ بوابةً: لا دورَ يُخزَّنُ إلا برسمِهِ المعتمد، ومن خرجَ عنهُ يُرفَضُ ولا
/// يُخفَّضُ. هذا الملفُ يقيسُ العقدَ في الشجرةِ — كلُّ موضعٍ يكتبُ دورَ موظفٍ يمرُّ على
/// «StaffRoles»، ولا موضعَ يمرُّ عليهِ النصُّ كما وصلَ من الطلبِ — وطبقةُ القاعدةِ
/// (StaffRoleWriteDbTests) تقيسُ السلوكَ الحيَّ على الأسماءِ نفسِها. الحارسُ النصيُّ يبقى
/// حينَ تُطفَأُ القاعدةُ، فمن فتحَ مسارَ كتابةٍ جديداً للدورِ يُسألُ في البناءِ لا بعدَ
/// شهرٍ على قاعدةٍ حقيقيةٍ فيها من حُفِظَ بدورٍ لا قالبَ لهُ.
///
/// حدودُ الأمانةِ هنا مكتوبةٌ: النصُّ لا يُثبِتُ أنَّ الرفضَ 400 ولا أنَّ التصعيدَ محجوبٌ،
/// فذلكَ مقيسٌ صراحةً على قاعدةٍ رميةٍ في الطبقةِ الأخرى. ما يُثبَتُ في هذا الملفِ هو أنَّ
/// الموضعَ موجودٌ، وأنَّ لا موضعَ رابعاً سِواهُ، وأنَّ منحَ الكتالوجِ لم تُمسَّ.
/// </summary>
public sealed class StaffRoleWriteGuardTests
{
    // ==================== ١) بوابةُ الكتابةِ في الخدمة ====================

    /// <summary>
    /// «Role = dto.Role» هو العيبُ بعينِهِ: النصُّ الوصلُ يدخلُ الجدولَ كما كُتِبَ، فتنفصلُ
    /// حساسيةُ الحروفِ في «[Authorize(Roles=…)]» عن تسامحِ «IsAdminRole» عن collationِ
    /// القاعدةِ في موظفٍ يملكُ كلَّ شيءٍ ولا يفتحُ باباً. الزوالُ هنا شرطٌ لا زينةٌ.
    /// </summary>
    [Fact]
    public void UserService_NeverStoresTheRoleAsItArrived()
    {
        var code = StripComments(Read("Services", "UserService.cs"));

        OrdinalText.Lacks("Role = dto.Role", code, "الإنشاءُ يكتبُ الرسمَ المعتمدَ لا الوصلَ");
        OrdinalText.Lacks("user.Role = dto.Role", code, "التعديلُ يكتبُ الرسمَ المعتمدَ لا الوصلَ");

        // التوقيعُ المسموحُ بهِ في الملفِ: تعريفٌ واحدٌ ودعوةٌ عندَ الإنشاءِ ودعوةٌ عندَ التعديلِ.
        Assert.Equal(3, Count(code, "ApprovedRoleAsync"));

        OrdinalText.Has("if (StaffRoles.TryCanonical(raw, out var canonical)) return canonical;", code,
            "الحارسُ يقبلُ المعتمدَ ويرجِعُ رسمَهُ");
        OrdinalText.Has("throw Rejection.BadRequest(", code,
            "المرفوضُ رفضٌ برمزِ الطلبِ لا خفضٌ صامتٌ");
        OrdinalText.Has("Role = role,", code, "صفُّ الموظفِ الجديدِ يُبنى بالدورِ المُقرَّرِ");

        // والترتيبُ جزءٌ من الحارسِ لا تفصيلٌ فيه: «ApprovedRoleAsync» ترمي بعدَ أن تكتبَ
        // سطرَ الأمانِ، وكتابةُ السطرِ تحفظُ ما على المتتبِّعِ من تعديلٍ. فمن تأخَّرَ قرارُ
        // الدورِ عن رأسِ «Update» مضى الاسمُ والهاتفُ والبريدُ مع مرفوضٍ — بطاقةٌ نصفُها
        // مقبولٌ لا تُرَدُّ بطلبٍ واحدٍ ولا يراها أحدٌ في أيِّ اختبارِ ردٍّ.
        var updateBody = Method(code, "public async Task<User> Update(int id, UpdateUserDto dto)");
        OrdinalText.Has("user.Role = role;", updateBody, "مسارُ التعديلِ يمرُّ بالحارسِ");
        var decided = updateBody.IndexOf("ApprovedRoleAsync(dto.Role", StringComparison.Ordinal);
        var firstWrite = updateBody.IndexOf("user.FullName =", StringComparison.Ordinal);
        Assert.True(decided >= 0 && firstWrite > decided,
            "قرارُ الدورِ يجبُ أن يسبقَ أيَّ كتابةٍ على البطاقةِ، وإلا حُفِظَ المرفوضُ معَ المقبولِ");
    }

    /// <summary>
    /// الرفضُ قرارٌ أمنيٌّ، فيُشهَدُ عليهِ في سجلِّ الأمانِ. والشهادةُ عن السؤالِ لا عن
    /// صاحبِهِ: اسمُ الموظفِ وبريدُهُ وهاتفُهُ وكلمةُ مرورِهِ ليست جزءاً من دورٍ مرفوضٍ،
    /// وِسجلٌّ يكرُّها ينقلُ بياناتٍ شخصيةٍ إلى مكانٍ يقرؤُهُ من لا يحتاجُها.
    /// </summary>
    [Fact]
    public void RejectionAudit_NamesTheRoleOnly_AndCarriesNoCredentialOrPersonalData()
    {
        foreach (var (file, label) in new[]
                 {
                     ("Services/UserService.cs", "Users/Create + Users/Update"),
                     ("Controllers/AuthController.cs", "Register")
                 })
        {
            var code = StripComments(Read(file.Split('/')));
            var calls = Regex.Matches(code, "LogSecurity\\((?<args>[^;]*RoleRejected[^;]*)\\)");
            Assert.True(calls.Count > 0, $"لا سطرَ أمانٍ لرفضِ الدورِ في {label}");

            foreach (Match call in calls)
            {
                var args = call.Groups["args"].Value;
                foreach (var forbidden in new[]
                         {
                             "dto.Password", "Password =", "password", "secret", "token",
                             "dto.Email", "dto.Phone", "dto.Username", "asUsername",
                             "newUser.Username", "user.Username"
                         })
                {
                    OrdinalText.Lacks(forbidden, args,
                        $"{label}: شهادةُ رفضِ الدورِ لا تحملُ {forbidden}");
                }
            }
        }
    }

    // ==================== ٢) بوابةُ التسجيل ====================

    /// <summary>
    /// «/api/auth/register» بابٌ AllowAnonymous وراءَ حارسِ «أوَّلُ مستخدمٍ»: التجهيزُ
    /// الأولُ Adminٌ دائماً كما كانَ، وبعدهُ الدورُ قرارُ المديرِ — لكنَّ القرارَ لا يُخزَّنُ
    /// بحرفٍ ضائع. والمرفوضُ يُردُّ قبلَ «new User»: صفٌّ وُلِدَ ثم رُدَّ لا يُرجَعُ عنهُ
    /// بالحفظِ، فيبقى في الجدولِ موظفٌ لا يعرفُ أحدٌ كيفَ جاء.
    /// </summary>
    [Fact]
    public void Register_StoresCanonicalRoleAndRefusesBeforeTheRowIsBuilt()
    {
        var code = StripComments(Read("Controllers", "AuthController.cs"));

        OrdinalText.Lacks("Role = hasUsers ? (dto.Role ?? \"Admin\") : \"Admin\"", code,
            "الرسمُ الوصلُ لم يعدْ يُكتبُ في البطاقةِ");
        OrdinalText.Has("var requestedRole = hasUsers ? (dto.Role ?? StaffRoles.Admin) : StaffRoles.Admin;",
            code, "التجهيزُ الأولُ يبقى Adminٌ كما كانَ");
        OrdinalText.Has("if (!StaffRoles.TryCanonical(requestedRole, out var approvedRole))", code,
            "البوابةُ تُسألُ قبلَ الكتابةِ");
        OrdinalText.Has("Role = approvedRole,", code, "المخزَّنُ رسمُ الكتالوجِ");
        OrdinalText.Has("LogSecurity(\"RegisterRoleRejected\", \"Denied\"", code,
            "محاولةُ الدورِ المجهولِ شهيدةٌ في سجلِ الأمانِ");

        Assert.True(code.IndexOf("TryCanonical(requestedRole", StringComparison.Ordinal)
                        < code.IndexOf("var newUser = new User", StringComparison.Ordinal),
            "الرفضُ يجبُ أن يسبقَ بناءَ الصفِّ");
        Assert.True(code.IndexOf("TryCanonical(requestedRole", StringComparison.Ordinal)
                        < code.IndexOf("Users.Add(newUser", StringComparison.Ordinal),
            "الرفضُ يجبُ أن يسبقَ الإدراجَ في الجدولِ");
    }

    // ==================== ٣) لا مسارَ رابعًا ====================

    /// <summary>
    /// مواضعُ إنشاءِ صفِّ موظفٍ ثلاثةٌ لا أكثر: الخدمةُ (شاشةُ الموظفينِ)، «register»
    /// (التجهيزُ ونداءُ المديرِ)، و«SeedData» (إقلاعٌ بأدوارٍ مكتوبةٍ برسمِ الكتالوجِ).
    /// كلُّ موضعٍ يكتبُ الدورَ مسمّىً هنا، ودخولُ رابعٍ يُسألُ صاحبُهُ بدلَ أن يمرَّ في
    /// صمتِ الماسحِ — وهو عينُ ما طلبَهُ المالكُ: «لا تفترضْ أنَّ UserService هو المسارُ الوحيدُ».
    /// </summary>
    [Fact]
    public void StaffRowCreationSites_AreExactlyTheNamedThree()
    {
        var root = RepositoryRoot();
        var found = new List<string>();

        var files = Directory.GetFiles(Path.Combine(root, "Services"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(root, "Controllers"), "*.cs"))
            .Concat(Directory.GetFiles(root, "*.cs"))
            .Where(f => !Path.GetFileName(f).Contains("Tests", StringComparison.Ordinal));

        var creation = new Regex(@"(?:_context|context|db|_db)\.Users\.(?:Add|AddRange|Update)\s*\(");
        foreach (var file in files)
        {
            if (creation.IsMatch(StripComments(File.ReadAllText(file))))
                found.Add(Relative(root, file));
        }

        var expected = new[] { "SeedData.cs", "Services/UserService.cs", "Controllers/AuthController.cs" };
        var sorted = StringComparer.Ordinal;
        // المواضعُ مجموعةٌ لا ترتيبٌ: ما يُثبَتُ هنا أنَّ البابِ نفسِهِ لا بابَ رابعَهُ.
        Assert.True(expected.OrderBy(f => f, sorted).SequenceEqual(found.OrderBy(f => f, sorted), sorted),
            "مواضعُ إنشاءِ صفِّ الموظفِ تحرَّكتْ: المتوقعُ [" + string.Join(", ", expected) +
            "] والواقعُ [" + string.Join(", ", found) + "]");
    }

    /// <summary>
    /// وكلُّ كتابةٍ للدورِ في تلكَ المواضعِ إما دعوةُ الحارسِ أو متغيّرٌ خرجَ منهُ أو حرفٌ
    /// يعرفُهُ الكتالوجُ (وهو حالُ «SeedData»). «Role = dto.Role» هنا ليسَ أسلوباً سيّئاً
    /// بل ثغرةٌ: من كتَبَهُ من بوابةِ Import غداً أفلتَ من الطورِ كلِّهِ، فالحارسُ يسمّي
    /// الموضعَ والكتابةَ معاً ولا يكتفي بالعدِّ.
    /// </summary>
    [Fact]
    public void EveryRoleAssignment_IsEitherGuardedOrACanonicalLiteral()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "await ApprovedRoleAsync(dto.Role, \"Users/Update\")",
            "role",
            "approvedRole",
            "\"Admin\"",
            "\"Accountant\"",
            "\"Employee\"",
        };

        var offenders = new List<string>();
        var writings = 0;
        foreach (var relative in new[] { "Services/UserService.cs", "Controllers/AuthController.cs", "SeedData.cs" })
        {
            var code = StripComments(Read(relative.Split('/')));
            // النقطةُ مسموحةٌ قبلَ «Role»: «user.Role = …» كتابةٌ كـ«Role = …» داخلَ
            // المُهيِّءِ سواءً. منْعُها كانَ يُعمي الحارسَ عن بابِ التحديثِ نفسِهِ،
            // والقطعُ عندَ الفاصلةِ كانَ يَبتُرُ دعوةَ الحارسِ فيبدو مجهولاً.
            foreach (Match m in Regex.Matches(code, @"(?<![A-Za-z0-9_])Role\s*=(?!=)\s*([^;\n]+)"))
            {
                writings++;
                var right = m.Groups[1].Value.Trim().TrimEnd(',', ';');
                if (!allowed.Contains(right)) offenders.Add($"{relative}: Role = {right}");
            }
        }

        Assert.True(offenders.Count == 0,
            "كتابةُ دورٍ خارجَ الحارسِ:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        // والفعلُ المُثبَتُ لا الصفرُ: ستُّ كتاباتٍ في الملفاتِ الثلاثةِ يومَ الطورِ الثاني.
        Assert.Equal(6, writings);
    }

    // ==================== ٤) المتحكِّمُ: الحرسُ قبلَ الخدمةِ والرمزُ بعدَها ====================

    /// <summary>
    /// حارسُ التصعيدِ يجبُ أن يسبقَ الخدمةَ، ورفضُ الخدمةِ يجبُ أن يخرجَ برمزِهِ: لو تأخّرَ
    /// الحرسُ لَمَسَّ موظفٌ «users.manage» بطاقةَ مديرٍ قبلَ أن يُسألَ عنها، ولو بقيَ الرفضُ
    /// بلا رسمٍ صارَ قرارُ الدورِ 500 في شاشةٍ تعرضُ «خطأٌ داخليٌّ» وتعيدُ المحاولة.
    /// </summary>
    [Fact]
    public void UsersController_GuardsPrivilegeFirst_AndRendersTheTaggedRejection()
    {
        var code = StripComments(Read("Controllers", "UsersController.cs"));
        var update = Method(code, "public async Task<IActionResult> Update(int id");

        OrdinalText.Has("if (!IsAdmin)", update, "بوابةُ الصلاحياتِ في صدرِ الفعلِ");
        OrdinalText.Has("StaffRoles.Normalize(dto.Role)", update,
            "مقارنةُ الدورِ تُقاسُ بالرسمِ المعتمدِ لا بالنصِّ الوصلِ");
        OrdinalText.Has("StaffRoles.Normalize(target.Role)", update,
            "والمخزَّنُ يُقاسُ بالرسمِ نفسِهِ فلا ينقلبُ الاسمُ ترقيةً");
        OrdinalText.Has("StringComparison.Ordinal", update, "المقارنةُ ترتيبيةٌ لا لغويةٌ");
        OrdinalText.Has("PermissionService.IsAdminRole(target.Role)", update,
            "بطاقةُ المديرِ لا يلمسُها صاحبُ users.manage");
        OrdinalText.Has("var status = Rejection.StatusOf(ex);", update, "الرفضُ الموسومُ يُقرأُ رمزُهُ");
        OrdinalText.Has("if (status == null) throw;", update,
            "غيرُ الموسومِ عطلٌ يبقى لمسارِ الاستثناءاتِ ولا يُلبَسُ 400");

        Assert.True(update.IndexOf("if (!IsAdmin)", StringComparison.Ordinal)
                    < update.IndexOf("_service.Update(id, dto)", StringComparison.Ordinal),
            "الحارسُ يجبُ أن يسبقَ الخدمةَ");

        var notAdmin = Method(code, "private ObjectResult NotAdmin");
        OrdinalText.Has("Status403Forbidden", notAdmin, "الترقيةُ مرفوضةٌ 403 لا 400");
    }

    // ==================== ٥) PermissionSeed: قراءةٌ وكتابةٌ بمفتاحٍ واحد ====================

    /// <summary>
    /// المزامنةُ كانت تقُرَأُ الجدولَ بحساسيةِ الحرفِ وتكتبُ بقاموسٍ لا يُميّزُهُ: صفٌّ
    /// «employee» لا يُرى عندَ «Employee»، فيُطلَبُ إدراجٌ ثانٍ على (Role, PermissionId)
    /// فيصطدمُ بالمفتاحِ الفريدِ وتُلغى مزامنةُ الصلاحياتِ كلُّها بصفتها فشلَ زرعٍ.
    /// المقياسُ أن تتوحّدَ الجهةُ الواحدةُ في القراءةِ والكتابةِ.
    /// </summary>
    [Fact]
    public void RolePermissionSync_ReadsAndWritesTheSameCanonicalKey()
    {
        var code = StripComments(Read("PermissionSeed.cs"));
        var sync = Method(code, "private static void SyncRolePermissions");

        OrdinalText.Has("RoleKey(x.Role)", sync, "قراءةُ المنحِ القائمةِ بالمفتاحِ المعتمدِ");
        OrdinalText.Has("var key = RoleKey(role);", sync, "قالبُ الزرعِ بنفسِ المفتاحِ");
        OrdinalText.Has("new RolePermission { Role = key, PermissionId = permissionId }", sync,
            "المكتوبُ هو المفتاحُ المعتمدُ لا ما وُصِلَ");
        OrdinalText.Lacks("(x.Role ?? \"\").Trim(), x.PermissionId", sync,
            "القراءةُ الحسّاسةُ للحرفِ زالتْ");

        // ومبدأُ add-only لا يمسّهُ التوحيدُ: لا حذفَ ولا تحديثَ لصفٍّ قائمٍ في المزامنةِ.
        foreach (var forbidden in new[] { ".Remove(", "RemoveRange(", "ExecuteDelete", "DELETE FROM" })
            OrdinalText.Lacks(forbidden, sync, "المزامنةُ تضيفُ فقط");
    }

    /// <summary>
    /// دورٌ خارجَ الكتالوجِ في جدولِ المنحِ (إرثُ «Supervisor» أو ترميمٌ يدويٌّ) يبقى كما هو:
    /// التوحيدُ للمقارنةِ لا إعادةُ تسميةٍ لما منحَهُ أحدٌ سابقاً، فالحذفُ أو التبديلُ كانَ
    /// ليقلبَ صلاحياتِ حساباتٍ قائمةٍ — وهو خارجَ هذا الطورِ بنصِّهِ.
    /// </summary>
    [Fact]
    public void RoleKey_PreservesUnknownRoles_Verbatim()
    {
        var code = StripComments(Read("PermissionSeed.cs"));
        OrdinalText.Has("StaffRoles.TryCanonical(raw, out var canonical) ? canonical : (raw ?? \"\").Trim()",
            code, "مجهولٌ يبقى مقتصَّاً كما كُتِبَ");

        // والقوالبُ الخمسةُ كلها معتمدةٌ برسمِها، فالتوحيدُ لا يُبدّلُ منحاً على قاعدةٍ نظيفةٍ.
        foreach (var template in SeededTemplateNames())
        {
            Assert.True(StaffRoles.TryCanonical(template, out var canonical),
                $"قالبٌ في الزرعِ خارجَ الكتالوجِ: {template}");
            Assert.Equal(template, canonical);
        }
    }

    /// <summary>
    /// تجميدُ المضمونِ، لا العددِ وحدَهُ: «CatalogGrants_PerTemplateSize» يمنعُ تحوّلَ منحٍ
    /// إلى منحٍ في الحسابِ النهائيِّ، وحجمُ كلِّ قالبٍ على حدةٍ، بينما يقيسُ هذا بصمةَ
    /// الأسماءِ والرموزِ معاً — تبدّلُ رمزٍ واحدٍ داخلَ قالبٍ دونَ تغييرِ عددِهِ قرارُ صلاحياتٍ
    /// لا زخرفٌ، والطورُ كلُّهُ «دونَ تغييرِ المنحِ الحاليةِ».
    /// البصمةُ محسوبةٌ على شجرةِ الدمجِ (٢٠٢٧-٠١-٠٢: 83ff50e في ee74996) لا على فرعٍ
    /// واحدٍ: مئةٌ وخمسٌ وخمسونَ منحةً في خمسةِ قوالبَ. تُعادُ حسابُها بـ«qa/seed-digest.py»،
    /// والطريقةُ هي المجمَّدةُ لا الرقمُ — فالأولى (١٢٥ / «1cab62f4e32320dd» بعدَ الدفعةِ
    /// الرابعةِ) أُعيدَ حسابُها بنفسِ الخطواتِ على شجرةِ HEAD فطابقتِ الرقمَ المجمَّدَ يومَها.
    /// ومن أينَ جاءَ العددُ موجةً موجةً:
    /// م٤ (١٢٥ ← ١٢٩): أربعةُ أسطرٍ في قالبِ الموظفِ («clients.identifiers.view»،
    /// و«clients.branch.assign»، و«clients.subscription.dates»، و«clients.password.issue»).
    /// م٥ (١٢٩ ← ١٣٦): سبعٌ — خمسٌ للمحاسبِ («materials.import»، و«materials.create»،
    /// و«materials.update»، و«products.create»، و«products.update») واثنتانِ للموظفِ
    /// («materials.create»، و«products.create»).
    /// م٦ (١٣٦ ← ١٤٧): أحدَ عشرَ سطرًا — خمسةٌ للنافذةِ ومثلُها للمحاسبِ («sales.create»،
    /// و«sales.invoice.create»، و«purchases.create»، و«purchases.invoice.create»،
    /// و«expenses.voucher.create») وواحدٌ لموظفِ المبيعاتِ («sales.create» وحدَهُ، لأنَّهُ
    /// لم يكنْ في قائمةِ فاتورةِ المبيعاتِ).
    /// م٧ (١٤٧ ← ١٤٨): سطرٌ واحدٌ «network.inventory.manage» للقالبِ التقنيِّ، لأنَّ حاجزَ
    /// جردِ الشبكةِ كانَ نصَّ «Admin,Technician» ولا يدَ ثانيةً فيهِ؛ وأمَّا
    /// «mikrotik.device.control» و«ledger.import» فبلا قالبٍ كما كانَ باباهُما «Admin»
    /// وحدَهُ، وسِترَ الوصلاتُ رمزانِ كانا ممنوحينِ قبلَها فلَم تزِدْ منحًا.
    /// م٨ (١٤٨ ← ١٥٢): أربعةُ أسطرٍ — ثلاثةٌ للبطاقةِ الجامعةِ (النافذةُ والدائرةُ والتقنيُّ)
    /// لأنَّ نصَّ حاجزِها الصنفِيَّ كانَ يسمّيهِما معًا، وواحدٌ للموزّعينَ بيدِ المحاسبِ لأنَّ
    /// قائمتَهُ كانتْ «Admin,Accountant».
    /// موجةُ الدمجِ (١٥٢ ← ١٥٥): ثلاثةُ أسطرَ للمحاسبِ وحدَهُ
    /// («cashboxes.custody.override» و«cashboxes.rate.override» و«cashboxes.scope.wide»)،
    /// كلُّ واحدٍ منها كانَ لهُ باسمِهِ في عمودِ الدورِ — فالمنحُ يسمّي يداً كانتْ داخلَةً
    /// رمزاً في الكتالوجِ، ولا واحدُ منه يفتحُ باباً لم يعبرْهُ المحاسبُ من قبلُ.
    /// وكلُّ بابٍ حُذفَ أو اتَّسَعَ بقيَ بلا سطرٍ لأنَّ نصَّهُ كانَ «Admin» وحدَهُ: أبوابُ
    /// الحذفِ الثلاثةُ في م٥ و«clients.password.set» في م٤، و«expenses.voucher.delete» و
    /// «accounts.delete» في م٦، وأبوابُ م٨ الأربعةُ الباقيةُ (إعادةُ بناءِ النافذةِ،
    /// واستيرادُ المشتركينَ، وضبطُ سرِّ الزبونِ، وتقريرُ الأدوارِ) التي سِترَها شرائحُ
    /// السرعةِ والإعداداتُ — أو لأنَّ رمزَيها القائمينِ بيدِ الإدارةِ وحدَها.
    /// والرموزُ نقطيَّةٌ حصرًا لا واصلةَ فيها: «SeedGrants» في حارسِ السجلِّ لا يلتقطُ من
    /// القالبِ إلا ما وافقَ رسمَهُ، فواصلةٌ واحدةٌ تُسقِطُ الرمزَ من العدِّ والتكافؤِ ولا
    /// تُسقِطُهُ من هذهِ البصمةِ — حارسٌ يراهُ وحارسٌ لا يراهُ، وهذا الفرقُ نفسُهُ هو ما
    /// كشفَتْهُ م٥.
    /// </summary>
    [Fact]
    public void SeededGrants_AreFrozen_AtTheMeasuredDigest()
    {
        var grants = SeededGrants().OrderBy(g => g, StringComparer.Ordinal).ToList();

        Assert.Equal(155, grants.Count);
        Assert.Equal("4a3585f9e878c87e", Digest(grants));

        // والعدُّ لكلِّ قالبٍ مسمّىً، فبصمةٌ وحدهُ تُخفي تبادلَ منحٍ بينَ دورينِ لا يراهُ أحدٌ.
        var perTemplate = grants.GroupBy(g => g.Split('|')[0])
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["Employee"] = 43, ["Support"] = 33, ["Accountant"] = 67,
                ["Technician"] = 9, ["SalesPerson"] = 3,
            }.OrderBy(k => k.Key, StringComparer.Ordinal),
            perTemplate.OrderBy(k => k.Key, StringComparer.Ordinal));

        Assert.DoesNotContain(perTemplate.Keys, r => string.Equals(r, StaffRoles.Admin, StringComparison.Ordinal));
        Assert.DoesNotContain(perTemplate.Keys, r => string.Equals(r, "Client", StringComparison.Ordinal));
    }

    // ==================== ٦) الوصلُ تمَّ، والكتالوجُ هو المرجع ====================

    /// <summary>
    /// الكتالوجُ يُسمَّى بالاسمِ في ملفاتٍ معدودةٍ، والقائمةُ مقفلةٌ بالعضويةِ فلا تتوسَّعُ
    /// بتسلُّلِ سطرِ using: الكتابةُ وصلَها الطورُ الثاني في أربعةِ ملفاتٍ، والقراءةُ وصلَها
    /// الطورُ الثالثُ في ملفينِ لا غيرِ — «JwtService» لتوقيعِ الورقةِ وختمِها،
    /// و«PermissionService» لسؤالِ القالبِ. «BranchScopeService» و«ActorScopeService» خارجَ
    /// القائمةِ: الأولى تقرؤُ الدورَ من الورقةِ وقد استوى رسمُها، والثانيةُ طورٌ رابعٌ لم
    /// يُفتَحْ بعدَ.
    /// </summary>
    [Fact]
    public void StaffRoles_IsWired_IntoExactlyTheBoundFiles()
    {
        var root = RepositoryRoot();
        var expected = new[]
        {
            "PermissionSeed.cs",
            "Services/JwtService.cs",
            "Services/PermissionService.cs",
            "Services/UserService.cs",
            "Controllers/AuthController.cs",
            "Controllers/UsersController.cs",
        };

        var files = Directory.GetFiles(Path.Combine(root, "Services"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(root, "Controllers"), "*.cs"))
            .Concat(Directory.GetFiles(root, "*.cs"));

        var live = files
            .Where(f => StripComments(File.ReadAllText(f)).Contains("StaffRoles.", StringComparison.Ordinal))
            .Select(f => Relative(root, f))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

        Assert.True(expected.OrderBy(f => f, StringComparer.Ordinal).SequenceEqual(live, StringComparer.Ordinal),
            "ملفاتٌ تسمّي الكتالوجَ خلافاً للطورينِ الثاني والثالثِ:" + Environment.NewLine +
            "المتوقعُ [" + string.Join(", ", expected) + "] والواقعُ [" + string.Join(", ", live) + "]");
    }

    /// <summary>
    /// كانَ النصُّ «PhaseTwo_LeavesJwtAndPermissionResolutionAlone» يمنعُ على هذينِ الملفينِ
    /// أن يسمّيا الكتالوجَ، لأنَّ المنعَ كانَ هو العقدَ يومَها وحدودُ الطورِ الثاني. الطورُ
    /// الثالثُ قلبَ العقدَ إلى وصلٍ مسمّىً، فواقعةُ المنعِ تُستبدَلُ بواقعةِ الوصلِ بسببٍ
    /// مكتوبٍ لا بحذفٍ: ما بقيَ ممنوعاً هو نطاقُ المراكزِ ومحورُ الفاعلِ، وممنوعٌ عليهِما
    /// إلى أن يُفتَحَ طورُهُما بكلمةٍ لا بانزلاقِ سطرٍ.
    /// </summary>
    [Fact]
    public void PhaseThree_WiresTheTokenAndTheTemplate_AndStillLeavesScopeAlone()
    {
        var jwt = StripComments(Read("Services", "JwtService.cs"));
        OrdinalText.Has("new Claim(ClaimTypes.Role, StaffRoles.Signed(user.Role))", jwt,
            "دورُ الورقةِ يُوقَّعُ برسمِ الكتالوجِ");
        OrdinalText.Has("StaffRoles.Normalize(role)", jwt,
            "ختمُ الجلسةِ يُحسَبُ على الرسمِ المعتمدِ لا على رسمِ الكاتبِ");
        OrdinalText.Lacks("user.Role ?? \"Employee\"", jwt,
            "لا عودةَ إلى النصِّ الخامِ في صفةِ الدورِ");

        var permissions = StripComments(Read("Services", "PermissionService.cs"));
        OrdinalText.Has("StaffRoles.Signed(role)", permissions,
            "قالبُ الدورِ يُسألُ برسمٍ واحدٍ كما تُحمَلُ الورقةُ");
        // كانَ الرسمُ يُحصَلُ عليهِ هنا من «user.Role» مباشرةً، فانتقلَ إلى نواةٍ واحدةٍ
        // يسألُها البابُ وحارسُ المالِ معاً («EffectiveCodesAsync») — والعقدُ لم يتغيَّرْ:
        // القائمةُ المحسوبةُ للطلبِ تُبنى على الرسمِ المعتمدِ لا على خامِ العمودِ. لذا يُثبَتُ
        // الوصلُ من وجهيهِ: البابُ المسلوكُ يمرُّ بالنواةِ، والنواةُ تُوقِّعُ قبلَ السؤالِ.
        OrdinalText.Has("await EffectiveCodesAsync(_context, user.Role, user.Id)", permissions,
            "قائمةُ حارسِ الطلبِ تُحسَبُ من النواةِ الواحدةِ، فلا بابَ يُفتحُ وقائمةٌ تُفرَغُ");
        OrdinalText.Has("var approved = StaffRoles.Signed(role);", permissions,
            "والنواةُ تُوقِّعُ الدورَ قبلَ أن تسألَ المنحَ");
        // والمنعُ باقٍ بحالِهِ: مقارنةُ المنحِ بخامِ العمودِ هي الشقُّ الذي أغلقَهُ الطورُ
        // الثالثُ، فلو عادَ سطرٌ إليهِ انقلَبَتِ البصمةُ وصرَخَ هذا الحارسُ.
        OrdinalText.Lacks("rp.Role == user.Role", permissions,
            "لا سؤالَ عن المنحِ برسمٍ خامٍ: العمودُ يُوقَّعُ أولًا");

        var branches = StripComments(Read("Services", "BranchScopeService.cs"));
        OrdinalText.Lacks("StaffRoles", branches,
            "نطاقُ المراكزِ يقرؤُ الورقةَ بعدَ أن استوى رسمُها، فلا يسمّي الكتالوجَ");

        var actors = StripComments(Read("Services", "ActorScopeService.cs"));
        OrdinalText.Lacks("StaffRoles", actors, "محورُ الفاعلِ طورٌ رابعٌ لم يُفتَحْ بعدَ");
    }

    // ==================== ٧) الراويةُ نفسها: ما يُرفَضُ يُسمَّى بلا محارفَ تتحكَّم ====================

    /// <summary>
    /// «Quoted» هي وجهُ المرفوضِ في الرسالةِ وفي السجلِّ: محارفُ التحكمِ تخرجُ (قيمةُ
    /// اليدِ المرسلةِ سطرٌ مزوَّرٌ في السجلِ إن بقيَ فيها سطرٌ جديدٌ)، والفراغُ يُعلَمُ
    /// عليهِ صراحةً فلا يبقى ««»» بلا مسمًّى.
    /// </summary>
    [Theory]
    [InlineData("SuperAdmin", "«SuperAdmin»")]
    [InlineData("Client", "«Client»")]
    [InlineData("evil\ninjected", "«evilinjected»")]
    [InlineData("\t x\r\n", "«x»")]
    [InlineData("", "(فارغٌ)")]
    [InlineData("   ", "(فارغٌ)")]
    public void Quoted_IsSafeForLogsAndMessages(string raw, string expected)
        => Assert.Equal(expected, StaffRoles.Quoted(raw));

    /// <summary>
    /// والطولُ يُقصُّ عندَ حدِّ عمودِ الدورِ (٤٠) فلا ينفجرَ السجلُ ولا الصفُّ:
    /// القصدُ من التسميةِ إراءةُ المرفوضِ لا تفصيلُهُ حرفاً حرفاً.
    /// </summary>
    [Fact]
    public void Quoted_CutsTheRefusedName_AtTheColumnLimit()
    {
        var raw = new string('A', 42);
        Assert.Equal("«" + new string('A', 40) + "»", StaffRoles.Quoted(raw));
    }

    /// <summary>
    /// البوابةُ تفتحُ الستةَ المعتمدةَ برسمِها وتُغلقُ ما عداها: «Client» و«SuperAdmin»
    /// ليسا دورَيِ موظفٍ، والأولُ تحديدًا بابٌ كانَ مفتوحاً نصّاً — موظفٌ بدورِ مشتركٍ
    /// يقرؤُ في شاشةِ الموظفينِ ولا قالبَ لهُ ولا بطاقةَ دخولٍ في بوابةِ العميلِ.
    /// </summary>
    [Theory]
    [MemberData(nameof(WritableRoles))]
    public void WriteGate_AcceptsOnlyTheCatalog_InItsCanonicalSpelling(string raw, string canonical)
        => Assert.True(StaffRoles.TryCanonical(raw, out var stored) && stored == canonical,
            $"«{raw}» كانَ يجبُ أن تُرجَعَ «{canonical}»");

    [Theory]
    [InlineData("Client")]
    [InlineData("client")]
    [InlineData("CLIENT")]
    [InlineData("SuperAdmin")]
    [InlineData("superadmin")]
    [InlineData("Adminn")]
    [InlineData("Admin\u200Bx")]
    [InlineData("SUPERADMIN")]
    [InlineData("Supervisor")]
    [InlineData("")]
    [InlineData("   ")]
    public void WriteGate_RefusesWhatTheCatalogDoesNotKnow(string raw)
        => Assert.False(StaffRoles.TryCanonical(raw, out _), $"«{raw}» ليسَ دورَ موظفٍ معتمداً");

    public static IEnumerable<object[]> WritableRoles()
    {
        foreach (var name in StaffRoles.Catalog)
        {
            yield return new object[] { name, name };
            yield return new object[] { name.ToLowerInvariant(), name };
            yield return new object[] { "  " + name.ToUpperInvariant() + "\t", name };
            yield return new object[] { name + "\u200B", name };
        }
    }

    // ------------------------------------------------------------------ أدواتُ

    private static IEnumerable<string> SeededTemplateNames() => SeededGrants()
        .Select(g => g.Split('|')[0])
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>«دور|رمز» لكلِّ منحةٍ في «DesiredRoleGrants» — خاصٌّ فلا يُقرأُ إلا من مصدرِهِ.</summary>
    private static List<string> SeededGrants()
    {
        var seed = StripComments(Read("PermissionSeed.cs"));
        var from = seed.IndexOf("DesiredRoleGrants", StringComparison.Ordinal);
        var until = seed.IndexOf("SyncRolePermissions", from, StringComparison.Ordinal);
        Assert.True(from >= 0 && until > from, "لم تُقرأْ قوالبُ الأدوارِ من الزرعِ");

        var grants = new List<string>();
        foreach (Match m in Regex.Matches(seed[from..until],
                     "\\[\"([^\"]+)\"\\]\\s*=\\s*new\\[\\]\\s*\\{([^}]*)\\}"))
        {
            var codes = m.Groups[2].Value.Split(',')
                .Select(c => c.Trim().Trim('"'))
                .Where(c => c.Length > 0);
            grants.AddRange(codes.Select(c => m.Groups[1].Value + "|" + c));
        }

        return grants;
    }

    private static string Digest(IEnumerable<string> lines)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static int Count(string haystack, string needle)
    {
        var n = 0;
        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            n++;
        return n;
    }

    /// <summary>جسدُ الدالةِ من اسمِها إلى القوسِ المغلقِ الذي يُوازنُ فتحَها.</summary>
    private static string Method(string code, string anchor)
    {
        var at = code.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(at >= 0, $"لم يُعثر على «{anchor}» — تحرَّكَ التوقيعُ أم حُذِفَ الحارسُ؟");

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

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    private static string Relative(string root, string file) =>
        Path.GetRelativePath(root, file).Replace('\\', '/');

    /// <summary>
    /// التعليقاتُ خارجَ النصِّ: هذا المستودعُ يشرحُ نفسَهُ بالعربيةِ، وشرحٌ يذكرُ
    /// «Role = dto.Role» أو «DELETE FROM» ليس شيفرةً، وتركُهُ يجعلُ كلَّ تحريرٍ في شرحٍ
    /// انحرافاً في الحارسِ. الأسطرُ تبقى فيبقى رقمُ السطرِ في رسالةِ الفشلِ دليلاً.
    /// </summary>
    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        var quote = '\0';
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (quote != '\0')
            {
                kept.Append(c);
                if (c == '\\' && next != '\0')
                {
                    kept.Append(next);
                    i += 2;
                    continue;
                }

                if (c == quote) quote = '\0';
                i++;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                kept.Append(c);
                i++;
                continue;
            }

            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }

                i += 2;
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }

        return kept.ToString();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
