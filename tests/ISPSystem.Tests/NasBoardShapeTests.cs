using System.Collections.Generic;
using System.Linq;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// زرُّ «تسجيل في nas» يكتبُ في قاعدة RADIUS ولا يقرأُ منها، فلا يعرفُ المشغّلُ هل
/// السطرُ كُتبَ فعلاً، ولا أيُّ راوترٍ بقيَ خارجَ الجدول، ولا إن كانَ السرُّ المكتوبُ
/// هو سرُّ الجهازِ أم السرَّ العامَّ. اللوحةُ تُجمّعُ الجدولَ مع البطاقاتِ على nasname،
/// والفرقُ بينَ «لا سطرَ» و«لم تُقرأْ» هو الدليلُ كلُّهُ — لأنَّ فراغاً كاذباً أقنعَ
/// مرّةً أنَ التسجيلَ نجحَ ولم ينجح.
/// </summary>
public sealed class NasBoardShapeTests
{
    private static RadiusNasRegistry.NasEntry Row(int id, string nasname, int secretLength,
        bool equalsGlobal, string? shortName = null, string type = "mikrotik")
        => new RadiusNasRegistry.NasEntry
        {
            Id = id,
            NasName = nasname,
            ShortName = shortName ?? string.Empty,
            Type = type,
            SecretLength = secretLength,
            SecretEqualsGlobal = equalsGlobal
        };

    private static MikroTikDevice Card(int id, string name, string ip, string vpn = "")
        => new MikroTikDevice { Id = id, Name = name, Region = "حمص", IpAddress = ip, VpnIp = vpn };

    [Fact]
    public void UnreadableTableYieldsNoRowsAtAll()
    {
        // null هي «لم تُقرأ»: عرضُ البطاقاتِ حينها كـ «غيرِ مسجَّلة» اتهامٌ باطلٌ للكتابةِ الناجحة.
        var rows = MikroTikDeviceService.ShapeNasBoard(null, new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });
        Assert.Empty(rows);
    }

    [Fact]
    public void NasRowJoinsItsCardOnTheAddressItWasWrittenWith()
    {
        // الكتابةُ تُفضّلُ VpnIp على IpAddress، فالمطابقةُ بالفضولِ نفسهِ لا ادّعاءً.
        var entries = new List<RadiusNasRegistry.NasEntry> { Row(7, "10.77.60.15", 24, false) };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries,
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1", "10.77.60.15") });

        var row = Assert.Single(rows);
        Assert.Equal(1, row.DeviceId);
        Assert.Equal("HAM", row.Name);
        Assert.True(row.Registered);
        Assert.False(row.Orphan);
        Assert.Equal("جهاز", row.SecretFrom);
        Assert.Equal(24, row.SecretLength);
    }

    [Fact]
    public void SecretSourceIsNamedButItsValueNeverIs()
    {
        var entries = new List<RadiusNasRegistry.NasEntry>
        {
            Row(1, "10.0.0.1", 0, false),
            Row(2, "10.0.0.2", 24, true),
            Row(3, "10.0.0.3", 24, false),
        };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries, new List<MikroTikDevice>());

        Assert.Equal(new[] { "بلا سرّ", "عام", "جهاز" }, rows.Select(r => r.SecretFrom));
        // لا خانةَ في السطرِ تحملُ نصَّ السرِّ أصلاً: المصدرُ والطولُ هما كلُّ ما يُعرض.
        Assert.Null(typeof(MikroTikDeviceService.NasBoardRow).GetProperty("Secret"));
    }

    [Fact]
    public void CardMissingFromTheTableIsReportedAsUnregistered()
    {
        var entries = new List<RadiusNasRegistry.NasEntry> { Row(1, "13.1.1.1", 20, true) };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries, new List<MikroTikDevice>
        {
            Card(1, "HAM", "13.1.1.1"),
            Card(2, "VPS", "179.67.210.56"),
            new MikroTikDevice { Id = 3, Name = "بلا عنوان" },
        });

        var ham = rows.Single(r => r.DeviceId == 1);
        Assert.True(ham.Registered);

        var vps = rows.Single(r => r.DeviceId == 2);
        Assert.False(vps.Registered);
        Assert.Equal("179.67.210.56", vps.Host);
        Assert.Null(vps.SecretFrom);

        // بطاقةٌ بلا عنوانِ وصولٍ لا سطرَ يُكتبُ لها، فتظهرُ وحدها لا متهِمةً أحداً.
        var blank = rows.Single(r => r.DeviceId == 3);
        Assert.False(blank.Registered);
        Assert.Null(blank.Host);
    }

    [Fact]
    public void NasRowWithoutACardIsAnOrphanNotAMissingServer()
    {
        var entries = new List<RadiusNasRegistry.NasEntry>
        {
            Row(9, "192.168.9.9", 16, false, "راوترٌ قديم"),
        };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries, new List<MikroTikDevice>
        {
            Card(1, "HAM", "13.1.1.1"),
        });

        var orphan = rows.Single(r => r.Orphan);
        Assert.Null(orphan.DeviceId);
        Assert.True(orphan.Registered);
        Assert.Equal("راوترٌ قديم", orphan.Name); // shortname يبقى اسمهُ الوحيدَ المقروء
        Assert.Equal("HAM", rows.Single(r => r.DeviceId == 1).Name);
    }

    [Fact]
    public void TwoCardsOnTheSameAddressShareOneNasRow()
    {
        // عنوانٌ في الجدول سطرُهُ واحدٌ مهما تكاثرتِ البطاقاتُ عليهِ: عدَّ الثانيةِ
        // غيرَ مسجَّلةٍ كذبٌ يوجّهُ التصليحَ للغلطِ نفسِه.
        var entries = new List<RadiusNasRegistry.NasEntry> { Row(1, "13.1.1.1", 24, true) };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries, new List<MikroTikDevice>
        {
            Card(1, "HAM", "13.1.1.1"),
            Card(2, "HAM نسخة", "13.1.1.1"),
        });

        var row = Assert.Single(rows);
        Assert.True(row.Registered);
        Assert.Equal(1, row.DeviceId);
    }

    [Fact]
    public void EmptyTableWithNoCardsIsAnEmptyBoard()
    {
        Assert.Empty(MikroTikDeviceService.ShapeNasBoard(
            new List<RadiusNasRegistry.NasEntry>(), new List<MikroTikDevice>()));
    }

    [Fact]
    public void MatchingIgnoresLetterCaseAndSurroundingSpaces()
    {
        var entries = new List<RadiusNasRegistry.NasEntry>
        {
            Row(1, " 10.77.60.15 ", 24, false),
            Row(2, "BRAS-01.sham.net", 24, false),
        };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries, new List<MikroTikDevice>
        {
            Card(4, "HAM", "", "10.77.60.15"),
            Card(5, "BRAS", "bras-01.sham.net"),
        });

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.Registered));
        Assert.DoesNotContain(rows, r => r.Orphan);
        Assert.Equal(new int?[] { 4, 5 }, rows.Select(r => r.DeviceId));
        Assert.Equal("10.77.60.15", rows[0].Host); // المسافةُ الزائدةُ ليست عنواناً آخر
    }

    // ===== عمودُ العملاءِ في جدولِ السيرفرات =====

    [Fact]
    public void ClientsAreNotCountedUnlessSomebodyCountedThem()
    {
        // «—» في الشاشةِ تعني لم نعدَّ. لو خرجَ الصفْرُ مكانَها قرأَ المشغّلُ سيرفرًا
        // عامراً فارغاً، وهو قرارٌ لا تملكُهُ ردٌّ لم يسألْ عن العملاء.
        var list = ISPSystem.DTOs.MikroTikDeviceResponse
            .FromMany(new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });

        Assert.Null(Assert.Single(list).ClientsCount);
    }

    [Fact]
    public void AServerWithoutClientsInACompletedCountSaysZero()
    {
        // الفرقُ بينَ السطرينِ هو الفرقُ بينَ «لم نُمرِّرِ الأعدادَ» و«مرّرناها فلم يوجد».
        var counts = new Dictionary<int, int> { [2] = 7 };
        var list = ISPSystem.DTOs.MikroTikDeviceResponse.FromMany(
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1"), Card(2, "BRAS", "10.0.0.2") },
            counts);

        Assert.Equal(0, list.Single(d => d.Id == 1).ClientsCount);
        Assert.Equal(7, list.Single(d => d.Id == 2).ClientsCount);
    }

    // ===== معرّفُ السطرِ وحكمُ clients.conf =====

    [Fact]
    public void RegisteredRowCarriesTheNasIdThePanelEditsBy()
    {
        // التعديلُ والحذفُ يمسّانِ سطراً واحداً بمعرّفِه، لا عنواناً يشاركُه غيرُه:
        // بلا nasId لا تعرفُ اللوحةُ أيَّ سطرٍ ستكتبُ فيه.
        var entries = new List<RadiusNasRegistry.NasEntry> { Row(7, "13.1.1.1", 24, true) };
        var rows = MikroTikDeviceService.ShapeNasBoard(entries,
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });

        var row = Assert.Single(rows);
        Assert.Equal(7, row.NasId);
        Assert.Equal(1, row.DeviceId);
    }

    [Fact]
    public void CardMissingFromTheTableHasNoNasIdToEdit()
    {
        var rows = MikroTikDeviceService.ShapeNasBoard(new List<RadiusNasRegistry.NasEntry>(),
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });

        var row = Assert.Single(rows);
        Assert.False(row.Registered);
        Assert.Null(row.NasId);
    }

    [Fact]
    public void VerdictOnAWrittenRowTravelsIntoTheBoard()
    {
        // سطرٌ أخضرُ في الجدولِ لا يفتحُ باباً إن لم يكن المضيفُ مسموعاً به: الحكمُ
        // يأتي مع السطرِ من القائمةِ نفسها، لا من لونِ الحالة.
        var entry = Row(1, "13.1.1.1", 24, true);
        entry.AllowedByClientsConf = false;
        var rows = MikroTikDeviceService.ShapeNasBoard(new List<RadiusNasRegistry.NasEntry> { entry },
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });

        var row = Assert.Single(rows);
        Assert.True(row.Registered);
        Assert.Equal((bool?)false, row.AllowedByClientsConf);
    }

    [Fact]
    public void CardOutsideTheTableIsJudgedByTheConfiguredClientList()
    {
        var rows = MikroTikDeviceService.ShapeNasBoard(new List<RadiusNasRegistry.NasEntry>(),
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1"), Card(2, "VPS", "179.67.210.56") },
            host => host == "13.1.1.1");

        Assert.Equal((bool?)true, rows.Single(r => r.DeviceId == 1).AllowedByClientsConf);
        Assert.Equal((bool?)false, rows.Single(r => r.DeviceId == 2).AllowedByClientsConf);
    }

    [Fact]
    public void NoClientListAndNoAddressAreIgnoranceNotDenial()
    {
        // لا قائمةَ مضبوطةٌ عندنا، وبطاقةٌ بلا عنوانِ وصولٍ لا عنوانَ تُسألُ عنه:
        // «ليس في clients.conf» تهمةٌ لم تصدرْ منّا، فالصوابُ «لم نقرأْ».
        var withoutList = MikroTikDeviceService.ShapeNasBoard(new List<RadiusNasRegistry.NasEntry>(),
            new List<MikroTikDevice> { Card(1, "HAM", "13.1.1.1") });
        Assert.Null(Assert.Single(withoutList).AllowedByClientsConf);

        var withoutAddress = MikroTikDeviceService.ShapeNasBoard(new List<RadiusNasRegistry.NasEntry>(),
            new List<MikroTikDevice> { new MikroTikDevice { Id = 3, Name = "بلا عنوان" } },
            host => true);
        Assert.Null(Assert.Single(withoutAddress).AllowedByClientsConf);
    }
}
