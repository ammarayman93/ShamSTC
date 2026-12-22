using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// التوثيقُ الخطويُّ (البند 4.5) يُبرهَنُ عليهِ بحسابِ الرموزِ لا برأيٍ في التصميم:
/// RFC 6238 تُصدرُ ستةَ رموزٍ معلومةٍ لمفتاحٍ معلومٍ عندَ ستِّ لحظاتٍ معلومة، وأيُّ انحرافٍ
/// في عددِ الخاناتِ أو في قسمةِ الوقتِ أو في ترتيبِ HMAC يبدّلُ الرمزَ كلَّه. من هنا تُقاسُ
/// الطبقةُ الأولى: إن طابَقَتِ المتجهاتُ فاللوحةُ وتطبيقُ الجوالِ يتفقانِ على الرمزِ نفسِه،
/// ولا يبقى خلافٌ إلّا في سياسةِ الاستعمالِ — وهي في ملفِ الاختبارِ الذي يلمسُ القاعدة.
///
/// الطبقةُ الأولى كلُّها بلا قاعدةٍ ولا متغيّراتِ بيئة، لأنَّ رمزاً لا يُحسَبُ صحيحاً لا
/// يُنقِذُهُ جدولٌ جيّد، ولأنَّ هذه الحساباتِ يجبُ أن تجري في كلِّ بوابةٍ حتى لو لم تكن
/// فيها قاعدةٌ قط.
/// </summary>
public class TotpVectorTests
{
    // مفتاحُ RFC 6238 في الملحقِ بـ عشرونَ بايتٍ من ASCII هي «12345678901234567890»،
    // والسلسلةُ أدناه هي نفسُ Bytes بصيغةِ Base32 التي يولّدُها رابطُ otpauth://.
    private const string RfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static readonly string[] ForbiddenInLog =
    {
        "{secret}", "{code}", "{rawCode}", "secret +", "+ secret", "code +", "+ code",
        "{dto.Code}", "{plain}"
    };

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void ThePublishedVectors_OfRfc6238_GenerateThePublishedCodes(long unixSeconds, string expected)
    {
        // اللحظاتُ من الجدولِ المنشورِ حرفيّاً، والقيمةُ المتوقَّعةُ هي آخرُ ستِّ خاناتٍ من
        // الرمزِ الثمانيةِ في الملحقِ بـ لعمودِ SHA1 — وهو ما يعرضُهُ تطبيقُ الجوالِ فعلاً.
        //
        // الصفوفُ الستّةُ كلُّها مطابقةٌ للنصِّ المنشورِ بلا استثناءٍ، وأُعيدَ قياسُها
        // 2026-12-22 بمولِّدٍ مستقلٍّ (HMAC-SHA1 من مكتبةٍ أخرى) على مفتاحِ الملحقِ
        // نفسِه، فأخرجَ 94287082 و07081804 و14050471 و89005924 و69279037 و65353130.
        // ما يُبرهَنُ عليهِ هنا إذنْ ليس رأياً في الحسابِ بل نصٌّ منشورٌ: انحرافٌ في
        // عددِ الخاناتِ أو في قسمةِ الوقتِ أو في ترتيبِ HMAC يبدّلُ الأرقامَ الستّةَ.
        Assert.Equal(expected, TotpService.Code(RfcSecret, TotpService.StepOf(unixSeconds)));
    }

    [Fact]
    public void TheStepClock_IsUnixSecondsDividedByThirty_NotLocalWallTime()
    {
        // قسمةُ اللحظةِ على مدىِ الخطوة: على سيرفرٍ ساعتُهُ +03 كانَ «DateTime.Now ticks»
        // يُزيحُ العدّادَ مئتينٍ وأربعينَ خطوةً، فلا يوافقُ رمزٌ رمزَ الجوالِ أبداً.
        Assert.Equal(1L, TotpService.StepOf(59));
        Assert.Equal(37037036L, TotpService.StepOf(1111111109));
        Assert.Equal(TotpService.StepOf(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            TotpService.CurrentStep());
        Assert.Equal(0L, TotpService.StepOf(-95));
    }

    [Fact]
    public void Base32_RoundTripsTheRfcKeyToItsExactAsciiBytes()
    {
        Assert.Equal("12345678901234567890",
            Encoding.ASCII.GetString(TotpService.DecodeBase32(RfcSecret)));

        var secret = TotpService.NewSecret();
        Assert.Equal(TotpService.SecretBytes, TotpService.DecodeBase32(secret).Length);
        Assert.Equal(secret, TotpService.EncodeBase32(TotpService.DecodeBase32(secret)));
    }

    [Fact]
    public void Base32_ToleratesWhatPhonesPrint_AndRefusesWhatTheyNeverDo()
    {
        // الجوالُ يكتبُ المسافاتِ وحشوَ «=» ويبدّلُ حالةَ الحروف: هذه لا تغيّرُ المفتاحَ.
        Assert.Equal(RfcSecret,
            TotpService.EncodeBase32(TotpService.DecodeBase32("gezd gnbv gy3t qoJq gezd gnbv gy3t qoJq=")));

        // أمّا حرفٌ خارجُ الأبجديةِ (1 و 8 و 9 ليستْ في Base32) فلا يُصحَّحُ بصمتٍ: من أسقطَ
        // حرفاً من مفتاحٍ يدويٍّ يجبُ أن يُخبَرَ، لا أن يُفتَحَ لهُ بابٌ على مفتاحٍ آخر.
        Assert.Throws<FormatException>(() => TotpService.DecodeBase32("GEZDGNBVGY3TQOJQ1"));
        Assert.Throws<FormatException>(() => TotpService.DecodeBase32(""));
        Assert.False(TotpService.IsValidSecret("GEZD"));
        Assert.False(TotpService.IsValidSecret(null));
        Assert.True(TotpService.IsValidSecret(RfcSecret));
    }

    [Fact]
    public void TheCode_MustBeExactlySixDigits_HoweverItIsTyped()
    {
        Assert.True(TotpService.TryNormalizeCode("123 456", out var spaced));
        Assert.Equal("123456", spaced);
        Assert.True(TotpService.TryNormalizeCode("005924", out var padded));
        Assert.Equal("005924", padded);

        // الأصفارُ leadingُ ليستْ زخرفاً: رمزُ «5924» غيرُ رمزِ «005924»، ومن يقطعُها يبدّلُ
        // الرمزَ المقبولَ إلى رمزٍ آخرَ لم يكتبْهُ أحد.
        Assert.False(TotpService.TryNormalizeCode("5924", out _));
        Assert.False(TotpService.TryNormalizeCode("1234567", out _));
        Assert.False(TotpService.TryNormalizeCode("12ab45", out _));
        Assert.False(TotpService.TryNormalizeCode(null, out var nothing));
        Assert.Null(nothing);
    }

    [Fact]
    public void Matching_AcceptsTheNeighbourWindow_AndReportsWhichStepMet()
    {
        const long step = 37_037_036L;
        var now = step + 1;

        // انحرافُ ساعةٍ قدرُ دقيقةٍ خطأٌ بشريٌّ معتاد، فيُقبَلُ الرمزُ السابقُ واللاحقُ...
        Assert.True(TotpService.TryMatch(RfcSecret, TotpService.Code(RfcSecret, step), now, out var older));
        Assert.Equal(step, older);
        Assert.True(TotpService.TryMatch(RfcSecret, TotpService.Code(RfcSecret, step + 2), now, out var newer));
        Assert.Equal(step + 2, newer);

        // ... أمّا خطوتانِ خارجَ النافذةِ فبابٌ يُفتَحُ بالأمس، فلا يُقبَل.
        Assert.False(TotpService.TryMatch(RfcSecret, TotpService.Code(RfcSecret, step - 2), now, out _));
        Assert.False(TotpService.TryMatch(RfcSecret, TotpService.Code(RfcSecret, step + 3), now, out _));

        // الخطوةُ المُعلَنةُ هي أقدمُ ما طابَقَ لا أحدثُه: استهلاكُ الرمزِ يُسجَّلُ بها، ومن كتبَ
        // ما يراهُ على الشاشةِ قبلَ ثانيةٍ من تبدّلِهِ يستحقُّ أن يُسجَّلَ على رمزِهِ هو.
        Assert.True(TotpService.TryMatch(RfcSecret, TotpService.Code(RfcSecret, step), step + 1, out var oldest));
        Assert.Equal(step, oldest);
    }

    [Fact]
    public void Matching_SaysNo_ToAnotherAccountAndToGarbage()
    {
        var step = TotpService.CurrentStep();
        var mine = TotpService.Code(RfcSecret, step);

        // السرُّ المغايرُ لا يُلغي اللبس: «000000» رمزٌ صحيحٌ لحسابٍ آخرَ إن تساهلنا هنا.
        Assert.False(TotpService.TryMatch(TotpService.NewSecret(), mine, step, out _));
        Assert.False(TotpService.TryMatch(RfcSecret, mine == "000000" ? "000001" : "000000", step, out _));
        Assert.False(TotpService.TryMatch(null, mine, step, out _));
    }

    [Fact]
    public void TheProvisioningUri_CarriesWhatAnAuthenticatorAppNeeds()
    {
        var uri = TotpService.ProvisioningUri("ShamSTC", "ammar.radi", RfcSecret);

        OrdinalText.Has("otpauth://totp/ShamSTC%3Aammar.radi", uri);
        OrdinalText.Has($"secret={RfcSecret}", uri);
        OrdinalText.Has("issuer=ShamSTC", uri);
        OrdinalText.Has("algorithm=SHA1", uri);
        OrdinalText.Has("digits=6", uri);
        OrdinalText.Has("period=30", uri);
    }

    [Fact]
    public void RecoveryCodes_AreTenUnambiguousGlyphs_InTwoBlocks()
    {
        const string alphabet = TwoFactorService.RecoveryAlphabet;
        var seen = new HashSet<char>();

        for (var i = 0; i < 400; i++)
        {
            var code = TwoFactorService.NewRecoveryCode();
            Assert.Equal(11, code.Length);
            Assert.Equal('-', code[5]);
            foreach (var c in code)
            {
                if (c == '-') continue;
                Assert.True(alphabet.IndexOf(c) >= 0, $"حرفٌ خارجَ أبجديةِ الاسترجاع: {c} في {code}");
                seen.Add(c);
            }
        }

        // الحروفُ المقلقةُ (I و L و O) والأرقامُ المقلقةُ (0 و 1) مستبعدةٌ كلُّها: رمزٌ يُقرأُ
        // على الهاتفِ أو من دفترٍ لا يجوزُ أن يختلفَ فيهِ «0» عن «O» في بابٍ أخير.
        Assert.Equal(alphabet.Length, seen.Count);
        foreach (var ambiguous in new[] { 'I', 'L', 'O', '0', '1' })
            Assert.DoesNotContain(alphabet, s => s == ambiguous);
    }

    [Fact]
    public void RecoveryCodeNormalization_StripsSpacing_NotJudgement()
    {
        Assert.Equal("ABCD-EFGHJK".Replace("-", ""), TwoFactorService.NormalizeRecoveryCode("abcd efg hjk"));
        Assert.Equal("Q2R3S4T5U6", TwoFactorService.NormalizeRecoveryCode(" Q2R3-S4T5U6 "));

        // لا تصحيحَ لحرفٍ مُلتبَس: بابٌ يقبلُ «0» بدلَ «O» يقبلُ تخمينَ المصحَّح.
        Assert.Null(TwoFactorService.NormalizeRecoveryCode("ABCD-EFGHJ"));
        Assert.Null(TwoFactorService.NormalizeRecoveryCode("ABCD-EFGHJKL"));
        Assert.Null(TwoFactorService.NormalizeRecoveryCode("ABCD-EFGH-1"));
        Assert.Null(TwoFactorService.NormalizeRecoveryCode(null));
    }

    // حواجزُ العقدِ على الشيفرةِ نفسِها: ثلاثةُ أمورٍ في هذا البندِ لا تُختبَرُ بسلوكٍ
    // واحد، بل بغيابِ سطرٍ — توكنٌ قبلَ الرمز، وسرٌّ في سجلٍّ، وهويّةٌ تُقرأُ من الجسم.

    [Fact]
    public void TheChallengePath_MintsNoTokenAndNoCookie_BeforeTheCode()
    {
        var source = RepoText("Controllers", "AuthController.cs");
        var body = MethodBody(source, "private async Task<IActionResult> RequireSecondFactorAsync");

        OrdinalText.Has("twoFactorRequired = true", source, "منفذُ الدخولِ لا يُعلِنُ أنَّ البابَ الثاني مطلوب");
        OrdinalText.Lacks("_jwt.GenerateToken", body, "ورقةُ طلبِ الرمزِ تصنعُ جلسة");
        OrdinalText.Lacks("Response.Cookies.Append", body, "ورقةُ طلبِ الرمزِ تزرعُ ملفَّ تعريف");
        OrdinalText.Lacks("LastLogin =", body, "الدخولُ يُعَدُّ مكتملاً قبلَ الرمز");
    }

    [Fact]
    public void TheSecondDoor_IsReadPerAccount_NotFromAConfigSwitch()
    {
        var source = RepoText("Controllers", "AuthController.cs");

        // لوحةٌ بسبعةِ موظفينَ لا تُقامَرُ بإقفالِ نفسِها: المفتاحُ العامُّ هنا يعني أنَّ
        // كلمةَ سرٍّ واحدةٍ صحيحةً تُجرَّدُ من قيمتِها عندَ أولِ عطلٍ في حلقةِ المفاتيح.
        OrdinalText.Has("await _twoFactor.IsEnabledAsync(user.Id)", source,
            "البابُ الثاني ليسَ اختياراً لكلِّ حسابٍ وحدَه");
    }

    [Fact]
    public void TheTwoFactorPayloads_CarryNoIdentityOfTheirOwn()
    {
        var dtos = RepoText("DTOs", "TwoFactorDtos.cs");

        // لو حملَ الطلبُ «UserId» لصارَ منفذُ التفعيلِ يقبلُ أيَّ رقمٍ، وتثبيتُ بابٍ ثانٍ
        // على حسابِ غيرِهِ يصبحُ طلبَ HTTP واحد.
        OrdinalText.Lacks("public int UserId", dtos);
        OrdinalText.Lacks("public string Username", dtos);
        OrdinalText.Has("public string Challenge", dtos);
        OrdinalText.Has("public string Code", dtos);
    }

    [Fact]
    public void NoSecurityLogLine_InTheTwoFactorService_CarriesASecretOrACode()
    {
        var lines = RepoText("Services", "TwoFactorService.cs")
            .Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Contains("LogSecurity(", StringComparison.Ordinal) ||
                        l.Contains("LogWarning(", StringComparison.Ordinal) ||
                        l.Contains("LogInformation(", StringComparison.Ordinal))
            .ToList();

        Assert.True(lines.Count >= 8,
            "لم تُقرَأْ سجلاّتٌ أمنيّةٌ في خدمةِ التوثيقِ الخطويّ — حارسُ هذا العقدِ بلا مقياس.");

        // الرمزُ سرٌّ مؤقّتٌ والسرُّ سرٌّ دائم: أحدهما يُطبَعُ في السجلِّ مرةً فلا يبقى بابٌ
        // ثانٍ، والأخرى تُطبَعُ فيهِ مرّةً فصارَ التشفيرُ زينة.
        foreach (var line in lines)
            foreach (var forbidden in ForbiddenInLog)
                OrdinalText.Lacks(forbidden, line, "سطرُ سجلٍّ يسرّبُ سرّاً: " + line.Trim());
    }

    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start > 0, $"المنهجُ مفقودٌ في الشيفرة: {signature}");

        var next = source.IndexOf("\n            private ", start + signature.Length, StringComparison.Ordinal);
        return next > 0 ? source.Substring(start, next - start) : source.Substring(start);
    }

    private static string RepoText(params string[] parts)
    {
        var root = RepositoryRoot();
        var path = Path.Combine(new[] { root }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "ملفٌّ مفقودٌ في المستودع: " + path);
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "ISPSystem.csproj")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("ISPSystem.csproj");
    }
}
