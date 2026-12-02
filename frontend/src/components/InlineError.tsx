import { Alert } from '@mui/material';

/**
 * خطأٌ واحدٌ في حالةٍ واحدةٍ: تنبيهاتُ أعلى الصفحةِ تسقطُ خلفَ `portal` الـ Dialog
 * (Modal فوقَ الصفحةٍ بـ z-index)، فالحفظُ الفاشلُ من داخلِ الحوارِ يحتاجُ مكاناً هنا.
 */
export default function InlineError({ message, onClear }: { message?: string; onClear?: () => void }) {
    if (!message) return null;
    return (
        <Alert severity="error" sx={{ mb: 2 }} onClose={onClear}>
            {message}
        </Alert>
    );
}
