import { alpha } from '@mui/material/styles';

// الرسومُ تُقرأ على الشاشة وفي المطبوع وبوضعَي السمة، فلا تُترك لألوان recharts
// الافتراضية (أزرق 0088FE وأرجواني 8884D8) لأنها لا تنتمي إلى العلامة وتموت على الورق.

// سلسلةٌ مصنّفة: متباعدةٌ في الطيف، متقاربةٌ في الثقل البصري، وأولُها ذهبي العلامة.
export const CHART_SERIES = ['#ECB212', '#0F9D8F', '#5B6CFF', '#F97316', '#8B5CF6', '#E11D48', '#64748B', '#0EA5E9'];

// المالُ يُقرأ بلونِه لا بترتيبِه: واردٌ أخضر وصادرٌ أحمر والفائضُ النقديُّ بذهبي
// العلامةِ — لا «ربحاً»، فما في هذا العمودِ تحصيلٌ ناقصَ مصروفاتٍ ولا ثمنَ بضاعةٍ فيهِ.
export const MONEY_SERIES = {
  revenue: '#10b981',
  expenses: '#ef4444',
  surplus: '#ECB212',
  net: '#5B6CFF',
};

// ألوانُ الحالة ثابتةٌ عبر الشاشات: الأخضرُ عملٌ جارٍ، الأحمرُ عطب، الرماديُ جهلٌ لا حياد.
export const STATUS_COLORS = {
  online: '#16a34a',
  degraded: '#b28704',
  offline: '#dc2626',
  unknown: '#94a3b8',
  stale: '#6b7280',
};

// صحةُ الوصلة تُقرأ من لونٍ واحد في اللوحة والخريطة والطوبولوجيا: وقتَ العطل يسبق اللونُ الكلمة.
export const HEALTH_COLORS = {
  up: STATUS_COLORS.online,
  saturated: '#F97316',
  degraded: STATUS_COLORS.degraded,
  stale: STATUS_COLORS.stale,
  down: STATUS_COLORS.offline,
  unknown: STATUS_COLORS.unknown,
  empty: STATUS_COLORS.unknown,
};

// حركةُ الشبكة: ثلاثُ سلاسل لا ألوان recharts الافتراضية — واردٌ وصادرٌ وعددُ جلساتٍ فوقهما.
export const TRAFFIC_COLORS = {
  inbound: '#2563EB',
  outbound: '#0F9D8F',
  sessions: '#7C3AED',
};

// شريطُ العلامة أعلى بطاقة الدخول: فضّي secondary داكنٌ في الوضع الفاتح فلا يختفي فوق الأبيض.
export const brandRibbon = (theme: any) =>
  `linear-gradient(90deg, ${theme.palette.primary.main}, ${theme.palette.secondary.main})`;

export const gridStroke = (theme: any) => alpha(theme.palette.text.primary, theme.palette.mode === 'light' ? 0.12 : 0.18);
export const axisTick = (theme: any) => ({
  fontSize: 11.5,
  fill: theme.palette.text.secondary,
  fontFamily: theme.typography.fontFamily,
});
