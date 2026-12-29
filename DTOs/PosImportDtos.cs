using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace ISPSystem.DTOs
{
    /// <summary>سطر واحد من جدول Products كما قرئ من ملف ShamTechPOS.</summary>
    public class PosImportRow
    {
        public int Row { get; set; }
        public string Name { get; set; }
        public string Barcode { get; set; }
        public decimal Cost { get; set; }
        public decimal Price { get; set; }
        public decimal Stock { get; set; }
        public int? MinAlert { get; set; }
        public string Description { get; set; }

        /// <summary>create | update | skip — يقرّره Classify، وهو ما تعرضه المعاينة.</summary>
        public string Action { get; set; }
        public string Reason { get; set; }

        public int? MatchedId { get; set; }
        public decimal? OldStock { get; set; }
        public decimal? OldPrice { get; set; }

        public int ImageBytes { get; set; }
        public string ImageNote { get; set; }

        [JsonIgnore] public string PosId { get; set; }
        [JsonIgnore] public string ImageType { get; set; }
        [JsonIgnore] public bool WantImage { get; set; }

        /// <summary>data URL جاهز للتخزين في Products.Image. لا يخرج في JSON إطلاقاً.</summary>
        [JsonIgnore] public string ImageData { get; set; }
    }

    public class PosImportResult
    {
        public bool Ok { get; set; } = true;
        public string Error { get; set; }
        public string SourceName { get; set; }

        public bool Applied { get; set; }
        public bool WalMode { get; set; }
        public bool HasDescriptionColumn { get; set; }
        public bool HasImagesTable { get; set; }

        public int Total { get; set; }
        public int WillCreate { get; set; }
        public int WillUpdate { get; set; }
        public int Skipped { get; set; }
        public int Created { get; set; }
        public int Updated { get; set; }
        public int ImagesFound { get; set; }
        public int ImagesWritten { get; set; }

        /// <summary>أسماء مكررة في قاعدة المنصة، لذا حُذف التطابق بالاسم عنها احتياطاً.</summary>
        public int AmbiguousNames { get; set; }

        /// <summary>
        /// قيم نصية في الأعمدة الرقمية لم تُقرأ بمحايد ولا بعربية مُطبَّعة. تُعرض عددًا
        /// لأن البديل الصامت هو صفق الاستيراد بأسعار صفر.
        /// </summary>
        public int UnparsedNumbers { get; set; }

        /// <summary>مواد ستُنقل وبلا سعر بيع — تُبلَّغ قبل الحفظ، فهي تظهر هكذا في المتجر.</summary>
        public int Unpriced { get; set; }

        public List<string> Warnings { get; } = new List<string>();

        internal List<PosImportRow> PosRows { get; } = new List<PosImportRow>();

        public const int MaxRowsInResponse = 500;

        public List<PosImportRow> Rows => PosRows.Take(MaxRowsInResponse).ToList();
        public bool RowsTruncated => PosRows.Count > MaxRowsInResponse;

        public PosImportResult Fail(string message)
        {
            Ok = false;
            Error = message;
            return this;
        }
    }
}
