using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// يدُ المالِ تُسألُ من موضعٍ واحدٍ لا من أربعةٍ.
    ///
    /// قبلَ هذا الصنفِ كانَ «من يملكُ أن يُحرِّكَ مالَ غيرِهِ» يُجابُ عنهُ بثلاثةٍ:
    /// <c>users.Role</c> نصّاً في <see cref="BranchScopeService.IsSupervisorRole"/>،
    /// وعلمٌ ناقِلٌ (<c>actorIsSupervisor</c>) تضعُهُ الكنترولراتُ والخدمةُ بقيمةٍ
    /// ثابتةٍ <c>true</c>، وسمةُ بابٍ (<c>settlements.manage</c>) تسمحُ بالطلبِ ولا
    /// تسألُ عن الجيبِ. الثلاثةُ لا تُغلَقُ بيدِ واحدةٍ في شاشةِ الأدوارِ، والردُّ نفسُهُ
    /// يختلفُ بينَ البابِ والخدمةِ لأنَّ لا مصدرَ يسألانِهِ.
    ///
    /// العقدُ هنا: اسمُ الوظيفةِ («Accountant») ليس حقّاً، والحقُّ رمزٌ مكتوبٌ في
    /// الكتالوجِ يُمنَحُ ويُسحَبُ من الشاشةِ نفسِها التي تُسمّي سائرَ الأبوابِ. تُحسَبُ
    /// الرموزُ بـ<see cref="PermissionService.EffectiveCodesAsync"/> — قالبُ الدورِ ∪
    /// منحُ المستخدمِ − منعُهُ — وهي الدالةُ التي يقرأُ منها مرشَّحُ البابِ، فلا يملكُ
    /// موظفٌ في الطلبِ ما لا تسمّيهِ الشاشةُ، ولا يُنكَرُ عليهِ ما سُمِّيَ لهُ.
    ///
    /// تجاوزُ الإدارةِ باقٍ حيثُ كانَ (رمزٌ لكلِّ بابٍ، «Admin» يقرؤُها كلَّها)، لا هنا
    /// تفسيراً للفراغِ: من لا معرّفَ في طلبِهِ لا يتجاوزُ شيئاً، والمسارُ النظاميُّ لا
    /// يعكسُ مالاً لأنَّهُ لا يدَ لهُ تُشهَدُ في السجلِّ.
    /// </summary>
    public static class MoneyAuthority
    {
        /// <summary>
        /// التقييدُ في عهدةِ غيرِ الحاملِ وعكسُ ما فيها: حقٌّ منفصلٌ عن «يُديرُ الصناديقَ»،
        /// فالأولُ يلمسُ دفترَ يدٍ أخرى. يُمنَحُ لمَن يُسألُ عن نقدةِ الشركةِ كلِّها.
        /// </summary>
        public const string CustodyOverride = "cashboxes.custody.override";

        /// <summary>
        /// فرضُ سعرِ صرفٍ غيرُ السعرِ المسجَّلِ في سجلِّ الأسعارِ يومَ التنفيذِ. بلاهِ
        /// يأخذُ القيبانُ سعرَ الدفترِ مهما كتبتِ الشاشةُ، فقيمةُ السندِ لا تُسعَّرُ من
        /// الطلبِ الذي يطلبُها.
        /// </summary>
        public const string RateOverride = "cashboxes.rate.override";

        /// <summary>
        /// الكتابةُ النقديةُ في مركزٍ ليس مركزَ الموظفِ — أيُّ «All» في عمودِ النطاقِ.
        /// القراءةُ تبقى بنطاقِ الموظفِ كما هي، وهذا الرمزُ للسطرِ الذي يتحرَّكُ فيهِ رقمٌ:
        /// الاتساعُ قرارُ مديرٍ يسمّيهِ في الشاشةِ لا نتيجةٌ لضبطِ صفٍّ.
        /// </summary>
        public const string WideScopeWrite = "cashboxes.scope.wide";

        private static readonly HashSet<string> None = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// رموزُ الموظفِ الفعليةُ كما يقرؤُها حارسُ البابِ، بلا طلبٍ الجاري وبلا ذاكرةٍ
        /// تتجاوزُ عمرَ الطلبِ. معرّفٌ مجهولٌ أو غائبٌ ⇒ قائمةٌ فارغةٌ، لا «مشرفٌ افتراضيٌّ».
        /// </summary>
        public static async Task<HashSet<string>> CodesAsync(AppDbContext db, int? userId)
        {
            if (db == null || userId == null) return None;

            var user = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId.Value)
                .Select(u => new { u.Role, u.Status })
                .FirstOrDefaultAsync();
            // الحسابُ الموقوفُ لا يحرّكُ مالاً ولا يتجاوزُ عن أحدٍ: الورقةُ الموقوفةُ لا
            // تمرُّ من البابِ أصلاً، فلا تمنحُ من ينفّذُ عملَ الخلفيةِ اسمَ صاحبِها.
            if (user == null || !StaffAccounts.IsActive(user.Status)) return None;

            return await PermissionService.EffectiveCodesAsync(db, user.Role, userId);
        }

        public static async Task<bool> HasAsync(AppDbContext db, int? userId, string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            return (await CodesAsync(db, userId)).Contains(code);
        }

        /// <summary>
        /// أيُّ رمزٍ من قائمةٍ يكفي. يُسألُ مرّةً واحدةً في الرحلةِ ثم يُحمَلُ الرقمُ،
        /// فأسئلةُ العكسِ عن كلِّ صندوقٍ لا تُعيدُ قراءةَ صفِّ الموظفِ وصفوفَ منحِهِ.
        /// </summary>
        public static async Task<bool> HasAnyAsync(AppDbContext db, int? userId, params string[] codes)
        {
            if (codes == null || codes.Length == 0) return false;
            var set = await CodesAsync(db, userId);
            return set.Count > 0 && codes.Any(c => set.Contains(c));
        }
    }

    /// <summary>حالةُ حسابِ الموظفِ كما تُقرَأُ في العمودِ لا في الورقةِ الموقَّعةِ.</summary>
    public static class StaffAccounts
    {
        /// <summary>
        /// «Active» هي ما يفتِحُ البابَ، وما سواها — أو الفراغُ — موقوفٌ. التسويةُ
        /// بالحروفِ اللاتينيةِ لا بالعربيةِ لأنَّ العمودَ يُكتَبُ رسمَ الكتالوجِ في كلِّ
        /// نسخةٍ من التطبيقِ، والفراغُ لا يُقرَأُ «نشطاً» لأنَّ الافتراضَ الآمنَ هنا هو
        /// الرفضُ: صفٌّ لم يكتبْ حالتَهُ صفٌّ لا يدَ لهُ بعد.
        /// </summary>
        public static bool IsActive(string status) =>
            string.Equals((status ?? "").Trim(), "Active", StringComparison.OrdinalIgnoreCase);
    }
}
