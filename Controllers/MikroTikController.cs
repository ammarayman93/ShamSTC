using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.Services;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/mikrotik")]
    [Authorize(Policy = "Staff")]
    public class MikroTikController : ControllerBase
    {
        private readonly MikroTikService _mikroTik;
        private readonly BranchScopeService _branches;
        private readonly ILogger<MikroTikController> _logger;

        public MikroTikController(MikroTikService mikroTik, BranchScopeService branches,
            ILogger<MikroTikController> logger)
        {
            _mikroTik = mikroTik;
            _branches = branches;
            _logger = logger;
        }

        /// <summary>
        /// اسمُ المستخدم مفتاحُ بطاقةِ مشتركٍ في مركزٍ ما: موظفُ دعمٍ في مركزٍ كان يستطيع
        /// — باسمٍ يكتبه في المسار — أن يُعطّل حسابَ جارِه أو يفصل جلستَه أو يرفع سرعتَه
        /// بلا أن يلمسَ بطاقةً واحدة ولا أن يراها. الحارسُ يسبقُ الاتصالَ بالجهاز، فرفضُ
        /// الطلب لا يفتح مقبساً ولا يرسل أمراً. أما الحظرُ بعنوانٍ والبروفايلات وقوائمُ
        /// الجلساتِ من الجهازِ فسعةٌ مشتركةٌ لا هويةُ مشترك، فتبقى على مستوى الشركة؛
        /// الهويَّةُ محروسةٌ حيث تُقرأ من القاعدة: /radius/sessions و /traffic/top.
        /// </summary>
        private async Task<int?> ResolveSubscriberDeviceAsync(
            string username, int? requestedDeviceId, string what)
        {
            var scope = await _branches.CurrentAsync();
            if (scope == null || scope.Unrestricted) return requestedDeviceId;

            var client = await _branches.ClientNetworkByUsernameAsync(username);
            if (!client.HasValue)
                throw new BranchScopeException($"{what} غير منسوب إلى عميل معروف");

            await _branches.EnsureClientVisible(scope, client.Value.Id, what);
            return BranchScopeService.AuthorizeSubscriberRouter(
                client.Value.MikroTikServerId, requestedDeviceId, what);
        }

        /// <summary>
        /// جلب المستخدمين النشطين.
        /// deviceId اختياري: إن لم يُمرَّر يُستخدم الجهاز الافتراضي.
        /// all=true يجلب من كل الأجهزة المسجّلة.
        /// </summary>
        [HttpGet("active")]
        public async Task<IActionResult> GetActiveUsers([FromQuery] int? deviceId = null, [FromQuery] bool all = false)
        {
            var validation = NetworkInputValidation.DeviceId(deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));
            if (all && deviceId.HasValue)
                return BadRequest(ApiResponse<string>.Fail("اختر كل الأجهزة أو جهازاً محدداً، وليس الاثنين معاً"));

            try
            {
                if (all)
                {
                    var results = await _mikroTik.GetActiveUsersAllDevices();
                    var payload = results.Select(r => new
                    {
                        deviceId = r.Device?.Id,
                        deviceName = r.Device?.Name ?? "default",
                        region = r.Device?.Region,
                        count = r.Users.Count,
                        error = string.IsNullOrWhiteSpace(r.Error)
                            ? null
                            : "تعذّر جلب الجلسات من هذا الراوتر — راجع سجل الخادم",
                        list = r.Users
                    }).ToList();
                    var total = results.Sum(r => r.Users.Count);
                    return Ok(ApiResponse<object>.Ok(new { servers = payload, totalCount = total }));
                }

                if (deviceId.HasValue && deviceId.Value > 0)
                {
                    var users = await _mikroTik.GetActiveUsersByDeviceId(deviceId.Value);
                    var result = users ?? new List<ActiveUser>();
                    return Ok(ApiResponse<object>.Ok(new { list = result, count = result.Count, deviceId }));
                }

                {
                    var users = await _mikroTik.GetActiveUsers();
                    var result = users ?? new List<ActiveUser>();
                    return Ok(ApiResponse<object>.Ok(new { list = result, count = result.Count }));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Get MikroTik active users failed");
                return BadRequest(ApiResponse<string>.Fail("تعذّر جلب اتصالات MikroTik — تحقق من إعدادات الأجهزة"));
            }
        }

        [HttpGet("users")]
        public async Task<IActionResult> GetAllUsers([FromQuery] int? deviceId = null)
        {
            var validation = NetworkInputValidation.DeviceId(deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var users = deviceId.HasValue && deviceId.Value > 0
                    ? await _mikroTik.GetAllPppUsersByDeviceId(deviceId.Value)
                    : await _mikroTik.GetAllPppUsers();
                return Ok(ApiResponse<object>.Ok(users));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Get MikroTik PPP users failed");
                return BadRequest(ApiResponse<string>.Fail("تعذّر جلب مستخدمي MikroTik — تحقق من إعدادات الجهاز"));
            }
        }

        [HttpPost("disable/{username}")]
        // سطرُ المشتركِ بيدِ الدعمِ مع الإدارةِ سبعةَ أبوابٍ، وتعريفُ الجهازِ والباقةِ
        // للإدارةِ وحدَها: رمزُ المشتركِ يسمّي ما كانَ نصًّا يسمّي الأيدِيَ نفسَها.
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> DisableUser(string username, [FromQuery] int? deviceId = null)
        {
            var validation = ValidateSubscriberRequest(username, deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username.Trim(), deviceId, "تعطيل حساب");
                bool applied;
                PppSessionState session;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                {
                    (applied, session) = await _mikroTik.DisablePppUserByDeviceId(username.Trim(), targetDeviceId.Value);
                }
                else
                {
                    (applied, session) = await _mikroTik.DisablePppUser(username.Trim());
                }

                if (applied)
                {
                    if (session == PppSessionState.Survived)
                        _logger.LogWarning("تعطيل {User}: السِرُّ معطَّلٌ والجلسةُ قائمةٌ على الراوتر", username);
                    return Ok(ApiResponse<string>.Ok(DisableMessage(username, session)));
                }

                return BadRequest(ApiResponse<string>.Fail($"فشل تعطيل حساب المستخدم {username}"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "تعطيل حساب MikroTik");
            }
        }

        [HttpPost("enable/{username}")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> EnableUser(string username, [FromQuery] int? deviceId = null)
        {
            var validation = ValidateSubscriberRequest(username, deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username.Trim(), deviceId, "تفعيل حساب");
                bool result;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                    result = await _mikroTik.EnablePppUserByDeviceId(username.Trim(), targetDeviceId.Value);
                else
                    result = await _mikroTik.EnablePppUser(username.Trim());

                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم تفعيل حساب المستخدم {username} بنجاح"));

                return BadRequest(ApiResponse<string>.Fail($"فشل تفعيل حساب المستخدم {username}"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "تفعيل حساب MikroTik");
            }
        }

        [HttpDelete("user/{username}")]
        [HasPermission("mikrotik.subscriber.delete")]
        public async Task<IActionResult> DeleteUser(string username, [FromQuery] int? deviceId = null)
        {
            var validation = ValidateSubscriberRequest(username, deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username.Trim(), deviceId, "حذف حساب");
                bool result;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                    result = await _mikroTik.RemovePppUserByDeviceId(username.Trim(), targetDeviceId.Value);
                else
                    result = await _mikroTik.RemovePppUser(username.Trim());

                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم حذف المستخدم {username} من السيرفر بنجاح"));

                return BadRequest(ApiResponse<string>.Fail($"فشل حذف المستخدم {username}"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "حذف حساب MikroTik");
            }
        }

        [HttpPost("user")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> AddUser([FromBody] AddUserRequest request)
        {
            if (request == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات طلب إضافة مستخدم غير صالحة"));

            var validation = NetworkInputValidation.Identifier(request.Username, "اسم المستخدم", 253)
                ?? NetworkInputValidation.Secret(request.Password, "كلمة مرور PPP")
                ?? NetworkInputValidation.Identifier(request.Profile, "البروفايل")
                ?? NetworkInputValidation.Text(request.Comment, "ملاحظة الحساب")
                ?? NetworkInputValidation.DeviceId(request.DeviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            var username = request.Username.Trim();
            var profile = request.Profile.Trim();
            var comment = (request.Comment ?? string.Empty).Trim();

            try
            {
                // اسمٌ لا بطاقةَ عميلٍ له ليس قرارَ مركز: يُنشئُه المالك وحده، وإلا صار
                // كلُّ موظّفٍ يسمّي ما شاء على حساباتِ الجار.
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username, request.DeviceId, "إنشاء حساب");

                bool result;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                    result = await _mikroTik.AddPppUserByDeviceId(
                        username, request.Password, profile, comment, targetDeviceId.Value);
                else
                    result = await _mikroTik.AddPppUser(username, request.Password, profile, comment);

                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم إنشاء حساب المستخدم {username} بنجاح"));

                return BadRequest(ApiResponse<string>.Fail("فشل إنشاء حساب المستخدم، قد يكون الاسم مكررًا بالسيرفر"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "إنشاء حساب MikroTik");
            }
        }

        [HttpPut("user/{username}/speed")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> UpdateUserSpeed(string username, [FromBody] UpdateSpeedRequest request, [FromQuery] int? deviceId = null)
        {
            if (request == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات تحديث السرعة غير صالحة"));

            var validation = ValidateSubscriberRequest(username, deviceId)
                ?? NetworkInputValidation.DeviceId(request.DeviceId)
                ?? NetworkInputValidation.Identifier(request.Profile, "البروفايل");
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));
            if (deviceId.HasValue && request.DeviceId.HasValue && deviceId.Value != request.DeviceId.Value)
                return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز في الطلب يختلف عن معرّف الجهاز في الاستعلام"));

            var id = deviceId ?? request.DeviceId;
            var profile = request.Profile.Trim();
            try
            {
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username.Trim(), id, "رفع سرعة");

                bool applied;
                PppSessionState session;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                {
                    (applied, session) = await _mikroTik.UpdateUserSpeedByDeviceId(username.Trim(), profile, targetDeviceId.Value);
                }
                else
                {
                    (applied, session) = await _mikroTik.UpdateUserSpeed(username.Trim(), profile);
                }

                if (applied)
                {
                    if (session == PppSessionState.Survived)
                        _logger.LogWarning("سرعة {User}: البروفايل كُتب والجلسةُ قائمةٌ بالحدِّ القديم", username);
                    return Ok(ApiResponse<string>.Ok(SpeedMessage(username, profile, session)));
                }

                return BadRequest(ApiResponse<string>.Fail($"فشل تحديث سرعة الحساب {username}"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "تحديث سرعة MikroTik");
            }
        }

        [HttpPost("block/{address}")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> BlockAddress(string address, [FromQuery] string comment = "Blocked by ISP System", [FromQuery] int? deviceId = null)
        {
            var validation = NetworkInputValidation.AddressListAddress(address)
                ?? NetworkInputValidation.Text(comment, "ملاحظة الحظر")
                ?? NetworkInputValidation.DeviceId(deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                ISPSystem.Models.MikroTikDevice device = null;
                if (deviceId.HasValue && deviceId.Value > 0)
                    device = await _mikroTik.GetDeviceAsync(deviceId.Value);

                var result = await _mikroTik.BlockUserByAddress(address.Trim(), comment.Trim(), device);
                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم إدراج العنوان {address} في قائمة الحظر بنجاح"));

                return BadRequest(ApiResponse<string>.Fail($"فشل حظر العنوان {address}"));
            }
            catch (Exception ex)
            {
                return RouterFailure(ex, "حظر عنوان على MikroTik");
            }
        }

        [HttpDelete("block/{address}")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> UnblockAddress(string address, [FromQuery] int? deviceId = null)
        {
            var validation = NetworkInputValidation.AddressListAddress(address)
                ?? NetworkInputValidation.DeviceId(deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                ISPSystem.Models.MikroTikDevice device = null;
                if (deviceId.HasValue && deviceId.Value > 0)
                    device = await _mikroTik.GetDeviceAsync(deviceId.Value);

                var result = await _mikroTik.UnblockUserByAddress(address.Trim(), device);
                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم إلغاء حظر العنوان {address} وسماح المرور له"));

                return BadRequest(ApiResponse<string>.Fail($"فشل إلغاء حظر العنوان {address}"));
            }
            catch (Exception ex)
            {
                return RouterFailure(ex, "إلغاء حظر عنوان على MikroTik");
            }
        }

        [HttpPost("profile")]
        [HasPermission("mikrotik.ppp.profile.create")]
        public async Task<IActionResult> AddProfile([FromBody] AddProfileRequest request)
        {
            if (request == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات البروفايل غير مكتملة"));

            var validation = NetworkInputValidation.Identifier(request.Name, "اسم البروفايل", allowSpaces: true)
                ?? NetworkInputValidation.Identifier(request.ParentQueue, "الصف الأب", required: false, allowSpaces: true)
                ?? NetworkInputValidation.DeviceId(request.DeviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            string rateLimit;
            try
            {
                rateLimit = RadiusService.NormalizeRateOrThrow(request.RateLimit);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }

            var parentQueue = string.IsNullOrWhiteSpace(request.ParentQueue) ? "none" : request.ParentQueue.Trim();
            try
            {
                bool result;
                if (request.DeviceId.HasValue && request.DeviceId.Value > 0)
                    result = await _mikroTik.AddProfileByDeviceId(
                        request.Name.Trim(), rateLimit, request.DeviceId.Value, parentQueue);
                else
                    result = await _mikroTik.AddProfile(request.Name.Trim(), rateLimit, parentQueue);

                if (result)
                    return Ok(ApiResponse<string>.Ok($"تم إنشاء بروفايل السرعة {request.Name} بنجاح على ميكروتيك"));

                return BadRequest(ApiResponse<string>.Fail($"فشل إنشاء بروفايل السرعة {request.Name}"));
            }
            catch (Exception ex)
            {
                return RouterFailure(ex, "إنشاء بروفايل MikroTik");
            }
        }

        /// <summary>فصل جلسة نشطة (Kick)</summary>
        [HttpPost("kick/{username}")]
        [HasPermission("mikrotik.subscriber.manage")]
        public async Task<IActionResult> KickUser(string username, [FromQuery] int? deviceId = null)
        {
            var validation = ValidateSubscriberRequest(username, deviceId);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var targetDeviceId = await ResolveSubscriberDeviceAsync(username.Trim(), deviceId, "فصل جلسة");
                PppSessionState session;
                if (targetDeviceId.HasValue && targetDeviceId.Value > 0)
                    session = await _mikroTik.KickActiveUserByDeviceIdAndCheck(username.Trim(), targetDeviceId.Value);
                else
                    session = await _mikroTik.KickActiveUserAndCheck(username.Trim());

                if (session == PppSessionState.Dropped)
                    return Ok(ApiResponse<string>.Ok($"تم فصل الجلسة {username}"));
                if (session == PppSessionState.None)
                    return Ok(ApiResponse<string>.Ok($"{username} لا جلسةَ حيّةً له على الراوتر — هو خارجٌ أصلاً"));
                return BadRequest(ApiResponse<string>.Fail(
                    $"لم تُفصل جلسةُ {username} — السطرُ في ppp/active باقٍ أو لم يُقرَأْ؛ " +
                    "تحقق من اتصال الجهاز ثم أعد الفصلَ من شاشة الجلسات"));
            }
            catch (Exception ex) when (ex is not BranchScopeException)
            {
                return RouterFailure(ex, "فصل جلسة MikroTik");
            }
        }

        /// <summary>
        /// ما تقرأُهُ الشاشةُ بعدَ كتابةٍ في سِرِّ PPP. مايكروتيك لا يمسُّ جلسةً قائمةً
        /// بتعطيلِ السِرِّ ولا تغييرِ البروفايلِ، فـ«تمَّ» وحدها تُخبِرُ العاملَ أنَّ العميلَ
        /// خرجَ وهو داخلٌ، أو أنَّ الحدَّ تبدَّلَ وهو على القديمِ حتى يُعادَ الاتصالُ.
        /// </summary>
        internal static string DisableMessage(string username, PppSessionState session) => session switch
        {
            PppSessionState.Dropped =>
                $"عُطِّل حسابُ {username} وفُصلت جلستُهُ — خرجَ من الشبكةِ الآنَ",
            PppSessionState.Survived =>
                $"عُطِّل سِرُّ {username} لكنَّ جلستَهُ ما زالتْ قائمةً: الراوترُ لا يقطعُ اتصالاً " +
                "حياً بتعطيلِ السِرِّ — افصلْها من شاشةِ الجلساتِ وإلا بقيَ متصلاً بالحدِّ القديمِ",
            PppSessionState.Unknown =>
                $"عُطِّل سِرُّ {username} ولم تُقرَأْ قائمةُ الجلساتِ — لا تَعُدَّه خارجاً قبلَ أن تتحققَ " +
                "من اتصالِ الراوترِ",
            _ =>
                $"عُطِّل حسابُ {username} ولا جلسةَ حيّةً له على الراوترِ",
        };

        internal static string SpeedMessage(string username, string profile, PppSessionState session) => session switch
        {
            PppSessionState.Dropped =>
                $"حُدِّثت سرعةُ {username} إلى {profile} وفُصلت جلستُهُ — سيتصلُ بالحدِّ الجديدِ",
            PppSessionState.Survived =>
                $"كُتبَ حدُّ {username} ({profile}) لكنَّ جلستَهُ قائمةٌ: لا يتبدلُ السقفُ في جلسةٍ " +
                "حياةٍ — افصلْها من شاشةِ الجلساتِ وإلا بقيَ على السرعةِ القديمةِ",
            PppSessionState.Unknown =>
                $"كُتبَ حدُّ {username} ({profile}) ولم تُقرَأْ قائمةُ الجلساتِ — تحقق من الراوترِ",
            _ =>
                $"حُدِّثت سرعةُ {username} إلى {profile}، ولا جلسةَ حيّةً — يُطبَّقُ الحدُّ عند أولِ اتصالٍ",
        };

        private static string? ValidateSubscriberRequest(string username, int? deviceId)
            => NetworkInputValidation.Identifier(username, "اسم المستخدم", 253)
                ?? NetworkInputValidation.DeviceId(deviceId);

        private IActionResult RouterFailure(Exception ex, string action)
        {
            _logger.LogError(ex, "{Action} failed", action);
            return StatusCode(502, ApiResponse<string>.Fail(
                "تعذّر تنفيذ الأمر على راوتر MikroTik — تحقق من اتصال الجهاز وإعداداته"));
        }
    }

    public class AddUserRequest
    {
        public string Username { get; set; }
        public string Password { get; set; }
        public string Profile { get; set; }
        public string Comment { get; set; }
        /// <summary>معرّف جهاز MikroTik (من جدول MikroTikDevices)</summary>
        public int? DeviceId { get; set; }
    }

    public class UpdateSpeedRequest
    {
        public string Profile { get; set; }
        public int? DeviceId { get; set; }
    }

    public class AddProfileRequest
    {
        public string Name { get; set; }
        public string RateLimit { get; set; }
        public string ParentQueue { get; set; } = "none";
        public int? DeviceId { get; set; }
    }
}
