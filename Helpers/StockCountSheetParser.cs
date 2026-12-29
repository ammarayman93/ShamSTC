using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OfficeOpenXml;

namespace ISPSystem.Helpers
{
    /// <summary>سطرٌ واحدٌ كما كَتَبَهُ العدّادُ: رمزٌ وكمّيَةٌ، ومستودعٌ إنْ سمّاهُ الملفُّ.
    /// لا رقمَ هنا يُختلَعُ عندَ القراءةِ الفاشلةِ، فالخطأُ يُحمَلُ معَ السطرِ ليُعلَنَ.</summary>
    public sealed class StockCountSheetRow
    {
        public int Row { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string WarehouseName { get; set; }
        public decimal Quantity { get; set; }
        public string Error { get; set; }
    }

    /// <summary>ما قُرِئَ من الملفِّ وما رُفِضَ قراءتُهُ: الأوراقُ العالقةُ تُعرَضُ معَ السطورِ
    /// لأنَّ ملفًّا صامتًا أدخلَ مئةَ رفٍّ أسوأُ من ملفٍ رفضَ نفسَهُ بصوتٍ مسموعٍ.</summary>
    public sealed class StockCountSheet
    {
        public List<StockCountSheetRow> Rows { get; } = new List<StockCountSheetRow>();
        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>
    /// قارئُ ورقةِ العدِّ (xlsx / csv / tsv): عمودُ الرمزِ وعمودُ الكمّيَةِ حدٌّ أدنى، والاسمُ
    /// والمستودعُ زيادتُهُما تُقرَأُ ولا تُفتَرَضُ.
    ///
    /// ثلاثُ قواعدَ لا تُنقَضُ:
    /// 1. **لا رقمَ بلا شاهدٍ.** الكمّيَةُ تُقرَأُ من الملفِّ ولا تُجمَعُ معَ رقمٍ آخرَ، ومن تكرَّرَ
    ///    رمزُهُ بقيَ الأولُ وثانيهِ خطأٌ مسمّى، لأنَّ جمعَ سطرينِ رفٌّ واحدٌ ضِعفُ مخزونٍ.
    /// 2. **الثمنُ ليسَ من اختصاصِ الورقةِ.** عمودُ السعرِ يُعلَنُ ويُترَكُ: التكلفةُ تدخلُ من
    ///    سجلِّها بسندٍ ودرجةِ يقينٍ، لا من خليّةٍ في ملفِّ عدٍّ.
    /// 3. **الصفرُ عددٌ صحيحٌ.** رفٌّ خلا يُلغَمُ صفرًا، أمَّا السالبُ فكمّيَةٌ لا تُعَدُّ.
    ///
    /// لا شيءَ هنا يكتبُ في القاعدةِ: المُخرَجُ مسودَةٌ يقرَأُها المحرِّكُ ثمَّ يوقِّعُها بشرٌ.
    /// </summary>
    public static class StockCountSheetParser
    {
        private const int MaxNotes = 40;

        private static readonly string[] CodeAliases =
        {
            "رمز", "الرمز", "كود", "الكود", "رمز المادة", "رقم المادة", "code", "sku", "item", "item code",
        };

        private static readonly string[] QuantityAliases =
        {
            "كمية", "الكمية", "عدد", "العدد", "كم", "الرصيد", "المخزون", "الجرد", "ما عُد", "ما عد",
            "quantity", "qty", "count", "counted", "balance", "stock",
        };

        private static readonly string[] NameAliases =
        {
            "اسم", "الاسم", "المسمى", "الصنف", "وصف", "الوصف", "name", "description", "product",
        };

        private static readonly string[] WarehouseAliases =
        {
            "مستودع", "المستودع", "الرف", "الفرع", "warehouse", "store", "branch", "location",
        };

        private static readonly string[] PriceAliases =
        {
            "سعر", "السعر", "ثمن", "الثمن", "تكلفة", "التكلفة", "سعر الشراء", "سعر البيع",
            "price", "cost", "purchase price", "sell price", "unit cost",
        };

        public static StockCountSheet Parse(string fileName, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ArgumentException("ورقةُ العدِّ فارغةٌ: لا بايتاتٍ تُقرَأُ.");

            var sheet = new StockCountSheet();
            var ext = (Path.GetExtension(fileName ?? "") ?? "").Trim().ToLowerInvariant();
            List<List<string>> grid;
            if (ext == ".xlsx") grid = XlsxGrid(bytes, sheet);
            else if (ext == ".xls")
                throw new ArgumentException("صيغةُ .xls القديمةُ غيرُ مدعومةٍ؛ احفظِ الورقةَ xlsx أو csv.");
            else if (ext is ".csv" or ".tsv" or ".txt") grid = DelimitedGrid(bytes);
            else
                throw new ArgumentException("صيغةُ ورقةِ العدِّ غيرُ مدعومةٍ" +
                    (string.IsNullOrEmpty(ext) ? "" : $": {ext}") +
                    " — المدعومُ xlsx أو csv أو tsv، والعنوانُ في السطرِ الأولِ.");

            if (grid.Count == 0)
                throw new ArgumentException("الملفُ لا يحمِلُ صفَّ عناوينَ فضلًا عن سطورِ العدِّ.");

            var columnOf = MapColumns(grid[0], sheet);
            var missing = new List<string>();
            if (!columnOf.ContainsKey("code")) missing.Add("الرمزُ");
            if (!columnOf.ContainsKey("quantity")) missing.Add("الكمّيَةُ");
            if (missing.Count > 0)
                throw new ArgumentException("أعمدةٌ ناقصةٌ في صفِّ العناوينِ: " + string.Join("، ", missing) +
                    " — لا ورقةَ عدٍّ تُقرَأُ برمزٍ بلا كمّيَةٍ أو بكمّيَةٍ بلا رمزٍ.");

            for (var r = 1; r < grid.Count; r++)
            {
                var cells = grid[r];
                if (cells.All(string.IsNullOrWhiteSpace)) continue;
                sheet.Rows.Add(BuildRow(r + 1, cells, columnOf));
            }

            if (sheet.Rows.Count == 0)
                throw new ArgumentException("الملفُ صفُّ عناوينَ فقط، بلا سطرِ عدٍّ واحدٍ.");
            return sheet;
        }

        /// <summary>عنوانُ المشغّلِ يُسمّى بألفاظِهِ: عربيٌّ ومعربٌ ولاتينيٌّ، والعنوانُ المكرَّرُ
        /// لا يزيحُ الأولَ — الورقةُ لا تُقرَأُ مرّتينِ لتُجمَعَ الكمّيَةُ.</summary>
        private static Dictionary<string, int> MapColumns(List<string> header, StockCountSheet sheet)
        {
            var columnOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < header.Count; c++)
            {
                var label = Cell(header, c);
                if (label == null) continue;
                var field = FieldOf(label);
                if (field == null)
                {
                    // عمودُ ثمنٍ في ملفِّ عدٍّ: قرارٌ لا يُترَكُ للصدفةِ، فيُعلَنُ أنَّ الورقةَ
                    // لا تسألُ عنِ السعرِ وأنَّ سجلَّ التكلفةِ هوَ البابُ.
                    if (Matches(label, PriceAliases))
                        Note(sheet, $"عنوانٌ متجاهَلٌ: «{label}» ثمنٌ، والورقةُ لا تُثَمِّنُ — " +
                            "الثمنُ يدخلُ من سجلِّ التكلفةِ بسندِهِ ودرجةِ يقينِهِ.");
                    continue;
                }
                if (columnOf.ContainsKey(field))
                {
                    Note(sheet, $"عنوانانِ للخانةِ «{field}»: «{Cell(header, columnOf[field])}» يُقرَأُ " +
                        $"و«{label}» متجاهَلٌ — لا جمعَ لرفٍّ واحدٍ من عمودينِ.");
                    continue;
                }
                columnOf[field] = c;
            }
            if (!columnOf.ContainsKey("warehouse"))
                Note(sheet, "لا عمودَ مستودعٍ في الملفِّ: رمزٌ يظهرُ في رفّينِ يُرفَضُ لا يُقسَمُ عليهِ العددُ.");
            return columnOf;
        }

        private static StockCountSheetRow BuildRow(int rowNumber, List<string> cells,
            Dictionary<string, int> columnOf)
        {
            var code = Cell(cells, columnOf["code"]);
            var quantity = Cell(cells, columnOf["quantity"]);
            var row = new StockCountSheetRow
            {
                Row = rowNumber,
                Code = code,
                Name = columnOf.ContainsKey("name") ? Cell(cells, columnOf["name"]) : null,
                WarehouseName = columnOf.ContainsKey("warehouse") ? Cell(cells, columnOf["warehouse"]) : null,
            };

            if (string.IsNullOrEmpty(code)) row.Error = "سطرٌ بلا رمزٍ: لا رفَّ يُنسَبُ إليهِ هذا العددُ";
            else if (quantity == null) row.Error = "لا كمّيَةً مكتوبةً في هذا السطرِ: العددُ لا يُفترَضُ";
            else
            {
                row.Quantity = LedgerImportParser.ParseAmount(quantity, out var unreadable);
                row.Error = unreadable;
            }

            return row;
        }

        private static string FieldOf(string label)
        {
            if (Matches(label, CodeAliases)) return "code";
            if (Matches(label, QuantityAliases)) return "quantity";
            if (Matches(label, NameAliases)) return "name";
            if (Matches(label, WarehouseAliases)) return "warehouse";
            return null;
        }

        private static bool Matches(string label, string[] aliases)
        {
            var text = Normalize(label);
            return text.Length > 0 && aliases.Any(a => Normalize(a) == text);
        }

        /// <summary>التشكيلُ والتطويلُ وحركاتُ الهمزَةِ لا تغيِرُ اسمَ الخانةِ، واللاتينيةُ
        /// تُقرأُ بلا حالةٍ: «الكمّيَةُ» و«الكمية» و«QTY» خانةٌ واحدةٌ.</summary>
        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var text = new string(value.Where(ch => ch < '\u064B' || ch > '\u0652').ToArray());
            return text.Replace("ـ", "").Trim().ToLowerInvariant();
        }

        /// <summary>خليةٌ لا فراغٌ: الفراغُ والعلامةُ الوحيدةُ و«لا شيءَ» سواءٌ، وسيقُ
        /// الصيغةِ يُمحى لأنَّ ملفًّا يُصدَّرُ ثمَّ يُستورَدُ لا يجوزُ أنْ يخسرَ محرفًا.</summary>
        private static string Cell(List<string> cells, int index)
        {
            if (cells == null || index < 0 || index >= cells.Count) return null;
            var text = cells[index]?.Replace('٬', ',').Replace('٫', '.').Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (text.Length > 1 && text[0] == '\'' && text[1] is '=' or '+' or '@' or '-') text = text[1..];
            if (text is "-" or "--" or "—" or "–" || text.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("n/a", StringComparison.OrdinalIgnoreCase)) return null;
            return text;
        }

        private static List<List<string>> DelimitedGrid(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            stream.Position = 0;
            using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false),
                detectEncodingFromByteOrderMarks: true);
            return LedgerImportParser.SplitDelimited(reader.ReadToEnd(), out _);
        }

        private static List<List<string>> XlsxGrid(byte[] bytes, StockCountSheet sheet)
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            var grid = new List<List<string>>();
            using var stream = new MemoryStream(bytes, writable: false);
            using var package = new ExcelPackage(stream);
            var first = package.Workbook.Worksheets.FirstOrDefault();
            if (first?.Dimension == null)
                throw new ArgumentException("ورقةُ Excel لا تحوي بياناتَ تُقرَأُ.");

            // الأعمدةُ من الأولى لا من أولِ عمودٍ فيه بياناتِ: الفهرسُ يجبُ أن يطابقَ صفَّ
            // العناوينِ، وإلا لبسَ كلُّ خانةٍ عنوانَ جارتِها.
            for (var r = first.Dimension.Start.Row; r <= first.Dimension.End.Row; r++)
            {
                var cells = new List<string>(first.Dimension.End.Column);
                for (var c = 1; c <= first.Dimension.End.Column; c++) cells.Add(first.Cells[r, c].Text);
                grid.Add(cells);
            }

            if (package.Workbook.Worksheets.Count > 1)
                Note(sheet, $"ملفُّ Excel يحوي {package.Workbook.Worksheets.Count} أوراقٍ؛ " +
                    $"قُرِئَتِ الورقةُ «{first.Name}» وحدَها.");
            return grid;
        }

        private static void Note(StockCountSheet sheet, string text)
        {
            if (sheet.Notes.Count >= MaxNotes) return;
            sheet.Notes.Add(text);
        }
    }
}
