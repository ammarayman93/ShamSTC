import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Inventory from './Inventory';
import Sales from './Sales';
import SalesInvoices from './SalesInvoices';

// ثلاثُ شاشاتٍ تُسمّي «كاميرا» في مكانٍ مختلف تماماً: فاتورةُ المبيعاتِ تُضيفُ سطراً،
// وبيعُ المخزونِ ينتقي مادةً من القائمة، والمخزونُ يسألُ البحثَ. المشتركُ بينها أنَّ
// فكلّ شاشةٍ تُثبتُ هنا ثلاثةَ أشياءَ: زرٌّ ظاهرٌ,
// ونقطةُ نهايةٍ صحيحةٌ، ونتيجةٌ تُرى. بلا هذا العقدِ كانَ كلُّ زرٍّ يُضافُ ثم ينكسرُ// بصمتٍ لأنَّ المُعدِّلَ التالي قرأَ الحقلَ لا الماسحَ.

const CODE = '6291041500213';
const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({ useAuth: () => ({ isAdmin: true, hasPermission: () => true }) }));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(async () => true) }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));

// الماسحُ الحقيقيُّ يستدعي getUserMedia ويحمّل @zxing عندَ الفتح: لا كاميرا في jsdom
// ولا معنى لانتظارِ إطارٍ في اختبارٍ. الوهميُّ يقومُ بما تفعلُهُ الكاميرا فقط — يُلقي
// الرقمَ في onDetected — فيبقى الاختبارُ على ما تفعلُهُ الشاشةُ بالرقمِ لا على القراءة.
// والبوابةُ إلى body لا اختيارٌ للزينة: مديرُ نوافذِ MUI يُخفي ما عدا الحوارَ المفتوحَ
// بـ visibility:hidden، فلو رُكِّبَ الماسحُ الوهميُّ في شجرةِ الصفحةِ لَبقيَ خارجَ
// شجرةِ الوصولِ ولم تراه findByRole — وهوَ في الحقيقةِ ينفذُ من Portalٍ كما ينفذُ الحوار.
vi.mock('../components/BarcodeScanner', async () => {
  const { createPortal } = await import('react-dom');
  return {
    default: ({ open, onClose, onDetected }: { open: boolean; onClose: () => void; onDetected: (code: string) => void }) =>
      open
        ? createPortal(
            <div role="dialog" aria-label="ماسحٌ وهمي">
              <button type="button" onClick={() => onDetected('6291041500213')}>محاكاة التقاط بالكاميرا</button>
              <button type="button" onClick={onClose}>إغلاقُ الماسح</button>
            </div>,
            document.body,
          )
        : null,
  };
});

// المادةُ الملتقطةُ ليست في القوائمِ المحمولةِ في أيٍّ من الشاشاتِ الثلاث: اختبارُ
// «نتيجةٌ تُرى» يفشلُ لو كانت في القائمةِ أصلاً، لأنَّ الإخفاءَ كانَ سيظهرُ ناجحاً
// ولو نسيَتِ الشاشةُ أن تُدرجَها.
const scanned = {
  id: 41, code: 'R-24', name: 'راوتر H24', modelNumber: 'H24', barcode: CODE,
  sellPrice: 120, priceCurrency: 'USD', quantity: 7,
};

const emptyList = { data: { success: true, data: { data: [], total: 0 } } };

describe('كاميراُ الباركودِ في الشاشاتِ الثلاث', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.get.mockImplementation((url: string) => {
      if (url.startsWith('/materials/by-barcode/')) {
        return Promise.resolve({ data: { success: true, data: scanned } });
      }
      return Promise.resolve(emptyList);
    });
  });

  it('فاتورةُ المبيعاتِ تضيفُ سطراً بالماسحِ وتسألُ by-barcode', async () => {
    const user = userEvent.setup();
    render(<SalesInvoices />);

    await user.click(await screen.findByRole('button', { name: 'فاتورة جديدة' }));
    await user.click(await screen.findByRole('button', { name: 'التقاط باركود المادة' }));
    await user.click(await screen.findByRole('button', { name: 'محاكاة التقاط بالكاميرا' }));

    // لا الحقلُ المكتوبُ بيدِه: الكاميراُ تُمرّرُ رقمَها، فلو بقيَ المصدرُ هو state
    // «scan» لكانت النقرةُ تُضيفُ سطراً فارغاً أو لا شيء.    await waitFor(() => expect(api.get).toHaveBeenCalledWith(`/materials/by-barcode/${CODE}`));
    expect(await screen.findByText(/راوتر H24/)).toBeInTheDocument();
  });

  it('بيعُ المخزونِ يُدرجُ المادةَ الملتقطةَ في القائمةِ ثم ينتقيها', async () => {
    const user = userEvent.setup();
    render(<Sales />);

    await user.click(await screen.findByRole('button', { name: 'عملية بيع جديدة' }));
    await user.click(await screen.findByRole('button', { name: 'التقاط باركود المادة' }));
    await user.click(await screen.findByRole('button', { name: 'محاكاة التقاط بالكاميرا' }));

    await waitFor(() => expect(api.get).toHaveBeenCalledWith(`/materials/by-barcode/${CODE}`));

    // المستطيلُ يقرأُ من قائمةِ /products لا من جوابِ الماسحِ وحدَه: بلا إدراجٍ كانت
    // المادةُ ستُختارُ وتظهرُ خانةُ المنتجِ فارغةً — اختيارٌ لا يُرى ثم بيعٌ لا يُدرَك.
    expect(await screen.findByText(/من المسح/)).toBeInTheDocument();
    const combo = screen.getByRole('combobox', { name: 'المنتج *' });
    await waitFor(() => expect(combo).toHaveTextContent('راوتر H24'));
  });

  it('المخزونُ يسألُ البحثَ بالاسمِ والموديلِ والسيريالِ لا بالباركود', async () => {
    const user = userEvent.setup();
    render(<Inventory />);

    await user.click(await screen.findByRole('button', { name: 'التقاط بالكاميرا' }));
    await user.click(await screen.findByRole('button', { name: 'محاكاة التقاط بالكاميرا' }));

    // /products لا يعرفُ عمودَ الباركودِ (ProductService.cs:31)، فوعدُ «مادةٌ
    // بالباركودِ الفلانيِّ» كذبٌ على هذهِ الشاشةِ — السؤالُ بحثٌ، والنتيجةُ صريحةٌ.
    await waitFor(() =>
      expect(api.get).toHaveBeenCalledWith('/products', {
        params: expect.objectContaining({ search: CODE }),
      }));
    expect(await screen.findByText(/بحثٌ عن/)).toBeInTheDocument();
    // نقطةُ by-barcode مطابقةٌ تامّةٌ للباركودِ أو للرمزِ فقط؛ لو سُئِلَت هنا لكانت
    // الشاشةُ تعدُ بما لا تُطيقُ: رقمُ سيريالٍ لا يظهرُ في عمودِ الباركودِ لا يُوجد.
    expect(api.get.mock.calls.every(([u]: string[]) => !String(u).startsWith('/materials/by-barcode'))).toBe(true);
  });
});
