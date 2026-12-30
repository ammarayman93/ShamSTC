using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Helpers;
using ISPSystem.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ISPSystem.backend.Controllers
{
    [ApiController]
    [Route("api/settings")]
    // 🔐 م٨ من #422: كانَ الصنفُ كلُّهُ «Admin» وحدَهُ، فرمزُهُ «settings.manage» لا
    // قالبَ لهُ كما كانَ. والقيمةُ المضافةُ هنا عقدٌ لا سلوكٌ: الشاشةُ كانتْ تفتحُ
    // القائمةَ لمن يحملُ هذا الرمزَ والبابُ يردُّهُ، فإذا صارَ الاسمُ واحدًا في
    // الكتالوجِ والمتحكِّمِ اختفى التناقضُ وبقيتِ اليدُ التي تمرُّ هي هي.
    [Authorize(Policy = "Staff")]
    [HasPermission("settings.manage")]
    public class SystemSettingsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly SystemSettingService _settings;
        private readonly AuditService _audit;
        private readonly IConfiguration _config;
        private readonly BackupService _backups;

        public SystemSettingsController(AppDbContext context, SystemSettingService settings,
            AuditService audit, IConfiguration config, BackupService backups)
        {
            _context = context;
            _settings = settings;
            _audit = audit;
            _config = config;
            _backups = backups;
        }

        // 📋 كل أسطر الجدول كما هي — للتحقق ولأي أداةٍ تقرأ الصيغة القديمة.
        // اللوحة نفسها تستخدم /api/settings/catalog لأنها وحدها التي تعرف أي مفتاحٍ يُقرأ فعلاً.
        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var settings = await _context.SystemSettings.ToListAsync();
            return Ok(ApiResponse<List<SystemSetting>>.Ok(settings));
        }

        /// <summary>
        /// اللوحة كما يراها المدير: كل مفتاحٍ يعرفه النظام، وقيمته المخزَّنة وقيمته
        /// الافتراضية، وسطرٌ يقول من يستهلكه. الحقول التي لا يقرأها سطرٌ في الخلفية
        /// ليست هنا — كانت اللوحة القديمة تعرض «المصادقة الثنائية» و«مدة الجلسة»
        /// و«الشعار» وتكتبها في جدولٍ لا يفتحه أحد.
        /// </summary>
        [HttpGet("catalog")]
        public async Task<IActionResult> GetCatalog()
        {
            var stored = await _context.SystemSettings
                .Where(s => s.Key != null)
                .Select(s => new { s.Key, s.Value })
                .ToListAsync();

            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in stored)
            {
                if (!byKey.ContainsKey(row.Key)) byKey[row.Key] = row.Value;
            }

            var items = SettingsCatalog.All.Select(d => new
            {
                key = d.Key,
                group = d.Group,
                label = d.Label,
                kind = d.Kind.ToString().ToLowerInvariant(),
                value = SettingsCatalog.ForDisplay(d, byKey.TryGetValue(d.Key, out var v) ? v : null),
                stored = byKey.ContainsKey(d.Key),
                isDefault = string.Equals(
                    SettingsCatalog.ForDisplay(d, byKey.TryGetValue(d.Key, out var v2) ? v2 : null),
                    SettingsCatalog.ForDisplay(d, d.Default),
                    StringComparison.Ordinal),
                @default = d.Default,
                hint = d.Hint,
                usedBy = d.UsedBy,
                min = d.Min,
                max = d.Max,
                maxLength = d.MaxLength,
                required = d.Required
            }).ToList();

            // أسطرٌ بقيت من لوحاتٍ قديمة أو يدها كتبت عبر SQL: تُعرض منفصلةً حتى لا
            // يظن المدير أن حذفها من اللوحة سيغيّر شيئاً، وحتى لا تضيع قيمةٌ مخزَّنة.
            var orphans = stored
                .Where(s => SettingsCatalog.Find(s.Key) == null)
                .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { key = g.Key, value = g.First().Value })
                .OrderBy(x => x.key)
                .ToList();

            var groups = SettingsCatalog.Groups.Select(g => new
            {
                key = g.Key,
                label = g.Label,
                description = g.Description,
                items = items.Where(i => i.group == g.Key).ToList()
            }).ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                groups,
                foreignKeys = orphans,
                foreignNote = orphans.Count > 0
                    ? "هذه مفاتيح مخزَّنة لا يقرأها النظام في أي مكان. احتفظ بها إن كانت لأداةٍ خارجية، وحذفها لا يغيّر سلوك المنصة."
                    : null
            }));
        }

        /// <summary>
        /// ما يخدمه العملية فعلاً الآن من ملفات الإعدادات ومتغيّرات البيئة. هذه القيم
        /// ليست في جدول الإعدادات: تُعدَّل من appsettings.json أو المتغيّرات وتتطلّب
        /// إعادة تشغيل، فاللوحة تعرضها للقراءة حتى لا يعدو عليها المدير ثم يحفظ.
        /// </summary>
        [HttpGet("runtime")]
        public IActionResult GetRuntime()
        {
            string Bool(string path)
                => string.Equals(_config[path], "true", StringComparison.OrdinalIgnoreCase) ? "مفعّل" : "متوقّف";

            var sections = new List<object>
            {
                new
                {
                    title = "الأتمتة الخطِرة",
                    note = "تتحكم بما يكتبه النظام من تلقاء نفسه على القاعدة وعلى الراوترات.",
                    rows = new object[]
                    {
                        new { key = "Scheduling:Enabled", label = "فصل المنتهين تلقائياً", value = Bool("Scheduling:Enabled"),
                             hint = "false يعني لا كتابة Auth-Type:=Reject ولا إرسال CoA — الوضع الآمن للنسخ التجريبية." },
                        new { key = "Billing:Enabled", label = "الفوترة الآلية", value = Bool("Billing:Enabled"),
                             hint = $"تُشغَّل يومياً عند {_config["Billing:RunHour"]}:{_config["Billing:RunMinute"]} — تُصدر فواتير التجديد مسبقاً {Count(Num(_config["Billing:RenewalInvoiceDaysAhead"], 0), "يوماً واحداً", "يومين", "أياماً", "يوماً")}." },
                        new { key = "Seed:AllowDemoAccounts", label = "حسابات تجريبية عند الإقلاع", value = Bool("Seed:AllowDemoAccounts"),
                             hint = "يجب أن تكون متوقّفة على الإنتاج: كلماتها معروفة." },
                    }
                },
                new
                {
                    title = "الشبكة والراوترات",
                    note = "اتصال المنصة بأجهزة التوجيه وبسيرفر RADIUS.",
                    rows = new object[]
                    {
                        new { key = "MikroTik:Enabled", label = "الوصول إلى المايكروتيك", value = Bool("MikroTik:Enabled"),
                             hint = "متوقّف = لا فصل ولا قراءة جلسات حيّة؛ الشاشة تعمل من القاعدة فقط." },
                        new { key = "MikroTik:Ip", label = "عنوان الراوتر الافتراضي", value = string.IsNullOrWhiteSpace(_config["MikroTik:Ip"]) ? "(غير مضبوط)" : _config["MikroTik:Ip"] },
                        new { key = "Telemetry:Enabled", label = "القياس عن بعد للأبراج", value = Bool("Telemetry:Enabled"),
                             hint = $"دورة كل {Count(Num(_config["Telemetry:IntervalSeconds"], 0), "ثانية", "ثانيتَين", "ثوانٍ", "ثانية")}." },
                        new { key = "RadiusServer:Host", label = "سيرفر RADIUS", value = $"{_config["RadiusServer:Host"]}:{_config["RadiusServer:Port"]} (CoA {_config["RadiusServer:CoAPort"]})" },
                    }
                },
                new
                {
                    title = "التحليلات والتلخيص",
                    note = "طبقة radacct → ساعي/يومي (#121).",
                    rows = new object[]
                    {
                        new { key = "Analytics:RollupsEnabled", label = "عامل التلخيص الساعي", value = Bool("Analytics:RollupsEnabled"),
                             hint = "فعّله في وقتٍ هادئ: أول بناءٍ يمسح ساعات النافذة ويعيد حسابها. أو شغّل POST /api/analytics/rebuild." },
                        new { key = "Analytics:IntervalMinutes", label = "دورة التلخيص", value = Count(Num(_config["Analytics:IntervalMinutes"], 0), "دقيقة", "دقيقتان", "دقائق", "دقيقة") },
                        new { key = "Analytics:LookbackHours", label = "نافذة الإعادة لكل دورة", value = Count(Num(_config["Analytics:LookbackHours"], 0), "ساعة", "ساعتان", "ساعات", "ساعة") },
                        new { key = "Analytics:RetentionDays", label = "احتفاظ التلخيص", value = Num(_config["Analytics:RetentionDays"], 0) == 0
                            ? "بلا حذف"
                            : Count(Num(_config["Analytics:RetentionDays"], 0), "يوماً", "يومين", "أياماً", "يوماً") },
                        new { key = "Radacct:PartitioningEnabled", label = "تقسيم radacct", value = Bool("Radacct:PartitioningEnabled"),
                             hint = "تقسيم جدول الجلسات شهرياً — قرار على قاعدة الإنتاج لا نسخة تجريبية." },
                        new { key = "Radacct:KeepMonths", label = "احتفاظ أقسام الجلسات", value = Num(_config["Radacct:KeepMonths"], 0) == 0
                            ? "بلا حذف"
                            : Count(Num(_config["Radacct:KeepMonths"], 0), "شهراً", "شهرين", "أشهوراً", "شهراً"),
                             hint = "الحذف DROP PARTITION نهائي: يمحوا أقسام الأشهر المُسمّاة الأقدم من المدّة، ولا يمسّ p_history ولا الأقسام الحالية." },
                    }
                },
                new
                {
                    title = "النسخ الاحتياطي",
                    note = "خطّ النسخ يعمل من هذه القيم لا من جدول الإعدادات؛ الأزرار في تبويب النسخ.",
                    rows = new object[]
                    {
                        new { key = "Backup:Directory", label = "مجلد النسخ",
                             value = string.IsNullOrWhiteSpace(_config["Backup:Directory"])
                                 ? _backups.BackupDirectory + " (المجلد الافتراضي للتطبيق)"
                                 : _backups.BackupDirectory },
                        new { key = "Backup:CreateDaily", label = "نسخة يومية آلية", value = Bool("Backup:CreateDaily"),
                             hint = $"بحدٍّ أدنى {Count(Num(_config["Backup:MinIntervalHours"], 0), "ساعة", "ساعتين", "ساعات", "ساعة")} بين نسختين." },
                        new { key = "Backup:RetentionDays", label = "أيام الاحتفاظ",
                             value = Count(Num(_config["Backup:RetentionDays"], 0), "يوم", "يومان", "أياماً", "يوماً") },
                        new { key = "Backup:Encryption:Enabled", label = "تشفير النسخ", value = Bool("Backup:Encryption:Enabled"),
                             hint = "العبارة من متغيّر بيئة أو ملف، لا من هذه اللوحة ولا من قاعدة البيانات." },
                        new { key = "Backup:Offsite:Enabled", label = "دفع خارجي", value = Bool("Backup:Offsite:Enabled"),
                             hint = $"الأداة {_config["Backup:Offsite:Tool"]} إلى {_config["Backup:Offsite:Remote"]}" },
                    }
                },
                new
                {
                    title = "الدخول والجلسات",
                    note = "من ملفات الإعدادات: تغييرها يتطلب إعادة تشغيل ثم إعادة دخول.",
                    rows = new object[]
                    {
                        new { key = "Jwt:SessionHours", label = "عمر جلسة الموظف", value = SessionHours() + " ساعة",
                             hint = "يُطبَّق على التوكن وعلى ملف التعريف معاً — كان الاثنان رقمين مختلفين (5 و8)." },
                        new { key = "Jwt:Issuer", label = "مُصدِر التوكن", value = _config["Jwt:Issuer"] },
                        new { key = "Jwt:Key", label = "مفتاح التوقيع", value = "مضبوط (محجوب)" },
                    }
                },
                new
                {
                    title = "قواعد البيانات",
                    note = "سلاسل الاتصال من متغيّرات البيئة. تُعرض محجوبة كلمة المرور لأن ظهورها هنا يساوي ظهورها في أي لقطة شاشة.",
                    rows = new object[]
                    {
                        new { key = "ConnectionStrings:DefaultConnection", label = "قاعدة النظام", value = Mask(_config.GetConnectionString("DefaultConnection")) },
                        new { key = "ConnectionStrings:RadiusConnection", label = "قاعدة RADIUS",
                             value = string.IsNullOrWhiteSpace(_config.GetConnectionString("RadiusConnection"))
                                 ? "نفس قاعدة النظام"
                                 : Mask(_config.GetConnectionString("RadiusConnection")) },
                    }
                },
            };

            return Ok(ApiResponse<object>.Ok(new
            {
                environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production",
                version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "غير معروف",
                utcNow = DateTime.UtcNow,
                localNow = DateTime.Now,
                machine = Environment.MachineName,
                requiresRestart = true,
                sections
            }));
        }

        private int SessionHours()
        {
            var raw = _config["Jwt:SessionHours"];
            return int.TryParse(raw, out var h) && h > 0 ? h : 5;
        }

        private static int Num(string raw, int fallback) => int.TryParse(raw, out var n) ? n : fallback;

        /// <summary>
        /// العددُ العربيُّ مع صيغتِه: «7 يوم» و«5 ساعة» يقرأهما المدير خطأً، وكان نصُّ
        /// لوحة التشغيل يكتب الأرقام بلا صيغة جمعٍ عربيةٍ قط.
        /// </summary>
        private static string Count(int n, string sing, string dual, string few, string many)
            => n switch
            {
                1 => sing,
                2 => dual,
                >= 3 and <= 10 => $"{n} {few}",
                _ => $"{n} {many}",
            };

        private static string Mask(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return "(غير مضبوط — من متغيّر البيئة)";
            return Regex.Replace(connectionString,
                @"(?i)\b(password|pwd)\b\s*=\s*[^;]*",
                "$1=••••••");
        }

        // 🔑 جلب قيمة إعداد معين بواسطة المفتاح الخاص به
        [HttpGet("{key}")]
        public async Task<IActionResult> GetByKey(string key)
        {
            var descriptor = SettingsCatalog.Find(key);
            var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == key);

            if (setting == null && descriptor == null)
                return NotFound(ApiResponse<string>.Fail($"مفتاح الإعداد '{key}' غير موجود في النظام"));

            return Ok(ApiResponse<object>.Ok(new
            {
                key = key,
                value = descriptor != null
                    ? SettingsCatalog.ForDisplay(descriptor, setting?.Value ?? descriptor.Default)
                    : setting?.Value,
                @default = descriptor?.Default,
                group = descriptor?.Group ?? setting?.Group,
                label = descriptor?.Label,
                usedBy = descriptor?.UsedBy,
                stored = setting != null
            }));
        }

        /// <summary>تحديث أو إنشاء (Upsert) مفتاحٍ واحد بعد التحقق من نوعه.</summary>
        [HttpPut("{key}")]
        public async Task<IActionResult> Update(string key, [FromBody] UpdateSettingDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("البيانات المرسلة غير صالحة"));

            return await ApplyAsync(new Dictionary<string, string> { [key] = dto.Value });
        }

        /// <summary>
        /// حفظ اللوحة دفعةً واحدة: تُتحقّق كل القيم قبل أي كتابة، فيرفض الطلب كله
        /// برسالة عربية مفصّلة بدل أن تُحفظ أربعة حقول ويفشل الخامس في منتصف الرحلة.
        /// </summary>
        [HttpPut("bulk")]
        [HttpPatch]
        public async Task<IActionResult> UpdateBulk([FromBody] BulkSettingsDto dto)
        {
            if (dto?.Values == null || dto.Values.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("لم تُرسل أي قيمة لحفظها"));

            return await ApplyAsync(dto.Values);
        }

        private async Task<IActionResult> ApplyAsync(IDictionary<string, string> incoming)
        {
            var errors = new List<string>();
            var staged = new List<(SettingDescriptor Descriptor, string Next)>();

            foreach (var pair in incoming)
            {
                var descriptor = SettingsCatalog.Find(pair.Key);
                if (descriptor == null)
                {
                    errors.Add($"«{pair.Key}» ليس مفتاح إعدادٍ يعرفه النظام، فلا مكان لقيمته.");
                    continue;
                }

                if (!SettingsCatalog.TryClean(descriptor, pair.Value, out var cleaned, out var error))
                {
                    errors.Add(error);
                    continue;
                }

                staged.Add((descriptor, cleaned));
            }

            if (errors.Count > 0)
                return BadRequest(ApiResponse<string>.Fail(string.Join(" | ", errors)));

            if (staged.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("لم يُرسل أي إعدادٍ صالح للحفظ"));

            var keys = staged.Select(s => s.Descriptor.Key).ToList();
            var existing = await _context.SystemSettings.Where(s => keys.Contains(s.Key)).ToListAsync();
            var byKey = new Dictionary<string, SystemSetting>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in existing)
            {
                // المكرر من كتابةٍ متزامنة قديمة: تُحدَّث أول نسخة ويُكنَس الباقي،
                // وإلا بقي السطر الثاني يقرؤه جهةٌ أخرى وتظهر قيمتان للمفتاح نفسه.
                if (byKey.ContainsKey(row.Key)) { _context.SystemSettings.Remove(row); continue; }
                byKey[row.Key] = row;
            }

            var changes = new Dictionary<string, string>();
            foreach (var (descriptor, next) in staged)
            {
                if (byKey.TryGetValue(descriptor.Key, out var row))
                {
                    var previous = row.Value;
                    if (string.Equals(previous, next, StringComparison.Ordinal)) continue;
                    row.Value = next;
                    row.Group = descriptor.Group;
                    row.Description = descriptor.Label;
                    changes[descriptor.Key] = $"من «{Show(previous, descriptor)}» إلى «{Show(next, descriptor)}»";
                }
                else
                {
                    _context.SystemSettings.Add(new SystemSetting
                    {
                        Key = descriptor.Key,
                        Value = next,
                        Group = descriptor.Group,
                        Description = descriptor.Label
                    });
                    changes[descriptor.Key] = $"أُضيفت قيمة «{Show(next, descriptor)}» (كانت الافتراضية «{descriptor.Default}» هي التي تُخدم)";
                }
            }

            if (changes.Count == 0)
                return Ok(ApiResponse<string>.Ok("لا تغييرات: القيم المحفوظة هي نفسها التي أرسلتها اللوحة."));

            // مفتاح الإعداد اسمٌ لا صفّ: بلا تفردٍ كان سباق محرّرَين على المفتاح نفسه
            // يترك سطرين، فتصبح «أيّ قيمةٍ يقرأها النظام؟» سؤالاً بلا جواب.
            var affected = await _context.SaveChangesAsync();

            _settings.Invalidate();
            await _audit.LogChanges("SettingsUpdate", "SystemSetting", 0, changes);

            return Ok(ApiResponse<object>.Ok(new
            {
                applied = changes.Count,
                rows = affected,
                changes,
                message = $"تم حفظ {changes.Count} من إعدادات النظام."
            }, "تم الحفظ"));
        }

        private static string Show(string value, SettingDescriptor descriptor)
        {
            if (string.IsNullOrEmpty(value)) return descriptor.Default;
            return descriptor.Kind == SettingKind.Bool
                ? (string.Equals(value.Trim().ToLowerInvariant(), "true", StringComparison.Ordinal) ? "مفعّل" : "متوقّف")
                : value;
        }
    }

    // 🗂️ نموذج البيانات الخاص بنقل وتحديث الإعدادات
    public class UpdateSettingDto
    {
        public string Value { get; set; }
        public string Group { get; set; }
    }

    public class BulkSettingsDto
    {
        public Dictionary<string, string> Values { get; set; }
        public string Group { get; set; }
    }
}
