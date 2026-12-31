using System;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// حجمُ الصفحةِ رقمٌ يصلُ من عنوانِ الطلبِ، ومن غيرِ حارسٍ يقرأُ «pageSize=200000» جدولاً
    /// كاملاً إلى الذاكرةِ في طلبٍ واحد، و«pageSize=0» يرجعُ صفحةً فارغةً توحي بأنَّ السجلَ
    /// مفقودٌ، و«pageSize=-5» يسقطُ استثناءً في MySQL لأنَّ LIMIT السالبَ مرفوضٌ — أي ٥٠٠ لا ٤٠٠.
    ///
    /// السقفُ مقيسٌ لا مقدَّرٌ: أكبرُ رقمٍ تطلبُهُ الواجهةُ اليومَ هو CPE_FETCH_CAP = ١٠٠٠
    /// (frontend/src/pages/Topology.tsx)، وبقيةُ الشاشاتِ بينَ ٢٠ و٥٠٠. فلا شاشةَ تُقصَّى
    /// بهذا السقفِ، وإن جاءَ رقمٌ أكبرَ منهُ فالطالبُ لا يريدُ صفحةً بل تصديراً — وله بابٌ
    /// التصديرُ لا قائمةُ القراءةِ.
    /// </summary>
    public static class Paging
    {
        /// <summary>أكبرُ حجمِ صفحةٍ يقرأُهُ بابٌ واحدٌ من طلبٍ واحد.</summary>
        public const int MaxSize = 1000;

        /// <summary>
        /// حجمٌ سليمٌ وإلا رجوعٌ إلى الافتراضيِّ المكتوبِ في توقيعِ الدالةِ: الرقمُ الخارجُ
        /// عنِ النطاقِ خطأُ مستخدمٍ لا قرارٌ، فلا يُعاقَبُ بصفحةٍ فارغةٍ ولا يُكافَأُ بجدولٍ كامل.
        /// </summary>
        public static int Size(int requested, int fallback) =>
            requested < 1 || requested > MaxSize ? fallback : requested;

        /// <summary>لا صفحةَ صفرَ ولا سالبةَ: القفزةُ الأولى هي الأولى.</summary>
        public static int Page(int requested) => requested < 1 ? 1 : requested;
    }
}
