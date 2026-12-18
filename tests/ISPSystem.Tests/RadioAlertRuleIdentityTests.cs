using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// تعديلٌ على معرّفٍ لا صفَّ له كان إنشاءً مقنَّعاً: نقطةُ HTTP أعادت 200 و«حُدّثت القاعدة»
/// ورقماً جديداً لم يطلبْهُ أحد، ف شاشةٌ تعدّلُ قاعدةً حُذفت من جلسةٍ قديمةٍ تخلقُ قاعدةً
/// حيّةً تقرعُ جرسَها على الشبكةِ كلها. هذه الإثباتاتُ تُثبِتُ الرفضَ في القاعدةِ لا في
/// نصٍّ مقروءٍ، وتُثبِتُ أنَّ المسارَ السليمَ — التعديلُ على معرّفٍ موجودٍ — لم يمسّهُ الإصلاح.
/// </summary>
public sealed class RadioAlertRuleIdentityTests
{
    private static RadioAlertService Alert(AppDbContext ctx) =>
        new(ctx, NullLogger<RadioAlertService>.Instance);

    private static RadioAlertRuleInput Input(string name, string metric = "signal", string op = "<",
        double threshold = -60, int samples = 2) => new()
    {
        Name = name,
        Metric = metric,
        Operator = op,
        Threshold = threshold,
        ConsecutiveSamples = samples,
        Severity = "warning",
        Enabled = true,
    };

    /// <summary>
    /// الفرعُ الذي كان يُنشئ: لا صفَّ بالمعرّفِ المرسَلِ، فالاستثناءُ «غيرُ موجود» قبلَ
    /// أيِّ كتابةٍ — وخطُّ القاعدةِ يبقى بعدَ المحاولةِ الفاشلةِ كما كان.
    /// </summary>
    [MySqlFact]
    public async Task AbsentId_IsRefusedAsMissing_AndLeavesTheTableUntouched()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);

        var created = await svc.SaveRuleAsync(null, Input("قاعدةُ الدورةِ الحيّة"), CancellationToken.None);
        var before = await ctx.RadioAlertRules.CountAsync();

        var absent = created.Id + 900000;
        var failure = await Assert.ThrowsAsync<RadioAlertService.RadioAlertRuleMissingException>(
            () => svc.SaveRuleAsync(absent, Input("قاعدةٌ لن تُكتب"), CancellationToken.None));

        OrdinalText.Has(absent.ToString(), failure.Message, "الرفضُ يسمّي المعرّفَ الغائبَ لا يكتفي بنفيٍ عام");
        Assert.Equal(before, await ctx.RadioAlertRules.CountAsync());
        Assert.False(await ctx.RadioAlertRules.AnyAsync(r => r.Id == absent));

        // التعديلُ الصحيحُ بعدَ المحاولةِ الفاشلةِ لا يزالُ يعملُ: الرفضُ لم يُفسدِ المتتبِّعَ.
        var live = await svc.SaveRuleAsync(created.Id, Input("قاعدةُ الدورةِ الحيّة", threshold: -70),
            CancellationToken.None);
        Assert.Equal(created.Id, live.Id);
        Assert.Equal(-70, live.Threshold);
    }

    /// <summary>
    /// الترتيبُ مهمٌّ: اسمٌ يتضاربُ مع قاعدةٍ أخرى على معرّفٍ غائبٍ كانُ يقولُ «اسمٌ موجود»
    /// فيُضلّلُ المشغّلَ إلى شاشةٍ أخرى، والحالةُ الحقيقيّةُ أنَّ تعديلَهُ لا محلَّ له.
    /// </summary>
    [MySqlFact]
    public async Task AbsentIdWithClashingName_ReportsMissingNotClash()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);

        var first = await svc.SaveRuleAsync(null, Input("اسمٌ محجوز"), CancellationToken.None);
        await Assert.ThrowsAsync<RadioAlertService.RadioAlertRuleMissingException>(
            () => svc.SaveRuleAsync(first.Id + 777000, Input("اسمٌ محجوز"), CancellationToken.None));

        // الاسمُ المكرارُ على معرّفٍ حيٍّ يبقى رفضَ تضاربٍ لا وجودٍ: الحارسانِ لا يلغيانِ بعضهما.
        var second = await svc.SaveRuleAsync(null, Input("قاعدةٌ ثانية"), CancellationToken.None);
        var clash = await Assert.ThrowsAsync<ArgumentException>(
            () => svc.SaveRuleAsync(second.Id, Input("اسمٌ محجوز"), CancellationToken.None));
        OrdinalText.Has("بهذا الاسمِ", clash.Message, "التضاربُ مسمّىً كما كان");
    }

    /// <summary>
    /// سباقُ الحذفِ والتعديلِ هو الحالةُ الواقعيّةُ التي أمنتها الشاشةُ القديمة: القاعدةُ
    /// كانت موجودةً حينَ فتحَها الموظفُ وزالتْ قبلَ أن يضغطَ حفظ. بعدَ الحذفِ يُرفضُ التعديلُ،
    /// ولا يبعثُ الحفظُ قاعدةً حذفَها زميلُه.
    /// </summary>
    [MySqlFact]
    public async Task UpdateAfterADelete_IsMissingNotResurrection()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);

        var rule = await svc.SaveRuleAsync(null, Input("قاعدةٌ ستُحذف"), CancellationToken.None);
        Assert.True(await svc.DeleteRuleAsync(rule.Id, 1, CancellationToken.None));

        await Assert.ThrowsAsync<RadioAlertService.RadioAlertRuleMissingException>(
            () => svc.SaveRuleAsync(rule.Id, Input("قاعدةٌ ستُحذف"), CancellationToken.None));
        Assert.False(await ctx.RadioAlertRules.AnyAsync(r => r.Id == rule.Id));
    }

    /// <summary>
    /// الإنشاءُ بلا معرّفٍ لا يزالُ إنشاءً: الإصلاحُ لا يجوزُ أن يحوّلَ POST إلى 404.
    /// </summary>
    [MySqlFact]
    public async Task CreateWithoutId_StillInsertsAndReturnsItsOwnRow()
    {
        await using var db = await RadioTestDb.CreateAsync();
        using var ctx = db.CreateContext();
        var svc = Alert(ctx);

        var rule = await svc.SaveRuleAsync(null, Input("قاعدةٌ مولودة"), CancellationToken.None);
        Assert.True(rule.Id > 0);
        Assert.Equal("قاعدةٌ مولودة", rule.Name);
        Assert.Single(await ctx.RadioAlertRules.Where(r => r.Id == rule.Id).ToListAsync());
    }

    /// <summary>
    /// ترجمةُ النقطةِ الرفضَ إلى 404: تُقرَأُ الشيفرةُ لأنَّ اختبارَ الأنبوبِ الكاملِ
    /// يحتاجُ خادماً، وهذا العقدُ نصّيٌّ ثابتٌ — ومقدّمُ الاستثناءِ الخاصِّ يسبقُ العامَّ
    /// وإلا ابتلعَهُ BadRequest وعادَ المشغّلُ بصفرٍ من المعلومات.
    /// </summary>
    [Fact]
    public void UpdateEndpoint_MapsTheMissingVerdictToNotFound()
    {
        var source = System.IO.File.ReadAllText(
            System.IO.Path.Combine(RepositoryRoot(), "Controllers", "RadiosController.cs"));
        var start = source.IndexOf("[HttpPut(\"alert-rules/{id:int}\")]", StringComparison.Ordinal);
        Assert.True(start > 0, "نقطةُ تعديلِ قاعدةِ التنبيهِ لم تُوجدْ كما يتوقعُ هذا العقد");
        var body = source[start..(source.IndexOf("[HttpDelete", start, StringComparison.Ordinal))];

        Assert.True(body.IndexOf("RadioAlertRuleMissingException", StringComparison.Ordinal) >= 0,
            "الفرعُ الخاصُّ بالغيابِ مفقودٌ من نقطةِ التعديلِ");
        Assert.True(body.IndexOf("catch (RadioAlertService.RadioAlertRuleMissingException", StringComparison.Ordinal) <
                    body.IndexOf("catch (Exception", StringComparison.Ordinal),
            "الاستثناءُ العامُّ يسبقُ خاصَّه في نقطةِ التعديلِ، فتسقطُ 404 في 400");
        OrdinalText.Has("NotFound(", body, "ترجمةُ الغيابِ إلى حالةٍ صحيحة");
    }

    private static string RepositoryRoot()
    {
        var directory = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Program.cs not found");
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL alert-rule tests.";
        }
    }
}
