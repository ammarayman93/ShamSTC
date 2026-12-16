import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ConfirmProvider } from '../components/Confirm';
import { ALERT_STATUS, clock, CLOSE_REASON } from '../services/radioMeta';
import RadioAlerts from './RadioAlerts';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false, permissions: ['radio.alerts'], hasPermission: vi.fn() }));
vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
  useAuth: () => ({ isAdmin: auth.isAdmin, hasPermission: auth.hasPermission }),
}));

const startedAt = '2026-11-16T10:00:00';
const lastSeenAt = '2026-11-16T10:15:00';
const acknowledgedAt = '2026-11-16T10:20:00';
const closedAt = '2026-11-16T10:30:00';
const makeAlert = (id: number, status: string) => ({
  id, status, deviceId: 7, deviceName: 'جهاز المزة', ruleId: 4, ruleName: 'ضعف الإشارة',
  kind: 'signal', severity: 'critical', title: `تنبيه الجهاز ${id}`, details: 'ثلاث عينات متتالية تحت الحد',
  observedValue: 0 as number | null, threshold: -70 as number | null, sampleCount: 3,
  startedAt, lastSeenAt, acknowledgedAt: status === 'Open' ? null : acknowledgedAt,
  acknowledgedByUserId: status === 'Open' ? null : 12,
  closedAt: status === 'Closed' ? closedAt : null, closeReason: status === 'Closed' ? 'Recovered' : null,
});
const makeRule = (overrides = {}) => ({
  id: 4, name: 'ضعف الإشارة', metric: 'noise', operator: '<', threshold: -70,
  consecutiveSamples: 3, severity: 'warning', vendorScope: null, kindScope: null,
  enabled: true, description: 'قاعدة مخصصة', isSystem: false, openAlerts: 2,
  lastTriggeredAt: lastSeenAt, ...overrides,
});
let alerts: ReturnType<typeof makeAlert>[];
let rules: ReturnType<typeof makeRule>[];
let metrics: string[];
const ok = (data: unknown = null, message?: string) => ({ data: { success: true, data, message } });
const refusal = (message: string) => ({ response: { status: 400, data: { success: false, message } } });

function page(path = '/radios/alerts') {
  return <MemoryRouter initialEntries={[path]}><ConfirmProvider><RadioAlerts /></ConfirmProvider></MemoryRouter>;
}
function renderPage(path?: string) { return render(page(path)); }
async function loaded() {
  await screen.findByRole('article', { name: 'تنبيه الجهاز 1' });
  await screen.findByRole('table', { name: 'قواعد التنبيه' });
  await waitFor(() => expect(screen.queryByLabelText('جار تحميل المقاييس')).not.toBeInTheDocument());
}
async function selectOption(user: ReturnType<typeof userEvent.setup>, label: string, name: string) {
  await user.click(screen.getByLabelText(label));
  await user.click(await screen.findByRole('option', { name }));
}
async function replaceInput(user: ReturnType<typeof userEvent.setup>, label: string, value: string) {
  const input = screen.getByLabelText(label);
  await user.clear(input);
  if (value) await user.type(input, value);
}

beforeEach(() => {
  vi.resetAllMocks();
  auth.isAdmin = false;
  auth.permissions = ['radio.alerts'];
  auth.hasPermission.mockImplementation((code: string) => auth.permissions.includes(code));
  alerts = [makeAlert(1, 'Open'), makeAlert(2, 'Acknowledged'), makeAlert(3, 'Closed')];
  rules = [makeRule(), makeRule({ id: 5, name: 'قاعدة جاهزة', isSystem: true, description: 'قاعدة النظام' })];
  metrics = ['noise', 'cpu'];
  api.get.mockImplementation(async (url: string, config?: { params?: { status: string; deviceId?: number; limit: number } }) => {
    if (url === '/radios/meta') return ok({ metrics });
    if (url === '/radios/alert-rules') return ok(rules);
    if (url === '/radios/alerts') {
      const filter = config!.params!;
      return ok(alerts.filter(alert => alert.status.toLowerCase() === filter.status
        && (filter.deviceId == null || alert.deviceId === filter.deviceId)).slice(0, filter.limit));
    }
    throw new Error(`مسار قراءة غير متوقع: ${url}`);
  });
  api.post.mockImplementation(async (url: string, body?: Record<string, unknown>) => {
    if (url === '/radios/alerts/evaluate') return ok({ rules: 2, evaluated: 3, opened: 1, updated: 2, closed: 0 });
    if (url === '/radios/alert-rules') {
      rules = [...rules, makeRule({ ...body, id: 6, openAlerts: 0, lastTriggeredAt: null })];
      return ok({ id: 6 }, 'أُضيفت القاعدة');
    }
    const match = /^\/radios\/alerts\/(\d+)\/(acknowledge|close)$/.exec(url);
    if (match) {
      alerts = alerts.map(alert => alert.id !== Number(match[1]) ? alert : {
        ...alert, status: match[2] === 'close' ? 'Closed' : 'Acknowledged', acknowledgedAt,
        acknowledgedByUserId: 12, closedAt: match[2] === 'close' ? closedAt : null,
        closeReason: match[2] === 'close' ? 'Manual' : null,
      });
      return ok();
    }
    throw new Error(`مسار تغيير غير متوقع: ${url}`);
  });
  api.put.mockImplementation(async (url: string, body: Record<string, unknown>) => {
    const id = Number(url.split('/').pop());
    rules = rules.map(rule => rule.id === id ? { ...rule, ...body } : rule);
    return ok({ id }, 'حُدّثت القاعدة');
  });
  api.delete.mockImplementation(async (url: string) => {
    rules = rules.filter(rule => rule.id !== Number(url.split('/').pop()));
    return ok(null, 'حُذفت القاعدة وأُغلقت تنبيهاتها الحيّة');
  });
});

describe('تنبيهات الراديو: القراءة والصلاحيات والعقد', () => {
  it('يحافظ على القراءة دون أي واجهة تغيير حتى مع صلاحية إدارة أجهزة الراديو', async () => {
    const user = userEvent.setup();
    auth.permissions = ['radio.view', 'radio.manage'];
    renderPage();
    await loaded();
    expect(screen.getByText(/هذه الشاشة للقراءة فقط/)).toBeInTheDocument();
    expect(auth.hasPermission).toHaveBeenCalledWith('radio.alerts');
    expect(screen.queryByRole('button', { name: 'تقييم التنبيهات' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'قاعدة جديدة' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /الاعتراف بالتنبيه|إغلاق التنبيه|تعديل القاعدة|حذف القاعدة/ })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'تاريخ الجهاز' })).toHaveAttribute('href', '/radios/history?deviceId=7');
    expect(screen.getByRole('link', { name: 'دائرة الأثر' })).toHaveAttribute('href', '/radios/impact?deviceId=7');
    await user.click(screen.getByRole('button', { name: 'معترف بها' }));
    await screen.findByRole('article', { name: 'تنبيه الجهاز 2' });
    await user.click(screen.getByRole('button', { name: 'مغلقة' }));
    await screen.findByRole('article', { name: 'تنبيه الجهاز 3' });
    expect(api.post).not.toHaveBeenCalled();
    expect(api.put).not.toHaveBeenCalled();
    expect(api.delete).not.toHaveBeenCalled();
  });

  it('يتيح التغيير للمسؤول دون اعتماد نتيجة فحص الصلاحية', async () => {
    auth.isAdmin = true;
    auth.permissions = [];
    renderPage();
    await loaded();
    expect(screen.getByRole('button', { name: 'تقييم التنبيهات' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'قاعدة جديدة' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'الاعتراف بالتنبيه 1' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'تعديل القاعدة قاعدة جاهزة' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'حذف القاعدة قاعدة جاهزة' })).toBeEnabled();
    expect(api.post).not.toHaveBeenCalled();
  });

  it('يعرض الدليل والصفر والشدة ودورة الحياة وكل الأوقات وروابط الجهاز', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    const open = within(screen.getByRole('article', { name: 'تنبيه الجهاز 1' }));
    expect(open.getByText('حرج')).toBeInTheDocument();
    expect(open.getByText(ALERT_STATUS.Open)).toBeInTheDocument();
    expect(open.getByText('ثلاث عينات متتالية تحت الحد')).toBeInTheDocument();
    expect(open.getByText(/القاعدة: ضعف الإشارة \(4\)/)).toBeInTheDocument();
    expect(open.getByText(/الدليل: الإشارة — القيمة المرصودة: 0 — الحد: -70 — العينات المتتالية: 3/)).toBeInTheDocument();
    expect(open.getByText(/بداية التنبيه:/).textContent).toContain(clock(startedAt));
    expect(open.getByText(/آخر رصد:/).textContent).toContain(clock(lastSeenAt));
    await user.click(screen.getByRole('button', { name: 'معترف بها' }));
    const acknowledged = within(await screen.findByRole('article', { name: 'تنبيه الجهاز 2' }));
    expect(acknowledged.getByText(ALERT_STATUS.Acknowledged)).toBeInTheDocument();
    expect(acknowledged.queryByRole('button', { name: /الاعتراف بالتنبيه/ })).not.toBeInTheDocument();
    expect(acknowledged.getByRole('button', { name: 'إغلاق التنبيه 2' })).toBeEnabled();
    expect(acknowledged.getByText(/وقت الاعتراف:/).textContent).toContain(clock(acknowledgedAt));
    expect(acknowledged.getByText(/رقم الموظف: 12/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'مغلقة' }));
    const closed = within(await screen.findByRole('article', { name: 'تنبيه الجهاز 3' }));
    expect(closed.getByText('مغلق')).toBeInTheDocument();
    expect(closed.getByText(/وقت الإغلاق:/).textContent).toContain(clock(closedAt));
    expect(closed.getByText(/وقت الإغلاق:/).textContent).toContain(CLOSE_REASON.Recovered);
    expect(closed.queryByRole('button')).not.toBeInTheDocument();
    for (const [, config] of api.get.mock.calls.filter(([url]) => url === '/radios/alerts')) {
      expect(['open', 'acknowledged', 'closed']).toContain(config.params.status);
    }
  });

  it('يميّز الدليل المفقود عن الصفر ويحفظ اسم القاعدة المحذوفة', async () => {
    alerts[0] = { ...alerts[0], observedValue: null, threshold: null, ruleId: null };
    renderPage();
    await loaded();
    expect(screen.getByText(/القيمة المرصودة: غير متوفر — الحد: غير متوفر/)).toBeInTheDocument();
    expect(screen.getByText(/ضعف الإشارة \(حُذفت القاعدة\)/)).toBeInTheDocument();
  });

  it('يرسل المرشحات العددية الاختيارية دون حالة شاملة ويمنع القيم غير الصالحة', async () => {
    const user = userEvent.setup();
    renderPage('/radios/alerts?status=all&deviceId=7&limit=25');
    await loaded();
    expect(api.get).toHaveBeenCalledWith('/radios/alerts', { params: { status: 'open', deviceId: 7, limit: 25 } });
    await replaceInput(user, 'رقم الجهاز', '9');
    await replaceInput(user, 'عدد النتائج', '10');
    await user.click(screen.getByRole('button', { name: 'تطبيق المرشحات' }));
    await screen.findByText('لا توجد تنبيهات مطابقة للمرشحات.');
    expect(api.get).toHaveBeenCalledWith('/radios/alerts', { params: { status: 'open', deviceId: 9, limit: 10 } });
    const calls = api.get.mock.calls.length;
    await replaceInput(user, 'عدد النتائج', '501');
    await user.click(screen.getByRole('button', { name: 'تطبيق المرشحات' }));
    expect(screen.getByText('عدد النتائج يجب أن يكون بين ١ و٥٠٠')).toBeInTheDocument();
    expect(api.get.mock.calls).toHaveLength(calls);
    await replaceInput(user, 'عدد النتائج', '100');
    await replaceInput(user, 'رقم الجهاز', '-1');
    await user.click(screen.getByRole('button', { name: 'تطبيق المرشحات' }));
    expect(screen.getByText('رقم الجهاز يجب أن يكون عدداً صحيحاً موجباً')).toBeInTheDocument();
    expect(api.get.mock.calls).toHaveLength(calls);
    await replaceInput(user, 'رقم الجهاز', '');
    await user.click(screen.getByRole('button', { name: 'تطبيق المرشحات' }));
    await screen.findByRole('article', { name: 'تنبيه الجهاز 1' });
    expect(api.get).toHaveBeenLastCalledWith('/radios/alerts', { params: { status: 'open', deviceId: undefined, limit: 100 } });
  });

  it('يعرض فشل القراءة برسالة الخادم دون إخفاء القواعد', async () => {
    const get = api.get.getMockImplementation()!;
    api.get.mockImplementation((url, config) => url === '/radios/alerts'
      ? Promise.reject(refusal('قراءة التنبيهات غير متاحة الآن')) : get(url, config));
    renderPage();
    expect(await screen.findByText('قراءة التنبيهات غير متاحة الآن')).toBeInTheDocument();
    expect(await screen.findByRole('table', { name: 'قواعد التنبيه' })).toBeInTheDocument();
    expect(screen.queryByText('لا توجد تنبيهات مطابقة للمرشحات.')).not.toBeInTheDocument();
  });
});

describe('المقاييس وتحرير القواعد', () => {
  it('يعرض فقط مقاييس الخادم مترجمة ويرسل جسم الإنشاء الكامل', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'قاعدة جديدة' }));
    await user.click(screen.getByLabelText('المقياس'));
    const options = screen.getAllByRole('option');
    expect(options.map(option => option.textContent)).toEqual(['الضوضاء', 'حمل المعالج']);
    expect(screen.queryByRole('option', { name: 'الإشارة' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('option', { name: 'حمل المعالج' }));
    await user.type(screen.getByLabelText('اسم القاعدة'), '  حمل مرتفع  ');
    await user.type(screen.getByLabelText('الحد'), '80.5');
    await replaceInput(user, 'العينات المتتالية', '24');
    await selectOption(user, 'المقارنة', 'أكبر من');
    await selectOption(user, 'الشدة', 'حرج');
    await user.type(screen.getByLabelText('نطاق الشركة'), 'MikroTik');
    await user.type(screen.getByLabelText('نطاق النوع'), 'CPE');
    await user.type(screen.getByLabelText('الوصف'), '  مراقبة الحمل  ');
    await user.click(screen.getByRole('checkbox', { name: 'القاعدة مفعّلة' }));
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    await waitFor(() => expect(api.post).toHaveBeenCalledWith('/radios/alert-rules', {
      name: 'حمل مرتفع', metric: 'cpu', operator: '>', threshold: 80.5, consecutiveSamples: 24,
      severity: 'critical', vendorScope: 'MikroTik', kindScope: 'CPE', enabled: false, description: 'مراقبة الحمل',
    }));
    expect(await screen.findByText('أُضيفت القاعدة')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByRole('button', { name: 'تعديل القاعدة حمل مرتفع' })).toBeInTheDocument();
  });

  it('يملأ التعديل من القاعدة ويحفظه دون إرسال الحقول المشتقة أو علامة النظام', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'تعديل القاعدة قاعدة جاهزة' }));
    const dialog = within(screen.getByRole('dialog'));
    expect(dialog.getByText('هذه قاعدة من قواعد النظام الجاهزة.')).toBeInTheDocument();
    expect(screen.getByLabelText('اسم القاعدة')).toHaveValue('قاعدة جاهزة');
    expect(screen.getByLabelText('الحد')).toHaveValue(-70);
    await replaceInput(user, 'اسم القاعدة', 'قاعدة جاهزة معدلة');
    await replaceInput(user, 'الحد', '-65');
    await selectOption(user, 'الشدة', 'معلومة');
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    await waitFor(() => expect(api.put).toHaveBeenCalledWith('/radios/alert-rules/5', {
      name: 'قاعدة جاهزة معدلة', metric: 'noise', operator: '<', threshold: -65, consecutiveSamples: 3,
      severity: 'info', vendorScope: null, kindScope: null, enabled: true, description: 'قاعدة النظام',
    }));
    expect(await screen.findByText('حُدّثت القاعدة')).toBeInTheDocument();
    expect(api.post).not.toHaveBeenCalled();
  });

  it.each(['0', '25', '1.5'])('يرفض عدد العينات غير الصالح %s قبل إرسال أي طلب', async samples => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'تعديل القاعدة ضعف الإشارة' }));
    await replaceInput(user, 'العينات المتتالية', samples);
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    expect(within(screen.getByRole('dialog')).getByText('عدد العينات المتتالية يجب أن يكون عدداً صحيحاً بين ١ و٢٤')).toBeInTheDocument();
    expect(api.put).not.toHaveBeenCalled();
  });

  it('يرفض الاسم الفارغ والحد الفارغ ويحفظ الحد صفر عند إدخاله', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'قاعدة جديدة' }));
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    expect(screen.getByText('اسم القاعدة مطلوب ولا يتجاوز ١٢٠ حرفاً')).toBeInTheDocument();
    await user.type(screen.getByLabelText('اسم القاعدة'), 'حد صفري');
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    expect(screen.getByText('الحد يجب أن يكون رقماً صالحاً')).toBeInTheDocument();
    expect(api.post).not.toHaveBeenCalled();
    await user.type(screen.getByLabelText('الحد'), '0');
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    await waitFor(() => expect(api.post).toHaveBeenCalledWith('/radios/alert-rules', expect.objectContaining({ threshold: 0, consecutiveSamples: 3 })));
  });

  it('لا يخترع مقاييس عند غيابها ويمنع حفظ قاعدة قديمة بمقياس غير متاح', async () => {
    const user = userEvent.setup();
    metrics = [];
    renderPage();
    await loaded();
    expect(screen.getByText('لم يوفّر الخادم مقاييس للقواعد؛ إنشاء القواعد وحفظها غير متاح.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'قاعدة جديدة' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'تعديل القاعدة ضعف الإشارة' }));
    expect(screen.getByLabelText('المقياس')).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByLabelText('المقياس')).not.toHaveTextContent('الضوضاء');
    expect(screen.getByRole('button', { name: 'حفظ القاعدة' })).toBeDisabled();
    expect(api.put).not.toHaveBeenCalled();
  });

  it('يلزم اختيار مقياس مدعوم عند تعديل قاعدة بمقياس لم يعد متاحاً', async () => {
    const user = userEvent.setup();
    rules[0] = makeRule({ metric: 'signal' });
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'تعديل القاعدة ضعف الإشارة' }));
    expect(screen.getByRole('button', { name: 'حفظ القاعدة' })).toBeDisabled();
    await selectOption(user, 'المقياس', 'الضوضاء');
    expect(screen.getByRole('button', { name: 'حفظ القاعدة' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    await waitFor(() => expect(api.put).toHaveBeenCalledWith('/radios/alert-rules/4', expect.objectContaining({ metric: 'noise' })));
  });

  it('يعرض خطأ المقاييس بالعربية ويترك التنبيهات والقواعد قابلة للقراءة', async () => {
    const get = api.get.getMockImplementation()!;
    api.get.mockImplementation((url, config) => url === '/radios/meta'
      ? Promise.reject(new Error('Network Error')) : get(url, config));
    renderPage();
    await loaded();
    expect(screen.getByText('تعذّر تحميل المقاييس المتاحة؛ لا يمكن حفظ قاعدة قبل قراءتها')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'قاعدة جديدة' })).toBeDisabled();
    expect(document.body.textContent).not.toContain('Network Error');
  });

  it('يحافظ على رسالة رفض الحفظ داخل الحوار ويمكن إعادة المحاولة', async () => {
    const user = userEvent.setup();
    api.put.mockRejectedValueOnce(refusal('قاعدة بهذا الاسم موجودة بالفعل'));
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'تعديل القاعدة ضعف الإشارة' }));
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    expect(await within(screen.getByRole('dialog')).findByText('قاعدة بهذا الاسم موجودة بالفعل')).toBeInTheDocument();
    expect(screen.getByLabelText('اسم القاعدة')).toHaveValue('ضعف الإشارة');
    await replaceInput(user, 'اسم القاعدة', 'قاعدة أخرى');
    await user.click(screen.getByRole('button', { name: 'حفظ القاعدة' }));
    await screen.findByText('حُدّثت القاعدة');
    expect(api.put).toHaveBeenCalledTimes(2);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('عمليات التنبيه والتأكيد وأخطاء التغيير', () => {
  it('يقيّم عند الطلب فقط ويعرض الحصيلة ويعيد قراءة التنبيهات والقواعد', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    expect(api.post).not.toHaveBeenCalled();
    const beforeAlerts = api.get.mock.calls.filter(([url]) => url === '/radios/alerts').length;
    const beforeRules = api.get.mock.calls.filter(([url]) => url === '/radios/alert-rules').length;
    await user.click(screen.getByRole('button', { name: 'تقييم التنبيهات' }));
    expect(await screen.findByText('اكتمل التقييم: فُتح 1، وحُدّث 2، وأُغلق 0')).toBeInTheDocument();
    expect(api.post).toHaveBeenCalledWith('/radios/alerts/evaluate');
    await waitFor(() => {
      expect(api.get.mock.calls.filter(([url]) => url === '/radios/alerts')).toHaveLength(beforeAlerts + 1);
      expect(api.get.mock.calls.filter(([url]) => url === '/radios/alert-rules')).toHaveLength(beforeRules + 1);
    });
  });

  it('يعترف بالمفتوح ثم يغلق المعترف به بعد التأكيد ويبقيه في سجل المغلق', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'الاعتراف بالتنبيه 1' }));
    await screen.findByText('تم الاعتراف بالتنبيه');
    await screen.findByText('لا توجد تنبيهات مطابقة للمرشحات.');
    expect(api.post).toHaveBeenCalledWith('/radios/alerts/1/acknowledge');
    await user.click(screen.getByRole('button', { name: 'معترف بها' }));
    await screen.findByRole('article', { name: 'تنبيه الجهاز 1' });
    await user.click(screen.getByRole('button', { name: 'إغلاق التنبيه 1' }));
    const confirm = within(screen.getByRole('dialog'));
    expect(confirm.getByText(/لا يعني الإغلاق أن الجهاز تعافى/)).toBeInTheDocument();
    expect(api.post).not.toHaveBeenCalledWith('/radios/alerts/1/close');
    await user.click(confirm.getByRole('button', { name: 'تراجع' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.post).not.toHaveBeenCalledWith('/radios/alerts/1/close');
    await user.click(screen.getByRole('button', { name: 'إغلاق التنبيه 1' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'إغلاق' }));
    await screen.findByText('أُغلق التنبيه يدوياً');
    expect(api.post).toHaveBeenCalledWith('/radios/alerts/1/close');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByRole('article', { name: 'تنبيه الجهاز 1' })).not.toBeInTheDocument());
    await user.click(screen.getByRole('button', { name: 'مغلقة' }));
    const closed = within(await screen.findByRole('article', { name: 'تنبيه الجهاز 1' }));
    expect(closed.getByText(/وقت الإغلاق:/).textContent).toContain(CLOSE_REASON.Manual);
    expect(closed.queryByRole('button')).not.toBeInTheDocument();
  });

  it('يؤكد حذف القاعدة الجاهزة وفق العقد الحالي ولا يحذف عند التراجع', async () => {
    const user = userEvent.setup();
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'حذف القاعدة قاعدة جاهزة' }));
    expect(within(screen.getByRole('dialog')).getByText(/ستُغلق تنبيهاتها الحيّة \(2\)/)).toBeInTheDocument();
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'تراجع' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.delete).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'حذف القاعدة قاعدة جاهزة' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'حذف' }));
    await screen.findByText('حُذفت القاعدة وأُغلقت تنبيهاتها الحيّة');
    expect(api.delete).toHaveBeenCalledWith('/radios/alert-rules/5');
    await waitFor(() => expect(screen.queryByRole('button', { name: 'حذف القاعدة قاعدة جاهزة' })).not.toBeInTheDocument());
  });

  it('لا يرسل الإغلاق إذا سُحبت الصلاحية خلال انتظار التأكيد', async () => {
    const user = userEvent.setup();
    const view = renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'إغلاق التنبيه 1' }));
    auth.permissions = ['radio.view'];
    view.rerender(page());
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'إغلاق' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.post).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'تقييم التنبيهات' })).not.toBeInTheDocument();
  });

  it('يحافظ على رسالة رفض الاعتراف ولا يزيل التنبيه', async () => {
    const user = userEvent.setup();
    api.post.mockRejectedValueOnce(refusal('التنبيه غير موجود أو مغلق'));
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'الاعتراف بالتنبيه 1' }));
    expect(await screen.findByText('التنبيه غير موجود أو مغلق')).toBeInTheDocument();
    expect(screen.getByRole('article', { name: 'تنبيه الجهاز 1' })).toBeInTheDocument();
    expect(screen.queryByText('تم الاعتراف بالتنبيه')).not.toBeInTheDocument();
  });

  it('يعامل غلاف الفشل في رد ناجح كرفض ولا يستعمل نص خطأ الشبكة', async () => {
    const user = userEvent.setup();
    api.post.mockResolvedValueOnce({ data: { success: false, message: 'التقييم مرفوض مؤقتاً' } });
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'تقييم التنبيهات' }));
    expect(await screen.findByText('التقييم مرفوض مؤقتاً')).toBeInTheDocument();
    api.post.mockRejectedValueOnce(new Error('Request failed with status code 500'));
    await user.click(screen.getByRole('button', { name: 'تقييم التنبيهات' }));
    expect(await screen.findByText('تعذّر تقييم التنبيهات')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('Request failed');
    expect(screen.queryByText(/اكتمل التقييم:/)).not.toBeInTheDocument();
  });

  it('يعرض خطأ الإغلاق بعد التأكيد ويترك السجل حيّاً', async () => {
    const user = userEvent.setup();
    api.post.mockRejectedValueOnce(refusal('الإغلاق يحتاج هوية موظف معروفة'));
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'إغلاق التنبيه 1' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'إغلاق' }));
    expect(await screen.findByText('الإغلاق يحتاج هوية موظف معروفة')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'إغلاق التنبيه 1' })).toBeEnabled();
  });

  it('يحافظ على رفض حذف القاعدة ويعرضها دون نجاح كاذب', async () => {
    const user = userEvent.setup();
    api.delete.mockRejectedValueOnce(refusal('حذف القاعدة غير متاح الآن'));
    renderPage();
    await loaded();
    await user.click(screen.getByRole('button', { name: 'حذف القاعدة ضعف الإشارة' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'حذف' }));
    expect(await screen.findByText('حذف القاعدة غير متاح الآن')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'حذف القاعدة ضعف الإشارة' })).toBeEnabled();
    expect(screen.queryByText('حُذفت القاعدة وأُغلقت تنبيهاتها الحيّة')).not.toBeInTheDocument();
  });
});
