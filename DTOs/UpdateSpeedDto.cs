using System.ComponentModel.DataAnnotations;

namespace ISPSystem.DTOs
{
    public class UpdateSpeedDto
    {
        [Required(ErrorMessage = "السرعة مطلوبة")]
        public string Speed { get; set; }  // مثال: "10M/10M" أو "20M/5M"
    }
}