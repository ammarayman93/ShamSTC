using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// النافذةُ الوحيدةُ التي تُخرجُ سرّاً من الخادم، وهي للأدمن وحدَه.
    ///
    /// الحقيقةُ التي تُبنى عليها الردودُ لا الاختصار: كلمةُ مرورِ المشتركِ نصٌّ صريحٌ في
    /// radcheck لأن الراديوسَ يحتاجُها نصّاً، وسرُّ الراوترِ في nas كذلك، وسرُّ الدخولِ إلى
    /// الجهازِ مشفّرٌ في البطاقةِ ويُفكُّ عندَ الطلب، أما كلمةُ مرورِ اللوحةِ والموظفينَ
    /// فbcrypt — لا تُكشفُ أبداً وتُعادُ تعيينُها، والردُّ يقولُ ذلك ولا يسكتُ عنه.
    ///
    /// كلُّ كشفٍ سطرٌ في سجلِ التدقيقِ بالطولِ والمصدرِ لا بالقيمة، وكلُّ ردٍّ no-store،
    /// ولا قائمةٍ تخرجُ وفيها أسرارُها: الشاشةُ تطلبُ عنصراً واحداً بيدِ من يراهُ، فتبقى
    /// الرحلةُ قابلةً للتتبّعِ بدلاً من دفعةٍ واحدةٍ يقرأُها الحاسبُ ثم تُنسى.
    ///
    /// البابُ <c>Secrets:RevealEnabled</c> مُطفأٌ افتراضياً: القراءةُ من هنا صلاحيةٌ
    /// ميدانيةٌ لا حالةٌ دائمةٌ للوحة، ومطفأٌ مسموعٌ لا صامت — /state يصرّحُ بالاسم.
    /// </summary>
    [ApiController]
    [Route("api/secrets")]
    [Authorize(Roles = "Admin")]
    public class SecretsController : ControllerBase
    {
        /// <summary>متغيّرُ البيئةِ الذي يفتحُ الباب — يُسمَّى في الرفضِ لا يوصف.</summary>
        public const string GateVariable = "SECRETS_REVEAL_ENABLED";

        /// <summary>اسمُ الحدثِ في فلترِ سجلِ التدقيق.</summary>
        private const string AuditAction = "RevealSecret";

        private readonly IConfiguration _config;
        private readonly AppDbContext _context;
        private readonly RadiusNasRegistry _nas;
        private readonly AuditService _audit;

        public SecretsController(IConfiguration config, AppDbContext context,
            RadiusNasRegistry nas, AuditService audit)
        {
            _config = config;
            _context = context;
            _nas = nas;
            _audit = audit;
        }

        private bool RevealEnabled => _config.GetValue("Secrets:RevealEnabled", false);

        /// <summary>
        /// الجردُ بلا قيم: أيُّ صنفٍ قابلٌ للكشفِ في هذه البيئة، وكم عنصراً فيه، ولماذا
        /// يُطفأُ الباب. يعملُ دائماً — فالمطلوبُ من الشاشةِ أن تشرحَ الرفضَ لا أن تصطدمَ به.
        /// </summary>
        [HttpGet("state")]
        public async Task<IActionResult> State()
        {
            NoStore();
            var devices = await _context.MikroTikDevices.AsNoTracking()
                .Select(d => new { d.Id, d.Username, d.Password, d.RadiusSecret })
                .ToListAsync();
            var nasRows = await _nas.ListAsync();
            var globalSecret = (_config["RadiusServer:Secret"] ?? string.Empty).Trim();
            var clients = await _context.Clients.AsNoTracking().CountAsync();
            var users = await _context.Users.AsNoTracking().CountAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                revealEnabled = RevealEnabled,
                gateVariable = GateVariable,
                gateKey = "Secrets:RevealEnabled",
                globalSecretConfigured = globalSecret.Length > 0,
                globalSecretLength = globalSecret.Length,
                readClientsFromNas = _nas.ReadClientsFromNas,
                nas = new
                {
                    readable = nasRows != null,
                    rows = nasRows?.Count ?? 0,
                    withSecret = nasRows?.Count(r => r.SecretLength > 0) ?? 0
                },
                devices = new
                {
                    total = devices.Count,
                    withLoginPassword = devices.Count(d => !string.IsNullOrEmpty(d.Password)),
                    withRadiusSecret = devices.Count(d => !string.IsNullOrEmpty(d.RadiusSecret))
                },
                classes = new object[]
                {
                    new
                    {
                        key = "radiusClient",
                        label = "كلمة مرور المشترك في RADIUS",
                        revealable = true,
                        where = "radcheck.Cleartext-Password",
                        count = clients,
                        note = "نصٌّ صريحٌ في القاعدة لأن الراديوسَ نفسَهُ يقارنُها نصّاً — "
                            + "تُكشفُ من صفحة العملاء أو من هنا عنصراً عنصراً."
                    },
                    new
                    {
                        key = "nasSecret",
                        label = "سر RADIUS للراوتر (nas.secret)",
                        revealable = true,
                        where = "nas.secret",
                        count = nasRows?.Count ?? 0,
                        note = _nas.ReadClientsFromNas
                            ? "قراءةُ العملاءِ من الجدولِ مُفعَّلة، فهذا السرُّ هو المعمولُ به."
                            : "النافذُ فعلياً هو السرُّ في clients.conf؛ ما هنا نسخةٌ قد لا يُعملُ بها."
                    },
                    new
                    {
                        key = "device",
                        label = "دخول الراوتر نفسه (RouterOS)",
                        revealable = true,
                        where = "MikroTikDevices.Password",
                        count = devices.Count,
                        note = "مشفّرٌ في القاعدةِ بـ Data Protection ويُفكُّ عندَ الطلب. قيمةٌ فارغةٌ "
                            + "مع بطاقتِها تعني إما أنها لم تُضبط وإما أن حلقةَ المفاتيحِ ضاعت — "
                            + "أعِدْ كتابتَها في البطاقةِ ولا تُحمّلِ الشاشةَ ذنبَ غيرِها."
                    },
                    new
                    {
                        key = "panel",
                        label = "كلمات مرور اللوحة والموظفين",
                        revealable = false,
                        where = "Users.Password / Clients.Password (bcrypt)",
                        count = users,
                        note = "لا تُكشفُ إطلاقاً: bcrypt اتجاهٌ واحد، ومن يدّعي كشفَها يكذبُ أو "
                            + "يخزّنُ نصّاً سِرّاً. السبيلُ إعادةُ التعيينِ من شاشةِ المستخدمين أو العملاء."
                    }
                }
            }));
        }

        /// <summary>سرُّ سطرٍ واحدٍ في جدول nas — للطلبِ الصريحِ لا للقائمة.</summary>
        [HttpGet("nas/{id}")]
        public async Task<IActionResult> NasSecret(int id)
        {
            NoStore();
            var denied = await Gate("NasSecret", id);
            if (denied != null) return denied;

            var res = await _nas.RevealSecretAsync(id);
            if (!res.Ok)
            {
                await _audit.Log(AuditAction, "NasSecret", id,
                    $"فشل الكشف عن السطر {id} — {res.Error}", "Failure");
                return res.Unreadable
                    ? StatusCode(503, ApiResponse<string>.Fail(res.Error))
                    : NotFound(ApiResponse<string>.Fail(res.Error));
            }

            var length = (res.Secret ?? string.Empty).Length;
            await _audit.Log(AuditAction, "NasSecret", id,
                $"سطرُ nas للعنوان {res.NasName}: {length} محرفاً، "
                + (length == 0 ? "بلا سرّ" : res.EqualsGlobal ? "يطابق السرَّ العام" : "سرٌّ فردي"));

            return Ok(ApiResponse<object>.Ok(new
            {
                id,
                nasName = res.NasName,
                secret = res.Secret,
                length,
                equalsGlobal = res.EqualsGlobal,
                source = _nas.ReadClientsFromNas
                    ? "نافذٌ: الراديوسُ يقرأُ العملاءَ من جدول nas"
                    : "نسخةٌ في الجدول: النافذُ فعلياً ما في clients.conf"
            }, length == 0
                ? "السطرُ لا يحملُ سرّاً — الراوترُ يُصادقُ على السرِّ العام"
                : "هذا هو المكتوبُ في عمودِ secret لسطرِ nas"));
        }

        /// <summary>بطاقةُ سيرفرٍ واحدة: اسمُ الدخولِ وكلمتُه وسرُّه في RADIUS.</summary>
        [HttpGet("mikrotik/{id}")]
        public async Task<IActionResult> DeviceSecret(int id)
        {
            NoStore();
            var denied = await Gate("MikroTikDevice", id);
            if (denied != null) return denied;

            var device = await _context.MikroTikDevices.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("السيرفر غير موجود"));

            var login = device.Password ?? string.Empty;
            var radius = device.RadiusSecret ?? string.Empty;
            await _audit.Log(AuditAction, "MikroTikDevice", id,
                $"بطاقةُ {device.Name}: دخولُ الراوتر {login.Length} محرفاً، "
                + $"سرُّ RADIUS {radius.Length} محرفاً");

            return Ok(ApiResponse<object>.Ok(new
            {
                id,
                name = device.Name,
                ipAddress = device.IpAddress,
                username = device.Username,
                password = login,
                passwordLength = login.Length,
                radiusSecret = radius,
                radiusSecretLength = radius.Length,
                note = (login.Length == 0 || radius.Length == 0)
                    ? "قيمةٌ فارغةٌ هنا إما أنها لم تُضبط في البطاقة وإما أن مفاتيحَ "
                      + "Data Protection تغيّرت منذ كُتبت — أعدْ إدخالَها من صفحة السيرفرات."
                    : null
            }, "كلمةُ دخولِ الراوترِ وسرُّهُ في RADIUS — لا يظهرانِ في أيِّ قائمةِ أجهزة"));
        }

        /// <summary>السرُّ العامُ الذي يولّدهُ entrypoint.sh في clients.conf.</summary>
        [HttpGet("radius/global")]
        public async Task<IActionResult> GlobalSecret()
        {
            NoStore();
            var denied = await Gate("RadiusGlobalSecret", 0);
            if (denied != null) return denied;

            var secret = (_config["RadiusServer:Secret"] ?? string.Empty).Trim();
            await _audit.Log(AuditAction, "RadiusGlobalSecret", 0,
                $"السرُّ العامُّ من بيئةِ الخادم: {secret.Length} محرفاً");

            if (secret.Length == 0)
                return NotFound(ApiResponse<string>.Fail(
                    "لا سرَّ عامًّا مضبوطاً: RADIUS_SHARED_SECRET فارغٌ في بيئةِ الخادم"));

            return Ok(ApiResponse<object>.Ok(new
            {
                secret,
                length = secret.Length,
                from = "RadiusServer:Secret / RADIUS_SHARED_SECRET",
                note = "هو الذي تقرأُهُ حاويةُ radius في clients.conf؛ اختلافُ راوترٍ عنه "
                    + "يعني أن طلباتِهِ تُرفضُ وإن خضِرَّ سطرُهُ في جدول nas."
            }, "السرُّ المشتركُ بين الخادمِ والراوترات"));
        }

        /// <summary>
        /// رفضٌ يسمّي البابَ لا يكتفي بـ «ممنوع»: مُطفأٌ بلا شرحٍ يجعلُ الأدمنَ يظنُّ أن
        /// الصلاحيةِ ناقصةٌ فيبحثُ في الصلاحياتِ بينما القرارُ في البيئة.
        /// والرفضُ نفسُهُ سطرٌ في السجلِّ: بابٌ مُطفأٌ لا يتركُ أثراً يجعلُ «لم يطلبْ أحدٌ»
        /// و«طلبَ أدمنٌ ورُفضَ» سيّانِ، والفرقُ بينَهما هو الشاهدُ إذا سُئِلَ الغدَ مَن جرّبَ.
        /// </summary>
        private async Task<IActionResult> Gate(string entity, int id)
        {
            if (RevealEnabled) return null;

            await _audit.Log(AuditAction, entity, id,
                $"حاولَ الكشفَ والبابُ مُطفأٌ ({GateVariable}=false)", "Failure");

            return StatusCode(403, ApiResponse<string>.Fail(
                $"الكشفُ مطفأٌ في هذه البيئة. البابُ Secrets:RevealEnabled (المتغيّر {GateVariable}) "
                + "false افتراضياً لأن كشفَ الأسرارِ صلاحيةٌ ميدانيةٌ لا حالةُ شاشةٍ دائمة: "
                + "اضبطْه true وأعدْ إنشاءَ الحاويةِ عند الحاجة، ثم أطفئْهُ. "
                + "أما كلماتُ مرورِ المشتركين فمسارُها صفحةُ العملاءَ وحدَها، وهذا البابُ "
                + "لا يحكمُ ذلكَ المسارَ ولا يفتحُهُ ولا يغلقُهُ."));
        }

        private void NoStore()
        {
            Response.Headers["Cache-Control"] = "no-store, max-age=0";
            Response.Headers["Pragma"] = "no-cache";
        }
    }
}
