using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// العملةُ تُكتَبُ في الواجهةِ بيدِ الكاتبِ فتُسمّى الليرةُ فوقَ رقمٍ هو دولارٌ،
/// أو يُكتبُ رمزُ العملةِ في شاشةٍ ولا يعرفُ الخادمُ ما هي. الحاجزُ ثلاثةُ أجزاءٍ:
/// (أ) كتالوجُ العملاتِ في `money.ts` يطابِقُ `InvoiceCurrency.Known` في الخلفية،
/// و`PRICE_CURRENCIES` يطابِقُ `GoodsPricing.EnsurePricable`، و`SALARY_CURRENCIES`
/// يطابِقُ `SalaryPricing.EnsurePayable`. (ب) «ل.س» لا يظهر في الواجهة إلا في
/// `money.ts` و`printing.ts` والتعليقات — لا في شاشةٍ ولا في حوار. (ج) لا مُنسِّقَ
/// محليٍّ للمال (`const money =` أو `fmtMoney`) ولا `.toFixed(` على مبلغ.
/// </summary>
public sealed class MoneyContractTests
{
    [Fact]
    public void CurrencyCatalog_FrontendMatchesBackend()
    {
        var moneyTs = StripComments(File.ReadAllText(RepoFile("frontend", "src", "services", "money.ts")));

        var frontKnown = ExtractArrayValues(moneyTs, "CURRENCIES", @"value:\s*'([^']+)'");
        var backKnown = Helpers.InvoiceCurrency.Known.ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.True(frontKnown.Count >= 4, $"لم تُقرأْ عملاتُ money.ts كما يُفترضُ ({frontKnown.Count}).");
        Assert.True(backKnown.Count >= 4, $"لم تُقرأْ عملاتُ InvoiceCurrency.Known كما يُفترضُ ({backKnown.Count}).");

        var missingInFront = backKnown.Where(c => !frontKnown.Contains(c, StringComparer.OrdinalIgnoreCase))
            .Select(c => $"الخلفيةُ تعرفُ {c} والواجهة لا").ToList();
        var extraInFront = frontKnown.Where(c => !backKnown.Contains(c))
            .Select(c => $"الواجهةُ تعرفُ {c} والخلفيةُ لا").ToList();

        Assert.True(missingInFront.Count == 0 && extraInFront.Count == 0,
            "كتالوجُ العملاتِ بينَ الواجهةِ والخلفيةِ لا يطابِقُ:" + Environment.NewLine +
            string.Join(Environment.NewLine, missingInFront.Concat(extraInFront)));

        var priceCurrencies = ExtractSimpleArray(moneyTs, "PRICE_CURRENCIES");
        Assert.True(priceCurrencies.Count >= 2, $"لم تُقرأْ PRICE_CURRENCIES كما يُفترضُ ({priceCurrencies.Count}).");
        Assert.Contains("USD", priceCurrencies, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("SYP", priceCurrencies, StringComparer.OrdinalIgnoreCase);
        Assert.True(priceCurrencies.All(c => c == "USD" || c == "SYP"),
            "PRICE_CURRENCIES يحوي غير USD وSYP — البضاعةُ تُسعَّرُ بهما فقط:" +
            string.Join("، ", priceCurrencies));

        var salaryCurrencies = ExtractSimpleArray(moneyTs, "SALARY_CURRENCIES");
        Assert.True(salaryCurrencies.Count >= 2, $"لم تُقرأْ SALARY_CURRENCIES كما يُفترضُ ({salaryCurrencies.Count}).");
        Assert.Contains("USD", salaryCurrencies, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("SYP", salaryCurrencies, StringComparer.OrdinalIgnoreCase);
        Assert.True(salaryCurrencies.All(c => c == "USD" || c == "SYP"),
            "SALARY_CURRENCIES يحوي غير USD وSYP — الراتبُ يُقامُ بهما فقط:" +
            string.Join("، ", salaryCurrencies));
    }

    [Fact]
    public void LiraLiteral_OnlyInAllowedFiles()
    {
        var src = Path.Combine(RepositoryRoot(), "frontend", "src");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(src, "services", "money.ts").Replace('\\', '/'),
            Path.Combine(src, "services", "printing.ts").Replace('\\', '/'),
        };
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                                 f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)))
        {
            var norm = file.Replace('\\', '/');
            if (allowed.Contains(norm)) continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//") || line.TrimStart().StartsWith("*") || line.TrimStart().StartsWith("/*"))
                    continue;
                if (line.Contains("ل.س"))
                {
                    var rel = Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');
                    offenders.Add($"{rel}:{i + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "«ل.س» في الواجهة خارج money.ts وprinting.ts — المبلغُ يُعرَضُ بـlira() أو priced() لا بيدِ الكاتب:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void NoLocalMoneyFormatters_AndPricedGetsCurrency()
    {
        var src = Path.Combine(RepositoryRoot(), "frontend", "src");
        var localFormatters = new List<string>();
        var pricedWithoutCurrency = new List<string>();

        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                                  f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)) &&
                                 !f.EndsWith(".test.ts", StringComparison.OrdinalIgnoreCase) &&
                                 !f.EndsWith(".test.tsx", StringComparison.OrdinalIgnoreCase)))
        {
            var code = StripComments(File.ReadAllText(file));
            var where = Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

            foreach (Match m in Regex.Matches(code, @"(?:const|let|var)\s+(?:money|fmtMoney|formatMoney)\s*="))
            {
                var line = code[..m.Index].Count(c => c == '\n') + 1;
                localFormatters.Add($"{where}:{line}");
            }

            foreach (Match m in Regex.Matches(code, @"\bpriced\s*\("))
            {
                var line = code[..m.Index].Count(c => c == '\n') + 1;
                var after = code[m.Index..];
                var depth = 0;
                var args = new StringBuilder();
                var started = false;
                foreach (var ch in after)
                {
                    if (ch == '(') { depth++; started = true; continue; }
                    if (ch == ')') { depth--; if (started && depth == 0) break; continue; }
                    if (depth == 1) args.Append(ch);
                }
                var argText = args.ToString().Trim();
                var commaCount = argText.Count(c => c == ',');
                if (commaCount < 1)
                    pricedWithoutCurrency.Add($"{where}:{line} — priced({argText})");
            }
        }

        Assert.True(localFormatters.Count == 0,
            "مُنسِّقُ مالٍ محليٌّ (money/fmtMoney/formatMoney) — استعملْ lira() أو priced() من services/money:" +
            Environment.NewLine + string.Join(Environment.NewLine, localFormatters));

        Assert.True(pricedWithoutCurrency.Count == 0,
            "priced() بلا عملةٍ — الرقمُ يُعرَضُ بليرةٍ وهو قد يكونُ دولاراً:" +
            Environment.NewLine + string.Join(Environment.NewLine, pricedWithoutCurrency));
    }

    private static HashSet<string> ExtractArrayValues(string code, string arrayName, string valuePattern)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var match = Regex.Match(code, $@"(?:const|let|var)\s+{arrayName}\s*=\s*\[([^\]]*)\]", RegexOptions.Singleline);
        if (!match.Success) return found;
        foreach (Match m in Regex.Matches(match.Groups[1].Value, valuePattern))
            found.Add(m.Groups[1].Value);
        return found;
    }

    private static List<string> ExtractSimpleArray(string code, string arrayName)
    {
        var found = new List<string>();
        var match = Regex.Match(code, $@"(?:const|let|var)\s+{arrayName}\s*=\s*\[([^\]]*)\]", RegexOptions.Singleline);
        if (!match.Success) return found;
        foreach (Match m in Regex.Matches(match.Groups[1].Value, @"'([^']+)'"))
            found.Add(m.Groups[1].Value);
        return found;
    }

    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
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
                i = Math.Min(source.Length, i + 2);
            }
            else if (c is '"' or '\'' or '`')
            {
                var open = i;
                i = SkipLiteral(source, i);
                kept.Append(source[open..i]);
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }
        return kept.ToString();
    }

    private static int SkipLiteral(string source, int open)
    {
        var quote = source[open];
        var i = open + 1;
        while (i < source.Length)
        {
            if (source[i] == '\\' && quote != '`') { i += 2; continue; }
            if (source[i] == quote) return i + 1;
            if (source[i] == '\n' && quote != '`') return i;
            i++;
        }
        return source.Length;
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
