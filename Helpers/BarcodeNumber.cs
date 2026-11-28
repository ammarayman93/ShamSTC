using System;

namespace ISPSystem.Helpers
{
    /// <summary>
    /// أرقام الباركود (EAN-13). تُبنى من معرّف المادة لا من عشوائية: رقمٌ ضاع يُعاد
    /// توليده بنفس النتيجة، بينما رقمٌ عشوائيٌّ يُولَّد مرّتين فيطبع ملصقين لمادةٍ
    /// واحدة ويقرأ الجردُ سطراً لا يعرف صاحبه.
    /// البادئة 200–299 محتجزة دولياً للأرقام الداخلية (in-store numbers)، فلا تتصادم
    /// مع باركود المصنّع الحقيقي الوارد من ShamTechPOS أو من العلب نفسها.
    /// </summary>
    public static class BarcodeNumber
    {
        public const string InternalPrefix = "200";

        /// <summary>«200» + معرّف المادة بتسعة أرقام + خانة التحقق = 13 رقماً.</summary>
        public static string ForProductId(int productId)
        {
            if (productId <= 0)
                throw new ArgumentOutOfRangeException(nameof(productId), "معرّف المادة يجب أن يكون أكبر من صفر");
            var body = InternalPrefix + productId.ToString("D9");
            if (body.Length != 12)
                throw new ArgumentOutOfRangeException(nameof(productId),
                    "المعرّف أكبر من أن يسعَه باركود داخلي (حتى 999,999,999 مادة)");
            return body + CheckDigit(body);
        }

        /// <summary>
        /// خانة التحقق: الفردية×1 والموجبة×3 من اليسار للأرقام الاثني عشر، فالأصغر
        /// من عشرة مطروحة من مجموعها. الخوارزمية GS1 نفسها — ملصقٌ بحسابٍ خاطئ
        /// يمسحه القارئ صامتاً ولا يقول لماذا.
        /// </summary>
        public static int CheckDigit(string firstTwelve)
        {
            if (firstTwelve == null || firstTwelve.Length != 12)
                throw new ArgumentException("يجب أن تكون اثني عشر رقماً", nameof(firstTwelve));
            return CheckDigitOf(firstTwelve);
        }

        private static int CheckDigitOf(string body)
        {
            var sum = 0;
            for (var i = 0; i < 12; i++)
            {
                var digit = body[i] - '0';
                if (digit < 0 || digit > 9)
                    throw new ArgumentException("الأرقام الاثنا عشر يجب أن تكون أرقاماً فقط", nameof(body));
                // الوزن من اليسار: الفردية 1 والموجبة 3 (الموضع صفر = الوزن 1).
                sum += digit * (i % 2 == 0 ? 1 : 3);
            }
            var remainder = sum % 10;
            return remainder == 0 ? 0 : 10 - remainder;
        }

        /// <summary>هل هذا رقم EAN-13 صالح بذاته (طولٌ وأرقامٌ وخانة تحقق مطابقة)؟</summary>
        public static bool IsValid(string code)
        {
            if (code == null) return false;
            var trimmed = code.Trim();
            if (trimmed.Length != 13) return false;
            foreach (var c in trimmed)
                if (c < '0' || c > '9') return false;
            return CheckDigitOf(trimmed.Substring(0, 12)) == trimmed[12] - '0';
        }

        /// <summary>
        /// هل الرقم داخلي التوليد؟ تُعلم الشاشة الموظّفَ أن بإمكانها إعادة توليده،
        /// وأن على الملصق الخارجي ألا يُستبدل برقمٍ جديد.
        /// </summary>
        public static bool IsInternal(string code) =>
            code != null && code.Trim().StartsWith(InternalPrefix, StringComparison.Ordinal)
            && IsValid(code);
    }
}
