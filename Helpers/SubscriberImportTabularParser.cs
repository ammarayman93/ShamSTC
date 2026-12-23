using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OfficeOpenXml;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// قارئُ CSV/TSV/XLSX لمشترِكي RADIUS: يُنتج المستندَ نفسَهُ الذي يُنتجهُ محللُ JSON،
    /// فلا يُكرَّرُ عقدُ الدفعاتِ ولا تُلمَسُ القاعدةُ من هنا.
    ///
    /// ثلاثُ قواعدَ تحكمُ كلَّ خليةٍ:
    /// 1. **لا قيمةَ تُختلَعُ بصمتٍ.** رقمٌ غيرُ مفهومٍ خطأٌ معلنٌ بسطرِهِ، لأنَّ نصفَ
    ///    مشتركٍ يدخلُ المحفظةَ أسوأُ من ملفٍ مرفوضٍ كلِّهِ.
    /// 2. **الحالةُ العربيةُ تُترجَمُ إلى الحالاتِ الأربعِ** التي يعرفُها المستوردُ
    ///    (Active/Suspended/Expired/Archived): «نشط» نصٌّ لا يطابقُهُ فيُرفضُ صفٌّ بكمالِهِ.
    /// 3. **ما لا عمودَ لهُ يُشتقُّ ويُعلَنُ.** غيابُ عمودِ السماحِ يعني أنَّ الحالةَ هي
    ///    المرجعُ، وبقاءُ خليةٍ بلا خانةٍ يقابلُها — كلاهُما يُترَكُ تحذيراً لا استنتاجاً.
    ///
    /// التواريخُ لا تُعادُ قراءتُها هنا: الصيغةُ الخامُ تمرُّ كما هي إلى
    /// <c>SubscriberImportService</c> صاحبِ القوائمِ المعتمدةِ (dd/MM/yyyy قبلَ M/d/yyyy)،
    /// فمحاولةُ تفسيرٍ ثانيةٍ في طبقتينِ تعني تاريخينِ مختلفينِ للخليةِ نفسِها.
    /// </summary>
    public static class SubscriberImportTabularParser
    {
        private const int MaxReportedErrors = 200;

        static SubscriberImportTabularParser()
        {
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        }

        /// <summary>خانةٌ في المستندِ + ما يُسمّيها في ملفاتِ المشغّلينَ بالعربيةِ واللاتينيةِ.</summary>
        private static readonly (string Field, string Label, string[] Aliases)[] Columns =
        {
            ("portalId", "معرّف العميل في المصدر", new[]
            {
                "portalid", "id", "clientid", "code", "ref", "no", "number",
                "معرف", "معرّف", "المعرف", "المعرّف", "رقم", "رقمالعميل", "رقمالمشترك", "معرفالعميل", "معرفالعميل"
            }),
            ("username", "اسم المستخدم", new[]
            {
                "username", "user", "login", "accountname", "pppoe", "pppoeusername", "radiususername",
                "اسمالمتخدم", "اسمالمستخدم", "المستخدم", "مستخدم", "اسمالدخول", "الدخول"
            }),
            ("name", "اسم العميل", new[]
            {
                "name", "fullname", "clientname", "customername",
                "اسم", "الاسم", "اسمالعميل", "اسمالمشترك", "العميل", "المشترك", "اسمالكامل"
            }),
            ("phone", "الهاتف", new[]
            {
                "phone", "phonenumber", "mobile", "tel", "telephone", "cell",
                "هاتف", "الهاتف", "رقمالهاتف", "جوال", "الجوال", "رقمالجوال", "موبايل", "الموبايل", "هاتف2", "الهاتفالثاني"
            }),
            ("password", "كلمة مرور RADIUS", new[]
            {
                "password", "pass", "passwd", "pwd", "cleartextpassword", "radiuspassword",
                "كلمةالمرور", "كلمهالمرور", "المرور", "السر", "كلمةالسر", "باسورد"
            }),
            ("rate", "السرعة", new[]
            {
                "rate", "speed", "bandwidth", "download", "updown",
                "السرعة", "السرعه", "الحزمة", "سرعة", "السرعةالمفعلة"
            }),
            ("expireDate", "تاريخ الانتهاء", new[]
            {
                "expiredate", "expiry", "expire", "enddate", "validto", "validuntil", "expiration",
                "تاريخالانتهاء", "الانتهاء", "منتهى", "نهايةالاشتراك", "تاريخالنهاية", "الانتهاءالفعلي"
            }),
            ("status", "الحالة", new[]
            {
                "status", "state", "clientstatus", "accountstatus",
                "الحالة", "الحاله", "حالةالعميل", "حالةالحساب", "الوضع", "النشاط"
            }),
            ("sourceActive", "نشط في المصدر", new[]
            {
                "sourceactive", "active", "isactive",
                "نشط", "نشاط", "هلنشط"
            }),
            ("sourceStopped", "موقوف في المصدر", new[]
            {
                "sourcestopped", "stopped", "disabled", "isdisabled", "block", "blocked",
                "موقوف", "معطل", "معطّل", "مقطوع", "محجوب"
            }),
            ("sourceExpired", "منتهي في المصدر", new[]
            {
                "sourceexpired", "expired", "isexpired",
                "منتهي", "منتهى", "انتهي"
            }),
            ("accessAllowed", "السماح بالدخول", new[]
            {
                "accessallowed", "allowed", "allow", "access", "canconnect",
                "مسموح", "السماح", "السماحبالدخول", "دخول", "مسموحبالدخول"
            }),
            ("balance", "الرصيد", new[]
            {
                "balance", "legacybalance", "wallet",
                "الرصيد", "رصيد", "مدين"
            }),
            ("dueAmount", "الاستحقاق", new[]
            {
                "dueamount", "due", "amountdue", "outstanding", "arrears", "debt",
                "المستحقات", "الاستحقاق", "المطلوب", "الدين", "متاخرات", "المتأخرات"
            }),
            ("currency", "العملة", new[]
            {
                "currency", "cur", "money",
                "العملة", "عملة"
            }),
            ("nationalIdRaw", "الرقم الوطني", new[]
            {
                "nationalid", "nationalidraw", "idnumber", "idno", "citizenid",
                "الرقمالوطني", "رقمالوطني", "الهوية", "رقمالهوية", "الرقمالمدني"
            }),
            ("addressRaw", "العنوان", new[]
            {
                "address", "addressraw", "location", "street",
                "العنوان", "عنوان", "الموقع", "القرية", "البلدة"
            }),
            ("category", "التصنيف", new[]
            {
                "category", "group", "type", "class",
                "التصنيف", "الفئة", "المجموعة", "النوع"
            }),
            ("profile", "ملف RADIUS", new[]
            {
                "profile", "radiusprofile", "mktprofile",
                "بروفايل", "الملف", "ملفالمستخدم"
            }),
            ("maxSimUse", "الجلسات المتزامنة", new[]
            {
                "maxsimuse", "sim", "simultaneoususe", "sessions", "maxsessions", "simuse",
                "جلسات", "عددالجلسات", "جلساتمتزامنة"
            }),
            ("noStopAccount", "حساب بلا توقف", new[]
            {
                "nostopaccount", "nostop", "keepalive",
                "بلاايقاف", "بدونانقطاع", "بلاانقطاع"
            }),
            ("archivedAt", "تاريخ الأرشفة", new[]
            {
                "archivedat", "archiveddate", "deletedat",
                "تاريخالارشفة", "الارشفة", "تاريخالحذف"
            }),
            ("matchMethod", "طريقة المطابقة", new[]
            {
                "matchmethod", "match", "source",
                "طريقةالمطابقة", "المطابقة"
            }),
            ("sourceRow", "رقم صف المصدر", new[]
            {
                "sourcerow", "row", "rownumber", "line",
                "رقمالصف", "الصف", "سطر"
            }),
        };

        /// <summary>
        /// يقرأ الملف ويُرجع مستندَ استيرادٍ صالحًا للمحللِ والخدمةِ القائمتينِ.
        /// عيوبُ البنيةِ (صيغةٌ مجهولةٌ، رؤوسٌ ناقصةٌ، لا بياناتَ) استثناءٌ عربيٌّ صريحٌ؛
        /// وعيوبُ القيمِ تُجمَعُ في <see cref="SubscriberImportDocument.FormatErrors"/> لأنَّ
        /// صفًّا واحداً فاسداً لا يجبُ أن يُهدرَ قراءةَ ألفٍ صحيحَةٍ.
        /// </summary>
        public static SubscriberImportDocument Parse(string fileName, byte[] bytes, string source = null)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ArgumentException("ملف الاستيراد فارغ.");

            var ext = Path.GetExtension(fileName ?? "").Trim().ToLowerInvariant();
            var document = new SubscriberImportDocument
            {
                SchemaVersion = 1,
                Source = (source ?? "").Trim(),
                ExportedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                SourceHash = Convert.ToHexString(SHA256.HashData(bytes))
            };
            if (string.IsNullOrEmpty(document.Source))
                document.Source = ext == ".xlsx" ? "xlsx-import" : "csv-import";

            List<List<string>> grid;
            if (ext == ".xlsx") grid = XlsxGrid(bytes, document);
            else if (ext == ".csv" || ext == ".tsv" || ext == ".txt") grid = DelimitedGrid(bytes);
            else if (ext == ".xls")
                throw new ArgumentException("صيغة .xls القديمة غير مدعومة — احفظ الملف كـ .xlsx أو CSV.");
            else if (ext == ".json")
                throw new ArgumentException("ملف JSON يُقرأ بمحلله الخاص؛ هذا القارئ للصيغ الجدولية.");
            else
                throw new ArgumentException("صيغة غير مدعومة" + (string.IsNullOrEmpty(ext) ? "" : ": " + ext) +
                    " — المدعوم json أو csv أو tsv أو xlsx.");

            if (grid.Count == 0)
                throw new ArgumentException("الملف لا يحتوي أي سطر.");

            var header = grid[0];
            var columnOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var unmapped = new List<string>();
            for (var c = 0; c < header.Count; c++)
            {
                var field = FieldOf(header[c]);
                if (field == null)
                {
                    var label = Strip(header[c]);
                    if (!string.IsNullOrEmpty(label)) unmapped.Add(label);
                    continue;
                }
                // عمودانِ للخانةِ نفسِها: الأولُ يفوزُ والثانيُ يُعلَنُ، لأنَّ «السرعة» و«speed»
                // قد يختلفانِ، والصمتُ هنا يعني بياناتٍ تُرمى بلا علمِ أحدٍ.
                if (columnOf.ContainsKey(field))
                {
                    if (document.DefaultsApplied.Count < MaxReportedErrors)
                        document.DefaultsApplied.Add($"عمودان للخانة «{field}» في العنوانين {columnOf[field] + 1} و{c + 1}؛ الأيسر يُستخدم والأيمن متجاهَل.");
                    continue;
                }
                columnOf[field] = c;
            }

            var missing = new List<string>();
            foreach (var required in new[] { "portalId", "username", "name" })
                if (!columnOf.ContainsKey(required))
                    missing.Add(Columns.First(x => x.Field == required).Label);
            if (!columnOf.ContainsKey("status") && new[] { "sourceActive", "sourceStopped", "sourceExpired" }.All(f => !columnOf.ContainsKey(f)))
                missing.Add("الحالة (أو رايات نشط/موقوف/منتهي)");
            if (missing.Count > 0)
                throw new ArgumentException("أعمدة ناقصة في صف العناوين: " + string.Join("، ", missing) +
                    " — نزّل القالب من /subscriber-import/template.csv ليقرأ الملف كما يُتوقع.");

            for (var r = 1; r < grid.Count; r++)
            {
                var cells = grid[r];
                if (cells.All(string.IsNullOrWhiteSpace)) continue;
                document.Clients.Add(BuildRow(r, cells, columnOf, document));
            }

            if (document.Clients.Count == 0)
                throw new ArgumentException("الملف يحوي عناوين فقط بلا أي صف بيانات.");

            document.RowCount = document.Clients.Count;
            if (unmapped.Count > 0)
                document.DefaultsApplied.Add("أعمدة لا خانة لها في المستورد وتُركت بلا قراءة: " +
                    string.Join("، ", unmapped.Take(20)) + (unmapped.Count > 20 ? $" …و{unmapped.Count - 20} أخرى" : ""));
            if (!columnOf.ContainsKey("accessAllowed"))
                document.DefaultsApplied.Add("لا عمود «السماح بالدخول» في الملف؛ اعتُمدت الحالة وتاريخ الانتهاء مرجعين، فمن انتهت مدة صفه يبقى موقوفاً.");
            if (!columnOf.ContainsKey("password"))
                document.DefaultsApplied.Add("لا عمود كلمة مرور: كل صف غير مؤرشف سيُطلب فيه كلمة مرور قبل التطبيق.");

            return document;
        }

        // ============================ الصف ============================

        private static SubscriberImportRow BuildRow(
            int gridRowIndex, List<string> cells, Dictionary<string, int> columnOf, SubscriberImportDocument document)
        {
            var row = new SubscriberImportRow { SourceRow = gridRowIndex + 1 };
            string Text(string field) => columnOf.TryGetValue(field, out var i) && i < cells.Count ? Strip(cells[i]) : null;
            void Fail(string message)
            {
                if (document.FormatErrors.Count < MaxReportedErrors)
                    document.FormatErrors.Add($"سطر {gridRowIndex + 1}: {message}");
            }
            void Notice(string message)
            {
                if (document.DefaultsApplied.Count < MaxReportedErrors)
                    document.DefaultsApplied.Add($"سطر {gridRowIndex + 1}: {message}");
            }

            row.PortalId = Text("portalId");
            row.Username = Text("username");
            row.Name = Text("name");
            row.Phone = Text("phone");
            row.Password = Text("password");
            row.Rate = Text("rate");
            row.ExpireDate = Text("expireDate");
            row.ArchivedAt = Text("archivedAt");
            row.Profile = Text("profile");
            row.Category = Text("category");
            row.NationalIdRaw = Text("nationalIdRaw");
            row.AddressRaw = Text("addressRaw");
            row.MatchMethod = Text("matchMethod");

            row.Status = MapStatus(Text("status"), Notice);

            var active = ReadFlag(Text("sourceActive"), "نشط في المصدر", Fail);
            var stopped = ReadFlag(Text("sourceStopped"), "موقوف في المصدر", Fail);
            var expired = ReadFlag(Text("sourceExpired"), "منتهي في المصدر", Fail);
            row.SourceActive = active == true;
            row.SourceStopped = stopped == true;
            row.SourceExpired = expired == true;
            row.AccessAllowed = columnOf.ContainsKey("accessAllowed")
                ? ReadFlag(Text("accessAllowed"), "السماح بالدخول", Fail) == true
                : string.Equals(row.Status, "Active", StringComparison.OrdinalIgnoreCase);

            row.NoStopAccount = ReadFlag(Text("noStopAccount"), "حساب بلا توقف", Fail) == true;

            row.Currency = Text("currency");
            row.BalanceRaw = Text("balance");
            row.DueRaw = Text("dueAmount");
            row.Balance = ReadAmount(Text("balance"), "الرصيد", Fail);
            row.DueAmount = ReadAmount(Text("dueAmount"), "الاستحقاق", Fail);

            var maxSim = Text("maxSimUse");
            if (!string.IsNullOrEmpty(maxSim))
            {
                var digits = new string(maxSim.Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, out var parsed) && parsed >= 1) row.MaxSimUse = parsed.ToString();
                else row.MaxSimUse = maxSim;
            }

            var sourceRow = Text("sourceRow");
            if (!string.IsNullOrEmpty(sourceRow))
            {
                var digits = new string(sourceRow.Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, out var physical) && physical > 0) row.SourceRow = physical;
            }

            return row;
        }

        private static decimal ReadAmount(string text, string label, Action<string> fail)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0m;
            var value = LedgerImportParser.ParseAmount(text, out var error);
            if (error != null) fail($"{label}: {error}");
            return value;
        }

        /// <summary>
        /// الراياتُ ثلاثُ حالاتٍ لا حالتينِ: فارغٌ («لا رأيَ») يُقرأُ false، وقيمةٌ غيرُ مفهومةٍ
        /// خطأٌ — لأنَّ «ربما» في عمودِ السماحِ تعني خطاً يفتحُ على الهواءِ أو يغلقُ بلا سبب.
        /// </summary>
        private static bool? ReadFlag(string text, string label, Action<string> fail)
        {
            var s = text;
            if (string.IsNullOrWhiteSpace(s)) return false;
            switch (s.ToLowerInvariant())
            {
                case "1":
                case "true":
                case "t":
                case "y":
                case "yes":
                case "x":
                case "on":
                case "نعم":
                case "صح":
                case "اجل":
                case "أجل":
                case "موافق":
                case "مسموح":
                case "نشط":
                case "مفعلا":
                case "مفعّل":
                    return true;
                case "0":
                case "false":
                case "f":
                case "n":
                case "no":
                case "off":
                case "لا":
                case "لأ":
                case "مرفوض":
                case "غير مسموح":
                    return false;
                case "-":
                case "--":
                case "—":
                case "–":
                case "n/a":
                case "null":
                    return false;
                default:
                    fail($"{label}: قيمة غير مفهومة «{Truncate(s, 40)}»؛ المقبول نعم/لا أو 1/0.");
                    return false;
            }
        }

        private static readonly Dictionary<string, string> StatusMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["active"] = "Active",
            ["connected"] = "Active",
            ["online"] = "Active",
            ["جديد"] = "Active",
            ["نشط"] = "Active",
            ["نشاط"] = "Active",
            ["مفعل"] = "Active",
            ["مفعّل"] = "Active",
            ["مشترك"] = "Active",
            ["suspended"] = "Suspended",
            ["disabled"] = "Suspended",
            ["blocked"] = "Suspended",
            ["موقوف"] = "Suspended",
            ["معطل"] = "Suspended",
            ["معطّل"] = "Suspended",
            ["مقطوع"] = "Suspended",
            ["محجوب"] = "Suspended",
            ["expired"] = "Expired",
            ["منتهي"] = "Expired",
            ["منتهى"] = "Expired",
            ["archived"] = "Archived",
            ["archive"] = "Archived",
            ["deleted"] = "Archived",
            ["cancelled"] = "Archived",
            ["canceled"] = "Archived",
            ["مؤرشف"] = "Archived",
            ["مؤرشفة"] = "Archived",
            ["ارشفة"] = "Archived",
            ["ملغي"] = "Archived",
            ["ملغى"] = "Archived",
            ["قديم"] = "Archived",
        };

        /// <summary>
        /// معجمُ الحالةِ الواحدُ في النظامِ: يقرؤهُ الملفُ الواردُ وتكتبُهُ اللوحةُ الصادِرة،
        /// فقيمةٌ لا يعرفُها لا تُختلَعُ بل تمرُّ كما هي ليُعلنَ صاحبُها خطأهُ.
        /// </summary>
        public static string MapStatus(string text, Action<string> notice = null)
        {
            var s = text;
            if (string.IsNullOrWhiteSpace(s)) return s;
            var normalized = s.Trim().TrimEnd('.');
            if (StatusMap.TryGetValue(normalized, out var mapped)) return mapped;
            if (normalized is "Active" or "Suspended" or "Expired" or "Archived") return normalized;
            notice?.Invoke($"الحالة «{Truncate(s, 40)}» ليست من الحالات المعروفة (Active/Suspended/Expired/Archived)؛ حُفظت كما وردت لترفضها المعاينة.");
            return s;
        }

        // ============================ الوسائط ============================

        private static string FieldOf(string header)
        {
            foreach (var column in Columns)
                if (LedgerImportColumns.Is(header, column.Aliases)) return column.Field;
            return null;
        }

        private static List<List<string>> DelimitedGrid(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            stream.Position = 0;
            string text;
            using (var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
                text = reader.ReadToEnd();
            return LedgerImportParser.SplitDelimited(text, out _);
        }

        private static List<List<string>> XlsxGrid(byte[] bytes, SubscriberImportDocument document)
        {
            var grid = new List<List<string>>();
            using var stream = new MemoryStream(bytes, writable: false);
            using var package = new ExcelPackage(stream);
            var sheet = package.Workbook.Worksheets.FirstOrDefault();
            if (sheet?.Dimension == null)
                throw new ArgumentException("لا توجد بيانات في ورقة Excel.");

            int cols = sheet.Dimension.End.Column;
            for (int r = sheet.Dimension.Start.Row; r <= sheet.Dimension.End.Row; r++)
            {
                var rowCells = new List<string>(cols);
                for (int c = 1; c <= cols; c++)
                {
                    var cell = sheet.Cells[r, c];
                    // الخليةُ المؤرّخةُ رقمٌ في الملفِ وعرضٌ في الشاشةِ: من أخذَ العرضَ أخذَ
                    // «15/01/2027» أو «١٥/٠١/٢٠٢٧» بحسبِ لغةِ الويندوز، فصارَ التاريخُ واحداً
                    // وقراءتُهُ two. القيمةُ تُؤخَذُ، والعرضُ يُترَكُ لصاحبِهِ.
                    rowCells.Add(cell.Value switch
                    {
                        DateTime date => date.ToString("yyyy-MM-dd HH:mm:ss"),
                        DateTimeOffset offset => offset.DateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                        var value when IsDateStyled(cell.Style.Numberformat.Format, value) =>
                            DateTime.FromOADate(
                                Convert.ToDouble(value, CultureInfo.InvariantCulture))
                                .ToString("yyyy-MM-dd HH:mm:ss"),
                        _ => cell.Text
                    });
                }
                grid.Add(rowCells);
            }
            if (package.Workbook.Worksheets.Count > 1)
                document.DefaultsApplied.Add($"ملف Excel يحوي {package.Workbook.Worksheets.Count} أوراق؛ قُرئت الورقة «{sheet.Name}» وحدها.");
            return grid;
        }

        /// <summary>
        /// رقمٌ في خليّةٍ صيغتُها تقويميّةٌ تاريخٌ لا عدَد: الصيغةُ المعتبرةُ تحملُ y أو h أو s
        /// أو d مع m، أمَّا النصُّ المحجوزُ بعلامقتينِ والأقواسُ ([h] للعدِّ و«"dd"») فتُطرَحُ
        /// قبلَ القرار. والمدى محجوزٌ لتقويمٍ عقلٍ (1900–9999) كي لا يُقرأَ رقمُ هاتفٍ سنة.
        /// </summary>
        private static bool IsDateStyled(string format, object value)
        {
            if (string.IsNullOrEmpty(format)) return false;
            if (value is not (byte or sbyte or short or ushort or int or uint or long or double or decimal))
                return false;

            var stripped = RxQuotedOrBracketed.Replace(format, "");
            if (stripped.Length == 0) return false;
            var lower = stripped.ToLowerInvariant();
            if (!(lower.Contains('y') || lower.Contains('h') || lower.Contains('s') ||
                  (lower.Contains('d') && lower.Contains('m')))) return false;

            var serial = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return serial >= 1d && serial <= 2958465d;
        }

        private static readonly System.Text.RegularExpressions.Regex RxQuotedOrBracketed =
            new("\"[^\"]*\"|\\[[^\\]]*\\]|@", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string Strip(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            // سيقُ الكاتبِ (AntiFormula) لا حرفٌ من البياناتِ: ملفٌّ يُصدَّرُ ثمَّ يُستورَدُ
            // لا يجوزُ أن يربحَ أو يخسرَ محرفاً في الرحلةِ — والشرطُ هنا مرآةُ شرطِ الكتابةِ.
            if (trimmed.Length > 1 && trimmed[0] == '\'' &&
                (trimmed[1] is '=' or '+' or '@' || trimmed[1] == '-' && trimmed.Length > 2 && !char.IsDigit(trimmed[2])))
                trimmed = trimmed[1..];
            if (trimmed is "-" or "--" or "—" or "–" ||
                string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "n/a", StringComparison.OrdinalIgnoreCase)) return null;
            return trimmed;
        }

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
    }
}
