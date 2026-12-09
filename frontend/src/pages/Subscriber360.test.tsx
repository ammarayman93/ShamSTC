import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Subscriber360 from './Subscriber360';

const api = vi.hoisted(() => ({ get: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: false, hasPermission: () => false }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn() }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));

// بيانات مصطنعة بالكامل؛ تبقى مكوّنات MUI وأيقونة المشترك حقيقية عند العرض.
const overview = {
    client: { id: 7, username: 'subscriber-fixture-7', fullName: 'مشترك تجريبي' },
    subscription: {
        id: 17, planName: 'باقة تجريبية', planSpeed: '10M/10M',
        isActive: true, daysRemaining: 12,
    },
    reseller: null,
    invoices: [{ id: 27, invoiceNumber: 'LOCAL-007', total: 1000, isPaid: true }],
    payments: [],
    tickets: [],
    cpes: [],
    addresses: [],
};
const overviewRequest = vi.fn();

function mount() {
    return render(
        <MemoryRouter initialEntries={['/clients/7/overview']}>
            <Routes>
                <Route path="/clients/:id/overview" element={<Subscriber360 />} />
                <Route path="/clients" element={<div>قائمة المشتركين التجريبية</div>} />
            </Routes>
        </MemoryRouter>,
    );
}

describe('بطاقة المشترك — حالات عرض محلية', () => {
    beforeEach(() => {
        overviewRequest.mockReset().mockResolvedValue({ data: { data: overview } });
        api.get.mockReset().mockImplementation((url: string) => {
            if (url === '/subscribers/7/overview') return overviewRequest();
            if (url === '/clients/7/live-stats') {
                return Promise.resolve({ data: { data: { isOnline: true, onlineUnknown: false } } });
            }
            throw new Error(`طلب GET غير متوقع: ${url}`);
        });
    });

    it('يعرض البطاقة المحمّلة وأيقونة المشترك الحقيقية بدلاً من السقوط عند العرض', async () => {
        mount();

        expect(screen.getByRole('progressbar')).toBeInTheDocument();
        expect(await screen.findByRole('heading', { name: 'مشترك تجريبي' })).toBeInTheDocument();
        expect(screen.getByTestId('PersonIcon').tagName.toLowerCase()).toBe('svg');
        expect(screen.getByText('subscriber-fixture-7')).toBeInTheDocument();
        expect(screen.getByText('باقة تجريبية')).toBeInTheDocument();
        expect(screen.getByText('LOCAL-007')).toBeInTheDocument();
        expect(screen.queryByRole('alert')).not.toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/subscribers/7/overview');
        expect(api.get).toHaveBeenCalledWith('/clients/7/live-stats');
        expect(api.get).toHaveBeenCalledTimes(2);
    });

    it('يعرض غياب البيانات ويتيح الرجوع إلى قائمة المشتركين', async () => {
        overviewRequest.mockResolvedValue({ data: { data: null } });
        const user = userEvent.setup();
        mount();

        expect(await screen.findByRole('alert')).toHaveTextContent('لا توجد بيانات');
        expect(screen.queryByTestId('PersonIcon')).not.toBeInTheDocument();
        expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: 'رجوع لقائمة المشتركين' }));
        expect(screen.getByText('قائمة المشتركين التجريبية')).toBeInTheDocument();
    });

    it.each([
        { status: 404, message: 'لم يتم العثور على هذا المشترك' },
        { status: 403, message: 'لا تملك صلاحية عرض بطاقة المشترك' },
        { status: 500, message: 'فشل تحميل البطاقة' },
    ])('يعرض رسالة عربية عند فشل تحميل البطاقة بالحالة $status', async ({ status, message }) => {
        overviewRequest.mockRejectedValue({ response: { status } });
        mount();

        expect(await screen.findByRole('alert')).toHaveTextContent(message);
        expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
        expect(screen.queryByTestId('PersonIcon')).not.toBeInTheDocument();
        expect(screen.queryByText('لا توجد بيانات')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'رجوع لقائمة المشتركين' })).toBeEnabled();
    });
});
