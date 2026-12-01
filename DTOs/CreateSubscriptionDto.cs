using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;


namespace ISPSystem.DTOs
{
    public class CreateSubscriptionDto
    {
        [Required]
        public int UserId { get; set; }

        [Required]
        public int PlanId { get; set; }

        public int? Days { get; set; } // optional

        /// <summary>صندوقُ القبض — بلاهُ صندوقُ التفعيلات، أو صندوقُ عملة الدفع إن حُدِّدت.</summary>
        public int? CashBoxId { get; set; }

        /// <summary>
        /// التفعيلُ مالٌ في صندوق: الباقةُ ليرِيّةُ الثمن، فإن دُفع بالدولار سُجّل في
        /// صندوقِ الدولار بسعرِ يومِه وبقيَ ثمنُ الباقةِ ليرتَه في الفاتورة والدفعة.
        /// </summary>
        public string SettlementCurrency { get; set; }

        /// <summary>سعرُ الصرف — بلاهُ آخرُ سعرٍ مسجَّل، وبلا ذلك يُرفض الحفظ.</summary>
        public decimal? SettlementRate { get; set; }
    }
}
