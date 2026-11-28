using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// إدارة عناوين IP: نطاقات بCIDR + تخصيص/تحرير عناوين ثابتة.
    /// العنوان الفعلي يُخزَّن كسطر واحد في StaticIpAssignments بفهرس فريد،
    /// فلا يمكن أن يتكرر عنوان بين مشتركين حتى لو اجتازت القيود الحسابية.
    /// </summary>
    public class IpamService
    {
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public IpamService(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        public async Task<List<IpPool>> GetAllPools()
        {
            return await _context.IpPools
                .Include(p => p.TowerSite)
                .OrderBy(p => p.Name)
                .ToListAsync();
        }

        /// <summary>
        /// لوحة المجمّعات: كل مجمّع وسعته وأرقامه في رحلتين. عدّاد لكل مجمّع على حدة
        /// كان سيجعل فتح الشاشة بعدد المجمّعات رحلة، فشريطُ لا يثبت قبل أن تهدأ كلُّ
        /// رحلةٍ أسوأ من لا شريط.
        /// </summary>
        public async Task<List<object>> GetPoolBoardAsync()
        {
            var pools = await GetAllPools();

            var counts = await _context.StaticIpAssignments
                .GroupBy(a => a.IpPoolId)
                .Select(g => new
                {
                    PoolId = g.Key,
                    Assigned = g.Count(a => a.ClientId != null),
                    Reserved = g.Count(a => a.ClientId == null)
                })
                .ToListAsync();
            var byPool = counts.ToDictionary(c => c.PoolId);

            return pools.Select(p =>
            {
                var (capacity, fault) = CapacityOf(p.Subnet);
                byPool.TryGetValue(p.Id, out var c);
                var assigned = c?.Assigned ?? 0;
                var reserved = c?.Reserved ?? 0;
                var taken = assigned + reserved;
                return (object)new
                {
                    id = p.Id,
                    name = p.Name,
                    subnet = p.Subnet,
                    gateway = p.Gateway,
                    dns1 = p.Dns1,
                    dns2 = p.Dns2,
                    vlanId = p.VlanId,
                    poolType = p.PoolType,
                    towerSiteId = p.TowerSiteId,
                    towerName = p.TowerSite?.Name,
                    notes = p.Notes,
                    isActive = p.IsActive,
                    createdAt = p.CreatedAt,
                    total = capacity,
                    assigned,
                    reserved,
                    free = capacity.HasValue ? capacity.Value - taken : (int?)null,
                    usedPercent = capacity.HasValue && capacity.Value > 0
                        ? Math.Round(taken * 100.0 / capacity.Value, 1)
                        : 0,
                    capacityFault = fault
                };
            }).ToList();
        }

        /// <summary>
        /// عدد العناوين القابلة للتخصيص (بلا عنوان الشبكة والـ broadcast).
        /// قناعٌ أعرض من /30 تركه قاعدةً قديمة: السعة صفرٌ وسببٌ يُعرض، لا رقمٌ
        /// منقلبٌ من حسابٍ بلا إشارة.
        /// </summary>
        private static (int? total, string fault) CapacityOf(string subnet)
        {
            try
            {
                var (_, prefix) = ParseSubnet(subnet);
                if (prefix > 30) return (0, $"قناع /{prefix} لا يترك عناوين قابلة للتخصيص");
                return ((int)((1u << (32 - prefix)) - 2), null);
            }
            catch (Exception ex)
            {
                return (null, ex.Message);
            }
        }

        public async Task<IpPool> GetPool(int id)
        {
            return await _context.IpPools.Include(p => p.TowerSite)
                .FirstOrDefaultAsync(p => p.Id == id);
        }

        public async Task<IpPool> CreatePool(string name, string subnet, string gateway,
            string dns1, string dns2, int? vlanId, string poolType, int? towerSiteId, string notes)
        {
            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم النطاق مطلوب");

            if (await _context.IpPools.AnyAsync(p => p.Name == name))
                throw new Exception("اسم النطاق موجود مسبقاً");

            var (network, prefix) = ParseSubnet(subnet);
            if (prefix > 30)
                throw new Exception("قناع الشبكة يجب أن يكون /30 أو أصغر ليكون فيه عناوين قابلة للتخصيص");

            var pool = new IpPool
            {
                Name = name,
                Subnet = $"{FormatIp(network)}/{prefix}",
                Gateway = gateway?.Trim(),
                Dns1 = dns1?.Trim(),
                Dns2 = dns2?.Trim(),
                VlanId = vlanId,
                PoolType = string.IsNullOrWhiteSpace(poolType) ? "PPPoE" : poolType.Trim(),
                TowerSiteId = towerSiteId,
                Notes = notes,
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _context.IpPools.Add(pool);
            await _context.SaveChangesAsync();
            return pool;
        }

        public async Task<bool> DeletePool(int id)
        {
            var pool = await _context.IpPools.FindAsync(id);
            if (pool == null) return false;

            var assigned = await _context.StaticIpAssignments.CountAsync(a => a.IpPoolId == id && a.ClientId != null);
            if (assigned > 0)
                throw new Exception($"لا يمكن حذف النطاق: فيه {assigned} عنوان مخصص لمشتركين — حرّرها أولاً");

            _context.IpPools.Remove(pool);
            await _context.SaveChangesAsync();
            return true;
        }

        /// <summary>إحصاءة استخدام النطاق: إجمالي، مخصص، حر</summary>
        public async Task<object> GetPoolUsage(int poolId)
        {
            var pool = await _context.IpPools.FindAsync(poolId);
            if (pool == null) throw new Exception("النطاق غير موجود");

            var (network, prefix) = ParseSubnet(pool.Subnet);
            uint total = (1u << (32 - prefix)) - 2; // بدون عنوان الشبكة والـ Broadcast

            var used = await _context.StaticIpAssignments
                .CountAsync(a => a.IpPoolId == poolId && a.ClientId != null);
            var reserved = await _context.StaticIpAssignments
                .CountAsync(a => a.IpPoolId == poolId && a.ClientId == null);

            return new
            {
                PoolId = pool.Id,
                PoolName = pool.Name,
                Subnet = pool.Subnet,
                Total = total,
                Assigned = used,
                Reserved = reserved,
                Free = total - used - reserved
            };
        }

        /// <summary>
        /// أول عنوان حرّ داخل النطاق (network+1 حتى broadcast-1)، مع تجاوز البوابة:
        /// المجمّع يُعرَّف ببوابته، ومن خصّصها لمشترك أسقط كل من خلفه في النطاق.
        /// </summary>
        public async Task<string> NextFreeAddress(int poolId)
        {
            var pool = await _context.IpPools.FindAsync(poolId);
            if (pool == null) throw new Exception("النطاق غير موجود");

            var (network, prefix) = ParseSubnet(pool.Subnet);
            uint first = network + 1;
            uint last = network + (1u << (32 - prefix)) - 2;
            if (first > last) throw new Exception("النطاق لا يحتوي عناوين قابلة للتخصيص");

            var taken = await _context.StaticIpAssignments
                .Where(a => a.IpPoolId == poolId)
                .Select(a => a.Address)
                .ToListAsync();
            var takenSet = taken.Select(a => ToUint(IPAddress.Parse(a))).ToHashSet();
            if (IsUsableHost(pool.Gateway, network, last))
                takenSet.Add(ToUint(IPAddress.Parse(pool.Gateway.Trim())));

            for (uint ip = first; ip <= last; ip++)
                if (!takenSet.Contains(ip))
                    return FormatIp(ip);

            throw new Exception("لا توجد عناوين حرة في النطاق");
        }

        /// <summary>عنوانٌ صالح داخل النطاق (لا شبكةً ولا broadcast ولا نصّاً خارجياً).</summary>
        private static bool IsUsableHost(string candidate, uint network, uint last)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !IPAddress.TryParse(candidate.Trim(), out var addr))
                return false;
            var ip = ToUint(addr);
            return ip > network && ip <= last;
        }

        /// <summary>تخصيص أول عنوان حر لمشترك (أو حجز يدوي بدون مشترك)</summary>
        public async Task<StaticIpAssignment> Assign(int poolId, int? clientId,
            string macAddress, string purpose, int? userId, string specificAddress = null)
        {
            var pool = await _context.IpPools.FindAsync(poolId);
            if (pool == null || !pool.IsActive)
                throw new Exception("النطاق غير موجود أو غير نشط");

            if (clientId != null && !await _context.Clients.AnyAsync(c => c.Id == clientId))
                throw new Exception("العميل غير موجود");

            // الحجزُ بلا مشترك عملٌ على المجمّع، وأما عنوانُ مشتركٍ في مراكزٍ أخرى
            // فليس لهذا الموظّف أن يمسكه ولا أن يقرأ اسمَه.
            if (clientId != null)
                await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId, "تخصيص العنوان");

            string address;
            if (!string.IsNullOrWhiteSpace(specificAddress))
            {
                address = specificAddress.Trim();
                var (network, prefix) = ParseSubnet(pool.Subnet);
                if (!IPAddress.TryParse(address, out var picked))
                    throw new Exception($"صيغة العنوان «{address}» ليست IPv4 صحيحة");
                uint ip = ToUint(picked);
                if (ip <= network || ip >= network + (1u << (32 - prefix)))
                    throw new Exception($"العنوان {address} خارج نطاق {pool.Subnet}");
                if (IsUsableHost(pool.Gateway, network, network + (1u << (32 - prefix)) - 2)
                    && ip == ToUint(IPAddress.Parse(pool.Gateway.Trim())))
                    throw new Exception($"العنوان {address} هو بوابة النطاق — لا يُخصَّص لمشترك");
            }
            else
            {
                address = await NextFreeAddress(poolId);
            }

            if (await _context.StaticIpAssignments.AnyAsync(a => a.Address == address))
                throw new Exception($"العنوان {address} مخصص مسبقاً");

            var assignment = new StaticIpAssignment
            {
                IpPoolId = poolId,
                Address = address,
                ClientId = clientId,
                MacAddress = macAddress?.Trim(),
                Purpose = purpose?.Trim(),
                AssignedAt = clientId != null ? DateTime.Now : null,
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            };

            _context.StaticIpAssignments.Add(assignment);
            await _context.SaveChangesAsync();
            return assignment;
        }

        /// <summary>تحرير عنوان: حذف الخريطة، والعودة للنطاق متاحة. يُرجع السطر ليقال في السجل أي مجمّع نُزِع منه.</summary>
        public async Task<StaticIpAssignment> Release(int assignmentId)
        {
            var a = await _context.StaticIpAssignments.FindAsync(assignmentId);
            if (a == null) return null;
            // المصدرُ السطرُ المخزَّن لا ما يقوله الطلب: الحذفُ لا يملك عميلاً في جسمه.
            if (a.ClientId != null)
                await _branches.EnsureClientVisible(await _branches.CurrentAsync(), a.ClientId, "تحرير العنوان");
            _context.StaticIpAssignments.Remove(a);
            await _context.SaveChangesAsync();
            return a;
        }

        public async Task<List<StaticIpAssignment>> GetAssignments(int? poolId, string search,
            int? clientId, bool onlyAssigned, int page = 1, int pageSize = 100)
        {
            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterOptionalClient(
                _context.StaticIpAssignments
                    .Include(a => a.IpPool)
                    .Include(a => a.Client)
                    .AsQueryable(), scope, a => a.ClientId);

            if (poolId != null) q = q.Where(a => a.IpPoolId == poolId);
            if (clientId != null) q = q.Where(a => a.ClientId == clientId);
            if (onlyAssigned) q = q.Where(a => a.ClientId != null);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(a => a.Address.Contains(search)
                    || (a.Purpose != null && a.Purpose.Contains(search))
                    || (a.Client != null && a.Client.Username.Contains(search)));
            }

            return await q
                .OrderBy(a => a.IpPoolId).ThenBy(a => a.Address)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        /// <summary>عناوين العميل الحالية — لعرضها في Subscriber 360 لاحقاً</summary>
        public async Task<List<StaticIpAssignment>> GetClientAddresses(int clientId)
        {
            // ذاتُ البيانات التي يحميها ملخصُ المشترك، بمنفذٍ ثانٍ: حارسُ القائمة وحده
            // يترك بوابةً مباشرةً تُسمّي عنوانَ جارٍ وماك جهازه.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId, "عناوين المشترك");
            return await _context.StaticIpAssignments
                .Include(a => a.IpPool)
                .Where(a => a.ClientId == clientId)
                .OrderBy(a => a.Address)
                .ToListAsync();
        }

        // ---- حسابات IPv4 ----

        /// <summary>"10.10.0.0/22" → (عنوان الشبكة كرقم host-order، القناع).
        /// يرجع uint لا IPAddress — لأن new IPAddress(long) يعكس ترتيب البايتات.</summary>
        internal static (uint network, int prefix) ParseSubnet(string subnet)
        {
            if (string.IsNullOrWhiteSpace(subnet))
                throw new Exception("صيغة النطاق مطلوبة مثل 10.10.0.0/22");

            var parts = subnet.Trim().Split('/');
            if (parts.Length != 2 || !int.TryParse(parts[1], out int prefix) || prefix < 8 || prefix > 32)
                throw new Exception("صيغة النطاق غير صحيحة — مثال: 10.10.0.0/22");

            if (!IPAddress.TryParse(parts[0], out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                throw new Exception("عنوان الشبكة غير صحيح");

            uint ip = ToUint(addr);
            uint mask = prefix == 0 ? 0 : 0xFFFFFFFFu << (32 - prefix);
            uint network = ip & mask;
            if (network != ip)
                throw new Exception($"العنوان ليس بداية شبكة — البداية الصحيحة: {FormatIp(network)}/{prefix}");

            return (network, prefix);
        }

        internal static uint ToUint(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        internal static string FormatIp(uint ip)
        {
            return $"{(ip >> 24) & 0xFF}.{(ip >> 16) & 0xFF}.{(ip >> 8) & 0xFF}.{ip & 0xFF}";
        }
    }
}
