using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// التنبيهات داخل التطبيق: من يُحدَّد لكل حدث، وما يصل إليه عند وقوعه.
    ///
    /// الفرق بين هذه الطبقة وصندوقِ الرسائل أنه لا نصَّ حرّاً فيها ولا مشترك في طرفها:
    /// الإشعارُ استنتاجٌ من حالة الجهاز يُقرأ في التطبيق وحده. لذلك هو أصغرُ وأضبط —
    /// عنوانٌ وجملةٌ ووجهة، لا قالبٌ يُحرَّر.
    ///
    /// التوزيعُ عند الكتابة لا عند القراءة. لو حُفظ الحدثُ واحداً وقُرئ عند كل جرسٍ
    /// لما عُرِف «مَن قرأ»، ولما استطاع موظفٌ أن يقول «لم يصلني» بلا أن يكذّبه سجلّه.
    /// سطرٌ لكل رجلٍ يعني أن حالته الحقيقية محفوظةٌ لا مستنتجةً من localStorage جهازه.
    ///
    /// لا استثناءَ يعبر إلى الحلقة الخلفية: Discoveryُ الحالةِ يسبق الكتابة، وفشلُ
    /// إشعارٍ لا يجوز أن يُسقط دورةَ تلمتريةٍ تحمل أرقامَ صحةِ الشبكة كلها.
    /// </summary>
    public class AlertService
    {
        public const string EventTowerFault = "TowerFault";
        public const string EventTowerRecovered = "TowerRecovered";

        /// <summary>صفرُ في TowerSiteId يعني «كل الأبراج» — صريحٌ لا null حتى يُقبل عليه مفتاحٌ فريد.</summary>
        public const int AnyTower = 0;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly SystemSettingService _settings;
        private readonly ILogger<AlertService> _logger;

        public AlertService(IServiceScopeFactory scopeFactory, SystemSettingService settings,
            ILogger<AlertService> logger)
        {
            _scopeFactory = scopeFactory;
            _settings = settings;
            _logger = logger;
        }

        /// <summary>انتقالُ حالةٍ رآه عاملُ التلمترية: جهازٌ سقط أو عاد.</summary>
        public sealed class TowerTransition
        {
            public string DeviceType { get; set; }          // NasRouter | AccessPoint
            public int DeviceId { get; set; }
            public string DeviceName { get; set; }
            public int? TowerSiteId { get; set; }
            public string TowerName { get; set; }
            public bool IsDown { get; set; }
            public DateTime At { get; set; } = DateTime.Now;

            public string EventType => IsDown ? EventTowerFault : EventTowerRecovered;
        }

        // ===================== الكتابة =====================

        /// <summary>
        /// يوزّع الانتقالَ على المُحدَّدين له ويعيد عدد الأسطر التي كُتبت.
        /// لا يرمي: الحلقةُ الخلفية تناديه بعد كل دورة، وإشعارٌ يفشل فيُفهم أنه لم يقع.
        /// </summary>
        public async Task<int> RaiseTowerTransitionAsync(TowerTransition t)
        {
            if (t == null || t.DeviceId <= 0) return 0;

            try
            {
                if (!await _settings.GetBoolAsync("notify_tower_fault", true))
                    return 0;

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var siteId = t.TowerSiteId ?? AnyTower;

                var recipients = await db.AlertSubscriptions.AsNoTracking()
                    .Where(s => s.IsEnabled && s.EventType == t.EventType
                             && (s.TowerSiteId == AnyTower || s.TowerSiteId == siteId))
                    .Select(s => s.UserId)
                    .Distinct()
                    .ToListAsync();

                // لا سطرَ إسنادٍ للحدث إطلاقاً ≠ لا أحدَ يريده: في الأولى يسكتُ التنبيه
                // فيسقط النظامُ صامتاً ويُنسى، وفي الثانية قرارٌ مقصود. بلا هذه البوابة
                // يكون أولُ انقطاعٍ بعد التركيب خبراً لا يسمعه أحد.
                if (recipients.Count == 0
                    && !await db.AlertSubscriptions.AnyAsync(s => s.EventType == t.EventType))
                {
                    recipients = await db.Users.AsNoTracking()
                        .Where(u => u.Role == "Admin" && u.Status == "Active")
                        .Select(u => u.Id).ToListAsync();
                }

                if (recipients.Count == 0) return 0;

                // البصمةُ بالدقيقة لا بالثانية: الدورةُ تدقّ كل ثوانٍ والجهازُ الساقطُ
                // ساقطٌ في كلِّها، فبصمةُ اللحظة جرسٌ يتكرّر بلا خبرٍ جديد. الثمنُ أن
                // انقطاعاً يعقب عودةً في الدقيقة نفسها يسقط تحت البصمة ذاتها — اختيارٌ
                // لا سهو: جهازٌ يرقص على الحافة جرسٌ واحدٌ في أذنه أصدقُ من ألف.
                var stamp = t.At.ToString("yyyyMMddHHmm");
                var prefix = (t.IsDown ? "towerfault" : "towerok") + $":{t.DeviceType}:{t.DeviceId}:{stamp}";
                var wanted = recipients.Select(u => prefix + ":" + u).ToList();

                var already = await db.AppNotifications
                    .Where(n => wanted.Contains(n.DedupeKey))
                    .Select(n => n.DedupeKey).ToListAsync();

                var newUsers = recipients
                    .Where(u => !already.Contains(prefix + ":" + u))
                    .ToList();

                if (newUsers.Count == 0) return 0;

                var where = string.IsNullOrWhiteSpace(t.TowerName) ? t.DeviceName : t.TowerName;
                var time = t.At.ToString("HH:mm");
                var deviceKind = DeviceKind(t.DeviceType);

                foreach (var userId in newUsers)
                {
                    db.AppNotifications.Add(new AppNotification
                    {
                        Type = t.EventType,
                        UserId = userId,
                        Title = t.IsDown ? $"⚠️ انقطاع: {where}" : $"✅ عودة: {where}",
                        Body = t.IsDown
                            ? $"انقطع {deviceKind} «{t.DeviceName}» في {where} — {time}. من على هذا البرج بلا خدمة حتى يعود."
                            : $"عاد {deviceKind} «{t.DeviceName}» في {where} — {time}.",
                        Severity = t.IsDown ? "danger" : "success",
                        Link = siteId > AnyTower ? $"/towers?site={siteId}" : "/towers",
                        TowerSiteId = t.TowerSiteId,
                        TowerName = t.TowerName,
                        DeviceType = t.DeviceType,
                        DeviceId = t.DeviceId,
                        DeviceName = t.DeviceName,
                        DedupeKey = prefix + ":" + userId,
                        CreatedAt = t.At
                    });
                }

                await db.SaveChangesAsync();
                return newUsers.Count;
            }
            catch (Exception ex)
            {
                // التصادمُ على البصمة الفريدة جوابٌ لا خطأ: انتقالٌ كُتب من دورةٍ سابقة.
                _logger.LogWarning(ex, "تعذّر توزيع تنبيه برج {Device} #{Id}", t.DeviceName, t.DeviceId);
                return 0;
            }
        }

        public static string DeviceKind(string deviceType) => deviceType switch
        {
            "AccessPoint" => "نقطة وصول",
            "NasRouter" => "راوتر البرج",
            _ => "جهاز"
        };

        // ===================== القراءة =====================

        /// <summary>ما على هذا الموظف أن يراه في جرسه: أُخِذ من سجلّه لا من متصفّحه.</summary>
        public async Task<List<AlertItemDto>> UnreadForBellAsync(int userId, int take = 10)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var rows = await db.AppNotifications.AsNoTracking()
                .Where(n => n.UserId == userId && !n.IsRead)
                .OrderByDescending(n => n.CreatedAt)
                .Take(Math.Clamp(take, 1, 50))
                .ToListAsync();

            return rows.Select(Dto).ToList();
        }

        public async Task<AlertListDto> ListAsync(int userId, bool unreadOnly, int take = 50)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var q = db.AppNotifications.AsNoTracking().Where(n => n.UserId == userId);
            if (unreadOnly) q = q.Where(n => !n.IsRead);

            var items = await q.OrderByDescending(n => n.CreatedAt)
                .Take(Math.Clamp(take, 1, 200))
                .ToListAsync();

            return new AlertListDto
            {
                Items = items.Select(Dto).ToList(),
                Unread = await db.AppNotifications.CountAsync(n => n.UserId == userId && !n.IsRead)
            };
        }

        public async Task<bool> MarkReadAsync(int id, int userId)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var row = await db.AppNotifications
                .FirstOrDefaultAsync(n => n.Id == id && n.UserId == userId);
            if (row == null || row.IsRead) return row != null;

            row.IsRead = true;
            row.ReadAt = DateTime.Now;
            await db.SaveChangesAsync();
            return true;
        }

        public async Task<int> MarkAllReadAsync(int userId)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var rows = await db.AppNotifications
                .Where(n => n.UserId == userId && !n.IsRead)
                .ToListAsync();

            foreach (var n in rows)
            {
                n.IsRead = true;
                n.ReadAt = DateTime.Now;
            }
            if (rows.Count > 0) await db.SaveChangesAsync();
            return rows.Count;
        }

        // ===================== الإسناد: من المحدَّد لهم؟ =====================

        /// <summary>المُحدَّدون لحدث: كلُّ موظفٍ نشطٍ مع علامته، فالقائمةُ تُحرَّر كلها دفعةً واحدة.</summary>
        public async Task<List<AlertRecipientDto>> RecipientsAsync(string eventType, int towerSiteId = AnyTower)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            eventType = NormalizeEvent(eventType);
            var site = towerSiteId < 0 ? AnyTower : towerSiteId;

            var users = await db.Users.AsNoTracking()
                .Where(u => u.Status == "Active")
                .OrderBy(u => u.FullName)
                .Select(u => new { u.Id, u.FullName, u.Username, u.Role })
                .ToListAsync();

            var subs = await db.AlertSubscriptions.AsNoTracking()
                .Where(s => s.EventType == eventType
                         && (s.TowerSiteId == site || s.TowerSiteId == AnyTower))
                .ToListAsync();

            return users.Select(u =>
            {
                // إسنادُ البرجِ بعينه يسبق إسنادَ «كل الأبراج»: الأضيقُ هو القرارُ الأخير.
                var own = subs.FirstOrDefault(s => s.UserId == u.Id && s.TowerSiteId == site)
                          ?? subs.FirstOrDefault(s => s.UserId == u.Id && s.TowerSiteId == AnyTower);
                return new AlertRecipientDto
                {
                    UserId = u.Id,
                    FullName = string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName,
                    Username = u.Username,
                    Role = u.Role,
                    IsEnabled = own != null && own.IsEnabled,
                    ScopedToTower = own != null && own.TowerSiteId == site
                };
            }).ToList();
        }

        /// <summary>
        /// يستبدل إسنادَ حدثٍ لبرجٍ معيّن بالكامل. السطرُ المطفي يبقى لا يُمحى:
        /// «لا تُنبّهني» قرارٌ يُقرأ، ومحوُه يجعل الغيابَ قرارَ من حدَّثَ القائمة لا صاحبَها.
        /// </summary>
        public async Task SetRecipientsAsync(string eventType, int towerSiteId, IEnumerable<int> enabledUserIds)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            eventType = NormalizeEvent(eventType);
            var site = towerSiteId < 0 ? AnyTower : towerSiteId;
            var wanted = new HashSet<int>(enabledUserIds ?? Enumerable.Empty<int>());

            var staffIds = await db.Users.Where(u => u.Status == "Active").Select(u => u.Id).ToListAsync();
            var missing = wanted.Except(staffIds).ToList();
            if (missing.Count > 0)
                throw new Exception("مستخدمٌ غير موجود أو غير نشط: " + string.Join("، ", missing));

            var rows = await db.AlertSubscriptions
                .Where(s => s.EventType == eventType && s.TowerSiteId == site)
                .ToListAsync();

            foreach (var id in staffIds)
            {
                var row = rows.FirstOrDefault(r => r.UserId == id);
                var on = wanted.Contains(id);
                if (row == null)
                {
                    if (!on) continue;
                    db.AlertSubscriptions.Add(new AlertSubscription
                    {
                        UserId = id,
                        EventType = eventType,
                        TowerSiteId = site,
                        IsEnabled = true
                    });
                }
                else
                {
                    row.IsEnabled = on;
                }
            }

            await db.SaveChangesAsync();
        }

        public static string NormalizeEvent(string eventType) =>
            string.Equals(eventType, EventTowerRecovered, StringComparison.OrdinalIgnoreCase)
                ? EventTowerRecovered
                : EventTowerFault;

        private static AlertItemDto Dto(AppNotification n) => new AlertItemDto
        {
            Id = n.Id,
            Type = n.Type,
            TypeLabel = n.Type == EventTowerRecovered ? "عودة برج" : "انقطاع برج",
            Title = n.Title,
            Body = n.Body,
            Severity = n.Severity,
            Link = n.Link,
            TowerSiteId = n.TowerSiteId,
            TowerName = n.TowerName,
            DeviceType = n.DeviceType,
            DeviceName = n.DeviceName,
            IsRead = n.IsRead,
            CreatedAt = n.CreatedAt,
            ReadAt = n.ReadAt
        };
    }
}
