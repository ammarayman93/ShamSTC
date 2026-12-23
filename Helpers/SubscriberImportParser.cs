using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ISPSystem.Helpers
{
    public class SubscriberImportDocument
    {
        public int SchemaVersion { get; set; }
        public string Source { get; set; }
        public string ExportedAt { get; set; }
        public int ActiveCount { get; set; }
        public int ArchivedCount { get; set; }
        public int RowCount { get; set; }
        public List<SubscriberImportRow> Clients { get; set; } = new();
        [JsonIgnore] public string SourceHash { get; set; }

        // بلوكُ الصيغَ الجدوليةِ (csv/xlsx) لا يُرجِعُ مستنداً فقط: يُرجِعُ معهُ ما تعذّرَ
        // فهمهُ في الخليةِ وما استُنتجَ غيابهُ. القائمةُ تُقرأُ في التحليلِ لا في القاعدةِ،
        // لذلك `[JsonIgnore]` — ملفُ JSONِ المُصدَّرُ لا يتغيّرُ شكلهُ.
        [JsonIgnore] public List<string> FormatErrors { get; } = new();
        [JsonIgnore] public List<string> DefaultsApplied { get; } = new();
    }

    public class SubscriberImportRow
    {
        public string PortalId { get; set; }
        public string Name { get; set; }
        public string Phone { get; set; }
        public string Category { get; set; }
        public string ExpireDate { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public string Profile { get; set; }
        public string Rate { get; set; }
        public string MaxSimUse { get; set; }
        public decimal DueAmount { get; set; }
        public string Currency { get; set; }
        public bool NoStopAccount { get; set; }
        public bool SourceActive { get; set; }
        public bool SourceStopped { get; set; }
        public bool SourceExpired { get; set; }
        public string Status { get; set; }
        public bool AccessAllowed { get; set; }
        public decimal Balance { get; set; }
        public string BalanceRaw { get; set; }
        public decimal Due { get; set; }
        public string DueRaw { get; set; }
        public string Speed { get; set; }
        public string NationalIdRaw { get; set; }
        public string AddressRaw { get; set; }
        public string ArchivedAt { get; set; }
        public int SourceRow { get; set; }
        public string MatchMethod { get; set; }
        public List<SubscriberSourceObservation> SourceMetadata { get; set; } = new();
    }

    public class SubscriberSourceObservation
    {
        public string Category { get; set; }
        public string Connection { get; set; }
        public string Consumption { get; set; }
        public string Due { get; set; }
        public bool? Enabled { get; set; }
        public string Expiry { get; set; }
        public string Line { get; set; }
        public string Name { get; set; }
        public string Phone { get; set; }
        public string Server { get; set; }
        public string Speed { get; set; }
        public string Traffic { get; set; }
        public string Username { get; set; }
    }

    public static class SubscriberImportParser
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            MaxDepth = 16
        };

        public static SubscriberImportDocument Parse(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ArgumentException("ملف الاستيراد فارغ.");

            try
            {
                using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions
                {
                    MaxDepth = 16,
                    CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false
                });
                if (json.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException("جذر المستند يجب أن يكون كائن JSON.");

                var document = json.RootElement.Deserialize<SubscriberImportDocument>(Options)
                    ?? throw new JsonException("تعذّر قراءة مستند الاستيراد.");
                document.SourceHash = Convert.ToHexString(SHA256.HashData(bytes));
                return document;
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("JSON غير صالح: " + ex.Message, ex);
            }
        }
    }
}
