using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ISPSystem.Helpers;
using OfficeOpenXml;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// ملفُّ المشتركةٍ الذي يأتي من البريدِ لا من المصدّرِ: رؤوسٌ عربيةٌ، ومؤنِّفٌ شبهُ،
/// وحشوٌ ألفيٌّ في الرصيدِ، و«نشط» مكانَ Active. ما يقرؤُهُ الموظّفُ عينَهُ يجبُ أن
/// يقرَأَهُ المستوردُ، وما يقرؤُهُ المستوردُ يجبُ أن لا يُختلَعَ حينَ يجهلُهُ.
///
/// لذلك تُمثَّنُ هنا البايتاتُ لا الدوالُ: تُبنى الملفاتُ كما تخرجُ من Excel ثمَّ تُقرأُ
/// وتُفتَّشُ خليّةً خليّة. ولا قاعدةَ ولا خادمَ في أيِّ رحلةٍ هنا — الخطَرُ في هذه الجولةِ
/// قراءةُ رقمٍ خطأً، لا كتابةُ سطرٍ خطأً.
///
/// القاعدتانِ اللتانِ يحميهما هذا الملفُ:
/// 1. **لا تصحيحَ صامتٍ.** جهلُ الخليةِ خطأٌ معلَنٌ بسطرِهِ (<c>FormatErrors</c>)، أمَّا ما
///    استُنتجَ من غيابِ عمودٍ فمعلَنٌ تحذيراً (<c>DefaultsApplied</c>) لا مُمرَّرٌ بخفاءٍ.
/// 2. **الرحلةُ ذهابٌ وإياب.** ما تكتبُهُ اللوحةُ يقرؤُهُ المستوردُ حرفيّاً، بمن فيه اسمُ
///    مستخدمٍ يبدأُ بعلامةِ معادلةٍ — لأنَّ نصفَ مشتركٍ يعودُ ناقصَ محرفٍ كارثةٌ صامتة.
/// </summary>
public class SubscriberImportTabularTests
{
    // ============================ الوسائط ============================

    /// <summary>رأسُ اللوحةِ نفسُهُ: عقدُ الخاناتِ لا عناوينُ العرضِ.</summary>
    private static readonly string[] Canonical = SubscriberImportTabularWriter.Headers;

    /// <summary>كما يصلُ من Excel على ويندوز: BOMٌ ثمَّ CRLFٌ ثمَّ مؤنِّفٌ قد يكونُ شبهاً.</summary>
    private static byte[] CsvBytes(string text) =>
        Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();

    private static SubscriberImportDocument ReadCsv(string text, string source = null) =>
        SubscriberImportTabularParser.Parse("subscribers.csv", CsvBytes(text), source);

    /// <summary>جدولٌ لا يُحسَبُ فيهِ العمودُ بيدٍ: كلُّ خانةٍ باسمِها، والغائبُ فارغٌ.</summary>
    private static string Table(string[] headers, params Dictionary<string, string>[] rows)
    {
        var text = new StringBuilder(string.Join(",", headers)).Append("\r\n");
        foreach (var row in rows)
            text.Append(string.Join(",", headers.Select(h => Quote(row.TryGetValue(h, out var v) ? v : ""))))
                .Append("\r\n");
        return text.ToString();
    }

    private static string Quote(string value) =>
        value.Any(c => c is ',' or '"' or '\n') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    private static Dictionary<string, string> Row(params (string Field, string Value)[] cells) =>
        cells.ToDictionary(c => c.Field, c => c.Value);

    private static bool Says(IEnumerable<string> haystack, string needle) =>
        haystack.Any(x => x.Contains(needle, StringComparison.Ordinal));

    // ============================ القراءة ============================

    [Fact]
    public void ArabicHeaders_SemicolonDelimited_WithBom_ReadEveryCell()
    {
        var doc = ReadCsv(
            "معرف العميل;اسم المستخدم;الاسم;الهاتف;السرعة;تاريخ الانتهاء;الحالة;الرصيد;المستحقات;العملة\r\n" +
            "7;ammar.1;عمار;0944000000;8M/8M;2027-01-15 00:00:00;نشط;١٢٥٠،٥٠;300;SYP\r\n");

        Assert.Equal(1, doc.SchemaVersion);
        Assert.Equal(1, doc.RowCount);
        Assert.Single(doc.Clients);
        Assert.Equal("csv-import", doc.Source);
        Assert.Equal(64, doc.SourceHash.Length);
        Assert.Empty(doc.FormatErrors);

        var row = doc.Clients[0];
        Assert.Equal("7", row.PortalId);
        Assert.Equal("ammar.1", row.Username);
        Assert.Equal("عمار", row.Name);
        Assert.Equal("0944000000", row.Phone);
        Assert.Equal("8M/8M", row.Rate);
        // التاريخُ يمرُّ خاماً: المفسّرُ الوحيدُ صاحبُ القوائمِ المعتمدةِ، وتفسيرٌ ثانٍ هنا
        // يعني تاريخينِ للخليةِ نفسِها.
        Assert.Equal("2027-01-15 00:00:00", row.ExpireDate);
        Assert.Equal("Active", row.Status);
        Assert.Equal(1250.50m, row.Balance);
        Assert.Equal(300m, row.DueAmount);
        Assert.Equal("SYP", row.Currency);
        Assert.Equal(2, row.SourceRow);

        // لا عمودَ سماحٍ ولا كلمةِ مرورٍ في الملفِ: يُشتقُّ الأولُ من الحالةِ ويُعلَنُ الاثنان.
        Assert.True(row.AccessAllowed);
        Assert.True(Says(doc.DefaultsApplied, "لا عمود «السماح بالدخول»"));
        Assert.True(Says(doc.DefaultsApplied, "لا عمود كلمة مرور"));
    }

    [Fact]
    public void ArabicHeaderWrittenWithoutAlif_IsTheSameColumn()
    {
        // «الحاله» بلا ألفٍ مقصورةٍ تُكتبُ في ملفاتِ المشغّلينَ كثيراً، ومن لا يعرفُها يفقدُ
        // عمودَ الحالةِ فيعودُ الصفُّ بلا حالةٍ لا بصفٍّ مرفوض.
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "الحاله" },
            Row(("id", "1"), ("user", "u1"), ("name", "ن"), ("الحاله", "موقوف"))));

        Assert.Equal("Suspended", doc.Clients[0].Status);
        Assert.Equal("1", doc.Clients[0].PortalId);
    }

    [Fact]
    public void QuotedComma_And_DoubledQuote_SurviveTheSplit()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status" },
            Row(("id", "9"), ("user", "u9"), ("name", "عمار, أبو \"السامبا\""), ("status", "Expired"))));

        Assert.Equal("عمار, أبو \"السامبا\"", doc.Clients[0].Name);
        Assert.Equal("Expired", doc.Clients[0].Status);
        Assert.False(doc.Clients[0].AccessAllowed);
        Assert.Empty(doc.FormatErrors);
    }

    [Fact]
    public void TabDelimited_ReadsRowsAndKeepsTheDeclaredSource()
    {
        var bytes = Encoding.UTF8.GetBytes("id\tuser\tname\tstatus\n11\tu11\tن\tActive\n");
        var doc = SubscriberImportTabularParser.Parse("dump.tsv", bytes, "ham-vilat");

        Assert.Equal("ham-vilat", doc.Source);
        Assert.Equal("11", doc.Clients[0].PortalId);
        Assert.Equal("Active", doc.Clients[0].Status);
        // البصمةُ على البايتاتِ: الملفُّ نفسُهُ يعودُ إلى البصمةِ نفسِها فلا يُطبَّقُ مرتين.
        Assert.Equal(64, doc.SourceHash.Length);
        Assert.True(doc.SourceHash.All(Uri.IsHexDigit));
    }

    [Fact]
    public void DashesAreNoValue_NotAnUnknownFlag()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status", "sourceActive", "balance" },
            Row(("id", "12"), ("user", "u12"), ("name", "ن"), ("status", "Active"),
                ("sourceActive", "—"), ("balance", "-"))));

        var row = doc.Clients[0];
        Assert.Null(row.BalanceRaw);
        Assert.Equal(0m, row.Balance);
        Assert.False(row.SourceActive);
        Assert.True(row.AccessAllowed);
        Assert.Empty(doc.FormatErrors);
    }

    [Fact]
    public void EmptyCellInAFlag_IsFalseButAnUnknownValueIsAnError()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status", "accessAllowed" },
            Row(("id", "13"), ("user", "u13"), ("name", "ن"), ("status", "Active"), ("accessAllowed", "")),
            Row(("id", "14"), ("user", "u14"), ("name", "ن"), ("status", "Active"), ("accessAllowed", "ربما"))));

        Assert.False(doc.Clients[0].AccessAllowed);
        Assert.False(doc.Clients[1].AccessAllowed);
        // «ربما» في عمودِ السماحِ خطٌّ يفتحُ على الهواءِ أو يغلقُ بلا سببٍ، فهو خطأٌ لا «لا».
        Assert.Single(doc.FormatErrors);
        Assert.True(Says(doc.FormatErrors, "سطر 3"));
        Assert.True(Says(doc.FormatErrors, "السماح بالدخول: قيمة غير مفهومة"));
        Assert.True(Says(doc.FormatErrors, "المقبول نعم/لا أو 1/0"));
    }

    [Fact]
    public void Amounts_ArabicIndicAndThousandsAndParentheses_AllReadOnce()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status", "balance", "dueAmount" },
            Row(("id", "15"), ("user", "u15"), ("name", "ن"), ("status", "Active"),
                ("balance", "1,250.50"), ("dueAmount", "(300)")),
            Row(("id", "16"), ("user", "u16"), ("name", "ن"), ("status", "Active"),
                ("balance", "٠"), ("dueAmount", "«x»"))));

        Assert.Equal(1250.50m, doc.Clients[0].Balance);
        Assert.Equal(-300m, doc.Clients[0].DueAmount);
        Assert.Equal(0m, doc.Clients[1].Balance);
        // رقمٌ لا يُفهَمُ خطأٌ بسطرِهِ لا صفرٌ بصمتٍ: نصفُ مشتركٍ في المحفظةِ أسوأُ من ملفٍ مرفوض.
        Assert.True(Says(doc.FormatErrors, "سطر 3"));
        Assert.True(Says(doc.FormatErrors, "الاستحقاق"));
        Assert.True(Says(doc.FormatErrors, "رقم غير مفهوم"));
    }

    [Fact]
    public void StatusVocabulary_IsSharedAndTheUnknownPassesThrough()
    {
        var notes = new List<string>();
        void Notice(string m) => notes.Add(m);

        Assert.Equal("Active", SubscriberImportTabularParser.MapStatus("نشط", Notice));
        Assert.Equal("Suspended", SubscriberImportTabularParser.MapStatus("موقوف", Notice));
        Assert.Equal("Expired", SubscriberImportTabularParser.MapStatus("منتهى", Notice));
        Assert.Equal("Archived", SubscriberImportTabularParser.MapStatus("ملغي", Notice));
        Assert.Equal("Archived", SubscriberImportTabularParser.MapStatus("cancelled", Notice));
        Assert.Equal("Active", SubscriberImportTabularParser.MapStatus("Active.", Notice));
        Assert.Empty(notes);

        // ترجمةٌ تخمينيةٌ تعني أرشفةَ مشتركٍ نشطٍ بكلمةٍ لم تُقرأْ صحيحاً، فالجهلُ يمرُّ كما
        // كُتِبَ ليُعلنَ صاحبُ العقدِ خطأَهُ لا القارئُ.
        Assert.Equal("بعقدٍ جديد", SubscriberImportTabularParser.MapStatus("بعقدٍ جديد", Notice));
        Assert.Single(notes);
        Assert.Contains("ليست من الحالات المعروفة", notes[0], StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownStatusText_ReachesTheDocumentUnchangedAndIsNoted()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status" },
            Row(("id", "17"), ("user", "u17"), ("name", "ن"), ("status", "معلّق"))));

        Assert.Equal("معلّق", doc.Clients[0].Status);
        Assert.Empty(doc.FormatErrors);
        Assert.True(Says(doc.DefaultsApplied, "ليست من الحالات المعروفة"));
    }

    [Fact]
    public void DuplicateColumn_KeepsTheLeftOneAndSaysSo()
    {
        // «speed» و«rate» خانةٌ واحدةٌ، والأيسرُ يفوزُ لأنَّ الصمتَ هنا يعني بياناتٍ تُرمى؛
        // لذلك يُعلَنُ المركزانِ في الرسالةِ لا اسمُ الخانةِ وحدَها.
        var doc = ReadCsv(Table(new[] { "rate", "speed", "id", "user", "name", "status" },
            Row(("rate", "8M"), ("speed", "2M"), ("id", "18"), ("user", "u18"), ("name", "ن"), ("status", "Active"))));

        Assert.Equal("8M", doc.Clients[0].Rate);
        Assert.True(Says(doc.DefaultsApplied, "عمودان للخانة «rate» في العنوانين 1 و2"));
        Assert.True(Says(doc.DefaultsApplied, "الأيسر يُستخدم"));
    }

    [Fact]
    public void UnmappedColumn_IsDeclaredNotQuietlyDropped()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status", "لون_السيارة" },
            Row(("id", "19"), ("user", "u19"), ("name", "ن"), ("status", "Active"), ("لون_السيارة", "أحمر"))));

        Assert.True(Says(doc.DefaultsApplied, "أعمدة لا خانة لها في المستورد"));
        Assert.True(Says(doc.DefaultsApplied, "لون_السيارة"));
    }

    [Fact]
    public void MaxSimUse_TakesTheNumberNotTheProse()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "status", "maxSimUse" },
            Row(("id", "20"), ("user", "u20"), ("name", "ن"), ("status", "Active"), ("maxSimUse", "جلسات: 3"))));

        Assert.Equal("3", doc.Clients[0].MaxSimUse);
    }

    // ============================ الرفض ============================

    [Fact]
    public void MissingRequiredColumns_ThrowWithTheTemplateHint()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            ReadCsv(Table(new[] { "id", "name" }, Row(("id", "1"), ("name", "ن")))));

        Assert.Contains("أعمدة ناقصة", ex.Message, StringComparison.Ordinal);
        Assert.Contains("اسم المستخدم", ex.Message, StringComparison.Ordinal);
        Assert.Contains("الحالة", ex.Message, StringComparison.Ordinal);
        Assert.Contains("/subscriber-import/template.csv", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceFlags_CanStandInForTheStatusColumn()
    {
        var doc = ReadCsv(Table(new[] { "id", "user", "name", "sourceStopped" },
            Row(("id", "21"), ("user", "u21"), ("name", "ن"), ("sourceStopped", "نعم"))));

        var row = doc.Clients[0];
        Assert.True(row.SourceStopped);
        Assert.Null(row.Status);
        Assert.False(row.AccessAllowed);
        Assert.Empty(doc.FormatErrors);
    }

    [Fact]
    public void HeaderOnlyFile_And_EmptyFile_EachSayTheirOwnReason()
    {
        Assert.Contains("عناوين فقط",
            Assert.Throws<ArgumentException>(() => ReadCsv(string.Join(",", Canonical) + "\r\n")).Message);
        Assert.Contains("فارغ",
            Assert.Throws<ArgumentException>(() =>
                SubscriberImportTabularParser.Parse("x.csv", Array.Empty<byte>())).Message);
    }

    [Theory]
    [InlineData("book.xls", "صيغة .xls القديمة غير مدعومة")]
    [InlineData("dump.json", "ملف JSON يُقرأ بمحلله الخاص")]
    [InlineData("export.bak", "صيغة غير مدعومة")]
    public void WrongOrUnknownFormats_AreRefusedByName(string fileName, string expected)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            SubscriberImportTabularParser.Parse(fileName, CsvBytes(string.Join(",", Canonical) + "\r\n")));

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    // ============================ Excel ============================

    [Fact]
    public void Xlsx_DateCell_IsReadAsCanonicalTextNotAsASerialOrAPreview()
    {
        // الخليّةُ المؤرّخةُ في ملفِ Excel رقمٌ (46402) يُعرضُ بصيغةٍ يحدّدُها الموظّف:
        // من مرّرَ العرضَ أعطى «15/01/2027» أو «1/15/2027» بحسبِ اللغة، ومن مرّرَ الرقمَ
        // أعطى تاريخاً لا يقرأُهُ أحد. الصيغةُ المعروضةُ تُتركُ والقراءةُ تُبنى من القيمة.
        using var package = new ExcelPackage();
        var sheet = package.Workbook.Worksheets.Add("ورقة1");
        var headers = new[] { "id", "user", "name", "status", "expireDate" };
        for (var c = 0; c < headers.Length; c++) sheet.Cells[1, c + 1].Value = headers[c];
        sheet.Cells[2, 1].Value = 45123;
        sheet.Cells[2, 2].Value = "u22";
        sheet.Cells[2, 3].Value = "ن";
        sheet.Cells[2, 4].Value = "Active";
        sheet.Cells[2, 5].Value = new DateTime(2027, 1, 15);
        sheet.Cells[2, 5].Style.Numberformat.Format = "dd/mm/yyyy";

        var doc = SubscriberImportTabularParser.Parse("sheet.xlsx", package.GetAsByteArray());

        Assert.Equal("2027-01-15 00:00:00", doc.Clients[0].ExpireDate);
        // الخليّةُ الرقميّةُ غيرُ المؤرّخةِ تمرُّ كما تُرى: لا تاريخٌ يُختلَعُ من عدَدٍ.
        Assert.Equal("45123", doc.Clients[0].PortalId);
        Assert.Equal("xlsx-import", doc.Source);
        Assert.Empty(doc.FormatErrors);
    }

    [Fact]
    public void Xlsx_WithSeveralSheets_ReadsTheFirstAndSaysSo()
    {
        using var package = new ExcelPackage();
        var first = package.Workbook.Worksheets.Add("عملاء");
        var headers = new[] { "id", "user", "name", "status" };
        for (var c = 0; c < headers.Length; c++) first.Cells[1, c + 1].Value = headers[c];
        for (var c = 0; c < headers.Length; c++) first.Cells[2, c + 1].Value = new[] { "23", "u23", "ن", "Active" }[c];
        package.Workbook.Worksheets.Add("قديمة").Cells[1, 1].Value = "لا شيء";

        var doc = SubscriberImportTabularParser.Parse("two.xlsx", package.GetAsByteArray());

        Assert.Single(doc.Clients);
        Assert.True(Says(doc.DefaultsApplied, "قُرئت الورقة «عملاء» وحدها"));
    }

    [Fact]
    public void Xlsx_EmptyWorkbook_IsRefused()
    {
        using var package = new ExcelPackage();
        package.Workbook.Worksheets.Add("فارغة");

        Assert.Contains("لا توجد بيانات",
            Assert.Throws<ArgumentException>(() =>
                SubscriberImportTabularParser.Parse("empty.xlsx", package.GetAsByteArray())).Message);
    }

    // ============================ الرحلةُ ذهابٌ وإيابٌ ============================

    private static SubscriberImportRow SampleRow() => new()
    {
        PortalId = "1042",
        Username = "=1+1",
        Name = "عمار، أبو \"سامي\"",
        Phone = "+963944000000",
        Password = "Sami@2027",
        Rate = "8M/8M",
        ExpireDate = "2027-12-31 00:00:00",
        Status = "Active",
        SourceActive = true,
        SourceStopped = false,
        SourceExpired = false,
        AccessAllowed = true,
        Balance = -1500.25m,
        DueAmount = 0m,
        Currency = "SYP",
        NationalIdRaw = "0000000000000",
        AddressRaw = "عربين — شارع البريد",
        Category = "منزلي",
        Profile = "default",
        MaxSimUse = "2",
        NoStopAccount = true,
        ArchivedAt = null,
        MatchMethod = "panel-export",
        SourceRow = 2,
    };

    /// <summary>
    /// ما لا يُختبَرُ على الملفِ لا يُختبَرُ: اسمُ مستخدمٍ يبدأُ بعلامةِ معادلةٍ محايدٌ بالسيقِ
    /// في الكتابةِ ومسلوخٌ في القراءةِ، ولو انكسرَ الزوجُ لعادَ كلُّ اسمٍ كذلك بعلامةٍ زائدةٍ
    /// أو بخليّةٍ تُنفَّذُ في Excel.
    /// </summary>
    [Fact]
    public void CsvExport_RoundTripsEveryNonSecretField()
    {
        var original = SampleRow();
        var bytes = SubscriberImportTabularWriter.Csv(new[] { original });
        var text = Encoding.UTF8.GetString(bytes);

        Assert.StartsWith("\ufeff", text);
        Assert.Contains("'=1+1", text, StringComparison.Ordinal);

        var doc = SubscriberImportTabularParser.Parse("export.csv", bytes, "panel");
        Assert.Single(doc.Clients);
        Assert.Empty(doc.FormatErrors);
        AssertSameFields(original, doc.Clients[0]);
        Assert.Equal("panel", doc.Source);
    }

    [Fact]
    public void XlsxExport_RoundTripsEveryNonSecretField()
    {
        var original = SampleRow();
        var doc = SubscriberImportTabularParser.Parse("export.xlsx",
            SubscriberImportTabularWriter.Xlsx(new[] { original }));

        Assert.Single(doc.Clients);
        Assert.Empty(doc.FormatErrors);
        AssertSameFields(original, doc.Clients[0]);
    }

    private static void AssertSameFields(SubscriberImportRow expected, SubscriberImportRow actual)
    {
        Assert.Equal(expected.PortalId, actual.PortalId);
        Assert.Equal(expected.Username, actual.Username);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Phone, actual.Phone);
        Assert.Equal(expected.Password, actual.Password);
        Assert.Equal(expected.Rate, actual.Rate);
        Assert.Equal(expected.ExpireDate, actual.ExpireDate);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.SourceActive, actual.SourceActive);
        Assert.Equal(expected.SourceStopped, actual.SourceStopped);
        Assert.Equal(expected.SourceExpired, actual.SourceExpired);
        Assert.Equal(expected.AccessAllowed, actual.AccessAllowed);
        Assert.Equal(expected.NoStopAccount, actual.NoStopAccount);
        Assert.Equal(expected.Balance, actual.Balance);
        Assert.Equal(expected.DueAmount, actual.DueAmount);
        Assert.Equal(expected.Currency, actual.Currency);
        Assert.Equal(expected.NationalIdRaw, actual.NationalIdRaw);
        Assert.Equal(expected.AddressRaw, actual.AddressRaw);
        Assert.Equal(expected.Category, actual.Category);
        Assert.Equal(expected.Profile, actual.Profile);
        Assert.Equal(expected.MaxSimUse, actual.MaxSimUse);
        Assert.Equal(expected.ArchivedAt, actual.ArchivedAt);
        Assert.Equal(expected.MatchMethod, actual.MatchMethod);
        Assert.Equal(expected.SourceRow, actual.SourceRow);
    }

    [Fact]
    public void DownloadedTemplates_OpenInTheirOwnReader()
    {
        // القالبُ الذي يُنزّلُهُ الموظّفُ هو القطعةُ القادرةُ على القراءةِ لا نسخةٌ جميلةٌ منه
        // لا تُقرأ: قالبٌ مرفوضٌ من محلّلِهِ يعني صفحةُ استيرادٍ لا تعملُ من أولِ استعمال.
        foreach (var (name, bytes) in new (string, byte[])[]
        {
            ("template.csv", SubscriberImportTabularWriter.Csv(new[] { SubscriberImportTabularWriter.TemplateRow() })),
            ("template.xlsx", SubscriberImportTabularWriter.Xlsx(new[] { SubscriberImportTabularWriter.TemplateRow() })),
        })
        {
            var doc = SubscriberImportTabularParser.Parse(name, bytes);
            Assert.Single(doc.Clients);
            Assert.Empty(doc.FormatErrors);
            var row = doc.Clients[0];
            Assert.Equal("sample-001", row.PortalId);
            Assert.Equal("Active", row.Status);
            Assert.Equal("SYP", row.Currency);
            Assert.Equal("2027-12-31 00:00:00", row.ExpireDate);
            Assert.True(row.AccessAllowed);
        }
    }

    [Fact]
    public void PanelExportRows_CarryNoPasswordsAtAll()
    {
        // اللوحةُ تخزُنُ bcrypt: تصديرٌ يحملُهُ يوهمُ صاحبَهُ بأنَّهُ السرُّ القابلُ
        // للاستعمالِ، فلا عمودَ المرورِ في تصديرِ اللوحةِ يُملأُ أصلاً.
        var exported = SampleRow();
        exported.Password = "";

        var bytes = SubscriberImportTabularWriter.Csv(new[] { exported });
        var grid = LedgerImportParser.SplitDelimited(
            Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'), out _);
        var column = Array.IndexOf(Canonical, "password");

        Assert.True(column >= 0);
        Assert.Equal("", grid[1][column]);
        Assert.DoesNotContain("$2", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);

        var doc = SubscriberImportTabularParser.Parse("export.csv", bytes);
        // الخليةُ الفارغةُ لا قيمةٌ: المستوردُ يرفضُ الصفَّ غيرَ المؤرشفِ قبلَ التطبيقِ،
        // أمّا القارئُ فلا يخترعُ سرّاً ولا يملؤُ حرفاً.
        Assert.True(string.IsNullOrEmpty(doc.Clients[0].Password));
        Assert.Empty(doc.FormatErrors);
        // العمودُ موجودٌ وخليّتُهُ فارغةٌ، فلا تحذيرَ «لا عمود كلمة مرور»: الرفضُ قرارُ
        // المستوردِ عندَ التطبيقِ لا قرارُ القارئِ، وملفٌّ يُخفي غياباً لا يُعلَنُ يُقرأُ خطأً.
        Assert.False(Says(doc.DefaultsApplied, "لا عمود كلمة مرور"));
    }

    [Fact]
    public void WriterHeaders_AreAllReadableAndNoneIsDropped()
    {
        // كلُّ رأسٍ في الملفِ الصادِرِ اسمُ خانةٍ يعرفُها المحلّلُ، لا عنوانٌ للعرضِ:
        // العمودُ الذي لا يُقرَأُ لا يجبُ أن يُكتَب.
        var doc = SubscriberImportTabularParser.Parse("export.csv", CsvBytes(Table(Canonical,
            Row(("portalId", "1"), ("username", "u1"), ("name", "ن"), ("status", "Active")))));

        Assert.Equal("1", doc.Clients[0].PortalId);
        Assert.Equal("Active", doc.Clients[0].Status);
        Assert.Empty(doc.FormatErrors);
        Assert.False(Says(doc.DefaultsApplied, "أعمدة لا خانة لها"));
    }
}
