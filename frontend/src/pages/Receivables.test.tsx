import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Receivables from './Receivables';
import { priced } from '../services/money';

// الشاشةُ تقرَأُ خلاصةَ الخادمِ ولا تُعيدُ حسابَها: ما وصلَ في «total» هو ما يُعرَضُ،
// والفجواتُ المعلنِة تُقرَأُ لأنَّ المجموعَ وحدَهُ يُقنعُ صاحبَ الشاشةِ أنَّ ما لا يراهُ
// ليسَ ديناً. ولا كتابةَ هنا: لا مُخرِجَ قبضٍ ولا تعديلَ سطرٍ.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
  useAuth: () => ({ user: { id: 1 }, isAdmin: true, hasPermission: () => true }),
}));

const aging = {
  currency: 'SYP',
  asOf: '2026-12-30T12:00:00',
  notDue: 100000,
  d1To30: 150000,
  d31To60: 90000,
  d61To90: 70000,
  over90: 160000,
  total: 570000,
  clientCount: 3,
  invoiceCount: 6,
  coveredButUnmarked: 1,
  coveredButUnmarkedAmount: 125000,
  homelessInvoices: 1,
  homelessAmount: 120000,
  truncated: false,
  limit: 200,
  scope: 'subscriptions',
  excluded: ['ذممُ البضاعةِ (SalesInvoice): لا أساسَ ليرِيّاً محفوظاً لـ PaidAmount'],
  rows: [
    {
      clientId: 2, fullName: 'مشتركٌ ثانٍ', username: 'c2', phone: '0900000002', hasClient: true,
      invoiceCount: 1, notDue: 0, d1To30: 0, d31To60: 90000, d61To90: 0, over90: 0,
      total: 90000, oldestDaysOverdue: 45, oldestDueDate: '2026-11-15T00:00:00',
      invoices: [{
        invoiceId: 33, invoiceNumber: 'INV-0033', date: '2026-10-15T00:00:00',
        dueDate: '2026-11-15T00:00:00', total: 90000, paid: 0, outstanding: 90000,
        daysOverdue: 45, bucket: 2, status: 'Pending',
      }],
    },
    {
      clientId: 1, fullName: 'مشتركٌ أولٌ', username: 'c1', phone: '0900000001', hasClient: true,
      invoiceCount: 4, notDue: 100000, d1To30: 150000, d31To60: 0, d61To90: 70000, over90: 40000,
      total: 360000, oldestDaysOverdue: 400, oldestDueDate: '2025-11-25T00:00:00',
      invoices: [{
        invoiceId: 5, invoiceNumber: 'INV-0005', date: '2025-10-25T00:00:00',
        dueDate: '2025-11-25T00:00:00', total: 40000, paid: 0, outstanding: 40000,
        daysOverdue: 400, bucket: 4, status: 'Pending',
      }],
    },
    // بطاقةُ هذا السطرِ مُحِيَتْ، والدَّينُ باقٍ: جاءَ بلا اسمٍ وبلا رابطٍ، ومجموعُ
    // الخادمِ يدخلُهُ — فلا تُختبَرُ الشاشةُ على ردٍّ لا يُرسِلُهُ هذا الفرعُ من العقدِ.
    {
      clientId: 7, fullName: null, username: null, phone: null, hasClient: false,
      invoiceCount: 1, notDue: 0, d1To30: 0, d31To60: 0, d61To90: 0, over90: 120000,
      total: 120000, oldestDaysOverdue: 200, oldestDueDate: '2026-06-13T00:00:00',
      invoices: [{
        invoiceId: 71, invoiceNumber: 'INV-0071', date: '2026-05-14T00:00:00',
        dueDate: '2026-06-13T00:00:00', total: 120000, paid: 0, outstanding: 120000,
        daysOverdue: 200, bucket: 4, status: 'Pending',
      }],
    },
  ],
};

const renderPage = async () => {
  render(<MemoryRouter><Receivables /></MemoryRouter>);
  await waitFor(() => expect(api.get).toHaveBeenCalledWith('/receivables/aging', { params: {} }));
};

describe('شاشةُ الذممِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    api.put.mockReset();
    api.delete.mockReset();
    api.get.mockResolvedValue({ data: { success: true, data: aging } });
  });

  it('تعرضُ خلاصةَ الخادمِ كما وصلتْ ولا تجمعُ الأرقامَ من جديدٍ', async () => {
    await renderPage();

    expect(await screen.findByText(priced(aging.total, aging.currency))).toBeInTheDocument();
    expect(screen.getByText(priced(360000, 'SYP'))).toBeInTheDocument();
    expect(screen.getByText('3 مشتركاً · 6 فاتورة مفتوحة')).toBeInTheDocument();
    expect(api.get).toHaveBeenCalledTimes(1);
  });

  it('تُعلنُ ما لا يراهُ المجموعُ بدلَ أن تسكُتَ عنهُ', async () => {
    await renderPage();

    expect(await screen.findByText(/لم تُعلَّمْ مدفوعةً/)).toBeInTheDocument();
    expect(screen.getByText(/فاتورةٌ بلا بطاقةِ مشتركٍ/)).toBeInTheDocument();
    expect(screen.getByText(/غير مشمولٍ:/)).toBeInTheDocument();
  });

  it('تُعلنُ قيمةَ الدَّينِ الذي لا بطاقةَ لهُ لا عددَ سطورِهِ وحدَهُ', async () => {
    await renderPage();

    // عددُ الفواتيرَ وحدَهُ لا يقولُ للموظفِ أيَّ ليرةٍ لا تُطلَبُ من أحدٍ، فالشاشةُ
    // تذكُرُ القيمةَ التي أرسلَها الخادمُ حرفيّاً بدلَ أن تُخمِنَّها من الصفوفِ.
    const note = await screen.findByText(/داخلةٌ في الإجماليِ/);
    expect(note.textContent).toContain('1');
    expect(note.textContent).toContain(priced(120000, 'SYP'));
  });

  it('تقطعُ الرابطَ إلى بطاقةٍ مُحِيَتْ وتُبقيهِ لغيرِها', async () => {
    const { container } = render(<MemoryRouter><Receivables /></MemoryRouter>);
    await waitFor(() => expect(api.get).toHaveBeenCalled());

    // السطرُ باقٍ في الجدولِ لأنَّ الدَّينَ باقٍ، لكنَّ لا صفحةَ تُفتَحُ لرقمٍ لا بطاقةَ لهُ.
    expect(container.querySelector('a[href="/clients/7/overview"]')).toBeNull();
    expect(container.querySelector('a[href="/clients/2/overview"]')).not.toBeNull();
  });

  it('تُسمِّي سطرَ البطاقةِ المحيَّةِ بدلَ أن تترُكَ خانَتَهُ فراغاً', async () => {
    await renderPage();

    expect(await screen.findByText(/بطاقةُ هذا المشتركِ مُحِيَتْ/)).toBeInTheDocument();
  });

  it('تُسمِّي السقفَ الذي قرَّرَهُ الخادمُ لا سقفَها هي', async () => {
    api.get.mockResolvedValue({
      data: { success: true, data: { ...aging, truncated: true, limit: 50 } },
    });
    await renderPage();

    expect(await screen.findByText(/القائمةُ مقتطعةٌ عند أعلى 50 سطرٍ/)).toBeInTheDocument();
    expect(screen.queryByText(/مئتي سطرٍ/)).not.toBeInTheDocument();
  });

  it('تُرسِلُ سُؤالَ السُلَّةِ إلى الخادمِ ولا تُرشِّحُ الصفوفَ في المتصفِّحِ', async () => {
    await renderPage();
    api.get.mockClear();

    await userEvent.click(await screen.findByRole('combobox', { name: 'سلّة الاستحقاق' }));
    await userEvent.click(screen.getByRole('option', { name: 'متأخر أكثر من 90 يوماً' }));

    await waitFor(() => expect(api.get).toHaveBeenCalledWith(
      '/receivables/aging', { params: { bucket: '4' } },
    ));
  });

  it('تُفرِّدُ سطورَ المشتركِ عندَ الطلبِ وتُبقي الشاشةَ قراءةً لا كتابةً', async () => {
    await renderPage();

    expect(screen.queryByText('INV-0033')).not.toBeInTheDocument();
    const toggles = await screen.findAllByRole('button', { name: 'عرض الفواتير' });
    await userEvent.click(toggles[0]);
    expect(await screen.findByText('INV-0033')).toBeInTheDocument();

    expect(api.post).not.toHaveBeenCalled();
    expect(api.put).not.toHaveBeenCalled();
    expect(api.delete).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /حفظ/ })).not.toBeInTheDocument();
  });

  it('تُسمِّي الفراغَ فراغاً حين لا دينَ في النطاقِ', async () => {
    api.get.mockResolvedValue({ data: { success: true, data: { ...aging, rows: [], total: 0 } } });
    await renderPage();

    expect(await screen.findByText('لا ذممَ في هذا النطاقِ')).toBeInTheDocument();
  });
});
