import { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Box, Card, CardContent, Chip, Divider, FormControlLabel, IconButton,
    LinearProgress, Paper, Switch, Table, TableBody, TableCell, TableHead, TableRow,
    TextField, Tooltip, Typography,
} from '@mui/material';
import {
    AccessTime as ClockIcon, Delete as DisconnectIcon, Person as PersonIcon,
    Refresh as RefreshIcon, Search as SearchIcon, Speed as SpeedIcon, Wifi as WifiIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';
import SpeedBoostDialog from '../components/SpeedBoostDialog';

const REFRESH_MS = 30000;

const duration = (s?: number) => {
    if (!s || s <= 0) return '—';
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    return h > 0 ? `${h} س ${m} د` : `${m} د ${Math.floor(s % 60)} ث`;
};

const clock = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};

// جلسةٌ حيّة منذ يومٍ كامل بلا تحديث تعني أن المحاسب توقّف عن إرسالها، لا أن
// المشترك متصل — التمييز هنا يمنع محاكمةً ظالمة لراوترٍ صامت.
const stale = (lastUpdate?: string) => {
    if (!lastUpdate) return false;
    const t = new Date(lastUpdate).getTime();
    return !Number.isNaN(t) && Date.now() - t > 15 * 60 * 1000;
};

export default function RadiusSessions() {
    const ask = useConfirm();
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();

    const canView = isAdmin || hasPermission('radius.view');
    const canDisconnect = isAdmin || hasPermission('radius.disconnect');
    const canBoost = isAdmin || hasPermission('radius.boost');

    const [rows, setRows] = useState<any[]>([]);
    const [summary, setSummary] = useState<any>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [search, setSearch] = useState('');
    const [query, setQuery] = useState('');
    const [auto, setAuto] = useState(true);
    const [busyUser, setBusyUser] = useState('');
    const [boostFor, setBoostFor] = useState<any>(null);

    const load = useCallback(async (silent = false) => {
        if (!canView) {
            setError('لا تملك صلاحية قراءة جلسات RADIUS');
            setLoading(false);
            return;
        }
        if (!silent) setLoading(true);
        try {
            const [ses, sum] = await Promise.all([
                api.get('/radius/sessions', { params: { search: query || undefined } }),
                api.get('/radius/sessions/summary'),
            ]);
            setRows(ses?.data?.data?.data ?? []);
            setSummary(sum?.data?.data ?? null);
            setError('');
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل قراءة الجلسات — تحقق من اتصال قاعدة RADIUS');
        } finally {
            setLoading(false);
        }
    }, [canView, query]);

    useEffect(() => { load(); }, [load]);

    useEffect(() => {
        if (!auto) return;
        return startIdlePoll(() => load(true), REFRESH_MS);
    }, [auto, load]);

    useEffect(() => {
        if (!notice) return;
        const t = setTimeout(() => setNotice(''), 6000);
        return () => clearTimeout(t);
    }, [notice]);

    // الجلسات تُقرأ كلها ثم تُصفّى محلياً للبحث الفوري أثناء الكتابة؛ الطلب الخادمي
    // يبقى للملء الأول لأنه يعرف بطاقات المشتركين لا الشاشة وحدها.
    const visible = useMemo(() => {
        const q = search.trim().toLowerCase();
        if (!q) return rows;
        return rows.filter((r) => [r.fullName, r.username, r.phone, r.ip, r.mac, r.nasName, r.nasIp, r.towerName, r.sessionId, r.planName]
            .some((v) => v && String(v).toLowerCase().includes(q)));
    }, [rows, search]);

    const disconnect = async (row: any) => {
        const name = row.fullName || row.username;
        // الفصل بالاسم لا بالسطر: كل جلسة مفتوحة لهذا المشترك تُغلق، فالعدد من
        // اللوحة نفسها حتى لا يظن الموظف أنه قطع خطاً واحداً.
        const open = rows.filter((r) => (r.username || '') === (row.username || '')).length;
        const head = open > 1
            ? `إغلاق ${open} جلسات محاسبية لـ«${name}»؟`
            : `إغلاق الجلسة المحاسبية لـ«${name}»؟`;
        if (!(await ask(head + '\n\n'
            + 'هذا يغلق سجل radacct ولا يأمُر الراوتر: يبقى المشترك متصلاً فعلياً حتى يعيد الاتصال أو تفصله من بطاقة المشترك.', { danger: true }))) return;
        setBusyUser(row.username);
        try {
            const res = await api.post('/radius/sessions/disconnect', { username: row.username });
            setNotice(res?.data?.data?.message || res?.data?.message || 'أُغلقت الجلسة في سجل RADIUS');
            await load(true);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'تعذّر إغلاق الجلسة');
        } finally {
            setBusyUser('');
        }
    };

    const cards = [
        { label: 'مشتركون متصلون', value: summary?.onlineUsers ?? '—', icon: <PersonIcon />, color: 'primary' as const },
        { label: 'جلسات حيّة', value: summary?.onlineSessions ?? '—', icon: <WifiIcon />, color: 'info' as const },
        { label: 'استهلاك الآن', value: summary?.totalHuman ?? '—', icon: <SpeedIcon />, color: 'success' as const },
        { label: 'أطول جلسة', value: duration(summary?.longestSeconds), icon: <ClockIcon />, color: 'warning' as const },
    ];

    if (!canView) {
        return (
            <Box>
                <Typography variant="h4" fontWeight={700} gutterBottom>جلسات RADIUS</Typography>
                <Alert severity="warning">هذه اللوحة تحتاج صلاحية «radius.view» — تواصل مع المدير.</Alert>
            </Box>
        );
    }

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>جلسات RADIUS الحيّة</Typography>
                    <Typography variant="body2" color="text.secondary">
                    كل سطرٍ مفتوح في radacct — من متصل الآن، على أي راوتر، وكم استهلك
                    </Typography>
                </Box>
                <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
                    <TextField size="small" placeholder="اسم، رقم، عنوان، MAC، أو معرّف جلسة"
                        value={search} onChange={(e) => setSearch(e.target.value)}
                        onKeyDown={(e) => e.key === 'Enter' && setQuery(search.trim())}
                        InputProps={{ startAdornment: <SearchIcon fontSize="small" color="action" /> }}
                        sx={{ minWidth: 300 }} />
                    <Tooltip title="بحثٌ خادمي يطابق بطاقات المشتركين أيضاً">
                        <IconButton onClick={() => setQuery(search.trim())}><SearchIcon /></IconButton>
                    </Tooltip>
                    <FormControlLabel control={<Switch checked={auto} onChange={(e) => setAuto(e.target.checked)} size="small" />}
                        label={<Typography variant="body2">تحديث كل 30 ث</Typography>} />
                    <IconButton onClick={() => load()}><RefreshIcon /></IconButton>
                </Box>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {notice && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setNotice('')}>{notice}</Alert>}

            <Grid4
                cards={cards}
                perNas={summary?.perNas ?? []}
            />

            <Paper sx={{ borderRadius: 3, overflow: 'hidden' }}>
                {loading ? <LinearProgress /> : (
                    <Table size="small" sx={{ '& .MuiTableCell-root': { py: 1 } }}>
                        <TableHead>
                            <TableRow>
                                <TableCell>المشترك</TableCell>
                                <TableCell>الراوتر / البرج</TableCell>
                                <TableCell>العنوان و MAC</TableCell>
                                <TableCell>الباقة والحدّ</TableCell>
                                <TableCell align="right">المدة</TableCell>
                                <TableCell align="right">الاستهلاك</TableCell>
                                <TableCell align="right">المتوسط</TableCell>
                                <TableCell>آخر تحديث</TableCell>
                                <TableCell align="center">إجراءات</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {visible.length === 0 ? (
                                <TableRow>
                                    <TableCell colSpan={9} align="center" sx={{ py: 4 }}>
                                        {rows.length === 0 ? 'لا جلسات مفتوحة في radacct الآن' : 'لا جلسة مطابقة للبحث'}
                                    </TableCell>
                                </TableRow>
                            ) : visible.map((r) => (
                                <TableRow key={r.sessionId || `${r.username}-${r.ip}`} hover>
                                    <TableCell>
                                        <Typography variant="body2" fontWeight={600}>
                                            {r.fullName || <em style={{ opacity: 0.6 }}>جلسة بلا بطاقة مشتركة</em>}
                                        </Typography>
                                        <Typography variant="caption" color="text.secondary" display="block">
                                            {r.username}{r.phone ? ` · ${r.phone}` : ''}
                                        </Typography>
                                        <Typography variant="caption" color="text.secondary" display="block">
                                            {r.sessionId}
                                        </Typography>
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="body2">{r.nasName || r.nasIp || '—'}</Typography>
                                        {r.towerName && (
                                            <Typography variant="caption" color="text.secondary" display="block">{r.towerName}</Typography>
                                        )}
                                        {r.nasPort && (
                                            <Typography variant="caption" color="text.secondary" display="block">{r.nasPort}</Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="body2" sx={{ direction: 'ltr', textAlign: 'start' }}>{r.ip || '—'}</Typography>
                                        <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                            {r.mac || '—'}
                                        </Typography>
                                    </TableCell>
                                    <TableCell>
                                        <Chip size="small" variant="outlined" label={r.rateLimit || 'بلا حدّ'} color={r.rateLimit ? 'primary' : 'default'} />
                                        <Typography variant="caption" color="text.secondary" display="block">
                                            {[r.planName, r.planSpeed].filter(Boolean).join(' · ') || 'باقة غير معروفة'}
                                        </Typography>
                                    </TableCell>
                                    <TableCell align="right">{duration(r.durationSeconds)}</TableCell>
                                    <TableCell align="right">
                                        <Tooltip title={`وارد ${r.inputHuman || '—'} · صادر ${r.outputHuman || '—'}`}>
                                            <Typography variant="body2">{r.totalHuman || '—'}</Typography>
                                        </Tooltip>
                                    </TableCell>
                                    <TableCell align="right">
                                        <Typography variant="body2" color={r.avgMbps > 0 ? 'success.main' : 'text.secondary'}>
                                            {r.avgMbps ? `${r.avgMbps} Mbps` : '—'}
                                        </Typography>
                                    </TableCell>
                                    <TableCell>
                                        <Chip size="small" color={stale(r.lastUpdate) ? 'warning' : 'default'}
                                            label={clock(r.lastUpdate)}
                                            title={stale(r.lastUpdate) ? 'المحاسب لم يُحدّث هذه الجلسة منذ 15 دقيقة' : undefined} />
                                    </TableCell>
                                    <TableCell align="center">
                                        <Tooltip title="بطاقة المشترك">
                                            <span>
                                                <IconButton size="small" disabled={!r.clientId}
                                                    onClick={() => navigate(`/clients/${r.clientId}/overview`)}>
                                                    <PersonIcon fontSize="small" />
                                                </IconButton>
                                            </span>
                                        </Tooltip>
                                        {canBoost && r.clientId && (
                                            <Tooltip title="رفع سرعة مدفوع لهذا المشترك">
                                                <IconButton size="small" onClick={() => setBoostFor(r)}>
                                                    <SpeedIcon fontSize="small" />
                                                </IconButton>
                                            </Tooltip>
                                        )}
                                        {canDisconnect && (
                                            <Tooltip title="إغلاق الجلسة المحاسبي">
                                                <span>
                                                    <IconButton size="small" color="error"
                                                        disabled={busyUser === r.username}
                                                        onClick={() => disconnect(r)}>
                                                        <DisconnectIcon fontSize="small" />
                                                    </IconButton>
                                                </span>
                                            </Tooltip>
                                        )}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
            </Paper>

            <Box display="flex" justifyContent="space-between" mt={1.5} flexWrap="wrap" gap={1}>
                <Typography variant="caption" color="text.secondary">
                    {rows.length} جلسة حيّة{search ? ` — ${visible.length} مطابقة للبحث` : ''} · الفصل هنا يُغلق السجل المحاسبي فقط، ولا يأمُر الراوتر بقطع PPP
                </Typography>
                <Typography variant="caption" color="text.secondary">معرّف الجلسات: {summary?.distinctNas ?? 0} جهاز NAS</Typography>
            </Box>

            <Divider sx={{ my: 1.5 }} />

            <SpeedBoostDialog
                open={!!boostFor}
                client={boostFor ? {
                    id: boostFor.clientId,
                    fullName: boostFor.fullName,
                    username: boostFor.username,
                    currentRate: boostFor.rateLimit || boostFor.planSpeed,
                } : null}
                onClose={() => setBoostFor(null)}
                onDone={(m) => { setNotice(m); load(true); }}
            />
        </Box>
    );
}

function Grid4({ cards, perNas }: { cards: any[]; perNas: any[] }) {
    return (
        <Box display="grid" gridTemplateColumns={{ xs: '1fr 1fr', md: 'repeat(4, 1fr)' }} gap={2} mb={2}>
            {cards.map((c) => (
                <Card key={c.label} variant="outlined" sx={{ borderRadius: 3 }}>
                    <CardContent sx={{ py: 1.75, '&:last-child': { pb: 1.75 } }}>
                        <Box display="flex" alignItems="center" gap={1} color="text.secondary">
                            {c.icon}
                            <Typography variant="overline">{c.label}</Typography>
                        </Box>
                        <Typography variant="h5" fontWeight={800} color={`${c.color}.main`}>{c.value}</Typography>
                    </CardContent>
                </Card>
            ))}
            <Card variant="outlined" sx={{ borderRadius: 3, gridColumn: { xs: '1 / -1', md: 'span 4' } }}>
                <CardContent sx={{ py: 1.5, '&:last-child': { pb: 1.5 } }}>
                    <Typography variant="overline" color="text.secondary">التوزيع على أجهزة NAS</Typography>
                    {perNas.length === 0 ? (
                        <Typography variant="body2" color="text.secondary">لا أجهزة تُذكر — لا جلسات مفتوحة</Typography>
                    ) : (
                        <Box display="flex" gap={1} flexWrap="wrap" mt={1}>
                            {perNas.map((n: any) => (
                                <Chip key={n.nasIp} variant="outlined"
                                    label={`${n.nasName || n.nasIp}: ${n.sessions} جلسة · ${n.users} مستخدم · ${n.totalHuman}`} />
                            ))}
                        </Box>
                    )}
                </CardContent>
            </Card>
        </Box>
    );
}
