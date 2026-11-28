using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// هوية الشركة كما يطبعها النظام على مستنداته. القيم الفارغة ترجع إلى افتراضيات
    /// الكتالوج، لأن فاتورةً بلا اسم شركة مستندٌ معطوب لا مستندٌ «بلا اسم».
    /// </summary>
    public sealed class CompanyBrand
    {
        public string Name { get; init; }
        public string NameLatin { get; init; }
        public string Phone { get; init; }
        public string Email { get; init; }
        public string Address { get; init; }
        public string Currency { get; init; }
        public string PaymentInstructions { get; init; }

        public bool HasPhone => !string.IsNullOrWhiteSpace(Phone);
        public bool HasEmail => !string.IsNullOrWhiteSpace(Email);
        public bool HasAddress => !string.IsNullOrWhiteSpace(Address);
        public bool HasPaymentInstructions => !string.IsNullOrWhiteSpace(PaymentInstructions);

        public static CompanyBrand From(IReadOnlyDictionary<string, string> stored)
        {
            string Pick(string key, bool blankMeansDefault = true)
            {
                var raw = stored != null && stored.TryGetValue(key, out var v) ? v : null;
                if (string.IsNullOrWhiteSpace(raw))
                    return blankMeansDefault ? SettingsCatalog.DefaultFor(key) : "";
                return raw.Trim();
            }

            return new CompanyBrand
            {
                Name = Pick("company_name"),
                NameLatin = Pick("company_name_latin"),
                Phone = Pick("company_phone"),
                Email = Pick("company_email"),
                Address = Pick("company_address", blankMeansDefault: false),
                Currency = Pick("currency_symbol"),
                PaymentInstructions = Pick("payment_instructions", blankMeansDefault: false),
            };
        }
    }

    /// <summary>
    /// قراءة إعدادات النظام المُخزَّنة في القاعدة. وحيدٌ (singleton) لأنه يُستدعى من
    /// سياقات بلا طلب HTTP أيضاً، ويقرأ من قاعدةٍ تحتاج نطاقاً خاصاً بها — لذلك يحمل
    /// مصنع النطاقات لا الـ DbContext نفسه.
    ///
    /// التخزين المؤقت دقيقتان: اللوحة والجرس يقرآن في كل طلب، والجدول اثنا عشر سطراً.
    /// الحفظ يُبطل النسخة فوراً، فتأخّر نسخةٍ ثانية من التطبيق عن رؤيتها يبقى دقيقتين
    /// لا أكثر — وهو ثمنٌ مقبول مقابل قراءة اسم الشركة في كل فاتورة.
    /// </summary>
    public class SystemSettingService
    {
        private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);
        private const string CacheKey = "system-settings:snapshot";

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SystemSettingService> _logger;

        public SystemSettingService(IServiceScopeFactory scopeFactory, IMemoryCache cache,
            ILogger<SystemSettingService> logger)
        {
            _scopeFactory = scopeFactory;
            _cache = cache;
            _logger = logger;
        }

        public void Invalidate() => _cache.Remove(CacheKey);

        public Task<Dictionary<string, string>> SnapshotAsync()
        {
            if (_cache.TryGetValue(CacheKey, out Dictionary<string, string> cached) && cached != null)
                return Task.FromResult(cached);
            return LoadAsync();
        }

        private async Task<Dictionary<string, string>> LoadAsync()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                // الأسطر المجهولة تبقى في الجدول لأغراض التتبّع، لكن القراءة تُرجع
                // مفاتيح الكتالوج فقط: مفتاحٌ محذوف من الكتالوج لا يجب أن يغيّر سلوكاً.
                var rows = await db.SystemSettings.AsNoTracking()
                    .Where(s => s.Key != null)
                    .Select(s => new { s.Key, s.Value })
                    .ToListAsync();

                foreach (var row in rows)
                {
                    if (SettingsCatalog.Find(row.Key) == null) continue;
                    map[row.Key] = row.Value;
                }
            }
            catch (Exception ex)
            {
                // الإعدادات ليست سببًا لإسقاط طلب: الافتراضيات تخدم إلى أن تُفتح القاعدة.
                _logger.LogWarning(ex, "تعذّرت قراءة إعدادات النظام؛ سيُستخدم الافتراضي.");
            }

            var result = SettingsCatalog.All.ToDictionary(
                d => d.Key,
                d => map.TryGetValue(d.Key, out var v) ? v : d.Default,
                StringComparer.OrdinalIgnoreCase);

            _cache.Set(CacheKey, result, Ttl);
            return result;
        }

        public async Task<string> GetStringAsync(string key, string fallback = null)
        {
            var map = await SnapshotAsync();
            var raw = map.TryGetValue(key, out var v) ? v : null;
            if (string.IsNullOrWhiteSpace(raw))
                raw = SettingsCatalog.DefaultFor(key);
            return string.IsNullOrWhiteSpace(raw) ? (fallback ?? "") : raw;
        }

        public async Task<bool> GetBoolAsync(string key, bool fallback = true)
        {
            var map = await SnapshotAsync();
            var raw = map.TryGetValue(key, out var v) ? v : SettingsCatalog.DefaultFor(key);
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            raw = raw.Trim().ToLowerInvariant();
            if (raw is "true" or "1" or "on" or "yes") return true;
            if (raw is "false" or "0" or "off" or "no") return false;
            return fallback;
        }

        public async Task<int> GetIntAsync(string key, int fallback)
        {
            var map = await SnapshotAsync();
            var raw = map.TryGetValue(key, out var v) ? v : SettingsCatalog.DefaultFor(key);
            return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                ? n
                : fallback;
        }

        public async Task<CompanyBrand> GetBrandAsync() => CompanyBrand.From(await SnapshotAsync());

        /// <summary>نافذة التحذير من انتهاء الاشتراك — يقرأها عدّاد اللوحة والجرس معاً.</summary>
        public async Task<int> ExpiryWarningDaysAsync()
        {
            var days = await GetIntAsync("expiry_days", 3);
            return days < 0 ? 3 : days;
        }

        // طرفُ النافذة من منتصف اليوم لا من الساعة: اللوحةُ والقائمةُ والجرسُ ورسائلُ
        // العامل الخلفي تَعُدُّ المدةَ نفسها. لو عدَّ أحدهما من الآن قال «٦» على الجرسِ
        // وهي تقول «٤» على اللوحة — رقمان لمعنىً واحدٍ في شاشةٍ واحدة.
        public static DateTime ExpiryWindowEnd(DateTime now, int days) => now.Date.AddDays(days);

        public async Task<int> LowStockThresholdAsync()
        {
            var n = await GetIntAsync("low_stock_threshold", 5);
            return n < 0 ? 5 : n;
        }
    }
}
