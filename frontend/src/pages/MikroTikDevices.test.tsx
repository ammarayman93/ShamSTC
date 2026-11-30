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
});
