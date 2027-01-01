using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// بابُ الوكالةِ في جيبِ غيرِ الطالبِ، يُسألُ من الطلبِ الواحدِ مرّةً واحدةً.
    ///
    /// لماذا لا يُقرأُ اسمُ الدورِ هنا؟ لأنَّ «User.IsInRole("Accountant")» وعدٌ على
    /// بطاقةِ توظيفٍ لا على فعلِ المالِ: من نُزِعَ عنهُ التجاوزُ في شاشةِ الأدوارِ بقيَ
    /// محاسباً فبقيَ لهُ جيبُ غيرِهِ، ومن أُعطيَ الرمزَ وحدَهُ — موظفٌ في قسمِ التحصيلِ —
    /// حُرِمَ منهُ لأنَّ اسمَهُ ليس في السطرِ. الرمزُ
    /// «<see cref="MoneyAuthority.CustodyOverride"/>» هو الوكالةُ، وهذا البابُ يسألُ
    /// الدالةَ نفسَها التي تسألُها الخدمةُ (<see cref="MoneyAuthority"/>), فلا ينفصلُ
    /// «ما يسمحُ بهِ البابُ» عن «ما تسمحُ بهِ اليدُ» — وهوَ الشقُّ الذي جاءتِ الجولةُ
    /// الرابعةُ لتُغلقَهُ. إدارةُ النظامِ تملكُ الرمزَ لأنَّ الكتالوجَ كلَّهُ لَها، لا لأنَّ
    /// اسمَها في الورقةِ، فتبقى المديريةُ موثّقةً عندَ التعريفِ لا مُفسَّرةً عندَ النداءِ.
    ///
    /// الحفظُ في <c>HttpContext.Items</c> لا في ذاكرةِ التطبيقِ: القرارُ يُحسَبُ على هذا
    /// الطلبِ، ومن نُزِعَ عنهُ الرمزُ بين طلبينِ حملَ كلُّ طلبٍ حكمَهُ، لا عمرَ خمسِ
    /// دقائقَ من قائمةٍ محفوظةٍ.
    /// </summary>
    public static class CustodyDoor
    {
        private const string ItemKey = "ShamSTC.CustodyOverride";

        /// <summary>
        /// لا يدَ بلا طلبٍ ولا وكالةٌ بلا حسابٍ: الغيابُ رفضٌ لا تجاوزٌ، فمن وصلَ إلى بابِ
        /// المالِ بلا هُويّةٍ لم يُثبِتْ وكالةً.
        /// </summary>
        public static async Task<bool> MayOverrideCustodyAsync(this HttpContext context, int? userId)
        {
            if (context == null || userId == null) return false;
            if (context.Items.TryGetValue(ItemKey, out var cached) && cached is bool known)
                return known;

            var db = context.RequestServices?.GetService<AppDbContext>();
            if (db == null) return false;

            var allowed = await MoneyAuthority.HasAsync(db, userId, MoneyAuthority.CustodyOverride);
            context.Items[ItemKey] = allowed;
            return allowed;
        }
    }
}
