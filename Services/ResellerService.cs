using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    /// <summary>
    /// الموزعون ومحافظهم: رصيد الموزع يُحدَّث مع كل حركة،
    /// وكل حركة تسجّل BalanceAfter كتاريخ مالي غير قابل للتعديل.
    /// الخصم من المحفظة لحساب الفواتير سيستدعي PostTransaction من الخدمات لاحقاً.
    /// </summary>
    public class ResellerService
    {
        private readonly AppDbContext _context;

        public ResellerService(AppDbContext context)
        {
            _context = context;
        }

        public async Task<List<Reseller>> GetAll(string search = null)
        {
            var q = _context.Resellers.AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(r => r.Name.Contains(search)
                    || (r.CompanyName != null && r.CompanyName.Contains(search))
                    || (r.Phone != null && r.Phone.Contains(search)));
            }
            return await q.OrderBy(r => r.Name).ToListAsync();
        }

        public async Task<Reseller> GetById(int id)
        {
            return await _context.Resellers.FirstOrDefaultAsync(r => r.Id == id);
        }

        public async Task<Reseller> Create(string name, string companyName, string phone,
            string email, decimal commissionPercent, string notes, int? userId = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم الموزع مطلوب");
            if (commissionPercent < 0 || commissionPercent > 100)
                throw new Exception("نسبة العمولة يجب أن تكون بين 0 و 100");

            var reseller = new Reseller
            {
                Name = name.Trim(),
                CompanyName = companyName?.Trim(),
                Phone = phone?.Trim(),
                Email = email?.Trim(),
                UserId = userId,
                CommissionPercent = commissionPercent,
                Balance = 0,
                IsActive = true,
                Notes = notes,
                CreatedAt = DateTime.Now
            };

            _context.Resellers.Add(reseller);
            await _context.SaveChangesAsync();
            return reseller;
        }

        public async Task<Reseller> Update(int id, string name, string companyName,
            string phone, string email, decimal commissionPercent, bool isActive,
            string notes, int? userId)
        {
            var reseller = await _context.Resellers.FindAsync(id);
            if (reseller == null) return null;

            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم الموزع مطلوب");
            if (commissionPercent < 0 || commissionPercent > 100)
                throw new Exception("نسبة العمولة يجب أن تكون بين 0 و 100");

            reseller.Name = name.Trim();
            reseller.CompanyName = companyName?.Trim();
            reseller.Phone = phone?.Trim();
            reseller.Email = email?.Trim();
            reseller.CommissionPercent = commissionPercent;
            reseller.IsActive = isActive;
            reseller.Notes = notes;
            if (userId != null) reseller.UserId = userId;

            await _context.SaveChangesAsync();
            return reseller;
        }

        public async Task<bool> Delete(int id)
        {
            var reseller = await _context.Resellers.FindAsync(id);
            if (reseller == null) return false;

            var hasWallet = await _context.WalletTransactions.AnyAsync(w => w.ResellerId == id);
            if (hasWallet)
                throw new Exception("لا يمكن حذف موزّع لديه حركات محفظة — التاريخ المالي محمي");

            var hasClients = await _context.Clients.AnyAsync(c => c.ResellerId == id);
            if (hasClients)
                throw new Exception("لا يمكن حذف موزّع مرتبط بعملاء — فصل العملاء أولاً");

            _context.Resellers.Remove(reseller);
            await _context.SaveChangesAsync();
            return true;
        }

        /// <summary>شحن المحفظة (حركة واردة)</summary>
        public Task<WalletTransaction> TopUp(int resellerId, decimal amount,
            string notes, int? userId) =>
            PostTransaction(resellerId, "TopUp", "In", amount, "Manual", null, notes, userId);

        /// <summary>خصم من المحفظة (حركة صادرة)</summary>
        public Task<WalletTransaction> Deduct(int resellerId, decimal amount,
            string notes, int? userId) =>
            PostTransaction(resellerId, "Deduction", "Out", amount, "Manual", null, notes, userId);

        /// <summary>
        /// حركة محفظة عامة — نقطة الدخول الوحيدة لتغيير رصيد الموزع.
        /// الخصم يرفض لو الرصيد غير كافٍ، والعمولات/الفواتير تمرّ من هنا.
        /// </summary>
        public async Task<WalletTransaction> PostTransaction(int resellerId,
            string type, string direction, decimal amount,
            string referenceType, int? referenceId, string notes, int? userId)
        {
            var reseller = await _context.Resellers.FindAsync(resellerId);
            if (reseller == null || !reseller.IsActive)
                throw new Exception("الموزع غير موجود أو غير نشط");

            if (amount <= 0)
                throw new Exception("المبلغ يجب أن يكون أكبر من صفر");

            direction = direction?.Trim();
            if (direction != "In" && direction != "Out")
                throw new Exception("اتجاه الحركة يجب أن يكون In أو Out");

            if (direction == "Out" && reseller.Balance < amount)
                throw new Exception($"رصيد الموزع {reseller.Name} غير كافٍ (الحالي: {reseller.Balance})");

            reseller.Balance += direction == "In" ? amount : -amount;

            var trx = new WalletTransaction
            {
                ResellerId = resellerId,
                Type = string.IsNullOrWhiteSpace(type) ? direction : type.Trim(),
                Direction = direction,
                Amount = amount,
                BalanceAfter = reseller.Balance,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Notes = notes,
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            };

            _context.WalletTransactions.Add(trx);
            await _context.SaveChangesAsync();
            return trx;
        }

        public async Task<List<WalletTransaction>> GetWallet(int resellerId,
            int page = 1, int pageSize = 50)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 50);

            return await _context.WalletTransactions
                .Where(w => w.ResellerId == resellerId)
                .OrderByDescending(w => w.CreatedAt)
                .ThenByDescending(w => w.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .ToListAsync();
        }
    }
}
