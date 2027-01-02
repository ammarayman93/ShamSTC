using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ الجلساتِ البائتةِ (#256 — البندُ 2.6).
    ///
    /// المقيسُ قبلَ الكتابةِ: 278 سطراً في radacct بلا acctstoptime يومَ 2026-12-21، و93
    /// حساباً بقيَ حدُّ الجلسةِ الواحدةِ محجوزاً اثنتي عشرةَ ليلةً لأنَّ Stop لم يصلْ قطُّ.
    /// الإصلاحُ اليدويُّ (233 سطراً) كشفَ الخطرَ المعاكسَ: UPDATE على اسمٍ يشطبُ وقتَ جلسةٍ
    /// حيّةٍ ويضعُ «غيرُ متصلٍ» أمامَ مشتركٍ يبحرُ الآنَ.
    ///
    /// لذلكَ تقيسُ هذهِ الملفاتُ اتجاهيِ الخطإِ لا اتجاهَ النصِّ: لا إغلاقَ بلا جوابٍ من
    /// العلبةِ، ولا إغلاقَ بلا صمتٍ، ولا إغلاقَ لغيرِ المفتاحِ، ولا دورةً تُغلِقُ الشبكةَ
    /// كلَّها. النصفُ الأخيرُ حواجزُ تقرأُ الشيفرةَ لأنَّ الخطأَ هناك لا يظهرُ اختباراً بل
    /// في قاعدةٍ محاسبيةٍ بعدَ شهرٍ.
    ///
    /// طبقةُ MySQL وحدَها في StaleSessionCloseMySqlTests.cs: الجردُ في qa/tier_census.py
    /// يُصنِّفُ الملفَ لا الصنفَ، فصفةُ سطرِ قاعدةٍ واحدٍ هنا كانت تنقلُ الأربعَ والأربعينَ
    /// حكمًا إلى طبقةِ القاعدةِ — أيْ أنَّ خطَّ الوحداتِ الأخضرَ لا يعني أنَّ قرارَ الإغلاقِ فُحصَ.
    /// </summary>
    public class StaleSessionTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 21, 12, 0, 0);
        private const int Quiet = StaleSessionPolicy.DefaultStaleMinutes;

        // ── أدواتُ الصنعِ ──────────────────────────────────────────────────────

        private static StaleSessionFacts Facts(
            bool known = true,
            bool answered = true,
            bool present = false,
            DateTime? started = null,
            DateTime? seen = null,
            DateTime? probed = null,
            bool noStart = false)
        {
            // «لم تُمرَّرْ» غيرُ «لا بدايةَ للسطرِ»: الاختبارُ الذي يريدُ عمودَ acctstarttime
            // فارغاً يطلبُ ذلكَ علناً، لأنَّ nullٍ وحدَها لا تُفرِّقُ بينَ مقصودٍ ومُهمَلٍ.
            var s = noStart ? (DateTime?)null : (started ?? Now.AddHours(-3));
            return new StaleSessionFacts
            {
                StartedAt = s,
                LastSeenAt = seen ?? s,
                RouterKnown = known,
                RouterAnswered = answered,
                PresentOnRouter = present,
                ProbedAt = probed ?? Now
            };
        }

        private static string Classify(StaleSessionFacts f) => StaleSessionPolicy.Classify(f, Now, Quiet);

        private static RadiusService.OpenRadacctRow Row(
            long id, string user = "u", string nas = "10.200.0.3", string ip = "10.10.10.5",
            DateTime? started = null, DateTime? updated = null, bool noStart = false)
            => new RadiusService.OpenRadacctRow
            {
                Id = id,
                Username = user,
                NasIp = nas,
                Ip = ip,
                StartedAt = noStart ? (DateTime?)null : (started ?? Now.AddHours(-3)),
                LastUpdate = noStart ? (DateTime?)null : (updated ?? Now.AddMinutes(-40))
            };

        private static NasPresenceAnswer Answer(
            string nas, bool known = true, bool answered = true,
            IEnumerable<string> names = null, IEnumerable<string> addresses = null,
            DateTime? probed = null, string error = null)
        {
            var a = new NasPresenceAnswer
            {
                NasIp = nas,
                RouterKnown = known,
                RouterName = known ? "HAM_ViLAT" : null,
                Queried = known,
                Answered = answered,
                ProbedAt = probed ?? Now,
                Error = error
            };
            foreach (var n in names ?? Enumerable.Empty<string>()) a.Names.Add(n);
            foreach (var x in addresses ?? Enumerable.Empty<string>()) a.Addresses.Add(x);
            return a;
        }

        private static Dictionary<string, NasPresenceAnswer> Answers(params NasPresenceAnswer[] answers)
        {
            var d = new Dictionary<string, NasPresenceAnswer>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in answers) d[a.NasIp] = a;
            return d;
        }

        private static Task<StaleSessionReport> Cycle(
            List<RadiusService.OpenRadacctRow> rows,
            Dictionary<string, NasPresenceAnswer> answers,
            bool apply,
            Func<long, Task<int>> close = null,
            int maxCloses = StaleSessionPolicy.DefaultMaxCloses,
            int staleMinutes = Quiet,
            int alertAt = StaleSessionPolicy.DefaultAlertAt,
            string cause = null,
            bool mikroTikEnabled = true,
            ILogger logger = null)
            => StaleSessionService.RunAsync(rows, answers, apply, close, 300, maxCloses,
                staleMinutes, Now, CancellationToken.None, logger, mikroTikEnabled, alertAt, cause);

        // ── الحكمُ: الصمتُ مرشَّحٌ، والراوترُ هو الدليلُ ──────────────────────

        [Fact]
        public void SilenceWithoutAnAnswerIsIgnoranceNotAGhost()
        {
            // هذا هو بيتُ القصيدِ: سطرٌ صامتٌ لم تُجِبْ عليهِ العلبةُ جهلُنا، لا انقطاعُ
            // مشتركٍ. لو صارَ الحكمُ على الصمتِ وحدِهِ لأغلَقَتِ الحلقةُ كلَّ سطرٍ في أولِ
            // نفقٍ ساقطٍ.
            var f = Facts(answered: false);
            Assert.Equal(StaleSessionPolicy.Unproven, Classify(f));
            Assert.Equal(StaleSessionPolicy.RepairNone, StaleSessionPolicy.RepairFor(StaleSessionPolicy.Unproven));
            Assert.False(StaleSessionPolicy.IsCritical(StaleSessionPolicy.Unproven));
        }

        [Fact]
        public void AbsentRowWithSilenceBeyondTheDeadlineIsTheOnlyGhost()
        {
            var f = Facts();
            Assert.Equal(StaleSessionPolicy.Ghost, Classify(f));
            Assert.Equal(StaleSessionPolicy.RepairClose, StaleSessionPolicy.RepairFor(StaleSessionPolicy.Ghost));
            Assert.True(StaleSessionPolicy.IsCritical(StaleSessionPolicy.Ghost));
        }

        [Fact]
        public void SessionTheRouterStillHoldsIsLiveHoweverLongItsRowIsOpen()
        {
            // ثلاثونَ يوماً من الصمتِ مع جلسةٍ حيّةٍ في /ppp/active = Stop لم يصلْ، لا
            // انقطاعٌ: إغلاقُها شطبُ وقتٍ حقيقيٍّ وفاترةٌ ناقصةٌ.
            var f = Facts(present: true, started: Now.AddDays(-30), seen: Now.AddDays(-30));
            Assert.Equal(StaleSessionPolicy.Live, Classify(f));
            Assert.Equal(StaleSessionPolicy.RepairNone, StaleSessionPolicy.RepairFor(StaleSessionPolicy.Live));
        }

        [Fact]
        public void QuietIsCountedFromTheLastAccountingLineNotFromTheStart()
        {
            // الجلسةُ القديمةُ التي تتحرّكُ الآنَ ليست بائتةً: لو كانَ العدُّ من acctstarttime
            // لأغلَقَتِ السياسةُ كلَّ مشتركٍ نظيفٍ بعدَ ربعِ ساعةٍ من دخولِهِ.
            var f = Facts(started: Now.AddHours(-6), seen: Now.AddMinutes(-2));
            Assert.Equal(StaleSessionPolicy.Young, Classify(f));
            Assert.False(StaleSessionPolicy.IsQuietStale(f, Now, Quiet));
        }

        [Fact]
        public void FreshRowThatHasNotSilencedYetIsDeferredNotClosed()
        {
            var f = Facts(started: Now.AddMinutes(-3), seen: Now.AddMinutes(-3));
            Assert.Equal(StaleSessionPolicy.Young, Classify(f));
            Assert.True(StaleSessionPolicy.QuietMinutes(f, Now) < Quiet);
        }

        [Fact]
        public void UnknownNasIsNamedBeforeAnyQuestionAboutAbsence()
        {
            // عنوانٌ لا بطاقةَ NASٍ لهُ لا يُسأَلُ عنهُ أحدٌ: الحكمُ «لا أعرفُ مَن أسألُ»
            // أصدقُ من «لا جلسةَ عندَهُ».
            var f = Facts(known: false, answered: false, present: false);
            Assert.Equal(StaleSessionPolicy.UnknownNas, Classify(f));
        }

        [Fact]
        public void ARowWithNoStartTimestampIsNotClosedOnAnUnknownClock()
        {
            var f = Facts(noStart: true);
            Assert.Equal(StaleSessionPolicy.NoStart, Classify(f));
            Assert.True(double.IsPositiveInfinity(StaleSessionPolicy.QuietMinutes(f, Now)));
        }

        [Fact]
        public void AProbeThatPrecededTheSessionProvesNothing()
        {
            // السؤالُ سبقَ الدخولَ: قائمةُ العلبةِ لم تذكرِ الجلسةَ لأنَّها لم تكنْ هناك.
            var f = Facts(started: Now, seen: Now, probed: Now.AddMinutes(-5));
            Assert.Equal(StaleSessionPolicy.Racing, Classify(f));
        }

        [Fact]
        public void AClockRunningBackwardIsZeroSilenceNotAReasonToClose()
        {
            // ساعةُ القاعدةِ تسبقُ ساعةَ الحاويةِ أحياناً: الوقتُ السلبيُّ صفرٌ، فلا يُعَدُّ
            // صامتاً ولا يُغلَقُ.
            var f = Facts(started: Now.AddMinutes(30), seen: Now.AddMinutes(30));
            Assert.Equal(0, StaleSessionPolicy.QuietMinutes(f, Now));
            Assert.False(StaleSessionPolicy.IsQuietStale(f, Now, Quiet));
        }

        // ── الأبوابُ المُصفّاةُ ───────────────────────────────────────────────

        [Fact]
        public void TheCycleCeilingIsHardCappedAtTwoHundred()
        {
            // رقمُ المالكِ من موجةٍ: انقطاعُ نفقٍ واسعٍ يجعلُ كلَّ أسطرِ أبراجِهِ بلا
            // جلسةٍ عندَ راوترِها في دورةٍ واحدةٍ.
            Assert.Equal(200, StaleSessionPolicy.ClampMaxCloses(5000));
            Assert.Equal(200, StaleSessionPolicy.DefaultMaxCloses);
            Assert.Equal(0, StaleSessionPolicy.ClampMaxCloses(-7));
            Assert.Equal(40, StaleSessionPolicy.ClampMaxCloses(40));
        }

        [Fact]
        public void KnobsCannotBeTurnedIntoANoWaitOrFloodLoop()
        {
            Assert.Equal(1, StaleSessionPolicy.ClampStaleMinutes(0));
            Assert.Equal(5, StaleSessionPolicy.ClampInterval(1));
            Assert.Equal(50, StaleSessionPolicy.ClampAlertAt(0));
            Assert.Equal(StaleSessionPolicy.MaxScanRows, StaleSessionPolicy.ClampScanRows(9999));
            Assert.Equal(StaleSessionPolicy.DefaultScanRows, StaleSessionPolicy.ClampScanRows(0));
        }

        [Fact]
        public void TheDefaultCauseIsTheOneTheOwnerNamed()
        {
            Assert.Equal("Stale-Timeout", StaleSessionPolicy.DefaultTerminateCause);
            Assert.Equal("Stale-Timeout", StaleSessionPolicy.NormalizeCause(null));
            Assert.Equal("Stale-Timeout", StaleSessionPolicy.NormalizeCause("   "));
        }

        [Fact]
        public void TheManualCleanupPhraseIsAllowedButNotForced()
        {
            // 233 سطراً كُتِبَتْ يدوياً بـ Lost-Carrier: البابُ في البيئةِ يوحّدُ الصيغةَ
            // دونَ أن يفرضَها، لأنَّ القاعدةَ فيها السببينِ معاً.
            Assert.Equal("Lost-Carrier", StaleSessionPolicy.NormalizeCause("Lost-Carrier"));
            Assert.Equal("lost_carrier2", StaleSessionPolicy.NormalizeCause(" lost_carrier2 "));
        }

        [Theory]
        [InlineData("Stale Timeout")]
        [InlineData("بائتة")]
        [InlineData("Stale;DROP")]
        [InlineData("Stale-Timeout!")]
        public void AnyCauseThatIsNotASafeTokenFallsBackToTheDefault(string raw)
        {
            // العمودُ varchar يقبلُ ما يصلُهُ، لكنَّ القيمةَ تصلُ استعلاماً مُعامَلاً في
            // سطرِ سجلٍّ: الحروفُ اللاتينيةُ والأرقامُ و- _ فقط.
            Assert.Equal(StaleSessionPolicy.DefaultTerminateCause, StaleSessionPolicy.NormalizeCause(raw));
        }

        [Fact]
        public void ALongCauseIsTruncatedRatherThanRejected()
        {
            Assert.Equal(32, StaleSessionPolicy.NormalizeCause(new string('a', 60)).Length);
        }

        // ── قراءةُ جوابِ العلبةِ ──────────────────────────────────────────────

        [Fact]
        public void RouterNamesAreMatchedWithoutTheRealm()
        {
            // radacct يحملُ «user@sham.net» و/ppp/active يحملُ «user»: لو قورنَا حرفيّاً
            // لبدَا كلُّ مشتركٍ غائباً وأُغلِقَتْ الشبكةُ كلُّها.
            var a = Answer("10.200.0.3", answered: true, names: new[] { "ammar" });
            Assert.True(a.IsPresent("ammar@sham.net", "10.10.1.9"));
            Assert.True(a.IsPresent("AMMAR", "10.10.1.9"));
        }

        [Fact]
        public void AnAddressMatchesWhollyNotByPrefix()
        {
            var a = Answer("10.200.0.3", answered: true, addresses: new[] { "10.0.0.1" });
            Assert.True(a.IsPresent("nobody", "10.0.0.1"));
            Assert.False(a.IsPresent("nobody", "10.0.0.12"));
            Assert.False(a.IsPresent("nobody", null));
        }

        [Fact]
        public void AnUnansweredBoxCannotMakeAnySessionLookPresent()
        {
            // العكسُ مقصودٌ أيضاً: الجوابُ غيرُ المكتملِ لا يُنتِجُ «حيّاً» ولا «غائباً»،
            // فيبقى السطرُ حيثُ هو ويسألُ المشغّلُ عن السببِ.
            var a = Answer("10.200.0.3", answered: false, names: new[] { "ammar" });
            Assert.False(a.IsPresent("ammar", "10.10.1.9"));
        }

        [Fact]
        public void HalfAnAnswerIsNotAnAnswer()
        {
            var a = Answer("10.200.0.3", answered: false, error: "ARP لم يُقرَأْ");
            Assert.False(a.Answered);
            Assert.Equal("ARP لم يُقرَأْ", a.Error);
        }

        // ── الدورةُ: ما الذي يصلُ إلى اليدِ ───────────────────────────────────

        [Fact]
        public async Task InventoryModeCountsGhostsAndNeverTouchesAWrite()
        {
            var calls = 0;
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(1), Row(2) },
                Answers(Answer("10.200.0.3")),
                apply: false,
                close: id => { calls++; return Task.FromResult(1); });

            Assert.True(r.RadiusReachable);
            Assert.Equal(2, r.Ghosts);
            Assert.Equal(2, r.Critical);
            Assert.Equal(0, r.Closed);
            Assert.Equal(0, calls);
            Assert.True(r.Apply == false);
            Assert.Contains("جردٌ لا إغلاقٌ", r.Note, StringComparison.Ordinal);
        }

        // ── #279: الجردُ لا يسكتُ ──────────────────────────────────────────────

        [Fact]
        public async Task CensusCycleWritesItsLineNamedWithTheMode()
        {
            // العلةُ المقيسةُ: في وضعِ الجردِ كانتِ الرسالةُ تُرسَلُ إلى اللوحةِ والمشغّلِ ولا
            // تُكتَبُ في السجلِّ، فمن قلّبَ `docker logs` بعدَ ليلةٍ يسألُ «دارتِ الدورةُ؟» لا
            // يجدُ أثراً، ويقرأُ غيابَ السطرِ أماناً وهوَ انعدامُ شهادةٍ — وهوَ خطأُ القراءةِ
            // نفسُهُ الذي صُحِّحَ في رسالةِ الجامعِ (#267).
            var log = new RecordingLogger();
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(1), Row(2) },
                Answers(Answer("10.200.0.3")),
                apply: false,
                logger: log);

            Assert.Equal(0, r.Closed);
            var line = Assert.Single(log.Texts(LogLevel.Information));
            Assert.Contains("جلساتٌ بائتةٌ [جردٌ فقط]", line, StringComparison.Ordinal);
            Assert.Contains("2 شبحاً", line, StringComparison.Ordinal);
            Assert.Contains("2 سطراً مفتوحاً", line, StringComparison.Ordinal);
            Assert.Empty(log.Texts(LogLevel.Warning));
        }

        [Fact]
        public async Task ApplyCycleWritesOneLineAndTheAlertAsItsOwn()
        {
            // الوضعُ في السطرِ لا في الاستنتاجِ: «صفرٌ أُغلِقَ» في دورةِ إغلاقٍ غيرُ «صفرٍ»
            // في جردٍ، والسطرُ يُقرَأُ بعدَ شهرٍ بلا سياقٍ. والفورةُ تُكرَّرُ كتحذيرٍ مستقلٍّ
            // لأنَّ مَن يبحثُ عن التحذيرِ لا يقرأُ أسطرَ المعلوماتِ.
            var log = new RecordingLogger();
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(1) },
                Answers(Answer("10.200.0.3")),
                apply: true,
                close: id => Task.FromResult(1),
                alertAt: 1,
                logger: log);

            Assert.Equal(1, r.Closed);
            Assert.NotNull(r.Alert);
            Assert.Contains("جلساتٌ بائتةٌ [إغلاقٌ]", Assert.Single(log.Texts(LogLevel.Information)), StringComparison.Ordinal);
            Assert.Contains(r.Alert, Assert.Single(log.Texts(LogLevel.Warning)), StringComparison.Ordinal);
        }

        [Fact]
        public async Task AQuietCensusStillProvesItRan()
        {
            // «لا شبحَ» يجبُ أن تُرىَ في السجلِّ لا أن تُستنتَجَ من صفرٍ في اللوحةِ: الدورةُ
            // التي لا أسطرَ لَها هي الدورةُ التي لم تَدُرْ، ولا سبيلَ للفرقِ بينَهما بلا سطرٍ.
            var log = new RecordingLogger();
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(1, started: Now.AddMinutes(-3), updated: Now.AddMinutes(-1)) },
                Answers(Answer("10.200.0.3")),
                apply: false,
                logger: log);

            Assert.Equal(0, r.Ghosts);
            Assert.Contains("جلساتٌ بائتةٌ [جردٌ فقط]", Assert.Single(log.Texts(LogLevel.Information)), StringComparison.Ordinal);
        }

        [Fact]
        public async Task NothingIsClosedForARouterThatDidNotAnswer()
        {
            // «لا إغلاقَ بلا جوابٍ» مقيسةٌ لا مدّعاةٌ: الدالةُ تُستدعى، والسطرُ يبقى.
            var calls = 0;
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(7) },
                Answers(Answer("10.200.0.3", answered: false, error: "المنفذُ مغلقٌ")),
                apply: true,
                close: id => { calls++; return Task.FromResult(1); });

            Assert.Equal(0, r.Ghosts);
            Assert.Equal(0, r.Closed);
            Assert.Equal(0, calls);
            Assert.Equal(1, r.SilentUnproven);
            Assert.Single(r.AuditLines);
            Assert.Contains("#7", r.AuditLines[0], StringComparison.Ordinal);
            Assert.Contains("10.200.0.3", r.AuditLines[0], StringComparison.Ordinal);
        }

        [Fact]
        public async Task ASilentRowTheRouterStillHoldsIsNotSampledForAudit()
        {
            // هذا مشتركٌ على الهواءِ بلا Stop: يُبلَّغُ كثغرةِ محاسبةٍ (live) لا كسطرٍ
            // مجهولِ الحالةِ، ولا يصحُّ أن يرفعَ عددَ «بلا إثباتٍ».
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(3) },
                Answers(Answer("10.200.0.3", names: new[] { "u" })),
                apply: true,
                close: id => Task.FromResult(1));

            Assert.Equal(0, r.SilentUnproven);
            Assert.Equal(0, r.Ghosts);
            Assert.Empty(r.Rows);
            Assert.Equal(1, r.Findings[StaleSessionPolicy.Live]);
        }

        [Fact]
        public async Task ARowThatHasNoStartTimestampIsReportedNotReleased()
        {
            // سطرٌ بلا acctstarttime: العلبةُ أجابتْ ولا جلسةَ عندَها، وصمتُهُ ∞ — ومع ذلكَ
            // لا يُغلَقُ، لأنَّ المهلةَ تُقاسُ على تاريخٍ غيرِ موجودٍ. الكتابةُ في
            // RadiusService تحملُ الشرطَ نفسَها، لكنَّ الحكمَ هنا يُقاسُ لا يُقرَأُ.
            var calls = 0;
            var r = await Cycle(
                new List<RadiusService.OpenRadacctRow> { Row(9, noStart: true) },
                Answers(Answer("10.200.0.3")),
                apply: true,
                close: id => { calls++; return Task.FromResult(1); });

            Assert.Equal(0, r.Ghosts);
            Assert.Equal(0, calls);
            Assert.Equal(1, r.Findings[StaleSessionPolicy.NoStart]);
            Assert.Equal(1, r.SilentUnproven);
            Assert.Contains("∞", r.AuditLines[0], StringComparison.Ordinal);
        }

        [Fact]
        public async Task OnlyRowsTheRouterDisownsAndThatHaveSilencedAreGhosts()
        {
            var rows = new List<RadiusService.OpenRadacctRow>
            {
                Row(1),                                                    // بائتٌ
                Row(2, updated: Now.AddMinutes(-2)),                       // حيٌّ، صامتٌ ثوانٍ
                Row(3, nas: "10.200.0.9"),                                 // لا بطاقةَ NASٍ
                Row(4, nas: "10.200.0.4", updated: Now.AddMinutes(-60))    // علبةٌ لا تجيبُ
            };
            var r = await Cycle(rows, Answers(
                Answer("10.200.0.3"),
                Answer("10.200.0.4", answered: false, error: "العلبةُ لا تجيبُ")),
                apply: true, close: _ => Task.FromResult(1));

            Assert.Equal(1, r.Ghosts);
            Assert.Equal(1, r.Closed);
            // الصامتُ بلا إثباتٍ صنفانِ لا صنفٌ: علبةٌ لم تُجِبْ (#4) وعنوانٌ لا بطاقةَ NAS
            // لهُ (#3) — كلاهُما سطرٌ حيَّرَ المالكَ اثني عشرَ يوماً، ولكلٍّ منهما سطرٌ في
            // auditlogs يسمّي السببَ والساعةَ، وإلا صارَ الجردُ «لم نجدْ شيئاً».
            Assert.Equal(2, r.SilentUnproven);
            Assert.Contains(r.AuditLines, a => a.StartsWith("#4 ", StringComparison.Ordinal));
            Assert.Contains(r.AuditLines, a => a.StartsWith("#3 ", StringComparison.Ordinal));
            Assert.Equal(1, r.Findings[StaleSessionPolicy.Young]);
            Assert.Equal(1, r.Findings[StaleSessionPolicy.UnknownNas]);
        }

        [Fact]
        public async Task TheCeilingCapsTheCycleAndNamesWhatIsLeft()
        {
            var rows = Enumerable.Range(1, 5).Select(i => Row(i)).ToList();
            var closed = new List<long>();
            var r = await Cycle(rows, Answers(Answer("10.200.0.3")), apply: true,
                close: id => { closed.Add(id); return Task.FromResult(1); },
                maxCloses: 2);

            Assert.Equal(2, r.Closed);
            Assert.Equal(3, r.SkippedByCeiling);
            Assert.Equal(2, closed.Count);
            Assert.Contains("فوقَ السقفِ", r.Note, StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheOldestRowsAreReleasedFirst()
        {
            // من يُعطى سقفاً صغيراً يريدُ الخطوطَ التي احتجزَتْ أطولَ مدةٍ، لا ما دخلَ للتوّ.
            var rows = new List<RadiusService.OpenRadacctRow>
            {
                Row(10, started: Now.AddDays(-2), updated: Now.AddDays(-2)),
                Row(11, started: Now.AddHours(-1), updated: Now.AddHours(-1)),
                Row(12, started: Now.AddHours(-5), updated: Now.AddHours(-5))
            };
            var closed = new List<long>();
            await Cycle(rows, Answers(Answer("10.200.0.3")), apply: true,
                close: id => { closed.Add(id); return Task.FromResult(1); },
                maxCloses: 1);

            Assert.Equal(new[] { 10L }, closed);
        }

        [Fact]
        public async Task ZeroFromTheWriteMeansTheNetworkGotThereFirst()
        {
            // صفرٌ ليس فشلَ كتابةٍ: سطرُ Stop وصلَ بينَ القراءةِ والإغلاقِ، أو لم يبلغِ
            // المهلةَ. فرقُ الدلالةِ أنَّهُ لا يُبلَّغُ كعطلٍ.
            var r = await Cycle(new List<RadiusService.OpenRadacctRow> { Row(1), Row(2) },
                Answers(Answer("10.200.0.3")), apply: true, close: _ => Task.FromResult(0));

            Assert.Equal(0, r.Closed);
            Assert.Equal(2, r.AlreadyClosed);
            Assert.Equal(0, r.Failed);
            Assert.Contains("سبقتِ الشبكةُ", r.Note, StringComparison.Ordinal);
        }

        [Fact]
        public async Task AFailingWriteIsCountedAndTheCycleContinues()
        {
            var calls = 0;
            var r = await Cycle(new List<RadiusService.OpenRadacctRow> { Row(1), Row(2), Row(3) },
                Answers(Answer("10.200.0.3")), apply: true,
                close: id =>
                {
                    calls++;
                    if (id == 2) throw new InvalidOperationException("انقطعَ الاتصالُ");
                    return Task.FromResult(1);
                });

            Assert.Equal(3, calls);
            Assert.Equal(2, r.Closed);
            Assert.Equal(1, r.Failed);
        }

        [Fact]
        public async Task AClosedRowKeepsItsOwnKeyAndDoesNotMentionTheName()
        {
            // المفاتيحُ لا الأسماءُ: الدالةُ تستلمُ radacctid فقط، فلو كانَ القيدُ على
            // username لأُغلِقَ برجٌ آخرُ بنفسِ الاسمِ.
            var seen = new List<long>();
            await Cycle(new List<RadiusService.OpenRadacctRow> { Row(41, user: "same"), Row(42, user: "same", nas: "10.200.0.3") },
                Answers(Answer("10.200.0.3")), apply: true,
                close: id => { seen.Add(id); return Task.FromResult(1); },
                maxCloses: 1);

            Assert.Single(seen);
            Assert.Equal(41, (int)seen[0]);
        }

        [Fact]
        public async Task UnreadableDatabaseIsReportedAsUnknownNotAsZero()
        {
            var r = await Cycle(null, Answers(Answer("10.200.0.3")), apply: true,
                close: _ => Task.FromResult(1));

            Assert.False(r.RadiusReachable);
            Assert.Equal(0, r.Closed);
            Assert.Equal(0, r.Ghosts);
            Assert.Contains("لم تُقرَأْ", r.Note, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ASurgeOfClosesRaisesAnAlertThatNamesTheHostCommand()
        {
            var rows = Enumerable.Range(1, 60).Select(i => Row(i)).ToList();
            var r = await Cycle(rows, Answers(Answer("10.200.0.3")), apply: true,
                close: _ => Task.FromResult(1), alertAt: 50);

            Assert.Equal(60, r.Closed);
            Assert.NotNull(r.Alert);
            Assert.Contains("Scripts/notify-wa.sh", r.Alert, StringComparison.Ordinal);
            Assert.Contains("60", r.Alert, StringComparison.Ordinal);
        }

        [Fact]
        public async Task AnOrdinaryCycleStaysQuiet()
        {
            var r = await Cycle(Enumerable.Range(1, 3).Select(i => Row(i)).ToList(),
                Answers(Answer("10.200.0.3")), apply: true, close: _ => Task.FromResult(1));

            Assert.Equal(3, r.Closed);
            Assert.Null(r.Alert);
        }

        [Fact]
        public async Task TheScreenGetsASampleAndTheRestStaysANumber()
        {
            // ثلاثمئةُ سطرٍ في الاستجابةِ صفحةٌ لا تُقرَأُ: العبرةُ بالعدِّ في Findings.
            var rows = Enumerable.Range(1, 130).Select(i => Row(i)).ToList();
            var r = await Cycle(rows, Answers(Answer("10.200.0.3", answered: false)), apply: false);

            Assert.Equal(100, r.Rows.Count);
            Assert.Equal(30, r.RowsOmitted);
            Assert.Equal(130, r.SilentUnproven);
            Assert.Equal(40, r.AuditLines.Count);
        }

        [Fact]
        public async Task TheCauseWrittenIsTheNormalisedOne()
        {
            var r = await Cycle(new List<RadiusService.OpenRadacctRow> { Row(1) },
                Answers(Answer("10.200.0.3")), apply: true, close: _ => Task.FromResult(1),
                cause: "جلسةٌ بائتةٌ");

            Assert.Equal(StaleSessionPolicy.DefaultTerminateCause, r.TerminateCause);
            Assert.Contains(StaleSessionPolicy.DefaultTerminateCause,
                r.Rows.Single(rw => rw.RadAcctId == 1).RepairWhat, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ARouterSwitchedOffIsNamedOnceNotThreeHundredTimes()
        {
            var r = await Cycle(new List<RadiusService.OpenRadacctRow> { Row(1) },
                Answers(Answer("10.200.0.3", answered: false)), apply: false, mikroTikEnabled: false);

            Assert.False(r.MikroTikEnabled);
            Assert.Equal(1, r.SilentUnproven);
        }

        [Fact]
        public async Task TheRouterSummaryGroupsByBoxNotByLine()
        {
            // عنوانانِ لعلبةٍ واحدةٍ سطرٌ واحدٌ في الملخَّصِ: سؤالُ المشغّلِ «هل هذه العلبةُ
            // تجيبُ؟» لا «هل هذا السطرُ مغلقٌ؟».
            var rows = new List<RadiusService.OpenRadacctRow>
            {
                Row(1, nas: "10.200.0.3"),
                Row(2, nas: "10.200.0.3", ip: "10.10.10.6")
            };
            var r = await Cycle(rows, Answers(Answer("10.200.0.3", names: new[] { "u" })), apply: false);

            Assert.Single(r.RouterSummaries);
            Assert.Equal("HAM_ViLAT", Field(r.RouterSummaries[0], "router"));
            Assert.True(Field<bool>(r.RouterSummaries[0], "answered"));
            Assert.Equal(1, Field<int>(r.RouterSummaries[0], "activeSessions"));
        }

        /// <summary>
        /// قراءةُ حقلٍ من الملخَّصِ: نوعُ صفوفِ الملخَّصِ داخليٌّ في ISPSystem، فالانعكاسُ
        /// يقيسُ ما يُرجَعُ للشاشةِ دونَ أن يُضطرَّ العقدُ إلى تحويلِهِ إلى نوعٍ عامٍّ.
        /// </summary>
        private static object Field(object summary, string name)
        {
            var p = summary?.GetType().GetProperty(name);
            Assert.NotNull(p);
            return p.GetValue(summary);
        }

        private static T Field<T>(object summary, string name) => (T)Field(summary, name);

        // ── حواجزُ الشيفرةِ ───────────────────────────────────────────────────

        [Fact]
        public void TheCloseStatementIsKeyedAndGuardedByTheSilenceClause()
        {
            var body = MethodBody(RepoFile("Services", "RadiusService.cs"),
                "public async Task<int> CloseGhostSessionAsync");

            Assert.Contains("WHERE radacctid = @id AND acctstoptime IS NULL", body, StringComparison.Ordinal);
            Assert.Contains("COALESCE(acctupdatetime, acctstarttime) <= NOW() - INTERVAL @quiet MINUTE", body, StringComparison.Ordinal);
            Assert.Contains("acctterminatecause = @cause", body, StringComparison.Ordinal);

            // لا قيدَ على الاسمِ: الخطأُ في هذا الشرطِ أغلقَ 233 سطراً بيدٍ واحدةٍ.
            Assert.DoesNotContain("WHERE username", body, StringComparison.Ordinal);
            // لا مدةً مخترعةً: Stop الحقيقيُّ يحملُ عدّادَ الراوترِ.
            foreach (var invented in new[] { "acctsessiontime =", "acctstopdelay =", "acctterminat_delay" })
                Assert.DoesNotContain(invented, body, StringComparison.Ordinal);
        }

        [Fact]
        public void TheOpenRowsQueryCarriesTheSilenceClock()
        {
            var body = MethodBody(RepoFile("Services", "RadiusService.cs"),
                "public async Task<List<OpenRadacctRow>> GetOpenRadacctRowsAsync");
            Assert.Contains("acctupdatetime", body, StringComparison.Ordinal);
            Assert.Contains("WHERE acctstoptime IS NULL", body, StringComparison.Ordinal);
            Assert.Contains("ORDER BY acctstarttime ASC, radacctid ASC", body, StringComparison.Ordinal);
            Assert.Contains("LIMIT @take", body, StringComparison.Ordinal);
        }

        [Fact]
        public void TheServiceDelegatesEveryWriteAndCarriesNoSqlOfItsOwn()
        {
            // الإغلاقُ كلمةٌ واحدةٌ في RadiusService: من يوزّعِ الكتابةَ على ملفينِ يتركْ
            // أحدهُما بلا شرطِ الصمتِ.
            var s = CodeOnly(RepoFile("Services", "StaleSessionService.cs"));
            // «UPDATE radacct» لا «UPDATE »: الأخيرُ يصادفُ اسمَ الخاصيةِ LastUpdate في
            // الشيفرةِ نفسِها، والحاجزُ الذي يسقطُ على اسمٍ متغيَّرٍ يُعرَّبُ ثمَّ يُتجاوَز.
            foreach (var forbidden in new[] { "SELECT ", "UPDATE radacct", "INSERT ", "DELETE ", "MySqlConnection", "radreply", "radcheck" })
                Assert.DoesNotContain(forbidden, s, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CloseGhostSessionAsync", s, StringComparison.Ordinal);
            Assert.Contains("IsPresent(row.Username, row.Ip)", s, StringComparison.Ordinal);
        }

        [Fact]
        public void ThePresenceProbeReadsBothListsAndFailsLoudly()
        {
            var s = RepoFile("Services", "StaleSessionService.cs");
            var body = MethodBody(s, "private async Task<NasPresenceAnswer> AskAsync");
            Assert.Contains("GetActiveUsers(device)", body, StringComparison.Ordinal);
            Assert.Contains("GetArpAddressesAsync", body, StringComparison.Ordinal);
            // نصفُ جوابٍ ليس جواباً: Answered تُرفَعُ بعدَ القراءتَينِ معاً.
            Assert.Contains("Answered = true", body, StringComparison.Ordinal);
            // العلبةُ الواحدةُ تُسأَلُ مرةً واحدةً في الدورةِ، لا مرةً لكلِّ سطرٍ.
            Assert.Contains("cache", s, StringComparison.Ordinal);
        }

        [Fact]
        public void TheWorkerIsRegisteredAndBothGatesDefaultToFalse()
        {
            var startup = RepoFile("Startup.cs");
            Assert.Contains("services.AddHostedService<StaleSessionWorker>();", startup, StringComparison.Ordinal);
            Assert.Contains("services.AddScoped<StaleSessionService>();", startup, StringComparison.Ordinal);
            Assert.Contains("services.AddScoped<INasPresenceProbe, MikroTikNasPresenceProbe>();", startup, StringComparison.Ordinal);

            var worker = RepoFile("Services", "StaleSessionWorker.cs");
            Assert.Contains("GetValue(\"Radius:StaleSessions:Enabled\", false)", worker, StringComparison.Ordinal);
            Assert.Contains("GetValue(\"Radius:StaleSessions:AutoClose\", false)", worker, StringComparison.Ordinal);
            Assert.Contains("svc.RunAsync(_autoClose", worker, StringComparison.Ordinal);
            Assert.Contains("LogWarning", worker, StringComparison.Ordinal);
        }

        [Fact]
        public void EveryGateIsFalseInEveryPlaceItIsDeclared()
        {
            var appsettings = RepoFile("appsettings.json");
            var compose = RepoFile("docker-compose.yml");
            var env = RepoFile(".env.example");

            // اسمُ المفتاحِ في البيئةِ snake_case لا ToUpperInvariantُ الحقولِ:
            // RADIUS_STALE_AUTO_CLOSE لا RADIUS_STALE_AUTOCLOSE، ومن يخطِئِ الاسمَ في
            // compose فتحَ باباً يظنُّهُ مطفأً لأنَّ القيمةَ الافتراضيةَ تعملُ بلا مصدرٍ.
            foreach (var (gate, key) in new[] { ("Enabled", "ENABLED"), ("AutoClose", "AUTO_CLOSE") })
            {
                Assert.Contains($"Radius__StaleSessions__{gate}: ${{RADIUS_STALE_{key}:-false}}", compose, StringComparison.Ordinal);
                Assert.Contains($"RADIUS_STALE_{key}=false", env, StringComparison.Ordinal);
            }

            var block = JsonBlock(appsettings, "\"StaleSessions\"");
            Assert.Contains("\"Enabled\": false", block, StringComparison.Ordinal);
            Assert.Contains("\"AutoClose\": false", block, StringComparison.Ordinal);
            Assert.Contains("\"TerminateCause\": \"Stale-Timeout\"", block, StringComparison.Ordinal);
        }

        [Fact]
        public void EveryKnobReachesTheContainerEnvironment()
        {
            var compose = RepoFile("docker-compose.yml");
            var env = RepoFile(".env.example");
            var service = RepoFile("Services", "StaleSessionService.cs");

            foreach (var knob in new[] { "IntervalMinutes", "StaleMinutes", "MaxCloses", "AlertAt", "ScanRows", "TerminateCause" })
            {
                Assert.Contains($"Radius__StaleSessions__{knob}:", compose, StringComparison.Ordinal);
                Assert.Contains($"Radius:StaleSessions:{knob}", service, StringComparison.Ordinal);
            }
            Assert.Contains("RADIUS_STALE_TERMINATE_CAUSE=", env, StringComparison.Ordinal);
        }

        [Fact]
        public void ManualApplyIsAdminOnlyAuditedAndInventoryNeverWrites()
        {
            var c = RepoFile("Controllers", "RadiusController.cs");
            var inventory = EndpointBlock(c, "[HttpGet(\"stale-sessions\")]");
            var apply = EndpointBlock(c, "[HttpPost(\"stale-sessions/close\")]");

            // م١ من #422 نقلَ البابَينِ من نصِّ الأدوارِ إلى رمزِ الكتالوجِ، فشرطُ «بيدِ
            // الإدارةِ وحدَها» يُثبَتُ الآنَ بحلقتينِ لا بسطرٍ: السمةُ على البابِ، والرمزُ لا
            // يملِكُهُ قالبٌ في المنحِ — وإلا أوسعَ تحويلٌ البابَ لموظفٍ لم يكنْ داخلًا.
            Assert.Contains("[HasPermission(\"radius.stale.view\")]", inventory, StringComparison.Ordinal);
            Assert.Contains("[HasPermission(\"radius.stale.close\")]", apply, StringComparison.Ordinal);
            Assert.DoesNotContain("Roles =", inventory, StringComparison.Ordinal);
            Assert.DoesNotContain("Roles =", apply, StringComparison.Ordinal);
            var templates = RoleListRatchetTests.SeedGrants();
            foreach (var code in new[] { "radius.stale.view", "radius.stale.close" })
                Assert.DoesNotContain(code, templates.Values.SelectMany(c2 => c2), StringComparer.Ordinal);
            Assert.Contains("RunAsync(false, take)", inventory, StringComparison.Ordinal);
            Assert.Contains("RunAsync(true, take)", apply, StringComparison.Ordinal);
            Assert.DoesNotContain("_audit.Log", inventory, StringComparison.Ordinal);
            Assert.Contains("_audit.Log(\"StaleSessions\"", apply, StringComparison.Ordinal);
            Assert.Contains("StaleSessionPolicy.MaxScanRows", apply, StringComparison.Ordinal);
        }

        [Fact]
        public void TheAuditTrailOfACycleIsWrittenFromTheLoopToo()
        {
            // الجردُ اليدويُّ يُبلِّغُ، والدوريةُ كذلكَ: وإلا صارَ «هل عملَ أصلاً؟» سؤالَ
            // كلِ حادثٍ، وهو بالضبطِ ما ضاعَ اثنا عشرَ يوماً فيهِ.
            var worker = RepoFile("Services", "StaleSessionWorker.cs");
            Assert.Contains("audit.Log(\"StaleSessions\"", worker, StringComparison.Ordinal);
            Assert.Contains("report.Alert", worker, StringComparison.Ordinal);
            Assert.Contains("report.SilentUnproven", worker, StringComparison.Ordinal);
        }

        [Fact]
        public void TheRunbookNamesTheRealGatesAndTheRealLogLine()
        {
            var doc = RepoFile("docs", "runbooks", "stale-sessions.md");
            var worker = RepoFile("Services", "StaleSessionWorker.cs");

            foreach (var knob in new[] { "RADIUS_STALE_ENABLED", "RADIUS_STALE_AUTO_CLOSE", "RADIUS_STALE_MAX_CLOSES", "RADIUS_STALE_TERMINATE_CAUSE" })
                Assert.Contains(knob, doc, StringComparison.Ordinal);
            Assert.Contains("/api/Radius/stale-sessions", doc, StringComparison.Ordinal);
            Assert.Contains("radius-interim-update=received", doc, StringComparison.Ordinal);

            var logPrefix = "الجلساتُ البائتةُ";
            Assert.Contains(logPrefix, worker, StringComparison.Ordinal);
            Assert.Contains(logPrefix, doc, StringComparison.Ordinal);

            // اسمُ الحاويةِ جزءٌ من العقدِ: `isp_app` لا حاويةَ لهُ على السيرفرِ، فالفحصُ
            // عليهِ يرجعُ فارغاً دائماً — ووثيقةٌ تأمرُ بهِ تُنتِجُ «لم تَدُرِ الدورةُ»
            // قراءةً كاذبةً لخطأِ كتابةِ الأمرِ.
            Assert.Contains("docker logs isp_backend", doc, StringComparison.Ordinal);
            Assert.DoesNotContain("docker logs isp_app", doc, StringComparison.Ordinal);

            // #279: السطرُ يُكتَبُ في الوضعينِ، واسمُ الوضعِ داخلُهُ لا في الاستنتاجِ —
            // فوثيقةٌ تشرحُ الصيغةَ بلا الوضعِ تصيرُ نصفَ دليلٍ لمن يقرؤُها.
            var service = RepoFile("Services", "StaleSessionService.cs");
            Assert.Contains("\"جردٌ فقط\"", service, StringComparison.Ordinal);
            Assert.Contains("\"إغلاقٌ\"", service, StringComparison.Ordinal);
            Assert.Contains("جلساتٌ بائتةٌ [", doc, StringComparison.Ordinal);
            Assert.Contains("جردٌ فقط", doc, StringComparison.Ordinal);
        }

        // ── أدواتُ القراءةِ ───────────────────────────────────────────────────

        private static string RepoFile(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            var path = Path.Combine(pieces.ToArray());
            Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ البائتةِ بلا مرجعٍ.");
            return File.ReadAllText(path);
        }

        private static string RepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Program.cs")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }

        /// <summary>الشيفرةُ وحدَها بعدَ إسقاطِ التعليقاتِ: ما لا يُترَجَمُ لا يُحاسَبُ عليهِ.</summary>
        private static string CodeOnly(string source)
        {
            var kept = new List<string>();
            foreach (var line in source.Split('\n'))
            {
                var cut = line.IndexOf("//", StringComparison.Ordinal);
                kept.Add(cut < 0 ? line : line.Substring(0, cut));
            }
            return string.Join("\n", kept);
        }

        /// <summary>من سطرِ التوقيعِ إلى القوسِ المغلِقِ باحتسابِ العمقِ.</summary>
        private static string MethodBody(string source, string signature)
        {
            var at = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم يُوجَدْ التوقيعُ {signature}");
            var open = source.IndexOf('{', at);
            Assert.True(open >= 0);
            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0)
                    return source.Substring(at, i - at + 1);
            }
            throw new InvalidOperationException($"قوسٌ غيرُ مغلقٍ بعدَ {signature}");
        }

        /// <summary>من السِمةِ إلى نهايةِ الطريقةِ: ما يُقرأُ في الحارسِ هو نصُّ الشاشةِ نفسه.</summary>
        private static string EndpointBlock(string source, string attribute)
        {
            var at = source.IndexOf(attribute, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم تُوجَدْ {attribute}");
            var start = source.LastIndexOf("///", at, StringComparison.Ordinal);
            if (start < 0) start = at;
            var brace = source.IndexOf('{', at);
            Assert.True(brace >= 0);
            var depth = 0;
            for (var i = brace; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0)
                    return source.Substring(start, i - start + 1);
            }
            throw new InvalidOperationException($"قوسٌ غيرُ مغلقٍ بعدَ {attribute}");
        }

        private static string JsonBlock(string json, string key)
        {
            var at = json.IndexOf(key, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم يُوجَدْ {key} في appsettings.json");
            var open = json.IndexOf('{', at);
            var depth = 0;
            for (var i = open; i < json.Length; i++)
            {
                if (json[i] == '{') depth++;
                else if (json[i] == '}' && --depth == 0)
                    return json.Substring(open, i - open + 1);
            }
            throw new InvalidOperationException($"قوسٌ غيرُ مغلقٍ بعدَ {key}");
        }

        /// <summary>
        /// سجلٌّ يلتقطُ النصَّ المصوغَ لا الكائنَ: ما يقرؤُهُ المشغّلُ على السيرفرِ هو
        /// الرسالةُ بعدَ ملءِ الفتحاتِ، فلو غابَ اسمُ الوضعِ عنِ السطرِ بقيَ الاختبارُ
        /// أخضرَ وقرأَ إنسانٌ «صفرٌ أُغلِقَ» وظنَّ أنَّ أحداً لم يسألْ.
        /// </summary>
        private sealed class RecordingLogger : ILogger
        {
            private readonly List<(LogLevel Level, string Text)> _lines = new();

            public IReadOnlyList<string> Texts(LogLevel level) =>
                _lines.Where(l => l.Level == level).Select(l => l.Text).ToList();

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                _lines.Add((logLevel, formatter(state, exception)));
        }
    }

}
