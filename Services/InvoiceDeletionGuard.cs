using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// ما خلَّفَهُ المستندُ في الدفترِ: عدٌّ لكلِّ طبقةٍ يمسُّها الرقمُ، لا «أثرٌ» مبهمٌ.
    ///
    /// حذفُ الفاتورةِ ليس محوَ صفٍّ: التي صُرفتْ من رفٍّ وقُبِضَ لها مالٌ رحَّلَتْ في كلِّ
    /// طبقةٍ سطراً يُقرَأُ بعدَها. محوُ الرأسِ يترُكُ تلكَ السطورَ تتدلّى على رقمٍ لا مستندَ
    /// لهُ، والجردُ بعدها يسألُ «من أينَ هذا؟» فلا يجدُ جواباً — وهي بعينِها الفجوةُ التي
    /// فتحتَها أرصدةُ الاستيرادِ بلا ورقةٍ.
    /// </summary>
    public sealed class InvoiceFootprint
    {
        public int StockRows { get; set; }
        public int JournalRows { get; set; }
        public int CashRows { get; set; }
        public int LinkRows { get; set; }

        public bool IsClean => StockRows + JournalRows + CashRows + LinkRows == 0;

        /// <summary>
        /// الطبقاتُ بأسمائِها: «أثرٌ محاسبيٌّ» جملةٌ لا تُقرأُ على شاشةِ تدقيقٍ بعدَ شهرٍ،
        /// أما «حركاتُ مخزونٍ (2)» فتُخبِرُ الموظّفَ أيَّ دفترٍ سيفتقدُ المستندَ ولماذا
        /// يمانعُ النظامُ في محوِهِ.
        /// </summary>
        public string Arabic()
        {
            var parts = new List<string>();
            if (StockRows > 0) parts.Add($"حركاتُ مخزونٍ ({StockRows})");
            if (JournalRows > 0) parts.Add($"قيودُ دفترٍ ({JournalRows})");
            if (CashRows > 0) parts.Add($"حركاتُ صناديقَ ({CashRows})");
            if (LinkRows > 0) parts.Add($"سنداتٌ مرتبطةٌ ({LinkRows})");
            return parts.Count == 0 ? "لا أثرَ في الدفترِ" : string.Join("، ", parts);
        }
    }

    /// <summary>
    /// حارسُ الحذفِ: المسوداتُ تخرجُ بيدٍ واحدةٍ، وما تركَ سطراً في الدفترِ لا يمحُوهُ
    /// إلا سببٌ مسمّى يُنسبُ إلى صاحبِهِ.
    ///
    /// لماذا لا منعٌ مطلقٌ؟ لأنَّ بابَ النقضِ في هذا التطبيقِ هو هذا الحذفُ نفسُهُ: لا
    /// حالةُ «ملغاةٌ» على الرأسِ ولا endpoint للارتجاعِ، فالحجبُ الكاملُ يترُكُ الغلطَ
    /// الحقيقيَّ معلَّقاً إلى الأبدِ بلا شاهدٍ ولا قرارٍ. ولماذا لا إذنٌ صامتٌ؟ لأنَّ
    /// الضغطةَ على «حذفٍ» في الشاشةِ القديمةِ لا تسألُ عن رقمٍ ستفقدُهُ الطبقاتُ الأربعُ.
    ///
    /// والرفضُ كلُّهِ قبلَ فتحِ المعاملةِ: من رفضَ داخلَ معاملةٍ بدأَها بعكسِ رفٍّ تركَ
    /// في المتتبِّعِ حركاتٍ تنتظرُ من يحفظُها — والعكسُ صحيحٌ: الرفضُ الذي لا يتركُ أثراً
    /// هو الدليلُ على أنَّ الحارسَ لم يمسَّ شيئاً.
    /// </summary>
    public static class InvoiceDeletionGuard
    {
        public const string Sales = "SalesInvoice";
        public const string Purchase = "PurchaseInvoice";
        public const string LegacyPurchase = "Purchase";

        /// <summary>طولُ عمودِ MaterialMovements.Notes: السببُ يسكنُ ذيلَ السطرِ، فالقطعُ
        /// من الذيلِ يُمحوهُ ويبقى «إلغاءُ فاتورةٍ» — والعكسُ هو المطلوبُ.</summary>
        private const int MovementNoteLimit = 400;

        /// <summary>السببُ يُحفَظُ لا يُتلَى: مئةٌ وثمانونَ حرفاً تُسمُّ غلطَ إدخالٍ أو
        /// فاتورةً مكرَّرةً، وما طالَ عليهِ فعادةً شكوى لا شاهدٌ.</summary>
        public const int ReasonLimit = 180;

        /// <summary>جذرُ رقمِ القيدِ الذي تخلِّفُهُ الوثيقةُ في اليوميةِ. لا جذرَ للمسارِ
        /// القديمِ: مشترياتُ الشاشةِ القديمةِ تحرِّكُ الرفَّ ولا تُرحِّلُ قيداً.</summary>
        private static string JournalStem(string doc) => doc switch
        {
            Sales => "AUTO-COGS-",
            Purchase => "AUTO-PUR-",
            _ => null,
        };

        /// <summary>الأرقامُ كاملةً تُقرَأُ لا بصدرِها: «AUTO-COGS-12» و«AUTO-COGS-121»
        /// فاتورتانِ، فمن بحثَ بالبدايةِ عدَّ أثرَ واحدةٍ على الأخرى. والقيدُ المعكوسُ
        /// وسندُ العملةِ الأجنبيَّةِ أثرٌ باقٍ بعدَ النقضِ، فلا يُدَّعَى المستندُ نظيفاً
        /// لأنَّهُ لُغِيَ مرةً.</summary>
        private static string[] JournalRefs(string doc, int id)
        {
            var stem = JournalStem(doc);
            if (stem == null) return Array.Empty<string>();
            return new[]
            {
                $"{stem}{id}",
                $"AUTO-REV-{stem}{id}",
                $"AUTO-FX-{doc}-{id}",
            };
        }

        /// <summary>البصمةُ قراءةٌ في أربعِ طبقاتٍ: رفٌّ تحرَّكَ، وقيدٌ رُحِّلَ، وصندوقٌ
        /// قُبِضَ فيهِ أو دُفِعَ، وسندٌ آخرُ يشيرُ إلى المستندِ. وما لم تُقرَأْ طبقتُهُ لا
        /// يُدَّعَى نظيفاً.</summary>
        public static async Task<InvoiceFootprint> ProbeAsync(AppDbContext context, string doc, int id)
        {
            var refs = JournalRefs(doc, id);
            var marker = $"{doc}:{id}";

            var cash = await context.CashBoxTransactions.AsNoTracking()
                .CountAsync(t => t.ReferenceType == doc && t.ReferenceId == id);
            if (refs.Length > 0)
                cash += await context.CashBoxEntries.AsNoTracking().CountAsync(e => e.Reference == marker);

            return new InvoiceFootprint
            {
                StockRows = await context.MaterialMovements.AsNoTracking()
                    .CountAsync(m => m.ReferenceType == doc && m.ReferenceId == id),
                JournalRows = refs.Length == 0 ? 0
                    : await context.JournalEntries.AsNoTracking().CountAsync(e => refs.Contains(e.ReferenceNumber)),
                CashRows = cash,
                LinkRows = doc == Sales ? await SalesLinksAsync(context, id) : 0,
            };
        }

        /// <summary>
        /// الطبقةُ الرابعةُ ليست ترفاً: ثلاثةُ جداولَ تُشارِكُ فاتورةَ البيعِ برقمِها، وقرارُ
        /// الحذفِ في القاعدةِ عليها SetNull — فالعمودُ يفرغُ والصفُّ يبقى، وتصيرُ دفعةُ
        /// محفظةٍ أو طلبُ عميلٍ مالاً لا مستندَ لهُ. المفتاحُ الأجنبيُّ لا يصرخُ هنا لأنَّ
        /// القاعدةَ اختارتِ الفراغَ بدلَ الرفضِ، فالحارسُ وحدَهُ من يسمّيها.
        /// </summary>
        private static async Task<int> SalesLinksAsync(AppDbContext context, int id) =>
            await context.ShamCashPayments.AsNoTracking().CountAsync(p => p.SalesInvoiceId == id)
            + await context.ClientOrders.AsNoTracking().CountAsync(o => o.SalesInvoiceId == id)
            + await context.Quotations.AsNoTracking().CountAsync(q => q.SalesInvoiceId == id);

        /// <summary>الفراغُ والمسافاتُ سيّانِ: «سببٌ» لا يُقرأُ ليس شاهداً. والطويلُ يُقطَعُ
        /// من آخرِهِ لأنَّ قرارَ الموظّفِ في صدرِ جملتِهِ، وما بعدَ مئةٍ وثمانينَ حرفاً
        /// تكرارٌ لا يُضيفُ إلى السجلِّ معلومةً.</summary>
        public static string NormalizeReason(string reason)
        {
            var trimmed = (reason ?? "").Trim();
            if (trimmed.Length == 0) return null;
            return trimmed.Length <= ReasonLimit ? trimmed : trimmed[..ReasonLimit] + "…";
        }

        /// <summary>الرفضُ يسمّي الطبقاتِ ويصفُ البابَ: سببٌ مكتوبٌ يبقى في السجلِّ بدلَ
        /// رقمٍ يختفي معَ الرأسِ. و409 لا 400 لأنَّ المانعَ حالةُ الفاتورةِ لا صياغةُ الطلبِ.</summary>
        public static Exception Refusal(string invoiceNumber, InvoiceFootprint footprint) =>
            Rejection.Conflict($"فاتورةُ «{invoiceNumber}» خلَّفتْ في الدفترِ {footprint.Arabic()}، " +
                "فحذفُها محوٌ للشاهدِ. إنْ كانَ النقضُ قراراً فاذكرْ سبباً يُنسبُ إليكَ في سجلِّ التدقيقِ.");

        /// <summary>سطرُ التدقيقِ الذي يروي الحذفَ كلَّهُ: ما كانَ في الدفترِ، ولماذا لُغِيَ،
        /// ومن أمرَ. و«حُذفَ» وحدَهُ تترُكُ سؤالاً جوابُهُ «لا ندري».</summary>
        public static string DeletionWitness(string invoiceNumber, InvoiceFootprint footprint, string reason)
        {
            var stood = footprint.IsClean
                ? "لم يكنْ لَها أثرٌ في الدفترِ"
                : $"كانَ في الدفترِ {footprint.Arabic()}";
            return $"حذفٌ بمسؤوليَّةٍ لـ«{invoiceNumber}»: {stood} — السببُ: {reason}";
        }

        /// <summary>العنوانُ طويلٌ والسببُ آخرَ السطرِ: من قطَعَ الذيلَ أبقى «إلغاءَ فاتورةٍ»
        /// ومحا شاهدَهُ، فلا بُدَّ من التضحيةِ بصدرِ الجملةِ.</summary>
        public static string MovementNote(string head, string reason)
        {
            if (string.IsNullOrEmpty(reason)) return head;
            var tail = $" — سببُ الحذفِ: {reason}";
            if (head.Length + tail.Length <= MovementNoteLimit) return head + tail;
            var room = Math.Max(0, MovementNoteLimit - tail.Length - 1);
            return head[..room] + "…" + tail;
        }

        /// <summary>
        /// الصفحةُ كلُّها بسؤالٍ لكلِّ طبقةٍ لا برحلةٍ لكلِّ سطرٍ: الشاشةُ تحتاجُ أن تعرفَ
        /// أيَّ فاتورةٍ على الدفترِ قبلَ أن تضغطَ حذفَها، وعشرونَ سطراً بمئةِ استعلامٍ
        /// كانتْ ستُبطئُ القائمةَ ولا تُضيفُ معلومةً.
        /// </summary>
        public static async Task<HashSet<int>> StampedAsync(AppDbContext context, string doc,
            IReadOnlyCollection<int> ids)
        {
            var stamped = new HashSet<int>();
            if (ids == null || ids.Count == 0) return stamped;
            var list = ids.Distinct().ToList();

            foreach (var id in await context.MaterialMovements.AsNoTracking()
                .Where(m => m.ReferenceType == doc && m.ReferenceId != null && list.Contains(m.ReferenceId.Value))
                .Select(m => m.ReferenceId.Value).Distinct().ToListAsync())
                stamped.Add(id);

            foreach (var id in await context.CashBoxTransactions.AsNoTracking()
                .Where(t => t.ReferenceType == doc && t.ReferenceId != null && list.Contains(t.ReferenceId.Value))
                .Select(t => t.ReferenceId.Value).Distinct().ToListAsync())
                stamped.Add(id);

            var refsToId = new Dictionary<string, int>();
            var markersToId = new Dictionary<string, int>();
            foreach (var id in list)
            {
                foreach (var reference in JournalRefs(doc, id)) refsToId[reference] = id;
                markersToId[$"{doc}:{id}"] = id;
            }

            if (refsToId.Count > 0)
            {
                var refs = refsToId.Keys.ToList();
                foreach (var hit in await context.JournalEntries.AsNoTracking()
                    .Where(e => refs.Contains(e.ReferenceNumber)).Select(e => e.ReferenceNumber).ToListAsync())
                    if (refsToId.TryGetValue(hit, out var id)) stamped.Add(id);

                var markers = markersToId.Keys.ToList();
                foreach (var hit in await context.CashBoxEntries.AsNoTracking()
                    .Where(e => markers.Contains(e.Reference)).Select(e => e.Reference).ToListAsync())
                    if (markersToId.TryGetValue(hit, out var id)) stamped.Add(id);
            }

            if (doc == Sales)
                await AddSalesLinksAsync(context, list, stamped);

            return stamped;
        }

        private static async Task AddSalesLinksAsync(AppDbContext context, List<int> list, HashSet<int> stamped)
        {
            foreach (var id in await context.ShamCashPayments.AsNoTracking()
                .Where(p => p.SalesInvoiceId != null && list.Contains(p.SalesInvoiceId.Value))
                .Select(p => p.SalesInvoiceId.Value).Distinct().ToListAsync())
                stamped.Add(id);

            foreach (var id in await context.ClientOrders.AsNoTracking()
                .Where(o => o.SalesInvoiceId != null && list.Contains(o.SalesInvoiceId.Value))
                .Select(o => o.SalesInvoiceId.Value).Distinct().ToListAsync())
                stamped.Add(id);

            foreach (var id in await context.Quotations.AsNoTracking()
                .Where(q => q.SalesInvoiceId != null && list.Contains(q.SalesInvoiceId.Value))
                .Select(q => q.SalesInvoiceId.Value).Distinct().ToListAsync())
                stamped.Add(id);
        }
    }
}
