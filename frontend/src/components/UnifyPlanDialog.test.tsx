import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import UnifyPlanDialog from './UnifyPlanDialog';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
}));

const ask = vi.hoisted(() => vi.fn());

vi.mock('../services/api', () => ({ default: api }));
vi.mock('./Confirm', () => ({ useConfirm: () => ask }));

const plans = [
    { id: 12, name: 'أربعُ ميغا (موحَّدةٌ)', speed: '4M' },
    { id: 9, name: 'ثمانيُ ميغا', speed: '8M' },
];

const groups = {
    data: {
        data: {
            items: [{ speed: '4M', subscribers: 14 }, { speed: '8M', subscribers: 5 }],
            total: 19,
        },
    },
};

const previewBody = {
    data: {
        message: 'معاينةٌ: خمسةٌ عشرَ مشتركاً سيتغيّرُ اسمُ باقتِهم',
        data: {
            targetPlanId: 12, targetPlanName: 'أربعُ ميغا (موحَّدةٌ)', targetSpeed: '4M',
            matched: 14, withSubscription: 14, withoutSubscription: 0, alreadyOnPlan: 0,
            willChange: 14, changed: 0, pushRadius: false, preview: true,
            fromPlans: [{ planId: 9, planName: 'ثمانيُ ميغا', subscribers: 14 }],
        },
    },
};

describe('UnifyPlanDialog', () => {
    beforeEach(() => {
        api.get.mockReset();
        api.post.mockReset();
        ask.mockReset();
        ask.mockResolvedValue(true);
        api.get.mockResolvedValue(groups);
    });

    it('reads the live speed groups from the radius card, not the plan notebook', async () => {
        render(<UnifyPlanDialog open plans={plans} onClose={vi.fn()} />);
        await screen.findByText('14 مشتركاً');
        expect(api.get).toHaveBeenCalledWith('/plans/speed-groups');
    });

    it('will not execute what it has not shown: the button waits for a preview', async () => {
        const user = userEvent.setup();
        api.post.mockResolvedValue(previewBody);

        render(<UnifyPlanDialog open plans={plans} initialPlanId={12} onClose={vi.fn()} />);
        await screen.findByText('14 مشتركاً');

        expect(screen.getByRole('button', { name: 'نفّذِ التوحيدَ' })).toBeDisabled();

        await user.click(screen.getByRole('button', { name: 'معاينةٌ قبلَ التنفيذِ' }));
        await waitFor(() => expect(api.post).toHaveBeenCalledWith(
            '/plans/12/unify-clients', { speed: '4M', preview: true },
        ));

        expect(await screen.findByRole('button', { name: 'نفّذِ التوحيدَ' })).toBeEnabled();
        // المعاينةُ لا تُنفّذُ نصفَ عملٍ: طلبٌ واحدٌ فقط خرجَ حتى هنا.
        expect(api.post).toHaveBeenCalledTimes(1);
    });

    it('names the plan in the ledger and leaves the live load alone by default', async () => {
        const user = userEvent.setup();
        api.post.mockResolvedValue(previewBody);

        render(<UnifyPlanDialog open plans={plans} initialPlanId={12} onClose={vi.fn()} />);
        await screen.findByText('14 مشتركاً');
        await user.click(screen.getByRole('button', { name: 'معاينةٌ قبلَ التنفيذِ' }));

        const apply = await screen.findByRole('button', { name: 'نفّذِ التوحيدَ' });
        await user.click(apply);

        await waitFor(() => expect(api.post).toHaveBeenLastCalledWith(
            '/plans/12/unify-clients', { speed: '4M', preview: false, pushRadius: false },
        ));
    });

    it('voids the reading when the target changes: no number for one decision on another', async () => {
        const user = userEvent.setup();
        api.post.mockResolvedValue(previewBody);

        render(<UnifyPlanDialog open plans={plans} initialPlanId={12} onClose={vi.fn()} />);
        await screen.findByText('14 مشتركاً');
        await user.click(screen.getByRole('button', { name: 'معاينةٌ قبلَ التنفيذِ' }));
        expect(await screen.findByRole('button', { name: 'نفّذِ التوحيدَ' })).toBeEnabled();

        await user.click(screen.getByRole('radio', { name: /ثماني/ }));
        expect(screen.getByRole('button', { name: 'نفّذِ التوحيدَ' })).toBeDisabled();
    });

    it('shows the speed the plan carries is not the speed the group pulls', async () => {
        render(<UnifyPlanDialog open plans={plans} initialPlanId={9} onClose={vi.fn()} />);
        await screen.findByText('14 مشتركاً');

        // المجموعةُ المختارةُ أولُها «4M» والباقةُ «8M»: الاسمُ سيتوحَّدُ والحِملُ يبقى
        // مختلفاً، والشاشةُ تقولُ ذلكَ قبلَ أن يُنطَقَ بهِ في الفوترةِ.
        expect(await screen.findByText(/مكتوبةٌ بسرعةِ 8M/)).toBeInTheDocument();
    });
});
