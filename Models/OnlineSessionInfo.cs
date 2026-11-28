using System;
using System.Collections.Generic;

namespace ISPSystem.Models   // غيّر الـ namespace حسب مكان الملف عندك
{
    public class OnlineSessionInfo
    {
        public string Username { get; set; } = string.Empty;
        public string FramedIp { get; set; } = string.Empty;
        public string MacAddress { get; set; } = string.Empty;
        public DateTime? StartTime { get; set; }
        public string NasIp { get; set; } = string.Empty;
        public string SessionId { get; set; } = string.Empty;

        // اختياري — لو تحتاجهم لاحقاً
        public long? SessionTime { get; set; }
        public long? InputOctets { get; set; }
        public long? OutputOctets { get; set; }
    }
}