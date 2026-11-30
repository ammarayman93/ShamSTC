import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import ClientForm from './ClientForm';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

const client = {
    id: 7,
    nationalId: '03310011711',
    firstName: 'أحمد',
    lastName: 'محمد',
    fullName: 'أحمد محمد',
    phone: '0944000000',
    city: 'دمشق',
    area: 'المزة',
    apartment: 'شقة 3',
    street: 'شارع الثورة',
    birthDate: '1995-05-10T00:00:00',
    status: 'Active',
    mikroTikServerId: 1,
    branchId: 1,
};

describe('ClientForm edit', () => {
    beforeEach(() => {
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients/7') return { data: { success: true, data: client } };
            if (url === '/mikrotik-devices') {
                return { data: { data: [{ id: 1, name: 'دمشق-01', region: 'دمشق', isEnabled: true, isOnline: true }] } };
            }
            if (url === '/branches/options') {
                return { data: { data: [{ id: 1, name: 'المركز', city: 'دمشق', isActive: true }] } };
            }
            return { data: { data: [] } };
        });
        api.put.mockResolvedValue({ data: { success: true, data: {} } });
        vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
    });

    it('clears optional fields in the PUT payload without changing password or status', async () => {
        const user = userEvent.setup();
        render(
            <MemoryRouter initialEntries={['/clients/7']}>
                <Routes>
                    <Route path="/clients/:id" element={<ClientForm />} />
                </Routes>
            </MemoryRouter>,
        );

        const area = await screen.findByLabelText('الشقة / المنطقة');
        expect(area).toHaveValue('شقة 3');
        await user.clear(area);
        await user.clear(screen.getByLabelText('تاريخ الولادة'));
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
        const [url, payload] = api.put.mock.calls[0];
        expect(url).toBe('/clients/7');
        expect(payload).toEqual(expect.objectContaining({ area: '', apartment: '', clearBirthDate: true }));
        expect(payload).not.toHaveProperty('password');
        expect(payload).not.toHaveProperty('isActive');
        expect(api.post).not.toHaveBeenCalled();
    });
});
