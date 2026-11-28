using System;
using System.Collections.Generic;
using ISPSystem.Models;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// سطرٌ في قائمة المكتشَفة. لا سرّ هنا ولا اسم مستخدم: الاكتشافُ سجلُ رؤيةٍ
    /// لا بطاقة وصول، ومن يقرأ القائمة يرى ما بثّه الجهازُ عن نفسه فقط.
    /// </summary>
    public class DiscoveredDeviceResponse
    {
        public int Id { get; set; }
        public string Address { get; set; }
        public int ApiPort { get; set; }
        public string MacAddress { get; set; }
        public string Identity { get; set; }
        public string Model { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }
        public string Status { get; set; }
        public int? DeviceId { get; set; }

        /// <summary>اسم البطاقة التي أُنشئت منه — «سُجّل ثم حُذف» حين يكون DeviceId فارغاً.</summary>
        public string DeviceName { get; set; }

        public string ViaDeviceName { get; set; }
        public string ViaInterface { get; set; }
        public DateTime FirstSeenAt { get; set; }
        public DateTime LastSeenAt { get; set; }
        public int SeenCount { get; set; }
        public string Notes { get; set; }

        /// <summary>لم يُسجَّل قطّ ولم يتجاهله أحد — المرشّح الذي تهتمّ به الشاشة أولاً.</summary>
        public bool IsPending { get; set; }

        /// <summary>ظهورٌ أولُ حديث: هو «الجديد» الذي يُقصد بالسؤال لا بعدّ المرّات.</summary>
        public bool IsFresh { get; set; }

        /// <summary>لا عنوانٌ ولا ماكةُ تعرفه الشاشة — بطاقاتٌ بلا عنوان تُسجَّل يدوياً.</summary>
        public bool IsAddressless { get; set; }

        public static DiscoveredDeviceResponse From(MikroTikDiscoveredDevice r, string deviceName, DateTime now)
            => new DiscoveredDeviceResponse
            {
                Id = r.Id,
                Address = r.Address,
                ApiPort = r.ApiPort,
                MacAddress = r.MacAddress,
                Identity = r.Identity,
                Model = r.Model,
                Version = r.Version,
                Source = r.Source,
                Status = r.Status,
                DeviceId = r.DeviceId,
                DeviceName = deviceName,
                ViaDeviceName = r.ViaDeviceName,
                ViaInterface = r.ViaInterface,
                FirstSeenAt = r.FirstSeenAt,
                LastSeenAt = r.LastSeenAt,
                SeenCount = r.SeenCount,
                Notes = r.Notes,
                IsPending = r.Status == "New",
                IsFresh = r.Status == "New" && (now - r.FirstSeenAt) <= FreshWindow,
                IsAddressless = string.IsNullOrWhiteSpace(r.Address)
            };

        /// <summary>نافذة «جديد»: دورة مسحٍ كاملةٌ مع هامشٍ لمن يعمل بعد منتصف الليل.</summary>
        public static readonly TimeSpan FreshWindow = TimeSpan.FromMinutes(15);
    }

    /// <summary>
    /// تسجيلُ جهازٍ مكتشَف بطاقيةٍ في MikroTikDevices. الحقولُ من السطر حيث أمكن،
    /// والاعتمادياتُ من الطلب فقط: لا يُستنتج سرٌّ ولا يُستعار من راوترٍ آخر.
    /// ProfileId اختياري — من يفتح بطاقةً لصندوقٍ جديد يريد ضبطه في الرحلة نفسها.
    /// </summary>
    public class RegisterDiscoveredDeviceRequest
    {
        public string Name { get; set; }
        public string Region { get; set; }
        public string IpAddress { get; set; }
        public string VpnIp { get; set; }
        public string ConnectionType { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public int? ApiPort { get; set; }
        public string RadiusSecret { get; set; }
        public string Location { get; set; }
        public string Notes { get; set; }
        public int? ProfileId { get; set; }
    }

    /// <summary>فحصُ عنوانٍ قبل أن يُفتح له بطاقة: الاعتمادياتُ في الطلب وتُرمى معه.</summary>
    public class ProbeAddressRequest
    {
        public string Address { get; set; }
        public int? Port { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
    }

    /// <summary>سطرٌ يكتبه المشغّل باليد: عنوانٌ وملاحظةٌ ميدانية — بلا أي سرّ.</summary>
    public class ManualDeviceRequest
    {
        public string Address { get; set; }
        public int? Port { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>سببُ التجاهل يُطلب لأن السطرَ يبقى في السجل، ولمن يقرأه بعد شهرٍ حقٌّ أن يعرف.</summary>
    public class IgnoreDeviceRequest
    {
        public string Notes { get; set; }
    }

    /// <summary>قالبُ ضبطٍ كما يحرّره الفنيّ. لا عنوان ولا كلمة مرور في القالب.</summary>
    public class UpsertProvisionProfileRequest
    {
        public int? Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Commands { get; set; }
        public bool? IsDefault { get; set; }
        public bool? IsActive { get; set; }
    }

    /// <summary>
    /// تطبيقُ قالب. الهدفُ إمّا بطاقةٌ مسجّلة (DeviceId) أو عنوانٌ لم يُسجَّل بعد
    /// (Address + اعتمادياتٍ من الطلب وحده) — أحدهما، ولا هدفٍ بلا صاحب.
    /// </summary>
    public class ApplyProvisionRequest
    {
        public int? DeviceId { get; set; }
        public string Address { get; set; }
        public int? Port { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public int ProfileId { get; set; }
    }

    /// <summary>خلاصةُ دفعةٍ على شاشةٍ تنتظر: كم نجح وكم فشل، لا عشرون سطراً خضراء.</summary>
    public class ApplyProvisionResponse
    {
        public int Total { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public List<CommandResultDto> Results { get; set; } = new();

        public static ApplyProvisionResponse From(List<ISPSystem.Services.CommandOutcome> outcomes)
        {
            var r = new ApplyProvisionResponse { Total = outcomes.Count };
            foreach (var o in outcomes)
            {
                if (o.Ok) r.Succeeded++; else r.Failed++;
                r.Results.Add(new CommandResultDto { Command = o.Command, Ok = o.Ok, Error = o.Error });
            }
            return r;
        }
    }

    public class CommandResultDto
    {
        public string Command { get; set; }
        public bool Ok { get; set; }

        /// <summary>رسالة الراوتر كما ردّها — عربيّتُها مشروطةٌ بما كُتب في الأمر، وهي دليل الفنيّ.</summary>
        public string Error { get; set; }
    }

    /// <summary>خلاصة دورة مسحٍ واحدة: كم راوتراً سُئِل، وكم جديداً ظهر، وأين تعذّر السؤال.</summary>
    public class DiscoverySweepResult
    {
        public int Routers { get; set; }
        public int RoutersAnswered { get; set; }
        public int Seen { get; set; }
        public int Fresh { get; set; }
        public string Trigger { get; set; }
        public List<string> Errors { get; set; } = new();
    }
}
