import { useCallback, useEffect, useMemo, useState } from 'react';
import {
    Alert, alpha, Box, Button, Chip, CircularProgress, Divider, Grid, IconButton,
    InputAdornment, MenuItem, Paper, Stack, Tab, Table, TableBody, TableCell, TableContainer,
    TableHead, TablePagination, TableRow, Tabs, TextField, Tooltip, Typography, useTheme,
} from '@mui/material';
import {
    LockOpen as UnlockIcon, Refresh as RefreshIcon, Search as SearchIcon,
    DeleteOutline as RevokeIcon, Shield as ShieldIcon, Link as LinkIcon, Login as LoginIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';

interface AuthEvent {
    id: number;
    date?: string;
    action?: string;
    username?: string;
    entity?: string;
    outcome?: string;
    role?: string | null;
    ipAddress?: string | null;
    endpoint?: string | null;
    details?: string | null;
}

interface Summary {
    logins: number; failures: number; locked: number; locksRaised: number; throttled: number;
    passwordChanges: number; linksCreated: number; linksUsed: number; linksRevoked: number;
}

interface Lock { accountType: string; username: string; attempts: number; lastIp?: string; minutesLeft: number }
interface Risk { accountType: string; username: string; failedAttempts: number }
interface Slice { action: string; count: number }
interface OutcomeSlice { outcome?: string | null; count: number }

interface LinkRow {
    id: number; accountId: number; username?: string; purpose?: string;
    createdAt?: string; expiresAt?: string; usedAt?: string | null; usedIp?: string | null;
    revokedAt?: string | null; createdByName?: string; notes?: string | null; status: string;
}

const ACTION_LABEL: Record<string, string> = {
    Login: 'دخول موظف',
    LoginFailed: 'دخول فاشل',
    LoginBlocked: 'دخول على مقفل',
    LoginLocked: 'محاولة بعد القفل',
    AccountLocked: 'قفل موظف',
    AccountUnlocked: 'فكّ قفل',
    ClientLogin: 'دخول عميل',
    ClientLoginFailed: 'دخول عميل فاشل',
    ClientLoginBlocked: 'عميل على مقفل',
    ClientLoginLocked: 'محاولة عميل بعد القفل',
    ClientAccountLocked: 'قفل عميل',
    LoginThrottled: 'قطع بالحدّ',
    ClientPasswordChange: 'تغيير كلمة عميل',
    ResetPassword: 'إعادة تعيين كلمة',
    ViewPassword: 'عرض كلمة مرور',
    ActivationLinkCreate: 'إصدار رابط',
    ActivationLinkUse: 'استعمال رابط',
    ActivationLinkRevoke: 'سحب رابط',
    RegisterBlocked: 'تسجيل ممنوع',
    UserRegistered: 'تسجيل مستخدم',
    Http401: 'ردّ 401',
    Http403: 'ردّ 403',
};

const TONE: Record<string, 'ok' | 'bad' | 'warn' | 'info'> = {
    Login: 'ok', ClientLogin: 'ok', AccountUnlocked: 'ok', UserRegistered: 'ok', ActivationLinkUse: 'ok',
    LoginFailed: 'bad', ClientLoginFailed: 'bad', AccountLocked: 'bad', ClientAccountLocked: 'bad',
    LoginThrottled: 'bad', RegisterBlocked: 'bad', Http401: 'bad',
    LoginBlocked: 'warn', ClientLoginBlocked: 'warn', LoginLocked: 'warn', ClientLoginLocked: 'warn',
    ActivationLinkRevoke: 'warn', Http403: 'warn',
    ViewPassword: 'info', ResetPassword: 'info', ClientPasswordChange: 'info', ActivationLinkCreate: 'info',
};

const LINK_STATUS: Record<string, { label: string; color: 'success' | 'error' | 'warning' | 'default' }> = {
    active: { label: 'بانتظار الزبون', color: 'success' },
    used: { label: 'استُهلك', color: 'default' },
    expired: { label: 'انتهت مدّته', color: 'warning' },
    revoked: { label: 'مسحوب', color: 'error' },
};

const toneColor = (t?: 'ok' | 'bad' | 'warn' | 'info') =>
    t === 'ok' ? 'success' : t === 'bad' ? 'error' : t === 'warn' ? 'warning' : t === 'info' ? 'info' : 'default';

const outcomeLabel = (o?: string) =>
    o === 'Success' ? 'نجاح' : o === 'Failed' ? 'فشل' : o === 'Denied' ? 'مرفوض' : o === 'Info' ? 'علم' : o || '—';

const outcomeColor = (o?: string): 'success' | 'error' | 'warning' | 'default' =>
    o === 'Success' ? 'success' : o === 'Failed' ? 'error' : o === 'Denied' ? 'warning' : 'default';

const fmtDateTime = (v?: string | null) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'medium' });
};

const num = (v: unknown) => Number(v || 0);
const who = (t?: string) => (t === 'user' ? 'موظف' : 'عميل');

export default function AuthAuditPanel() {
    const theme = useTheme();
    const { hasAnyPermission, isAdmin } = useAuth();
    const canAct = hasAnyPermission('users.manage', 'clients.password.reset');
    // قفلُ الموظفِ حارسُ الصعودِ إلى اللوحةِ نفسِها، فلا يُفَكُّ إلا بيدِ مديرِ النظامِ:
    // الزرُّ يُطفاُ حيثُ يُرفَضُ البابُ، فلا تُعرَضُ دعوةٌ تعرفُ الشاشةُ أنَّ الخادمَ سيردُّها.
    const canUnlock = (row: Lock) => canAct && (row.accountType !== 'user' || isAdmin);

    const [tab, setTab] = useState(0);

    // ---- أحداث الدخول والقفل ----
    const [days, setDays] = useState(7);
    const [kind, setKind] = useState('');
    const [account, setAccount] = useState('');
    const [q, setQ] = useState('');
    const [page, setPage] = useState(0);
    const [pageSize, setPageSize] = useState(50);
    const [events, setEvents] = useState<AuthEvent[]>([]);
    const [total, setTotal] = useState(0);
    const [kinds, setKinds] = useState<string[]>([]);
    const [byAction, setByAction] = useState<Slice[]>([]);
    const [byOutcome, setByOutcome] = useState<OutcomeSlice[]>([]);
    const [summary, setSummary] = useState<Summary | null>(null);
    const [locks, setLocks] = useState<Lock[]>([]);
    const [atRisk, setAtRisk] = useState<Risk[]>([]);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [busy, setBusy] = useState('');

    // ---- روابط التفعيل ----
    const [links, setLinks] = useState<LinkRow[]>([]);
    const [linkTotal, setLinkTotal] = useState(0);
    const [linkCounts, setLinkCounts] = useState<Record<string, number>>({});
    const [linkStatus, setLinkStatus] = useState('');
    const [linkPage, setLinkPage] = useState(0);
    const [linksLoading, setLinksLoading] = useState(false);
    const [linkError, setLinkError] = useState('');

    const query = useMemo(
        () => ({ days, kind: kind || undefined, account: account || undefined, q: q || undefined }),
        [days, kind, account, q],
    );

    const load = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/audit/auth', { params: { ...query, page: page + 1, pageSize } });
            const d = res?.data?.data ?? {};
            setEvents(d.items ?? []);
            setTotal(num(d.total));
            setKinds(d.kinds ?? []);
            setByAction(d.byAction ?? []);
            setByOutcome(d.byOutcome ?? []);
            setSummary(d.summary ?? null);
            setLocks(d.locks ?? []);
            setAtRisk(d.atRisk ?? []);
        } catch (e: any) {
            setError(e?.response?.status === 403
                ? 'لا صلاحية لعرض سجل التدقيق (audit.view)'
                : e?.response?.data?.message || 'فشل تحميل سجل الدخول');
        } finally {
            setLoading(false);
        }
    }, [query, page, pageSize]);

    const loadLinks = useCallback(async () => {
        setLinksLoading(true);
        setLinkError('');
        try {
            const res = await api.get('/clients/activation-links', {
                params: { status: linkStatus || undefined, page: linkPage + 1, pageSize: 25 },
            });
            const d = res?.data?.data ?? {};
            setLinks(d.items ?? []);
            setLinkTotal(num(d.total));
            setLinkCounts(d.counts ?? {});
        } catch (e: any) {
            setLinkError(e?.response?.status === 403
                ? 'سجل الروابط يحتاج صلاحية clients.password.reset'
                : e?.response?.data?.message || 'فشل تحميل سجل الروابط');
        } finally {
            setLinksLoading(false);
        }
    }, [linkStatus, linkPage]);

    useEffect(() => { load(); }, [load]);
    useEffect(() => { if (tab === 1) loadLinks(); }, [tab, loadLinks]);
    useEffect(() => { setPage(0); }, [query]);
    useEffect(() => { setLinkPage(0); }, [linkStatus]);

    const unlock = async (row: Lock) => {
        const key = `${row.accountType}:${row.username}`;
        setBusy(key);
        setError('');
        try {
            const res = await api.post('/audit/auth/unlock', null, {
                params: { accountType: row.accountType, username: row.username },
            });
            setNotice(res?.data?.message || 'فُكّ القفل');
            await load();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'تعذّر فكّ القفل');
        } finally {
            setBusy('');
        }
    };

    const revoke = async (row: LinkRow) => {
        setBusy(`link:${row.id}`);
        setLinkError('');
        try {
            const res = await api.delete(`/clients/activation-links/${row.id}`);
            setNotice(res?.data?.message || 'سُحب الرابط');
            await loadLinks();
        } catch (e: any) {
            setLinkError(e?.response?.data?.message || 'تعذّر سحب الرابط');
        } finally {
            setBusy('');
        }
    };

    const stat = (label: string, value: number, t: 'ok' | 'bad' | 'warn' | 'info') => {
        const key = t === 'ok' ? 'success' : t === 'bad' ? 'error' : t === 'warn' ? 'warning' : 'info';
        return (
            <Chip
                size="small"
                label={`${label}: ${value}`}
                sx={{ fontWeight: 700, bgcolor: alpha(theme.palette[key].main, 0.12), color: theme.palette[key].main }}
            />
        );
    };

    return (
        <Stack spacing={2}>
            <Stack direction="row" alignItems="center" spacing={1} flexWrap="wrap" useFlexGap>
                <Tabs
                    value={tab}
                    onChange={(_, v) => setTab(v)}
                    sx={{ minHeight: 44, '& .MuiTab-root': { minHeight: 44, fontSize: '.9rem' } }}
                >
                    <Tab icon={<LoginIcon fontSize="small" />} iconPosition="start" label="أحداث الدخول والقفل" />
                    <Tab icon={<LinkIcon fontSize="small" />} iconPosition="start" label="روابط التفعيل" />
                </Tabs>
                <Box sx={{ flexGrow: 1 }} />
                <Button
                    size="small"
                    startIcon={<RefreshIcon />}
                    onClick={tab === 0 ? load : loadLinks}
                    disabled={tab === 0 ? loading : linksLoading}
                >
                    تحديث
                </Button>
            </Stack>

            {notice && <Alert severity="success" onClose={() => setNotice('')}>{notice}</Alert>}

            {tab === 0 ? (
                <>
                    {error && <Alert severity="error" onClose={() => setError('')}>{error}</Alert>}

                    <Paper variant="outlined" sx={{ p: 1.5 }}>
                        <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap sx={{ mb: 1.25 }}>
                            <TextField
                                select size="small" label="النافذة" value={days} sx={{ width: 135 }}
                                onChange={(e) => setDays(Number(e.target.value))}
                            >
                                {[1, 3, 7, 14, 30, 90].map((d) => <MenuItem key={d} value={d}>{`آخر ${d} يوم`}</MenuItem>)}
                            </TextField>
                            <TextField
                                select size="small" label="نوع الحدث" value={kind} sx={{ minWidth: 190 }}
                                onChange={(e) => setKind(e.target.value)}
                            >
                                <MenuItem value="">كل الأحداث</MenuItem>
                                {kinds.map((k) => <MenuItem key={k} value={k}>{ACTION_LABEL[k] || k}</MenuItem>)}
                            </TextField>
                            <TextField
                                size="small" label="الحساب" value={account} sx={{ minWidth: 200 }}
                                onChange={(e) => setAccount(e.target.value)}
                                placeholder="اسم العميل أو الموظف"
                            />
                            <TextField
                                size="small" value={q} sx={{ flexGrow: 1, minWidth: 220 }}
                                onChange={(e) => setQ(e.target.value)}
                                placeholder="بحث في التفاصيل وعنوان IP…"
                                InputProps={{ startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment> }}
                            />
                            <Button size="small" variant="contained" onClick={load} disabled={loading}>تطبيق</Button>
                            <Button size="small" onClick={() => { setKind(''); setAccount(''); setQ(''); }}>مسح</Button>
                        </Stack>

                        {loading && !summary ? (
                            <CircularProgress size={18} />
                        ) : (
                            <Stack direction="row" spacing={0.75} flexWrap="wrap" useFlexGap>
                                {stat('دخول ناجح', num(summary?.logins), 'ok')}
                                {stat('فشل', num(summary?.failures), 'bad')}
                                {stat('على مقفل', num(summary?.locked), 'warn')}
                                {stat('أقفال رُفعت', num(summary?.locksRaised), 'bad')}
                                {stat('قطعٌ بالحدّ', num(summary?.throttled), 'bad')}
                                {stat('كلمات مرور', num(summary?.passwordChanges), 'info')}
                                {stat('روابط صُدّرت', num(summary?.linksCreated), 'info')}
                                {stat('روابط استُهلكت', num(summary?.linksUsed), 'ok')}
                                {stat('روابط سُحبت', num(summary?.linksRevoked), 'warn')}
                            </Stack>
                        )}
                    </Paper>

                    <Grid container spacing={2}>
                        <Grid item xs={12} md={6}>
                            <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                                <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 1 }}>
                                    <ShieldIcon fontSize="small" color="error" />
                                    <Typography variant="subtitle2" fontWeight={800}>مقفول الآن</Typography>
                                    <Chip size="small" label={locks.length} color={locks.length ? 'error' : 'default'} variant="outlined" />
                                    <Box sx={{ flexGrow: 1 }} />
                                    <Button size="small" onClick={load} disabled={loading}>إعادة فحص</Button>
                                </Stack>
                                {locks.length === 0 ? (
                                    <Typography variant="caption" color="text.secondary">
                                        لا أقفال حيّة — لم يبلغ أحدٌ سقف المحاولات.
                                    </Typography>
                                ) : (
                                    <Stack spacing={0.75}>
                                        {locks.map((l) => (
                                            <Stack key={`${l.accountType}:${l.username}`} direction="row" alignItems="center" spacing={1}>
                                                <Box sx={{ minWidth: 0, flexGrow: 1 }}>
                                                    <Typography variant="body2" fontWeight={700} noWrap sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                        {l.username}
                                                    </Typography>
                                                    <Typography variant="caption" color="text.secondary">
                                                        {who(l.accountType)} · {l.attempts} محاولة · {l.minutesLeft} دقيقة متبقية
                                                        {l.lastIp ? ` · ${l.lastIp}` : ''}
                                                    </Typography>
                                                </Box>
                                                {canUnlock(l) && (
                                                    <Tooltip title="فكّ القفل الآن بدل انتظار المدة">
                                                        <span>
                                                            <IconButton
                                                                size="small" color="success"
                                                                disabled={busy === `${l.accountType}:${l.username}`}
                                                                onClick={() => unlock(l)}
                                                                aria-label={`فكّ قفل ${l.username}`}
                                                            >
                                                                {busy === `${l.accountType}:${l.username}`
                                                                    ? <CircularProgress size={16} /> : <UnlockIcon fontSize="small" />}
                                                            </IconButton>
                                                        </span>
                                                    </Tooltip>
                                                )}
                                            </Stack>
                                        ))}
                                    </Stack>
                                )}
                                {canAct && !isAdmin && locks.some((l) => l.accountType === 'user') && (
                                    <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.75 }}>
                                        أقفالُ حسابات الموظفين يفتحُها مديرُ النظامِ وحدَهُ.
                                    </Typography>
                                )}
                                <Divider sx={{ my: 1.25 }} />
                                <Typography variant="caption" fontWeight={700} color="text.secondary">
                                    على حافة القفل (٣ محاولات فأكثر)
                                </Typography>
                                {atRisk.length === 0 ? (
                                    <Typography variant="caption" color="text.secondary" display="block">لا أحد يقترب.</Typography>
                                ) : (
                                    <Stack spacing={0.5} sx={{ mt: 0.5 }}>
                                        {atRisk.map((r) => (
                                            <Stack key={`${r.accountType}:${r.username}`} direction="row" justifyContent="space-between" spacing={1}>
                                                <Typography variant="body2" noWrap sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                    {r.username}
                                                </Typography>
                                                <Chip size="small" variant="outlined" color="warning" label={`${r.failedAttempts} محاولة`} />
                                            </Stack>
                                        ))}
                                    </Stack>
                                )}
                            </Paper>
                        </Grid>

                        <Grid item xs={12} md={6}>
                            <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                                <Typography variant="subtitle2" fontWeight={800} sx={{ mb: 1 }}>
                                    توزيع الأحداث في {days === 1 ? 'آخر يوم' : `آخر ${days} أيام`}
                                </Typography>
                                <Stack direction="row" spacing={0.75} flexWrap="wrap" useFlexGap sx={{ mb: 1 }}>
                                    {byOutcome.map((o) => (
                                        <Chip
                                            key={o.outcome || 'none'}
                                            size="small"
                                            variant="outlined"
                                            color={outcomeColor(o.outcome || undefined)}
                                            label={`${outcomeLabel(o.outcome || undefined)}: ${o.count}`}
                                        />
                                    ))}
                                    {byOutcome.length === 0 && (
                                        <Typography variant="caption" color="text.secondary">لا أحداث في هذه النافذة.</Typography>
                                    )}
                                </Stack>
                                <Box sx={{ maxHeight: 250, overflowY: 'auto' }}>
                                    {byAction.map((a) => (
                                        <Stack
                                            key={a.action}
                                            direction="row" justifyContent="space-between" alignItems="center"
                                            onClick={() => setKind(kind === a.action ? '' : a.action)}
                                            sx={{
                                                px: 1, py: 0.4, borderRadius: 1, cursor: 'pointer',
                                                bgcolor: kind === a.action ? alpha(theme.palette.primary.main, 0.12) : 'transparent',
                                                '&:hover': { bgcolor: alpha(theme.palette.primary.main, 0.08) },
                                            }}
                                        >
                                            <Typography variant="body2">{ACTION_LABEL[a.action] || a.action}</Typography>
                                            <Chip size="small" variant="outlined" label={a.count} color={toneColor(TONE[a.action])} />
                                        </Stack>
                                    ))}
                                </Box>
                                <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                                    الضغط على النوع يفلتر الجدول أسفله.
                                </Typography>
                            </Paper>
                        </Grid>
                    </Grid>

                    <TableContainer component={Paper} variant="outlined">
                        {loading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <Table size="small" stickyHeader>
                                <TableHead>
                                    <TableRow>
                                        <TableCell sx={{ width: 155 }}>التاريخ</TableCell>
                                        <TableCell sx={{ width: 125 }}>النوع</TableCell>
                                        <TableCell sx={{ width: 200 }}>الحساب</TableCell>
                                        <TableCell sx={{ width: 90 }} align="center">النتيجة</TableCell>
                                        <TableCell>ما حدث</TableCell>
                                        <TableCell sx={{ width: 125 }}>IP</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {events.length === 0 && (
                                        <TableRow>
                                            <TableCell colSpan={6} align="center">
                                                <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                    لا أحداث تطابق الفلاتر في هذه النافذة
                                                </Typography>
                                            </TableCell>
                                        </TableRow>
                                    )}
                                    {events.map((e) => (
                                        <TableRow key={e.id} hover>
                                            <TableCell>{fmtDateTime(e.date)}</TableCell>
                                            <TableCell>
                                                <Chip
                                                    size="small" variant="outlined"
                                                    color={toneColor(TONE[e.action || ''])}
                                                    label={ACTION_LABEL[e.action || ''] || e.action || '—'}
                                                />
                                            </TableCell>
                                            <TableCell>
                                                <Typography variant="body2" fontWeight={700} noWrap sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                    {e.username || '—'}
                                                </Typography>
                                                <Typography variant="caption" color="text.secondary">
                                                    {e.entity === 'Client' ? 'عميل' : e.entity === 'User' ? 'موظف' : e.entity === 'Auth' ? 'بوابة' : e.entity || ''}
                                                    {e.role ? ` · ${e.role}` : ''}
                                                </Typography>
                                            </TableCell>
                                            <TableCell align="center">
                                                <Chip size="small" label={outcomeLabel(e.outcome)} color={outcomeColor(e.outcome)} />
                                            </TableCell>
                                            <TableCell>
                                                <Typography variant="caption" display="block" noWrap title={e.details || ''}>
                                                    {e.details || '—'}
                                                </Typography>
                                                {e.endpoint && (
                                                    <Typography variant="caption" color="text.secondary" display="block" noWrap sx={{ direction: 'ltr' }}>
                                                        {e.endpoint}
                                                    </Typography>
                                                )}
                                            </TableCell>
                                            <TableCell>
                                                <Typography variant="caption" sx={{ direction: 'ltr' }}>{e.ipAddress || '—'}</Typography>
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        )}
                        <TablePagination
                            component="div"
                            count={total}
                            page={page}
                            onPageChange={(_, p) => setPage(p)}
                            rowsPerPage={pageSize}
                            onRowsPerPageChange={(e) => { setPageSize(parseInt(e.target.value, 10)); setPage(0); }}
                            rowsPerPageOptions={[25, 50, 100, 200]}
                        />
                    </TableContainer>
                </>
            ) : (
                <>
                    <Paper variant="outlined" sx={{ p: 1.5 }}>
                        <Stack direction="row" spacing={0.75} flexWrap="wrap" useFlexGap alignItems="center">
                            {Object.entries(LINK_STATUS).map(([k, v]) => (
                                <Chip
                                    key={k}
                                    size="small"
                                    label={`${v.label}: ${linkCounts[k] ?? 0}`}
                                    color={v.color}
                                    variant={linkStatus === k ? 'filled' : 'outlined'}
                                    onClick={() => setLinkStatus(linkStatus === k ? '' : k)}
                                />
                            ))}
                            <Box sx={{ flexGrow: 1 }} />
                            <Typography variant="caption" color="text.secondary">
                                يُصدر الرابط من شاشة العملاء — مرة واحدة، وباسم مصدره.
                            </Typography>
                        </Stack>
                    </Paper>

                    {linkError && <Alert severity="error" onClose={() => setLinkError('')}>{linkError}</Alert>}

                    <TableContainer component={Paper} variant="outlined">
                        {linksLoading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <Table size="small" stickyHeader>
                                <TableHead>
                                    <TableRow>
                                        <TableCell sx={{ width: 155 }}>أُصدر في</TableCell>
                                        <TableCell sx={{ width: 200 }}>الحساب</TableCell>
                                        <TableCell sx={{ width: 130 }}>مصدره</TableCell>
                                        <TableCell sx={{ width: 155 }}>صالح حتى</TableCell>
                                        <TableCell sx={{ width: 120 }} align="center">الحالة</TableCell>
                                        <TableCell>الاستعمال</TableCell>
                                        <TableCell sx={{ width: 80 }} align="center">سحب</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {links.length === 0 && (
                                        <TableRow>
                                            <TableCell colSpan={7} align="center">
                                                <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                    لا روابط بهذه الحالة
                                                </Typography>
                                            </TableCell>
                                        </TableRow>
                                    )}
                                    {links.map((l) => {
                                        const st = LINK_STATUS[l.status] || { label: l.status, color: 'default' as const };
                                        return (
                                            <TableRow key={l.id} hover>
                                                <TableCell>{fmtDateTime(l.createdAt)}</TableCell>
                                                <TableCell>
                                                    <Typography variant="body2" fontWeight={700} noWrap sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                        {l.username || '—'}
                                                    </Typography>
                                                    <Typography variant="caption" color="text.secondary">
                                                        #{l.accountId} · {l.purpose === 'portal' ? 'بوابة العميل' : l.purpose || '—'}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>{l.createdByName || '—'}</TableCell>
                                                <TableCell>{fmtDateTime(l.expiresAt)}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={st.color} variant={l.status === 'active' ? 'filled' : 'outlined'} label={st.label} />
                                                </TableCell>
                                                <TableCell>
                                                    {l.usedAt ? (
                                                        <Typography variant="caption" sx={{ direction: 'ltr' }}>
                                                            {fmtDateTime(l.usedAt)}{l.usedIp ? ` · ${l.usedIp}` : ''}
                                                        </Typography>
                                                    ) : (
                                                        <Typography variant="caption" color="text.secondary">
                                                            {l.revokedAt ? `سُحب ${fmtDateTime(l.revokedAt)}` : 'لم يُفتح به شيء'}
                                                        </Typography>
                                                    )}
                                                    {l.notes && (
                                                        <Typography variant="caption" color="text.secondary" display="block" noWrap title={l.notes}>
                                                            {l.notes}
                                                        </Typography>
                                                    )}
                                                </TableCell>
                                                <TableCell align="center">
                                                    {l.status === 'active' && canAct ? (
                                                        <IconButton
                                                            size="small" color="error"
                                                            disabled={busy === `link:${l.id}`}
                                                            onClick={() => revoke(l)}
                                                            aria-label={`سحب رابط ${l.id}`}
                                                        >
                                                            {busy === `link:${l.id}` ? <CircularProgress size={16} /> : <RevokeIcon fontSize="small" />}
                                                        </IconButton>
                                                    ) : '—'}
                                                </TableCell>
                                            </TableRow>
                                        );
                                    })}
                                </TableBody>
                            </Table>
                        )}
                        <TablePagination
                            component="div"
                            count={linkTotal}
                            page={linkPage}
                            onPageChange={(_, p) => setLinkPage(p)}
                            rowsPerPage={25}
                            rowsPerPageOptions={[25]}
                        />
                    </TableContainer>
                </>
            )}
        </Stack>
    );
}
