namespace ISPSystem.DTOs
{
    public class RenewClientDto
    {
        /// <summary>
        /// اختياري: معرّف الباقة الجديدة عند التجديد بباقة مختلفة (سرعة مختلفة)
        /// </summary>
        public int? PlanId { get; set; }

        /// <summary>صندوقُ القبض — بلاهُ صندوقُ التفعيلات، أو صندوقُ عملة الدفع إن حُدِّدت.</summary>
        public int? CashBoxId { get; set; }

        /// <summary>
        /// دُفع التجديدُ بعملةٍ غير الليرة؟ تُسجَّل في صندوقِ عملتها بسعرِ يومِها،
        /// ويبقى ثمنُ الباقة ليرتَها في الفاتورة والدفعة.
        /// </summary>
        public string SettlementCurrency { get; set; }

        /// <summary>سعرُ الصرف — بلاهُ آخرُ سعرٍ مسجَّل، وبلا ذلك يُرفض الحفظ.</summary>
        public decimal? SettlementRate { get; set; }
    }

    /// <summary>
    /// قرارُ الرجوعِ عن تجديدٍ. apply=false معاينةٌ لا تلمسُ شيئاً، وافتراضُها الإطفاءُ:
    /// طلبٌ يُرسَلُ بلا جسمٍ يجبُ أن يعرضَ ما سيحدثَ لا أن يمحوَ مالاً وقبضاً.
    /// السببُ لازمٌ عندَ التنفيذِ لأنَّ التراجعَ يحذفُ فاتورةً ويدفعُ قيداً في اليوميةِ.
    /// </summary>
    public class UndoRenewalDto
    {
        public bool Apply { get; set; }

        public string Reason { get; set; }
    }
}
