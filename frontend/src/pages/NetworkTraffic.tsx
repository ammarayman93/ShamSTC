import { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Box, Card, CardContent, Chip, Divider, FormControlLabel, IconButton, Link,
    LinearProgress, Paper, Switch, Table, TableBody, TableCell, TableHead, TableRow,
    Tabs, Tab, Tooltip, Typography,
} from '@mui/material';
import {
    Cable as CableIcon, CellTower as TowerIcon, Download as CsvIcon, Person as PersonIcon,
    Refresh as RefreshIcon, Speed as SpeedIcon, Warning as WarnIcon,
} from '@mui/icons-material';
import {
    Area, CartesianGrid, ComposedChart, Legend, Line, ResponsiveContainer, Tooltip as ChartTip, XAxis, YAxis,
} from 'recharts';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { useAuth } from '../context/AuthContext';
import { alpha, useTheme } from '@mui/material/styles';
import { HEALTH_COLORS, TRAFFIC_COLORS } from '../theme/charts';

const WINDOWS = [
    { hours: 6, label: '٦ ساعات' },
    { hours: 24, label: 'يوم' },
    { hours: 72, label: '٣ أيام' },
    { hours: 168, label: 'أسبوع' },
];
const REFRESH_MS = 60000;

// ألوان الصحة واحدة في اللوحة والخريطة والطوبولوجيا: اللون يُقرأ أسرع من الكلمة وقت العطل.
const HEALTH: Record<string, { color: string; label: string }> = {
    up: { color: HEALTH_COLORS.up, label: 'حية' },
    saturated: { color: HEALTH_COLORS.saturated, label: 'مُشبعة' },
    degraded: { color: HEALTH_COLORS.degraded, label: 'متدهورة' },
    stale: { color: HEALTH_COLORS.stale, label: 'بلا تلمترية' },
    down: { color: HEALTH_COLORS.down, label: 'ساقطة' },
    unknown: { color: HEALTH_COLORS.unknown, label: 'غير معروفة' },
    empty: { color: HEALTH_COLORS.empty, label: 'بلا راوترات' },
};

const clock = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};

const hourLabel = (v?: string) => {
    if (!v) return '';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { month: 'numeric', day: 'numeric', hour: '2-digit' });
};

const mbps = (v?: number | null) => (v == null ? '—' : `${v} M`);

export default function NetworkTraffic() {
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();
    const canView = isAdmin || hasPermission('network.monitor');

    const [tab, setTab] = useState(0);
    const [hours, setHours] = useState(24);
    const [board, setBoard] = useState<any>(null);
    const [top, setTop] = useState<any>(null);
    const [map, setMap] = useState<any>(null);
    const [loading, setLoading] = useState(true);
    const [mapLoading, setMapLoading] = useState(false);
    const [error, setError] = useState('');
    const [auto, setAuto] = useState(false);

    const load = useCallback(async (h: number, silent = false) => {
        if (!canView) {
            setError('لا تملك صلاحية «لوحة المرور وخريطة الشبكة»');
            setLoading(false);
            return;
        }
        if (!silent) setLoading(true);
        try {
            const [b, t] = await Promise.all([
                api.get('/network/traffic/board', { params: { hours: h } }),
                api.get('/network/traffic/top', { params: { hours: h, take: 25 } }),
            ]);
            setBoard(b?.data?.data ?? null);
            setTop(t?.data?.data ?? null);
            setError('');
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل قراءة لوحة المرور — تحقق من اتصال قاعدة RADIUS');
        } finally {
            setLoading(false);
        }
    }, [canView]);

    const loadMap = useCallback(async () => {
        if (!canView) return;
        setMapLoading(true);
        try {
            const m = await api.get('/network/map');
            setMap(m?.data?.data ?? null);
            setError('');
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل قراءة الخريطة');
        } finally {
            setMapLoading(false);
        }
    }, [canView]);

    useEffect(() => { load(hours); }, [load, hours]);
    useEffect(() => { if (tab === 1 && !map) loadMap(); }, [tab, map, loadMap]);

    useEffect(() => {
        if (!auto) return;
        return startIdlePoll(() => {
            load(hours, true);
            if (tab === 1) loadMap();
        }, REFRESH_MS);
    }, [auto, hours, tab, load, loadMap]);

    if (!canView) {
        return (
            <Box>
                <Typography variant="h4" fontWeight={700} gutterBottom>مراقبة الشبكة</Typography>
                <Alert severity="warning">هذه اللوحة تحتاج صلاحية «لوحة المرور وخريطة الشبكة» — تواصل مع المدير.</Alert>
            </Box>
        );
    }

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="flex-start" mb={1.5} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>مراقبة الشبكة</Typography>
                    <Typography variant="body2" color="text.secondary">
                        المرور التاريخي من radacct، والخريطة من إحداثيات الأبراج — قراءةٌ لا تأمر شيئاً ولا تلمس راوتراً
                    </Typography>
                </Box>
                <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
                    {WINDOWS.map((w) => (
                        <Chip key={w.hours} size="small" label={w.label} variant={hours === w.hours ? 'filled' : 'outlined'}
                            color={hours === w.hours ? 'primary' : 'default'} onClick={() => setHours(w.hours)} />
                    ))}
                    <FormControlLabel control={<Switch checked={auto} onChange={(e) => setAuto(e.target.checked)} size="small" />}
                        label={<Typography variant="body2">تحديث كل دقيقة</Typography>} />
                    <IconButton onClick={() => { load(hours); if (tab === 1) loadMap(); }}><RefreshIcon /></IconButton>
                </Box>
            </Box>

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label="لوحة المرور" />
                <Tab label="الخريطة الجغرافية" />
            </Tabs>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {loading ? <LinearProgress sx={{ mb: 2 }} /> : null}

            {tab === 0
                ? <TrafficBoard board={board} top={top} hours={hours} navigate={navigate} exportTop={() => exportTop(top, hours)} />
                : <NetworkMap data={map} loading={mapLoading} reload={loadMap} navigate={navigate} />}
        </Box>
    );
}

// ==================== لوحة المرور ====================

function TrafficBoard({ board, top, hours, navigate, exportTop }: any) {
    if (!board) return null;
    const t = board.totals ?? {};
    const buckets: any[] = board.buckets ?? [];
    const nas: any[] = board.nas ?? [];
    const links: any[] = board.links ?? [];
    const alerts: any[] = board.alerts ?? [];
    const rows: any[] = top?.rows ?? [];

    return (
        <Box>
            {board.hint && <Alert severity="warning" sx={{ mb: 2 }}>{board.hint}</Alert>}
            {board.note && <Alert severity="info" sx={{ mb: 2 }}>{board.note}</Alert>}

            <Box display="grid" gridTemplateColumns={{ xs: '1fr 1fr', md: 'repeat(6, 1fr)' }} gap={2} mb={2}>
                <Stat label="استهلاك النافذة" value={t.bytesHuman ?? '—'} sub={`${hours} ساعة`} color="primary" />
                <Stat label="المتوسط" value={mbps(t.avgMbps)} sub="على زمن النافذة" color="info" />
                <Stat label="ذروة" value={mbps(t.peakMbps)} sub={t.peakAt ? clock(t.peakAt) : 'لا قمة مسجّلة'} color="warning" />
                <Stat label="جلسات الآن" value={String(t.onlineNow ?? 0)} sub={`${t.usersNow ?? 0} مستخدماً`} color="success" />
                <Stat label="مستخدمون في النافذة" value={String(t.activeUsers ?? 0)} sub={`${nas.length} جهاز NAS`} color="secondary" />
                <Stat label="وصلات معطوبة" value={String(t.linksDown ?? 0)}
                    sub={t.linksSaturated ? `${t.linksSaturated} مُشبعة` : 'لا وصلات مُشبعة'}
                    color={t.linksDown ? 'error' : 'default'} />
            </Box>

            <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
                <Box display="flex" justifyContent="space-between" alignItems="center" mb={1} flexWrap="wrap" gap={1}>
                    <Box>
                        <Typography variant="h6" fontWeight={700}>المرور عبر الزمن</Typography>
                        <Typography variant="caption" color="text.secondary">
                            قطع كل {board.bucketMinutes} دقيقة · {board.sessionsRead} حلقة محاسبية مقروءة
                        </Typography>
                    </Box>
                    <Typography variant="caption" color="text.secondary">
                        الوارد والصادر منفصلان: الذروة عند واحد قد لا تكون عند الآخر
                    </Typography>
                </Box>
                {buckets.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">لا دلوَ زمنياً بعد — radacct فارغ في هذه النافذة</Typography>
                ) : (
                    <Box dir="ltr" sx={{ height: 280 }}>
                        <ResponsiveContainer width="100%" height="100%">
                            <ComposedChart data={buckets.map((b) => ({ ...b, label: hourLabel(b.t) }))}>
                                <defs>
                                    <linearGradient id="inG" x1="0" y1="0" x2="0" y2="1">
                                        <stop offset="0%" stopColor={TRAFFIC_COLORS.inbound} stopOpacity={0.55} />
                                        <stop offset="100%" stopColor={TRAFFIC_COLORS.inbound} stopOpacity={0.05} />
                                    </linearGradient>
                                    <linearGradient id="outG" x1="0" y1="0" x2="0" y2="1">
                                        <stop offset="0%" stopColor={TRAFFIC_COLORS.outbound} stopOpacity={0.5} />
                                        <stop offset="100%" stopColor={TRAFFIC_COLORS.outbound} stopOpacity={0.04} />
                                    </linearGradient>
                                </defs>
                                <CartesianGrid strokeDasharray="3 3" opacity={0.3} />
                                <XAxis dataKey="label" tick={{ fontSize: 11 }} minTickGap={18} />
                                <YAxis yAxisId="rate" tick={{ fontSize: 11 }} width={46}
                                    label={{ value: 'Mbps', angle: -90, position: 'insideLeft', fontSize: 11 }} />
                                <YAxis yAxisId="sess" orientation="right" tick={{ fontSize: 11 }} width={38} />
                                <ChartTip formatter={(v: any, n: any) => (typeof v === 'number' ? v.toLocaleString('ar-SY') : v)}
                                    labelFormatter={(l) => String(l)} />
                                <Legend wrapperStyle={{ fontSize: 12 }} />
                                <Area yAxisId="rate" type="monotone" dataKey="mbpsIn" name="وارد" stroke={TRAFFIC_COLORS.inbound} fill="url(#inG)" strokeWidth={2} />
                                <Area yAxisId="rate" type="monotone" dataKey="mbpsOut" name="صادر" stroke={TRAFFIC_COLORS.outbound} fill="url(#outG)" strokeWidth={2} />
                                <Line yAxisId="sess" type="monotone" dataKey="sessions" name="جلسات" stroke={TRAFFIC_COLORS.sessions} dot={false} strokeWidth={1.5} />
                            </ComposedChart>
                        </ResponsiveContainer>
                    </Box>
                )}
            </Paper>

            {alerts.length > 0 && (
                <Paper sx={{ p: 2, borderRadius: 3, mb: 2, borderLeft: '4px solid', borderColor: 'warning.main' }}>
                    <Box display="flex" alignItems="center" gap={1} mb={1}>
                        <WarnIcon color="warning" fontSize="small" />
                        <Typography variant="subtitle2" fontWeight={700}>ما يجب الانتباه إليه ({alerts.length})</Typography>
                    </Box>
                    <Box display="grid" gap={1}>
                        {alerts.slice(0, 8).map((a, i) => (
                            <Box key={i} display="flex" gap={1} alignItems="baseline">
                                <Chip size="small" color={a.level === 'error' ? 'error' : a.level === 'warn' ? 'warning' : 'default'}
                                    label={a.level === 'error' ? 'حرج' : a.level === 'warn' ? 'تنبيه' : 'معلومة'} />
                                <Typography variant="body2" fontWeight={600}>{a.title}</Typography>
                                <Typography variant="caption" color="text.secondary">{a.detail}</Typography>
                            </Box>
                        ))}
                        {alerts.length > 8 && (
                            <Typography variant="caption" color="text.secondary">و{alerts.length - 8} غيرها…</Typography>
                        )}
                    </Box>
                </Paper>
            )}

            <Box display="grid" gridTemplateColumns={{ xs: '1fr', lg: '1fr 1fr' }} gap={2} mb={2}>
                <Paper sx={{ borderRadius: 3, overflow: 'hidden' }}>
                    <Box p={2} pb={1}>
                        <Typography variant="subtitle1" fontWeight={700}>التوزيع على راوترات NAS</Typography>
                        <Typography variant="caption" color="text.secondary">
                            {t.unmappedNas ? `${t.unmappedNas} عنوان لا يُعرف راوتره — ربطُه من شاشة الراوترات` : 'كل العناوين مربوطة بالجرد'}
                        </Typography>
                    </Box>
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>الراوتر / البرج</TableCell>
                                <TableCell align="right">جلسات</TableCell>
                                <TableCell align="right">الاستهلاك</TableCell>
                                <TableCell align="right">متوسط</TableCell>
                                <TableCell align="right">ذروة</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {nas.length === 0 ? (
                                <TableRow><TableCell colSpan={5} align="center" sx={{ py: 3 }}>لا مروراً في هذه النافذة</TableCell></TableRow>
                            ) : nas.map((n) => (
                                <TableRow key={n.nasIp} hover>
                                    <TableCell>
                                        <Typography variant="body2" fontWeight={600}>{n.nasName || <em style={{ opacity: .6 }}>عنوان غير مربوط</em>}</Typography>
                                        <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr', display: 'block' }}>
                                            {n.nasIp}{n.towerName ? ` · ${n.towerName}` : ''}
                                        </Typography>
                                    </TableCell>
                                    <TableCell align="right">
                                        {n.onlineSessions}
                                        <Typography variant="caption" color="text.secondary" display="block">حية من {n.sessions}</Typography>
                                    </TableCell>
                                    <TableCell align="right">
                                        <Tooltip title={`وارد ${n.bytesIn.toLocaleString()} · صادر ${n.bytesOut.toLocaleString()}`}>
                                            <span>{n.bytesHuman}</span>
                                        </Tooltip>
                                    </TableCell>
                                    <TableCell align="right">{mbps(n.avgMbps)}</TableCell>
                                    <TableCell align="right" sx={{ color: n.peakMbps > 0 ? 'success.main' : 'text.secondary' }}>
                                        {mbps(n.peakMbps)}
                                        {n.routerStatus === 'Offline' && <Chip size="small" color="warning" label="لا يجيب" sx={{ ml: .5 }} />}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                </Paper>

                <Paper sx={{ borderRadius: 3, overflow: 'hidden' }}>
                    <Box p={2} pb={1}>
                        <Typography variant="subtitle1" fontWeight={700}>صحة وصلات PTP</Typography>
                        <Typography variant="caption" color="text.secondary">
                            من أعمدة سبر الراديو — الوصلة بلا تلمترية تُقال كذلك ولا تُختلق لها قراءة
                        </Typography>
                    </Box>
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>الوصلة</TableCell>
                                <TableCell>الحالة</TableCell>
                                <TableCell align="right">سعة</TableCell>
                                <TableCell align="right">حالي</TableCell>
                                <TableCell align="right">إشغال</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {links.length === 0 ? (
                                <TableRow><TableCell colSpan={5} align="center" sx={{ py: 3 }}>لا وصلات مسجّلة — أضِفها من «وصلات PTP»</TableCell></TableRow>
                            ) : links.map((l) => {
                                const h = HEALTH[l.health] ?? HEALTH.unknown;
                                return (
                                    <TableRow key={l.id} hover>
                                        <TableCell>
                                            <Typography variant="body2" fontWeight={600}>{l.name}</Typography>
                                            <Typography variant="caption" color="text.secondary" display="block">{l.ends}</Typography>
                                        </TableCell>
                                        <TableCell>
                                            <Chip size="small" sx={{ color: '#fff', bgcolor: h.color, fontWeight: 700 }}
                                                label={h.label}
                                                title={l.stale ? `آخر قراءة ${clock(l.lastSeenAt)}` : undefined} />
                                        </TableCell>
                                        <TableCell align="right">{l.capacityMbps ? `${l.capacityMbps}M` : '—'}</TableCell>
                                        <TableCell align="right" sx={{ direction: 'ltr' }}>
                                            {l.txMbps != null || l.rxMbps != null ? `${l.txMbps ?? 0}/${l.rxMbps ?? 0}` : '—'}
                                        </TableCell>
                                        <TableCell align="right">
                                            {l.utilizationPercent == null ? '—' : (
                                                <Box display="flex" alignItems="center" gap={1} justifyContent="flex-end">
                                                    <Box sx={{ flex: 'none', width: 52, height: 6, borderRadius: 3, bgcolor: 'divider', overflow: 'hidden' }}>
                                                        <Box sx={{ width: `${Math.min(100, l.utilizationPercent)}%`, height: '100%', bgcolor: h.color }} />
                                                    </Box>
                                                    <Typography variant="caption">{l.utilizationPercent}%</Typography>
                                                </Box>
                                            )}
                                        </TableCell>
                                    </TableRow>
                                );
                            })}
                        </TableBody>
                    </Table>
                </Paper>
            </Box>

            <Paper sx={{ borderRadius: 3, overflow: 'hidden' }}>
                <Box p={2} pb={1} display="flex" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
                    <Box>
                        <Typography variant="subtitle1" fontWeight={700}>أعلى المستهلكين</Typography>
                        <Typography variant="caption" color="text.secondary">
                            المتوسط على زمن اتصال المشترك نفسه لا على زمن النافذة، والذروة أرفع جلسةٍ له
                        </Typography>
                    </Box>
                    <Box display="flex" alignItems="center" gap={1}>
                        {top?.truncated && <Chip size="small" color="warning" label="النافذة أضخم من السقف — ضيّقها" />}
                        <Chip size="small" variant="outlined" icon={<CsvIcon />} label="تصدير CSV" onClick={exportTop} />
                    </Box>
                </Box>
                <Table size="small">
                    <TableHead>
                        <TableRow>
                            <TableCell>المشترك</TableCell>
                            <TableCell>الراوتر / البرج</TableCell>
                            <TableCell align="right">الاستهلاك</TableCell>
                            <TableCell align="right">اتصال</TableCell>
                            <TableCell align="right">متوسط</TableCell>
                            <TableCell align="right">ذروة</TableCell>
                            <TableCell align="center">الحدّ</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {rows.length === 0 ? (
                            <TableRow><TableCell colSpan={7} align="center" sx={{ py: 3 }}>{top?.note ?? 'لا استهلاكاً مسجّلاً'}</TableCell></TableRow>
                        ) : rows.map((r) => (
                            <TableRow key={r.username} hover>
                                <TableCell>
                                    <Typography variant="body2" fontWeight={600}>
                                        {r.clientId
                                            ? <Link component="button" underline="hover" onClick={() => navigate(`/clients/${r.clientId}/overview`)}>
                                                {r.fullName || r.username}
                                            </Link>
                                            : <em style={{ opacity: .6 }}>{r.fullName || `جلسة بلا بطاقة · ${r.username}`}</em>}
                                    </Typography>
                                    <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                        {r.username}{r.phone ? ` · ${r.phone}` : ''}
                                    </Typography>
                                </TableCell>
                                <TableCell>
                                    <Typography variant="body2">{r.nasName || r.nasIp || '—'}</Typography>
                                    {r.towerName && <Typography variant="caption" color="text.secondary" display="block">{r.towerName}</Typography>}
                                </TableCell>
                                <TableCell align="right">
                                    <Tooltip title={`${r.gb} غيغابايت · ${r.sessions} جلسة`}>
                                        <span>{r.bytesHuman}</span>
                                    </Tooltip>
                                </TableCell>
                                <TableCell align="right">{r.activeMinutes ? `${r.activeMinutes} د` : '—'}</TableCell>
                                <TableCell align="right">{mbps(r.avgMbps)}</TableCell>
                                <TableCell align="right" sx={{ fontWeight: 600 }}>{mbps(r.peakMbps)}</TableCell>
                                <TableCell align="center">
                                    <Chip size="small" variant="outlined"
                                        color={r.overPlan ? 'warning' : 'default'}
                                        label={r.planLimitMbps ? `${r.planLimitMbps}M${r.overPlan ? ' · فوق الحدّ' : ''}` : (r.planSpeed || 'بلا حدّ')} />
                                </TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
            </Paper>
        </Box>
    );
}

function Stat({ label, value, sub, color }: any) {
    return (
        <Card variant="outlined" sx={{ borderRadius: 3 }}>
            <CardContent sx={{ py: 1.5, '&:last-child': { pb: 1.5 } }}>
                <Typography variant="overline" color="text.secondary">{label}</Typography>
                <Typography variant="h5" fontWeight={800} color={color === 'default' ? 'text.primary' : `${color}.main`}>{value}</Typography>
                {sub && <Typography variant="caption" color="text.secondary" display="block">{sub}</Typography>}
            </CardContent>
        </Card>
    );
}

// ==================== الخريطة ====================

const W = 1000;
const H = 620;
const PAD = 54;

function NetworkMap({ data, loading, reload, navigate }: any) {
    const [selected, setSelected] = useState<number | null>(null);

    if (loading && !data) return <LinearProgress />;
    if (!data) return <Alert severity="info">لا بيانات خريطة</Alert>;

    const towers: any[] = data.towers ?? [];
    const unlocated: any[] = data.unlocated ?? [];
    const edges: any[] = data.links ?? [];
    const s = data.stats ?? {};
    const byId = new Map(towers.map((t) => [t.id, t]));
    const sel = selected == null ? null : byId.get(selected) ?? null;

    return (
        <Box>
            {data.bounds == null && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                    لا برج واحد بإحداثيات — الخريطة تحتاج خط العرض والطول في «الأبراج وتقرير 360».
                </Alert>
            )}
            <Box display="grid" gap={2} gridTemplateColumns={{ xs: '1fr', lg: '2fr 1fr' }}>
                <Paper sx={{ p: 1, borderRadius: 3, overflow: 'hidden' }}>
                    <Box p={1.5} display="flex" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
                        <Box display="flex" gap={1} flexWrap="wrap">
                            <Chip size="small" icon={<TowerIcon />} label={`${s.towers ?? 0} برجاً`} variant="outlined" />
                            <Chip size="small" label={`${s.located ?? 0} على الخريطة`} variant="outlined" />
                            <Chip size="small" color={s.unlocated ? 'warning' : 'default'}
                                label={`${s.unlocated ?? 0} بلا إحداثيات`} variant="outlined" />
                            <Chip size="small" label={`${s.onlineRouters ?? 0}/${s.routers ?? 0} راوتراً حياً`} variant="outlined" />
                            <Chip size="small" color={s.downLinks ? 'error' : 'default'}
                                label={`${s.downLinks ?? 0} وصلة ساقطة من ${s.links ?? 0}`} variant="outlined" />
                            <Chip size="small" label={`${s.onlineSessions ?? 0} جلسة حيّة`} variant="outlined" />
                        </Box>
                        <IconButton size="small" onClick={reload}><RefreshIcon fontSize="small" /></IconButton>
                    </Box>
                    <MapSvg towers={towers} edges={edges} bounds={data.bounds} selected={selected} onSelect={setSelected} />
                    <Box px={2} pb={1} display="flex" gap={1.5} flexWrap="wrap">
                        {['up', 'down', 'saturated', 'degraded', 'stale', 'empty'].map((k) => (
                            <Box key={k} display="flex" alignItems="center" gap={.5}>
                                <Box sx={{ width: 10, height: 10, borderRadius: '50%', bgcolor: HEALTH[k].color }} />
                                <Typography variant="caption" color="text.secondary">{HEALTH[k].label}</Typography>
                            </Box>
                        ))}
                        <Typography variant="caption" color="text.secondary">· حجم الدائرة بعدد الجلسات الحيّة · المتقطّع = وصلة احتياطية</Typography>
                    </Box>
                </Paper>

                <Box display="grid" gap={2} alignContent="start">
                    {sel ? <TowerCard tower={sel} edges={edges.filter((e) => e.fromTowerId === sel.id || e.toTowerId === sel.id)} navigate={navigate} />
                        : <Paper sx={{ p: 2, borderRadius: 3 }}>
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>اختر برجاً من الخريطة</Typography>
                            <Typography variant="body2" color="text.secondary">
                                كل دائرةٍ برجٌ له إحداثيات؛ داخلها راوتراته وما عليه الآن من جلسات. الدوائر الصغيرة المتلاصقة
                                تعني أبراجاً متقاربة جغرافياً، لا خطأً في الحساب.
                            </Typography>
                        </Paper>}

                    {unlocated.length > 0 && (
                        <Paper sx={{ p: 2, borderRadius: 3 }}>
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>
                                أبراج بلا إحداثيات ({unlocated.length})
                            </Typography>
                            <Typography variant="caption" color="text.secondary" display="block" mb={1}>
                                موجودة في الجرد لكنها لا تظهر على الخريطة — لا تُخفى، بل تُنتظر
                            </Typography>
                            {unlocated.map((u: any) => {
                                const h = HEALTH[u.health] ?? HEALTH.unknown;
                                return (
                                    <Box key={u.id} display="flex" justifyContent="space-between" alignItems="center" py={.5}>
                                        <Box display="flex" alignItems="center" gap={1}>
                                            <Box sx={{ width: 8, height: 8, borderRadius: '50%', bgcolor: h.color }} />
                                            <Link component="button" variant="body2" underline="hover" onClick={() => navigate('/towers')}>
                                                {u.name}
                                            </Link>
                                        </Box>
                                        <Typography variant="caption" color="text.secondary">
                                            {u.routers} راوتر · {u.onlineSessions} جلسة
                                        </Typography>
                                    </Box>
                                );
                            })}
                        </Paper>
                    )}
                </Box>
            </Box>
        </Box>
    );
}

function MapSvg({ towers, edges, bounds, selected, onSelect }: any) {
    // الخريطةُ تُرسم بـ SVG لا بـ sx، فالألوانُ تُسحب من السمة يدوياً وإلا بقيت فاتحةً في الوضع الداكن
    const theme = useTheme();
    const pts = useMemo(() => {
        const p = new Map<number, { x: number; y: number }>();
        if (!bounds) return p;
        let { minLat, maxLat, minLng, maxLng } = bounds;
        // برجٌ واحد أو اثنان متطابقان: لا مدى تُقسم عليه المسافة، فيُوسَّط ويُمنح امتداداً
        if (maxLat - minLat < 1e-9) { minLat -= 0.02; maxLat += 0.02; }
        if (maxLng - minLng < 1e-9) { minLng -= 0.02; maxLng += 0.02; }
        const sx = (W - 2 * PAD) / (maxLng - minLng);
        const sy = (H - 2 * PAD) / (maxLat - minLat);
        // مقياسٌ واحد للعرض والارتفاع: لولاها تمدّدت سوريا عمودياً حين تتباعد أبراجها شرقاً
        const scale = Math.min(sx, sy);
        const offX = (W - (maxLng - minLng) * scale) / 2;
        const offY = (H - (maxLat - minLat) * scale) / 2;
        for (const t of towers) {
            p.set(t.id, {
                x: offX + (t.lng - minLng) * scale,
                y: H - (offY + (t.lat - minLat) * scale),
            });
        }
        return p;
    }, [towers, bounds]);

    if (!bounds || pts.size === 0) {
        return (
            <Box sx={{ height: 340, display: 'grid', placeItems: 'center', color: 'text.secondary' }}>
                <Typography variant="body2">لا شيء يُرسم بعد — أضِف إحداثيات الأبراج</Typography>
            </Box>
        );
    }

    const drawn = edges.filter((e: any) => pts.has(e.fromTowerId) && pts.has(e.toTowerId));
    const orphan = edges.length - drawn.length;

    return (
        <Box component="svg" viewBox={`0 0 ${W} ${H}`}
            sx={{ width: '100%', height: 'auto', display: 'block', bgcolor: alpha(theme.palette.text.primary, theme.palette.mode === 'light' ? 0.03 : 0.05) }}>
            {Array.from({ length: 5 }).map((_, i) => (
                <line key={`gx${i}`} x1={PAD + i * 18} y1={0} x2={PAD + i * 18} y2={H} stroke={theme.palette.text.primary} strokeOpacity={theme.palette.mode === 'light' ? 0.06 : 0.14} />
            ))}
            {drawn.map((e: any) => {
                const a = pts.get(e.fromTowerId)!;
                const b = pts.get(e.toTowerId)!;
                const h = HEALTH[e.health] ?? HEALTH.unknown;
                return (
                    <Tooltip key={e.id} title={`${e.name} — ${h.label}${e.utilizationPercent != null ? ` · ${e.utilizationPercent}%` : ''}`}>
                        <line x1={a.x} y1={a.y} x2={b.x} y2={b.y}
                            stroke={h.color} strokeWidth={e.isBackup ? 2 : 3.5}
                            strokeDasharray={e.isBackup ? '7 5' : undefined}
                            strokeOpacity={e.health === 'stale' ? .45 : .85} />
                    </Tooltip>
                );
            })}
            {towers.map((t: any) => {
                const p = pts.get(t.id)!;
                const h = HEALTH[t.health] ?? HEALTH.unknown;
                const r = 11 + Math.min(15, Math.sqrt(Math.max(0, t.onlineSessions)) * 3.2);
                const on = selected === t.id;
                return (
                    <g key={t.id} onClick={() => onSelect(on ? null : t.id)} style={{ cursor: 'pointer' }}>
                        <Tooltip title={`${t.name} — ${h.label} · ${t.onlineSessions} جلسة · ${(t.routers ?? []).length} راوتر`}>
                            <>
                                {on && <circle cx={p.x} cy={p.y} r={r + 7} fill="none" stroke={h.color} strokeWidth={2} strokeOpacity={.5} />}
                                <circle cx={p.x} cy={p.y} r={r} fill={h.color} fillOpacity={t.isActive === false ? .35 : .85}
                                    stroke={on ? theme.palette.text.primary : theme.palette.background.paper} strokeWidth={on ? 2.5 : 1.5} />
                                <text x={p.x} y={p.y + 4} textAnchor="middle" fontSize={11} fontWeight={700} fill="#fff">
                                    {t.onlineSessions || ''}
                                </text>
                                <text x={p.x} y={p.y + r + 14} textAnchor="middle" fontSize={12} fill={theme.palette.text.primary}>{t.name}</text>
                            </>
                        </Tooltip>
                    </g>
                );
            })}
            {orphan > 0 && (
                <text x={PAD} y={H - 16} fontSize={13} fill={theme.palette.warning.dark}>
                    {orphan} وصلة بين أبراج بلا إحداثيات — لا تُرسم ولا تُلغى
                </text>
            )}
        </Box>
    );
}

function TowerCard({ tower, edges, navigate }: any) {
    const h = HEALTH[tower.health] ?? HEALTH.unknown;
    return (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={1}>
                <Typography variant="subtitle1" fontWeight={800}>{tower.name}</Typography>
                <Chip size="small" sx={{ color: '#fff', bgcolor: h.color, fontWeight: 700 }} label={h.label} />
            </Box>
            <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr', textAlign: 'start' }}>
                {[tower.code, tower.region, `${Number(tower.lat).toFixed(5)}, ${Number(tower.lng).toFixed(5)}`]
                    .filter(Boolean).join(' · ')}
            </Typography>
            <Divider sx={{ my: 1.5 }} />
            <Box display="grid" gridTemplateColumns="1fr 1fr" gap={1} mb={1.5}>
                <Kv icon={<SpeedIcon />} label="جلسات حيّة" value={tower.onlineSessions} />
                <Kv icon={<PersonIcon />} label="مستخدمون" value={tower.onlineUsers} />
                <Kv icon={<CableIcon />} label="وصلات" value={tower.linkCount} />
                <Kv label="استهلاك ٢٤س" value={tower.bytes24h} />
            </Box>
            <Typography variant="overline" color="text.secondary">راوترات البرج</Typography>
            {(tower.routers ?? []).length === 0 ? (
                <Typography variant="body2" color="text.secondary">لا راوتر مربوطاً بهذا البرج في الجرد</Typography>
            ) : tower.routers.map((r: any) => (
                <Box key={r.id} display="flex" justifyContent="space-between" alignItems="center" py={.5}>
                    <Box>
                        <Typography variant="body2">{r.name}</Typography>
                        <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr', display: 'block' }}>
                            {r.managementIp || 'بلا عنوان'}
                        </Typography>
                    </Box>
                    <Box display="flex" gap={.5} alignItems="center">
                        {r.cpu != null && <Chip size="small" variant="outlined" label={`CPU ${r.cpu}%`} />}
                        {r.memory != null && <Chip size="small" variant="outlined" label={`RAM ${r.memory}%`} />}
                        <Chip size="small" color={r.status === 'Online' ? 'success' : r.status === 'Offline' ? 'error' : 'default'}
                            label={r.stale ? `${r.status || '—'} · قديم` : (r.status || '—')} />
                    </Box>
                </Box>
            ))}
            {edges.length > 0 && (
                <>
                    <Divider sx={{ my: 1.5 }} />
                    <Typography variant="overline" color="text.secondary">الوصلات</Typography>
                    {edges.map((e: any) => {
                        const eh = HEALTH[e.health] ?? HEALTH.unknown;
                        return (
                            <Box key={e.id} display="flex" justifyContent="space-between" py={.5}>
                                <Typography variant="body2">{e.name}{e.isBackup ? ' (احتياط)' : ''}</Typography>
                                <Box display="flex" gap={1} alignItems="center">
                                    <Typography variant="caption" color="text.secondary">
                                        {e.utilizationPercent != null ? `${e.utilizationPercent}%` : '—'}
                                    </Typography>
                                    <Chip size="small" sx={{ color: '#fff', bgcolor: eh.color }} label={eh.label} />
                                </Box>
                            </Box>
                        );
                    })}
                </>
            )}
            <Box mt={1.5} display="flex" gap={1}>
                <Chip size="small" variant="outlined" label="تقرير البرج 360" onClick={() => navigate('/towers')} />
                <Chip size="small" variant="outlined" label="جلسات البرج" onClick={() => navigate('/radius-sessions')} />
            </Box>
        </Paper>
    );
}

function Kv({ icon, label, value }: any) {
    return (
        <Box display="flex" alignItems="center" gap={1}>
            {icon}
            <Box>
                <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
                <Typography variant="body2" fontWeight={700}>{value ?? 0}</Typography>
            </Box>
        </Box>
    );
}

function exportTop(top: any, hours: number) {
    const rows: any[] = top?.rows ?? [];
    const head = ['username', 'fullName', 'phone', 'nasName', 'towerName', 'sessions', 'activeMinutes',
        'bytesIn', 'bytesOut', 'avgMbps', 'peakMbps', 'planLimitMbps', 'overPlan'];
    const esc = (v: any) => `"${String(v ?? '').replace(/"/g, '""')}"`;
    const csv = '\uFEFF' + [head.join(','), ...rows.map((r) => head.map((k) => esc(r[k])).join(','))].join('\r\n');
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = `top-consumers-${hours}h.csv`;
    a.click();
    URL.revokeObjectURL(url);
}
