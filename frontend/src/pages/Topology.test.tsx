import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Topology from './Topology';

const api = vi.hoisted(() => ({ get: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: true, hasPermission: () => true, hasAnyPermission: () => true }),
}));
// المرصدُ هنا سؤالٌ عن الوقتِ لا عن الرقعةِ: الرحلةُ التلقائيةُ تُطفَأُ ليقاسَ النقرُ وحدَهُ.
vi.mock('../services/idlePoll', () => ({ startIdlePoll: () => () => undefined }));

const towerA = { id: 1, name: 'برجُ المرجِ', code: 'TW-1', region: 'ريف دمشق', isActive: true };
const towerB = { id: 2, name: 'برجُ عربينَ', code: 'TW-2', region: 'ريف دمشق', isActive: true };
const routers = [
    { id: 11, name: 'راوترُ المرجِ', towerId: 1, managementIp: '10.20.11.1', status: 'Online',
        cpuLoadPercent: 20, memoryUsedPercent: 40, activeSessions: 5 },
    { id: 12, name: 'راوترُ عربينَ', towerId: 2, managementIp: '10.20.12.1', status: 'Offline' },
];
const aps = [{ id: 21, name: 'نقطةُ مركزِ المرجِ', towerId: 1, ssid: 'SHAM-1', status: 'Online' }];
const cpes = Array.from({ length: 14 }, (_, i) => ({
    id: 1000 + i, clientId: i, clientUsername: `030000${i}`, accessPointId: 21, status: 'Online', signalLevel: -62,
}));
const links = [{ id: 1, name: 'المرج ← عربينَ', fromTowerId: 1, toTowerId: 2, status: 'Online', band: '60 GHz' }];

function mount() {
    api.get.mockImplementation((url: string) => {
        if (url === '/network/towers') return Promise.resolve({ data: { data: [towerA, towerB] } });
        if (url === '/network/routers') return Promise.resolve({ data: { data: routers } });
        if (url === '/network/access-points') return Promise.resolve({ data: { data: aps } });
        if (url === '/network/distribution-points') {
            return Promise.resolve({ data: { data: [{ id: 5, name: 'مركزُ المرجِ', towerSiteId: 1, boxCount: 4, clientCount: 30 }] } });
        }
        if (url === '/network/cpes') return Promise.resolve({ data: { data: cpes } });
        if (url === '/network/ptp-links') return Promise.resolve({ data: { data: links } });
        throw new Error(`طلب GET غير متوقع: ${url}`);
    });
    return render(
        <MemoryRouter>
            <Topology />
        </MemoryRouter>,
    );
}

/**
 * عدُّ العقدِ لا قراءةُ النصِ: اسمُ البرجِ يظهرُ في إطارِهِ وفي بطاقتِهِ وفي قائمةِ الفلترِ،
 * فلو عدَّدنا النصوصَ لكانَ إطارٌ واحدٌ ثلاثةَ أبراجٍ.
 */
function cards(container: HTMLElement, type: 'band' | 'station') {
    const all = [...container.querySelectorAll('.react-flow__node')] as HTMLElement[];
    return type === 'band'
        ? all.filter((n) => n.className.includes('react-flow__node-band'))
        : all.filter((n) => !n.className.includes('react-flow__node-band'));
}

describe('Topology — التبويبُ يجمعُ ويبحثُ ويصفّي', () => {
    beforeEach(() => {
        api.get.mockReset();
    });

    it('كلُّ برجٍ إطارٌ مستقلٌّ يجلسُ فيهِ راوترُهُ ونقطتُهُ وعدَدُ ما فيهِ', async () => {
        const { container } = mount();
        await screen.findByText('2/2 برج');

        expect(cards(container, 'band')).toHaveLength(2);
        // إطارانِ + برجَانِ + راوترانِ + نقطةٌ = خمسةَ بطاقاتٍ؛ لا راوترَ معلّقٌ في الفراغِ.
        expect(cards(container, 'station')).toHaveLength(5);
        const bands = cards(container, 'band').map((b) => b.textContent);
        expect(bands.some((t) => t?.includes('برجُ المرجِ') && t.includes('1 راوتر')
            && t.includes('1 نقطة وصول') && t.includes('0 مشترك'))).toBe(true);
        expect(bands.some((t) => t?.includes('برجُ عربينَ') && t.includes('1 نقطة وصول'))).toBe(false);
        // مركزُ التوزيعِ رقعةٌ لا عقدةٌ: يُعدُّ في إطارِهِ لأنَّ الدرجَ درجُ أجهزةٍ لا مراكزَ.
        expect(bands.some((t) => t?.includes('1 نقاط توزيع'))).toBe(true);
        expect(screen.getByText('1/1 نقطة وصول')).toBeInTheDocument();
        expect(screen.queryByText('مشترك')).toBeNull();
    });

    it('البحثُ في الاسمِ يُبقي المطابقَ ويطرحُ سواهُ بلا رحلةِ شبكةٍ جديدةٍ', async () => {
        const user = userEvent.setup();
        const { container } = mount();
        await screen.findByText('2/2 برج');
        const before = api.get.mock.calls.length;

        await user.type(screen.getByLabelText('بحث في الشبكة'), 'عربين');

        // إطارُ المرجِ كلُّهُ يزولُ، فلا بطاقةَ راوترٍ تُقرأُ خارجَ برجِها.
        await screen.findByText('1/2 برج');
        expect(screen.queryByText('راوترُ المرجِ')).toBeNull();
        expect(screen.getByText('راوترُ عربينَ')).toBeInTheDocument();
        expect(cards(container, 'band')).toHaveLength(1);
        expect(cards(container, 'station')).toHaveLength(2);
        expect(api.get).toHaveBeenCalledTimes(before);
    });

    it('فلترُ الحالةِ يفصلُ المنقطعَ عن الحيِّ، وفلترُ البرجِ يحصرُ الرقعةَ', async () => {
        const user = userEvent.setup();
        const { container } = mount();
        await screen.findByText('2/2 برج');

        await user.click(screen.getByRole('button', { name: 'منقطع' }));
        // المنقطعُ راوترٌ واحدٌ، فبرجُهُ يُرسَمُ لأنَّ فيهِ مطابقةً، وبرجُ المرجِ يخفتُ كلّيّاً.
        await screen.findByText('1/2 راوتر');
        expect(screen.getByText('1/2 برج')).toBeInTheDocument();
        expect(screen.queryByText('راوترُ المرجِ')).toBeNull();
        expect(screen.queryByText('نقطةُ مركزِ المرجِ')).toBeNull();
        expect(cards(container, 'band')).toHaveLength(1);

        await user.click(screen.getByRole('button', { name: 'الكل' }));
        await screen.findByText('2/2 راوتر');

        await user.click(screen.getByRole('combobox', { name: 'فلتر البرج' }));
        const option = await within(screen.getByRole('listbox')).findByText('برجُ عربينَ');
        await user.click(option);
        await screen.findByText('1/2 برج');
        expect(screen.queryByText('راوترُ المرجِ')).toBeNull();
    });

    it('طبقتا المشتركين وPTP تُجلبانِ عند الطلبِ وتخفيانِ بالسقفِ عدداً مسمّىً', async () => {
        const user = userEvent.setup();
        const { container } = mount();
        await screen.findByText('2/2 برج');
        expect(api.get).not.toHaveBeenCalledWith('/network/cpes', expect.anything());
        expect(api.get).not.toHaveBeenCalledWith('/network/ptp-links');

        await user.click(screen.getByRole('checkbox', { name: 'أجهزة المشتركين' }));
        expect(api.get).toHaveBeenCalledWith('/network/cpes', { params: { pageSize: 1000 } });
        // السقفُ الافتراضيُّ 12 لأربعةَ عشرَ جهازاً على نقطةٍ واحدةٍ: المخفيُّ عددٌ مسمّىٌّ،
        // لا فراغٌ يُقرأُ «لا مشتركينَ»، ولا ضفيرةُ خطوطٍ تحتَ نقطةٍ واحدةٍ.
        await screen.findByText('12/14 مشترك');
        expect(await screen.findByText('أُخفيَ 2 جهازاً بسقفِ العرضِ — ارفَعِ السقفَ أو ابحثْ عن اسمِهِ.'))
            .toBeInTheDocument();
        // اثنتا عشرةَ بطاقةَ مشتركٍ فوقَ البرجينِ والراوترينِ والنقطةِ: السقفُ يُطبقُ فعلاً.
        expect(cards(container, 'station')).toHaveLength(17);

        await user.click(screen.getByRole('checkbox', { name: 'وصلات PTP' }));
        expect(api.get).toHaveBeenCalledWith('/network/ptp-links');
        await screen.findByText('1 وصلة PTP');
        expect(cards(container, 'band')).toHaveLength(2);
    });
});
