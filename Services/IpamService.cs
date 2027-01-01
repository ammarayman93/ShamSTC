using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Helpers;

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
                var (capacity, fault) = CapacityOf(p);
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
                    rangeStart = p.RangeStart,
                    rangeEnd = p.RangeEnd,
                    sourceRouterId = p.SourceRouterId,
                    syncedAt = p.SyncedAt,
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
        /// عددُ العناوينِ التي يملكُ المجمّعُ أن يُعطيَها فعلاً. بلا مدىً مكتوبٍ هي الشبكةُ
        /// بـCIDR مطروحاً منها عنوانُ الشبكةِ والبثُّ؛ ومع مدىً من الراوترِ هو ذلكَ المدى —
        /// لأنَّ العنوانَ داخلَ الـ CIDR لا يقبلُهُ الراوترُ بالضرورة، فيبقى مشتركٌ «مخصَّصٌ»
        /// في اللوحةِ ولا يرفعُ جلسةً. قناعٌ أعرضُ من /30 تركُهُ قاعدةً قديمةٌ: السعةُ صفرٌ
        /// وسببٌ يُعرَضُ، لا رقمٌ منقلبٌ من حسابٍ بلا إشارةٍ.
        /// </summary>
        private static (int? total, string fault) CapacityOf(IpPool pool)
        {
            var (first, last, fault, message) = WindowOf(pool);
            if (fault != WindowFault.None)
                return (fault == WindowFault.NoRoom ? (int?)0 : null, message);
            return ((int)(last.Value - first.Value + 1), null);
        }

        internal enum WindowFault
        {
            /// <summary>نافذةٌ صالحةٌ.</summary>
            None = 0,
            /// <summary>النصُّ المخزَّنُ لا يُقرأُ شبكةً ولا مدىً — لا رقمَ يُعرضُ معَهُ.</summary>
            BadSubnet = 1,
            /// <summary>الشبكةُ والمدى مقروءانِ لكنْ لا يبقى عنوانٌ يُمنحُ — السعةُ صفرٌ.</summary>
            NoRoom = 2
        }

        /// <summary>
        /// نافذةُ العناوينِ التي يجوزُ للمجمّعِ أن يُخصِّصَ منها، بأرقامٍ host-order. المدى
        /// المُعلَنُ يُقصُّ على الشبكةِ التي ينتمي إليها: عنوانُ الشبكةِ والبثُّ لا يُمنحانِ ولو
        /// كتبَهما الراوترُ، ومنحُهما يقطعُ المشتركينَ كلَّهم لا واحداً.
        /// </summary>
        internal static (uint? first, uint? last, WindowFault fault, string message) WindowOf(IpPool pool)
        {
            uint network;
            int prefix;
            try
            {
                var parsed = ParseSubnet(pool?.Subnet);
                network = parsed.network;
                prefix = parsed.prefix;
            }
            catch (Exception ex)
            {
                return (null, null, WindowFault.BadSubnet, ex.Message);
            }

            uint size = 1u << (32 - prefix);
            if (size < 3)
                return (null, null, WindowFault.NoRoom,
                    $"قناع /{prefix} لا يترك عناوين قابلة للتخصيص");
            uint broadcast = network + size - 1;
            uint hostFirst = network + 1;
            uint hostLast = broadcast - 1;

            var hasRange = !string.IsNullOrWhiteSpace(pool.RangeStart)
                           || !string.IsNullOrWhiteSpace(pool.RangeEnd);
            if (!hasRange) return (hostFirst, hostLast, WindowFault.None, null);

            if (!TryIpv4(pool.RangeStart, out var start) || !TryIpv4(pool.RangeEnd, out var end)
                || start > end)
                return (null, null, WindowFault.BadSubnet,
                    $"مدى المجمّع «{pool.RangeStart}-{pool.RangeEnd}» ليس زوجَ IPv4 مرتَّبينِ");

            if (start < network || end > broadcast)
                return (null, null, WindowFault.BadSubnet,
                    $"مدى المجمّع {pool.RangeStart}-{pool.RangeEnd} خارج الشبكة {pool.Subnet}");

            uint first = Math.Max(start, hostFirst);
            uint last = Math.Min(end, hostLast);
            if (first > last)
                return (null, null, WindowFault.NoRoom,
                    $"مدى المجمّع {pool.RangeStart}-{pool.RangeEnd} لا يبقى منه عنوانٌ صالحٌ");

            return (first, last, WindowFault.None, null);
        }

        /// <summary>
        /// أربعةُ أرباعٍ ونطاقُ IPv4. «TryParse» وحدَها تقبلُ نصّاً ناقصاً («10.200») فتقلبه
        /// عنواناً لا يشبهُ ما كتبَهُ الراوترُ، ومن يقرأُ مدىً مقلوباً بهذا يفتحُ مجمّعاً
        /// بعنوانينِ لا معنى لهما.
        /// </summary>
        internal static bool TryIpv4(string text, out uint ip)
        {
            ip = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var trimmed = text.Trim();
            if (trimmed.Split('.').Length != 4) return false;
            if (!IPAddress.TryParse(trimmed, out var addr)
                || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
            ip = ToUint(addr);
            return true;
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

        /// <summary>
        /// إحصاءة استخدام النطاق: إجمالي، مخصص، حر. الإجمالي هو نافذةُ التخصيصِ لا الـ CIDR:
        /// مجمّعٌ مستوردٌ من الراوتر بمدًى أضيقَ من شبكتهِ يبيعُ في اللوحةِ عناوينَ لا يمنحُها
        /// الراوترُ، والرقمُ الأكبرُ من الحقيقةِ أسوأُ من الرقمِ الأصغرِ لأنَّهُ يؤجّلُ الشراء.
        /// </summary>
        public async Task<object> GetPoolUsage(int poolId)
        {
            var pool = await _context.IpPools.FindAsync(poolId);
            if (pool == null) throw new Exception("النطاق غير موجود");

            var (first, last, fault, message) = WindowOf(pool);
            // صفرٌ يعني «لا شيءَ يُمنَحُ»، ولا شيءَ يعني «لا نعلمُ»: مجمّعٌ مدى الراوترِ فيهِ
            // خارجَ شبكتِهِ لا يُعرَضُ بصفرٍ فيُشترَى فوقَهُ ما لا يُحتملُ.
            uint? total = fault switch
            {
                WindowFault.None => last.Value - first.Value + 1,
                WindowFault.NoRoom => 0,
                _ => null
            };

            var used = await _context.StaticIpAssignments
                .CountAsync(a => a.IpPoolId == poolId && a.ClientId != null);
            var reserved = await _context.StaticIpAssignments
                .CountAsync(a => a.IpPoolId == poolId && a.ClientId == null);

            return new
            {
                PoolId = pool.Id,
                PoolName = pool.Name,
                Subnet = pool.Subnet,
                RangeStart = pool.RangeStart,
                RangeEnd = pool.RangeEnd,
                Total = total,
                Assigned = used,
                Reserved = reserved,
                Free = total.HasValue ? Math.Max(0, (long)total.Value - used - reserved) : (long?)null,
                capacityFault = fault == WindowFault.None ? null : message
            };
        }

        /// <summary>
        /// أول عنوان حرّ داخل نافذة التخصيص، مع تجاوز البوابة: المجمّع يُعرَّف ببوابته،
        /// ومن خصّصها لمشترك أسقط كل من خلفه في النطاق.
        /// </summary>
        public async Task<string> NextFreeAddress(int poolId)
        {
            var pool = await _context.IpPools.FindAsync(poolId);
            if (pool == null) throw new Exception("النطاق غير موجود");

            var (first, last, fault, message) = WindowOf(pool);
            if (fault != WindowFault.None) throw new Exception(message);

            var taken = await _context.StaticIpAssignments
                .Where(a => a.IpPoolId == poolId)
                .Select(a => a.Address)
                .ToListAsync();
            var takenSet = taken.Select(a => ToUint(IPAddress.Parse(a))).ToHashSet();
            if (TryIpv4(pool.Gateway, out var gateway)
                && gateway >= first.Value && gateway <= last.Value)
                takenSet.Add(gateway);

            for (uint ip = first.Value; ip <= last.Value; ip++)
                if (!takenSet.Contains(ip))
                    return FormatIp(ip);

            throw new Exception("لا توجد عناوين حرة في النطاق");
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
                var (first, last, fault, message) = WindowOf(pool);
                if (fault != WindowFault.None) throw new Exception(message);
                if (!TryIpv4(address, out var ip))
                    throw new Exception($"صيغة العنوان «{address}» ليست IPv4 صحيحة");
                if (ip < first.Value || ip > last.Value)
                    throw new Exception(
                        $"العنوان {address} خارج ما يمنحهُ الراوترُ في {pool.Name} ({FormatIp(first.Value)}–{FormatIp(last.Value)})");
                if (TryIpv4(pool.Gateway, out var gateway) && ip == gateway
                    && gateway >= first.Value && gateway <= last.Value)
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
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 100);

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
                .Skip(Paging.Offset(page, pageSize))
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

        // ---- استيرادُ حِزَمِ العناوينِ من MikroTik ----

        public const string PlanNew = "new";
        public const string PlanDuplicate = "duplicate";
        public const string PlanOverlap = "overlap";
        public const string PlanInvalid = "invalid";

        /// <summary>أنواعُ المجمّعات المقبولةُ في اللوحةِ — جسمُ الطلبِ لا يضيفُ نوعاً جديداً.</summary>
        public static readonly string[] PoolTypes = { "PPPoE", "Static", "Hotspot", "Management", "Other" };

        /// <summary>مقطعٌ [First,Last] بأرقامِ host-order، كما كتبَ الراوترُ لا كما وسّعتهُ شبكةٌ.</summary>
        internal readonly struct RouterSpan
        {
            public RouterSpan(uint first, uint last) { First = first; Last = last; }
            public uint First { get; }
            public uint Last { get; }
        }

        /// <summary>
        /// نصُّ «ranges» ← مقاطعُ مرتَّبةٌ غيرُ متداخلةٍ. يُقبلُ «a» و«a-b» و«a/n» وقوائمُها
        /// بفاصلةٍ، وتُرفضُ القائمةُ كلُّها دونَ تصحيحٍ أيِّ مقطعٍ: مدىً معكوسٌ يُقرأُ على أنَّهُ
        /// وسيعٌ يسجّلُ مجمّعاً لا يُصدّقُهُ أحدٌ عندَ أولِ انقطاعٍ، والرفضُ يسمَعُهُ المشغّلُ
        /// فيُصلِحُ الراوترَ، والتصحيحُ الصامتُ يُخبّئُ الخطأَ في قاعدةِ البياناتِ.
        /// </summary>
        internal static (List<RouterSpan> spans, string error) ParseRouterRanges(string text)
        {
            var spans = new List<RouterSpan>();
            if (string.IsNullOrWhiteSpace(text))
                return (null, "لا مدى مكتوباً في الحزمة");

            foreach (var rawToken in text.Split(','))
            {
                // أقواسُ بعضِ الإصداراتِ «<…» و«…>» تعني حدوداً مفتوحةً — تُقرأُ كما لو لم تكن.
                var token = rawToken.Trim().Trim('<', '>').Trim();
                if (token.Length == 0) continue;

                uint first, last;
                if (token.Contains('/'))
                {
                    if (token.Contains('-'))
                        return (null, $"«{token}» مزيجٌ من CIDR ومدىً في مقطعٍ واحدٍ");
                    var parts = token.Split('/');
                    if (parts.Length != 2 || !int.TryParse(parts[1], out int prefix)
                        || prefix < 8 || prefix > 32)
                        return (null, $"«{token}» ليس CIDR بقناعٍ بين /8 و/32");
                    if (!TryIpv4(parts[0], out var network))
                        return (null, $"«{parts[0]}» ليس عنوانَ IPv4 بأربعةِ أرباعٍ");
                    uint mask = prefix == 0 ? 0 : 0xFFFFFFFFu << (32 - prefix);
                    if ((network & mask) != network)
                        return (null, $"«{token}» ليس بدايةَ شبكةٍ — البدايةُ {FormatIp(network & mask)}/{prefix}");
                    uint size = prefix == 32 ? 1u : 1u << (32 - prefix);
                    first = network;
                    last = network + size - 1;
                }
                else if (token.Contains('-'))
                {
                    var parts = token.Split('-');
                    if (parts.Length != 2 || !TryIpv4(parts[0], out first) || !TryIpv4(parts[1], out last))
                        return (null, $"«{token}» ليس مدىً من عنوانينِ صحيحينِ");
                    if (first > last)
                        return (null, $"«{token}» مدىً معكوسٌ — أوّلُهُ أكبرُ من آخرِهِ");
                }
                else
                {
                    if (!TryIpv4(token, out first))
                        return (null, $"«{token}» ليس عنوانَ IPv4 بأربعةِ أرباعٍ");
                    last = first;
                }
                spans.Add(new RouterSpan(first, last));
            }

            if (spans.Count == 0) return (null, "لا مدى مكتوباً في الحزمة");

            spans.Sort((a, b) => a.First.CompareTo(b.First));
            var merged = new List<RouterSpan> { spans[0] };
            for (int i = 1; i < spans.Count; i++)
            {
                var prev = merged[merged.Count - 1];
                var cur = spans[i];
                bool touches = prev.Last == uint.MaxValue || cur.First <= prev.Last + 1;
                if (touches)
                    merged[^1] = new RouterSpan(prev.First, Math.Max(prev.Last, cur.Last));
                else
                    merged.Add(cur);
            }
            return (merged, null);
        }

        /// <summary>
        /// أضيقُ شبكةٍ تحوي المقطعَ كلَّهُ: القناعُ هو عددُ البتاتِ العليا المشتركةِ بينَ أوّلِ
        /// عنوانٍ وآخرِهِ. ومن يحسبُ القناعَ من أوّلِ عنوانٍ وحدَهُ شبكةٌ لا تسعُ المدى، فيُرفَضُ
        /// المدى عندَ أولِ تخصيصٍ لأنَّهُ «خارجَ الشبكةِ».
        /// </summary>
        internal static (uint network, int prefix) SmallestBlock(uint first, uint last)
        {
            uint diff = first ^ last;
            int bits = 0;
            while (diff != 0)
            {
                bits++;
                diff >>= 1;
            }
            uint mask = bits == 0 ? uint.MaxValue : 0xFFFFFFFFu << bits;
            return (first & mask, 32 - bits);
        }

        /// <summary>
        /// خطةُ الاستيرادِ — دالّةٌ خالصةٌ تُجرَّبُ بلا راوترٍ ولا قاعدةٍ: كلُّ سطرٍ من
        /// «/ip/pool» يُفسَّرُ ثم يُقارَنُ بالمجمّعاتِ المسجَّلةِ وبما سبقَهُ من السطورِ في
        /// القائمةِ نفسِها، فالحزمةُ الثانيةُ المتقاطعةُ مع الأولى تُعلَّمُ ولا تُستورَدُ مرَّتَينِ.
        /// النوافذُ كلُّها نافذةُ التخصيصِ لا الـ CIDR: التقاطعُ عنواناً واحداً مشتركاً يكفي.
        /// </summary>
        internal static List<RouterPoolPlan> PlanPools(IEnumerable<RouterIpPool> routerPools, IReadOnlyList<IpPool> existingPools)
        {
            var byName = new Dictionary<string, IpPool>(StringComparer.OrdinalIgnoreCase);
            var windows = new List<(string Name, uint First, uint Last)>();
            foreach (var p in existingPools ?? new List<IpPool>())
            {
                var existingName = p?.Name?.Trim();
                if (string.IsNullOrEmpty(existingName)) continue;
                byName[existingName] = p;
                var (wFirst, wLast, fault, _) = WindowOf(p);
                if (fault == WindowFault.None) windows.Add((existingName, wFirst.Value, wLast.Value));
            }

            var plans = new List<RouterPoolPlan>();
            foreach (var row in routerPools ?? new List<RouterIpPool>())
            {
                var name = row?.Name?.Trim() ?? "";
                var plan = new RouterPoolPlan
                {
                    Name = name,
                    Ranges = row?.Ranges?.Trim() ?? "",
                    Comment = row?.Comment?.Trim() ?? ""
                };
                plans.Add(plan);

                if (name.Length == 0)
                {
                    plan.Status = PlanInvalid;
                    plan.Reason = "حزمةٌ بلا اسمٍ على الراوترِ";
                    continue;
                }

                var (spans, parseError) = ParseRouterRanges(plan.Ranges);
                if (parseError != null)
                {
                    plan.Status = PlanInvalid;
                    plan.Reason = parseError;
                    continue;
                }
                plan.SpanCount = spans.Count;

                var (block, prefix) = SmallestBlock(spans[0].First, spans[^1].Last);
                if (prefix < 8)
                {
                    plan.Status = PlanInvalid;
                    plan.Reason = $"مدىً أعرضُ من /8 ({FormatIp(spans[0].First)}–{FormatIp(spans[^1].Last)}) لا تسعُهُ شبكةٌ في اللوحةِ";
                    continue;
                }
                plan.Subnet = $"{FormatIp(block)}/{prefix}";
                plan.RangeStart = FormatIp(spans[0].First);
                plan.RangeEnd = FormatIp(spans[^1].Last);

                var (wFirst, wLast, windowFault, windowMessage) = WindowOf(new IpPool
                {
                    Subnet = plan.Subnet,
                    RangeStart = plan.RangeStart,
                    RangeEnd = plan.RangeEnd
                });
                if (windowFault != WindowFault.None)
                {
                    plan.Status = PlanInvalid;
                    plan.Reason = windowMessage;
                    continue;
                }
                plan.Capacity = (int)(wLast.Value - wFirst.Value + 1);

                if (byName.TryGetValue(name, out var twin))
                {
                    plan.Status = PlanDuplicate;
                    plan.ExistingPoolId = twin.Id;
                    var unchanged = string.Equals(twin.Subnet?.Trim(), plan.Subnet, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(twin.RangeStart?.Trim(), plan.RangeStart, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(twin.RangeEnd?.Trim(), plan.RangeEnd, StringComparison.OrdinalIgnoreCase);
                    plan.Reason = unchanged
                        ? $"مستوردٌ من قبلُ بالأرقامِ نفسِها في المجمّعِ #{twin.Id} — لا كتابةَ"
                        : $"الاسمُ محجوزٌ لمجمّعٍ بأرقامٍ أخرى ({twin.Subnet} · {twin.RangeStart}-{twin.RangeEnd}) — سمِّ الحزمةَ غيرَهُ أو حرّرِ المجمّعَ";
                    continue;
                }

                var clash = windows.FirstOrDefault(w => w.First <= wLast.Value && wFirst.Value <= w.Last);
                if (clash.Name != null)
                {
                    plan.Status = PlanOverlap;
                    plan.Reason = $"يتقاطعُ مع «{clash.Name}» ({FormatIp(clash.First)}–{FormatIp(clash.Last)}) — مجمّعانِ يتنازعانِ العنوانَ نفسَهُ لا يُخصَّصُ منهما أحدٌ";
                    continue;
                }

                plan.Status = PlanNew;
                windows.Add((name, wFirst.Value, wLast.Value));
            }

            return plans;
        }

        /// <summary>
        /// معاينةُ ما في يدِ المتحكّمِ من حِزَمِ الراوترِ. لا قراءةَ للشبكةِ هنا: النصُّ الخامُ
        /// يأتي من علبةٍ سُئِلَتْ للتوّ، فتُحمَلُ الخطةُ على المجمّعاتِ المسجَّلةِ وحدها.
        /// </summary>
        public async Task<List<RouterPoolPlan>> PlanAsync(IEnumerable<RouterIpPool> routerPools)
            => PlanPools(routerPools, await GetAllPools());

        /// <summary>
        /// كتابةُ المجمّعاتِ: كلُّ حزمةٍ تُخطَّطُ ثم تُكتَبُ وتُضافُ إلى ما قارَنَتهُ، فالحزمةُ
        /// التاليةُ ترى السابقةَ مباشرةً ولا يفتحُ الاستيرادُ تقاطعاً في الرحلةِ نفسِها.
        /// حزمةٌ تفشلُ لا تُبطِلُ ما قبلَها — والنتيجةُ تسمّي كلَّ واحدةٍ بحالِها، لأنَّ
        /// «فشلتَ جميعاً» تُعيدُ المشغّلَ إلى قائمةٍ لا يعرفُ أيَّ سطرٍ منها كَتَبَ الراوترُ.
        /// </summary>
        public async Task<IpPoolImportResult> ImportAsync(IEnumerable<RouterIpPool> chosen,
            int? deviceId, int? towerSiteId, string poolType)
        {
            var rows = (chosen ?? Enumerable.Empty<RouterIpPool>())
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Name))
                .ToList();
            if (rows.Count == 0) throw new Exception("لم تُحدَّد أيُّ حزمةٍ من الراوتر");

            var type = string.IsNullOrWhiteSpace(poolType) ? "PPPoE" : poolType.Trim();
            if (!PoolTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                throw new Exception($"نوعُ المجمّع «{type}» غيرُ معروفٍ — المقبولُ: {string.Join("، ", PoolTypes)}");
            type = PoolTypes.First(t => string.Equals(t, type, StringComparison.OrdinalIgnoreCase));

            if (towerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج المحدَّد غير موجود");

            var existing = await GetAllPools();
            var result = new IpPoolImportResult();

            // ترتيبٌ أبجديٌّ ثابتٌ: اختيارُ الحزمِ نفسِها يجبُ أن يُنتجَ المجمّعاتِ نفسَها،
            // والرابحُ في تقاطعٍ بينَ حزمتَينِ يُحدَّدُ بالاسمِ لا بوقتِ إجابةِ الراوترِ.
            foreach (var row in rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                var named = new RouterIpPool
                {
                    // الاسمُ عمودٌ بطولِ 100 وحزَمُ الراوترِ قد تحملُ ألقاباً أطولَ: القصُّ
                    // قبلَ التخطيطِ لا بعدَهُ، وإلّا صارَ الاسمُ المكرَّرُ استثناءَ قاعدةٍ.
                    Name = row.Name.Trim().Length > 100 ? row.Name.Trim().Substring(0, 100) : row.Name.Trim(),
                    Ranges = row.Ranges,
                    Comment = row.Comment
                };
                var plan = PlanPools(new[] { named }, existing).Single();
                if (plan.Status != PlanNew)
                {
                    result.Skipped.Add(new SkippedIpPool
                    {
                        Name = plan.Name,
                        Status = plan.Status,
                        Reason = plan.Reason
                    });
                    continue;
                }

                var pool = new IpPool
                {
                    Name = plan.Name,
                    Subnet = plan.Subnet,
                    RangeStart = plan.RangeStart,
                    RangeEnd = plan.RangeEnd,
                    PoolType = type,
                    TowerSiteId = towerSiteId,
                    SourceRouterId = deviceId,
                    SyncedAt = DateTime.Now,
                    Notes = ImportNote(named),
                    IsActive = true,
                    CreatedAt = DateTime.Now
                };
                _context.IpPools.Add(pool);
                await _context.SaveChangesAsync();
                existing.Add(pool);

                result.Imported.Add(new ImportedIpPool
                {
                    PoolId = pool.Id,
                    Name = pool.Name,
                    Subnet = pool.Subnet,
                    RangeStart = pool.RangeStart,
                    RangeEnd = pool.RangeEnd,
                    Capacity = plan.Capacity ?? 0,
                    Warning = plan.SpanCount > 1
                        ? $"مدى الراوتر متقطّعٌ في {plan.SpanCount} مقاطعَ — المجمّعُ يسعُها كلَّها، والفراغاتُ بينَها لا يعبّرُ عنها نموذجُ اللوحةِ"
                        : null
                });
            }

            return result;
        }

        /// <summary>
        /// النصُّ الخامُ يبقى في الملاحظاتِ: حين يختلفُ الراوترُ عن اللوحةِ بعدَ شهرٍ، السطرُ
        /// الذي كَتَبَهُ الراوترُ هو الدليلُ، لا رقمٌ احتُسِبَ منهُ.
        /// </summary>
        private static string ImportNote(RouterIpPool row)
        {
            var note = $"مستوردٌ من «/ip/pool» — المدى كما كتبَهُ الراوترُ: {row.Ranges}";
            var comment = row.Comment?.Trim();
            if (!string.IsNullOrEmpty(comment)) note += $" · تعليقُ الراوترِ: {comment}";
            return note.Length > 300 ? note.Substring(0, 300) : note;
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
