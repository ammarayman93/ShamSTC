import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { startIdlePoll } from './idlePoll';

// ثمانيُ شاشاتٍ تنبضُ كلَّ خمسَ عشرةَ إلى ستّينَ ثانية، والتبويبُ المطويُّ كانَ
// يدفعُ الثمنَ كاملًا: مدققةُ الجلساتُ ومسحُ radacct يُعادانِ لمَن لا ينظرُ.
// القياسُ هنا هو عددُ الرحلاتِ لا وقتُها، فالتبويبُ حالةٌ تُقلَّبُ في jsdom.
function setHidden(hidden: boolean) {
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
}

function showTab() {
    setHidden(false);
    document.dispatchEvent(new Event('visibilitychange'));
}

describe('startIdlePoll', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        setHidden(false);
    });

    afterEach(() => {
        vi.useRealTimers();
    });

    it('تستمرُّ الرحلاتُ ما دامَ التبويبُ ظاهرًا وتصمتُ ما دامَ مطويًّا', () => {
        const run = vi.fn();
        const stop = startIdlePoll(run, 15000);
        try {
            setHidden(true);
            vi.advanceTimersByTime(60000);
            expect(run).not.toHaveBeenCalled();

            setHidden(false);
            vi.advanceTimersByTime(45000);
            expect(run).toHaveBeenCalledTimes(3);
        } finally {
            stop();
        }
    });

    it('لا تُخرِجُ عندَ الرجوعِ رقما من قبلِ دقائقَ بل تسألُ من فورِها', () => {
        const run = vi.fn();
        const stop = startIdlePoll(run, 20000);
        try {
            setHidden(true);
            vi.advanceTimersByTime(100000);
            expect(run).not.toHaveBeenCalled();

            showTab();
            expect(run).toHaveBeenCalledTimes(1);
        } finally {
            stop();
        }
    });

    it('بعدَ الإيقافِ لا رحلةَ ولا عندَ فتحِ التبويبِ من جديدٍ', () => {
        const run = vi.fn();
        const stop = startIdlePoll(run, 10000);
        setHidden(true);
        stop();

        vi.advanceTimersByTime(60000);
        showTab();
        expect(run).not.toHaveBeenCalled();
    });
});
