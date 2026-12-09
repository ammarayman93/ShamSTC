import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Towers from './Towers';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false, hasPermission: () => false }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => auth,
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(() => Promise.resolve(true)) }));

// سطرُ اللوحةِ كما يردُّهُ /network/towers/board: الحالةُ قرارٌ والخبرانِ
// (everRead/stale) شاهداهُ — فلا تُقالَ كلمةٌ على الشاشةِ بلا شاهدٍ.
function boardRow(over: Record<string, unknown> = {}) {
    return {
        tower: { id: 5, name: 'برجُ المرجِ', code: 'TW-05', region: 'ريف دمشق', location: '', latitude: null, longitude: null, isActive: true },
        routerCount: 1, routersOnline: 0, apCount: 0, apsOnline: 0, radioCount: 0, radiosOnline: 0,
        cpeCount: 0, cpeOnline: 0, weakSignals: 0, linkCount: 0, linksDown: 0, activeSessions: 0,
        ipAssigned: 0, openTickets: 0, hasCoords: false, staleTelemetry: true, telemetryEverRead: false,
        status: 'Unknown',
        ...over,
    };
}

function mount(rows: unknown[], report?: unknown) {
    api.get.mockImplementation((url: string) => {
        if (url === '/network/towers/board') return Promise.resolve({ data: { data: rows } });
        if (url === '/network/towers/5/report' && report !== undefined) {
            return Promise.resolve({ data: { data: report } });
        }
        throw new Error(`طلب GET غير متوقع: ${url}`);
    });
    return render(
        <MemoryRouter>
            <Towers />
        </MemoryRouter>,
    );
}

describe('Towers — اللوحةُ لا تختلقُ انقطاعاً', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        auth.isAdmin = false;
    });

    it('says unread, not offline, for a tower the worker never probed', async () => {
        mount([boardRow()]);

        expect(await screen.findByText('لم تُقرأ')).toBeInTheDocument();
        expect(screen.getByText('لم يقيسها العاملُ بعدُ')).toBeInTheDocument();
        expect(screen.queryByText('منقطع')).toBeNull();
        // لا الإنجليزيةَ الخامَ ولا العربيةَ الخاطئةَ: «Offline» لم يعد يظهرُ اسماً.
        expect(screen.queryByText('Offline')).toBeNull();
    });

    it('يعرض تعذّر الوصول دون ادّعاء انقطاع الجهاز', async () => {
        mount([boardRow({ status: 'Unreachable', telemetryEverRead: true, staleTelemetry: true, routersOnline: 0 })]);

        expect(await screen.findByText('تعذّر الوصول')).toBeInTheDocument();
        expect(screen.queryByText('منقطع')).toBeNull();
        expect(screen.queryByText('Unreachable')).toBeNull();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });

    it('يفصل نجاح API عن قدم مقاييس SNMP', async () => {
        mount([boardRow({ status: 'Online', telemetryEverRead: true, staleTelemetry: true, routersOnline: 1 })]);

        expect(await screen.findByText('حيّ')).toBeInTheDocument();
        expect(screen.getByText('تلمترية قديمة')).toBeInTheDocument();
        expect(screen.queryByText('منقطع')).toBeNull();
    });

    it('يعرض غياب القياس الحديث بدلاً من إعادة حكم قديم', async () => {
        mount([boardRow({ status: 'Unknown', telemetryEverRead: true })]);

        expect(await screen.findByText('بلا قياس حديث')).toBeInTheDocument();
        expect(screen.queryByText('حيّ')).toBeNull();
        expect(screen.queryByText('منقطع')).toBeNull();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });

    it('لا يعرض الجهاز المعطّل كأنه لم يُفحص بعد', async () => {
        mount([boardRow({ status: 'Disabled' })]);

        expect(await screen.findByText('موقوف')).toBeInTheDocument();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });

    it('keeps a probed and live tower on the green word', async () => {
        mount([boardRow({ status: 'Online', telemetryEverRead: true, staleTelemetry: false, routersOnline: 1 })]);

        expect(await screen.findByText('حيّ')).toBeInTheDocument();
        expect(screen.queryByText('لم تُقرأ')).toBeNull();
    });

    it('does not blame the worker for a tower with no routers registered', async () => {
        mount([boardRow({ routerCount: 0 })]);

        expect(await screen.findByText('لم تُقرأ')).toBeInTheDocument();
        expect(screen.queryByText('لم يقيسها العاملُ بعدُ')).toBeNull();
    });

    it('لا يصف فحص API القديم أو الغائب بأنه غير متصل', async () => {
        const user = userEvent.setup();
        const row = boardRow();
        const report = {
            tower: row.tower,
            generatedAt: '2026-12-10T12:00:00',
            summary: {
                routerCount: 3, routersOnline: 0, apCount: 0, apsOnline: 0,
                radioCount: 0, radiosOnline: 0, activeSessions: 0, subscriberCount: 0,
                activeSubscriptions: 0, expiringSoon: 0, expiredSubscriptions: 0,
                linksDown: 0, linkCount: 0, openTickets: 0, monthCollected: 0,
                outstanding: 0, overdueInvoices: 0,
            },
            cpeSummary: { total: 0, online: 0, offline: 0, unknown: 0, weak: 0 },
            routers: [
                { id: 1, name: 'الأول', deviceName: 'فحص قديم', deviceOnline: null, deviceIsStale: true,
                    deviceLastCheckedAt: '2026-12-09T12:00:00', status: 'Unknown', isStale: true },
                { id: 2, name: 'الثاني', deviceName: 'بطاقة جديدة', deviceOnline: null,
                    deviceLastCheckedAt: null, status: 'Unknown', isStale: true },
                { id: 3, name: 'الثالث', deviceName: 'بطاقة معطّلة', deviceOnline: null,
                    deviceEnabled: false, status: 'Disabled', isStale: true },
            ],
            accessPoints: [], radios: [], links: [], pools: [], planMix: [], tickets: [], cpes: [],
        };
        mount([row], report);
        await user.click(await screen.findByRole('button', { name: 'تقرير 360' }));

        const dialog = within(await screen.findByRole('dialog'));
        expect(await dialog.findByText('فحص قديم (بلا فحص حديث)')).toBeInTheDocument();
        expect(dialog.getByText('بطاقة جديدة (لم يُفحص)')).toBeInTheDocument();
        expect(dialog.getByText('بطاقة معطّلة (موقوف)')).toBeInTheDocument();
        expect(dialog.queryByText(/غير متصل/)).toBeNull();
        expect(dialog.getAllByText('مقاييس SNMP قديمة')).toHaveLength(3);
        expect(dialog.getByText('آخر وصول ناجح')).toBeInTheDocument();
    });

    it('يبقي التقرير ونتيجة الاكتشاف ظاهرين بعد تحديث الجرد', async () => {
        auth.isAdmin = true;
        const user = userEvent.setup();
        const row = boardRow();
        const report = {
            tower: row.tower,
            generatedAt: '2026-12-08T12:00:00Z',
            summary: {
                routerCount: 1, routersOnline: 0, apCount: 0, apsOnline: 0,
                radioCount: 1, radiosOnline: 0, activeSessions: 0, subscriberCount: 0,
                activeSubscriptions: 0, expiringSoon: 0, expiredSubscriptions: 0,
                linksDown: 0, linkCount: 0, openTickets: 0, monthCollected: 0,
                outstanding: 0, overdueInvoices: 0,
            },
            cpeSummary: { total: 0, online: 0, offline: 0, unknown: 0, weak: 0 },
            routers: [{ id: 99, deviceId: 17, name: 'سيرفر البرج', status: 'Unknown', isStale: true }],
            radios: [{ id: 30, name: 'راديو مكتشف', vendor: 'MikroTik', role: 'Unknown', kind: 'Unknown', status: 'NeedsConfig' }],
            accessPoints: [], links: [], pools: [], planMix: [], tickets: [], cpes: [],
        };
        api.post.mockResolvedValue({ data: { data: {}, message: 'اكتملت قراءة جرد البرج' } });
        mount([row], report);
        await user.click(await screen.findByRole('button', { name: 'تقرير 360' }));
        const reportDialog = await screen.findByRole('dialog');
        await user.click(await within(reportDialog).findByRole('button', { name: 'قراءة التجهيزات' }));

        expect(api.post).toHaveBeenCalledWith('/mikrotik-devices/17/scan-tower', {}, { timeout: 120000 });
        expect(api.post).toHaveBeenCalledTimes(1);
        expect(await within(reportDialog).findByText('اكتملت قراءة جرد البرج')).toBeInTheDocument();
        expect(screen.getByRole('dialog')).toBe(reportDialog);
        expect(within(reportDialog).getByText('يلزم إعداد الوصول')).toBeInTheDocument();
        expect(api.get.mock.calls.filter(([url]) => url === '/network/towers/board')).toHaveLength(2);
        expect(api.get.mock.calls.filter(([url]) => url === '/network/towers/5/report')).toHaveLength(2);
    });

    it('يفتح تقرير 360 للبرج المختار ويعرض بياناته داخل النافذة', async () => {
        const user = userEvent.setup();
        const row = boardRow({ routerCount: 0 });
        // التقرير مصطنع، والنافذة والأيقونات حقيقية؛ لا اتصال بخادم أو جهاز.
        const report = {
            tower: row.tower,
            generatedAt: '2026-01-01T12:00:00Z',
            summary: {
                routerCount: 0, routersOnline: 0, apCount: 0, apsOnline: 0,
                radioCount: 0, radiosOnline: 0, activeSessions: 0, subscriberCount: 0,
                activeSubscriptions: 0, expiringSoon: 0, expiredSubscriptions: 0,
                linksDown: 0, linkCount: 0, openTickets: 0, monthCollected: 0,
                outstanding: 0, overdueInvoices: 0,
            },
            cpeSummary: { total: 0, online: 0, offline: 0, unknown: 0, weak: 0 },
            routers: [], accessPoints: [], radios: [], links: [], pools: [],
            planMix: [], tickets: [], cpes: [],
        };
        mount([row], report);

        const openReport = await screen.findByRole('button', { name: 'تقرير 360' });
        expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
        expect(api.get).not.toHaveBeenCalledWith('/network/towers/5/report');
        await user.click(openReport);

        const dialog = within(await screen.findByRole('dialog'));
        expect(await dialog.findByRole('heading', { name: row.tower.name })).toBeInTheDocument();
        expect(dialog.getByText('لا راوترات مسجّلة على هذا البرج')).toBeInTheDocument();
        expect(dialog.getByText('لا نقاط وصول على هذا البرج')).toBeInTheDocument();
        expect(dialog.getByText('لا نطاقات IP منسوبة لهذا البرج')).toBeInTheDocument();
        expect(dialog.getByRole('button', { name: 'التحكم بالراديو' })).toBeEnabled();
        expect(dialog.queryByRole('alert')).not.toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/network/towers/5/report');
        expect(api.get).toHaveBeenCalledTimes(2);
    });
});
