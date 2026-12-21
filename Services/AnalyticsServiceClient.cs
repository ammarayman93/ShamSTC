using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>
    /// إعدادُ الجسر إلى خدمة التحليلات المصاحبة (Python/FastAPI).
    ///
    /// Enabled=false افتراضياً عمداً: المنصةُ تعملُ وتُحصي بلا أيّ sidecar، وتفعيلُها
    /// قرارُ بنيةٍ تحتية لا قرارُ مستخدم. لا شيءَ يُسأل من اللوحة إن لم تُفعَّل.
    ///
    /// التوكنُ من البيئة وحدها ولا خانةَ له هنا: سرٌّ في appsettings داخل git يساوي
    /// سرّاً منشوراً، وهذه الخدمةُ تقرأ القاعدةَ نفسها التي يقرأها التطبيق.
    /// </summary>
    public class AnalyticsServiceOptions
    {
        public const string TokenEnvVar = "ANALYTICS_INTERNAL_TOKEN";

        public bool Enabled { get; set; } = false;

        /// <summary>عنوانُ الشبكة الداخلية فقط — لا يُمرَّر إليه توكنُ المتصفّح.</summary>
        public string BaseUrl { get; set; } = "http://127.0.0.1:8000";

        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>لا يُخزَّن ولا يُطبع: يُقرَأ عند الطلب حتى لا يبقى في الذاكرة أطول من الحاجة.</summary>
        public static string TokenFromEnvironment() =>
            (Environment.GetEnvironmentVariable(TokenEnvVar) ?? string.Empty).Trim();
    }

    /// <summary>
    /// ردُّ الجسر. الأرقامُ لا تُمثَّل كياناتٍ في .NET: الحصرُ والإحصاءُ ملكُ pandas،
    /// وإعادةُ رسمِهما أصنافاً هنا تعني نسخةً ثانية قد تختلف عن الأولى بصمت.
    /// </summary>
    public class AnalyticsServiceReply
    {
        public bool Ok { get; set; }
        public int Status { get; set; }
        public string Message { get; set; }
        public JsonElement? Data { get; set; }
        public JsonElement? Meta { get; set; }

        public static AnalyticsServiceReply Fail(int status, string message) =>
            new AnalyticsServiceReply { Ok = false, Status = status, Message = message };
    }

    /// <summary>
    /// عميلُ خدمة التحليلات المصاحبة.
    ///
    /// الجهةُ الوحيدة التي تتكلّم مع الـ sidecar هي طبقةُ التطبيق، والمتصفّحُ لا يعرف
    /// عنوانها ولا توكنها: البوابةُ التي تعرف «من المتصل وما يملك» تبقى ASP.NET،
    /// وهذا العميلُ يترجم نطاقَ الموظّف إلى بارامتراتٍ لا إلى ثقةٍ عمياء.
    /// </summary>
    public class AnalyticsServiceClient
    {
        private readonly HttpClient _http;
        private readonly AnalyticsServiceOptions _options;

        public AnalyticsServiceClient(HttpClient http, IOptions<AnalyticsServiceOptions> options)
        {
            _http = http;
            _options = options.Value;
        }

        public bool Enabled => _options.Enabled;
        public string BaseUrl => _options.BaseUrl;

        /// <summary>
        /// سببٌ عربيٌّ واحد قبل أي رحلة: لماذا لا توجد أرقام — لا صمتٌ يُقرأ «لا استهلاك».
        ///
        /// الحالةُ الأولى قرارٌ إداريٌّ لا عطلٌ، فأن تُسمَّى «معطّلة» بلا مفتاحٍ ولا بديلٍ
        /// يجعلُ المحاسبَ يفتحَ تذكرةً على لوحةٍ تعملُ كما صُمِّمَت؛ لذلك يُذكرُ اسمُ المفتاحِ
        /// في القاعدةِ واسمُ الموصِلِ في البيئةِ معاً، ويُقالُ صراحةً إنَّ رفعَهُ نافذةٌ لا زرٌّ.
        /// </summary>
        public string Readiness()
        {
            if (!_options.Enabled)
                return "مطفوءةٌ بإعدادِ المالكِ لا بعطلٍ: Analytics:Service:Enabled=false "
                    + "(البيئة: ANALYTICS_SERVICE_ENABLED). المنصةُ تُحصي بلا الطبقةِ المصاحبةِ، "
                    + "وهذا السببُ يردُ مكانَ أيِّ رقمٍ منها؛ تُفعَّلُ بـANALYTICS_SERVICE_ENABLED=true "
                    + "مع ANALYTICS_INTERNAL_TOKEN لا يقلُّ عن 32 محرفاً — قرارُ بنيةٍ يحتاجُ نافذةً "
                    + "وقياساً، لا زراً في الشاشةِ.";
            if (string.IsNullOrEmpty(AnalyticsServiceOptions.TokenFromEnvironment()))
                return $"مفعولةٌ (ANALYTICS_SERVICE_ENABLED=true) لكن التوكنُ الداخليُّ غيرُ مضبوطٍ في "
                    + $"البيئة ({AnalyticsServiceOptions.TokenEnvVar}) — فلا سؤالَ يُرسَلُ إلى {_options.BaseUrl}.";
            return null;
        }

        public Task<AnalyticsServiceReply> HealthAsync(CancellationToken ct) =>
            SendAsync("health", new List<KeyValuePair<string, string>>(), ct);

        public Task<AnalyticsServiceReply> HourlyAsync(DateTime from, DateTime to, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct) =>
            UsageAsync("v1/usage/hourly", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("from", from.ToString("yyyy-MM-dd HH:mm:ss")),
                new KeyValuePair<string, string>("to", to.ToString("yyyy-MM-dd HH:mm:ss"))
            }, scope, branchId, clientId, ct);

        public Task<AnalyticsServiceReply> DailyAsync(int days, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct) =>
            UsageAsync("v1/usage/daily", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("days", days.ToString())
            }, scope, branchId, clientId, ct);

        /// <summary>
        /// شذوذُ الاستهلاك: الأساسُ وسيطُ أيّامِ البطاقةِ نفسِها، لا متوسّطُ السوق.
        /// هذه الطبقةُ تُمرّرُ النافذةَ وحدَها (`days`) لا العتباتِ: عتباتُ الكشفِ تبقى
        /// في الـ sidecar وحدها؛ الردُّ يُعلنُ دليلَ القرارِ (`methods` و`baseline`) لا
        /// رقمَ العتبةِ، فلو أُرسِلَت العتبةُ من هنا صارَ للمِسطرتِ ملِكانِ يختلفُ
        /// رقمُهما حينَ تُعدَّلُ واحدةٌ منهما. وتضييقُ البطاقةِ عرضٌ لا توسيعٌ
        /// للنطاقِ، لأنَّ النطاقَ يُحصَرُ في `scope` وحدهُ.
        /// </summary>
        public Task<AnalyticsServiceReply> AnomaliesUsageAsync(int days, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct) =>
            UsageAsync("v1/anomalies/usage", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("days", days.ToString())
            }, scope, branchId, clientId, ct);

        /// <summary>
        /// أنماطُ الجلسات (flap/stale/spike/ghost) من radacct مباشرةً. الساعاتُ نافذةُ
        /// المبتدِئاتِ لا المفتوحاتِ، لأنَّ ما يبحثُ عنه المشغّلُ جلسةٌ نسِيَها المحاسبُ
        /// منذَ أسبوعٍ — ولو حُصِرَت بالنافذةِ لما رآها أحداً يوماً.
        /// </summary>
        public Task<AnalyticsServiceReply> AnomaliesSessionsAsync(int hours, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct) =>
            UsageAsync("v1/anomalies/sessions", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("hours", hours.ToString())
            }, scope, branchId, clientId, ct);

        /// <summary>
        /// درجاتُ انقطاعِ البطاقاتِ في النطاق. البطاقةُ هنا «مرشّحُ عرضٍ» لا مرشّحُ
        /// تدريبٍ: الـ sidecar تُدرّبُ على السكّانِ كلِّهِ ثم تُبرزُ صفَّ صاحبِها،
        /// فلو حُصِرَت القراءةُ ببطاقةٍ واحدةٍ لتدرّبَ نموذجٌ على عيّنةٍ واحدةٍ
        /// وأُعلنتْ مقاييسُ لا تعني شيئاً.
        /// </summary>
        public Task<AnalyticsServiceReply> ChurnScoresAsync(int days, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct) =>
            UsageAsync("v1/churn/scores", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("days", days.ToString())
            }, scope, branchId, clientId, ct);

        /// <summary>
        /// النموذجُ ومقاييسُهُ: أوزانٌ مسمّاةٌ وانقسامٌ زمنيٌّ وAUC مقابلَ مرجعَينِ
        /// ساذجَينِ. بلا معرّفِ بطاقةٍ قصداً — من يقرأُ هذه اللوحةَ يسألُ «هل يصلحُ
        /// هذا النموذجُ للثقةِ بهِ»، والسؤالُ عن سكّانٍ لا عن مشتركٍ واحد.
        /// </summary>
        public Task<AnalyticsServiceReply> ChurnModelAsync(int days, BranchScope scope,
            int? branchId, CancellationToken ct) =>
            UsageAsync("v1/churn/model", new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("days", days.ToString())
            }, scope, branchId, null, ct);

        private Task<AnalyticsServiceReply> UsageAsync(string path,
            List<KeyValuePair<string, string>> query, BranchScope scope,
            int? branchId, int? clientId, CancellationToken ct)
        {
            // النطاقُ يُرسَل نتيجةً لقرار .NET لا اسماً للمستخدم: الـ sidecar لا تعرف
            // أحداً، وتعرف أرقامَ مراكزٍ فقط. والتضييقُ من الواجهة فرعٌ واحدٌ مُصرَّح،
            // لا توسيعٌ للنطاق — EnsureFilter قال ذلك قبل الوصول إلى هنا.
            if (branchId == null && scope != null && scope.Unrestricted)
            {
                query.Add(new KeyValuePair<string, string>("unrestricted", "true"));
                query.Add(new KeyValuePair<string, string>("branch_ids", string.Empty));
            }
            else
            {
                var ids = branchId.HasValue
                    ? new List<int> { branchId.Value }
                    : (scope == null ? new List<int>() : scope.BranchIds);
                query.Add(new KeyValuePair<string, string>("unrestricted", "false"));
                query.Add(new KeyValuePair<string, string>("branch_ids", string.Join(",", ids)));
            }
            if (clientId.HasValue)
                query.Add(new KeyValuePair<string, string>("client_id", clientId.Value.ToString()));

            return SendAsync(path, query, ct);
        }

        private async Task<AnalyticsServiceReply> SendAsync(string path,
            IReadOnlyCollection<KeyValuePair<string, string>> query, CancellationToken ct)
        {
            var reason = Readiness();
            if (reason != null) return AnalyticsServiceReply.Fail(503, reason);

            var url = BuildUrl(path, query);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("x-analytics-token",
                AnalyticsServiceOptions.TokenFromEnvironment());

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return AnalyticsServiceReply.Fail(504,
                    $"انتهت مهلةُ الوصول إلى خدمة التحليلات ({_options.TimeoutSeconds} ث) على {_options.BaseUrl}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException)
            {
                return AnalyticsServiceReply.Fail(503,
                    "تعذّر الوصولُ إلى خدمة التحليلات على " + _options.BaseUrl +
                    " — تأكد أنها تعمل على الشبكة الداخلية");
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                JsonElement json;
                try
                {
                    json = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body).RootElement.Clone();
                }
                catch (JsonException)
                {
                    return AnalyticsServiceReply.Fail((int)response.StatusCode,
                        "ردُّ خدمة التحليلات ليس JSON — راجع سجلَّ الخدمة");
                }

                // التفصيلُ العربيُّ يخرج كما هو: 401 هنا يعني أن توكن البيئة لا يطابق
                // توكن الخدمة، وهو عطلُ تشغيلٍ يجب أن يراه المشغّلُ لا أن يُغلَّف.
                var message = Text(json, "message") ?? Text(json, "detail");
                var refused = json.TryGetProperty("ok", out var flag) && flag.ValueKind == JsonValueKind.False;

                if (refused || !response.IsSuccessStatusCode)
                    return AnalyticsServiceReply.Fail((int)response.StatusCode,
                        message ?? "رفضت خدمةُ التحليلات الطلب (" + (int)response.StatusCode + ")");

                return new AnalyticsServiceReply
                {
                    Ok = true,
                    Status = (int)response.StatusCode,
                    Message = message,
                    Data = json.TryGetProperty("data", out var data) ? data.Clone() : (JsonElement?)null,
                    Meta = json.TryGetProperty("meta", out var meta) ? meta.Clone() : (JsonElement?)null
                };
            }
        }

        private string BuildUrl(string path, IReadOnlyCollection<KeyValuePair<string, string>> query)
        {
            var head = (_options.BaseUrl ?? string.Empty).TrimEnd('/');
            if (query.Count == 0) return head + "/" + path;
            var tail = string.Join("&", query.Select(p =>
                Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value ?? string.Empty)));
            return head + "/" + path + "?" + tail;
        }

        private static string Text(JsonElement json, string name)
        {
            if (!json.TryGetProperty(name, out var value)) return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
    }
}
