import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Users from './Users';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../components/Confirm', () => ({
    useConfirm: () => vi.fn().mockResolvedValue(true),
}));

const employee = {
    id: 5,
    username: 'sara',
    fullName: 'سارة المحاسبة',
    phone: '',
    email: '',
    role: 'Accountant',
    status: 'Active',
    createdAt: '2026-01-01T00:00:00',
    lastLogin: '',
    branchId: null,
    branchScope: 'All',
    accessBranchIds: [],
};

/** قالبٌ لم يصلْ: لا يُعرَضُ نفسَهُ كـ«لا صلاحياتَ»، ولا يُجمَّدُ الحوارُ على ما سبقَ. */
const boom = { response: { status: 500 }, message: 'boom' };

function serveRoleTemplate(ok: boolean) {
    api.get.mockImplementation(async (url: string) => {
        if (url === '/users') {
            return { data: { success: true, data: { data: [employee], total: 1 } } };
        }
        if (url === '/branches/scope') {
            return { data: { data: { options: [], unrestricted: true } } };
        }
        if (url === '/permissions/user/5') {
            return {
                data: {
                    data: {
                        isAdmin: false,
                        permissions: [
                            {
                                code: 'accounting.view',
                                name: 'قراءة المحاسبة',
                                group: 'accounting',
                                fromRole: true,
                                hasOverride: false,
                                overrideGranted: null,
                                effective: true,
                            },
                        ],
                    },
                },
            };
        }
        if (url === '/permissions') {
            return {
                data: {
                    data: [
                        {
                            group: 'accounting',
                            permissions: [{ code: 'accounting.view', name: 'قراءة المحاسبة' }],
                        },
                    ],
                },
            };
        }
        if (url.startsWith('/permissions/roles/')) {
            if (!ok) throw boom;
            return { data: { data: { permissions: ['accounting.view'] } } };
        }
        return { data: { data: [] } };
    });
}

async function openPermissions(user: ReturnType<typeof userEvent.setup>) {
    await user.click(await screen.findByRole('button', { name: /الصلاحيات/ }));
}

describe('Users permissions dialog', () => {
    it('قالبُ الدورِ الذي لم يصلْ يقولُ إنَّه لم يُطبَّقْ شيءٌ ولا يجمدُ الحوارُ', async () => {
        serveRoleTemplate(false);
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Users />
            </MemoryRouter>,
        );

        await openPermissions(user);
        await user.click(await screen.findByRole('button', { name: /تطبيق قالب الدور/ }));

        expect(await screen.findByText(/لم يصلْ، فلم يُطبَّقْ شيءٌ/)).toBeInTheDocument();
        // لو بقيَ mode=template لتجمَّدتِ المربَّاتُ على منحِ الدورِ القديمِ وسُجِّلَت صامتةً.
        expect(screen.getByRole('button', { name: /تخصيص يدوي/ })).toHaveAttribute('aria-pressed', 'true');
    });

    it('قالبٌ ناجحٌ لا يتركُ تحذيراً معلَّقاً في الحوارِ', async () => {
        serveRoleTemplate(true);
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Users />
            </MemoryRouter>,
        );

        await openPermissions(user);
        await user.click(await screen.findByRole('button', { name: /تطبيق قالب الدور/ }));

        expect(await screen.findByRole('button', { name: /تطبيق قالب الدور/ })).toHaveAttribute(
            'aria-pressed',
            'true',
        );
        expect(screen.queryByText(/لم يصلْ، فلم يُطبَّقْ شيءٌ/)).not.toBeInTheDocument();
    });

    it('مربَّاتٌ فارغةٌ لأنَّ قالبَ الدورِ لم تصلْ ليست حكماً على الدورِ', async () => {
        serveRoleTemplate(false);
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Users />
            </MemoryRouter>,
        );

        await user.click(await screen.findByRole('button', { name: /مستخدم جديد/ }));

        expect(await screen.findByText(/هذا لا يعني أنَّ الدورَ لا يملكُ/)).toBeInTheDocument();
    });
});

/**
 * محورُ المراكزِ في بطاقةِ الموظفِ: البابُ الخلفيُّ يردُّ تحريكَهُ على غيرِ المديرِ ٤٠٣
 * (UsersController.MovesBranchAxis)، فالشاشةُ تُطفئُ ما لا يُقبَلُ بدلَ أن ترسلَهُ ثم
 * تعرضُ رقماً أحمرَ. القياسُ على الحالةِ الثانيةِ مطلوبٌ: «مطفوءٌ دائماً» تمرُّ بهِ
 * الشاشةُ خضراءَ وهي تمنعُ المديرَ نفسَهُ.
 */
const AXIS_FIELDS = ['المركز الأصلي', 'نطاق الرؤية'];

function serveAxisCard(isAdmin: boolean) {
    api.get.mockImplementation(async (url: string) => {
        if (url === '/users') {
            return {
                data: {
                    success: true,
                    data: {
                        data: [{ ...employee, branchId: 11, branchScope: 'Assigned', accessBranchIds: [12] }],
                        total: 1,
                    },
                },
            };
        }
        if (url === '/branches/scope') {
            return {
                data: {
                    data: {
                        options: [
                            { id: 11, name: 'مركزُ العربينَ' },
                            { id: 12, name: 'مركزُ النصرِ' },
                        ],
                        unrestricted: false,
                    },
                },
            };
        }
        if (url === '/permissions/user/5') {
            return { data: { data: { isAdmin, permissions: [] } } };
        }
        if (url === '/permissions') return { data: { data: [] } };
        return { data: { data: [] } };
    });
}

/**
 * العنوانُ وحدَهُ يربطُ الخانةَ بصاحبِها: «Select» في MUI لا تضعُ «for» على العنوانِ،
 * فـ«getByLabelText» لا يجدُ سبيلَها — والمقيسُ في الحوارِ عنوانٌ و«combobox».
 */
function axisControl(label: string): HTMLElement {
    const form = screen.getByText(label, { selector: 'label' }).closest('.MuiFormControl-root');
    if (!form) throw new Error(`لا حقلَ تحتَ عنوانِ «${label}»`);
    return within(form as HTMLElement).getByRole('combobox');
}

/** مطفوءٌ كما يراهُ المستعملُ: «aria-disabled» على خانةِ الاختيارِ نفسِها. */
function axisLocked(): boolean[] {
    return AXIS_FIELDS.map((label) => axisControl(label).getAttribute('aria-disabled') === 'true');
}

describe('Users branch axis', () => {
    beforeEach(() => vi.clearAllMocks());

    it('موظفٌ بصلاحيةِ التحريرِ لا يُحرِّكُ المراكزَ من الشاشةِ', async () => {
        serveAxisCard(false);
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Users />
            </MemoryRouter>,
        );

        await user.click(await screen.findByRole('button', { name: /الصلاحيات/ }));

        expect(await screen.findByText(/إسنادُ المراكزِ بيدِ مديرِ النظامِ/)).toBeInTheDocument();
        expect(axisLocked()).toEqual([true, true]);
        const delegated = await screen.findByRole('checkbox', { name: 'مركزُ النصرِ' });
        expect(delegated).toBeDisabled();
    });

    it('المديرُ يحرِّكُها حيثُ أُطفئتْ: الحرسُ قفلٌ على الموظفِ لا على الإعدادِ', async () => {
        serveAxisCard(true);
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Users />
            </MemoryRouter>,
        );

        await user.click(await screen.findByRole('button', { name: /الصلاحيات/ }));

        await screen.findByText(AXIS_FIELDS[0], { selector: 'label' });
        expect(screen.queryByText(/إسنادُ المراكزِ بيدِ مديرِ النظامِ/)).not.toBeInTheDocument();
        expect(axisLocked()).toEqual([false, false]);
        // «ليسَ مطفوءاً» غيرُ «يعملُ»: القابلُ للتركيزِ هوَ المفتوحُ للمستعملِ.
        expect(axisControl(AXIS_FIELDS[0]).getAttribute('tabindex')).toBe('0');
        expect(screen.getByRole('checkbox', { name: 'مركزُ النصرِ' })).toBeEnabled();
    });
});
