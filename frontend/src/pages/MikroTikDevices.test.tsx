import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import MikroTikDevices from './MikroTikDevices';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

describe('MikroTikDevices', () => {
    beforeEach(() => {
        api.get.mockResolvedValue({ data: { data: [] } });
        api.post.mockResolvedValue({ data: { success: true, data: [] } });
    });

    it('sends an invalid API port without silently replacing it with 8728', async () => {
        const user = userEvent.setup();
        render(<MikroTikDevices />);

        await screen.findByText(/لا توجد أجهزة/);
        await user.click(screen.getByRole('button', { name: 'إضافة جهاز' }));
        await user.type(screen.getByLabelText('الاسم'), 'Homs-MT-01');
        await user.type(screen.getByLabelText('IP للاتصال (داخل النفق)'), '192.0.2.10');
        await user.type(screen.getByLabelText('كلمة المرور'), 'device-password');
        await user.clear(screen.getByLabelText('منفذ API'));
        await user.type(screen.getByLabelText('منفذ API'), '0');
        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith(
            '/mikrotik-devices',
            expect.objectContaining({ apiPort: 0 }),
        ));
    });

    it('does not call a device nobody has probed a disconnected one', async () => {
        // العاملُ لم يعدْ يحمرُّ من صمتِ SNMP، فبقيتْ بطاقةٌ لم يفتحْ عليها أحدٌ جلسةَ API
        // بـ«Unknown» وبلا وقتِ فحصٍ. لو عُرضتْ «غيرَ متصل» لكانَ الصمتُ جواباً، وهربَ
        // المشغّلُ ليُصلِحَ وصلةً لم يسألْها قطّ. أمّا التي رُفضتْ فعلاً فتبقى ساقطةً.
        const neverProbed = {
            id: 1, name: 'RB5009_test', region: 'درعا', ipAddress: '10.200.0.2',
            username: 'admin', apiPort: 8728, isEnabled: true,
            isOnline: false, status: 'Unknown', lastCheckedAt: null,
        };
        const refused = {
            id: 2, name: 'Ham_vilat', region: 'دمشق', ipAddress: '10.200.0.3',
            username: 'admin', apiPort: 8728, isEnabled: true,
            isOnline: false, status: 'Offline', lastCheckedAt: '2026-12-07T12:50:05',
        };
        api.get.mockImplementation(async (url: string) => (
            url === '/mikrotik-devices'
                ? { data: { data: [neverProbed, refused] } }
                : { data: { data: { readable: true, globalSecretConfigured: true, rows: [] } } }
        ));

        render(<MikroTikDevices />);

        expect(await screen.findByText('لم يُفحص')).toBeInTheDocument();
        expect(screen.getByText('غير متصل')).toBeInTheDocument();
    });
});
