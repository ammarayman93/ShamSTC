import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import TwoFactorSetup from './TwoFactorSetup';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

const SECRET = 'JBSWY3DPEHPK3PXP';
const URI = `otpauth://totp/ShamSTC:nasr?secret=${SECRET}&issuer=ShamSTC&digits=6&period=30`;
const NEW_CODES = ['K7QM2-9XTBA', 'W3RD8-LP5MZ', 'H6TY4-NB2QV'];

const statusBody = (enabled: boolean, remaining: number) => ({
    data: {
        data: {
            enabled,
            enabledAt: enabled ? '2026-12-22T09:15:00' : null,
            recoveryRemaining: remaining,
            recoveryTotal: 10,
            issuer: 'ShamSTC',
        },
    },
});

/**
 * الحالةُ تُقرَأُ من المخدَمِ بعدَ كلِّ كتابةٍ، فالوهمُ هنا أن تبقى القراءةُ ثابتةً:
 * من جمَّدَ «مُفعَّل» في mock واحدٍ راحَ اختبارُ الإلغاءِ يفشلُ لأنَّ الشاشةَ سألتْ صدقاً.
 */
let statusPayload = statusBody(false, 0);
let reads = 0;

beforeEach(() => {
    statusPayload = statusBody(false, 0);
    reads = 0;
    api.get.mockImplementation(async (url: string) => {
        if (url !== '/auth/2fa/status') throw new Error('مسارٌ غيرُ متوقع: ' + url);
        reads += 1;
        return statusPayload as any;
    });
});

describe('تفعيلُ البابِ الثاني (البندُ 4.5)', () => {
    it('بدءُ التفعيلِ يُظهرُ QR والسرَّ، والتأكيدُ يعرضُ الرموزَ مرةً واحدة', async () => {
        api.post
            .mockResolvedValueOnce({ data: { data: { secret: SECRET, uri: URI, issuer: 'ShamSTC' } } })
            .mockImplementation(async (url: string) => {
                if (url === '/auth/2fa/setup/confirm') {
                    statusPayload = statusBody(true, 10);
                    return { data: { data: { codes: NEW_CODES, recoveryRemaining: 10 } } };
                }
                throw new Error('مسارٌ غيرُ متوقع: ' + url);
            });

        const { container } = render(<TwoFactorSetup />);

        expect(await screen.findByText('غيرُ مُفعَّل')).toBeInTheDocument();
        await userEvent.click(screen.getByRole('button', { name: /بدءُ التفعيل/ }));

        expect(await screen.findByTitle('رمزُ QR للتطبيقِ المصادق')).toBeInTheDocument();
        // السرُّ يُعرضُ نصّاً لأنَّ بعضَ التطبيقاتِ لا تقبلُ المسحَ؛ أمّا uri فلا يُعرضُ
        // لأنَّهُ يحويهِ حرفيّاً، ومن نسخَ الاثنينِ معاً ضاعَ الفرقُ بينَ المفتاحِ والقيد.
        expect(screen.getByText(SECRET)).toBeInTheDocument();
        expect(container).not.toHaveTextContent(URI);

        await userEvent.type(screen.getByLabelText('رمز التطبيق الآن'), '123456');
        await userEvent.click(screen.getByRole('button', { name: /تأكيدُ التفعيل/ }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/auth/2fa/setup/confirm', { code: '123456' }));
        for (const code of NEW_CODES) expect(await screen.findByText(code)).toBeInTheDocument();

        // الشاشةُ تُعيدُ قراءةَ الحالةِ بعدَ التأكيد: من بقيتِ البطاقةُ «غيرُ مُفعَّل»
        // بعدَ نجاحٍ ظنَّ التفعيلَ كذبةً فأعادَهُ من الأول.
        await waitFor(() => expect(screen.getByText('مُفعَّل')).toBeInTheDocument());
        expect(reads).toBe(2);
    });

    it('رمزٌ خاطئٌ في التأكيدِ لا يُفعِّلُ البابَ ولا يمسحُ ورقةَ السرِّ', async () => {
        api.post
            .mockResolvedValueOnce({ data: { data: { secret: SECRET, uri: URI } } })
            .mockRejectedValueOnce({
                response: { status: 400, data: { message: 'الرمزُ غيرُ صحيح — راجعْ وقتَ الهاتفِ ثم أعدِ المحاولة.' } },
            });

        render(<TwoFactorSetup />);
        await screen.findByText('غيرُ مُفعَّل');
        await userEvent.click(screen.getByRole('button', { name: /بدءُ التفعيل/ }));
        await screen.findByTitle('رمزُ QR للتطبيقِ المصادق');

        await userEvent.type(screen.getByLabelText('رمز التطبيق الآن'), '000000');
        await userEvent.click(screen.getByRole('button', { name: /تأكيدُ التفعيل/ }));

        expect(await screen.findByText('الرمزُ غيرُ صحيح — راجعْ وقتَ الهاتفِ ثم أعدِ المحاولة.')).toBeInTheDocument();
        expect(screen.queryByText(NEW_CODES[0])).not.toBeInTheDocument();
        expect(screen.getByText('غيرُ مُفعَّل')).toBeInTheDocument();
        // السرُّ معلَّقٌ لا مُفعَّلٌ في الخادمِ عندَ الرفض، فالشاشةُ تبقى على الخطوةِ الثانيةِ
        // لتُعيدَ المحاولةَ بلا طلبِ ورقةٍ جديدةٍ تُبطلُ ما في جيبِ المستخدمِ من تطبيقٍ نصفيّ.
        expect(screen.getByLabelText('رمز التطبيق الآن')).toBeInTheDocument();
    });
});

describe('رموزُ الاسترجاعِ والإلغاء', () => {
    it('التجديدُ ببرهانٍ حيٍّ يُصدرُ عشرةً جديدةً مكانَ القديمة', async () => {
        statusPayload = statusBody(true, 3);
        api.post.mockImplementation(async (url: string, body: any) => {
            if (url !== '/auth/2fa/recovery/reset') throw new Error('مسارٌ غيرُ متوقع: ' + url);
            expect(body).toEqual({ code: '654321' });
            statusPayload = statusBody(true, 10);
            return { data: { data: { codes: NEW_CODES, recoveryRemaining: 10 } } };
        });

        render(<TwoFactorSetup />);
        expect(await screen.findByText(/3 من 10/)).toBeInTheDocument();

        await userEvent.type(screen.getByLabelText('رمز التطبيق أو رمزُ استرجاع'), '654321');
        await userEvent.click(screen.getByRole('button', { name: /تجديدُ رموزِ الاسترجاع/ }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/auth/2fa/recovery/reset', { code: '654321' }));
        for (const code of NEW_CODES) expect(await screen.findByText(code)).toBeInTheDocument();
        await waitFor(() => expect(screen.getByText(/10 من 10/)).toBeInTheDocument());
    });

    it('الإلغاءُ يحتاجُ برهاناً، وبعدهِ يعودُ الحسابُ بكلمةِ سرٍّ وحدَها', async () => {
        statusPayload = statusBody(true, 10);
        api.post.mockImplementation(async (url: string) => {
            if (url !== '/auth/2fa/disable') throw new Error('مسارٌ غيرُ متوقع: ' + url);
            statusPayload = statusBody(false, 0);
            return { data: { data: 'أُلغيَ التوثيقُ الخطويُّ، وصارَ دخولُكَ بكلمةِ سرِّك وحدَها.' } };
        });

        render(<TwoFactorSetup />);
        await screen.findByText('مُفعَّل');

        // بلا برهانٍ الزرُّ مطفأٌ: توكنٌ مسروقٌ وحدَهُ لا يفتحُ منفذَ الإلغاء،
        // فمَن سرقَ الجلسةَ لا يُرجِعُ الحسابَ إلى كلمةِ سرٍّ واحدةٍ سرّاً.
        expect(screen.getByRole('button', { name: /إلغاءُ التوثيقِ الخطويّ/ })).toBeDisabled();

        await userEvent.type(screen.getByLabelText('رمز التطبيق أو رمزُ استرجاع'), '112233');
        await userEvent.click(screen.getByRole('button', { name: /إلغاءُ التوثيقِ الخطويّ/ }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/auth/2fa/disable', { code: '112233' }));
        expect(await screen.findByText('غيرُ مُفعَّل')).toBeInTheDocument();
        expect(screen.getByRole('button', { name: /بدءُ التفعيل/ })).toBeInTheDocument();
        expect(screen.getByText('أُلغيَ التوثيقُ الخطويُّ، وصارَ دخولُكَ بكلمةِ سرِّك وحدَها.')).toBeInTheDocument();
    });

    it('عطلُ القراءةِ يُعلَنُ ولا يُترَكُ صفحةٌ بيضاء', async () => {
        api.get.mockRejectedValueOnce({ response: { status: 401, data: { message: 'لم تُقرَأْ جلسةُ الموظف.' } } });

        render(<TwoFactorSetup />);
        expect(await screen.findByText('لم تُقرَأْ جلسةُ الموظف.')).toBeInTheDocument();
    });
});
