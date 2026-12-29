using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// ترقيةُ المرحلة الأولى على مخططٍ قديمٍ حقيقيٍّ لا على قاعدةٍ فارغة: الأعمدةُ الجديدةُ
/// تُضاف، والصفوفُ القديمةُ تبقى بقيمها وتستحقُّ Approved، والأسرارُ القديمةُ تُقرأ كما هي،
/// وإعادةُ الترقية لا تُكرّر شيئاً ولا تُفسد شيئاً. وفشلُ عبارةٍ واحدةٍ يُسجَّل ولا يوقف البقية.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class RadioUpgradeTests
{
    private static readonly string[] NewRadioColumns =
    {
        "ParentDeviceId", "Lifecycle", "DiscoverySource", "DiscoveredAt", "ApprovedAt",
        "ApprovedByUserId", "NoiseDbm", "SnrDb", "UptimeSeconds", "CpuLoadPercent",
        "MemoryUsedPercent", "TrafficInBytes", "TrafficOutBytes",
        // أربعةُ أجوبةٍ كانت تسقطُ مع كلِّ قراءة: تُضافُ بحارسٍ واحدٍ مع أخواتِها، فلا
        // تُطلَبُ من نسخةٍ لم تعرفْها إلا لتُبنى، ولا يُعادُ بناؤها فتسقطَ إجاباتٌ محفوظة.
        "Dialect", "ReportedCountry", "ReportedBand", "RadioRunning"
    };

    private static readonly (string Table, string Index)[] NewIndexes =
    {
        ("RadioDevices", "IX_RadioDevices_ParentDeviceId"),
        ("RadioDevices", "IX_RadioDevices_Lifecycle_Role"),
        ("PtpLinks", "IX_PtpLinks_FromDeviceId"),
        ("PtpLinks", "IX_PtpLinks_ToDeviceId")
    };

    private static readonly (string Table, string Column, string RefTable)[] NewForeignKeys =
    {
        ("RadioDevices", "ParentDeviceId", "RadioDevices"),
        ("PtpLinks", "FromDeviceId", "RadioDevices"),
        ("PtpLinks", "ToDeviceId", "RadioDevices")
    };

    [MySqlFact]
    public async Task LegacySchemaUpgradeAddsPhaseOneWithoutTouchingOldDataAndIsIdempotent()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await MakeLegacySchemaAsync(db);
        await SeedLegacyRowsAsync(db);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        await AssertPhaseOneSchemaAsync(db);

        foreach (var column in NewRadioColumns)
            Assert.False(string.IsNullOrEmpty(await ColumnMetaAsync(db, "RadioDevices", column)),
                $"العمود {column} لم يُضف إلى RadioDevices");

        // نمطُ الحياة يرث Approved لكل صفٍّ قديم، والعلاقاتُ الجديدة تبقى فارغةً لا مخمَّنة.
        // وأعمدةُ الجوابِ ترثُ فراغاً: علبةٌ لم تُسألْ بالأمسِ لا تُصبحُ «api8» بقرارِ الترقية،
        // ولا «راقدةً» بقرارِهِ: الصفرُ هنا شهادةُ انقطاعٍ لم تُطرَقْ لها العلبةُ قطّ.
        var defaults = await db.QueryStringsAsync(@"SELECT CONCAT_WS('|',
            Lifecycle, IFNULL(ParentDeviceId, '<null>'), IFNULL(DiscoverySource, '<null>'),
            IFNULL(DiscoveredAt, '<null>'), IFNULL(ApprovedAt, '<null>'), IFNULL(ApprovedByUserId, '<null>'),
            IFNULL(NoiseDbm, '<null>'), IFNULL(TrafficInBytes, '<null>'),
            IFNULL(Dialect, '<null>'), IFNULL(ReportedCountry, '<null>'), IFNULL(ReportedBand, '<null>'),
            IFNULL(RadioRunning, '<null>'))
            FROM RadioDevices ORDER BY Id");
        Assert.Equal(new[]
        {
            "Approved|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>",
            "Approved|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>"
        }, defaults);

        var legacyRows = await db.QueryStringsAsync(@"SELECT CONCAT_WS('|',
            Id, Name, Vendor, Role, Kind, Model, SerialNumber, MacAddress, ManagementIp, Port, UseTls,
            Username, IFNULL(RadioName, '<null>'), Status, RadioEnabled, FrequencyMHz, ChannelWidthMHz,
            TxPowerDbm, Ssid, Mode, Firmware, SignalDbm, IFNULL(TxMbps, '<null>'), IFNULL(RxMbps, '<null>'),
            IFNULL(ConnectedClients, '<null>'), IFNULL(Notes, '<null>'))
            FROM RadioDevices ORDER BY Id");
        Assert.Equal(new[]
        {
            "1|مرسِل قديم|MikroTik|Transmitter|PtP|LHG 5|SN-001|AA:BB:CC:DD:EE:01|10.5.4.1|80|0|admin|wlan1|Online|1|5745|20|23|SSID-قديم|PtP|8.7.1|-60.5|100.25|90.5|0|ملاحظة قديمة",
            "2|مستقبِل قديم|Ubiquiti|Unknown|Unknown|PowerBeam|SN-002|AA:BB:CC:DD:EE:02|10.5.4.9|443|1|ubnt|<null>|Unreachable|0|5180|40|20|SSID-ثان|Station|8.7.2|-71.25|<null>|<null>|<null>|<null>"
        }, legacyRows);

        using (var ctx = db.CreateContext())
        {
            var devices = await ctx.RadioDevices.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            Assert.Equal(2, devices.Count);
            Assert.True(devices[0].Password == "legacy-plain-111", "سرُّ الراديو القديم لم يُقرأ كما هو");
            Assert.Equal("Approved", devices[0].Lifecycle);
            Assert.Null(devices[0].ParentDeviceId);
            Assert.Null(devices[0].DiscoverySource);
            Assert.Null(devices[1].Password);
            Assert.Equal("Unreachable", devices[1].Status);

            var link = await ctx.PtpLinks.AsNoTracking().SingleAsync();
            Assert.True(link.FromPassword == "link-plain-222", "سرُّ الطرف الأول القديم لم يُقرأ كما هو");
            Assert.True(link.ToPassword == "link-to-plain-444", "سرُّ الطرف الثاني القديم لم يُقرأ كما هو");
            Assert.True(link.FromUnlockKey == "key-plain-333", "مفتاح الطرف الأول القديم لم يُقرأ كما هو");
            Assert.Null(link.ToUnlockKey);
            Assert.Null(link.FromDeviceId);
            Assert.Null(link.ToDeviceId);
            Assert.Equal("موقع قديم أ", link.FromEndpoint);
            Assert.Equal("موقع قديم ب", link.ToEndpoint);
            Assert.Equal("Backbone", link.LinkRole);
            Assert.Equal(12.5, link.DistanceKm);
            Assert.Equal(200, link.CapacityMbps);
        }

        var snapshotAfterFirstRun = await ContentSnapshotAsync(db);
        var schemaAfterFirstRun = await SchemaSnapshotAsync(db);

        // إعادةُ الترقية: لا خطأ، ولا تغيّرٌ في البيانات ولا تكرارٌ في الأعمدة والفهارس والمفاتيح.
        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        Assert.True(schemaAfterFirstRun == await SchemaSnapshotAsync(db),
            "إعادةُ الترقية غيّرت بنية RadioDevices/PtpLinks");
        Assert.True(snapshotAfterFirstRun == await ContentSnapshotAsync(db),
            "إعادةُ الترقية غيّرت بيانات الصفوف القديمة");
        await AssertPhaseOneSchemaAsync(db);

        var counts = await db.QueryStringsAsync(@"SELECT CONCAT(
            (SELECT COUNT(*) FROM RadioDevices), '|',
            (SELECT COUNT(*) FROM PtpLinks))");
        Assert.Equal("2|1", Assert.Single(counts));
    }

    [MySqlFact]
    public async Task FailedStatementIsRecordedAndUpgradeContinuesWithDataUntouched()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await MakeLegacySchemaAsync(db);
        await SeedLegacyRowsAsync(db);

        // عمودٌ موجودٌ مسبقاً بنوعٍ لا يقبله المفتاح الأجنبي (BIGINT مقابل INT):
        // عبارةُ المفتاح وحدها تُرفض، وما بعدها يجب أن يُنفَّذ.
        await db.ExecuteAsync("ALTER TABLE RadioDevices ADD COLUMN ParentDeviceId BIGINT NULL");

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
        }

        var failures = DatabaseUpgrader.Failures;
        Assert.True(failures.Count == 1, $"المتوقع إخفاقُ عبارةٍ واحدةٍ فقط، وقع {failures.Count}");
        OrdinalText.Has("FK_RadioDevices_ParentDevice", failures[0]);

        // العبارات اللاحقة أكملت: أعمدةُ المرحلة وفهارسُها ومفتاحا PTP أُنشئت.
        Assert.Equal("varchar(16)|NO|Approved", await ColumnMetaAsync(db, "RadioDevices", "Lifecycle"));
        Assert.Null(await FkDeleteRuleAsync(db, "RadioDevices", "ParentDeviceId", "RadioDevices"));
        Assert.Equal("SET NULL", await FkDeleteRuleAsync(db, "PtpLinks", "FromDeviceId", "RadioDevices"));
        Assert.Equal("SET NULL", await FkDeleteRuleAsync(db, "PtpLinks", "ToDeviceId", "RadioDevices"));
        foreach (var (table, index) in NewIndexes)
            Assert.True(await IndexExistsAsync(db, table, index), $"الفهرس {index} غائب بعد إخفاقٍ في عبارةٍ أخرى");

        var radioRow = await db.QueryStringsAsync(@"SELECT CONCAT_WS('|',
            Name, Vendor, Role, Status, Lifecycle, IFNULL(ParentDeviceId, '<null>'))
            FROM RadioDevices WHERE Id = 1");
        Assert.Equal("مرسِل قديم|MikroTik|Transmitter|Online|Approved|<null>", Assert.Single(radioRow));
        var linkRow = await db.QueryStringsAsync(@"SELECT CONCAT_WS('|',
            Name, FromEndpoint, ToEndpoint, IFNULL(FromDeviceId, '<null>'), IFNULL(ToDeviceId, '<null>'))
            FROM PtpLinks WHERE Id = 1");
        Assert.Equal("وصلة قديمة|موقع قديم أ|موقع قديم ب|<null>|<null>", Assert.Single(linkRow));

        using (var ctx = db.CreateContext())
        {
            var dev = await ctx.RadioDevices.AsNoTracking().SingleAsync(d => d.Id == 1);
            Assert.True(dev.Password == "legacy-plain-111", "سرُّ الراديو القديم لم يُقرأ كما هو");
            var link = await ctx.PtpLinks.AsNoTracking().SingleAsync();
            Assert.True(link.FromPassword == "link-plain-222", "سرُّ الوصلة القديم لم يُقرأ كما هو");
        }

        // إعادةُ المحاولة تسجّل الإخفاق نفسه مرةً أخرى ولا تُضاعف بقية البناء.
        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
        }
        Assert.True(DatabaseUpgrader.Failures.Count == 1 && DatabaseUpgrader.Failures[0].Contains("FK_RadioDevices_ParentDevice"),
            "إعادةُ الترقية بعد إخفاقٍ جزئيٍّ لم تُسجّل الإخفاق نفسه مرةً واحدة");
        var fkCount = await db.QueryStringsAsync(@"SELECT CONCAT(COUNT(*), '|', COUNT(DISTINCT CONSTRAINT_NAME))
            FROM information_schema.KEY_COLUMN_USAGE
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'PtpLinks'
              AND REFERENCED_TABLE_NAME = 'RadioDevices'");
        Assert.Equal("2|2", Assert.Single(fkCount));
        var rowsAfterRetry = await db.QueryStringsAsync(@"SELECT CONCAT(
            (SELECT COUNT(*) FROM RadioDevices), '|', (SELECT COUNT(*) FROM PtpLinks))");
        Assert.Equal("2|1", Assert.Single(rowsAfterRetry));
    }

    /// <summary>
    /// النسخةُ الحقيقيةُ المستعادةُ من قاعدة المشروع: تقرأ الجداولَ والأعمدةَ والصفوفَ قبل
    /// الترقية، ثم تُرقّى مرتين وتُقارن كلُّ خليةٍ في كلِّ عمودٍ قديمٍ ببصمتها السابقة.
    /// لا تُطبع أيُّ قيمةٍ من قيم الأسرار في الرسائل.
    /// </summary>
    [LegacyCopyFact]
    public async Task RestoredLegacyDatabaseUpgradePreservesEveryOldColumnAndReadsOldSecrets()
    {
        var connectionString = Environment.GetEnvironmentVariable("SHAMSTC_LEGACY_UPGRADE_MYSQL");
        var builder = new MySqlConnectionStringBuilder(connectionString);
        Assert.False(string.IsNullOrWhiteSpace(builder.Database));

        Dictionary<string, string[]> beforeColumns;
        var beforeDigests = new Dictionary<string, (long Rows, string Sum)>(StringComparer.OrdinalIgnoreCase);
        var beforeKeys = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        await using (var connection = new MySqlConnection(connectionString))
        {
            await connection.OpenAsync();
            beforeColumns = await ReadColumnsAsync(connection);
            Assert.True(beforeColumns.Count >= 50, "النسخة القديمة أصغر من أن تكون قاعدة المشروع الفعلية");
            Assert.True(beforeColumns.ContainsKey("RadioDevices") && beforeColumns.ContainsKey("PtpLinks"),
                "جداول الراديو ووصلات PTP غائبة عن النسخة القديمة");
            Assert.DoesNotContain("Lifecycle", beforeColumns["RadioDevices"]);
            Assert.DoesNotContain("FromDeviceId", beforeColumns["PtpLinks"]);

            foreach (var pair in beforeColumns)
            {
                Assert.True(pair.Value.Length > 0, $"جدولٌ بلا أعمدة: {pair.Key}");
                beforeDigests[pair.Key] = await DigestAsync(connection, pair.Key, pair.Value);
                beforeKeys[pair.Key] = await KeySetAsync(connection, pair.Key,
                    await PrimaryKeyColumnsAsync(connection, pair.Key));
            }
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
            .Options;
        var secrets = new SecretProtector(
            new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

        // ترقيتان متتاليتان: الأولى تضيف، والثانية يجب أن تكون بلا أثر.
        for (var run = 1; run <= 2; run++)
        {
            using var context = new AppDbContext(options, secrets);
            DatabaseUpgrader.Upgrade(context);
            Assert.Empty(DatabaseUpgrader.Failures);
        }

        await using (var connection = new MySqlConnection(connectionString))
        {
            await connection.OpenAsync();
            var afterColumns = await ReadColumnsAsync(connection);

            foreach (var table in beforeColumns.Keys)
            {
                Assert.True(afterColumns.ContainsKey(table), $"جدولٌ قديمٌ اختفى بعد الترقية: {table}");
                var digest = await DigestAsync(connection, table, beforeColumns[table]);
                Assert.True(digest.Rows >= beforeDigests[table].Rows,
                    $"فُقدت صفوفٌ من الجدول {table} بعد الترقية");
                var afterKeys = await KeySetAsync(connection, table,
                    await PrimaryKeyColumnsAsync(connection, table));
                Assert.True(beforeKeys[table].IsSubsetOf(afterKeys),
                    $"فُقد صفٌّ قديمٌ من الجدول {table} بعد الترقية");

                // ترقيةُ العهدةِ والفروعِ القائمةُ تضيف صناديقَ مشتقّةً إلى cashboxes،
                // وهو سلوكٌ قائمٌ قبل هذه المرحلة؛ فتُقبل زيادةُ صفوفه مع إثبات بقاء القديمة.
                // وما عدا ذلك يبقى بعدد صفوفه ومحتواه كما كان.
                if (string.Equals(table, "cashboxes", StringComparison.OrdinalIgnoreCase)) continue;
                Assert.True(digest.Rows == beforeDigests[table].Rows,
                    $"تغيّر عددُ صفوف الجدول {table} بعد الترقية");
                Assert.True(digest.Sum == beforeDigests[table].Sum,
                    $"تغيّرت بياناتُ جدولٍ قديمٍ بعد الترقية: {table}");
            }

            foreach (var column in NewRadioColumns)
                Assert.Contains(column, afterColumns["RadioDevices"]);
            Assert.Contains("FromDeviceId", afterColumns["PtpLinks"]);
            Assert.Contains("ToDeviceId", afterColumns["PtpLinks"]);

            var radioState = await ScalarAsync(connection, @"SELECT CONCAT(
                COALESCE(SUM(Lifecycle <> 'Approved'), 0), '|',
                COALESCE(SUM(ParentDeviceId IS NOT NULL), 0), '|',
                COALESCE(SUM(DiscoverySource IS NOT NULL), 0), '|',
                COALESCE(SUM(ApprovedAt IS NOT NULL), 0), '|',
                COALESCE(SUM(DiscoveredAt IS NOT NULL), 0))
                FROM RadioDevices");
            Assert.Equal("0|0|0|0|0", radioState);

            var linkState = await ScalarAsync(connection, @"SELECT CONCAT(
                COALESCE(SUM(FromDeviceId IS NOT NULL), 0), '|',
                COALESCE(SUM(ToDeviceId IS NOT NULL), 0))
                FROM PtpLinks");
            Assert.Equal("0|0", linkState);

            foreach (var (table, index) in NewIndexes)
                Assert.True(await IndexExistsAsync(connection, table, index), $"الفهرس {index} غائبٌ عن النسخة المطوَّرة");
            foreach (var (table, column, refTable) in NewForeignKeys)
                Assert.Equal("SET NULL", await FkDeleteRuleAsync(connection, table, column, refTable));
        }

        // قراءةُ الأسرار المخزَّنة عبر الكيان: المشفَّرُ القديم لا ينكسر، والصريحُ القديم يبقى كما هو.
        await using (var connection = new MySqlConnection(connectionString))
        {
            await connection.OpenAsync();
            using var context = new AppDbContext(options, secrets);

            var deviceCount = Convert.ToInt32(await ScalarAsync(connection, "SELECT COUNT(*) FROM RadioDevices"));
            var materialized = await context.RadioDevices.AsNoTracking().ToListAsync();
            Assert.Equal(deviceCount, materialized.Count);
            Assert.All(materialized, d =>
            {
                Assert.Equal("Approved", d.Lifecycle);
                Assert.Null(d.ParentDeviceId);
            });

            var rawRadioSecrets = await ReadPairsAsync(connection,
                "SELECT Id, Password FROM RadioDevices WHERE Password IS NOT NULL AND Password <> ''");
            Assert.NotEmpty(rawRadioSecrets);
            foreach (var (id, raw) in rawRadioSecrets)
            {
                var viaEf = await context.RadioDevices.AsNoTracking()
                    .Where(d => d.Id == id).Select(d => d.Password).FirstAsync();
                if (raw.StartsWith(SecretProtector.Prefix, StringComparison.Ordinal))
                    Assert.True(string.IsNullOrEmpty(viaEf)
                                || !viaEf.StartsWith(SecretProtector.Prefix, StringComparison.Ordinal),
                        "سرٌّ مشفَّرٌ قديمٌ لم يُقرأ قراءةً سليمةً عبر الكيان");
                else
                    Assert.True(raw == viaEf, "سرٌّ قديمٌ بنصٍّ صريحٍ لم يُقرأ كما هو عبر الكيان");
            }

            var rawLinks = await ReadPairsAsync(connection,
                "SELECT Id, FromPassword FROM PtpLinks WHERE FromPassword IS NOT NULL AND FromPassword <> ''");
            foreach (var (id, raw) in rawLinks)
            {
                var viaEf = await context.PtpLinks.AsNoTracking()
                    .Where(l => l.Id == id).Select(l => l.FromPassword).FirstAsync();
                if (raw.StartsWith(SecretProtector.Prefix, StringComparison.Ordinal))
                    Assert.True(string.IsNullOrEmpty(viaEf)
                                || !viaEf.StartsWith(SecretProtector.Prefix, StringComparison.Ordinal),
                        "سرُّ وصلةٍ مشفَّرٌ قديمٌ لم يُقرأ قراءةً سليمةً عبر الكيان");
                else
                    Assert.True(raw == viaEf, "سرُّ وصلةٍ قديمٌ بنصٍّ صريحٍ لم يُقرأ كما هو عبر الكيان");
            }
        }
    }

    private static async Task MakeLegacySchemaAsync(RadioTestDb db)
    {
        var foreignKeys = await db.QueryStringsAsync(@"
            SELECT DISTINCT CONCAT(TABLE_NAME, '|', CONSTRAINT_NAME)
            FROM information_schema.KEY_COLUMN_USAGE
            WHERE TABLE_SCHEMA = DATABASE()
              AND TABLE_NAME IN ('RadioDevices', 'PtpLinks')
              AND REFERENCED_TABLE_NAME = 'RadioDevices'
              AND COLUMN_NAME IN ('ParentDeviceId', 'FromDeviceId', 'ToDeviceId')");
        foreach (var row in foreignKeys)
        {
            var parts = row.Split('|');
            await db.ExecuteAsync($"ALTER TABLE `{parts[0]}` DROP FOREIGN KEY `{parts[1]}`");
        }

        foreach (var column in NewRadioColumns)
            await db.ExecuteAsync($"ALTER TABLE RadioDevices DROP COLUMN `{column}`");
        await db.ExecuteAsync("ALTER TABLE PtpLinks DROP COLUMN FromDeviceId");
        await db.ExecuteAsync("ALTER TABLE PtpLinks DROP COLUMN ToDeviceId");
    }

    private static async Task SeedLegacyRowsAsync(RadioTestDb db)
    {
        await db.ExecuteAsync(@"INSERT INTO RadioDevices
            (Name, Vendor, Role, Kind, Model, SerialNumber, MacAddress, ManagementIp, Port, UseTls,
             Username, Password, RadioName, Status, LastSeenAt, RadioEnabled, FrequencyMHz, ChannelWidthMHz,
             TxPowerDbm, Ssid, Mode, Firmware, SignalDbm, TxMbps, RxMbps, ConnectedClients, ConfigReadAt,
             Notes, CreatedAt, UpdatedAt)
            VALUES ('مرسِل قديم', 'MikroTik', 'Transmitter', 'PtP', 'LHG 5', 'SN-001', 'AA:BB:CC:DD:EE:01',
                    '10.5.4.1', 80, 0, 'admin', 'legacy-plain-111', 'wlan1', 'Online', '2026-01-02 03:04:05',
                    1, 5745, 20, 23, 'SSID-قديم', 'PtP', '8.7.1', -60.5, 100.25, 90.5, 0,
                    '2026-01-02 03:04:05', 'ملاحظة قديمة', '2026-01-01 00:00:00', '2026-01-02 03:04:05'),
                   ('مستقبِل قديم', 'Ubiquiti', 'Unknown', 'Unknown', 'PowerBeam', 'SN-002', 'AA:BB:CC:DD:EE:02',
                    '10.5.4.9', 443, 1, 'ubnt', NULL, NULL, 'Unreachable', NULL, 0, 5180, 40, 20,
                    'SSID-ثان', 'Station', '8.7.2', -71.25, NULL, NULL, NULL, NULL, NULL,
                    '2026-01-03 00:00:00', NULL)");

        await db.ExecuteAsync(@"INSERT INTO PtpLinks
            (Name, FromTowerSiteId, ToTowerSiteId, FromEndpoint, ToEndpoint, IsExternalTower,
             FromModel, FromIp, FromMac, FromSerial, FromPort, FromUsername, FromPassword, FromUnlockKey,
             ToModel, ToIp, ToMac, ToSerial, ToPort, ToUsername, ToPassword, ToUnlockKey,
             Band, Frequency, ChannelWidth, Modulation, DistanceKm, CapacityMbps, LinkRole, IsBackup,
             Status, Notes, CreatedAt, UpdatedAt)
            VALUES ('وصلة قديمة', NULL, NULL, 'موقع قديم أ', 'موقع قديم ب', 0,
                    'LHG 5', '10.5.4.1', 'AA:BB:CC:DD:EE:01', 'SN-001', 'ether1', 'admin',
                    'link-plain-222', 'key-plain-333',
                    'PowerBeam', '10.5.4.9', 'AA:BB:CC:DD:EE:02', 'SN-002', 'ether1', 'ubnt',
                    'link-to-plain-444', NULL,
                    '5 GHz', '5745', '20', 'QAM', 12.5, 200, 'Backbone', 0,
                    'Unknown', 'وصلة قديمة قبل الربط', '2026-01-04 00:00:00', NULL)");
    }

    private static async Task AssertPhaseOneSchemaAsync(RadioTestDb db)
    {
        Assert.Equal("int|YES|<null>", await ColumnMetaAsync(db, "RadioDevices", "ParentDeviceId"));
        Assert.Equal("varchar(16)|NO|Approved", await ColumnMetaAsync(db, "RadioDevices", "Lifecycle"));
        Assert.Equal("varchar(32)|YES|<null>", await ColumnMetaAsync(db, "RadioDevices", "DiscoverySource"));
        Assert.Equal("int|YES|<null>", await ColumnMetaAsync(db, "PtpLinks", "FromDeviceId"));
        Assert.Equal("int|YES|<null>", await ColumnMetaAsync(db, "PtpLinks", "ToDeviceId"));

        foreach (var (table, index) in NewIndexes)
            Assert.True(await IndexExistsAsync(db, table, index), $"الفهرس {index} غائب");

        foreach (var (table, column, refTable) in NewForeignKeys)
            Assert.Equal("SET NULL", await FkDeleteRuleAsync(db, table, column, refTable));
    }

    private static async Task<string> ColumnMetaAsync(RadioTestDb db, string table, string column)
    {
        var rows = await db.QueryStringsAsync($@"SELECT CONCAT(COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{column}'");
        return rows.SingleOrDefault() ?? "";
    }

    private static async Task<bool> IndexExistsAsync(RadioTestDb db, string table, string index)
        => await IndexExistsAsync(sql => db.QueryStringsAsync(sql), table, index);

    private static async Task<bool> IndexExistsAsync(MySqlConnection connection, string table, string index)
        => await IndexExistsAsync(sql => QueryStringsAsync(connection, sql), table, index);

    private static async Task<bool> IndexExistsAsync(
        Func<string, Task<List<string>>> query, string table, string index)
    {
        var rows = await query($@"SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND INDEX_NAME = '{index}'");
        return Convert.ToInt32(Assert.Single(rows)) > 0;
    }

    private static async Task<string> FkDeleteRuleAsync(RadioTestDb db, string table, string column, string refTable)
        => await FkDeleteRuleAsync(sql => db.QueryStringsAsync(sql), table, column, refTable);

    private static async Task<string> FkDeleteRuleAsync(
        MySqlConnection connection, string table, string column, string refTable)
        => await FkDeleteRuleAsync(sql => QueryStringsAsync(connection, sql), table, column, refTable);

    private static async Task<string> FkDeleteRuleAsync(
        Func<string, Task<List<string>>> query, string table, string column, string refTable)
    {
        var rows = await query($@"SELECT rc.DELETE_RULE FROM information_schema.KEY_COLUMN_USAGE k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
              ON rc.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND rc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
             AND rc.TABLE_NAME = k.TABLE_NAME
            WHERE k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = '{table}' AND k.COLUMN_NAME = '{column}'
              AND k.REFERENCED_TABLE_NAME = '{refTable}'");
        return rows.SingleOrDefault();
    }

    // بصماتٌ للمقارنة فقط: لا تتضمن أعمدةَ الأسرار حتى لا تظهر قيمةُ سرٍّ في رسالة فشل.
    private static async Task<string> ContentSnapshotAsync(RadioTestDb db)
    {
        var radio = await db.QueryStringsAsync(@"SELECT CONCAT_WS('§',
            Id, Name, Vendor, Role, Kind, Model, SerialNumber, MacAddress, ManagementIp, Port, UseTls,
            Username, RadioName, Status, LastSeenAt, RadioEnabled, FrequencyMHz, ChannelWidthMHz, TxPowerDbm,
            Ssid, Mode, Firmware, SignalDbm, TxMbps, RxMbps, ConnectedClients, Notes, CreatedAt, UpdatedAt,
            Lifecycle, ParentDeviceId, DiscoverySource, DiscoveredAt, ApprovedAt, ApprovedByUserId,
            NoiseDbm, SnrDb, UptimeSeconds, CpuLoadPercent, MemoryUsedPercent, TrafficInBytes, TrafficOutBytes)
            FROM RadioDevices ORDER BY Id");
        var links = await db.QueryStringsAsync(@"SELECT CONCAT_WS('§',
            Id, Name, FromTowerSiteId, ToTowerSiteId, FromDeviceId, ToDeviceId, FromEndpoint, ToEndpoint,
            IsExternalTower, FromModel, FromIp, FromSerial, FromPort, FromUsername,
            ToModel, ToIp, ToSerial, ToPort, ToUsername, Band, Frequency, ChannelWidth, Modulation,
            DistanceKm, CapacityMbps, LinkRole, IsBackup, Status, Notes, CreatedAt, UpdatedAt)
            FROM PtpLinks ORDER BY Id");
        return string.Join("\n", radio) + "\n--\n" + string.Join("\n", links);
    }

    private static async Task<string> SchemaSnapshotAsync(RadioTestDb db)
    {
        var builder = new StringBuilder();
        foreach (var table in new[] { "RadioDevices", "PtpLinks" })
        {
            builder.AppendLine(table);
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync($@"SELECT CONCAT(
                COLUMN_NAME, '|', COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
                FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' ORDER BY COLUMN_NAME")));
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync($@"SELECT CONCAT(
                INDEX_NAME, '|', COLUMN_NAME, '|', NON_UNIQUE, '|', SEQ_IN_INDEX)
                FROM information_schema.STATISTICS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' ORDER BY INDEX_NAME, SEQ_IN_INDEX")));
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync($@"SELECT CONCAT(
                k.CONSTRAINT_NAME, '|', k.COLUMN_NAME, '|', k.REFERENCED_TABLE_NAME, '|',
                k.REFERENCED_COLUMN_NAME, '|', rc.DELETE_RULE)
                FROM information_schema.KEY_COLUMN_USAGE k
                JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
                  ON rc.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND rc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
                 AND rc.TABLE_NAME = k.TABLE_NAME
                WHERE k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = '{table}'
                  AND k.REFERENCED_TABLE_NAME IS NOT NULL
                ORDER BY k.CONSTRAINT_NAME, k.COLUMN_NAME")));
        }
        return builder.ToString();
    }

    private static async Task<Dictionary<string, string[]>> ReadColumnsAsync(MySqlConnection connection)
    {
        var tables = new List<string>();
        await using (var command = new MySqlCommand(@"SELECT table_name FROM information_schema.tables
            WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE' ORDER BY table_name", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));

        var lists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        await using (var command = new MySqlCommand(@"SELECT table_name, column_name FROM information_schema.columns
            WHERE table_schema = DATABASE() ORDER BY table_name, ordinal_position", connection))
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                var table = reader.GetString(0);
                if (!lists.TryGetValue(table, out var list)) lists[table] = list = new List<string>();
                list.Add(reader.GetString(1));
            }

        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
            result[table] = lists.TryGetValue(table, out var list) ? list.ToArray() : Array.Empty<string>();
        return result;
    }

    /// <summary>
    /// البصمةُ تُقرأُ من القيمةِ لا من حرفِ العمودِ: التوسيعُ من INT إلى DECIMAL(18,3)
    /// يُبقي الخمسةَ خمسةً ولكنَّهُ يكتبُها «5.000» لا «5»، فمن بصَمَ الحرفَ عدَّ ذلك
    /// تغيُّراً في البياناتِ فصرخَ حارسُ القديمِ عندَ توسيعٍ لا يُبدِّلُ رقماً. الأُسرُ
    /// العدديةُ تُقرَأُ لذلكَ بسِجلٍّ عشريٍّ مُثبَّتٍ، ومن تبدَّلَ رقمُهُ تبدَّلت بصمتُهُ؛
    /// والباقي يبقى على نصِّهِ كما كانَ.
    /// </summary>
    private static async Task<(long Rows, string Sum)> DigestAsync(
        MySqlConnection connection, string table, string[] columns)
    {
        var numeric = await NumericColumnsAsync(connection, table);
        var args = string.Join(", ", columns.Select(c => numeric.Contains(c, StringComparer.OrdinalIgnoreCase)
            ? $"IFNULL(CAST(CAST(`{c}` AS DECIMAL(30,10)) AS BINARY), 0x00)"
            : $"IFNULL(CAST(`{c}` AS BINARY), 0x00)"));
        var expression = columns.Length == 1 ? args : $"CONCAT_WS(0x1F, {args})";
        await using var command = new MySqlCommand(
            $"SELECT COUNT(*), COALESCE(SUM(CAST(CRC32({expression}) AS UNSIGNED)), 0) FROM `{table}`", connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt64(0), Convert.ToString(reader.GetValue(1)));
    }

    private static async Task<HashSet<string>> NumericColumnsAsync(MySqlConnection connection, string table)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = new MySqlCommand(@"SELECT column_name FROM information_schema.columns
            WHERE table_schema = DATABASE() AND table_name = @t
              AND data_type IN ('tinyint','smallint','mediumint','int','bigint','decimal','numeric')", connection);
        command.Parameters.AddWithValue("t", table);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<string> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    private static async Task<string[]> PrimaryKeyColumnsAsync(MySqlConnection connection, string table)
    {
        var columns = new List<string>();
        await using var command = new MySqlCommand(@"SELECT column_name FROM information_schema.key_column_usage
            WHERE table_schema = DATABASE() AND table_name = @t AND constraint_name = 'PRIMARY'
            ORDER BY ordinal_position", connection);
        command.Parameters.AddWithValue("t", table);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
        return columns.ToArray();
    }

    private static async Task<HashSet<string>> KeySetAsync(
        MySqlConnection connection, string table, string[] pkColumns)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (pkColumns.Length == 0) return keys;
        var keyExpression = pkColumns.Length == 1
            ? $"IFNULL(CAST(`{pkColumns[0]}` AS CHAR), '')"
            : $"CONCAT_WS(0x1F, {string.Join(", ", pkColumns.Select(c => $"IFNULL(CAST(`{c}` AS CHAR), '')"))})";
        await using var command = new MySqlCommand($"SELECT {keyExpression} FROM `{table}`", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) keys.Add(Convert.ToString(reader.GetValue(0)));
        return keys;
    }

    private static async Task<List<string>> QueryStringsAsync(MySqlConnection connection, string sql)
    {
        var rows = new List<string>();
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0)));
        return rows;
    }

    private static async Task<List<(int Id, string Raw)>> ReadPairsAsync(
        MySqlConnection connection, string sql)
    {
        var rows = new List<(int, string)>();
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        return rows;
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL radio-upgrade tests.";
        }
    }

    private sealed class LegacyCopyFactAttribute : FactAttribute
    {
        public LegacyCopyFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_LEGACY_UPGRADE_MYSQL")))
                Skip = "Set SHAMSTC_LEGACY_UPGRADE_MYSQL to the restored legacy copy to run the upgrade test.";
        }
    }
}
