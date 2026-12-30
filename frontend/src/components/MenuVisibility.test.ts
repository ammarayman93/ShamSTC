import { describe, expect, it, vi } from 'vitest';
import { menuEntryVisible } from './Layout';

/**
 * قرارُ الظهورِ دالةٌ مُصدَّرةٌ تُختبَرُ وحدَها، لأنَّ القائمةَ كلَّها تُرسمُ منها:
 * شاشةٌ تختفي لسببٍ في ترتيبِ الشروطِ تُرى بالمتصفحِ بعدَ أسبوعٍ لا بعدَ ثانيةٍ.
 * الصفوفُ ليستْ عدّاً للشروطِ، بل العقدُ التي كُسِرَت مرةً في موجاتِ الصلاحياتِ.
 */
describe('menuEntryVisible — قرارُ ظهورِ مدخلِ القائمةِ', () => {
    it('لا يفتحُ «مقصورٌ على الإدارةِ» باباً لغيرِ الإدارةِ، ولو خلا من المتطلباتِ', () => {
        // الترتيبُ مقصودٌ: لو سُئلتِ القائمةُ الفارغةُ أولَ لكانتِ الشاشةُ الإداريةُ
        // بلا متطلباتٍ مفتوحةً لكلِّ موظفٍ — وهذِهِ هي الحيلةُ التي يخيفُ بها التصديعُ.
        expect(menuEntryVisible(undefined, true, false, () => true)).toBe(false);
        expect(menuEntryVisible([], true, false, () => true)).toBe(false);
    });

    it('يفتحُ «مقصورٌ على الإدارةِ» للإدارةِ بلا سؤالِ الصلاحياتِ', () => {
        const hasAny = vi.fn(() => false);
        expect(menuEntryVisible(['users.manage'], true, true, hasAny)).toBe(true);
        expect(hasAny).not.toHaveBeenCalled();
    });

    it('يُري الجميعَ المسجّلين مدخلًا بلا متطلباتٍ', () => {
        expect(menuEntryVisible(undefined, false, false, () => false)).toBe(true);
        expect(menuEntryVisible([], undefined, false, () => false)).toBe(true);
    });

    it('يتجاوزُ فحصَ الرموزِ للإدارةِ: لا تُمنحُ إدارةٌ شيئًا لتظهرَ', () => {
        const hasAny = vi.fn(() => false);
        expect(menuEntryVisible(['clients.view'], undefined, true, hasAny)).toBe(true);
        expect(hasAny).not.toHaveBeenCalled();
    });

    it('يسألُ «hasAny» بكلِّ رموزِ البوابةِ، لا بأولِها', () => {
        // البوّابةُ قائمةُ «أو» لا «و»: من يملكُ أحدَ الرمزَينِ يقرأُ الشاشةَ ببابٍ لكلِّ رمزٍ.
        const hasAny = vi.fn(() => false);
        expect(menuEntryVisible(['mikrotik.view', 'mikrotik.manage'], undefined, false, hasAny)).toBe(false);
        expect(hasAny).toHaveBeenCalledWith('mikrotik.view', 'mikrotik.manage');

        expect(menuEntryVisible(['mikrotik.view', 'mikrotik.manage'], undefined, false,
            (...codes: string[]) => codes.includes('mikrotik.manage'))).toBe(true);
    });

    it('لا يخترعُ حقًّا عندَ غيابِ الرمزِ: بوّابةٌ برمزٍ لا يملِكُهُ قالبٌ مغلقةٌ دونَ الإدارةِ', () => {
        // هذا صفُّ «ledger.import» و«clients.import» بعدَ م٨: الاستيرادُ كانَ «Admin» نصّاً،
        // والقالبُ لا يملِكُ الرمزَ، فالشاشةُ تغيبُ عن الجميعِ — والبابُ كذلكَ مغلقٌ.
        const grants = new Set<string>();
        const hasAny = (...codes: string[]) => codes.some((c) => grants.has(c));
        expect(menuEntryVisible(['ledger.import'], undefined, false, hasAny)).toBe(false);

        grants.add('ledger.import');
        expect(menuEntryVisible(['ledger.import'], undefined, false, hasAny)).toBe(true);
    });
});
