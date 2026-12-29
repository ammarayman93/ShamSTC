using System.Globalization;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace ISPSystem.Tests;

/// <summary>
/// بوابةٌ واحدةٌ تسألُ قبلَ أيِّ كتابةٍ: هل هذه القاعدةُ قاعدةُ اختبارٍ حقّاً؟
/// لا تُستعملُ بديلاً عن عزلِ السيرفرِ نفسِهِ، بل حاجزاً ثانياً بعده: حتى لو شُرِبَ
/// متغيّرُ البيئةِ من خادمٍ آخرَ، لا يمرُّ اسمُ قاعدةٍ حيّةٍ ولا مضيفٌ خارجُ الحلقةِ.
/// ومنذَ #423 لا يمرُّ خادمٌ حلقيٌّ بلا علامةِ ملكيةٍ تُقرَأُ منهُ حيّاً: الحلقةُ
/// الراجعةُ قد تحملُ خادمَ شجرةِ عملٍ أخرى، والكتابةُ عليهِ تُجرّي هذا الفرعَ على قاعدةِ غيرِهِ.
/// </summary>
public static class IsolatedMySqlGuard
{
    public const string EnvVar = "SHAMSTC_TEST_MYSQL";

    /// <summary>المنفذُ الذي بُرهنَتِ الملكيةُ عليهِ، تُصدِّرُهُ طبقةُ القاعدةِ مع سلسلةِ الاتصالِ.</summary>
    public const string PortEnvVar = "SHAMSTC_QA_PORT";

    /// <summary>اسمُ قاعدةِ العلامةِ الحيّةِ التي كتبتْها هذهِ الشجرةُ وحدَها.</summary>
    public const string OwnerDbEnvVar = "SHAMSTC_QA_OWNER_DB";

    private const int MarkerProbeSeconds = 15;

    private static readonly Regex OwnerDbShape = new(
        "^shamstc_qa_owner_[0-9a-f]{8,32}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> ProvenMarkers = new(StringComparer.Ordinal);
    private static readonly object ProofLock = new();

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

        // الفحصُ بعدَ الحلقةِ الراجعةِ لا قبلَها: المضيفُ الغريبُ يُرفضُ بأوضحِ أسبابِهِ ولا
        // يُفتَحُ لهُ اتصالٌ، ثم تُطلبُ الملكيةُ لأنَّ العلامةَ تُقرَأُ من خادمٍ حيٍّ.
        RequireOwnership(raw, parsed);

        return raw;
    }

    /// <summary>
    /// الطبقةُ الثانيةُ (#423): لا يكفي أن يكونَ المضيفُ حلقةً راجعةً، فالحلقةُ قد تحملُ
    /// خادمَ شجرةِ عملٍ أخرى والكتابةُ عليهِ تُجرّي هذا الفرعَ على قاعدةِ غيرِهِ. الملكيةُ
    /// برهانٌ من فمِ الخادمِ: قاعدةُ علامةٍ كتبتْها هذهِ الشجرةُ وحدَها على المنفذِ المسمّى.
    /// لا متغيّرَ بيئةٍ يُعفي من هذا الفحصِ ولا أمرَ إكراهٍ يمرُّ من هنا.
    /// </summary>
    private static void RequireOwnership(string raw, MySqlConnectionStringBuilder parsed)
    {
        var ownerDb = Environment.GetEnvironmentVariable(OwnerDbEnvVar);
        var provedPort = Environment.GetEnvironmentVariable(PortEnvVar);
        // «Port» في MySqlConnector عددٌ بلا إشارةٍ، والفحصُ يقارَنُ بمنفذِ الورقةِ الصحيحِ
        // (١٠٢٤–٦٥٥٣٥)، فلا معنىً لتمريرِ رقمٍ كبيرٍ بلا إشارةٍ إلى مقارنةٍ بالحدودِ.
        var gap = OwnershipProofGap(ownerDb, provedPort, (int) parsed.Port);
        if (gap != null)
            throw new InvalidOperationException(gap);

        ProveMarkerLive(raw, parsed, ownerDb!);
    }

    /// <summary>
    /// فحصُ التصريحاتِ وحدَهُ بلا اتصالٍ: يعيدُ null حينَ تتّسقُ العلامةُ والمنفذُ مع سلسلةِ
    /// الاتصالِ، ورسالةَ الرفضِ وإلّا. دالةٌ صريحةٌ لأنَّ الورقةَ تُقاسُ في الطبقةِ الخاليةِ
    /// من القاعدةِ، فلا يُفتَحُ منفذٌ ولا يُلمَسُ خادمٌ في اختبارِ وحدةٍ.
    /// </summary>
    public static string? OwnershipProofGap(string? ownerDb, string? portText, int connectionStringPort)
    {
        if (string.IsNullOrWhiteSpace(ownerDb))
            return $"{OwnerDbEnvVar} غيرُ مضبوطٍ: ملكيةُ الخادمِ غيرُ مثبوتةٍ، فلا كتابةَ على حلقةٍ " +
                   "راجعةٍ قد تحملُ خادمَ شجرةِ عملٍ أخرى. شغّلِ الطبقةَ عبرَ qa/run-tests.sh db، " +
                   "أو أثبِتِ الملكيةَ بأمرِ claim في qa/isolated_mysql.py.";

        if (!OwnerDbShape.IsMatch(ownerDb))
            return $"علامةُ الملكيةِ في {OwnerDbEnvVar} والمسماةُ «{ownerDb}» لا تطابقُ الشكلَ " +
                   "«shamstc_qa_owner_<رقمٌ ستَّ عشريٌّ من ٨ إلى ٣٢ خانةً>»: لا تُقرأُ علامةٌ من خادمٍ " +
                   "لا تملِكُهُ هذهِ الشجرةُ ولا تُختلَقُ لهُ.";

        if (string.IsNullOrWhiteSpace(portText))
            return $"{PortEnvVar} غيرُ مضبوطٍ: العلامةُ تُقرَأُ على منفذٍ مُسمّى، فلا تُصدَّرُ سلسلةُ " +
                   "اتصالٍ بلا المنفذِ الذي بُرهنَ عليهِ.";

        var trimmed = portText.Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var provedPort)
            || provedPort is < 1024 or > 65535)
            return $"«{portText}» في {PortEnvVar} ليس رقمَ منفذٍ صحيحٍ بين ١٠٢٤ و٦٥٥٣٥: " +
                   "برهانٌ على رقمٍ ساقطٍ لا يُثبِتُ شيئاً.";

        if (provedPort != connectionStringPort)
            return $"المنفذُ المبرهنُ عليهِ في {PortEnvVar} والمسماةُ {provedPort} لا يطابقُ منفذَ " +
                   $"سلسلةِ الاتصالِ {connectionStringPort}: الحاجزُ يُصدِّرُ السلسلةَ والمنفذَ معاً، " +
                   "فتبديلُ أحدِهِما وحدَهُ لا يمرُّ.";

        return null;
    }

    /// <summary>
    /// البرهانُ الحيُّ: يسألُ الخادمَ نفسَهُ عن قاعدةِ العلامةِ، لا عن ورقةٍ في qa/. يُجرَّبُ
    /// مرةً واحدةً لكلِّ (مضيفٍ، منفذٍ، علامةٍ) لأنَّ الطبقةَ الكتابيّةَ تسألُ قبلَ كلِّ صنفٍ.
    /// </summary>
    private static void ProveMarkerLive(string raw, MySqlConnectionStringBuilder parsed, string ownerDb)
    {
        var key = string.Concat(parsed.Server, "|", parsed.Port.ToString(CultureInfo.InvariantCulture),
            "|", ownerDb.ToLowerInvariant());
        lock (ProofLock)
        {
            if (ProvenMarkers.Contains(key))
                return;
        }

        using var connection = new MySqlConnection(
            new MySqlConnectionStringBuilder(raw) { Database = string.Empty }.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandTimeout = MarkerProbeSeconds;
        command.CommandText =
            "SELECT SCHEMA_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @name";
        command.Parameters.AddWithValue("@name", ownerDb);
        var seen = command.ExecuteScalar() as string;
        if (!string.Equals(seen, ownerDb, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"العلامةُ «{ownerDb}» غيرُ مرئيّةٍ على الخادمِ الحيِّ في المنفذِ {parsed.Port}: " +
                "الحكمُ من فمِ الخادمِ لا من ورقةِ الشجرةِ، فلا كتابةَ على خادمٍ لا يحملُ علامتَها.");

        lock (ProofLock)
        {
            ProvenMarkers.Add(key);
        }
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
