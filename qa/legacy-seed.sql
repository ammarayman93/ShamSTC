-- صفوفٌ اصطناعيةٌ بالكامل (لا بياناتِ مشتركينَ حقيقية) فوق مخططٍ قديمٍ مستعادٍ اسماً اسماً.
-- الغرضُ: أن تكون لكلِّ جدولٍ صفوفٌ تُبصَم قبل الترقية وتُقارن بعدها.

SET NAMES utf8mb4;

INSERT INTO branches (Id, Code, Name, City, Area, Address, Phone, Manager, IsActive, Notes, CreatedAt)
VALUES (1, 'FR-OLD', 'فرعٌ قديم', 'درعا', 'الوسط', 'عنوانٌ قديم', '0900000001', 'مديرٌ قديم', 1, 'ملاحظةٌ قديمة', '2025-11-01 00:00:00');

INSERT INTO towersites (Id, Name, Code, Region, BranchId, Location, Latitude, Longitude, Notes, IsActive, CreatedAt)
VALUES (1, 'برجٌ قديم أ', 'TW-OLD-1', 'الريف', 1, 'موقعٌ قديم أ', 32.50000, 36.10000, 'ملاحظةٌ قديمة', 1, '2025-11-02 00:00:00'),
       (2, 'برجٌ قديم ب', 'TW-OLD-2', 'المدينة', 1, 'موقعٌ قديم ب', 32.60000, 36.20000, NULL, 1, '2025-11-02 00:00:00');

INSERT INTO radiodevices (Id, Name, Vendor, Role, Kind, Model, SerialNumber, MacAddress, ManagementIp, Port,
    UseTls, Username, Password, RadioName, TemplateId, TowerSiteId, ClientId, Status, LastSeenAt, LastError,
    RadioEnabled, FrequencyMHz, ChannelWidthMHz, TxPowerDbm, Ssid, Mode, Polarity, GuardInterval, Firmware,
    SignalDbm, TxMbps, RxMbps, ConnectedClients, ConfigReadAt, Notes, CreatedAt, UpdatedAt)
VALUES (1, 'مرسِلٌ قديم', 'MikroTik', 'Transmitter', 'PtP', 'LHG 5', 'SN-OLD-001', 'AA:BB:CC:DD:EE:01', '10.5.4.1', 80,
        0, 'admin', 'legacy-plain-111', 'wlan1', NULL, 1, NULL, 'Online', '2025-12-01 03:04:05', NULL,
        1, 5745, 20, 23, 'SSID-قديم', 'PtP', NULL, NULL, '8.7.1', -60.5, 100.25, 90.5, 0,
        '2025-12-01 03:04:05', 'ملاحظةٌ قديمة', '2025-11-03 00:00:00', '2025-12-01 03:04:05'),
       (2, 'مستقبِلٌ قديم', 'Ubiquiti', 'Receiver', 'PtP', 'PowerBeam', 'SN-OLD-002', 'AA:BB:CC:DD:EE:02', '10.5.4.9', 443,
        1, 'ubnt', NULL, NULL, NULL, 2, NULL, 'Unreachable', NULL, 'تعذّرَ الوصول',
        0, 5180, 40, 20, 'SSID-ثان', 'Station', NULL, NULL, '8.7.2', -71.25, NULL, NULL, NULL, NULL, NULL,
        '2025-11-04 00:00:00', NULL),
       (3, 'علبةٌ بسرٍّ قديمٍ مشفّر', 'MikroTik', 'Unknown', 'Unknown', 'RB951', 'SN-OLD-003', 'AA:BB:CC:DD:EE:03', '10.5.4.17', 80,
        0, 'admin', 'dp:v1:AGV4KWFsbHVlLWxlZ2FjeS1ub3QtcmVhZGFibGU=', NULL, NULL, 1, NULL, 'Unknown', NULL, NULL,
        0, NULL, NULL, NULL, NULL, 'Unknown', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
        '2025-11-05 00:00:00', NULL);

INSERT INTO ptplinks (Id, Name, FromTowerSiteId, ToTowerSiteId, FromEndpoint, ToEndpoint, IsExternalTower,
    FromModel, FromIp, FromMac, FromSerial, FromPort, FromUsername, FromPassword, FromUnlockKey,
    ToModel, ToIp, ToMac, ToSerial, ToPort, ToUsername, ToPassword, ToUnlockKey,
    Band, Frequency, ChannelWidth, Modulation, DistanceKm, CapacityMbps, LinkRole, IsBackup,
    Status, LastSeenAt, TxMbps, RxMbps, UtilizationPercent, SignalDbm, ErrorSeconds, LastUpAt, LastDownAt,
    Notes, CreatedAt, UpdatedAt)
VALUES (1, 'وصلةٌ قديمة', 1, 2, 'موقعٌ قديم أ', 'موقعٌ قديم ب', 0,
        'LHG 5', '10.5.4.1', 'AA:BB:CC:DD:EE:01', 'SN-OLD-001', 'ether1', 'admin', 'link-plain-222', 'key-plain-333',
        'PowerBeam', '10.5.4.9', 'AA:BB:CC:DD:EE:02', 'SN-OLD-002', 'ether1', 'ubnt', 'dp:v1:YW5vdGhlci11bnJlYWRhYmxl', NULL,
        '5 GHz', '5745', '20', 'QAM', 12.5, 200, 'Backbone', 0,
        'Unknown', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
        'وصلةٌ قديمةٌ قبل الربط', '2025-11-06 00:00:00', NULL);

INSERT INTO radiocommandtemplates (Id, Name, Description, LoginPath, LoginBody, ReadPath, WriteVerb, WritePath,
    WriteBody, EnablePath, DisablePath, FieldMap, IsActive, CreatedAt)
VALUES (1, 'قالبٌ قديمٌ يدوي', 'قالبٌ كتبه الفني قبل الترقية', '/login', '{}', NULL, 'POST', NULL, '{}',
        NULL, NULL, NULL, 1, '2025-11-07 00:00:00');

INSERT INTO cashboxes (Id, Code, Name, AccountId, Balance, IsActive, Notes, CreatedAt, IsMain, BranchId, Currency)
VALUES (1, 'BX-OLD-1', 'صندوقٌ قديم', NULL, 250000.00, 1, 'ملاحظةٌ قديمة', '2025-11-08 00:00:00', 1, 1, 'SYP'),
       (2, 'BX-OLD-2', 'صندوقٌ ثانٍ', NULL, 75000.50, 1, NULL, '2025-11-08 00:00:00', 0, 1, 'SYP');

INSERT INTO cashboxtransactions (Id, CashBoxId, Direction, Amount, BalanceAfter, AccountId, ReferenceType,
    ReferenceId, Date, Notes, CreatedBy, CreatedAt)
VALUES (1, 1, 'in', 50000.00, 250000.00, NULL, 'Manual', 1, '2025-11-09 00:00:00', 'حركةٌ قديمة', 1, '2025-11-09 00:00:00'),
       (2, 1, 'out', 25000.00, 225000.00, NULL, 'Manual', 1, '2025-11-10 00:00:00', NULL, 1, '2025-11-10 00:00:00');

INSERT INTO plans (Id, Name, Speed, Price, DurationDays, Description, IsActive, SortOrder)
VALUES (1, 'باقةٌ قديمة 8', '8M', 45000.00, 30, 'وصفٌ قديم', 1, 1),
       (2, 'باقةٌ قديمة 16', '16M', 70000.00, 30, NULL, 1, 2);

INSERT INTO clients (Id, Username, Password, FullName, Phone, Email, Address, Status, CreatedAt, CreatedBy,
    PaymentStatus, City, HasFreeSubscription)
VALUES (1, 'old.user1', 'hashed-not-real', 'مشتركٌ قديم أول', '0900000011', NULL, 'عنوانٌ قديم', 'Active',
        '2025-11-11 00:00:00', 1, 'Paid', 'درعا', 0),
       (2, 'old.user2', 'hashed-not-real', 'مشتركةٌ قديمة ثانية', '0900000012', NULL, 'عنوانٌ ثانٍ', 'Expired',
        '2025-11-12 00:00:00', 1, 'Unpaid', 'بصرى', 0);

INSERT INTO subscriptions (Id, ClientId, PlanId, PaidAmount, StartDate, EndDate, IsActive, Status, RenewedAt)
VALUES (1, 1, 1, 45000.00, '2025-11-11 00:00:00', '2025-12-11 00:00:00', 0, 'Expired', '2025-11-11 00:00:00'),
       (2, 2, 2, 70000.00, '2025-11-12 00:00:00', '2026-01-12 00:00:00', 1, 'Active', NULL);

INSERT INTO users (Id, Username, Password, FullName, Phone, Role, Status, CreatedAt, BranchScope)
VALUES (1, 'old.staff1', 'hashed-not-real', 'موظفٌ قديم', '0900000021', 'Admin', 'Active', '2025-11-13 00:00:00', 'All'),
       (2, 'old.staff2', 'hashed-not-real', 'موظفةٌ قديمة', '0900000022', 'Cashier', 'Active', '2025-11-14 00:00:00', 'Branch');

INSERT INTO warehouses (Id, Code, Name, BranchId, IsMain, IsActive, Notes, CreatedAt)
VALUES (1, 'WH-OLD', 'مستودعٌ قديم', 1, 1, 1, 'ملاحظةٌ قديمة', '2025-11-15 00:00:00');

INSERT INTO suppliers (Id, Name, Phone, Balance)
VALUES (1, 'مورّدٌ قديم', '0900000031', 120000.00);

INSERT INTO products (Id, Code, Name, Unit, Category, CostPrice, SellPrice, Quantity, MinStockAlert,
    Description, IsActive, CreatedAt)
VALUES (1, 'PRD-OLD-1', 'مقسمٌ لاسلكي', 'قطعة', 'شبكات', 150000.00, 210000.00, 7, 2, 'وصفٌ قديم', 1, '2025-11-16 00:00:00'),
       (2, 'PRD-OLD-2', 'كيبةُ أوبتيك', 'قطعة', 'كيبلات', 35000.00, 52000.00, 40, 10, NULL, 1, '2025-11-16 00:00:00'),
       (3, 'PRD-OLD-3', 'عدادُ طاقة', 'قطعة', 'ملحقات', 18000.00, 27000.00, 0, 5, NULL, 0, '2025-11-16 00:00:00');

INSERT INTO purchases (Id, ProductId, ProductName, Quantity, CostPerUnit, Total, Supplier, InvoiceNumber, Date,
    Notes, CreatedBy, WarehouseId)
VALUES (1, 1, 'مقسمٌ لاسلكي', 5, 150000.00, 750000.00, 'مورّدٌ قديم', 'INV-OLD-1', '2025-11-17 00:00:00',
        'شراءٌ قديم', 1, 1);

INSERT INTO materialmovements (Id, ProductId, WarehouseId, Direction, Quantity, BalanceAfter, ReferenceType,
    ReferenceId, UnitCost, Date, Notes, CreatedBy, CreatedAt)
VALUES (1, 1, 1, 'in', 5, 5, 'Purchase', 1, 150000.00, '2025-11-17 00:00:00', 'إدخالُ شراءٍ قديم', 1, '2025-11-17 00:00:00'),
       (2, 1, 1, 'out', 2, 3, 'Sale', 1, 150000.00, '2025-11-18 00:00:00', 'إخراجٌ قديم', 1, '2025-11-18 00:00:00');
