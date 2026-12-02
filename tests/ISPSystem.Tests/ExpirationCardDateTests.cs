using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// « ويفصلُهُ إذا انتهى» يُكتبُ في سطرٍ واحدٍ: radcheck Expiration. التاريخُ لا يعيشُ في
/// الاشتراكِ، فالاشتراكُ ينتهي في اللوحةِ والبطاقةُ تبقى كما هي إن لم يُكتَبِ السطرُ أو
/// كُتِبَ بصيغةٍ لا يقرؤُها مُفسِّرُ التوقيتِ في الراديوسِ 3.2 — «يناير» وقتٌ لا يُدرَكُ،
/// فيقبلُ الراديوسُ الحزمةَ كأنَّ الحزامَ ليس هناك واللوحةُ خضراءُ. الصيغُ المقبولةُ
/// قيسَت 2026-12-02 بـ radclient -x على الحاويةِ الحيّةِ، والفحصُ §9 في preflight يقرأُ
/// الكتابةَ نفسَها بـ STR_TO_DATE، فلا ينفصلُ عقدُ السطرِ عن حارسِهِ.
/// </summary>
public sealed class ExpirationCardDateTests
{
    private const string Written = "dd MMM yyyy HH:mm:ss";

    /// <summary>ما يقرؤُهُ مُفسِّرُ التوقيتِ في الراديوسِ (لا ما تكتبُهُ ثقافةُ الجهازِ).</summary>
    private static readonly string[] RadiusAcceptedFormats =
    {
        Written,
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd",
    };

    [Fact]
    public void FormatExpiration_WritesADateTheRadiusParserReads()
    {
        var exp = RadiusService.FormatExpiration(new DateTime(2030, 1, 5, 12, 0, 0));

        Assert.Equal("05 Jan 2030 12:00:00", exp);
        Assert.True(DateTime.TryParseExact(exp, RadiusAcceptedFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed));
        Assert.Equal(new DateTime(2030, 1, 5, 12, 0, 0), parsed);
    }

    [Fact]
    public void FormatExpiration_KeepsEnglishMonthOnAnArabicMachine()
    {
        var original = Thread.CurrentThread.CurrentCulture;
        var originalUi = Thread.CurrentThread.CurrentUICulture;
        try
        {
            var arabic = new CultureInfo("ar-SA");
            Thread.CurrentThread.CurrentCulture = arabic;
            Thread.CurrentThread.CurrentUICulture = arabic;

            var exp = RadiusService.FormatExpiration(new DateTime(2030, 1, 5, 12, 0, 0));

            // سقَطَ InvariantCulture يوماً فصارَ الشهرُ عربياً: لا استثناءَ ولا سطرَ خطأٍ،
            // فقط بطاقةٌ لا يردُّها تاريخُها. الحارسُ يمسكُ الصيغةَ بحروفٍ لاتينيةٍ.
            Assert.Matches(new Regex(@"^\d{2} [A-Za-z]{3} \d{4} \d{2}:\d{2}:\d{2}$"), exp);
            Assert.True(DateTime.TryParseExact(exp, RadiusAcceptedFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = original;
            Thread.CurrentThread.CurrentUICulture = originalUi;
        }
    }

    [Fact]
    public void FormatExpiration_IsTheOnlyFormatThePreflightGuardParses()
    {
        // §9 يقارنُ STR_TO_DATE(value,'%d %M %Y %H:%i:%s') بـ NOW()؛ صيغةٌ غيرُ هذه تُفلِتُ
        // من المقارنةِ فلا يُرى الحزامُ الميّتُ ولا الحيُّ.
        var exp = RadiusService.FormatExpiration(new DateTime(2025, 6, 14, 8, 30, 0));

        Assert.Equal("14 Jun 2025 08:30:00", exp);
        Assert.Equal("01 Jan 2025 00:00:00", RadiusService.FormatExpiration(new DateTime(2025, 1, 1)));
    }
}
