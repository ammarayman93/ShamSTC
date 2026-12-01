namespace ISPSystem.DTOs
{
    public class CreatePaymentDto
    {
        public int ClientId { get; set; }
        public decimal Amount { get; set; }
        public int? SubscriptionId { get; set; }
        public int? InvoiceId { get; set; }
        public string PaymentMethod { get; set; } = "Cash";
        public string ReferenceNumber { get; set; }
        public string Notes { get; set; }
        public int? CashBoxId { get; set; }

        /// <summary>
        /// عملةُ الجيب الذي دُفع منه: الباقةُ ليرةٌ والثمنُ ليرة، لكن إن جاء العميل
        /// بدولارٍ سُجّل في صندوق الدولار بسعرِ يومِه. الفراغُ = صندوقُ التفعيلات.
        /// </summary>
        public string SettlementCurrency { get; set; }

        /// <summary>سعرُ الصرف المُستعمَل — بلاهُ يُؤخذ آخرُ سعرٍ مسجَّل، وبلا ذلك يُرفض.</summary>
        public decimal? SettlementRate { get; set; }
    }
}