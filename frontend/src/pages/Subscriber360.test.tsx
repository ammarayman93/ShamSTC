import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Subscriber360 from './Subscriber360';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: auth.isAdmin, hasPermission: () => false }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn() }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));

// بيانات مصطنعة بالكامل؛ تبقى مكوّنات MUI وأيقونة المشترك حقيقية عند العرض.
const overview = {
    client: { id: 7, username: 'subscriber-fixture-7', fullName: 'مشترك تجريبي' },
    subscription: {
        id: 17, planName: 'باقة تجريبية', planSpeed: '10M/10M',
        isActive: true, daysRemaining: 12,
    },
    reseller: null,
    invoices: [{ id: 27, invoiceNumber: 'LOCAL-007', total: 1000, isPaid: true }],
    payments: [],
    tickets: [],
    cpes: [],
    addresses: [],
};
const overviewRequest = vi.fn();

const overviewBound = { ...overview, client: { ...overview.client, mikroTikServerId: 3 } };
const offline = { isOnline: false, onlineUnknown: false };
const online = { isOnline: true, onlineUnknown: false };

// كلُّ طلبٍ مسمّى، وغيرُ المسمّى يسقط: الرحلةُ التي تمرُّ بصمتٍ عبر endpoint منسيِّ
// لا تُخبِرُ أنَّ البطاقةَ لم تسألْ أحداً.
function stubRequests(live: any, card: any = overview) {
    overviewRequest.mockReset().mockResolvedValue({ data: { data: card } });
    api.get.mockReset().mockImplementation((url: string) => {
        if (url === '/subscribers/7/overview') return overviewRequest();
        if (url === '/clients/7/live-stats') return Promise.resolve({ data: { data: live } });
        if (url === '/radius/speed-boosts') return Promise.resolve({ data: { data: { data: [] } } });
        if (url === '/radius/speed-boosts/active/7') return Promise.resolve({ data: { data: null } });
        throw new Error(`طلب GET غير متوقع: ${url}`);
    });
}

function mount() {
    return render(
        <MemoryRouter initialEntries={['/clients/7/overview']}>
            <Routes>
                <Route path="/clients/:id/overview" element={<Subscriber360 />} />
                <Route path="/clients" element={<div>قائمة المشتركين التجريبية</div>} />
            </Routes>
        </MemoryRouter>,
    );
}

describe('بطاقة المشترك — حالات عرض محلية', () => {
    beforeEach(() => {
        auth.isAdmin = false;
        stubRequests(online);
    });

    it('يعرض البطاقة المحمّلة وأيقونة المشترك الحقيقية بدلاً من السقوط عند العرض', async () => {
        mount();

        expect(screen.getByRole('progressbar')).toBeInTheDocument();
        expect(await screen.findByRole('heading', { name: 'مشترك تجريبي' })).toBeInTheDocument();
        expect(screen.getByTestId('PersonIcon').tagName.toLowerCase()).toBe('svg');
        expect(screen.getByText('subscriber-fixture-7')).toBeInTheDocument();
        expect(screen.getByText('باقة تجريبية')).toBeInTheDocument();
        expect(screen.getByText('LOCAL-007')).toBeInTheDocument();
        expect(screen.queryByRole('alert')).not.toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/subscribers/7/overview');
        expect(api.get).toHaveBeenCalledWith('/clients/7/live-stats');
        expect(api.get).toHaveBeenCalledTimes(2);
    });

    it('يعرض غياب البيانات ويتيح الرجوع إلى قائمة المشتركين', async () => {
        overviewRequest.mockResolvedValue({ data: { data: null } });
        const user = userEvent.setup();
        mount();

        expect(await screen.findByRole('alert')).toHaveTextContent('لا توجد بيانات');
        expect(screen.queryByTestId('PersonIcon')).not.toBeInTheDocument();
        expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: 'رجوع لقائمة المشتركين' }));
        expect(screen.getByText('قائمة المشتركين التجريبية')).toBeInTheDocument();
    });

    it.each([
        { status: 404, message: 'لم يتم العثور على هذا المشترك' },
        { status: 403, message: 'لا تملك صلاحية عرض بطاقة المشترك' },
        { status: 500, message: 'فشل تحميل البطاقة' },
    ])('يعرض رسالة عربية عند فشل تحميل البطاقة بالحالة $status', async ({ status, message }) => {
        overviewRequest.mockRejectedValue({ response: { status } });
        mount();

        expect(await screen.findByRole('alert')).toHaveTextContent(message);
        expect(screen.queryByRole('progressbar')).not.toBeInTheDocument();
        expect(screen.queryByTestId('PersonIcon')).not.toBeInTheDocument();
        expect(screen.queryByText('لا توجد بيانات')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'رجوع لقائمة المشتركين' })).toBeEnabled();
    });
});

// الربطُ في البطاقةِ ليسَ هو القدرةَ على التحكّمِ: الخلفيةُ تفصلُ من راوترِ الجلسةِ
// الحيّةِ وتُبلِغُ الحدَّ في RADIUS بغيرِ ربطٍ، فالشاشَةُ التي تُطفِئُ الأزرارَ عندَ
// غيابِ رقمِ السيرفرِ تمنعُ عملاً قادراً وتُخبِرُ المشغّلَ أنَّ المشترك خارجٌ وهو يسحبُ.
describe('بوّابةُ التحكّمِ في بطاقةِ المشتركِ — الجلسةُ الحيّةُ تكفي', () => {
    beforeEach(() => {
        auth.isAdmin = true;
        api.post.mockReset().mockResolvedValue({ data: { data: { message: 'تم إرسال طلب الفصل' } } });
    });

    it('يفتح الفصلَ لمشترِكٍ بلا ربطٍ وجلسةٌ حيّةٌ، ويطلبُ بلا معرّفِ جهازٍ', async () => {
        stubRequests(online);
        const user = userEvent.setup();
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        await user.click(screen.getByRole('button', { name: 'فصل' }));

        expect(api.post).toHaveBeenCalledWith('/device-control/disconnect', {
            username: 'subscriber-fixture-7',
            mikroTikDeviceId: null,
        });
    });

    it('يحفظُ معرّفَ السيرفرِ المرتبطِ في الطلبِ حين يكون الربطُ موجوداً', async () => {
        stubRequests(online, overviewBound);
        const user = userEvent.setup();
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        await user.click(screen.getByRole('button', { name: 'فصل' }));

        expect(api.post).toHaveBeenCalledWith('/device-control/disconnect', {
            username: 'subscriber-fixture-7',
            mikroTikDeviceId: 3,
        });
    });

    it('يُطفِئُ الفصلَ عندَ لا ربطِ ولا جلسةٍ، ولا يُطفِئُ تغييرَ السرعةِ', async () => {
        stubRequests(offline);
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        expect(screen.getByRole('button', { name: 'فصل' })).toBeDisabled();
        expect(screen.getByRole('button', { name: 'تغيير السرعة' })).toBeEnabled();
    });

    it('يسمّي موضعَ كتابةِ الحدِّ في نافذةِ السرعةِ عندَ غيرِ المربوطِ ذي الجلسةِ', async () => {
        stubRequests(online);
        const user = userEvent.setup();
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        await user.click(screen.getByRole('button', { name: 'تغيير السرعة' }));

        expect(await screen.findByText(
            'يُعلَنُ البروفيلُ في RADIUS ويُقطَعُ راوترُ الجلسةِ الحيّةِ؛ البطاقةُ غيرُ مربوطةٍ بسيرفرٍ.',
        )).toBeInTheDocument();
    });
});

// −78 dBm عندَ برجٍ أُجيبَ عنهُ قبلَ دقيقةٍ غيرُ −78 عندَ برجٍ قياسُهُ من ثلاثةِ
// أيامٍ؛ البطاقةُ التي تعرضُ الإشارةَ وحدَها تُقنعُ القارئَ أنَّ الرقمَ الآنَ.
describe('بطاقةُ المشتركِ — قياسُ البرجِ منسوبٌ إلى صاحبِهِ', () => {
    beforeEach(() => {
        auth.isAdmin = false;
    });

    it('يعرضُ حالةَ البرجِ وعمرَ آخرِ قراءةٍ فعليةٍ معَ أجهزةِ المشتركِ', async () => {
        stubRequests(online, {
            ...overview,
            cpes: [{
                id: 3, model: 'Rocket M', macAddress: 'AA:BB:CC:DD:EE:FF',
                signalLevel: -78, lastSeenAt: '2026-12-23T09:50:00', towerName: 'برجُ المرجِ',
            }],
            towers: [{
                id: 5, name: 'برجُ المرجِ',
                telemetry: {
                    state: 'Unreachable', lastReadingAt: '2026-12-21T09:00:00', ageMinutes: 3960,
                    source: 'NAS', routerCount: 1, routersOnline: 0, liveMetricRouters: 0,
                },
            }],
        });
        const user = userEvent.setup();
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        await user.click(screen.getByRole('tab', { name: /أجهزة وعناوين/ }));

        expect(await screen.findByText('الأبراجُ التي تقيسُ هذا المشتركَ')).toBeInTheDocument();
        expect(screen.getByText('منقطعٌ')).toBeInTheDocument();
        expect(screen.getByText('آخرُ قراءةٍ قبلَ 3 أيام · الراوترُ')).toBeInTheDocument();
        expect(screen.getByText('راوتراتٌ حيةٌ 0/1')).toBeInTheDocument();
        expect(screen.getAllByText('برجُ المرجِ')).toHaveLength(2);
    });

    it('يقولُ لا برجَ مربوطاً بدلَ أن يدَّعيَ قياساً', async () => {
        stubRequests(online);
        const user = userEvent.setup();
        mount();
        await screen.findByRole('heading', { name: 'مشترك تجريبي' });

        await user.click(screen.getByRole('tab', { name: /أجهزة وعناوين/ }));

        expect(await screen.findByText('الأبراجُ التي تقيسُ هذا المشتركَ')).toBeInTheDocument();
        expect(screen.getByText('لا برجَ مربوطاً بأجهزةِ هذا المشتركِ — الإشارةُ بلا مصدرٍ يُعرَفُ عمرُها.'))
            .toBeInTheDocument();
        expect(screen.queryByText('متصلٌ')).toBeNull();
    });
});
