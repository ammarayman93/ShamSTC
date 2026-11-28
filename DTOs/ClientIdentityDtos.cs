#nullable disable
namespace ISPSystem.DTOs
{
    /// <summary>
    /// قرار توثيق هوية مشترك. لا يمرّ عبر UpdateClientDto: تعديل الهاتف والاسم عملٌ
    /// يومي بحرية النص، والتوثيق شهادةٌ باسم موظف وتاريخ — صلاحيّتهما مختلفتان.
    /// </summary>
    public class SetVerificationDto
    {
        /// <summary>verified | rejected | unverified</summary>
        public string Status { get; set; }

        /// <summary>ماذا رُئيَ: «طابق صورة الهوية الوطنية»، أو سبب الرفض.</summary>
        public string Note { get; set; }
    }

    public class MergeClientsDto
    {
        /// <summary>true = معاينةٌ بلا كتابة. الافتراض false لأن المعاينة تُطلب بنقرةٍ مستقلة.</summary>
        public bool DryRun { get; set; } = true;

        /// <summary>تخطّي حواجز RADIUS/الاشتراك المتعمّد. بلا سببٍ يُرفض.</summary>
        public bool Force { get; set; }

        public string Reason { get; set; }
    }
}
