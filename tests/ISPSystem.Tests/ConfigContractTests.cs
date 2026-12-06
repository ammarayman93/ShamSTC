using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// بابٌ في ملفِ النشرِ ومقبضٌ في الشيفرةِ لا يراهُما مُصرِّفٌ معاً: يُمحى سطرٌ من
/// `docker-compose.yml`، أو يُبدَّلُ اسمٌ في `appsettings.json`، أو يبقى مفتاحٌ يُقرأُ
/// بلا أيِّ بابٍ — والنتيجةُ ميزةٌ تعملُ على افتراضٍ قديمٍ في بيئةٍ لا تعرفُ أنَّها
/// أُطفِئتْ: فصلُ المنتهين، أو النسخُ إلى Drive، أو جسرُ التحليلات. هذهِ العقودُ
/// تقرأُ الأضلاعَ (الشيفرةُ، `appsettings.json`، `docker-compose.yml`، `.env.example`)
/// من نصِّها وحدَهُ: لا يُطلَبُ تشغيلُ التطبيقِ ولا قاعدةٌ ولا شبكةٌ.
/// الاتجاهانِ معاً مُثبَتانِ لأنَّ أحادِيَّ الكسرِ كاذبٌ: مفتاحٌ يُقرأُ ولا بابَ لهُ يعني
/// ضبطاً لا يصلُ أبداً، وبابٌ يُمرَرُ ولا يقرؤُهُ أحدٌ يعني زينةٌ في ملفِ النشرِ تُوهِمُ
/// من يقرؤهُ أنَّ الطبقةَ فعّالةٌ — وهو خطأُ Redis الذي صحَّحتْهُ هذهِ الجولةُ.
/// </summary>
public sealed class ConfigContractTests
{
    /// <summary>أسماءٌ يستهلكُها إطارُ العملِ أو نظامُ الحاويةِ لا كودُ التطبيقِ.</summary>
    private static readonly string[] FrameworkKeys =
    {
        "ASPNETCORE_ENVIRONMENT", "ASPNETCORE_URLS", "DOTNET_ENVIRONMENT", "TZ",
        // ومسارُ البحثِ نفسُهُ: «هل الأداةُ في الصورةِ؟» سؤالٌ عن نظامِ الملفاتِ لا عن
        // ضبطٍ للتطبيقِ، وجعلُهُ باباً يعني أنَّ متغيّرَ بيئةٍ واحداً يكفي لإخفاءِ rclone
        // عن النسخِ صامتاً — وهو أخطرُ من أن يُعرَضَ كقبضَةٍ على الشاشةِ.
        "PATH", "PATHEXT",
    };

    private static readonly string[] DeadKnobAllowList =
    {
        // مفاتيحُ يقرؤُها Microsoft.Extensions.Logging مباشرةً بلا سطرٍ في الشيفرةِ.
        "Logging__LogLevel__Default", "Logging__LogLevel__Microsoft.AspNetCore",
    };

    [Fact]
    public void ConfigKeysReadByCode_AreReachableFromTheDeployFiles()
    {
        var reads = CodeReads();
        var doors = DeclaredKeys();
        var declared = DeclaredEnvNames();

        // عدّادٌ لا يفرغُ: ماسحٌ لا يجدُ شيئاً أخضرُ من ماسحٍ يُكسَرُ ولا يُصلِحُ.
        Assert.True(reads.Keys.Count > 40, $"لم تُقرأْ مفاتيحُ الإعداداتِ من الشيفرةِ كما يُفترضُ ({reads.Keys.Count}).");
        Assert.True(reads.Envs.Count > 4, $"لم تُقرأْ أسماءُ البيئةِ من الشيفرةِ كما يُفترضُ ({reads.Envs.Count}).");
        Assert.True(doors.Count > 60, $"لم تُقرأْ أبوابُ النشرِ كما يُفترضُ ({doors.Count}).");
        Assert.True(declared.Count > 60, $"لم تُقرأْ أسماءُ البيئةِ المعلَنةُ كما يُفترضُ ({declared.Count}).");

        var offenders = reads.Keys
            .Where(kv => !DoorExists(kv.Key, doors))
            .Select(kv => $"مفتاحُ `{kv.Key}` في {kv.Value}")
            .ToList();

        // وأسماءُ البيئةِ التي يقرؤُها GetEnvironmentVariable مباشرةً: إن لم تُعلَن في
        // `.env.example` ولا تُمرَّر في النشرِ فلا بيئةَ أصلًا فيها اسمٌ ينتظرُهُ الكودُ.
        // وأسماءُ إطارِ العملِ مستثناةٌ كما في العقدِ الآخرِ: ASPNETCORE_ENVIRONMENT يقرؤُهُ
        // الإطارُ نفسُهُ لا هذا التطبيقُ، فعدُّهُ مقبضاً خاصّاً يحسبُ بابَ النظامِ في جردِنا.
        offenders.AddRange(reads.Envs
            .Where(kv => !FrameworkKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) &&
                         !declared.Contains(kv.Key) && !DoorExists(kv.Key.Replace("__", ":"), doors))
            .Select(kv => $"بيئةُ `{kv.Key}` في {kv.Value}")
            .ToList());

        Assert.True(offenders.Count == 0,
            "يقرؤُهُ الكودُ ولا بابَ لَهُ في appsettings.json ولا في docker-compose.yml ولا في .env.example — " +
            "ميزةٌ تعملُ على افتراضٍ لا يُضبطُ إلا بإعادةِ بناءِ الصورةِ:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void DeployPassesNoKeyTheCodeNeverReads()
    {
        var backendEnv = BackendEnvironmentKeys();
        var reads = CodeReads();

        Assert.True(backendEnv.Count > 40, $"لم تُقرأْ كتلةُ بيئةِ الحاويةِ الخلفيةِ كما يُفترضُ ({backendEnv.Count}).");

        var offenders = backendEnv
            .Where(kv => !FrameworkKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) &&
                         !DeadKnobAllowList.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) &&
                         !ReadByCode(kv.Key, reads))
            .Select(kv => $"{kv.Key} في {kv.Value}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "مفاتيحُ تُمرَرُ إلى الحاويةِ ولا يقرؤُها سطرٌ في الشيفرةِ — بابٌ لا يفتحُ على غُرفةٍ:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Secrets_HaveNoBakedDefaults()
    {
        // لا سرَّ في ملفٍ متتبَّعٍ ولا قيمةَ احتياطيةً في نصٍّ: القاعدةُ أنَّ السرَّ من
        // البيئةِ وحدَها، فافتراضٌ مكتوبٌ يعني أنَّ نسخةً ما ستعملُ سرّاً بمفتاحٍ علنيٍّ.
        var appsettings = File.ReadAllText(RepoFile("appsettings.json"));
        var bakedInDefaults = new List<string>();
        var secretCount = 0;
        foreach (Match m in Regex.Matches(appsettings,
                     "\"(?<name>[A-Za-z0-9_]*(?:Key|Password|Passphrase|Secret|Token|Pass)[A-Za-z0-9_]*)\"\\s*:\\s*\"(?<value>[^\"]*)\""))
        {
            secretCount++;
            if (m.Groups["value"].Value.Length > 0)
                bakedInDefaults.Add($"appsettings.json:{LineOf(appsettings, m.Index)} بعد \"{m.Groups["name"].Value}\"");
        }

        Assert.True(secretCount >= 4, $"لم تُقرأْ مفاتيحُ الأسرارِ من appsettings.json كما يُفترضُ ({secretCount}).");

        // والاحتياطياتُ المكتوبةُ في الشيفرةِ نفسها: `config["…:Secret"] ?? "value"`.
        var fallbacks = new List<string>();
        foreach (var file in SourceFiles())
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code,
                         @"(?<key>[""'][^""']*(?:Secret|Password|Passphrase|ApiKey|Token|Pass)[""']\s*\])\s*\?\?\s*""(?<value>[^""]+)"""))
            {
                fallbacks.Add($"{Relative(file)}:{LineOf(code, m.Index)} بعد {m.Groups["key"].Value.Trim('"', '\'')}");
            }
        }

        Assert.True(bakedInDefaults.Count == 0 && fallbacks.Count == 0,
            "أسرارٌ بقيمةٍ افتراضيةٍ مكتوبةٍ — نسخةٌ بلا ضبطٍ تعملُ بمفتاحٍ known:" +
            Environment.NewLine + string.Join(Environment.NewLine, bakedInDefaults.Concat(fallbacks)));
    }

    /// <summary>
    /// ما تقرأُهُ الشيفرةُ: مفتاحُ إعدادٍ (`config["A:B"]` و`GetValue("A:B")` و
    /// `GetSection("A")` و`GetConnectionString("A")`) واسمُ بيئةٍ
    /// (`GetEnvironmentVariable("A_B")`، حرفيّاً أو عبرَ ثابتٍ نصّيٍّ).
    /// </summary>
    private static (Dictionary<string, string> Keys, Dictionary<string, string> Envs) CodeReads()
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var envs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sections = AppsettingsSections();
        var consts = ConstValues();

        foreach (var file in SourceFiles())
        {
            var code = StripComments(File.ReadAllText(file));
            var where = Relative(file);

            // (١) مستقبلٌ اسمُهُ فيه "config": فلا يُلتبَسُ بـ row.TryGetValue("band") ولا
            // بـ JToken.Value<string>("id") — كلاهُما نصٌّ في يدٍ لا علاقةَ لها بالإعداداتِ.
            // سابقُ الاسمِ قد يكونُ صفرَ حروفٍ: Configuration نفسُها تبدأُ بـ Config، ولو
            // شُترِطَ حرفٌ قبلها لتَخلَّطَت مواطنُها كلها وبدا العقدُ أخضرَ كاذباً. وما بعدَ
            // الاسمِ نقطةٌ قد تسبقُها علامةُ استفهامٍ (`configuration?.GetValue`)؛ فمن لم
            // يفتّشْ عنها عدَّ مقبضاً حيّاً ميّتاً وطلبَ حذفَ بابٍ يُقرَأُ.
            const string receiverPattern =
                @"\b(?<receiver>[A-Za-z0-9_]*[Cc]onfig[A-Za-z0-9_]*)\s*\??(?:"
                + @"\[\s*""(?<a>[^""]+)"""
                + @"|\.GetValue(?:<[^>]*>)?\(\s*""(?<b>[^""]+)"""
                + @"|\.GetSection\(\s*""(?<c>[^""]+)"""
                + @"|\.GetRequiredSection\(\s*""(?<c>[^""]+)"""
                + @"|\.GetConnectionString\(\s*""(?<d>[^""]+)"""
                + @"|\bGetConnectionString\(\s*""(?<e>[^""]+)""\))";
            foreach (Match m in Regex.Matches(code, receiverPattern))
            {
                var key = m.Groups["a"].Success ? m.Groups["a"].Value
                          : m.Groups["b"].Success ? m.Groups["b"].Value
                          : m.Groups["c"].Success ? m.Groups["c"].Value + ":*"
                          : m.Groups["d"].Success ? "ConnectionStrings:" + m.Groups["d"].Value
                          : "ConnectionStrings:" + m.Groups["e"].Value;
                keys.TryAdd(key, $"{where}:{LineOf(code, m.Index)}");
            }

            // (٢) اسمُ بيئةٍ حرفيٌّ أو اسمُ ثابتٍ: `GetEnvironmentVariable(TokenEnvVar)`
            // قراءةٌ لا يظهرُ فيها الاسمُ نصّاً في موضعِ النداءِ، فمن لا يفتحُ الثابتَ
            // عدَّ البابَ زينةً وهو يُقرَأُ كلَّ رحلةٍ إلى خدمةِ التحليلاتِ.
            foreach (Match m in Regex.Matches(code,
                         @"\bGetEnvironmentVariable\(\s*(?:""(?<lit>[A-Za-z_][A-Za-z0-9_]{2,})""|(?<id>[A-Za-z_][A-Za-z0-9_.]*))"))
            {
                string? name = null;
                if (m.Groups["lit"].Success) name = m.Groups["lit"].Value;
                else if (consts.TryGetValue(m.Groups["id"].Value.Split('.').Last(), out var resolved)) name = resolved;
                if (name is not null) envs.TryAdd(name, $"{where}:{LineOf(code, m.Index)}");
            }

            // (٣) مسارُ إعدادٍ يصلُ بدالّةٍ وسيطةٍ: `IsTrueConfig("Perf:MoneyIndexesEnabled")`
            // لا مستقبلَ هنا يميّزُ الغرضَ، فيُميَزُ ببنيتِهِ وبأنَّ مقطعَهُ الأولَ قسمٌ حقيقيٌّ
            // في appsettings.json — ف `"a:b"` العابرُ في استعلامٍ أو رسالةٍ لا يدخلُ العدَّ.
            foreach (Match m in Regex.Matches(code, @"""(?<k>[A-Za-z][A-Za-z0-9_]*(?::[A-Za-z0-9_]+)+)"""))
            {
                var key = m.Groups["k"].Value;
                if (!sections.Contains(key.Split(':')[0])) continue;
                keys.TryAdd(key, $"{where}:{LineOf(code, m.Index)}");
            }
        }

        return (keys, envs);
    }

    /// <summary>قيمُ الثوابتِ النصّيّةِ، لفضِّ أسماءِ البيئةِ المكتوبةِ رمزاً في مواضعِ القراءةِ.</summary>
    private static Dictionary<string, string> ConstValues()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles())
        {
            foreach (Match m in Regex.Matches(StripComments(File.ReadAllText(file)),
                         @"\bconst\s+string\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*""(?<value>[^""]*)"""))
            {
                map[m.Groups["name"].Value] = m.Groups["value"].Value;
            }
        }
        return map;
    }

    /// <summary>أسماءُ الأقسامِ العليا في `appsettings.json`: البوابةُ التي تميّزُ مسارَ إعدادٍ من نصٍّ عابرٍ.</summary>
    private static HashSet<string> AppsettingsSections()
    {
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ConnectionStrings" };
        using var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("appsettings.json")));
        foreach (var property in doc.RootElement.EnumerateObject())
            sections.Add(property.Name);
        return sections;
    }

    /// <summary>كلُّ مفاتيحِ `appsettings.json` مساراتٍ كاملةً، وكلُّ `A__B:` في ملفِّ النشرِ.</summary>
    private static HashSet<string> DeclaredKeys()
    {
        var doors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // الشجرَةُ تُسطَّحُ بمحلِّلِ JSON لا بعدٍّ نصيٍّ: `"Backup": { "RetentionDays": … }`
        // يجبُ أن يعطيَ المسارَينِ معاً، فلو ضاعَ أحدهُما كانَ الحكمُ على المفتاحِ عشوائيًّا.
        using (var doc = JsonDocument.Parse(File.ReadAllText(RepoFile("appsettings.json"))))
            Flatten(doc.RootElement, "", doors);

        foreach (Match m in Regex.Matches(ComposeText(), @"^\s*(?<key>[A-Za-z_][A-Za-z0-9_]*(?:__[A-Za-z0-9_]+)+)\s*:", RegexOptions.Multiline))
        {
            var key = m.Groups["key"].Value.Replace("__", ":");
            doors.Add(Regex.Replace(key, @":[0-9]+$", ":*"));   // Cors__Origins__0 → Cors:Origins:*
            doors.Add(key);
        }
        return doors;
    }

    private static void Flatten(JsonElement element, string prefix, HashSet<string> into)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            into.Add(prefix.Length == 0 ? "*" : prefix + ":*");
            for (var i = 0; i < element.GetArrayLength(); i++)
                into.Add($"{prefix}:{i}");
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;
        foreach (var property in element.EnumerateObject())
        {
            var path = prefix.Length == 0 ? property.Name : $"{prefix}:{property.Name}";
            into.Add(path);
            Flatten(property.Value, path, into);
        }
    }

    /// <summary>أسماءُ البيئةِ المعلَنةُ: أسطرُ `.env.example` وكلُّ `${NAME…}` في النشرِ وكلُّ سطرِ `put` في سكربتِ التوليدِ.</summary>
    private static HashSet<string> DeclaredEnvNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Regex.Matches(File.ReadAllText(RepoFile(".env.example")), @"^(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*=", RegexOptions.Multiline))
            names.Add(m.Groups["key"].Value);
        foreach (Match m in Regex.Matches(ComposeText(), @"\$\{(?<key>[A-Za-z_][A-Za-z0-9_]*)"))
            names.Add(m.Groups["key"].Value);
        var newEnv = Path.Combine(RepositoryRoot(), "Scripts", "new-env.sh");
        if (File.Exists(newEnv))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(newEnv), @"^\s*put\s+(?<key>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Multiline))
                names.Add(m.Groups["key"].Value);
        }
        return names;
    }

    private static bool DoorExists(string codeKey, HashSet<string> doors)
    {
        var bare = codeKey.TrimEnd(':', '*');
        if (doors.Contains(codeKey) || doors.Contains(bare)) return true;
        // `GetSection("MikroTik")` يقرؤُ القسمَ كلَّهُ، فيكفيَ أن يكونَ تحتَهُ بابٌ واحدٌ
        // مُعلنٌ (وقد يكونُ الاسمَ نفسَهُ في appsettings). أمّا المفتاحُ المحدَّدُ فلا يُكتَفى
        // فيهِ بأخٍ لهُ: `Scheduling:DisconnectOnExpiry` بابُهُ هذا الاسمُ بعينِهِ، وإلا
        // مرَّ سطرُ نشرٍ محذوفٌ تحتَ ذريعةِ أنَّ الجدولةَ نفسها معلَنةٌ — فليكن ضيّقاً.
        return codeKey.EndsWith(":*", StringComparison.OrdinalIgnoreCase) &&
               doors.Any(d => d.StartsWith(bare + ":", StringComparison.OrdinalIgnoreCase));
    }

    private static bool ReadByCode(string envKey, (Dictionary<string, string> Keys, Dictionary<string, string> Envs) reads)
    {
        var configForm = envKey.Replace("__", ":");
        if (reads.Keys.ContainsKey(configForm) || reads.Envs.ContainsKey(envKey)) return true;
        // المصفوفاتُ: Cors__Origins__0 يقرؤُهُ الكودُ GetSection("Cors:Origins").
        var withoutIndex = Regex.Replace(configForm, @":[0-9]+$", "");
        if (reads.Keys.ContainsKey(withoutIndex) || reads.Keys.ContainsKey(withoutIndex + ":*")) return true;
        // قسمٌ يكفي: من يقرأُ `MikroTik:*` بقسمِهِ يقرأُ كلَّ بابٍ تحتَ MikroTik: ولو فُصّلَ في النشرِ.
        return reads.Keys.Keys.Any(k =>
        {
            var bare = k.TrimEnd(':', '*');
            return bare.Length > 0 &&
                   (configForm.StartsWith(bare + ":", StringComparison.OrdinalIgnoreCase) ||
                    withoutIndex.StartsWith(bare + ":", StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>مفاتيحُ كتلةِ `environment:` في خدمةِ backend فقط — فهي الحاويةُ التي تُقرأُ فيها الإعداداتُ.</summary>
    private static Dictionary<string, string> BackendEnvironmentKeys()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = ComposeText();
        var start = Regex.Match(text, @"\n {2}backend:\r?\n");
        Assert.True(start.Success, "لم تُعثر على خدمةِ backend في docker-compose.yml.");
        var sliceStart = start.Index + start.Length;
        var block = text[sliceStart..];
        var nextService = Regex.Match(block, @"\n {2}[A-Za-z_][A-Za-z0-9_-]*:\r?\n");
        if (nextService.Success) block = block[..nextService.Index];

        foreach (Match m in Regex.Matches(block, @"^\s{4,}(?<key>[A-Z][A-Za-z0-9_]{2,})\s*:", RegexOptions.Multiline))
        {
            // الإزاحةُ تُحسَبُ من أولِ الملفِ لا من طولِ الكتلةِ: لو أُخِذَ الطولُ لزحزحَ كلُّ
            // سطرٍ رقمَهُ سطرًا كاذبًا في رسالةِ الفشلِ — وهو الفخُّ نفسه الذي وقعَ في عدِّ التعليقاتِ.
            found.TryAdd(m.Groups["key"].Value, $"docker-compose.yml:{LineOf(text, sliceStart + m.Index)}");
        }
        return found;
    }

    private static int LineOf(string text, int index) => text[..index].Count(c => c == '\n') + 1;

    private static IEnumerable<string> SourceFiles()
    {
        var root = RepositoryRoot();
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}"));
    }

    private static string Relative(string file) => Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/');

    private static string ComposeText() => File.ReadAllText(RepoFile("docker-compose.yml"));

    /// <summary>
    /// التعليقاتُ خارجُ الحسابِ: المستودعُ يشرحُ نفسَهُ بالعربيةِ، ولو عدَّ كلُّ
    /// `config["…"]` في شرحٍ مفتاحاً لكانَ الحاجزُ يُكسَرُ بالنصِّ لا بالشيفرةِ.
    /// الأسطرُ تُحفَظُ فيبقىَ رقمُ السطرِ في رسالةِ الفشلِ دالاًّ.
    /// </summary>
    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                // السطرُ كلُّهُ تعليقٌ؛ فاصلُ الأسطرِ يضيفُهُ الفرعُ الافتراضيُّ، ولو أُضيفَ
                // هنا لعدَّتِ السطورُ مرَّتينِ ولكانَ رقمُ السطرِ في رسالةِ الفشلِ كاذباً.
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }
                i = Math.Min(source.Length, i + 2);
            }
            else if (c is '"' or '\'' or '@')
            {
                var open = i;
                i = SkipLiteral(source, i);
                kept.Append(source[open..i]);
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }
        return kept.ToString();
    }

    private static int SkipLiteral(string source, int open)
    {
        var at = source[open] == '@';
        var quote = at && open + 1 < source.Length ? source[open + 1] : source[open];
        var i = at ? open + 2 : open + 1;
        while (i < source.Length)
        {
            if (!at && source[i] == '\\' && quote != '`') { i += 2; continue; }
            if (source[i] == quote)
            {
                if (at && i + 1 < source.Length && source[i + 1] == quote) { i += 2; continue; }
                return i + 1;
            }
            if (source[i] == '\n' && !at && quote != '`') return i;
            i++;
        }
        return source.Length;
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }
}
