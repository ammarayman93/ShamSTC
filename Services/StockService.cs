using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// طلب حركة واحدة على مادة في مستودع واحد. الكائن بدل اثني عشر وسيطاً لأن السطور
    /// تُبنى داخل حلقات الفواتير، والاسم هو التوثيق: «Out» وحدها لا تقول إن هذا إرجاع
    /// فاتورة أم تصفية عهدة.
    /// </summary>
    public class StockPosting
    {
        /// <summary>المادة متتبَّعة: الحركة تكتب كميتها، فلا تُحمَّل مرتين في الطلب نفسه.</summary>
        public Product Product { get; set; }

        /// <summary>null = المستودع الرئيسي.</summary>
        public int? WarehouseId { get; set; }

        /// <summary>In = وارد | Out = صادر</summary>
        public string Direction { get; set; } = "In";

        /// <summary>مقدار موجب؛ الاتجاه هو ما يفرّق.</summary>
        public decimal Quantity { get; set; }

        public string ReferenceType { get; set; } = "Manual";
        public int? ReferenceId { get; set; }

        /// <summary>
        /// سطرُ الوثيقةِ الذي كَتَبَ هذه الحركةَ: تكرارُ الترحيلِ لسطرٍ واحدٍ يُرفضُ في
        /// قاعدةِ البياناتِ لا في الشيفرةِ، لأنَّ إعادةَ تشغيلِ دفعةٍ تاريخيةٍ بعدَ انقطاعٍ
        /// تُضاعِفُ الرفَّ مرّةً لكلِّ محاولة. السطرُ لا يُعرَفُ إلا بعدَ الحفظِ، فإمّا أن
        /// يَمُرَّ هُنا أو بعدَها عبرَ <see cref="StampSourceLine"/>.
        /// </summary>
        public int? SourceLineId { get; set; }

        public decimal? UnitCost { get; set; }

        /// <summary>
        /// عملةُ الرقمِ الذي في <see cref="UnitCost"/> — يسمّيها مَن كتبَ الرقمَ لا مَن يقرَؤُهُ.
        /// ثمنٌ موجبٌ بلا عملةٍ مسمّاةٍ رفضٌ عندَ البابِ (PostAsync): البطاقةُ قد تكونُ دولاريةً
        /// والرقمُ ليرياً من فاتورةٍ ليريةٍ، والسجلُّ الذي لا عملةَ لثمنِهِ يقرَأُهُ الميزانُ
        /// ليرةً فيُضاعِفُ ما هوَ دولارٌ. الصفوفُ القديمةُ الفارغةُ تُترَكُ كما هي: يُقرَأُ
        /// فراغُها موروثاً بالليرةِ فلا يُعادُ تقييمُها — الفراغُ الموروثُ حجةٌ، والفراغُ المكتوبُ اليومَ إهمالٌ.
        /// </summary>
        public string CostCurrency { get; set; }

        /// <summary>
        /// تاريخُ الوثيقة الأصلية، للترحيل التاريخي الذي يُدخَل بعد وقوعه. null = الآن.
        /// CreatedAt يبقى ساعةَ الإدخال: ما وقعَ في 25/11 ودُوِّل في 29/12 يجب أن يُقرأَ
        /// في السلسلةِ بتاريخِهِ لا بتاريخِ كتابتِهِ، وإلا انكسرَ سؤالُ «رصيدِ كلِّ يومٍ».
        /// </summary>
        public DateTime? AsOfDate { get; set; }

        public string Notes { get; set; }
        public int? UserId { get; set; }

        /// <summary>
        /// الإلغاء لا يُرفض لأن البضاعة بيعت بعد الفاتورة، بل يُخفَّض بقدر المتوفر —
        /// نفس قرار عكس حركة الصندوق. أما البيع والتحويل فحاجزهما لازم.
        /// </summary>
        public bool EnforceAvailability { get; set; } = true;

        /// <summary>
        /// عكس فاتورة شراء بعد أن توزّعت البضاعة على رفوف أخرى: الكمية المطلوب إخراجها
        /// قد لا توجد في المستودع المُسمّى وحده. هذا الخيار يسمح بالحركة أن تجمع الناقص
        /// من بقية المستودعات، فيخرج من السجل ما خرج من البطاقة فعلاً لا أقلّ منه.
        /// بلاهُ يبقى الصدع صامتاً: البطاقة تنقص والرفوف لا تنقص.
        /// </summary>
        public bool DrainAnyWarehouse { get; set; }

        /// <summary>
        /// التحويل بين مستودعين يغيّر التوزيع لا الإجمالي: سطور الصادر والوارد فيه
        /// تكتب AffectsTotal=false، وإلا تضاعفت كمية المادة في بطاقتها.
        /// </summary>
        public bool AffectsTotal { get; set; } = true;
    }

    /// <summary>
    /// المستودعات وسجل حركة المادة.
    ///
    /// القاعدة التي يقوم عليها كل شيء: <see cref="Product.Quantity"/> هو الإجمالي عبر
    /// المستودعات، ومجموع ProductStocks يساويه، وكل فرق بينهما حركةٌ في
    /// MaterialMovements تشرحه. لهذا لا تُكتب الكمية في مكانٍ آخر: ما عدا PostAsync
    /// وAlignToAsync لا يمسّ أحدٌ الرصيد، فتستطيع الشاشة أن تثق بالرقم.
    ///
    /// السجل لا يُحذف ولا يُعدَّل: إلغاء فاتورة يكتب حركةً معاكسة بنفس المرجع، كما
    /// يُعكَس حركة الصندوق، فتبقى الوثيقة الملغاة مقروءة في الجدول بدل محوٍ صامت.
    ///
    /// المواد القديمة لم تُوزَّع على مستودع قبل هذا التطوير: أول ما تُمَسّ مادةٌ لم
    /// يُبنَ لها توزيع تُرحَّل كميتها كلها إلى الرئيسي بحركة «رصيد افتتاحي»، فلا ترى
    /// الشاشة مخزوناً صفر لمادةٍ بيعت بالأمس، ولا يُطلب من أحد تشغيل ترحيل يدوي.
    /// </summary>
    public class StockService
    {
        public const string MainCode = "MAIN";
        public const string MainName = "المستودع الرئيسي";

        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        /// <summary>
        /// صفوف الأرصدة الملموسة في هذا الطلب، بالمادة نفسها مفتاحاً. الاستعلام عن سطر
        /// محفوظ يعيد قيمته من القاعدة وادهساً تعديلاً لم يُحفَظ بعد، فحلقة الفاتورة
        /// كانت ستنقص الكمية نفسها مرتين حين تتكرر المادة في سطرين.
        /// </summary>
        private readonly Dictionary<Product, Dictionary<int, ProductStock>> _live = new();

        public StockService(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        // صفٌّ خفيف يُقرأ من القاعدة ثم يُلبَس DTO: projection في نوعٍ خاص أصرح من
        // نسخة DTO مزدوجة، وأرخص من قراءة الأسماء بالانعكاس.
        private class MovementRow
        {
            public int Id { get; set; }
            public int ProductId { get; set; }
            public string ProductName { get; set; }
            public string ProductCode { get; set; }
            public string Unit { get; set; }
            public int WarehouseId { get; set; }
            public string Direction { get; set; }
            public decimal Quantity { get; set; }
            public decimal BalanceAfter { get; set; }
            public string ReferenceType { get; set; }
            public int? ReferenceId { get; set; }
            public decimal? UnitCost { get; set; }
            public string CostCurrency { get; set; }
            public DateTime Date { get; set; }
            public string Notes { get; set; }
            public int? CreatedBy { get; set; }
        }

        private class TransferAggregate
        {
            public int? Ref { get; set; }
            public int Lines { get; set; }
            public int Units { get; set; }
        }

        private class WarehouseNet
        {
            public int ProductId { get; set; }
            public int WarehouseId { get; set; }
            public decimal Net { get; set; }
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value)) return null;
            var t = value.Trim();
            return t.Length <= max ? t : t.Substring(0, max);
        }

        // شريحةٌ من حركة واحدة: الصادر الذي لا يتّسع له الرفّ المُسمّى يتوزّع على بقية
        // المستودعات (DrainAnyWarehouse)، فكل رفٍّ يُخصم منه يكتب سطره في السجل.
        private class Slice
        {
            public ProductStock Row { get; set; }
            public decimal Qty { get; set; }
        }

        // ==================== المستودع الرئيسي ====================

        /// <summary>
        /// المستودع الذي تستقبل كل حركةٍ لا تذكر مستودعاً. يُنشأ عند أول حاجة ولا يُترك
        /// لمرفّع المخطط: التسمية عربية وتُكتب بوسائط EF، ونصٌّ عربي في DDL على اتصالٍ
        /// ترميزُه أقلّ موثوقية كان سيُنتج «؟؟؟» عند أول إقلاع.
        /// </summary>
        public async Task<Warehouse> GetMainWarehouseAsync()
        {
            var main = await _context.Warehouses.FirstOrDefaultAsync(w => w.IsMain);
            if (main != null) return main;

            var first = await _context.Warehouses.FirstOrDefaultAsync(w => w.IsActive);
            if (first != null)
            {
                first.IsMain = true;
                await _context.SaveChangesAsync();
                return first;
            }

            var created = new Warehouse
            {
                Code = MainCode,
                Name = MainName,
                IsMain = true,
                IsActive = true,
                Notes = "تُرحَّل إليه الأرصدة القديمة وكل حركةٍ لا تذكر مستودعاً",
                CreatedAt = DateTime.Now,
            };
            _context.Warehouses.Add(created);
            try
            {
                await _context.SaveChangesAsync();
                return created;
            }
            catch (DbUpdateException)
            {
                // إقلاعان متزامنان يخلقان «MAIN» معاً: الفهرس الفريد يرفض أحدهما،
                // فلا شيء ضاع — الصف موجود ويُعاد قراءته.
                _context.Entry(created).State = EntityState.Detached;
                return await _context.Warehouses.FirstAsync(w => w.Code == MainCode);
            }
        }

        private async Task<Warehouse> ResolveWarehouseAsync(int? warehouseId)
        {
            if (warehouseId == null || warehouseId <= 0) return await GetMainWarehouseAsync();

            var wh = await _context.Warehouses.FirstOrDefaultAsync(w => w.Id == warehouseId.Value);
            if (wh == null) throw new Exception("المستودع غير موجود");
            if (!wh.IsActive) throw new Exception($"المستودع «{wh.Name}» معطّل — أعِد تفعيله أو اختر غيره");
            return wh;
        }

        // ==================== السطر الوحيد الذي يلمس الكمية ====================

        /// <summary>
        /// توزيع مادة واحدة، يُحمَّل مرةً واحدة في الطلب. مادةٌ لم يُوزَّع مخزونها قط
        /// تُبنى لها صفحةٌ في الرئيسي بكميتها كلها مع حركتها الافتتاحية في السجل.
        /// </summary>
        private async Task<Dictionary<int, ProductStock>> RowsOfAsync(Product product, Warehouse main)
        {
            if (_live.TryGetValue(product, out var cached)) return cached;

            var rows = product.Id == 0
                ? new List<ProductStock>()
                : await _context.ProductStocks.Where(s => s.ProductId == product.Id).ToListAsync();

            var map = new Dictionary<int, ProductStock>();
            foreach (var r in rows) map[r.WarehouseId] = r;

            if (rows.Count == 0 && product.Quantity != 0)
            {
                var seed = new ProductStock
                {
                    Product = product,
                    WarehouseId = main.Id,
                    Warehouse = main,
                    Quantity = product.Quantity,
                    UpdatedAt = DateTime.Now,
                };
                _context.ProductStocks.Add(seed);
                map[main.Id] = seed;

                _context.MaterialMovements.Add(new MaterialMovement
                {
                    Product = product,
                    WarehouseId = main.Id,
                    Warehouse = main,
                    Direction = product.Quantity > 0 ? "In" : "Out",
                    Quantity = Math.Abs(product.Quantity),
                    BalanceAfter = product.Quantity,
                    ReferenceType = "Opening",
                    UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                    CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                    Date = DateTime.Now,
                    Notes = "رصيد المادة المُرحَّل من بطاقتها عند تفعيل المستودعات",
                    CreatedAt = DateTime.Now,
                });
            }

            _live[product] = map;
            return map;
        }

        private decimal AllocatedOf(Product product) =>
            _live.TryGetValue(product, out var map) ? map.Values.Sum(s => s.Quantity) : 0m;

        /// <summary>
        /// الحركة الوحيدة: تُحدِّث أرصدة المستودعات، والبطاقة إن كانت الحركة تمسّ
        /// الإجمالي، وتكتب سطر السجل بآخر رصيد لكل رفٍّ لُمس. لا تستدعي SaveChanges:
        /// المستدعي يلفّها في معاملته، وفاتورةٌ نصفها مكتوب ونصفها مرفوض أسوأ من رفضٍ كامل.
        /// </summary>
        public async Task<List<MaterialMovement>> PostAsync(StockPosting p)
        {
            var created = new List<MaterialMovement>();
            if (p?.Product == null) throw new Exception("لم تُحدَّد المادة");
            if (p.Quantity == 0) return created;

            var dir = (p.Direction ?? "").Trim();
            if (dir != "In" && dir != "Out") throw new Exception("اتجاه الحركة يجب أن يكون In أو Out");

            // البابُ يُعرَفُ قبلَ أن يُكتَب: حركةٌ بغيرِ اسمٍ في السجلِّ رصيدٌ لا يُعرَفُ أينَ
            // ذهبَ ثمنُهُ، فلا يمرُّ بابٌ لم يُسمَّ في StockDoors معَ سياستِه المحاسبية.
            var door = string.IsNullOrWhiteSpace(p.ReferenceType)
                ? StockDoors.DefaultName : StockDoors.EnsureRegistered(p.ReferenceType).Name;

            // والثمنُ يُسمَّى بعملةٍ قبلَ أن يُكتَب: الرافضُ اليومَ يشرحُ للغدِ رقمَهُ،
            // والموروثُ بلا اسمٍ يقرَأُهُ الدفترُ ليرةً كما استقرَّ عليه العُرفُ.
            var costCurrency = NamedCostCurrency(p);

            var qty = Math.Abs(p.Quantity);
            var main = await GetMainWarehouseAsync();
            var warehouse = p.WarehouseId == null || p.WarehouseId <= 0 ? main : await ResolveWarehouseAsync(p.WarehouseId);

            var map = await RowsOfAsync(p.Product, main);
            if (!map.TryGetValue(warehouse.Id, out var row))
            {
                row = new ProductStock
                {
                    Product = p.Product,
                    WarehouseId = warehouse.Id,
                    Warehouse = warehouse,
                    Quantity = 0,
                    UpdatedAt = DateTime.Now,
                };
                _context.ProductStocks.Add(row);
                map[warehouse.Id] = row;
            }

            var plan = new List<Slice>();
            if (dir == "In")
            {
                plan.Add(new Slice { Row = row, Qty = qty });
            }
            else
            {
                var requested = qty;

                if (p.EnforceAvailability)
                {
                    // الطلب يُرفض ولا يُقلَّم: صادرٌ قُصّ من 999 إلى 7 ليوافق الرفّ يترك
                    // الباقي مفقوداً بين البطاقة والسجل، والأرجح أن 999 خطأُ إدخال لا نقصُ رفّ.
                    if (row.Quantity < requested)
                        throw new Exception(
                            $"الكمية غير كافية في «{warehouse.Name}»: المتوفر {row.Quantity} والمطلوب {requested}");

                    // الرفّ قد يسبق البطاقة عند صدعٍ قديم، والصرف منه حينها يجعل الإجمالي
                    // سالباً — أي بضاعةً بيعت مرتين، وهو ما كان Math.Max(0, …) يخفيه.
                    if (p.AffectsTotal && p.Product.Quantity < requested)
                        throw new Exception(
                            $"الرصيد الإجمالي للمادة «{p.Product.Name}» لا يكفي: المتوفر {p.Product.Quantity} والمطلوب {requested}");

                    plan.Add(new Slice { Row = row, Qty = requested });
                }
                else
                {
                    // الإلغاء والتسوية يُقبلان بالناقص: ما بيع بعد شرائه لا يُرجَع مرتين،
                    // فحدُّ الحركة ما بقي في البطاقة لا ما طُلب.
                    if (p.AffectsTotal) qty = Math.Min(requested, Math.Max(0, p.Product.Quantity));

                    var fromNamed = Math.Min(qty, row.Quantity);
                    if (fromNamed > 0) plan.Add(new Slice { Row = row, Qty = fromNamed });

                    var left = qty - fromNamed;
                    if (left > 0 && p.DrainAnyWarehouse)
                    {
                        foreach (var other in map.Where(kv => kv.Key != warehouse.Id)
                                     .OrderByDescending(kv => kv.Value.Quantity).ThenBy(kv => kv.Key).ToList())
                        {
                            if (left == 0) break;
                            var take = Math.Min(left, Math.Max(0, other.Value.Quantity));
                            if (take <= 0) break;
                            plan.Add(new Slice { Row = other.Value, Qty = take });
                            left -= take;
                        }
                    }
                }
            }

            if (plan.Count == 0) return created;

            var sign = dir == "In" ? 1 : -1;
            var moved = plan.Sum(s => s.Qty);

            if (p.AffectsTotal)
            {
                p.Product.Quantity += sign * moved;
                p.Product.UpdatedAt = DateTime.Now;
            }

            foreach (var slice in plan)
            {
                slice.Row.Quantity += sign * slice.Qty;
                slice.Row.UpdatedAt = DateTime.Now;

                created.Add(new MaterialMovement
                {
                    Product = p.Product,
                    WarehouseId = slice.Row.WarehouseId,
                    Direction = dir,
                    Quantity = slice.Qty,
                    BalanceAfter = slice.Row.Quantity,
                    ReferenceType = door,
                    ReferenceId = p.ReferenceId,
                    SourceLineId = p.SourceLineId,
                    UnitCost = p.UnitCost,
                    CostCurrency = costCurrency,
                    Date = p.AsOfDate ?? DateTime.Now,
                    Notes = Truncate(p.Notes, 400),
                    CreatedBy = p.UserId,
                    CreatedAt = DateTime.Now,
                });
            }

            _context.MaterialMovements.AddRange(created);
            return created;
        }

        /// <summary>عملةٌ تصاحبُ رقمًا لا بابًا: لا ثمنَ في السطرِ فلا عملةَ تُشهَدُ لهُ،
        /// ومن كتَبَ رقمًا موجبًا فلْيُسَمِّ عملتَهُ وإلا كانَ رفضٌ مسمًّى — البطاقةُ تُسعَّرُ
        /// بالدولارِ والثمنُ قد دُفِعَ ليرياً، والسجلُّ الذي لا عملةَ لثمنِهِ يقرَأُهُ
        /// الميزانُ ليرةً فيُضاعِفُ ما هوَ دولارٌ.</summary>
        public static string CostCurrencyFor(decimal? unitCost, string currency)
        {
            if (!unitCost.HasValue || unitCost.Value <= 0m) return null;
            var raw = (currency ?? "").Trim();
            if (raw.Length == 0)
                throw new Exception(
                    "ثمنُ الحركةِ موجبٌ بعملةٍ لا اسمَ لَها: سمِّ عملةَ الثمنِ (ليرةً أو دولاراً) " +
                    "كما دفعتَ الرقمَ لا كما تُسعَّرُ البطاقةُ، فالسجلُّ الذي لا عملةَ لثمنِهِ " +
                    "يقرَأُهُ الميزانُ ليرةً ويُضاعِفُ ما هوَ دولارٌ");
            return Helpers.InvoiceCurrency.Normalize(raw);
        }

        /// <summary>
        /// عملةُ ثمنِ الحركةِ كما يسمّيها كاتبُهُ: لا يُستخرَجُ الرقمُ من عملةِ البطاقةِ لأنَّ
        /// البطاقةَ تُسعَّرُ بالرفِّ والثمنُ قد دُفِعَ بسواهُ — فاتورةٌ ليريةٌ على بطاقةٍ
        /// دولاريةٍ تكتبُ في السجلِّ «دولاراً» لرقمٍ ليرٍ، فيُقيمُهُ STOCK-ADJ بأربعةَ عشرَ
        /// ضعفِهِ. الفراغُ معَ ثمنٍ موجبٍ رفضٌ مسمًّى، والفراغُ بلا ثمنٍ فراغٌ لا ليرةٌ.
        /// </summary>
        private static string NamedCostCurrency(StockPosting p)
        {
            var raw = (p.CostCurrency ?? "").Trim();
            if (raw.Length == 0)
            {
                if (p.UnitCost.HasValue && p.UnitCost.Value > 0m)
                    throw new Exception(
                        "ثمنُ الحركةِ موجبٌ بعملةٍ لا اسمَ لَها: سمِّ عملةَ الثمنِ (ليرةً أو دولاراً) " +
                        "كما دفعتَ الرقمَ لا كما تُسعَّرُ البطاقةُ، فالسجلُّ الذي لا عملةَ لثمنِهِ " +
                        "يقرَأُهُ الميزانُ ليرةً ويُضاعِفُ ما هوَ دولارٌ");
                return null;
            }

            return Helpers.InvoiceCurrency.Normalize(raw);
        }

        /// <summary>مرجعٌ واحد لسطور حركةٍ كتبتها طلبية واحدة (سطر الفاتورة مثلاً).</summary>
        public static void StampReference(IEnumerable<MaterialMovement> movements, int? referenceId)
        {
            foreach (var m in movements) m.ReferenceId = referenceId;
        }

        /// <summary>سطورُ حركةٍ كتَبَها سطرُ وثيقةٍ واحد — يُختمُ بعدَ الحفظِ لأنَّ معرّفَ
        /// السطرِ لا يوجدُ قبلَهُ، كما يُختمُ المرجعُ بالرأسِ بعدَ حفظِهِ.</summary>
        public static void StampSourceLine(IEnumerable<MaterialMovement> movements, int? sourceLineId)
        {
            foreach (var m in movements) m.SourceLineId = sourceLineId;
        }

        public static decimal QtyMoved(IEnumerable<MaterialMovement> movements) =>
            movements?.Sum(m => m.Quantity) ?? 0m;

        /// <summary>
        /// إعادةُ ترتيبِ عمودِ الرصيد بعد ترحيلٍ وُقِّعَ بتاريخٍ سابق. BalanceAfter يُحسبُ
        /// لحظةَ الكتابةِ، فمن دُوِّلَ في 29/12 وُقِّعَ في 25/11 يدخلُ منتصفَ السلسلةِ لا
        /// آخرَها، فيبقى الرصيدُ الذي تقرأُهُ الشاشةُ مرتّباً بالتاريخِ لا بترتيبِ الإدخال.
        /// يعيدُ الحسابَ لكلِّ (مادةٍ، مستودعٍ) بترتيبِ (التاريخِ، المعرّفِ) ثم يُرجِعُ
        /// الموادَ التي لم تعدْ سجلّاتها تُوفِّقُ بطاقتَها — الصدعُ إعلانٌ لا تسكينٌ، لأنَّ
        /// رصيداً لا يُشرَحُ مصدرُهُ لا يُعتمَدُ، ولأنَّ مُدخِلَ التاريخِ السابق يجب أن يعلمَ
        /// أنّ حركتَهُ كسرتْ سلسلةً قبل أن يعتمدَ الدفعةَ كلَّها.
        /// الكائناتُ متتبَّعةٌ فما يُعدَّلُ هنا يكتبُهُ SaveChanges الذي يستدعيهِ المُرسِل.
        /// </summary>
        public async Task<List<int>> RestateBalancesAsync(IEnumerable<int> productIds)
        {
            var ids = productIds?.Where(id => id > 0).Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return new List<int>();

            var rows = await _context.MaterialMovements
                .Where(m => ids.Contains(m.ProductId))
                .OrderBy(m => m.ProductId).ThenBy(m => m.WarehouseId)
                .ThenBy(m => m.Date).ThenBy(m => m.Id)
                .ToListAsync();

            var cards = await _context.Products
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Quantity);

            var drifted = new List<int>();
            var perWarehouse = new Dictionary<int, decimal>();
            int lastProduct = 0;

            void CloseSeries(int productId)
            {
                if (cards.TryGetValue(productId, out var card) && perWarehouse.Values.Sum() != card)
                    drifted.Add(productId);
                perWarehouse.Clear();
            }

            foreach (var m in rows)
            {
                if (m.ProductId != lastProduct)
                {
                    if (lastProduct != 0) CloseSeries(lastProduct);
                    lastProduct = m.ProductId;
                }

                var sign = m.Direction == "In" ? 1 : -1;
                var balance = (perWarehouse.TryGetValue(m.WarehouseId, out var prev) ? prev : 0) + sign * m.Quantity;
                perWarehouse[m.WarehouseId] = balance;
                m.BalanceAfter = balance;
            }

            if (lastProduct != 0) CloseSeries(lastProduct);

            return drifted;
        }

        /// <summary>
        /// تسوية التوزيع إلى الكمية التي كتبتها البطاقة خارج السجل (استيراد الدفاتر،
        /// تسوية الجرد، ترحيل الأرصدة القديمة). الفرق حركةٌ في السجل لا تعديلٌ صامت
        /// في الرصيد، فيبقى السجل شرحاً كاملاً للرقم.
        /// </summary>
        public async Task<List<MaterialMovement>> AlignToAsync(Product product, int? warehouseId,
            string referenceType, string notes, int? userId, bool adoptLegacy = true)
        {
            if (product == null) throw new Exception("لم تُحدَّد المادة");

            var main = await GetMainWarehouseAsync();
            var warehouse = await ResolveWarehouseAsync(warehouseId ?? main.Id);

            if (adoptLegacy)
            {
                await RowsOfAsync(product, main);
            }
            else if (!_live.ContainsKey(product))
            {
                // استيرادٌ كتب البطاقة بنفسه: الصفوف تُقرأ كما هي، فتُركَّر الحركة
                // الجديدة باسم مصدرها («استيراد») لا باسم «رصيد افتتاحي».
                var rows = product.Id == 0
                    ? new List<ProductStock>()
                    : await _context.ProductStocks.Where(s => s.ProductId == product.Id).ToListAsync();
                var map = new Dictionary<int, ProductStock>();
                foreach (var r in rows) map[r.WarehouseId] = r;
                _live[product] = map;
            }

            var delta = product.Quantity - AllocatedOf(product);
            if (delta == 0) return new List<MaterialMovement>();

            return await PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = warehouse.Id,
                Direction = delta > 0 ? "In" : "Out",
                Quantity = Math.Abs(delta),
                ReferenceType = referenceType,
                // صفرُ البطاقةِ جهلٌ لا مجانٌ: السطرُ الذي يُخبَّرُ ثمنُهُ صفرًا يقرَأُهُ
                // من يجيءُ بعدَ شهرٍ بضاعةً لا ثمنَ لها، والغيابُ أصدقُ من رقمٍ لم يشهدْهُ أحدٌ.
                UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                // الرقمُ من البطاقةِ فعملةُهُ عملةُ البطاقةِ: البطاقةُ لا تحملُ ثمنَها إلا بها.
                CostCurrency = Helpers.GoodsPricing.Effective(product.PriceCurrency),
                Notes = notes,
                UserId = userId,
                EnforceAvailability = false,
                // الغاية أن يصير Σ الرفوف = البطاقة، فصرف الناقص من أي رفٍّ متاح أفضل
                // من رفضٍ يترك الصدع كما هو.
                DrainAnyWarehouse = true,
                AffectsTotal = false,
            });
        }

        // ==================== إدارة المستودعات ====================

        public async Task<List<WarehouseDto>> GetWarehousesAsync()
        {
            var scope = await _branches.CurrentAsync();
            var list = await _context.Warehouses.AsNoTracking().OrderBy(w => w.Id).ToListAsync();
            // الرفّ بلا مركزٍ هو رفّ الشركة كلّه فيبقى لصاحب المركز، ورفٌّ يُنسَب لمركزٍ
            // جارٍ يختفي من قائمته ومن أعمدة لوحة الأرصدة معه.
            list = list.Where(w => BranchScopeService.SeesAsset(scope, w.BranchId)).ToList();
            var ids = list.Select(w => w.Id).ToList();
            if (ids.Count == 0) return new List<WarehouseDto>();

            var stock = await _context.ProductStocks.AsNoTracking()
                .Where(s => ids.Contains(s.WarehouseId))
                .GroupBy(s => s.WarehouseId)
                .Select(g => new { g.Key, Count = g.Count(), Units = g.Sum(x => x.Quantity) })
                .ToListAsync();

            // قيمةُ الرفّ تُجمَع لكل عملةٍ على حدة: رفٌّ فيه موادٌ تُسعَّر بالليرة وأخرى
            // بالدولار ليس له رقمٌ واحد، وجمعُهما يخترع من فرق السعرين ثروةً لا يملكها
            // أحد. عملةٌ واحدة تُعرض كما هي، والمختلط يُرد إلى ليرة الدفاتر بسعرها
            // المحفوظ — وبلا سعرٍ لا رقمَ يُدَّعى.
            //
            // واليقينُ شطرٌ من الرقمِ لا حاشيتُهُ: البطاقةُ الموقَّعةُ بمستندٍ والبطاقةُ
            // برقمٍ لم يسألْهُ أحدٌ تُقيَّمانِ وتُسمَّيانِ، والمادةُ بلا ثمنِ شراءٍ لا
            // تدخلُ القيمةَ صفراً — دخولُها كذلكَ إعلانُ أنَّ الرفَّ مجانيٌّ، وهوَ زعمٌ
            // لم يقلْهُ أحدٌ، فلا يُترَكُ إلا بوحداتِهِ وعدَدِ أسطرِهِ.
            var valued = await _context.ProductStocks.AsNoTracking()
                .Where(s => ids.Contains(s.WarehouseId))
                .Join(_context.Products, s => s.ProductId, p => p.Id,
                    (s, p) => new
                    {
                        s.WarehouseId,
                        p.PriceCurrency,
                        Bucket = p.CostPrice <= 0m ? GoodsMarginService.Unpriced
                            : p.CostConfidence == CostConfidence.Confirmed ? GoodsMarginService.Confirmed
                            : p.CostConfidence == CostConfidence.Estimated ? GoodsMarginService.Estimated
                            : GoodsMarginService.Unverified,
                        Value = s.Quantity * p.CostPrice,
                        s.Quantity
                    })
                .GroupBy(x => new { x.WarehouseId, x.PriceCurrency, x.Bucket })
                .Select(g => new
                {
                    g.Key.WarehouseId,
                    g.Key.PriceCurrency,
                    g.Key.Bucket,
                    Value = g.Sum(x => x.Value),
                    Units = g.Sum(x => x.Quantity)
                })
                .ToListAsync();

            var hasForeign = valued.Any(x => GoodsPricing.Effective(x.PriceCurrency) != InvoiceCurrency.Base);
            var foreignRate = hasForeign ? await ClosingRateAsync(GoodsPricing.Default) : 1m;

            var branchIds = list.Where(w => w.BranchId != null).Select(w => w.BranchId.Value).Distinct().ToList();
            var branches = branchIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id))
                    .Select(b => new { b.Id, b.Name }).ToListAsync()).ToDictionary(b => b.Id, b => b.Name);

            return list.Select(w =>
            {
                var s = stock.FirstOrDefault(x => x.Key == w.Id);
                var shelfRows = valued.Where(x => x.WarehouseId == w.Id).ToList();
                var parts = shelfRows.Where(x => x.Bucket != GoodsMarginService.Unpriced)
                    .GroupBy(x => GoodsPricing.Effective(x.PriceCurrency), StringComparer.Ordinal)
                    .Select(g => new
                    {
                        Currency = g.Key,
                        Value = g.Sum(x => x.Value),
                        Confirmed = g.Sum(x => x.Bucket == GoodsMarginService.Confirmed ? x.Value : 0m),
                        Pending = g.Sum(x => x.Bucket == GoodsMarginService.Confirmed ? 0m : x.Value)
                    })
                    .ToList();
                var only = parts.Count == 1 ? parts.Single() : default;
                var foreign = parts.Where(x => x.Currency != InvoiceCurrency.Base).Sum(x => x.Value);
                var unpricedUnits = shelfRows.Where(x => x.Bucket == GoodsMarginService.Unpriced)
                    .Sum(x => x.Units);
                var unpricedLines = shelfRows.Count(x => x.Bucket == GoodsMarginService.Unpriced);

                string currency;
                decimal value;
                decimal confirmedValue;
                decimal pendingValue;
                if (parts.Count == 0) { currency = null; value = 0m; confirmedValue = 0m; pendingValue = 0m; }
                else if (only != null)
                {
                    currency = only.Currency;
                    value = Math.Round(only.Value, 2);
                    confirmedValue = Math.Round(only.Confirmed, 2);
                    pendingValue = Math.Round(only.Pending, 2);
                }
                else if (foreign > 0m && foreignRate <= 0m)
                {
                    // خلاطٌ بلا سعرٍ يُردّ به الدولار: صفرٌ صادق خيرٌ من رقمٍ ضُرب بواحد.
                    // ويقينُهُ معَهُ: لا يُدرَكُ كم من الرفِّ مُوقَّعٌ إن لم يُدرَكْ كم يساوي.
                    currency = null; value = 0m; confirmedValue = 0m; pendingValue = 0m;
                }
                else
                {
                    currency = InvoiceCurrency.Base;
                    value = Math.Round(parts.Sum(x => x.Currency == InvoiceCurrency.Base
                        ? x.Value
                        : x.Value * foreignRate), 2);
                    confirmedValue = Math.Round(parts.Sum(x => x.Currency == InvoiceCurrency.Base
                        ? x.Confirmed
                        : x.Confirmed * foreignRate), 2);
                    pendingValue = Math.Round(parts.Sum(x => x.Currency == InvoiceCurrency.Base
                        ? x.Pending
                        : x.Pending * foreignRate), 2);
                }

                return new WarehouseDto
                {
                    Id = w.Id,
                    Code = w.Code,
                    Name = w.Name,
                    BranchId = w.BranchId,
                    BranchName = w.BranchId != null && branches.TryGetValue(w.BranchId.Value, out var bn) ? bn : null,
                    IsMain = w.IsMain,
                    IsActive = w.IsActive,
                    Notes = w.Notes,
                    CreatedAt = w.CreatedAt,
                    ProductCount = s?.Count ?? 0,
                    TotalUnits = s?.Units ?? 0,
                    StockValue = value,
                    StockValueCurrency = currency,
                    StockValueConfirmed = confirmedValue,
                    StockValuePending = pendingValue,
                    UnpricedUnits = unpricedUnits,
                    UnpricedLines = unpricedLines,
                };
            }).ToList();
        }

        /// <summary>أحدث سعرٍ محفوظٍ لعملةٍ — لتقويم المخزون لا لتسوية مستند.</summary>
        private async Task<decimal> ClosingRateAsync(string currency)
        {
            var cur = InvoiceCurrency.Normalize(currency);
            if (cur == InvoiceCurrency.Base) return 1m;
            var endOfDay = DateTime.Now.Date.AddDays(1);
            return await _context.ExchangeRates.AsNoTracking()
                .Where(r => r.Currency == cur && r.EffectiveDate < endOfDay)
                .OrderByDescending(r => r.EffectiveDate)
                .Select(r => r.Rate)
                .FirstOrDefaultAsync();
        }

        public async Task<WarehouseDto> CreateWarehouseAsync(CreateWarehouseDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                throw new Exception("اسم المستودع لازم");

            var name = dto.Name.Trim();
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) code = await GenerateCodeAsync();
            if (code.Length > 40) throw new Exception("رمز المستودع طويل (٤٠ حرفاً كحدٍّ أقصى)");
            if (await _context.Warehouses.AnyAsync(w => w.Code == code))
                throw new Exception($"رمز المستودع «{code}» مستعمل");
            if (await _context.Warehouses.AnyAsync(w => w.Name == name))
                throw new Exception("اسم المستودع مستعمل");

            // رفٌّ بلا ختمٍ ليس في مركز أحد: المُقيَّد يختمه لمركزه، والمالك يختمه بما
            // طلب (أو يتركه مشتركاً). طلبُ مركزٍ ليس في نطاقه رفضٌ لا تفويض.
            var branchId = await _branches.StampAsync(await _branches.CurrentAsync(), dto.BranchId);

            var wh = new Warehouse
            {
                Code = code,
                Name = name,
                BranchId = branchId,
                IsMain = false,
                IsActive = true,
                Notes = Truncate(dto.Notes, 400),
                CreatedAt = DateTime.Now,
            };
            _context.Warehouses.Add(wh);
            await _context.SaveChangesAsync();

            return (await GetWarehousesAsync()).First(w => w.Id == wh.Id);
        }

        public async Task<WarehouseDto> UpdateWarehouseAsync(int id, UpdateWarehouseDto dto)
        {
            var wh = await _context.Warehouses.FirstOrDefaultAsync(w => w.Id == id);
            if (wh == null) return null;
            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                throw new Exception("اسم المستودع لازم");

            var scope = await _branches.CurrentAsync();
            // رفٌّ لمركزٍ لا يُعدَّله شريكُه من مركزٍ آخر: الاسم والملاحظات بابا التعديل.
            _branches.EnsureAssetVisible(scope, wh.BranchId, "المستودع");

            var name = dto.Name.Trim();
            if (name != wh.Name && await _context.Warehouses.AnyAsync(w => w.Name == name && w.Id != id))
                throw new Exception("اسم المستودع مستعمل");

            // نقلُ رفٍّ بين المراكز ينقل بضاعته ودَينَه، فهو قرارُ مالكٍ لا موظّف.
            if (dto.BranchId != wh.BranchId && !scope.Unrestricted)
                throw new BranchScopeException("نقل المستودع بين المراكز قرارُ الإدارة — اطلب من المالك");

            wh.Name = name;
            wh.BranchId = dto.BranchId;
            wh.Notes = Truncate(dto.Notes, 400);
            if (dto.IsActive.HasValue && dto.IsActive.Value != wh.IsActive)
            {
                if (wh.IsMain)
                    throw new Exception("المستودع الرئيسي لا يُعطّل: كل حركةٍ بلا مستودعٍ تُنسب إليه");
                wh.IsActive = dto.IsActive.Value;
            }
            await _context.SaveChangesAsync();

            return (await GetWarehousesAsync()).First(w => w.Id == wh.Id);
        }

        /// <summary>
        /// حذفٌ بلا أثر جانبي: مستودعٌ فيه رصيدٌ متبقٍّ يُرفض بصوتٍ مسموع، ومستودعٌ
        /// سُجِّلت له حركةٌ يوماً يُعطَّل بدل أن يُمحى — فمفاتيحه مقيدة عمداً، والحذف
        /// كان سيرفض الكتابة أو يترك سجلاً بلا صاحبه.
        /// </summary>
        public async Task<string> DeleteWarehouseAsync(int id)
        {
            var wh = await _context.Warehouses.FirstOrDefaultAsync(w => w.Id == id);
            if (wh == null) return null;
            _branches.EnsureAssetVisible(await _branches.CurrentAsync(), wh.BranchId, "المستودع");
            if (wh.IsMain) throw new Exception("المستودع الرئيسي لا يُحذف");

            var units = await _context.ProductStocks
                .Where(s => s.WarehouseId == id && s.Quantity != 0)
                .SumAsync(s => (int?)s.Quantity) ?? 0;
            if (units != 0)
                throw new Exception($"في «{wh.Name}» {units} وحدة لم تُصرف — حوّلها إلى مستودعٍ آخر ثم احذفه");

            // كل ما يشير إلى الرفّ مقيَّد بحاجز: سطور الأرصدة (ولو صفرية) ووثائق
            // ذكرت هذا المستودع يوماً. الحركة هي الدليل على التاريخ، والتاريخ لا يُمحى.
            var hasHistory = await _context.MaterialMovements.AnyAsync(m => m.WarehouseId == id)
                || await _context.ProductStocks.AnyAsync(s => s.WarehouseId == id)
                || await _context.MaterialTransfers
                    .AnyAsync(t => t.FromWarehouseId == id || t.ToWarehouseId == id)
                || await _context.PurchaseInvoices.AnyAsync(i => i.WarehouseId == id)
                || await _context.SalesInvoices.AnyAsync(i => i.WarehouseId == id)
                || await _context.Purchases.AnyAsync(p => p.WarehouseId == id)
                || await _context.Sales.AnyAsync(s => s.WarehouseId == id);
            if (hasHistory)
            {
                wh.IsActive = false;
                await _context.SaveChangesAsync();
                return "disabled";
            }

            _context.Warehouses.Remove(wh);
            await _context.SaveChangesAsync();
            return "deleted";
        }

        private async Task<string> GenerateCodeAsync()
        {
            var count = await _context.Warehouses.CountAsync() + 1;
            while (true)
            {
                var code = $"WH-{count:D3}";
                if (!await _context.Warehouses.AnyAsync(w => w.Code == code)) return code;
                count++;
            }
        }

        // ==================== حركة يدوية ====================

        public async Task<MovementDto> ManualMovementAsync(ManualStockDto dto, int? userId)
        {
            if (dto == null || dto.ProductId <= 0) throw new Exception("لم تُحدَّد المادة");
            if (dto.Quantity <= 0) throw new Exception("الكمية يجب أن تكون أكبر من صفر");

            var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == dto.ProductId);
            if (product == null) throw new Exception("المادة غير موجودة");
            if (!product.IsActive)
                throw new Exception($"المادة «{product.Name}» معطّلة — أعِد تفعيلها إن كنت تقصد حركتها");

            var dir = (dto.Direction ?? "In").Trim();
            if (dir != "In" && dir != "Out") throw new Exception("اتجاه الحركة يجب أن يكون In أو Out");

            var wh = await ResolveWarehouseAsync(dto.WarehouseId);
            // الحركة تكتب في رفٍّ بعينه، فالحارس على الرفّ لا على المادة: بطاقةُ المادة
            // ملكُ الشركة، وكميةُ جارِه ليست في يده.
            _branches.EnsureAssetVisible(await _branches.CurrentAsync(), wh.BranchId, "المستودع");
            // رقمُ الشاشةِ ما دفعَهُ الموظّفُ لا رقمُ البطاقةِ: من كتبَ ليرةً على بطاقةٍ
            // دولاريةٍ سمَحَ للميزانِ أن يقرَأَها دولاراً، فلا يمرُّ رقمٌ كُتِبَ بلا عملةٍ.
            // وصفرُ المربَّعِ غيابٌ لا مجانٌ: ثمنٌ لا يُشهَدُ لهُ خيرٌ من صفرٍ يقرَأُهُ
            // من يجيءُ بعدَ شهرٍ بضاعةً مجانية.
            var typedCost = dto.UnitCost.HasValue && dto.UnitCost.Value > 0m ? dto.UnitCost : (decimal?)null;
            var typedFromScreen = dto.UnitCost.HasValue;
            var created = await PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = wh.Id,
                Direction = dir,
                Quantity = dto.Quantity,
                ReferenceType = "Manual",
                UnitCost = typedFromScreen ? typedCost : (product.CostPrice > 0m ? product.CostPrice : (decimal?)null),
                CostCurrency = typedFromScreen
                    ? CostCurrencyFor(typedCost, dto.CostCurrency)
                    : Helpers.GoodsPricing.Effective(product.PriceCurrency),
                Notes = string.IsNullOrWhiteSpace(dto.Notes)
                    ? $"حركة يدوية {(dir == "In" ? "وارد" : "صادر")} في «{wh.Name}»"
                    : dto.Notes,
                UserId = userId,
            });
            if (created.Count == 0) throw new Exception("لم تتغيّر كمية المادة — راجع المتوفر في المستودع");

            await _context.SaveChangesAsync();
            return await GetMovementAsync(created[0].Id);
        }

        // ==================== التحويل بين مستودعين ====================

        /// <summary>
        /// تذكرة تحويل لا حركةٌ عابرة: سطور التحويل الواحد تجمعها مرجعيةٌ واحدة،
        /// فيرجع التراجع عنه بقرارٍ واحد بدل مطابقة حركات متفرقة. إجمالي المادة لا يتغيّر.
        /// </summary>
        public async Task<TransferDto> TransferAsync(TransferStockDto dto, int? userId)
        {
            if (dto?.Items == null || dto.Items.Count == 0)
                throw new Exception("أضف مادة واحدة على الأقل إلى التحويل");
            if (dto.FromWarehouseId == dto.ToWarehouseId)
                throw new Exception("لا يمكن التحويل إلى المستودع نفسه");

            var from = await ResolveWarehouseAsync(dto.FromWarehouseId);
            var to = await ResolveWarehouseAsync(dto.ToWarehouseId);

            // رفٌّ خارج مراكزه في أي من الطرفين يعني أن التحويل كلَّه يُسرِّب بضاعة:
            // الفحص قبل المعاملة، لا بعد ما تُكتب الحركة الأولى.
            var scope = await _branches.CurrentAsync();
            _branches.EnsureAssetVisible(scope, from.BranchId, "المستودع المُصدِر");
            _branches.EnsureAssetVisible(scope, to.BranchId, "المستودع المستلِم");

            var ids = dto.Items.Select(i => i.ProductId).Distinct().ToList();
            var products = (await _context.Products.Where(p => ids.Contains(p.Id)).ToListAsync()).ToDictionary(p => p.Id);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var header = new MaterialTransfer
                {
                    FromWarehouseId = from.Id,
                    ToWarehouseId = to.Id,
                    Notes = Truncate(dto.Notes, 400),
                    Status = "Active",
                    CreatedBy = userId,
                    CreatedAt = DateTime.Now,
                };
                _context.MaterialTransfers.Add(header);
                await _context.SaveChangesAsync();

                foreach (var line in dto.Items)
                {
                    if (line.Quantity <= 0) throw new Exception("كمية السطر يجب أن تكون أكبر من صفر");
                    if (!products.TryGetValue(line.ProductId, out var product))
                        throw new Exception($"المادة رقم {line.ProductId} غير موجودة");

                    // الصادر حاجزٌ لازم هنا: تحويل كميةٍ غير موجودة يوزّع وهماً على
                    // مستودعين، ثم يكتشفه الجرد بعد أسبوع.
                    await PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = from.Id,
                        Direction = "Out",
                        Quantity = line.Quantity,
                        ReferenceType = "Transfer",
                        ReferenceId = header.Id,
                        // بطاقةٌ لا ثمنَ لها مجهولةٌ لا مجانيةُ: صفرٌ هنا يُقرَأُ بعدَ شهرٍ
                        // ثمنَ رفٍّ خرجَ أو دخلَ بلا كلفةٍ.
                        UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                        // ورقمُ البطاقةِ لا يُقامُ إلا بعملةِ بطاقتِهِ.
                        CostCurrency = Helpers.GoodsPricing.Effective(product.PriceCurrency),
                        Notes = $"تحويل إلى «{to.Name}»",
                        UserId = userId,
                        AffectsTotal = false,
                    });
                    await PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = to.Id,
                        Direction = "In",
                        Quantity = line.Quantity,
                        ReferenceType = "Transfer",
                        ReferenceId = header.Id,
                        // بطاقةٌ لا ثمنَ لها مجهولةٌ لا مجانيةُ: صفرٌ هنا يُقرَأُ بعدَ شهرٍ
                        // ثمنَ رفٍّ خرجَ أو دخلَ بلا كلفةٍ.
                        UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                        // ورقمُ البطاقةِ لا يُقامُ إلا بعملةِ بطاقتِهِ.
                        CostCurrency = Helpers.GoodsPricing.Effective(product.PriceCurrency),
                        Notes = $"تحويل من «{from.Name}»",
                        UserId = userId,
                        AffectsTotal = false,
                    });
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                return await GetTransferAsync(header.Id);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// إرجاع التحويل بحركاتٍ معاكسة بنفس المرجع، لا بمحو الأصل. يُرفض إن صُرِفت
        /// البضاعة من مستودع الوجهة بعد التحويل: لا يُسلَّم من رصيدٍ لم يعد موجوداً.
        /// </summary>
        public async Task<TransferDto> UndoTransferAsync(int transferId, string userName)
        {
            var header = await _context.MaterialTransfers.FirstOrDefaultAsync(t => t.Id == transferId);
            if (header == null) throw new Exception("تذكرة التحويل غير موجودة");
            await EnsureTransferVisibleAsync(header);
            if (header.Status == "Reverted") throw new Exception("هذا التحويل متراجَع عنه سابقاً");

            var moves = await _context.MaterialMovements
                .Where(m => m.ReferenceType == "Transfer" && m.ReferenceId == transferId)
                .OrderBy(m => m.Id)
                .ToListAsync();
            if (moves.Count == 0) throw new Exception("لا حركات لهذه التذكرة — لا شيء يُرجَع");

            var productIds = moves.Select(m => m.ProductId).Distinct().ToList();
            var products = (await _context.Products.Where(p => productIds.Contains(p.Id)).ToListAsync()).ToDictionary(p => p.Id);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                foreach (var m in moves)
                {
                    if (!products.TryGetValue(m.ProductId, out var product))
                        throw new Exception($"المادة رقم {m.ProductId} حُذفت بعد التحويل — التراجع يحتاج تدخلاً يدوياً");

                    await PostAsync(new StockPosting
                    {
                        Product = product,
                        WarehouseId = m.WarehouseId,
                        Direction = m.Direction == "In" ? "Out" : "In",
                        Quantity = m.Quantity,
                        ReferenceType = "TransferUndo",
                        ReferenceId = transferId,
                        // اللقطةُ تُردُّ كما كُتِبَت: من رجعَ ببطاقةِ اليومِ ردَّ رفّاً برقمٍ
                        // لم يقرَأْهُ السطرُ الذي عَكَسَهُ، وبقيَ في وعاءِ المتوسطِ فارقٌ لا
                        // يشرحُهُ مستندٌ. والمجهولُ عندَ التحويلِ يبقى مجهولاً عندَ الرجوعِ،
                        // وعملَةُ الثمنِ عملَةُ السطرِ الأصلِ لا عملةُ البطاقةِ بعدَ تبديلِها.
                        UnitCost = m.UnitCost,
                        CostCurrency = Helpers.GoodsPricing.Effective(m.CostCurrency),
                        Notes = $"تراجع عن التحويل #{transferId}",
                        // الوجهة قد تكون باعت ما استلمت: الصادر في التراجع محجوبٌ لازم.
                        EnforceAvailability = m.Direction == "In",
                        AffectsTotal = false,
                    });
                }

                header.Status = "Reverted";
                header.UndoneAt = DateTime.Now;
                header.UndoneBy = Truncate(userName, 80);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                return await GetTransferAsync(transferId);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<List<TransferDto>> GetTransfersAsync(int? warehouseId = null, string status = null, int take = 50)
        {
            if (take < 1) take = 1;
            if (take > 500) take = 500;

            var visible = await _branches.VisibleWarehouseIdsAsync(await _branches.CurrentAsync());
            var query = _context.MaterialTransfers.AsNoTracking().AsQueryable();
            if (warehouseId != null && warehouseId > 0)
                query = query.Where(t => t.FromWarehouseId == warehouseId || t.ToWarehouseId == warehouseId);
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(t => t.Status == status.Trim());

            // المُقيَّد يحتاج هامشاً قبل القصّ: صفحتُه تُحمَّل ثم تُحجَب منها رفوفُ الجار،
            // فلو قُصّت على ٥٠ قبل الفلترة لبدت قائمةً أقصر لا شاشةً مفلترة.
            var rows = await query.OrderByDescending(t => t.Id)
                .Take(visible == null ? take : Math.Min(500, take * 4)).ToListAsync();
            if (visible != null)
                rows = rows.Where(t => visible.Contains(t.FromWarehouseId) && visible.Contains(t.ToWarehouseId)).ToList();
            rows = rows.Take(take).ToList();
            if (rows.Count == 0) return new List<TransferDto>();

            var ids = rows.Select(t => t.Id).ToList();
            var aggregates = await _context.MaterialMovements.AsNoTracking()
                .Where(m => m.ReferenceType == "Transfer" && m.ReferenceId != null && ids.Contains(m.ReferenceId.Value))
                .GroupBy(m => m.ReferenceId)
                .Select(g => new TransferAggregate
                {
                    Ref = g.Key,
                    Lines = g.Count(m => m.Direction == "Out"),
                    Units = g.Where(m => m.Direction == "Out").Sum(m => (int?)m.Quantity) ?? 0,
                })
                .ToListAsync();

            return await MapTransfersAsync(rows, aggregates);
        }

        private async Task<List<TransferDto>> MapTransfersAsync(
            List<MaterialTransfer> rows, List<TransferAggregate> aggregates)
        {
            var whNames = await WarehouseNamesAsync();
            var userIds = rows.Where(t => t.CreatedBy != null).Select(t => t.CreatedBy.Value).Distinct().ToList();
            var names = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Username }).ToListAsync()).ToDictionary(u => u.Id, u => u.Username);

            return rows.Select(t =>
            {
                var a = aggregates.FirstOrDefault(x => x.Ref == t.Id);
                return new TransferDto
                {
                    Id = t.Id,
                    FromWarehouseId = t.FromWarehouseId,
                    FromWarehouseName = whNames.GetValueOrDefault(t.FromWarehouseId, "—"),
                    ToWarehouseId = t.ToWarehouseId,
                    ToWarehouseName = whNames.GetValueOrDefault(t.ToWarehouseId, "—"),
                    Notes = t.Notes,
                    Status = t.Status,
                    CreatedBy = t.CreatedBy,
                    CreatedByName = t.CreatedBy != null && names.TryGetValue(t.CreatedBy.Value, out var n) ? n : "النظام",
                    CreatedAt = t.CreatedAt,
                    UndoneAt = t.UndoneAt,
                    UndoneBy = t.UndoneBy,
                    LineCount = a?.Lines ?? 0,
                    TotalUnits = a?.Units ?? 0,
                };
            }).ToList();
        }

        public async Task<TransferDto> GetTransferAsync(int transferId)
        {
            var header = await _context.MaterialTransfers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == transferId);
            if (header == null) return null;
            await EnsureTransferVisibleAsync(header);

            var aggregates = await _context.MaterialMovements.AsNoTracking()
                .Where(m => m.ReferenceType == "Transfer" && m.ReferenceId == transferId)
                .GroupBy(m => m.ReferenceId)
                .Select(g => new TransferAggregate
                {
                    Ref = g.Key,
                    Lines = g.Count(m => m.Direction == "Out"),
                    Units = g.Where(m => m.Direction == "Out").Sum(m => (int?)m.Quantity) ?? 0,
                })
                .ToListAsync();

            var one = (await MapTransfersAsync(new List<MaterialTransfer> { header }, aggregates)).First();
            one.Movements = await GetMovementsAsync(null, null, null, null, null, null, null, 1, 200, transferId);
            return one;
        }

        private async Task<Dictionary<int, string>> WarehouseNamesAsync() =>
            (await _context.Warehouses.AsNoTracking().ToListAsync()).ToDictionary(w => w.Id, w => w.Name);

        /// <summary>
        /// رفٌّ يُطلب في فلترة القراءة: ليس في مراكز صاحبه فليُرفَض بصوتٍ مسموع، فجدولٌ
        /// فارغ يُقرأ «لا حركة عندنا» بينما الحقيقة «لا إذن لك».
        /// الحارسُ عامٌّ لأن لوحة المواد تسأل السؤال نفسه: مَن يفلتر برفٍّ لا يراه
        /// يُرفض بالعبارة ذاتها في الشاشتين، لا بجوابين مختلفين.
        /// </summary>
        public async Task EnsureWarehouseFilterAsync(int? warehouseId)
        {
            if (warehouseId == null || warehouseId.Value <= 0) return;
            var scope = await _branches.CurrentAsync();
            if (scope == null || scope.Unrestricted) return;
            var branch = await _context.Warehouses.AsNoTracking()
                .Where(w => w.Id == warehouseId).Select(w => w.BranchId).FirstOrDefaultAsync();
            _branches.EnsureAssetVisible(scope, branch, "المستودع");
        }

        /// <summary>
        /// تذكرة التحويل تُعرض وتُلغى حيث يُعرض طرفاها: التراجع حركةٌ في رفّين، فحيث
        /// يظهر أحدهما ظهر تاريخُه كله — وحيث يُحجب أحدهما حُجزت التذكرة معه، وإلا
        /// كانت الشاشة نافذةً على بضاعة الجار عبر رقمِ تحويلٍ حفظه هو.
        /// </summary>
        private async Task EnsureTransferVisibleAsync(MaterialTransfer header)
        {
            var scope = await _branches.CurrentAsync();
            if (scope == null || scope.Unrestricted) return;

            var ends = await _context.Warehouses.AsNoTracking()
                .Where(w => w.Id == header.FromWarehouseId || w.Id == header.ToWarehouseId)
                .Select(w => new { w.Id, w.BranchId })
                .ToListAsync();

            _branches.EnsureAssetVisible(scope,
                ends.FirstOrDefault(w => w.Id == header.FromWarehouseId)?.BranchId, "المستودع المُصدِر");
            _branches.EnsureAssetVisible(scope,
                ends.FirstOrDefault(w => w.Id == header.ToWarehouseId)?.BranchId, "المستودع المستلِم");
        }

        // ==================== القراءة ====================

        public async Task<object> GetStockAsync(int? warehouseId = null, string search = null,
            int page = 1, int pageSize = 25, bool lowOnly = false)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 25;

            var query = _context.Products.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                query = query.Where(p => p.Name.Contains(s) ||
                    (p.Code != null && p.Code.Contains(s)) ||
                    (p.Barcode != null && p.Barcode.Contains(s)) ||
                    (p.ModelNumber != null && p.ModelNumber.Contains(s)));
            }

            var total = await query.CountAsync();
            var products = await query
                .OrderByDescending(p => p.Quantity)
                .ThenBy(p => p.Name)
                .ThenBy(p => p.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .ToListAsync();

            var ids = products.Select(p => p.Id).ToList();
            var stocks = ids.Count == 0
                ? new List<ProductStock>()
                : await _context.ProductStocks.AsNoTracking().Where(s => ids.Contains(s.ProductId)).ToListAsync();

            var whNames = await WarehouseNamesAsync();
            var warehouses = await GetWarehousesAsync();

            // طلبُ رفٍّ ليس في نطاقه رفضٌ لا عمودٌ فارغ: الفارغ يوحي «لا رصيد عندنا».
            await EnsureWarehouseFilterAsync(warehouseId);

            var mine = warehouses.Select(w => w.Id).ToHashSet();

            var lines = products.Select(p =>
            {
                var rows = stocks.Where(r => r.ProductId == p.Id).OrderBy(r => r.WarehouseId).ToList();
                var allocated = rows.Sum(r => r.Quantity);
                return new StockLineDto
                {
                    ProductId = p.Id,
                    Code = p.Code,
                    Name = p.Name,
                    Unit = p.Unit,
                    Category = p.Category,
                    HasImage = !string.IsNullOrEmpty(p.Image),
                    Total = p.Quantity,
                    MinStockAlert = p.MinStockAlert,
                    IsLowStock = p.Quantity <= (p.MinStockAlert ?? 5),
                    CostPrice = p.CostPrice,
                    SellPrice = p.SellPrice,
                    PriceCurrency = GoodsPricing.Effective(p.PriceCurrency),
                    // التسوية تُقارن بكل الرفوف لا برفوفِه وحده: بطاقةُ المادة رقمُ
                    // الشركة، فقسمةُ المقارنة تُبدّي التقسيمَ انحرافاً وهمياً.
                    Allocated = allocated,
                    HasDrift = allocated != p.Quantity,
                    Stocks = rows
                        .Where(r => mine.Contains(r.WarehouseId))
                        .Select(r => new WarehouseQtyDto
                        {
                            WarehouseId = r.WarehouseId,
                            WarehouseName = whNames.GetValueOrDefault(r.WarehouseId, "—"),
                            Quantity = r.Quantity,
                        })
                        .ToList(),
                };
            }).ToList();

            if (warehouseId != null && warehouseId > 0)
            {
                foreach (var l in lines)
                    l.Stocks = l.Stocks.Where(s => s.WarehouseId == warehouseId.Value).ToList();
                warehouses = warehouses.Where(w => w.Id == warehouseId.Value).ToList();
            }

            if (lowOnly) lines = lines.Where(l => l.IsLowStock).ToList();

            return new
            {
                data = lines,
                total,
                page,
                pageSize,
                warehouses = warehouses.Select(w => new
                {
                    w.Id, w.Code, w.Name, w.IsMain, w.IsActive, w.TotalUnits, w.StockValue, w.ProductCount,
                }).ToList(),
            };
        }

        /// <summary>
        /// الفلترة في مكانٍ واحد: جدولٌ يعدّ الصفوف بفلاترَ غير التي عرضها رقمٌ
        /// ترقيماً يكذب على آخر صفحة.
        /// </summary>
        private IQueryable<MaterialMovement> FilterMovements(int? productId = null, int? warehouseId = null,
            string direction = null, string referenceType = null, DateTime? from = null, DateTime? to = null,
            string search = null, int? referenceId = null, List<int> visibleWarehouses = null)
        {
            var query = _context.MaterialMovements.AsNoTracking().AsQueryable();

            // السجل يُقرأ على قدر ما يُقرأ الرفّ: حركةٌ في رفّ الجار ليست في دفاتره.
            // null = المالك، فلا شرط ولا تكلفة.
            if (visibleWarehouses != null) query = query.Where(m => visibleWarehouses.Contains(m.WarehouseId));
            if (productId != null && productId > 0) query = query.Where(m => m.ProductId == productId);
            if (warehouseId != null && warehouseId > 0) query = query.Where(m => m.WarehouseId == warehouseId);
            if (referenceId != null && referenceId > 0)
            {
                // المرجع وحده: حركات التراجع عن التذكرة نفسها تحمل مرجعيتها الأخرى،
                // وجدولٌ لا يُظهر إلا النصف الأول يُقرأ «تحويلٌ لم يُلغَ».
                query = query.Where(m => m.ReferenceId == referenceId);
            }
            if (!string.IsNullOrWhiteSpace(direction))
            {
                var d = direction.Trim();
                if (d == "In" || d == "Out") query = query.Where(m => m.Direction == d);
            }
            if (!string.IsNullOrWhiteSpace(referenceType) && (referenceId == null || referenceId <= 0))
                query = query.Where(m => m.ReferenceType == referenceType.Trim());
            if (from != null) query = query.Where(m => m.Date >= from.Value.Date);
            // «إلى» نهاية يومٍ لا لحظةٌ منه: التاريخ يصل بلا وقت، فبدل الغد كاملاً كان
            // آخر يومٍ في المدى يُسقَط — نفس خطأ نوافذ التقارير الذي رُمِّم سابقاً.
            if (to != null) query = query.Where(m => m.Date < to.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                query = query.Where(m => m.Product.Name.Contains(s) ||
                    (m.Product.Code != null && m.Product.Code.Contains(s)) ||
                    (m.Notes != null && m.Notes.Contains(s)));
            }

            return query;
        }

        public async Task<List<MovementDto>> GetMovementsAsync(int? productId = null, int? warehouseId = null,
            string direction = null, string referenceType = null, DateTime? from = null, DateTime? to = null,
            string search = null, int page = 1, int pageSize = 50, int? referenceId = null)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 50;

            await EnsureWarehouseFilterAsync(warehouseId);
            var visible = await _branches.VisibleWarehouseIdsAsync(await _branches.CurrentAsync());
            var query = FilterMovements(productId, warehouseId, direction, referenceType, from, to, search,
                referenceId, visible);

            var rows = await query
                .OrderByDescending(m => m.Date)
                .ThenByDescending(m => m.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(m => new MovementRow
                {
                    Id = m.Id,
                    ProductId = m.ProductId,
                    ProductName = m.Product.Name,
                    ProductCode = m.Product.Code,
                    Unit = m.Product.Unit,
                    WarehouseId = m.WarehouseId,
                    Direction = m.Direction,
                    Quantity = m.Quantity,
                    BalanceAfter = m.BalanceAfter,
                    ReferenceType = m.ReferenceType,
                    ReferenceId = m.ReferenceId,
                    UnitCost = m.UnitCost,
                    CostCurrency = m.CostCurrency,
                    Date = m.Date,
                    Notes = m.Notes,
                    CreatedBy = m.CreatedBy,
                })
                .ToListAsync();

            return await MapMovementsAsync(rows);
        }

        public async Task<MovementDto> GetMovementAsync(int id)
        {
            var row = await _context.MaterialMovements.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new MovementRow
                {
                    Id = x.Id,
                    ProductId = x.ProductId,
                    ProductName = x.Product.Name,
                    ProductCode = x.Product.Code,
                    Unit = x.Product.Unit,
                    WarehouseId = x.WarehouseId,
                    Direction = x.Direction,
                    Quantity = x.Quantity,
                    BalanceAfter = x.BalanceAfter,
                    ReferenceType = x.ReferenceType,
                    ReferenceId = x.ReferenceId,
                    UnitCost = x.UnitCost,
                    CostCurrency = x.CostCurrency,
                    Date = x.Date,
                    Notes = x.Notes,
                    CreatedBy = x.CreatedBy,
                })
                .FirstOrDefaultAsync();
            return row == null ? null : (await MapMovementsAsync(new List<MovementRow> { row })).First();
        }

        public async Task<int> CountMovementsAsync(int? productId = null, int? warehouseId = null,
            string direction = null, string referenceType = null, DateTime? from = null, DateTime? to = null,
            string search = null, int? referenceId = null)
        {
            // نفس الرفوف ونفس المرجع: عدٌّ يسبق الترشيح عددٌ يكذب على آخر صفحة.
            var visible = await _branches.VisibleWarehouseIdsAsync(await _branches.CurrentAsync());
            return await FilterMovements(productId, warehouseId, direction, referenceType, from, to, search,
                referenceId, visible).CountAsync();
        }

        private async Task<List<MovementDto>> MapMovementsAsync(List<MovementRow> rows)
        {
            var whNames = await WarehouseNamesAsync();
            var userIds = rows.Where(r => r.CreatedBy != null).Select(r => r.CreatedBy.Value).Distinct().ToList();
            var names = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Username }).ToListAsync()).ToDictionary(u => u.Id, u => u.Username);

            return rows.Select(r => new MovementDto
            {
                Id = r.Id,
                ProductId = r.ProductId,
                ProductName = r.ProductName,
                ProductCode = r.ProductCode,
                Unit = r.Unit,
                WarehouseId = r.WarehouseId,
                WarehouseName = whNames.GetValueOrDefault(r.WarehouseId, "—"),
                Direction = r.Direction,
                Quantity = r.Quantity,
                BalanceAfter = r.BalanceAfter,
                ReferenceType = r.ReferenceType,
                ReferenceLabel = StockDoors.Label(r.ReferenceType),
                ReferenceId = r.ReferenceId,
                UnitCost = r.UnitCost,
                CostCurrency = GoodsPricing.Effective(r.CostCurrency),
                Date = r.Date,
                Notes = r.Notes,
                CreatedBy = r.CreatedBy,
                CreatedByName = r.CreatedBy != null && names.TryGetValue(r.CreatedBy.Value, out var n) ? n : "النظام",
            }).ToList();
        }

        // ==================== الميزان ====================

        /// <summary>
        /// فحصٌ لا إصلاحٌ ضمني: «الكمية في البطاقة» و«مجموع المستودعات» و«صافي السجل»
        /// ثلاثة أرقام يجب أن تتساوى. الفرق يعني مساراً يكتب الكمية خارج هذه الخدمة —
        /// وهو ما يُطلب من المستودعي أن يراه قبل أن يثق بالرقم، لا أن يُصلَح بصمت.
        /// </summary>
        /// <param name="userId">يدُ من ضغطَ «ترميم»: السطرُ في سجلِّ الحركاتِ بلا صاحبٍ
        /// يُقرَأُ «النظامُ فعلَها»، ومن فعلَها إنسانٌ يجبُ أن يُعرَفَ إنساناً — لا لأنَّ
        /// الترميمَ حرامٌ، بل لأنَّ رصيداً لا تُعرَفُ يدُهُ لا يُعتمَدُ مصدرُهُ.</param>
        public async Task<ReconcileReport> ReconcileAsync(bool apply = false, int take = 500,
            int? userId = null)
        {
            if (take < 1) take = 1;
            if (take > 5000) take = 5000;

            var products = await _context.Products.AsNoTracking()
                .OrderByDescending(p => p.Quantity)
                .ThenBy(p => p.Id)
                .Take(take)
                .Select(p => new { p.Id, p.Name, p.Quantity })
                .ToListAsync();

            var ids = products.Select(p => p.Id).ToList();
            var allocated = ids.Count == 0
                ? new Dictionary<int, decimal>()
                : (await _context.ProductStocks.AsNoTracking()
                    .Where(s => ids.Contains(s.ProductId))
                    .GroupBy(s => s.ProductId)
                    .Select(g => new { g.Key, Units = g.Sum(x => x.Quantity) })
                    .ToListAsync()).ToDictionary(x => x.Key, x => x.Units);

            var ledger = await LedgerNetsAsync(ids);

            var drift = products
                .Select(p =>
                {
                    var alloc = allocated.GetValueOrDefault(p.Id);
                    var net = ledger.GetValueOrDefault(p.Id);
                    return new DriftLine
                    {
                        ProductId = p.Id,
                        ProductName = p.Name,
                        CardQuantity = p.Quantity,
                        Allocated = alloc,
                        LedgerNet = net,
                        StockGap = p.Quantity - alloc,
                        LedgerGap = alloc - net,
                    };
                })
                .Where(d => d.StockGap != 0 || d.LedgerGap != 0)
                .ToList();

            var report = new ReconcileReport
            {
                Scanned = products.Count,
                Drifted = drift.Count,
                Applied = apply,
                CapReached = products.Count == take,
                Sample = drift.Take(50).ToList(),
                Message = apply
                    ? (drift.Count == 0 ? "لا انحراف: التوزيع والسجل يطابقان البطاقات" : $"رُمِّم {drift.Count} مادة")
                    : drift.Count == 0
                        ? "لا انحراف: التوزيع والسجل يطابقان البطاقات"
                        : "قراءة فقط — أعد الطلب بـ apply=true للترميم",
            };
            if (!apply || drift.Count == 0) return report;

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // (أ) البطاقة هي ما تبيعه الشاشة، فالتوزيع يُسوى عليها بحركةٍ في السجل.
                // البطاقات المقصودة تُقرأ برحلةٍ واحدة: القائمة أعلاه AsNoTracking فلا
                // يُعاد إلى القاعدة لكل مادةٍ انحرفت، وكان الترميم الألفي ألفَ سؤال.
                var driftIds = drift.Select(d => d.ProductId).Distinct().ToList();
                var cards = await _context.Products
                    .Where(p => driftIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id);
                foreach (var d in drift)
                {
                    if (!cards.TryGetValue(d.ProductId, out var product)) continue;
                    product.Quantity = d.CardQuantity;
                    await AlignToAsync(product, null, "Reconcile",
                        $"ترميم توزيع: البطاقة {d.CardQuantity} والمستودعات {d.Allocated} والسجل {d.LedgerNet}", userId);
                }
                await _context.SaveChangesAsync();

                // (ب) فجوة السجل تُردَّم بحركةٍ تشرح الرصيد ولا تغيّره: الرصيد صحيح
                // والأثر مكتوب، فمحو السطر اليدوي كان سيُظهر الفرق في كل جردٍ بعده.
                var rows = await _context.ProductStocks
                    .Where(s => ids.Contains(s.ProductId))
                    .ToListAsync();
                var nets = await _context.MaterialMovements.AsNoTracking()
                    .Where(m => ids.Contains(m.ProductId))
                    .GroupBy(m => new { m.ProductId, m.WarehouseId })
                    .Select(g => new WarehouseNet
                    {
                        ProductId = g.Key.ProductId,
                        WarehouseId = g.Key.WarehouseId,
                        Net = g.Sum(m => m.Direction == "In" ? m.Quantity : -m.Quantity),
                    })
                    .ToListAsync();

                foreach (var row in rows)
                {
                    var net = nets.FirstOrDefault(x =>
                        x.ProductId == row.ProductId && x.WarehouseId == row.WarehouseId)?.Net ?? 0;
                    var gap = row.Quantity - net;
                    if (gap == 0) continue;

                    _context.MaterialMovements.Add(new MaterialMovement
                    {
                        ProductId = row.ProductId,
                        WarehouseId = row.WarehouseId,
                        Direction = gap > 0 ? "In" : "Out",
                        Quantity = Math.Abs(gap),
                        BalanceAfter = row.Quantity,
                        ReferenceType = "Reconcile",
                        Date = DateTime.Now,
                        // لا ثمنَ لسطرٍ لم يشهدْهُ أحدٌ: البطاقةُ قد تحملُ رقماً، لكنَّ هذا
                        // الفرقَ لم يشتَرِهِ مستندٌ ولم تبعْهُ فاتورةٌ، فترقيمُهُ ثمنَ اليومِ
                        // يُدخلُ في السجلِّ رقماً يقرَأُهُ القارئُ شاهداً وهوَ تَخمينٌ.
                        UnitCost = null,
                        CostCurrency = null,
                        CreatedBy = userId,
                        Notes = $"ترميم فجوة السجل: السجل {net} والرصيد {row.Quantity}",
                        CreatedAt = DateTime.Now,
                    });
                }
                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                report.Repaired = drift.Count;
                report.Message = $"رُمِّم {drift.Count} مادة";
                return report;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        private async Task<Dictionary<int, decimal>> LedgerNetsAsync(List<int> productIds)
        {
            if (productIds.Count == 0) return new Dictionary<int, decimal>();
            var rows = await _context.MaterialMovements.AsNoTracking()
                .Where(m => productIds.Contains(m.ProductId))
                .GroupBy(m => m.ProductId)
                .Select(g => new { g.Key, Net = g.Sum(m => m.Direction == "In" ? m.Quantity : -m.Quantity) })
                .ToListAsync();
            return rows.ToDictionary(x => x.Key, x => x.Net);
        }

        /// <summary>
        /// ترحيل الأرصدة القديمة عند الإقلاع: الترميم نفسه بلا انتظار زرّ، فلا تُفتح
        /// شاشةُ مخزونٍ أرقامها صفر لأن أحداً لم يضغط «تسوية». لا يكتب شيئاً إن كان
        /// السجل موجوداً أصلاً، فيبقى تكرار الإقلاع بلا أثر.
        /// </summary>
        public async Task<int> SeedLegacyStockAsync(int take = 5000)
        {
            if (await _context.MaterialMovements.AnyAsync()) return 0;
            var report = await ReconcileAsync(true, take);
            return report.Repaired;
        }
    }
}
