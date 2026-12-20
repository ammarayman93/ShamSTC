import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import ReactFlow, {
    Background,
    Controls,
    Handle,
    MarkerType,
    MiniMap,
    Position,
    useReactFlow,
    ReactFlowProvider,
    type Edge,
    type Node,
    type NodeProps,
} from 'reactflow';
import 'reactflow/dist/style.css';

import {
    Alert,
    Box,
    Button,
    Chip,
    CircularProgress,
    Divider,
    FormControlLabel,
    GlobalStyles,
    Paper,
    Stack,
    Switch,
    ToggleButton,
    ToggleButtonGroup,
    Toolbar,
    Tooltip,
    Typography,
} from '@mui/material';
import { useTheme } from '@mui/material/styles';
import {
    Refresh as RefreshIcon,
    CellTower as TowerIcon,
    Router as RouterIcon,
    Wifi as ApIcon,
    SettingsInputAntenna as CpeIcon,
} from '@mui/icons-material';

import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import DeviceDrawer, { type DeviceNodeInfo } from '../components/DeviceDrawer';
import { alpha } from '@mui/material/styles';
import { STATUS_COLORS } from '../theme/charts';

type StationKind = 'tower' | 'router' | 'ap' | 'cpe';

export interface StationData {
    kind: StationKind;
    label: string;
    sub?: string;
    status: string;
    metrics?: string[];
    raw: Record<string, any>;
}

const COL_X: Record<StationKind, number> = { tower: 40, router: 340, ap: 660, cpe: 1000 };

// الحالةُ تُقرأ من لونِها في كل شاشات الشبكة، والرماديُ جهلٌ لا حياد: بلا تلمترير يبقى الجهاز رمادياً.
const statusColor = (s?: string) => {
    const v = (s || '').toLowerCase();
    if (v === 'online' || v === 'active') return STATUS_COLORS.online;
    if (v === 'offline') return STATUS_COLORS.offline;
    if (v === 'degraded') return STATUS_COLORS.degraded;
    return STATUS_COLORS.unknown;
};

// مفتاحُ الألوان تحت الخريطة: التسميةُ لاتينيةٌ كما تُقرأ في الدرج، والنقطةُ من لون العقدة نفسها.
const LEGEND: Array<[string, string]> = [
    ['Online', STATUS_COLORS.online],
    ['Offline', STATUS_COLORS.offline],
    ['Unknown — فعّل SNMP والتيليمتري', STATUS_COLORS.unknown],
];

const kindIcon = (kind: StationKind) => {
    switch (kind) {
        case 'tower': return <TowerIcon fontSize="small" />;
        case 'router': return <RouterIcon fontSize="small" />;
        case 'ap': return <ApIcon fontSize="small" />;
        default: return <CpeIcon fontSize="small" />;
    }
};

function StationNode({ data }: NodeProps<StationData>) {
    const color = statusColor(data.status);
    return (
        <Box
            sx={{
                minWidth: 210,
                bgcolor: 'background.paper',
                border: '1px solid',
                borderColor: 'divider',
                borderLeft: `4px solid ${color}`,
                borderRadius: 2,
                px: 1.5,
                py: 1,
                boxShadow: 1,
            }}
        >
            <Handle type="target" position={Position.Left} />
            <Stack direction="row" spacing={1} alignItems="center">
                <Box sx={{ color, display: 'flex' }}>{kindIcon(data.kind)}</Box>
                <Typography variant="body2" fontWeight={700} noWrap sx={{ maxWidth: 150 }}>
                    {data.label}
                </Typography>
            </Stack>
            {data.sub && (
                <Typography variant="caption" color="text.secondary" display="block" noWrap>
                    {data.sub}
                </Typography>
            )}
            {data.metrics && data.metrics.length > 0 && (
                <Stack direction="row" spacing={0.5} sx={{ mt: 0.5, flexWrap: 'wrap', gap: 0.5 }}>
                    {data.metrics.map((m) => (
                        <Chip key={m} label={m} size="small" variant="outlined" />
                    ))}
                </Stack>
            )}
            <Handle type="source" position={Position.Right} />
        </Box>
    );
}

const nodeTypes = { station: StationNode };

interface TowerRow { id: number; name: string; code?: string; region?: string; isActive: boolean }
interface RouterRow {
    id: number; name: string; towerId?: number; deviceName?: string; nasIdentifier?: string;
    managementIp?: string; vpnIp?: string; status?: string; lastSeenAt?: string;
    cpuLoadPercent?: number; memoryUsedPercent?: number; uptimeSeconds?: number;
    activeSessions?: number; mikrotikDeviceId?: number;
}
interface ApRow {
    id: number; name: string; towerId?: number; ssid?: string; managementIp?: string;
    status?: string; lastSeenAt?: string;
}
interface CpeRow {
    id: number; clientId: number; clientUsername?: string; clientName?: string;
    accessPointId?: number; model?: string; status?: string; signalLevel?: number;
    managementIp?: string;
}

const unwrap = <T,>(res: { data?: { data?: T } }, fallback: T): T => res?.data?.data ?? fallback;

function TopologyCanvas() {
    const [towers, setTowers] = useState<TowerRow[]>([]);
    const [routers, setRouters] = useState<RouterRow[]>([]);
    const [aps, setAps] = useState<ApRow[]>([]);
    const [cpes, setCpes] = useState<CpeRow[]>([]);
    const [showCpes, setShowCpes] = useState(false);
    const [kindFilter, setKindFilter] = useState<StationKind | 'all'>('all');
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string | null>(null);
    const [lastUpdated, setLastUpdated] = useState<Date | null>(null);
    const [selected, setSelected] = useState<DeviceNodeInfo | null>(null);
    const rf = useReactFlow();
    const theme = useTheme();
    const fittedRef = useRef(false);

    const load = useCallback(async () => {
        try {
            setError(null);
            const [t, r, a, c] = await Promise.all([
                api.get('/network/towers'),
                api.get('/network/routers'),
                api.get('/network/access-points'),
                showCpes ? api.get('/network/cpes', { params: { pageSize: 1000 } }) : Promise.resolve(null),
            ]);
            setTowers(unwrap<TowerRow[]>(t, []));
            setRouters(unwrap<RouterRow[]>(r, []));
            setAps(unwrap<ApRow[]>(a, []));
            if (c) setCpes(unwrap<CpeRow[]>(c, []));
            setLastUpdated(new Date());
        } catch (e: any) {
            setError(e?.response?.status === 403
                ? 'لا تملك صلاحية عرض الشبكة (Admin/Technician)'
                : 'تعذر تحميل بيانات الشبكة — تأكد من تشغيل الـ API');
        } finally {
            setLoading(false);
        }
    }, [showCpes]);

    useEffect(() => {
        load();
        return startIdlePoll(load, 30000);
    }, [load]);

    const { nodes, edges } = useMemo(() => {
        const ns: Node<StationData>[] = [];
        const es: Edge[] = [];
        let y = 40;

        const addEdge = (source: string, target: string) => {
            es.push({
                id: `e-${source}-${target}`,
                source,
                target,
                type: 'smoothstep',
                markerEnd: { type: MarkerType.ArrowClosed, width: 14, height: 14, color: STATUS_COLORS.unknown },
                style: { stroke: STATUS_COLORS.unknown, strokeWidth: 1.2 },
            });
        };

        const pushNode = (id: string, kind: StationKind, data: StationData, rowY: number) => {
            ns.push({ id, type: 'station', position: { x: COL_X[kind], y: rowY }, data });
        };

        const visibleKinds = new Set<StationKind>(
            kindFilter === 'all' ? ['tower', 'router', 'ap', 'cpe'] : [kindFilter, 'tower']
        );

        towers.forEach((tower) => {
            const towerId = `t-${tower.id}`;
            const towerY = y;
            if (visibleKinds.has('tower')) {
                pushNode(towerId, 'tower', {
                    kind: 'tower',
                    label: tower.name,
                    sub: [tower.code, tower.region].filter(Boolean).join(' · '),
                    status: tower.isActive ? 'Online' : 'Offline',
                    raw: tower as unknown as Record<string, any>,
                }, towerY);
            }
            y += 140;

            const tRouters = routers.filter((r) => r.towerId === tower.id);
            tRouters.forEach((router) => {
                const rid = `r-${router.id}`;
                if (visibleKinds.has('router')) {
                    const metrics: string[] = [];
                    if (typeof router.cpuLoadPercent === 'number') metrics.push(`CPU ${Math.round(router.cpuLoadPercent)}%`);
                    if (typeof router.memoryUsedPercent === 'number') metrics.push(`RAM ${Math.round(router.memoryUsedPercent)}%`);
                    if (typeof router.activeSessions === 'number') metrics.push(`${router.activeSessions} جلسة`);
                    pushNode(rid, 'router', {
                        kind: 'router',
                        label: router.name,
                        sub: router.managementIp || router.vpnIp || router.deviceName,
                        status: router.status || 'Unknown',
                        metrics,
                        raw: router as unknown as Record<string, any>,
                    }, y);
                    addEdge(towerId, rid);
                }
                y += 150;
            });

            const tAps = aps.filter((a) => a.towerId === tower.id);
            tAps.forEach((ap) => {
                const aid = `a-${ap.id}`;
                if (visibleKinds.has('ap')) {
                    pushNode(aid, 'ap', {
                        kind: 'ap',
                        label: ap.name,
                        sub: ap.ssid || ap.managementIp,
                        status: ap.status || 'Unknown',
                        raw: ap as unknown as Record<string, any>,
                    }, y);
                    addEdge(towerId, aid);
                }
                y += 140;

                if (!showCpes || !visibleKinds.has('cpe')) return;
                const apCpes = cpes.filter((c) => c.accessPointId === ap.id);
                apCpes.forEach((cpe) => {
                    const cid = `c-${cpe.id}`;
                    const label = cpe.clientUsername || cpe.clientName || `CPE#${cpe.id}`;
                    pushNode(cid, 'cpe', {
                        kind: 'cpe',
                        label,
                        sub: cpe.model || cpe.managementIp,
                        status: cpe.status || 'Unknown',
                        metrics: typeof cpe.signalLevel === 'number' ? [`Rssi ${Math.round(cpe.signalLevel)}`] : undefined,
                        raw: cpe as unknown as Record<string, any>,
                    }, y);
                    addEdge(aid, cid);
                    y += 120;
                });
            });

            y += 40;
        });

        // عناصر بلا أب معروف — تظهر أسفل العمود الخاص بها بدل أن تختفي
        const orphanRouters = routers.filter((r) => !r.towerId || !towers.some((t) => t.id === r.towerId));
        orphanRouters.forEach((router) => {
            pushNode(`r-${router.id}`, 'router', {
                kind: 'router', label: router.name,
                sub: router.managementIp || router.vpnIp,
                status: router.status || 'Unknown',
                raw: router as unknown as Record<string, any>,
            }, y);
            y += 150;
        });

        return { nodes: ns, edges: es };
    }, [towers, routers, aps, cpes, showCpes, kindFilter]);

    // إطار أول مرة فقط حتى لا يقفز المشهد مع كل تحديث تلقائي
    useEffect(() => {
        if (!loading && !error && nodes.length > 0 && !fittedRef.current) {
            fittedRef.current = true;
            setTimeout(() => rf.fitView({ padding: 0.15 }), 60);
        }
    }, [loading, error, nodes.length, rf]);

    return (
        <Box sx={{ height: 'calc(100vh - 190px)', display: 'flex', flexDirection: 'column' }}>
            {/* ورقةُ react-flow تُوزّع أزرارها بيضاءَ من ملفّها وتُحقَّن بعد أنماط التطبيق الثابتة،
                فلا يغلبها index.css على الندّ؛ التجاوزُ هنا حيث تُعرف السمة. */}
            <GlobalStyles styles={{
                '.react-flow .react-flow__controls-button': {
                    background: theme.palette.background.paper,
                    border: `1px solid ${theme.palette.divider}`,
                    '& svg': { fill: theme.palette.text.secondary },
                },
                '.react-flow .react-flow__controls-button:hover': { background: alpha(theme.palette.primary.main, 0.12) },
                '.react-flow .react-flow__minimap': { backgroundColor: theme.palette.background.paper },
            }} />
            <Paper variant="outlined" sx={{ p: 1, mb: 1, display: 'flex', alignItems: 'center', gap: 1.5, flexWrap: 'wrap' }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>طوبولوجيا الشبكة</Typography>
                <Chip size="small" label={`${towers.length} برج`} />
                <Chip size="small" label={`${routers.length} راوتر`} />
                <Chip size="small" label={`${aps.length} نقطة`} />
                {showCpes && <Chip size="small" label={`${cpes.length} جهاز مشترك`} />}
                <Box sx={{ flexGrow: 1 }} />
                <ToggleButtonGroup
                    size="small"
                    exclusive
                    value={kindFilter}
                    onChange={(_, v) => v && setKindFilter(v)}
                >
                    <ToggleButton value="all">الكل</ToggleButton>
                    <ToggleButton value="router">الراوترات</ToggleButton>
                    <ToggleButton value="ap">نقاط الوصول</ToggleButton>
                </ToggleButtonGroup>
                <FormControlLabel
                    control={<Switch checked={showCpes} onChange={(e) => setShowCpes(e.target.checked)} size="small" />}
                    label={<Typography variant="body2">أجهزة المشتركين</Typography>}
                />
                {lastUpdated && (
                    <Typography variant="caption" color="text.secondary">
                        تحديث {lastUpdated.toLocaleTimeString('ar-SY')}
                    </Typography>
                )}
                <Tooltip title="تحديث الآن">
                    <span><Button size="small" startIcon={<RefreshIcon />} onClick={load}>تحديث</Button></span>
                </Tooltip>
            </Paper>

            {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
            {loading && (
                <Box sx={{ flex: 1, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                    <CircularProgress />
                </Box>
            )}

            {!loading && !error && (
                <Box sx={{ flex: 1, minHeight: 0, border: '1px solid', borderColor: 'divider', borderRadius: 2, overflow: 'hidden' }}>
                    <ReactFlow
                        nodes={nodes}
                        edges={edges}
                        nodeTypes={nodeTypes}
                        onNodeClick={(_, node) =>
                            setSelected({ id: node.id, kind: node.data.kind as StationKind, data: node.data as StationData })
                        }
                        fitView
                        minZoom={0.2}
                        proOptions={{ hideAttribution: true }}
                    >
                        <Background gap={18} size={1} />
                        <Controls showInteractive={false} />
                        <MiniMap
                            pannable
                            zoomable
                            nodeColor={(n) => statusColor((n.data as StationData)?.status)}
                            style={{ direction: 'ltr' }}
                        />
                    </ReactFlow>
                    {nodes.length === 0 && (
                        <Alert severity="info" sx={{ position: 'absolute', top: 70, left: '50%', transform: 'translateX(-50%)' }}>
                            لا توجد أبراج مسجلة بعد — أضفها من واجهة جرد الشبكة (api/network) ثم أعد التحديث
                        </Alert>
                    )}
                </Box>
            )}

            <Divider sx={{ my: 1 }} />
            <Toolbar disableGutters sx={{ gap: 1.5, minHeight: '32px !important', flexWrap: 'wrap' }}>
                {LEGEND.map(([label, color]) => (
                    // النقطةُ تُطابق العقدةَ على الشاشة، والنصُّ يبقى بلون السمة فلا يختفي في الوضع الداكن
                    <Box key={label} sx={{ display: 'flex', alignItems: 'center', gap: 0.75, px: 1, py: 0.25, borderRadius: 1.5, bgcolor: alpha(color, 0.14) }}>
                        <Box sx={{ width: 9, height: 9, borderRadius: '50%', bgcolor: color, flexShrink: 0 }} />
                        <Typography variant="caption">{label}</Typography>
                    </Box>
                ))}
                <Box sx={{ flexGrow: 1 }} />
                <Typography variant="caption" color="text.secondary">
                    البيانات تتحدث تلقائياً كل 30 ثانية (مصدر: TowerTelemetryWorker كل 45 ثانية)
                </Typography>
            </Toolbar>

            <DeviceDrawer open={!!selected} info={selected} onClose={() => setSelected(null)} />
        </Box>
    );
}

export default function Topology() {
    return (
        <ReactFlowProvider>
            <TopologyCanvas />
        </ReactFlowProvider>
    );
}
