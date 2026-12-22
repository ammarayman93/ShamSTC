import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import IpPools from './IpPools';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: true, hasPermission: () => true }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(async () => true) }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));

// المجمّعُ هنا مستوردٌ فعلاً: نافذةُ التخصيصِ ومصدرُ الراوترِ خانةٌ في البطاقةِ لا رقمٌ مخترعٌ.
const poolRow = {
    id: 9, name: 'pppoe-old', subnet: '10.42.0.0/24', gateway: '10.42.0.1', dns1: '8.8.8.8', dns2: null,
    vlanId: null, poolType: 'PPPoE', towerSiteId: null, towerName: null,
    rangeStart: '10.42.0.2', rangeEnd: '10.42.0.10', sourceRouterId: 7,
    syncedAt: '2026-12-23T09:00:00', notes: 'مستوردٌ من «/ip/pool» — المدى كما كتبَهُ الراوترُ: 10.42.0.2-10.42.0.10',
    isActive: true, total: 9, assigned: 2, reserved: 1, free: 6, usedPercent: 33.3, capacityFault: null,
};

const planRows = [
    {
        name: 'pppoe-new', ranges: '10.41.0.2-10.41.0.254', comment: 'مشتركو المزة',
        subnet: '10.41.0.0/24', rangeStart: '10.41.0.2', rangeEnd: '10.41.0.254',
        capacity: 253, spanCount: 1, status: 'new', reason: null, existingPoolId: null,
    },
    {
        name: 'pppoe-old', ranges: '10.42.0.2-10.42.0.10', comment: '',
        subnet: '10.42.0.0/24', rangeStart: '10.42.0.2', rangeEnd: '10.42.0.10',
        capacity: 9, spanCount: 1, status: 'duplicate',
        reason: 'مستوردٌ من قبلُ بالأرقامِ نفسِها في المجمّعِ #9 — لا كتابةَ', existingPoolId: 9,
    },
    {
        name: 'pppoe-split', ranges: '10.43.0.2-10.43.0.100,10.43.2.2-10.43.2.60', comment: '',
        subnet: '10.43.0.0/16', rangeStart: '10.43.0.2', rangeEnd: '10.43.2.60',
        capacity: 571, spanCount: 2, status: 'new', reason: null, existingPoolId: null,
    },
    {
        name: 'broken', ranges: 'ليس-مدى', comment: '',
        subnet: null, rangeStart: null, rangeEnd: null,
        capacity: null, spanCount: 0, status: 'invalid',
        reason: '«ليس-مدى» ليس مدىً من عنوانينِ صحيحينِ', existingPoolId: null,
    },
];

function stubGet(readFails = false) {
    api.get.mockImplementation((url: string) => {
        if (url === '/ipam/pools') return Promise.resolve({ data: { data: [poolRow] } });
        if (url === '/ipam/assignments') return Promise.resolve({ data: { data: [] } });
        if (url.startsWith('/ipam/pools/')) return Promise.resolve({ data: { data: { total: 9, assigned: 2, reserved: 1, free: 6 } } });
        if (url === '/clients/options') return Promise.resolve({ data: { data: [] } });
        if (url === '/mikrotik-devices') return Promise.resolve({ data: { data: [{ id: 7, name: 'RB5009' }] } });
        if (url === '/network/towers') return Promise.resolve({ data: { data: [{ id: 3, name: 'برجُ المزة' }] } });
        if (url === '/ipam/mikrotik/pools') {
            if (readFails) {
                return Promise.reject({
                    response: { data: { message: 'تعذّرت قراءة حِزَمِ العناوينِ من الراوتر — تحقّق من اتصال السيرفر وصلاحية القراءة' } },
                });
            }
            return Promise.resolve({
                data: {
                    data: { deviceId: 7, pools: [], plan: planRows, ready: 2, blocked: 2 },
                    message: 'قرأنا 4 حزمةً من الراوتر — لم تُكتَبْ أيُّ بيانات.',
                },
            });
        }
        throw new Error(`طلب GET غير متوقع: ${url}`);
    });
}

async function openDialog() {
    render(
        <MemoryRouter initialEntries={['/ip-pools']}>
            <IpPools />
        </MemoryRouter>,
    );
    await screen.findAllByText('pppoe-old');
    await userEvent.click(screen.getByRole('button', { name: 'استيرادٌ من الراوتر' }));
}

async function readFromRouter() {
    // الراوترُ والبرجُ معاً: الرحلةُ يجبُ أن تحملَ رقمَ العلبةِ، لا أن تسكتَ عن الافتراضي.
    await userEvent.click(await screen.findByLabelText('الراوتر'));
    await userEvent.click(await screen.findByRole('option', { name: 'RB5009' }));
    await userEvent.click(screen.getByRole('button', { name: 'قراءةُ الحِزَمِ' }));
    await screen.findByText('موجودةٌ باسمٍ مثيلٍ');
}

describe('IpPools — استيرادُ حِزَمِ العناوينِ من الراوتر', () => {
    beforeEach(() => {
        stubGet();
        api.post.mockResolvedValue({
            data: {
                data: {
                    imported: [
                        { poolId: 21, name: 'pppoe-new', subnet: '10.41.0.0/24', rangeStart: '10.41.0.2', rangeEnd: '10.41.0.254', capacity: 253, warning: null },
                        { poolId: 22, name: 'pppoe-split', subnet: '10.43.0.0/16', rangeStart: '10.43.0.2', rangeEnd: '10.43.2.60', capacity: 571, warning: 'مدى الراوتر متقطّعٌ في 2 مقاطعَ — المجمّعُ يسعُها كلَّها، والفراغاتُ بينَها لا يعبّرُ عنها نموذجُ اللوحةِ' },
                    ],
                    skipped: [{ name: 'pppoe-old', status: 'duplicate', reason: 'مستوردٌ من قبلُ بالأرقامِ نفسِها في المجمّعِ #9 — لا كتابةَ' }],
                },
                message: 'أُنشئَ 2 مجمّعاً، وجُنِّبَ 1.',
            },
        });
    });

    it('يُظهرُ البطاقةُ مجمّعاً مستورداً بنافذتِهِ ومصدرِهِ', async () => {
        render(
            <MemoryRouter initialEntries={['/ip-pools']}>
                <IpPools />
            </MemoryRouter>,
        );

        expect(await screen.findByText('من الراوتر #7')).toBeInTheDocument();
        expect(screen.getAllByText('10.42.0.2–10.42.0.10').length).toBeGreaterThan(0);
    });

    it('لا استيرادَ قبلَ القراءةِ، ثم يكتبُ ما اختارَهُ المشغّلُ دونَ غيرِهِ', async () => {
        await openDialog();

        expect(screen.getByRole('button', { name: /^استيرادُ/ })).toBeDisabled();
        expect(api.post).not.toHaveBeenCalled();

        await readFromRouter();

        expect(screen.getByText('«ليس-مدى» ليس مدىً من عنوانينِ صحيحينِ')).toBeInTheDocument();
        expect(screen.getByText('2 مقاطعَ')).toBeInTheDocument();
        // الجاهزتُتانِ منتقيتتانِ، والمجنّبتانِ لا خانةَ اختيارٍ لهما تعملُ.
        expect(screen.getByRole('checkbox', { name: 'pppoe-old غيرُ قابلةٍ للاستيراد' })).toBeDisabled();
        expect(screen.getByRole('checkbox', { name: 'broken غيرُ قابلةٍ للاستيراد' })).toBeDisabled();
        expect(screen.getByRole('checkbox', { name: 'اختيارُ pppoe-new' })).toBeChecked();

        await userEvent.click(screen.getByRole('checkbox', { name: 'اختيارُ pppoe-split' }));
        expect(screen.getByRole('checkbox', { name: 'اختيارُ pppoe-split' })).not.toBeChecked();
        await userEvent.click(screen.getByRole('checkbox', { name: 'اختيارُ pppoe-split' }));

        await userEvent.click(screen.getByRole('button', { name: 'استيرادُ 2 مجمّعاً' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
        expect(api.post).toHaveBeenCalledWith('/ipam/mikrotik/import',
            { deviceId: 7, names: ['pppoe-new', 'pppoe-split'], towerSiteId: null, poolType: 'PPPoE' },
            { timeout: 60000 });
        await waitFor(() => expect(api.get.mock.calls.filter((c: any) => c[0] === '/ipam/pools').length).toBeGreaterThan(1));
        expect(screen.queryByRole('button', { name: /^استيرادُ/ })).not.toBeInTheDocument();
    });

    it('القراءةُ الفاشلةُ تسمّي سببَها ولا تُخرِجُ جدولاً', async () => {
        stubGet(true);
        await openDialog();
        await userEvent.click(screen.getByRole('button', { name: 'قراءةُ الحِزَمِ' }));

        expect(await screen.findByText(/تعذّرت قراءة حِزَمِ العناوينِ من الراوتر/)).toBeInTheDocument();
        expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: /^استيرادُ/ })).toBeDisabled();
        expect(api.post).not.toHaveBeenCalled();
    });

    it('تحذيرُ المقاطعِ المتفرّقةِ يبقى على الشاشةِ بعدَ إغلاقِ الحوارِ', async () => {
        await openDialog();
        await readFromRouter();
        await userEvent.click(screen.getByRole('button', { name: 'استيرادُ 2 مجمّعاً' }));

        expect(await screen.findByText(/متقطّعٌ في 2 مقاطعَ/)).toBeInTheDocument();
        expect(api.post).toHaveBeenCalledTimes(1);
    });
});
