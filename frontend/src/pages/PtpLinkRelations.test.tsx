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
