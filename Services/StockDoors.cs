using System;
using System.Collections.Generic;
using System.Linq;

namespace ISPSystem.Services
{
    /// <summary>
    /// ما يُلزِمُ الدفترَ من حركةِ المخزونِ: لا رقمَ في السجلِّ بلا سياسةٍ تُسمّي شاهدَهُ.
    /// </summary>
    public enum LedgerPolicy
    {
        /// <summary>مستندٌ يرحَّلُ بقيدِهِ: رأسُهُ يكتبُ دفترَهُ (AUTO-PUR، AUTO-COGS) ثم يعكسُهُ بالعكسِ المسمّى.</summary>
        Document,

        /// <summary>إعادةُ توزيعٍ لا تُغيِّرُ إجماليَّ المادة: رفٌّ لرفٍّ أو سطرٌ ناقصٌ يُشهَدُ،
        /// فلا وجهَ لقيدٍ لأنَّ الأصلَ لم يدخلْ ولم يخرجْ.</summary>
        Redistribution,

        /// <summary>فروقاتُ الجردِ: تُغيِّرُ إجماليَّ المادةِ وتُلزِمُ قيدَ 1501 مقابلَ 1201.</summary>
        CountDifference,

        /// <summary>بابٌ يُدخلُ القيمةَ أو يُخرجُها ولا يتركُ شاهداً في الدفترِ: فجوةٌ معلنةٌ
        /// تُسمَّى باسمِها وتنتظرُ قرارَ صاحبِ العملِ، ولا تُملَأُ برقمٍ مختلَعٍ.</summary>
        Unposted,
    }

    /// <summary>بابٌ واحدٌ من أبوابِ حركةِ المخزونِ: اسمُهُ كما يُخزَّنُ، ووسمُهُ كما يُقرَأُ على
    /// الشاشةِ، وسياسَتُهُ، وشاهدُهُ — أيُّ سطرٍ في الدفترِ يُقابِلُهُ، أو علَّةُ أنَّ لا سطرَ لهُ.
    /// </summary>
    public sealed class StockDoor
    {
        public StockDoor(string name, string label, LedgerPolicy policy, string witness)
        {
            Name = name;
            Label = label;
            Policy = policy;
            Witness = witness;
        }

        public string Name { get; }
        public string Label { get; }
        public LedgerPolicy Policy { get; }
        public string Witness { get; }
    }

    /// <summary>
    /// سجلُّ الأبوابِ — مصدرٌ واحدٌ لا قائمةٌ في كلِّ ملفٍ (#4/R).
    ///
    /// السجلُّ كانَ قائمةَ أسماءٍ للعرضِ وحدَها: «ReferenceType» كلمةٌ حرَّةٌ، فمن كتبَ باباً
    /// لم يسمَعُ بهِ أحدٌ مرَّتْ حركتُهُ وصارَ رقماً في ميزانِ المخزونِ يسألُهُ المحاسبُ يومَ
    /// إغلاقِ عامٍ لا يجدُ لهُ صاحباً. الحارسُ إذنَ عندَ الكتابةِ لا عندَ القراءةِ: بابٌ
    /// غيرُ مُسجَّلٍ يُرفَضُ، لأنَّ الحركةَ التي لا سياسةَ لها حركةٌ لا يُعرَفُ أينَ ذهبَ
    /// ثمنُها — و«لا تعتمدْ أيَّ رصيدٍ لا يمكنُ تفسيرُ مصدرِهِ» قولٌ في المصدرِ لا في الشاشةِ.
    ///
    /// والأربعُ سياساتٍ ليستْ حكماً بالفائدةِ: «Unposted» إقرارٌ بأنَّ الدفترَ ينتظرُ، لا
    /// أمرٌ باختراعِ قيدٍ بقيمةٍ تقديريةٍ — ذلكَ قرارُ صاحبِ العملِ لا قرارُ القلمِ، لأنَّ
    /// رقماً دخَلَ الميزانَ بلا شاهدٍ يبقى فيهِ سنينَ بعدَ أن يُنسى من كتَبَهُ.
    /// </summary>
    public static class StockDoors
    {
        /// <summary>البابُ الذي يُفتَحُ بلا اسمٍ: حركةٌ يدويةٌ، فراغُ الشاشةِ لا يُترَكُ بغيرِ تسميةٍ.</summary>
        public const string DefaultName = "Manual";

        private static readonly Dictionary<string, StockDoor> Doors =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Opening"] = new StockDoor("Opening", "رصيد افتتاحي", LedgerPolicy.Unposted,
                    "البطاقةُ تُنشَأُ برقمٍ (شاشةُ الموادِ، أو تفعيلُ المستودعاتِ على رصيدٍ قديمٍ) فلا فاتورةَ " +
                    "ولا تسويةَ تقفُ خلفَهُ: قيمتُهُ في المخزونِ رقمٌ بلا قيدِ افتتاحٍ، وهوَ قرارُ صاحبِ العملِ."),

                ["Manual"] = new StockDoor("Manual", "حركة يدوية", LedgerPolicy.Unposted,
                    "شاشةُ الحركاتِ اليدويةِ (جرَّةٌ تالفةٌ، عهدَةٌ، هديةٌ): تُغيِّرُ إجماليَّ المادةِ بثمنٍ قد لا " +
                    "يكونُ لهُ سوقٌ، ولا تُرحِّلُ قيداً — فلا تُقبَضُ ليرةٌ ولا تخرجُ، والدفترُ لا يسألُ عنها."),

                ["Adjust"] = new StockDoor("Adjust", "تسوية جرد", LedgerPolicy.CountDifference,
                    "شاشةُ المطابقةِ تكتُبُهُ وحدَها معَ قيدِ STOCK-ADJ (1501 مقابلَ 1201) بثمنِ لقطةِ الحركةِ، " +
                    "وتقديرُ الثمنِ يرفضُ القيدَ ويعلنُ نفسَهُ. من عدَّلَ البطاقةَ من شاشةِ الموادِ فلا يكتبُ هذا " +
                    "الاسمَ، بل «CardAdjust»: البابُ الواحدُ لا يُلزِمُ قيداً تارةً ولا يُلزِمُهُ تارةً."),

                ["CardAdjust"] = new StockDoor("CardAdjust", "تسوية من بطاقة المادة", LedgerPolicy.Unposted,
                    "شاشةُ المادةِ (Add/Subtract/Set) تُغيِّرُ إجماليَّ الرفِّ بثمنِ البطاقةِ ولا تُرحِّلُ قيداً: " +
                    "MaterialService لا يعرفُ الدفترَ، فمنحُهُ اسماً سياسةُهُ 1501 مقابلَ 1201 كانَ يجعلُ في " +
                    "السجلِّ بابانِ باسمٍ واحدٍ وسياستينِ. الفجوةُ هنا قرارُ صاحبِ العملِ لا قرارُ القلمِ: تُسَدُّ " +
                    "بترحيلٍ حقيقيٍّ من مسارِ البطاقةِ أو تبقَى معلنةً — ولا تُسَدُّ برقمٍ مختلَعٍ."),

                ["Purchase"] = new StockDoor("Purchase", "مشتريات", LedgerPolicy.Unposted,
                    "سجلُّ المشترياتِ القديمُ يُعلِي الرفَّ ويُدخِلُ الثمنَ في متوسطِ التكلفةِ، ولا AUTO-PUR ولا " +
                    "قيدَ صندوقٍ: مالٌ دخلَ المخزونَ بلا طرفٍ دائنٍ في الدفترِ."),

                ["PurchaseCancel"] = new StockDoor("PurchaseCancel", "إلغاء مشتريات", LedgerPolicy.Unposted,
                    "عكسُ البابِ السالفِ بحركةٍ معاكسةٍ وحذفِ السطرِ، ولا عكسَ لقيدٍ لأنَّ القيدَ لم يُرحَّلْ أصلاً."),

                ["PurchaseInvoice"] = new StockDoor("PurchaseInvoice", "فاتورة مشتريات", LedgerPolicy.Document,
                    "AUTO-PUR-{id}: 1201 مدينٌ و2101 دائنٌ بغيرِ المدفوعِ، والمقبوضُ سندٌ في الصندوقِ بقيدِهِ، " +
                    "وعملةُ القيدِ الليرةُ بسعرٍ موثَّقِ التاريخِ لا بسعرِ رأسِ المُدخِلِ."),

                ["PurchaseInvoiceCancel"] = new StockDoor("PurchaseInvoiceCancel", "إلغاء فاتورة مشتريات",
                    LedgerPolicy.Document,
                    "عكسُ AUTO-PUR بسطرٍ معكوسٍ لا بمحوِهِ، وحركةُ الرفِّ العائدةُ تحمِلُ شاهدَ الإلغاءِ واسمَهُ."),

                ["Sale"] = new StockDoor("Sale", "مبيعات", LedgerPolicy.Unposted,
                    "شاشةُ البيعِ المباشرِ تُخرِجُ الرفَّ وتُبقي ثمنَ الشراءِ على السطرِ (لا ثمنَ المبيعِ)، ولا 5101 " +
                    "ولا قيدَ مبيعاتِ: رفٌّ نقصَ وربحٌ لم يُشهَدْ لهُ، بخلافِ فاتورةِ المبيعاتِ."),

                ["SaleCancel"] = new StockDoor("SaleCancel", "إلغاء بيع", LedgerPolicy.Unposted,
                    "لا شيفرةَ تكتبُهُ اليومَ، والسجلُّ القديمُ قد يحملُهُ من النسخةِ السابقةِ: وسمُهُ باقٍ كي لا " +
                    "يُقرَأَ سطرُهُ باباً غامضاً، ومن فتحَهُ من جديدٍ فسياسَتُهُ سياسةُ «Sale»."),

                ["SalesInvoice"] = new StockDoor("SalesInvoice", "فاتورة مبيعات", LedgerPolicy.Document,
                    "AUTO-COGS-{id}: 5101 مدينٌ و1201 دائنٌ بلقطةِ سطرِ الفاتورةِ لا بسعرِ البطاقةِ يومَ القراءةِ، " +
                    "وقيدُ المبيعاتِ والصندوقُ أو المحفظةُ بقدرِ المقبوضِ."),

                ["SalesInvoiceCancel"] = new StockDoor("SalesInvoiceCancel", "إلغاء فاتورة مبيعات",
                    LedgerPolicy.Document,
                    "البضاعةُ تعودُ بثمنِ يومَ خرجَت لا بثمنِ بطاقةٍ أُعيدَ تسعيرُها، وAUTO-COGS يُنعَكسُ، " +
                    "والمقبوضُ يرجعُ بسندٍ معكوسٍ يبقى في الصندوقِ شاهداً."),

                ["Transfer"] = new StockDoor("Transfer", "تحويل بين المستودعات", LedgerPolicy.Redistribution,
                    "سطرانِ متقابلانِ لإجماليٍّ واحدٍ: لا قيدَ لأنَّ لا شيءَ دخلَ الشركةَ ولا خرجَ منها، وحارسُهُ " +
                    "توافُرُ الصادرِ في الرفِّ المُعرَضِ لا في أيِّ رفٍّ آخرَ."),

                ["TransferUndo"] = new StockDoor("TransferUndo", "تراجع عن تحويل", LedgerPolicy.Redistribution,
                    "سطورٌ معاكسةٌ بنفسِ المرجعِ لا محوٌ للأصلِ، وثمنُها لقطةُ الأصلِ لا بطاقةُ اليومِ: من رجعَ " +
                    "بتكلفةٍ أُعيدَ تسعيرُها بعدَ التحويلِ تركَ في وعاءِ المتوسطِ فارقاً لا يشرحُهُ مستندٌ."),

                ["Import"] = new StockDoor("Import", "استيراد ShamTechPOS", LedgerPolicy.Unposted,
                    "أرصدةٌ جاءَت من نسخةٍ قديمةٍ أو من ورقةِ جردٍ تاريخيةٍ (الاستيرادُ، وعدٌّ يقولُ " +
                    "صاحبُ العملِ إنَّهُ كانَ في 18/11 ولا ورقةَ لهُ بعدُ، تسويةُ الماضي): تُحرِّكُ الرفَّ " +
                    "وتوسمُ البطاقةَ بتقديرٍ أو جهلٍ، ولا قيدَ لها في ميزانِ هذا " +
                    "الدفترِ — وهيَ بعينِها ما منعَ اعتمادَ أرباحِ 2026 قبلَ إثباتِ مصدرِها."),

                ["Reconcile"] = new StockDoor("Reconcile", "ترميم انحراف", LedgerPolicy.Redistribution,
                    "سطرٌ يقولُ كم ينبغي أن يقرَأَ الرفُّ ولا يزيدُهِ ولا ينقصُهُ (فجوةُ السجلِ بينَ الرصيدِ " +
                    "وصافيِ الحركاتِ)، أو يُعيدُ توزيعَ البطاقةِ على الرفوفِ: لا قيدَ لأنَّ الإجماليَّ لم يتحرَّك، " +
                    "والثمنُ يُترَكُ مجهولاً لأنَّ لا أحدَ شهدَ رقمَهُ."),
            };

        /// <summary>كلُّ الأبوابِ المُسمّاةِ، بترتيبِ أسماءِها — هذه القائمةُ هي السياسةُ المحاسبيةُ.</summary>
        public static IReadOnlyList<StockDoor> All { get; } =
            Doors.Values.OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

        /// <summary>الأبوابُ التي تتحرَّكُ فيها القيمةُ ولا يقرَأُ الدفترُ لها شاهداً: الفجوةُ المعلنَة.</summary>
        public static IReadOnlyList<StockDoor> Unposted { get; } =
            All.Where(d => d.Policy == LedgerPolicy.Unposted).ToList();

        public static StockDoor Find(string name)
        {
            var raw = (name ?? "").Trim();
            return raw.Length == 0 ? null : Doors.TryGetValue(raw, out var door) ? door : null;
        }

        public static bool IsRegistered(string name) => Find(name) != null;

        /// <summary>وسمُ البابِ للقراءةِ: الفراغُ شرطةٌ، والمسجَّلُ اسمُهُ، وغيرُ المسجَّلِ
        /// يُعلَنُ غيرَ مُسجَّلٍ — الشاشةُ التي تُعيدُ الرمزَ التقنيَّ كما هو تُقنعُ القارئَ
        /// بأنَّ البابَ معروفٌ، وهوَ لم يُعرَفْ قطُّ.</summary>
        public static string Label(string name)
        {
            var raw = (name ?? "").Trim();
            if (raw.Length == 0) return "—";
            var door = Find(raw);
            return door == null ? $"بابٌ غيرُ مُسجَّلٍ: {raw}" : door.Label;
        }

        /// <summary>بابٌ مجهولٌ لا يُكتَبُ: الحركةُ تُرفَضُ برسالةٍ تسمّي البابَ وتدعو إلى
        /// تسجيلِ سياستِهِ، لأنَّ الرافضَ اليومَ يشرحُ الغدَ، والقبولُ الصامتُ يُخبّئُهُ فيهِ.</summary>
        public static StockDoor EnsureRegistered(string name)
        {
            var raw = (name ?? "").Trim();
            var door = Find(raw);
            if (door == null)
                throw new ArgumentException(
                    $"بابُ حركةِ مخزونٍ غيرُ مُسجَّلٍ: «{raw}». كلُّ بابٍ يتركُ أثراً في القيمةِ يحتاجُ سياسةً " +
                    "في StockDoors: مستندٌ يرحَّلُ بقيدِهِ، إعادةُ توزيعٍ لا يُلزِمُ قيداً، تسويةُ جردٍ تُلزِمُ " +
                    "1501 مقابلَ 1201، أو فجوةٌ معلنةٌ بلا قيدٍ تنتظرُ قرارَ صاحبِ العملِ.");
            return door;
        }

        /// <summary>كلمةُ السياسةِ كما تُقرَأُ على الشاشةِ: البابُ وحدَهُ لا يُخبِرُ القارئَ
        /// بماذا يُلزِمُ الدفترَ، والسياسةُ تسمّي ذلكَ بحرفٍ واحدٍ.</summary>
        public static string PolicyWord(LedgerPolicy policy) => policy switch
        {
            LedgerPolicy.Document => "مستندٌ يُرحَّلُ بقيدِهِ",
            LedgerPolicy.Redistribution => "إعادةُ توزيعٍ بلا قيدٍ",
            LedgerPolicy.CountDifference => "فروقاتُ جردٍ: 1501 مقابلَ 1201",
            _ => "فجوةٌ معلنةٌ: لا قيدَ لهُ",
        };
    }
}
