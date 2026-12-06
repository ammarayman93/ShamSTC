import { render, screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import PageErrorBoundary from './PageErrorBoundary';

/** مَن يرمي خطأً في العرضِ — الحزمةُ الغائبةُ تفعلُ ذلكَ حينَ يرفضُ وعدُ `import()`. */
function Boom({ message }: { message: string }): ReactNode {
    throw new Error(message);
}

const STALE = 'Failed to fetch dynamically imported module: https://shamstc.tech/assets/Subscriber360-B7xq2m.js';

const reload = vi.fn();

beforeEach(() => {
    // jsdom لا ينفّذُ التنقّلَ، والعلامةُ في sessionStorage تبقى بينَ الحالاتِ إن لم تُمسح.
    sessionStorage.clear();
    reload.mockClear();
    Object.defineProperty(window, 'location', {
        configurable: true,
        value: { ...window.location, reload },
    });
    vi.spyOn(console, 'error').mockImplementation(() => {});
});

afterEach(() => {
    vi.restoreAllMocks();
});

describe('PageErrorBoundary', () => {
    it('reloads the page when a stale deploy removed the chunk it asked for', () => {
        render(
            <PageErrorBoundary>
                <Boom message={STALE} />
            </PageErrorBoundary>
        );

        expect(reload).toHaveBeenCalledTimes(1);
        expect(Number(sessionStorage.getItem('shamstc:stale-chunk-reload'))).toBeGreaterThan(0);
    });

    it('stops reloading when the same failure returns right after the refresh', () => {
        // بلا النافذةِ الزمنيّةِ تدورُ الشاشةُ بينَ تحميلٍ وفشلٍ ولا تصلُ لقراءةٍ واحدة:
        // البطاقةُ يجبُ أن تبقى مسموعةً حينَ لا يكونُ اسمُ الحزمةِ هو السبب.
        sessionStorage.setItem('shamstc:stale-chunk-reload', String(Date.now()));

        render(
            <PageErrorBoundary>
                <Boom message={STALE} />
            </PageErrorBoundary>
        );

        expect(reload).not.toHaveBeenCalled();
        expect(screen.getByText('جرى نشرُ نسخةٍ جديدةٍ من اللوحة')).toBeInTheDocument();
    });

    it('never reloads for an ordinary render error', () => {
        render(
            <PageErrorBoundary>
                <Boom message="Cannot read properties of undefined" />
            </PageErrorBoundary>
        );

        expect(reload).not.toHaveBeenCalled();
        expect(screen.getByText('تعذّر عرض هذه الصفحة')).toBeInTheDocument();
        expect(sessionStorage.getItem('shamstc:stale-chunk-reload')).toBeNull();
    });
});
