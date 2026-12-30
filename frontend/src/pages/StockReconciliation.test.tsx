import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import StockReconciliation from './StockReconciliation';

// شرطُ المراجعةِ اليدويِّ على الشاشةِ لا في السجلِّ وحدَها: من جعلَ المطابقةَ زرًّا واحدًا
// أغلقَ مئتي رفٍّ برقمٍ لا شاهدَ لهُ. ما يُثبَتُ هنا أربعةَ عشرَ: الأرقامُ الثلاثةُ تُعرَضُ ولا
// تُمزَجُ، والبابُ سطرٌ واحدٌ، والسببُ لا يُترَكُ فراغًا، والصلاحيةُ تُقرَأُ من الجلسةِ،
// والمسارُ يسمّي يومَ العدِّ، والاستيرادُ الذي لم تُنسَبْ ورقَتُهُ لا يُطلَبُ عليهِ قلمٌ،
// والورقةُ التي فيها سؤالٌ لا يوقِّعُها زرٌّ، والاعتمادُ يرسلُ أرقامًا لا دعاوى شهادةٍ،
// والملفُّ المرفوعُ معاينةٌ لا توقيعٌ، والقيدُ الذي لم يُرحَّلْ لا يُلبَسُ ثوبَ النجاحِ،
// وعلّةُ التعليقِ تُنقَلُ من الدفترِ حرفيًّا ولا تُخمَّنُ، والخانةُ المُفرَّغَةُ «لم تُعَدَّ»
// تُرسَلُ null ولا تنقلبُ صفرًا، والصفرُ المكتوبُ يدًا
// قرارٌ يمرُّ بضغطةٍ واحدةٍ، والإقرارُ على ورقةٍ ناقصةٍ يسقطُ بأولِ تعديلٍ قبلَ التوقيعِ.

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
const auth = vi.hoisted(() => ({ isAdmin: false, permissions: [] as string[] }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
  useAuth: () => ({ isAdmin: auth.isAdmin, hasPermission: (code: string) => auth.permissions.includes(code) }),
}));
vi.mock('../services/readState', () => ({ noteRead: vi.fn(), noteUnread: vi.fn() }));

const ledgerCrack = {
  productId: 7, code: 'R-7', name: 'راوترٌ على رفٍّ مشقوقٍ', unit: 'قطعة',
  warehouseId: 3, warehouseName: 'المستودع الرئيسي',
  ledgerQuantity: 12, shelfQuantity: 11, cardQuantity: 12,
  countedQuantity: null, countDate: null, countDocumentNumber: null, ledgerAtSheetDate: null,
  shelfLedgerGap: -1, sheetLedgerGap: 0, unattributedImport: false, costConfidence: 'Confirmed',
  cause: 'لا ورقةَ، والرفُّ لا يُنتِجُهُ السجلُّ', actionable: false,
};

const sheetGap = {
  productId: 8, code: 'L-8', name: 'مصباحٌ عليه ورقةُ عدٍّ', unit: 'قطعة',
  warehouseId: 3, warehouseName: 'المستودع الرئيسي',
  ledgerQuantity: 12, shelfQuantity: 12, cardQuantity: 12,
  countedQuantity: 8, countDate: '2026-11-18T00:00:00', countDocumentNumber: 'CNT-20261118-AB12CD',
  ledgerAtSheetDate: 12,
  shelfLedgerGap: 0, sheetLedgerGap: -4, unattributedImport: false, costConfidence: 'Unknown',
  cause: 'الورقةُ لا تُطابِقُ دفترَ مساءِها', actionable: true,
};

// استيرادٌ دُخِلَ بعدَ يومِ العدِّ ولم تُنسَبْ ورقَتَهُ: اللوحةُ تسمّيهِ ولا تطلُبُ عليهِ يدًا،
// ومن سَدَّهُ بحركةٍ عدَّ البضاعةَ مرّتينِ في الميزانِ.
const unownedImport = {
  ...sheetGap, productId: 9, code: 'S-9', name: 'سويتشٌ لهُ ملفٌّ بلا نسبةٍ',
  ledgerQuantity: 17, shelfQuantity: 17, cardQuantity: 17,
  countedQuantity: 12, ledgerAtSheetDate: 12,
  shelfLedgerGap: 0, sheetLedgerGap: 0, unattributedImport: true,
  cause: 'استيرادٌ بعدَ الورقةِ لم يُنسَبْ إليها', actionable: false,
};

// شرطا الورقةِ نفسهما: المسوّدةُ قراءةٌ من السجلِّ، والاعتمادُ لا يوقِّعُ سطراً بلا شاهدٍ.
const verifiedDraft = {
  countDate: '2026-11-18T00:00:00', sourceReference: 'نسخةُ 23/11 الاحتياطيةُ',
  lines: [{
    productId: 7, code: 'R-7', name: 'راوترٌ على رفٍّ مشقوقٍ', warehouseId: 3,
    warehouseName: 'المستودع الرئيسي', countedQuantity: 12, shelfQuantity: 11, movementCount: 1,
    unitCost: null, costSource: null, sourceVerified: true, rejectionReason: null,
  }],
  verifiedLines: 1, unverifiedLines: 0, unpricedLines: 1, totalUnits: 12,
};

const raggedDraft = {
  ...verifiedDraft,
  lines: [
    ...verifiedDraft.lines,
    {
      productId: 8, code: 'L-8', name: 'مصباحٌ بلا حركةِ استيرادٍ', warehouseId: 3,
      warehouseName: 'المستودع الرئيسي', countedQuantity: 0, shelfQuantity: 12, movementCount: 0,
      unitCost: null, costSource: null, sourceVerified: false,
      rejectionReason: 'لا حركةَ استيرادٍ تُنسَبُ إليهِ',
    },
  ],
  verifiedLines: 1, unverifiedLines: 1, totalUnits: 12,
};

function route(rows: unknown[], draft?: Record<string, unknown>) {
  api.get.mockImplementation((url: string) => {
    if (url === '/stock/settlement/baseline/draft') {
      return Promise.resolve({ data: { success: true, data: draft ?? verifiedDraft } });
    }
    if (url === '/stock/settlement/differences') {
      return Promise.resolve({
        data: {
          success: true,
          data: {
            asOf: '2026-12-29', rows, gappedRows: rows.length, unexplainedRows: 0,
            unattributedRows: rows.filter((r: any) => r.unattributedImport).length,
            countedRows: 1, gapUnits: 5, capReached: false,
          },
        },
      });
    }
    if (url === '/stock/settlement/cost-gaps') {
      return Promise.resolve({ data: { success: true, data: [{ productId: 8, code: 'L-8', quantity: 12 }] } });
    }
    if (url === '/stock/settlement/trail') {
      return Promise.resolve({
        data: {
          success: true,
          data: {
            openingQuantity: 12, openingDate: '2026-11-18T00:00:00',
            openingSource: 'ورقةُ جردٍ CNT-20261118-AB12CD', closingQuantity: 8,
            days: [{ date: '2026-11-25T00:00:00', inQty: 0, outQty: 4, closing: 8 }],
          },
        },
      });
    }
    return Promise.resolve({ data: { success: true, data: {} } });
  });
}

const settleButtons = () => screen.queryAllByRole('button', { name: 'تسويةُ هذا السطرِ' });
const approveButton = () => screen.getByRole('button', { name: 'اعتمادُ الورقةِ ونسبةُ حركاتِها' });

/** المسوّدةُ لا تُقرَأُ فراغًا: يومُ العدِّ والمصدرُ شرطُ المنفذِ، فالملءُ قبلَ الضغطِ. */
function openDraft() {
  fireEvent.change(screen.getByLabelText('يومُ العدِّ'), { target: { value: '2026-11-18' } });
  fireEvent.change(screen.getByLabelText('المصدرُ: ملفٌّ أو نسخةٌ احتياطيةٌ أو ورقةٌ موقَّعةٌ'),
    { target: { value: 'نسخةُ 23/11 الاحتياطيةُ' } });
  fireEvent.click(screen.getByRole('button', { name: 'اقرَأِ المسوّدةَ' }));
}

describe('لوحةُ مطابقةِ الجردِ', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.post.mockReset();
    auth.isAdmin = false;
    auth.permissions = ['stock.view', 'stock.adjust'];
    localStorage.clear();
  });

  it('الأرقامُ الثلاثةُ تُعرَضُ ولا تُمزَجُ، وصدعُ المصدرِ لا يُطلَبُ عليهِ يدٌ', async () => {
    route([ledgerCrack]);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    expect(screen.getByText('لا ورقةَ، والرفُّ لا يُنتِجُهُ السجلُّ')).toBeInTheDocument();
    expect(screen.getByText('ثمنٌ مؤكدٌ')).toBeInTheDocument();
    expect(settleButtons()).toHaveLength(0);
  });

  it('بابٌ واحدٌ لكلِّ سطرٍ: لا زرَّ يوقِّعُ اللوحةَ كلَّها', async () => {
    route([ledgerCrack, sheetGap]);
    render(<StockReconciliation />);

    await screen.findByText('مصباحٌ عليه ورقةُ عدٍّ');
    expect(settleButtons()).toHaveLength(1);
    expect(screen.queryByRole('button', { name: /الكل/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /جملة/ })).toBeNull();
  });

  it('بلا سببٍ مسمّى لا تُرسَلُ تسويةٌ، ومعَهُ يُرسَلُ سطرٌ بأربعةِ حقولٍ', async () => {
    api.post.mockResolvedValue({ data: { success: true, data: { message: 'كُتِبَتْ حركةٌ في المستودع الرئيسي' } } });
    route([sheetGap]);
    const user = userEvent.setup();
    render(<StockReconciliation />);

    await screen.findByText('مصباحٌ عليه ورقةُ عدٍّ');
    const doors = settleButtons();
    expect(doors).toHaveLength(1);
    await user.click(doors[0]);

    const reasonField = await screen.findByLabelText('السببُ: رقمُ ورقةِ الجردِ أو المستندُ');
    await user.clear(reasonField);
    expect(screen.getByRole('button', { name: 'اُكتُبِ الحركةَ' })).toBeDisabled();

    await user.type(reasonField, 'جردٌ موقَّعٌ ١٨/١١');
    await user.click(screen.getByRole('button', { name: 'اُكتُبِ الحركةَ' }));

    await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
    const [url, body] = api.post.mock.calls[0] as [string, Record<string, unknown>];
    expect(url).toBe('/stock/settlement/settle');
    // لا قائمةَ سطورٍ ولا معرّفاتٍ جمليّةٌ: رفٌّ واحدٌ ورقمٌ واحدٌ وسببٌ واحدٌ.
    expect(Object.keys(body).sort()).toEqual(['countedQuantity', 'productId', 'reason', 'warehouseId']);
    expect(body).toEqual({ productId: 8, warehouseId: 3, countedQuantity: 8, reason: 'جردٌ موقَّعٌ ١٨/١١' });
  });

  it('قيدٌ لم يُرحَّلْ لا يلبسُ ثوبَ النجاحِ: الشاشةُ تسمِّي اليدَ الناقصةَ', async () => {
    api.post.mockResolvedValue({
      data: {
        success: true,
        data: { message: 'كُتِبَتْ حركةٌ في المستودع الرئيسي', journalStatus: 'Skipped' },
      },
    });
    route([sheetGap]);
    const user = userEvent.setup();
    render(<StockReconciliation />);

    await screen.findByText('مصباحٌ عليه ورقةُ عدٍّ');
    await user.click(settleButtons()[0]);
    const reasonField = await screen.findByLabelText('السببُ: رقمُ ورقةِ الجردِ أو المستندُ');
    await user.clear(reasonField);
    await user.type(reasonField, 'ثمنٌ غيرُ مُدوَّنٍ');
    await user.click(screen.getByRole('button', { name: 'اُكتُبِ الحركةَ' }));

    // الحركةُ كُتِبَتْ فلا تُنكَرُ، لكنَّ الدفترَ لم يعلمْ بها: تحذيرٌ مسموعٌ لا إخفاءٌ ولا نفيٌ.
    expect(await screen.findByText(/القيدُ معلَّقٌ/)).toBeInTheDocument();
    expect(screen.getByText('كُتِبَتْ حركةٌ في المستودع الرئيسي')).toBeInTheDocument();
  });

  it('سعرُ صرفٍ غائبٌ يُقرَأُ بلسانِ الدفترِ: لا «أدخِلِ التكلفةَ» على بطاقةٍ ثمنُها مُدوَّنٌ', async () => {
    api.post.mockResolvedValue({
      data: {
        success: true,
        data: {
          message: 'كُتِبَتْ حركةٌ في المستودع الرئيسي',
          journalStatus: 'Skipped',
          journalReason: 'ثمنُ الحركةِ بدولار أمريكي ولا سعرَ صرفٍ موثَّقاً بتاريخِهِ ومصدرِهِ',
        },
      },
    });
    route([sheetGap]);
    const user = userEvent.setup();
    render(<StockReconciliation />);

    await screen.findByText('مصباحٌ عليه ورقةُ عدٍّ');
    await user.click(settleButtons()[0]);
    const reasonField = await screen.findByLabelText('السببُ: رقمُ ورقةِ الجردِ أو المستندُ');
    await user.clear(reasonField);
    await user.type(reasonField, 'سوقٌ غيرُ مُدوَّنٍ');
    await user.click(screen.getByRole('button', { name: 'اُكتُبِ الحركةَ' }));

    // العلّةُ تُنقَلُ حرفيًّا من الدفترِ، فلا تُخمَّنُ علّةٌ أخرى: البطاقةُ هنا ذاتُ ثمنٍ
    // مُدوَّنٍ، ومن أطاعَ «أدخلِ التكلفةَ» ضاعَ بينَ رقمٍ موجودٍ وسوقٍ غائبٍ.
    expect(await screen.findByText(/ثمنُ الحركةِ بدولار أمريكي/)).toBeInTheDocument();
    expect(screen.queryByText(/أدخلِ التكلفةَ/)).toBeNull();
  });

  it('استيرادٌ بلا نسبةٍ يسبقُ الفروقاتَ ولا يطلبُ يدًا: لا يُغلَقُ بحركةٍ ولا يُعدُّ مرّتينِ', async () => {
    auth.permissions = ['stock.view', 'stock.adjust'];
    route([unownedImport]);
    render(<StockReconciliation />);

    expect(await screen.findByText('سويتشٌ لهُ ملفٌّ بلا نسبةٍ')).toBeInTheDocument();
    expect(screen.getByText('استيرادٌ بعدَ الورقةِ لم يُنسَبْ إليها')).toBeInTheDocument();
    expect(settleButtons()).toHaveLength(0);
    expect(screen.getByText(/تنتظرُ مطابقةً يدويّةً/)).toBeInTheDocument();
  });

  it('ورقةٌ فيها سؤالٌ لا يوقِّعُها زرٌّ: السطرُ المرفوضُ يُسمَّى والاعتمادُ مقفلٌ', async () => {
    route([ledgerCrack], raggedDraft);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    openDraft();

    expect(await screen.findByText(/سطراً بلا مصدرٍ مُفسَّرٍ/)).toBeInTheDocument();
    expect(screen.getByText('لا حركةَ استيرادٍ تُنسَبُ إليهِ')).toBeInTheDocument();
    expect(approveButton()).toBeDisabled();
    expect(api.post).not.toHaveBeenCalled();
  });

  it('الاعتمادُ يرسلُ أرقامَ الورقةِ كما رآها صاحبُها لا دعاوى الشهادةِ', async () => {
    api.post.mockResolvedValue({ data: { success: true, message: 'اُعتمدتِ الورقةُ ونُسبتْ حركاتُها' } });
    route([ledgerCrack]);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    openDraft();
    await screen.findByLabelText('ما عُدَّ على الورقةِ لـراوترٌ على رفٍّ مشقوقٍ');

    fireEvent.change(screen.getByLabelText('ما عُدَّ على الورقةِ لـراوترٌ على رفٍّ مشقوقٍ'),
      { target: { value: '9' } });
    fireEvent.click(approveButton());

    await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
    const [url, body] = api.post.mock.calls[0] as [string, Record<string, any>];
    expect(url).toBe('/stock/settlement/baseline/approve');
    expect(Object.keys(body).sort()).toEqual(['countDate', 'lines', 'sourceReference']);
    expect(body.sourceReference).toBe('نسخةُ 23/11 الاحتياطيةُ');
    // لا sourceVerified ولا unverifiedLines: الشهادةُ يقرؤها المحرِّكُ من الدفترِ، لا من المتصفِّحِ.
    expect(body.lines).toEqual([{ productId: 7, warehouseId: 3, countedQuantity: 9 }]);
  });

  it('ملفُّ العدِّ يملأُ الرقمَ ولا يوقِّعُ الورقةَ: الشهادةُ تبقى للمحرِّكِ', async () => {
    api.post.mockImplementation((url: string) => Promise.resolve({
      data: {
        success: true,
        data: {
          ...verifiedDraft,
          fileRows: 2, fileApplied: 1,
          fileNotes: ['لا عمودَ مستودعٍ في الملفِّ', 'سطرُ 2: «ZZ-9» لا رفَّ لهُ حركةُ استيرادٍ في الدفترِ'],
          lines: [{ ...verifiedDraft.lines[0], countedQuantity: 10 }],
        },
      },
    }));
    route([ledgerCrack]);
    const user = userEvent.setup();
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    fireEvent.change(screen.getByLabelText('يومُ العدِّ'), { target: { value: '2026-11-18' } });
    fireEvent.change(screen.getByLabelText('المصدرُ: ملفٌّ أو نسخةٌ احتياطيةٌ أو ورقةٌ موقَّعةٌ'),
      { target: { value: 'ورقةُ العدِّ الممسوحةُ' } });
    await user.upload(screen.getByLabelText('ملفُّ ورقةِ العدِّ'),
      new File(['code,qty'], 'count.csv', { type: 'text/csv' }));

    expect(await screen.findByText(/لبِسَ رفًّا/)).toBeInTheDocument();
    expect(screen.getByText(/لا رفَّ لهُ حركةُ استيرادٍ/)).toBeInTheDocument();
    expect(screen.getByDisplayValue('10')).toBeInTheDocument();
    // الملفُّ معاينةٌ لا اعتمادٌ: لم يُوقَّعْ شيءٌ، وزرُّ التوقيعِ ينتظرُ يدًا تراه.
    expect(api.post).toHaveBeenCalledTimes(1);
    expect(api.post.mock.calls[0][0]).toBe('/stock/settlement/baseline/sheet');
    // الملفُّ لا يسيرُ وحدَهُ: يومُ العدِّ والمصدرُ يسافرانِ معَهُ، وإلا كانَ عددٌ بلا شاهدٍ.
    expect(api.post.mock.calls[0][2].params).toEqual({
      countDate: '2026-11-18', sourceReference: 'ورقةُ العدِّ الممسوحةُ',
    });
    expect(approveButton()).toBeEnabled();
  });

  it('لا صلاحيةَ فلا قلمٌ: السطرُ المطلوبُ يدًا يبقى قراءةً لموظفٍ بلا stock.adjust', async () => {
    auth.permissions = ['stock.view'];
    route([sheetGap]);
    render(<StockReconciliation />);

    await screen.findByText('مصباحٌ عليه ورقةُ عدٍّ');
    expect(settleButtons()).toHaveLength(0);

    openDraft();
    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    expect(screen.queryByRole('button', { name: 'اعتمادُ الورقةِ ونسبةُ حركاتِها' })).toBeNull();
    expect(screen.queryByLabelText('ملفُّ ورقةِ العدِّ')).toBeNull();
  });

  it('المسارُ يجيبُ عن يومِ العدِّ وما بعدَهُ: افتتاحيٌّ المصدرِ ثمَّ رصيدُ القراءةِ', async () => {
    route([sheetGap]);
    const user = userEvent.setup();
    render(<StockReconciliation />);

    await user.click(await screen.findByRole('button', { name: 'مسارُ الرصيدِ' }));
    expect(await screen.findByText(/ورقةُ جردٍ CNT-20261118-AB12CD/)).toBeInTheDocument();
    expect(screen.getByText(/رصيدُ البطاقةِ عندَ القراءةِ/)).toBeInTheDocument();
  });

   // «لم تُعَدَّ» لا تعني «عُدَّ صفرًا»: لو انقلبَ التفريغُ عدًّا لخرجَ رفٌّ كاملٌ من الدفترِ لأنَّ
  // يدًا سهُتْ عن خانةٍ، فالفراغُ يُرسَلُ null ويُعلَنُ ولا يوقَّعُ بضغطةٍ واحدةٍ.
  it('خانةٌ مُفرَّغةٌ لا تصيرُ صفرًا: تُعلَنُ «لم تُعَدَّ» وتُرسَلُ null', async () => {
    api.post.mockResolvedValue({ data: { success: true, message: 'اُعتمدتِ الورقةُ ونُسبتْ حركاتُها' } });
    route([ledgerCrack]);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    openDraft();
    const field = await screen.findByLabelText('ما عُدَّ على الورقةِ لـراوترٌ على رفٍّ مشقوقٍ');

    fireEvent.change(field, { target: { value: '' } });

    expect(screen.getByText('لم تُعَدَّ')).toBeInTheDocument();
    expect(screen.queryByDisplayValue('0')).toBeNull();
    expect(screen.getByText(/لم تُعَدَّ 1/)).toBeInTheDocument();

    // التوقيعُ على الورقةِ الناقصةِ يُعلَنُ أوَّلًا، ثمَّ يُوقَّعُ بعينٍ مفتوحةٍ.
    fireEvent.click(approveButton());
    expect(api.post).not.toHaveBeenCalled();
    expect(screen.getByText(/سطورٌ بلا عددٍ: 1/)).toBeInTheDocument();

    fireEvent.click(approveButton());
    await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
    const body = api.post.mock.calls[0][1] as Record<string, any>;
    expect(body.lines).toEqual([{ productId: 7, warehouseId: 3, countedQuantity: null }]);
  });

  it('صفرٌ تكتبُهُ يدٌ قرارٌ لا فراغٌ: يمرُّ بضغطةٍ واحدةٍ بكمّيَةٍ صفرٍ', async () => {
    api.post.mockResolvedValue({ data: { success: true, message: 'اُعتمدتِ الورقةُ ونُسبتْ حركاتُها' } });
    route([ledgerCrack]);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    openDraft();
    const field = await screen.findByLabelText('ما عُدَّ على الورقةِ لـراوترٌ على رفٍّ مشقوقٍ');

    fireEvent.change(field, { target: { value: '0' } });

    expect(screen.queryByText('لم تُعَدَّ')).toBeNull();
    fireEvent.click(approveButton());
    await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
    const body = api.post.mock.calls[0][1] as Record<string, any>;
    expect(body.lines).toEqual([{ productId: 7, warehouseId: 3, countedQuantity: 0 }]);
  });

  it('توقيعٌ معلَّقٌ لا يُوروَثُ: كلُّ مسٍّ للورقةِ يُسقطُ ما أُقرَّ قبلَهُ', async () => {
    api.post.mockResolvedValue({ data: { success: true, message: 'اُعتمدتِ الورقةُ' } });
    route([ledgerCrack]);
    render(<StockReconciliation />);

    await screen.findByText('راوترٌ على رفٍّ مشقوقٍ');
    openDraft();
    const field = await screen.findByLabelText('ما عُدَّ على الورقةِ لـراوترٌ على رفٍّ مشقوقٍ');

    // إقرارٌ على ورقةٍ ناقصةٍ، ثمَّ يعدلُها الرقمُ قبلَ التوقيعِ.
    fireEvent.change(field, { target: { value: '' } });
    fireEvent.click(approveButton());
    expect(api.post).not.toHaveBeenCalled();

    fireEvent.change(field, { target: { value: '7' } });
    expect(screen.queryByText('لم تُعَدَّ')).toBeNull();

    // ما وُطِّنَ عليهِ لا يُطلَبُ مرّةً ثانيةً، والورقةُ الكاملةُ تُوقَّعُ بضغطةٍ واحدةٍ.
    fireEvent.click(approveButton());
    await waitFor(() => expect(api.post).toHaveBeenCalledTimes(1));
    const body = api.post.mock.calls[0][1] as Record<string, any>;
    expect(body.lines).toEqual([{ productId: 7, warehouseId: 3, countedQuantity: 7 }]);
  });
});
