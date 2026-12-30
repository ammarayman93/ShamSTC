import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import SalesInvoices from './SalesInvoices';
import PurchaseInvoices from './PurchaseInvoices';

// الخادمُ يرفضُ حذفَ فاتورةٍ خلَّفتْ حركاتٍ وقيوداً إن لم يُرسَل سببٌ، لكنَّ شاشةً
// تُرسِلُ بلاهُ ثم تعرضُ رسالةَ الرفضِ تاركةً الموظّفَ يخمّنُ ما ناقصٌ — شاشةٌ لا تُعلِّمُ
// صاحبَها بل تُفاجئُهُ. ما يُثبَتُ هنا أنَّ السؤالَ يقعُ قبلَ الطلبِ: السببُ شرطُ الزرِّ،
// وأنَّ المسودّةَ البكرَ لم تُحمَّلْ هذا الشرطَ لأنَّ حذفَها لا يمحُو شاهداً.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const ask = vi.hoisted(() => vi.fn(async () => true));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({ useAuth: () => ({ user: { id: 1 }, isAdmin: true, hasPermission: () => true }) }));
vi.mock('../components/Confirm', () => ({ useConfirm: () => ask }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));

const stamped = {
  id: 1, invoiceNumber: 'INV-24', clientName: 'عميل', supplierName: 'مورد',
  date: '2026-12-20T10:00:00Z', currency: 'SYP', total: 245,
  paymentStatus: 'Paid', itemsCount: 2, hasLedgerEffect: true,
};
const draft = { ...stamped, id: 2, invoiceNumber: 'INV-25', hasLedgerEffect: false };

const route = (path: string, rows: any[]) => {
  api.get.mockImplementation((url: string) => {
    if (url === path) return Promise.resolve({ data: { success: true, data: { data: rows, total: rows.length } } });
    if (url.includes('/exchange-rates/latest')) return Promise.resolve({ data: { success: true, data: { rate: 13000 } } });
    return Promise.resolve({ data: { success: true, data: [] } });
  });
};

const STAMPED_BUTTON = 'فاتورةٌ مرحَّلةٌ: حذفٌ بمسؤوليَّةٍ';
const REASON = 'تصحيحُ إدخالٍ: المستندُ كُتِبَ مرتينِ';

const eraseButton = async () => screen.findByRole('button', { name: 'حذفٌ نهائيٌّ' });

describe('حارسُ حذفِ الفواتيرِ على الشاشةِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.delete.mockReset();
    ask.mockClear();
  });

  it('مرحَّلةُ البيعِ: لا طلبَ ولا زرَّ قبلَ سببٍ مسمّى', async () => {
    route('/sales-invoices', [stamped]);
    const user = userEvent.setup();
    render(<SalesInvoices />);

    await user.click(await screen.findByRole('button', { name: STAMPED_BUTTON }));
    const field = await screen.findByLabelText('سببُ الحذفِ');
    const confirm = await eraseButton();

    // الفراغُ والمسافاتُ سواءٌ: ما يُنسبُ لصاحبِهِ هو الكلامُ لا خانةٌ ممتلئةٌ.
    expect(confirm).toBeDisabled();
    await user.type(field, '   ');
    expect(confirm).toBeDisabled();
    expect(api.delete).not.toHaveBeenCalled();

    await user.type(field, REASON);
    expect(confirm).toBeEnabled();
    await user.click(confirm);

    await waitFor(() => expect(api.delete).toHaveBeenCalledWith(
      `/sales-invoices/1?reason=${encodeURIComponent(REASON)}`,
    ));
  });

  it('مسودّةُ البيعِ بلا أثرٍ: تذهبُ بنقرةِ تأكيدٍ واحدةٍ وسببٍ غيرِ مطلوبٍ', async () => {
    route('/sales-invoices', [draft]);
    const user = userEvent.setup();
    render(<SalesInvoices />);

    await user.click(await screen.findByRole('button', { name: 'حذف' }));

    await waitFor(() => expect(api.delete).toHaveBeenCalledWith('/sales-invoices/2'));
    expect(ask).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('button', { name: 'حذفٌ نهائيٌّ' })).not.toBeInTheDocument();
  });

  it('مرحَّلةُ الشراءِ: تُرسَلُ بسببٍ كما تُرسلُ فاتورةُ البيعِ', async () => {
    route('/purchase-invoices', [stamped]);
    const user = userEvent.setup();
    render(<PurchaseInvoices />);

    await user.click(await screen.findByRole('button', { name: STAMPED_BUTTON }));
    await user.type(await screen.findByLabelText('سببُ الحذفِ'), REASON);
    await user.click(await eraseButton());

    await waitFor(() => expect(api.delete).toHaveBeenCalledWith(
      `/purchase-invoices/1?reason=${encodeURIComponent(REASON)}`,
    ));
    expect(ask).not.toHaveBeenCalled();
  });

  it('التراجعُ بعدَ كتابةِ السببِ لا يمحُو شيئاً', async () => {
    route('/sales-invoices', [stamped]);
    const user = userEvent.setup();
    render(<SalesInvoices />);

    await user.click(await screen.findByRole('button', { name: STAMPED_BUTTON }));
    await user.type(await screen.findByLabelText('سببُ الحذفِ'), REASON);
    await user.click(await screen.findByRole('button', { name: 'تراجع' }));

    expect(api.delete).not.toHaveBeenCalled();
    await waitFor(() => expect(screen.queryByLabelText('سببُ الحذفِ')).not.toBeInTheDocument());
  });
});
