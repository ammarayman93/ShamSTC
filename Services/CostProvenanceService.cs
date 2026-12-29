using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// أيُّ بابٍ كتبَ ثمنَ البطاقةِ، وهل بقيَ في الوعاءِ رقمٌ لم يُفسَّرْ؟
    /// Directُ وال TookNewPoolُ يكتبانِ اليقينَ الذي جاءَ بهِ البابُ؛ Averagedُ يمزجُ
    /// رقمَ المستندِ معَ وعاءٍ قديمٍ، فالنتيجةُ تحملُ أضعفَ ما في الوعاءِ لا أقوى ما فيهِ —
    /// ومن مزجَ تكلفةً موثَّقةً بفاتورةٍ معَ رقمٍ لا مستندَ لهُ لم يملِكْ أنْ يسمّيَ المجموعَ «مؤكداً».
    /// </summary>
    public enum CostWriteBasis
    {
        /// <summary>لا كتابةَ: البابُ رُفِضَ أو لم تتغيَّرِ البطاقةُ، فلا شاهدَ يُزوَّرُ.</summary>
        Rejected,
        /// <summary>الرقمُ مكتوبٌ من البابِ وحدَهُ (يدٌ أو ملفٌّ أو ورقةُ جردٍ).</summary>
        Direct,
        /// <summary>الرقمُ مكتوبٌ من المستندِ والوعاءُ القديمُ فارغٌ أو غيرُ مسعَّرٍ.</summary>
        TookNewPool,
        /// <summary>متوسِّطٌ مرجَّحٌ: رقمُ المستندِ داخلَ وعاءٍ له تاريخُهُ.</summary>
        Averaged
    }

    /// <summary>
    /// اليقينُ ثلاثٌ لا ثنتانِ: «مؤكدٌ» له مستندٌ وساعةٌ وكاتبٌ؛ «تقديريٌّ» رقمٌ يُعمَلُ عليهِ
    /// ولا يُبنى عليهِ ربحٌ نهائيٌّ؛ «مجهولٌ» لا رقمَ أو رقمٌ لا يُدرى من أينَ جاءَ — وصفْرُ
    /// البطاقةِ القديمةِ مجهولٌ لا مجاناً، ومن قرأَهُ مجاناً أنقصَ قيمةَ الرفِّ وعلَّى الربحَ.
    /// لا وسمَ بالافتراضِ: صفوفٌ لم تعرفْ هذا العمودَ تبقى null وتُقرَأُ مجهولةً، ولا تُرقى
    /// إلى «مؤكدةٍ» لأنَّ الترقيةَ مرَّتْ من هنا.
    /// </summary>
    public static class CostConfidence
    {
        public const string Confirmed = "Confirmed";
        public const string Estimated = "Estimated";
        public const string Unknown = "Unknown";

        private static readonly string[] Ranked = { Confirmed, Estimated, Unknown };

        public static bool IsKnown(string value) =>
            value == Confirmed || value == Estimated || value == Unknown;

        /// <summary>ما يقرؤُهُ الميزانُ: لا فراغَ في اليقينِ، الفراغُ مجهولٌ.</summary>
        public static string Read(string stored) => IsKnown(stored) ? stored : Unknown;

        /// <summary>أضعفُ اليقينينِ يسودُ: رقمٌ واحدٌ غيرُ موثَّقٍ في الوعاءِ يجعلُ الوعاءَ
        /// كلَّهُ غيرَ موثَّقٍ، فالأقوى لا يُعدِي الأضعفَ في الاتجاهينِ.</summary>
        public static string Weakest(string a, string b)
        {
            var ia = Array.IndexOf(Ranked, Read(a));
            var ib = Array.IndexOf(Ranked, Read(b));
            return Ranked[Math.Max(ia, ib)];
        }

        /// <summary>اليقينُ الذي تخرجُ بهِ البطاقةُ بعدَ هذهِ الكتابةِ.</summary>
        public static string Settle(string priorConfidence, string incomingConfidence, CostWriteBasis basis)
        {
            var incoming = Read(incomingConfidence);
            if (basis == CostWriteBasis.Averaged) return Weakest(priorConfidence, incoming);
            if (basis == CostWriteBasis.Rejected) return Read(priorConfidence);
            return incoming;
        }
    }

    /// <summary>
    /// بابُ التكلفةِ الواحدُ: كلُّ من كتبَ ثمنَ مادةٍ يمرُّ من هنا، فيُحفَظُ معَ الرقمِ
    /// مستندُهُ ويقينُهُ وكاتبُهُ وساعتُهُ. المنعُ ليسَ في الشاشةِ بل هنا: بابٌ يُسمِّي
    /// رقمَهُ «مؤكداً» بلا مستندٍ يُرفَضُ، وبطاقةٌ ثمنُها صفرٌ لا تُوسَمُ إلا «مجهولةً» —
    /// فاليقينُ ادّعاءٌ يحتاجُ شاهداً، والمجهولُ يُعلَنُ لا يُمَّلُ رقماً.
    /// </summary>
    public class CostProvenanceService
    {
        /// <summary>أبوابُ التكلفةِ معدودةٌ بأسمائِها: بابٌ جديدٌ يكتبُ الثمنَ يُسمَّى هنا
        /// ويُطلَبُ في الاختبارِ، لا يُترَكُ مصدرٌ حرٌّ يقرَأُهُ التقريرُ كما اتفقَ.</summary>
        public static readonly string[] Sources = { "Purchase", "Manual", "CountSheet", "Import", "Reversal" };

        private readonly AppDbContext _db;
        private readonly AuditService _audit;
        // اسمُ الكاتبِ يُقرَأُ مرةً واحدة في الطلبِ: استيرادُ ملفٍ يوقّعُ ألفَي بطاقةٍ
        // بسطرِ شاهدٍ لكلِّ واحدةٍ، وسؤالُ Users عندَ كلِّ سطرٍ قرءاتٌ ألفٌ عن اسمٍ واحدٍ.
        private int? _cachedActorId;
        private string _cachedActorName;

        public CostProvenanceService(AppDbContext db, AuditService audit)
        {
            _db = db;
            _audit = audit;
        }

        /// <summary>
        /// يكتبُ يقينَ البطاقةِ ويسجِّلُ الشاهدَ. لا يلمسُ العددَ نفسَهُ: الرقمُ كُتِبَ قبلَ
        /// النداءِ على البطاقةِ (أو تُرِكَ كما هوَ في وسمٍ بلا تغييرٍ)، وهنا تُخبَرُ القاعدةُ
        /// لماذا يُعتَمَدُ هذا الرقمُ أو لا يُعتَمَدُ.
        /// «save=false» للمسارِ الذي يجمعُ حفنةً ثم يحفظُها مرّةً واحدةً (ملفُ الاستيرادِ) —
        /// التحققُ والوسمُ والشاهدُ كلُّها تقعُ كما تقعُ في المفردِ، ولا يُستثنى منها صفٌّ.
        /// </summary>
        public async Task<CostChangeEntry> RecordAsync(Product product, decimal? costBefore,
            string incomingConfidence, string source, string sourceReference,
            CostWriteBasis basis = CostWriteBasis.Direct, int? actorId = null,
            string actorName = null, string note = null,
            bool save = true, bool audit = true)
        {
            if (product == null) throw new ArgumentNullException(nameof(product));
            if (basis == CostWriteBasis.Rejected) return null;
            if (Array.IndexOf(Sources, source) < 0)
                throw new ArgumentException(
                    $"مصدرُ تكلفةٍ غيرُ مسمّىً في السجلِّ: «{source}» — الشاهدُ بلا مصدرٍ لا شاهدَ لهُ");

            var after = product.CostPrice;
            var prior = CostConfidence.Read(product.CostConfidence);
            var settled = CostConfidence.Settle(prior, incomingConfidence, basis);

            // صفرٌ لا يُسمَّى يقيناً: بطاقةٌ بلا ثمنٍ مجهولةُ التكلفةِ، ومن وسمَها «مؤكدةً»
            // قرأَ رفّاً كاملاً مجاناً وقالَ ربحاً لا يُسألُ عنهُ.
            if (after <= 0m) settled = CostConfidence.Unknown;

            // اليقينُ صفةُ الرقمِ لا صفةُ البطاقةِ: رقمٌ جديدٌ كُتِبَ بلا مستندٍ مسمّىً لا
            // يرثُ يقينَ ما كانَ قبلَهُ، وإلّا اكتسبتْ يدٌ تصحّحُ بطاقةً «تأكيدَ» فاتورةٍ
            // لم تقرأْها. والتقديرُ أمانةُ مَن كتبَ ولا يعرفُ، لا عقابٌ لهُ.
            var numberChanged = costBefore == null || costBefore.Value != after;
            if (numberChanged && string.IsNullOrWhiteSpace(sourceReference) &&
                settled == CostConfidence.Confirmed)
                settled = CostConfidence.Weakest(prior, CostConfidence.Estimated);

            // «مؤكدٌ» كلمةٌ عن مستندٍ لا عن رقمٍ: بلا اسمِ فاتورةٍ أو ورقةٍ أو ملفٍّ لا
            // تُكتَبُ، فالبابُ الذي يُبيحُ اليقينَ بلا شاهدٍ هوَ البابُ الذي لا يُبيحُ شيئاً.
            if (settled == CostConfidence.Confirmed && string.IsNullOrWhiteSpace(sourceReference))
                throw new ArgumentException(
                    "تكلفةٌ مؤكدةٌ بلا مستندٍ — اذكر رقمَ الفاتورةِ أو الورقةِ أو الملفِ، أو اوسمها تقديريةً");

            product.CostConfidence = settled;
            product.CostBasis = Truncate(sourceReference, 96);

            var entry = new CostChangeEntry
            {
                ProductId = product.Id,
                CostBefore = costBefore,
                CostAfter = after,
                Confidence = settled,
                Source = source,
                SourceReference = Truncate(sourceReference, 96),
                ActorId = actorId,
                ActorName = Truncate(actorName ?? await ActorNameAsync(actorId), 80),
                At = DateTime.Now,
                Note = note
            };
            if (entry.ActorName == null && actorId.HasValue) entry.ActorName = "مستخدمٌ بالنظامِ";

            _db.CostChangeEntries.Add(entry);
            if (save) await _db.SaveChangesAsync();
            if (audit)
                await _audit.Log("CostChanged", "Product", product.Id,
                    $"ثمنُ «{product.Name}» ({product.Code}) {(after <= 0m ? "بلا رقمٍ" : after.ToString("0.00###"))} " +
                    $"بيقينِ {Arabic(settled)} من {ArabicSource(source)}" +
                    (string.IsNullOrWhiteSpace(sourceReference) ? "" : $" — {sourceReference}"));
            return entry;
        }

        /// <summary>
        /// وسمٌ بلا تغييرِ رقمٍ: بطاقةٌ ثمنُها مكتوبٌ منذُ استيرادٍ لا يُعرَفُ مستندُهُ
        /// تُقرَّرُ اليومَ أمامَ مُدقِّقٍ — يُسمِّي المستندَ أو يصرَّحُ بالتقديرِ، والرقمُ
        /// يبقى كما هوَ والشاهدُ يُضافُ. لا تُرفَعُ مجهولةٌ إلى مؤكدةٍ إلّا بمصدرٍ مسمّىً،
        /// وهذاَ كلُّ ما في البابِ: رقمٌ لا يُلمَسُ، ويقينٌ لا يُوهَبُ.
        /// </summary>
        public async Task<CostChangeEntry> RelabelAsync(Product product, string confidence,
            string source, string sourceReference, int? actorId, string actorName = null, string note = null)
        {
            if (product == null) throw new ArgumentNullException(nameof(product));
            if (!CostConfidence.IsKnown(confidence))
                throw new ArgumentException($"درجةُ يقينٍ غيرُ معروفةٍ: «{confidence}»");
            return await RecordAsync(product, product.CostPrice, confidence, source, sourceReference,
                CostWriteBasis.Direct, actorId, actorName, note ?? "وسمٌ بلا تغييرِ الرقمِ");
        }

        /// <summary>أولُ اسمٍ له قيمةٌ: رقمُ فاتورةٍ قبلَ اسمِ مورّدٍ قبلَ اسمِ ملفٍّ.
        /// لا يُترَكُ فراغٌ يمرُّ مكانَ شاهدٍ، لأنَّ «مؤكدةٌ» بلا اسمٍ ادّعاءٌ لا سجلٌّ.</summary>
        public static string FirstNonBlank(params string[] candidates)
        {
            if (candidates == null) return null;
            foreach (var candidate in candidates)
                if (!string.IsNullOrWhiteSpace(candidate)) return candidate.Trim();
            return null;
        }

        public static string Arabic(string confidence) => CostConfidence.Read(confidence) switch
        {
            CostConfidence.Confirmed => "مؤكدةٍ",
            CostConfidence.Estimated => "تقديريةٍ",
            _ => "مجهولةٍ"
        };

        public static string ArabicSource(string source) => source switch
        {
            "Purchase" => "فاتورةِ شراءٍ",
            "Manual" => "يدِ موظفٍ",
            "CountSheet" => "ورقةِ جردٍ",
            "Import" => "ملفِ استيرادٍ",
            "Reversal" => "عكسِ مستندٍ",
            _ => source
        };

        private async Task<string> ActorNameAsync(int? actorId)
        {
            if (!actorId.HasValue) return null;
            if (_cachedActorId == actorId && _cachedActorName != null) return _cachedActorName;
            var name = await _db.Users.Where(u => u.Id == actorId.Value)
                .Select(u => u.FullName ?? u.Username).FirstOrDefaultAsync();
            _cachedActorId = actorId;
            _cachedActorName = name;
            return name;
        }

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) ? null :
            value.Length <= max ? value : value.Substring(0, max);
    }
}
