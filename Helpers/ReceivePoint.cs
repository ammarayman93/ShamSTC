using System;
using System.Net;
using System.Net.Sockets;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// نقطة استقبال المشترك: صحنٌ له عنوان إدارة، أو علبةٌ في نقطة توزيع باسمها
    /// ورقمها. النوعُ واحدٌ لا حقلان يُملآن معاً — «صحنٌ من علبة» لا معنى له في
    /// الميدان، ويترك التقارير تقرأ البطاقة بطريقتين حسب أيَّ عمودٍ وصلت إليه أولاً.
    /// </summary>
    public static class ReceivePoint
    {
        public const string Dish = "Dish";
        public const string Box = "Box";

        /// <summary>«صحن» و«علبة» بالعربية كما تُكتب في النافذة، وDish/Box بالإنجليزية.</summary>
        public static string NormalizeType(string raw)
        {
            var t = (raw ?? "").Trim();
            if (t.Length == 0) return null;
            if (string.Equals(t, Dish, StringComparison.OrdinalIgnoreCase) || t == "صحن" || t == "طبق") return Dish;
            if (string.Equals(t, Box, StringComparison.OrdinalIgnoreCase) || t == "علبة" || t == "علب") return Box;
            return null;
        }

        /// <summary>كُتب شيءٌ لكن لم يُفهم: صفرٌ لا يساوي فراغاً هنا، والرفضُ أحسن من التخمين.</summary>
        public static bool IsUnknownType(string raw) =>
            !string.IsNullOrWhiteSpace(raw) && NormalizeType(raw) == null;

        /// <summary>عنوان IPv4 مكتوبٌ كما يقرؤه الماسح: أربع خانات فصلها نقطة، لا اسم مضيف.</summary>
        public static bool IsIPv4(string value)
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0 || text.Length > 45) return false;
            return IPAddress.TryParse(text, out var addr) && addr.AddressFamily == AddressFamily.InterNetwork;
        }

        /// <summary>
        /// رسالةٌ عربيةٌ ترفض الطلب، أو null إن كانت البطاقة متماسكة. وجود النقطة
        /// نفسه يُسأل عند الكتابة لا هنا: هذه القاعدة لا تعرف قاعدة البيانات.
        /// </summary>
        public static string Validate(string type, string dishIp, int? pointId, string boxNumber)
        {
            if (IsUnknownType(type))
                return "نوع الاستقبال غير معروف — اختر صحنًا أو علبة";

            var t = NormalizeType(type);
            if (t == null) return null;

            if (t == Dish)
            {
                var ip = (dishIp ?? "").Trim();
                if (ip.Length == 0) return "عنوان IP الصحن مطلوب";
                if (!IsIPv4(ip)) return "عنوان IP الصحن غير صالح — مثال: 192.168.10.44";
                return null;
            }

            if (pointId == null || pointId.Value <= 0) return "اختر اسم النقطة";
            if (string.IsNullOrWhiteSpace(boxNumber)) return "رقم العلبة مطلوب";
            return null;
        }
    }
}
