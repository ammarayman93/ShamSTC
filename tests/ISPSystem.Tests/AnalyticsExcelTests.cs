using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using ISPSystem.Controllers;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OfficeOpenXml;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// ملفٌ يُفتحُ بعدَ أسبوعٍ في بريدٍ، بلا شاشةٍ ولا سياقٍ ولا أحدٍ يشرحُ الرقمَ بجانبِه.
/// لذلك يُمثَّنُ هنا على الملفِ نفسِه: تُبنى الأوراقُ من حمولةٍ لها شكلُ ما ترجعُهُ الـ
/// sidecar حرفيّاً، ثمَّ تُعادُ قراءةُ البايتاتِ بـ EPPlus وتُفتَّشُ الخليّةُخليّة. ما لا
/// يمتحنُهُ ملفٌ مبنيٌّ من بايتاتٍ هو الوعدُ الوحيدُ الذي لا يُوفيهِ مُصدِّرُ جداول:
/// «الرقمُ رقمٌ» و«العمودُ موجودٌ» و«لا عنوانَ قاعدةٍ في الورقةِ» تُثبَتُ بالفتحِ لا بالنظرِ
/// إلى الكودِ الذي يبنيها.
///
/// لا خادمَ ولا قاعدةَ ولا منفذاً في أيِّ رحلةٍ هنا: الحمولةُ نصٌّ ثابتٌ في الأسفلِ،
/// والعطلُ الممثَّنُ هو عطلُ البناءِ لا عطلُ الشبكةِ — أمّا النطاقُ وبوابتُهُ فملكُ
/// اختباراتِ الجسرِ والكنترولرِ أدناه.
/// </summary>
public class AnalyticsExcelTests
{
    private static readonly DateTime Stamp = new(2026, 11, 2, 8, 30, 0);

    // التسجيلُ غيرُ التجاريٍّ ثابتٌ على مستوى العمليةِ ولا يُقرأ من ملفٍ: بناءُ الخدمةِ
    // هنا أولَ ما يُبنى حتى تُفتَحَ المصنفاتُ من دونِ استثناءِ رخصةٍ في الاختباراتِ وحدَها.
    private static readonly AnalyticsExcelService Excel = new();

    private static readonly BranchScope Restricted = new() { BranchIds = new List<int> { 3, 4 } };

    // ------------------------------------------------------------------ الأسطرُ والأرقام

    [Fact]
    public void Daily_WritesEveryBucketWithNumbersNotText()
    {
        using var pkg = Open(Excel.Build("daily", Json(DailyPayload), Restricted, Stamp));

        var sheet = pkg.Workbook.Worksheets["يومي"];
        Assert.NotNull(sheet);
        Assert.Equal("اليوم", sheet.Cells[1, 1].Value);
        Assert.True((bool)sheet.View.RightToLeft);

        // البايتُ الواردُ والصادرُ والمجموعُ أعمدةٌ مستقلّةٌ لأنَّ من يفتحُ الملفَ يجمعُ،
        // والجمعُ على نصٍّ منسّقٍ يعطي صفرًا بصمتٍ لا خطأً مسموعاً.
        Assert.Equal(3600d, sheet.Cells[2, 2].Value);
        Assert.Equal(1000d, sheet.Cells[2, 3].Value);
        Assert.Equal(2000d, sheet.Cells[2, 4].Value);
        Assert.Equal(3000d, sheet.Cells[2, 5].Value);
        Assert.IsType<double>(sheet.Cells[2, 2].Value);
        Assert.IsType<double>(sheet.Cells[2, 5].Value);
        Assert.Equal(2, sheet.Dimension.End.Row);
    }

    [Fact]
    public void Totals_And_Distribution_AreDeclaredNotInvented()
    {
        using var pkg = Open(Excel.Build("daily", Json(DailyPayload), Restricted, Stamp));
        var summary = Sheet(pkg, "ملخّص");

        Assert.Equal(3000d, Value(summary, "مجموعُ البايتاتِ"));
        Assert.Equal(3d, Value(summary, "عددُ البطاقاتِ في النطاقِ"));
        Assert.Equal("2026-11-01T20:00:00", Value(summary, "الذروةُ عندَ"));
        Assert.Equal(1500d, Value(summary, "توزيعُ البايتاتِ · الوسيطُ (P50)"));

        // العددُ من الورقةِ لا من الطلبِ: ملفٌ يقولُ «ثلاثونَ يوماً» ويحملُ سطرينِ
        // يحتاجُ سطراً يقولُ كم فيه فعلاً، وإلا قرأهُ الموظّفُ تاريخاً كاملاً.
        Assert.Equal(1d, Value(summary, "أسطرُ الورقةِ"));
    }

    [Fact]
    public void Hourly_UsesItsOwnSheetAndLabel()
    {
        using var pkg = Open(Excel.Build("hourly", Json(DailyPayload), Restricted, Stamp));
        Assert.NotNull(pkg.Workbook.Worksheets["ساعي"]);
        Assert.Equal("الساعة", pkg.Workbook.Worksheets["ساعي"].Cells[1, 1].Value);
        Assert.Equal("الاستهلاكُ الساعيّ", Value(Sheet(pkg, "ملخّص"), "نوعُ التصديرِ"));
    }

    // ------------------------------------------------------------- لا عمودٌ يسقطُ بصمتٍ

    [Fact]
    public void FlagColumns_ComeFromTheFlagsThemselves_NotAListKeptHere()
    {
        // حقلٌ جديدٌ في الـ sidecar لا يعرفُ اسمَهُ هذا الملفُ: إن أُدرجتِ الأسماءُ يدوياً
        // خرجَ التصديرُ يبدوُ كاملاً وينقصُهُ عمودٌ، وهذا أخطرُ من لوحةٍ فارغة.
        const string payload = """
            {"flags":[
              {"clientId":412,"at":"2026-11-02T00:00:00","bytes":9.5,"onlineSeconds":120,
               "sessions":3,"severity":"warn","ratioToMedian":4.1,"newGauge":"xyz",
               "methods":["iqr","zscore"],"baseline":{"median":1000,"mad":50},
               "why":"مثلاُ عادتهِ أربعةُ أضعافٍ"},
              {"clientId":77,"at":"2026-11-01T00:00:00","bytes":2.0,"onlineSeconds":60,
               "sessions":1,"severity":"info","ratioToMedian":1.2,"newGauge":"abc",
               "methods":["zscore"],"baseline":{"median":900,"mad":40},"why":"ضمنَ المألوفِ"}
            ],"counts":{"critical":0,"warn":1,"info":1,"total":2},"truncated":false}
            """;
        using var pkg = Open(Excel.Build("usage", Json(payload), Restricted, Stamp));
        var sheet = Sheet(pkg, "شذوذُ الاستهلاك");

        var headers = Headers(sheet);
        Assert.Contains("newGauge", headers);            // مجهولٌ يمرُّ باسمِهِ ولا يختفي
        Assert.Equal("xyz", Cell(sheet, "newGauge", 2));
        Assert.Equal("البطاقةُ", headers[0]);            // مَن قبلَ بكم
        Assert.Equal("التفسيرُ", headers[^1]);           // والجملةُ الطويلةُ أخيرَ عمودٍ دائماً
        Assert.True(headers.IndexOf("التفسيرُ") > headers.IndexOf("بايتاتٌ"));

        // المتشعّبُ سطرٌ مقروءٌ لا قوسا JSON: العمودُ يبقى، والعارضُ يقرأُ «وسيطٌ=1000».
        var baseline = (string)Cell(sheet, "الأساسُ", 2)!;
        Assert.Contains("وسيطٌ=1000", baseline, StringComparison.Ordinal);
        Assert.DoesNotContain("{", baseline, StringComparison.Ordinal);

        var methods = (string)Cell(sheet, "الطرقُ التي اشتعلت", 2)!;
        Assert.Contains("iqr", methods, StringComparison.Ordinal);
        Assert.DoesNotContain("[", methods, StringComparison.Ordinal);
    }

    [Fact]
    public void SessionPatterns_UnionTheirColumnsAcrossKinds()
    {
        // flap يحملُ count وstartedAt، وstale يحملُ updated بلا count: ورقةٌ واحدةٌ من
        // اتحادِ المفاتيحِ، لا ورقةٌ لكلِّ نمطٍ تُجبرُ القارئَ على جمعِ أوراقٍ بيدِه.
        const string payload = """
            {"flags":[
              {"kind":"flap","username":"a@sham.net","clientId":12,"startedAt":"2026-11-02T01:00:00",
               "count":40,"severity":"critical","why":"فصلٌ متكرّر"},
              {"kind":"stale","username":"b","clientId":13,"startedAt":"2026-10-20T01:00:00",
               "updated":"2026-10-20T01:05:00","severity":"warn","why":"جلسةٌ منسيّة"}
            ],"counts":{"critical":1,"warn":1,"info":0,"total":2},
             "patterns":{"flap":[{"username":"a@sham.net","count":40}],
                         "stale":[{"username":"b","updated":"2026-10-20T01:05:00"}]},
             "scanned":{"sessions":1400,"names":96},"truncated":false}
            """;
        using var pkg = Open(Excel.Build("sessions", Json(payload), Restricted, Stamp));
        var sheet = Sheet(pkg, "أنماطُ الجلسات");
        var headers = Headers(sheet);

        Assert.Equal("النمطُ", headers[0]);
        Assert.Contains("عددٌ", headers);       // من صفِّ flap
        Assert.Contains("آخرُ تحديثٍ", headers); // من صفِّ stale
        Assert.Equal(3, sheet.Dimension.End.Row);
        Assert.Equal(96d, Value(Sheet(pkg, "ملخّص"), "ما مُسحَ · أسماءٌ"));
    }

    // ------------------------------------------------------------------------ انقطاعٌ

    [Fact]
    public void Churn_GetsScoresSummaryMetricsAndWeights_Sheets()
    {
        using var pkg = Open(Excel.Build("churn", Json(ChurnPayload), Restricted, Stamp));

        foreach (var name in new[] { "درجاتُ الخطر", "ملخّص", "مقاييسُ النموذجِ", "أوزانُ النموذجِ" })
            Assert.NotNull(pkg.Workbook.Worksheets[name]);

        var scores = Sheet(pkg, "درجاتُ الخطر");
        Assert.Equal("البطاقة", Headers(scores)[0]);
        Assert.Equal(412d, Cell(scores, "البطاقة", 2));
        Assert.Equal("مرتفعٌ", Cell(scores, "نطاقُ الخطرِ", 2));   // high لا تُنطَقُ بالإنجليزيةِ في ملفٍ عربيّ
        Assert.Equal("نعم", Cell(scores, "تجاوزَ الحدَّ", 2));
        Assert.Equal(0.71d, Cell(scores, "احتمالُ الانقطاعِ", 2));
        Assert.Contains("أيامٌ منذُ آخرِ نشاطٍ", Headers(scores)); // السمةُ عمودٌ لأنَّ النموذجَ أعلنَها
        Assert.Equal(21d, Cell(scores, "أيامٌ منذُ آخرِ نشاطٍ", 2));
        Assert.Contains("نشاطٌ هابطٌ", (string)Cell(scores, "أسبابُ الدرجةِ", 2)!);
    }

    [Fact]
    public void Churn_MetricsSheetNamesTrainTestAndBothNaiveReferences()
    {
        using var pkg = Open(Excel.Build("churn", Json(ChurnPayload), Restricted, Stamp));
        var metrics = Sheet(pkg, "مقاييسُ النموذجِ");
        var rows = Enumerable.Range(2, metrics.Dimension.End.Row - 1)
            .Select(r => (string)metrics.Cells[r, 1].Value!).ToList();

        Assert.Contains("التدريبُ (المقاطعُ القديمة)", rows);
        Assert.Contains("القياسُ (المقاطعُ المتأخّرة)", rows);

        // المرجعانِ الساذجانِ سطرانِ لا حاشيةٌ سفلى: النموذجُ الذي لا يُقارَنُ بـ«آخرُ
        // صمتٍ وحدَهُ» و«التنبّؤُ الثابتُ» يبيعُ AUC على أنَّهُ إنجاز.
        Assert.Contains(rows, r => r.Contains("صمتُ البطاقةِ وحدَهُ", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Contains("التنبّؤُ الثابتُ", StringComparison.Ordinal));

        Assert.Equal(0.83d, Cell(metrics, "منطقةُ ROC", 2));     // سطرُ التدريبِ
        Assert.Equal(0.79d, Cell(metrics, "منطقةُ ROC", 3));     // سطرُ القياسِ
        Assert.Equal("10/8/12/270", Cell(metrics, "الخلطيةُ tp/fp/fn/tn", 2));
        Assert.Contains("0.1 ← 0.12", (string)Cell(metrics, "معايرةُ الأرباعِ (متنبَّأٌ ← واقعٌ)", 2)!);
    }

    [Fact]
    public void Churn_WeightsSheetPausesCoefficientWithItsScale()
    {
        using var pkg = Open(Excel.Build("churn", Json(ChurnPayload), Restricted, Stamp));
        var weights = Sheet(pkg, "أوزانُ النموذجِ");

        Assert.Equal("أيامٌ منذُ آخرِ نشاطٍ", weights.Cells[2, 1].Value);
        Assert.Equal(1.23d, weights.Cells[2, 2].Value);
        Assert.Equal("يرفعُ احتمالَ الانقطاعِ", weights.Cells[2, 3].Value);
        Assert.Equal(6.2d, weights.Cells[2, 4].Value);   // متوسّطُ التدريبِ، بلاهُ يفقدُ الوزنُ معناه
        Assert.Equal(5.1d, weights.Cells[2, 5].Value);

        // سمةٌ بلا زوجٍ في scale تُكتبُ وزناً وحدَهُ ولا تُسقَطُ السطرٌ: الصمتُ هنا يعني
        // «لم تُدرَّبْ سمةٌ»، وهو كلامٌ عن النموذجِ لا عن الورقة.
        Assert.Equal("نسبةُ التغطيةِ", weights.Cells[4, 1].Value);
        Assert.Equal(-0.2d, weights.Cells[4, 2].Value);
        Assert.Null(weights.Cells[4, 4].Value);
    }

    [Fact]
    public void Churn_StatusAndReasonAndWarnings_GetTheirOwnRows()
    {
        // «no_data» حالةُ تحليلٍ لا صفرُ نتائج: ملفٌ لا يقولُها يُقرأُ في اجتماعٍ على أنَّهُ
        // «لا منقطعَ هذا الشهر»، والسببُ أنَّ النافذةَ أقصرُ من تاريخِ البطاقات.
        var payload = ChurnPayload.Replace("\"status\":\"ok\"", "\"status\":\"no_data\"", StringComparison.Ordinal)
                                  .Replace("\"warnings\":[",
                                      "\"reason\":\"لا مقاطعَ تكفي للتدريبِ\",\"warnings\":[",
                                      StringComparison.Ordinal);
        using var pkg = Open(Excel.Build("churn", Json(payload), Restricted, Stamp));
        var summary = Sheet(pkg, "ملخّص");

        Assert.Equal("no_data", Value(summary, "حالةُ التحليلِ"));
        Assert.Equal("لا مقاطعَ تكفي للتدريبِ", Value(summary, "السببُ كما أعلنَتهُ الخدمةُ"));

        // كلُّ تحذيرٍ سطرٌ باسمٍ واحدٍ مكررٍ: جمعُها في خليّةٍ واحدةٍ يُخفي الثاني إن
        // طالَ الأول، والملفُ يُقرأُ بالفرزِ لا بالبحثِ داخلَ نصٍّ.
        Assert.Contains("قلّتِ المقاطعُ في آخرِ نافذةٍ", Repeat(summary, "تحذيرٌ"));
        Assert.Single(Repeat(summary, "تحذيرٌ"));
    }

    // ------------------------------------------------------------------- الفراغُ والقطعُ

    [Fact]
    public void EmptyResult_StillExports_WithHeadersAndZeroRows()
    {
        const string payload = """
            {"flags":[],"counts":{"critical":0,"warn":0,"info":0,"total":0},
             "scanned":{"rows":0,"clients":0},"thresholds":{"zscore":3.0},"truncated":false}
            """;
        using var pkg = Open(Excel.Build("usage", Json(payload), Restricted, Stamp));

        // «لم تسقطْ بطاقةٌ» نتيجةُ قراءةٍ يجبُ أن تبقى في الملفِ: ورقةٌ بأسماءِ أعمدتِها
        // وسطرٌ يقولُ صفرًا، لا رفضٌ ولا ملفٌ لا يُفتح.
        var sheet = Sheet(pkg, "شذوذُ الاستهلاك");
        Assert.Equal("البطاقةُ", sheet.Cells[1, 1].Value);
        Assert.Equal(1, sheet.Dimension.End.Row);
        Assert.Equal(0d, Value(Sheet(pkg, "ملخّص"), "أسطرُ الورقةِ"));
        Assert.Equal(0d, Value(Sheet(pkg, "ملخّص"), "عدّادٌ · الإجماليّ"));
    }

    [Theory]
    [InlineData(true, "نعم")]
    [InlineData(false, "لا")]
    public void Truncated_IsDeclaredInTheFileNotInTheChat(bool truncated, string expected)
    {
        // ألفُ سطرٍ من أربعةِ آلافٍ ليس «كلَّ شيءٍ»: من يقرأُ البريدَ بعدَ أسبوعٍ لا يعرفُ
        // أنَّ الـ sidecar قطعتِ القراءة، إلّا إن قالتِ الورقةُ ذلك.
        var payload = DailyPayload.Replace("\"truncated\":false",
            "\"truncated\":" + (truncated ? "true" : "false"), StringComparison.Ordinal);
        using var pkg = Open(Excel.Build("daily", Json(payload), Restricted, Stamp));

        Assert.Equal(expected, Value(Sheet(pkg, "ملخّص"), "قطعتِ الخدمةُ القراءةَ (truncated)"));
    }

    [Fact]
    public void MissingPayload_DoesNotThrow_AndStillProducesAReadableFile()
    {
        using var pkg = Open(Excel.Build("daily", null, Restricted, Stamp));
        Assert.Equal(1, Sheet(pkg, "يومي").Dimension.End.Row);
        Assert.Equal(0d, Value(Sheet(pkg, "ملخّص"), "أسطرُ الورقةِ"));
    }

    // -------------------------------------------------------------------------- السرُّ

    [Fact]
    public void DataSourceAddress_NeverReachesTheWorkbook()
    {
        // «root@10.0.0.5:3307/isp» في ورقةٍ تخرجُ إلى بريدٍ خارجي وصفٌ لمكانِ القاعدةِ
        // لمن لا يملكُها. الحارسُ هو الحارسُ في مسارِ الشاشةِ، لا نسخةٌ ثانيةٌ منه هنا.
        const string payload = """
            {"reachable":true,"dsn":"root@10.0.0.5:3307/isp","buckets":[],
             "truncated":false,"totals":{}}
            """;
        var data = Json(payload);
        var publicData = (JsonElement?)Call<AnalyticsController>("PublicData", data);

        Assert.NotNull(publicData);
        Assert.False(publicData.Value.TryGetProperty("dsn", out _));
        Assert.True(publicData.Value.TryGetProperty("reachable", out _));

        var bytes = new AnalyticsExcelService().Build("daily", publicData, Restricted, Stamp);
        Assert.DoesNotContain("10.0.0.5", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.DoesNotContain("root@", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------- اسمُ الملفِ

    [Fact]
    public void FileName_IsAsciiOnly_AndCarriesItsKind()
    {
        // عنوانُ الردِّ لا يحتملُ عربيةً عبرَ كلِّ وكيلٍ وبريد: الـ RFC يسمّي UTF-8،
        // والتجربةُ تقولُ إنَّ اسمَ الملفِ العربيَّ يصلُ «_ _ _.xlsx».
        var name = AnalyticsExcelService.FileName("Usage", Stamp);
        Assert.Equal("sham-analytics-usage-202611020830.xlsx", name);
        Assert.True(name.All(c => c < 128));
    }

    [Theory]
    [InlineData("daily")]
    [InlineData("hourly")]
    [InlineData("usage")]
    [InlineData("sessions")]
    [InlineData("churn")]
    public void EveryDeclaredKind_GetsItsOwnSheet(string kind)
    {
        Assert.True(AnalyticsExcelService.Knows(kind));
        var payload = kind == "churn" ? ChurnPayload : kind == "usage" || kind == "sessions" ? UsageLike : DailyPayload;
        using var pkg = Open(Excel.Build(kind, Json(payload), Restricted, Stamp));
        Assert.True(pkg.Workbook.Worksheets.Count >= 2, $"{kind}: ورقةُ أسطرٍ وورقةُ ملخّصٍ على الأقلّ");
        Assert.NotNull(pkg.Workbook.Worksheets.First().Dimension);
    }

    [Fact]
    public void UnknownKind_IsNormalizedAway_NotSilentlyEmpty()
    {
        Assert.False(AnalyticsExcelService.Knows("invoices"));
        Assert.False(AnalyticsExcelService.Knows(null));
        Assert.Equal("daily", AnalyticsExcelService.Normalize(" DAILY "));
    }

    // ------------------------------------------------- بواباتُ التصديرِ في الكنترولرِ

    [Theory]
    [InlineData("ServiceExport")]
    public void ExportRoute_IsARead_BehindStaffAndBothPermissions(string action)
    {
        var method = typeof(AnalyticsController).GetMethod(action, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(method);

        Assert.Equal("service/export",
            Assert.IsType<HttpGetAttribute>(method.GetCustomAttribute<HttpGetAttribute>()).Template);
        Assert.Null(method.GetCustomAttribute<HttpPostAttribute>());
        Assert.Equal("Staff", typeof(AnalyticsController)
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy);

        // حقّانِ لا واحدٌ بـ OR: AttributeUsage يسمحُ بالتكديسِ، والتكديسُ هو AND —
        // من يملكُ الرؤيةَ وحدَهُ يجبُ أن يفتحَ اللوحةَ لا أن يُحمِّلَ تاريخَ السكّانِ.
        var codes = method.GetCustomAttributes<HasPermissionAttribute>()
            .SelectMany(a => (string[])typeof(HasPermissionAttribute)
                .GetField("_codes", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(a)!)
            .ToList();

        Assert.Contains("analytics.view", codes);
        Assert.Contains("analytics.export", codes);
        Assert.Equal(2, method.GetCustomAttributes<HasPermissionAttribute>().Count());
    }

    // ------------------------------------------------------------------ زرعُ الصلاحيّاتِ

    [Fact]
    public void ExportPermission_IsDeclaredAndGivenToTheAccountantOnly()
    {
        var permissions = (List<Permission>)Invoke(typeof(PermissionSeed), "BuildPermissions")!;
        var export = Assert.Single(permissions, p => p.Code == "analytics.export");
        Assert.Equal("analytics", export.Group);

        var grants = (Dictionary<string, string[]>)Invoke(typeof(PermissionSeed), "DesiredRoleGrants")!;
        var holders = grants.Where(g => g.Value.Contains("analytics.export"))
                            .Select(g => g.Key).ToList();

        Assert.Equal(new[] { "Accountant" }, holders);

        // من يرى لا يحمل: الأدوارُ الأُخرى تُغطّيها vision وحدَها، ومنحُ التصديرِ لها
        // يعني أنَّ ملفَ السكّانِ كلِّهِ يصيرُ في يدِ من يردُّ على شكوى.
        Assert.Contains("analytics.view", grants["Support"]);
        Assert.DoesNotContain("analytics.view", grants["Employee"]);
    }

    // ------------------------------------------------------------------------ أدواتُ

    private static ExcelPackage Open(byte[] bytes) => new(new System.IO.MemoryStream(bytes));

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static ExcelWorksheet Sheet(ExcelPackage pkg, string name)
    {
        var sheet = pkg.Workbook.Worksheets[name];
        Assert.NotNull(sheet);
        return sheet;
    }

    private static List<string> Headers(ExcelWorksheet sheet)
    {
        var head = new List<string>();
        for (var c = 1; c <= sheet.Dimension.End.Column; c++) head.Add((string)sheet.Cells[1, c].Value);
        return head;
    }

    private static List<object> Column(ExcelWorksheet sheet, string header)
    {
        var index = Headers(sheet).IndexOf(header);
        Assert.True(index >= 0, $"لا عمودَ باسمِ «{header}» في «{sheet.Name}»");
        return Enumerable.Range(2, sheet.Dimension.End.Row - 1)
            .Select(r => sheet.Cells[r, index + 1].Value)
            .ToList();
    }

    private static object? Cell(ExcelWorksheet sheet, string header, int row) =>
        Column(sheet, header)[row - 2];

    /// <summary>كلُّ قيمِ الملخّصِ التي تحملُ البندَ نفسَهُ: التحذيراتُ أسطرٌ متكرّرةُ الاسمِ عمداً.</summary>
    private static IEnumerable<object> Repeat(ExcelWorksheet summary, string label)
    {
        for (var r = 2; r <= summary.Dimension.End.Row; r++)
            if ((string)summary.Cells[r, 1].Value == label) yield return summary.Cells[r, 2].Value!;
    }

    /// <summary>قيمةُ عمودٍ في ورقةِ الملخّصِ بمفتاحِها: الملخّصُ ثنائيُّ العمودينِ دائماً.</summary>
    private static object? Value(ExcelWorksheet summary, string label)
    {
        for (var r = 2; r <= summary.Dimension.End.Row; r++)
            if (Equals(summary.Cells[r, 1].Value, label)) return summary.Cells[r, 2].Value;
        throw new Xunit.Sdk.XunitException($"لا سطرَ باسمِ «{label}» في ملخّصِ الملفِ");
    }

    private static object? Call<T>(string name, params object?[] args) => Invoke(typeof(T), name, args);

    /// <summary>PermissionSeed صنفٌ ثابتٌ لا يصلحُ وساماً عامّاً، فيُمرَّرُ نوعاً.</summary>
    private static object? Invoke(Type owner, string name, params object?[] args) =>
        owner.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);

    // الحمولةُ نصٌّ ثابتٌ بشكلِ ما ترجعُهُ الـ sidecar، لا نسخةٍ من الكودِ: لو تغيّرَ
    // شكلُ الردِّ بقيَ الاختبارُ يصفُ القديمَ، وهذا هو الفرقُ بينَ امتحانِ الملفِ
    // وامتحانِ الخيال. المقاييسُ والأسماءُ من analytics-service/app/main.py وchurn.py.

    private const string UsageLike = """
        {"flags":[{"clientId":412,"at":"2026-11-02T00:00:00","bytes":9.5,"onlineSeconds":120,
                   "sessions":3,"severity":"warn","why":"مثلاُ عادتهِ"}],
         "counts":{"critical":0,"warn":1,"info":0,"total":1},
         "scanned":{"rows":30,"clients":2},"thresholds":{"zscore":3.0},"truncated":false}
        """;

    private static string DailyPayload => """
        {"buckets":[{"at":"2026-11-01T00:00:00","onlineSeconds":3600,"bytesIn":1000,
                     "bytesOut":2000,"sessions":4,"clients":3}],
         "totals":{"bytes":3000,"onlineSeconds":3600,"sessions":4,"distinctClients":3,"avgMbps":0.0067},
         "distribution":{"bytesP50":1500,"bytesP95":2900,"bytesP99":2990,"bytesStd":100,
                         "meanAbsDeviation":50,"peakAt":"2026-11-01T20:00:00","peakBytes":3000},
         "from":"2026-10-31T00:00:00","to":"2026-11-02T00:00:00","days":2,"grain":"day",
         "scope":{"unrestricted":false,"branches":[3,4]},"truncated":false}
        """;

    private static string ChurnPayload => """
        {"status":"ok","asOf":"2026-11-02T08:00:00","days":150,"grain":"client",
         "windows":{"observationDays":30,"labelDays":14,"strideDays":7,"historyDays":180},
         "split":{"temporal":true,"trainFrom":"2026-05-01","trainTo":"2026-09-01",
                  "testFrom":"2026-09-08","testTo":"2026-10-20","cutoffs":12},
         "counts":{"scored":40,"unscored":3,"samples":480,"churned":52},
         "bands":{"high":4,"watch":9,"ok":27,"scored":40},
         "model":{"features":["daysSinceLast","activeDays","coverage"],
                  "weights":[{"name":"daysSinceLast","coefficient":1.23,"direction":"churn_up"},
                             {"name":"activeDays","coefficient":-0.4,"direction":"churn_down"},
                             {"name":"coverage","coefficient":-0.2,"direction":"churn_down"}],
                  "scale":[{"name":"daysSinceLast","mean":6.2,"std":5.1},
                           {"name":"activeDays","mean":12.0,"std":7.4}]},
         "reference":{"daysSinceLastAlone":{"auc":0.62,"accuracy":0.71,"note":"صمتٌ وحدَهُ"},
                      "majorityClass":{"auc":0.5,"accuracy":0.89}},
         "metrics":{"train":{"n":300,"baseRate":0.11,"accuracy":0.80,"precision":0.50,
                             "recall":0.45,"f1":0.47,"auc":0.83,"averagePrecision":0.40,
                             "brier":0.12,"meanPredicted":0.13,"threshold":0.30,
                             "confusion":{"tp":10,"fp":8,"fn":12,"tn":270},
                             "calibration":[{"predicted":0.1,"observed":0.12}]},
                    "test":{"n":120,"baseRate":0.10,"accuracy":0.78,"precision":0.48,
                            "recall":0.42,"f1":0.45,"auc":0.79,"averagePrecision":0.37,
                            "brier":0.14,"meanPredicted":0.12,"threshold":0.30,
                            "confusion":{"tp":4,"fp":5,"fn":6,"tn":105}}},
         "warnings":["قلّتِ المقاطعُ في آخرِ نافذةٍ"],
         "scores":[{"clientId":412,"probability":0.71,"logOdds":0.90,"risk":"high",
                    "atRisk":true,"threshold":0.30,"silentDays":21,
                    "lastActiveAt":"2026-10-12T00:00:00",
                    "features":{"daysSinceLast":21,"activeDays":3,"coverage":0.2},
                    "reasons":[{"feature":"daysSinceLast","contribution":1.1},
                               {"text":"نشاطٌ هابطٌ"}]}],
         "scope":{"unrestricted":false,"branches":[3,4]},"truncated":false}
        """;
}
