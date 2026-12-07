import { useState, useEffect } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer,
    TableHead, TableRow, Button, Chip, IconButton, Dialog, DialogTitle,
    DialogContent, DialogActions, TextField, Switch, FormControlLabel,
    Alert, CircularProgress, Tooltip, Stack, MenuItem, Select,
    FormControl, InputLabel, Avatar, FormHelperText,
} from '@mui/material';
import {
    Add as AddIcon, Refresh as RefreshIcon, Edit as EditIcon,
    Delete as DeleteIcon, Wifi as WifiIcon, WifiOff as WifiOffIcon,
    NetworkCheck as CheckIcon, Router as RouterIcon,
    CellTower as TowerIcon,
    VpnKey as VpnIcon, Security as RadiusIcon,
} from '@mui/icons-material';
import api from '../services/api';

interface MikroTikDevice {
    id: number;
    name: string;
    region?: string;
    ipAddress: string;
    vpnIp?: string;
    publicIp?: string;
    connectionType?: string; // L2TP | WireGuard | Direct
    serverMode?: string; // PPPoE | HotSpot — يقرّرُ أين تُقرأُ الجلساتُ ومن يصادقُ
    username: string;
    apiPort: number;
    hasPassword?: boolean;
    hasRadiusSecret?: boolean;
    isEnabled: boolean;
    isOnline: boolean;
    status?: string;
    lastCheckedAt?: string;
    lastError?: string;
    routerIdentity?: string;
    routerOsVersion?: string;
    radiusWarnings?: string[]; // من الفحص وحده: غائبٌ = لم يُفحص بعدُ
    towerAdoption?: TowerAdoption | null; // من رميةِ الإضافةِ أو قراءةِ التجهيزاتِ وحدها
    location?: string;
    notes?: string;
    clientsCount?: number; // من الـ backend إن وُجد
    clients?: any[];
}

/** نتيجةُ رميةِ إبراجٍ واحدة — لا تُخزَّن: تظهرُ في ردِّ الإضافةِ أو زرِّ القراءة. */
interface TowerAdoption {
    towerSiteId: number;
    towerName?: string;
    towerIsNew: boolean;
    equipmentSeen: number;
    equipmentAdded: number;
    equipmentRefreshed: number;
    notes?: string[];
    readFailure?: string | null;
    equipmentRead: boolean;
    sentence?: string;
}

/** سطرٌ من جدول nas بقاعدة RADIUS — السرُّ طولٌ ومصدرٌ، لا قيمة. */
interface NasBoardRow {
    deviceId?: number | null;
    name?: string;
    region?: string;
    serverMode?: string;
    host?: string;
    registered: boolean;
    orphan: boolean;
    type?: string;
    description?: string;
    secretFrom?: string;
    secretLength: number;
}

interface NasBoard {
    /** false = «لم تُقرأ» — لا يجوز عرضُها كفراغ. */
    readable: boolean;
    globalSecretConfigured: boolean;
    rows: NasBoardRow[];
}

const emptyForm = {
    name: '',
    region: '',
    ipAddress: '',
    vpnIp: '',
    publicIp: '',
    connectionType: 'WireGuard',
    serverMode: 'PPPoE',
    username: 'admin',
    password: '',
    apiPort: 8728,
    radiusSecret: '',
    isEnabled: true,
    location: '',
    notes: '',
};

const vpnColors: Record<string, 'primary' | 'warning' | 'default' | 'info'> = {
    WireGuard: 'primary',
    L2TP: 'warning',
    Direct: 'default',
};

export default function MikroTikDevices() {
    const [devices, setDevices] = useState<MikroTikDevice[]>([]);
    const [loading, setLoading] = useState(true);
    const [checking, setChecking] = useState(false);
    const [dialogOpen, setDialogOpen] = useState(false);
    const [deleteDialogOpen, setDeleteDialogOpen] = useState(false);
    const [editingId, setEditingId] = useState<number | null>(null);
    const [form, setForm] = useState(emptyForm);
    const [selectedDevice, setSelectedDevice] = useState<MikroTikDevice | null>(null);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [submitting, setSubmitting] = useState(false);
    const [adoption, setAdoption] = useState<TowerAdoption | null>(null);
    const [scanningId, setScanningId] = useState<number | null>(null);
    const [nasBoard, setNasBoard] = useState<NasBoard | null>(null);

    useEffect(() => {
        fetchDevices();
    }, []);

    // قاعدةُ RADIUS لا سببَ لفتحِ جدولِها قبلَ أن ينظرَ إليه أحدٌ. وعمودُ RADIUS في جدولِ
    // السيرفراتِ يسألُ «مسجَّلٌ في nas؟ ومن أينَ سرُّهُ؟» — فلا تُعرَضُ الصفحةُ قبلَ أن تُعلَم.
    useEffect(() => {
        fetchNas(true);
    }, []);

    const fetchNas = async (quiet = false) => {
        try {
            const res = await api.get('/mikrotik-devices/nas');
            const payload = res.data?.data ?? res.data;
            setNasBoard({
                readable: payload?.readable === true,
                globalSecretConfigured: payload?.globalSecretConfigured === true,
                rows: Array.isArray(payload?.rows) ? payload.rows : [],
            });
        } catch (err: any) {
            // فراغٌ هنا كذبةٌ: الجدولُ قد يكون ملياناً ونحن لم نصل إليه.
            if (!quiet) setError(err.response?.data?.message || 'تعذّرت قراءة جدول nas من قاعدة RADIUS');
            setNasBoard(null);
        }
    };

    const fetchDevices = async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/mikrotik-devices');
            const payload = res.data?.data ?? res.data;
            const list = Array.isArray(payload) ? payload : payload?.data ?? [];
            // ترتيب حسب المنطقة ثم الاسم
            list.sort((a: MikroTikDevice, b: MikroTikDevice) => {
                const r = (a.region || '').localeCompare(b.region || '', 'ar');
                return r !== 0 ? r : (a.name || '').localeCompare(b.name || '');
            });
            setDevices(list);
        } catch (err: any) {
            setError(err.response?.data?.message || err.message || 'فشل تحميل أجهزة MikroTik');
            setDevices([]);
        } finally {
            setLoading(false);
        }
    };

    const handleCheckAll = async () => {
        setChecking(true);
        setError('');
        try {
            const res = await api.post('/mikrotik-devices/check-all');
            const payload = res.data?.data ?? res.data;
            const list = Array.isArray(payload) ? payload : [];
            if (list.length) {
                list.sort((a: MikroTikDevice, b: MikroTikDevice) =>
                    (a.region || '').localeCompare(b.region || '', 'ar')
                );
                setDevices(list);
            } else await fetchDevices();
            setSuccess('تم فحص اتصال جميع الأجهزة');
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل فحص الأجهزة');
        } finally {
            setChecking(false);
        }
    };

    const handleCheckOne = async (id: number) => {
        setError('');
        try {
            const res = await api.post(`/mikrotik-devices/${id}/check`);
            if (res.data?.success === false) {
                setError(res.data?.message || 'تعذّر فحص هذا الجهاز.');
                return;
            }
            const data = res.data?.data ?? res.data;
            setDevices((prev) => prev.map((d) => (d.id === id ? { ...d, ...data } : d)));
        } catch (err: any) {
            // زرٌّ يضغطه المهندس ولا يتحرك شيء في الشاشة: الرفضُ يجب أن يظهر في صفّه.
            console.error(err);
            setError(err?.response?.data?.message || 'تعذّر الاتصال بالسيرفر لفحص الجهاز.');
        }
    };

    /**
     * قراءة ما على السيرفر من تجهيزات. للراوتر الذي لم يُجب وقت الإضافة — أُضيف والنفق
     * لم يُرفَع، أو رُفِع النفق بعدها. لا يقطع جلسة ولا يلمس إعداداً: يقرأ جيران الراوتر.
     */
    const handleScanTower = async (id: number) => {
        setError('');
        setScanningId(id);
        try {
            const res = await api.post(`/mikrotik-devices/${id}/scan-tower`);
            const report: TowerAdoption | null = res.data?.data ?? null;
            if (res.data?.success === false || !report) {
                setError(res.data?.message || 'تعذّر إبراج السيرفر أو قراءة تجهيزاته.');
                return;
            }
            setAdoption(report);
            setSuccess(report.sentence || 'تمت القراءة');
            setTimeout(() => setSuccess(''), 12000);
        } catch (err: any) {
            console.error(err);
            setError(err?.response?.data?.message || 'تعذّر الاتصال بالسيرفر لقراءة تجهيزاته.');
        } finally {
            setScanningId(null);
        }
    };

    const openCreate = () => {
        setEditingId(null);
        setForm(emptyForm);
        setError('');
        setDialogOpen(true);
    };

    const openEdit = (device: MikroTikDevice) => {
        setEditingId(device.id);
        setForm({
            name: device.name || '',
            region: device.region || '',
            ipAddress: device.ipAddress || '',
            vpnIp: device.vpnIp || '',
            publicIp: device.publicIp || '',
            connectionType: device.connectionType || 'WireGuard',
            serverMode: device.serverMode || 'PPPoE',
            username: device.username || 'admin',
            password: '',
            apiPort: device.apiPort || 8728,
            radiusSecret: '',
            isEnabled: device.isEnabled,
            location: device.location || '',
            notes: device.notes || '',
        });
        setError('');
        setDialogOpen(true);
    };

    const handleSave = async () => {
        if (!form.name || !form.ipAddress) {
            setError('الاسم وعنوان IP مطلوبان');
            return;
        }
        if (!editingId && !form.password) {
            setError('كلمة مرور الجهاز مطلوبة عند الإضافة');
            return;
        }
        setSubmitting(true);
        setError('');
        try {
            const body = {
                ...form,
                vpnIp: form.vpnIp || form.ipAddress,
                apiPort: Number(form.apiPort),
                connectionType: form.connectionType || 'WireGuard',
                serverMode: form.serverMode === 'HotSpot' ? 'HotSpot' : 'PPPoE',
            };
            if (editingId) {
                await api.put(`/mikrotik-devices/${editingId}`, body);
                setSuccess('تم تحديث الجهاز بنجاح');
            } else {
                const res = await api.post('/mikrotik-devices', body);
                const added: TowerAdoption | null = res.data?.data?.towerAdoption ?? null;
                // الإضافةُ تُبرِجُ السيرفرَ وتقرأُ ما عليهِ، والجملةُ تقولُ عددَ العلَبِ أو
                // لماذا لم تُقرَأ: «تمت الإضافة» وحدها تُغوِطُ برجاً لا يُعرَفُ عتادُه.
                setAdoption(added);
                setSuccess(added?.sentence || res.data?.message || 'تم إضافة الجهاز بنجاح');
                setTimeout(() => setSuccess(''), 12000);
                setDialogOpen(false);
                await fetchDevices();
                // الكتابةُ في nas تحدثُ مع حفظِ الجهازِ في الخلفية، فالعمودُ الذي يقرؤُ
                // الجدولَ يجبُ أن يُقرأَ من جديدٍ وإلا بقيَ «لا NAS» بعدَ أن سُطِّر.
                await fetchNas(true);
                return;
            }
            setTimeout(() => setSuccess(''), 3000);
            setDialogOpen(false);
            await fetchDevices();
            await fetchNas(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الحفظ');
        } finally {
            setSubmitting(false);
        }
    };

    const confirmDelete = (device: MikroTikDevice) => {
        setSelectedDevice(device);
        setDeleteDialogOpen(true);
    };

    const handleDelete = async () => {
        if (!selectedDevice) return;
        setSubmitting(true);
        try {
            await api.delete(`/mikrotik-devices/${selectedDevice.id}`);
            setDeleteDialogOpen(false);
            setSuccess('تم حذف الجهاز');
            setTimeout(() => setSuccess(''), 3000);
            await fetchDevices();
            await fetchNas(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الحذف');
            setDeleteDialogOpen(false);
        } finally {
            setSubmitting(false);
        }
    };

    const getClientCount = (d: MikroTikDevice) =>
        d.clientsCount ?? d.clients?.length ?? '—';

    /**
     * عمودُ RADIUS كما يُلفَظُ في الميدان: «OK» لا تقولُ للمشغّلِ شيئًا إن كانَ السرُّ
     * مكتوبًا في البطاقةِ أو مستعارًا من الإعدادِ العام، ولا إنَّ الراوترَ غيرَ موجودٍ
     * في جدولِ nas أصلًا فيُرفَضُ اتصالُهُ ولا يُدرى السبب.
     */
    const radiusChip = (d: MikroTikDevice) => {
        if (!nasBoard || !nasBoard.readable) {
            // لم تُقرَأْ جدولُ nas: الشهادةُ على الجاهزيّةِ ليستْ من عندنا.
            return (
                <Tooltip title="لم تُقرَأْ جدولُ nas من قاعدة RADIUS">
                    <Chip
                        label={d.hasRadiusSecret ? 'سرٌّ؟' : 'لم تُقرأ'}
                        size="small"
                        variant="outlined"
                        color="default"
                    />
                </Tooltip>
            );
        }
        const row = nasBoard.rows.find((r) => r.deviceId === d.id);
        if (!row || !row.registered) {
            return (
                <Tooltip title="لا سطر لهذا السيرفر في جدول nas — سجّله من صفحة «جدول NAS» وإلا رُفضت طلبات الراوتر">
                    <Chip label="لا NAS" size="small" variant="outlined" color="warning" />
                </Tooltip>
            );
        }
        if (row.secretFrom === 'بلا سرّ') {
            return (
                <Tooltip title="السطر موجود في nas بلا سر — المصادقة سترفض">
                    <Chip label="بلا سرّ" size="small" variant="outlined" color="error" />
                </Tooltip>
            );
        }
        const individual = row.secretFrom === 'جهاز';
        return (
            <Tooltip
                title={individual
                    ? `سرٌّ فرديّ بطول ${row.secretLength} حرفًا — يجب أن يطابق ما في الراوتر`
                    : 'السرّ هو السرّ العام المضبوط في اللوحة'}
            >
                <Chip
                    icon={<RadiusIcon sx={{ fontSize: 16 }} />}
                    label={individual ? 'فردي' : 'عام'}
                    color="success"
                    size="small"
                    variant="outlined"
                />
            </Tooltip>
        );
    };

    const statusChip = (d: MikroTikDevice) => {
        const online = d.isOnline || d.status === 'Online';
        if (online) {
            return (
                <Chip
                    icon={<WifiIcon />}
                    label="متصل"
                    color="success"
                    size="small"
                    sx={{ fontWeight: 600 }}
                />
            );
        }
        // «غير متصل» جوابٌ أطلقهُ فحصٌ طرقَ الراوترَ على منفذِ API نفسِه؛ أمَّا بطاقةٌ لم
        // يَسألْها أحدٌ بعدُ فلا تُعرَضُ ساقطةً، وإلا هرَبَ المشغّلُ ليُصلِحَ وصلةً سليمةً (#280).
        if (!d.lastCheckedAt && d.status !== 'Offline') {
            return (
                <Tooltip title="لم يُسأل هذا الراوتر بعدُ — اضغط فحص الاتصال ليفتح عليه جلسة API">
                    <Chip
                        icon={<WifiOffIcon />}
                        label="لم يُفحص"
                        color="default"
                        size="small"
                        variant="outlined"
                    />
                </Tooltip>
            );
        }
        return (
            <Chip
                icon={<WifiOffIcon />}
                label="غير متصل"
                color="error"
                size="small"
                variant="outlined"
                sx={{ fontWeight: 600 }}
            />
        );
    };

    // نمطُ الخدمةِ ليس زينةً: به تُقرأُ الجلساتُ من `/ppp/active` أو `/ip/hotspot/active`،
    // وبه يحكمُ الفحصُ على جاهزيّةِ الراديوسِ — فراوترٌ يصادقُ محلياً يبدو «متصلاً» بلا دليلٍ.
    const modeChip = (mode?: string) => (
        <Chip
            label={mode === 'HotSpot' ? 'HotSpot' : 'PPPoE'}
            color={mode === 'HotSpot' ? 'info' : 'default'}
            size="small"
            variant="outlined"
        />
    );

    const vpnChip = (type?: string) => {
        const t = type || 'L2TP';
        return (
            <Chip
                icon={<VpnIcon sx={{ fontSize: 16 }} />}
                label={t}
                color={vpnColors[t] || 'default'}
                size="small"
                variant="outlined"
            />
        );
    };

    return (
        <Box>
            <Stack
                direction="row"
                justifyContent="space-between"
                alignItems="center"
                mb={3}
                flexWrap="wrap"
                gap={1}
            >
                <Stack direction="row" alignItems="center" spacing={1.5}>
                    <Avatar sx={{ bgcolor: 'primary.main', width: 40, height: 40 }}>
                        <RouterIcon />
                    </Avatar>
                    <Box>
                        <Typography variant="h4" sx={{ fontWeight: 700 }}>
                            أجهزة MikroTik / VPN
            </Typography>
                        <Typography variant="body2" color="text.secondary">
                            إدارة الفروع والاتصالات عبر WireGuard و L2TP
            </Typography>
                    </Box>
                </Stack>

                <Stack direction="row" spacing={1}>
                    <Button
                        variant="outlined"
                        startIcon={checking ? <CircularProgress size={18} /> : <CheckIcon />}
                        onClick={handleCheckAll}
                        disabled={checking}
                    >
                        فحص الكل
          </Button>
                    <Button variant="outlined" startIcon={<RefreshIcon />} onClick={fetchDevices}>
                        تحديث
          </Button>
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>
                        إضافة جهاز
          </Button>
                </Stack>
            </Stack>

            {error && (
                <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                    {error}
                </Alert>
            )}
            {success && (
                <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>
                    {success}
                </Alert>
            )}
            {adoption && (
                <Alert
                    severity={adoption.readFailure ? 'warning' : 'success'}
                    sx={{ mb: 2 }}
                    onClose={() => setAdoption(null)}
                >
                    {adoption.readFailure
                        ? `بُرِّجَ السيرفر إلى «${adoption.towerName}» ولم تُقرَأ تجهيزاته: ${adoption.readFailure}`
                        : `برج «${adoption.towerName}» — ${adoption.equipmentSeen} تجهيزاً قُرِئ عليه، الجديد منها ${adoption.equipmentAdded}`}
                    {(adoption.notes?.length ?? 0) > 0 && (
                        <ul style={{ margin: '6px 0 0', paddingRight: '18px' }}>
                            {adoption.notes!.map((note, i) => <li key={i}>{note}</li>)}
                        </ul>
                    )}
                </Alert>
            )}
            <TableContainer component={Paper} sx={{ borderRadius: 3, boxShadow: 2 }}>
                <Table size="medium">
                    <TableHead>
                        <TableRow sx={{ bgcolor: 'action.hover' }}>
                            <TableCell sx={{ fontWeight: 700 }}>المنطقة</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>MikroTik</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>VPN</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>IP</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>API</TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>RADIUS</TableCell>
                            <TableCell sx={{ fontWeight: 700 }} align="center">
                                العملاء
              </TableCell>
                            <TableCell sx={{ fontWeight: 700 }}>الحالة</TableCell>
                            <TableCell sx={{ fontWeight: 700 }} align="center">
                                إجراءات
              </TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {loading ? (
                            <TableRow>
                                <TableCell colSpan={9} align="center" sx={{ py: 8 }}>
                                    <CircularProgress />
                                </TableCell>
                            </TableRow>
                        ) : devices.length === 0 ? (
                            <TableRow>
                                <TableCell colSpan={9} align="center" sx={{ py: 6 }}>
                                    <Typography color="text.secondary">
                                        لا توجد أجهزة — أضف سيرفر MikroTik من الزر أعلاه
                  </Typography>
                                </TableCell>
                            </TableRow>
                        ) : (
                                    devices.map((d) => (
                                        <TableRow key={d.id} hover sx={{ '&:last-child td': { border: 0 } }}>
                                            <TableCell>
                                                <Typography fontWeight={600}>{d.region || d.location || '—'}</Typography>
                                            </TableCell>
                                            <TableCell>
                                                <Stack direction="row" alignItems="center" spacing={1}>
                                                    <RouterIcon fontSize="small" color="action" />
                                                    <Typography fontWeight={500}>{d.name}</Typography>
                                                </Stack>
                                                {/* هوية مقروءة من الجهاز نفسه: تثبت أن خلف هذا الـ IP
                                    هو الراوتر المقصود، لا جاره الذي أخذ عنوانه. */}
                                                {(d.routerIdentity || d.routerOsVersion) && (
                                                    <Typography variant="caption" color="text.secondary" display="block">
                                                        {d.routerIdentity || '—'}
                                                        {d.routerOsVersion ? ` · RouterOS ${d.routerOsVersion}` : ''}
                                                    </Typography>
                                                )}
                                                {/* «متصل» لا تعني «يسأل الراديوس»: أسبابُ التعطيل تُذكر هنا
                                                    في صفّ الجهاز، لا في سجلٍّ لا يفتحه أحدٌ وقتَ التجربةِ. */}
                                                {d.radiusWarnings?.map((w) => (
                                                    <Typography key={w} variant="caption" color="warning.main" display="block">
                                                        {w}
                                                    </Typography>
                                                ))}
                                            </TableCell>
                                            <TableCell>
                                                <Stack direction="row" spacing={0.5} flexWrap="wrap" useFlexGap>
                                                    {vpnChip(d.connectionType)}
                                                    {modeChip(d.serverMode)}
                                                </Stack>
                                            </TableCell>
                                            <TableCell>
                                                <Typography variant="body2" fontFamily="monospace">
                                                    {d.vpnIp || d.ipAddress}
                                                </Typography>
                                                {d.publicIp && (
                                                    <Typography variant="caption" color="text.secondary" display="block">
                                                        عام: {d.publicIp}
                                                    </Typography>
                                                )}
                                            </TableCell>
                                            <TableCell>
                                                <Chip label={d.apiPort || 8728} size="small" variant="outlined" />
                                            </TableCell>
                                            <TableCell>
                                                {radiusChip(d)}
                                            </TableCell>
                                            <TableCell align="center">
                                                <Typography fontWeight={600}>{getClientCount(d)}</Typography>
                                            </TableCell>
                                            <TableCell>
                                                {statusChip(d)}
                                                {d.lastError && (
                                                    <Tooltip title={d.lastError}>
                                                        <Typography
                                                            variant="caption"
                                                            color="error"
                                                            display="block"
                                                            noWrap
                                                            sx={{ maxWidth: 140, mt: 0.5 }}
                                                        >
                                                            {d.lastError}
                                                        </Typography>
                                                    </Tooltip>
                                                )}
                                                {d.lastCheckedAt && (
                                                    <Typography variant="caption" color="text.secondary" display="block">
                                                        {new Date(d.lastCheckedAt).toLocaleString('ar-SY')}
                                                    </Typography>
                                                )}
                                            </TableCell>
                                            <TableCell align="center">
                                                <Tooltip title="قراءة التجهيزات الموصولة عليه">
                                                    <IconButton size="small" disabled={scanningId === d.id}
                                                        onClick={() => handleScanTower(d.id)}>
                                                        {scanningId === d.id
                                                            ? <CircularProgress size={18} />
                                                            : <TowerIcon fontSize="small" />}
                                                    </IconButton>
                                                </Tooltip>
                                                <Tooltip title="فحص الاتصال">
                                                    <IconButton size="small" onClick={() => handleCheckOne(d.id)}>
                                                        <CheckIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                                <Tooltip title="تعديل">
                                                    <IconButton size="small" onClick={() => openEdit(d)}>
                                                        <EditIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                                <Tooltip title="حذف">
                                                    <IconButton size="small" color="error" onClick={() => confirmDelete(d)}>
                                                        <DeleteIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                            </TableCell>
                                        </TableRow>
                                    ))
                                )}
                    </TableBody>
                </Table>
            </TableContainer>

            {/* حوار الإضافة / التعديل */}
            <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editingId ? 'تعديل جهاز MikroTik' : 'إضافة جهاز MikroTik'}</DialogTitle>
                <DialogContent>
                    <Stack spacing={2} sx={{ mt: 1 }}>
                        {error && <Alert severity="error">{error}</Alert>}
                        <TextField
                            label="الاسم"
                            fullWidth
                            value={form.name}
                            onChange={(e) => setForm({ ...form, name: e.target.value })}
                            placeholder="Homs-MT-01"
                        />
                        <TextField
                            label="المنطقة"
                            fullWidth
                            value={form.region}
                            onChange={(e) => setForm({ ...form, region: e.target.value })}
                            placeholder="حمص / دمشق / درعا"
                        />
                        <FormControl fullWidth>
                            <InputLabel>نوع VPN</InputLabel>
                            <Select
                                value={form.connectionType}
                                label="نوع VPN"
                                onChange={(e) => setForm({ ...form, connectionType: e.target.value })}
                            >
                                <MenuItem value="WireGuard">WireGuard</MenuItem>
                                <MenuItem value="L2TP">L2TP / IPsec</MenuItem>
                                <MenuItem value="Direct">Direct (بدون VPN)</MenuItem>
                            </Select>
                        </FormControl>
                        <FormControl fullWidth>
                            <InputLabel>نمط الخدمة</InputLabel>
                            <Select
                                value={form.serverMode}
                                label="نمط الخدمة"
                                onChange={(e) => setForm({ ...form, serverMode: e.target.value })}
                            >
                                <MenuItem value="PPPoE">PPPoE</MenuItem>
                                <MenuItem value="HotSpot">HotSpot</MenuItem>
                            </Select>
                            <FormHelperText sx={{ mt: 0.5 }}>
                                يقرّرُ أين تُقرأُ جلساتُ المشتركين: /ppp/active أو /ip/hotspot/active.
                            </FormHelperText>
                        </FormControl>
                        <TextField
                            label="IP للاتصال (داخل النفق)"
                            fullWidth
                            value={form.ipAddress}
                            onChange={(e) => setForm({ ...form, ipAddress: e.target.value })}
                            placeholder="10.77.60.15"
                            helperText="يفضّل استخدام IP داخل WireGuard أو L2TP"
                        />
                        <TextField
                            label="VpnIp (اختياري إن اختلف)"
                            fullWidth
                            value={form.vpnIp}
                            onChange={(e) => setForm({ ...form, vpnIp: e.target.value })}
                        />
                        <TextField
                            label="IP عام (اختياري)"
                            fullWidth
                            value={form.publicIp}
                            onChange={(e) => setForm({ ...form, publicIp: e.target.value })}
                        />
                        <TextField
                            label="اسم مستخدم API"
                            fullWidth
                            value={form.username}
                            onChange={(e) => setForm({ ...form, username: e.target.value })}
                        />
                        <TextField
                            label={editingId ? 'كلمة المرور (اتركها فارغة إن لم تتغير)' : 'كلمة المرور'}
                            type="password"
                            fullWidth
                            value={form.password}
                            onChange={(e) => setForm({ ...form, password: e.target.value })}
                        />
                        <TextField
                            label="منفذ API"
                            type="number"
                            fullWidth
                            value={form.apiPort}
                            onChange={(e) => setForm({ ...form, apiPort: Number(e.target.value) })}
                        />
                        <TextField
                            label={editingId ? 'Radius Secret (اتركه فارغاً إن لم يتغير)' : 'Radius Secret (لهذا الراوتر)'}
                            type="password"
                            fullWidth
                            value={form.radiusSecret}
                            onChange={(e) => setForm({ ...form, radiusSecret: e.target.value })}
                            inputProps={{ autoComplete: 'new-password' }}
                            helperText={
                                editingId && !form.radiusSecret
                                    ? 'السر الحالي محفوظ ومشفّر في قاعدة البيانات ولا يُعرض هنا.'
                                    : ' '
                            }
                        />
                        <TextField
                            label="ملاحظات"
                            fullWidth
                            multiline
                            minRows={2}
                            value={form.notes}
                            onChange={(e) => setForm({ ...form, notes: e.target.value })}
                        />
                        <FormControlLabel
                            control={
                                <Switch
                                    checked={form.isEnabled}
                                    onChange={(e) => setForm({ ...form, isEnabled: e.target.checked })}
                                />
                            }
                            label="مفعّل"
                        />
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={handleSave} disabled={submitting}>
                        {submitting ? <CircularProgress size={22} /> : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* حوار الحذف */}
            <Dialog open={deleteDialogOpen} onClose={() => setDeleteDialogOpen(false)}>
                <DialogTitle>تأكيد الحذف</DialogTitle>
                <DialogContent>
                    هل تريد حذف الجهاز «{selectedDevice?.name}»؟
        </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDeleteDialogOpen(false)}>إلغاء</Button>
                    <Button color="error" variant="contained" onClick={handleDelete} disabled={submitting}>
                        حذف
          </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}