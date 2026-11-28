import { useCallback, useEffect, useRef, useState } from 'react';
import {
    Alert,
    Box,
    Button,
    Chip,
    Divider,
    Drawer,
    IconButton,
    LinearProgress,
    Paper,
    Stack,
    TextField,
    Tooltip,
    Typography,
    useTheme,
} from '@mui/material';
import CloseIcon from '@mui/icons-material/Close';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { useNavigate } from 'react-router-dom';

import api from '../services/api';
import { useAuth } from '../context/AuthContext';

type StationKind = 'tower' | 'router' | 'ap' | 'cpe';

export interface DeviceNodeInfo {
    id: string;
    kind: StationKind;
    data: {
        kind: StationKind;
        label: string;
        sub?: string;
        status: string;
        metrics?: string[];
        raw: Record<string, any>;
    };
}

interface Props {
    open: boolean;
    info: DeviceNodeInfo | null;
    onClose: () => void;
}

const kindTitle: Record<StationKind, string> = {
    tower: 'برج / موقع',
    router: 'راوتر',
    ap: 'نقطة وصول',
    cpe: 'جهاز مشترك',
};

const statusColor = (s?: string) => {
    const v = (s || '').toLowerCase();
    if (v === 'online' || v === 'active') return 'success';
    if (v === 'offline') return 'error';
    if (v === 'warning' || v === 'degraded') return 'warning';
    return 'default';
};

function fmtUptime(seconds?: number) {
    if (typeof seconds !== 'number' || seconds <= 0) return '—';
    const d = Math.floor(seconds / 86400);
    const h = Math.floor((seconds % 86400) / 3600);
    const m = Math.floor((seconds % 3600) / 60);
    if (d > 0) return `${d} يوم ${h} س ${m} د`;
    if (h > 0) return `${h} س ${m} د`;
    return `${m} د`;
}

function fmtDate(value?: string) {
    if (!value) return '—';
    const dt = new Date(value);
    if (Number.isNaN(dt.getTime())) return value;
    return dt.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
}

function Field({ label, value }: { label: string; value?: React.ReactNode }) {
    const empty = value === undefined || value === null || value === '';
    return (
        <Box sx={{ minWidth: 0 }}>
            <Typography variant="caption" color="text.secondary" display="block">
                {label}
            </Typography>
            <Typography variant="body2" sx={{ wordBreak: 'break-all', direction: 'ltr', textAlign: 'start' }}>
                {empty ? '—' : value}
            </Typography>
        </Box>
    );
}

export default function DeviceDrawer({ open, info, onClose }: Props) {
    const { isAdmin, hasAnyPermission } = useAuth();
    const muiTheme = useTheme();
    const navigate = useNavigate();
    // لون العلامة حسب الوضع: الذهبي الفاتح يختفي على الخلفية الفاتحة
    const promptColor = muiTheme.palette.mode === 'light' ? '#855300' : '#ECB212';
    const raw = info?.data?.raw || {};

    const deviceId = raw.mikrotikDeviceId ?? raw.mikroTikServerId ?? null;
    // كونسول الجهاز خلف Admin في الـ API ([Authorize(Roles="Admin")])
    const canConsole = isAdmin || hasAnyPermission('mikrotik.manage');

    const [command, setCommand] = useState('');
    const [running, setRunning] = useState(false);
    const [consoleError, setConsoleError] = useState<string | null>(null);
    const [history, setHistory] = useState<{ cmd: string; out: string; err?: string; exit?: number }[]>([]);
    const preRef = useRef<HTMLPreElement>(null);

    useEffect(() => {
        // تنظيف مخرجات الجهاز السابق عند تبديل العقدة
        setHistory([]);
        setConsoleError(null);
        setCommand('');
    }, [info?.id]);

    useEffect(() => {
        const el = preRef.current;
        if (el) el.scrollTop = el.scrollHeight;
    }, [history]);

    const run = useCallback(async () => {
        const cmd = command.trim();
        if (!cmd || running) return;
        if (!deviceId) {
            setConsoleError('هذا الجهاز غير مربوط بمايكروتيك مسجّل في النظام — لا يمكن فتح konsول إليه');
            return;
        }
        setRunning(true);
        setConsoleError(null);
        try {
            const res = await api.post('/device-control/ssh', { deviceId, command: cmd });
            const r = res?.data?.data ?? {};
            setHistory((h) => [
                ...h,
                {
                    cmd,
                    out: typeof r.output === 'string' ? r.output : JSON.stringify(r.output ?? '', null, 2),
                    err: r.error || undefined,
                    exit: typeof r.exitStatus === 'number' ? r.exitStatus : undefined,
                },
            ]);
            setCommand('');
        } catch (e: any) {
            const status = e?.response?.status;
            setConsoleError(
                status === 403
                    ? 'حظر الوصول: الكونسول يتطلب Admin/mikrotik.manage'
                    : e?.response?.data?.message || 'فشل تنفيذ الأمر على الجهاز'
            );
        } finally {
            setRunning(false);
        }
    }, [command, deviceId, running]);

    const cpu = typeof raw.cpuLoadPercent === 'number' ? Math.round(raw.cpuLoadPercent) : null;
    const ram = typeof raw.memoryUsedPercent === 'number' ? Math.round(raw.memoryUsedPercent) : null;

    return (
        <Drawer
            open={open && !!info}
            onClose={onClose}
            anchor="left"
            PaperProps={{ sx: { width: { xs: '100%', sm: 460 }, direction: 'rtl' } }}
        >
            {info && (
                <Box sx={{ p: 2 }}>
                    <Stack direction="row" alignItems="center" spacing={1}>
                        <Typography variant="subtitle1" fontWeight={800} noWrap sx={{ flexGrow: 1 }}>
                            {info.data.label}
                        </Typography>
                        <Chip size="small" label={kindTitle[info.kind]} />
                        <Chip
                            size="small"
                            color={statusColor(info.data.status) as any}
                            label={info.data.status || 'Unknown'}
                        />
                        <IconButton size="small" onClick={onClose}>
                            <CloseIcon fontSize="small" />
                        </IconButton>
                    </Stack>
                    <Divider sx={{ my: 1.5 }} />

                    {info.kind === 'router' && (cpu !== null || ram !== null) && (
                        <Paper variant="outlined" sx={{ p: 1.5, mb: 2 }}>
                            <Typography variant="overline" color="text.secondary">
                                التيليمتري الحيّة
                            </Typography>
                            {cpu !== null && (
                                <Box sx={{ mb: 1 }}>
                                    <Stack direction="row" justifyContent="space-between">
                                        <Typography variant="caption">المعالج</Typography>
                                        <Typography variant="caption">{cpu}%</Typography>
                                    </Stack>
                                    <LinearProgress
                                        variant="determinate"
                                        value={Math.min(cpu, 100)}
                                        color={cpu > 85 ? 'error' : cpu > 65 ? 'warning' : 'primary'}
                                    />
                                </Box>
                            )}
                            {ram !== null && (
                                <Box>
                                    <Stack direction="row" justifyContent="space-between">
                                        <Typography variant="caption">الذاكرة</Typography>
                                        <Typography variant="caption">{ram}%</Typography>
                                    </Stack>
                                    <LinearProgress
                                        variant="determinate"
                                        value={Math.min(ram, 100)}
                                        color={ram > 90 ? 'error' : ram > 75 ? 'warning' : 'secondary'}
                                    />
                                </Box>
                            )}
                        </Paper>
                    )}

                    <Box
                        sx={{
                            display: 'grid',
                            gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
                            gap: 1.5,
                            mb: 2,
                        }}
                    >
                        <Field label="الحالة آخر قراءة" value={fmtDate(raw.lastSeenAt)} />
                        <Field label="مدة التشغيل" value={fmtUptime(raw.uptimeSeconds)} />
                        <Field label="الجلسات النشطة" value={raw.activeSessions} />
                        <Field label="الإصدار" value={raw.routerOsVersion || raw.version} />
                        <Field label="عنوان الإدارة" value={raw.managementIp} />
                        <Field label="عنوان VPN" value={raw.vpnIp} />
                        <Field label="NAS Identifier" value={raw.nasIdentifier} />
                        <Field label="جهاز المايكروتيك" value={raw.deviceName || (deviceId ? `#${deviceId}` : null)} />
                        <Field label="SSID" value={raw.ssid} />
                        <Field label="الطراز" value={raw.model} />
                        <Field label="الرقم التسلسلي" value={raw.serialNumber} />
                        <Field label="MAC" value={raw.macAddress} />
                        <Field label="قوة الإشارة" value={typeof raw.signalLevel === 'number' ? `${Math.round(raw.signalLevel)} dBm` : raw.signalLevel} />
                        <Field label="المنطقة" value={raw.region} />
                        <Field label="الرمز" value={raw.code} />
                        <Field label="الموقع" value={raw.location} />
                        <Field
                            label="الإحداثيات"
                            value={
                                raw.latitude && raw.longitude
                                    ? `${raw.latitude}, ${raw.longitude}`
                                    : undefined
                            }
                        />
                        <Field label="تاريخ التركيب" value={fmtDate(raw.installedAt)} />
                        <Field label="المشترك" value={raw.clientUsername || raw.clientName} />
                        <Field label="نقطة الوصول" value={raw.accessPointName || raw.towerName} />
                    </Box>

                    {raw.notes && (
                        <Alert severity="info" sx={{ mb: 2, py: 0.5 }}>
                            <Typography variant="body2">{raw.notes}</Typography>
                        </Alert>
                    )}

                    {info.kind === 'cpe' && raw.clientId && (
                        <Button
                            fullWidth
                            variant="outlined"
                            startIcon={<OpenInNewIcon />}
                            sx={{ mb: 2 }}
                            onClick={() => navigate(`/clients/${raw.clientId}/overview`)}
                        >
                            فتح بطاقة المشترك (360)
                        </Button>
                    )}

                    {canConsole && (
                        <>
                            <Divider sx={{ mb: 1.5 }}>
                                <Typography variant="caption" color="text.secondary">
                                    كونسول الجهاز
                                </Typography>
                            </Divider>
                            {!deviceId && (
                                <Alert severity="warning" sx={{ mb: 1, py: 0.5 }}>
                                    العقدة غير مرتبطة بجهاز مايكروتيك مسجّل — الربط يتم من صفحة أجهزة MikroTik
                                </Alert>
                            )}
                            <Stack direction="row" spacing={1} sx={{ mb: 1 }}>
                                <TextField
                                    size="small"
                                    fullWidth
                                    placeholder="/system resource print"
                                    value={command}
                                    onChange={(e) => setCommand(e.target.value)}
                                    onKeyDown={(e) => {
                                        if (e.key === 'Enter') {
                                            e.preventDefault();
                                            run();
                                        }
                                    }}
                                    inputProps={{ sx: { direction: 'ltr', fontFamily: 'monospace', fontSize: 13 } }}
                                    disabled={!deviceId}
                                />
                                <Tooltip title="تنفيذ">
                                    <span>
                                        <Button
                                            variant="contained"
                                            onClick={run}
                                            disabled={!deviceId || running || !command.trim()}
                                            startIcon={<PlayArrowIcon />}
                                        >
                                            تنفيذ
                                        </Button>
                                    </span>
                                </Tooltip>
                            </Stack>
                            {consoleError && (
                                <Alert severity="error" sx={{ mb: 1 }} onClose={() => setConsoleError(null)}>
                                    {consoleError}
                                </Alert>
                            )}
                            {history.length > 0 && (
                                <pre
                                    ref={preRef}
                                    style={{
                                        margin: 0,
                                        maxHeight: 260,
                                        overflow: 'auto',
                                        background: 'rgba(0,0,0,0.04)',
                                        border: '1px solid rgba(0,0,0,0.12)',
                                        borderRadius: 8,
                                        padding: 10,
                                        direction: 'ltr',
                                        textAlign: 'left',
                                        fontSize: 12,
                                        fontFamily: 'ui-monospace, Consolas, monospace',
                                        whiteSpace: 'pre-wrap',
                                    }}
                                >
                                    {history.map((h, i) => (
                                        <div key={i}>
                                            <div style={{ color: promptColor }}>{`> ${h.cmd}`}</div>
                                            {h.out && <div>{h.out}</div>}
                                            {h.err && <div style={{ color: '#b91c1c' }}>{h.err}</div>}
                                            {typeof h.exit === 'number' && (
                                                <div style={{ color: '#64748b' }}>{`exit=${h.exit}`}</div>
                                            )}
                                        </div>
                                    ))}
                                    {running && <div style={{ color: '#64748b' }}>... جارٍ التنفيذ</div>}
                                </pre>
                            )}
                        </>
                    )}
                </Box>
            )}
        </Drawer>
    );
}
