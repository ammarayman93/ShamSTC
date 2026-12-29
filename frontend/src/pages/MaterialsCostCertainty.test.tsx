import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Materials from './Materials';

// البطاقةُ هي البابُ الذي تُدخَلُ منهُ التكلفةُ متأخّرةً: مئتا مادةٍ في المستودعاتِ
// ثمنُها لم يُسجَّلْ بعدُ، والشاشةُ التي لا تُخبِرُ أيُّها ينتظرُ ورقةً ولا تسمّي
// الورقةَ عندَ كتابتِها تترُكُ الدفاترَ تجمعُ أرباحاً على أرقامٍ لا شاهدَ لها.
// ما يُثبَتُ هنا ثلاثٌ: الوسمُ لا يُرقَّى وحدَهُ، والمستندُ يُطلَبُ معَ التأكيدِ لا
// بعدَهُ، والجدولُ يسمّي الرفَّ الذي لا ثمنَ لهُ.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));

const blindCard = {
  id: 11, code: 'R-11', name: 'راوترٌ بلا شاهدٍ', unit: 'قطعة', category: 'راوترات',
  costPrice: 40, sellPrice: 120, priceCurrency: 'USD',
  costPriceSyp: 520000, sellPriceSyp: 1560000,
  costConfidence: 'Unknown', costBasis: null,
  quantity: 4, minStockAlert: 2, isActive: true, hasImage: false, barcode: '',
};

const signedCard = {
  ...blindCard, id: 12, code: 'R-12', name: 'راوترٌ مُوقَّعٌ',
  costConfidence: 'Confirmed', costBasis: 'فاتورةُ موردٍ ٤٤',
};

const freeCard = {
  ...blindCard, id: 13, code: 'C-13', name: 'مصباحٌ لا ثمنَ لهُ',
  costPrice: 0, costPriceSyp: null, costConfidence: 'Unknown',
};

const route = (items: unknown[]) => {
  api.get.mockImplementation((url: string) => {
    if (url === '/materials') {
      return Promise.resolve({ data: { success: true, data: { data: items, total: items.length } } });
    }
    if (url === '/warehouses') return Promise.resolve({ data: { success: true, data: [] } });
    if (url.includes('/exchange-rates/latest')) {
      return Promise.resolve({ data: { success: true, data: { rate: 13000 } } });
    }
    return Promise.resolve({ data: { success: true, data: {} } });
  });
};

const openCard = async (user: ReturnType<typeof userEvent.setup>, name: string) => {
  const card = (await screen.findByText(name)).closest('button');
  expect(card).not.toBeNull();
  await user.click(card as HTMLElement);
};

const sentBody = () => {
  const [url, body] = api.put.mock.calls[0] as [string, Record<string, unknown>];
  return { url, body };
};

describe('بطاقةُ المادةِ: يقينُ الثمنِ ومصدرُهُ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    api.put.mockReset();
    api.put.mockResolvedValue({ data: { success: true, data: {} } });
    localStorage.clear();
  });

  it('البطاقةُ المجهولةُ تُفتَحُ على وجهِها ولا تُفتَحُ «مؤكدةً» لأنَّ أحداً لم يسألْها', async () => {
    route([blindCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوترٌ بلا شاهدٍ');
    const unknownButton = await screen.findByRole('button', { name: 'مجهولةٌ' });
    expect(unknownButton).toHaveAttribute('aria-pressed', 'true');
    // خانةُ المستندِ لا تظهرُ قبلَ أنْ يدّعيَ أحدٌ يقيناً: طلبُ ورقةٍ لرقمٍ مجهولٍ
    // يعني أنَّ الشاشةِ تعرفُ ما لا يعرفُهُ صاحبُها.
    expect(screen.queryByLabelText('المستندُ الذي يقومُ عليهِ الرقمُ')).toBeNull();
  });

  it('الحفظُ بلا يدٍ على الوسمِ لا يُرقِّي بطاقةً: الرقمُ يبقى كما كانَ مجهولاً', async () => {
    route([blindCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوترٌ بلا شاهدٍ');
    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    await waitFor(() => expect(api.put).toHaveBeenCalled());
    const { url, body } = sentBody();
    expect(url).toBe('/materials/11');
    expect(body.costConfidence).toBe('Unknown');
    expect(body.costSourceReference).toBeNull();
  });

  it('التأكيدُ يسمِّي ورقَتَهُ في الطلبِ نفسِهِ: رقمٌ بلا مستندٍ لا يُرسَلُ مؤكَّداً', async () => {
    route([blindCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوترٌ بلا شاهدٍ');
    await user.click(screen.getByRole('button', { name: 'مؤكدةٌ بمستندٍ' }));

    const reference = await screen.findByLabelText('المستندُ الذي يقومُ عليهِ الرقمُ');
    // الخانةُ تُفتَحُ فارغةً لا بالمستندِ المحفوظِ لرقمٍ آخرَ: الشاهدُ خبرٌ عن أصلِ الرقمِ.
    expect(reference).toHaveValue('');
    await user.type(reference, 'جردُ ١٨/١١');

    await user.click(screen.getByRole('button', { name: 'حفظ' }));
    await waitFor(() => expect(api.put).toHaveBeenCalled());
    const { body } = sentBody();
    expect(body.costConfidence).toBe('Confirmed');
    expect(body.costSourceReference).toBe('جردُ ١٨/١١');
  });

  it('البطاقةُ الموقَّعةُ تُعرَضُ بوسمِها وبورقتِها المحفوظةِ معاً', async () => {
    route([signedCard]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوترٌ مُوقَّعٌ');
    expect(await screen.findByRole('button', { name: 'مؤكدةٌ بمستندٍ' }))
      .toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByText('المحفوظُ: فاتورةُ موردٍ ٤٤')).toBeInTheDocument();
  });

  it('جدولُ الموادِ يسمّي الرفَّ الذي لا ثمنَ لهُ: لا صفرٌ يقرَأُهُ المُشغِّلُ مجاناً', async () => {
    localStorage.setItem('materials.view', 'table');
    route([freeCard, signedCard]);
    render(<Materials />);

    await screen.findByText('مصباحٌ لا ثمنَ لهُ');
    expect(screen.getByText('بلا ثمنِ شراءٍ')).toBeInTheDocument();
    expect(screen.getByText('مؤكدةٌ بمستندٍ')).toBeInTheDocument();
  });
});
