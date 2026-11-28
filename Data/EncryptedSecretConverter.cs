using ISPSystem.Services;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ISPSystem.Data
{
    /// <summary>
    /// يخزّن النص مشفّراً ويقرأه مفكّكاً، بشكل شفاف لكل استعلامات EF.
    /// ملاحظة: لا يمكن البحث بمساواة على عمود مشفّر — ولا يوجد أي استعلام
    /// بهذا الشكل على Password/RadiusSecret.
    /// </summary>
    public class EncryptedSecretConverter : ValueConverter<string, string>
    {
        public EncryptedSecretConverter(SecretProtector protector)
            : base(value => protector.Protect(value), stored => protector.Unprotect(stored))
        {
        }
    }
}
