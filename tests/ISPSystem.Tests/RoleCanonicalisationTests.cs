using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// اسمُ الدورِ الواحدُ يمرُّ بخمسِ نقاطٍ بقواعدَ ثلاثٍ: سمةُ الترخيصِ «[Authorize(Roles=…)]»
/// و«IsInRole» يقارنانِ الحرفَ حرفاً، و«IsAdminRole» و«IsSupervisorRole» يتسامحانِ في
/// الحروفِ، وختمُ الجلسةِ بصمةٌ على ما في العمودِ حرفاً بحرفاً. فرقُ حرفٍ واحدٍ كانَ
/// يصنعُ موظفاً يملكُ كلَّ صلاحياتِ الكتالوجِ ولا يفتحُ باباً واحداً من أبوابِ الدور.
///
/// هذه الوقائعُ تقيسُ الاتفاقَ بعدَ الوصلِ لا التطبيعَ نفسَهُ (ذلك مقيسٌ في
/// «StaffRolesTests»): الورقةُ الصادرةُ من بطاقةٍ تحملُ رسمَ الكتالوجِ مهما كتبتِ اليدُ،
/// فتُجيبُ النقاطُ الخمسُ بجوابٍ واحدٍ لكلِّ دور. والحدُّ مقيسٌ معَهُ: لا اتساعَ ولا
/// انكماشَ بحرفٍ — رسمٌ معتمدٌ يُنتجُ الختمَ الذي كانَ يُنتجُهُ فلا جلسةَ تُسحَبُ،
/// ويتيمٌ خارجَ الكتالوجِ يبقى بلا بابٍ ولا قالبٍ ولا يُخفضُ إلى «Employee»، وفراغٌ
/// صريحٌ لا يملأهُ أحدٌ ليقرَعَ باباً لم يخترهُ مديرٌ.
///
/// لا قاعدةَ هنا ولا إنتاجَ: البطاقةُ تُبنى في الذاكرةِ، والتوكنُ يُوقَّعُ بمفتاحٍ
/// عشوائيٍّ للاختبارِ وحدَهُ، والتحقيقُ يجري ببارامتراتِ القناةِ نفسِها.
///
/// ومَعَ الورقةِ يُقاسُ السؤالُ الخامُ (القسمُ ٦): تسعةٌ من ثلاثةَ عشرَ موضعاً تقرأُ العمودَ كما كُتِبَ
/// ولا تقرأُ التوكنَ، فمن وسِخَ رسمُهُ صارَ مديرًا عندَ البابِ لا مديرًا عندَ حارسِ البطاقةِ.
/// التسويةُ عندَ التعريفِ وحدَهُ، فلا قاعدةَ مقارنةٍ ثانيةً في الشيفرةِ.
/// </summary>
public sealed class RoleCanonicalisationTests
{
    private readonly IConfiguration _config;
    private readonly string _key;

    public RoleCanonicalisationTests()
    {
        _key = Convert.ToBase64String(Guid.NewGuid().ToByteArray()
            .Concat(Guid.NewGuid().ToByteArray()).ToArray());
        _config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = _key,
                ["Jwt:Issuer"] = JwtService.DefaultIssuer,
                ["Jwt:Audience"] = JwtService.DefaultAudience,
                ["Jwt:SessionHours"] = "5"
            })
            .Build();
    }

    /// <summary>
    /// كلُّ رسمٍ لا معنى لهُ إلا الإهمالُ في الكتابةِ، على الأدوارِ الستةِ كلِّها: حروفٌ،
    /// ومسافةٌ طرفيةٌ، ومحرفُ تنسيقٍ لا يُرى يدخلُ مع النصِّ المنسوخِ من ملفٍ أو صفحةٍ.
    /// </summary>
    public static IEnumerable<object[]> Spellings()
    {
        foreach (var canonical in StaffRoles.Catalog)
        {
            yield return new object[] { canonical, canonical };
            yield return new object[] { canonical.ToLowerInvariant(), canonical };
            yield return new object[] { "  " + canonical.ToUpperInvariant() + "\t", canonical };
            yield return new object[] { canonical + "\u200B", canonical };
        }
    }

    // ==================================================== ١) النقاطُ الخمسُ بجوابٍ واحدٍ

    /// <summary>
    /// الواقعةُ الأمُّ: البطاقةُ نفسها بكلِّ رسمٍ تُصدِرُ الورقةَ نفسها، فتتفقَ المرشّحُ
    /// والأبوابُ والنطاقُ والختمُ على الدورِ المعتمدِ وحدَهُ.
    /// </summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void FivePoints_AnswerAsOne_ForEverySpellingOfEveryRole(string raw, string canonical)
    {
        var card = Card(raw);
        var paper = Issue(card);

        var role = paper.FindFirstValue(ClaimTypes.Role);

        // ١) الورقةُ نفسُها: لا حرفَ من اليدِ يبقى فيها.
        Assert.Equal(canonical, role);
        Assert.Single(paper.FindAll(ClaimTypes.Role));

        // ٢) سمةُ الترخيصِ و«IsInRole»: المقارنةُ حسّاسةٌ بالحالِ، والرسمُ المعتمدُ فيها هو
        // اسمُ الدورِ وحدَهُ، فلا بابَ لدورٍ آخرَ يقرَأُ الورقةَ.
        Assert.True(paper.IsInRole(canonical),
            $"بابُ «{canonical}» مُغلَقٌ على رسمٍ كُتِبَ «{raw}»");
        foreach (var other in StaffRoles.Catalog.Where(o => !string.Equals(o, canonical, StringComparison.Ordinal)))
            Assert.False(paper.IsInRole(other), $"رسمٌ «{raw}» فتحَ بابَ «{other}»");

        // ٣) نطاقُ المركزِ يقرَأُ الدورَ من الورقةِ، فاسمُ النطاقِ هو الرسمُ المعتمدُ.
        Assert.Equal(canonical, BranchScopeService.RoleOf(paper));

        // ٤) المرشّحُ وحارسُ العهدةِ: تسامحُ الحروفِ لديهما لا يُبدِّلُ الجوابَ، واليقينُ
        // أنَّ الورقةَ وصلتْ معتمدةً فلا فرقَ بقيَ يُختبَر.
        Assert.Equal(canonical == StaffRoles.Admin, PermissionService.IsAdminRole(role));
        Assert.Equal(canonical == StaffRoles.Admin || canonical == StaffRoles.Accountant,
            BranchScopeService.IsSupervisorRole(role));

        // ٥) الختمُ على الرسمِ المعتمدِ، فبطاقةٌ لم يتغيَّرْ منها سوى حرفٍ لا تُبدِّلُ بصمتَها.
        Assert.Equal(JwtService.SessionStamp(Card(canonical)), JwtService.SessionStamp(card));
    }

    // ==================================================== ٢) لا جلسةَ تُسحَبُ بحرفٍ

    /// <summary>
    /// الصفُّ المخزَّنُ برسمِ الكتالوجِ — وهو ما يُنتجُهُ الطورُ الثاني من كلِّ كتابةٍ —
    /// يُصدِرُ اليومَ الختمَ نفسَهُ الذي كانَ يُصدِرُهُ قبلَ الوصلِ حرفاً بحرفٍ، فقياسُ
    /// «صفرُ إعادةِ دخولَ متوقّعةٍ» ليسَ ادّعاءً: لا توكنَ حيّاً يرفضُهُ الحارسُ لأنَّ
    /// الشيفرةَ صارتْ تسمّي الكتالوجَ.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Admin")]
    [InlineData("Accountant")]
    [InlineData("Employee")]
    [InlineData("Support")]
    [InlineData("Technician")]
    [InlineData("SalesPerson")]
    public void Stamp_IsTheSameBytesAsBeforeTheWiring(string role)
    {
        var card = Card(role);
        Assert.Equal(LegacyStamp(card), JwtService.SessionStamp(card));
    }

    /// <summary>
    /// والعكسُ مقيسٌ أيضًا: مَن خُزِّنَ بحروفٍ كبيرةٍ أو بمحرفٍ لا يُرى تتبدَّلُ بصمتُهُ،
    /// فتُرفَضُ ورقتهُ القديمةُ ويدخلُ من جديدٍ. هذا هو العددُ الذي يطلبُهُ الاستطلاعُ
    /// قبلَ أيِّ نافذةٍ، لا عددٌ مُتخيَّلٌ: لا شيءَ هنا يُسحَبُ من جلسةٍ معتمدةِ الرسمِ.
    /// </summary>
    [Theory]
    [InlineData("ADMIN")]
    [InlineData("ACCOUNTANT")]
    [InlineData("employee\u200D")]
    [InlineData("Admin\u200B")]
    [InlineData("\u200B")]
    public void OffCatalogueSpelling_DoesMoveTheStamp_ThatIsTheCensusPopulation(string role)
    {
        var card = Card(role);
        Assert.NotEqual(LegacyStamp(card), JwtService.SessionStamp(card));
    }

    // ==================================================== ٣) اليتيمُ لا يُخترعُ لهُ حقٌّ

    /// <summary>
    /// دورٌ خارجَ الكتالوجِ مخزَّنٌ في صفٍّ قديمٍ: يبقى بحرفيَّتِهِ، لا قالبَ لهُ ولا بابَ
    /// من أبوابِ الأدوارِ الستةِ، ولا يُخفضُ إلى «Employee» لأنَّ الخفضَ عقوبةٌ لم يقصدْها
    /// أحدٌ — وهو سلوكُ الورقةِ قبلَ الوصلِ وبعدهُ، فلا انفتاحَ ولا انغلاقَ جانبياً.
    /// </summary>
    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("admin2")]
    [InlineData("Accountants")]
    [InlineData("New  Role")]
    [InlineData("مدير")]
    public void OrphanRole_KeepsItsLetters_OpensNoDoor_AndIsNotDemoted(string raw)
    {
        var paper = Issue(Card(raw));
        var role = paper.FindFirstValue(ClaimTypes.Role);

        Assert.Equal(raw.Trim(), role);
        Assert.NotEqual(StaffRoles.Employee, role);
        Assert.False(StaffRoles.IsKnown(raw));

        foreach (var door in StaffRoles.Catalog)
            Assert.False(paper.IsInRole(door), $"يتيمٌ «{raw}» فتحَ بابَ «{door}»");

        Assert.False(PermissionService.IsAdminRole(role));
        Assert.False(BranchScopeService.IsSupervisorRole(role));
    }

    // ==================================================== ٤) الفراغُ لا يملأُ نفسَهُ

    /// <summary>
    /// فراغٌ صريحٌ في العمودِ يبقى فراغاً في الورقةِ كما كانتْ تُصدِرُهُ الشيفرةُ: ملؤُهُ
    /// بـ«Employee» يفتحُ كلَّ بابٍ يعدُّ هذا الاسمَ في قائمتِهِ لموظفٍ لم يُسندْهُ أحدٌ،
    /// والاتساعُ ثمرةُ تشابهِ الرسمِ لا قرارُ مدير. غيابُ الصفةِ كلِّها — لا فراغُها — هو
    /// ما يقعُ على الافتراضِ القديمِ، فلا تُغلَقَ أبوابٌ كانتْ مفتوحةً.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200B")]
    [InlineData("\u00A0")]
    public void BlankColumn_IssuesNoRole_AndKeepsTheOldStamp(string raw)
    {
        var card = Card(raw);
        var paper = Issue(card);

        Assert.Equal("", paper.FindFirstValue(ClaimTypes.Role));
        Assert.False(paper.IsInRole(StaffRoles.Employee));
        Assert.False(paper.IsInRole(StaffRoles.Admin));
        Assert.False(PermissionService.IsAdminRole(BranchScopeService.RoleOf(paper)));

        // وفراغُ البياضِ لا يُبدِّلُ الختمَ: كانتِ الشيفرةُ ترميهِ على
        // «Employee» في البصمةِ، ويبقى هناك، فلا جلسةَ تُسحَبُ لأنَّ العمودَ خلا.
        if (!raw.Contains('\u200B'))
            Assert.Equal(LegacyStamp(card), JwtService.SessionStamp(card));
    }

    [Fact]
    public void MissingColumn_FallsToTheAssumedRole_AsItDidBefore()
    {
        var paper = Issue(Card(null));

        // الصفةُ الغائبةُ كانتْ تقعُ على «Employee» في الورقةِ، وتقعُ عليهِ في الختمِ:
        // الوصلُ يُبقِي الافتراضَ حيثُ كانَ، ويبدَّلُ الرسمَ فقط.
        Assert.Equal(StaffRoles.Employee, paper.FindFirstValue(ClaimTypes.Role));
        Assert.True(paper.IsInRole(StaffRoles.Employee));
        Assert.Equal(LegacyStamp(Card(null)), JwtService.SessionStamp(Card(null)));
    }

    // ==================================================== ٥) الشقُّ كانَ هناك حرفيًّا

    /// <summary>
    /// الواقعةُ المضادّةُ التي تسمّي العلّةَ لا تحكيها: ورقةٌ تحملُ «ADMIN» — كما كانتْ
    /// تُصدِرُها الشيفرةُ قبلَ الوصلِ من صفٍّ مخزَّنٍ كذلك — يقرُّ لها المتسامحُ بالمديريةِ
    /// كلَّها ويُغلقُ الحسّاسُ أبوابَها. والمعالجةُ عندَ الإصدارِ لا في «IsInRole»: الحرفُ
    /// الواحدُ ملكُ إطارِ الترخيصِ، ومن حاولَ تسامحَهُ ثبَّتَ قانوناً ثانٍ للمقارنةِ.
    /// </summary>
    [Fact]
    public void RawSpelling_OnThePaper_IsTheSplit_TheIssuingPointClosesIt()
    {
        var legacy = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.Name, "rc_legacy"),
            new Claim(ClaimTypes.Role, "ADMIN")
        }, "TestAuth"));

        Assert.True(PermissionService.IsAdminRole(BranchScopeService.RoleOf(legacy)));
        Assert.True(BranchScopeService.IsSupervisorRole(BranchScopeService.RoleOf(legacy)));
        Assert.False(legacy.IsInRole(StaffRoles.Admin));

        var issued = Issue(Card("ADMIN"));
        Assert.True(issued.IsInRole(StaffRoles.Admin));
        Assert.False(issued.IsInRole(StaffRoles.Employee));
        Assert.Equal(StaffRoles.Admin, BranchScopeService.RoleOf(issued));
    }

    /// <summary>
    /// توكنُ بوابةِ العميلِ خارجُ الكتالوجِ عمداً: «Client» ليست دورَ موظفٍ، فالوصلُ لا
    /// يمسُّ صفّتَها ولا يُنزلُ عليها افتراضَ الأدوارِ الموظفيةِ — ولو حملَ صفُّ العميلِ
    /// رسمَ موظفٍ بقيتِ الصفةُ «Client» كما كانتْ قبلَ الوصلِ وبعدهُ.
    /// </summary>
    [Fact]
    public void ClientPaper_StillCarriesClient_AndTheCatalogueDoesNotTouchIt()
    {
        var client = new Client
        {
            Id = 5,
            Username = "rc_portal",
            FullName = "مشتركُ قياسِ الرسمِ",
            Role = " ADMIN "
        };

        var token = new JwtService(_config).GenerateToken(client);
        var paper = new JwtSecurityTokenHandler()
            .ValidateToken(token, JwtService.ValidationParameters(_key,
                JwtService.DefaultIssuer, JwtService.DefaultAudience), out _);

        Assert.Equal("Client", paper.FindFirstValue(ClaimTypes.Role));
        Assert.Equal("client", paper.FindFirstValue("Type"));
        Assert.False(StaffRoles.IsKnown("Client"));
        Assert.False(PermissionService.IsAdminRole("Client"));
        Assert.False(paper.IsInRole(StaffRoles.Employee));
    }

    // ==================================================== ٦) السؤالُ الخامُ يُجَابُ من التعريفِ

    /// <summary>
    /// بقيَ من الشقِّ ما لا تراهُ الورقةُ: تسعةٌ من ثلاثةَ عشرَ موضعاً تسألُ «IsAdminRole» عن العمودِ
    /// الخامِ لا عن ادّعاءِ التوكنِ، فتُجيبُ تسويةٌ تُساوي الأحرفَ ولا تستوي الرسمَ. صفٌّ
    /// كُتِبَ « ADMIN\t» صارَ مديرًا عندَ البابِ (ورقتُهُ تقولُ «Admin») ولا مديرٌ عندَ
    /// الحارسِ الذي يمنعُ غيرَ المديرِ من تحريرِ بطاقةِ مديرٍ — نصفُ سلطةٍ لا نصفُ مديرٍ.
    /// التسويةُ عندَ التعريفِ، فالعمودُ الخامُ والرسمُ المعتمدُ والورقةُ الصادرةُ عنهُ
    /// جوابٌ واحدٌ لصفٍّ واحدٍ، ولا موضعَ يملكُ قاعدةً ثانيةً للمقارنةِ.
    /// </summary>
    [Theory]
    [MemberData(nameof(Spellings))]
    public void AdminQuestion_RawColumnAnswerAsThePaperDoes(string raw, string canonical)
    {
        var isAdmin = canonical == StaffRoles.Admin;

        Assert.Equal(isAdmin, PermissionService.IsAdminRole(raw));
        Assert.Equal(isAdmin, PermissionService.IsAdminRole(canonical));
        Assert.Equal(isAdmin,
            PermissionService.IsAdminRole(BranchScopeService.RoleOf(Issue(Card(raw)))));
    }

    /// <summary>
    /// والحدُّ مقيسٌ معَ السؤالِ الخامِ كما قيسَ معَ الورقةِ: الاستواءُ يعرفُ رسمَ الكتالوجِ
    /// وحدَهُ، فلا اتساعَ بحرفٍ يُشبيهُ المديرَ — رقمٌ زائدٌ، أو حرفٌ ناقصٌ، أو لغةٌ أخرى،
    /// أو فراغٌ بكلِّ أشكالِهِ. وسِمتُ الدورِ في الكتالوجِ لا تُغيِّرُ الجوابَ: المحاسبُ
    /// مشرفٌ في نطاقِ العهدةِ، ولا هو مديرٌ في شيءٍ.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200B")]
    [InlineData("\u00A0")]
    [InlineData("admin2")]
    [InlineData("SuperAdmin")]
    [InlineData("Administrator")]
    [InlineData("ADMN")]
    [InlineData("Client")]
    [InlineData("مدير")]
    [InlineData("Accountant")]
    [InlineData(" ACCOUNTANT\u200B")]
    [InlineData("Employee")]
    public void AdminQuestion_RefusesWhatTheCatalogueDoesNotNameAsAdmin(string role)
    {
        Assert.False(PermissionService.IsAdminRole(role));

        // والتسويةُ عندَ التعريفِ لا تتّسعُ بما تُرجِعُهُ: رسمٌ معتمدٌ يُقرَأُ باسمِهِ
        // فيتّضحُ أنهُ ليسَ المديرَ، وجهٌ مجهولٌ بحرفيَّتِهِ فلا يُخفضُ إلى «Employee»
        // ليقرَعَ باباً ولا يُرفعُ إلى «Admin» ليقرَأَ كلَّ شيءٍ.
        Assert.False(PermissionService.IsAdminRole(StaffRoles.Signed(role)));
        Assert.False(PermissionService.IsAdminRole(StaffRoles.Normalize(role ?? "")));
    }

    /// <summary>
    /// المشرفُ في «IsSupervisorRole» لم يُلمَسْ في هذا الطورِ، والسببُ مقيسٌ لا مفترضٍ:
    /// نطاقُ المركزِ يقرَأُ الدورَ من الورقةِ (النقطةُ الخامسةُ) فيصلُهُ الرسمُ المعتمدُ
    /// في كلِّ مسارِ طلبٍ، ولا يصلُهُ عمودٌ خامٌ من شيفرةِ الإنتاجِ. الفرقُ الظاهرُ هنا
    /// بينَ الخامِ والمسوّى هو ما يُغلقُهُ الورقةُ لا التعريفُ، وبقِيَتُهُ في الصفوفِ
    /// الوسِخةِ يُعرَفُ عددُها من الاستطلاعِ لا من هنا.
    /// </summary>
    [Theory]
    [InlineData("ADMIN", true, true)]
    [InlineData("ACCOUNTANT", true, true)]
    [InlineData(" ADMIN\t", false, true)]
    [InlineData("admin\u200B", false, true)]
    [InlineData("Employee", false, false)]
    [InlineData("SuperAdmin", false, false)]
    public void SupervisorQuestion_RawIsNotThePaper_ThePaperIsWhatReachesIt(
        string role, bool rawSays, bool paperSays)
    {
        Assert.Equal(rawSays, BranchScopeService.IsSupervisorRole(role));
        Assert.Equal(paperSays, BranchScopeService.IsSupervisorRole(StaffRoles.Signed(role)));
    }

    // ==================================================== أدواتُ القياسِ

    private static User Card(string role) => new()
    {
        Id = 71,
        Username = "rc_probe",
        FullName = "موظفُ قياسِ الرسمِ",
        Password = "placeholder-not-a-real-hash",
        Role = role,
        Status = "Active",
        BranchId = 3,
        BranchScope = "Assigned"
    };

    /// <summary>
    /// الورقةُ كما تخرجُ من قناةِ التحقّقِ: توقيعٌ بمفتاحِ الاختبارِ، ثم تحقّقٌ
    /// ببارامتراتِ «JwtService» نفسِها، فتُقرَأَ الادّعاءاتُ بالحروفِ الطويلةِ كما يقرؤُها
    /// الإطارُ في الطلبِ الجاريِ.
    /// </summary>
    private ClaimsPrincipal Issue(User card)
    {
        var token = new JwtService(_config).GenerateToken(card);
        var parameters = JwtService.ValidationParameters(_key, JwtService.DefaultIssuer,
            JwtService.DefaultAudience);
        var paper = new JwtSecurityTokenHandler()
            .ValidateToken(token, parameters, out SecurityToken _);

        Assert.True(paper.Identity?.IsAuthenticated, "لم تُقبلِ الورقةُ في قناةِ التحقّقِ");
        return paper;
    }

    /// <summary>
    /// الختمُ كما كانَ يُحسَبُ قبلَ أن يسمّيَ «JwtService» الكتالوجَ: قواعدُ النصِّ نفسُها
    /// محفوظةٌ هنا للقياسِ لا للاستعمالِ، لأنَّ الشهادةَ المطلوبةَ هي بقاءُ البصمةِ على
    /// ما كانتْ عليهِ للصفوفِ المعتمدةِ الرسمِ، لا تشبيهُها بشيءٍ.
    /// </summary>
    private static string LegacyStamp(User card)
    {
        string Bare(string value) => (value ?? "").Trim();

        var joined = string.Join('\n',
            Bare(card.Username),
            Bare(card.Role).Length == 0 ? StaffRoles.Employee : Bare(card.Role),
            Bare(card.Status),
            card.BranchId?.ToString() ?? "-",
            Bare(card.BranchScope));

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..12];
    }
}
