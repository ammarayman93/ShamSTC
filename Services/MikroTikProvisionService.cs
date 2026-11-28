using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// قوالب الضبط وتطبيقها. القالبُ نصُّ RouterOS كما يكتبه الفنيّ، وهذه الطبقة
    /// هي الوحيدة التي تحوّله أوامرَ وتُمرّره على الجهاز — فالحارسُ هنا لا في
    /// الشاشة، والشاشةُ قد تُفتح من جوالٍ لا يتذكّر أن `/system reset` كارثة.
    /// </summary>
    public class MikroTikProvisionService
    {
        private readonly AppDbContext _db;
        private readonly MikroTikService _mikroTik;
        private readonly AuditService _audit;
        private readonly ILogger<MikroTikProvisionService> _logger;

        /// <summary>
        /// مساراتٌ لا تمرّ من قالبٍ أبداً: ما يمسح إعدادات اللوحة أو يُطفئها ليس
        /// «ضبطاً»، وسطرٌ واحدٌ منها محفوظاً في قالبٍ مُفتَرَض يعني أن كل جهازٍ
        /// جديدٍ في الشبكة سيُصفّر نفسَه بنفسه. إعادة التشغيل ليست هنا — بعض
        /// الترقية تحتاجه، وهو لا يمسح شيئاً.
        /// </summary>
        private static readonly string[] ForbiddenPaths =
        {
            "reset-configuration", "factory-reset", "system shutdown"
        };

        public MikroTikProvisionService(AppDbContext db, MikroTikService mikroTik,
            AuditService audit, ILogger<MikroTikProvisionService> logger)
        {
            _db = db;
            _mikroTik = mikroTik;
            _audit = audit;
            _logger = logger;
        }

        public async Task<List<MikroTikProvisionProfile>> ListAsync()
            => await _db.MikroTikProvisionProfiles
                .OrderByDescending(p => p.IsDefault)
                .ThenBy(p => p.Name)
                .ToListAsync();

        public async Task<MikroTikProvisionProfile> GetAsync(int id)
            => await _db.MikroTikProvisionProfiles.FindAsync(id);

        /// <summary>
        /// إنشاء أو تعديل. النصُّ يُترجَم هنا لا عند التطبيق: قالبٌ لا يُترجم هو
        /// سطرٌ ميتٌ انتظر حتى ضغطةِ تطبيقٍ على جهازٍ حيّ ليُخبر صاحبه أنه خطأ.
        /// </summary>
        public async Task<MikroTikProvisionProfile> SaveAsync(int? id, string name,
            string description, string commands, bool isDefault, bool isActive)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم القالب مطلوب");
            if (name.Trim().Length > 120)
                throw new Exception("اسم القالب طويل (120 حرفاً كحدٍّ أقصى)");

            var sentences = Compile(commands);

            var profile = id == null ? new MikroTikProvisionProfile() : await GetAsync(id.Value);
            if (id != null && profile == null)
                throw new Exception($"قالب ضبطٍ رقم {id} غير موجود");

            profile.Name = name.Trim();
            profile.Description = Trim(description, 400);
            profile.Commands = commands ?? "";
            profile.IsActive = isActive;
            profile.UpdatedAt = profile.Id == 0 ? null : DateTime.Now;

            if (profile.Id == 0)
            {
                profile.CreatedAt = DateTime.Now;
                _db.MikroTikProvisionProfiles.Add(profile);
            }

            await _db.SaveChangesAsync();

            // الافتراضيةُ واحدةٌ بالخدمة: MySQL لا يعرف «فريد حين تكون true»،
            // وقالبان مفتَرضان يعنيان أن الشاشة لا تعرف أيهما سيُختار عند التسجيل.
            if (isDefault)
            {
                var others = await _db.MikroTikProvisionProfiles
                    .Where(p => p.Id != profile.Id && p.IsDefault)
                    .ToListAsync();
                foreach (var other in others) other.IsDefault = false;
            }
            profile.IsDefault = isDefault;
            await _db.SaveChangesAsync();

            await _audit.Log(id == null ? "CreateProvisionProfile" : "UpdateProvisionProfile",
                "MikroTikProvisionProfile", profile.Id,
                $"قالب «{profile.Name}» — {sentences.Count} أمراً");

            return profile;
        }

        public async Task<bool> DeleteAsync(int id)
        {
            var profile = await GetAsync(id);
            if (profile == null) return false;

            _db.MikroTikProvisionProfiles.Remove(profile);
            await _db.SaveChangesAsync();
            await _audit.Log("DeleteProvisionProfile", "MikroTikProvisionProfile", id,
                $"حُذف قالب «{profile.Name}»");
            return true;
        }

        /// <summary>
        /// نصُّ القالب إلى أوامر API. سطرٌ لكل أمر: المسارُ أولاً كما في التيرمنال،
        /// ثم الوسائط key=value. التعليقُ بـ # والفراغ يُتجاهلان، والسطرُ الفاسد
        /// يُرفَض برقمه — «السطر 7» ينفع الفنيّ أكثر من «أمر غير صالح».
        /// </summary>
        public static List<string[]> Compile(string text)
        {
            var sentences = new List<string[]>();
            if (string.IsNullOrWhiteSpace(text))
                throw new Exception("القالب فارغ — اكتب أمراً واحداً على الأقل");

            var lines = text.Replace("\r", "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                var tokens = Tokenize(line, i + 1);
                if (tokens.Count == 0 || !tokens[0].StartsWith("/"))
                    throw new Exception($"السطر {i + 1}: الأمر يجب أن يبدأ بمسارٍ مثل ‎/ip address add");

                var path = new List<string>();
                var words = new List<string>();
                bool readingPath = true;

                foreach (var token in tokens)
                {
                    if (readingPath)
                    {
                        if (token.Contains('='))
                        {
                            readingPath = false;
                            words.Add("=" + token);
                            continue;
                        }
                        path.Add(token.TrimStart('/'));
                        continue;
                    }
                    words.Add(token.StartsWith("=") ? token : "=" + token);
                }

                var command = "/" + string.Join("/", path.Where(p => p.Length > 0));

                if (IsForbidden(command, words))
                    throw new Exception($"السطر {i + 1}: الأمر ‎{command} ممنوع في القوالب — "
                        + "ما يمسح إعدادات الجهاز أو يُطفئه لا يُدفع من لوحةٍ لكل الأجهزة دفعةً واحدة");

                sentences.Add(new[] { command }.Concat(words).ToArray());
            }

            if (sentences.Count == 0)
                throw new Exception("لا أمر في القالب — السطور الفارغة والتعليقات لا تُنفَّذ");
            if (sentences.Count > 200)
                throw new Exception($"القالب طويل ({sentences.Count} أمراً) — 200 كحدٍّ أقصى");

            return sentences;
        }

        /// <summary>
        /// المسارُ والوسائط معاً: «المسارُ محظور» وحده كان يترك ثغرةً مفتوحة،
        /// فـ ‎/system script add source="/system reset-configuration" مسارُه بريءٌ
        /// وحمولُه يُصفّر اللوحة.
        /// </summary>
        private static bool IsForbidden(string command, List<string> words)
        {
            var flat = (command + " " + string.Join(" ", words))
                .Replace('/', ' ').Replace("  ", " ").Trim().ToLowerInvariant();
            return ForbiddenPaths.Any(f => flat.Contains(f));
        }

        /// <summary>تقطيعٌ يحترم الاقتباس: comment="برج النوى 2" وسيطٌ واحد لا ثلاثة.</summary>
        private static List<string> Tokenize(string line, int lineNumber)
        {
            var tokens = new List<string>();
            var current = new System.Text.StringBuilder();
            bool inQuotes = false;

            foreach (var c in line)
            {
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }
                if (!inQuotes && (c == ' ' || c == '\t'))
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                    }
                    continue;
                }
                current.Append(c);
            }

            if (inQuotes)
                throw new Exception($"السطر {lineNumber}: اقتباسٌ غير مغلق");
            if (current.Length > 0) tokens.Add(current.ToString());

            return tokens;
        }

        /// <summary>تطبيقُ قالبٍ على جهازٍ مسجّل: الاعتماديات من البطاقة المشفّرة.</summary>
        public async Task<List<CommandOutcome>> ApplyToDeviceAsync(int deviceId, int profileId)
        {
            var device = await _db.MikroTikDevices.FindAsync(deviceId);
            if (device == null) throw new Exception("الجهاز غير موجود");
            if (!device.IsEnabled)
                throw new Exception($"الجهاز «{device.Name}» معطل — فعّله من صفحة السيرفرات أولاً");

            var profile = await GetAsync(profileId);
            if (profile == null) throw new Exception("قالب الضبط غير موجود");
            if (!profile.IsActive) throw new Exception("القالب معطّل");

            var outcomes = await _mikroTik.RunCommandsAsync(device, Compile(profile.Commands));
            await FinishAsync(profile, device.Name, outcomes);
            return outcomes;
        }

        /// <summary>
        /// تطبيقُ قالبٍ على عنوانٍ لم تُفتح له بطاقة بعد — هذه هي الشاشة التي
        /// ينتظرها الفنيّ عند صندوقٍ جديد في الكرتونة. كلمة المرور تمرّ في الطلب
        /// وتُرمى مع الردّ: لا تُخزَّن ولا تُسجَّل ولا تظهر في أي سجلّ.
        /// </summary>
        public async Task<List<CommandOutcome>> ApplyToAddressAsync(
            string address, int port, string username, string password, int profileId)
        {
            var profile = await GetAsync(profileId);
            if (profile == null) throw new Exception("قالب الضبط غير موجود");
            if (!profile.IsActive) throw new Exception("القالب معطّل");

            var outcomes = await _mikroTik.RunCommandsAsync(
                address, port <= 0 ? 8728 : port, username, password, Compile(profile.Commands));
            await FinishAsync(profile, address.Trim(), outcomes);
            return outcomes;
        }

        private async Task FinishAsync(MikroTikProvisionProfile profile, string target,
            List<CommandOutcome> outcomes)
        {
            profile.LastAppliedAt = DateTime.Now;
            await _db.SaveChangesAsync();

            var failed = outcomes.Count(o => !o.Ok);
            // التفاصيل بلا وسائط: الأمرُ نفسه قد يحمل عنواناً أو مفتاحاً، والسجلُ يُقرأ
            // على شاشة، والنتيجةُ «كم نجح» تكفي من يعرف أيَّ قالبٍ ضغط.
            await _audit.Log("ApplyProvisionProfile", "MikroTikProvisionProfile", profile.Id,
                $"قالب «{profile.Name}» على {target}: {outcomes.Count - failed} نجح و{failed} فشل",
                failed == 0 ? "Success" : "Warning");

            if (failed > 0)
                _logger.LogWarning("قالب {Profile} على {Target}: {Failed} أمراً فشل",
                    profile.Name, target, failed);
        }

        private static string Trim(string v, int max)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var t = v.Trim();
            return t.Length <= max ? t : t[..max];
        }
    }
}
