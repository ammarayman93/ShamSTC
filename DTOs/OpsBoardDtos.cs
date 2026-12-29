using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// عقود نقل «غرفة العمليات — اليوم». إسقاط صريح بلا كيانات EF: لا مراجع دوّارة،
    /// ولا أرقام وطنية ولا كلمات مرور — الشاشة تعرض ما يحتاجه العمل فقط.
    /// </summary>
    public class OpsVisitDto
    {
        public int Id { get; set; }
        public string RequestNumber { get; set; }
        public string Status { get; set; }
        public string ClientName { get; set; }
        public string ContactName { get; set; }
        public string Phone { get; set; }
        public string Address { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public int? AssignedTo { get; set; }
        public string AssignedName { get; set; }
        public DateTime CreatedAt { get; set; }

        /// <summary>ساعات تأخّر الموعد عن الآن (سالب = لم يحن بعد).</summary>
        public double OverdueHours { get; set; }
        public bool IsToday { get; set; }
    }

    public class OpsTicketDto
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public string Status { get; set; }
        public string Priority { get; set; }
        public string Category { get; set; }
        public string ClientName { get; set; }
        public int? AssignedTo { get; set; }
        public string AssignedName { get; set; }
        public DateTime CreatedAt { get; set; }
        public double AgeHours { get; set; }
        public bool Unassigned { get; set; }
    }

    public class OpsWorkloadDto
    {
        public int UserId { get; set; }
        public string Name { get; set; }
        public int VisitsToday { get; set; }
        public int VisitsOpen { get; set; }
        public int VisitsDoneToday { get; set; }
        public int TicketsOpen { get; set; }
    }

    public class OpsTowerDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Code { get; set; }
        public string Status { get; set; }
        public int RoutersOnline { get; set; }
        public int RouterCount { get; set; }
        public int ApsOnline { get; set; }
        public int ApCount { get; set; }
        public int LinksDown { get; set; }
        public int WeakSignals { get; set; }
        public int OpenTickets { get; set; }
        public bool StaleTelemetry { get; set; }
    }

    public class OpsPoolDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Subnet { get; set; }
        public string TowerName { get; set; }
        public int Usable { get; set; }
        public int Assigned { get; set; }
        public double UsedPercent { get; set; }
    }

    public class OpsExpiringDto
    {
        public int ClientId { get; set; }
        public string ClientName { get; set; }
        public string Phone { get; set; }
        public string PlanName { get; set; }
        public DateTime EndDate { get; set; }
        public int DaysLeft { get; set; }
    }

    public class OpsStockDto
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public string Code { get; set; }
        public decimal Quantity { get; set; }
        public string Unit { get; set; }
    }

    public class OpsCountersDto
    {
        public int VisitsToday { get; set; }
        public int VisitsOverdue { get; set; }
        public int VisitsUnassigned { get; set; }
        public int TicketsWaiting { get; set; }
        public int TicketsUrgent { get; set; }
        public int TicketsUnassigned { get; set; }
        public int TowersAttn { get; set; }
        public int PoolsNearFull { get; set; }
        public int SubsExpiringToday { get; set; }
        public int SubsExpired { get; set; }
        public int LowStock { get; set; }
        public decimal CollectedToday { get; set; }
        public decimal OverdueAmount { get; set; }
        public int OverdueInvoices { get; set; }
    }

    public class OpsBoardDto
    {
        public DateTime GeneratedAt { get; set; }
        public bool MineOnly { get; set; }
        public int? StaffId { get; set; }
        public OpsCountersDto Counters { get; set; }
        public List<OpsVisitDto> VisitsToday { get; set; } = new();
        public List<OpsVisitDto> VisitsOverdue { get; set; } = new();
        public List<OpsTicketDto> TicketsWaiting { get; set; } = new();
        public List<OpsWorkloadDto> Workload { get; set; } = new();
        public List<OpsTowerDto> TowersAttention { get; set; } = new();
        public List<OpsPoolDto> PoolsNearFull { get; set; } = new();
        public List<OpsExpiringDto> ExpiringSoon { get; set; } = new();
        public List<OpsStockDto> LowStock { get; set; } = new();
    }
}
