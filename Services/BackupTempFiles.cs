using System;
using System.IO;

namespace ISPSystem.Services
{
    /// <summary>
    /// وسيطُ التطبيقِ كلُّه: مجلدٌ خاصٌّ لا أرشيفَ ولا /tmp العامّة — لنصوصِ النسخِ
    /// المفكوكةِ كما لقاعدةِ ShamTechPOS المرفوعةِ للاستيراد.
    /// كلُّ ملفٍ يُفكُّ أو يُرفعَ أو يُضغطَ هنا يُولَدُ باسمٍ فريدٍ داخلَ مجلدٍ لا
    /// يُدخلُه غيرُ مالكِه، ويمسحُ الكنسُ ما تركَهُ طلبٌ قتَلَهُ إعادةُ تشغيلٍ في منتصفِه.
    /// </summary>
    public static class BackupTempFiles
    {
        /// <summary>أقدمُ من هذا العمرِ لا يكونُ طلبٌ حيٌّ يحملُه، فيُمسحُ بلا تردّد.</summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(6);

        public static string Directory { get; } = Path.Combine(Path.GetTempPath(), "shamstc-backup");

        /// <summary>ملفٌ فارغٌ داخل المجلدِ الخاصِّ باسمٍ فريدٍ — لا ملفٍ أوّلَ يُتركُ ورائهُ.</summary>
        public static string Create(string prefix, string extension)
        {
            EnsurePrivateDirectory();
            var path = Path.Combine(Directory,
                $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}{extension}");

            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return path;
        }

        /// <summary>يُمسحُ كلُّ ما في المجلدِ أقدمُ من المهلةِ — بقاياَ طلبٍ ميتٍ لا أكثر.</summary>
        public static void SweepStale()
        {
            if (!System.IO.Directory.Exists(Directory)) return;
            foreach (var stale in System.IO.Directory.EnumerateFiles(Directory))
            {
                try
                {
                    if (System.IO.File.GetLastWriteTimeUtc(stale) < DateTime.UtcNow.Subtract(StaleAfter))
                        System.IO.File.Delete(stale);
                }
                catch { /* ملفٌ محجوزٌ بطلبٍ حيّ */ }
            }
        }

        private static void EnsurePrivateDirectory()
        {
            if (!System.IO.Directory.Exists(Directory))
                System.IO.Directory.CreateDirectory(Directory);
            // الأذنُ تُضبطُ كلَّ مرّةٍ لا عندَ الإنشاءِ وحدَه: مجلدٌ وُجِدَ في /tmp
            // المشتركِ بصلاحياتٍ سائبةٍ قبلَ أوّلِ إقلاعٍ يبقى وسيطَنا مكشوفاً لو تُرِكَ كما هو.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
