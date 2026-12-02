import { render, screen } from '@testing-library/react';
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
