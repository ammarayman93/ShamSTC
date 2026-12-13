using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// عقدُ سحبِ البصمات على ثلاثة أطراف: الخلفيةُ تفتحُ باباً عمداً وتحرسُه بمفتاح،
/// وعاملُ السحب لا يحملُ كلمةَ مرورِ الجهازِ ولا يطبعُ مفتاحَه، والنشرُ لا يُقلعُ
/// العاملَ بالخطأ. كلُّها شروطٌ تُقرأُ من الملفِّ كي لا يعودَ أحدُها صامتاً في تعديل.
/// </summary>
public sealed class HrIngestContractTests
{
    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        Assert.True(File.Exists(candidate), $"ملفٌّ مفقود: {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانب الاختبار.");
        return directory.FullName;
    }

    [Fact]
    public void ControllerIsAnonymousButGuardedByTheSharedKey()
    {
        var source = File.ReadAllText(RepoFile("Controllers", "HrIngestController.cs"));

        Assert.Contains("[AllowAnonymous]", source);
        Assert.Contains("[Route(\"api/hr/ingest\")]", source);
        Assert.Contains("HrIngestAuth.IsConfigured", source);
        Assert.Contains("HrIngestAuth.Matches", source);
        Assert.Contains("503", source);
        Assert.DoesNotContain("ApiPassword", source);
        Assert.DoesNotContain("ApiUsername", source);
    }

    [Fact]
    public void PunchesGoThroughTheSingleWriterAndUpdateTheDeviceCard()
    {
        var source = File.ReadAllText(RepoFile("Controllers", "HrIngestController.cs"));

        Assert.Contains("SavePunchesAsync", source);
        Assert.Contains("ExternalId", source);
        Assert.Contains("device.IsOnline = true", source);
        Assert.Contains("device.LastSeenAt = DateTime.Now", source);
        Assert.Contains("device.LastError", source);
    }

    [Fact]
    public void DeviceListNeverCarriesTheDevicePassword()
    {
        var source = File.ReadAllText(RepoFile("Controllers", "HrIngestController.cs"));
        var devicesBlock = source.Substring(source.IndexOf("GetPullableDevices", StringComparison.Ordinal));
        devicesBlock = devicesBlock.Substring(0, devicesBlock.IndexOf("ReportStatus", StringComparison.Ordinal));

        Assert.DoesNotContain("Password", devicesBlock, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pullable", devicesBlock);
    }

    [Fact]
    public void PullerSendsTheKeyHeaderAndStableExternalIds()
    {
        var source = File.ReadAllText(RepoFile("hr-zk-puller", "puller.py"));

        Assert.Contains("X-Hr-Ingest-Key", source);
        Assert.Contains("\"externalId\"", source);
        Assert.Contains("zk:", source);
        Assert.Contains("api/hr/ingest/punches", source);
        Assert.Contains("api/hr/ingest/status", source);
        Assert.Contains("api/hr/ingest/devices", source);

        // المفتاحُ لا يُطبعُ ولا يُسجَّل: من يقرأُ السجلَّ لا يقرأُ الباب.
        // اسمُ المتغيّرِ في رسالةِ خطأٍ مسموحٌ — بعثُ قيمتِه في f-stringٍ أو دمجُها ليس كذلك.
        Assert.DoesNotMatch(new Regex(@"print\([^\n]*\{(?:INGEST_KEY|comm_key)\b"), source);
        Assert.DoesNotMatch(new Regex(@"print\([^\n]*(?:\+|,)\s*(?:INGEST_KEY|comm_key)\b"), source);
    }

    [Fact]
    public void ComposeKeepsThePullerOffUntilAskedAndOnTheHostNetwork()
    {
        var source = File.ReadAllText(RepoFile("docker-compose.yml"));
        var block = source.Substring(source.IndexOf("zk-puller:", StringComparison.Ordinal));

        Assert.Contains("profiles: [\"hr-pull\"]", block);
        Assert.Contains("network_mode: host", block);
        Assert.Contains("HrIngest__Key: ${HR_INGEST_KEY:-}", source);
        Assert.Contains("CURSOR_FILE: /data/cursor.json", block);
        Assert.Contains("zk_puller_state", source);
    }

    [Fact]
    public void ImagePinsTheLibraryVersionAndEnvExampleShipsNoSecret()
    {
        var dockerfile = File.ReadAllText(RepoFile("hr-zk-puller", "Dockerfile"));
        Assert.Contains("pyzk==0.9", dockerfile);

        var env = File.ReadAllText(RepoFile(".env.example"));
        Assert.Contains("\nHR_INGEST_KEY=\n", "\n" + env);
        Assert.Contains("ZK_COMM_KEY=", env);
        Assert.Contains("--profile hr-pull", env);
    }
}
