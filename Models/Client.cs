using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ISPSystem.Models
{
    public class Client
    {
        public int Id { get; set; }
        public string Username { get; set; }
        // لا تُسرَّب كلمة المرور/الهاش مع الكيان المصدَّر (مثل Include(t => t.Client) في التذاكر).
        // إنشاء العميل يعرض المرور الصريح مرة واحدة عبر_projection صريحة في ClientsController.
        [JsonIgnore]
        public string Password { get; set; }
        public string FullName { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }
        public string MacAddress { get; set; }
        public string IpAddress { get; set; }
        public string Address { get; set; }
        public string NationalId { get; set; }
        public string Status { get; set; } = "Active";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? LastLogin { get; set; }
        public int? CreatedBy { get; set; }

        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string DisplayName { get; set; }
        public string Title { get; set; }
        public string FatherName { get; set; }
        public string MotherName { get; set; }
        public string Gender { get; set; }
        public DateTime? BirthDate { get; set; }
        public string BirthPlace { get; set; }
        public string City { get; set; }
        public string Area { get; set; }
        public string Street { get; set; }
        public string Apartment { get; set; }
        public string ContractNumber { get; set; }
        public string Notes { get; set; }
        public string PaymentStatus { get; set; } = "Pending";
        public string SecondaryPhone { get; set; }

        public string IdFrontImage { get; set; }
        public string IdBackImage { get; set; }
        public string ContractFrontImage { get; set; }
        public string ContractBackImage { get; set; }

        public bool HasFreeSubscription { get; set; } = false;
        public string FreeSpeed { get; set; }

        public string ClientType { get; set; } = "Regular";
        public string Role { get; set; } = "Client";

        // ==== توثيق الهوية والدمج ====
        // Unverified / Verified / Rejected — لا تُقرأ من وجود الصور: صورة هوية
        // مرفوعة لا تعني أن أحداً فتحها.
        public string VerificationStatus { get; set; } = "Unverified";
        public DateTime? VerifiedAt { get; set; }
        /// <summary>معرّف الموظّف الذي وثّق. بلا خاصّيّة تنقّل عمدًا: التذكرة
        /// التي تُصدِّر العميل بـ Include تسرّب كيان الموظّف بحلقاته.</summary>
        public int? VerifiedById { get; set; }
        public string VerificationNote { get; set; }

        /// <summary>العميل الذي بقي بعد الدمج. الصف لا يُمحى لأنه اسم مستخدم RADIUS
        /// بتاريخ وفواتير، فيُترك شاهداً يشير إلى البقية.</summary>
        public int? MergedIntoId { get; set; }

        /// <summary>الراوتر الذي يخدم العميل — كان يُسمّى «الفرع» قبل وجود جدول الفروع</summary>
        public int? MikroTikServerId { get; set; }
        public MikroTikDevice MikroTikServer { get; set; }

        /// <summary>الفرع الذي يخدم هذا العميل (مكان إداري، لا راوتر)</summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        /// <summary>الموزّع الذي جلب هذا العميل (لبوابة الموزعين والتقارير)</summary>
        public int? ResellerId { get; set; }
        public Reseller Reseller { get; set; }

        // ==== نقطة الاستقبال ====
        // كيف يصل البثّ إلى البيت: Dish = صحنٌ له عنوان إدارة يُدخل مباشرة،
        // Box = علبةٌ في نقطة توزيع باسمها ورقمها. النوعُ واحدٌ لا حقلان يُملآن
        // معاً، فلا يُترك للمشترك «صحنٌ بعلبة» يقرأه كلُّ تقريرٍ بطريقة.
        public string ReceiveType { get; set; }

        /// <summary>عنوان IP الصحن المستقبِل — حين يكون النوع Dish</summary>
        public string DishIp { get; set; }

        /// <summary>نقطة التوزيع — حين يكون النوع Box</summary>
        public int? DistributionPointId { get; set; }
        public DistributionPoint DistributionPoint { get; set; }

        /// <summary>رقم العلبة داخل النقطة — حين يكون النوع Box</summary>
        public string BoxNumber { get; set; }

        public ICollection<Subscription> Subscriptions { get; set; }
        public ICollection<Payment> Payments { get; set; }
        public ICollection<Invoice> Invoices { get; set; }
        public ICollection<Device> Devices { get; set; }
    }
}
