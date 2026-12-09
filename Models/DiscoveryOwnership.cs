using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    public class DiscoveryOwnership
    {
        public int Id { get; set; }
        [Required, MaxLength(16)]
        public string Kind { get; set; }
        [Required, MaxLength(96)]
        public string Identity { get; set; }
        public int? TargetId { get; set; }
        public bool TargetIsTo { get; set; }
        public int? TowerSiteId { get; set; }
        [MaxLength(17)]
        public string MacAddress { get; set; }
        [MaxLength(45)]
        public string ObservedIp { get; set; }
        public bool IsManual { get; set; }
        public bool IsSuppressed { get; set; }
    }
}
