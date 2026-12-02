using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// حلقة مفاتيح Data Protection: هي ما يشفّر أسرار الأجهزة داخل قاعدة البيانات،
    /// فمن يدفع بها يدفع بكل شيء. إعدادان هنا:
    ///
    ///   DataProtection:KeyPath                      مجلد دائم على volume (وإلا ضاعت المفاتيح بإعادة بناء الحاوية)
    ///   DataProtection:Certificate:Path + Password  اختيارية: تشفير ملفات المفاتيح نفسها على القرص بـ X509
    ///
    /// بدون الشهادة تبقى ملفات المفاتيح نصاً صريحاً داخل الـ volume (سلوك ASP.NET الافتراضي
    /// على Linux)، فتكفي نسخة من القرص أو لقطة منه لسرقة كل أسرار قاعدة البيانات.
    /// مفعّلة فقط إن ضبطها المشغّل — ولا رجوع عند فشل التحميل: بصمة شهادة خاطئة تعني
    /// مفاتيحاً لا تُفتح لاحقاً، وهذا أسوأ من إقلاع فاشل يراه صاحبه فوراً.
    /// </summary>
    public static class DataProtectionSetup
    {
        /// <summary>
        /// الإقلاعُ قبلَ أن يكونَ سجلٌّ: تُجمَعُ الأخبارُ في قائمةِ Startup وتُنطَقُ
        /// في `Configure` عبر `ILoggerFactory`، فلا يضيعُ تحذيرُ حلقةِ المفاتيحِ في
        /// stdout الذي لا يقرأهُ أحدٌ حين تُضافُ لاحقاً وجهةُ سجلٍّ حقيقيةٌ.
        /// </summary>
        public static IDataProtectionBuilder AddPersistentKeyRing(
            this IServiceCollection services, IConfiguration configuration, ICollection<string> startupWarnings = null)
        {
            var builder = services.AddDataProtection().SetApplicationName("ShamSTC");

            var keyPath = configuration["DataProtection:KeyPath"];
            if (!string.IsNullOrWhiteSpace(keyPath))
            {
                try
                {
                    Directory.CreateDirectory(keyPath);
                }
                catch (Exception ex)
                {
                    Warn(startupWarnings,
                        $"⚠️ تعذّر إنشاء مجلد حلقة المفاتيح {keyPath}: {ex.Message}");
                }
                builder.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
                Warn(startupWarnings, $"✅ حلقة مفاتيح Data Protection على القرص: {keyPath}");
            }
            else
            {
                Warn(startupWarnings, "⚠️ DataProtection:KeyPath غير مضبوط — المفاتيح في ذاكرة العملية فقط، " +
                    "وكل سرّ مشفّر في قاعدة البيانات يصبح بلا فائدة بعد كل إعادة إقلاع.");
            }

            var certPath = configuration["DataProtection:Certificate:Path"];
            if (!string.IsNullOrWhiteSpace(certPath))
            {
                var password = configuration["DataProtection:Certificate:Password"];
                X509Certificate2 certificate;
                try
                {
                    certificate = string.IsNullOrEmpty(password)
                        ? new X509Certificate2(certPath)
                        : new X509Certificate2(certPath, password);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"DataProtection:Certificate:Path غير قابل للقراءة ({certPath}). " +
                        "يجب أن يكون ملف PKCS#12 (.pfx) فيه الشهادة والمفتاح الخاص معاً. " +
                        "لا يمكن المتابعة بشهادة نصف مضبوطة لأن المفاتيح ستُشفّر بمفتاح لا تملكه.", ex);
                }

                // لا يُصرف الـ certificate: ASP.NET يحتفظ بالمصفوفة نفسها لفك التشفير لاحقاً
                if (!certificate.HasPrivateKey)
                    throw new InvalidOperationException(
                        $"شهادة Data Protection ({certificate.Thumbprint}) بلا مفتاح خاص — " +
                        "المفاتيح ستُشفّر ولن تُفكّ أبداً. صدّر الـ .pfx مع المفتاح الخاص.");

                if (certificate.NotAfter <= DateTime.Now)
                    throw new InvalidOperationException(
                        $"شهادة Data Protection منتهية الصلاحية منذ {certificate.NotAfter:yyyy-MM-dd}. " +
                        "جدّدها قبل الإقلاع وإلا ستفشل فك التشفير بعد الانتهاء.");

                builder.ProtectKeysWithCertificate(certificate);
                Warn(startupWarnings,
                    $"✅ ملفات حلقة المفاتيح محمية بشهادة X509 (بصمة {certificate.Thumbprint}، تنتهي {certificate.NotAfter:yyyy-MM-dd}).");
            }

            return builder;
        }

        private static void Warn(ICollection<string> startupWarnings, string message)
        {
            if (startupWarnings != null)
                startupWarnings.Add(message);
            else
                Console.WriteLine(message);
        }
    }
}
