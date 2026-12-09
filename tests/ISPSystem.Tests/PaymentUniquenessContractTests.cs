using System;
using System.IO;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// فاتورةٌ تُدفَعُ مرّتينِ = دفترٌ يكذب. القفلُ وحدهُ كان يكفي لو أنّ الطلبينِ
/// يمرّانِ من صفٍّ واحد، وشاشتا دعمٍ مفتوحتانِ على الاسمِ نفسهِ تمرّانِ معاً، فيُضافُ
/// سطرٌ ثانٍ إلى Payments ويُخصَمُ الرصيدُ مَرّتين. العقدُ هُنا ثلاثُ طبقاتٍ لا واحدة:
/// فهرسٌ فريدٌ في القاعدة، وقفلُ الصّفِّ قبلَ القرار، ورسالةٌ عربيةٌ حين يسبقُ أحدٌ.
/// </summary>
public sealed class PaymentUniquenessContractTests
{
    [Fact]
    public void Upgrade_AddsTheUniqueIndexOnlyWhenNoDuplicatesExist()
    {
        var upgrader = Source("Data", "DatabaseUpgrader.cs");

        Assert.Contains("UX_Payments_InvoiceId", upgrader, StringComparison.Ordinal);
        // الفهرسُ الفريدُ على قاعدةٍ فيها تكرارٌ يفشلُ ويُبطئُ الإقلاعَ كلَّهُ: العدُّ أولاً.
        Assert.Contains("HAVING COUNT(*) > 1", upgrader, StringComparison.Ordinal);
        Assert.Contains("الفهرسُ الفريدُ مؤجَّلٌ", upgrader, StringComparison.Ordinal);
    }

    [Fact]
    public void FreshSchema_DeclaresTheSameUniqueness()
    {
        // الترقيةُ وحدها تُغفلُ قاعدةً جديدةً تنشأُ من النموذجِ مباشرة.
        Assert.Contains(
            "modelBuilder.Entity<Payment>().HasIndex(p => p.InvoiceId).IsUnique();",
            Source("Data", "AppDbContext.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void PaymentPath_LocksTheRowAndTranslatesTheRace()
    {
        var service = Source("Services", "PaymentService.cs");

        Assert.Contains("LIMIT 1 FOR UPDATE", service, StringComparison.Ordinal);
        Assert.Contains("IsDuplicateInvoicePayment", service, StringComparison.Ordinal);
        Assert.Contains("سبقتك دفعةٌ على هذه الفاتورة", service, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkAsPaid_RechecksAfterTheLock()
    {
        var service = Source("Services", "InvoiceService.cs");

        // بدونِ إعادةِ القراءةِ يقرّرُ الكودُ على نسخةٍ من الذاكرةِ حملتها استعلاماتٌ
        // سابقةٌ للقفلِ، فتبقى الفاتورةُ «غيرَ مدفوعةٍ» في الرأسِ ولو دفعَها آخر.
        Assert.Contains("LIMIT 1 FOR UPDATE", service, StringComparison.Ordinal);
        Assert.Contains("await _context.Entry(invoice).ReloadAsync();", service, StringComparison.Ordinal);
        Assert.Contains("IsDuplicateInvoicePayment", service, StringComparison.Ordinal);
    }

    [Fact]
    public void LedgerBackfill_RunsOnlyOnTheMigrationThatAddedTheColumn()
    {
        var upgrader = Source("Data", "DatabaseUpgrader.cs");

        // كان التحديثانِ يَجريانِ كلَّ إقلاعٍ فيمحوانِ أيَّ تصحيحٍ يدويٍّ للعملة.
        Assert.Contains("var currencyAddedNow = !ColumnExists(\"CashBoxTransactions\", \"Currency\");",
            upgrader, StringComparison.Ordinal);
        Assert.Contains("if (currencyAddedNow)", upgrader, StringComparison.Ordinal);
        var gate = upgrader.IndexOf("if (currencyAddedNow)", StringComparison.Ordinal);
        var second = upgrader.IndexOf("if (currencyAddedNow)", gate + 1, StringComparison.Ordinal);
        Assert.True(second > gate, "تعبئةُ العملةِ غيرُ محجوبةٍ مرتينِ — العمودُ والإصلاحُ معاً.");
    }

    [Fact]
    public void CoaFallback_NeverFansOutToEveryDevice()
    {
        var control = Source("Services", "DeviceControlService.cs");

        // السجلُّ الفارغُ كان يرسلُ اسمَ المشتركِ وأسراءَ كلِّ جهازٍ إلى كلِّ الجهازات.
        Assert.Contains("SessionNasIpsAsync(username)", control, StringComparison.Ordinal);
        Assert.Contains("if (sessionIps.Count == 0)", control, StringComparison.Ordinal);
        Assert.Contains("لم تُبعثْ نبضةٌ لكل الأجهزة", control, StringComparison.Ordinal);
    }

    private static string Source(params string[] parts)
    {
        var root = RepositoryRoot();
        var path = Path.Combine(root, Path.Combine(parts));
        Assert.True(File.Exists(path), $"ملفٌّ مفقود: {path}");
        return File.ReadAllText(path);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        Assert.True(directory is not null, "جذرُ المستودعِ غيرُ موجودٍ بجانبِ الاختبار.");
        return directory.FullName;
    }
}
