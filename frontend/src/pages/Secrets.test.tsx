import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Secrets from './Secrets';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

// الشاشةُ كلُّها خلفَ شرطِ الدورِ، فالوهمُ هنا هو الحالُ لا الصلاحياتِ المفصّلة.
const auth = vi.hoisted(() => ({ isAdmin: true }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({
        isAdmin: auth.isAdmin,
        hasPermission: () => auth.isAdmin,
        hasAnyPermission: () => auth.isAdmin,
    }),
}));

const NAS_VALUE = 'nas-row-secret-value';
const GLOBAL_VALUE = 'global-radius-shared-secret';

const statePayload = (revealEnabled: boolean) => ({
    revealEnabled,
    gateVariable: 'SECRETS_REVEAL_ENABLED',
    gateKey: 'Secrets:RevealEnabled',
    globalSecretConfigured: true,
    globalSecretLength: 24,
    readClientsFromNas: true,
    nas: { readable: true, rows: 2, withSecret: 1 },
    devices: { total: 1, withLoginPassword: 1, withRadiusSecret: 0 },
    classes: [
        { key: 'radiusClient', label: 'كلمة مرور المشترك في RADIUS', revealable: true, where: 'radcheck.Cleartext-Password', count: 310, note: 'نصٌّ صريحٌ في القاعدة' },
        { key: 'nasSecret', label: 'سر RADIUS للراوتر (nas.secret)', revealable: true, where: 'nas.secret', count: 2, note: 'قراءةُ العملاءِ من الجدولِ مُفعَّلة' },
        { key: 'device', label: 'دخول الراوتر نفسه (RouterOS)', revealable: true, where: 'MikroTikDevices.Password', count: 1, note: 'مشفّرٌ في القاعدةِ' },
        { key: 'panel', label: 'كلمات مرور اللوحة والموظفين', revealable: false, where: 'Users.Password', count: 4, note: 'لا تُكشفُ إطلاقاً: bcrypt اتجاهٌ واحد' },
    ],
});

/** القوائمُ بلا قيمٍ إطلاقاً: لو سرَبَتْ قيمةٌ إلى هنا لسقطَ الاختبارُ الأوّلُ لا الثالثُ. */
const quietLists = () => {
    api.get.mockImplementation(async (url: string) => {
        if (url === '/secrets/state') return { data: { data: statePayload(true) } };
        if (url === '/secrets/nas/12') {
            return {
                data: {
                    data: { id: 12, nasName: '10.77.60.15', secret: NAS_VALUE, length: 20, equalsGlobal: false, source: 'نافذٌ: الراديوسُ يقرأُ العملاءَ من جدول nas' },
                },
            };
        }
        if (url === '/radius/nas') {
            return {
                data: {
                    data: {
                        readable: true,
                        rows: [
                            { nasId: 12, host: '10.77.60.15', name: 'HAM_ViLAT', registered: true, secretFrom: 'جهاز', secretLength: 20 },
                            { nasId: null, host: '192.0.2.9', name: 'غير مسجَّل', registered: false, secretFrom: 'بلا سرّ', secretLength: 0 },
                        ],
                    },
                },
            };
        }
        if (url === '/mikrotik-devices') {
            return {
                data: {
                    data: [{ id: 3, name: 'برج السلمية', ipAddress: '10.10.0.1', username: 'admin', hasPassword: true, hasRadiusSecret: false }],
                },
            };
        }
        if (url === '/clients/options') {
            return { data: { data: [{ id: 7, fullName: 'عميل تجريبي', username: 'sub7' }] } };
        }
        return { data: { data: [] } };
    });
};

const renderPage = () => render(<MemoryRouter><Secrets /></MemoryRouter>);

describe('Secrets', () => {
    beforeEach(() => {
        auth.isAdmin = true;
        quietLists();
    });

    it('inventories every secret class and names the door without printing a value', async () => {
        // البابُ مُطفأٌ في هذه الحالِ هو الأكثرُ خطراً على الشاشة: الشرحُ يجبُ أن يُرى.
        api.get.mockImplementation(async (url: string) => {
            if (url === '/secrets/state') return { data: { data: statePayload(false) } };
            return quietOneCall(url);
        });
        renderPage();

        expect(await screen.findByText(/أربعُ عائلاتٍ/)).toBeInTheDocument();
        await screen.findByText('كلمة مرور المشترك في RADIUS');
        expect(await screen.findByText(/لا تُكشفُ إطلاقاً/)).toBeInTheDocument();
        // البابُ المُطفأُ مسموعٌ باسمِ متغيّرِهِ، لا بـ «ممنوع» صامتة.
        expect(await screen.findByText(/SECRETS_REVEAL_ENABLED/)).toBeInTheDocument();

        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/secrets/state'));
        expect(screen.queryByText(NAS_VALUE)).toBeNull();
        expect(screen.queryByText(GLOBAL_VALUE)).toBeNull();
        expect(api.get).not.toHaveBeenCalledWith('/secrets/radius/global');
    });

    it('reveals exactly the row it was asked about', async () => {
        const user = userEvent.setup();
        renderPage();

        await user.click(await screen.findByRole('button', { name: 'اكشف سرَّ السطر 12' }));

        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/secrets/nas/12'));
        expect(await screen.findByText(NAS_VALUE)).toBeInTheDocument();
        // السطرُ الآخرُ لم يُلمَس: لا دفعةَ واحدةَ في هذه الشاشة.
        expect(api.get).not.toHaveBeenCalledWith('/secrets/nas/13');
        expect(api.get).not.toHaveBeenCalledWith('/secrets/mikrotik/3');
    });

    it('reveals both halves of a device card in one audited request', async () => {
        const user = userEvent.setup();
        api.get.mockImplementation(async (url: string) => {
            if (url === '/secrets/mikrotik/3') {
                return {
                    data: {
                        data: {
                            id: 3, name: 'برج السلمية', ipAddress: '10.10.0.1', username: 'admin',
                            password: 'router-login-pass', passwordLength: 16,
                            radiusSecret: '', radiusSecretLength: 0,
                            note: 'قيمةٌ فارغةٌ هنا إما أنها لم تُضبط',
                        },
                    },
                };
            }
            return quietOneCall(url);
        });
        renderPage();

        await user.click(await screen.findByRole('button', { name: 'اكشف سرَّ برج السلمية' }));

        expect(await screen.findByText('router-login-pass')).toBeInTheDocument();
        expect(await screen.findByText(/— فارغة —/)).toBeInTheDocument();
        expect(await screen.findByText(/قيمةٌ فارغةٌ هنا إما أنها لم تُضبط/)).toBeInTheDocument();
    });

    it('quotes the server refusal that names the environment door', async () => {
        const user = userEvent.setup();
        api.get.mockImplementation(async (url: string) => {
            if (url === '/secrets/nas/12') {
                const err: any = new Error('forbidden');
                err.response = {
                    status: 403,
                    data: { message: 'الكشفُ مطفأٌ في هذه البيئة. البابُ Secrets:RevealEnabled (المتغيّر SECRETS_REVEAL_ENABLED)' },
                };
                throw err;
            }
            return quietOneCall(url);
        });
        renderPage();

        await user.click(await screen.findByRole('button', { name: 'اكشف سرَّ السطر 12' }));

        // رسالةُ الخادمِ تُقتبَسُ كما هي بصيغتِها «(المتغيّر …)»، لا تُستبدَلُ بشريطٍ عامٍّ.
        expect(await screen.findByText(/البابُ Secrets:RevealEnabled \(المتغيّر SECRETS_REVEAL_ENABLED\)/))
            .toBeInTheDocument();
        expect(screen.queryByText(NAS_VALUE)).toBeNull();
    });

    it('does not blame the environment door for an unrelated refusal', async () => {
        const user = userEvent.setup();
        const base = api.get.getMockImplementation() as (url: string) => Promise<any>;
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients/7/password') {
                const err: any = new Error('forbidden');
                err.response = { status: 403, data: { message: 'لا تملك صلاحية عرض كلمة المرور' } };
                throw err;
            }
            return base(url);
        });
        renderPage();

        await user.click(await screen.findByRole('combobox'));
        await user.click(await screen.findByText('عميل تجريبي · sub7'));
        await user.click(screen.getByRole('button', { name: 'اكشف كلمة المرور' }));

        expect(await screen.findByText(/لا تملك صلاحية عرض كلمة المرور/)).toBeInTheDocument();
        // الرفضُ لا يسمّي البابَ، فاللافتةُ تبقى صادقةً: الكشفُ مفتوحٌ في هذه البيئةِ فعلاً.
        expect(await screen.findByText(/البابُ مفتوحٌ في هذه البيئة/)).toBeInTheDocument();
    });

    it('tells a non-admin why the screen is empty instead of showing nothing', async () => {
        auth.isAdmin = false;
        renderPage();

        expect(await screen.findByText(/للأدمنِ وحدَهُ/)).toBeInTheDocument();
        expect(api.get).not.toHaveBeenCalled();
    });
});

/** بقاءُ الجردِ والقوائمِ يعملُ في الاختباراتِ التي تُغيّرُ مساراً واحداً فقط. */
function quietOneCall(url: string): any {
    if (url === '/secrets/state') return { data: { data: statePayload(true) } };
    if (url === '/radius/nas') {
        return {
            data: {
                data: {
                    readable: true,
                    rows: [{ nasId: 12, host: '10.77.60.15', name: 'HAM_ViLAT', registered: true, secretFrom: 'جهاز', secretLength: 20 }],
                },
            },
        };
    }
    if (url === '/mikrotik-devices') {
        return { data: { data: [{ id: 3, name: 'برج السلمية', ipAddress: '10.10.0.1', username: 'admin', hasPassword: true, hasRadiusSecret: false }] } };
    }
    return { data: { data: [] } };
}
