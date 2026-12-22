import { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Autocomplete, Box, Button, Card, CardContent, Checkbox, Chip, Dialog, DialogActions,
    DialogContent, DialogTitle, Divider, Grid, IconButton, InputAdornment, LinearProgress,
    MenuItem, Paper, Table, TableBody, TableCell, TableHead, TableRow,
    TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Add as AddIcon, Close as CloseIcon, Delete as DeleteIcon, Lan as LanIcon,
    Refresh as RefreshIcon, Search as SearchIcon, CloudDownload as ImportIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';

const POOL_TYPES = ['PPPoE', 'Static', 'Hotspot', 'Management', 'Other'];

const barColor = (pct: number) => (pct >= 90 ? 'error' : pct >= 70 ? 'warning' : 'success');

// أربعُ حالاتٍ يردُّها التخطيطُ، ولا تُقرَأُ واحدةٌ منها «خطأً» يُلغي البقية: الحزمةُ
// المرفوضةُ سببُها مكتوبٌ، والفرقُ بين «مكرّرة» و«متقاطعة» يقرّرُ هل يغيّرُ المشغّلُ الاسمَ أم المدى.
const PLAN_STATES: Record<string, { label: string; color: 'success' | 'warning' | 'error' | 'default' }> = {
    new: { label: 'جاهزةٌ للاستيراد', color: 'success' },
    duplicate: { label: 'موجودةٌ باسمٍ مثيلٍ', color: 'warning' },
    overlap: { label: 'متقاطعةٌ مع مجمّعٍ مسجَّل', color: 'warning' },
    invalid: { label: 'لا تُقرأُ من الراوتر', color: 'error' },
};

export default function IpPools() {
    const ask = useConfirm();
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();
    const canView = isAdmin || hasPermission('ipam.view');
    const canManage = isAdmin || hasPermission('ipam.manage');

    const [pools, setPools] = useState<any[]>([]);
    const [selected, setSelected] = useState<number | null>(null);
    const [assignments, setAssignments] = useState<any[]>([]);
    const [usage, setUsage] = useState<any>(null);
    const [clients, setClients] = useState<any[]>([]);
    const [loading, setLoading] = useState(true);
    const [busyRow, setBusyRow] = useState(false);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [search, setSearch] = useState('');
    const [poolForm, setPoolForm] = useState<any>(null);
    const [assignForm, setAssignForm] = useState<any>(null);
    const [importOpen, setImportOpen] = useState(false);
    const [importBusy, setImportBusy] = useState(false);
    const [importPlan, setImportPlan] = useState<any[] | null>(null);
    const [importMsg, setImportMsg] = useState('');
    const [importError, setImportError] = useState('');
    const [importChosen, setImportChosen] = useState<string[]>([]);
    const [importOpts, setImportOpts] = useState({ deviceId: '', towerSiteId: '', poolType: 'PPPoE' });
    const [routers, setRouters] = useState<any[]>([]);
    const [towers, setTowers] = useState<any[]>([]);

    const loadPools = useCallback(async () => {
        if (!canView) {
            setError('لا تملك صلاحية «ipam.view» — لن تُقرأ المجمّعات');
            setLoading(false);
            return;
        }
        setLoading(true);
        try {
            const res = await api.get('/ipam/pools');
            const list = res?.data?.data ?? [];
            setPools(list);
            setSelected((cur) => (cur && list.some((p: any) => p.id === cur) ? cur : list[0]?.id ?? null));
            setError('');
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل تحميل المجمّعات');
        } finally {
            setLoading(false);
        }
    }, [canView]);

    const loadDetail = useCallback(async () => {
        if (!selected) { setAssignments([]); setUsage(null); return; }
        setBusyRow(true);
        try {
            const [a, u] = await Promise.all([
                api.get('/ipam/assignments', { params: { poolId: selected, pageSize: 500 } }),
                api.get(`/ipam/pools/${selected}/usage`),
            ]);
            setAssignments(a?.data?.data ?? []);
            setUsage(u?.data?.data ?? null);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل تحميل تفاصيل المجمّع');
        } finally {
            setBusyRow(false);
        }
    }, [selected]);

    useEffect(() => { loadPools(); }, [loadPools]);
    useEffect(() => { loadDetail(); }, [loadDetail]);

    useEffect(() => {
        if (!canManage) return;
        api.get('/clients/options')
            // «لا مشتركينَ» في قائمةِ التخصيصِ تُقرَأُ أنَّ المجمَّعةَ كلَّها حرّةٌ،
            // فيُخصَّصُ عنوانٌ هو عندَ بيتٍ آخرَ — والعطلُ في الرحلةِ لا في الجدولِ.
            .then((res) => { setClients(res?.data?.data ?? []); noteRead('المشتركون'); })
            .catch((err) => { noteUnread('المشتركون', err); setClients([]); });
    }, [canManage]);

    useEffect(() => {
        if (!notice) return;
        const t = setTimeout(() => setNotice(''), 6000);
        return () => clearTimeout(t);
    }, [notice]);

    const visiblePools = useMemo(() => {
        const q = search.trim().toLowerCase();
        if (!q) return pools;
        return pools.filter((p) => [p.name, p.subnet, p.gateway, p.towerName, p.poolType, p.notes]
            .some((v) => v && String(v).toLowerCase().includes(q)));
    }, [pools, search]);

    const pool = pools.find((p) => p.id === selected);

    const createPool = async () => {
        const f = poolForm;
        setBusyRow(true);
        try {
            const res = await api.post('/ipam/pools', {
                name: f.name.trim(),
                subnet: f.subnet.trim(),
                gateway: f.gateway?.trim() || null,
                dns1: f.dns1?.trim() || null,
                dns2: f.dns2?.trim() || null,
                vlanId: f.vlanId ? Number(f.vlanId) : null,
                poolType: f.poolType || 'PPPoE',
                towerSiteId: f.towerSiteId ? Number(f.towerSiteId) : null,
                notes: f.notes?.trim() || null,
            });
            setNotice(res?.data?.message || 'تم إنشاء النطاق');
            setPoolForm(null);
            await loadPools();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل إنشاء المجمّع');
        } finally {
            setBusyRow(false);
        }
    };

    const removePool = async (p: any) => {
        if (!(await ask(`حذف مجمّع «${p.name}»؟\nالعناوين المخصّصة فيه يجب أن تُحرَّر أولاً — الحذف لا يمحو اشتراكاً أحداً.`, { danger: true }))) return;
        try {
            const res = await api.delete(`/ipam/pools/${p.id}`);
            setNotice(res?.data?.message || 'تم حذف النطاق');
            if (selected === p.id) setSelected(null);
            await loadPools();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل حذف المجمّع');
        }
    };

    const saveAssign = async () => {
        const f = assignForm;
        setBusyRow(true);
        try {
            const res = await api.post('/ipam/assign', {
                ipPoolId: selected,
                clientId: f.client?.id ?? null,
                address: f.address?.trim() || null,
                macAddress: f.mac?.trim() || null,
                purpose: f.purpose?.trim() || (f.client ? 'مخصص لمشترك' : 'حجز يدوي'),
            });
            setNotice(res?.data?.message || 'تم تخصيص العنوان');
            setAssignForm(null);
            await Promise.all([loadPools(), loadDetail()]);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل التخصيص');
        } finally {
            setBusyRow(false);
        }
    };

    const suggestNext = async () => {
        try {
            const res = await api.get(`/ipam/pools/${selected}/next-free`);
            setAssignForm((f: any) => ({ ...f, address: res?.data?.data?.address || f?.address }));
        } catch (e: any) {
            setError(e?.response?.data?.message || 'لا عنوان فارغ في هذا المجمّع');
        }
    };

    const release = async (a: any) => {
        if (!(await ask(`تحرير العنوان ${a.address}${a.clientName ? ` من ${a.clientName}` : ''}؟`, { danger: true }))) return;
        try {
            const res = await api.delete(`/ipam/assignments/${a.id}`);
            setNotice(res?.data?.message || 'تم تحرير العنوان');
            await Promise.all([loadPools(), loadDetail()]);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل التحرير');
        }
    };
    // القائمةُ تُحمَلُ عندَ فتحِ الحوارِ لا عندَ فتحِ الشاشةِ: لا معنى لرحلةِ راوتراتٍ
    // لكلِّ من يريدُ فقط أن يرى كم عنواناً بقي.
    useEffect(() => {
        if (!importOpen) return;
        api.get('/mikrotik-devices')
            .then((res) => {
                const body = res?.data;
                const list = Array.isArray(body) ? body : body?.data ?? [];
                setRouters(Array.isArray(list) ? list.filter((d: any) => d?.id) : []);
                noteRead('الراوترات');
            })
            .catch((err) => { noteUnread('الراوترات', err); setRouters([]); });
        api.get('/network/towers')
            .then((res) => { setTowers(res?.data?.data ?? []); noteRead('الأبراج'); })
            .catch((err) => { noteUnread('الأبراج', err); setTowers([]); });
    }, [importOpen]);

    const closeImport = () => {
        setImportOpen(false);
        setImportPlan(null);
        setImportChosen([]);
        setImportMsg('');
        setImportError('');
    };

    const readRouterPools = async () => {
        setImportBusy(true);
        setImportError('');
        setImportMsg('');
        try {
            const res = await api.get('/ipam/mikrotik/pools', {
                params: importOpts.deviceId ? { deviceId: Number(importOpts.deviceId) } : {},
                timeout: 60000,
            });
            const body = res?.data ?? {};
            const plan: any[] = body?.data?.plan ?? [];
            setImportPlan(plan);
            // الافتتاحيةُ كلُّ الصالحِ: الحزمُ المرفوضةُ لا تُختارُ أصلاً، فلا يُرسَلُ اسمٌ
            // يعرفُ المشغّلُ أنَّ العلبةَ لن تمنحَ مجمّعاً لهُ.
            setImportChosen(plan.filter((r) => r.status === 'new').map((r) => r.name));
            setImportMsg(body?.message || 'قرأنا الحِزَمَ — لم تُكتَبْ أيُّ بيانات.');
        } catch (e: any) {
            setImportPlan(null);
            setImportChosen([]);
            setImportError(e?.response?.data?.message || 'تعذّرت قراءة حِزَمِ العناوينِ من الراوتر');
        } finally {
            setImportBusy(false);
        }
    };

    const runImport = async () => {
        setImportBusy(true);
        setImportError('');
        try {
            const res = await api.post('/ipam/mikrotik/import', {
                deviceId: importOpts.deviceId ? Number(importOpts.deviceId) : null,
                names: importChosen,
                towerSiteId: importOpts.towerSiteId ? Number(importOpts.towerSiteId) : null,
                poolType: importOpts.poolType,
            }, { timeout: 60000 });
            const body = res?.data ?? {};
            const imported: any[] = body?.data?.imported ?? [];
            const skipped: any[] = body?.data?.skipped ?? [];
            const warnings = imported.filter((p) => p.warning).map((p) => `${p.name}: ${p.warning}`);
            const summary = body?.message || 'انتهى الاستيراد';
            setImportOpen(false);
            setImportPlan(null);
            setImportChosen([]);
            await loadPools();
            // التحذيرُ يبقى على الشاشةِ حتى يُغلقَهُ صاحبُهُ: «مقطعانِ متفرّقانِ» لا يُقرَأانِ
            // في ثلاثِ ثوانٍ، وصاحبُها يحتاجُها ليذهبَ إلى الراوترِ ويُوحّدَ المدى.
            if (warnings.length || skipped.length) {
                setError([summary, ...warnings].filter(Boolean).join(' — '));
            } else {
                setNotice(summary);
            }
        } catch (e: any) {
            setImportError(e?.response?.data?.message || 'فشل استيراد حِزَمِ العناوينِ');
        } finally {
            setImportBusy(false);
        }
    };

    if (!canView) {
        return (
            <Box>
                <Typography variant="h4" fontWeight={700} gutterBottom>مجمّعات العناوين</Typography>
                <Alert severity="warning">هذه اللوحة تحتاج صلاحية «ipam.view».</Alert>
            </Box>
        );
    }

    const totals = pools.reduce((a, p) => ({
        total: a.total + (p.total || 0),
        used: a.used + ((p.assigned || 0) + (p.reserved || 0)),
    }), { total: 0, used: 0 });

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>مجمّعات العناوين (IPAM)</Typography>
                    <Typography variant="body2" color="text.secondary">
                        نطاق واحد لكل برج أو خدمة: كم عنواناً بقي، ومن أخذ ماذا
                    </Typography>
                </Box>
                <Box display="flex" gap={1} alignItems="center">
                    <TextField size="small" placeholder="بحث بالاسم أو النطاق أو البرج" value={search}
                        onChange={(e) => setSearch(e.target.value)}
                        InputProps={{ startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment> }} />
                    <IconButton onClick={() => { loadPools(); loadDetail(); }}><RefreshIcon /></IconButton>
                    {canManage && (
                        <Tooltip title="قراءةُ حِزَمِ «/ip/pool» من الراوترِ قبلَ كتابتِها مجمّعاتٍ">
                            <span>
                                <Button startIcon={<ImportIcon />} onClick={() => setImportOpen(true)}>
                                    استيرادٌ من الراوتر
                                </Button>
                            </span>
                        </Tooltip>
                    )}
                    {canManage && (
                        <Button variant="contained" startIcon={<AddIcon />} onClick={() => setPoolForm({ poolType: 'PPPoE' })}>
                            مجمّع جديد
                        </Button>
                    )}
                </Box>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {notice && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setNotice('')}>{notice}</Alert>}

            <Grid container spacing={2}>
                <Grid item xs={12} md={5} lg={4}>
                    <Paper sx={{ borderRadius: 3, p: 1 }}>
                        <Box display="flex" justifyContent="space-between" alignItems="center" px={1} py={0.5}>
                            <Typography variant="subtitle2">{visiblePools.length} مجمّع</Typography>
                            <Typography variant="caption" color="text.secondary">
                                {totals.used}/{totals.total} مستغل ({totals.total ? Math.round((totals.used / totals.total) * 100) : 0}%)
                            </Typography>
                        </Box>
                        {loading ? <LinearProgress /> : visiblePools.length === 0 ? (
                            <Typography variant="body2" color="text.secondary" sx={{ p: 2 }}>
                                لا مجمّعات مسجّلة — ابدأ بإنشاء نطاقٍ لأحد الأبراج
                            </Typography>
                        ) : visiblePools.map((p) => (
                            <Card key={p.id} variant="outlined" onClick={() => setSelected(p.id)}
                                sx={{
                                    mb: 1, borderRadius: 2, cursor: 'pointer', borderColor: 'divider',
                                    ...(p.id === selected ? { borderColor: 'primary.main', borderWidth: 1.5 } : {}),
                                }}>
                                <CardContent sx={{ py: 1.25, '&:last-child': { pb: 1.25 } }}>
                                    <Box display="flex" justifyContent="space-between" alignItems="center" gap={1}>
                                        <Box display="flex" alignItems="center" gap={0.75}>
                                            <LanIcon fontSize="small" color={p.isActive ? 'primary' : 'disabled'} />
                                            <Box>
                                                <Typography variant="body2" fontWeight={700}>{p.name}</Typography>
                                                <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr', display: 'block', textAlign: 'start' }}>
                                                    {p.subnet}{p.gateway ? ` · ${p.gateway}` : ''}
                                                    {p.rangeStart && p.rangeEnd ? ` · ${p.rangeStart}–${p.rangeEnd}` : ''}
                                                </Typography>
                                            </Box>
                                        </Box>
                                        <Chip size="small" label={`${p.usedPercent ?? 0}%`} color={barColor(p.usedPercent || 0)} />
                                    </Box>
                                    <LinearProgress variant="determinate" value={Math.min(100, p.usedPercent || 0)}
                                        color={barColor(p.usedPercent || 0)} sx={{ height: 7, borderRadius: 4, mt: 1 }} />
                                    <Box display="flex" gap={0.5} mt={0.75} flexWrap="wrap">
                                        <Chip size="small" variant="outlined" label={`حرّ ${p.free ?? 0}`} />
                                        <Chip size="small" variant="outlined" color="primary" label={`مخصّص ${p.assigned ?? 0}`} />
                                        {p.reserved > 0 && <Chip size="small" variant="outlined" color="warning" label={`محجوز ${p.reserved}`} />}
                                        {p.towerName && <Chip size="small" label={p.towerName} />}
                                        {!p.isActive && <Chip size="small" color="default" label="غير نشط" />}
                                        {p.capacityFault && <Chip size="small" color="error" label={p.capacityFault} />}
                                    </Box>
                                </CardContent>
                            </Card>
                        ))}
                    </Paper>
                </Grid>

                <Grid item xs={12} md={7} lg={8}>
                    {!pool ? (
                        <Paper sx={{ borderRadius: 3, p: 4, textAlign: 'center' }}>
                            <Typography color="text.secondary">اختر مجمّعاً من القائمة لعناوينه</Typography>
                        </Paper>
                    ) : (
                        <Paper sx={{ borderRadius: 3, p: 2 }}>
                            <Box display="flex" justifyContent="space-between" alignItems="flex-start" flexWrap="wrap" gap={1}>
                                <Box>
                                    <Typography variant="h6" fontWeight={800}>{pool.name}</Typography>
                                    <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr', textAlign: 'start' }}>
                                        {pool.subnet} · بوابة {pool.gateway || '—'} · DNS {[pool.dns1, pool.dns2].filter(Boolean).join(' / ') || '—'}
                                        {pool.vlanId ? ` · VLAN ${pool.vlanId}` : ''}
                                    </Typography>
                                    {pool.rangeStart && pool.rangeEnd && (
                                        <Typography variant="caption" color="text.secondary"
                                            sx={{ direction: 'ltr', textAlign: 'start', display: 'block' }}>
                                            {`${pool.rangeStart}–${pool.rangeEnd}`}
                                        </Typography>
                                    )}
                                    <Box display="flex" gap={0.5} mt={0.5} flexWrap="wrap">
                                        <Chip size="small" label={pool.poolType || 'PPPoE'} />
                                        {pool.sourceRouterId && (
                                            <Tooltip title={pool.syncedAt
                                                ? `آخرُ قراءةٍ من الراوترِ: ${new Date(pool.syncedAt).toLocaleString('ar-SY')}`
                                                : 'حِزمةٌ كتبَها الراوترُ'}>
                                                <Chip size="small" color="info" variant="outlined" label={`من الراوتر #${pool.sourceRouterId}`}
                                                    onClick={() => navigate('/mikrotik-devices')} />
                                            </Tooltip>
                                        )}
                                        {pool.towerName && <Chip size="small" color="info" label={pool.towerName} onClick={() => navigate('/towers')} />}
                                        {pool.notes && <Chip size="small" variant="outlined" label={pool.notes} />}
                                    </Box>
                                </Box>
                                <Box display="flex" gap={1} alignItems="center">
                                    {canManage && (
                                        <Button size="small" variant="contained" startIcon={<AddIcon />}
                                            onClick={() => setAssignForm({ client: null, address: '', mac: '', purpose: '' })}>
                                            تخصيص عنوان
                                        </Button>
                                    )}
                                    {canManage && (
                                        <Tooltip title="حذف المجمّع">
                                            <IconButton size="small" color="error" onClick={() => removePool(pool)}>
                                                <DeleteIcon fontSize="small" />
                                            </IconButton>
                                        </Tooltip>
                                    )}
                                </Box>
                            </Box>

                            <Grid container spacing={1} sx={{ mt: 0.5 }}>
                                {[
                                    { k: 'السعة', v: usage?.total ?? pool.total, c: 'default' as const },
                                    { k: 'مخصّص', v: usage?.assigned ?? pool.assigned, c: 'primary' as const },
                                    { k: 'محجوز', v: usage?.reserved ?? pool.reserved, c: 'warning' as const },
                                    { k: 'حرّ', v: usage?.free ?? pool.free, c: 'success' as const },
                                ].map((s) => (
                                    <Grid item xs={3} key={s.k}>
                                        <Card variant="outlined" sx={{ borderRadius: 2, textAlign: 'center' }}>
                                            <CardContent sx={{ py: 1, '&:last-child': { pb: 1 } }}>
                                                <Typography variant="caption" color="text.secondary">{s.k}</Typography>
                                                <Typography variant="h6" fontWeight={800} color={`${s.c}.main`}>{s.v ?? '—'}</Typography>
                                            </CardContent>
                                        </Card>
                                    </Grid>
                                ))}
                            </Grid>

                            <Divider sx={{ my: 1.5 }} />

                            {busyRow ? <LinearProgress /> : (
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>العنوان</TableCell>
                                            <TableCell>المشترك</TableCell>
                                            <TableCell>MAC</TableCell>
                                            <TableCell>الغرض</TableCell>
                                            <TableCell>أُخدِذ في</TableCell>
                                            {canManage && <TableCell align="center">تحرير</TableCell>}
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {assignments.length === 0 ? (
                                            <TableRow>
                                                <TableCell colSpan={canManage ? 6 : 5} align="center" sx={{ py: 3 }}>
                                                    لا عناوين مخصّصة في هذا المجمّع — السعة كلها حرّة
                                                </TableCell>
                                            </TableRow>
                                        ) : assignments.map((a) => (
                                            <TableRow key={a.id} hover>
                                                <TableCell sx={{ direction: 'ltr', textAlign: 'start', fontFamily: 'monospace' }}>
                                                    {a.address}
                                                </TableCell>
                                                <TableCell>
                                                    {a.clientId ? (
                                                        <Tooltip title="فتح بطاقة المشترك">
                                                            <Chip size="small" color="primary" label={a.clientName || a.clientUsername}
                                                                onClick={() => navigate(`/clients/${a.clientId}/overview`)} />
                                                        </Tooltip>
                                                    ) : (
                                                        <Typography variant="body2" color="text.secondary">حجز بلا مشترك</Typography>
                                                    )}
                                                </TableCell>
                                                <TableCell sx={{ direction: 'ltr', textAlign: 'start' }}>
                                                    <Typography variant="caption">{a.macAddress || '—'}</Typography>
                                                </TableCell>
                                                <TableCell>{a.purpose || '—'}</TableCell>
                                                <TableCell>
                                                    <Typography variant="caption">
                                                        {a.assignedAt ? new Date(a.assignedAt).toLocaleDateString('ar-SY') : '—'}
                                                    </Typography>
                                                </TableCell>
                                                {canManage && (
                                                    <TableCell align="center">
                                                        <Tooltip title="تحرير العنوان وإعادته للنطاق">
                                                            <IconButton size="small" onClick={() => release(a)}>
                                                                <CloseIcon fontSize="small" />
                                                            </IconButton>
                                                        </Tooltip>
                                                    </TableCell>
                                                )}
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}
                            {pool.capacityFault && (
                                <Alert severity="warning" sx={{ mt: 1.5 }}>{pool.capacityFault}</Alert>
                            )}
                        </Paper>
                    )}
                </Grid>
            </Grid>

            {/* إنشاء مجمّع */}
            <PoolDialog open={!!poolForm} form={poolForm} setForm={setPoolForm}
                busy={busyRow} onClose={() => setPoolForm(null)} onSave={createPool} />

            {/* استيرادٌ من الراوتر */}
            <ImportDialog
                open={importOpen}
                opts={importOpts}
                setOpts={setImportOpts}
                routers={routers}
                towers={towers}
                busy={importBusy}
                plan={importPlan}
                chosen={importChosen}
                setChosen={setImportChosen}
                message={importMsg}
                error={importError}
                onClose={closeImport}
                onRead={readRouterPools}
                onImport={runImport}
            />

            {/* تخصيص عنوان */}
            {assignForm && (
                <AssignDialog
                    open={!!assignForm}
                    form={assignForm}
                    setForm={setAssignForm}
                    clients={clients}
                    pool={pool}
                    busy={busyRow}
                    onClose={() => setAssignForm(null)}
                    onSave={saveAssign}
                    onSuggest={suggestNext}
                />
            )}
        </Box>
    );
}

function PoolDialog({ open, form, setForm, busy, onClose, onSave }: any) {
    if (!open) return null;
    const set = (k: string) => (e: any) => setForm({ ...form, [k]: e.target.value });
    return (
        <DialogHost open={open} onClose={onClose} title="مجمّع عناوين جديد" busy={busy} onSave={onSave}
                invalid={!form?.name?.trim() || !form?.subnet?.trim()}>
                <Grid container spacing={2}>
                    <Grid item xs={12} md={6}>
                        <TextField fullWidth size="small" label="اسم المجمّع" value={form.name || ''} onChange={set('name')}
                            placeholder="pool-almezen-1" autoFocus />
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <TextField fullWidth size="small" label="النطاق (CIDR)" value={form.subnet || ''} onChange={set('subnet')}
                            placeholder="10.20.30.0/22" helperText="قناع /30 أو أصغر ليبقى عنوانٌ قابل للتخصيص"
                            sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }} />
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <TextField fullWidth size="small" label="البوابة" value={form.gateway || ''} onChange={set('gateway')}
                            placeholder="10.20.30.1" sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }} />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField fullWidth size="small" label="DNS 1" value={form.dns1 || ''} onChange={set('dns1')}
                            placeholder="8.8.8.8" sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }} />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField fullWidth size="small" label="DNS 2" value={form.dns2 || ''} onChange={set('dns2')}
                            placeholder="8.8.4.4" sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }} />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField select fullWidth size="small" label="النوع" value={form.poolType || 'PPPoE'} onChange={set('poolType')}>
                            {POOL_TYPES.map((t) => <MenuItem key={t} value={t}>{t}</MenuItem>)}
                        </TextField>
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField fullWidth size="small" type="number" label="VLAN" value={form.vlanId || ''} onChange={set('vlanId')}
                            inputProps={{ min: 1, max: 4094 }} />
                    </Grid>
                    <Grid item xs={12}>
                        <TextField fullWidth size="small" multiline minRows={2} label="ملاحظة" value={form.notes || ''} onChange={set('notes')} />
                    </Grid>
                </Grid>
        </DialogHost>
    );
}

function AssignDialog({ open, form, setForm, clients, pool, busy, onClose, onSave, onSuggest }: any) {
    if (!open) return null;
    return (
        <DialogHost open={open} onClose={onClose} title={`تخصيص عنوان في ${pool?.name || ''}`} busy={busy}
            onSave={onSave} saveLabel="تخصيص" invalid={!form.client && !form.address?.trim()}>
            <Grid container spacing={2}>
                <Grid item xs={12}>
                    <Autocomplete
                        options={clients}
                        getOptionLabel={(c: any) => `${c.fullName || c.username}${c.phone ? ` — ${c.phone}` : ''}`}
                        value={form.client ?? null}
                        onChange={(_, v) => setForm({ ...form, client: v })}
                        filterOptions={(opts, { inputValue }) => {
                            const q = (inputValue || '').trim().toLowerCase();
                            if (!q) return opts.slice(0, 50);
                            return opts.filter((c: any) => [c.fullName, c.username, c.phone]
                                .some((v) => v && String(v).toLowerCase().includes(q))).slice(0, 50);
                        }}
                        isOptionEqualToValue={(o: any, v: any) => o.id === v?.id}
                        renderInput={(params) => (
                            <TextField {...params} label="المشترك" size="small"
                                helperText="اتركه فارغاً لحجز عنوانٍ للإدارة بلا مشترك" />
                        )}
                    />
                </Grid>
                <Grid item xs={12}>
                    <TextField fullWidth size="small" label="عنوان محدّد (اختياري)" value={form.address || ''}
                        placeholder={pool?.subnet ? `من ${pool.subnet}` : ''}
                        onChange={(e) => setForm({ ...form, address: e.target.value })}
                        sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }}
                        InputProps={{
                            endAdornment: (
                                <InputAdornment position="end">
                                    <Button size="small" onClick={onSuggest}>أول فارغ</Button>
                                </InputAdornment>
                            ),
                        }} />
                </Grid>
                <Grid item xs={12} md={6}>
                    <TextField fullWidth size="small" label="MAC" value={form.mac || ''}
                        onChange={(e) => setForm({ ...form, mac: e.target.value })}
                        sx={{ '& .MuiOutlinedInput-input': { direction: 'ltr' } }} />
                </Grid>
                <Grid item xs={12} md={6}>
                    <TextField fullWidth size="small" label="الغرض" value={form.purpose || ''}
                        placeholder="مشترك، إدارة، كاميرا…"
                        onChange={(e) => setForm({ ...form, purpose: e.target.value })} />
                </Grid>
            </Grid>
        </DialogHost>
    );
}

function ImportDialog({ open, opts, setOpts, routers, towers, busy, plan, chosen, setChosen,
    message, error, onClose, onRead, onImport }: any) {
    if (!open) return null;

    const rows: any[] = plan ?? [];
    const selectable = rows.filter((r) => r.status === 'new').map((r) => r.name);
    const blocked = rows.length - selectable.length;
    const toggle = (name: string) => setChosen(
        chosen.includes(name) ? chosen.filter((n: string) => n !== name) : [...chosen, name]);
    const stateOf = (s: string) => PLAN_STATES[s] ?? { label: s, color: 'default' as const };

    return (
        <Dialog open={open} onClose={busy ? undefined : onClose} maxWidth="md" fullWidth>
            <DialogTitle>استيرادُ حِزَمِ العناوينِ من الراوتر</DialogTitle>
            <DialogContent>
                <Grid container spacing={2} sx={{ mb: 1.5 }}>
                    <Grid item xs={12} md={4}>
                        <TextField select fullWidth size="small" label="الراوتر" value={opts.deviceId}
                            onChange={(e) => setOpts({ ...opts, deviceId: e.target.value })}
                            helperText="«الافتراضي» هي العلبةُ المعتمدةُ في اللوحة">
                            <MenuItem value="">الافتراضي</MenuItem>
                            {routers.map((d: any) => (
                                <MenuItem key={d.id} value={String(d.id)}>{d.name || `#${d.id}`}</MenuItem>
                            ))}
                        </TextField>
                    </Grid>
                    <Grid item xs={12} md={4}>
                        <TextField select fullWidth size="small" label="النوع" value={opts.poolType}
                            onChange={(e) => setOpts({ ...opts, poolType: e.target.value })}>
                            {POOL_TYPES.map((t) => <MenuItem key={t} value={t}>{t}</MenuItem>)}
                        </TextField>
                    </Grid>
                    <Grid item xs={12} md={4}>
                        <TextField select fullWidth size="small" label="البرج" value={opts.towerSiteId}
                            onChange={(e) => setOpts({ ...opts, towerSiteId: e.target.value })}
                            helperText="اختياري — يُنسَبُ المجمّعُ إليهِ">
                            <MenuItem value="">بلا برجٍ</MenuItem>
                            {towers.map((t: any) => (
                                <MenuItem key={t.id} value={String(t.id)}>{t.name || `#${t.id}`}</MenuItem>
                            ))}
                        </TextField>
                    </Grid>
                </Grid>

                <Box display="flex" gap={1.5} alignItems="center" mb={1.5} flexWrap="wrap">
                    <Button variant="outlined" size="small" onClick={onRead} disabled={busy}>
                        {busy && rows.length === 0 ? 'جارٍ القراءة…' : 'قراءةُ الحِزَمِ'}
                    </Button>
                    {rows.length > 0 && (
                        <Typography variant="caption" color="text.secondary">
                            {`${rows.length} حزمةٌ عندَ الراوترِ · ${selectable.length} جاهزةٌ · ${blocked} مجنّبةٌ`}
                        </Typography>
                    )}
                </Box>

                {error && <Alert severity="error" sx={{ mb: 1.5 }}>{error}</Alert>}
                {busy && rows.length === 0 && <LinearProgress sx={{ mb: 1.5 }} />}
                {!busy && rows.length === 0 && !error ? (
                    <Typography variant="body2" color="text.secondary" sx={{ py: 2 }}>
                        «قراءةُ الحِزَمِ» تعرضُ ما في «/ip/pool» وماذا ستفعلُ اللوحةُ بكلِّ حزمةٍ —
                        لا تُكتَبُ أيُّ بياناتٍ قبلَ أن تختارَ أنتَ.
                    </Typography>
                ) : rows.length === 0 ? null : (
                    <>
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell width={44} align="center" />
                                    <TableCell>الحزمةُ</TableCell>
                                    <TableCell>المدى كما كتبَهُ الراوترُ</TableCell>
                                    <TableCell>الشبكةُ المقترحةُ</TableCell>
                                    <TableCell align="center">السعةُ</TableCell>
                                    <TableCell>الحالةُ</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {rows.map((r) => {
                                    const st = stateOf(r.status);
                                    const can = r.status === 'new';
                                    return (
                                        <TableRow key={r.name} hover>
                                            <TableCell align="center">
                                                {can ? (
                                                    <Checkbox size="small" checked={chosen.includes(r.name)}
                                                        onChange={() => toggle(r.name)}
                                                        inputProps={{ 'aria-label': `اختيارُ ${r.name}` }} />
                                                ) : <Checkbox size="small" disabled inputProps={{ 'aria-label': `${r.name} غيرُ قابلةٍ للاستيراد` }} />}
                                            </TableCell>
                                            <TableCell>
                                                <Typography variant="body2" fontWeight={700}>{r.name}</Typography>
                                                {r.comment && <Typography variant="caption" color="text.secondary">{r.comment}</Typography>}
                                            </TableCell>
                                            <TableCell sx={{ direction: 'ltr', textAlign: 'start', fontFamily: 'monospace' }}>
                                                <Typography variant="caption">{r.ranges || '—'}</Typography>
                                                {r.spanCount > 1 && (
                                                    <Tooltip title="مقاطعُ متفرّقةٌ في سطرٍ واحدٍ: السعةُ تجمعُها، والفراغاتُ بينَها لا يعبّرُ عنها نموذجُ اللوحةِ">
                                                        <Chip size="small" color="warning" variant="outlined" label={`${r.spanCount} مقاطعَ`}
                                                            sx={{ mr: 0.5 }} />
                                                    </Tooltip>
                                                )}
                                            </TableCell>
                                            <TableCell sx={{ direction: 'ltr', textAlign: 'start', fontFamily: 'monospace' }}>
                                                <Typography variant="caption">
                                                    {r.subnet ? `${r.subnet}${r.rangeStart ? ` · ${r.rangeStart}–${r.rangeEnd}` : ''}` : '—'}
                                                </Typography>
                                            </TableCell>
                                            <TableCell align="center">
                                                <Typography variant="body2">{r.capacity ?? '—'}</Typography>
                                            </TableCell>
                                            <TableCell>
                                                <Chip size="small" color={st.color} label={st.label} />
                                                {r.reason && (
                                                    <Typography variant="caption" display="block" color="text.secondary" sx={{ mt: 0.25 }}>
                                                        {r.reason}
                                                    </Typography>
                                                )}
                                            </TableCell>
                                        </TableRow>
                                    );
                                })}
                            </TableBody>
                        </Table>
                        {message && (
                            <Alert severity="info" sx={{ mt: 1.5 }}>{message}</Alert>
                        )}
                        {blocked > 0 && (
                            <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                                المجنّبةُ لا تُلغى من الراوترِ ولا تُكتبُ مجمّعاً ثانياً: سببُها مكتوبٌ عندَ كلِّ واحدةٍ.
                            </Typography>
                        )}
                    </>
                )}
            </DialogContent>
            <DialogActions>
                <Button onClick={onClose} disabled={busy}>إلغاء</Button>
                <Button variant="contained" onClick={onImport}
                    disabled={busy || rows.length === 0 || chosen.length === 0}>
                    {busy ? 'جارٍ الاستيراد…' : `استيرادُ ${chosen.length} مجمّعاً`}
                </Button>
            </DialogActions>
        </Dialog>
    );
}

function DialogHost({ open, onClose, title, busy, onSave, saveLabel = 'حفظ', invalid, children }: any) {
    return (
        <Dialog open={open} onClose={busy ? undefined : onClose} maxWidth="sm" fullWidth>
            <DialogTitle>{title}</DialogTitle>
            <DialogContent>{children}</DialogContent>
            <DialogActions>
                <Button onClick={onClose} disabled={busy}>إلغاء</Button>
                <Button variant="contained" onClick={onSave} disabled={busy || invalid}>
                    {busy ? 'جارٍ الحفظ…' : saveLabel}
                </Button>
            </DialogActions>
        </Dialog>
    );
}
