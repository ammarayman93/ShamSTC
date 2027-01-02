import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Dashboard from './Dashboard';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

// المحورُ قرارُ طلبٍ لا قرارُ دورٍ: الشاشةُ تُفتَحُ لموظفٍ يحملُ dashboard.view، ولآخرَ
// رُمِّتْ صلاحيتُهُ بعدَ دخولِهِ، فالقائمةُ المحفوظةُ جزءٌ من السيناريو لا تفصيلٌ خارجُهُ.
const auth = vi.hoisted(() => ({ isAdmin: false, permissions: ['dashboard.view'] as string[] }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        isAdmin: auth.isAdmin,
        permissions: auth.permissions,
        hasPermission: (code: string) =>
            auth.permissions.some((p) => p.toLowerCase() === code.toLowerCase()),
    }),
}));

/** شارةُ المحورِ وحدها تبدأُ بهذهِ الكلمةِ، فالبندانِ المقلَّبانِ لا يشتبهانِ بها. */
const AXIS_CHIP = /^المحور/;

const refusalChip = 'التحديثُ الدوريُ موقوفٌ';

const body = (axis: string | null, expiryWindow?: string) => ({
    data: {
        success: true,
        data: {
            ...(axis ? { axis } : {}),
            clients: {
                total: 40, active: 25, online: 7, expiringToday: 2, expiringSoon: 5,
                ...(expiryWindow ? { expiringSoonWindow: expiryWindow } : {}),
                expired: 3,
            },
            financial: { todayRevenue: 0, monthRevenue: 1200, monthExpenses: 0, monthProfit: 1200, overdueInvoices: 4 },
        },
    },
});

// axios يرمي خطأً له `response`، والشاشةُ لا تقرأُ شيئاً غيرَهُ: تُصنَعُ الردُّ نفسُهُ
// لا تُحاكَى رسالتُهُ، وإلا جرى الاختبارُ على نصٍّ كتبَهُ الاختبارُ لا الخادمُ.
const httpError = (status: number, payload: any) => {
    const e: any = new Error(`Request failed with status code ${status}`);
    e.response = { status, data: payload };
    return e;
};

const denied403 = () => httpError(403, {
    success: false,
    message: 'ليس لديك صلاحية لتنفيذ هذا الإجراء',
    required: ['dashboard.view'],
});

const denied400 = () => httpError(400, {
    success: false,
    message: 'محوَرُ «عملي أنا» يطلبُ هويّةَ موظفٍ في الطلبِ، وهذا الطلبُ لا يحملُها',
    data: '',
});

describe('لوحةُ التحكمِ بمحورِها', () => {
    beforeEach(() => {
        auth.isAdmin = false;
        auth.permissions = ['dashboard.view'];
        api.get.mockReset().mockResolvedValue(body('branch'));
    });

    it('يفتحُ على محورِ المركزِ ويسمّي الأرقامَ به', async () => {

        render(<Dashboard />);

        await screen.findByText('إجمالي العملاء');

        expect(api.get).toHaveBeenCalledWith('/dashboard', { params: { mine: false } });
        expect(screen.getByText(AXIS_CHIP)).toHaveTextContent('كلُّ مركزي');
        // التفسيرُ لا يُطلَبُ إلا حينَ يكونُ للمفتاحِ أثرٌ على الشاشةِ.
        expect(screen.queryByText(/لا يتحرّكُ مع/)).toBeNull();
    });

    it('يُبدّلُ المفتاحُ سؤالَ الطلبِ ويسمّي ما لا يسألُهُ', async () => {
        api.get.mockImplementation((url: string, cfg: any) =>
            Promise.resolve(body(cfg?.params?.mine ? 'mine' : 'branch')));

        render(<Dashboard />);
        await screen.findByText('إجمالي العملاء');

        fireEvent.click(screen.getByRole('button', { name: 'عملي أنا' }));

        await waitFor(() => expect(screen.getByText(AXIS_CHIP)).toHaveTextContent('عملي أنا'));
        expect(api.get).toHaveBeenLastCalledWith('/dashboard', { params: { mine: true } });
        const legend = await screen.findByText(/لا يتحرّكُ مع/);
        expect(legend).toHaveTextContent('إجمالي العملاء، العملاء المتصلين');
    });

    it('جوابٌ بلا حقلِ محورٍ لا يُنسَبُ إلى يدٍ', async () => {
        api.get.mockResolvedValue(body(null));

        render(<Dashboard />);

        expect(await screen.findByText(/^لا محورَ/)).toBeInTheDocument();
    });

    it('٤٠٣ يسمّي البابَ ويُسكِتُ الجرسَ', async () => {
        render(<Dashboard />);
        await screen.findByText('إجمالي العملاء');

        // الشاهدُ على أنَّ الجرسَ كانَ حيّاً: دورةُ ظهورٍ تسألُ من فورها، فمن لا يسألُ
        // أصلاً ينجو من هذا الاختبارِ بلا سببٍ.
        act(() => { document.dispatchEvent(new Event('visibilitychange')); });
        await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));

        api.get.mockRejectedValue(denied403());
        fireEvent.click(screen.getByText('تحديث كل 15 ثانية'));

        const alert = await screen.findByRole('alert');
        expect(alert).toHaveTextContent('ليس لديك صلاحية لتنفيذ هذا الإجراء');
        expect(alert).toHaveTextContent('الأبوابُ المطلوبةُ: dashboard.view');
        expect(alert).toHaveTextContent('قائمتُكَ المحفوظةُ تحملُ الرمزَ');
        expect(screen.getByText(refusalChip)).toBeInTheDocument();

        const asked = api.get.mock.calls.length;
        act(() => { document.dispatchEvent(new Event('visibilitychange')); });
        expect(api.get).toHaveBeenCalledTimes(asked);
    });

    it('٤٠٠ تسمّي الهويّةَ المفقودةَ ويرجعُ المفتاحُ عنها', async () => {
        api.get.mockImplementation((url: string, cfg: any) =>
            cfg?.params?.mine ? Promise.reject(denied400()) : Promise.resolve(body('branch')));

        render(<Dashboard />);
        await screen.findByText('إجمالي العملاء');

        fireEvent.click(screen.getByRole('button', { name: 'عملي أنا' }));

        const alert = await screen.findByRole('alert');
        expect(alert).toHaveTextContent('يطلبُ هويّةَ موظفٍ');
        expect(alert).toHaveTextContent('أعدِ المفتاحَ إلى «كلُّ مركزي»');

        fireEvent.click(screen.getByRole('button', { name: 'كلُّ مركزي' }));

        await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
        expect(api.get).toHaveBeenLastCalledWith('/dashboard', { params: { mine: false } });
    });

    it('جوابٌ متأخرٌ من محورٍ سابقٍ لا يعيدُ تسميةَ الأرقامِ', async () => {
        const gates: Array<(v: any) => void> = [];
        api.get.mockImplementation(() => new Promise((resolve) => { gates.push(resolve); }));

        render(<Dashboard />);
        await act(async () => { gates[0](body('branch')); });
        await screen.findByText('إجمالي العملاء');

        fireEvent.click(screen.getByRole('button', { name: 'عملي أنا' }));
        fireEvent.click(screen.getByRole('button', { name: 'كلُّ مركزي' }));
        await waitFor(() => expect(gates).toHaveLength(3));

        await act(async () => { gates[2](body('branch')); });
        await act(async () => { gates[1](body('mine')); });

        // الرحلةُ الثانيةُ وصلتْ بعدَ الثالثةِ: لو تُبِّعَ العنوانُ لَقالَ «عملي أنا»
        // لأرقامٍ من دفترِ المركزِ.
        expect(screen.getByText(AXIS_CHIP)).toHaveTextContent('كلُّ مركزي');
    });

    it('نافذةُ الانقضاءِ تُسمَّى بما عادَ من الجوابِ', async () => {
        // العدُّ في الخادمِ من `expiry_days`، فلو بقيَتِ التسميةُ مكتوبةً على الشاشةِ
        // قرأَ الموظفُ «٣ أيامٍ» لاشتراكاتٍ عُدَّتْ من خمسةٍ.
        api.get.mockResolvedValue(body('branch', '٥ أيام'));

        render(<Dashboard />);

        const pill = await screen.findByText('ينتهي خلال ٥ أيام');
        expect(pill).toBeInTheDocument();
        expect(screen.queryByText(/خلال 3/)).toBeNull();
    });

    it('جوابٌ بلا نافذةٍ مسمّاةٍ لا يخترعُ رقماً على الشاشةِ', async () => {
        render(<Dashboard />);

        expect(await screen.findByText('ينتهي قريباً')).toBeInTheDocument();
        expect(screen.queryByText(/خلال\s*[٣3]/)).toBeNull();
    });
});
