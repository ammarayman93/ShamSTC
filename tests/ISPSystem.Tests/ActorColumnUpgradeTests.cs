using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// المرحلةُ الأولى من #15: يدُ الموظّفِ على الاشتراكِ والدفعةِ. الفواتيرُ تحملُ
/// `CreatedByUserId` منذُ فصلِ العملتينِ، أمّا الدفعاتُ والاشتراكاتُ فدفترُ المركزِ
/// كلِّهِ: «مَن فعَّلَ؟» لا جوابَ لهُ، وموظفٌ بلا صلاحيةِ «الكلِّ» يرى مالَ زميلِهِ
/// ولا يميّزُ يدَهُ. الترقيةُ تضيفُ عمودينِ `nullable` بلا مفتاحٍ أجنبيٍّ — البرهانُ
/// على نسخةٍ رَميَّةٍ: العمودانِ يسقطانِ ثمَّ يعودانِ، والصفُّ القديمُ يبقى رقمُهُ
/// حرفاً بحرفٍ ولا يُنسَبُ لصاحبٍ بالتخمينِ، والترقيةُ الثانيةُ لا تُغيّرُ بنيةً ولا
/// بياناتٍ. وحاجزٌ يضمنُ أنَّ النموذجَ والمرقّعَ لا ينفصلانِ: قاعدةٌ تبنيها EF يجبُ أن
/// تُطابقَ قاعدةً رقّعَها المرقّعُ عموداً عموداً، لأنَّ الحصرَ يُقرأُ من واحدةٍ منهما.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class ActorColumnUpgradeTests
{
    private static readonly (string Table, string Column, string Index)[] ActorColumns =
    {
        ("Subscriptions", "ActivatedByUserId", "IX_Subscriptions_ActivatedByUserId"),
        ("Payments", "CreatedByUserId", "IX_Payments_CreatedByUserId"),
    };

    /// <summary>
    /// العمودُ يعودُ فارغاً لا مملوّاً: الترقيةُ لا تخترعُ يدٍ لم تسألْها صفحةٌ، لأنَّ
    /// «لا صاحبَ لهُ» تُعرَضُ للموظفِ أمّا نسبةُ سطرٍ قديمٍ إلى زميلٍ فكَذبٌ على الدفترِ.
    /// </summary>
    [MySqlFact]
    public async Task ActorColumnsArriveNullableAndHistoryKeepsItsNumbers()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await SeedHistoryAsync(db);

        var before = await HistoryProjectionAsync(db);
        // القياسُ على الفراغِ قياسٌ على لا شيء: سطرانِ من كلِّ قسمٍ (اشتراكانِ
        // ودفعتانِ) مطلوبانِ قبلَ أيِّ مقارنةٍ، وإلا مرَّ «لم يتغيّرْ شيءٌ» لأنَّ
        // شيئاً لم يُسألْ عنهُ. العددُ مقيسٌ لا متوقَّعٌ: صفرٌ يمرُّ على حدٍّ أدنى غامضٍ.
        Assert.Equal(4, before.Count);

        await DropActorColumnsAsync(db);
        foreach (var (table, column, _) in ActorColumns)
            Assert.True(string.IsNullOrEmpty(await ColumnTypeAsync(db, table, column)),
                $"{table}.{column} كانَ موجوداً قبلَ الإسقاطِ — السؤالُ لا يسألُ ترقيةً.");

        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        foreach (var (table, column, _) in ActorColumns)
            Assert.Equal("int|YES", await ColumnTypeAsync(db, table, column));

        // القديمُ لا يُمَسُّ: لا رقمٌ يتغيّرُ ولا يدٌ تُنسَبُ لسطرٍ لم يسألْ عنهُ أحدٌ.
        Assert.Equal(before, await HistoryProjectionAsync(db));
        Assert.Equal("0", await db.ScalarAsync(
            "SELECT COUNT(*) FROM Subscriptions WHERE ActivatedByUserId IS NOT NULL"));
        Assert.Equal("0", await db.ScalarAsync(
            "SELECT COUNT(*) FROM Payments WHERE CreatedByUserId IS NOT NULL"));

        // الفهرسُ جزءٌ من العقدِ لا زينةٌ: السؤالُ عن «يدُ هذهِ البطاقةِ» يُجمَعُ بالفاعلِ
        // على دفترٍ كاملٍ، وبلاهِ يدفعُ القارئُ مسحاً كاملاً في أولِ صباحٍ بعدَ النشرِ.
        foreach (var (table, _, index) in ActorColumns)
            Assert.Equal("1", await db.ScalarAsync(
                $"SELECT COUNT(*) FROM information_schema.statistics WHERE TABLE_SCHEMA = DATABASE()" +
                $" AND TABLE_NAME = '{table}' AND INDEX_NAME = '{index}'"));

        // إعادةُ الترقيةِ: لا عبارةُ إخفاقٍ، ولا بنيةٌ تتحرّكُ، ولا صفٌّ يُنسَبُ بالعادةِ.
        var schema = await SchemaFingerprintAsync(db);
        using (var context = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }
        Assert.True(schema == await SchemaFingerprintAsync(db),
            "إعادةُ الترقيةِ غيّرت بنيةَ الأعمدةِ الفاعلةِ");
        Assert.Equal(before, await HistoryProjectionAsync(db));
    }

    /// <summary>
    /// EF يبني العمودَ من الخاصيةِ، والمرقّعُ يكتبُ INT NULL نصّاً على قاعدةٍ قائمةٍ.
    /// انفصالُهما يعني أنَّ قاعدةً جديدةً تُقرأُ غيرَ القديمةِ — والحصرُ بالفاعلِ سؤالٌ
    /// واحدٌ على القاعدتينِ، فالتواني عن التطابقِ يكسرُ الشاشةَ عندَ أولِ استعادةٍ.
    /// </summary>
    [MySqlFact]
    public async Task TheModelAndThePatcherAgreeOnEveryActorColumnType()
    {
        await using var upgraded = await RadioTestDb.CreateAsync();
        await DropActorColumnsAsync(upgraded);
        using (var context = upgraded.CreateContext())
        {
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        await using var modeled = await RadioTestDb.CreateAsync();
        foreach (var (table, column, _) in ActorColumns)
        {
            var patched = await ColumnTypeAsync(upgraded, table, column);
            var built = await ColumnTypeAsync(modeled, table, column);
            Assert.False(string.IsNullOrEmpty(built),
                $"{table}.{column} ليس في مخططِ النموذجِ — الخاصيةُ غائبةٌ.");
            Assert.Equal(patched, built);
        }

        // العمودُ والقيودُ عقدٌ واحدٌ: خاصيةٌ بلا ملاحَظةٍ قد يقرّرُ EF وحدَهُ أن يجعلَها
        // مفتاحاً أجنبيّاً، فتُبنى قاعدةٌ جديدةٌ بممنوعِ حذفٍ لا تعرفُهُ قاعدةٌ رقّعَها
        // المرقّعُ — والحصرُ بالفاعلِ سؤالٌ واحدٌ على القاعدتينِ.
        Assert.Equal(await ForeignKeyFingerprintAsync(upgraded),
            await ForeignKeyFingerprintAsync(modeled));
    }

    /// <summary>
    /// «الموظفُ قد يُحذفُ والسجلُّ الماليُّ يبقى» قولٌ في التعليقِ حتى يقيسَهُ أحدٌ:
    /// لو كانَ العمودُ مفتاحاً أجنبيّاً لارتفعَ خطأُ حذفٍ أو مَلَغتِ القاعدةُ اليدَ
    /// بصمتٍ — والثانيُ أخطرُ لأنَّ الدفترَ يفقدُ شاهدَهُ ولا يسألُ أحداً.
    /// </summary>
    [MySqlFact]
    public async Task DeletingTheEmployeeLeavesTheFinancialRecordAndItsHand()
    {
        await using var db = await RadioTestDb.CreateAsync();
        foreach (var (table, column, _) in ActorColumns)
            Assert.Equal("", await ForeignKeyOfAsync(db, table, column));

        int subscriptionId, paymentId;
        await using (var context = db.CreateContext())
        {
            var plan = new Plan { Name = "باقةُ الحذفِ", Speed = "4M", Price = 25_000m, DurationDays = 30 };
            context.Plans.Add(plan);
            var client = new Client
            {
                Username = "gone-hand", FullName = "عميلُ يدٍ زائلةٍ", Phone = "096600001",
                Status = "Active", CreatedAt = new DateTime(2026, 3, 1, 9, 0, 0)
            };
            context.Clients.Add(client);
            var temp = new User
            {
                Username = "temp-actor", FullName = "موظفٌ يُحذفُ", Role = "Employee",
                Status = "Active", CreatedAt = new DateTime(2026, 3, 1, 9, 0, 0)
            };
            context.Users.Add(temp);
            await context.SaveChangesAsync();

            var sub = new Subscription
            {
                ClientId = client.Id, PlanId = plan.Id, PaidAmount = 25_000m, IsActive = true,
                Status = "Active", StartDate = new DateTime(2026, 3, 1, 10, 0, 0),
                EndDate = new DateTime(2026, 4, 1, 10, 0, 0), ActivatedByUserId = temp.Id
            };
            context.Subscriptions.Add(sub);
            var pay = new Payment
            {
                ClientId = client.Id, Amount = 25_000m, Status = "Completed",
                PaymentMethod = "Cash", Date = new DateTime(2026, 3, 1, 10, 30, 0),
                CreatedByUserId = temp.Id
            };
            context.Payments.Add(pay);
            await context.SaveChangesAsync();
            subscriptionId = sub.Id;
            paymentId = pay.Id;
            context.Users.Remove(temp);
            await context.SaveChangesAsync();
        }

        // السطرُ باقٍ ويدُهُ باقيةٌ بعدَ ذهابِ صاحبِها: الدفترُ لا يُعادُ كتابتُهُ بموتِ
        // كاتبِهِ، و«كانَ هذا الموظفُ» سؤالٌ عن تاريخٍ لا عن سجلٍّ حيٍّ.
        Assert.Equal("1", await db.ScalarAsync(
            $"SELECT COUNT(*) FROM Subscriptions WHERE Id = {subscriptionId} AND ActivatedByUserId IS NOT NULL"));
        Assert.Equal("1", await db.ScalarAsync(
            $"SELECT COUNT(*) FROM Payments WHERE Id = {paymentId} AND CreatedByUserId IS NOT NULL"));
    }

    /// <summary>اشتراكٌ منتهٍ واشتراكٌ حيٌّ لعميلينِ، ودفعتانِ إحداهما معتمدةٌ والأخرى
    /// فاشلةٌ — التاريخُ الذي لا يملكُ أحداً اليومَ، وهوَ ما يجبُ أن يبقى كما هو بعدَ العمودِ.</summary>
    private static async Task SeedHistoryAsync(RadioTestDb db)
    {
        await using var context = db.CreateContext();
        var plan = new Plan
        {
            Name = "باقةُ القياسِ", Speed = "8M", Price = 50_000m, DurationDays = 30
        };
        context.Plans.Add(plan);
        await context.SaveChangesAsync();

        var clients = new List<Client>();
        for (var i = 0; i < 2; i++)
        {
            clients.Add(new Client
            {
                Username = $"actor{i}", FullName = $"عميلُ الفاعلِ {i}",
                Phone = $"0965{i:D5}", Status = "Active",
                CreatedAt = new DateTime(2026, 2, 3, 9, 0, 0)
            });
        }
        context.Clients.AddRange(clients);
        await context.SaveChangesAsync();

        context.Subscriptions.AddRange(
            new Subscription
            {
                ClientId = clients[0].Id, PlanId = plan.Id, PaidAmount = 50_000m,
                IsActive = false, Status = "Expired",
                StartDate = new DateTime(2026, 1, 5, 10, 0, 0),
                EndDate = new DateTime(2026, 2, 4, 10, 0, 0)
            },
            new Subscription
            {
                ClientId = clients[1].Id, PlanId = plan.Id, PaidAmount = 50_000m,
                IsActive = true, Status = "Active",
                StartDate = new DateTime(2026, 2, 20, 10, 0, 0),
                EndDate = new DateTime(2026, 3, 22, 10, 0, 0)
            });

        context.Payments.AddRange(
            new Payment
            {
                ClientId = clients[0].Id, Amount = 50_000m, Status = "Completed",
                PaymentMethod = "Cash", Date = new DateTime(2026, 1, 5, 11, 0, 0)
            },
            new Payment
            {
                ClientId = clients[1].Id, Amount = 25_000m, Status = "Failed",
                PaymentMethod = "Cash", Date = new DateTime(2026, 2, 20, 11, 30, 0)
            });

        await context.SaveChangesAsync();
    }

    private static async Task DropActorColumnsAsync(RadioTestDb db)
    {
        await db.ExecuteAsync("ALTER TABLE Subscriptions DROP COLUMN ActivatedByUserId");
        await db.ExecuteAsync("ALTER TABLE Payments DROP COLUMN CreatedByUserId");
    }

    /// <summary>قراءُ التاريخِ كلَّهُ لا العمودُ الجديدُ وحدَهُ: «القديمُ لا يُمَسُّ» نفيٌ
    /// لكلِّ بابِ تقييمٍ لا لمشهدٍ واحدٍ، فالبلاغُ والأرقامُ والمدى تُقرأُ معاً.</summary>
    private static async Task<List<string>> HistoryProjectionAsync(RadioTestDb db)
    {
        var rows = new List<string>();
        rows.AddRange(await db.QueryStringsAsync(
            @"SELECT CONCAT_WS('|', ClientId, PlanId, CAST(PaidAmount AS CHAR), IsActive, Status,
                CAST(StartDate AS CHAR), CAST(EndDate AS CHAR))
              FROM Subscriptions ORDER BY Id"));
        rows.AddRange(await db.QueryStringsAsync(
            @"SELECT CONCAT_WS('|', ClientId, CAST(Amount AS CHAR), Status, PaymentMethod,
                CAST(Date AS CHAR))
              FROM Payments ORDER BY Id"));
        return rows;
    }

    private static async Task<string> SchemaFingerprintAsync(RadioTestDb db)
        => string.Join(";", await db.QueryStringsAsync(
            @"SELECT CONCAT(TABLE_NAME, '.', COLUMN_NAME, '=', COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
              FROM information_schema.COLUMNS
              WHERE TABLE_SCHEMA = DATABASE()
                AND ((TABLE_NAME = 'Subscriptions' AND COLUMN_NAME = 'ActivatedByUserId')
                  OR (TABLE_NAME = 'Payments' AND COLUMN_NAME = 'CreatedByUserId'))
              ORDER BY TABLE_NAME, COLUMN_NAME"));

    private static async Task<string> ColumnTypeAsync(RadioTestDb db, string table, string column)
    {
        var rows = await db.QueryStringsAsync(
            $@"SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE) FROM information_schema.COLUMNS
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");
        return rows.Count == 0 ? "" : rows[0];
    }

    /// <summary>بصمةُ كلِّ مفتاحٍ أجنبيٍّ على الجدولينِ مع قاعدةِ حذفِهِ — لا عمودُ
    /// الفاعلِ وحدَهُ: علاقةٌ صامتةٌ إلى Users تُلغي موظفاً فيوقفُ حذفُهُ دفعةً قديمةً.</summary>
    private static async Task<string> ForeignKeyFingerprintAsync(RadioTestDb db)
        => string.Join(";", await db.QueryStringsAsync(
            @"SELECT CONCAT(ku.TABLE_NAME, '.', ku.COLUMN_NAME, '->', ku.REFERENCED_TABLE_NAME,
                '.', ku.REFERENCED_COLUMN_NAME, '|', rc.DELETE_RULE)
              FROM information_schema.KEY_COLUMN_USAGE ku
              JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
                ON rc.CONSTRAINT_SCHEMA = ku.TABLE_SCHEMA AND rc.CONSTRAINT_NAME = ku.CONSTRAINT_NAME
              WHERE ku.TABLE_SCHEMA = DATABASE() AND ku.TABLE_NAME IN ('Subscriptions','Payments')
              ORDER BY ku.TABLE_NAME, ku.COLUMN_NAME"));

    private static async Task<string> ForeignKeyOfAsync(RadioTestDb db, string table, string column)
    {
        var rows = await db.QueryStringsAsync(
            $@"SELECT CONSTRAINT_NAME FROM information_schema.KEY_COLUMN_USAGE
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'
                 AND REFERENCED_TABLE_NAME IS NOT NULL");
        return rows.Count == 0 ? "" : rows[0];
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "لم تُضبط SHAMSTC_TEST_MYSQL: ترقيةُ المخططِ قياسٌ على مخزنٍ حقيقيٍّ لا على ذاكرةٍ.";
        }
    }
}
