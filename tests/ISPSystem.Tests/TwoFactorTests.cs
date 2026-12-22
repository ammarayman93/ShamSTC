using System;
using System.Collections.Generic;
using System.Linq;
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
/// البابُ الثاني للموظفين (البند 4.5) يُقاسُ هنا على قاعدةٍ رميةٍ بالخدماتِ نفسها التي
/// يركّبُها Startup، لا بمحاكاةِ ما يُفترَضُ أن يحدث. ثلاثُ مسائِلَ هي جوهرُ البند:
///
/// 1) **اختياريٌّ فعلاً**: حسابٌ لم يطلبْ يدخلُ بكلمةِ سرِّه وحدَها، وحسابٌ طلبَ يدخلُ
///    بكلمةِ سرٍّ ورمز. لا مفتاحٌ عامٌّ في الإعداداتِ يقرّرُ عن أصحابِ الحساباتِ — لأنَّ
///    لوحةً بسبعةِ موظفينَ تُقفِلُ نفسَها على نفسِها بثمنٍ لا يُدفَعُ من شاشة.
/// 2) **الرمزُ هو الدخولُ لا مُرفَقَهُ**: لا توكنَ جلسةٍ ولا «آخرُ دخولٍ» قبلَ الرمز، فلو
///    خرجَ نصفُ مصادَقةٍ إلى العالمِ لكانَ على كلِّ شاشةٍ أن تسألَ «هل اكتملَ الدخول؟».
/// 3) **ورقةُ الاسترجاعِ تُفتَحُ مرةً واحدة**: السرُّ ورموزُ العهدَةِ لا تُقرَأُ نصّاً من
///    القاعدةِ بعدَ كتابتِها، ومن ضاعَ جوالُهُ — أو ضاعتْ حلقةُ مفاتيحِ التشفيرِ — يدخلُ
///    برمزِ استرجاعٍ واحدٍ لا بأبد.
///
/// كلُّ اختبارٍ يكتبُ اسمَ حسابٍ خاصّاً بهِ: عدّادُ القفلِ يبقى في القاعدةِ بينَ
/// الاختباراتِ، وحسابٌ مُشترَكٌ يعني فشلٌ في اختبارٍ يسرقُ مفتاحَ اختبارٍ آخر.
/// </summary>
public sealed class TwoFactorTests : IAsyncLifetime
{
    private const string Password = "S3cret-pass!";
    private const string Ip = "10.0.0.9";

    private readonly string _serverConnectionString;
    private readonly string _databaseName;
    private string _connectionString = "";
    private DbContextOptions<AppDbContext>? _options;
    private SecretProtector? _secrets;
    private IConfiguration? _configuration;

    public TwoFactorTests()
    {
        _serverConnectionString = Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar) ?? "";
        _databaseName = $"shamstc_2fa_{Guid.NewGuid():N}";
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
        // حلقةُ مفاتيحٌ واحدةٌ للمجموعَةِ كلِّها لا لكلِّ مكتبٍ على حدة: ما يُشفَّرُ عندَ
        // التفعيلِ يجبُ أن يُفكَ عندَ الدخولِ بعدَهُ في سياقٍ آخرَ تمامًا كالطلبِ التالي.
        _secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["Jwt:Key"] = "two-factor-test-signing-key-0123456789abcd",
                ["TwoFactor:Issuer"] = "ShamSTC-TEST",
                // الحدُّ التصاعديُّ بالاسمِ بابٌ آخرُ (البندُ 4.6) يقيسُهُ LoginCaptchaTests:
                // هنا السؤالُ عن الرمزِ لا عن الكلمةِ، فلا يُترَكُ ورقةُ سؤالٍ تعبرُ بين
                // اختبارٍ وآخرَ وتغيّرَ جوابَ البابِ من 401 إلى 400 لغيرِ سببٍ يُختبَرُ.
                ["LoginGuard:CaptchaAtFailures"] = "0"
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

    // ------------------------------------------------------------------ الاختيارُ لا الفرض

    [MySqlFact]
    public async Task AnAccountThatNeverAsked_StillEntersWithOneDoor()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-optin");

        Assert.False(await desk.TwoFactor.IsEnabledAsync(user.Id));
        var status = await desk.TwoFactor.StatusAsync(user.Id);
        Assert.False(status.Enabled);
        Assert.Equal(0, status.RecoveryRemaining);

        var body = Payload(await desk.Auth.Login(LoginFor("2fa-optin")));
        Assert.False(body.GetProperty("twoFactorRequired").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("token").GetString()));
    }

    [MySqlFact]
    public async Task AStartedSetup_IsNotYetADoor_AndConfirmingNeedsALiveCode()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-pending");

        var started = await desk.TwoFactor.StartSetupAsync(user, Ip);
        Assert.True(started.Ok, started.Message);
        Assert.False(string.IsNullOrEmpty(started.Secret));
        OrdinalText.Has(started.Secret!, started.Uri);

        // سرٌّ معلَّقٌ لا يفتحُ شيئاً ولا يُنتَظَرُ عندَ الباب: من نصفَ التفعيلَ يدخلُ كما كان.
        Assert.False(await desk.TwoFactor.IsEnabledAsync(user.Id));
        var body = Payload(await desk.Auth.Login(LoginFor("2fa-pending")));
        Assert.False(body.GetProperty("twoFactorRequired").GetBoolean());

        var wrong = await desk.TwoFactor.ConfirmSetupAsync(user, OtherCode(started.Secret!), Ip);
        Assert.False(wrong.Ok);
        Assert.False(await desk.TwoFactor.IsEnabledAsync(user.Id));

        var right = await desk.TwoFactor.ConfirmSetupAsync(user, Code(started.Secret!), Ip);
        Assert.True(right.Ok, right.Message);
        Assert.Equal(TwoFactorService.RecoveryCodeCount, right.Codes!.Length);
        Assert.True(await desk.TwoFactor.IsEnabledAsync(user.Id));
    }

    [MySqlFact]
    public async Task TheSecretAndTheRecoveryCodes_NeverRestInClear()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-atrest");
        var opened = await EnableAsync(desk, user);

        await using var read = Desk();
        var card = await read.Context.UserTwoFactors.AsNoTracking().SingleAsync(t => t.UserId == user.Id);
        Assert.StartsWith(SecretProtector.Prefix, card.SecretCipher);
        Assert.NotEqual(opened.Secret, card.SecretCipher);
        Assert.NotNull(card.LastUsedStep);

        var codes = await read.Context.TwoFactorRecoveryCodes.AsNoTracking()
            .Where(c => c.UserId == user.Id).ToListAsync();
        Assert.Equal(TwoFactorService.RecoveryCodeCount, codes.Count);
        foreach (var row in codes)
        {
            // بصمةٌ من ستٍّ وأربعينَ خانةً ستعشريّةً لا نصٌّ: من سرقَ الجدولَ لم يسرقْ باباً.
            Assert.Equal(64, row.CodeHash.Length);
            Assert.All(row.CodeHash.ToCharArray(), c => Assert.True(Uri.IsHexDigit(c),
                $"بصمةُ رمزِ الاسترجاعِ ليستْ ستعشريّة: {row.CodeHash}"));
            Assert.DoesNotContain(row.CodeHash, opened.Codes!);
        }

        // البصمةُ مفتاحُها الورقةُ لا غيرُها: من رمى جدولاً لم يجدْ باباً، ومن كتبَ رمزاً
        // من دفترٍ بلا شرطةٍ وجدَ بصمتَهُ هنا — فالحفظُ على المطبَّعِ لا على المعروض.
        var fingerprints = codes.Select(c => c.CodeHash).ToHashSet();
        Assert.All(opened.Codes!, code =>
            Assert.Contains(AuthSecurityService.HashToken(TwoFactorService.NormalizeRecoveryCode(code)),
                fingerprints));

        // ولا شيءَ من هذا في سجلِّ التدقيق: تفاصيلُهُ أسماءٌ وعَدَدٌ، لا أسرار.
        var leaks = await read.Context.AuditLogs.AsNoTracking()
            .CountAsync(a => a.Details!.Contains(opened.Secret!) || a.Details!.Contains(opened.Codes![0]));
        Assert.Equal(0, leaks);
    }

    // ------------------------------------------------------------------------------- التمام

    [MySqlFact]
    public async Task ASecondDoor_StopsTheLoginAtTheCode_AndOpensItWithTheCode()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-flow");
        var opened = await EnableAsync(desk, user);

        DateTime stampBefore;
        await using (var before = Desk())
            stampBefore = (await before.Context.Users.AsNoTracking()
                .SingleAsync(u => u.Id == user.Id)).LastLogin!.Value;

        var paused = Payload(await desk.Auth.Login(LoginFor("2fa-flow")));
        Assert.True(paused.GetProperty("twoFactorRequired").GetBoolean());
        Assert.Equal("totp", paused.GetProperty("method").GetString());
        Assert.False(paused.TryGetProperty("token", out _));
        Assert.Equal(TwoFactorService.ChallengeMinutes * 60, paused.GetProperty("expiresInSeconds").GetInt32());
        var challenge = paused.GetProperty("challenge").GetString()!;

        await using (var parked = Desk())
        {
            var stillParked = await parked.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            // الورقةُ لا تُعَدُّ دخولاً: «آخرُ دخولٍ» لم يتحرّك، فلا تُنسَبُ جلسةٌ لم تُصدَرْ.
            Assert.Equal(stampBefore, stillParked.LastLogin);
        }

        var verify = await desk.Auth.VerifyTwoFactor(new TwoFactorVerifyDto
        {
            Challenge = challenge,
            Code = Code(opened.Secret!)
        });
        var session = Payload(verify);
        Assert.False(session.GetProperty("twoFactorRequired").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(session.GetProperty("token").GetString()));
        Assert.Equal(user.Id, session.GetProperty("user").GetProperty("id").GetInt32());
        // عقْدُ الشاشةِ لا يتغيّرُ بين بابٍ وبابين: تقرأُ «token» و«permissions» لا أكثر.
        OrdinalText.Has("permissionsRead", session.GetProperty("user").ToString());
        OrdinalText.Has("token=", desk.Auth.HttpContext.Response.Headers["Set-Cookie"].ToString());

        await using (var after = Desk())
        {
            var loggedIn = await after.Context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
            Assert.True(loggedIn.LastLogin > stampBefore);
        }

        // الورقةُ تُستهلكُ بالدخولِ لا بالقراءة: محاولةٌ ثانيةٌ عليها ميتة.
        var again = await VerifyAsync(challenge, Code(opened.Secret!));
        Assert.False(again.Accepted);
        OrdinalText.Has("استُعملت", again.Message);
    }

    [MySqlFact]
    public async Task AChallengeFromAnEarlierPassword_IsDead_WhenANewerOneIsIssued()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-onepaper");
        var opened = await EnableAsync(desk, user);

        var firstToken = (await LoginAsync("2fa-onepaper")).GetProperty("challenge").GetString()!;
        var secondToken = (await LoginAsync("2fa-onepaper")).GetProperty("challenge").GetString()!;
        Assert.NotEqual(firstToken, secondToken);

        // لا ورقةٌ حيّةٌ ثانيةٌ لحسابٍ واحد: كلُّ ورقةٍ إضافيةٍ فرصةٌ لمَن قرأَ إحداها.
        var stale = await VerifyAsync(firstToken, Code(opened.Secret!));
        Assert.False(stale.Accepted);
        OrdinalText.Has("استُعملت", stale.Message);

        var live = await VerifyAsync(secondToken, Code(opened.Secret!));
        Assert.True(live.Accepted, live.Message);
        Assert.Equal("totp", live.Method);
    }

    [MySqlFact]
    public async Task ForgedAndMissingChallengeTokens_AreRefused_WithoutSpendingThePaper()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-forged");
        var opened = await EnableAsync(desk, user);

        var token = await PaperAsync(user.Id);
        var forged = new string(token.ToCharArray().Reverse().ToArray());

        Assert.False((await VerifyAsync(forged, Code(opened.Secret!))).Accepted);
        Assert.False((await VerifyAsync("", "123456")).Accepted);
        Assert.False((await VerifyAsync(null!, "123456")).Accepted);

        // رمزٌ مشوَّهُ الصيغةِ على ورقةٍ حيّةٍ يُحسَبُ محاولةً ولا يقتلُ الورقة.
        Assert.False((await VerifyAsync(token, "not-a-code")).Accepted);

        var alive = await VerifyAsync(token, Code(opened.Secret!));
        Assert.True(alive.Accepted, alive.Message);
    }

    // ------------------------------------------------------------------------------ الانتهاء

    [MySqlFact]
    public async Task TheChallengePaper_DiesWhenItsMinutesEnd()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-expiry");
        var opened = await EnableAsync(desk, user);

        var challenge = (await LoginAsync("2fa-expiry")).GetProperty("challenge").GetString()!;

        await using var aged = Desk();
        var paper = await aged.Context.TwoFactorChallenges.SingleAsync(c => c.UserId == user.Id);
        paper.ExpiresAt = DateTime.Now.AddMinutes(-1);
        await aged.Context.SaveChangesAsync();

        // رمزٌ صحيحٌ على ورقةٍ ميتةٍ لا يفتحُ باباً: العمرُ شرطٌ مستقلٌّ عن صحةِ الرمز.
        var late = await VerifyAsync(challenge, Code(opened.Secret!));
        Assert.False(late.Accepted);
        OrdinalText.Has("انتهت صلاحيةُ", late.Message);
    }

    [MySqlFact]
    public async Task FiveWrongCodes_OnOnePaper_KillIt_BeforeTheRightCodeArrives()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-attempts");
        var opened = await EnableAsync(desk, user);

        var challenge = (await LoginAsync("2fa-attempts")).GetProperty("challenge").GetString()!;
        var wrong = OtherCode(opened.Secret!);

        for (var i = 0; i < TwoFactorService.MaxCodeAttemptsPerChallenge; i++)
            Assert.False((await VerifyAsync(challenge, wrong)).Accepted);

        // الورقةُ خامسةُ رموزٍ لا سادسةَ لهُ: والبريدُ الصحيحُ بعدَها لا يُكافَأُ بدخول.
        var after = await VerifyAsync(challenge, Code(opened.Secret!));
        Assert.False(after.Accepted);
        OrdinalText.Has("أعدِ تسجيلَ الدخول", after.Message);

        await using var read = Desk();
        var paper = await read.Context.TwoFactorChallenges.AsNoTracking().SingleAsync(c => c.UserId == user.Id);
        Assert.Equal(TwoFactorService.MaxCodeAttemptsPerChallenge, paper.Attempts);
        Assert.NotNull(paper.UsedAt);
    }

    [MySqlFact]
    public async Task ACodeFromASpentStep_IsNotADoor()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-replay");
        var opened = await EnableAsync(desk, user);

        // ختمُ الخطوةِ المستهلَكةِ في الخطوةِ التاليةِ مباشرةً: ما يصلُ الآنَ صارَ قد استُهلِكَ،
        // فلا حاجةَ إلى انتظارِ ثلاثينَ ثانيةً داخلِ الاختبارِ لإثباتِ القاعدة.
        var step = TotpService.CurrentStep();
        await using var marked = Desk();
        var card = await marked.Context.UserTwoFactors.SingleAsync(t => t.UserId == user.Id);
        card.LastUsedStep = step + 1;
        await marked.Context.SaveChangesAsync();

        var replay = await VerifyAsync(await PaperAsync(user.Id), TotpService.Code(opened.Secret!, step));
        Assert.False(replay.Accepted);
        OrdinalText.Has("استُعملَ", replay.Message);
    }

    // البابُ الثاني يُغلَقُ من نافذةِ تفعيلِهِ: الرمزُ الذي أثبتَ أنَّ الجوالَ في اليدِ
    // صارَ مستهلَكاً، فلا يفتحُ بهِ بابٌ ثانٍ في الثلاثينَ ثانيةٍ نفسِها — والرسالةُ تقولُ
    // «انتظرِ الرمزَ التالي»، لا أنَّ الرمزَ خاطئ. القاعدةُ مُثبَتَةٌ هنا عندَ ختمِ الخطوةِ،
    // وهناك في رفضِ رمزٍ من خطوةٍ ميتةٍ على ورقةٍ حيّة.
    [MySqlFact]
    public async Task EnablingTheDoor_SpendsTheCodeThatConfirmedIt()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-setup-spend");

        var started = await desk.TwoFactor.StartSetupAsync(user, Ip);
        Assert.True(started.Ok, started.Message);
        var step = TotpService.CurrentStep();
        var confirmed = await desk.TwoFactor.ConfirmSetupAsync(user, TotpService.Code(started.Secret!, step), Ip);
        Assert.True(confirmed.Ok, confirmed.Message);

        await using var read = Desk();
        var card = await read.Context.UserTwoFactors.AsNoTracking().SingleAsync(t => t.UserId == user.Id);
        Assert.NotNull(card.LastUsedStep);
        Assert.True(card.LastUsedStep >= step,
            $"خُطّةٌ {card.LastUsedStep} اختُتِمَ بها التأكيدُ الحاصلُ في الخطوةِ {step}.");
    }

    // ------------------------------------------------------------------------------ الاسترجاع

    [MySqlFact]
    public async Task ARecoveryCode_OpensTheDoorOnce_AndSaysHowManyAreLeft()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-recovery");
        var opened = await EnableAsync(desk, user);

        var used = await VerifyAsync((await LoginAsync("2fa-recovery")).GetProperty("challenge").GetString()!,
            opened.Codes![0]);
        Assert.True(used.Accepted, used.Message);
        Assert.Equal("recovery", used.Method);
        Assert.Equal(TwoFactorService.RecoveryCodeCount - 1, used.RecoveryRemaining);

        TwoFactorService.Status status;
        await using (var request = Desk())
            status = await request.TwoFactor.StatusAsync(user.Id);
        Assert.Equal(TwoFactorService.RecoveryCodeCount - 1, status.RecoveryRemaining);

        await using var spent = Desk();
        var row = await spent.Context.TwoFactorRecoveryCodes.AsNoTracking()
            .SingleAsync(c => c.UserId == user.Id && c.UsedAt != null);
        Assert.NotNull(row.UsedAt);
        Assert.Equal(Ip, row.UsedIp);

        // الرمزُ المستعملُ لا يعودُ بورقةٍ جديدة: لا مرّةً ثانيةً لمَن وجدَ دفترَك.
        var again = await VerifyAsync((await LoginAsync("2fa-recovery")).GetProperty("challenge").GetString()!,
            opened.Codes![0]);
        Assert.False(again.Accepted);

        // وأخوهُ في الدفترِ ما زالَ باباً.
        var sibling = await VerifyAsync((await LoginAsync("2fa-recovery")).GetProperty("challenge").GetString()!,
            opened.Codes![1]);
        Assert.True(sibling.Accepted, sibling.Message);
        Assert.Equal(TwoFactorService.RecoveryCodeCount - 2, sibling.RecoveryRemaining);
    }

    [MySqlFact]
    public async Task RegeneratingTheSheet_KillsEveryCodeWrittenBefore()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-regen");
        var opened = await EnableAsync(desk, user);

        var fresh = await desk.TwoFactor.RegenerateRecoveryAsync(user, Code(opened.Secret!), Ip);
        Assert.True(fresh.Ok, fresh.Message);
        Assert.Equal(TwoFactorService.RecoveryCodeCount, fresh.Codes!.Length);
        Assert.DoesNotContain(opened.Codes![0], fresh.Codes);

        var old = await VerifyAsync((await LoginAsync("2fa-regen")).GetProperty("challenge").GetString()!,
            opened.Codes![0]);
        Assert.False(old.Accepted);

        var neu = await VerifyAsync((await LoginAsync("2fa-regen")).GetProperty("challenge").GetString()!,
            fresh.Codes[3]);
        Assert.True(neu.Accepted, neu.Message);
        Assert.Equal("recovery", neu.Method);
    }

    [MySqlFact]
    public async Task WhenTheKeyRingIsGone_ARecoveryCodeIsStillADoor()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-keyring");
        var opened = await EnableAsync(desk, user);

        // محاكاةُ ضياعِ حلقةِ DataProtection: نصٌّ بعدَ البادئةِ لا يُفكَ أبداً.
        await using var broken = Desk();
        var card = await broken.Context.UserTwoFactors.SingleAsync(t => t.UserId == user.Id);
        card.SecretCipher = SecretProtector.Prefix + "AAABBBCCCDDD";
        await broken.Context.SaveChangesAsync();

        var totp = await VerifyAsync((await LoginAsync("2fa-keyring")).GetProperty("challenge").GetString()!,
            Code(opened.Secret!));
        Assert.False(totp.Accepted);
        // العطلُ في السيرفرِ لا يُحاسَبُ عليهِ صاحبُ الحسابِ بقفلِ التخمين.
        OrdinalText.Has("تعذّرَ قراءةُ سرِّ", totp.Message);

        await using var untouched = Desk();
        Assert.False(await untouched.Context.AuthLockouts.AsNoTracking()
            .AnyAsync(l => l.AccountType == TwoFactorService.LockoutAccountType && l.Username == "2fa-keyring"));

        var paper = await VerifyAsync((await LoginAsync("2fa-keyring")).GetProperty("challenge").GetString()!,
            opened.Codes![7]);
        Assert.True(paper.Accepted, paper.Message);
        Assert.Equal("recovery", paper.Method);
    }

    // ---------------------------------------------------------------------------- الهدمُ آمن

    [MySqlFact]
    public async Task RemovingTheSecondDoor_NeedsProof_ThenLoginIsSingleDoorAgain()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-disable");
        var opened = await EnableAsync(desk, user);

        Assert.False((await desk.TwoFactor.DisableAsync(user, OtherCode(opened.Secret!), Ip)).Ok);
        Assert.True(await desk.TwoFactor.IsEnabledAsync(user.Id));

        // رمزُ استرجاعٍ واحدٌ يكفي للفكّ: من ضاعَ جوالُهُ لا يُترَكُ قابَعاً على بابٍ لا يراهُ.
        var proof = await desk.TwoFactor.DisableAsync(user, opened.Codes![2], Ip);
        Assert.True(proof.Ok, proof.Message);

        Assert.False(await desk.TwoFactor.IsEnabledAsync(user.Id));
        await using var read = Desk();
        Assert.Equal(0, await read.Context.UserTwoFactors.CountAsync(t => t.UserId == user.Id));
        Assert.Equal(0, await read.Context.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == user.Id));

        var body = await LoginAsync("2fa-disable");
        Assert.False(body.GetProperty("twoFactorRequired").GetBoolean());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("token").GetString()));
    }

    [MySqlFact]
    public async Task AnOlderSessionThanTheWindow_IsRefused_AndWrittenToTheLog()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-stale");

        await using var aged = Desk();
        var stamped = await aged.Context.Users.SingleAsync(u => u.Id == user.Id);
        stamped.LastLogin = DateTime.Now.AddMinutes(-TwoFactorService.SensitiveWindowMinutes - 25);
        await aged.Context.SaveChangesAsync();

        await using var stale = Desk();
        var staleUser = await stale.Context.Users.SingleAsync(u => u.Id == user.Id);

        // جلسةٌ سُرقتْ قبلَ ساعةٍ لا تمنحُ حقَّ تثبيتِ بابٍ ثانٍ ولا حقَّ هدمِهِ.
        var refused = await desk.TwoFactor.StartSetupAsync(staleUser, Ip);
        Assert.False(refused.Ok);
        OrdinalText.Has("أعدِ تسجيلَ الدخولِ", refused.Message);

        var opened = await EnableAsync(desk, user);
        var refusedDisable = await desk.TwoFactor.DisableAsync(staleUser, Code(opened.Secret!), Ip);
        Assert.False(refusedDisable.Ok);
        Assert.True(await desk.TwoFactor.IsEnabledAsync(user.Id));

        await using var audit = Desk();
        Assert.True(await audit.Context.AuditLogs.AsNoTracking()
                .CountAsync(a => a.Action == "TwoFactorSetupStale") >= 2,
            "لا أثرَ في السجلِّ لخطوتَي تفعيلٍ وإلغاءٍ رُفِضتا على جلسةٍ قديمة.");
    }

    [MySqlFact]
    public async Task AnAccountStoppedWhileTheCodeWasOnItsWay_IsNotADoor()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-suspended");
        var opened = await EnableAsync(desk, user);

        var paused = await LoginAsync("2fa-suspended");
        var challenge = paused.GetProperty("challenge").GetString()!;

        await using var stopped = Desk();
        var victim = await stopped.Context.Users.SingleAsync(u => u.Id == user.Id);
        victim.Status = "Suspended";
        await stopped.Context.SaveChangesAsync();

        // أوقفَ الإدارةُ الحسابَ أثناءَ الطلب: الرمزُ الصحيحُ لا يُعيدُهُ إلى اللوحة.
        var attempt = await VerifyAsync(challenge, Code(opened.Secret!));
        Assert.False(attempt.Accepted);
        OrdinalText.Has("موقوفٌ", attempt.Message);

        await using var audit = Desk();
        Assert.True(await audit.Context.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.Action == "TwoFactorBlocked"));
    }

    [MySqlFact]
    public async Task DeletingTheAccount_TakesTheDoorAndItsCodes_LeavingThePaperHarmless()
    {
        await using var desk = Desk();
        var user = await AddUserAsync(desk, "2fa-deleted");
        var opened = await EnableAsync(desk, user);
        var challenge = await PaperAsync(user.Id);

        await using var gone = Desk();
        var victim = await gone.Context.Users.SingleAsync(u => u.Id == user.Id);
        gone.Context.Users.Remove(victim);
        await gone.Context.SaveChangesAsync();

        // البطاقةُ ورموزُ العهدَةِ تابعةٌ للحسابِ بزواجِ مصير؛ ورقةُ الطلبِ شاهدٌ لا تابع.
        Assert.Equal(0, await gone.Context.UserTwoFactors.CountAsync(t => t.UserId == user.Id));
        Assert.Equal(0, await gone.Context.TwoFactorRecoveryCodes.CountAsync(c => c.UserId == user.Id));
        Assert.Equal(1, await gone.Context.TwoFactorChallenges.CountAsync(c => c.UserId == user.Id));

        var attempt = await VerifyAsync(challenge, Code(opened.Secret!));
        Assert.False(attempt.Accepted);
        OrdinalText.Has("لم يعدْ هذا الحسابُ", attempt.Message);
    }

    // ------------------------------------------------------------------------------------ البنية

    private DeskSession Desk() => new(_options!, _secrets!, _configuration!);

    /// <summary>
    /// كلُّ خطوةٍ طلبٌ مستقلٌّ بسياقٍ جديدٍ كما يفعلُ المتصفّحُ: ما كتَبَهُ طلبٌ سابقٌ يُقرَأُ
    /// من القاعدةِ لا من نسخةٍ مثقَّلةٍ في يدِ السياقِ القديمِ — فمحْوُ عمرِ الورقةِ في اختبارٍ
    /// لا يُثبِتُ شيئاً إن قرأَها الحارسُ من ذاكرتِهِ، والحارسُ في الإنتاجِ سياقٌ جديدٌ كلَّ مرة.
    /// </summary>
    private async Task<System.Text.Json.JsonElement> LoginAsync(string username)
    {
        await using var request = Desk();
        return Payload(await request.Auth.Login(LoginFor(username)));
    }

    private async Task<TwoFactorService.Verification> VerifyAsync(string token, string code)
    {
        await using var request = Desk();
        return await request.TwoFactor.VerifyAsync(token, code, Ip);
    }

    private async Task<string> PaperAsync(int userId)
    {
        await using var request = Desk();
        var user = await request.Context.Users.SingleAsync(u => u.Id == userId);
        return (await request.TwoFactor.IssueChallengeAsync(user, Ip)).Token!;
    }

    private async Task<User> AddUserAsync(DeskSession desk, string username)
    {
        var user = new User
        {
            Username = username,
            Password = desk.Passwords.Hash(Password),
            FullName = "موظفُ الاختبارِ الخطويّ",
            Role = "Employee",
            Status = "Active",
            // الختمُ حيٌّ لأنَّ كلَّ خطوةِ تفعيلٍ تُقرأُ عليهِ: بوابةُ الحداثةِ في الخدمةِ نفسها.
            LastLogin = DateTime.Now
        };
        desk.Context.Users.Add(user);
        await desk.Context.SaveChangesAsync();
        return user;
    }

    /// <summary>تفعيلٌ كاملٌ كما يفعلُهُ صاحبُ الحساب: بدءٌ ثم تأكيدٌ برمزٍ حيّ، ويُرجَعُ السرُّ والعهدَة.</summary>
    /// <remarks>
    /// التأكيدُ يستهلكُ رمزَ نافذتِهِ كما يفعلُ البابُ تماماً، والقياسُ بعدَهُ بابٌ في نافذةٍ
    /// لاحقة: فتُترَكُ الخطوتانِ السابقتانِ مستهلَكتينِ دونَ انتظارِ ثلاثينَ ثانيةً داخلَ كلِّ اختبار.
    /// قاعدةُ الاستهلاكِ نفسِها مقيسةٌ في «EnablingTheDoor_SpendsTheCodeThatConfirmedIt».
    /// </remarks>
    private static async Task<TwoFactorService.Result> EnableAsync(DeskSession desk, User user)
    {
        var started = await desk.TwoFactor.StartSetupAsync(user, Ip);
        Assert.True(started.Ok, started.Message);
        var confirmed = await desk.TwoFactor.ConfirmSetupAsync(user, Code(started.Secret!), Ip);
        Assert.True(confirmed.Ok, confirmed.Message);

        var card = await desk.Context.UserTwoFactors.SingleAsync(t => t.UserId == user.Id);
        card.LastUsedStep = TotpService.CurrentStep() - 2;
        await desk.Context.SaveChangesAsync();

        return new TwoFactorService.Result { Ok = true, Secret = started.Secret, Codes = confirmed.Codes };
    }

    private static LoginDto LoginFor(string username) => new() { Username = username, Password = Password };

    private static string Code(string secret) => TotpService.Code(secret, TotpService.CurrentStep());

    /// <summary>
    /// رمزٌ بصيغةٍ صحيحةٍ — ستةُ أرقامٍ لا غير — لا يطابقُ هذا السرَّ في الخطوةِ الحاضرةِ
    /// ولا في جارتِها: بلا هذا لا يكونُ رفضُ الرمزِ الخاطئِ برهاناً، فقد يصادفُ أن يكونَ
    /// «000000» هو البابَ نفسَهُ فيُقيَمُ الفشلُ على غيرِ سببِه.
    /// </summary>
    private static string OtherCode(string secret)
    {
        var step = TotpService.CurrentStep();
        for (var i = 0; i < 40; i++)
        {
            var candidate = TotpService.Code(TotpService.NewSecret(), step);
            if (candidate == TotpService.Code(secret, step)) continue;
            if (step > 0 && candidate == TotpService.Code(secret, step - 1)) continue;
            if (candidate == TotpService.Code(secret, step + 1)) continue;
            return candidate;
        }
        throw new InvalidOperationException("تعذّرَ توليدُ رمزٍ خاطئٍ مؤكَّد.");
    }

    private static System.Text.Json.JsonElement Payload(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        var envelope = Assert.IsType<ApiResponse<object>>(ok.Value);
        Assert.True(envelope.Success, envelope.Message);
        return System.Text.Json.JsonSerializer.SerializeToElement(envelope.Data);
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>مكتبٌ واحدٌ = طلبٌ واحد: سياقُ قاعدةٍ واحدٌ تخدمُهُ الخدماتُ نفسُها المرفوعةُ برفعةِ الطلب.</summary>
    private sealed class DeskSession : IAsyncDisposable
    {
        public DeskSession(DbContextOptions<AppDbContext> options, SecretProtector secrets, IConfiguration config)
        {
            Context = new AppDbContext(options, secrets);
            Passwords = new PasswordService();
            Audit = new AuditService(Context, new HttpContextAccessor(), NullLogger<AuditService>.Instance);
            var guard = new AuthSecurityService(Context, Passwords,
                new RadiusService(config, NullLogger<RadiusService>.Instance), Audit);
            TwoFactor = new TwoFactorService(Context, secrets, guard, Audit, config,
                NullLogger<TwoFactorService>.Instance);
            Captcha = new LoginCaptchaService(Context, Audit, config,
                NullLogger<LoginCaptchaService>.Instance);
            Auth = new AuthController(Context, new JwtService(config), Passwords,
                new PermissionService(Context, new MemoryCache(new MemoryCacheOptions())),
                Audit, guard, TwoFactor, Captcha, NullLogger<AuthController>.Instance)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        public AppDbContext Context { get; }
        public LoginCaptchaService Captcha { get; }
        public PasswordService Passwords { get; }
        public AuditService Audit { get; }
        public TwoFactorService TwoFactor { get; }
        public AuthController Auth { get; }

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL two-factor tests.";
        }
    }
}
