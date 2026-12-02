using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OfficeOpenXml;

namespace ISPSystem.Services
{
    /// <summary>
    /// بناءُ مصنفُ Excel مما ترجعهُ خدمةُ التحليلات المصاحبة، بلا مسارِ قراءةٍ ثانٍ.
    ///
    /// لماذا يصنعُ الملفَ `.NET` لا الـ sidecar؟ لأنَّ صاحبَ القرارِ في هذه المنصةِ هو
    /// من يعرفُ «من طلبَ وما يملك»: اللوحةُ والمتصفّحُ والختمُ في سجلِّ التدقيقِ كلها
    /// هنا، وإعادةُ رسمِ الأرقامِ أصنافاً وسيطةً بينَ pandas وExcel تعني نسخةً ثانيةَ قد
    /// تختلفُ عن الأولى بصمتٍ لا يراهُ أحد. ما يقرأهُ الموظّفُ في الشاشةِ هو حرفياً ما
    /// يقرأهُ في الملفِ لأنَّ الرحلةَ واحدةً والبياناتُ تمرُّ كما هي.
    ///
    /// ثلاثُ نقاطٍ تحكمُ كلَّ خليةٍ هنا:
    /// 1. **لا عمودٌ مخفيٌّ ولا صمتٌ عن النقصِ.** عددُ الأسطرِ في الورقةِ يُعلَنُ في
    ///    «ملخّص»، و`truncated` من الـ sidecar يظهرُ سطراً لا تلميحاً: ملفٌ فيه ألفُ سطرٍ
    ///    من أربعةِ آلافٍ ليس «كلَّ شيءٍ»، ويجبُ أن يُقرأَ كذلكَ في بريدٍ بعدَ أسبوع.
    /// 2. **الأسماءُ عربيةٌ والقيمُ أرقاماً.** العمودُ يُسمّى كما تُسمّيه اللوحةُ، والرقمُ
    ///    يُكتبُ رقمًا لا نصّاً منسّقاً، لأنَّ من يفتحُ الملفَ يجمعُ ويقارنُ لا يقرأُ حروفاً.
    /// 3. **لا سرَّ في الورقةِ ولا عنوانَ اتصال.** `dsn` يُحذفُ قبلَ الوصولِ إلى هنا كما
    ///    في ردِّ اللوحةِ، والورقةُ لا تعرفُ مضيفاً ولا منفذاً: ملفٌ يخرجُ من النظامِ إلى
    ///    بريدٍ خارجي لا يجبُ أن يصفَ لهُ أينَ تعيشُ القاعدة.
    /// </summary>
    public class AnalyticsExcelService
    {
        public const string ContentType =
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        /// <summary>الأنواعُ المعلنةُ في نقطةِ الـ API: لا نوعٌ يُصدَّرُ بلا ورقةٍ معروفةٍ له.</summary>
        public static readonly string[] Kinds = { "hourly", "daily", "usage", "sessions", "churn" };

        private static readonly Dictionary<string, string> KindLabels = new()
        {
            ["hourly"] = "الاستهلاكُ الساعيّ",
            ["daily"] = "الاستهلاكُ اليوميّ",
            ["usage"] = "شذوذُ الاستهلاك",
            ["sessions"] = "أنماطُ الجلسات",
            ["churn"] = "تنبّؤُ الانقطاع",
        };

        // الأعمدةُ المقدَّمةُ في أوراقِ الرايات: النمطُ والفاعلُ والزمنُ أولاً، لأنَّ من
        // يفتحُ الملفَ يسألُ «مَن ومتى» قبلَ «بكم».
        private static readonly string[] Preferred =
        {
            "kind", "clientId", "username", "at", "startedAt", "stoppedAt", "severity",
            "bytes", "onlineSeconds", "sessions", "seconds", "count",
        };

        // التفسيرُ آخرُ عمودٍ دائماً: جملةٌ طويلةٌ في آخرِ السطرِ لا تقصُّ أرقامَ ما قبلَها.
        private const string WhyKey = "why";

        public AnalyticsExcelService()
        {
            // نفسُ سياقِ ExcelService القائمة: رخصةٌ غيرُ تجاريةٍ معلنةٌ في الكودِ،
            // بلا مفتاحِ سوقٍ يُشترى ولا ملفِ ترخيصٍ على القرص.
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        }

        public static bool Knows(string kind) => Array.IndexOf(Kinds, Normalize(kind)) >= 0;

        public static string Normalize(string kind) =>
            (kind ?? string.Empty).Trim().ToLowerInvariant();

        /// <summary>
        /// مصنفٌ كاملٌ من ردِّ الـ sidecar: ورقةُ أسطرٍ وورقةُ ملخّصٍ، وللنموذجِ وحدِهِ
        /// ورقتا مقاييسَ وأوزانٍ. الفراغُ يُصدَّرُ بأسماءِ أعمدتِهِ لا برفضٍ:
        /// «لم تسقطْ بطاقةٌ في النطاقِ» نتيجةُ قراءةٍ يجبُ أن تبقى في الملفِ لا في الحوارِ فقط.
        /// </summary>
        public byte[] Build(string kind, JsonElement? data, BranchScope scope, DateTime generatedAt)
        {
            var key = Normalize(kind);
            var root = data != null && data.Value.ValueKind == JsonValueKind.Object
                ? data.Value
                : Empty();

            using var pkg = new ExcelPackage();

            var sheet = pkg.Workbook.Worksheets.Add(SheetName(key));
            sheet.View.RightToLeft = true;
            var table = BuildTable(key, root);
            WriteTable(sheet, table);

            var summary = pkg.Workbook.Worksheets.Add("ملخّص");
            summary.View.RightToLeft = true;
            WriteHeader(summary, "البندُ", "القيمةُ");
            var row = 2;
            foreach (var pair in Summary(key, root, table.Rows.Count, scope, generatedAt))
                WriteRow(summary, row++, pair);

            if (key == "churn")
            {
                var metrics = pkg.Workbook.Worksheets.Add("مقاييسُ النموذجِ");
                metrics.View.RightToLeft = true;
                WriteMetrics(metrics, root);

                var weights = pkg.Workbook.Worksheets.Add("أوزانُ النموذجِ");
                weights.View.RightToLeft = true;
                WriteWeights(weights, root);
            }

            foreach (var ws in pkg.Workbook.Worksheets)
            {
                if (ws.Dimension != null) ws.Cells.AutoFitColumns();
            }

            return pkg.GetAsByteArray();
        }

        /// <summary>
        /// اسمُ الملفِ المرفقِ ASCII محضٌ: عنوانُ الردِّ لا يحملُ عربيةً آمنةً عبرَ كلِّ وكيل،
        /// والأرقامُ ثقافةٌ لا لغةٌ — بلا InvariantCulture قد يصلُ الملفُ بـ«٢٠٢٦١١٠٢» إلى
        /// بريدٍ لا يفتحُهُ أحدٌ لأنَّ الاسمَ خرجَ من آلةٍ لا من متصفّح.
        /// </summary>
        public static string FileName(string kind, DateTime generatedAt) =>
            $"sham-analytics-{Normalize(kind)}-{generatedAt.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}.xlsx";

        // ------------------------------------------------------------------ الأوراق

        private static string SheetName(string kind) => kind switch
        {
            "hourly" => "ساعي",
            "daily" => "يومي",
            "usage" => "شذوذُ الاستهلاك",
            "sessions" => "أنماطُ الجلسات",
            "churn" => "درجاتُ الخطر",
            _ => "بيانات",
        };

        private sealed class Sheet
        {
            public string[] Headers { get; init; } = Array.Empty<string>();
            public List<object[]> Rows { get; init; } = new();
        }

        private static Sheet BuildTable(string kind, JsonElement root) => kind switch
        {
            "hourly" => Buckets(root, "الساعة"),
            "daily" => Buckets(root, "اليوم"),
            "usage" => Flags(root, new[] { "clientId", "at", "bytes", "onlineSeconds", "sessions" }),
            "sessions" => Flags(root, new[] { "kind", "username", "clientId", "startedAt", "stoppedAt", "bytes", "seconds", "count" }),
            "churn" => Scores(root),
            _ => new Sheet(),
        };

        private static Sheet Buckets(JsonElement root, string timeLabel)
        {
            var rows = new List<object[]>();
            foreach (var b in Arr(root, "buckets"))
            {
                var bytesIn = Num(b, "bytesIn");
                var bytesOut = Num(b, "bytesOut");
                rows.Add(new object[]
                {
                    Str(b, "at"), Num(b, "onlineSeconds"), bytesIn, bytesOut,
                    (bytesIn ?? 0) + (bytesOut ?? 0), Num(b, "sessions"), Num(b, "clients"),
                });
            }
            return new Sheet
            {
                Headers = new[] { timeLabel, "ثوانٍ متصلة", "بايتٌ وارد", "بايتٌ صادر",
                                  "بايتٌ كليّ", "جلسات", "بطاقاتٌ نشطة" },
                Rows = rows,
            };
        }

        /// <summary>
        /// ورقةُ الراياتِ: أعمدتُها من اتحادِ مفاتيحِ الراياتِ نفسِها لا من قائمةٍ محفوظةٍ هنا.
        /// لو أُدرِجتِ الأسماءُ يدوياً لَأسقَطَ كلُّ حقلٍ تضيفُهُ الـ sidecar صامتاً من
        /// الملفِ — والتصديرُ الذي يُخفيُ عموداً أخطرُ من اللوحةِ الفارغةِ لأنّهُ يبدوُ كاملاً.
        /// </summary>
        private static Sheet Flags(JsonElement root, string[] preferred)
        {
            var items = Arr(root, "flags").ToList();
            var scalars = new List<string>();
            var nested = new List<string>();
            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in item.EnumerateObject())
                {
                    var target = p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? nested : scalars;
                    if (!target.Contains(p.Name, StringComparer.Ordinal)) target.Add(p.Name);
                }
            }

            var ordered = preferred.Where(k => scalars.Contains(k, StringComparer.Ordinal)).ToList();
            var rest = scalars
                .Where(k => !ordered.Contains(k, StringComparer.Ordinal) &&
                            !string.Equals(k, WhyKey, StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
            rest.AddRange(nested
                .Where(k => !ordered.Contains(k, StringComparer.Ordinal) &&
                            !rest.Contains(k, StringComparer.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal));
            ordered.AddRange(rest);
            if (scalars.Contains(WhyKey, StringComparer.Ordinal)) ordered.Add(WhyKey);

            // لا راياتِ البتّةَ لا تعني ورقةً بلا رؤوسٍ: الأعمدةُ المفضّلةُ تُكتبُ كما لو
            // كانَ هناك سطرٌ، لأنَّ الملفَ الفارغَ الذي لا رأسَ لهُ يظنُّهُ الفاتحُ عطباً.
            if (ordered.Count == 0)
                ordered = preferred.Concat(new[] { WhyKey }).ToList();

            var rows = new List<object[]>();
            foreach (var item in items)
                rows.Add(ordered.Select(k => Cell(item, k)).ToArray());

            return new Sheet { Headers = ordered.Select(Label).ToArray(), Rows = rows };
        }

        /// <summary>ورقةُ الدرجاتِ: سمةٌ لكلِ عمودٍ أعلنتُهُ النموذجُ نفسُهُ، لا لسمةٍ اخترعَها هنا.</summary>
        private static Sheet Scores(JsonElement root)
        {
            var features = StrArr(Prop(Prop(root, "model"), "features")).ToList();
            var rows = new List<object[]>();
            foreach (var s in Arr(root, "scores"))
            {
                var feats = Prop(s, "features");
                var cells = new List<object>
                {
                    Num(s, "clientId"), Direction(Str(s, "risk")), Num(s, "probability"),
                    YesNo(s, "atRisk"), Num(s, "threshold"), Num(s, "logOdds"),
                    Num(s, "silentDays"), Str(s, "lastActiveAt"), Reasons(s),
                };
                foreach (var f in features) cells.Add(feats == null ? null : Cell(feats.Value, f));
                rows.Add(cells.ToArray());
            }
            return new Sheet
            {
                Headers = new[] { "البطاقة", "نطاقُ الخطرِ", "احتمالُ الانقطاعِ", "تجاوزَ الحدَّ",
                                  "الحدُّ المستعملُ", "لوغاريتمُ النسبةِ", "أيامُ الصمتِ",
                                  "آخرُ نشاطٍ", "أسبابُ الدرجةِ" }
                    .Concat(features.Select(Label)).ToArray(),
                Rows = rows,
            };
        }

        private static readonly string[] MetricKeys =
        {
            "n", "baseRate", "accuracy", "precision", "recall", "f1",
            "auc", "averagePrecision", "brier", "meanPredicted", "threshold",
        };

        private static void WriteMetrics(ExcelWorksheet sheet, JsonElement root)
        {
            WriteHeader(sheet, new[] { "القياسُ على" }
                .Concat(MetricKeys.Select(Label))
                .Concat(new[] { "الخلطيةُ tp/fp/fn/tn", "معايرةُ الأرباعِ (متنبَّأٌ ← واقعٌ)" })
                .ToArray());

            var row = 2;
            var metrics = Prop(root, "metrics");
            if (metrics != null)
            {
                foreach (var side in new[] { "train", "test" })
                {
                    var m = Prop(metrics.Value, side);
                    if (m == null) continue;
                    var cells = new List<object>
                    {
                        side == "train" ? "التدريبُ (المقاطعُ القديمة)" : "القياسُ (المقاطعُ المتأخّرة)"
                    };
                    cells.AddRange(MetricKeys.Select(k => Cell(m.Value, k)));
                    cells.Add(Confusion(m.Value));
                    cells.Add(Calibration(m.Value));
                    WriteRow(sheet, row++, cells);
                }
            }

            var reference = Prop(root, "reference");
            if (reference == null) return;
            foreach (var p in reference.Value.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                var cells = new List<object> { "مرجعٌ ساذجٌ: " + ArabicRef(p.Name) };
                cells.AddRange(MetricKeys.Select(k => Cell(p.Value, k)));
                cells.Add(Confusion(p.Value));
                cells.Add(Str(p.Value, "note"));
                WriteRow(sheet, row++, cells);
            }
        }

        private static void WriteWeights(ExcelWorksheet sheet, JsonElement root)
        {
            WriteHeader(sheet, new[] { "السمةُ", "الوزنُ (معاملٌ على المُدرَّجِ)", "الاتجاهُ",
                                       "متوسّطُ التدريبِ", "انحرافُ التدريبِ" });

            var model = Prop(root, "model");
            if (model == null) return;
            var weights = Prop(model.Value, "weights");
            if (weights == null || weights.Value.ValueKind != JsonValueKind.Array) return;

            var scale = Prop(model.Value, "scale");
            var byName = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (scale != null && scale.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in scale.Value.EnumerateArray())
                {
                    var name = Str(s, "name");
                    if (name != null && !byName.ContainsKey(name)) byName[name] = s;
                }
            }

            var row = 2;
            foreach (var w in weights.Value.EnumerateArray())
            {
                var name = Str(w, "name");
                var s = name != null && byName.TryGetValue(name, out var hit) ? (JsonElement?)hit : null;
                WriteRow(sheet, row++, new List<object>
                {
                    Label(name), Num(w, "coefficient"), Direction(Str(w, "direction")),
                    s == null ? null : Cell(s.Value, "mean"), s == null ? null : Cell(s.Value, "std"),
                });
            }
        }

        // ------------------------------------------------------------------ الملخّص

        private static IEnumerable<object[]> Summary(string kind, JsonElement root, int rowCount,
            BranchScope scope, DateTime generatedAt)
        {
            yield return new object[] { "نوعُ التصديرِ", KindLabels.TryGetValue(kind, out var label) ? label : kind };
            yield return new object[] { "نطاقُ المراكزِ", ScopeText(scope) };

            var declared = Prop(root, "scope");
            if (declared != null) yield return new object[] { "النطاقُ كما طبّقتهُ الخدمةُ", TextCell(declared.Value) };
            if (Str(root, "from") != null) yield return new object[] { "من", Str(root, "from") };
            if (Str(root, "to") != null) yield return new object[] { "إلى", Str(root, "to") };
            if (Prop(root, "days") != null) yield return new object[] { "المدّةُ بالأيامِ", Num(root, "days") };
            if (Prop(root, "hours") != null) yield return new object[] { "المدّةُ بالساعاتِ", Num(root, "hours") };
            if (Str(root, "asOf") != null) yield return new object[] { "التدريجُ حتى", Str(root, "asOf") };
            if (Str(root, "grain") != null) yield return new object[] { "حبّةُ القراءةِ", Str(root, "grain") };
            yield return new object[] { "أسطرُ الورقةِ", rowCount };

            var totals = Prop(root, "totals");
            if (totals != null)
            {
                yield return new object[] { "مجموعُ البايتاتِ", Cell(totals.Value, "bytes") };
                yield return new object[] { "مجموعُ الثواني المتصلةِ", Cell(totals.Value, "onlineSeconds") };
                yield return new object[] { "عددُ البطاقاتِ في النطاقِ", Cell(totals.Value, "distinctClients") };
                yield return new object[] { "متوسّطُ السرعتِ (Mbps)", Cell(totals.Value, "avgMbps") };
            }

            var distribution = Prop(root, "distribution");
            if (distribution != null)
            {
                foreach (var key in new[] { "bytesP50", "bytesP95", "bytesP99", "bytesStd", "meanAbsDeviation" })
                    yield return new object[] { "توزيعُ البايتاتِ · " + Label(key), Cell(distribution.Value, key) };
                if (Str(distribution.Value, "peakAt") != null)
                    yield return new object[] { "الذروةُ عندَ", Str(distribution.Value, "peakAt") };
            }

            foreach (var group in new[] { "counts", "bands", "windows", "split", "scanned", "thresholds" })
            {
                var node = Prop(root, group);
                if (node == null || node.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var p in node.Value.EnumerateObject())
                    yield return new object[] { GroupLabel(group) + " · " + Label(p.Name), Cell(p.Value, null) };
            }

            if (Str(root, "status") != null) yield return new object[] { "حالةُ التحليلِ", Str(root, "status") };
            if (Str(root, "reason") != null)
                yield return new object[] { "السببُ كما أعلنَتهُ الخدمةُ", Str(root, "reason") };
            foreach (var warning in Arr(root, "warnings"))
                yield return new object[] { "تحذيرٌ", Readable(warning) };

            yield return new object[] { "قطعتِ الخدمةُ القراءةَ (truncated)", YesNo(root, "truncated") };
            yield return new object[] { "طريقةُ الوصولِ",
                "قراءةٌ فقط من طبقةِ التحليلِ — هذا الملفُ لا يكتبُ في أيِّ قاعدةٍ شيئاً" };
            yield return new object[] { "صُنِعَ في",
                generatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
        }

        private static string GroupLabel(string group) => group switch
        {
            "counts" => "عدّادٌ",
            "bands" => "نطاقُ خطرٍ",
            "windows" => "نافذةٌ",
            "split" => "انقسامٌ زمنيّ",
            "scanned" => "ما مُسحَ",
            "thresholds" => "عتبةٌ",
            _ => group,
        };

        // ------------------------------------------------------------------ الكتابةُ

        private static void WriteHeader(ExcelWorksheet sheet, params string[] headers)
        {
            for (var c = 0; c < headers.Length; c++) sheet.Cells[1, c + 1].Value = headers[c];
            using var range = sheet.Cells[1, 1, 1, Math.Max(1, headers.Length)];
            range.Style.Font.Bold = true;
            range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
            range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.FromArgb(0xEC, 0xB2, 0x12));
            range.Style.Font.Color.SetColor(System.Drawing.Color.FromArgb(0x1A, 0x1A, 0x1A));
        }

        private static void WriteRow(ExcelWorksheet sheet, int row, IEnumerable<object> cells)
        {
            // المحاذاةُ ليست سطرًا في الكودِ: ورقةٌ RTL تُحاذي نصَّها يميناً بنفسِها،
            // والرقمُ يبقى على يسارِ الخليةِ حتى لا يقرأَهُ أحدٌ نصًّا فيعمدَ إلى SUM.
            var column = 1;
            foreach (var value in cells)
            {
                sheet.Cells[row, column].Value = value;
                if (value is double) sheet.Cells[row, column].Style.Numberformat.Format = "0.####";
                column++;
            }
        }

        private static void WriteTable(ExcelWorksheet sheet, Sheet table)
        {
            WriteHeader(sheet, table.Headers);
            for (var r = 0; r < table.Rows.Count; r++) WriteRow(sheet, r + 2, table.Rows[r]);
        }

        // ------------------------------------------------------------------ قراءُ JSON

        private static JsonElement Empty()
        {
            using var doc = JsonDocument.Parse("{}");
            return doc.RootElement.Clone();
        }

        private static IEnumerable<JsonElement> Arr(JsonElement root, string name)
        {
            var node = Prop(root, name);
            if (node == null || node.Value.ValueKind != JsonValueKind.Array) return Enumerable.Empty<JsonElement>();
            return node.Value.EnumerateArray();
        }

        private static JsonElement? Prop(JsonElement root, string name) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var node)
                ? node
                : (JsonElement?)null;

        private static JsonElement? Prop(JsonElement? root, string name) =>
            root == null ? null : Prop(root.Value, name);

        private static string Str(JsonElement node, string name)
        {
            var p = Prop(node, name);
            return p == null || p.Value.ValueKind != JsonValueKind.String ? null : p.Value.GetString();
        }

        private static double? Num(JsonElement node, string name)
        {
            var p = Prop(node, name);
            if (p == null) return null;
            if (p.Value.ValueKind == JsonValueKind.Number) return p.Value.GetDouble();
            if (p.Value.ValueKind == JsonValueKind.String &&
                double.TryParse(p.Value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            return null;
        }

        /// <summary>رقمٌ إن كان رقماً، و«نعم/لا» إن كان علمًا، ونصٌّ مقروءٌ إن كان متشعّبًا.</summary>
        private static object Cell(JsonElement node, string name)
        {
            var p = name == null ? node : Prop(node, name);
            if (p == null) return null;
            return p.Value.ValueKind switch
            {
                JsonValueKind.Number => p.Value.GetDouble(),
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.True => "نعم",
                JsonValueKind.False => "لا",
                JsonValueKind.Null => null,
                _ => Readable(p.Value),
            };
        }

        private static object TextCell(JsonElement node) =>
            node.ValueKind == JsonValueKind.String ? node.GetString() : Readable(node);

        /// <summary>
        /// المتشعّبُ سطرٌ مقروءٌ لا JSON: «median=1200000; mad=40000» تُقرأُ في العمودِ،
        /// وأمّا أقواسُ JSON فيفضّلُ صاحبُ الملفِ ألّا تراها عينُهُ بعدَ الثانيةِ صباحاً.
        /// </summary>
        private static string Readable(JsonElement node) => node.ValueKind switch
        {
            JsonValueKind.Array => string.Join(" | ", node.EnumerateArray().Select(Readable)),
            JsonValueKind.Object => string.Join("؛ ", node.EnumerateObject()
                .Select(p => Label(p.Name) + "=" + Readable(p.Value))),
            JsonValueKind.String => node.GetString(),
            JsonValueKind.Number => node.GetDouble().ToString(CultureInfo.InvariantCulture),
            JsonValueKind.True => "نعم",
            JsonValueKind.False => "لا",
            _ => string.Empty,
        };

        private static string Reasons(JsonElement score)
        {
            var parts = new List<string>();
            foreach (var r in Arr(score, "reasons"))
            {
                var text = Str(r, "text");
                if (!string.IsNullOrWhiteSpace(text)) { parts.Add(text); continue; }
                var name = Str(r, "feature");
                if (name == null) continue;
                var contribution = Num(r, "contribution");
                parts.Add(contribution == null
                    ? Label(name)
                    : $"{Label(name)} ({contribution.Value.ToString(CultureInfo.InvariantCulture)})");
            }
            return parts.Count == 0 ? null : string.Join("؛ ", parts);
        }

        private static string Confusion(JsonElement metrics)
        {
            var c = Prop(metrics, "confusion");
            if (c == null || c.Value.ValueKind != JsonValueKind.Object) return null;
            return $"{Cell(c.Value, "tp")}/{Cell(c.Value, "fp")}/{Cell(c.Value, "fn")}/{Cell(c.Value, "tn")}";
        }

        private static string Calibration(JsonElement metrics)
        {
            var bins = Arr(metrics, "calibration").ToList();
            if (bins.Count == 0) return null;
            return string.Join("؛ ", bins.Select(b =>
                $"{Num(b, "predicted")?.ToString(CultureInfo.InvariantCulture)} ← " +
                $"{Num(b, "observed")?.ToString(CultureInfo.InvariantCulture)}"));
        }

        private static string Direction(string raw) => raw switch
        {
            "churn_up" => "يرفعُ احتمالَ الانقطاعِ",
            "churn_down" => "يخفضُ احتمالَ الانقطاعِ",
            "risk_up" => "يرفعُ الخطرَ",
            "risk_down" => "يخفضُ الخطرَ",
            "high" => "مرتفعٌ",
            "watch" => "تحتَ المراقبةِ",
            "ok" => "مقبولٌ",
            "unknown" => "غيرُ مصنّفٍ",
            "neutral" => "محايدٌ",
            null or "" => null,
            _ => raw,
        };

        private static string ArabicRef(string key) => key switch
        {
            "daysSinceLastAlone" => "صمتُ البطاقةِ وحدَهُ",
            "majorityClass" => "التنبّؤُ الثابتُ",
            _ => key,
        };

        private static object YesNo(JsonElement node, string name)
        {
            var p = Prop(node, name);
            if (p == null) return null;
            if (p.Value.ValueKind == JsonValueKind.True) return "نعم";
            if (p.Value.ValueKind == JsonValueKind.False) return "لا";
            return Cell(p.Value, null);
        }

        private static IEnumerable<string> StrArr(JsonElement? node) =>
            node != null && node.Value.ValueKind == JsonValueKind.Array
                ? node.Value.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())
                : Enumerable.Empty<string>();

        private static string ScopeText(BranchScope scope)
        {
            if (scope == null) return "النطاقُ مضبوطٌ داخلَ خدمةِ التحليلات";
            if (scope.Unrestricted) return "كلُّ المراكزِ (صلاحيةٌ غيرُ محصورة)";
            return scope.BranchIds.Count == 0
                ? "بلا مركزٍ مُسندٍ للموظّفِ — صفرَ سطرٍ متوقّعٌ لا عطبٌ"
                : "مراكزُ أرقامُها " + string.Join("، ", scope.BranchIds);
        }

        /// <summary>أسماءُ الأعمدةِ عربيةٌ كما في اللوحةِ، والمفتاحُ المجهولُ يمرُّ باسمِهِ لا يختفي.</summary>
        private static string Label(string key) => key switch
        {
            "kind" => "النمطُ",
            "clientId" => "البطاقةُ",
            "username" => "اسمُ الجلسةِ",
            "name" => "الاسمُ",
            "at" => "الوقتُ",
            "startedAt" => "بدايةُ الجلسةِ",
            "stoppedAt" => "نهايةُ الجلسةِ",
            "updated" => "آخرُ تحديثٍ",
            "severity" => "الخطورةُ",
            "why" => "التفسيرُ",
            "bytes" => "بايتاتٌ",
            "bytesIn" => "بايتٌ وارد",
            "bytesOut" => "بايتٌ صادر",
            "bytesPerActiveDay" => "بايتٌ لكلِ يومٍ نشط",
            "onlineSeconds" => "ثوانٍ متصلة",
            "seconds" => "ثوانٍ",
            "sessions" => "جلسات",
            "sessionsPerActiveDay" => "جلساتٌ لكلِ يومٍ نشط",
            "clients" => "بطاقاتٌ نشطة",
            "client" => "بطاقةٌ",
            "names" => "أسماءٌ",
            "rows" => "أسطرٌ",
            "count" => "عددٌ",
            "high" => "مرتفعٌ",
            "watch" => "تحتَ المراقبةِ",
            "ok" => "مقبولٌ",
            "bytesP50" => "الوسيطُ (P50)",
            "bytesP95" => "النسبةُ المئويّةُ P95",
            "bytesP99" => "النسبةُ المئويّةُ P99",
            "bytesStd" => "انحرافٌ معياريّ للبايتاتِ",
            "meanAbsDeviation" => "متوسّطُ الانحرافِ المطلقِ",
            "peakBytes" => "بايتاتُ الذروةِ",
            "risk" => "نطاقُ الخطرِ",
            "probability" => "احتمالُ الانقطاعِ",
            "threshold" => "الحدُّ",
            "logOdds" => "لوغاريتمُ النسبةِ",
            "silentDays" => "أيامُ الصمتِ",
            "lastActiveAt" => "آخرُ نشاطٍ",
            "activeDays" => "أيامٌ نشطة",
            "coverage" => "نسبةُ التغطيةِ",
            "daysSinceLast" => "أيامٌ منذُ آخرِ نشاطٍ",
            "activityTrend" => "اتّجاهُ النشاطِ",
            "longestGap" => "أطولُ صمتٍ داخلَ النافذةِ",
            "tenureDays" => "عمرُ البطاقةِ بالأيامِ",
            "coefficient" => "الوزنُ",
            "direction" => "الاتجاهُ",
            "mean" => "متوسّطٌ",
            "std" => "انحرافٌ معياريّ",
            "median" => "وسيطٌ",
            "iqr" => "المدى الربيعيّ",
            "mad" => "وسيطُ الانحرافاتِ المطلقةِ",
            "auc" => "منطقةُ ROC",
            "averagePrecision" => "المتوسّطُ الدقيق",
            "accuracy" => "الدقّةُ",
            "precision" => "الإحكامُ",
            "recall" => "الاسترجاعُ",
            "f1" => "f1",
            "brier" => "Brier",
            "meanPredicted" => "متوسّطُ التنبّؤِ",
            "baseRate" => "معدّلُ الانقطاعِ الأساسيّ",
            "n" => "عددُ الأسطرِ",
            "zScore" => "انحرافٌ معياريّ z",
            "robustZ" => "انحرافٌ معياريّ متين",
            "ratioToMedian" => "نسبةٌ إلى الوسيطِ",
            "baseline" => "الأساسُ",
            "baselineKind" => "نوعُ الأساسِ",
            "methods" => "الطرقُ التي اشتعلت",
            "scored" => "بطاقاتٌ مُدرَّجةٌ",
            "unscored" => "بطاقاتٌ لم تُدرَّج",
            "samples" => "مقاطعُ زمنية",
            "cutoffs" => "مقاطعُ زمنيةٌ مستعملة",
            "train" => "تدريبٌ",
            "trainShare" => "حصةُ التدريبِ",
            "strideDays" => "خطوةُ المقاطعِ",
            "observationDays" => "نافذةُ النظرِ",
            "labelDays" => "نافذةُ الحكمِ",
            "historyDays" => "تاريخٌ متاحٌ",
            "minHistoryDays" => "أقلُّ تاريخٍ",
            "temporal" => "زمنيٌّ؟",
            "splitAt" => "الفاصلُ الزمنيّ",
            "trainFrom" => "أولُ مقطعٍ مُعلِّمٍ",
            "trainTo" => "آخرُ مقطعٍ مُعلِّمٍ",
            "testFrom" => "أولُ مقطعٍ مقاسٍ عليهِ",
            "testTo" => "آخرُ مقطعٍ مقاسٍ عليهِ",
            "test" => "اختبارٌ",
            "churned" => "منقطعونَ في العيّنةِ",
            "critical" => "حرجةٌ",
            "warn" => "تحذيرٌ",
            "info" => "معلومةٌ",
            "total" => "الإجماليّ",
            "flap" => "فصلٌ متكرّر",
            "stale" => "جلسةٌ منسيّةٌ مفتوحة",
            "spike" => "قفزةُ استهلاكٍ",
            "ghost" => "اسمٌ بلا بطاقة",
            "unrestricted" => "نطاقٌ غيرُ محصورٍ؟",
            "branches" => "المراكزُ",
            _ => key,
        };
    }
}
