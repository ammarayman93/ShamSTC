using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// لوحةُ nas: جدولُ عملاءِ RADIUS كما هو في القاعدة، والحكمُ على كلِّ سطرٍ بما
    /// يسمعُ به clients.conf.
    ///
    /// الكتابةُ هنا كتابةٌ في قاعدةِ RADIUS وحدَها: لا تلمسُ راوتراً ولا تعيدُ توليدَ
    /// clients.conf — ذاك قرارُ البيئةِ عندَ إعادةِ إنشاءِ الحاوية، واللوحةُ تُخبرُ به
    /// ولا تفعلُه، لئلّا يظنَّ أحدٌ أنّ سطراً أخضرَ في الجدولِ يفتحُ باباً.
    /// </summary>
    [ApiController]
    [Route("api/radius/nas")]
    [Authorize(Policy = "Staff")]
    public class RadiusNasController : ControllerBase
    {
        /// <summary>الكيانُ كما يظهرُ في فلترِ سجلِ التدقيق.</summary>
        private const string AuditEntity = "RadiusNas";

        private readonly MikroTikDeviceService _devices;
        private readonly RadiusNasRegistry _nas;
        private readonly AuditService _audit;
        private readonly AppDbContext _context;

        public RadiusNasController(MikroTikDeviceService devices, RadiusNasRegistry nas,
            AuditService audit, AppDbContext context)
        {
            _devices = devices;
            _nas = nas;
            _audit = audit;
            _context = context;
        }

        /// <summary>اللوحةُ كلُّها: سطورُ nas إلى جانبِ بطاقاتِ السيرفراتِ وحكمِ القائمة.</summary>
        [HttpGet]
        [HasPermission("mikrotik.view", "mikrotik.manage")]
        public async Task<IActionResult> GetBoard()
        {
            var board = await _devices.ListNasAsync();
            return Ok(ApiResponse<object>.Ok(board));
        }

        [HttpPost]
        [HasPermission("mikrotik.manage")]
        public async Task<IActionResult> Create([FromBody] UpsertNasEntryRequest request)
        {
            var validation = Validate(request);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var res = await _nas.AddAsync(request.NasName, request.ShortName, request.Type,
                request.Secret, request.Description);
            if (!res.Ok)
            {
                await _audit.Log("CreateNas", AuditEntity, 0,
                    $"{(request.NasName ?? string.Empty).Trim()} — {res.Error}", "Failure");
                return BadRequest(ApiResponse<string>.Fail(res.Error));
            }

            await _audit.LogChanges("CreateNas", AuditEntity, res.Id,
                Describe(res.After, null));
            return Ok(ApiResponse<object>.Ok(res.After,
                AllowedNote(res.After)));
        }

        [HttpPut("{id}")]
        [HasPermission("mikrotik.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpsertNasEntryRequest request)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف السطر غير صالح"));
            var validation = Validate(request);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var res = await _nas.UpdateByIdAsync(id, request.NasName, request.ShortName,
                request.Type, request.Secret, request.Description);
            if (!res.Ok)
            {
                await _audit.Log("UpdateNas", AuditEntity, id,
                    $"{(request.NasName ?? string.Empty).Trim()} — {res.Error}", "Failure");
                return res.Missing
                    ? NotFound(ApiResponse<string>.Fail(res.Error))
                    : BadRequest(ApiResponse<string>.Fail(res.Error));
            }


            await _audit.LogChanges("UpdateNas", AuditEntity, id, Describe(res.After, res.Before));
            return Ok(ApiResponse<object>.Ok(res.After, AllowedNote(res.After)));
        }

        [HttpDelete("{id}")]
        [HasPermission("mikrotik.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف السطر غير صالح"));

            var res = await _nas.RemoveByIdAsync(id);
            if (!res.Ok)
            {
                await _audit.Log("DeleteNas", AuditEntity, id, res.Error, "Failure");
                return res.Missing
                    ? NotFound(ApiResponse<string>.Fail(res.Error))
                    : BadRequest(ApiResponse<string>.Fail(res.Error));
            }

            await _audit.LogChanges("DeleteNas", AuditEntity, id, new Dictionary<string, string>
            {
                ["nasname"] = $"حُذف السطر {res.Before.NasName}",
                ["shortname"] = res.Before.ShortName
            });

            // الحذفُ من الجدولِ لا يُسكِتُ راوتراً: ما يسمعُ به الراديوسُ هو clients.conf،
            // يبقى الأثرُ في تسميةِ الجلساتِ وفي حسابِ الاستخدامِ المتزامن لا في القبول.
            return Ok(ApiResponse<object>.Ok(new { id },
                $"حُذف {res.Before.NasName} من الجدول. لن يتوقفَ الراوترُ بهذا الحذف: الذي "
                + "يفتحُ البابَ هو clients.conf، والأثرُ الباقي في تسميةِ الجلساتِ والاستخدامِ المتزامن."));
        }

        /// <summary>
        /// إعادةُ تسجيلِ كلِّ السيرفراتِ دفعةً واحدة. تُرجعُ سطراً لكلِّ جهازٍ حتى لا
        /// يُلقّى الفشلُ بصمت، وتكتبُ شاهداً واحداً في السجلِ بالعددِ لا بالمفرد.
        /// </summary>
        [HttpPost("sync")]
        [HasPermission("mikrotik.manage")]
        public async Task<IActionResult> Sync()
        {
            var rows = await _devices.SyncNasAll();
            var ok = rows.Count(r => r.Ok);
            await _audit.Log("SyncNas", AuditEntity, 0,
                $"سُجِّل {ok} من {rows.Count} في جدول nas"
                + (ok == rows.Count ? string.Empty : $"، فشل {rows.Count - ok}"));
            return Ok(ApiResponse<object>.Ok(new
            {
                total = rows.Count,
                registered = ok,
                failed = rows.Count - ok,
                rows
            }, ok == rows.Count
                ? $"تم تسجيل {ok} من السيرفرات في جدول nas"
                : $"سُجِّل {ok} وفشل {rows.Count - ok} — راجع الرسائل في التفصيل"));
        }

        /// <summary>
        /// سجلُّ تغيّراتِ الجدولِ وحدَه. تُقرأُ من جدولِ التدقيقِ بفلترِ الكيانِ هنا،
        /// لا عبرَ ‎/audit‎: من يملكُ إدارةَ المايكروتيك وقد لا يملكُ قراءةَ السجلِ كلِّهِ
        /// يجبُ أن يرى ما تغيّرَ في nas، فالسؤالُ عن السطورِ لا عن المستخدمين.
        /// </summary>
        [HttpGet("changes")]
        [HasPermission("mikrotik.view", "mikrotik.manage")]
        public async Task<IActionResult> Changes(int take = 40)
        {
            if (take < 1 || take > 200) take = 40;
            var rows = await _context.AuditLogs.AsNoTracking()
                .Where(a => a.Entity == AuditEntity)
                .OrderByDescending(a => a.Id)
                .Take(take)
                .Select(a => new
                {
                    a.Id,
                    a.Date,
                    a.Action,
                    a.EntityId,
                    a.Username,
                    a.Outcome,
                    a.Details
                })
                .ToListAsync();
            return Ok(ApiResponse<object>.Ok(new { items = rows, total = rows.Count }));
        }

        private static string Validate(UpsertNasEntryRequest request)
        {
            if (request == null) return "بيانات السطر غير صالحة";

            return NetworkInputValidation.Identifier(request.NasName, "عنوان NAS", 128)
                ?? NetworkInputValidation.Text(request.ShortName, "الاسم القصير", 32)
                ?? NetworkInputValidation.Identifier(request.Type, "النوع", 30, required: false)
                ?? NetworkInputValidation.Secret(request.Secret, "سر RADIUS", 60, required: false)
                ?? NetworkInputValidation.Text(request.Description, "الوصف", 200);
        }

        /// <summary>
        /// وصفُ السطرِ للشاهدِ الإداري: أسماءٌ وأطوالٌ ومصادرُ لا مفاتيح. القيمةُ نفسُها
        /// لا تدخلُ السجلَ ولو صُحِّحت — صحوُ AuditService آخرَ الخطِّ لا أوّلَه.
        /// </summary>
        private static Dictionary<string, string> Describe(RadiusNasRegistry.NasEntry after,
            RadiusNasRegistry.NasEntry before)
        {
            var changes = new Dictionary<string, string>();
            if (after == null) return changes;

            Add(changes, "nasname", before?.NasName, after.NasName);
            Add(changes, "shortname", before?.ShortName, after.ShortName);
            Add(changes, "type", before?.Type, after.Type);
            Add(changes, "description", before?.Description, after.Description);
            if (before == null || before.SecretLength != after.SecretLength)
                // المفتاحُ يسمّي ما فيهِ: لو بقيَ «secret» لامتدَّ صاحيُ السجلِّ من بعدَ
                // النقطتينِ إلى أوّلِ فاصلٍ فمحَا الطولَ نفسَهُ الذي يَعدُّهُ، فصارَ الشاهدُ
                // في شاشةِ التدقيقِ نقاطاً — وشاهدٌ لا يُقرأُ أسوأُ من لا شاهدٍ (#277 #278).
                changes["secret_len"] = $"{after.SecretLength} محرفاً، ومصدره {SecretSource(after)}";
            return changes;
        }

        private static void Add(Dictionary<string, string> changes, string field,
            string before, string after)
        {
            var from = (before ?? string.Empty).Trim();
            var to = (after ?? string.Empty).Trim();
            if (string.Equals(from, to, StringComparison.Ordinal)) return;
            changes[field] = from.Length == 0 ? to : $"{from} ← {to}";
        }

        private static string SecretSource(RadiusNasRegistry.NasEntry entry)
            => entry.SecretLength == 0 ? "بلا سرّ"
                : entry.SecretEqualsGlobal ? "السرّ العام" : "سرّ الجهاز";

        /// <summary>
        /// ما الذي يقرّرُ قبولَ الطلبِ فعلاً بعدَ الكتابة. العبارةُ تُخبرُ بالقائمةِ لا
        /// تُغيّرُها: توليدُ clients.conf قرارُ إعادةِ إنشاءِ الحاوية.
        /// </summary>
        private string AllowedNote(RadiusNasRegistry.NasEntry after)
        {
            if (after == null) return "كُتب السطر في الجدول.";
            if (_nas.ReadClientsFromNas)
                return "الراديوس يقرأ العملاءَ من جدول nas: السطرُ نافذٌ من الآن.";
            return after.AllowedByClientsConf switch
            {
                true => "العنوانُ موجودٌ في clients.conf: السطرُ نافذٌ فعلاً.",
                false => "العنوانُ ليس في clients.conf: سيرفضُ الراديوسُ طلباتِ هذا الراوتر رغمَ السطرِ "
                    + "المكتوب، حتى يُضافَ العنوانُ إلى RADIUS_ALLOWED_CLIENTS وتُعادَ إنشاءُ حاويةِ radius.",
                _ => "قائمةُ المضيفينَ المسموحينِ غيرُ مضبوطةٍ في هذه البيئة: لا حكمَ على السطرِ قبلَ مراجعتِها."
            };
        }
    }
}
