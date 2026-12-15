using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace ISPSystem.Services
{
    /// <summary>
    /// المنفذ الوحيد لكتابة المصروفات. كان للطريقين كتابةٌ مختلفة: /api/expenses يحفظ
    /// الصفّ ثم يخصم الصندوق ويؤلّف القيد، و/api/financial/expense — وهو الذي تستخدمه
    /// صفحة المالية فعلياً — يضيف الصفّ وحده بلا صندوق ولا قيد ولا اسم مُدخِل، فيُنصرف
    /// المبلغ في الدفتر ولا يُنصرف من الصندوق. الحفظ والخصم الآن معاملة واحدة: رفض
    /// الرصيد لا يخلّف صفاً يتيميّاً (قياساً على قاعدة تجربة: بقي المصروف في الجدول
    /// بعد أن ردّ المنفذ 400).
    /// </summary>
    public class ExpenseService
    {
        /// <summary>صندوق المصروفات الافتراضي الذي يُنشئه بذرة الدليل المحاسبي</summary>
        public const string DefaultCashBoxCode = "EXP";

        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public ExpenseService(AppDbContext context, CashBoxService cashBoxes, AuditService audit,
            BranchScopeService branches)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _audit = audit;
            _branches = branches;
        }

        public async Task<Expense> Create(CreateExpenseDto dto, int? userId, bool actorIsSupervisor = false)
        {
            if (dto == null)
                throw new Exception("بيانات المصروف غير صالحة");
            if (dto.Amount <= 0)
                throw new Exception("مبلغ المصروف يجب أن يكون أكبر من صفر");

            var scope = await _branches.CurrentAsync();
            int? cashBoxId = dto.CashBoxId;
            if (cashBoxId == null)
            {
                // عهدةُ المنفّذ أولاً عند وجودها: المصروف يخرج من جيب من صرفه،
                // وتُفضَّل الليرة لأنها عملة الدفاتر، ثم الأقدم تحديداً.
                if (userId.HasValue)
                {
                    var custody = await _context.CashBoxes.AsNoTracking()
                        .Where(c => c.IsActive && c.CustodianUserId == userId.Value)
                        .OrderByDescending(c => c.Currency == "SYP")
                        .ThenBy(c => c.Id)
                        .Select(c => new { c.Id })
                        .FirstOrDefaultAsync();
                    if (custody != null) cashBoxId = custody.Id;
                }
                if (cashBoxId == null)
                {
                    var box = await _context.CashBoxes.FirstOrDefaultAsync(
                        c => c.Code == DefaultCashBoxCode && c.IsActive && c.CustodianUserId == null);
                    // بلا صندوق لا حركة صندوق، وبلا حركة يبقى الدفتر والميزان النقدي
                    // متباعدين بلا سبب مسموع — فالرفض أفصح من الصمت.
                    if (box == null)
                        throw new Exception($"لا يوجد صندوق مصروفات نشط بالرمز {DefaultCashBoxCode} — أنشئه أو حدّد صندوقاً صريحاً");
                    cashBoxId = box.Id;
                }
            }

            // الصندوق معروفٌ الآن قطعاً، فمركزُ السند مركزُ ما دفع: لا يحتاج الموظّف
            // أن يختار فرعاً سبقه إليه السطر المالي نفسه.
            int? branchId = await _branches.StampAsync(scope, dto.BranchId, cashBoxId: cashBoxId);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var expense = new Expense
                {
                    Amount = dto.Amount,
                    Reason = dto.Reason,
                    Category = dto.Category,
                    ReferenceNumber = dto.ReferenceNumber,
                    Notes = dto.Notes,
                    Date = DateTime.Now,
                    CreatedAt = DateTime.Now,
                    CreatedBy = userId,
                    CashBoxId = cashBoxId,
                    BranchId = branchId,
                    AccountId = dto.AccountId
                };

                _context.Expenses.Add(expense);
                await _context.SaveChangesAsync();

                var movement = await _cashBoxes.PostReference(
                    cashBoxId.Value,
                    "Out",
                    dto.Amount,
                    dto.AccountId,
                    "Expense",
                    expense.Id,
                    $"مصروف: {dto.Reason} ({dto.Category})",
                    userId,
                    actorIsSupervisor);

                // الصورةُ تُلتقط من الحركة نفسها لا من الصندوق: من صرفَ خمسين دولاراً
                // في صندوقٍ دولاريٍّ يريدُ تقريرُه أن يقول خمسين دولاراً تساوي كذا
                // ليرة، لا أن يجمع الخمسين مع مصروفاتٍ ليريّة كأنّها عملةٌ واحدة.
                expense.Currency = movement.Currency;
                expense.ExchangeRate = movement.ExchangeRate;
                expense.BaseAmount = movement.BaseAmount;
                await _context.SaveChangesAsync();

                await tx.CommitAsync();
                await _audit.Log("Create", "Expense", expense.Id);
                return expense;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// تعديل وصفي. المبلغ المعدَّل لا يُعاد خصمه: ما خرج من الصندوق خرج، فالتعديل
        /// الصحيح لسند خاطئ هو حذفه وإعادة إدخاله — وهذا ما تقوله رسالة المنفذ للموظف.
        /// </summary>
        public async Task<Expense> Update(int id, decimal amount, string reason, string category, string notes = null)
        {
            if (amount <= 0)
                throw new Exception("مبلغ المصروف يجب أن يكون أكبر من صفر");

            var expense = await _context.Expenses.FirstOrDefaultAsync(e => e.Id == id);
            if (expense == null)
                return null;
            _branches.EnsureVisible(await _branches.CurrentAsync(), expense.BranchId, "سند المصروف");

            expense.Amount = amount;
            expense.Reason = reason;
            expense.Category = category;
            if (notes != null) expense.Notes = notes;

            await _context.SaveChangesAsync();
            await _audit.Log("Update", "Expense", expense.Id);
            return expense;
        }

        public async Task<Expense> Get(int id)
        {
            var expense = await _context.Expenses.FirstOrDefaultAsync(e => e.Id == id);
            if (expense != null)
                _branches.EnsureVisible(await _branches.CurrentAsync(), expense.BranchId, "سند المصروف");
            return expense;
        }

        /// <summary>
        /// حذف السند. لا يُرجع المبلغ إلى الصندوق ولا يعكس القيد: الحذف الأعمى لحركة
        /// نقديّة يُخفي أثراً مالياً بدل أن يُصحّحه، فمن يريد التصفير يسجّل سنداً معكوساً.
        /// </summary>
        public async Task<bool> Delete(int id)
        {
            var expense = await Get(id);
            if (expense == null)
                return false;

            _context.Expenses.Remove(expense);
            await _context.SaveChangesAsync();
            await _audit.Log("Delete", "Expense", id);
            return true;
        }
    }
}
