import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Analytics from './Analytics';

const api = vi.hoisted(() => ({ get: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false, permissions: [] as string[] }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        isAdmin: auth.isAdmin,
        hasPermission: (code: string) => auth.permissions.includes(code),
    }),
}));

const DAILY = {
    grain: 'day',
    // المجموعُ هنا عمدةٌ لا تُشتقُّ من المقاطعِ: ثلاثةُ ميغابايتٍ مقابلَ ألفِ بايتٍ من الأسطرِ.
    // لو جمعتِ الصفحةُ الأسطَرَ لنفسِها لظهرَ غيرُ ما في الردِّ، والاختبارُ يمسكُها.
    buckets: [
        { at: '2026-10-01T00:00:00Z', bytesIn: 500, bytesOut: 500, onlineSeconds: 3600, sessions: 4, clients: 3 },
        { at: '2026-10-02T00:00:00Z', bytesIn: 0, bytesOut: 0, onlineSeconds: 0, sessions: 0, clients: 0 },
    ],
    totals: { bytes: 3145728, onlineSeconds: 7200, sessions: 8, distinctClients: 5, avgMbps: 1.5 },
    distribution: { bytesP50: 1500, bytesP95: 9000, bytesP99: 12000, meanAbsDeviation: 300, peakAt: '2026-10-01T05:00:00Z', peakBytes: 4000 },
    scope: { unrestricted: true, branches: [] },
};

const CHURN_SCORES = {
    status: 'ok',
    asOf: '2026-11-01T00:00:00Z',
    bands: { scored: 12, unscored: 3, high: 4, watch: 5, ok: 3 },
    scores: [
        {
            clientId: 7, probability: 0.82, risk: 'high', silentDays: 21,
            lastActiveAt: '2026-10-01T00:00:00Z',
            reasons: [{ feature: 'daysSinceLast', contribution: 1.2 }],
        },
    ],
};

const CHURN_MODEL = {
    metrics: {
        train: { n: 100, baseRate: 0.1, accuracy: 0.9, precision: 0.7, recall: 0.6, f1: 0.65, auc: 0.83, brier: 0.08 },
        test: { n: 50, baseRate: 0.12, accuracy: 0.88, precision: 0.66, recall: 0.55, f1: 0.6, auc: 0.79, brier: 0.09 },
    },
    reference: { daysSinceLastAlone: { n: 50, auc: 0.71 } },
    model: { weights: [{ name: 'daysSinceLast', coefficient: 1.23 }] },
    split: { temporal: true, trainFrom: '2026-05-01T00:00:00Z', trainTo: '2026-10-01T00:00:00Z', testFrom: '2026-10-01T00:00:00Z', testTo: '2026-11-01T00:00:00Z' },
    warnings: ['نموذجٌ واحدٌ لا يُقالُ لهُ يقينٌ'],
};

/**
 * كلُّ رحلةٍ تُجابُ من هنا: لا مسارٌ في الاختبارِ يقرأُ الشبكةَ حقّاً.
 * والموهومُ يحملُ غلافَ الجسرِ كما يحملُهُ الردُّ الحيّ — «available» ثمَّ «data» ثمَّ
 * «meta»: اختبارٌ يموّهُ الغلافَ يتركُ الشاشةَ تقرأُ صفحَتَهُ ولا يمسكُ خطأً واحداً
 * في اللوحةِ كلِّها، وهوَ وجهُ «معطّلة» الذي رآهُ صاحبُ الشاشةِ.
 */
function routes(map: Record<string, { data?: unknown; reject?: unknown; headers?: Record<string, string> }>) {
    api.get.mockImplementation((url: string) => {
        const hit = map[url];
        if (!hit) throw new Error(`unexpected GET ${url}`);
        if (hit.reject !== undefined) return Promise.reject(hit.reject);
        const body = url.startsWith('/analytics/service')
            ? { available: true, unrestricted: true, branches: [], data: hit.data, meta: { readOnly: true } }
            : hit.data;
        return Promise.resolve({ data: { data: body }, headers: hit.headers ?? {} });
    });
}

function renderPage() {
    return render(
        <MemoryRouter>
            <Analytics />
        </MemoryRouter>,
    );
}

describe('Analytics', () => {
    /** ما تراه الشاشةُ اسماً للملفِ لا ما يقصدُهُ المتصفّحُ: الاسمُ يُلتقَطُ من الرابطِ. */
    let downloads: string[];

    beforeEach(() => {
        auth.isAdmin = false;
        auth.permissions = ['analytics.view'];
        downloads = [];
        vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
            downloads.push(this.download);
        });
        URL.createObjectURL = vi.fn(() => 'blob:sham-analytics') as never;
        URL.revokeObjectURL = vi.fn() as never;
    });

    it('does not ask the bridge for anything without analytics.view', async () => {
        auth.permissions = [];
        renderPage();

        expect(await screen.findByText(/تحتاجُ صلاحيةَ/)).toBeInTheDocument();
        expect(api.get).not.toHaveBeenCalled();
    });

    it('shows the totals the sidecar computed, not a sum taken from the rows', async () => {
        routes({
            '/branches/options': { data: [{ id: 1, name: 'مركزٌ واحدٌ' }] },
            '/analytics/service/daily': { data: DAILY },
        });
        renderPage();

        const card = await screen.findByText('إجماليُ الاستهلاكِ');
        expect(card.closest('.MuiPaper-root')).toHaveTextContent('MB');
        expect(card.closest('.MuiPaper-root')).toHaveTextContent('على كلِّ البطاقاتِ في النطاقِ');
        expect(screen.getByText('الوسيطُ (P50)')).toBeInTheDocument();

        // مركزٌ واحدٌ في القائمةِ لا يُنشئُ منتقياً: خيارٌ وحيدٌ زينةٌ تُضيّعُ سطرَ الشاشةِ.
        expect(screen.queryByText('كلُّ المراكزِ في نطاقِي')).not.toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/analytics/service/daily',
            { params: { days: 30, branchId: undefined, clientId: undefined } });
    });

    it('names the daily hours grain when the hourly chip is picked', async () => {
        const user = userEvent.setup();
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
            '/analytics/service/hourly': { data: { ...DAILY, grain: 'hour' } },
        });
        renderPage();

        await user.click(await screen.findByText('ساعيّ'));
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/analytics/service/hourly',
            expect.objectContaining({ params: expect.objectContaining({ branchId: undefined }) })));
    });

    it('keeps the Arabic bridge reason for a dead sidecar instead of an empty screen', async () => {
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { reject: { response: { status: 503, data: {
                message: 'مطفوءةٌ بإعدادِ المالكِ لا بعطلٍ: Analytics:Service:Enabled=false (البيئة: ANALYTICS_SERVICE_ENABLED).',
            } } } },
        });
        renderPage();

        expect(await screen.findByText(/Analytics:Service:Enabled=false/)).toBeInTheDocument();
        expect(screen.getByText(/ANALYTICS_SERVICE_ENABLED/)).toBeInTheDocument();
        expect(screen.queryByText(/صفرُ مقاطعَ/)).not.toBeInTheDocument();
    });

    it('says a quiet window is quiet, and a truncated one is cut', async () => {
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: { ...DAILY, buckets: [], truncated: true } },
        });
        renderPage();

        expect(await screen.findByText(/قطعتِ الخدمةُ القراءةَ عندَ حدِّ الأسطرِ/)).toBeInTheDocument();
        expect(screen.getByText(/صفرُ مقاطعَ في هذه النافذةِ/)).toBeInTheDocument();
    });

    it('translates churn features and reads scores with the model in one breath', async () => {
        const user = userEvent.setup();
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
            '/analytics/service/churn/scores': { data: CHURN_SCORES },
            '/analytics/service/churn/model': { data: CHURN_MODEL },
        });
        renderPage();

        await user.click(await screen.findByRole('tab', { name: 'انقطاعُ الاشتراك' }));

        expect(await screen.findByText('نموذجٌ واحدٌ لا يُقالُ لهُ يقينٌ')).toBeInTheDocument();
        expect(screen.getAllByText('مرتفعٌ').length).toBeGreaterThan(0);
        // «أيامٌ منذُ آخرِ نشاطٍ (١٫٢)» سطرٌ واحدٌ: الوسمُ كاملٌ ثمَّ مساهمتُهُ في الدرجةِ.
        expect(screen.getByText(/أيامٌ منذُ آخرِ نشاط/)).toBeInTheDocument();
        // سمةٌ خامٌ على شاشةٍ عربيةٍ تعني أنَّ أحداً لم يقرأِ النموذجَ قبلَ العرضِ.
        expect(screen.queryByText(/daysSinceLast/)).not.toBeInTheDocument();
        expect(screen.queryByText(/silentDays|activityTrend|bytesPerActiveDay/)).not.toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/analytics/service/churn/model', expect.anything());
    });

    it('asks for the same window it is showing and downloads the workbook', async () => {
        const user = userEvent.setup();
        auth.permissions = ['analytics.view', 'analytics.export'];
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
            '/analytics/service/export': { data: new Uint8Array([80, 75, 3, 4]) },
        });
        renderPage();

        const button = await screen.findByRole('button', { name: /تصديرُ Excel/ });
        await waitFor(() => expect(button).toBeEnabled());
        await user.click(button);

        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/analytics/service/export',
            { params: { kind: 'daily', branchId: undefined, clientId: undefined, days: 30 }, responseType: 'blob' }));
        expect(URL.createObjectURL).toHaveBeenCalled();
        expect(HTMLAnchorElement.prototype.click).toHaveBeenCalled();
        // رأسُ الردِّ هنا غائبٌ (الرحلةُ مموَّهةٌ)، فالصفحةُ تبني اسماً بساعةٍ لا اسمًاً
        // ثابتاً: ملفَّانِ في يومٍ واحدٍ لا يطمسُ أحدُهما الآخرَ ولا يُقرأُ الثاني دليلاً.
        expect(downloads[0]).toMatch(/^sham-analytics-daily-\d{12}\.xlsx$/);
    });

    it('keeps the name the bridge signed into the file when it can read it', async () => {
        const user = userEvent.setup();
        auth.permissions = ['analytics.view', 'analytics.export'];
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
            '/analytics/service/export': {
                data: new Uint8Array([80, 75, 3, 4]),
                headers: { 'content-disposition': 'attachment; filename="sham-analytics-daily-202612020315.xlsx"' },
            },
        });
        renderPage();

        const button = await screen.findByRole('button', { name: /تصديرُ Excel/ });
        await waitFor(() => expect(button).toBeEnabled());
        await user.click(button);

        // الاثنانِ في يدٍ واحدةٍ: الاسمُ الذي بناهُ الخادمُ هو الذي يراه الحاملُ.
        expect(downloads).toEqual(['sham-analytics-daily-202612020315.xlsx']);
    });

    it('reads the Arabic refusal hidden in a blob body', async () => {
        const user = userEvent.setup();
        auth.permissions = ['analytics.view', 'analytics.export'];
        api.get.mockImplementation((url: string) => {
            if (url === '/analytics/service/export') {
                return Promise.reject({
                    response: { status: 502, data: new Blob([JSON.stringify({ message: 'لم تسقطْ بطاقةٌ في النطاقِ' })]) },
                });
            }
            return Promise.resolve({ data: { data: [] } });
        });
        renderPage();

        const button = await screen.findByRole('button', { name: /تصديرُ Excel/ });
        await waitFor(() => expect(button).toBeEnabled());
        await user.click(button);
        expect(await screen.findByText('لم تسقطْ بطاقةٌ في النطاقِ')).toBeInTheDocument();
    });

    it('hides the export button from a reader who may only look', async () => {
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
        });
        renderPage();

        await screen.findByText('إجماليُ الاستهلاكِ');
        expect(screen.queryByRole('button', { name: /تصديرُ Excel/ })).not.toBeInTheDocument();
    });

    it('reads the health the sidecar answers, field by field', async () => {
        const user = userEvent.setup();
        routes({
            '/branches/options': { data: [] },
            '/analytics/service/daily': { data: DAILY },
            '/analytics/service': {
                data: {
                    service: 'shamstc-analytics',
                    version: '1.4.0',
                    readOnly: true,
                    uptimeSeconds: 900,
                    warnings: [],
                    db: {
                        reachable: true,
                        serverVersion: '8.0.42',
                        UsageHourly: { rows: 120, firstAt: '2026-11-01 00:00:00', lastAt: '2026-12-01 05:00:00' },
                        UsageDaily: { rows: 0, error: 'الجدولُ غيرُ جاهزٍ عندَ الخدمةِ' },
                    },
                },
            },
        });
        renderPage();

        await user.click(await screen.findByRole('tab', { name: 'الخدمة' }));

        // «reachable» يسكنُ تحتَ db: لوحةٌ تسألُ عنهُ في الأعلى تقولُ «لا» لخدمةٍ حيّةٍ،
        // وعمرُ البياناتِ آخرُ سطرٍ في التلخيصِ لا عدّادٌ لا يردُ في الردِّ أصلاً.
        expect(await screen.findByText('إصدارُ القاعدةِ')).toBeInTheDocument();
        expect(screen.getByText('8.0.42')).toBeInTheDocument();
        expect(screen.getAllByText('نعم').length).toBeGreaterThan(0);
        expect(screen.getByText('الجدولُ غيرُ جاهزٍ عندَ الخدمةِ')).toBeInTheDocument();
    });
});
