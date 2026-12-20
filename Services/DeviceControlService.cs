using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Renci.SshNet;

namespace ISPSystem.Services
{
    /// <summary>
    /// التحكم الفعلي بالأجهزة: فصل جلسات عبر CoA حقيقية (UDP:3799)،
    /// تغيير سرعة بفصل فوري لإعادة الربط بالبروفايل الجديد، وتنفيذ أوامر SSH.
    /// لا شيء هنا يمسّ بيانات المستخدمين — الفصل عبر CoA مؤقت للجلسة الحية فقط.
    /// </summary>
    public class DeviceControlService
    {
        private readonly AppDbContext _context;
        private readonly RadiusCoaService _coa;
        private readonly RadiusService _radius;
        private readonly MikroTikService _mikroTik;
        private readonly ILogger<DeviceControlService> _logger;

        public DeviceControlService(AppDbContext context, RadiusCoaService coa,
            RadiusService radius, MikroTikService mikroTik, ILogger<DeviceControlService> logger)
        {
            _context = context;
            _coa = coa;
            _radius = radius;
            _mikroTik = mikroTik;
            _logger = logger;
        }

        /// <summary>
        /// فصل جلسة PPPoE حية عبر CoA إلى NAS العميل (أو كل الـ NAS).
        /// يُغلق أيضاً سجل radacct المفتوح — دون تعطيل المستخدم في RADIUS.
        /// </summary>
        public async Task<object> DisconnectUserAsync(string username, int? mikrotikDeviceId = null)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new Exception("اسم المستخدم مطلوب");

            var targets = await ResolveCoaTargetsAsync(mikrotikDeviceId, username);
            if (targets.Count == 0)
                throw new Exception("لا يوجد NAS مسجل بعنوانٍ ولا جلسةٌ مفتوحةٌ لهذا الحساب — سجّل الراوترات في جرد الشبكة أو حدّد الجهاز");

            var results = await _coa.SendDisconnectToManyAsync(
                targets.Select(t => (t.Host, t.NasIdentifier, t.Secret)), username);

            bool radacctClosed = await _radius.DisconnectUser(username, disableUser: false);

            var details = results.Select(r => new
            {
                host = r.Host,
                acknowledged = r.Acknowledged,
                responded = r.Responded,
                errorCause = r.ErrorCause
            }).ToList();

            _logger.LogInformation("فصل {User}: {Ack}/{Count} NAS أكد، radacct={Radacct}",
                username, results.Count(r => r.Acknowledged), results.Count, radacctClosed);

            return new
            {
                message = CoaSentence(username, results, radacctClosed),
                username,
                nasCount = results.Count,
                acknowledgedCount = results.Count(r => r.Acknowledged),
                radacctClosed,
                details
            };
        }

        /// <summary>
        /// تغيير سرعة مشترك: تحديث البروفايل عبر API ثم CoA فصل فوري
        /// حتى يعود الاشتراك بالسرعة الجديدة دون انتظار.
        /// </summary>
        public async Task<object> ChangeSpeedAsync(string username, string profile,
            int? mikrotikDeviceId, bool applyNow = true)
        {
            if (string.IsNullOrWhiteSpace(username))
                throw new Exception("اسم المستخدم مطلوب");
            if (string.IsNullOrWhiteSpace(profile))
                throw new Exception("اسم البروفايل مطلوب");

            // الربطُ في بطاقةِ العميلِ ليسَ من يحدّدُ الراوترَ، بل جلسةُ radacct المفتوحةُ:
            // 372 من 410 مشترِكًا بلا ربطٍ وأزواجُهم على السلكِ، وكان الطلبُ بغيرِ رقمٍ
            // يُلغى عند «جهازٍ رقم صفرَ لا وجودَ لهُ» لا عندَ عجزِ الشبكةِ.
            var targetDeviceId = mikrotikDeviceId ?? await ResolveSessionDeviceIdAsync(username);

            bool profileUpdated;
            PppSessionState pppSession;
            if (targetDeviceId.HasValue)
            {
                (profileUpdated, pppSession) =
                    await _mikroTik.UpdateUserSpeedByDeviceId(username, profile, targetDeviceId);
            }
            else
            {
                // لا راوترَ معلومًا: لا كتابةَ على جهازٍ لا نعرفُهُ ولا صمتٌ يُقرأُ نجاحاً —
                // السقفُ يُبلَّغُ في radreply والفصلُ يُبعَثُ إلى NAS الجلسةِ، وهي كلُّ ما
                // يملِكُهُ راوترٌ يسألُ RADIUSَ؛ فإن كانَ محليّاً يقولُ الحدُّ القديمُ نفسُهُ.
                profileUpdated = false;
                pppSession = PppSessionState.None;
                _logger.LogWarning(
                    "تغييرُ سرعةِ {User}: لا ربطَ ولا جلسةٌ تُطابقُ بطاقةً في الجردِ — لم يُمسَّ سِرٌّ محليٌّ.",
                    username);
            }

            // السقفُ يُقرَأُ من مكانينِ والراوترُ هو من يحكمُ أيُّهما يسري: سِرٌّ محليٌّ
            // إن كانَ، وradreply إن كانَ يسألُ RADIUS. مع «use-radius=yes» لا سِرَّ هناك
            // أصلاً، فالكتابةُ على /ppp secret كانت تعودُ «لم يُكتَبْ» وتُبقِي المشتركَ
            // على حدِّه القديمِ أخضرَ في الشاشةِ.
            bool rateWritten = await _radius.UpdateSpeed(username, profile);
            if (!rateWritten)
                _logger.LogWarning(
                    "تغييرُ سرعةِ {User}: لم يُبلَغْ {Profile} في radreply — إن كانَ الراوترُ يسألُ RADIUSَ فالسقفُ القديمُ باقٍ.",
                    username, profile);

            var results = new List<CoaResult>();
            if (applyNow)
            {
                var targets = await ResolveCoaTargetsAsync(targetDeviceId, username);
                if (targets.Count > 0)
                    results = await _coa.SendDisconnectToManyAsync(
                        targets.Select(t => (t.Host, t.NasIdentifier, t.Secret)), username);
            }

            // لا سِرَّ هُنا يُصنَّفُ بعدَ كتابتِهِ، فالحالةُ تُؤخَذُ من سامعيِ الفصلِ:
            // «لا جلسةَ» من راوترٍ لا يُسألُ عنهُ تعني جهلَنا لا خلوَّ الشبكةِ،
            // وهي التي كانت تقولُ للمشغّلِ «ولا أحدَ متصلٍ» ومشترِكُهُ على الحدِّ القديمِ.
            if (!profileUpdated && pppSession == PppSessionState.None && applyNow)
                pppSession = results.Count == 0
                    ? PppSessionState.Unknown
                    : results.Any(r => r.Acknowledged)
                        ? PppSessionState.Dropped
                        : PppSessionState.Survived;

            // الغلقُ بلا سامعٍ كانَ يعني سرعةً جديدةً في اللوحةِ وجلسةً قديمةً في radacct:
            // تُحصى حيّةً وتُقفِلُ الحسابَ الفريدَ وتُبطِئُ صاحبَها على السقفِ القديمِ.
            bool radacctClosed = await _radius.DisconnectUser(username, disableUser: false);
            if (!radacctClosed)
                _logger.LogWarning("تغييرُ سرعةِ {User}: أُعلِنَ البروفايلُ وبقِيَ سطرُ radacct مفتوحاً — الجلسةُ على حدِّها القديمِ.", username);

            // كُتِبَ السقفُ في السِرِّ، والفاعلُ هو قطعُ الاتصالِ: CoA أو فصلٌ من الشاشةِ.
            // بقاؤهُ حياً بلا سامعٍ يعني أنَّ المشتركَ على القديمِ وأنَّ اللوحةَ تقولُ جديدةً.
            if (pppSession == PppSessionState.Survived && !results.Any(r => r.Acknowledged))
                _logger.LogWarning(
                    "تغييرُ سرعةِ {User}: البروفايلُ كُتبَ والجلسةُ لم تُقطَعْ — بقِيَ على السقفِ القديمِ حتى يُعادَ الاتصالُ.",
                    username);

            return new
            {
                message = SpeedSentence(username, profile, profileUpdated, rateWritten, pppSession,
                    results, applyNow, radacctClosed, targetDeviceId != null),
                username,
                profile,
                profileUpdated,
                rateWritten,
                pppSessionState = pppSession.ToString(),
                radacctClosed,
                disconnectedNow = results.Count > 0,
                acknowledgedCount = results.Count(r => r.Acknowledged),
                details = results.Select(r => new { host = r.Host, acknowledged = r.Acknowledged, errorCause = r.ErrorCause })
            };
        }

        /// <summary>
        /// «تمَّ الفصلُ» قولٌ يُقاسُ بالسامعِ لا بالمُرسِلِ: حزمةٌ خرجتْ ولا ردَّ لا تُنزلُ
        /// اتصالاً، وسطرُ radacct المفتوحُ يُحصى الجلسةَ حيّةً بعدَ أخضرِ الشاشةِ.
        /// </summary>
        internal static string CoaSentence(string username, IReadOnlyCollection<CoaResult> results, bool radacctClosed)
        {
            var acked = results.Count(r => r.Acknowledged);
            var heard = results.Count == 0
                ? $"لم تُرسَلْ حزمةُ فصلٍ لـ{username}: لا NAS مُوجَّهاً"
                : acked == results.Count
                    ? $"أكدَ الفصلَ كلُّ راوترٍ موجَّهٍ ({acked})"
                    : acked > 0
                        ? $"أكدَ الفصلَ {acked} من {results.Count} راوتراتٍ موجَّهةٍ — والباقي صامتٌ فاتصالُهُ قائمٌ"
                        : $"خرجَ طلبُ الفصلِ إلى {results.Count} ولا سامعَ — لا تَعُدَّ {username} خارجاً قبلَ أن ترىَ اتصالَهُ";
            return heard + (radacctClosed ? "" : " — وبقِيَ سطرُ radacct مفتوحاً، تُحصى الجلسةُ حيّةً");
        }

        /// <summary>
        /// الحدُّ يُكتَبُ في مكانينِ يحكمُ الراوتَرُ أيُّهما يسري: سِرٌّ محليٌّ إن وُجِدَ،
        /// وradreply إن كانَ يسألُ RADIUS. أحدهما لا يُعلِنُ نجاحَ الآخرَ، والفاعلُ
        /// بعدَ الكتابةِ قطعُ الاتصالِ؛ الجملةُ تسمّي المكانَ والحالةَ وعددَ السامعينَ.
        /// </summary>
        internal static string SpeedSentence(string username, string profile, bool profileUpdated,
            bool rateWritten, PppSessionState session, IReadOnlyCollection<CoaResult> results,
            bool applyNow, bool radacctClosed, bool routerReached = true)
        {
            if (!profileUpdated && !rateWritten)
                return $"لم يُكتَبْ حدُّ {username} ({profile}) لا في سِرِّ الراوترِ ولا في radreply — "
                    + "بقِيَ على سقفِهِ، والفصلُ قبلَ الكتابةِ لا يُغيّرُ شيئاً";

            var where = (profileUpdated, rateWritten) switch
            {
                (true, true) => "في سِرِّ الراوترِ وفي radreply معاً",
                (true, false) => "في سِرِّ الراوترِ وحدَهُ، ورُفِضَتِ القيمةُ في radreply فمن يسألُ RADIUSَ يبقى على القديمِ",
                // «لا سِرَّ محليًّا» قولٌ على راوترٍ دُخِلَ إليهِ وحدَهُ؛ بغيرِ راوترٍ لم يُسألْ
                // أحدٌ، فلا يجوزُ القطعُ بأنَّ الاسمَ لا سِرَّ لهُ على أيِّ جهازٍ في الشبكةِ.
                _ when !routerReached => "في radreply وحدَهُ، فلم يُعرَفْ راوترُ هذا الحسابِ ليُكتَبَ سِرٌّ محليٌّ — "
                    + "إن كانَ لا يسألُ RADIUSَ فالحدُّ على حالِهِ حتى تُربطَ البطاقةُ بالسيرفرِ",
                _ => "في radreply وحدَهُ إذ لا سِرَّ محليًّا لهذا الاسمِ على الراوترِ",
            };

            var clause = session switch
            {
                PppSessionState.Survived => "والجلسةُ الحيّةُ باقيةٌ على السقفِ القديمِ",
                PppSessionState.Unknown => "ولم تُقرَأْ قائمةُ الجلساتِ من الراوترِ",
                PppSessionState.Dropped => "وفُصلتِ الجلسةُ الحيّةُ",
                _ => "ولا جلسةَ حيّةً له على الراوترِ",
            };
            var heard = applyNow
                ? CoaSentence(username, results, radacctClosed)
                : "ولا طلبَ فصلٍ الآنَ، فيُطبَّقُ الحدُّ عند أولِ اتصالٍ";
            return $"كُتِبَ حدُّ {username} ({profile}) {where} {clause} — {heard}";
        }

        /// <summary>
        /// تنفيذ أمر SSH على جهاز — للعمليات التي لا يغطيها RouterOS API.
        /// الأسرار تأتي مفكوكة من قاعدة البيانات عبر EncryptedSecretConverter.
        /// </summary>
        public async Task<object> RunSshAsync(int mikrotikDeviceId, string command)
        {
            if (string.IsNullOrWhiteSpace(command))
                throw new Exception("الأمر مطلوب");

            var device = await _context.MikroTikDevices.FindAsync(mikrotikDeviceId);
            if (device == null)
                throw new Exception($"جهاز MikroTik رقم {mikrotikDeviceId} غير موجود");

            var host = !string.IsNullOrWhiteSpace(device.VpnIp) ? device.VpnIp : device.IpAddress;
            if (string.IsNullOrWhiteSpace(host))
                throw new Exception($"الجهاز {device.Name} لا يحتوي عنوان وصول");

            // السرّ المخزّن يفشل فكّ تشفيره بصمتٍ إلى فراغ عند ضياع حلقة المفاتيح،
            // والمضيّ به يعني محاولة دخول بكلمة مرور فارغة على راوتر حيّ.
            if (string.IsNullOrWhiteSpace(device.Password))
                throw new Exception($"كلمة مرور {device.Name} غير متاحة — أعد إدخالها من صفحة السيرفرات "
                    + "(إن ضاعت حلقة مفاتيح Data Protection فكل الأسرار المخزّنة تحتاج إعادة إدخال)");

            var user = string.IsNullOrWhiteSpace(device.Username) ? "admin" : device.Username;
            var info = new Renci.SshNet.ConnectionInfo(host.Trim(), 22, user,
                new PasswordAuthenticationMethod(user, device.Password))
            {
                Timeout = TimeSpan.FromSeconds(10)
            };

            using var client = new SshClient(info);
            client.Connect();

            if (!client.IsConnected)
                throw new Exception($"فشل اتصال SSH بـ {device.Name}({host})");

            var cmd = client.CreateCommand(command);
            cmd.CommandTimeout = TimeSpan.FromSeconds(30);
            var output = cmd.Execute();

            var result = new
            {
                device = device.Name,
                host,
                command,
                exitStatus = cmd.ExitStatus,
                output,
                error = cmd.Error
            };

            _logger.LogInformation("SSH على {Device}: {Command} (exit={Exit})", device.Name, command, cmd.ExitStatus);
            return result;
        }

        /// <summary>
        /// أهداف CoA: راوترات NAS المسجلة والمرتبطة بجهاز MikroTik.
        /// mikrotikDeviceId يقلّص الأهداف لجهاز واحد؛ بدونها = كل الأجهزة الفعالة.
        /// fallbackٌ بلا بثّ: كان السجلُّ الفارغُ يرسلُ النبضةَ إلى كل جهازٍ فعّال،
        /// أي اسمُ مشتركٍ وأسراؤهُ يسافرانِ إلى تجهيزاتٍ لا تخصُّه، والنتيجةُ
        /// «نجح من أحدهم» تخفي الجهلَ لا تعرفُ المصدر. الآن الهدفَ من جلسةِ
        /// المستخدمِ نفسِها في radacct، أو من الجهازِ المحدَّدِ صراحةً — ولا شيءَ إن جهلنا.
        /// السرّ يسافر مع الهدف: الراوتر يوقّع ردّه بالسرّ المكتوب في صفحته،
        /// فالسرّ العام وحده يفصل كل جهاز إلا صاحب ذلك السرّ.
        /// </summary>
        private async Task<List<(string Host, string NasIdentifier, string Secret)>> ResolveCoaTargetsAsync(
            int? mikrotikDeviceId, string username = null)
        {
            var targets = new List<(string, string, string)>();

            var routers = await _context.NasRouters
                .Include(n => n.MikroTikDevice)
                .Where(n => n.MikroTikDeviceId != null && n.MikroTikDevice != null && n.MikroTikDevice.IsEnabled)
                .ToListAsync();

            if (mikrotikDeviceId != null)
                routers = routers.Where(n => n.MikroTikDeviceId == mikrotikDeviceId).ToList();

            foreach (var r in routers)
            {
                var host = r.ManagementIp ?? r.VpnIp ?? r.MikroTikDevice.VpnIp ?? r.MikroTikDevice.IpAddress;
                if (!string.IsNullOrWhiteSpace(host))
                    targets.Add((host.Trim(), r.NasIdentifier, r.MikroTikDevice.RadiusSecret));
            }

            if (targets.Count == 0)
            {
                var devices = await _context.MikroTikDevices
                    .Where(d => d.IsEnabled)
                    .ToListAsync();

                if (mikrotikDeviceId != null)
                    devices = devices.Where(d => d.Id == mikrotikDeviceId).ToList();
                else
                {
                    var sessionIps = await SessionNasIpsAsync(username);
                    if (sessionIps.Count == 0)
                    {
                        _logger.LogWarning(
                            "CoA لـ {User}: لا راوتر NAS في الجردِ ولا جلسةٌ مفتوحةٌ في radacct — لم تُبعثْ نبضةٌ لكل الأجهزة",
                            username ?? "(بلا اسم)");
                        return targets;
                    }
                    devices = devices.Where(d => OnIp(sessionIps, d.VpnIp) || OnIp(sessionIps, d.IpAddress)).ToList();
                }

                foreach (var d in devices)
                {
                    var host = d.VpnIp ?? d.IpAddress;
                    if (!string.IsNullOrWhiteSpace(host))
                        targets.Add((host.Trim(), null, d.RadiusSecret));
                }
            }

            return targets.Distinct().ToList();
        }

        private static bool OnIp(List<string> ips, string candidate)
            => !string.IsNullOrWhiteSpace(candidate)
               && ips.Any(i => string.Equals(i.Trim(), candidate.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>عنوانُ NASِ الجلسةِ المفتوحةِ لهذا المستخدم — radacct هو مصدرُ الحقيقةِ الوحيدة.</summary>
        private async Task<List<string>> SessionNasIpsAsync(string username)
        {
            var ips = new List<string>();
            if (string.IsNullOrWhiteSpace(username)) return ips;
            try
            {
                var (sessions, wasRead) = await _radius.GetOnlineUsersWithReadFlagAsync();
                if (wasRead && sessions.TryGetValue(username, out var s) && !string.IsNullOrWhiteSpace(s.NasIp))
                    ips.Add(s.NasIp);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CoA: لم تُقرأ جلسة {User} من radacct", username);
            }
            return ips;
        }

        /// <summary>
        /// بطاقةُ الجهازِ الذي تجري عليهِ جلسةُ الحسابِ الآنَ، مُستدلّاً بعنوانِ NAS في
        /// radacct. لا جلسةٍ ولا عنوانٍ مطابقٍ = لا رقمَ، ولا أوَّلَ راوترٍ مفعَّلٍ يُدفَعُ
        /// إليهِ الحدُّ: كتابةٌ على برجٍ لا يعرفُ هذا الاسمَ تُقرَأُ نجاحاً في السجلِّ.
        /// </summary>
        private async Task<int?> ResolveSessionDeviceIdAsync(string username)
        {
            var sessionIps = await SessionNasIpsAsync(username);
            if (sessionIps.Count == 0)
                return null;

            var devices = await _context.MikroTikDevices
                .AsNoTracking()
                .Where(d => d.IsEnabled)
                .ToListAsync();
            var match = devices.FirstOrDefault(d =>
                OnIp(sessionIps, d.VpnIp) || OnIp(sessionIps, d.IpAddress));
            if (match == null)
                _logger.LogWarning(
                    "تغييرُ سرعةِ {User}: جلسةٌ على {Nas} لا تُطابقُ بطاقةً في الجردِ — لا كتابةَ على مجهولٍ.",
                    username, string.Join("، ", sessionIps));
            return match?.Id;
        }
    }
}
