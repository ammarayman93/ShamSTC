using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// عقدُ أ.1 (#266): ما تقرأُهُ العينُ في «الاشتراك سارٍ حتى» هو ما في القاعدةِ بعدَ
    /// التمديدِ لا قبلَهُ، حرفيّاً بالدقيقة.
    ///
    /// القياسُ الذي كُتبَ هذا العقدُ عليهِ (الإنتاجُ، قراءةٌ فقط، 2026-12-21): 52 سطراً
    /// من <c>outboxmessages</c> من عائلتَي Renewal/Activation — تاريخُ السطرِ يساوي
    /// <c>subscriptions.EndDate</c> في 52/52، ويساوي <c>subscriptionrenewals.NewEndDate</c>
    /// للتجديدِ صاحبِ الرسالةِ في النافذةِ نفسها، وستةُ صفوفٍ بدتْ مخالفةً كلها لاشتراكٍ
    /// واحدٍ (230) لهُ ثلاثُ لقطاتٍ في النافذةِ فلا مقابلَ واحدٍ للرسالةِ.
    ///
    /// لأنَّ المركِّبَ يقرأُ من نطاقٍ جديدٍ (<see cref="MessagingService"/>) لا من الكيانِ
    /// الملتقَّتِ في الشاشةِ، فشرطُ الصحةِ ليس التنسيقَ وحدَهُ بلِ الترتيبُ: مَن نادى قبلَ
    /// الالتزامِ يقرأُ التاريخَ القديمَ ويكتبُهُ بثقةٍ في رسالةِ مالٍ مقبوضٍ — لذلكَ حاجزُ
    /// الشيفرةِ المصدريَّةِ هنا ليس زينةً.
    /// </summary>
    public class RenewalMessageDateTests
    {
        private static readonly Regex UntilDate =
            new Regex("حتى (\\d{4})-(\\d{2})-(\\d{2}) (\\d{2}):(\\d{2})");

        // ── التركيبُ نفسُهُ، بالدقيقةِ ────────────────────────────────────────

        [Theory]
        // دورةٌ حيّةٌ تُمدَّدُ من نهايةِها
        [InlineData(2027, 1, 19, 12, 0)]
        // دورةٌ ميتةٌ منذُ أشهرٍ جُدِّدَتْ: ما في القاعدةِ هو المرجعُ، لا «الآن»
        [InlineData(2026, 8, 12, 12, 0)]
        // يومٌ بلا ساعةٍ وصلَ من مُنتقيِ الشاشةِ ولو لم تُصلِحْهُ اللوحةُ
        [InlineData(2027, 2, 1, 0, 0)]
        [InlineData(2027, 3, 31, 23, 59)]
        public void RenewalPrintsExactlyTheStoredEnd(int y, int mo, int d, int h, int mi)
        {
            var end = new DateTime(y, mo, d, h, mi, 0);
            var (body, stamp) = Compose(MessagingService.KindRenewal, end);

            Assert.Contains("تم تجديد اشتراكك", body);

            var m = Assert.Single(UntilDate.Matches(body).Cast<Match>().ToList());
            var printed = new DateTime(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), 0);
            Assert.Equal(end, printed);
            Assert.Equal(end, stamp);
        }

        [Fact]
        public void ActivationAndRenewalAgreeOnTheDateAndDifferOnTheWords()
        {
            var end = new DateTime(2027, 1, 19, 12, 0, 0);
            var (renewal, renewalStamp) = Compose(MessagingService.KindRenewal, end);
            var (activation, activationStamp) = Compose(MessagingService.KindActivation, end);

            Assert.Contains("سارٍ حتى 2027-01-19 12:00", renewal);
            Assert.Contains("صالح حتى 2027-01-19 12:00", activation);
            Assert.Equal(renewalStamp, activationStamp);
        }

        [Fact]
        public void TheDedupeKeyAndTheSentenceComeFromOneReading()
        {
            // بصمةُ المفتاحِ هي تاريخُ الانتهاءِ نفسه: لو قرأَ أحدهما من «الآن» لكانَ
            // تجديدٌ واحدٌ يكتبُ سطرينِ عن دورةٍ واحدةٍ، أو يبتلعُ دورةً ثانيةً بمفتاحٍ مألوفٍ.
            var end = new DateTime(2027, 4, 8, 12, 0, 0);
            var (_, stamp) = Compose(MessagingService.KindRenewal, end);
            Assert.Equal("202704081200", stamp.ToString("yyyyMMddHHmm"));
        }

        // ── حسابُ التمديدِ: لا «سارٍ حتى» في ماضٍ ────────────────────────────

        [Fact]
        public void RenewalOfAnExpiredCycleAnchorsOnTodayNotOnTheDeadEnd()
        {
            var now = DateTime.Now;
            var dead = now.AddDays(-75);
            var extended = SubscriptionService.ExtendEndAtNoon(dead, 30);

            Assert.True(extended > now,
                "اشتراكٌ ماتَ قبلْ شهرينِ إذا جُدِّدَ لا يجوزُ أن يخرجَ بتاريخٍ ميّتٍ.");
            Assert.Equal(now.Date.AddDays(30).AddHours(12), extended);
        }

        [Fact]
        public void RenewalOfALiveCycleAnchorsOnItsOwnEnd()
        {
            var live = DateTime.Now.AddDays(9);
            Assert.Equal(live.Date.AddDays(30).AddHours(12),
                SubscriptionService.ExtendEndAtNoon(live, 30));
        }

        // ── الترتيبُ في الشيفرةِ: المركِّبُ يقرأُ من القاعدةِ ──────────────────

        [Theory]
        [InlineData("Controllers/ClientsController.cs")]
        [InlineData("Controllers/SubscriptionsController.cs")]
        [InlineData("Services/PaymentService.cs")]
        public void EveryRenewalMessageIsComposedAfterTheCommit(string relative)
        {
            var code = CodeOnly(RepoFile(relative));
            var calls = Enumerable.Range(0, code.Length)
                .Where(i => i + "EnqueueRenewalAsync(".Length <= code.Length
                            && code.Substring(i, "EnqueueRenewalAsync(".Length) == "EnqueueRenewalAsync(")
                .ToList();
            Assert.NotEmpty(calls);

            foreach (var at in calls)
            {
                var block = EnclosingMethod(code, at);
                var before = block.Substring(0, block.IndexOf("EnqueueRenewalAsync(", StringComparison.Ordinal));
                Assert.Contains("Commit(", before);
                Assert.Contains("SaveChangesAsync(", before);
            }
        }

        // ── أدواتُ القراءةِ ───────────────────────────────────────────────────

        private static (string Body, DateTime Stamp) Compose(string kind, DateTime end)
        {
            var svcType = typeof(MessagingService);
            var svc = Activator.CreateInstance(svcType, new object?[] { null, null, null, null, null });
            Assert.NotNull(svc);

            var channelType = svcType.GetNestedType("Channel", BindingFlags.NonPublic);
            Assert.NotNull(channelType);
            var channel = Activator.CreateInstance(channelType!, nonPublic: true);
            Assert.NotNull(channel);
            Set(channelType!, channel, "Renewal", true);
            Set(channelType!, channel, "Activation", true);
            Set(channelType!, channel, "PortalUrl", "");
            Set(channelType!, channel, "Brand", CompanyBrand.From(new Dictionary<string, string>()));

            var sub = new Subscription
            {
                Id = 394,
                ClientId = 17,
                StartDate = end.AddYears(-1),
                EndDate = end,
                Client = new Client
                {
                    Id = 17,
                    FullName = "أبو سامر",
                    Username = "abosamer",
                    Phone = "0999000111"
                },
                Plan = new Plan { Id = 3, Name = "عشرون ميغا" }
            };

            var compose = svcType.GetMethod("Compose", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(compose);
            var composed = compose!.Invoke(svc, new object?[] { channel, kind, sub, null });
            Assert.NotNull(composed);

            var composedType = svcType.GetNestedType("Composed", BindingFlags.NonPublic);
            Assert.NotNull(composedType);
            var body = (string?)composedType!.GetField("Body")?.GetValue(composed);
            var stamp = (DateTime?)composedType.GetField("Stamp")?.GetValue(composed);

            Assert.False(string.IsNullOrWhiteSpace(body), "لم يُركَّبْ نصٌّ — العقدةُ صارتْ بلا رسالةٍ.");
            return (body!, stamp!.Value);
        }

        private static void Set(Type type, object instance, string field, object value)
        {
            var f = type.GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(f);
            f!.SetValue(instance, value);
        }

        private static string EnclosingMethod(string code, int index)
        {
            var starts = new List<int>();
            var sig = new Regex(@"\n[ ]{8}(?:public|private|protected|internal|\[Http|\[HasPermission|\[Authorize)");
            foreach (Match m in sig.Matches(code))
            {
                var at = m.Index + 1;
                if (at < index) starts.Add(at);
            }
            Assert.NotEmpty(starts);
            var from = starts[^1];
            var to = code.IndexOf("\n        [Http", from + 1, StringComparison.Ordinal);
            if (to < 0 || to < index) to = Math.Min(code.Length, from + 20000);
            return code.Substring(from, to - from);
        }

        private static string CodeOnly(string source) =>
            string.Join("\n", source.Split('\n')
                .Where(line => !Regex.IsMatch(line, @"^\s*(//|/\*|\*)"))
                .Select(line => Regex.Replace(line, "//.*$", "")));

        private static string RepoFile(params string[] parts)
        {
            var pieces = new List<string> { RepositoryRoot() };
            pieces.AddRange(parts);
            var path = Path.Combine(pieces.ToArray());
            Assert.True(File.Exists(path), $"لم يُقرَأْ {string.Join("/", parts)} — عقدُ التاريخِ بلا مرجعٍ.");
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
    }
}
