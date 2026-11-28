using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// رفع سرعة مدفوع: تُكتب حدٌّ أعلى في radreply مقابل مبلغ، ويُرجَع الحدّ القديم
    /// عند انتهاء المدة. ثلاث عقد لا واحدة:
    ///   1) الحدّ السابق يُحفظ حرفياً في السطر، فالرجوع يجب أن يكون إلى ما كان
    ///      مكتوباً في RADIUS لا إلى سرعة الباقة التي ربما تبدّلت أثناء الرفع.
    ///   2) المال يُرحَّل فيtransaction واحدة (فاتورة ← دفعة ← حركة صندوق) كما في
    ///      التجديد، لئلا يقطع انصافُ الرحلة سنداً بلا قبض.
    ///   3) الرجوع التلقائي يعمل فقط حين يكون الجدولة مفعّلة؛ وحين تكون مطفأة
    ///      (نسخة تطوير على نسخة من القاعدة) تبقى الحالة Active ويُعرض «حان وقت
    ///      رجوعه» بدل أن تُكتب قاعدة راديوس حيّة بالخطأ.
    /// </summary>
    public class SpeedBoostService
    {
        /// <summary>صندوق التفعيلات نفسه الذي يستقبل تجديد الاشتراك.</summary>
        private const string CashBoxCode = "ACT";
        private const string RevenueAccountCode = "4-1-2";

        private readonly AppDbContext _db;
        private readonly RadiusService _radius;
        private readonly CashBoxService _cashBoxes;
        private readonly BranchScopeService _branches;

        public SpeedBoostService(AppDbContext db, RadiusService radius, CashBoxService cashBoxes,
            BranchScopeService branches)
        {
            _db = db;
            _radius = radius;
            _cashBoxes = cashBoxes;
            _branches = branches;
        }

        public async Task<(List<SpeedBoost> Items, int Total)> ListAsync(
            int? clientId = null, string status = null, string search = null,
            int page = 1, int pageSize = 25)
        {
            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterByClient(
                _db.SpeedBoosts.Include(b => b.Client).AsNoTracking(), scope, b => b.ClientId);

            if (clientId != null) q = q.Where(b => b.ClientId == clientId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(b => b.Username.Contains(s)
                    || (b.Client != null && (b.Client.FullName.Contains(s) || b.Client.Phone.Contains(s))));
            }

            var total = await q.CountAsync();
            var items = await q.OrderByDescending(b => b.Id)
                .Skip((Math.Max(1, page) - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
            return (items, total);
        }

        /// <summary>الرفع النشّط لمشترك واحد — ليعرف الموظف أن تحت يده رفعاً سارياً.</summary>
        public async Task<SpeedBoost> GetActiveAsync(int clientId)
        {
            // المعرّف يصل من المسار: بلا حارسٍ تُقرأ بطاقةُ مركزٍ جارٍ بسطرٍ واحد.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId, "رفع السرعة");
            return await _db.SpeedBoosts.AsNoTracking()
                .Where(b => b.ClientId == clientId && b.Status == "Active" && b.ExpiresAt > DateTime.Now)
                .OrderByDescending(b => b.ExpiresAt)
                .FirstOrDefaultAsync();
        }

        public async Task<SpeedBoost> CreateAsync(int clientId, string speed, int days,
            decimal amount, string notes, int? userId, string userName)
        {
            if (days <= 0) days = 1;
            if (days > 365) throw new Exception("مدة رفع السرعة لا تتجاوز سنة في عملية واحدة");
            if (amount < 0) throw new Exception("المبلغ لا يكون سالباً");

            var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == clientId);
            if (client == null) throw new Exception("العميل غير موجود");
            // الحارس قبل كل كتابة: الرفع يمسّ radreply الحيّ والصندوق والدفتر،
            // ونصفُ إذنٍ هناك نصفُ إنترنتٍ مقصوصٍ في مركزٍ جارٍ.
            _branches.EnsureVisible(await _branches.CurrentAsync(), client.BranchId, "رفع السرعة");
            if (string.IsNullOrWhiteSpace(client.Username)) throw new Exception("لا اسم مستخدم RADIUS لهذا العميل");

            // رفعٌ فوق رفع: الثاني يمحو حدّ الأول، وإلغاء الأول لاحقاً يُرجع السرعة إلى
            // ما كانت قبل كليهما — فيخسر المشترك ما دفع له. فل يلغِ السابق أولاً.
            var now = DateTime.Now;
            var running = await _db.SpeedBoosts.FirstOrDefaultAsync(
                b => b.ClientId == clientId && b.Status == "Active" && b.ExpiresAt > now);
            if (running != null)
                throw new Exception($"لديه رفعٌ سارٍ حتى {running.ExpiresAt:yyyy-MM-dd HH:mm} ({running.ToRate}) — ألغِه قبل تسجيل رفعٍ آخر");

            // الصيغة تُتحقّق هنا لا في المتصفح: «10» و«10M» و«5M/20M» كلها تقبل،
            // و«10X» تُرفض قبل أن تكتب شيئاً في RADIUS.
            string toRate;
            try
            {
                toRate = RadiusService.NormalizeRateOrThrow(speed);
            }
            catch (ArgumentException ex)
            {
                throw new Exception(ex.Message);
            }

            // الصندوق قبل كتابة RADIUS: من اكتُشف غيابه بعد الرفع صار المشترك مرفوعاً
            // بلا قبض، ومن وُجد قبلها رُفض الطلب ولم يُمسّ شيء.
            CashBox box = null;
            if (amount > 0)
            {
                box = await _db.CashBoxes.FirstOrDefaultAsync(c => c.Code == CashBoxCode && c.IsActive);
                if (box == null)
                    throw new Exception($"صندوق التفعيلات ({CashBoxCode}) غير موجود — أعد تهيئة المحاسبة");
            }

            var fromRate = await _radius.GetRateLimit(client.Username);
            if (string.IsNullOrWhiteSpace(fromRate))
                throw new Exception($"لا حدّ سرعة مسجّل لـ «{client.Username}» في RADIUS — أضف الاشتراك أولاً");

            var applied = await _radius.UpdateSpeed(client.Username, toRate);
            if (!applied) throw new Exception("فشل كتابة الحد الجديد في RADIUS");

            var check = await _radius.GetRateLimit(client.Username);
            if (!string.Equals(check, toRate, StringComparison.OrdinalIgnoreCase))
                throw new Exception($"كُتب الحدّ لكنه رجع مختلفاً: «{check}» بدل «{toRate}»");

            // السطرُ والمال في معاملة واحدة، والكتابة في RADIUS خارجها: إن سقط نصفُها
            // رُفع السطرُ والمال معاً، ثم رُدّ الحدّ المكتوب إلى ما كان.
            using var tx = await _db.Database.BeginTransactionAsync();
            try
            {
                var boost = new SpeedBoost
                {
                    ClientId = client.Id,
                    Username = client.Username,
                    FromRate = fromRate,
                    ToRate = toRate,
                    Amount = amount,
                    StartsAt = now,
                    ExpiresAt = now.AddDays(days),
                    Status = "Active",
                    Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                    CreatedBy = userId,
                    CreatedByName = userName,
                    CreatedAt = now
                };

                _db.SpeedBoosts.Add(boost);
                await _db.SaveChangesAsync();

                if (amount > 0)
                    await PostMoneyAsync(boost, client, box);

                await tx.CommitAsync();
                return boost;
            }
            catch
            {
                await tx.RollbackAsync();
                await _radius.UpdateSpeed(client.Username, fromRate);
                throw;
            }
        }

        /// <summary>
        /// فاتورة + دفعة + حركة صندوق، داخل المعاملة التي فتحها المستدعي، بنفس نمط
        /// تجديد الاشتراك. تُلغى كلها مع سطر الرفع إن سقطت، فلا يبقى قبضٌ بلا رفع
        /// ولا رفعٌ بلا قبض.
        /// </summary>
        private async Task PostMoneyAsync(SpeedBoost boost, Client client, CashBox box)
        {
            var invoice = new Invoice
            {
                InvoiceNumber = await InvoiceService.NextNumber(_db, "INV-BOOST", client.Id),
                ClientId = client.Id,
                SubTotal = boost.Amount,
                Tax = 0,
                Discount = 0,
                Total = boost.Amount,
                Date = DateTime.Now,
                DueDate = DateTime.Now,
                IsPaid = true,
                PaidAt = DateTime.Now,
                Status = "Paid"
            };
            _db.Invoices.Add(invoice);
            await _db.SaveChangesAsync();

            var payment = new Payment
            {
                ClientId = client.Id,
                InvoiceId = invoice.Id,
                Amount = boost.Amount,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                Notes = $"رفع سرعة مؤقت — {boost.FromRate} ← {boost.ToRate} حتى {boost.ExpiresAt:yyyy-MM-dd}",
                CashBoxId = box.Id
            };
            _db.Payments.Add(payment);
            await _db.SaveChangesAsync();

            var revenue = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == RevenueAccountCode && a.IsActive);
            await _cashBoxes.PostReference(
                box.Id, "In", boost.Amount, revenue?.Id ?? box.AccountId,
                "SpeedBoost", boost.Id,
                $"رفع سرعة — {client.FullName ?? client.Username} — {boost.ToRate} حتى {boost.ExpiresAt:yyyy-MM-dd}",
                boost.CreatedBy);

            boost.InvoiceId = invoice.Id;
            boost.PaymentId = payment.Id;
            await _db.SaveChangesAsync();
        }

        /// <summary>
        /// إلغاء رفعٍ قبل أوانه: يعود الحدّ السابق فوراً. لا أرجاع مبلغ — فذلك
        /// عمليةٌ مالية مستقلة بشاشتها، والسطر يبقى ليشهد أن المال قُبض وأن الخدمة
        /// أُوقفت، لا ليُعاد حسابها من الأرصدة.
        /// </summary>
        public async Task<SpeedBoost> CancelAsync(int boostId, string byName)
        {
            var boost = await _db.SpeedBoosts.FirstOrDefaultAsync(b => b.Id == boostId);
            if (boost == null) throw new Exception("الرفع غير موجود");
            // الإلغاء يرجع حدّ مشتركٍ آخر على RADIUS: معرّفُ السجل لا يملك صاحبه بالضرورة.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), boost.ClientId, "إلغاء الرفع");
            if (boost.Status != "Active") throw new Exception($"هذا الرفع {(boost.Status == "Cancelled" ? "ملغى سابقاً" : "منتهٍ")}");

            await RestoreAsync(boost, byName, "Cancelled");
            return boost;
        }

        /// <summary>
        /// كل رفعٍ حان وقتُه: يرجع حدّه السابق. تُنادى من عامل الجدولة فقط،
        /// فكتابتها في radreply كتابةٌ على RADIUS الحيّ.
        /// </summary>
        public async Task<int> ExpireDueAsync(string byName = "النظام")
        {
            var now = DateTime.Now;
            var due = await _db.SpeedBoosts
                .Where(b => b.Status == "Active" && b.ExpiresAt <= now)
                .ToListAsync();

            foreach (var boost in due)
            {
                try
                {
                    await RestoreAsync(boost, byName, "Expired");
                }
                catch (Exception ex)
                {
                    // الرفع التالي لا يُبطل هذا: كلٌّ يرجع وحده، والباقي يبقى Active
                    // فيظهر في الشاشة «حان وقت رجوعه» بدل أن يُعلَّق بلا أثر.
                    Console.WriteLine($"SpeedBoost expire {boost.Id}: {ex.Message}");
                }
            }
            return due.Count;
        }

        private async Task RestoreAsync(SpeedBoost boost, string byName, string newStatus)
        {
            var client = await _db.Clients.FirstOrDefaultAsync(c => c.Id == boost.ClientId);
            var username = client?.Username ?? boost.Username;

            // الرجوع إلى ما كان مكتوباً حرفياً: لا إلى باقة المشترك، فقد تكون تبدّلت.
            var ok = await _radius.UpdateSpeed(username, boost.FromRate);
            if (!ok)
                throw new Exception($"رُجوع الحدّ السابق «{boost.FromRate}» فشل في RADIUS");

            boost.Status = newStatus;
            boost.EndedAt = DateTime.Now;
            boost.EndedBy = byName;
            await _db.SaveChangesAsync();
        }

        /// <summary>سطرٌ للقراءة في الواجهة، بعلامة «حان وقت رجوعه» حين تطالب الجدولة.</summary>
        public static object ToDto(SpeedBoost b) => new
        {
            id = b.Id,
            clientId = b.ClientId,
            clientName = b.Client?.FullName ?? b.Client?.Username,
            clientPhone = b.Client?.Phone,
            username = b.Username,
            fromRate = b.FromRate,
            toRate = b.ToRate,
            amount = b.Amount,
            startsAt = b.StartsAt,
            expiresAt = b.ExpiresAt,
            daysLeft = Math.Max(0, (int)(b.ExpiresAt - DateTime.Now).TotalDays),
            overdue = b.Status == "Active" && b.ExpiresAt <= DateTime.Now,
            status = b.Status,
            invoiceId = b.InvoiceId,
            paymentId = b.PaymentId,
            notes = b.Notes,
            createdByName = b.CreatedByName,
            createdAt = b.CreatedAt,
            endedAt = b.EndedAt,
            endedBy = b.EndedBy
        };
    }
}
