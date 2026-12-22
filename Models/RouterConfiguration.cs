using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    public class RouterConfiguration
    {
        public DateTime ReadAt { get; set; }
        public List<RouterConfigurationSection> Sections { get; set; } = new();
    }

    public class RouterConfigurationSection
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public string[] Fields { get; set; }
        public List<Dictionary<string, string>> Rows { get; set; } = new();
        public bool Truncated { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// سطرٌ من «/ip/pool» كما أجابَ الراوترُ: «ranges» نصُّ الراوتر لا مدىً محلولاً، فالتفسيرُ
    /// عملُ IPAM ويُسجَّلُ فشلُهُ على الشاشةِ بدلَ أن يُختَرَعَ ردٌّ صامتٌ.
    /// </summary>
    public class RouterIpPool
    {
        public string Name { get; set; }
        public string Ranges { get; set; }
        public string Comment { get; set; }
    }
}
