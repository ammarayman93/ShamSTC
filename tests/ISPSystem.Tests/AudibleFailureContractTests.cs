using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.backend.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الشاشتانِ اللتانِ تكذبانِ بصمتٍ: واحدةٌ ترمي نصَّ القاعدةِ الخامَ أمامَ موظفٍ عامٍّ
/// (أسماءُ أعمدةٍ وجداولٍ وسلسلةُ اتصالٍ)، وأخرى تُبلِّغُ عن حدٍّ زائدٍ بجسمٍ لا يشبهُ
/// غلافَ الردودِ فتظهرُ الفراغَ أو «Request failed with status code 429» فيُعيدَ الموظفُ
/// الضغطَ على الزرِّ ولا أحدَ يقولُ لهُ انتظر. النصفُ الثالثُ أخطرُ من الرسائلِ: سِكربتٌ
/// يُمحو قاعدةً حيَّةً لأنَّ اسمَها فرقٌ عن اسمٍ رمزيٍّ، وحذفٌ نهائيٌّ يقولُ «أُلغيَ كلُّهُ»
/// وبطاقتُهُ في RADIUS ذاهبةٌ لا ترجعُ. الحواجزُ هنا قياسٌ لا تزيينٌ — كلُّ بندٍ فيها
/// كسرَ شيئاً لو حُذفَ من الشيفرةِ.
/// </summary>
public sealed class AudibleFailureContractTests
{
    // ===== التذاكرُ: الرفضُ بلسانٍ والخطبُ بلسانٍ =====

    [Fact]
    public async Task TicketRejection_ReachesTheEmployeeAsItWasWritten()
    {
        var controller = Tickets(new RejectingTicketService());

        var result = await controller.Create(new CreateTicketDto { ClientId = 7, Title = "لا اتصال" });

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        var body = Assert.IsType<ApiResponse<string>>(bad.Value);
        Assert.False(body.Success);
        Assert.Contains("المسموح", body.Message);
    }

    [Fact]
    public async Task TicketGlitch_IsNotSoldAsAWrongChoice()
    {
        // عطلُ القاعدةِ ليس «حالةً غيرَ معروفةٍ»: لو خرجَ بنفسِ الرفضِ العربيِّ لأعادَ
        // الموظفُ الطلبَ كما هو ظانّاً أنَّهُ أخطأَ في الكتابةِ.
        var controller = Tickets(new FaultyTicketService("Unknown column 't.ResolvedAt' in 'field list'"));

        var result = await controller.GetAll(null, null);

        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, status.StatusCode);
        var body = Assert.IsType<ApiResponse<string>>(status.Value);
        Assert.Contains("سجلِّ النظامِ", body.Message);
        Assert.DoesNotContain("Unknown column", body.Message);
    }

    [Fact]
    public void TicketRejections_AreTheirOwnTypeNotGenericExceptions()
    {
        var code = CodeOnly(Source("Services", "TicketService.cs"));
        var offenders = Regex.Matches(code, @"throw new Exception\(([^;]*)\)")
            .Cast<Match>()
            .Select(m => m.Groups[1].Value.Trim())
            .Where(quoted => quoted.Contains("غير صحيح") || quoted.Contains("غير موجود") ||
                             quoted.Contains("غير معروفة"))
            .ToList();

        Assert.True(offenders.Count == 0,
            "رفضٌ عربيٌّ للموظفِ مطروحٌ كاستثناءٍ عامٍّ، فالشاشةُ تسمعُ 500 لا سببَ رفضِها." +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // ===== الإيصالُ: مالٌ قبِضَ وشبكةٌ لم تكتمل =====

    [Fact]
    public void Receipt_SaysTheMoneyCameEvenWhenTheNetworkDidNot()
    {
        var receipt = new PaymentReceipt
        {
            CashBoxName = "صندوقُ المبيعاتِ",
            SettlementCurrency = "SYP",
            RadiusWarnings = new List<string> { "لم يُمحَ Auth-Type Reject لعلي — البطاقةُ ترفضُ الدخولَ" }
        };

        var message = PaymentsController.ReceiptMessage(receipt);

        Assert.Contains("صندوقُ المبيعاتِ", message);
        Assert.Contains("المالُ قُبِضَ", message);
        Assert.Contains("Auth-Type Reject", message);
    }

    [Fact]
    public void Receipt_KeepsQuietWhenTheCardMatchesThePanel()
    {
        var message = PaymentsController.ReceiptMessage(new PaymentReceipt
        {
            CashBoxName = "صندوقُ المبيعاتِ",
            SettlementCurrency = "SYP"
        });

        // لا تحذيرَ بلا سببٍ: جملةُ النقصِ تُقرأُ حينَ وقعَ نقصٌ فقط، وإلا صارتِ الشاشةُ
        // تُخيفُ المشغِّلَ من قبضٍ سليمٍ وتُبطِلُ حاجزَ الرسالةِ نفسِهِ.
        Assert.DoesNotContain("لم تكتمل", message);
    }

    // ===== الحذفُ النهائيُّ: أيُّ نصفٍ رجعَ وأيُّهُما ذهبَ =====

    [Fact]
    public void PermanentDelete_NamesTheHalfThatDidNotRollBack()
    {
        var code = CodeOnly(Source("Controllers", "ClientsController.cs"));
        var method = Slice(code, "public async Task<IActionResult> DeletePermanent", "PppSessionState> KickClientSession");

        Assert.Contains("radiusGone", method);
        Assert.True(method.Contains("if (radiusGone)", StringComparison.Ordinal),
            "الرايةُ تُحسَبُ ولا تُقرَأُ: رسالةُ التراجعِ تحكمُ بـ«أُلغيَ كلُّهُ» وبطاقةُ RADIUSَ مُمحوَةٌ على اتصالٍ لا يلغى.");
        Assert.True(method.Contains("عيّنْ كلمةَ مرورِهِ", StringComparison.Ordinal),
            "الرسالةُ التي تكتفي بـ«أبلغِ المديرَ» لا تقولُ كيفَ تُبنى البطاقةُ من جديدٍ.");
    }

    // ===== كاتبُ الشبكةِ الواحدُ: لا نسخةٌ صامتةٌ في مسارِ مالٍ =====

    [Fact]
    public void MoneyPaths_DoNotWriteTheLiveCardThemselves()
    {
        var offenders = new List<string>();
        foreach (var file in new[]
                 {
                     "Services/PaymentService.cs",
                     "Services/ShamCashPaymentService.cs",
                     "Controllers/SubscriptionsController.cs",
                 })
        {
            var code = CodeOnly(Source(file.Split('/')[0], file.Split('/')[1]));
            foreach (Match hit in Regex.Matches(code, @"_radius\s*\.\s*(?<m>UpdateExpiration|EnableUser|UpdateSpeed|UpdateQuota)\s*\("))
            {
                var line = code[..hit.Index].Count(c => c == '\n') + 1;
                offenders.Add($"{file}:{line} {hit.Groups["m"].Value}");
            }
        }

        // الأسطرُ الأربعةُ وفصلُ الجلسةِ من كاتبٍ واحدٍ (SubscriptionProvisioningService):
        // نسخةٌ ثانيةٌ في مسارِ مالٍ تعني أنَّ تحصيلَ الليرةِ يجدّدُ اللوحةَ ولا يلمسُ
        // البطاقةَ، وهوَ خطأٌ في الشبكةِ لا في الشاشةِ.
        Assert.True(offenders.Count == 0,
            "مسارُ مالٍ يكتبُ بطاقةَ RADIUS بيدِهِ بدلَ الكاتبِ الواحدِ — فالفشلُ لا يرجعُ معَ الإيصالِ." +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // ===== السكربتاتُ: لا تُمحو حيّاً لأنَّ الاسمَ مختلفٌ =====

    [Fact]
    public void Scripts_ThatDropADatabase_GuardItFirst()
    {
        var root = RepositoryRoot();
        var uncheckedDrops = new List<string>();

        foreach (var file in Directory.GetFiles(Path.Combine(root, "Scripts"), "*.sh", SearchOption.AllDirectories))
        {
            var script = File.ReadAllLines(file);
            for (var i = 0; i < script.Length; i++)
            {
                if (!Regex.IsMatch(script[i], @"DROP\s+DATABASE", RegexOptions.IgnoreCase)) continue;
                if (Regex.IsMatch(script[i], @"^\s*#")) continue;

                // الحارسُ يسبقُ المحوَ في السطورِ العشرينِ السابقةِ: اسمُ القاعدةِ الرميَّةِ
                // محصورٌ بحروفٍ صالحةٍ، وقواعدُ النظامِ مسمّاةٌ ومرفوضةٌ، والفراغُ مرفوضٌ.
                var before = string.Join("\n", script.Skip(Math.Max(0, i - 20)).Take(20));
                if (before.Contains("information_schema.tables", StringComparison.Ordinal) ||
                    before.Contains("قاعدةُ النظامِ", StringComparison.Ordinal) ||
                    before.Contains("dump_check", StringComparison.Ordinal))
                    continue;

                uncheckedDrops.Add($"{Path.GetFileName(file)}:{i + 1} {script[i].Trim()}");
            }
        }

        Assert.True(uncheckedDrops.Count == 0,
            "سكربتٌ يُمحو قاعدةً قبلَ أن يُثبِتَ أنَّها رميَّةٌ خاليةٌ." +
            Environment.NewLine + string.Join(Environment.NewLine, uncheckedDrops));
    }

    [Fact]
    public void RestoreProofs_TheSafetyCopyIsCompleteBeforeImporting()
    {
        var restore = Source("Scripts", "restore-dump.sh");
        // ختمُ mysqldump هو الدليلُ لا حجمُ الملفِ: نسخةٌ مقطوعةٌ تفتحُ بابَ الاستيرادِ
        // فوقَ قاعدةٍ حيَّةٍ بلا شيءٍ ترجعُ إليهِ.
        Assert.Contains("Dump completed", restore);
        Assert.Contains("exit 1", restore);

        var check = Source("Scripts", "dump-check.sh");
        Assert.Contains("mysql|sys|information_schema|performance_schema", check);

        var clean = Source("Scripts", "clean_frontend.sh");
        Assert.Contains("set -euo pipefail", clean);
        Assert.Contains("frontend", clean);
    }

    [Fact]
    public void WireGuardRegeneration_ConsultsTheLiveServerNotTheFolder()
    {
        var addPeer = Source("infra", "wireguard", "add-peer.sh");
        // ملفاتُ peers/ خارجَ git، فالاعتمادُ عليها وحدَها كانَ يقولُ «لا راوتراتٍ» ويمرُّ
        // إلى توليدِ مفتاحٍ جديدٍ يتركُ كلَّ راوترٍ حيٍّ بمفتاحٍ لا يعرفُهُ السيرفرُ.
        Assert.Contains("wg show", addPeer);
        Assert.Contains("LIVE_PEERS", addPeer);
    }

    // ===== الحدُّ الزائدُ: جملةٌ عربيةٌ تدخلُ الغلافَ =====

    [Fact]
    public void RateLimitedRequests_AreExplainedInTheEnvelope()
    {
        var api = Source("frontend", "src", "services", "api.ts");
        Assert.Contains("status === 429", api);
        // حدّاسُ الحِملِ يردُّ جسمَهُ الخاصَّ بلا success/message، فبلا ترجمةٍ تبقى
        // كلُّ شاشةٍ صامتةً أو ترمي نصَّ axios الإنجليزيَّ للموظفِ.
        Assert.Contains("كثّرتَ الطلبات", api);
    }

    [Fact]
    public void Login_IsNeverLoggedOutByARateLimit()
    {
        // 429 ليس انتهاءَ جلسةٍ: من طُردَ مرّتينِ لأنَّهُ ضغطَ الدخولَ سريعاً لا يملكُ
        // أن يفقدَ توكنَهُ وكتابتَهُ معاً وهوَ لم يخطئْ في كلمةِ السرِّ.
        var api = Source("frontend", "src", "services", "api.ts");
        Assert.Contains("status === 401", api);
        Assert.Contains("isAuthAttempt", api);
    }

    private static TicketsController Tickets(ITicketService service)
    {
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "7"),
            new Claim("Type", "client")
        }, "TestAuth");

        var controller = new TicketsController(service, null!, NullLogger<TicketsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
        return controller;
    }

    private sealed class RejectingTicketService : ITicketService
    {
        public Task<List<Ticket>> GetAll(int? clientId, string status) => Task.FromResult(new List<Ticket>());
        public Task<Ticket> GetById(int id) => Task.FromResult<Ticket>(null!);
        public Task<Ticket> Create(CreateTicketDto dto) =>
            throw new TicketException("حالة غير معروفة — المسموح: Open / InProgress / Resolved / Closed");
        public Task<Ticket> UpdateStatus(int id, UpdateTicketStatusDto dto) => Task.FromResult<Ticket>(null!);
        public Task<TicketReply> AddReply(int ticketId, AddReplyDto dto) => Task.FromResult<TicketReply>(null!);
    }

    private sealed class FaultyTicketService : ITicketService
    {
        private readonly string _fault;
        public FaultyTicketService(string fault) => _fault = fault;

        public Task<List<Ticket>> GetAll(int? clientId, string status) =>
            throw new InvalidOperationException(_fault);
        public Task<Ticket> GetById(int id) => throw new InvalidOperationException(_fault);
        public Task<Ticket> Create(CreateTicketDto dto) => throw new InvalidOperationException(_fault);
        public Task<Ticket> UpdateStatus(int id, UpdateTicketStatusDto dto) => throw new InvalidOperationException(_fault);
        public Task<TicketReply> AddReply(int ticketId, AddReplyDto dto) => throw new InvalidOperationException(_fault);
    }

    /// <summary>مقطعٌ بينَ علامتينِ: الحاجزُ يحكمُ على الطريقةِ لا على الملفِّ كلِّهِ.</summary>
    private static string Slice(string text, string from, string until)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"لم يُعثر على {from}");
        var end = text.IndexOf(until, start, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static string Source(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return File.ReadAllText(candidate);
    }

    private static string CodeOnly(string source) =>
        string.Join("\n", source.Split('\n')
            .Where(line => !Regex.IsMatch(line, @"^\s*(//|/\*|\*)"))
            .Select(line => Regex.Replace(line, "//.*$", "")));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
