using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    /// <summary>
    /// الدخول والتفعيل (بند 14 من مخطط Sam): قفل الحساب بعد تخمين، وروابط تفعيل
    /// لمرة واحدة، وإعادة تعيين كلمة مرور الزبون بمسار واحد مسموع.
    ///
    /// ثلاث قواعد تحكم هذا الملف:
    /// 1) حالة الأمان لا تُفشل الدخول. أي عيب في جدول القفل يُترك والطلبُ يمرّ — لكنهُ
    ///    يُسجَّلُ باسمِهِ: حارسٌ لا يعملُ وصمتٌ في السجلِّ أضرُّ من قفلٍ كاذبٍ، ولا يجوزُ
    ///    أن يُظَنَّ البابُ مؤصداً وهو مفتوحٌ. حسابٌ توقفت بسببهُ الإدارة أضرّ من تخمينٍ نجح.
    /// 2) الروابط تُخزَّن ببصمتها لا بمفتاحها، ومدة حياتها قصيرة، وتُستهلك مرة واحدة.
    /// 3) كل كلمة مرور تُبدَّل تمرّ من هنا: البوابة وRADIUS جسدٌ واحد، ونجاح أحدهما
    ///    دون الآخر يعني مشتركاً لا يعرف لماذا فُصل.
    /// </summary>
    public class AuthSecurityService
    {
        /// <summary>محاولاتٌ موزّعة على نصّ ربع ساعة تقفل الحساب — أبطأ من أن تُخْمِن به، وأقلّ من أن يُقفل بها صاحب الحساب خطأً.</summary>
        public const int MaxFailures = 8;
        public const int LockMinutes = 15;
        private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(60);

        public const int DefaultLinkHours = 72;
        public const int MaxLinkHours = 24 * 14;

        private readonly AppDbContext _db;
        private readonly PasswordService _password;
        private readonly RadiusService _radius;
        private readonly AuditService _audit;
        private readonly ILogger<AuthSecurityService> _logger;

        public AuthSecurityService(AppDbContext db, PasswordService password,
            RadiusService radius, AuditService audit, ILogger<AuthSecurityService> logger = null)
        {
            _db = db;
            _password = password;
            _radius = radius;
            _audit = audit;
            _logger = logger ?? NullLogger<AuthSecurityService>.Instance;
        }

        public class LockState
        {
            public bool Locked { get; set; }
            public int Attempts { get; set; }
            public int MinutesLeft { get; set; }
            /// <summary>هذه المحاولة هي التي أغلقت الباب — تستحق سجلاً باسمها.</summary>
            public bool JustLocked { get; set; }
        }

        private static string Normalize(string username)
        {
            var trimmed = (username ?? string.Empty).Trim();
            return trimmed.Length <= 100 ? trimmed : trimmed.Substring(0, 100);
        }

        /// <summary>هل الحساب مقفل الآن؟ لا يكتب شيئاً — يُقرأ قبل تحقّق كلمة المرور.</summary>
        public async Task<LockState> StateAsync(string accountType, string username)
        {
            var state = new LockState();
            try
            {
                var name = Normalize(username);
                var row = await _db.AuthLockouts.AsNoTracking()
                    .FirstOrDefaultAsync(l => l.AccountType == accountType && l.Username == name);
                if (row == null) return state;

                var now = DateTime.Now;
                state.Attempts = row.FailedAttempts;
                if (row.LockedUntil.HasValue && row.LockedUntil.Value > now)
                {
                    state.Locked = true;
                    state.MinutesLeft = (int)Math.Ceiling((row.LockedUntil.Value - now).TotalMinutes);
                }
                else if (row.LastFailureAt.HasValue && now - row.LastFailureAt.Value > FailureWindow)
                {
                    // نافذةٌ منتهية: العدّاد مثقلٌ بذنبٍ مضى، وصاحبه يستحق الدورة من جديد
                    state.Attempts = 0;
                }
                return state;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "حارسُ الدخولِ: لم تُقرَأْ حالةُ القفلِ ({Type}/{User}) — مرَّ الطلبُ بلا حارسٍ هذهِ المرةَ، فبابُ التخمينِ مفتوحٌ ريثما تُصلَحُ القاعدةُ.",
                    accountType, username);
                return state;
            }
        }

        /// <summary>
        /// محاولة فاشلة واحدة: تُرجِع العدّاد بعدَها وحالة القفل. تُكتب الصفّ عند أول
        /// محاولة فلا تُرى المحاولات إلا حين تتجاوز، وتُمحى الصفوف عند النجاح.
        /// </summary>
        public async Task<LockState> NoteFailureAsync(string accountType, string username, string ip)
        {
            var state = new LockState();
            var name = Normalize(username);
            try
            {
                var now = DateTime.Now;
                var row = await _db.AuthLockouts
                    .FirstOrDefaultAsync(l => l.AccountType == accountType && l.Username == name);

                if (row == null)
                {
                    row = new AuthLockout
                    {
                        AccountType = accountType,
                        Username = name,
                        FailedAttempts = 0,
                        UpdatedAt = now
                    };
                    _db.AuthLockouts.Add(row);
                }

                var lockedNow = row.LockedUntil.HasValue && row.LockedUntil.Value > now;
                // محاولةٌ بعد انتهاء النافذة تبدأ دورةً جديدة، فلا تُراكم على ذنبٍ مضى
                var expired = row.LastFailureAt == null || now - row.LastFailureAt.Value > FailureWindow;
                row.FailedAttempts = (expired ? 0 : row.FailedAttempts) + 1;
                row.LastFailureAt = now;
                row.LastIp = Cut(ip, 45);
                row.UpdatedAt = now;

                if (!lockedNow && row.FailedAttempts >= MaxFailures)
                {
                    row.LockedUntil = now.AddMinutes(LockMinutes);
                    lockedNow = true;
                    state.JustLocked = true;
                    state.MinutesLeft = LockMinutes;
                }
                else if (lockedNow)
                {
                    // القفل لا يتمدّد بالمحاولات: من يضغط باباً مقفلاً ينتظر مدّته لا أكثر
                    state.MinutesLeft = (int)Math.Ceiling((row.LockedUntil.Value - now).TotalMinutes);
                }

                state.Locked = lockedNow;
                state.Attempts = row.FailedAttempts;
                await SaveGuardAsync();
                return state;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "حارسُ الدخولِ: لم يُكتَبْ عدّادُ المحاولةِ الفاشلةِ ({Type}/{User}) — القفلُ بعدَ {Max} لا يُطبَّقُ إن استمرَّ العطلُ، فالتخمينُ البطيءُ يمرُّ بلا رقيبٍ.",
                    accountType, username, MaxFailures);
                return state;
            }
        }

        /// <summary>دخولٌ نجح: لا سبب لبقاء عدّادٍ مثقول باسمٍ حيّ.</summary>
        public async Task NoteSuccessAsync(string accountType, string username)
        {
            try
            {
                var name = Normalize(username);
                var row = await _db.AuthLockouts
                    .FirstOrDefaultAsync(l => l.AccountType == accountType && l.Username == name);
                if (row == null) return;
                _db.AuthLockouts.Remove(row);
                await SaveGuardAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "حارسُ الدخولِ: لم يُمحَ عدّادُ المحاولاتِ بعدَ دخولٍ ناجحٍ ({Type}/{User}) — صاحبُ الحسابِ النظيفِ قد يُقفلُ لاحقاً بذنبٍ قديمٍ لم يُصفَّرْ.",
                    accountType, username);
            }
        }

        /// <summary>فكٌّ يدوي بيد الموظف. يعيد عدد الصفوف التي مَحَا (صفر = لا قفل أصلاً).</summary>
        public async Task<int> UnlockAsync(string accountType, string username)
        {
            var name = Normalize(username);
            var rows = await _db.AuthLockouts
                .Where(l => l.AccountType == accountType && l.Username == name)
                .ToListAsync();
            if (rows.Count == 0) return 0;

            _db.AuthLockouts.RemoveRange(rows);
            await _db.SaveChangesAsync();
            await _audit.LogSecurity("AccountUnlocked", "Success",
                $"فكّ قفل يدوي لحساب: {name}", "Auth", 0, asUsername: name);
            return rows.Count;
        }

        /// <summary>
        /// حفظٌ لا يُسقط الطلب: صراعٌ نادر على مفتاح (النوع + الاسم) بين رحلتين
        /// متزامنتين يعني أن إحداهما بنَت الصفّ، فتُعاد المحاولة بعد تفقّده.
        /// </summary>
        private async Task SaveGuardAsync()
        {
            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                await _db.SaveChangesAsync();
            }
        }

        // ===== روابط التفعيل =====

        /// <summary>بصمة التوكن: ما يُخزَّن ويُقارَن. التوكن الصريح لا يترك الطلب أبداً.</summary>
        public static string HashToken(string token) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? string.Empty)))
                .ToLowerInvariant();

        public static string NewToken() =>
            Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

        public async Task<(ActivationLink link, string token)> CreateLinkAsync(
            string accountType, int accountId, string username, string purpose,
            int ttlHours, int? createdById, string createdByName, string notes)
        {
            if (ttlHours < 1) ttlHours = DefaultLinkHours;
            if (ttlHours > MaxLinkHours) ttlHours = MaxLinkHours;

            var token = NewToken();
            var link = new ActivationLink
            {
                TokenHash = HashToken(token),
                AccountType = accountType,
                AccountId = accountId,
                Username = Normalize(username),
                Purpose = string.IsNullOrWhiteSpace(purpose) ? "portal" : purpose.Trim(),
                CreatedAt = DateTime.Now,
                ExpiresAt = DateTime.Now.AddHours(ttlHours),
                CreatedById = createdById,
                CreatedByName = Cut(createdByName, 100),
                Notes = Cut(notes, 300)
            };

            _db.ActivationLinks.Add(link);
            await _db.SaveChangesAsync();
            return (link, token);
        }

        /// <summary>الحالة المحسوبة لحظةً بلحظة: لا تُخزَّن لأن «منتهٍ» يتغيّر وحده مع الوقت.</summary>
        public static string StatusOf(ActivationLink link, DateTime? now = null)
        {
            if (link == null) return "unknown";
            var at = now ?? DateTime.Now;
            if (link.UsedAt.HasValue) return "used";
            if (link.RevokedAt.HasValue) return "revoked";
            if (link.ExpiresAt <= at) return "expired";
            return "active";
        }

        public async Task<ActivationLink> FindLinkAsync(string token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
            var hash = HashToken(token.Trim());
            return await _db.ActivationLinks.FirstOrDefaultAsync(l => l.TokenHash == hash);
        }

        public async Task MarkUsedAsync(ActivationLink link, string ip)
        {
            link.UsedAt = DateTime.Now;
            link.UsedIp = Cut(ip, 45);
            await _db.SaveChangesAsync();
        }

        public async Task<ActivationLink> RevokeAsync(int id)
        {
            var link = await _db.ActivationLinks.FirstOrDefaultAsync(l => l.Id == id);
            if (link == null || link.UsedAt.HasValue || link.RevokedAt.HasValue) return null;
            link.RevokedAt = DateTime.Now;
            await _db.SaveChangesAsync();
            return link;
        }

        // ===== كلمة مرور الزبون: مسارٌ واحد للبوابة وRADIUS معاً =====

        public class ClientResetResult
        {
            public string Username { get; set; }
            public string NewPassword { get; set; }
            public bool RadiusSynced { get; set; }
            /// <summary>كان مقفلاً أو مُثقلاً فصفّرته هذه إعادةُ التعيين — تُقال للموظف لا تُخفى.</summary>
            public bool WasLocked { get; set; }
            public int ClearedAttempts { get; set; }
        }

        /// <summary>
        /// كلمة البوابة هي كلمة الإنترنت نفسها. اسمٌ له صفوف في radcheck يُبدَّل صفّ
        /// كلمته وحده — CreateUser يمسح كل الصفوف ثم يعيد بناء ما يعرفه هو فقط، فيسقط
        /// ربطُ IP ثابت أو عنوان ماك بصمتة — واسمٌ لم يُنصَّب بعد يُنصَّب بخطته الحيّة.
        /// تعذّر القراءة يُعدّ فشلاً صريحاً: لا يُبنى نصفُ اعتمادٍ على حدس.
        /// </summary>
        public async Task<bool> SyncClientPasswordAsync(Client client, string password)
        {
            var (known, exists) = await _radius.HasAccountAsync(client.Username);
            if (known && exists) return await _radius.ChangePassword(client.Username, password);
            if (!known) return false;

            // الحيُّ أوّلًا، ثمَّ الأحدثِ انتهاءً: من يُعادُ تعيينُ كلمتِهِ قد يكونُ
            // منتهياً بانتظارِ التجديدِ، فاقتراحُ 1M لهُ كانَ يُنزِلُ مشتركَ العشرينِ
            // ميغا إلى واحدةٍ صامتةٍ — وبلا تاريخِ انتهاءٍ كانَ يفتحُ لهُ باباً أبديّاً.
            var sub = await _db.Subscriptions.AsNoTracking()
                .Where(s => s.ClientId == client.Id)
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.EndDate)
                .Select(s => new
                {
                    s.EndDate,
                    Speed = s.Plan != null ? s.Plan.Speed : null,
                    QuotaGB = s.Plan != null ? s.Plan.QuotaGB : null
                })
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(sub?.Speed)) return false;

            // النصُّ كما هو في الباقةِ: المُحلِّلُ في RadiusService واحدٌ، وشرطُ «Mb/s»
            // المكرّرُ هنا كانَ يُسقطُ وحدتَها فيُختَرعُ السقفُ.
            // الحصةُ تُحمَلُ معَ الحدِّ: البطاقةُ تُمسحُ وتُبنى هنا، فما لا يُذكَرُ
            // في هذهِ الرحلةِ يذهبُ من radreply ولا يعودُ إلا بدورةِ تجديدٍ كاملة.
            return await _radius.CreateUser(client.Username, password, sub.Speed, sub.EndDate, sub.QuotaGB);
        }

        /// <summary>
        /// إعادة تعيين كلمة مرور زبون مع مزامنتها في RADIUS. النقطة أن كلمة البوابة هي
        /// كلمة الإنترنت نفسها: تعيينٌ لا يصل إلى RADIUS يترك الزبون بكلمتين، إحداهما
        /// تفتح الشاشة والأخرى تفتح الجلسة — ثم يقسم أنه كتبها صحيحة.
        ///
        /// وهي تُمحى معها عدّادات القفل: إعادةُ التعيين هي ما يُلجأ إليه حين يُقفل
        /// الزبون بابَه، فلو بقي مقفلاً لبقيت شكواه قائمةً بعد أن «أصلحه» الموظف.
        /// </summary>
        public Task<ClientResetResult> ResetClientPasswordAsync(int clientId, string via)
            => ApplyClientPasswordAsync(clientId, RandomPasswordService.GenerateClientPassword(), via, "ResetPassword", true);

        /// <summary>
        /// الكلمةُ كما يُسمّيها الطالبُ، لا كما يُولِّدهُ المولِّدُ العشوائيُّ: مزامنةُ سرٍّ
        /// من مصدرٍ خارجيِّ (دفترِ المشتركين مثلاً) تحتاجُ أن تكتبَ قيمةً بعينِها، والتفافُها
        /// على «إعادةِ تعيينٍ» عشوائيَّةٍ يُبدِّلُ السرَّ إلى شيءٍ لا يعرفُهُ أحدٌ ويُبقيَ
        /// شكوى المشتركِ كما هي. الكتابةُ هي الكتابةُ الواحدةُ نفسها: بصمةٌ في القاعدةِ
        /// وسطرُ Cleartextَ في radcheck باسمِ الفاعلِ، لا نسخةٌ ثانيةٌ تنسى واحداً منها.
        /// والجوابُ لا يحملُ الكلمةَ لأنَّ صاحبَ الطلبِ كتبَها — فلا تسريبَ من منفذٍ
        /// يردُّ ما أُرسِلَ إليهِ، ولا قيمةَ في سجلٍّ لأنَّ السجلَ يعدُّ المحارفَ لا يجمعُها.
        /// </summary>
        public Task<ClientResetResult> SetClientPasswordAsync(int clientId, string password, string via)
            => ApplyClientPasswordAsync(clientId, password, via, "SetPassword", false);

        private async Task<ClientResetResult> ApplyClientPasswordAsync(
            int clientId, string newPassword, string via, string auditAction, bool reveal)
        {
            var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == clientId);

            if (client == null) return null;

            client.Password = _password.Hash(newPassword);
            await _db.SaveChangesAsync();

            var radiusOk = await SyncClientPasswordAsync(client, newPassword);

            var gate = await StateAsync("client", client.Username);
            var cleared = (gate.Locked || gate.Attempts > 0)
                ? await UnlockAsync("client", client.Username)
                : 0;

            await _audit.Log(auditAction, "Client", client.Id,
                $"{(reveal ? "إعادة تعيين" : "ضبط")} كلمة مرور عبر {via}: {client.Username} — " +
                $"{newPassword.Length} محرفاً، " +
                (radiusOk ? "وامتدّت إلى RADIUS" : "تعذّرت مزامنة RADIUS، كلمة الإنترنت بقيت القديمة") +
                (cleared > 0
                    ? (gate.Locked ? $"، وفُكّ قفلُه بعد {gate.Attempts} محاولة فاشلة"
                                   : $"، وصُفِّر عدّاده بعد {gate.Attempts} محاولة فاشلة")
                    : ""));

            return new ClientResetResult
            {
                Username = client.Username,
                NewPassword = reveal ? newPassword : null,
                RadiusSynced = radiusOk,
                WasLocked = cleared > 0 && gate.Locked,
                ClearedAttempts = cleared > 0 ? gate.Attempts : 0
            };
        }

        private static string Cut(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return value.Length <= max ? value : value.Substring(0, max - 1) + "…";
        }
    }
}
