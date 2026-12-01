namespace ISPSystem.DTOs
{
    /// <summary>
    /// سدادُ فاتورةِ اشتراك: المبلغُ ليرةٌ لأن الباقات ليرة، والاختياران هنا يقولان
    /// أين نزلت — صندوقٌ بعينِه، أو عملةُ الدفع فيُنتقى جيبُها ويُقوَّم بسعرِ يومِه.
    /// فراغُهما يُبقي المسارَ القديمَ كما هو: صندوقُ التفعيلات.
    /// </summary>
    public class MarkInvoicePaidDto
    {
        public int? CashBoxId { get; set; }
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
    }
}
