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
    /// ربحُ البضاعةِ لا يُقرَأُ من رقمٍ واحدٍ بل من يقينِ صاحبِهِ: سطرٌ خرجَ بثمنِ بطاقةٍ
    /// موقَّعٍ بمستندٍ غيرُ سطرٍ خرجَ بتقديرِ موظفٍ، وغيرُ سطرٍ أعمى لا ثمنَ لهُ، وغيرُ
    /// سطرٍ سُعِّرَ قبلَ أنْ يُسألَ أحدٌ عن ثمنِهِ. القوائمُ الماليّةُ كانت تجمعُ تحصيلَ
    /// الاشتراكاتِ ومصروفاتِ الدفترِ وتسمّيها «ربحاً»، فبقيت تجارةُ البضاعةِ — إيرادُها
    /// وتكلفةُ ما خرجَ من رفوفِها — بلا رقمٍ واحدٍ يسمّي يقينَهُ.
    ///
    /// هذا القارئُ يبني ما لا تُدرِكُهُ البطاقةُ الحيّةُ: يقرَأُ لقطةَ السطرِ (UnitCostSyp)
    /// ووسمَ يقينِها المُجمَّدِ يومَ التوقيعِ (UnitCostConfidence)، ويصنّفُ كلَّ سطرٍ في
    /// واحدةٍ من أربعٍ — مؤكَّدٌ، تقديرٌ، غيرُ مُوقَّعٍ (لقطةٌ من بطاقةٍ لم تُسألْ أو سطرٌ
    /// من قبلِ العمودِ)، وبلا ثمنٍ البتّةَ — ولا يخلطُ شيئينِ منهنَّ في خانةٍ واحدة:
    /// «مؤكَّدٌ» عندَهُ ما لهُ مستندٌ، وما عداهُ معلَّقٌ يُعرَضُ بقدرِهِ ولا يُجمَلُ برقمٍ
    /// واحدٍ. الفاتورةُ الملغاةُ محذوفةٌ فلا تدخلُ، والنطاقُ كسائرِ الدفاترِ مركزٌ بيدِ
    /// صاحبِهِ، فيبقى المجموعُ هو مجموعَ الأسطُرِ التي تراها الشاشةُ نفسُها.
    /// </summary>
    public class GoodsMarginService
    {
        /// <summary>لقطةٌ بثمنٍ موقَّعٍ بمستندٍ: الرقمُ واليدُ والورقةُ في سجلِّ الشاهدِ.</summary>
        public const string Confirmed = "Confirmed";

        /// <summary>لقطةٌ برقمٍ كتبتْهُ يدٌ بلا مستندٍ: يصلحُ تقديراً ولا يصلحُ زعماً.</summary>
        public const string Estimated = "Estimated";

        /// <summary>لقطةٌ بثمنٍ لا شاهدَ لهُ: بطاقةٌ لم تُسألْ قطُّ أو سطرٌ حُفظَ قبلَ
        /// أنْ يوجدَ الوسمُ — وكلاهما «لم يُعلَمْ»، ولا يقرُبُ من «مجاناً».</summary>
        public const string Unverified = "Unverified";

        /// <summary>لا ثمنَ للشراءِ مدوَّناً: الإيرادُ معروفٌ والهامشُ مجهولٌ، فالصفرُ هنا
        /// اختراعُ بضاعةٍ مجانيةٍ لا غيابُ رقمٍ.</summary>
        public const string Unpriced = "Unpriced";

        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public GoodsMarginService(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        /// <summary>ربحُ الفترةِ مقسوماً على يقينِ تكلفةِها، على دفاترِ مركزٍ بعينِهِ.
        /// «IsFinal» لا تعني أنَّ الرقمَ كبيرٌ أو صغيرٌ، بل إنَّ كلَّ سطرٍ في الفترةِ خرجَ
        /// بثمنٍ لهُ مستندٌ — ومتى وُجدَ سطرٌ واحدٌ من غيرِ ذلكَ صارَ الربحُ الجزئيُّ
        /// قراءةً أوليّةً لا قراراً.</summary>
        public async Task<GoodsMarginDto> SummarizeAsync(DateTime start, DateTime end, BranchScope scope = null)
        {
            scope ??= await _branches.CurrentAsync();
            var invoices = _branches.Filter(_context.SalesInvoices.AsNoTracking(), scope, i => i.BranchId)
                .Where(i => i.Date >= start && i.Date <= end);
            return await SummarizeAsync(_context, invoices, start, end);
        }

        /// <summary>القارئُ الواحدُ لكلِّ من يسألُ هامشَ البضاعةِ: الدفترُ كلُّهُ حينَ لا
        /// مركزَ فوقَ السؤالِ (ميزانُ Accounting)، ودفترُ اليدِ حينَ يكونُ. نسخةٌ ثانيةٌ من
        /// هذا السؤالِ في مكانٍ آخرَ تعني رقْمَيْنِ للفترةِ نفسِها، وهذا أوَّلُ ما يسألُ
        /// عنهُ الميزانُ — والفترةُ تُسمَّى في الجوابِ لأنَّ رقماً بلا نافذةٍ يسألُ عنهُ
        /// القارئُ ولا يجِدُ.</summary>
        public static async Task<GoodsMarginDto> SummarizeAsync(AppDbContext context,
            IQueryable<SalesInvoice> invoices, DateTime start, DateTime end)
        {
            invoices = invoices.AsNoTracking();
            // الصنفُ يُبنى في السؤالِ لا في الذاكرةِ: السطورُ آلافٌ وما يُجمَعُ منها أربعةُ
            // أصنافَ، ومن قرَأَ كلَّ سطرٍ ليصنّفَهُ دفعَ ثمنَ القراءةِ في كلِّ لوحةٍ كلَّ صباح.
            var rows = await context.SalesInvoiceItems.AsNoTracking()
                .Where(l => invoices.Select(i => i.Id).Contains(l.SalesInvoiceId))
                .Select(l => new
                {
                    Class = l.UnitCostSyp == null || l.CostSource == "Unpriced" ? Unpriced
                        : l.UnitCostConfidence == CostConfidence.Confirmed ? Confirmed
                        : l.UnitCostConfidence == CostConfidence.Estimated ? Estimated
                        : Unverified,
                    l.Quantity,
                    // إيرادُ السطرِ بالليرةِ كما وُقِّعَ: لقطةُ سعرِ الوحدةِ إن وُجِدَت،
                    // وإلا رقمُ المستندِ بسعرِ رأسِهِ المحفوظِ. سعرُ اليومِ لا يسألُهُ أحدٌ
                    // هنا، فذلكَ إعادةُ تقييمِ ماضٍ لم يرَهُ صاحبُهُ.
                    Revenue = l.PriceSyp != null
                        ? l.PriceSyp.Value * l.Quantity
                        : (l.SalesInvoice.Currency == null || l.SalesInvoice.Currency == ""
                            || l.SalesInvoice.Currency == InvoiceCurrency.Base
                            ? l.LineTotal
                            : l.LineTotal * l.SalesInvoice.ExchangeRate),
                    // والثمنُ ثمنُ الوحدةِ لا ثمنَ السطرِ: من جمَعَهُ كما هوَ أنقصَ 5101
                    // لكلِّ سطرٍ إلى واحدةٍ، وقرأَ ربحَ ثلاثِ قطعٍ ربحَ قطعةٍ واحدةٍ.
                    Cost = (l.UnitCostSyp ?? 0m) * l.Quantity
                })
                .GroupBy(x => x.Class)
                .Select(g => new
                {
                    g.Key,
                    Lines = g.Count(),
                    Units = g.Sum(x => x.Quantity),
                    Revenue = g.Sum(x => x.Revenue),
                    Cost = g.Sum(x => x.Cost)
                })
                .ToListAsync();

            // والدفترُ يُقابَلُ بنفسِ النطاقِ: فرقُ سطورِ الفاتورةِ عن رأسِها خصمٌ أو ضريبةٌ
            // لا تُنسَبُ لسطرٍ، وتركُهُ بلا اسمٍ يجعلُ «إيرادَ البضاعةِ» أقلَّ من إيرادِ
            // الصندوقِ بصمتٍ، والميزانُ يسألُ عن الفرقِ لا عمّا سكتَ عنهُ التقريرُ.
            var ledger = await invoices
                .GroupBy(i => 1)
                .Select(g => new { Count = g.Count(), TotalBase = g.Sum(i => i.TotalBase) })
                .FirstOrDefaultAsync();

            var classes = new List<MarginClassDto>();
            foreach (var name in new[] { Confirmed, Estimated, Unverified, Unpriced })
            {
                var g = rows.FirstOrDefault(r => r.Key == name);
                classes.Add(new MarginClassDto
                {
                    Confidence = name,
                    ConfidenceArabic = name == Unpriced
                        ? "بلا ثمنِ شراءٍ"
                        : CostProvenanceService.Arabic(name == Unverified ? null : name),
                    Lines = g?.Lines ?? 0,
                    Units = g?.Units ?? 0m,
                    RevenueSyp = InvoiceCurrency.Round(g?.Revenue ?? 0m),
                    CostSyp = g == null || name == Unpriced ? 0m : InvoiceCurrency.Round(g.Cost),
                    MarginSyp = g == null || name == Unpriced
                        ? 0m
                        : InvoiceCurrency.Round(g.Revenue - g.Cost)
                });
            }

            var revenue = classes.Sum(c => c.RevenueSyp);
            var cost = classes.Sum(c => c.CostSyp);
            var pending = classes.Where(c => c.Confidence == Estimated || c.Confidence == Unverified).ToList();
            var unpriced = classes.First(c => c.Confidence == Unpriced);
            var pricedLines = classes.Sum(c => c.Lines) - unpriced.Lines;

            return new GoodsMarginDto
            {
                Start = start,
                End = end,
                Invoices = ledger?.Count ?? 0,
                Lines = classes.Sum(c => c.Lines),
                Classes = classes,
                RevenueSyp = InvoiceCurrency.Round(revenue),
                CostTotalSyp = InvoiceCurrency.Round(cost),
                CostConfirmedSyp = classes.First(c => c.Confidence == Confirmed).CostSyp,
                CostPendingSyp = InvoiceCurrency.Round(pending.Sum(c => c.CostSyp)),
                MarginConfirmedSyp = classes.First(c => c.Confidence == Confirmed).MarginSyp,
                MarginPendingSyp = InvoiceCurrency.Round(pending.Sum(c => c.MarginSyp)),
                MarginUnknownLines = unpriced.Lines,
                MarginUnknownUnits = unpriced.Units,
                MarginUnknownRevenueSyp = unpriced.RevenueSyp,
                LedgerRevenueSyp = InvoiceCurrency.Round(ledger?.TotalBase ?? 0m),
                DocumentAdjustmentSyp = InvoiceCurrency.Round((ledger?.TotalBase ?? 0m) - revenue),
                ConfirmedRevenueShare = revenue > 0m
                    ? Math.Round(classes.First(c => c.Confidence == Confirmed).RevenueSyp / revenue * 100m, 1)
                    : 0m,
                IsFinal = unpriced.Lines == 0 && pending.Sum(c => c.Lines) == 0 && pricedLines > 0,
                HasSales = classes.Sum(c => c.Lines) > 0
            };
        }
    }
}
