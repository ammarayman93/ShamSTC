using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ISPSystem.Controllers;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// الحدُّ التصاعديُّ على الدخول بالاسم (البندُ 4.6) يُقاسُ هنا على قاعدةٍ رميةٍ بالخدماتِ
/// نفسها التي يركّبُها Startup. ثلاثُ مسائلَ هي جوهرُ البندِ، وكلُّ اختبارٍ يقيسُ واحدةً منها:
///
/// 1) **المفتاحُ الاسمُ لا العنوانُ**: كلُّ طلبٍ في هذا الملفِ كلِّهِ يصلُ من عنوانٍ واحدٍ
///    (<see cref="Ip"/>)، فلا يمكنُ أن يُفتَرَضَ تبريرٌ بأنَّ الجارَ نجا لأنَّ عنوانَهُ غيرُ
///    عنوانِ المتعثِّر. لو كانَ الحدُّ بالعنوانِ لظهرَ السؤالُ على الاسمِ الهادئِ هنا.
/// 2) **السقفُ خمسُ محاولاتٍ/دقيقةٍ بالعنوانِ لم يمسَسْهُ أحدٌ**: البوابةُ في وسيطِ الحدِّ
///    لا في البابِ، وشاهدُها ثابتٌ في ApiRateLimitingTests.cs:182 («بوّابتَا الدخولِ خمسٌ»).
///    الحدُّ التصاعديُّ طبقةٌ فوقَها، لا بديلٌ عنها.
/// 3) **لا طرفَ ثالثاً**: لا reCAPTCHA ولا صورةٌ تُحمَلُ من الخارجِ، فالسؤالُ يُحسَبُ هُنا
///    ويُرسَمُ هُنا، والجوابُ لا يُخبَّرُ في القاعدةِ ولا يخرجُ في الردِّ.
///
/// ما لا يدّعيهِ هذا الحدُّ يُذكَرُ لأنَّهُ يهمُّ من يقرأُ الرقمَ ثلاثةً: الورقةُ تحملُ
/// السؤالَ في «aria-label» لتبقى الشاشةُ قارِئةً لذوي الإعاقةِ، فالرافعةُ تُغلي صيدَ الآليِ
/// ولا تسدّهُ؛ والسدُّ الباقي هو قفلُ ثمانِ عثراتٍٍ بخمسَ عشرةَ دقيقةٍ، وهوَ مقيسٌ هنا
/// عامداً لأنَّ الطبقتينِ يجبُ أن تبقيا معاً.
///
/// كلُّ اختبارٍ يكتبُ اسمَ حسابٍ خاصّاً بهِ: عدّادُ القفلِ وأوراقُ السؤالِ تبقى في القاعدةِ
/// بينَ الاختباراتِ، واسمٌ مشترَكٌ يعني أنَّ عثراتِ اختبارٍ تسرقُ مفتاحَ اختبارٍ آخر.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class LoginCaptchaTests : IAsyncLifetime
{
    private const string Password = "S3cret-pass!";
    private const string WrongPassword = "Wr0ng-pass!";
    private const string Ip = "10.0.0.9";
    private const string Gate = "user";

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private IConfiguration? _configuration;

    public LoginCaptchaTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar) ?? "";
        _databaseName = $"shamstc_captcha_{Guid.NewGuid():N}";
    }

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_serverConnectionString)) return;
        IsolatedMySqlGuard.RequireDatabase(_databaseName);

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

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(_connectionString, ServerVersion.AutoDetect(_connectionString))
            .Options;
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
        // السقفُ على قيمتِهِ التشغيليةِ هنا لا على الصفرِ: البندُ كلُّهُ في أن يسألَ البابُ
        // بعدَ ثلاثٍ، فإطفاءُ الحدِّ في الحوضِ يقيسُ باباً لا يُستعمَلُ في الإنتاجِ.
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["Jwt:Key"] = "login-captcha-test-signing-key-0123456789",
                ["TwoFactor:Issuer"] = "ShamSTC-TEST",
                ["LoginGuard:CaptchaAtFailures"] = "3"
            }).Build();

        await using var desk = Desk();
        await desk.Context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString)) return;
        var admin = new MySqlConnectionStringBuilder(_serverConnectionString) { Database = "" };
        await using var connection = new MySqlConnection(admin.ToString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
    }

    // ------------------------------------------------------------------ السقفُ ومفتاحُهُ

    [Fact]
    public void TheCeiling_ComesFromTheDoor_AndGarbageFallsBackToThree()
    {
        Assert.Equal(3, Ceiling(null));
        Assert.Equal(3, Ceiling(""));
        Assert.Equal(3, Ceiling("ثلاثة"));
        Assert.Equal(3, Ceiling("٣"));
        Assert.Equal(3, Ceiling(" 3 "));
        Assert.Equal(0, Ceiling("0"));
        Assert.Equal(1, Ceiling("1"));
        Assert.Equal(20, Ceiling("20"));

        // السالبُ بابٌ مفتوحٌ لا سقفٌ: الصفرُ والمطفأُ سواءٌ في IsRequired، والقيمةُ تبقى
        // كما قرأتُها اليدُ حتى يُسألَ التشغيلُ «كم ضبطتَ؟» فلا تُقلَبُ إجابَتُهُ في الظلِّ.
        Assert.Equal(-5, Ceiling("-5"));
        Assert.False(Ladder(-5).IsRequired(new AuthSecurityService.LockState { Attempts = 99 }));
        Assert.False(Ladder(0).IsRequired(new AuthSecurityService.LockState { Attempts = 99 }));
    }

    [Fact]
    public void TheLadder_IsKeyedByAttemptsNotByAddress()
    {
        var ladder = Ladder(3);

        Assert.False(ladder.IsRequired(null!));
        Assert.False(ladder.IsRequired(new AuthSecurityService.LockState { Attempts = 0 }));
        Assert.False(ladder.IsRequired(new AuthSecurityService.LockState { Attempts = 2 }));
        Assert.True(ladder.IsRequired(new AuthSecurityService.LockState { Attempts = 3 }));
        Assert.True(ladder.IsRequired(new AuthSecurityService.LockState { Attempts = 7 }));

        // القفلُ سيّدٌ: على اسمٍ مقفولٍ لا تُعرَضُ ورقةٌ، فالردُّ يجبُ أن يبقى «انتظرْ»
        // لا «حلَّ ثم انتظرْ» — ومن يقرأُ السؤالَ على بابٍ مقفلٍ يظنُّ أنَّ الجوابَ يفتحُهُ.
        Assert.False(ladder.IsRequired(new AuthSecurityService.LockState
        {
            Attempts = 9, Locked = true, MinutesLeft = 11
        }));
    }

    // ------------------------------------------------------------------ السؤالُ بعدَ ثلاثٍ

    [MySqlFact]
    public async Task ThreeFailuresOnOneName_StopTheDoorAtTheQuestion()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-ask");

        for (var i = 0; i < 3; i++)
            OrdinalText.Has("غير صحيحة", Denial(await LoginAsync("cap-ask", WrongPassword)));

        var asked = Refusal(await LoginAsync("cap-ask", WrongPassword));
        var paperId = asked.GetProperty("captchaId").GetString()!;
        var svg = asked.GetProperty("captcha").GetString()!;

        Assert.True(asked.GetProperty("captchaRequired").GetBoolean());
        Assert.Equal("asked", asked.GetProperty("stage").GetString());
        Assert.Equal(LoginCaptchaService.PaperMinutes * 60, asked.GetProperty("expiresInSeconds").GetInt32());

        // عقدُ الردِّ خمسةُ حقولٍ لا سادسَ لها: لو تسرّبَ الجوابُ لكانَ في هذهِ القائمةِ.
        Assert.Equal(new[] { "captcha", "captchaId", "captchaRequired", "expiresInSeconds", "stage" },
            asked.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        var row = await PaperRowAsync(paperId);
        Assert.NotEqual(paperId, row.TokenHash);
        Assert.Equal(64, row.TokenHash.Length);
        Assert.All(row.TokenHash.ToCharArray(), c => Assert.True(Uri.IsHexDigit(c),
            $"بصمةُ الورقةِ ليستْ ستعشريّةً: {row.TokenHash}"));
        Assert.Equal(Gate, row.AccountType);
        Assert.Equal("cap-ask", row.Username);
        Assert.Null(row.UsedAt);
        Assert.Equal(0, row.Attempts);

        // السؤالُ المرئيُّ هو سؤالُ الصفِّ نفسِهِ: لا عرضٌ على شاشةٍ وجوابٌ من نسخةٍ أخرى.
        OrdinalText.Has($"{row.OperandLeft} {row.Op} {row.OperandRight} = ?", svg);
        Assert.StartsWith("<svg", svg);

        await using var audit = Desk();
        Assert.Equal(1, await audit.Context.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "LoginCaptchaRequired" && a.Username == "cap-ask"));
    }

    [MySqlFact]
    public async Task AQuietNeighbour_OnTheSameAddress_IsNeverAsked()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-noisy");
        await AddUserAsync(desk, "cap-quiet");

        for (var i = 0; i < 3; i++)
            await LoginAsync("cap-noisy", WrongPassword);

        // كلُّ ما في هذا الحوضِ من عنوانٍ واحدٍ، فهذا الدخولُ الناجحُ هو البرهانُ لا غيرُهُ:
        // حدٌّ بالعنوانِ كانَ سيمنعُ الهادئَ أو يسألُهُ قبلَ الكلمةِ.
        var neighbour = Payload(await LoginAsync("cap-quiet", Password));
        Assert.False(string.IsNullOrWhiteSpace(neighbour.GetProperty("token").GetString()));

        await using var read = Desk();
        Assert.Equal(0, await read.Context.LoginCaptchas.AsNoTracking()
            .CountAsync(c => c.Username == "cap-quiet"));
        Assert.False(await read.Context.AuthLockouts.AsNoTracking()
            .AnyAsync(l => l.AccountType == Gate && l.Username == "cap-quiet"));

        // والمتعثِّرُ يُسألُ وحدَهُ بعدَ ثلاثٍ، لا بعدَ ثمانٍ كما لو كانَ السؤالُ فرعاً من القفلِ.
        var noisy = Refusal(await LoginAsync("cap-noisy", WrongPassword));
        Assert.True(noisy.GetProperty("captchaRequired").GetBoolean());
    }

    [MySqlFact]
    public async Task RefusingToAnswer_DoesNotFeedThePasswordCounter()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-idle");

        for (var i = 0; i < 3; i++)
            await LoginAsync("cap-idle", WrongPassword);

        // ثلاثُ جولاتٍ على السؤالِ بلا جوابٍ: لا عثرةَ واحدةَ تُضافُ على الكلمةِ، فخطأٌ في
        // صورةٍ ليس تخميناً لسرٍّ — وإلا صارَ الحدُّ يُقرِّبُ صاحبَ الحسابِ من قفلِهِ.
        for (var i = 0; i < 3; i++)
            Refusal(await LoginAsync("cap-idle", WrongPassword));

        await using var read = Desk();
        var card = await read.Context.AuthLockouts.AsNoTracking()
            .SingleAsync(l => l.AccountType == Gate && l.Username == "cap-idle");
        Assert.Equal(3, card.FailedAttempts);
        Assert.Null(card.LockedUntil);

        Assert.Equal(3, await read.Context.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "LoginFailed" && a.Username == "cap-idle"));
        Assert.Equal(3, await read.Context.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "LoginCaptchaRequired" && a.Username == "cap-idle"));
    }

    // ------------------------------------------------------------------ الجوابُ الصحيحُ

    [MySqlFact]
    public async Task TheRightAnswer_OpensTheQuestionGate_AndThePaperDiesBehindIt()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-open");

        for (var i = 0; i < 3; i++)
            await LoginAsync("cap-open", WrongPassword);

        var first = Refusal(await LoginAsync("cap-open", WrongPassword));
        var paperId = first.GetProperty("captchaId").GetString()!;
        var row = await PaperRowAsync(paperId);

        // الجوابُ يُسقطُ السؤالَ لا يفتحُ البابَ: الكلمةُ ما زالتْ هي المقياسُ، فالعدُّ الآنَ أربعةٌ.
        OrdinalText.Has("غير صحيحة", Denial(await LoginAsync(
            "cap-open", WrongPassword, paperId, Answer(row))));

        await using var spent = Desk();
        var dead = await spent.Context.LoginCaptchas.AsNoTracking()
            .SingleAsync(c => c.TokenHash == row.TokenHash);
        Assert.NotNull(dead.UsedAt);
        Assert.Equal(Ip, dead.UsedIp);
        Assert.Equal(0, dead.Attempts);

        // ولا تُستعملُ مرّةً ثانيةً: العدُّ أربعةٌ والورقةُ ميتةٌ، فيعودُ السؤالُ بورقةٍ جديدةٍ.
        var replay = Refusal(await LoginAsync("cap-open", Password, paperId, Answer(row)));
        Assert.Equal("retry", replay.GetProperty("stage").GetString());
        var freshId = replay.GetProperty("captchaId").GetString()!
            ?? throw new InvalidOperationException("لا ورقةَ في ردِّ السؤالِ.");
        Assert.NotEqual(paperId, freshId);

        var fresh = await PaperRowAsync(freshId);
        var opened = Payload(await LoginAsync("cap-open", Password, freshId, Answer(fresh)));
        Assert.False(string.IsNullOrWhiteSpace(opened.GetProperty("token").GetString()));

        await using var after = Desk();
        Assert.False(await after.Context.AuthLockouts.AsNoTracking()
            .AnyAsync(l => l.AccountType == Gate && l.Username == "cap-open"));
    }

    [MySqlFact]
    public async Task APaperIssuedForOneName_DoesNotOpenANeighboursDoor()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-holder");
        await AddUserAsync(desk, "cap-thief");

        for (var i = 0; i < 3; i++)
        {
            await LoginAsync("cap-holder", WrongPassword);
            await LoginAsync("cap-thief", WrongPassword);
        }

        var held = Refusal(await LoginAsync("cap-holder", WrongPassword));
        var heldId = held.GetProperty("captchaId").GetString()!;
        var heldRow = await PaperRowAsync(heldId);

        var stolen = Refusal(await LoginAsync("cap-thief", WrongPassword));
        var stolenId = stolen.GetProperty("captchaId").GetString()!;
        Assert.NotEqual(heldId, stolenId);

        // ورقةُ الجارِ وجوابُها الصحيحُ على اسمٍ آخرَ: البابُ لا يفتحُ ولا الكلمةَ تُقرَأُ،
        // فيعودُ السؤالُ بورقةٍ جديدةٍ لهذا الاسمِ — والعدُّ لم يزِدْ لأنَّ البابَ لم يمرَّ.
        var retried = Refusal(await LoginAsync("cap-thief", WrongPassword, heldId, Answer(heldRow)));
        Assert.Equal("retry", retried.GetProperty("stage").GetString());
        var secondId = retried.GetProperty("captchaId").GetString()!;
        Assert.NotEqual(heldId, secondId);
        Assert.NotEqual(stolenId, secondId);

        await using var read = Desk();
        var untouched = await read.Context.LoginCaptchas.AsNoTracking()
            .SingleAsync(c => c.TokenHash == heldRow.TokenHash);
        Assert.Null(untouched.UsedAt);
        Assert.Equal(0, untouched.Attempts);

        var card = await read.Context.AuthLockouts.AsNoTracking()
            .SingleAsync(l => l.AccountType == Gate && l.Username == "cap-thief");
        Assert.Equal(3, card.FailedAttempts);

        // وورقتُهُ الحيّةُ تُفتَحُ بِهِ: الربطُ بالنساجِ والاسمِ لا بالصدفةِ.
        var mine = await PaperRowAsync(secondId, Gate, "cap-thief");
        var opened = Payload(await LoginAsync("cap-thief", Password, secondId, Answer(mine)));
        Assert.False(string.IsNullOrWhiteSpace(opened.GetProperty("token").GetString()));
    }

    [MySqlFact]
    public async Task ArabicIndicDigits_AreTheSameNumberToTheDoor()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-indic");

        for (var i = 0; i < 3; i++)
            await LoginAsync("cap-indic", WrongPassword);

        var asked = Refusal(await LoginAsync("cap-indic", WrongPassword));
        var paperId = asked.GetProperty("captchaId").GetString()!;
        var row = await PaperRowAsync(paperId);
        Assert.True(row.Answer > 0, $"السؤالُ مُصمَّمٌ ليعطيَ جواباً موجباً، لا {row.Answer}.");

        // أصابعٌ على لوحةٍ عربيةٍ أو جوالٌ يكتبُ «٤٢»: الرفضُ هنا عطلٌ في الحارسِ لا ذنبُ المستخدمِ.
        var body = Payload(await LoginAsync("cap-indic", Password, paperId, ToArabicIndic(row.Answer)));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("token").GetString()));
    }

    // ------------------------------------------------------------------ الورقةُ تموتُ

    [MySqlFact]
    public async Task FiveWrongAnswers_KillThePaper_BeforeTheRightOneArrives()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-die");

        var paper = await desk.Captcha.IssueAsync(Gate, "cap-die", Ip)
            ?? throw new InvalidOperationException("الحارسُ لم يمنحْ ورقةً.");
        var row = await PaperRowAsync(paper.Id);
        var wrong = (row.Answer + 1).ToString(CultureInfo.InvariantCulture);

        for (var i = 0; i < LoginCaptchaService.MaxAnswersPerPaper; i++)
            Assert.False(await VerifyAsync(paper.Id, wrong, "cap-die"));

        // الورقةُ خامسةُ أجوبةٍ لا سادسةَ لها: والجوابُ الصحيحُ بعدَها لا يُكافَأُ بمرورٍ.
        Assert.False(await VerifyAsync(paper.Id, Answer(row), "cap-die"));

        await using var read = Desk();
        var dead = await read.Context.LoginCaptchas.AsNoTracking()
            .SingleAsync(c => c.TokenHash == row.TokenHash);
        Assert.Equal(LoginCaptchaService.MaxAnswersPerPaper, dead.Attempts);
        Assert.NotNull(dead.UsedAt);
    }

    [MySqlFact]
    public async Task AnExpiredPaper_IsWorthless_AndForgedTokensWithIt()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-aged");

        var paper = await desk.Captcha.IssueAsync(Gate, "cap-aged", Ip)
            ?? throw new InvalidOperationException("الحارسُ لم يمنحْ ورقةً.");
        var row = await PaperRowAsync(paper.Id);

        await using var aged = Desk();
        var card = await aged.Context.LoginCaptchas.SingleAsync(c => c.TokenHash == row.TokenHash);
        card.ExpiresAt = DateTime.Now.AddMinutes(-1);
        await aged.Context.SaveChangesAsync();

        // العمرُ شرطٌ مستقلٌّ عن صحةِ الجوابِ: ورقةٌ بائتةٌ بجوابٍ صحيحٍ لا تمرُّ.
        Assert.False(await VerifyAsync(paper.Id, Answer(row), "cap-aged"));
        Assert.False(await VerifyAsync(paper.Id + "00", Answer(row), "cap-aged"));
        Assert.False(await VerifyAsync("", Answer(row), "cap-aged"));
        Assert.False(await VerifyAsync(null!, Answer(row), "cap-aged"));
        Assert.False(await VerifyAsync(paper.Id, "ليس رقماً", "cap-aged"));
        Assert.False(await VerifyAsync(paper.Id, new string('7', 40), "cap-aged"));

        await using var read = Desk();
        var stillLive = await read.Context.LoginCaptchas.AsNoTracking()
            .SingleAsync(c => c.TokenHash == row.TokenHash);
        Assert.Null(stillLive.UsedAt);
    }

    [MySqlFact]
    public async Task ANewPaper_BuriesTheLiveOne_AndPrunesWhatDiedAYearAgo()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-many");

        var old = await desk.Captcha.IssueAsync(Gate, "cap-many", Ip)
            ?? throw new InvalidOperationException("الحارسُ لم يمنحْ ورقةً.");
        var oldRow = await PaperRowAsync(old.Id);

        // شاهدٌ ميّتٌ من ثلاثةِ أيامٍ: لا سؤالَ عليهُ، فيُمحى عندَ أولِ ورقةٍ جديدةٍ.
        var graveyard = AuthSecurityService.HashToken("deadbeef-deadbeef");
        await using (var aged = Desk())
        {
            aged.Context.LoginCaptchas.Add(new LoginCaptcha
            {
                TokenHash = graveyard,
                AccountType = Gate,
                Username = "cap-many",
                OperandLeft = 12,
                OperandRight = 7,
                Op = LoginCaptchaService.OpMinus,
                CreatedAt = DateTime.Now.AddDays(-3),
                ExpiresAt = DateTime.Now.AddDays(-3),
                UsedAt = DateTime.Now.AddDays(-3)
            });
            await aged.Context.SaveChangesAsync();
        }

        var neu = await desk.Captcha.IssueAsync(Gate, "cap-many", Ip)
            ?? throw new InvalidOperationException("الحارسُ لم يمنحْ ورقةً.");

        await using var read = Desk();
        Assert.Equal(1, await read.Context.LoginCaptchas.AsNoTracking()
            .CountAsync(c => c.Username == "cap-many" && c.UsedAt == null));
        Assert.False(await read.Context.LoginCaptchas.AsNoTracking()
            .AnyAsync(c => c.TokenHash == graveyard));

        // القديمةُ مستهلَكةٌ لا محذوفةٌ: الأثرُ يبقى شاهداً على أنَّ البابَ سألَ مرتينِ.
        var buried = await read.Context.LoginCaptchas.AsNoTracking()
            .SingleAsync(c => c.TokenHash == oldRow.TokenHash);
        Assert.NotNull(buried.UsedAt);

        // ورقةُ الجارِ لا تمسُّها ورقةُ هذا الاسمِ: التطهيرُ مقصورٌ على النساجِ والاسمِ.
        Assert.NotNull(await read.Context.LoginCaptchas.AsNoTracking()
            .SingleOrDefaultAsync(c => c.TokenHash == AuthSecurityService.HashToken(neu.Id) && c.UsedAt == null));
    }

    // ------------------------------------------------------------------ القفلُ فوقَ الحدِّ

    [MySqlFact]
    public async Task EightCountedFailures_LockTheDoor_AboveTheLadder()
    {
        await using var desk = Desk();
        await AddUserAsync(desk, "cap-lock");

        // كلُّ عثرةٍ تُحسَبُ بعدَ الآنَ ثمنُها ورقةٌ محلولةٌ: الطبقتانِ معاً، والرافعةُ لا تُبدِلُ السدَّ.
        for (var i = 1; i < AuthSecurityService.MaxFailures; i++)
            OrdinalText.Has("غير صحيحة", Denial(await BurnFailureAsync("cap-lock")));

        await using var before = Desk();
        Assert.False((await before.Context.AuthLockouts.AsNoTracking()
            .SingleAsync(l => l.AccountType == Gate && l.Username == "cap-lock")).LockedUntil.HasValue);

        OrdinalText.Has("غير صحيحة", Denial(await BurnFailureAsync("cap-lock")));

        // البابُ مقفلٌ، فالردُّ «انتظرْ» لا «حلَّ ثم انتظرْ»: ورقةٌ على قفلٍ توهمُ بأنَّ الجوابَ يفتحُه.
        var barred = Denial(await LoginAsync("cap-lock", WrongPassword));
        OrdinalText.Has("مقفل مؤقتاً", barred);

        await using var read = Desk();
        var card = await read.Context.AuthLockouts.AsNoTracking()
            .SingleAsync(l => l.AccountType == Gate && l.Username == "cap-lock");
        Assert.Equal(AuthSecurityService.MaxFailures, card.FailedAttempts);
        Assert.NotNull(card.LockedUntil);

        // بيدِ الموظفِ يعودُ العدُّ إلى الصفرِ، فلا سؤالَ على عثرةٍ أولىَ بعدَ الفكِّ.
        Assert.Equal(1, await read.Guard.UnlockAsync(Gate, "cap-lock"));
        OrdinalText.Has("غير صحيحة", Denial(await LoginAsync("cap-lock", WrongPassword)));
    }

    // ------------------------------------------------------------------ بوابةُ العميلِ

    [MySqlFact]
    public async Task TheClientDoor_UsesTheSameLadder_OnItsOwnCounter()
    {
        await using var desk = Desk();
        // الاسمُ واحدٌ في اللائحتينِ عمداً: لو اشتركتْ «user» و«client» في العدّادِ لسألَ البابُ
        // الموظفَ على عثراتِ مشتركَ في بوابةِ العميلِ — وهوَ أعطبُ من أن يُترَكَ بلا شاهدٍ.
        const string shared = "cap-shared";
        await AddUserAsync(desk, shared);
        await AddClientAsync(desk, shared);

        for (var i = 0; i < 3; i++)
            OrdinalText.Has("غير صحيحة", Denial(await ClientLoginAsync(shared, WrongPassword)));

        var asked = Refusal(await ClientLoginAsync(shared, WrongPassword));
        var paperId = asked.GetProperty("captchaId").GetString()!;
        var row = await PaperRowAsync(paperId, "client", shared);
        Assert.Equal("client", row.AccountType);

        // وبوابةُ الموظفِ للاسمِ نفسِهِ لا تسألُ أحداً: عدُّها صفرٌ وصفٌّ أوراقِها خالٍ.
        var staff = Payload(await LoginAsync(shared, Password));
        Assert.False(string.IsNullOrWhiteSpace(staff.GetProperty("token").GetString()));
        Assert.Equal(0, await desk.Context.LoginCaptchas.AsNoTracking()
            .CountAsync(c => c.AccountType == Gate && c.Username == shared));

        var opened = Payload(await ClientLoginAsync(shared, Password, paperId, Answer(row)));
        Assert.False(string.IsNullOrWhiteSpace(opened.GetProperty("token").GetString()));

        await using var audit = Desk();
        Assert.Equal(1, await audit.Context.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "ClientLoginCaptchaRequired" && a.Username == shared));
    }

    // -------------------------------------------------------------------------------- البنية

    [MySqlFact]
    public async Task Upgrade_RebuildsTheTable_AndKeepsTheAnswerOutOfTheSchema()
    {
        await using var context = new AppDbContext(_options!, _secrets!);
        await using (var drop = new MySqlConnection(_connectionString))
        {
            await drop.OpenAsync();
            await ExecuteAsync(drop, "DROP TABLE LoginCaptchas");
        }

        DatabaseUpgrader.Upgrade(context);
        Assert.Empty(DatabaseUpgrader.Failures);

        var columns = await QueryAsync(@"
            SELECT CONCAT(COLUMN_NAME, ':', IFNULL(CHARACTER_MAXIMUM_LENGTH, 0))
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'LoginCaptchas'
            ORDER BY COLUMN_NAME");
        Assert.Equal(new[]
        {
            "AccountType:16", "Attempts:0", "CreatedAt:0", "ExpiresAt:0", "Id:0", "Op:4",
            "OperandLeft:0", "OperandRight:0", "TokenHash:64", "UsedAt:0", "UsedIp:45", "Username:100"
        }, columns);

        // لا عمودَ جوابٍ ولا عمودَ توكنٍ نصّيٍّ: البصمةُ والعاملانِ والعمليةُ ما يكفي، فسرقةُ
        // الجدولِ لا تُخرجُ مفاتيحَ أوراقٍ حيّةٍ ولا مفتاحاً لاسمٍ جارٍ.
        Assert.DoesNotContain(columns, c => c.StartsWith("Answer", StringComparison.Ordinal));
        Assert.DoesNotContain(columns, c => c.StartsWith("Token", StringComparison.Ordinal)
            && !c.StartsWith("TokenHash", StringComparison.Ordinal));

        var indexes = await QueryAsync(@"
            SELECT DISTINCT CONCAT(INDEX_NAME, '(', NON_UNIQUE, ')') AS K
            FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'LoginCaptchas'
            ORDER BY K");
        Assert.Equal(new[]
        {
            "IX_LoginCaptchas_Account_User_Used(1)", "IX_LoginCaptchas_ExpiresAt(1)",
            "IX_LoginCaptchas_TokenHash(0)", "PRIMARY(0)"
        }, indexes);

        // الحارسُ يعملُ على الجدولِ الذي بناهُ المرقّعُ لا على الذي بناهُ النموذجُ وحدَهُ.
        await using (var desk = Desk())
        {
            var paper = await desk.Captcha.IssueAsync(Gate, "cap-upgrade", Ip)
                ?? throw new InvalidOperationException("الحارسُ لم يمنحْ ورقةً على جدولٍ مُرقَّمٍ.");
            var row = await PaperRowAsync(paper.Id);
            Assert.True(await VerifyAsync(paper.Id, Answer(row), "cap-upgrade"));
        }

        // الترقيةُ لا تهدمُ ما بنَتْ: دورةٌ ثانيةُ تُبقي الشاهدَ ولا تُسقطُ سطراً في الفشلِ.
        DatabaseUpgrader.Upgrade(context);
        Assert.Empty(DatabaseUpgrader.Failures);
        await using var after = Desk();
        Assert.Equal(1, await after.Context.LoginCaptchas.AsNoTracking()
            .CountAsync(c => c.Username == "cap-upgrade"));
    }

    // ------------------------------------------------------------------------------------ أدوات

    private DeskSession Desk() => new(_options!, _secrets!, _configuration!);

    private static int Ceiling(string? value)
    {
        IConfiguration? config = value == null
            ? null
            : new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["LoginGuard:CaptchaAtFailures"] = value }).Build();
        return Ladder(config).AtFailures;
    }

    private static LoginCaptchaService Ladder(int atFailures) =>
        new(null!, null!, new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["LoginGuard:CaptchaAtFailures"] =
                atFailures.ToString(CultureInfo.InvariantCulture) }).Build(),
            NullLogger<LoginCaptchaService>.Instance);

    private static LoginCaptchaService Ladder(IConfiguration? config) =>
        new(null!, null!, config, NullLogger<LoginCaptchaService>.Instance);

    /// <summary>
    /// ورقةٌ حيّةٌ تُحفَظُ ببصمتِها، فالسؤالُ عن الصفِّ لا يكونُ إلا بالبصمةِ: هكذا يسألُ
    /// البابُ نفسُهُ حين يريدُ أن يعرفَ جوابَ الورقةِ التي في يدِ الشاشةِ.
    /// </summary>
    private async Task<LoginCaptcha> PaperRowAsync(string paperId, string accountType = Gate, string? username = null)
    {
        await using var read = Desk();
        var hash = AuthSecurityService.HashToken(paperId);
        var row = await read.Context.LoginCaptchas.AsNoTracking().SingleOrDefaultAsync(c => c.TokenHash == hash);
        if (row == null) throw new InvalidOperationException($"لا ورقةَ ببصمةِ اسمٍ مُختبَرٍ ({username}).");
        Assert.Equal(accountType, row.AccountType);
        if (username != null) Assert.Equal(username, row.Username);
        return row;
    }

    /// <summary>
    /// الجوابُ يُحسَبُ من عاملَيِ السؤالِ لا من عمودٍ في القاعدةِ، فالقياسُ يأخذُ العاملانِ
    /// ويُعيدُ تركيبَ العمليةِ — ولو وُجِدَ عمودُ جوابٍ لمرَّ هذا بصمتٍ على خطأٍ فيهِ.
    /// </summary>
    private static string Answer(LoginCaptcha row)
    {
        var value = row.Op switch
        {
            LoginCaptchaService.OpMinus => row.OperandLeft - row.OperandRight,
            LoginCaptchaService.OpTimes => row.OperandLeft * row.OperandRight,
            _ => row.OperandLeft + row.OperandRight
        };
        Assert.Equal(value, row.Answer);
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ToArabicIndic(int value) => new string(
        value.ToString(CultureInfo.InvariantCulture).ToCharArray()
            .Select(d => (char)('٠' + (d - '0')))
            .ToArray());

    /// <summary>
    /// عثرةٌ واحدةٌ على الكلمةِ تُحسَبُ في العدّادِ: إن سألَ البابُ حلَّتِ الورقةَ ثم أعدتُ
    /// المحاولةَ، فلا تُترَكُ ثلاثُ عثراتٍ تُقيَمُ على أنَّها تسعةٌ لأنَّ الحارسَ حالَ دونَها.
    /// </summary>
    private async Task<IActionResult> BurnFailureAsync(string username)
    {
        var first = await LoginAsync(username, WrongPassword);
        if (first is not BadRequestObjectResult) return first;

        var paperId = Refusal(first).GetProperty("captchaId").GetString()!
            ?? throw new InvalidOperationException("ردُّ السؤالِ بلا ورقةٍ.");
        var row = await PaperRowAsync(paperId, username: username);
        return await LoginAsync(username, WrongPassword, paperId, Answer(row));
    }

    private Task<IActionResult> LoginAsync(string username, string password)
        => LoginAsync(username, password, null, null);

    private async Task<IActionResult> LoginAsync(string username, string password, string? paperId, string? answer)
    {
        await using var request = Desk();
        return await request.Auth.Login(new LoginDto
        {
            Username = username, Password = password, CaptchaId = paperId, CaptchaAnswer = answer
        });
    }

    private Task<IActionResult> ClientLoginAsync(string username, string password)
        => ClientLoginAsync(username, password, null, null);

    private async Task<IActionResult> ClientLoginAsync(string username, string password, string? paperId, string? answer)
    {
        await using var request = Desk();
        return await request.Auth.ClientLogin(new LoginDto
        {
            Username = username, Password = password, CaptchaId = paperId, CaptchaAnswer = answer
        });
    }

    private async Task<bool> VerifyAsync(string paperId, string answer, string username)
    {
        await using var request = Desk();
        return await request.Captcha.VerifyAsync(paperId, answer, Gate, username, Ip);
    }

    private async Task<User> AddUserAsync(DeskSession desk, string username)
    {
        var user = new User
        {
            Username = username,
            Password = desk.Passwords.Hash(Password),
            FullName = "موظفُ الحدِّ التصاعديِّ",
            Role = "Employee",
            Status = "Active"
        };
        desk.Context.Users.Add(user);
        await desk.Context.SaveChangesAsync();
        return user;
    }

    private async Task<Client> AddClientAsync(DeskSession desk, string username)
    {
        var client = new Client
        {
            Username = username,
            Password = desk.Passwords.Hash(Password),
            FullName = "مشتركُ الحدِّ التصاعديِّ",
            Status = "Active",
            Role = "Client"
        };
        desk.Context.Clients.Add(client);
        await desk.Context.SaveChangesAsync();
        return client;
    }

    private static System.Text.Json.JsonElement Payload(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(envelope.Success, envelope.Message);
        return System.Text.Json.JsonSerializer.SerializeToElement(envelope.Data);
    }

    /// <summary>الرفضُ الذي يحملُ سؤالاً: 400 وغلافُهُ البياناتيُّ — عقدُ الشاشةِ الجديدُ.</summary>
    private static System.Text.Json.JsonElement Refusal(IActionResult result)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(bad.Value);
        Assert.False(envelope.Success);
        OrdinalText.Has("أجبْ عن السؤالِ", envelope.Message);
        return System.Text.Json.JsonSerializer.SerializeToElement(envelope.Data);
    }

    /// <summary>
    /// الرفضُ الذي لا يسألُ: 401 وغلافٌ نصّيٌّ. تحقّقُ النوعِ هنا هو نفسِهِ شاهدُ أنَّ البابَ
    /// المقفلَ لم يردْ بورقةٍ، لأنَّ ورقةً كانتْ ستقعُ في «BadRequestObjectResult» لا هنا.
    /// </summary>
    private static string Denial(IActionResult result)
    {
        var unauth = Assert.IsType<UnauthorizedObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<string>>(unauth.Value);
        Assert.False(envelope.Success);
        return envelope.Message!;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<List<string>> QueryAsync(string sql)
    {
        var result = new List<string>();
        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>
    /// مكتبٌ واحدٌ = طلبٌ واحدٌ من عنوانٍ واحدٍ: كلُّ سياقٍ قاعدةً جديدةً كما يفعلُ المتصفّحُ،
    /// والعنوانُ ثابتٌ في الحوضِ كلِّهِ لأنَّ البندَ كلَّهُ في أن لا يكونَ هو المفتاحَ.
    /// </summary>
    private sealed class DeskSession : IAsyncDisposable
    {
        public DeskSession(DbContextOptions<AppDbContext> options, SecretProtector secrets, IConfiguration config)
        {
            Context = new AppDbContext(options, secrets);
            Passwords = new PasswordService();
            Audit = new AuditService(Context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);
            Guard = new AuthSecurityService(Context, Passwords,
                new RadiusService(config, NullLogger<RadiusService>.Instance), Audit);
            TwoFactor = new TwoFactorService(Context, secrets, Guard, Audit, config,
                NullLogger<TwoFactorService>.Instance);
            Captcha = new LoginCaptchaService(Context, Audit, config,
                NullLogger<LoginCaptchaService>.Instance);
            Auth = new AuthController(Context, new JwtService(config), Passwords,
                new PermissionService(Context, new MemoryCache(new MemoryCacheOptions())),
                Audit, Guard, TwoFactor, Captcha, NullLogger<AuthController>.Instance)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        Connection = { RemoteIpAddress = IPAddress.Parse(Ip) }
                    }
                }
            };
        }

        public AppDbContext Context { get; }
        public PasswordService Passwords { get; }
        public AuditService Audit { get; }
        public AuthSecurityService Guard { get; }
        public TwoFactorService TwoFactor { get; }
        public LoginCaptchaService Captcha { get; }
        public AuthController Auth { get; }

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL login-ladder tests.";
        }
    }
}
