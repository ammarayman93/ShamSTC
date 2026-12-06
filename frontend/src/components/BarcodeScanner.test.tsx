import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import BarcodeScanner from './BarcodeScanner';

// الكاميراُ في jsdom ليست كاميرا: الوسيطُ مُزيَّفٌ والسؤالُ الوحيدُ هنا هو «هل
// وصلَتِ الصورةُ إلى عنصرِ العرضِ؟» — لأنَّ العنصرَ كانَ يُركَّبُ بعدَ الطلبِ لا
// قبلَهُ، فتبقى الكاميراُ مفتوحةً في النظامِ ولا إطارَ يصلُ إلى القارئِ إطلاقاً.
const stream = { getTracks: () => [{ stop: vi.fn(), readyState: 'live' }], getVideoTracks: () => [] } as unknown as MediaStream;

function stubMediaDevices(available: boolean) {
    Object.defineProperty(navigator, 'mediaDevices', {
        configurable: true,
        value: available ? { getUserMedia: vi.fn().mockResolvedValue(stream) } : undefined,
    });
}

describe('BarcodeScanner', () => {
    beforeEach(() => {
        HTMLMediaElement.prototype.play = () => Promise.resolve();
        // محرّكٌ سريعٌ مُزيَّفٌ يمنعُ استيرادَ ZXing ويُبقي السؤالَ في التوصيلِ وحدَهُ.
        (window as unknown as { BarcodeDetector?: unknown }).BarcodeDetector = class {
            detect() { return Promise.resolve([]); }
        };
    });

    afterEach(() => {
        vi.restoreAllMocks();
        delete (window as unknown as { BarcodeDetector?: unknown }).BarcodeDetector;
    });

    it('binds the camera stream to the video element the moment it opens', async () => {
        stubMediaDevices(true);
        const getUserMedia = (navigator.mediaDevices.getUserMedia as ReturnType<typeof vi.fn>);
        render(<BarcodeScanner open onClose={vi.fn()} onDetected={vi.fn()} />);

        await waitFor(() => expect(getUserMedia).toHaveBeenCalled());
        // النافذةُ تُصطبغُ في جسمِ الصفحةِ لا في وعاءِ الاختبارِ، فالسؤالُ عن الفيديوِ
        // بالسؤالِ عن المستندِ كلِّهِ.
        const video = document.querySelector('video') as HTMLVideoElement;
        await waitFor(() => expect(video.srcObject).toBe(stream));
        expect(video).toHaveAttribute('autoplay');
    });

    it('offers the photo door instead of spinning on a black frame when http blocks the camera', async () => {
        stubMediaDevices(false);
        render(<BarcodeScanner open onClose={vi.fn()} onDetected={vi.fn()} />);

        // العبارةُ تختلفُ بينَ «لا كاميرا» و«العنوانُ غيرُ آمنٍ»، وبابُ الصورةِ واحدٌ:
        // لا دورَ على شاشةٍ سوداءَ حينَ لا وسيلةَ للقارئِ الحيِّ.
        expect(await screen.findByText(/وارفع صورتَها بالأسفل|وارفع صورتها بالأسفل/)).toBeInTheDocument();
        expect(screen.getByRole('button', { name: /التقاط صورة/ })).toBeEnabled();
    });

    // لا دورَ على شاشةٍ سوداءَ: الوسيطُ فُتحَ لكن لم يُسلِّمْ المتصفحُ إطاراً قطّ،
    // فبعدَ خمسةِ ثوانٍ يُغلَقُ الخطُّ ويُفتَحُ البابُ الذي يعملُ دائماً.
    it('gives up on a stream that never delivers a frame instead of reading silence', async () => {
        vi.useFakeTimers();
        try {
            stubMediaDevices(true);
            render(<BarcodeScanner open onClose={vi.fn()} onDetected={vi.fn()} />);
            await act(async () => { await vi.advanceTimersByTimeAsync(6000); });

            expect(screen.getByText(/لم تصلْ منها صورةٌ/)).toBeInTheDocument();
            expect(screen.getByRole('button', { name: /التقاط صورة/ })).toBeEnabled();
        } finally {
            vi.useRealTimers();
        }
    });

    it('releases the camera when the dialog closes', async () => {
        stubMediaDevices(true);
        const stop = vi.fn();
        (stream as unknown as { getTracks: () => { stop: () => void }[] }).getTracks = () => [{ stop }];
        const { unmount } = render(<BarcodeScanner open onClose={vi.fn()} onDetected={vi.fn()} />);

        await waitFor(() => expect((navigator.mediaDevices.getUserMedia as ReturnType<typeof vi.fn>)).toHaveBeenCalled());
        unmount();
        expect(stop).toHaveBeenCalled();
    });
});
