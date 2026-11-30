#nullable enable
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ISPSystem.Helpers
{
    public static class NetworkInputValidation
    {
        public static string? DeviceId(int? deviceId)
            => deviceId is null || deviceId > 0
                ? null
                : "معرّف جهاز MikroTik يجب أن يكون رقماً موجباً";

        public static string? IpAddress(string? value, string label, bool required = false)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0)
                return required ? $"{label} مطلوب" : null;
            return IPAddress.TryParse(text, out _) ? null : $"قيمة {label} غير صالحة";
        }

        public static string? AddressListAddress(string? value)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0) return "عنوان الحظر مطلوب";

            var parts = text.Split('/');
            if (parts.Length > 2 ||
                !IPAddress.TryParse(parts[0], out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork)
                return "عنوان الحظر يجب أن يكون IPv4 بصيغة عنوان أو شبكة، مثل 192.168.1.20 أو 192.168.1.0/24";

            if (parts.Length == 2 &&
                (!int.TryParse(parts[1], out var prefix) || prefix < 0 || prefix > 32))
                return "بادئة شبكة الحظر يجب أن تكون بين 0 و32";

            return null;
        }

        public static string? Identifier(string? value, string label, int maxLength = 128,
            bool required = true, bool allowSpaces = false)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0) return required ? $"{label} مطلوب" : null;
            if (text.Length > maxLength) return $"{label} يتجاوز {maxLength} محرفاً";
            if (text.Any(char.IsControl) || (!allowSpaces && text.Any(char.IsWhiteSpace)))
                return $"قيمة {label} تحتوي محارف غير صالحة";
            return null;
        }

        public static string? Utf8ByteLength(string? value, string label, int maxBytes)
        {
            var bytes = Encoding.UTF8.GetByteCount(value ?? string.Empty);
            return bytes > maxBytes ? $"{label} يتجاوز {maxBytes} بايت UTF-8" : null;
        }

        public static string? Secret(string? value, string label, int maxLength = 255,
            bool required = true)
        {
            var text = value ?? string.Empty;
            if (text.Length == 0) return required ? $"{label} مطلوب" : null;
            if (text.Length > maxLength) return $"{label} يتجاوز {maxLength} محرفاً";
            return text.Any(char.IsControl) ? $"قيمة {label} تحتوي محارف غير صالحة" : null;
        }

        public static string? PapPassword(string? value)
        {
            var text = value ?? string.Empty;
            if (text.Length == 0) return "كلمة المرور مطلوبة";
            if (Encoding.UTF8.GetByteCount(text) > 128)
                return "كلمة المرور تتجاوز 128 بايت UTF-8";
            return Secret(text, "كلمة المرور", 253);
        }

        public static string? Text(string? value, string label, int maxLength = 500,
            bool required = false)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0) return required ? $"{label} مطلوب" : null;
            if (text.Length > maxLength) return $"{label} يتجاوز {maxLength} محرفاً";
            return text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
                ? $"قيمة {label} تحتوي محارف غير صالحة"
                : null;
        }
    }
}
