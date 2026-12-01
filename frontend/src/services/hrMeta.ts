// أدوات مشتركة لصفحات الموظفين: تسميات عربية وحسّابات لا تكرّر في كل صفحة.
import { currencySymbol } from './money';

export const DAY_LABELS = ['الأحد', 'الاثنين', 'الثلاثاء', 'الأربعاء', 'الخميس', 'الجمعة', 'السبت'];
export const DAY_SHORT = ['أحد', 'اثن', 'ثلا', 'أرب', 'خمي', 'جمع', 'سبت'];

export const MONTHS_AR = [
    'كانون الثاني', 'شباط', 'آذار', 'نيسان', 'أيار', 'حزيران',
    'تموز', 'آب', 'أيلول', 'تشرين الأول', 'تشرين الثاني', 'كانون الأول',
];

export type Tone = 'success' | 'warning' | 'error' | 'info' | 'default' | 'primary';

export const ATTENDANCE_STATUS: Record<string, { label: string; short: string; tone: Tone }> = {
    Present: { label: 'حضور', short: 'ح', tone: 'success' },
    Late: { label: 'متأخر', short: 'م', tone: 'warning' },
    Absent: { label: 'غياب', short: 'غ', tone: 'error' },
    Leave: { label: 'إجازة', short: 'إ', tone: 'info' },
    Holiday: { label: 'عطلة', short: 'ع', tone: 'default' },
    Off: { label: 'راحة', short: 'ر', tone: 'default' },
};

export const ATTENDANCE_STATUS_ORDER = ['Present', 'Late', 'Absent', 'Leave', 'Holiday', 'Off'];

/** أنواع الإجازة كما يحفظها السيرفر. «بدون أجر» وحدها ما يلمس الراتب. */
export const LEAVE_TYPE: Record<string, string> = {
    Annual: 'سنوية',
    Sick: 'مرضية',
    Emergency: 'طارئة',
    Unpaid: 'بدون أجر',
    Official: 'رسمية',
};

export const LEAVE_TYPES = Object.entries(LEAVE_TYPE).map(([value, label]) => ({ value, label }));

export const LEAVE_STATUS: Record<string, string> = {
    Pending: 'قيد المراجعة',
    Approved: 'معتمدة',
    Rejected: 'مرفوضة',
    Cancelled: 'ملغاة',
};

export const LEAVE_STATUS_TONE: Record<string, Tone> = {
    Pending: 'warning',
    Approved: 'success',
    Rejected: 'error',
    Cancelled: 'default',
};

export const RUN_STATUS: Record<string, { label: string; tone: Tone }> = {
    Draft: { label: 'مسودة', tone: 'warning' },
    Approved: { label: 'معتمد', tone: 'info' },
    Paid: { label: 'مدفوع', tone: 'success' },
    Cancelled: { label: 'ملغى', tone: 'error' },
};

export const ADJUSTMENT_CATEGORIES = [
    { value: 'Bonus', label: 'مكافأة' },
    { value: 'Overtime', label: 'ساعات إضافية' },
    { value: 'Incentive', label: 'حافز' },
    { value: 'Absence', label: 'خصم غياب' },
    { value: 'Late', label: 'خصم تأخير' },
    { value: 'Penalty', label: 'عقوبة' },
    { value: 'Loan', label: 'قرض' },
    { value: 'Advance', label: 'سلفة' },
    { value: 'Other', label: 'أخرى' },
];

export const punchTypeLabel = (t?: string | null) =>
    t === 'In' ? 'دخول' : t === 'Out' ? 'خروج' : 'غير محدد';

export const adjustmentLabel = (category?: string | null) =>
    ADJUSTMENT_CATEGORIES.find((c) => c.value === category)?.label || category || 'أخرى';

export const attendanceLabel = (status?: string | null) =>
    (status && ATTENDANCE_STATUS[status]?.label) || status || '—';

export const runStatusLabel = (status?: string | null) =>
    (status && RUN_STATUS[status]?.label) || status || '—';

const pad = (n: number) => String(n).padStart(2, '0');

/** yyyy-MM-dd صالح لمقارنة مفاتيح الأيام ولمدخل type="date". */
export const isoDate = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;

export const todayIso = () => isoDate(new Date());

export const monthStartIso = (year: number, month: number) => `${year}-${pad(month)}-01`;

export const lastMonthBounds = () => {
    const now = new Date();
    const prev = new Date(now.getFullYear(), now.getMonth() - 1, 1);
    const end = new Date(now.getFullYear(), now.getMonth(), 0);
    return { from: isoDate(prev), to: isoDate(end) };
};

/**
 * yyyy-MM-dd من أي صيغة يرجعها السيرفر. نقرأ الجزء النصي بدل التاريخ المحلي،
 * لأن "2026-12-01" تُفسَّر UTC وتصبح 30 تشرين الثاني عند تحويلها عبر Date.
 */
export const dayKey = (v?: string | null): string => {
    if (!v) return '';
    const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(v);
    if (m) return `${m[1]}-${m[2]}-${m[3]}`;
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : isoDate(d);
};

export const fmtDay = (v?: string | null) => dayKey(v) || '—';

export const fmtDateTime = (v?: string | null) => {
    if (!v) return '—';
    const d = new Date(v);
    if (Number.isNaN(d.getTime())) return v;
    return `${isoDate(d)} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
};

// الرواتبُ الآن بالدولار: رقمٌ بلا عملتِه يقرؤه المحاسبُ ليرةً فيضاعف تكلفةَ العمل
// ثلاثينَ ألفَ مرّةٍ بصمت. الفراغُ ليرةٌ لأن الدفاترَ ليرِيّة.
export const fmtMoney = (v?: number | null, currency?: string | null) =>
    `${Number(v ?? 0).toLocaleString('en-US', { maximumFractionDigits: 2 })} ${currencySymbol(currency)}`;

export const fmtNum = (v?: number | null) =>
    Number(v ?? 0).toLocaleString('en-US', { maximumFractionDigits: 2 });

/** "08:05" من وقت كامل أو من TimeSpan بصيغة السيرفر. */
export const fmtTime = (v?: string | null) => {
    if (!v) return '—';
    const m = /T?(\d{2}):(\d{2})/.exec(v);
    return m ? `${m[1]}:${m[2]}` : v;
};

export const fmtMinutes = (m?: number | null) => {
    const v = Number(m ?? 0);
    if (!v) return '0 د';
    const h = Math.floor(v / 60);
    const rest = v % 60;
    return h ? (rest ? `${h} س ${rest} د` : `${h} س`) : `${rest} د`;
};

/** "1111100" (الأحد→السبت) → "الأحد–الخميس" أو قائمة مفصولة بفواصل. */
export const workDaysLabel = (workDays?: string | null) => {
    if (!workDays || workDays.length !== 7) return '—';
    const on = DAY_LABELS.filter((_, i) => workDays[i] === '1');
    return on.length ? on.join('، ') : 'بلا أيام عمل';
};

export const shiftLabel = (s: { startTime?: string; endTime?: string; name?: string } | null) =>
    s ? `${s.name} (${fmtTime(s.startTime)}–${fmtTime(s.endTime)})` : '—';

export const apiError = (e: any, fallback: string) => {
    if (e?.response?.status === 403) return 'لا تملك صلاحية لهذه العملية';
    return e?.response?.data?.message || fallback;
};

/** يفصل البصمات من نص يلصقه المستخدم من برنامج الجهاز: PIN, وقت, نوع, معرّف اختياري */
export const parsePunchText = (
    text: string
): { pin: string; time: string; type: string; externalId: string }[] => {
    const rows: { pin: string; time: string; type: string; externalId: string }[] = [];
    for (const rawLine of text.split(/\r?\n/)) {
        const line = rawLine.trim();
        if (!line) continue;
        const parts = line.split(/[,;\t]+/).map((p) => p.trim()).filter((p) => p !== '');
        if (parts.length < 2) continue;
        const time = parts.slice(1).find((p) => /\d{4}[-/]\d{1,2}[-/]\d{1,2}/.test(p)) || parts[1];
        rows.push({
            pin: parts[0],
            time,
            type: parts[2] || '',
            externalId: parts[3] || '',
        });
    }
    return rows;
};

/** يحوّل "2026-11-20 08:05" أو "2026/11/20 8:05" إلى صيغة يفهمها السيرفر بلا غموض. */
export const toServerMoment = (raw: string): string | null => {
    const m = /^(\d{4})[-/](\d{1,2})[-/](\d{1,2})[T ](\d{1,2}):(\d{2})/.exec(raw.trim());
    if (!m) return null;
    return `${m[1]}-${pad(Number(m[2]))}-${pad(Number(m[3]))}T${pad(Number(m[4]))}:${m[5]}:00`;
};
