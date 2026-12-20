using System;
using ISPSystem.Models;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// اختباراتُ عقدِ القياسِ الخالص: تفسيقُ أرقامِ العلَب ونسخُ الصورةِ على البطاقة.
///
/// لا قاعدةَ هنا ولا جهاز: ما يُختبرُ هو القرارُ الذي اتُّخذ عند القراءة — متى يُكتب
/// الرقمُ ومتى يُتركُ فراغاً. الفارقُ بين «لا دعم» و«صفر» هو الفرق بين برجٍ هادئٍ
/// وبرجٍ لم يُسأل، وهو قرارٌ لا تراه عينا المُجمِّع حين يعمل بل تراهُ حين يخطئ.
/// </summary>
public class RadioTelemetryUnitTests
{
    // ==== عمرُ العلبة: ثلاثُ صيغٍ تُقبل وما عداها يُترك فراغاً ====

    [Theory]
    [InlineData("5w2d04:11:22", 3_211_882L)]      // MikroTik: أسابيعٌ وأيامٌ ثم ساعةٌ ودقيقةٌ وثانية
    [InlineData("3d 2h 14m 18s", 267_258L)]       // أحرفُ وحداتٍ متفرّقة
    [InlineData("5 days, 4:11:22", 447_082L)]     // airOS: أيامٌ بالنصّ ثم وقتٌ بالنقطتين
    [InlineData("05:14:32", 18_872L)]             // وقتٌ بالنقطتين وحده
    [InlineData("12:30", 750L)]                   // دقيقةٌ وثانية
    [InlineData("00:00:45", 45L)]
    [InlineData("12345", 12345L)]                 // عدّادٌ عارٍ: ثوانٍ
    [InlineData("  42  ", 42L)]
    public void UptimeSecondsParsesVendorFormatsIntoSeconds(string raw, long expected)
        => Assert.Equal(expected, RadioMetrics.UptimeSeconds(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-duration")]
    [InlineData("04:11:22.75.9")]                 // خاناتٌ أكثرُ من يومٍ وساعةٍ ودقيقةٍ وثانية
    [InlineData("4000000001")]                    // بعدَ قرنٍ ونصف: ليست ثوانٍ منذ الإقلاع
    [InlineData("-5")]
    [InlineData("ساعة")]
    public void UptimeSecondsLeavesUnknownShapesEmptyInsteadOfGuessing(string raw)
        => Assert.Null(RadioMetrics.UptimeSeconds(raw));

    // ==== عدّاداتُ البايت: وحدتانِ معروفتانِ لا ترجمةٌ للاثنين ====

    [Theory]
    [InlineData("1234567890", 1234567890L)]
    [InlineData("0", 0L)]
    [InlineData("12MB", 12_000_000L)]             // العشريةُ كما يكتبها مصنعٌ
    [InlineData("1.5 GiB", 1_610_612_736L)]       // والمثنّاةُ كما يكتبها آخر
    [InlineData("2 KB", 2000L)]
    [InlineData("99b", 99L)]
    public void BytesAcceptsDecimalAndBinaryUnitsOnly(string raw, long expected)
        => Assert.Equal(expected, RadioMetrics.Bytes(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12X")]                           // وحدةٌ مجهولةٌ تُترك، لا تُرجَّح على واحدة
    [InlineData("-5")]
    [InlineData("abc")]
    public void BytesRefusesUnitsItCannotProve(string raw)
        => Assert.Null(RadioMetrics.Bytes(raw));

    [Theory]
    [InlineData("45", 45.0)]
    [InlineData("45%", 45.0)]
    [InlineData("45.678", 45.68)]
    [InlineData("0", 0.0)]
    [InlineData("100", 100.0)]
    public void PercentAcceptsOnlyRealRatios(string raw, double expected)
        => Assert.Equal(expected, RadioMetrics.Percent(raw)!.Value, 2);

    [Theory]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("نص")]
    public void PercentRefusesAnythingThatIsNotARatio(string raw)
        => Assert.Null(RadioMetrics.Percent(raw));

    [Theory]
    [InlineData("-72 dBm", -72.0)]
    [InlineData("-95.4", -95.4)]
    [InlineData("18", 18.0)]
    public void DbmKeepsWhatIsPhysicallyPossibleOnAir(string raw, double expected)
        => Assert.Equal(expected, RadioMetrics.Dbm(raw)!.Value, 1);

    [Theory]
    [InlineData("-130")]                           // أقلُّ من أرضيةِ الكون: ليس ديسيبلًا
    [InlineData("700")]
    [InlineData("")]
    [InlineData(null)]
    public void DbmRefusesNumbersNoRadioEmits(string raw)
        => Assert.Null(RadioMetrics.Dbm(raw));

    // ==== النسبةُ من الإشارة والضجيج: تُؤخذ من الجهاز فإن لم يقدّمها تُحسب، بشروط ====

    [Fact]
    public void SnrIsComputedFromSignalAndNoiseWhenDeviceStaysSilent()
    {
        var s = new RadioSettings { SignalDbm = -50, NoiseDbm = -80 };
        s.DeriveSnr();
        Assert.Equal(30, s.SnrDb);
    }

    [Fact]
    public void DeviceReportedSnrWinsOverArithmeticOne()
    {
        var s = new RadioSettings { SignalDbm = -50, NoiseDbm = -80, SnrDb = 27.5 };
        s.DeriveSnr();
        Assert.Equal(27.5, s.SnrDb);
    }

    [Theory]
    [InlineData(-90d, -50d)]     // «الضجيجُ» أعلى من الإشارة: ليس أرضيةَ ضجيجٍ بل عتبةُ سكوت
    [InlineData(-80d, 30d)]      // ضجيجٌ موجبٌ = خطأُ قراءة، ولا تُبنى عليه صيغة
    [InlineData(null, -80d)]
    [InlineData(-50d, null)]
    public void SnrStaysEmptyWhenInputsCannotBeTrusteds(double? signal, double? noise)
    {
        var s = new RadioSettings { SignalDbm = signal, NoiseDbm = noise };
        s.DeriveSnr();
        Assert.Null(s.SnrDb);
    }

    [Fact]
    public void CloneCarriesEveryTelemetryField()
    {
        var s = new RadioSettings
        {
            SignalDbm = -61, NoiseDbm = -92, SnrDb = 31, UptimeSeconds = 987_654L,
            CpuLoadPercent = 12, MemoryUsedPercent = 44,
            TrafficInBytes = 1_000_000L, TrafficOutBytes = 2_000_000L,
            Firmware = "v7.14", Ssid = "sham", TxPowerDbm = 20
        };

        var c = s.Clone();

        Assert.Equal(s.NoiseDbm, c.NoiseDbm);
        Assert.Equal(s.SnrDb, c.SnrDb);
        Assert.Equal(s.UptimeSeconds, c.UptimeSeconds);
        Assert.Equal(s.CpuLoadPercent, c.CpuLoadPercent);
        Assert.Equal(s.MemoryUsedPercent, c.MemoryUsedPercent);
        Assert.Equal(s.TrafficInBytes, c.TrafficInBytes);
        Assert.Equal(s.TrafficOutBytes, c.TrafficOutBytes);
        Assert.Equal(s.SignalDbm, c.SignalDbm);
        Assert.Equal(s.Firmware, c.Firmware);

        s.TrafficInBytes = 5L;
        Assert.Equal(1_000_000L, c.TrafficInBytes);
    }

    [Fact]
    public void TelemetryFieldsAreNeverWritableSoApplyGuardStaysClosed()
        => Assert.False(new RadioSettings
        {
            NoiseDbm = -90, SnrDb = 30, UptimeSeconds = 10, CpuLoadPercent = 5,
            MemoryUsedPercent = 5, TrafficInBytes = 1, TrafficOutBytes = 1, SignalDbm = -50
        }.HasWritable());

    // ==== البطاقةُ مرآةُ آخرِ قراءة: تُكتبُ القياساتُ وتُؤرَّخُ أو تُتركُ جهلاً ====

    private static readonly DateTime Now = new(2026, 12, 16, 9, 30, 0);

    [Fact]
    public void SnapshotWritesEveryMeasurementAndStampsTelemetry()
    {
        var d = new RadioDevice { Id = 7, Name = "برجٌ", Status = "Unknown" };
        var s = new RadioSettings
        {
            RadioEnabled = true, FrequencyMHz = 5745, ChannelWidthMHz = 40, TxPowerDbm = 22,
            Ssid = "sham-back", Mode = "PtP", Firmware = "v8.1.1", Model = "Rocket",
            SignalDbm = -58, TxRateMbps = 300.5, RxRateMbps = 288.1, ConnectedClients = 3,
            NoiseDbm = -96, SnrDb = 38, UptimeSeconds = 4_000_000L,
            CpuLoadPercent = 9.5, MemoryUsedPercent = 61.25,
            TrafficInBytes = 70_000_000L, TrafficOutBytes = 80_000_000L
        };

        RadioControlService.Snapshot(d, s, Now);

        Assert.Equal("Online", d.Status);
        Assert.Equal(Now, d.ConfigReadAt);
        Assert.Equal(Now, d.TelemetryReadAt);
        Assert.Equal(-96, d.NoiseDbm);
        Assert.Equal(38, d.SnrDb);
        Assert.Equal(4_000_000L, d.UptimeSeconds);
        Assert.Equal(9.5, d.CpuLoadPercent);
        Assert.Equal(61.25, d.MemoryUsedPercent);
        Assert.Equal(70_000_000L, d.TrafficInBytes);
        Assert.Equal(80_000_000L, d.TrafficOutBytes);
        Assert.Equal("v8.1.1", d.Firmware);
        Assert.Equal(Now, d.FirmwareSeenAt);
        Assert.Null(d.FirmwareChangedAt);
    }

    [Fact]
    public void SnapshotOfConfigOnlyReadLeavesTelemetryUntouchedButUnstamped()
    {
        var d = new RadioDevice
        {
            NoiseDbm = -90, SnrDb = 33, UptimeSeconds = 1000L, CpuLoadPercent = 7,
            MemoryUsedPercent = 40, TrafficInBytes = 11L, TrafficOutBytes = 22L,
            TelemetryReadAt = Now.AddHours(-3)
        };

        RadioControlService.Snapshot(d, new RadioSettings { FrequencyMHz = 5180 }, Now);

        // القراءةُ التي لا تسألُ عن القياس تملؤها فراغاً على البطاقة…
        Assert.Null(d.NoiseDbm);
        Assert.Null(d.UptimeSeconds);
        // …لكنها لا تدّعي أن القياسَ جرى الآن: وسمُ القياسِ يبقى على عهدِه السابق.
        Assert.Equal(Now.AddHours(-3), d.TelemetryReadAt);
        Assert.Equal(Now, d.ConfigReadAt);
    }

    [Fact]
    public void FirmwareChangeIsStampedOnlyWhenTheCardAlreadyHadAVersion()
    {
        var first = new RadioDevice { Name = "بطاقةٌ جديدة" };
        RadioControlService.Snapshot(first, new RadioSettings { Firmware = "5.6.4" }, Now);

        Assert.Equal("5.6.4", first.Firmware);
        Assert.Equal(Now, first.FirmwareSeenAt);
        Assert.Null(first.FirmwareChangedAt);      // أولُ قراءةٍ ليست ترقيةً ولا انتكاسة

        var moved = new RadioDevice { Firmware = "5.6.4", FirmwareSeenAt = Now.AddMinutes(-5) };
        RadioControlService.Snapshot(moved, new RadioSettings { Firmware = "6.0.1" }, Now);

        Assert.Equal("6.0.1", moved.Firmware);
        Assert.Equal(Now, moved.FirmwareSeenAt);
        Assert.Equal(Now, moved.FirmwareChangedAt);
    }

    [Fact]
    public void SilentFirmwareKeepsLastKnownVersionWithoutClaimingFreshness()
    {
        var d = new RadioDevice { Firmware = "5.6.4", FirmwareSeenAt = Now.AddDays(-9) };

        RadioControlService.Snapshot(d, new RadioSettings { SignalDbm = -70, UptimeSeconds = 60L }, Now);

        Assert.Equal("5.6.4", d.Firmware);
        Assert.Equal(Now.AddDays(-9), d.FirmwareSeenAt);
        Assert.Null(d.FirmwareChangedAt);
        Assert.Equal(Now, d.TelemetryReadAt);
    }

    // ==== الجوابُ الذي لهُ عمودٌ في الجرد: يُحفَظُ حين يُجاب، ولا يُمحى حين تُطرَقُ علبةٌ ساكتة ====

    [Fact]
    public void SnapshotPersistsTheAnswersThatHaveColumnsAndKeepsTheRawImageToo()
    {
        var d = new RadioDevice { Name = "برجٌ" };
        var s = new RadioSettings
        {
            Firmware = "v8.1.1",
            Extra =
            {
                ["dialect"] = "api8",
                ["country"] = "SY",
                ["band"] = "5 GHz-L",
                ["routeros"] = "7.15.1",
                ["running"] = "true"
            }
        };

        RadioControlService.Snapshot(d, s, Now);

        Assert.Equal("api8", d.Dialect);
        Assert.Equal("SY", d.ReportedCountry);
        Assert.Equal("5 GHz-L", d.ReportedBand);
        // العمودُ لا يستبدلُ الخبرَ بل يخزِنُهُ: صورةُ القراءةِ ما زالت كاملةً بجوابٍ لا عمودَ له.
        Assert.Equal(5, d.Observed.Count);
        Assert.Equal("7.15.1", d.Observed["routeros"]);
    }

    [Fact]
    public void SilentBoxKeepsStoredAnswersAndItsRawImageDoesNotInheritThem()
    {
        var d = new RadioDevice
        {
            Dialect = "api8", ReportedCountry = "SY", ReportedBand = "5 GHz-L",
            Firmware = "8.7.14", FirmwareSeenAt = Now.AddDays(-4)
        };

        // علبةٌ تجيبُ عن إصدارِ النظامِ وحده: لا يُسألُ عن اللهجةِ في هذه الجولة، فلا تُمسَح.
        RadioControlService.Snapshot(d, new RadioSettings
        {
            Firmware = "8.7.14",
            Extra = { ["routeros"] = "7.15.1" }
        }, Now);

        Assert.Equal("api8", d.Dialect);
        Assert.Equal("SY", d.ReportedCountry);
        Assert.Equal("5 GHz-L", d.ReportedBand);
        // وصورةُ هذه القراءةِ لا صورةُ ما قبلها: لا يحملُ الردُّ لهجةً لم تُجَبِ الآن،
        // فتعرفُ الشاشةُ أن العمودَ إرثٌ لا خبرُ هذه الساعة.
        var carried = Assert.Single(d.Observed);
        Assert.Equal("routeros", carried.Key);
        Assert.Equal("7.15.1", carried.Value);
    }

    [Fact]
    public void BlankAnswerIsNoAnswerAndLeavesTheStoredColumnAlone()
    {
        var d = new RadioDevice { Dialect = "rpc", ReportedCountry = "TR" };

        RadioControlService.Snapshot(d, new RadioSettings
        {
            SignalDbm = -70,
            Extra = { ["dialect"] = "   ", ["country"] = "" }
        }, Now);

        Assert.Equal("rpc", d.Dialect);
        Assert.Equal("TR", d.ReportedCountry);
        // وفراغٌ مُجابٌ عنه ليس جواباً يُعرَض: لا في العمودِ ولا في الصورة.
        Assert.Empty(d.Observed);
    }

    [Theory]
    [InlineData("dialect", "اللهجةُ التي لا نعرفُها لأنَّ علبةً مجنونةً سمّتها كذلك وطالت", 16)]
    [InlineData("country", "جمهوريةٌ عربيةٌ سوريةٌ جديدةٌ باسمٍ طويلٍ جداً يتجاوزُ الستة عشر", 16)]
    [InlineData("band", "5 GHz-Lower-Side-of-the-band-as-this-box-insists-on-naming-it", 24)]
    public void OverLongAnswerIsClippedToItsColumnInsteadOfFailingTheSave(string key, string value, int width)
    {
        var d = new RadioDevice { Name = "برجٌ" };

        // العلبةُ طرفٌ خارجيٌّ يجيبُ بما شاء: جوابٌ أطولُ من عمودِهِ كان سيُبطِلُ حفظَ
        // البطاقةِ كلِّها — القُطيعةُ خسارةُ خانةٍ، والاستثناءُ خسارةُ القراءةِ كلِّها.
        RadioControlService.Snapshot(d, new RadioSettings { Extra = { [key] = value } }, Now);

        var stored = key switch
        {
            "dialect" => d.Dialect,
            "country" => d.ReportedCountry,
            _ => d.ReportedBand
        };
        Assert.Equal(width, stored.Length);
        Assert.Equal(value.Trim().Substring(0, width), stored);
        // والصورةُ الخامُ تبقى كاملةً لا مقطوعة: القطعُ قرارُ العمودِ لا قرارُ الجواب.
        Assert.Equal(value.Trim(), d.Observed[key]);
    }

    // ==== حارسُ الاكتمالِ: لا جوابَ يُرى مرةً ثم يضيع ====

    [Fact]
    public void EveryAnswerTheBoxesGiveHasADurableHomeInTheCard()
    {
        // المشغّلونَ يكتبونَ في Extra خمسةَ مفاتيحَ لا سادسَ لها: dialect وcountry وband
        // من airOS، وband وrouteros وrunning من MikroTik. مفتاحٌ لا خانةَ لهُ في الجردِ
        // يُعرَضُ في ردِّ القراءةِ ثم يُمحى عندَ أولِ بطاقةٍ تُفتحُ من القاعدة — وهذا
        // الحارسُ يُمسَكُ يومَ يُضيفُ مشغّلٌ جديداً جواباً لم ينتبهْ إليهِ أحد.
        var d = new RadioDevice { Name = "برجٌ" };

        RadioControlService.Snapshot(d, new RadioSettings
        {
            Firmware = "7.15.1",
            Extra =
            {
                ["dialect"] = "api8",
                ["country"] = "SY",
                ["band"] = "5 GHz-L",
                ["routeros"] = "7.15.1",
                ["running"] = "true"
            }
        }, Now);

        Assert.Equal("api8", d.Dialect);
        Assert.Equal("SY", d.ReportedCountry);
        Assert.Equal("5 GHz-L", d.ReportedBand);
        Assert.Equal("7.15.1", d.Firmware);
        Assert.True(d.RadioRunning);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("1", true)]
    [InlineData("no", false)]
    public void TheInterfaceAnswerIsStoredAsAStateNotAsItsLetters(string answer, bool expected)
    {
        var d = new RadioDevice { Name = "برجٌ" };

        RadioControlService.Snapshot(d, new RadioSettings { Extra = { ["running"] = answer } }, Now);

        Assert.Equal(expected, d.RadioRunning);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ربما")]
    public void AnUnintelligibleInterfaceAnswerIsSilenceAndDoesNotCallTheInterfaceDead(string answer)
    {
        // «راقدة» خبرٌ يقولُ إنَّ العلبةَ أجابتْ بأنَّ واجهتَها لا تعمل. لو صارَ حرفٌ لا
        // يُفهَمُ — أو فراغٌ — جواباً، أُعلِنَ انقطاعٌ لم يحدثْ في بطاقةٍ حيّة.
        var d = new RadioDevice { Name = "برجٌ", RadioRunning = true };

        RadioControlService.Snapshot(d, new RadioSettings { Extra = { ["running"] = answer } }, Now);

        Assert.True(d.RadioRunning);
    }

    [Fact]
    public void ABoxThatNeverAsksAboutTheInterfaceLeavesItUnknown()
    {
        // مشغّلُ airOS لا يجيبُ عن running أصلاً: بطاقتُهُ تبقى «لم تُجِب» لا «راقدة»،
        // فلا تُبنى عليهِ إنذاراتُ وصلةٍ لم تُطرَق.
        var d = new RadioDevice { Name = "برجٌ", RadioEnabled = true };

        RadioControlService.Snapshot(d, new RadioSettings { RadioEnabled = true, Extra = { ["dialect"] = "api8" } }, Now);

        Assert.Null(d.RadioRunning);
    }

    // ==== علبةُ MikroTik: ما تُجيبُ به في رحلةِ الموردِ لا يُرمى في البحر ====

    [Fact]
    public void TheBoardNameInTheResourceTripAlreadyTakenBecomesTheModel()
    {
        // board-name كان مجلوباً في proplist ثم لا أحدَ يقرؤُه، فبقيَ حقلُ «الموديل»
        // فارغاً في جردِ كلِّ علبةٍ من هذا الطرازِ مع أنَّ جوابَها كان في اليد.
        var s = new RadioSettings();

        RadioRouterOsDriver.FromResource(s, new System.Collections.Generic.Dictionary<string, string>
        {
            ["version"] = "7.15.1",
            ["board-name"] = "RB5009UPr+S5UH",
            ["uptime"] = "5w2d04:11:22",
            ["cpu-load"] = "3"
        });

        Assert.Equal("7.15.1", s.Firmware);
        Assert.Equal("RB5009UPr+S5UH", s.Model);
        Assert.Equal(3_211_882L, s.UptimeSeconds);
        Assert.Equal(3, s.CpuLoadPercent);
    }

    [Fact]
    public void ABoxThatNamesNoBoardLeavesTheModelAloneInsteadOfBlankingIt()
    {
        // الموردُ يُقرأُ للزينة: سَقَطَ أو لم يُجِبْ عن اللوحةِ لا يُمحى ما في البطاقةِ من اسم.
        var s = new RadioSettings { Model = "mANT 19S" };

        RadioRouterOsDriver.FromResource(s, new System.Collections.Generic.Dictionary<string, string>
        {
            ["version"] = "7.15.1"
        });

        Assert.Equal("mANT 19S", s.Model);
    }
}
