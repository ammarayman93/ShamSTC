using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// نطاق عناوين (IPAM) — شبكة بCIDR مثل 10.10.0.0/22 تُدار مركزياً.
    /// PPPoE pools تُعرَّف هنا للتوثيق والمراقبة؛ العناوين الثابتة تُخصَّص فعلياً
    /// من StaticIpAssignments فلا يتكرر عنوان بين مشتركين أبداً.
    /// </summary>
    public class IpPool
    {
        public int Id { get; set; }

        /// <summary>اسم فريد: damascus-pppoe-01</summary>
        [MaxLength(100)]
        public string Name { get; set; }

        /// <summary>النطاق بصيغة CIDR: 10.10.0.0/22</summary>
        public string Subnet { get; set; }

        public string Gateway { get; set; }
        public string Dns1 { get; set; }
        public string Dns2 { get; set; }
        public int? VlanId { get; set; }

        /// <summary>PPPoE | Static | Management</summary>
        public string PoolType { get; set; } = "PPPoE";

        /// <summary>اختياري — نطاق مربوط ببرج معين</summary>
        public int? TowerSiteId { get; set; }
        public TowerSite TowerSite { get; set; }

        /// <summary>
        /// أولُ عنوانٍ يمنحُهُ الراوترُ فعلاً، وآخرُ عنوانٍ. المجمّعُ المكتوبُ يدويّاً يبقى
        /// فارغَهما، والمستوردُ من «/ip/pool» يملؤهما: من دونِهما يُخصَّصُ عنوانٌ داخلَ
        /// الـ CIDR ولا يقبلُهُ الراوترُ، فيظهرُ المشتركُ «مخصَّصٌ» في اللوحة ولا يرفعُ جلسةً.
        /// </summary>
        [MaxLength(45)]
        public string RangeStart { get; set; }

        [MaxLength(45)]
        public string RangeEnd { get; set; }

        /// <summary>
        /// بطاقةُ الراوترِ الذي جُمِعَ منها النطاقُ (MikroTikDevices.Id). بلا مفتاحٍ خارجيٍّ
        /// عمداً: حذفُ البطاقةِ لا يُبطلُ ما قُرِئَ منها، والنطاقُ يبقى حقيقةً على الشبكةِ.
        /// </summary>
        public int? SourceRouterId { get; set; }

        /// <summary>متى قالَ الراوترُ هذا النصَّ بالضبطِ — للفرقِ بينَ «لم يُسجَّل» و«لم يتغيّر».</summary>
        public DateTime? SyncedAt { get; set; }

        public string Notes { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public ICollection<StaticIpAssignment> Assignments { get; set; }
    }

    /// <summary>
    /// خريطة عنوان IP ثابت — كل عنوان في النظام سطر واحد هنا.
    /// ClientId = null يعني العنوان حر أو محجوز يدوياً (Purpose).
    /// حذف العميل يحرّر العنوان تلقائياً (SetNull).
    /// </summary>
    public class StaticIpAssignment
    {
        public int Id { get; set; }

        public int IpPoolId { get; set; }
        public IpPool IpPool { get; set; }

        /// <summary>العنوان بصيغة dotted — فريد على مستوى النظام</summary>
        [MaxLength(45)]
        public string Address { get; set; }

        public int? ClientId { get; set; }
        public Client Client { get; set; }

        public string MacAddress { get; set; }

        /// <summary>غرض الحجز: مشترك، كاميرا، AP، محجوز للإدارة…</summary>
        public string Purpose { get; set; }

        public DateTime? AssignedAt { get; set; }
        public int? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// رأيُ اللوحةِ في سطرٍ من «/ip/pool» قبلَ أيِّ كتابةٍ. تُعرضُ الخطةُ كاملةً — بما فيها
    /// المرفوضُ وسببُهُ — لأنَّ مشغّلَ الشبكةِ يحتاجُ أن يعرفَ لماذا لم تُستوردْ حزمةٌ راهنَ
    /// عليها، لا أن يقرأَ «استُوردَ 7 من 9».
    /// </summary>
    public class RouterPoolPlan
    {
        public string Name { get; set; }

        /// <summary>نصُّ «ranges» كما أجابَ الراوترُ، حرفيّاً.</summary>
        public string Ranges { get; set; }
        public string Comment { get; set; }

        /// <summary>أضيقُ CIDR يحوي المدى — ما سيُكتَبُ في عمودِ الشبكةِ.</summary>
        public string Subnet { get; set; }
        public string RangeStart { get; set; }
        public string RangeEnd { get; set; }

        /// <summary>ما يمنحُهُ المجمّعُ فعلاً البثُّ والشبكةُ خارجَها، أمّا البوابةُ ففيها ولا تُمنَحُ عندَ الإسنادِ — لا حجمُ الـ CIDR.</summary>
        public int? Capacity { get; set; }

        /// <summary>أكثرُ من واحدٍ = مدىً متقطّعٌ لا يعبّرُ عن فراغاتِهِ نموذجُ اللوحةِ.</summary>
        public int SpanCount { get; set; }

        /// <summary>new | duplicate | overlap | invalid</summary>
        public string Status { get; set; }
        public string Reason { get; set; }
        public int? ExistingPoolId { get; set; }
    }

    public class IpPoolImportResult
    {
        public List<ImportedIpPool> Imported { get; set; } = new();
        public List<SkippedIpPool> Skipped { get; set; } = new();
    }

    public class ImportedIpPool
    {
        public int PoolId { get; set; }
        public string Name { get; set; }
        public string Subnet { get; set; }
        public string RangeStart { get; set; }
        public string RangeEnd { get; set; }
        public int Capacity { get; set; }

        /// <summary>تنبيهٌ لا فشلٌ: المجمّعُ كُتِبَ، لكنَّ الراوترَ كانَ يمنحُ أقلَّ ممّا يسعُهُ.</summary>
        public string Warning { get; set; }
    }

    public class SkippedIpPool
    {
        public string Name { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
    }
}
