using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ المُصالحةِ بين اللوحةِ وRADIUS (#255 — البند 2.7).
    ///
    /// النصفُ الأولُ سياسةٌ ساكنةٌ تُمتَحَنُ بالقيمِ: من نيّةِ البطاقةِ وحالةِ سطرِها يخرجُ
    /// حكمٌ، والحكمُ يسمّي يدَهُ أو امتناعَها. النصفُ الثاني حواجزُ تقرأُ النصَّ المصدريَّ،
    /// لأنَّ الخطأَ هناك لا يظهرُ اختباراً بل في الشبكةِ: بابٌ يُغلَقُ على مشتركٍ دفعَ، أو
    /// radreply يُمَسُّ فتُطفَأُ سرعةٌ اختارَها موظفٌ بيَدِهِ، أو كتابةٌ تبدأُ قبلَ أن يُقرَأَ
    /// الجردُ. القياسُ الذي صاغَ الحكمَ على الإنتاجِ 2026-12-21: اللوحةُ تقولُ موقوفاً
    /// وسطرُ radacct مفتوحٌ، وهو ما لا تُصلِحُهُ شاشةٌ ولا يُنبّئُ بِهِ طلبٌ وظيفيٌّ.
    /// </summary>
    public class RadiusReconcileTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 21, 12, 0, 0);

        private const int Tol = RadiusReconcilePolicy.DefaultToleranceMinutes;

        /// <summary>بطاقةٌ اصطناعيةٌ بكلِ ما يقرّرُ الحكمَ: لا قاعدةَ ولا اتصالَ في السياسةِ.</summary>
        private static RadiusCardFacts Card(
            bool live = false,
            bool rows = false,
            bool creds = false,
            bool rejected = false,
            bool suspended = false,
            bool merged = false,
            bool free = false,
            string expiration = null,
            DateTime? endDate = null,
            DateTime? quotaCutAt = null,
            DateTime? renewedAt = null)
            => new RadiusCardFacts
            {
                HasLiveSubscription = live,
                RadiusHasRows = rows,
                RadiusHasCredentials = creds,
                RadiusRejected = rejected,
                IsSuspended = suspended,
                IsMerged = merged,
                HasFreeFlag = free,
                RadiusExpirationRaw = expiration,
                LiveEndDate = endDate ?? (live ? Now.AddDays(20) : Now.AddDays(-3)),
                QuotaCutAt = quotaCutAt,
                RenewedAt = renewedAt
            };

        private static string Verdict(RadiusCardFacts f) => RadiusReconcilePolicy.Classify(f, Tol);

        // ── الحكمُ: ماذا يعني الفارقُ بينَ ما بيعَ وما يُخدَمُ ─────────────────

        [Fact]
        public void LiveCardWithMatchingOpenRowIsSilent()
        {
            var f = Card(live: true, rows: true, creds: true,
                expiration: RadiusService.FormatExpiration(Now.AddDays(20)));
            Assert.Equal(RadiusReconcilePolicy.Ok, Verdict(f));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.Ok));
            Assert.False(RadiusReconcilePolicy.IsCritical(RadiusReconcilePolicy.Ok));
        }

        [Fact]
        public void DeadCardWithOpenCredentialIsTheWorstDrift()
        {
            // خطٌّ منتهٍ يقبلُ الدخولَ الآنَ: سعةٌ تُأكَلُ بلا فاتورةٍ، وهذا هو الحرجُ الأولُ.
            var f = Card(rows: true, creds: true, expiration: RadiusService.FormatExpiration(Now.AddDays(15)));
            Assert.Equal(RadiusReconcilePolicy.OpenDoor, Verdict(f));
            Assert.True(RadiusReconcilePolicy.IsCritical(RadiusReconcilePolicy.OpenDoor));
            Assert.Equal(RadiusReconcilePolicy.RepairDisable, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.OpenDoor));
        }

        [Fact]
        public void SuspendedCardWithFutureDatesIsStillAnOpenDoor()
        {
            // التاريخُ وحدهُ لا يكفي: إيقافُ موظفٍ قرارٌ فوقَ الاشتراكِ الحيِّ، وبابٌ مفتوحٌ
            // عليهِ يعني أنَّ الإيقافَ لم يصلْ إلى الشبكةِ.
            var f = Card(live: true, suspended: true, rows: true, creds: true,
                expiration: RadiusService.FormatExpiration(Now.AddDays(20)));
            Assert.Equal(RadiusReconcilePolicy.OpenDoor, Verdict(f));
        }

        [Fact]
        public void LiveCardBehindRejectIsBlockedAndRepairedByLiftingTheReject()
        {
            var f = Card(live: true, rows: true, creds: true, rejected: true);
            Assert.Equal(RadiusReconcilePolicy.Blocked, Verdict(f));
            Assert.True(RadiusReconcilePolicy.IsCritical(RadiusReconcilePolicy.Blocked));
            Assert.Equal(RadiusReconcilePolicy.RepairEnable, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.Blocked));
        }

        [Fact]
        public void RejectWrittenByQuotaGuardIsNotDrift()
        {
            // رقيبُ الحِصصِ قطعَ عن قصدٍ على اشتراكٍ حيٍّ: رفعُ الرفضِ هنا يفتحُ البابَ لمن
            // أكلَ حصّتَهُ، فتُبلَّغُ الحالةُ ولا تمدُّ المُصالحةُ يدَها.
            var f = Card(live: true, rows: true, creds: true, rejected: true, quotaCutAt: Now.AddHours(-2));
            Assert.Equal(RadiusReconcilePolicy.QuotaHold, Verdict(f));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.QuotaHold));
            Assert.False(RadiusReconcilePolicy.IsCritical(RadiusReconcilePolicy.QuotaHold));
        }

        [Fact]
        public void MergedCardIsAWitnessBeforeAnythingElse()
        {
            // البطاقةُ المُدمجةُ شاهدٌ تاريخيٌّ: لا حقَّ لها في بابٍ ولا في رفعِ رفضٍ،
            // والحكمُ فيها يسبقُ كلَ قراءةٍ لسطرِ RADIUS لأنَّ اسمَها مضى مع الرابحِ.
            var open = Card(rows: true, creds: true, merged: true);
            var blocked = Card(live: true, rows: true, creds: true, rejected: true, merged: true);
            Assert.Equal(RadiusReconcilePolicy.Witness, Verdict(open));
            Assert.Equal(RadiusReconcilePolicy.Witness, Verdict(blocked));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.Witness));
        }

        [Fact]
        public void DeadCardWithoutRowsIsNothingToReconcile()
        {
            Assert.Equal(RadiusReconcilePolicy.Ok, Verdict(Card()));
        }

        [Fact]
        public void LiveCardWithoutAnyRowIsNamedButNeverProvisioned()
        {
            // لا سطرَ ولا سرٌّ: الإنشاءُ في الخلفيةِ يعني أنَّ المُصالحةَ تخترعُ كلمةَ مرورٍ
            // لم يرها أحدٌ، فهي تُبلِّغُ حرجاً بلا يدٍ وتتركُهُ لشاشةِ التجهيزِ.
            var f = Card(live: true);
            Assert.Equal(RadiusReconcilePolicy.NoAccount, Verdict(f));
            Assert.True(RadiusReconcilePolicy.IsCritical(RadiusReconcilePolicy.NoAccount));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.NoAccount));
        }

        [Fact]
        public void RowsWithoutPasswordAreReportedNotRepaired()
        {
            // سطرُ Simultaneous-Use وحدَهُ حسابٌ لا يقبلُ مصادقةً: لا تاريخَ يُصلَحُ عليهِ
            // ولا رفضٌ يُمحى، والقياسُ عندَ المالكِ لا عندَ الحلقةِ.
            var f = Card(live: true, rows: true, creds: false);
            Assert.Equal(RadiusReconcilePolicy.NoCredentials, Verdict(f));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.NoCredentials));
        }

        [Fact]
        public void FreeFlagIsABillingMarkNotAnIntentToServe()
        {
            // علامةُ «اشتراكٌ مجانيٌّ» لا كاتبَ لها في RADIUS (قُرِئَ المستودعُ 2026-12-21):
            // أربعةُ مواضعَ قراءةٌ في الواجهةِ والجردِ، ولا سطرٌ يمدُّ منها radcheck.
            // فالخطُّ المفتوحُ عليها ليس انحرافاً تُصلِحُهُ الحلقةُ، بل حالةٌ لا نيّةَ مكتوبةً لها.
            var f = Card(rows: true, creds: true, free: true, expiration: RadiusService.FormatExpiration(Now.AddDays(9)));
            Assert.Equal(RadiusReconcilePolicy.FreeLine, Verdict(f));
            Assert.Equal(RadiusReconcilePolicy.RepairNone, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.FreeLine));
        }

        // ── سطرُ التاريخِ: متى يكونُ بائتاً ومتى يكونُ ضجيجاً ──────────────────

        [Fact]
        public void ExpirationBehindTheRenewedEndDateIsRewritten()
        {
            // التجديدُ مدّدَ في القاعدةِ ولم يصلْ إلى radcheck: القطعُ التلقائيُّ سيقعُ على
            // التاريخِ القديمِ، فيُغلَقُ خطٌّ دفعَ صاحبُهُ قبلَ أوانِهِ.
            var f = Card(live: true, rows: true, creds: true,
                expiration: RadiusService.FormatExpiration(Now.AddDays(-2)), endDate: Now.AddDays(28));
            Assert.Equal(RadiusReconcilePolicy.DateStale, Verdict(f));
            Assert.Equal(RadiusReconcilePolicy.RepairExpiration, RadiusReconcilePolicy.RepairFor(RadiusReconcilePolicy.DateStale));
        }

        [Fact]
        public void DifferenceInsideTheToleranceIsNoiseNotDrift()
        {
            // دونَ التسامحِ لا إعادةَ كتابة: ثلاثُ مئةِ سطرٍ كلَّ ساعةٍ بلا انحرافٍ حقيقيٍّ
            // تملأُ سجلَّ التدقيقِ وتُسمُّ الفارقَ حالةً طبيعيةً.
            var f = Card(live: true, rows: true, creds: true,
                expiration: RadiusService.FormatExpiration(Now.AddDays(20).AddMinutes(Tol - 2)), endDate: Now.AddDays(20));
            Assert.Equal(RadiusReconcilePolicy.Ok, Verdict(f));
        }

        [Fact]
        public void MissingOrUnreadableExpirationCountsAsStale()
        {
            // سطرٌ لا يُقرَأُ ليس «بلا تاريخٍ» بل حزامٌ مزخرفٌ على بابٍ لا يُغلَقُ: القيمةُ
            // التي تفشلُ في التحليلِ تُستبدَلُ، لأنَّ القطعَ عندَ الانتهاءِ يعتمدُ عليها.
            Assert.True(RadiusReconcilePolicy.IsDateStale(null, Now.AddDays(5), Tol));
            Assert.True(RadiusReconcilePolicy.IsDateStale("غداً إن شاءَ الله", Now.AddDays(5), Tol));
            Assert.False(RadiusReconcilePolicy.IsDateStale(RadiusService.FormatExpiration(Now.AddDays(5)), Now.AddDays(5), Tol));
        }

        [Fact]
        public void TheParserReadsWhatThePanelWritesAndTheOperatorPaste()
        {
            Assert.True(RadiusReconcilePolicy.TryParseExpiration(
                RadiusService.FormatExpiration(new DateTime(2027, 1, 15, 23, 59, 59)), out var canonical));
            Assert.Equal(new DateTime(2027, 1, 15, 23, 59, 59), canonical);

            // «:=» السابقةُ في العمودِ أو في لقطةِ mysql: الفصلُ عندَ أولِ مساواةٍ لا الحكمُ عليها.
            Assert.True(RadiusReconcilePolicy.TryParseExpiration(":= 15 Jan 2027 23:59:59", out var prefixed));
            Assert.Equal(new DateTime(2027, 1, 15, 23, 59, 59), prefixed);

            Assert.True(RadiusReconcilePolicy.TryParseExpiration("2027-01-15", out var iso));
            Assert.Equal(new DateTime(2027, 1, 15, 0, 0, 0), iso);

            Assert.False(RadiusReconcilePolicy.TryParseExpiration("", out _));
            Assert.False(RadiusReconcilePolicy.TryParseExpiration("01/15/2027", out _));
        }

        // ── متى تتأخّرُ اليدُ ولا تُلغى ───────────────────────────────────────

        [Fact]
        public void RenewalInsideTheQuietWindowIsDeferredNotForgotten()
        {
            Assert.True(RadiusReconcilePolicy.IsWithinQuiet(Now.AddMinutes(-3), Now, 10));
            // الحدُّ لا يُجاوَزُ بالدقيقةِ الحاديةِ عشرةَ: بعدَها صارَ التجديدُ خبراً قديماً.
            Assert.False(RadiusReconcilePolicy.IsWithinQuiet(Now.AddMinutes(-10), Now, 10));
            Assert.False(RadiusReconcilePolicy.IsWithinQuiet(Now.AddMinutes(3), Now, 10));
            Assert.False(RadiusReconcilePolicy.IsWithinQuiet(null, Now, 10));
            // صفرٌ يلغي النافذةَ، ومن يلغيها يكتبُ في مُنتَصَفِ كتابةِ غيرِهِ.
            Assert.False(RadiusReconcilePolicy.IsWithinQuiet(Now.AddMinutes(-1), Now, 0));
        }

        [Fact]
        public void TheKnobsAreClampedBeforeAnyoneUsesThem()
        {
            // البيئةُ تُقرَأُ كما هي: رقمٌ سالِبٌ في MaxRepairs يعني سقفاً لا يُبلَعُ،
            // ودوريةُ دقيقةٍ واحدةٍ تعني حلقةً لا تنامُ على radcheck.
            Assert.Equal(0, RadiusReconcilePolicy.ClampMaxRepairs(-7));
            Assert.Equal(500, RadiusReconcilePolicy.ClampMaxRepairs(5000));
            Assert.Equal(5, RadiusReconcilePolicy.ClampInterval(1));
            Assert.Equal(1440, RadiusReconcilePolicy.ClampInterval(9999));
            Assert.Equal(0, RadiusReconcilePolicy.ClampQuietMinutes(-5));
            Assert.Equal(720, RadiusReconcilePolicy.ClampQuietMinutes(9000));
            Assert.Equal(1440, RadiusReconcilePolicy.ClampTolerance(9000));
        }

        [Fact]
        public void EveryVerdictHasAnArabicSentenceForTheScreen()
        {
            var verdicts = new[]
            {
                RadiusReconcilePolicy.OpenDoor, RadiusReconcilePolicy.Blocked, RadiusReconcilePolicy.NoAccount,
                RadiusReconcilePolicy.NoCredentials, RadiusReconcilePolicy.DateStale, RadiusReconcilePolicy.Orphan,
                RadiusReconcilePolicy.QuotaHold, RadiusReconcilePolicy.FreeLine, RadiusReconcilePolicy.Witness,
                RadiusReconcilePolicy.Ok
            };
            foreach (var v in verdicts)
            {
                var sentence = RadiusReconcilePolicy.Sentence(v);
                Assert.True(sentence.Length >= 5, $"حكمٌ بلا جملةٍ تُقرَأُ على الشاشةِ: {v}");
                Assert.True(HasArabic(sentence), $"جملةُ الحكمِ ليست عربيةً: {v} → {sentence}");
            }
            Assert.Equal("لا شيءَ", RadiusReconcilePolicy.RepairSentence(RadiusReconcilePolicy.RepairNone));
            Assert.Contains("Reject", RadiusReconcilePolicy.RepairSentence(RadiusReconcilePolicy.RepairDisable), StringComparison.Ordinal);
        }

        // ── قاعدةٌ موصدةٌ لا تعني صفراً ───────────────────────────────────────

        [Fact]
        public async Task UnreadableRadiusIsReportedAsUnknownNeverAsClean()
        {
            var r = await RadiusReconcileService.RunAsync(
                null, null, apply: true, take: 50, maxRepairs: 20, quietMinutes: 10,
                toleranceMinutes: 10, now: Now, ct: default);

            Assert.False(r.Reachable);
            // طُولِبَ بالإصلاحِ ورُدَّ بالجردِ: قاعدةٌ موصدةٌ لا تُغلِقُ باباً ولا تفتحُهُ.
            Assert.True(r.Apply);
            Assert.Equal(0, r.Cards);
            Assert.Equal(0, r.Critical);
            Assert.Equal(0, r.Repaired);
            Assert.True(r.Rows.Count == 0 && r.Orphans.Count == 0);
            // الجهلُ بصفرٍ يُطْمئنُ صاحبَهُ: الجملةُ تقولُ «لم تُقرَأْ» ولا تَدَّعي مطابقةً.
            Assert.Contains("مجهول", r.Note, StringComparison.Ordinal);
            Assert.Contains("لا كتابةَ", r.Note, StringComparison.Ordinal);
        }

        [Fact]
        public async Task NoConnectionStringMeansNoRowsAndNoInventedZero()
        {
            // بلا سطرِ اتصالٍ (تطويرٌ خارجَ Docker) ترجعُ القراءةُ فارغةً ولا ترمي: لو رمتْ
            // لسقطتِ الدورةُ كلُّها، ولو صمَتْ بلا علامةٍ لبدَت «لا انحرافَ» وهي «لا اتصالَ».
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string>()).Build();
            var radius = new RadiusService(configuration, NullLogger<RadiusService>.Instance);

            Assert.False(await radius.IsReachableAsync());
            Assert.Empty(await radius.GetIdentityStatesAsync());
        }

        // ── حواجزُ النصِّ المصدريِّ: ما لا يُرَى في الشاشةِ ────────────────────

        [Fact]
        public void TheReconcilerCarriesNoSqlOfItsOwn()
        {
            // كلُّ كتابةٍ تمرُّ عبرَ أفعالِ RadiusService المعروفةِ، فلا statement سادسٌ
            // يتسلّلُ في دورةٍ خلفيةٍ: من يريدُ أن يعرفَ ما تكتبُهُ المُصالحةُ يقرأُ ثلاثةَ أسماءٍ.
            // القراءةُ على الشيفرةِ وحدَها، لأنَّ التعليقاتَ تسمّي الجداولَ التي تُحرَّمُ عليها.
            var s = CodeOnly(RepoFile("Services", "RadiusReconcileService.cs"));
            foreach (var forbidden in new[] { "SELECT ", "INSERT ", "UPDATE ", "DELETE ", "radreply", "radacct", "MySqlConnection", "radpostauth" })
                Assert.DoesNotContain(forbidden, s, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("GetIdentityStatesAsync", s, StringComparison.Ordinal);
        }

        [Fact]
        public void RepairsAreLimitedToTheThreeNamedVerbs()
        {
            var s = CodeOnly(RepoFile("Services", "RadiusReconcileService.cs"));
            Assert.Contains("radius.DisableUser(target)", s, StringComparison.Ordinal);
            Assert.Contains("radius.EnableUser(target)", s, StringComparison.Ordinal);
            Assert.Contains("radius.UpdateExpiration(target", s, StringComparison.Ordinal);

            // لا إنشاءَ حسابٍ، ولا حذفَ هويةٍ، ولا لمسَ للسرعةِ أو الحصةِ: تلكَ قراراتُ شاشةٍ.
            foreach (var forbidden in new[] { "CreateUser", "DeleteUser", "UpdateSpeed", "UpdateQuota", "DisconnectUser", "SetSessionLimit" })
                Assert.DoesNotContain(forbidden, s, StringComparison.Ordinal);
        }

        [Fact]
        public void EverySpellingOfAnIdentityIsRepairedNotJustTheCardName()
        {
            // «user» و«user@sham.net» شخصٌ واحدٌ في عدِّ الجلساتِ: تمريرُ اسمِ البطاقةِ
            // وحدَهُ يتركُ realm آخرَ مفتوحاً بعدَ أن تقولَ المُصالحةُ «أُغلِقَ».
            var s = RepoFile("Services", "RadiusReconcileService.cs");
            Assert.Contains("RadiusService.IdentityKey", s, StringComparison.Ordinal);
            Assert.Contains("spellings.TryGetValue(pending.IdentityKey", s, StringComparison.Ordinal);
            Assert.Contains("foreach (var target in targets)", s, StringComparison.Ordinal);
        }

        [Fact]
        public void TheRepairPassIsCappedEvenWithBothGatesOpen()
        {
            var s = RepoFile("Services", "RadiusReconcileService.cs");
            Assert.Contains(".Take(maxRepairs)", s, StringComparison.Ordinal);
            Assert.Contains("SkippedByCeiling", s, StringComparison.Ordinal);
            // الأخطرُ أولاً: من يُعطى سقفاً صغيراً يريدُ الأبوابَ المسرِبةَ لا التواريخَ البائتةَ.
            Assert.Contains("OrderBy(r => Rank(r.Repair))", s, StringComparison.Ordinal);
        }

        [Fact]
        public void ReportModeNeverWritesEvenWhenItSeesDrift()
        {
            var body = MethodBody(RepoFile("Services", "RadiusReconcileService.cs"),
                "internal static async Task<RadiusReconcileReport> RunAsync");
            // الجردُ يخرجُ من الدورةِ قبلَ أن تصلَ اليدُ إلى أيِ بطاقةٍ.
            Assert.Contains("if (!apply)", body, StringComparison.Ordinal);
            var afterGuard = body.Substring(body.IndexOf("if (!apply)", StringComparison.Ordinal));
            Assert.Contains("return report;", afterGuard, StringComparison.Ordinal);
            Assert.DoesNotContain("radius.DisableUser", afterGuard.Substring(0, afterGuard.IndexOf("return report;", StringComparison.Ordinal)), StringComparison.Ordinal);
        }

        [Fact]
        public void BothGatesDefaultToFalseWhereverTheyAreDeclared()
        {
            var appsettings = RepoFile("appsettings.json");
            var compose = RepoFile("docker-compose.yml");
            var env = RepoFile(".env.example");
            foreach (var gate in new[] { "Enabled", "AutoRepair" })
            {
                Assert.Contains($"Radius__Reconcile__{gate}: ${{RADIUS_RECONCILE_{Snake(gate)}:-false}}", compose, StringComparison.Ordinal);
                Assert.Contains($"RADIUS_RECONCILE_{Snake(gate)}=false", env, StringComparison.Ordinal);
            }
            var block = JsonBlock(appsettings, "\"Reconcile\"");
            Assert.Contains("\"Enabled\": false", block, StringComparison.Ordinal);
            Assert.Contains("\"AutoRepair\": false", block, StringComparison.Ordinal);
        }

        [Fact]
        public void EveryKnobIsDeclaredWhereItIsRead()
        {
            var appsettings = RepoFile("appsettings.json");
            var compose = RepoFile("docker-compose.yml");
            var env = RepoFile(".env.example");
            var service = RepoFile("Services", "RadiusReconcileService.cs");
            var worker = RepoFile("Services", "RadiusReconcileWorker.cs");
            var block = JsonBlock(appsettings, "\"Reconcile\"");

            foreach (var key in new[] { "Enabled", "AutoRepair", "IntervalMinutes", "MaxRepairs", "QuietMinutes", "DateToleranceMinutes" })
            {
                // المفتاحُ بينِ اقتباسينِ: «MaxRepairsX» يحتوي «MaxRepairs» ولا يقرؤُهُ أحدٌ.
                Assert.Contains("\"" + key + "\"", block, StringComparison.Ordinal);
                // اسمُ المتغيّرِ داخلَ القوسينِ لا يسارَ السطرِ وحدَهُ: خطأُ طباعةٍ واحدٌ في
                // «RADIUS_RECONCILE_MAXREPAIRS» يجعلُ المفتاحَ يُقرَأُ من البيئةِ ولا يصلُ أبداً.
                Assert.Contains($"Radius__Reconcile__{key}: ${{RADIUS_RECONCILE_{Snake(key)}:-", compose, StringComparison.Ordinal);
                Assert.Contains($"RADIUS_RECONCILE_{Snake(key)}=", env, StringComparison.Ordinal);
                Assert.True(
                    service.Contains("Radius:Reconcile:" + key, StringComparison.Ordinal) ||
                    worker.Contains("Radius:Reconcile:" + key, StringComparison.Ordinal),
                    $"لا أحدَ يقرَأُ Radius:Reconcile:{key} — مفتاحٌ معلنٌ بلا سامعٍ.");
            }
        }

        [Fact]
        public void TheWorkerRunsOnlyWhenRegisteredAndStaysSilentWhenGatedOff()
        {
            var startup = RepoFile("Startup.cs");
            var worker = RepoFile("Services", "RadiusReconcileWorker.cs");

            Assert.Contains("services.AddHostedService<RadiusReconcileWorker>();", startup, StringComparison.Ordinal);
            Assert.DoesNotContain("//services.AddHostedService<RadiusReconcileWorker>();", startup, StringComparison.Ordinal);

            Assert.Contains("GetValue(\"Radius:Reconcile:Enabled\", false)", worker, StringComparison.Ordinal);
            Assert.Contains("GetValue(\"Radius:Reconcile:AutoRepair\", false)", worker, StringComparison.Ordinal);
            // مطفأٌ بلا صمتٍ: من أطفأَ البابَ يسمعُ في اللوجِ أنَّ الفارقَ لم يُجرَدْ.
            Assert.Contains("LogWarning", worker, StringComparison.Ordinal);
            // اليدُ تُمرَّرُ كما هي: الجردُ الدقيقُ يعملُ والإصلاحُ يتوقّفُ على AutoRepair.
            Assert.Contains("svc.ReconcileAsync(_autoRepair", worker, StringComparison.Ordinal);
        }

        [Fact]
        public void TheScopedServiceIsRegisteredNextToRadius()
        {
            var startup = RepoFile("Startup.cs");
            Assert.Contains("services.AddScoped<RadiusReconcileService>();", startup, StringComparison.Ordinal);
        }

        [Fact]
        public void EndpointsAreAdminOnlyAndAudited()
        {
            var c = RepoFile("Controllers", "RadiusController.cs");
            var report = EndpointBlock(c, "[HttpGet(\"reconcile\")]");
            var apply = EndpointBlock(c, "[HttpPost(\"reconcile/apply\")]");

            // م١ من #422: البابانِ قرأَا رمزَ الكتالوجِ مكانَ نصِّ الأدوارِ، فشرطُ «بيدِ
            // الإدارةِ وحدَها» يُثبَتُ بالسمةِ على البابِ وبأنَّ الرمزَ لا يملِكُهُ قالبٌ —
            // وإلا كانَ التحويلُ اتساعًا لا مساواةً، وهو ما تمنعُهُ مصفوفةُ التكافؤِ أيضًا.
            Assert.Contains("[HasPermission(\"radius.reconcile.view\")]", report, StringComparison.Ordinal);
            Assert.Contains("[HasPermission(\"radius.reconcile.apply\")]", apply, StringComparison.Ordinal);
            Assert.DoesNotContain("Roles =", report, StringComparison.Ordinal);
            Assert.DoesNotContain("Roles =", apply, StringComparison.Ordinal);
            var templates = RoleListRatchetTests.SeedGrants();
            foreach (var code in new[] { "radius.reconcile.view", "radius.reconcile.apply" })
                Assert.DoesNotContain(code, templates.Values.SelectMany(c3 => c3), StringComparer.Ordinal);
            Assert.Contains("ReconcileAsync(false, take)", report, StringComparison.Ordinal);
            Assert.Contains("ReconcileAsync(true, take)", apply, StringComparison.Ordinal);

            // الجردُ لا يُبلِّغُ عن نفسِهِ: لا سجلَّ في القراءةِ، وكلُ كتابةٍ سطرٌ في التدقيقِ.
            Assert.DoesNotContain("_audit.Log", report, StringComparison.Ordinal);
            Assert.Contains("_audit.Log(\"RadiusReconcile\"", apply, StringComparison.Ordinal);
            Assert.Contains("is < 1 or > 500", apply, StringComparison.Ordinal);
        }

        [Fact]
        public void TheRunbookPointsAtTheRealGatesAndTheRealLogLine()
        {
            // الدليلُ الذي لا يُقرأُ من اللوجِ لا يُقرأُ وقتَ الحادثِ: سطرُ البحثِ في
            // docs/runbooks لا بدَّ أن يكونَ الحرفَ الذي يكتبُهُ العاملُ، لا صيغةً تُشبِهُهُ.
            var doc = RepoFile("docs", "runbooks", "radius-drift-reconcile.md");
            var worker = RepoFile("Services", "RadiusReconcileWorker.cs");

            foreach (var knob in new[] { "RADIUS_RECONCILE_ENABLED", "RADIUS_RECONCILE_AUTO_REPAIR" })
                Assert.Contains(knob, doc, StringComparison.Ordinal);
            Assert.Contains("/api/Radius/reconcile", doc, StringComparison.Ordinal);
            Assert.Contains("Auth-Type := Reject", doc, StringComparison.Ordinal);

            // كلُّ ما يُطلَبُ من المشغّلِ البحثُ عنهُ موجودٌ فعلاً في الشيفرةِ.
            var logPrefix = "مُصالحةُ RADIUS";
            Assert.Contains(logPrefix, worker, StringComparison.Ordinal);
            Assert.Contains(logPrefix, doc, StringComparison.Ordinal);
        }

        // ── أدواتُ القراءةِ ────────────────────────────────────────────────────
        private static string Snake(string key)
        {
            var b = new StringBuilder();
            foreach (var ch in key)
            {
                if (char.IsUpper(ch) && b.Length > 0) b.Append('_');
                b.Append(char.ToUpperInvariant(ch));
            }
            return b.ToString();
        }

        private static string RepoFile(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            var path = Path.Combine(pieces.ToArray());
            Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ المُصالحةِ بلا مرجعٍ.");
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

        /// <summary>هل في الجملةِ حرفٌ عربيٌّ؟ الشاشةُ كلها للعاملِ العربيِّ، والوصفُ اللاتينيُّ فيها شذوذٌ.</summary>
        private static bool HasArabic(string text)
        {
            foreach (var ch in text)
                if (ch >= '\u0600' && ch <= '\u06FF') return true;
            return false;
        }

        /// <summary>الشيفرةُ وحدها: ما يبقى بعدَ إسقاطِ الأسطرِ المعلَّقةِ وتذييلِها في السطرِ.</summary>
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

        /// <summary>من سطرِ التوقيعِ إلى القوسِ المغلِقِ باحتسابِ العمقِ: جسمُ الطريقةِ لا نصٌّ صدفةً.</summary>
        private static string MethodBody(string source, string signature)
        {
            var at = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم يُوجَدْ التوقيعُ: {signature}");
            var open = source.IndexOf('{', at);
            Assert.True(open > at);
            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(at, i - at + 1);
                }
            }
            throw new InvalidOperationException("توقيعٌ بلا قوسٍ مُغلِقٍ: " + signature);
        }

        /// <summary>كتلةُ نقطةِ النهايةِ: من وصفِ المسارِ إلى أوّلِ مسارٍ بعدهُ أو نهايةِ الملفِ.</summary>
        private static string EndpointBlock(string source, string route)
        {
            var at = source.IndexOf(route, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم تُعلَنَ نقطةُ النهايةِ: {route}");
            var next = source.IndexOf("[Http", at + route.Length, StringComparison.Ordinal);
            return next < 0 ? source.Substring(at) : source.Substring(at, next - at);
        }

        /// <summary>وعاءُ JSON بأقواسِهِ: من مفتاحِ القسمِ إلى قوسِهِ المغلِقِ، ليقْرَأَ الحارسُ القسمَ لا صُدفةً في ملفٍ آخرَ.</summary>
        private static string JsonBlock(string source, string key)
        {
            var at = source.IndexOf(key, StringComparison.Ordinal);
            Assert.True(at >= 0, $"لم يُوجَدْ القسمُ: {key}");
            var open = source.IndexOf('{', at);
            Assert.True(open > at);
            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(open, i - open + 1);
                }
            }
            throw new InvalidOperationException("قسمٌ بلا قوسٍ مُغلِقٍ: " + key);
        }
    }
}
