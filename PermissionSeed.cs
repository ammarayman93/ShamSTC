using System;
using System.Collections.Generic;
using System.Linq;
using ISPSystem.Data;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem
{
    public static class PermissionSeed
    {
        public static void Seed(AppDbContext context)
        {
            try
            {
                EnsureTables(context);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ Permission tables ensure failed: {ex.Message}");
            }

            try
            {
                if (!context.Permissions.Any())
                {
                    var perms = BuildPermissions();
                    context.Permissions.AddRange(perms);
                    context.SaveChanges();
                    Console.WriteLine("✅ Permissions seeded");
                }
                else
                {
                    // الزيادة فقط: الأكواد الجديدة لا تصل لقاعدة قائمة لأن الكتلة أعلاه تعمل مرة واحدة فقط
                    EnsureMissingPermissions(context);
                }

                // إضافة للأزواج الناقصة فقط — يعمل عند أول إقلاع وفي كل إقلاع بعده،
                // فأكواد الصلاحيات الجديدة تُمنح للأدوار بدل أن تبقى يتيمة على قاعدة قائمة.
                SyncRolePermissions(context);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️ PermissionSeed data failed: {ex.Message}");
            }
        }

        /// <summary>إنشاء جداول الصلاحيات إن لم تكن موجودة (MySQL)</summary>
        public static void EnsureTables(AppDbContext context)
        {
            // EF قد لا يضيف جداول جديدة على قاعدة قديمة بدون migration
            context.Database.ExecuteSqlRaw(@"
CREATE TABLE IF NOT EXISTS `Permissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Code` varchar(80) NOT NULL,
  `Name` varchar(120) NOT NULL,
  `Group` varchar(40) NULL,
  `Description` varchar(250) NULL,
  `SortOrder` int NOT NULL DEFAULT 0,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_Permissions_Code` (`Code`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            context.Database.ExecuteSqlRaw(@"
CREATE TABLE IF NOT EXISTS `RolePermissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `Role` varchar(40) NOT NULL,
  `PermissionId` int NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_RolePermissions_Role_PermissionId` (`Role`,`PermissionId`),
  KEY `IX_RolePermissions_PermissionId` (`PermissionId`),
  CONSTRAINT `FK_RolePermissions_Permissions` FOREIGN KEY (`PermissionId`) REFERENCES `Permissions` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");

            context.Database.ExecuteSqlRaw(@"
CREATE TABLE IF NOT EXISTS `UserPermissions` (
  `Id` int NOT NULL AUTO_INCREMENT,
  `UserId` int NOT NULL,
  `PermissionId` int NOT NULL,
  `IsGranted` tinyint(1) NOT NULL DEFAULT 1,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `IX_UserPermissions_UserId_PermissionId` (`UserId`,`PermissionId`),
  KEY `IX_UserPermissions_PermissionId` (`PermissionId`),
  CONSTRAINT `FK_UserPermissions_Permissions` FOREIGN KEY (`PermissionId`) REFERENCES `Permissions` (`Id`) ON DELETE CASCADE,
  CONSTRAINT `FK_UserPermissions_Users` FOREIGN KEY (`UserId`) REFERENCES `Users` (`Id`) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
");
        }

        /// <summary>
        /// يضيف الأكواد الناقصة فقط — بلا تعديل أو حذف لأي صف موجود.
        /// بدون هذا، أي صلاحية تُضاف later لا تصل إلى قاعدة بيانات قائمة أبداً.
        /// </summary>
        private static void EnsureMissingPermissions(AppDbContext context)
        {
            var existing = new HashSet<string>(
                context.Permissions.Select(p => p.Code).Where(c => c != null),
                StringComparer.OrdinalIgnoreCase);

            var offset = existing.Count;
            var missing = BuildPermissions()
                .Where(p => !existing.Contains(p.Code))
                .Select((p, i) =>
                {
                    p.SortOrder = offset + i + 1;
                    return p;
                })
                .ToList();

            if (missing.Count == 0) return;

            context.Permissions.AddRange(missing);
            context.SaveChanges();
            Console.WriteLine("✅ صلاحيات جديدة أُضيفت: " + string.Join(", ", missing.Select(m => m.Code)));
        }

        private static List<Permission> BuildPermissions()
        {
            int order = 0;
            Permission P(string code, string name, string group, string desc = null)
                => new Permission
                {
                    Code = code,
                    Name = name,
                    Group = group,
                    Description = desc,
                    SortOrder = ++order
                };

            return new List<Permission>
            {
                P("clients.view", "عرض العملاء", "clients"),
                P("clients.create", "إضافة عميل", "clients"),
                P("clients.edit", "تعديل بيانات العميل", "clients"),
                P("clients.renew", "تجديد الاشتراك", "clients"),
                P("clients.speed", "تغيير السرعة", "clients"),
                P("clients.suspend", "إيقاف العميل", "clients"),
                P("clients.activate", "تفعيل العميل", "clients"),
                P("clients.password.view", "عرض كلمة المرور", "clients"),
                P("clients.password.reset", "إعادة تعيين كلمة المرور", "clients"),
                // م٤ من #422: «clients.password.reset» في الكتالوجِ هو سطرُ روابطِ
                // التفعيلِ، وبيانُهُ بيدِ الدعمِ معَ الموظفِ، أمَّا البابُ الذي يولّدُ
                // كلمةً جديدةً ويُطلِعُ عليها مرةً واحدةً كانَ نصَّ «Admin,Employee»
                // وحدَهُما، فلهُ رمزٌ لا يشاركُهُ فيهِ أحدٌ وإلا اتسعَ البابُ ليدٍ لم تكنْ
                // داخلَةً. والضبطُ بالقيمةِ المكتوبةِ يُلغي سرَّ مشتركٍ لا يعلمُهُ سواهُ،
                // وكانَ «Admin» وحدَها، فلا قالبَ يملِكُ هذا الرمزَ.
                P("clients.password.issue", "إصدار كلمة مرور جديدة للعميل وإظهارها مرة", "clients"),
                P("clients.password.set", "ضبط كلمة مرور المشترك يدويًا", "clients"),
                // م٨ من #422: منفذُ «POST /api/auth/reset-password» كانَ نصَّ «Admin»
                // وحدَهُ، ولا يُجمَعُ معَ «issue» ولا معَ «reset»: الردُّ يكشفُ الكلمةَ
                // كلَّها لمن ضغطَ الزرَّ، ورمزُ الإصدارِ بيدِ النافذةِ ورمزُ الروابطِ بيدِ
                // الدعمِ. فرمزٌ خامسٌ لا قالبَ لهُ، ومن يُسنَدْ إليهِ يُسنَدُ باسمِهِ لا بدورِهِ.
                P("clients.password.override", "إعادة تعيين قسرية لكلمة مرور الزبون وتكشفها", "clients"),
                P("clients.delete", "حذف عميل", "clients"),
                P("clients.delete.permanent", "حذف نهائي من RADIUS", "clients"),
                P("clients.status", "عرض حالة الاتصال", "clients"),
                P("clients.verify", "توثيق هوية المشترك", "clients"),
                P("clients.duplicates", "كشف العملاء المكرّرين", "clients"),
                P("clients.merge", "دمج عميلين وتراجع عن الدمج", "clients"),
                // الرجوعُ عن تجديدٍ يمحو فاتورةً ويردَّ قبضاً: لا يُمنحُ لأيِّ دورٍ في
                // هذهِ القائمةِ، فيبقى بيدِ Admin وحدهِ حتى يُسنَدَ صراحةً من شاشةِ الصلاحياتِ.
                P("clients.renew.undo", "تراجع عن تجديد اشتراك", "clients"),
                // م٤ من #422: ثلاثةُ أبوابٍ كانتْ نصَّ «Admin,Employee» — ترشيحُ الاسمِ
                // والعقدِ التاليينِ (قراءةٌ تلبسُ لباسَ الكتابةِ لأنَّ ما بعدَها POSTٌ
                // يرفضُ اللقبَ المستعملَ)، وإسنادُ المركزِ لمجموعةٍ، وتصحيحُ تاريخَي
                // الاشتراكِ. فثلاثةُ رموزٍ تُمنَحُ لقالبِ الموظفِ وحدَهُ: حفظُ يدٍ كانتْ
                // داخلَةً لا فتحُ يدٍ جديدةٍ، ولا بابٌ انفتحَ لهُ غيرُ ما كانَ مفتوحًا.
                P("clients.identifiers.view", "ترشيح اسم المستخدم ورقم العقد التاليين", "clients"),
                P("clients.branch.assign", "إسناد مركز لمجموعة عملاء", "clients"),
                P("clients.subscription.dates", "تعديل تاريخي بداية الاشتراك ونهايته", "clients"),
                // م٨ من #422: كانتْ «Admin,Employee,Support,Technician» تسمّي أربعَ أيَدٍ
                // حرفًا حرفًا على صنفِ البطاقةِ الجامعةِ (اشتراكٌ وفواتيرُ ودفعاتٌ وتذاكرُ
                // وأجهزةٌ في طلبٍ واحدٍ)، فورثَ الرمزُ الأيَدَ الأربعَ — ولا خامسةَ:
                // المحاسبُ وموظفُ المبيعاتِ لم يسمِّهُما النصُّ يومَ القرارِ فلا يقرآنِ البطاقةَ.
                P("clients.overview.view", "البطاقة الجامعة للمشترك: اشتراك وفواتير ودفعات وتذاكر وأجهزة", "clients"),
                // الاستيرادُ الجماعيُّ يكتبُ مشتركينَ بالآلةِ لا يدًا يدًا: كانَ صنفَ
                // «SubscriberImportController» كلَّهُ نصَّ «Admin» (معاينةٌ وتطبيقٌ وتراجعٌ
                // ودفعةٌ وقالبٌ وتصديرٌ)، فرمزٌ بلا قالبٍ يقرَعُهُ اليومَ أحدٌ سواها.
                P("clients.import", "استيراد المشتركين بالجملة: معاينة وتطبيق وتراجع ودفعة وقالب وتصدير", "clients"),

                P("subscriptions.view", "عرض الاشتراكات", "subscriptions"),
                // البطاقةُ تُولَدُ بيدٍ، فمن لا يملكُ الاتساعَ يقرَأُ بطاقاتِهِ وبطاقاتِ
                // ما قبلَ العمودِ (NULL). الدورُ المشرفُ يكفيهِ عمليّاً، والكودُ مكتوبٌ
                // لأنَّ شاشةَ الصلاحياتِ تُسمّي العقدَ: يُمنَحُ لمشرفِ دعمٍ أو لمديرِ فرعٍ
                // بلا رفعِهِ إلى دورِ المحاسبِ كلِّهِ.
                P("subscriptions.view.all", "عرض كل الاشتراكات لا اشتراكات تفعيله فقط", "subscriptions"),
                P("subscriptions.create", "تفعيل اشتراك جديد", "subscriptions"),
                P("subscriptions.edit", "تعديل الاشتراك", "subscriptions"),

                P("plans.view", "عرض الباقات", "plans"),
                P("plans.manage", "إدارة الباقات", "plans"),
                P("mikrotik.view", "عرض أجهزة MikroTik", "mikrotik"),
                P("mikrotik.manage", "إدارة أجهزة MikroTik", "mikrotik"),
                // الأجهزةُ تُعرَّفُ بيدِ الإدارةِ، أمَّا سطرُ المشتركِ — إنشاءً وتعديلاً
                // وسرعةً وحظراً وفصلاً — فعملُ الدعمِ اليوميُّ الذي كانَ نصُّ الأدوارِ
                // يسمّيهِ. رمزٌ لهذا البابِ وحدَهُ يُبقي اليدَينِ ولا يفتحُ ثالثةً.
                P("mikrotik.subscriber.manage", "إدارة مشتركي MikroTik", "mikrotik"),

                // م٢ من #422: بطاقةُ السيرفرِ واكتشافُها اثنا عشرَ بابًا كانتِ الإدارةَ
                // وحدَها، فتُسمَّى برمزٍ لكلِّ بابٍ ولا يُمنَحُ منها قالبٌ: من يملكُ
                // إنشاءَ البطاقةِ لا يملكُ بالضرورة حذفَها، ومن يقرأُ إعداداتِ الراوترِ
                // لا يُلحِقُهُ ببرجٍ، وسطرُ NAS المُزامَنُ هو ما يفتحُ بابَ فصلِ الجلسةِ.
                // قراءةُ الإعداداتِ رمزٌ وحدَها لأنَّ الجوابَ يحملُ اسمَ المستخدمِ في
                // سطرِ PPP، والباقي كتابةٌ تُغيّرُ هواءً أو جداولَ.
                P("mikrotik.device.create", "فتح بطاقة سيرفر MikroTik جديد", "mikrotik"),
                P("mikrotik.device.update", "تعديل بطاقة سيرفر MikroTik", "mikrotik"),
                P("mikrotik.device.delete", "حذف بطاقة سيرفر MikroTik", "mikrotik"),
                P("mikrotik.device.config.view", "قراءة إعدادات سيرفر MikroTik الخام", "mikrotik"),
                P("mikrotik.device.tower.adopt", "إبراج السيرفر وقراءة تجهيزاته إلى جرد البرج", "mikrotik"),
                P("mikrotik.nas.sync", "مزامنة سجل NAS مع الراوترات", "mikrotik"),
                P("mikrotik.discovery.sweep", "بدء مسح الشبكة لاكتشاف الأجهزة", "mikrotik"),
                P("mikrotik.discovery.probe", "فحص عنوان بعينِه قبل تسجيله", "mikrotik"),
                P("mikrotik.discovery.manual.add", "إضافة جهاز يدويًا إلى قائمة المكتشف", "mikrotik"),
                P("mikrotik.discovery.ignore", "تجاهل جهاز مكتشف", "mikrotik"),
                P("mikrotik.discovery.restore", "إرجاع جهاز مكتشف من التجاهل", "mikrotik"),
                P("mikrotik.discovery.register", "تسجيل جهاز مكتشف كبطاقة سيرفر", "mikrotik"),

                // م٧ من #422: بابُ الصنفِ في «DeviceControlController» كانَ نصَّ «Admin»
                // وحدَهُ يسمّي ثلاثَ غرفٍ — فصلُ جلسةٍ حيّةٍ بـCoA، وتغييرُ السرعةِ بفصلٍ
                // فوريٍّ لإعادةِ الربطِ، وأمرُ SSH لا يقيدهُ RouterOS API. رمزٌ واحدٌ لأنَّ
                // القائمةَ القديمةَ واحدةٌ، ولا قالبَ لهُ لأنَّ أصحابَ البابِ لم يكونوا سوى
                // الإدارةِ: من يمسكُ الفصلَ يمسكُ الهواءَ، فلا يُقسَّمُ الرمزُ إلى وهمٍ
                // يراهُ الممنوحُ ولا يغيّرُ شيئاً.
                P("mikrotik.device.control", "تحكم مباشر بالأجهزة: فصل جلسة CoA وتغيير سرعة بأثر فوري وأمر SSH", "mikrotik"),

                // م٣ من #422: قالبُ التجهيزِ والراوترُ مباشرةً خمسةُ أبوابٍ كانتِ الإدارةَ
                // وحدَها، فتُسمَّى برمزٍ لكلِّ بابٍ ولا يُمنَحُ منها قالبٌ. القالبُ ثلاثةُ
                // أبوابٍ لا واحدٌ: الحفظُ يكتبُ نصَّ الأوامرِ، والحذفُ يُخرِجُهُ من الجردِ،
                // والدفعُ يُنفِّذُهُ على جهازٍ حيٍّ — وثالثُها أخطَرُها لأنَّهُ يُرسِلُ السطورَ
                // كما كُتِبَتْ لا كما فُسِّرَتْ. وحذفُ حسابِ المشتركِ رمزٌ وحدَهُ لأنَّ
                // «mikrotik.subscriber.manage» بيدِ الدعمِ وإنشاءَ المشتركِ معهُ، أمَّا محوُ
                // السطرِ من الراوترِ فليس تصحيحَ بطاقةٍ بل إخفاءُ أثرٍ. وصفُّ السرعةِ الجديدُ
                // يمسُّ سقفَ كلِّ مشترَكٍ يقرَأُ ذلكَ الصفَّ، فبابُهُ رمزٌ لا قالبَ لهُ.
                P("mikrotik.profile.save", "حفظ قالب تجهيز MikroTik", "mikrotik"),
                P("mikrotik.profile.delete", "حذف قالب تجهيز MikroTik", "mikrotik"),
                P("mikrotik.profile.apply", "دفع قالب التجهيز إلى راوتر حيّ", "mikrotik"),
                P("mikrotik.subscriber.delete", "حذف حساب مشترك من الراوتر", "mikrotik"),
                P("mikrotik.ppp.profile.create", "إنشاء صف سرعة في الراوتر", "mikrotik"),

                // الراديو حقّان لا واحد: من يقرأ التردد لا يجب أن يطفئ القطاع. الكتابة
                // مقفولةٌ فوقَ ذلك بمفتاح Radio:Control:Enabled في الإعدادات، فلن
                // تصل إلى الهواء صلاحيةٌ وحدها.
                P("radio.view", "عرض أجهزة الراديو وقراءة إعداداتها", "network"),
                P("radio.manage", "تغيير تردد وقدرة الراديو وفصله ووصله", "network"),
                // التنبيهاتُ حقٌّ ثالثٌ لا فرعٌ من الاثنين: إطفاءُ جرسٍ باسمِ صاحِبِه قرارُ
                // مَن يراقبُ الشبكة، ولا يعني أنَّ يدَهُ على تردّدِ برجٍ أو على هوائِه.
                // والفارقُ بين «radio.manage» و«radio.alerts» هو الفرقُ بين عطلٍ يُصلَح وعملٍ يُنسَب.
                P("radio.alerts", "الاعتراف بتنبيهات الراديو وإغلاقها وتحرير قواعد الإنذار", "network"),

                // الراديوس: من يرى الجلسات يرى من متصل الآن على الشبكة، ومن يفصل
                // يقطع خدمةً حيّة — حقّان منفصلان عمداً.
                P("radius.view", "عرض جلسات RADIUS", "radius"),
                P("radius.disconnect", "فصل جلسة مشتركة", "radius"),
                P("radius.boost", "رفع سرعة مدفوع وإلغاؤه", "radius"),

                // أبوابُ التشخيصِ الثمانيةُ في RadiusController كانت نصَّ «Admin» وحدهُ،
                // فكلُّ رمزٍ منها لا يملِكُهُ قالبٌ: من يُعطِهِ يُعطِ الإدارةَ لا أكثر.
                // التفريقُ بين «view» و«apply» مقصودٌ لأنَّ أحدهُما يقرأُ من الراوترِ
                // والآخرُ يكتبُ فيهِ ثلاثَ مئةِ CoA في الدقيقة.
                P("radius.auth.probe", "استعلام مصادقة مشترك لدى خادم RADIUS", "radius"),
                P("radius.connection.test", "اختبار اتصال خادم RADIUS من اللوحة", "radius"),
                P("radius.policy.view", "عرض سياسة الجلسات المقروءة من الراوترات", "radius"),
                P("radius.policy.apply", "تطبيق سياسة الجلسات على الراوترات", "radius"),
                P("radius.reconcile.view", "عرض مطابقة الجلسات بين الراوتر وقاعدة البيانات", "radius"),
                P("radius.reconcile.apply", "إصلاح جلسات RADIUS اليتيمة من المطابقة", "radius"),
                P("radius.stale.view", "عرض الجلسات البائتة", "radius"),
                P("radius.stale.close", "إغلاق الجلسات البائتة", "radius"),

                P("ipam.view", "عرض مجمّعات العناوين", "network"),
                P("ipam.manage", "إنشاء المجمّعات وتخصيص العناوين", "network"),
                // لوحة المرور والخريطة قراءةٌ صرفة: لا تفصل أحداً ولا تكتب في RADIUS،
                // فهي حقٌّ واحد لا ثلاث، ومن يراها لا يديرها.
                P("network.monitor", "لوحة المرور وخريطة الشبكة", "network"),

                // الوصلاتُ النقطية: من يرى الشبكة يرى الوصلات، ومن يغيّرُها
                // يلمسُ فيزياءَ الهوائيات — حقّان لا واحد.
                P("ptp.view", "عرض الوصلات النقطية", "network"),
                P("ptp.manage", "إنشاء وتعديل الوصلات النقطية", "network"),

                // م٧ من #422: جردُ الشبكةِ بابٌ صنفيٌّ واحدٌ بأثنينِ وعشرينَ فعلاً — الأبراجُ
                // والراوتراتُ ونقاطُ الوصولِ ومجمّعاتُ التوزيعِ وأجهزةُ المشتركين قراءةً
                // وكتابةً وحذفاً، ونصُّهُ القديمُ «Admin,Technician». لم يُفرَّقْ بينَ قراءةٍ
                // وكتابةٍ لأنَّ القائمةَ لم تفعَلْ ذلكَ قطُّ: تقسيمُ الرمزِ كانَ يمنحُ الشاشةَ
                // خانةً لا تُغيّرُ شيئاً لأنَّ صاحبَ الرمزِ الواحدِ هو صاحبُ البابِ كلِّهِ.
                // القالبُ التقنيُّ وحدَهُ يملِكُهُ، فهيَ يدُهُ لا يدُ غيرِها.
                P("network.inventory.manage", "إدارة جرد الشبكة: أبراج وراوترات ونقاط وصول ومجمّعات توزيع وأجهزة مشتركين", "network"),

                // الفروعُ والوكلاء: من يرى الفروعَ لا يُنشِئُ فرعاً جديداً،
                // ومن يُنشِئُ فرعاً يملكُ بياناتِ الوكلاءِ أيضاً.
                P("branches.view", "عرض الفروع", "system"),
                P("branches.manage", "إدارة الفروع والوكلاء", "system"),

                // التحليل قراءةٌ من تلخيصٍ لا من الشبكة: لا يفصل أحداً ولا يلمس راوتراً.
                P("analytics.view", "لوحات التحليل والاستهلاك", "analytics"),
                // التصديرُ حقٌّ ثانٍ لا تَتمّةٌ للأوّل: اللوحةُ تُقرأُ وتُنسى في المتصفّح،
                // والملفُ يخرجُ من النظامِ إلى بريدٍ وقرصٍ ويدٍ ثالثة — فيُسجَّلُ في
                // التدقيقِ ويُمنَحُ وحده. من يرى الاستهلاكَ لا يحملُ تاريخَ السكّانِ.
                P("analytics.export", "تصدير التحليلات إلى Excel", "analytics"),
                // م٨ من #422: كانَ نصَّ «Admin» وحدَهُ في المتحكِّمِ، وبقيَ كذلكَ رمزًا —
                // أولُ بناءٍ يمسحُ ساعاتٍ ويعيدُ حسابَها من radacct، فمن يملِكُ الزرَّ يجبُ
                // أن يملِكَ القاعدةَ. لا قالبَ يقرَعُهُ اليومَ، ومن يُسنَدْ إليهِ صراحةً
                // من شاشةِ الصلاحياتِ يقرعُهُ باسمِهِ لا باسمِ دورِهِ.
                P("analytics.rebuild", "إعادة بناء نافذة الاستهلاك الملخّصة", "analytics"),

                P("invoices.view", "عرض الفواتير", "accounting"),
                // العرضُ الأوسعُ عقدٌ مستقلٌّ لا تَتمّةٌ لعرضِ المركز: الموظفُ المقيّدُ
                // يرى في «فواتير الاشتراك» ما صدرَ عن يدِهِ، والمديرُ والمحاسبُ يريانِ
                // الدفترَ كلَّهُ — المديرُ بتجاوزِ الإدارةِ في PermissionService، والمحاسبُ
                // بدورِهِ المشرفِ في IsSupervisorRole. تُمنَحُ لمحصّلٍ أو لمديرِ فرعٍ بلا
                // أن يُرفَعَ إلى دورِ المحاسبِ كلِّهِ، فمنحُ
                // «invoices.view» وحدَهُ يبقى معناه «ما فعّلْتَهُ أنتَ».
                P("invoices.view.all", "عرض كل الفواتير لا فواتير تفعيله فقط", "accounting"),
                P("invoices.create", "إنشاء فاتورة", "accounting"),
                P("invoices.pay", "سداد فاتورة", "accounting"),
                P("payments.view", "عرض الدفعات", "accounting"),
                // الدفعةُ سطرُ مالٍ بيدٍ قبضَت، فلا يُقرأُ دفترُ القيبانِ إلا بمنحٍ
                // صريحٍ أو بدورٍ مشرفٍ — كما في الفواتيرِ والاشتراكاتِ سواءً.
                P("payments.view.all", "عرض كل الدفعات لا دفعات قبضه فقط", "accounting"),
                P("payments.create", "تسجيل دفعة", "accounting"),
                P("cashboxes.view", "عرض الصناديق", "accounting"),
                P("cashboxes.manage", "إدارة الصناديق والحركات", "accounting"),
                // تصفيةُ العهدة عهدٌ لا إدارة: حاملُ الصندوق يردّ ما في يده إلى
                // الصندوق الرئيسي، ولا يفتح الصناديق ولا يحرّك عهدةَ غيره. والتراجع
                // عن تصفيةٍ قرارٌ إشرافيٌّ يبقى خارجها.
                P("cashboxes.settle", "تصفية العهدة الشخصية إلى الصندوق الرئيسي", "accounting"),
                // ثلاثُ تجاوزاتٍ كانت أسماءً في عمودِ الدورِ: «Accountant» يفتحُ عهدةَ
                // زميلٍ، وسعرُ اليومِ يُفرَضُ من الطلبِ، و«All» وكالةٌ بالنقدِ في كلِّ
                // مركزٍ. صارتْ رموزاً تُسمَّى في الشاشةِ وتُسحَبُ منها، فقرارُ «مَن يحفظُ
                // مالَ غيرِهِ» ملكُ المديرِ لا ملكُ الحرفِ الذي كتَبَهُ عندَ التوظيفِ.
                P("cashboxes.custody.override", "التقييد في عهدة موظفٍ آخر وعكس ما فيها", "accounting"),
                P("cashboxes.rate.override", "تسوية بسعر صرفٍ مخالفٍ للمسجَّل يومَ التنفيذ", "accounting"),
                P("cashboxes.scope.wide", "حركة نقدية في مركزٍ غير مركز الموظف", "accounting"),
                P("expenses.view", "عرض المصاريف", "accounting"),
                P("expenses.create", "تسجيل مصروف", "accounting"),
                // التسجيلُ قرارُ النافذةِ، أمَّا تصحيحُ السطرِ وحذفُهُ فقرارُ الدفترِ:
                // كانت «Admin,Accountant» تسمّي المحاسبَ على البابَينِ، والرمزُ يقرُّ لهُ
                // بما كانَ لهُ نصًّا ولا يزيدهُ بابًا.
                P("expenses.manage", "تعديل المصاريف وحذفها", "accounting"),
                // م٦ من #422: للنافذةِ بابانِ يكتبانِ السندَ الواحدَ — «POST /api/expenses»
                // يسمّي الموظفَ نصًّا و«POST /api/financial/expense» لا يسمّيه، فرمزٌ
                // واحدٌ لهُما كانَ يَدفَعُ يدَ الشاشةِ إلى بابٍ لم تسمِّها قائمتُهُ.
                // وحذفُ سندِ الماليةِ كانَ «Admin» وحدَهُ أضيقَ من «expenses.manage»،
                // فورثَ اسمَهُ ولا قالبَ يحمِلُهُ لأنَّ لا يدَ كانتْ لهُ سواهُ.
                P("expenses.voucher.create", "تسجيل سند صرف من صفحة المصاريف", "accounting"),
                P("expenses.voucher.delete", "حذف سند الصرف من سجل المالية", "accounting"),
                P("sales.view", "عرض المبيعات", "accounting"),
                P("sales.manage", "إدارة المبيعات", "accounting"),
                // البيعُ من النافذةِ غيرُ الفاتورةِ من الدفترِ: قائمةُ «sell» كانتْ
                // أوسعَ بيدِ موظفِ المبيعاتِ، وقائمةُ الفاتورةِ لا تسمّيه، فلا يُدمجُ
                // اسمٌ واحدٌ يفتحُ للفاتورةِ بابًا كانَ مقفولاً عليها.
                P("sales.create", "تسجيل عملية بيع", "accounting"),
                P("sales.invoice.create", "إنشاء فاتورة مبيعات", "accounting"),
                P("purchases.view", "عرض المشتريات", "accounting"),
                P("purchases.manage", "إدارة المشتريات", "accounting"),
                P("purchases.create", "تسجيل عملية شراء", "accounting"),
                P("purchases.invoice.create", "إنشاء فاتورة مشتريات", "accounting"),
                P("accounts.view", "عرض شجرة الحسابات", "accounting"),
                P("accounts.manage", "إدارة الحسابات", "accounting"),
                // الشجرةُ يحرّكُها المحاسبُ، لكنَّ قلعَ عقدةٍ منها يتركُ أثرَهُ في كلِّ
                // قيدٍ جرى عليها: كانَ نصُّ البابِ «Admin» وحدَهُ، والاسمُ الجديدُ لا
                // يُمنحُ لأحدٍ كيلا يصيرَ الحذفُ بيدِ من يملكُ التعديلَ.
                P("accounts.delete", "حذف حساب من شجرة الحسابات", "accounting"),
                // استيرادُ الدفاترِ كانَ نصَّ «Admin» في صنفِ المتحكِّمِ: لا شاشةَ تسألُ عنهُ
                // ولا يدَ تُسمَّى بهِ. صارَ رمزَيْنِ لا يمنحُ القالبُ أحدَهما — البابُ للإدارةِ
                // كما كانَ، لكنَّهُ يُفتَحُ من شاشةِ الصلاحياتِ لمَن قرَّرَ المديرُ يدَهُ،
                // والتراجعُ حقٌّ منفصلٌ لأنَّهُ محوُ قيودٍ من الدفترِ الحيِّ لا إضافةُ سطرٍ:
                // معاينةٌ لا تكتبُ، وتطبيقٌ لا يعملُ إلا بعدَ التأكيدِ، وقالبٌ للتنزيلِ.
                P("ledger.import", "معاينة دفاتر النظام القديم واستيرادها على الدفتر وتنزيل قالبه", "accounting"),
                P("ledger.import.undo", "التراجع عن دفعة استيراد كاملة وحذف قيودها", "accounting"),
                P("reports.view", "عرض التقارير", "accounting"),
                P("reports.financial", "التقارير المالية", "accounting"),
                // م٨ من #422: تقريرُ توزيعِ الموظّفينَ وأدوارِهم كانَ نصَّ «Admin» تحتَ
                // حاجزِ الصنفِ «reports.view» — يعدُّ الأسماءَ والأدوارَ، وهو أوسعُ من
                // رؤيةِ اللوائحِ. رمزٌ بلا قالبٍ يبقى بابُهُ كما كانَ يدًا واحدةً، ومن
                // يُمنَحْهُ يقرَعُهُ وحدهُ دونَ أن يقرَأَ ميزانيّةً.
                P("reports.employees.view", "تقرير توزيع الموظفين والأدوار", "accounting"),
                // الموزّعون والمحفظاتُ ثمانيةُ أبوابٍ صنفَها واحدٌ: قائمةٌ وبطاقةٌ وإنشاءٌ
                // وتعديلٌ وحذفٌ وشحنُ محفظةٍ وخصمٌ منها ودفترُها. كانَ النصُّ «Admin,Accountant»
                // يسمّي المحاسبَ على القراءةِ والكتابةِ معًا فلم يفرّقْ، فرمزٌ واحدٌ لهُ لا
                // لقراءةٍ سواهُ: تقسيمُ الرمزِ كانَ يمنحُ الشاشةَ خانةً لا تُغيّرُ سلوكًا.
                P("resellers.manage", "إدارة الموزّعين والمحفظات وحوافظها", "accounting"),

                // التسويةُ والعهدة: من يرى السجلّ لا يوافق على يدٍ فوقَه،
                // ومن يُصفّي عهدةً لا يوافقُ على تسويةِ غيرِه.
                P("settlements.view", "عرض سجل التسويات", "accounting"),
                P("settlements.manage", "اعتماد التسويات والتراجع عنها", "accounting"),

                // عروضُ الأسعارِ مالٌ قبل أن يكونَ عقدًا: من يُنشِئُها ويُلغيها
                // لا بد أن يرى ما وراءَها.
                P("quotations.view", "عرض عروض الأسعار", "accounting"),
                P("quotations.manage", "إنشاء عروض الأسعار وتعديلها", "accounting"),

                // المستودعات تُفتح من المحاسبة لا من الشبكة: الرقم المطلوب هنا رصيدٌ
                // يُباع، لا عنوانُ IP.
                P("warehouses.view", "عرض المستودعات", "stock"),
                P("warehouses.manage", "إضافة وتعديل المستودعات", "stock"),
                P("stock.view", "لوحة الأرصدة", "stock"),
                P("stock.movements", "سجل حركة المادة", "stock"),
                P("stock.transfer", "التحويل بين المستودعات", "stock"),
                // الحركةُ اليدويةُ تُخرِجُ الرصيدَ عن سببٍ، والتراجعُ عن التحويلِ يمحو
                // حركةً وقعتْ: بابانِ كانا نصَّ «Admin,Accountant» فرمزٌ واحدٌ لهما.
                P("stock.adjust", "الحركة اليدوية والتراجع عن التحويل", "stock"),
                P("stock.reconcile", "ميزان الأرصدة والترميم", "stock"),

                // م٥ من #422: رفوفُ الموادِ والمنتجاتِ كانتْ سبعةَ أبوابٍ تسمّي الأدوارَ
                // نصًّا ولا تقرأُ رمزًا، فصارَ لكلِّ بابٍ اسمٌ — لأنَّ Create أوسعُ من
                // Update يدًا (الموظفُ في الإنشاءِ لا في التعديلِ)، فرمزٌ واحدٌ لهما كانَ
                // يفتحُ التعديلَ للنافذةِ أو يقطعُ الإنشاءَ عنها. والرمزُ نقطيٌّ لا
                // واصليٌّ: حارسُ القالبِ لا يقرأُ من المنحِ إلا ما ألفَهُ، فواصلةٌ
                // واحدةٌ تُسقِطُ السطرَ من العدِّ ومن التكافؤِ صامتةً.
                P("materials.import", "استيراد المواد من نسخة ShamTechPOS", "stock"),
                P("materials.create", "إضافة مادة جديدة", "stock"),
                P("materials.update", "تعديل بيانات المادة", "stock"),
                P("materials.delete", "حذف المادة", "stock"),
                P("products.create", "إضافة منتج إلى الكتالوج", "stock"),
                P("products.update", "تعديل المنتج وأسعاره", "stock"),
                P("products.delete", "حذف المنتج أو تعطيله", "stock"),
                // حذفُ المستودعِ قرارٌ على الدفترِ كلِّهِ لا على سطرٍ فيهِ، وبابُهُ كانَ
                // «Admin» وحدَهُ فلا قالبَ يملِكُهُ بعدَ التحويلِ.
                P("warehouses.delete", "حذف المستودع أو تعطيله", "stock"),

                P("tickets.view", "عرض التذاكر", "support"),
                P("tickets.manage", "إدارة التذاكر", "support"),

                P("requests.view", "عرض طلبات العملاء", "support"),
                P("requests.manage", "معالجة طلبات العملاء", "support"),

                // الرسائلُ الخارجة سجلٌّ لا بريد: قراءتُه تعرف أرقامَ المشتركين وما
                // قُرّر أن يُقال لهم، وإقرارُ الإرسال عملٌ إداريٌّ على ذمّة موظّفٍ باسمه.
                P("messaging.view", "عرض صندوق الرسائل", "support"),
                P("messaging.manage", "إقرار الرسائل وإعادة محاولتها", "support"),

                P("hr.employees.view", "عرض الموظفين", "hr"),
                P("hr.employees.manage", "إدارة الموظفين والورديات", "hr"),
                P("hr.attendance.view", "عرض الدوام", "hr"),
                P("hr.attendance.manage", "تعديل الدوام واستيراد البصمات", "hr"),
                P("hr.payroll.view", "عرض مسير الرواتب", "hr"),
                P("hr.payroll.manage", "توليد واعتماد المسير", "hr"),
                P("hr.payroll.pay", "صرف الرواتب", "hr"),
                P("hr.devices.view", "عرض أجهزة البصمة", "hr"),
                P("hr.devices.manage", "إدارة أجهزة البصمة", "hr"),
                P("hr.departments.view", "عرض الهيكل التنظيمي", "hr"),
                P("hr.departments.manage", "إدارة الأقسام", "hr"),
                P("hr.leaves.view", "عرض الإجازات والأرصدة", "hr"),
                P("hr.leaves.manage", "تسجيل طلبات الإجازة وحذفها", "hr"),
                P("hr.leaves.approve", "اعتماد الإجازات ورفضها", "hr"),

                P("users.view", "عرض المستخدمين", "system"),
                P("users.manage", "إدارة المستخدمين والصلاحيات", "system"),
                P("audit.view", "عرض سجل التدقيق", "system"),
                P("settings.manage", "إعدادات النظام", "system"),
                P("backup.manage", "النسخ الاحتياطي", "system"),
                P("dashboard.view", "لوحة التحكم", "system"),
                // الجرسُ بابٌ وحدَهُ لا ظلٌّ للوحةِ: اللوحةُ دفترٌ فيه مالُ المركزِ،
                // والجرسُ أرقامٌ في شريطٍ أعلى. كانت قائمةُ أدوارٍ نصّيةٌ في رأسِ البابِ
                // تُقرِعُ لمن لا يفتحُ الصفحةَ، فصارَ الرمزُ يُسمَّى في الكتالوجِ حيثُ
                // تُسمَّى كلُّ بوابةٍ، ويُمنَحُ حيثُ تُمنَحُ (#15 المرحلة ٣).
                P("dashboard.notifications", "جرسُ لوحةِ القيادةِ", "system"),
            };
        }

        /// <summary>
        /// قالب صلاحيات كل دور. المصدر الوحيد للحقيقة، ويُطبَّق incrementally.
        /// </summary>
        private static Dictionary<string, string[]> DesiredRoleGrants() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Employee"] = new[]
            {
                "dashboard.view",
                // نافذةُ البيعِ هي من يقبضُ المتأخرَ ويجدّدُ قبلَ الانقطاعِ: ما يُقرَعُ
                // في الشريطِ هو ما على يدِ صاحبِهِ أن يفعلَهُ اليومَ.
                "dashboard.notifications",
                "clients.view", "clients.create", "clients.edit", "clients.renew",
                "clients.speed", "clients.activate", "clients.status",
                "clients.password.view", "clients.password.reset",
                // من يُدخل العقد يوثّق هويته؛ الدمج قرار إدارة لا موظف نافذة
                "clients.verify", "clients.duplicates",
                // م٤ من #422: أربعةُ أسطرٍ تُعادُ كتابتُها رمزًا لا هديّةً — كلُّ بابٍ
                // منها كانَ يسمّي «Employee» نصًّا، فورثَ الرمزُ يدَهُ. أمَّا «set» فليس
                // هنا: كانَ «Admin» وحدَها، ومنحُهُ للموظفِ اتساعٌ لم يطلبْهُ أحدٌ.
                "clients.identifiers.view", "clients.branch.assign",
                "clients.subscription.dates", "clients.password.issue",
                // م٨ من #422: البطاقةُ الجامعةُ كانتْ نصَّ الصنفِ يسمّي أربعَ أيَدٍ
                // حرفًا حرفًا، فها هيَ ذي في ثلاثةِ قوالبَ — والرابعةُ الإدارةُ
                // تتجاوزُ بلا منحٍ. ولا «clients.import» هنا: بابُهُ كانَ «Admin»
                // وحدَهُ، ومنحُ استيرادٍ بالآلةِ ليدِ النافذةِ اتساعٌ لم تطلبْهُ.
                "clients.overview.view",
                "plans.view",
                "subscriptions.view", "subscriptions.create",
                "tickets.view", "tickets.manage",
                "requests.view", "requests.manage",
                // النافذةُ هي التي ترحّب بالمشترك الجديد وتقرّر أنه أُرسلت له رسالة الانتهاء.
                "messaging.view", "messaging.manage",
                // نافذة البيع تسأل «كم بقي على الرف؟» قبل أن تعد، والتحويل بينها وبين
                // المستودع الرئيسي عملٌ يومي — أما الترميم فلا.
                "warehouses.view", "stock.view", "stock.movements", "stock.transfer",
                // النافذةُ تُسمّي مادَةً جديدةً على الرفِّ وتُدرِجُ منتجًا في الكتالوجِ،
                // لأنَّ قائمتَيْهِما النصيَّتينِ كانتاِ «Admin,Accountant,Employee»؛ أمَّا
                // تعديلُ البياناتِ فبقيَ للمحاسبِ لأنَّ قائمةَ البابِ لم تسمِّ Employee،
                // والحذفُ لم يُسمَّ فيهِ أحدٌ قطُّ.
                "materials.create", "products.create",
                // رفع السرعة يُباع في النافذة مثل التجديد، لكن فصل جلسة حيّة ليس قرارها.
                "radius.view", "radius.boost", "ipam.view",
                // النافذةُ تكتبُ عرضَ السعرِ وتُحوّلُهُ فاتورةً: كانتْ قائمتُهُ النصّيّةُ
                // «Admin,Accountant,Employee» فصارَ الرمزُ حارسَهُ، والمنحُ هنا تكافؤٌ
                // لا هديّةٌ — من كانَ يقرعُ البابَ يقرعُهُ، ولا بابٌ انفتحَ لهُ جديدًا.
                "quotations.manage",
                // م٦ من #422: خمسةُ أسطرٍ كانَ نصُّ أبوابِها يسمّي الموظفَ حرفيًّا —
                // بيعٌ من النافذةِ وفاتورةُ بيعٍ، وشراءٌ وفاتورةُ شراءٍ، وسندُ صرفٍ من
                // صفحةِ المصاريفِ. ولا حذفُ سندٍ هنا ولا قلعُ حسابٍ: كانا «Admin» وحدَهما.
                "sales.create", "sales.invoice.create",
                "purchases.create", "purchases.invoice.create", "expenses.voucher.create",
                // من يقبض في النافذة يردّ عهدتَه في نهاية اليوم؛ والتصفيةُ لا تفتح
                // صندوقاً ولا تُصادق على عهدة زميل — ذلك للمشرف.
                "cashboxes.settle",
            },
            ["Support"] = new[]
            {
                "dashboard.view",
                // دائرةُ الدعمِ تُجيبُ عميلاً يسألُ «لماذا انقطعَ؟» قبلَ أن يفتتحَ
                // التذكرةَ، فاشتراكٌ يوشكُ أن ينتهيَ خبرٌ يصلُ إليها أولاً.
                "dashboard.notifications",
                "clients.view", "clients.edit", "clients.renew", "clients.speed",
                "clients.suspend", "clients.activate", "clients.status",
                "clients.password.view", "clients.password.reset",
                "clients.verify", "clients.duplicates",
                // م٨ من #422: البطاقةُ الجامعةُ كانتْ نصَّ الصنفِ يسمّي الدائرةَ مع
                // النافذةِ والتقنيِّ، فورثَتِ الرمزَ — ولا استيرادَ هنا: بابُهُ «Admin».
                "clients.overview.view",
                // الدعمُ يقرأُ قائمةَ الأجهزةِ ويفصلُ مشتركًا على يدِهِ: سبعةُ أبوابٍ كانتْ
                // نصَّ «Admin,Support» في المتحكِّمِ، فليستِ القراءةُ كالكتابةِ ورمزُ
                // المشتركِ لا يمسُّ تعريفَ الجهازِ ولا الباقةَ.
                "plans.view", "mikrotik.view", "mikrotik.subscriber.manage",
                // الدعمُ يُفعّلُ الاشتراكَ ويُصحّحُ تاريخَ انتهائهِ: قائمتاهُ النصيّتانِ
                // كانتاِ «Admin,Support,SalesPerson,Employee» و«Admin,Support»، فالتحويلُ
                // إلى الرمزينِ يُبقي الأيدِيَ هي هي ولا يزيدُ عليها بابًا.
                "subscriptions.view", "subscriptions.create", "subscriptions.edit",
                "tickets.view", "tickets.manage",
                "requests.view", "requests.manage",
                // النافذةُ هي التي ترحّب بالمشترك الجديد وتقرّر أنه أُرسلت له رسالة الانتهاء.
                "messaging.view", "messaging.manage",
                // Support يعيش على «من متصل ولماذا»: يرى الجلسة ويفصلها، ولا يبيع رفعاً.
                // ولوحة المرور هي «لماذا» حين يشتكي الجميع في وقتٍ واحد.
                "radius.view", "radius.disconnect", "ipam.view", "network.monitor",
                // «لماذا هذا البيت بلا إنترنت؟» تُجاب أحياناً بتردد القطاع لا بسجل الجلسة.
                "radio.view",
                // تاريخُ الاستهلاك هو «لماذا» بالأمس: من يرد على شكوى اليوم يرى منحنى أمس.
                "analytics.view",
                // دائرةُ الإصلاح قد تحصّل تجديداً حين يعود الاشتراك: عهدتُها تُصفّى كغيرها.
                "cashboxes.settle",
            },
            ["Accountant"] = new[]
            {
                "dashboard.view",
                // سندٌ متأخرٌ واجبٌ في دفترِهِ: الجرسُ هنا لا يُقرَعُ على شيءٍ لا يراهُ.
                "dashboard.notifications",
                "clients.view",
                // الدورُ مشرفٌ في BranchScopeService فيكفيهِ ذلك عملياً، والمنحُ مكتوبٌ
                // هنا لأن الشاشةَ تُسمّي العقدَ: من يرى دفترَ المحاسبةِ كلَّهُ لا يُحجَبُ
                // عنهُ سطرٌ لأنَّهُ لم يفعّلْهُ.
                "invoices.view", "invoices.view.all", "invoices.create", "invoices.pay",
                "payments.view", "payments.view.all", "payments.create",
                "cashboxes.view", "cashboxes.manage", "cashboxes.settle",
                // المحاسبُ كان يتجاوزُ لأنَّ اسمَهُ «Accountant» في العمودِ؛ المنحُ هنا هو
                // القرارُ نفسُهُ مكتوباً: يُراجِعُ نقدةَ الشركةِ كلِّها في نهايةِ اليومَ،
                // فيدُهُ في عهدةِ غيرِهِ وبسعرِ غيرِ المسجَّلِ وعبرَ المراكزِ — لا وظيفةٌ
                // تفتِحُ ما لا تُسمِّيهِ الشاشةُ، ومن نزَعَ المديرُ رمزَهُ انغلَقَ بابُهُ.
                "cashboxes.custody.override", "cashboxes.rate.override", "cashboxes.scope.wide",
                "settlements.view",
                // اعتمادُ تسليمِ العهدةِ ورفضُهُ والتقدّمُ بها والتراجعُ عنها كانت أربعةَ
                // أبوابٍ بـ«Admin,Accountant»: المحاسبُ يوقّعُ عليها في نهايةِ اليومَ،
                // فالرمزُ يقرّ لهُ بما كانَ لهُ نصًّا ولا يفتحُ لهُ سطرًا جديدًا.
                "settlements.manage",
                "quotations.view", "quotations.manage",
                // التسجيلُ كانَ للنافذةِ مع المحاسبِ، والتصحيحُ والحذفُ للمحاسبِ وحدَهُ:
                // رمزٌ ثالثٌ يفصلُ القرارَينِ بدلَ قائمةٍ واحدةٍ تسمّي يدينِ.
                "expenses.view", "expenses.create", "expenses.manage",
                "sales.view", "sales.manage",
                "purchases.view", "purchases.manage",
                // م٦ من #422: خمسُ منحٍ لخمسةِ أبوابٍ كانَ نصُّها يسمّي المحاسبَ مع
                // النافذةِ — بيعٌ وفاتورةُ بيعٍ، وشراءٌ وفاتورةُ شراءٍ، وسندُ صرفٍ.
                // ولا الحذفانِ هنا: بابُا «accounts.delete» و«expenses.voucher.delete»
                // كانا «Admin» وحدَهُما، ومنحُهُما اتساعٌ لم يطلبْهُ نصٌّ.
                "sales.create", "sales.invoice.create",
                "purchases.create", "purchases.invoice.create", "expenses.voucher.create",
                // م٨ من #422: ثمانيةُ أبوابٍ تحتَ حاجزٍ صنفِيٍّ واحدٍ نصُّهُ يسمّي
                // المحاسبَ مع الإدارةِ — قراءةٌ وكتابةٌ وشحنُ محفظةٍ وخصمٌ منها.
                // رمزٌ واحدٌ يملِكُها كلَّها، والمنحُ هنا إقرارٌ بما كانَ لا بابٌ جديدٌ.
                "resellers.manage",
                "warehouses.view", "warehouses.manage",
                // التسويةُ اليدويةُ والتراجعُ عن التحويلِ كانا نصَّ «Admin,Accountant»،
                // فالمنحُ هنا يقرُّ بما كانَ ولا يفتحُ للمحاسبِ ميزانَ الترميمِ.
                "stock.view", "stock.movements", "stock.transfer", "stock.adjust",
                // م٥ من #422: خمسُ منحٍ لخمسةِ أبوابٍ كانَ نصُّها يسمّي المحاسبَ —
                // استيرادُ الموادِ من نسخةِ النقطةِ، وإنشاءُ مادةٍ ومنتجٍ وتعديلُهما.
                // لا الحذفُ هنا ولا في أيِّ قالبٍ: أبوابُها الثلاثةُ كانتْ «Admin» وحدَها.
                "materials.import", "materials.create", "materials.update",
                "products.create", "products.update",
                // الترميم يُعيد كتابة أرصدةً بمئات الأسطر: قرار إدارة لا محاسب،
                // ومنفذ /api/stock/reconcile مقفول على Admin كذلك.
                "accounts.view", "accounts.manage",
                "reports.view", "reports.financial",
                // الاستهلاكُ الملخّص قراءةٌ لا مال: يفسّر ذروةَ الشهر ولا يحرّك قيداً.
                "analytics.view",
                // ومن يفسّرُ الذروةَ في تقريرٍ شهريٍّ يحملُها في ملفٍ: التصديرُ هنا لا
                // يضيفُ رؤيةً لأحدٍ لم يرَ، بل يُخرجُ ما يراهُ أصلًا من النظامِ إلى يده.
                "analytics.export",
                "plans.view",
                // الدورُ مشرفٌ في BranchScopeService فيكفيهِ ذلك، والكودُ مكتوبٌ هنا
                // لأنَّ الشاشةَ تُسمّي العقدَ: من يُراجِعُ إيراداتِ الشركةِ لا يُحجَبُ
                // عنهُ سطرٌ لأنَّهُ لم يفعّلْهُ ولم يقبضْهُ.
                "subscriptions.view", "subscriptions.view.all",
                // التحويل فاتورةً يمسّ المخزون والصندوق، وصلاحيات المبيعات موجودة أصلاً هنا
                "requests.view", "requests.manage",
                // الرواتب محصورة بالإدارة والمحاسب؛ أجهزة البصمة (بيانات دخولها) للأدمن فقط
                "hr.employees.view", "hr.employees.manage",
                "hr.attendance.view", "hr.attendance.manage",
                "hr.payroll.view", "hr.payroll.manage", "hr.payroll.pay",
                // الإجازة تكتب أياماً في الدوام فتحرّك المسير، فمن يمسك المسير يمسك القرار.
                // الموظف العادي لا يرى إجازات زملائه: الطلبات تُدخل عبر إدارة الموظفين.
                "hr.departments.view", "hr.departments.manage",
                "hr.leaves.view", "hr.leaves.manage", "hr.leaves.approve",
            },
            // شاشات الشبكة كانت مفتوحة للفني بالكيان ([Authorize(Roles=...)] في الأبراج
            // والوصلات)، فصارت بالرمز: م٧ من #422 أنزلتْ نصَّ الصنفينِ فلم يبقَ للفنيِّ
            // جردُ الأبراجِ والراوتراتِ ونقاطِ الوصولِ وأجهزةِ المشتركين إلا بيدِ
            // «network.inventory.manage»، ولا الوصلاتُ النقطيةُ إلا برمزَيها القائمَينِ.
            // اليدُ هي هيَ لم تتّسعْ ولم تَضِقْ: ما كانَ داخلَ القائمةِ النصيةِ صارَ في القالبِ.
            // الفنيُّ يملك الهواء: يغيّر التردد ويفصل القطاع ويوصله في الميدان.
            // والتنبيهاتُ إليه لا إلى المدير: هو من يرى الجرسَ ثم يرفعُ يدَهُ عنهُ باسمِه،
            // ومن يطفِئُ جرساً بلا اسمٍ يُنسَبُ إليهِ يُبقِي العطلَ حيّاً في الظلام.
            // م٨ من #422: سطرٌ واحدٌ يزيدُ على القالبِ لأنَّهُ كانَ داخلَ النصِّ —
            // البطاقةُ الجامعةُ سمَّتِ الفنيَّ مع النافذةِ والدعمِ، فاليدُ هي هي.
            ["Technician"] = new[] { "dashboard.notifications", "network.monitor", "network.inventory.manage", "radio.view", "radio.manage", "radio.alerts", "ptp.view", "ptp.manage", "clients.overview.view" },
            // بقيةُ قائمةِ الأدوارِ النصّيةِ القديمةِ: «موظفُ المبيعاتِ» يقرَعُ لهُ الجرسُ
            // في الشريطِ منذُ كانَ الحاجزُ أسماءً، ولا قالبَ لهُ في الكتالوجِ. المنحُ هنا
            // مقصودٌ لا توليدٌ: الجرسُ ثمَّ الاستثناءانِ المسجَّلانِ بعدَهُ، ولا لوحةَ ولا
            // دفترَ ولا عمودَ مالٍ — لأنَّ تحويلَ الحاجزِ إلى رمزٍ يجبُ أن يُبقيَ اليدَ التي
            // تمرُّ اليومَ هي هي، ولا يفتحَ لها باباً لم تكن تعرفُ أنهُ مفتوحٌ.
            // الاستثناءُ الثانيُّ مسجَّلٌ لا مُستنبَطٌ: بابُ «POST /api/subscriptions» كانَ
            // نصَّهُ «Admin,Support,SalesPerson,Employee» يسمّي موظفَ المبيعاتِ صراحةً،
            // فمنعُ الرمزِ عنهُ يُخرِجُ يداً كانتْ داخلَةً. لا منحَ لهُ على قالبٍ ولا على
            // بابٍ لم يسمِّهِ، ولا على «subscriptions.edit» لأنَّهُ لم يكنْ في قائمتِهِ.
            // والسطرُ الثالثُ من م٦: بابُ «POST /api/sales/sell» كانَ نصُّهُ يسمّيهِ كما
            // سمَّى سبقَهُ، فورثَ «sales.create» — وأمَّا «sales.invoice.create» فلم يكنْ
            // في قائمتِهِ نصٌّ يسمّيه فلا يُمنَحُهُ، ومنحُهُ فاتورةً لم تكن بيدِهِ
            // اتساعٌ لا تكافؤٌ.
            ["SalesPerson"] = new[] { "dashboard.notifications", "subscriptions.create", "sales.create" },
        };

        /// <summary>
        /// يضيف أزواج (دور ↔ صلاحية) الناقصة فقط. لا يحذف ولا يُلغي أي منح موجود،
        /// فيعمل بأمان على قاعدة إنتاجية بعد كل إضافة أكواد صلاحيات جديدة.
        /// </summary>
        private static void SyncRolePermissions(AppDbContext context)
        {
            var byCode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in context.Permissions.ToList())
            {
                if (!string.IsNullOrWhiteSpace(p.Code)) byCode[p.Code.Trim()] = p.Id;
            }

            // مقارنةُ الأسماءِ هنا يجبُ أن تكونَ كمقارنةِ الكتالوجِ لا كحساسيّةِ الحرفِ:
            // مفتاحُ UNIQUE على (Role, PermissionId) يعملُ بأيّةِ قاعدةٍ لا تُميّزُ
            // الأحرفَ، فصفٌّ مخزَّنٌ «employee» ليس «Employee» في هذه المجموعةِ،
            // وتكرارُ البذرِ عليهِ يطلبُ إدراجَ الثاني فيصطدمُ بالمفتاحِ ويُلغي
            // مزامنةَ الصلاحياتِ كلَّها. الرسمُ المعتمدُ جهةٌ واحدةً تُقرأُ وتُكتَبُ.
            var existing = new HashSet<(string role, int permissionId)>(
                context.RolePermissions.Select(r => new { r.Role, r.PermissionId }).ToList()
                    .Select(x => (RoleKey(x.Role), x.PermissionId)));

            var added = 0;
            foreach (var (role, codes) in DesiredRoleGrants())
            {
                var key = RoleKey(role);
                foreach (var code in codes)
                {
                    if (!byCode.TryGetValue(code, out var permissionId)) continue;
                    if (existing.Contains((key, permissionId))) continue;

                    context.RolePermissions.Add(new RolePermission { Role = key, PermissionId = permissionId });
                    existing.Add((key, permissionId));
                    added++;
                }
            }

            if (added == 0) return;

            context.SaveChanges();
            Console.WriteLine($"✅ صلاحيات معيّنة للأدوار: {added}");
        }

        /// <summary>
        /// مفتاحُ الدورِ في جدولِ المنحِ: الرسمُ المعتمدُ من كتالوجِ StaffRoles، ومن
        /// ليسَ في الكتالوجِ (أسماءُ القوالبِ القديمةِ أو يدويّةُ الترميمِ) يبقى كما
        /// هو مقتصَّاً — فالحارسُ هنا يوحّدُ القراءةَ مع الكتابةِ لا يعيدُ تسميةَ
        /// ما منحَهُ أحدٌ سابقاً، والمبدأُ add-only: لا حذفُ ولا تعديلُ صفٍّ قائمٍ.
        /// </summary>
        private static string RoleKey(string raw) =>
            StaffRoles.TryCanonical(raw, out var canonical) ? canonical : (raw ?? "").Trim();
    }
}
