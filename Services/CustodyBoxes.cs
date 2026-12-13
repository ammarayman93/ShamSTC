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
    /// جيبا العهدة لكل موظّف: ليرة ودولار على رصيد صفر. بند ب٦ يبنيهما عند الإقلاع
    /// لمن وُجد لحظتها، لكن من يُنشأ من الشاشة بعد الإقلاع كان يبقى بلا جيبٍ حتى
    /// إعادة تشغيلٍ — فيذهب قبضُه المباشر إلى الصندوق المشترك ويختلط الجرد. هذه
    /// البذرة تُطبَّق عند الإنشاء والتفعيل، وتُزامن مركز الجيوب مع مركز حاملها،
    /// وتبقى قابلةً للتكرار: من له جيبُه لا يُنشَأ له ثانٍ، والفهرس الفريد يحرس
    /// ذلك على مستوى القاعدة أيضاً.
    /// </summary>
    public static class CustodyBoxes
    {
        private static readonly (string Currency, string AccountCode)[] Wallets =
        {
            ("SYP", "1101"),
            ("USD", "1103")
        };

        public static Task<int> EnsureForUserAsync(AppDbContext context, User user)
        {
            if (context == null || user == null || user.Id <= 0)
                return Task.FromResult(0);
            return EnsureAsync(context, user.Id, user.FullName, user.Username, user.BranchId);
        }

        public static async Task<int> EnsureAllActiveAsync(AppDbContext context)
        {
            if (context == null) return 0;
            var rows = await context.Users.AsNoTracking()
                .Where(u => u.Status == "Active")
                .Select(u => new { u.Id, u.FullName, u.Username, u.BranchId })
                .ToListAsync();

            var created = 0;
            foreach (var u in rows)
                created += await EnsureAsync(context, u.Id, u.FullName, u.Username, u.BranchId);
            return created;
        }

        private static async Task<int> EnsureAsync(
            AppDbContext context, int userId, string fullName, string username, int? branchId)
        {
            var existing = await context.CashBoxes
                .Where(b => b.CustodianUserId == userId)
                .ToListAsync();

            // المركز يتبع حامله: نقلُ الموظّف بين المراكز يجب أن ينقل عهدته معه،
            // وإلا صار ماله في جرد مركزٍ لم يعد يعمل فيه.
            var changed = false;
            foreach (var box in existing.Where(b => b.BranchId != branchId))
            {
                box.BranchId = branchId;
                changed = true;
            }

            var have = new HashSet<string>(
                existing.Select(b => (b.Currency ?? "").Trim().ToUpperInvariant()),
                StringComparer.Ordinal);

            var byCode = (await context.Accounts.AsNoTracking()
                    .Where(a => a.IsActive)
                    .Select(a => new { a.Code, a.Id })
                    .ToListAsync())
                .GroupBy(a => a.Code)
                .ToDictionary(g => g.Key, g => g.First().Id);

            var label = (string.IsNullOrWhiteSpace(fullName) ? username : fullName) ?? "";
            label = label.Trim();
            if (label.Length > 100) label = label.Substring(0, 100);

            var created = 0;
            foreach (var (currency, accountCode) in Wallets)
            {
                if (have.Contains(currency)) continue;
                context.CashBoxes.Add(new CashBox
                {
                    Code = $"CUST-{userId}-{currency}",
                    Name = $"عهدة {label}",
                    Currency = currency,
                    AccountId = byCode.TryGetValue(accountCode, out var accountId) ? accountId : (int?)null,
                    Balance = 0m,
                    IsActive = true,
                    IsMain = false,
                    BranchId = branchId,
                    CustodianUserId = userId,
                    Notes = "عهدة آلية — تُصفّى إلى الصندوق الرئيسي ACT",
                    CreatedAt = DateTime.Now
                });
                created++;
            }

            if (created > 0 || changed)
                await context.SaveChangesAsync();
            return created;
        }
    }
}
