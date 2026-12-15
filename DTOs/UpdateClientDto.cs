#nullable disable
namespace ISPSystem.DTOs
{
    public class UpdateClientDto
    {
        public string? FullName { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? DisplayName { get; set; }
        public string? Title { get; set; }
        /// <summary>اسم المستخدم في RADIUS؛ null = لا تغيير، وعند التغيير يُنقل الحساب كاملاً</summary>
        public string? Username { get; set; }
        public string? Phone { get; set; }
        public string? SecondaryPhone { get; set; }
        public string? Email { get; set; }
        public string? Address { get; set; }
        public string? Status { get; set; }
        public string? MacAddress { get; set; }
        public string? IpAddress { get; set; }

        public string? FatherName { get; set; }
        public string? MotherName { get; set; }
        public string? Gender { get; set; }
        public System.DateTime? BirthDate { get; set; }
        /// <summary>true = مسح تاريخ الولادة؛ false أو null = إبقاء الحالة الحالية</summary>
        public bool ClearBirthDate { get; set; }
        public string? BirthPlace { get; set; }

        public string? City { get; set; }
        public string? Area { get; set; }
        public string? Street { get; set; }
        public string? Apartment { get; set; }
        public string? ContractNumber { get; set; }
        public string? Notes { get; set; }
        public string? PaymentStatus { get; set; }
        public string? NationalId { get; set; }

        public string? IdFrontImage { get; set; }
        public string? IdBackImage { get; set; }
        public string? ContractFrontImage { get; set; }
        public string? ContractBackImage { get; set; }

        /// <summary>الفرع؛ 0 = إلغاء الالتحاق (null وحدها لا تكفي، فالحقول تُقرأ «لم تُمَسّ»)</summary>
        public int? BranchId { get; set; }

        /// <summary>الراوتر الذي يخدم العميل؛ 0 = فصل الارتباط، null = لا تغيير</summary>
        public int? MikroTikServerId { get; set; }

        /// <summary>نقطة الاستقبال: Dish | Box — null = لا تغيير، "" = تركها بلا تحديد</summary>
        public string? ReceiveType { get; set; }
        public string? DishIp { get; set; }

        /// <summary>نقطة التوزيع؛ 0 = فصل العميل عن نقطته</summary>
        public int? DistributionPointId { get; set; }
        public string? BoxNumber { get; set; }
    }
}
