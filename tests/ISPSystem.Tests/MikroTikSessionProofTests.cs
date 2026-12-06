using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// تعطيلُ سِرِّ PPP وتغييرُ بروفايلِه كتابةٌ في جدولٍ لا في اتصالٍ قائمٍ: مايكروتيك يُبقي
/// الجلسةَ حيّةً حتى يُقطَعَ صاحبُها. كانَ الفصلُ يُنادى داخل الدالتينِ ورَدُّهُ يُرمى،
/// فتقولُ الشاشةُ «تمَّ» والمشترِكُ داخلٌ أو على سقفِهِ القديمِ. الدليلُ راوترٌ وهميٌّ
/// على حلقةِ العودةِ يتكلّمُ بروتوكولَ API الحقيقيَ بجملٍ كاملةٍ.
/// </summary>
public sealed class MikroTikSessionProofTests
{
    private const string User = "proof@sham.net";

    private sealed class FakeRouter : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _accept;

        public bool SessionAlive { get; set; }
        public bool RemoveFails { get; set; }
        public bool PrintFails { get; set; }

        /// <summary>راوترٌ يقدّمُ HotSpot: لا سطورَ PPPoEَ حيّةً فيهِ إطلاقاً.</summary>
        public bool HotSpot { get; set; }
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _commands = new();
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

                    if (verb == "/ppp/secret/print")
                    {
                        await Send(stream, ct, "!re", "=.id=*1");
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ppp/active/print")
                    {
                        if (PrintFails)
                        {
                            await Send(stream, ct, "!trap", "=message=not running");
                            continue;
                        }

                        // راوترُ HotSpotٍ لا يقدّمُ PPPoE أصلاً: سطورٌ فارغةٌ هنا هي
                        // الاختبارُ — فمن قرأَ هذهِ القائمةَ قالَ «لا جلسةَ» تهرّباً.
                        if (SessionAlive && !HotSpot)
                            await Send(stream, ct, "!re", $"=name={User}", "=.id=*5");

                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ip/hotspot/active/print")
                    {
                        if (PrintFails)
                        {
                            await Send(stream, ct, "!trap", "=message=not running");
                            continue;
                        }

                        var wanted = sentence
                            .FirstOrDefault(w => w.StartsWith("?username=", StringComparison.Ordinal))
                            ?.Substring("?username=".Length);

                        if (SessionAlive && (wanted == null || wanted == User))
                            await Send(stream, ct, "!re", $"=username={User}",
                                "=address=13.1.1.60", "=mac-address=F4:1E:57:7A:00:01", "=service=hotspot", "=.id=*7");

                        // آلَةٌ ارتبطتْ بالواي‑فاي ولم تدخلْ: سطرٌ بلا اسمٍ، كما يردُّهُ الراوترُ حقاً.
                        if (wanted == null)
                            await Send(stream, ct, "!re", "=address=13.1.1.61",
                                "=mac-address=F4:1E:57:7A:00:02", "=service=hotspot", "=.id=*8");

                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ip/hotspot/active/remove")
                    {
                        if (RemoveFails)
                        {
                            await Send(stream, ct, "!trap", "=message=no such entry");
                            continue;
                        }

                        SessionAlive = false;
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    if (verb == "/ppp/active/remove")
                    {
                        if (RemoveFails || HotSpot)
                        {
                            // لا سطرَ PPPoEٍ على راوترِ HotSpotٍ يُزالةُ منه: لا «لا جلسةَ».
                            await Send(stream, ct, "!trap", "=message=no such entry");
                            continue;
                        }

                        SessionAlive = false;
                        await Send(stream, ct, "!done");
                        continue;
                    }

                    // /ppp/secret/disable و /ppp/secret/set: القبولُ الصافيُ هو الافتراضُ.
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

    private static (MikroTikService Service, FakeRouter Router) ConnectedRouter(
        bool sessionAlive, bool removeFails = false, bool printFails = false, string serverMode = "PPPoE")
    {
        var router = new FakeRouter
        {
            SessionAlive = sessionAlive,
            RemoveFails = removeFails,
            PrintFails = printFails,
            HotSpot = serverMode == "HotSpot"
        };

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MikroTik:Enabled"] = "true",
            ["MikroTik:Ip"] = "127.0.0.1",
            ["MikroTik:User"] = "proof",
            ["MikroTik:Pass"] = "proof-only",
            ["MikroTik:ApiPort"] = router.Port.ToString(),
            ["MikroTik:Timeout"] = "4000",
            ["MikroTik:ConnectTimeout"] = "2000",
            ["MikroTik:Attempts"] = "1",
            ["MikroTik:FailThreshold"] = "50",
            ["MikroTik:ServerMode"] = serverMode,
        }).Build();

        var service = new MikroTikService(
            configuration,
            NullLogger<MikroTikService>.Instance,
            null!,
            new MemoryCache(new MemoryCacheOptions()),
            new RouterCircuitBreaker(configuration, NullLogger<RouterCircuitBreaker>.Instance));

        return (service, router);
    }

    [Fact]
    public async Task Disable_SaysDropped_OnlyWhenTheLiveSessionWasActuallyRemoved()
    {
        var (service, router) = ConnectedRouter(sessionAlive: true);
        await using (router)
        {
            var (applied, session) = await service.DisablePppUser(User);

            Assert.True(applied);
            Assert.Equal(PppSessionState.Dropped, session);
            Assert.Contains("/ppp/active/remove =.id=*5", router.Commands);
        }
    }

    [Fact]
    public async Task Disable_SaysSurvived_WhenTheRouterRefusesTheRemove()
    {
        // هذه هي الحالةُ التي كانَ يبتلعُها الصمتُ: السِرُّ معطَّلٌ والعميلُ داخلَ الشبكةِ.
        var (service, router) = ConnectedRouter(sessionAlive: true, removeFails: true);
        await using (router)
        {
            var (applied, session) = await service.DisablePppUser(User);

            Assert.True(applied);
            Assert.Equal(PppSessionState.Survived, session);
        }
    }

    [Fact]
    public async Task Disable_SaysNone_WhenThereWasNoSessionToDrop()
    {
        var (service, router) = ConnectedRouter(sessionAlive: false);
        await using (router)
        {
            var (applied, session) = await service.DisablePppUser(User);

            Assert.True(applied);
            Assert.Equal(PppSessionState.None, session);
            Assert.DoesNotContain(router.Commands, c => c.StartsWith("/ppp/active/remove"));
        }
    }

    [Fact]
    public async Task Disable_SaysUnknown_WhenTheSessionTableCouldNotBeRead()
    {
        // «لم تُقرَأْ» ليست «لا جلسةً»: لا يجوزُ أن يتحوّلَ عطلُ القراءةِ إلى طمأنةٍ.
        var (service, router) = ConnectedRouter(sessionAlive: true, printFails: true);
        await using (router)
        {
            var (applied, session) = await service.DisablePppUser(User);

            Assert.True(applied);
            Assert.Equal(PppSessionState.Unknown, session);
        }
    }

    [Fact]
    public async Task Speed_ReportsTheSessionIt_LeftBehind()
    {
        var (service, alive) = ConnectedRouter(sessionAlive: true);
        await using (alive)
        {
            var (applied, session) = await service.UpdateUserSpeed(User, "50M", null);
            Assert.True(applied);
            Assert.Equal(PppSessionState.Dropped, session);
        }

        var (service2, offline) = ConnectedRouter(sessionAlive: true, removeFails: true);
        await using (offline)
        {
            var (applied, session) = await service2.UpdateUserSpeed(User, "50M", null);
            Assert.True(applied);
            Assert.Equal(PppSessionState.Survived, session);
        }
    }

    [Fact]
    public async Task Kick_ReportsFalse_WhenTheRemoveIsRefused()
    {
        // عاقدُ الاختبارِ القديمُ: لم يعدَ الفصلُ يردُّ صواباً على جلسةٍ بقيتْ.
        var (service, router) = ConnectedRouter(sessionAlive: true, removeFails: true);
        await using (router)
        {
            Assert.False(await service.KickActiveUser(User));
            Assert.Equal(PppSessionState.Survived, await service.KickActiveUserAndCheck(User));
        }
    }

    [Fact]
    public async Task HotSpot_Kick_Drops_FromTheHotSpotTable_NotFromPpp()
    {
        // راوترُ الـ HotSpot لا سطرَ PPPoE فيه إطلاقاً: من قرأَ `/ppp active` قالَ
        // «لا جلسةَ» وتركُ داخلَ الشبكةِ. الفصلُ يجبُ أن يمرَّ بقائمةِ الجلساتِ الصحيحةِ.
        var (service, router) = ConnectedRouter(sessionAlive: true, serverMode: "HotSpot");
        await using (router)
        {
            // دعوةٌ واحدةٌ: بعدَ أولِ فصلٍ لا جلسةَ تُقرَأُ مرةً ثانيةً، فقياسُ الحالةِ
            // يكونُ على أولِ محاولةٍ لا على ثانيةٍ تُعيدُ «لا جلسةَ» وتُوهمُ بالفشلِ.
            Assert.Equal(PppSessionState.Dropped, await service.KickActiveUserAndCheck(User));

            Assert.Contains("/ip/hotspot/active/remove =.id=*7", router.Commands);
            Assert.DoesNotContain(router.Commands, c => c.StartsWith("/ppp/active", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task HotSpot_Kick_ReportsSurvived_WhenTheRouterRefusesTheRemove()
    {
        var (service, router) = ConnectedRouter(sessionAlive: true, removeFails: true, serverMode: "HotSpot");
        await using (router)
        {
            Assert.False(await service.KickActiveUser(User));
            Assert.Equal(PppSessionState.Survived, await service.KickActiveUserAndCheck(User));
        }
    }

    [Fact]
    public async Task HotSpot_Sessions_ListOnlyStationsThatActuallyLoggedIn()
    {
        // سطرُ `/ip hotspot active` بلا اسمٍ مستخدمٍ آلَةٌ ارتبطتْ ولم تدخلْ: عدُّها مشتركاً
        // يملأُ الشاشةَ أسطراً فارغةً ويُنسَبُ إليها فصلٌ لا معنى لهُ.
        var (service, router) = ConnectedRouter(sessionAlive: true, serverMode: "HotSpot");
        await using (router)
        {
            var users = await service.GetActiveUsers();

            var only = Assert.Single(users);
            Assert.Equal(User, only.Name);
            Assert.Equal("F4:1E:57:7A:00:01", only.CallerId);
        }
    }

    [Fact]
    public async Task Pppoe_Card_NeverTouchesTheHotSpotTables()
    {
        // النمطُ المعلومُ لا يُستَنطَقُ من الراوترِ: البطاقةُ تقولُ أيُّ قائمةٍ تُقرأُ،
        // فلو تسرّبَ قراءةُ HotSpot إلى بطاقةِ PPPoE لأصبحَ الفصلُ مزدوجاً على جهازٍ لا يملكُه.
        var (service, router) = ConnectedRouter(sessionAlive: true);
        await using (router)
        {
            Assert.True(await service.KickActiveUser(User));
            Assert.Contains("/ppp/active/remove =.id=*5", router.Commands);
            Assert.DoesNotContain(router.Commands, c => c.Contains("/ip/hotspot", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Messages_NeverPromiseExit_WhileTheSessionIsStillUp()
    {
        // العبارةُ التي يقرؤها العاملُ هي الدليلُ الأخيرُ: «تمَّ» بلا ذكرِ الجلسةِ كذبٌ.
        // الرموزُ مكتوبةٌ بنقاطِ الترميزِ لا بالحروفِ: لا يتعلّقُ الفحصُ بترميزِ الملفِ.
        const string DroppedWord = "\u0641\u064F\u0635\u0644\u062A";        // فُصلت
        const string AliveWord = "\u0642\u0627\u0626\u0645\u0629";           // قائمة
        const string SuccessClaim = "\u0628\u0646\u062C\u0627\u062D";        // بنجاح
        const string OldRate = "\u0627\u0644\u0642\u062F\u064A\u0645\u0629";  // القديمة

        Has(DroppedWord, MikroTikController.DisableMessage(User, PppSessionState.Dropped));

        var survived = MikroTikController.DisableMessage(User, PppSessionState.Survived);
        Has(AliveWord, survived);
        Hasnt(SuccessClaim, survived);

        Hasnt(SuccessClaim, MikroTikController.DisableMessage(User, PppSessionState.Unknown));

        var speedKept = MikroTikController.SpeedMessage(User, "50M", PppSessionState.Survived);
        Has(OldRate, speedKept);
        Hasnt("50M \u2014", speedKept);
    }

    [Fact]
    public void ScreenSentence_NamesTheLiveSession_AcrossTheClientCard()
    {
        // شاشةُ المشتركينَ تقرأُ هذه الجملةَ بعدَ كتابةِ الحدِّ أو التوقفي: كانتْ
        // «sessionKicked=false» تُترَجَمُ «لا جلسةَ» وهي ثلاثُ حالاتٍ مختلفةٍ.
        const string StillUp = "\u0628\u0627\u0642\u064a\u0629";              // باقية
        const string NotCut = "\u0644\u0645 \u062a\u064f\u0641\u0635\u0644";   // لم تُفصل
        const string NoSession = "\u0644\u0627 \u062c\u0644\u0633\u0629";      // لا جلسة
        const string Unread = "\u0644\u0645 \u062a\u064f\u0642\u0631\u064e\u0623";   // لم تُقرَأ
        const string BlankSuccess = "\u062a\u0645\u0651";                     // تمَّ

        Has(StillUp, ClientsController.SessionClause(PppSessionState.Survived));
        Has(NotCut, ClientsController.SessionClause(PppSessionState.Survived));
        Hasnt(BlankSuccess, ClientsController.SessionClause(PppSessionState.Survived));

        Has(NoSession, ClientsController.SessionClause(PppSessionState.None));
        Has(Unread, ClientsController.SessionClause(PppSessionState.Unknown));
        Hasnt(Unread, ClientsController.SessionClause(PppSessionState.Dropped));
    }

    [Fact]
    public void CoaSentence_NamesTheSilentRouter_NotTheSentPacket()
    {
        // شاشتا البرجِ والمشتركِ ٣٦٠ تقرأُ هاتينِ الجملتَينِ: «أُرسلَ الطلبُ» نجاحٌ
        // فقط حينَ ردَّ الراوترُ، و«٠ من ٢» ليستْ «فُصلَ».
        Has("لا سامعَ", DeviceControlService.CoaSentence(User,
            new List<CoaResult> { new() { Host = "127.0.0.1", Responded = false } }, radacctClosed: true));
        Hasnt("أكدَ", DeviceControlService.CoaSentence(User,
            new List<CoaResult> { new() { Host = "127.0.0.1", Responded = false } }, radacctClosed: true));

        var acked = DeviceControlService.CoaSentence(User,
            new List<CoaResult>
            {
                new() { Host = "127.0.0.1", Responded = true, Acknowledged = true },
                new() { Host = "127.0.0.2", Responded = true, Acknowledged = true },
            }, radacctClosed: true);
        Has("كلُّ راوترٍ", acked);
        Hasnt("ولا سامعَ", acked);

        var half = DeviceControlService.CoaSentence(User,
            new List<CoaResult>
            {
                new() { Host = "127.0.0.1", Responded = true, Acknowledged = true },
                new() { Host = "127.0.0.2", Responded = false },
            }, radacctClosed: true);
        Has("صامتٌ", half);

        Has("radacct", DeviceControlService.CoaSentence(User,
            new List<CoaResult> { new() { Host = "127.0.0.1", Responded = true, Acknowledged = true } },
            radacctClosed: false));
    }

    [Fact]
    public void SpeedSentence_KeepsTheOldCeiling_WhenTheSessionSurvivedTheWrite()
    {
        // «تم تغيير السرعة» كانتِ الجملةَ العلويّةَ في الـ API ولو بقيَتِ الجلسةُ:
        // الحدُّ يُكتَبُ والفاعلُ هو القطعُ، فالجملةُ تسمّي الاثنينِ.
        var survived = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: true,
            rateWritten: true, PppSessionState.Survived, new List<CoaResult>(), applyNow: false, radacctClosed: true);
        Has("باقيةٌ", survived);
        Hasnt("\u062a\u0645\u0651", survived);   // تمَّ

        var unwritten = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: false,
            rateWritten: false, PppSessionState.None, new List<CoaResult>(), applyNow: true, radacctClosed: true);
        Has("لم يُكتَبْ", unwritten);
        Hasnt("كُتِبَ حدُّ", unwritten);

        var dropped = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: true,
            rateWritten: true, PppSessionState.Dropped,
            new List<CoaResult> { new() { Host = "127.0.0.1", Responded = true, Acknowledged = true } },
            applyNow: true, radacctClosed: true);
        Has("فُصلتِ الجلسةُ", dropped);
        Hasnt("باقيةٌ", dropped);
    }

    [Fact]
    public void SpeedSentence_NamesTheCeilingThatWasWritten_WhenOnlyRadiusHoldsIt()
    {
        // مع «use-radius=yes» لا سِرَّ في /ppp secret تُكتَبُ إليهِ، فالسقفُ كلُّهُ في
        // radreply. كانَ «لم يُكتَبْ في الراوترِ» يرمي الكتابةَ الصحيحةَ في سلّةِ الفشلِ،
        // فيُعيدُ المشغّلُ طلبًا صارَ مُعلَناً ويحسبُ أنَّ أحداً لم يسمعْ.
        var radiusOnly = DeviceControlService.SpeedSentence(User, "50M", profileUpdated: false,
            rateWritten: true, PppSessionState.Dropped,
            new List<CoaResult> { new() { Host = "10.200.0.2", Responded = true, Acknowledged = true } },
            applyNow: true, radacctClosed: true);
        Has("كُتِبَ حدُّ", radiusOnly);
        Has("radreply", radiusOnly);
        Hasnt("لم يُكتَبْ", radiusOnly);

        // والاسمُ الذي لا يُقرَأُ رقماً يُسمَّى رفضُهُ: الكتابةُ على السِرِّ وحدَها لا
        // تسري على راوترٍ يسألُ RADIUSَ، فذاك السقفُ القديمُ هو الباقي.
        var rejectedRate = DeviceControlService.SpeedSentence(User, "باقة-ذهبية", profileUpdated: true,
            rateWritten: false, PppSessionState.None, new List<CoaResult>(),
            applyNow: false, radacctClosed: true);
        Has("رُفِضَتِ القيمةُ", rejectedRate);
    }

    // الفحصُ الثقافيُّ (وهو ما يفعلُهُ Assert.Contains مع النصوصِ) يُسقط الحركاتِ
    // في العربيةِ، فيُخبِرُ أنَّ «قائمةً» لا تحوي «قائمة» — كذبٌ في الاختبارِ لا في الشاشةِ.
    // المقارنةُ الترتيبيّةُ تسألُ عن الحروفِ كما هي، والرموزُ تُطبَعُ نقاطَ ترميزٍ عند الفشلِ.
    private static void Has(string needle, string haystack)
        => Assert.True(haystack.Contains(needle, StringComparison.Ordinal),
            $"غيابُ {Codepoints(needle)} عن {Codepoints(haystack)}");

    private static void Hasnt(string needle, string haystack)
        => Assert.False(haystack.Contains(needle, StringComparison.Ordinal),
            $"حضورُ {Codepoints(needle)} في {Codepoints(haystack)}");

    private static string Codepoints(string value)
        => string.Join(" ", value.Select(c => ((int)c).ToString("X4")));
}
