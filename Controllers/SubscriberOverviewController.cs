using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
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
    // م٨ من #422: كانَ نصَّ الصنفِ يسمّي أربعَ أيَدٍ حرفًا حرفًا — الإدارةُ والنافذةُ
    // والدائرةُ والتقنيُّ — فورثَ الرمزُ الأيَدَ الأربعَ في ثلاثةِ قوالبَ والإدارةُ
    // تتجاوزُ. ولا خامسةَ: المحاسبُ وموظفُ المبيعاتِ لم يسمِّهُما النصُّ قطُّ.
    [Authorize(Policy = "Staff")]
    [HasPermission("clients.overview.view")]
    public class SubscriberOverviewController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;

        public SubscriberOverviewController(AppDbContext context, BranchScopeService branches,
            ActorScopeService actors)
        {
            _context = context;
            _branches = branches;
            _actors = actors;
        }

        [HttpGet("{clientId}/overview")]
        public async Task<IActionResult> GetOverview(int clientId)
        {
            var scope = await _branches.CurrentAsync();
            await _branches.EnsureClientVisible(scope, clientId, "ملخص المشترك");

            // ساعةٌ واحدةٌ للوجهِ كلِّهِ: لو اختلف الوقتُ بينَ سطرٍ وسطرٍ لانقلبتْ
            // قراءةٌ حيّةٌ بائتةً داخلَ الرحلةِ نفسِها.
            var now = DateTime.Now;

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

            // وجهُ المالِ في هذه الصفحةِ دفترٌ كدفترِ الفواتيرِ لا ملحقٌ بالبطاقةِ: لو
            // بقِيَ على نطاقِ المركزِ وحدَهُ لكانَ سطرٌ محجوبٌ في /api/invoices يُقرأُ
            // هنا بمعرّفِ العميلِ — والعقدُ واحدٌ على الطريقينِ. أمّا بطاقةُ الاشتراكِ
            // فحالةُ خدمةٍ حيّةٍ تقرأُها وجوهُ الشبكةِ في الصفحةِ نفسِها، فبقيَت على
            // نطاقِ المركزِ لا على يدِ المُفعِّلِ (قرارٌ مكتوبٌ لا سهوٌ).
            var invoiceRows = await _actors.NarrowByActorAsync(
                _context.Invoices.AsNoTracking().Where(i => i.ClientId == clientId),
                scope, ActorScopeService.InvoicesAll, i => i.CreatedByUserId);

            var invoices = await invoiceRows
                .OrderByDescending(i => i.Date)
                .Take(20)
                .Select(i => new
                {
                    i.Id, i.InvoiceNumber, i.Date, i.DueDate, i.Total,
                    i.IsPaid, i.Status, i.Notes
                })
                .ToListAsync();

            var paymentRows = await _actors.NarrowByActorAsync(
                _context.Payments.AsNoTracking().Where(p => p.ClientId == clientId),
                scope, ActorScopeService.PaymentsAll, p => p.CreatedByUserId);

            var payments = await paymentRows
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
                    c.ManagementIp, c.Status, c.SignalLevel, c.LastSeenAt,
                    AccessPointName = c.AccessPoint.Name,
                    // المفتاحُ غيرُ قابلٍ للفراغِ لكنَّ العلاوةَ قابلةٌ: بلا صريحِ null
                    // يصبحُ الجهازُ غيرُ المربوطِ برجاً رقمُهُ صفرٌ فيردُّ القياسَ على لا برجٍ.
                    TowerId = c.AccessPoint == null ? (int?)null : c.AccessPoint.TowerSiteId,
                    TowerName = c.AccessPoint.TowerSite.Name
                })
                .ToListAsync();

            // الإشارةُ بلا صاحبِها نصفُ خبرٍ: −78 dBm عندَ برجٍ قياسُهُ من أمسِ غيرُها
            // عندَ برجٍ أُجيبَ عنهُ قبلَ دقيقةٍ. الشاشةُ التي تعرضُ الرقمَ وحدَهُ
            // تُقنعُ القارئَ أنَّ الرقمَ الآنَ، وهو وقتُ آخرِ جولةٍ مرّتْ على العمودِ.
            var towerIds = cpes.Where(c => c.TowerId != null).Select(c => c.TowerId.Value).Distinct().ToList();
            var towerRows = new List<SubscriberTowerDto>();
            if (towerIds.Count > 0)
            {
                var readings = await _context.NasRouters.AsNoTracking()
                    .Where(r => r.TowerSiteId != null && towerIds.Contains(r.TowerSiteId.Value))
                    .Select(r => new
                    {
                        r.TowerSiteId, TowerName = r.TowerSite.Name, r.Status, r.LastSeenAt,
                        HasMetrics = r.CpuLoadPercent != null && r.MemoryUsedPercent != null && r.UptimeSeconds != null,
                        DeviceOnline = r.MikroTikDevice != null ? (bool?)r.MikroTikDevice.IsOnline : null,
                        DeviceLastCheckedAt = r.MikroTikDevice != null ? r.MikroTikDevice.LastCheckedAt : null,
                        DeviceEnabled = r.MikroTikDevice != null ? (bool?)r.MikroTikDevice.IsEnabled : null
                    })
                    .ToListAsync();

                foreach (var group in readings.GroupBy(r => r.TowerSiteId.Value).OrderBy(g => g.Key))
                    towerRows.Add(new SubscriberTowerDto
                    {
                        Id = group.Key,
                        Name = group.Select(r => r.TowerName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                        Telemetry = TowerTelemetry.Resolve(group.Select(r => TowerRouterStatus.Resolve(
                            r.Status, r.LastSeenAt, r.DeviceOnline, r.DeviceLastCheckedAt,
                            r.DeviceEnabled, now, r.HasMetrics)), now)
                    });
            }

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
                towers = towerRows,
                addresses
            }));
        }
    }
}
