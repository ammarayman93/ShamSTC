using System;

namespace ISPSystem.Models
{
    public class Subscription
    {
        public int Id { get; set; }
        public int ClientId { get; set; }  // بدلاً من UserId
        public int PlanId { get; set; }
        public decimal PaidAmount { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool IsActive { get; set; }
        public string Status { get; set; } = "Active";
        public DateTime? RenewedAt { get; set; }

        // ثلاثُ قراءاتٍ لا قرارٌ: القياسُ يعيدُهُ الرقيبُ كلَّ دورةٍ من radacct، والقطعُ
        // وقعتُهُ، والفحصُ ساعتُهُ — فالبطاقةُ تقولُ «قراءةٌ منذُ ساعتين» بدلَ أن ترميَ
        // رقماً قديماً في وجهِ الموظفِ كأنَّهُ الآن.
        public long? QuotaUsedBytes { get; set; }
        public DateTime? QuotaCutAt { get; set; }
        public DateTime? QuotaCheckedAt { get; set; }

        // أيامُ «تفعيل 24 ساعة» الممنوحةُ منذ آخر تجديدٍ مدفوع. كلُّ تفعيلٍ يزيدها
        // يوماً، والتجديدُ المدفوع يخصمُها من مدّةِ الباقةِ ثم يصفّرُها — فيبقى
        // اليومُ المجانيُّ ديناً على الدورةِ القادمةِ لا هديةً مكرّرةً كلَّ شهر.
        public int TempDaysGranted { get; set; }

        // Navigation properties
        public Client Client { get; set; }
        public Plan Plan { get; set; }

        // حساب الأيام المتبقية
        public int DaysRemaining => (EndDate - DateTime.Now).Days;
        public bool IsExpiringSoon => DaysRemaining <= 3 && DaysRemaining > 0;
        public bool IsExpired => EndDate < DateTime.Now;
    }
}