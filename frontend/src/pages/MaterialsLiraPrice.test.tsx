import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Materials from './Materials';
import { MANUAL_PRICE_LABEL, liraMirror, priced } from '../services/money';

// بطاقةُ المادةِ هي المكانُ الذي يُقرأُ فيهِ السعرُ مرتين: مرةً بما يُباعُ بهِ،
// ومرةً بما يسمعُهُ الزبونُ. الشاشةُ وحدها لا تُثبتُ شيئاً — ما يُثبَتُ هنا أنَّ
// السطرَ الثاني من الخادِمِ لا من سوقِ الشاشةِ، وأنَّ يدَ الليرةِ تُرسَلُ رقمَها
// لا رقمَ الدولارِ، فبطاقةٌ تُرسَلُ بالعملةِ لا بليرةِ الموظّفِ تُخزِّنُ غيرَ ما رآهُ.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));

const usdMaterial = {
  id: 7, code: 'R-7', name: 'راوتر NB6', unit: 'قطعة', category: 'راوترات',
  costPrice: 40, sellPrice: 120, priceCurrency: 'USD',
  costPriceSyp: 520000, sellPriceSyp: 1560000, priceManualOverride: true,
  quantity: 4, minStockAlert: 2, isActive: true, hasImage: false, barcode: '',
};

const sypMaterial = {
  ...usdMaterial, id: 8, code: 'C-8', name: 'كابل RJ45', priceCurrency: 'SYP',
  costPrice: 3000, sellPrice: 9000, costPriceSyp: null, sellPriceSyp: null,
  priceManualOverride: false,
};

const listPage = (items: unknown[]) => ({
  data: { success: true, data: { data: items, total: items.length } },
});

const route = (items: unknown[]) => {
  api.get.mockImplementation((url: string) => {
    if (url === '/materials') return Promise.resolve(listPage(items));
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

describe('بطاقةُ المادةِ: سطرانِ ويدٌ ليرِيَّةٌ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    api.put.mockReset();
    api.put.mockResolvedValue({ data: { success: true, data: {} } });
    localStorage.clear();
  });

  it('الدولارُ بعملتِهِ وتحتَهُ ليرتُهُ المحسوبُ، معَ شارةِ اليدِ', async () => {
    route([usdMaterial]);
    render(<Materials />);

    await screen.findByText('راوتر NB6');
    expect(screen.getByText(priced(120, 'USD'))).toBeInTheDocument();
    expect(screen.getByTestId('price-mirror-line')).toHaveTextContent(liraMirror(1560000, 'USD'));
    expect(screen.getByTestId('manual-price-chip')).toHaveTextContent(MANUAL_PRICE_LABEL);
  });

  it('بطاقةٌ ليرِيَّةٌ لا تُكرَّرُ نفسَها ولا تُوسَمُ بيدٍ لم تكتبْها', async () => {
    route([sypMaterial]);
    render(<Materials />);

    await screen.findByText(priced(9000, 'SYP'));
    expect(screen.queryByTestId('price-mirror-line')).toBeNull();
    expect(screen.queryByTestId('manual-price-chip')).toBeNull();
  });

  it('يدُ الليرةِ تُرسَلُ وحدَها: لا طلبٌ يحملُ البيعَ دولاراً وليرةً معاً', async () => {
    route([usdMaterial]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوتر NB6');
    const liraField = await screen.findByLabelText('بيعُ الليرةِ (باليدِ)');
    await user.type(liraField, '1500000');

    // الحقلُ المملوءُ يُنشِبُ أخاهُ: رقمٌ باقٍ في دولارِ البيعِ مع ليرةٍ مكتوبةٍ
    // هو الطلبُ الذي يرفضُهُ الخادِمُ، فلا تُرسَلُ الشاشةُ طلباً يُرفضُ.
    expect(screen.getByLabelText('سعر البيع')).toBeDisabled();

    await user.click(screen.getByRole('button', { name: 'حفظ' }));

    await waitFor(() => expect(api.put).toHaveBeenCalled());
    const [url, body] = api.put.mock.calls[0] as [string, Record<string, unknown>];
    expect(url).toBe('/materials/7');
    expect(body.sellPriceSyp).toBe(1500000);
    expect(body).not.toHaveProperty('sellPrice');
    expect(body.costPrice).toBe(40);
  });

  it('لا يدَ ليرِيَّةَ في بطاقةٍ ليرِيَّةٍ: حقلٌ ثانٍ تحتَ الرقمِ نفسِهِ كذبٌ', async () => {
    route([sypMaterial]);
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'كابل RJ45');
    await screen.findByLabelText('سعر البيع');
    expect(screen.queryByLabelText('بيعُ الليرةِ (باليدِ)')).toBeNull();
    expect(screen.queryByLabelText('تكلفةُ الليرةِ (باليدِ)')).toBeNull();
  });

  it('بلا سعرِ صرفٍ مسجَّلٍ تُغلَقُ اليدُ وتُسمَّى العلةُ', async () => {
    api.get.mockImplementation((url: string) => {
      if (url === '/materials') return Promise.resolve(listPage([usdMaterial]));
      if (url === '/warehouses') return Promise.resolve({ data: { success: true, data: [] } });
      if (url.includes('/exchange-rates/latest')) {
        return Promise.resolve({ data: { success: true, data: null } });
      }
      return Promise.resolve({ data: { success: true, data: {} } });
    });
    const user = userEvent.setup();
    render(<Materials />);

    await openCard(user, 'راوتر NB6');
    const liraField = await screen.findByLabelText('بيعُ الليرةِ (باليدِ)');
    expect(liraField).toBeDisabled();
    // الحقلانِ معاً يُغلَقانِ بالعلةِ نفسِها: سطرٌ يسمِّيها لكلِّ حقلٍ أصدقُ من
    // تنبيهٍ عامٍ يتركُ الموظّفَ يبحثُ عن الحقلِ الذي قصَدَهُ.
    expect(await screen.findAllByText('لا سعرَ صرفٍ مسجَّلاً اليومَ، فلا تُترجَمُ ليرةٌ إلى دولارِ البطاقةِ'))
      .toHaveLength(2);
  });
});
