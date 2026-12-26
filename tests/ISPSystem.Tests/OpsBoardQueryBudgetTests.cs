using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// «غرفةُ العمليات — اليوم» تُقرَأُ كلَ خمسٍ وأربعينَ ثانيةً من لوحةِ المهام: ستةُ عدّاداتٍ
/// كانت تذهبُ ستَّ مسحاتٍ — ثلاثٌ على التذاكرِ واثنتانِ على الاشتراكاتِ وواحدةٌ تجلبُ كلَّ
/// فاتورةٍ متأخرةٍ إلى الذاكرةِ لتعدَّها وتجمعَها. صارت أربعةَ أسئلةٍ، وأصبحَ الرقمُ يُجمَعُ
/// حيثُ تسكنُ الصفوف.
///
/// الاختبارُ لا يكتفي بالسقف: يُعيدُ حسابَ كلِّ عدّادٍ في الذاكرةِ من البذرةِ نفسِها ويقارنُ
/// الشاشةَ به، مرّةً للغرفةِ كلِّها ومرّةً لغرفةِ فنّيٍّ واحد — لأنَّ دمجَ الأسئلةِ في مسحةٍ
/// واحدةٍ يخفي خطأً لو تبدَّلَ شرطٌ واحدٌ بينَهما.
/// </summary>
public sealed class OpsBoardQueryBudgetTests : IAsyncLifetime
{
    private const int TicketRows = 45;
    private const int SubRows = 32;
    private const int InvoiceRows = 24;
    private const int VisitRows = 24;

    private string _server;
    private string _databaseName;
    private string _connectionString;
    private ServerVersion _version;
    private DbContextOptions<AppDbContext> _plainOptions;
    private SecretProtector _secrets;

    private readonly List<Ticket> _tickets = new();
    private readonly List<Subscription> _subs = new();
    private readonly List<Invoice> _invoices = new();
    private readonly List<InstallationRequest> _visits = new();

    public async Task InitializeAsync()
    {
        _server = IsolatedMySqlGuard.ServerConnectionString();
        if (_server == null) return;

        _databaseName = $"shamstc_ops_{Guid.NewGuid():N}";
        IsolatedMySqlGuard.RequireDatabase(_databaseName);

        var admin = new MySqlConnectionStringBuilder(_server) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand(
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci",
                connection);
            await command.ExecuteNonQueryAsync();
        }

        _connectionString = new MySqlConnectionStringBuilder(_server) { Database = _databaseName }.ToString();
        _version = ServerVersion.AutoDetect(_connectionString);
        _plainOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _version).Options;
        _secrets = new SecretProtector(new EphemeralDataProtectionProvider(),
            NullLogger<SecretProtector>.Instance);

        await using var ctx = new AppDbContext(_plainOptions, _secrets);
        await ctx.Database.EnsureCreatedAsync();
        await SeedAsync(ctx);
    }

    public async Task DisposeAsync()
    {
        if (_databaseName == null) return;
        var admin = new MySqlConnectionStringBuilder(_server) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await using var command = new MySqlCommand($"DROP DATABASE IF EXISTS `{_databaseName}`", connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task SeedAsync(AppDbContext ctx)
    {
        var now = DateTime.Now;
        var today = now.Date;

        // المسنَدُ إليهِ موظفٌ لا رقمٌ طليق: المفتاحُ الأجنبيُّ يرفضُ 7 و8 بلا صاحبَين.
        ctx.Users.AddRange(new[]
        {
            new User { Id = 7, Username = "ops-tech-7", FullName = "فنّيُ القياسِ سبعة", Role = "Employee" },
            new User { Id = 8, Username = "ops-tech-8", FullName = "فنّيُ القياسِ ثمانية", Role = "Employee" }
        });
        await ctx.SaveChangesAsync();

        var clients = new List<Client>();
        for (var i = 0; i < 12; i++)
        {
            clients.Add(new Client
            {
                Username = $"ops{i:D3}", FullName = $"عميلُ الغرفةِ {i}", Phone = $"09{i:D7}",
                Status = "Active", CreatedAt = now.AddDays(-i)
            });
        }
        ctx.Clients.AddRange(clients);
        await ctx.SaveChangesAsync();

        var plans = new List<Plan>();
        for (var i = 0; i < 4; i++)
            plans.Add(new Plan { Name = $"باقةُ الغرفةِ {i}", Speed = $"{10 * (i + 1)}M", Price = 40_000m + i, DurationDays = 30 });
        ctx.Plans.AddRange(plans);
        await ctx.SaveChangesAsync();

        for (var n = 0; n < TicketRows; n++)
        {
            _tickets.Add(new Ticket
            {
                ClientId = clients[n % clients.Count].Id,
                Title = $"تذكرةُ القياسِ {n}",
                Description = "بذرةُ قياس",
                Category = "Technical",
                Status = n % 4 == 0 ? "Open" : n % 4 == 1 ? "InProgress" : n % 4 == 2 ? "Resolved" : "Closed",
                Priority = n % 3 == 0 ? "Urgent" : n % 3 == 1 ? "High" : "Low",
                AssignedTo = n % 5 == 0 ? (int?)null : n % 2 == 0 ? 7 : 8,
                CreatedAt = now.AddHours(-n)
            });
        }
        ctx.Tickets.AddRange(_tickets);
        await ctx.SaveChangesAsync();

        for (var n = 0; n < SubRows; n++)
        {
            var active = n % 3 != 0;
            _subs.Add(new Subscription
            {
                ClientId = clients[n % clients.Count].Id,
                PlanId = plans[n % plans.Count].Id,
                IsActive = active,
                Status = active ? "Active" : "Expired",
                PaidAmount = 40_000m,
                StartDate = now.AddDays(-30),
                EndDate = (n % 4) switch
                {
                    0 => today.AddHours(10),      // ينتهي اليوم
                    1 => now.AddDays(-3),         // منتهٍ وغيرُ فعّال
                    2 => today.AddDays(2),        // داخلُ الثلاثةِ لا اليوم
                    _ => now.AddDays(-1),         // منتهٍ لكنَّهُ فعّالٌ على الورق
                }
            });
        }
        ctx.Subscriptions.AddRange(_subs);

        for (var n = 0; n < InvoiceRows; n++)
        {
            _invoices.Add(new Invoice
            {
                InvoiceNumber = $"OP{n:D4}",
                ClientId = clients[n % clients.Count].Id,
                SubTotal = 90m + n,
                Total = 100m + n,
                Date = now.AddDays(-n % 20),
                IsPaid = n % 2 == 0,
                Status = n % 2 == 0 ? "Paid" : "Pending",
                DueDate = n % 3 == 0 ? now.AddDays(-6) : now.AddDays(9)
            });
        }
        ctx.Invoices.AddRange(_invoices);

        for (var n = 0; n < VisitRows; n++)
        {
            _visits.Add(new InstallationRequest
            {
                RequestNumber = $"IR{n:D4}",
                ClientId = clients[n % clients.Count].Id,
                Status = n % 3 == 0 ? "New" : n % 3 == 1 ? "Scheduled" : "Done",
                ContactName = $"مُراجِعُ {n}",
                Phone = $"09{n:D7}",
                Address = "عربين",
                ScheduledDate = n % 2 == 0 ? today.AddHours(9 + n % 6) : (DateTime?)null,
                AssignedTo = n % 4 == 0 ? (int?)null : 7,
                CreatedAt = now.AddDays(-n % 10)
            });
        }
        ctx.InstallationRequests.AddRange(_visits);
        await ctx.SaveChangesAsync();
    }

    private async Task<(int Rounds, QueryCounter Counter, OpsBoardDto Board)> MeasureAsync(
        bool mineOnly, int? staffId)
    {
        var counter = new QueryCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, _version)
            .AddInterceptors(counter).Options;
        await using var ctx = new AppDbContext(options, _secrets);

        var http = new DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(
                new System.Security.Claims.ClaimsIdentity())
        };
        var cache = new MemoryCache(new MemoryCacheOptions());
        var accessor = new HttpContextAccessor { HttpContext = http };
        var branches = new BranchScopeService(ctx, cache, accessor);
        var service = new OpsBoardService(ctx,
            new TowerReportService(ctx, branches),
            branches);

        var mark = counter.Mark();
        var board = await service.GetToday(staffId, mineOnly);
        return (counter.Since(mark), counter, board);
    }

    private static readonly string[] Open = { "Open", "InProgress" };
    private static readonly string[] Hot = { "Urgent", "High" };

    [MySqlFact]
    public async Task OpsBoard_FitsTheRoundCeilingAndCountsWhatTheRowsSay()
    {
        var (rounds, counter, board) = await MeasureAsync(mineOnly: false, staffId: null);

        var open = _tickets.Where(t => Open.Contains(t.Status)).ToList();
        Assert.Equal(open.Count, board.Counters.TicketsWaiting);
        Assert.Equal(open.Count(t => Hot.Contains(t.Priority)), board.Counters.TicketsUrgent);
        Assert.Equal(open.Count(t => t.AssignedTo == null), board.Counters.TicketsUnassigned);

        var today = DateTime.Now.Date;
        var endOfToday = today.AddDays(1);
        var now = DateTime.Now;
        Assert.Equal(_subs.Count(s => s.IsActive && s.EndDate >= today && s.EndDate < endOfToday),
            board.Counters.SubsExpiringToday);
        Assert.Equal(_subs.Count(s => !s.IsActive && s.EndDate < now), board.Counters.SubsExpired);

        var late = _invoices.Where(i => !i.IsPaid && i.DueDate < now).ToList();
        Assert.Equal(late.Count, board.Counters.OverdueInvoices);
        Assert.Equal(late.Sum(i => i.Total), board.Counters.OverdueAmount);

        Assert.Equal(_visits.Count(r => OpenVisitNames.Contains(r.Status) && r.AssignedTo == null),
            board.Counters.VisitsUnassigned);

        Assert.True(rounds <= OpsRoundCeiling,
            $"غرفةُ العملياتِ دفعت {rounds} رحلةً، وسقفُها {OpsRoundCeiling}."
            + Environment.NewLine + counter.DescribeReads());
    }

    /// <summary>
    /// غرفةُ الفنّيِّ واحدٌ هي البذرةُ نفسُها بتقييدِ المسنَدِ إليهِ: العدّاداتُ الثلاثةُ تمشي
    /// معَشرطِ «مِنّي» ما عدا غيرِ المُسنَدِ إليهِ، فهو عمودُ الانتظارِ لا صندوقُ شخصٍ واحد.
    /// </summary>
    [MySqlFact]
    public async Task OpsBoardForOneTechnician_CountsStayTrueInsideTheGroupedScan()
    {
        var (rounds, counter, board) = await MeasureAsync(mineOnly: true, staffId: 7);

        var mine = _tickets.Where(t => Open.Contains(t.Status) && t.AssignedTo == 7).ToList();
        Assert.Equal(mine.Count, board.Counters.TicketsWaiting);
        Assert.Equal(mine.Count(t => Hot.Contains(t.Priority)), board.Counters.TicketsUrgent);
        Assert.Equal(_tickets.Count(t => Open.Contains(t.Status) && t.AssignedTo == null),
            board.Counters.TicketsUnassigned);
        Assert.All(board.TicketsWaiting, t => Assert.Equal(7, t.AssignedTo));

        Assert.True(rounds <= OpsRoundCeiling,
            $"غرفةُ فنّيٍّ واحدٍ دفعت {rounds} رحلةً، وسقفُها {OpsRoundCeiling}."
            + Environment.NewLine + counter.DescribeReads());
    }

    private static readonly string[] OpenVisitNames = { "New", "Scheduled" };

    /// <summary>
    /// السقفُ مقيسٌ لا مقدَّر: لوحةُ الأبراجِ والنطاقاتُ والموادُ والتذاكرُ والاشتراكاتُ
    /// والفواتيرُ تُقرَأُ من الغرفةِ كلِّها بلا سؤالٍ لكلِّ سطر.
    /// </summary>
    private const int OpsRoundCeiling = 15;

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL ops-board query-budget tests.";
        }
    }
}
