namespace ISPSystem.DTOs
{
    /// <summary>
    /// سطرٌ من جدول nas كما يُحرّره المشرف. السرّ هو الحقلُ الصريحُ الوحيد هنا،
    /// ولا يرجعُ في أيِّ ردّ: اللوحةُ تعرضُ الطولَ والمصدرَ «عام/جهاز» فقط.
    /// </summary>
    public class UpsertNasEntryRequest
    {
        /// <summary>nasname: العنوان الذي يرى الراديوسُ الطلباتِ قادمةً منه.</summary>
        public string NasName { get; set; }

        public string ShortName { get; set; }

        /// <summary>نوعُ العميل في مخطط FreeRADIUS؛ الفراغُ يعني mikrotik.</summary>
        public string Type { get; set; }

        /// <summary>فارغٌ عند التعديل يعني أبقِ المكتوب، وفارغٌ عند الإضافة يعني السرّ العام.</summary>
        public string Secret { get; set; }

        public string Description { get; set; }
    }
}
