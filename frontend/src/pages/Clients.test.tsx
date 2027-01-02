import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Clients from './Clients';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

// الحقلُ السريُّ للمديرِ وحدَهُ، فالصلاحيةُ تُختبَرُ لا تُفترَضُ: رايةٌ مقلوبةٌ هنا تعني
// أنَّ اختباراً ينجو وموظفاً في الصالةِ يُرفضُ طلبُهُ.
const auth = vi.hoisted(() => ({ isAdmin: false }));

vi.mock('../services/api', () => ({ default: api }));
vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ hasPermission: () => false, isAdmin: auth.isAdmin }),
}));

const client = {
    id: 7,
    username: 'client7',
    fullName: 'عميل تجريبي',
    phone: '0944000000',
    email: '',
    status: 'Active',
    nationalId: '',
    macAddress: '',
    ipAddress: '',
    birthDate: '1995-05-10T00:00:00',
    // تواريخُ الاشتراكِ صارت إجراءً مستقلاًّ يُفتح من قائمةِ الإجراءات، وحفظُها لا
    // يُتاحُ لعميلٍ بلا اشتراك؛ فالبطاقةُ هنا تحمل اشتراكاً كي يبقى السؤالُ عن
    // رسالةِ الخادمِ لا عن زرٍّ معطَّل.
    activeSubscription: {
        id: 1,
        planName: 'باقة تجريبية',
        startDate: '2026-05-01T12:00:00',
        endDate: '2026-06-01T12:00:00',
        isActive: true,
    },
};

const openEdit = async (user: ReturnType<typeof userEvent.setup>) => {
    const username = await screen.findByText('client7');
    const row = username.closest('tr');
    expect(row).not.toBeNull();
    await user.click(within(row as HTMLTableRowElement).getByRole('button'));
    await user.click(screen.getByRole('menuitem', { name: 'تعديل البيانات' }));
};

const openDates = async (user: ReturnType<typeof userEvent.setup>) => {
    const username = await screen.findByText('client7');
    const row = username.closest('tr');
    expect(row).not.toBeNull();
    await user.click(within(row as HTMLTableRowElement).getByRole('button'));
    await user.click(screen.getByRole('menuitem', { name: 'تواريخ الاشتراك' }));
};

const setSubscriptionDates = async () => {
    // حقلَا date لا يملؤهما user.type ائتماناً على كل متصفّح، فالكتابةُ مباشرة.
    fireEvent.change(await screen.findByLabelText('تاريخ البداية'), { target: { value: '2026-01-01' } });
    fireEvent.change(screen.getByLabelText('تاريخ النهاية'), { target: { value: '2020-01-01' } });
};

describe('Clients edit', () => {
    beforeEach(() => {
        auth.isAdmin = false;
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients') {
                return { data: { success: true, data: { data: [client], total: 1 } } };
            }
            if (url === '/clients/7') return { data: { success: true, data: client } };
            if (url === '/clients/7/live-stats') return { data: { data: null } };
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        api.put.mockResolvedValue({ data: { success: true, data: {} } });
    });

    it('sends an explicit clear command when the birth date is removed', async () => {
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
        await user.click(screen.getByRole('menuitem', { name: 'تعديل البيانات' }));

        const birthDate = await screen.findByLabelText('تاريخ الولادة');
        expect(birthDate).toHaveValue('1995-05-10');
        await user.clear(birthDate);
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
        expect(api.put).toHaveBeenCalledWith(
            '/clients/7',
            expect.objectContaining({ birthDate: null, clearBirthDate: true }),
        );
    });

    it('sends the edited username and shows the server rename warning', async () => {
        api.put.mockResolvedValue({
            data: {
                success: true,
                message: 'تم تحديث بيانات العميل وتغيير اسم المستخدم إلى «client7-new» — حدّث اسم المستخدم في جهاز العميل',
            },
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        const username = await screen.findByLabelText('اسم المستخدم');
        expect(username).not.toHaveAttribute('readonly');
        await user.clear(username);
        await user.type(username, 'client7-new');
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledTimes(1));
        expect(api.put).toHaveBeenCalledWith(
            '/clients/7',
            expect.objectContaining({ username: 'client7-new' }),
        );
        expect(await screen.findByText(/تغيير اسم المستخدم إلى «client7-new»/)).toBeInTheDocument();
    });

    it('names the session it cut when the new end date suspends the client', async () => {
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/subscription-dates'
            ? { data: { success: true, data: { isActive: false, sessionKicked: true } } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openDates(user);
        await setSubscriptionDates();
        await user.click(screen.getByRole('button', { name: 'حفظ التواريخ' }));

        expect(await screen.findByText('تم تحديث التواريخ وتعليق الاشتراك وفصل الجلسة')).toBeInTheDocument();
    });

    it('says so when suspending by date closed no live session', async () => {
        // «فُصلت» ليست نجاحاً عن مشترٍ لا خطّ له: الشاشةُ تقرأُ الردَّ لا تفترضُه.
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/subscription-dates'
            ? { data: { success: true, data: { isActive: false, sessionKicked: false } } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openDates(user);
        await setSubscriptionDates();
        await user.click(screen.getByRole('button', { name: 'حفظ التواريخ' }));

        expect(await screen.findByText('تم تحديث التواريخ وتعليق الاشتراك؛ لا جلسة حيّة لفصلها')).toBeInTheDocument();
    });

    it('says the card did not follow when the new date never reached RADIUS', async () => {
        // سطرٌ أخضرُ في اللوحةِ وحزامٌ ميّتٌ في radcheck: تاريخُ الشبكةِ يُقرَأُ من
        // الردِّ لا من تاريخِ الاشتراكِ، وإلا بقيَ المشتركُ مرفوضاً وهو مدفوعٌ.
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/subscription-dates'
            ? { data: { success: true, data: { isActive: true, radiusDateApplied: false } } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openDates(user);
        await setSubscriptionDates();
        await user.click(screen.getByRole('button', { name: 'حفظ التواريخ' }));

        expect(await screen.findByText(
            'تم تحديث تواريخ الاشتراك — لكن سطرَ التاريخِ في RADIUS لم يُكتَبْ، فأعِدِ المحاولةَ أو افصلْهُ من البطاقةِ',
        )).toBeInTheDocument();
    });

    it('shows red instead of green when activation leaves the card rejected', async () => {
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients') {
                return { data: { success: true, data: { data: [{ ...client, status: 'Suspended' }], total: 1 } } };
            }
            if (url === '/clients/7') return { data: { success: true, data: { ...client, status: 'Suspended' } } };
            if (url === '/clients/7/live-stats') return { data: { data: null } };
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        api.post.mockResolvedValue({
            data: {
                success: true,
                data: {
                    radiusEnabled: false,
                    message: 'تم تفعيل العميل بنجاح — لكن بطاقةَ RADIUS بقِيَت مرفوضةً، فأعِدِ التفعيلَ قبلَ أن يتصلَ المشتركُ',
                },
            },
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
        await user.click(screen.getByRole('menuitem', { name: /تفعيل العميل/ }));
        await user.click(screen.getByRole('button', { name: 'تفعيل' }));

        expect(await screen.findByText(
            'تم تفعيل العميل بنجاح — لكن بطاقةَ RADIUS بقِيَت مرفوضةً، فأعِدِ التفعيلَ قبلَ أن يتصلَ المشتركُ',
        )).toBeInTheDocument();
    });

    it('shows red when suspending left the accounting session open', async () => {
        // «أُوقفَ» وسطرُ radacct على حالِهِ: الجلسةُ تُحصى حيّةً واللوحةُ تقولُ موقوفاً،
        // فالعبرةُ بردِّ البطاقةِ لا بضوءٍ أخضرَ.
        api.post.mockResolvedValue({
            data: {
                success: true,
                data: {
                    radiusDisabled: true,
                    radacctClosed: false,
                    sessionKicked: true,
                    message: 'تم إيقاف العميل وفصل جلسته من الشبكة — وبقِيَ سطرُ الجلسةِ في radacct مفتوحاً، تُحصى حيّةً واللوحةُ تقولُ موقوفاً',
                },
            },
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
        await user.click(screen.getByRole('menuitem', { name: /إيقاف العميل/ }));
        const dialog = await screen.findByRole('dialog');
        await user.click(within(dialog).getByRole('button', { name: 'إيقاف' }));

        expect(await screen.findByText(/بقِيَ سطرُ الجلسةِ في radacct مفتوحاً/)).toBeInTheDocument();
    });

    it('keeps the refusal visible inside the delete dialog when the card will not close', async () => {
        // الحذفُ الآن يرفضُ أن يتركَ بطاقةً حيّةً بلا صاحبٍ؛ والرسالةُ خلفَ النافذةِ
        // لا تُرى، فتُكتَبُ داخلَها حيثَ يقفُ الموظفُ.
        api.delete.mockRejectedValue({
            response: {
                data: {
                    success: false,
                    message: 'لم تُغلَقْ بطاقةُ RADIUS لهذا العميلِ، فالحذفُ يتركوها حيّةً لا سبيلَ إلى إقفالِها من اللوحةِ. أصلحْ وصولَ التطبيقِ إلى قاعدةِ RADIUS ثمَّ أعدِ الحذفَ.',
                },
            },
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
        await user.click(screen.getByRole('menuitem', { name: /^حذف$/ }));
        const dialog = await screen.findByRole('dialog');
        await user.click(within(dialog).getByRole('button', { name: 'حذف' }));

        expect(await within(dialog).findByText(/لم تُغلَقْ بطاقةُ RADIUS/)).toBeInTheDocument();
        expect(within(dialog).getByText(/هل تريد حذف العميل/)).toBeInTheDocument();
    });

    it('reads the survived session from the server after a date change', async () => {
        // «sessionKicked: false» تجمعُ «لا جلسةَ» و«بقيتِ الجلسةُ» و«لم تُقرَأْ»:
        // لا يملكُ المتصفحُ أن يخترعَ جملةً عن راوترٍ لا يعرفُهُ، فيقرؤُا قولَ الخادمِ.
        const survived = 'تم تحديث تواريخ الاشتراك لكنَّ جلسةَهُ الحيّةَ باقيةٌ لم تُفصلْ';
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/subscription-dates'
            ? { data: { success: true, data: { isActive: false, sessionKicked: false, sessionState: 'Survived', message: survived } } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openDates(user);
        await setSubscriptionDates();
        await user.click(screen.getByRole('button', { name: 'حفظ التواريخ' }));

        expect(await screen.findByText(survived)).toBeInTheDocument();
        expect(screen.queryByText('تم تحديث التواريخ وتعليق الاشتراك؛ لا جلسة حيّة لفصلها')).toBeNull();
    });

    // الدفترُ باقاتٌ لا أرقامٌ: الشاشةُ التي تفتحُ حقلاً حرّاً للسرعةِ تكذبُ على
    // البطاقةِ، لأنَّ ما يُحفظُ في radreply لا تعرفُ لهُ الباقةُ اسماً.
    const speedPlans = [
        { id: 41, name: 'عشرونَ ميغا', speed: '20M/5M', price: 9000, durationDays: 30 },
        { id: 42, name: 'خمسةٌ ميغا', speed: '5M/5M', price: 4000, durationDays: 30 },
    ];

    const openSpeedMenu = async (user: ReturnType<typeof userEvent.setup>) => {
        const username = await screen.findByText('client7');
        const row = username.closest('tr');
        expect(row).not.toBeNull();
        await user.click(within(row as HTMLTableRowElement).getByRole('button'));
    };

    it('saves the speed as a plan and reads the survived session from the server', async () => {
        auth.isAdmin = true;
        const base = api.get.getMockImplementation()!;
        api.get.mockImplementation(async (url: string) => (url === '/plans'
            ? { data: { data: speedPlans } }
            : base(url)));
        // السطرُ في radcheck جديدٌ والاتصالُ الحاليُّ على السقفِ القديمِ: لو قالتِ
        // الشاشةُ «تم حفظ السرعة» وحدها بقِيَ المشتركُ على حدِّه وهو يظنَّهُ صعدَ.
        const survived = 'حُدِّثَ حدُّ السرعةِ في RADIUSِ لكنَّ جلسةَهُ الحيّةَ باقيةٌ لم تُفصلْ';
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/speed'
            ? { data: { success: true, data: { sessionKicked: false, sessionState: 'Survived', message: survived } } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openSpeedMenu(user);
        await user.click(await screen.findByRole('menuitem', { name: 'تغيير السرعة' }));

        const save = await screen.findByRole('button', { name: 'حفظ السرعة' });
        expect(save).toBeDisabled();
        await user.click(await screen.findByRole('combobox', { name: 'الباقة / السرعة' }));
        await user.click(await screen.findByRole('option', { name: /عشرونَ ميغا/ }));
        await user.click(save);

        await waitFor(() => expect(api.put).toHaveBeenCalledWith('/clients/7/speed', { planId: 41 }));
        expect(await screen.findByText(survived)).toBeInTheDocument();
        expect(screen.queryByText('تم حفظ السرعة؛ لا توجد جلسة PPP نشطة لفصلها')).toBeNull();
    });

    it('hides the speed action from an employee who is not the manager', async () => {
        // الصلاحيةُ الممنوحةُ لا تفتحُ بابَ السقفِ: الخادمُ يردُّ الموظفَ 403، فزرٌّ
        // يظهرُ ثم يُرفَضُ أصدقُ أن يُخبَّأَ منه.
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openSpeedMenu(user);
        await screen.findByRole('menuitem', { name: 'إعادة تعيين كلمة المرور' });
        expect(screen.queryByRole('menuitem', { name: 'تغيير السرعة' })).toBeNull();
        expect(api.put).not.toHaveBeenCalled();
    });

    // بابُ كلمةِ المرورِ `[Authorize(Roles = "Admin")]` فوقَ رمزٍ أوسعَ منه، والجوابُ
    // كلمةٌ نصّاً: سؤالُ الموظفِ عن الطريقِ يسألُ الشاشةَ لا عن الرمزِ الممنوحِ له.
    it('hides the reveal entry from an employee who is not the manager', async () => {
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openSpeedMenu(user);
        await screen.findByRole('menuitem', { name: 'إعادة تعيين كلمة المرور' });
        expect(screen.queryByRole('menuitem', { name: 'عرض كلمة المرور' })).toBeNull();
        expect(api.get).not.toHaveBeenCalledWith('/clients/7/password');
    });

    it('reveals the password to the manager through the same entry', async () => {
        auth.isAdmin = true;
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients/7/password') {
                return { data: { success: true, data: { password: 'Qa-Sir-4213' } } };
            }
            if (url === '/clients') {
                return { data: { success: true, data: { data: [client], total: 1 } } };
            }
            if (url === '/clients/7') return { data: { success: true, data: client } };
            if (url === '/clients/7/live-stats') return { data: { data: null } };
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openSpeedMenu(user);
        await user.click(await screen.findByRole('menuitem', { name: 'عرض كلمة المرور' }));

        expect(await screen.findByText('Qa-Sir-4213')).toBeInTheDocument();
        expect(api.get).toHaveBeenCalledWith('/clients/7/password');
    });

    // الفلاترُ الجديدةُ تُمسَكُ من بطاقتِها العربيةِ لا من ترتيبِها في الشريطِ: لو
    // سبقَها صندوقٌ أو تأخّرَ بقِيَ الاختبارُ يضغطُ على نفسِ السؤالِ الخطأِ ويخبرُنا أنَّ
    // الشاشةَ سليمةٌ وهي كاذبةٌ.
    const selectNextTo = (label: string) => {
        const box = screen.getByText(label).nextElementSibling?.querySelector('[role=combobox]');
        if (!box) throw new Error(`لا صندوقَ اختيارٍ بجانبَ «${label}»`);
        return box as HTMLElement;
    };

    it('asks the server for the connection, subscription and plan it filtered by', async () => {
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients') {
                return { data: { success: true, data: { data: [{ ...client, connectionState: 'offline' }], total: 1 } } };
            }
            if (url === '/plans') {
                return { data: { data: [{ id: 12, name: 'باقة الكابل', speed: '8M/8M', price: 1000, durationDays: 30 }] } };
            }
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await screen.findByText('client7');
        const pick = async (label: string, option: string) => {
            await user.click(selectNextTo(label));
            await user.click(await screen.findByRole('option', { name: option }));
        };
        await pick('الاتصال:', 'غير متصلين');
        await pick('الاشتراك:', 'منتهٍ أو موقوف');
        await pick('الباقة:', 'باقة الكابل');

        // العدُّ من الخادمِ: لو قصّتِ الصفحةُ نفسُها النتائجَ لقالَت «1 من 500» لعشرةٍ
        // منتهيةٍ، وظنَّ الموظفُ أنَّ باقتَهُ خلتْ من الناسِ.
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/clients',
            expect.objectContaining({
                params: expect.objectContaining({
                    connection: 'offline', subscription: 'expired', planId: 12,
                }),
            })));
    });

    it('calls an unread connection unread instead of offline', async () => {
        // «لم تستجبْ بطاقةُ الراوترِ» و«لا جلسةَ لهُ» جملتانِ مختلفتانِ: الثانيةُ
        // توجبُ قطعَ التذكرةِ على الفنيِّ، والأولى توجبُ أن يُسألَ الراوترُ.
        api.get.mockImplementation(async (url: string) => {
            if (url === '/clients') {
                return { data: { success: true, data: { data: [{ ...client, connectionState: 'unread' }], total: 1 } } };
            }
            if (url === '/branches/scope') {
                return { data: { data: { options: [], unrestricted: true } } };
            }
            return { data: { data: [] } };
        });
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        expect(await screen.findByText('لم تُقرأ حالته')).toBeInTheDocument();
        expect(screen.queryByText('غير متصل')).toBeNull();
        expect(screen.queryByText('متصل')).toBeNull();
    });

    // ===== كلمةُ المرورِ من «تعديل البيانات» =====

    it('does not touch the password endpoint when the field is left empty', async () => {
        // الحقلُ الفارغُ «لا تُغيّرْ شيئاً»، لا «اكتبْ كلمةً فارغةً» ولا «أعِدْ توليدَها»:
        // من مسحَ الخانةَ بطريقِ الخطأِ لا يجبُ أن يبدّلَ سرَّ مشتركٍ حيٍّ.
        auth.isAdmin = true;
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        const pw = await screen.findByLabelText('كلمة المرور');
        expect(pw).toHaveValue('');
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledWith('/clients/7', expect.anything()));
        expect(api.put).not.toHaveBeenCalledWith('/clients/7/password', expect.anything());
    });

    it('sends a typed password to its own endpoint after the card is saved', async () => {
        auth.isAdmin = true;
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/password'
            ? { data: { success: true, data: { radiusUpdated: true }, message: 'تم ضبط كلمة المرور في البوابة وفي RADIUS معاً' } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        await user.type(screen.getByLabelText('كلمة المرور'), 's7cret-pass');
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        await waitFor(() => expect(api.put).toHaveBeenCalledWith(
            '/clients/7/password', { password: 's7cret-pass' }));
        // الشاشةُ تنقلُ قولَ الخادمِ كلَّهُ: «في البوابةِ وفي RADIUSِ معاً» هي البشارةُ،
        // ولو اكتفتْ بـ «تمَّ التحديثِ» لظنَّ المديرُ أنَّ الإنترنتَ صارَ يفتحُ بابَهُ.
        expect(await screen.findByText(/تم ضبط كلمة المرور في البوابة وفي RADIUS معاً/)).toBeInTheDocument();
    });

    it('repeats the server warning when radius never got the new secret', async () => {
        auth.isAdmin = true;
        api.put.mockImplementation(async (url: string) => (url === '/clients/7/password'
            ? { data: { success: true, data: { radiusUpdated: false }, message: 'تم ضبط كلمة المرور في البوابة — لكن سطر RADIUS لم يُكتَبْ، فالإنترنت ما زال على الكلمة القديمة' } }
            : { data: { success: true, data: {} } }));
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        await user.type(screen.getByLabelText('كلمة المرور'), 's7cret-pass');
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        expect(await screen.findByText(/لكن سطر RADIUS لم يُكتَبْ/)).toBeInTheDocument();
    });

    it('refuses a too-short password before it asks the network', async () => {
        auth.isAdmin = true;
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        await user.type(screen.getByLabelText('كلمة المرور'), 'abc');
        await user.click(screen.getByRole('button', { name: 'حفظ التعديلات' }));

        expect(await screen.findByText('كلمة المرور يجب أن تكون بين 4 و64 محرفاً')).toBeInTheDocument();
        expect(api.put).not.toHaveBeenCalled();
    });

    it('hides the field from an employee because the endpoint is admin-only', async () => {
        // حقلٌ يظهرُ ثم يردُّ «ممنوعٌ» يُضيّعُ بطاقةً كاملةً في الصالةِ.
        auth.isAdmin = false;
        const user = userEvent.setup();
        render(
            <MemoryRouter>
                <Clients />
            </MemoryRouter>,
        );

        await openEdit(user);
        await screen.findByLabelText('تاريخ الولادة');
        expect(screen.queryByLabelText('كلمة المرور')).toBeNull();
    });
});
