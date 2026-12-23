import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
    Box, IconButton, Typography,
} from '@mui/material';
import {
    NearMe as ResetIcon, ZoomIn as ZoomInIcon, ZoomOut as ZoomOutIcon,
} from '@mui/icons-material';
import { alpha, useTheme } from '@mui/material/styles';
import { healthOf } from '../../theme/health';

export const MAP_W = 1000;
export const MAP_H = 620;
const PAD = 54;
const GRID_X = 8;
const GRID_Y = 5;
export const MIN_ZOOM = 1;
export const MAX_ZOOM = 14;
// حلقتانِ حولَ البرجِ: الداخليّةُ راوتراتُهُ، والخارجيّةُ عدَدُ نقاطِ وصولِهِ — لا إحداثياتِ
// للثانيةِ في الجردِ، فتُرسَمُ عدّاً لا موقعاً، وتقولُ الوسائطُ ذلكَ صراحةً.
const ROUTER_APART = 26;
const AP_GAP = 12;
const MAX_ROUTER_DOTS = 8;
const MAX_AP_DOTS = 14;

export type MapPoint = { x: number; y: number };
export type MapView = { x: number; y: number; k: number };

const clamp = (v: number, lo: number, hi: number) => Math.min(Math.max(v, lo), hi);

/**
 * الإسقاطُ نفسُهُ الذي عرفتهُ اللوحةُ: مقياسٌ واحدٌ للعرضِ والارتفاعِ (وإلا تمدَّدتْ سوريا
 * عمودياً حينَ تتباعدُ أبراجُها شرقاً)، ثمَّ قلبُ الياءِ لأنَّ الشاشةَ تنموُ نحوَ أسفلَ.
 */
export function projectAll(towers: any[], bounds: any): Map<number, MapPoint> {
    const p = new Map<number, MapPoint>();
    if (!bounds) return p;
    let { minLat, maxLat, minLng, maxLng } = bounds;
    // برجٌ واحدٌ أو اثنانِ متطابقانِ: لا مدى تُقسمُ عليهِ المسافةُ، فيُوسَّطُ ويُمنحُ امتداداً
    if (!(maxLat - minLat > 1e-9)) { const c = (minLat + maxLat) / 2; minLat = c - 0.02; maxLat = c + 0.02; }
    if (!(maxLng - minLng > 1e-9)) { const c = (minLng + maxLng) / 2; minLng = c - 0.02; maxLng = c + 0.02; }
    const scale = Math.min((MAP_W - 2 * PAD) / (maxLng - minLng), (MAP_H - 2 * PAD) / (maxLat - minLat));
    const offX = (MAP_W - (maxLng - minLng) * scale) / 2;
    const offY = (MAP_H - (maxLat - minLat) * scale) / 2;
    for (const t of towers) {
        if (!Number.isFinite(t.lat) || !Number.isFinite(t.lng)) continue;
        p.set(t.id, {
            x: offX + (t.lng - minLng) * scale,
            y: MAP_H - (offY + (t.lat - minLat) * scale),
        });
    }
    return p;
}

const clampX = (x: number, k: number) => clamp(x, 0, MAP_W - MAP_W / k);
const clampY = (y: number, k: number) => clamp(y, 0, MAP_H - MAP_H / k);
const clampZoom = (k: number) => clamp(k, MIN_ZOOM, MAX_ZOOM);

/** نافذةُ الرؤيةِ بالدولارِ: يُصدَّرُ للتحليلاتِ أو لمشاركَ الحالةِ بينَ الصفحةِ والخريطةِ. */
export function viewBoxOf(v: MapView) {
    return `${v.x} ${v.y} ${MAP_W / v.k} ${MAP_H / v.k}`;
}

/**
 * تقريبٌ حولَ نقطةٍ (شاشةً أو مركزاً): تبقى النقطةُ تحتَ المؤشِرِ حيثُ هي، فلا يهربُ البرجُ
 * الذي يريدُهُ الراصدُ حينَ يقرّبُ. الحدودُ: [1، 14]، والإزاحةُ محبوسةٌ داخلَ اللوحةِ.
 */
function zoomView(v: MapView, factor: number, fx: number, fy: number): MapView {
    const k = clampZoom(v.k * factor);
    if (k === v.k) return v;
    const w = MAP_W / v.k;
    const h = MAP_H / v.k;
    const w2 = MAP_W / k;
    const h2 = MAP_H / k;
    return { k, x: clampX(v.x + (fx * (w - w2)), k), y: clampY(v.y + (fy * (h - h2)), k) };
}

function panView(v: MapView, dx: number, dy: number): MapView {
    return { ...v, x: clampX(v.x + dx, v.k), y: clampY(v.y + dy, v.k) };
}

export default function MapSvg({
    towers, edges, bounds, selected, onSelect, height = 560,
}: {
    towers: any[];
    edges: any[];
    bounds: any;
    selected: number | null;
    onSelect: (id: number | null) => void;
    height?: number;
}) {
    // اللونُ يُسحبُ من السمةِ يدوياً داخلَ SVG: لو تُرِكَتْ لألوانِ sx لفاتَ الوضعُ الداكنُ
    const theme = useTheme();
    const svgRef = useRef<SVGSVGElement | null>(null);
    const [view, setView] = useState<MapView>({ x: 0, y: 0, k: MIN_ZOOM });
    const drag = useRef<{ px: number; py: number; x: number; y: number; k: number; id: number } | null>(null);
    const moved = useRef(false);

    const pts = useMemo(() => projectAll(towers ?? [], bounds), [towers, bounds]);

    const zoomAtClient = useCallback((clientX: number, clientY: number, factor: number) => {
        const el = svgRef.current;
        const rect = el?.getBoundingClientRect();
        const fx = rect && rect.width > 0 ? clamp((clientX - rect.left) / rect.width, 0, 1) : 0.5;
        const fy = rect && rect.height > 0 ? clamp((clientY - rect.top) / rect.height, 0, 1) : 0.5;
        setView((v) => zoomView(v, factor, fx, fy));
    }, []);

    const zoomCentre = useCallback((factor: number) => setView((v) => zoomView(v, factor, 0.5, 0.5)), []);
    const reset = useCallback(() => setView({ x: 0, y: 0, k: MIN_ZOOM }), []);

    useEffect(() => {
        const el = svgRef.current;
        if (!el) return undefined;
        // المستمعُ الأصيلُ وحدَهُ يستطيعُ منعَ تمريرِ الصفحةِ تحتَ الخريطةِ (React يمرّرُها انبساطيّاً)
        const onWheel = (ev: WheelEvent) => {
            ev.preventDefault();
            zoomAtClient(ev.clientX, ev.clientY, ev.deltaY < 0 ? 1.25 : 0.8);
        };
        el.addEventListener('wheel', onWheel, { passive: false });
        return () => el.removeEventListener('wheel', onWheel);
    }, [zoomAtClient]);

    if (!bounds || pts.size === 0) {
        return (
            <Box data-testid="map-empty" sx={{ height, display: 'grid', placeItems: 'center', color: 'text.secondary' }}>
                <Typography variant="body2">لا شيءَ يُرسَمُ بعدُ — أضِف إحداثياتِ الأبراجِ</Typography>
            </Box>
        );
    }

    const drawn = (edges ?? []).filter((e: any) => pts.has(e.fromTowerId) && pts.has(e.toTowerId));
    const orphan = (edges ?? []).length - drawn.length;
    const line = theme.palette.text.primary;
    const gridOpacity = theme.palette.mode === 'light' ? 0.07 : 0.13;
    const kLabel = `×${view.k.toFixed(1)}`;

    return (
        <Box sx={{ position: 'relative' }}>
            <Box sx={{ position: 'absolute', top: 8, insetInlineEnd: 8, display: 'flex', alignItems: 'center', gap: .5,
                bgcolor: alpha(theme.palette.background.paper, 0.86), borderRadius: 2, px: .5, zIndex: 1 }}>
                <Typography variant="caption" sx={{ px: .5, fontVariantNumeric: 'tabular-nums' }}>{kLabel}</Typography>
                <IconButton size="small" onClick={() => zoomCentre(1.5)} aria-label="تقريب" disabled={view.k >= MAX_ZOOM}>
                    <ZoomInIcon fontSize="small" />
                </IconButton>
                <IconButton size="small" onClick={() => zoomCentre(1 / 1.5)} aria-label="تبعيد" disabled={view.k <= MIN_ZOOM}>
                    <ZoomOutIcon fontSize="small" />
                </IconButton>
                <IconButton size="small" onClick={reset} aria-label="إعادةُ الإطار" disabled={view.k === MIN_ZOOM && view.x === 0 && view.y === 0}>
                    <ResetIcon fontSize="small" />
                </IconButton>
            </Box>
            <svg
                ref={svgRef}
                data-testid="map-svg"
                viewBox={viewBoxOf(view)}
                role="group"
                aria-label="خريطةُ الأبراجِ والوصلاتِ"
                style={{ width: '100%', height: 'auto', display: 'block', touchAction: 'none', cursor: 'grab',
                    background: alpha(line, theme.palette.mode === 'light' ? 0.03 : 0.05) }}
                onPointerDown={(e) => {
                    if (e.pointerType === 'mouse' && e.button !== 0) return;
                    drag.current = { px: e.clientX, py: e.clientY, x: view.x, y: view.y, k: view.k, id: e.pointerId };
                    moved.current = false;
                    (e.currentTarget as SVGSVGElement).setPointerCapture?.(e.pointerId);
                }}
                onPointerMove={(e) => {
                    const d = drag.current;
                    if (!d) return;
                    const rect = (e.currentTarget as SVGSVGElement).getBoundingClientRect();
                    const per = rect.width > 0 ? (MAP_W / d.k) / rect.width : 1;
                    const dx = (e.clientX - d.px) * per;
                    const dy = (e.clientY - d.py) * per;
                    if (Math.abs(e.clientX - d.px) + Math.abs(e.clientY - d.py) > 6) moved.current = true;
                    setView(panView({ x: d.x, y: d.y, k: d.k }, -dx, -dy));
                }}
                onPointerUp={(e) => {
                    (e.currentTarget as SVGSVGElement).releasePointerCapture?.(e.pointerId);
                    drag.current = null;
                }}
                onPointerCancel={() => { drag.current = null; }}
            >
                {Array.from({ length: GRID_X + 1 }).map((_, i) => (
                    <line key={`gx${i}`} data-node="grid" x1={(i * MAP_W) / GRID_X} y1={0} x2={(i * MAP_W) / GRID_X} y2={MAP_H}
                        stroke={line} strokeOpacity={gridOpacity} />
                ))}
                {Array.from({ length: GRID_Y + 1 }).map((_, i) => (
                    <line key={`gy${i}`} data-node="grid" x1={0} y1={(i * MAP_H) / GRID_Y} x2={MAP_W} y2={(i * MAP_H) / GRID_Y}
                        stroke={line} strokeOpacity={gridOpacity} />
                ))}
                {drawn.map((e: any) => {
                    const a = pts.get(e.fromTowerId)!;
                    const b = pts.get(e.toTowerId)!;
                    const h = healthOf(e.health);
                    return (
                        <line key={e.id} data-node="link" x1={a.x} y1={a.y} x2={b.x} y2={b.y}
                            stroke={h.color} strokeWidth={e.isBackup ? 2 : 3.5}
                            strokeDasharray={e.isBackup ? '7 5' : undefined}
                            strokeOpacity={e.health === 'stale' ? 0.45 : 0.85}>
                            {/* عنوانٌ أصليٌّ في SVG لا Tooltipٌ من MUI: التلمتريةُ داخلَ لوحةٍ تُقرَّبُ
                                وتُحرَّكُ، فلا_portalَ ولا مستمعَ فأرةٍ يزاحمُ السحبَ. */}
                            <title>{`${e.name} — ${h.label}${e.utilizationPercent != null ? ` · ${e.utilizationPercent}%` : ''}`}</title>
                        </line>
                    );
                })}
                {towers.map((t: any) => {
                    const p = pts.get(t.id);
                    if (!p) return null;
                    const h = healthOf(t.health);
                    const r = 11 + Math.min(15, Math.sqrt(Math.max(0, t.onlineSessions ?? 0)) * 3.2);
                    const on = selected === t.id;
                    const routers: any[] = (t.routers ?? []).slice(0, MAX_ROUTER_DOTS);
                    const apTotal = Math.max(0, Number(t.accessPoints ?? 0) || 0);
                    const apDots = Math.min(apTotal, MAX_AP_DOTS);
                    return (
                        <g key={t.id} data-node="tower-group" style={{ cursor: 'pointer' }}
                            onClick={() => { if (!moved.current) onSelect(on ? null : t.id); }}>
                            <title>{`${t.name} — ${h.label} · ${t.onlineSessions ?? 0} جلسة · ${(t.routers ?? []).length} راوتر · ${apTotal} نقطة وصول`}</title>
                            {on && <circle data-node="halo" cx={p.x} cy={p.y} r={r + 24} fill="none"
                                stroke={h.color} strokeWidth={2} strokeOpacity={0.5} />}
                            {routers.map((rt: any, i: number) => {
                                const a = (i * 2 * Math.PI) / routers.length - Math.PI / 2;
                                const rh = healthOf(rt.status === 'Online' ? 'up' : rt.status === 'Offline' ? 'down' : 'stale');
                                return (
                                    <circle key={rt.id ?? `r${i}`} data-node="router"
                                        cx={p.x + Math.cos(a) * (r + ROUTER_APART)}
                                        cy={p.y + Math.sin(a) * (r + ROUTER_APART)}
                                        r={4} fill={rh.color} stroke={theme.palette.background.paper} strokeWidth={1} />
                                );
                            })}
                            {Array.from({ length: apDots }).map((_, i: number) => {
                                const a = (i * 2 * Math.PI) / Math.max(1, apDots) - Math.PI / 2;
                                const rr = r + ROUTER_APART + AP_GAP;
                                return (
                                    <rect key={`ap${i}`} data-node="ap"
                                        x={p.x + Math.cos(a) * rr - 2} y={p.y + Math.sin(a) * rr - 2}
                                        width={4} height={4} rx={1}
                                        fill={alpha(line, 0.55)} />
                                );
                            })}
                            <circle data-node="tower" cx={p.x} cy={p.y} r={r} fill={h.color}
                                fillOpacity={t.isActive === false ? 0.35 : 0.85}
                                stroke={on ? line : theme.palette.background.paper} strokeWidth={on ? 2.5 : 1.5} />
                            <text x={p.x} y={p.y + 4} textAnchor="middle" fontSize={11} fontWeight={700} fill="#fff">
                                {t.onlineSessions || ''}
                            </text>
                            <text x={p.x} y={p.y + r + 14} textAnchor="middle" fontSize={12} fill={line}>{t.name}</text>
                            {apTotal > apDots && (
                                <text x={p.x} y={p.y - r - ROUTER_APART - AP_GAP - 6} textAnchor="middle"
                                    fontSize={10} fill={alpha(line, 0.7)}>{`+${apTotal - apDots}`}</text>
                            )}
                        </g>
                    );
                })}
                {orphan > 0 && (
                    <text x={PAD} y={MAP_H - 16} fontSize={13} fill={theme.palette.warning.dark}>
                        {orphan} وصلةٌ بينَ أبراجٍ بلا إحداثياتٍ — لا تُرسَمُ ولا تُلغى
                    </text>
                )}
            </svg>
            <Typography variant="caption" color="text.secondary" sx={{ px: 1 }}>
                عجلةُ الفأرةِ تُقرِّبُ، والسحبُ يُحرِّكُ، والنقرُ على برجٍ يفتحُ بطاقتَهُ
            </Typography>
        </Box>
    );
}
