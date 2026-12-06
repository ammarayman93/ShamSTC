using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// طبقةُ التجريبِ المحلِّيِّ للراوترِ على المنفذِ المحلِّيِّ: ملفٌ ثانٍ يُجمَعُ معَ
/// `docker-compose.yml` بالـ `-f`، لا ملفٌ يدخلُ النشرَ. العقدُ هنا اتجاهانِ لأنَّ
/// كسرَ الملفِ الثاني صامتٌ من وجهتينِ: إن صارَ `radius` على شبكةٍ اسميَّةٍ في
/// الأصليِّ بطلَ `!reset null` عندَ الجمعِ (Docker يرفضُ `network_mode` معَ
/// `networks`)، وإن تُرِكَ `network_mode: host` وحذفَ أحدُ السطورِ من التجاوزِ
/// تشتغلُ المنصّةُ وتظنُّ أنَّها تُجيبُ الراوترَ — والحقيقةُ أنَّ نسخةَ WSL تُصغي
/// داخلَ حلقتِها وحدها ولا شيءَ على عنوانِ اللابتوبَ. والثالثُ حارسُ العزلةِ: لا
/// سكربتَ نشرٍ يذكرُ الملفَ، فخطوةُ تجربةٍ على لابتوبٍ لا تُبدِّلُ راديوسَ السيرفرِ.
/// </summary>
public sealed class LanRadiusOverrideTests
{
    private const string OverrideFile = "docker-compose.lan-radius.yml";

    [Fact]
    public void BaseComposeStillPutsRadiusOnHostNetworking_TheReasonTheOverrideExists()
    {
        var radius = ServiceSlice(RepoText("docker-compose.yml"), "radius");

        // بلا هذا الشرطِ صارَ التجاوزُ زينةً: `!reset null` فوقَ سطرٍ غيرِ موجودٍ
        // يُهدأُ، والمنافذُ المنشورةُ تُتجاهَلُ معَ شبكةِ المضيفِ بلا شكوى.
        Assert.Contains("network_mode: host", radius);
        Assert.DoesNotContain("networks:", radius);
    }

    [Fact]
    public void OverrideMovesRadiusOntoTheBridgeWithLanReachableUdpPorts()
    {
        var text = RepoText(OverrideFile);
        var radius = ServiceSlice(text, "radius");

        Assert.Matches(@"network_mode:\s*!reset\s+null", radius);
        Assert.Contains("isp_network", radius);

        // 127.0.0.1 هنا يعني راوتراً على شبكةٍ أخرى يقرعُ باباً مغلقاً.
        Assert.Contains("0.0.0.0:1812:1812/udp", radius);
        Assert.Contains("0.0.0.0:1813:1813/udp", radius);
        Assert.DoesNotContain("- \"127.0.0.1:1812", radius);

        // الشريحةُ لا تحملُ شبكةَ المضيفِ تحتَ أيِّ اسمٍ آخرَ.
        Assert.DoesNotContain("network_mode: host", radius);
    }

    [Fact]
    public void OverrideRetargetsBothEndpointsThatAssumedHostNetworking()
    {
        var text = RepoText(OverrideFile);

        // الضلعُ الأوّلُ: الراديوسُ إلى القاعدةِ. في الأصليِّ `127.0.0.1` (منفذٌ
        // مطبوعٌ على المضيفِ)، وداخلَ الجسرِ ذلكَ العنوانُ حلقةُ الحاويةِ الفارغةِ.
        var radius = ServiceSlice(text, "radius");
        Assert.Contains("RADIUS_SQL_HOST: mysql", radius);
        Assert.Contains("RADIUS_SQL_PORT: \"3306\"", radius);
        var baseRadius = ServiceSlice(RepoText("docker-compose.yml"), "radius");
        Assert.Contains("RADIUS_SQL_HOST: 127.0.0.1", baseRadius);

        // الضلعُ الثاني: الخلفيَّةُ إلى الراديوسِ. أصليُّها `host.docker.internal`
        // عبرَ `${RADIUS_HOST:-...}`، فلو تُرِكَ لنادتِ الحاويةُ عنواناً لا يسمَعُ.
        var backend = ServiceSlice(text, "backend");
        Assert.Contains("RadiusServer__Host: isp_radius", backend);
        Assert.Contains("host.docker.internal", RepoText("docker-compose.yml"));
    }

    [Fact]
    public void OverrideIsLocalOnlyAndCarriesItsOwnCommandLine()
    {
        var text = RepoText(OverrideFile);

        // ملفٌ لا يُطلَقُ وحدَهُ: بلا الأصليِّ لا صورةَ ولا حجمَ ولا شبكةَ، فيردُّ
        // Docker خطأً غريباً بدلَ أن يقولَ «استخدم -f مرتينِ».
        Assert.Contains("-f docker-compose.yml -f " + OverrideFile, text);

        var offenders = new List<string>();
        foreach (var script in Directory
                     .EnumerateFiles(Path.Combine(RepositoryRoot(), "Scripts"), "*.sh", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(RepositoryRoot(), "*.yml"))
                     .Where(p => !p.EndsWith(OverrideFile, StringComparison.OrdinalIgnoreCase)))
        {
            if (File.ReadAllText(script).Contains(OverrideFile, StringComparison.OrdinalIgnoreCase))
                offenders.Add(Path.GetFileName(script));
        }

        Assert.Empty(offenders);
    }

    // ==== قراءةُ النصِ ====

    /// <summary>مقطعُ خدمةٍ من ملفِ compose: من رأسِها إلى رأسِ التاليةِ بأحدِ مسافاتِينِ.</summary>
    private static string ServiceSlice(string text, string service)
    {
        var start = Regex.Match(text, $"(?m)^  {service}:\\s*(#.*)?$");
        Assert.True(start.Success, $"لم تُعثر على خدمةِ `{service}`.");
        var rest = text.Substring(start.Index + start.Length);
        var next = Regex.Match(rest, @"(?m)^  [a-zA-Z0-9_-]+:\s*$");
        return next.Success ? rest.Substring(0, next.Index) : rest;
    }

    private static string RepoText(string relative)
        => File.ReadAllText(RepoFile(relative));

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
