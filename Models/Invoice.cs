using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
	public class Invoice
	{
		public int Id { get; set; }
		public string InvoiceNumber { get; set; }
		public int ClientId { get; set; }  // بدلاً من CustomerName
		public int? SubscriptionId { get; set; }
		public decimal SubTotal { get; set; }
		public decimal Tax { get; set; }
		public decimal Discount { get; set; }
		public decimal Total { get; set; }
		public DateTime Date { get; set; }
		public DateTime DueDate { get; set; }
		public bool IsPaid { get; set; }
		public DateTime? PaidAt { get; set; }
		public string Status { get; set; } = "Pending";
		public string Notes { get; set; }

		/// <summary>
		/// يدُ الموظّفِ الذي أصدرَ الفاتورةَ (تفعيلٌ أو تجديدٌ أو رسمٌ يدويٌّ). NULL
		/// معناها «لا صاحبَ لها»: سطرٌ قديمٌ سبقَ الوسمَ، أو فاتورةٌ ولّدَها المؤقّتُ
		/// بلا إصبعِ إنسانٍ — ولا تُنسَبُ تخميناً لأحد.
		/// </summary>
		public int? CreatedByUserId { get; set; }

		public int? ResellerId { get; set; }  // موزع البيع (اختياري)
		public Reseller Reseller { get; set; }
		// Navigation properties
		public Client Client { get; set; }
		public Subscription Subscription { get; set; }
		public ICollection<InvoiceItem> Items { get; set; }

		public bool IsOverdue => !IsPaid && DueDate < DateTime.Now;
		public int DaysOverdue => IsOverdue ? (DateTime.Now - DueDate).Days : 0;
	}
}