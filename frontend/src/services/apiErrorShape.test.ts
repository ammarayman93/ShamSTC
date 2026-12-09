import { describe, expect, it } from 'vitest';
import { stripRequestDetails } from './api';

// كائنُ خطأِ axios يحملُ config بكلِّ ترويساتِهِ — وفيها Authorization: Bearer …
// نصّاً. الشاشاتُ كانت تطبعُ الخطأَ كلَّهُ في console، فالتوكنُ يسكنُ سجلَّ المتصفحِ
// وصورةَ الدعمِ التي يلتقطُها الموظفُ ويرسلُها على واتساب.
describe('stripRequestDetails', () => {
    it('يبقي المسارَ ويرمي الترويساتِ', () => {
        const error: any = {
            message: 'Request failed with status code 403',
            config: { url: '/clients', method: 'get', headers: { Authorization: 'Bearer abc.def.ghi' } },
            response: { status: 403, config: {} },
        };

        stripRequestDetails(error);

        expect(error.config.url).toBe('/clients');
        expect(error.response.status).toBe(403);
        const printed = JSON.stringify(error);
        expect(printed).not.toContain('abc.def.ghi');
        expect(printed).not.toContain('Authorization');
    });

    it('لا ينكسرُ على خطأٍ بلا ردٍّ (انقطاعُ شبكة)', () => {
        const error: any = { message: 'Network Error', config: { url: '/plans', headers: {} } };
        expect(() => stripRequestDetails(error)).not.toThrow();
        expect(error.response).toBeUndefined();
        expect(error.message).toBe('Network Error');
    });

    it('يمرُّ من غيرِ كائنٍ بلا استثناء', () => {
        expect(stripRequestDetails(undefined)).toBeUndefined();
        expect(stripRequestDetails('عطل')).toBe('عطل');
    });
});
