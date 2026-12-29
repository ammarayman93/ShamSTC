using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Tests
{
    /// <summary>
    /// شاهدُ التكلفةِ في منصاتِ الاختبارِ: البطاقةُ لا تُلمَسُ رقمًا بلا سطرٍ في السجلِّ،
    /// فالبابُ الذي يفتحُهُ الإنتاجُ يفتحُهُ الاختبارُ أيضًا — لا نسخةٌ صامتةٌ منَ الخدمةِ
    /// تُجيزُ في الشاشةِ ما تُنكرُهُ على السجلِّ.
    /// </summary>
    internal static class CostWitnessKit
    {
        public static CostProvenanceService For(AppDbContext db)
            => new(db, new AuditService(db, new HttpContextAccessor(), NullLogger<AuditService>.Instance));
    }
}
