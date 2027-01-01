using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    /// <summary>
    /// رفع سرعة مدفوع: تُكتب حدٌّ أعلى في radreply مقابل مبلغ، ويُرجَع الحدّ القديم
    /// عند انتهاء المدة. ثلاث عقد لا واحدة:
    ///   1) الحدّ السابق يُحفظ حرفياً في السطر، فالرجوع يجب أن يكون إلى ما كان
    ///      مكتوباً في RADIUS لا إلى سرعة الباقة التي ربما تبدّلت أثناء الرفع.
    ///   2) المالُ يُرحَّلُ في معاملةٍ واحدةٍ (فاتورة ← دفعة ← حركة صندوق) كما في
    ///      التجديد، لئلا يقطع انصافُ الرحلة سنداً بلا قبض.
    ///   3) الرجوع التلقائي يعمل فقط حين يكون الجدولة مفعّلة؛ وحين تكون مطفأة
    ///      (نسخة تطوير على نسخة من القاعدة) تبقى الحالة Active ويُعرض «حان وقت
    ///      رجوعه» بدل أن تُكتب قاعدة راديوس حيّة بالخطأ.
    ///   4) الكتابةُ في radreply لا تمسُّ اتصالاً قائماً: الحدُّ يسري عند أول مصادقة.
    ///      فالرفعُ المدفوعُ لا يشعرُ به المشترِكُ، والرجوعُ لا يوقفُه، ما لم تُقطَعْ
    ///      الجلسةُ — لذلك يُسألُ الراوترُ وتُسمَّى الحالةُ في الجملةِ لا في «تمَّ».
    /// </summary>
    public class SpeedBoostService
    {
        /// <summary>صندوق التفعيلات نفسه الذي يستقبل تجديد الاشتراك.</summary>
        private const string CashBoxCode = "ACT";
        private const string RevenueAccountCode = "4-1-2";

        private readonly AppDbContext _db;
        private readonly RadiusService _radius;
        private readonly CashBoxService _cashBoxes;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;
        private readonly MikroTikService _mikroTik;
        private readonly DeviceControlService _control;
        private readonly ILogger<SpeedBoostService> _logger;

        // قطعُ جلسةٍ حيّةٍ من عاملٍ خلفيَّ أثرٌ ميدانيٌّ (مشترِكٌ ينقطعُ في منتصف
        // تحميلِهِ)، فلا تُرجِعِ الجدولةُ الحدَّ بالقوّةِ إلا على بابٍ يفتحه المديرُ.
        private readonly bool _kickSessionOnExpiry;

        public SpeedBoostService(AppDbContext db, RadiusService radius, CashBoxService cashBoxes,
            BranchScopeService branches, ActorScopeService actors, IConfiguration configuration = null,
            MikroTikService mikroTik = null, DeviceControlService control = null,
            ILogger<SpeedBoostService> logger = null)
        {
            _db = db;
            _radius = radius;
            _cashBoxes = cashBoxes;
            _branches = branches;
            _actors = actors;
            _mikroTik = mikroTik;
            _control = control;
            _logger = logger ?? NullLogger<SpeedBoostService>.Instance;
            _kickSessionOnExpiry = configuration?.GetValue("SpeedBoost:KickSessionOnExpiry", false) ?? false;
        }

        public async Task<(List<SpeedBoost> Items, int Total)> ListAsync(
            int? clientId = null, string status = null, string search = null,
            int page = 1, int pageSize = 25)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 25);

            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterByClient(
                _db.SpeedBoosts.Include(b => b.Client).AsNoTracking(), scope, b => b.ClientId);

            if (clientId != null) q = q.Where(b => b.ClientId == clientId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(b => b.Username.Contains(s)
                    || (b.Client != null && (b.Client.FullName.Contains(s) || b.Client.Phone.Contains(s))));
            }

            var total = await q.CountAsync();
            var items = await q.OrderByDescending(b => b.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .ToListAsync();
            return (items, total);
        }

        /// <summary>الرفع النشّط لمشترك واحد — ليعرف الموظف أن تحت يده رفعاً سارياً.</summary>
        public async Task<SpeedBoost> GetActiveAsync(int clientId)
        {
            // المعرّف يصل من المسار: بلا حارسٍ تُقرأ بطاقةُ مركزٍ جارٍ بسطرٍ واحد.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId, "رفع السرعة");
            return await _db.SpeedBoosts.AsNoTracking()
                .Where(b => b.ClientId == clientId && b.Status == "Active" && b.ExpiresAt > DateTime.Now)
                .OrderByDescending(b => b.ExpiresAt)
                .FirstOrDefaultAsync();
        }

        public async Task<(SpeedBoost Boost, PppSessionState Session)> CreateAsync(int clientId, string speed, int days,
            decimal amount, string notes, int? userId, string userName, bool applyNow = true)
        {
            if (days <= 0) days = 1;
            if (days > 365) throw new SpeedBoostRejectionException("مدة رفع السرعة لا تتجاوز سنة في عملية واحدة");
            if (amount < 0) throw new SpeedBoostRejectionException("المبلغ لا يكون سالباً");

            // الصيغة تُتحقّق هنا لا في المتصفح: «10» و«10M» و«5M/20M» كلها تقبل،
            // و«10X» تُرفض قبل أن تكتب شيئاً في RADIUS.
            string toRate;
            try
            {
                toRate = RadiusService.NormalizeRateOrThrow(speed);
            }
            catch (ArgumentException ex)
            {
                throw new SpeedBoostRejectionException(ex.Message);
            }

            if (!_radius.SharesDatabase(_db.Database.GetConnectionString()))
                throw new InvalidOperationException("رفع السرعة يحتاج RADIUS وبيانات التطبيق على قاعدة MySQL واحدة");

            var now = DateTime.Now;
            await _db.Database.OpenConnectionAsync();
            // READ COMMITTED: تحت REPEATABLE READ يقفل FOR UPDATE على صفي RADIUS
            // متجاورين فجوةً بينهما، فتموت معاملات رفعٍ لعملاء آخرين معها.
            using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var connection = (MySqlConnection)_db.Database.GetDbConnection();
            var mysqlTransaction = (MySqlTransaction)transaction.GetDbTransaction();
            Client client = null;
            string fromRate = null;
            SpeedBoost boost = null;

            try
            {
                // قفلُ العميل يمنع رفعين متزامنين له، وبعد انتظاره تُنشأ لقطة القراءة فترى أثر المعاملة السابقة.
                // لا قفلَ صفوفِ الرفع: غيابها يضع أقفال فجوات تتعارض مع إدراج رفعٍ لعميلٍ مجاور.
                client = await _db.Clients
                    .FromSqlInterpolated($"SELECT * FROM `Clients` WHERE `Id` = {clientId} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                if (client == null) throw new SpeedBoostRejectionException("العميل غير موجود");
                _branches.EnsureVisible(await _branches.CurrentAsync(), client.BranchId, "رفع السرعة");
                if (string.IsNullOrWhiteSpace(client.Username)) throw new SpeedBoostRejectionException("لا اسم مستخدم RADIUS لهذا العميل");

                // سقفُ البطاقةِ يُرفعُ كما تُمدُّ: لمسةٌ على بطاقةٍ لا سطرٌ مستقلٌّ عنها.
                // من لا يرى البطاقةَ في دفترِهِ لا يرفعُ حدَّها ولا يقبضُ ثمنَ رفعِها،
                // والحارسُ على يدِ مَن فعَّلَها — العقدُ الواحدُ لا نسخةٌ رابعةٌ تُكتبُ هنا.
                var cardOwner = await _db.Subscriptions.AsNoTracking()
                    .Where(s => s.ClientId == client.Id)
                    .OrderByDescending(s => s.EndDate)
                    .Select(s => s.ActivatedByUserId)
                    .FirstOrDefaultAsync();
                await _actors.EnsureVisibleForCurrentAsync(cardOwner,
                    ActorScopeService.SubscriptionsAll, "بطاقةُ رفعِ السرعةِ");

                var running = await _db.SpeedBoosts.AsNoTracking()
                    .FirstOrDefaultAsync(b => b.ClientId == clientId && b.Status == "Active");
                if (running != null)
                {
                    var message = running.ExpiresAt <= now
                        ? $"لديه رفعٌ سابق حان وقت رجوعه ({running.ToRate}) ولم يُسترجع بعد — شغّل الجدولة أو ألغِه قبل تسجيل رفعٍ جديد"
                        : $"لديه رفعٌ سارٍ حتى {running.ExpiresAt:yyyy-MM-dd HH:mm} ({running.ToRate}) — ألغِه قبل تسجيل رفعٍ آخر";
                    throw new SpeedBoostRejectionException(message);
                }

                CashBox box = null;
                if (amount > 0)
                {
                    // قبضُ رفع السرعة مالُ يدٍ كالتجديد: عهدةُ الفاعل أولاً إن كانت له،
                    // وإلا جيبُ التفعيلات كما كان. اختيارُ المستخدم لصندوقٍ بعينه ليس
                    // جزءاً من طلب الرفع، فاسمُ ACT يبقى الافتراضي عند غياب العهدة.
                    box = await _cashBoxes.PickReceiptBoxAsync(
                        null, client.BranchId, null, null, CashBoxCode, actorUserId: userId);
                }

                fromRate = await _radius.GetRateLimitInTransactionAsync(connection, mysqlTransaction, client.Username);
                if (string.IsNullOrWhiteSpace(fromRate))
                    throw new SpeedBoostRejectionException($"لا حدّ سرعة مسجّل لـ «{client.Username}» في RADIUS — أضف الاشتراك أولاً");

                boost = new SpeedBoost
                {
                    ClientId = client.Id,
                    Username = client.Username,
                    FromRate = fromRate,
                    ToRate = toRate,
                    Amount = amount,
                    StartsAt = now,
                    ExpiresAt = now.AddDays(days),
                    Status = "Active",
                    Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                    CreatedBy = userId,
                    CreatedByName = userName,
                    CreatedAt = now
                };

                _db.SpeedBoosts.Add(boost);
                await _db.SaveChangesAsync();

                if (amount > 0)
                    await PostMoneyAsync(boost, client, box, connection, mysqlTransaction);

                await _radius.UpdateSpeedInTransactionAsync(connection, mysqlTransaction, client.Username, toRate);
                var check = await _radius.GetRateLimitInTransactionAsync(connection, mysqlTransaction, client.Username);
                if (!string.Equals(check, toRate, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("كُتب حدّ رفع السرعة لكن قراءة التحقق أعادت قيمة مختلفة");

                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            // الكتابةُ في radreply ساريةٌ بعدُ، والفاعلُ هو قطعُ الاتصالِ: من اشترى
            // سرعةً لا يجدُها حتى تُصادقَ جلستُهُ الجديدةُ، ولا تُقطَعُ جلسةٌ والمالُ
            // لم يُقبَضْ ولا الصفوفُ مقفولةٌ بانتظارِ راوترٍ صامتٍ — فالقطعُ بعدَ الإثباتِ.
            var session = await CutLiveSessionAsync(client, client.Username, applyNow, coaAllowed: applyNow);
            WarnIfSessionStillOld(client.Username, session, fromRate, toRate, applyNow);
            return (boost, session);
        }

        /// <summary>
        /// فاتورة + دفعة + حركة صندوق، داخل المعاملة التي فتحها المستدعي، بنفس نمط
        /// تجديد الاشتراك. تُلغى كلها مع سطر الرفع إن سقطت، فلا يبقى قبضٌ بلا رفع
        /// ولا رفعٌ بلا قبض.
        /// </summary>
        private async Task PostMoneyAsync(SpeedBoost boost, Client client, CashBox box,
            MySqlConnection connection, MySqlTransaction transaction)
        {
            var invoice = new Invoice
            {
                InvoiceNumber = await InvoiceService.NextNumber(_db, "INV-BOOST", client.Id),
                ClientId = client.Id,
                SubTotal = boost.Amount,
                Tax = 0,
                Discount = 0,
                Total = boost.Amount,
                Date = DateTime.Now,
                DueDate = DateTime.Now,
                IsPaid = true,
                PaidAt = DateTime.Now,
                Status = "Paid",
                // الفاتورةُ تابعةٌ لسطرِ الرفعِ فكاتبُهُ كاتبُها — لا من فتحَ الصفحة.
                CreatedByUserId = boost.CreatedBy
            };
            _db.Invoices.Add(invoice);
            await _db.SaveChangesAsync();

            // قفل الصندوق يسبق الدفعة: إدراجُ دفعةٍ تحمل مفتاحه قبل القفل يأخذ قفلاً
            // مشتركاً، فتحاول معاملاتٌ متعددة ترقيته إلى كتابة فيموت بعضها.
            var revenue = await _db.Accounts.FirstOrDefaultAsync(a => a.Code == RevenueAccountCode && a.IsActive);
            await _cashBoxes.PostReferenceInTransactionAsync(
                box.Id, "In", boost.Amount, revenue?.Id ?? box.AccountId,
                "SpeedBoost", boost.Id,
                $"رفع سرعة — {client.FullName ?? client.Username} — {boost.ToRate} حتى {boost.ExpiresAt:yyyy-MM-dd}",
                boost.CreatedBy, connection, transaction);

            var payment = new Payment
            {
                ClientId = client.Id,
                InvoiceId = invoice.Id,
                Amount = boost.Amount,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                Notes = $"رفع سرعة مؤقت — {boost.FromRate} ← {boost.ToRate} حتى {boost.ExpiresAt:yyyy-MM-dd}",
                CashBoxId = box.Id,
                // يدُ سطرِ الرفعِ هي يدُ المالِ المصاحبِ لهُ، كما في الفاتورةِ أختِها.
                CreatedByUserId = boost.CreatedBy
            };
            _db.Payments.Add(payment);
            await _db.SaveChangesAsync();

            boost.InvoiceId = invoice.Id;
            boost.PaymentId = payment.Id;
            await _db.SaveChangesAsync();
        }

        /// <summary>
        /// إلغاء رفعٍ قبل أوانه: يعود الحدّ السابق فوراً. لا أرجاع مبلغ — فذلك
        /// عمليةٌ مالية مستقلة بشاشتها، والسطر يبقى ليشهد أن المال قُبض وأن الخدمة
        /// أُوقفت، لا ليُعاد حسابها من الأرصدة.
        /// </summary>
        public async Task<(SpeedBoost Boost, PppSessionState Session)> CancelAsync(int boostId, string byName,
            bool applyNow = true)
        {
            var boost = await _db.SpeedBoosts.AsNoTracking().FirstOrDefaultAsync(b => b.Id == boostId);
            if (boost == null) throw new SpeedBoostRejectionException("الرفع غير موجود");
            // الإلغاء يرجع حدّ مشتركٍ آخر على RADIUS: معرّفُ السجل لا يملك صاحبه بالضرورة.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), boost.ClientId, "إلغاء الرفع");
            if (boost.Status != "Active") throw new SpeedBoostRejectionException($"هذا الرفع {(boost.Status == "Cancelled" ? "ملغى سابقاً" : "منتهٍ")}");

            return await RestoreAsync(boost, byName, "Cancelled", applyNow, coaAllowed: applyNow);
        }

        /// <summary>
        /// كل رفعٍ حان وقتُه: يرجع حدّه السابق. تُنادى من عامل الجدولة فقط،
        /// فكتابتها في radreply كتابةٌ على RADIUS الحيّ.
        /// الرجوعُ وحدهُ لا يُنزلُ السقفَ عن اتصالٍ قائمٍ — فمن مضتْ مدّتُهُ يبقى
        /// مرفوعَ السرعةِ حتى يُعادَ الاتصالَ، فذلكَ تسرّبٌ لا يُسمَعُ إلا إن قلتْ
        /// كمَ منها بقيتْ جلساتُهُ. القطعُ التلقائي خلفَ SpeedBoost:KickSessionOnExpiry.
        /// </summary>
        public async Task<(int Restored, List<string> StillOnBoost)> ExpireDueAsync(string byName = "النظام")
        {
            var now = DateTime.Now;
            var due = await _db.SpeedBoosts.AsNoTracking()
                .Where(b => b.Status == "Active" && b.ExpiresAt <= now)
                .ToListAsync();

            var restored = 0;
            var stillOnBoost = new List<string>();
            foreach (var boost in due)
            {
                try
                {
                    var (row, session) = await RestoreAsync(boost, byName, "Expired",
                        applyNow: _kickSessionOnExpiry, coaAllowed: _kickSessionOnExpiry);
                    restored++;
                    if (session != PppSessionState.Dropped && session != PppSessionState.None)
                        stillOnBoost.Add($"{row.Username}={session}");
                }
                catch (Exception ex)
                {
                    // الرفع التالي لا يُبطل هذا: كلٌّ يرجع وحده، والباقي يبقى Active
                    // فيظهر في الشاشة «حان وقت رجوعه» بدل أن يُعلَّق بلا أثر.
                    // الكتابةُ إلى standard output لا تصلُ إلى سجلٍّ ولا إلى لوحةٍ — كانَ
                    // الفشلُ هنا يختفي معَ مخرجاتِ الحاويةِ ولا يسمَعُهُ أحدٌ عندَ التسرّبِ.
                    _logger.LogWarning(ex,
                        "SpeedBoost expire {BoostId} ({Username}) فشل رجوعُهُ — بقِيَ Active وعلى حدِّه المرفوعِ حتى تُرجَعَ يدوياً.",
                        boost.Id, boost.Username);
                }
            }
            return (restored, stillOnBoost);
        }

        private async Task<(SpeedBoost Boost, PppSessionState Session)> RestoreAsync(
            SpeedBoost snapshot, string byName, string newStatus, bool applyNow, bool coaAllowed)
        {
            if (!_radius.SharesDatabase(_db.Database.GetConnectionString()))
                throw new InvalidOperationException("تراجع رفع السرعة يحتاج RADIUS وبيانات التطبيق على قاعدة MySQL واحدة");

            var now = DateTime.Now;
            await _db.Database.OpenConnectionAsync();
            using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var connection = (MySqlConnection)_db.Database.GetDbConnection();
            var mysqlTransaction = (MySqlTransaction)transaction.GetDbTransaction();
            Client client = null;
            SpeedBoost boost = null;
            string username = null;

            try
            {
                client = await _db.Clients
                    .FromSqlInterpolated($"SELECT * FROM `Clients` WHERE `Id` = {snapshot.ClientId} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                boost = await _db.SpeedBoosts
                    .FromSqlInterpolated($"SELECT * FROM `SpeedBoosts` WHERE `Id` = {snapshot.Id} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                if (boost == null) throw new SpeedBoostRejectionException("الرفع غير موجود");
                if (boost.Status != "Active")
                    throw new SpeedBoostRejectionException($"هذا الرفع {(boost.Status == "Cancelled" ? "ملغى سابقاً" : "منتهٍ")}");
                if (newStatus == "Expired" && boost.ExpiresAt > now)
                    throw new SpeedBoostRejectionException("لم يحن وقت رجوع هذا الرفع بعد");

                username = client?.Username ?? boost.Username;
                var currentRate = await _radius.GetRateLimitInTransactionAsync(
                    connection, mysqlTransaction, username);
                if (!string.Equals(currentRate, boost.ToRate, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("حدّ RADIUS الحالي يختلف عن حدّ الرفع المسجّل — أُلغي الاستعادة لحماية السرعة");

                await _radius.UpdateSpeedInTransactionAsync(
                    connection, mysqlTransaction, username, boost.FromRate);
                var check = await _radius.GetRateLimitInTransactionAsync(
                    connection, mysqlTransaction, username);
                if (!string.Equals(check, boost.FromRate, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("كُتب حدّ الاستعادة لكن قراءة التحقق أعادت قيمة مختلفة");

                boost.Status = newStatus;
                boost.EndedAt = now;
                boost.EndedBy = byName;
                await _db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            // رُجِعَ السقفُ في radreply، ومن هو داخلٌ الآنَ لا يقرأُ السقفَ الجديدَ:
            // بلا قطعِ جلسةٍ يبقى المشترِكُ على حدِّهِ المرفوعِ بعدَ انتهاءِ ما دفعَ.
            var restoreSession = await CutLiveSessionAsync(
                client ?? new Client { Username = username }, username, applyNow, coaAllowed);
            WarnIfSessionStillOld(username, restoreSession, boost.ToRate, boost.FromRate, applyNow);
            return (boost, restoreSession);
        }

        /// <summary>
        /// قطعُ الجلسةِ الحيّةِ بعدَ أن أُثبِتَتِ الكتابةُ: API المايكروتيك على جهازِ
        /// العميلِ ثم Disconnect-Request إن أُذنَ به. لا قناةَ إلى الراوترِ في هذا
        /// النشرِ = لم تُقرَأْ قائمةٌ ولا خرجَتْ حزمةٌ، فهي Unknownُ لا Noneٌ — لأنَّ
        /// «لا جلسةَ لهُ» طمأنينةٌ كاذبةٌ لمن لم يسألْ أحداً.
        /// </summary>
        private async Task<PppSessionState> CutLiveSessionAsync(
            Client client, string username, bool applyNow, bool coaAllowed)
        {
            // لم نَسألِ القائمةَ ولم نقطَعْ اتصالاً: الجهلُ هو الحقيقةُ هنا، لا
            // «لا جلسةَ لهُ» — فمن لم يُقطَعْ بقِيَ على سقفِهِ القديمِ أيّاً كان.
            if (!applyNow)
                return PppSessionState.Unknown;
            if (_mikroTik == null && _control == null)
                return PppSessionState.Unknown;

            var session = await ExpirationService.KillLiveSessionsAsync(
                client, username, _mikroTik,
                ExpirationService.CoaDispatcher(coaAllowed, _control == null
                    ? null
                    : new Func<string, int?, Task>(async (user, deviceId) =>
                        await _control.DisconnectUserAsync(user, deviceId))),
                _logger);

            return session == PppSessionState.None && _mikroTik == null
                ? PppSessionState.Unknown
                : session;
        }

        private void WarnIfSessionStillOld(string username, PppSessionState session,
            string liveRate, string writtenRate, bool applyNow)
        {
            if (!applyNow || session is PppSessionState.Dropped or PppSessionState.None)
                return;
            _logger.LogWarning(
                "رفعُ سرعةِ {User}: كُتبَ {New} في RADIUS وجلستُهُ {State} — بقِيَ فعليّاً على {Old} حتى يُعادَ الاتصالَ.",
                username, writtenRate, session, liveRate);
        }

        /// <summary>
        /// الجملةُ التي تقرأُها الشاشةُ: الحدُّ الذي كُتِبَ، والحدُّ الذي يجري فعليّاً
        /// على السلكِ، ولماذا. «تمَّ رفعُ السرعةِ» وحدَها قولٌ لا يُقاسُ عليه مالٌ قُبضَ.
        /// </summary>
        internal static string RateSentence(string username, string writtenRate, string liveRate,
            bool applyNow, PppSessionState session)
        {
            var written = $"كُتِبَ حدُّ {username} ({writtenRate})";
            if (!applyNow)
                return written + " ولم تُقطَعْ جلسةٌ — السقفُ جديدٌ عند أولِ اتصالٍ، ومن هو داخلٌ الآنَ بقِيَ على " + liveRate;
            return session switch
            {
                PppSessionState.Dropped => written + " وفُصلتِ الجلسةُ الحيّةُ — اتصالُهُ التالي على " + writtenRate,
                PppSessionState.Survived => written + $" لكنَّ جلستَهُ الحيّةَ باقيةٌ على {liveRate}: لم تُفصلْ فأعِدِ الفصلَ من شاشةِ الجلساتِ أو من زرِّ الفصلِ",
                PppSessionState.Unknown => written + $" ولم تُقرَأْ قائمةُ الجلساتِ من الراوترِ — لا تَعُدَّ {username} على {writtenRate} قبلَ أن ترىَ اتصالَهُ",
                _ => written + $" ولا جلسةَ حيّةً له على الراوترِ، فهو خارجٌ الآنَ وأولُ اتصالٍ على {writtenRate}",
            };
        }

        /// <summary>سطرٌ للقراءة في الواجهة، بعلامة «حان وقت رجوعه» حين تطالب الجدولة.</summary>
        public static object ToDto(SpeedBoost b, PppSessionState? session = null) => new
        {
            id = b.Id,
            clientId = b.ClientId,
            clientName = b.Client?.FullName ?? b.Client?.Username,
            clientPhone = b.Client?.Phone,
            username = b.Username,
            fromRate = b.FromRate,
            toRate = b.ToRate,
            amount = b.Amount,
            startsAt = b.StartsAt,
            expiresAt = b.ExpiresAt,
            daysLeft = Math.Max(0, (int)(b.ExpiresAt - DateTime.Now).TotalDays),
            overdue = b.Status == "Active" && b.ExpiresAt <= DateTime.Now,
            status = b.Status,
            invoiceId = b.InvoiceId,
            paymentId = b.PaymentId,
            notes = b.Notes,
            createdByName = b.CreatedByName,
            createdAt = b.CreatedAt,
            endedAt = b.EndedAt,
            endedBy = b.EndedBy,
            // null = لم يُسألِ الراوترُ في هذه القراءةِ؛ وليستْ «لا جلسةَ».
            sessionState = session?.ToString()
        };
    }

    public sealed class SpeedBoostRejectionException : Exception
    {
        public SpeedBoostRejectionException(string message) : base(message)
        {
        }
    }
}
