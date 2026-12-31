import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioDevices from './RadioDevices';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

// «تعذّرَ الوصولُ» على علبةٍ حيّةٍ تكذبُ على المشغّلِ مرّتينِ: تُرسلُهُ إلى السطحِ
// بحثاً عن عطلٍ وهوَ في خانتَينِ من نموذجٍ، وتُبقي الخطأَ مكتوباً في البطاقةِ بعدَ
// كلِّ جولةٍ. الشاشةُ تقولُهُ قبلَ الحفظِ، والخادمُ يرفضُهُ بعدها.
async function openNewCard() {
    render(
        <MemoryRouter initialEntries={['/radios']}>
            <RadioDevices />
        </MemoryRouter>,
    );
    await screen.findByText(/لا أجهزة مطابقة/);
    await userEvent.click(screen.getByRole('button', { name: 'جهاز جديد' }));
    return userEvent;
}

describe('RadioDevices — تضارب المنفذ مع TLS', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.get.mockImplementation((url: string) => {
            if (url === '/radios') return Promise.resolve({ data: { success: true, data: [] } });
            if (url === '/radios/gate') return Promise.resolve({ data: { success: true, data: { controlEnabled: false, reason: '' } } });
            return Promise.resolve({ data: { success: true, data: [] } });
        });
        api.post.mockResolvedValue({ data: { success: true, data: {} } });
    });

    it('refuses http on 443 and never posts the card', async () => {
        const user = await openNewCard();
        await user.type(await screen.findByLabelText('اسم يُنطق في الميدان'), 'EReini-5AC');
        // القراءةُ بعدسةٍ غيرِ متزامنةٍ لا تُخفي عيبَ الشاشةِ: لو غاب الحقلُ لَسقطَ الاختبارُ
        // بخطأِ «لم يُعثرُ على» بعد ثانيةٍ، لكنَّها لا تسقطُ من عمرِ الحقلِ تحتَ الحملِ.
        await user.type(await screen.findByLabelText('IP الإدارة'), '10.5.4.1');
        await user.type(screen.getByLabelText('المنفذ'), '443');
        await user.type(screen.getByLabelText('اسم المستخدم'), 'admin');
        await user.type(screen.getByLabelText('كلمة المرور'), 'secret');
        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        expect(await screen.findByText(/المنفذُ 443 يعملُ بـ TLS عادةً/)).toBeInTheDocument();
        expect(api.post).not.toHaveBeenCalled();
    });

    it('accepts the same card the moment TLS is switched on', async () => {
        const user = await openNewCard();
        await user.type(await screen.findByLabelText('اسم يُنطق في الميدان'), 'EReini-5AC');
        await user.type(await screen.findByLabelText('IP الإدارة'), '10.5.4.1');
        await user.type(screen.getByLabelText('المنفذ'), '443');
        await user.click(screen.getByRole('checkbox', { name: 'TLS' }));
        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith('/radios',
            expect.objectContaining({ port: 443, useTls: true })));
        expect(screen.queryByText(/تعارضُ منفذٍ/)).not.toBeInTheDocument();
    });

    it('names the opposite clash: https written onto port 80', async () => {
        const user = await openNewCard();
        await user.type(await screen.findByLabelText('اسم يُنطق في الميدان'), 'Einsham1/4');
        await user.type(await screen.findByLabelText('IP الإدارة'), '10.1.4.1');
        await user.type(screen.getByLabelText('المنفذ'), '80');
        await user.click(screen.getByRole('checkbox', { name: 'TLS' }));
        await user.click(screen.getByRole('button', { name: 'حفظ' }));

        expect(await screen.findByText(/المنفذُ 80 يقدّم صفحةً بلا TLS/)).toBeInTheDocument();
        expect(api.post).not.toHaveBeenCalled();
    });
});
