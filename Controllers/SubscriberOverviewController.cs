using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// ملخص المشترك (Subscriber 360) — كل ما يخص العميل بطلب واحد:
    /// الاشتراك، الموزع، الفواتير، الدفعات، التذاكر.
    /// البيانات الحيّة (online/traffic) تُقرأ من clients/{id}/live-stats،
    /// وأجهزة CPE وعناوين IP من endpoints المرحلة 2 — هنا فقط استعلامات DB محلية.
    ///
    /// حارسٌ واحد بمعرّف العميل يسري على الأوجه السبعة جميعاً: هذه أخطر قراءة في
    /// النظام — اسمٌ وهاتفٌ وعنوانٌ ودفترُ مالٍ ومصباحُ IP في استجابة واحدة، فمن
    /// يفتحها بمعرّفٍ مباشر لا يسأل كل وجهٍ على حدة.
    /// </summary>
    [ApiController]
    [Route("api/subscribers")]
    [Authorize(Roles = "Admin,Employee,Support,Technician")]
    public class SubscriberOverviewController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public SubscriberOverviewController(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        [HttpGet("{clientId}/overview")]
        public async Task<IActionResult> GetOverview(int clientId)
        {
            var scope = await _branches.CurrentAsync();
            await _branches.EnsureClientVisible(scope, clientId, "ملخص المشترك");

            var client = await _context.Clients.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == clientId);

            if (client == null)
                return NotFound(ApiResponse<string>.Fail("العميل غير موجود"));

            var subscription = await _context.Subscriptions.AsNoTracking()
                .Include(s => s.Plan)
                .Where(s => s.ClientId == clientId)
                .OrderByDescending(s => s.EndDate)
                .FirstOrDefaultAsync();

            var reseller = client.ResellerId.HasValue
                ? await _context.Resellers.AsNoTracking()
                    .Where(r => r.Id == client.ResellerId.Value)
                    .Select(r => new { r.Id, r.Name, r.Phone, r.Balance })
                    .FirstOrDefaultAsync()
                : null;

            var invoices = await _context.Invoices.AsNoTracking()
                .Where(i => i.ClientId == clientId)
                .OrderByDescending(i => i.Date)
                .Take(20)
                .Select(i => new
                {
                    i.Id, i.InvoiceNumber, i.Date, i.DueDate, i.Total,
                    i.IsPaid, i.Status, i.Notes
                })
                .ToListAsync();

            var payments = await _context.Payments.AsNoTracking()
                .Where(p => p.ClientId == clientId)
                .OrderByDescending(p => p.Date)
                .Take(20)
                .Select(p => new
                {
                    p.Id, p.Date, p.Amount, p.PaymentMethod,
                    p.ReferenceNumber, p.Status, p.Notes
                })
                .ToListAsync();

            var tickets = await _context.Tickets.AsNoTracking()
                .Where(t => t.ClientId == clientId)
                .OrderByDescending(t => t.CreatedAt)
                .Take(10)
                .Select(t => new
                {
                    t.Id, t.Title, t.Status, t.Priority, t.Category, t.CreatedAt
                })
                .ToListAsync();

            var cpes = await _context.SubscriberCpes.AsNoTracking()
                .Where(c => c.ClientId == clientId)
                .Select(c => new
                {
                    c.Id, c.Model, c.SerialNumber, c.MacAddress,
                    c.ManagementIp, c.Status, c.SignalLevel, c.LastSeenAt
                })
                .ToListAsync();

            var addresses = await _context.StaticIpAssignments.AsNoTracking()
                .Where(a => a.ClientId == clientId)
                .Select(a => new
                {
                    a.Id, a.Address, a.MacAddress, a.Purpose,
                    poolName = a.IpPool.Name
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                client = new
                {
                    client.Id, client.Username, client.FullName, client.Phone,
                    client.Status, client.Address, client.City, client.Area,
                    client.PaymentStatus, client.MikroTikServerId, client.CreatedAt
                },
                subscription = subscription == null ? null : new
                {
                    subscription.Id,
                    PlanName = subscription.Plan?.Name,
                    PlanSpeed = subscription.Plan?.Speed,
                    PlanPrice = subscription.Plan?.Price,
                    subscription.StartDate,
                    subscription.EndDate,
                    subscription.IsActive,
                    subscription.Status,
                    DaysRemaining = (int)Math.Round((subscription.EndDate - DateTime.Now).TotalDays)
                },
                reseller,
                invoices,
                payments,
                tickets,
                cpes,
                addresses
            }));
        }
    }
}
