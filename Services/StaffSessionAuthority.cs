using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    /// <summary>
    /// حارسُ الجلساتِ الموظفية: يقفُ داخلَ قناةِ التحقّقِ من التوكن، فلا يصلُ طلبٌ إلى
    /// متحكّمٍ إلا بعدَ أن تُقرأَ بطاقةُ صاحبِهِ من جدولِ الموظفينَ في تلكَ اللحظة.
    ///
    /// لِمَ حارسٌ لا توكنٌ أقصر؟ لأنَّ التوقيعَ يُثبتُ مصدرَ الورقةِ لا حالتَها: موظفٌ
    /// نُزِعَ دورُهُ أو حُذفَ حسابُهُ تبقى ورقتُهُ موقّعةً صحيحةً حتى آخرِ دقيقةٍ من
    /// عُمرِها، وكانَ تجاوزُ الإدارةِ في HasPermissionAttribute يقرؤُ الدورَ منَ الورقةِ
    /// نفسها فيمنحُ كلَّ شيءٍ لمن لم يعدْ صاحِبَ شيء. تقصيرُ عمرِ الجلسةِ رقمٌ في
    /// الإعداداتِ لا يُخفّضُ هذا الخطرَ ولا يرفَعُه: ساعاتٌ قليلةٌ أو دقائقُ خمس، والثغرةُ
    /// قائمةٌ في الحالتينِ لمن يملكُ الورقة.
    ///
    /// لِمَ يعملُ على كلِّ نسخةٍ من التطبيق؟ لأنَّ مصدرَ القرارِ جدولٌ مشتركٌ لا ذاكرةٌ
    /// محليّة: من خُفّضَتْ صلاحياتُهُ سُحِبَتْ جلستُهُ على النسخةِ التي كتبتْ وعلى
    /// الأخرى في الطلبِ التالي، بلا رسالةٍ بينَ النسخِ ولا مفتاحٍ يُعادُ توزيعُه.
    ///
    /// ما لا يمسّهُ الحارس: توكناتُ بوابةِ العميلِ (نوعُها client) لا تُقرأُ لها صفّةٌ
    /// أصلاً، فجلساتُ المشتركينَ لا تتأثّرُ بإيقافِ موظفٍ ولا بإعادةِ توزيعِ الأدوار.
    /// </summary>
    public sealed class StaffSessionAuthority
    {
        private readonly AppDbContext _context;
        private readonly ILogger<StaffSessionAuthority> _logger;

        public StaffSessionAuthority(AppDbContext context, ILogger<StaffSessionAuthority> logger = null)
        {
            _context = context;
            _logger = logger ?? NullLogger<StaffSessionAuthority>.Instance;
        }

        /// <summary>نتيجةُ السؤالِ عن بطاقةٍ حيّة: ماذا جرى، وهل يُسمَحُ بالطلب؟</summary>
        public enum Fate
        {
            /// <summary>الورقةُ مطابقةٌ للبطاقةِ الحيّة.</summary>
            Live,

            /// <summary>ليست جلسةَ موظفٍ: الحارسُ لا يمسُّ بوابةَ العميل.</summary>
            NotStaff,

            /// <summary>الحسابُ مُحذوف، أو بطاقةُهُ تغيّرتْ بعدَ إصدارِ الورقة.</summary>
            Revoked,

            /// <summary>الحسابُ موقوفٌ عن العملِ وهو موجود.</summary>
            Suspended,

            /// <summary>لا معرّفَ موظفٍ مقروءاً في الورقة.</summary>
            Malformed,

            /// <summary>لم تُقرأِ البطاقةُ الآن، ولا يُمرَّرُ طلبٌ على شكّ.</summary>
            Unreadable
        }

        public sealed class Verdict
        {
            public Fate Fate { get; init; }
            public string Message { get; init; } = "";
            public int UserId { get; init; }

            public bool Allowed => Fate == Fate.Live || Fate == Fate.NotStaff;
        }

        /// <summary>
        /// بطاقةُ الوصولِ كلُّها تُقرَأُ من صفٍّ واحد: الاسمُ والدورُ والحالةُ والمركزُ
        /// ونطاقُه. لا قراءةَ ثانيةَ ولا استطلاعَ جهازٍ هنا، فالسؤالُ عن صفٍّ بمفتاحِهِ
        /// في كلِّ طلبٍ أثقلُ من صلاحيّةٍ تُسألُ عندَ الباب.
        /// </summary>
        public async Task<Verdict> VerifyAsync(ClaimsPrincipal token)
        {
            var type = token?.FindFirst("Type")?.Value;
            if (!string.Equals(type, "employee", StringComparison.OrdinalIgnoreCase))
                return new Verdict { Fate = Fate.NotStaff };

            var raw = token!.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(raw, out var userId))
                return Deny(Fate.Malformed, "توكنُ موظفٍ بلا معرّفٍ مقروء", 0);

            try
            {
                var card = await _context.Users.AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.Username, u.Role, u.Status, u.BranchId, u.BranchScope })
                    .FirstOrDefaultAsync();

                if (card == null)
                    return Deny(Fate.Revoked,
                        $"حسابُ الموظفِ رقم {userId} لم يعد موجوداً في النظام", userId);

                if (!string.Equals(card.Status, "Active", StringComparison.Ordinal))
                    return Deny(Fate.Suspended,
                        $"حسابُ {card.Username} موقوفٌ عن العمل (الحالة: {card.Status})", userId);

                var stamp = JwtService.SessionStamp(
                    card.Username, card.Role, card.Status, card.BranchId, card.BranchScope);
                var carried = token.FindFirst(JwtService.SessionStampClaim)?.Value;

                // الختمُ الغائبُ ورقةٌ من إصدارٍ سابقٍ لا يحملُ بصمةً: تُرفَضُ ولا تُحاوَج.
                // ثمنُها دخولٌ واحدٌ من جديدٍ بعدَ الترقية، لا نافذةُ ساعاتٍ تُختبرُ فيها
                // الثغرةُ على حسابِ مَن يظنُّ أنَّ الإقفالَ تمّ.
                if (!string.Equals(carried, stamp, StringComparison.Ordinal))
                    return Deny(Fate.Revoked,
                        $"تغيّرتْ بطاقةُ {card.Username} بعدَ إصدارِ هذا التوكن", userId);

                return new Verdict { Fate = Fate.Live, UserId = userId };
            }
            catch (Exception ex)
            {
                // القاعدةُ صمّاءَ الآن: لا يُفتَحُ بابٌ لأنَّ السؤالَ تعذّر. النظامُ بلا
                // قاعدةِ موظفيهِ لا يخدمُ أحداً أصلاً، فالسقوطُ إلى الدخولِ أوضحُ وأصدق.
                _logger.LogError(ex,
                    "تعذّرَ التحققُ من جلسةِ الموظفِ رقم {UserId} — لا يُمرَّرُ طلبٌ على شكّ.", userId);
                return Deny(Fate.Unreadable, "تعذّرَ التحققُ من بطاقةِ الموظفِ الآن", userId);
            }
        }

        /// <summary>
        /// نقطةُ الربطِ الواحدة: يستدعيها Startup.cs داخلَ إعدادِ قناةِ التحقّق،
        /// ويستدعيها الاختبارُ على المحقّقِ الحقيقي، فلا ينفصلُ قانونٌ عمّن يطبّقُه.
        /// </summary>
        public static async Task GuardTokenValidatedAsync(TokenValidatedContext context)
        {
            var type = context.Principal?.FindFirst("Type")?.Value;
            if (!string.Equals(type, "employee", StringComparison.OrdinalIgnoreCase))
            {
                // بوابةُ العميلِ لا تُقرأُ لها بطاقةُ موظفٍ ولا تُسحَبُ لها جلسة.
                return;
            }

            var authority = context.HttpContext.RequestServices
                .GetService<StaffSessionAuthority>();
            if (authority == null)
            {
                // حارسٌ غيرُ مسجَّلٍ إعدادٌ مكسورٌ لا بابٌ مفتوح: الورقةُ موقّعةٌ ولا أحدَ
                // يقرأُ صاحبَها، فأسلمُ الردودِ أن يُقالَ للموظفِ ادخلْ من جديد.
                context.Fail("حارسُ الجلساتِ غيرُ مسجَّلٍ في خدماتِ التطبيق");
                return;
            }

            var verdict = await authority.VerifyAsync(context.Principal);
            if (!verdict.Allowed) context.Fail(verdict.Message);
        }

        private Verdict Deny(Fate fate, string message, int userId)
        {
            _logger.LogWarning("سُحِبَت جلسةٌ موظفية ({Fate}): {Message}", fate, message);
            return new Verdict { Fate = fate, Message = message, UserId = userId };
        }
    }
}
