import { describe, expect, it } from 'vitest';
import { rateLimitSentence } from './api';

// حدّاسُ الحِملِ يردُّ جسمَهُ الخاصَّ لا غلافَ الردودِ، فبلا ترجمةٍ تبقى كلُّ شاشةٍ
// إما صامتةً أو ترمي «Request failed with status code 429» للموظفِ فيعيدُ الضغطَ
// على الزرِّ مرةً بعد مرةٍ ولا أحدَ يقولُ لهُ كم ينتظر.
describe('rateLimitSentence', () => {
    it('يُسمّي المهلةَ حينَ تقولُها الترويسةُ', () => {
        expect(rateLimitSentence({ response: { headers: { 'Retry-After': '37' } } }))
            .toContain('انتظر 37 ثانيةً');
        // الحرفُ الكبيرُ والصغيرُ في الاسمِ سيّانِ عندَ القارئِ، فلا يُفقدُ الانتظارُ لأجلِهِ.
        expect(rateLimitSentence({ response: { headers: { 'retry-after': 12 } } }))
            .toContain('انتظر 12 ثانيةً');
    });

    it('لا يخترعُ عدداً حينَ لا تقولُ الترويسةُ شيئاً', () => {
        const sentence = rateLimitSentence({ response: { headers: {} } });
        expect(sentence).toContain('كثّرتَ الطلبات');
        expect(sentence).toContain('انتظر لحظةً');
        expect(sentence).not.toMatch(/\d/);
    });

    it('يبقى عربياً بلا نصِّ axios الإنجليزيِّ', () => {
        const sentence = rateLimitSentence(undefined);
        expect(sentence).toContain('الخادم');
        expect(sentence).not.toContain('Request failed');
    });
});
