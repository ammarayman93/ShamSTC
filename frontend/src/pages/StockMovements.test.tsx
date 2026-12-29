import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import StockMovements from './StockMovements';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

const auth = vi.hoisted(() => ({ isAdmin: false, permissions: [] as string[] }));

const ask = vi.hoisted(() => vi.fn());

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        isAdmin: auth.isAdmin,
        permissions: auth.permissions,
        hasPermission: (code: string) =>
            auth.permissions.some((p) => p.toLowerCase() === code.toLowerCase()),
    }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => ask }));

const warehouses = [
    { id: 1, name: 'المركز الرئيسي' },
    { id: 2, name: 'الرفة' },
];

const movement = {
    id: 501,
    productId: 41,
    productName: 'راوتر TP-Link',
    productCode: 'RTX-1',
    unit: 'حبة',
    warehouseId: 1,
    warehouseName: 'المركز الرئيسي',
    direction: 'In',
    quantity: 5,
    balanceAfter: 8,
    referenceType: 'Manual',
    referenceLabel: 'حركة يدوية',
    referenceId: null,
    unitCost: 12,
    date: '2026-12-29T09:15:00Z',
    notes: 'جرّة تالفة',
    createdByName: 'أحمد',
};

const activeTicket = {
    id: 7,
    fromWarehouseId: 1,
    fromWarehouseName: 'المركز الرئيسي',
    toWarehouseId: 2,
    toWarehouseName: 'الرفة',
    notes: 'نقلُ رفٍّ للموزع',
    status: 'Active',
    createdByName: 'أحمد',
    createdAt: '2026-12-29T08:00:00Z',
    undoneAt: null,
    undoneBy: null,
    lineCount: 1,
    totalUnits: 3,
};

// تذكرةٌ متراجَعٌ عنها: البابُ الذي يُفتَحُ عليها ثانيةً يكتبُ حركاتٍ معاكسةً لمعاكسةٍ
// سابقةٍ، أي يُرجعُ Units إلى المنبع. لا بدَّ من سطرٍ «Undone» في كلِّ سيناريو.
const undoneTicket = {
    ...activeTicket,
    id: 8,
    status: 'Undone',
    undoneAt: '2026-12-29T10:00:00Z',
    undoneBy: 'سامر',
};

// القائمة تعطي رأسَ التذكرةِ فقط، فأسطرُها تأتي من رحلةِ التفصيلِ.
const ticketLines = [
    { ...movement, id: 601, warehouseName: 'الرفة', direction: 'In', quantity: 3, balanceAfter: 3, referenceType: 'Transfer', referenceLabel: 'تحويل بين المستودعات', referenceId: 7 },
    { ...movement, id: 602, warehouseName: 'المركز الرئيسي', direction: 'Out', quantity: 3, balanceAfter: 5, referenceType: 'Transfer', referenceLabel: 'تحويل بين المستودعات', referenceId: 7 },
];

const routes = () => api.get.mockImplementation(async (url: string) => {
    if (url === '/warehouses') return { data: { success: true, data: warehouses } };
    if (url === '/stock/movements') return { data: { success: true, data: { data: [movement], total: 1 } } };
    if (url === '/stock/transfers') return { data: { success: true, data: [activeTicket, undoneTicket] } };
    if (url === '/stock/transfers/7') return { data: { success: true, data: { ...activeTicket, movements: ticketLines } } };
    if (url === '/stock/transfers/8') return { data: { success: true, data: { ...undoneTicket, movements: [] } } };
    throw new Error(`unexpected GET ${url}`);
});

const openTicketsTab = async (user: ReturnType<typeof userEvent.setup>) => {
    await user.click(await screen.findByRole('tab', { name: 'تذاكر التحويل' }));
    await waitFor(() => expect(api.get).toHaveBeenCalledWith('/stock/transfers', expect.objectContaining({ params: { take: 100 } })));
};

const denied403 = () => {
    const e: any = new Error('Request failed with status code 403');
    e.response = {
        status: 403,
        data: { success: false, message: 'ليس لديك صلاحية لتنفيذ هذا الإجراء', required: ['stock.adjust'] },
    };
    return e;
};

describe('سجلُّ حركةِ المادةِ بأبوابِهِ', () => {
    beforeEach(() => {
        auth.isAdmin = false;
        auth.permissions = ['stock.movements'];
        ask.mockReset().mockResolvedValue(true);
        api.get.mockReset();
        api.post.mockReset().mockResolvedValue({ data: { success: true, data: {} } });
        routes();
    });

    it('تبويبُ الحركاتِ يسمّي المصدرَ بواجهةٍ عربيةٍ ولا يفتحُ تراجعاً من السجلِ', async () => {
        render(<StockMovements />);

        expect(await screen.findByText('راوتر TP-Link')).toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/stock/movements', expect.objectContaining({
            params: expect.objectContaining({ page: 1, pageSize: 50 }),
        }));
        expect(screen.getByText('حركة يدوية')).toBeInTheDocument();
        expect(screen.getByText('أحمد')).toBeInTheDocument();
        // التراجعُ قرارٌ على تذكرةٍ لا على سطرِ سجلٍّ: زرٌّ هنا يعني محواً بقراءةِ صفٍّ.
        expect(screen.queryByRole('button', { name: 'تراجع بحركات معاكسة' })).not.toBeInTheDocument();
    });

    it('لا «stock.adjust»: التذكرةُ تُقرَأُ ولا يُكتَبُ عليها', async () => {
        const user = userEvent.setup();
        render(<StockMovements />);
        await openTicketsTab(user);

        expect(await screen.findAllByRole('button', { name: 'أسطر الحركة في التذكرة' })).toHaveLength(2);
        expect(screen.queryByRole('button', { name: 'تراجع بحركات معاكسة' })).not.toBeInTheDocument();

        await user.click(screen.getAllByRole('button', { name: 'أسطر الحركة في التذكرة' })[0]);
        expect(await screen.findByText(/^تذكرة تحويل #7/)).toBeInTheDocument();
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/stock/transfers/7'));
        // الأسطرُ لا تُعرَضُ من رأسِ القائمةِ: بقاؤها فارغاً يعني أنَّ الرحلةَ الثانيةَ لم تُقرأ.
        await waitFor(() => expect(screen.queryByText('لا حركات محفوظة لهذه التذكرة')).not.toBeInTheDocument());
        expect(screen.getByText('صادر')).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'تراجع عن التحويل' })).not.toBeInTheDocument();
    });

    it('«stock.adjust» يتراجعُ بموافقةٍ ظاهرةٍ، والمتراجَعُ عنها بلا بوابةٍ ثانيةٍ', async () => {
        auth.permissions = ['stock.movements', 'stock.adjust'];
        const user = userEvent.setup();
        render(<StockMovements />);
        await openTicketsTab(user);

        // تذكرةٌ «Undone» واحدةٌ في اللقطةِ: ظهورُ زرَّينِ يعني أنَّ الشاشةَ تتجاهلُ الحالةَ.
        const undoButtons = await screen.findAllByRole('button', { name: 'تراجع بحركات معاكسة' });
        expect(undoButtons).toHaveLength(1);
        expect(screen.getByText('متراجَع عنه')).toBeInTheDocument();

        await user.click(undoButtons[0]);
        await waitFor(() => expect(ask).toHaveBeenCalledWith(
            expect.stringContaining('تراجع عن التحويل #7'),
            { danger: true },
        ));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/stock/transfers/7/undo'));
        expect(await screen.findByText('تم التراجع عن التحويل #7')).toBeInTheDocument();
        await waitFor(() => expect(api.get).toHaveBeenCalledTimes(4));
    });

    it('رفضُ الخادمِ للتراجعِ يبقى ظاهرًا والحوارُ مفتوحًا', async () => {
        auth.isAdmin = true;
        api.post.mockRejectedValueOnce(denied403());
        const user = userEvent.setup();
        render(<StockMovements />);
        await openTicketsTab(user);

        await user.click((await screen.findAllByRole('button', { name: 'أسطر الحركة في التذكرة' }))[0]);
        expect(await screen.findByText(/^تذكرة تحويل #7/)).toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: 'تراجع عن التحويل' }));

        expect(await screen.findByText('ليس لديك صلاحية لتنفيذ هذا الإجراء')).toBeInTheDocument();
        // النصُّ الاحتياطيُّ «التراجع مرفوضٌ» يُبقي السؤالَ مفتوحًا: أيُّ رسالةٍ أخرى تعني أنَّ
        // الشاشةَ اختارتْ تفسيرَ الرفضِ بنفسِها بدلَ أن تُقرِئَهُ.
        expect(screen.queryByText('التراجع مرفوض')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'تراجع عن التحويل' })).toBeInTheDocument();
        expect(screen.queryByText('تم التراجع عن التحويل #7')).not.toBeInTheDocument();
    });
});
