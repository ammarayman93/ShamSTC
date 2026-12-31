using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// ذممُ الاشتراكاتِ: ما استُحقَّ على المشتركين ولم يُقبَضْ، ليرةً وفي سلّالِ أيامٍ.
    /// القراءةُ وحدَها هنا — لا سطرُ حركةٍ ولا قيدٌ يُرحَّلُ — فلا بابٌ جديدًا في السجلِّ.
    /// </summary>
    public class ReceivablesService
    {
        public const int BucketNotDue = 0;
        public const int Bucket1To30 = 1;
        public const int Bucket31To60 = 2;
        public const int Bucket61To90 = 3;
        public const int BucketOver90 = 4;
        public const int BucketCount = 5;

        /// <summary>حالاتٌ لا دينَ خلفَها: مسحوبةٌ لا تُطالَبُ، ومسوَّدةٌ لم تخرجْ بعدَ.</summary>
        public static readonly string[] NonCollectible = { "Cancelled", "Draft" };

        /// <summary>
        /// القبضُ الذي يُنزِلُ الدَّينَ: الحالةُ التي يقرُّ بها كلُّ من يجمَعُ المالَ في
        /// المشروعِ، لا نقيضُ قائمةٍ سوداءَ. الفرقُ يظهرُ معَ ثالثِ حالةٍ لم تخطرْ على
        /// من كتبَ «ليسَ ملغاةً»: معلَّقٍ أو مرتجعٍ، فينقُصُ الذممَ قبضٌ لم يثبتْ
        /// وتُغلَقُ مطالبةٌ صحيحةٌ أمامَ موظفٍ لا يعرفُ سببَ اختفائِها.
        /// </summary>
        public const string CollectedPayment = "Completed";

        /// <summary>
        /// سقفُ السطورِ المعروضةِ: الصفوفُ كلُّها تُبنى في الذاكرةٍ على أيِّ حالٍ، فالسقفُ
        /// يحرسُ حجمَ الردِّ لا كلفةَ الاستعلامِ — ولذلك «top=0» لا يفتحُ البابينِ، بل
        /// يُردُّ عندَ البابِ لأنَّ من يظنُّهُ «بلا سقفٍ» يقرأُ قائمةً مقتطعةً ويحسبُها كاملةً.
        /// </summary>
        public const int DefaultTop = 200;
        public const int MinTop = 1;
        public const int MaxTop = 1000;

        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;

        public ReceivablesService(AppDbContext context, BranchScopeService branches, ActorScopeService actors)
        {
            _context = context;
            _branches = branches;
            _actors = actors;
        }

        /// <summary>
        /// سُلَّةٌ برقمِ يومٍ بعدَ الاستحقاقِ: اليومُ نفسُهُ لا يتأخَّرُ، والحدودُ داخلةٌ
        /// في السُّلَّةِ الأدنى (٣٠ يوماً ليست ٣١، و٩٠ ليست «أكثرُ من ٩٠»).
        /// </summary>
        public static int BucketOf(int daysOverdue)
        {
            if (daysOverdue <= 0) return BucketNotDue;
            if (daysOverdue <= 30) return Bucket1To30;
            if (daysOverdue <= 60) return Bucket31To60;
            if (daysOverdue <= 90) return Bucket61To90;
            return BucketOver90;
        }

        /// <summary>
        /// فاتورةٌ مفتوحةٌ بما قُبِضَ لها — مُدخَلُ التلخيصِ الخالصِ.
        /// «HasClient» تُحمَلُ معَ السطرِ لأنَّ التلخيصَ خالصٌ: إنْ تُرِكَتْ تُستنتَجُ من
        /// اسمٍ فارغٍ، صارَ الاسمُ المحذوفُ سبباً في تصنيفِ الدينِ، ولو حذفَ مشتركٌ
        /// اسمَهُ فقط لضاعَ فرزُ صاحبٍ موجودٍ.
        /// </summary>
        public readonly record struct OpenInvoice(
            int InvoiceId,
            string InvoiceNumber,
            int ClientId,
            string FullName,
            string Username,
            string Phone,
            DateTime Date,
            DateTime DueDate,
            string Status,
            bool IsPaid,
            decimal Total,
            decimal Paid,
            bool HasClient);

        public async Task<ReceivablesAging> AgingAsync(int? branchId = null, string search = null,
            int? bucket = null, int top = 200)
        {
            var scope = await _branches.CurrentAsync();
            // «مركزُ كذا» طلبٌ لا أمرٌ: بلا هذا الفصلِ يستبدلُ FilterByClient نطاقَ
            // الموظفِ المُقيَّدِ بفرعٍ يختارُهُ هو، فتُقرَأُ ذممُ غيرِهِ. الرفضُ لا
            // القائمةُ الفارغةُ هي الجواب، والفراغُ يوهمُ المالكَ بأنَّ لا دَينَ هناك.
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");

            var query = _context.Invoices.AsNoTracking()
                .Where(i => !i.IsPaid && !NonCollectible.Contains(i.Status));
            query = _branches.FilterByClient(query, scope, i => i.ClientId, branchId);
            query = await _actors.NarrowByActorAsync(query, scope, ActorScopeService.InvoicesAll,
                i => i.CreatedByUserId);

            var invoices = await query
                .Select(i => new { i.Id, i.InvoiceNumber, i.ClientId, i.Date, i.DueDate, i.Status, i.IsPaid, i.Total })
                .ToListAsync();

            // البطاقةُ تُطلَبُ بسؤالٍ وحدَهُ لا مضمومةً إلى سؤالِ الفواتيرِ: ClientId عمودٌ
            // لا يقبلُ التجويفَ، فتعدُّ EF العلاقةَ واجبةً وتولِّدُ INNER JOIN — والسطرُ الذي
            // مُحِيَت بطاقتُهُ يسقطُ من الذممِ كلِّها صامتاً، فلا المجموعُ يراهُ ولا «بلا
            // صاحبٍ» يُعلِنُهُ، ويظنُّ الناظرُ أنَّ لا دَينَ هناك. بسؤالٍ منفصلٍ يبقى
            // الدَّينُ في الجوابِ، وتُعلَنُ فجوتُهُ بسطرٍ لا بطاقةِ لهُ لا بسطرٍ مفقودٍ.
            var cardIds = invoices.Select(x => x.ClientId).Distinct().ToList();
            var cards = await _context.Clients.AsNoTracking()
                .Where(c => cardIds.Contains(c.Id))
                .Select(c => new { c.Id, c.FullName, c.Username, c.Phone })
                .ToDictionaryAsync(c => c.Id, c => c);

            // التحصيلُ الملغى لا يُنزِلُ الدَّينَ: مجموعٌ بلا هذا الشرطِ يُقرِّئُ طالباً
            // ما دفعَهُ ثمَّ رَجَعَ لهُ، فتختفي مطالبةٌ صحيحةٌ لأنَّ سطرَها بقيَ في الجدولِ.
            // والشرطُ قائمةٌ بيضاءُ لا سوداءُ: حالةٌ ثالثةٌ لم ترَها الشاشةُ — معلَّقٌ أو
            // مرتجعٌ — تبقى دَيناً حتى يثبتَ قبضُها، لا خصماً صامتاً في الذممِ.
            var paidByInvoice = await _context.Payments.AsNoTracking()
                .Where(p => p.InvoiceId != null && p.Status == CollectedPayment)
                .GroupBy(p => p.InvoiceId.Value)
                .Select(g => new { g.Key, Sum = g.Sum(p => p.Amount) })
                .ToDictionaryAsync(g => g.Key, g => g.Sum);

            var needle = (search ?? "").Trim();
            if (needle.Length > 0)
                invoices = invoices.Where(x =>
                    (x.InvoiceNumber ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    (cards.TryGetValue(x.ClientId, out var card) &&
                     ((card.FullName ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                      (card.Username ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                      (card.Phone ?? "").Contains(needle, StringComparison.Ordinal)))).ToList();

            var rows = invoices.Select(i =>
            {
                cards.TryGetValue(i.ClientId, out var card);
                return new OpenInvoice(i.Id, i.InvoiceNumber, i.ClientId, card?.FullName, card?.Username,
                    card?.Phone, i.Date, i.DueDate, i.Status, i.IsPaid, i.Total,
                    paidByInvoice.TryGetValue(i.Id, out var p) ? p : 0m, card != null);
            });

            var aging = Compose(rows, DateTime.Now);
            aging.Excluded.Add("ذممُ البضاعةِ (SalesInvoice): لا أساسَ ليرِيّاً محفوظاً لـ PaidAmount");
            // ليست سهوَ شاشةٍ بل فهرساً: «قبضٌ واحدٌ للفاتورةِ» هو مفتاحُ منعِ التكرارِ،
            // فتقسيطُ السدادِ لا يُمثَّلُ أصلاً — يُعلَنُ لا يُخفَى لأنَّ من يقرَأُ الذممَ
            // سيحسبُ أنَّ نصفَ المستحقِّ قُبِضَ لأنَّ السطرَ ليسَ في الجدولِ.
            aging.Excluded.Add("تقسيطُ السدادِ: Payment.InvoiceId فريدٌ (سطرُ قبضٍ واحدٌ للفاتورةِ)");

            if (bucket is int b && b >= BucketNotDue && b < BucketCount)
                FilterToBucket(aging, b);

            // السقفُ مقيسٌ لا مُتوهَّمٌ: «top=0» كان يُبطِلُ القطعَ كلَّهُ فتقرَأُ الشاشةُ
            // قائمةً كاملةً وتُخبِرُ عن مقتطعةٍ، و«top=999999» يفتحُ الردَّ بلا حدٍّ.
            // القيمةُ المستعملةُ تخرجُ في «Limit» لتُخبِرَ الشاشةُ بحدِّها هي لا بخرافةٍ ثابتةٍ.
            var limit = Math.Clamp(top < MinTop ? DefaultTop : top, MinTop, MaxTop);
            aging.Limit = limit;

            if (aging.Rows.Count > limit)
            {
                aging.Rows = aging.Rows.OrderByDescending(r => r.Total).Take(limit).ToList();
                aging.Truncated = true;
            }

            return aging;
        }

        /// <summary>
        /// التلخيصُ خالصٌ لا يسألُ قاعدةً: يُعادُ عليهِ في اختبارٍ بلا منفذٍ، فيُثبَتُ
        /// أنَّ السُّلَّةَ والفرقَ والمجموعَ تُحسَبُ من الأرقامِ لا من حالتِها في الجدولِ.
        /// </summary>
        public static ReceivablesAging Compose(IEnumerable<OpenInvoice> invoices, DateTime asOf)
        {
            var aging = new ReceivablesAging
            {
                Currency = InvoiceCurrency.Base,
                AsOf = asOf,
                Scope = "subscriptions",
            };

            var byClient = new Dictionary<int, ReceivableClientRow>();
            var today = asOf.Date;

            foreach (var i in invoices ?? Enumerable.Empty<OpenInvoice>())
            {
                if (i.IsPaid) continue;
                if (NonCollectible.Contains(i.Status)) continue;

                var total = InvoiceCurrency.Round(i.Total);
                var paid = InvoiceCurrency.Round(i.Paid);
                var outstanding = InvoiceCurrency.Round(total - paid);

                if (outstanding <= 0m)
                {
                    // ليسَ كلُّ سطرٍ انطبقَ رصيدُهُ قبضاً: فاتورةٌ صفريةُ القيمةِ لم يُقبَضْ
                    // لها شيءٌ، وعدُّها «قُبِضَ لها كاملُها» يُخرِجُ للموظفِ عَدَدَ فواتيرَ
                    // ومالاً من قبضٍ لم يقعْ — والشرطُ قبضٌ واقعٌ لا انطباقُ رصيدٍ.
                    if (paid > 0m)
                    {
                        aging.CoveredButUnmarked++;
                        aging.CoveredButUnmarkedAmount = InvoiceCurrency.Round(aging.CoveredButUnmarkedAmount + total);
                    }
                    continue;
                }

                // الفاتورةُ التي لا بطاقةَ لعميلِها تبقَى في المجموعِ وتُعلَنُ بحجمِها:
                // رقمٌ بلا صاحبٍ لا يُطالَبُ، وإخفاؤُهُ بلا إعلالٍ يورِثُ من يقرَأُ الذممَ
                // ميزاناً ناقصاً يظنُّهُ كاملاً. القياسُ هنا لا في الاستعلامِ لأنَّهُ يُسألُ
                // بعدَ البحثِ: سطرٌ لا يراهُ الباحثُ ليسَ فجوةً في مطالبتِهِ.
                if (!i.HasClient)
                {
                    aging.HomelessInvoices++;
                    aging.HomelessAmount = InvoiceCurrency.Round(aging.HomelessAmount + outstanding);
                }

                var days = (int)(today - i.DueDate.Date).TotalDays;
                var bucket = BucketOf(days);
                var line = new ReceivableInvoiceLine
                {
                    InvoiceId = i.InvoiceId,
                    InvoiceNumber = i.InvoiceNumber,
                    Date = i.Date,
                    DueDate = i.DueDate,
                    Total = total,
                    Paid = paid,
                    Outstanding = outstanding,
                    DaysOverdue = days > 0 ? days : 0,
                    Bucket = bucket,
                    Status = i.Status,
                };

                if (!byClient.TryGetValue(i.ClientId, out var row))
                {
                    row = new ReceivableClientRow
                    {
                        ClientId = i.ClientId,
                        FullName = i.FullName,
                        Username = i.Username,
                        Phone = i.Phone,
                        HasClient = i.HasClient,
                    };
                    byClient[i.ClientId] = row;
                }

                row.Invoices.Add(line);
                row.InvoiceCount++;
                Add(row, bucket, outstanding);
                row.Total = InvoiceCurrency.Round(row.Total + outstanding);
                if (line.DaysOverdue > row.OldestDaysOverdue)
                {
                    row.OldestDaysOverdue = line.DaysOverdue;
                    row.OldestDueDate = i.DueDate;
                }
                aging.InvoiceCount++;
            }

            foreach (var row in byClient.Values.OrderBy(r => r.Total).Reverse())
            {
                aging.Rows.Add(row);
                Add(aging, row);
            }

            aging.ClientCount = byClient.Count;
            aging.Total = BucketSum(aging);
            return aging;
        }

        private static void Add(ReceivableClientRow row, int bucket, decimal amount)
        {
            switch (bucket)
            {
                case BucketNotDue: row.NotDue += amount; break;
                case Bucket1To30: row.D1To30 += amount; break;
                case Bucket31To60: row.D31To60 += amount; break;
                case Bucket61To90: row.D61To90 += amount; break;
                default: row.Over90 += amount; break;
            }
        }

        private static void Add(ReceivablesAging aging, ReceivableClientRow row)
        {
            aging.NotDue += row.NotDue;
            aging.D1To30 += row.D1To30;
            aging.D31To60 += row.D31To60;
            aging.D61To90 += row.D61To90;
            aging.Over90 += row.Over90;
        }

        private static decimal BucketSum(ReceivablesAging aging) =>
            InvoiceCurrency.Round(aging.NotDue + aging.D1To30 + aging.D31To60 + aging.D61To90 + aging.Over90);

        /// <summary>
        /// التضييقُ سُؤالُ عرضٍ لا إعادةَ حسابٍ من أرقامٍ قديمةٍ: السُّلالُ كلُّها تُبنى من
        /// السطورِ الباقيةِ، فسطرُ العميلِ لا يبقى فيهِ رقمٌ لسُلَّةٍ أُخفيتْ، والمجموعُ لا
        /// يُقرَأُ من نفسِهِ فيُعلِنُ ديناً لم تُبقِ الشاشةُ شيئاً منهُ.
        /// </summary>
        private static void FilterToBucket(ReceivablesAging aging, int bucket)
        {
            foreach (var row in aging.Rows)
            {
                var kept = row.Invoices.Where(l => l.Bucket == bucket).ToList();
                row.Invoices = kept;
                row.InvoiceCount = kept.Count;
                Clear(row);
                row.Total = 0m;
                row.OldestDaysOverdue = 0;
                row.OldestDueDate = default;
                foreach (var line in kept)
                {
                    Add(row, bucket, line.Outstanding);
                    row.Total = InvoiceCurrency.Round(row.Total + line.Outstanding);
                    if (line.DaysOverdue >= row.OldestDaysOverdue)
                    {
                        row.OldestDaysOverdue = line.DaysOverdue;
                        row.OldestDueDate = line.DueDate;
                    }
                }
            }

            aging.Rows = aging.Rows.Where(r => r.InvoiceCount > 0).ToList();
            aging.ClientCount = aging.Rows.Count;
            aging.NotDue = aging.D1To30 = aging.D31To60 = aging.D61To90 = aging.Over90 = 0m;
            foreach (var row in aging.Rows) Add(aging, row);
            aging.Total = BucketSum(aging);
            aging.InvoiceCount = aging.Rows.Sum(r => r.InvoiceCount);
            // والفجوةُ المعلنةُ تُعادُ بنائِها معَ الصفوفِ: «بلا صاحبٍ» بعدَ سُؤالِ سُلَّةٍ
            // واحدةٍ ليسَ ما كانَ قبلَها، ففجوةٌ تُعرَضُ على شاشةٍ مضيَّقةٍ وتُحسَبُ على
            // كلِّ الذممِ تُخبِرُ الباحثَ برقمٍ لا يجدُ لهُ سطراً في جدولِهِ.
            aging.HomelessInvoices = aging.Rows.Where(r => !r.HasClient).Sum(r => r.InvoiceCount);
            aging.HomelessAmount = InvoiceCurrency.Round(
                aging.Rows.Where(r => !r.HasClient).Sum(r => r.Total));
        }

        private static void Clear(ReceivableClientRow row)
        {
            row.NotDue = 0m;
            row.D1To30 = 0m;
            row.D31To60 = 0m;
            row.D61To90 = 0m;
            row.Over90 = 0m;
        }
    }
}
