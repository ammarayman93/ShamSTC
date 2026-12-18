using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ISPSystem.Services;
using Xunit;

namespace ISPSystem.Tests;

/// <summary>
/// حاجزُ الاستعادةِ يسألُ «إلى أيِّ قاعدةٍ يكتبُ هذا الملفُ؟» فإنْ كان الجوابُ قاعدةً أخرى
/// وقفَ قبلَ أن يلمسَ جدولاً. النسخةُ القديمةُ من الحاجزِ كانت تقرأُ رأسَ الملفِ وحدهُ
/// وتتوقّفُ عندَ أولِ مطابقة، فملفٌ يكتبُ USE في وسطِهِ — بعدَ أن اجتازَ الفحصَ — ينقلُ
/// الكتابةَ إلى قاعدةٍ أخرى ويتركَ هذه فارغةً. هذه الإثباتُ تُغلقُ الثغرتينِ معاً: أن يكونَ
/// USE متأخراً، وأن يكونَ في الملفِ أكثرُ من قاعدةٍ واحدة.
/// القياسُ على الدالةِ الحقيقيةِ في Services/BackupService.cs، لا على نصٍّ منسوخٍ هنا.
/// </summary>
public sealed class BackupRestoreGuardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"shamstc_restoreguard_{Guid.NewGuid():N}");

    public BackupRestoreGuardTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* مجلدٌ مؤقت */ }
    }

    private List<string> TargetsOf(string content)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.sql");
        File.WriteAllText(path, content);

        var method = typeof(BackupService).GetMethod(
            "DumpTargetDatabases", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (List<string>)method!.Invoke(null, new object[] { path })!;
    }

    [Fact]
    public void UseAtTheHead_IsNamed()
    {
        OrdinalAssert.Set(TargetsOf("USE `legacy_isp`;\nCREATE TABLE t (a int);\n"), "legacy_isp");
    }

    /// <summary>
    /// هذه هي الثغرةُ بعينِها: الرأسُ نظيفٌ والانتقالُ في العمق. الفحصُ السطحيُّ كان
    /// يقرؤُها نسخةً لقاعدتِها فتُستعادُ فوقَ أخرى.
    /// </summary>
    [Fact]
    public void UseInTheMiddle_IsStillSeen()
    {
        var body = string.Join("\n", Enumerable.Range(0, 400).Select(i => $"-- سطرُ تعليقٍ {i}"));
        var sql = $"-- mysqldump header\n{body}\nDROP TABLE IF EXISTS `x`;\nUSE `sneaky_db`;\nCREATE TABLE y (a int);\n";
        OrdinalAssert.Set(TargetsOf(sql), "sneaky_db");
    }

    [Fact]
    public void EveryDatabaseInTheFile_IsCollectedNotTheFirstOnly()
    {
        var sql = "USE `first_db`;\nCREATE TABLE a(i int);\nUSE `second_db`;\nCREATE DATABASE IF NOT EXISTS `third_db`;\n";
        OrdinalAssert.Set(TargetsOf(sql), "first_db", "second_db", "third_db");
    }

    [Fact]
    public void BareUseWithoutBackticks_IsSeen()
    {
        OrdinalAssert.Set(TargetsOf("USE plaindb;\n"), "plaindb");
    }

    /// <summary>
    /// نسخةُ المنتجِ لا تحملُ USE إطلاقاً (mysqldump بغيرِ --databases)، فالفحصُ يجبُ أن
    /// يُرجِعَ لا شيءَ عليها لا أن يخترعَ قاعدةً من نصِّ الجداولِ أو من قيمِ الإدراج.
    /// أسطرُ INSERT تحملُ كلمة USE داخلَ نصٍّ مقصوصٍ: إنْ قرأَها الفحصُ استهدفَ كلَّ نسخةٍ
    /// سليمةٍ بالرفضِ، وهو أسوأُ من العمى.
    /// </summary>
    [Fact]
    public void ProductShapedDumpWithNoUse_YieldsNothing()
    {
        var sql = string.Join("\n", new[]
        {
            "-- MySQL dump 10.13  Distrib 8.0.45",
            "-- Host: localhost    Database: isp_system",
            "DROP TABLE IF EXISTS `clients`;",
            "CREATE TABLE `clients` (`id` int, `note` text);",
            "INSERT INTO `clients` VALUES (1,'استعادة USE `victim` لا تنفع'),(2,'CREATE DATABASE x');",
            "DROP VIEW IF EXISTS `v`;",
        });
        Assert.Empty(TargetsOf(sql));
    }

    /// <summary>
    /// قاعدةُ الحاليةُ وحدها في الملفِ = لا ممنوع. الحاجزُ في RestoreBackupAsync يسقطُ
    /// المطابقاتِ اسميّاً، فالحكمُ هنا على نفسِ القائمةِ لا على نسخةٍ منها.
    /// </summary>
    [Fact]
    public void OnlyTheCurrentDatabase_IsNotForeign()
    {
        var found = TargetsOf("USE `isp_system`;\nCREATE TABLE a(i int);\nUSE `isp_system`;\n");
        var foreign = found.Where(d => !string.Equals(d, "isp_system", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Empty(foreign);
        Assert.Single(found);
    }

    [Fact]
    public void MixedCurrentAndForeign_StillNamesTheForeignOne()
    {
        var found = TargetsOf("USE `isp_system`;\nCREATE TABLE a(i int);\nUSE `other_tenant`;\n");
        var foreign = found.Where(d => !string.Equals(d, "isp_system", StringComparison.OrdinalIgnoreCase)).ToList();
        OrdinalAssert.Set(foreign, "other_tenant");
    }
}

/// <summary>
/// مجموعةُ أسماءٍ تُقارنُ ترتيبياً بعددٍ لا يعتمدُ على الترتيب: رسالةُ الفشلِ تحملُ
/// القائمةَ كاملةً لأنَّ التشخيصَ الأعمى كلّفَ ساعاتٍ في ملفاتٍ عربية.
/// </summary>
internal static class OrdinalAssert
{
    internal static void Set(IEnumerable<string> actual, params string[] expected)
    {
        var a = actual.ToList();
        Assert.True(expected.All(e => a.Contains(e, StringComparer.Ordinal)) && a.Count == expected.Length,
            "expected set (ordinal): [" + string.Join(", ", expected) + "] actual: [" + string.Join(", ", a) + "]");
    }
}
