import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import TowerMap from './TowerMap';
import { HEALTH_COLORS } from '../theme/charts';

const api = vi.hoisted(() => ({ get: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: true, hasPermission: () => true, hasAnyPermission: () => true }),
}));
vi.mock('../services/idlePoll', () => ({ startIdlePoll: () => () => undefined }));

const bounds = { minLat: 33.4, maxLat: 33.6, minLng: 36.3, maxLng: 36.5 };

const tower = (id: number, name: string, lat: number, lng: number, extra: any = {}) => ({
    id, name, code: `TW-${id}`, region: 'ريف دمشق', lat, lng, isActive: true,
    health: 'up', routers: [], accessPoints: 0, linkCount: 0,
    onlineSessions: 0, onlineUsers: 0, bytes24h: '0 B', ...extra,
});

const twoTowers = [
    tower(1, 'برجُ عربينَ', 33.4, 36.3, {
        onlineSessions: 120, accessPoints: 4,
        routers: [{ id: 11, name: 'راوترُ عربينَ', status: 'Online', managementIp: '10.200.0.3', cpu: 20, memory: 40 }],
    }),
    tower(2, 'برجُ الزبدانيِ', 33.6, 36.5, {
        onlineSessions: 0, health: 'down', accessPoints: 2,
        routers: [{ id: 12, name: 'راوترُ الزبدانيِ', status: 'Offline', managementIp: '10.200.0.5' }],
    }),
];

const link = { id: 1, name: 'عربينَ ← الزبدانيِ', fromTowerId: 1, toTowerId: 2, health: 'up', utilizationPercent: 42, isBackup: false };

function mount(map: any = { towers: twoTowers, links: [link] }) {
    api.get.mockResolvedValue({
        data: {
            data: {
                generatedAt: '2026-12-23T12:00:00',
                towers: map.towers,
                unlocated: map.unlocated ?? [],
                links: map.links ?? [],
                bounds: map.bounds === undefined ? bounds : map.bounds,
                stats: map.stats ?? {
                    towers: map.towers.length, located: map.towers.length, unlocated: (map.unlocated ?? []).length,
                    routers: 2, onlineRouters: 1, accessPoints: 6, links: (map.links ?? []).length, downLinks: 0, onlineSessions: 120,
                },
                note: map.note ?? null,
            },
        },
    });
    return render(<MemoryRouter><TowerMap /></MemoryRouter>);
}

/** لا «NaN» ينجو: سمةٌ واحدةٌ فاسدةٌ تُسقطُ الرقعةَ كلَّها في وجهِ الراصدِ وقتَ العطلِ. */
function badAttrs(container: HTMLElement) {
    const bad: string[] = [];
    for (const el of Array.from(container.querySelectorAll('svg *'))) {
        for (const attr of Array.from(el.attributes)) {
            if (/NaN|Infinity|undefined/.test(attr.value)) bad.push(`${el.tagName}[${attr.name}]=${attr.value}`);
        }
    }
    return bad;
}

const NODES = '[data-node="tower"], [data-node="router"], [data-node="ap"], [data-node="link"]';

describe('TowerMap — الخريطةُ صفحةٌ مستقلّةٌ تُقرَّبُ وتُحرَّكُ', () => {
    beforeEach(() => {
        api.get.mockReset();
    });

    it('الإسقاطُ: شرقٌ يمينٌ وشمالٌ أعلى، واللونُ من السمةِ لا من النصِ', async () => {
        const { container } = mount();
        const svg = await screen.findByTestId('map-svg');
        const dots = [...svg.querySelectorAll('[data-node="tower"]')] as SVGCircleElement[];
        expect(dots).toHaveLength(2);
        const pts = dots.map((d) => ({ x: +d.getAttribute('cx')!, y: +d.getAttribute('cy')! }));
        // عربينَ أدنى جنوباً وغرباً من الزبدانيِ: فيزيائياً اليسارُ والأسفلُ معاً
        expect(pts[0].x).toBeLessThan(pts[1].x);
        expect(pts[0].y).toBeGreaterThan(pts[1].y);
        expect(dots[1].getAttribute('fill')).toBe(HEALTH_COLORS.down);
        expect(badAttrs(container)).toEqual([]);
    });

    it('نطاقٌ منعدمٌ: برجٌ واحدٌ بإحداثياتٍ لا يقسمُ على صفرٍ ولا يتركُ NaN', async () => {
        mount({ towers: [tower(7, 'برجُ الوحدةِ', 33.5, 36.4)], bounds: { minLat: 33.5, maxLat: 33.5, minLng: 36.4, maxLng: 36.4, spread: true } });
        const svg = await screen.findByTestId('map-svg');
        const dot = svg.querySelector('[data-node="tower"]') as SVGCircleElement;
        expect(Number.isFinite(+dot.getAttribute('cx')!)).toBe(true);
        expect(Number.isFinite(+dot.getAttribute('cy')!)).toBe(true);
        expect(screen.getByText(/برجٌ واحدٌ فقط بإحداثياتٍ/)).toBeInTheDocument();
    });

    it('التكبيرُ محبوسٌ بينَ 1 و14، وإعادةُ الإطارِ تعودُ بالرقعةِ كاملةً', async () => {
        const { container } = mount();
        const svg = await screen.findByTestId('map-svg');
        expect(svg.getAttribute('viewBox')).toBe('0 0 1000 620');

        await userEvent.click(screen.getByLabelText('تقريب'));
        const zoomed = svg.getAttribute('viewBox')!.split(' ').map(Number);
        expect(zoomed[2]).toBeLessThan(1000);
        expect(within(screen.getByTestId('map-root')).getByText('×1.5')).toBeInTheDocument();

        for (let i = 0; i < 12; i += 1) {
            const btn = screen.getByLabelText('تقريب') as HTMLButtonElement;
            if (btn.disabled) break;
            await userEvent.click(btn);
        }
        const maxed = svg.getAttribute('viewBox')!.split(' ').map(Number);
        expect(maxed[2]).toBeCloseTo(1000 / 14, 1);
        expect(screen.getByLabelText('تقريب')).toBeDisabled();

        await userEvent.click(screen.getByLabelText('إعادةُ الإطار'));
        expect(svg.getAttribute('viewBox')).toBe('0 0 1000 620');
        expect(screen.getByLabelText('تبعيد')).toBeDisabled();
        expect(badAttrs(container)).toEqual([]);
    });

    it('وسائطُ الحالاتِ، واليتيمةُ تُعلَّقُ، والبرجُ بلا إحداثياتٍ يُنتظرُ لا يُخفى', async () => {
        const { container } = mount({
            towers: twoTowers,
            links: [link, { ...link, id: 2, name: 'عربينَ ← مجهولَ', fromTowerId: 1, toTowerId: 99 }],
            unlocated: [{ id: 99, name: 'برجُ جرمديَ', health: 'empty', routers: 1, onlineSessions: 0 }],
        });
        const svg = await screen.findByTestId('map-svg');
        for (const label of ['حية', 'ساقطة', 'مُشبعة', 'متدهورة', 'بلا تلمترية', 'بلا راوترات']) {
            expect(screen.getAllByText(label).length).toBeGreaterThan(0);
        }
        expect(svg.querySelectorAll('[data-node="link"]')).toHaveLength(1);
        expect(svg.textContent).toContain('وصلةٌ بينَ أبراجٍ بلا إحداثياتٍ');
        expect(screen.getByText('برجُ جرمديَ')).toBeInTheDocument();
        expect(badAttrs(container)).toEqual([]);
    });

    it('مقياسُ الأسطولِ: 15 برجاً و30 راوتراً و60 نقطةِ وصولٍ و480 جلسةً — مئةُ عقدةٍ بلا NaN', async () => {
        const towers = Array.from({ length: 15 }, (_, i) => tower(
            i + 1,
            `برجُ ${i + 1}`,
            33 + (i % 5) * 0.05,
            36 + Math.floor(i / 5) * 0.07,
            {
                onlineSessions: 32,
                onlineUsers: 28,
                accessPoints: 4,
                linkCount: 2,
                health: ['up', 'degraded', 'stale'][i % 3],
                routers: [
                    { id: 100 + i * 2, name: `راوترُ ${i}أ`, status: 'Online', managementIp: `10.200.${i}.3`, cpu: 10 + i, memory: 30 + i },
                    { id: 100 + i * 2 + 1, name: `راوترُ ${i}ب`, status: i % 4 === 0 ? 'Offline' : 'Online', managementIp: `10.200.${i}.4` },
                ],
            },
        ));
        const links = Array.from({ length: 14 }, (_, i) => ({
            id: i + 1, name: `وصلةُ ${i}`, fromTowerId: i + 1, toTowerId: i + 2,
            health: i % 5 === 0 ? 'down' : 'up', utilizationPercent: 20 + i, isBackup: i % 3 === 0,
        }));
        const { container } = mount({
            towers, links, bounds: { minLat: 33, maxLat: 33.2, minLng: 36, maxLng: 36.14 },
            stats: { towers: 15, located: 15, unlocated: 0, routers: 30, onlineRouters: 26, accessPoints: 60, links: 14, downLinks: 3, onlineSessions: 480 },
        });
        const svg = await screen.findByTestId('map-svg');

        expect(svg.querySelectorAll('[data-node="tower"]')).toHaveLength(15);
        expect(svg.querySelectorAll('[data-node="router"]')).toHaveLength(30);
        expect(svg.querySelectorAll('[data-node="ap"]')).toHaveLength(60);
        expect(svg.querySelectorAll(NODES)).toHaveLength(15 + 30 + 60 + 14);
        expect(svg.querySelectorAll(NODES).length).toBeGreaterThanOrEqual(100);
        expect(screen.getAllByText('480 جلسة حيّة')).toHaveLength(1);
        expect(badAttrs(container)).toEqual([]);
        // الطلبُ مرةً واحدةً عندَ الفتحِ: لا استدعاءٌ كلَّ إطارٍ ولا مفتاحٌ يتغيّرُ
        expect(api.get).toHaveBeenCalledTimes(1);
        expect(api.get).toHaveBeenCalledWith('/network/map');
    });
});
