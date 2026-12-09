import { describe, expect, it, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { localDay, localDayOffset } from './localDate';
import { useDebouncedValue } from './debounce';

// «اليومُ» في لوحةٍ سوريةٍ لا تُحدَّدُ بغرينتش: بينَ نصفِ الليلِ والثالثةِ فجراً
// يكونُ toISOString().slice(0,10) هو الأمسَ، فتُغلَقُ شاشةٌ على تاريخٍ خاطئٍ
// ويرفضُ حقلُ الموعدِ قيمتَهُ لأنَّ حدَّهُ الأدنى سبقَها.
describe('localDay', () => {
    it('يقرأُ التقويمَ المحليَّ لا ساعةَ غرينتش', () => {
        // 00:20 بعدَ منتصفِ الليلِ محليّاً: في أيِّ منطقةٍ زمنيةٍ يجبُ أن يبقى «اليومَ»،
        // بينما غرينتشُ ترى الساعاتِ الأولى من يومِ دمشقَ أمسَها.
        const afterMidnight = new Date(2026, 11, 9, 0, 20, 0);
        expect(localDay(afterMidnight)).toBe('2026-12-09');
    });

    it('يُصفِّرُ الشهرَ واليومَ كما يتوقّعُها input[type=date]', () => {
        expect(localDay(new Date(2026, 0, 5))).toBe('2026-01-05');
    });

    it('يعودُ أسبوعاً بلا أن يَنقُصَ يومٌ من نصفِ الليلِ', () => {
        expect(localDayOffset(-7, new Date(2026, 11, 9))).toBe('2026-12-02');
        expect(localDayOffset(-7, new Date(2026, 0, 3))).toBe('2025-12-27');
    });
});

// كلُّ حرفٍ في مربّعِ البحثِ كان رحلةً إلى الخادمِ — والردودُ تتسابقُ، فتظهرُ
// نتيجةُ أولِ كلمتينِ لمن يقرأُ الثالثة.
describe('useDebouncedValue', () => {
    it('ينتظرُ سكونَ الكاتبِ قبلَ أن يُسلِّمَ القيمة', () => {
        vi.useFakeTimers();
        const { result, rerender } = renderHook(
            ({ v }: { v: string }) => useDebouncedValue(v, 300),
            { initialProps: { v: 'أ' } },
        );

        rerender({ v: 'أم' });
        rerender({ v: 'أمارة' });
        expect(result.current).toBe('أ');

        act(() => { vi.advanceTimersByTime(300); });
        expect(result.current).toBe('أمارة');
        vi.useRealTimers();
    });

    it('يسلِّمُ القيمةَ الأخيرةَ لا وسطَ الكتابةِ ولا نسخةً قديمة', () => {
        vi.useFakeTimers();
        const { result, rerender } = renderHook(
            ({ v }: { v: string }) => useDebouncedValue(v, 200),
            { initialProps: { v: 'x' } },
        );
        rerender({ v: 'xy' });
        act(() => { vi.advanceTimersByTime(120); });
        rerender({ v: 'xyz' });
        act(() => { vi.advanceTimersByTime(200); });
        expect(result.current).toBe('xyz');
        vi.useRealTimers();
    });
});
