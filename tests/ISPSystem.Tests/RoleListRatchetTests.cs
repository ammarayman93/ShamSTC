using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using ISPSystem.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

// بلا هذا السطرِ يبقى اسمُ الصنفِ في الجامعةِ مجرَّدًا، بينما الجردُ الذي يبنى عليه
// فلترُ الطبقاتِ يسألُ عن «ISPSystem.Tests.» أمامَه: حارسٌ نصيٌّ لا يلمسُ القاعدةَ،
// فطبقته «unit» لا «db».
namespace ISPSystem.Tests;

/// <summary>
/// حارسُ العدّادِ (المرحلةُ 4أ-1 من #15): القوائمُ النصيةُ `[Authorize(Roles = "…")]`
/// كانت تُقارَنُ بسمةِ الدورِ في الطلبِ، والكتالوجُ يمنحُ بالرمزِ — فكلُّ قائمةٍ تُترَكُ
/// بلا سببٍ بابٌ لا يُغلَقُ من شاشةِ الصلاحياتِ، وكلُّ قائمةٍ تُزادُ اتساعٌ لا يراهُ أحدٌ.
/// الحارسُ لا يملكُ مستخدمًا ولا توكنًا ولا قاعدةً، فيقرَأُ النصَّ كما يفعلُ حارسُ
/// الصلاحياتِ في هذا المستودعِ: رقمٌ ساقطٌ في متحكِّمٍ يُكتشَفُ في البناءِ لا بعدَ شهرٍ.
///
/// ثلاثةُ أمورٍ تُثبَتُ هنا، لا الأمرُ الرابعُ (سريانُ الرمزِ حيًّا) فهو في طبقةِ القاعدةِ:
/// ١) العدُّ لكلُّ ملفٍ على حدةٍ، لا المجموعُ فقط: نزولُ قائمةٍ من ملفٍ وصعودُ أختِها في
///    آخرَ مجموعٌهُ صفرٌ، وهو أخطرُ ما يُسرَقُ في مراجعةٍ سريعةٍ.
/// ٢) أشكالُ القوائمِ المعروفةُ مقفلةٌ بالعضويةِ لا بالعدِّ: تغييرٌ «بريءٌ» من «Admin,Accountant» إلى
///    «Admin,Accountant,Employee» يبقي العدَّ كما هو ويمنحُ موظفًا لم يكن يقرَعُ البابَ.
/// ٣) مصفوفةُ التكافؤِ (دستورُ المالكِ): لكلِّ بابٍ في سجلِّ التحويلِ مجموعةُ الأدوارِ
///    القديمةُ مسجَّلةٌ، والمجموعةُ الفاعلةُ اليومَ — نصًّا إن بقيَ النصُّ، أو حملةُ رمزِ
///    الكتالوجِ إن تحوَّلَ — يجبُ أن تساويَها حرفيًّا. فالتوسيعُ والتضييقُ كلاهما فشلٌ،
///    والبابُ الذي تُنزَعُ حراستهُ بلا رمزٍ فشلٌ لأنَّهُ يبقى مفتوحًا لكلِّ موظفٍ.
///
/// حدودُ الأمانةِ: العدُّ يقرَأُ النصَّ لا السلوكَ، فلا يُثبِتُ أنَّ الرفضَ ٤٠٣ ولا أنَّ
/// الإدارةَ تعبرُ — إثباتُ هذينِ على بوابةٍ محوَّلةٍ يكون باختبارِ قاعدةٍ لكلِّ ملفٍ على
/// نمطِ BellPermissionTests، ويُرسَلُ مع تحويلِ البابِ لا قبلَهُ.
/// </summary>
public sealed class RoleListRatchetTests
{
    // ==================== ١) العدُّ ====================

    /// <summary>
    /// القياسُ يومَ ٢٠٢٦-١٢-٢٦ بعدَ تحويلِ أبوابِ 4أ-2: مئةٌ واثنانِ وعشرونَ قائمةً في
    /// أربعةٍ وأربعينَ ملفًا. كانت مئةٌ وخمسًا وثلاثينَ في خمسةٍ وأربعينَ، فنقصَت ثلاثَ
    /// عشرةَ قائمةً بابًا واحدًا لكلَّ تحويلٍ بلا زيادةٍ ولا نقصانٍ. الثابتُ نفسُهُ جزءٌ من
    /// الإثباتِ لأنَّ مجموعَ الجدولِ يُقاسُ عليهِ، فلا يُقلَبُ جدولٌ كاملٌ بخطإِ نسخةٍ ولصقٍ.
    ///
    /// والزيادةُ الوحيدةُ بعدَ ذلكَ القياسِ بابٌ جديدٌ لا تحويلٌ: «PUT roles/{role}» في الطورِ
    /// السابعِ — قالبُ الدورِ صارَ يُكتَبُ من الشاشةِ، فحُصِرَ بالإدارةِ بحاجزَينِ كما حُصِرَ
    /// منحُ الموظفِ، لأنَّ يدًا تحملُ «users.manage» كانتْ تكتبُ لنفسِها دورًا فيه كلُّ شيءٍ.
    ///
    /// ثمَّ الدفعةُ الثانيةُ من الطورِ ٤ب: تسعةَ عشرَ بابًا من مالٍ وأجهزةٍ واشتراكاتٍ
    /// وعروضِ أسعارٍ وتسوياتٍ وصناديقَ ودمجِ هويَّاتٍ، فمئةٌ وأربعةٌ في اثنينِ وأربعينَ
    /// ملفًا. لم تَنقُصْ عشرونَ لأنَّ ثلاثةَ أبوابٍ قرَأَها القياسُ وتركَها: رمزُها أوسعُ
    /// من قائمتِها (Quotations/Delete، Subscriptions/NormalizeExpiryTime) أو يحمِلُهُ بابٌ
    /// آخرُ بلا قائمةٍ (Payments/Pay)، فنزْعُ القائمةِ كانَ يوسّعُ لا يُساوي. تلكَ الثلاثةُ
    /// في «DoubleGuardedDoors» لا في السجلِّ، فلا «تنظيفٌ» لاحقٌ يقرّبُها.
    ///
    /// ثمَّ الطورُ ٥: أربعةَ عشرَ بابًا قرَأَ رمزَهُ، اثنا عشرَ منها أسقطَ قائمتَهُ النصيَّةَ
    /// فبقيتِ التسعونَ والاثنتانِ في واحدٍ وأربعينَ ملفًا. توزيعُ الساقطةِ: الفروعُ خمسةٌ
    /// (كانتِ administrationُ وحدَها تقرَعُها، و«branches.manage» لا يملِكُهُ قالبٌ فيبقى
    /// البابُ بيدِ الإدارةِ)، والعُهدُ اثنانِ والعملاءُ ثلاثةٌ (تعليقٌ وتفعيلٌ وحذفٌ نهائيٌّ)
    /// والماليةُ واحدةٌ والمدفوعاتُ واحدةٌ. والبابانِ الباقيانِ أبقَيا قائمتَهُما فوقَ رمزِهِما:
    /// «Clients/GetPassword» و«Tickets/UpdateStatus» — رمزُ كلٍّ منهما أوسعُ من أصحابِ البابِ
    /// (كلاهما في قالبَيِ الدعمِ والموظفِ، والأولُ للإدارةِ وحدَها والثاني للدعمِ معها)،
    /// فالحارسُ يقرؤُهُما في «DoubleGuardedDoors» ولا يحذفُهُما.
    ///
    /// ثمَّ الدفعةُ الرابعةُ من الطورِ ٤ (٢٠٢٦-١٢-٢٨): خمسةَ عشرَ بابًا للمالِ والأجهزةِ
    /// والمخزونِ — سبعةُ أبوابِ مشتركٍ في «MikroTikController» برمزٍ لا يملِكُهُ إلا الدعمُ
    /// مع الإدارةِ، وثلاثةُ أبوابِ سندِ صرفٍ برمزٍ جديدٍ للمحاسبِ، وثلاثةُ أبوابِ رصيدٍ
    /// يدويٍّ، وحذفُ فاتورةِ شراءٍ وحذفُ فاتورةِ بيعٍ برمزَيِ الدفترِ القائمَينِ. فسبعٌ
    /// وسبعونَ في أربعينَ ملفًا (خرجَ «StockController» من الجدولِ لا من البابِ: بقيَ
    /// «Reconcile» برمزِهِ). الأشكالُ الاثنا عشرَ كما هي، لكنَّ «Admin,Support» بقيَ منها
    /// واحدًا فقط — تذكرةُ الدعمِ المزدوجةُ الحرسِ — و«Admin,Accountant» خمسةٌ.
    ///
    /// ثمَّ م١ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابِ تشخيصِ الراديوس كانتْ كلُّها نصَّ
    /// «Admin» لا يقرَأُ أحدٌ رمزًا على بابِها، فصارتْ ثمانيةَ رموزٍ مسمّاةٍ لا يملِكُها
    /// قالبٌ — فأصحابُ البابِ في مصفوفةِ التكافؤِ الإدارةُ وحدَها قبلَ التحويلِ وبعدَهُ،
    /// والمنحُ لم يزدْ سطرًا واحدًا. سبعةٌ وستونَ في تسعةٍ وثلاثينَ ملفًا (خرجَ
    /// «RadiusController» من الجدولِ لا من البابِ).
    ///
    /// ثمَّ م٢ من #422 (٢٠٢٦-١٢-٣٠): اثنا عشرَ بابًا لبطاقةِ السيرفرِ واكتشافِها — ستةٌ
    /// في «MikroTikDevicesController» (إنشاءٌ وتعديلٌ وحذفٌ وقراءةُ إعداداتٍ وإبراجٌ
    /// ومزامنةُ NAS) وستةٌ في «MikroTikDiscoveryController» (مسحٌ وفحصٌ وسطرٌ يدويٌّ
    /// وتجاهلٌ وإرجاعٌ وتسجيلٌ). كلُّها كانَ نصَّ «Admin» وحدَهُ، فكلُّ رمزٍ لا قالبَ
    /// لهُ، والمنحُ ثابتٌ على مئةٍ وخمسةٍ وعشرينَ. سبعةٌ وخمسونَ في سبعةٍ وثلاثينَ ملفًا.
    ///
    /// ثمَّ م٣ من #422 (٢٠٢٦-١٢-٣٠): خمسةُ أبوابٍ تُلامِسُ الراوترَ مباشرةً — ثلاثةٌ
    /// لقالبِ التجهيزِ (حفظٌ وحذفٌ ودفعٌ إلى جهازٍ حيٍّ) واثنانِ في «MikroTikController»
    /// (حذفُ حسابِ مشتركٍ من الراوترِ، وصفُّ سرعةٍ جديدٌ فيه). كانَ كلُّها «Admin» وحدَهُ
    /// فصارَ خمسةَ رموزٍ لا قالبَ لهُا، والمنحُ ثابتٌ كما هو. اثنانِ وخمسونَ في
    /// خمسةٍ وثلاثينَ ملفًا (خرجَ «MikroTikProfilesController» من الجدولِ لا من البابِ).
    ///
    /// ثمَّ م٤ من #422 (٢٠٢٦-١٢-٣٠): خمسةُ أبوابَ للعميلِ في «ClientsController» — أربعةٌ
    /// نصُّها «Admin,Employee» (ترشيحُ المعرّفاتِ، وإسنادُ المركزِ لمجموعةٍ، وتاريخا
    /// الاشتراكِ، وإصدارُ كلمةِ مرورٍ جديدةٍ) وواحدٌ «Admin» وحدَهُ (الضبطُ اليدويُّ للسرِّ).
    /// فخمسةُ رموزٍ: أربعةٌ تُمنَحُ لقالبِ الموظفِ وحدَهُ لأنَّهُ كانَ داخلَ البابِ نصًّا،
    /// وخامسٌ لا قالبَ لهُ. والمنحُ 125 ← 129 سطرًا، زيادةٌ تقابلُ أربعةَ أبوابٍ لا
    /// بابًا جديدًا. سبعٌ وأربعونَ قائمةً في خمسةٍ وثلاثينَ ملفًا، وبقيَتْ ثلاثُ قوائمَ في
    /// الملفِ كلُّها مزدوجةَ الحرسِ: Update برمزِ «clients.edit»، وUpdateSpeed برمزِ
    /// «clients.speed»، وGetPassword برمزِ «clients.password.view» — والقوائمُ الثلاثُ
    /// أضيقُ من منحِ رمزِها، فتُرِكَتْ حاجزًا ثانيًا يقرَأُهُ «DoubleGuardedDoors».
    ///
    /// ثمَّ م٥ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابٍ للرفوفِ — أربعةٌ في
    /// «MaterialsController» (استيرادُ نسخةِ النقطةِ، وإنشاءٌ وتعديلٌ وحذفٌ) وثلاثةٌ في
    /// «ProductsController» (إنشاءٌ وتعديلٌ وحذفٌ) وواحدٌ في «WarehousesController»
    /// (الحذفُ). خمسةٌ منَ الثمانيةِ كانتْ تسمّي المحاسبَ فورثَ خمسَ منحٍ، واثنانِ
    /// زادَ عليهما الموظفُ فورثَتِ النافذةُ إنشاءَ المادةِ والمنتجِ، وثلاثةٌ «Admin»
    /// وحدَها فرموزُها بلا قالبٍ: ١٢٩ ← ١٣٦. تسعٌ وثلاثونَ قائمةً في ثلاثةٍ وثلاثينَ
    /// ملفًا (خرجَ الملفانِ الأولانِ من الجدولِ)، ولم يبقَ في الثلاثةِ إلا قائمةُ
    /// «Warehouses/GetAll» لأنَّ «warehouses.view» في «CatalogOnlyRegister» بقرارِ المالكِ.
    /// الأشكالُ اثنا عشرَ عضويَّتُها لم تتغيّرْ، لكنَّ عدَّها نزلَ: «Admin» ٢٥ ← ٢٢،
    /// و«Admin,Accountant,Employee» ٦ ← ٤، و«Admin,Accountant» ٥ ← ٢.
    ///
    /// ثمَّ م٦ من #422 (٢٠٢٦-١٢-٣٠): سبعةُ أبوابٍ للمالِ — سندُ صرفٍ من صفحةِ
    /// المصاريفِ، وحذفُ سندٍ من سجلِّ الماليةِ، وقلعُ حسابٍ من الشجرةِ، وتسجيلُ شراءٍ
    /// وفاتورَةُ شراءٍ، وتسجيلُ بيعٍ وفاتورَةُ بيعٍ. أربعةٌ من سبعةٍ نصُّها
    /// «Admin,Accountant,Employee» وخامسٌ «Admin,Accountant,SalesPerson,Employee»
    /// وبابانِ «Admin» وحدَهُما، فخمسةُ منحٍ للمحاسبِ ومثلُها للنافذةِ وواحدةٌ
    /// لموظفِ المبيعاتِ (١٣٦ ← ١٤٧) ورمزانِ لا قالبَ لهُا. اثنتانِ وثلاثونَ قائمةً
    /// في ستةٍ وعشرينَ ملفًا (خرجتْ سبعةُ ملفاتٍ من الجدولِ كلُّها). والأشكالُ عشرةٌ لا اثنا عشرَ: «Admin,Accountant,Employee» سقطَ
    /// بانتقالِ آخرِ أربعِ قوائمَ منهُ، و«Admin,Accountant,SalesPerson,Employee» سقطَ
    /// ببيعِ النافذةِ — عضويَّتُهُما خرجَتْ لا عدُّهُما، لأنَّ الشكلَ الذي لا قائمةَ فيهِ
    /// لا يُبطِلُ شرطَ العضويةِ لكنَّهُ يُغني عن حملِهِ.
    ///
    /// ثمَّ م٧ من #422 (٢٠٢٦-١٢-٣٠): أربعةُ حواجزَ صنفيةٌ — ثلاثةٌ منها كانتْ تغطي
    /// كلَّ غرفِ الملفِ بلا رمزٍ على بابٍ («NetworkInventoryController» ببابٍ واحدٍ
    /// واثنينِ وعشرينَ فعلاً، و«DeviceControlController» بثلاثٍ، و«LedgerImportController»
    /// بأربعةٍ). الأولُ «Admin,Technician» فورِثَهُ القالبُ التقنيُّ برمزٍ جديدٍ واحدٍ
    /// لم يُفرَّقْ بينَ قراءةٍ وكتابةٍ لأنَّ النصَّ القديمَ لم يفرّقْ، والثانيانِ «Admin»
    /// وحدَها فرمزُهما بلا قالبٍ. أمَّا الرابعُ «PtpLinksController» فحاجزُهُ الصنفِيُّ
    /// كانَ زائدًا: كلُّ بابٍ فيهِ يحملُ «ptp.view» أو «ptp.manage» وحدَهُ، وحاملُو
    /// الرمزينِ هما القالبُ التقنيُّ مع الإدارةِ المتجاوزةِ — نفسُ قائمةِ الأدوارِ
    /// حرفيًّا، فسقطَ الحاجزُ بلا رمزٍ جديدٍ وسِترَتْ السياسةُ «Staff» توكنَ العميلِ.
    /// المنحُ ١٤٧ ← ١٤٨ (منحةٌ تقنيةٌ واحدةٌ) والأشكالُ تسعةٌ: خرجَ «Admin,Technician»
    /// باستنفادِ قائمتِهِ الوحيدتَيْنِ، ونزلَ «Admin» ٢٠ ← ١٨. ثمانٌ وعشرونَ قائمةً في
    /// اثنينِ وعشرينَ ملفًا، والسجلُّ ١٠٤ ← ١١٣ بابًا لأنَّ الستَّةَ الصغارَ سطورٌ مستقلَّةٌ.
    ///
    /// ثمَّ م٨ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابٍ للإدارةِ والضبطِ — أربعةُ حواجزَ
    /// صنفيةٍ («Resellers» و«SubscriberImport» و«SubscriberOverview» و«SystemSettings»)
    /// وأربعةُ أبوابِ أفعالٍ («Analytics/Rebuild» و«Auth/ResetPassword» و«Plans/SpeedGroups»
    /// و«Reports/Employees»). الكتالوجُ ١٤٧ ← ١٥٣: ستةُ رموزٍ جديدةٍ ورمزانِ قائمانِ
    /// يقرَعُهُما البابُ لأولِ مرةٍ («plans.manage» و«settings.manage») ولا قالبَ لأيِّ
    /// الثلاثةِ إلا ما يسمّيهِ النصُّ، فالتحويلُ يُبقي يدَ البابِ واحدةً ويُسكِتُ
    /// تناقضَ الشاشةِ معهُ. المنحُ ١٤٨ ← ١٥٢: ثلاثُ منحٍ للبطاقةِ الجامعةِ (النافذةُ
    /// والدائرةُ والتقنيُّ) ومنحةٌ للموزّعينَ بيدِ المحاسبِ. والأشكالُ ثمانيةٌ: خرجَ
    /// «Admin,Employee,Support,Technician» باستنفادِ قائمتِهِ الوحيدةِ، ونزلَ «Admin»
    /// ١٨ ← ١٢ و«Admin,Accountant» ٢ ← ١. عشرونَ قائمةً في أربعةَ عشرَ ملفًا، والسجلُّ
    /// ١١٣ ← ١٢١ بابًا.
    /// ثمَّ دمجُ شجرةِ #15 في هذهِ السجلِّ (٢٠٢٧-٠١-٠٢): حارسُ الجولةِ الخامسةِ بقيَ كما
    /// وُضِعَ هناك — «LedgerImportController» أربعةُ أبوابٍ برمزَيْنِ («ledger.import»
    /// للمعاينةِ والتطبيقِ والقالبِ، و«ledger.import.undo» للمحوِ وحدَهُ)، و
    /// «ExpensesController.Add» خلفَ رمزَيْنِ معًا لأنَّ الطريقَيْنِ يكتبانِ سندًا واحدًا:
    /// «expenses.create» هو الفعلُ الذي يقرَعُهُ البابانِ، و«expenses.voucher.create» اسمُ
    /// المسارِ الخلفيِّ وحدَهُ، فسحبُ الأولِ يُغلقُ الطريقَيْنِ وسحبُ الثاني يُضيِّقُ ولا
    /// يُوسِّعُ. العدُّ لم يتغيَّرْ لأنَّ الملفيْنِ خرجا من الجدولِ في موجتَيْها؛ والمنحُ
    /// ١٥٢ ← ١٥٥ بأربعةِ رموزَ لا بابًا: ثلاثةُ أسطرَ للمحاسبِ («cashboxes.custody.override»
    /// و«cashboxes.rate.override» و«cashboxes.scope.wide») هي أثرُ إلغاءِ التجاوزِ
    /// الضمنيِّ — من كانَ يعبرُ باسمِهِ يعبرُ برمزِهِ — ورابعٌ «ledger.import.undo» لا
    /// قالبَ لهُ كما كانَ بابُهُ. والكتالوجُ ١٥٣ ← ١٥٧، والسجلُّ ١٢١ ← ١٢٤ بابًا: أربعةُ
    /// أبوابِ الاستيرادِ حلَّتْ محلَّ حاجزِ الصنفِ، وبابُ السندِ سطرانِ لا سطرٌ لأنَّ
    /// الحارسَ يقرَأُ كلَّ رمزٍ على حِدَّةٍ وقارئُ التكافؤِ يقطَعُ بينَهُما.
    /// </summary>
    private const int LiteralRoleListsTotal = 20;

    /// <summary>ملفٌّ → كمُّ قوائمهِ. التساويُ صارمٌ في الاتجاهينِ: كلُّ تحويلٍ تعديلٌ مرئيٌّ في هذا الجدولِ.</summary>
    private static readonly Dictionary<string, int> LiteralRoleListsPerFile = new(StringComparer.Ordinal)
    {
        ["ClientsController.cs"] = 3,
        // م٦: سبعةُ أبوابٍ للمالِ صارتْ رموزًا، فخرجَ أصحابُها السبعةُ من الجدولِ كلُّهُم.
        // لم يبقَ في المستودعاتِ إلا قائمةُ «GetAll» لأنَّ «warehouses.view» في
        // «CatalogOnlyRegister» بقرارِ المالكِ.
        //
        // م٧: أربعةُ حواجزَ صنفيةٍ خرجَتْ من الجدولِ (الأبراجُ والوصلاتُ والتحكمُ
        // والاستيرادُ).
        //
        // م٨: ثمانيةُ ملفاتٍ خرجَتْ — أربعةُ حواجزَ صنفيةٍ (الموزّعونَ واستيرادُ
        // المشتركينَ والبطاقةُ الجامعةُ والإعداداتُ) وأربعةُ أفعالٍ (إعادةُ بناءِ
        // النافذةِ، وإعادةُ ضبطِ سرِّ الزبونِ، وشرائحُ السرعةِ، وتقريرُ الأدوارِ).
        // فلم يبقَ في الشجرةِ ملفٌ بحاجزٍ صنفيٍّ مُجمَّدٌ بحارسٍ إلا ثلاثةٌ:
        // «SchemaStatus» و«Secrets» (بابا أسرارٍ لا يقرآنِ رمزَ كتالوجٍ) و«Test»
        // (تشخيصٌ ميّتٌ لا مسارَ لهُ)؛ والتفصيلُ في «FrozenRoleListDoors».
        // وأمَّا «Accounting» فحاجزُهُ قائمٌ لركيزةِ المالكِ ج، وحارسُهُ
        // «ExchangeRateWrite_IsStillAdminOnly».
        ["WarehousesController.cs"] = 1,
        ["SubscriptionsController.cs"] = 2,
        ["PermissionsController.cs"] = 2,
        ["PaymentsController.cs"] = 1,
        ["InvoicesController.cs"] = 2,
        ["CashBoxesController.cs"] = 2,
        ["UsersController.cs"] = 1,
        ["TicketsController.cs"] = 1,
        ["TestController.cs"] = 1,
        ["SecretsController.cs"] = 1,
        ["SchemaStatusController.cs"] = 1,
        ["QuotationsController.cs"] = 1,
        ["AccountingController.cs"] = 1,
    };

    /// <summary>
    /// الأشكالُ ثمانيةٌ التي بقيتْ في الشجرةِ بعدَ م٨ من #422: كانت أربعةَ عشرَ في الطورِ ٥،
    /// فسقطَ منها «Admin,Support,SalesPerson,Employee» لأنَّ بابَ الاشتراكِ الذي كانَ يسمّيها تحوَّلَ إلى
    /// رمزٍ، وسقطَ «Admin,Support,Employee» لأنَّ التعليقَ والتفعيلَ تحوَّلا معًا (التعليقُ
    /// برمزَيْنِ لأنَّ حاملَيِ الرمزِ وحدَهُ ليسا أصحابَ البابِ، والتفصيلُ في السجلِّ).
    /// القائمةُ مغلقةٌ بالعضويةِ لا بالعدِّ: شكلٌ جديدٌ ولو كانَ أقصرَ يُسألُ عنهُ صاحبُهُ،
    /// لا عن عددِ الأسطرِ. والسقوطُ بالعدِّ لا يُلزِمُ بحذفِ العضويةِ — لكنَّ كلَّ شكلٍ
    /// خرجَتْ عضويتُهُ استنفدَتْ شجرتَهُ قائمةً قائمةً: م٦ أخرجَتْ «Admin,Accountant,Employee»
    /// بأربعِ قائماتٍ و«Admin,Accountant,SalesPerson,Employee» بواحدةٍ، وم٧ أخرجَتْ
    /// «Admin,Technician» بقائمتِها الصنفيتينِ (الأبراجُ والوصلاتُ) — فالبقيَةُ في الشجرةِ صفرٌ،
    /// وم٨ أخرجَتْ «Admin,Employee,Support,Technician» بقائمتِها الصنفيةِ الوحيدةِ
    /// (البطاقةُ الجامعةُ) فصارَتِ الأشكالُ ثمانيةً.
    /// </summary>
    private static readonly HashSet<string> KnownRoleListShapes = new(StringComparer.Ordinal)
    {
        "Admin",
        "Admin,Accountant",
        "Admin,Support",
        "Admin,Employee",
        "Admin,Accountant,Support,Employee,Client",
        "Admin,Support,Accountant",
        "Admin,Accountant,Employee,Support",
        "Admin,Accountant,Employee,SalesPerson,Support",
    };

    [Fact]
    public void LiteralRoleLists_PerFileCount_IsTheMeasuredBaseline()
    {
        Assert.Equal(LiteralRoleListsTotal, LiteralRoleListsPerFile.Values.Sum());

        var live = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            // التعليقاتُ خارجَ العدِّ: هذا المستودعُ يشرحُ نفسهُ بالعربيةِ، وشرحٌ يذكرُ
            // صيغةَ الحرسِ ليسَ بابًا في الشيفرةِ.
            var n = Regex.Matches(StripComments(File.ReadAllText(file)), @"\[Authorize\(\s*Roles\s*=\s*""").Count;
            if (n > 0) live[Path.GetFileName(file)] = n;
        }

        // حارسُ قراءةٍ لا عقدُ عدٍّ: غرضُهُ أن يُثبِتَ أنَّ المسحَ قرأَ المجلدَ كلَّهُ، لا أن
        // يُجمِّدَ عددَ الملفاتِ — فعددُها هو بالضبطِ ما ينزِلُ في كلِّ موجةٍ من #422، ورقمٌ
        // ثابتٌ كانَ ينكسرُ لأنَّهُ يقفُ في وجهِ هدفِ العملِ نفسِهِ. الصارمُ هنا أدنى: ملفٌّ
        // ناقصٌ من المسحِ يُخالِفُ جدولَ الأساسِ، والجدولُ نفسُهُ مقيسٌ سطرًا سطرًا على الشجرةِ
        // في السطرِ التاليِ، فلا رخاءَ في هذا الشرطِ لم يكنْ موجودًا قبلَهُ.
        Assert.True(live.Count >= LiteralRoleListsPerFile.Count,
            $"لم تُقرأِ المتحكِّماتُ كما يُفترضُ ({live.Count} ملفًا فيه قوائمَ، والجدولُ {LiteralRoleListsPerFile.Count}).");

        var drift = live
            .Where(kv => LiteralRoleListsPerFile.GetValueOrDefault(kv.Key) != kv.Value)
            .Select(kv => $"{kv.Key}: الجدولُ {LiteralRoleListsPerFile.GetValueOrDefault(kv.Key)} والشجرةُ {kv.Value}")
            .Concat(LiteralRoleListsPerFile.Keys.Where(f => !live.ContainsKey(f))
                .Select(f => $"{f}: الجدولُ يقولُ {LiteralRoleListsPerFile[f]} والشجرةُ لا قائمةَ فيها"))
            .ToList();

        Assert.True(drift.Count == 0,
            "انحرافٌ بينَ خطِّ الأساسِ والشجرةِ. التحويلُ المسموحُ ينزِلُ بالعددِ فيُحدَّثُ الجدولُ مع دليلِ البابِ المحوَّلِ، " +
            "والزيادةُ اتساعُ صلاحياتٍ تُراجَعُ قبلَ أن تُلتزَم:" +
            Environment.NewLine + string.Join(Environment.NewLine, drift));
    }

    [Fact]
    public void LiteralRoleLists_NoShapeOutsideTheKnownSet()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            var where = Path.GetFileName(file);
            foreach (Match m in Regex.Matches(code, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)"""))
            {
                var line = code[..m.Index].Count(c => c == '\n') + 1;
                if (!KnownRoleListShapes.Contains(m.Groups[1].Value))
                    offenders.Add($"{where}:{line} → \"{m.Groups[1].Value}\"");
            }
        }

        Assert.True(offenders.Count == 0,
            "قائمةُ أدوارٍ لا عهدَ للجردِ بها: عدُّ الأسطرِ لا يُمسُّ، لكنَّ مجموعةَ من يقرَعُ البابَ تبدَّلت:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // ==================== ٢) الأبوابُ المحميَّةُ ====================

    /// <summary>
    /// يدٌ يمنحُ الصلاحياتِ بيدٍ تحملُها: الأبوابُ الثلاثةُ الأولى مزدوجةُ الحرسِ بالعمدِ
    /// (رمزُ «users.manage» + سمةُ الإدارةِ)، لأنَّ موظفًا بالرمزِ كانَ يستطيعُ أن يمنحَ نفسَهُ أيَّ
    /// كودٍ في الكتالوجِ — ومن يكتبُ قالبَ دورٍ يكتبُهُ لكلِّ حاملٍ لا لصاحبِهِ وحدَهُ.
    ///
    /// والعشرةُ الباقيةُ بقيتْ مزدوجةً لأنَّ القياسَ منعَ حذفَها لا لأنَّ القياسَ لم
    /// يقرأْها، وهيَ وجهُ السجلِّ المعكوسُ: بابٌ فيهِ رمزٌ وقائمةٌ معًا، والقائمةُ أضيقُ
    /// أو البابُ أوسعُ من قائمةٍ واحدةٍ —
    ///  • «Payments/Pay»: رمزُهُ «payments.create» تحمِلُهُ بوابةٌ في
    ///    ShamCashPaymentsController بلا قائمةٍ نصيَّةٍ، فنزْعُ القائمةِ هنا يفتحُ التحصيلَ
    ///    للموظفِ والدعمِ على مسارٍ لا يسمّي أيدِيَهُ.
    ///  • «Quotations/Delete»: بقيَ نصَّ «Admin,Accountant» لأنَّ «quotations.manage» صارَ
    ///    بيدِ الموظفِ بعدَ توليدِهِ، والحذفُ كانَ يفتحُ حذفَ العرضِ لهُ.
    ///  • «CashBoxes/ReconcileLedger» و«/AuditBalances»: تسويةُ الدفترِ تُعيدُ كتابةَ
    ///    أرصدةٍ، و«cashboxes.manage» أوسعُ لأنَّهُ يحمِلُ الإنشاءَ والتعديلَ والحركةَ
    ///    اليدويَّةَ والتحويلَ — فالقائمةُ هي الحاجزُ لا الرمزُ.
    ///  • «Subscriptions/NormalizeExpiryTime»: «subscriptions.edit» بيدِ الدعمِ مع الإدارةِ،
    ///    والبابُ تصحيحُ بياناتٍ للإدارةِ وحدَها.
    ///  • «Clients/GetPassword» (الطورُ ٥): كلمةُ مرورِ المشتركِ كانتْ نصَّ «Admin»، ورمزُ
    ///    «clients.password.view» يقرَعُ شاشةَ الصلاحياتِ فحملتُهُ الدعمُ والموظفُ، فنزْعُ
    ///    القائمةِ كانَ يفتحُ القراءةَ ويدَيْنِ لم تقرَعُها قطُّ.
    ///  • «Tickets/UpdateStatus» (الطورُ ٥): قائمةُ البابِ «Admin,Support» و«tickets.manage»
    ///    بيدِ الموظفِ مع الدعمِ لأنَّهُ يخدمُ الشاشةَ كلَّها، فالتحويلُ وحدهُ كانَ يجعلُ
    ///    الموظفَ يُقفلُ تذكرةً لم يكنْ يقفلُها.
    ///  • «Clients/Update» (م٤ من #422): البابُ «Admin,Employee» و«clients.edit» بيدِ الدعمِ
    ///    معهُ لأنَّ التعليقَ والتفعيلَ يخدمانِ الشاشةَ نفسَها، فنزْعُ القائمةِ كانَ يفتحُ
    ///    تعديلَ بطاقةِ المشتركِ ويدًا لم تسمِّها القائمةُ يومَ القرارِ.
    ///  • «Clients/UpdateSpeed»: البابُ «Admin» وحدَهُ و«clients.speed» في قالبَيِ الموظفِ
    ///    والدعمِ — التحويلُ وحدهُ كانَ يقلبُ بابَ رفعِ السرعةِ من الإدارةِ إلى النافذةِ.
    ///  • «Subscriptions/GetAll»: قائمةُ البابِ «Admin,Support,Accountant» و«subscriptions.view»
    ///    يقرعُ بهِ الموظفُ شاشةَ العميلِ، فنزْعُ القائمةِ كانَ يوسّعُ القراءةَ الرابعةَ.
    /// لا يمسُّها تحويلٌ ولا «تنظيفٌ»، وهيَ خارجَ سجلِّ التحويلِ لأنَّ حارسَ السجلِّ يطلبُ
    /// بابًا بلا قائمةَ، ولأنَّ مصفوفةَ التكافؤِ الحيَّةِ تشتقُّ أصحابَ الرمزِ من قوائمِ
    /// السجلِّ فلو دخلَتْ لانتظرَتْ من القاعدةِ منحًا لا يملكُهُ صاحبُهُ.
    /// </summary>
    [Theory]
    [InlineData("UsersController.cs", "Create", "Admin", "users.manage")]
    [InlineData("PermissionsController.cs", "SetUserPermissions", "Admin", "users.manage")]
    [InlineData("PermissionsController.cs", "SetRolePermissions", "Admin", "users.manage")]
    [InlineData("PaymentsController.cs", "Pay", "Admin,Accountant,Employee,Support", "payments.create")]
    [InlineData("QuotationsController.cs", "Delete", "Admin,Accountant", "quotations.manage")]
    [InlineData("CashBoxesController.cs", "ReconcileLedger", "Admin", "cashboxes.manage")]
    [InlineData("CashBoxesController.cs", "AuditBalances", "Admin", "cashboxes.manage")]
    [InlineData("SubscriptionsController.cs", "NormalizeExpiryTime", "Admin", "subscriptions.edit")]
    [InlineData("ClientsController.cs", "GetPassword", "Admin", "clients.password.view")]
    [InlineData("ClientsController.cs", "Update", "Admin,Employee", "clients.edit")]
    [InlineData("ClientsController.cs", "UpdateSpeed", "Admin", "clients.speed")]
    [InlineData("SubscriptionsController.cs", "GetAll", "Admin,Support,Accountant", "subscriptions.view")]
    [InlineData("TicketsController.cs", "UpdateStatus", "Admin,Support", "tickets.manage")]
    public void DoubleGuardedDoors_KeepBothTheCodeAndTheRecordedRoles(string file, string action, string roles, string code)
    {
        var block = GuardBlock(file, MethodAnchor(action));

        OrdinalText.Has($"[HasPermission(\"{code}\")]", block, $"{file}.{action}");
        OrdinalText.Has($"[Authorize(Roles = \"{roles}\")]", block, $"{file}.{action}");
    }

    /// <summary>
    /// سعرُ الصرفِ بيدِ الإدارةِ وحدَها (ركيزةُ المالكِ ج): الكتابةُ لا تُحمى بحاجزِ
    /// المستوىِ وحدهُ إن صارَ أوسعَ، فيُقرَأُ الحاجزانِ معًا — سمةُ الإدارةِ على الصنفِ،
    /// ولا قائمةَ أدوارَ على فعلِ التسجيلِ تُرخيهِ.
    /// </summary>
    [Fact]
    public void ExchangeRateWrite_IsStillAdminOnly()
    {
        var block = GuardBlock("AccountingController.cs", ClassAnchor("AccountingController"));
        OrdinalText.Has("[Authorize(Roles = \"Admin\")]", block, "AccountingController (class)");

        var rate = GuardBlock("AccountingController.cs", MethodAnchor("PostExchangeRate"));
        OrdinalText.Lacks("Roles =", rate, "AccountingController.PostExchangeRate");
        OrdinalText.Lacks("AllowAnonymous", rate, "AccountingController.PostExchangeRate");
        OrdinalText.Lacks("HasPermission", rate, "AccountingController.PostExchangeRate");
    }

    /// <summary>
    /// ثلاثةُ أبوابٍ تُترَكُ نصَّ الصنفِ بالقرارِ لا بالغفلةِ، والحارسُ يمنَعُ أن يأكُلَها
    /// «تنظيفٌ» لاحقٌ أو تحويلٌ متسرّعٌ يفقدُ كلُّ بابٍ معهُ سببَهُ:
    ///  • «SchemaStatus»: القراءةُ مفتوحةٌ بلا هويّةٍ عمدًا («[AllowAnonymous]» على «Status»)
    ///    لأنَّ تسجيلَ الدخولَ نفسَهُ يلمسُ القاعدةَ، فإن ماتَت لم يُقرَأْ سببُ موتِها؛ وتفاصيلُ
    ///    الفشلِ يفرزُها «User.IsInRole("Admin")» في الشيفرةِ لا وسمٌ في الكتالوجِ. ربطُ البابِ
    ///    برمزٍ يقلبُ فحصَ الإقلاعِ العامَّ إلى منحةٍ، ولا رمزَ في الكتالوجِ معناهُ «لا شيءَ».
    ///  • «Secrets»: بابٌ يُخرِجُ سرًّا من الخادمِ، فلا يُفتَحُ بمنحةٍ من شاشةِ الصلاحياتِ بل
    ///    بحاجزِ الإدارةِ و«SECRETS_REVEAL_ENABLED» مطفأٌ افتراضيةً؛ تحويلُهُ رمزًا يجعلُ
    ///    الكشفَ قرارَ موظفٍ في اللوحةِ لا قرارَ تشغيلٍ على الخادمِ.
    ///  • «Test»: الصنفُ كلُّهُ «[NonController]» فلا مسارَ منهُ يُدارُ أصلًا، والحاجزُ باقٍ
    ///    عليهِ إن أيقظَهُ أحدٌ؛ ولا معنى لرمزٍ في الكتالوجِ لبابٍ لا يقرَعُهُ أحدٌ.
    /// الثلاثةُ خارجَ سجلِّ التحويلِ لأنَّ حارسَ السجلِّ يطلبُ بابًا بلا قائمةَ، ولأنَّ
    /// مصفوفةَ التكافؤِ لا تُسألُ عن بابٍ لم يُحوَّل.
    /// </summary>
    [Theory]
    [InlineData("SchemaStatusController.cs", "SchemaStatusController", "[AllowAnonymous]", "IsInRole(\"Admin\")")]
    [InlineData("SecretsController.cs", "SecretsController", "SECRETS_REVEAL_ENABLED")]
    [InlineData("TestController.cs", "TestController", "[NonController]")]
    public void FrozenRoleListDoors_KeepTheBarrierAndGainNoCode(string file, string className, params string[] hallmarks)
    {
        var block = GuardBlock(file, ClassAnchor(className));
        OrdinalText.Has("[Authorize(Roles = \"Admin\")]", block, $"{file} (class)");
        OrdinalText.Lacks("HasPermission", block, $"{file} (class)");

        var source = StripComments(File.ReadAllText(RepoFile("Controllers", file)));
        // لا رمزَ معَ القائمةِ المُجمَّدةِ: وسمٌ ثانٍ فوقَها يوسّعُ البابَ لمن لا يقرَأُ الشرحَ،
        // ثمَّ إنَّ الكتالوجَ كلَّهُ لا يملِكُ معنىً لفتحِ هذينِ البابَينِ.
        OrdinalText.Lacks("HasPermission", source, file);
        foreach (var needle in hallmarks) OrdinalText.Has(needle, source, file);
    }

    /// <summary>
    /// عقدُ بوابةِ العميلِ: قائمتانِ فقط في الخلفيةِ تسمّيانِ «Client»، وهما فاتورةٌ
    /// بصيغةٍ وبِ PDF. تحويلُ أيِّ بابٍ لا يمسُّهُما، ولو مسَّهُما فعدُّ الملفينِ في
    /// جدولِ الخطِّ الأساسِ يصرخُ — وهذا يُثبِتُهُ صراحةً لأنَّ المالكِ شرطهُ «عدمُ
    /// تغييرِ عقودِ العميلِ».
    /// </summary>
    [Fact]
    public void ClientBearingRoleLists_AreExactlyTheTwoInvoiceDoors()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Controllers"), "*.cs"))
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(code, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)"""))
            {
                if (!Roles(m.Groups[1].Value).Contains("Client", StringComparer.Ordinal)) continue;
                found.Add($"{Path.GetFileName(file)}:{code[..m.Index].Count(c => c == '\n') + 1}");
            }
        }

        // المقارنةُ مجموعةٌ لا متتاليةٌ: «:102» يسبقُ «:65» ترتيبيةً، والفرقُ بينَ البابَينِ
        // سطرُ كتابةٍ لا رقمٌ — الترتيبُ هنا يُفشِلُ اختبارًا صحيحًا.
        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            "InvoicesController.cs:65",
            "InvoicesController.cs:102",
        };

        Assert.True(expected.SetEquals(found),
            "بابُ العميلِ تحرَّكَ أو تكاثَرَ. المتوقعُ [" + string.Join(", ", expected) + "] والواقعُ [" +
            string.Join(", ", found) + "]");

        Assert.DoesNotContain(LedgerDoors, d => Roles(d.RecordedRoles).Contains("Client", StringComparer.Ordinal));
    }

    // ==================== ٣) منحُ الكتالوجِ ====================

    /// <summary>خمسةُ قوالبَ لا سادسَ: الإدارةُ تتجاوزُ فلا قالبَ لها، والعميلُ لا دورَ لهُ هنا.</summary>
    private static readonly string[] ApprovedTemplates = { "Employee", "Support", "Accountant", "Technician", "SalesPerson" };

    /// <summary>
    /// حجمُ كلِّ قالبٍ بعدَ الدمجِ (المجموعُ ١٥٥ منحةً مقيسةً بـ«qa/seed-digest.py»).
    /// الزيادةُ اتساعٌ، والنزولُ قرارٌ يُذكَرُ سببُهُ. ما بعدَ ١١٧ يومَ الطورِ ٥ كانَ
    /// ثمانيةَ أسطرٍ لا تاسعَ لها، كلُّها توليدٌ يقابلُ قائمةً
    /// نصيَّةً سقَطَتْ: «quotations.manage» للموظفِ و«settlements.manage» للمحاسبِ و
    /// «subscriptions.create» للدعمِ ولموظفِ المبيعاتِ و«subscriptions.edit» للدعمِ، ثمَّ
    /// الدفعةُ الرابعةُ: «mikrotik.subscriber.manage» للدعمِ و«expenses.manage» و«stock.adjust»
    /// للمحاسبِ. لا منحَ فيهِ يُوسّعُ بابًا لم يكنْ مفتوحًا، ومنحُ موظفِ المبيعاتِ وحدَهُ
    /// يستحقُّ الذكرَ لأنَّ شرطَ المالكِ منعَ التوليدِ التلقائيِّ لهُ — والقائمةُ التي حُوِّلَتْ
    /// سمّتهُ نصًّا «Admin,Support,SalesPerson,Employee»، فمنحُهُ حفظٌ ليَدٍ كانتْ داخلَةً لا
    /// فتحُ يدٍ جديدةٍ، ولو مُنِعَ لخرجَ موظفٌ كانَ يُفعّلُ اشتراكًا منذُ أشهرٍ.
    ///
    /// والدفعةُ الخامسةُ ثلاثةُ أسطرَ للمحاسبِ وحدَهُ (٥٣ ← ٥٦) وهي الأثرُ المباشَرُ لإلغاءِ
    /// التجاوزِ الضمنيِّ: كانَ اسمُ «Accountant» في عمودِ الدورِ يفتحُ عهدةَ غيرِهِ وسعرَ
    /// غيرِ المسجَّلِ والمركزَ كلَّهُ دونَ أن تُسمّيَ الشاشةُ يدًا، فأصبحَ كلُّ واحدٍ من
    /// هذهِ السلطاتِ الثلاثِ رمزًا في الكتالوجِ («cashboxes.custody.override»،
    /// «cashboxes.rate.override»، «cashboxes.scope.wide») يُمنَحُ هنا صراحةً. المنحُ إذنْ
    /// إقرارٌ بما كانَ لا اتساعٌ: من كانَ يعبرُ باسمِهِ يعبرُ برمزِهِ، ومن نزَعَ المديرُ
    /// رمزَهُ انغلَقَ بابُهُ — وهذا هو الفرقُ بينَ رقمٍ يعلو لأنَّ بابًا فُتِحَ ورقمٍ يعلو
    /// لأنَّ بابًا مفتوحًا أصلًا كُتِبَ أخيرًا.
    ///
    /// الجدولُ داخليٌّ لا خاصٍّ لأنَّ ثلاثَ طبقاتٍ أخرى تقيسُ المنحَ نفسَها على قاعدةٍ رميةٍ
    /// («StaffRoleWriteDbTests»، «RoleTemplateWriteDbTests»): رقمٌ واحدٌ للقرارِ، لا خمسةُ
    /// أرقامٍ تتحرَّكُ باليدِ وتتباعدُ في الالتزامِ التاليِ.
    /// ثمَّ م٤ من #422 (٢٠٢٦-١٢-٣٠): الموظفُ ٣١ ← ٣٥، أربعةُ أسطرٍ لأربعةِ أبوابٍ كانَ نصُّها
    /// يسمّي الموظفَ حرفيًّا «Admin,Employee» — ترشيحُ المعرّفاتِ، وإسنادُ المركزِ لمجموعةٍ، وتاريخا
    /// الاشتراكِ، وإصدارُ كلمةِ السرِّ. ولا قالبًا آخرَ نالَ منهُا شيئًا، وأمَّا خامسةُ م٤
    /// («clients.password.set») فلا قالبَ لها لأنَّ بابَها كانَ «Admin» وحدَهُ.
    /// ثمَّ م٥ من #422 (٢٠٢٦-١٢-٣٠): ١٢٩ ← ١٣٦ سطرًا — المحاسبُ ٥٣ ← ٥٨ والموظفُ ٣٥ ← ٣٧.
    /// الخمسُ للمحاسبِ هي أبوابُها التي كانتْ تسمّيهِ نصًّا: استيرادُ نسخةِ النقطةِ وإنشاءُ
    /// المادةِ والمنتجِ وتعديلُهما؛ والاثنتانِ للموظفِ إنشاءُ المادةِ وإنشاءُ المنتجِ فقط،
    /// لأنَّ قائمتَيْ التعديلِ لم تسمّياهُ. وحذفُ الثلاثةِ لم ينلْهُ أحدٌ لأنَّ أبوابَها
    /// كانتْ «Admin» وحدَها. لا رقمَ هنا يُخمَّنُ: يقيسُهُ «qa/seed-digest.py».
    /// ثمَّ م٦ من #422 (٢٠٢٦-١٢-٣٠): ١٣٦ ← ١٤٧ سطرًا — المحاسبُ ٥٨ ← ٦٣ والموظفُ ٣٧ ← ٤٢
    /// وموظفُ المبيعاتِ ٢ ← ٣. خمسةُ أسطرٍ لهما مشتركةٌ (بيعٌ وفاتورةُ بيعٍ وشراءٌ
    /// وفاتورةُ شراءٍ وسندُ صرفٍ) لأنَّ قوائمَ أبوابِها الخمسِ سمَّتِ الاثنيْنِ معًا،
    /// والسادسُ لموظفِ المبيعاتِ هو «sales.create» لأنَّ بيعَ النافذةِ كانَ النصُّ فيهِ
    /// يسمّيهِ — ولا فاتورتَهُ ولا دفترَ المشترياتِ لأنَّهُ لم يكنْ في قائمتِهِما. وبابا
    /// الحذفِ («accounts.delete» و«expenses.voucher.delete») لا قالبَ لهما.
    /// ثمَّ م٧ من #422 (٢٠٢٦-١٢-٣٠): ١٤٧ ← ١٤٨ سطرًا — التقنيُّ ٧ ← ٨ وحدهُ، بمنحةٍ
    /// واحدةٍ «network.inventory.manage» لأنَّ حاجزَ جردِ الشبكةِ كانَ يسمّينَ نصًّا.
    /// وسقطَ حاجزُ الوصلاتِ بلا سطرٍ لأنَّ «ptp.view» و«ptp.manage» كانا ممنوحَيْنِ لهُ
    /// سلفًا، وبقيَ «mikrotik.device.control» و«ledger.import» بلا قالبٍ كما كانَ باباهُما.
    /// ثمَّ م٨ من #422 (٢٠٢٦-١٢-٣٠): ١٤٨ ← ١٥٢ سطرًا — النافذةُ ٤٢ ← ٤٣ والدائرةُ ٣٢ ← ٣٣
    /// والمحاسبُ ٦٣ ← ٦٤ والتقنيُّ ٨ ← ٩. ثلاثةُ أسطرٍ للبطاقةِ الجامعةِ لأنَّ حاجزَها
    /// سمَّى ثلاثَ أيَدٍ في القوالبَ نصًّا، وواحدٌ للموزّعينَ لأنَّ حاجزَهم سمَّى المحاسبَ.
    /// وسقطَ ستةُ أبوابٍ بلا سطرٍ لأنَّ رموزَها لا قالبَ لهُا كما كانَ بابُها «Admin»:
    /// البناءُ والاستيرادُ وإعادةُ الضبطِ وتقريرُ الأدوارِ والإعداداتُ وشرائحُ السرعةِ،
    /// فرمزا الأخيرتَيْنِ قائمانِ في الكتالوجِ ولا يملِكُهُما دورٌ.
    /// </summary>
    internal static readonly Dictionary<string, int> GrantCountBaseline = new(StringComparer.Ordinal)
    {
        ["Employee"] = 43,
        ["Support"] = 33,
        ["Accountant"] = 67,
        ["Technician"] = 9,
        ["SalesPerson"] = 3,
    };

    /// <summary>مجموعُ أسطرِ المنحِ في القوالبِ الخمسةِ — الرقمُ الذي تتجمَّدُ عليهِ البصمةُ.</summary>
    internal static readonly int SeedGrantTotal = GrantCountBaseline.Values.Sum();

    [Fact]
    public void CatalogGrants_AreExactlyTheFiveApprovedTemplates()
    {
        var grants = SeedGrants();

        Assert.Equal(ApprovedTemplates.OrderBy(r => r, StringComparer.Ordinal),
            grants.Keys.OrderBy(r => r, StringComparer.Ordinal));

        Assert.DoesNotContain("Admin", grants.Keys, StringComparer.Ordinal);
        Assert.DoesNotContain("Client", grants.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public void CatalogGrants_PerTemplateSize_IsTheMeasuredBaseline()
    {
        var grants = SeedGrants();
        Assert.Equal(GrantCountBaseline.Values.Sum(), grants.Values.Sum(c => c.Count));

        // التساويُ لا «الأكبرُ من»: قالبٌ زادَ سطرُهُ ونقصَ آخرَ عددُهُ ثابتٌ، فلا يُطالَبُ
        // الحارسُ بعدِّ الأكوادِ حرفًا حرفًا — الشجرةُ الملتزَمةُ تُراجَعُ سطرًا سطرًا.
        var changed = new List<string>();
        foreach (var kv in grants)
        {
            var baseline = GrantCountBaseline.GetValueOrDefault(kv.Key);
            if (kv.Value.Count == baseline) continue;
            changed.Add($"{kv.Key}: كانَ {baseline} منحًا وصارَ {kv.Value.Count}");
        }

        Assert.True(changed.Count == 0,
            "تغيَّرَ منحُ قالبٍ في الكتالوجِ، وكلُّ زيادةٍ فيهِ صلاحياتٌ جديدةٌ لم تكن بيدِ أحدٍ:" +
            Environment.NewLine + string.Join(Environment.NewLine, changed));
    }

    // ==================== ٤) مصفوفةُ التكافؤِ ====================

    /// <summary>
    /// بابٌ مُصرَّحٌ بتحويلِهِ: «RecordedRoles» هي ما كانَ يقرَعُهُ يومَ قُرِّرَتِ المرحلةُ،
    /// و«Code» رمزُ الكتالوجِ الذي سيحلُّ محلَّها. السجلُّ هو أثرُ القرارِ، فبابٌ خارجَهُ
    /// لا يُحوَّلُ، ودخولُ بابٍ جديدٍ إليهِ قرارُ المالكِ لا اجتهادُ الحارسِ. وهي داخليةٌ
    /// لأنَّ مصفوفةَ التكافؤِ الحيَّةَ (ConvertedDoorParityTests) تُعيدُ استعمالَ السجلِّ
    /// نفسِهِ على القاعدةِ الرميةِ: جدولٌ واحدٌ للقرارِ، طبقتانِ تقرأانِهِ.
    ///
    /// و«Also» للبابِ الذي لا يساوي رمزٌ واحدٌ أصحابَهُ: «params string[]» في الحاجزِ معنىهُ
    /// OR، فحملةُ البابِ هي اتحادُ حملَةِ رموزِهِ لا حملَةُ أولِها. بابٌ واحدٌ اليومَ كذلكَ
    /// («Clients/Suspend»): قائمةُ حملَةِ «clients.suspend» وحدها أدنى من أصحابِ البابِ
    /// الذينَ سمّتهمُ القائمةُ النصيَّةُ، فثُمَّ رمزٌ ثانٍ يُبقي اليدَ الثالثةَ بلا منحٍ جديدٍ
    /// في القالبِ. ولا بابَ بلا «Also» يقرَأُ هذا الحقلَ، فسلوكُ السجلِّ القديمِ كما هو.
    ///
    /// و«And» للبابِ الذي يقفُ عليهِ سِمتانِ راكبتانِ: «AllowMultiple = true» في الحاجزِ
    /// معناهُ عندَ MVC أنَّ كلَّ سِمةٍ شرطٌ مستقلٌّ، فالبابُ لا يُفتَحُ إلا لمن يقرَعُ
    /// السماتِ كلَّها — تقاطعٌ لا اتحادٌ. بابٌ واحدٌ اليومَ كذلكَ («Expenses/Add»):
    /// «expenses.create» هو الفعلُ الذي يقرَعُ الطريقَيْنِ، و«expenses.voucher.create» اسمُ
    /// المسارِ الخلفيِّ وحدَهُ، فسحبُ الأولِ يُغلقُ الطريقَيْنِ معًا ولا يبقى بابٌ لا تُغلِقُهُ
    /// الشاشةُ. ولا بابَ بلا «And» يقرَأُ هذا الحقلَ، فسلوكُ السجلِّ القديمِ كما هو.
    /// </summary>
    internal sealed record Door(string File, string Anchor, string RecordedRoles, string Code,
        string[]? Also = null, string[]? And = null)
    {
        /// <summary>رموزُ السمةِ الأولى وحدَها: رمزٌ واحدٌ فالبابُ رمزُهُ، ورمزانِ فمعناهُ OR.</summary>
        internal string[] OrCodes => Also is null ? new[] { Code } : new[] { Code }.Concat(Also).ToArray();

        /// <summary>رموزُ البابِ كلُّها — ما في السمةِ الأولى وما في السماتِ الراكبةِ فوقَها.</summary>
        internal string[] Codes => And is null ? OrCodes : OrCodes.Concat(And).ToArray();

        /// <summary>سطرُ السمةِ الأولى كما يجبُ أن يُقرَأَ في الشجرةِ حرفيًّا، لا رمزًا رمزًا.</summary>
        internal string AttributeText => "[HasPermission(\"" + string.Join("\", \"", OrCodes) + "\")]";

        /// <summary>سطورُ السماتِ الراكبةِ: كلُّها واجبةٌ على البابِ، وواحدُها غيرُ كافٍ.</summary>
        internal string[] AndAttributeTexts => (And ?? Array.Empty<string>())
            .Select(c => "[HasPermission(\"" + c + "\")]").ToArray();
    }

    internal static readonly Door[] LedgerDoors =
    {
        // Admin وحدَهُ → رمزٌ لا يمنحُ أحدًا فيُغلَقُ البابُ بيدِ الإدارةِ وحدها.
        new("BackupController.cs", "class:BackupController", "Admin", "backup.manage"),

        // Admin وحدَهُ في المخزونِ: مطابقةُ الجردِ لا ينقلُها إلا يدٌ تعرفُ ما تفعلُ.
        new("StockController.cs", "method:Reconcile", "Admin", "stock.reconcile"),

        // Admin,Accountant,Employee = حملةُ «stock.transfer» + الإدارةُ المتجاوزةُ.
        new("StockController.cs", "method:Transfer", "Admin,Accountant,Employee", "stock.transfer"),

        // الباقاتُ ستةُ أبوابَ للإدارةِ: رمزٌ واحدٌ يجمعُها ولا يوسِّعُها.
        new("PlansController.cs", "method:Create", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Update", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Move", "Admin", "plans.manage"),
        new("PlansController.cs", "method:SetActive", "Admin", "plans.manage"),
        new("PlansController.cs", "method:Delete", "Admin", "plans.manage"),
        new("PlansController.cs", "method:UnifyClients", "Admin", "plans.manage"),

        // المستودعاتُ والمشترياتُ والتقريرُ العامُ: المحاسبُ كانَ يقرَعُ، ويقرَعُ.
        new("WarehousesController.cs", "method:Create", "Admin,Accountant", "warehouses.manage"),
        new("WarehousesController.cs", "method:Update", "Admin,Accountant", "warehouses.manage"),
        new("PurchasesController.cs", "method:Delete", "Admin,Accountant", "purchases.manage"),
        new("ReportsController.cs", "class:ReportsController", "Admin,Accountant", "reports.view"),

        // ===== الدفعةُ الثانيةُ (٤ب): المالُ والعقدُ والاشتراكُ =====

        // الصناديقُ أربعةُ أبوابَ بيدِ المحاسبِ والإدارةِ: رمزٌ واحدٌ يجمعُ حركاتِها.
        // أمَّا تسويةُ الدفترِ وجردُ الأرصدةِ فبقيا نصَّ «Admin» مزدوجَي الحرسِ — الرمزُ
        // أوسعُ من البابِ لأنَّهُ يخدمُ الإنشاءَ والتعديلَ أيضًا، فالحارسُ يقرؤُهُما في
        // «DoubleGuardedDoors» ولا يحذفُهُما.
        new("CashBoxesController.cs", "method:Create", "Admin,Accountant", "cashboxes.manage"),
        new("CashBoxesController.cs", "method:Update", "Admin,Accountant", "cashboxes.manage"),
        new("CashBoxesController.cs", "method:ManualMovement", "Admin,Accountant", "cashboxes.manage"),
        new("CashBoxesController.cs", "method:Transfer", "Admin,Accountant", "cashboxes.manage"),

        // دمجُ الهويَّاتِ وتراجُعُهُ: لا يدُ في الكتالوجِ تملِكُ «clients.merge» — بابٌ
        // أُغلِقَ على الإدارةِ وحدَها لأنَّهُ كانَ مفتوحًا لها وحدَها.
        new("ClientIdentityController.cs", "method:MergeInto", "Admin", "clients.merge"),
        new("ClientIdentityController.cs", "method:UndoMerge", "Admin", "clients.merge"),

        // الإنشاءُ بيدِ نافذةِ البيعِ، والحذفُ بيدِ الإدارةِ فقط: رمزانِ لا رمزٌ واحدٌ،
        // فلو جُمِعا لقرأَ الموظفُ بابَ الحذفِ الذي لم يقرعْهُ قطُّ.
        new("ClientsController.cs", "method:Create", "Admin,Employee", "clients.create"),
        new("ClientsController.cs", "method:Delete", "Admin", "clients.delete"),

        // إنشاءُ الفاتورةِ وسدادُها بابانِ برمزينِ: المحاسبُ يقرعُهما معًا، لكنَّ شاشةَ
        // الصلاحياتِ تُراجِعُ السدادَ وحدَهُ حينَ تُريدُ الإدارةُ ذلكَ غدًا.
        new("InvoicesController.cs", "method:Create", "Admin,Accountant", "invoices.create"),
        new("InvoicesController.cs", "method:MarkAsPaid", "Admin,Accountant", "invoices.pay"),

        // عروضُ الأسعارِ ثلاثةُ أبوابَ (إنشاءٌ وحالةٌ وتحويلٌ فاتورةً) كانتْ نصَّ
        // «Admin,Accountant,Employee»، فمُنِحَ الموظفُ الرمزَ ليقرعَها كما كانَ يقرَعُها.
        new("QuotationsController.cs", "method:Create", "Admin,Accountant,Employee", "quotations.manage"),
        new("QuotationsController.cs", "method:SetStatus", "Admin,Accountant,Employee", "quotations.manage"),
        new("QuotationsController.cs", "method:Convert", "Admin,Accountant,Employee", "quotations.manage"),

        // التسوياتُ أربعةُ أبوابَ للمحاسبِ: اعتمادُ التسليمِ ورفضُهُ والتقدّمُ بالعهدَةِ
        // والتراجعُ عنها — كلها رمزٌ واحدٌ لأنَّ كلَّها توقيعٌ على عهدةٍ واحدةٍ.
        new("SettlementsController.cs", "method:ApproveHandover", "Admin,Accountant", "settlements.manage"),
        new("SettlementsController.cs", "method:RejectHandover", "Admin,Accountant", "settlements.manage"),
        new("SettlementsController.cs", "method:CustodyAdvance", "Admin,Accountant", "settlements.manage"),
        new("SettlementsController.cs", "method:Undo", "Admin,Accountant", "settlements.manage"),

        // التفعيلُ كانَ نصَّهُ يسمّي الدعمَ وموظفَ المبيعاتِ والموظفَ، فثلاثةُ منحٍ
        // تحفظُ الأيدِيَ الثلاثَ. والتعديلُ للدعمِ وحدَهُ.
        new("SubscriptionsController.cs", "method:Create", "Admin,Support,SalesPerson,Employee", "subscriptions.create"),
        new("SubscriptionsController.cs", "method:Update", "Admin,Support", "subscriptions.edit"),

        // ===== الدفعةُ الثالثةُ (الطورُ ٥): ما كانَ نصًّا وأصبحَ رمزًا =====

        // الحساباتُ بابانِ للمحاسبِ مع الإدارةِ: «accounts.manage» لا يملِكُهُ سواهُ في
        // القوالبِ، فاليدانِ محفوظتانِ ولا ثالثةَ تُفتَحُ.
        new("AccountsController.cs", "method:Create", "Admin,Accountant", "accounts.manage"),
        new("AccountsController.cs", "method:Update", "Admin,Accountant", "accounts.manage"),

        // الفروعُ خمسةُ أبوابَ كانتِ الإدارةَ وحدَها، و«branches.manage» لا يملِكُهُ قالبٌ:
        // الرمزُ لا يُوسّعُ البابَ بل يُخرِجُهُ من نصِّ الأدوارِ إلى شاشةِ الصلاحياتِ،
        // فيبقى بيدِ الإدارةِ وحدها ويصيرُ منحُهُ قرارًا ظاهِرًا لا تعديلَ شيفرةٍ.
        new("BranchesController.cs", "method:CreateBranch", "Admin", "branches.manage"),
        new("BranchesController.cs", "method:UpdateBranch", "Admin", "branches.manage"),
        new("BranchesController.cs", "method:DeleteBranch", "Admin", "branches.manage"),
        new("BranchesController.cs", "method:LinkClients", "Admin", "branches.manage"),
        new("BranchesController.cs", "method:LinkTowers", "Admin", "branches.manage"),

        // التعليقُ والتفعيلُ كانا نصَّ «Admin,Support,Employee»: التفعيلُ يساوي
        // «clients.activate» حرفيًّا، أمَّا التعليقُ فأدنى (لا يملِكُهُ إلا الدعمُ)،
        // فبابُهُ رمزَانِ بمعنى OR يحفظانِ اليدَ الثالثةَ بلا منحٍ جديدٍ في القالبِ.
        new("ClientsController.cs", "method:Suspend", "Admin,Support,Employee", "clients.suspend",
            new[] { "clients.activate" }),
        new("ClientsController.cs", "method:Activate", "Admin,Support,Employee", "clients.activate"),

        // الحذفُ النهائيُّ لا رجعةَ فيهِ: كانَ للإدارةِ وحدَها، ورمزُهُ لا قالبَ يملِكُهُ،
        // فلا بوابةَ تُغلَقُ على أحدٍ ولا تُفتَحُ لأحدٍ.
        new("ClientsController.cs", "method:DeletePermanent", "Admin", "clients.delete.permanent"),

        // مصروفٌ يدويٌّ وسجلُّ المدفوعاتِ: المحاسبُ كانَ يقرَعُهما مع الإدارةِ، ورمزا
        // «expenses.create» و«payments.view» في قالبِهِ وحدَهُ.
        new("FinancialController.cs", "method:AddExpense", "Admin,Accountant", "expenses.create"),
        new("PaymentsController.cs", "method:GetAll", "Admin,Accountant", "payments.view"),

        // ===== الدفعةُ الرابعةُ (٢٠٢٦-١٢-٢٨): مشتركُ الشبكةِ وسطرُ الدفترِ ورصيدُ الرفِّ =====

        // سبعةُ أبوابِ مشتركٍ كانتْ نصَّ «Admin,Support»: رمزٌ جديدٌ لا يملِكُهُ إلا الدعمُ
        // مع الإدارةِ المتجاوزةِ، فلا يدً تُفتَحُ ولا يدً تُخرَجُ. الحذفُ (DeleteUser)
        // وتعريفُ الباقةِ (AddProfile) بقيا «Admin» يومَها ثمَّ تحوَّلا في م٣ من #422
        // برمزَينِ لا قالبَ لهُما — لأنَّ محوَ المشتركِ من الراوترِ ليس تصحيحَ بطاقةٍ.
        new("MikroTikController.cs", "method:DisableUser", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:EnableUser", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:AddUser", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:UpdateUserSpeed", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:BlockAddress", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:UnblockAddress", "Admin,Support", "mikrotik.subscriber.manage"),
        new("MikroTikController.cs", "method:KickUser", "Admin,Support", "mikrotik.subscriber.manage"),

        // تصحيحُ السندِ وحذفُهُ في الملفينِ معًا: «expenses.manage» للمحاسبِ وحدَهُ، لأنَّ
        // التسجيلَ كانَ يسمّي النافذةَ معهُ ورمزَها («expenses.create») بيدِهما.
        new("ExpensesController.cs", "method:Update", "Admin,Accountant", "expenses.manage"),
        new("ExpensesController.cs", "method:Delete", "Admin,Accountant", "expenses.manage"),
        new("FinancialController.cs", "method:UpdateExpense", "Admin,Accountant", "expenses.manage"),

        // رصيدٌ يتحرّكُ بلا فاتورةٍ: حركةٌ يدويةٌ في المخزونِ، وتراجعٌ عن تحويلٍ، وتسويةُ
        // مادةٍ — ثلاثةُ أبوابٍ كانتْ «Admin,Accountant» ورمزُها لا يملِكُ الترميمَ.
        new("StockController.cs", "method:ManualMovement", "Admin,Accountant", "stock.adjust"),
        new("StockController.cs", "method:UndoTransfer", "Admin,Accountant", "stock.adjust"),
        new("MaterialsController.cs", "method:AdjustStock", "Admin,Accountant", "stock.adjust"),

        // حذفُ فاتورةٍ الشراءِ والبيعِ بيدِ المحاسبِ: الرمزُ قائمٌ في القالبِ، فالسمةُ تُقرِئُ
        // الكتالوجَ بابًا كانَ نصًّا فقط. الإنشاءُ بقيَ «Admin,Accountant,Employee»: منحُ
        // الرمزِ للموظفِ يفتحُ لهُ الحذفَ معهُ، وهو بابٌ لم يقرعْهُ قطُّ.
        new("PurchaseInvoicesController.cs", "method:Delete", "Admin,Accountant", "purchases.manage"),
        new("SalesInvoicesController.cs", "method:Delete", "Admin,Accountant", "sales.manage"),

        // ===== م١ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابِ تشخيصِ الراديوس =====
        //
        // كلها كانت نصَّ «Admin» وحدهُ، فكلُّ رمزٍ منها لا يُمنَحُ لأيِّ قالبٍ: أصحابُ
        // البابِ بعدَ التحويلِ هم حملةُ الرمزِ (لا أحدَ) + الإدارةُ المتجاوزةُ = الإدارةُ
        // وحدَها، وهوَ ما تقيسُهُ مصفوفةُ التكافؤِ لا هذا الشرحُ. الرمزُ مُسمًّى لكلِّ بابٍ
        // لا رمزٌ واحدٌ للثمانيةِ، لأنَّ الشاشةَ تُريدُ أن تُعطيَ القراءةَ (مَن اتصلَ الآنَ؟
        // ما سياسةُ هذا الراوترِ؟) دونَ أن تُعطيَ الكتابةَ التي تُرسِلُ ثلاثَ مئةِ CoA.
        new("RadiusController.cs", "method:Authenticate", "Admin", "radius.auth.probe"),
        new("RadiusController.cs", "method:TestConnection", "Admin", "radius.connection.test"),
        new("RadiusController.cs", "method:GetSessionPolicy", "Admin", "radius.policy.view"),
        new("RadiusController.cs", "method:ApplySessionPolicy", "Admin", "radius.policy.apply"),
        new("RadiusController.cs", "method:GetReconcile", "Admin", "radius.reconcile.view"),
        new("RadiusController.cs", "method:ApplyReconcile", "Admin", "radius.reconcile.apply"),
        new("RadiusController.cs", "method:GetStaleSessions", "Admin", "radius.stale.view"),
        new("RadiusController.cs", "method:CloseStaleSessions", "Admin", "radius.stale.close"),

        // ===== م٢ من #422 (٢٠٢٦-١٢-٣٠): بطاقةُ السيرفرِ واكتشافُها =====
        //
        // الاثنا عشرَ كانت نصَّ «Admin» وحدَهُ، فكلُّ رمزٍ منها لا يُمنَحُ قالبًا: اليدُ
        // الخارجةُ من مصفوفةِ التكافؤِ هي الإدارةُ وحدَها قبلَ التحويلِ وبعدَهُ. الرمزُ
        // لكلِّ بابٍ لا رمزٌ واحدٌ للاثني عشرَ، لأنَّ البطاقةَ أربعةُ أفعالٍ مختلفةِ
        // الخطرِ: التعديلُ يغيّرُ عنوانَ API، والحذفُ يُخرِجُ الراوترَ من الجردِ، والإبراجُ
        // يكتبُ في جدولِ الأبراجِ، ومزامنةُ NAS تُحدِّثُ ما يفصلُ الجلساتِ. وقراءةُ
        // الإعداداتِ رمزٌ وحدَها لأنَّ الجوابَ يحملُ أسطرَ PPP بأسماءِ مستخدمينَ.
        new("MikroTikDevicesController.cs", "method:Create", "Admin", "mikrotik.device.create"),
        new("MikroTikDevicesController.cs", "method:Update", "Admin", "mikrotik.device.update"),
        new("MikroTikDevicesController.cs", "method:Delete", "Admin", "mikrotik.device.delete"),
        new("MikroTikDevicesController.cs", "method:Configuration", "Admin", "mikrotik.device.config.view"),
        new("MikroTikDevicesController.cs", "method:ScanTower", "Admin", "mikrotik.device.tower.adopt"),
        new("MikroTikDevicesController.cs", "method:SyncNas", "Admin", "mikrotik.nas.sync"),

        // الاكتشافُ كتابةٌ في الجردِ لا قراءةٌ: المسحُ يفتحُ منافذَ على الشبكةِ،
        // والتسجيلُ يفتحُ وصلةَ API دائمةً على راوتر، والتجاهلُ والإرجاعُ يحرِّكُما.
        new("MikroTikDiscoveryController.cs", "method:Sweep", "Admin", "mikrotik.discovery.sweep"),
        new("MikroTikDiscoveryController.cs", "method:Probe", "Admin", "mikrotik.discovery.probe"),
        new("MikroTikDiscoveryController.cs", "method:AddManual", "Admin", "mikrotik.discovery.manual.add"),
        new("MikroTikDiscoveryController.cs", "method:Ignore", "Admin", "mikrotik.discovery.ignore"),
        new("MikroTikDiscoveryController.cs", "method:Restore", "Admin", "mikrotik.discovery.restore"),
        new("MikroTikDiscoveryController.cs", "method:Register", "Admin", "mikrotik.discovery.register"),

        // ===== م٣ من #422 (٢٠٢٦-١٢-٣٠): قالبُ التجهيزِ والراوترُ مباشرةً =====
        //
        // خمسةُ أبوابٍ كانتِ الإدارةَ وحدَها، فخمسةُ رموزٍ لا قالبَ يملِكُها. القالبُ
        // ثلاثتُها على حدةٍ لأنَّ الخطرَ فيها ثلاثُ درجاتٍ: الحفظُ نصٌّ في جدولٍ، والحذفُ
        // سطرٌ يخرجُ، والدفعُ أوامرُ تُنفَّذُ على جهازٍ حيٍّ يجرُّ خلفَهُ مشتركينَ.
        new("MikroTikProfilesController.cs", "method:Save", "Admin", "mikrotik.profile.save"),
        new("MikroTikProfilesController.cs", "method:Delete", "Admin", "mikrotik.profile.delete"),
        new("MikroTikProfilesController.cs", "method:Apply", "Admin", "mikrotik.profile.apply"),

        // حذفُ المشتركِ من الراوترِ أعمقُ من فصلِ جلستِهِ: الفصلُ يُعيدُهُ الطلبُ، والحذفُ
        // يُمحو السطرَ الذي يقرَأُراهُ RADIUS. وصفُّ السرعةِ يقرِّرُ سقفَ من يقرَأُهُ.
        new("MikroTikController.cs", "method:DeleteUser", "Admin", "mikrotik.subscriber.delete"),
        new("MikroTikController.cs", "method:AddProfile", "Admin", "mikrotik.ppp.profile.create"),

        // ===== م٤ من #422 (٢٠٢٦-١٢-٣٠): خمسةُ أبوابَ للعميلِ في النافذةِ =====
        //
        // أربعةٌ منها كانتْ نصَّ «Admin,Employee» يسمّي يدَ النافذةِ حرفًا حرفًا، فكلُّ
        // رمزٍ من أربعتِها مُمنَحٌ لقالبِ الموظفِ وحدَهُ: التوسيعُ ممنوعٌ والتضييقُ مثلُهُ،
        // فلو تُرِكَتْ بلا منحٍ لخرجَتْ يدٌ كانتْ داخلَ البابِ. أمَّا الخامسُ
        // («clients.password.set») فبابُهُ كانَ نصَّ «Admin» وحدَهُ، فرمزُهُ لا قالبَ لهُ.
        new("ClientsController.cs", "method:GetNextIdentifiers", "Admin,Employee", "clients.identifiers.view"),
        new("ClientsController.cs", "method:BulkAssignBranch", "Admin,Employee", "clients.branch.assign"),
        new("ClientsController.cs", "method:UpdateSubscriptionDates", "Admin,Employee", "clients.subscription.dates"),
        new("ClientsController.cs", "method:ResetPassword", "Admin,Employee", "clients.password.issue"),
        new("ClientsController.cs", "method:SetPassword", "Admin", "clients.password.set"),

        // ===== م٥ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابٍ للرفوفِ في المخزونِ =====
        //
        // سبعةٌ منها في «Materials» و«Products» وثامنٌ في «Warehouses». التقسيمُ باليدِ
        // لا بالموضوعِ: قائمةُ الإنشاءِ «Admin,Accountant,Employee» وقائمةُ التعديلِ
        // «Admin,Accountant»، فرمزٌ واحدٌ يجمعهما كانَ إمَّا أن يُوسّعَ التعديلَ
        // للنافذةِ وإمَّا أن يقطعَ الإنشاءَ عنها — والمالكُ منعَ الأمرينِ معًا. ثلاثةُ
        // أبوابٍ كانتْ «Admin» وحدَها (حذفُ مادةٍ وحذفُ منتجٍ وحذفُ مستودعٍ) فرموزُها
        // لا قالبَ لهُا. ولم يبقَ في هذهِ الملفاتِ الثلاثةِ قائمةٌ نصيَّةٌ إلا قراءةَ
        // «Warehouses/GetAll»: «warehouses.view» في «CatalogOnlyRegister»
        // بقرارِ المالكِ، فلا بابَ يربطُهُ، والقائمةُ حاجزُهُ الوحيدُ.
        new("MaterialsController.cs", "method:PosImport", "Admin,Accountant", "materials.import"),
        new("MaterialsController.cs", "method:Create", "Admin,Accountant,Employee", "materials.create"),
        new("MaterialsController.cs", "method:Update", "Admin,Accountant", "materials.update"),
        new("MaterialsController.cs", "method:Delete", "Admin", "materials.delete"),
        new("ProductsController.cs", "method:Create", "Admin,Accountant,Employee", "products.create"),
        new("ProductsController.cs", "method:Update", "Admin,Accountant", "products.update"),
        new("ProductsController.cs", "method:Delete", "Admin", "products.delete"),
        new("WarehousesController.cs", "method:Delete", "Admin", "warehouses.delete"),

        // ===== م٦ من #422 (٢٠٢٦-١٢-٣٠): سبعةُ أبوابٍ للمالِ في الدفاترِ =====
        //
        // خمسةٌ منها كانتْ تسمّي النافذةَ مع المحاسبِ («Admin,Accountant,Employee» أربعٌ،
        // و«Admin,Accountant,SalesPerson,Employee» واحدةٌ لمبيعِ النافذةِ) فخمسةُ رموزٍ
        // تُمنَحُ حيثُ سمَّى النصُّ. وبابانِ كانا «Admin» وحدَهُما — حذفُ سندٍ من سجلِّ
        // الماليةِ أضيقَ من «expenses.manage» الذي يقرَأُهُ المحاسبُ على بابِ المصاريفِ،
        // وقلعُ عقدةٍ من الشجرةِ أضيقُ من «accounts.manage» — فرمزَاهُ بلا قالبٍ،
        // ودمجُ أيِّهما في رمزِ التعديلِ اتساعٌ منعَهُ المالكُ.
        new("FinancialController.cs", "method:DeleteExpense", "Admin", "expenses.voucher.delete"),
        new("AccountsController.cs", "method:Delete", "Admin", "accounts.delete"),
        new("PurchaseInvoicesController.cs", "method:Create", "Admin,Accountant,Employee", "purchases.invoice.create"),
        new("PurchasesController.cs", "method:Create", "Admin,Accountant,Employee", "purchases.create"),
        new("SalesInvoicesController.cs", "method:Create", "Admin,Accountant,Employee", "sales.invoice.create"),
        new("SalesController.cs", "method:Sell", "Admin,Accountant,SalesPerson,Employee", "sales.create"),

        // ===== م٧ من #422 (٢٠٢٦-١٢-٣٠): أربعةُ حواجزَ صنفيةٍ =====
        //
        // حاجزٌ واحدٌ على الصنفِ يغطي عشرينَ فعلاً أو أكثر، فلا سطرَ لكلِّ بابٍ يسمّي
        // قائمةً: السجلُّ يقرأُ الحواجزَ نفسَها لا غرفَها، و«PtpLinks» استثناءٌ لأنَّ كلَّ
        // غرفتِهِ كانتْ تسمّي رمزَها تحتَ الحاجزِ — فسطرٌ لكلِّ غرفةٍ وحاجزٌ سقطَ.

        // الجردُ برجٌ وراوترٌ ونقطةُ وصولٍ ومجمّعُ توزيعٍ وجهازُ مشتركٍ: قراءةً وكتابةً
        // وحذفاً في اثنينِ وعشرينَ فعلاً. النصُّ القديمُ «Admin,Technician» لم يفرّقْ بينَ
        // النظرِ واليدِ، فتقسيمُ الرمزِ كانَ يمنحُ الشاشةَ خانةً لا تُغيّرُ سلوكًا — فبقيَ
        // رمزٌ واحدٌ يملِكُهُ القالبُ التقنيُّ وحدَهُ، والشجرةُ تُثبتُ أنَّ لا قالبًا ثانٍ.
        new("NetworkInventoryController.cs", "class:NetworkInventoryController", "Admin,Technician", "network.inventory.manage"),

        // الوصلاتُ الستُّ: الحاجزُ الصنفِيُّ كانَ «Admin,Technician» وفوقَهُ على كلِّ بابٍ
        // رمزُهُ — «ptp.view» للقراءاتِ الثلاثِ و«ptp.manage» للكتاباتِ الثلاثِ، وحاملُو
        // الرمزينِ في الكتالوجِ هما القالبُ التقنيُّ مع الإدارةِ المتجاوزةِ، أيْ نفسُ
        // الأيديِ حرفيًّا. فسقطَ الحاجزُ بلا رمزٍ جديدٍ: لا منحٌ زادَ ولا يدٌ نَقَصَتْ.
        new("PtpLinksController.cs", "method:GetLinks", "Admin,Technician", "ptp.view"),
        new("PtpLinksController.cs", "method:GetLink", "Admin,Technician", "ptp.view"),
        new("PtpLinksController.cs", "method:Discover", "Admin,Technician", "ptp.view"),
        new("PtpLinksController.cs", "method:CreateLink", "Admin,Technician", "ptp.manage"),
        new("PtpLinksController.cs", "method:UpdateLink", "Admin,Technician", "ptp.manage"),
        new("PtpLinksController.cs", "method:DeleteLink", "Admin,Technician", "ptp.manage"),

        // ثلاثُ غرفٍ عاليةُ القدرةِ: فصلُ جلسةٍ حيّةٍ بـCoA، وسرعةٌ جديدةٌ بقطعٍ فوريٍّ،
        // وأمرُ SSH على الراوترِ. كانَ «Admin» وحدَهُ فرمزُهُ لا قالبَ لهُ؛ ومن يُعطِهِ
        // إيّاهُ يُعطِ ما كانتِ الإدارةُ تستأثرُ بهِ، لا أكثرَ ولا أقلَّ.
        new("DeviceControlController.cs", "class:DeviceControlController", "Admin", "mikrotik.device.control"),

        // الاستيرادُ يمسحُ الأرصدةَ ويعيدُ بناءَها من ملفِ POS: معاينةٌ وتطبيقٌ وتراجعٌ
        // وقالبٌ. بابانِ كانَ «Admin» (الاستيرادُ والدفاترُ)، فرمزُهُ بلا قالبٍ، ولا
        // قالبٍ يملكُ أن يقرَبَ دفترَ أستاذٍ حيًّا.

        // ===== م٨ من #422 (٢٠٢٦-١٢-٣٠): ثمانيةُ أبوابٍ للإدارةِ والضبطِ =====
        //
        // أربعةُ حواجزَ صنفيةٍ وأربعةُ أفعالٍ. خمسةٌ من الثمانيةِ كانتْ «Admin» وحدَها
        // فرموزُها لا قالبَ لهُا، وواحدةٌ «Admin,Accountant» فورثَها المحاسبُ،
        // وواحدةٌ سمَّتْ ثلاثَ أيَدٍ في القوالبَ فورثتْها، وأمَّا السابعةُ والثامنةُ
        // فراحتْ لرمزَيْنِ قائمَيْنِ لا يملِكُهُما قالبٌ («plans.manage» و
        // «settings.manage») لأنَّ البابَ كانَ يدًا واحدةً والرمزَ كذلكَ.

        // البناءُ يمسحُ ساعاتٍ ويعيدُ حسابَها من radacct: من يملِكُ الزرَّ يملِكُ
        // القاعدةَ، فلا قالبَ يقرَعُهُ اليومَ ومن يُسنَدْ إليهِ يُسنَدُ باسمِهِ.
        new("AnalyticsController.cs", "method:Rebuild", "Admin", "analytics.rebuild"),

        // البطاقةُ الجامعةُ كانتْ نصَّ الصنفِ يسمّي أربعَ أيَدٍ حرفًا حرفًا، فوراها
        // رمزٌ واحدٌ في ثلاثةِ قوالبَ والإدارةُ تتجاوزُ: المحاسبُ وموظفُ المبيعاتِ
        // لم يسمِّهِما النصُّ، فلا خامسةَ لهُما.
        new("SubscriberOverviewController.cs", "class:SubscriberOverviewController", "Admin,Employee,Support,Technician", "clients.overview.view"),

        // الاستيرادُ بالآلةِ يكتبُ مشتركينَ ويدخلُ RADIUSَ باسمِهِم: معاينةٌ وتطبيقٌ
        // وتراجعٌ وسجلُّ الدفعاتِ وقالبٌ وتصديرٌ خلفَ حاجزٍ واحدٍ كانَ «Admin».
        new("SubscriberImportController.cs", "class:SubscriberImportController", "Admin", "clients.import"),

        // الموزّعونَ والمحفظاتُ: ثمانيةُ أبوابٍ تحتَ حاجزٍ يسمّي المحاسبَ على
        // القراءةِ والكتابةِ وشحنِ الحافظةِ والخصمِ منها، فلا تقسيمَ يُغيّرُ سلوكًا.
        new("ResellersController.cs", "class:ResellersController", "Admin,Accountant", "resellers.manage"),

        // إعادةُ الضبطِ القسريةُ تكشفُ السرَّ في الردِّ: بابٌ رابعٌ لكلمةِ مرورِ
        // الزبونِ لا يُجمَعُ معَ الإصدارِ ولا معَ التغييرِ، لأنَّ كلاًّ منهُما يسمّي
        // يدًا لم تسمِّها هذهِ القائمةُ، ولا قالبَ لهُ.
        new("AuthController.cs", "method:ResetPassword", "Admin", "clients.password.override"),

        // شرائحُ السرعةِ تُحصي ما في radreply لا ما في الدفترِ: كانتْ «Admin»،
        // و«plans.manage» لا قالبَ لهُ، فاليدُ واحدةٌ والشاشةُ (UnifyPlanDialog)
        // التي كانتْ تطلبُ الرمزَ تُجابُ الآنَ بهِ.
        new("PlansController.cs", "method:SpeedGroups", "Admin", "plans.manage"),

        // تقريرُ الأدوارِ يُسمّي الناسَ وأدوارَهُم: أوسعُ من قراءةِ اللوائحِ، فرمزُهُ
        // لا قالبَ لهُ، وحاجزُ الصنفِ «reports.view» باقٍ فوقَهُ كما كانَ.
        new("ReportsController.cs", "method:GetEmployeesReport", "Admin", "reports.employees.view"),

        // الإعداداتُ العامةُ صنفٌ كلُّهُ «Admin» بستِّ غرفٍ: الرمزُ قائمٌ في الكتالوجِ
        // لا يملِكُهُ قالبٌ، والشاشةُ كانتْ تُسمّيهِ في القائمةِ والبابُ يردُّهُ —
        // فالتحويلُ يُسكِتُ التناقضَ ولا يُوسّعُ يدًا.
        new("SystemSettingsController.cs", "class:SystemSettingsController", "Admin", "settings.manage"),

        // ===== الجولةُ الخامسةُ من #15، كما دُمِجَتْ في هذهِ الشجرةِ (٢٠٢٧-٠١-٠٢) =====

        // صفيحةُ «Admin» على صنفِ «LedgerImportController» صارتْ رمزًا على كلِّ بابٍ،
        // والتراجعُ رمزَهُ المستقلَّ لأنَّهُ محوُ قيودٍ من الدفترِ الحيِّ لا إضافةُ سطرٍ:
        // لا قالبَ يملِكُ الرمزَيْنِ، فحملةُ البابِ زائدَ الإدارةِ المتجاوزةِ هي «Admin»
        // نفسُها التي سمتْها القائمةُ القديمةُ حرفيًّا.
        new("LedgerImportController.cs", "method:Preview", "Admin", "ledger.import"),
        new("LedgerImportController.cs", "method:Apply", "Admin", "ledger.import"),
        new("LedgerImportController.cs", "method:Template", "Admin", "ledger.import"),
        new("LedgerImportController.cs", "method:Undo", "Admin", "ledger.import.undo"),

        // «POST /api/expenses» صارَ خلفَ سِمتَيْنِ راكبتَيْنِ (AND) لا سِمةٍ واحدةٍ برمزَيْنِ:
        // «expenses.create» يحمي الفعلَ في الطريقَيْنِ معًا فلا يبقى بابٌ لا تُغلِقُهُ الشاشةُ،
        // و«expenses.voucher.create» يسمِّي المسارَ الخلفيَّ وحدَهُ. التكافؤُ هُنا تضييقٌ
        // مقيسٌ لا مدَّعىً: لا ملفَّ في «frontend/src» يذكُرُ «/expenses» (الواجهةُ تقرَعُ
        // «/financial/expense» وحدها — مقيسٌ في Financial.tsx)، فاليدُ الثالثةُ التي سمتْها
        // القائمةُ القديمةُ لم تكنْ شاشةً بل مسارًا. والسطرُ واحدٌ لأنَّ البابَ بابٌ، وأمَّا
        // أصحابُهُ فالتقاطعُ لا الاتحادُ: {حَمَلةُ create} ∩ {حَمَلةُ voucher} = {Accountant}
        // زائدَ الإدارةِ المتجاوزةِ. والسجلُّ يسمِّي ما انغلَقَ عليهِ البابُ {Admin,
        // Accountant} لا ما سمتْهُ القائمةُ القديمةُ «Admin,Accountant,Employee» (5668ad1):
        // اليدُ الثالثةُ اسمٌ في قالبِ «expenses.voucher.create» لا زرٌّ في شاشةٍ،
        // والتضييقُ مكتوبٌ هنا لا مدفونٌ — والقرارُ فيهِ بيدِ المالكِ لا اجتهادُ الدمجِ.
        new("ExpensesController.cs", "method:Add", "Admin,Accountant", "expenses.create",
            And: new[] { "expenses.voucher.create" }),
    };

    [Fact]
    public void ConversionLedger_IsTheOneHundredTwentyFourApprovedDoors()
    {
        // سطرٌ لكلِّ بابٍ لا لكلِّ رمزٍ: بابٌ برمزٍ واحدٍ وسِمةٍ واحدةٍ، وبابٌ برمزَيْنِ
        // في سِمةٍ واحدةٍ («Also») أو في سِمتَيْنِ راكبتَيْنِ («And») يظلُّ سطرًا واحدًا،
        // لأنَّ القرارَ الذي يُراجَعُ هو البابُ.
        Assert.Equal(124, LedgerDoors.Length);
        Assert.Equal(124, LedgerDoors.Select(d => (d.File, d.Anchor)).Distinct().Count());
        Assert.Equal(
            new[]
            {
                "accounts.delete", "accounts.manage", "analytics.rebuild", "backup.manage", "branches.manage",
                "cashboxes.manage",
                "clients.activate", "clients.branch.assign", "clients.create", "clients.delete",
                "clients.delete.permanent", "clients.identifiers.view", "clients.import", "clients.merge",
                "clients.overview.view", "clients.password.issue", "clients.password.override",
                "clients.password.set", "clients.subscription.dates", "clients.suspend", "expenses.create",
                "expenses.manage", "expenses.voucher.create", "expenses.voucher.delete", "invoices.create",
                "invoices.pay", "ledger.import", "ledger.import.undo", "materials.create",
                "materials.delete", "materials.import",
                "materials.update", "mikrotik.device.config.view", "mikrotik.device.control",
                "mikrotik.device.create", "mikrotik.device.delete", "mikrotik.device.tower.adopt",
                "mikrotik.device.update", "mikrotik.discovery.ignore", "mikrotik.discovery.manual.add",
                "mikrotik.discovery.probe", "mikrotik.discovery.register", "mikrotik.discovery.restore",
                "mikrotik.discovery.sweep", "mikrotik.nas.sync", "mikrotik.ppp.profile.create",
                "mikrotik.profile.apply", "mikrotik.profile.delete", "mikrotik.profile.save",
                "mikrotik.subscriber.delete", "mikrotik.subscriber.manage", "network.inventory.manage",
                "payments.view", "plans.manage", "products.create", "products.delete", "products.update",
                "ptp.manage", "ptp.view", "purchases.create", "purchases.invoice.create", "purchases.manage",
                "quotations.manage", "radius.auth.probe", "radius.connection.test", "radius.policy.apply",
                "radius.policy.view", "radius.reconcile.apply", "radius.reconcile.view", "radius.stale.close",
                "radius.stale.view", "reports.employees.view", "reports.view", "resellers.manage",
                "sales.create", "sales.invoice.create", "sales.manage", "settings.manage", "settlements.manage",
                "stock.adjust", "stock.reconcile", "stock.transfer", "subscriptions.create",
                "subscriptions.edit", "warehouses.delete", "warehouses.manage",
            },
            LedgerDoors.SelectMany(d => d.Codes).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray());

        var catalog = CatalogCodes();
        var missing = LedgerDoors.SelectMany(d => d.Codes.Select(c => (d, c)))
            .Where(x => !catalog.Contains(x.c))
            .Select(x => $"{x.d.File}.{x.d.Anchor} → {x.c}")
            .ToList();

        // رمزٌ ليسَ في الكتالوجِ لا يمنحُهُ دورٌ أبدًا: البابُ ينغلِقُ على الإدارةِ وحدَها،
        // فيُغلَقُ على محاسبٍ كانَ يقرَعُهُ — اتساعٌ عكسيٌّ لا يراهُ أحدٌ.
        Assert.True(missing.Count == 0,
            "أكوادٌ في سجلِّ التحويلِ لا وجودَ لها في الكتالوجِ:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    /// <summary>
    /// التكافؤُ في الاتجاهينِ: من يقرَعُ البابَ اليومَ (نصًّا أو رمزًا) هو من كانَ يقرَعُهُ
    /// بالأمسِ حرفيًّا. لا موظفٌ يدخلُ لم يكن داخلًا، ولا موظفٌ يُخرَجُ وهو يعملُ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_StillGuardsTheRolesItGuardedBefore()
    {
        var grants = SeedGrants();
        var failures = new List<string>();

        foreach (var door in LedgerDoors)
        {
            var expected = Roles(door.RecordedRoles);
            var block = GuardBlock(door.File, door.Anchor);

            var literal = Regex.Matches(block, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)""")
                .Select(m => m.Groups[1].Value).ToList();
            var codes = Regex.Matches(block, @"\[HasPermission\(\s*(?<args>[^)]*)\)")
                .Select(m => Regex.Matches(m.Groups["args"].Value, @"""([^""]+)""")
                    .Cast<Match>().Select(s => s.Groups[1].Value).ToList())
                .Where(a => a.Count > 0)
                .ToList();

            if (literal.Count == 0 && codes.Count == 0)
            {
                failures.Add($"{door.File}:{door.Anchor} لا قائمةَ ولا رمزَ — البابُ بلا حارسٍ، لكلِّ موظفٍ يعبرُ.");
                continue;
            }

            // لم يتحوَّلْ بعدَ: القائمةُ نفسُها هي العقدُ، وأيُّ تغييرٍ فيها توسيعٌ أو تضييقٌ.
            foreach (var list in literal)
            {
                if (!SetsEqual(Roles(list), expected))
                    failures.Add($"{door.File}:{door.Anchor} القائمةُ \"{list}\" ≠ ما كانَ \"{door.RecordedRoles}\".");
            }

            // تحوَّلَ (أو يُحوَّلُ): حملةُ البابِ + الإدارةُ المتجاوزةُ = نفسُ الأيدي.
            // سِمةٌ واحدةٌ تجمعُ رمزَيْنِ تعني OR في «HasPermissionAttribute»، وسِمتانِ على
            // بابٍ واحدٍ تعنيانِ AND، فالاتحادُ داخلَ السمةِ والتقاطعُ بينَ السماتِ. من يقرأُ
            // الرمزَ الأولَ وحدَهُ يرى بابًا مُغلَقًا على موظفٍ يقرَعُهُ بالرمزِ الثاني.
            if (codes.Count > 0)
            {
                // حملةُ الرمزِ هم الأدوارُ التي يذكرُها قالبُ المنحِ لا مفتاحٌ في القاموسِ:
                // «grants» دورٌ ← أكوادُهُ، فالاتجاهُ معكوسٌ، ومن يقرؤهُ كما يُقرأُ المفتاحُ
                // يرى بابًا لا يفتحُ لأحدٍ مهما كانَ منحُهُ واسعًا.
                var holders = HoldersOfTemplateRole(grants, codes[0]);
                holders.Add("Admin");
                foreach (var attr in codes.Skip(1))
                {
                    var next = HoldersOfTemplateRole(grants, attr);
                    next.Add("Admin");
                    holders.IntersectWith(next);
                }

                if (!SetsEqual(holders, expected))
                {
                    var extra = holders.Where(r => !expected.Contains(r, StringComparer.Ordinal)).OrderBy(r => r, StringComparer.Ordinal);
                    var lost = expected.Where(r => !holders.Contains(r, StringComparer.Ordinal)).OrderBy(r => r, StringComparer.Ordinal);
                    failures.Add($"{door.File}:{door.Anchor} رموزُ [{string.Join("] و [", codes.Select(c => string.Join("|", c)))}] " +
                                 $"تُعطي [{Join(holders)}] بدلَ [{door.RecordedRoles}] — " +
                                 $"زيادةٌ [{string.Join(",", extra)}] ونقصٌ [{string.Join(",", lost)}].");
                }

                // البابُ المُغلَقُ برمزٍ يجبُ أن يبقى بيدِ الإدارةِ: لا بوابةٌ تُغلَقُ على مالكِ النظامِ.
                if (!holders.Contains("Admin", StringComparer.Ordinal))
                    failures.Add($"{door.File}:{door.Anchor} الإدارةُ لا تعبرُ رموزَ البابِ.");
            }
        }

        Assert.True(failures.Count == 0,
            "خرقُ مبدأِ التكافؤِ الأمنيِّ:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    /// <summary>حملةُ سِمةِ «HasPermission»: من يملِكُ رمزًا واحدًا من رموزِها على الأقلِّ.</summary>
    private static HashSet<string> HoldersOfTemplateRole(
        Dictionary<string, HashSet<string>> grants, IReadOnlyCollection<string> codes) =>
        grants.Where(kv => codes.Any(c => kv.Value.Contains(c, StringComparer.Ordinal)))
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.Ordinal);

    private static string Join(IEnumerable<string> values) =>
        string.Join(",", values.OrderBy(v => v, StringComparer.Ordinal));

    /// <summary>
    /// السجلُّ قرارٌ لا وعدٌ: لكلِّ بابٍ رمزُ الكتالوجِ على حارسِهِ بحرفيَّةِ سِمتِهِ — رمزًا
    /// كانَ أو رمزَيْنِ بمعنى OR — ولا قائمةَ أدوارٍ نصيَّةٍ على ذلكَ البابِ. بلا هذا الشرطِ
    /// يبقى الحارسُ أخضرَ على بابٍ لم يُحوَّلْ بعدُ لأنَّ قائمتَهُ النصيَّةَ تساوي نفسَها،
    /// فيُقرَأُ السجلُّ نجاحًا وهو انتظارٌ.
    ///
    /// وشرطُ «And» معكوسُ هذا الانتظارِ: سِمةٌ راكبةٌ ثانيةٌ يجبُ أن تُقرَأَ في الشجرةِ
    /// سطرًا مستقلًّا، فلو اكتُفِيَ بالأولى لكانَ البابُ أوسعَ ممّا يقرؤُهُ الحارسُ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_IsGuardedByItsCodesAlone()
    {
        foreach (var door in LedgerDoors)
        {
            var block = GuardBlock(door.File, door.Anchor);
            var where = $"{door.File}:{door.Anchor}";

            OrdinalText.Has(door.AttributeText, block, where);
            OrdinalText.Lacks("[Authorize(Roles =", block, where);

            foreach (var stacked in door.AndAttributeTexts)
                OrdinalText.Has(stacked, block, where);

            // كمُّ السماتِ جزءٌ من العقدِ: سِمةٌ ثالثةٌ تُزادُ على البابِ بلا سطرٍ في
            // السجلِّ شرطٌ رابعٌ لا يقرؤُهُ أحدٌ، وسِمةٌ تُحذَفُ تجعلُ AND اتحادًا.
            var attrs = Regex.Matches(block, @"\[HasPermission\(").Count;
            Assert.Equal(1 + door.AndAttributeTexts.Length, attrs);
        }
    }

    /// <summary>
    /// الشجرةُ تُقرَأُ نصًّا، والبناءُ يخرِجُ ما فُسِّرَ: وسمٌ على فعلٍ لا يُبنى عليهِ، أو
    /// رمزٌ كُتِبَ في شرحٍ لا في سطرٍ، يبقيانِ أخضرَ في الحارسِ النصيِّ ومفتوحَ السلوكِ.
    /// فالتكرارُ هنا على الصنفِ المحوَّلِ لا على ملفِهِ، بقراءةِ «CustomAttributeData»:
    /// حقولُ الحاجزِ خاصَّةٌ فلا تُقرَأُ من نسخةٍ محقَّنةٍ، والقراءةُ بلا تخصيصٍ لا تُوقِعُ
    /// أثرًا جانبيًّا ولا تُحمِّلُ صنفًا لا يحتاجُهُ الاختبارُ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_IsCompiledWithItsCode()
    {
        var assembly = typeof(HasPermissionAttribute).Assembly;
        var failures = new List<string>();

        // مفتاحُ اليقظةِ: العينُ التي لا تُبصرُ قائمةً نصيَّةً في بابٍ لم يُحوَّلْ لا تشهدُ
        // بغيابِها في بابٍ حُوِّلَ — فذاكَ شهادةٌ عمياءُ لا براءةٌ. والمحاسبةُ خارجَ السجلِّ
        // بقائمتِها كما هي، فهي الشاهدُ الحيُّ على أنَّ القراءةَ تقرأُ.
        var unconverted = CompiledType(assembly, "AccountingController.cs");
        if (unconverted is null)
            failures.Add("مفتاحُ اليقظةِ: الصنفُ AccountingController غيرُ مقروءٍ في جامعةِ البناءِ.");
        else if (!CustomAttributeData.GetCustomAttributes(unconverted)
                     .SelectMany(AuthorizeRoles).Any(r => !string.IsNullOrEmpty(r)))
            failures.Add("مفتاحُ اليقظةِ: قائمةُ أدوارِ AccountingController لم تُقرَأْ، " +
                         "فكلُّ «لا أدوارَ» في السجلِّ مبنيةٌ على عينٍ عمياءَ.");

        foreach (var door in LedgerDoors)
        {
            var where = $"{door.File}:{door.Anchor}";
            var type = CompiledType(assembly, door.File);
            if (type is null)
            {
                failures.Add($"{where} الصنفُ المحوَّلُ غيرُ موجودٍ في جامعةِ البناءِ.");
                continue;
            }

            var memberAttributes = new List<CustomAttributeData>();
            memberAttributes.AddRange(CustomAttributeData.GetCustomAttributes(type));

            if (door.Anchor.StartsWith("method:", StringComparison.Ordinal))
            {
                var actions = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => string.Equals(m.Name, door.Anchor[7..], StringComparison.Ordinal))
                    .ToList();
                if (actions.Count != 1)
                {
                    failures.Add($"{where} الأفعالُ المحقَّنةُ بهذا الاسمِ {actions.Count} لا واحدًا، فبابُ السجلِّ مبهمٌ.");
                    continue;
                }

                memberAttributes = CustomAttributeData.GetCustomAttributes(actions[0]).ToList();
            }

            var codes = memberAttributes.SelectMany(PermissionCodes).ToList();
            var uncompiled = door.Codes.Where(c => !codes.Contains(c, StringComparer.Ordinal)).ToList();
            if (uncompiled.Count > 0)
                failures.Add($"{where} الرموزُ [{string.Join(",", uncompiled)}] ليست في الحاجزِ المحوَّلِ، والواقعُ [{string.Join(",", codes)}].");

            // على البابِ نفسِهِ لا يجوزُ أن يبقى نصُّ أدوارٍ: الازدواجُ يعني أنَّ الرمزَ
            // زينةٌ وأنَّ القائمةَ هي الحاكمةُ، فتعودُ الشاشةُ عمياءَ عن قرارِ المنحِ.
            var roles = memberAttributes.SelectMany(AuthorizeRoles).ToList();
            if (roles.Any(r => !string.IsNullOrEmpty(r)))
                failures.Add($"{where} قائمةُ أدوارٍ نصيَّةٌ باقيةٌ على البابِ المحوَّلِ: [{string.Join(",", roles)}].");

            // الحارسُ الأولُ (سياسةٌ أو قائمةٌ على الصنفِ) يمنعُ توكنَ بوابةِ العميلِ قبلَ
            // أن يُسألَ الكتالوجُ، وهو شرطُ بقاءِ عقدِ «Client» كما كانَ في #368. أمَّا إذا
            // لم يكنْ فالوجهُ الثالثُ كافٍ هنا لا التفافٌ: البابُ نفسُهُ يقفُ عليهِ رمزٌ،
            // و«HasPermissionAttribute» يردُّ «Type=client» بـForbidResult قبلَ سؤالِ
            // الكتالوجِ — مقيسٌ في «CodeGuard_Alone_RefusesTheClientPortalBeforeTheCatalog»
            // و«ConvertedDoorParityTests». و«InvoicesController» هو البابُ الذي لا يملكُ
            // الأولَ ولا الثانيَ لأنَّ صنفَهُ «[Authorize]» مجرَّدٌ عمدًا: فسادُ السياسةِ
            // عليهِ يقطعُ بوابةَ العميلِ وينقضُ شرطَ المالكِ «لا تغيّرْ عقودَ العميلِ».
            var typeGuards = CustomAttributeData.GetCustomAttributes(type)
                .SelectMany(a => PermissionCodes(a).Concat(AuthorizeRoles(a).Select(r => r ?? ""))).ToList();
            var staffPolicy = CustomAttributeData.GetCustomAttributes(type)
                .Any(a => a.AttributeType == typeof(AuthorizeAttribute) &&
                          a.NamedArguments.Any(n => n.MemberName == nameof(AuthorizeAttribute.Policy) &&
                                                   string.Equals(n.TypedValue.Value as string, "Staff", StringComparison.Ordinal)));
            if (!staffPolicy && !typeGuards.Any(g => !string.IsNullOrEmpty(g)) &&
                !codes.Contains(door.Code, StringComparer.Ordinal))
                failures.Add($"{where} الصنفُ {type.Name} بلا سياسةِ «Staff» ولا حارسٍ، والبابُ بلا رمزٍ: " +
                             "بابُ العميلِ يسبقُ الكتالوجَ.");
        }

        Assert.True(failures.Count == 0,
            "البابُ المحوَّلُ لم يُبنَ كما يقرؤُهُ الحارسُ النصيُّ:" + Environment.NewLine +
            string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// كلُّ بابٍ في السجلِّ يقفُ خلفَ حاجزٍ يردُّ توكنَ بوابةِ العميلِ قبلَ أن يُسألَ
    /// الكتالوجُ، بأحدِ ثلاثةِ وجوهٍ: سياسةُ «Staff» على الصنفِ، أو قائمةُ أدوارٍ على الصنفِ
    /// لا تسمّي «Client»، أو رمزُ البابِ نفسُهُ لأنَّ «HasPermissionAttribute» يُرجِعُ
    /// ForbidResult على توكنِ العميلِ أولَ سطرٍ — مقيسٌ وحدَهُ في
    /// «CodeGuard_Alone_RefusesTheClientPortalBeforeTheCatalog» أسفلَ هذا.
    ///
    /// الوجهُ الثالثُ ضروريٌّ لا التفافٌ: «InvoicesController» لا يملكُ الأولَ ولا الثانيَ
    /// لأنَّ صنفَهُ يحملُ «[Authorize]» مجرَّدًا عمدًا — باباهُ في «د١» يخدمانِ العميلَ
    /// نفسَهُ، فسياسةُ «Staff» عليهِ تقطعُ بوابةَ العميلِ وتُنقِضُ شرطَ المالكِ «لا تغيّرْ
    /// عقودَ العميلِ». والحارسُ المحوَّلُ هناك «invoices.create» و«invoices.pay»، وهما
    /// رمزٌ على البابِ يردُّ «Type=client» بلا لمسِ الكتالوجِ.
    /// </summary>
    [Fact]
    public void ConversionLedger_EveryDoor_StillRefusesTheClientPortal()
    {
        var failures = new List<string>();

        foreach (var door in LedgerDoors)
        {
            var where = $"{door.File}:{door.Anchor}";
            var classBlock = GuardBlock(door.File, ClassAnchor(Path.GetFileNameWithoutExtension(door.File)));
            var staffPolicy = classBlock.Contains("[Authorize(Policy = \"Staff\")]", StringComparison.Ordinal);
            var classRoles = Regex.Matches(classBlock, @"\[Authorize\(\s*Roles\s*=\s*""([^""]*)""")
                .Select(m => Roles(m.Groups[1].Value))
                .ToList();
            var classRefusesClient = classRoles.Count > 0 &&
                                     classRoles.All(r => !r.Contains("Client", StringComparer.Ordinal));

            if (staffPolicy || classRefusesClient) continue;

            // لا حاجزَ على الصنفِ يردُّ العميلَ: فالرمزُ على البابِ هو الحاجزُ، وهو مقرونٌ
            // ببصمتِهِ النصيَّةِ هنا وإلا كانَ الوجهُ الثالثُ وعدًا لا دليلًا.
            var block = GuardBlock(door.File, door.Anchor);
            if (!block.Contains(door.AttributeText, StringComparison.Ordinal))
                failures.Add($"{where} لا سياسةُ «Staff» على الصنفِ ولا قائمةُ أدوارَ تسمّي العميلَ ولا رمزٌ على البابِ: " +
                             "بوابةُ العميلِ تصلُ إلى الكتالوجِ.");
        }

        Assert.True(failures.Count == 0,
            "بابٌ محوَّلٌ أوشكَ أن يفتحَ عقدَ «Client»:" + Environment.NewLine +
            string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// الشاهدُ على الوجهِ الثالثِ: الحاجزُ يردُّ توكنَ العميلِ بنفسِهِ، بلا قاعدةٍ ولا كتالوجٍ
    /// ولا «RequestServices» — فالعينُ التي تعتمدُ عليهِ في الحارسِ السابقِ يجبُ أن تراهُ
    /// يعملَ، وإلا كانَ استبدالُ سياسةِ الصنفِ بالرمزِ ثغرةً صامتةً.
    /// </summary>
    [Theory]
    [InlineData("invoices.create")]
    [InlineData("settlements.manage")]
    [InlineData("clients.merge")]
    public async Task CodeGuard_Alone_RefusesTheClientPortalBeforeTheCatalog(string code)
    {
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Role, "Admin"),
            new Claim("Type", "client"),
        }, "TestAuth"));

        var context = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var filter = new AuthorizationFilterContext(context, new List<IFilterMetadata>());

        // لا scope ولا قاعدةَ: الطلبُ يُرفَضُ قبلَ أن تُمَسَّ أيُّ خدمةٍ، فلو سُئِلَ
        // الكتالوجُ لانفجرَ هذا الاختبارُ بدلَ أن ينجحَ — وهذا هو المطلوبُ.
        await new HasPermissionAttribute(code).OnAuthorizationAsync(filter);

        Assert.IsType<ForbidResult>(filter.Result);
    }

    // ==================== الأداةُ ====================

    /// <summary>
    /// الصنفُ المحوَّلُ كما بناهُ الإطارُ: اسمُ الملفِ لا يُغني عن مساحةِ الأسماءِ، فبابانِ
    /// في «ISPSystem.Controllers» و«ISPSystem.backend.Controllers» قد يتشابهانِ اسمًا.
    /// </summary>
    private static Type? CompiledType(Assembly assembly, string file)
    {
        var source = File.ReadAllText(RepoFile("Controllers", file));
        var ns = Regex.Match(source, @"^[ \t]*namespace\s+([A-Za-z0-9_.]+)", RegexOptions.Multiline).Groups[1].Value;
        return assembly.GetType($"{ns}.{Path.GetFileNameWithoutExtension(file)}", throwOnError: false);
    }

    /// <summary>«params string[]» في الحاجزِ: وسيطُ التخصيصِ يلفُّها قائمةً أو يُبقيها حرفًا واحدًا.</summary>
    private static IEnumerable<string> PermissionCodes(CustomAttributeData attribute)
    {
        if (attribute.AttributeType != typeof(HasPermissionAttribute)) return Array.Empty<string>();
        return attribute.ConstructorArguments.SelectMany(Flat);

        static IEnumerable<string> Flat(CustomAttributeTypedArgument arg) =>
            arg.Value switch
            {
                ReadOnlyCollection<CustomAttributeTypedArgument> list => list.Select(i => (string) i.Value!),
                string s => new[] { s },
                _ => Array.Empty<string>(),
            };
    }

    /// <summary>قوائمُ الأدوارِ النصيَّةُ على وسمِ «Authorize»: الحجةُ المسماةُ لا الموضعِيَّةُ.</summary>
    private static IEnumerable<string?> AuthorizeRoles(CustomAttributeData attribute)
    {
        if (attribute.AttributeType != typeof(AuthorizeAttribute)) return Array.Empty<string?>();
        return attribute.NamedArguments
            .Where(n => n.MemberName == nameof(AuthorizeAttribute.Roles))
            .Select(n => (string?) n.TypedValue.Value);
    }

    private static string MethodAnchor(string action) => "method:" + action;

    private static string ClassAnchor(string className) => "class:" + className;

    /// <summary>أسطرُ الوسومِ التي تسبقُ إعلانَ الصنفِ أو الطريقةِ، بعدَ حذفِ التعليقاتِ.</summary>
    private static string GuardBlock(string file, string anchor)
    {
        var source = StripComments(File.ReadAllText(RepoFile("Controllers", file)));
        var lines = source.Split('\n');

        int DeclIndex(string pattern) =>
            Array.FindIndex(lines, l => Regex.IsMatch(l, pattern));

        var index = anchor.StartsWith("method:", StringComparison.Ordinal)
            ? DeclIndex($@"public\s+(?:async\s+)?(?:Task<[^()]*>|IActionResult)\s+{Regex.Escape(anchor[7..])}\s*\(")
            : DeclIndex($@"class\s+{Regex.Escape(anchor[6..])}\b");

        Assert.True(index >= 0, $"لم يُعثر على \"{anchor}\" في {file}: تغيَّرَ اسمُ الفعلِ أو الصنفِ، فسِجلُّ التحويلِ يسمّي بابًا لا وجودَ له.");

        var collected = new List<string>();
        for (var i = index - 1; i >= 0; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("[", StringComparison.Ordinal)) break;
            collected.Insert(0, trimmed);
        }

        Assert.True(collected.Count > 0, $"لا وسومَ قبلَ \"{anchor}\" في {file}: انقلبَ ترتيبُ الإعلانِ أو سُرِقَ الحارسُ.");
        return string.Join("\n", collected);
    }

    private static HashSet<string> Roles(string commaSeparated) =>
        new(commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.Ordinal);

    private static bool SetsEqual(HashSet<string> a, HashSet<string> b) => a.SetEquals(b);

    /// <summary>«[\"Role\"] = new[] { \"code\", … }» في قالبِ المنحِ، بلا وسومِ الصنفِ ولا شروحٍ.</summary>
    internal static Dictionary<string, HashSet<string>> SeedGrants()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        var block = Regex.Match(source, @"DesiredRoleGrants\(\)\s*=>\s*new[^{]*\{(?<body>.*)", RegexOptions.Singleline);
        Assert.True(block.Success, "لم تُقرأْ قالبُ المنحِ من الكتالوجِ.");

        var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match role in Regex.Matches(block.Groups["body"].Value,
                     @"\[""(?<role>[A-Za-z]+)""\]\s*=\s*new[^{]*\{(?<codes>[^}]*)\}"))
        {
            var codes = Regex.Matches(role.Groups["codes"].Value, @"""(?<c>[a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)""")
                .Select(m => m.Groups["c"].Value);
            found[role.Groups["role"].Value] = new HashSet<string>(codes, StringComparer.Ordinal);
        }

        Assert.Equal(5, found.Count);
        Assert.Contains("SalesPerson", found.Keys, StringComparer.Ordinal);
        return found;
    }

    private static HashSet<string> CatalogCodes()
    {
        var source = StripComments(File.ReadAllText(RepoFile("PermissionSeed.cs")));
        return Regex.Matches(source, @"\bP\(\s*""([^""]+)""")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string RepoFile(params string[] parts)
    {
        var candidate = Path.Combine(new[] { RepositoryRoot() }.Concat(parts).ToArray());
        if (!File.Exists(candidate)) throw new FileNotFoundException($"لم يُعثر على {candidate}");
        return candidate;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Program.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new FileNotFoundException("Program.cs");
    }

    /// <summary>
    /// التعليقاتُ خارجَ النصِّ: الشرحُ بالعربيةِ يذكرُ صيغَ الحرسِ كثيرًا، ولو عدَّها
    /// الماسحُ لأصبحَ كلُّ تعديلٍ في شرحٍ انحرافًا في العدُّ. الأسطرُ تبقى فيبقى رقمُ
    /// السطرِ في رسالةِ الفشلِ دالًاّ.
    /// </summary>
    private static string StripComments(string source)
    {
        var kept = new StringBuilder(source.Length);
        var i = 0;
        var quote = '\0';
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (quote != '\0')
            {
                kept.Append(c);
                if (c == '\\' && next != '\0')
                {
                    kept.Append(next);
                    i += 2;
                    continue;
                }

                if (c == quote) quote = '\0';
                i++;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                kept.Append(c);
                i++;
                continue;
            }

            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
            }
            else if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') kept.Append('\n');
                    i++;
                }

                i += 2;
            }
            else
            {
                kept.Append(c);
                i++;
            }
        }

        return kept.ToString();
    }
}
