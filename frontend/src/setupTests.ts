import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';

afterEach(() => cleanup());

// jsdom لا يعرفُ ResizeObserver وفيها recharts يقيسُ الوعاءَ عندَ التركيبِ: بلا هذا
// تسقطُ كلُّ شاشةٍ فيها منحنى كاستثناءٍ غيرِ مفهومٍ لا كفشلٍ في الاختبارِ.
class ResizeObserverStub {
    observe() {}
    unobserve() {}
    disconnect() {}
}
globalThis.ResizeObserver ??= ResizeObserverStub as unknown as typeof ResizeObserver;

// jsdom لا يقرأُ نصَّ الـ Blob ومتصفّحاتُ الهدفِ تقرأُهُ منذَ سنواتٍ: بلا هذا يمشي
// الاختبارُ في فرعِ «لم نستطع» ولا في فرعِ «رسالةُ الخادمِ العربيةُ المدفونةُ في الجسمِ».
if (typeof Blob !== 'undefined' && typeof Blob.prototype.text !== 'function') {
    Object.defineProperty(Blob.prototype, 'text', {
        configurable: true,
        writable: true,
        value: function text(this: Blob) {
            return new Promise<string>((resolve, reject) => {
                const reader = new FileReader();
                reader.onload = () => resolve(String(reader.result));
                reader.onerror = () => reject(reader.error);
                reader.readAsText(this);
            });
        },
    });
}
