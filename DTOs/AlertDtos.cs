using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// إشعارٌ كما يقرؤه صاحبه في جرسه. لا شيء هنا يُشتقُّ من حالةٍ آنية: العنوانُ والنصُّ
    /// كُتبا ساعةَ وقوع الحدث، فبقاءُ البرجِ حياً الآن لا يمحو ما حدث عند السقوط.
    /// </summary>
    public class AlertItemDto
    {
        public int Id { get; set; }

        /// <summary>TowerFault | TowerRecovered</summary>
        public string Type { get; set; }
        public string TypeLabel { get; set; }

        public string Title { get; set; }
        public string Body { get; set; }

        /// <summary>danger | success | warning | info</summary>
        public string Severity { get; set; }

        /// <summary>وجهةُ النقر داخل التطبيق.</summary>
        public string Link { get; set; }

        public int? TowerSiteId { get; set; }
        public string TowerName { get; set; }
        public string DeviceType { get; set; }
        public string DeviceName { get; set; }

        public bool IsRead { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ReadAt { get; set; }
    }

    public class AlertListDto
    {
        public List<AlertItemDto> Items { get; set; } = new List<AlertItemDto>();
        public int Unread { get; set; }
    }

    /// <summary>موظفٌ وسهمُه في حدث: القائمةُ كلها تُعرض بعلاماتِها، لا المحدَّدون وحدهم.</summary>
    public class AlertRecipientDto
    {
        public int UserId { get; set; }
        public string FullName { get; set; }
        public string Username { get; set; }
        public string Role { get; set; }
        public bool IsEnabled { get; set; }

        /// <summary>true = قرارٌ صريح لهذا البرج، false = إرثُ «كل الأبراج» أو لا قرار.</summary>
        public bool ScopedToTower { get; set; }
    }

    /// <summary>
    /// ضبطُ المُحدَّدين لحدثٍ في برجٍ (أو في كل الأبراج عند صفر). القائمةُ الكاملة تُستبدل:
    /// من لم يُذكر في UserIds يُطفأ له، فأن تصلَ قائمةٌ ناقصةً وتنقصَ منها أسماء هو القرار.
    /// </summary>
    public class SetAlertRecipientsDto
    {
        public string EventType { get; set; }
        public int TowerSiteId { get; set; }
        public List<int> UserIds { get; set; }
    }
}
