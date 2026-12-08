import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Plans from './Plans';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: true }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        isAdmin: auth.isAdmin,
        hasPermission: () => auth.isAdmin,
        hasAnyPermission: () => auth.isAdmin,
    }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(() => Promise.resolve(true)) }));

interface Row {
    id: number;
    name: string;
    speed: string;
    price: number;
    durationDays: number;
    isActive: boolean;
    sortOrder: number;
    quotaGB: number | null;
}

const HEAD = (): Row => ({ id: 11, name: 'باقةُ الرأسِ', speed: '10M/40M', price: 60000, durationDays: 30, isActive: true, sortOrder: 1, quotaGB: null });
const MIDDLE = (): Row => ({ id: 12, name: 'باقةُ الوسطِ', speed: '8M/32M', price: 50000, durationDays: 30, isActive: true, sortOrder: 2, quotaGB: 200 });
const TAIL = (): Row => ({ id: 13, name: 'باقةُ الذيلِ', speed: '5M/20M', price: 40000, durationDays: 30, isActive: false, sortOrder: 3, quotaGB: null });

// القائمةُ الحيّةُ التي يرجعُ بها «GET /plans»: ما يقرّرُهُ الخادمُ في الجوابِ هو
// ما يجبُ أن تراه الشاشةُ، لا ما ظنَّتْهُ قبلَ الطلبِ.
let listing: Row[];

type Post = (url: string, body: unknown, config?: { params?: Record<string, unknown> }) => Promise<unknown>;

function mount(post?: Post) {
    api.get.mockImplementation((url: string) => {
        if (url === '/plans') return Promise.resolve({ data: { success: true, data: listing } });
        throw new Error(`unexpected GET ${url}`);
    });
    api.post.mockImplementation((url: string, body: unknown, config?: { params?: Record<string, unknown> }) =>
        post ? post(url, body, config) : Promise.reject(new Error(`unexpected POST ${url}`)),
    );
    api.put.mockResolvedValue({ data: { success: true, data: {} } });
    return render(<Plans />);
}

function seat(planName: string) {
    return screen.getByText(planName).closest('tr') as HTMLElement;
}

describe('Plans — المقعدُ والحالةُ في الشاشةِ', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        auth.isAdmin = true;
        listing = [HEAD(), MIDDLE(), TAIL()];
    });

    it('numbers every plan by the seat the server sent and shuts the arrows that fall off the edge', async () => {
        mount();

        await screen.findByText('باقةُ الرأسِ');
        expect(within(seat('باقةُ الرأسِ')).getByText('1')).toBeInTheDocument();
        expect(within(seat('باقةُ الوسطِ')).getByText('2')).toBeInTheDocument();
        expect(within(seat('باقةُ الذيلِ')).getByText('3')).toBeInTheDocument();

        expect(screen.getByRole('button', { name: 'تصعيدُ باقةُ الرأسِ' })).toBeDisabled();
        expect(screen.getByRole('button', { name: 'إنزالُ باقةُ الذيلِ' })).toBeDisabled();
        expect(screen.getByRole('button', { name: 'إنزالُ باقةُ الوسطِ' })).toBeEnabled();
    });

    it('asks the server to move a plan, then re-reads the list instead of trusting its own arithmetic', async () => {
        const user = userEvent.setup();
        mount(async (url) => {
            if (url === '/plans/12/move') {
                listing = [HEAD(), TAIL(), MIDDLE()];
                return {
                    data: {
                        success: true,
                        data: { moved: true, rank: 3, total: 3, message: 'انتقلت «باقةُ الوسطِ» من مقعدِ 2 إلى 3 — والقائمةُ الآنَ 1 إلى 3.' },
                    },
                };
            }
            throw new Error(`unexpected POST ${url}`);
        });

        await user.click(await screen.findByRole('button', { name: 'إنزالُ باقةُ الوسطِ' }));

        expect(await screen.findByText(/انتقلت/)).toBeInTheDocument();
        expect(api.post).toHaveBeenCalledWith('/plans/12/move', null, { params: { direction: 'down' } });
        await waitFor(() => expect(within(seat('باقةُ الوسطِ')).getByText('3')).toBeInTheDocument());
        expect(within(seat('باقةُ الذيلِ')).getByText('2')).toBeInTheDocument();
        expect(api.get).toHaveBeenCalledTimes(2);
    });

    // الكاتبُ الواحدُ: الزرُّ وحدهُ يمسُّ الحالةَ، فلو مرَّتِ البطاقةُ بها لَنُكِسَ
    // قرارُ مَن أطفأَ باقةً قبلَ أن يحفظَ زميلُهُ سعراً جديداً.
    it('toggles the plan through its own endpoint and never PUTs the card', async () => {
        const user = userEvent.setup();
        mount(async (url) => {
            if (url === '/plans/11/active') {
                listing = [{ ...HEAD(), isActive: false }, MIDDLE(), TAIL()];
                return {
                    data: {
                        success: true,
                        data: {
                            changed: true,
                            isActive: false,
                            liveSubscriptions: 42,
                            message: 'أُطفئت «باقةُ الرأسِ»: لا تُباعُ ولا تُجدَّدُ بها بطاقةٌ جديدةٌ، و42 اشتراكاً حيّاً بقيَ على حالِهِ حتى ينتهيَ وقتُهُ.',
                        },
                    },
                };
            }
            throw new Error(`unexpected POST ${url}`);
        });

        await user.click(await screen.findByRole('checkbox', { name: 'حالةُ باقةُ الرأسِ' }));

        expect(await screen.findByText(/42 اشتراكاً/)).toBeInTheDocument();
        expect(api.post).toHaveBeenCalledWith('/plans/11/active', null, { params: { value: false } });
        expect(api.put).not.toHaveBeenCalled();
        await waitFor(() => expect(screen.getByRole('checkbox', { name: 'حالةُ باقةُ الرأسِ' })).not.toBeChecked());
        expect(within(seat('باقةُ الرأسِ')).getByText('مطفأة')).toBeInTheDocument();
    });

    it('names a move the server refused as a refusal, and re-reads the seats it was wrong about', async () => {
        const user = userEvent.setup();
        mount((url) =>
            url === '/plans/12/move'
                ? Promise.reject({ response: { data: { message: 'لم يتغيّرِ الترتيبُ: قفلٌ على الجدولِ' } } })
                : Promise.reject(new Error(`unexpected POST ${url}`)),
        );

        await user.click(await screen.findByRole('button', { name: 'إنزالُ باقةُ الوسطِ' }));

        expect(await screen.findByText(/لم يتغيّرِ الترتيبُ/)).toBeInTheDocument();
        expect(screen.queryByText(/انتقلت/)).not.toBeInTheDocument();
        await waitFor(() => expect(api.get).toHaveBeenCalledTimes(2));
    });

    it('refuses to sell an unanswered switch as saved', async () => {
        const user = userEvent.setup();
        mount((url) =>
            url === '/plans/11/active'
                ? Promise.resolve({ data: { success: true, data: {} } })
                : Promise.reject(new Error(`unexpected POST ${url}`)),
        );

        await user.click(await screen.findByRole('checkbox', { name: 'حالةُ باقةُ الرأسِ' }));

        expect(await screen.findByText(/لم يُجبِ الخادمُ عن الحالةِ/)).toBeInTheDocument();
        expect(screen.queryByText(/أُطفئت/)).not.toBeInTheDocument();
    });

    it('shows a non-admin the ordering but gives no hand on it', async () => {
        auth.isAdmin = false;
        mount();

        await screen.findByText('باقةُ الوسطِ');
        expect(within(seat('باقةُ الوسطِ')).getByText('2')).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: /تصعيدُ/ })).not.toBeInTheDocument();
        expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
    });

    it('sends price and speed from the edit card — never the seat, never the switch', async () => {
        const user = userEvent.setup();
        mount();

        await screen.findByText('باقةُ الرأسِ');
        await user.click(within(seat('باقةُ الرأسِ')).getByRole('button', { name: 'تعديل' }));
        await user.click(await screen.findByRole('button', { name: 'تحديث' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
        const body = api.put.mock.calls[0][1] as Record<string, unknown>;
        expect(Object.keys(body).sort()).toEqual(['durationDays', 'name', 'price', 'quotaGB', 'speed']);
        expect(api.put.mock.calls[0][0]).toBe('/plans/11');
    });
});
