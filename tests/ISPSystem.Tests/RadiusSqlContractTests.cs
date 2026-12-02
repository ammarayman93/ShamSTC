using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// استعلاماتُ rlm_sql الأصليةُ في حزمةِ FreeRADIUS تطلبُ جداولَ وأعمدةٍ بأسمائِها، ولا
/// تفرّقُ بينَ موجودٍ ومفقودٍ بصوتٍ: الجدولُ الغائبُ 1146 والعمودُ الغائبُ 1054، وكلاهما
/// يقرأُهُ Moduleُ sql «لا نتيجةً» ويُمضي الحزمةَ. هكذا عاشَ حدُّ الجلسةِ مكتوباً ولا
/// يُطبَّقُ حتى #224. الملفُّ المرجعيُّ هنا عقدٌ مستخرجٌ من queries.conf الحيّةِ، وهذا
/// الاختبارُ يضمنُ أنَّ radius_schema.sql يفي به كلَّ مرةٍ يُعدَّلُ فيها المخططُ.
/// </summary>
public class RadiusSqlContractTests
{
    private static readonly string[] NonColumnPrefixes =
    {
        "PRIMARY", "KEY", "UNIQUE", "INDEX", "CONSTRAINT", "FULLTEXT", "SPATIAL", "FOREIGN"
    };

    [Fact]
    public void RadiusSchema_ProvidesEveryColumnTheStockSqlQueriesReference()
    {
        var schema = RepoFile("radius", "database", "radius_schema.sql");
        var contract = RepoFile("radius", "database", "radius_sql_contract.txt");

        var columns = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match table in Regex.Matches(schema,
                     @"CREATE TABLE IF NOT EXISTS\s+`?(\w+)`?\s*\((?<body>[\s\S]*?)\n\)\s*ENGINE",
                     RegexOptions.IgnoreCase))
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawLine in table.Groups["body"].Value.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("--")) continue;
                if (NonColumnPrefixes.Any(p => line.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                var name = Regex.Match(line, @"^`?(\w+)`?").Groups[1].Value;
                if (name.Length > 0) found.Add(name);
            }
            columns[table.Groups[1].Value] = found;
        }

        var missing = new List<string>();
        foreach (var pair in ContractPairs(contract))
        {
            var dot = pair.IndexOf('.');
            var (table, column) = (pair[..dot], pair[(dot + 1)..]);
            if (!columns.TryGetValue(table, out var tableColumns) || !tableColumns.Contains(column))
                missing.Add(pair);
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void RadiusSqlContract_CoversEveryTableTheRadiusSchemaCreates()
    {
        // عقدٌ أصمُّ أخطرُ من لا عقدٍ: ملفٌّ مُفرَّغٌ أو جدولٌ مُضافٌ بلا أسطرٍ يعني أنَّ
        // الاستعلامَ القادمَ لذلكَ الجدولِ سيُخطئُ 1146 ولن يُنبّهَ أحدٌ.
        var schemaTables = Regex.Matches(RepoFile("radius", "database", "radius_schema.sql"),
                @"CREATE TABLE IF NOT EXISTS\s+`?(\w+)`?", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .ToHashSet();
        var contractTables = ContractPairs(RepoFile("radius", "database", "radius_sql_contract.txt"))
            .Select(p => p[..p.IndexOf('.')].ToLowerInvariant())
            .ToHashSet();

        Assert.NotEmpty(schemaTables);
        Assert.Subset(contractTables, schemaTables);
    }

    private static IEnumerable<string> ContractPairs(string contract) =>
        contract.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && l.Contains('.'))
            .ToList();

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"لم يُعثر على {Path.Combine(parts)}");
    }
}
