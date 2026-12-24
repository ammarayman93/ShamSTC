using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// تصديرُ المشتركةينَ كما يقعُ فعلاً: استحقاقٌ من الفواتيرِ، ورصيدٌ من آخرِ استيرادٍ،
/// وسرعةٌ من الباقةِ، وسطرٌ لا كلمةَ فيه. القراءةُ تمرُّ عبرَ سياقٍ حقيقيٍّ لأنَّ العطلَ
/// الذي لا تراهُ اختباراتُ الوحداتِ هو إسقاطُ الاستعلامِ على العميلِ بدلَ القاعدةِ:
/// يسقطُ الطلبُ كلُّهُ على شاشةِ الموظّفِ لا في خليّةٍ واحدة.
///
/// وما يُثبَتُ بالملفِ بعدَ القاعدةِ أثمنُ ممّا يُثبَتُ بالكيانِ: الصفوفُ الصادِرةُ تعودُ
/// إلى محلّلِ الاستيرادِ بلا عيبِ صيغةٍ واحد، فالحلقةُ مغلقةٌ بالفعلِ لا بالنيّة.
/// </summary>
public class SubscriberImportExportDbTests
{
    private const string BatchName = "exportsrc";

    [MySqlFact]
    public async Task Export_ReadsMoneyAndSpeedThroughTheDatabase_AndCarriesNoSecrets()
    {
        await using var plate = await ExportPlate.CreateAsync();
        await using var context = plate.CreateContext();
        var seed = await plate.SeedAsync(context);

        var rows = await plate.CreateImport(context).ExportRowsAsync(null, null);

        // العميلُ المدموجُ لا يصدرُ: لهُ نسخةٌ حيّةٌ واحدةٌ، والتصديرُ دفعةُ إعادةِ استيراد.
        Assert.Equal(2, rows.Count);
        var live = rows.Single(r => r.Username == seed.Live.Username);
        var stopped = rows.Single(r => r.Username == seed.Stopped.Username);

        Assert.Equal(seed.Live.Id.ToString(CultureInfo.InvariantCulture), live.PortalId);
        Assert.Equal("عمار", live.Name);
        Assert.Equal("0944000001", live.Phone);
        Assert.Equal("منزلي", live.Category);
        // السرعةُ من الباقةِ الحيّةِ لا من سرعةٍ مجانيةٍ ولا من نصِّ الموظّف.
        Assert.Equal("8M/8M", live.Rate);
        Assert.Equal("SYP", live.Currency);
        Assert.Equal("panel-export", live.MatchMethod);
        // لا بروفايلَ للمشترِكِ في اللوحةِ: العمودُ يخرجُ فارغاً، فملؤُهُ من اسمِ الباقةِ
        // (تسميةٌ محاسبيةٌ فيها فراغٌ) أو من «RadiusUsers.Profile» (لا يقرؤهُ أحدٌ) ادعاءٌ.
        Assert.True(string.IsNullOrEmpty(live.Profile));
        Assert.True(string.IsNullOrEmpty(stopped.Profile));
        Assert.Equal(2, live.SourceRow);
        Assert.Equal(3, stopped.SourceRow);

        // الحالةُ العربيةُ في القاعدةِ تخرجُ بالحالةِ المعتمدةِ عندَ المستوردِ، والمعجمُ واحد.
        Assert.Equal("Active", live.Status);
        Assert.True(live.SourceActive);
        Assert.True(live.AccessAllowed);
        Assert.False(live.SourceExpired);

        Assert.Equal("Suspended", stopped.Status);
        Assert.True(stopped.SourceStopped);
        Assert.False(stopped.SourceActive);
        Assert.False(stopped.AccessAllowed);

        // الاستحقاقُ مجموعُ الفواتيرِ غيرِ المسدّدةِ لا كلِّها: تعريفُ تقريرِ الأبراجِ نفسِه.
        Assert.Equal(150.50m, live.DueAmount);
        // الرصيدُ من آخرِ استيرادٍ لهذا العميلِ لا من أولِهِ.
        Assert.Equal(250.75m, live.Balance);
        // لا اشتراكَ ولا فاتورةَ ولا استيرادَ: أصفارٌ حقيقيةٌ لا قيمٌ تُختلَع.
        Assert.Equal(0m, stopped.Balance);
        Assert.Equal(0m, stopped.DueAmount);
        Assert.Null(stopped.ExpireDate);
        Assert.Null(stopped.ArchivedAt);

        // اللوحةُ تخزُنُ bcrypt: عمودُ كلمةِ المرورِ موجودٌ وفارغٌ دائماً، فلا الهاشُ
        // يخرجُ ولا يُظَنُّ أنّهُ السرُّ القابلُ للاستعمال.
        Assert.All(rows, r => Assert.Equal("", r.Password));
        var bytes = SubscriberImportTabularWriter.Csv(rows);
        var csv = Encoding.UTF8.GetString(bytes);
        var grid = LedgerImportParser.SplitDelimited(csv.TrimStart('\ufeff'), out _);
        var passwordColumn = Array.IndexOf(SubscriberImportTabularWriter.Headers, "password");

        Assert.True(passwordColumn >= 0);
        Assert.Equal("password", grid[0][passwordColumn]);
        Assert.All(grid.Skip(1), cells => Assert.Equal("", cells[passwordColumn]));
        Assert.DoesNotContain("$2", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(seed.Live.Password, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(seed.Stopped.Password, csv, StringComparison.Ordinal);

        // رحلةٌ كاملة: ما صدرَ اليومَ يدخلُ غداً بلا عيبِ صيغةٍ واحد.
        var back = SubscriberImportTabularParser.Parse("export.csv", bytes);
        Assert.Equal(rows.Count, back.RowCount);
        Assert.Empty(back.FormatErrors);
        Assert.Equal(rows.Select(r => r.PortalId), back.Clients.Select(r => r.PortalId));
        Assert.Equal(rows.Select(r => r.Status), back.Clients.Select(r => r.Status));
        Assert.Equal(rows.Select(r => r.DueAmount), back.Clients.Select(r => r.DueAmount));
        Assert.Equal(rows.Select(r => r.Balance), back.Clients.Select(r => r.Balance));
    }

    [MySqlFact]
    public async Task Export_FiltersByStatusAndByBatch_AndRefusesAnEmptyFile()
    {
        await using var plate = await ExportPlate.CreateAsync();
        await using var context = plate.CreateContext();
        var seed = await plate.SeedAsync(context);
        var importer = plate.CreateImport(context);

        var suspended = await importer.ExportRowsAsync(null, "Suspended");
        Assert.Single(suspended);
        Assert.Equal(seed.Stopped.Username, suspended[0].Username);

        // «all» تصريحٌ بالكلِّ لا بحثٌ عن حالةٍ اسمُها all.
        Assert.Equal(2, (await importer.ExportRowsAsync(null, "all")).Count);

        // الدفعةُ تُصدّرُ من استوردَهُ لا من شبّه: الصفُّ الحيُّ غيرُ المستورَدِ لا يدخل.
        var batched = await importer.ExportRowsAsync(BatchName, null);
        Assert.Single(batched);
        Assert.Equal(seed.Live.Username, batched[0].Username);

        // ملفٌّ فارغٌ يُنسَخُ إلى القرصِ ويُظَنُّ نجاحاً، فهو رفضٌ لا صفرُ صفوف.
        var empty = await Assert.ThrowsAsync<SubscriberImportException>(
            () => importer.ExportRowsAsync("no-such-batch", null));
        Assert.Contains("لا عملاء مطابقون", empty.Message, StringComparison.Ordinal);

        var read = SubscriberImportTabularParser.Parse("export.xlsx",
            SubscriberImportTabularWriter.Xlsx(batched));
        Assert.Single(read.Clients);
        Assert.Empty(read.FormatErrors);
        Assert.Equal("Active", read.Clients[0].Status);
        Assert.Equal(250.75m, read.Clients[0].Balance);
    }

    // ============================ اللوحة ============================

    private sealed record SeedResult(Client Live, Client Stopped);

    private sealed class ExportPlate : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private ExportPlate(string admin, string database, DbContextOptions<AppDbContext> options)
        {
            _adminConnectionString = admin;
            _databaseName = database;
            Options = options;
        }

        public DbContextOptions<AppDbContext> Options { get; }

        public static async Task<ExportPlate> CreateAsync()
        {
            var server = IsolatedMySqlGuard.RequireServer();
            var admin = new MySqlConnectionStringBuilder(server) { Database = "" }.ToString();
            var name = $"shamstc_subexport_test_{Guid.NewGuid():N}";
            IsolatedMySqlGuard.RequireDatabase(name);

            await using (var connection = new MySqlConnection(admin))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection,
                    $"CREATE DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
            }

            var connectionString = new MySqlConnectionStringBuilder(admin) { Database = name }.ToString();
            var plate = new ExportPlate(admin, name,
                new DbContextOptionsBuilder<AppDbContext>()
                    .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).Options);

            try
            {
                await using var context = plate.CreateContext();
                await context.Database.EnsureCreatedAsync();
                return plate;
            }
            catch
            {
                await plate.DisposeAsync();
                throw;
            }
        }

        public AppDbContext CreateContext() =>
            new(Options, new SecretProtector(new EphemeralDataProtectionProvider(),
                NullLogger<SecretProtector>.Instance));

        /// <summary>مسارُ القراءةِ لا يلمسُ الراديوَّ ولا كلماتِ المرورِ، فيُبنى دُونَهما.</summary>
        public SubscriberImportService CreateImport(AppDbContext context) => new(context,
            radius: null!, new PasswordService(),
            new AuditService(context, new HttpContextAccessor(), NullLogger<AuditService>.Instance),
            NullLogger<SubscriberImportService>.Instance);

        public async Task<SeedResult> SeedAsync(AppDbContext context)
        {
            var plan = new Plan
            {
                Name = "8M شهري",
                Speed = "8M/8M",
                Price = 100m,
                DurationDays = 30,
                IsActive = true,
                Description = "باقةُ التصدير"
            };
            context.Plans.Add(plan);

            var live = new Client
            {
                Username = "live.export",
                FullName = "عمار",
                Phone = "0944000001",
                Address = "عربين — شارع البريد",
                NationalId = "0000000000001",
                Status = "نشط",
                ClientType = "منزلي",
                FreeSpeed = "2M/2M",
                Password = "$2a$11$abcdefghijklmnopqrstuv",
                CreatedAt = DateTime.Now
            };
            var stopped = new Client
            {
                Username = "stopped.export",
                FullName = "سارة",
                Phone = "0944000002",
                Status = "Suspended",
                ClientType = "منزلي",
                Password = "$2a$11$zyxwvutsrqponmlkjihu",
                CreatedAt = DateTime.Now
            };
            var merged = new Client
            {
                Username = "merged.export",
                FullName = "مدموج",
                Status = "Archived",
                ClientType = "منزلي",
                CreatedAt = DateTime.Now
            };
            context.Clients.AddRange(live, stopped, merged);
            await context.SaveChangesAsync();

            merged.MergedIntoId = live.Id;
            context.Subscriptions.Add(new Subscription
            {
                ClientId = live.Id,
                PlanId = plan.Id,
                StartDate = DateTime.Now.AddDays(-10),
                EndDate = DateTime.Now.AddDays(20),
                IsActive = true,
                Status = "Active",
                PaidAmount = 100m
            });
            context.Invoices.AddRange(
                new Invoice
                {
                    InvoiceNumber = "EXP-1", ClientId = live.Id, SubTotal = 100m, Tax = 0m,
                    Discount = 0m, Total = 100.50m, Date = DateTime.Now.AddDays(-9),
                    DueDate = DateTime.Now, IsPaid = false, Status = "Pending"
                },
                new Invoice
                {
                    InvoiceNumber = "EXP-2", ClientId = live.Id, SubTotal = 50m, Tax = 0m,
                    Discount = 0m, Total = 50m, Date = DateTime.Now.AddDays(-8),
                    DueDate = DateTime.Now, IsPaid = true, PaidAt = DateTime.Now, Status = "Paid"
                },
                new Invoice
                {
                    InvoiceNumber = "EXP-3", ClientId = live.Id, SubTotal = 50m, Tax = 0m,
                    Discount = 0m, Total = 50m, Date = DateTime.Now.AddDays(-7),
                    DueDate = DateTime.Now, IsPaid = false, Status = "Pending"
                });
            context.SubscriberImportBatches.Add(new SubscriberImportBatch
            {
                Batch = BatchName,
                Status = "Applied",
                SourceSystem = "unit-export",
                SourceHash = new string('a', 64),
                RecordCount = 2,
                CreatedAt = DateTime.Now,
                AppliedAt = DateTime.Now
            });
            await context.SaveChangesAsync();
            var batchId = (await context.SubscriberImportBatches.SingleAsync()).Id;

            // صفَّانِ للعميلِ نفسِه في الدفعةِ نفسِها: الأحدثُ (المُعرّفُ الأكبرُ) هو المرجع.
            context.SubscriberImportRecords.Add(Record(batchId, live.Id, plan.Id, 10m, "src-old"));
            await context.SaveChangesAsync();
            context.SubscriberImportRecords.Add(Record(batchId, live.Id, plan.Id, 250.75m, "src-new"));
            await context.SaveChangesAsync();

            return new SeedResult(live, stopped);
        }

        private static SubscriberImportRecord Record(int batchId, int clientId, int planId,
            decimal balance, string sourceId) => new()
        {
            BatchId = batchId,
            SourceId = sourceId,
            SourceUsername = "live.export",
            AppliedUsername = "live.export",
            ClientId = clientId,
            PlanId = planId,
            Status = "Active",
            SourceActive = true,
            NormalizedSpeed = "8M/8M",
            LegacyBalance = balance,
            Currency = "SYP",
            SourceFingerprint = new string(sourceId == "src-old" ? 'b' : 'c', 64),
            CreatedAt = DateTime.Now
        };

        private static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            // القاعدةُ رميةٌ باسمٍ رميٍّ: لا بياناتِ فيها غيرَ ما زُرِعَ في هذا الاختبار.
            try
            {
                await using var connection = new MySqlConnection(_adminConnectionString);
                await connection.OpenAsync();
                await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS `{_databaseName}`");
            }
            catch
            {
                // لا تُفشَلُ بوابةٌ لأنَّ التنظيفَ تعثّر.
            }
        }
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IsolatedMySqlGuard.EnvVar)))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL subscriber-export tests.";
        }
    }
}
