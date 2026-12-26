using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// محورُ الفاعلِ: أيُّ سجلٍّ يحملُ يدَ مَن أنشأَهُ (فاتورةٌ، اشتراكٌ، دفعةٌ) يُقرأُ
    /// بمقياسٍ واحدٍ لا بثلاثةٍ. كانَ العقدُ مكتوباً في `InvoiceService` خاصّاً، فصارَ
    /// كلُّ دفترٍ جديدٍ (الاشتراكاتُ ثم الدفعاتُ) يستنسخُ العبارةَ — والاستنساخُ هو طريقُ
    /// الانفصالِ الشهيرِ: قائمةٌ تُحجَبُ وسطرٌ بمعرّفٍ مباشرٍ يُفتَح.
    ///
    /// ثلاثتُها عقدٌ واحدٌ لا يُناقَشُ:
    /// <list type="bullet">
    /// <item>لا هويّةَ موظفٍ (سياقٌ نظاميٌّ، مهمّةٌ خلفيةٌ، توكنُ عميلٍ) ⇒ مفتوحٌ، وإلا
    /// ماتَ الجامعُ الخلفيُّ وهو يسألُ عن كلِّ المراكز.</item>
    /// <item>المشرفُ الماليُّ (Admin/Accountant) ⇒ مفتوحٌ، فهذا دورُ مَن يُسألُ عن مالِ
    /// الشركةِ لا عن صفقةٍ واحدةٍ.</item>
    /// <item>اليدُ الفاعلةُ تملكُ سطرَها، و«NULL = بلا صاحبٍ» باقٍ ظاهراً للمُقيَّدِ لأنَّ
    /// حجبَهُ يتركُ الدفترَ خالياً فيظنُّ صاحبُهُ أنَّ السجلاتِ مُسِحَت.</item>
    /// </list>
    /// الاتساعُ استثناءٌ مكتوبٌ في الكتالوجِ (`…view.all`) لا تفسيرٌ للفراغِ: من وسّعَ
    /// المديرُ نظرَهُ يقرأُ الدفترَ، ومن لا يقرأُ إلا يدَهُ لا يملكُ سطرَ جارِهِ ولو كانَ
    /// في مركزِهِ.
    /// </summary>
    public class ActorScopeService
    {
        public const string InvoicesAll = "invoices.view.all";
        public const string SubscriptionsAll = "subscriptions.view.all";
        public const string PaymentsAll = "payments.view.all";

        private readonly BranchScopeService _branches;
        private readonly PermissionService _permissions;

        // مجموعةُ رموزِ الاتساعِ محفوظةٌ لعمرِ الطلبِ وحدَهُ، لا في كاشٍ يَعُبُّ الخدمةَ
        // كلَّها: اللوحةُ تسألُ محوَرَينِ في الرحلةِ نفسِها، فلو تُرِكَ كلُّ سؤالٍ يسألُ
        // القاعدةَ لدفَعَ كلُّ محورٍ رحلةً إضافيةً.
        private readonly Dictionary<int, HashSet<string>> _widened = new();

        public ActorScopeService(BranchScopeService branches, PermissionService permissions)
        {
            _branches = branches;
            _permissions = permissions;
        }

        /// <summary>
        /// يدُ الطلبِ الجاري — من التوكنِ لا من المتصفحِ. null في السياقِ النظاميِّ،
        /// وهي الكتابةُ الصحيحةُ هناك: لا يُنسَبُ عملٌ نفّذَهُ المؤقّتُ إلى إنسانٍ.
        /// </summary>
        public int? ActorId => _branches.CurrentUserId();

        public Task<BranchScope> CurrentScopeAsync() => _branches.CurrentAsync();

        public async Task<bool> SeesAllAsync(BranchScope scope, string code)
        {
            if (scope == null) return true;
            if (BranchScopeService.IsSupervisorRole(scope.Role)) return true;
            if (scope.UserId == null) return true;

            // المجموعةُ كلُّها تُقرَأُ مرّةً لا الرمزُ رمزاً: اللوحةُ تسألُ محوَرَينِ
            // (الدفعَ ثم الفواتيرَ)، فالحفظُ بمفتاحِ الرمزِ يُبقي قراءةَ صفِّ الموظفِ
            // لكلِّ سؤالٍ على حدةٍ. والحفظُ لا يتجاوزُ عمرَ الطلبِ، فلا يُخبَرُ موظفٌ
            // بقائمةِ زميلِهِ ولا يتأخّرُ سريانُ نزعِ صلاحيةٍ بين بابينِ في الرحلةِ ذاتِها.
            if (!_widened.TryGetValue(scope.UserId.Value, out var codes))
            {
                codes = await _permissions.GetEffectivePermissionsAsync(scope.UserId.Value);
                _widened[scope.UserId.Value] = codes;
            }

            return codes.Contains(code);
        }

        /// <summary>
        /// شرطُ الفاعلِ على استعلامٍ واحد، يُطبَّقُ مرّةً فتقرَأُ القائمةُ وخلاصتُها
        /// الأرقامَ نفسَها. تُترَجَمُ العبارةُ إلى SQL فلا تُحمَلُ جدولٌ كلُّها إلى الذاكرة
        /// ثم تُرشَّحُ فيها، ولا تُرفَعُ صفةٌ (IQueryable&lt;T&gt;) عن يدِ المُستدعي.
        /// </summary>
        public async Task<IQueryable<T>> NarrowByActorAsync<T>(IQueryable<T> query, BranchScope scope,
            string code, Expression<Func<T, int?>> actor)
        {
            if (await SeesAllAsync(scope, code)) return query;

            var me = (int?)scope.UserId.Value;
            var outer = actor.Parameters[0];
            var body = actor.Body;

            var ownerless = Expression.Equal(body, Expression.Constant((int?)null, typeof(int?)));
            var mine = Expression.Equal(body, Expression.Constant(me, typeof(int?)));

            return query.Where(Expression.Lambda<Func<T, bool>>(
                Expression.OrElse(ownerless, mine), outer));
        }

        /// <summary>
        /// الجوابُ بلا استثناءٍ: مساراتُ الوصفِ التي تُخفي سطراً ولا ترفضُ الطلبَ
        /// (دفترُ اللقطاتِ مثلاً) تحتاجُ السؤالَ نفسَهُ، والحكمُ يجبُ أن يُقرأَ من
        /// موضعٍ واحدٍ وإلا انفصلَ «ما تراهُ القائمةُ» عن «ما يرفضُهُ السطرُ».
        /// </summary>
        public async Task<bool> IsVisibleAsync(BranchScope scope, int? actorId, string code)
        {
            if (actorId == null) return true;
            if (await SeesAllAsync(scope, code)) return true;
            return actorId == scope.UserId;
        }

        /// <summary>
        /// الحارسُ على السطرِ الواحدِ كما على القائمةِ: منفذٌ بمعرّفٍ مباشرٍ لا يفتحُ ما
        /// حجبتهُ القائمةُ، وإلا صارَ رقمُ السطرِ في شريطِ العنوانِ تذكرةَ مرورٍ.
        /// رفضٌ (BranchScopeException ← ٤٠٣) لا «غيرُ موجودٍ»: الجوابانِ مختلفانِ، والأوّلُ
        /// هو ما يُقالُ للموظفِ حين يسألُ «أينَ سطرُ زميلي؟».
        /// </summary>
        public async Task EnsureActorVisibleAsync(BranchScope scope, int? actorId, string code, string what)
        {
            if (await IsVisibleAsync(scope, actorId, code)) return;
            throw new BranchScopeException($"هذه {what} فعّلها موظف آخر وهي خارج ما صدر عنك");
        }

        /// <summary>للمساراتِ التي تقرأُ السطرَ بلا المرورِ بخدمةِ القائمةِ (تصديرٌ، طباعةٌ).</summary>
        public async Task EnsureVisibleForCurrentAsync(int? actorId, string code, string what) =>
            await EnsureActorVisibleAsync(await _branches.CurrentAsync(), actorId, code, what);
    }
}
