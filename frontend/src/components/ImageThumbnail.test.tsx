import { act, render, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import ImageThumbnail from './ImageThumbnail';

const api = vi.hoisted(() => ({
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
}));

vi.mock('../services/api', () => ({ default: api }));

// jsdom لا يعرف IntersectionObserver، فالسجلُّ الوهميُّ هنا هو الذي يقول متى صار
// الصفّ أمام العين: بلا هذا بقيت صورُ العشرين صفاً تُسحب كلها عند الرسم، ودفعَ
// المفتّحُ نصف ميغابايت على اتصالٍ لا يحمل أكثر من أربعمئة كيلوبايت في الثانية.
const seen = new Map<Element, FakeObserver>();

class FakeObserver {
    callback: IntersectionObserverCallback;
    constructor(callback: IntersectionObserverCallback) {
        this.callback = callback;
    }
    observe(el: Element) { seen.set(el, this); }
    unobserve(el: Element) { seen.delete(el); }
    disconnect() { for (const [el, o] of seen) if (o === this) seen.delete(el); }
    static enter(el: Element) {
        const watcher = seen.get(el);
        if (!watcher) return;
        watcher.callback([{ isIntersecting: true } as IntersectionObserverEntry], watcher as unknown as IntersectionObserver);
    }
}

const frameOf = () => seen.keys().next().value as Element;

describe('ImageThumbnail', () => {
    beforeEach(() => {
        seen.clear();
        api.get.mockReset();
        api.get.mockResolvedValue({ data: new Blob(['jpeg-bytes'], { type: 'image/jpeg' }) });
        globalThis.IntersectionObserver = FakeObserver as unknown as typeof IntersectionObserver;
        // jsdom يعرف createObjectURL ولا يحوّل شيئاً إلى رابط: بلا هذا السلك يفشل
        // الجلبُ في الاختبار لا في المتصفح، فتُرى الصورةُ مكسورةً حيث لا كسر.
        Object.defineProperty(URL, 'createObjectURL', { configurable: true, value: () => 'blob:mock' });
        Object.defineProperty(URL, 'revokeObjectURL', { configurable: true, value: () => {} });
    });

    afterEach(() => {
        delete (globalThis as any).IntersectionObserver;
    });

    it('waits for the row to reach the viewport before asking for the bytes', async () => {
        render(<ImageThumbnail id={101} />);
        await act(async () => { await Promise.resolve(); });
        expect(api.get).not.toHaveBeenCalled();
        expect(seen.size).toBe(1);

        await act(async () => { FakeObserver.enter(frameOf()); });
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/materials/101/image', { responseType: 'blob' }));
    });

    it('loads at once when the browser has no viewport watcher', async () => {
        delete (globalThis as any).IntersectionObserver;
        render(<ImageThumbnail id={202} />);
        await waitFor(() => expect(api.get).toHaveBeenCalledWith('/materials/202/image', { responseType: 'blob' }));
    });

    it('asks the server once for two thumbnails of the same material', async () => {
        render(<><ImageThumbnail id={303} /><ImageThumbnail id={303} /></>);
        const rows = [...seen.keys()];
        for (const el of rows) await act(async () => { FakeObserver.enter(el); });
        await waitFor(() => expect(api.get).toHaveBeenCalledTimes(1));
        expect(api.get).toHaveBeenCalledWith('/materials/303/image', { responseType: 'blob' });
    });

    it('never requests a row the list marked as having no image', async () => {
        render(<ImageThumbnail id={404} hasImage={false} />);
        await act(async () => { await Promise.resolve(); });
        expect(api.get).not.toHaveBeenCalled();
    });
});
