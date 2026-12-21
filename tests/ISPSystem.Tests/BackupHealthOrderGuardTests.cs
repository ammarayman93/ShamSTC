using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ISPSystem.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ISPSystem.Tests
{
    /// <summary>
    /// الحاجزُ الذي يقيّد <c>/health/backup</c> لا يسألُ ترويسةً ولا توكنساً — يسألُ
    /// <c>Connection.RemoteIpAddress</c> وحدهُ. تلكَ الخاصيةُ هي التي يكتبها
    /// <c>UseForwardedHeaders()</c> من <c>X-Forwarded-For</c> متى جاءَ المُرسِلُ من شبكةٍ
    /// موثوقةٍ، فترتيبُ الوسائطِ هو الحكمُ: بعدَهُ يقرأُ الحاجزُ عنواناً من رأسِ الطالبِ،
    /// وقبلَهُ يقرأُ طرفَ TCP. الاختباراتُ تُعيدُ إنتاجَ الترتيبينِ على الوسائطِ الحقيقيةِ
    /// ([Startup.cs:587] و[:590] و[:630]، قيسَ 2026-12-21)، لأنَّ حارسَ النصِّ وحدَهُ
    /// يثبتُ ترتيباً ولا يثبتُ أنَّ الترتيبَ القديمَ كانَ يُخرَقُ.
    /// </summary>
    public class BackupHealthOrderGuardTests
    {
        private const string DockerNeighbour = "172.18.0.5";      // حاويةٌ على شبكةِ دوكر
        private const string PublicPeer = "203.0.113.9";           // عنوانٌ غيرُ موثوقٍ
        private const string DeclaredAllowed = "10.20.30.40";      // في Backup:HealthAllowedIps

        private static string RepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
                directory = directory.Parent;
            Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
            return directory!.FullName;
        }

        private static string StartupText()
        {
            var path = Path.Combine(RepositoryRoot(), "Startup.cs");
            Assert.True(File.Exists(path), "لم يُقرَأْ Startup.cs — شرطُ ترتيبِ الوسائطِ بلا مرجعٍ.");
            return File.ReadAllText(path);
        }

        /// <summary>إعدادُ الترويساتِ المنقولِ كما في الإنتاجِ: loopback واصلٌ، والخاصُّ موثوقٌ.</summary>
        private static ForwardedHeadersOptions ProductionOptions()
        {
            var options = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
            };
            options.KnownProxies.Clear();
            options.KnownNetworks.Clear();
            options.KnownProxies.Add(IPAddress.Loopback);
            options.KnownProxies.Add(IPAddress.IPv6Loopback);
            foreach (var range in new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" })
            {
                var parts = range.Split('/');
                options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
                    IPAddress.Parse(parts[0]), int.Parse(parts[1])));
            }
            return options;
        }

        private static DefaultHttpContext Request(IPAddress peer, string? forwardedFor)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = peer;
            context.Request.Method = "GET";
            context.Request.Path = "/health/backup";
            if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            return context;
        }

        /// <summary>يجري المسارَ بترتيبٍ محدّدٍ ويرجعُ (رمزُ الردِّ، هل وصلَ نقطةَ النهايةِ).</summary>
        private static async Task<(int Status, bool ReachedEndpoint)> Run(bool restrictionFirst, IPAddress peer, string? forwardedFor)
        {
            var reached = false;
            RequestDelegate endpoint = _ =>
            {
                reached = true;
                return Task.CompletedTask;
            };

            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backup:HealthAllowedIps"] = DeclaredAllowed
            }).Build();

            var monitor = Options.Create(ProductionOptions());
            var logger = NullLoggerFactory.Instance;
            DefaultHttpContext context = Request(peer, forwardedFor);

            if (restrictionFirst)
            {
                var forwarded = new ForwardedHeadersMiddleware(endpoint, logger, monitor);
                var restriction = new BackupHealthRestrictionMiddleware(ctx => forwarded.Invoke(ctx), config);
                await restriction.InvokeAsync(context);
            }
            else
            {
                var restriction = new BackupHealthRestrictionMiddleware(endpoint, config);
                var forwarded = new ForwardedHeadersMiddleware(ctx => restriction.InvokeAsync(ctx), logger, monitor);
                await forwarded.Invoke(context);
            }

            return (context.Response.StatusCode, reached);
        }

        [Fact]
        public void RestrictionIsInstalledBeforeForwardedHeaders()
        {
            var text = StartupText();
            var installed = text.Split("app.UseMiddleware<BackupHealthRestrictionMiddleware>()").Length - 1;
            Assert.True(installed == 1,
                $"الحاجزُ مركَّبٌ {installed} مرةً في Startup.cs — التكرارُ يعني نسختينِ بترتيبينِ، والحارسُ لا يقرؤُ إلا الأولى.");

            var restriction = text.IndexOf("app.UseMiddleware<BackupHealthRestrictionMiddleware>()", StringComparison.Ordinal);
            var forwarded = text.IndexOf("app.UseForwardedHeaders()", StringComparison.Ordinal);
            Assert.True(forwarded >= 0, "لا UseForwardedHeaders في المسارِ — مستحيلٌ، لكنَّ النصَّ هو المرجعُ.");
            Assert.True(restriction < forwarded,
                "الحاجزُ رجعَ إلى ما بعدَ UseForwardedHeaders: عندَها يقرأُ RemoteIpAddress من " +
                "X-Forwarded-For لا من طرفِ TCP، فأيُّ جارٍ في شبكةِ دوكرٍ يفتحُ حالةَ النسخِ.");
        }

        [Fact]
        public async Task ForgedLoopbackFromDockedPeerIsRejected()
        {
            var (status, reached) = await Run(restrictionFirst: true, IPAddress.Parse(DockerNeighbour), "127.0.0.1");
            Assert.False(reached,
                "جارٍ في شبكةِ دوكرٍ كتبَ X-Forwarded-For: 127.0.0.1 فوصلَ إلى نقطةِ النهايةِ: " +
                "حالةُ النسخِ — أوقاتها وأحجامُها ومسارُها — صارتْ تُقرأُ من أيِّ حاويةٍ أو مَنفذٍ فيها.");
            Assert.Equal(404, status);
        }

        [Fact]
        public async Task ThePreviousOrderWasBypassable()
        {
            // البرهانُ أنَّ الحاجزَ ليسَ نصّاً طقسيّاً: نفسُ الوسائطِ، ترتيبٌ واحدٌ مختلفٌ، والفجوةُ تعودُ.
            var (status, reached) = await Run(restrictionFirst: false, IPAddress.Parse(DockerNeighbour), "127.0.0.1");
            Assert.True(reached,
                "الترتيبُ القديمُ لم يعدْ يُخرَقَ في هذا الاختبارِ — تغيّرَ سلوكُ ForwardedHeaders " +
                "أو أُغلقَ KnownNetworks، فأعدِ النظرَ في الشروطِ قبلَ أن تُزيلَ هذا البندَ.");
            Assert.NotEqual(404, status);
        }

        [Fact]
        public async Task GenuineLoopbackStillReachesTheBackupHealth()
        {
            // فحصُ صحّةِ الحاويةِ في docker-compose يأتي من المضيفِ: نقلُ الحاجزِ لا يمسُّهُ.
            var (status, reached) = await Run(restrictionFirst: true, IPAddress.Loopback, null);
            Assert.True(reached, $"loopback مرفوضٌ ({status}): فحصُ الصحيّةِ في compose يصيرُ دائماً فاشلاً.");
        }

        [Fact]
        public async Task DeclaredAllowlistSurvivesTheMove()
        {
            var (status, reached) = await Run(restrictionFirst: true, IPAddress.Parse(DeclaredAllowed), null);
            Assert.True(reached, $"العنوانُ المصرّحُ عنهُ في Backup:HealthAllowedIps رُفضَ ({status}): النقلُ كسرَ السجلَّ.");
        }

        [Fact]
        public async Task PublicPeerCannotForgeItsWayInEitherOrder()
        {
            // توثيقٌ لمدى الفجوةِ لا لها: مَن خارجَ KnownNetworks لا تُقبلُ ترويسَتُهُ أصلاً،
            // فكانَ الثقبُ محليّاً (حاويةٌ/مضيفٌ داخلُ الشبكةِ) لا بعيداً — وهذا سببُ بقاءِ #250
            // بندَ ترتيبٍ لا بندَ تسريبٍ عامٍّ.
            foreach (var first in new[] { true, false })
            {
                var (status, reached) = await Run(restrictionFirst: first, IPAddress.Parse(PublicPeer), "127.0.0.1");
                Assert.False(reached,
                    $"البعيدُ {PublicPeer} دخلَ بترتيبِ {(first ? "الحاجزِ أولاً" : "الترويساتِ أولاً")} ({status}): " +
                    "KnownNetworks لم تعدْ تقيدُ الثقةَ بالشبكاتِ الخاصّةِ.");
            }
        }
    }
}
