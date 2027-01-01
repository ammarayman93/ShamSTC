using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    public class MaterialService
    {
        private readonly AppDbContext _context;
        private readonly StockService _stock;
        private readonly BranchScopeService _branches;
        private readonly CostProvenanceService _cost;

        public MaterialService(AppDbContext context, StockService stock, BranchScopeService branches,
            CostProvenanceService cost)
        {
            _context = context;
            _stock = stock;
            _branches = branches;
            _cost = cost;
        }


        /// <summary>
        /// قائمة المواد. رفٌّ واحدٌ يُدخل الصورتين معاً: «في أي مستودع أبحث» وكم بقي
        /// على ذلك الرفّ — فالكميةُ على البطاقة رصيدُ الشركة كله، ومن يقف أمام رفّ الفرع
        /// لا يعنيه رقمُ المستودع الرئيسي. والأرقامُ تُقرأ من ProductStocks نفسها التي
        /// تكتبها التحويلاتُ والجرد، لا من عدّادٍ موازٍ يتفق يومَ التركيب ثم ينفصل.
        /// </summary>
        public async Task<object> GetAll(string search = null, string category = null, int page = 1,
            int pageSize = 20, int? warehouseId = null, bool lowOnly = false)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 20);

            await _stock.EnsureWarehouseFilterAsync(warehouseId);

            var shelf = warehouseId is > 0 ? warehouseId.Value : (int?)null;

            var query = _context.Products
                .Include(p => p.InventoryAccount)
                .Include(p => p.CostAccount)
                .Include(p => p.RevenueAccount)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(p =>
                    p.Name.Contains(search) ||
                    (p.Code != null && p.Code.Contains(search)) ||
                    (p.ModelNumber != null && p.ModelNumber.Contains(search)) ||
                    (p.Barcode != null && p.Barcode.Contains(search)) ||
                    (p.SerialNumber != null && p.SerialNumber.Contains(search)));
            }

            if (!string.IsNullOrWhiteSpace(category))
                query = query.Where(p => p.Category == category);

            var matching = await query.CountAsync();

            if (shelf != null)
                query = query.Where(p => _context.ProductStocks
                    .Any(s => s.ProductId == p.Id && s.WarehouseId == shelf));

            if (lowOnly)
            {
                if (shelf == null)
                    query = query.Where(p => p.Quantity <= (p.MinStockAlert ?? 5));
                else
                    query = query.Where(p => _context.ProductStocks
                        .Any(s => s.ProductId == p.Id && s.WarehouseId == shelf &&
                                  s.Quantity <= (p.MinStockAlert ?? 5)));
            }

            var total = await query.CountAsync();

            var data = await query
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(p => MapExpr(p))
                .ToListAsync();

            // الليرةُ تُحسَبُ بعدَ قراءةِ الصفوفِ لا داخلَ الإسقاطِ: سؤالُ سعرِ اليومِ
            // استعلامٌ، واستدعاءُ دالَّةٍ في الإسقاطِ يحمّلُ المادةَ كاملةً ولا يُترجَمُ إلى SQL.
            ApplyShelfLira(data, await ShelfRateAsync());

            var ids = data.Select(d => d.Id).ToList();
            if (shelf != null && ids.Count > 0)
            {
                var rows = await _context.ProductStocks.AsNoTracking()
                    .Where(s => s.WarehouseId == shelf && ids.Contains(s.ProductId))
                    .Select(s => new { s.ProductId, s.Quantity })
                    .ToListAsync();
                var qty = rows.GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
                foreach (var d in data)
                    d.WarehouseQuantity = qty.TryGetValue(d.Id, out var q) ? q : 0;
            }

            // «unshelved» ليس زينة: بلا هذا العدد تصير القائمةُ الأقصر دليلاً على أن
            // المادة غير موجودة، وهي موجودةٌ في رفٍّ آخر لم يُطلب.
            return new { data, total, page, pageSize, warehouseId = shelf, unshelved = matching - total };
        }

        public async Task<MaterialDto> GetById(int id)
        {
            var p = await _context.Products
                .Include(x => x.InventoryAccount)
                .Include(x => x.CostAccount)
                .Include(x => x.RevenueAccount)
                .FirstOrDefaultAsync(x => x.Id == id);
            if (p == null) return null;
            var card = Map(p);
            ApplyShelfLira(card, await ShelfRateAsync());
            return card;
        }

        /// <summary>
        /// باركود المادة: يُعاد المسجَّلُ منه، ويُولَّد EAN-13 داخليٌّ حين يغيب.
        /// الاستبدالُ بصريح force — الملصقُ المطبوع على الرفّ أقدم من الشاشة، ورقمٌ
        /// جديدٌ يتركه بلا صاحب. والرقمُ لا يُحفظ حتى يخلو من مادةٍ أخرى: ملصقان
        /// برقمٍ واحد يقرآن سطراً واحداً في الجرد، والفرقُ يظهر بعد فواتيرَ كثيرة.
        /// </summary>
        public async Task<MaterialBarcodeDto> AssignBarcodeAsync(int id, bool force = false)
        {
            var p = await _context.Products.FirstOrDefaultAsync(x => x.Id == id);
            if (p == null) return null;

            var current = (p.Barcode ?? "").Trim();
            if (current.Length > 0 && !force)
                return BarcodeResult(p, current, generated: false);

            // البذرةُ معرّفُ المادة لا عشوائيةٌ ولوحةُ مفاتيح: توليدٌ ثانٍ للمادة
            // نفسها يعطي الرقمَ نفسه، فيبقى الملصقُ الضائع قابلاً لإعادة الطبع.
            var candidate = BarcodeNumber.ForProductId(p.Id);
            if (await _context.Products.AnyAsync(x => x.Barcode == candidate && x.Id != p.Id))
                throw new Exception(
                    $"الرقم {candidate} مستخدمٌ في مادةٍ أخرى — سجّل باركوداً يدوياً على هذه البطاقة");

            p.Barcode = candidate;
            p.UpdatedAt = DateTime.Now;
            await _context.SaveChangesAsync();
            return BarcodeResult(p, candidate, generated: true);
        }

        /// <summary>
        /// مطالعةٌ بالمسح: مطابقةٌ تامّة لرقم الباركود أو لرمز المادة، لا احتواء.
        /// «يحتوي» تعني أن ماسحاً مبتوراً يضيف بنداً لم يُقصد، والفاتورة تُحفظ
        /// قبل أن يلاحظ الموظّف ماذا أضاف.
        /// </summary>
        public async Task<MaterialDto> FindByScanAsync(string code)
        {
            var key = (code ?? "").Trim();
            if (key.Length == 0) return null;

            var shelfRate = await ShelfRateAsync();
            var scanned = await _context.Products
                .Where(p => p.Barcode == key || (p.Code != null && p.Code == key))
                .Select(p => MapExpr(p))
                .FirstOrDefaultAsync();
            ApplyShelfLira(scanned, shelfRate);
            return scanned;
        }

        private static MaterialBarcodeDto BarcodeResult(Product p, string barcode, bool generated) => new()
        {
            Id = p.Id,
            Code = p.Code,
            Name = p.Name,
            Barcode = barcode,
            SellPrice = p.SellPrice,
            Quantity = p.Quantity,
            IsActive = p.IsActive,
            Generated = generated,
            IsInternal = BarcodeNumber.IsInternal(barcode)
        };

        /// <summary>
        /// الصورة تُقرأ بايتات وحدها، لا داخل استجابة القائمة: مئتا مادة بصور 40 كيلوبايت
        /// تعني ثمانية ميغابايت في كل تصفّح للمخزون. ولا تُطلب المادة كاملة لأن البطاقة
        /// تجرّ معها حسابات التكلفة والإيراد التي لا تحتاجها المصغّرة.
        /// </summary>
        public async Task<(byte[] Bytes, string ContentType)?> GetImage(int id)
        {
            var image = await _context.Products.AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => p.Image)
                .FirstOrDefaultAsync();

            if (string.IsNullOrEmpty(image) ||
                !image.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return null;

            var comma = image.IndexOf(',');
            if (comma < 0) return null;

            var meta = image.Substring(5, comma - 5);
            var semi = meta.IndexOf(';');
            var type = semi > 0 ? meta.Substring(0, semi) : meta;

            try
            {
                var bytes = Convert.FromBase64String(image.Substring(comma + 1));
                return (bytes, string.IsNullOrEmpty(type) ? "application/octet-stream" : type);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        /// رقمٌ واحدٌ لمادةٍ واحدة: ماسحٌ يقرأ رقماً على بطاقتين يصرفُ إحداهما عشوائيًّا،
        /// والفاتورة تُحفظ قبل أن يلاحظ الموظّف أيَّ مادةٍ نزلت من الرفّ.
        /// </summary>
        private async Task EnsureBarcodeFreeAsync(string barcode, int exceptId = 0)
        {
            if (string.IsNullOrWhiteSpace(barcode)) return;
            var key = barcode.Trim();
            if (await _context.Products.AnyAsync(p => p.Barcode == key && p.Id != exceptId))
                throw new Exception($"الباركود {key} مستخدمٌ في مادةٍ أخرى — لا يُمسح رقمٌ لبطاقتين");
        }

        public async Task<MaterialDto> Create(CreateMaterialDto dto, int? userId = null)
        {
            if (!string.IsNullOrWhiteSpace(dto.Code) &&
                await _context.Products.AnyAsync(p => p.Code == dto.Code))
                throw new Exception("رمز المادة موجود مسبقاً");

            await EnsureBarcodeFreeAsync(dto.Barcode);

            var product = new Product
            {
                Code = string.IsNullOrWhiteSpace(dto.Code) ? await GenerateCode() : dto.Code.Trim(),
                Name = dto.Name.Trim(),
                Unit = string.IsNullOrWhiteSpace(dto.Unit) ? "قطعة" : dto.Unit.Trim(),
                Category = dto.Category?.Trim(),
                ModelNumber = dto.ModelNumber?.Trim(),
                SerialNumber = dto.SerialNumber?.Trim(),
                Barcode = dto.Barcode?.Trim(),
                CostPrice = dto.CostPrice,
                SellPrice = dto.SellPrice,
                // البضاعة تُشترى وتُباع بالدولار: البطاقة الجديدة تُولَد دولارية،
                // ومن يسعّر ليرةً صرّح بها. لا عملةَ ضمنية مجهولة.
                PriceCurrency = string.IsNullOrWhiteSpace(dto.PriceCurrency)
                    ? GoodsPricing.Default : GoodsPricing.EnsurePricable(dto.PriceCurrency),
                // الرصيد لا يُكتب في البطاقة مباشرة: الكمية صارت نتاج سجلّ الحركة،
                // فتُنشأ البطاقة فارغة وتُفتح بحركة وارد تحمل مستودعها ومنشئها.
                Quantity = 0,
                MinStockAlert = dto.MinStockAlert ?? 5,
                Description = dto.Description,
                InventoryAccountId = dto.InventoryAccountId,
                CostAccountId = dto.CostAccountId,
                RevenueAccountId = dto.RevenueAccountId,
                // التفعيل اختيار لا فرض: مادة مُضافة تمهيداً لتعبئة سعرها تُبقى خارج المتجر
                IsActive = dto.IsActive ?? true,
                CreatedAt = DateTime.Now
            };

            // ربط افتراضي بحسابات الدليل إن وُجدت
            if (product.InventoryAccountId == null)
            {
                var inv = await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "1-1-3");
                if (inv != null) product.InventoryAccountId = inv.Id;
            }
            if (product.RevenueAccountId == null)
            {
                var rev = await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "4-1-1");
                if (rev != null) product.RevenueAccountId = rev.Id;
            }

            // الرصيدُ الافتتاحي يُفتَح على رفٍّ من مراكز الموظّف: بطاقةٌ تُفتح على رفِّ
            // مركزٍ جارٍ تنقلُ مخزونها إلى مكانٍ لا يراهُ صاحبُه.
            var scope = await _branches.CurrentAsync();
            var openingWarehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, scope?.DefaultBranchId);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                _context.Products.Add(product);
                await _context.SaveChangesAsync();

                // بطاقةٌ تُولَدُ بثمنٍ: الرقمُ وُضعَ هنا فلا يمشي بلا شاهدٍ كما مشَت
                // بطاقاتُ الاستيرادِ. الشاشةُ لا تُجبرُ على مستندٍ، لذا يبقى الافتراضُ
                // «تقديريٌّ» حتى يُسمِّي الموظّفُ الورقةَ التي نقلَ عنها الرقمَ.
                if (product.CostPrice > 0m)
                {
                    var openingReference = string.IsNullOrWhiteSpace(dto.CostSourceReference)
                        ? null : dto.CostSourceReference.Trim();
                    await _cost.RecordAsync(product, null,
                        string.IsNullOrWhiteSpace(dto.CostConfidence) ? CostConfidence.Estimated : dto.CostConfidence.Trim(),
                        "Manual", openingReference, CostWriteBasis.Direct, userId,
                        note: "بطاقةُ مادةٍ جديدةٍ");
                }

                if (dto.Quantity != 0)
                {
                    await _stock.PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = openingWarehouseId,
                        Direction = "In",
                        Quantity = dto.Quantity,
                        ReferenceType = "Opening",
                        // صفرُ المربّعِ الفارغِ في الشاشةِ ثمنٌ لم يُكتَبْ، فلا يُشهَدُ في
                        // السجلِّ رقماً يبدو مقصوداً.
                        // ثمنٌ وُضِعَ في البطاقةِ يُشهَدُ بعملةِ البطاقةِ لا بسكوتٍ يُقرَأُ ليرةً.
                        UnitCost = dto.CostPrice > 0m ? dto.CostPrice : (decimal?)null,
                        CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                        Notes = "رصيد افتتاحي عند إنشاء البطاقة",
                        UserId = userId,
                        EnforceAvailability = false,
                    });
                    await _context.SaveChangesAsync();
                }

                await tx.CommitAsync();
                return await GetById(product.Id);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<MaterialDto> Update(int id, UpdateMaterialDto dto, int? userId = null)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null) return null;

            if (!string.IsNullOrWhiteSpace(dto.Code) && dto.Code != product.Code &&
                await _context.Products.AnyAsync(p => p.Code == dto.Code && p.Id != id))
                throw new Exception("رمز المادة موجود مسبقاً");

            if (!string.IsNullOrWhiteSpace(dto.Code)) product.Code = dto.Code.Trim();
            await EnsureBarcodeFreeAsync(dto.Barcode, id);
            product.Name = dto.Name.Trim();
            if (dto.Unit != null) product.Unit = dto.Unit;
            product.Category = dto.Category;
            product.ModelNumber = dto.ModelNumber;
            // بطاقةُ المادة في الواجهة لا ترسل الرقمَ التسلسليَّ: كُتِبَ كما جاءَ كانَ
            // كلُّ حفظٍ للبطاقةِ يمسح رقمَ المصنعِ من المستودعِ ومن كفالةٍ تُطالَبُ به.
            // الغائبُ لا يُمسُّ، والصريحُ الفراغُ هو وحدهُ طلبُ المسحِ.
            product.SerialNumber = dto.SerialNumber ?? product.SerialNumber;
            product.Barcode = dto.Barcode;

            // رقمٌ واحدٌ للحقلِ في الطلبِ الواحدِ: يدٌ تكتبُ الدولارَ ويدٌ تكتبُ الليرةَ
            // للحقلِ نفسِه لا يُختارُ بينهما في الخفاءِ، وإلا حفظتِ البطاقةُ غيرَ ما
            // رآهُ المُشغِّلُ على الشاشةِ لحظةَ كتبَ.
            if (dto.CostPrice.HasValue && dto.CostPriceSyp.HasValue)
                throw new Exception(
                    "التكلفةُ مُرسَلةٌ بعملةِ البطاقةِ وليرةً في طلبٍ واحدٍ — أرسلِ الرقمَ الذي كتبَتْهُ يدُكَ وحدَهُ");
            if (dto.SellPrice.HasValue && dto.SellPriceSyp.HasValue)
                throw new Exception(
                    "سعرُ البيعِ مُرسَلٌ بعملةِ البطاقةِ وليرةً في طلبٍ واحدٍ — أرسلِ الرقمَ الذي كتبَتْهُ يدُكَ وحدَهُ");

            // يقينُ الرقمِ يُسأَلُ وقتَ كتابتِهِ لا بعدَها: ثمنٌ يُبدَّلُ ولا شاهدَ يقولُ
            // مَن ومتى وأيّ مستندٍ يتركُ البطاقةَ تُقرَأُ «تكلفةً» في كلِّ تقريرٍ وربحاً
            // في كلِّ لوحةٍ، وهوَ عينُ ما علَّقَ أرباحَ 2026.
            var costBefore = product.CostPrice;
            var confidenceBefore = CostConfidence.Read(product.CostConfidence);
            if (dto.CostPrice.HasValue) product.CostPrice = dto.CostPrice.Value;
            if (dto.SellPrice.HasValue) product.SellPrice = dto.SellPrice.Value;

            // تغييرُ العملة تحويلٌ لا إعادةُ قراءة. الحركاتُ والفواتير القديمة لا تُمسّ:
            // كلٌّ يحمل عملتَه التي قُوّم بها.
            var currencyChanged = false;
            if (!string.IsNullOrWhiteSpace(dto.PriceCurrency))
            {
                var asked = GoodsPricing.EnsurePricable(dto.PriceCurrency);
                var current = GoodsPricing.Effective(product.PriceCurrency);
                if (asked != current)
                {
                    currencyChanged = true;
                    // مُدخِلُ الشاشة يُعيد أسعارَ بطاقته كما يقرأها، فـ«أُرسلت أسعارٌ
                    // جديدة» لا تعني «كُتبت بالعملة الجديدة». بلا تصريحٍ صريحِ إعادةِ
                    // التسعير يبقى السعرُ القديمُ نفسه مُعاداً تفسيره: 130٬000 ليرةٍ
                    // تُقرأ 130٬000 دولار — تضخّمٌ بصمتٍ في كل تقريرٍ وميزان.
                    var rewritten = dto.PricesRewritten == true &&
                        (dto.CostPrice.HasValue || dto.SellPrice.HasValue);
                    var untouched = product.CostPrice == 0m && product.SellPrice == 0m;
                    if (!rewritten && !untouched)
                    {
                        var rate = dto.PriceConversionRate ?? 0m;
                        if (rate <= 0m)
                            throw new Exception(
                                $"تحويلُ أسعار البطاقة من {GoodsPricing.Label(current)} إلى {GoodsPricing.Label(asked)} " +
                                "يحتاج سعرَ صرفٍ صريحاً (كم ليرةٌ للدولار) — أو اكتب السعرين الجديدين بالعملة الجديدة وصرّح بهما");
                        product.CostPrice = GoodsPricing.ConvertPrice(product.CostPrice, current, asked, rate);
                        product.SellPrice = GoodsPricing.ConvertPrice(product.SellPrice, current, asked, rate);
                    }
                }
                product.PriceCurrency = asked;
            }

            // يدُ الليرةِ تُطبَقُ بعدَ تغييرِ العملةِ لا قبلَهُ: التحويلُ شأنُ رقمٍ وُقِّعَ
            // بالعملةِ القديمةِ، واليدُ الليريّةُ طلبٌ أن تُقرَأَ البطاقةُ بسعرِ اليومِ.
            // لا يُختَزَنُ إلا الدولارُ، والوسمُ وحدهُ يخبرُ أنَّ خلفَ الرقمِ يدًا لا سوقًا.
            var liraHand = dto.CostPriceSyp.HasValue || dto.SellPriceSyp.HasValue;
            if (liraHand && currencyChanged)
                throw new Exception(
                    "لا تُغيَّرُ عملةُ البطاقةِ ويدُكَ تكتبُ فيها ليرةً في الطلبِ نفسِه — " +
                    "حوِّلِ العملةَ أولاً ثم أعدِ التسعيرَ بالليرة");
            if (liraHand)
            {
                var shelfRate = await ShelfRateAsync();
                if (dto.CostPriceSyp.HasValue)
                    product.CostPrice = GoodsPricing.PriceFromLira(dto.CostPriceSyp.Value, product.PriceCurrency, shelfRate);
                if (dto.SellPriceSyp.HasValue)
                    product.SellPrice = GoodsPricing.PriceFromLira(dto.SellPriceSyp.Value, product.PriceCurrency, shelfRate);
                product.PriceManualOverride = GoodsPricing.IsUsd(product.PriceCurrency);
            }
            else if (currencyChanged || dto.CostPrice.HasValue || dto.SellPrice.HasValue)
                product.PriceManualOverride = false;

            if (dto.MinStockAlert.HasValue) product.MinStockAlert = dto.MinStockAlert;
            product.Description = dto.Description;
            if (dto.IsActive.HasValue) product.IsActive = dto.IsActive.Value;
            // بطاقة المادة في الواجهة لا ترسل حسابات الدليل: لو كُتبت null لما بقيت
            // مادة مستوردة مربوطة بحسابها، فصار تكلفة البضاعة المباعة بلا مصدر.
            product.InventoryAccountId = dto.InventoryAccountId ?? product.InventoryAccountId;
            product.CostAccountId = dto.CostAccountId ?? product.CostAccountId;
            product.RevenueAccountId = dto.RevenueAccountId ?? product.RevenueAccountId;

            // التحويلُ بينَ العملتينِ كتابةٌ لرقمٍ قائمٍ لا برهانةٌ على مستندٍ جديدٍ:
            // يبقى يقينُ البطاقةِ كما هوَ ويُشهَدُ عليهِ، ومن وسَمَ يدَهُ ب«مؤكدةٍ» بلا
            // اسمِ ورقةٍ لا تُكتَبُ — اليقينُ دعوى تحتاجُ شاهداً لا خانَةً في الطلبِ.
            var declaredCostConfidence = string.IsNullOrWhiteSpace(dto.CostConfidence)
                ? confidenceBefore
                : dto.CostConfidence.Trim();
            // رقمٌ جديدٌ لا يرثُ شاهدَ القديمِ: من بدَّلَ «٢٥» ب«٣٠» فمستندَهُ ورقةٌ غيرَ
            // التي شهدتْ ل«٢٥». الشاهدُ خبرٌ عن أصلِ هذا الرقمِ لا زينةٌ على الشاشةِ،
            // وإلاَّ اكتسبتْ يدٌ تصحّحُ بطاقةً «تأكيدَ» فاتورةٍ لم تقرأْها.
            var costChanged = product.CostPrice != costBefore;
            var declaredReference = string.IsNullOrWhiteSpace(dto.CostSourceReference)
                ? null : dto.CostSourceReference.Trim();
            var costReference = costChanged
                ? declaredReference
                : CostProvenanceService.FirstNonBlank(declaredReference, product.CostBasis);
            if (costChanged ||
                declaredCostConfidence != CostConfidence.Read(product.CostConfidence))
                await _cost.RecordAsync(product, costBefore, declaredCostConfidence, "Manual",
                    costReference, CostWriteBasis.Direct, userId,
                    note: costChanged ? "تعديلُ بطاقةِ المادةِ" : "وسمٌ بلا تغييرِ الرقمِ");

            product.UpdatedAt = DateTime.Now;


            await _context.SaveChangesAsync();
            return await GetById(id);
        }

        public async Task<MaterialDto> AdjustStock(int id, AdjustStockDto dto, int? userId = null)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null) return null;

            // الرفُّ يُختارُ بالنطاقِ لا بالطلب: مُعدِّلُ جردٍ في مركزٍ واحد لا يملك أن
            // يُنقصَ رفَّ مركزٍ جارٍ أو يزيدَه، وبلا رفٍّ مُسمّى تذهبُ التسويةُ إلى رفِّ
            // مركزه لا إلى الرفِّ الرئيسي للشركة حيث يضيعُ أثرُها.
            var scope = await _branches.CurrentAsync();
            var warehouseId = await _branches.PickWarehouseAsync(scope, dto.WarehouseId, scope?.DefaultBranchId);

            var mode = (dto.Mode ?? "Set").Trim();
            var note = string.IsNullOrWhiteSpace(dto.Notes) ? "تسوية جرد من بطاقة المادة" : dto.Notes.Trim();

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                if (mode == "Add" || mode == "Subtract")
                {
                    if (dto.Quantity <= 0)
                        throw new Exception("الكمية يجب أن تكون أكبر من صفر");

                    // الوارد والصادر لهما رفٌّ ومستخدم وسجل: نفس حركة الشاشة اليدوية،
                    // بلا أن يُكتب الرقم في البطاقة من مكانين.
                    if (mode == "Subtract" && product.Quantity < dto.Quantity)
                        throw new Exception($"الكمية غير كافية (المتوفر: {product.Quantity})");

                    await _stock.PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = warehouseId,
                        Direction = mode == "Add" ? "In" : "Out",
                        Quantity = dto.Quantity,
                        // بابٌ غيرُ بابِ شاشةِ المطابقةِ: هذه تُغيِّرُ الإجماليَ ولا تُرحِّلُ
                        // قيداً لأنَّ MaterialService لا يعرفُ الدفترَ، فاسمُ «تسويةِ جردٍ»
                        // — الذي سياسةُهُ 1501 مقابلَ 1201 — كانَ يخبّئُ الفجوةَ تحتَ بابٍ مُرحَّلٍ.
                        ReferenceType = "CardAdjust",
                        // بطاقةٌ لا ثمنَ لها مجهولةٌ لا مجانيةٌ: لا يُشهَدُ في السجلِّ صفرٌ
                        // لم يقلْهُ أحدٌ.
                        UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                        CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                        Notes = note,
                        UserId = userId,
                        // الصادر من رفٍّ معيّن لا يُصرف من رفٍّ آخر بالنيابة عنه:
                        // الجرد يُصحَّح حيث قيل، لا حيث اتّفق.
                        EnforceAvailability = true,
                    });
                }
                else
                {
                    if (dto.Quantity < 0)
                        throw new Exception("لا يمكن أن تكون الكمية سالبة");

                    // التعيين مطلق: البطاقة هي المرجع، والفرق يُوزَّع على الرفوف بحركة
                    // تسوية — فلا يبقى الرقم المُدخل صحيحاً في البطاقة وحدها.
                    product.Quantity = dto.Quantity;
                    product.UpdatedAt = DateTime.Now;
                    await _stock.AlignToAsync(product, warehouseId, "CardAdjust", note, userId);
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                return await GetById(id);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<bool> Delete(int id)
        {
            var product = await _context.Products.FindAsync(id);
            if (product == null) return false;

            // تعطيل بدل الحذف إن وُجدت حركات
            // MaterialMovements ممنوع فيها الحذف المتسلسل (سجل لا يُمحى بفعل جانبي)،
            // فمادةٌ لها حركة واحدة تُعطَّل: حذفها كانسينفجر بحاجز المفتاح الأجنبي.
            // وسجلُّ ثمنِ الشراءِ وورقةُ الجردِ داخلانِ في نفسِ الحكمِ: من كتبَ ثمناً
            // بيدٍ وتاريخٍ فقد أنتجَ شاهداً، والشاهدُ لا يُمحى لأنَّ البطاقةَ أُغلقت.
            var hasMoves = await _context.Purchases.AnyAsync(p => p.ProductId == id)
                        || await _context.Sales.AnyAsync(s => s.ProductId == id)
                        || await _context.MaterialMovements.AnyAsync(m => m.ProductId == id)
                        || await _context.CostChangeEntries.AnyAsync(e => e.ProductId == id)
                        || await _context.StockCountLines.AnyAsync(l => l.ProductId == id);
            if (hasMoves)
            {
                product.IsActive = false;
                product.UpdatedAt = DateTime.Now;
            }
            else
            {
                _context.Products.Remove(product);
            }

            await _context.SaveChangesAsync();
            return true;
        }

        public async Task<object> GetLowStock()
        {
            var list = await _context.Products
                .Where(p => p.IsActive && p.Quantity <= (p.MinStockAlert ?? 5))
                .OrderBy(p => p.Quantity)
                .Select(p => MapExpr(p))
                .ToListAsync();
            ApplyShelfLira(list, await ShelfRateAsync());
            return list;
        }

        public async Task<object> GetCategories()
        {
            return await _context.Products
                .Where(p => p.Category != null && p.Category != "")
                .Select(p => p.Category)
                .Distinct()
                .OrderBy(c => c)
                .ToListAsync();
        }

        private async Task<string> GenerateCode()
        {
            var count = await _context.Products.CountAsync() + 1;
            return $"MAT-{count:D5}";
        }

        /// <summary>
        /// سعرُ اليومِ الذي يُقرأُ بهِ الرفُّ ويُكتبُ بهِ (انظر GoodsShelf): سؤالٌ واحدٌ
        /// للقراءةِ واليدِ، فلا تُرى ليرةٌ بسعرٍ وتُدفَعُ ليرةٌ بسعرٍ آخرَ.
        /// </summary>
        private Task<decimal> ShelfRateAsync() => GoodsShelf.RateAsync(_context);

        /// <summary>
        /// الليرةُ تُضافُ بعدَ قراءةِ الصفوفِ لا داخلَ الإسقاطِ، فلا عمودَ على البطاقةِ
        /// يختمرُ وحدَهُ حين يتغيَّرُ السوقُ. بطاقةٌ دولارِيَّةٌ بلا سعرٍ محفوظٍ تبقى null:
        /// «لا رقمَ بعدَ» رقمٌ مختلفٌ عن «البطاقةُ بلا ثمنٍ»، والأخيرُ يُقرأُ صفراً.
        /// </summary>
        private static void ApplyShelfLira(MaterialDto card, decimal rate)
        {
            if (card == null) return;
            card.CostPriceSyp = GoodsPricing.ShelfPriceLira(card.CostPrice, card.PriceCurrency, rate);
            card.SellPriceSyp = GoodsPricing.ShelfPriceLira(card.SellPrice, card.PriceCurrency, rate);
        }

        private static void ApplyShelfLira(List<MaterialDto> cards, decimal rate)
        {
            foreach (var card in cards) ApplyShelfLira(card, rate);
        }

        private static MaterialDto Map(Product p) => new MaterialDto
        {
            Id = p.Id,
            Code = p.Code,
            Name = p.Name,
            Unit = p.Unit,
            Category = p.Category,
            ModelNumber = p.ModelNumber,
            SerialNumber = p.SerialNumber,
            Barcode = p.Barcode,
            CostPrice = p.CostPrice,
            SellPrice = p.SellPrice,
            PriceCurrency = GoodsPricing.Effective(p.PriceCurrency),
            PriceManualOverride = p.PriceManualOverride,
            // اليقينُ يُقرَأُ كما هوَ: لا يُختَرَعُ للبطاقةِ القديمةِ يقينٌ لم تدّعیهِ،
            // والفراغُ «مجهولةٌ» عندَ العرضِ لا «مؤكدةٌ» لأنَّ أحداً لم يسألْ.
            CostConfidence = CostConfidence.Read(p.CostConfidence),
            CostBasis = p.CostBasis,
            Quantity = p.Quantity,
            MinStockAlert = p.MinStockAlert,
            IsLowStock = p.Quantity <= (p.MinStockAlert ?? 5),
            Description = p.Description,
            HasImage = !string.IsNullOrEmpty(p.Image),
            Image = p.Image,
            InventoryAccountId = p.InventoryAccountId,
            InventoryAccountName = p.InventoryAccount?.Name,
            CostAccountId = p.CostAccountId,
            CostAccountName = p.CostAccount?.Name,
            RevenueAccountId = p.RevenueAccountId,
            RevenueAccountName = p.RevenueAccount?.Name,
            IsActive = p.IsActive,
            CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt
        };

        // للـ Select في EF
        private static MaterialDto MapExpr(Product p) => new MaterialDto
        {
            Id = p.Id,
            Code = p.Code,
            Name = p.Name,
            Unit = p.Unit,
            Category = p.Category,
            ModelNumber = p.ModelNumber,
            SerialNumber = p.SerialNumber,
            Barcode = p.Barcode,
            CostPrice = p.CostPrice,
            SellPrice = p.SellPrice,
            // لا عملةً محفوظة = سعرٌ قديم بالليرة. العبارةُ هنا تُرجم في SQL لأن
            // استدعاء دالةٍ في هذا الـ Select كان يحمّل المادة كاملةً بصورها.
            PriceCurrency = p.PriceCurrency == null || p.PriceCurrency == "" ? InvoiceCurrency.Base : p.PriceCurrency,
            PriceManualOverride = p.PriceManualOverride,
            // اليقينُ يُقرَأُ كما هوَ: لا يُختَرَعُ للبطاقةِ القديمةِ يقينٌ لم تدّعیهِ،
            // والفراغُ «مجهولةٌ» عندَ العرضِ لا «مؤكدةٌ» لأنَّ أحداً لم يسألْ. عبارةٌ
            // لا دالّةٌ — كسطرِ العملةِ فوقَهُ: الدالّةُ تُحمِّلُ الصفوفَ ما لا يُحمَلُ.
            CostConfidence = p.CostConfidence == "Confirmed" || p.CostConfidence == "Estimated"
                ? p.CostConfidence : "Unknown",
            CostBasis = p.CostBasis,
            Quantity = p.Quantity,
            MinStockAlert = p.MinStockAlert,
            IsLowStock = p.Quantity <= (p.MinStockAlert ?? 5),
            Description = p.Description,
            // الصورة لا تُسحب في القوائم — انظر MaterialDto.HasImage
            HasImage = p.Image != null && p.Image != "",
            InventoryAccountId = p.InventoryAccountId,
            InventoryAccountName = p.InventoryAccount != null ? p.InventoryAccount.Name : null,
            CostAccountId = p.CostAccountId,
            CostAccountName = p.CostAccount != null ? p.CostAccount.Name : null,
            RevenueAccountId = p.RevenueAccountId,
            RevenueAccountName = p.RevenueAccount != null ? p.RevenueAccount.Name : null,
            IsActive = p.IsActive,
            CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt
        };
    }
}
