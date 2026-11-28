using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// صندوق الرسائل الخارجة إلى المشتركين: ترحيبٌ عند إنشاء الحساب، وتنبيهٌ قبل
    /// انتهاء الاشتراك، وإشعارٌ عند التفعيل.
    ///
    /// قناتانٍ وقاعدةٌ واحدة تحكمهما: الرسالة تُكتب في القاعدة أولاً ثم تُرسل. فالإرسال
    /// إلى مزوّدٍ خارجي قد يتعثّر، ورقمُ المشترك قد يكون ناقصاً، والموظّف قد يفضّل أن
    /// يفتح واتساب بيده من شاشة الرسائل. في الحالات كلها يبقى السطر شاهداً على ما قُرّر.
    ///
    /// لا استثناءَ يعبر إلى مسار المال: كلُّ خطفٍ في هذه الطبقة يُبتلع ويُكتَب في اللوج،
    /// لأن فشل رسالة ترحيب لا يجوز أن يُرجع 500 على مشترٍ دُفع ثمن باقته للتوّ.
    ///
    /// لا كلمة مرور في القاعدة: ما يُرسل قد يحملها مرةً واحدة — في ردّ الإنشاء أو في جسم
    /// نداء المزوّد — أما السطر المحفوظ فيبقى مموّهاً، فشاشة الرسائل يقرؤها كلُّ من له
    /// حقُّ الرسائل، ومفتاحُ دخولٍ معلّقٌ هناك يساوي بيتاً بلا باب.
    /// </summary>
    public class MessagingService
    {
        public const string KindWelcome = "Welcome";
        public const string KindExpiry = "Expiry";
        public const string KindActivation = "Activation";

        public const string StatusPending = "Pending";
        public const string StatusSent = "Sent";
        public const string StatusFailed = "Failed";
        public const string StatusSkipped = "Skipped";

        public const string ProviderLink = "Link";
        public const string ProviderHttp = "Http";

        /// <summary>ما يحلّ محلّ كلمة المرور في النسخة المحفوظة.</summary>
        public const string PasswordMask = "••••••••";

        private const int MaxBody = 1200;
        private const int MaxError = 400;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly SystemSettingService _settings;
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<MessagingService> _logger;

        public MessagingService(IServiceScopeFactory scopeFactory, SystemSettingService settings,
            IConfiguration config, IHttpClientFactory httpFactory, ILogger<MessagingService> logger)
        {
            _scopeFactory = scopeFactory;
            _settings = settings;
            _config = config;
            _httpFactory = httpFactory;
            _logger = logger;
        }

        /// <summary>ما تقوله الإعدادات والبيئة في هذه اللحظة.</summary>
        private sealed class Channel
        {
            public bool Enabled;
            public bool Welcome;
            public bool Expiry;
            public bool Activation;
            public bool WelcomePassword;
            public string Provider = ProviderLink;
            public int ExpiryDays = 3;
            public string PortalUrl = "";
            public CompanyBrand Brand;
            public string HttpUrl = "";
            public string HttpApiKey = "";

            /// <summary>مزوّدٌ يدفع النظام إليه بنفسه: يحتاج القناة وظيفياً ورابطاً من البيئة.</summary>
            public bool SendsDirectly =>
                string.Equals(Provider, ProviderHttp, StringComparison.OrdinalIgnoreCase)
                && HttpUrl.Length > 0;

            public bool Allows(string kind) => kind switch
            {
                KindWelcome => Welcome,
                KindExpiry => Expiry,
                KindActivation => Activation,
                _ => false
            };
        }

        // ===================== الحالة =====================

        private async Task<Channel> ReadAsync()
        {
            var map = await _settings.SnapshotAsync();
            return new Channel
            {
                Enabled = await _settings.GetBoolAsync("messaging_enabled", true),
                Welcome = await _settings.GetBoolAsync("messaging_welcome", true),
                Expiry = await _settings.GetBoolAsync("messaging_expiry", true),
                Activation = await _settings.GetBoolAsync("messaging_activation", true),
                WelcomePassword = await _settings.GetBoolAsync("messaging_welcome_password", true),
                Provider = await _settings.GetStringAsync("messaging_provider", ProviderLink),
                // النافذة مفتاحٌ واحد للوحة والجرس والرسائل: لا رقمٌ ثانٍ يجوع عنه أحد.
                ExpiryDays = await _settings.ExpiryWarningDaysAsync(),
                PortalUrl = await _settings.GetStringAsync("messaging_portal_url", ""),
                Brand = CompanyBrand.From(map),
                // سرّان من البيئة لا من القاعدة ولا من ملفٍ في git — كبقية أسرار التركيب.
                HttpUrl = (_config["Messaging:Http:Url"] ?? "").Trim(),
                HttpApiKey = (_config["Messaging:Http:ApiKey"] ?? "").Trim()
            };
        }

        public async Task<MessagingStateDto> StateAsync()
        {
            var c = await ReadAsync();
            string note;
            if (!c.Enabled)
                note = "المفتاح العام معطّل — لا تُكتب رسائل جديدة ولا تُرسل.";
            else if (c.SendsDirectly)
                note = "القناة: مزوّد HTTP. يرسل النظام بنفسه ويسجّل نتيجة كل محاولة.";
            else if (string.Equals(c.Provider, ProviderHttp, StringComparison.OrdinalIgnoreCase))
                note = "القناة: مزوّد HTTP لكن رابط الإرسال غير مضبوط. حدّد Messaging__Http__Url في البيئة؛ " +
                       "وبدونه تُكتب الرسائل معلّقة ولا يخرج منها شيء.";
            else
                note = "القناة: رابط واتساب. يكتب النظام الرسالة، والموظّف يفتحها من شاشة الرسائل ويقرّها.";

            return new MessagingStateDto
            {
                Enabled = c.Enabled,
                Welcome = c.Welcome,
                Expiry = c.Expiry,
                Activation = c.Activation,
                // القناةُ كما اختارها المحاسب لا كما نجحت هذه اللحظة: HttpConfigured هي التي
                // تقول إن كان العنوان مضبوطاً أم أن الرسالة ستُكتب معلّقةً بلا إرسال.
                Provider = string.IsNullOrWhiteSpace(c.Provider) ? ProviderLink : c.Provider,
                ExpiryDays = c.ExpiryDays,
                HttpConfigured = c.SendsDirectly,
                Note = note
            };
        }

        // ===================== الخطّافات: لا ترمي استثناءً =====================

        /// <summary>
        /// رسالة ترحيب لمشتركٍ أُنشئ للتوّ. تُرجع العاينة ورابطُها يحمل كلمة المرور
        /// الصريحة — تُعطى لردّ الإنشاء مرةً واحدة ولا تُكتب في أي جدول.
        /// </summary>
        public async Task<MessagePreviewDto> EnqueueWelcomeAsync(int clientId, string plainPassword, int? actorUserId)
        {
            try
            {
                var c = await ReadAsync();
                if (!c.Enabled || !c.Welcome) return null;

                var composed = await ComposeWelcomeAsync(c, clientId, plainPassword);
                if (composed == null) return null;

                composed.DedupeKey = $"welcome:{clientId}";
                await PersistAsync(c, composed, actorUserId);
                // الرابطُ الذي يخرج من هذا الردّ وحده يحمل الكلمة: الشاشةُ والمحفوظُ مموّهان.
                return ToPreview(composed, null, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "تعذّرت كتابة رسالة الترحيب للمشترك {ClientId}", clientId);
                return null;
            }
        }

        /// <summary>إشعارُ تفعيلٍ أو تجديدٍ لاشتراكٍ جديد التاريخ. النداء بعد الحفظ لا قبله.</summary>
        public async Task EnqueueActivationAsync(int subscriptionId, int? actorUserId)
        {
            try
            {
                var c = await ReadAsync();
                if (!c.Enabled || !c.Activation) return;

                var composed = await ComposeForSubscriptionAsync(c, subscriptionId, KindActivation);
                if (composed == null) return;

                // البصمةُ تاريخُ الانتهاء الجديد: تجديدٌ فعليٌّ يكتب سطراً، وإعادةُ النداء
                // نفسه على الاشتراك نفسه تتلاشى — فليست كلُّ شاشةٍ نداءً جديداً.
                composed.DedupeKey = $"activation:{subscriptionId}:{composed.EndDate:yyyyMMddHHmm}";
                await PersistAsync(c, composed, actorUserId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "تعذّرت كتابة رسالة التفعيل للاشتراك {SubId}", subscriptionId);
            }
        }

        /// <summary>تنبيهُ ما قبل الانتهاء — مرةٌ واحدة لكل دورة اشتراك، مهما دقّت الحلقة.</summary>
        public async Task EnqueueExpiryAsync(int subscriptionId)
        {
            try
            {
                var c = await ReadAsync();
                if (!c.Enabled || !c.Expiry) return;

                var composed = await ComposeForSubscriptionAsync(c, subscriptionId, KindExpiry);
                if (composed == null) return;

                // يومُ الانتهاء وحده في البصمة: الحلقة تدقّ كل خمس دقائق، والاشتراكُ
                // المنتهي بعد أسبوعٍ «قارب على الانتهاء» ألفَ ومئتي مرة.
                composed.DedupeKey = $"expiry:{subscriptionId}:{composed.EndDate:yyyyMMdd}";
                await PersistAsync(c, composed, null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "تعذّرت كتابة تنبيه الانتهاء للاشتراك {SubId}", subscriptionId);
            }
        }

        // ===================== التركيب =====================

        private sealed class Composed
        {
            public string Kind;
            public int? ClientId;
            public int? SubscriptionId;
            public string ClientName;
            public string Phone;
            public string PhoneE164;
            public string Body;
            public string BodyOutbound;
            public string DedupeKey;
            public DateTime EndDate;
        }

        private async Task<Composed> ComposeForSubscriptionAsync(Channel c, int subscriptionId, string kind)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sub = await db.Subscriptions.AsNoTracking()
                .Include(s => s.Client).Include(s => s.Plan)
                .FirstOrDefaultAsync(s => s.Id == subscriptionId);
            if (sub?.Client == null) return null;

            var daysLeft = (int)Math.Ceiling((sub.EndDate - DateTime.Now).TotalDays);
            if (daysLeft < 0) daysLeft = 0;
            return Compose(c, kind, sub, kind == KindExpiry ? daysLeft : (int?)null);
        }

        private Composed Compose(Channel c, string kind, Subscription sub, int? daysLeft)
        {
            var name = DisplayName(sub.Client.FullName, sub.Client.Username);
            var planName = string.IsNullOrWhiteSpace(sub.Plan?.Name) ? "باقتك" : sub.Plan.Name.Trim();
            var speed = string.IsNullOrWhiteSpace(sub.Plan?.Speed) ? null : sub.Plan.Speed.Trim();
            var withSpeed = speed == null ? "" : $" ({speed})";
            var text = new StringBuilder();

            if (kind == KindExpiry)
            {
                var when = daysLeft.HasValue
                    ? daysLeft.Value <= 0 ? "اليوم" : $"خلال {daysLeft.Value} {(daysLeft.Value == 1 ? "يوم" : "أيام")}"
                    : "قريباً";
                text.Append($"{name} العزيز،").Append('\n');
                text.Append($"يبدو أن اشتراكك على باقة {planName}{withSpeed} سينتهي {when}" +
                            $" — بتاريخ {sub.EndDate:yyyy-MM-dd HH:mm}.").Append('\n');
                text.Append("لتبقى متصلاً دون انقطاع، جدّد اشتراكك من بوابة العميل أو راجع أقرب مركز.").Append('\n');
            }
            else
            {
                text.Append($"{name}،").Append('\n');
                text.Append($"تم تفعيل اشتراكك على باقة {planName}{withSpeed}.").Append('\n');
                text.Append($"صالح حتى {sub.EndDate:yyyy-MM-dd HH:mm}.").Append('\n');
            }

            if (!string.IsNullOrWhiteSpace(c.PortalUrl))
                text.Append($"بوابة العميل: {c.PortalUrl.Trim()}").Append('\n');
            if (c.Brand.HasPhone)
                text.Append($"للاستفسار: {c.Brand.Phone}").Append('\n');
            text.Append($"— {c.Brand.Name}");

            var body = Clamp(text.ToString());
            return new Composed
            {
                Kind = kind,
                ClientId = sub.ClientId,
                SubscriptionId = sub.Id,
                ClientName = name,
                Phone = sub.Client.Phone,
                PhoneE164 = NormalizePhone(sub.Client.Phone),
                Body = body,
                BodyOutbound = body,
                EndDate = sub.EndDate
            };
        }

        private async Task<Composed> ComposeWelcomeAsync(Channel c, int clientId, string plainPassword)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var client = await db.Clients.AsNoTracking()
                .Where(x => x.Id == clientId)
                .Select(x => new { x.Username, x.FullName, x.Phone })
                .FirstOrDefaultAsync();
            if (client == null) return null;

            var name = DisplayName(client.FullName, client.Username);
            // سطرُ الكلمة موجودٌ ما دام المفتاحُ مرفوعاً؛ الذي يتغيّر هو قيمتُها وحدها.
            // حذفُ السطر في العاينة كان يُريك رسالةً أنقصَ سطراً ممّا سيصل المشترك.
            var wantsLine = c.WelcomePassword;
            var known = !string.IsNullOrWhiteSpace(plainPassword);
            var passwordLine = "كلمة المرور: " + (known ? plainPassword : PasswordMask);
            var text = new StringBuilder();
            text.Append($"مرحباً {name}،").Append('\n');
            text.Append($"أهلاً بك في {c.Brand.Name}. أنشأنا لك حساباً على بوابة العميل، وهذه بيانات دخولك:").Append('\n');
            text.Append($"اسم المستخدم: {client.Username}").Append('\n');
            if (wantsLine)
                text.Append(passwordLine).Append('\n');
            if (!string.IsNullOrWhiteSpace(c.PortalUrl))
                text.Append($"بوابة العميل: {c.PortalUrl.Trim()}").Append('\n');
            text.Append("ننصحك بتغيير كلمة المرور بعد أول دخول.").Append('\n');
            if (c.Brand.HasPhone)
                text.Append($"لأي استفسار اتصل على {c.Brand.Phone}").Append('\n');
            text.Append($"— {c.Brand.Name}");

            var outbound = Clamp(text.ToString());
            // النسخةُ المحفوظة هي ما يُقرأ في شاشة الرسائل: كلمةُ المرور تُرسل ولا تُخزَّن.
            var stored = wantsLine && known
                ? Clamp(outbound.Replace(passwordLine, "كلمة المرور: " + PasswordMask))
                : outbound;

            var e164 = NormalizePhone(client.Phone);
            return new Composed
            {
                Kind = KindWelcome,
                ClientId = clientId,
                ClientName = name,
                Phone = client.Phone,
                PhoneE164 = e164,
                Body = stored,
                BodyOutbound = outbound,
                EndDate = DateTime.Now
            };
        }

        /// <summary>اسمُ المخاطَب: الاسم الكامل إن وُجد، وإلا اسم المستخدم — لا فراغَ في أول السطر.</summary>
        private static string DisplayName(string fullName, string username)
        {
            var name = (fullName ?? "").Trim();
            if (name.Length == 0) name = (username ?? "").Trim();
            return name.Length == 0 ? "عميلنا العزيز" : name;
        }

        private static string Clamp(string text)
            => text.Length <= MaxBody ? text : text.Substring(0, MaxBody - 1) + "…";

        // ===================== الإلصاق بالقاعدة =====================

        private async Task PersistAsync(Channel c, Composed composed, int? actorUserId)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            if (await db.OutboxMessages.AnyAsync(m => m.DedupeKey == composed.DedupeKey))
                return;

            var row = new OutboxMessage
            {
                Kind = composed.Kind,
                ClientId = composed.ClientId,
                SubscriptionId = composed.SubscriptionId,
                ClientName = composed.ClientName,
                Phone = composed.Phone,
                PhoneE164 = composed.PhoneE164,
                Body = composed.Body,
                Provider = c.SendsDirectly ? ProviderHttp : ProviderLink,
                Status = StatusPending,
                DedupeKey = composed.DedupeKey,
                CreatedByUserId = actorUserId,
                CreatedAt = DateTime.Now
            };

            if (string.IsNullOrWhiteSpace(row.PhoneE164))
            {
                row.Status = StatusSkipped;
                row.Error = "لا رقم هاتف صالح للمشترك — النصّ مكتوب، أرسله من بطاقة العميل بعد تصحيح الرقم.";
            }

            try
            {
                db.OutboxMessages.Add(row);
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // خِمانٍ أرادا الرسالةَ نفسها في اللحظة نفسها: الفائزُ كتب سطره والخاسرُ
                // لا يحتاج تكراره. البصمةُ الفريدة هي الحكم لا سؤالٌ يسبقها.
                return;
            }

            if (row.Status == StatusPending && c.SendsDirectly)
                await DeliverAsync(c, db, row, composed.BodyOutbound ?? row.Body);
        }

        /// <summary>
        /// محاولةُ إرسالٍ واحدة إلى مزوّد HTTP. تُحدّث السطرَ كلّه لا حالته وحدها، لأن
        /// Attempts هو ما يفرّق «لم نجرّب» عن «جرّبنا وردَّ المزوّد».
        /// </summary>
        private async Task DeliverAsync(Channel c, AppDbContext db, OutboxMessage row, string outboundBody)
        {
            row.Attempts++;
            try
            {
                var client = _httpFactory.CreateClient("messaging");
                client.Timeout = TimeSpan.FromSeconds(12);

                using var request = new HttpRequestMessage(HttpMethod.Post, c.HttpUrl)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { to = row.PhoneE164, text = outboundBody }),
                        Encoding.UTF8, "application/json")
                };
                if (c.HttpApiKey.Length > 0)
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + c.HttpApiKey);

                using var response = await client.SendAsync(request);
                var snippet = await SafeBodyAsync(response);

                if (response.IsSuccessStatusCode)
                {
                    row.Status = StatusSent;
                    row.SentAt = DateTime.Now;
                    row.Error = null;
                }
                else
                {
                    row.Status = StatusFailed;
                    row.Error = ClampError($"رفضَ المزوّد (HTTP {(int)response.StatusCode})" +
                                           (snippet.Length == 0 ? "" : $": {snippet}"));
                }
            }
            catch (Exception ex)
            {
                row.Status = StatusFailed;
                row.Error = ClampError("لم يُقبل نداء المزوّد: " + ex.Message);
            }

            try
            {
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "أُرسلت رسالةٌ #{Id} ولم تُحدَّث حالتها", row.Id);
            }
        }

        private static async Task<string> SafeBodyAsync(HttpResponseMessage response)
        {
            try
            {
                var raw = await (response.Content?.ReadAsStringAsync() ?? Task.FromResult(""));
                raw = (raw ?? "").Trim();
                return raw.Length <= 200 ? raw : raw.Substring(0, 200);
            }
            catch
            {
                return "";
            }
        }

        private static string ClampError(string s)
        {
            s = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length <= MaxError ? s : s.Substring(0, MaxError - 1) + "…";
        }

        // ===================== القراءة والعمليات =====================

        public async Task<MessagingListDto> ListAsync(string kind, string status, string search, int page, int pageSize)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 50;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var query = db.OutboxMessages.AsNoTracking().AsQueryable();
            var k = (kind ?? "").Trim();
            var s = (status ?? "").Trim();
            var q = (search ?? "").Trim();

            if (k.Length > 0) query = query.Where(m => m.Kind == k);
            if (s.Length > 0) query = query.Where(m => m.Status == s);
            if (q.Length > 0)
                query = query.Where(m => m.ClientName.Contains(q) || m.Phone.Contains(q)
                                      || m.Body.Contains(q) || m.DedupeKey.Contains(q));

            var total = await query.CountAsync();

            // المعلّقةُ أولاً كما هو الحسُّ السليم: الحالةُ ثم الأحدث.
            var rows = await query
                .OrderByDescending(m => m.CreatedAt)
                .ThenByDescending(m => m.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(m => new OutboxMessageDto
                {
                    Id = m.Id,
                    Kind = m.Kind,
                    ClientId = m.ClientId,
                    SubscriptionId = m.SubscriptionId,
                    ClientName = m.ClientName,
                    Phone = m.Phone,
                    PhoneE164 = m.PhoneE164,
                    Body = m.Body,
                    Provider = m.Provider,
                    Status = m.Status,
                    Attempts = m.Attempts,
                    Error = m.Error,
                    DedupeKey = m.DedupeKey,
                    CreatedAt = m.CreatedAt,
                    SentAt = m.SentAt,
                    CreatedBy = m.CreatedByUser.FullName
                })
                .ToListAsync();

            // العدّاداتُ من الجدول كاملاً لا من التصفية: الرقاقةُ تقول كم في الصندوق،
            // وكم منها تحت هذا الفلتر يقوله العدّاد الأسفل.
            var statusCounts = await db.OutboxMessages.AsNoTracking()
                .GroupBy(m => m.Status)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync();
            var kindCounts = await db.OutboxMessages.AsNoTracking()
                .GroupBy(m => m.Kind)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync();

            return new MessagingListDto
            {
                Items = rows.Select(WithLabels).ToList(),
                Total = total,
                Page = page,
                PageSize = pageSize,
                StatusCounts = statusCounts.ToDictionary(x => x.Key, x => x.Count),
                KindCounts = kindCounts.ToDictionary(x => x.Key, x => x.Count),
                State = await StateAsync()
            };
        }

        public async Task<OutboxMessageDto> DetailAsync(int id)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.OutboxMessages.AsNoTracking()
                .Where(m => m.Id == id)
                .Select(m => new OutboxMessageDto
                {
                    Id = m.Id,
                    Kind = m.Kind,
                    ClientId = m.ClientId,
                    SubscriptionId = m.SubscriptionId,
                    ClientName = m.ClientName,
                    Phone = m.Phone,
                    PhoneE164 = m.PhoneE164,
                    Body = m.Body,
                    Provider = m.Provider,
                    Status = m.Status,
                    Attempts = m.Attempts,
                    Error = m.Error,
                    DedupeKey = m.DedupeKey,
                    CreatedAt = m.CreatedAt,
                    SentAt = m.SentAt,
                    CreatedBy = m.CreatedByUser.FullName
                })
                .FirstOrDefaultAsync();
            return row == null ? null : WithLabels(row);
        }

        /// <summary>
        /// عاينةٌ بلا حفظ: «كيف ستبدو الرسالة؟». كلمةُ المرور لا تظهر هنا إطلاقاً —
        /// لا أحد يعرفها بعد الإنشاء، فالمحفوظُ في القاعدة hash.
        /// </summary>
        public async Task<MessagePreviewDto> PreviewAsync(string kind, int clientId)
        {
            var c = await ReadAsync();
            var wanted = (kind ?? "").Trim();

            Composed composed;
            if (string.Equals(wanted, KindWelcome, StringComparison.OrdinalIgnoreCase))
            {
                composed = await ComposeWelcomeAsync(c, clientId, null);
                if (composed != null) composed.DedupeKey = $"welcome:{clientId}";
            }
            else
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var sub = await db.Subscriptions.AsNoTracking()
                    .Include(s => s.Client).Include(s => s.Plan)
                    .Where(x => x.ClientId == clientId)
                    .OrderByDescending(x => x.EndDate)
                    .FirstOrDefaultAsync();
                if (sub == null) return null;

                var isExpiry = string.Equals(wanted, KindExpiry, StringComparison.OrdinalIgnoreCase);
                var daysLeft = isExpiry
                    ? Math.Max(0, (int)Math.Ceiling((sub.EndDate - DateTime.Now).TotalDays))
                    : (int?)null;
                composed = Compose(c, isExpiry ? KindExpiry : KindActivation, sub, daysLeft);
                // العاينةُ تعرض البصمة التي ستُكتب تحتها الرسالة، وإلا كانت معاينةً
                // لنصف الوعد: «سيُرسَل» بلا جوابٍ عن «وهل كُتب مثيلُه قبل الآن؟».
                composed.DedupeKey = isExpiry
                    ? $"expiry:{sub.Id}:{composed.EndDate:yyyyMMdd}"
                    : $"activation:{sub.Id}:{composed.EndDate:yyyyMMddHHmm}";
            }

            return ToPreview(composed, ReasonFor(c, composed));
        }

        private static string ReasonFor(Channel c, Composed composed)
        {
            if (!c.Enabled) return "المفتاح العام معطّل — هذه الرسالة لن تُكتب.";
            if (!c.Allows(composed.Kind)) return "نوعُ الرسالة معطّل في الإعدادات — لن تُكتب.";
            if (string.IsNullOrWhiteSpace(composed.PhoneE164))
                return "لا رقم هاتف صالح — تُكتب السطر متجاوَزاً بلا إرسال.";
            return c.SendsDirectly
                ? "ستُرسل إلى المزوّد فور وقوع الحدث."
                : "تُكتب معلّقة، والموظّف يفتح رابطها من شاشة الرسائل.";
        }

        /// <summary>«أُرسلت يدوياً»: الرابطُ لا يعرف التسليم، فالإقرارُ بشريٌّ ولا يُختَرع منه بديل.</summary>
        public async Task<OutboxMessageDto> MarkSentAsync(int id, int? userId, string note)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == id);
            if (row == null) return null;

            row.Status = StatusSent;
            row.SentAt = DateTime.Now;
            var comment = (note ?? "").Trim();
            row.Error = comment.Length > 0 ? ClampError("إقرار موظف: " + comment) : null;
            await db.SaveChangesAsync();

            await scope.ServiceProvider.GetRequiredService<AuditService>()
                .Log("MessageMarkedSent", "OutboxMessage", id,
                    $"أُعلِّمت رسالة {LabelKind(row.Kind)} باسم {row.ClientName} كمُرسلة"
                    + (comment.Length > 0 ? $" — {comment}" : ""));

            return await DetailAsync(id);
        }

        /// <summary>
        /// إعادةُ محاولة. تُرفَض على ما لا معنى لإعادةٍ له: مُرسَلةٌ سلفاً، أو بلا رقم،
        /// أو والمفتاح العام مطفأ — الرفضُ بالعربية لأن السببَ ليس خطأً برمجياً بل قراراً.
        /// </summary>
        public async Task<OutboxMessageDto> RetryAsync(int id, int? userId)
        {
            var c = await ReadAsync();

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == id);
            if (row == null) return null;

            if (!c.Enabled)
                throw new Exception("المفتاح العام للرسائل معطّل — فعّله من الإعدادات ثم أعد المحاولة");
            if (row.Status == StatusSent)
                throw new Exception("هذه الرسالة مُرسَلة سلفاً — لا تُعاد");
            if (string.IsNullOrWhiteSpace(row.PhoneE164))
                throw new Exception("لا رقم هاتف صالح في هذه الرسالة — صحّح رقم المشترك ثم أعيد الإنشاء من بطاقته");

            if (!c.SendsDirectly)
            {
                // لا مزوّدَ في البيئة: لا كذبَ بإعادة محاولةٍ لا نفَسَ لها. تُترك معلّقةً
                // ويُقال للموظّف إن سبيلها الآن يدُه.
                row.Provider = ProviderLink;
                row.Status = StatusPending;
                row.Error = "لا رابط إرسال مضبوط في البيئة — افتح الرسالة من واتساب وأقرّها بعد الإرسال.";
                await db.SaveChangesAsync();
                return await DetailAsync(id);
            }

            row.Provider = ProviderHttp;
            // كلمةُ المرور لم تعد معروفةً لأحد؛ ما يُعاد إرساله هو المحفوظُ كما هو.
            await DeliverAsync(c, db, row, row.Body);

            await scope.ServiceProvider.GetRequiredService<AuditService>()
                .Log("MessageRetry", "OutboxMessage", id,
                    $"إعادة محاولة إرسال رسالة {LabelKind(row.Kind)} إلى {row.ClientName} — المحاولة {row.Attempts}");

            return await DetailAsync(id);
        }

        // ===================== أدوات عامة =====================

        public static string LabelKind(string kind) => kind switch
        {
            KindWelcome => "ترحيب",
            KindExpiry => "تنبيه انتهاء",
            KindActivation => "تفعيل",
            _ => kind
        };

        public static string LabelStatus(string status) => status switch
        {
            StatusPending => "معلّقة",
            StatusSent => "أُرسلت",
            StatusFailed => "فشلت",
            StatusSkipped => "بلا رقم",
            _ => status
        };

        /// <summary>
        /// رقمُ المشترك بصيغة واتساب: مفتاحُ دولةٍ ومتصلٌ بلا + ولا أصفار. الأيدي تكتب
        /// «0944…」 و«+963944…» و«00963944…» — وهو رقمٌ واحد، والرسالةُ لا تذهب إلى رقمٍ
        /// لا يفهمه المتلقّي، فلا تُخمَّن الصيغةُ بل تُشتَقّ.
        /// </summary>
        public static string NormalizePhone(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            var text = raw.Trim();
            var writtenInternationally = text.StartsWith("+") || text.StartsWith("00");
            var digits = new string(text.Where(char.IsDigit).ToArray());
            if (digits.Length == 0) return null;

            if (text.StartsWith("00"))
                digits = digits.TrimStart('0');

            if (digits.StartsWith("963"))
                return Check(digits);

            if (digits.StartsWith("0"))
                return Check("963" + digits.Substring(1));

            if (digits.Length == 9 && digits.StartsWith("9"))
                return Check("963" + digits);

            // رقمٌ بمفتاح دولةٍ غير سوريا (+961… مثلاً) يبقى كما كُتب.
            if (writtenInternationally || digits.Length >= 11)
                return Check(digits);

            return null;
        }

        /// <summary>واتساب لا يقبل أقل من رقمٍ ولا أطول من مفتاحٍ دولي كامل.</summary>
        private static string Check(string digits)
            => digits.Length is >= 10 and <= 15 && digits.All(char.IsDigit) ? digits : null;

        /// <summary>
        /// رابطُ واتساب. يُبنى عند القراءة دائماً من المحفوظ: تخزينُه كان يكرّر النصّ
        /// في عمودين، ويبقى قديماً لو تبدّل الرقم.
        /// </summary>
        public static string BuildLink(string phoneE164, string body)
        {
            if (string.IsNullOrWhiteSpace(phoneE164)) return null;
            var text = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            return $"https://wa.me/{phoneE164}?text={Uri.EscapeDataString(text)}";
        }

        private static OutboxMessageDto WithLabels(OutboxMessageDto m)
        {
            m.KindLabel = LabelKind(m.Kind);
            m.StatusLabel = LabelStatus(m.Status);
            m.WhatsappLink = BuildLink(m.PhoneE164, m.Body);
            return m;
        }

        private static MessagePreviewDto ToPreview(Composed m, string reason = null, bool outbound = false)
        {
            // outbound=true يعني «اِبنِ الرابطَ مما سيخرج فعلًا»: لا يُستدعى إلا مرةً واحدة
            // في ردّ إنشاء الحساب، إذ الكلمةُ تُمنح لصاحب الردّ ولا تُكتب في أي جدول.
            var body = outbound ? m.BodyOutbound : m.Body;
            return new MessagePreviewDto
            {
                Kind = m.Kind,
                KindLabel = LabelKind(m.Kind),
                ClientName = m.ClientName,
                Phone = m.Phone,
                PhoneE164 = m.PhoneE164,
                Body = body,
                WhatsappLink = BuildLink(m.PhoneE164, body),
                DedupeKey = m.DedupeKey,
                Reason = reason
            };
        }
    }
}
