import { CHART_SERIES, STATUS_COLORS } from '../theme/charts';

export const SERIES_WINDOWS = [
  { value: '1h', label: 'ساعة' }, { value: '24h', label: 'يوم' },
  { value: '7d', label: 'أسبوع' }, { value: '30d', label: 'شهر' },
] as const;

export const METRIC_LABEL: Record<string, string> = {
  signal: 'الإشارة', noise: 'الضوضاء', snr: 'نسبة الإشارة إلى الضوضاء',
  cpu: 'حمل المعالج', memory: 'الذاكرة المستعملة', unreachable: 'بلا وصول',
  availability: 'الجاهزية', clients: 'الأجهزة المتصلة', tx: 'سرعة الإرسال',
  rx: 'سرعة الاستقبال', latency: 'زمن الاستجابة', uptime: 'مدة التشغيل',
  traffic: 'حجم المرور', trafficIn: 'المرور الداخل', trafficOut: 'المرور الخارج',
  txpower: 'قدرة الإرسال', frequency: 'التردد', bandwidth: 'عرض القناة', read: 'قراءة الحالة',
};
export const METRIC_UNIT: Record<string, string> = {
  signal: 'dBm', noise: 'dBm', snr: 'dB', cpu: '%', memory: '%',
  availability: '%', latency: 'ms', tx: 'Mbps', rx: 'Mbps', txpower: 'dBm', frequency: 'MHz',
  bandwidth: 'MHz', uptime: 'ثانية', trafficIn: 'بايت', trafficOut: 'بايت',
};
export const metricLabel = (key?: string | null): string =>
  METRIC_LABEL[(key ?? '').toLowerCase()] || 'مقياس غير معروف';
export const featureLabel = (key?: string | null): string =>
  METRIC_LABEL[(key ?? '').toLowerCase()] || 'قدرة غير معروفة';

export const SERIES_GROUPS: { value: string; label: string; unit: string; series: { key: string; axis: 'left' | 'right' }[] }[] = [
  { value: 'radio', label: 'الإشارة', unit: 'dBm', series: [
    { key: 'signal', axis: 'left' }, { key: 'noise', axis: 'left' }, { key: 'snr', axis: 'right' },
  ] },
  { value: 'load', label: 'الحمل', unit: '%', series: [
    { key: 'cpu', axis: 'left' }, { key: 'memory', axis: 'left' }, { key: 'latency', axis: 'right' },
  ] },
  { value: 'traffic', label: 'المرور', unit: 'Mbps', series: [
    { key: 'tx', axis: 'left' }, { key: 'rx', axis: 'left' },
  ] },
  { value: 'clients', label: 'الأجهزة المتصلة', unit: 'جهاز', series: [{ key: 'clients', axis: 'left' }] },
  { value: 'availability', label: 'الوصول', unit: '١ متاح · ٠ منقطع', series: [{ key: 'availability', axis: 'left' }] },
  { value: 'volume', label: 'المرور المجموع', unit: 'ميغابايت', series: [
    { key: 'trafficIn', axis: 'left' }, { key: 'trafficOut', axis: 'left' },
  ] },
  { value: 'uptime', label: 'مدة التشغيل', unit: 'ساعة', series: [{ key: 'uptime', axis: 'left' }] },
  { value: 'power', label: 'التردد والقدرة', unit: 'MHz', series: [
    { key: 'frequency', axis: 'left' }, { key: 'txpower', axis: 'right' },
  ] },
  { value: 'width', label: 'عرض القناة', unit: 'MHz', series: [{ key: 'bandwidth', axis: 'left' }] },
];
export const SERIES_FIELD: Record<string, string> = {
  signal: 'signalDbm', noise: 'noiseDbm', snr: 'snrDb', cpu: 'cpuLoadPercent',
  memory: 'memoryUsedPercent', latency: 'latencyMs', clients: 'connectedClients',
  tx: 'txMbps', rx: 'rxMbps', availability: 'isUp',
  uptime: 'uptimeSeconds', txpower: 'txPowerDbm', frequency: 'frequencyMHz',
  bandwidth: 'channelWidthMHz', trafficIn: 'trafficInBytes', trafficOut: 'trafficOutBytes',
};

/** ما يُقسَمُ عليه الرقْمُ قبل الرسم: السلسلةُ تُرسمُ بوحدةٍ تُقْرَأ، لا بأرقامٍ بستّةِ خانات. */
export const SERIES_SCALE: Record<string, number> = {
  uptime: 3600, trafficIn: 1048576, trafficOut: 1048576,
};
/** رقمٌ بخانةٍ عشريةٍ واحدةٍ تحتَ المئة: الرسمُ لا يحتاجُ ستَّ خاناتٍ لكسرٍ بسيط. */
export const formatMetric = (value: number): string => {
  const rounded = Math.abs(value) >= 100 ? Math.round(value) : Math.round(value * 10) / 10;
  return rounded.toLocaleString('ar-SY');
};
export const humanBytes = (v?: number | null): string => {
  if (v == null || Number.isNaN(v)) return '—';
  const units = ['بايت', 'ك.ب', 'ميغابايت', 'غيغابايت', 'تيرابايت'];
  let n = Math.abs(v); let i = 0;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  const sign = v < 0 ? '-' : '';
  return `${sign}${(i === 0 ? Math.round(n) : Math.round(n * 10) / 10).toLocaleString('ar-SY')} ${units[i]}`;
};
export const humanDuration = (seconds?: number | null): string => {
  if (seconds == null || Number.isNaN(seconds)) return '—';
  const s = Math.max(0, Math.round(seconds));
  const d = Math.floor(s / 86400); const h = Math.floor((s % 86400) / 3600); const m = Math.floor((s % 3600) / 60);
  if (d > 0) return `${d.toLocaleString('ar-SY')} ي ${h.toLocaleString('ar-SY')} س`;
  if (h > 0) return `${h.toLocaleString('ar-SY')} س ${m.toLocaleString('ar-SY')} د`;
  if (m > 0) return `${m.toLocaleString('ar-SY')} د`;
  return `${(s % 60).toLocaleString('ar-SY')} ث`;
};
/**
 * ما تجيبُ به العلبةُ ولا عمودَ لهُ في الجردِ يُعرَضُ منسوباً لا خاماً: «running=true»
 * حرفٌ أصليٌّ من العلبةِ لا يقرأُهُ الميدانُ كذلك، والمقصودُ «واجهةُ الراديو عاملة».
 * المفاتيحُ هنا هي ما يمرّهُ العقدُ وحدَهُ (rawExtras): ما لهُ عمودٌ يُعرَضُ في خانَتِهِ.
 */
export const EXTRA_LABEL: Record<string, string> = {
  routeros: 'إصدارُ النظام', running: 'واجهةُ الراديو',
};
export const EXTRA_VALUE: Record<string, string> = { true: 'عاملة', false: 'راقدة' };
export const SEVERITY: Record<string, { label: string; color: string }> = {
  info: { label: 'معلومة', color: STATUS_COLORS.unknown },
  warning: { label: 'تحذير', color: STATUS_COLORS.degraded },
  critical: { label: 'حرج', color: STATUS_COLORS.offline },
};
export const severityLabel = (s?: string | null) => SEVERITY[(s ?? '').toLowerCase()]?.label || 'غير محددة';
export const ALERT_STATUS: Record<string, string> = { Open: 'مفتوح', Acknowledged: 'تم الإقرار', Closed: 'مغلق' };
export const CLOSE_REASON: Record<string, string> = {
  Recovered: 'تعافى الجهاز', Manual: 'أُغلق يدوياً', RuleRemoved: 'حُذفت القاعدة', DeviceRemoved: 'حُذف الجهاز',
};
export const FLEET_STATE: Record<string, { label: string; color: string }> = {
  Current: { label: 'على المرجع', color: STATUS_COLORS.online },
  Behind: { label: 'خلف المرجع', color: STATUS_COLORS.degraded },
  Ahead: { label: 'أحدث من المرجع', color: CHART_SERIES[2] },
  Unknown: { label: 'لا مرجع للمقارنة', color: STATUS_COLORS.unknown },
  Unreported: { label: 'لم يُبلغ عن نسخة', color: STATUS_COLORS.stale },
};
export const MATCH_LEVEL: Record<string, string> = {
  firmware: 'نسخة محددة', model: 'جميع نسخ الطراز', vendor: 'الشركة عامة', none: 'لا تطابق',
};
export const CAPABILITY_SOURCE: Record<string, string> = { observed: 'رصد فعلي', manual: 'توثيق يدوي' };
export const clock = (v?: string | null) => {
  if (!v) return '—';
  const d = new Date(v);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};
export const dayClock = (v?: string | null) => {
  if (!v) return '—';
  const d = new Date(v);
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleDateString('ar-SY', { dateStyle: 'short' });
};
export const isStaleRead = (at?: string | null, hours = 24): boolean => {
  if (!at) return false;
  const d = new Date(at);
  return !Number.isNaN(d.getTime()) && Date.now() - d.getTime() > hours * 3600_000;
};
