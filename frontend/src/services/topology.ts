// خريطةٌ فيها مئةُ جهازٍ في رقعةٍ واحدةٍ لا تُقرأُ: الخطوطُ تتقاطعُ، ويضيعُ البرجُ بينَ
// أولادِه، ومن كتبَ «المرجِ» بالتشكيلِ لا يجدُ سطرَهُ لأنَ الهمزةَ دُخِلتْ بألفٍ أخرى.
// البناءُ هنا دالّةٌ صرفةٌ تُجمِّعُ كلَّ برجٍ في نطاقِه وتُطبِّقُ البحثَ والحالةَ والمنطقةَ
// قبلَ أن تصلَ عقدةٌ واحدةٌ إلى الشاشة، ويُقالُ للمُخفيِّ عددٌ مسمّىً فلا يبقى فراغٌ
// يفسّرُهُ الناظرُ على أنهُ «لا يوجد» بينما هو «لم يُرسَم».

import type { Edge, Node } from 'reactflow';

export type StationKind = 'tower' | 'router' | 'ap' | 'cpe';
export type StatusFilter = 'all' | 'online' | 'problem' | 'unknown';
export type StatusBucket = Exclude<StatusFilter, 'all'>;

export interface TowerRow {
    id: number; name: string; code?: string | null; region?: string | null;
    location?: string | null; isActive?: boolean | null;
}
export interface RouterRow {
    id: number; name: string; towerId?: number | null; deviceName?: string | null;
    nasIdentifier?: string | null; managementIp?: string | null; vpnIp?: string | null;
    status?: string | null; cpuLoadPercent?: number | null; memoryUsedPercent?: number | null;
    activeSessions?: number | null; mikrotikDeviceId?: number | null;
}
export interface ApRow {
    id: number; name: string; towerId?: number | null; ssid?: string | null;
    model?: string | null; managementIp?: string | null; status?: string | null;
}
export interface CpeRow {
    id: number; clientId?: number | null; clientUsername?: string | null; clientName?: string | null;
    accessPointId?: number | null; accessPointName?: string | null; model?: string | null;
    serialNumber?: string | null; macAddress?: string | null; managementIp?: string | null;
    status?: string | null; signalLevel?: number | null; towerName?: string | null;
}
export interface DpRow {
    id: number; name: string; region?: string | null; boxCount?: number | null;
    clientCount?: number | null; towerSiteId?: number | null;
}
export interface PtpRow {
    id: number; name: string; fromTowerId?: number | null; toTowerId?: number | null;
    status?: string | null; band?: string | null; isBackup?: boolean | null;
}

export interface TopoRows {
    towers: TowerRow[]; routers: RouterRow[]; aps: ApRow[];
    dps: DpRow[]; cpes: CpeRow[]; links: PtpRow[];
}

export interface TopoLayers { routers: boolean; aps: boolean; cpes: boolean; ptp: boolean }

export interface TopoFilters {
    search: string;
    status: StatusFilter;
    region: string;
    towerId: number | 'all';
    layers: TopoLayers;
    cpeCap: number;
}

export interface StationData {
    kind: StationKind;
    label: string;
    sub: string;
    status: string;
    statusText: string;
    metrics: string[];
    hit: boolean;
    raw: Record<string, any>;
}

export interface BandData {
    kind: 'band';
    meta: string;
    chips: string[];
    towerName: string;
    status: string;
    statusText: string;
}

export type TopoNodeData = StationData | BandData;

export interface TopoCounts {
    bands: number;
    towers: number;
    routers: number;
    aps: number;
    cpes: number;
    hiddenCpes: number;
    unlinkedCpes: number;
    links: number;
    linksOffMap: number;
}

export interface TopoResult {
    nodes: Node<TopoNodeData>[];
    edges: Edge[];
    counts: TopoCounts;
}

// مقياسُ الرقعةِ ثابتٌ لا يُشتقُّ من عددِ العقدِ: النطاقاتُ تتراصُ عمودياً، فلا يقفزُ
// مكانُ برجٍ حينَ تُضافُ عقدةٌ أو تُطفأُ طبقةٌ.
export const BAND = {
    pad: 16,
    head: 44,
    colTower: 16,
    colDevice: 320,
    colCpe: 632,
    nodeW: 268,
    rowDevice: 108,
    rowCpe: 84,
    rowTower: 108,
    gap: 28,
};

const ONLINE_WORDS = new Set(['online', 'active', 'up', 'connected']);
const PROBLEM_WORDS = new Set(['offline', 'unreachable', 'down', 'degraded', 'lost']);

/**
 * طيُّ التشكيلِ والتطويلِ وصورِ الألفِ والياءِ والتاءِ المربوطةِ: الاسمُ في الجردِ
 * «برجُ المرجِ»، واليدُ تكتبُ «المرج»، فلا يجوزُ أن يكونَ الفارقُ بينَهُما عقدةً مخفيّةً.
 * النقاطُ مَعالِمُ لا حروفٌ: الهمزةُ قد تأتي مُركّبةً من ألفٍ وعَلامةٍ، فالتطبيعُ NFKD
 * يفرقُهُما والقطعُ بعدَهُ يصيبُ العلامةَ وحدَها، ولا يتركُ للكاتِبِ حرفاً لا يُرى.
 */
export function foldArabic(value: string): string {
    return String(value ?? '')
        .normalize('NFKD')
        .replace(/[\u064B-\u0655\u0670\u0640]/g, '')
        .replace(/\u0649/g, 'ي')
        .replace(/\u0629/g, 'ه')
        .replace(/\u0624/g, 'و')
        .replace(/\u0626/g, 'ي')
        .replace(/\s+/g, ' ')
        .trim()
        .toLowerCase();
}

/** الحيُّ والقطْعُ والجهلُ ثلاثُ سلالٍ: الفلترُ يُعرَضُ كذلكَ لا بستِ كلماتٍ متجاورةٍ. */
export function statusBucket(status?: string | null): StatusBucket {
    const v = String(status ?? '').trim().toLowerCase();
    if (ONLINE_WORDS.has(v)) return 'online';
    if (PROBLEM_WORDS.has(v)) return 'problem';
    return 'unknown';
}

/** كلمةُ الحالةِ عربيةٌ كما في لوحةِ الأبراجِ: لا «Offline» خامّةٌ في وسطِ الشاشةِ. */
export function statusLabel(status?: string | null): string {
    const v = String(status ?? '').trim().toLowerCase();
    if (v === 'online' || v === 'active') return 'حيّ';
    if (v === 'degraded') return 'مُتدهورة';
    if (v === 'offline') return 'منقطع';
    if (v === 'unreachable') return 'تعذّر الوصول';
    if (v === 'disabled') return 'موقوف';
    return 'لم تُقرأ';
}

export function defaultFilters(over: Partial<TopoFilters> = {}): TopoFilters {
    return {
        search: '',
        status: 'all',
        region: 'all',
        towerId: 'all',
        layers: { routers: true, aps: true, cpes: false, ptp: false },
        cpeCap: 12,
        ...over,
    };
}

export function isFiltering(filters: TopoFilters): boolean {
    return foldArabic(filters.search) !== '' || filters.status !== 'all';
}

function fold(...parts: (string | number | null | undefined)[]): string {
    return foldArabic(parts.filter((p) => p !== null && p !== undefined && p !== '').join(' '));
}

function clean(v: string | number | null | undefined, fallback: string): string {
    const s = v === null || v === undefined ? '' : String(v).trim();
    return s === '' ? fallback : s;
}

function pct(v: number | null | undefined): string | null {
    return typeof v === 'number' && Number.isFinite(v) ? `${Math.round(v)}%` : null;
}

function metricsOf(cpu: number | null | undefined, ram: number | null | undefined, sessions?: number | null): string[] {
    const out: string[] = [];
    const c = pct(cpu);
    const m = pct(ram);
    if (c) out.push(`معالج ${c}`);
    if (m) out.push(`ذاكرة ${m}`);
    if (typeof sessions === 'number') out.push(`${sessions} جلسة`);
    return out;
}

interface PlacedStation { id: string; x: number; y: number; data: StationData }
interface PlacedEdge { source: string; target: string }

interface BandPlan {
    id: string;
    meta: string;
    chips: string[];
    towerName: string;
    status: string;
    statusText: string;
    width: number;
    height: number;
    stations: PlacedStation[];
    edges: PlacedEdge[];
}

/**
 * البنيةُ أولاً: كلُّ برجٍ نطاقٌ مستقلٌّ بأولادِه، وما لا برجَ لهُ نطاقٌ أخيرٌ مسمّىٌّ.
 * الدالّةُ لا تلمسُ React ولا الشبكةَ، فتُقاسُ عليهِ التصفيةُ والزمنُ في اختبارٍ واحدٍ.
 */
export function buildTopology(rows: TopoRows, filters: TopoFilters): TopoResult {
    const q = foldArabic(filters.search);
    const pruning = q !== '' || filters.status !== 'all';
    const towerIds = new Set(rows.towers.map((t) => t.id));
    const apById = new Map(rows.aps.map((a) => [a.id, a]));
    const showCpes = filters.layers.cpes && filters.layers.aps;

    // الخُطافُ تُطوَى مرّةً واحدةً لكلِّ سطرٍ: البحثُ على مئةِ جهازٍ يُعادُ مع كلِّ ضغطةِ
    // مفتاحٍ، وتكرارُ الطيِّ داخلَ الحلقةِ يكلّفُ أكثرَ من المقارنةِ نفسِها.
    const towerHay = new Map(rows.towers.map((t) => [t.id, fold(t.name, t.code, t.region, t.location)]));
    const routerHay = new Map(rows.routers.map((r) => [r.id, fold(r.name, r.deviceName, r.nasIdentifier, r.managementIp, r.vpnIp)]));
    const apHay = new Map(rows.aps.map((a) => [a.id, fold(a.name, a.ssid, a.model, a.managementIp)]));
    const cpeHay = new Map(rows.cpes.map((c) => [c.id, fold(c.clientUsername, c.clientName, c.model, c.serialNumber, c.macAddress, c.managementIp)]));
    const towerByName = new Set(rows.towers.map((t) => fold(t.name)));

    const passes = (hay: string, status: string | null | undefined): boolean => {
        if (q !== '' && !hay.includes(q)) return false;
        if (filters.status !== 'all' && statusBucket(status) !== filters.status) return false;
        return true;
    };
    const hit = (id: number, map: Map<number, string>): boolean => q !== '' && map.get(id)!.includes(q);

    const routersByTower = new Map<number, RouterRow[]>();
    const routersUnfiled: RouterRow[] = [];
    rows.routers.forEach((r) => {
        if (r.towerId == null || !towerIds.has(r.towerId)) { routersUnfiled.push(r); return; }
        const list = routersByTower.get(r.towerId) ?? [];
        list.push(r);
        routersByTower.set(r.towerId, list);
    });
    const apsByTower = new Map<number, ApRow[]>();
    const apsUnfiled: ApRow[] = [];
    rows.aps.forEach((a) => {
        if (a.towerId == null || !towerIds.has(a.towerId)) { apsUnfiled.push(a); return; }
        const list = apsByTower.get(a.towerId) ?? [];
        list.push(a);
        apsByTower.set(a.towerId, list);
    });
    const cpesByAp = new Map<number, CpeRow[]>();
    const cpesNoAp: CpeRow[] = [];
    rows.cpes.forEach((c) => {
        const ap = c.accessPointId != null ? apById.get(c.accessPointId) : undefined;
        if (!ap || ap.towerId == null || !towerIds.has(ap.towerId)) { cpesNoAp.push(c); return; }
        const list = cpesByAp.get(ap.id) ?? [];
        list.push(c);
        cpesByAp.set(ap.id, list);
    });
    const dpsByTower = new Map<number, DpRow[]>();
    rows.dps.forEach((d) => {
        if (d.towerSiteId == null || !towerIds.has(d.towerSiteId)) return;
        const list = dpsByTower.get(d.towerSiteId) ?? [];
        list.push(d);
        dpsByTower.set(d.towerSiteId, list);
    });

    const counts: TopoCounts = {
        bands: 0, towers: 0, routers: 0, aps: 0, cpes: 0,
        hiddenCpes: 0, unlinkedCpes: 0, links: 0, linksOffMap: 0,
    };
    const drawnCpes = new Set<number>();

    const cpeStation = (c: CpeRow, sub: string): PlacedStation => ({
        id: `c-${c.id}`,
        x: BAND.colCpe,
        y: 0,
        data: {
            kind: 'cpe',
            label: clean(c.clientUsername, clean(c.clientName, `مشترك #${c.id}`)),
            sub,
            status: c.status ?? 'Unknown',
            statusText: statusLabel(c.status),
            metrics: typeof c.signalLevel === 'number' ? [`إشارة ${Math.round(c.signalLevel)}`] : [],
            hit: hit(c.id, cpeHay),
            raw: c as unknown as Record<string, any>,
        },
    });
    const routerStation = (r: RouterRow, x: number): PlacedStation => ({
        id: `r-${r.id}`,
        x,
        y: 0,
        data: {
            kind: 'router',
            label: r.name,
            sub: clean(r.managementIp, clean(r.vpnIp, clean(r.deviceName, 'بلا عنوانِ إدارة'))),
            status: r.status ?? 'Unknown',
            statusText: statusLabel(r.status),
            metrics: metricsOf(r.cpuLoadPercent, r.memoryUsedPercent, r.activeSessions),
            hit: hit(r.id, routerHay),
            raw: r as unknown as Record<string, any>,
        },
    });
    const apStation = (a: ApRow, x: number, metrics: string[]): PlacedStation => ({
        id: `a-${a.id}`,
        x,
        y: 0,
        data: {
            kind: 'ap',
            label: a.name,
            sub: clean(a.ssid, clean(a.managementIp, clean(a.model, 'بلا ssid'))),
            status: a.status ?? 'Unknown',
            statusText: statusLabel(a.status),
            metrics,
            hit: hit(a.id, apHay),
            raw: a as unknown as Record<string, any>,
        },
    });

    /** نطاقُ برجٍ واحدٍ، أو null إن لم يُبقِ فيهِ بحثٌ ولا فلترُ حالةٍ شيئاً. */
    const planTower = (tower: TowerRow): BandPlan | null => {
        const towerHit = q !== '' && towerHay.get(tower.id)!.includes(q);
        const allRouters = routersByTower.get(tower.id) ?? [];
        const allAps = apsByTower.get(tower.id) ?? [];
        const routers = filters.layers.routers ? allRouters.filter((r) => passes(routerHay.get(r.id)!, r.status)) : [];
        // نقطةُ وصولٍ لا تطابقُ اسمَها لكنَّ أحدَ مشتركيها يطابقُ تبقى أباً مرسومًا:
        // البحثُ عن مشتركٍ لا يجوزُ أن يُلغيَ مكانَهُ في الرقعةِ لأنَ اسمَ أبيه غيرُ مقروءٍ.
        const aps = filters.layers.aps ? allAps.filter((a) => passes(apHay.get(a.id)!, a.status)
            || (showCpes && (cpesByAp.get(a.id) ?? []).some((c) => passes(cpeHay.get(c.id)!, c.status)))) : [];
        if (pruning && !towerHit && routers.length === 0 && aps.length === 0) return null;

        const stations: PlacedStation[] = [];
        const edges: PlacedEdge[] = [];
        const towerNodeId = `t-${tower.id}`;
        let deviceY = BAND.head;
        let cpeY = BAND.head;
        let shown = 0;
        let hidden = 0;

        routers.forEach((r) => {
            const s = routerStation(r, BAND.colDevice);
            s.y = deviceY;
            stations.push(s);
            edges.push({ source: towerNodeId, target: s.id });
            deviceY += BAND.rowDevice;
        });
        aps.forEach((a) => {
            const rowY = Math.max(deviceY, cpeY);
            const kids = showCpes ? (cpesByAp.get(a.id) ?? []) : [];
            // السقفُ لكلِّ نقطةٍ لا لكلِّ البرجِ: وإلا صارَ أكبرُ مركزٍ في البرجِ هو
            // من يبتلعُ مقاعدَ العرضِ، وتبقى نقطةٌ ثانيةٌ بلا ولدٍ واحدٍ على الشاشةِ.
            const drawnKids: CpeRow[] = [];
            let hiddenHere = 0;
            kids.forEach((c) => {
                if (!passes(cpeHay.get(c.id)!, c.status)) return;
                if (drawnKids.length >= filters.cpeCap) { hiddenHere++; return; }
                drawnKids.push(c);
            });
            const s = apStation(a, BAND.colDevice,
                drawnKids.length ? [`${drawnKids.length} جهازاً`] : []);
            s.y = rowY;
            stations.push(s);
            edges.push({ source: towerNodeId, target: s.id });
            deviceY = rowY + BAND.rowDevice;
            let kidY = Math.max(rowY, cpeY);
            drawnKids.forEach((c) => {
                const cs = cpeStation(c, clean(c.model, clean(c.managementIp, 'بلا طرازٍ مسجّل')));
                cs.y = kidY;
                stations.push(cs);
                edges.push({ source: s.id, target: cs.id });
                drawnCpes.add(c.id);
                shown++;
                kidY += BAND.rowCpe;
            });
            cpeY = kidY;
            hidden += hiddenHere;
        });

        // أجهزةٌ لا نقطةَ لها في الجردِ: تُرسَمُ مسمّاةً في أسفلِ نطاقِ برجِها حين عُرفَ
        // برجُها، وإلا بقيتْ في نطاقِ «بلا برجٍ منسوب» — لا تسقطُ سراً من الشاشةِ.
        if (showCpes) {
            if (cpeY < deviceY) cpeY = deviceY;
            let looseDrawn = 0;
            (cpesNoAp.filter((c) => !drawnCpes.has(c.id) && c.towerName && fold(c.towerName) === fold(tower.name)))
                .forEach((c) => {
                if (!passes(cpeHay.get(c.id)!, c.status)) return;
                if (looseDrawn >= filters.cpeCap) { hidden++; return; }
                const cs = cpeStation(c, c.accessPointId == null
                    ? 'بلا نقطةِ وصولٍ مسجّلة'
                    : clean(c.accessPointName, 'نقطةٌ خارج الجرد'));
                cs.y = cpeY;
                stations.push(cs);
                edges.push({ source: towerNodeId, target: cs.id });
                drawnCpes.add(c.id);
                shown++;
                looseDrawn++;
                counts.unlinkedCpes++;
                cpeY += BAND.rowCpe;
            });
        }

        const bottom = Math.max(deviceY, cpeY);
        const dps = dpsByTower.get(tower.id) ?? [];
        const chips = [`${routers.length} راوتر`, `${aps.length} نقطة وصول`, `${shown} مشترك`];
        if (hidden > 0) chips.push(`أُخفيَ ${hidden}`);
        if (dps.length > 0) chips.push(`${dps.length} نقاط توزيع`);

        const towerStatus = tower.isActive === false ? 'Disabled' : 'Online';
        stations.push({
            id: towerNodeId,
            x: BAND.colTower,
            y: BAND.head + Math.max(0, (bottom - BAND.head - BAND.rowTower) / 2),
            data: {
                kind: 'tower', label: tower.name,
                sub: [clean(tower.code, ''), clean(tower.region, '')].filter(Boolean).join(' · ') || 'بلا رمزٍ ولا منطقة',
                status: towerStatus, statusText: statusLabel(towerStatus),
                metrics: [], hit: towerHit, raw: tower as unknown as Record<string, any>,
            },
        });

        counts.bands++;
        counts.towers++;
        counts.routers += routers.length;
        counts.aps += aps.length;
        counts.cpes += shown;
        counts.hiddenCpes += hidden;

        return {
            id: `band-${tower.id}`,
            meta: [clean(tower.region, 'بلا منطقة'), clean(tower.location, '')].filter(Boolean).join(' · '),
            chips,
            towerName: tower.name,
            status: towerStatus,
            statusText: statusLabel(towerStatus),
            width: (shown > 0 ? BAND.colCpe : BAND.colDevice) + BAND.nodeW + BAND.pad,
            height: bottom + BAND.pad,
            stations,
            edges,
        };
    };

    const plans: BandPlan[] = [];
    rows.towers.forEach((tower) => {
        if (filters.region !== 'all' && clean(tower.region, '') !== filters.region) return;
        if (filters.towerId !== 'all' && tower.id !== filters.towerId) return;
        const plan = planTower(tower);
        if (plan) plans.push(plan);
    });

    if (filters.region === 'all' && filters.towerId === 'all') {
        const plan = planUnfiled(routersUnfiled, apsUnfiled, cpesNoAp);
        if (plan) plans.push(plan);
    }

    function planUnfiled(orphanRouters: RouterRow[], orphanAps: ApRow[], looseCpes: CpeRow[]): BandPlan | null {
        const routers = filters.layers.routers ? orphanRouters.filter((r) => passes(routerHay.get(r.id)!, r.status)) : [];
        const aps = filters.layers.aps ? orphanAps.filter((a) => passes(apHay.get(a.id)!, a.status)) : [];
        const loose = showCpes
            ? looseCpes.filter((c) => !drawnCpes.has(c.id) && !towerByName.has(fold(c.towerName)))
                  .filter((c) => passes(cpeHay.get(c.id)!, c.status))
            : [];
        if (routers.length === 0 && aps.length === 0 && loose.length === 0) return null;

        const stations: PlacedStation[] = [];
        const edges: PlacedEdge[] = [];
        let y = BAND.head;
        let shown = 0;

        routers.forEach((r) => {
            const s = routerStation(r, BAND.colDevice);
            s.y = y;
            stations.push(s);
            y += BAND.rowDevice;
        });
        aps.forEach((a) => {
            const s = apStation(a, BAND.colDevice, []);
            s.y = y;
            stations.push(s);
            y += BAND.rowDevice;
            (cpesByAp.get(a.id) ?? []).forEach((c) => {
                if (drawnCpes.has(c.id) || !passes(cpeHay.get(c.id)!, c.status)) return;
                if (shown >= filters.cpeCap) { counts.hiddenCpes++; return; }
                const cs = cpeStation(c, clean(c.model, 'بلا طرازٍ مسجّل'));
                cs.y = y;
                stations.push(cs);
                edges.push({ source: s.id, target: cs.id });
                drawnCpes.add(c.id);
                shown++;
                y += BAND.rowCpe;
            });
        });
        loose.forEach((c) => {
            if (shown >= filters.cpeCap) { counts.hiddenCpes++; return; }
            const cs = cpeStation(c, c.accessPointId == null
                ? 'بلا نقطةِ وصولٍ مسجّلة'
                : clean(c.accessPointName, 'نقطةٌ خارج الجرد'));
            cs.y = y;
            stations.push(cs);
            drawnCpes.add(c.id);
            shown++;
            counts.unlinkedCpes++;
            y += BAND.rowCpe;
        });

        counts.bands++;
        counts.routers += routers.length;
        counts.aps += aps.length;
        counts.cpes += shown;

        return {
            id: 'band-unfiled',
            meta: 'لم تُنسَب إلى برجٍ في الجرد',
            chips: [`${routers.length} راوتر`, `${aps.length} نقطة وصول`, `${shown} مشترك`],
            towerName: 'بلا برجٍ منسوب',
            status: 'Unknown',
            statusText: '',
            width: (shown > 0 ? BAND.colCpe : BAND.colDevice) + BAND.nodeW + BAND.pad,
            height: y + BAND.pad,
            stations,
            edges,
        };
    }

    const nodes: Node<TopoNodeData>[] = [];
    const edges: Edge[] = [];
    let cursor = 0;
    plans.forEach((plan) => {
        nodes.push({
            id: plan.id,
            type: 'band',
            position: { x: 0, y: cursor },
            draggable: false,
            selectable: false,
            style: { width: plan.width, height: plan.height },
            data: { kind: 'band', meta: plan.meta, chips: plan.chips, towerName: plan.towerName, status: plan.status, statusText: plan.statusText },
        });
        plan.stations.forEach((s) => {
            nodes.push({
                id: s.id,
                type: 'station',
                position: { x: s.x, y: s.y },
                parentNode: plan.id,
                extent: 'parent',
                draggable: false,
                data: s.data,
            });
        });
        plan.edges.forEach((e) => edges.push({
            id: `e-${e.source}-${e.target}`,
            source: e.source,
            target: e.target,
            type: 'smoothstep',
            style: { stroke: '#cbd5e1', strokeWidth: 1.1 },
        }));
        cursor += plan.height + BAND.gap;
    });

    // وصلاتُ PTP بين الأبراجِ وحدَها: طبقةٌ مطفوءةٌ افتراضاً لأنَ خطوطَها الطويلةَ هي ما
    // يقطعُ الرقعةَ، ومَن أشعلَها طلبَ أن يرى الشبكةَ لا أن يقرأَ جرداً.
    if (filters.layers.ptp) {
        const drawn = new Set(nodes.map((n) => n.id));
        rows.links.forEach((l) => {
            const from = l.fromTowerId != null ? `t-${l.fromTowerId}` : null;
            const to = l.toTowerId != null ? `t-${l.toTowerId}` : null;
            if (!from || !to || from === to || !drawn.has(from) || !drawn.has(to)) { counts.linksOffMap++; return; }
            counts.links++;
            edges.push({
                id: `p-${l.id}`,
                source: from,
                target: to,
                type: 'default',
                label: [clean(l.band, ''), statusLabel(l.status)].filter(Boolean).join(' · '),
                labelStyle: { fontSize: 10, fill: '#64748b' },
                labelBgStyle: { fill: '#f8fafc', fillOpacity: 0.92 },
                style: { stroke: linkStroke(l.status), strokeWidth: 1.6, opacity: 0.8, strokeDasharray: l.isBackup ? '6 4' : undefined },
            });
        });
    }

    return { nodes, edges, counts };
}

function linkStroke(status?: string | null): string {
    const bucket = statusBucket(status);
    return bucket === 'online' ? '#16a34a' : bucket === 'problem' ? '#dc2626' : '#94a3b8';
}
