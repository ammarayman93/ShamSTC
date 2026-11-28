using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// ساعة استهلاك واحدة لمشترك على وصلة: ما دام متصلاً كم، وكم سحبَ ودفع، ومراتُ الدخول.
    /// radacct يبقى المرجع، وهذه طبقةُ قراءةٍ تُجمَّع مرةً فتُقرأ ألفَ مرة — لأن لوحةً
    /// ترسم ألف نقطة على جدولٍ بمئات الآلاف من الأسطر تتعطل قبل أن تُقنع أحداً.
    /// </summary>
    public class UsageHourly
    {
        public long Id { get; set; }

        /// <summary>بداية الساعة بالتوقيت المحلي — نفس توقيت radacct، بلا إزاحةٍ تُخفي ساعة.</summary>
        public DateTime BucketAt { get; set; }

        /// <summary>0 يعني جلسةً باسمٍ لا بطاقةَ له (مشتركٌ حُذف أو اسمٌ من خارج الدفتر).</summary>
        public int ClientId { get; set; }

        /// <summary>
        /// الوصلة التي حسبت الجلسة. فارغةٌ حين لم يُذكر nasipaddress — عمودٌ ليس بلا معنى
        /// عند MySQL:NULL في مفتاح التفرّد يسمح بالسطر مرتين، فتتضاعف الساعة بصمت.
        /// </summary>
        public string NasIp { get; set; }

        public long OnlineSeconds { get; set; }
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }

        /// <summary>عدد الجلسات التي بدأت في هذه الساعة فقط — لا كلُ ما كان مفتوحاً فيها.</summary>
        public int Sessions { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// يومُ استهلاكٍ واحد، مبنيٌّ من الساعات لا من radacct مباشرة: المجموعان يلتقيان
    /// وإلا كان الاختلافُ في أي لوحةٍ سببَ جدلٍ لا نهاية له.
    /// </summary>
    public class UsageDaily
    {
        public long Id { get; set; }

        public DateTime Day { get; set; }
        public int ClientId { get; set; }
        public string NasIp { get; set; }

        public long OnlineSeconds { get; set; }
        public long BytesIn { get; set; }
        public long BytesOut { get; set; }
        public int Sessions { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }
}
