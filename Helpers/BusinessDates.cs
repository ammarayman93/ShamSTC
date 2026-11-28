// backend/Helpers/BusinessDates.cs
using System;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// كل تواريخ الأعمال في هذا النظام تُكتب بساعة الخادم المحلية (DateTime.Now) وتُخزَّن
    /// في أعمدة DATETIME بلا منطقة زمنية. أما عميل الـ API فيرسل أحد شيئين: تاريخاً بلا وقت
    /// («2026-11-22» من حقل تاريخ في الواجهة) أو لحظة UTC بصيغة Z («...T07:08:53Z» من
    /// toISOString()). الاثنان يُكسر عليهما نطاق التقرير إن استُعملا كما وصلا:
    ///
    /// 1) الحدّ القادم بـ Z يُقارن بساعة متأخرة عن المخزّن بمقدار فرق المنطقة (+3 في دمشق)،
    ///    فتسقط آخر ساعات من المال. قياساً على قاعدة تجربة: 18 دفعة من أصل 21 اختفت من
    ///    /api/reports/export/financial لأن endDate كان «الآن» بتوقيت غرينتش.
    /// 2) «إلى تاريخ» بلا وقت تعني منتصفه، فيسقط يومٌ كامل من الحركات لو استُعمل <= مباشرة؛
    ///    والمراد دائماً نهاية ذلك اليوم.
    ///
    /// التحويل لساعة الخادم لا للمناطق: القاعدة أن يكون الحدّ بنفس الساعة التي كُتبت بها
    /// الصفوف، لا بساعة المستخدم — والمخزن أصلاً بلا منطقة.
    /// </summary>
    public static class BusinessDates
    {
        /// <summary>إعادة لحظة UTC إلى ساعة الخادم المحلية؛ ما عداها يُترك كما هو.</summary>
        public static DateTime Local(DateTime value) =>
            value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;

        public static DateTime? Local(DateTime? value) => value.HasValue ? Local(value.Value) : (DateTime?)null;

        /// <summary>بداية نطاق تقرير. بلا قيمة افتراضية حين لم يُرسل العميل شيئاً.</summary>
        public static DateTime From(DateTime? value, DateTime fallback)
        {
            var v = Local(value ?? fallback);
            return v.TimeOfDay == TimeSpan.Zero ? v.Date : v;
        }

        /// <summary>نهاية نطاق تقرير، شاملة. «إلى 2026-11-22» = آخر لحظة من 2026-11-22.</summary>
        public static DateTime Until(DateTime? value, DateTime fallback)
        {
            var v = Local(value ?? fallback);
            return v.TimeOfDay == TimeSpan.Zero ? v.Date.AddDays(1).AddTicks(-1) : v;
        }
    }
}
