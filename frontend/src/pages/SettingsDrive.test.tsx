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
    });

    it('shows the saved destination and refuses to save before anything changed', async () => {
        mountBackupTab();

        const field = await screen.findByLabelText('الوجهة');
        expect(field).toHaveValue('drive:shamstc-backups');
        // الشارةُ في رأسِ البطاقةِ لا في شريطِ الحالةِ أعلى الصفحةِ: الاثنانِ يرويانِ
        // الخبرَ نفسه، والاختبارُ الذي يعمُّ الصفحةَ كلَّها يقرأُ شارتينِ لا واحدةً.
        const card = screen.getByText(/نسخةٌ دوريّةٌ في Google Drive/).closest('div') as HTMLElement;
        expect(within(card).getByText(/دفعٌ خارجي مضبوط — لم يعمل بعد/)).toBeInTheDocument();
        expect(screen.getByRole('button', { name: /حفظُ الوجهة/ })).toBeDisabled();
    });

    it('writes both drive keys through the validated bulk save', async () => {
        const user = userEvent.setup();
        mountBackupTab();

        const field = await screen.findByLabelText('الوجهة');
        await user.clear(field);
        await user.type(field, 'drive:نسخ احتياطية');
        await user.click(screen.getByRole('button', { name: /حفظُ الوجهة/ }));

        await waitFor(() => expect(api.put).toHaveBeenCalledWith('/settings/bulk', {
            values: { backup_drive_remote: 'drive:نسخ احتياطية', backup_drive_enabled: 'true' },
        }));
    });

    it('names the environment as the owner while the panel field is left blank', async () => {
        mountBackupTab({
            ...driveFixture,
            panelRemote: '',
            remote: 'drive:from-env',
            source: 'env',
            env: { enabled: true, remote: 'drive:from-env' },
        });

        const field = await screen.findByLabelText('الوجهة');
        expect(field).toHaveValue('');
        expect(screen.getByText(/ملفُ الإعداداتِ يحكم/)).toBeInTheDocument();
        expect(await screen.findByText(/متغيّرُ البيئةِ يحكم: drive:from-env/)).toBeInTheDocument();
    });

    it('says plainly when the live test fails, and never as success', async () => {
        const user = userEvent.setup();
        mountBackupTab({ ...driveFixture, toolFound: false });
        api.post.mockImplementation((url: string) => Promise.resolve(
            url === '/backup/drive/test'
                ? { data: { success: true, data: { ok: false, remote: 'drive:shamstc-backups', source: 'panel', toolFound: false, state: 'waiting', message: 'لا rclone في الحاوية — ثبّت الأداة أو هيّئ الاتصال.' } } }
                : { data: { success: true, data: {} } },
        ));

        await screen.findByLabelText('الوجهة');
        await user.click(screen.getByRole('button', { name: /تجربةُ الوجهةِ الآن/ }));

        expect(await screen.findByText(/لا rclone في الحاوية/)).toBeInTheDocument();
        expect(screen.queryByText(/الوجهةُ تعمل/)).not.toBeInTheDocument();
    });

    it('warns that nothing leaves the server while encryption is off', async () => {
        mountBackupTab({ ...driveFixture, encryptionEnabled: false, canPush: false, requested: true, state: 'blocked-no-encryption' });

        await screen.findByLabelText('الوجهة');
        expect(screen.getByText(/التشفيرُ مطفأٌ الآن/)).toBeInTheDocument();
        const card = screen.getByText(/نسخةٌ دوريّةٌ في Google Drive/).closest('div') as HTMLElement;
        expect(within(card).getByText(/دفعٌ خارجي مضبوط والتشفير مطفأ/)).toBeInTheDocument();
    });
});
