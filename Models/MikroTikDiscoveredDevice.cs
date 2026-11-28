using System;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// جهازٌ لم تُفتح له بطاقة بعد: رآه المسح جاراً لأحد الراوترات، أو فتح منفذ
    /// API على عنوانٍ من الشبكة التي حدّدها المشغّل، أو كتبه بيده.
    ///
    /// السطرُ سجلُ مراقبةٍ لا كيانٌ مُدار: لا اسم مستخدم هنا ولا كلمة مرور، فالبحثُ
    /// يقرأ ما يبدو جديداً ولا يجرّب دخولاً على أحد. التسجيلُ هو ما يحوّله بطاقةً في
    /// MikroTikDevices، وحينها يُربط السطرُ بها ولا يُمحى — يبقى أثرُ متى ظهر.
    /// </summary>
    public class MikroTikDiscoveredDevice
    {
        public int Id { get; set; }

        /// <summary>عنوان الوصول الذي ظهر به الجهاز (قد لا يكون قابلاً للوصف من السيرفر).</summary>
        [MaxLength(64)]
        public string Address { get; set; }

        public int ApiPort { get; set; } = 8728;

        /// <summary>MAC كما ورد في جار الراوتر أو في الإجابة — لا يُستنتج حين يغيب.</summary>
        [MaxLength(23)]
        public string MacAddress { get; set; }

        /// <summary>اسم الهوية الذي يبثّه الجهاز نفسه (MNDP)، لا اسم أعطيه إيانا.</summary>
        [MaxLength(96)]
        public string Identity { get; set; }

        [MaxLength(96)]
        public string Model { get; set; }

        [MaxLength(48)]
        public string Version { get; set; }

        /// <summary>Neighbor | Probe | Manual — من أين عرفناه.</summary>
        [MaxLength(12)]
        public string Source { get; set; } = "Neighbor";

        /// <summary>الراوتر الذي أورد هذا الجار (لا يُستخدم للوصلة، للفلترة فقط).</summary>
        public int? ViaDeviceId { get; set; }

        /// <summary>اسم الراوتر الرائي وقتَ الرؤية: سطرُ مراقبةٍ يبقى كما رُئي حتى لو تبدّل الاسم لاحقاً.</summary>
        [MaxLength(128)]
        public string ViaDeviceName { get; set; }

        /// <summary>الواجهة التي ظهر عليها الجار — منها يُعرف أي سلكٍ جُدِّد.</summary>
        [MaxLength(64)]
        public string ViaInterface { get; set; }

        /// <summary>New | Registered | Ignored</summary>
        [MaxLength(12)]
        public string Status { get; set; } = "New";

        /// <summary>البطاقة التي أُنشئت منه، إن سُجّل.</summary>
        public int? DeviceId { get; set; }

        public DateTime FirstSeenAt { get; set; } = DateTime.Now;
        public DateTime LastSeenAt { get; set; } = DateTime.Now;
        public int SeenCount { get; set; } = 1;

        /// <summary>سبب التجاهل أو ملاحظة ميدانية — لا تُخزَّن فيها أسرار.</summary>
        [MaxLength(500)]
        public string Notes { get; set; }
    }
}
