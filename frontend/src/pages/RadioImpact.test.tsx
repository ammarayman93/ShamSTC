import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioImpact from './RadioImpact';
import type { RadioGraphHealthResponse, RadioImpactNode, RadioImpactResponse } from './RadioImpact';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
vi.mock('../services/api', () => ({ default: api }));

const inventory = [
  { id: 1, name: 'مرسل الجبل', towerSiteId: 7, towerSiteName: 'برج الجبل' },
  { id: 2, name: 'مستقبل الوادي', towerSiteId: 8, towerSiteName: 'برج الوادي' },
  { id: 3, name: 'جهاز بلا موقع', towerSiteId: null, towerSiteName: null },
];
const at = '2026-11-16T12:00:00Z';
function node(deviceId: number, name: string, overrides: Partial<RadioImpactNode> = {}): RadioImpactNode {
  return {
    deviceId, name, role: 'Receiver', kind: 'PtP', lifecycle: 'Approved', status: 'Online',
    towerSiteId: 7, tower: 'برج الجبل', depth: 1, via: 'وصلة مسجلة', viaLinkId: 42,
    viaLinkName: 'وصلة موثقة', connectedClients: 12, clientsReadAt: '2026-11-16T11:00:00Z',
    linkedClientName: 'العميل المسجل', reason: 'شاهد من الخادم', ...overrides,
  };
}
function result(overrides: Partial<RadioImpactResponse> = {}): RadioImpactResponse {
  return {
    scope: 'device', deviceId: 1, deviceName: 'مرسل الجبل', siteId: null, siteName: null, at,
    failed: [node(1, 'بطاقة السيناريو', { depth: 0, via: null, viaLinkId: null, viaLinkName: null })],
    direct: [node(11, 'بطاقة مباشرة')],
    transitive: [node(12, 'بطاقة متسلسلة', { depth: 3 })],
    surviving: [node(13, 'بطاقة ناجية', { viaLinkId: 91, viaLinkName: 'وصلة احتياطية موثقة', reason: 'بقيت عبر طريق آخر مسجل' })],
    needsReview: [node(14, 'بطاقة تحتاج اعتماداً', { lifecycle: 'Pending', reason: 'أثر مسجل لم يعتمد بعد' })],
    unlinked: [node(15, 'بطاقة بلا علاقة', { lifecycle: 'Pending', depth: 0, via: null, viaLinkId: null, viaLinkName: null, connectedClients: null, clientsReadAt: null, linkedClientName: null, reason: 'لا أب ولا وصلة مسجلة' })],
    detached: [node(16, 'بطاقة منفصلة سابقاً', { reason: 'لم يصلها رأس قبل السيناريو' })],
    warnings: ['تحذير أثر من الخادم'], loops: ['حلقة أثر موثقة'],
    // لا تشتق الأرقام من عدد الصفوف ولا تجمع عد البطاقات وسجلات العملاء.
    devicesDown: 37, pendingReview: 4, subscribersFromCards: 123, linkedClientRecords: 5,
    subscribersFloor: 123, nodesWithoutReading: 6, staleReadings: 2, feedRoots: 8, ambiguousLinks: 3,
    ...overrides,
  };
}
const health: RadioGraphHealthResponse = {
  devices: 70, parentEdges: 20, linkEdges: 30, feedRoots: 8, alive: 60, detached: 10,
  needsReview: 9, unlinked: 5, ambiguousLinks: 3, linksMissingDevice: 2,
  loops: ['حلقة صحة موثقة'], warnings: ['تحذير صحة من الخادم'],
  heads: [{ deviceId: 1, name: 'رأس مسجل', tower: 'برج الجبل', downstream: 15, subscribersFloor: 100 }],
};
const response = <T,>(data: T) => ({ data: { success: true, data } });

function mockRoutes(impact = result(), devices = inventory) {
  api.get.mockImplementation((url: string) => {
    if (url === '/radios') return Promise.resolve(response(devices));
    if (url === '/radios/graph/health') return Promise.resolve(response(health));
    if (/^\/radios\/\d+\/impact$/.test(url)) return Promise.resolve(response(impact));
    if (/^\/radios\/sites\/\d+\/impact$/.test(url)) return Promise.resolve(response({ ...impact, scope: 'site', deviceId: null, siteId: 7, siteName: 'برج الجبل' }));
    throw new Error(`Unexpected GET ${url}`);
  });
  api.post.mockImplementation((url: string) => {
    if (url === '/radios/impact/simulate') return Promise.resolve(response({ ...impact, scope: 'simulate', deviceId: null, deviceName: null }));
    throw new Error(`Unexpected POST ${url}`);
  });
}

function Location() {
  const location = useLocation();
  return <output aria-label="عنوان الصفحة">{location.pathname}{location.search}</output>;
}
function renderPage(url = '/radios/impact') {
  return render(<MemoryRouter initialEntries={[url]}><RadioImpact /><Location /></MemoryRouter>);
}
function metric(tableName: string, label: string) {
  const table = screen.getByRole('table', { name: tableName });
  return within(table).getByText(label).closest('tr')!;
}

const classificationTables = [
  ['الأجهزة المفترضة متوقفة', 'بطاقة السيناريو'],
  ['الأثر المباشر', 'بطاقة مباشرة'],
  ['الأثر المتسلسل', 'بطاقة متسلسلة'],
  ['الأجهزة الناجية', 'بطاقة ناجية'],
  ['أجهزة تحتاج مراجعة', 'بطاقة تحتاج اعتماداً'],
  ['أجهزة بلا علاقة مسجلة', 'بطاقة بلا علاقة'],
  ['أجهزة منفصلة عن رأس التغذية', 'بطاقة منفصلة سابقاً'],
] as const;

describe('أثر الراديو — محاكاة للقراءة فقط', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    mockRoutes();
  });

  it('يبقي تصنيفات الخادم السبعة منفصلة بما فيها الأجهزة قيد المراجعة التي لا علاقة مسجلة لها', async () => {
    renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'الأثر المباشر' });

    for (const [title, name] of classificationTables) {
      const table = within(screen.getByRole('table', { name: title }));
      expect(table.getByText(name)).toBeInTheDocument();
      for (const [, other] of classificationTables) {
        if (name !== other) expect(table.queryByText(other)).not.toBeInTheDocument();
      }
    }
    const pending = within(screen.getByRole('table', { name: 'أجهزة تحتاج مراجعة' }));
    const unlinked = within(screen.getByRole('table', { name: 'أجهزة بلا علاقة مسجلة' }));
    expect(pending.getByText('قيد المراجعة')).toBeInTheDocument();
    expect(unlinked.getByText('قيد المراجعة')).toBeInTheDocument();
    expect(unlinked.queryByText('وصلة مسجلة')).not.toBeInTheDocument();
    expect(unlinked.queryByText('وصلة موثقة')).not.toBeInTheDocument();

    const direct = within(screen.getByRole('table', { name: 'الأثر المباشر' }));
    expect(direct.getByText('مستقبل')).toBeInTheDocument();
    expect(direct.getByText('نقطة إلى نقطة')).toBeInTheDocument();
    expect(direct.getByText('معتمد')).toBeInTheDocument();
    expect(direct.getByText('متصل وفق الحالة المسجلة')).toBeInTheDocument();
    expect(direct.getByText('برج الجبل (#7)')).toBeInTheDocument();
    expect(direct.getByText((11).toLocaleString('ar-SY'))).toBeInTheDocument();
    expect(direct.getByText((1).toLocaleString('ar-SY'))).toBeInTheDocument();
    expect(direct.getByText((42).toLocaleString('ar-SY'))).toBeInTheDocument();
    expect(direct.getByText('وصلة موثقة')).toBeInTheDocument();
    expect(direct.getByText('العميل المسجل')).toBeInTheDocument();
    expect(direct.getByText('شاهد من الخادم')).toBeInTheDocument();
    expect(direct.getByRole('link', { name: 'تاريخ الجهاز' })).toHaveAttribute('href', '/radios/history?deviceId=11');
    expect(within(screen.getByRole('table', { name: 'الأجهزة الناجية' })).getByText('وصلة احتياطية موثقة')).toBeInTheDocument();
    expect(screen.getByText(/حد أدنى تقديري وليس عدداً دقيقاً/)).toBeInTheDocument();
    expect(api.post).not.toHaveBeenCalled();
    expect(api.put).not.toHaveBeenCalled();
    expect(api.delete).not.toHaveBeenCalled();
  });

  it('يعرض مجاميع الخادم وحقول صحة العلاقات والرؤوس المسجلة والتحذيرات والحلقات دون إعادة حسابها', async () => {
    renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'مؤشرات الأثر' });
    const impactMetrics = [
      ['أجهزة متوقعة الانقطاع في السيناريو', 37], ['أثر ينتظر المراجعة', 4],
      ['مجموع آخر أعداد البطاقات', 123], ['سجلات عملاء مرتبطة بلا عدد مقروء', 5],
      ['الحد الأدنى التقديري للمشتركين المتأثرين', 123], ['بطاقات متأثرة بلا عدد ولا سجل عميل', 6],
      ['أعداد قديمة أو بلا وقت قراءة', 2], ['رؤوس التغذية في السجل', 8], ['وصلات مجهولة الاتجاه (مستبعدة)', 3],
    ] as const;
    for (const [label, value] of impactMetrics) expect(metric('مؤشرات الأثر', label)).toHaveTextContent(value.toLocaleString('ar-SY'));
    const healthMetrics = [
      ['الأجهزة في السجل', 70], ['علاقات الأبوة المسجلة', 20], ['أضلاع الوصلات المسجلة', 30],
      ['رؤوس التغذية', 8], ['أجهزة يصلها رأس وفق السجل', 60], ['أجهزة لا يصلها رأس', 10],
      ['أجهزة لم تعتمد بعد', 9], ['أجهزة بلا أب ولا وصلة', 5], ['وصلات مجهولة الاتجاه ومستبعدة', 3],
      ['وصلات بطرف جهاز مفقود', 2],
    ] as const;
    for (const [label, value] of healthMetrics) expect(metric('مؤشرات صحة العلاقات', label)).toHaveTextContent(value.toLocaleString('ar-SY'));
    expect(screen.getByText('تحذير أثر من الخادم')).toBeInTheDocument();
    expect(screen.getByText('حلقة أثر موثقة')).toBeInTheDocument();
    expect(screen.getByText('تحذير صحة من الخادم')).toBeInTheDocument();
    expect(screen.getByText('حلقة صحة موثقة')).toBeInTheDocument();
    const heads = within(screen.getByRole('table', { name: 'رؤوس التغذية' }));
    expect(heads.getByText('رأس مسجل (#1)')).toBeInTheDocument();
    expect(heads.getByText((100).toLocaleString('ar-SY'))).toBeInTheDocument();
    expect(heads.getByRole('link')).toHaveAttribute('href', '/radios/history?deviceId=1');
  });

  it('يميز بين الصفر والأعداد الغائبة والقراءات القديمة والأعداد التي بلا وقت قراءة', async () => {
    mockRoutes(result({ direct: [
      node(11, 'قراءة صفرية', { connectedClients: 0 }),
      node(21, 'قراءة قديمة', { clientsReadAt: '2026-11-14T11:00:00Z' }),
      node(22, 'عدد بلا تاريخ', { clientsReadAt: null }),
    ] }));
    renderPage('/radios/impact?deviceId=1');
    const direct = await screen.findByRole('table', { name: 'الأثر المباشر' });
    const zero = within(within(direct).getByText('قراءة صفرية').closest('tr')!);
    expect(zero.getByText((0).toLocaleString('ar-SY'))).toBeInTheDocument();
    expect(zero.queryByText(/غير مقروء/)).not.toBeInTheDocument();
    expect(within(direct).getByText('قراءة قديمة — أقدم من 24 ساعة')).toBeInTheDocument();
    expect(within(direct).getByText('العدد بلا وقت قراءة موثوق — حداثته غير مؤكدة')).toBeInTheDocument();
    const unlinked = within(screen.getByRole('table', { name: 'أجهزة بلا علاقة مسجلة' }));
    expect(unlinked.getByText('غير مقروء — ليس صفراً')).toBeInTheDocument();
    expect(unlinked.getByText('وقت غير مسجل أو غير صالح')).toBeInTheDocument();
  });

  it('يرسل معرفات الأجهزة المختارة المتعددة كأرقام بعد تشغيل المحاكاة صراحة فقط لا عند تغيير الاختيار', async () => {
    const user = userEvent.setup();
    renderPage();
    await screen.findByRole('table', { name: 'مؤشرات صحة العلاقات' });
    expect(api.get).not.toHaveBeenCalledWith('/radios/1/impact');
    expect(screen.getByRole('button', { name: 'محاكاة الأجهزة المختارة' })).toBeDisabled();
    const input = screen.getByRole('combobox', { name: 'أجهزة المحاكاة' });
    await user.click(input);
    await user.click(await screen.findByRole('option', { name: 'مرسل الجبل (#1)' }));
    await user.click(screen.getByRole('option', { name: 'مستقبل الوادي (#2)' }));
    await user.keyboard('{Escape}');
    expect(api.post).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'محاكاة الأجهزة المختارة' }));
    await screen.findByText(/محاكاة توقف أجهزة معاً/);
    expect(api.post).toHaveBeenCalledTimes(1);
    expect(api.post).toHaveBeenCalledWith('/radios/impact/simulate', { deviceIds: [1, 2] });
    expect(api.put).not.toHaveBeenCalled();
    expect(api.delete).not.toHaveBeenCalled();
  });

  it('يحمل رابطاً مباشراً لجهاز ويحدث معاملات الرابط وفق الجهاز الوحيد المختار', async () => {
    const user = userEvent.setup();
    renderPage('/radios/impact?deviceId=1&keep=yes');
    await screen.findByRole('table', { name: 'الأثر المباشر' });
    expect(api.get).toHaveBeenCalledWith('/radios/1/impact');
    await user.click(screen.getByRole('combobox', { name: 'الجهاز لعرض الأثر' }));
    await user.click(await screen.findByRole('option', { name: 'مستقبل الوادي (#2)' }));
    await waitFor(() => expect(api.get).toHaveBeenCalledWith('/radios/2/impact'));
    expect(screen.getByLabelText('عنوان الصفحة')).toHaveTextContent('/radios/impact?deviceId=2&keep=yes');
    expect(api.post).not.toHaveBeenCalled();
  });

  it('يستخدم المواقع المسجلة في الجرد ولا يطلب أثر الموقع إلا عند الضغط على الزر المخصص', async () => {
    const user = userEvent.setup();
    renderPage();
    const selector = await screen.findByRole('combobox', { name: 'الموقع لمحاكاة توقفه بالكامل' });
    await user.click(selector);
    await user.click(await screen.findByRole('option', { name: 'برج الجبل' }));
    expect(api.get).not.toHaveBeenCalledWith('/radios/sites/7/impact');
    await user.click(screen.getByRole('button', { name: 'عرض أثر الموقع' }));
    await screen.findByText(/أثر الموقع: برج الجبل/);
    expect(api.get).toHaveBeenCalledWith('/radios/sites/7/impact');
    expect(api.post).not.toHaveBeenCalled();
  });

  it('لا ينشئ محدد مواقع عندما لا يحتوي الجرد على مواقع مسجلة', async () => {
    mockRoutes(result(), [inventory[2]]);
    renderPage('/radios/impact?deviceId=invalid');
    await screen.findByRole('table', { name: 'مؤشرات صحة العلاقات' });
    expect(screen.queryByRole('combobox', { name: 'الموقع لمحاكاة توقفه بالكامل' })).not.toBeInTheDocument();
    expect(screen.getByText(/رقم الجهاز في الرابط غير صالح/)).toBeInTheDocument();
    expect(api.get.mock.calls.map(([url]) => url)).toEqual(['/radios', '/radios/graph/health']);
    expect(api.post).not.toHaveBeenCalled();
  });

  it.each(['rejected', 'unsuccessful', 'missing'] as const)('يعرض رسالة بديلة بالعربية عند إخفاق واجهة الأثر من نوع %s ويمسح النتائج السابقة ويتيح إعادة المحاولة', async (failure) => {
    const user = userEvent.setup();
    renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'الأثر المباشر' });
    if (failure === 'rejected') api.get.mockRejectedValueOnce(new Error('Internal English request failure'));
    if (failure === 'unsuccessful') api.get.mockResolvedValueOnce({ data: { success: false, message: 'Internal English request failure', data: result() } });
    if (failure === 'missing') api.get.mockResolvedValueOnce(response(null));
    await user.click(screen.getByRole('button', { name: 'عرض أثر الجهاز' }));
    expect(await screen.findByText(/تعذر حساب الأثر من السجل/)).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('Internal English request failure');
    expect(screen.queryByRole('table', { name: 'الأثر المباشر' })).not.toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'مؤشرات الأثر' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'عرض أثر الجهاز' }));
    expect(await screen.findByRole('table', { name: 'الأثر المباشر' })).toBeInTheDocument();
  });

  it('يبلغ عن فشل المحاكاة بالعربية بدلاً من عرض نتيجة حساب ناجحة فارغة', async () => {
    const user = userEvent.setup();
    api.post.mockRejectedValueOnce({ message: 'Network Error', response: { status: 503 } });
    renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'الأثر المباشر' });
    await user.click(screen.getByRole('button', { name: 'محاكاة الأجهزة المختارة' }));
    expect(await screen.findByText(/تعذر حساب الأثر من السجل/)).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'مؤشرات الأثر' })).not.toBeInTheDocument();
    expect(document.body.textContent).not.toContain('Network Error');
    expect(api.post).toHaveBeenCalledWith('/radios/impact/simulate', { deviceIds: [1] });
  });

  it.each(['/radios', '/radios/graph/health'])('يبلغ عن فشل تحميل %s دون استبداله بمؤشرات صحة صفرية أو جرد مختلق', async (failedRoute) => {
    const routes = api.get.getMockImplementation()!;
    api.get.mockImplementation((url: string) => url === failedRoute ? Promise.reject(new Error('English transport failure')) : routes(url));
    renderPage();
    expect(await screen.findByText(failedRoute === '/radios' ? /تعذر تحميل جرد أجهزة الراديو/ : /تعذر تحميل صحة العلاقات المسجلة/)).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('English transport failure');
    if (failedRoute === '/radios') {
      expect(screen.getByRole('button', { name: 'محاكاة الأجهزة المختارة' })).toBeDisabled();
      expect(screen.queryByText('لا أجهزة في الجرد المسجل.')).not.toBeInTheDocument();
    } else {
      expect(screen.queryByRole('table', { name: 'مؤشرات صحة العلاقات' })).not.toBeInTheDocument();
    }
  });

  it('يعرض جميع التصنيفات الفارغة في جداول منفصلة بدلاً من استنتاج صفوف إضافية', async () => {
    mockRoutes(result({ failed: [], direct: [], transitive: [], surviving: [], needsReview: [], unlinked: [], detached: [] }));
    renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'الأثر المباشر' });
    for (const [title] of classificationTables) {
      expect(within(screen.getByRole('table', { name: title })).getByText('لا أجهزة في هذا التصنيف ضمن النتيجة.')).toBeInTheDocument();
    }
  });

  it('يتجاهل الحساب المعلق بعد إزالة الصفحة بينما تكمل صفحة جديدة المحاكاة', async () => {
    let finishDevice!: (value: ReturnType<typeof response<RadioImpactResponse>>) => void;
    const pendingDevice = new Promise<ReturnType<typeof response<RadioImpactResponse>>>((resolve) => { finishDevice = resolve; });
    const routes = api.get.getMockImplementation()!;
    api.get.mockImplementation((url: string) => url === '/radios/1/impact' ? pendingDevice : routes(url));
    const view = renderPage('/radios/impact?deviceId=1');
    await screen.findByRole('table', { name: 'مؤشرات صحة العلاقات' });
    // عند مغادرة الصفحة لا يجوز أن يكمل الطلب القديم ويكتب في الصفحة الجديدة.
    view.unmount();
    renderPage();
    const user = userEvent.setup();
    await screen.findByRole('table', { name: 'مؤشرات صحة العلاقات' });
    await user.click(screen.getByRole('combobox', { name: 'أجهزة المحاكاة' }));
    await user.click(await screen.findByRole('option', { name: 'مرسل الجبل (#1)' }));
    await user.keyboard('{Escape}');
    await user.click(screen.getByRole('button', { name: 'محاكاة الأجهزة المختارة' }));
    await screen.findByText(/محاكاة توقف أجهزة معاً/);
    await act(async () => { finishDevice(response(result({ deviceName: 'نتيجة قديمة' }))); });
    expect(screen.getByText(/محاكاة توقف أجهزة معاً/)).toBeInTheDocument();
    expect(screen.queryByText(/نتيجة قديمة/)).not.toBeInTheDocument();
  });
});
