import { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Box, Button, Card, CardContent, Chip, CircularProgress, Divider, FormControl,
    IconButton, LinearProgress, MenuItem, Paper, Select, Table, TableBody, TableCell,
    TableHead, TableRow, Tabs, Tab, TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Download as ExportIcon, Refresh as RefreshIcon,
    Person as PersonIcon, Warning as WarnIcon,
} from '@mui/icons-material';
import {
    Area, Bar, CartesianGrid, Cell, ComposedChart, Legend, Line, Pie, PieChart,
    ResponsiveContainer, Tooltip as ChartTip, XAxis, YAxis,
} from 'recharts';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useDebouncedValue } from '../services/debounce';
import { useAuth } from '../context/AuthContext';
import { TRAFFIC_COLORS } from '../theme/charts';

// الأرقامُ هنا ليست من حسابِ المتصفّح: كلُّ رقمٍ في هذه اللوحةِ يصلُ كما حسبتَهُ pandas،
// والصفحةُ تُسمّيهِ وتُظهرُهُ فقط. لو أعادتِ الواجهةُ جمعَ يومٍ أو متوسّطَ ساعةٍ لكانَ
// في اللوحةِ مسارٌ ثانٍ قد يختلفُ عن الملفِ الذي يُصدَّرُ من نفسِ الردّ.

const TABS = ['الاستهلاك', 'شذوذُ الاستهلاك', 'أنماطُ الجلسات', 'انقطاعُ الاشتراك', 'الخدمة'];

const USAGE_DAYS = [7, 30, 90, 180, 365];
const SESSION_HOURS = [24, 72, 168, 336, 720];
const CHURN_DAYS = [90, 150, 365, 730];
const HOURLY_HOURS = [6, 24, 48, 168];

const SEVERITY: Record<string, { color: 'error' | 'warning' | 'info'; label: string }> = {
    critical: { color: 'error', label: 'حرجة' },
    warn: { color: 'warning', label: 'تحذير' },
    info: { color: 'info', label: 'معلومة' },
};

const RISK: Record<string, { color: string; label: string }> = {
    high: { color: '#dc2626', label: 'مرتفعٌ' },
    watch: { color: '#b28704', label: 'تحتَ المراقبةِ' },
    ok: { color: '#16a34a', label: 'مقبولٌ' },
};

const PATTERN_LABEL: Record<string, string> = {
    flap: 'فصلٌ متكرّر', stale: 'جلسةٌ منسيّةٌ مفتوحة', spike: 'قفزةُ استهلاكٍ', ghost: 'اسمٌ بلا بطاقة',
};

// سمةٌ بلا اسمٍ عربيٍّ في ملفٍ للّوحةِ تُقرأُ «activityTrend» على شاشةٍ عربيةٍ وتُترَكُ
// بلا سؤالٍ. الأسماءُ من analytics-service/app/churn.py، والمجهولُ يمرُّ باسمِهِ لا يختفي.
const FEATURE_LABEL: Record<string, string> = {
    activeDays: 'أيامٌ نشطةٌ',
    coverage: 'نسبةُ التغطيةِ',
    daysSinceLast: 'أيامٌ منذُ آخرِ نشاطٍ',
    tenureDays: 'عمرُ البطاقةِ بالأيامِ',
    bytesPerActiveDay: 'بايتٌ لكلِ يومٍ نشط',
    sessionsPerActiveDay: 'جلساتٌ لكلِ يومٍ نشط',
    activityTrend: 'اتّجاهُ النشاطِ',
    longestGap: 'أطولُ صمتٍ داخلَ النافذةِ',
};

const feature = (k?: string) => (k ? FEATURE_LABEL[k] ?? k : '—');

const clock = (v?: string | null) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};

const day = (v?: string | null) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleDateString('ar-SY', { month: 'numeric', day: 'numeric' });
};

/** البايتاتُ تُقرأُ وحدها: 1073741824 في عمودٍ لا يقولُ لأحدٍ شيئاً عندَ الثانيةِ صباحاً. */
const human = (v?: number | null) => {
    if (v == null || !Number.isFinite(v)) return '—';
    const units = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
    let n = Math.abs(v) < 1 ? 0 : Math.floor(Math.log(Math.abs(v)) / Math.log(1024));
    n = Math.min(n, units.length - 1);
    return `${(v / 1024 ** n).toLocaleString('ar-SY', { maximumFractionDigits: n === 0 ? 0 : 2 })} ${units[n]}`;
};

const num = (v?: number | null, digits = 2) =>
    (v == null || !Number.isFinite(v) ? '—' : v.toLocaleString('ar-SY', { maximumFractionDigits: digits }));

const seconds = (v?: number | null) => (v == null ? '—' : `${(v / 3600).toLocaleString('ar-SY', { maximumFractionDigits: 1 })} س`);

/**
 * الجسرُ يغلّفُ أرقامَ الخدمةِ داخل غلافٍ لهُ شكلٌ واحدٌ: «available» ثمّ «data» ثمّ
 * «meta». اللوحةُ تقرأُ ما داخلَ الغلافِ، أمَّا الغلافُ نفسُهُ فليسَ أرقاماً: من
 * عدَّهُ صفحةً رأى صفرَ مقاطعَ وقالَ «لا استهلاكَ» وهوَ يقرأُ اسمَ الصندوقِ لا جوفَهُ.
 */
function payload(res: any) {
    const envelope = res?.data?.data;
    return envelope && envelope.data != null ? envelope.data : null;
}

export default function Analytics() {
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();
    const canView = isAdmin || hasPermission('analytics.view');
    const canExport = isAdmin || hasPermission('analytics.export');

    const [tab, setTab] = useState(0);
    const [branches, setBranches] = useState<any[]>([]);
    const [branchId, setBranchId] = useState<number | ''>('');
    const [clientId, setClientId] = useState<string>('');
    const [usageDays, setUsageDays] = useState(30);
    const [sessionHours, setSessionHours] = useState(336);
    const [churnDays, setChurnDays] = useState(150);
    const [hourlyHours, setHourlyHours] = useState(48);
    const [grain, setGrain] = useState<'daily' | 'hourly'>('daily');

    const [usage, setUsage] = useState<any>(null);
    const [anomalies, setAnomalies] = useState<any>(null);
    const [sessions, setSessions] = useState<any>(null);
    const [churn, setChurn] = useState<any>(null);
    const [churnModel, setChurnModel] = useState<any>(null);
    const [health, setHealth] = useState<any>(null);

    const [loading, setLoading] = useState(false);
    const [exporting, setExporting] = useState(false);
    const [error, setError] = useState('');

    useEffect(() => {
        if (!canView) return;
        api.get('/branches/options')
            .then((res) => { setBranches(res?.data?.data ?? []); noteRead('الفروع'); })
            // فرعٌ لم يصلْ في القائمةِ لا يعني أنَّ لا فروعَ: التحليلُ بلا فلترٍ يبدو
            // كأنَّه للشبكةِ كلِّها، فيُقرأُ رقمُ فرعٍ غائبٍ على أنَّه صفرٌ حقيقيٌّ.
            .catch((err) => { noteUnread('الفروع', err); setBranches([]); });
    }, [canView]);

    // «بطاقةٌ رقمُها» يُكتَبُ رقماً: بلا سكونٍ كلُّ حرفٍ رحلةٌ إلى طبقةِ الإحصاء،
    // وخمسةُ أرقامٍ تعني خمسَ رحلاتٍ لا يبقى من أثرِها إلا آخرُها على الشاشة.
    // والرحلةُ تُبنى على النسخةِ الساكنةِ، فملفُّ Excel يخرجُ من نفسِ ما تراهُ.
    const settledClient = useDebouncedValue(clientId, 400);
    const client = settledClient && Number(settledClient) > 0 ? Number(settledClient) : undefined;
    const branch = branchId === '' ? undefined : branchId;

    /** رسالةُ الجسرِ العربيةُ تصلُ كما هي: «الخدمةُ معطّلة» غيرُ «لا بيانات في النطاقِ». */
    const fail = useCallback((e: any, fallback: string) => {
        const status = e?.response?.status;
        const message = e?.response?.data?.message;
        if (status === 503 || status === 504) setError(message || 'خدمةُ التحليلات المصاحبة لا تجيب');
        else setError(message || fallback);
    }, []);

    const load = useCallback(async () => {
        if (!canView) return;
        setLoading(true);
        setError('');
        try {
            if (tab === 0) {
                const res = grain === 'daily'
                    ? await api.get('/analytics/service/daily', { params: { days: usageDays, branchId: branch, clientId: client } })
                    : await api.get('/analytics/service/hourly', {
                        params: {
                            from: new Date(Date.now() - hourlyHours * 3600_000).toISOString(),
                            branchId: branch, clientId: client,
                        },
                    });
                setUsage(payload(res));
            } else if (tab === 1) {
                const res = await api.get('/analytics/service/anomalies/usage',
                    { params: { days: usageDays, branchId: branch, clientId: client } });
                setAnomalies(payload(res));
            } else if (tab === 2) {
                const res = await api.get('/analytics/service/anomalies/sessions',
                    { params: { hours: sessionHours, branchId: branch, clientId: client } });
                setSessions(payload(res));
            } else if (tab === 3) {
                const [s, m] = await Promise.all([
                    api.get('/analytics/service/churn/scores', { params: { days: churnDays, branchId: branch, clientId: client } }),
                    api.get('/analytics/service/churn/model', { params: { days: churnDays, branchId: branch } }),
                ]);
                setChurn(payload(s));
                setChurnModel(payload(m));
            } else {
                const res = await api.get('/analytics/service');
                setHealth(payload(res));
            }
        } catch (e: any) {
            fail(e, 'تعذّرتِ القراءةُ من طبقةِ التحليل');
        } finally {
            setLoading(false);
        }
    }, [branch, canView, client, churnDays, fail, grain, hourlyHours, sessionHours, tab, usageDays]);

    useEffect(() => { load(); }, [load]);

    const exportKind = useMemo(() => (
        tab === 0 ? grain : tab === 1 ? 'usage' : tab === 2 ? 'sessions' : tab === 3 ? 'churn' : null
    ), [grain, tab]);

    const exportExcel = useCallback(async () => {
        if (!exportKind) return;
        setExporting(true);
        setError('');
        try {
            const params: any = { kind: exportKind, branchId: branch, clientId: client };
            if (exportKind === 'hourly' || exportKind === 'sessions') params.hours = exportKind === 'hourly' ? hourlyHours : sessionHours;
            else params.days = exportKind === 'usage' ? usageDays : exportKind === 'churn' ? churnDays : usageDays;

            const res = await api.get('/analytics/service/export', { params, responseType: 'blob' });
            const url = URL.createObjectURL(new Blob([res.data], {
                type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
            }));
            const a = document.createElement('a');
            a.href = url;
            // اسمُ الخادمِ فيه ساعةُ البناءٍ، فملفَّانِ في يومٍ واحدٍ لا يطمسُ أحدُهما
            // الآخرَ ولا يُتَّخذُ الثاني دليلاً على الأوّل. والرحلةُ من هنا إلى `.NET`
            // تُقرأُ من نفسِ المنشأِ، فالسقفُ مسموحٌ؛ الاسمُ المحليُّ احتياطٌ فقط.
            const named = /filename="?([^";]+)"?/i.exec(String(res.headers?.['content-disposition'] ?? ''))?.[1];
            a.download = named
                || `sham-analytics-${exportKind}-${new Date().toISOString().slice(0, 16).replace(/[-:T]/g, '')}.xlsx`;
            document.body.appendChild(a);
            a.click();
            a.remove();
            setTimeout(() => URL.revokeObjectURL(url), 60000);
        } catch (e: any) {
            // الرفضُ يصلُ blobاً فرسالُتَهُ العربيةُ مدفونةٌ في الجسمِ: بلا قراءةٍ يبقى
            // الزرُّ صامتاً، وصمتُ زرِّ تصديرٍ يُقرأُ «الملفُ ثقيلٌ على المتصفّح».
            const body = e?.response?.data;
            if (body instanceof Blob) {
                try { setError(JSON.parse(await body.text())?.message || 'تعذّر بناءُ ملفِ Excel'); }
                catch { setError('تعذّر بناءُ ملفِ Excel'); }
            } else {
                setError(body?.message || 'تعذّر بناءُ ملفِ Excel');
            }
        } finally {
            setExporting(false);
        }
    }, [branch, client, churnDays, exportKind, hourlyHours, sessionHours, usageDays]);

    if (!canView) {
        return (
            <Box>
                <Typography variant="h4" fontWeight={700} gutterBottom>التحليلات</Typography>
                <Alert severity="warning">
                    هذه اللوحةُ تحتاجُ صلاحيةَ «لوحاتُ التحليلِ والاستهلاك» — تواصل مع المدير.
                </Alert>
            </Box>
        );
    }

    const truncatedOf = () =>
        (tab === 0 ? usage?.truncated : tab === 1 ? anomalies?.truncated
            : tab === 2 ? sessions?.truncated : tab === 3 ? churn?.truncated : undefined);

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="flex-start" mb={1.5} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>التحليلات</Typography>
                    <Typography variant="body2" color="text.secondary">
                        قراءةٌ من طبقةِ الإحصاء المصاحبة — لا تأمرُ راوتراً ولا تكتبُ في أيِّ قاعدةٍ شيئاً
                    </Typography>
                </Box>
                <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
                    {branches.length > 1 && (
                        <FormControl size="small" sx={{ minWidth: 160 }}>
                            <Select value={branchId === '' ? 'all' : String(branchId)}
                                onChange={(e) => setBranchId(e.target.value === 'all' ? '' : Number(e.target.value))}
                                displayEmpty size="small">
                                <MenuItem value="all">كلُّ المراكزِ في نطاقِي</MenuItem>
                                {branches.map((b) => <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>)}
                            </Select>
                        </FormControl>
                    )}
                    <TextField size="small" type="number" value={clientId} sx={{ width: 150 }}
                        label="بطاقةٌ رقمُها"
                        helperText="تضييقٌ للعرضِ لا توسيعٌ للنطاقِ"
                        onChange={(e) => setClientId(e.target.value)} />
                    <IconButton onClick={load}><RefreshIcon /></IconButton>
                    {canExport && exportKind && (
                        // describeChild: زرٌّ يسمّي نفسَهُ لا يُسمَّى بجملةِ التلميحِ، وإلا صارَ
                        // اسمُهُ في شاشاتِ القارئِ «الملفُ من الرحلةِ نفسِها…» بدلَ «تصديرُ Excel».
                        <Tooltip describeChild
                            title="الملفُ من الرحلةِ نفسِها: ما تراهُ هنا هو ما في الورقةِ، ويُقيَّدُ في سجلِّ التدقيقِ">
                            <Button variant="outlined" size="small" startIcon={exporting ? <CircularProgress size={16} /> : <ExportIcon />}
                                onClick={exportExcel} disabled={exporting || loading}>
                                تصديرُ Excel
                            </Button>
                        </Tooltip>
                    )}
                </Box>
            </Box>

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                {TABS.map((label) => <Tab key={label} label={label} />)}
            </Tabs>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {truncatedOf() && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                    قطعتِ الخدمةُ القراءةَ عندَ حدِّ الأسطرِ: ما تراهُ هنا أرجحُ ما وُجدَ، لا كلُّ ما وُجدَ.
                </Alert>
            )}
            {loading && <LinearProgress sx={{ mb: 2 }} />}

            {tab === 0 && <UsagePanel data={usage} grain={grain} setGrain={setGrain}
                days={usageDays} setDays={setUsageDays} dayOptions={USAGE_DAYS}
                hours={hourlyHours} setHours={setHourlyHours} hourOptions={HOURLY_HOURS} />}
            {tab === 1 && <UsageAnomalies data={anomalies} days={usageDays} setDays={setUsageDays} navigate={navigate} />}
            {tab === 2 && <SessionPatterns data={sessions} hours={sessionHours} setHours={setSessionHours} navigate={navigate} />}
            {tab === 3 && <ChurnPanel scores={churn} model={churnModel} days={churnDays} setDays={setChurnDays} navigate={navigate} />}
            {tab === 4 && <ServicePanel data={health} />}
        </Box>
    );
}

// ==================== الاستهلاك ====================

function UsagePanel({ data, grain, setGrain, days, setDays, dayOptions, hours, setHours, hourOptions }: any) {
    if (!data) return <Alert severity="info">لا قراءةٍ بعد — حدّثِ المدةَ أو تحقّقَ من خدمةِ التحليلات.</Alert>;

    const buckets: any[] = data.buckets ?? [];
    const totals = data.totals ?? {};
    const dist = data.distribution ?? {};
    const chart = buckets.map((b) => ({
        label: grain === 'hourly' ? clock(b.at) : day(b.at),
        bytes: (b.bytesIn ?? 0) + (b.bytesOut ?? 0),
        inbound: b.bytesIn ?? 0,
        outbound: b.bytesOut ?? 0,
        onlineSeconds: b.onlineSeconds ?? 0,
        sessions: b.sessions ?? 0,
        clients: b.clients ?? 0,
    }));

    return (
        <Box>
            <Box display="flex" gap={1} alignItems="center" flexWrap="wrap" mb={2}>
                <Chip size="small" label="يوميّ" variant={grain === 'daily' ? 'filled' : 'outlined'}
                    color={grain === 'daily' ? 'primary' : 'default'} onClick={() => setGrain('daily')} />
                <Chip size="small" label="ساعيّ" variant={grain === 'hourly' ? 'filled' : 'outlined'}
                    color={grain === 'hourly' ? 'primary' : 'default'} onClick={() => setGrain('hourly')} />
                <Divider orientation="vertical" flexItem sx={{ mx: 1 }} />
                {(grain === 'daily' ? dayOptions : hourOptions).map((v: number) => (
                    <Chip key={v} size="small"
                        label={grain === 'daily' ? `${v.toLocaleString('ar-SY')} يوم` : `${v.toLocaleString('ar-SY')} ساعة`}
                        variant={(grain === 'daily' ? days : hours) === v ? 'filled' : 'outlined'}
                        color={(grain === 'daily' ? days : hours) === v ? 'primary' : 'default'}
                        onClick={() => (grain === 'daily' ? setDays(v) : setHours(v))} />
                ))}
            </Box>

            <Box display="grid" gridTemplateColumns={{ xs: '1fr 1fr', md: 'repeat(5, 1fr)' }} gap={2} mb={2}>
                <Stat label="إجماليُ الاستهلاكِ" value={human(totals.bytes)} sub={data.grain === 'day' ? 'على كلِّ البطاقاتِ في النطاقِ' : 'نافذةٌ ساعيّةٌ'} />
                <Stat label="زمنٌ متّصلٌ" value={seconds(totals.onlineSeconds)} sub={`${num(totals.sessions, 0)} جلسة`} />
                <Stat label="بطاقاتٌ ظهرتْ" value={num(totals.distinctClients, 0)} sub="لا عددُ المشتركينَ كلِّهِم" />
                <Stat label="متوسّطُ السرعتِ" value={`${num(totals.avgMbps)} Mbps`} sub="على زمنِ النافذةِ لا على عمرِ الجلسةِ" />
                <Stat label="القمةُ" value={human(dist.peakBytes)} sub={dist.peakAt ? clock(dist.peakAt) : 'لا قمةٍ'} />
            </Box>

            <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                <Typography variant="h6" fontWeight={700} gutterBottom>منحنى الاستهلاك</Typography>
                {chart.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">
                        صفرُ مقاطعَ في هذه النافذةِ وبهذا النطاقِ — لا «صفرُ استهلاكٍ» للمشتركينَ، بل لا أسطُرَ مُلخَّصةٍ بعدُ.
                    </Typography>
                ) : (
                    <Box dir="ltr" sx={{ height: 320 }}>
                        <ResponsiveContainer width="100%" height="100%">
                            <ComposedChart data={chart}>
                                <CartesianGrid strokeDasharray="3 3" opacity={0.3} />
                                <XAxis dataKey="label" tick={{ fontSize: 11 }} minTickGap={22} />
                                <YAxis yAxisId="bytes" tickFormatter={(v) => human(v)} width={72} tick={{ fontSize: 11 }} />
                                <YAxis yAxisId="count" orientation="right" tick={{ fontSize: 11 }} width={40} />
                                <ChartTip formatter={(v: any, n: any) =>
                                    (typeof v === 'number' && n !== 'جلسات' && n !== 'بطاقاتٌ' ? human(v) : num(v, 0))} />
                                <Legend wrapperStyle={{ fontSize: 12 }} />
                                <Area yAxisId="bytes" type="monotone" dataKey="inbound" name="وارد"
                                    stroke={TRAFFIC_COLORS.inbound} fill={TRAFFIC_COLORS.inbound} fillOpacity={0.18} strokeWidth={1.6} />
                                <Area yAxisId="bytes" type="monotone" dataKey="outbound" name="صادر"
                                    stroke={TRAFFIC_COLORS.outbound} fill={TRAFFIC_COLORS.outbound} fillOpacity={0.18} strokeWidth={1.6} />
                                <Line yAxisId="count" type="monotone" dataKey="sessions" name="جلسات"
                                    stroke={TRAFFIC_COLORS.sessions} dot={false} strokeWidth={1.5} />
                            </ComposedChart>
                        </ResponsiveContainer>
                    </Box>
                )}
            </Paper>

            <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                <Typography variant="subtitle2" fontWeight={700} gutterBottom>توزيعُ البطاقاتِ على الاستهلاك</Typography>
                <Box display="flex" gap={3} flexWrap="wrap">
                    <Box flex="1 1 220px" display="grid" gap={0.5}>
                        {[['الوسيطُ (P50)', dist.bytesP50], ['النسبةُ المئويّةُ P95', dist.bytesP95],
                          ['النسبةُ المئويّةُ P99', dist.bytesP99],
                          ['متوسّطُ الانحرافِ المطلقِ', dist.meanAbsDeviation]].map(([label, v]: any) => (
                            <Box key={label} display="flex" justifyContent="space-between">
                                <Typography variant="body2" color="text.secondary">{label}</Typography>
                                <Typography variant="body2" fontWeight={700}>{human(v)}</Typography>
                            </Box>
                        ))}
                    </Box>
                    <Typography variant="caption" color="text.secondary" sx={{ maxWidth: 340 }}>
                        الوسيطُ لا المتوسّطُ هو الأساسُ: بطاقةٌ واحدةٌ نزّلتْ تيرابايتٍ لا تُحرّكُ وسيطَ ألفِ بطاقةٍ،
                        ومتوسّطَها يُحرّكُها وحدَها فيُقرأُ السوقُ خطأً.
                    </Typography>
                </Box>
            </Paper>

            <Paper sx={{ p: 2, borderRadius: 3 }}>
                <Typography variant="subtitle2" fontWeight={700} gutterBottom>أثقلُ المقاطعِ في النافذةِ</Typography>
                <Table size="small">
                    <TableHead>
                        <TableRow>
                            <TableCell>{grain === 'hourly' ? 'الساعةُ' : 'اليومُ'}</TableCell>
                            <TableCell align="right">بايتاتٌ</TableCell>
                            <TableCell align="right">ثوانٍ متصلةٌ</TableCell>
                            <TableCell align="right">جلساتٌ</TableCell>
                            <TableCell align="right">بطاقاتٌ نشطةٌ</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {[...chart].sort((a, b) => b.bytes - a.bytes).slice(0, 12).map((b, i) => (
                            <TableRow key={i}>
                                <TableCell>{b.label}</TableCell>
                                <TableCell align="right">{human(b.bytes)}</TableCell>
                                <TableCell align="right">{num(b.onlineSeconds, 0)}</TableCell>
                                <TableCell align="right">{num(b.sessions, 0)}</TableCell>
                                <TableCell align="right">{num(b.clients, 0)}</TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
                <Typography variant="caption" color="text.secondary" display="block" mt={1}>
                    {`النطاقُ المطبَّقُ: ${scopeText(data.scope)} — ${num(buckets.length, 0)} مقطعاً مقروءاً`}
                </Typography>
            </Paper>
        </Box>
    );
}

// ==================== شذوذُ الاستهلاك ====================

function UsageAnomalies({ data, days, setDays, navigate }: any) {
    if (!data) return null;
    const flags: any[] = data.flags ?? [];
    const counts = data.counts ?? {};
    const scanned = data.scanned ?? {};

    return (
        <Box>
            <Box display="flex" gap={1} alignItems="center" flexWrap="wrap" mb={2}>
                {USAGE_DAYS.map((v) => (
                    <Chip key={v} size="small" label={`${v.toLocaleString('ar-SY')} يوم أساسٍ`}
                        variant={days === v ? 'filled' : 'outlined'} color={days === v ? 'primary' : 'default'}
                        onClick={() => setDays(v)} />
                ))}
            </Box>

            <Box display="flex" gap={1} mb={2} flexWrap="wrap">
                {['critical', 'warn', 'info'].map((k) => (
                    <Chip key={k} size="small" color={SEVERITY[k].color} variant="outlined"
                        icon={<WarnIcon />} label={`${SEVERITY[k].label}: ${num(counts[k], 0)}`} />
                ))}
                <Chip size="small" label={`الإجماليّ: ${num(counts.total, 0)}`} />
                <Chip size="small" variant="outlined"
                    label={`${num(scanned.clients, 0)} بطاقةٍ و${num(scanned.rows, 0)} سطراً مُسحَ`} />
            </Box>

            {flags.length === 0 ? (
                <Alert severity="success">
                    لا راياتِ في هذه النافذةِ: لم تخرجْ بطاقةٌ على عادةِ أيّامِها بالعتباتِ المضبوطةِ في الخدمةِ.
                </Alert>
            ) : (
                <FlagsTable flags={flags} navigate={navigate} kindColumn={false} />
            )}
        </Box>
    );
}

// ==================== أنماطُ الجلسات ====================

function SessionPatterns({ data, hours, setHours, navigate }: any) {
    if (!data) return null;
    const patterns = data.patterns ?? {};
    const scanned = data.scanned ?? {};

    return (
        <Box>
            <Box display="flex" gap={1} alignItems="center" flexWrap="wrap" mb={2}>
                {SESSION_HOURS.map((v) => (
                    <Chip key={v} size="small" label={v >= 24 ? `${(v / 24).toLocaleString('ar-SY')} يوم` : `${v} ساعة`}
                        variant={hours === v ? 'filled' : 'outlined'} color={hours === v ? 'primary' : 'default'}
                        onClick={() => setHours(v)} />
                ))}
                <Chip size="small" variant="outlined" sx={{ ml: 'auto' }}
                    label={`${num(scanned.sessions, 0)} جلسةٍ و${num(scanned.names, 0)} اسماً`} />
            </Box>

            <Box display="flex" gap={1} mb={2} flexWrap="wrap">
                {Object.keys(PATTERN_LABEL).map((k) => (
                    <Chip key={k} size="small" variant="outlined"
                        label={`${PATTERN_LABEL[k]}: ${num((patterns[k] ?? []).length, 0)}`} />
                ))}
            </Box>

            {Object.keys(PATTERN_LABEL).map((k) => (
                <Paper key={k} sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                    <Typography variant="subtitle2" fontWeight={700} gutterBottom>{PATTERN_LABEL[k]}</Typography>
                    {(patterns[k] ?? []).length === 0 ? (
                        <Typography variant="body2" color="text.secondary">لا شيءَ من هذا النمطِ في النافذةِ</Typography>
                    ) : (
                        <FlagsTable flags={patterns[k]} navigate={navigate} compact />
                    )}
                </Paper>
            ))}
        </Box>
    );
}

function FlagsTable({ flags, navigate, compact, kindColumn }: any) {
    return (
        <Box sx={{ overflowX: 'auto' }}>
            <Table size="small">
                <TableHead>
                    <TableRow>
                        {kindColumn !== false && <TableCell>النمطُ</TableCell>}
                        <TableCell>البطاقةُ</TableCell>
                        <TableCell>الوقتُ</TableCell>
                        <TableCell>الخطورةُ</TableCell>
                        <TableCell align="right">بايتاتٌ</TableCell>
                        <TableCell align="right">ثوانٍ</TableCell>
                        {!compact && <TableCell align="right">نسبةٌ إلى الوسيطِ</TableCell>}
                        <TableCell>التفسيرُ</TableCell>
                    </TableRow>
                </TableHead>
                <TableBody>
                    {flags.map((f: any, i: number) => (
                        <TableRow key={i} hover>
                            {kindColumn !== false && <TableCell>{PATTERN_LABEL[f.kind] ?? f.kind ?? 'استهلاكٌ'}</TableCell>}
                            <TableCell>
                                {f.clientId
                                    ? <Button size="small" onClick={() => navigate(`/clients/${f.clientId}/overview`)}>{f.clientId}</Button>
                                    : <Tooltip title="اسمٌ في المحاسبِ لا بطاقةَ لهُ في النظامِ"><PersonIcon fontSize="small" color="disabled" /></Tooltip>}
                            </TableCell>
                            <TableCell>{clock(f.at ?? f.startedAt ?? f.lastAt ?? f.from)}</TableCell>
                            <TableCell>
                                <Chip size="small" variant="filled"
                                    color={SEVERITY[f.severity]?.color ?? 'default'}
                                    label={SEVERITY[f.severity]?.label ?? f.severity ?? '—'} />
                            </TableCell>
                            <TableCell align="right">{human(f.bytes)}</TableCell>
                            <TableCell align="right">{num(f.seconds ?? f.onlineSeconds, 0)}</TableCell>
                            {!compact && <TableCell align="right">{num(f.ratioToMedian)}×</TableCell>}
                            <TableCell sx={{ maxWidth: 420 }}><Typography variant="caption">{f.why ?? '—'}</Typography></TableCell>
                        </TableRow>
                    ))}
                </TableBody>
            </Table>
        </Box>
    );
}

// ==================== انقطاعُ الاشتراك ====================

function ChurnPanel({ scores, model, days, setDays, navigate }: any) {
    const data = scores ?? model;
    if (!data) return null;

    const list: any[] = scores?.scores ?? [];
    const bands = scores?.bands ?? model?.bands ?? {};
    const metrics = model?.metrics ?? {};
    const weights: any[] = model?.model?.weights ?? [];
    const reference = model?.reference ?? {};
    const split = model?.split ?? {};

    const pie = Object.keys(RISK).filter((k) => bands[k]).map((k) => ({ name: RISK[k].label, value: bands[k], color: RISK[k].color }));

    return (
        <Box>
            <Box display="flex" gap={1} alignItems="center" flexWrap="wrap" mb={2}>
                {CHURN_DAYS.map((v) => (
                    <Chip key={v} size="small" label={`نافذةُ تدريبٍ ${v.toLocaleString('ar-SY')} يوم`}
                        variant={days === v ? 'filled' : 'outlined'} color={days === v ? 'primary' : 'default'}
                        onClick={() => setDays(v)} />
                ))}
                {data.asOf && <Chip size="small" sx={{ ml: 'auto' }} label={`مُدرَّجٌ حتى ${clock(data.asOf)}`} />}
            </Box>

            {data.status && data.status !== 'ok' && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                    {`النموذجُ أعلنَ «${data.status}»: ${data.reason ?? 'النافذةُ أقصرُ من أن تُدرّبَ نموذجاً وتُقاسَ عليهِ مقاييسُ في وقتٍ واحدٍ'}`}
                </Alert>
            )}
            {(model?.warnings ?? data.warnings ?? []).map((w: string, i: number) => (
                <Alert key={i} severity="info" sx={{ mb: 1 }}>{w}</Alert>
            ))}

            <Box display="grid" gridTemplateColumns={{ xs: '1fr 1fr', md: 'repeat(4, 1fr)' }} gap={2} mb={2}>
                <Stat label="بطاقاتٌ مُدرَّجةٌ" value={num(bands.scored ?? list.length, 0)}
                    sub={`${num(bands.unscored, 0)} بلا تاريخٍ يكفي`} />
                <Stat label="خطرٌ مرتفعٌ" value={num(bands.high, 0)} sub="احتمالٌ فوقَ الحدِّ" />
                <Stat label="تحتَ المراقبةِ" value={num(bands.watch, 0)} sub="بينَ الحدِّ ونصفِه" />
                <Stat label="مقطعٌ زمنيٌّ مُقيسٌ" value={num(metrics.test?.n, 0)}
                    sub={`AUC ${num(metrics.test?.auc, 3)} · مرجعٌ ساذجٌ ${num(reference.daysSinceLastAlone?.auc, 3)}`} />
            </Box>

            {pie.length > 0 && (
                <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }} dir="ltr">
                    <Box sx={{ height: 220 }}>
                        <ResponsiveContainer width="100%" height="100%">
                            <PieChart>
                                <Pie data={pie} dataKey="value" nameKey="name" innerRadius={55} outerRadius={85} paddingAngle={2}>
                                    {pie.map((p) => <Cell key={p.name} fill={p.color} />)}
                                </Pie>
                                <Legend wrapperStyle={{ fontSize: 12 }} />
                                <ChartTip formatter={(v: any) => num(v, 0)} />
                            </PieChart>
                        </ResponsiveContainer>
                    </Box>
                </Paper>
            )}

            <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                <Typography variant="subtitle2" fontWeight={700} gutterBottom>مقاييسُ النموذجِ</Typography>
                <Table size="small">
                    <TableHead>
                        <TableRow>
                            <TableCell>القياسُ على</TableCell>
                            <TableCell align="right">أسطرٌ</TableCell>
                            <TableCell align="right">معدّلُ الانقطاعِ الأساسيّ</TableCell>
                            <TableCell align="right">الدقّةُ</TableCell>
                            <TableCell align="right">الإحكامُ</TableCell>
                            <TableCell align="right">الاسترجاعُ</TableCell>
                            <TableCell align="right">f1</TableCell>
                            <TableCell align="right">منطقةُ ROC</TableCell>
                            <TableCell align="right">Brier</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {[['التدريبُ (المقاطعُ القديمة)', metrics.train], ['القياسُ (المقاطعُ المتأخّرة)', metrics.test]]
                            .concat(Object.keys(reference).map((k) =>
                                [`مرجعٌ ساذجٌ: ${k === 'majorityClass' ? 'التنبّؤُ الثابتُ' : 'صمتُ البطاقةِ وحدَهُ'}`, reference[k]]))
                            .filter(([, m]: any) => m)
                            .map(([label, m]: any) => (
                                <TableRow key={label}>
                                    <TableCell>{label}</TableCell>
                                    <TableCell align="right">{num(m.n, 0)}</TableCell>
                                    <TableCell align="right">{num(m.baseRate, 3)}</TableCell>
                                    <TableCell align="right">{num(m.accuracy, 3)}</TableCell>
                                    <TableCell align="right">{num(m.precision, 3)}</TableCell>
                                    <TableCell align="right">{num(m.recall, 3)}</TableCell>
                                    <TableCell align="right">{num(m.f1, 3)}</TableCell>
                                    <TableCell align="right">{num(m.auc, 3)}</TableCell>
                                    <TableCell align="right">{num(m.brier, 3)}</TableCell>
                                </TableRow>
                            ))}
                    </TableBody>
                </Table>
                <Typography variant="caption" color="text.secondary" display="block" mt={1}>
                    {split.temporal === false
                        ? 'تحذيرٌ: الانقسامُ عشوائيٌّ لا زمنيٌّ — المقاييسُ أجملُ من الواقعِ لأنَّ النموذجَ رأى المستقبلَ في التدريبِ'
                        : `انقسامٌ زمنيٌّ: تدريبٌ ${day(split.trainFrom)}–${day(split.trainTo)} ثمَّ قياسٌ ${day(split.testFrom)}–${day(split.testTo)}`}
                </Typography>
            </Paper>

            {weights.length > 0 && (
                <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                    <Typography variant="subtitle2" fontWeight={700} gutterBottom>ما الذي يرفعُ الاحتمالَ</Typography>
                    <Box dir="ltr" sx={{ height: Math.max(160, weights.length * 34) }}>
                        <ResponsiveContainer width="100%" height="100%">
                            <ComposedChart layout="vertical" data={weights.map((w) => ({ name: feature(w.name), coef: w.coefficient }))}>
                                <XAxis type="number" tick={{ fontSize: 11 }} />
                                <YAxis type="category" dataKey="name" width={150} tick={{ fontSize: 11 }} />
                                <ChartTip formatter={(v: any) => num(v, 3)} />
                                <Bar dataKey="coef" name="الوزنُ">
                                    {weights.map((w, i) => (
                                        <Cell key={i} fill={w.coefficient >= 0 ? '#dc2626' : '#16a34a'} />
                                    ))}
                                </Bar>
                            </ComposedChart>
                        </ResponsiveContainer>
                    </Box>
                    <Typography variant="caption" color="text.secondary">
                        الأحمرُ يرفعُ احتمالَ الانقطاعِ والأخضرُ يخفضُهُ — معاملٌ على سمةٍ مُدرَّجةٍ بمتوسّطِها وانحرافِها في التدريبِ.
                    </Typography>
                </Paper>
            )}

            <Paper sx={{ p: 2, borderRadius: 3 }}>
                <Typography variant="subtitle2" fontWeight={700} gutterBottom>البطاقاتُ الأخطرُ</Typography>
                {list.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">لا بطاقةَ مُدرَّجةً في النطاقِ</Typography>
                ) : (
                    <Box sx={{ overflowX: 'auto' }}>
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>البطاقةُ</TableCell>
                                    <TableCell align="right">الاحتمالُ</TableCell>
                                    <TableCell>النطاقُ</TableCell>
                                    <TableCell align="right">أيامُ الصمتِ</TableCell>
                                    <TableCell>آخرُ نشاطٍ</TableCell>
                                    <TableCell>لماذا</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {list.slice(0, 60).map((s: any) => (
                                    <TableRow key={s.clientId} hover>
                                        <TableCell>
                                            <Button size="small" onClick={() => navigate(`/clients/${s.clientId}/overview`)}>{s.clientId}</Button>
                                        </TableCell>
                                        <TableCell align="right">{num(s.probability, 3)}</TableCell>
                                        <TableCell>
                                            <Chip size="small" sx={{ bgcolor: RISK[s.risk]?.color, color: '#fff' }}
                                                label={RISK[s.risk]?.label ?? s.risk} />
                                        </TableCell>
                                        <TableCell align="right">{num(s.silentDays, 0)}</TableCell>
                                        <TableCell>{day(s.lastActiveAt)}</TableCell>
                                        <TableCell sx={{ maxWidth: 420 }}>
                                            <Typography variant="caption">
                                                {(s.reasons ?? []).map((r: any) =>
                                                    r.text ?? `${feature(r.feature)}${r.contribution != null ? ` (${num(r.contribution, 2)})` : ''}`
                                                ).join('؛ ') || '—'}
                                            </Typography>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </Box>
                )}
                <Typography variant="caption" color="text.secondary" display="block" mt={1}>
                    الدرجةُ على آخرِ مقطعٍ زمنيٍّ كاملٍ لا على اليومِ: ما بعدَ المقطعِ لم يُحصَ بعدُ، واللوحةُ التي تُدرّجُ الناقصَ تُخيفُ بلا سببٍ.
                </Typography>
            </Paper>
        </Box>
    );
}

// ==================== الخدمة ====================

function ServicePanel({ data }: any) {
    if (!data) return null;
    // الأسماءُ من /health في الخدمةِ المصاحبة: «reachable» يسكنُ تحتَ db لا فوقَهُ،
    // وعمرُ البياناتِ آخرُ سطرٍ في جدولِ التلخيصِ لا عدّادُ ثوانٍ في الردّ.
    const db = data.db ?? {};
    const rollups: any[] = [db.UsageHourly, db.UsageDaily].filter(Boolean);
    const reasons: string[] = [...(data.warnings ?? []), ...rollups.map((t) => t.error)].filter(Boolean);
    return (
        <Box display="grid" gridTemplateColumns={{ xs: '1fr', md: '1fr 1fr' }} gap={2}>
            <Paper sx={{ p: 2, borderRadius: 3 }}>
                <Typography variant="subtitle2" fontWeight={700} gutterBottom>خدمةُ التحليلات المصاحبة</Typography>
                <Rows items={{
                    'قابلةٌ للوصولِ': truth(db.reachable ?? data.reachable ?? data.ok),
                    'إصدارُ الخدمةِ': data.version ?? '—',
                    'إصدارُ القاعدةِ': db.serverVersion ?? '—',
                    'آخرُ تلخيصٍ ساعيٍّ': clock(db.UsageHourly?.lastAt),
                    'آخرُ تلخيصٍ يوميٍّ': clock(db.UsageDaily?.lastAt),
                    'منذُ إقلاعِها': data.uptimeSeconds != null ? `${num(data.uptimeSeconds, 0)} ث` : '—',
                    'أسلوبُ القراءةِ': data.readOnly === false ? 'غيرُ معلَنٍ' : 'قراءةٌ فقط',
                }} />
            </Paper>
            <Box display="grid" gap={2} alignContent="start">
                {reasons.length > 0 && (
                    // اللوحةُ التي تُخفي عطلاً قرّتْهُ الخدمةَ نفسُها تُرَى ميتةً ولا تُقرأُ
                    // موصوفةً: «الجدولُ غيرُ جاهزٍ» سببٌ يمشي إلى الإعداداتِ، لا صفرٌ على رسمٍ.
                    <Alert severity="warning" sx={{ mb: 0 }}>
                        {reasons.join(' — ')}
                    </Alert>
                )}
                <Alert severity="info">
                    الجسرُ لا يمرّرُ عنوانَ قاعدةِ البياناتِ إلى اللوحةِ ولا إلى ملفِ Excel: ما تحتاجهُ الشاشةُ هو
                    «هل تصلُ وكم عمرُ ما قرأتْ»، لا أينَ تعيشُ الجداولُ.
                </Alert>
            </Box>
        </Box>
    );
}

function Rows({ items }: any) {
    return (
        <Box display="grid" gap={0.5}>
            {Object.entries(items).map(([k, v]: any) => (
                <Box key={k} display="flex" justifyContent="space-between" gap={2}>
                    <Typography variant="body2" color="text.secondary">{k}</Typography>
                    <Typography variant="body2" fontWeight={700}>{typeof v === 'string' || typeof v === 'number' ? v : String(v)}</Typography>
                </Box>
            ))}
        </Box>
    );
}

function Stat({ label, value, sub }: any) {
    return (
        <Card variant="outlined" sx={{ borderRadius: 3 }}>
            <CardContent sx={{ py: 1.5, '&:last-child': { pb: 1.5 } }}>
                <Typography variant="overline" color="text.secondary">{label}</Typography>
                <Typography variant="h5" fontWeight={800}>{value}</Typography>
                {sub && <Typography variant="caption" color="text.secondary" display="block">{sub}</Typography>}
            </CardContent>
        </Card>
    );
}

function truth(v: any) { return v ? 'نعم' : 'لا'; }

function scopeText(scope: any) {
    if (!scope) return 'غيرُ معلَنٍ';
    if (scope.unrestricted) return 'كلُّ المراكزِ';
    const ids = scope.branches ?? scope.branchIds ?? [];
    return ids.length ? `مراكزُ ${ids.join('، ')}` : 'بلا مركزٍ في النطاقِ';
}
