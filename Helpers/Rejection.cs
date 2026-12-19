using System;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// رفضٌ عملِيٌّ يحمل رمزَ الحالةِ الذي يليقُ به.
    ///
    /// لماذا لا نوعٌ مشتقٌّ مثل TicketException؟ لأنَّ عقودَ العهدةِ المحميّةَ
    /// (CustodyHandoverTests وCustodyContractTests) تحكمُ بـ Assert.ThrowsAsync&lt;Exception&gt;،
    /// وهي مطابقةُ نوعٍ صارمةٌ لا instanceof: أيُّ استثناءٍ مُشتقٍّ يُسقِطُها. فالرمزُ
    /// يسافرُ في Data، والرسّامُ في المتحكّمِ يقرؤه.
    ///
    /// ولماذا رمزٌ أصلاً؟ لأنَّ بلاهُ يُسوّي «هذا المركزُ ليسَ لك» و«السندُ معتمدٌ
    /// بالفعلِ» و«المبلغُ لا يطابقُ العدَّ» في 400 واحدةٍ، فتُعيدُ الشاشةُ المحاولةَ
    /// على رفضٍ صلاحيٍّ لن ينجحَ بالمحاولةِ، ويظنُّ الموظفُ أنَّ النظامَ معطوبٌ.
    /// </summary>
    public static class Rejection
    {
        public const string StatusKey = "ShamSTC.HttpStatus";

        /// <summary>طلبٌ لا يصلحُ كما كُتبَ: مبلغٌ أو هويّةٌ أو خيارٌ غيرُ مطابقٍ.</summary>
        public static Exception BadRequest(string message) => Tag(400, message);

        /// <summary>الصلاحيةُ أو النطاقُ هما المانعُ، لا البياناتُ: لن ينجحَ بإعادةِ المحاولة.</summary>
        public static Exception Forbidden(string message) => Tag(403, message);

        /// <summary>السجلُّ موجودٌ لكنَّ حالتَه تمانعُ: معطّلٌ، معتمدٌ، معلَّقٌ، أو رصيدُهُ لا يكفي.</summary>
        public static Exception Conflict(string message) => Tag(409, message);

        /// <summary>الرمزُ المرفوعُ معَ الرفضِ، أو null حينَ لم يُرفعْ لأنَّهُ عطلٌ لا قرارٌ.</summary>
        public static int? StatusOf(Exception ex) =>
            ex?.Data != null && ex.Data[StatusKey] is int status ? status : (int?)null;

        private static Exception Tag(int status, string message)
        {
            var ex = new Exception(message);
            ex.Data[StatusKey] = status;
            return ex;
        }
    }
}
