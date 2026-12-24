import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import SubscriberImport from './SubscriberImport';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ user: { role: 'admin', username: 'admin' }, isAdmin: true, hasPermission: () => true }),
}));

const planStub = {
    batch: 'legacy-20261223',
    sourceSystem: 'csv-import',
    sourceHash: 'ab'.repeat(32),
    rowCount: 2,
    willCreate: 2,
    willSkip: 0,
    activeCount: 1,
    suspendedCount: 1,
    expiredCount: 0,
    archivedCount: 0,
    radiusCreateCount: 2,
    radiusRejectCount: 0,
    planCount: 1,
    canApply: true,
    newPlans: [],
    issues: [],
    preview: [],
};

const blob = (text = 'col1,col2\n1,2') => new Blob([text], { type: 'text/csv;charset=utf-8' });

// اسمُ الملفِ النازلِ نصفُ الفائدةِ من التصديرِ: مَن يفتحُ مجلدَ تنزيلاتِهِ بعدَ شهرٍ
// يجبُ أن يعرفَ أيَّ تصديرٍ هذا، لذا يُقاسُ الاسمُ هنا لا الاكتفاءُ بطلبِ الرابطِ.
function captureDownloads() {
    const links: HTMLAnchorElement[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function click(this: HTMLAnchorElement) {
        links.push(this);
    });
    return links;
}

beforeEach(() => {
    vi.clearAllMocks();
    URL.createObjectURL = vi.fn(() => 'blob:subscriber-import') as never;
    URL.revokeObjectURL = vi.fn() as never;
    api.get.mockImplementation((url: string) => {
        if (url === '/subscriber-import/batches') return Promise.resolve({ data: { data: [] } });
        throw new Error(`طلب GET غير متوقع: ${url}`);
    });
    api.post.mockResolvedValue({ data: { data: planStub } });
});

function mount() {
    render(<SubscriberImport />);
    return document.querySelector('input[type="file"]') as HTMLInputElement;
}

describe('صيغُ ملفِ الاستيرادِ', () => {
    it('يقبلُ json وجدولاً ويفتحُ نافذةَ الرفعِ على الامتداداتِ نفسها', () => {
        const input = mount();
        expect(input).toHaveAttribute('accept', '.json,.csv,.tsv,.txt,.xlsx');
    });

    it('يرفضُ امتداداً لا يقرؤهُ الخادمُ ولا يرسلُ معاينةً', async () => {
        const input = mount();
        fireEvent.change(input, { target: { files: [new File(['x'], 'backup.xls')] } });
        expect(await screen.findByText(/صيغةُ الملفِ غيرُ مقبولةٍ/)).toBeInTheDocument();
        expect(api.post).not.toHaveBeenCalled();
        expect(screen.getByText('غير محدد — مطلوب')).toBeInTheDocument();
    });

    it('يقبلُ csv ويرفعُ نفسَ الملفِ للمعاينةِ باسمِ الدفعةِ', async () => {
        const user = userEvent.setup();
        const input = mount();
        fireEvent.change(input, {
            target: { files: [new File(['portalId,username,name\n7,sub7,عمار'], 'clients.csv', { type: 'text/csv' })] },
        });
        await user.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));
        await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
        const [url, body, config] = api.post.mock.calls[0];
        expect(url).toBe('/subscriber-import/preview');
        expect(body).toBeInstanceOf(FormData);
        expect((body.get('file') as File).name).toBe('clients.csv');
        expect(config.params).toEqual({ batch: expect.stringMatching(/^legacy-\d{8}$/) });
        expect(await screen.findByText('csv-import')).toBeInTheDocument();
    });

    it('يرفضُ ملفاً أكبرَ من السقفِ قبلَ أيِّ طلبٍ', async () => {
        const input = mount();
        const big = new File([''], 'huge.csv');
        Object.defineProperty(big, 'size', { value: 21 * 1024 * 1024 });
        fireEvent.change(input, { target: { files: [big] } });
        expect(await screen.findByText(/يتجاوز 20 ميغابايت/)).toBeInTheDocument();
        expect(api.post).not.toHaveBeenCalled();
    });
});

describe('تنزيلُ القالبِ', () => {
    it('يسألُ الخادمَ عن الصيغةِ المختارةِ ويحفظُ الملفَ باسمِهِ', async () => {
        const user = userEvent.setup();
        const links = captureDownloads();
        api.get.mockImplementation((url: string, config?: { params?: Record<string, unknown> }) => {
            if (url === '/subscriber-import/batches') return Promise.resolve({ data: { data: [] } });
            if (url === '/subscriber-import/template') {
                expect(config?.params).toEqual({ format: 'csv' });
                return Promise.resolve({
                    data: blob(),
                    headers: { 'content-disposition': 'attachment; filename="subscriber-import-template.csv"' },
                });
            }
            throw new Error(`طلب GET غير متوقع: ${url}`);
        });
        mount();
        await user.click(screen.getByLabelText('صيغة النموذج'));
        await user.click(await screen.findByRole('option', { name: 'CSV' }));
        await user.click(screen.getByRole('button', { name: /تنزيل النموذج/ }));
        await waitFor(() => expect(links).toHaveLength(1));
        expect(links[0].download).toBe('subscriber-import-template.csv');
    });
});

describe('تصديرُ حالةِ المشتركينَ', () => {
    it('يبني ملفاً بالتصفيةِ المكتوبةِ ويستعملُ اسمَ الخادمِ', async () => {
        const user = userEvent.setup();
        const links = captureDownloads();
        api.get.mockImplementation((url: string, config?: { params?: Record<string, unknown> }) => {
            if (url === '/subscriber-import/batches') return Promise.resolve({ data: { data: [] } });
            if (url === '/subscriber-import/export') {
                expect(config?.params).toMatchObject({
                    format: 'xlsx', batch: 'legacy-20261201', status: 'Suspended',
                });
                return Promise.resolve({
                    data: blob('x'),
                    headers: { 'content-disposition': 'attachment; filename="subscribers-20261223-1015.xlsx"' },
                });
            }
            throw new Error(`طلب GET غير متوقع: ${url}`);
        });
        mount();
        await user.type(screen.getByLabelText('دفعة التصفية (اختياري)'), 'legacy-20261201');
        await user.click(screen.getByLabelText('الحالة'));
        await user.click(await screen.findByRole('option', { name: 'موقوف' }));
        await user.click(screen.getByLabelText('الصيغة'));
        await user.click(await screen.findByRole('option', { name: 'XLSX' }));
        await user.click(screen.getByRole('button', { name: /تنزيل ملف التصدير/ }));
        await waitFor(() => expect(links).toHaveLength(1));
        expect(links[0].download).toBe('subscribers-20261223-1015.xlsx');
    });

    it('يبني اسمأً محلياً حين لا تأتي ترويسةُ التنزيلِ ويتركُ التصفيةَ الفارغةَ', async () => {
        const user = userEvent.setup();
        const links = captureDownloads();
        api.get.mockImplementation((url: string, config?: { params?: Record<string, unknown> }) => {
            if (url === '/subscriber-import/batches') return Promise.resolve({ data: { data: [] } });
            if (url === '/subscriber-import/export') {
                expect(config?.params).toEqual({ format: 'csv', batch: undefined, status: 'all' });
                return Promise.resolve({ data: blob(), headers: {} });
            }
            throw new Error(`طلب GET غير متوقع: ${url}`);
        });
        mount();
        await user.click(screen.getByRole('button', { name: /تنزيل ملف التصدير/ }));
        await waitFor(() => expect(links).toHaveLength(1));
        expect(links[0].download).toMatch(/^subscribers-\d{8}-\d{4}\.csv$/);
    });

    it('يُظهرُ رسالةَ الخادمِ العربيةَ حين يرفضُ بناءَ الملفِ', async () => {
        const user = userEvent.setup();
        captureDownloads();
        api.get.mockImplementation((url: string) => {
            if (url === '/subscriber-import/batches') return Promise.resolve({ data: { data: [] } });
            if (url === '/subscriber-import/export') {
                return Promise.reject({
                    response: { data: blob('{"message":"التصديرُ يطابق 9 صفاً والسقف 5: صفِّ بالحالة."}') },
                });
            }
            throw new Error(`طلب GET غير متوقع: ${url}`);
        });
        mount();
        await user.click(screen.getByRole('button', { name: /تنزيل ملف التصدير/ }));
        expect(await screen.findByText(/صفِّ بالحالة/)).toBeInTheDocument();
    });

    it('يبقى التصديرُ متاحاً بلا ملفٍ مرفوعٍ: قراءةٌ لا تحتاجُ معاينةً', () => {
        mount();
        expect(screen.getByRole('button', { name: /تنزيل ملف التصدير/ })).toBeEnabled();
        expect(screen.getByRole('button', { name: /معاينة بلا كتابة/ })).toBeDisabled();
    });
});

// ملفُّ التصديرِ لا يُعادُ استيرادُهُ كما هو: كلمةُ المرورِ لا تخرجُ معَهُ والعملاءُ
// موجودونَ أصلاً، فمعاينتُهُ تملا الموانعَ وتُبقي «يُضاف» عدداً كبيراً. إن لم يُعلَنْ
// السببُ بصوتٍ عالٍ ظنَّ الموظّفُ أنَّ الصفوفَ الستةَ ستدخلُ فعلاً.
describe('وضوحُ الموانعِ في نتيجةِ المعاينةِ', () => {
    const blocked = {
        ...planStub,
        canApply: false,
        issues: [
            { row: 1, sourceId: '384', code: 'password', severity: 'Error', message: 'كلمة مرور RADIUS مطلوبة.' },
            { row: 1, sourceId: '384', code: 'client_exists', severity: 'Error', message: 'اسم المستخدم موجود مسبقاً في ShamSTC؛ لم يُكتب فوقه.' },
        ],
    };

    async function previewBlocked(user: ReturnType<typeof userEvent.setup>) {
        api.post.mockResolvedValue({ data: { data: blocked } });
        const input = mount();
        fireEvent.change(input, { target: { files: [new File(['a'], 'subscribers.csv', { type: 'text/csv' })] } });
        await user.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));
        await screen.findByText('نتيجة المعاينة');
    }

    it('يُعطِّلُ التطبيقَ ويُظهِرُ رقاقةً حمراءَ ويُبقي «يُضاف» كما هو', async () => {
        const user = userEvent.setup();
        await previewBlocked(user);

        expect(screen.getByText('2 مانعاً — التطبيقُ معطَّلٌ')).toBeInTheDocument();
        expect(screen.getByText('موانع: 2')).toBeInTheDocument();
        expect(screen.getByRole('button', { name: /تطبيق الدفعة/ })).toBeDisabled();
        expect(screen.getByText('يُضاف: 2')).toBeInTheDocument();
    });

    it('لا يزعُمُ التعطيلَ حين تُرفَضُ المعاينةُ لغيرِ الموانعِ', async () => {
        const user = userEvent.setup();
        api.post.mockResolvedValue({ data: { data: { ...planStub, willCreate: 0, canApply: false } } });
        const input = mount();
        fireEvent.change(input, { target: { files: [new File(['a'], 'subscribers.csv', { type: 'text/csv' })] } });
        await user.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));
        await screen.findByText('نتيجة المعاينة');

        expect(screen.queryByText(/مانعاً — التطبيقُ معطَّلٌ/)).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: /تطبيق الدفعة/ })).toBeDisabled();
    });
});
