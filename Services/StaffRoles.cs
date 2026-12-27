using System;
using System.Collections.Generic;
using System.Linq;

namespace ISPSystem.Services
{
    /// <summary>
    /// كتالوجُ الأدوارِ الموظفية: رسمٌ واحدٌ لكلِّ دورٍ، لا نسخةٌ بحرفٍ صغيرٍ ولا نسخةٌ
    /// بمسافةٍ طرفيّة.
    ///
    /// لِمَ نقطةٌ واحدة؟ لأنَّ اسمَ الدورِ يُقارَنُ اليومَ في أربعِ مواضعَ بقواعدَ مختلفة:
    /// «IsAdminRole» و«IsSupervisorRole» يتسامحانِ في الحروف، و«IsInRole» وقوائمُ
    /// «[Authorize(Roles=…)]» حسّاسةٌ لها، والمقارنةُ في MySQL تُرجِعُ ما يُخزَّنُ كما هو
    /// لأنَّ التسويةَ «utf8mb4_0900_ai_ci». فرقُ حرفٍ واحدٍ كافٍ ليصنعَ موظفاً يملكُ كلَّ
    /// صلاحياتِ الكتالوجِ ولا يفتحُ باباً واحداً من أبوابِ الدور — لا لأنَّ أحداً اختارَ
    /// ذلك، بل لأنَّ المقارناتِ انفصلتْ عندَ نصٍّ حُرّ. التطبيعُ هنا يجعلُ النصَّ الواحدَ
    /// يصلُ إلى الجميعِ بالرسمِ المعتمدِ نفسِه، فتتفقَ الطبقاتُ لا لأنَّها تتشابه.
    ///
    /// ما لا يمسّهُ هذا الكتالوج: أدوارُ بوابةِ العميلِ («Client»)، فالمشتركُ ليسَ موظفاً
    /// وجلساتُهُ لا تُقرأُ من جدولِ الموظفين؛ وللمفارقةِ فإنَّ منعَ «Client» من الكتالوجِ
    /// الموظفيِّ هو الذي يمنعُ إنشاءَ موظفٍ بدورِ مشترك، وهو بابٌ كانَ مفتوحاً نصّاً.
    ///
    /// وصلَهُ الطورُ الثاني: تُنادى «TryCanonical» على كلِّ كتابةٍ لعمودِ دورِ الموظفِ —
    /// في «UserService» عندَ الإنشاءِ والتعديلِ، وفي «AuthController.Register»، وفي مفتاحِ
    /// المزامنةِ داخلَ «PermissionSeed» — فمَن خرجَ عن الكتالوجِ يُرفَضُ برمزِ طلبٍ (400)
    /// ويُشهَدُ عليهِ في سجلِ الأمانِ باسمِهِ وحده. ما لم يمسّهُ الطورُ بعدُ: إصدارُ التوكنِ
    /// وحسابُ الصلاحياتِ ونطاقُ المركزِ، فهي تُقرأُ من الرسمِ المخزَّنِ كما كانتْ.
    /// </summary>
    public static class StaffRoles
    {
        public const string Admin = "Admin";
        public const string Accountant = "Accountant";
        public const string Employee = "Employee";
        public const string Support = "Support";
        public const string Technician = "Technician";
        public const string SalesPerson = "SalesPerson";

        /// <summary>
        /// الدورُ الذي يُصبغُ به الصفُّ الفارغ: هو ما تفعلُهُ الشيفرةُ اليومَ عندَ إصدارِ
        /// التوكنِ وعندَ حسابِ ختمِ الجلسةِ، فالوقوعُ عليهِ هنا لا يُبدّلُ جوابَ أحدٍ.
        /// </summary>
        public const string Default = Employee;

        private static readonly string[] Names =
        {
            Admin, Accountant, Employee, Support, Technician, SalesPerson
        };

        // محارفُ تنسيقٍ لا تُرى على الشاشة: لصقُها مع الاسمِ من ملفٍ أو من صفحةٍ ويبٍ
        // يتركُ «Admin» صحيحَ الحروفِ مرفوضَ الكتالوجِ لأنَّ في آخرِهِ شيءٌ لا يبصرُهُ
        // أحدٌ. تُسقطُها القراءةُ ثم تعودُ المسافةُ تُجزّأُ من جديد.
        private static readonly char[] Invisible = { '\u200B', '\u200C', '\u200D', '\uFEFF' };

        /// <summary>الأدوارُ المعتمدةُ برسمِها الصحيح، للقراءةِ وحدها.</summary>
        public static IReadOnlyList<string> Catalog { get; } = Array.AsReadOnly(Names);

        /// <summary>هل للقيمةِ المعطاةِ دورٌ معتمدٌ؟ لا تُرجِعُ شيئاً ولا تُصلِحُ شيئاً.</summary>
        public static bool IsKnown(string raw) => IndexOf(Scrub(raw)) >= 0;

        /// <summary>
        /// رسمُ الدورِ كما يُخزَّنُ ويُوقَّعُ ويُقارَن. مجهولٌ يبقى مجهولاً بحرفيّتِهِ:
        /// الخفضُ الصامتُ إلى «Employee» يسلبُ موظفاً حقَّهُ لأنَّ أحداً لم يقصدْ عقابَهُ،
        /// والكتالوجُ يُغلِقُ الكتابةَ لا القراءة. فراغٌ وحدَهُ يقعُ على الافتراضِ القديم.
        /// </summary>
        public static string Normalize(string raw)
        {
            var bare = Scrub(raw);
            if (bare.Length == 0) return Default;

            var at = Array.FindIndex(Names, n =>
                string.Equals(n, bare, StringComparison.OrdinalIgnoreCase));

            return at >= 0 ? Names[at] : bare;
        }

        /// <summary>
        /// بوابةُ الكتابةِ في كلِّ مسارٍ يكتبُ دورَ موظفٍ: نعم فقط للمعتمد، والخارجُ عندَ القبولِ هو
        /// الرسمُ المعتمدُ نفسُهُ لا ما كُتِبَ — فمن قَبِلَ ثم خزَّنَ «ADMIN» أعادَ إنتاجَ
        /// الشقِّ الذي جاءَ هذا الملفُ ليُغلقَهُ. والخارجُ عندَ الرفضِ هو النصُّ مجرَّداً
        /// ليُسمَّى في رسالةِ الرفضِ بلا إعادةِ تنظيفٍ عندَ كلِّ باب.
        /// </summary>
        public static bool TryCanonical(string raw, out string canonical)
        {
            var bare = Scrub(raw);
            var at = IndexOf(bare);
            canonical = at >= 0 ? Names[at] : bare;
            return at >= 0;
        }

        /// <summary>
        /// النصُّ المرفوضُ كما يُسمَّى في رسالةٍ أو في سجلٍّ أمنيٍّ: بلا محارفَ تتحكَّمُ
        /// بالسطرِ — القيمةُ يدُ المُرسِلِ، وسطرٌ جديدٌ داخلَها سطرٌ مزوَّرٌ في السجلِّ —
        /// مقصوصاً عندَ حدِّ عمودِ الدورِ (40)، وعلامةٌ صريحةٌ حينَ لا شيءَ هناك.
        /// تُسمِّي المرفوضَ لأنَّ «دورٌ غيرُ معتمدٍ» بلا اسمِهِ سؤالٌ يُعادُ ألفَ مرة.
        /// </summary>
        public static string Quoted(string raw)
        {
            var bare = new string(Scrub(raw).Where(c => !char.IsControl(c)).ToArray());
            if (bare.Length > 40) bare = bare[..40];
            return bare.Length == 0 ? "(فارغٌ)" : "«" + bare + "»";
        }

        private static int IndexOf(string bare) => bare.Length == 0
            ? -1
            : Array.FindIndex(Names, n => string.Equals(n, bare, StringComparison.OrdinalIgnoreCase));

        private static string Scrub(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";

            var trimmed = raw.Trim();
            if (trimmed.IndexOfAny(Invisible) < 0) return trimmed;

            return new string(trimmed.Where(c => !Invisible.Contains(c)).ToArray()).Trim();
        }
    }
}
