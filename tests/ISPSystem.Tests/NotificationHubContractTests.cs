using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ISPSystem.Hubs;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// جرسٌ لا يصلُ إليهِ أحدٌ لا يُرى معطَّلاً: كانَ المسارُ مكتوباً مرّتينِ — نصٌّ للحارسِ
/// «/notificationHub» ونصٌّ للخريطةِ «/hubs/notifications» — فتُردُّ كلُّ مفاوضةٍ تحملُ
/// توكنَها في الاستعلامِ بـ401 على المسارِ الذي يسمعُهُ السيرفرُ فعلًا، ولا يكتشفُ أحدٌ
/// أنَّ الاتصالَ الفوريَّ مستحيلٌ لأنَّ الشاشةَ تستطلعُ دورياً وتبدو حيّة. العقدُ الآنَ
/// مصدرٌ واحدٌ: اسمٌ في الكلاسِ يُقرأُ في الموضعينِ، ومن كتبَ نصّاً ثانياً يُكشَفُ هنا.
/// </summary>
public sealed class NotificationHubContractTests
{
    [Fact]
    public void HubPath_HasASingleSourceAndIsTheMappedOne()
    {
        Assert.Equal("/hubs/notifications", NotificationHub.HubPath);

        var startup = File.ReadAllText(Path.Combine(RepositoryRoot(), "Startup.cs"));
        OrdinalText.Has("MapHub<NotificationHub>(NotificationHub.HubPath)", startup,
            "الخريطةُ تقرأُ من المصدرِ الواحدِ");
        OrdinalText.Has("StartsWithSegments(NotificationHub.HubPath)", startup,
            "استخراجُ التوكنِ يقرأُ من المصدرِ الواحدِ");

        // لا نصٌّ ثانٍ باقٍ: الحارسُ القديمُ لو عادَ حرفيّاً انقلبَ المسارُ مجدّداً صامتاً.
        Assert.True(startup.IndexOf("/notificationHub", StringComparison.Ordinal) < 0,
            "بقيَ مسارٌ حرفيٌّ قديمٌ في Startup.cs بعدَ توحيدِ المصدرِ");
    }

    [Fact]
    public void Hub_IsNotOpenToAnonymousOrClientTokens()
    {
        // التوحيدُ يفتحُ البابَ، فالسورُ يجبُ أن يبقىَ مُثبَتاً: لا دخولَ بلا مصادقةٍ،
        // ولا توكنَ بوابةِ عميلٍ يتسلّلُ إلى مجموعةِ موظفٍ برقمٍ مشترَكٍ.
        var hub = File.ReadAllText(Path.Combine(RepositoryRoot(), "Hubs", "NotificationHub.cs"));
        var before = hub[..hub.IndexOf("class NotificationHub", StringComparison.Ordinal)];

        Assert.True(Regex.IsMatch(before, @"\[Authorize\("), "فقدَ الجرسُ حارسَ المصادقةِ");
        OrdinalText.Has("Roles = \"Admin,Accountant,Support,Employee,Technician,SalesPerson\"", before,
            "أدوارُ الجرسِ هي أدوارُ شاشةِ الإشعاراتِ");
    }

    /// <summary>
    /// لا دليلَ على اتصالٍ فوريٍّ في المستودعِ: عميلُ SignalR غيرُ موجودٍ، فالجرسُ اليومَ
    /// استطلاعٌ دوريٌّ. هذا الإثباتُ يمنعُ أن يُكتبَ في تقريرٍ أنَّ النقلَ الفوريَّ يعملُ
    /// لأنَّ المسارَ صارَ صحيحاً — تصحيحُ المسارِ شرطٌ لا نتيجةٌ.
    /// </summary>
    [Fact]
    public void RealtimeClient_IsNotClaimedAnywhereInTheUi()
    {
        var pkg = File.ReadAllText(Path.Combine(RepositoryRoot(), "frontend", "package.json"));
        Assert.False(pkg.Contains("@microsoft/signalr", StringComparison.Ordinal),
            "حزمةُ SignalR دخلتِ الواجهةَ: يجبُ اختبارُ الاتصالِ الفوريِّ قبلَ أيِّ إعلانٍ عنهُ");

        var callers = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "frontend", "src"), "*",
                SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"hubConnection|signalr", RegexOptions.IgnoreCase))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(callers.Count == 0,
            "ملفاتٌ تذكرُ عميلاً فوريّاً بلا اختبارِ اتصالٍ: " + string.Join(", ", callers));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
