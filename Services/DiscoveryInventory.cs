using System;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    internal static class DiscoveryInventory
    {
        internal const string AccessPointKind = "AccessPoint", RadioKind = "Radio", PtpKind = "Ptp";
        private static readonly SemaphoreSlim Gate = new(1, 1);

        internal static string Mac(string value)
        {
            var text = (value ?? "").Trim();
            if (!Regex.IsMatch(text, @"\A(?:[0-9a-fA-F]{12}|(?:[0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}|(?:[0-9a-fA-F]{2}-){5}[0-9a-fA-F]{2}|(?:[0-9a-fA-F]{4}\.){2}[0-9a-fA-F]{4})\z"))
                return null;
            var hex = text.Replace(":", "").Replace("-", "").Replace(".", "").ToUpperInvariant();
            if (hex == "000000000000" || (Convert.ToByte(hex[..2], 16) & 1) != 0) return null;
            return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
        }

        internal static string Ip(string value)
        {
            if (!IPAddress.TryParse(value?.Trim(), out var ip) || ip.Equals(IPAddress.Any)
                || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return null;
            return ip.ToString().Length <= 45 ? ip.ToString() : null;
        }

        internal static string Identity(string mac, int? tower, string ip)
            => mac != null ? "mac:" + mac : tower != null && ip != null ? $"ip:{tower}:{ip}" : null;

        // القفل في MySQL يحمي أيضاً عند وجود أكثر من نسخة للتطبيق.
        internal static async Task<IAsyncDisposable> EnterAsync(AppDbContext db)
        {
            await Gate.WaitAsync();
            var lease = new Lease();
            try
            {
                if (db.Database.IsMySql())
                {
                    lease.Connection = db.Database.GetDbConnection();
                    lease.CloseConnection = lease.Connection.State != ConnectionState.Open;
                    if (lease.CloseConnection) await lease.Connection.OpenAsync();
                    lease.Key = "discovery:" + Convert.ToHexString(SHA256.HashData(
                        Encoding.UTF8.GetBytes(lease.Connection.Database)))[..40];
                    await using var cmd = lease.Command("SELECT GET_LOCK(@key, 30)");
                    if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) != 1)
                        throw new InvalidOperationException("الجرد مشغول بمسح أو تعديل آخر؛ أعد المحاولة");
                    lease.Locked = true;
                }
                return lease;
            }
            catch
            {
                await lease.DisposeAsync();
                throw;
            }
        }

        internal static async Task MarkAsync(AppDbContext db, string kind, int targetId,
            int? towerId, string mac, string ip, bool deleted = false, bool targetIsTo = false)
        {
            var rows = await db.DiscoveryOwnerships.Where(o => o.Kind == kind && o.TargetId == targetId).ToListAsync();
            mac = Mac(mac);
            ip = Ip(ip);
            var keys = new[] { Identity(mac, towerId, ip), Identity(null, towerId, ip) }
                .Where(key => key != null).Distinct();
            foreach (var key in keys)
            {
                if (rows.Any(o => o.Identity == key)) continue;
                var existing = db.DiscoveryOwnerships.Local.FirstOrDefault(o => o.Kind == kind && o.Identity == key)
                    ?? await db.DiscoveryOwnerships.FirstOrDefaultAsync(o => o.Kind == kind && o.Identity == key);
                if (existing == null)
                {
                    existing = new DiscoveryOwnership
                    {
                        Kind = kind, Identity = key, TargetId = targetId, TargetIsTo = targetIsTo, TowerSiteId = towerId,
                        MacAddress = mac, ObservedIp = ip
                    };
                    db.DiscoveryOwnerships.Add(existing);
                }
                // لا نسرق هوية بطاقة أخرى عند تعديل عنوان متعارض.
                if (existing.TargetId == targetId) rows.Add(existing);
            }
            foreach (var row in rows.Concat(db.DiscoveryOwnerships.Local
                .Where(o => o.Kind == kind && o.TargetId == targetId)).Distinct())
            {
                row.IsManual = true;
                row.IsSuppressed |= deleted;
            }
        }

        private sealed class Lease : IAsyncDisposable
        {
            internal DbConnection Connection;
            internal string Key;
            internal bool CloseConnection, Locked;
            internal DbCommand Command(string sql)
            {
                var cmd = Connection.CreateCommand();
                cmd.CommandText = sql;
                var p = cmd.CreateParameter();
                p.ParameterName = "@key";
                p.Value = Key;
                cmd.Parameters.Add(p);
                return cmd;
            }
            public async ValueTask DisposeAsync()
            {
                try
                {
                    if (Locked)
                    {
                        await using var cmd = Command("SELECT RELEASE_LOCK(@key)");
                        await cmd.ExecuteScalarAsync();
                    }
                }
                finally
                {
                    try { if (CloseConnection && Connection != null) await Connection.CloseAsync(); }
                    finally { Gate.Release(); }
                }
            }
        }
    }
}
