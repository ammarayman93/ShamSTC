
/*!40101 SET @OLD_CHARACTER_SET_CLIENT=@@CHARACTER_SET_CLIENT */;
/*!40101 SET @OLD_CHARACTER_SET_RESULTS=@@CHARACTER_SET_RESULTS */;
/*!40101 SET @OLD_COLLATION_CONNECTION=@@COLLATION_CONNECTION */;
/*!50503 SET NAMES utf8mb4 */;
/*!40103 SET @OLD_TIME_ZONE=@@TIME_ZONE */;
/*!40103 SET TIME_ZONE='+00:00' */;
/*!40014 SET @OLD_UNIQUE_CHECKS=@@UNIQUE_CHECKS, UNIQUE_CHECKS=0 */;
/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
/*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO' */;
/*!40111 SET @OLD_SQL_NOTES=@@SQL_NOTES, SQL_NOTES=0 */;
DROP TABLE IF EXISTS `accesspoints`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `accesspoints` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `TowerSiteId` int NOT NULL,
  `Model` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Ssid` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ManagementIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `MacAddress` varchar(30) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_AccessPoints_TowerSiteId` (`TowerSiteId`),
  CONSTRAINT `FK_AccessPoints_TowerSites_TowerSiteId` FOREIGN KEY (`TowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=51 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `accounts`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `accounts` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Type` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ParentId` int DEFAULT NULL,
  `IsPostable` tinyint(1) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `OpeningBalance` decimal(18,2) NOT NULL,
  `CurrentBalance` decimal(18,2) NOT NULL,
  `Level` int NOT NULL,
  `SortOrder` int NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Accounts_Code` (`Code`),
  KEY `IX_Accounts_ParentId` (`ParentId`),
  CONSTRAINT `FK_Accounts_Accounts_ParentId` FOREIGN KEY (`ParentId`) REFERENCES `accounts` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=70 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `activationlinks`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `activationlinks` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `TokenHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `AccountType` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `AccountId` int NOT NULL,
  `Username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Purpose` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `ExpiresAt` datetime(6) NOT NULL,
  `UsedAt` datetime(6) DEFAULT NULL,
  `UsedIp` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RevokedAt` datetime(6) DEFAULT NULL,
  `CreatedById` int DEFAULT NULL,
  `CreatedByName` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_ActivationLinks_TokenHash` (`TokenHash`),
  KEY `IX_ActivationLinks_AccountType_AccountId` (`AccountType`,`AccountId`),
  KEY `IX_ActivationLinks_CreatedAt` (`CreatedAt`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `alertsubscriptions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `alertsubscriptions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `UserId` int NOT NULL,
  `EventType` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TowerSiteId` int NOT NULL,
  `IsEnabled` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_AlertSubscriptions_UserId_EventType_TowerSiteId` (`UserId`,`EventType`,`TowerSiteId`),
  CONSTRAINT `FK_AlertSubscriptions_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `appnotifications`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `appnotifications` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Type` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `UserId` int NOT NULL,
  `Title` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Body` varchar(600) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Severity` varchar(12) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Link` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TowerSiteId` int DEFAULT NULL,
  `TowerName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DeviceType` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DeviceId` int DEFAULT NULL,
  `DeviceName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DedupeKey` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsRead` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `ReadAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_AppNotifications_DedupeKey` (`DedupeKey`),
  KEY `IX_AppNotifications_UserId_IsRead_CreatedAt` (`UserId`,`IsRead`,`CreatedAt`),
  CONSTRAINT `FK_AppNotifications_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `attendancelogs`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `attendancelogs` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `DeviceId` int DEFAULT NULL,
  `EmployeeId` int DEFAULT NULL,
  `Pin` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PunchTime` datetime(6) NOT NULL,
  `PunchType` varchar(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SourceLogId` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsProcessed` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_AttendanceLogs_DeviceId_SourceLogId` (`DeviceId`,`SourceLogId`),
  KEY `IX_AttendanceLogs_EmployeeId` (`EmployeeId`),
  KEY `IX_AttendanceLogs_PunchTime` (`PunchTime`),
  CONSTRAINT `FK_AttendanceLogs_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `employees` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_AttendanceLogs_FingerprintDevices_DeviceId` FOREIGN KEY (`DeviceId`) REFERENCES `fingerprintdevices` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `attendancerecords`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `attendancerecords` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `EmployeeId` int NOT NULL,
  `CheckDate` datetime(6) NOT NULL,
  `FirstCheckIn` datetime(6) DEFAULT NULL,
  `LastCheckOut` datetime(6) DEFAULT NULL,
  `WorkedMinutes` int NOT NULL,
  `LateMinutes` int NOT NULL,
  `EarlyLeaveMinutes` int NOT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Source` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DeviceId` int DEFAULT NULL,
  `LeaveRequestId` int DEFAULT NULL,
  `OvertimeMinutes` int DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_AttendanceRecords_EmployeeId_CheckDate` (`EmployeeId`,`CheckDate`),
  KEY `IX_AttendanceRecords_CheckDate` (`CheckDate`),
  KEY `IX_AttendanceRecords_DeviceId` (`DeviceId`),
  KEY `IX_AttendanceRecords_LeaveRequestId` (`LeaveRequestId`),
  CONSTRAINT `FK_AttendanceRecords_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `employees` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_AttendanceRecords_FingerprintDevices_DeviceId` FOREIGN KEY (`DeviceId`) REFERENCES `fingerprintdevices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_AttendanceRecords_LeaveRequests_LeaveRequestId` FOREIGN KEY (`LeaveRequestId`) REFERENCES `leaverequests` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `auditlogs`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `auditlogs` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Action` varchar(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Entity` varchar(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `EntityId` int NOT NULL,
  `Username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `IPAddress` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `UserId` int DEFAULT NULL,
  `Role` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Endpoint` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Method` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Outcome` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Details` text CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_AuditLogs_Date` (`Date`),
  KEY `IX_AuditLogs_Entity_EntityId` (`Entity`,`EntityId`),
  KEY `IX_AuditLogs_Outcome_Date` (`Outcome`,`Date`),
  KEY `IX_AuditLogs_Username_Date` (`Username`,`Date`)
) ENGINE=InnoDB AUTO_INCREMENT=1210 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `authlockouts`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `authlockouts` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `AccountType` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `FailedAttempts` int NOT NULL,
  `LastFailureAt` datetime(6) DEFAULT NULL,
  `LockedUntil` datetime(6) DEFAULT NULL,
  `LastIp` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `UpdatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_AuthLockouts_AccountType_Username` (`AccountType`,`Username`),
  KEY `IX_AuthLockouts_LockedUntil` (`LockedUntil`)
) ENGINE=InnoDB AUTO_INCREMENT=21 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `branches`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `branches` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `City` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Area` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Address` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Phone` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Manager` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Branches_Code` (`Code`),
  KEY `IX_Branches_City` (`City`)
) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `branchsettlements`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `branchsettlements` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Number` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Kind` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `CustodianUserId` int DEFAULT NULL,
  `FromCashBoxId` int NOT NULL,
  `ToCashBoxId` int NOT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `BalanceBefore` decimal(18,2) NOT NULL,
  `BalanceAfter` decimal(18,2) NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `Method` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UndoneAt` datetime(6) DEFAULT NULL,
  `UndoneBy` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_BranchSettlements_Number` (`Number`),
  KEY `IX_BranchSettlements_BranchId_Status` (`BranchId`,`Status`),
  KEY `IX_BranchSettlements_CustodianUserId_Status` (`CustodianUserId`,`Status`),
  KEY `IX_BranchSettlements_Date` (`Date`),
  KEY `IX_BranchSettlements_FromCashBoxId` (`FromCashBoxId`),
  KEY `IX_BranchSettlements_ToCashBoxId` (`ToCashBoxId`),
  CONSTRAINT `FK_BranchSettlements_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_BranchSettlements_CashBoxes_FromCashBoxId` FOREIGN KEY (`FromCashBoxId`) REFERENCES `cashboxes` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_BranchSettlements_CashBoxes_ToCashBoxId` FOREIGN KEY (`ToCashBoxId`) REFERENCES `cashboxes` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_BranchSettlements_Users_CustodianUserId` FOREIGN KEY (`CustodianUserId`) REFERENCES `users` (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `cashboxentries`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `cashboxentries` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `AccountCode` varchar(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Currency` varchar(5) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ForeignAmount` decimal(18,2) NOT NULL,
  `ExchangeRate` decimal(18,4) NOT NULL,
  `SypAmount` decimal(18,2) NOT NULL,
  `Direction` varchar(5) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Source` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Reference` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_CashBoxEntries_CreatedAt` (`CreatedAt`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `cashboxes`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `cashboxes` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `AccountId` int DEFAULT NULL,
  `Balance` decimal(18,2) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `IsMain` tinyint(1) NOT NULL,
  `BranchId` int DEFAULT NULL,
  `CustodianUserId` int DEFAULT NULL,
  `Currency` varchar(8) NOT NULL DEFAULT 'SYP',
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_CashBoxes_Code` (`Code`),
  KEY `IX_CashBoxes_AccountId` (`AccountId`),
  KEY `IX_CashBoxes_BranchId` (`BranchId`),
  KEY `IX_CashBoxes_CustodianUserId` (`CustodianUserId`),
  CONSTRAINT `FK_CashBoxes_Accounts_AccountId` FOREIGN KEY (`AccountId`) REFERENCES `accounts` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_CashBoxes_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_CashBoxes_Users_CustodianUserId` FOREIGN KEY (`CustodianUserId`) REFERENCES `users` (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=10 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `cashboxtransactions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `cashboxtransactions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `CashBoxId` int NOT NULL,
  `Direction` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Amount` decimal(18,2) NOT NULL,
  `BalanceAfter` decimal(18,2) NOT NULL,
  `AccountId` int DEFAULT NULL,
  `ReferenceType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ReferenceId` int DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `Currency` varchar(8) NOT NULL DEFAULT 'SYP',
  `SourceCurrency` varchar(8) DEFAULT NULL,
  `SourceAmount` decimal(18,2) DEFAULT NULL,
  `ExchangeRate` decimal(18,4) NOT NULL DEFAULT '1.0000',
  `SettlementRate` decimal(18,4) NOT NULL DEFAULT '1.0000',
  `BaseAmount` decimal(18,2) NOT NULL DEFAULT '0.00',
  `ReversesTransactionId` int DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_CashBoxTransactions_Reversal` (`ReversesTransactionId`),
  UNIQUE KEY `IX_CashBoxTransactions_ReversesTransactionId` (`ReversesTransactionId`),
  KEY `IX_CashBoxTransactions_AccountId` (`AccountId`),
  KEY `IX_CashBoxTransactions_CashBoxId` (`CashBoxId`),
  KEY `IX_CashBoxTransactions_CashBoxId_CreatedAt` (`CashBoxId`,`CreatedAt`),
  CONSTRAINT `FK_CashBoxTransactions_Accounts_AccountId` FOREIGN KEY (`AccountId`) REFERENCES `accounts` (`Id`),
  CONSTRAINT `FK_CashBoxTransactions_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=70 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `clientmergeitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `clientmergeitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `MergeId` int NOT NULL,
  `TableName` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `RowId` int NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_ClientMergeItems_MergeId` (`MergeId`),
  CONSTRAINT `FK_ClientMergeItems_ClientMerges_MergeId` FOREIGN KEY (`MergeId`) REFERENCES `clientmerges` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `clientmerges`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `clientmerges` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `WinnerClientId` int NOT NULL,
  `LoserClientId` int NOT NULL,
  `WinnerUsername` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LoserUsername` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LoserStatus` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RowsMoved` int NOT NULL,
  `Forced` tinyint(1) NOT NULL,
  `ForceReason` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PerformedBy` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UndoneAt` datetime(6) DEFAULT NULL,
  `UndoneBy` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_ClientMerges_CreatedAt` (`CreatedAt`),
  KEY `IX_ClientMerges_LoserClientId` (`LoserClientId`),
  KEY `IX_ClientMerges_WinnerClientId` (`WinnerClientId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `clientorderitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `clientorderitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientOrderId` int NOT NULL,
  `ProductId` int DEFAULT NULL,
  `ProductName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Quantity` decimal(18,3) NOT NULL,
  `UnitPrice` decimal(18,2) NOT NULL,
  `LineTotal` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_ClientOrderItems_ClientOrderId` (`ClientOrderId`),
  KEY `IX_ClientOrderItems_ProductId` (`ProductId`),
  CONSTRAINT `FK_ClientOrderItems_ClientOrders_ClientOrderId` FOREIGN KEY (`ClientOrderId`) REFERENCES `clientorders` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_ClientOrderItems_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `clientorders`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `clientorders` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `OrderNumber` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ClientId` int NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SubTotal` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `Notes` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `StaffNotes` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SalesInvoiceId` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `HandledAt` datetime(6) DEFAULT NULL,
  `HandledBy` int DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_ClientOrders_OrderNumber` (`OrderNumber`),
  KEY `IX_ClientOrders_ClientId` (`ClientId`),
  KEY `IX_ClientOrders_HandledBy` (`HandledBy`),
  KEY `IX_ClientOrders_SalesInvoiceId` (`SalesInvoiceId`),
  KEY `IX_ClientOrders_Status_CreatedAt` (`Status`,`CreatedAt`),
  CONSTRAINT `FK_ClientOrders_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_ClientOrders_SalesInvoices_SalesInvoiceId` FOREIGN KEY (`SalesInvoiceId`) REFERENCES `salesinvoices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_ClientOrders_Users_HandledBy` FOREIGN KEY (`HandledBy`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `clients`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `clients` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Username` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Password` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FullName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Phone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Email` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `MacAddress` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IpAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Address` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `NationalId` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `LastLogin` datetime(6) DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `FirstName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `LastName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `DisplayName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Title` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FatherName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `MotherName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Gender` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `BirthDate` datetime(6) DEFAULT NULL,
  `BirthPlace` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `City` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Area` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Street` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Apartment` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ContractNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `PaymentStatus` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `SecondaryPhone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IdFrontImage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IdBackImage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ContractFrontImage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ContractBackImage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `HasFreeSubscription` tinyint(1) NOT NULL,
  `FreeSpeed` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ClientType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Role` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `VerificationStatus` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `VerifiedAt` datetime(6) DEFAULT NULL,
  `VerifiedById` int DEFAULT NULL,
  `VerificationNote` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `MergedIntoId` int DEFAULT NULL,
  `MikroTikServerId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `ResellerId` int DEFAULT NULL,
  `ReceiveType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `DishIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `DistributionPointId` int DEFAULT NULL,
  `BoxNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Clients_MacAddress` (`MacAddress`),
  UNIQUE KEY `IX_Clients_Username` (`Username`),
  KEY `IX_Clients_BranchId` (`BranchId`),
  KEY `IX_Clients_DistributionPointId` (`DistributionPointId`),
  KEY `IX_Clients_MergedIntoId` (`MergedIntoId`),
  KEY `IX_Clients_MikroTikServerId` (`MikroTikServerId`),
  KEY `IX_Clients_ResellerId` (`ResellerId`),
  KEY `IX_Clients_VerificationStatus` (`VerificationStatus`),
  KEY `IX_Clients_VerifiedById` (`VerifiedById`),
  KEY `IX_Clients_Status` (`Status`(32)),
  KEY `IX_Clients_NationalId` (`NationalId`(32)),
  KEY `IX_Clients_Phone` (`Phone`(32)),
  KEY `IX_Clients_ReceiveType` (`ReceiveType`(10)),
  CONSTRAINT `FK_Clients_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Clients_DistributionPoints_DistributionPointId` FOREIGN KEY (`DistributionPointId`) REFERENCES `distributionpoints` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Clients_MikroTikDevices_MikroTikServerId` FOREIGN KEY (`MikroTikServerId`) REFERENCES `mikrotikdevices` (`Id`),
  CONSTRAINT `FK_Clients_Resellers_ResellerId` FOREIGN KEY (`ResellerId`) REFERENCES `resellers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Clients_Users_VerifiedById` FOREIGN KEY (`VerifiedById`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=402 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `departments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `departments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ParentId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `ManagerName` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Description` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Departments_Code` (`Code`),
  KEY `IX_Departments_BranchId` (`BranchId`),
  KEY `IX_Departments_ParentId` (`ParentId`),
  CONSTRAINT `FK_Departments_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Departments_Departments_ParentId` FOREIGN KEY (`ParentId`) REFERENCES `departments` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `devices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `devices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `MacAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IpAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_Devices_ClientId` (`ClientId`),
  CONSTRAINT `FK_Devices_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `discoveryownerships`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `discoveryownerships` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Kind` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Identity` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `TargetId` int DEFAULT NULL,
  `TargetIsTo` tinyint(1) NOT NULL,
  `TowerSiteId` int DEFAULT NULL,
  `MacAddress` varchar(17) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ObservedIp` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsManual` tinyint(1) NOT NULL,
  `IsSuppressed` tinyint(1) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_DiscoveryOwnership_Identity` (`Kind`,`Identity`),
  KEY `IX_DiscoveryOwnership_Target` (`Kind`,`TargetId`)
) ENGINE=InnoDB AUTO_INCREMENT=56 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `distributionpoints`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `distributionpoints` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TowerSiteId` int DEFAULT NULL,
  `Region` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `BoxCount` int NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_DistributionPoints_Name` (`Name`),
  KEY `IX_DistributionPoints_TowerSiteId` (`TowerSiteId`),
  CONSTRAINT `FK_DistributionPoints_TowerSites_TowerSiteId` FOREIGN KEY (`TowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `employees`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `employees` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `UserId` int DEFAULT NULL,
  `FullName` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `NationalId` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Phone` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `JobTitle` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Department` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DepartmentId` int DEFAULT NULL,
  `ManagerId` int DEFAULT NULL,
  `AnnualLeaveDays` int NOT NULL,
  `HireDate` datetime(6) NOT NULL,
  `BaseSalary` decimal(18,2) NOT NULL,
  `ShiftId` int DEFAULT NULL,
  `FingerprintPin` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `SalaryCurrency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Employees_UserId` (`UserId`),
  KEY `IX_Employees_DepartmentId` (`DepartmentId`),
  KEY `IX_Employees_ManagerId` (`ManagerId`),
  KEY `IX_Employees_ShiftId` (`ShiftId`),
  CONSTRAINT `FK_Employees_Departments_DepartmentId` FOREIGN KEY (`DepartmentId`) REFERENCES `departments` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Employees_Employees_ManagerId` FOREIGN KEY (`ManagerId`) REFERENCES `employees` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Employees_Shifts_ShiftId` FOREIGN KEY (`ShiftId`) REFERENCES `shifts` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Employees_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `exchangerates`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `exchangerates` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Currency` varchar(5) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Rate` decimal(18,4) NOT NULL,
  `EffectiveDate` datetime(6) NOT NULL,
  `Source` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` varchar(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_ExchangeRates_Currency_EffectiveDate` (`Currency`,`EffectiveDate`),
  KEY `IX_ExchangeRates_EffectiveDate` (`EffectiveDate`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `expenses`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `expenses` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Amount` decimal(18,2) NOT NULL,
  `Reason` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Category` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Date` datetime(6) NOT NULL,
  `ReferenceNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ReceiptImage` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `CashBoxId` int DEFAULT NULL,
  `AccountId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  `ExchangeRate` decimal(18,4) DEFAULT NULL,
  `BaseAmount` decimal(18,2) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Expenses_AccountId` (`AccountId`),
  KEY `IX_Expenses_BranchId` (`BranchId`),
  KEY `IX_Expenses_CashBoxId` (`CashBoxId`),
  CONSTRAINT `FK_Expenses_Accounts_AccountId` FOREIGN KEY (`AccountId`) REFERENCES `accounts` (`Id`),
  CONSTRAINT `FK_Expenses_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_Expenses_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `fingerprintdevices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `fingerprintdevices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Location` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Model` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Protocol` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IpAddress` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Port` int NOT NULL,
  `ApiUsername` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ApiPassword` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SerialNumber` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `IsOnline` tinyint(1) NOT NULL,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `LastError` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `fixedassets`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `fixedassets` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PurchaseCost` decimal(18,2) NOT NULL,
  `PurchaseDate` datetime(6) NOT NULL,
  `CurrentBookValue` decimal(18,2) NOT NULL,
  `DepreciationRate` decimal(9,4) NOT NULL,
  `LastDepreciationDate` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `installationrequests`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `installationrequests` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `RequestNumber` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ClientId` int NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ContactName` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Phone` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Address` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PreferredDate` datetime(6) DEFAULT NULL,
  `ScheduledDate` datetime(6) DEFAULT NULL,
  `Description` varchar(1500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `StaffNotes` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `AssignedTo` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `ClosedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_InstallationRequests_RequestNumber` (`RequestNumber`),
  KEY `IX_InstallationRequests_AssignedTo` (`AssignedTo`),
  KEY `IX_InstallationRequests_ClientId` (`ClientId`),
  KEY `IX_InstallationRequests_Status_CreatedAt` (`Status`,`CreatedAt`),
  CONSTRAINT `FK_InstallationRequests_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_InstallationRequests_Users_AssignedTo` FOREIGN KEY (`AssignedTo`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `invoiceitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `invoiceitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ProductId` int NOT NULL,
  `Quantity` int NOT NULL,
  `Price` decimal(18,2) NOT NULL,
  `InvoiceId` int NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_InvoiceItems_InvoiceId` (`InvoiceId`),
  CONSTRAINT `FK_InvoiceItems_Invoices_InvoiceId` FOREIGN KEY (`InvoiceId`) REFERENCES `invoices` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `invoices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `invoices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `InvoiceNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ClientId` int NOT NULL,
  `SubscriptionId` int DEFAULT NULL,
  `SubTotal` decimal(18,2) NOT NULL,
  `Tax` decimal(18,2) NOT NULL,
  `Discount` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `Date` datetime(6) NOT NULL,
  `DueDate` datetime(6) NOT NULL,
  `IsPaid` tinyint(1) NOT NULL,
  `PaidAt` datetime(6) DEFAULT NULL,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ResellerId` int DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Invoices_ClientId` (`ClientId`),
  KEY `IX_Invoices_ResellerId` (`ResellerId`),
  KEY `IX_Invoices_SubscriptionId` (`SubscriptionId`),
  KEY `IX_Invoices_ClientId_Status` (`ClientId`,`Status`(32)),
  KEY `IX_Invoices_Status_DueDate` (`Status`(32),`DueDate`),
  CONSTRAINT `FK_Invoices_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_Invoices_Resellers_ResellerId` FOREIGN KEY (`ResellerId`) REFERENCES `resellers` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Invoices_Subscriptions_SubscriptionId` FOREIGN KEY (`SubscriptionId`) REFERENCES `subscriptions` (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=230 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `ippools`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `ippools` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Subnet` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Gateway` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Dns1` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Dns2` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `VlanId` int DEFAULT NULL,
  `PoolType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `TowerSiteId` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_IpPools_Name` (`Name`),
  KEY `IX_IpPools_TowerSiteId` (`TowerSiteId`),
  CONSTRAINT `FK_IpPools_TowerSites_TowerSiteId` FOREIGN KEY (`TowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `journalentries`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `journalentries` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ReferenceNumber` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `Description` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_JournalEntries_ReferenceNumber` (`ReferenceNumber`),
  KEY `IX_JournalEntries_Date` (`Date`)
) ENGINE=InnoDB AUTO_INCREMENT=70 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `journalentrylines`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `journalentrylines` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `JournalEntryId` int NOT NULL,
  `AccountId` int NOT NULL,
  `Debit` decimal(18,2) NOT NULL,
  `Credit` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_JournalEntryLines_AccountId` (`AccountId`),
  KEY `IX_JournalEntryLines_JournalEntryId` (`JournalEntryId`),
  CONSTRAINT `FK_JournalEntryLines_Accounts_AccountId` FOREIGN KEY (`AccountId`) REFERENCES `accounts` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_JournalEntryLines_JournalEntries_JournalEntryId` FOREIGN KEY (`JournalEntryId`) REFERENCES `journalentries` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=139 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `leaverequests`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `leaverequests` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `EmployeeId` int NOT NULL,
  `Type` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `StartDate` datetime(6) NOT NULL,
  `EndDate` datetime(6) NOT NULL,
  `Days` decimal(5,2) NOT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Reason` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DecisionNote` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DecidedBy` int DEFAULT NULL,
  `DecidedAt` datetime(6) DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_LeaveRequests_EmployeeId_StartDate` (`EmployeeId`,`StartDate`),
  KEY `IX_LeaveRequests_EmployeeId_Status` (`EmployeeId`,`Status`),
  CONSTRAINT `FK_LeaveRequests_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `employees` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `materialmovements`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `materialmovements` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ProductId` int NOT NULL,
  `WarehouseId` int NOT NULL,
  `Direction` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Quantity` int NOT NULL,
  `BalanceAfter` int NOT NULL,
  `ReferenceType` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ReferenceId` int DEFAULT NULL,
  `UnitCost` decimal(18,2) DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `Notes` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `CostCurrency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_MaterialMovements_ProductId_Date` (`ProductId`,`Date`),
  KEY `IX_MaterialMovements_ReferenceType_ReferenceId` (`ReferenceType`,`ReferenceId`),
  KEY `IX_MaterialMovements_WarehouseId_Date` (`WarehouseId`,`Date`),
  CONSTRAINT `FK_MaterialMovements_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_MaterialMovements_Warehouses_WarehouseId` FOREIGN KEY (`WarehouseId`) REFERENCES `warehouses` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=193 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `materialtransfers`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `materialtransfers` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `FromWarehouseId` int NOT NULL,
  `ToWarehouseId` int NOT NULL,
  `Notes` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UndoneAt` datetime(6) DEFAULT NULL,
  `UndoneBy` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_MaterialTransfers_FromWarehouseId_CreatedAt` (`FromWarehouseId`,`CreatedAt`),
  KEY `IX_MaterialTransfers_Status` (`Status`),
  KEY `IX_MaterialTransfers_ToWarehouseId_CreatedAt` (`ToWarehouseId`,`CreatedAt`),
  CONSTRAINT `FK_MaterialTransfers_Warehouses_FromWarehouseId` FOREIGN KEY (`FromWarehouseId`) REFERENCES `warehouses` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_MaterialTransfers_Warehouses_ToWarehouseId` FOREIGN KEY (`ToWarehouseId`) REFERENCES `warehouses` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `mikrotikdevices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `mikrotikdevices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Region` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IpAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `PublicIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `VpnIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ConnectionType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Username` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Password` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ApiPort` int NOT NULL,
  `RadiusSecret` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsEnabled` tinyint(1) NOT NULL,
  `IsOnline` tinyint(1) NOT NULL,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `LastCheckedAt` datetime(6) DEFAULT NULL,
  `LastError` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `RouterIdentity` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `RouterOsVersion` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Location` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `ServerMode` varchar(16) DEFAULT 'PPPoE',
  PRIMARY KEY (`Id`),
  KEY `IX_MikroTikDevices_Region` (`Region`(64))
) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `mikrotikdiscovereddevices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `mikrotikdiscovereddevices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Address` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ApiPort` int NOT NULL,
  `MacAddress` varchar(23) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Identity` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Model` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Version` varchar(48) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Source` varchar(12) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ViaDeviceId` int DEFAULT NULL,
  `ViaDeviceName` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ViaInterface` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(12) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DeviceId` int DEFAULT NULL,
  `FirstSeenAt` datetime(6) NOT NULL,
  `LastSeenAt` datetime(6) NOT NULL,
  `SeenCount` int NOT NULL,
  `Notes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_MikroTikDiscovered_Address_Port_Mac` (`Address`,`ApiPort`,`MacAddress`),
  KEY `IX_MikroTikDiscovered_Status_LastSeen` (`Status`,`LastSeenAt`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `mikrotikprovisionprofiles`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `mikrotikprovisionprofiles` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Description` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Commands` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsDefault` tinyint(1) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `LastAppliedAt` datetime(6) DEFAULT NULL,
  `LastAppliedBy` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `nas`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `nas` (
  `id` int NOT NULL AUTO_INCREMENT,
  `nasname` varchar(128) NOT NULL,
  `shortname` varchar(32) DEFAULT NULL,
  `type` varchar(30) DEFAULT 'other',
  `ports` int DEFAULT NULL,
  `secret` varchar(60) NOT NULL DEFAULT 'secret',
  `server` varchar(64) DEFAULT NULL,
  `community` varchar(50) DEFAULT NULL,
  `description` varchar(200) DEFAULT 'RADIUS Client',
  PRIMARY KEY (`id`),
  KEY `nasname` (`nasname`)
) ENGINE=InnoDB AUTO_INCREMENT=6 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `nasreload`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `nasreload` (
  `nasipaddress` varchar(15) NOT NULL,
  `reloadtime` datetime NOT NULL,
  PRIMARY KEY (`nasipaddress`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `nasrouters`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `nasrouters` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `TowerSiteId` int DEFAULT NULL,
  `MikroTikDeviceId` int DEFAULT NULL,
  `NasIdentifier` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ManagementIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `VpnIp` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RouterOsVersion` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `CpuLoadPercent` double DEFAULT NULL,
  `MemoryUsedPercent` double DEFAULT NULL,
  `UptimeSeconds` bigint DEFAULT NULL,
  `ActiveSessions` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_NasRouters_MikroTikDeviceId` (`MikroTikDeviceId`),
  UNIQUE KEY `IX_NasRouters_NasIdentifier` (`NasIdentifier`),
  UNIQUE KEY `IX_NasRouters_VpnIp` (`VpnIp`),
  KEY `IX_NasRouters_TowerSiteId` (`TowerSiteId`),
  CONSTRAINT `FK_NasRouters_MikroTikDevices_MikroTikDeviceId` FOREIGN KEY (`MikroTikDeviceId`) REFERENCES `mikrotikdevices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_NasRouters_TowerSites_TowerSiteId` FOREIGN KEY (`TowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `outboxmessages`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `outboxmessages` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Kind` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ClientId` int DEFAULT NULL,
  `SubscriptionId` int DEFAULT NULL,
  `ClientName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Phone` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PhoneE164` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Body` varchar(1200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Provider` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(12) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DedupeKey` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Attempts` int NOT NULL,
  `Error` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedByUserId` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `SentAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_OutboxMessages_DedupeKey` (`DedupeKey`),
  KEY `IX_OutboxMessages_ClientId` (`ClientId`),
  KEY `IX_OutboxMessages_CreatedByUserId` (`CreatedByUserId`),
  KEY `IX_OutboxMessages_Kind_CreatedAt` (`Kind`,`CreatedAt`),
  KEY `IX_OutboxMessages_Status_CreatedAt` (`Status`,`CreatedAt`),
  KEY `IX_OutboxMessages_SubscriptionId` (`SubscriptionId`),
  CONSTRAINT `FK_OutboxMessages_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_OutboxMessages_Subscriptions_SubscriptionId` FOREIGN KEY (`SubscriptionId`) REFERENCES `subscriptions` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_OutboxMessages_Users_CreatedByUserId` FOREIGN KEY (`CreatedByUserId`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=100 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `payments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `SubscriptionId` int DEFAULT NULL,
  `InvoiceId` int DEFAULT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Date` datetime(6) NOT NULL,
  `PaymentMethod` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ReferenceNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CashBoxId` int DEFAULT NULL,
  `SettlementCurrency` varchar(8) DEFAULT NULL,
  `SettlementRate` decimal(18,4) DEFAULT NULL,
  `SettlementAmount` decimal(18,2) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_Payments_InvoiceId` (`InvoiceId`),
  KEY `IX_Payments_CashBoxId` (`CashBoxId`),
  KEY `IX_Payments_ClientId` (`ClientId`),
  KEY `IX_Payments_SubscriptionId` (`SubscriptionId`),
  CONSTRAINT `FK_Payments_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`),
  CONSTRAINT `FK_Payments_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_Payments_Invoices_InvoiceId` FOREIGN KEY (`InvoiceId`) REFERENCES `invoices` (`Id`),
  CONSTRAINT `FK_Payments_Subscriptions_SubscriptionId` FOREIGN KEY (`SubscriptionId`) REFERENCES `subscriptions` (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=80 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `payrollitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payrollitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `PayrollRunId` int NOT NULL,
  `EmployeeId` int NOT NULL,
  `BaseSalary` decimal(18,2) NOT NULL,
  `Additions` decimal(18,2) NOT NULL,
  `Deductions` decimal(18,2) NOT NULL,
  `Net` decimal(18,2) NOT NULL,
  `PresentDays` int NOT NULL,
  `AbsentDays` int NOT NULL,
  `LateMinutes` int NOT NULL,
  `OvertimeMinutes` int NOT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_PayrollItems_PayrollRunId_EmployeeId` (`PayrollRunId`,`EmployeeId`),
  KEY `IX_PayrollItems_EmployeeId` (`EmployeeId`),
  CONSTRAINT `FK_PayrollItems_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `employees` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_PayrollItems_PayrollRuns_PayrollRunId` FOREIGN KEY (`PayrollRunId`) REFERENCES `payrollruns` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `payrollruns`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `payrollruns` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Year` int NOT NULL,
  `Month` int NOT NULL,
  `Status` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `EmployeeCount` int NOT NULL,
  `BaseTotal` decimal(18,2) NOT NULL,
  `AdditionsTotal` decimal(18,2) NOT NULL,
  `DeductionsTotal` decimal(18,2) NOT NULL,
  `NetTotal` decimal(18,2) NOT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `PaidBy` int DEFAULT NULL,
  `CashBoxId` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `ApprovedAt` datetime(6) DEFAULT NULL,
  `PaidAt` datetime(6) DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  `ExchangeRate` decimal(18,4) DEFAULT NULL,
  `NetBase` decimal(18,2) NOT NULL DEFAULT '0.00',
  `SettlementCurrency` varchar(8) DEFAULT NULL,
  `SettlementRate` decimal(18,4) DEFAULT NULL,
  `SettlementAmount` decimal(18,2) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_PayrollRuns_Year_Month` (`Year`,`Month`),
  KEY `IX_PayrollRuns_CashBoxId` (`CashBoxId`),
  CONSTRAINT `FK_PayrollRuns_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `permissions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `permissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Group` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Description` varchar(250) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SortOrder` int NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Permissions_Code` (`Code`)
) ENGINE=InnoDB AUTO_INCREMENT=80 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `plans`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `plans` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Speed` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Price` decimal(18,2) NOT NULL,
  `DurationDays` int NOT NULL,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsActive` tinyint(1) NOT NULL,
  `SortOrder` int NOT NULL,
  `QuotaGB` int DEFAULT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=25 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `products`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `products` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Unit` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Category` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ModelNumber` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SerialNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Barcode` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CostPrice` decimal(18,2) NOT NULL,
  `SellPrice` decimal(18,2) NOT NULL,
  `Quantity` int NOT NULL,
  `MinStockAlert` int DEFAULT NULL,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Image` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `InventoryAccountId` int DEFAULT NULL,
  `CostAccountId` int DEFAULT NULL,
  `RevenueAccountId` int DEFAULT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  `PriceCurrency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Products_Code` (`Code`),
  KEY `IX_Products_CostAccountId` (`CostAccountId`),
  KEY `IX_Products_InventoryAccountId` (`InventoryAccountId`),
  KEY `IX_Products_ModelNumber` (`ModelNumber`),
  KEY `IX_Products_RevenueAccountId` (`RevenueAccountId`),
  KEY `IX_Products_Barcode` (`Barcode`(64)),
  CONSTRAINT `FK_Products_Accounts_CostAccountId` FOREIGN KEY (`CostAccountId`) REFERENCES `accounts` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Products_Accounts_InventoryAccountId` FOREIGN KEY (`InventoryAccountId`) REFERENCES `accounts` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Products_Accounts_RevenueAccountId` FOREIGN KEY (`RevenueAccountId`) REFERENCES `accounts` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=205 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `productstocks`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `productstocks` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ProductId` int NOT NULL,
  `WarehouseId` int NOT NULL,
  `Quantity` int NOT NULL,
  `UpdatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_ProductStocks_ProductId_WarehouseId` (`ProductId`,`WarehouseId`),
  KEY `IX_ProductStocks_WarehouseId` (`WarehouseId`),
  CONSTRAINT `FK_ProductStocks_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_ProductStocks_Warehouses_WarehouseId` FOREIGN KEY (`WarehouseId`) REFERENCES `warehouses` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB AUTO_INCREMENT=193 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `ptplinks`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `ptplinks` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `FromTowerSiteId` int DEFAULT NULL,
  `ToTowerSiteId` int DEFAULT NULL,
  `FromEndpoint` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ToEndpoint` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsExternalTower` tinyint(1) NOT NULL,
  `FromModel` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromMac` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromSerial` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromPort` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromUsername` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FromPassword` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `FromUnlockKey` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ToModel` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToMac` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToSerial` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToPort` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToUsername` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ToPassword` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ToUnlockKey` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Band` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Frequency` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ChannelWidth` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Modulation` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `DistanceKm` double DEFAULT NULL,
  `CapacityMbps` int DEFAULT NULL,
  `LinkRole` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsBackup` tinyint(1) NOT NULL,
  `Status` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `TxMbps` double DEFAULT NULL,
  `RxMbps` double DEFAULT NULL,
  `UtilizationPercent` double DEFAULT NULL,
  `SignalDbm` double DEFAULT NULL,
  `ErrorSeconds` bigint DEFAULT NULL,
  `LastUpAt` datetime(6) DEFAULT NULL,
  `LastDownAt` datetime(6) DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_PtpLinks_FromTowerSiteId` (`FromTowerSiteId`),
  KEY `IX_PtpLinks_Status_LinkRole` (`Status`,`LinkRole`),
  KEY `IX_PtpLinks_ToTowerSiteId` (`ToTowerSiteId`),
  CONSTRAINT `FK_PtpLinks_TowerSites_FromTowerSiteId` FOREIGN KEY (`FromTowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_PtpLinks_TowerSites_ToTowerSiteId` FOREIGN KEY (`ToTowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `purchaseinvoiceitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `purchaseinvoiceitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `PurchaseInvoiceId` int NOT NULL,
  `ProductId` int NOT NULL,
  `ProductName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ProductCode` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Quantity` decimal(18,3) NOT NULL,
  `UnitCost` decimal(18,2) NOT NULL,
  `LineTotal` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_PurchaseInvoiceItems_ProductId` (`ProductId`),
  KEY `IX_PurchaseInvoiceItems_PurchaseInvoiceId` (`PurchaseInvoiceId`),
  CONSTRAINT `FK_PurchaseInvoiceItems_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_PurchaseInvoiceItems_PurchaseInvoices_PurchaseInvoiceId` FOREIGN KEY (`PurchaseInvoiceId`) REFERENCES `purchaseinvoices` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `purchaseinvoices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `purchaseinvoices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `InvoiceNumber` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SupplierName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `SupplierPhone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Date` datetime(6) NOT NULL,
  `SubTotal` decimal(18,2) NOT NULL,
  `Tax` decimal(18,2) NOT NULL,
  `Discount` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `PaymentStatus` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `PaidAmount` decimal(18,2) NOT NULL,
  `Currency` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ExchangeRate` decimal(18,4) NOT NULL,
  `TotalBase` decimal(18,2) NOT NULL,
  `PaymentChannel` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PaymentReference` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CashBoxId` int DEFAULT NULL,
  `WarehouseId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `SettlementCurrency` varchar(8) DEFAULT NULL,
  `SettlementRate` decimal(18,4) DEFAULT NULL,
  `SettlementAmount` decimal(18,2) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_PurchaseInvoices_InvoiceNumber` (`InvoiceNumber`),
  KEY `IX_PurchaseInvoices_BranchId` (`BranchId`),
  KEY `IX_PurchaseInvoices_CashBoxId` (`CashBoxId`),
  KEY `IX_PurchaseInvoices_WarehouseId` (`WarehouseId`),
  CONSTRAINT `FK_PurchaseInvoices_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_PurchaseInvoices_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`),
  CONSTRAINT `FK_PurchaseInvoices_Warehouses_WarehouseId` FOREIGN KEY (`WarehouseId`) REFERENCES `warehouses` (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `purchases`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `purchases` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ProductId` int NOT NULL,
  `ProductName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ModelNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Quantity` int NOT NULL,
  `CostPerUnit` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `Supplier` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `InvoiceNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Date` datetime(6) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `WarehouseId` int DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Purchases_ProductId` (`ProductId`),
  CONSTRAINT `FK_Purchases_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `quotationitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `quotationitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `QuotationId` int NOT NULL,
  `ProductId` int DEFAULT NULL,
  `ProductName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ProductCode` varchar(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Quantity` decimal(18,3) NOT NULL,
  `UnitPrice` decimal(18,2) NOT NULL,
  `LineTotal` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_QuotationItems_ProductId` (`ProductId`),
  KEY `IX_QuotationItems_QuotationId` (`QuotationId`),
  CONSTRAINT `FK_QuotationItems_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_QuotationItems_Quotations_QuotationId` FOREIGN KEY (`QuotationId`) REFERENCES `quotations` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `quotations`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `quotations` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Number` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ClientId` int DEFAULT NULL,
  `ClientName` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `ValidUntil` datetime(6) DEFAULT NULL,
  `SubTotal` decimal(18,2) NOT NULL,
  `Tax` decimal(18,2) NOT NULL,
  `Discount` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SalesInvoiceId` int DEFAULT NULL,
  `SourceOrderId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `Notes` varchar(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `HandledAt` datetime(6) DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Quotations_Number` (`Number`),
  KEY `IX_Quotations_BranchId` (`BranchId`),
  KEY `IX_Quotations_ClientId` (`ClientId`),
  KEY `IX_Quotations_CreatedBy` (`CreatedBy`),
  KEY `IX_Quotations_SalesInvoiceId` (`SalesInvoiceId`),
  KEY `IX_Quotations_Status_Date` (`Status`,`Date`),
  CONSTRAINT `FK_Quotations_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_Quotations_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_Quotations_SalesInvoices_SalesInvoiceId` FOREIGN KEY (`SalesInvoiceId`) REFERENCES `salesinvoices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_Quotations_Users_CreatedBy` FOREIGN KEY (`CreatedBy`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radacct`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radacct` (
  `radacctid` bigint NOT NULL AUTO_INCREMENT,
  `acctsessionid` varchar(64) NOT NULL DEFAULT '',
  `acctuniqueid` varchar(32) NOT NULL DEFAULT '',
  `username` varchar(64) NOT NULL DEFAULT '',
  `realm` varchar(64) DEFAULT '',
  `nasipaddress` varchar(15) NOT NULL DEFAULT '',
  `nasportid` varchar(32) DEFAULT NULL,
  `nasporttype` varchar(32) DEFAULT NULL,
  `acctstarttime` datetime DEFAULT NULL,
  `acctupdatetime` datetime DEFAULT NULL,
  `acctstoptime` datetime DEFAULT NULL,
  `acctinterval` int DEFAULT NULL,
  `acctsessiontime` int unsigned DEFAULT NULL,
  `acctauthentic` varchar(32) DEFAULT NULL,
  `connectinfo_start` varchar(50) DEFAULT NULL,
  `connectinfo_stop` varchar(50) DEFAULT NULL,
  `acctinputoctets` bigint DEFAULT NULL,
  `acctoutputoctets` bigint DEFAULT NULL,
  `calledstationid` varchar(50) NOT NULL DEFAULT '',
  `callingstationid` varchar(50) NOT NULL DEFAULT '',
  `acctterminatecause` varchar(32) NOT NULL DEFAULT '',
  `servicetype` varchar(32) DEFAULT NULL,
  `framedprotocol` varchar(32) DEFAULT NULL,
  `framedipaddress` varchar(15) NOT NULL DEFAULT '',
  `framedipv6address` varchar(45) NOT NULL DEFAULT '',
  `framedipv6prefix` varchar(45) NOT NULL DEFAULT '',
  `framedinterfaceid` varchar(44) NOT NULL DEFAULT '',
  `delegatedipv6prefix` varchar(45) NOT NULL DEFAULT '',
  PRIMARY KEY (`radacctid`),
  UNIQUE KEY `acctuniqueid` (`acctuniqueid`),
  KEY `username` (`username`),
  KEY `framedipaddress` (`framedipaddress`),
  KEY `acctsessionid` (`acctsessionid`),
  KEY `acctstarttime` (`acctstarttime`),
  KEY `acctstoptime` (`acctstoptime`),
  KEY `nasipaddress` (`nasipaddress`),
  KEY `radacct_username_idx` (`username`(32)),
  KEY `radacct_acctstoptime_idx` (`acctstoptime`),
  KEY `radacct_user_stop_idx` (`username`(32),`acctstoptime`)
) ENGINE=InnoDB AUTO_INCREMENT=15235 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radcheck`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radcheck` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `username` varchar(64) NOT NULL DEFAULT '',
  `attribute` varchar(64) NOT NULL DEFAULT '',
  `op` char(2) NOT NULL DEFAULT ':=',
  `value` varchar(253) NOT NULL DEFAULT '',
  PRIMARY KEY (`id`),
  KEY `username` (`username`(32))
) ENGINE=InnoDB AUTO_INCREMENT=2036 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radgroupcheck`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radgroupcheck` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `groupname` varchar(64) NOT NULL DEFAULT '',
  `attribute` varchar(64) NOT NULL DEFAULT '',
  `op` char(2) NOT NULL DEFAULT ':=',
  `value` varchar(253) NOT NULL DEFAULT '',
  PRIMARY KEY (`id`),
  KEY `groupname` (`groupname`(32))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radgroupreply`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radgroupreply` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `groupname` varchar(64) NOT NULL DEFAULT '',
  `attribute` varchar(64) NOT NULL DEFAULT '',
  `op` char(2) NOT NULL DEFAULT ':=',
  `value` varchar(253) NOT NULL DEFAULT '',
  PRIMARY KEY (`id`),
  KEY `groupname` (`groupname`(32))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radiocommandtemplates`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radiocommandtemplates` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Description` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LoginPath` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LoginBody` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ReadPath` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `WriteVerb` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `WritePath` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `WriteBody` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `EnablePath` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DisablePath` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `FieldMap` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_RadioCommandTemplates_Name` (`Name`)
) ENGINE=InnoDB AUTO_INCREMENT=3 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radiodevices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radiodevices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Vendor` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Role` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Kind` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Model` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SerialNumber` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `MacAddress` varchar(23) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ManagementIp` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Port` int NOT NULL,
  `UseTls` tinyint(1) NOT NULL,
  `Username` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Password` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RadioName` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TemplateId` int DEFAULT NULL,
  `TowerSiteId` int DEFAULT NULL,
  `ClientId` int DEFAULT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `LastError` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `RadioEnabled` tinyint(1) DEFAULT NULL,
  `FrequencyMHz` int DEFAULT NULL,
  `ChannelWidthMHz` int DEFAULT NULL,
  `TxPowerDbm` int DEFAULT NULL,
  `Ssid` varchar(96) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Mode` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Polarity` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `GuardInterval` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Firmware` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SignalDbm` double DEFAULT NULL,
  `TxMbps` double DEFAULT NULL,
  `RxMbps` double DEFAULT NULL,
  `ConnectedClients` int DEFAULT NULL,
  `ConfigReadAt` datetime(6) DEFAULT NULL,
  `Notes` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UpdatedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_RadioDevices_ClientId` (`ClientId`),
  KEY `IX_RadioDevices_ManagementIp` (`ManagementIp`),
  KEY `IX_RadioDevices_Status_Vendor` (`Status`,`Vendor`),
  KEY `IX_RadioDevices_TemplateId` (`TemplateId`),
  KEY `IX_RadioDevices_TowerSiteId` (`TowerSiteId`),
  CONSTRAINT `FK_RadioDevices_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_RadioDevices_RadioCommandTemplates_TemplateId` FOREIGN KEY (`TemplateId`) REFERENCES `radiocommandtemplates` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_RadioDevices_TowerSites_TowerSiteId` FOREIGN KEY (`TowerSiteId`) REFERENCES `towersites` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=15 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radpostauth`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radpostauth` (
  `id` int NOT NULL AUTO_INCREMENT,
  `username` varchar(64) NOT NULL DEFAULT '',
  `pass` varchar(64) NOT NULL DEFAULT '',
  `reply` varchar(32) NOT NULL DEFAULT '',
  `authdate` timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  PRIMARY KEY (`id`),
  KEY `username` (`username`),
  KEY `radpostauth_authdate_idx` (`authdate`)
) ENGINE=InnoDB AUTO_INCREMENT=402920 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radreply`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radreply` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `username` varchar(64) NOT NULL DEFAULT '',
  `attribute` varchar(64) NOT NULL DEFAULT '',
  `op` char(2) NOT NULL DEFAULT ':=',
  `value` varchar(253) NOT NULL DEFAULT '',
  PRIMARY KEY (`id`),
  KEY `username` (`username`(32))
) ENGINE=InnoDB AUTO_INCREMENT=1633 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `radusergroup`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `radusergroup` (
  `id` int unsigned NOT NULL AUTO_INCREMENT,
  `username` varchar(64) NOT NULL DEFAULT '',
  `groupname` varchar(64) NOT NULL DEFAULT '',
  `priority` int NOT NULL DEFAULT '1',
  PRIMARY KEY (`id`),
  KEY `username` (`username`(32))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `resellers`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `resellers` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CompanyName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Phone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Email` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `UserId` int DEFAULT NULL,
  `CommissionPercent` decimal(5,2) NOT NULL,
  `Balance` decimal(18,2) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Resellers_UserId` (`UserId`),
  CONSTRAINT `FK_Resellers_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `rolepermissions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `rolepermissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Role` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `PermissionId` int NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_RolePermissions_Role_PermissionId` (`Role`,`PermissionId`),
  KEY `IX_RolePermissions_PermissionId` (`PermissionId`),
  CONSTRAINT `FK_RolePermissions_Permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `permissions` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=97 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `salaryadjustments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `salaryadjustments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `EmployeeId` int NOT NULL,
  `PayrollRunId` int DEFAULT NULL,
  `Type` varchar(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Category` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsAuto` tinyint(1) NOT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Reason` varchar(250) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Date` datetime(6) NOT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_SalaryAdjustments_EmployeeId_Date` (`EmployeeId`,`Date`),
  KEY `IX_SalaryAdjustments_PayrollRunId` (`PayrollRunId`),
  CONSTRAINT `FK_SalaryAdjustments_Employees_EmployeeId` FOREIGN KEY (`EmployeeId`) REFERENCES `employees` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_SalaryAdjustments_PayrollRuns_PayrollRunId` FOREIGN KEY (`PayrollRunId`) REFERENCES `payrollruns` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `sales`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `sales` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ProductId` int NOT NULL,
  `ProductName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ModelNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `SerialNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Quantity` int NOT NULL,
  `UnitSellPrice` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `ClientId` int DEFAULT NULL,
  `ClientName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Date` datetime(6) NOT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `WarehouseId` int DEFAULT NULL,
  `Currency` varchar(8) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Sales_ClientId` (`ClientId`),
  KEY `IX_Sales_ProductId` (`ProductId`),
  CONSTRAINT `FK_Sales_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`),
  CONSTRAINT `FK_Sales_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `salesinvoiceitems`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `salesinvoiceitems` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `SalesInvoiceId` int NOT NULL,
  `ProductId` int NOT NULL,
  `ProductName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ProductCode` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Quantity` decimal(18,3) NOT NULL,
  `UnitPrice` decimal(18,2) NOT NULL,
  `LineTotal` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_SalesInvoiceItems_ProductId` (`ProductId`),
  KEY `IX_SalesInvoiceItems_SalesInvoiceId` (`SalesInvoiceId`),
  CONSTRAINT `FK_SalesInvoiceItems_Products_ProductId` FOREIGN KEY (`ProductId`) REFERENCES `products` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_SalesInvoiceItems_SalesInvoices_SalesInvoiceId` FOREIGN KEY (`SalesInvoiceId`) REFERENCES `salesinvoices` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `salesinvoices`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `salesinvoices` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `InvoiceNumber` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ClientId` int DEFAULT NULL,
  `ClientName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ClientPhone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Date` datetime(6) NOT NULL,
  `SubTotal` decimal(18,2) NOT NULL,
  `Tax` decimal(18,2) NOT NULL,
  `Discount` decimal(18,2) NOT NULL,
  `Total` decimal(18,2) NOT NULL,
  `PaymentStatus` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `PaidAmount` decimal(18,2) NOT NULL,
  `Currency` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ExchangeRate` decimal(18,4) NOT NULL,
  `TotalBase` decimal(18,2) NOT NULL,
  `PaymentChannel` varchar(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PaymentReference` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CashBoxId` int DEFAULT NULL,
  `WarehouseId` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `SettlementCurrency` varchar(8) DEFAULT NULL,
  `SettlementRate` decimal(18,4) DEFAULT NULL,
  `SettlementAmount` decimal(18,2) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_SalesInvoices_InvoiceNumber` (`InvoiceNumber`),
  KEY `IX_SalesInvoices_BranchId` (`BranchId`),
  KEY `IX_SalesInvoices_CashBoxId` (`CashBoxId`),
  KEY `IX_SalesInvoices_ClientId` (`ClientId`),
  KEY `IX_SalesInvoices_WarehouseId` (`WarehouseId`),
  CONSTRAINT `FK_SalesInvoices_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`),
  CONSTRAINT `FK_SalesInvoices_CashBoxes_CashBoxId` FOREIGN KEY (`CashBoxId`) REFERENCES `cashboxes` (`Id`),
  CONSTRAINT `FK_SalesInvoices_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`),
  CONSTRAINT `FK_SalesInvoices_Warehouses_WarehouseId` FOREIGN KEY (`WarehouseId`) REFERENCES `warehouses` (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `shamcashpayments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `shamcashpayments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Number` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ClientId` int NOT NULL,
  `TargetType` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `TargetId` int DEFAULT NULL,
  `SubscriptionId` int DEFAULT NULL,
  `PlanId` int DEFAULT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Currency` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ExchangeRate` decimal(18,4) NOT NULL,
  `AmountBase` decimal(18,2) NOT NULL,
  `DueAmount` decimal(18,2) NOT NULL,
  `TransactionRef` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ClientNotes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `StaffNotes` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SalesInvoiceId` int DEFAULT NULL,
  `PaymentId` int DEFAULT NULL,
  `CreatedByUserId` int DEFAULT NULL,
  `HandledBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `HandledAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_ShamCashPayments_Number` (`Number`),
  KEY `IX_ShamCashPayments_ClientId` (`ClientId`),
  KEY `IX_ShamCashPayments_HandledBy` (`HandledBy`),
  KEY `IX_ShamCashPayments_PaymentId` (`PaymentId`),
  KEY `IX_ShamCashPayments_PlanId` (`PlanId`),
  KEY `IX_ShamCashPayments_SalesInvoiceId` (`SalesInvoiceId`),
  KEY `IX_ShamCashPayments_Status_CreatedAt` (`Status`,`CreatedAt`),
  KEY `IX_ShamCashPayments_SubscriptionId` (`SubscriptionId`),
  CONSTRAINT `FK_ShamCashPayments_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_ShamCashPayments_Payments_PaymentId` FOREIGN KEY (`PaymentId`) REFERENCES `payments` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_ShamCashPayments_Plans_PlanId` FOREIGN KEY (`PlanId`) REFERENCES `plans` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_ShamCashPayments_SalesInvoices_SalesInvoiceId` FOREIGN KEY (`SalesInvoiceId`) REFERENCES `salesinvoices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_ShamCashPayments_Subscriptions_SubscriptionId` FOREIGN KEY (`SubscriptionId`) REFERENCES `subscriptions` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_ShamCashPayments_Users_HandledBy` FOREIGN KEY (`HandledBy`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `shifts`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `shifts` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `StartTime` time NOT NULL,
  `EndTime` time NOT NULL,
  `GraceMinutes` int NOT NULL,
  `WorkDays` varchar(7) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `speedboosts`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `speedboosts` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `Username` varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `FromRate` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ToRate` varchar(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `StartsAt` datetime(6) NOT NULL,
  `ExpiresAt` datetime(6) NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `InvoiceId` int DEFAULT NULL,
  `PaymentId` int DEFAULT NULL,
  `Notes` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedByName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `EndedAt` datetime(6) DEFAULT NULL,
  `EndedBy` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_SpeedBoosts_ClientId_Status` (`ClientId`,`Status`),
  KEY `IX_SpeedBoosts_InvoiceId` (`InvoiceId`),
  KEY `IX_SpeedBoosts_PaymentId` (`PaymentId`),
  KEY `IX_SpeedBoosts_Status_ExpiresAt` (`Status`,`ExpiresAt`),
  KEY `IX_SpeedBoosts_Username` (`Username`),
  CONSTRAINT `FK_SpeedBoosts_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_SpeedBoosts_Invoices_InvoiceId` FOREIGN KEY (`InvoiceId`) REFERENCES `invoices` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_SpeedBoosts_Payments_PaymentId` FOREIGN KEY (`PaymentId`) REFERENCES `payments` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `staticipassignments`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `staticipassignments` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `IpPoolId` int NOT NULL,
  `Address` varchar(45) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ClientId` int DEFAULT NULL,
  `MacAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Purpose` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `AssignedAt` datetime(6) DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_StaticIpAssignments_Address` (`Address`),
  KEY `IX_StaticIpAssignments_ClientId` (`ClientId`),
  KEY `IX_StaticIpAssignments_IpPoolId` (`IpPoolId`),
  CONSTRAINT `FK_StaticIpAssignments_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_StaticIpAssignments_IpPools_IpPoolId` FOREIGN KEY (`IpPoolId`) REFERENCES `ippools` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `subscribercpes`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `subscribercpes` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `AccessPointId` int DEFAULT NULL,
  `Model` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `SerialNumber` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `MacAddress` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ManagementIp` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `LastSeenAt` datetime(6) DEFAULT NULL,
  `SignalLevel` double DEFAULT NULL,
  `InstalledAt` datetime(6) DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_SubscriberCpes_AccessPointId` (`AccessPointId`),
  KEY `IX_SubscriberCpes_ClientId` (`ClientId`),
  CONSTRAINT `FK_SubscriberCpes_AccessPoints_AccessPointId` FOREIGN KEY (`AccessPointId`) REFERENCES `accesspoints` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_SubscriberCpes_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `subscriberimportbatches`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `subscriberimportbatches` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Batch` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `SourceSystem` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `SourceHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `RecordCount` int NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `CreatedBy` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `AppliedAt` datetime(6) DEFAULT NULL,
  `UndoneAt` datetime(6) DEFAULT NULL,
  `UndoneBy` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_SubscriberImportBatches_Batch` (`Batch`),
  KEY `IX_SubscriberImportBatches_Status_CreatedAt` (`Status`,`CreatedAt`)
) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `subscriberimportrecords`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `subscriberimportrecords` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `BatchId` int NOT NULL,
  `SourceId` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `SourceUsername` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `AppliedUsername` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ClientId` int DEFAULT NULL,
  `PlanId` int DEFAULT NULL,
  `SubscriptionId` int DEFAULT NULL,
  `SourceActive` tinyint(1) NOT NULL,
  `SourceStopped` tinyint(1) NOT NULL,
  `SourceExpired` tinyint(1) NOT NULL,
  `AccessAllowed` tinyint(1) NOT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `ExpireDate` datetime(6) DEFAULT NULL,
  `RawSpeed` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NormalizedSpeed` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `Profile` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Category` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `MaxSimUse` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NoStopAccount` tinyint(1) NOT NULL,
  `LegacyBalance` decimal(18,2) NOT NULL,
  `DueAmount` decimal(18,2) NOT NULL,
  `BalanceRaw` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `DueRaw` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Currency` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NationalIdRaw` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `AddressRaw` varchar(300) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ArchivedAt` datetime(6) DEFAULT NULL,
  `SourceRow` int NOT NULL,
  `MatchMethod` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SourceMetadataJson` text CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `SourceFingerprint` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `RadiusCreated` tinyint(1) NOT NULL,
  `RadiusSnapshotHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `ClientSnapshotHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `SubscriptionSnapshotHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PlanSnapshotHash` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_SubscriberImportRecords_BatchId_SourceId` (`BatchId`,`SourceId`),
  KEY `IX_SubscriberImportRecords_ClientId` (`ClientId`),
  KEY `IX_SubscriberImportRecords_PlanId` (`PlanId`),
  KEY `IX_SubscriberImportRecords_SourceId_ClientId` (`SourceId`,`ClientId`),
  KEY `IX_SubscriberImportRecords_SubscriptionId` (`SubscriptionId`),
  CONSTRAINT `FK_SubscriberImportRecords_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_SubscriberImportRecords_Plans_PlanId` FOREIGN KEY (`PlanId`) REFERENCES `plans` (`Id`) ON DELETE SET NULL,
  CONSTRAINT `FK_SubscriberImportRecords_SubscriberImportBatches_BatchId` FOREIGN KEY (`BatchId`) REFERENCES `subscriberimportbatches` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_SubscriberImportRecords_Subscriptions_SubscriptionId` FOREIGN KEY (`SubscriptionId`) REFERENCES `subscriptions` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=389 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `subscriptionrenewals`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `subscriptionrenewals` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `SubscriptionId` int NOT NULL,
  `ClientId` int NOT NULL,
  `Username` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OldEndDate` datetime(6) DEFAULT NULL,
  `OldPlanId` int DEFAULT NULL,
  `OldPaidAmount` decimal(18,2) NOT NULL,
  `OldIsActive` tinyint(1) DEFAULT NULL,
  `OldStatus` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OldRenewedAt` datetime(6) DEFAULT NULL,
  `OldQuotaUsedBytes` bigint DEFAULT NULL,
  `OldQuotaCutAt` datetime(6) DEFAULT NULL,
  `OldQuotaCheckedAt` datetime(6) DEFAULT NULL,
  `OldClientStatus` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `OldClientPaymentStatus` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NewEndDate` datetime(6) NOT NULL,
  `NewPlanId` int DEFAULT NULL,
  `NewPaidAmount` decimal(18,2) NOT NULL,
  `NewIsActive` tinyint(1) NOT NULL,
  `NewStatus` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `NewPlanName` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `InvoiceId` int DEFAULT NULL,
  `PaymentId` int DEFAULT NULL,
  `CashTransactionId` int DEFAULT NULL,
  `CashBoxId` int DEFAULT NULL,
  `Amount` decimal(18,2) NOT NULL,
  `Currency` varchar(8) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `PerformedBy` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Status` varchar(16) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `UndoneAt` datetime(6) DEFAULT NULL,
  `UndoneBy` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `UndoNotes` varchar(600) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_SubscriptionRenewals_CashTransactionId` (`CashTransactionId`),
  KEY `IX_SubscriptionRenewals_ClientId` (`ClientId`),
  KEY `IX_SubscriptionRenewals_CreatedAt` (`CreatedAt`),
  KEY `IX_SubscriptionRenewals_InvoiceId` (`InvoiceId`),
  KEY `IX_SubscriptionRenewals_Status` (`Status`),
  KEY `IX_SubscriptionRenewals_SubscriptionId` (`SubscriptionId`)
) ENGINE=InnoDB AUTO_INCREMENT=66 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `subscriptions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `subscriptions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `PlanId` int NOT NULL,
  `PaidAmount` decimal(18,2) NOT NULL,
  `StartDate` datetime(6) NOT NULL,
  `EndDate` datetime(6) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `RenewedAt` datetime(6) DEFAULT NULL,
  `QuotaUsedBytes` bigint DEFAULT NULL,
  `QuotaCutAt` datetime(6) DEFAULT NULL,
  `QuotaCheckedAt` datetime(6) DEFAULT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_Subscriptions_ClientId` (`ClientId`),
  KEY `IX_Subscriptions_PlanId` (`PlanId`),
  KEY `IX_Subscriptions_ClientId_EndDate` (`ClientId`,`EndDate`),
  KEY `IX_Subscriptions_IsActive_EndDate` (`IsActive`,`EndDate`),
  CONSTRAINT `FK_Subscriptions_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_Subscriptions_Plans_PlanId` FOREIGN KEY (`PlanId`) REFERENCES `plans` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=394 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `suppliers`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `suppliers` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Phone` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Balance` decimal(18,2) NOT NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `systemsettings`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `systemsettings` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Key` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Value` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Group` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_SystemSettings_Key` (`Key`(64))
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `ticketreplies`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `ticketreplies` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `TicketId` int NOT NULL,
  `UserId` int DEFAULT NULL,
  `Message` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `IsClient` tinyint(1) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_TicketReplies_TicketId` (`TicketId`),
  KEY `IX_TicketReplies_UserId` (`UserId`),
  CONSTRAINT `FK_TicketReplies_Tickets_TicketId` FOREIGN KEY (`TicketId`) REFERENCES `tickets` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_TicketReplies_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `tickets`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `tickets` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ClientId` int NOT NULL,
  `Title` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Description` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Priority` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Category` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `AssignedTo` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `ResolvedAt` datetime(6) DEFAULT NULL,
  `Resolution` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  KEY `IX_Tickets_AssignedTo` (`AssignedTo`),
  KEY `IX_Tickets_ClientId` (`ClientId`),
  CONSTRAINT `FK_Tickets_Clients_ClientId` FOREIGN KEY (`ClientId`) REFERENCES `clients` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_Tickets_Users_AssignedTo` FOREIGN KEY (`AssignedTo`) REFERENCES `users` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `towersites`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `towersites` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Name` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Code` varchar(30) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Region` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `BranchId` int DEFAULT NULL,
  `Location` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Latitude` decimal(9,6) DEFAULT NULL,
  `Longitude` decimal(9,6) DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `IsActive` tinyint(1) NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_TowerSites_Code` (`Code`),
  KEY `IX_TowerSites_BranchId` (`BranchId`),
  CONSTRAINT `FK_TowerSites_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`) ON DELETE SET NULL
) ENGINE=InnoDB AUTO_INCREMENT=4 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `usagedaily`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `usagedaily` (
  `Id` bigint NOT NULL AUTO_INCREMENT,
  `Day` date NOT NULL,
  `ClientId` int NOT NULL,
  `NasIp` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `OnlineSeconds` bigint NOT NULL,
  `BytesIn` bigint NOT NULL,
  `BytesOut` bigint NOT NULL,
  `Sessions` int NOT NULL,
  `UpdatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_UsageDaily` (`Day`,`ClientId`,`NasIp`),
  KEY `IX_UsageDaily_ClientId_Day` (`ClientId`,`Day`),
  KEY `IX_UsageDaily_Day` (`Day`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `usagehourly`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `usagehourly` (
  `Id` bigint NOT NULL AUTO_INCREMENT,
  `BucketAt` datetime NOT NULL,
  `ClientId` int NOT NULL,
  `NasIp` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
  `OnlineSeconds` bigint NOT NULL,
  `BytesIn` bigint NOT NULL,
  `BytesOut` bigint NOT NULL,
  `Sessions` int NOT NULL,
  `UpdatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_UsageHourly` (`BucketAt`,`ClientId`,`NasIp`),
  KEY `IX_UsageHourly_BucketAt` (`BucketAt`),
  KEY `IX_UsageHourly_ClientId_BucketAt` (`ClientId`,`BucketAt`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `userbranchaccesses`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `userbranchaccesses` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `UserId` int NOT NULL,
  `BranchId` int NOT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  `GrantedBy` int DEFAULT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_UserBranchAccesses_UserId_BranchId` (`UserId`,`BranchId`),
  KEY `IX_UserBranchAccesses_BranchId` (`BranchId`),
  CONSTRAINT `FK_UserBranchAccesses_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_UserBranchAccesses_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `userpermissions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `userpermissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `UserId` int NOT NULL,
  `PermissionId` int NOT NULL,
  `IsGranted` tinyint(1) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_UserPermissions_UserId_PermissionId` (`UserId`,`PermissionId`),
  KEY `IX_UserPermissions_PermissionId` (`PermissionId`),
  CONSTRAINT `FK_UserPermissions_Permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `permissions` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_UserPermissions_Users_UserId` FOREIGN KEY (`UserId`) REFERENCES `users` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB AUTO_INCREMENT=19 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `users`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `users` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Username` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Password` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `FullName` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Phone` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Email` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Role` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Status` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedAt` datetime(6) NOT NULL,
  `LastLogin` datetime(6) DEFAULT NULL,
  `CreatedBy` int DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `BranchScope` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Users_Username` (`Username`),
  KEY `IX_Users_BranchId` (`BranchId`),
  CONSTRAINT `FK_Users_Branches_BranchId` FOREIGN KEY (`BranchId`) REFERENCES `branches` (`Id`)
) ENGINE=InnoDB AUTO_INCREMENT=10 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `wallettransactions`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `wallettransactions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `ResellerId` int NOT NULL,
  `Type` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Direction` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `Amount` decimal(18,2) NOT NULL,
  `BalanceAfter` decimal(18,2) NOT NULL,
  `ReferenceType` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `ReferenceId` int DEFAULT NULL,
  `Notes` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci,
  `CreatedBy` int DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_WalletTransactions_ResellerId_CreatedAt` (`ResellerId`,`CreatedAt`),
  CONSTRAINT `FK_WalletTransactions_Resellers_ResellerId` FOREIGN KEY (`ResellerId`) REFERENCES `resellers` (`Id`) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
DROP TABLE IF EXISTS `warehouses`;
/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!50503 SET character_set_client = utf8mb4 */;
CREATE TABLE `warehouses` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `Name` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `BranchId` int DEFAULT NULL,
  `IsMain` tinyint(1) NOT NULL,
  `IsActive` tinyint(1) NOT NULL,
  `Notes` varchar(400) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci DEFAULT NULL,
  `CreatedAt` datetime(6) NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Warehouses_Code` (`Code`)
) ENGINE=InnoDB AUTO_INCREMENT=2 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
/*!40101 SET character_set_client = @saved_cs_client */;
/*!40103 SET TIME_ZONE=@OLD_TIME_ZONE */;

/*!40101 SET SQL_MODE=@OLD_SQL_MODE */;
/*!40014 SET FOREIGN_KEY_CHECKS=@OLD_FOREIGN_KEY_CHECKS */;
/*!40014 SET UNIQUE_CHECKS=@OLD_UNIQUE_CHECKS */;
/*!40101 SET CHARACTER_SET_CLIENT=@OLD_CHARACTER_SET_CLIENT */;
/*!40101 SET CHARACTER_SET_RESULTS=@OLD_CHARACTER_SET_RESULTS */;
/*!40101 SET COLLATION_CONNECTION=@OLD_COLLATION_CONNECTION */;
/*!40111 SET SQL_NOTES=@OLD_SQL_NOTES */;

