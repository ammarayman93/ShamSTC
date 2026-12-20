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
/// ترقيةُ المرحلة الثانية على قاعدةٍ لا تعرفُ تاريخَ القياسات: الجداولُ الأربعةُ تُبنى كما
/// رسمَها النموذجُ لا كما خُمّن، والأعمدةُ الجديدةُ تُضاف إلى البطاقةِ بلا مسٍّ لصفٍّ قديم،
/// والقواعدُ السبعُ تُبذرُ مرةً واحدة، وإعادةُ الترقيةِ لا تُكرّرُ فهرساً ولا تفتحُ تنبيهينِ
/// حيّينِ لجهازٍ واحد. الأسئلةُ كلها على MySQL رميٍّ لأنَّ أنواعَ الأعمدةِ قرارُ مخزنٍ لا قرارُ ذاكرة.
/// </summary>
[Collection("DatabaseUpgrader")]
public sealed class RadioTelemetrySchemaTests
{
    private static readonly string[] PhaseTwoTables =
    {
        "RadioMetricSamples", "RadioAlerts", "RadioAlertRules", "RadioFirmwareCapabilities"
    };

    private static readonly string[] NewRadioColumns =
    {
        "TelemetryReadAt", "FirmwareSeenAt", "FirmwareBaseline", "FirmwareChangedAt",
        "LastUpAt", "LastDownAt", "Availability30d", "Outages30d",
        "Dialect", "ReportedCountry", "ReportedBand", "RadioRunning"
    };

    private static readonly (string Table, string Index)[] PhaseTwoIndexes =
    {
        ("RadioMetricSamples", "UX_RadioMetricSamples_Device_SampledAt"),
        ("RadioMetricSamples", "IX_RadioMetricSamples_SampledAt"),
        ("RadioAlerts", "UX_RadioAlerts_ActiveKey"),
        ("RadioAlerts", "IX_RadioAlerts_Device_Status"),
        ("RadioAlerts", "IX_RadioAlerts_Status_StartedAt"),
        ("RadioAlerts", "IX_RadioAlerts_RuleId"),
        ("RadioAlertRules", "IX_RadioAlertRules_Name"),
        ("RadioAlertRules", "IX_RadioAlertRules_Enabled_Metric"),
        ("RadioFirmwareCapabilities", "UX_RadioFirmwareCapabilities_Profile"),
        ("RadioDevices", "IX_RadioDevices_TelemetryReadAt"),
        ("RadioDevices", "IX_RadioDevices_Firmware")
    };

    // ==== البنيةُ: ما يبنيهِ النموذجُ يقاسُ على المخزنِ لا على النية ====

    [MySqlFact]
    public async Task UpgradeFromLegacyShapeBuildsPhaseTwoTablesAsTheModelDrawsThem()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await StripPhaseTwoAsync(db);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }

        foreach (var table in PhaseTwoTables)
            Assert.True(await TableExistsAsync(db, table), $"لم يُبنَ الجدول {table} من الترقية");

        // الأنواعُ والأطوالُ من النموذجِ حرفيّاً: datetime(6) للتوقيتِ العاري، وvarchar
        // للأسماء، وlongtextٌ لا يدخلُ فهرساً. عمودٌ واحدٌ بجنسٍ آخر يعني أن الشاشةَ ستقرأ
        // رقماً مقتطعاً بعدَ شهرٍ من الآن، وذلكَ لا يُرى إلا هنا.
        var expected = new (string Table, string Column, string Type)[]
        {
            ("RadioMetricSamples", "SampledAt", "datetime(6)"),
            ("RadioMetricSamples", "Outcome", "varchar(16)"),
            ("RadioMetricSamples", "ErrorKind", "varchar(24)"),
            ("RadioMetricSamples", "Source", "varchar(16)"),
            ("RadioMetricSamples", "SignalDbm", "double"),
            ("RadioMetricSamples", "UptimeSeconds", "bigint"),
            ("RadioMetricSamples", "TrafficInBytes", "bigint"),
            ("RadioMetricSamples", "Firmware", "varchar(64)"),
            ("RadioMetricSamples", "Id", "bigint"),
            ("RadioAlertRules", "Name", "varchar(120)"),
            ("RadioAlertRules", "Metric", "varchar(32)"),
            ("RadioAlertRules", "Operator", "varchar(2)"),
            ("RadioAlertRules", "Threshold", "double"),
            ("RadioAlertRules", "ConsecutiveSamples", "int"),
            ("RadioAlertRules", "Enabled", "tinyint(1)"),
            ("RadioAlertRules", "IsSystem", "tinyint(1)"),
            ("RadioAlerts", "Status", "varchar(16)"),
            ("RadioAlerts", "ActiveKey", "varchar(140)"),
            ("RadioAlerts", "RuleName", "varchar(120)"),
            ("RadioAlerts", "Details", "varchar(500)"),
            ("RadioAlerts", "StartedAt", "datetime(6)"),
            ("RadioAlerts", "RuleId", "int"),
            ("RadioFirmwareCapabilities", "Vendor", "varchar(24)"),
            ("RadioFirmwareCapabilities", "Model", "varchar(96)"),
            ("RadioFirmwareCapabilities", "FirmwareVersion", "varchar(64)"),
            ("RadioFirmwareCapabilities", "Features", "varchar(1000)"),
            ("RadioFirmwareCapabilities", "Recommended", "tinyint(1)"),
            ("RadioDevices", "FirmwareBaseline", "varchar(64)"),
            ("RadioDevices", "Availability30d", "double"),
            ("RadioDevices", "Outages30d", "int"),
            ("RadioDevices", "LastDownAt", "datetime(6)"),
            ("RadioDevices", "Dialect", "varchar(16)"),
            ("RadioDevices", "ReportedCountry", "varchar(16)"),
            ("RadioDevices", "ReportedBand", "varchar(24)"),
            ("RadioDevices", "RadioRunning", "tinyint(1)")
        };

        foreach (var (table, column, type) in expected)
        {
            var actual = await ColumnTypeAsync(db, table, column);
            Assert.True(type == actual, $"{table}.{column}: النموذجُ وعدَ {type} والمخزنُ {actual}");
        }

        // nullableٌ هو «لم يُجِب» — عمودٌ قياسٍ يصبحُ NOT NULL DEFAULT 0 كذبةً مؤرَّخة.
        var nullable = await db.QueryStringsAsync(@"SELECT CONCAT(TABLE_NAME, '.', COLUMN_NAME)
            FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND IS_NULLABLE = 'NO'
              AND TABLE_NAME = 'RadioMetricSamples' AND COLUMN_NAME IN
              ('SignalDbm','NoiseDbm','SnrDb','CpuLoadPercent','MemoryUsedPercent',
               'UptimeSeconds','TrafficInBytes','TrafficOutBytes','TxMbps','RxMbps',
               'ConnectedClients','Firmware','DurationMs','ErrorKind','RadioEnabled')");
        Assert.Empty(nullable);

        // «لم تُجِبِ العلبةُ» عمودٌ فارغٌ لا قيمةٌ افتراضية: «unknown» في عمودِ اللهجةِ يقرؤُهُ
        // المشغّلُ جواباً من علبةٍ لم تُسأل، فمتى تبدّلَ المسارُ لم يُعرَفْ متى تبدّل.
        // و«RadioRunning» كذلك: صفرةٌ افتراضيةٌ تعلنُ كلُّ علبةٍ قديمةٍ راقدةً لم يسألْها أحد.
        Assert.Equal(new[] { "Dialect|YES|<null>", "RadioRunning|YES|<null>", "ReportedBand|YES|<null>", "ReportedCountry|YES|<null>" },
            await db.QueryStringsAsync(@"SELECT CONCAT(COLUMN_NAME, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
                FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'RadioDevices'
                  AND COLUMN_NAME IN ('Dialect','ReportedCountry','ReportedBand','RadioRunning') ORDER BY COLUMN_NAME"));

        foreach (var (table, index) in PhaseTwoIndexes)
            Assert.True(await IndexExistsAsync(db, table, index), $"الفهرس {index} غائب عن {table}");

        Assert.Equal("CASCADE", await FkRuleAsync(db, "RadioMetricSamples", "DeviceId", "RadioDevices"));
        Assert.Equal("CASCADE", await FkRuleAsync(db, "RadioAlerts", "DeviceId", "RadioDevices"));
        Assert.Equal("SET NULL", await FkRuleAsync(db, "RadioAlerts", "RuleId", "RadioAlertRules"));
    }

    [MySqlFact]
    public async Task SeededRulesAppearOnceAndSurviveRepeatedUpgradesWithoutTouchingOperatorRows()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await StripPhaseTwoAsync(db);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }

        var names = await db.QueryStringsAsync("SELECT Name FROM RadioAlertRules ORDER BY Name");
        Assert.Equal(13, names.Count);
        Assert.Contains("إشارةٌ ضعيفة", names);
        Assert.Contains("انقطاعُ استجابة", names);
        Assert.Contains("توفّرٌ تحت الحد", names);
        Assert.Contains("إقلاعٌ حديثٌ للعلبة", names);
        Assert.Contains("نسخةٌ خارجَ المرجع", names);

        // كلُّها نظاميةٌ ومفتوحة: لا قاعدةَ تُبذرُ مطفأةً فتوهمُ المشغّلَ أن الأسطولَ مراقَب.
        var flags = await db.QueryStringsAsync(@"SELECT CONCAT(COUNT(*), '|', SUM(IsSystem), '|', SUM(Enabled), '|',
            SUM(ConsecutiveSamples < 1)) FROM RadioAlertRules");
        Assert.Equal("13|13|13|0", Assert.Single(flags));

        // قاعدةُ نقطةِ الوصولِ وحدها مُقيَّدةُ الشكل: عدادُ المشتركين لا معنى له على وصلةٍ ثنائية.
        var scoped = await db.QueryStringsAsync("SELECT CONCAT(Metric, '=', IFNULL(KindScope,'-')) FROM RadioAlertRules WHERE KindScope IS NOT NULL");
        Assert.Equal("clients=AP", Assert.Single(scoped));

        // قاعدةُ المشغّلِ الخاصةُ لا تُلمَسُ في أيِّ ترقيةٍ بعدها، ولا تُكرَرُ البذورُ معَها.
        await db.ExecuteAsync(@"INSERT INTO RadioAlertRules
            (Name, Metric, Operator, Threshold, ConsecutiveSamples, Severity, Enabled, IsSystem, CreatedAt)
            VALUES ('قاعدتي', 'signal', '<', -80, 5, 'critical', 1, 0, NOW())");

        for (var run = 1; run <= 2; run++)
        {
            using var ctx = db.CreateContext();
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }

        var after = await db.QueryStringsAsync(@"SELECT CONCAT(COUNT(*), '|', SUM(IsSystem)) FROM RadioAlertRules");
        Assert.Equal("14|13", Assert.Single(after));
        var duplicates = await db.QueryStringsAsync(@"SELECT Name FROM RadioAlertRules GROUP BY Name HAVING COUNT(*) > 1");
        Assert.Empty(duplicates);
    }

    [MySqlFact]
    public async Task RepeatedUpgradeLeavesSchemaAndDataOfPhaseTwoUntouched()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await StripPhaseTwoAsync(db);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }

        var deviceId = await SeedDeviceAsync(db, "برجُ الاختبار", "10.5.4.21");

        // عيّنتانِ بقدرٍ من التاريخ، وتنبيهٌ حيٌّ وآخرُ مغلقٌ وصفٌّ في مصفوفةِ القدرات.
        await db.ExecuteAsync($@"INSERT INTO RadioMetricSamples
            (DeviceId, SampledAt, Outcome, IsUp, Source, SignalDbm, NoiseDbm, SnrDb, CpuLoadPercent, Firmware)
            VALUES ({deviceId}, '2026-12-16 08:00:00', 'Read', 1, 'Telemetry', -62.5, -91, 28.5, 14, 'v7.14'),
                   ({deviceId}, '2026-12-16 08:05:00', 'Failed', 0, 'Telemetry', NULL, NULL, NULL, NULL, NULL)");
        var ruleId = Convert.ToInt32(await db.ScalarAsync("SELECT Id FROM RadioAlertRules WHERE Metric = 'signal'"));
        await db.ExecuteAsync($@"INSERT INTO RadioAlerts
            (DeviceId, RuleId, RuleName, Kind, Severity, Status, Title, ActiveKey, SampleCount, StartedAt, LastSeenAt)
            VALUES ({deviceId}, {ruleId}, 'إشارةٌ ضعيفة', 'signal', 'warning', 'Open', 'إشارةٌ تحت الحد',
                    '{deviceId}|{ruleId}', 3, '2026-12-16 08:00:00', '2026-12-16 08:10:00'),
                   ({deviceId}, NULL, 'قاعدةٌ حُذفت', 'noise', 'warning', 'Closed', 'ضجيجٌ مرتفع',
                    NULL, 4, '2026-12-15 07:00:00', '2026-12-15 07:20:00')");
        await db.ExecuteAsync($@"INSERT INTO RadioFirmwareCapabilities
            (Vendor, Model, FirmwareVersion, Recommended, Features, Evidence, Source, CreatedAt)
            VALUES ('MikroTik', '*', 'v7.15.1', 1, '{{""signal"":""yes""}}', 'وثيقةُ المصنع', 'Manual', NOW())");

        var schemaBefore = await SchemaSnapshotAsync(db);
        var contentBefore = await ContentSnapshotAsync(db);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }

        Assert.True(schemaBefore == await SchemaSnapshotAsync(db),
            "إعادةُ الترقيةِ غيّرت بنيةَ جداولِ المرحلةِ الثانية");
        Assert.True(contentBefore == await ContentSnapshotAsync(db),
            "إعادةُ الترقيةِ غيّرت تاريخَ القياساتِ أو التنبيهاتِ المحفوظة");
    }

    // ==== القيودُ التي تُصدَّقُ في المخزنِ لا في الكود ====

    [MySqlFact]
    public async Task TwoLiveAlertsForOneDeviceAndRuleAreRefusedAndClosingReleasesTheKey()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var deviceId = await SeedDeviceAsync(db, "برجُ الحارس", "10.5.4.22");
        var ruleId = await UpgradeThenRuleIdAsync(db, "signal");
        var otherRule = await UpgradeThenRuleIdAsync(db, "snr");

        await InsertAlertAsync(db, deviceId, ruleId, "Open", $"{deviceId}|{ruleId}");

        var duplicate = await Record.ExceptionAsync(() => InsertAlertAsync(db, deviceId, ruleId, "Open", $"{deviceId}|{ruleId}"));
        var error = Assert.IsType<MySqlException>(duplicate);
        Assert.Equal(1062, error.Number);

        // اعترافٌ لا يُفرِغُ المفتاح: المنبهُ ما زال حيّاً، والجرسُ سكت فقط.
        await db.ExecuteAsync($"UPDATE RadioAlerts SET Status = 'Acknowledged' WHERE DeviceId = {deviceId}");
        var stillLocked = await Record.ExceptionAsync(() => InsertAlertAsync(db, deviceId, ruleId, "Open", $"{deviceId}|{ruleId}"));
        Assert.Equal(1062, Assert.IsType<MySqlException>(stillLocked).Number);

        // إغلاقٌ بالتعافي يُفرِغُ المفتاحَ فيعودُ التاريخُ سطوراً ولا يمنعُ فتحاً جديداً.
        await db.ExecuteAsync(@"UPDATE RadioAlerts SET Status = 'Closed', ActiveKey = NULL, CloseReason = 'Recovered',
            ClosedAt = '2026-12-16 09:00:00' WHERE DeviceId = " + deviceId);
        await InsertAlertAsync(db, deviceId, ruleId, "Open", $"{deviceId}|{ruleId}");

        var states = await db.QueryStringsAsync($@"SELECT CONCAT(Status, '|', IFNULL(ActiveKey, '<null>'), '|', IFNULL(CloseReason, '<null>'))
            FROM RadioAlerts WHERE DeviceId = {deviceId} ORDER BY Id");
        Assert.Equal(new[] { "Closed|<null>|Recovered", "Open|" + deviceId + "|" + ruleId + "|<null>" }, states);

        // مفتاحٌ فارغٌ لا يتفرّد: مغلَقٌ ثانٍ لجهازٍ آخرَ بقاعدةٍ أخرى يبقى بلا صراع.
        var other = await SeedDeviceAsync(db, "برجٌ ثانٍ", "10.5.4.23");
        await InsertAlertAsync(db, other, ruleId, "Open", $"{other}|{ruleId}");
        await db.ExecuteAsync($"UPDATE RadioAlerts SET Status = 'Closed', ActiveKey = NULL WHERE DeviceId = {other}");
        await InsertAlertAsync(db, other, otherRule, "Open", $"{other}|{otherRule}");
        Assert.Equal(4, Convert.ToInt32(await db.ScalarAsync("SELECT COUNT(*) FROM RadioAlerts")));
    }

    [MySqlFact]
    public async Task SameInstantTwiceForOneDeviceIsRefusedButDifferentDevicesShareTheInstant()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var first = await SeedDeviceAsync(db, "برجٌ أول", "10.5.4.31");
        var second = await SeedDeviceAsync(db, "برجٌ ثانٍ", "10.5.4.32");

        await InsertSampleAsync(db, first, "2026-12-16 10:00:00", -60);
        var duplicate = await Record.ExceptionAsync(() => InsertSampleAsync(db, first, "2026-12-16 10:00:00", -61));
        Assert.Equal(1062, Assert.IsType<MySqlException>(duplicate).Number);

        await InsertSampleAsync(db, second, "2026-12-16 10:00:00", -62);
        await InsertSampleAsync(db, first, "2026-12-16 10:05:00", -63);

        var count = await db.ScalarAsync("SELECT COUNT(*) FROM RadioMetricSamples");
        Assert.Equal("3", count);
    }

    [MySqlFact]
    public async Task RemovingADeviceTakesItsHistoryAndRemovingARuleKeepsTheAlertWithItsName()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var deviceId = await SeedDeviceAsync(db, "برجُ الحذف", "10.5.4.41");
        var ruleId = await UpgradeThenRuleIdAsync(db, "noise");

        await InsertSampleAsync(db, deviceId, "2026-12-16 11:00:00", -58);
        await InsertAlertAsync(db, deviceId, ruleId, "Open", $"{deviceId}|{ruleId}");
        await db.ExecuteAsync($"INSERT INTO RadioFirmwareCapabilities (Vendor, Model, FirmwareVersion, Recommended, CreatedAt) "
            + "VALUES ('Ubiquiti', 'PowerBeam', 'v8.7.14', 0, NOW())");

        // حذفُ القاعدةِ لا يمحو شاهداً: يبقى السطرُ باسمٍ منسوخٍ وقاعدةٍ فارغة.
        await db.ExecuteAsync($"DELETE FROM RadioAlertRules WHERE Id = {ruleId}");
        var survivor = await db.QueryStringsAsync("SELECT CONCAT(IFNULL(RuleId, '<null>'), '|', RuleName, '|', Status) FROM RadioAlerts");
        Assert.Equal("<null>|إشارةٌ ضعيفة|Open", Assert.Single(survivor));

        // حذفُ البطاقةِ يمسحُ تاريخَها: عيّناتٌ بلا صاحبٍ تُثقلُ الجدولَ ولا تُقرأُ في شاشة.
        await db.ExecuteAsync($"DELETE FROM RadioDevices WHERE Id = {deviceId}");
        Assert.Equal("0", await db.ScalarAsync($"SELECT COUNT(*) FROM RadioMetricSamples WHERE DeviceId = {deviceId}"));
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM RadioAlerts"));

        // مصفوفةُ القدراتِ لا علاقةَ لها ببطاقةٍ بعينِها: تبقى بعدَ حذفِ الأسطول.
        Assert.Equal("1", await db.ScalarAsync("SELECT COUNT(*) FROM RadioFirmwareCapabilities"));
    }

    /// <summary>
    /// نسخةُ احتياطٍ أقدمُ من المرحلةِ الأولى تُرقّى إلى المرحلةِ الثانية دفعةً واحدة: الفرقُ
    /// يرى جداولَ ناقصةً فيبنيَ من النموذجِ ما بنى، وعمودٌ تلمُّ عليهِ فهرساً قبلَ أن يوجد.
    /// السؤالُ هنا ليس «هل بقيَ شيءٌ ناقصاً» — الكتلةُ اليدويةُ تُتمُّهُ — بل هل يُعلَنُ ما جرى
    /// أم يصمت؟ قائمةُ الإخفاقِ هي الجوابُ، وهي ما يرى المشغّلُ على /api/schema/status.
    /// </summary>
    [MySqlFact]
    public async Task UpgradeFromBeforePhaseOneBuildsBothPhasesAndReportsNothingSilentlyMissing()
    {
        await using var db = await RadioTestDb.CreateAsync();

        await StripPhaseTwoAsync(db);
        var phaseOneColumns = new[]
        {
            "ParentDeviceId", "Lifecycle", "DiscoverySource", "DiscoveredAt", "ApprovedAt",
            "ApprovedByUserId", "NoiseDbm", "SnrDb", "UptimeSeconds", "CpuLoadPercent",
            "MemoryUsedPercent", "TrafficInBytes", "TrafficOutBytes"
        };
        // أسماءُ القيدِ يولّدُها النموذجُ فلا تُفترَض: ما يُقرأ من المخزنِ يُسقَط.
        await DropForeignKeysAsync(db, "RadioDevices", phaseOneColumns);
        // ونسخةٌ لم تعرفِ العمودَ لم تعرفْ فهرسَهُ: تركُ الاسمِ بلا عمودٍ يقرأُ صمتَ MySQL
        // لا صمتَ الترقية، فالفهرسُ يُسحَبُ مع عمودِهِ كما كانَ في الأصل.
        await DropIndexesAsync(db, "RadioDevices", phaseOneColumns);
        foreach (var column in phaseOneColumns)
            await db.ExecuteAsync($"ALTER TABLE RadioDevices DROP COLUMN `{column}`");

        var deviceId = await SeedDeviceAsync(db, "برجٌ من نسخةٍ قديمة", "10.5.4.61", beforePhaseOne: true);

        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
        }

        var failures = DatabaseUpgrader.Failures;
        foreach (var table in PhaseTwoTables)
            Assert.True(await TableExistsAsync(db, table), $"لم تُبنَ {table} من ترقيةِ نسخةٍ قديمةٍ جداً");
        foreach (var column in phaseOneColumns.Concat(NewRadioColumns))
            Assert.False(string.IsNullOrEmpty(await ColumnTypeAsync(db, "RadioDevices", column)),
                $"لم يُضف العمود {column} إلى RadioDevices");
        foreach (var (table, index) in PhaseTwoIndexes)
            Assert.True(await IndexExistsAsync(db, table, index),
                $"الفهرس {index} غائبٌ بعد ترقيةِ نسخةٍ قديمةٍ جداً: " + string.Join(" | ", failures));

        // ما ابتلعَهُ الفرقُ برقمِ 1072 ليس فهرساً ضائعاً: الكتلةُ اليدويةُ تبنيهِ بعدَ عمودِهِ.
        // والتركيبُ يُقرأُ لا اسمُهُ — فهرسٌ صحيحُ الاسمِ ناقصُ العمودِ كاذبٌ في الشاشةِ إلى سنة.
        Assert.True(await IndexExistsAsync(db, "RadioDevices", "IX_RadioDevices_ParentDeviceId"),
            "لم يُعَد بناءُ فهرسِ الوصلِ الأبويِّ بعدَ ترقيةِ نسخةٍ قديمةٍ جداً");
        Assert.Equal(new[] { "1:Lifecycle", "2:Role" }, await db.QueryStringsAsync(
            @"SELECT CONCAT(SEQ_IN_INDEX, ':', COLUMN_NAME) FROM information_schema.STATISTICS
              WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'RadioDevices'
                AND INDEX_NAME = 'IX_RadioDevices_Lifecycle_Role' ORDER BY SEQ_IN_INDEX"));

        // لا شيءَ من التاريخِ ضاع: البطاقةُ القديمةُ بقيت، وجداولُ المرحلةِ الثانية فارغة.
        Assert.Equal("1", await db.ScalarAsync($"SELECT COUNT(*) FROM RadioDevices WHERE Id = {deviceId}"));
        // والصفُّ القديمُ لا يبقى معلَّقاً: نمطُ الحياةِ يرثُ Approved من العمودِ لا من يدِ المشغّل.
        Assert.Equal("Approved", await db.ScalarAsync($"SELECT Lifecycle FROM RadioDevices WHERE Id = {deviceId}"));
        Assert.Equal("0", await db.ScalarAsync("SELECT COUNT(*) FROM RadioMetricSamples"));

        // الفهرسُ الوحيدُ الذي لا يبنيهِ CreateIndex هو الفريدُ على عمودين: حارسُهُ يدويٌّ
        // باسمِهِ الصريح، فإن سقطَ في محاولةِ النموذجِ الأولى وجبَ أن ترفعه الكتلةُ اليدوية.
        Assert.True(await UniqueIndexAsync(db, "RadioMetricSamples", "UX_RadioMetricSamples_Device_SampledAt",
            new[] { "DeviceId", "SampledAt" }));

        // لا إخفاقَ معلَنٌ ولا مكتومٌ: القائمةُ هي ما يقرأُه المشغّلُ على /api/schema/status،
        // فترقيةٌ من أبعدِ نسخةٍ يجبُ أن تعودَ صامتةً لا نصفَ مبنيةٍ تُجمَّلُ بفهارسَ لاحقة.
        Assert.True(failures.Count == 0, "إخفاقاتُ الترقيةِ من نسخةٍ قديمةٍ جداً:\n" + string.Join("\n", failures));
    }

    [MySqlFact]
    public async Task CapabilityMatrixRefusesTwoRowsForTheSameProfile()
    {
        await using var db = await RadioTestDb.CreateAsync();
        await db.ExecuteAsync(@"INSERT INTO RadioFirmwareCapabilities
            (Vendor, Model, FirmwareVersion, Recommended, Features, Source, CreatedAt)
            VALUES ('MikroTik', 'LHG 5', 'v7.15', 0, '{""noise"":""yes""}', 'Observed', NOW())");

        var clash = await Record.ExceptionAsync(() => db.ExecuteAsync(@"INSERT INTO RadioFirmwareCapabilities
            (Vendor, Model, FirmwareVersion, Recommended, Features, Source, CreatedAt)
            VALUES ('MikroTik', 'LHG 5', 'v7.15', 1, '{""noise"":""no""}', 'Manual', NOW())"));
        Assert.Equal(1062, Assert.IsType<MySqlException>(clash).Number);

        // الطرازُ والنسخةُ جزآنِ من الهوية: «*» سطرٌ مستقلٌّ يصفُ المشغّلَ كلَّه.
        await db.ExecuteAsync(@"INSERT INTO RadioFirmwareCapabilities
            (Vendor, Model, FirmwareVersion, Recommended, Features, Source, CreatedAt)
            VALUES ('MikroTik', '*', 'v7.15', 1, '{""noise"":""yes""}', 'Manual', NOW())");
        Assert.Equal("2", await db.ScalarAsync("SELECT COUNT(*) FROM RadioFirmwareCapabilities WHERE Vendor = 'MikroTik'"));
    }

    [MySqlFact]
    public async Task SampledAtIsStoredAsWrittenNoShiftNoUtcConversion()
    {
        await using var db = await RadioTestDb.CreateAsync();
        var deviceId = await SeedDeviceAsync(db, "برجُ التوقيت", "10.5.4.51");

        await InsertSampleAsync(db, deviceId, "2026-12-16 23:45:12", -66);
        var raw = await db.QueryStringsAsync($@"SELECT DATE_FORMAT(SampledAt, '%Y-%m-%d %H:%i:%s')
            FROM RadioMetricSamples WHERE DeviceId = {deviceId}");
        // التوقيتُ المحليُّ العاريُ يبقى كما كُتب: لا منزلقَ ثلاثِ ساعاتٍ بين الوعاءِ والعمود.
        Assert.Equal("2026-12-16 23:45:12", Assert.Single(raw));

        // والفارقُ بين عينتينِ يُحسبُ بالساعةِ لا بالتخمين: نافذةُ اليومِ الواحدِ تلتقطُها.
        await InsertSampleAsync(db, deviceId, "2026-12-15 01:00:00", -70);
        var inWindow = await db.ScalarAsync($@"SELECT COUNT(*) FROM RadioMetricSamples
            WHERE DeviceId = {deviceId} AND SampledAt >= TIMESTAMP'2026-12-16 00:00:00'
              AND SampledAt < TIMESTAMP'2026-12-17 00:00:00'");
        Assert.Equal("1", inWindow);
    }

    // ==== الأداة ====

    private static async Task StripPhaseTwoAsync(RadioTestDb db)
    {
        await db.ExecuteAsync("SET FOREIGN_KEY_CHECKS = 0");
        foreach (var table in PhaseTwoTables)
            await db.ExecuteAsync($"DROP TABLE IF EXISTS `{table}`");
        await db.ExecuteAsync("SET FOREIGN_KEY_CHECKS = 1");

        await DropForeignKeysAsync(db, "RadioDevices", NewRadioColumns);
        foreach (var column in NewRadioColumns)
            await db.ExecuteAsync($"ALTER TABLE RadioDevices DROP COLUMN `{column}`");
    }

    // إسقاطُ قيدٍ باسمٍ محفوظٍ في الاختبارِ وهمٌ: الاسمُ يولّدُهُ النموذجُ وقد يتغيّر،
    // فقائمةُ المخزنِ هي المرجع.
    private static async Task DropForeignKeysAsync(RadioTestDb db, string table, IEnumerable<string> columns)
    {
        var targets = string.Join(",", columns.Select(column => "'" + column + "'").ToArray());
        var constraints = await db.QueryStringsAsync($@"SELECT CONSTRAINT_NAME FROM information_schema.KEY_COLUMN_USAGE
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND REFERENCED_TABLE_NAME IS NOT NULL
              AND COLUMN_NAME IN ({targets}) ORDER BY CONSTRAINT_NAME");
        foreach (var constraint in constraints)
            await db.ExecuteAsync($"ALTER TABLE `{table}` DROP FOREIGN KEY `{constraint}`");
    }

    // الفهرسُ العاديُّ يُسحَبُ مع عمودِهِ: نسخةٌ لم تعرفِ العمودَ لم تعرفْ فهرسَهُ، فمحاكاةٌ
    // تتركُ اسماً بلا عمودٍ تقرأُ صمتَ MySQL لا صمتَ الترقية. الفهرسُ الفريدُ لا يُمسّ:
    // قيدُ التفرّدِ قرارٌ مستقلٌّ عن عمودٍ يُسحَبُ للغرضِ ذاتِهِ.
    private static async Task DropIndexesAsync(RadioTestDb db, string table, IEnumerable<string> columns)
    {
        var targets = string.Join(",", columns.Select(column => "'" + column + "'").ToArray());
        var indexes = await db.QueryStringsAsync($@"SELECT DISTINCT INDEX_NAME FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND NON_UNIQUE = 1
              AND COLUMN_NAME IN ({targets}) ORDER BY INDEX_NAME");
        foreach (var index in indexes)
            await db.ExecuteAsync($"ALTER TABLE `{table}` DROP INDEX `{index}`");
    }

    private static async Task<int> SeedDeviceAsync(RadioTestDb db, string name, string ip)
        => await SeedDeviceAsync(db, name, ip, beforePhaseOne: false);

    /// <summary>
    /// بطاقةٌ كما كانت في نسخةٍ أقدمَ من المرحلةِ الأولى: عمودُ الدورةِ الحياتيةِ لم يكن هناك،
    /// فذكرُهُ في عبارةِ البذرِ يُسقطُ الاختبارَ قبلَ أن يُبلِّغَ عن الترقيةِ شيئاً — والبطاقةُ
    /// نفسها هي الشاهدُ على أن النقلَ لا يمسحُ صفاً قديماً، فبذرُها بلا العمودِ هو السؤالُ الصحيح.
    /// </summary>
    private static async Task<int> SeedDeviceAsync(RadioTestDb db, string name, string ip, bool beforePhaseOne)
    {
        var columns = beforePhaseOne
            ? "(Name, Vendor, Role, Kind, ManagementIp, Port, UseTls, Username, Password, Status, CreatedAt)"
            : "(Name, Vendor, Role, Kind, ManagementIp, Port, UseTls, Username, Password, Status, Lifecycle, CreatedAt)";
        var values = beforePhaseOne
            ? "'Unknown', '2026-12-01 00:00:00'"
            : "'Unknown', 'Approved', '2026-12-01 00:00:00'";

        await db.ExecuteAsync($@"INSERT INTO RadioDevices {columns}
            VALUES ('{name}', 'MikroTik', 'Transmitter', 'PtP', '{ip}', 8728, 0, 'admin', 'سر-اختبار', {values})");
        // كلُّ عبارةٍ في رحلةِ اتصالٍ مستقلّة، فـ LAST_INSERT_ID() تُقرأُ في جلسةٍ أخرى وتعودُ صفراً:
        // عنوانُ الإدارة فريدٌ في الجدول، وهو الأمانُ الذي لا يعتمدُ على الجلسة.
        var id = Convert.ToInt32(await db.ScalarAsync("SELECT Id FROM RadioDevices WHERE ManagementIp = '" + ip + "'"));
        Assert.True(id > 0, "لم تُبذَر بطاقةُ الاختبار");
        return id;
    }

    /// <summary>
    /// الترقيةُ أولاً ثم رقمُ القاعدة: جدولُ القواعدِ فارغٌ بعد EnsureCreated، والتنبيهاتُ
    /// مربوطةٌ بها بمفتاحٍ أجنبيّ، فالاختبارُ الذي يقفزُ على الترقيةِ يسألُ عن رقمٍ لا وجودَ له.
    /// </summary>
    private static async Task<int> UpgradeThenRuleIdAsync(RadioTestDb db, string metric)
    {
        using (var ctx = db.CreateContext())
        {
            DatabaseUpgrader.Upgrade(ctx);
            AssertEmptyFailures();
        }
        var id = Convert.ToInt32(await db.ScalarAsync("SELECT Id FROM RadioAlertRules WHERE Metric = '" + metric + "'"));
        Assert.True(id > 0, $"لم تُبذر قاعدةُ {metric}");
        return id;
    }

    private static Task InsertSampleAsync(RadioTestDb db, int deviceId, string sampledAt, double signal)
        => db.ExecuteAsync($@"INSERT INTO RadioMetricSamples
            (DeviceId, SampledAt, Outcome, IsUp, Source, SignalDbm)
            VALUES ({deviceId}, '{sampledAt}', 'Read', 1, 'Telemetry', {signal})");

    private static Task InsertAlertAsync(RadioTestDb db, int deviceId, int ruleId, string status, string activeKey)
        => db.ExecuteAsync($@"INSERT INTO RadioAlerts
            (DeviceId, RuleId, RuleName, Kind, Severity, Status, Title, ActiveKey, SampleCount, StartedAt, LastSeenAt)
            VALUES ({deviceId}, {ruleId}, 'إشارةٌ ضعيفة', 'signal', 'warning', '{status}', 'عنوان',
                    '{activeKey}', 1, '2026-12-16 08:00:00', '2026-12-16 08:00:00')");

    private static void AssertEmptyFailures()
    {
        var failures = DatabaseUpgrader.Failures;
        Assert.True(failures.Count == 0, "الترقيةُ سجّلت إخفاقاً:\n" + string.Join("\n", failures));
    }

    private static async Task<bool> TableExistsAsync(RadioTestDb db, string table)
        => await db.ScalarAsync(@"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE()
            AND table_name = '" + table + "'") == "1";

    private static async Task<string> ColumnTypeAsync(RadioTestDb db, string table, string column)
        => await db.ScalarAsync(@"SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
            AND TABLE_NAME = '" + table + "' AND COLUMN_NAME = '" + column + "'");

    private static async Task<bool> IndexExistsAsync(RadioTestDb db, string table, string index)
        => Convert.ToInt32(await db.ScalarAsync(@"SELECT COUNT(DISTINCT INDEX_NAME) FROM information_schema.STATISTICS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '" + table + "' AND INDEX_NAME = '" + index + "'")) > 0;

    // الفهرسُ الفريدُ يُقرأ باسمِهِ وترتيبِ أعمدتِهِ: «موجودٌ» لا تكفي، فعمودٌ زائدٌ
    // أو تسلسلٌ مقلوبٌ يُبطلُ قيدَ التنبيهِ الحيِّ الواحد.
    private static async Task<bool> UniqueIndexAsync(RadioTestDb db, string table, string index, string[] columns)
    {
        var rows = await db.QueryStringsAsync(@"SELECT CONCAT(SEQ_IN_INDEX, ':', COLUMN_NAME, ':', NON_UNIQUE)
            FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '" + table
            + "' AND INDEX_NAME = '" + index + "' ORDER BY SEQ_IN_INDEX");

        return rows.Count == columns.Length
            && rows.Select((row, position) => row == $"{position + 1}:{columns[position]}:0").All(ok => ok);
    }

    private static async Task<string> FkRuleAsync(RadioTestDb db, string table, string column, string refTable)
    {
        var rows = await db.QueryStringsAsync(@"SELECT rc.DELETE_RULE FROM information_schema.KEY_COLUMN_USAGE k
            JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
              ON rc.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND rc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
             AND rc.TABLE_NAME = k.TABLE_NAME
            WHERE k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = '" + table + @"' AND k.COLUMN_NAME = '" + column
            + "' AND k.REFERENCED_TABLE_NAME = '" + refTable + "'");
        return rows.SingleOrDefault() ?? "<missing>";
    }

    private static async Task<string> SchemaSnapshotAsync(RadioTestDb db)
    {
        var builder = new StringBuilder();
        foreach (var table in PhaseTwoTables.Concat(new[] { "RadioDevices" }))
        {
            builder.AppendLine(table);
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync(@"SELECT CONCAT(
                COLUMN_NAME, '|', COLUMN_TYPE, '|', IS_NULLABLE, '|', IFNULL(COLUMN_DEFAULT, '<null>'))
                FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '" + table + "' ORDER BY COLUMN_NAME")));
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync(@"SELECT CONCAT(
                INDEX_NAME, '|', COLUMN_NAME, '|', NON_UNIQUE, '|', SEQ_IN_INDEX)
                FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '" + table
                + "' ORDER BY INDEX_NAME, SEQ_IN_INDEX")));
            builder.AppendLine(string.Join("\n", await db.QueryStringsAsync(@"SELECT CONCAT(
                k.CONSTRAINT_NAME, '|', k.COLUMN_NAME, '|', k.REFERENCED_TABLE_NAME, '|', rc.DELETE_RULE)
                FROM information_schema.KEY_COLUMN_USAGE k
                JOIN information_schema.REFERENTIAL_CONSTRAINTS rc
                  ON rc.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND rc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
                 AND rc.TABLE_NAME = k.TABLE_NAME
                WHERE k.TABLE_SCHEMA = DATABASE() AND k.TABLE_NAME = '" + table
                + "' AND k.REFERENCED_TABLE_NAME IS NOT NULL ORDER BY k.CONSTRAINT_NAME, k.COLUMN_NAME")));
        }
        return builder.ToString();
    }

    // بصمةٌ لا تلمسُ عمودَ السرِّ: القيمةُ لا تظهرُ في رسالةِ فشل.
    private static async Task<string> ContentSnapshotAsync(RadioTestDb db)
    {
        var parts = new List<string>();
        foreach (var query in new[]
        {
            "SELECT CONCAT_WS('§', Id, DeviceId, SampledAt, Outcome, IsUp, ErrorKind, DurationMs, Source, SignalDbm, NoiseDbm, SnrDb, Firmware) FROM RadioMetricSamples ORDER BY Id",
            "SELECT CONCAT_WS('§', Id, Name, Metric, Operator, Threshold, ConsecutiveSamples, Severity, Enabled, IsSystem) FROM RadioAlertRules ORDER BY Id",
            "SELECT CONCAT_WS('§', Id, DeviceId, IFNULL(RuleId, 0), RuleName, Kind, Status, ActiveKey, SampleCount, StartedAt, CloseReason) FROM RadioAlerts ORDER BY Id",
            "SELECT CONCAT_WS('§', Id, Vendor, Model, FirmwareVersion, Recommended, Features, Source) FROM RadioFirmwareCapabilities ORDER BY Id"
        })
            parts.Add(string.Join("\n", await db.QueryStringsAsync(query)));

        parts.Add(string.Join("\n", await db.QueryStringsAsync($@"SELECT CONCAT_WS('§', Id, Name, ManagementIp, Status, Lifecycle,
            IFNULL(TelemetryReadAt, '<null>'), IFNULL(FirmwareSeenAt, '<null>'), IFNULL(FirmwareBaseline, '<null>'),
            IFNULL(FirmwareChangedAt, '<null>'), IFNULL(LastUpAt, '<null>'), IFNULL(LastDownAt, '<null>'),
            IFNULL(Availability30d, '<null>'), IFNULL(Outages30d, '<null>'))
            FROM RadioDevices ORDER BY Id")));

        return string.Join("\n--\n", parts);
    }

    private sealed class MySqlFactAttribute : FactAttribute
    {
        public MySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHAMSTC_TEST_MYSQL")))
                Skip = "Set SHAMSTC_TEST_MYSQL to run the isolated MySQL phase-two schema tests.";
        }
    }
}
