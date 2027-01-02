import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import Settings from './Settings';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

// البطاقةُ الأخيرةُ في تبويب التشغيل تكتبُ في تواريخِ الاشتراكِ، وبابُها في الخادمِ دورٌ
// نصّيٌّ لا رمزٌ: راويةُ الدورِ مقلوبةُ الافتراضِ حتى يقرأَ كلُّ وصفٍ شاشةَ من يملكُ الأمرَ.
const auth = vi.hoisted(() => ({ isAdmin: true }));

vi.mock('../context/AuthContext', () => ({
    useAuth: () => ({ isAdmin: auth.isAdmin, hasPermission: () => false }),
}));

// الوجهةُ كما ترسمُها الخلفيةُ في «/backup/drive»: ما في اللوحةِ، وما وراءَهُ من
// البيئةِ، وأيُّهما يحكمُ — والاختبارُ يقرأُ الشاشةَ كما يقرؤها المديرُ لا الدوالَ.
const driveFixture = {
    panelRemote: 'drive:shamstc-backups',
    panelEnabled: true,
    remote: 'drive:shamstc-backups',
    source: 'panel',
    requested: true,
    canPush: true,
    state: 'waiting',
    tool: 'rclone',
    toolFound: true,
    keepCount: 30,
    encryptionEnabled: true,
    env: { enabled: false, remote: '' },
};

function mountBackupTab(drive = driveFixture) {
    api.get.mockImplementation((url: string) => {
        if (url === '/settings/catalog') {
            return Promise.resolve({ data: { success: true, data: { groups: [], foreignKeys: [], foreignNote: null } } });
        }
        if (url === '/backup/list') return Promise.resolve({ data: { success: true, data: [] } });
        if (url === '/backup/status') {
            return Promise.resolve({
                data: {
                    success: true,
                    data: {
                        encryptionEnabled: drive.encryptionEnabled,
                        offsiteEnabled: drive.canPush,
                        offsiteRequested: drive.requested,
                        offsiteState: drive.state,
                        offsiteSource: drive.source,
                        backupDirectory: '/app/Backups',
                        retentionDays: 30,
                        last: null,
                    },
                },
            });
        }
        if (url === '/backup/drive') return Promise.resolve({ data: { success: true, data: drive } });
        if (url === '/settings/runtime') {
            return Promise.resolve({
                data: {
                    success: true,
                    data: { environment: 'Production', version: 'x', utcNow: '', localNow: '', machine: '', requiresRestart: false, sections: [] },
                },
            });
        }
        return Promise.resolve({ data: { success: true, data: {} } });
    });
    return render(<Settings />);
}

describe('Settings — وجهة Google Drive في تبويب النسخ', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        auth.isAdmin = true;
    });

    it('shows the saved destination and refuses to save before anything changed', async () => {
        mountBackupTab();

        // الوجهةُ المحفوظةُ سطرٌ واحدٌ في القاعدة، والشاشةُ قرارانِ: حسابٌ ومجلدٌ.
        expect(await screen.findByLabelText(/اسم الاتصال/)).toHaveValue('drive');
        expect(screen.getByLabelText('المجلد داخل الحساب')).toHaveValue('shamstc-backups');
        // الشارةُ في رأسِ البطاقةِ لا في شريطِ الحالةِ أعلى الصفحةِ: الاثنانِ يرويانِ
        // الخبرَ نفسه، والاختبارُ الذي يعمُّ الصفحةَ كلَّها يقرأُ شارتينِ لا واحدةً.
        const card = screen.getByText(/نسخةٌ دوريّةٌ في Google Drive/).closest('div') as HTMLElement;
        expect(within(card).getByText(/دفعٌ خارجي مضبوط — لم يعمل بعد/)).toBeInTheDocument();
        expect(screen.getByRole('button', { name: /حفظُ الوجهة/ })).toBeDisabled();
    });

    it('writes both drive keys through the validated bulk save', async () => {
        const user = userEvent.setup();
        mountBackupTab();

        const account = await screen.findByLabelText(/اسم الاتصال/);
        const folder = screen.getByLabelText('المجلد داخل الحساب');
        await user.clear(account);
        await user.type(account, 'drive2');
        await user.clear(folder);
        await user.type(folder, 'نسخ احتياطية');
        // السطرُ المركَّبُ ظاهرٌ قبلَ الحفظِ: من كتبَ حساباً ومجلداً يرى ماذا سيذهبُ إلى الأداة.
        expect(await screen.findByText('drive2:نسخ احتياطية')).toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: /حفظُ الوجهة/ }));

        await waitFor(() => expect(api.put).toHaveBeenCalledWith('/settings/bulk', {
            values: { backup_drive_remote: 'drive2:نسخ احتياطية', backup_drive_enabled: 'true' },
        }));
    });

    // اتصالٌ بلا مجلدٍ ليسَ وجهةً: «drive:» ترفضُها القاعدةُ، فالشاشةُ تردُّها قبلَ الرحلةِ.
    it('refuses an account with no folder and never sends the half destination', async () => {
        const user = userEvent.setup();
        mountBackupTab();

        const folder = await screen.findByLabelText('المجلد داخل الحساب');
        await user.clear(folder);

        expect(await screen.findByText(/بلا مجلدٍ لا وجهةَ كاملة/)).toBeInTheDocument();
        await user.click(screen.getByRole('button', { name: /حفظُ الوجهة/ }));
        await waitFor(() => expect(api.put).not.toHaveBeenCalled());
    });

    it('names the environment as the owner while the panel field is left blank', async () => {
        mountBackupTab({
            ...driveFixture,
            panelRemote: '',
            remote: 'drive:from-env',
            source: 'env',
            env: { enabled: true, remote: 'drive:from-env' },
        });

        expect(await screen.findByLabelText(/اسم الاتصال/)).toHaveValue('');
        expect(screen.getByText(/ملفُ الإعداداتِ يحكم/)).toBeInTheDocument();
        expect(await screen.findByText(/لأنَّ اللوحةَ فارغة/)).toBeInTheDocument();
    });

    it('says plainly when the live test fails, and never as success', async () => {
        const user = userEvent.setup();
        mountBackupTab({ ...driveFixture, toolFound: false });
        api.post.mockImplementation((url: string) => Promise.resolve(
            url === '/backup/drive/test'
                ? { data: { success: true, data: { ok: false, remote: 'drive:shamstc-backups', source: 'panel', toolFound: false, state: 'waiting', message: 'لا rclone في الحاوية — ثبّت الأداة أو هيّئ الاتصال.' } } }
                : { data: { success: true, data: {} } },
        ));

        await screen.findByLabelText(/اسم الاتصال/);
        await user.click(screen.getByRole('button', { name: /تجربةُ الوجهةِ الآن/ }));

        expect(await screen.findByText(/لا rclone في الحاوية/)).toBeInTheDocument();
        expect(screen.queryByText(/الوجهةُ تعمل/)).not.toBeInTheDocument();
    });

    it('warns that nothing leaves the server while encryption is off', async () => {
        mountBackupTab({ ...driveFixture, encryptionEnabled: false, canPush: false, requested: true, state: 'blocked-no-encryption' });

        await screen.findByLabelText(/اسم الاتصال/);
        expect(screen.getByText(/التشفيرُ مطفأٌ الآن/)).toBeInTheDocument();
        const card = screen.getByText(/نسخةٌ دوريّةٌ في Google Drive/).closest('div') as HTMLElement;
        expect(within(card).getByText(/دفعٌ خارجي مضبوط والتشفير مطفأ/)).toBeInTheDocument();
    });
});

// لحظةُ القطعِ: الشاشةُ لا تعرفُ كم سطراً ينتهي فجراً حتى تسألَ الخادمَ، ولا تملكُ أن
// تعرضَ زراً «يُوحدُّ» قبلَ أن يُجابَ السؤالُ — فعدٌّ لم يُعمَلْ ليس صفرًا، وصفرٌ حقيقيٌّ لا عملَ له.
const EXPIRY_URL = '/subscriptions/normalize-expiry-time';

function expiryBody(over: Record<string, unknown> = {}) {
    return {
        applied: false,
        midnightAhead: 0,
        leftPast: 0,
        moved: 0,
        shown: 0,
        radiusFailures: [] as string[],
        sample: [] as { id: number; username: string; from: string; to: string }[],
        message: 'معاينةٌ: لم يُكتبْ شيءٌ.',
        ...over,
    };
}

async function mountRuntimeTab(post: (apply: boolean) => unknown) {
    mountBackupTab();
    api.post.mockImplementation((url: string, _body: unknown, config?: { params?: { apply?: boolean } }) => (
        url === EXPIRY_URL
            ? Promise.resolve({ data: { success: true, data: post(config?.params?.apply === true) } })
            : Promise.resolve({ data: { success: true, data: {} } })
    ));
    const user = userEvent.setup();
    await screen.findByLabelText(/اسم الاتصال/);
    await user.click(await screen.findByRole('tab', { name: /قيم التشغيل/ }));
    return user;
}

describe('Settings — لحظةُ قطعِ الاشتراكِ في تبويب التشغيل', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        auth.isAdmin = true;
    });

    it('keeps the rewrite shut until the count is read, and shut on a true zero', async () => {
        const user = await mountRuntimeTab(() => expiryBody());
        const apply = screen.getByRole('button', { name: /وحّدِ اللحظةَ على الظهرِ/ });

        expect(screen.getByText(/لم تُعَدَّ السطورُ بعدُ/)).toBeInTheDocument();
        expect(apply).toBeDisabled();

        await user.click(screen.getByRole('button', { name: /كم سطراً ينتهي فجراً/ }));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith(EXPIRY_URL, null, { params: { apply: false } }));

        expect(await screen.findByText(/معاينةٌ: لا سطرَ ينتهي فجراً/)).toBeInTheDocument();
        expect(apply).toBeDisabled();
        expect(api.post).not.toHaveBeenCalledWith(EXPIRY_URL, null, { params: { apply: true } });
    });

    it('counts from the server, offers the rewrite once rows wait, and moves only the future ones', async () => {
        const user = await mountRuntimeTab((apply) => expiryBody(apply
            ? { applied: true, moved: 14, shown: 14, midnightAhead: 14, message: 'وُحِّدَ وقتُ قطعِ 14 اشتراكاً على 12:00 ظهراً.' }
            : { midnightAhead: 14, leftPast: 7, shown: 14, message: 'معاينةٌ: 14 لم يحنْ وقتُها، و7 سطورٌ ماضيةٌ بقيتْ — لم يُكتبْ شيءٌ.' }));

        await user.click(screen.getByRole('button', { name: /كم سطراً ينتهي فجراً/ }));
        const apply = await screen.findByRole('button', { name: /وحّدِ اللحظةَ على الظهرِ/ });
        await waitFor(() => expect(apply).toBeEnabled());

        // ما مضى وقتُهُ شاهدٌ لا مهمّةٌ: تُعرَضُ العدّةُ ولا تُحرَّكُ السطورُ الماضيةُ.
        expect(screen.getByText(/مضى وقتُها فبقيتْ كما هي: 7/)).toBeInTheDocument();

        await user.click(apply);
        await waitFor(() => expect(api.post).toHaveBeenCalledWith(EXPIRY_URL, null, { params: { apply: true } }));

        expect(await screen.findByText(/وُحِّدَ وقتُ قطعِ 14 اشتراكاً/)).toBeInTheDocument();
        expect(screen.getByText(/تطبيقٌ: وُحِّدتْ لحظةُ 14 اشتراكاً على 12:00/)).toBeInTheDocument();
        // لا إعادةَ تطبيقٍ بلا عدٍّ جديدٍ: الشاشةُ بعدَ الكتابةِ تنتظرُ سؤالاً ثانياً.
        expect(apply).toBeDisabled();
    });

    it('says the network was not told when RADIUS refused, instead of a clean success', async () => {
        const user = await mountRuntimeTab((apply) => expiryBody(apply
            ? {
                applied: true, moved: 2, shown: 2, midnightAhead: 2,
                radiusFailures: ['ahmad-1', 'ahmad-2'],
                message: 'وُحِّدَ وقتُ قطعِ 2 اشتراكاً، لكنَّ السطرَ لم يصلْ إلى RADIUS لـ2.',
            }
            : { midnightAhead: 2, shown: 2 }));

        await user.click(screen.getByRole('button', { name: /كم سطراً ينتهي فجراً/ }));
        await user.click(await screen.findByRole('button', { name: /وحّدِ اللحظةَ على الظهرِ/ }));

        expect(await screen.findByText(/حتى يُعادَ الطلبُ/)).toBeInTheDocument();
        expect(screen.getByText(/ahmad-1، ahmad-2/)).toBeInTheDocument();
        expect(screen.queryByText(/وأُبلِغَ RADIUSُ تاريخَهُ الجديدَ/)).not.toBeInTheDocument();
    });

    it('names the read failure as unread rather than as zero rows', async () => {
        mountBackupTab();
        api.post.mockImplementation((url: string) => (
            url === EXPIRY_URL
                ? Promise.reject({ response: { status: 500, data: { message: 'تعذّر العدُّ.' } } })
                : Promise.resolve({ data: { success: true, data: {} } })
        ));
        const user = userEvent.setup();
        await screen.findByLabelText(/اسم الاتصال/);
        await user.click(await screen.findByRole('tab', { name: /قيم التشغيل/ }));
        await user.click(screen.getByRole('button', { name: /كم سطراً ينتهي فجراً/ }));

        expect(await screen.findByText('تعذّر العدُّ.')).toBeInTheDocument();
        expect(screen.queryByText(/لا سطرَ ينتهي فجراً/)).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: /وحّدِ اللحظةَ على الظهرِ/ })).toBeDisabled();
    });

    it('hides the rewrite card from a hand that is not the manager', async () => {
        // بابُ التوحيدِ في الخادمِ دورٌ نصّيٌّ لا رمزٌ: بطاقةٌ تُعرَضُ لموظفٍ ثم يُردُّ طلبُهُ 403
        // أصدقُ أن تُطوى، والمطبويُّ بطاقةُ الكتابةِ وحدَها لا شاشةُ القراءةِ التي فوقَها.
        auth.isAdmin = false;
        mountBackupTab();
        const user = userEvent.setup();
        await screen.findByLabelText(/اسم الاتصال/);
        await user.click(await screen.findByRole('tab', { name: /قيم التشغيل/ }));

        expect(screen.queryByText('لحظةُ قطعِ الاشتراك')).toBeNull();
        expect(screen.queryByRole('button', { name: /كم سطراً ينتهي فجراً/ })).toBeNull();
        expect(screen.queryByRole('button', { name: /وحّدِ اللحظةَ على الظهرِ/ })).toBeNull();
        expect(api.post).not.toHaveBeenCalledWith(EXPIRY_URL, null, { params: { apply: false } });
        expect(screen.getByText(/هذه قيمٌ من appsettings\.json/)).toBeInTheDocument();
    });
});
