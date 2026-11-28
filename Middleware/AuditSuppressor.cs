using System;
using System.Collections.Concurrent;

namespace ISPSystem.Middleware
{
    /// <summary>
    /// بوابة منع إغراق سجل التدقيق: نفس المفتاح (نتيجة + مسار + مصدر) لا يُكتب أكثر من
    /// مرة كل خمس دقائق، وما يُسقط في الأثناء يُحمَل عدده إلى السطر التالي — فلا يغرق
    /// الجدول من هجمة، ولا يضيع حجمها.
    ///
    /// مستخرَج من SecurityAuditMiddleware لأن وسيط القُطع (429) يحتاج الحصن نفسه،
    /// واثنان يتخاصمان على نافذتين مختلفتين يعنيان سجلاً مضاعفاً تحت الضغط.
    /// </summary>
    internal static class AuditSuppressor
    {
        private const int WindowMinutes = 5;
        private const int MaxTrackedKeys = 5000;

        private static readonly ConcurrentDictionary<string, Entry> Recent = new();
        private static DateTime _lastSweepUtc = DateTime.UtcNow;

        private class Entry
        {
            public DateTime FirstSeenUtc;
            public DateTime LastLoggedUtc;
            public int Suppressed;
        }

        /// <summary>يوافق على الكتابة مرة كل WindowMinutes، ويعيد عدد ما أُسقط قبل هذه السطْرة.</summary>
        public static bool ShouldWrite(string key, out int suppressed)
        {
            var now = DateTime.UtcNow;
            SweepIfBloating(now);

            // أول ظهور للمفتاح يُكتب دائماً: لو وُلد السطر بـ LastLoggedUtc = now لابتلع
            // النافذةَ الأولى كلها، وأولُ حدث في الهجمة هو أولُ ما يريد الحارسُ رؤيته.
            var entry = Recent.AddOrUpdate(key,
                _ => new Entry { FirstSeenUtc = now, LastLoggedUtc = DateTime.MinValue, Suppressed = 0 },
                (_, existing) => existing);

            lock (entry)
            {
                if (now - entry.LastLoggedUtc >= TimeSpan.FromMinutes(WindowMinutes))
                {
                    suppressed = entry.Suppressed;
                    entry.Suppressed = 0;
                    entry.LastLoggedUtc = now;
                    return true;
                }
                entry.Suppressed++;
                suppressed = 0;
                return false;
            }
        }

        private static void SweepIfBloating(DateTime now)
        {
            if (Recent.Count < MaxTrackedKeys && now - _lastSweepUtc < TimeSpan.FromHours(1)) return;
            _lastSweepUtc = now;
            foreach (var pair in Recent)
                if (now - pair.Value.LastLoggedUtc > TimeSpan.FromHours(2))
                    Recent.TryRemove(pair.Key, out _);
        }
    }
}
