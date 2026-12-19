using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ISPSystem.Helpers;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بوابةٌ لا رمزَ لها شاشةٌ لا تعرفُ إن كانَ الموظفُ أخطأَ في المبلغِ أم أنَّ السندَ
/// معتمدٌ أصلاً أم أنَّ الصندوقَ ليسَ لهُ: كلُّها 400، فيعيدُ الضغطَ حتى يُفلِحَ أو ييأسَ.
/// هذهِ عقودٌ نصّيةٌ تُبقي ما وُضِعَ مضبوطاً: الوسمُ يسافرُ معَ الرفضِ، وكلُّ محاولةِ كتابةٍ
/// في settlements تخرجُ من `RefusedAsync` (رمزٌ + سطرُ سجلٍّ)، والرافضُ يمسحُ المتتبِّعَ
/// قبلَ أن يكتبَ سببَهُ وإلا عادَ سطرٌ ملتوٍ إلى `BranchSettlements` بعدَ التراجعِ.
/// </summary>
public sealed class CustodyRejectionContractTests
{
    [Fact]
    public void Rejection_CarriesItsHttpStatusBesideItsSentence()
    {
        Assert.Equal(400, Rejection.StatusOf(Rejection.BadRequest("مبلغٌ لا يكفي")));
        Assert.Equal(403, Rejection.StatusOf(Rejection.Forbidden("عهدَةُ موظّفٍ آخر")));
        Assert.Equal(409, Rejection.StatusOf(Rejection.Conflict("سندٌ معلّقٌ بالفعل")));
    }

    [Fact]
    public void Rejection_KeepsTheMessageReadableAndTheTypeOrdinary()
    {
        // النوعُ استثناءٌ عامٌّ عمدًا: اختباراتُ العهدةِ المحفوظةُ تقيسُ ThrowsAsync على
        // Exception وهو مطابقةٌ حرفيةٌ للنوعِ، فاستحداثُ نوعٍ مشتَقٍّ يُسكِتُ حارساً قائماً.
        // الرمزُ يسافرُ في Data لا في الوراثةِ.
        var ex = Rejection.Conflict("لا تُفرَّغ عهدةٌ بـUSD في صندوقٍ رئيسيٍّ بـSYP");
        Assert.Equal(typeof(Exception), ex.GetType());
        OrdinalText.Has("USD", ex.Message);
    }

    [Fact]
    public void Glitch_HasNoTag_SoTheScreenIsNotToldItChoseWrong()
    {
        // عطلُ القاعدةِ ليس قراراً هندسياً: بلا وسمٍ يذهبُ إلى 500 و«سجلِّ النظامِ»،
        // ولا يُباعُ للموظفِ كأنَّهُ أخطأَ في اختيارِ الصندوقِ.
        Assert.Null(Rejection.StatusOf(new Exception("Unknown column 'MainFlag' in 'field list'")));
        Assert.Null(Rejection.StatusOf(null));
    }

    [Fact]
    public void SettlementService_LeavesNoArabicRejectionUntagged()
    {
        var code = CodeOnly(Source("Services", "SettlementService.cs"));
        var bare = code.Split('\n')
            .Where(line => line.Contains("throw new Exception(") && !line.Contains("nameof"))
            .Select(line => line.Trim())
            .ToList();

        Assert.True(bare.Count == 0,
            "رفضٌ في خدمةِ العهدةِ بلا رمزٍ — الشاشةُ تسمعُ 400 لكلِّ سببٍ." +
            Environment.NewLine + string.Join(Environment.NewLine, bare));
    }

    [Fact]
    public void SettlementWriteEndpoints_RefuseThroughStatusAndAudit()
    {
        var source = Source("Controllers", "SettlementsController.cs");
        var lines = source.Split('\n');
        var attempts = new List<string>();
        var missing = new List<string>();

        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("public async Task<IActionResult>")) continue;

            // الوسومُ فوقَ التوقيعِ مباشرةً: تُجمَعُ إلى أن يُلاقى غلافُ الدالةِ السابقةِ،
            // فحصرُ «الكتابةِ» بوسمِها لا بمسافةٍ عشوائيةٍ من النصِّ.
            var gates = "";
            for (var j = i - 1; j >= 0; j--)
            {
                var prior = lines[j].Trim();
                if (prior.Length == 0) continue;
                if (!prior.StartsWith("[", StringComparison.Ordinal)) break;
                gates = prior + gates;
            }
            if (!gates.Contains("[HttpPost", StringComparison.Ordinal)) continue;

            var name = lines[i].Split('(')[0].Split(' ').Last().Trim();
            attempts.Add(name);

            var body = MethodBody(source, OffsetOf(source, i));
            if (!body.Contains("RefusedAsync(") || !body.Contains("ScopeDeniedAsync(") ||
                !body.Contains("_audit.Log("))
                missing.Add(name);
        }

        Assert.True(attempts.Count >= 6,
            "بوّاباتُ كتابةِ العهدةِ ستةٌ على الأقلِّ (تصفيةٌ وطلبٌ واعتمادٌ ورفضٌ وسلفةٌ وتراجعٌ) — وجدنا " +
            attempts.Count);
        Assert.True(missing.Count == 0,
            "محاولةُ كتابةٍ ترفضُ بلا رمزٍ أو بلا شاهدٍ في السجلِّ: " + string.Join(", ", missing));
    }

    [Fact]
    public void RejectionAudit_ClearsTheTracker_BeforeWritingItsWitness()
    {
        // الرفضُ يصلُ بعدَ rollback، والمتتبِّعُ ما زالَ يحملُ الأسطُرَ المضافةَ: بلا مسحٍ
        // يُعيدُ سطرَ سجلٍّ شبحٌ إلى BranchSettlements — سندٌ لم يَعتمِدهُ أحدٌ.
        var code = CodeOnly(Source("Services", "AuditService.cs"));
        var start = code.IndexOf("LogRejection", StringComparison.Ordinal);
        Assert.True(start >= 0, "LogRejection اختفتْ من بابِ السجلِّ.");
        var body = code.Substring(start, Math.Min(900, code.Length - start));
        OrdinalText.Has("ChangeTracker.Clear()", body);
        OrdinalText.Has("outcome", body);
    }

    // ==================== أدوات ====================

    private static int OffsetOf(string source, int lineNumber)
    {
        var index = -1;
        for (var i = 0; i < lineNumber; i++) index = source.IndexOf('\n', index + 1);
        return index + 1;
    }

    private static string MethodBody(string source, int fromIndex)
    {
        var open = source.IndexOf('{', fromIndex);
        if (open < 0) return "";
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(open, i - open + 1);
            }
        }
        return source.Substring(open);
    }

    private static string Source(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return File.ReadAllText(candidate);
    }

    private static string CodeOnly(string source) =>
        string.Join("\n", source.Split('\n')
            .Where(line => !System.Text.RegularExpressions.Regex.IsMatch(line, @"^\s*(//|/\*|\*)"))
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line, "//.*$", "")));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
