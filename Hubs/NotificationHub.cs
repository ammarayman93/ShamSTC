using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Threading.Tasks;

namespace ISPSystem.Hubs
{
    // [Authorize] ضروري: المنفذ كان مفتوحاً بلا تسجيل دخول، فيكفي أن يفتح زائر
    // اتصالاً ويلتحق بمجموعة اسمها user_1 ليقرأ إشعارات موظف آخر، أو يستدعي
    // SendNotification ويدفع إليه إشعاراً مزيفاً. الإرسال صار من الخادم فقط
    // (NotificationSender عبر IHubContext)، ولم يبق لأي عميل طريقة استدعاء.
    //
    // الأدوارُ لا السمةُ وحدها: توكن بوابة العميل يمرّ من هنا وهو مُصادَقٌ مثله،
    // وNameIdentifier فيه معرّف العميل — رقمٌ يصطدم بمعرّف موظفٍ في الاسم نفسه.
    // فلا يدخلُ الجرسَ إلا من يقرّ به /api/dashboard/notifications (قرار #37).
    //
    // القائمةُ النصّيةُ هنا باقيةٌ رغم أنّ البابَ في لوحةِ القيادةِ صارَ رمزَ صلاحيةٍ
    // («dashboard.notifications» #368): حاجزُ الصلاحياتِ وسيطُ MVC لا يعملُ داخلَ
    // SignalR، فلا سبيلَ إلى قراءةِ الكتالوجِ من هذا السطرِ. لذلكَ تُعرَفُ هذِهِ الأدوارُ
    // بأنّها مَن يملكُ الرمزَ في البابِ (إدارةٌ بلا قالبٍ، والأدوارُ الخمسةُ الممنوحةُ في
    // PermissionSeed) — والصمامُ اختبارٌ في DashboardScopeGuardTests يرفضُ أيَّ اتساعٍ
    // بينَ اللائحتينِ، لا تعليقٌ يكتفي بالوعدِ.
    [Authorize(Roles = "Admin,Accountant,Support,Employee,Technician,SalesPerson")]
    public class NotificationHub : Hub
    {
        /// <summary>
        /// المسارُ الوحيدُ للجرسِ: منه يستخرجُ JwtBearer توكنَ الاستعلامِ وبه تُخريطةُ
        /// MapHub. كانَ المصدرانِ نصَّينِ مختلفينِ — «/notificationHub» للحارسِ و
        /// «/hubs/notifications» للخريطةِ — فكلُّ مفاوضةٍ بتوكنٍ في الاستعلامِ على المسارِ
        /// الذي يسمعُهُ العملاءُ تُردُّ 401، ولا يبلغُ أحدٌ الجرسَ الفوريَّ أصلاً.
        /// </summary>
        public const string HubPath = "/hubs/notifications";

        public override async Task OnConnectedAsync()
        {
            var userId = Context.UserIdentifier;
            if (!string.IsNullOrEmpty(userId))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, $"user_{userId}");
            }

            await base.OnConnectedAsync();
        }
    }
}
