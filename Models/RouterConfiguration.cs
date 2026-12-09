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
}
