using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    public class MikroTikDeviceService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<MikroTikDeviceService> _logger;
        private readonly MikroTikService _mikroTik;
        private readonly RadiusNasRegistry _nas;
        private readonly RouterCircuitBreaker _breaker;

        public MikroTikDeviceService(AppDbContext context, ILogger<MikroTikDeviceService> logger,
            MikroTikService mikroTik, RadiusNasRegistry nas, RouterCircuitBreaker breaker)
        {
            _context = context;
            _logger = logger;
            _mikroTik = mikroTik;
            _nas = nas;
            _breaker = breaker;
        }

        public async Task<List<MikroTikDevice>> GetAll()
        {
            return await _context.MikroTikDevices
                .OrderBy(d => d.Region)
                .ThenBy(d => d.Name)
                .ToListAsync();
        }

        /// <summary>تجميع السيرفرات حسب المنطقة للوحة التحكم</summary>
        public async Task<object> GetGroupedByRegion()
        {
            var devices = await GetAll();
            var groups = devices
                .GroupBy(d => string.IsNullOrWhiteSpace(d.Region) ? "بدون منطقة" : d.Region)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    region = g.Key,
                    total = g.Count(),
                    online = g.Count(x => x.IsOnline || x.Status == "Online"),
                    offline = g.Count(x => !x.IsOnline && x.Status != "Online"),
                    servers = g.Select(d => new
                    {
                        d.Id,
                        d.Name,
                        d.Region,
                        d.IpAddress,
                        d.VpnIp,
                        d.PublicIp,
                        d.ApiPort,
                        d.IsEnabled,
                        d.IsOnline,
                        status = string.IsNullOrEmpty(d.Status)
                            ? (d.IsOnline ? "Online" : "Offline")
                            : d.Status,
                        d.LastCheckedAt,
                        d.LastError,
                        d.RouterIdentity,
                        d.RouterOsVersion,
                        d.Location
                    }).ToList()
                })
                .ToList();

            return new
            {
                totalServers = devices.Count,
                onlineServers = devices.Count(d => d.IsOnline || d.Status == "Online"),
                regions = groups
            };
        }

        public async Task<MikroTikDevice> GetById(int id)
        {
            return await _context.MikroTikDevices.FindAsync(id);
        }

        public async Task<MikroTikDevice> Create(MikroTikDevice device)
        {
            if (string.IsNullOrWhiteSpace(device.ConnectionType))
                device.ConnectionType = "L2TP";
            device.CreatedAt = DateTime.Now;
            device.IsOnline = false;
            device.Status = "Unknown";

            if (string.IsNullOrWhiteSpace(device.VpnIp) && !string.IsNullOrWhiteSpace(device.IpAddress))
                device.VpnIp = device.IpAddress;
            if (string.IsNullOrWhiteSpace(device.IpAddress) && !string.IsNullOrWhiteSpace(device.VpnIp))
                device.IpAddress = device.VpnIp;

            _context.MikroTikDevices.Add(device);
            await _context.SaveChangesAsync();
            await TrySyncNasAsync(device);
            return device;
        }

        public async Task<MikroTikDevice> Update(int id, MikroTikDevice dto)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return null;

            var previousHost = NasName(device);

            device.Name = dto.Name;
            device.Region = dto.Region;
            device.IpAddress = dto.IpAddress;
            device.VpnIp = string.IsNullOrWhiteSpace(dto.VpnIp) ? dto.IpAddress : dto.VpnIp;
            device.PublicIp = dto.PublicIp;
            device.Username = dto.Username;
            if (!string.IsNullOrEmpty(dto.Password))
                device.Password = dto.Password;
            device.ApiPort = dto.ApiPort > 0 ? dto.ApiPort : device.ApiPort;
            // الفراغ = "لا تغيير". الواجهة لم تعد تُرسل السر المخزّن، فلو قُبلت القيمة الفارغة
            // لمسح كل RADIUS secret وتوقف auth جميع المشتركين.
            if (!string.IsNullOrWhiteSpace(dto.RadiusSecret))
                device.RadiusSecret = dto.RadiusSecret;
            device.IsEnabled = dto.IsEnabled;
            device.Location = dto.Location;
            device.Notes = dto.Notes;
            if (!string.IsNullOrWhiteSpace(dto.ConnectionType))
                device.ConnectionType = dto.ConnectionType;

            await _context.SaveChangesAsync();

            // عنوانٌ تغيّر = سجلٌ قديم في جدول nas: بقي راوترٌ لا يمثّل أحداً،
            // ولوحة الجلسات ما زالت تسمّيه.
            var nowHost = NasName(device);
            if (!string.Equals(previousHost, nowHost, StringComparison.OrdinalIgnoreCase))
                await TryRemoveNasAsync(previousHost);
            await TrySyncNasAsync(device);
            return device;
        }

        public async Task<bool> Delete(int id)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return false;

            var linked = await _context.Clients.CountAsync(c => c.MikroTikServerId == id);
            if (linked > 0)
                throw new Exception($"لا يمكن الحذف: يوجد {linked} عميل مرتبط بهذا السيرفر. انقل العملاء أولاً.");

            var host = NasName(device);
            _context.MikroTikDevices.Remove(device);
            await _context.SaveChangesAsync();

            // لا مرجعَ خارجيّ (navigation) بين السطرِ والبطاقة، فالسطرُ يبقى يشير
            // إلى بطاقةٍ صارت في خبر كان: الشاشةُ تقرأها «مسجّلاً» وزرُّ «طبّق
            // قالباً» ينفجر على مهلك. الحرّيةُ تُؤخذ عند الحذف لا في المسح وحده.
            var orphans = await _context.MikroTikDiscoveredDevices
                .Where(r => r.DeviceId == id)
                .ToListAsync();
            if (orphans.Count > 0)
            {
                foreach (var r in orphans)
                {
                    r.DeviceId = null;
                    r.Status = "New";
                }
                await _context.SaveChangesAsync();
            }

            await TryRemoveNasAsync(host);
            return true;
        }

        public async Task<MikroTikDevice> CheckConnection(int id)
        {
            var device = await _context.MikroTikDevices.FindAsync(id);
            if (device == null) return null;

            // المسار المتوازي (check-all) يبقى محميّاً بالقاطع؛ هنا مشغّلٌ يقف أمام
            // الشاشة بعد أن صحّح عنوان الجهاز. يُفتح القاطع عند إثبات النجاح فقط،
            // ففحصٌ فاشل لا يهدي الراوتر الميت فرصةً جديدة للتعليق.
            await ProbeAsync(device);
            if (device.IsOnline) _breaker.Reset(NasName(device), device.ApiPort);
            await _context.SaveChangesAsync();
            return device;
        }

        /// <summary>
        /// فحصٌ متوازٍ بحدّ: عشرين فرعاً بفحصٍ تتالٍ على مهلة ثمانيةِ ثوانٍ يعني
        /// دقيقةً ونصف أمام شاشةٍ تنتظر، وجلسة API واحدة لكل جهاز في الوقت نفسه.
        /// </summary>
        public async Task<List<MikroTikDevice>> CheckAllConnections()
        {
            var devices = await _context.MikroTikDevices
                .Where(d => d.IsEnabled)
                .ToListAsync();

            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(devices.Select(async d =>
            {
                await gate.WaitAsync();
                try { await ProbeAsync(d); }
                finally { gate.Release(); }
            }));

            await _context.SaveChangesAsync();
            return devices;
        }

        private static string NasName(MikroTikDevice d)
        {
            var host = !string.IsNullOrWhiteSpace(d.VpnIp) ? d.VpnIp : d.IpAddress;
            return string.IsNullOrWhiteSpace(host) ? null : host.Trim();
        }

        private async Task TrySyncNasAsync(MikroTikDevice device)
        {
            var host = NasName(device);
            if (string.IsNullOrWhiteSpace(host)) return;
            var res = await _nas.UpsertAsync(host, device.Name, device.RadiusSecret,
                $"MikroTik API — {device.Region}", device.ApiPort);
            if (!res.Ok)
                _logger.LogWarning("لم يُسجَّل {Host} في جدول nas: {Err}", host, res.Error);
        }

        private async Task TryRemoveNasAsync(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return;
            var res = await _nas.RemoveAsync(host);
            if (!res.Ok)
                _logger.LogWarning("لم يُحذف {Host} من جدول nas: {Err}", host, res.Error);
        }

        /// <summary>سطر واحد في تقرير مزامنة nas — بلا السرّ، بمصدره فقط.</summary>
        public class NasSyncRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Host { get; set; }
            public bool Ok { get; set; }
            public string Error { get; set; }
            public string SecretFrom { get; set; }
            public bool DiffersFromGlobal { get; set; }
        }

        /// <summary>
        /// إعادة تسجيل كل الراوترات في جدول nas دفعةً واحدة: لتلمترية الجلسات أن
        /// تُسمّي الراوتر، والسرّ فيه يجب أن يكون ما كُتب على الجهاز نفسه.
        /// تُرجع سطراً لكل جهاز — لا تُلقى اللوم على قاعدة RADIUS بصمت.
        /// </summary>
        public async Task<List<NasSyncRow>> SyncNasAll()
        {
            var devices = await _context.MikroTikDevices.ToListAsync();
            var rows = new List<NasSyncRow>();
            foreach (var d in devices)
            {
                var host = NasName(d);
                if (string.IsNullOrWhiteSpace(host))
                {
                    rows.Add(new NasSyncRow { Id = d.Id, Name = d.Name, Ok = false,
                        Error = "لا عنوان وصول مسجّل" });
                    continue;
                }
                var res = await _nas.UpsertAsync(host, d.Name, d.RadiusSecret,
                    $"MikroTik API — {d.Region}", d.ApiPort);
                rows.Add(new NasSyncRow
                {
                    Id = d.Id,
                    Name = d.Name,
                    Host = host,
                    Ok = res.Ok,
                    Error = res.Error,
                    SecretFrom = res.SecretFrom,
                    DiffersFromGlobal = res.DiffersFromGlobal
                });
            }
            return rows;
        }

        private async Task ProbeAsync(MikroTikDevice device)
        {
            var host = NasName(device);
            try
            {
                var probe = await _mikroTik.TestConnectionAsync(device);
                device.IsOnline = true;
                device.Status = "Online";
                device.LastError = null;
                device.RouterIdentity = probe.Identity;
                device.RouterOsVersion = probe.Version;
            }
            catch (Exception ex)
            {
                device.IsOnline = false;
                device.Status = "Offline";
                device.LastError = ex.Message;
                // هويةٌ قديمة بجانب «غير متصل» تُقنع المشغّل أن العنوان ما زال هو
                // هو، وهو ما لا يعرفه: الفحص هذه المرة لم يصل لأحد.
                device.RouterIdentity = null;
                device.RouterOsVersion = null;
                _logger.LogWarning("MikroTik {Name} ({Host}:{Port}) offline: {Msg}",
                    device.Name, host, device.ApiPort, ex.Message);
            }
            device.LastCheckedAt = DateTime.Now;
        }
    }
}
