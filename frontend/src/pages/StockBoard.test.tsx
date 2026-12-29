import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import StockBoard from './StockBoard';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

// البوابةُ في الشاشةِ تُقرأُ من القائمةِ المحفوظةِ في الجلسةِ، فالسؤالُ الاختباريُّ:
// هل تُغلقُ الواجهةُ ما لا يملِكُهُ الموظفُ، أم تفتحُهُ ثم تتركُ الخادمَ يرفضُ؟
const auth = vi.hoisted(() => ({ isAdmin: false, permissions: [] as string[] }));

// useConfirm وعدٌ: الترميمُ كتابةٌ على السجلِ، فمسارُ «سألَ ثم رفضَ الموظفُ» يجبُ
// أن يبقى بلا رحلةِ كتابةٍ واحدةٍ — ولا يُختبَرُ إلا بالتحكّمِ في جوابِ السؤالِ.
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

// hasImage=false: المصغّرةُ تطلبُ الصورةَ رحلةً مستقلةً، وصفحةُ الاختبارِ تقيسُ
// الأبوابَ لا الصورَ.
const line = {
    productId: 41,
    code: 'RTX-1',
    name: 'راوتر TP-Link',
    unit: 'حبة',
    category: 'أجهزة',
    hasImage: false,
    total: 8,
    minStockAlert: 2,
    isLowStock: false,
    costPrice: 12,
    sellPrice: 20,
    priceCurrency: 'SYP',
    allocated: 8,
    hasDrift: false,
    stocks: [
        { warehouseId: 1, warehouseName: 'المركز الرئيسي', quantity: 8 },
        { warehouseId: 2, warehouseName: 'الرفة', quantity: 0 },
    ],
};

const warehouses = [
    { id: 1, code: 'MAIN', name: 'المركز الرئيسي', isMain: true, isActive: true, totalUnits: 8, stockValue: 96, productCount: 1 },
    { id: 2, code: 'ROOM', name: 'الرفة', isMain: false, isActive: true, totalUnits: 0, stockValue: 0, productCount: 0 },
];

const board = () => ({ data: { success: true, data: { data: [line], total: 1, warehouses } } });

const driftSample = {
    productId: 41,
    productName: 'راوتر TP-Link',
    cardQuantity: 8,
    allocated: 7,
    ledgerNet: 8,
    stockGap: 1,
    ledgerGap: 0,
};

const report = {
    scanned: 3,
    drifted: 1,
    repaired: 0,
    applied: false,
    capReached: false,
    sample: [driftSample],
    message: null,
};

// axios يرمي خطأً له `response`: الجسمُ نفسُهُ يُصنَعُ لا تُحاكَى رسالةٌ، لأنَّ
// الشاشةَ تقرأُ `e.response.data.message` ومن كتبَ نصّاً آخرَ اختبرَ نصَّهُ هو.
const denied403 = () => {
    const e: any = new Error('Request failed with status code 403');
    e.response = {
        status: 403,
        data: { success: false, message: 'ليس لديك صلاحية لتنفيذ هذا الإجراء', required: ['stock.adjust'] },
    };
    return e;
};

/** MUI تعطي الطفلَ `aria-label` من نصِّ الفقاعة، فالبابُ يُسمَّى بفقاحتِهِ لا بترتيبِهِ في الجدولِ. */
const button = (name: string) => screen.queryByRole('button', { name });

const boardGet = () => api.get.mockImplementation(async (url: string) => {
    if (url === '/stock') return board();
    throw new Error(`unexpected GET ${url}`);
});

/** السطرُ وحدَهُ في الصفحةِ، فزرُّ الإجراءاتِ لا يحتاجُ تمييزاً بصفٍّ. */
const openRowMove = async (user: ReturnType<typeof userEvent.setup>) => {
    await user.click(await screen.findByRole('button', { name: 'حركة يدوية وارد/صادر' }));
};

describe('أرصدةُ المستودعاتِ بأبوابِها', () => {
    beforeEach(() => {
        auth.isAdmin = false;
        auth.permissions = ['stock.view'];
        ask.mockReset().mockResolvedValue(true);
        api.get.mockReset();
        api.post.mockReset().mockResolvedValue({ data: { success: true, data: {} } });
        boardGet();
    });

    it('قارئُ الأرصدةِ لا يرى بابَ كتابةٍ واحدًا', async () => {
        render(<StockBoard />);

        expect(await screen.findByText('راوتر TP-Link')).toBeInTheDocument();
        expect(button('حركة يدوية')).not.toBeInTheDocument();
        expect(button('تحويل بين مستودعين')).not.toBeInTheDocument();
        expect(button('فحص الميزان')).not.toBeInTheDocument();
        expect(screen.queryByRole('columnheader', { name: 'إجراءات' })).not.toBeInTheDocument();
        expect(button('حركة يدوية وارد/صادر')).not.toBeInTheDocument();
        expect(button('تحويل إلى مستودع آخر')).not.toBeInTheDocument();
    });

    it('«stock.adjust» يفتحُ الحركةَ وحدَها: لا تحويلَ ولا ميزانَ ولا للمالكِ دونَ غيرِهِ', async () => {
        auth.permissions = ['stock.view', 'stock.adjust'];
        render(<StockBoard />);

        expect(await screen.findByRole('button', { name: 'حركة يدوية' })).toBeInTheDocument();
        expect(button('تحويل بين مستودعين')).not.toBeInTheDocument();
        // الميزانُ برمزِهِ لا بحركتِهِ: من يُحرّكُ الرفوفَ لا يقرَعُ بابَ السجلِّ.
        expect(button('فحص الميزان')).not.toBeInTheDocument();
        expect(screen.getByRole('columnheader', { name: 'إجراءات' })).toBeInTheDocument();
        expect(button('تحويل إلى مستودع آخر')).not.toBeInTheDocument();
    });

    it('رمزُ الترميمِ بابٌ وحدَهُ: الحركةُ والتحويلُ لا يقرَعانِهِ ولا رحلةَ على السجلِ', async () => {
        // رمزُ «stock.reconcile» وحدهُ في الكتالوجِ يسمّي منفذَ /stock/reconcile، فلا
        // write-code آخرَ — ولا اثنانِ معاً — يورّثُ صاحبَهُ ذلك البابَ.
        auth.permissions = ['stock.view', 'stock.adjust', 'stock.transfer'];
        render(<StockBoard />);

        expect(await screen.findByText('راوتر TP-Link')).toBeInTheDocument();
        expect(button('فحص الميزان')).not.toBeInTheDocument();
        // البابانِ اللذان يملِكُهُما بقيا مفتوحَينِ: التصحيحُ يوسّعُ الميزانَ ولا يُضيّقُ سواهُ.
        expect(button('حركة يدوية')).toBeInTheDocument();
        expect(button('تحويل بين مستودعين')).toBeInTheDocument();
        // صفرُ رحلةٍ على السجلِّ: الشاشةُ لا تسألُ عن بابٍ لا تفتحُهُ، فلا ٤٠٣ يختبئُ خلفَ خطأِ شبكةٍ.
        expect(api.post).not.toHaveBeenCalled();
    });

    it('«stock.transfer» يرسمُ التذكرةَ بمادةِ السطرِ الذي فُتحَ منهُ', async () => {
        auth.permissions = ['stock.view', 'stock.transfer'];
        const user = userEvent.setup();
        render(<StockBoard />);

        await user.click(await screen.findByRole('button', { name: 'تحويل إلى مستودع آخر' }));
        // العنوانُ لا نصُّ الصفحةِ: زرُّ «تحويل بين مستودعين» في الرأسِ يحملُ النصَّ نفسَهُ.
        expect(await screen.findByRole('heading', { name: 'تحويل بين مستودعين' })).toBeInTheDocument();
        // البذرةُ هي الدليلُ: لو بقي الحقلُ فارغاً لَتُرجمِتِ الرحلةُ على مادةٍ يظنُّها
        // الموظفُ سطرَهُ وهي أولُ نتيجةِ بحثٍ لا سطرُهُ.
        expect(screen.getByLabelText('المادة *')).toHaveValue('راوتر TP-Link (RTX-1)');
        // منتقيُ المستودعِ divٌ بـ role=comboboxٍ لا وسمُ selectَ، فلا قيمةَ لهُ تُقرأُ:
        // النصُّ المرئيُّ هو ما يراه الموظفُ قبلَ الضغطِ، والجسمُ المرسلُ يُثبَتُ أدناه.
        expect(screen.getByLabelText('من مستودع')).toHaveTextContent('المركز الرئيسي');
        expect(screen.getByLabelText('إلى مستودع')).toHaveTextContent('الرفة');

        await user.type(screen.getByLabelText('الكمية *'), '3');
        await user.click(screen.getByRole('button', { name: 'تحويل' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
        expect(api.post).toHaveBeenCalledWith('/stock/transfer', expect.objectContaining({
            fromWarehouseId: 1,
            toWarehouseId: 2,
            items: [{ productId: 41, quantity: 3 }],
        }));
        expect(await screen.findByText('تم التحويل — حركتان متقابلتان، والبطاقة لم تتغيّر')).toBeInTheDocument();
    });

    it('الميزانُ قراءةٌ أوّلًا: لا كتابةَ على السجلِ إلا بموافقةٍ ظاهرةٍ', async () => {
        auth.isAdmin = true;
        api.post.mockImplementation(async (url: string, _body: unknown, cfg?: any) => {
            if (url !== '/stock/reconcile') return { data: { success: true, data: {} } };
            const applied = cfg?.params?.apply === true;
            return { data: { success: true, data: { ...report, applied, repaired: applied ? 1 : 0 } } };
        });
        const user = userEvent.setup();
        render(<StockBoard />);

        await user.click(await screen.findByRole('button', { name: 'فحص الميزان' }));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/stock/reconcile', null,
            expect.objectContaining({ params: { apply: false, take: 2000 } })));
        expect(await screen.findByText(/فُحص 3 مادة — انحراف 1/)).toBeInTheDocument();
        // الفحصُ لا يسألُ: سؤالٌ قبلَ قراءةٍ يعني أنَّ الشاشةَ لا تعرفُ الفرقَ بينَها وبينَ الترميمِ.
        expect(ask).not.toHaveBeenCalled();
        expect(api.post).toHaveBeenCalledTimes(1);

        ask.mockResolvedValueOnce(false);
        await user.click(screen.getByRole('button', { name: 'ترميم الآن' }));
        await waitFor(() => expect(ask).toHaveBeenCalledTimes(1));
        // رفضَ الموظفُ: لا رحلةَ ثانيةَ، والشاشةُ تبقى على جوابِ القراءةِ.
        expect(api.post).toHaveBeenCalledTimes(1);

        ask.mockResolvedValueOnce(true);
        await user.click(screen.getByRole('button', { name: 'ترميم الآن' }));
        await waitFor(() => expect(api.post).toHaveBeenCalledTimes(2));
        expect(api.post).toHaveBeenLastCalledWith('/stock/reconcile', null,
            expect.objectContaining({ params: { apply: true, take: 2000 } }));
        expect(await screen.findByText('تم ترميم 1 مادة')).toBeInTheDocument();
    });

    it('«stock.reconcile» لغيرِ Admin: البابُ للرمزِ لا للعضويةِ، والقراءةُ تُطابقُ قراءةَ المديرِ', async () => {
        // هذه هي البوابةُ المصحَّحةُ: الخادمُ يسألُ «stock.reconcile» في الردِّينِ
        // (apply=false و true)، فالشاشةُ التي كانتْ تُخفيَهُ عن حاملِ الرمزِ تخطئُ على
        // عقدِها — والشاشةُ التي تُظهرُهُ لكلِّ مديرٍ دونَ سواهُ تخطئُ في الاتجاهِ الآخرِ.
        auth.permissions = ['stock.view', 'stock.reconcile'];
        api.post.mockImplementation(async (url: string, _body: unknown, cfg?: any) => {
            if (url !== '/stock/reconcile') return { data: { success: true, data: {} } };
            const applied = cfg?.params?.apply === true;
            return { data: { success: true, data: { ...report, applied, repaired: applied ? 1 : 0 } } };
        });
        const user = userEvent.setup();
        render(<StockBoard />);

        expect(await screen.findByText('راوتر TP-Link')).toBeInTheDocument();
        // رمزٌ واحدٌ فتحَ باباً واحداً: حركتُها وتحويلُها وأزرارُ صفوفِها باقيةٌ مغلقةً.
        expect(button('حركة يدوية')).not.toBeInTheDocument();
        expect(button('تحويل بين مستودعين')).not.toBeInTheDocument();
        expect(button('فحص الميزان')).toBeInTheDocument();

        await user.click(screen.getByRole('button', { name: 'فحص الميزان' }));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/stock/reconcile', null,
            expect.objectContaining({ params: { apply: false, take: 2000 } })));
        // نصُّ الجوابِ لا نصُّ البوابةِ: موظفٌ برمزٍ يقرأُ ما يقرأُهُ المديرُ حرفيَّاً.
        expect(await screen.findByText(/فُحص 3 مادة — انحراف 1/)).toBeInTheDocument();
        expect(ask).not.toHaveBeenCalled();
        expect(screen.getByRole('button', { name: 'ترميم الآن' })).toBeInTheDocument();

        ask.mockResolvedValueOnce(true);
        await user.click(screen.getByRole('button', { name: 'ترميم الآن' }));
        await waitFor(() => expect(ask).toHaveBeenCalledTimes(1));
        await waitFor(() => expect(api.post).toHaveBeenCalledTimes(2));
        expect(api.post).toHaveBeenLastCalledWith('/stock/reconcile', null,
            expect.objectContaining({ params: { apply: true, take: 2000 } }));
        expect(await screen.findByText('تم ترميم 1 مادة')).toBeInTheDocument();
    });

    it('رفضُ الخادمِ يصلُ برسالتِهِ: لا نصِّ الشاشةِ ولا إغلاقَ للحوارِ', async () => {
        auth.permissions = ['stock.view', 'stock.adjust'];
        api.post.mockRejectedValueOnce(denied403());
        const user = userEvent.setup();
        render(<StockBoard />);

        await openRowMove(user);
        expect(await screen.findByText('حركة يدوية على رفّ')).toBeInTheDocument();
        await user.type(screen.getByLabelText('الكمية *'), '5');
        await user.click(screen.getByRole('button', { name: 'ترحيل الحركة' }));

        const dialog = await screen.findByRole('dialog');
        // نسخةٌ داخلَ الحوارِ لا على الصفحةِ وحدَها: تنبيهُ الرأسِ يسقطُ خلفَ portal الـ Modal،
        // فموظفٌ لا يرى رسالتَهُ وهو يقرأُ الحقلَ الذي رفضَهُ الخادمُ.
        expect(await within(dialog).findByText('ليس لديك صلاحية لتنفيذ هذا الإجراء')).toBeInTheDocument();
        // النصُّ الاحتياطيُّ للشاشةِ معناه «الشبكةُ سقطتْ»: ظهورُهُ يُخفي أنَّ السببَ بابٌ مقفلٌ.
        expect(screen.queryByText('فشلت الحركة')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'ترحيل الحركة' })).toBeInTheDocument();
        expect(api.post).toHaveBeenCalledWith('/stock/movement', expect.objectContaining({
            productId: 41,
            quantity: 5,
        }));
    });
});
