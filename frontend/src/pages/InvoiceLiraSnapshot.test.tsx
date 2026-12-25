import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import SalesInvoices from './SalesInvoices';
import PurchaseInvoices from './PurchaseInvoices';
import { LINE_SNAPSHOT_MISSING, liraMirror, priced } from '../services/money';

// سطرُ الفاتورةِ وُقِّعَ مرّةً واحدةً: ليرتُهُ هي ليرةُ يومِ التوقيعِ لا يومِ القراءةِ.
// ما يُثبَتُ هنا أنَّ الشاشةَ تعرضُ اللقطةَ المجمَّدةَ وتسمِّي غيابَها — لأنَّ إعادةَ
// حسابِها بسوقِ اليومِ تُغيِّرُ رقمَ فاتورةٍ دُفِعََت قبلَ عامٍ، وتُبقي الموظّفَ
// يواجهُ دفترَ صندوقٍ لا يطابقُ المستندَ الذي في يدِهِ.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({ useAuth: () => ({ user: { id: 1 }, isAdmin: true, hasPermission: () => true }) }));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(async () => true) }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));

const rows = (items: unknown[]) => ({ data: { success: true, data: { data: items, total: items.length } } });

const signedLine = {
  id: 11, productId: 7, productCode: 'R-7', productName: 'راوتر NB6',
  quantity: 2, lineTotal: 240, unitPrice: 120, unitCost: 40,
  priceSyp: 1560000, exchangeRate: 13000,
};
const ancientLine = {
  id: 12, productId: 8, productCode: 'C-8', productName: 'كابل RJ45',
  quantity: 1, lineTotal: 5, unitPrice: 5, unitCost: 5,
  priceSyp: null, exchangeRate: null,
};
const usdInvoice = {
  id: 1, invoiceNumber: 'INV-24', supplierName: 'مورد', clientName: 'عميل',
  date: '2026-12-20T10:00:00Z', currency: 'USD', total: 245, totalBase: 3185000,
  exchangeRate: 13000, paymentStatus: 'Paid', paidAmount: 245, itemsCount: 2,
  items: [signedLine, ancientLine],
};

const route = (detailPath: string) => {
  api.get.mockImplementation((url: string) => {
    if (url === detailPath) return Promise.resolve({ data: { success: true, data: usdInvoice } });
    if (url.includes('/exchange-rates/latest')) {
      return Promise.resolve({ data: { success: true, data: { rate: 13000 } } });
    }
    if (url === '/sales-invoices' || url === '/purchase-invoices') {
      return Promise.resolve(rows([{ ...usdInvoice, clientName: 'عميل', supplierName: 'مورد' }]));
    }
    return Promise.resolve({ data: { success: true, data: [] } });
  });
};

const openDetail = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await screen.findByRole('button', { name: 'عرض الفاتورة' }));
  await waitFor(() => expect(api.get).toHaveBeenCalledWith('/sales-invoices/1'));
};

describe('لقطةُ الليرةِ على سطرِ المستندِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    api.put.mockReset();
    api.delete.mockReset();
  });

  it('فاتورةُ البيعِ: سطرٌ بلقطتِهِ وسطرٌ يسمِّي غيابَها', async () => {
    route('/sales-invoices/1');
    const user = userEvent.setup();
    render(<SalesInvoices />);

    await openDetail(user);

    expect(await screen.findByText(priced(120, 'USD'))).toBeInTheDocument();
    const lines = await screen.findAllByTestId('price-mirror-line');
    expect(lines).toHaveLength(2);
    expect(lines[0]).toHaveTextContent(liraMirror(1560000, 'USD'));
    expect(lines[1]).toHaveTextContent(LINE_SNAPSHOT_MISSING);
  });

  it('فاتورةُ الشراءِ: التكلفةُ بعملةِ المستندِ وليرةُ يومِها تحتَها', async () => {
    route('/purchase-invoices/1');
    const user = userEvent.setup();
    render(<PurchaseInvoices />);

    await user.click(await screen.findByRole('button', { name: 'عرض الفاتورة' }));
    await waitFor(() => expect(api.get).toHaveBeenCalledWith('/purchase-invoices/1'));

    expect(await screen.findByText(priced(40, 'USD'))).toBeInTheDocument();
    const lines = await screen.findAllByTestId('price-mirror-line');
    expect(lines).toHaveLength(2);
    expect(lines[0]).toHaveTextContent(liraMirror(1560000, 'USD'));
  });
});
