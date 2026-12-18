using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بطاقةُ الراوترِ تخضرُّ وهو لا يسألُ الراديوسَ: المنصَّةُ تكتبُ في radcheck، والـ PPPoE
/// يصادقُ من أسرارِ PPP المحليَّةِ فلا يرى FreeRADIUS طلباً واحدًا. الفحصُ كانَ يقرأُ
/// الهويةَ والإصدارَ وحدَهما، فيقضيَ المشغّلُ مساءً كاملًا بينَ الحاويةِ والراوترِ والخللُ
/// سطرٌ في `/ppp aaa`. الدليلُ راوترٌ وهميٌّ على حلقةِ العودةِ يردُّ بجملِ RouterOS الحقيقية،
/// والقراءةُ لا تكتبُ فيهِ شيئاً.
/// </summary>
public sealed class RouterRadiusReadinessTests
{
    private sealed class FakeRouter : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _accept;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();

        public bool UseRadius { get; set; }
        public bool Accounting { get; set; } = true;
        public bool IncomingAccept { get; set; } = true;
        public string RadiusServices { get; set; } = "ppp,login";
        public bool RefuseRadiusReads { get; set; }

        /// <summary>
        /// خادمُ HotSpotٍ حيٌّ على الواجهةِ: بدلا عنهُ لا صفحةَ دخولٍ أصلاً، فلا سبيلَ
        /// للسؤالِ عن الراديوسِ من أيِّ بروفايلٍ.
        /// </summary>
        public bool HotSpotEnabled { get; set; }
        public string HotSpotProfile { get; set; } = "hs-lab";
        public bool ProfileUseRadius { get; set; } = true;
        public bool ProfileAccounting { get; set; } = true;

        public IEnumerable<string> Commands => _commands;
        public int Port { get; }

        public FakeRouter()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _accept = Task.Run(PumpAsync);
        }

        private async Task PumpAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync();
                }
                catch
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var ct = CancellationToken.None;

                while (true)
                {
                    List<string> sentence;
                    try
                    {
                        sentence = await RouterOsWire.ReadSentenceAsync(stream, ct);
                    }
                    catch
                    {
                        return;
                    }

                    if (sentence.Count == 0) return;

                    var verb = sentence[0];
                    _commands.Enqueue(string.Join(" ", sentence));

                    if (verb == "/login")
                    {
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/system/identity/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*1", "=name=HAM_Radius_Proof");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/system/resource/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*1", "=version=7.25.2", "=board-name=RB5009UPr+S+");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (RefuseRadiusReads)
                    {
                        await Send(stream, ct, "!trap", "=message=no permission to read this menu");
                        continue;
                    }

                    if (verb == "/ppp/aaa/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*1",
                            $"=use-radius={(UseRadius ? "yes" : "no")}",
                            $"=accounting={(Accounting ? "yes" : "no")}",
                            "=interim-update=60s");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/radius/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*3", "=service=" + RadiusServices,
                            "=address=13.1.1.5", "=authentication-port=1812");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/radius/incoming/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*1",
                            $"=accept={(IncomingAccept ? "yes" : "no")}", "=port=1700");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ip/hotspot/print")
                    {
                        if (HotSpotEnabled)
                            await Send(stream, ct, "!re", "=.id=*1", "=interface=bridge-lab",
                                $"=profile={HotSpotProfile}", "=disabled=no");

                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ip/hotspot/profile/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*2", $"=name={HotSpotProfile}",
                            $"=use-radius={(ProfileUseRadius ? "yes" : "no")}",
                            $"=accounting={(ProfileAccounting ? "yes" : "no")}",
                            "=split-user-domain=@sham.net");

                        // بروفايلٌ لا يسندهُ أيُّ خادمٍ حيٍّ: لا يُسألُ عنهُ ولا يُلامُ على حالِهِ.
                        await Send(stream, ct, "!re", "=.id=*3", "=name=hs-idle",
                            "=use-radius=no", "=accounting=no");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    await Send(stream, ct, "!done");
                }
            }
        }

        private static async Task Send(Stream stream, CancellationToken ct, params string[] words)
            => await RouterOsWire.WriteSentenceAsync(stream, words, ct);

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                await _accept;
            }
            catch
            {
                /* إغلاقُ المنصّةِ مُتوقَّعٌ */
            }
        }
    }

    private static (MikroTikService Service, FakeRouter Router) Router(
        bool useRadius = true, bool accounting = true, bool incomingAccept = true,
        string radiusServices = "ppp,login", bool refuseReads = false, int coaPort = 0)
    {
        var router = new FakeRouter
        {
            UseRadius = useRadius,
            Accounting = accounting,
            IncomingAccept = incomingAccept,
            RadiusServices = radiusServices,
            RefuseRadiusReads = refuseReads
        };

        var values = new Dictionary<string, string?>
        {
            ["MikroTik:Enabled"] = "true",
            ["MikroTik:Timeout"] = "4000",
            ["MikroTik:ConnectTimeout"] = "2000",
            ["MikroTik:Attempts"] = "1",
            ["MikroTik:FailThreshold"] = "50",
        };
        if (coaPort > 0) values["RadiusServer:CoAPort"] = coaPort.ToString();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var service = new MikroTikService(
            configuration,
            NullLogger<MikroTikService>.Instance,
            null!,
            new MemoryCache(new MemoryCacheOptions()),
            new RouterCircuitBreaker(configuration, NullLogger<RouterCircuitBreaker>.Instance));

        return (service, router);
    }

    /// <summary>null تعني «لا بطاقةَ»: الفحصُ يسألُ الراوترَ عن خدمتِهِ بدلَ أن يفترضَها.</summary>
    private static async Task<MikroTikProbeResult> Probe(
        MikroTikService service, FakeRouter router, string? serverMode = "PPPoE")
        => await service.TestConnectionAsync(new MikroTikDevice
        {
            Name = "proof-router",
            IpAddress = "127.0.0.1",
            ApiPort = router.Port,
            Username = "proof",
            Password = "proof-only",
            ServerMode = serverMode!
        });

    [Fact]
    public async Task ReadyRouter_ProducesNoWarnings_AndWritesNothing()
    {
        var (service, router) = Router();
        await using (router)
        {
            var probe = await Probe(service, router);

            Assert.NotNull(probe.Identity);
            Assert.Empty(probe.RadiusWarnings);
            // قراءةٌ خالصة: لا يجوزُ أن يتحوّلَ الفحصُ إلى ضبطٍ للراوترِ بيدِ من يضغطُ «فحص» فقط.
            Assert.DoesNotContain(router.Commands, c =>
                OrdinalText.In("set", c) || OrdinalText.In("add", c) || OrdinalText.In("remove", c) || OrdinalText.In("enable", c) || OrdinalText.In("disable", c));
        }
    }

    [Fact]
    public async Task UseRadiusOff_IsNamed_AsTheReasonPppoeNeverReachesRadius()
    {
        var (service, router) = Router(useRadius: false);
        await using (router)
        {
            var probe = await Probe(service, router);

            Assert.Contains(probe.RadiusWarnings, w => OrdinalText.In("use-radius=yes", w));
        }
    }

    [Fact]
    public async Task AccountingOff_IsNamed_SoRadacctStaysEmpty()
    {
        var (service, router) = Router(accounting: false);
        await using (router)
        {
            var probe = await Probe(service, router);

            Assert.Contains(probe.RadiusWarnings, w => OrdinalText.In("accounting=yes", w));
        }
    }

    [Fact]
    public async Task RadiusServerWithoutPppService_IsNamed()
    {
        // خادمٌ في /radius بـ service=login وحدها: المنفذُ حيٌّ والـ PPPoE لا يسألُهُ.
        var (service, router) = Router(radiusServices: "login");
        await using (router)
        {
            var probe = await Probe(service, router);

            Assert.Contains(probe.RadiusWarnings, w => OrdinalText.In("service=ppp", w));
        }
    }

    [Fact]
    public async Task IncomingRefused_IsNamed_WithThePortThePlatformActuallySendsTo()
    {
        var (service, router) = Router(incomingAccept: false, coaPort: 18123);
        await using (router)
        {
            var probe = await Probe(service, router);

            // لا رقمَ مسمَّرٌ في الرسالةِ: الراوترُ لا يسمعُ على 3799 ما لم تكنِ المنصَّةُ ترسلُ إليهِ.
            Assert.Contains(probe.RadiusWarnings, w => OrdinalText.In("accept=yes", w) && OrdinalText.In("18123", w));
        }
    }

    [Fact]
    public async Task UnreadableSettings_AreNotSilence()
    {
        // «لم تُقرأ» لا تُلبَسُ لبوسَ «سليمٌ»: null تعني أنَّ الحكمَ مستحيلٌ.
        var (service, router) = Router(refuseReads: true);
        await using (router)
        {
            var probe = await Probe(service, router);

            Assert.Null(probe.RadiusWarnings);
            Assert.NotNull(probe.Identity);
        }
    }

    [Fact]
    public async Task HotSpotCard_IsSilentWhenProfilesAreRight_AndNeverReadsPppAaa()
    {
        // راوترُ HotSpotٍ لا أسطرَ `/ppp aaa` فيه: من قاسَهُ بها قالَ «سليمٌ» أو «لم تُقرأْ»
        // وهو لا يقدّمُ PPPoE أصلاً. الحكمُ هنا في البروفايلِ المرتبطِ بخادمٍ حيٍّ.
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = true;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.Empty(probe.RadiusWarnings);
            Assert.DoesNotContain(router.Commands, c => c.StartsWith("/ppp/aaa", StringComparison.Ordinal));
            Assert.DoesNotContain(router.Commands, c =>
                OrdinalText.In("set", c) || OrdinalText.In("add", c) || OrdinalText.In("remove", c) ||
                OrdinalText.In("enable", c) || OrdinalText.In("disable", c));
        }
    }

    [Fact]
    public async Task HotSpotProfileWithoutRadius_NamesTheProfile_AndTheCommandThatFixesIt()
    {
        // «لا يصلُ إلى الخادمِ طلبٌ» لا تُرى في الشاشةِ: أسماءُ البروفايلاتِ هي الدليلُ،
        // وإلا قضّى المشغّلُ ليلتَهُ بينَ radpostauth الفارغِ والراوترِ.
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = true;
        router.ProfileUseRadius = false;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.Contains(probe.RadiusWarnings, w =>
                w.Contains("use-radius=yes", StringComparison.Ordinal)
                && w.Contains("/ip hotspot profile set", StringComparison.Ordinal)
                && w.Contains(router.HotSpotProfile, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task HotSpotProfileWithoutAccounting_NamesIt_AsTheReasonRadacctStaysEmpty()
    {
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = true;
        router.ProfileAccounting = false;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.Contains(probe.RadiusWarnings, w =>
                w.Contains("accounting=yes", StringComparison.Ordinal)
                && w.Contains(router.HotSpotProfile, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task IdleHotSpotProfile_IsNotBlamed_WhenNoServerUsesIt()
    {
        // hsprof1 الافتراضيُّ بلا خادمٍ يحملُهُ زينةٌ في كلِّ راوترٍ: تحذيرٌ منهُ يعني
        // شاشةً صفراءَ دائماً لا عملَ وراءَها.
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = true;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.DoesNotContain(probe.RadiusWarnings, w => w.Contains("hs-idle", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task HotSpotRadiusServerWithoutHotspotService_IsNamed()
    {
        // خادمٌ في `/radius` بـ service=ppp وحدها: المنفذُ حيٌّ والـ HotSpot لا يسألُهُ،
        // فتبقى البطاقةُ خضراءَ على راوترٍ لا يرسلُ طلباً واحداً.
        var (service, router) = Router(radiusServices: "ppp,login");
        router.HotSpotEnabled = true;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.Contains(probe.RadiusWarnings, w => w.Contains("service=hotspot", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task NoLiveHotSpotServer_IsNamed_AsTheReasonNobodyIsAsked()
    {
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = false;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: "HotSpot");

            Assert.Contains(probe.RadiusWarnings, w => w.Contains("لا خادم HotSpot", StringComparison.Ordinal));
            // رسالةٌ واحدةٌ لا قائمةُ لومٍ: لا بروفايلَ يصادقُ على أحدٍ حينَ لا خادمَ.
            Assert.DoesNotContain(probe.RadiusWarnings, w => w.Contains("hs-idle", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AddressProbe_AsksTheRouterWhichServiceItServes()
    {
        // صندوقُ «افحص عنواناً» لا بطاقةَ تحتهُ: لا يعرفُ أحدٌ النمطَ، فالراوترُ نفسُهُ
        // يُخبِرُ من `/ip hotspot` قبلَ أن يُحكمَ على جداولَ لا تخصُّهُ.
        var (service, router) = Router(radiusServices: "hotspot,login");
        router.HotSpotEnabled = true;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: null);

            Assert.Empty(probe.RadiusWarnings);
            Assert.Contains(router.Commands, c => c.StartsWith("/ip/hotspot/print", StringComparison.Ordinal));
            Assert.DoesNotContain(router.Commands, c => c.StartsWith("/ppp/aaa", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AddressProbe_OnAnPppoeRouter_StillReadsPppAaa()
    {
        var (service, router) = Router();
        router.HotSpotEnabled = false;
        await using (router)
        {
            var probe = await Probe(service, router, serverMode: null);

            Assert.Contains(router.Commands, c => c.StartsWith("/ppp/aaa/print", StringComparison.Ordinal));
            Assert.DoesNotContain(router.Commands, c =>
                c.StartsWith("/ip/hotspot/profile", StringComparison.Ordinal));
        }
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ISPSystem.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("لم يُعثر على جذر المستودع");
    }

    private static string CodeOf(params string[] parts)
    {
        var path = Path.IsPathRooted(parts[0])
            ? parts[0]
            : Path.Combine(RepositoryRoot(), Path.Combine(parts));
        return Regex.Replace(File.ReadAllText(path), @"//.*", "");
    }

    [Fact]
    public void EveryProbeEndpointPassesTheReadinessItRead()
    {
        // شاشةُ «افحص عنواناً» قالت «متصلٌ بـ X» وحدها: التحيَّةُ قرأتِ الجاهزيَّةَ في الخدمةِ
        // ونقطةُ الـ API اسَتْقطَتِ الحقولَ واحداً واحداً فألقتْ بها — وهو الصمتُ الذي بدأتْ بهِ الجولة.
        var offenders = Directory
            .GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(RepositoryRoot(), "DTOs"), "*.cs"))
            .Where(f => CodeOf(f).Contains("probe.Identity", StringComparison.Ordinal))
            .Where(f => !CodeOf(f).Contains("probe.RadiusWarnings", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void BothMikroTikScreensShowTheReadiness()
    {
        // الشاشتانِ تسألانِ الراوترَ حيّاً: إحداهما بطاقةٌ مسجَّلةٌ والأخرى صندوقٌ في الكرتونةِ،
        // والثانيةُ أشدُّ حاجةً لأنَّ صاحبَها لم يرَ هذا الجهازَ قطّ.
        var devices = CodeOf("frontend", "src", "pages", "MikroTikDevices.tsx");
        var discovery = CodeOf("frontend", "src", "pages", "MikroTikDiscovery.tsx");

        Assert.Contains("radiusWarnings", devices, StringComparison.Ordinal);
        Assert.Contains("radiusWarnings", discovery, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadinessNote_IsSilentOnlyWhenTheRouterIsReady()
    {
        // السطرُ في سجلِّ التدقيقِ لا يُكتَبُ إلا لخبرٍ: سلامةٌ تعني صمتاً، ولا قراءةٍ
        // تعني «لا حكمَ»، وأسبابٌ تعني أسماءَها كما قرأناها من الجهازِ لا كما نظنُّ.
        Assert.Null(MikroTikService.DescribeRadiusReadiness(new List<string>()));
        Assert.Contains("لا حكمَ", MikroTikService.DescribeRadiusReadiness(null), StringComparison.Ordinal);

        var note = MikroTikService.DescribeRadiusReadiness(new List<string>
        {
            "PPPoE لا يسأل RADIUS: نفّذ /ppp aaa set use-radius=yes",
            "الراوتر لا يقبل رسائل الفصل الواردة"
        });

        Assert.Contains("use-radius=yes", note, StringComparison.Ordinal);
        Assert.Contains("رسائل الفصل", note, StringComparison.Ordinal);
    }

    [Fact]
    public void BothCheckPathsRecordTheVerdictInTheLog()
    {
        // الشاشةُ تُغلَقُ والسجلُّ يبقى: من فتحَ صفحةَ التدقيقِ مساءً يجبُ أن يجدَ
        // «متصلٌ لكنه لا يسألُ الراديوسَ»، لا صمتاً بلونٍ أخضرَ.
        var devices = CodeOf("Services", "MikroTikDeviceService.cs");
        var discovery = CodeOf("Services", "MikroTikDiscoveryService.cs");

        Assert.Contains("DescribeRadiusReadiness", devices, StringComparison.Ordinal);
        Assert.Contains("DescribeRadiusReadiness", discovery, StringComparison.Ordinal);
    }
}
