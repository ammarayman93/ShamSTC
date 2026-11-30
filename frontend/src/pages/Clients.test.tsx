import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Clients from './Clients';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ hasPermission: () => false }),
}));

const client = {
    id: 7,
    username: 'client7',
    fullName: 'عميل تجريبي',
    phone: '0944000000',
    email: '',
    status: 'Active',
    nationalId: '',
    macAddress: '',
    ipAddress: '',
    birthDate: '1995-05-10T00:00:00',
};

describe('Clients edit', () => {
    beforeEach(() => {
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients') {
                return { data: { success: true, data: { data: [client], total: 1 } } };
            }
            if (url === '/clients/7') return { data: { success: true, data: client } };
            if (url === '/clients/7/live-stats') return { data: { data: null } };
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        api.put.mockResolvedValue({ data: { success: true, data: {} } });
    });

    it('sends an explicit clear command when the birth date is removed', async () => {
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
        await user.click(screen.getByRole('menuitem', { name: 'تعديل البيانات' }));

        const birthDate = await screen.findByLabelText('تاريخ الولادة');
        expect(birthDate).toHaveValue('1995-05-10');
        await user.clear(birthDate);
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
        expect(api.put).toHaveBeenCalledWith(
            '/clients/7',
            expect.objectContaining({ birthDate: null, clearBirthDate: true }),
        );
    });
});
