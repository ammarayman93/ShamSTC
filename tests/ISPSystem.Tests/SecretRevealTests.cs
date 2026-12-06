using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// شاشةٌ تُريء الأدمنَ كلماتِ السرِ فكرةٌ خطيرةٌ قبلَ أن تكونَ مفيدة: التسريبُ لا يأتي من
/// أن أحداً سرقَ القاعدةَ، بل من أن قائمةً عاديةً صارتْ تحملُ مفاتيحَ حيّة، أو من أنَّ
/// «الكشفَ» انقلبَ باباً مفتوحاً في الخادمِ لأنَّ مطوّرًا نسيَ سطرًا في ملفِ النشرِ.
/// لذلكَ يُثبَتُ هنا بأربعةِ أضلاع: البابُ مُطفأٌ في كلِّ ملفٍ يقدرُ على إطفائِه، وكلُّ
/// مسارِ كشفٍ للأدمنِ وحدَه ويرفضُ باسمِ المتغيّرِ لا بـ«ممنوع»، والسطرُ المكتوبُ في
/// التدقيقِ طولٌ ومصدرٌ لا قيمة، والقوائمُ (لوحةُ nas وبطاقاتُ السيرفراتِ) لا تحملُ
/// خاصيةَ سرٍّ أصلاً — فلو تسرّبَ يومًا لكانَ من منفذِ كشفٍ مقصودٍ لا من قائمةٍ عابرة.
/// والكشفُ نفسُه مقاسٌ على MySQL رَميٍّ: سطرٌ واحدٌ باسمِه، لا جدولٌ كلُّه.
/// </summary>
public sealed class SecretRevealTests : IAsyncLifetime
{
    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";

    public SecretRevealTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL") ?? "";
        _databaseName = $"shamstc_secret_reveal_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using (var connection = new MySqlConnection(admin.ToString()))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $"CREATE DATABASE `{_databaseName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
        }

        _connectionString = new MySqlConnectionStringBuilder(_serverConnectionString)
        {
            Database = _databaseName
        }.ToString();

        await using var db = new MySqlConnection(_connectionString);
        await db.OpenAsync();
        await ExecuteAsync(db, @"CREATE TABLE nas (
            id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
            nasname VARCHAR(128) NOT NULL,
            shortname VARCHAR(32),
            type VARCHAR(30) NOT NULL DEFAULT 'mikrotik',
            ports INT, port SMALLINT, secret VARCHAR(60) NOT NULL DEFAULT '',
            server VARCHAR(64), community VARCHAR(64), description VARCHAR(200),
            UNIQUE KEY nasname (nasname))");
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    [MySqlFact]
    public async Task RevealsTheAskedRowAndNothingElse()
    {
        var registry = Registry(_connectionString, "GLOBAL-SECRET");
        await InsertAsync("10.10.0.1", "BRANCH-SECRET-9f2");
        await InsertAsync("10.10.0.2", "GLOBAL-SECRET");

        var one = await registry.RevealSecretAsync(await IdOfAsync("10.10.0.1"));
        Assert.True(one.Ok);
        Assert.Equal("10.10.0.1", one.NasName);
        Assert.Equal("BRANCH-SECRET-9f2", one.Secret);
        Assert.False(one.EqualsGlobal);

        // المطابقُ للسرِّ العامِ يُسمَّى كذلك: النافذُ في clients.conf لا نسخةُ الجدول.
        var two = await registry.RevealSecretAsync(await IdOfAsync("10.10.0.2"));
        Assert.True(two.Ok);
        Assert.True(two.EqualsGlobal);
    }

    [MySqlFact]
    public async Task AbsentRowIsGoneNotAnEmptySecret()
    {
        var registry = Registry(_connectionString, "GLOBAL-SECRET");
        var res = await registry.RevealSecretAsync(9999);

        // فراغٌ بلا سببٍ يُقرأ «السطرُ بلا سرّ» فيُرسَلُ الراوترُ إلى السرِّ العامِ وهو
        // لم يكنْ هناك أصلاً: المفقودُ يُسمَّى مفقوداً، وغيرُ المقروءِ غيرُه.
        Assert.False(res.Ok);
        Assert.False(res.Unreadable);
        Assert.Null(res.Secret);
        Assert.Contains("لا سطر", res.Error);
    }

    [Fact]
    public async Task UnreachableRadiusDbRefusesAsUnreadable()
    {
        var registry = Registry(string.Empty, "GLOBAL-SECRET");
        var res = await registry.RevealSecretAsync(1);

        Assert.False(res.Ok);
        Assert.True(res.Unreadable, "قاعدةٌ غيرُ مضبوطةٍ حالةٌ ثالثةٌ: لا «سطرٌ بلا سرّ» ولا «سطرٌ محذوف».");
    }

    [Fact]
    public void EveryRevealRouteIsAdminOnlyAndGated()
    {
        var source = Source("Controllers", "SecretsController.cs");

        Assert.Contains("[Authorize(Roles = \"Admin\")]", source);
        Assert.DoesNotContain("AllowAnonymous", source);
        // لا سياسةُ موظفينَ تتسرّبُ فوقَ الأدمن: البطاقةُ التي يقرأُها موظفٌ سرٌّ لكلِّ مكتب.
        Assert.DoesNotContain("Policy = \"Staff\"", source);

        // كلُّ مسارٍ يُخرجُ قيمةً يمرُّ بالبابِ قبلَ القراءةِ — لا واحدٌ نسيَ السطر،
        // وكلُّ نداءٍ يسمّي كيانَه لأنَّ سطرَ الرفضِ لا معنىَ لهُ بلا اسمِ ما طُلبَ.
        var gated = Regex.Matches(source, "var denied = await Gate\\(\"(?<entity>\\w+)\", ");
        Assert.Equal(3, gated.Count);
        Assert.Equal(new[] { "NasSecret", "MikroTikDevice", "RadiusGlobalSecret" },
            gated.Cast<Match>().Select(m => m.Groups["entity"].Value).ToArray());
        Assert.Equal(4, Count(source, @"\[HttpGet"));
    }

    [Fact]
    public void ARefusedAttemptLeavesATraceAndStatesItsReach()
    {
        var source = Source("Controllers", "SecretsController.cs");
        var gate = Regex.Match(source, @"private async Task<IActionResult> Gate\([^)]*\)[\s\S]*?\n        \}");
        Assert.True(gate.Success, "لم يُعثرْ على جسمِ البابِ — تغيّرَ الشكلُ فبطلَ الحجابُ.");
        var body = gate.Value;

        // بابٌ مُطفأٌ لا يتركُ أثراً يجعلُ «لم يطلبْ أحدٌ» و«طلبَ أدمنٌ ورُفضَ» سيّانِ.
        Assert.Contains(@"_audit.Log(AuditAction, entity, id,", body);
        Assert.Contains("\"Failure\"", body);
        Assert.DoesNotMatch(@"res\.Secret\b|device\.Password\b|RadiusServer:Secret", body);

        // والرفضُ لا يدّعي أنَّ كلَّ الأسرارِ أُغلقت: كلمةُ مرورِ المشتركِ لها مسارٌ
        // آخرُ لم يكنْ تحتَ هذا البابِ يوماً، ومن يظنُّهُ مغلقاً يطمئنُّ بغيرِ سببٍ.
        Assert.Contains("لا يحكمُ ذلكَ المسارَ", body);

        // لا جوابَ في هذا البابِ يُخبَّأُ في المتصفحِ، ومسارُ المشتركِ القديمُ مثلُها.
        Assert.Equal(4, Count(source, "NoStore\\(\\);"));
        Assert.Matches("GetPassword[\\s\\S]{0,400}no-store", Source("Controllers", "ClientsController.cs"));
    }

    [Fact]
    public void TheClientPasswordAuditLineKeepsItsCount()
    {
        var source = Source("Controllers", "ClientsController.cs");
        var line = Regex.Match(source,
            "_audit\\.Log\\(\"ViewPassword\"[\\s\\S]{0,200}?\\$\"(?<fmt>[^\"]*محرفاً[^\"]*)\"");
        Assert.True(line.Success, "لم يُعثرْ على سطرِ التدقيقِ الذي يسمّي طولَ كلمةِ مرورِ المشتركِ.");

        // الرقمُ خلفَ كلمةِ «Password:» يقعُ تحتَ صاحي السجلِّ فيُمحى، ويبقى السطرُ يعدَّ
        // بلا عددٍ: شاهدٌ لا يُقرأُ أسوأُ من لا شاهدٍ، لأنَّهُ يوحي بأنَّ أحداً عدَّ.
        var sample = Regex.Replace(line.Groups["fmt"].Value, @"\{[^}]+\}", "8");
        Assert.Contains("8 محرفاً", AuditService.Redact(sample));
    }

    [Fact]
    public void TheRefusalNamesTheDoorItNeeds()
    {
        var source = Source("Controllers", "SecretsController.cs");

        // «ممنوع» بلا اسمِ البابِ يتركُ الأدمنَ يفتّشُ في الصلاحياتِ بينما القرارُ في البيئة.
        Assert.Contains("SECRETS_REVEAL_ENABLED", source);
        Assert.Contains("Secrets:RevealEnabled", source);
        Assert.Contains("StatusCode(403", source);
    }

    [Fact]
    public void AuditLinesCarryLengthsNeverValues()
    {
        var source = StripArbitraryCommentLines(Source("Controllers", "SecretsController.cs"));
        var calls = Regex.Matches(source, @"_audit\.Log\((?<args>[^;]*?)\);", RegexOptions.Singleline);

        Assert.True(calls.Count >= 4, $"لا شواهدَ كشفٍ في السجلِ بقدرِ المساراتِ ({calls.Count}).");
        foreach (Match call in calls)
        {
            var args = call.Groups["args"].Value;
            Assert.Matches("محرفاً|فشل الكشف|حاولَ الكشفَ", args);
            // قراءةُ القيمةِ داخلَ سطرِ السجلِ هي التسريبُ الدائمُ الذي لا يمحوه أحد.
            Assert.False(Regex.IsMatch(args, @"res\.Secret\b|device\.Password\b|device\.RadiusSecret\b"),
                $"سطرُ التدقيقِ يقرأُ القيمةَ نفسَها: {args}");
            Assert.False(Regex.IsMatch(args, @"\bsecret\b(?!\s*\.Length)", RegexOptions.IgnoreCase),
                $"سطرُ التدقيقِ يسمّي السرَّ لا طولَهُ: {args}");
        }
    }

    [Fact]
    public void ListsCarryNoSecretPropertyAnywhere()
    {
        // لو أضيفتْ خاصيةُ قيمةٍ إلى لوحةِ nas أو بطاقةِ السيرفرِ لصارتْ كلُّ قراءةِ قائمةٍ
        // تسريباً؛ المنفذُ المقصودُ وحدَهُ يُرجعُها، فالفحصُ على الشكلِ لا على النصِّ.
        foreach (var type in new[] { typeof(RadiusNasRegistry.NasEntry), typeof(MikroTikDeviceResponse) })
        {
            var leaking = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => Regex.IsMatch(p.Name, "secret|password", RegexOptions.IgnoreCase)
                            && p.PropertyType == typeof(string))
                .Select(p => p.Name)
                .ToList();
            Assert.True(!leaking.Any(), $"{type.Name} يحملُ قيمتَه: {string.Join("، ", leaking)}");
        }

        var revealed = typeof(RadiusNasRegistry.NasSecretResult)
            .GetProperty("Secret", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(revealed);
    }

    [Fact]
    public void TheDoorIsOffInEveryFileThatCouldOpenIt()
    {
        var appsettings = File.ReadAllText(RepoFile("appsettings.json"));
        Assert.Matches(@"""Secrets""\s*:\s*\{[^}]*""RevealEnabled""\s*:\s*false", appsettings);

        var compose = File.ReadAllText(RepoFile("docker-compose.yml"));
        Assert.Matches(@"Secrets__RevealEnabled:\s*\$\{SECRETS_REVEAL_ENABLED:-false\}", compose);

        var envExample = File.ReadAllText(RepoFile(".env.example"));
        Assert.Matches(@"(?m)^SECRETS_REVEAL_ENABLED=false\s*$", envExample);
    }

    private static RadiusNasRegistry Registry(string connectionString, string globalSecret)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:RadiusConnection"] = connectionString,
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["RadiusServer:Secret"] = globalSecret,
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new RadiusNasRegistry(config, NullLogger<RadiusNasRegistry>.Instance);
    }

    private async Task InsertAsync(string nasname, string secret)
    {
        await using var db = new MySqlConnection(_connectionString);
        await db.OpenAsync();
        await using var cmd = new MySqlCommand(
            @"INSERT INTO nas (nasname, shortname, type, secret, description)
              VALUES (@h, @s, 'mikrotik', @secret, 'test')", db);
        cmd.Parameters.AddWithValue("@h", nasname);
        cmd.Parameters.AddWithValue("@s", nasname);
        cmd.Parameters.AddWithValue("@secret", secret);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<int> IdOfAsync(string nasname)
    {
        await using var db = new MySqlConnection(_connectionString);
        await db.OpenAsync();
        await using var cmd = new MySqlCommand("SELECT id FROM nas WHERE nasname=@h LIMIT 1", db);
        cmd.Parameters.AddWithValue("@h", nasname);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var cmd = new MySqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }

    private static int Count(string text, string pattern) => Regex.Matches(text, pattern).Count;

    private static string Source(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray()));

    /// <summary>الشروحُ ليست شيفرةً: العقدُ على أسطرِ السجلِ لا على ما يُكتبُ فوقَها.</summary>
    private static string StripArbitraryCommentLines(string text)
        => string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));

    private static string RepoFile(string name) => Path.Combine(RepositoryRoot(), name);

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new FileNotFoundException("لم يُعثر على جذر المستودع بجانب اختبارات ISPSystem.Tests.");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL secret-reveal tests.";
        }
    }
}
