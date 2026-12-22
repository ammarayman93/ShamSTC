import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Login from './Login';
// الملفُ يختبرُ السياقَ لا الشاشةَ وحدَها: الورقةُ تمرُّ من axios عبر AuthContext إلى
// Login، ومن flattُنَتِ الرسالةُ في الوسطِ ظهرتِ الشاشةُ سليمةً واختفى التحدي.
import { AuthProvider } from '../context/AuthContext';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
    defaults: { headers: { common: {} as Record<string, string> } },
}));

vi.mock('../services/api', () => ({ default: api }));

const PAPER_A = '<svg xmlns="http://www.w3.org/2000/svg" width="230" height="64"><text x="14" y="42">37 + 5 = ?</text></svg>';
const PAPER_B = '<svg xmlns="http://www.w3.org/2000/svg" width="230" height="64"><text x="14" y="42">8 × 7 = ?</text></svg>';

const rejected = (challenge: Record<string, unknown>) => ({
    response: {
        status: 400,
        data: {
            success: false,
            message: 'أجبْ عن السؤالِ الظاهرِ أمامَكَ ثم أعدِ المحاولة.',
            data: challenge,
        },
    },
});

const session = { data: { data: { token: 'tok-staff', user: { id: 7, username: 'nasr', fullName: 'نصر', role: 'Admin', permissions: [] } } } };

function renderLogin() {
    return render(
        <MemoryRouter initialEntries={['/login']}>
            <Routes>
                <Route path="/login" element={<AuthProvider><Login /></AuthProvider>} />
                <Route path="/dashboard" element={<div>لوحةُ الموظفين</div>} />
                <Route path="/portal" element={<div>بوابةُ العميل</div>} />
            </Routes>
        </MemoryRouter>
    );
}

async function submitCredentials(username = 'nasr', password = 'غلط') {
    await userEvent.clear(screen.getByLabelText(/اسم المستخدم/));
    await userEvent.type(screen.getByLabelText(/اسم المستخدم/), username);
    await userEvent.type(screen.getByLabelText(/^كلمة المرور/), password);
    await userEvent.click(screen.getByRole('button', { name: 'تسجيل الدخول' }));
}

beforeEach(() => {
    localStorage.clear();
    api.defaults.headers.common = {};
    // queue الواحدِ ردٍّ لا يمسحُهُ clearMocks: من بقيَ ردٌّ في الاختبارِ السابقِ قرأَهُ
    // هذا الاختبارُ فدخلَ بلا ورقةٍ، وصارَ الفشلُ في سطرٍ بعيدٍ عن سببِه.
    vi.resetAllMocks();
});

describe('سلَّمُ الدخولِ بعدَ العثراتِ (البندُ 4.6)', () => {
    it('يرسمُ ورقةَ السؤالِ من ردِّ 400 ثم يُعيدُ رقمَها وجوابَها', async () => {
        api.post
            .mockRejectedValueOnce(rejected({
                captchaRequired: true, captchaId: 'paper-a', captcha: PAPER_A,
                expiresInSeconds: 300, stage: 'asked',
            }))
            .mockResolvedValueOnce(session);

        renderLogin();
        await submitCredentials();

        const paper = await screen.findByRole('img', { name: /سؤال التحقق/ });
        // الصورةُ data-uri لأنَّ الجوابَ svg لا رابطٌ: من وضعَ Markup في src نصّاً كُسِرَت
        // الورقةُ، ومن وضعَها في innerHTML صارتْ منفذَ HTML حقنهٌ من الخادم.
        expect(paper.getAttribute('src')).toMatch(/^data:image\/svg\+xml/);
        expect(screen.getByRole('button', { name: 'إتمام الدخول' })).toBeInTheDocument();

        await userEvent.type(screen.getByLabelText(/ناتج السؤال/), '42');
        await userEvent.click(screen.getByRole('button', { name: 'إتمام الدخول' }));

        await waitFor(() => expect(screen.getByText('لوحةُ الموظفين')).toBeInTheDocument());
        expect(api.post).toHaveBeenNthCalledWith(2, '/auth/login',
            expect.objectContaining({ username: 'nasr', password: 'غلط', captchaId: 'paper-a', captchaAnswer: '42' }));
        expect(localStorage.getItem('token')).toBe('tok-staff');
    });

    it('ورقةٌ جديدةٌ عندَ رفضِ الجوابِ لا تكرارٌ للسؤالِ الأول', async () => {
        api.post
            .mockRejectedValueOnce(rejected({
                captchaRequired: true, captchaId: 'paper-a', captcha: PAPER_A, stage: 'asked',
            }))
            .mockRejectedValueOnce(rejected({
                captchaRequired: true, captchaId: 'paper-b', captcha: PAPER_B, stage: 'retry',
            }))
            .mockResolvedValueOnce(session);

        renderLogin();
        await submitCredentials();
        await screen.findByRole('img', { name: /سؤال التحقق/ });

        await userEvent.type(screen.getByLabelText(/ناتج السؤال/), '999');
        await userEvent.click(screen.getByRole('button', { name: 'إتمام الدخول' }));

        expect(await screen.findByText(/ورقةٌ جديدةٌ/)).toBeInTheDocument();
        // الجوابُ المرفوضُ يمسحُ ما كُتِبَ: من بقيَ «999» في الحقلِ أعادَهُ وحصلَ على
        // ثالثِ عثرةٍ على ورقةٍ ماتتْ، وقُفِلَ بابُهُ قبلَ أن يجربَ إجابةً صحيحة.
        expect((screen.getByLabelText(/ناتج السؤال/) as HTMLInputElement).value).toBe('');

        await userEvent.type(screen.getByLabelText(/ناتج السؤال/), '56');
        await userEvent.click(screen.getByRole('button', { name: 'إتمام الدخول' }));

        await waitFor(() => expect(screen.getByText('لوحةُ الموظفين')).toBeInTheDocument());
        expect(api.post).toHaveBeenNthCalledWith(3, '/auth/login',
            expect.objectContaining({ captchaId: 'paper-b', captchaAnswer: '56' }));
    });

    it('تبديلُ الاسمِ يُسقطُ الورقةَ التي سُئِلَتْ لغيرِه', async () => {
        api.post.mockRejectedValue(rejected({
            captchaRequired: true, captchaId: 'paper-a', captcha: PAPER_A, stage: 'asked',
        }));

        renderLogin();
        await submitCredentials();
        await screen.findByRole('img', { name: /سؤال التحقق/ });

        await userEvent.clear(screen.getByLabelText(/اسم المستخدم/));
        await userEvent.type(screen.getByLabelText(/اسم المستخدم/), 'salim');

        expect(screen.queryByRole('img', { name: /سؤال التحقق/ })).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'تسجيل الدخول' })).toBeInTheDocument();
    });

    it('رسالةُ الخادمِ العربيةُ تبقى نصَّها حين لا ورقةَ ولا بابَ ثانياً', async () => {
        api.post.mockRejectedValueOnce({
            response: { status: 401, data: { message: 'اسمُ المستخدمِ أو كلمةُ المرورِ غيرُ صحيحين.' } },
        });

        renderLogin();
        await submitCredentials();

        expect(await screen.findByText('اسمُ المستخدمِ أو كلمةُ المرورِ غيرُ صحيحين.')).toBeInTheDocument();
        expect(screen.queryByRole('img', { name: /سؤال التحقق/ })).not.toBeInTheDocument();
        expect(localStorage.getItem('token')).toBeNull();
    });
});

describe('البابُ الثاني في الدخولِ (البندُ 4.5)', () => {
    it('كلمةٌ صحيحةٌ بلا توكنٍ تفتحُ حقولَ الرمزِ لا الشاشةَ الفارغة', async () => {
        api.post
            .mockResolvedValueOnce({
                data: {
                    data: {
                        twoFactorRequired: true, method: 'totp', challenge: 'chal-1',
                        expiresInSeconds: 300,
                        message: 'أدخلْ رمزَ التوثيقِ من تطبيقِ الجوال، أو رمزَ استرجاعٍ من عُهدتِك.',
                    },
                },
            })
            .mockResolvedValueOnce(session);

        renderLogin();
        await submitCredentials('nasr', 'صح');

        expect(await screen.findByLabelText(/رمز التطبيق أو الاسترجاع/)).toBeInTheDocument();
        // لا جلسةَ قبلَ الرمزِ: لو خُزِّنَ توكنٌ هنا لكانَ البابُ الثاني زينةً.
        expect(localStorage.getItem('token')).toBeNull();

        await userEvent.type(screen.getByLabelText(/رمز التطبيق أو الاسترجاع/), '123456');
        await userEvent.click(screen.getByRole('button', { name: 'تحقّق من الرمز' }));

        await waitFor(() => expect(screen.getByText('لوحةُ الموظفين')).toBeInTheDocument());
        expect(api.post).toHaveBeenNthCalledWith(2, '/auth/2fa/verify', { challenge: 'chal-1', code: '123456' });
        expect(localStorage.getItem('token')).toBe('tok-staff');
    });

    it('رمزٌ مرفوضٌ يبقي الشاشةَ على طلبِ الرمزِ ولا يعيدُ الاسمَ والكلمة', async () => {
        api.post
            .mockResolvedValueOnce({
                data: { data: { twoFactorRequired: true, challenge: 'chal-2', message: 'أدخلْ رمزَ التوثيقِ.' } },
            })
            .mockRejectedValueOnce({ response: { status: 401, data: { message: 'لم يُقبَلِ الرمزُ.' } } });

        renderLogin();
        await submitCredentials();
        await screen.findByLabelText(/رمز التطبيق أو الاسترجاع/);

        await userEvent.type(screen.getByLabelText(/رمز التطبيق أو الاسترجاع/), '000000');
        await userEvent.click(screen.getByRole('button', { name: 'تحقّق من الرمز' }));

        expect(await screen.findByText('لم يُقبَلِ الرمزُ.')).toBeInTheDocument();
        // الورقةُ بائتةٌ بعدَ 401، فلا معنى لشاشةٍ تطلبُ رمزاً على طلبٍ مات: يعودُ لبدايتِه.
        expect(screen.queryByLabelText(/رمز التطبيق أو الاسترجاع/)).not.toBeInTheDocument();
        expect(screen.getByLabelText(/اسم المستخدم/)).toBeInTheDocument();
    });

    it('بوابةُ العملاءِ لا ترسلُ اسمَ موظفٍ إلى بابٍ يحرقُ حدَّ المحاولات', async () => {
        api.post.mockResolvedValueOnce({
            data: { data: { token: 'tok-client', user: { id: 3, username: 'ab', fullName: 'أبو', type: 'client', permissions: [] } } },
        });

        renderLogin();
        await userEvent.click(screen.getByRole('tab', { name: 'العملاء' }));
        await submitCredentials('ab', 'صح');

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/auth/client/login',
            expect.objectContaining({ username: 'ab' })));
        expect(api.post).not.toHaveBeenCalledWith('/auth/login', expect.anything());
        // بوابةُ العميلِ تفتحُ /portal لا /dashboard: من خلطَ المسارينِ في الردِّ رأى
        // العميلُ لوحةَ الموظفين فارغةً بدلَ فاتورتِه.
        expect(await screen.findByText('بوابةُ العميل')).toBeInTheDocument();
    });
});
