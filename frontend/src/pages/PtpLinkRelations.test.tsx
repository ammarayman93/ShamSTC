import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import PtpLinks from './PtpLinks';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

const towers = [
    { id: 3, name: 'برج المزة' },
    { id: 4, name: 'برج صحنايا' },
];
const radios = [
    { id: 1, name: 'مرسِل المزة', managementIp: '10.5.4.1', role: 'Transmitter' },
    { id: 2, name: 'مستقبِل صحنايا', managementIp: '10.5.4.9', role: 'Receiver' },
];

describe('PtpLinks — ربط الوصلات بأجهزة الراديو', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.get.mockImplementation((url: string) => {
            if (url === '/network/ptp-links') {
                return Promise.resolve({
                    data: {
                        success: true,
                        data: [
                            {
                                id: 1, name: 'المزة ← صحنايا', fromTowerId: 3, toTowerId: 4,
                                fromTowerName: 'برج المزة', toTowerName: 'برج صحنايا',
                                fromDeviceId: null, toDeviceId: null, fromLinked: false, toLinked: false,
                                linkRole: 'Backbone', status: 'Online', relationReview: true,
                            },
                            {
                                id: 2, name: 'وصلة مربوطة', fromTowerId: 3, toTowerId: 4,
                                fromTowerName: 'برج المزة', toTowerName: 'برج صحنايا',
                                fromDeviceId: 1, toDeviceId: 2,
                                fromDeviceName: 'مرسِل المزة', toDeviceName: 'مستقبِل صحنايا',
                                fromLinked: true, toLinked: true,
                                linkRole: 'Backbone', status: 'Online', relationReview: false,
                            },
                        ],
                    },
                });
            }
            if (url === '/network/towers') return Promise.resolve({ data: { success: true, data: towers } });
            if (url === '/radios') return Promise.resolve({ data: { success: true, data: radios } });
            return Promise.resolve({ data: { success: true, data: [] } });
        });
        api.post.mockResolvedValue({ data: { success: true, data: { id: 5 } } });
    });

    it('shows linked device names and flags unlinked sides for review', async () => {
        render(<PtpLinks />);

        expect(await screen.findByText('مرسِل المزة ← مستقبِل صحنايا')).toBeInTheDocument();
        expect(screen.getByText('يحتاج مراجعة')).toBeInTheDocument();
        expect(screen.getByRole('link', { name: 'سجل الطرف الأول' })).toHaveAttribute('href', '/radios/history?deviceId=1');
        expect(screen.getByRole('link', { name: 'تأثير الطرف الثاني' })).toHaveAttribute('href', '/radios/impact?deviceId=2');
        expect(screen.getByText('الطرف الأول غير مرتبط — لا يُفترض له جهاز')).toBeInTheDocument();
        expect(screen.getAllByText('المزة ← صحنايا').length).toBeGreaterThan(0);
    });

    it('posts the chosen radio devices when creating a link', async () => {
        const user = userEvent.setup();
        render(<PtpLinks />);
        await screen.findByText('مرسِل المزة ← مستقبِل صحنايا');

        await user.click(screen.getByRole('button', { name: 'وصلة جديدة' }));
        await user.type(screen.getByLabelText('اسم الوصلة'), 'المزة ← صحنايا');

        await user.click(screen.getByLabelText('البرج الأول — جهاز مسجَّل'));
        await user.click(await screen.findByRole('option', { name: /مرسِل المزة/ }));

        await user.click(screen.getByLabelText('البرج الثاني — جهاز مسجَّل'));
        await user.click(await screen.findByRole('option', { name: /مستقبِل صحنايا/ }));

        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/network/ptp-links', expect.objectContaining({
            name: 'المزة ← صحنايا',
            fromDeviceId: 1,
            toDeviceId: 2,
        })));
    });
});

const discovered = [
    {
        deviceId: 7, name: 'مرسِلُ اليادودة', model: 'PowerBeam 500', vendor: 'Ubiquiti',
        kind: 'PtP', mode: 'ap-ptp', role: 'Transmitter', managementIp: '10.5.9.1',
        towerSiteId: 3, towerName: 'برج المزة', status: 'Online',
        ptpDeclared: true, ptpRead: true, reason: 'الجردُ يقولُ PtP والعلبةُ تجيبُ ap-ptp',
        lastReadAt: '2026-12-22T10:00:00', isStale: false, isLinked: false, links: [],
    },
    {
        deviceId: 8, name: 'مستقبِلُ صحنايا', model: 'RD-5G', vendor: 'Cambium',
        kind: 'Dish', mode: 'sta-ptp', managementIp: '10.5.9.9',
        towerSiteId: null, towerName: null, status: 'Unreachable',
        ptpDeclared: false, ptpRead: true, reason: 'العلبةُ تجيبُ sta-ptp',
        lastReadAt: '2026-12-22T09:00:00', isStale: true, isLinked: true,
        links: [{ linkId: 4, linkName: 'وصلة قديمة', status: 'Online', side: 'From', peerName: 'موجّه البرج' }],
    },
];

// قائمةُ الأجهزةِ المسجَّلةِ تحتوي البطاقتينِ المكتشَفَتينِ أيضاً: الطرفُ الأولُ حين يُعبَّأُ
// يجبُ أن يُظهرَ اسمَ البطاقةِ في القائمةِ المنسدلةِ لا قيمةً يرفضُها المكوّنُ.
const radioOptions = radios.concat(discovered.map((d) => ({
    id: d.deviceId, name: d.name, managementIp: d.managementIp, role: d.role,
})));

describe('PtpLinks — اكتشافُ أطرافِ PTP', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.get.mockImplementation((url: string) => {
            if (url === '/network/ptp-links') return Promise.resolve({ data: { success: true, data: [] } });
            if (url === '/network/towers') return Promise.resolve({ data: { success: true, data: towers } });
            if (url === '/radios') return Promise.resolve({ data: { success: true, data: radioOptions } });
            if (url === '/network/ptp-links/discover') {
                return Promise.resolve({
                    data: {
                        success: true,
                        data: {
                            devices: discovered, staleMinutes: 15,
                            summary: { total: 2, unlinked: 1, linked: 1, stale: 1, readFromBox: 2 },
                        },
                    },
                });
            }
            return Promise.resolve({ data: { success: true, data: [] } });
        });
        api.post.mockResolvedValue({ data: { success: true, data: { id: 9 } } });
    });

    it('lists discovered cards without any manual link entry', async () => {
        render(<PtpLinks />);

        expect(await screen.findByText('مرسِلُ اليادودة')).toBeInTheDocument();
        expect(screen.getByText('مستقبِلُ صحنايا')).toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/network/ptp-links/discover', expect.anything());

        // البطاقةُ غيرُ المبرجَدةِ تُعلَّمُ بلا برجٍ، والقديمةُ تُعلَّمُ بأنَّ القراءةَ بائتةٌ.
        expect(screen.getByText('قديمة — تُقرأ العلبةُ من جديد')).toBeInTheDocument();
        // الصلةُ المسجَّلةُ تُعرضُ مع طرفِها، والغيرُ مسجَّلةٍ تُعرضُ «لا شيء».
        expect(screen.getByText(/موجّه البرج/)).toBeInTheDocument();
        expect(screen.getByText('لا شيء')).toBeInTheDocument();
        // الوصلةُ لم تُنشَأ من جهةِ السيرفرِ: الجدولُ الرئيسيُّ فارغٌ كما جاوبَ الـAPI.
        expect(screen.getByText('لا وصلات مطابقة')).toBeInTheDocument();
    });

    it('prefers the discovered card as the first endpoint instead of pairing it', async () => {
        const user = userEvent.setup();
        render(<PtpLinks />);
        await screen.findByText('مرسِلُ اليادودة');

        await user.click(screen.getAllByRole('button', { name: 'ابدأ وصلةً منه' })[0]);

        expect(await screen.findByLabelText('اسم الوصلة')).toHaveValue('مرسِلُ اليادودة ← ');
        // «الموديل» و«IP إدارة» يتكرّرانِ في طرفَي النموذجِ، والأولُ هو المعبَّأُ وحده.
        expect(screen.getAllByLabelText('الموديل')[0]).toHaveValue('PowerBeam 500');
        expect(screen.getAllByLabelText('الموديل')[1]).toHaveValue('');
        expect(screen.getAllByLabelText('IP إدارة')[0]).toHaveValue('10.5.9.1');
        expect(screen.getAllByLabelText('IP إدارة')[1]).toHaveValue('');
        // الطرفُ الأولُ يعرضُ البطاقةَ المكتشَفةَ وبرجَها، والثاني لا يعرضُ شيئاً
        // (MUI يضعُ رمزَ صفرَ العرضِ مكانَ النصِ الخالي): لا اقترانَ مستنتَجٌ من السيرفرِ.
        expect(screen.getByLabelText('البرج الأول — جهاز مسجَّل')).toHaveTextContent('مرسِلُ اليادودة');
        expect(screen.getByLabelText('البرج الأول')).toHaveTextContent('برج المزة');
        const secondDevice = screen.getByLabelText('البرج الثاني — جهاز مسجَّل');
        expect(secondDevice.textContent?.replace(/\u200b/g, '')).toBe('');
        expect(api.post).not.toHaveBeenCalled();
    });

    it('asks the server again when filtering to cards without a link', async () => {
        const user = userEvent.setup();
        render(<PtpLinks />);
        await screen.findByText('مرسِلُ اليادودة');

        await user.click(screen.getByRole('button', { name: 'بلا وصلة فقط' }));

        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/network/ptp-links/discover',
            expect.objectContaining({ params: expect.objectContaining({ onlyUnlinked: true }) })));
    });
});
