using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ISPSystem.Services
{
    public class SubscriberImportException : Exception
    {
        public SubscriberImportException(string message) : base(message) { }
    }

    public class SubscriberImportIssue
    {
        public int Row { get; set; }
        public string SourceId { get; set; }
        public string Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
    }

    public class SubscriberImportPreviewRow
    {
        public string SourceId { get; set; }
        public string SourceUsername { get; set; }
        public string AppliedUsername { get; set; }
        public string Status { get; set; }
        public bool AccessAllowed { get; set; }
        public DateTime? ExpireDate { get; set; }
        public string RawSpeed { get; set; }
        public string NormalizedSpeed { get; set; }
        public string Currency { get; set; }
        public decimal DueAmount { get; set; }
        public string RadiusAction { get; set; }
        public bool AlreadyImported { get; set; }
        public bool SyntheticUsername { get; set; }
    }

    public class SubscriberImportPlan
    {
        public string Batch { get; set; }
        public string SourceSystem { get; set; }
        public string SourceHash { get; set; }
        public int RowCount { get; set; }
        public int WillCreate { get; set; }
        public int WillSkip { get; set; }
        public int ActiveCount { get; set; }
        public int SuspendedCount { get; set; }
        public int ExpiredCount { get; set; }
        public int ArchivedCount { get; set; }
        public int RadiusCreateCount { get; set; }
        public int RadiusRejectCount { get; set; }
        public int PlanCount { get; set; }
        public bool CanApply { get; set; }
        public List<string> NewPlans { get; } = new();
        public List<SubscriberImportIssue> Issues { get; } = new();
        public List<SubscriberImportPreviewRow> Preview { get; } = new();
        public int ErrorCount => Issues.Count(i => i.Severity == "Error");
        public int WarningCount => Issues.Count(i => i.Severity == "Warning");
    }

    public class SubscriberImportResult
    {
        public string Batch { get; set; }
        public bool AlreadyApplied { get; set; }
        public int CreatedClients { get; set; }
        public int CreatedSubscriptions { get; set; }
        public int CreatedPlans { get; set; }
        public int CreatedRadiusAccounts { get; set; }
        public int RejectedRadiusAccounts { get; set; }
        public int SkippedExisting { get; set; }
        public int DeletedClients { get; set; }
        public int DeletedSubscriptions { get; set; }
        public int DeletedPlans { get; set; }
        public int DeletedRadiusAccounts { get; set; }
    }

    public class SubscriberImportBatchSummary
    {
        public string Batch { get; set; }
        public string Status { get; set; }
        public string SourceSystem { get; set; }
        public string SourceHash { get; set; }
        public int RecordCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public string CreatedBy { get; set; }
        public DateTime? AppliedAt { get; set; }
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }
    }

    public class SubscriberImportService
    {
        private const int MaxRows = 5000;
        private const int MaxMetadataLength = 60000;
        private const decimal MaxMoney = 9999999999999999.99m;
        private const string ImportLockName = "shamstc.subscriber_import";
        private static readonly Regex BatchPattern = new(@"^[A-Za-z0-9][A-Za-z0-9.\-]{0,15}$", RegexOptions.Compiled);
        private static readonly Regex SecretAssignmentPattern = new(
            @"(?i)(?:password|passwd|pwd|pass|secret|token|api[_. -]?key|private[_. -]?key)\s*[:=]\s*[^\s,;]+",
            RegexOptions.Compiled);
        private static readonly Regex UriUserInfoPattern = new(@"(?i)\b[^\s/:@]+:[^\s/@]+@", RegexOptions.Compiled);
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly string[] DateFormats =
        {
            "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
            "yyyy-MM-dd HH:mm:ss 'استعادة'"
        };

        private readonly AppDbContext _context;
        private readonly RadiusService _radius;
        private readonly PasswordService _passwords;
        private readonly AuditService _audit;
        private readonly ILogger<SubscriberImportService> _logger;

        public SubscriberImportService(
            AppDbContext context,
            RadiusService radius,
            PasswordService passwords,
            AuditService audit,
            ILogger<SubscriberImportService> logger)
        {
            _context = context;
            _radius = radius;
            _passwords = passwords;
            _audit = audit;
            _logger = logger;
        }

        private sealed class Analysis
        {
            public SubscriberImportPlan Plan { get; set; } = new();
            public List<PreparedRow> Rows { get; set; } = new();
        }

        private sealed class PreparedRow
        {
            public int Index { get; set; }
            public SubscriberImportRow Source { get; set; }
            public string SourceId { get; set; }
            public string SourceUsername { get; set; }
            public string AppliedUsername { get; set; }
            public string Name { get; set; }
            public string Phone { get; set; }
            public string Password { get; set; }
            public bool IsArchived { get; set; }
            public string Status { get; set; }
            public bool AccessAllowed { get; set; }
            public DateTime? ExpireDate { get; set; }
            public DateTime? ArchivedAt { get; set; }
            public string RawSpeed { get; set; }
            public string NormalizedSpeed { get; set; }
            public int MaxSimUse { get; set; } = 1;
            public decimal Balance { get; set; }
            public decimal DueAmount { get; set; }
            public string Currency { get; set; }
            public string NationalId { get; set; }
            public string Address { get; set; }
            public string MetadataJson { get; set; }
            public string Fingerprint { get; set; }
            public bool WillCreate { get; set; } = true;
            public bool SyntheticUsername { get; set; }
            public Client Client { get; set; }
            public Subscription Subscription { get; set; }
        }

        public async Task<SubscriberImportPlan> AnalyzeAsync(SubscriberImportDocument document, string batch)
        {
            var analysis = await AnalyzeInternalAsync(document, batch);
            return analysis.Plan;
        }

        private async Task<Analysis> AnalyzeInternalAsync(
            SubscriberImportDocument document,
            string batch,
            MySqlConnection connection = null,
            MySqlTransaction transaction = null)
        {
            batch = (batch ?? "").Trim();
            var analysis = new Analysis();
            var plan = analysis.Plan;
            plan.Batch = batch;
            plan.SourceSystem = (document?.Source ?? "").Trim();

            if (!BatchPattern.IsMatch(batch))
            {
                Issue(plan, 0, null, "bad_batch", "اسم الدفعة يجب أن يبدأ بحرف لاتيني أو رقم ويحتوي أحرفاً لاتينية وأرقاماً و. و- فقط، بطول أقصى 16.");
                return analysis;
            }
            if (document == null)
            {
                Issue(plan, 0, null, "empty_document", "مستند الاستيراد غير موجود.");
                return analysis;
            }
            plan.SourceHash = document.SourceHash;
            if (document.SchemaVersion != 1)
                Issue(plan, 0, null, "schema_version", "إصدار المخطط غير مدعوم؛ المطلوب schemaVersion=1.");
            if (string.IsNullOrWhiteSpace(plan.SourceSystem) || plan.SourceSystem.Length > 40)
                Issue(plan, 0, null, "source", "اسم النظام المصدر مطلوب وبحد أقصى 40 محرفاً.");
            if (string.IsNullOrWhiteSpace(document.SourceHash))
                Issue(plan, 0, null, "source_hash", "تعذّر حساب بصمة الملف.");

            // ما رآهُ قارئُ الجدولِ في الخلايا: خطأُ صيغةٍ يوقفُ (رقمٌ لا يُقرأُ يعني محفظةً
            // بكذبٍ)، وما استُنتجَ من غيابِ عمودٍ يُعلَنُ تحذيراً لا يُخبَّأُ في الملف.
            foreach (var error in document.FormatErrors.Take(25))
                Issue(plan, 0, null, "file_format", error);
            if (document.FormatErrors.Count > 25)
                Issue(plan, 0, null, "file_format",
                    $"و{document.FormatErrors.Count - 25} عيبَ صيغةٍ آخرَ لم يُعرَض؛ صحّح ما ظهرَ ثم أعدِ المعاينة.");
            foreach (var note in document.DefaultsApplied.Take(25))
                Issue(plan, 0, null, "derived_value", note, "Warning");
            if (document.DefaultsApplied.Count > 25)
                Issue(plan, 0, null, "derived_value",
                    $"و{document.DefaultsApplied.Count - 25} ملاحظةَ اشتقاقٍ أخرى لم تُعرَض.", "Warning");
            var radiusSharesDatabase = _radius.SharesDatabase(_context.Database.GetConnectionString());
            if (!radiusSharesDatabase)
                Issue(plan, 0, null, "radius_database_mismatch",
                    "الاستيراد الذرّي يتطلب أن تستخدم التطبيق وRADIUS قاعدة البيانات نفسها؛ RadiusConnection مختلف أو غير مضبوط.");
            if (document.Clients == null || document.Clients.Count == 0)
            {
                Issue(plan, 0, null, "no_rows", "الملف لا يحتوي قائمة clients.");
                return analysis;
            }
            if (document.Clients.Count > MaxRows)
                Issue(plan, 0, null, "too_many_rows", $"الحد الأقصى {MaxRows} صفاً في الدفعة الواحدة.");

            plan.RowCount = document.Clients.Count;
            if (document.RowCount > 0 && document.RowCount != document.Clients.Count)
                Issue(plan, 0, null, "row_count", "rowCount في رأس الملف لا يطابق عدد الصفوف.");
            if (document.ActiveCount > 0 && document.ActiveCount != document.Clients.Count(x => !IsArchivedStatus(x.Status, x.ArchivedAt)))
                Issue(plan, 0, null, "active_count", "activeCount في رأس الملف لا يطابق الصفوف غير المؤرشفة.");
            if (document.ArchivedCount > 0 && document.ArchivedCount != document.Clients.Count(x => IsArchivedStatus(x.Status, x.ArchivedAt)))
                Issue(plan, 0, null, "archived_count", "archivedCount في رأس الملف لا يطابق الصفوف المؤرشفة.");

            var now = DateTime.Now;
            var sourceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < document.Clients.Count; i++)
            {
                var source = document.Clients[i];
                var rowNumber = i + 1;
                var sourceId = (source.PortalId ?? "").Trim();
                if (string.IsNullOrWhiteSpace(sourceId) || sourceId.Length > 64)
                {
                    Issue(plan, rowNumber, sourceId, "source_id", "معرّف العميل المصدر مطلوب وبحد أقصى 64 محرفاً.");
                    continue;
                }
                if (!sourceIds.Add(sourceId))
                {
                    Issue(plan, rowNumber, sourceId, "duplicate_source_id", "معرّف العميل المصدر مكرر داخل الملف.");
                    continue;
                }

                var sourceUsername = (source.Username ?? "").Trim();
                var name = (source.Name ?? "").Trim();
                var phone = CleanPlaceholder(source.Phone);
                var rawStatus = (source.Status ?? "").Trim();
                var sourceState = NormalizeSourceStatus(rawStatus);
                var archived = IsArchivedStatus(rawStatus, source.ArchivedAt);
                var expireDate = ParseDate(source.ExpireDate);
                var archivedAt = ParseDate(source.ArchivedAt);

                if (sourceState == null)
                    Issue(plan, rowNumber, sourceId, "source_status", "حالة العميل المصدر غير معروفة؛ الحالات المقبولة هي Active وSuspended وExpired وArchived.");
                if (!archived && sourceState == "Active" && (source.SourceStopped || source.SourceExpired))
                    Issue(plan, rowNumber, sourceId, "source_state_conflict", "الحالة Active تتعارض مع إشارة إيقاف أو انتهاء في المصدر.");
                if (archived && (source.SourceActive || source.SourceStopped || source.SourceExpired || source.AccessAllowed))
                    Issue(plan, rowNumber, sourceId, "archived_state_conflict", "سجل مؤرشف لا يجوز أن يحمل إشارة نشط أو موقوف أو منتهي أو مسموح بالدخول.");

                if (string.IsNullOrWhiteSpace(sourceUsername) || sourceUsername.Length > 128)
                    Issue(plan, rowNumber, sourceId, "username", "اسم المستخدم المصدر مطلوب وبحد أقصى 128 محرفاً.");
                if (!archived && (string.IsNullOrWhiteSpace(sourceUsername) || sourceUsername.Length > 64))
                    Issue(plan, rowNumber, sourceId, "radius_username", "اسم مستخدم RADIUS يجب أن يكون بين 1 و64 محرفاً.");
                if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
                    Issue(plan, rowNumber, sourceId, "name", "اسم العميل مطلوب وبحد أقصى 200 محرف.");
                if (phone?.Length > 40)
                    Issue(plan, rowNumber, sourceId, "phone", "رقم الهاتف أطول من 40 محرفاً.");
                if (source.ExpireDate != null && !string.IsNullOrWhiteSpace(source.ExpireDate) && expireDate == null)
                    Issue(plan, rowNumber, sourceId, "expire_date", "تاريخ الانتهاء غير صالح؛ الصيغة المقبولة yyyy-MM-dd أو yyyy-MM-ddTHH:mm.");
                if (!archived && expireDate == null)
                    Issue(plan, rowNumber, sourceId, "expire_date_required", "تاريخ الانتهاء مطلوب لكل عميل غير مؤرشف.");
                if (source.ArchivedAt != null && !string.IsNullOrWhiteSpace(source.ArchivedAt) && archivedAt == null)
                    Issue(plan, rowNumber, sourceId, "archived_at", "تاريخ الأرشة غير صالح.");

                var password = source.Password ?? "";
                var passwordBytes = Encoding.UTF8.GetByteCount(password);
                if (!archived && (string.IsNullOrEmpty(password) || password.Length > 253 || passwordBytes > 72))
                    Issue(plan, rowNumber, sourceId, "password", "كلمة مرور RADIUS مطلوبة للعميل غير الأرشيف، بطول أقصى 253 محرفاً و72 بايت UTF-8 حتى تطابق كلمة مرور التطبيق.");

                var rawSpeed = (source.Rate ?? "").Trim();
                string normalizedSpeed = "";
                if (!archived)
                {
                    try
                    {
                        normalizedSpeed = RadiusService.NormalizeRateOrThrow(rawSpeed);
                    }
                    catch (ArgumentException ex)
                    {
                        Issue(plan, rowNumber, sourceId, "speed", ex.Message);
                    }
                }

                var maxSimUse = 1;
                var maxSimRaw = (source.MaxSimUse ?? "").Trim();
                if (!string.IsNullOrEmpty(maxSimRaw) &&
                    (!int.TryParse(maxSimRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxSimUse) || maxSimUse < 1 || maxSimUse > 1000))
                {
                    maxSimUse = 1;
                    Issue(plan, rowNumber, sourceId, "max_sim_use", "Simultaneous-Use يجب أن يكون عدداً صحيحاً بين 1 و1000.");
                }

                var balance = decimal.Round(source.Balance, 2, MidpointRounding.AwayFromZero);
                var dueAmount = decimal.Round(source.DueAmount, 2, MidpointRounding.AwayFromZero);
                if (!IsMoneyInRange(source.Balance) || !IsMoneyInRange(source.DueAmount) ||
                    !IsMoneyInRange(balance) || !IsMoneyInRange(dueAmount))
                    Issue(plan, rowNumber, sourceId, "money_range", "الرصيد أو الاستحقاق خارج نطاق DECIMAL(18,2).");
                var currency = (source.Currency ?? "").Trim().ToUpperInvariant();
                if (!archived && string.IsNullOrEmpty(currency))
                    Issue(plan, rowNumber, sourceId, "currency", "العملة مطلوبة للعميل غير الأرشيف.");
                else if (currency.Length > 8)
                    Issue(plan, rowNumber, sourceId, "currency", "العملة أطول من 8 محارف.");
                else if (!string.IsNullOrEmpty(currency) && currency is not ("SYP" or "USD"))
                    Issue(plan, rowNumber, sourceId, "currency_review", $"العملة {currency} محفوظة كما وردت وتحتاج مراجعة قبل استخدامها مالياً.", "Warning");

                if (rawSpeed.Length > 64 || normalizedSpeed.Length > 64 || maxSimRaw.Length > 16 ||
                    (source.Profile?.Length ?? 0) > 128 || (source.Category?.Length ?? 0) > 64 ||
                    (source.NationalIdRaw?.Length ?? 0) > 300 || (source.AddressRaw?.Length ?? 0) > 300 ||
                    (source.MatchMethod?.Length ?? 0) > 32 || (source.BalanceRaw?.Length ?? 0) > 64 || (source.DueRaw?.Length ?? 0) > 64)
                    Issue(plan, rowNumber, sourceId, "field_length", "أحد الحقول الخام يتجاوز الحد المسموح في سجل الاستيراد.");

                var stopped = source.SourceStopped || sourceState == "Suspended";
                var expired = source.SourceExpired || sourceState == "Expired" ||
                              (expireDate.HasValue && expireDate.Value <= now);
                var accessAllowed = sourceState != null && !archived && !stopped && !expired && expireDate > now && source.AccessAllowed;
                var status = archived ? "Archived" : sourceState == null ? "Suspended" : expired ? "Expired" : stopped || !source.AccessAllowed ? "Suspended" : "Active";

                if (!archived && source.AccessAllowed && !accessAllowed)
                    Issue(plan, rowNumber, sourceId, "access_denied", "السماح بالدخول في الملف تعارض مع الإيقاف أو الانتهاء؛ طُبّق الرفض الآمن.", "Warning");
                if (!archived && !source.AccessAllowed && !stopped && !expired)
                    Issue(plan, rowNumber, sourceId, "access_denied", "الملف يمنع الدخول صراحة؛ حُفظ العميل موقوفاً حتى لا يفتح خطاً.", "Warning");
                if (!archived && source.NoStopAccount && !accessAllowed)
                    Issue(plan, rowNumber, sourceId, "no_stop_ignored", "noStopAccount لا يلغي الإيقاف أو الانتهاء عند الاستيراد.", "Warning");

                string metadataJson;
                try
                {
                    metadataJson = SanitizeMetadata(source.SourceMetadata);
                    if (Encoding.UTF8.GetByteCount(metadataJson) > MaxMetadataLength)
                    {
                        metadataJson = "[]";
                        Issue(plan, rowNumber, sourceId, "metadata_size", "البيانات الوصفية المصدر أطول من الحد المسموح ولم تُحفظ.");
                    }
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                {
                    metadataJson = "[]";
                    Issue(plan, rowNumber, sourceId, "metadata", "تعذّر حفظ البيانات الوصفية المصدر؛ الصف نفسه صالح.");
                }

                var prepared = new PreparedRow
                {
                    Index = i,
                    Source = source,
                    SourceId = sourceId,
                    SourceUsername = sourceUsername,
                    AppliedUsername = sourceUsername,
                    Name = name,
                    Phone = phone,
                    Password = archived ? "" : password,
                    IsArchived = archived,
                    Status = status,
                    AccessAllowed = accessAllowed,
                    ExpireDate = expireDate,
                    ArchivedAt = archivedAt,
                    RawSpeed = rawSpeed,
                    NormalizedSpeed = normalizedSpeed,
                    MaxSimUse = maxSimUse,
                    Balance = balance,
                    DueAmount = dueAmount,
                    Currency = currency,
                    NationalId = CleanPlaceholder(source.NationalIdRaw),
                    Address = CleanPlaceholder(source.AddressRaw),
                    MetadataJson = metadataJson
                };
                prepared.Fingerprint = Fingerprint(prepared);
                analysis.Rows.Add(prepared);

                if (!string.IsNullOrEmpty(normalizedSpeed) &&
                    (rawSpeed.Contains('G') || rawSpeed.Contains('g') || IsHighlyAsymmetric(normalizedSpeed)))
                    Issue(plan, rowNumber, sourceId, "speed_review", "السرعة غير متماثلة أو تحتوي جيجابت؛ حُفظت كما وردت بعد التحويل وتحتاج مراجعة.", "Warning");
            }

            AssignUsernames(analysis.Rows, plan);
            foreach (var group in analysis.Rows.Where(x => !x.IsArchived)
                         .GroupBy(x => RadiusService.IdentityKey(x.AppliedUsername).ToLowerInvariant())
                         .Where(g => g.Count() > 1))
                Issue(plan, group.First().Index + 1, group.First().SourceId, "identity_key_collision",
                    "أكثر من حساب نشط يحمل الجزء نفسه من الاسم مع realms مختلفة؛ حُفظت الأسماء الدقيقة، ويجب مراجعة أي عملية دمج أو تعطيل جماعي.", "Warning");

            var batchRow = await _context.SubscriberImportBatches
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Batch == batch);
            if (batchRow != null)
            {
                if (batchRow.Status == "Undone")
                    Issue(plan, 0, null, "batch_undone", "اسم الدفعة مستخدم في دفعة متراجعة؛ اختر اسماً جديداً لإعادة الاستيراد.");
                else if (!string.Equals(batchRow.SourceHash, document.SourceHash, StringComparison.OrdinalIgnoreCase))
                    Issue(plan, 0, null, "batch_hash", "اسم الدفعة مطبّق مسبقاً بملف مختلف؛ لا يجوز خلط ملفين تحت معرّف واحد.");
            }

            await MarkExistingRowsAsync(analysis, plan);
            if (radiusSharesDatabase)
                await CheckRadiusAsync(analysis.Rows.Where(x => x.WillCreate && !x.IsArchived).ToList(), plan, connection, transaction);

            if (batchRow?.Status == "Applied" && analysis.Rows.Any(x => x.WillCreate))
                Issue(plan, 0, null, "batch_incomplete", "الدفعة مطبّقة لكن الملف يحتوي صفوف غير مسجلة؛ أصلح سجل الاستيراد قبل المتابعة.");

            plan.ActiveCount = analysis.Rows.Count(x => x.Status == "Active");
            plan.SuspendedCount = analysis.Rows.Count(x => x.Status == "Suspended");
            plan.ExpiredCount = analysis.Rows.Count(x => x.Status == "Expired");
            plan.ArchivedCount = analysis.Rows.Count(x => x.Status == "Archived");
            plan.WillCreate = analysis.Rows.Count(x => x.WillCreate);
            plan.WillSkip = analysis.Rows.Count(x => !x.WillCreate);
            plan.RadiusCreateCount = analysis.Rows.Count(x => x.WillCreate && !x.IsArchived);
            plan.RadiusRejectCount = analysis.Rows.Count(x => x.WillCreate && !x.IsArchived && !x.AccessAllowed);
            plan.NewPlans.AddRange(analysis.Rows.Where(x => x.WillCreate && !x.IsArchived)
                .Select(x => x.NormalizedSpeed).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x));
            plan.PlanCount = plan.NewPlans.Count;

            if (plan.PlanCount > 0)
                Issue(plan, 0, null, "plan_review", "الباقات المستوردة سعرها صفر ومدتها الافتراضية 30 يوماً ومعطّلة من البيع حتى تراجعها.", "Warning");
            var negativeBalances = analysis.Rows.Count(x => x.WillCreate && x.Balance < 0);
            if (negativeBalances > 0)
                Issue(plan, 0, null, "legacy_balances", $"{negativeBalances} رصيداً سلبياً حُفظ في سجل الاستيراد فقط؛ لم تُنشأ قيود أو فواتير أو مدفوعات.", "Warning");
            var blankPhones = analysis.Rows.Count(x => x.WillCreate && string.IsNullOrEmpty(x.Phone));
            if (blankPhones > 0)
                Issue(plan, 0, null, "blank_phones", $"{blankPhones} عميلاً بلا رقم هاتف في المصدر.", "Warning");

            plan.Preview.AddRange(analysis.Rows.Take(50).Select(x => new SubscriberImportPreviewRow
            {
                SourceId = x.SourceId,
                SourceUsername = x.SourceUsername,
                AppliedUsername = x.AppliedUsername,
                Status = x.Status,
                AccessAllowed = x.AccessAllowed,
                ExpireDate = x.ExpireDate,
                RawSpeed = x.RawSpeed,
                NormalizedSpeed = x.NormalizedSpeed,
                Currency = x.Currency,
                DueAmount = x.DueAmount,
                RadiusAction = x.IsArchived ? "بدون حساب" : x.AccessAllowed ? "إنشاء" : "إنشاء + رفض",
                AlreadyImported = !x.WillCreate,
                SyntheticUsername = x.SyntheticUsername
            }));

            plan.CanApply = plan.ErrorCount == 0 && plan.WillCreate > 0;
            if (plan.WillCreate == 0 && plan.ErrorCount == 0)
                Issue(plan, 0, null, "nothing_new", "كل صفوف الملف مستوردة سابقاً ولم تتغير؛ لا شيء جديد.", "Warning");
            return analysis;
        }

        private async Task MarkExistingRowsAsync(Analysis analysis, SubscriberImportPlan plan)
        {
            if (analysis.Rows.Count == 0 || string.IsNullOrWhiteSpace(plan.SourceSystem)) return;
            var sourceIds = analysis.Rows.Select(x => x.SourceId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var existing = new Dictionary<string, SubscriberImportRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in Chunk(sourceIds, 500))
            {
                var records = await _context.SubscriberImportRecords
                    .Where(x => x.Batch.Status == "Applied" && x.Batch.SourceSystem == plan.SourceSystem && chunk.Contains(x.SourceId))
                    .ToListAsync();
                foreach (var record in records) existing[record.SourceId] = record;
            }

            foreach (var row in analysis.Rows)
            {
                if (!existing.TryGetValue(row.SourceId, out var record)) continue;
                if (!string.Equals(record.SourceFingerprint, row.Fingerprint, StringComparison.OrdinalIgnoreCase))
                {
                    Issue(plan, row.Index + 1, row.SourceId, "source_changed", "هذا العميل مستورد سابقاً لكن بياناته المصدر تغيرت؛ أنشئ دفعة مراجعة بدل الكتابة فوقه.");
                    row.WillCreate = false;
                    continue;
                }
                if (record.ClientId == null)
                {
                    Issue(plan, row.Index + 1, row.SourceId, "imported_client_missing", "سجل الاستيراد موجود لكن عميله لم يعد موجوداً؛ التراجع الآمن غير ممكن تلقائياً.");
                    row.WillCreate = false;
                    continue;
                }
                row.WillCreate = false;
                row.AppliedUsername = record.AppliedUsername;
            }

            var usernames = analysis.Rows.Where(x => x.WillCreate)
                .Select(x => x.AppliedUsername).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in Chunk(usernames, 500))
            {
                var clients = await _context.Clients
                    .Where(x => chunk.Contains(x.Username))
                    .Select(x => x.Username)
                    .ToListAsync();
                foreach (var username in clients) taken.Add(username);
            }
            foreach (var row in analysis.Rows.Where(x => x.WillCreate))
            {
                if (taken.Contains(row.AppliedUsername))
                    Issue(plan, row.Index + 1, row.SourceId, "client_exists", "اسم المستخدم موجود مسبقاً في ShamSTC؛ لم يُكتب فوقه.");
            }
        }

        private async Task CheckRadiusAsync(
            List<PreparedRow> rows,
            SubscriberImportPlan plan,
            MySqlConnection connection,
            MySqlTransaction transaction)
        {
            foreach (var row in rows)
            {
                try
                {
                    var exists = connection == null
                        ? await _radius.IdentityExistsAsync(row.AppliedUsername)
                        : await _radius.IdentityExistsInTransactionAsync(connection, transaction, row.AppliedUsername);
                    var otherSpelling = connection == null
                        ? await _radius.HasOtherIdentitySpellingAsync(row.AppliedUsername)
                        : await _radius.HasOtherIdentitySpellingInTransactionAsync(connection, transaction, row.AppliedUsername);
                    var hasActivity = connection == null
                        ? await _radius.HasRadiusActivityAsync(row.AppliedUsername)
                        : await _radius.HasRadiusActivityInTransactionAsync(connection, transaction, row.AppliedUsername);
                    if (exists)
                        Issue(plan, row.Index + 1, row.SourceId, "radius_exists", "هوية RADIUS موجودة مسبقاً؛ أوقف الاستيراد بدل استبدال حساب قائم.");
                    if (otherSpelling)
                        Issue(plan, row.Index + 1, row.SourceId, "radius_identity_conflict", "توجد صيغة RADIUS أخرى تحمل الجزء نفسه من الاسم؛ أوقف الاستيراد حمايةً من خلط هويتين.");
                    if (hasActivity)
                        Issue(plan, row.Index + 1, row.SourceId, "radius_history", "للاسم جلسات سابقة في radacct؛ يحظر الاستيراد حماية تاريخ الاستهلاك.");
                }
                catch (Exception ex)
                {
                    Issue(plan, row.Index + 1, row.SourceId, "radius_unreadable", "تعذّر فحص RADIUS: " + ex.Message);
                }
            }
        }

        public async Task<SubscriberImportResult> ApplyAsync(SubscriberImportDocument document, string batch, string user)
        {
            var initialAnalysis = await AnalyzeInternalAsync(document, batch);
            if (initialAnalysis.Plan.ErrorCount > 0)
                throw new SubscriberImportException(ImportStoppedMessage(initialAnalysis.Plan));

            var hashes = new string[document.Clients.Count];
            var rowsToHash = initialAnalysis.Rows.Where(x => x.WillCreate && !x.IsArchived).ToList();
            await Parallel.ForEachAsync(rowsToHash, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount)
            }, (row, _) =>
            {
                hashes[row.Index] = _passwords.Hash(row.Password);
                return ValueTask.CompletedTask;
            });

            await Gate.WaitAsync();
            SubscriberImportPlan plan = null;
            SubscriberImportResult result = null;
            try
            {
                await _context.Database.OpenConnectionAsync();
                using var transaction = await _context.Database.BeginTransactionAsync();
                var connection = (MySqlConnection)_context.Database.GetDbConnection();
                var dbTransaction = (MySqlTransaction)transaction.GetDbTransaction();
                var lockAcquired = false;
                try
                {
                    await AcquireImportLockAsync(connection, dbTransaction);
                    lockAcquired = true;

                    var analysis = await AnalyzeInternalAsync(document, batch, connection, dbTransaction);
                    plan = analysis.Plan;
                    if (plan.ErrorCount > 0)
                        throw new SubscriberImportException(ImportStoppedMessage(plan));

                    var existingBatch = await _context.SubscriberImportBatches.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Batch == plan.Batch);
                    if (existingBatch?.Status == "Applied" &&
                        string.Equals(existingBatch.SourceHash, plan.SourceHash, StringComparison.OrdinalIgnoreCase))
                    {
                        await transaction.CommitAsync();
                        return await ExistingResultAsync(existingBatch.Batch);
                    }
                    if (plan.WillCreate == 0)
                    {
                        await transaction.CommitAsync();
                        return new SubscriberImportResult { Batch = plan.Batch, SkippedExisting = plan.WillSkip };
                    }

                    var rows = analysis.Rows.Where(x => x.WillCreate).ToList();
                    foreach (var row in rows.Where(x => !x.IsArchived))
                    {
                        if (string.IsNullOrEmpty(hashes[row.Index]))
                            throw new SubscriberImportException("تغيرت حالة الاستيراد أثناء التجهيز؛ أعد المحاولة قبل كتابة أي بيانات.");
                    }

                    var now = DateTime.UtcNow;
                    result = new SubscriberImportResult
                    {
                        Batch = plan.Batch,
                        CreatedClients = rows.Count,
                        CreatedSubscriptions = rows.Count(x => !x.IsArchived),
                        CreatedPlans = plan.NewPlans.Count,
                        CreatedRadiusAccounts = plan.RadiusCreateCount,
                        RejectedRadiusAccounts = plan.RadiusRejectCount,
                        SkippedExisting = plan.WillSkip
                    };

                    // الاستيرادُ دفعةُ آلافٍ بيدٍ واحدةٍ، فاليدُ تُسمَّى مرةً واحدةً
                    // بالاسمِ الذي جاءَ من التوكنِ لا من ملفٍ. من يُجرَّدَ من حسابهِ يبقى
                    // الاسمُ في «CreatedBy» نصّاً والبطاقةُ بلا يدٍ مرقومةٍ — فلا يُنسَبُ
                    // استيرادٌ لإنسانٍ لا دليلَ على وجودِهِ.
                    var importerId = await _context.Users.AsNoTracking()
                        .Where(u => u.Username == user)
                        .Select(u => (int?)u.Id)
                        .FirstOrDefaultAsync();

                    var importBatch = new SubscriberImportBatch
                    {
                        Batch = plan.Batch,
                        Status = "Applied",
                        SourceSystem = Truncate(plan.SourceSystem, 40),
                        SourceHash = plan.SourceHash,
                        RecordCount = rows.Count,
                        CreatedAt = now,
                        CreatedBy = Truncate(user, 80),
                        AppliedAt = now
                    };
                    _context.SubscriberImportBatches.Add(importBatch);

                    var plans = new Dictionary<string, Plan>(StringComparer.OrdinalIgnoreCase);
                    var maxSort = await _context.Plans.Select(x => (int?)x.SortOrder).MaxAsync() ?? 0;
                    foreach (var speed in plan.NewPlans)
                    {
                        var planEntity = new Plan
                        {
                            Name = Truncate($"استيراد {plan.SourceSystem} — {speed}", 150),
                            Speed = speed,
                            Price = 0,
                            DurationDays = 30,
                            Description = "باقة مستوردة للمراجعة؛ السعر صفر والبيع معطّل.",
                            IsActive = false,
                            SortOrder = ++maxSort
                        };
                        _context.Plans.Add(planEntity);
                        plans[speed] = planEntity;
                    }

                    for (var i = 0; i < rows.Count; i++)
                    {
                        var row = rows[i];
                        row.Client = new Client
                        {
                            Username = row.AppliedUsername,
                            Password = row.IsArchived ? null : hashes[row.Index],
                            FullName = row.Name,
                            Phone = row.Phone,
                            NationalId = row.NationalId,
                            Address = row.Address,
                            Status = row.Status,
                            Notes = $"مستورد من {plan.SourceSystem} — المرجع {row.SourceId}",
                            PaymentStatus = "Pending",
                            VerificationStatus = "Unverified",
                            HasFreeSubscription = false,
                            CreatedAt = now
                        };
                        _context.Clients.Add(row.Client);
                    }
                    await _context.SaveChangesAsync();

                    foreach (var row in rows.Where(x => !x.IsArchived))
                    {
                        row.Subscription = new Subscription
                        {
                            ClientId = row.Client.Id,
                            PlanId = plans[row.NormalizedSpeed].Id,
                            PaidAmount = 0,
                            StartDate = row.ExpireDate.Value.AddDays(-29),
                            // تاريخُ الملفِ يومٌ بلا ساعةٍ، فالمباشرةُ صفرٌ والقطعُ يقعُ
                            // فجراً قبلَ يومِ الانتهاءِ المرسومِ على البطاقةِ بيومٍ.
                            EndDate = SubscriptionService.AtNoon(row.ExpireDate.Value),
                            IsActive = row.AccessAllowed,
                            Status = row.Status,
                            // البطاقةُ الموردةُ وُلِدَت في هذه الجلسةِ بيدِ مستوردِها،
                            // فتُوسَمُ بها كبطاقةٍ فُعّلتْ من الشاشةِ لا أقلّ.
                            ActivatedByUserId = importerId
                        };
                        _context.Subscriptions.Add(row.Subscription);
                    }
                    await _context.SaveChangesAsync();

                    var importedClientIds = rows.Select(x => x.Client.Id).ToList();
                    var importedSubscriptionIds = rows.Where(x => !x.IsArchived).Select(x => x.Subscription.Id).ToList();
                    var importedPlanIds = plan.NewPlans.Select(x => plans[x].Id).ToList();
                    var storedClients = await _context.Clients.AsNoTracking()
                        .Where(x => importedClientIds.Contains(x.Id)).ToListAsync();
                    var storedSubscriptions = await _context.Subscriptions.AsNoTracking()
                        .Where(x => importedSubscriptionIds.Contains(x.Id)).ToListAsync();
                    var storedPlans = await _context.Plans.AsNoTracking()
                        .Where(x => importedPlanIds.Contains(x.Id)).ToListAsync();
                    var clientSnapshotHashes = storedClients.ToDictionary(x => x.Id, x => FingerprintEntity(x));
                    var subscriptionSnapshotHashes = storedSubscriptions.ToDictionary(x => x.Id, x => FingerprintEntity(x));
                    var planSnapshotHashes = storedPlans.ToDictionary(x => x.Id, x => FingerprintEntity(x));

                    var records = new List<SubscriberImportRecord>(rows.Count);
                    var appliedUsernames = rows.Where(x => !x.IsArchived)
                        .Select(x => x.AppliedUsername)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var row in rows)
                    {
                        string radiusHash = null;
                        if (!row.IsArchived)
                        {
                            if (await _radius.IdentityExistsInTransactionAsync(connection, dbTransaction, row.AppliedUsername))
                                throw new SubscriberImportException($"هوية RADIUS ظهرت أثناء التطبيق: {row.AppliedUsername}");
                            var spellings = await RadiusService.GetIdentitySpellingsInTransactionAsync(
                                connection, dbTransaction, row.AppliedUsername);
                            if (spellings.Any(name => !string.Equals(name, row.AppliedUsername, StringComparison.OrdinalIgnoreCase) &&
                                                     !appliedUsernames.Contains(name)))
                                throw new SubscriberImportException($"ظهرت صيغة RADIUS متعارضة أثناء التطبيق: {row.AppliedUsername}");
                            if (await _radius.HasRadiusActivityInTransactionAsync(connection, dbTransaction, row.AppliedUsername))
                                throw new SubscriberImportException($"ظهر استخدام RADIUS أثناء التطبيق: {row.AppliedUsername}");
                            await _radius.CreateUserInTransactionAsync(
                                connection, dbTransaction, row.AppliedUsername, row.Password,
                                row.NormalizedSpeed, row.ExpireDate, row.MaxSimUse, row.AccessAllowed);
                            radiusHash = await _radius.FingerprintIdentityInTransactionAsync(
                                connection, dbTransaction, row.AppliedUsername);
                        }

                        records.Add(new SubscriberImportRecord
                        {
                            BatchId = importBatch.Id,
                            SourceId = row.SourceId,
                            SourceUsername = row.SourceUsername,
                            AppliedUsername = row.AppliedUsername,
                            ClientId = row.Client.Id,
                            PlanId = row.IsArchived ? null : plans[row.NormalizedSpeed].Id,
                            SubscriptionId = row.IsArchived ? null : row.Subscription.Id,
                            SourceActive = row.Source.SourceActive,
                            SourceStopped = row.Source.SourceStopped,
                            SourceExpired = row.Source.SourceExpired,
                            AccessAllowed = row.AccessAllowed,
                            Status = row.Status,
                            ExpireDate = row.ExpireDate,
                            RawSpeed = row.RawSpeed,
                            NormalizedSpeed = row.NormalizedSpeed,
                            Profile = row.Source.Profile,
                            Category = row.Source.Category,
                            MaxSimUse = row.Source.MaxSimUse,
                            NoStopAccount = row.Source.NoStopAccount,
                            LegacyBalance = row.Balance,
                            DueAmount = row.DueAmount,
                            BalanceRaw = row.Source.BalanceRaw,
                            DueRaw = row.Source.DueRaw,
                            Currency = row.Currency,
                            NationalIdRaw = row.Source.NationalIdRaw,
                            AddressRaw = row.Source.AddressRaw,
                            ArchivedAt = row.ArchivedAt,
                            SourceRow = row.Source.SourceRow,
                            MatchMethod = row.Source.MatchMethod,
                            SourceMetadataJson = row.MetadataJson,
                            SourceFingerprint = row.Fingerprint,
                            RadiusCreated = !row.IsArchived,
                            RadiusSnapshotHash = radiusHash,
                            ClientSnapshotHash = clientSnapshotHashes[row.Client.Id],
                            SubscriptionSnapshotHash = row.IsArchived ? null : subscriptionSnapshotHashes[row.Subscription.Id],
                            PlanSnapshotHash = row.IsArchived ? null : planSnapshotHashes[plans[row.NormalizedSpeed].Id],
                            CreatedAt = now
                        });
                    }
                    _context.SubscriberImportRecords.AddRange(records);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
                finally
                {
                    if (lockAcquired) await ReleaseImportLockAsync(connection);
                }

                await AuditAfterCommitAsync("SubscriberImport", 0,
                    $"batch={plan.Batch} clients={result.CreatedClients} subscriptions={result.CreatedSubscriptions} " +
                    $"plans={result.CreatedPlans} radius={result.CreatedRadiusAccounts} rejected={result.RejectedRadiusAccounts} " +
                    $"skipped={result.SkippedExisting} by={user}");
                return result;
            }
            finally
            {
                Gate.Release();
            }
        }

        public async Task<SubscriberImportResult> UndoAsync(string batch, string user)
        {
            batch = (batch ?? "").Trim();
            if (!BatchPattern.IsMatch(batch))
                throw new SubscriberImportException("اسم الدفعة غير صالح.");

            await Gate.WaitAsync();
            try
            {
                await _context.Database.OpenConnectionAsync();
                using var transaction = await _context.Database.BeginTransactionAsync();
                var connection = (MySqlConnection)_context.Database.GetDbConnection();
                var dbTransaction = (MySqlTransaction)transaction.GetDbTransaction();
                var lockAcquired = false;
                try
                {
                    await AcquireImportLockAsync(connection, dbTransaction);
                    lockAcquired = true;

                    var importBatch = await _context.SubscriberImportBatches
                        .FromSqlInterpolated($"SELECT * FROM SubscriberImportBatches WHERE Batch = {batch} LIMIT 1 FOR UPDATE")
                        .SingleOrDefaultAsync();
                    if (importBatch == null)
                        throw new SubscriberImportException("لا توجد دفعة بهذا الاسم.");
                    if (importBatch.Status == "Undone")
                    {
                        await transaction.CommitAsync();
                        return new SubscriberImportResult { Batch = batch };
                    }

                    var records = await _context.SubscriberImportRecords
                        .FromSqlInterpolated($"SELECT * FROM SubscriberImportRecords WHERE BatchId = {importBatch.Id} ORDER BY Id FOR UPDATE")
                        .ToListAsync();
                    if (records.Count == 0)
                        throw new SubscriberImportException("الدفعة بلا سجلات صفوف؛ أوقف التراجع بدل حذف بيانات غير محددة.");

                    var clientIds = records.Where(x => x.ClientId.HasValue).Select(x => x.ClientId.Value).Distinct().ToList();
                    var subscriptionIds = records.Where(x => x.SubscriptionId.HasValue).Select(x => x.SubscriptionId.Value).Distinct().ToList();
                    var planIds = records.Where(x => x.PlanId.HasValue).Select(x => x.PlanId.Value).Distinct().ToList();

                    await LockRowsAsync(connection, dbTransaction, "Clients", clientIds);
                    await LockRowsAsync(connection, dbTransaction, "Plans", planIds);
                    await LockRowsAsync(connection, dbTransaction, "Subscriptions", subscriptionIds);

                    await EnsureNoReferencesAsync(connection, dbTransaction, "Clients", clientIds,
                        ("Subscriptions", "ClientId", subscriptionIds));
                    await EnsureNoReferencesAsync(connection, dbTransaction, "Plans", planIds,
                        ("Subscriptions", "PlanId", subscriptionIds));
                    await EnsureNoReferencesAsync(connection, dbTransaction, "Subscriptions", subscriptionIds, null);

                    var clients = await _context.Clients.AsNoTracking()
                        .Where(x => clientIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
                    var subscriptions = await _context.Subscriptions.AsNoTracking()
                        .Where(x => subscriptionIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
                    var plans = await _context.Plans.AsNoTracking()
                        .Where(x => planIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);

                    foreach (var record in records)
                    {
                        if (record.ClientId == null || !clients.TryGetValue(record.ClientId.Value, out var client) ||
                            !string.Equals(FingerprintEntity(client), record.ClientSnapshotHash, StringComparison.OrdinalIgnoreCase))
                            throw new SubscriberImportException($"العميل {record.SourceId} حُذف أو تغير بعد الاستيراد؛ التراجع موقوف.");
                        if (!record.RadiusCreated && record.SubscriptionId == null) continue;
                        if (record.PlanId == null || !plans.TryGetValue(record.PlanId.Value, out var plan) ||
                            !string.Equals(FingerprintEntity(plan), record.PlanSnapshotHash, StringComparison.OrdinalIgnoreCase))
                            throw new SubscriberImportException($"باقة العميل {record.SourceId} حُذفت أو تغيرت بعد الاستيراد؛ التراجع موقوف.");
                        if (record.SubscriptionId == null || !subscriptions.TryGetValue(record.SubscriptionId.Value, out var subscription) ||
                            !string.Equals(FingerprintEntity(subscription), record.SubscriptionSnapshotHash, StringComparison.OrdinalIgnoreCase))
                            throw new SubscriberImportException($"اشتراك العميل {record.SourceId} حُذف أو تغير بعد الاستيراد؛ التراجع موقوف.");
                        if (record.RadiusCreated)
                        {
                            if (await _radius.HasRadiusActivityInTransactionAsync(connection, dbTransaction, record.AppliedUsername))
                                throw new SubscriberImportException($"حساب RADIUS للعميل {record.SourceId} استُخدم بعد الاستيراد؛ التراجع موقوف.");
                            var currentHash = await _radius.FingerprintIdentityInTransactionAsync(
                                connection, dbTransaction, record.AppliedUsername);
                            if (!string.Equals(currentHash, record.RadiusSnapshotHash, StringComparison.OrdinalIgnoreCase))
                                throw new SubscriberImportException($"خصائص RADIUS للعميل {record.SourceId} تغيرت بعد الاستيراد؛ التراجع موقوف.");
                        }
                    }

                    foreach (var record in records.Where(x => x.RadiusCreated))
                        await _radius.DeleteUserInTransactionAsync(connection, dbTransaction, record.AppliedUsername);

                    _context.SubscriberImportRecords.RemoveRange(records);
                    _context.Subscriptions.RemoveRange(subscriptions.Values);
                    _context.Clients.RemoveRange(clients.Values);
                    _context.Plans.RemoveRange(plans.Values);
                    importBatch.Status = "Undone";
                    importBatch.UndoneAt = DateTime.UtcNow;
                    importBatch.UndoneBy = Truncate(user, 80);
                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    var result = new SubscriberImportResult
                    {
                        Batch = batch,
                        DeletedClients = clients.Count,
                        DeletedSubscriptions = subscriptions.Count,
                        DeletedPlans = plans.Count,
                        DeletedRadiusAccounts = records.Count(x => x.RadiusCreated)
                    };
                    await AuditAfterCommitAsync("SubscriberImportUndo", importBatch.Id,
                        $"batch={batch} clients={result.DeletedClients} subscriptions={result.DeletedSubscriptions} " +
                        $"plans={result.DeletedPlans} radius={result.DeletedRadiusAccounts} by={user}");
                    return result;
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
                finally
                {
                    if (lockAcquired) await ReleaseImportLockAsync(connection);
                }
            }
            finally
            {
                Gate.Release();
            }
        }

        public async Task<List<SubscriberImportBatchSummary>> GetBatchesAsync()
        {
            return await _context.SubscriberImportBatches.AsNoTracking()
                .OrderByDescending(x => x.CreatedAt).Take(50)
                .Select(x => new SubscriberImportBatchSummary
                {
                    Batch = x.Batch,
                    Status = x.Status,
                    SourceSystem = x.SourceSystem,
                    SourceHash = x.SourceHash,
                    RecordCount = x.RecordCount,
                    CreatedAt = x.CreatedAt,
                    CreatedBy = x.CreatedBy,
                    AppliedAt = x.AppliedAt,
                    UndoneAt = x.UndoneAt,
                    UndoneBy = x.UndoneBy
                }).ToListAsync();
        }

        /// <summary>اللوحةُ أحاديةُ العملةِ: لا خانةَ عملةٍ في الفاتورةِ ولا في الإعدادات.</summary>
        private const string PanelCurrency = "SYP";

        /// <summary>
        /// قراءةُ حالةِ اللوحةِ بصيغةِ صفوفِ الاستيرادِ نفسِها — لا عميلٌ يُلمَسُ ولا سطرٌ
        /// يُكتَب: المُخرِجُ يبني من هذه الصفوفِ csv أو xlsx، والملفُ الخارجُ يقرؤهُ
        /// <c>SubscriberImportTabularParser</c> بلا طبقةِ ترجمةٍ وسيطة.
        ///
        /// ثلاثُ قراراتٍ تحكمُ الأعمدة:
        /// 1. **لا كلمةَ مرورَ في التصديرِ.** اللوحةُ تخزُنُ bcrypt لا النصَّ، فعمودُ المرورِ
        ///    يبقى فارغاً: لا يُرسَلُ hashٌ لا يُنفِّذُ دخولاً ويُظَنُّ أنَّه السرّ، ولا يُقرَأُ
        ///    نصُّ RADIUSِ ليحملَهُ بريدٌ خارجيٌّ أو قرصٌ مُشترَك.
        /// 2. **المالُ من واقعِ الفواتيرِ لا من الذاكرة.** الاستحقاقُ مجموعُ الفواتيرِ
        ///    غيرِ المدفوعةِ — تعريفُ تقريرِ الأبراجِ نفسِه، فلا رقمينِ للدينِ في النظامِ.
        ///    والرصيدُ ما حملَهُ آخرُ استيرادٍ لهذا العميلِ، فإن لم يُستورَدُ قطُّ فصفراً
        ///    حقيقيّاً لا قيمةً مختلَعة.
        /// 3. **سقفُ الملفِ سقفُ دفعةٍ.** ملفٌّ لا يدخلُ كلُّهُ في دفعةٍ واحدةٍ نصفُ عملٍ،
        ///    فيُرفَضُ قبلَ البناءِ وتُطلَبُ تصفيةٌ أضيق، لا يُقطَعُ صامتاً ويُسلَّمُ على أنهُ كامل.
        /// 4. **البروفايلُ لا يُختلَعُ.** لا بروفايلَ للمشترِكِ في اللوحةِ: «Client» لا يحملُ عمودَ
        ///    profile، و«RadiusUsers.Profile» لا يقرؤهُ شيءٌ ولا يُملَأُ إلا من ملفِ استيرادٍ، واسمُ
        ///    الباقةِ تسميةٌ محاسبيةٌ تحتملُ الفراغَ والعربيةَ بينما «profile» معرّفٌ بلا فراغٍ عندَ
        ///    الراوترِ — فملؤُ العمودِ من أيِّها ادعاءٌ، ويخرجُ فارغاً ومقيساً في اختبارِ اللوحةِ.
        ///
        /// وليكنِ الملفُّ على قدرتِهِ: هو للمقارنةِ والنقلِ لا لإعادةِ الاستيرادِ كما هو، لأنَّ
        /// عمودَ المرورِ فارغٌ بحكمِ القرارِ الأولِ وصفوفُ اللوحةِ موجودةٌ أصلاً، فتُرفَضُ كلُّ
        /// صفوفِهِ موانعَ عندَ معاينةِ إعادةِ الإدخالِ ولا يقرؤهُ المحلِّلُ عيبَ صيغةٍ واحد.
        /// </summary>
        public async Task<List<SubscriberImportRow>> ExportRowsAsync(string batch, string status)
        {
            var batchName = (batch ?? "").Trim();
            var wanted = (status ?? "").Trim();

            var clients = _context.Clients.AsNoTracking().Where(c => c.MergedIntoId == null);
            if (!string.IsNullOrEmpty(batchName))
            {
                var imported = await _context.SubscriberImportRecords.AsNoTracking()
                    .Where(r => r.Batch.Batch == batchName && r.ClientId != null)
                    .Select(r => r.ClientId.Value).Distinct().ToListAsync();
                clients = clients.Where(c => imported.Contains(c.Id));
            }
            if (!string.IsNullOrEmpty(wanted) && !wanted.Equals("all", StringComparison.OrdinalIgnoreCase))
                clients = clients.Where(c => c.Status == wanted);

            var total = await clients.CountAsync();
            if (total == 0)
                throw new SubscriberImportException("لا عملاء مطابقون للتصفية؛ لم يُبنَ ملف.");
            if (total > MaxRows)
                throw new SubscriberImportException(
                    $"التصديرُ يطابق {total} صفاً والسقف {MaxRows}: الملفُّ دفعةٌ واحدةٌ، فصفِّ بالحالة أو بالدفعة.");

            var live = await clients.OrderBy(c => c.Id).Take(MaxRows).Select(c => new
            {
                c.Id, c.Username, c.FullName, c.Phone, c.NationalId, c.Address, c.Status, c.ClientType, c.FreeSpeed,
                sub = c.Subscriptions.OrderByDescending(s => s.EndDate)
                    .Select(s => new { s.EndDate, s.IsActive, Speed = s.Plan.Speed }).FirstOrDefault(),
                due = c.Invoices.Where(i => !i.IsPaid).Sum(i => (decimal?)i.Total) ?? 0m
            }).ToListAsync();

            var wallet = await LegacyWalletsAsync(live.Select(x => x.Id).ToList());

            var now = DateTime.Now;
            var rows = new List<SubscriberImportRow>(live.Count);
            for (var i = 0; i < live.Count; i++)
            {
                var c = live[i];
                var mapped = SubscriberImportTabularParser.MapStatus(c.Status);
                wallet.TryGetValue(c.Id, out var legacy);
                rows.Add(new SubscriberImportRow
                {
                    PortalId = c.Id.ToString(CultureInfo.InvariantCulture),
                    Username = c.Username,
                    Name = c.FullName,
                    Phone = c.Phone,
                    Password = "",
                    Rate = c.sub?.Speed ?? c.FreeSpeed,
                    ExpireDate = c.sub == null ? null : c.sub.EndDate.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    Status = mapped,
                    SourceActive = mapped == "Active" && c.sub?.IsActive == true,
                    SourceStopped = mapped == "Suspended",
                    SourceExpired = mapped == "Expired" || c.sub != null && c.sub.EndDate < now,
                    AccessAllowed = c.sub?.IsActive ?? false,
                    Balance = legacy.balance,
                    DueAmount = c.due,
                    Currency = PanelCurrency,
                    NationalIdRaw = c.NationalId,
                    AddressRaw = c.Address,
                    Category = c.ClientType,
                    ArchivedAt = legacy.archivedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    MatchMethod = "panel-export",
                    SourceRow = i + 2
                });
            }
            return rows;
        }

        /// <summary>
        /// آخرُ ما استوردَهُ النظامُ عن كلِّ عميلٍ: الرصيدُ القديمُ وتاريخُ الأرشفةِ لا يُختَرَعانِ
        /// إن لم يكونا في الملفِ المصدر، والصفُّ الأحدثُ (Id الأكبر) هو المرجعُ لا أولُ سطرٍ يُصادَف.
        /// </summary>
        private async Task<Dictionary<int, (decimal balance, DateTime? archivedAt)>> LegacyWalletsAsync(List<int> clientIds)
        {
            var found = new Dictionary<int, (decimal, DateTime?)>();
            foreach (var chunk in Chunk(clientIds, 500))
            {
                var records = await _context.SubscriberImportRecords.AsNoTracking()
                    .Where(r => r.ClientId != null && chunk.Contains(r.ClientId.Value))
                    .OrderByDescending(r => r.Id)
                    .Select(r => new { r.ClientId, r.LegacyBalance, r.ArchivedAt })
                    .ToListAsync();
                foreach (var record in records)
                {
                    if (record.ClientId == null || found.ContainsKey(record.ClientId.Value)) continue;
                    found[record.ClientId.Value] = (record.LegacyBalance, record.ArchivedAt);
                }
            }
            return found;
        }

        private async Task AuditAfterCommitAsync(string action, int entityId, string details)
        {
            try
            {
                await _audit.Log(action, "SubscriberImportBatch", entityId, details);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscriber import audit failed after commit: {Action}", action);
            }
        }

        private async Task<SubscriberImportResult> ExistingResultAsync(string batch)
        {
            var records = await _context.SubscriberImportRecords
                .Where(x => x.Batch.Batch == batch && x.Batch.Status == "Applied")
                .ToListAsync();
            return new SubscriberImportResult
            {
                Batch = batch,
                AlreadyApplied = true,
                SkippedExisting = records.Count,
                CreatedRadiusAccounts = 0,
                RejectedRadiusAccounts = 0
            };
        }

        private static async Task AcquireImportLockAsync(MySqlConnection connection, MySqlTransaction transaction)
        {
            await using var command = new MySqlCommand("SELECT GET_LOCK(@name, 30)", connection, transaction);
            command.Parameters.AddWithValue("@name", ImportLockName);
            if (Convert.ToInt32(await command.ExecuteScalarAsync() ?? 0) != 1)
                throw new SubscriberImportException("عملية استيراد أخرى تعمل الآن؛ أعد المحاولة بعد اكتمالها.");
        }

        private async Task ReleaseImportLockAsync(MySqlConnection connection)
        {
            if (connection.State != System.Data.ConnectionState.Open) return;
            try
            {
                await using var command = new MySqlCommand("SELECT RELEASE_LOCK(@name)", connection);
                command.Parameters.AddWithValue("@name", ImportLockName);
                await command.ExecuteScalarAsync();
            }
            catch (MySqlException ex)
            {
                // قفلٌ لم يُطلَقْ يُقفِلُ الاستيرادَ التاليَ حتى تنتهيَ مهلتُهُ: صمتٌ
                // هنا يعني «لا شيءَ يحدثُ» بينما الانتظارُ هو ما يحدثُ فعلاً.
                _logger.LogWarning(ex,
                    "Subscriber import: تعذَّرَ تحريرُ قفلِ الاستيرادِ — قد يبقى مقفولاً حتى انتهاءِ مهلتِهِ (٣٠ ث.).");
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex,
                    "Subscriber import: الاتصالُ أُغلِقَ قبلَ تحريرِ القفلِ — MySQL يُحرِّرُهُ بانقطاعِ الجلسةِ.");
            }
        }

        private static async Task LockRowsAsync(
            MySqlConnection connection, MySqlTransaction transaction, string table, List<int> ids)
        {
            if (ids.Count == 0) return;
            await using var command = new MySqlCommand(
                $"SELECT Id FROM {QuoteIdentifier(table)} WHERE Id IN ({string.Join(',', ids)}) ORDER BY Id FOR UPDATE",
                connection, transaction);
            var count = 0;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) count++;
            if (count != ids.Count)
                throw new SubscriberImportException($"بعض صفوف {table} الخاصة بالدفعة حُذفت؛ التراجع موقوف.");
        }

        private async Task EnsureNoReferencesAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string targetTable,
            List<int> ids,
            (string Table, string Column, List<int> ExcludeIds)? exclusion)
        {
            if (ids.Count == 0) return;
            await using var metadata = new MySqlCommand(
                "SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE " +
                "WHERE REFERENCED_TABLE_SCHEMA = DATABASE() AND REFERENCED_TABLE_NAME = @target " +
                "ORDER BY TABLE_NAME, COLUMN_NAME", connection, transaction);
            metadata.Parameters.AddWithValue("@target", targetTable);
            var references = new List<(string Table, string Column)>();
            await using (var reader = await metadata.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var table = reader.GetString(0);
                    var column = reader.GetString(1);
                    if (string.Equals(table, "SubscriberImportRecords", StringComparison.OrdinalIgnoreCase)) continue;
                    references.Add((table, column));
                }
            }

            foreach (var reference in references)
            {
                var table = QuoteIdentifier(reference.Table);
                var column = QuoteIdentifier(reference.Column);
                var sql = $"SELECT 1 FROM {table} WHERE {column} IN ({string.Join(',', ids)})";
                if (exclusion.HasValue &&
                    string.Equals(exclusion.Value.Table, reference.Table, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(exclusion.Value.Column, reference.Column, StringComparison.OrdinalIgnoreCase) &&
                    exclusion.Value.ExcludeIds.Count > 0)
                    sql += $" AND {QuoteIdentifier("Id")} NOT IN ({string.Join(',', exclusion.Value.ExcludeIds)})";
                sql += " LIMIT 1 FOR UPDATE";
                await using var command = new MySqlCommand(sql, connection, transaction);
                if (await command.ExecuteScalarAsync() != null)
                    throw new SubscriberImportException($"توجد مراجع لاحقة من {reference.Table}.{reference.Column} تمنع التراجع الآمن.");
            }
        }

        private static void AssignUsernames(List<PreparedRow> rows, SubscriberImportPlan plan)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows.Where(x => !x.IsArchived))
            {
                if (!string.IsNullOrWhiteSpace(row.AppliedUsername) && !used.Add(row.AppliedUsername))
                    Issue(plan, row.Index + 1, row.SourceId, "duplicate_username", "اسم المستخدم مكرر داخل الملف.");
            }
            foreach (var row in rows.Where(x => x.IsArchived))
            {
                if (!string.IsNullOrWhiteSpace(row.AppliedUsername) && used.Add(row.AppliedUsername)) continue;
                var sourcePart = new string((row.SourceId ?? "").Where(char.IsAsciiLetterOrDigit).ToArray());
                if (string.IsNullOrEmpty(sourcePart)) sourcePart = "client";
                var candidate = $"archive.{sourcePart}";
                if (candidate.Length > 64) candidate = candidate[..64];
                var suffix = 2;
                while (used.Contains(candidate))
                {
                    var tail = "~" + suffix.ToString(CultureInfo.InvariantCulture);
                    candidate = $"archive.{sourcePart}";
                    if (candidate.Length + tail.Length > 64) candidate = candidate[..(64 - tail.Length)];
                    candidate += tail;
                    suffix++;
                }
                row.AppliedUsername = candidate;
                row.SyntheticUsername = true;
                used.Add(candidate);
                Issue(plan, row.Index + 1, row.SourceId, "archived_username", "اسم المستخدم الأرشيفي تعارض مع حساب آخر؛ أُنشئ اسم فريد وحُفظ الاسم الأصلي في سجل الاستيراد.", "Warning");
            }
        }

        private static string Fingerprint(PreparedRow row)
        {
            return HashParts(
                row.SourceId, row.SourceUsername, row.Name, row.Phone, row.Password,
                row.IsArchived ? "1" : "0", row.Source.Status, row.Source.AccessAllowed ? "1" : "0",
                row.ExpireDate?.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                row.ArchivedAt?.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                row.RawSpeed, row.NormalizedSpeed, row.Source.Profile, row.Source.Category,
                row.Source.MaxSimUse, row.Source.NoStopAccount ? "1" : "0",
                Inv(row.Balance), Inv(row.DueAmount), row.Source.BalanceRaw, row.Source.DueRaw,
                row.Currency, row.NationalId, row.Address, row.Source.NationalIdRaw, row.Source.AddressRaw,
                row.Source.SourceActive ? "1" : "0", row.Source.SourceStopped ? "1" : "0",
                row.Source.SourceExpired ? "1" : "0", row.Source.SourceRow.ToString(CultureInfo.InvariantCulture),
                row.Source.MatchMethod, row.MetadataJson);
        }

        private string FingerprintEntity(object entity)
        {
            var entityType = _context.Model.FindEntityType(entity.GetType())
                ?? throw new InvalidOperationException("نوع الكيان غير مسجل في نموذج قاعدة البيانات.");
            var parts = new List<string>();
            foreach (var property in entityType.GetProperties().OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                var value = property.PropertyInfo?.GetValue(entity);
                parts.Add(property.Name);
                parts.Add(value switch
                {
                    null => "",
                    DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
                    DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
                    decimal number => number.ToString(CultureInfo.InvariantCulture),
                    double number => number.ToString("R", CultureInfo.InvariantCulture),
                    float number => number.ToString("R", CultureInfo.InvariantCulture),
                    bool flag => flag ? "1" : "0",
                    byte[] bytes => Convert.ToHexString(bytes),
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString()
                });
            }
            return HashParts(parts.ToArray());
        }

        private static string SanitizeMetadata(List<SubscriberSourceObservation> observations)
        {
            var node = JsonSerializer.SerializeToNode(observations ?? new List<SubscriberSourceObservation>());
            return SanitizeNode(node)?.ToJsonString() ?? "[]";
        }

        private static JsonNode SanitizeNode(JsonNode node)
        {
            if (node is JsonObject obj)
            {
                var clean = new JsonObject();
                foreach (var item in obj)
                {
                    if (IsSensitiveKey(item.Key)) continue;
                    clean[item.Key] = SanitizeNode(item.Value);
                }
                return clean;
            }
            if (node is JsonArray array)
            {
                var clean = new JsonArray();
                foreach (var item in array) clean.Add(SanitizeNode(item));
                return clean;
            }
            if (node is JsonValue value && value.TryGetValue<string>(out var text))
                return JsonValue.Create(SanitizeText(text));
            return node?.DeepClone();
        }

        private static string SanitizeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (SecretAssignmentPattern.IsMatch(text) || UriUserInfoPattern.IsMatch(text)) return "[REDACTED]";
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo))
            {
                var builder = new UriBuilder(uri) { UserName = "", Password = "" };
                return builder.Uri.ToString();
            }
            return text;
        }

        private static bool IsSensitiveKey(string key)
        {
            var normalized = new string((key ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return normalized.Contains("password") || normalized.Contains("passwd") || normalized.Contains("pwd") ||
                   normalized.Contains("pass") || normalized.Contains("secret") || normalized.Contains("token") ||
                   normalized.Contains("credential") || normalized.Contains("apikey") || normalized.Contains("privatekey");
        }

        private static string NormalizeSourceStatus(string status)
        {
            if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase)) return "Active";
            if (string.Equals(status, "Suspended", StringComparison.OrdinalIgnoreCase)) return "Suspended";
            if (string.Equals(status, "Expired", StringComparison.OrdinalIgnoreCase)) return "Expired";
            if (string.Equals(status, "Archived", StringComparison.OrdinalIgnoreCase)) return "Archived";
            return null;
        }

        private static bool IsArchivedStatus(string status, string archivedAt) =>
            string.Equals(status, "Archived", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(archivedAt);

        private static DateTime? ParseDate(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return DateTime.TryParseExact(value.Trim(), DateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed) ? parsed : null;
        }

        private static string CleanPlaceholder(string value)
        {
            var clean = (value ?? "").Trim();
            return clean is "" or "-" or "--" or "—" or "–" || string.Equals(clean, "null", StringComparison.OrdinalIgnoreCase)
                || string.Equals(clean, "n/a", StringComparison.OrdinalIgnoreCase) ? null : clean;
        }

        private static bool IsMoneyInRange(decimal value) => value >= -MaxMoney && value <= MaxMoney;

        private static bool IsHighlyAsymmetric(string speed)
        {
            var parts = speed.Split('/');
            if (parts.Length != 2) return false;
            if (!decimal.TryParse(parts[0].TrimEnd('M', 'm', 'k', 'K'), NumberStyles.Number, CultureInfo.InvariantCulture, out var up) ||
                !decimal.TryParse(parts[1].TrimEnd('M', 'm', 'k', 'K'), NumberStyles.Number, CultureInfo.InvariantCulture, out var down)) return false;
            var upMbps = parts[0].EndsWith('k') || parts[0].EndsWith('K') ? up / 1000m : up;
            var downMbps = parts[1].EndsWith('k') || parts[1].EndsWith('K') ? down / 1000m : down;
            return upMbps > 0 && downMbps > 0 && Math.Max(upMbps, downMbps) / Math.Min(upMbps, downMbps) >= 10m;
        }

        private static string ImportStoppedMessage(SubscriberImportPlan plan)
        {
            var first = plan.Issues.Where(x => x.Severity == "Error").Take(15)
                .Select(x => (x.Row > 0 ? $"سطر {x.Row}: " : "") + x.Message);
            return $"الاستيراد موقوف: {plan.ErrorCount} خطأ. " + string.Join(" | ", first);
        }

        private static void Issue(SubscriberImportPlan plan, int row, string sourceId, string code, string message, string severity = "Error") =>
            plan.Issues.Add(new SubscriberImportIssue
            {
                Row = row,
                SourceId = sourceId,
                Severity = severity,
                Code = code,
                Message = message
            });

        private static string HashParts(params string[] parts)
        {
            var hash = new StringBuilder();
            foreach (var part in parts) hash.Append((part?.Length ?? 0)).Append(':').Append(part).Append('|');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash.ToString())));
        }

        private static string Inv(decimal value) => value.ToString(CultureInfo.InvariantCulture);
        private static string Truncate(string value, int max) => string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
        private static string QuoteIdentifier(string value) => "`" + value.Replace("`", "``") + "`";

        private static IEnumerable<List<T>> Chunk<T>(List<T> items, int size)
        {
            for (var i = 0; i < items.Count; i += size)
                yield return items.GetRange(i, Math.Min(size, items.Count - i));
        }
    }
}
