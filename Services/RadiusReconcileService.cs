using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>سطرٌ في تقريرِ المُصالحةِ: بطاقةٌ وحكمُها وما يترتّبُ عليها.</summary>
    public class RadiusDriftRow
    {
        public int ClientId { get; set; }
        public string Username { get; set; }
        public string FullName { get; set; }
        public string Verdict { get; set; }
        public string Repair { get; set; }

        /// <summary>اليدُ المطلوبةُ بالعربيةِ؛ فارغٌ حيثُ لا يدَ للمُصالحةِ في هذا الصفِّ.</summary>
        public string RepairWhat { get; set; }
        public string Reason { get; set; }
        public DateTime? EndDate { get; set; }
        public string RadiusExpiration { get; set; }
        public bool Critical { get; set; }
    }

    /// <summary>
    /// نتيجةُ دورةٍ واحدةٍ: عدّاداتٌ ثمَّ صفوفٌ محدودةُ العددِ. الترتيبُ مقصودٌ، لأنَّ
    /// سؤالَ المالكِ «كم باباً مفتوحٌ على ميتٍ؟» جوابُهُ عددٌ لا دفترُ سطورٍ.
    /// </summary>
    public class RadiusReconcileReport
    {
        public bool Reachable { get; set; }
        public bool Apply { get; set; }
        public DateTime At { get; set; }
        public int Cards { get; set; }
        public int ShouldAllow { get; set; }
        public int RadiusAlive { get; set; }
        public Dictionary<string, int> Findings { get; set; } = new Dictionary<string, int>();
        public int Critical { get; set; }
        public int NeedsRepair { get; set; }
        public int Deferred { get; set; }
        public int SkippedByCeiling { get; set; }
        public int Repaired { get; set; }
        public int Failed { get; set; }
        public int OrphanTotal { get; set; }
        public int OrphanAlive { get; set; }
        public List<RadiusDriftRow> Rows { get; set; } = new List<RadiusDriftRow>();
        public List<object> Orphans { get; set; } = new List<object>();
        public int MaxRepairs { get; set; }
        public int QuietMinutes { get; set; }
        public int ToleranceMinutes { get; set; }
        public string Note { get; set; }
    }

    /// <summary>
    /// مُصالحةُ اللوحةِ مع RADIUS (#255 — البندُ 2.7).
    ///
    /// لماذا وُجِدَتْ؟ لأنَّ كاتبَ الشبكةِ الواحدِ يُحذِّرُ ولا يُعيدُ: ApplyActive وApplyExpired
    /// يرجعانِ قائمةَ تحذيراتٍ حين يفشلُ سطرٌ — تاريخٌ لم يصلْ، رفضٌ لم يُمحَ، بطاقةٌ لم تُنشَأْ —
    /// ولا أحدَ يمشي خلفَ تلكَ التحذيراتِ. على مدى شهرٍ تصيرُ فارقاً صامتاً بينَ ما بيعَ
    /// وما يُخدَمُ: مشتركٌ دفعَ وبابُهُ موصدٌ، أو خطٌّ ميّتٌ يأكُلُ سعةَ البرجِ.
    ///
    /// ما لا تفعَلُهُ هذه الخدمةُ مقصودٌ بقدرِ ما تفعَلُ:
    /// — لا تُنشئُ حساباً ولا كلمةَ مرورٍ، ولا تلمسُ radreply إطلاقاً: السرعةُ والحصةُ هناك
    ///   قرارُ شاشةٍ لا قرارُ اشتراكٍ، واللوحةُ تكتبُهُما عندَ التعديلِ ولا تُحدِّثُ عنهما الباقةَ.
    /// — لا تحذفُ هويةً بلا بطاقةٍ، ولا تفتحُ ولا تُغلِقُ على بطاقةٍ مُدمجةٍ أو مقطوعةٍ بحِصةٍ.
    /// — لا تدخلُ في سباقٍ: نافذةُ هدوءٍ حولَ كلِ تجديدٍ، وسقفُ إصلاحٍ في الدورةِ الواحدةِ.
    ///
    /// الكتابةُ كلُّها خلفَ بابَينِ: عاملٌ على Radius:Reconcile:Enabled (مطفأٌ) ويدٌ على
    /// Radius:Reconcile:AutoRepair (مطفأٌ)، ومن فتحَ الاثنينِ بقِيَ سقفُ الدورةِ حاكماً.
    /// </summary>
    public class RadiusReconcileService
    {
        /// <summary>ما يُقرَأُ من جدولِ الاشتراكاتِ لبطاقةٍ واحدةٍ — بلا كياناتٍ ولا حلقاتِ تنقّلٍ.</summary>
        private sealed class SubFacts
        {
            public int ClientId { get; set; }
            public bool IsActive { get; set; }
            public DateTime EndDate { get; set; }
            public DateTime? RenewedAt { get; set; }
            public DateTime? QuotaCutAt { get; set; }
        }

        private readonly AppDbContext _db;
        private readonly RadiusService _radius;
        private readonly ILogger<RadiusReconcileService> _logger;
        private readonly int _maxRepairs;
        private readonly int _quietMinutes;
        private readonly int _toleranceMinutes;
        private readonly int _intervalMinutes;

        public RadiusReconcileService(
            AppDbContext db,
            RadiusService radius,
            IConfiguration configuration,
            ILogger<RadiusReconcileService> logger)
        {
            _db = db;
            _radius = radius;
            _logger = logger;
            _maxRepairs = RadiusReconcilePolicy.ClampMaxRepairs(
                configuration.GetValue("Radius:Reconcile:MaxRepairs", RadiusReconcilePolicy.DefaultMaxRepairs));
            _quietMinutes = RadiusReconcilePolicy.ClampQuietMinutes(
                configuration.GetValue("Radius:Reconcile:QuietMinutes", RadiusReconcilePolicy.DefaultQuietMinutes));
            _toleranceMinutes = RadiusReconcilePolicy.ClampTolerance(
                configuration.GetValue("Radius:Reconcile:DateToleranceMinutes", RadiusReconcilePolicy.DefaultToleranceMinutes));
            _intervalMinutes = RadiusReconcilePolicy.ClampInterval(
                configuration.GetValue("Radius:Reconcile:IntervalMinutes", RadiusReconcilePolicy.DefaultIntervalMinutes));
        }

        /// <summary>دوريةُ العاملِ كما استقرّتْ بعدَ التصفيرِ، تُقرَأُ من البيئةِ لا من الذاكرةِ.</summary>
        public int IntervalMinutes => _intervalMinutes;

        /// <summary>الأبوابُ المقروءةُ تُعادُ للشاشةِ لتُعرَفَ لا لتُستنتَجَ من السجلِّ.</summary>
        public (int MaxRepairs, int QuietMinutes, int ToleranceMinutes) Knobs()
            => (_maxRepairs, _quietMinutes, _toleranceMinutes);

        public async Task<RadiusReconcileReport> ReconcileAsync(bool apply, int take, CancellationToken ct = default)
            => await RunAsync(_db, _radius, apply, take, _maxRepairs, _quietMinutes, _toleranceMinutes, DateTime.Now, ct, _logger);

        /// <summary>
        /// دورةٌ واحدةٌ كاملةٌ: قراءةُ الطرفينِ، ثمَّ الحكمُ لكلِ بطاقةٍ، ثمَّ الإصلاحُ
        /// بالأخطرِ أولاً وبسقفٍ واحدٍ. داخليةٌ ومجرّدةٌ من الحقنِ لأنَّ المُصالحةَ تُختبَرُ
        /// على قاعدةٍ اصطناعيةٍ بأربعةِ أسطرٍ، لا على شبكةٍ حيّةٍ.
        /// </summary>
        internal static async Task<RadiusReconcileReport> RunAsync(
            AppDbContext db,
            RadiusService radius,
            bool apply,
            int take,
            int maxRepairs,
            int quietMinutes,
            int toleranceMinutes,
            DateTime now,
            CancellationToken ct,
            ILogger logger = null)
        {
            if (take < 1 || take > 500) take = 50;
            maxRepairs = RadiusReconcilePolicy.ClampMaxRepairs(maxRepairs);
            toleranceMinutes = RadiusReconcilePolicy.ClampTolerance(toleranceMinutes);

            var report = new RadiusReconcileReport
            {
                At = now,
                Apply = apply,
                MaxRepairs = maxRepairs,
                QuietMinutes = quietMinutes,
                ToleranceMinutes = toleranceMinutes
            };

            var reachable = radius != null && await radius.IsReachableAsync();
            report.Reachable = reachable;
            if (!reachable)
            {
                // الجهلُ لا يُبلَّغُ بصفرٍ: «لا انحرافَ» و«لم نُجِبْ» جملتانِ مختلفتانِ،
                // والثانيةُ هي ما يقعُ حين تُوصَدُ قاعدةُ RADIUS أو يتعثّرَ اتصالُها.
                report.Note = "قاعدةُ RADIUS غيرُ مقروءةٍ الآن — الجردُ مجهولٌ لا صفرٌ، ولا كتابةَ في المجهولِ";
                return report;
            }

            var cards = await db.Clients.AsNoTracking()
                .Where(c => c.Username != null && c.Username != "")
                .OrderBy(c => c.Id)
                .Select(c => new CardFacts
                {
                    Id = c.Id,
                    Username = c.Username,
                    FullName = c.FullName,
                    Status = c.Status,
                    HasFreeSubscription = c.HasFreeSubscription,
                    MergedIntoId = c.MergedIntoId
                })
                .ToListAsync(ct);

            var subs = (await db.Subscriptions.AsNoTracking()
                .Select(s => new SubFacts
                {
                    ClientId = s.ClientId,
                    IsActive = s.IsActive,
                    EndDate = s.EndDate,
                    RenewedAt = s.RenewedAt,
                    QuotaCutAt = s.QuotaCutAt
                })
                .ToListAsync(ct)).GroupBy(s => s.ClientId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var states = await radius.GetIdentityStatesAsync();
            // الصيغُ الحيّةُ للهويةِ الواحدةِ تُجمَعُ بمفتاحِ الاسمِ بلا realm: بطاقةٌ «user»
            // وسطرٌ «user@sham.net» شخصٌ واحدٌ، والبابُ مفتوحٌ إن فتحَتْهُ إحداهما.
            var spellings = new Dictionary<string, List<RadiusService.IdentityState>>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in states)
            {
                if (st == null || string.IsNullOrWhiteSpace(st.Username)) continue;
                var key = RadiusService.IdentityKey(st.Username);
                if (key.Length == 0) continue;
                if (!spellings.TryGetValue(key, out var list)) spellings[key] = list = new List<RadiusService.IdentityState>();
                list.Add(st);
            }

            var cardKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var findings = new Dictionary<string, int>(StringComparer.Ordinal);
            var repairs = new List<PendingRepair>();

            foreach (var c in cards)
            {
                var key = RadiusService.IdentityKey(c.Username);
                if (key.Length > 0) cardKeys.Add(key);

                subs.TryGetValue(c.Id, out var mine);
                mine = mine ?? new List<SubFacts>();
                var live = mine.Where(s => s.IsActive && s.EndDate > now).OrderByDescending(s => s.EndDate).ToList();
                var chosen = live.FirstOrDefault()
                             ?? mine.OrderByDescending(s => s.EndDate).FirstOrDefault();

                var f = new RadiusCardFacts
                {
                    IsMerged = c.MergedIntoId.HasValue,
                    IsSuspended = string.Equals(c.Status, "Suspended", StringComparison.OrdinalIgnoreCase),
                    HasFreeFlag = c.HasFreeSubscription,
                    HasLiveSubscription = live.Count > 0,
                    LiveEndDate = chosen?.EndDate,
                    RenewedAt = chosen?.RenewedAt,
                    QuotaCutAt = chosen?.QuotaCutAt
                };

                if (f.HasLiveSubscription) report.ShouldAllow++;

                spellings.TryGetValue(key, out var rows);
                rows = rows ?? new List<RadiusService.IdentityState>();
                f.RadiusHasRows = rows.Count > 0;
                f.RadiusHasCredentials = rows.Any(r => r.HasCredentials);
                f.RadiusRejected = rows.Count > 0 && rows.All(r => r.IsRejected);
                var gate = rows.FirstOrDefault(r => r.HasCredentials && !r.IsRejected) ?? rows.FirstOrDefault();
                f.RadiusExpirationRaw = gate?.Expiration;

                if (f.RadiusHasRows && f.RadiusHasCredentials && !f.RadiusRejected) report.RadiusAlive++;

                var verdict = RadiusReconcilePolicy.Classify(f, toleranceMinutes);
                AddFinding(findings, verdict);
                if (RadiusReconcilePolicy.IsCritical(verdict)) report.Critical++;

                var repair = RadiusReconcilePolicy.RepairFor(verdict);
                var row = new RadiusDriftRow
                {
                    ClientId = c.Id,
                    Username = c.Username,
                    FullName = c.FullName,
                    Verdict = verdict,
                    Repair = repair,
                    Reason = RadiusReconcilePolicy.Sentence(verdict),
                    RepairWhat = repair == RadiusReconcilePolicy.RepairNone
                        ? null
                        : RadiusReconcilePolicy.RepairSentence(repair),
                    EndDate = verdict == RadiusReconcilePolicy.Blocked ? null : f.LiveEndDate,
                    RadiusExpiration = f.RadiusExpirationRaw,
                    Critical = RadiusReconcilePolicy.IsCritical(verdict)
                };

                if (repair != RadiusReconcilePolicy.RepairNone)
                {
                    report.NeedsRepair++;
                    // نافذةُ الهدوءِ تُرجِئُ ولا تُسقِطُ: الحكمُ يبقى مذكوراً، واليدُ تتأخّرُ
                    // دورةً حتى لا تكتبَ المُصالحةُ فوقَ كتابةٍ لكاتبِ الشبكةِ لم تفرُغْ بعدُ.
                    if (RadiusReconcilePolicy.IsWithinQuiet(f.RenewedAt, now, quietMinutes))
                    {
                        report.Deferred++;
                        row.Repair = RadiusReconcilePolicy.RepairNone;
                        row.RepairWhat = null;
                        row.Reason = row.Reason + " — أُجِّلَ الإصلاحُ لأنَّ التجديدَ أحدثُ من نافذةِ الهدوءِ";
                    }
                    else
                    {
                        repairs.Add(new PendingRepair
                        {
                            IdentityKey = key,
                            Name = c.Username,
                            Repair = repair,
                            Row = row,
                            EndDate = f.LiveEndDate
                        });
                    }
                }

                if (verdict != RadiusReconcilePolicy.Ok && report.Rows.Count < take)
                    report.Rows.Add(row);
            }

            // اليتيمةُ: سطرٌ في RADIUS لا بطاقةَ له. تُعدُّ وتُسَمّى، والحذفُ قرارُ مالكٍ.
            var orphanKeys = spellings.Keys
                .Where(k => !cardKeys.Contains(k))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ToList();
            report.OrphanTotal = orphanKeys.Count;
            foreach (var k in orphanKeys)
            {
                var rows = spellings[k];
                var open = rows.Any(r => r.HasCredentials && !r.IsRejected);
                if (open) report.OrphanAlive++;
                AddFinding(findings, RadiusReconcilePolicy.Orphan);
                if (report.Orphans.Count < take)
                    report.Orphans.Add(new
                    {
                        identity = k,
                        spellings = rows.Select(r => r.Username).ToList(),
                        open,
                        verdict = RadiusReconcilePolicy.Orphan,
                        reason = RadiusReconcilePolicy.Sentence(RadiusReconcilePolicy.Orphan) +
                                 (open ? " — ويحملُ خطّاً يعملُ اليومَ" : " — موصودٌ فلا خطرَ عليهِ")
                    });
            }

            report.Cards = cards.Count;
            report.Findings = findings;

            // الإصلاحُ بالأخطرِ أولاً: بابٌ مفتوحٌ على ميتٍ، ثمَّ حيٌّ موصودٌ، ثمَّ تاريخٌ بائتٌ.
            var ordered = repairs
                .OrderBy(r => Rank(r.Repair))
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var capped = ordered.Take(maxRepairs).ToList();
            report.SkippedByCeiling = ordered.Count - capped.Count;

            if (!apply)
            {
                report.Note = ordered.Count == 0
                    ? "لا انحرافَ قابلاً للإصلاحِ في هذه الدورةِ"
                    : $"جردٌ لا إصلاحٌ: {ordered.Count} بطاقةٌ تنتظرُ يداً، و{report.SkippedByCeiling} منها فوقَ سقفِ الدورةِ";
                return report;
            }

            foreach (var pending in capped)
            {
                ct.ThrowIfCancellationRequested();
                // كلُ صيغةٍ تُطلَبُ باسمِها الدقيقِ: DisableUser وEnableUser تُرجِعانِ الصيغَ
                // إلى اسمٍ واحدٍ إذا تعدّدتْ، فتمريرُ اسمِ البطاقةِ وحدهُ يتركُ realm آخرَ
                // مفتوحاً بعدَ أن تقولَ المُصالحةُ «أُغلِقَ».
                var targets = spellings.TryGetValue(pending.IdentityKey, out var sp)
                    ? sp.Select(s => s.Username).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    : new List<string> { pending.Name };

                var done = true;
                foreach (var target in targets)
                {
                    var sent = pending.Repair switch
                    {
                        RadiusReconcilePolicy.RepairDisable => await radius.DisableUser(target),
                        RadiusReconcilePolicy.RepairEnable => await radius.EnableUser(target),
                        RadiusReconcilePolicy.RepairExpiration => pending.EndDate.HasValue &&
                            await radius.UpdateExpiration(target, pending.EndDate.Value),
                        _ => false
                    };
                    if (!sent) done = false;
                }

                if (done) report.Repaired++;
                else
                {
                    report.Failed++;
                    pending.Row.Reason = pending.Row.Reason + " — لم تصلِ الكتابةُ إلى RADIUS، تُبلِّغُها الدورةُ القادمةُ";
                }
            }

            logger?.LogInformation(
                "مُصالحةُ RADIUS: {Cards} بطاقةً، {Critical} حرجاً، {Repaired} إصلاحاً، {Failed} تعذّرَ، {Skipped} فوقَ السقفِ، {Orphans} هويةً بلا بطاقةٍ.",
                report.Cards, report.Critical, report.Repaired, report.Failed, report.SkippedByCeiling, report.OrphanTotal);

            report.Note = report.Repaired == 0 && report.Failed == 0
                ? "لا شيءَ ليُصلَحَ هذه الدورةَ"
                : $"أُصلِحَ {report.Repaired} من {capped.Count} بطاقةً" +
                  (report.Failed > 0 ? $"، وتعذّرَ الوصولُ إلى {report.Failed}" : "") +
                  (report.SkippedByCeiling > 0 ? $"، و{report.SkippedByCeiling} فوقَ سقفِ الدورةِ تُدرِكُها الدورةُ القادمةُ" : "");
            return report;
        }

        private static void AddFinding(Dictionary<string, int> findings, string verdict)
        {
            if (findings.TryGetValue(verdict, out var n)) findings[verdict] = n + 1;
            else findings[verdict] = 1;
        }

        /// <summary>رتبةُ الخطرِ: ما يسرُبُ مالاً قبلَ ما يحبسُ خدمةً، وكلاهما قبلَ تاريخٍ بائتٍ.</summary>
        private static int Rank(string repair)
        {
            switch (repair)
            {
                case RadiusReconcilePolicy.RepairDisable: return 0;
                case RadiusReconcilePolicy.RepairEnable: return 1;
                case RadiusReconcilePolicy.RepairExpiration: return 2;
                default: return 9;
            }
        }

        private sealed class PendingRepair
        {
            public string IdentityKey { get; set; }
            public string Name { get; set; }
            public string Repair { get; set; }
            public RadiusDriftRow Row { get; set; }
            public DateTime? EndDate { get; set; }
        }

        /// <summary>Projection خفيفةٌ من جدولِ البطاقاتِ: لا كياناتٍ ولا حلقاتِ تنقّلٍ في جردٍ كلّيٍّ.</summary>
        private sealed class CardFacts
        {
            public int Id { get; set; }
            public string Username { get; set; }
            public string FullName { get; set; }
            public string Status { get; set; }
            public bool HasFreeSubscription { get; set; }
            public int? MergedIntoId { get; set; }
        }
    }
}
