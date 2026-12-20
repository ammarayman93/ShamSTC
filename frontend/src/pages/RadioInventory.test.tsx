import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioDevices from './RadioDevices';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

const towers = [{ id: 3, name: 'برج المزة' }];
const transmitters = [{ id: 2, name: 'مرسِل المزة', managementIp: '10.5.4.1', role: 'Transmitter' }];
const meta = {
    vendors: ['MikroTik', 'Ubiquiti'],
    models: ['LHG 5', 'NetMetal'],
    statuses: ['Unknown', 'Online'],
    kinds: ['PtP', 'Sector'],
    roles: ['Transmitter', 'Receiver', 'Unknown'],
    lifecycles: ['Approved', 'Pending', 'Rejected'],
};

function renderPage() {
    return render(
        <MemoryRouter initialEntries={['/radios']}>
            <RadioDevices />
        </MemoryRouter>,
    );
}

// كلُّ جولةِ تصفيةٍ تحملُ وريّاً يُبطَلُ عندَ الذي يليها، فوصفُ الرحلةٍ صارَ
// { params, signal }: الحارسُ يقيسُ ما طُلبَ من الجدولِ لا شكلَ الوصفِ كلَّه.
function radioParams(cfg: any) {
    return expect.objectContaining({ params: expect.objectContaining(cfg) });
}

function mockApi(radios: any[] = [], detail: any = null) {
    api.get.mockImplementation((url: string, config?: any) => {
        if (url === '/radios') {
            if (config?.params?.category === 'transmitters') {
                return Promise.resolve({ data: { success: true, data: transmitters } });
            }
            return Promise.resolve({ data: { success: true, data: radios } });
        }
        if (url === '/radios/meta') return Promise.resolve({ data: { success: true, data: meta } });
        if (url === '/radios/gate') return Promise.resolve({ data: { success: true, data: { controlEnabled: false, reason: '' } } });
        if (url === '/network/towers') return Promise.resolve({ data: { success: true, data: towers } });
        if (url === '/clients/options') return Promise.resolve({ data: { success: true, data: [] } });
        if (url === '/radios/templates') return Promise.resolve({ data: { success: true, data: [] } });
        if (detail && url.startsWith('/radios/') && url.endsWith('/detail')) {
            return Promise.resolve({ data: { success: true, data: detail } });
        }
        return Promise.resolve({ data: { success: true, data: [] } });
    });
}

describe('RadioDevices — التصنيف والمرشحات وتفاصيل الجهاز', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        mockApi();
        api.post.mockResolvedValue({ data: { success: true, data: {} } });
    });

    it('shows the four inventory tabs and asks the server for the chosen category', async () => {
        const user = userEvent.setup();
        renderPage();
        await screen.findByText(/لا أجهزة مطابقة/);

        expect(screen.getByRole('button', { name: 'كل الأجهزة' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'PTP' })).toBeInTheDocument();

        await user.click(screen.getByRole('button', { name: 'المستقبِلات' }));
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/radios',
            radioParams({ category: 'receivers' })));

        await user.click(screen.getByRole('button', { name: 'المرسِلات' }));
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/radios',
            radioParams({ category: 'transmitters' })));

        await user.click(screen.getByRole('button', { name: 'PTP' }));
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/radios',
            radioParams({ category: 'ptp' })));

        await user.click(screen.getByRole('button', { name: 'كل الأجهزة' }));
        await waitFor(() => {
            const calls = api.get.mock.calls.filter(([url, cfg]: any[]) => url === '/radios' && cfg?.params);
            const last = calls[calls.length - 1][1].params;
            expect(last.category).toBeUndefined();
        });
    });

    it('sends tower, vendor, model, lifecycle and IP range to the server', async () => {
        const user = userEvent.setup();
        renderPage();
        await screen.findByText(/لا أجهزة مطابقة/);

        await user.click(screen.getByLabelText('البرج'));
        await user.click(await screen.findByRole('option', { name: 'برج المزة' }));

        await user.click(screen.getByLabelText('الشركة'));
        await user.click(await screen.findByRole('option', { name: 'Ubiquiti' }));

        await user.click(screen.getByLabelText('الموديل'));
        await user.click(await screen.findByRole('option', { name: 'LHG 5' }));

        await user.click(screen.getByLabelText('الاعتماد'));
        await user.click(await screen.findByRole('option', { name: 'قيد المراجعة' }));

        await user.type(screen.getByLabelText('نطاق IP'), '10.5.0.0/24');

        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/radios',
            radioParams({
                towerId: 3,
                vendor: 'Ubiquiti',
                model: 'LHG 5',
                lifecycle: 'Pending',
                ipRange: '10.5.0.0/24',
            })));
    });

    it('shows answers the box gave on an earlier read without needing a live one', async () => {
        mockApi([{
            id: 12, name: 'مستقبِلٌ بارد', vendor: 'Ubiquiti', role: 'Receiver', kind: 'PtP',
            managementIp: '10.5.4.44', port: 443, useTls: true, username: 'admin', hasPassword: true,
            status: 'Unknown', lifecycle: 'Approved', frequencyMHz: 5745, band: '5 GHz-L',
            dialect: 'rpc', isStale: true,
        }]);

        renderPage();

        // الأعمدةُ محفوظةٌ اليومَ في الجرد: بطاقةٌ لم تُقرَأْ هذه الساعةَ ما زالت تُخبِرُ
        // بنطاقِها واللهجةِ التي أجابَت بها آخرَ مرة، لا تنتظرُ زرَّ «قراءةٍ حيّة».
        expect(await screen.findByText('5 GHz-L')).toBeInTheDocument();
        expect(screen.getByText('لهجة: rpc')).toBeInTheDocument();
    });

    it('shows the device detail with relations and review notes and never renders a password', async () => {
        const user = userEvent.setup();
        const secret = 'hidden-secret-123';
        const detail = {
            device: {
                id: 9, name: 'مستقبِل صحنايا', vendor: 'Ubiquiti', role: 'Receiver', kind: 'PtP',
                model: 'LHG 5', managementIp: '10.5.4.9', port: 443, useTls: true,
                username: 'admin', hasPassword: true, password: secret,
                status: 'Unknown', lifecycle: 'Approved', towerSiteName: 'برج صحنايا',
                parentDeviceName: 'مرسِل المزة', discoverySource: 'Manual',
                driver: 'airOS', templateName: 'airOS 8', radioName: 'ath0',
                frequencyMHz: 5745, band: '5 GHz', channelWidthMHz: 40, txPowerDbm: 24,
                radioEnabled: true, radioRunning: true, country: 'SY', dialect: 'api8',
                configReadAt: '2026-12-20T09:00:00', isStale: false,
                telemetryReadAt: '2026-12-20T09:02:00', isTelemetryStale: false,
                signalDbm: -71, noiseDbm: -92, snrDb: 21, txMbps: 30, rxMbps: 12,
                uptimeSeconds: 93600, trafficInBytes: 1048576, trafficOutBytes: 52428800,
                cpuLoadPercent: 18, memoryUsedPercent: 44, connectedClients: 0,
                availability30d: 99.4, outages30d: 2, lastUpAt: '2026-12-19T22:10:00',
                firmware: '8.7.2', firmwareBaseline: '8.7.4', firmwareDrift: true,
            },
            parent: { id: 2, name: 'مرسِل المزة', managementIp: '10.5.4.1' },
            children: [{ id: 11, name: 'مستقبِل فرعي', managementIp: '10.5.4.10' }],
            ptpLinks: [{
                linkId: 1, name: 'المزة ← صحنايا', linkRole: 'Backbone', status: 'Online', side: 'To',
                peerDeviceId: 2, peerDeviceName: 'مرسِل المزة',
                fromTowerName: 'برج المزة', toTowerName: 'برج صحنايا',
                fromLinked: true, toLinked: true,
                frequency: '5745', band: '5 GHz', channelWidth: '40 MHz', modulation: '256QAM',
                distanceKm: 4.2, capacityMbps: 80, txMbps: 30, rxMbps: 12, utilizationPercent: 52.5,
                signalDbm: -71, isBackup: false, isExternal: false, hasTelemetry: true, isStale: false,
            }],
            reviewNotes: ['مستقبِل بلا مرسِل مرتبط: العلاقة غير محدَّدة وتحتاج مراجعة يدوية'],
        };
        mockApi([{
            id: 9, name: 'مستقبِل صحنايا', vendor: 'Ubiquiti', role: 'Receiver', kind: 'PtP',
            managementIp: '10.5.4.9', port: 443, useTls: true, username: 'admin',
            hasPassword: true, status: 'Unknown', lifecycle: 'Approved', needsRelationReview: true,
            parentDeviceName: 'مرسِل المزة',
        }], detail);

        renderPage();
        await user.click(await screen.findByRole('button', { name: 'تفاصيل الجهاز' }));

        expect(await screen.findByText(/تفاصيل الجهاز: مستقبِل صحنايا/)).toBeInTheDocument();
        expect(screen.getAllByText('مرسِل المزة').length).toBeGreaterThan(0);
        expect(screen.getByText('مستقبِل فرعي (10.5.4.10)')).toBeInTheDocument();
        expect(screen.getByText('المزة ← صحنايا')).toBeInTheDocument();
        expect(screen.getByText('محفوظة مشفّرة')).toBeInTheDocument();
        expect(screen.getByText(/العلاقة غير محدَّدة وتحتاج مراجعة يدوية/)).toBeInTheDocument();
        expect(screen.queryByText(secret)).not.toBeInTheDocument();
        expect(document.body.textContent).not.toContain(secret);

        // البطاقةُ مقسّمةٌ: كلُّ قسمٍ من أقسامِ التشغيلِ الخمسةِ حاضرٌ لا قائمةٌ واحدةٌ طويلة.
        for (const section of ['الهوية', 'اللاسلكي', 'الأداء', 'الموثوقية', 'البرنامج', 'العلاقات']) {
            expect(screen.getByText(section)).toBeInTheDocument();
        }

        // ما كانَ مخفيّاً قبلَ هذه الجولة: النطاقُ والبلدُ واللهجةُ وختمُ القياسِ والتوفّرُ والانحراف.
        expect(screen.getByText('5 GHz')).toBeInTheDocument();
        expect(screen.getByText('SY')).toBeInTheDocument();
        expect(screen.getByText('api8')).toBeInTheDocument();
        expect(screen.getByText('airOS')).toBeInTheDocument();
        expect(screen.getByText('airOS 8')).toBeInTheDocument();
        // الجوابانِ مختلفان: «مُفعَّل» نيةٌ في الإعدادِ ظهرَت وحدَها، و«عاملة» حالٌ على
        // الهواءِ تُعرَضُ باسمِها، ولا شاهدَ على انقطاعٍ لم يقع.
        expect(screen.getByText('المُردِّد مفعّل')).toBeInTheDocument();
        expect(screen.getByText('واجهة الراديو عاملة')).toBeInTheDocument();
        expect(screen.getByText('عاملة')).toBeInTheDocument();
        expect(screen.queryByText(/راقدة/)).not.toBeInTheDocument();
        // النسبةُ معلَنةٌ صراحةً: «من قراءةِ هذه الساعة» لا رقمٌ بلا عمر.
        expect(screen.getByText('من قراءةِ هذه الساعة')).toBeInTheDocument();
        // والفرقُ بين الخبرِ والإرثِ مكتوبٌ للمُشغّل: ما لهُ عمودٌ يبقى بعدَ سكوتِ العلبة.
        expect(screen.getByText(/آخرُ ما أجابَت به العلبة/)).toBeInTheDocument();
        expect(screen.getByText('99.4%')).toBeInTheDocument();
        expect(screen.getByText('النسخة خارج المرجع الموصوف')).toBeInTheDocument();
        expect(screen.getAllByText('حيّ').length).toBeGreaterThan(0);

        // جدولُ الوصلةِ لم يعدْ أربعةَ أعمدةٍ اسمية: الخصائصُ التشغيليةُ مقيسةٌ ومعروضة.
        expect(screen.getByText('5745 · 5 GHz')).toBeInTheDocument();
        expect(screen.getByText('80 Mbps')).toBeInTheDocument();
        expect(screen.getByText('30 / 12 Mbps')).toBeInTheDocument();
        expect(screen.getByText('52.5%')).toBeInTheDocument();
        // الإشارةُ مرّتٌ مرّةً واحدةً: في بطاقةِ الجهازِ وفي صفِّ الوصلةِ المشتقِّ منها،
        // فلا معنى أن تُعرَضَ قياساتُ الوصلةِ بلا رقمٍ معروفٍ الطرفِ الأضعف.
        expect(screen.getAllByText('-71 dBm')).toHaveLength(2);
    });

    it('calls an enabled-but-dormant interface an outage instead of a healthy card', async () => {
        const user = userEvent.setup();
        // العلبةُ حيّةٌ تُقرأُ والدائرةُ مُفعَّلةُ النيةِ والجوابُ «راقدة»: هذه وصلةٌ نصفُها
        // ساقطٌ لا برجٌ هادئ، فالتوفّرُ وحدَهُ يُطَمْئِنُ باطلاً إن لم يظهرِ الخبرانِ معاً.
        const row = {
            id: 31, name: 'مستقبِلٌ راقد', vendor: 'MikroTik', role: 'Receiver', kind: 'PtP',
            managementIp: '10.5.4.71', port: 8728, useTls: false, username: 'admin', hasPassword: true,
            status: 'Online', lifecycle: 'Approved', radioName: 'wlan1',
            radioEnabled: true, radioRunning: false, frequencyMHz: 5745, band: '5 GHz',
        };
        mockApi([row], { device: { ...row, radioRunning: false, configReadAt: '2026-12-20T09:00:00' } });

        renderPage();

        expect(await screen.findByText('واجهةٌ راقدة')).toBeInTheDocument();

        await user.click(screen.getByRole('button', { name: 'تفاصيل الجهاز' }));
        expect(await screen.findByText(/تفاصيل الجهاز: مستقبِلٌ راقد/)).toBeInTheDocument();
        expect(screen.getByText('راقدة')).toBeInTheDocument();
        expect(screen.getByText(/الواجهةُ راقدةٌ على الهواء/)).toBeInTheDocument();
    });

    it('leaves the interface state unknown for a box that never answers about it', async () => {
        const user = userEvent.setup();
        // مشغّلٌ لا يجيبُ عن «running» أصلاً: البطاقةُ تبقى «لم تُجِب» — «راقدة» تُصنعُ من
        // صمتٍ لا من جواب، وإلا صارَ كلُّ airOS في الشبكةِ منقطعاً لم يسألْهُ أحد.
        const row = {
            id: 32, name: 'علبةٌ لا تُجيب', vendor: 'Ubiquiti', role: 'Receiver', kind: 'PtP',
            managementIp: '10.5.4.72', port: 443, useTls: true, username: 'admin', hasPassword: true,
            status: 'Online', lifecycle: 'Approved', radioName: 'ath0',
            radioEnabled: true, frequencyMHz: 5745, band: '5 GHz',
        };
        mockApi([row], { device: { ...row, radioRunning: null, configReadAt: '2026-12-20T09:00:00' } });

        renderPage();

        expect(await screen.findByText('علبةٌ لا تُجيب')).toBeInTheDocument();
        expect(screen.queryByText('واجهةٌ راقدة')).not.toBeInTheDocument();

        await user.click(screen.getByRole('button', { name: 'تفاصيل الجهاز' }));
        expect(await screen.findByText(/تفاصيل الجهاز: علبةٌ لا تُجيب/)).toBeInTheDocument();
        expect(screen.getByText('واجهة الراديو عاملة')).toBeInTheDocument();
        expect(screen.getByText('لم تُجِب العلبة')).toBeInTheDocument();
        expect(screen.queryByText(/راقدة/)).not.toBeInTheDocument();
    });

    it('shows the parent selector only for a receiver and posts the chosen transmitter', async () => {
        const user = userEvent.setup();
        renderPage();
        await screen.findByText(/لا أجهزة مطابقة/);
        await user.click(screen.getByRole('button', { name: 'جهاز جديد' }));

        await user.type(await screen.findByLabelText('اسم يُنطق في الميدان'), 'مستقبِل صحنايا');
        await user.type(screen.getByLabelText('IP الإدارة'), '10.5.4.9');
        await user.type(screen.getByLabelText('المنفذ'), '443');
        await user.click(screen.getByRole('checkbox', { name: 'TLS' }));

        expect(screen.queryByLabelText('المرسِل المرتبط')).not.toBeInTheDocument();
        await user.click(screen.getByLabelText('الدور'));
        await user.click(await screen.findByRole('option', { name: 'مستقبِل' }));

        await user.click(screen.getByLabelText('المرسِل المرتبط'));
        await user.click(await screen.findByRole('option', { name: /مرسِل المزة/ }));
        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/radios', expect.objectContaining({
            role: 'Receiver',
            parentDeviceId: 2,
        })));
    });

    it('clears the parent relation when the role is changed away from receiver', async () => {
        const user = userEvent.setup();
        renderPage();
        await screen.findByText(/لا أجهزة مطابقة/);
        await user.click(screen.getByRole('button', { name: 'جهاز جديد' }));

        await user.type(await screen.findByLabelText('اسم يُنطق في الميدان'), 'جهاز متحول');
        await user.type(screen.getByLabelText('IP الإدارة'), '10.5.4.20');
        await user.type(screen.getByLabelText('المنفذ'), '443');
        await user.click(screen.getByRole('checkbox', { name: 'TLS' }));
        await user.click(screen.getByLabelText('الدور'));
        await user.click(await screen.findByRole('option', { name: 'مستقبِل' }));
        await user.click(screen.getByLabelText('المرسِل المرتبط'));
        await user.click(await screen.findByRole('option', { name: /مرسِل المزة/ }));

        await user.click(screen.getByLabelText('الدور'));
        await user.click(await screen.findByRole('option', { name: 'مرسِل' }));
        expect(screen.queryByLabelText('المرسِل المرتبط')).not.toBeInTheDocument();

        await user.click(screen.getByRole('button', { name: 'حفظ' }));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/radios', expect.objectContaining({
            role: 'Transmitter',
            parentDeviceId: null,
        })));
    });
});
