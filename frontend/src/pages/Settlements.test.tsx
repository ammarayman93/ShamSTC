import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Settlements from './Settlements';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({ useAuth: () => ({ isAdmin: true, hasPermission: () => false }) }));

// قياسٌ من قاعدة الإنتاج 2026-12-19: عهدةٌ برصيدٍ غيرِ صفرَ، وصندوقٌ رئيسيٌّ نشطٌ
// بعملةِ العهدةِ نفسِها، وجدولُ السنداتِ فارغٌ — أي أنَّ الأهليةَ صوابٌ كلُّها.
const optionsBody = {
  data: {
    data: {
      mainBox: { id: 1, code: 'ACT', name: 'صندوق العمليات', balance: 99960, currency: 'SYP' },
      boxes: [
        {
          id: 10, code: 'CUST-4-SYP', name: 'عهدة عمار الميداني', balance: 25600, currency: 'SYP',
          branchId: null, custodianUserId: 4, custodianName: 'عمار الميداني',
          kind: 'Custodian', settled: 0, settlable: true, settlableReason: null, hasPending: false,
        },
        {
          id: 6, code: 'CASH', name: 'الصندوق الفرعي', balance: 1900, currency: 'SYP',
          branchId: 1, branchName: 'المركز الرئيسي', custodianUserId: null, custodianName: null,
          kind: 'Branch', settled: 0, settlable: true, settlableReason: null, hasPending: false,
        },
      ],
      branches: [{ id: 1, name: 'المركز الرئيسي' }],
      canSettle: true,
      pendingCount: 0,
      reason: null,
    },
  },
};

const rowsBody = { data: { data: { items: [], total: 0 } } };

describe('بوابةُ تصفيةِ العُهد', () => {
  beforeEach(() => {
    api.get.mockReset();
    api.get.mockImplementation((url: string) =>
      Promise.resolve(url === '/settlements/options' ? optionsBody : rowsBody));
  });

  it('يفتحُ طلبَ التفريغِ حين تكونُ العهدةُ أهلاً له', async () => {
    const user = userEvent.setup();
    render(<Settlements />);

    await user.click(await screen.findByRole('button', { name: 'طلب تفريغ عهدة' }));
    await user.click(screen.getByRole('combobox', { name: 'صندوق العهدة' }));
    await user.click(await screen.findByRole('option', { name: /عهدة عمار الميداني/ }));

    // الشاشةُ لا تُخبِرُ الموظفَ برصيدِهِ فقط، بل تُفعِّلُ الزرَّ: كانَ يُختارُ الصندوقُ
    // ويظهرُ في الحقلِ ويبقى الزرُّ رماديّاً بلا سطرِ خطأٍ ولا سببٍ، لأنَّ رقمَ الصندوقِ
    // وصلَ من القائمةِ رقماً وقورنَ بنصٍّ، فصارَ الصندوقُ المختارُ «غيرَ موجودٍ».
    expect(await screen.findByText(/الرصيدُ الدفتري الآن/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'إرسال الطلب' })).toBeEnabled();
  });

  it('يفتحُ تصفيةَ المركزِ حين يكونُ المركزُ أهلاً لها', async () => {
    const user = userEvent.setup();
    render(<Settlements />);

    await user.click(await screen.findByRole('button', { name: 'تصفية مركز' }));
    await user.click(screen.getByRole('combobox', { name: 'صندوق المركز المُصفَّى' }));
    await user.click(await screen.findByRole('option', { name: /الصندوق الفرعي/ }));

    expect(await screen.findByText(/يُصفّى إلى صندوق العمليات/)).toBeInTheDocument();
  });

  it('يُرسلُ المبلغَ المسمَّى ويُبقي الباقي عهدَةً للدورةِ القادمةِ', async () => {
    const user = userEvent.setup();
    api.post.mockReset();
    api.post.mockResolvedValue({ data: { message: 'تم إرسال الطلب' } });
    render(<Settlements />);

    await user.click(await screen.findByRole('button', { name: 'طلب تفريغ عهدة' }));
    await user.click(screen.getByRole('combobox', { name: 'صندوق العهدة' }));
    await user.click(await screen.findByRole('option', { name: /عهدة عمار الميداني/ }));

    // بلا رقمٍ يبقى الطلبُ تفريغاً للصندوقِ كلِّهِ، والزرُّ «إرسال الطلب».
    expect(screen.getByRole('button', { name: 'إرسال الطلب' })).toBeEnabled();

    await user.type(screen.getByRole('spinbutton', { name: /مبلغ التصفية/ }), '10000');

    expect(await screen.findByText(/يبقى/)).toBeInTheDocument();
    const button = screen.getByRole('button', { name: /طلب تفريغ/ });
    expect(button).toBeEnabled();
    await user.click(button);

    await waitFor(() => expect(api.post).toHaveBeenCalledWith('/settlements/request',
      expect.objectContaining({ cashBoxId: 10, amount: 10000 })));
  });

  it('يرفضُ مبلغاً أعلى من رصيدِ العهدةِ قبلَ أن يُرسِلَهُ', async () => {
    const user = userEvent.setup();
    api.post.mockReset();
    render(<Settlements />);

    await user.click(await screen.findByRole('button', { name: 'طلب تفريغ عهدة' }));
    await user.click(screen.getByRole('combobox', { name: 'صندوق العهدة' }));
    await user.click(await screen.findByRole('option', { name: /عهدة عمار الميداني/ }));
    await user.type(screen.getByRole('spinbutton', { name: /مبلغ التصفية/ }), '40000');

    expect(await screen.findByText(/أعلى من رصيدِ/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'إرسال الطلب' })).toBeDisabled();
    expect(api.post).not.toHaveBeenCalledWith('/settlements/request', expect.anything());
  });
});
