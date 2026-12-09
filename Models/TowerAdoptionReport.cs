using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// نتيجةُ رميةِ إبراجٍ واحدة: أيُّ برجٍ صارَ إليهِ السيرفرُ وماذا قُرِئَ عليه.
    /// لا تُخزَّنُ — هي حالَةُ الراوترِ في تلكَ اللحظةِ لا وصفُ البطاقة، وقد تتبدَّلُ
    /// بينَ إضافةٍ وفحصٍ، كما تتبدَّلُ أسبابُ جاهزيةِ RADIUS.
    /// </summary>
    public class TowerAdoptionReport
    {
        public int TowerSiteId { get; set; }
        public string TowerName { get; set; }

        /// <summary>كاذبٌ حين كانَ البرجُ موجوداً وربطُنا بهِ هو الجديد: لا توهمِ المشغّلَ أنَّهُ بناهُ الآن.</summary>
        public bool TowerIsNew { get; set; }

        /// <summary>كم جاراً عُدَّ تجهيزاً، لا كلَّ ما ردَّ الراوتر: قائمةُ DHCPِ ليست عُلَباً.</summary>
        public int EquipmentSeen { get; set; }
        public int EquipmentAdded { get; set; }
        public int EquipmentRefreshed { get; set; }
        public int RadiosAdded { get; set; }
        public int RadiosRefreshed { get; set; }
        public int PtpDraftsAdded { get; set; }
        public int PtpDraftsRefreshed { get; set; }
        public int Skipped { get; set; }
        public int Suppressed { get; set; }

        public List<string> Notes { get; set; } = new List<string>();

        /// <summary>سببٌ عربيٌّ لم تُقرَأْ التجهيزاتُ بسببِهِ، أو null حين قُرِئت.</summary>
        public string ReadFailure { get; set; }

        public bool EquipmentRead => ReadFailure == null;

        /// <summary>الجملةُ التي تقرأُها الشاشةُ بعدَ الإضافةِ أو الفحص.</summary>
        public string Sentence
        {
            get
            {
                var head = TowerIsNew
                    ? $"السيرفرُ صارَ برجاً «{TowerName}»"
                    : $"البرجُ «{TowerName}» قائمٌ من قبلُ";
                if (!EquipmentRead) return head + " — ولم تُقرَأْ تجهيزاتُهُ: " + ReadFailure;
                if (EquipmentSeen == 0 && Skipped == 0) return head + " — لم يُبدِ الراوترُ جاراً يعرّفُ نفسَهُ";
                return head + $" — شوهد {EquipmentSeen} تجهيزاً؛ أضيف {EquipmentAdded} تجهيز عام و{RadiosAdded} راديو و{PtpDraftsAdded} مسودة PTP غير مكتملة؛ تُرك {Skipped} (منها {Suppressed} محذوفة سابقاً)";
            }
        }
    }
}
