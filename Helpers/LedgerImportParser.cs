using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using OfficeOpenXml;

namespace ISPSystem.Helpers
{
    /// <summary>سطر واحد من ملف الاستيراد بصيغته المسطّحة: حساب بمبلغ من جهة واحدة.</summary>
    public class LedgerImportRow
    {
        public int RowNumber { get; set; }
        public string Ref { get; set; }
        public string RawDate { get; set; }
        public DateTime? Date { get; set; }
        public string DateError { get; set; }
        public string Description { get; set; }
        public string AccountCode { get; set; }
        public string RawDebit { get; set; }
        public string RawCredit { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public string AmountError { get; set; }
    }

    /// <summary>سطر من ورقة الحسابات: اسم الحساب ونوعه، وكود الوجهة إن differed.</summary>
    public class LedgerImportAccount
    {
        public int RowNumber { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        /// <summary>
        /// كود الوجهة في الدليل الموحّد. ضروري لأن دفاتر ShamTechPOS القديمة قد تكون
        /// مقيّدة على أكواد الشجرة الشرطية (1-1-1) وهي معطّلة في الدليل الجديد.
        /// </summary>
        public string TargetCode { get; set; }

        public string EffectiveCode => string.IsNullOrWhiteSpace(TargetCode) ? Code : TargetCode;
    }

    public class LedgerImportDocument
    {
        public List<LedgerImportRow> Rows { get; } = new();
        public List<string> FormatErrors { get; } = new();
        public int BlankRows { get; set; }
        public List<LedgerImportAccount> Accounts { get; } = new();
        public Dictionary<string, LedgerImportAccount> AccountsByCode { get; } =
            new Dictionary<string, LedgerImportAccount>(StringComparer.Ordinal);

        public void IndexAccounts()
        {
            foreach (var a in Accounts)
            {
                if (!string.IsNullOrWhiteSpace(a.Code)) AccountsByCode.TryAdd(a.Code, a);
                if (!string.IsNullOrWhiteSpace(a.EffectiveCode)) AccountsByCode.TryAdd(a.EffectiveCode, a);
            }
        }

        /// <summary>الكود الذي سيُقيَّد فعلاً بعد تطبيق ورقة الحسابات (إن وُجدت).</summary>
        public string Resolve(string code) =>
            code != null && AccountsByCode.TryGetValue(code, out var spec) ? spec.EffectiveCode : code;
    }

    /// <summary>أسماء الأعمدة المقبولة بالإنجليزية وبالعربية.</summary>
    public static class LedgerImportColumns
    {
        private static string Norm(string s) =>
            new string((s ?? "").Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-' && c != '‎' && c != '‏').ToArray())
                .Trim().ToLowerInvariant();

        public static readonly string[] Ref = { "ref", "reference", "referencenumber", "مرجع", "المرجع", "رقمالقيد", "رقمالسند", "السند" };
        public static readonly string[] Date = { "date", "entrydate", "voucherdate", "تاريخ", "التاريخ", "تاريخالقيد" };
        public static readonly string[] Description = { "description", "memo", "notes", "بيان", "البيان", "وصف", "الوصف", "ملاحظات", "شرح" };
        public static readonly string[] Account = { "account", "accountcode", "code", "حساب", "الحساب", "كودالحساب", "الكود", "رقمالحساب" };
        public static readonly string[] Debit = { "debit", "debitamount", "مدين", "المدين", "مبلغمدين" };
        public static readonly string[] Credit = { "credit", "creditamount", "دائن", "الدائن", "مبلغدائن" };
        public static readonly string[] Name = { "name", "accountname", "اسم", "الاسم", "اسمالحساب", "عنوان" };
        public static readonly string[] Type = { "type", "nature", "classification", "النوع", "نوع", "تصنيف" };
        public static readonly string[] Target = { "newcode", "targetcode", "target", "كودجديد", "الكودالجديد", "الى", "الوجهة" };

        public static bool Is(string header, string[] aliases) => aliases.Contains(Norm(header));
    }

    /// <summary>
    /// يحوّل CSV/TSV أو XLSX أو JSON إلى مستند استيراد مسطّح دون أي لمس للقاعدة.
    /// لا يعتمد على مكتبة CSV: الصفوف المدخلة تُقبل محجوزة بعلامات اقتباس وفواصل داخل النص.
    /// </summary>
    public static class LedgerImportParser
    {
        private static readonly string[] DateFormats =
        {
            "yyyy-MM-dd", "yyyy/M/d", "yyyy-M-d", "d/M/yyyy", "d-M-yyyy", "dd/MM/yyyy", "M/d/yyyy", "yyyyMMdd"
        };

        static LedgerImportParser()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        }

        public static LedgerImportDocument Parse(string fileName, Stream content)
        {
            var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
            var doc = new LedgerImportDocument();

            if (ext == ".xlsx") ParseXlsx(content, doc);
            else if (ext == ".json") ParseJson(content, doc);
            else if (ext == ".xls") doc.FormatErrors.Add("صيغة .xls القديمة غير مدعومة — احفظ الملف كـ .xlsx أو CSV.");
            else ParseDelimited(content, doc);

            return doc;
        }

        // ============================ CSV / TSV ============================

        public static List<List<string>> SplitDelimited(string text, out char delimiter)
        {
            // رائز المؤنِّف: أول سطر يقرأ وحده لعدّ الفواصل، ثم يُعاد تحليله داخل
            // آلة الحالة أسفله — الاستهانه هنا كان يترك السطر الأول (رؤوس الأعمدة)
            // خارج rows فتُقرأ صفرة فارغة على أنها الترويسة.
            int sniff = 0;
            while (sniff < text.Length && text[sniff] != '\n') sniff++;
            string firstLine = text.Substring(0, Math.Min(sniff, text.Length));

            delimiter = new[] { ',', ';', '\t' }
                .OrderByDescending(d => CountIn(firstLine, d))
                .First();

            var rows = new List<List<string>>();
            var current = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            int i = 0;

            while (i < text.Length)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(c);
                }
                else if (c == '"') inQuotes = true;
                else if (c == delimiter) { current.Add(field.ToString()); field.Clear(); }
                else if (c == '\r') { /* handled with \n */ }
                else if (c == '\n') { current.Add(field.ToString()); field.Clear(); rows.Add(current); current = new List<string>(); }
                else field.Append(c);
                i++;
            }
            if (field.Length > 0 || current.Count > 0) { current.Add(field.ToString()); rows.Add(current); }
            return rows;
        }

        private static int CountIn(string s, char c) => s.Count(x => x == c);

        private static void ParseDelimited(Stream content, LedgerImportDocument doc)
        {
            string text = ReadAll(content);
            var rows = SplitDelimited(text, out var delimiter);
            if (rows.Count == 0) { doc.FormatErrors.Add("الملف فارغ."); return; }

            var header = rows[0];
            int colRef = Find(header, LedgerImportColumns.Ref);
            int colDate = Find(header, LedgerImportColumns.Date);
            int colDesc = Find(header, LedgerImportColumns.Description);
            int colAccount = Find(header, LedgerImportColumns.Account);
            int colDebit = Find(header, LedgerImportColumns.Debit);
            int colCredit = Find(header, LedgerImportColumns.Credit);

            var missing = new List<string>();
            if (colRef < 0) missing.Add("المرجع (ref)");
            if (colDate < 0) missing.Add("التاريخ (date)");
            if (colAccount < 0) missing.Add("الحساب (account)");
            if (colDebit < 0) missing.Add("مدين (debit)");
            if (colCredit < 0) missing.Add("دائن (credit)");
            if (missing.Count > 0)
            {
                doc.FormatErrors.Add("أعمدة ناقصة في السطر الأول: " + string.Join("، ", missing) +
                    " — الأعمدة المقبولة: ref, date, description, account, debit, credit.");
                return;
            }

            for (int r = 1; r < rows.Count; r++)
            {
                var cells = rows[r];
                if (cells.All(c => string.IsNullOrWhiteSpace(c))) { doc.BlankRows++; continue; }
                doc.Rows.Add(BuildRow(r + 1,
                    At(cells, colRef), At(cells, colDate), At(cells, colDesc),
                    At(cells, colAccount), At(cells, colDebit), At(cells, colCredit)));
            }
        }

        private static string At(List<string> cells, int index) =>
            index >= 0 && index < cells.Count ? cells[index] : null;

        private static int Find(List<string> header, string[] aliases)
        {
            for (int i = 0; i < header.Count; i++)
                if (LedgerImportColumns.Is(header[i], aliases)) return i;
            return -1;
        }

        // ============================ XLSX ============================

        private static void ParseXlsx(Stream content, LedgerImportDocument doc)
        {
            using var package = new ExcelPackage(content);
            var sheet = package.Workbook.Worksheets.FirstOrDefault(w =>
                            LedgerImportColumns.Is(w.Name, LedgerImportColumns.Ref))
                        ?? package.Workbook.Worksheets[0];
            if (sheet?.Dimension == null) { doc.FormatErrors.Add("لا توجد بيانات في ملف Excel."); return; }

            int cols = sheet.Dimension.End.Column;
            var header = new List<string>();
            for (int c = 1; c <= cols; c++) header.Add(sheet.Cells[1, c].Text);

            int colRef = Find(header, LedgerImportColumns.Ref);
            int colDate = Find(header, LedgerImportColumns.Date);
            int colDesc = Find(header, LedgerImportColumns.Description);
            int colAccount = Find(header, LedgerImportColumns.Account);
            int colDebit = Find(header, LedgerImportColumns.Debit);
            int colCredit = Find(header, LedgerImportColumns.Credit);

            if (colRef < 0 || colDate < 0 || colAccount < 0 || colDebit < 0 || colCredit < 0)
            {
                doc.FormatErrors.Add("ورقة \"" + sheet.Name + "\" لا تحوي أعمدة ref/date/account/debit/credit في صف العناوين.");
                return;
            }

            for (int r = 2; r <= sheet.Dimension.End.Row; r++)
            {
                // Find تُرجع فهرساً صفرياً (كما في CSV) وEPPlus تعدّ من واحد:
                // بلا هذه الإزاحة يُقرأ كل عمود في موضع جاره وتضيع الأكواد.
                string Raw(int idx) => idx >= 0 ? sheet.Cells[r, idx + 1].Text : null;
                if (string.IsNullOrWhiteSpace(Raw(colRef)) && string.IsNullOrWhiteSpace(Raw(colAccount))
                    && string.IsNullOrWhiteSpace(Raw(colDebit)) && string.IsNullOrWhiteSpace(Raw(colCredit)))
                { doc.BlankRows++; continue; }

                // التاريخ قد يكون خلية تاريخ فعلية لا نصاً: تُقرأ قيمتها الخام قبل التنسيق.
                object dateValue = colDate >= 0 ? sheet.Cells[r, colDate + 1].Value : null;
                string dateText = dateValue is DateTime ? ((DateTime)dateValue).ToString("yyyy-MM-dd") : Raw(colDate);

                doc.Rows.Add(BuildRow(r, Raw(colRef), dateText, Raw(colDesc), Raw(colAccount), Raw(colDebit), Raw(colCredit)));
            }
        }

        // ============================ JSON ============================

        private static void ParseJson(Stream content, LedgerImportDocument doc)
        {
            JsonElement root;
            try
            {
                root = JsonDocument.Parse(ReadAll(content)).RootElement;
            }
            catch (JsonException ex)
            {
                doc.FormatErrors.Add("JSON غير صالح: " + ex.Message);
                return;
            }

            if (root.ValueKind != JsonValueKind.Array)
            {
                doc.FormatErrors.Add("ملف JSON يجب أن يكون مصفوفة سطور، كل سطر فيه ref/date/account/debit/credit.");
                return;
            }

            int n = 0;
            foreach (var item in root.EnumerateArray())
            {
                n++;
                if (item.ValueKind != JsonValueKind.Object) { doc.BlankRows++; continue; }
                doc.Rows.Add(BuildRow(n,
                    Str(item, LedgerImportColumns.Ref), Str(item, LedgerImportColumns.Date),
                    Str(item, LedgerImportColumns.Description), Str(item, LedgerImportColumns.Account),
                    Str(item, LedgerImportColumns.Debit), Str(item, LedgerImportColumns.Credit)));
            }
        }

        private static string Str(JsonElement item, string[] aliases)
        {
            foreach (var p in item.EnumerateObject())
            {
                if (!LedgerImportColumns.Is(p.Name, aliases)) continue;
                return p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number => p.Value.GetRawText(),
                    JsonValueKind.Null => null,
                    _ => p.Value.ToString()
                };
            }
            return null;
        }

        // ============================ ورقة الحسابات ============================

        /// <summary>
        /// يقرأ ملف/ورقة دليل الحسابات (code, name, type, newcode). تُستخدم هذه الورقة لتسمية
        /// الحسابات الناقصة تسمية صحيحة بدل الكود، ولإعادة توجيه أكواد الشجرة القديمة إلى الدليل الموحّد.
        /// </summary>
        public static List<LedgerImportAccount> ParseAccounts(string fileName, Stream content)
        {
            var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
            if (ext == ".xlsx") return AccountsFromXlsx(content);
            if (ext == ".json") return AccountsFromJson(content);
            return AccountsFromDelimited(content);
        }

        private static List<LedgerImportAccount> AccountsFromDelimited(Stream content)
        {
            var list = new List<LedgerImportAccount>();
            var rows = SplitDelimited(ReadAll(content), out _);
            if (rows.Count < 2) return list;

            var header = rows[0];
            int cCode = Find(header, LedgerImportColumns.Account);
            int cName = Find(header, LedgerImportColumns.Name);
            int cType = Find(header, LedgerImportColumns.Type);
            int cTarget = Find(header, LedgerImportColumns.Target);
            if (cCode < 0) return list;

            for (int r = 1; r < rows.Count; r++)
            {
                var account = BuildAccount(r + 1, At(rows[r], cCode), At(rows[r], cName),
                    At(rows[r], cType), At(rows[r], cTarget));
                if (account != null) list.Add(account);
            }
            return list;
        }

        private static List<LedgerImportAccount> AccountsFromXlsx(Stream content)
        {
            var list = new List<LedgerImportAccount>();
            using var package = new ExcelPackage(content);
            foreach (var sheet in package.Workbook.Worksheets)
            {
                if (sheet.Dimension == null) continue;
                var header = new List<string>();
                for (int c = 1; c <= sheet.Dimension.End.Column; c++) header.Add(sheet.Cells[1, c].Text);

                int cCode = Find(header, LedgerImportColumns.Account);
                int cName = Find(header, LedgerImportColumns.Name);
                int cType = Find(header, LedgerImportColumns.Type);
                int cTarget = Find(header, LedgerImportColumns.Target);
                if (cCode < 0 || cName < 0) continue;   // ليست ورقة حسابات

                for (int r = 2; r <= sheet.Dimension.End.Row; r++)
                {
                    string Raw(int idx) => idx >= 0 ? sheet.Cells[r, idx + 1].Text : null;
                    var account = BuildAccount(r, Raw(cCode), Raw(cName), Raw(cType), Raw(cTarget));
                    if (account != null) list.Add(account);
                }
            }
            return list;
        }

        private static List<LedgerImportAccount> AccountsFromJson(Stream content)
        {
            var list = new List<LedgerImportAccount>();
            JsonElement root;
            try { root = JsonDocument.Parse(ReadAll(content)).RootElement; }
            catch (JsonException) { return list; }
            if (root.ValueKind != JsonValueKind.Array) return list;

            int n = 0;
            foreach (var item in root.EnumerateArray())
            {
                n++;
                if (item.ValueKind != JsonValueKind.Object) continue;
                var account = BuildAccount(n,
                    Str(item, LedgerImportColumns.Account), Str(item, LedgerImportColumns.Name),
                    Str(item, LedgerImportColumns.Type), Str(item, LedgerImportColumns.Target));
                if (account != null) list.Add(account);
            }
            return list;
        }

        private static LedgerImportAccount BuildAccount(int rowNumber, string code, string name,
            string type, string target)
        {
            code = Clean(code);
            if (string.IsNullOrWhiteSpace(code)) return null;
            return new LedgerImportAccount
            {
                RowNumber = rowNumber,
                Code = code,
                Name = Clean(name),
                Type = NormalizeType(Clean(type)),
                TargetCode = Clean(target)
            };
        }

        private static readonly Dictionary<string, string> TypeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["asset"] = "Asset", ["assets"] = "Asset", ["أصل"] = "Asset", ["اصول"] = "Asset", ["الأصول"] = "Asset",
            ["liability"] = "Liability", ["liabilities"] = "Liability", ["خصم"] = "Liability",
            ["خصوم"] = "Liability", ["الخصوم"] = "Liability",
            ["equity"] = "Equity", ["حقوق"] = "Equity", ["حقوق ملكية"] = "Equity",
            ["revenue"] = "Revenue", ["income"] = "Revenue", ["إيراد"] = "Revenue", ["ايراد"] = "Revenue",
            ["إيرادات"] = "Revenue", ["يرادات"] = "Revenue",
            ["cost"] = "Cost", ["تكلفة"] = "Cost", ["التكلفة"] = "Cost",
            ["expense"] = "Expense", ["expenses"] = "Expense", ["مصروف"] = "Expense",
            ["مصاريف"] = "Expense", ["مصروفات"] = "Expense",
        };

        /// <summary>يقبل النوع بالإنجليزية أو بالعربية كما تصدره التقارير، ويرجع null إن لم يُعرف.</summary>
        private static string NormalizeType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            return TypeMap.TryGetValue(type.Trim(), out var mapped) ? mapped : null;
        }

        // ============================ مشترك ============================

        private static LedgerImportRow BuildRow(int rowNumber, string refText, string dateText,
            string description, string account, string debitText, string creditText)
        {
            var row = new LedgerImportRow
            {
                RowNumber = rowNumber,
                Ref = Clean(refText),
                RawDate = Clean(dateText),
                Description = Clean(description),
                AccountCode = Clean(account),
                RawDebit = Clean(debitText),
                RawCredit = Clean(creditText)
            };

            row.Date = ParseDate(row.RawDate, out var dateError);
            row.DateError = dateError;
            row.Debit = ParseAmount(row.RawDebit, out var debitError);
            row.Credit = ParseAmount(row.RawCredit, out var creditError);

            var errors = new List<string>();
            if (debitError != null) errors.Add("مدين: " + debitError);
            if (creditError != null) errors.Add("دائن: " + creditError);
            if (errors.Count > 0) row.AmountError = string.Join(" | ", errors);
            return row;
        }

        /// <summary>يزيل علامات الاتجاه الخفية التي تلتصق بالنصوص العربية المنسوخة من Excel.</summary>
        private static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (c == '‎' || c == '‏' || c == '‪' || c == '‫' || c == '‬' || c == '­' || c == '\0') continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        public static DateTime? ParseDate(string text, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text)) { error = "لا تاريخ"; return null; }
            if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out var exact)) return exact.Date;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var loose))
                return loose.Date;
            error = "تاريخ غير مفهوم: " + text;
            return null;
        }

        /// <summary>
        /// يفصل الآلاف بمسافة أو فاصلة (كما يصدّرها Excel بالعربية) ويُرجع السالب بالعلامة أو بالقوسين.
        /// الأرقام العربية-الهندية (٠-٩) تُحوَّل لأن نسخ خلية إلى ملف قد يحملها.
        /// </summary>
        public static decimal ParseAmount(string text, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text)) return 0m;

            var s = text.Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3")
                        .Replace("٤", "4").Replace("٥", "5").Replace("٦", "6").Replace("٧", "7")
                        .Replace("٨", "8").Replace("٩", "9")
                        .Replace("،", ",").Replace(" ", "").Replace(" ", "").Trim();

            bool negative = false;
            if (s.StartsWith("(") && s.EndsWith(")") && s.Length > 2) { negative = true; s = s.Substring(1, s.Length - 2); }

            // الفاصلة قد تكون عشرية (1.500,25) أو فاصلة آلاف (1,500.25): تُحذف كلها ما لم تكن واحدة فقط.
            if (s.IndexOf(',') >= 0 && s.IndexOf('.') < 0 && (s.Length - s.Replace(",", "").Length) == 1
                && s.Split(',')[1].Length != 3)
                s = s.Replace(',', '.');
            else s = s.Replace(",", "");
            if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var value))
            {
                error = "رقم غير مفهوم: " + text;
                return 0m;
            }
            return negative ? -value : value;
        }

        private static string ReadAll(Stream content)
        {
            content.Position = 0;
            using var reader = new StreamReader(content, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
    }
}
