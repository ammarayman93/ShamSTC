import { HEALTH_COLORS } from './charts';

// اللونُ يُقرأ أسرعَ من الكلمةِ وقتَ العطلِ: خريطةٌ وطوبولوجيا ولوحةُ مرورٍ تقرأُ جدولاً واحداً،
// فلا يتغيَّرُ أحمرُ الوصلةِ الساقطةِ من شاشةٍ إلى شاشةٍ لأنَّ أحداً نسخَ السمةَ مرتين.
export const HEALTH: Record<string, { color: string; label: string }> = {
    up: { color: HEALTH_COLORS.up, label: 'حية' },
    saturated: { color: HEALTH_COLORS.saturated, label: 'مُشبعة' },
    degraded: { color: HEALTH_COLORS.degraded, label: 'متدهورة' },
    stale: { color: HEALTH_COLORS.stale, label: 'بلا تلمترية' },
    down: { color: HEALTH_COLORS.down, label: 'ساقطة' },
    unknown: { color: HEALTH_COLORS.unknown, label: 'غير معروفة' },
    empty: { color: HEALTH_COLORS.empty, label: 'بلا راوترات' },
};

// الوسائطُ الستةُ التي تُرسمُ على الخريطةِ: «غيرُ معروفةٍ» حالةُfallbackَ لا تُعرَضُ مفتاحاً.
export const HEALTH_LEGEND = ['up', 'down', 'saturated', 'degraded', 'stale', 'empty'];

export const healthOf = (key?: string | null) => HEALTH[key ?? ''] ?? HEALTH.unknown;
