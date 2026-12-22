using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    /// <summary>
    /// التوثيقُ الخطويُّ للموظفين (البند 4.5): كلمةُ السرِّ لا تكفي وحدها حين يسرقُها
    /// صائدُ كلماتٍ، فالبابُ الثاني رمزٌ في جوالِ صاحبِ الحسابِ لا يعرفُهُ أحدٌ سواهُ.
    ///
    /// أربعُ قواعدَ تحكمُ هذا الملف:
    /// 1) **اختيارٌ لا فرض**. لا صفَّ هنا إلا لمن طلبَ البابَ الثاني بنفسِهِ، ولا شاشةٍ
    ///    تُرسلُ رمزاً لحسابٍ لم يُفعّلْهُ: لوحةٌ بسبعةِ موظفينَ لا تُقامرُ بإقفالِ نفسِها
    ///    على نفسها، وثمنُ القفلِ الخطأِ بوابةٌ مغلقةٌ بلا بديل.
    /// 2) **لا توكنَ ناقص**. بين كلمةِ السرِّ والرمزِ لا تُصدِرُ المنصّةُ جلسةً نصفَ
    ///    مصادَقةٍ تنتظرُ التمام: تُصدِرُ ورقةً لا تفتحُ باباً ولا تُقبَلُ على أيِّ منفذٍ
    ///    آخر. توكنٌ يُصدَرُ قبلَ الرمزِ يعني أنَّ كلَّ شاشةٍ في النظامِ يجبُ أن تسألَ
    ///    «هل اكتملَ الدخول؟» — ونسيانُ سؤالٍ واحدٍ منها ثقبٌ لا يُرى.
    /// 3) **السرُّ لا يخرج**. يُخزَّنُ مشفّراً بـ<see cref="SecretProtector"/> كما تُخزَّنُ
    ///    أسرارُ الأجهزة، ورموزُ الاسترجاعِ تُخزَّنُ بصماتُها كما تُخزَّنُ بصماتُ روابطِ
    ///    التفعيل. لا واحدَ منهما يُطرَزُ في سجلٍّ ولا يظهرُ في جوابٍ غيرِ جوابِهِ مرةً واحدة.
    /// 4) **كلُّ خطوةٍ مسموعةٌ، ومسارُ الكسرِ مكتوبٌ**. تفعيلٌ وإلغاءٌ واسترجاعٌ وسقفُ
    ///    محاولاتٍ — كلُّها في سجلِّ الأمانِ باسمِ صاحبِ الحسابِ وعنوانِهِ. ومن ضاعَ جوالُهُ
    ///    أو ضاعتْ حلقةُ مفاتيحِ التشفيرِ فبابُهُ في docs/runbooks/security-incident.md §١١،
    ///    وهو مسارُ صلاحيةِ قاعدةٍ لا منفذُ API: لا يُفتَحُ بابٌ ثانٍ للوحةٍ بمنفذٍ يُغلقُها.
    /// </summary>
    public class TwoFactorService
    {
        /// <summary>عمرُ ورقةِ طلبِ الرمزِ بالدقائق: أطولُ من دقيقةِ كتابةٍ، أقصرُ من جلسةٍ تُترَكُ مفتوحة.</summary>
        public const int ChallengeMinutes = 5;

        /// <summary>رموزٌ خاطئةٌ على الورقةِ الواحدةِ قبلَ أن تموت: سِتُّ خاناتٍ لا تُجَرَّبُ بلا سقف.</summary>
        public const int MaxCodeAttemptsPerChallenge = 5;

        public const int RecoveryCodeCount = 10;

        /// <summary>
        /// نافذةُ الحداثةِ لخطواتِ التفعيلِ والإلغاء: جلسةٌ سرقتَها قبلَ ساعتينَ لا تمنحُ
        /// صاحبَها حقَّ نزعِ البابِ الثاني عن حسابِهِ ولا حقَّ تثبيتِ بابٍ جديد.
        /// </summary>
        public const int SensitiveWindowMinutes = 15;

        /// <summary>مفتاحُ عدّادِ القفلِ لرموزِ الدخولِ في جدولِ AuthLockouts — لا يُخلَطُ بعدّادِ كلمةِ السرّ.</summary>
        public const string LockoutAccountType = "totp";

        public const string DefaultIssuer = "ShamSTC";

        /// <summary>تُعرَضُ عندَها لافتةُ «جدِّدْ رموزَكَ» في الشاشة.</summary>
        public const int RecoveryWarnAt = 3;

        /// <summary>أبجديةُ رموزِ الاسترجاع: بلا I و L و O وبلا 0 و 1 — حرفٌ لا يُلغَزُ عندَ القراءة.</summary>
        public const string RecoveryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

        private const string WrongCode = "رمزُ التوثيقِ غيرُ صحيح.";
        private const string UnreadableSecret =
            "تعذّرَ قراءةُ سرِّ التوثيقِ لهذا الحساب — تغيّرتْ مفاتيحُ التشفير. " +
            "استخدِم رمزَ استرجاعٍ أو راجع docs/runbooks/security-incident.md.";

        private readonly AppDbContext _db;
        private readonly SecretProtector _secrets;
        private readonly AuthSecurityService _guard;
        private readonly AuditService _audit;
        private readonly ILogger<TwoFactorService> _logger;
        private readonly string _issuer;

        public TwoFactorService(AppDbContext db, SecretProtector secrets, AuthSecurityService guard,
            AuditService audit, IConfiguration config = null, ILogger<TwoFactorService> logger = null)
        {
            _db = db;
            _secrets = secrets;
            _guard = guard;
            _audit = audit;
            _logger = logger ?? NullLogger<TwoFactorService>.Instance;
            var configured = config?["TwoFactor:Issuer"];
            _issuer = string.IsNullOrWhiteSpace(configured) ? DefaultIssuer : configured.Trim();
        }

        public string Issuer => _issuer;

        // ------------------------------------------------------------------- القراءة

        public sealed class Status
        {
            public bool Enabled { get; set; }
            public DateTime? EnabledAt { get; set; }
            public int RecoveryRemaining { get; set; }
            public int RecoveryTotal { get; set; } = RecoveryCodeCount;
            public string Issuer { get; set; }
        }

        /// <summary>هل للبابِ الثاني صاحبٌ الآن؟ سؤالٌ واحدٌ في كلِّ دخولٍ فلا يُسألُ مرّتين.</summary>
        public async Task<bool> IsEnabledAsync(int userId) =>
            await _db.UserTwoFactors.AnyAsync(t => t.UserId == userId && t.IsEnabled);

        public async Task<Status> StatusAsync(int userId)
        {
            var card = await _db.UserTwoFactors.AsNoTracking().FirstOrDefaultAsync(t => t.UserId == userId);
            return new Status
            {
                Enabled = card?.IsEnabled == true,
                EnabledAt = card?.EnabledAt,
                Issuer = _issuer,
                RecoveryRemaining = card?.IsEnabled == true
                    ? await _db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAt == null)
                    : 0
            };
        }

        // ------------------------------------------------------------------ التفعيل

        public sealed class Result
        {
            public bool Ok { get; set; }
            public string Message { get; set; }

            /// <summary>سرٌّ بصيغة Base32 — يظهرُ مرةً واحدةً في شاشةِ التفعيل.</summary>
            public string Secret { get; set; }
            public string Uri { get; set; }

            /// <summary>رموزُ الاسترجاعِ النصّية: تُرى مرةً واحدةً ثم لا سبيلَ إلى استخراجِها.</summary>
            public string[] Codes { get; set; }

            public int RecoveryRemaining { get; set; } = -1;

            public static Result Fail(string message) => new() { Ok = false, Message = message };
            public static Result Pass(string message = null) => new() { Ok = true, Message = message };
        }

        /// <summary>
        /// خطوةٌ أولى: سرٌّ معلَّقٌ لا يفتحُ شيئاً حتى يُثبتَ صاحبُ الحسابِ أنهُ يستطيعُ
        /// توليدَ رمزٍ منهُ. إعادةُ الطلبِ تبدّلُ السرَّ لا تضيفُ آخر: لا يبقى في القاعدةِ
        /// مفتاحٌ نصفُ منسيٍّ من محاولةٍ سابقة.
        /// </summary>
        public async Task<Result> StartSetupAsync(User user, string ip)
        {
            var stale = await StaleSessionAsync(user, "بدءُ تفعيلِ التوثيقِ الخطويّ");
            if (stale != null) return stale;

            var card = await CardAsync(user.Id);
            if (card != null && card.IsEnabled)
                return Result.Fail("التوثيقُ الخطويُّ مُفعَّلٌ لهذا الحساب — ألغِهِ أولاً ثم أعدْ التفعيلَ من جديد.");

            var secret = TotpService.NewSecret();
            var now = DateTime.Now;
            if (card == null)
            {
                card = new UserTwoFactor
                {
                    UserId = user.Id,
                    SecretCipher = _secrets.Protect(secret),
                    IsEnabled = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _db.UserTwoFactors.Add(card);
            }
            else
            {
                card.SecretCipher = _secrets.Protect(secret);
                card.UpdatedAt = now;
            }

            await _db.SaveChangesAsync();
            await _audit.LogSecurity("TwoFactorSetupStarted", "Success",
                "بدءُ تفعيلِ التوثيقِ الخطويّ لحساب: " + user.Username + " — سرٌّ معلَّقٌ لم يُفعَّلْ بعد",
                "Auth", user.Id, asUsername: user.Username);

            return new Result
            {
                Ok = true,
                Secret = secret,
                Uri = TotpService.ProvisioningUri(_issuer, user.Username, secret)
            };
        }

        /// <summary>
        /// الخطوةُ الثانيةُ والأخيرة: لا يُغلَقُ البابُ على صاحبِهِ قبلَ أن يبرهنَ أنه يستطيعُ
        /// فتحَهُ. معَها تُولَّدُ رموزُ الاسترجاعِ العشرةُ وتُرى نصّاً مرةً واحدة.
        /// </summary>
        public async Task<Result> ConfirmSetupAsync(User user, string code, string ip)
        {
            var stale = await StaleSessionAsync(user, "تأكيدُ تفعيلِ التوثيقِ الخطويّ");
            if (stale != null) return stale;

            var card = await CardAsync(user.Id);
            if (card == null)
                return Result.Fail("لم يبدأْ هذا الحسابُ تفعيلَ التوثيقِ الخطويّ — اطلبْ «بدءُ التفعيل» أولاً.");
            if (card.IsEnabled)
                return Result.Fail("التوثيقُ الخطويُّ مُفعَّلٌ بالفعل.");

            var secret = _secrets.Unprotect(card.SecretCipher);
            if (string.IsNullOrEmpty(secret)) return Result.Fail(UnreadableSecret);

            if (!TotpService.TryMatch(secret, code, TotpService.CurrentStep(), out var step))
            {
                await NoteCodeFailureAsync(user.Username, "تأكيدُ التفعيلِ برمزٍ خاطئ", ip);
                return Result.Fail(WrongCode);
            }

            var now = DateTime.Now;
            card.IsEnabled = true;
            card.EnabledAt = now;
            card.UpdatedAt = now;
            card.LastUsedStep = step;

            var codes = IssueRecoveryCodes(user.Id, now);
            await _db.SaveChangesAsync();

            await _audit.LogSecurity("TwoFactorEnabled", "Success",
                $"تفعّلَ التوثيقُ الخطويُّ لحساب: {user.Username} — {codes.Length} رمزَ استرجاعٍ صُدرت",
                "Auth", user.Id, asUsername: user.Username);

            return new Result
            {
                Ok = true,
                Codes = codes,
                RecoveryRemaining = codes.Length,
                Message = "فُعِّلَ التوثيقُ الخطويّ. احفظْ رموزَ الاسترجاعِ في مكانٍ لا يفتحُهُ جوالُك."
            };
        }

        /// <summary>
        /// نزعُ البابِ الثاني: يحتاجُ رمزاً حيّاً من الجوالِ أو رمزَ استرجاعٍ صحيح —
        /// لا يكفي توكنٌ مسروقٌ ليُعيدَ الحسابَ إلى كلمةِ سرٍّ واحدة. والبطاقةُ كلُّها تُمحى
        /// لا تُطفَأ: من استرجعَ جوالَهُ بعدَ إلغاءٍ لا يدخلُ على سرٍّ نصْفِ معرفة، بل يبدأُ
        /// من شاشةِ QR جديدة.
        /// </summary>
        public async Task<Result> DisableAsync(User user, string code, string ip)
        {
            var stale = await StaleSessionAsync(user, "إلغاءُ التوثيقِ الخطويّ");
            if (stale != null) return stale;

            var card = await CardAsync(user.Id);
            if (card == null || !card.IsEnabled)
                return Result.Fail("التوثيقُ الخطويُّ غيرُ مُفعَّلٍ لهذا الحساب.");

            var via = await ProofAsync(user.Id, card, code);
            if (via == null)
            {
                await NoteCodeFailureAsync(user.Username, "محاولةُ إلغاءٍ بلا برهان", ip);
                return Result.Fail(WrongCode);
            }

            await _db.TwoFactorRecoveryCodes
                .Where(c => c.UserId == user.Id)
                .ExecuteDeleteAsync();
            _db.UserTwoFactors.Remove(card);
            await _db.SaveChangesAsync();

            await _audit.LogSecurity("TwoFactorDisabled", "Success",
                $"أُلغيَ التوثيقُ الخطويُّ لحساب: {user.Username} — ببرهانِ {via}، ومُحِيَت " +
                $"{RecoveryCodeCount} رمزَ استرجاعٍ معَ السرّ",
                "Auth", user.Id, asUsername: user.Username);

            return Result.Pass("أُلغيَ التوثيقُ الخطويُّ، وصارَ دخولُكَ بكلمةِ سرِّك وحدَها.");
        }

        /// <summary>
        /// مجموعةُ رموزٍ جديدة: تُمحى القديمةُ كلُّها — مستعملةً كانتْ أو لا — لأنَّ «عشرةً
        /// في الجيبِ مع عشرةٍ في السجلِّ» لا تُعرَفُ إحداها من الأخرى عندَ الشكّ.
        /// </summary>
        public async Task<Result> RegenerateRecoveryAsync(User user, string code, string ip)
        {
            var stale = await StaleSessionAsync(user, "تجديدُ رموزِ الاسترجاع");
            if (stale != null) return stale;

            var card = await CardAsync(user.Id);
            if (card == null || !card.IsEnabled)
                return Result.Fail("لا رموزَ استرجاعٍ لحسابٍ بلا توثيقٍ خطويّ.");

            var via = await ProofAsync(user.Id, card, code);
            if (via == null)
            {
                await NoteCodeFailureAsync(user.Username, "محاولةُ تجديدِ رموزٍ بلا برهان", ip);
                return Result.Fail(WrongCode);
            }

            await _db.TwoFactorRecoveryCodes
                .Where(c => c.UserId == user.Id)
                .ExecuteDeleteAsync();
            var issued = IssueRecoveryCodes(user.Id, DateTime.Now);
            await _db.SaveChangesAsync();

            await _audit.LogSecurity("TwoFactorRecoveryIssued", "Success",
                $"جدَّدَ {user.Username} رموزَ الاسترجاعِ ({issued.Length} رمزاً) — ببرهانِ {via}",
                "Auth", user.Id, asUsername: user.Username);

            return new Result
            {
                Ok = true,
                Codes = issued,
                RecoveryRemaining = issued.Length,
                Message = "صارتْ لكَ عشرةُ رموزٍ جديدة — القديمةُ لا تفتحُ شيئاً بعدَ الآن."
            };
        }

        // ------------------------------------------------------------------- الدخول

        public sealed class Challenge
        {
            public string Token { get; set; }
            public int ExpiresInSeconds { get; set; } = ChallengeMinutes * 60;
        }

        public sealed class Verification
        {
            public bool Accepted { get; set; }
            public string Message { get; set; }

            /// <summary>totp | recovery — تُكتبُ في السجلِّ وفي الجوابِ لتعرفَ الشاشةُ ما الذي فتحَ الباب.</summary>
            public string Method { get; set; }

            /// <summary>صفٌّ متتبَّعٌ من Users ليُحدَّثَ «آخرُ دخولٍ» في نفسِ الرحلة.</summary>
            public User User { get; set; }

            public int RecoveryRemaining { get; set; } = -1;

            public static Verification Fail(string message) => new() { Accepted = false, Message = message };
        }

        /// <summary>
        /// كلمةُ السرِّ صحّتْ، والبابُ الثاني مُفعَّلٌ: ورقةٌ قصيرةُ العمرِ لا توكن.
        /// القديمةُ من أوراقِ الحسابِ تُمحى هنا لا بعدَ التحقق: لا يبقى للورقةِ الثانيةِ
        /// طريقٌ إلى نفسِ الباب، فأيُّ ورقةٍ حيّةٍ فرصةٌ إضافيةٌ لمن قرأَ إحداها.
        /// </summary>
        public async Task<Challenge> IssueChallengeAsync(User user, string ip)
        {
            var now = DateTime.Now;

            await _db.TwoFactorChallenges
                .Where(c => c.UserId == user.Id && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now));

            // لا تزدهرُ الجداولُ بالشواهدِ الميتة: ما استُهلكَ قبلَ يومٍ لا سؤالَ عليهِ.
            await _db.TwoFactorChallenges
                .Where(c => c.UsedAt != null && c.CreatedAt < now.AddDays(-1))
                .ExecuteDeleteAsync();

            var token = AuthSecurityService.NewToken();
            _db.TwoFactorChallenges.Add(new TwoFactorChallenge
            {
                TokenHash = AuthSecurityService.HashToken(token),
                UserId = user.Id,
                Username = user.Username,
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(ChallengeMinutes)
            });
            await _db.SaveChangesAsync();

            await _audit.LogSecurity("TwoFactorChallengeIssued", "Success",
                $"طُلِبَ رمزُ توثيقٍ لحساب: {user.Username} بعدَ كلمةِ سرٍّ صحيحة",
                "Auth", user.Id, asUsername: user.Username);

            return new Challenge { Token = token };
        }

        /// <summary>
        /// البابُ الثاني: رمزٌ من الجوالِ أو رمزُ استرجاع. الورقةُ تموتُ بخامسةِ رمزٍ خاطئٍ
        /// وبانتهاءِ دقائقِها الخمس، والاسمُ كلُّهُ يُقفلُ بقفلِ المحاولاتِ نفسِهِ الذي
        /// يُقفلُ كلمةَ السرّ — لأنَّ رمزاً سِتَّ خاناتٍ لا يُخْمَنُ بلا سقف.
        /// </summary>
        public async Task<Verification> VerifyAsync(string token, string code, string ip)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
                return Verification.Fail(DeadPaper);

            var hash = AuthSecurityService.HashToken(token.Trim());
            var challenge = await _db.TwoFactorChallenges.FirstOrDefaultAsync(c => c.TokenHash == hash);
            if (challenge == null) return Verification.Fail(DeadPaper);

            var now = DateTime.Now;
            if (challenge.UsedAt != null)
                return Verification.Fail("استُعملت هذه الورقة — أعدِ تسجيلَ الدخول.");
            if (challenge.ExpiresAt <= now)
                return Verification.Fail("انتهت صلاحيةُ طلبِ الرمز — أعدِ تسجيلَ الدخول.");
            if (challenge.Attempts >= MaxCodeAttemptsPerChallenge)
            {
                challenge.UsedAt = now;
                challenge.UsedIp = Cut(ip, 45);
                await _db.SaveChangesAsync();
                return Verification.Fail("كثرت الرموزُ الخاطئة على هذا الطلب — أعدِ تسجيلَ الدخول.");
            }

            var gate = await _guard.StateAsync(LockoutAccountType, challenge.Username);
            if (gate.Locked)
            {
                await _audit.LogSecurity("TwoFactorLocked", "Denied",
                    $"دخولٌ على حسابٍ مقفلٍ برمزِ التوثيق: {challenge.Username} — " +
                    $"{gate.Attempts} محاولةً سابقةً، ويتبقى {gate.MinutesLeft} دقيقة",
                    "Auth", challenge.UserId, asUsername: challenge.Username);
                return Verification.Fail("الحسابُ مقفلٌ مؤقتاً بعدَ رموزٍ خاطئةٍ متكررة — أعدِ المحاولةَ بعد " +
                    $"{gate.MinutesLeft} دقيقة أو راجعِ الإدارة.");
            }

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == challenge.UserId);
            if (user == null)
                return Verification.Fail("لم يعدْ هذا الحسابُ موجوداً في النظام.");
            if (!string.Equals(user.Status, "Active", StringComparison.Ordinal))
            {
                await _audit.LogSecurity("TwoFactorBlocked", "Denied",
                    $"رمزُ توثيقٍ على حسابٍ موقوف: {user.Username} (الحالة: {user.Status})",
                    "Auth", user.Id, asUsername: user.Username);
                return Verification.Fail("الحسابُ موقوفٌ — راجعِ الإدارة.");
            }

            var card = await CardAsync(user.Id);
            if (card == null || !card.IsEnabled)
            {
                // أُلغيَ البابُ الثاني بين الورقةِ والرمزِ (مسارُ الكسرِ في الدليلِ غالباً):
                // لا يدخلُ أحدٌ برمزٍ على بابٍ أُغلق، ولا يُترَكُ الطلبُ معلَّقاً بلا جواب.
                challenge.UsedAt = now;
                challenge.UsedIp = Cut(ip, 45);
                await _db.SaveChangesAsync();
                return Verification.Fail("أُلغيَ التوثيقُ الخطويُّ لهذا الحسابِ أثناءَ الطلبِ — ادخلْ بكلمةِ سرِّك.");
            }

            var secret = _secrets.Unprotect(card.SecretCipher);
            var unreadable = string.IsNullOrEmpty(secret);

            if (!unreadable && TotpService.TryMatch(secret, code, TotpService.CurrentStep(), out var step))
            {
                if (card.LastUsedStep.HasValue && step <= card.LastUsedStep.Value)
                {
                    await NoteCodeFailureAsync(user.Username, "رمزٌ مُعادٌ بعدَ استهلاكِهِ", ip, challenge);
                    return Verification.Fail(
                        "هذا الرمزُ استُعملَ قبلَ أقلَّ من دقيقة — انتظرِ الرمزَ التالي في التطبيق.");
                }

                card.LastUsedStep = step;
                card.UpdatedAt = now;
                await ConsumeAsync(challenge, ip, now);
                await _guard.NoteSuccessAsync(LockoutAccountType, user.Username);

                await _audit.LogSecurity("TwoFactorVerified", "Success",
                    $"دخولُ موظفٍ برمزِ توثيقٍ من الجوال: {user.Username}",
                    "Auth", user.Id, asUsername: user.Username);

                return new Verification { Accepted = true, Method = "totp", User = user };
            }

            var recovered = await ConsumeRecoveryAsync(user.Id, code, ip, now);
            if (recovered.HasValue)
            {
                await ConsumeAsync(challenge, ip, now);
                await _guard.NoteSuccessAsync(LockoutAccountType, user.Username);

                await _audit.LogSecurity("TwoFactorRecoveryUsed", "Success",
                    $"دخولُ {user.Username} برمزِ استرجاعٍ مرّةً واحدة — بقيَ {recovered.Value} من " +
                    $"{RecoveryCodeCount} رمزاً. على صاحبِ الحسابِ أن يُعيدَ البابَ الثاني أو يجدِّدَ رموزَهُ.",
                    "Auth", user.Id, asUsername: user.Username);

                return new Verification
                {
                    Accepted = true,
                    Method = "recovery",
                    User = user,
                    RecoveryRemaining = recovered.Value
                };
            }

            if (unreadable)
            {
                // حلقةُ المفاتيحِ تغيّرت: لا سبيلَ إلى تفكيكِ السرّ، ولا يجوزُ أن يُحاسَبَ
                // صاحبُ الحسابِ على عطلٍ في السيرفرِ فيُغلَقَ بابُهُ بقفلِ التخمين.
                await _audit.LogSecurity("TwoFactorSecretUnreadable", "Denied",
                    "تعذّرَ تفكيكُ سرِّ التوثيقِ لحساب: " + user.Username + " — تغيّرتْ حلقةُ مفاتيحِ DataProtection. " +
                    "لا يدخلُ رمزٌ من الجوالِ بعدَ الآن؛ الباقي رمزُ استرجاعٍ أو مسارُ §١١ في الدليل.",
                    "Auth", user.Id, asUsername: user.Username);
                _logger.LogWarning(
                    "TwoFactor: سرُّ التوثيقِ لحساب {User} لم يُفكَّ — حلقةُ DataProtection تغيّرتْ أو ضاعت.",
                    user.Username);
                return Verification.Fail(UnreadableSecret);
            }

            await NoteCodeFailureAsync(user.Username, "رمزُ توثيقٍ خاطئ", ip, challenge);
            return Verification.Fail(WrongCode);
        }

        // ------------------------------------------------------------------- البنية

        private const string DeadPaper = "ورقةُ طلبِ الرمزِ غيرُ صالحة — أعدِ تسجيلَ الدخول.";

        private static string Cut(string value, int max) =>
            string.IsNullOrEmpty(value) ? value : (value.Length <= max ? value : value.Substring(0, max - 1));

        private async Task<UserTwoFactor> CardAsync(int userId) =>
            await _db.UserTwoFactors.FirstOrDefaultAsync(t => t.UserId == userId);

        /// <summary>
        /// خطوةُ التفعيلِ والإلغاءِ لا تُقبَلُ على جلسةٍ قديمة: كلمةُ السرِّ والرمزُ في يدٍ
        /// واحدةٍ تكفيانِ لتثبيتِ بابٍ ثانٍ أو هدمِهِ، لكنَّ جلسةً مسروقةً منذَ ساعاتٍ لا تكفي.
        /// </summary>
        private async Task<Result> StaleSessionAsync(User user, string what)
        {
            // LastLogin يُقارَنُ بساعةِ الخادمِ المحليّةِ كما كُتِبَ وقتَ الدخولِ لا غير:
            // مزجُ UTC مع قيمةٍ مكتوبةٌ Now كانَ سيجعلُ كلَّ دخولٍ «قديماً» على سيرفرِ +03.
            if (user.LastLogin.HasValue &&
                DateTime.Now - user.LastLogin.Value <= TimeSpan.FromMinutes(SensitiveWindowMinutes))
                return null;

            var age = user.LastLogin.HasValue
                ? $"{(int)(DateTime.Now - user.LastLogin.Value).TotalMinutes} دقيقة"
                : "لا دخولَ مسجَّل";

            await _audit.LogSecurity("TwoFactorSetupStale", "Denied",
                $"{what} على جلسةٍ قديمة: {user.Username} — آخرُ دخولٍ قبلَ {age}",
                "Auth", user.Id, asUsername: user.Username);
            return Result.Fail($"أعدِ تسجيلَ الدخولِ أولاً: {what} لا يُقبَلُ على جلسةٍ عمرُها أكثرَ من " +
                $"{SensitiveWindowMinutes} دقيقة.");
        }

        /// <summary>برهانٌ على أنَّ صاحبَ الجلسةِ يملكُ الجوال: رمزٌ حيّ أو رمزُ استرجاعٍ لم يُستهلك.</summary>
        private async Task<string> ProofAsync(int userId, UserTwoFactor card, string code)
        {
            var secret = _secrets.Unprotect(card.SecretCipher);
            if (!string.IsNullOrEmpty(secret) &&
                TotpService.TryMatch(secret, code, TotpService.CurrentStep(), out _)) return "totp";
            return await RecoveryMatchesAsync(userId, code) ? "recovery" : null;
        }

        private async Task<bool> RecoveryMatchesAsync(int userId, string rawCode)
        {
            var normalized = NormalizeRecoveryCode(rawCode);
            if (normalized == null) return false;
            return await _db.TwoFactorRecoveryCodes.AnyAsync(c =>
                c.UserId == userId && c.UsedAt == null &&
                c.CodeHash == AuthSecurityService.HashToken(normalized));
        }

        private async Task ConsumeAsync(TwoFactorChallenge challenge, string ip, DateTime now)
        {
            challenge.UsedAt = now;
            challenge.UsedIp = Cut(ip, 45);
            await _db.SaveChangesAsync();
        }

        private async Task NoteCodeFailureAsync(string username, string reason, string ip,
            TwoFactorChallenge challenge = null)
        {
            var onPaper = 0;
            if (challenge != null)
            {
                challenge.Attempts++;
                challenge.UsedIp = Cut(ip, 45);
                if (challenge.Attempts >= MaxCodeAttemptsPerChallenge) challenge.UsedAt = DateTime.Now;
                await _db.SaveChangesAsync();
                onPaper = challenge.Attempts;
            }

            var after = await _guard.NoteFailureAsync(LockoutAccountType, username, ip);
            if (after.JustLocked)
                await _audit.LogSecurity("TwoFactorAccountLocked", "Denied",
                    $"قفلٌ مؤقّتٌ لحساب {username} بعدَ {after.Attempts} رمزِ توثيقٍ خاطئ — {reason}",
                    "Auth", 0, asUsername: username);
            else
                await _audit.LogSecurity("TwoFactorFailed", "Failed",
                    $"{reason} لحساب: {username} — المحاولة {after.Attempts} من " +
                    $"{AuthSecurityService.MaxFailures}، وعلى هذه الورقة {onPaper} من {MaxCodeAttemptsPerChallenge}",
                    "Auth", 0, asUsername: username);
        }

        private async Task<int?> ConsumeRecoveryAsync(int userId, string rawCode, string ip, DateTime now)
        {
            var normalized = NormalizeRecoveryCode(rawCode);
            if (normalized == null) return null;

            var hash = AuthSecurityService.HashToken(normalized);
            var row = await _db.TwoFactorRecoveryCodes
                .FirstOrDefaultAsync(c => c.UserId == userId && c.UsedAt == null && c.CodeHash == hash);
            if (row == null) return null;

            row.UsedAt = now;
            row.UsedIp = Cut(ip, 45);
            await _db.SaveChangesAsync();
            return await _db.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == userId && c.UsedAt == null);
        }

        private string[] IssueRecoveryCodes(int userId, DateTime now)
        {
            var codes = new string[RecoveryCodeCount];
            for (var i = 0; i < codes.Length; i++)
            {
                codes[i] = NewRecoveryCode();
                _db.TwoFactorRecoveryCodes.Add(new TwoFactorRecoveryCode
                {
                    UserId = userId,
                    // البصمةُ على المطبَّعِ لا على المعروض: الشرطةُ تُطرَأُ على الورقةِ لتُقرأ،
                    // فمَن كتبَ الرمزَ من دفترٍ بلا شرطةٍ يجدُ البابَ مفتوحاً لا مغلقاً.
                    CodeHash = AuthSecurityService.HashToken(NormalizeRecoveryCode(codes[i])),
                    CreatedAt = now
                });
            }

            return codes;
        }

        /// <summary>
        /// رمزُ استرجاع: عشرةُ محارفَ من أبجديةٍ لا لبسَ فيها — لا I ولا O ولا صفر. تُقرَأُ
        /// على الهاتفِ أو تُنسخُ من دفتر، فلا يجوزُ أن يختلفَ «0» عن «O» في بابٍ أخير.
        /// عشرةُ محارفَ على 31 رمزاً تُعطي نحوَ 50 بتّاً، وهي مرّةٌ واحدةٌ خلفَ كلمةِ سرٍّ
        /// صحيحةٍ وسقفِ خمسِ محاولاتٍ على الورقةِ. الاختيارُ بـGetInt32 لا بقسمةِ بايتٍ على 31:
        /// بقيةُ 256÷31 تمنحُ ثمانيةَ رموزٍ احتمالاً أعلى، وبابٌ أخيرٌ لا يُبنى على تحيّزٍ
        /// يُنقصُ البتاتَ حينَ يُفترضُ أن تُعَدَّ كاملةً.
        /// </summary>
        public static string NewRecoveryCode()
        {
            var text = new StringBuilder(11);
            for (var i = 0; i < 10; i++)
            {
                if (i == 5) text.Append('-');
                text.Append(RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)]);
            }
            return text.ToString();
        }

        /// <summary>
        /// التطبيعُ للحفظِ والمقارنةِ معاً: الشرطةُ والمسافةُ لا تدخلانِ البصمة، والكبيرُ
        /// والصغيرُ سواء. غيرُ عشرةِ محارفَ أبجديّةٍ رقميّةٍ لا يُقبَل: لا يُصحَّحُ «0» إلى «O»
        /// لأنَّ باباً يقبلُ التصحيحَ يقبلُ تخمينَ المصحَّح.
        /// </summary>
        public static string NormalizeRecoveryCode(string raw)
        {
            var text = (raw ?? string.Empty).Trim().ToUpperInvariant()
                .Replace(" ", "").Replace("-", "");
            if (text.Length != 10) return null;
            foreach (var c in text)
            {
                if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') continue;
                return null;
            }
            return text;
        }
    }
}
