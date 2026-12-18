using MySqlConnector;

namespace ISPSystem.Tests;

/// <summary>
/// بوابةٌ واحدةٌ تسألُ قبلَ أيِّ كتابةٍ: هل هذه القاعدةُ قاعدةُ اختبارٍ حقّاً؟
/// لا تُستعملُ بديلاً عن عزلِ السيرفرِ نفسِهِ، بل حاجزاً ثانياً بعده: حتى لو شُرِبَ
/// متغيّرُ البيئةِ من خادمٍ آخرَ، لا يمرُّ اسمُ قاعدةٍ حيّةٍ ولا مضيفٌ خارجُ الحلقةِ.
/// </summary>
public static class IsolatedMySqlGuard
{
    public const string EnvVar = "SHAMSTC_TEST_MYSQL";

    private static readonly string[] ForbiddenDatabases =
    {
        "isp", "isp_system", "radius", "freeradius", "shamstc", "shamstc_prod",
        "mysql", "information_schema", "performance_schema", "sys", "test",
    };

    public static string? ServerConnectionString()
    {
        var raw = Environment.GetEnvironmentVariable(EnvVar);
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    /// <summary>سلسلةُ اتصالِ الخادمِ المعزولِ، أو استثناءٌ يشرحُ لماذا رُفضَ التشغيلُ.</summary>
    public static string RequireServer()
    {
        var raw = ServerConnectionString()
            ?? throw new InvalidOperationException(
                $"{EnvVar} غيرُ مضبوطٍ: الاختباراتُ الكتابيّةُ لا تعملُ إلا على قاعدةِ اختبارٍ معزولةٍ.");

        MySqlConnectionStringBuilder parsed;
        try
        {
            parsed = new MySqlConnectionStringBuilder(raw);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(EnvVar + " ليست سلسلةَ اتصالِ MySQL صالحةً.", ex);
        }

        var host = parsed.Server ?? "";
        if (host is not ("127.0.0.1" or "localhost" or "::1"))
            throw new InvalidOperationException(
                $"المضيفُ «{host}» ليس حلقةً راجعةً: قاعدةُ الاختبارِ يجبُ أن تكونَ محليّةً معزولةً.");

        if (!string.IsNullOrWhiteSpace(parsed.Database))
            RequireDatabase(parsed.Database);

        return raw;
    }

    /// <summary>اسمُ قاعدةٍ رميّةٌ مقبولٌ، أو استثناءٌ. القاعدةُ الحيّةُ لا تمرُّ هنا أبداً.</summary>
    public static string RequireDatabase(string database)
    {
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("اسمُ قاعدةِ الاختبارِ فارغٌ.");

        foreach (var forbidden in ForbiddenDatabases)
        {
            if (string.Equals(database, forbidden, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"«{database}» اسمٌ محجوزٌ لقاعدةٍ حقيقيّةٍ أو نظاميّةٍ — لا تُستعملُ قاعدةَ اختبارٍ.");
        }

        if (!database.StartsWith("shamstc_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"«{database}» لا تبدأُ بـ«shamstc_»: قواعدُ الاختبارِ رميّةٌ بأسماءَ مُعرَّفةٍ فقط.");

        if (database.Length > 64)
            throw new InvalidOperationException(
                "اسمُ قاعدةِ الاختبارِ أطولُ من ٦٤ حرفاً — حدُّ المعرِّفِ في MySQL، والاسمُ يُقتطعُ صامتاً فيُخلَطُ بها.");

        return database;
    }
}
