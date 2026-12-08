using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ISPSystem.Models;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// كاتبُ الشبكةِ الواحد: كلُّ مسارٍ يقولُ في اللوحةِ «اشتراكٌ حيٌّ» يمرّ من هنا،
    /// فلا تتعدّد نسخُ الأسطرِ الأربعةِ وتختلف. كانَ التفعيلُ يكتبُها والتحصيلُ والسدادُ
    /// يمدّدانِ التاريخَ في القاعدةِ ولا يلمسانِ البطاقةَ إطلاقاً — فيدفعُ المشتركُ
    /// ويبقى بابُهُ موصداً واللوحةُ تقولُ «تمّ».
    /// الفشلُ هنا ليسَ صمتاً في السجلِّ فقط: كلُّ سطرٍ لم يصلْ يرجعُ جملةً عربيةً
    /// تُقرأُ في الشاشةِ، فالنتيجةُ مالٌ صحيحٌ وشبكةٌ ناقصةٌ لا نجاحٌ كامل.
    /// </summary>
    public class SubscriptionProvisioningService
    {
        private readonly RadiusService _radius;
        private readonly MikroTikService _mikroTik;
        private readonly ILogger<SubscriptionProvisioningService> _logger;

        public SubscriptionProvisioningService(
            RadiusService radius,
            MikroTikService mikroTik,
            ILogger<SubscriptionProvisioningService> logger)
        {
            _radius = radius;
            _mikroTik = mikroTik;
            _logger = logger;
        }

        /// <summary>
        /// تطبيقُ اشتراكٍ حيٍّ على الشبكةِ: التاريخُ، ورفعُ الرفضِ، والحدُّ، والحصةُ،
        /// ثمَ فصلُ الجلسةِ القائمةِ حتى لا يبقى حيٌّ على حدِّ أمسِ.
        /// </summary>
        /// <returns>جملةٌ لكلِ سطرٍ لم يصلْ؛ قائمةٌ فارغةٌ تعني أنَّ الشبكةَ طابقتِ اللوحةَ.</returns>
        public async Task<List<string>> ApplyActiveAsync(Client client, Plan plan, DateTime endDate, string label = null)
        {
            var warnings = new List<string>();
            if (client == null || string.IsNullOrWhiteSpace(client.Username))
            {
                warnings.Add("لا اسمَ مستخدمٍ لهذا المشترك — لم يُمسَّ RADIUS إطلاقاً");
                return warnings;
            }

            var username = client.Username;
            var who = string.IsNullOrWhiteSpace(label) ? username : $"{username} ({label})";

            if (!await _radius.UpdateExpiration(username, endDate))
                Add(warnings, $"تاريخُ الانتهاءِ {endDate:yyyy-MM-dd} لم يصلْ إلى RADIUS لـ{who} — بقِيَ سطرُ البطاقةِ على تاريخِها القديمِ.");

            if (!await _radius.EnableUser(username))
                Add(warnings, $"لم يُمحَ Auth-Type Reject لـ{who} — البطاقةُ ترفضُ الدخولَ رغمَ الاشتراكِ الحيِّ.");

            // الباقةُ قد لا تكون محمّلةً ولا موجودةً (حُذِفَت بعدَ الاشتراك): الحدُّ
            // حينئذٍ يبقى مجهولاً، فالأمانةُ عدمُ ادّعاءِ تطبيقِهِ لا كتابتَهُ عشوائياً.
            if (plan == null)
                Add(warnings, $"لا باقةَ موصولةً بالاشتراكِ لـ{who} — لم تُكتَبْ سرعةٌ ولا حصةٌ في RADIUS.");
            else
            {
                if (string.IsNullOrWhiteSpace(plan.Speed))
                    Add(warnings, $"لا سرعةَ مكتوبةً في باقةِ {who} «{plan.Name}» — بقِيَ الحدُّ كما هو على الشبكةِ.");
                else if (!await _radius.UpdateSpeed(username, plan.Speed))
                    Add(warnings, $"الحدُّ {plan.Speed} لم يصلْ إلى RADIUS لـ{who} — بقِيَ على السقفِ القديمِ.");

                // الحصةُ تُكتَبُ معَ الحدِّ: باقةٌ محدودةٌ بلا سطرٍ في radreply تعني أنَّ
                // السقفَ في اللوحةِ وحدَها، ومن يسألُ RADIUSَ يدخلُ بلا سقفٍ حتى دورةِ الرقيب.
                if (!await _radius.UpdateQuota(username, QuotaGuardService.QuotaBytes(plan.QuotaGB)))
                    Add(warnings, $"حصةُ باقةِ {who} ({plan.QuotaGB?.ToString() ?? "غير محدودة"} GB) لم تصلْ إلى RADIUS — لا سقفاً لبياناتِهِ على الشبكةِ.");
            }

            await KickAsync(client, username, who, warnings);
            return warnings;
        }

        /// <summary>
        /// وجهُ الحُكمِ الآخرِ على الشبكةِ: دورةٌ رجعتْ إلى ما قبلَ وقتِها تُكتَبُ بتاريخِها
        /// ويُغلَقُ بابُها وتُقطَعُ جلستُها. كاتبُ الشبكةِ الواحدُ يقولُ الفصلَ كما يقولُ
        /// الوصلَ، فلا يتجمّعَ منطقُ القطعِ في شاشةٍ ثانيةٍ تخالفُ هذا.
        /// </summary>
        /// <returns>جملةٌ لكلِ سطرٍ لم يصلْ؛ فارغةٌ تعني أنَّ الشبكةَ طابقتِ اللوحةَ.</returns>
        public async Task<List<string>> ApplyExpiredAsync(Client client, DateTime endDate, string label = null)
        {
            var warnings = new List<string>();
            if (client == null || string.IsNullOrWhiteSpace(client.Username))
            {
                warnings.Add("لا اسمَ مستخدمٍ لهذا المشترك — لم يُمسَّ RADIUS إطلاقاً");
                return warnings;
            }

            var username = client.Username;
            var who = string.IsNullOrWhiteSpace(label) ? username : $"{username} ({label})";

            if (!await _radius.UpdateExpiration(username, endDate))
                Add(warnings, $"تاريخُ الانتهاءِ {endDate:yyyy-MM-dd} لم يصلْ إلى RADIUS لـ{who} — بقِيَ سطرُ البطاقةِ على تاريخِها القديمِ.");

            if (!await _radius.DisableUser(username))
                Add(warnings, $"لم يُكتَبْ رفضُ الدخولِ لـ{who} — البطاقةُ تفتحُ رغمَ رجوعِ الدورةِ.");

            await KickAsync(client, username, who, warnings, cutting: true);
            return warnings;
        }

        /// <summary>
        /// سطرُ التاريخِ وحدَهُ: اشتراكٌ لم يتغيّرْ منهُ غيرُ ساعةِ القطعِ لا تحتاجُ
        /// إعادةَ بناءٍ للبطاقةِ — فلا رفعَ للرفضِ ولا حدَّ ولا حصةَ، ولا فصلَ للجلسةِ،
        /// لأنَّ تحريكَ آلافِ البطاقاتِ دفعةً واحدةً كانَ قطعَ اتصالٍ على الناسِ بلا سببٍ.
        /// </summary>
        /// <returns>باطلٌ حينَ لم يصلِ السطرُ إلى الشبكةِ؛ صاحبُ الطلبِ يسمّي مَن فشلَ.</returns>
        public async Task<bool> ApplyExpirationAsync(string username, DateTime endDate)
        {
            if (string.IsNullOrWhiteSpace(username))
                return false;

            if (await _radius.UpdateExpiration(username, endDate))
                return true;

            _logger.LogWarning("تزويدُ الاشتراكِ: تاريخُ الانتهاءِ {EndDate:yyyy-MM-dd HH:mm} لم يصلْ إلى RADIUS لـ{Username} — بقِيَ سطرُ البطاقةِ على ساعتِها القديمةِ.",
                endDate, username);
            return false;
        }

        /// <summary>
        /// الجلسةُ الحيّةُ لا تسري عليها الأسطرُ الجديدةُ: كتبتَ الحدَّ في radreply
        /// ودخلَ صاحبُها من نفسِ الجلسةِ فالسقفُ لم يتغيّرْ عنديهِ حتى يُفصلَ.
        /// </summary>
        private async Task KickAsync(Client client, string username, string who, List<string> warnings, bool cutting = false)
        {
            try
            {
                var session = PppSessionState.None;
                if (client.MikroTikServerId.HasValue && client.MikroTikServerId.Value > 0)
                {
                    session = await _mikroTik.KickActiveUserByDeviceIdAndCheck(username, client.MikroTikServerId.Value);
                }
                if (session != PppSessionState.Dropped &&
                    await _mikroTik.KickActiveUserAcrossDevices(username))
                {
                    session = PppSessionState.Dropped;
                }
                if (session == PppSessionState.Survived)
                    Add(warnings, cutting
                        ? $"رُجِعَتِ الدورةُ لـ{who} وجلستُهُ على الراوترِ قائمةٌ — بقِيَ متصلاً حتى تُفصلَ من شاشةِ الجلساتِ."
                        : $"الأسطرُ كُتِبَتْ لـ{who} والجلسةُ على الراوترِ قائمةٌ — بقِيَ على الحدِّ القديمِ حتى تُفصلَ من شاشةِ الجلساتِ.");
            }
            catch (Exception ex)
            {
                Add(warnings, $"لم تُقرَأْ جلساتُ الراوترِ لـ{who} — لا دليلَ على أنَّ الجلسةَ القديمةَ أُعيدتْ عليهِ.");
                _logger.LogWarning(ex, "تزويد {User}: فشلَت قراءةُ جلساتِ الراوترِ", username);
            }
        }

        private void Add(List<string> warnings, string message)
        {
            warnings.Add(message);
            _logger.LogWarning("تزويدُ الاشتراكِ: {Message}", message);
        }
    }
}
