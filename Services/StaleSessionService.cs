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
    /// <summary>
    /// جوابُ راوترٍ واحدٍ عن سؤالٍ واحدٍ: مَن على الهواءِ عندَكَ الآنَ؟
    ///
    /// القائمةُ تُحمَلُ كما هي ولا يُحمَلُ عدٌّ، لأنَّ الفرقَ بين «أجابتِ العلبةُ: لا أحدَ»
    /// و«لم تُجِبِ العلبةُ» هو كلُّ البندِ 2.6: الأولى دليلُ غيابٍ، والثانيةُ جهلُنا.
    /// </summary>
    public sealed class NasPresenceAnswer
    {
        public string NasIp { get; set; }

        /// <summary>هل لهذا العنوانِ بطاقةُ NASٍ في سجلِ الراوتراتِ؟ بلاهُ لا يُسأَلُ أحدٌ.</summary>
        public bool RouterKnown { get; set; }

        /// <summary>اسمُ البرجِ/الراوترِ كما في اللوحةِ، للشاشةِ والسجلِّ.</summary>
        public string RouterName { get; set; }

        /// <summary>الراوترُ المُجيبُ هو بطاقةُ MikroTikDevice مربوطةٌ بالـNAS، لا عنوانٌ مكتوبٌ فقط.</summary>
        public bool Queried { get; set; }

        /// <summary>قائمتا الجلساتِ وARP رجعتا معاً. نصفُ جوابٍ ليس جواباً ولا دليلاً على غيابٍ.</summary>
        public bool Answered { get; set; }

        /// <summary>لحظةُ السؤالِ: ما بدأَ بعدَها لا يغطّيهِ هذا الجوابُ.</summary>
        public DateTime ProbedAt { get; set; }

        /// <summary>سببٌ مقروءٌ حين لم تُجِبِ العلبةُ (نفيُ البابِ، أو قاطعُ دائرةٍ، أو نفقٌ ساقطٌ).</summary>
        public string Error { get; set; }

        /// <summary>أسماءُ الجلساتِ الحيّةِ كما يقرأُها الراوترُ (name في PPPoE، username في HotSpot).</summary>
        public List<string> Names { get; } = new List<string>();

        /// <summary>عناوينُ الجلساتِ الحيّةِ زائدَ عناوينُ ARP: حضورٌ في أيِّهما يُبطِلُ استنتاجَ الشبحِ.</summary>
        public List<string> Addresses { get; } = new List<string>();

        /// <summary>
        /// هل يعرفُ الراوترُ هذه الجلسةَ؟ الاسمُ يُقارَنُ بالهويةِ مجرّدةً من realm لأنَّ
        /// radacct يحملُ «user@sham.net» و/ppp/active يحملُ «user»؛ والعنوانُ مطابقاً لأنَّ
        /// ARP لا يحملُ أسماءً. المطابقةُ سِماحٌ باتجاهٍ واحدٍ: كلُّ ما تُطابِقُهُ يُترَكُ
        /// حيّاً، ولا تُغلَقُ جلسةٌ قطُّ بمطابقةٍ ناقصةٍ.
        /// </summary>
        public bool IsPresent(string username, string ip)
        {
            if (!Answered) return false;

            var key = RadiusService.IdentityKey(username);
            if (key.Length > 0 && Names.Any(n => string.Equals(RadiusService.IdentityKey(n), key, StringComparison.OrdinalIgnoreCase)))
                return true;

            var addr = (ip ?? "").Trim();
            if (addr.Length == 0) return false;
            return Addresses.Any(a => string.Equals((a ?? "").Trim(), addr, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// من يسألُ الراوتراتِ عن حضورِ الجلساتِ. الطبقةُ خلفَ واجهةٍ لأنَّ الدليلَ الذي تُبنى
    /// عليهِ الكتابةُ يجبُ أن يُعطى في الاختبارِ يدوياً: من اختبَرَ المُغلِقَ على شبكةٍ وهميةٍ
    /// ثابتةٍ لم يختبرْ قرارَهُ، بل اختبرْ نصَّهُ.
    /// </summary>
    public interface INasPresenceProbe
    {
        /// <summary>جوابٌ لكلِّ عنوانِ NASٍ طُلبَ، بمفتاحِ العنوانِ نفسه. عنوانٌ بلا جوابٍ = لم يُسأَلْ.</summary>
        Task<Dictionary<string, NasPresenceAnswer>> ProbeAsync(IEnumerable<string> nasIps, CancellationToken ct);

        /// <summary>
        /// هل بابُ الـAPI أصلاً مفتوحٌ؟ السؤالُ قبلَ الدورةِ لا بعدَها: مع البابِ مطفأً
        /// كلُّ سطرٍ «unproven»، والتقريرُ الذي يقولُ «لم تُجِبِ العلبةُ» مئةَ مرةٍ بلا سطرٍ
        /// واحدٍ يسمّي البابَ يُغرِقُ السببَ في الأعراضِ.
        /// </summary>
        bool ApiEnabled { get; }
    }

    /// <summary>
    /// تصنيفُ الجلساتِ البائتةِ وإغلاقُها بإثباتٍ من الراوترِ نفسِهِ (#256 — البندُ 2.6).
    ///
    /// المقيسُ على الإنتاجِ 2026-12-21: 278 سطراً في radacct بلا acctstoptime، أكثرُها
    /// لانقطاعٍ بلا Stop لا لمشتركٍ على الهواءِ، و93 حساباً بقيتْ محجوزةَ الحدِّ اثني عشرَ
    /// يوماً حتى جاءَ سؤالُ المالكِ. تركُها يفسدُ رقمَ «المتصلين» ويُطفئُ
    /// Simultaneous-Use (الخطُّ الشبحيُّ يحجزُ الحدَّ فيمنعُ صاحبَهُ من الدخولِ)، أمّا
    /// إغلاقُها بـ UPDATE على الاسمِ فيشطبُ وقتَ جلسةٍ حيّةٍ ويضعُ «غيرُ متصلٍ» أمامَ
    /// مشتركٍ يبحرُ الآنَ — والفوترةُ تُخطئُ في الاتجاهينِ.
    ///
    /// لذلكَ لا تكتبُ هذهِ الخدمةُ إلا حيثُ أجابَتِ العلبةُ نفسُها: تُقرأُ الأسطرُ المفتوحةُ،
    /// ثمَّ تُسألُ كلُّ بطاقةِ NAS عن PPP/HotSpot وARP، ثمَّ يُغلَقُ بمفتاحِ السطرِ ما لم
    /// تذكُرْهُ العلبةُ وصمتَتْ عنهُ المحاسبةُ مهلةَ الدورةِ. مَن لم تُعرَفْ علبتُهُ أو لم
    /// تُجِبْ يبقى، لا لأنَّهُ بريءٌ، بل لأنَّ جهلَنا ليس دليلاً — وسطرٌ صامتٌ بلا راوترٍ
    /// يُسأَلُ يُترَكُ في auditlogs بسببِهِ وساعتِهِ وعنوانِهِ، فالفحصُ الذي لا يُترِكُ أثراً
    /// يتحوَّلُ إلى يقينٍ عندَ أولِ قراءةٍ سريعةٍ.
    ///
    /// الكتابةُ خلفَ بابَينِ مطفأينِ: Radius:StaleSessions:Enabled للعاملِ الخلفيِّ،
    /// وRadius:StaleSessions:AutoClose لليدِ؛ ومن فتحَ الاثنينِ بقِيَ سقفُ الدورةِ حاكماً
    /// (200)، والفورةُ فوقَ 50 إغلاقاً تُبلَّغُ ولا تُترَكُ صامتةً كما تُرِكَتِ اثنتا عشرةَ
    /// ليلةٍ.
    /// </summary>
    public class StaleSessionService
    {
        private readonly RadiusService _radius;
        private readonly INasPresenceProbe _probe;
        private readonly ILogger<StaleSessionService> _logger;
        private readonly int _staleMinutes;
        private readonly int _maxCloses;
        private readonly int _intervalMinutes;
        private readonly int _alertAt;
        private readonly int _scanRows;
        private readonly string _terminateCause;

        public StaleSessionService(
            RadiusService radius,
            INasPresenceProbe probe,
            IConfiguration configuration,
            ILogger<StaleSessionService> logger)
        {
            _radius = radius;
            _probe = probe;
            _logger = logger;
            _staleMinutes = StaleSessionPolicy.ClampStaleMinutes(
                configuration.GetValue("Radius:StaleSessions:StaleMinutes", StaleSessionPolicy.DefaultStaleMinutes));
            _maxCloses = StaleSessionPolicy.ClampMaxCloses(
                configuration.GetValue("Radius:StaleSessions:MaxCloses", StaleSessionPolicy.DefaultMaxCloses));
            _intervalMinutes = StaleSessionPolicy.ClampInterval(
                configuration.GetValue("Radius:StaleSessions:IntervalMinutes", StaleSessionPolicy.DefaultIntervalMinutes));
            _alertAt = StaleSessionPolicy.ClampAlertAt(
                configuration.GetValue("Radius:StaleSessions:AlertAt", StaleSessionPolicy.DefaultAlertAt));
            _scanRows = StaleSessionPolicy.ClampScanRows(
                configuration.GetValue("Radius:StaleSessions:ScanRows", StaleSessionPolicy.DefaultScanRows));
            _terminateCause = StaleSessionPolicy.NormalizeCause(
                configuration["Radius:StaleSessions:TerminateCause"]);
        }

        /// <summary>دوريةُ العاملِ كما استقرّتْ بعدَ التصفيرِ، تُقرَأُ من البيئةِ لا من الذاكرةِ.</summary>
        public int IntervalMinutes => _intervalMinutes;

        /// <summary>كم سطراً مفتوحاً تُقرَأُ الدورةُ — يقرّهُ المالكُ من /api/radius/stale-sessions قبلَ أن يقرّرَ يداً.</summary>
        public int ScanRows => _scanRows;

        /// <summary>الصيغةُ التي ستُكتَبُ في acctterminatecause، بعدَ التصفيرِ لا كما كُتِبَتْ في البيئةِ.</summary>
        public string TerminateCause => _terminateCause;

        /// <summary>الأبوابُ المقروءةُ تُعادُ للشاشةِ لتُعرَفَ لا لتُستنتَجَ من السجلِّ.</summary>
        public (int MaxCloses, int StaleMinutes, int AlertAt) Knobs() => (_maxCloses, _staleMinutes, _alertAt);

        /// <summary>
        /// دورةٌ كاملةٌ على البيئةِ الحيّةِ: قراءةُ الأسطرِ، ثمَّ سؤالُ الراوتراتِ، ثمَّ
        /// الحكمُ، ثمَّ اليدُ إن طُلِبَتْ.
        /// </summary>
        public async Task<StaleSessionReport> RunAsync(bool apply, CancellationToken ct = default)
            => await RunAsync(apply, _scanRows, ct);

        /// <summary>
        /// عددُ الأسطرِ صراحةً لدعوةِ الشاشةِ (جردٌ على مئةٍ قبلَ يدٍ على مئتينِ)، وبغيرِهِ
        /// تعملُ الدورةُ الخلفيةُ على ما تختارُهُ البيئةُ.
        /// </summary>
        public async Task<StaleSessionReport> RunAsync(bool apply, int take, CancellationToken ct = default)
        {
            take = StaleSessionPolicy.ClampScanRows(take);

            if (_radius == null || !await _radius.IsReachableAsync())
                return Unreachable(apply, take, "قاعدةُ RADIUS غيرُ مقروءةٍ الآن — الجردُ مجهولٌ لا صفرٌ، ولا كتابةَ في المجهولِ");

            var rows = await _radius.GetOpenRadacctRowsAsync(take);
            var ips = rows.Select(r => r.NasIp).Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var answers = ips.Count == 0 || _probe == null
                ? new Dictionary<string, NasPresenceAnswer>(StringComparer.OrdinalIgnoreCase)
                : await _probe.ProbeAsync(ips, ct);

            return await RunAsync(rows, answers, apply,
                id => _radius.CloseGhostSessionAsync(id, _staleMinutes, _terminateCause),
                take, _maxCloses, _staleMinutes, DateTime.Now, ct, _logger,
                _probe?.ApiEnabled ?? false, _alertAt, _terminateCause);
        }

        /// <summary>
        /// قلبُ الدورةِ مجرّداً من الحقنِ والشبكةِ: الأسطرُ بأسمائِها، والأجوبةُ بمفاتيحِها،
        /// والكتابةُ بدالةٍ تُسجَّلُ. هكذا تُختَبَرُ «لا إغلاقَ بلا جوابٍ» بقياسٍ لا بقراءةٍ.
        /// </summary>
        internal static async Task<StaleSessionReport> RunAsync(
            List<RadiusService.OpenRadacctRow> rows,
            IReadOnlyDictionary<string, NasPresenceAnswer> answers,
            bool apply,
            Func<long, Task<int>> close,
            int take,
            int maxCloses,
            int staleMinutes,
            DateTime now,
            CancellationToken ct,
            ILogger logger = null,
            bool mikroTikEnabled = true,
            int alertAt = StaleSessionPolicy.DefaultAlertAt,
            string terminateCause = null)
        {
            if (rows == null)
                return Unreachable(apply, take, "لم تُقرَأْ قاعدةُ RADIUS — لا جردَ ولا إغلاقَ");

            take = StaleSessionPolicy.ClampScanRows(take);
            maxCloses = StaleSessionPolicy.ClampMaxCloses(maxCloses);
            staleMinutes = StaleSessionPolicy.ClampStaleMinutes(staleMinutes);
            alertAt = StaleSessionPolicy.ClampAlertAt(alertAt);
            terminateCause = StaleSessionPolicy.NormalizeCause(terminateCause);

            var report = new StaleSessionReport
            {
                At = now,
                Apply = apply,
                RadiusReachable = true,
                MikroTikEnabled = mikroTikEnabled,
                MaxCloses = maxCloses,
                StaleMinutes = staleMinutes,
                AlertAt = alertAt,
                TerminateCause = terminateCause,
                OpenRows = rows.Count
            };

            var findings = new Dictionary<string, int>(StringComparer.Ordinal);
            var ghosts = new List<RadiusService.OpenRadacctRow>();
            var shown = 0;

            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                answers.TryGetValue(row.NasIp ?? "", out var answer);
                answer ??= new NasPresenceAnswer { NasIp = row.NasIp, ProbedAt = now };

                var facts = new StaleSessionFacts
                {
                    StartedAt = row.StartedAt,
                    LastSeenAt = row.LastUpdate ?? row.StartedAt,
                    RouterKnown = answer.RouterKnown,
                    RouterAnswered = answer.Answered,
                    PresentOnRouter = answer.IsPresent(row.Username, row.Ip),
                    ProbedAt = answer.ProbedAt == default ? now : answer.ProbedAt
                };
                var verdict = StaleSessionPolicy.Classify(facts, now, staleMinutes);
                var repair = StaleSessionPolicy.RepairFor(verdict);
                var quiet = StaleSessionPolicy.QuietMinutes(facts, now);

                if (findings.TryGetValue(verdict, out var n)) findings[verdict] = n + 1;
                else findings[verdict] = 1;
                if (StaleSessionPolicy.IsCritical(verdict)) report.Critical++;
                if (verdict != StaleSessionPolicy.Live) shown++;

                // صامتٌ ولا يدَ لَنا فيهِ: لا يُغلَقُ، لكنَّهُ لا يُترَكُ بلا أثرٍ. الفرقُ بينَ
                // «لم نجدْ شبحاً» و«لم نستطعْ أن نسألَ» هو ما ضاعَ اثني عشرَ يوماً في البحثِ عنهُ.
                if (repair == StaleSessionPolicy.RepairNone &&
                    verdict != StaleSessionPolicy.Live && verdict != StaleSessionPolicy.Young &&
                    StaleSessionPolicy.IsQuietStale(facts, now, staleMinutes))
                {
                    report.SilentUnproven++;
                    if (report.AuditLines.Count < MaxAuditLines)
                        report.AuditLines.Add(
                            $"#{row.Id} {row.Username} nas={(string.IsNullOrWhiteSpace(row.NasIp) ? "—" : row.NasIp)} " +
                            $"صمت={(double.IsPositiveInfinity(quiet) ? "∞" : $"{quiet:F0}د")} | {StaleSessionPolicy.Sentence(verdict)}");
                }

                if (verdict != StaleSessionPolicy.Live && report.Rows.Count < MaxRowsShown)
                {
                    report.Rows.Add(new StaleSessionRow
                    {
                        RadAcctId = row.Id,
                        Username = row.Username,
                        NasIp = row.NasIp,
                        Ip = row.Ip,
                        RouterName = answer.RouterName,
                        Verdict = verdict,
                        Reason = StaleSessionPolicy.Sentence(verdict),
                        Repair = repair,
                        RepairWhat = repair == StaleSessionPolicy.RepairNone
                            ? null
                            : StaleSessionPolicy.RepairSentence(repair, terminateCause),
                        StartedAt = row.StartedAt,
                        LastUpdate = row.LastUpdate,
                        AgeMinutes = row.StartedAt.HasValue
                            ? (long)Math.Max(0, Math.Round((now - row.StartedAt.Value).TotalMinutes))
                            : (long?)null,
                        QuietMinutes = double.IsPositiveInfinity(quiet) ? (long?)null : (long)Math.Round(quiet),
                        Error = answer.Answered ? null : answer.Error
                    });
                }

                if (repair == StaleSessionPolicy.RepairClose) ghosts.Add(row);
            }

            report.Ghosts = ghosts.Count;
            report.RowsOmitted = Math.Max(0, shown - report.Rows.Count);
            report.Findings = findings;
            report.RouterSummaries = SummarizeRouters(answers, rows.Count);

            // سطرُ الدورةِ واحدٌ في الوضعينِ، ومعهُ اسمُ الوضعِ: الجردُ وحدهُ كانَ صامتاً،
            // فلا يرى أحدٌ في السجلِّ أنَّ الدورةَ جرتْ أصلاً — ومن لا يرى الدورةَ لا يرى
            // أنَّها لم تُغلقْ، ولا أنَّ بها أشباحاً تنتظرُ يداً.
            void LogCycle()
            {
                logger?.LogInformation(
                    "جلساتٌ بائتةٌ [{Mode}]: {Open} سطراً مفتوحاً | {Live} حياً | {Ghosts} شبحاً | {Closed} أُغلِقَ | {Silent} صامتاً بلا إثباتٍ | {Unknown} NASٌ غيرُ مسجَّلٍ | {Unproven} بلا جوابٍ",
                    apply ? "إغلاقٌ" : "جردٌ فقط",
                    report.OpenRows, Count(findings, StaleSessionPolicy.Live), report.Ghosts, report.Closed,
                    report.SilentUnproven, Count(findings, StaleSessionPolicy.UnknownNas), Count(findings, StaleSessionPolicy.Unproven));
                if (report.Alert != null) logger?.LogWarning("{Alert}", report.Alert);
            }

            if (!apply)
            {
                report.Note = ghosts.Count == 0
                    ? "لا شبحَ مُثبَتاً في هذه الدورةِ — كلُّ سطرٍ مفتوحٍ حيٌّ عندَ راوترِهِ أو بلا إثباتٍ"
                    : $"جردٌ لا إغلاقٌ: {ghosts.Count} جلسةٌ مُثبَتةُ الغيابِ تنتظرُ يداً، وسقفُ الدورةِ {maxCloses}";
                LogCycle();
                return report;
            }

            // الأقدمُ أولاً: من يُعطى سقفاً صغيراً يريدُ أن يُحرِّرَ الخطوطَ التي احتجزَتْ
            // أطولَ مدةٍ، لا ما دخلَ للتوّ؛ والصفُّ هنا هو صفُ القراءةِ أصلاً (ASC acctstarttime).
            var capped = ghosts.Take(maxCloses).ToList();
            report.SkippedByCeiling = ghosts.Count - capped.Count;

            foreach (var ghost in capped)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // المفاتيحُ لا الأسماءُ: العبارةُ تحملُ «لم تُغلَقْ» و«صمتَتِ المهلةَ»
                    // بساعةِ القاعدةِ، فرجوعُ صفرٍ يعني أنَّ الشبكةَ سبقتْنا — لا أنَّ الكتابةَ فشلتْ.
                    if (close != null && await close(ghost.Id) > 0) report.Closed++;
                    else report.AlreadyClosed++;
                }
                catch (Exception ex)
                {
                    report.Failed++;
                    logger?.LogWarning(ex, "إغلاقُ الجلسةِ البائتةِ تعذّرَ: {Id} — {User}", ghost.Id, ghost.Username);
                }
            }

            // الفورةُ تُنادي باسمِها: مئةُ إغلاقٍ في عشرِ دقائقَ إمّا شبكةٌ انقطعتْ أو قائمةُ
            // جلساتٍ قرِئتْ من علبةٍ لا تعرفُها. كلاهُما خبرٌ يُقرَأُ الليلةَ، لا رقمٌ في سجلٍّ.
            if (report.Closed >= alertAt)
                report.Alert =
                    $"فورةُ إغلاقِ جلساتٍ بائتةٍ: {report.Closed} سطراً في دورةٍ واحدةٍ (حدُّ التنبيهِ {alertAt}، سقفُ الدورةِ {maxCloses}) — " +
                    $"راجعْ راوتراتِ الأسطرِ المغلقةِ؛ إن كانَ نفقٌ أو برجٌ انقطعَ فأطفِئْ Radius:StaleSessions:AutoClose قبلَ الدورةِ القادمةِ، " +
                    $"وأبلغْ المشغّلَ: bash Scripts/notify-wa.sh critical \"جلساتٌ بائتةٌ: {report.Closed} إغلاقاً في دورةٍ\"";

            if (report.Closed > 0 || report.Failed > 0 || report.AlreadyClosed > 0)
                report.Note =
                    $"أُغلِقَ {report.Closed} من {capped.Count} جلسةً مُثبَتةَ الغيابِ برأْيِ راوترِها (acctterminatecause={terminateCause})" +
                    (report.AlreadyClosed > 0 ? $"، وسبقتِ الشبكةُ {report.AlreadyClosed} بسطرِ Stop" : "") +
                    (report.Failed > 0 ? $"، وتعذّرَ {report.Failed}" : "") +
                    (report.SkippedByCeiling > 0 ? $"، و{report.SkippedByCeiling} فوقَ السقفِ تُدرِكُها الدورةُ القادمةُ" : "") +
                    (report.SilentUnproven > 0 ? $"، و{report.SilentUnproven} صامتاً بلا إثباتٍ تُرِكَ كما هو" : "");
            else
                report.Note = ghosts.Count == 0
                    ? "لا شيءَ ليُغلَقَ هذه الدورةَ"
                    : $"لم يُغلَقْ شيءٌ رغمَ {ghosts.Count} شبحاً — سقفُ الدورةِ {maxCloses}؟";

            LogCycle();

            return report;
        }

        /// <summary>صفوفٌ تُعرَضُ، لا دفترٌ يُرسَلُ: مئةُ سطرٍ تكفي لقراءةِ الحالةِ، والباقي رقمٌ في Findings.</summary>
        private const int MaxRowsShown = 100;

        /// <summary>أسطرُ auditlogs محدودةٌ: مئتا سطرٍ في صفٍ واحدٍ لا تُقرَأُ، والسببُ الإجماليُّ يكفي مع العيّنةِ.</summary>
        private const int MaxAuditLines = 40;

        private static StaleSessionReport Unreachable(bool apply, int take, string note)
            => new StaleSessionReport
            {
                At = DateTime.Now,
                Apply = apply,
                RadiusReachable = false,
                Note = note,
                MaxCloses = 0,
                StaleMinutes = StaleSessionPolicy.ClampStaleMinutes(StaleSessionPolicy.DefaultStaleMinutes)
            };

        private static int Count(Dictionary<string, int> findings, string verdict)
            => findings.TryGetValue(verdict, out var n) ? n : 0;

        /// <summary>
        /// سطرٌ لكلِّ عنوانِ NASٍ ظهرَ في الجردِ: هل سألناهُ؟ هل أجابَ؟ كم جلسةٍ حيّةٍ
        /// عندَهُ؟ السؤالُ عن العلبةِ لا عن المشتركِ، لأنَّ «278 سطراً بلا إغلاقٍ» تُفهَمُ
        /// حينَ يعرفُ المالكُ أنَّ ثلاثَ علبَ لم تُجِبْ، لا حينَ يُعرَضُ لهُ دفترُ أسماءٍ.
        /// </summary>
        private static List<object> SummarizeRouters(
            IReadOnlyDictionary<string, NasPresenceAnswer> answers, int openRows)
        {
            if (answers == null) return new List<object>();
            return answers.Values
                .GroupBy(a => a.RouterName ?? a.NasIp ?? "—")
                .Select(g => (object)new
                {
                    router = g.Key,
                    nasIps = g.Select(a => a.NasIp).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList(),
                    known = g.Any(a => a.RouterKnown),
                    answered = g.Any(a => a.Answered),
                    activeSessions = g.Sum(a => a.Names.Count),
                    arpEntries = g.Sum(a => a.Addresses.Count),
                    error = g.Select(a => a.Error).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e))
                })
                .OrderBy(r => (string)((dynamic)r).router, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// السطرُ المُعرَضُ: رقمٌ للحكمِ واسمٌ للراوترِ وسببٌ مسمّى. لا يُكتَفَى بالحكمِ
        /// لأنَّ «unproven» و«unknown-nas» يبدوانِ واحداً لمن لا يعرفُ أنَّ أحدهما يعني
        /// «افتحِ البابَ» والآخرَ يعني «سجِّلِ العلبةَ في الجدولِ».
        /// </summary>
        public class StaleSessionRow
        {
            public long RadAcctId { get; set; }
            public string Username { get; set; }
            public string NasIp { get; set; }
            public string Ip { get; set; }
            public string RouterName { get; set; }
            public string Verdict { get; set; }
            public string Reason { get; set; }
            public string Repair { get; set; }
            public string RepairWhat { get; set; }
            public DateTime? StartedAt { get; set; }
            public DateTime? LastUpdate { get; set; }
            public long? AgeMinutes { get; set; }

            /// <summary>دقائقُ الصمتِ منذُ آخرَ محاسبةٍ — هي العتبةُ التي تُرشَّحُ بها الجلسةُ، لا عمرُها.</summary>
            public long? QuietMinutes { get; set; }

            public string Error { get; set; }
        }
    }

    /// <summary>
    /// نتيجةُ دورةٍ واحدةٍ: عدّاداتٌ ثمَّ صفوفٌ محدودةٌ ثمَّ جوابُ كلِّ علبةٍ. سؤالُ المالكِ
    /// «كم شبحاً وكم سطراً لا نعرفُ لهُ راوتراً؟» جوابُهُ أرقامٌ لا دفترُ أسطرٍ.
    /// </summary>
    public class StaleSessionReport
    {
        public bool RadiusReachable { get; set; }
        public bool MikroTikEnabled { get; set; }
        public bool Apply { get; set; }
        public DateTime At { get; set; }
        public int OpenRows { get; set; }
        public Dictionary<string, int> Findings { get; set; } = new Dictionary<string, int>();
        public int Critical { get; set; }
        public int Ghosts { get; set; }
        public int Closed { get; set; }
        public int AlreadyClosed { get; set; }
        public int Failed { get; set; }
        public int SkippedByCeiling { get; set; }
        public int MaxCloses { get; set; }
        public int StaleMinutes { get; set; }
        public int AlertAt { get; set; }

        /// <summary>ما كُتِبَ فعلياً في acctterminatecause، بعدَ التصفيرِ — لا ما كُتِبَ في البيئةِ.</summary>
        public string TerminateCause { get; set; }

        /// <summary>
        /// صامتٌ فوقَ المهلةِ ولا يدَ لَنا فيهِ: حيٌّ عندَ راوترِهِ، أو علبةٌ لم تُجِبْ، أو
        /// عنوانٌ لا بطاقةَ لهُ. هذا العددُ هو الجوابُ عن «لماذا لم تُغلَقِ الـ278؟».
        /// </summary>
        public int SilentUnproven { get; set; }

        /// <summary>سطورٌ صامتةٌ بلا إثباتٍ، بالسببِ والساعةِ والعنوانِ — تُنسَخُ إلى auditlogs ولا تُترَكُ في الذاكرةِ.</summary>
        public List<string> AuditLines { get; set; } = new List<string>();

        /// <summary>كم سطراً غيرُ حيٍّ لم يُعرَضْ لأنَّ الصفحةَ محدودةٌ — يبقى في Findings عدّاً.</summary>
        public int RowsOmitted { get; set; }

        /// <summary>غيرُ null حين تجاوزَ الإغلاقُ حدَّ الدورةِ: خبرٌ يُبلَّغُ، لا رقمٌ يُترَكُ في السجلِّ.</summary>
        public string Alert { get; set; }

        public List<StaleSessionService.StaleSessionRow> Rows { get; set; } = new List<StaleSessionService.StaleSessionRow>();
        public List<object> RouterSummaries { get; set; } = new List<object>();
        public string Note { get; set; }
    }

    /// <summary>
    /// السائلُ الحقيقيُّ: يسألُ كلَّ علبةٍ تُخدَمُ بها عناوينُ NASٍ مرئيةٌ في الجردِ، مرةً
    /// واحدةً للعلبةِ لا مرةً لكلِّ سطرٍ — ثلاثمئةُ سطرٍ على عشرينَ برجاً تعني عشرينَ
    /// رحلةَ API لا ثلاثمئةٍ، ومن تجاوزَ السقفَ سمعَ RouterOS «max number of connections».
    /// </summary>
    public class MikroTikNasPresenceProbe : INasPresenceProbe
    {
        private readonly AppDbContext _db;
        private readonly MikroTikService _mikrotik;
        private readonly ILogger<MikroTikNasPresenceProbe> _logger;

        public MikroTikNasPresenceProbe(
            AppDbContext db,
            MikroTikService mikrotik,
            ILogger<MikroTikNasPresenceProbe> logger)
        {
            _db = db;
            _mikrotik = mikrotik;
            _logger = logger;
        }

        private sealed class RouterHint
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int? DeviceId { get; set; }
        }

        /// <summary>البابُ في الإعداداتِ، لا في جوابِ العلبةِ: مُطفَأٌ يعني أنَّ كلَّ سطرٍ «unproven» سلفاً.</summary>
        public bool ApiEnabled => _mikrotik != null && _mikrotik.IsApiEnabled;

        public async Task<Dictionary<string, NasPresenceAnswer>> ProbeAsync(
            IEnumerable<string> nasIps, CancellationToken ct)
        {
            var wanted = (nasIps ?? Enumerable.Empty<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new Dictionary<string, NasPresenceAnswer>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return result;

            var routers = await _db.NasRouters.AsNoTracking()
                .Select(n => new { n.Id, n.Name, n.ManagementIp, n.VpnIp, n.MikroTikDeviceId })
                .ToListAsync(ct);

            var byIp = new Dictionary<string, RouterHint>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in routers)
            {
                var hint = new RouterHint
                {
                    Id = n.Id,
                    Name = string.IsNullOrWhiteSpace(n.Name) ? $"NAS#{n.Id}" : n.Name,
                    DeviceId = n.MikroTikDeviceId
                };
                if (!string.IsNullOrWhiteSpace(n.ManagementIp)) byIp[n.ManagementIp.Trim()] = hint;
                if (!string.IsNullOrWhiteSpace(n.VpnIp)) byIp[n.VpnIp.Trim()] = hint;
            }

            // علبةٌ واحدةٌ تُسأَلُ مرةً: عنوانُ الإدارةِ وعنوانُ النفقِ لها وجهٌ واحدٌ في الشبكةِ.
            var cache = new Dictionary<int, NasPresenceAnswer>();

            foreach (var ip in wanted)
            {
                byIp.TryGetValue(ip, out var hint);
                if (hint == null)
                {
                    // عنوانٌ في radacct لا بطاقةَ NAS له: لا أحدَ يُسأَلُ، فلا إغلاقَ.
                    result[ip] = new NasPresenceAnswer
                    {
                        NasIp = ip,
                        RouterKnown = false,
                        Answered = false,
                        ProbedAt = DateTime.Now,
                        Error = "لا بطاقةَ NAS بهذا العنوانِ في سجلِ الراوتراتِ"
                    };
                    continue;
                }

                var deviceId = hint.DeviceId.GetValueOrDefault();
                if (deviceId <= 0)
                {
                    result[ip] = new NasPresenceAnswer
                    {
                        NasIp = ip,
                        RouterKnown = true,
                        RouterName = hint.Name,
                        Answered = false,
                        ProbedAt = DateTime.Now,
                        Error = "بطاقةُ NASٍ بلا جهازِ MikroTik مربوطٍ — لا تُقرَأُ قائمةُ جلساتٍ من عنوانٍ وحدَهُ"
                    };
                    continue;
                }

                if (!cache.TryGetValue(deviceId, out var answer))
                {
                    answer = await AskAsync(deviceId, hint.Name, ct);
                    cache[deviceId] = answer;
                }

                result[ip] = new NasPresenceAnswer
                {
                    NasIp = ip,
                    RouterKnown = true,
                    RouterName = hint.Name,
                    Queried = true,
                    Answered = answer.Answered,
                    ProbedAt = answer.ProbedAt,
                    Error = answer.Error
                };
                result[ip].Names.AddRange(answer.Names);
                result[ip].Addresses.AddRange(answer.Addresses);
            }

            return result;
        }

        /// <summary>
        /// سؤالُ العلبةِ: قائمتا الجلساتِ وARP معاً، والفشلُ في أيِّهما يُبطِلُ الجوابَ كلَّهُ.
        /// لا تُرجَعُ قائمةٌ فارغةٌ عندَ الفشلِ — الفراغُ عندَ راوترَ ساكنٍ يبدو «لا أحدَ
        /// متصلٌ»، ومن قرأَهُ أغلَقَ كلَّ أسطرِ البرجِ.
        /// </summary>
        private async Task<NasPresenceAnswer> AskAsync(int deviceId, string routerName, CancellationToken ct)
        {
            var answer = new NasPresenceAnswer { RouterKnown = true, RouterName = routerName, Queried = true };
            if (!_mikrotik.IsApiEnabled)
            {
                answer.ProbedAt = DateTime.Now;
                answer.Error = "MikroTik:Enabled=false — لا تُسأَلُ علبةٌ، فلا إثباتَ غيابٍ";
                return answer;
            }

            try
            {
                var device = await _db.MikroTikDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == deviceId, ct);
                if (device == null)
                    throw new Exception($"لا بطاقةَ جهازِ MikroTik رقم {deviceId}");

                var users = await _mikrotik.GetActiveUsers(device);
                answer.Names.AddRange(users.Where(u => !string.IsNullOrWhiteSpace(u.Name)).Select(u => u.Name));
                answer.Addresses.AddRange(users.Where(u => !string.IsNullOrWhiteSpace(u.Address)).Select(u => u.Address));
                answer.Addresses.AddRange(await _mikrotik.GetArpAddressesAsync(deviceId));
                answer.Answered = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "لم تُجِبْ علبةُ {Router} عن حضورِ الجلساتِ", routerName);
                answer.Error = ex.Message;
            }

            answer.ProbedAt = DateTime.Now;
            return answer;
        }
    }
}
