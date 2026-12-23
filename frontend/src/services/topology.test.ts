import { describe, expect, it } from 'vitest';
import {
    buildTopology,
    defaultFilters,
    foldArabic,
    statusBucket,
    statusLabel,
    type ApRow,
    type BandData,
    type CpeRow,
    type DpRow,
    type PtpRow,
    type RouterRow,
    type StationData,
    type TopoRows,
    type TowerRow,
} from './topology';

// الرقعةُ تُبنى في دالّةٍ صرفةٍ قبلَ أن تصلَ إلى React، فتُقاسُ هُنا التصفيةُ والزمنُ
// بلا خادمٍ ولا متصفّحٍ: مئةُ عقدةٍ وشريطُ بحثٍ، لا شبكةٌ ولا جهازٌ.

const ALL_LAYERS = { routers: true, aps: true, cpes: true, ptp: true };

function tower(id: number, over: Partial<TowerRow> = {}): TowerRow {
    return { id, name: `برجُ ${id}`, code: `TW-${id}`, region: 'ريف دمشق', isActive: true, ...over };
}
function router(id: number, towerId: number | null, over: Partial<RouterRow> = {}): RouterRow {
    return { id, name: `راوترُ ${id}`, towerId, managementIp: `10.20.${id}.1`, status: 'Online', ...over };
}
function ap(id: number, towerId: number | null, over: Partial<ApRow> = {}): ApRow {
    return { id, name: `نقطةُ وصولٍ ${id}`, towerId, ssid: `SHAM-${id}`, status: 'Online', ...over };
}
function cpe(id: number, apId: number | null, over: Partial<CpeRow> = {}): CpeRow {
    return { id, clientId: id, clientUsername: `030000${id}`, accessPointId: apId, status: 'Online', signalLevel: -61, ...over };
}
function rows(over: Partial<TopoRows> = {}): TopoRows {
    return { towers: [], routers: [], aps: [], dps: [], cpes: [], links: [], ...over };
}

describe('buildTopology — البحثُ والتصفيةُ والتجميعُ', () => {
    it('يطوي التشكيلَ وصورَ الهمزةِ حتى يجدَ الكاتبُ «المرج» سطرَهُ', () => {
        expect(foldArabic('برجُ المرجِ')).toBe('برج المرج');
        expect(foldArabic('نقطةُ الوصولِ')).toBe('نقطه الوصول');
        // الألفُ المعروفةُ قد تأتي مُركّبةً من حرفٍ وعلامةٍ (U+0627 U+0654): لو سقطتِ
        // العلامةُ من الطيِّ لكانَ اسمٌ واحدٌ اسمينِ، وسطرٌ موجودٌ سطراً لا يجدُهُ باحثٌ.
        expect(foldArabic('\u0623\u0647\u0627\u0644')).toBe(foldArabic('\u0627\u0654\u0647\u0627\u0644'));
        expect(foldArabic('آلُ البيتِ')).toBe('ال البيت');
        expect(statusBucket('Unreachable')).toBe('problem');
        expect(statusBucket('Unknown')).toBe('unknown');
        expect(statusLabel('Unreachable')).toBe('تعذّر الوصول');
        expect(statusLabel('Disabled')).toBe('موقوف');
    });

    it('يجدُ البحثُ المُركَّبُ من لوحةِ مفاتيحَ أخرى نفسَ العقدةِ', () => {
        const r = rows({ towers: [tower(1, { name: 'برجُ أهالٍ' })], routers: [router(11, 1)] });
        const byComposed = buildTopology(r, defaultFilters({ search: '\u0623\u0647\u0627\u0644' }));
        const byDecomposed = buildTopology(r, defaultFilters({ search: '\u0627\u0654\u0647\u0627\u0644' }));

        expect(byComposed.counts.towers).toBe(1);
        expect(byDecomposed.counts.towers).toBe(1);
        expect(byDecomposed.nodes.map((n) => n.id)).toEqual(byComposed.nodes.map((n) => n.id));
    });

    it('يبقي بحثُ البرجِ نطاقَهُ وحدَهُ ولا يتركُ عقدةً من برجٍ آخرَ', () => {
        const r = rows({
            towers: [tower(1, { name: 'برجُ المرجِ' }), tower(2, { name: 'برجُ عربينَ' })],
            routers: [router(11, 1), router(12, 2)],
            aps: [ap(21, 2)],
        });
        const { nodes, counts } = buildTopology(r, defaultFilters({ search: 'المرج' }));
        const ids = nodes.map((n) => n.id);

        expect(counts.towers).toBe(1);
        expect(ids).toContain('t-1');
        expect(ids).not.toContain('t-2');
        // الراوترانِ لم يطابقْ واحدٌ منهُما اسمَهُ: البرجُ يبقى لأنَ الطلبَ فيهِ،
        // وأولادُهُ تُحذَفُ لأنَ الفلترَ لم يطلبْهُمْ — لا لأنَ الرسمَ عجزَ عنهُم.
        expect(ids).not.toContain('r-11');
        expect(ids).not.toContain('r-12');
        expect(ids).not.toContain('a-21');
    });

    it('يفلترُ بالعنوانِ كما بالاسمِ: 10.20.12 يُخرجُ راوترَهُ وحدَهُ ويُوسِمُهُ مطابقًا', () => {
        const r = rows({ towers: [tower(1), tower(2)], routers: [router(11, 1), router(12, 2)] });
        const { nodes, counts } = buildTopology(r, defaultFilters({ search: '10.20.12' }));
        const hitNode = nodes.find((n) => n.id === 'r-12');

        expect(counts.routers).toBe(1);
        expect(hitNode).toBeTruthy();
        expect((hitNode!.data as StationData).hit).toBe(true);
        expect(nodes.find((n) => n.id === 'r-11')).toBeFalsy();
    });

    it('يفصلُ فلترُ الحالةِ الحيَّ عن المنقطعِ عمّا لم يُقَسْ', () => {
        const r = rows({
            towers: [tower(1)],
            routers: [router(11, 1, { status: 'Online' }), router(12, 1, { status: 'Offline' }),
                router(13, 1, { status: 'Unknown' })],
        });
        const ids = (f: ReturnType<typeof defaultFilters>) => buildTopology(r, f).nodes.map((n) => n.id);

        expect(buildTopology(r, defaultFilters({ status: 'problem' })).counts.routers).toBe(1);
        expect(ids(defaultFilters({ status: 'problem' }))).toContain('r-12');
        expect(ids(defaultFilters({ status: 'problem' }))).not.toContain('r-11');
        expect(ids(defaultFilters({ status: 'problem' }))).not.toContain('r-13');

        const unknown = ids(defaultFilters({ status: 'unknown' }));
        expect(unknown).toEqual(expect.arrayContaining(['t-1', 'r-13']));
    });

    it('يُجمّعُ كلَّ برجٍ في إطارٍ واحدٍ: لا خطَّ يعبرُ من أبٍ إلى ولدٍ في نطاقٍ آخرَ', () => {
        const dp: DpRow = { id: 5, name: 'مركزُ المرجِ', region: 'ريف دمشق', boxCount: 4, clientCount: 30, towerSiteId: 1 };
        const r = rows({
            towers: [tower(1), tower(2)],
            routers: [router(11, 1), router(12, 2), router(90, null)],
            aps: [ap(21, 2)],
            dps: [dp],
        });
        const { nodes, edges, counts } = buildTopology(r, defaultFilters());
        const parent = new Map(nodes.map((n) => [n.id, n.parentNode]));
        const ids = nodes.map((n) => n.id);

        expect(parent.get('r-11')).toBe('band-1');
        expect(parent.get('r-12')).toBe('band-2');
        expect(parent.get('a-21')).toBe('band-2');
        // اليتيمُ لا يُترَكُ بلا مكانٍ ولا يختفي: نطاقٌ مسمّىٌّ يستقبلُهُ.
        expect(parent.get('r-90')).toBe('band-unfiled');
        expect(counts.bands).toBe(3);
        edges.forEach((e) => {
            expect(parent.get(e.source!)).toBe(parent.get(e.target!));
        });
        // نقاطُ التوزيعِ عددٌ في إطارِ برجِها لا عقدةٌ بلا والدٍ في الرقعةِ.
        expect(ids).not.toContain('d-5');
        expect((nodes.find((n) => n.id === 'band-1')!.data as BandData).chips).toContain('1 نقاط توزيع');
    });

    it('يبقي بحثُ المشتركِ نقطةَ وصولِهِ أباً مرسوماً، ويخفي بالسقفِ بعددٍ مسمّىً', () => {
        const r = rows({
            towers: [tower(1, { name: 'برجُ المرجِ' })],
            aps: [ap(21, 1, { name: 'نقطةُ مركزِ المرجِ' })],
            cpes: Array.from({ length: 5 }, (_, i) =>
                cpe(31 + i, 21, i === 4 ? { clientUsername: null, clientName: 'أهالي بيروت' } : {})),
        });
        const found = buildTopology(r, defaultFilters({ layers: ALL_LAYERS, search: 'بيروت' }));
        const ids = found.nodes.map((n) => n.id);

        expect(found.counts.cpes).toBe(1);
        expect(ids).toEqual(expect.arrayContaining(['a-21', 'c-35']));
        expect((found.nodes.find((n) => n.id === 'c-35')!.data as StationData).hit).toBe(true);

        const capped = buildTopology(r, defaultFilters({ layers: ALL_LAYERS, cpeCap: 2 }));
        expect(capped.counts.cpes).toBe(2);
        // المخفيُّ عددٌ يُعلَنُ على الشاشةِ، لا فراغٌ يفسّرُهُ الناظرُ «لا يوجد».
        expect(capped.counts.hiddenCpes).toBe(3);
    });

    it('لا خطَّ PTP قبلَ أن يطلبَهُ أحدٌ، وما لا برجَ لهُ يُعلَنُ بعدَ الطلبِ', () => {
        const links: PtpRow[] = [
            { id: 1, name: 'المرج ← عربينَ', fromTowerId: 1, toTowerId: 2, status: 'Online', band: '60 GHz' },
            { id: 2, name: 'إلى برجٍ غيرِ مرسومٍ', fromTowerId: 1, toTowerId: 77, status: 'Offline' },
        ];
        const r = rows({ towers: [tower(1), tower(2)], aps: [ap(21, 1)], links });

        expect(buildTopology(r, defaultFilters()).edges.filter((e) => e.id.startsWith('p-'))).toHaveLength(0);

        const on = buildTopology(r, defaultFilters({ layers: { ...ALL_LAYERS, cpes: false } }));
        expect(on.counts.links).toBe(1);
        expect(on.counts.linksOffMap).toBe(1);
        expect(String(on.edges.find((e) => e.id === 'p-1')!.label)).toContain('60 GHz');
    });

    it('فلترُ المنطقةِ والبرجِ يحصرُ النطاقاتِ ولا يتركُ يتيماً بلا صاحبٍ', () => {
        const r = rows({
            towers: [tower(1, { region: 'ريف دمشق' }), tower(2, { region: 'درعا' })],
            routers: [router(90, null)],
        });
        const onlyDaraa = buildTopology(r, defaultFilters({ region: 'درعا' }));
        expect(onlyDaraa.counts.towers).toBe(1);
        // اليتامى لا أبراجَ لهُم ولا منطقةَ: يُترَكونَ حينَ حُصِرَت المنطقةُ صراحةً.
        expect(onlyDaraa.nodes.map((n) => n.id)).not.toContain('band-unfiled');
        expect(buildTopology(r, defaultFilters({ towerId: 2 })).counts.bands).toBe(1);
    });

    it('مئةُ عقدةٍ وخمسونَ بحثاً: كلُّ بحثٍ دونَ نصفِ ثانيةٍ', () => {
        const big = rows({
            towers: Array.from({ length: 15 }, (_, i) => tower(i + 1, { region: i % 3 === 0 ? 'ريف دمشق' : 'درعا' })),
            routers: Array.from({ length: 30 }, (_, i) => router(100 + i, (i % 15) + 1)),
            aps: Array.from({ length: 60 }, (_, i) => ap(200 + i, (i % 15) + 1)),
            cpes: Array.from({ length: 480 }, (_, i) => cpe(1000 + i, 200 + (i % 60))),
            dps: Array.from({ length: 15 }, (_, i): DpRow => ({ id: 300 + i, name: `مركزُ ${i}`, towerSiteId: i + 1 })),
        });
        const base = buildTopology(big, defaultFilters({ layers: ALL_LAYERS }));
        // المعيارُ مئتا عقدةٍ، والجردُ هنا ستمئةٌ: إطارٌ لكلِّ برجٍ وبطاقاتُ أولادِهِ كلِّهِم.
        expect(base.nodes.length).toBeGreaterThan(500);
        expect(base.counts.bands).toBe(15);
        expect(base.counts.cpes).toBe(480);

        const queries = ['10.20', 'راوتر', 'نقطه', '030000', 'TW-', 'ريف', 'درعا', 'SHAM-9', '9999', 'لا شيءَ هنا'];
        let worst = 0;
        for (let round = 0; round < 5; round++) {
            queries.forEach((q) => {
                const t0 = performance.now();
                buildTopology(big, defaultFilters({ layers: ALL_LAYERS, search: q }));
                worst = Math.max(worst, performance.now() - t0);
            });
        }
        expect(worst).toBeLessThan(500);
    });
});
