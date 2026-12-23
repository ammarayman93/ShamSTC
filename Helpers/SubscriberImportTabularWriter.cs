using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OfficeOpenXml;
using OfficeOpenXml.Style;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// كاتبُ CSV/XLSX لصيغةِ الاستيرادِ نفسِها: رأسٌ واحدٌ ثمَّ صفوفُ بياناتٍ لا غير.
    ///
    /// لماذا أعمدةٌ لاتينيةٌ في منتجٍ عربيٍّ بالكامل؟ لأنَّ هذه الخاناتِ أسماءُ عقدٍ لا
    /// عناوينُ عرضٍ: <c>SubscriberImportTabularParser</c> يقرأُ «نشط» فيُخلطُ بينَ الاسمِ
    /// والحالة، أمَّا <c>sourceActive</c> فلا يتوهَّمُ شيئاً. الملفُّ المُصدَّرُ يجبُ أن
    /// يعودَ إلى المستوردِ بلا ترجمةٍ وسيطةٍ، والقالبُ الذي يُنزِّلُهُ الموظّفُ هو القطعةُ
    /// نفسُها القادرةُ على القراءةِ — لا نسخةٌ جميلةٌ منه لا تُقرأ.
    ///
    /// لا ملاحظاتِ داخلَ الملفِ ولا ورقةَ «ملخّص»: السطرُ الثاني في ملفٍ جدوليٍّ صفُّ
    /// بياناتٍ، وأيُّ سطرٍ وصفيٍّ يُقرَأُ مشترِكاً أو يُفسِدُ عدَّ الصفوف. كلُّ ما يحتاجُ
    /// القارئُ معرفتَهُ يقولهُ ردُّ الـAPI والصفحة، لا الورقة.
    /// </summary>
    public static class SubscriberImportTabularWriter
    {
        public const string CsvContentType = "text/csv; charset=utf-8";
        public const string XlsxContentType =
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        /// <summary>رؤوسٌ كلُّها أسماءُ خاناتٍ يعرفُها المحلّلُ؛ لا عمودٌ يُكتَبُ لا يُقرَأ.</summary>
        public static readonly string[] Headers =
        {
            "portalId", "username", "name", "phone", "password", "rate", "expireDate", "status",
            "sourceActive", "sourceStopped", "sourceExpired", "accessAllowed", "balance", "dueAmount",
            "currency", "nationalId", "address", "category", "profile", "maxSimUse", "noStopAccount",
            "archivedAt", "matchMethod", "sourceRow",
        };

        // رقمانِ لا نصّانِ في الورقةِ فقط: من يفتحُ الملفَ يجمعُ ويقارنُ، والرقمُ المكتوبُ
        // نصاً يُفرِغُ الجدولَ المحوريَّ بصمتٍ.
        private static readonly HashSet<string> MoneyColumns =
            new(StringComparer.OrdinalIgnoreCase) { "balance", "dueAmount" };

        static SubscriberImportTabularWriter()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        }

        /// <summary>صفُّ القالبِ: قيمةٌ في كلِّ خانةٍ تُرى بالعين، لا أسطرُ شرحٍ تُقرَأُ بياناتٍ.</summary>
        public static SubscriberImportRow TemplateRow() => new()
        {
            PortalId = "sample-001",
            Username = "sample.user",
            Name = "عميل نموذجي",
            Phone = "0900000000",
            Password = "change-this-password",
            Rate = "4M/4M",
            ExpireDate = "2027-12-31 00:00:00",
            Status = "Active",
            SourceActive = true,
            SourceStopped = false,
            SourceExpired = false,
            AccessAllowed = true,
            Balance = 0m,
            DueAmount = 0m,
            Currency = "SYP",
            NationalIdRaw = "0000000000000",
            AddressRaw = "عربين — شارع البريد",
            Category = "منزلي",
            Profile = "default",
            MaxSimUse = "1",
            NoStopAccount = false,
            MatchMethod = "template",
            SourceRow = 2,
        };

        /// <summary>
        /// بلا BOMٍ يفتحُ Excelُ العربيَّ cp1256 فتتحولُ الأسماءُ إلى صناديقَ، ويُنزَّلُ
        /// ملفٌّ تالِفٌ على أنهُ سليمٌ لأنَّ قارئَ المتصفحِ لا يشكو.
        /// </summary>
        public static byte[] Csv(IReadOnlyList<SubscriberImportRow> rows)
        {
            var text = new StringBuilder();
            text.Append(string.Join(",", Headers.Select(Escape))).Append("\r\n");
            foreach (var row in rows ?? Array.Empty<SubscriberImportRow>())
                text.Append(string.Join(",", Cells(row).Select(Escape))).Append("\r\n");
            return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text.ToString())).ToArray();
        }

        public static byte[] Xlsx(IReadOnlyList<SubscriberImportRow> rows, string sheetName = "Clients")
        {
            using var package = new ExcelPackage();
            var sheet = package.Workbook.Worksheets.Add(
                string.IsNullOrWhiteSpace(sheetName) ? "Clients" : sheetName.Trim());
            sheet.View.RightToLeft = true;

            for (var c = 0; c < Headers.Length; c++) sheet.Cells[1, c + 1].Value = Headers[c];
            var header = sheet.Cells[1, 1, 1, Headers.Length];
            header.Style.Font.Bold = true;
            header.Style.VerticalAlignment = ExcelVerticalAlignment.Center;
            header.AutoFilter = true;

            var list = rows ?? Array.Empty<SubscriberImportRow>();
            for (var r = 0; r < list.Count; r++)
            {
                var values = Cells(list[r]);
                for (var c = 0; c < values.Count; c++)
                {
                    var cell = sheet.Cells[r + 2, c + 1];
                    if (MoneyColumns.Contains(Headers[c]) &&
                        decimal.TryParse(values[c], NumberStyles.Number, CultureInfo.InvariantCulture, out var money))
                    {
                        cell.Value = money;
                        cell.Style.Numberformat.Format = "0.00";
                    }
                    else cell.Value = Neutralize(values[c]);
                }
            }

            sheet.Cells[1, 1, Math.Max(2, list.Count + 2), Headers.Length].AutoFitColumns();
            return package.GetAsByteArray();
        }

        private static List<string> Cells(SubscriberImportRow row) => new()
        {
            row.PortalId, row.Username, row.Name, row.Phone, row.Password ?? "", row.Rate,
            row.ExpireDate, row.Status,
            Flag(row.SourceActive), Flag(row.SourceStopped), Flag(row.SourceExpired), Flag(row.AccessAllowed),
            Inv(row.Balance), Inv(row.DueAmount), row.Currency, row.NationalIdRaw, row.AddressRaw,
            row.Category, row.Profile, row.MaxSimUse, Flag(row.NoStopAccount), row.ArchivedAt,
            row.MatchMethod, row.SourceRow > 0 ? row.SourceRow.ToString(CultureInfo.InvariantCulture) : ""
        };

        // «نعم/لا» لا true/false: الموظّفُ يحرّرُ العمودَ بيدِهِ، والخطأُ فيهِ قطعٌ على الهواءِ
        // أو تركٌ له، فالمفردةُ العربيةُ أقلُّ غموضاً عليهِ من t و 1 و x.
        private static string Flag(bool value) => value ? "نعم" : "لا";

        private static string Inv(decimal value) =>
            value == 0m ? "0" : value.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>
        /// واقتباسٌ مضاعَفٌ عندَ الحاجةِ، وسيقٌ مُحايدٌ لكلِّ قيمةٍ تبدأُ بعلامةِ معادلةٍ:
        /// ملفٌّ يُفتَحُ في Excel ويُرسَلُ بالبريدِ لا يجبُ أن يكونَ خليّةً تُنفَّذ، وEPPlusُ
        /// نفسُهُ يحوّلُ السلسلةَ البادئةَ بـ«=» إلى صيغةٍ لا نصٍّ. السيقُ زوجٌ لا زينةٌ —
        /// <c>SubscriberImportTabularParser</c> يسلخُهُ عندَ الرجوعِ، فلا يضيعُ حرفٌ من اسمِ
        /// مستخدمٍ بينَ التصديرِ والاستيراد.
        /// </summary>
        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var body = Neutralize(value);
            bool needsQuotes = body.Any(c => c is ',' or '"' or '\n' or '\r') || body != body.Trim();
            return needsQuotes ? "\"" + body.Replace("\"", "\"\"") + "\"" : body;
        }

        private static string Neutralize(string value) => IsFormulaLead(value) ? "'" + value : value;

        // رقمٌ بعدَ الشرطةِ سالبةٌ لا معادلةٌ، فـ«-1500» رصيدٌ يُحمَلُ بلا تحذير.
        private static bool IsFormulaLead(string s) => !string.IsNullOrEmpty(s) &&
            (s[0] is '=' or '+' or '@' || (s[0] == '-' && s.Length > 1 && !char.IsDigit(s[1])));
    }
}
