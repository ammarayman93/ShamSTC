using Microsoft.EntityFrameworkCore;
using ISPSystem.Models;
using ISPSystem.Services;

namespace ISPSystem.Data
{
    public class AppDbContext : DbContext
    {
        private readonly SecretProtector _secrets;

        public AppDbContext(DbContextOptions<AppDbContext> options, SecretProtector secrets) : base(options)
        {
            _secrets = secrets;
        }

        public DbSet<User> Users { get; set; }
        public DbSet<Client> Clients { get; set; }
        public DbSet<Plan> Plans { get; set; }
        public DbSet<Subscription> Subscriptions { get; set; }
        public DbSet<Invoice> Invoices { get; set; }
        public DbSet<InvoiceItem> InvoiceItems { get; set; }
        public DbSet<Payment> Payments { get; set; }
        public DbSet<Ticket> Tickets { get; set; }
        public DbSet<TicketReply> TicketReplies { get; set; }
        public DbSet<Expense> Expenses { get; set; }
        public DbSet<Product> Products { get; set; }
        public DbSet<Purchase> Purchases { get; set; }
        public DbSet<Sale> Sales { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<SystemSetting> SystemSettings { get; set; }
        public DbSet<Device> Devices { get; set; }
        public DbSet<MikroTikDevice> MikroTikDevices { get; set; }

        // محاسبة
        public DbSet<Account> Accounts { get; set; }
        public DbSet<CashBox> CashBoxes { get; set; }
        public DbSet<CashBoxTransaction> CashBoxTransactions { get; set; }
        public DbSet<PurchaseInvoice> PurchaseInvoices { get; set; }
        public DbSet<PurchaseInvoiceItem> PurchaseInvoiceItems { get; set; }
        public DbSet<SalesInvoice> SalesInvoices { get; set; }
        public DbSet<SalesInvoiceItem> SalesInvoiceItems { get; set; }

        // دفتر القيد المزدوج (مُدمج من ShamTechPOS 1.4.4)
        public DbSet<JournalEntry> JournalEntries { get; set; }
        public DbSet<JournalEntryLine> JournalEntryLines { get; set; }
        public DbSet<FixedAsset> FixedAssets { get; set; }
        public DbSet<Supplier> Suppliers { get; set; }
        public DbSet<CashBoxEntry> CashBoxEntries { get; set; }
        public DbSet<ExchangeRate> ExchangeRates { get; set; }

        // شبكة وأبراج + IPAM + موزعون (المرحلة 2 من خطة البنية)
        public DbSet<Branch> Branches { get; set; }

        // المراكز: تفويض موظّف على أكثر من مركز، وتصفية عُهد المراكز والموظفين
        public DbSet<UserBranchAccess> UserBranchAccesses { get; set; }
        public DbSet<BranchSettlement> BranchSettlements { get; set; }

        public DbSet<TowerSite> TowerSites { get; set; }
        public DbSet<NasRouter> NasRouters { get; set; }
        public DbSet<AccessPoint> AccessPoints { get; set; }
        public DbSet<DistributionPoint> DistributionPoints { get; set; }
        public DbSet<SubscriberCpe> SubscriberCpes { get; set; }
        public DbSet<PtpLink> PtpLinks { get; set; }
        public DbSet<RadioDevice> RadioDevices { get; set; }
        public DbSet<DiscoveryOwnership> DiscoveryOwnerships { get; set; }
        public DbSet<RadioCommandTemplate> RadioCommandTemplates { get; set; }
        public DbSet<RadioMetricSample> RadioMetricSamples { get; set; }
        public DbSet<RadioAlertRule> RadioAlertRules { get; set; }
        public DbSet<RadioAlert> RadioAlerts { get; set; }
        public DbSet<RadioFirmwareCapability> RadioFirmwareCapabilities { get; set; }
        public DbSet<Reseller> Resellers { get; set; }
        public DbSet<WalletTransaction> WalletTransactions { get; set; }
        public DbSet<IpPool> IpPools { get; set; }
        public DbSet<StaticIpAssignment> StaticIpAssignments { get; set; }

        // رفع سرعة مدفوع: فترة مؤقتة بسعر، ترجع بعدها السرعة السابقة إلى RADIUS
        public DbSet<SpeedBoost> SpeedBoosts { get; set; }

        // صلاحيات
        public DbSet<Permission> Permissions { get; set; }
        public DbSet<RolePermission> RolePermissions { get; set; }
        public DbSet<UserPermission> UserPermissions { get; set; }

        // شؤون الموظفين: دوام، بصمة، رواتب
        public DbSet<Employee> Employees { get; set; }
        public DbSet<Shift> Shifts { get; set; }
        public DbSet<AttendanceRecord> AttendanceRecords { get; set; }
        public DbSet<FingerprintDevice> FingerprintDevices { get; set; }
        public DbSet<AttendanceLog> AttendanceLogs { get; set; }
        public DbSet<SalaryAdjustment> SalaryAdjustments { get; set; }
        public DbSet<PayrollRun> PayrollRuns { get; set; }
        public DbSet<PayrollItem> PayrollItems { get; set; }

        // الهيكل التنظيمي والإجازات: القسم شجرة، والإجازة تكتب أيامها في الدوام
        public DbSet<Department> Departments { get; set; }
        public DbSet<LeaveRequest> LeaveRequests { get; set; }

        // بوابة العميل: طلبات شراء وطلبات تركيب (تُحوَّل فاتورة بيع من شاشة الموظف)
        public DbSet<ClientOrder> ClientOrders { get; set; }
        public DbSet<ClientOrderItem> ClientOrderItems { get; set; }
        public DbSet<InstallationRequest> InstallationRequests { get; set; }

        // سداد شام كاش: وعدٌ من العميل برقم عملية، لا قبضٌ قبل أن يراه الموظّف
        public DbSet<ShamCashPayment> ShamCashPayments { get; set; }

        // صندوق الرسائل الخارجة: ترحيبٌ للمشترك الجديد وتنبيهٌ قبل الانتهاء وإشعارٌ عند التفعيل
        public DbSet<OutboxMessage> OutboxMessages { get; set; }

        // التنبيهات داخل التطبيق: سطرٌ لكل مستخدمٍ محدَّد عند خلل برجٍ أو عودته،
        // ومن يُحدَّدون — لا أحدَ غيرُهم يقرع جرسَه.
        public DbSet<AppNotification> AppNotifications { get; set; }
        public DbSet<AlertSubscription> AlertSubscriptions { get; set; }

        // عروض السعر: أسبق من فاتورة البيع، ولا تلمس المخزون والدفاتر قبل موافقة العميل
        public DbSet<Quotation> Quotations { get; set; }
        public DbSet<QuotationItem> QuotationItems { get; set; }

        // سجل دمج العملاء المكرّرين: كل دمجةٍ صفٌّ، وكل صفٍ نُقل بندٌ — هذه خريطة التراجع
        public DbSet<ClientMerge> ClientMerges { get; set; }
        public DbSet<ClientMergeItem> ClientMergeItems { get; set; }

        // لقطةُ كل تجديد: الحالة قبلَ اللمسِ وما بعده ومعرّفات المال. بلا هذا الصفّ لا
        // طريقَ للرجوع عن تجديدٍ تمّ بالخطأ، والتراجعُ يخمّنُ فيمحو عملَ غيرِهِ.
        public DbSet<SubscriptionRenewal> SubscriptionRenewals { get; set; }

        public DbSet<SubscriberImportBatch> SubscriberImportBatches { get; set; }
        public DbSet<SubscriberImportRecord> SubscriberImportRecords { get; set; }

        // مستودعات + رصيد لكل مستودع + سجل حركة لا يُعدَّل + تذاكر التحويل
        public DbSet<Warehouse> Warehouses { get; set; }
        public DbSet<ProductStock> ProductStocks { get; set; }
        public DbSet<MaterialMovement> MaterialMovements { get; set; }
        public DbSet<MaterialTransfer> MaterialTransfers { get; set; }

        // ورقةُ الجردِ التاريخيةُ: ما عُدَّ يومَ الوقوفِ على الرفِّ، ومصدرُهُ
        public DbSet<StockCountDocument> StockCountDocuments { get; set; }
        public DbSet<StockCountLine> StockCountLines { get; set; }

        // شاهدُ التكلفةِ: مَن كتبَ الرقمَ ومتى ومن أينَ وبأيِّ يقينٍ — سجلٌّ يُزادُ عليهِ
        // ولا يُعدَّلُ، لأنَّ اليقينَ اللاحقَ لا يَمحُو ما بُنِيَ على اليقينِ السابقِ.
        public DbSet<CostChangeEntry> CostChangeEntries { get; set; }


        // الدخول والتفعيل: عدّاد القفل لكل اسم حساب + روابط التفعيل لمرة واحدة
        public DbSet<ActivationLink> ActivationLinks { get; set; }
        public DbSet<AuthLockout> AuthLockouts { get; set; }

        // التوثيق الخطويّ للموظفين (opt-in): بطاقة السرّ + رموز الاسترجاع + ورقة طلبِ رمز
        public DbSet<UserTwoFactor> UserTwoFactors { get; set; }
        public DbSet<TwoFactorRecoveryCode> TwoFactorRecoveryCodes { get; set; }
        public DbSet<TwoFactorChallenge> TwoFactorChallenges { get; set; }

        // الحدُّ التصاعديُّ على الدخول (opt-in بالاسم): ورقةُ سؤالٍ حسابيٍّ قصيرةُ العمرِ
        public DbSet<LoginCaptcha> LoginCaptchas { get; set; }

        // اكتشاف المايكروتيك: سجلُ مَن ظهر حديثاً (بلا أسرار) + قوالب أوامر الضبط
        public DbSet<MikroTikDiscoveredDevice> MikroTikDiscoveredDevices { get; set; }
        public DbSet<MikroTikProvisionProfile> MikroTikProvisionProfiles { get; set; }

        // التلخيص التحليلي: صفوفٌ مشتقّة من radacct تُكتب مرةً وتُقرأ في كل لوحة.
        // أسماء الجداول مفروضة في OnModelCreating لأن اسم الخاصية هنا مفرد بالنية.
        public DbSet<UsageHourly> UsageHourly { get; set; }
        public DbSet<UsageDaily> UsageDaily { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // أسرار الأجهزة تُخزَّن مشفّرة، ولا تُرجَع أبداً في استجابات الـ API
            var secretConverter = new EncryptedSecretConverter(_secrets);
            modelBuilder.Entity<MikroTikDevice>().Property(d => d.Password).HasConversion(secretConverter);
            modelBuilder.Entity<MikroTikDevice>().Property(d => d.RadiusSecret).HasConversion(secretConverter);

            // طولٌ صريحٌ كما يبنيه DatabaseUpgrader: قاعدةٌ جديدةٌ وقاعدةٌ مُرقّاةٌ تتطابقان
            // في «نمط الخدمة»، فلا يختلف حكمُ الجاهزيّة باختلاف طريق إنشاء الجدول.
            modelBuilder.Entity<MikroTikDevice>().Property(d => d.ServerMode).HasMaxLength(16);

            // سجل التدقيق: أطوال صريحة حتى يطابق مخطط قاعدة جديدة ما يبنيه DatabaseUpgrader على قاعدة قائمة
            modelBuilder.Entity<AuditLog>().Property(x => x.Action).HasMaxLength(60);
            modelBuilder.Entity<AuditLog>().Property(x => x.Entity).HasMaxLength(60);
            modelBuilder.Entity<AuditLog>().Property(x => x.Username).HasMaxLength(100);
            modelBuilder.Entity<AuditLog>().Property(x => x.Role).HasMaxLength(40);
            modelBuilder.Entity<AuditLog>().Property(x => x.Endpoint).HasMaxLength(200);
            modelBuilder.Entity<AuditLog>().Property(x => x.Method).HasMaxLength(8);
            modelBuilder.Entity<AuditLog>().Property(x => x.Outcome).HasMaxLength(16);
            modelBuilder.Entity<AuditLog>().Property(x => x.IPAddress).HasMaxLength(45);
            modelBuilder.Entity<AuditLog>().Property(x => x.Details).HasColumnType("TEXT");
            modelBuilder.Entity<AuditLog>().HasIndex(x => x.Date);
            modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.Username, x.Date });
            modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.Outcome, x.Date });
            modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.Entity, x.EntityId });

            modelBuilder.Entity<Client>().HasIndex(c => c.Username).IsUnique();
            modelBuilder.Entity<Client>().HasIndex(c => c.MacAddress).IsUnique();
            // أطوال صريحة لحقول التوثيق: قاعدة جديدة تُبنى كما تترقّم القاعدة القائمة.
            // فهارس NationalId/Phone ليست هنا عمدًا — العمودان longtext في السجل القديم،
            // وفهرس بلا بادئة على TEXT يُسقط EnsureCreated؛ يبنيهما DatabaseUpgrader بـ (32).
            modelBuilder.Entity<Client>().Property(c => c.VerificationStatus).HasMaxLength(20);
            modelBuilder.Entity<Client>().Property(c => c.VerificationNote).HasMaxLength(300);
            modelBuilder.Entity<Client>().HasIndex(c => c.VerificationStatus);
            modelBuilder.Entity<Client>().HasIndex(c => c.MergedIntoId);
            modelBuilder.Entity<Client>()
                .HasOne<User>().WithMany()
                .HasForeignKey(c => c.VerifiedById).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<User>().HasIndex(u => u.Username).IsUnique();
            modelBuilder.Entity<Product>().HasIndex(p => p.ModelNumber);
            modelBuilder.Entity<Product>().HasIndex(p => p.Code);

            modelBuilder.Entity<Product>().Property(p => p.CostPrice).HasPrecision(18, 2);
            modelBuilder.Entity<Product>().Property(p => p.SellPrice).HasPrecision(18, 2);
            // الرفُّ يُباع بالكسرِ (مِترُ كابلٍ، لفّةُ شريط)، وسطرُ الفاتورةِ decimal(18,3)
            // من قبلُ: بلا هذا الاتّساعِ تُكتبُ ٢٫٤ على السطرِ و٢ في السجلِ، فيبقى الفرقُ
            // بينَ الإيرادِ والصادرِ بلا شرحٍ في أوّلِ تسويةٍ تاريخية.
            modelBuilder.Entity<Product>().Property(p => p.Quantity).HasPrecision(18, 3);
            // يقينُ الثمنِ كلمةٌ قصيرةٌ من ثلاثٍ، ومستندُهُ سطرٌ لا فقرَةٌ: الاتّساعُ مكتوبٌ
            // هنا وفي المرقِّعِ واحدٌ، لأنَّ عموداً اتّساعُهُ في النموذجِ غيرُ اتّساعِهِ على
            // القاعدةِ القديمةِ يُقرَأُ على معزولةٍ ويُملى على حيّةٍ بقراءتينِ لا قراءةٍ.
            modelBuilder.Entity<Product>().Property(p => p.CostConfidence).HasMaxLength(16);
            modelBuilder.Entity<Product>().Property(p => p.CostBasis).HasMaxLength(96);
            modelBuilder.Entity<Product>().HasIndex(p => p.CostConfidence);
            modelBuilder.Entity<Purchase>().Property(p => p.CostPerUnit).HasPrecision(18, 2);
            modelBuilder.Entity<Purchase>().Property(p => p.Total).HasPrecision(18, 2);
            modelBuilder.Entity<Purchase>().Property(p => p.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<Sale>().Property(s => s.UnitSellPrice).HasPrecision(18, 2);
            modelBuilder.Entity<Sale>().Property(s => s.Total).HasPrecision(18, 2);
            modelBuilder.Entity<Sale>().Property(s => s.Quantity).HasPrecision(18, 3);

            // ===== المستودعات وسجل الحركة =====
            modelBuilder.Entity<Warehouse>().HasIndex(w => w.Code).IsUnique();
            modelBuilder.Entity<Warehouse>().Property(w => w.Code).HasMaxLength(40);
            modelBuilder.Entity<Warehouse>().Property(w => w.Name).HasMaxLength(120);
            modelBuilder.Entity<Warehouse>().Property(w => w.Notes).HasMaxLength(400);

            modelBuilder.Entity<ProductStock>().HasIndex(s => new { s.ProductId, s.WarehouseId }).IsUnique();
            modelBuilder.Entity<ProductStock>().HasIndex(s => s.WarehouseId);
            modelBuilder.Entity<ProductStock>().Property(s => s.Quantity).HasPrecision(18, 3);

            modelBuilder.Entity<MaterialMovement>().HasIndex(m => new { m.ProductId, m.Date });
            modelBuilder.Entity<MaterialMovement>().HasIndex(m => new { m.WarehouseId, m.Date });
            modelBuilder.Entity<MaterialMovement>().HasIndex(m => new { m.ReferenceType, m.ReferenceId });
            modelBuilder.Entity<MaterialMovement>().Property(m => m.Direction).HasMaxLength(8);
            modelBuilder.Entity<MaterialMovement>().Property(m => m.ReferenceType).HasMaxLength(40);
            modelBuilder.Entity<MaterialMovement>().Property(m => m.Notes).HasMaxLength(400);
            modelBuilder.Entity<MaterialMovement>().Property(m => m.UnitCost).HasPrecision(18, 2);
            modelBuilder.Entity<MaterialMovement>().Property(m => m.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<MaterialMovement>().Property(m => m.BalanceAfter).HasPrecision(18, 3);

            // ورقةُ الجردِ: رقمُها شاهدٌ لا زينةٌ، والسطرُ مادةٌ في رفٍّ يُعَدُّ مرّةً واحدةٍ
            // في الورقةِ — سطرانِ باسمٍ واحدٍ رصيدٌ مزدوجٌ، ورفّانِ لمادةٍ واحدةٍ مشروعانِ.
            modelBuilder.Entity<StockCountDocument>().HasIndex(d => d.DocumentNumber).IsUnique();
            modelBuilder.Entity<StockCountDocument>().HasIndex(d => new { d.CountDate, d.Scope });
            modelBuilder.Entity<StockCountDocument>().Property(d => d.Scope).HasMaxLength(16);
            modelBuilder.Entity<StockCountDocument>().Property(d => d.Status).HasMaxLength(16);
            modelBuilder.Entity<StockCountDocument>().Property(d => d.DocumentNumber).HasMaxLength(32);
            modelBuilder.Entity<StockCountDocument>().Property(d => d.SourceReference).HasMaxLength(96);
            modelBuilder.Entity<StockCountDocument>()
                .HasOne(d => d.Warehouse).WithMany()
                .HasForeignKey(d => d.WarehouseId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<StockCountLine>()
                .HasIndex(l => new { l.StockCountDocumentId, l.ProductId, l.WarehouseId }).IsUnique();
            modelBuilder.Entity<StockCountLine>().Property(l => l.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<StockCountLine>().Property(l => l.UnitCost).HasPrecision(18, 2);
            modelBuilder.Entity<StockCountLine>().Property(l => l.CostSource).HasMaxLength(16);
            modelBuilder.Entity<StockCountLine>()
                .HasOne(l => l.Document).WithMany(d => d.Lines)
                .HasForeignKey(l => l.StockCountDocumentId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StockCountLine>()
                .HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<StockCountLine>()
                .HasOne(l => l.Warehouse).WithMany()
                .HasForeignKey(l => l.WarehouseId).OnDelete(DeleteBehavior.Restrict);

            // شاهدُ التكلفةِ: يُقرَأُ معَ البطاقةِ مرتَّباً على ساعتِهِ — ثلاثُ كتاباتٍ في
            // دقيقةٍ (فاتورةٌ ثمَّ حذفٌ ثمَّ إعادةُ إدخالٍ) قصَةٌ بترتيبِها لا مجموعةُ أرقامٍ.
            // والربطُ بالتقييدِ: حذفُ مادةٍ لا يسعُ أن يُمحِيَ تاريخَ مَن وسمَ ثمنَها.
            modelBuilder.Entity<CostChangeEntry>().HasIndex(e => new { e.ProductId, e.At });
            modelBuilder.Entity<CostChangeEntry>().HasIndex(e => e.Confidence);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.Confidence).HasMaxLength(16);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.Source).HasMaxLength(16);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.SourceReference).HasMaxLength(96);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.ActorName).HasMaxLength(80);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.CostBefore).HasPrecision(18, 2);
            modelBuilder.Entity<CostChangeEntry>().Property(e => e.CostAfter).HasPrecision(18, 2);
            modelBuilder.Entity<CostChangeEntry>()
                .HasOne(e => e.Product).WithMany()
                .HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);


            // السجل لا يُمحى فعلاً جانبياً: حذف مادة أو مستودع من شاشته كان سيمحو تاريخه كله.
            // الحذف يُرفض بصوتٍ مسموع، والخدمة تُعطّل بدل أن تمحو.
            modelBuilder.Entity<MaterialMovement>()
                .HasOne(m => m.Product).WithMany()
                .HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<MaterialMovement>()
                .HasOne(m => m.Warehouse).WithMany()
                .HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ProductStock>()
                .HasOne(s => s.Warehouse).WithMany(w => w.Stocks)
                .HasForeignKey(s => s.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ProductStock>()
                .HasOne(s => s.Product).WithMany()
                .HasForeignKey(s => s.ProductId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MaterialTransfer>().HasIndex(t => new { t.FromWarehouseId, t.CreatedAt });
            modelBuilder.Entity<MaterialTransfer>().HasIndex(t => new { t.ToWarehouseId, t.CreatedAt });
            modelBuilder.Entity<MaterialTransfer>().HasIndex(t => t.Status);
            modelBuilder.Entity<MaterialTransfer>().Property(t => t.Status).HasMaxLength(16);
            modelBuilder.Entity<MaterialTransfer>().Property(t => t.Notes).HasMaxLength(400);

            // ===== رفع السرعة المدفوع =====
            modelBuilder.Entity<SpeedBoost>().HasIndex(b => new { b.ClientId, b.Status });
            modelBuilder.Entity<SpeedBoost>().HasIndex(b => new { b.Status, b.ExpiresAt });
            modelBuilder.Entity<SpeedBoost>().HasIndex(b => b.Username);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.Status).HasMaxLength(16);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.Username).HasMaxLength(100);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.FromRate).HasMaxLength(24);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.ToRate).HasMaxLength(24);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.Notes).HasMaxLength(400);
            modelBuilder.Entity<SpeedBoost>().Property(b => b.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<SpeedBoost>()
                .HasOne(b => b.Client).WithMany()
                .HasForeignKey(b => b.ClientId).OnDelete(DeleteBehavior.Cascade);
            // الوثيقتان الماليتان اختياريتان (مسار بلا سعر) وحذفهما لا يُبطل السطر:
            // السجل يبقى ليعرف الموظف أن الحد رُفع فعلاً ومتى يرجع.
            modelBuilder.Entity<SpeedBoost>()
                .HasOne<Invoice>().WithMany()
                .HasForeignKey(b => b.InvoiceId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<SpeedBoost>()
                .HasOne<Payment>().WithMany()
                .HasForeignKey(b => b.PaymentId).OnDelete(DeleteBehavior.SetNull);

            // الدخول والتفعيل: بلا مفاتيح أجنبية عن قصد — الصفّ دليلٌ على حدثٍ جرى،
            // وحذف الحساب لاحقاً لا يجوز أن يمحو سجلّ قفلٍ أو رابطاً استُهلك.
            modelBuilder.Entity<ActivationLink>().HasIndex(l => l.TokenHash).IsUnique();
            modelBuilder.Entity<ActivationLink>().HasIndex(l => new { l.AccountType, l.AccountId });
            modelBuilder.Entity<ActivationLink>().HasIndex(l => l.CreatedAt);
            modelBuilder.Entity<ActivationLink>().Property(l => l.TokenHash).HasMaxLength(64);
            modelBuilder.Entity<ActivationLink>().Property(l => l.AccountType).HasMaxLength(16);
            modelBuilder.Entity<ActivationLink>().Property(l => l.Username).HasMaxLength(100);
            modelBuilder.Entity<ActivationLink>().Property(l => l.Purpose).HasMaxLength(16);
            modelBuilder.Entity<ActivationLink>().Property(l => l.UsedIp).HasMaxLength(45);
            modelBuilder.Entity<ActivationLink>().Property(l => l.CreatedByName).HasMaxLength(100);
            modelBuilder.Entity<ActivationLink>().Property(l => l.Notes).HasMaxLength(300);
            modelBuilder.Entity<ActivationLink>().Property(l => l.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<ActivationLink>().Property(l => l.ExpiresAt).HasColumnType("datetime(6)");

            modelBuilder.Entity<AuthLockout>().HasIndex(l => new { l.AccountType, l.Username }).IsUnique();
            modelBuilder.Entity<AuthLockout>().HasIndex(l => l.LockedUntil);
            modelBuilder.Entity<AuthLockout>().Property(l => l.AccountType).HasMaxLength(16);
            modelBuilder.Entity<AuthLockout>().Property(l => l.Username).HasMaxLength(100);
            modelBuilder.Entity<AuthLockout>().Property(l => l.LastIp).HasMaxLength(45);
            modelBuilder.Entity<AuthLockout>().Property(l => l.LastFailureAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<AuthLockout>().Property(l => l.LockedUntil).HasColumnType("datetime(6)");

            // التوثيق الخطويّ: بطاقةٌ واحدةٌ لكلِّ موظفٍ (opt-in)، ورموزُ الاسترجاعِ
            // مفاتيحُ لا شواهدُ فتموتُ مع صاحبِها بالنزْعِ المتسلسل. ورقةُ طلبِ الرمزِ
            // استثناءٌ واضح: بلا مفتاحٍ أجنبيٍّ كما روابطُ التفعيلِ قبلَها، لأنَّ سؤالَ
            // «مَن طلبَ رمزاً، ومتى، ومن أيِّ عنوان» يبقى مطلوباً بعدَ حذفِ الحسابِ نفسِه.
            modelBuilder.Entity<UserTwoFactor>().HasIndex(t => t.UserId).IsUnique();
            modelBuilder.Entity<UserTwoFactor>()
                .HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<UserTwoFactor>().Property(t => t.SecretCipher).HasMaxLength(500).IsRequired();
            modelBuilder.Entity<UserTwoFactor>().Property(t => t.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<UserTwoFactor>().Property(t => t.UpdatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<UserTwoFactor>().Property(t => t.EnabledAt).HasColumnType("datetime(6)");

            modelBuilder.Entity<TwoFactorRecoveryCode>()
                .HasIndex(c => new { c.UserId, c.CodeHash }).IsUnique().HasDatabaseName("IX_TwoFactorRecovery_UserId_CodeHash");
            modelBuilder.Entity<TwoFactorRecoveryCode>()
                .HasIndex(c => new { c.UserId, c.UsedAt }).HasDatabaseName("IX_TwoFactorRecovery_UserId_UsedAt");
            modelBuilder.Entity<TwoFactorRecoveryCode>()
                .HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<TwoFactorRecoveryCode>().Property(c => c.CodeHash).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<TwoFactorRecoveryCode>().Property(c => c.UsedIp).HasMaxLength(45);
            modelBuilder.Entity<TwoFactorRecoveryCode>().Property(c => c.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<TwoFactorRecoveryCode>().Property(c => c.UsedAt).HasColumnType("datetime(6)");

            modelBuilder.Entity<TwoFactorChallenge>().HasIndex(c => c.TokenHash).IsUnique();
            modelBuilder.Entity<TwoFactorChallenge>().HasIndex(c => new { c.UserId, c.ExpiresAt })
                .HasDatabaseName("IX_TwoFactorChallenges_UserId_ExpiresAt");
            modelBuilder.Entity<TwoFactorChallenge>().HasIndex(c => c.ExpiresAt);
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.TokenHash).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.Username).HasMaxLength(100);
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.UsedIp).HasMaxLength(45);
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.ExpiresAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<TwoFactorChallenge>().Property(c => c.UsedAt).HasColumnType("datetime(6)");

            // الحدُّ التصاعديُّ بالاسم: الورقةُ تُعرَفُ ببصمتِها وحدها، والسؤالُ دائماً
            // «هل على هذا الاسمِ ورقةٌ حيّةٌ؟» — فلا مفاتيحَ أجنبيةَ ولا سرَّ محفوظاً.
            modelBuilder.Entity<LoginCaptcha>().HasIndex(c => c.TokenHash).IsUnique();
            modelBuilder.Entity<LoginCaptcha>().HasIndex(c => new { c.AccountType, c.Username, c.UsedAt })
                .HasDatabaseName("IX_LoginCaptchas_Account_User_Used");
            modelBuilder.Entity<LoginCaptcha>().HasIndex(c => c.ExpiresAt);
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.TokenHash).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.AccountType).HasMaxLength(16).IsRequired();
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.Username).HasMaxLength(100).IsRequired();
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.Op).HasMaxLength(4).IsRequired();
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.UsedIp).HasMaxLength(45);
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.ExpiresAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<LoginCaptcha>().Property(c => c.UsedAt).HasColumnType("datetime(6)");

            // الاكتشاف: البطاقة تُعرَف بعنوانها ومنفذها وماكها، والتصفيةُ دائماً
            // (الحال + آخر رؤية) — نفس المفاتيح التي يبنيها DatabaseUpgrader.
            modelBuilder.Entity<MikroTikDiscoveredDevice>()
                .HasIndex(d => new { d.Address, d.ApiPort, d.MacAddress })
                .IsUnique().HasDatabaseName("IX_MikroTikDiscovered_Address_Port_Mac");
            modelBuilder.Entity<MikroTikDiscoveredDevice>()
                .HasIndex(d => new { d.Status, d.LastSeenAt })
                .HasDatabaseName("IX_MikroTikDiscovered_Status_LastSeen");
            modelBuilder.Entity<MikroTikDiscoveredDevice>().Property(d => d.FirstSeenAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<MikroTikDiscoveredDevice>().Property(d => d.LastSeenAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<AuthLockout>().Property(l => l.UpdatedAt).HasColumnType("datetime(6)");

            // التلخيص التحليلي: لا مفاتيح أجنبية — السطر رقمٌ مشتقٌّ يُعاد بناؤه،
            // وحذفُ بطاقةٍ لا يجوز أن يعيد كتابة تاريخِ استهلاكٍ أو يمحوه بصمت.
            // الجدولان مفروضُ الاسم لأن DatabaseUpgrader يبنيهما على قاعدةٍ قائمة،
            // ولا يجوز أن يختلف الاسمُ عن نسخةٍ جديدة بـ EnsureCreated.
            modelBuilder.Entity<UsageHourly>().ToTable("UsageHourly");
            modelBuilder.Entity<UsageHourly>().Property(x => x.Id).ValueGeneratedOnAdd();
            modelBuilder.Entity<UsageHourly>().Property(x => x.BucketAt).HasColumnType("datetime");
            modelBuilder.Entity<UsageHourly>().Property(x => x.NasIp).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<UsageHourly>().Property(x => x.UpdatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<UsageHourly>()
                .HasIndex(x => new { x.BucketAt, x.ClientId, x.NasIp }).IsUnique().HasDatabaseName("UX_UsageHourly");
            modelBuilder.Entity<UsageHourly>().HasIndex(x => new { x.ClientId, x.BucketAt });
            modelBuilder.Entity<UsageHourly>().HasIndex(x => x.BucketAt);

            modelBuilder.Entity<UsageDaily>().ToTable("UsageDaily");
            modelBuilder.Entity<UsageDaily>().Property(x => x.Id).ValueGeneratedOnAdd();
            modelBuilder.Entity<UsageDaily>().Property(x => x.Day).HasColumnType("date");
            modelBuilder.Entity<UsageDaily>().Property(x => x.NasIp).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<UsageDaily>().Property(x => x.UpdatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<UsageDaily>()
                .HasIndex(x => new { x.Day, x.ClientId, x.NasIp }).IsUnique().HasDatabaseName("UX_UsageDaily");
            modelBuilder.Entity<UsageDaily>().HasIndex(x => new { x.ClientId, x.Day });
            modelBuilder.Entity<UsageDaily>().HasIndex(x => x.Day);

            // Accounts
            modelBuilder.Entity<Account>().HasIndex(a => a.Code).IsUnique();
            modelBuilder.Entity<Account>()
                .HasOne(a => a.Parent)
                .WithMany(a => a.Children)
                .HasForeignKey(a => a.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Account>().Property(a => a.OpeningBalance).HasPrecision(18, 2);
            modelBuilder.Entity<Account>().Property(a => a.CurrentBalance).HasPrecision(18, 2);

            // دفتر القيد المزدوج
            modelBuilder.Entity<JournalEntry>().HasIndex(e => e.Date);
            // مرجع القيد بصمة لا اسم: الفهرس الفريد هو الحاجز الذي يمنع رحيل القيد مرتين
            modelBuilder.Entity<JournalEntry>().HasIndex(e => e.ReferenceNumber).IsUnique();
            modelBuilder.Entity<JournalEntry>().Property(e => e.Date).HasColumnType("datetime(6)");
            modelBuilder.Entity<JournalEntryLine>().HasIndex(l => l.AccountId);
            modelBuilder.Entity<JournalEntryLine>().HasIndex(l => l.JournalEntryId);
            modelBuilder.Entity<JournalEntryLine>().Property(l => l.Debit).HasPrecision(18, 2);
            modelBuilder.Entity<JournalEntryLine>().Property(l => l.Credit).HasPrecision(18, 2);
            modelBuilder.Entity<JournalEntryLine>()
                .HasOne(l => l.JournalEntry)
                .WithMany(e => e.Lines)
                .HasForeignKey(l => l.JournalEntryId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<JournalEntryLine>()
                .HasOne(l => l.Account)
                .WithMany()
                .HasForeignKey(l => l.AccountId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<FixedAsset>().Property(a => a.PurchaseCost).HasPrecision(18, 2);
            modelBuilder.Entity<FixedAsset>().Property(a => a.CurrentBookValue).HasPrecision(18, 2);
            modelBuilder.Entity<FixedAsset>().Property(a => a.DepreciationRate).HasPrecision(9, 4);
            modelBuilder.Entity<Supplier>().Property(s => s.Balance).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxEntry>().HasIndex(e => e.CreatedAt);
            modelBuilder.Entity<CashBoxEntry>().Property(e => e.ForeignAmount).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxEntry>().Property(e => e.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<CashBoxEntry>().Property(e => e.SypAmount).HasPrecision(18, 2);

            modelBuilder.Entity<ExchangeRate>().Property(e => e.Rate).HasPrecision(18, 4);
            // سعر واحد لكل عملة في كل لحظة: إعادة تسجيل نفس التاريخ تعديلٌ لا صفٌّ ثانٍ،
            // وإلا صار «آخر سعر» معرّفاً بمن أيّهم التقطت الرحلة.
            modelBuilder.Entity<ExchangeRate>().HasIndex(e => new { e.Currency, e.EffectiveDate }).IsUnique();
            modelBuilder.Entity<ExchangeRate>().HasIndex(e => e.EffectiveDate);

            // CashBoxes
            modelBuilder.Entity<CashBox>().HasIndex(c => c.Code).IsUnique();
            modelBuilder.Entity<CashBox>().Property(c => c.Code).HasMaxLength(20);
            modelBuilder.Entity<CashBox>().Property(c => c.Name).HasMaxLength(100);
            modelBuilder.Entity<CashBox>().Property(c => c.Currency).HasMaxLength(8).IsRequired();
            modelBuilder.Entity<CashBox>().Property(c => c.Balance).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.Direction).HasMaxLength(8);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.BalanceAfter).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.Currency).HasMaxLength(8).IsRequired();
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.SourceCurrency).HasMaxLength(8);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.SourceAmount).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.SettlementRate).HasPrecision(18, 4);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.BaseAmount).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.ReferenceType).HasMaxLength(40);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.Notes).HasMaxLength(400);
            modelBuilder.Entity<CashBoxTransaction>().HasIndex(t => t.ReversesTransactionId).IsUnique();

            modelBuilder.Entity<Permission>().HasIndex(p => p.Code).IsUnique();
            modelBuilder.Entity<RolePermission>().HasIndex(rp => new { rp.Role, rp.PermissionId }).IsUnique();
            modelBuilder.Entity<UserPermission>().HasIndex(up => new { up.UserId, up.PermissionId }).IsUnique();
            modelBuilder.Entity<UserPermission>()
                .HasOne(up => up.User)
                .WithMany()
                .HasForeignKey(up => up.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<UserPermission>()
                .HasOne(up => up.Permission)
                .WithMany(p => p.UserPermissions)
                .HasForeignKey(up => up.PermissionId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<RolePermission>()
                .HasOne(rp => rp.Permission)
                .WithMany(p => p.RolePermissions)
                .HasForeignKey(rp => rp.PermissionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CashBox>().Property(c => c.Balance).HasPrecision(18, 2);
            modelBuilder.Entity<CashBox>()
                .HasOne(c => c.Account)
                .WithMany()
                .HasForeignKey(c => c.AccountId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>().Property(t => t.BalanceAfter).HasPrecision(18, 2);
            modelBuilder.Entity<CashBoxTransaction>()
                .HasOne(t => t.CashBox)
                .WithMany(c => c.Transactions)
                .HasForeignKey(t => t.CashBoxId)
                .OnDelete(DeleteBehavior.Cascade);

            // Product accounts
            modelBuilder.Entity<Product>()
                .HasOne(p => p.InventoryAccount)
                .WithMany()
                .HasForeignKey(p => p.InventoryAccountId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Product>()
                .HasOne(p => p.CostAccount)
                .WithMany()
                .HasForeignKey(p => p.CostAccountId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Product>()
                .HasOne(p => p.RevenueAccount)
                .WithMany()
                .HasForeignKey(p => p.RevenueAccountId)
                .OnDelete(DeleteBehavior.SetNull);

            // Purchase invoices
            modelBuilder.Entity<PurchaseInvoice>().HasIndex(p => p.InvoiceNumber).IsUnique();
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.SubTotal).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.Tax).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.Discount).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.Total).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.PaidAmount).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.TotalBase).HasPrecision(18, 2);
            // لقطةُ التسوية أرقامٌ لا زينة: بلا اتّساعٍ معلن تبنيها EnsureCreated
            // DECIMAL(65,30) فتخرج ستّةٌ وعشرون صفراً في كلّ ردٍّ وكلّ طبعة.
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.SettlementRate).HasPrecision(18, 4);
            modelBuilder.Entity<PurchaseInvoice>().Property(p => p.SettlementAmount).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoiceItem>().Property(p => p.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<PurchaseInvoiceItem>().Property(p => p.UnitCost).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoiceItem>().Property(p => p.LineTotal).HasPrecision(18, 2);
            // لقطةُ السطرِ أرقامٌ لا زينةٌ: بلا اتّساعٍ معلنٍ يبنيها EnsureCreated
            // DECIMAL(65,30) فتنقلبُ الليرةُ ستّةً وعشرينَ صفراً في كلِّ ردٍّ.
            modelBuilder.Entity<PurchaseInvoiceItem>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<PurchaseInvoiceItem>().Property(p => p.PriceSyp).HasPrecision(18, 2);
            modelBuilder.Entity<PurchaseInvoiceItem>()
                .HasOne(i => i.PurchaseInvoice)
                .WithMany(p => p.Items)
                .HasForeignKey(i => i.PurchaseInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            // Sales invoices
            modelBuilder.Entity<SalesInvoice>().HasIndex(p => p.InvoiceNumber).IsUnique();
            modelBuilder.Entity<SalesInvoice>().Property(p => p.SubTotal).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.Tax).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.Discount).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.Total).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.PaidAmount).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.TotalBase).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.SettlementRate).HasPrecision(18, 4);
            modelBuilder.Entity<SalesInvoice>().Property(p => p.SettlementAmount).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.UnitPrice).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.LineTotal).HasPrecision(18, 2);
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.PriceSyp).HasPrecision(18, 2);
            // التكلفةُ تُجمَّدُ بالسعرِ نفسِهِ: بطاقةٌ تتغيَّرُ غداً والصادرُ اليومَ باقٍ.
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.UnitCostSyp).HasPrecision(18, 2);
            // اليقينُ يُجمَّدُ معَ الرقمِ لا بعدَهُ: البطاقةُ تُوسَمُ أو تُنقَضُ بعدَ البيعِ،
            // والفراغُ سطرٌ لم تُسألْ بطاقَةُ ثمنِهِ — وربحُهُ معلَّقٌ لا مؤكَّدٌ.
            modelBuilder.Entity<SalesInvoiceItem>().Property(p => p.UnitCostConfidence).HasMaxLength(16);
            modelBuilder.Entity<SalesInvoiceItem>()
                .HasOne(i => i.SalesInvoice)
                .WithMany(p => p.Items)
                .HasForeignKey(i => i.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            // فاتورةُ الاشتراكِ القديمةُ وأخواتُها المالِيةُ: أُختُها الحديثةُ (SalesInvoice
            // وPurchaseInvoice وShamCashPayment) مُعلَّنةُ الاتّساعِ من قبلُ، وهذه نُسيتْ
            // فصارَ EnsureCreated يبنيها DECIMAL(65,30) — ستٌّ وعشرونَ صفراً في كلّ ردٍّ
            // JSON وكلّ CSV. السطرُ يصلحُ القاعدةَ الجديدةَ وحدها؛ القائمةُ لا يلمسُها،
            // فيمشي معها بابُ Perf:MoneyColumnsNormalized.
            modelBuilder.Entity<Invoice>().Property(p => p.SubTotal).HasPrecision(18, 2);
            modelBuilder.Entity<Invoice>().Property(p => p.Tax).HasPrecision(18, 2);
            modelBuilder.Entity<Invoice>().Property(p => p.Discount).HasPrecision(18, 2);
            modelBuilder.Entity<Invoice>().Property(p => p.Total).HasPrecision(18, 2);
            // رقمُ الفاتورةِ هو مفتاحُها على الورقةِ وفي فمِ الموظفِ، والناسخُ وحدَهُ
            // (InvoiceService.NextNumber) يعملُ «اقرأْ العدَّ ثم زِدْ» في الذاكرةِ: سطرانِ
            // في الجزءِ نفسِهِ من الثانيةِ — تجديدٌ من شاشةٍ ومؤقّتُ BillingAutomationJobُ
            // خلفَهُ — يقرآنِ العددَ نفسَهُ ويخرجانِ برقمٍ واحدٍ لفاتورتينِ، فلا يُكشفُ إلا
            // حين تُدفَعُ إحداهما فتُغلقُ الأخرى. الأختانِ الحديثتانِ مُعلَّقتا الرقمِ من
            // قبلُ، وهذا يُعلَّقُ مثلَهما. NULL يتكرّرُ بلا حدٍّ في فهرسِ MySQL الفريدِ
            // فسطورُ ما قبلَ الوسمِ لا تُقصى، والقاعدةُ القائمةُ تُفحَصُ في DatabaseUpgrader.
            // والاسمُ مسمّىً كاسمِ الترقيةِ لا مُولَّداً: لو تُرِكَ الافتراضيُّ (IX_…) لَرأى
            // المرقّعُ الفهرسَ غائباً فبنى UX_… فوقَ العمودِ نفسِهِ، ففهرسانِ متكرّرانِ
            // يُعادُ ترتيبُهُما مع كلِّ فاتورةٍ — كما سُمِّيَ UX_UsageHourly من قبلُ.
            // والطولُ مسمّىً لأنَّ القاعدةَ القديمةَ تحملُ العمودَ longtext (قيسَ سؤالُ
            // information_schema على لقطةِ المخططِ 2026-12-31): مفتاحٌ فريدٌ بلا طولٍ على
            // عمودٍ طويلٍ يردُّهُ MySQL برقمِ 1170 فلا يُبنى الفهرسُ ولا يسألُهُ أحدٌ، والعددُ
            // هنا هو عددُ المرقّعِ نفسِهِ لأنَّ مفتاحينِ مختلفينِ على عمودٍ واحدٍ فهرسانِ
            // يُدفَعُ ترتيبُهُما مع كلِّ فاتورةٍ.
            modelBuilder.Entity<Invoice>().HasIndex(i => i.InvoiceNumber).IsUnique()
                .HasDatabaseName("UX_Invoices_InvoiceNumber")
                .HasPrefixLength(64);
            modelBuilder.Entity<InvoiceItem>().Property(p => p.Price).HasPrecision(18, 2);
            modelBuilder.Entity<Payment>().Property(p => p.Amount).HasPrecision(18, 2);
            // دفعةٌ واحدة للفاتورةِ الواحدة: فهرس FK التلقائيُّ كان غيرَ فريد فيمرُّ
            // تحصيلان متزامنان على فاتورةٍ واحدة. NULL يتكرر بلا حدٍّ في MySQL،
            // فمسارُ «الدفع بلا فاتورة» لا يُقصى. القائمةُ القديمة تُبدَّل في
            // DatabaseUpgrader بعد فحص التكرارات.
            modelBuilder.Entity<Payment>().HasIndex(p => p.InvoiceId).IsUnique();
            modelBuilder.Entity<Payment>().Property(p => p.SettlementCurrency).HasMaxLength(8);
            modelBuilder.Entity<Payment>().Property(p => p.SettlementRate).HasPrecision(18, 4);
            modelBuilder.Entity<Payment>().Property(p => p.SettlementAmount).HasPrecision(18, 2);
            modelBuilder.Entity<Expense>().Property(p => p.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<Expense>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<Expense>().Property(p => p.BaseAmount).HasPrecision(18, 2);
            modelBuilder.Entity<Plan>().Property(p => p.Price).HasPrecision(18, 2);
            modelBuilder.Entity<Subscription>().Property(p => p.PaidAmount).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.BalanceBefore).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.BalanceAfter).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.CountedAmount).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.ShortageAmount).HasPrecision(18, 2);
            modelBuilder.Entity<BranchSettlement>().Property(p => p.SurplusAmount).HasPrecision(18, 2);

            // شبكة وأبراج + IPAM + موزعون
            modelBuilder.Entity<TowerSite>().HasIndex(t => t.Code).IsUnique();
            modelBuilder.Entity<TowerSite>().Property(t => t.Latitude).HasPrecision(9, 6);
            modelBuilder.Entity<TowerSite>().Property(t => t.Longitude).HasPrecision(9, 6);

            // السر مثلاً NasIdentifier/VpnIp قد يُفرغان — فهرس فريد يسمح بعدة NULL في MySQL
            modelBuilder.Entity<NasRouter>().HasIndex(n => n.NasIdentifier).IsUnique();
            modelBuilder.Entity<NasRouter>().HasIndex(n => n.VpnIp).IsUnique();
            modelBuilder.Entity<NasRouter>().HasIndex(n => n.MikroTikDeviceId).IsUnique();
            modelBuilder.Entity<NasRouter>()
                .HasOne(n => n.TowerSite)
                .WithMany(t => t.NasRouters)
                .HasForeignKey(n => n.TowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<NasRouter>()
                .HasOne(n => n.MikroTikDevice)
                .WithMany()
                .HasForeignKey(n => n.MikroTikDeviceId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<AccessPoint>().HasIndex(a => a.TowerSiteId);
            modelBuilder.Entity<AccessPoint>()
                .HasOne(a => a.TowerSite)
                .WithMany(t => t.AccessPoints)
                .HasForeignKey(a => a.TowerSiteId)
                .OnDelete(DeleteBehavior.Restrict);

            // نقطة التوزيع تُدار من شاشة: اسمُها فريدٌ لأن الفني يذكرها بالاسم وحده،
            // وحذفُ البرج يتركها بلا مرجعٍ ولا يحذفها — العلبة باقية وإن خرج البرج من الجرد.
            modelBuilder.Entity<DistributionPoint>().Property(p => p.Name).HasMaxLength(150);
            modelBuilder.Entity<DistributionPoint>().HasIndex(p => p.Name).IsUnique();
            modelBuilder.Entity<DistributionPoint>().HasIndex(p => p.TowerSiteId);
            modelBuilder.Entity<DistributionPoint>()
                .HasOne(p => p.TowerSite)
                .WithMany()
                .HasForeignKey(p => p.TowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);

            // نقطة الاستقبال انتسابٌ على بطاقة العميل لا ملكية: حذف النقطة يترك
            // العميل بلا نقطة، ولا يُمحو مشتركاً لأنه كان مأخوذاً من علبةٍ أُلغيت.
            modelBuilder.Entity<Client>().HasIndex(c => c.DistributionPointId);
            modelBuilder.Entity<Client>()
                .HasOne(c => c.DistributionPoint)
                .WithMany()
                .HasForeignKey(c => c.DistributionPointId)
                .OnDelete(DeleteBehavior.SetNull);

            // حذف العميل لا يمحو سجل عتاد CPE — يجب تحرير الجهاز أولاً
            modelBuilder.Entity<SubscriberCpe>().HasIndex(c => c.ClientId);
            modelBuilder.Entity<SubscriberCpe>().HasIndex(c => c.AccessPointId);
            modelBuilder.Entity<SubscriberCpe>()
                .HasOne(c => c.Client)
                .WithMany()
                .HasForeignKey(c => c.ClientId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SubscriberCpe>()
                .HasOne(c => c.AccessPoint)
                .WithMany(a => a.SubscriberCpes)
                .HasForeignKey(c => c.AccessPointId)
                .OnDelete(DeleteBehavior.SetNull);

            // وصلات PTP: طرفان قد يكونان برجَين مسجَّلَين أو موقعَين حرَّين.
            // حذف البرج يحرّر الوصلة ولا يحذفها — سجل الراديو يبقى للمراجعة.
            modelBuilder.Entity<PtpLink>().HasIndex(l => l.FromTowerSiteId);
            modelBuilder.Entity<PtpLink>().HasIndex(l => l.ToTowerSiteId);
            modelBuilder.Entity<PtpLink>().HasIndex(l => new { l.Status, l.LinkRole });
            modelBuilder.Entity<PtpLink>()
                .HasOne(l => l.FromTowerSite)
                .WithMany()
                .HasForeignKey(l => l.FromTowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<PtpLink>()
                .HasOne(l => l.ToTowerSite)
                .WithMany()
                .HasForeignKey(l => l.ToTowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<PtpLink>().HasIndex(l => l.FromDeviceId);
            modelBuilder.Entity<PtpLink>().HasIndex(l => l.ToDeviceId);
            modelBuilder.Entity<PtpLink>()
                .HasOne(l => l.FromDevice)
                .WithMany()
                .HasForeignKey(l => l.FromDeviceId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<PtpLink>()
                .HasOne(l => l.ToDevice)
                .WithMany()
                .HasForeignKey(l => l.ToDeviceId)
                .OnDelete(DeleteBehavior.SetNull);
            // كلمات مرور الراديو ومفاتيح الترخيص مشفّرة بنفس مُحوِّل أجهزة MikroTik
            modelBuilder.Entity<PtpLink>().Property(l => l.FromPassword).HasMaxLength(500).HasConversion(secretConverter);
            modelBuilder.Entity<PtpLink>().Property(l => l.ToPassword).HasMaxLength(500).HasConversion(secretConverter);
            modelBuilder.Entity<PtpLink>().Property(l => l.FromUnlockKey).HasMaxLength(500).HasConversion(secretConverter);
            modelBuilder.Entity<PtpLink>().Property(l => l.ToUnlockKey).HasMaxLength(500).HasConversion(secretConverter);

            // أجهزة الراديو (مرسلٌ ومستقبلٌ يمكن الدخول إليهما). كلمة المرور مشفّرة
            // كالعادة، وحذفُ البرج أو المشترك يترك البطاقة — الوصول إلى العلبة لا
            // يتعلق ببقايا وصفها. القالب المحذوف يجب أن يمنع الحذف لا أن يُسقط
            // المشغّل بصمت: بطاقةٌ بلا قالبٍ لا تعرف كيف تكلّم جهازها.
            modelBuilder.Entity<DiscoveryOwnership>().HasIndex(o => new { o.Kind, o.Identity })
                .IsUnique().HasDatabaseName("IX_DiscoveryOwnership_Identity");
            modelBuilder.Entity<DiscoveryOwnership>().HasIndex(o => new { o.Kind, o.TargetId })
                .HasDatabaseName("IX_DiscoveryOwnership_Target");

            modelBuilder.Entity<RadioDevice>().HasIndex(r => r.ManagementIp);
            modelBuilder.Entity<RadioDevice>().HasIndex(r => new { r.Status, r.Vendor });
            modelBuilder.Entity<RadioDevice>().HasIndex(r => r.TowerSiteId);
            modelBuilder.Entity<RadioDevice>().HasIndex(r => r.ParentDeviceId);
            modelBuilder.Entity<RadioDevice>().HasIndex(r => new { r.Lifecycle, r.Role });
            modelBuilder.Entity<RadioDevice>().Property(r => r.Password).HasMaxLength(500).HasConversion(secretConverter);
            modelBuilder.Entity<RadioDevice>()
                .HasOne(r => r.ParentDevice)
                .WithMany(r => r.ChildDevices)
                .HasForeignKey(r => r.ParentDeviceId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<RadioDevice>()
                .HasOne(r => r.TowerSite)
                .WithMany()
                .HasForeignKey(r => r.TowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<RadioDevice>()
                .HasOne(r => r.Client)
                .WithMany()
                .HasForeignKey(r => r.ClientId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<RadioDevice>()
                .HasOne(r => r.Template)
                .WithMany()
                .HasForeignKey(r => r.TemplateId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<RadioCommandTemplate>().HasIndex(t => t.Name).IsUnique();

            // ===== تاريخُ القياسات والتنبيهات ومصفوفةُ القدرات (المرحلة الثانية) =====
            // النموذجُ هنا هو مصدرُ الأعمدةِ والأطوالِ: المرقّعُ يضيفُ ما يسقطُ من ترقيعِ
            // جدولٍ قائم، لا ما يبنيهِ من الصفر. الأسماءُ صريحةٌ لأن الكتلةَ اليدويةَ في
            // DatabaseUpgrader تسألُ عن الفهرسِ باسمِهِ لا برسمِهِ.

            // العيّنةُ تُحذفُ بحذفِ البطاقة: تاريخُ علبةٍ لا يبقى معلَّقاً برقمٍ لا صاحبَ له.
            modelBuilder.Entity<RadioMetricSample>()
                .HasIndex(s => new { s.DeviceId, s.SampledAt })
                .IsUnique().HasDatabaseName("UX_RadioMetricSamples_Device_SampledAt");
            // الاحتفاظُ يمسحُ بالأقدمِ لا بكلِّ جدول: بلا هذا الفهرسِ يصبحُ كلُّ حذفٍ مسحاً كاملاً.
            modelBuilder.Entity<RadioMetricSample>()
                .HasIndex(s => s.SampledAt).HasDatabaseName("IX_RadioMetricSamples_SampledAt");
            modelBuilder.Entity<RadioMetricSample>()
                .HasOne(s => s.Device)
                .WithMany()
                .HasForeignKey(s => s.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<RadioAlertRule>().HasIndex(r => r.Name).IsUnique();
            modelBuilder.Entity<RadioAlertRule>()
                .HasIndex(r => new { r.Enabled, r.Metric }).HasDatabaseName("IX_RadioAlertRules_Enabled_Metric");

            // الفهرسُ الفريدُ على ActiveKey وحده: لا تنبيهَ حيَّانِ لجهازٍ بقاعدةٍ واحدة،
            // والمغلَقُ يفرغُ مفتاحَهُ فيبقى سطرُه ولا يمنعُ فتحَ آخرَ بعدَ التعافي.
            modelBuilder.Entity<RadioAlert>().HasIndex(a => a.ActiveKey).IsUnique()
                .HasDatabaseName("UX_RadioAlerts_ActiveKey");
            modelBuilder.Entity<RadioAlert>()
                .HasIndex(a => new { a.DeviceId, a.Status }).HasDatabaseName("IX_RadioAlerts_Device_Status");
            modelBuilder.Entity<RadioAlert>()
                .HasIndex(a => new { a.Status, a.StartedAt }).HasDatabaseName("IX_RadioAlerts_Status_StartedAt");
            modelBuilder.Entity<RadioAlert>().HasIndex(a => a.RuleId);
            modelBuilder.Entity<RadioAlert>()
                .HasOne(a => a.Device)
                .WithMany()
                .HasForeignKey(a => a.DeviceId)
                .OnDelete(DeleteBehavior.Cascade);
            // حذفُ القاعدةِ لا يمحو شاهداً على عطلٍ وقع: يبقى رقمُها معلَّقاً واسمُها منسوخاً في السطر.
            modelBuilder.Entity<RadioAlert>()
                .HasOne<RadioAlertRule>()
                .WithMany()
                .HasForeignKey(a => a.RuleId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<RadioFirmwareCapability>()
                .HasIndex(c => new { c.Vendor, c.Model, c.FirmwareVersion })
                .IsUnique().HasDatabaseName("UX_RadioFirmwareCapabilities_Profile");

            modelBuilder.Entity<Reseller>().HasIndex(r => r.UserId).IsUnique();
            modelBuilder.Entity<Reseller>()
                .HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Reseller>().Property(r => r.CommissionPercent).HasPrecision(5, 2);
            modelBuilder.Entity<Reseller>().Property(r => r.Balance).HasPrecision(18, 2);

            // حذف موزّع لديه حركات محفظة محمول — التاريخ المالي لا يُمس
            modelBuilder.Entity<WalletTransaction>().Property(w => w.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<WalletTransaction>().Property(w => w.BalanceAfter).HasPrecision(18, 2);
            modelBuilder.Entity<WalletTransaction>().HasIndex(w => new { w.ResellerId, w.CreatedAt });
            modelBuilder.Entity<WalletTransaction>()
                .HasOne(w => w.Reseller)
                .WithMany()
                .HasForeignKey(w => w.ResellerId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<IpPool>().HasIndex(p => p.Name).IsUnique();
            modelBuilder.Entity<IpPool>()
                .HasOne(p => p.TowerSite)
                .WithMany(t => t.IpPools)
                .HasForeignKey(p => p.TowerSiteId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<StaticIpAssignment>().HasIndex(s => s.Address).IsUnique();
            modelBuilder.Entity<StaticIpAssignment>().HasIndex(s => s.IpPoolId);
            modelBuilder.Entity<StaticIpAssignment>().HasIndex(s => s.ClientId);
            modelBuilder.Entity<StaticIpAssignment>()
                .HasOne(s => s.IpPool)
                .WithMany(p => p.Assignments)
                .HasForeignKey(s => s.IpPoolId)
                .OnDelete(DeleteBehavior.Cascade);
            // حذف العميل يحرّر العنوان الثابت تلقائياً
            modelBuilder.Entity<StaticIpAssignment>()
                .HasOne(s => s.Client)
                .WithMany()
                .HasForeignKey(s => s.ClientId)
                .OnDelete(DeleteBehavior.SetNull);

            // ربط الموزّع بالعميل والفاتورة
            modelBuilder.Entity<Client>().HasIndex(c => c.ResellerId);
            modelBuilder.Entity<Client>()
                .HasOne(c => c.Reseller)
                .WithMany()
                .HasForeignKey(c => c.ResellerId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Invoice>().HasIndex(i => i.ResellerId);
            modelBuilder.Entity<Invoice>()
                .HasOne(i => i.Reseller)
                .WithMany()
                .HasForeignKey(i => i.ResellerId)
                .OnDelete(DeleteBehavior.SetNull);

            // ==== الفروع (الطبقة الإدارية فوق الراوتر) ====
            // إعادة استخدام MikroTikDevice كـ«فرع» كان يجبر الحذف على سحب العملاء معه؛
            // الفرع مكانٌ لا جهاز، ففصله يُبقي العميل حيّاً ويترك branchId فارغاً.
            modelBuilder.Entity<Branch>().HasIndex(b => b.Code).IsUnique();
            modelBuilder.Entity<Branch>().HasIndex(b => b.City);

            // تفويض موظّف على مراكز: التفريد هو الضمان — صفّان متكرّران يضاعفان
            // مجموعة المراكز المقروءة دون أن يغيّرا النتيجة، فيُكتَشف الخلل هنا لا
            // في استعلام فلترة لاحق. الحذف تتالي: الموظّف إذا رحل رحل تفويضه معه.
            modelBuilder.Entity<UserBranchAccess>()
                .HasIndex(a => new { a.UserId, a.BranchId }).IsUnique();
            modelBuilder.Entity<UserBranchAccess>()
                .HasOne(a => a.User)
                .WithMany(u => u.BranchAccesses)
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<UserBranchAccess>()
                .HasOne(a => a.Branch)
                .WithMany()
                .HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Cascade);

            // التصفية: الرقم للوصل المطبوع، و(العهدة، الحالة) للتاريخ المالي —
            // «كم صفّى فرع دمشق هذا الشهر؟» سؤالٌ يتكرّر في كل كشف.
            modelBuilder.Entity<BranchSettlement>().HasIndex(s => s.Number).IsUnique();
            modelBuilder.Entity<BranchSettlement>().HasIndex(s => new { s.BranchId, s.Status });
            modelBuilder.Entity<BranchSettlement>().HasIndex(s => new { s.CustodianUserId, s.Status });
            modelBuilder.Entity<BranchSettlement>().HasIndex(s => s.Date);

            modelBuilder.Entity<Client>().HasIndex(c => c.BranchId);
            modelBuilder.Entity<Client>()
                .HasOne(c => c.Branch)
                .WithMany(b => b.Clients)
                .HasForeignKey(c => c.BranchId)
                .OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<TowerSite>().HasIndex(t => t.BranchId);
            modelBuilder.Entity<TowerSite>()
                .HasOne(t => t.Branch)
                .WithMany(b => b.TowerSites)
                .HasForeignKey(t => t.BranchId)
                .OnDelete(DeleteBehavior.SetNull);

            // ===== شؤون الموظفين =====
            // أطوال الأعمدة صريحة لتطابق ما يبنيه DatabaseUpgrader على قاعدة قائمة.
            modelBuilder.Entity<Employee>().Property(e => e.FullName).HasMaxLength(150).IsRequired();
            modelBuilder.Entity<Employee>().Property(e => e.NationalId).HasMaxLength(20);
            modelBuilder.Entity<Employee>().Property(e => e.Phone).HasMaxLength(30);
            modelBuilder.Entity<Employee>().Property(e => e.JobTitle).HasMaxLength(100);
            modelBuilder.Entity<Employee>().Property(e => e.Department).HasMaxLength(80);
            modelBuilder.Entity<Employee>().Property(e => e.FingerprintPin).HasMaxLength(50);
            modelBuilder.Entity<Employee>().Property(e => e.Status).HasMaxLength(20);
            modelBuilder.Entity<Employee>().Property(e => e.Notes).HasMaxLength(500);
            modelBuilder.Entity<Employee>().Property(e => e.BaseSalary).HasPrecision(18, 2);
            modelBuilder.Entity<Employee>().Property(e => e.SalaryCurrency).HasMaxLength(8);
            modelBuilder.Entity<Employee>().HasIndex(e => e.UserId).IsUnique();
            modelBuilder.Entity<Employee>()
                .HasOne(e => e.User).WithMany()
                .HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Employee>()
                .HasOne(e => e.Shift).WithMany(s => s.Employees)
                .HasForeignKey(e => e.ShiftId).OnDelete(DeleteBehavior.SetNull);
            // القسم والمدير يبقىان ربطين اختياريين: حذف قسم لا يمسح موظفيه
            modelBuilder.Entity<Employee>().HasIndex(e => e.DepartmentId);
            modelBuilder.Entity<Employee>()
                .HasOne(e => e.DepartmentRef).WithMany(d => d.Employees)
                .HasForeignKey(e => e.DepartmentId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Employee>().HasIndex(e => e.ManagerId);
            modelBuilder.Entity<Employee>()
                .HasOne(e => e.Manager).WithMany(e => e.Subordinates)
                .HasForeignKey(e => e.ManagerId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Shift>().Property(s => s.Name).HasMaxLength(80).IsRequired();
            modelBuilder.Entity<Shift>().Property(s => s.WorkDays).HasMaxLength(7);
            modelBuilder.Entity<Shift>().Property(s => s.StartTime).HasColumnType("time");
            modelBuilder.Entity<Shift>().Property(s => s.EndTime).HasColumnType("time");

            modelBuilder.Entity<AttendanceRecord>().Property(a => a.Status).HasMaxLength(20);
            modelBuilder.Entity<AttendanceRecord>().Property(a => a.Source).HasMaxLength(20);
            modelBuilder.Entity<AttendanceRecord>().Property(a => a.Notes).HasMaxLength(300);
            modelBuilder.Entity<AttendanceRecord>().HasIndex(a => new { a.EmployeeId, a.CheckDate }).IsUnique();
            modelBuilder.Entity<AttendanceRecord>().HasIndex(a => a.CheckDate);
            // يوم عمل موظف محذوف يبقى للتاريخ المالي، لذلك Restrict لا Cascade
            modelBuilder.Entity<AttendanceRecord>()
                .HasOne(a => a.Employee).WithMany(e => e.AttendanceRecords)
                .HasForeignKey(a => a.EmployeeId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<AttendanceRecord>()
                .HasOne<FingerprintDevice>().WithMany()
                .HasForeignKey(a => a.DeviceId).OnDelete(DeleteBehavior.SetNull);
            // يوم كتبته إجازة معتمدة: إلغاء الإجازة يحذف اليوم، وإلا بقي «إجازة» بلا صاحب
            modelBuilder.Entity<AttendanceRecord>().HasIndex(a => a.LeaveRequestId);
            modelBuilder.Entity<AttendanceRecord>()
                .HasOne<LeaveRequest>().WithMany()
                .HasForeignKey(a => a.LeaveRequestId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<FingerprintDevice>().Property(d => d.Name).HasMaxLength(100).IsRequired();
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.Location).HasMaxLength(150);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.Model).HasMaxLength(80);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.Protocol).HasMaxLength(20);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.IpAddress).HasMaxLength(64);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.ApiUsername).HasMaxLength(100);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.ApiPassword).HasMaxLength(500);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.SerialNumber).HasMaxLength(100);
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.LastError).HasMaxLength(300);
            // سرّ الجهاز يُخزَّن مشفّراً مثل أسرار MikroTik، ولا يظهر في أي رد
            modelBuilder.Entity<FingerprintDevice>().Property(d => d.ApiPassword).HasConversion(secretConverter);

            modelBuilder.Entity<AttendanceLog>().Property(l => l.Pin).HasMaxLength(50);
            modelBuilder.Entity<AttendanceLog>().Property(l => l.PunchType).HasMaxLength(10);
            modelBuilder.Entity<AttendanceLog>().Property(l => l.SourceLogId).HasMaxLength(100);
            // بصمة مكرَّرة من نفس الجهاز تُرفض عند إعادة السحب
            modelBuilder.Entity<AttendanceLog>().HasIndex(l => new { l.DeviceId, l.SourceLogId }).IsUnique();
            modelBuilder.Entity<AttendanceLog>().HasIndex(l => l.PunchTime);
            modelBuilder.Entity<AttendanceLog>()
                .HasOne(l => l.Device).WithMany(d => d.AttendanceLogs)
                .HasForeignKey(l => l.DeviceId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<AttendanceLog>()
                .HasOne(l => l.Employee).WithMany()
                .HasForeignKey(l => l.EmployeeId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SalaryAdjustment>().Property(a => a.Type).HasMaxLength(10);
            modelBuilder.Entity<SalaryAdjustment>().Property(a => a.Category).HasMaxLength(40);
            modelBuilder.Entity<SalaryAdjustment>().Property(a => a.Reason).HasMaxLength(250);
            modelBuilder.Entity<SalaryAdjustment>().Property(a => a.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<SalaryAdjustment>().HasIndex(a => new { a.EmployeeId, a.Date });
            modelBuilder.Entity<SalaryAdjustment>()
                .HasOne(a => a.Employee).WithMany(e => e.Adjustments)
                .HasForeignKey(a => a.EmployeeId).OnDelete(DeleteBehavior.Cascade);
            // حذف المسير يُبقي القيود بلا توزيع، فلا تضيع إضافة مسجّلة يدوياً
            modelBuilder.Entity<SalaryAdjustment>()
                .HasOne(a => a.PayrollRun).WithMany()
                .HasForeignKey(a => a.PayrollRunId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PayrollRun>().Property(r => r.Status).HasMaxLength(20);
            modelBuilder.Entity<PayrollRun>().Property(r => r.Notes).HasMaxLength(300);
            modelBuilder.Entity<PayrollRun>().Property(r => r.BaseTotal).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().Property(r => r.AdditionsTotal).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().Property(r => r.DeductionsTotal).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().Property(r => r.NetTotal).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().Property(r => r.Currency).HasMaxLength(8);
            modelBuilder.Entity<PayrollRun>().Property(r => r.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<PayrollRun>().Property(r => r.NetBase).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().Property(r => r.SettlementCurrency).HasMaxLength(8);
            modelBuilder.Entity<PayrollRun>().Property(r => r.SettlementRate).HasPrecision(18, 4);
            modelBuilder.Entity<PayrollRun>().Property(r => r.SettlementAmount).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollRun>().HasIndex(r => new { r.Year, r.Month }).IsUnique();
            modelBuilder.Entity<PayrollRun>()
                .HasOne<CashBox>().WithMany()
                .HasForeignKey(r => r.CashBoxId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<PayrollItem>().Property(i => i.BaseSalary).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollItem>().Property(i => i.Additions).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollItem>().Property(i => i.Deductions).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollItem>().Property(i => i.Net).HasPrecision(18, 2);
            modelBuilder.Entity<PayrollItem>().Property(i => i.Notes).HasMaxLength(300);
            modelBuilder.Entity<PayrollItem>().HasIndex(i => new { i.PayrollRunId, i.EmployeeId }).IsUnique();
            modelBuilder.Entity<PayrollItem>()
                .HasOne(i => i.PayrollRun).WithMany(r => r.Items)
                .HasForeignKey(i => i.PayrollRunId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PayrollItem>()
                .HasOne(i => i.Employee).WithMany()
                .HasForeignKey(i => i.EmployeeId).OnDelete(DeleteBehavior.Restrict);

            // ===== الهيكل التنظيمي والإجازات =====
            modelBuilder.Entity<Department>().Property(d => d.Code).HasMaxLength(30);
            modelBuilder.Entity<Department>().Property(d => d.Name).HasMaxLength(120).IsRequired();
            modelBuilder.Entity<Department>().Property(d => d.ManagerName).HasMaxLength(120);
            modelBuilder.Entity<Department>().Property(d => d.Description).HasMaxLength(300);
            modelBuilder.Entity<Department>().HasIndex(d => d.Code).IsUnique();
            modelBuilder.Entity<Department>().HasIndex(d => d.ParentId);
            modelBuilder.Entity<Department>().HasIndex(d => d.BranchId);
            modelBuilder.Entity<Department>()
                .HasOne(d => d.Parent).WithMany(d => d.Children)
                .HasForeignKey(d => d.ParentId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Department>()
                .HasOne(d => d.Branch).WithMany()
                .HasForeignKey(d => d.BranchId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<LeaveRequest>().Property(l => l.Type).HasMaxLength(20);
            modelBuilder.Entity<LeaveRequest>().Property(l => l.Status).HasMaxLength(20);
            modelBuilder.Entity<LeaveRequest>().Property(l => l.Reason).HasMaxLength(300);
            modelBuilder.Entity<LeaveRequest>().Property(l => l.DecisionNote).HasMaxLength(300);
            modelBuilder.Entity<LeaveRequest>().Property(l => l.Days).HasPrecision(5, 2);
            // رصيد السنة = طلبات معتمدة لموظف في مدى زمني، بلا فهرسٍ يُعيد جدول الطلبات كاملاً
            modelBuilder.Entity<LeaveRequest>().HasIndex(l => new { l.EmployeeId, l.Status });
            modelBuilder.Entity<LeaveRequest>().HasIndex(l => new { l.EmployeeId, l.StartDate });
            modelBuilder.Entity<LeaveRequest>()
                .HasOne(l => l.Employee).WithMany(e => e.Leaves)
                .HasForeignKey(l => l.EmployeeId).OnDelete(DeleteBehavior.Cascade);

            // ===== بوابة العميل: طلبات الشراء والتركيب =====
            modelBuilder.Entity<ClientOrder>().Property(o => o.OrderNumber).HasMaxLength(24).IsRequired();
            modelBuilder.Entity<ClientOrder>().Property(o => o.Status).HasMaxLength(16);
            modelBuilder.Entity<ClientOrder>().Property(o => o.Notes).HasMaxLength(1000);
            modelBuilder.Entity<ClientOrder>().Property(o => o.StaffNotes).HasMaxLength(1000);
            modelBuilder.Entity<ClientOrder>().Property(o => o.SubTotal).HasPrecision(18, 2);
            modelBuilder.Entity<ClientOrder>().Property(o => o.Total).HasPrecision(18, 2);
            modelBuilder.Entity<ClientOrder>().HasIndex(o => o.OrderNumber).IsUnique();
            // شاشة الموظف تفتح على «الجديدة أولاً»، والترتيب على عمود غير مفهرس يرتّب الجدول كله
            modelBuilder.Entity<ClientOrder>().HasIndex(o => new { o.Status, o.CreatedAt });
            modelBuilder.Entity<ClientOrder>().HasIndex(o => o.ClientId);
            modelBuilder.Entity<ClientOrder>()
                .HasOne(o => o.Client).WithMany()
                .HasForeignKey(o => o.ClientId).OnDelete(DeleteBehavior.Cascade);
            // حذف الفاتورة محاسبة لاحقة، ولا يمحو ما طلبه العميل — الشاشة تُبلَّغ بالفراغ
            modelBuilder.Entity<ClientOrder>()
                .HasOne(o => o.SalesInvoice).WithMany()
                .HasForeignKey(o => o.SalesInvoiceId).OnDelete(DeleteBehavior.SetNull);
            // اسم الموظف من التوكن لا من المتصفح، والموظف قد يُحذف بعد المعالجة
            modelBuilder.Entity<ClientOrder>()
                .HasOne(o => o.HandledUser).WithMany()
                .HasForeignKey(o => o.HandledBy).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<ClientOrderItem>().Property(i => i.ProductName).HasMaxLength(200).IsRequired();
            modelBuilder.Entity<ClientOrderItem>().Property(i => i.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<ClientOrderItem>().Property(i => i.UnitPrice).HasPrecision(18, 2);
            modelBuilder.Entity<ClientOrderItem>().Property(i => i.LineTotal).HasPrecision(18, 2);
            modelBuilder.Entity<ClientOrderItem>().HasIndex(i => i.ClientOrderId);
            modelBuilder.Entity<ClientOrderItem>()
                .HasOne(i => i.ClientOrder).WithMany(o => o.Items)
                .HasForeignKey(i => i.ClientOrderId).OnDelete(DeleteBehavior.Cascade);
            // بطاقة المادة تحذفها حذفاً حقيقياً إن لم عليها حركة بيع، فالطلب ليس حركة بيع
            modelBuilder.Entity<ClientOrderItem>()
                .HasOne(i => i.Product).WithMany()
                .HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.SetNull);

            // ===== سداد شام كاش =====
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.Number).HasMaxLength(24).IsRequired();
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.TargetType).HasMaxLength(16);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.Status).HasMaxLength(16);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.Currency).HasMaxLength(8);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.TransactionRef).HasMaxLength(80);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.ClientNotes).HasMaxLength(500);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.StaffNotes).HasMaxLength(500);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.Amount).HasPrecision(18, 2);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.AmountBase).HasPrecision(18, 2);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.DueAmount).HasPrecision(18, 2);
            modelBuilder.Entity<ShamCashPayment>().Property(p => p.ExchangeRate).HasPrecision(18, 4);
            modelBuilder.Entity<ShamCashPayment>().HasIndex(p => p.Number).IsUnique();
            // شاشة الموظف تفتح على «العالقة أولاً»: الحالة ثم الأحدث
            modelBuilder.Entity<ShamCashPayment>().HasIndex(p => new { p.Status, p.CreatedAt });
            modelBuilder.Entity<ShamCashPayment>().HasIndex(p => p.ClientId);
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.Client).WithMany()
                .HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Cascade);
            // حذف الاشتراك أو الباقة لا يمحو ما سدّده العميل — السطر يبقى شاهداً برقمه
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.Subscription).WithMany()
                .HasForeignKey(p => p.SubscriptionId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.Plan).WithMany()
                .HasForeignKey(p => p.PlanId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.SalesInvoice).WithMany()
                .HasForeignKey(p => p.SalesInvoiceId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.Payment).WithMany()
                .HasForeignKey(p => p.PaymentId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<ShamCashPayment>()
                .HasOne(p => p.HandledUser).WithMany()
                .HasForeignKey(p => p.HandledBy).OnDelete(DeleteBehavior.SetNull);

            // ===== صندوق الرسائل الخارجة =====
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Kind).HasMaxLength(16);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Provider).HasMaxLength(8);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Status).HasMaxLength(12);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.ClientName).HasMaxLength(200);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Phone).HasMaxLength(32);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.PhoneE164).HasMaxLength(20);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Body).HasMaxLength(1200);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.DedupeKey).HasMaxLength(96);
            modelBuilder.Entity<OutboxMessage>().Property(m => m.Error).HasMaxLength(400);
            // البصمة فريدةً لا «تحقّق قبل الإدراج»: الحلقتان والخِمان قد تريدان الرسالة
            // نفسها في اللحظة نفسها، والفهرس الفريد هو الجواب الوحيد الذي لا يتسابق.
            modelBuilder.Entity<OutboxMessage>().HasIndex(m => m.DedupeKey).IsUnique();
            // شاشة الموظف تفتح على «المعلّقة أولاً»: الحالة ثم الأحدث، وبعدها عدّاد الأيام.
            modelBuilder.Entity<OutboxMessage>().HasIndex(m => new { m.Status, m.CreatedAt });
            modelBuilder.Entity<OutboxMessage>().HasIndex(m => new { m.Kind, m.CreatedAt });
            // المسحُ الخلفيُّ يسألُ عن «المستحقُّ الآن» لا عن الأحدثِ: الحالةُ ثم الموعدُ.
            modelBuilder.Entity<OutboxMessage>().HasIndex(m => new { m.Status, m.NextAttemptAt });
            // حذف المشترك أو اشتراكه لا يمحو ما قُرّر إرساله: السجلّ شاهدٌ لا بندٌ في الملَف.
            modelBuilder.Entity<OutboxMessage>()
                .HasOne(m => m.Client).WithMany()
                .HasForeignKey(m => m.ClientId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<OutboxMessage>()
                .HasOne(m => m.Subscription).WithMany()
                .HasForeignKey(m => m.SubscriptionId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<OutboxMessage>()
                .HasOne(m => m.CreatedByUser).WithMany()
                .HasForeignKey(m => m.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);

            // ===== التنبيهات داخل التطبيق: خللُ برجٍ لمن حُدِّد له =====
            modelBuilder.Entity<AppNotification>().Property(n => n.Type).HasMaxLength(24);
            modelBuilder.Entity<AppNotification>().Property(n => n.Severity).HasMaxLength(12);
            modelBuilder.Entity<AppNotification>().Property(n => n.Link).HasMaxLength(200);
            modelBuilder.Entity<AppNotification>().Property(n => n.Title).HasMaxLength(200);
            modelBuilder.Entity<AppNotification>().Property(n => n.Body).HasMaxLength(600);
            modelBuilder.Entity<AppNotification>().Property(n => n.TowerName).HasMaxLength(200);
            modelBuilder.Entity<AppNotification>().Property(n => n.DeviceType).HasMaxLength(16);
            modelBuilder.Entity<AppNotification>().Property(n => n.DeviceName).HasMaxLength(200);
            modelBuilder.Entity<AppNotification>().Property(n => n.DedupeKey).HasMaxLength(96);
            // الدورةُ تدقّ كل ثوانٍ، والميتُ ميتٌ في كل دقّة: الفهرسُ الفريد هو الذي
            // يمنع ألفَ جرسٍ من انتقالٍ واحد، لا تحقّقٌ في الذاكرة يسقط بإعادة التشغيل.
            modelBuilder.Entity<AppNotification>().HasIndex(n => n.DedupeKey).IsUnique();
            // الجرسُ يقرأ ما على صاحبه أن يراه ثم الأحدث — سؤالٌ واحدٌ بكل فتحِ شاشة.
            modelBuilder.Entity<AppNotification>().HasIndex(n => new { n.UserId, n.IsRead, n.CreatedAt });
            // موظفٌ يرحل → إشعاراته ترحل معه: لا جرسَ لحسابٍ لا يقرعه أحد.
            modelBuilder.Entity<AppNotification>()
                .HasOne(n => n.User).WithMany()
                .HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AlertSubscription>().Property(s => s.EventType).HasMaxLength(24);
            // الصفرُ في TowerSiteId يعني «كل الأبراج»، وهو صريحٌ لا null حتى يُقبل عليه
            // مفتاحٌ فريد: الرجلُ والحدثُ لا يُحدَّدان مرتين بسطرين يختلفان سرّاً.
            modelBuilder.Entity<AlertSubscription>()
                .HasIndex(s => new { s.UserId, s.EventType, s.TowerSiteId }).IsUnique();
            modelBuilder.Entity<AlertSubscription>()
                .HasOne(s => s.User).WithMany()
                .HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);

            // ===== عروض السعر =====
            modelBuilder.Entity<Quotation>().Property(q => q.Number).HasMaxLength(24).IsRequired();
            modelBuilder.Entity<Quotation>().Property(q => q.Status).HasMaxLength(16);
            modelBuilder.Entity<Quotation>().Property(q => q.ClientName).HasMaxLength(200);
            modelBuilder.Entity<Quotation>().Property(q => q.Notes).HasMaxLength(1000);
            modelBuilder.Entity<Quotation>().Property(q => q.SubTotal).HasPrecision(18, 2);
            modelBuilder.Entity<Quotation>().Property(q => q.Tax).HasPrecision(18, 2);
            modelBuilder.Entity<Quotation>().Property(q => q.Discount).HasPrecision(18, 2);
            modelBuilder.Entity<Quotation>().Property(q => q.Total).HasPrecision(18, 2);
            modelBuilder.Entity<Quotation>().HasIndex(q => q.Number).IsUnique();
            modelBuilder.Entity<Quotation>().HasIndex(q => new { q.Status, q.Date });
            modelBuilder.Entity<Quotation>().HasIndex(q => q.ClientId);
            modelBuilder.Entity<Quotation>()
                .HasOne(q => q.Client).WithMany()
                .HasForeignKey(q => q.ClientId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Quotation>()
                .HasOne(q => q.SalesInvoice).WithMany()
                .HasForeignKey(q => q.SalesInvoiceId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<Quotation>()
                .HasOne(q => q.CreatedUser).WithMany()
                .HasForeignKey(q => q.CreatedBy).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<QuotationItem>().Property(i => i.ProductName).HasMaxLength(200).IsRequired();
            modelBuilder.Entity<QuotationItem>().Property(i => i.ProductCode).HasMaxLength(60);
            modelBuilder.Entity<QuotationItem>().Property(i => i.Quantity).HasPrecision(18, 3);
            modelBuilder.Entity<QuotationItem>().Property(i => i.UnitPrice).HasPrecision(18, 2);
            modelBuilder.Entity<QuotationItem>().Property(i => i.LineTotal).HasPrecision(18, 2);
            modelBuilder.Entity<QuotationItem>().HasIndex(i => i.QuotationId);
            modelBuilder.Entity<QuotationItem>()
                .HasOne(i => i.Quotation).WithMany(q => q.Items)
                .HasForeignKey(i => i.QuotationId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<QuotationItem>()
                .HasOne(i => i.Product).WithMany()
                .HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<InstallationRequest>().Property(r => r.RequestNumber).HasMaxLength(24).IsRequired();
            modelBuilder.Entity<InstallationRequest>().Property(r => r.Status).HasMaxLength(16);
            modelBuilder.Entity<InstallationRequest>().Property(r => r.ContactName).HasMaxLength(120);
            modelBuilder.Entity<InstallationRequest>().Property(r => r.Phone).HasMaxLength(40);
            modelBuilder.Entity<InstallationRequest>().Property(r => r.Address).HasMaxLength(300);
            modelBuilder.Entity<InstallationRequest>().Property(r => r.Description).HasMaxLength(1500);
            modelBuilder.Entity<InstallationRequest>().Property(r => r.StaffNotes).HasMaxLength(1000);
            modelBuilder.Entity<InstallationRequest>().HasIndex(r => r.RequestNumber).IsUnique();
            modelBuilder.Entity<InstallationRequest>().HasIndex(r => new { r.Status, r.CreatedAt });
            modelBuilder.Entity<InstallationRequest>().HasIndex(r => r.ClientId);
            modelBuilder.Entity<InstallationRequest>()
                .HasOne(r => r.Client).WithMany()
                .HasForeignKey(r => r.ClientId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<InstallationRequest>()
                .HasOne(r => r.AssignedUser).WithMany()
                .HasForeignKey(r => r.AssignedTo).OnDelete(DeleteBehavior.SetNull);

            // «AssignedTo» هو عمود الإسناد الذي تكتبه اللوحة والتقارير، لكنه لا يطابق
            // قاعدة تسمية الكفيل، فخان EF عموداً ظلّياً AssignedUserId لا يقرأه أحد:
            // التذكرة تُسنَد ثم تظهر «بلا فنّي». الربط الصريح يُسقط العمود الوهمي.
            modelBuilder.Entity<Ticket>()
                .HasOne(t => t.AssignedUser).WithMany()
                .HasForeignKey(t => t.AssignedTo).OnDelete(DeleteBehavior.SetNull);

            // ردّ العميل من بوابته بلا صف في جدول الموظفين: المفتاح الأجنبي يبقى لكن
            // العمود يسمح بـ NULL، فالحذف القديم (CASCADE على Users) لا يمس ردود العملاء.
            modelBuilder.Entity<TicketReply>().Property(r => r.Message).IsRequired();
            modelBuilder.Entity<TicketReply>()
                .HasOne(r => r.User).WithMany()
                .HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.SetNull);

            // ===== سجل دمج العملاء =====
            modelBuilder.Entity<ClientMerge>().Property(m => m.WinnerUsername).HasMaxLength(120);
            modelBuilder.Entity<ClientMerge>().Property(m => m.LoserUsername).HasMaxLength(120);
            modelBuilder.Entity<ClientMerge>().Property(m => m.LoserStatus).HasMaxLength(32);
            modelBuilder.Entity<ClientMerge>().Property(m => m.ForceReason).HasMaxLength(300);
            modelBuilder.Entity<ClientMerge>().Property(m => m.PerformedBy).HasMaxLength(80);
            modelBuilder.Entity<ClientMerge>().Property(m => m.Status).HasMaxLength(16);
            // الشاشة تفتح على آخر الدمجات، والتراجع يسأل «هل غادر هذا المغادر دمجاً؟»
            modelBuilder.Entity<ClientMerge>().HasIndex(m => m.CreatedAt);
            modelBuilder.Entity<ClientMerge>().HasIndex(m => m.LoserClientId);
            modelBuilder.Entity<ClientMerge>().HasIndex(m => m.WinnerClientId);

            modelBuilder.Entity<ClientMergeItem>().Property(i => i.TableName).HasMaxLength(64).IsRequired();
            modelBuilder.Entity<ClientMergeItem>().HasIndex(i => i.MergeId);
            // التراجع يحتاج الصفوف بجدولها، وحذف السجل يكنس بنوده معه
            modelBuilder.Entity<ClientMergeItem>()
                .HasOne<ClientMerge>().WithMany(m => m.Items)
                .HasForeignKey(i => i.MergeId).OnDelete(DeleteBehavior.Cascade);

            // ===== لقطةُ التجديدِ =====
            // لا تنقّلاتٍ هنا عمداً: الأرقامُ خريطةُ التراجعِ، وربطُها بمفاتيحَ أجنبية
            // يجعلُ حذفُ فاتورةٍ أو اشتراكٍ إما ممتنعاً بشاهدٍ قديمٍ أو ماحياً للشاهدِ
            // بصمتِ SET NULL. الحراسةُ في الخدمةِ لا في المخططِ: يُرفضُ التراجعُ مسموعاً.
            modelBuilder.Entity<SubscriptionRenewal>(b =>
            {
                b.Property(x => x.Username).HasMaxLength(120);
                b.Property(x => x.OldStatus).HasMaxLength(32);
                b.Property(x => x.NewStatus).HasMaxLength(32);
                b.Property(x => x.NewPlanName).HasMaxLength(120);
                b.Property(x => x.OldClientStatus).HasMaxLength(32);
                b.Property(x => x.OldClientPaymentStatus).HasMaxLength(32);
                b.Property(x => x.Currency).HasMaxLength(8);
                b.Property(x => x.PerformedBy).HasMaxLength(80);
                b.Property(x => x.Status).HasMaxLength(16);
                b.Property(x => x.UndoNotes).HasMaxLength(600);
                b.Property(x => x.OldPaidAmount).HasPrecision(18, 2);
                b.Property(x => x.NewPaidAmount).HasPrecision(18, 2);
                b.Property(x => x.Amount).HasPrecision(18, 2);
                // الشاشة تفتح على آخر التجديدات، والتراجعُ يسألُ «هل لهذا الاشتراكِ لقطةٌ؟»
                b.HasIndex(x => x.CreatedAt);
                b.HasIndex(x => x.SubscriptionId);
                b.HasIndex(x => x.ClientId);
                b.HasIndex(x => x.Status);
                b.HasIndex(x => x.InvoiceId);
                b.HasIndex(x => x.CashTransactionId);
            });

            modelBuilder.Entity<SubscriberImportBatch>(b =>
            {
                b.Property(x => x.Batch).HasMaxLength(16).IsRequired();
                b.Property(x => x.Status).HasMaxLength(16).IsRequired();
                b.Property(x => x.SourceSystem).HasMaxLength(40).IsRequired();
                b.Property(x => x.SourceHash).HasMaxLength(64).IsRequired();
                b.Property(x => x.CreatedBy).HasMaxLength(80);
                b.Property(x => x.UndoneBy).HasMaxLength(80);
                b.HasIndex(x => x.Batch).IsUnique();
                b.HasIndex(x => new { x.Status, x.CreatedAt });
            });

            modelBuilder.Entity<SubscriberImportRecord>(r =>
            {
                r.Property(x => x.SourceId).HasMaxLength(64).IsRequired();
                r.Property(x => x.SourceUsername).HasMaxLength(128).IsRequired();
                r.Property(x => x.AppliedUsername).HasMaxLength(128).IsRequired();
                r.Property(x => x.Status).HasMaxLength(16).IsRequired();
                r.Property(x => x.RawSpeed).HasMaxLength(64);
                r.Property(x => x.NormalizedSpeed).HasMaxLength(64).IsRequired();
                r.Property(x => x.Profile).HasMaxLength(128);
                r.Property(x => x.Category).HasMaxLength(64);
                r.Property(x => x.MaxSimUse).HasMaxLength(16);
                r.Property(x => x.BalanceRaw).HasMaxLength(64);
                r.Property(x => x.DueRaw).HasMaxLength(64);
                r.Property(x => x.Currency).HasMaxLength(8);
                r.Property(x => x.NationalIdRaw).HasMaxLength(300);
                r.Property(x => x.AddressRaw).HasMaxLength(300);
                r.Property(x => x.MatchMethod).HasMaxLength(32);
                r.Property(x => x.SourceMetadataJson).HasColumnType("TEXT");
                r.Property(x => x.SourceFingerprint).HasMaxLength(64).IsRequired();
                r.Property(x => x.RadiusSnapshotHash).HasMaxLength(64);
                r.Property(x => x.ClientSnapshotHash).HasMaxLength(64);
                r.Property(x => x.SubscriptionSnapshotHash).HasMaxLength(64);
                r.Property(x => x.PlanSnapshotHash).HasMaxLength(64);
                r.Property(x => x.LegacyBalance).HasPrecision(18, 2);
                r.Property(x => x.DueAmount).HasPrecision(18, 2);
                r.HasIndex(x => new { x.BatchId, x.SourceId }).IsUnique();
                r.HasIndex(x => new { x.SourceId, x.ClientId });
                r.HasIndex(x => x.ClientId);
                r.HasIndex(x => x.PlanId);
                r.HasIndex(x => x.SubscriptionId);
                r.HasOne(x => x.Batch).WithMany(b => b.Records)
                    .HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
                r.HasOne(x => x.Client).WithMany()
                    .HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.SetNull);
                r.HasOne(x => x.Plan).WithMany()
                    .HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.SetNull);
                r.HasOne(x => x.Subscription).WithMany()
                    .HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.SetNull);
            });
        }
    }
}