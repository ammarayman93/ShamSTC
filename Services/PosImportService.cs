using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// استيراد المواد من قاعدة ShamTechPOS: ملف SQLite واحد هو local_pos.db (أو نسخة
    /// ShamTechPOS-backup-*.db المصدَّرة من داخل البرنامج).
    ///
    /// لماذا لا يُقرأ المخطط بجملة ثابتة؟ لأنه يختلف بين إصدارات البرنامج. قياس واقعي
    /// على ملفات هذا الجهاز: 1.3.0 تحمل جدول ProductImages وعمود Description، و1.4.4
    /// بلا جدول صور إطلاقاً، وملف أوسط يحمل Description ملحقاً بآخر الأعمدة بعد ALTER.
    /// لذا كل عمود يُطلب بالاسم بعد PRAGMA table_info، ولا ترتيب أعمدة مفترض.
    /// </summary>
    public class PosImportService
    {
        public const long MaxFileBytes = 200L * 1024 * 1024;

        // الصور تُخزَّن base64 في عمود longtext داخل قاعدة المنصة: صورة 5 ميغا تصبح
        // ~6.7 ميغا في كل نسخة احتياطية. ما يكبر على هذا الحد يتجاهله الاستيراد ويُبلِّغ.
        private const int MaxImageBytes = 2 * 1024 * 1024;
        private const int SaveChunk = 50;

        private static readonly byte[] SqliteMagic = System.Text.Encoding.ASCII.GetBytes("SQLite format 3");

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly StockService _stock;
        // ملفُ POS هوَ أصلُ أكثرِ الأرقامِ في البطاقاتِ اليومَ: إن لم يُشهَدْ عليهِ عندَ
        // الكتابةِ بقيَ كلُّ ربحٍ مبنيٍّ عليهِ رقماً بلا مصدرٍ — وهوَ عينُ ما علَّقَ 2026.
        private readonly CostProvenanceService _cost;

        public PosImportService(AppDbContext context, AuditService audit, StockService stock,
            CostProvenanceService cost)
        {
            _context = context;
            _audit = audit;
            _stock = stock;
            _cost = cost;
        }

        public async Task<PosImportResult> ImportAsync(Stream upload, string sourceName,
            bool apply, bool updateMatched, int? userId = null)
        {
            var result = new PosImportResult { SourceName = sourceName };
            BackupTempFiles.SweepStale();
            var temp = BackupTempFiles.Create("pos", ".db");

            try
            {
                // الوسيطُ الذي يردُهُ Createُ موجودٌ فارغٌ حقّاً، فFileMode.CreateNew فوقَهُ
                // استثناءُ «الملفُّ موجودٌ» في أوّلِ استيرادٍ حيٍّ — الكتابةُ على الموجودِ لا إنشاؤُه.
                using (var fs = new FileStream(temp, FileMode.Open, FileAccess.Write, FileShare.None))
                    await upload.CopyToAsync(fs);

                var head = ReadHeader(temp);
                if (head == null)
                    return result.Fail($"الملف أكبر من {MaxFileBytes / 1024 / 1024} ميغابايت — صدّر نسخة احتياطية من داخل ShamTechPOS وأرسلها");
                if (!head.Take(15).SequenceEqual(SqliteMagic))
                    return result.Fail("هذا ليس ملف قاعدة SQLite. الاختصار (`.lnk`) ليس قاعدة بيانات — انسخ local_pos.db نفسه.");
                if (head[18] == 2 || head[19] == 2)
                {
                    result.WalMode = true;
                    result.Warnings.Add("القاعدة تعمل بوضع WAL: إن نُسخ الملف والبرنامج مفتوح فقد لا تكون آخر الحركات داخله. أغلق ShamTechPOS ثم أعد النسخ، أو استخدم نسخة احتياطية من داخله.");
                }

                using (var conn = new SqliteConnection($"Data Source={temp};Mode=ReadOnly"))
                {
                    await conn.OpenAsync();

                    ReadProducts(conn, result);
                    if (!result.Ok) return result;

                    await ClassifyAsync(result, updateMatched);
                    if (!result.Ok) return result;

                    if (apply)
                    {
                        LoadImages(conn, result);
                        await ApplyAsync(result, userId);
                    }
                    else
                    {
                        result.Applied = false;
                    }
                }
            }
            catch (SqliteException ex)
            {
                return result.Fail("تعذّرت قراءة ملف ShamTechPOS: " + ex.Message);
            }
            catch (IOException ex)
            {
                return result.Fail("تعذّر حفظ الملف المؤقت للاستيراد: " + ex.Message);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                DeleteTemp(temp);
            }

            return result;
        }

        private static byte[] ReadHeader(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > MaxFileBytes) return null;
            var head = new byte[20];
            var read = fs.Read(head, 0, head.Length);
            return read < head.Length ? new byte[0] : head;
        }

        private void ReadProducts(SqliteConnection conn, PosImportResult result)
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var probe = conn.CreateCommand())
            {
                probe.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND lower(name)='products'";
                if (probe.ExecuteScalar() == null)
                {
                    result.Fail("لا جدول Products في هذا الملف — تأكد أنه local_pos.db الخاص بشام تك بوس.");
                    return;
                }
                probe.CommandText = "PRAGMA table_info(Products)";
                using var rd = probe.ExecuteReader();
                while (rd.Read()) columns.Add(rd.GetString(1));
            }

            result.HasDescriptionColumn = columns.Contains("Description");
            result.HasImagesTable = TableExists(conn, "ProductImages");

            if (!columns.Contains("Name"))
            {
                result.Fail("جدول Products في هذا الملف بلا عمود Name — نسخة غير معروفة.");
                return;
            }

            var wanted = new List<string> { "Name" };
            foreach (var c in new[] { "Barcode", "PurchasePrice", "SalePrice", "StockQuantity", "MinAlertLevel" })
                if (columns.Contains(c)) wanted.Add(c);
            if (result.HasDescriptionColumn) wanted.Add("Description");
            if (result.HasImagesTable) wanted.Add("Id");

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT {string.Join(", ", wanted.Select(c => $"\"{c}\""))} FROM \"Products\" ORDER BY rowid";
                using var rd = cmd.ExecuteReader();
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < rd.FieldCount; i++) map[rd.GetName(i)] = i;

                while (rd.Read())
                {
                    var row = new PosImportRow
                    {
                        Row = result.PosRows.Count + 1,
                        Name = Text(rd, map, "Name"),
                        Barcode = Text(rd, map, "Barcode"),
                        Cost = Number(rd, map, "PurchasePrice", result),
                        Price = Number(rd, map, "SalePrice", result),
                        Stock = Math.Round(Number(rd, map, "StockQuantity", result), 3),
                        MinAlert = (int?)OptionalNumber(rd, map, "MinAlertLevel", result),
                        Description = Text(rd, map, "Description"),
                        PosId = result.HasImagesTable ? Text(rd, map, "Id") : null,
                    };
                    result.PosRows.Add(row);
                }
            }

            if (result.HasImagesTable) ReadImageSizes(conn, result);

            if (result.PosRows.Count == 0)
                result.Warnings.Add("لم يجد الملف أي مادة في جدول Products.");
            if (result.UnparsedNumbers > 0)
                result.Warnings.Add($"{result.UnparsedNumbers} قيمة رقمية بصيغة لم تُفهم — أُخذت صفراً. راجع الأسعار في الجدول أدناه قبل الاعتماد.");
            if (!result.HasImagesTable)
                result.Warnings.Add("لا جدول ProductImages في هذا الإصدار — المواد والباركود تُستورد، والصور تبقى في جهاز المحاسبة.");
            if (!result.HasDescriptionColumn)
                result.Warnings.Add("لا عمود Description في هذا الإصدار — لن يُنقل الوصف.");
        }

        /// <summary>
        /// أحجام الصور تُقرأ بـ length(Data) لا بالبيانات: المعاينة تحتاج أن تعرف كم صورة
        /// وستُنقل، لا أن تفكّ ميغابايت في الذاكرة لكل معاينة.
        /// </summary>
        private static void ReadImageSizes(SqliteConnection conn, PosImportResult result)
        {
            var byId = new Dictionary<string, PosImportRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in result.PosRows)
                if (!string.IsNullOrEmpty(r.PosId)) byId[r.PosId] = r;
            if (byId.Count == 0) return;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ProductId, length(Data) FROM ProductImages";
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                if (rd.IsDBNull(0)) continue;
                var id = rd.GetString(0);
                if (!byId.TryGetValue(id, out var row)) continue;
                row.ImageBytes = rd.IsDBNull(1) ? 0 : (int)rd.GetInt64(1);
            }

            foreach (var row in result.PosRows)
            {
                if (row.ImageBytes == 0) continue;
                if (row.ImageBytes > MaxImageBytes)
                    row.ImageNote = $"صورة {(double)row.ImageBytes / 1024 / 1024:0.#} ميغابايت — تتجاوز {MaxImageBytes / 1024 / 1024} ميغابايت فتُتجاهل";
                else
                    row.WantImage = true;
            }

            result.ImagesFound = result.PosRows.Count(r => r.WantImage);
        }

        /// <summary>تحميل بيانات الصور للأسطر التي ستُكتب فعلاً، واحداً بعد الآخر.</summary>
        private static void LoadImages(SqliteConnection conn, PosImportResult result)
        {
            var targets = result.PosRows.Where(r => r.WantImage && (r.Action == "create" || r.Action == "update")).ToList();
            if (targets.Count == 0) return;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Data, ContentType FROM ProductImages WHERE ProductId = $id LIMIT 1";
            var p = cmd.CreateParameter();
            p.ParameterName = "$id";
            cmd.Parameters.Add(p);

            foreach (var row in targets)
            {
                p.Value = row.PosId;
                byte[] bytes = null;
                string type = null;
                using (var rd = cmd.ExecuteReader())
                {
                    if (rd.Read())
                    {
                        if (!rd.IsDBNull(0)) bytes = rd.GetFieldValue<byte[]>(0);
                        if (!rd.IsDBNull(1)) type = rd.GetString(1);
                    }
                }
                row.ImageData = ToDataUrl(bytes, type);
                if (row.ImageData == null)
                {
                    row.WantImage = false;
                    row.ImageNote = bytes == null ? "الصورة غير موجودة" : "صيغة صورة غير معروفة";
                }
            }

            result.ImagesFound = result.PosRows.Count(r => r.WantImage);
        }

        /// <summary>النوع من محتوى الصورة لا من العمود: ملفات قديمة تكتب image/* لصيغ مختلفة.</summary>
        private static string ToDataUrl(byte[] b, string declared)
        {
            if (b == null || b.Length < 12) return null;
            string mime =
                b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg" :
                b[0] == 0x89 && b[1] == 0x50 ? "image/png" :
                b[0] == 0x47 && b[1] == 0x49 ? "image/gif" :
                b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50 ? "image/webp" :
                null;
            if (mime == null) return null;
            return $"data:{mime};base64,{Convert.ToBase64String(b)}";
        }

        private async Task ClassifyAsync(PosImportResult result, bool updateMatched)
        {
            var existing = await _context.Products.AsNoTracking()
                .Select(p => new { p.Id, p.Name, p.Barcode, p.Quantity, p.SellPrice, p.IsActive })
                .ToListAsync();

            var byBarcode = new Dictionary<string, ExistingMaterial>(StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, ExistingMaterial>(StringComparer.OrdinalIgnoreCase);
            var doubledNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in existing)
            {
                var name = (p.Name ?? "").Trim();
                var barcode = (p.Barcode ?? "").Trim();
                var m = new ExistingMaterial
                {
                    Id = p.Id, Name = name, Stock = p.Quantity, Price = p.SellPrice, Disabled = !p.IsActive
                };
                if (barcode.Length > 0 && !byBarcode.ContainsKey(barcode)) byBarcode[barcode] = m;
                if (name.Length > 0)
                {
                    if (byName.ContainsKey(name)) { doubledNames.Add(name); byName.Remove(name); }
                    else byName[name] = m;
                }
            }
            foreach (var n in doubledNames) byName.Remove(n);
            result.AmbiguousNames = doubledNames.Count;

            var seenBarcode = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in result.PosRows)
            {
                var name = (row.Name ?? "").Trim();
                var barcode = (row.Barcode ?? "").Trim();

                if (name.Length == 0) { row.Action = "skip"; row.Reason = "بلا اسم"; continue; }
                if (name.Length > 200) { row.Action = "skip"; row.Reason = "الاسم أطول من 200 حرف"; continue; }
                row.Name = name;

                // اسم أو باركود مكرر داخل الملف نفسه: الثاني بلا معنى، وإلا دخلت المادة مرتين.
                if ((barcode.Length > 0 && !seenBarcode.Add(barcode)) || !seenName.Add(name))
                {
                    row.Action = "skip";
                    row.Reason = "مكررة داخل الملف";
                    continue;
                }

                ExistingMaterial match = null;
                if (barcode.Length > 0) byBarcode.TryGetValue(barcode, out match);
                if (match == null) byName.TryGetValue(name, out match);

                if (match == null)
                {
                    row.Action = "create";
                    continue;
                }

                row.MatchedId = match.Id;
                row.OldStock = match.Stock;
                row.OldPrice = match.Price;
                if (!updateMatched)
                {
                    row.Action = "skip";
                    row.Reason = match.Disabled ? "موجودة ومعطّلة" : "موجودة مسبقاً";
                    continue;
                }
                row.Action = "update";
                if (match.Disabled) row.Reason = "معطّلة — تُحدَّث بلا تفعيل";
            }

            result.Total = result.PosRows.Count;
            result.WillCreate = result.PosRows.Count(r => r.Action == "create");
            result.WillUpdate = result.PosRows.Count(r => r.Action == "update");
            result.Skipped = result.Total - result.WillCreate - result.WillUpdate;

            // سعر صفر معناه مادة تدخل متجر العميل بلا ثمن: الاستيراد سليم تقنياً، لكن
            // القرار تجاري ولا يُترك ليُكتشف بعد أن يضغط العميل «أضف إلى السلة».
            result.Unpriced = result.PosRows.Count(r => r.Action != "skip" && r.Price <= 0);
            if (result.Unpriced > 0)
                result.Warnings.Add(
                    $"{result.Unpriced} مادة بلا سعر بيع من أصل {result.WillCreate + result.WillUpdate} — تظهر في المتجر بصفر. عبّئ الأسعار من «بطاقة المادة» قبل فتح المتجر للعملاء.");
        }

        private async Task ApplyAsync(PosImportResult result, int? userId)
        {
            var inventoryAccountId = await _context.Accounts
                .Where(a => a.Code == "1-1-3").Select(a => (int?)a.Id).FirstOrDefaultAsync();
            var revenueAccountId = await _context.Accounts
                .Where(a => a.Code == "4-1-1").Select(a => (int?)a.Id).FirstOrDefaultAsync();

            var codes = new HashSet<string>(await _context.Products
                .Where(p => p.Code != null).Select(p => p.Code).ToListAsync(), StringComparer.OrdinalIgnoreCase);
            var nextCode = 1;
            string NextCode()
            {
                while (true)
                {
                    var c = $"MAT-{nextCode:D5}";
                    nextCode++;
                    if (codes.Add(c)) return c;
                }
            }

            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var pending = 0;
                var touched = new List<Product>();
                // «قبلَ كمَ كانَ؟» تُسألُ هنا لا بعدَ الحفظِ: بعدَهُ صارَ الرقمُ القديمُ
                // في ذاكرةِ المتتبِّعِ هوَ الجديدَ، والشاهدُ الذي لا يعرفُ ما بدَّلَ شهادةٌ
                // على شيءٍ لا يُعرَفُ.
                var revalued = new List<(Product Product, decimal? CostBefore)>();
                foreach (var row in result.PosRows.Where(r => r.Action == "create" || r.Action == "update"))
                {
                    Product product;
                    if (row.Action == "update")
                    {
                        product = await _context.Products.FindAsync(row.MatchedId);
                        if (product == null)
                        {
                            row.Action = "skip"; row.Reason = "اختفت المادة أثناء الاستيراد";
                            result.WillUpdate--;
                            continue;
                        }
                    }
                    else
                    {
                        product = new Product
                        {
                            Code = NextCode(),
                            Unit = "قطعة",
                            // لا PriceCurrency هنا عمداً: دفترُ POS المستورَد كلُّه ليرة،
                            // والفراغ يُقرأ ليرةً — ووسمُ المستورد دولاراً يُضاعف أسعاراً قديمة.
                            InventoryAccountId = inventoryAccountId,
                            RevenueAccountId = revenueAccountId,
                            IsActive = true,
                            CreatedAt = DateTime.Now,
                        };
                        _context.Products.Add(product);
                    }

                    product.Name = row.Name;
                    if (!string.IsNullOrWhiteSpace(row.Barcode)) product.Barcode = row.Barcode.Trim();
                    var costBefore = row.Action == "update" ? product.CostPrice : (decimal?)null;
                    product.CostPrice = row.Cost;
                    if (costBefore == null ? product.CostPrice > 0m : costBefore.Value != product.CostPrice)
                        revalued.Add((product, costBefore));
                    product.SellPrice = row.Price;
                    product.Quantity = row.Stock;
                    if (row.MinAlert.HasValue) product.MinStockAlert = row.MinAlert;
                    if (result.HasDescriptionColumn) product.Description = row.Description;
                    if (row.WantImage && row.ImageData != null)
                    {
                        product.Image = row.ImageData;
                        result.ImagesWritten++;
                    }
                    product.UpdatedAt = DateTime.Now;
                    touched.Add(product);

                    if (++pending % SaveChunk == 0) await _context.SaveChangesAsync();
                }

                await _context.SaveChangesAsync();

                // الملفُ شاهدٌ باسمِهِ لا يدٌ مجهولةٌ: رقمٌ دخلَ البطاقةَ من ملفٍ يُذكَرُ
                // معهُ اسمُهُ والفاعلُ والساعةُ، ويبقى «تقديرياً» لأنَّ دفترَ النظامِ
                // القديمِ ليسَ فاتورةَ شراءٍ — اليقينُ دعوى مستندٍ لا دعوى رقمٍ.
                foreach (var (product, before) in revalued)
                    await _cost.RecordAsync(product, before, CostConfidence.Estimated, "Import",
                        result.SourceName, CostWriteBasis.Direct, userId,
                        note: "استيرادُ ملفِ POS", save: false, audit: false);

                // الملف هو صاحب الرقم هنا: البطاقة كُتبت بكمية النظام القديم، فتُبنى
                // لها حركة «استيراد» بدل أن يبقى الرصيد بلا مصدر في السجل.
                foreach (var product in touched)
                    await _stock.AlignToAsync(product, null, "Import",
                        $"رصيد مستورد من {result.SourceName}", null, adoptLegacy: false);

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                result.Applied = true;
                result.Created = result.PosRows.Count(r => r.Action == "create");
                result.Updated = result.PosRows.Count(r => r.Action == "update");
                result.Skipped = result.Total - result.Created - result.Updated;

                await _audit.Log("ImportShamTechPOS", "Product", 0,
                    $"ملف {result.SourceName}: {result.Created} مادة جديدة، {result.Updated} محدّثة، " +
                    $"{result.Skipped} متجاهَلة، {result.ImagesWritten} صورة");
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                // EF لا يعيد الكيانات المتتبَّعة إلى حالتها عند التراجع: بلا Clear تتكرر في أي حفظ لاحق.
                _context.ChangeTracker.Clear();
                result.Fail("تعذّر إتمام الاستيراد، ولم تُحفظ أي مادة: " + ex.Message);
                result.Applied = false;
                await _audit.Log("ImportShamTechPOS", "Product", 0,
                    $"ملف {result.SourceName}: فشل — {ex.Message}", "Failed");
            }
        }

        private static bool TableExists(SqliteConnection conn, string table)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND lower(name)=lower($n)";
            var p = cmd.CreateParameter();
            p.ParameterName = "$n";
            p.Value = table;
            cmd.Parameters.Add(p);
            return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        private static string Text(SqliteDataReader rd, Dictionary<string, int> map, string col)
            => map.TryGetValue(col, out var i) && !rd.IsDBNull(i) ? rd.GetValue(i)?.ToString() : null;

        private static decimal Number(SqliteDataReader rd, Dictionary<string, int> map, string col,
            PosImportResult result)
            => OptionalNumber(rd, map, col, result) ?? 0m;

        /// <summary>
        /// قياس على نسخة ShamTechPOS-backup-20261123-151626.db: كل قيم PurchasePrice و
        /// SalePrice الستّ والأربعمئة مكتوبة نصّاً بنقطة عشرية ("3300.0")، لا أرقاماً.
        /// Convert.ToDecimal(string) يتبع ثقافة النظام، فعلى Windows عربيّ النقطة ليست
        /// فاصلة عشرية ("٫")؛ النتيجة اما استثناء يبتلعه الـ catch فيصبح السعر صفراً
        /// بلا انذار، او — في ثقافة تفصل بالآلاف — "1.234" تعني 1234. القراءة لذلك
        /// بمحايد صريحة، مع تطبيع الأرقام العربية والفواصل قبل التحليل.
        /// </summary>
        private static decimal? OptionalNumber(SqliteDataReader rd, Dictionary<string, int> map,
            string col, PosImportResult result)
        {
            if (!map.TryGetValue(col, out var i) || rd.IsDBNull(i)) return null;
            var raw = rd.GetValue(i);

            if (raw is decimal d) return d;
            if (raw is long l) return l;
            if (raw is int i32) return i32;
            if (raw is double dbl) return double.IsNaN(dbl) || double.IsInfinity(dbl) ? null : (decimal)dbl;

            var text = (raw as string)?.Trim();
            if (string.IsNullOrEmpty(text)) return null;

            if (decimal.TryParse(NormalizeNumberText(text),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;

            result.UnparsedNumbers++;
            return null;
        }

        /// <summary>
        /// "٣٬٣٠٠٫٥٠" و "3,300.50" و " 3300.50 " كلها تصل إلى نفس العدد. لا يُقبل حرف
        /// غير رقمي سوى الإشارة والنقطة، فعمود فيه "قطعة 5" يسقط ويُبلَّغ بدل أن يُقرأ 5.
        /// </summary>
        private static string NormalizeNumberText(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                var c = ch;
                if (c >= '٠' && c <= '٩') c = (char)('0' + (c - '٠'));
                else if (c >= '۰' && c <= '۹') c = (char)('0' + (c - '۰'));
                else if (c == '٫') c = '.';
                else if (c == '٬' || c == ',' || c == ' ' || c == '\u00A0' || c == "‎"[0] || c == '٭') continue;

                if (char.IsDigit(c) || c == '.' || (c == '-' && sb.Length == 0)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static void DeleteTemp(string path)
        {
            foreach (var candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
            {
                try { if (File.Exists(candidate)) File.Delete(candidate); }
                catch { }
            }
        }
    }

    internal class ExistingMaterial
    {
        public int Id;
        public string Name;
        public decimal Stock;
        public decimal Price;
        public bool Disabled;
    }
}
