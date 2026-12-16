import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioFirmware from './RadioFirmware';
import { CAPABILITY_SOURCE, FLEET_STATE, MATCH_LEVEL, featureLabel } from '../services/radioMeta';
import { CHART_SERIES, STATUS_COLORS } from '../theme/charts';

const api = vi.hoisted(() => ({
  get: vi.fn(), post: vi.fn(), put: vi.fn(), patch: vi.fn(), delete: vi.fn(), request: vi.fn(),
}));
vi.mock('../services/api', () => ({ default: api }));

const device = {
  deviceId: 7, name: 'راديو المزة', vendor: 'MikroTik', model: 'LHG 5', tower: 'برج المزة',
  firmware: 'v8.7.14', seenAt: '2026-11-16T10:00:00Z', recommended: 'v8.7.9',
  isRecommendedRow: false, state: 'Ahead', proven: 3, denied: 2, unknown: 4,
  source: 'Observed', matched: true,
};
const capability = {
  vendor: 'MikroTik', model: 'LHG 5', firmware: 'v8.7.14', matched: true,
  matchLevel: 'firmware', source: 'Manual', evidence: 'وثيقة المصنع وتجربة قراءة موثقة',
  recommended: false, baselineVersion: 'v8.7.9', reference: 'v8.7.9',
  capabilities: { read: 'yes', signal: 'no', noise: null }, unproven: ['signal', 'noise'],
};
const gaps = {
  profiles: [{ vendor: 'Ubiquiti', model: 'NanoStation', devices: 12, firmwares: 4,
    unknown: 8, denied: 3, unreported: 2, behind: 5 }],
  tracked: ['read', 'signal', 'noise'],
};

type Fixtures = {
  fleet?: unknown;
  gaps?: unknown;
  meta?: unknown;
  profiles?: Record<string, unknown>;
  direct?: boolean;
};

function mockReads(fixtures: Fixtures = {}) {
  const routes: Record<string, unknown> = {
    '/radios/firmware/fleet': fixtures.fleet ?? [device],
    '/radios/firmware/gaps': fixtures.gaps ?? gaps,
    '/radios/meta': fixtures.meta ?? { features: ['cpu'] },
    '/radios/7/capabilities': capability,
    ...fixtures.profiles,
  };
  api.get.mockImplementation((url: string) => {
    if (!(url in routes)) return Promise.reject(new Error(`Unexpected GET ${url}`));
    const data = routes[url];
    if (data instanceof Error) return Promise.reject(data);
    return Promise.resolve({ data: fixtures.direct ? data : { success: true, data } });
  });
}

function Location() {
  const location = useLocation();
  return <output aria-label="عنوان الصفحة">{location.search}</output>;
}

function renderPage(query = '') {
  return render(
    <MemoryRouter initialEntries={[`/radios/firmware${query}`]}>
      <RadioFirmware />
      <Location />
    </MemoryRouter>,
  );
}

function details() {
  return screen.getByRole('region', { name: 'قدرات الجهاز' });
}

function matrixCells() {
  const table = screen.getByRole('table', { name: 'مصفوفة قدرات الجهاز' });
  return within(table).getAllByRole('cell');
}

function expectNoMutation() {
  for (const method of [api.post, api.put, api.patch, api.delete, api.request]) {
    expect(method).not.toHaveBeenCalled();
  }
}

describe('البرامج الثابتة للراديو — عرض البرامج الثابتة وأدلة القدرات للقراءة فقط', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    mockReads();
  });

  it('يقرأ قائمة الأسطول المباشرة داخل غلاف استجابة الواجهة ويستخدم حالات الخادم الخمس دون استنتاج الحالة من النسخة', async () => {
    const states = Object.keys(FLEET_STATE);
    mockReads({ fleet: states.map((state, index) => ({
      ...device, deviceId: index + 1, name: `جهاز ${index + 1}`, state,
      isRecommendedRow: index === 0,
    })) });
    renderPage();
    const table = await screen.findByRole('table', { name: 'نسخ الأجهزة' });
    expect(within(table).getAllByRole('row')).toHaveLength(6);
    for (const state of states) {
      expect(within(table).getByText(FLEET_STATE[state].label)).toBeInTheDocument();
      expect(screen.getByText(`${FLEET_STATE[state].label}: 1`)).toBeInTheDocument();
    }
    const row = within(table).getByRole('row', { name: /جهاز 1/ });
    const cells = within(row).getAllByRole('cell');
    expect(cells.map((cell) => cell.textContent).slice(0, 4)).toEqual([
      'MikroTik', 'LHG 5', 'برج المزة', 'v8.7.14',
    ]);
    expect(cells[4]).not.toHaveTextContent('—');
    expect(cells[5]).toHaveTextContent('v8.7.9');
    expect(cells[6]).toHaveTextContent('نعم');
    expect(cells.slice(8, 11).map((cell) => cell.textContent)).toEqual(['3', '2', '4']);
    expect(cells[11]).toHaveTextContent(CAPABILITY_SOURCE.observed);
    expect(cells[12]).toHaveTextContent('سطر مطابق');
    const ahead = within(table).getByText(FLEET_STATE.Ahead.label).closest('.MuiChip-root');
    expect(ahead).toHaveStyle({ color: CHART_SERIES[2], borderColor: CHART_SERIES[2] });
    expect(api.get).toHaveBeenCalledWith('/radios/firmware/fleet');
    expect(api.get).not.toHaveBeenCalledWith('/radios/meta');
  });

  it('يقبل أيضاً أجسام استجابات نقاط النهاية غير المغلفة ويعرض أعداد الفجوات بوصفها القيم القصوى على جهاز واحد', async () => {
    mockReads({ direct: true });
    renderPage();
    const table = await screen.findByRole('table', { name: 'فجوات القدرات' });
    const row = within(table).getByRole('row', { name: /NanoStation/ });
    expect(within(row).getAllByRole('cell').map((cell) => cell.textContent)).toEqual([
      'NanoStation', '12', '4', '8', '3', '2', '5',
    ]);
    expect(screen.getByText(/أكبر عدد قدرات على جهاز واحد/)).toHaveTextContent('ليسا مجموع الأجهزة');
    expect(await screen.findByRole('button', { name: 'عرض قدرات راديو المزة' })).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledWith('/radios/firmware/gaps');
  });

  it('يثبت الدعم للقيمة الحرفية الدالة على نعم فقط وينفيه للقيمة الحرفية الدالة على لا فقط ويعد سائر القيم غير معروفة', async () => {
    const values: Record<string, unknown> = {
      read: 'yes', signal: 'no', noise: null, cpu: 'YES', memory: 'No', uptime: ' yes ',
      traffic: 'true', clients: 'false', txpower: '', frequency: 'maybe',
      booleanTrue: true, booleanFalse: false, numeric: 1,
    };
    const tracked = [...Object.keys(values), 'absentFromDictionary'];
    mockReads({
      gaps: { profiles: [], tracked },
      profiles: { '/radios/7/capabilities': { ...capability, capabilities: values } },
    });
    renderPage('?deviceId=7');
    await screen.findByRole('table', { name: 'مصفوفة قدرات الجهاز' });
    const cells = matrixCells();
    expect(cells).toHaveLength(tracked.length);
    expect(cells[0]).toHaveTextContent('دعم مثبت');
    expect(cells[0].querySelector('.MuiChip-root')).toHaveStyle({ color: STATUS_COLORS.online });
    expect(cells[1]).toHaveTextContent('عدم دعم مثبت');
    expect(cells[1].querySelector('.MuiChip-root')).toHaveStyle({ color: STATUS_COLORS.offline });
    for (const cell of cells.slice(2)) {
      expect(cell).toHaveTextContent('غير معروف');
      expect(cell.querySelector('.MuiChip-root')).toHaveStyle({ color: STATUS_COLORS.unknown });
    }
    const headers = within(screen.getByRole('table', { name: 'مصفوفة قدرات الجهاز' })).getAllByRole('columnheader');
    expect(headers.map((header) => header.textContent)).toEqual(tracked.map(featureLabel));
  });

  it.each(['firmware', 'model', 'vendor', 'none'])('يعرض نطاق المطابقة %s كما ورد من الخادم مع المصدر والدليل والمرجع', async (matchLevel) => {
    mockReads({ profiles: { '/radios/7/capabilities': {
      ...capability, matchLevel, matched: matchLevel !== 'none', recommended: true,
    } } });
    renderPage('?deviceId=7');
    const region = within(details());
    expect(await region.findByText(MATCH_LEVEL[matchLevel])).toBeInTheDocument();
    for (const other of Object.keys(MATCH_LEVEL).filter((key) => key !== matchLevel)) {
      expect(region.queryByText(MATCH_LEVEL[other])).not.toBeInTheDocument();
    }
    expect(region.getByText(matchLevel === 'none' ? 'لا سطر مطابق' : 'سطر مطابق')).toBeInTheDocument();
    expect(region.getByText(CAPABILITY_SOURCE.manual)).toBeInTheDocument();
    expect(region.getByText(capability.evidence)).toBeInTheDocument();
    expect(region.getByText('نسخة الأساس').nextElementSibling).toHaveTextContent('v8.7.9');
    expect(region.getByText('النسخة المرجعية').nextElementSibling).toHaveTextContent('v8.7.9');
    expect(region.getByText('سطر موصى به').nextElementSibling).toHaveTextContent('نعم');
    expect(api.get).toHaveBeenCalledWith('/radios/7/capabilities');
  });

  it('لا يعيد تسمية القدرات التي لم يثبت دعمها بأنها غير معروفة لأن القائمة تشمل عدم الدعم المثبت', async () => {
    renderPage('?deviceId=7');
    await screen.findByRole('table', { name: 'مصفوفة قدرات الجهاز' });
    const region = within(details());
    expect(region.getByRole('heading', { name: 'قدرات لم يثبت دعمها' })).toBeInTheDocument();
    expect(region.getByText(/تشمل عدم الدعم المثبت وغير المعروف/)).toHaveTextContent('ليست قائمة بالمجهول وحده');
    expect(region.getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      featureLabel('signal'), featureLabel('noise'),
    ]);
    expect(matrixCells()[1]).toHaveTextContent('عدم دعم مثبت');
    expect(matrixCells()[2]).toHaveTextContent('غير معروف');
  });

  it('يستخدم أعمدة القدرات المتتبعة فقط حتى عندما يحتوي قاموس القدرات على ميزات إضافية', async () => {
    mockReads({ gaps: { profiles: [], tracked: ['signal'] }, profiles: {
      '/radios/7/capabilities': { ...capability, capabilities: { signal: 'no', cpu: 'yes', invented: 'yes' } },
    } });
    renderPage('?deviceId=7');
    const table = await screen.findByRole('table', { name: 'مصفوفة قدرات الجهاز' });
    expect(within(table).getAllByRole('columnheader').map((header) => header.textContent)).toEqual([featureLabel('signal')]);
    expect(matrixCells()).toHaveLength(1);
    expect(within(table).queryByText(featureLabel('cpu'))).not.toBeInTheDocument();
    expect(within(table).queryByText('invented')).not.toBeInTheDocument();
    expect(api.get).not.toHaveBeenCalledWith('/radios/meta');
  });

  it('يرجع إلى قائمة ميزات البيانات الوصفية لا إلى قائمة ثابتة عند غياب قائمة القدرات المتتبعة', async () => {
    mockReads({ gaps: { profiles: [] }, meta: { features: ['noise', 'cpu'] } });
    renderPage('?deviceId=7');
    const table = await screen.findByRole('table', { name: 'مصفوفة قدرات الجهاز' });
    expect(within(table).getAllByRole('columnheader').map((header) => header.textContent)).toEqual([
      featureLabel('noise'), featureLabel('cpu'),
    ]);
    expect(matrixCells().map((cell) => cell.textContent)).toEqual(['غير معروف', 'غير معروف']);
    expect(api.get).toHaveBeenCalledWith('/radios/meta');
  });

  it('لا يتيح واجهة تعديل أو تحديث للبرامج الثابتة ويقتصر اختيار الجهاز على طلب قدراته', async () => {
    const user = userEvent.setup();
    renderPage('?towerId=3');
    await user.click(await screen.findByRole('button', { name: 'عرض قدرات راديو المزة' }));
    await screen.findByRole('table', { name: 'مصفوفة قدرات الجهاز' });
    expect(screen.getByLabelText('عنوان الصفحة')).toHaveTextContent('?towerId=3&deviceId=7');
    expect(screen.getByLabelText('الجهاز')).toHaveValue('7');
    expect(screen.getAllByRole('button').map((button) => button.getAttribute('aria-label') || button.textContent)).toEqual([
      'عرض قدرات راديو المزة',
    ]);
    expect(screen.queryByRole('button', { name: /تحديث|ترقية|حفظ|تعديل|حذف|رفع|تطبيق|update|upgrade/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect(document.querySelector('input[type="file"]')).toBeNull();
    expectNoMutation();
    expect(api.get.mock.calls.map(([url]) => url)).toEqual([
      '/radios/firmware/fleet', '/radios/firmware/gaps', '/radios/7/capabilities',
    ]);
    await user.selectOptions(screen.getByLabelText('الجهاز'), '');
    await waitFor(() => expect(screen.queryByRole('table', { name: 'مصفوفة قدرات الجهاز' })).not.toBeInTheDocument());
    expect(screen.getByLabelText('عنوان الصفحة')).toHaveTextContent('?towerId=3');
    expectNoMutation();
  });

  it('يدعم رابطاً مباشراً بمعرف جهاز خارج الأسطول المحمل ويرفض المعرفات غير الصالحة دون إرسال طلب', async () => {
    mockReads({ fleet: [], profiles: { '/radios/19/capabilities': capability } });
    const view = renderPage('?deviceId=19');
    expect(await within(details()).findByText(MATCH_LEVEL.firmware)).toBeInTheDocument();
    expect(screen.getByLabelText('الجهاز')).toHaveValue('19');
    expect(api.get).toHaveBeenCalledWith('/radios/19/capabilities');
    view.unmount();
    api.get.mockClear();
    renderPage('?deviceId=19/not-an-id');
    await screen.findByText('لا أجهزة في النطاق');
    expect(api.get.mock.calls.some(([url]) => /\/\d+\/capabilities$/.test(url))).toBe(false);
    expect(screen.getByText(/اختر جهازاً لعرض نطاق المطابقة/)).toBeInTheDocument();
  });

  it('يتجاهل الاستجابة المتأخرة للجهاز السابق ويمسح أدلته أثناء تحميل الطلب التالي', async () => {
    const user = userEvent.setup();
    let resolveFirst: (value: unknown) => void = () => {};
    let resolveSecond: (value: unknown) => void = () => {};
    const first = new Promise((resolve) => { resolveFirst = resolve; });
    const second = new Promise((resolve) => { resolveSecond = resolve; });
    mockReads({ fleet: [device, { ...device, deviceId: 8, name: 'راديو صحنايا' }] });
    const normalGet = api.get.getMockImplementation()!;
    api.get.mockImplementation((url: string) => {
      if (url === '/radios/7/capabilities') return first;
      if (url === '/radios/8/capabilities') return second;
      return normalGet(url);
    });
    renderPage('?deviceId=7');
    await screen.findByRole('button', { name: 'عرض قدرات راديو صحنايا' });
    await user.selectOptions(screen.getByLabelText('الجهاز'), '8');
    expect(within(details()).queryByText(capability.evidence)).not.toBeInTheDocument();
    resolveSecond({ data: { data: { ...capability, matchLevel: 'model', evidence: 'دليل صحنايا' } } });
    expect(await within(details()).findByText('دليل صحنايا')).toBeInTheDocument();
    resolveFirst({ data: { data: capability } });
    await waitFor(() => expect(screen.queryByLabelText('تحميل قدرات الجهاز')).not.toBeInTheDocument());
    expect(within(details()).queryByText(capability.evidence)).not.toBeInTheDocument();
    expect(within(details()).getByText(MATCH_LEVEL.model)).toBeInTheDocument();
  });

  it('يعرض إخفاقات الجلب بالعربية بصورة مستقلة دون تسريب رسائل الاستثناءات أو اعتبار الأسطول فارغاً عند فشل تحميله', async () => {
    const internal = 'Request failed: private server stack and token';
    mockReads({ fleet: new Error(internal), profiles: { '/radios/7/capabilities': new Error(internal) } });
    renderPage('?deviceId=7');
    expect(await screen.findByText('تعذّر تحميل أسطول البرامج الثابتة')).toBeInTheDocument();
    expect(await screen.findByText('تعذّر تحميل قدرات الجهاز')).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'فجوات القدرات' })).toBeInTheDocument();
    expect(screen.queryByText('لا أجهزة في النطاق')).not.toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'مصفوفة قدرات الجهاز' })).not.toBeInTheDocument();
    expect(document.body.textContent).not.toContain(internal);
    expectNoMutation();
  });

  it('يعالج إخفاقات تحميل الفجوات والبيانات الوصفية دون اختلاق أعمدة للقدرات', async () => {
    mockReads({ gaps: new Error('English gap error'), meta: new Error('English metadata error') });
    renderPage('?deviceId=7');
    expect(await screen.findByText('تعذّر تحميل فجوات القدرات')).toBeInTheDocument();
    expect(await screen.findByText('تعذّر تحميل أسماء القدرات المتتبعة')).toBeInTheDocument();
    expect(screen.getByText(/لا قائمة قدرات متتبعة متاحة/)).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'نسخ الأجهزة' })).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'مصفوفة قدرات الجهاز' })).not.toBeInTheDocument();
    expect(document.body.textContent).not.toContain('English');
  });

  it('يعد استجابة الواجهة غير الناجحة إخفاقاً في القراءة لا دليلاً على دعم القدرات', async () => {
    const normalGet = api.get.getMockImplementation()!;
    api.get.mockImplementation((url: string) => url === '/radios/7/capabilities'
      ? Promise.resolve({ data: { success: false, message: 'Internal English error', data: capability } })
      : normalGet(url));
    renderPage('?deviceId=7');
    expect(await screen.findByText('تعذّر تحميل قدرات الجهاز')).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'مصفوفة قدرات الجهاز' })).not.toBeInTheDocument();
    expect(document.body.textContent).not.toContain('Internal English error');
    expectNoMutation();
  });
});
