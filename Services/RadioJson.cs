#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace ISPSystem.Services
{
    /// <summary>
    /// قراءة متسامحة من جُسون الأجهزة. علب الراديو لا تلتزم مخططاً واحداً حتى عند
    /// المصنع نفسه: airOS يسمّيها channel وMimosa يسمّيها frequency داخل channel،
    /// والإصدار الأقدم يلفّ كل شيء في result. البحثُ بالاسم عبر الشجرة كلها يوفّر
    /// قائمة «خريطة حقول» لكل إصدار، ومشغّلٌ واحد لكل ماركة.
    ///
    /// لا يُرجع هذا الملف قيمةً لمفاتيح الأسرار أبداً — تُستبعد أسماءُها صراحةً،
    /// فالنسخةُ الخام من ردّ الجهاز تُخزَّن في Extra وتظهر في الشاشة.
    /// </summary>
    public static class RadioJson
    {
        private static readonly string[] SecretKeyParts =
        {
            "password", "passwd", "pass", "psk", "secret", "token", "key", "credential", "auth"
        };

        /// <summary>بحثٌ بالاسم (غير حسّاس لحالة الأحرف) أعمقُ أوّلٌ أوّل؛ يعيد أولّ مطابقة.</summary>
        public static JsonElement? Find(JsonElement root, params string[] names)
        {
            var wanted = new HashSet<string>(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return null;
            return Search(root, wanted, 0, false);
        }

        /// <summary>
        /// توكنُ جلسةٍ لا أكثر: أسماءُ المفاتيح هنا سرودٌ باسمها (token/secret) فتُستثنى
        /// من Find العادي وإلا ظننّاها تسريباً. تُقحم في ترويسة الطلب التالي مباشرةً
        /// ولا تُخزَّن في كيانٍ ولا تدخل ردّاً ولا سطراً تدقيق — من هنا تمرّ بنيةً لا نصّاً.
        /// </summary>
        public static JsonElement? FindSessionValue(JsonElement root, params string[] names)
        {
            var wanted = new HashSet<string>(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return null;
            return Search(root, wanted, 0, true);
        }

        private static JsonElement? Search(JsonElement el, HashSet<string> wanted, int depth, bool authValue)
        {
            if (depth > 8) return null;

            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in el.EnumerateObject())
                    {
                        if (wanted.Contains(p.Name) && (authValue || !IsSecretKey(p.Name)) && p.Value.ValueKind != JsonValueKind.Null)
                            return p.Value;
                    }
                    foreach (var p in el.EnumerateObject())
                    {
                        if (!authValue && IsSecretKey(p.Name)) continue;
                        var hit = Search(p.Value, wanted, depth + 1, authValue);
                        if (hit != null) return hit;
                    }
                    return null;

                case JsonValueKind.Array:
                    foreach (var item in el.EnumerateArray())
                    {
                        var hit = Search(item, wanted, depth + 1, authValue);
                        if (hit != null) return hit;
                    }
                    return null;

                default:
                    return null;
            }
        }

        public static bool IsSecretKey(string name)
            => name != null && SecretKeyParts.Any(p => name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);

        public static string Text(JsonElement? el)
        {
            if (el == null) return null;
            var e = el.Value;
            return e.ValueKind switch
            {
                JsonValueKind.String => TrimOrNull(e.GetString()),
                JsonValueKind.Number => e.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        public static int? Int(JsonElement? el)
        {
            var t = Text(el);
            if (t == null) return null;
            var digits = new string(t.Where(c => char.IsDigit(c) || c == '-').ToArray());
            return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        public static double? Double(JsonElement? el)
        {
            var t = Text(el);
            if (t == null) return null;
            var clean = new string(t.Where(c => char.IsDigit(c) || c == '-' || c == '.' || c == '+').ToArray());
            return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        }

        /// <summary>
        /// عدّادٌ يتجاوز مدى Int: بايتاتٌ تراكميةٌ وثوانٍ منذ الإقلاع. الرقمُ الكبير هنا
        /// هو الغاية لا حادثٌ، فلا يُقلَّم إلى Int فيصبح الطرحُ سالباً. والكسرُ يبقى
        /// كسراً: «1500000000.5» بايتٌ واحدٌ وخمسة أعشار لا أحد عشر بايت.
        /// </summary>
        public static long? Long(JsonElement? el)
        {
            if (el == null) return null;
            if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetInt64(out var whole)) return whole;

            var t = Text(el);
            if (t == null) return null;
            var clean = new string(t.Where(c => char.IsDigit(c) || c == '-' || c == '.').ToArray());
            return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? (long)Math.Round(v)
                : null;
        }

        public static bool? Flag(JsonElement? el)
        {
            if (el == null) return null;
            var e = el.Value;
            if (e.ValueKind == JsonValueKind.True) return true;
            if (e.ValueKind == JsonValueKind.False) return false;
            var t = (Text(el) ?? "").Trim().ToLowerInvariant();
            return t switch
            {
                "1" or "yes" or "true" or "on" or "enabled" or "up" => true,
                "0" or "no" or "false" or "off" or "disabled" or "down" => false,
                _ => null
            };
        }

        /// <summary>نسخةٌ مسطّحة آمنة للاستعراض: نقاط مفصولة بنقاط، وبلا مفاتيح أسرار.</summary>
        public static Dictionary<string, string> Flatten(JsonElement root, int maxEntries = 120)
        {
            var flat = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Walk(root, "", flat, 0, maxEntries);
            return flat;
        }

        private static void Walk(JsonElement el, string prefix, Dictionary<string, string> into, int depth, int max)
        {
            if (depth > 6 || into.Count >= max) return;

            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    if (IsSecretKey(p.Name)) continue;
                    var key = prefix.Length == 0 ? p.Name : prefix + "." + p.Name;
                    if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        Walk(p.Value, key, into, depth + 1, max);
                    else
                        into[key] = p.Value.ValueKind == JsonValueKind.Null ? "" : p.Value.GetRawText();
                    if (into.Count >= max) return;
                }
                return;
            }

            if (el.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        Walk(item, prefix + $"[{i}]", into, depth + 1, max);
                    else
                        into[prefix + $"[{i}]"] = item.GetRawText();
                    i++;
                    if (into.Count >= max) return;
                }
            }
        }

        public static JsonDocument Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonDocument.Parse(json); }
            catch (JsonException) { return null; }
        }

        private static string TrimOrNull(string v)
            => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }
}
