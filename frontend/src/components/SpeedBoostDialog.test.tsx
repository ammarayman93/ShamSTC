import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import SpeedBoostDialog from './SpeedBoostDialog';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

// كتابةُ الحدِّ في radreply لا تنزلُ عن اتصالٍ قائمٍ: الشاشةُ التي وعدَتْ وحدَها
// كانتْ تُخضِرُ بيعاً لم يصلْ مشترِكَهُ إلى السرعةِ التي دفعَ ثمنَها.
const client = { id: 7, username: 'client-7', currentRate: '20M/20M' };

describe('SpeedBoostDialog', () => {
    beforeEach(() => {
        api.post.mockReset();
    });

    it('asks the router to cut the session and reports the survived one as unfinished', async () => {
        const user = userEvent.setup();
        const survived = 'كُتِبَ حدُّ client-7 (50M/50M) لكنَّ جلستَهُ الحيّةَ باقيةٌ على 20M/20M';
        api.post.mockResolvedValue({ data: { message: survived, data: { sessionState: 'Survived' } } });
        const onDone = vi.fn();

        render(<SpeedBoostDialog open onClose={vi.fn()} client={client} onDone={onDone} />);
        await user.type(screen.getByLabelText('السرعة الجديدة'), '50M/50M');
        await user.click(screen.getByRole('button', { name: 'رفع السرعة' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith(
            '/radius/speed-boost',
            expect.objectContaining({ applyNow: true }),
        ));
        await waitFor(() => expect(onDone).toHaveBeenCalledWith(survived, true));
    });

    it('keeps the warning off when the operator himself skipped the kick', async () => {
        const user = userEvent.setup();
        api.post.mockResolvedValue({
            data: { message: 'كُتِبَ حدُّ client-7 (50M/50M) ولم تُقطَعْ جلسةٌ', data: { sessionState: 'Unknown' } },
        });
        const onDone = vi.fn();

        render(<SpeedBoostDialog open onClose={vi.fn()} client={client} onDone={onDone} />);
        await user.type(screen.getByLabelText('السرعة الجديدة'), '50M/50M');
        await user.click(screen.getByRole('checkbox', { name: /تطبيق الآن/ }));
        await user.click(screen.getByRole('button', { name: 'رفع السرعة' }));

        await waitFor(() => expect(api.post).toHaveBeenCalledWith(
            '/radius/speed-boost',
            expect.objectContaining({ applyNow: false }),
        ));
        await waitFor(() => expect(onDone).toHaveBeenCalledWith(expect.any(String), false));
    });
});
