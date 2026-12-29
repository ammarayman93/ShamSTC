using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    public class NotificationService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<NotificationService> _logger;

        public NotificationService(AppDbContext context, ILogger<NotificationService> logger = null)
        {
            _context = context;
            _logger = logger ?? NullLogger<NotificationService>.Instance;
        }

        public async Task<List<ExpiringSubscriptionDto>> GetExpiringSubscriptions(int daysThreshold = 3)
        {
            var expiringDate = DateTime.Now.AddDays(daysThreshold);

            var expiringSubs = await _context.Subscriptions
                .Include(s => s.Client)
                .Include(s => s.Plan)
                .Where(s => s.IsActive && s.EndDate <= expiringDate && s.EndDate > DateTime.Now)
                .Select(s => new ExpiringSubscriptionDto
                {
                    ClientId = s.ClientId,
                    Username = s.Client.Username,
                    FullName = s.Client.FullName,
                    PlanName = s.Plan.Name,
                    EndDate = s.EndDate,
                    DaysRemaining = (int)(s.EndDate - DateTime.Now).TotalDays
                })
                .ToListAsync();

            return expiringSubs;
        }

        public async Task<List<LowStockProductDto>> GetLowStockProducts(int threshold = 5)
        {
            var lowStock = await _context.Products
                .Where(p => p.Quantity <= threshold)
                .Select(p => new LowStockProductDto
                {
                    ProductId = p.Id,
                    ProductName = p.Name,
                    CurrentStock = p.Quantity,
                    Threshold = threshold
                })
                .ToListAsync();

            return lowStock;
        }

        public async Task NotifyPendingInvoices()
        {
            var dueInvoices = await _context.Invoices
                .Where(i => i.Date <= DateTime.Now && !i.IsPaid)
                .Include(i => i.Client)
                .ToListAsync();

            // سطرٌ لكل فاتورةٍ في stdout لا يقرؤُهُ أحدٌ في حاويةٍ؛ السجلُّ يسمّي
            // العددَ ومَن هم، فلا تُطبعُ قائمةٌ ولا يضيعُ خبرُ التحصيلِ المتأخّرِ.
            if (dueInvoices.Count > 0)
                _logger.LogInformation(
                    "فواتيرُ مستحقةٌ لم تُحصَّلْ: {Count} — {Names}",
                    dueInvoices.Count,
                    string.Join("، ", dueInvoices.Take(20)
                        .Select(i => $"{i.Id}:{i.Client?.FullName ?? "بلا مشترِكٍ"}")));
        }
    }

    public class ExpiringSubscriptionDto
    {
        public int ClientId { get; set; }
        public string Username { get; set; }
        public string FullName { get; set; }
        public string PlanName { get; set; }
        public DateTime EndDate { get; set; }
        public int DaysRemaining { get; set; }
    }

    public class LowStockProductDto
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public decimal CurrentStock { get; set; }
        public int Threshold { get; set; }
    }
}