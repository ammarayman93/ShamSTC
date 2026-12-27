using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الكتالوجُ المغلقُ لا يُصدَّقُ بالنصِّ وحدَهُ: الاسمُ الذي يُقارَنُ بحالَتِهِ في بابٍ
/// وبلا حالتِهِ في بابٍ آخَرِ يجعلُ «Admin» و«admin» شخصينِ لا موظفاً واحداً. هذه الوقائعُ
/// تقيسُ التطبيعَ نفسَهُ — رسمٌ واحدٌ لكلِّ اختلافِ حروفٍ ومسافةٍ ومحرفِ تنسيقٍ لا يُرى —
/// وتقيسُ الحدَّ الذي لا يجوزُ تجاوزه: مجهولٌ يبقى مجهولاً، فراغٌ وحدهُ يقعُ على الافتراض،
/// ودورُ بوابةِ العميلِ لا يُسمَّى موظفاً.
///
/// هذا الملفُ يقيسُ العقدَ نفسَهُ بلا قاعدةٍ ولا مستخدمٍ ولا جلسةٍ: رسمُ الدورِ متى استوى
/// ومتى رُفِض. وربطُهُ بمساراتِ الكتابةِ مقيسٌ في «StaffRoleWriteGuardTests» نصّاً وفي
/// «StaffRoleWriteDbTests» سطراً في العمودِ — فمن كُسِرَ هنا انكسرَ هناك قبلَ أن يمسَّ
/// بطاقةَ أحدٍ.
/// </summary>
public sealed class StaffRolesTests
{
    private static readonly string[] Approved =
    {
        StaffRoles.Admin, StaffRoles.Accountant, StaffRoles.Employee,
        StaffRoles.Support, StaffRoles.Technician, StaffRoles.SalesPerson
    };

    /// <summary>
    /// اختلافاتٌ لا تعني شيئاً غيرَ الإهمالِ في الكتابة: حروفٌ، ومسافةٌ طرفيةٌ بمختلف
    /// أشكالِها، ومحارفُ تنسيقٍ تدخلُ مع النصِّ المنسوخِ من ملفٍ أو صفحة.
    /// </summary>
    public static IEnumerable<object[]> Variants()
    {
        yield return new object[] { "admin", StaffRoles.Admin };
        yield return new object[] { "ADMIN", StaffRoles.Admin };
        yield return new object[] { "aDmIn", StaffRoles.Admin };
        yield return new object[] { "  Admin  ", StaffRoles.Admin };
        yield return new object[] { "Admin\t", StaffRoles.Admin };
        yield return new object[] { "\u00A0accountant\u00A0", StaffRoles.Accountant };
        yield return new object[] { "ACCOUNTANT", StaffRoles.Accountant };
        yield return new object[] { "employee", StaffRoles.Employee };
        yield return new object[] { "EMPLOYEE ", StaffRoles.Employee };
        yield return new object[] { "support", StaffRoles.Support };
        // «i» الصغيرةُ هي حجرُ العثرةِ في الثقافاتِ اللاتينيةِ، والتسويةُ المرتيبيةُ لا
        // تسألُ اللغةَ عن كبيرةِ الياءِ المنقوطةِ أصلاً.
        yield return new object[] { "technician", StaffRoles.Technician };
        yield return new object[] { "TECHNICIAN", StaffRoles.Technician };
        yield return new object[] { "salesperson", StaffRoles.SalesPerson };
        yield return new object[] { " SALESPERSON ", StaffRoles.SalesPerson };
        yield return new object[] { "Admin\u200B", StaffRoles.Admin };
        yield return new object[] { "\uFEFFSupport", StaffRoles.Support };
        yield return new object[] { "Technician\u200C", StaffRoles.Technician };
        yield return new object[] { "Employee\u200D", StaffRoles.Employee };
        yield return new object[] { "Admin\u200B ", StaffRoles.Admin };
    }

    /// <summary>
    /// قيمٌ لا وجودَ لها في الكتالوجِ: قريبةُ الشبهِ أو زائدةٌ أو عربيةٌ أو مسافةٌ داخلية.
    /// لا شيءَ منها يُطويهِ التطبيعُ على دورٍ مألوف — التقريبُ هُنا هو منحُ حقٍّ بسببِ
    /// تشابهِ الحروف، وهو أخطرُ من الرفضِ القاسي.
    /// </summary>
    public static IEnumerable<object[]> Unapproved()
    {
        yield return new object[] { "SuperAdmin" };
        yield return new object[] { "admin2" };
        yield return new object[] { "Accountants" };
        yield return new object[] { "administrateur" };
        yield return new object[] { "مدير" };
        yield return new object[] { "بواب" };
        yield return new object[] { "New  Role" };
        yield return new object[] { "support@sham" };
        // الدورُ المُستعملٌ في الشقِّ الماليِّ لا في المحورِ الموظفيِّ: «إيرادات» لا تُقرأُ
        // من جدولِ الموظفين، فلو سُمِّيَت موظفاً لصارَ مشترِكٌ له قالبٌ وصلاحيّات.
        yield return new object[] { "Client" };
        yield return new object[] { "client" };
        yield return new object[] { "CLIENT" };
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Normalize_MapsEveryInsignificantVariantToTheApprovedSpelling(string raw, string expected)
    {
        Assert.Equal(expected, StaffRoles.Normalize(raw));
        Assert.True(StaffRoles.IsKnown(raw));

        var ok = StaffRoles.TryCanonical(raw, out var canonical);
        Assert.True(ok);
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [MemberData(nameof(Unapproved))]
    public void Normalize_NeverDemotesAnUnapprovedRole_AndTryCanonicalRefusesIt(string raw)
    {
        Assert.False(StaffRoles.IsKnown(raw));
        Assert.False(StaffRoles.TryCanonical(raw, out var canonical));

        // المجهولُ يعودُ كما كُتِبَ مجرَّداً، لا «Employee»: الخفضُ الصامتُ عقوبةٌ بلا
        // حكم، والبابُ المُغلَقُ أوضحُ من الموظفِ الذي فقدَ حقَّهُ بليل.
        Assert.Equal(raw, canonical);
        Assert.Equal(raw, StaffRoles.Normalize(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\u00A0")]
    [InlineData("\u200B")]
    public void Normalize_FallsToTheDefaultOnlyWhenThereIsNothingToPreserve(string raw)
    {
        Assert.Equal(StaffRoles.Employee, StaffRoles.Normalize(raw));

        // والفراغُ غيرُ معتمدٍ نصّاً: الرفضُ عندَ الكتابةِ حقّ، أمّا القراءةُ فتُرجِعُ
        // الافتراضَ الذي تُرجِعُهُ الشيفرةُ اليومَ عندَ إصدارِ التوكنِ وحسابِ ختمِ الجلسة.
        Assert.False(StaffRoles.TryCanonical(raw, out _));
        Assert.False(StaffRoles.IsKnown(raw));
    }

    [Fact]
    public void Catalog_IsTheSixApprovedRoles_ReadOnly_AndFreeOfDuplicates()
    {
        Assert.Equal(6, StaffRoles.Catalog.Count);
        Assert.Equal(Approved, StaffRoles.Catalog.ToArray());

        // رسمٌ واحدٌ لكلِّ دور: تكرارٌ بحالةٍ مختلفةٍ يجعلُ «أيُّ دورٍ هذا؟» سؤالاً بلا
        // جوابٍ وحيد، وهو العيبُ نفسُهُ الذي يُصلَح.
        Assert.Equal(StaffRoles.Catalog.Count,
            StaffRoles.Catalog.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        Assert.Throws<NotSupportedException>(() =>
        {
            ((IList<string>)StaffRoles.Catalog)[0] = "Owner";
        });

        foreach (var role in StaffRoles.Catalog)
        {
            Assert.True(StaffRoles.IsKnown(role));
            Assert.Equal(role, StaffRoles.Normalize(role));
            Assert.Equal(role, StaffRoles.Normalize(StaffRoles.Normalize(role)));
        }
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("en-US")]
    [InlineData("az-Latn-AZ")]
    public void Verdicts_DoNotChangeWithTheMachineLanguage(string culture)
    {
        var saved = CultureInfo.CurrentCulture;
        var savedUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

            // كبيرةُ الياءِ المنقوطةُ الصغيرةِ هي الشهيرةُ في tr وaz؛ والعربيةُ تضيفُ
            // تطبيعاً حرفيّاً للنصِّ اللاتينيِّ تحتَ ثقافةٍ غيرِ لاتينية.
            foreach (var (raw, expected) in new[]
                     {
                         ("technician", StaffRoles.Technician),
                         ("TECHNICIAN", StaffRoles.Technician),
                         // الياءُ المفردةُ بلا دورٍ يقابلُها: تُحفَظُ كما كُتِبَت، ولا
                         // تنقلبُ «İ» تحتَ التركيةِ ولا «I» تحتَ الأذربيجانية.
                         ("i", "i"),
                         ("admin", StaffRoles.Admin),
                     })
            {
                Assert.Equal(expected, StaffRoles.Normalize(raw));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
            CultureInfo.CurrentUICulture = savedUi;
        }
    }

    /// <summary>
    /// قالبٌ في الزرعِ بدورٍ لا يعرفُهُ الكتالوجُ = صلاحياتٌ تُزرعُ لاسمٍ لا يُخبَّرُ بهِ
    /// أحدٌ ولا يُختارُ من شاشة؛ والعقدُ بينَ الاثنينِ يُثبَتُ بقراءةِ المصدرِ لأنَّ
    /// «DesiredRoleGrants» خاصٌّ لا يُسألُ من خارجِ الزرع.
    /// </summary>
    [Fact]
    public void SeededRoleTemplates_AreAllKnownToTheCatalog()
    {
        var seed = Read("PermissionSeed.cs");
        var from = seed.IndexOf("DesiredRoleGrants", StringComparison.Ordinal);
        var until = seed.IndexOf("SyncRolePermissions", from, StringComparison.Ordinal);
        Assert.True(from >= 0 && until > from, "لم تُقرأْ جسدُ قوالبِ الأدوارِ من الزرعِ");

        var templates = Regex.Matches(seed[from..until], "\\[\"([^\"]+)\"\\]\\s*=\\s*new\\[\\]")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.True(templates.Count >= 5,
            $"الماسحُ قرأَ {templates.Count} قالباً فقط — القوالبُ الخمسةُ معروفةٌ في الزرعِ");

        var unknown = templates.Where(t => !StaffRoles.IsKnown(t)).ToList();
        Assert.True(unknown.Count == 0,
            "قوالبُ صلاحياتٍ لأدوارٍ خارجَ الكتالوجِ:" + Environment.NewLine + string.Join(", ", unknown));

        // والاسمُ المخزَّنُ في الزرعِ هو الرسمُ المعتمدُ نفسُهُ، لا مرادفٌ بحروفٍ أخرى:
        // التطبيعُ يُطابِقُ القالبَ في SQL، فالانحرافُ هنا صمتٌ لا فشل.
        foreach (var template in templates)
            Assert.Equal(template, StaffRoles.Normalize(template));
    }

    /// <summary>
    /// الإدارةُ لا قالبَ لها عمداً: تجاوزُها كلَّ صلاحيةٍ يُشتَقُّ من جدولِ الصلاحياتِ كلِّهِ
    /// لا من قائمةِ منحٍ تُحدَّثُ عندَ إضافةِ رمز. لو أُدخِلَ «Admin» في القوالبِ انقلبتَ
    /// القاعدةُ إلى قائمةٍ تُنسى، وصارَ رمزٌ جديدٌ لا يراهُ المدير.
    /// </summary>
    [Fact]
    public void Admin_HasNoSeededTemplate_OnPurpose()
    {
        var seed = Read("PermissionSeed.cs");
        var from = seed.IndexOf("DesiredRoleGrants", StringComparison.Ordinal);
        var until = seed.IndexOf("SyncRolePermissions", from, StringComparison.Ordinal);
        var templates = Regex.Matches(seed[from..until], "\\[\"([^\"]+)\"\\]\\s*=\\s*new\\[\\]")
            .Select(m => m.Groups[1].Value)
            .ToList();

        Assert.DoesNotContain(templates, t => string.Equals(t, StaffRoles.Admin, StringComparison.OrdinalIgnoreCase));
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
