using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الصاحيُ قبلَ هذه الجولةِ كانَ يحرسُ موضعَ السرِّ لا اسمَهُ كلَّهُ: كانَ يثبُتُ على حدِّ
/// الكلمةِ ('\b') فلا يرى «nasSecret» ولا «RADIUS_SECRET» ولا «oldPassword» لأنَّ الاسمَ
/// المركَّبَ كلمةٌ واحدةٌ لا حدَّ في وسطِها، وكانَ يمسحُ رمزاً واحداً بعدَ النقطتينِ فإنْ
/// تتالتْ قيمتانِ («من «…» إلى «…»») بقيتِ الثانيةُ في السجلِّ كما كُتبتْ. الأخطرُ من
/// الاثنينِ أنَّ توسيعَ الاسمِ وحدَهُ يجعلُ كلَّ ما تحتَ التسميةِ نقاطاً، فتصيرَ سطورٌ
/// بريئةٌ («سرُّ السطرِ: الطولُ ٢١، مصدرهُ السرُّ العامُّ») شاهداً لا يُقرأُ — وهو الدرسُ
/// الذي خرجتْ بهِ #277. لذلكَ تُقاسُ هنا أربعةُ أشياءٍ على الصاحيِ نفسِهِ لا على نسخةٍ منهُ:
/// الأشكالُ المركَّبةُ، والقيمتانِ تحتَ تسميةٍ واحدةٍ، وحدودُ المسحِ (فلا يبتلعَ جارَ السرِّ
/// في سطرِ أمرٍ أو كائنِ JSONِ)، وسطورُ الكودِ التي تضعُ حقيقةً لا سرَّ تحتَ تسميةِ سرٍّ.
/// </summary>
public static class AuditRedactionReachTests
{
    // علامتانِ وهميتانِ في موضعِ السرِّ: لا قيمةَ حقيقيّةٍ في هذا الملفِ، والسؤالُ واحدٌ
    // — أبقيتِ اليدُ الماسحةُ العلامةَ في السجلِّ أم محاها؟
    private const string Va = "AAAvalue";
    private const string Vb = "BBBvalue";

    [Theory]
    [InlineData("password: " + Va)]
    [InlineData("Password = " + Va)]
    [InlineData("oldPassword: " + Va)]
    [InlineData("newPassword=" + Va)]
    [InlineData("nasSecret: " + Va)]
    [InlineData("radiusSecret: " + Va)]
    [InlineData("RADIUS_SECRET=" + Va)]
    [InlineData("mikrotik_password: " + Va)]
    [InlineData("{\"radiusSecret\":\"" + Va + "\",\"name\":\"router1\"}")]
    public static void CompoundCredentialNamesAreMasked(string details)
    {
        // الأسماءُ المركَّبةُ هي التي تخرجُ من الكودِ فعلاً: خصيةُ «NasSecret» في DTO،
        // ومفتاحُ «RADIUS_SECRET» في البيئة، و«oldPassword» في أجوبةِ تغييرِ كلمةِ المرورِ.
        // والحدُّ لا يقعُ داخلَ الكلمةِ الواحدةِ، فكانَ الصاحيُ يمرُّ عليها إلى السجلِّ.
        Assert.DoesNotContain(Va, AuditService.Redact(details));
    }

    [Fact]
    public static void BothValuesBehindOneLabelAreMasked()
    {
        // هذا شكلُ «LogChanges» حينَ يكونُ المفتاحُ تسميةَ سرٍّ: «من «…» إلى «…»» قيمتانِ
        // في سطرٍ واحدٍ، ومسحُ رمزِها الأوّلِ وحدَهُ يتركُ الاثنتينِ مقروءتَينِ.
        var redacted = AuditService.Redact($"password: من «{Va}» إلى «{Vb}»");
        Assert.DoesNotContain(Va, redacted);
        Assert.DoesNotContain(Vb, redacted);
    }

    [Fact]
    public static void TheNeighbourOfASecretSurvivesInJson()
    {
        // الحجابُ عنِ السرِّ لا عنِ السطرِ: لو مسحتِ اليدُ ما بعدِ السرِّ إلى آخرِ السطرِ
        // لانقلبتْ قراءةُ التدقيقِ «مَن فعَلَ ماذا على أيِّ جهازٍ؟» إلى سطرٍ من نقاطٍ.
        var redacted = AuditService.Redact($"{{\"password\":\"{Va}\",\"username\":\"ammar\"}}");
        Assert.DoesNotContain(Va, redacted);
        Assert.Contains("ammar", redacted);
    }

    [Fact]
    public static void TheNeighbourOfASecretSurvivesInACommand()
    {
        // سطرُ الأمرِ يُخزَّنُ في التدقيقِ بعدَ صحوِهِ (DeviceControlController)، وفيهِ
        // مفاتيحُ كثيرةٌ بعدَ السرِّ؛ فالحاجةُ حدٌّ للقيمةِ لا حذفُ بقيةِ السطرِ.
        var redacted = AuditService.Redact($"/ppp secret add name=u1 password={Va} service=pppoe");
        Assert.DoesNotContain(Va, redacted);
        Assert.Contains("service=pppoe", redacted);
        Assert.Contains("name=u1", redacted);
    }

    [Fact]
    public static void TheNextFieldAfterASecretSurvivesInThePipeList()
    {
        // «LogChanges» يفصلُ الحقولَ بشريطٍ عموديٍّ: السرُّ حقلٌ، وما بعدَهُ حقولٌ لا تراه.
        var redacted = AuditService.Redact($"nasname: router1 | secret: {Va} | type: ak");
        Assert.DoesNotContain(Va, redacted);
        Assert.Contains("router1", redacted);
        Assert.Contains("type: ak", redacted);
    }

    [Fact]
    public static void WordsThatAreNotLabelsAreUntouched()
    {
        // لا صحوَ بلا إسنادٍ: «token» في كلامٍ لا يعني أنَّ ما بعدَهُ سرٌّ، والسطرُ كلُّهُ
        // حقيقةٌ واحدةٌ (عددُ المحارفِ) يجبُ أن يبقى مقروءاً كما كتبَهُ صاحبُهُ.
        var line = "من سطرِ Cleartext في radcheck: 8 محرفاً";
        Assert.Equal(line, AuditService.Redact(line));
        Assert.Equal("الرمزُ في السطرِ لا يُعدُّ tokenاً ولا يُخفى",
            AuditService.Redact("الرمزُ في السطرِ لا يُعدُّ tokenاً ولا يُخفى"));
    }

    [Fact]
    public static void NoAuditLineHidesAFactUnderASecretLabel()
    {
        // هذه هي القاعدةُ التي خرجتْ من #277 ووسّعَها الصاحيُ إلى كلِّ سطرٍ: ما يُكتبُ
        // بعدَ تسميةِ سرٍّ يُمحى كلُّهُ، فلا يصلحُ موضعاً لطولٍ ولا لمصدرٍ ولا لاسمِ
        // جهازٍ. المأخذُ على المفتاحِ نفسِهِ لا على قيمتِهِ: «secret» مفتاحاً في قاموسِ
        // التغييراتِ يستجلبُ الحجابَ على سطرٍ كلُّهُ زينةٌ.
        // الملفاتُ المقروءةُ هنا ماكتبَ منها «LogChanges»، فلا يُحاسَبُ payloadُ الجهازِ
        // الذي يُرسلُ كلمةَ المرورِ إلى الراوترِ ولا يُخبَّرُ بها السجلُّ.
        var offenders = new List<string>();
        foreach (var file in SourceFiles().Where(f => File.ReadAllText(f).Contains("LogChanges")))
        {
            var text = StripCommentLines(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(text, @"\[""(?<key>[^""]*)""\]\s*=\s*(?<value>[^;\n]{0,80})"))
            {
                if (!IsBareCredentialLabel(m.Groups["key"].Value)) continue;
                offenders.Add($"{Relative(file)} → «{m.Groups["key"].Value}» = {m.Groups["value"].Value.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "مفاتيحُ تغييراتٍ تُسمِّي سرّاً بلا إضافةٍ، فيصيرُ سطرُها نقاطاً في السجلِّ: "
            + string.Join(" | ", offenders));
    }

    [Fact]
    public static void ChangingAnEmployeePasswordLeavesAWitness()
    {
        // لا «Update» بلا شاهدٍ على ما تغيّرَ: كلمةُ مرورِ الموظفِ تُستبدلُ داخلَ «Update»،
        // ومن يسألُ الغدَ «هل بُدِّلتْ كلمةُ مرورِ هذا الحسابِ يومَ كذا؟» لا يجدُ في السجلِّ
        // سوى أنَّ البطاقةَ لُمِسَتْ. والصياغةُ بلا تسميةِ سرٍّ عمداً، لأنَّ الرقمَ تحتَ
        // «Password:» يقعُ تحتَ الصاحيِ فيصيرُ الطولُ نقاطاً — وهو درسُ #277.
        var source = Source("Services", "UserService.cs");
        var body = MethodBody(source, "public async Task<User> Update");
        Assert.Contains("user.Password = _password.Hash(dto.Password)", body);

        var line = Regex.Match(body,
            "_audit\\.Log\\(\"Update\",\\s*\"User\"[\\s\\S]{0,400}?\\$\"(?<fmt>[^\"]*)\"");
        Assert.True(line.Success,
            "تحديثُ الموظفِ يكتبُ كلمةَ المرورِ ثمَّ يسجِّلُ بلا تفاصيلَ: لا شاهدَ على تبديلِ السرِّ.");

        var sample = Regex.Replace(line.Groups["fmt"].Value, @"\{[^}]+\}", "8");
        Assert.Contains("8", AuditService.Redact(sample));
    }

    private static bool IsBareCredentialLabel(string key)
        => Regex.IsMatch(key.Trim(),
            @"^(?i)(?:pass|passwd|password|secret|token|api_?key|community|challenge)$");

    private static string MethodBody(string source, string signature)
    {
        var at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"لم يُعثرْ على الدالةِ «{signature}» كما يتوقّعُ هذا البندُ.");
        var open = source.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(at, i - at + 1);
            }
        }
        throw new InvalidOperationException("دالةٌ غيرُ مكتملةِ الأقواسِ في الملفِ المقروءِ.");
    }

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    private static IEnumerable<string> SourceFiles()
        => Directory.EnumerateFiles(RepositoryRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !f.StartsWith(Path.Combine(RepositoryRoot(), "tests"), StringComparison.OrdinalIgnoreCase));

    private static string Relative(string file)
        => Path.GetRelativePath(RepositoryRoot(), file);

    private static string StripCommentLines(string text)
        => string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع بجانب اختبارات ISPSystem.Tests.");
    }
}
