using System.Collections.Generic;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «سطرٌ في nas» ليس «راوترٌ مسموعٌ به»: FreeRADIUS يقبلُ الطلبَ أو يردُّه من clients.conf،
/// والجدولُ مصدرُ العملاءِ فقط حينَ read_clients=yes. اللوحةُ تُظهرُ الحكمَ من القائمةِ التي
/// وُلِّدَ منها clients.conf حرفيّاً — RADIUS_ALLOWED_CLIENTS نفسُها — فمتى انفصلتِ الاثنتانِ
/// كذبتِ الشاشةُ على مشغّلٍ يظنُّ أنَّهُ فتحَ باباً. null هنا معنى: لم نقرأْ، لا «ممنوع».
/// </summary>
public sealed class RadiusNasClientListTests
{
    private static RadiusNasRegistry Registry(string? allowedClients, string? readClients = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["RadiusServer:AllowedClients"] = allowedClients,
            ["RadiusServer:ReadClientsFromNas"] = readClients,
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new RadiusNasRegistry(config, NullLogger<RadiusNasRegistry>.Instance);
    }

    [Fact]
    public void MissingListJudgesNothingAtAll()
    {
        var registry = Registry(null);
        Assert.Empty(registry.AllowedClients);
        Assert.Null(registry.IsHostAllowed("13.1.1.1"));
    }

    [Fact]
    public void SingleHostEntryAdmitsThatHostOnly()
    {
        var registry = Registry("127.0.0.1");
        Assert.True(registry.IsHostAllowed("127.0.0.1"));
        Assert.True(registry.IsHostAllowed(" 127.0.0.1 "), "المسافةُ الزائدةُ ليست مضيفاً آخر");
        Assert.False(registry.IsHostAllowed("127.0.0.2"));
        // عنوانٌ فارغٌ في بطاقةٍ لا يُسمَعُ به أحدٌ، لكنَّ القائمةَ مضبوطةٌ فنحن نعلمُ ذلك.
        Assert.False(registry.IsHostAllowed(""));
    }

    [Fact]
    public void CidrEntryAdmitsWhateverFallsInsideIt()
    {
        var registry = Registry("10.50.0.0/24 13.1.1.1");
        Assert.True(registry.IsHostAllowed("10.50.0.77"));
        Assert.True(registry.IsHostAllowed("13.1.1.1"));
        Assert.False(registry.IsHostAllowed("10.50.1.77"), "بادئةُ /24 لا تسعُ الشبكةَ التالية");
        Assert.False(registry.IsHostAllowed("bras-01.sham.net"), "اسمُ مضيفٍ لا يقارنُ بادئةً");
    }

    [Fact]
    public void SeparatorsTolerateHowEnvFilesAreWritten()
    {
        var registry = Registry("10.0.0.1, 10.0.0.2; 10.0.0.3\t10.0.0.4");
        Assert.Equal(4, registry.AllowedClients.Count);
        Assert.All(new[] { "10.0.0.1", "10.0.0.2", "10.0.0.3", "10.0.0.4" },
            host => Assert.True(registry.IsHostAllowed(host)));
    }

    [Fact]
    public void AddressFamilyMismatchNeverMatchesAcrossIt()
    {
        var registry = Registry("fd00::/8");
        Assert.True(registry.IsHostAllowed("fd00::5"));
        Assert.False(registry.IsHostAllowed("10.0.0.1"), "شبكةٌ IPv6 لا تسعُ عنواناً IPv4");
    }

    [Fact]
    public void ReadClientsIsOffUntilTheEnvSaysYes()
    {
        // الحزمةُ تولّدُ clients.conf وتضعُ read_clients=no؛ لو قرأناها خطأً كـ «نعم»
        // لأخبرتِ المشغّلَ أن سطرَهُ نافذٌ وهو ليس كذلك.
        Assert.False(Registry("127.0.0.1").ReadClientsFromNas);
        Assert.False(Registry("127.0.0.1", "no").ReadClientsFromNas);
        Assert.True(Registry("127.0.0.1", "yes").ReadClientsFromNas);
        Assert.True(Registry("127.0.0.1", "YES").ReadClientsFromNas);
        Assert.True(Registry("127.0.0.1", " true ").ReadClientsFromNas);
    }

    [Fact]
    public void NoGlobalSecretMeansNothingToCompareAgainst()
    {
        Assert.False(Registry("127.0.0.1").HasGlobalSecret);
    }
}
