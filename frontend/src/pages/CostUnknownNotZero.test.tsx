import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Materials from './Materials';
import Inventory from './Inventory';

// غيابُ التكلفةِ حالةٌ في الدفترِ لا رقمٌ: بطاقةٌ ثمنُها لم يُسجَّلْ تُقرَأُ «مجهولةً»،
// أمّا صفرُها فيُقرَأُ «بضاعةٌ مجاناً» فيبنى عليهِ ربحٌ وتقييمُ رفٍّ لا سببَ لهُما.
// الشاشةُ التي تملأُ المربّعَ بصفرٍ محفوظٍ ثم ترسلُ ما في المربّعِ تصنعُ هذا الكذبَ
// بغيرِ يدٍ قصدَتْهُ. ما يُثبَتُ هنا: الفارغُ لا يُرسَلُ، والمحفوظُ لا يُمحُو إلا
// بإجراءٍ صريحٍ يُؤكَّدُ، والقيمةُ المُجمَّعةُ تسمِّي وحداتِها التي لا ثمنَ لها.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const ask = vi.hoisted(() => vi.fn(async () => false));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));
vi.mock('../components/Confirm', () => ({ useConfirm: () => ask }));

const blindCard = {
  id: 21, code: 'L-21', name: 'مصباحٌ لم يُسعَّرْ', unit: 'قطعة', category: 'إنارة',
  costPrice: 0, sellPrice: 90, priceCurrency: 'USD',
  costPriceSyp: null, sellPriceSyp: null,
  costConfidence: 'Unknown', costBasis: null,
  quantity: 7, minStockAlert: 1, isActive: true, hasImage: false, barcode: '',
};
const pricedCard = {
  ...blindCard, id: 22, code: 'R-22', name: 'راوترٌ بمئةٍ',
  costPrice: 100, sellPrice: 140, costConfidence: 'Estimated',
};

const route = (path: string, items: unknown[]) => {
  api.get.mockImplementation((url: string) => {
    if (url === path) return Promise.resolve({ data: { success: true, data: { data: items, total: items.length } } });
    if (url === '/warehouses') return Promise.resolve({ data: { success: true, data: [] } });
    if (url.includes('/exchange-rates/latest')) return Promise.resolve({ data: { success: true, data: { rate: 13000 } } });
    return Promise.resolve({ data: { success: true, data: [] } });
  });
};

const openCard = async (user: ReturnType<typeof userEvent.setup>, name: string) => {
  const card = (await screen.findByText(name)).closest('button');
  expect(card).not.toBeNull();
  await user.click(card as HTMLElement);
};

const sentBody = () => (api.put.mock.calls[0] as [string, Record<string, unknown>])[1];

const products = [
  { ...pricedCard, modelNumber: '', serialNumber: '' },
  { ...blindCard, modelNumber: '', serialNumber: '' },
];

describe('التكلفةُ المجهولةُ لا تصيرُ صفراً على الشاشةِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    api.put.mockReset();
    api.put.mockResolvedValue({ data: { success: true, data: {} } });
    ask.mockClear();
    ask.mockResolvedValue(false);
    localStorage.clear();
  });

  it('بطاقةٌ بلا ثمنٍ: تُفتَحُ فارغةً وحفظُها لا يبعثُ رقماً', async () => {
    route('/materials', [blindCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'مصباحٌ لم يُسعَّرْ');
    // مربّعُ number فارغٌ لا يحملُ صفرًا: القيمةُ الحرفيةُ لا المحوَّلةُ ما يُثبِتُ الجهلَ.
    expect((screen.getByLabelText('سعر التكلفة') as HTMLInputElement).value).toBe('');

    await user.click(screen.getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(api.put).toHaveBeenCalled());
    const body = sentBody();
    expect(body).not.toHaveProperty('costPrice');
    expect(ask).not.toHaveBeenCalled();
  });

  it('مسحُ ثمنٍ محفوظٍ لا يُمحُو إلا بإقرارٍ: رفضٌ بلا طلبٍ، وقبولٌ بجهلٍ مسمّى', async () => {
    route('/materials', [pricedCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوترٌ بمئةٍ');
    const cost = screen.getByLabelText('سعر التكلفة');
    await user.clear(cost);
    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    await waitFor(() => expect(ask).toHaveBeenCalled());
    expect(api.put).not.toHaveBeenCalled();

    ask.mockResolvedValue(true);
    await user.click(screen.getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(api.put).toHaveBeenCalled());
    const body = sentBody();
    expect(body.costPrice).toBe(0);
    expect(body.costConfidence).toBe('Unknown');
  });

  it('شاشةُ المنتجاتِ: لا صفرَ في المربّعِ، ولا محوَ رقمٍ بلمسةٍ عابرةٍ', async () => {
    route('/products', products);
    const user = userEvent.setup();
    render(<Inventory />);

    const row = (await screen.findByText('راوترٌ بمئةٍ')).closest('tr');
    await user.click(within(row as HTMLElement).getAllByRole('button')[0]);

    const cost = await screen.findByLabelText('سعر الشراء');
    expect(cost).toHaveValue(100);
    await user.clear(cost);
    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    await waitFor(() => expect(ask).toHaveBeenCalled());
    expect(api.put).not.toHaveBeenCalled();
  });

  it('قيمةُ المخزونِ تسمّي بطاقاتِها التي لا ثمنَ لها بدلَ أن تجمعَها مجاناً', async () => {
    route('/products', products);
    render(<Inventory />);

    await screen.findByText('مصباحٌ لم يُسعَّرْ');
    expect(await screen.findByText(/1 بطاقةٌ بلا ثمنِ شراءٍ/)).toBeInTheDocument();
  });
});
