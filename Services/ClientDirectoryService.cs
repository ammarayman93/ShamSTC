using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>رفضٌ بسببٍ واضح يصل الشاشة كما كُتب — لا رسالة عامّة.</summary>
    public class ClientDirectoryException : Exception
    {
        public ClientDirectoryException(string message) : base(message) { }
    }

    /// <summary>خلاصة عميل تكفي للقرار: لا صور ولا كلمات مرور داخل هذه النافذة.</summary>
    public class ClientBrief
    {
        public int Id { get; set; }
        public string Username { get; set; }
        public string FullName { get; set; }
        public string Phone { get; set; }
        public string NationalId { get; set; }
        public string City { get; set; }
        public string Area { get; set; }
        public string Status { get; set; }
        public string VerificationStatus { get; set; }
        public string BranchName { get; set; }
        public DateTime CreatedAt { get; set; }
        public int Subscriptions { get; set; }
        public int ActiveSubscriptions { get; set; }
        public int Invoices { get; set; }
        public decimal UnpaidTotal { get; set; }
        public int Payments { get; set; }
        public decimal PaidTotal { get; set; }
        public int Tickets { get; set; }
        /// <summary>مجموع السجلات: الميزان الذي يبقي الأثقل لا الأحدث.</summary>
        public int RecordWeight => Subscriptions + Invoices + Payments + Tickets;
    }

    public class DuplicateGroup
    {
        /// <summary>القيمة المتطابقة نفسها (الرقم الوطني، الهاتف، جذر الاسم…).</summary>
        public string MatchValue { get; set; }
        /// <summary>nationalId | phone | usernameFamily | nameArea</summary>
        public string PrimaryReason { get; set; }
        public string PrimaryReasonLabel { get; set; }
        /// <summary>كل الأوجه التي جمعت هؤلاء: رقمٌ وطني وهاتف معاً أقوى من وجه واحد.</summary>
        public List<string> Reasons { get; } = new();
        public List<string> ReasonLabels { get; } = new();
        /// <summary>high | medium</summary>
        public string Confidence { get; set; }
        public int SuggestedWinnerId { get; set; }
        public List<ClientBrief> Clients { get; } = new();
    }

    public class DuplicatesReport
    {
        public int ScannedClients { get; set; }
        public int ClientsInGroups { get; set; }
        public int GroupCount { get; set; }
        public bool Truncated { get; set; }
        public List<DuplicateGroup> Groups { get; } = new();
        /// <summary>لماذا لا يظهر تكرار الماك: فهرس فريد في القاعدة يمنع أصلاً صفّين به.</summary>
        public string Note { get; set; }
    }

    public class MergeMove
    {
        public string TableName { get; set; }
        public string Label { get; set; }
        public int Count { get; set; }
    }

    public class MergePlan
    {
        public int LoserId { get; set; }
        public int WinnerId { get; set; }
        public ClientBrief Loser { get; set; }
        public ClientBrief Winner { get; set; }
        public List<MergeMove> Moves { get; } = new();
        public int TotalRows => Moves.Sum(m => m.Count);
        /// <summary>حواجز تُرفع بقرار صريح (تصريح + سبب)، لا بضغطةِ زرٍّ من الواجهة.</summary>
        public List<string> Blockers { get; } = new();
        /// <summary>حقائق تُعرض ولا تمنع: ما لن يتغيّر مهما طُبّق الدمج.</summary>
        public List<string> Notes { get; } = new();
        public bool RequiresForce => Blockers.Count > 0;
        public bool LoserHasRadiusAccount { get; set; }
        public bool RadiusKnown { get; set; }
    }

    /// <summary>
    /// دليل العملاء: توثيق الهوية، كشف المكرّرين، ودمجهم.
    ///
    /// ثلاث حالات بلا وسيط مخزّن — نفس هندسة استيراد الدفاتر:
    ///  - Duplicates: قراءةٌ واحدة خفيفة الإسقاط ثم تجميع في الذاكرة، لأن «نفس الشخص»
    ///    وجهٌ رابع عشر لا عمود واحد؛ أربع مفاتيح تُجمع بمجموعةٍ متّحدة الأجزاء.
    ///  - Preview/Apply: الخطة تُبنى بنفس الكود في الحالتين، فلا يختلف المعروض عن المنفَّذ.
    ///  - Undo: يمسّ الصفوف المذكورة في ClientMergeItems فقط، لا «كل صفوف المغادر»،
    ///    لأن دمجاً ثانياً قد نقل بعضها بعد ذلك إلى عميل ثالث.
    ///
    /// ما لا يلمسه الدمج عمداً: هوية RADIUS (قطع إنترنت مشترك حيّ قرارٌ ليس هنا)،
    /// أرقام الفواتير الحاملة لمعرّف العميل، سجل التدقيق، والأسماء المنقوشة في سطور البيع.
    /// </summary>
    public class ClientDirectoryService
    {
        private readonly AppDbContext _context;
        private readonly RadiusService _radius;
        private readonly BranchScopeService _branches;

        public ClientDirectoryService(AppDbContext context, RadiusService radius, BranchScopeService branches)
        {
            _context = context;
            _radius = radius;
            _branches = branches;
        }

        /// <summary>كل جدول يحمل ClientId. الاسم عربي لأن الشاشة تعرضه كما هو.</summary>
        private static readonly (string Table, string Label)[] ClientTables =
        {
            ("Subscriptions", "اشتراكات"),
            ("Invoices", "فواتير اشتراك"),
            ("Payments", "دفعات"),
            ("Tickets", "تذاكر"),
            ("Devices", "أجهزة"),
            ("ClientOrders", "طلبات شراء"),
            ("InstallationRequests", "طلبات تركيب"),
            ("Quotations", "عروض أسعار"),
            ("SalesInvoices", "فواتير بيع"),
            ("Sales", "حركات بيع"),
            ("SubscriberCpes", "أجهزة CPE"),
            ("StaticIpAssignments", "عناوين IP ثابتة"),
        };

        private static readonly Dictionary<string, string> ReasonLabels = new(StringComparer.Ordinal)
        {
            ["nationalId"] = "رقم وطني واحد",
            ["phone"] = "هاتف واحد",
            ["usernameFamily"] = "حسابان من جذر اسم واحد",
            ["nameArea"] = "الاسم والمنطقة متطابقان",
        };

        // الأقوى يفوز بالاسم: وجهٌ قطعيّ يكفي لتسمية المجموعة.
        private static readonly Dictionary<string, int> ReasonPriority = new(StringComparer.Ordinal)
        {
            ["nationalId"] = 1,
            ["phone"] = 2,
            ["usernameFamily"] = 3,
            ["nameArea"] = 4,
        };

        private static readonly string[] ReasonOrder = { "nationalId", "phone", "usernameFamily", "nameArea" };

        // ==================== التوثيق ====================

        /// <summary>
        /// تسجيل قرار التوثيق. الحالة كلمة مفتاحية محصورة: «verified» بحرفٍ مختلف أو
        /// بنصٍّ حرّ كان يفلت من فلترة اللوحة، فيبقى العميل معلّقاً بين حالتين لا تعرفهما.
        /// </summary>
        public async Task<ClientBrief> SetVerificationAsync(
            int clientId, string status, string note, int? staffUserId)
        {
            var normalized = (status ?? "").Trim().ToLowerInvariant();
            if (normalized != "verified" && normalized != "rejected" && normalized != "unverified")
                throw new ClientDirectoryException("حالة التوثيق أحد ثلاثة: موثّق، مرفوض، أو غير موثّق");

            var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == clientId);
            if (client == null)
                throw new ClientDirectoryException("العميل غير موجود");

            // الحارس قبل تاريخ العميل: قرارُ توثيقٍ يختم هوية مشتركٍ في مركزٍ جارٍ
            // يُلزم مركز صاحبه، و«غير موجود» كذبةٌ و«لا إذن» هي الحقيقة.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), client.Id, "توثيق الهوية");

            if (client.MergedIntoId.HasValue)
                throw new ClientDirectoryException(
                    $"هذا العميل دُمج سابقاً في العميل {client.MergedIntoId} — وثّق الباقي بدل الشاهد");

            client.VerificationStatus = normalized == "verified" ? "Verified"
                : normalized == "rejected" ? "Rejected" : "Unverified";
            // الموثِّق والتاريخ لأثر القرار لا للزينة: عند شكوى مشترك يسأل المدير
            // «مَن نظر آخر مرة وماذا كتب؟» — والرفض يُسجَّل كما يُسجَّل القبول.
            client.VerifiedAt = DateTime.Now;
            client.VerifiedById = staffUserId;
            client.VerificationNote = Truncate(note?.Trim(), 300);

            await _context.SaveChangesAsync();

            return await BriefAsync(client.Id);
        }

        // ==================== كشف التكرار ====================

        /// <summary>صفٌّ خفيف الإسقاط: أعمدة الصور أربعة LONGTEXT لا حاجة لها هنا.</summary>
        private class ClientRow
        {
            public int Id { get; set; }
            public string Username { get; set; }
            public string FullName { get; set; }
            public string Phone { get; set; }
            public string NationalId { get; set; }
            public string City { get; set; }
            public string Area { get; set; }
            public string Status { get; set; }
            public string VerificationStatus { get; set; }
            public string BranchName { get; set; }
            public DateTime CreatedAt { get; set; }
        }

        public async Task<DuplicatesReport> FindDuplicatesAsync(int maxGroups = 60)
        {
            if (maxGroups <= 0) maxGroups = 60;
            if (maxGroups > 500) maxGroups = 500;

            var scope = await _branches.CurrentAsync();

            // مكرّرٌ في مركزٍ جارٍ ليس شأنَ هذه الشاشة: الكشف يعرض الأسماء والهواتف
            // والأرقام الوطنية، فالقائمة نفسها تسريبٌ قبل أن يكون الدمج فعلاً.
            var rows = await _branches.Filter(
                    _context.Clients.AsNoTracking().Where(c => c.MergedIntoId == null),
                    scope, c => c.BranchId)
                .Select(c => new ClientRow
                {
                    Id = c.Id,
                    Username = c.Username,
                    FullName = c.FullName,
                    Phone = c.Phone,
                    NationalId = c.NationalId,
                    City = c.City,
                    Area = c.Area,
                    Status = c.Status,
                    VerificationStatus = c.VerificationStatus,
                    BranchName = c.Branch != null ? c.Branch.Name : null,
                    CreatedAt = c.CreatedAt,
                })
                .ToListAsync();

            var report = new DuplicatesReport
            {
                ScannedClients = rows.Count,
                Note = "عنوان MAC ليس وجهاً من وجوه البحث: IX_Clients_MacAddress فريد في القاعدة، "
                     + "فلا يوجد فيه صفّان متكرّران أصلاً — الأربعة الباقية هي ما يتكرّر فعلاً.",
            };

            // union-find: المكرّر هو الشخص لا العمود. صفٌّ شارك رقمه الوطني في مجموعة
            // وهاتفه في أخرى شخصٌ واحد بثلاث بطاقات، لا تكراران منفصلان.
            var parent = new Dictionary<int, int>();
            var matches = new Dictionary<int, List<(string Reason, string Value)>>();

            int Find(int x)
            {
                if (!parent.TryGetValue(x, out var p)) { parent[x] = x; return x; }
                if (p == x) return x;
                var root = Find(p);
                parent[x] = root;
                return root;
            }

            void Union(int a, int b)
            {
                var ra = Find(a);
                var rb = Find(b);
                if (ra != rb) parent[rb] = ra;
            }

            void Fire(string reason, string value, List<int> ids)
            {
                if (ids.Count < 2) return;
                Find(ids[0]);
                foreach (var other in ids.Skip(1)) Union(ids[0], other);
                foreach (var id in ids)
                {
                    if (!matches.TryGetValue(id, out var list)) matches[id] = list = new List<(string, string)>();
                    list.Add((reason, value));
                }
            }

            foreach (var (value, ids) in Bucket(rows, r => NationalKey(r.NationalId))) Fire("nationalId", value, ids);
            foreach (var (value, ids) in Bucket(rows, r => PhoneKey(r.Phone))) Fire("phone", value, ids);
            foreach (var (value, ids) in Bucket(rows, r => UsernameFamilyKey(r.Username))) Fire("usernameFamily", value, ids);
            foreach (var (value, ids) in Bucket(rows, r => NameAreaKey(r.FullName, r.Area))) Fire("nameArea", value, ids);

            var components = new Dictionary<int, List<int>>();
            foreach (var id in parent.Keys.ToList())
            {
                var root = Find(id);
                if (!components.TryGetValue(root, out var list)) components[root] = list = new List<int>();
                list.Add(id);
            }

            var groups = new List<(List<int> Ids, List<(string Reason, string Value)> Hits)>();
            foreach (var component in components.Values.Where(c => c.Count > 1))
            {
                var hits = new List<(string, string)>();
                foreach (var id in component)
                    if (matches.TryGetValue(id, out var list)) hits.AddRange(list);
                if (hits.Count > 0) groups.Add((component.OrderBy(i => i).ToList(), hits));
            }

            // الأقوى أولاً، ثم الأكبر حجماً: ثلاث بطاقات لشخصٍ واحد قبل بطاقتين باسمين متشابهين.
            var ordered = groups
                .OrderBy(g => g.Hits.Min(h => ReasonPriority[h.Reason]))
                .ThenByDescending(g => g.Ids.Count)
                .ToList();

            report.GroupCount = ordered.Count;
            report.Truncated = ordered.Count > maxGroups;

            var candidateIds = ordered.Take(maxGroups).SelectMany(g => g.Ids).Distinct().ToList();
            var briefs = await BuildBriefsAsync(candidateIds, rows);

            foreach (var (ids, hits) in ordered.Take(maxGroups))
            {
                var members = ids.Select(id => briefs.TryGetValue(id, out var b) ? b : null)
                    .Where(b => b != null)
                    .ToList();
                if (members.Count < 2) continue;
                report.ClientsInGroups += members.Count;

                var strongest = ReasonOrder.First(r => hits.Any(h => h.Reason == r));
                var distinct = hits.Select(h => h.Reason).Distinct()
                    .OrderBy(r => ReasonPriority[r]).ToList();

                var group = new DuplicateGroup
                {
                    MatchValue = hits.First(h => h.Reason == strongest).Value,
                    PrimaryReason = strongest,
                    PrimaryReasonLabel = ReasonLabels[strongest],
                    Confidence = distinct.Count > 1 || ReasonPriority[strongest] <= 3 ? "high" : "medium",
                    SuggestedWinnerId = PickWinner(members),
                };
                foreach (var reason in distinct)
                {
                    group.Reasons.Add(reason);
                    group.ReasonLabels.Add(ReasonLabels[reason]);
                }
                group.Clients.AddRange(members);
                report.Groups.Add(group);
            }

            return report;
        }

        /// <summary>البقيّة = الأثقل سجلاً، والتعادل للأقدم: الأقدم هو المُدخَل أولاً غالباً.</summary>
        private static int PickWinner(List<ClientBrief> members) =>
            members.OrderByDescending(m => m.RecordWeight)
                   .ThenBy(m => m.CreatedAt)
                   .Select(m => m.Id)
                   .FirstOrDefault();

        private static Dictionary<string, List<int>> Bucket(List<ClientRow> rows, Func<ClientRow, string> keyOf)
        {
            var map = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var key = keyOf(row);
                if (string.IsNullOrEmpty(key)) continue;
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<int>();
                list.Add(row.Id);
            }
            return map;
        }

        private async Task<Dictionary<int, ClientBrief>> BuildBriefsAsync(List<int> ids, List<ClientRow> rows)
        {
            var wanted = new HashSet<int>(ids);
            var result = rows.Where(r => wanted.Contains(r.Id)).ToDictionary(r => r.Id, r => new ClientBrief
            {
                Id = r.Id,
                Username = r.Username,
                FullName = r.FullName,
                Phone = r.Phone,
                NationalId = r.NationalId,
                City = r.City,
                Area = r.Area,
                Status = r.Status,
                VerificationStatus = r.VerificationStatus,
                BranchName = r.BranchName,
                CreatedAt = r.CreatedAt,
            });
            if (ids.Count == 0) return result;

            var subStats = await _context.Subscriptions.AsNoTracking()
                .Where(s => ids.Contains(s.ClientId))
                .GroupBy(s => s.ClientId)
                .Select(g => new { g.Key, Count = g.Count(), Active = g.Count(s => s.IsActive) })
                .ToListAsync();
            foreach (var s in subStats)
                if (result.TryGetValue(s.Key, out var b))
                {
                    b.Subscriptions = s.Count;
                    b.ActiveSubscriptions = s.Active;
                }

            var invStats = await _context.Invoices.AsNoTracking()
                .Where(i => ids.Contains(i.ClientId))
                .GroupBy(i => i.ClientId)
                .Select(g => new { g.Key, Count = g.Count(), Unpaid = g.Sum(i => i.IsPaid ? 0m : i.Total) })
                .ToListAsync();
            foreach (var s in invStats)
                if (result.TryGetValue(s.Key, out var b))
                {
                    b.Invoices = s.Count;
                    b.UnpaidTotal = s.Unpaid;
                }

            var payStats = await _context.Payments.AsNoTracking()
                .Where(p => ids.Contains(p.ClientId))
                .GroupBy(p => p.ClientId)
                .Select(g => new { g.Key, Count = g.Count(), Total = g.Sum(p => p.Amount) })
                .ToListAsync();
            foreach (var s in payStats)
                if (result.TryGetValue(s.Key, out var b))
                {
                    b.Payments = s.Count;
                    b.PaidTotal = s.Total;
                }

            var tickStats = await _context.Tickets.AsNoTracking()
                .Where(t => ids.Contains(t.ClientId))
                .GroupBy(t => t.ClientId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync();
            foreach (var s in tickStats)
                if (result.TryGetValue(s.Key, out var b)) b.Tickets = s.Count;

            return result;
        }

        // ==================== تطبيع المفاتيح ====================

        private static readonly Regex NonDigits = new Regex(@"\D+", RegexOptions.Compiled);
        private static readonly Regex Spaces = new Regex(@"\s+", RegexOptions.Compiled);

        private static string NationalKey(string raw)
        {
            var digits = NonDigits.Replace(raw ?? "", "");
            // أحد عشر خانة في السجل السوري؛ ما دونها رقمٌ ناقص دخل الحقل الحرّ،
            // و«11» مكرّر لعشرة أناس ليس تكراراً.
            return digits.Length >= 8 ? digits : null;
        }

        private static string PhoneKey(string raw)
        {
            var digits = NonDigits.Replace(raw ?? "", "");
            if (digits.StartsWith("00")) digits = digits.Substring(2);
            if (digits.StartsWith("963")) digits = digits.Substring(3);
            digits = digits.TrimStart('0');
            return digits.Length >= 7 ? digits : null;
        }

        private static string NameAreaKey(string name, string area)
        {
            var n = Spaces.Replace(name ?? "", " ").Trim();
            var a = Spaces.Replace(area ?? "", " ").Trim();
            if (n.Length < 4 || string.IsNullOrEmpty(a)) return null;
            return n + "|" + a;
        }

        /// <summary>
        /// الجذر قبل اللاحقة التسلسلية: 03310011711-2@sham.net → 03310011711.
        /// ما ولّده UserService من رقمٍ وطني واحد هو مشتركٌ واحد تكرّر بالسجل لا بالاشتراك.
        /// </summary>
        private static string UsernameFamilyKey(string raw)
        {
            var u = (raw ?? "").Trim();
            if (u.Length < 6) return null;
            var at = u.IndexOf('@');
            var core = at > 0 ? u.Substring(0, at) : u;
            var dash = core.LastIndexOf('-');
            if (dash <= 0) return null;
            var tail = core.Substring(dash + 1);
            if (tail.Length == 0 || tail.Length > 3 || !tail.All(char.IsDigit)) return null;
            var family = core.Substring(0, dash);
            return family.Length >= 4 ? family : null;
        }

        // ==================== الدمج ====================

        public async Task<ClientBrief> BriefAsync(int clientId)
        {
            var row = await _context.Clients.AsNoTracking()
                .Where(c => c.Id == clientId)
                .Select(c => new ClientRow
                {
                    Id = c.Id,
                    Username = c.Username,
                    FullName = c.FullName,
                    Phone = c.Phone,
                    NationalId = c.NationalId,
                    City = c.City,
                    Area = c.Area,
                    Status = c.Status,
                    VerificationStatus = c.VerificationStatus,
                    BranchName = c.Branch != null ? c.Branch.Name : null,
                    CreatedAt = c.CreatedAt,
                })
                .FirstOrDefaultAsync();
            if (row == null) return null;
            var map = await BuildBriefsAsync(new List<int> { row.Id }, new List<ClientRow> { row });
            return map.TryGetValue(row.Id, out var brief) ? brief : null;
        }

        /// <summary>الخطة التي تُعرض ثم تُنفَّذ — قراءةٌ بحتة لا تكتب شيئاً.</summary>
        public async Task<MergePlan> BuildPlanAsync(int loserId, int winnerId)
        {
            if (loserId <= 0 || winnerId <= 0)
                throw new ClientDirectoryException("معرّف العميل غير صالح");
            if (loserId == winnerId)
                throw new ClientDirectoryException("لا يُدمج العميل في نفسه");

            // الحارس هنا يكفي المعاينة والتطبيق معاً (ApplyAsync يبدأ من هذه الخطة):
            // الدمج ينقل صفوفًا في اثني عشر جدولاً، فنصفُ إذنٍ يساوي نصف تاريخٍ منقول.
            var scope = await _branches.CurrentAsync();
            await _branches.EnsureClientVisible(scope, loserId, "الدمج");
            await _branches.EnsureClientVisible(scope, winnerId, "الدمج");

            var loser = await _context.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == loserId);
            if (loser == null) throw new ClientDirectoryException("العميل المراد دمجه غير موجود");
            var winner = await _context.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == winnerId);
            if (winner == null) throw new ClientDirectoryException("العميل الباقي غير موجود");

            if (loser.MergedIntoId.HasValue)
                throw new ClientDirectoryException(
                    $"هذا العميل دُمج سابقاً في العميل {loser.MergedIntoId}، وسجله شاهدٌ لا حسابٌ حيّ");
            if (winner.MergedIntoId.HasValue)
                throw new ClientDirectoryException(
                    $"العميل الباقي نفسه مدموج في {winner.MergedIntoId} — اختر عميلاً حيّاً ليبقى");

            var plan = new MergePlan
            {
                LoserId = loserId,
                WinnerId = winnerId,
                Loser = await BriefAsync(loserId),
                Winner = await BriefAsync(winnerId),
            };

            foreach (var (table, label) in ClientTables)
            {
                var count = await CountForTableAsync(table, loserId);
                plan.Moves.Add(new MergeMove { TableName = table, Label = label, Count = count });
            }

            var (known, exists) = await _radius.HasAccountAsync(loser.Username);
            plan.RadiusKnown = known;
            plan.LoserHasRadiusAccount = known && exists;

            if (!known)
            {
                plan.Blockers.Add("لم نستطع قراءة RADIUS للتأكد من حسابٍ بهذا الاسم: الدمج محجوب "
                    + "حتى يُصلَح الاتصال أو يُصرَّح بالتخطي مع سبب.");
            }
            else if (exists)
            {
                plan.Blockers.Add($"له حساب RADIUS حيّ باسم {loser.Username}: الدمج ينقل السجلات "
                    + "ولا ينقل الإنترنت — إن بقي الاسم على الراوتر فسيظل المشترك يدخل بحسابٍ "
                    + "لا اشتراك له. لا يُلغى هذا الحاجز إلا بقرارٍ صريح.");
            }

            if (plan.Loser != null && plan.Winner != null
                && plan.Loser.ActiveSubscriptions > 0 && plan.Winner.ActiveSubscriptions > 0)
            {
                plan.Blockers.Add("اشتراكٌ نشط على الاثنين: الفوترة تُجدّد الأبعد نهايةً، "
                    + "فيبقى الآخر نامساً نشطاً بلا فاتورة.");
            }

            plan.Notes.Add("أرقام الفواتير لا تتغيّر: بعضها يحمل معرّف العميل القديم داخل الرقم، "
                + "وتعديله يكسر الرجوع إلى السندات والقيود.");
            plan.Notes.Add("سطور البيع تحمل اسم العميل وهاتفه كما كُتبا يوم البيع؛ تبقى منقوشة "
                + "بالاسم القديم ولا تُعاد كتابتها.");
            plan.Notes.Add("سجل التدقيق لا يُمسّ: مَن وثّق ومَن باع يبقى باسمه الأصلي.");
            plan.Notes.Add("حساب RADIUS لا يُمحى ولا يُعدَّل: كل ما على الراوترات خارج هذا الدمج.");

            return plan;
        }

        private async Task<int> CountForTableAsync(string table, int clientId) => table switch
        {
            "Subscriptions" => await _context.Subscriptions.AsNoTracking().CountAsync(s => s.ClientId == clientId),
            "Invoices" => await _context.Invoices.AsNoTracking().CountAsync(i => i.ClientId == clientId),
            "Payments" => await _context.Payments.AsNoTracking().CountAsync(p => p.ClientId == clientId),
            "Tickets" => await _context.Tickets.AsNoTracking().CountAsync(t => t.ClientId == clientId),
            "Devices" => await _context.Devices.AsNoTracking().CountAsync(d => d.ClientId == clientId),
            "ClientOrders" => await _context.ClientOrders.AsNoTracking().CountAsync(o => o.ClientId == clientId),
            "InstallationRequests" => await _context.InstallationRequests.AsNoTracking().CountAsync(r => r.ClientId == clientId),
            "Quotations" => await _context.Quotations.AsNoTracking().CountAsync(q => q.ClientId == clientId),
            "SalesInvoices" => await _context.SalesInvoices.AsNoTracking().CountAsync(i => i.ClientId == clientId),
            "Sales" => await _context.Sales.AsNoTracking().CountAsync(s => s.ClientId == clientId),
            "SubscriberCpes" => await _context.SubscriberCpes.AsNoTracking().CountAsync(c => c.ClientId == clientId),
            "StaticIpAssignments" => await _context.StaticIpAssignments.AsNoTracking().CountAsync(a => a.ClientId == clientId),
            _ => 0,
        };

        /// <summary>
        /// تطبيق الدمج. المعاملة واحدة: نقلُ نصف السجلات وترك نصفه يترك نصف مشترك لا عميلاً.
        /// </summary>
        public async Task<(ClientMerge Merge, MergePlan Plan)> ApplyAsync(
            int loserId, int winnerId, bool force, string reason, string staffName)
        {
            var plan = await BuildPlanAsync(loserId, winnerId);

            if (plan.RequiresForce && !force)
                throw new ClientDirectoryException(
                    string.Join(" ", plan.Blockers) + " — إن كان القرار متعمّداً فنفّذه مع تصريحٍ وسبب.");

            if (plan.RequiresForce && string.IsNullOrWhiteSpace(reason))
                throw new ClientDirectoryException("الدمج المتجاوز للحواجز يحتاج سبباً يُكتب في السجل");

            var loser = await _context.Clients.FirstAsync(c => c.Id == loserId);
            var winner = await _context.Clients.FirstAsync(c => c.Id == winnerId);

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var merge = new ClientMerge
                {
                    WinnerClientId = winnerId,
                    LoserClientId = loserId,
                    WinnerUsername = winner.Username,
                    LoserUsername = loser.Username,
                    LoserStatus = loser.Status,
                    RowsMoved = plan.TotalRows,
                    Forced = plan.RequiresForce,
                    ForceReason = plan.RequiresForce ? Truncate(reason?.Trim(), 300) : null,
                    PerformedBy = staffName,
                    Status = "Applied",
                    CreatedAt = DateTime.Now,
                };
                _context.ClientMerges.Add(merge);
                await _context.SaveChangesAsync();

                var items = new List<ClientMergeItem>();
                var moved = 0;

                // صفوف المغادر تُحمَّل وتُعاد نقطتها داخل نفس المعاملة: ExecuteUpdate أقلّ
                // رحلةً لكنه لا يترك قائمة بالصفوف التي لُمست، والتراجع يحتاجها بالأسماء.
                var subs = await _context.Subscriptions.Where(s => s.ClientId == loserId).ToListAsync();
                moved += Collect(subs, "Subscriptions", merge.Id, items, s => s.Id, s => s.ClientId = winnerId);

                var invs = await _context.Invoices.Where(i => i.ClientId == loserId).ToListAsync();
                moved += Collect(invs, "Invoices", merge.Id, items, i => i.Id, i => i.ClientId = winnerId);

                var pays = await _context.Payments.Where(p => p.ClientId == loserId).ToListAsync();
                moved += Collect(pays, "Payments", merge.Id, items, p => p.Id, p => p.ClientId = winnerId);

                var ticks = await _context.Tickets.Where(t => t.ClientId == loserId).ToListAsync();
                moved += Collect(ticks, "Tickets", merge.Id, items, t => t.Id, t => t.ClientId = winnerId);

                var devs = await _context.Devices.Where(d => d.ClientId == loserId).ToListAsync();
                moved += Collect(devs, "Devices", merge.Id, items, d => d.Id, d => d.ClientId = winnerId);

                var orders = await _context.ClientOrders.Where(o => o.ClientId == loserId).ToListAsync();
                moved += Collect(orders, "ClientOrders", merge.Id, items, o => o.Id, o => o.ClientId = winnerId);

                var installs = await _context.InstallationRequests.Where(r => r.ClientId == loserId).ToListAsync();
                moved += Collect(installs, "InstallationRequests", merge.Id, items, r => r.Id, r => r.ClientId = winnerId);

                var quotes = await _context.Quotations.Where(q => q.ClientId == loserId).ToListAsync();
                moved += Collect(quotes, "Quotations", merge.Id, items, q => q.Id, q => q.ClientId = winnerId);

                var sinvs = await _context.SalesInvoices.Where(i => i.ClientId == loserId).ToListAsync();
                moved += Collect(sinvs, "SalesInvoices", merge.Id, items, i => i.Id, i => i.ClientId = winnerId);

                var sales = await _context.Sales.Where(s => s.ClientId == loserId).ToListAsync();
                moved += Collect(sales, "Sales", merge.Id, items, s => s.Id, s => s.ClientId = winnerId);

                var cpes = await _context.SubscriberCpes.Where(c => c.ClientId == loserId).ToListAsync();
                moved += Collect(cpes, "SubscriberCpes", merge.Id, items, c => c.Id, c => c.ClientId = winnerId);

                var ips = await _context.StaticIpAssignments.Where(a => a.ClientId == loserId).ToListAsync();
                moved += Collect(ips, "StaticIpAssignments", merge.Id, items, a => a.Id, a => a.ClientId = winnerId);

                if (items.Count != moved)
                    throw new ClientDirectoryException("لم تُطابق قائمةُ التراجع ما سيُنقل — أُبطل الدمج");

                if (items.Count > 0)
                {
                    _context.ClientMergeItems.AddRange(items);
                    await _context.SaveChangesAsync();
                }

                // الشاهد يبقى: صفّ المغادر لا يُمحى لأنه اسمٌ بتاريخ وفواتير،
                // ويخرج من القوائم بحالة Merged لا بالحذف.
                loser.Status = "Merged";
                loser.MergedIntoId = winnerId;
                merge.RowsMoved = moved;
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();
                return (merge, plan);
            }
            catch
            {
                await transaction.RollbackAsync();
                // القاعدة رجعت لكن متتبّر التغييرات ما زال يحمل كل صفوف المغادر معدّلة:
                // أي حفظٍ بعد الرجوع في نفس الطلب — وسجلُ التدقيق أحدها — كان يعيد
                // تطبيق الدمج كاملاً بلا معاملة.
                _context.ChangeTracker.Clear();
                throw;
            }
        }

        private static int Collect<T>(
            List<T> rows, string table, int mergeId, List<ClientMergeItem> items,
            Func<T, int> idOf, Action<T> repoint)
            where T : class
        {
            foreach (var row in rows)
            {
                repoint(row);
                items.Add(new ClientMergeItem { MergeId = mergeId, TableName = table, RowId = idOf(row) });
            }
            return rows.Count;
        }

        /// <summary>
        /// التراجع: يمسّ الصفوف المذكورة في السجل فقط. صفٌّ نقله دمجٌ لاحق إلى عميل ثالث
        /// ليس ملك هذه العملية، والتراجع الجزئي يترك تاريخ العميل في مكانين.
        /// </summary>
        public async Task<(ClientMerge Merge, int Restored, int Missing)> UndoAsync(int mergeId, string staffName)
        {
            var merge = await _context.ClientMerges.FirstOrDefaultAsync(m => m.Id == mergeId);
            if (merge == null) throw new ClientDirectoryException("سجل الدمج غير موجود");

            // التراجع يعيد صفوفًا إلى صاحبها: لا يُفتح سجلٌّ لمركزٍ آخر بمعرّفٍ عشوائي.
            var undoScope = await _branches.CurrentAsync();
            await _branches.EnsureClientVisible(undoScope, merge.LoserClientId, "التراجع");
            await _branches.EnsureClientVisible(undoScope, merge.WinnerClientId, "التراجع");

            if (merge.Status == "Undone")
                throw new ClientDirectoryException("هذا الدمج متراجَعٌ عنه سابقاً");

            var loser = await _context.Clients.FirstOrDefaultAsync(c => c.Id == merge.LoserClientId);
            if (loser == null)
                throw new ClientDirectoryException("اختفى صفّ العميل المغادر — لا شيء يُعاد إليه");
            if (loser.MergedIntoId != merge.WinnerClientId)
                throw new ClientDirectoryException("لم يعد هذا الشاهد يشير إلى الباقي؛ التراجع يحتاج قراراً يدوياً");

            var items = await _context.ClientMergeItems.AsNoTracking()
                .Where(i => i.MergeId == mergeId).ToListAsync();

            var restored = 0;
            var missing = 0;
            var diverted = new List<string>();

            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                foreach (var chunk in items.GroupBy(i => i.TableName))
                {
                    var ids = chunk.Select(i => i.RowId).ToList();
                    var (owned, foreign, gone) = await RepointBackAsync(chunk.Key, ids, merge.WinnerClientId, merge.LoserClientId);
                    restored += owned;
                    missing += gone;
                    if (foreign > 0) diverted.Add($"{foreign} من {LabelOf(chunk.Key)}");
                }

                if (diverted.Count > 0)
                    throw new ClientDirectoryException(
                        "لا يمكن التراجع: نُقل بعض الصفوف بعد ذلك إلى عميل آخر (" +
                        string.Join("، ", diverted) + "). أعد الصفوف إلى موضعها أولاً ثم تراجع.");

                loser.Status = string.IsNullOrWhiteSpace(merge.LoserStatus) ? "Suspended" : merge.LoserStatus;
                loser.MergedIntoId = null;
                merge.Status = "Undone";
                merge.UndoneAt = DateTime.Now;
                merge.UndoneBy = staffName;
                // الصفوف المذكورة في السجل تُمحى لا تبقى: الأرقام تتجدد، وسجلٌ متراجَعٌ عنه
                // بصفوفٍ قديمة يفتح طريقاً لدمجٍ يظنّ أنها ما زالت ملكه.
                await _context.ClientMergeItems.Where(i => i.MergeId == mergeId).ExecuteDeleteAsync();
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();
                return (merge, restored, missing);
            }
            catch
            {
                await transaction.RollbackAsync();
                _context.ChangeTracker.Clear();
                throw;
            }
        }

        /// <summary>(ما عاد للمغادر، ما صار لعميل ثالث، ما حُذف منذ الدمج)</summary>
        private async Task<(int owned, int foreign, int gone)> RepointBackAsync(
            string table, List<int> ids, int winnerId, int loserId)
        {
            if (ids.Count == 0) return (0, 0, 0);

            switch (table)
            {
                case "Subscriptions":
                {
                    var rows = await _context.Subscriptions.Where(s => ids.Contains(s.Id)).ToListAsync();
                    return Back(rows, ids, s => s.ClientId, s => s.ClientId = loserId, winnerId, loserId);
                }
                case "Invoices":
                {
                    var rows = await _context.Invoices.Where(i => ids.Contains(i.Id)).ToListAsync();
                    return Back(rows, ids, i => i.ClientId, i => i.ClientId = loserId, winnerId, loserId);
                }
                case "Payments":
                {
                    var rows = await _context.Payments.Where(p => ids.Contains(p.Id)).ToListAsync();
                    return Back(rows, ids, p => p.ClientId, p => p.ClientId = loserId, winnerId, loserId);
                }
                case "Tickets":
                {
                    var rows = await _context.Tickets.Where(t => ids.Contains(t.Id)).ToListAsync();
                    return Back(rows, ids, t => t.ClientId, t => t.ClientId = loserId, winnerId, loserId);
                }
                case "Devices":
                {
                    var rows = await _context.Devices.Where(d => ids.Contains(d.Id)).ToListAsync();
                    return Back(rows, ids, d => d.ClientId, d => d.ClientId = loserId, winnerId, loserId);
                }
                case "ClientOrders":
                {
                    var rows = await _context.ClientOrders.Where(o => ids.Contains(o.Id)).ToListAsync();
                    return Back(rows, ids, o => o.ClientId, o => o.ClientId = loserId, winnerId, loserId);
                }
                case "InstallationRequests":
                {
                    var rows = await _context.InstallationRequests.Where(r => ids.Contains(r.Id)).ToListAsync();
                    return Back(rows, ids, r => r.ClientId, r => r.ClientId = loserId, winnerId, loserId);
                }
                case "Quotations":
                {
                    var rows = await _context.Quotations.Where(q => ids.Contains(q.Id)).ToListAsync();
                    return Back(rows, ids, q => q.ClientId ?? 0, q => q.ClientId = loserId, winnerId, loserId);
                }
                case "SalesInvoices":
                {
                    var rows = await _context.SalesInvoices.Where(i => ids.Contains(i.Id)).ToListAsync();
                    return Back(rows, ids, i => i.ClientId ?? 0, i => i.ClientId = loserId, winnerId, loserId);
                }
                case "Sales":
                {
                    var rows = await _context.Sales.Where(s => ids.Contains(s.Id)).ToListAsync();
                    return Back(rows, ids, s => s.ClientId ?? 0, s => s.ClientId = loserId, winnerId, loserId);
                }
                case "SubscriberCpes":
                {
                    var rows = await _context.SubscriberCpes.Where(c => ids.Contains(c.Id)).ToListAsync();
                    return Back(rows, ids, c => c.ClientId, c => c.ClientId = loserId, winnerId, loserId);
                }
                case "StaticIpAssignments":
                {
                    var rows = await _context.StaticIpAssignments.Where(a => ids.Contains(a.Id)).ToListAsync();
                    return Back(rows, ids, a => a.ClientId ?? 0, a => a.ClientId = loserId, winnerId, loserId);
                }
                default:
                    // جدولٌ في السجل لا يعرفه الكود: تجاهله يُكمل التراجع ناقصاً بصمت
                    throw new ClientDirectoryException($"جدولٌ غير معروف في سجل الدمج: {table}");
            }
        }

        private static (int owned, int foreign, int gone) Back<T>(
            List<T> rows, List<int> ids, Func<T, int> clientOf, Action<T> setBack, int winnerId, int loserId)
            where T : class
        {
            var owned = 0;
            var foreign = 0;
            foreach (var row in rows)
            {
                var owner = clientOf(row);
                // صفٌّ رُدّ سابقاً (تراجعٌ جزئي أو تصحيحٌ يدوي) مُعادٌ بالفعل، لا منحرف
                if (owner == loserId)
                {
                    owned++;
                    continue;
                }
                if (owner != winnerId)
                {
                    foreign++;
                    continue;
                }
                setBack(row);
                owned++;
            }
            return (owned, foreign, ids.Count - rows.Count);
        }

        public async Task<List<object>> RecentMergesAsync(int take = 50)
        {
            if (take <= 0) take = 50;
            if (take > 200) take = 200;

            // التضييق قبل Take: قائمةٌ مقصوصةٌ ثم مُرشَّحة تُظهر أقل مما طُلب وتوحي
            // بأن السجل غير موجود، بينما الحقيقة أنه ليس في مراكز صاحبه.
            var mergeScope = await _branches.CurrentAsync();
            var mergeQuery = _context.ClientMerges.AsNoTracking();
            if (!mergeScope.Unrestricted)
            {
                // الدمج يخصّ هذه الشاشة إن كان أحدُ الطرفين من عملائها: الباقي هو
                // تاريخ عميلِه هو، ولو جرى على يد المالك.
                var mine = _branches.ScopedClientIds(mergeScope);
                mergeQuery = mergeQuery.Where(m =>
                    mine.Any(id => id == m.WinnerClientId) || mine.Any(id => id == m.LoserClientId));
            }

            var merges = await mergeQuery
                .OrderByDescending(m => m.CreatedAt)
                .Take(take)
                .ToListAsync();
            if (merges.Count == 0) return new List<object>();

            var ids = merges.SelectMany(m => new[] { m.WinnerClientId, m.LoserClientId }).Distinct().ToList();
            var names = await _context.Clients.AsNoTracking()
                .Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, c.Username, c.FullName })
                .ToListAsync();
            var nameMap = names.ToDictionary(n => n.Id, n => n.FullName ?? n.Username);

            return merges.Select(m => (object)new
            {
                m.Id,
                m.WinnerClientId,
                m.LoserClientId,
                winnerName = nameMap.TryGetValue(m.WinnerClientId, out var wn) ? wn : m.WinnerUsername,
                loserName = nameMap.TryGetValue(m.LoserClientId, out var ln) ? ln : m.LoserUsername,
                m.RowsMoved,
                m.Forced,
                m.ForceReason,
                m.PerformedBy,
                m.Status,
                m.CreatedAt,
                m.UndoneAt,
                m.UndoneBy,
            }).ToList();
        }

        private static string LabelOf(string table) =>
            ClientTables.FirstOrDefault(t => t.Table == table).Label ?? table;

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max);
        }
    }
}
