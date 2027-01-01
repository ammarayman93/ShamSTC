import { render, screen, within, fireEvent, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import LedgerImport from './LedgerImport';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

// الصفيحةُ تسألُ عن ملفاتٍ حيّةٍ، وتنزيلُ القالبِ يمرُّ بـ URL.createObjectURL — لا وجودَ لها
// في jsdom، فبلا هذينِ السطرينِ يسقطُ الاختبارُ في TypeError لا في عقدٍ خالفَهُ المتحكّمُ.
beforeEach(() => {
    vi.clearAllMocks();
    URL.createObjectURL = vi.fn(() => 'blob:ledger-template') as any;
    URL.revokeObjectURL = vi.fn() as any;
});

const plan = (over: Record<string, unknown> = {}) => ({
    data: {
        data: {
            batch: 'pos2026',
            prefix: 'IMP-pos2026-',
            rowCount: 12,
            entryCount: 4,
            lineCount: 8,
            willCreate: 4,
            willSkip: 0,
            totalDebit: 5000,
            totalCredit: 5000,
            canApply: true,
            newAccounts: [],
            remapped: [],
            issues: [],
            errorCount: 0,
            warningCount: 0,
            preview: [
                { ref: 'V-1', importRef: 'IMP-pos2026-V-1', date: '2026-11-30', description: 'إيجار', lines: 2, debit: 5000, credit: 5000, alreadyImported: false },
            ],
            ...over,
        },
    },
});

const applied = (createdEntries: number, deletedEntries = 0) => ({
    data: {
        data: {
            batch: 'pos2026',
            createdEntries,
            createdLines: createdEntries * 2,
            skippedExisting: 0,
            createdAccounts: 0,
            deletedEntries,
            totalDebit: createdEntries * 5000,
            sampleRefs: createdEntries ? ['IMP-pos2026-V-1'] : [],
        },
    },
});

function served(postImpl: (url: string) => any) {
    api.post.mockImplementation(async (url: string) => postImpl(url));
}

async function pickLedgerFile(container: HTMLElement) {
    const input = container.querySelectorAll('input[type="file"]')[0];
    fireEvent.change(input, { target: { files: [new File(['ref,date\n'], 'ledger.csv')] } });
}

/**
 * الشاشةُ لا تكتبُ الدفاترَ من بابٍ خامسَ: أربعةُ أبوابٍ هي ما يسمّيهِ كتالوجُ الصلاحياتِ
 * (ledger.import للعرضِ والتخطيطِ والتطبيقِ والقالبِ، وledger.import.undo للمحوِ).
 * الحصرُ هنا لا على «هل عملتْ؟» بل على «هل تُعرَفُ كلُّ يدٍ تكتبُ؟» — فلو عادَ مسارٌ كتابيٌّ
 * خامسٌ إلى هذه الشاشةِ (حفظُ مسوّدَةٍ مثلًا) صارَ قرارُ شاشةِ الأدوارِ ناقصًا وهو يظنُّ نفسَهُ كاملًا.
 */
/** الحقلانِ (الدفعةُ والتراجعُ) يحملانِ التسميةَ نفسَها «اسمُ الدفعةِ»، فالسؤالُ بلا نطاقٍ
 * يرمي «multiple elements»: خطأُ تسميةٍ في الشاشةِ لا في الاختبارِ، والنطاقُ هو الورقةُ التي
 * عنوانُها «التراجع عن دفعة كاملة».
 */
function undoField(): HTMLElement {
    // الورقةُ تحملُ حقلًا واحدًا، والتمييزُ بنصِّ المساعدةِ لا بالترتيبِ: لو أضافتِ الشاشةُ
    // حقلًا فوقَها انقلبَ الفهرسُ صامتًا لا صاخبًا.
    const fields = screen.getAllByRole('textbox') as HTMLInputElement[];
    const hit = fields.find((f) => (f.getAttribute('aria-describedby') ?? '')
        .split(' ').some((id) => (document.getElementById(id)?.textContent ?? '').includes('pos2026')));
    if (!hit) throw new Error('hQL ' + fields.length);
    return hit;
}

const WRITE_PATHS = ['/ledger-import/preview', '/ledger-import/apply', '/ledger-import/undo'];
const READ_PATHS = ['/ledger-import/template'];

describe('LedgerImport: doors the roles screen can actually close', () => {
    it('reaches the platform through the guarded doors and nothing else', async () => {
        served((url) => {
            if (url === '/ledger-import/preview') return plan();
            if (url === '/ledger-import/apply') return applied(4);
            if (url === '/ledger-import/undo') return applied(0, 4);
            return { data: {} };
        });
        api.get.mockResolvedValue({ data: new Blob(['ref,date']) });

        const { container } = render(<MemoryRouter><LedgerImport /></MemoryRouter>);
        await pickLedgerFile(container);

        await userEvent.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));
        await waitFor(() => expect(screen.getByText('نتيجة المعاينة')).toBeInTheDocument());

        // الحقلُ يُلتقَطُ قبلَ الحوارِ: MUI يتركُ أخوَاءَ Body تحتَ aria-hidden بعدَ الإغلاقِ في
        // jsdom (لا onExited بلا حركةٍ)، فالسؤالُ عنهُ بعدَ الحوارِ قياسٌ للأنيميشنِ لا للعقدِ.
        const undoInput = undoField();
        await userEvent.click(screen.getByRole('button', { name: /تطبيق الدفعة/ }));
        await userEvent.click(await screen.findByRole('button', { name: /استيراد الآن/ }));
        await waitFor(() => expect(screen.getByText(/أُنشئ 4 قيداً/)).toBeInTheDocument());

        await userEvent.type(undoInput, 'pos2026');
        await userEvent.click(screen.getByRole('button', { name: /^تراجع$/ }));
        await waitFor(() => expect(screen.getByText(/حُذف 4 قيداً/)).toBeInTheDocument());

        await userEvent.click(screen.getByRole('button', { name: /تنزيل النموذج/ }));
        await waitFor(() => expect(api.get).toHaveBeenCalled());

        const posts = api.post.mock.calls.map((c) => c[0] as string);
        const gets = api.get.mock.calls.map((c) => c[0] as string);
        for (const u of posts) expect(WRITE_PATHS).toContain(u);
        for (const u of gets) expect(READ_PATHS).toContain(u);
        expect(new Set(posts)).toEqual(new Set(['/ledger-import/preview', '/ledger-import/apply', '/ledger-import/undo']));
    });

    /**
     * المعاينةُ التي تحملُ مانعًا لا تُفتحُ على تطبيقٍ: البابُ مغلقٌ بيدِ الشاشةِ قبلَ أن يُختبَرَ
     * في الخادمِ، لأنَّ «قيدٌ واحدٌ غيرُ متوازنٍ» يدخلُ الدفترَ كلَّهُ لو مرَّ زرٌّ واحدٌ.
     */
    it('will not offer to apply a preview that carries blockers', async () => {
        served((url) => (url === '/ledger-import/preview'
            ? plan({ canApply: false, errorCount: 2, issues: [{ row: 3, ref: 'V-9', severity: 'Error', code: 'unbalanced', message: 'قيدٌ غيرُ متوازنٍ' }] })
            : applied(1)));

        const { container } = render(<MemoryRouter><LedgerImport /></MemoryRouter>);
        await pickLedgerFile(container);
        await userEvent.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));

        await waitFor(() => expect(screen.getByText('موانع: 2')).toBeInTheDocument());
        const apply = screen.getByRole('button', { name: /تطبيق الدفعة/ });
        expect(apply).toBeDisabled();

        fireEvent.click(apply);
        await waitFor(() => expect(api.post.mock.calls.map((c) => c[0])).toEqual(['/ledger-import/preview']));
    });

    /**
     * الضغطُ على «تطبيق الدفعة» لا يكتبُ: الحوارُ هو التوقيعُ. بدونِ هذا الفصلِ صارَ خطأُ
     * ضغطٍ واحدٍ على زرٍّ برتقاليٍّ كتابةً في دفاترَ حيّةٍ لا تراجعَ عنها إلا بمحوٍ.
     */
    it('asks for a second, explicit confirmation before it writes', async () => {
        served((url) => (url === '/ledger-import/preview' ? plan() : applied(4)));

        const { container } = render(<MemoryRouter><LedgerImport /></MemoryRouter>);
        await pickLedgerFile(container);
        await userEvent.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));
        await waitFor(() => expect(screen.getByText('نتيجة المعاينة')).toBeInTheDocument());

        await userEvent.click(screen.getByRole('button', { name: /تطبيق الدفعة/ }));
        await screen.findByText('تأكيد الاستيراد على الدفاتر الحيّة');
        expect(api.post.mock.calls.map((c) => c[0])).toEqual(['/ledger-import/preview']);

        await userEvent.click(screen.getByRole('button', { name: /إلغاء/ }));
        await waitFor(() => expect(screen.queryByText('تأكيد الاستيراد على الدفاتر الحيّة')).not.toBeInTheDocument());
        expect(api.post.mock.calls.map((c) => c[0])).toEqual(['/ledger-import/preview']);
    });

    /**
     * المحوُ لا يخرجُ من حقلٍ فارغٍ: «تراجع» معطّلٌ حتى يُكتبَ اسمُ الدفعةِ، ثمَّ يمرُّ ببابِ
     * ledger.import.undo لا ببابِ التطبيقِ — وإلا كانَ نزعُ رمزِ المحوِ عن يدٍ لا يوقفُ شيئًا.
     */
    it('requires a typed batch name and knocks on the undo door with confirm=true', async () => {
        served((url) => (url === '/ledger-import/undo' ? applied(0, 4) : plan()));

        const { container } = render(<MemoryRouter><LedgerImport /></MemoryRouter>);
        const undo = screen.getByRole('button', { name: /^تراجع$/ });
        expect(undo).toBeDisabled();
        fireEvent.click(undo);
        expect(api.post).not.toHaveBeenCalled();

        await userEvent.type(undoField(), 'pos2026');
        expect(undo).not.toBeDisabled();
        await userEvent.click(undo);

        await waitFor(() => expect(screen.getByText(/حُذف 4 قيداً وأُعيد احتساب الأرصدة/)).toBeInTheDocument());
        const call = api.post.mock.calls.find((c) => c[0] === '/ledger-import/undo');
        expect(call).toBeTruthy();
        expect(call![2]).toMatchObject({ params: { batch: 'pos2026', confirm: 'true' } });
    });

    /**
     * الرفضُ يسمّي رمزَهُ ويتركُ الشاشةَ بلا بشارةِ نجاحٍ: الشاشةُ لا تملكُ قائمةَ أدوارٍ
     * فتُخبِرُ بعبارةِ الخادمِ نفسها، ولو اكتفتْ بـ«فشلت» لما عرفَ الموظفُ أيَّ رمزٍ يُطلبُ منهُ.
     */
    it('surfaces the refusal sentence and shows no success banner', async () => {
        const refusal = {
            response: { status: 403, data: { message: 'استيراد الدفاتر يتطلب صلاحية ledger.import' } },
            message: 'Request failed with status code 403',
        };
        api.post.mockRejectedValue(refusal);

        const { container } = render(<MemoryRouter><LedgerImport /></MemoryRouter>);
        await pickLedgerFile(container);
        await userEvent.click(screen.getByRole('button', { name: /معاينة بلا كتابة/ }));

        await waitFor(() => expect(screen.getByText('استيراد الدفاتر يتطلب صلاحية ledger.import')).toBeInTheDocument());
        expect(screen.queryByText('نتيجة المعاينة')).not.toBeInTheDocument();
        expect(screen.queryByText(/أُنشئ \d+ قيداً/)).not.toBeInTheDocument();
    });
});
