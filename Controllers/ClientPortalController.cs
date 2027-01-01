using System;
using System.Linq;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;

namespace ISPSystem.backend.Controllers
{
    /// <summary>
    /// نقاط بوابة العميل. منفصلة عن MaterialsController/ProductsController لأن كلاهما
    /// خلف سياسة Staff، ولكل منهما projection تعيد CostPrice — أي سعر التكلفة نفسه.
    /// هنا لا يخرج للعميل أي حقل غير تسعيرة البيع.
    /// </summary>
    [ApiController]
    [Route("api/client-portal")]
    [Authorize]
    public class ClientPortalController : ControllerBase
    {
        private const int MaxPageSize = 100;

        // الجلسة تمرّ عبر PAP/CHAP من الراوتر: رموز التركيب أو المسافات تُرفض
        // عند المصادمة بلا سبب يراه العميل، فتمنع من المنبع.
        private static readonly Regex PasswordShape =
            new Regex("^[A-Za-z0-9._@#-]+$", RegexOptions.Compiled);

        private readonly AppDbContext _context;
        private readonly PasswordService _password;
        private readonly RadiusService _radius;
        private readonly AuditService _audit;
        private readonly AuthSecurityService _auth;

        public ClientPortalController(AppDbContext context, PasswordService password,
            RadiusService radius, AuditService audit, AuthSecurityService auth)
        {
            _context = context;
            _password = password;
            _radius = radius;
            _audit = audit;
            _auth = auth;
        }

        // NameIdentifier يحمل Id العميل فقط حين صدر التوكن لبوابة العميل
        // (JwtService.GenerateToken(client) يضع Type=client).
        private int? ClientAccountId
        {
            get
            {
                if (!string.Equals(User.FindFirstValue("Type"), "client", StringComparison.OrdinalIgnoreCase))
                    return null;
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        /// <summary>
        /// كتالوج المواد المتاحة للبيع. الكميات لا تُعرض كرقم: ما يهم العميل هو
        /// «متوفر» أم لا، والمخزون الحالي في القاعدة لا يُؤتمن على رقم ظاهر للزبائن.
        /// البحث يقبل الاسم أو الرمز أو الباركود لأن البائع يمسح الباركود بعادته.
        /// </summary>
        [HttpGet("catalog")]
        public async Task<IActionResult> GetCatalog(
            [FromQuery] string search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 24)
        {
            if (!ClientAccountId.HasValue)
                return Forbid();

            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 24;

            // سعر صفر يعني المادة غير مسعّرة بعد، لا أنها مجاناً: استيراد ShamTechPOS
            // يأتي بلا sale price لمعظم المواد، فالبضاعة بلا سعر ليست معروضة للبيع.
            var query = _context.Products.AsNoTracking()
                .Where(p => p.IsActive && p.SellPrice > 0);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                query = query.Where(p => p.Name.Contains(s) || p.Code == s || p.Barcode == s);
            }

            var total = await query.CountAsync();
            var items = await query
                .OrderBy(p => p.Name)
                .ThenBy(p => p.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.Category,
                    p.Unit,
                    p.Description,
                    price = p.SellPrice,
                    // سعرُ البطاقة بعملةِ البطاقة: بلا هذا الحقلِ لا تملكُ الشاشةُ أن
                    // تقولَ لأيِّ عملةٍ هذا الرقم، فتُسمِّيَ دولارَ الرفِّ ليرةً في وجهِ
                    // من يدفع — والكتالوجُ كلُّه اليومَ بالدولارِ ما لم تُبدِّلْهُ البطاقة.
                    currency = GoodsPricing.Effective(p.PriceCurrency),
                    inStock = p.Quantity > 0,
                    hasImage = p.Image != null && p.Image != ""
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new { total, page, pageSize, items }));
        }

        /// <summary>
        /// صورة المادة تُخدَم وحدها ولا تُدرج في القائمة: مئة صورة 40 كيلوبايت تعني
        /// خمسة ميغابايت في أول شاشة يفتحها العميل على اتصال موبايل.
        /// </summary>
        [HttpGet("catalog/{id:int}/image")]
        public async Task<IActionResult> GetCatalogImage(int id)
        {
            if (!ClientAccountId.HasValue)
                return Forbid();

            // نفس شرط الكتالوج: بلاهُ كان مسار الصورة يسرّب صور مواد غير معروضة للبيع.
            var image = await _context.Products.AsNoTracking()
                .Where(p => p.Id == id && p.IsActive && p.SellPrice > 0)
                .Select(p => p.Image)
                .FirstOrDefaultAsync();

            if (string.IsNullOrEmpty(image))
                return NotFound();

            // الصورة مخزّنة data URL (نفس طريقة صور العقود):نفكّها إلى بايتات ونوع.
            var comma = image.IndexOf(',');
            if (!image.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0)
                return NotFound();

            var meta = image.Substring(5, comma - 5);
            var semi = meta.IndexOf(';');
            var type = semi > 0 ? meta.Substring(0, semi) : meta;
            try
            {
                var bytes = Convert.FromBase64String(image.Substring(comma + 1));
                return File(bytes, string.IsNullOrEmpty(type) ? "application/octet-stream" : type);
            }
            catch (FormatException)
            {
                return NotFound();
            }
        }

        /// <summary>
        /// تغيير العميل كلمة مروره. نفس الكلمة تفتح البوابة وتفتح جلسة الإنترنت،
        /// فالحذف والكتابة في radcheck مع تحقّق كلمة المرور الحالية أولاً. لو لم
        /// تُقبل التغيير في RADIUS تُلغى المعاملة كلها: لا نسخة في البوابة وأخرى
        /// عند الراوتر، وهي الحالة التي تُفقد أصحاب المتاجر صوابهم.
        /// </summary>
        [HttpPost("change-password")]
        public async Task<IActionResult> ChangePassword([FromBody] ChangeClientPasswordDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue)
                return Forbid();

            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات غير صالحة"));

            var current = dto.CurrentPassword ?? "";
            var fresh = dto.NewPassword ?? "";
            var confirm = dto.ConfirmPassword ?? "";

            if (fresh == current)
                return BadRequest(ApiResponse<string>.Fail("كلمة المرور الجديدة مطابقة للحالية"));

            if (fresh != confirm)
                return BadRequest(ApiResponse<string>.Fail("تأكيد كلمة المرور لا يطابق الجديدة"));

            var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == clientId.Value);
            if (client == null)
                return NotFound(ApiResponse<string>.Fail("الحساب غير موجود"));

            var problem = PasswordProblem(fresh, client.Username);
            if (problem != null)
                return BadRequest(ApiResponse<string>.Fail(problem));

            if (!_password.Verify(current, client.Password))
            {
                await _audit.LogSecurity("ClientPasswordChange", "Denied",
                    $"كلمة مرور حالية خاطئة من بوابة العميل: {client.Username}", "Client", client.Id);
                return BadRequest(ApiResponse<string>.Fail("كلمة المرور الحالية غير صحيحة"));
            }

            using var transaction = await _context.Database.BeginTransactionAsync();
            var radiusSynced = false;
            try
            {
                client.Password = _password.Hash(fresh);
                await _context.SaveChangesAsync();

                if (!await _radius.ChangePassword(client.Username, fresh))
                {
                    await transaction.RollbackAsync();
                    // اللف لا يُعيد الكيان في الذاكرة: بلا Reload سيكتب أي SaveChanges
                    // لاحق في هذا الطلب الهاش الجديد إلى القاعدة رغم الإلغاء.
                    await _context.Entry(client).ReloadAsync();

                    await _audit.LogSecurity("ClientPasswordChange", "Failed",
                        $"تعذّرت مزامنة RADIUS لكلمة مرور العميل: {client.Username}", "Client", client.Id);
                    return BadRequest(ApiResponse<string>.Fail(
                        "تعذّر تحديث كلمة مرور الإنترنت لديك — لم تَتغيّر كلمة المرور، راجع الإدارة"));
                }

                radiusSynced = true;
                await transaction.CommitAsync();
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                await _context.Entry(client).ReloadAsync();

                // رادّيوس يكتب خارج معاملة القاعدة (اتصال آخر)، فإن وقع الخطأ بعد
                // التوفيق وقبل الالتزام بقيت البوابة على القديمة والأنترنت على الجديدة
                // — وهي الحالة التي يُغلق بها العميل باب بيته على نفسه.
                if (radiusSynced)
                {
                    var restored = await _radius.ChangePassword(client.Username, current);
                    await _audit.LogSecurity("ClientPasswordChange", "Failed", restored
                        ? $"فشل حفظ كلمة المرور وتمت إعادتها في RADIUS أيضاً: {client.Username}"
                        : $"فشل حفظ كلمة المرور وتعذّرت إعادتها في RADIUS: {client.Username} — راجع الإدارة فوراً",
                        "Client", client.Id);
                }
                throw;
            }

            await _audit.LogSecurity("ClientPasswordChange", "Success",
                $"تغيير كلمة مرور من بوابة العميل: {client.Username}", "Client", client.Id);

            // الرسالة في خانة message لا data: الواجهة تقرأ message في النجاح
            // والفشل معاً، و Ok(data) وحدها تملؤها بـ "Success" الإنكليزية.
            return Ok(ApiResponse<string>.Ok("",
                "تم تغيير كلمة المرور — وهي كلمة دخول البوابة والإنترنت معاً"));
        }

        // ===== روابط التفعيل (بند 14 من مخطط Sam) =====

        /// <summary>
        /// قواعد كلمة المرور في مصدرٍ واحد: من فتح ببوابة العميل ومن فتح برابط التفعيل
        /// يحكّان على السواء، وقاعدةٌ في أحدهما دون الأخرى تعني كلمةً تفتح باباً وتُغلق آخر.
        /// يعيد وصف المشكلة بالعربية، أو null حين كانت الكلمة مقبولة.
        /// </summary>
        private static string PasswordProblem(string fresh, string username)
        {
            if (string.IsNullOrEmpty(fresh)) return "كلمة المرور مطلوبة";
            if (fresh.Length < 8 || fresh.Length > 64) return "كلمة المرور بين 8 و64 حرفاً";
            if (!PasswordShape.IsMatch(fresh)) return "كلمة المرور: حروف إنكليزية وأرقام و ._@#- فقط";
            if (!fresh.Any(char.IsLetter) || !fresh.Any(char.IsDigit)) return "كلمة المرور يجب أن تحتوي حرفاً ورقماً";
            if (string.Equals(fresh, username, StringComparison.OrdinalIgnoreCase))
                return "كلمة المرور لا يمكن أن تكون اسم المستخدم";
            return null;
        }

        private static string LinkMessage(string status) => status switch
        {
            "used" => "استُخدم هذا الرابط من قبل — اطلب رابطاً جديداً من الإدارة",
            "expired" => "انتهت صلاحية الرابط — اطلب رابطاً جديداً من الإدارة",
            "revoked" => "سُحب هذا الرابط — راجع الإدارة",
            "active" => "الرابط صالح",
            _ => "الرابط غير صالح — راجع الإدارة",
        };

        /// <summary>
        /// سؤال الرابط قبل أن يُفتح له نموذج: هل ما زال حيّاً ولمن؟ لا دخول هنا —
        /// الرابط نفسه هو الدليل، ومن يملكه هو الزبون الذي أُرسل إليه.
        /// الجسمُ لا الاستعلامُ: التوكنُ سِرٌّ مرةً واحدة، ومسارُ الطلبِ الحاملُ له
        /// يُحفَظ في سجلّ كادي ونسخُها الوسيطة.
        /// </summary>
        [HttpPost("activation/check")]
        [AllowAnonymous]
        public async Task<IActionResult> CheckActivationLink([FromBody] ActivationCheckDto dto)
        {
            var token = dto?.Token;
            var link = await _auth.FindLinkAsync(token);
            var status = AuthSecurityService.StatusOf(link);

            if (status != "active")
            {
                return Ok(ApiResponse<object>.Ok(new
                {
                    valid = false,
                    status,
                    fullName = (string)null,
                    username = (string)null,
                    expiresAt = link?.ExpiresAt
                }, LinkMessage(status)));
            }

            var client = await _context.Clients.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == link.AccountId);
            if (client == null)
            {
                return Ok(ApiResponse<object>.Ok(new
                {
                    valid = false,
                    status = "unknown",
                    fullName = (string)null,
                    username = (string)null,
                    expiresAt = (DateTime?)link.ExpiresAt
                }, "الحساب الذي أُرسل إليه هذا الرابط لم يعد موجوداً"));
            }

            // الرابط يُقرأ قبل أن يُستهلك، والإيقاف يقع بينهما: لو مرّ هنا لملأ الزبون
            // نموذجاً مكتوبٌ عليه الرفض، فلا يُقال «صالح» لما لن يُقبل.
            if (!string.Equals(client.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                return Ok(ApiResponse<object>.Ok(new
                {
                    valid = false,
                    status = "unknown",
                    fullName = (string)null,
                    username = (string)null,
                    expiresAt = (DateTime?)link.ExpiresAt
                }, "الحساب غير نشط — راجع الإدارة"));
            }

            // الاسم يظهر للتحقق لا للاستطلاع: من بيده الرابط هو المخوَّل بمعرفة صاحبه،
            // وإلا أرسل الإدارة رابطاً لا يعرف الزبون لأيّ حساب هو.
            return Ok(ApiResponse<object>.Ok(new
            {
                valid = true,
                status,
                fullName = client.FullName,
                username = client.Username,
                expiresAt = (DateTime?)link.ExpiresAt
            }, "الرابط صالح — ضع كلمة مرورك"));
        }

        /// <summary>
        /// استهلاك الرابط: كلمةٌ جديدة للبوابة والإنترنت معاً، والرابط يمضي عند النجاح
        /// لا قبله — تعذّر RADIUS يترك الرابط حياً فيُعاد الطلب بدل أن يُحرق.
        /// </summary>
        [HttpPost("activation")]
        [AllowAnonymous]
        public async Task<IActionResult> ActivateAccount([FromBody] ActivateAccountDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Token))
                return BadRequest(ApiResponse<string>.Fail("الرابط غير صالح"));

            var fresh = dto.Password ?? string.Empty;
            if (fresh != (dto.ConfirmPassword ?? string.Empty))
                return BadRequest(ApiResponse<string>.Fail("تأكيد كلمة المرور لا يطابق الجديدة"));

            var link = await _auth.FindLinkAsync(dto.Token);
            var status = AuthSecurityService.StatusOf(link);
            if (status != "active")
                return BadRequest(ApiResponse<string>.Fail(LinkMessage(status)));

            var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == link.AccountId);
            if (client == null)
                return BadRequest(ApiResponse<string>.Fail("الحساب الذي أُرسل إليه هذا الرابط لم يعد موجوداً"));

            if (!string.Equals(client.Status, "Active", StringComparison.OrdinalIgnoreCase))
                return BadRequest(ApiResponse<string>.Fail("الحساب غير نشط — راجع الإدارة"));

            var problem = PasswordProblem(fresh, client.Username);
            if (problem != null)
                return BadRequest(ApiResponse<string>.Fail(problem));

            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

            using var transaction = await _context.Database.BeginTransactionAsync();
            var radiusSynced = false;
            try
            {
                client.Password = _password.Hash(fresh);
                await _auth.MarkUsedAsync(link, ip);

                // التفعيل مقصودٌ لحسابٍ لم يدخل بعد وقد لا يكون نُصِّب في RADIUS أصلاً،
                // فمسار الكلمة هو مسار إعادة التعيين نفسه: تبديلٌ إن وُجد الصفّ، تنصيبٌ إن لم يوجد.
                if (!await _auth.SyncClientPasswordAsync(client, fresh))
                {
                    await transaction.RollbackAsync();
                    await _context.Entry(client).ReloadAsync();
                    await _context.Entry(link).ReloadAsync();

                    await _audit.LogSecurity("ActivationLinkUse", "Failed",
                        $"تفعيلٌ تعذّرت مزامنته في RADIUS عبر الرابط #{link.Id}: {client.Username}",
                        "Client", client.Id, asUsername: client.Username);
                    return BadRequest(ApiResponse<string>.Fail(
                        "تعذّر تحديث كلمة مرور الإنترنت — لم يُفعّل الحساب، أعد المحاولة أو راجع الإدارة"));
                }

                radiusSynced = true;
                await transaction.CommitAsync();
            }
            catch (Exception)
            {
                await transaction.RollbackAsync();
                await _context.Entry(client).ReloadAsync();
                await _context.Entry(link).ReloadAsync();

                // لا كلمة قديمة نعيد RADIUS إليها: كلمة البوابة القديمة هاشٌ لا نصّ،
                // فلم يعد ممكناً رفعها. التعارض يبقى ممكناً في أضيق حالة — سقوطٌ بين
                // التوفيق والالتزام — والسجل يخبر الإدارة أن على هذا الحساب باباً مغلقاً.
                if (radiusSynced)
                    await _audit.LogSecurity("ActivationLinkUse", "Failed",
                        $"فشل حفظ التفعيل بعد توفيق RADIUS: {client.Username} — " +
                        "كلمة الإنترنت جديدة وكلمة البوابة القديمة، راجع الإدارة فوراً",
                        "Client", client.Id, asUsername: client.Username);
                throw;
            }

            await _audit.LogSecurity("ActivationLinkUse", "Success",
                $"تفعيل حساب عبر الرابط #{link.Id}: {client.Username} — كلمة البوابة والإنترنت معاً",
                "Client", client.Id, asUsername: client.Username);

            return Ok(ApiResponse<object>.Ok(new
            {
                username = client.Username
            }, "تم التفعيل — كلمة مرورك الآن تفتح البوابة والإنترنت معاً"));
        }
    }
}
