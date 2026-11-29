using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    public class SubscriberImportBatch
    {
        public int Id { get; set; }
        public string Batch { get; set; }
        public string Status { get; set; } = "Applied";
        public string SourceSystem { get; set; }
        public string SourceHash { get; set; }
        public int RecordCount { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; }
        public DateTime? AppliedAt { get; set; }
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }
        public ICollection<SubscriberImportRecord> Records { get; set; }
    }

    public class SubscriberImportRecord
    {
        public int Id { get; set; }
        public int BatchId { get; set; }
        public string SourceId { get; set; }
        public string SourceUsername { get; set; }
        public string AppliedUsername { get; set; }
        public int? ClientId { get; set; }
        public int? PlanId { get; set; }
        public int? SubscriptionId { get; set; }

        public bool SourceActive { get; set; }
        public bool SourceStopped { get; set; }
        public bool SourceExpired { get; set; }
        public bool AccessAllowed { get; set; }
        public string Status { get; set; }
        public DateTime? ExpireDate { get; set; }
        public string RawSpeed { get; set; }
        public string NormalizedSpeed { get; set; }
        public string Profile { get; set; }
        public string Category { get; set; }
        public string MaxSimUse { get; set; }
        public bool NoStopAccount { get; set; }

        public decimal LegacyBalance { get; set; }
        public decimal DueAmount { get; set; }
        public string BalanceRaw { get; set; }
        public string DueRaw { get; set; }
        public string Currency { get; set; }
        public string NationalIdRaw { get; set; }
        public string AddressRaw { get; set; }
        public DateTime? ArchivedAt { get; set; }
        public int SourceRow { get; set; }
        public string MatchMethod { get; set; }
        public string SourceMetadataJson { get; set; }
        public string SourceFingerprint { get; set; }

        public bool RadiusCreated { get; set; }
        public string RadiusSnapshotHash { get; set; }
        public string ClientSnapshotHash { get; set; }
        public string SubscriptionSnapshotHash { get; set; }
        public string PlanSnapshotHash { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public SubscriberImportBatch Batch { get; set; }
        public Client Client { get; set; }
        public Plan Plan { get; set; }
        public Subscription Subscription { get; set; }
    }
}
