import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import SalesInvoices from './SalesInvoices';

// الجولةُ الرابعةُ وجدتْ «settlementRate» في جسمِ الطلبِ يُغيِّرُ رقمَ الدفترِ بيدِ من
// لا يملكُهُ، والجولةُ الخامسةُ ردَّتْهُ في الخادمِ إلى سعرِ الدفترِ إلا برمزٍ صريحٍ.
// هذا الملفُ يحرسُ الوجهَ الثانيَ من القرارِ: الشاشةُ لا تدعوُ الموظفَ أن يكتبَ سعراً
// لا يُقبَلُ منهُ — فـ«عدّله إن كانَ سعرُ صفقتِكَ غيرَ ذلكَ» كانتْ تعليماً بالتلاعبِ
// لأكثرَ الناسِ حسنَ نيَّةٍ. والواجهةُ راحةُ عينٍ لا حارسٌ (الحارسُ في الخدمةِ)، لذا
// تُثبَتُ الحقيقةُ مرتينِ: سلوكُ المستطيلِ على شاشةٍ حقيقيةٍ، وسطرُ الحراسةِ في كلِّ
// شاشةٍ تُرسِلُ سعراً، حتى لا تُضافَ شاشةٌ جديدةٌ بسطرٍ لم يحرسْهُ أحدٌ.

const HERE = dirname(fileURLToPath(import.meta.url));
// الشاشاتُ التي تُرسِلُ سعراً في جسمِ الطلبِ. أمّا «بطاقةُ المادةِ» فتحوّلُ سعرَ الرفِّ
// ولا تحرّكُ مالاً، وأمّا شاشةُ الصناديقِ فبابُها «Admin» نصًّا في «AccountingController»
// — لا يدَ لأحدٍ غيرِها على الدفترِ من هناك.
const RATE_PAGES = [
  'SalesInvoices.tsx', 'PurchaseInvoices.tsx', 'Invoices.tsx', 'Clients.tsx',
  'HrPayroll.tsx', 'Quotations.tsx', 'Requests.tsx',
];

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const auth = vi.hoisted<{ permissions: string[] }>(() => ({ permissions: [] }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
  useAuth: () => ({
    user: { id: 1, role: 'Employee' },
    isAdmin: false,
    hasPermission: (code: string) => auth.permissions.includes(code),
  }),
}));
vi.mock('../components/Confirm', () => ({ useConfirm: () => vi.fn(async () => true) }));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));
vi.mock('../components/BarcodeScanner', () => ({ default: () => null }));

const emptyList = () => ({ data: { success: true, data: { data: [], total: 0 } } });

const route = () => {
  api.get.mockImplementation((url: string) => {
    if (url.includes('/exchange-rates/latest')) {
      return Promise.resolve({ data: { success: true, data: { rate: 13000 } } });
    }
    return Promise.resolve(emptyList());
  });
};

const openCreate = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await screen.findByRole('button', { name: 'فاتورة جديدة' }));
  return screen.findByLabelText('سعر الصرف');
};

describe('حقلُ السعرِ في الواجهةِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    auth.permissions = [];
    route();
  });

  it('بلا رمزٍ يقبلُ سعراً لا يُرسَلُ: المستطيلُ مقفولٌ والرسالةُ تسمّي الرمزَ', async () => {
    const user = userEvent.setup();
    render(<SalesInvoices />);
    const field = await openCreate(user);

    // والقيمةُ نفسها فارغةٌ، لا صفرٌ ولا سعرُ الأمسِ: ما يُرسَلُ هو ما يراهُ الدفترُ.
    expect(field).toBeDisabled();
    expect((field as HTMLInputElement).value).toBe('');
    await waitFor(() => expect(
      screen.getByText(/cashboxes\.rate\.override/)
    ).toBeInTheDocument());
  });

  it('وبالرمزِ يدٌ تكتبُ سعراً وتُشهَدُ عليهِ في السجلِّ', async () => {
    auth.permissions = ['cashboxes.rate.override'];
    const user = userEvent.setup();
    render(<SalesInvoices />);
    const field = await openCreate(user);

    expect(field).not.toBeDisabled();
    await user.type(field, '12500');
    expect(field).toHaveValue(12500);
  });
});

describe('كلُّ شاشةٍ تُرسِلُ سعراً تحرُسُها الكلمةُ نفسُها', () => {
  it.each(RATE_PAGES)('%s تُقفِلُ حقولَ السعرِ بغيرِ الرمزِ', (page) => {
    const source = readFileSync(join(HERE, page), 'utf8');

    expect(source).toContain('const maySetRate = useRateAuthority();');

    // من «label=» إلى إغلاقِ الوسمِ، لا من «<TextField» إلى آخرَ: وسمٌ طويلٌ قد يبتلعُ
    // ما بعدَهُ فتُنسى الشاشةُ خاويةً. و«سعرُ البيعِ» و«سعرُ التكلفةِ» ثمنُ بضاعةٍ يُكتبُ
    // حرًّا، أمّا ما اسمُهُ صرفٌ أو تسويةٌ أو «في الدفترِ» فهوَ سعرُ العملةِ الداخلُ في
    // جسمِ الطلبِ — وذاكُمُ وحدَهُ يُحرَسُ.
    const rateFields = [...source.matchAll(
      /label=\{?\s*["'`][^"'`\n]*(سعر الصرف|سعر التسوية|يومَ التحويل|في الدفتر)([\s\S]{0,1200}?)(?:\/>|<\/TextField>)/g,
    )];

    expect(rateFields.length).toBeGreaterThan(0);
    for (const field of rateFields) {
      // والمقارنةُ حرفيَّةٌ: تساهلٌ هنا يعني مستطيلًا يحررُهُ كلُّ من فتحَ الشاشةِ.
      expect(field[2]).toContain('disabled={!maySetRate}');
    }
  });
});
