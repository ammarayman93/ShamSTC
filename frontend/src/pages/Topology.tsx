import { useCallback, useEffect, useDeferredValue, useMemo, useRef, useState } from 'react';
import ReactFlow, {
    Background,
    Controls,
    Handle,
    MiniMap,
    NodeProps,
    Position,
    ReactFlowProvider,
    useReactFlow,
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
    InputAdornment,
    MenuItem,
    Paper,
    Select,
    Stack,
    Switch,
    TextField,
    ToggleButton,
    ToggleButtonGroup,
    Toolbar,
    Tooltip,
    Typography,
} from '@mui/material';
import { useTheme, alpha } from '@mui/material/styles';
import {
    Refresh as RefreshIcon,
    Search as SearchIcon,
    CellTower as TowerIcon,
    Router as RouterIcon,
    Wifi as ApIcon,
    SettingsInputAntenna as CpeIcon,
} from '@mui/icons-material';

import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { noteRead, noteUnread } from '../services/readState';
import DeviceDrawer, { type DeviceNodeInfo } from '../components/DeviceDrawer';
import { STATUS_COLORS } from '../theme/charts';
import {
    buildTopology,
    defaultFilters,
    isFiltering,
    type ApRow,
    type BandData,
    type CpeRow,
    type DpRow,
    type PtpRow,
    type RouterRow,
    type StationData,
    type StationKind,
    type StatusFilter,
    type TopoRows,
    type TowerRow,
} from '../services/topology';

// لوحةُ الجردِ تعرفُ خمسَ حالاتٍ لا ثلاثاً: «موقوفٌ» ليس انقطاعاً ولا جهلاً،
// والرماديُ لونُ من لم يُقَس بعدُ، فلا يصحُّ أن يعطيَهُ الراسمُ معنى الحيادِ.
function statusColor(s?: string | null): string {
    const v = String(s ?? '').toLowerCase();
    if (v === 'online' || v === 'active') return STATUS_COLORS.online;
    if (v === 'degraded') return STATUS_COLORS.degraded;
    if (v === 'offline' || v === 'unreachable' || v === 'down') return STATUS_COLORS.offline;
    if (v === 'disabled') return STATUS_COLORS.stale;
    return STATUS_COLORS.unknown;
}

const LEGEND: Array<[string, string]> = [
    ['حيّ', STATUS_COLORS.online],
    ['منقطع أو تعذّر الوصول', STATUS_COLORS.offline],
    ['مُتدهورة', STATUS_COLORS.degraded],
    ['موقوف', STATUS_COLORS.stale],
    ['لم تُقرأ بعد', STATUS_COLORS.unknown],
];

// الجردُ يُجَلبُ مرّةً واحدةً بطبقتِه الثقيلةِ، وسقفُ الخادمِ مئةٌ: بلوغُ السقفِ
// يُعلَنُ على الشاشةِ ولا يُستنتَجُ من فراغٍ، فـ«لا يوجد» و«لم يُجلبْ» جملتانِ.
const CPE_FETCH_CAP = 1000;
const CPE_CAPS = [6, 12, 30, 0];
const UNREAD_CPES = 'أجهزةُ المشتركين';
const UNREAD_LINKS = 'وصلاتُ PTP';

const kindIcon = (kind: StationKind) => {
    switch (kind) {
        case 'tower': return <TowerIcon fontSize="small" />;
        case 'router': return <RouterIcon fontSize="small" />;
        case 'ap': return <ApIcon fontSize="small" />;
        default: return <CpeIcon fontSize="small" />;
    }
};

// العقدةُ تُعادُ بنائِها مع كلِّ ضغطةِ مفتاحٍ في البحثِ؛ بغيرِ هذه الذاكرةِ تُرمَمُ
// مئةُ عقدةٍ في DOM المتصفّحِ لأجلِ حرفٍ واحدٍ، فتتحوّلُ التصفيةُ إلى اهتزازٍ.
const StationNode = ({ data }: NodeProps<StationData>) => {
    const color = statusColor(data.status);
    return (
        <Box
            dir="rtl"
            sx={{
                width: '100%',
                bgcolor: 'background.paper',
                border: '1px solid',
                borderColor: data.hit ? 'primary.main' : 'divider',
                borderRight: `4px solid ${color}`,
                borderRadius: 2,
                px: 1.25,
                py: 0.75,
                boxShadow: data.hit ? 3 : 1,
            }}
        >
            <Handle type="target" position={Position.Left} />
            <Stack direction="row" spacing={1} alignItems="center">
                <Box sx={{ color, display: 'flex' }}>{kindIcon(data.kind)}</Box>
                <Typography variant="body2" fontWeight={700} noWrap sx={{ flexGrow: 1 }}>
                    {data.label}
                </Typography>
                <Typography variant="caption" sx={{ color, whiteSpace: 'nowrap' }}>
                    {data.statusText}
                </Typography>
            </Stack>
            {data.sub && (
                <Typography variant="caption" color="text.secondary" display="block" noWrap>
                    {data.sub}
                </Typography>
            )}
            {data.metrics.length > 0 && (
                <Stack direction="row" sx={{ mt: 0.5, flexWrap: 'wrap', gap: 0.5 }}>
                    {data.metrics.map((m) => (
                        <Chip key={m} label={m} size="small" variant="outlined" sx={{ height: 20, fontSize: 11 }} />
                    ))}
                </Stack>
            )}
            <Handle type="source" position={Position.Right} />
        </Box>
    );
};
StationNode.displayName = 'StationNode';

// إطارٌ = برجٌ: القرابةُ تُقالُ بالاحتواءِ لا بخطٍّ يعبرُ الرقعةَ، فما داخلَ الإطارِ ولدُهُ.
const BandNode = ({ data }: NodeProps<BandData>) => (
    <Box
        dir="rtl"
        sx={{
            width: '100%',
            height: '100%',
            border: '1px dashed',
            borderColor: 'divider',
            borderRadius: 3,
            bgcolor: alpha('#94a3b8', 0.06),
            pointerEvents: 'none',
            overflow: 'hidden',
        }}
    >
        <Stack direction="row" alignItems="baseline" sx={{ px: 1.25, pt: 0.75, flexWrap: 'wrap', gap: 1 }}>
            <Typography variant="body2" fontWeight={800}>{data.towerName}</Typography>
            {data.statusText && (
                <Typography variant="caption" sx={{ color: statusColor(data.status) }}>{data.statusText}</Typography>
            )}
            {data.meta && <Typography variant="caption" color="text.secondary">{data.meta}</Typography>}
        </Stack>
        <Stack direction="row" sx={{ px: 1.25, pt: 0.25, flexWrap: 'wrap', gap: 0.5 }}>
            {data.chips.map((c) => (
                <Chip key={c} label={c} size="small" sx={{ height: 19, fontSize: 11 }} />
            ))}
        </Stack>
    </Box>
);
BandNode.displayName = 'BandNode';

const nodeTypes = { station: StationNode, band: BandNode };

const EMPTY_ROWS: TopoRows = { towers: [], routers: [], aps: [], dps: [], cpes: [], links: [] };

const unwrap = <T,>(res: { data?: { data?: T } }, fallback: T): T => res?.data?.data ?? fallback;

function TopologyCanvas() {
    const [rows, setRows] = useState<TopoRows>(EMPTY_ROWS);
    const [layers, setLayers] = useState({ routers: true, aps: true, cpes: false, ptp: false });
    const [search, setSearch] = useState('');
    const [status, setStatus] = useState<StatusFilter>('all');
    const [region, setRegion] = useState('all');
    const [towerId, setTowerId] = useState<number | 'all'>('all');
    const [cpeCap, setCpeCap] = useState(12);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState<string | null>(null);
    const [lastUpdated, setLastUpdated] = useState<Date | null>(null);
    const [selected, setSelected] = useState<DeviceNodeInfo | null>(null);
    const rf = useReactFlow();
    const theme = useTheme();
    const fittedRef = useRef(false);
    const deferredSearch = useDeferredValue(search);

    // الجردُ الأساسي يُقرَأُ وحدَهُ، والطبقتانِ الثقيلتانِ تُقرَآنِ عند الطلبِ: المفتاحُ
    // الذي كانَ يعيدُ طلبَ الأبراجِ كلَّهِ مع كلِّ تبديلٍ صارَ يفتحُ باباً واحداً.
    const loadCore = useCallback(async () => {
        try {
            setError(null);
            const [t, r, a, d] = await Promise.all([
                api.get('/network/towers'),
                api.get('/network/routers'),
                api.get('/network/access-points'),
                api.get('/network/distribution-points'),
            ]);
            setRows((prev) => ({
                towers: unwrap<TowerRow[]>(t, []),
                routers: unwrap<RouterRow[]>(r, []),
                aps: unwrap<ApRow[]>(a, []),
                dps: unwrap<DpRow[]>(d, []),
                cpes: prev.cpes,
                links: prev.links,
            }));
            setLastUpdated(new Date());
        } catch (e: any) {
            setError(e?.response?.status === 403
                ? 'لا تملك صلاحية عرض جرد الشبكة (Admin/Technician)'
                : 'تعذّر تحميل بيانات الشبكة — تأكد من تشغيل الـ API');
        } finally {
            setLoading(false);
        }
    }, []);

    const loadCpes = useCallback(async () => {
        try {
            const res = await api.get('/network/cpes', { params: { pageSize: CPE_FETCH_CAP } });
            setRows((prev) => ({ ...prev, cpes: unwrap<CpeRow[]>(res, []) }));
            noteRead(UNREAD_CPES);
        } catch (e) {
            noteUnread(UNREAD_CPES, e);
        }
    }, []);

    const loadLinks = useCallback(async () => {
        try {
            const res = await api.get('/network/ptp-links');
            setRows((prev) => ({ ...prev, links: unwrap<PtpRow[]>(res, []) }));
            noteRead(UNREAD_LINKS);
        } catch (e) {
            noteUnread(UNREAD_LINKS, e);
        }
    }, []);

    const reloadAll = useCallback(() => {
        loadCore();
        if (layers.cpes) loadCpes();
        if (layers.ptp) loadLinks();
    }, [loadCore, loadCpes, loadLinks, layers.cpes, layers.ptp]);
    // المرصدُ يُسلَّحُ مرّةً، ويقرأُ آخرَ نسخةٍ من يدِ المُحدِّثِ: لا إعادةَ تسليحٍ مع كلِّ كتابةٍ.
    const reloadRef = useRef(reloadAll);
    useEffect(() => { reloadRef.current = reloadAll; }, [reloadAll]);

    useEffect(() => {
        loadCore();
        return startIdlePoll(() => reloadRef.current(), 30000);
    }, [loadCore]);

    useEffect(() => { if (layers.cpes) loadCpes(); }, [layers.cpes, loadCpes]);
    useEffect(() => { if (layers.ptp) loadLinks(); }, [layers.ptp, loadLinks]);

    const regions = useMemo(() => {
        const set = new Set<string>();
        rows.towers.forEach((t) => { if (t.region) set.add(t.region); });
        return [...set].sort((a, b) => a.localeCompare(b, 'ar'));
    }, [rows.towers]);

    const filters = useMemo(() => defaultFilters({
        search: deferredSearch,
        status,
        region,
        towerId,
        layers,
        cpeCap: cpeCap === 0 ? Number.MAX_SAFE_INTEGER : cpeCap,
    }), [deferredSearch, status, region, towerId, layers, cpeCap]);

    const { nodes, edges, counts } = useMemo(() => buildTopology(rows, filters), [rows, filters]);

    const filtering = isFiltering(filters);
    const cpesCut = rows.cpes.length >= CPE_FETCH_CAP;
    const drawn = counts.towers + counts.routers + counts.aps + counts.cpes;
    const whole = rows.towers.length + rows.routers.length + rows.aps.length
        + (layers.cpes ? rows.cpes.length : 0);

    const toggleLayer = (key: keyof typeof layers, on: boolean) => {
        setLayers((prev) => {
            const next = { ...prev, [key]: on };
            // المشتركون أولادُ نقاطِ الوصولِ: طبقةٌ بلا أبٍ لا تُرسَمُ، فتُشعَلُ الأبُ معَ الابنِ.
            if (key === 'cpes' && on) next.aps = true;
            if (key === 'aps' && !on) next.cpes = false;
            return next;
        });
    };

    const resetFilters = () => {
        setSearch('');
        setStatus('all');
        setRegion('all');
        setTowerId('all');
        setCpeCap(12);
    };

    // إطارٌ أولَ مرّةٍ فقط: الرقعةُ التي تُعيدُ نفسَها كلَّ ثلاثينَ ثانيةً لا يجوزُ أن
    // تقفزَ إلى الوسطِ مع كلِّ تحديثٍ، وزرُّ الملاءمةِ في التحكّمِ يكفي لغيرِ أولِ ظهورٍ.
    useEffect(() => {
        if (!loading && !error && nodes.length > 0 && !fittedRef.current) {
            fittedRef.current = true;
            setTimeout(() => rf.fitView({ padding: 0.12 }), 60);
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

            <Paper variant="outlined" sx={{ p: 1, mb: 1 }}>
                <Stack direction="row" alignItems="center" sx={{ flexWrap: 'wrap', gap: 1 }}>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>طوبولوجيا الشبكة</Typography>
                    <Chip size="small" label={`${counts.towers}/${rows.towers.length} برج`} />
                    <Chip size="small" label={`${counts.routers}/${rows.routers.length} راوتر`} />
                    <Chip size="small" label={`${counts.aps}/${rows.aps.length} نقطة وصول`} />
                    {layers.cpes && <Chip size="small" label={`${counts.cpes}/${rows.cpes.length} مشترك`} />}
                    {layers.ptp && <Chip size="small" label={`${counts.links} وصلة PTP`} />}
                    <Box sx={{ flexGrow: 1 }} />
                    {lastUpdated && (
                        <Typography variant="caption" color="text.secondary">
                            تحديث {lastUpdated.toLocaleTimeString('ar-SY')}
                        </Typography>
                    )}
                    <Tooltip title="إعادة قراءة الجرد">
                        <span>
                            <Button size="small" startIcon={<RefreshIcon />} onClick={reloadAll}>تحديث</Button>
                        </span>
                    </Tooltip>
                </Stack>

                <Stack direction="row" alignItems="center" sx={{ mt: 1, flexWrap: 'wrap', gap: 1 }}>
                    <TextField
                        size="small"
                        value={search}
                        onChange={(e) => setSearch(e.target.value)}
                        placeholder="اسمٌ أو عنوان IP أو منطقة"
                        // التسميةُ على العُقدةِ الجذريةِ لا تصلُ الحقلَ: قارئُ الشاشةِ يمرُّ فوقَ
                        // الصندوقِ بلا اسمٍ، و testing-library يقرأُ الغلافَ فلا يجدُ من يكتبُ فيهِ.
                        inputProps={{ 'aria-label': 'بحث في الشبكة' }}
                        sx={{ width: 260 }}
                        InputProps={{
                            startAdornment: (
                                <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment>
                            ),
                        }}
                    />
                    <ToggleButtonGroup size="small" exclusive value={status} onChange={(_, v) => v && setStatus(v)}>
                        <ToggleButton value="all">الكل</ToggleButton>
                        <ToggleButton value="online">حيّ</ToggleButton>
                        <ToggleButton value="problem">منقطع</ToggleButton>
                        <ToggleButton value="unknown">بلا قراءة</ToggleButton>
                    </ToggleButtonGroup>
                    <Select size="small" value={region} SelectDisplayProps={{ 'aria-label': 'فلتر المنطقة' }} sx={{ minWidth: 140 }}
                        onChange={(e) => setRegion(String(e.target.value))}>
                        <MenuItem value="all">كل المناطق</MenuItem>
                        {regions.map((r) => <MenuItem key={r} value={r}>{r}</MenuItem>)}
                    </Select>
                    <Select size="small" value={towerId} SelectDisplayProps={{ 'aria-label': 'فلتر البرج' }} sx={{ minWidth: 160 }}
                        onChange={(e) => setTowerId(e.target.value === 'all' ? 'all' : Number(e.target.value))}>
                        <MenuItem value="all">كل الأبراج</MenuItem>
                        {rows.towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
                    </Select>
                    <Box sx={{ flexGrow: 1 }} />
                    {filtering && <Button size="small" onClick={resetFilters}>تصفيرُ البحثِ والحالةِ</Button>}
                </Stack>

                <Stack direction="row" alignItems="center" sx={{ mt: 0.5, flexWrap: 'wrap', gap: 1.5 }}>
                    <FormControlLabel control={<Switch size="small" checked={layers.routers}
                        onChange={(e) => toggleLayer('routers', e.target.checked)} />}
                        label={<Typography variant="body2">الراوترات</Typography>} />
                    <FormControlLabel control={<Switch size="small" checked={layers.aps}
                        onChange={(e) => toggleLayer('aps', e.target.checked)} />}
                        label={<Typography variant="body2">نقاط الوصول</Typography>} />
                    <FormControlLabel control={<Switch size="small" checked={layers.cpes}
                        onChange={(e) => toggleLayer('cpes', e.target.checked)} />}
                        label={<Typography variant="body2">أجهزة المشتركين</Typography>} />
                    <FormControlLabel control={<Switch size="small" checked={layers.ptp}
                        onChange={(e) => toggleLayer('ptp', e.target.checked)} />}
                        label={<Typography variant="body2">وصلات PTP</Typography>} />
                    <Stack direction="row" alignItems="center" spacing={0.75}>
                        <Typography variant="caption" color="text.secondary">سقفُ العرضِ لكل نقطةٍ</Typography>
                        <Select size="small" value={cpeCap} SelectDisplayProps={{ 'aria-label': 'سقف أجهزة المشتركين' }}
                            sx={{ minWidth: 96 }} onChange={(e) => setCpeCap(Number(e.target.value))}>
                            {CPE_CAPS.map((c) => (
                                <MenuItem key={c} value={c}>{c === 0 ? 'بلا سقف' : c}</MenuItem>
                            ))}
                        </Select>
                    </Stack>
                </Stack>
            </Paper>

            {error && <Alert severity="error" sx={{ mb: 1 }}>{error}</Alert>}
            {loading && (
                <Box sx={{ flex: 1, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                    <CircularProgress />
                </Box>
            )}

            {!loading && !error && (
                <Box dir="ltr" sx={{ flex: 1, minHeight: 0, border: '1px solid', borderColor: 'divider', borderRadius: 2, overflow: 'hidden' }}>
                    <ReactFlow
                        nodes={nodes}
                        edges={edges}
                        nodeTypes={nodeTypes}
                        nodesDraggable={false}
                        nodesConnectable={false}
                        onlyRenderVisibleElements={nodes.length > 150}
                        minZoom={0.15}
                        maxZoom={1.6}
                        proOptions={{ hideAttribution: true }}
                        onNodeClick={(_, node) => {
                            if (node.type !== 'station') return;
                            setSelected({
                                id: node.id,
                                kind: (node.data as StationData).kind,
                                data: node.data as StationData,
                            });
                        }}
                    >
                        <Background gap={26} size={1} color={alpha(theme.palette.text.secondary, 0.16)} />
                        <Controls showInteractive={false} />
                        <MiniMap
                            pannable
                            zoomable
                            nodeColor={(n) => (n.type === 'band' ? 'transparent' : statusColor((n.data as StationData)?.status))}
                            style={{ direction: 'ltr' }}
                        />
                    </ReactFlow>
                    {nodes.length === 0 && (
                        <Alert severity={filtering ? 'info' : 'warning'}
                            sx={{ position: 'absolute', top: 70, left: '50%', transform: 'translateX(-50%)', maxWidth: 520 }}>
                            {filtering
                                ? 'لا شيءَ يطابقُ البحثَ والفلاترَ الحاليةَ — صَفِّرْهُما لترى الجردَ كلَّهُ.'
                                : 'لا توجد أبراجٌ مسجّلةٌ بعد — أضفها من جرد الشبكة (api/network) ثم أعد التحديث.'}
                        </Alert>
                    )}
                </Box>
            )}

            {!loading && !error && (counts.hiddenCpes > 0 || counts.unlinkedCpes > 0 || counts.linksOffMap > 0 || cpesCut) && (
                <Stack direction="row" sx={{ mt: 1, flexWrap: 'wrap', gap: 1 }}>
                    {counts.hiddenCpes > 0 && (
                        <Alert severity="info" sx={{ py: 0.25 }}>
                            {/* نصٌّ واحدٌ لا ثلاثُ عُقدٍ: الباحثُ في الاختبارِ يقرأُ الجملةَ كاملةً،
                                والعربيةُ المتقطعةُ بفاصلٍ لا تُطابَقُ عندَ إعادةِ بناءِ Reactِ للنصِّ. */}
                            <Typography variant="caption">
                                {`أُخفيَ ${counts.hiddenCpes} جهازاً بسقفِ العرضِ — ارفَعِ السقفَ أو ابحثْ عن اسمِهِ.`}
                            </Typography>
                        </Alert>
                    )}
                    {counts.unlinkedCpes > 0 && (
                        <Alert severity="warning" sx={{ py: 0.25 }}>
                            <Typography variant="caption">
                                {`${counts.unlinkedCpes} جهازاً بلا نقطةِ وصولٍ في الجردِ — وُصلَ بالبرجِ مباشرةً لا بالإيهامِ.`}
                            </Typography>
                        </Alert>
                    )}
                    {counts.linksOffMap > 0 && (
                        <Alert severity="info" sx={{ py: 0.25 }}>
                            <Typography variant="caption">
                                {`${counts.linksOffMap} وصلةٌ طرفاها خارج ما يُرسَمُ الآنَ (فلترٌ أو برجٌ مطفوءٌ).`}
                            </Typography>
                        </Alert>
                    )}
                    {cpesCut && (
                        <Alert severity="warning" sx={{ py: 0.25 }}>
                            <Typography variant="caption">
                                {`جُهزَ ${CPE_FETCH_CAP} جهازاً فقط، فما بعدَ السقفِ غيرُ مرسومٍ.`}
                            </Typography>
                        </Alert>
                    )}
                </Stack>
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
                    {`إطارٌ = برجٌ وما داخلَهُ أولادُهُ · ${drawn}/${whole} عقدةٌ مرسومةٌ · الجردُ كل 30 ثانيةً والقياساتُ من TowerTelemetryWorker كل 45`}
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
