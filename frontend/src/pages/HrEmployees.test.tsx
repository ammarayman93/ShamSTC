import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import HrEmployees from './HrEmployees';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

// التأكيدُ شاشةٌ مشتركةٌ واحدة: الخطافُ يُجابُ بالموافقةِ هنا حتى تُقرأَ الرحلةُ نفسها.
const ask = vi.hoisted(() => vi.fn());

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../components/Confirm', () => ({ useConfirm: () => ask }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ hasPermission: (code: string) => code === 'hr.employees.manage' }),
}));

const employee = {
    id: 1,
    fullName: 'أحمد المكتب',
    phone: '0944000000',
    jobTitle: 'محصل',
    department: 'الشبكة',
    departmentId: 3,
    departmentName: 'الشبكة',
    managerName: 'سارة',
    annualLeaveDays: 21,
    hireDate: '2026-01-01',
    baseSalary: 120,
    salaryCurrency: 'USD',
    dailySalary: 4,
    status: 'Active',
    shiftId: 7,
    shiftName: 'صباحية',
    fingerprintPin: '4012',
    userId: null,
    username: null,
};

const shift = {
    id: 7,
    name: 'صباحية',
    startTime: '08:00',
    endTime: '16:00',
    graceMinutes: 10,
    workDays: '1111100',
    isActive: true,
    scheduledMinutes: 480,
    employeeCount: 3,
};

const detail = {
    ...employee,
    nationalId: '1234567890',
    notes: 'ملاحظاتٌ في الملف',
    createdAt: '2026-01-01T00:00:00',
    thisMonth: [{ status: 'Present', days: 20 }],
    leaveBalance: { entitled: 21, used: 3, pending: 1 },
    leaves: [{ id: 4, type: 'Annual', startDate: '2026-02-01', endDate: '2026-02-03', days: 3, status: 'Approved', reason: null }],
    adjustments: [{ id: 9, type: 'Addition', category: 'Bonus', amount: 25, reason: 'مكافأة', date: '2026-02-15', payrollRunId: null }],
};

beforeEach(() => {
    ask.mockImplementation(async () => true);
    api.get.mockImplementation(async (url: string) => {
        if (url === '/hr/shifts') return { data: { data: [shift] } };
        if (url === '/hr/departments/options') return { data: { data: [{ id: 3, name: 'الشبكة' }] } };
        if (url === '/hr/employees/1') return { data: { data: detail } };
        if (url === '/hr/employees') return { data: { data: { items: [employee], total: 1 } } };
        return { data: { data: null } };
    });
    api.delete.mockResolvedValue({ data: { success: true } });
});

describe('HrEmployees', { timeout: 60000 }, () => {
    it('رأسٌ بسطرٍ يشرحُ الشاشةِ وأقراصُ أرقامٍ من بياناتِ الصفحةِ نفسها', async () => {
        render(<HrEmployees />);

        expect(await screen.findByText('أحمد المكتب')).toBeInTheDocument();
        expect(screen.getByText(/وردياتُهم/)).toBeInTheDocument();
        expect(screen.getByText('موظفٌ في السجل')).toBeInTheDocument();
        expect(screen.getByText('أقسامٌ في الهيكل')).toBeInTheDocument();
        // لا رحلةَ عندَ الرقمِ الجديد: لم تُطلَبْ إحصاءاتٌ ولم تُفتَحْ شاشةٌ أخرى.
        expect(api.get.mock.calls.map((c) => c[0]).filter((u) => u === '/hr/employees/statistics')).toHaveLength(0);
    });

    it('التسعةُ أعمدةٍ في حاويةٍ تتمرَّرُ وترقيمٌ يبقى ظاهرًا بعدَ تحميلٍ بهيكلٍ لا بدوّارٍ وحيد', async () => {
        const { container } = render(<HrEmployees />);
        await screen.findByText('أحمد المكتب');

        expect(container.querySelector('.MuiTableContainer-root')).toBeTruthy();
        expect(await screen.findByText('1–1 من 1')).toBeInTheDocument();
        expect(screen.queryByText('لا يوجد موظفون مطابقون')).not.toBeInTheDocument();
    });

    it('حذفُ الموظفِ يُجابُ من الحوارِ المشتركِ ثم تجريُ الرحلةُ نفسها', async () => {
        const user = userEvent.setup();
        render(<HrEmployees />);
        await screen.findByText('أحمد المكتب');

        await user.click(await screen.findByRole('button', { name: /حذف/ }));

        await waitFor(() => expect(api.delete).toHaveBeenCalledWith('/hr/employees/1'));
        expect(ask).toHaveBeenCalledWith(expect.stringContaining('أحمد المكتب'),
            expect.objectContaining({ title: 'حذف الموظف' }));
        // لم يعدْ في الصفحةِ حوارٌ مرسومٌ من نسخةٍ محليةٍ للنصِّ نفسِه.
        expect(screen.queryByText('تراجع')).not.toBeInTheDocument();
    });

    it('الملفُ واسمٌ بعناوينَ وجداولُ كلٌّ في حاويتِه', async () => {
        const user = userEvent.setup();
        render(<HrEmployees />);
        await screen.findByText('أحمد المكتب');

        await user.click(await screen.findByRole('button', { name: /الملف/ }));
        const dialog = await screen.findByRole('dialog');

        expect(dialog.className).toContain('MuiDialog-paperWidthMd');
        expect(within(dialog).getByText('بطاقة الموظف')).toBeInTheDocument();
        expect(within(dialog).getByText('الأجر والوردية')).toBeInTheDocument();
        expect(within(dialog).getAllByRole('table')).toHaveLength(2);
        expect(dialog.querySelectorAll('.MuiTableContainer-root')).toHaveLength(2);
    });
});
