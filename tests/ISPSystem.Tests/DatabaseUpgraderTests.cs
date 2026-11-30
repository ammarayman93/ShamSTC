using ISPSystem.Data;
using Xunit;

namespace ISPSystem.Tests;

public class DatabaseUpgraderTests
{
    [Theory]
    [InlineData("CREATE TABLE `Clients` (`Id` int NOT NULL)",
        "CREATE TABLE IF NOT EXISTS `Clients` (`Id` int NOT NULL)")]
    [InlineData(" \r\n create table `Clients` (`Id` int NOT NULL)",
        "create table IF NOT EXISTS `Clients` (`Id` int NOT NULL)")]
    [InlineData("ALTER TABLE `Clients` ADD COLUMN `Name` varchar(128) NULL",
        "ALTER TABLE `Clients` ADD COLUMN `Name` varchar(128) NULL")]
    [InlineData("", "")]
    public void MakeResumable_OnlyRewritesCreateTable(string sql, string expected)
    {
        Assert.Equal(expected, DatabaseUpgrader.MakeResumable(sql));
    }

    [Theory]
    [InlineData("CREATE INDEX `IX_Clients_Phone` ON `Clients` (`Phone`)", true)]
    [InlineData(" \r\n create unique index `UX_Clients_Username` ON `Clients` (`Username`)", true)]
    [InlineData("CREATE TABLE `Clients` (`Id` int NOT NULL)", false)]
    [InlineData("ALTER TABLE `Clients` ADD COLUMN `Name` varchar(128) NULL", false)]
    [InlineData("", false)]
    public void IsCreateIndex_DetectsOnlyIndexCreation(string sql, bool expected)
    {
        Assert.Equal(expected, DatabaseUpgrader.IsCreateIndex(sql));
    }
}
