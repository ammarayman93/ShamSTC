import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import AuthAuditPanel from './AuthAuditPanel';

// الشاشةُ تقرأُ البابَ كما يقرّرُهُ الخادمُ، فلا تُختبَرُ هنا ذائقةُ المصمّمِ بل
// عقدُ الصلاحيّة: زرٌّ يظنُّ الموظفُ أنَّهُ يفتحُ قفلَ زميلٍ دعوةٌ يعرفُ الحارسُ
// أنَّها ستُردُّ 403، وزرٌّ يُطفَأُ حيثُ يُسمَحُ يُبقي الموظفَ حبيسَ ستِّ دقائقَ
// وهو يملكُ المفتاح. لذا تُزرَعُ الرايتان معاً — موظفٌ وعميلٌ — ويُقاسُ ما نُفِّذَ
// لا ما نُوِيَ.
const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), delete: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false, allowed: true }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        hasAnyPermission: () => auth.allowed,
        isAdmin: auth.isAdmin,
    }),
}));

// النصُّ يُؤخَذُ من الشيفرةِ نفسِها لا من يدِ كاتبِ الاختبارِ: التنوينُ تحتَ النونِ
// يكسرُ التطابقَ الحرفيَّ، فلو حُرِّفَ حرفٌ لسقطَ الاختبارُ لا لمرَّ خِلبةً.
const UNLOCK_PREFIX = 'فكّ قفل ';
const STAFF_LOCK = 'أقفالُ حسابات الموظفين يفتحُها مديرُ النظامِ وحدَهُ.';
const DOOR_REFUSAL = 'فكّ قفل حسابات الموظفين متاح لمدير النظام فقط';

const LOCKS_PANEL = 'مقفول الآن';

const locksPayload = (locks: unknown[]) => ({
    data: {
        data: {
            items: [],
            total: 0,
            kinds: [],
            byAction: [],
            byOutcome: [],
            summary: { logins: 4, failures: 11, locked: 2, locksRaised: 1, throttled: 0 },
            locks,
            atRisk: [],
        },
    },
});

const staffLock = { accountType: 'user', username: 'boss_a', attempts: 8, minutesLeft: 13, lastIp: '10.200.0.9' };
const clientLock = { accountType: 'client', username: 'client_b', attempts: 9, minutesLeft: 11 };

const panelButtons = async () => {
    const panel = await screen.findByText(LOCKS_PANEL);
    const card = panel.closest('.MuiPaper-root') as HTMLElement;
    return within(card)
        .getAllByRole('button')
        .map((b) => b.getAttribute('aria-label') ?? b.textContent ?? '')
        .filter((label) => label.startsWith(UNLOCK_PREFIX))
        .sort();
};

beforeEach(() => {
    auth.isAdmin = false;
    auth.allowed = true;
    api.get.mockResolvedValue(locksPayload([staffLock, clientLock]));
    api.post.mockResolvedValue({ data: { message: 'فُتحَ القفل' } });
});

describe('بوابةُ فكِّ القفلِ في لوحةِ التدقيقِ', () => {
    it('موظفٌ بلا رتبةِ مديرٍ: يفتحُ قفلَ العميلِ ولا يُعرَضُ لهُ قفلُ الموظفِ', async () => {
        render(<AuthAuditPanel />);

        expect(await panelButtons()).toEqual([`${UNLOCK_PREFIX}client_b`]);
        expect(screen.getByText(STAFF_LOCK)).toBeInTheDocument();
        expect(api.post).not.toHaveBeenCalled();
    });

    it('مديرُ النظامِ: لا captionَ ولا صفٌّ يُحجبُ عنهُ', async () => {
        auth.isAdmin = true;
        render(<AuthAuditPanel />);

        expect(await panelButtons()).toEqual([`${UNLOCK_PREFIX}boss_a`, `${UNLOCK_PREFIX}client_b`]);
        expect(screen.queryByText(STAFF_LOCK)).toBeNull();
    });

    it('بلا صلاحيةِ التنفيذِ: لا زرَّ ولا سطرَ تفسيرٍ — البابُ مغلقٌ لا مُوصًى عليهِ', async () => {
        auth.allowed = false;
        render(<AuthAuditPanel />);

        expect(await panelButtons()).toEqual([]);
        expect(screen.queryByText(STAFF_LOCK)).toBeNull();
        expect(api.post).not.toHaveBeenCalled();
    });

    it('النقرُ على قفلِ العميلِ يسألُ البابَ بنوعِ الحسابِ واسمِهِ ثمَّ يُعيدُ القراءةَ', async () => {
        render(<AuthAuditPanel />);
        const button = await screen.findByRole('button', { name: `${UNLOCK_PREFIX}client_b` });

        await userEvent.click(button);

        expect(api.post).toHaveBeenCalledTimes(1);
        expect(api.post.mock.calls[0][0]).toBe('/audit/auth/unlock');
        expect(api.post.mock.calls[0][2]).toEqual({ params: { accountType: 'client', username: 'client_b' } });
        await expect(screen.findByText('فُتحَ القفل')).resolves.toBeInTheDocument();
        await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));
    });

    it('الرفضُ الحيُّ من البابِ يظهرُ نصَّ الخادمَ لا رسالةَ نجاحٍ مُفترَضةٍ', async () => {
        auth.isAdmin = true;
        api.post.mockRejectedValue({ response: { status: 403, data: { message: DOOR_REFUSAL } } });
        render(<AuthAuditPanel />);

        await userEvent.click(await screen.findByRole('button', { name: `${UNLOCK_PREFIX}boss_a` }));

        const alert = await screen.findByRole('alert');
        expect(alert).toHaveTextContent(DOOR_REFUSAL);
        expect(screen.queryByText('فُتحَ القفل')).toBeNull();
        // لا إعادةَ قراءةَ بعدَ الرفضِ: القفلُ باقٍ والشاشةُ لا تكذبُ على صاحبِها.
        expect(api.get).toHaveBeenCalledTimes(1);
    });

    it('لا صفَّ موظفٍ مقفولاً: لا سطرَ تفسيرٍ — الشاشةُ لا تعظُ بلا سببٍ', async () => {
        api.get.mockResolvedValue(locksPayload([clientLock]));
        render(<AuthAuditPanel />);

        expect(await panelButtons()).toEqual([`${UNLOCK_PREFIX}client_b`]);
        expect(screen.queryByText(STAFF_LOCK)).toBeNull();
    });
});
