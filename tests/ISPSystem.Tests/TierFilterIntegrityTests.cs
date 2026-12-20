using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الطبقاتُ في هذا المستودعِ تُنتقى بفلترِ أسماءٍ، لا بتشغيلٍ كاملٍ: فمن لم يُذكرْ اسمُهُ
/// في qa/tiers.json لم يُسألْ عنهُ، ولا رسالةَ فشلٍ تقولُ «نُسيَ صنفٌ». الحارسُ يسألُ
/// الجامعةَ نفسَها عن كلِّ اسمٍ في الطبقتينِ، ثم عن كلِّ صنفٍ فيهِ مطالبُ اختبارٍ،
/// فلا يبقى حارسٌ ينامُ والبناءُ أخضرُ — وهو ما فعلَهُ «DashboardScopeGuardTests»: ستٌّ
/// من حواجزِهِ لم تجرِ في «quick» ولا في «db» لأنَّ الجردَ افترضَ نطاقاً لا في الملفِ.
/// </summary>
public sealed class TierFilterIntegrityTests
{
    [Fact]
    public void EveryNameInBothTiers_IsATypeThatExists()
    {
        var tiers = ReadTiers();
        var assembly = Assembly.GetExecutingAssembly();

        var ghosts = new List<string>();
        foreach (var name in tiers.Unit.Concat(tiers.Db))
        {
            if (assembly.GetType(name) is null) ghosts.Add(name);
        }

        Assert.True(ghosts.Count == 0,
            "أسماءٌ في الجردِ لا نوعَ لها في الجامعةِ، فلا يطابقُها فلترُ dotnet: "
            + string.Join("، ", ghosts.OrderBy(g => g, StringComparer.Ordinal)));
    }

    [Fact]
    public void EveryTestClass_RunsInExactlyOneTier()
    {
        var tiers = ReadTiers();
        var unit = new HashSet<string>(tiers.Unit, StringComparer.Ordinal);
        var db = new HashSet<string>(tiers.Db, StringComparer.Ordinal);

        var unlisted = Assembly.GetExecutingAssembly().GetTypes()
            .Where(HasTestMethods)
            .Select(t => t.FullName)
            .Where(n => n is not null && !unit.Contains(n) && !db.Contains(n))
            .ToList();

        Assert.True(unlisted.Count == 0,
            "أصنافُ اختبارٍ لا تذكرُها الطبقتانِ، فتُجرى في «backend» وحدَهُ وتتقطّعُ "
            + "في «quick» و«db»: "
            + string.Join("، ", unlisted.OrderBy(n => n, StringComparer.Ordinal)));

        var doubled = unit.Intersect(db).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(doubled.Count == 0,
            "صنفٌ واحدٌ في الطبقتينِ يُكرَّرُ تشغيلُهُ كلَّ سلّمٍ: "
            + string.Join("، ", doubled));
    }

    private static bool HasTestMethods(Type type)
    {
        if (!type.IsClass) return false;
        return type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Any(m => m.GetCustomAttributesData().Any(a =>
                a.AttributeType.Name.EndsWith("Fact", StringComparison.Ordinal)
                || a.AttributeType.Name.EndsWith("FactAttribute", StringComparison.Ordinal)
                || a.AttributeType.Name.EndsWith("Theory", StringComparison.Ordinal)
                || a.AttributeType.Name.EndsWith("TheoryAttribute", StringComparison.Ordinal)));
    }

    private static (string[] Unit, string[] Db) ReadTiers()
    {
        var path = Path.Combine(RepositoryRoot(), "qa", "tiers.json");
        Assert.True(File.Exists(path),
            "لا qa/tiers.json إلى جوارِ الشجرةِ؛ الجردُ يُولَّدُ بـ bash qa/run-tests.sh census "
            + "وقبلَهُ لا معنى لطبقةٍ تُنتقى بالاسمِ. المطلوبُ: " + path);

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return (ReadArray(document, "unit_classes"), ReadArray(document, "db_classes"));
    }

    private static string[] ReadArray(JsonDocument document, string property)
        => document.RootElement.TryGetProperty(property, out var node)
            ? node.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray()
            : Array.Empty<string>();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
