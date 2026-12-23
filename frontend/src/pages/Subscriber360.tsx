import { useCallback, useEffect, useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';

import {
    Alert, Avatar, Box, Button, Card, CardContent, Chip, CircularProgress, Dialog,
    DialogActions, DialogContent, DialogTitle, Divider, FormControlLabel, Grid, LinearProgress,
    Paper, Stack, Switch, Tab, Tabs, Table, TableBody, TableCell, TableHead, TableRow,
    TextField, Tooltip, Typography,
} from '@mui/material';

import {
    CellTower as TowerIcon, Edit as EditIcon, FlashOff as FlashOffIcon, Speed as SpeedIcon,
    Bolt as BoltIcon, Wifi as WifiIcon, AccountBalanceWallet as WalletIcon,
    History as UndoRenewIcon, Person as PersonIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';
import SpeedBoostDialog from '../components/SpeedBoostDialog';
import UndoRenewalDialog from '../components/UndoRenewalDialog';
import { onlineColors, onlineLabels, onlineNote, onlineTone, towerClockText, towerStateColors, towerStateLabels, towerStateOf, usageText } from '../services/liveState';
import { lira } from '../services/money';
import InlineError from '../components/InlineError';

interface Overview {
    client: {
        id: number; username: string; fullName?: string; phone?: string; status?: string;
        address?: string; city?: string; area?: string; paymentStatus?: string;
        mikroTikServerId?: number | null; createdAt?: string;
    };
    subscription?: {
        id: number; planName?: string; planSpeed?: string; planPrice?: number;
        startDate?: string; endDate?: string; isActive?: boolean; status?: string;
        daysRemaining?: number;
    } | null;
    reseller?: { id: number; name: string; phone?: string; balance?: number } | null;
    invoices: any[];
    payments: any[];
    tickets: any[];
    cpes: any[];
    // البرجُ صاحبُ الإشارةِ: −78 dBm بلا ساعةِ صاحبِها رقمٌ طليقٌ لا قياسٌ.
    towers: { id: number; name?: string; telemetry?: any }[];
    addresses: any[];
}

// وجهةُ الطلبِ: سيرفرٌ مربوطٌ في البطاقةِ، أو راوترُ الجلسةِ الحيّةِ الذي تعرفُهُ الخلفيةُ
// من radacct، أو لا واحدَ. كانَ الربطُ هو المقياسَ وحدَهُ، فأُطفِئتْ أزرارُ مشترِكٍ
// يسحبُ البياناتِ الآنَ — ومنعُ الكتابةِ في radreply عندَ عدمِ الربطِ يمنعُ عملاً لا
// يحتاجُ راوتراً. الشفافيةُ هنا نصٌّ يقولُ للموظفِ أينَ سيُكتَبُ الحدُّ.
type ControlTarget = 'server' | 'session' | 'none';

const disconnectNote: Record<ControlTarget, string> = {
    server: 'فصل الجلسة عبر MikroTik المرتبط',
    session: 'فصلُ الجلسةِ عبرَ راوترِ الجلسةِ الحيّةِ — البطاقةُ غيرُ مربوطةٍ بسيرفرٍ',
    none: 'لا سيرفرَ مربوطٌ ولا جلسةٌ حيّةٌ — لا راوترَ يصلُ إليهِ الفصلُ',
};

const speedNote: Record<ControlTarget, string> = {
    server: 'يُعدّل البروفيل على السيرفر المرتبط ثم يُعيد الجلسة عند التفعيل الفوري.',
    session: 'يُعلَنُ البروفيلُ في RADIUS ويُقطَعُ راوترُ الجلسةِ الحيّةِ؛ البطاقةُ غيرُ مربوطةٍ بسيرفرٍ.',
    none: 'يُعلَنُ البروفيلُ في RADIUS وحدَهُ إذ لا راوترَ مربوطٌ ولا جلسةٌ — لا حدَّ على السلكِ قبلَ أولِ اتصالٍ.',
};

interface LiveStats {
    isOnline?: boolean;
    onlineUnknown?: boolean;
    onlineNote?: string;
    onlineIp?: string;
    uptime?: string;
    callerId?: string;
    downloadSpeed?: string;
    uploadSpeed?: string;
    sessionUsageHuman?: string;
    totalUsageHuman?: string;
    radUsageRead?: boolean;
    connectedDevicesEstimate?: number;
    devicesEstimateRead?: boolean;
    trafficRead?: boolean;
    trafficInterface?: string;
    configuredRate?: string;
    quotaLimitBytes?: number | null;
    quotaUsedBytes?: number | null;
    quotaHuman?: string;
    quotaPercent?: number | null;
    quotaCutAt?: string | null;
    quotaCheckedAt?: string | null;
}

const fmtDate = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleDateString('ar-SY');
};
const fmtDateTime = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};
const payChip = (status?: string, isPaid?: boolean) => {
    const v = (status || (isPaid ? 'Paid' : 'Unpaid')).toLowerCase();
    if (v === 'paid') return { color: 'success' as const, label: 'مدفوعة' };
    if (v === 'partial' || v === 'partially') return { color: 'warning' as const, label: 'جزئية' };
    if (v === 'cancelled' || v === 'void') return { color: 'default' as const, label: 'ملغاة' };
    return { color: 'error' as const, label: 'غير مدفوعة' };
};

export default function Subscriber360() {
    const ask = useConfirm();
    const { id } = useParams();
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();

    const [data, setData] = useState<Overview | null>(null);
    const [live, setLive] = useState<LiveStats | null>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [tab, setTab] = useState(0);
    const [busy, setBusy] = useState('');

    const [speedOpen, setSpeedOpen] = useState(false);
    const [speedForm, setSpeedForm] = useState({ profile: '', applyNow: true });

    const [boosts, setBoosts] = useState<any[]>([]);
    const [boostActive, setBoostActive] = useState<any>(null);
    const [boostOpen, setBoostOpen] = useState(false);
    const [boostBusy, setBoostBusy] = useState(false);
    // التراجعُ عن تجديدٍ يفتحُ من بطاقةِ المشتركِ نفسِها: الخطأُ يظهرُ حيث يُقرأُ
    // التاريخُ، لا في قائمةٍ لا تعرفُ أيَّ تجديدٍ كانَ بالخطأِ.
    const [renewalsOpen, setRenewalsOpen] = useState(false);

    const clientId = Number(id);
    const canRadius = isAdmin || hasPermission('radius.view');
    const canBoost = isAdmin || hasPermission('radius.boost');

    const load = useCallback(async () => {
        try {
            setError('');
            const res = await api.get(`/subscribers/${clientId}/overview`);
            setData(res?.data?.data ?? null);
        } catch (e: any) {
            setError(
                e?.response?.status === 404
                    ? 'لم يتم العثور على هذا المشترك'
                    : e?.response?.status === 403
                        ? 'لا تملك صلاحية عرض بطاقة المشترك'
                        : e?.response?.data?.message || 'فشل تحميل البطاقة'
            );
        } finally {
            setLoading(false);
        }
    }, [clientId]);

    const loadLive = useCallback(async () => {
        try {
            const res = await api.get(`/clients/${clientId}/live-stats`);
            setLive(res?.data?.data ?? null);
            noteRead('الجلسة الحيّة');
        } catch (err) {
            noteUnread('الجلسة الحيّة', err);
        }
    }, [clientId]);

    const loadBoosts = useCallback(async () => {
        try {
            const res = await api.get('/radius/speed-boosts', { params: { clientId, pageSize: 50 } });
            setBoosts(res?.data?.data?.data ?? []);
            noteRead('سجل رفع السرعة');
        } catch (err) {
            // عدُّ السجلِ في عنوانِ التبويبةِ عددٌ يُبنى عليهِ «لم يرفعْ بعدَ» — لا صمتٌ.
            noteUnread('سجل رفع السرعة', err);
            setBoosts([]);
        }
        try {
            const res = await api.get(`/radius/speed-boosts/active/${clientId}`);
            setBoostActive(res?.data?.data ?? null);
            noteRead('الرفعُ الساري');
        } catch (err) {
            // لا شيءَ هنا يفتحُ زرَّ «بيع رفع سرعة»: الرفعُ الساري يُباعُ مرتينِ إن
            // لم تُسمَّ الرحلةُ التي لم تصلْ.
            noteUnread('الرفعُ الساري', err);
            setBoostActive(null);
        }
    }, [clientId]);

    useEffect(() => {
        load();
        loadLive();
        // بطاقةُ مشتركٍ واحدةٍ كانت تفتحُ كلَّ خمسَ عشرةَ ثانيةً رحلةَ live-stats،
        // وتلكَ الرحلةُ تقرأُ جدولَ الجلساتِ كلَّه: فلا تُفتَح والناظرُ في تبويبٍ آخر.
        return startIdlePoll(loadLive, 15000);
    }, [load, loadLive]);

    useEffect(() => { if (canRadius) loadBoosts(); }, [canRadius, loadBoosts]);

    useEffect(() => {
        if (!notice) return;
        const t = setTimeout(() => setNotice(''), 5000);
        return () => clearTimeout(t);
    }, [notice]);

    // الشاشةُ كانتْ تقرأُ النجاحَ لا البطاقةَ: إن قالَ الردُّ «لم يُمحَ الرفضُ» أو
    // «بقِيَ سطرُ الجلسةِ مفتوحاً» فليسَ أخضرَ، واليتيمُ في الشبكةِ لا تُمسكُهُ هذهِ الشاشةُ.
    // Survived = تسرُّبٌ معروفٌ: الجلسةُ على الراوترِ لم تُقفَلْ والبطاقةُ تغيَّرتْ،
    // فهو أحمرُ لا أخضرُ. أما Unknown فتقولُهُ الجملةُ نفسُها بلا إنذارٍ، لأنَّ راوتراً
    // غيرَ مسجَّلٍ لا حيلةَ للموظفِ فيه الآنَ.
    // «change-speed» يردُّ حالتَ الجلسةِ تحتَ اسمٍ غيرِ اسمِ الرفعِ (pppSessionState)،
    // فقراءتُها هنا كانت عمياءَ: السقفُ كُتِبَ والجلسةُ على القديمِ والشاشةُ خضراءُ.
    // وrateWritten=false تعني أنَّ radreply رفضَ القيمةَ، فلا سقفَ لمن يسألُ RADIUSَ.
    const cardIncomplete = (d: any) =>
        d?.radiusEnabled === false || d?.radiusDisabled === false ||
        d?.radiusDateApplied === false || d?.radacctClosed === false ||
        d?.rateWritten === false ||
        d?.sessionState === 'Survived' || d?.pppSessionState === 'Survived';

    const act = async (label: string, fn: () => Promise<any>) => {
        setBusy(label);
        try {
            setError('');
            const res = await fn();
            const payload = res?.data?.data ?? {};
            const text = payload.message || res?.data?.message || label;
            if (cardIncomplete(payload)) setError(text);
            else setNotice(text);
            await load();
            await loadLive();
        } catch (e: any) {
            setError(e?.response?.data?.message || `${label} failed`);
        } finally {
            setBusy('');
        }
    };

    const disconnect = () =>
        act('تم إرسال طلب الفصل', () =>
            api.post('/device-control/disconnect', {
                username: data?.client?.username,
                mikroTikDeviceId: data?.client?.mikroTikServerId ?? null,
            }));

    const applySpeed = async () => {
        const profile = speedForm.profile.trim();
        if (!profile) return;
        await act(`تم تعيين الباقة ${profile}`, () =>
            api.post('/device-control/change-speed', {
                username: data?.client?.username,
                profile,
                mikroTikDeviceId: data?.client?.mikroTikServerId ?? null,
                applyNow: speedForm.applyNow,
            }));
        setSpeedOpen(false);
    };

    const renew = () => act('تم تجديد الاشتراك بنفس الباقة', () => api.post(`/clients/${clientId}/renew`));
    const suspend = () => act('تم تعليق المشترك', () => api.post(`/clients/${clientId}/suspend`));
    const activate = () => act('تم تفعيل المشترك', () => api.post(`/clients/${clientId}/activate`));

    const cancelBoost = async (b: any) => {
        if (!(await ask(`إلغاء الرفع ${b.toRate} ورجوع الحدّ إلى ${b.fromRate}؟\nالمبلغ المقبوض لا يُردّ — الإلغاء يمسّ الحدّ لا المحاسبة.`, { danger: true }))) return;
        setBoostBusy(true);
        try {
            const res = await api.post(`/radius/speed-boosts/${b.id}/cancel`);
            const payload = res?.data?.data ?? {};
            const text = res?.data?.message || 'تم إلغاء الرفع';
            // رُجِعَ السقفُ في radreply وجلستُهُ لم تُقطَعْ := المشترِكُ ما زالَ على
            // السرعةِ المرفوعَةِ التي انتهتْ. أخضرٌ هنا يعني تسرّبًا لا يُرى.
            if (payload.sessionState === 'Survived' || payload.sessionState === 'Unknown') setError(text);
            else setNotice(text);
            await loadBoosts();
            await loadLive();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل إلغاء الرفع');
        } finally {
            setBoostBusy(false);
        }
    };

    if (loading) {
        return (
            <Box sx={{ p: 8, display: 'flex', justifyContent: 'center' }}>
                <CircularProgress />
            </Box>
        );
    }

    if (!data) {
        return (
            <Box sx={{ direction: 'rtl', p: 3 }}>
                <Alert severity="error" sx={{ mb: 2 }}>{error || 'لا توجد بيانات'}</Alert>
                <Button variant="outlined" onClick={() => navigate('/clients')}>رجوع لقائمة المشتركين</Button>
            </Box>
        );
    }

    const { client, subscription, reseller, invoices, payments, tickets, cpes, towers, addresses } = data;
    const canDevice = isAdmin;                                   // /api/device-control → Roles=Admin
    const canRenew = isAdmin || hasPermission('clients.renew');
    const canSuspend = isAdmin || hasPermission('clients.suspend') || hasPermission('clients.activate');
    const canUndoRenewals = isAdmin || hasPermission('clients.renew.undo');
    const hasServer = !!client.mikroTikServerId;
    const days = subscription?.daysRemaining ?? null;
    const onlineState = onlineTone(live);
    const controlTarget: ControlTarget = hasServer ? 'server' : onlineState === 'online' ? 'session' : 'none';

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1280, mx: 'auto' }}>
            {/* رأس البطاقة */}
            <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                <Stack direction="row" spacing={2} alignItems="center" sx={{ flexWrap: 'wrap', gap: 2 }}>
                    <Avatar sx={{ bgcolor: onlineState === 'online' ? 'success.main' : 'grey.500' }}>
                        <PersonIcon />
                    </Avatar>
                    <Box sx={{ minWidth: 220 }}>
                        <Typography variant="h6" fontWeight={800}>{client.fullName || client.username}</Typography>
                        <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr', textAlign: 'start' }}>
                            {client.username}
                        </Typography>
                    </Box>
                    <Tooltip title={onlineNote(live)}>
                        <Chip
                            size="small"
                            color={onlineColors[onlineState]}
                            icon={<WifiIcon />}
                            label={onlineLabels[onlineState]}
                        />
                    </Tooltip>
                    {client.status && <Chip size="small" variant="outlined" label={`الحالة: ${client.status}`} />}
                    {client.paymentStatus && (
                        <Chip
                            size="small"
                            color={String(client.paymentStatus).toLowerCase() === 'paid' ? 'success' : 'warning'}
                            label={`الدفع: ${client.paymentStatus}`}
                        />
                    )}
                    {client.phone && (
                        <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr' }}>
                            {client.phone}
                        </Typography>
                    )}
                    <Box sx={{ flexGrow: 1 }} />
                    <Stack direction="row" spacing={1} sx={{ flexWrap: 'wrap', gap: 1 }}>
                        <Button size="small" startIcon={<EditIcon />} onClick={() => navigate(`/clients/edit/${client.id}`)}>
                            تعديل
                        </Button>
                        {canUndoRenewals && (
                            <Button size="small" variant="outlined" color="warning"
                                startIcon={<UndoRenewIcon />}
                                onClick={() => setRenewalsOpen(true)}>
                                تراجعٌ عن تجديدٍ
                            </Button>
                        )}
                        {canDevice && (
                            <>
                                <Tooltip title={disconnectNote[controlTarget]}>
                                    <span>
                                        <Button
                                            size="small" color="warning" variant="outlined"
                                            startIcon={<FlashOffIcon />}
                                            disabled={controlTarget === 'none' || busy === 'تم إرسال طلب الفصل'}
                                            onClick={disconnect}
                                        >فصل</Button>
                                    </span>
                                </Tooltip>
                                <Tooltip title={speedNote[controlTarget]}>
                                    <span>
                                        <Button
                                            size="small" variant="outlined" startIcon={<SpeedIcon />}
                                            onClick={() => setSpeedOpen(true)}
                                        >تغيير السرعة</Button>
                                    </span>
                                </Tooltip>
                            </>
                        )}
                        {canBoost && (
                            <Tooltip title={boostActive ? 'لديه رفعٌ سارٍ — ألغِه قبل أن تبيع غيره' : 'رفع سرعة مدفوع لمدّة'}>
                                <span>
                                    <Button size="small" variant="outlined" color="secondary" startIcon={<BoltIcon />}
                                        onClick={() => setBoostOpen(true)}>رفع سرعة</Button>
                                </span>
                            </Tooltip>
                        )}
                    </Stack>
                </Stack>
                {(client.address || client.city || client.area) && (
                    <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                        {[client.area, client.city, client.address].filter(Boolean).join(' — ')}
                    </Typography>
                )}
            </Paper>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {notice && <Alert severity="success" sx={{ mb: 2 }}>{notice}</Alert>}

            <Grid container spacing={2} sx={{ mb: 2 }}>
                {/* الاشتراك */}
                <Grid item xs={12} md={4}>
                    <Card variant="outlined" sx={{ height: '100%' }}>
                        <CardContent>
                            <Typography variant="overline" color="text.secondary">الاشتراك الحالي</Typography>
                            {subscription ? (
                                <>
                                    <Typography variant="h6" fontWeight={800}>
                                        {subscription.planName || 'باقة غير معروفة'}
                                    </Typography>
                                    <Stack direction="row" spacing={1} sx={{ my: 1, flexWrap: 'wrap', gap: 1 }}>
                                        {subscription.planSpeed && <Chip size="small" label={subscription.planSpeed} />}
                                        {typeof subscription.planPrice === 'number' && (
                                            <Chip size="small" variant="outlined" label={lira(subscription.planPrice)} />
                                        )}
                                        <Chip
                                            size="small"
                                            color={subscription.isActive ? 'success' : 'error'}
                                            label={subscription.isActive ? 'نشط' : 'غير نشط'}
                                        />
                                    </Stack>
                                    <Divider sx={{ my: 1 }} />
                                    <Typography variant="body2">
                                        من {fmtDate(subscription.startDate)} إلى {fmtDate(subscription.endDate)}
                                    </Typography>
                                    {days !== null && (
                                        <>
                                            <LinearProgress
                                                variant="determinate"
                                                value={Math.max(0, Math.min(100, (days / 30) * 100))}
                                                color={days <= 3 ? 'error' : days <= 7 ? 'warning' : 'success'}
                                                sx={{ my: 1, height: 8, borderRadius: 4 }}
                                            />
                                            <Typography variant="body2" color={days <= 3 ? 'error' : 'text.secondary'}>
                                                {days > 0 ? `متبقٍ ${days} يوم` : 'انتهت المدة'}
                                            </Typography>
                                        </>
                                    )}
                                    {(canRenew || canSuspend || canUndoRenewals) && (
                                        <Stack direction="row" spacing={1} sx={{ mt: 1.5, flexWrap: 'wrap' }}>
                                            {canRenew && (
                                            <Button size="small" variant="contained" onClick={renew}
                                                disabled={busy === 'تم تجديد الاشتراك بنفس الباقة'}>تجديد</Button>
                                            )}
                                            {/* الخطأُ يظهرُ عندَ زرِّ التجديدِ نفسِهِ، فيدُ الرجوعِ تُوضَعُ جنبَهُ
                                                لا في رأسِ الصفحةِ حيثُ لا يُفتَرَضُ أن يبحثَ أحد. */}
                                            {canUndoRenewals && (
                                                <Button size="small" variant="outlined" color="warning"
                                                    startIcon={<UndoRenewIcon />}
                                                    onClick={() => setRenewalsOpen(true)}>
                                                    تراجعٌ عن تجديدٍ
                                                </Button>
                                            )}
                                            {canSuspend && (subscription.isActive ? (
                                                <Button size="small" color="warning" variant="outlined" onClick={suspend}
                                                    disabled={busy === 'تم تعليق المشترك'}>تعليق</Button>
                                            ) : (
                                                <Button size="small" color="success" variant="outlined" onClick={activate}
                                                    disabled={busy === 'تم تفعيل المشترك'}>تفعيل</Button>
                                            ))}
                                        </Stack>
                                    )}
                                </>
                            ) : (
                                <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                                    لا يوجد اشتراك مسجّل لهذا المشترك
                                </Typography>
                            )}
                        </CardContent>
                    </Card>
                </Grid>

                {/* الاستهلاك الحيّ */}
                <Grid item xs={12} md={5}>
                    <Card variant="outlined" sx={{ height: '100%' }}>
                        <CardContent>
                            <Stack direction="row" alignItems="center" justifyContent="space-between">
                                <Typography variant="overline" color="text.secondary">الاستهلاك الحيّ</Typography>
                                <Typography variant="caption" color="text.secondary">كل 15 ثانية</Typography>
                            </Stack>
                            {live ? (
                                <Grid container spacing={1.5} sx={{ mt: 0 }}>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">تنزيل</Typography>
                                        {/* «٠ bps» قد تكون رابطاً ساكناً وقد تكون راوترًا صامتًا:
                                            اللوحةُ تسألُ القارئَ ولا تخمِنُ من الرقمِ وحدَه. */}
                                        <Typography variant="h6"
                                            color={live.trafficRead === false ? 'text.secondary' : 'success.main'}>
                                            {live.trafficRead === false ? 'لم تُقرأ' : (live.downloadSpeed || '—')}
                                        </Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">رفع</Typography>
                                        <Typography variant="h6"
                                            color={live.trafficRead === false ? 'text.secondary' : 'info.main'}>
                                            {live.trafficRead === false ? 'لم تُقرأ' : (live.uploadSpeed || '—')}
                                        </Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">جلسة اليوم</Typography>
                                        <Typography variant="body2">{usageText(live, live.sessionUsageHuman)}</Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">استهلاك كلي</Typography>
                                        <Typography variant="body2">{usageText(live, live.totalUsageHuman)}</Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">IP الحالي</Typography>
                                        <Typography variant="body2" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                            {live.onlineIp || '—'}
                                        </Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">مدة الاتصال</Typography>
                                        <Typography variant="body2">{live.uptime || '—'}</Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">Caller-ID</Typography>
                                        <Typography variant="body2" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                            {live.callerId || '—'}
                                        </Typography>
                                    </Grid>
                                    <Grid item xs={6}>
                                        <Typography variant="caption" color="text.secondary">أجهزة متصلة (تقديري)</Typography>
                                        <Typography variant="body2">
                                            {live.devicesEstimateRead === false
                                                ? 'لم تُقرأ قائمة ARP'
                                                : (live.connectedDevicesEstimate ?? '—')}
                                        </Typography>
                                    </Grid>
                                    {(live.quotaLimitBytes ?? 0) > 0 && (
                                        <Grid item xs={12}>
                                            {/* الحصةُ تُقرأُ على دورةِ الاشتراكِ لا على الجلسةِ:
                                                إعادةُ الاتصالِ لا تُرجِعُ شيئاً مما أُكِلَ. */}
                                            <Stack direction="row" alignItems="baseline" spacing={1}>
                                                <Typography variant="caption" color="text.secondary">
                                                    حصةُ البيانات
                                                </Typography>
                                                <Typography variant="body2">
                                                    {live.quotaHuman || '—'}
                                                    {live.quotaPercent != null ? ` · ${live.quotaPercent}%` : ''}
                                                </Typography>
                                            </Stack>
                                            <LinearProgress
                                                variant="determinate"
                                                value={Math.min(100, Math.max(0, live.quotaPercent ?? 0))}
                                                color={
                                                    (live.quotaPercent ?? 0) >= 100
                                                        ? 'error'
                                                        : (live.quotaPercent ?? 0) >= 85
                                                            ? 'warning'
                                                            : 'success'
                                                }
                                                sx={{ mt: 0.5, borderRadius: 2 }}
                                            />
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {live.quotaCutAt
                                                    ? `انتهت الحصةُ وقُطِعَ الاتصالُ ${fmtDateTime(live.quotaCutAt)}`
                                                    : live.quotaUsedBytes == null
                                                        ? 'لم تُقرَأْ دورةُ الاشتراكِ من RADIUS'
                                                        : `آخرُ قياسٍ ${live.quotaCheckedAt ? fmtDateTime(live.quotaCheckedAt) : '—'}`}
                                            </Typography>
                                        </Grid>
                                    )}
                                    {(live.configuredRate || live.trafficInterface) && (
                                        <Grid item xs={12}>
                                            <Chip size="small" variant="outlined"
                                                label={`السرعة المفعّلة: ${live.configuredRate || '—'}`} />
                                            {live.trafficInterface && (
                                                <Chip size="small" sx={{ ml: 1 }}
                                                    label={`الواجهة: ${live.trafficInterface}`} />
                                            )}
                                        </Grid>
                                    )}
                                </Grid>
                            ) : (
                                <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                                    تعذّر قراءة البيانات الحيّة — تحقق من اتصال السيرفر بالمايكروتيك
                                </Typography>
                            )}
                        </CardContent>
                    </Card>
                </Grid>

                {/* الموزع */}
                <Grid item xs={12} md={3}>
                    <Card variant="outlined" sx={{ height: '100%' }}>
                        <CardContent>
                            <Typography variant="overline" color="text.secondary">الموزع المسؤول</Typography>
                            {reseller ? (
                                <>
                                    <Typography variant="h6" fontWeight={800}>{reseller.name}</Typography>
                                    {reseller.phone && (
                                        <Typography variant="body2" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                            {reseller.phone}
                                        </Typography>
                                    )}
                                    <Chip
                                        size="small"
                                        icon={<WalletIcon />}
                                        sx={{ mt: 1 }}
                                        color={(reseller.balance || 0) < 0 ? 'error' : 'success'}
                                        label={`رصيد: ${lira(reseller.balance)}`}
                                    />
                                    <Button size="small" sx={{ mt: 1 }} onClick={() => navigate('/resellers')}>
                                        فتح حساب الموزع
                                    </Button>
                                </>
                            ) : (
                                <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                                    غير مرتبط بموزع
                                </Typography>
                            )}
                        </CardContent>
                    </Card>
                </Grid>
            </Grid>

            {/* التبويبات */}
            <Paper variant="outlined">
                <Tabs value={tab} onChange={(_, v) => setTab(v)} variant="scrollable" allowScrollButtonsMobile>
                    <Tab label={`الفواتير (${invoices?.length ?? 0})`} />
                    <Tab label={`الدفعات (${payments?.length ?? 0})`} />
                    <Tab label={`التذاكر (${tickets?.length ?? 0})`} />
                    <Tab label={`أجهزة وعناوين (${(cpes?.length ?? 0) + (addresses?.length ?? 0)})`} />
                    {canRadius && <Tab label={`رفع السرعة (${boosts.length})`} />}
                </Tabs>
                <Divider />

                <Box sx={{ p: 2 }}>
                    {tab === 0 && (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>رقم الفاتورة</TableCell>
                                    <TableCell>التاريخ</TableCell>
                                    <TableCell>استحقاق</TableCell>
                                    <TableCell align="right">المبلغ</TableCell>
                                    <TableCell align="center">الحالة</TableCell>
                                    <TableCell>ملاحظات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {(invoices ?? []).length === 0 && (
                                    <TableRow><TableCell colSpan={6} align="center">لا فواتير</TableCell></TableRow>
                                )}
                                {(invoices ?? []).map((inv) => {
                                    const c = payChip(inv.status, inv.isPaid);
                                    return (
                                        <TableRow key={inv.id} hover>
                                            <TableCell>{inv.invoiceNumber || `#${inv.id}`}</TableCell>
                                            <TableCell>{fmtDate(inv.date)}</TableCell>
                                            <TableCell>{fmtDate(inv.dueDate)}</TableCell>
                                            <TableCell align="right">{lira(inv.total)}</TableCell>
                                            <TableCell align="center"><Chip size="small" color={c.color} label={c.label} /></TableCell>
                                            <TableCell><Typography variant="caption">{inv.notes || '—'}</Typography></TableCell>
                                        </TableRow>
                                    );
                                })}
                            </TableBody>
                        </Table>
                    )}

                    {tab === 1 && (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>التاريخ</TableCell>
                                    <TableCell align="right">المبلغ</TableCell>
                                    <TableCell>الطريقة</TableCell>
                                    <TableCell>المرجع</TableCell>
                                    <TableCell align="center">الحالة</TableCell>
                                    <TableCell>ملاحظات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {(payments ?? []).length === 0 && (
                                    <TableRow><TableCell colSpan={6} align="center">لا دفعات</TableCell></TableRow>
                                )}
                                {(payments ?? []).map((p) => (
                                    <TableRow key={p.id} hover>
                                        <TableCell>{fmtDateTime(p.date)}</TableCell>
                                        <TableCell align="right">{lira(p.amount)}</TableCell>
                                        <TableCell>{p.paymentMethod || '—'}</TableCell>
                                        <TableCell sx={{ direction: 'ltr' }}>{p.referenceNumber || '—'}</TableCell>
                                        <TableCell align="center">
                                            <Chip size="small" variant="outlined" label={p.status || '—'} />
                                        </TableCell>
                                        <TableCell><Typography variant="caption">{p.notes || '—'}</Typography></TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    )}

                    {tab === 2 && (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>التذكرة</TableCell>
                                    <TableCell>التصنيف</TableCell>
                                    <TableCell align="center">الأولوية</TableCell>
                                    <TableCell align="center">الحالة</TableCell>
                                    <TableCell>التاريخ</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {(tickets ?? []).length === 0 && (
                                    <TableRow><TableCell colSpan={5} align="center">لا تذاكر</TableCell></TableRow>
                                )}
                                {(tickets ?? []).map((t) => (
                                    <TableRow key={t.id} hover>
                                        <TableCell>{t.title}</TableCell>
                                        <TableCell>{t.category || '—'}</TableCell>
                                        <TableCell align="center">
                                            <Chip
                                                size="small"
                                                color={String(t.priority).toLowerCase() === 'high' ? 'error' : 'default'}
                                                label={t.priority || '—'}
                                            />
                                        </TableCell>
                                        <TableCell align="center">
                                            <Chip
                                                size="small"
                                                color={String(t.status).toLowerCase() === 'closed' ? 'default' : 'info'}
                                                label={t.status || '—'}
                                            />
                                        </TableCell>
                                        <TableCell>{fmtDateTime(t.createdAt)}</TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    )}

                    {tab === 3 && (
                        <Grid container spacing={2}>
                            {/* القياسُ منسوبٌ إلى صاحبِهِ: شاشةُ المشتركِ كانت تعرضُ إشارةَ
                                الجهازِ وحدها، فلا يعرفُ القارئُ إن كانَ الرقمُ من دقيقةٍ أو من أربعةِ أيامٍ. */}
                            <Grid item xs={12}>
                                <Typography variant="subtitle2" gutterBottom>الأبراجُ التي تقيسُ هذا المشتركَ</Typography>
                                {(towers ?? []).length === 0 ? (
                                    <Typography variant="body2" color="text.secondary">
                                        لا برجَ مربوطاً بأجهزةِ هذا المشتركِ — الإشارةُ بلا مصدرٍ يُعرَفُ عمرُها.
                                    </Typography>
                                ) : (
                                    <Stack spacing={0.75}>
                                        {(towers ?? []).map((t) => (
                                            <Paper key={t.id} variant="outlined" sx={{ px: 1.25, py: 0.75 }}>
                                                <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
                                                    <TowerIcon fontSize="small" color="action" />
                                                    <Typography variant="body2" fontWeight={700}>{t.name || `برج #${t.id}`}</Typography>
                                                    <Chip size="small"
                                                        color={towerStateColors[towerStateOf(t.telemetry?.state)]}
                                                        label={towerStateLabels[towerStateOf(t.telemetry?.state)]} />
                                                    <Typography variant="caption" color="text.secondary">{towerClockText(t.telemetry)}</Typography>
                                                    <Typography variant="caption" color="text.secondary">
                                                        راوتراتٌ حيةٌ {t.telemetry?.routersOnline ?? 0}/{t.telemetry?.routerCount ?? 0}
                                                    </Typography>
                                                </Stack>
                                            </Paper>
                                        ))}
                                    </Stack>
                                )}
                            </Grid>
                            <Grid item xs={12} md={6}>
                                <Typography variant="subtitle2" gutterBottom>أجهزة CPE</Typography>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>الطراز</TableCell>
                                            <TableCell>البرج</TableCell>
                                            <TableCell>MAC / IP</TableCell>
                                            <TableCell align="center">الإشارة</TableCell>
                                            <TableCell align="center">آخر ظهور</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {(cpes ?? []).length === 0 && (
                                            <TableRow><TableCell colSpan={5} align="center">لا أجهزة مسجّلة</TableCell></TableRow>
                                        )}
                                        {(cpes ?? []).map((c) => (
                                            <TableRow key={c.id} hover>
                                                <TableCell>
                                                    <Stack direction="row" spacing={0.5} alignItems="center">
                                                        <TowerIcon fontSize="small" color="action" />
                                                        <Typography variant="body2">{c.model || `CPE#${c.id}`}</Typography>
                                                    </Stack>
                                                </TableCell>
                                                <TableCell>{c.towerName || '—'}</TableCell>
                                                <TableCell sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                    <Typography variant="caption" display="block">{c.macAddress || '—'}</Typography>
                                                    <Typography variant="caption" display="block">{c.managementIp || '—'}</Typography>
                                                </TableCell>
                                                <TableCell align="center">
                                                    {typeof c.signalLevel === 'number' ? `${Math.round(c.signalLevel)} dBm` : '—'}
                                                </TableCell>
                                                <TableCell align="center">{fmtDateTime(c.lastSeenAt)}</TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            </Grid>
                            <Grid item xs={12} md={6}>
                                <Typography variant="subtitle2" gutterBottom>العناوين الثابتة (IPAM)</Typography>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>العنوان</TableCell>
                                            <TableCell>MAC</TableCell>
                                            <TableCell>الغرض</TableCell>
                                            <TableCell>المجمّع</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {(addresses ?? []).length === 0 && (
                                            <TableRow><TableCell colSpan={4} align="center">لا عناوين محجوزة</TableCell></TableRow>
                                        )}
                                        {(addresses ?? []).map((a) => (
                                            <TableRow key={a.id} hover>
                                                <TableCell sx={{ direction: 'ltr' }}>{a.address}</TableCell>
                                                <TableCell sx={{ direction: 'ltr' }}>{a.macAddress || '—'}</TableCell>
                                                <TableCell>{a.purpose || '—'}</TableCell>
                                                <TableCell>{a.poolName || '—'}</TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            </Grid>
                        </Grid>
                    )}

                    {canRadius && tab === 4 && (
                        <Stack spacing={2}>
                            <Card variant="outlined">
                                <CardContent>
                                    <Box display="flex" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
                                        <Box>
                                            <Typography variant="overline" color="text.secondary">الرفع الساري</Typography>
                                            {boostActive ? (
                                                <>
                                                    <Typography variant="h6" fontWeight={800}>
                                                        {boostActive.fromRate} ← {boostActive.toRate}
                                                    </Typography>
                                                    <Stack direction="row" spacing={1} sx={{ mt: 0.5, flexWrap: 'wrap', gap: 1 }}>
                                                        <Chip size="small" color={boostActive.overdue ? 'error' : 'success'}
                                                            label={boostActive.overdue ? 'حان وقت رجوعه — ألِغِه ليعود الحدّ' : `سارٍ حتى ${fmtDateTime(boostActive.expiresAt)}`} />
                                                        <Chip size="small" variant="outlined" label={`${boostActive.daysLeft} يوم متبقٍ`} />
                                                        <Chip size="small" variant="outlined" label={lira(boostActive.amount)} />
                                                        {boostActive.invoiceId && <Chip size="small" label={`فاتورة #${boostActive.invoiceId}`} />}
                                                    </Stack>
                                                    <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
                                                        باعها {boostActive.createdByName || '—'} في {fmtDateTime(boostActive.createdAt)}
                                                        {boostActive.notes ? ` — ${boostActive.notes}` : ''}
                                                    </Typography>
                                                </>
                                            ) : (
                                                <Typography variant="body2" color="text.secondary">
                                                    لا رفع سارياً — الحدّ المكتوب في radreply هو حدّ الباقة نفسها
                                                </Typography>
                                            )}
                                        </Box>
                                        {canBoost && (
                                            <Stack direction="row" spacing={1}>
                                                {boostActive && (
                                                    <Button variant="outlined" color="error" disabled={boostBusy}
                                                        onClick={() => cancelBoost(boostActive)}>
                                                        {boostBusy ? 'جارٍ الإلغاء…' : 'إلغاء الرفع'}
                                                    </Button>
                                                )}
                                                <Button variant="contained" startIcon={<BoltIcon />} onClick={() => setBoostOpen(true)}>
                                                    {boostActive ? 'رفع جديد بعد الإلغاء' : 'بيع رفع سرعة'}
                                                </Button>
                                            </Stack>
                                        )}
                                    </Box>
                                    <Alert severity="info" sx={{ mt: 1.5 }}>
                                        الكتابة في radreply تسري على الجلسة القادمة؛ لتسري الآن أغلق جلسته من لوحة
                                        الجلسات ثم لِيُعد المشترك الاتصال.
                                    </Alert>
                                </CardContent>
                            </Card>

                            <Table size="small">
                                <TableHead>
                                    <TableRow>
                                        <TableCell>من ← إلى</TableCell>
                                        <TableCell>المدة</TableCell>
                                        <TableCell align="right">المبلغ</TableCell>
                                        <TableCell>الحالة</TableCell>
                                        <TableCell>باعها</TableCell>
                                        <TableCell>ملاحظة</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {boosts.length === 0 && (
                                        <TableRow><TableCell colSpan={6} align="center">لا رفعات سرعة لهذا المشترك</TableCell></TableRow>
                                    )}
                                    {boosts.map((b) => (
                                        <TableRow key={b.id} hover>
                                            <TableCell sx={{ direction: 'ltr', textAlign: 'start' }}>{b.fromRate} ← {b.toRate}</TableCell>
                                            <TableCell>
                                                <Typography variant="caption">
                                                    {fmtDate(b.startsAt)} ← {fmtDate(b.expiresAt)}
                                                </Typography>
                                            </TableCell>
                                            <TableCell align="right">{lira(b.amount)}</TableCell>
                                            <TableCell>
                                                <Chip size="small" color={b.status === 'Active' && !b.overdue ? 'success' : b.status === 'Active' ? 'warning' : 'default'}
                                                    label={b.status === 'Active' ? (b.overdue ? 'منتهٍ لم يُرجَّع' : 'سارٍ') : b.status === 'Cancelled' ? 'ملغى' : 'منتهٍ'} />
                                            </TableCell>
                                            <TableCell>{b.createdByName || '—'}</TableCell>
                                            <TableCell>
                                                <Typography variant="caption">{b.notes || '—'}</Typography>
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        </Stack>
                    )}
                </Box>
            </Paper>

            {/* تغيير السرعة */}
            <Dialog open={speedOpen} onClose={() => setSpeedOpen(false)} maxWidth="xs" fullWidth>
                <DialogTitle>تغيير السرعة — {client.username}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <TextField
                        autoFocus fullWidth size="small" label="اسم الباقة / البروفيل"
                        placeholder="مثال: 20M" sx={{ mb: 2 }}
                        value={speedForm.profile}
                        onChange={(e) => setSpeedForm({ ...speedForm, profile: e.target.value })}
                    />
                    <FormControlLabel
                        control={
                            <Switch
                                checked={speedForm.applyNow}
                                onChange={(e) => setSpeedForm({ ...speedForm, applyNow: e.target.checked })}
                            />
                        }
                        label="تطبيق فوري (CoA على الجلسة القائمة)"
                    />
                    <Alert severity="info" sx={{ mt: 1 }}>
                        {speedNote[controlTarget]}
                    </Alert>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setSpeedOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={applySpeed} disabled={busy !== '' || !speedForm.profile.trim()}>
                        {busy ? 'جارٍ التنفيذ...' : 'تطبيق'}
                    </Button>
                </DialogActions>
            </Dialog>

            <UndoRenewalDialog
                open={renewalsOpen}
                clientId={client.id}
                clientName={client.fullName ?? client.username}
                onClose={() => setRenewalsOpen(false)}
                onUndone={load}
            />

            <SpeedBoostDialog
                open={boostOpen}
                client={{
                    id: client.id,
                    fullName: client.fullName,
                    username: client.username,
                    currentRate: boostActive?.toRate || live?.configuredRate || subscription?.planSpeed,
                }}
                onClose={() => setBoostOpen(false)}
                onDone={(m, incomplete) => { (incomplete ? setError : setNotice)(m); loadBoosts(); loadLive(); }}
            />
        </Box>
    );
}
