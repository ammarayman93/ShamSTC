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

        OrdinalText.Has("[AllowAnonymous]", source);
        OrdinalText.Has("[Route(\"api/hr/ingest\")]", source);
        OrdinalText.Has("HrIngestAuth.IsConfigured", source);
        OrdinalText.Has("HrIngestAuth.Matches", source);
        OrdinalText.Has("503", source);
        OrdinalText.Lacks("ApiPassword", source);
        OrdinalText.Lacks("ApiUsername", source);
    }

    [Fact]
    public void PunchesGoThroughTheSingleWriterAndUpdateTheDeviceCard()
    {
        var source = File.ReadAllText(RepoFile("Controllers", "HrIngestController.cs"));

        OrdinalText.Has("SavePunchesAsync", source);
        OrdinalText.Has("ExternalId", source);
        OrdinalText.Has("device.IsOnline = true", source);
        OrdinalText.Has("device.LastSeenAt = DateTime.Now", source);
        OrdinalText.Has("device.LastError", source);
    }

    [Fact]
    public void DeviceListNeverCarriesTheDevicePassword()
    {
        var source = File.ReadAllText(RepoFile("Controllers", "HrIngestController.cs"));
        var devicesBlock = source.Substring(source.IndexOf("GetPullableDevices", StringComparison.Ordinal));
        devicesBlock = devicesBlock.Substring(0, devicesBlock.IndexOf("ReportStatus", StringComparison.Ordinal));

        Assert.DoesNotContain("Password", devicesBlock, StringComparison.OrdinalIgnoreCase);
        OrdinalText.Has("pullable", devicesBlock);
    }

    [Fact]
    public void PullerSendsTheKeyHeaderAndStableExternalIds()
    {
        var source = File.ReadAllText(RepoFile("hr-zk-puller", "puller.py"));

        OrdinalText.Has("X-Hr-Ingest-Key", source);
        OrdinalText.Has("\"externalId\"", source);
        OrdinalText.Has("zk:", source);
        OrdinalText.Has("api/hr/ingest/punches", source);
        OrdinalText.Has("api/hr/ingest/status", source);
        OrdinalText.Has("api/hr/ingest/devices", source);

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

        OrdinalText.Has("profiles: [\"hr-pull\"]", block);
        OrdinalText.Has("network_mode: host", block);
        OrdinalText.Has("HrIngest__Key: ${HR_INGEST_KEY:-}", source);
        OrdinalText.Has("CURSOR_FILE: /data/cursor.json", block);
        OrdinalText.Has("zk_puller_state", source);
    }

    [Fact]
    public void ImagePinsTheLibraryVersionAndEnvExampleShipsNoSecret()
    {
        var dockerfile = File.ReadAllText(RepoFile("hr-zk-puller", "Dockerfile"));
        OrdinalText.Has("pyzk==0.9", dockerfile);

        var env = File.ReadAllText(RepoFile(".env.example"));
        OrdinalText.Has("\nHR_INGEST_KEY=\n", "\n" + env);
        OrdinalText.Has("ZK_COMM_KEY=", env);
        OrdinalText.Has("--profile hr-pull", env);
    }
}
