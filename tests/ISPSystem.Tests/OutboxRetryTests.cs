using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ إعادةِ محاولةِ صندوقِ الرسائلِ الخارجة (#254 — البند 2.5).
    ///
    /// نصفانِ في ملفٍ واحدٍ: سياسةٌ ساكنةٌ تُمتَحَنُ بالقيمِ لا بالوصفِ
    /// (<see cref="OutboxRetryPolicy"/>)، وحواجزُ تقرأُ النصَّ المصدريَّ للترقيةِ
    /// والعامِلِ لأنَّ الخطأَ هناك لا يُرى اختباراً — عمودٌ بلا فهرسٍ يجعلُ المسحَ
    /// يمسحُ الصندوقَ كلَّهُ، ومرتبةُ الخطواتِ إنقلبتْ لأُرسلَ خبرٌ عمرُهُ أسبوعانِ.
    /// القياسُ الذي صاغَ السياسةَ على الإنتاجِ 2026-12-21: 99 سطراً معلّقاً من عصرِ
    /// رابطِ واتسابِ (82 تفعيلاً، 14 ترحيباً، تجديدٌ، فواتيرُ) أعمارُها 7–18 يوماً،
    /// ولا سطرٌ «فشلتْ» واحدٌ بعدَ التحوّلِ إلى الجسرِ — فالعلّةُ التقادمُ لا التعثّرُ.
    /// </summary>
    public class OutboxRetryTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 21, 12, 0, 0);

        private static string RepoFile(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            var path = Path.Combine(pieces.ToArray());
            Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ إعادةِ المحاولةِ بلا مرجعٍ.");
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

        // ── السَّلَّمُ والسقفُ ────────────────────────────────────────────────

        [Fact]
        public void BackoffWidensThenHoldsAtTheLastStep()
        {
            Assert.Equal(2, OutboxRetryPolicy.BackoffMinutes(1, null));
            Assert.Equal(10, OutboxRetryPolicy.BackoffMinutes(2, null));
            Assert.Equal(30, OutboxRetryPolicy.BackoffMinutes(3, null));
            Assert.Equal(120, OutboxRetryPolicy.BackoffMinutes(4, null));
            // بعدَ آخرِ درجةٍ لا نموَّ: مزوّدٌ ميتٌ يُقرَعُ كلَّ ساعتينِ لا كلَّ ساعةٍ إلى الأبدِ.
            Assert.Equal(120, OutboxRetryPolicy.BackoffMinutes(9, null));
            Assert.True(OutboxRetryPolicy.BackoffMinutes(0, new[] { 0 }) == 1,
                "صفرٌ أو سالبٌ في السَّلَّمِ يخلقُ حلقةً لا تنامُ.");
        }

        [Fact]
        public void NextAttemptVanishesWhenTheCeilingIsReached()
        {
            Assert.Null(OutboxRetryPolicy.NextAttempt(Now, 0, 5, null));
            Assert.Equal(Now.AddMinutes(2), OutboxRetryPolicy.NextAttempt(Now, 1, 5, null));
            Assert.Equal(Now.AddMinutes(120), OutboxRetryPolicy.NextAttempt(Now, 4, 5, null));
            Assert.Null(OutboxRetryPolicy.NextAttempt(Now, 5, 5, null));
            Assert.Null(OutboxRetryPolicy.NextAttempt(Now, 7, 5, null));
        }

        [Fact]
        public void RetirementCeilingIsTheOnlyThingThatClosesAnOldRow()
        {
            var old = Now.AddDays(-11);
            Assert.True(OutboxRetryPolicy.IsPastRetirement(old, Now, 72));
            Assert.False(OutboxRetryPolicy.IsPastRetirement(Now.AddHours(-71), Now, 72),
                "رسالةٌ لم يمرَّ عليها النافذةُ ما زالتْ خبراً صالحاً.");
            Assert.False(OutboxRetryPolicy.IsPastRetirement(old, Now, 0),
                "صفرٌ في السقفِ يعني لا تقاعدَ — قرارُ المالكِ لا قرارُ الكودِ.");
            Assert.False(OutboxRetryPolicy.IsPastRetirement(Now.AddDays(1), Now, 72),
                "ساعةُ الخادمِ الراجعةُ لا تُغلقُ صندوقاً كاملاً في دورةٍ واحدةٍ.");
        }

        // ── بصمةُ الحدثِ تُقرأُ من المفتاحِ ──────────────────────────────────

        [Theory]
        [InlineData("activation:54:202701111200", 2027, 1, 11, 12, 0)]
        [InlineData("expiry:9:20270112", 2027, 1, 12, 0, 0)]
        [InlineData("renewal:394:202701121200", 2027, 1, 12, 12, 0)]
        public void StampIsReadFromTheTailOfTheDedupeKey(string key, int y, int mo, int d, int h, int mi)
        {
            Assert.True(OutboxRetryPolicy.TryReadStamp(key, out var stamp),
                $"البصمةُ «{key}» لا تُقرَأُ — المفتاحُ تغيّرَ شكلُهُ والرسائلُ تُبطلُ نفسَها.");
            Assert.Equal(new DateTime(y, mo, d, h, mi, 0), stamp);
        }

        [Theory]
        [InlineData("invoice:239")]
        [InlineData("welcome:402")]
        [InlineData("activation:54")]
        [InlineData("")]
        [InlineData(null)]
        public void AbsentStampIsNotEvidenceOfAge(string key)
        {
            Assert.False(OutboxRetryPolicy.TryReadStamp(key, out _));
            // لا بصمةَ ولا موعدٌ = لا دليلَ على التقادمِ، فلا تُغلَقُ رسالةٌ بالتخمينِ.
            Assert.Null(OutboxRetryPolicy.StaleReason("Activation", key, true, Now.AddDays(30), null));
        }

        // ── الواقعُ يُبطلُ النصَّ ────────────────────────────────────────────

        [Fact]
        public void PaidInvoiceIsNeverAnnouncedAgain()
        {
            var reason = OutboxRetryPolicy.StaleReason("Invoice", "invoice:239", true, null, true);
            Assert.NotNull(reason);
            Assert.Contains("سُدِّدت", reason, StringComparison.Ordinal);
            Assert.Null(OutboxRetryPolicy.StaleReason("Invoice", "invoice:239", true, null, false));
            Assert.True(OutboxRetryPolicy.StaleReason("Invoice", "invoice:239", true, null, null) == null,
                "لا علمَ بالسدادِ لا يجوزُ أن يكونَ مانعاً — التقادمُ وحدَهُ يحكمُ.");
        }

        [Fact]
        public void MovedSubscriptionEndDateRetiresTheOldNews()
        {
            var keyed = "activation:54:202701111200";
            Assert.Null(OutboxRetryPolicy.StaleReason("Activation", keyed, true,
                new DateTime(2027, 1, 11, 12, 0, 0), null));
            var renewed = OutboxRetryPolicy.StaleReason("Activation", keyed, true,
                new DateTime(2027, 2, 11, 12, 0, 0), null);
            Assert.NotNull(renewed);
            Assert.Contains("تجدّدَ", renewed, StringComparison.Ordinal);

            // تنبيهُ الانتهاءِ يحتملُ تحرّكَ الساعةِ داخلَ اليومِ، لا انتقالَ اليومِ.
            Assert.Null(OutboxRetryPolicy.StaleReason("Expiry", "expiry:9:20270112", true,
                new DateTime(2027, 1, 12, 18, 30, 0), null));
            Assert.NotNull(OutboxRetryPolicy.StaleReason("Expiry", "expiry:9:20270112", true,
                new DateTime(2027, 1, 14, 6, 0, 0), null));
        }

        [Fact]
        public void DeletedSubjectIsRetiredForEveryKind()
        {
            foreach (var kind in new[] { "Welcome", "Activation", "Expiry", "Expired", "Renewal", "Invoice" })
            {
                var reason = OutboxRetryPolicy.StaleReason(kind, $"{kind.ToLowerInvariant()}:7", false, null, null);
                Assert.NotNull(reason);
                Assert.Contains("حُذف", reason, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void WelcomeSurvivesAsLongAsTheClientExists()
        {
            // لا موعدَ في نصِّ الترحيبِ: لا تاريخَ يُبطِلُهُ، والتقادمُ وحدَهُ هو الحكمُ.
            Assert.Null(OutboxRetryPolicy.StaleReason("Welcome", "welcome:402", true, Now.AddDays(-9), null));
        }

        // ── إعداداتٌ معطوبةٌ لا تُسقطُ القناةَ ──────────────────────────────

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("ثلاثة")]
        [InlineData("0,-5")]
        public void ABrokenLadderFallsBackToTheDefaults(string raw)
        {
            Assert.Equal(OutboxRetryPolicy.DefaultBackoffMinutes, OutboxRetryPolicy.ParseBackoff(raw));
        }

        [Fact]
        public void AConfiguredLadderIsHonouredExactly()
        {
            Assert.Equal(new[] { 1, 5 }, OutboxRetryPolicy.ParseBackoff("1, 5"));
            Assert.Equal(5, OutboxRetryPolicy.BackoffMinutes(2, new[] { 1, 5 }));
        }

        [Fact]
        public void ClampsKeepEveryKnobInsideUsefulRange()
        {
            Assert.Equal(1, OutboxRetryPolicy.ClampAttempts(0));
            Assert.Equal(20, OutboxRetryPolicy.ClampAttempts(9999));
            Assert.Equal(1, OutboxRetryPolicy.ClampBatch(0));
            Assert.Equal(200, OutboxRetryPolicy.ClampBatch(5000));
            Assert.Equal(1, OutboxRetryPolicy.ClampSweepMinutes(0));
            Assert.Equal(1440, OutboxRetryPolicy.ClampSweepMinutes(100000));
        }

        // ── الحواجزُ على النصِّ المصدريِّ ────────────────────────────────────

        [Fact]
        public void ColumnAndIndexArriveIdempotently()
        {
            var upgrader = RepoFile("Data", "DatabaseUpgrader.cs");
            Assert.Contains("ADD COLUMN NextAttemptAt datetime(6) NULL", upgrader, StringComparison.Ordinal);
            Assert.Contains("if (TableExists(\"OutboxMessages\") && !ColumnExists(\"OutboxMessages\", \"NextAttemptAt\"))",
                upgrader, StringComparison.Ordinal);
            Assert.Contains("CreateIndex(\"OutboxMessages\", \"IX_OutboxMessages_Status_NextAttemptAt\"",
                upgrader, StringComparison.Ordinal);
            // القاعدةُ الجديدةُ تُبنىُ بالعمودِ لا بالترقيةِ بعدَ البناءِ، وإلّا كانَ الفهرسُ
            // العمودُ مذكورٌ مرّتينِ: في عبارةِ إنشاءِ الجدولِ وفي ALTER، لئلّا يولدَ فراغٌ بلا عمودٍ.
            Assert.Contains("NextAttemptAt datetime(6) NULL,", upgrader, StringComparison.Ordinal);
        }

        [Fact]
        public void SweepRetiresBeforeItResends()
        {
            var service = RepoFile("Services", "MessagingService.cs");
            var body = MethodBody(service, "SweepAsync");
            var retire = body.IndexOf("StatusExpired", StringComparison.Ordinal);
            var retry = body.IndexOf("DeliverAsync(c, db, row, row.Body)", StringComparison.Ordinal);
            Assert.True(retire >= 0 && retry > retire,
                "المسحُ يعيدُ الإرسالَ قبلَ أن يُقفلَ القديمَ — رسالةٌ عمرُها أسبوعانِ تخرجُ اليومَ.");
            Assert.Contains("m.Attempts < plan.MaxAttempts", body, StringComparison.Ordinal);
            Assert.Contains("m.NextAttemptAt == null || m.NextAttemptAt <= now", body, StringComparison.Ordinal);
            Assert.Contains("m.Provider == ProviderHttp", body, StringComparison.Ordinal);
        }

        [Fact]
        public void FailedDeliveryIsScheduledOrClosedNeverLeftHanging()
        {
            var service = RepoFile("Services", "MessagingService.cs");
            var schedule = MethodBody(service, "ScheduleNextAttempt");
            Assert.Contains("OutboxRetryPolicy.NextAttempt(DateTime.Now, row.Attempts, plan.MaxAttempts, plan.Backoff)",
                schedule, StringComparison.Ordinal);
            Assert.Contains("أُغلِقتْ بعد", schedule, StringComparison.Ordinal);

            var deliver = MethodBody(service, "DeliverAsync");
            Assert.Contains("row.NextAttemptAt = null;", deliver, StringComparison.Ordinal);
            Assert.True(Regex.Count(deliver, "ScheduleNextAttempt\\(row\\)") == 2,
                "فرعُ الفشلِ الذي لا يحجزُ موعداً يبقى صفّاً معلّقاً إلى الأبدِ.");
        }

        [Fact]
        public void TheWorkerLoopsButNeverWritesOutsideTheOutbox()
        {
            var worker = RepoFile("Services", "OutboxRetryWorker.cs");
            var startup = RepoFile("Startup.cs");
            // السطرُ نفسُهُ معلقاً بتعليقةٍ يبقى «يحتوي» النصَّ — الحارسُ الذي يقيسُ
            // الاحتواءَ لا الإعلانَ يفشلُ في أولِ تعطيلٍ حرفيٍّ للعاملِ.
            var registration = startup.Replace("\r\n", "\n").Split('\n')
                .FirstOrDefault(l => l.Contains("AddHostedService<OutboxRetryWorker>"));
            Assert.NotNull(registration);
            Assert.StartsWith("services.AddHostedService<OutboxRetryWorker>();", registration.Trim());
            Assert.Contains("SweepAsync()", worker, StringComparison.Ordinal);
            Assert.Contains("catch (Exception ex)", worker, StringComparison.Ordinal);
            foreach (var forbidden in new[] { "DELETE FROM", "ExecuteDelete", "TRUNCATE", "Payments", "Ledger" })
                Assert.DoesNotContain(forbidden, worker, StringComparison.Ordinal);
        }

        [Fact]
        public void KnobsAreDeclaredOnceAndDocumented()
        {
            var appsettings = RepoFile("appsettings.json");
            var compose = RepoFile("docker-compose.yml");
            var env = RepoFile(".env.example");
            foreach (var key in new[] { "MaxAttempts", "BackoffMinutes", "RetireAfterHours" })
            {
                // المفتاحُ بينِ اقتباسينِ: «MaxAttemptsX» يحتوي «MaxAttempts» ولا يقرؤُهُ أحدٌ.
                Assert.Contains("\"" + key + "\"", appsettings, StringComparison.Ordinal);
                Assert.Contains("Messaging__Retry__" + key + ":", compose, StringComparison.Ordinal);
            }
            Assert.Contains("MESSAGING_RETRY_MAX_ATTEMPTS=", env, StringComparison.Ordinal);
            Assert.Contains("MESSAGING_RETIRE_AFTER_HOURS=", env, StringComparison.Ordinal);
        }

        [Fact]
        public void TheExpiredStatusIsNamedOnTheScreenNotOnlyInTheRow()
        {
            var service = RepoFile("Services", "MessagingService.cs");
            Assert.Contains("public const string StatusExpired = \"Expired\";", service, StringComparison.Ordinal);
            Assert.Contains("StatusExpired => \"انقضتْ\"", MethodBody(service, "LabelStatus"), StringComparison.Ordinal);
            // الشاشةُ تقرأُ الحالةَ من ملخّصِ القناةِ: لا رقمٌ ثانٍ يخفيه المحاسبُ عن نفسِه.
            Assert.Contains("يعيدُ المحاولةَ", service, StringComparison.Ordinal);
        }

        /// <summary>
        /// جسمُ طريقةٍ C# بأقواسِها: من سطرِ توقيعِها — وصِفُها أوّلُ ما فيهِ — إلى
        /// قوسِها المغلِقِ. البحثُ عن الاسمِ متبوعاً بقوسٍ أينما كانَ يقعُ أولاً في موضعِ
        /// النداءِ داخلَ الطريقةِ السابقةِ، فيُقرأُ جسمٌ لا علاقةَ لهُ بالعقدِ.
        /// </summary>
        private static string MethodBody(string source, string name)
        {
            var pattern = new Regex(
                @"^[ \t]*(?:public|private|internal|protected)[ \t][^\n=;]*\b" + Regex.Escape(name) + @"\s*\(",
                RegexOptions.Multiline);
            var hit = pattern.Match(source);
            Assert.True(hit.Success, $"الطريقةُ «{name}» غيرُ معلنةٍ — العقدُ تغيّرَ اسمُهُ أو زالَ.");
            var open = source.IndexOf('{', hit.Index);
            Assert.True(open > 0, $"لا جسمَ للطريقةِ «{name}».");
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
            throw new InvalidOperationException($"قوسا الطريقةِ «{name}» غيرُ متوازنينِ.");
        }
    }
}
