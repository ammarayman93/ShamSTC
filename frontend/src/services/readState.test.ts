import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { createElement } from 'react';
import { act, render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { clearUnreadLists, getUnreadLists, noteRead, noteUnread, unreadListsText, useUnreadLists } from './readState';

// قائمةٌ مساندةٌ لم تصلْ تُرى في الشاشةِ قائمةً فارغةً، والفارغُ عند الموظفِ حكمٌ على
// البياناتِ لا على الرحلةِ: فيُضيفُ صندوقاً ثانياً أو يحوّلُ طلباً بلا صندوقٍ.
// الحواجزُ هنا اثنينِ: المخزنُ يسمّي ما لم يُقرَأْ، والشيفرةُ لا تُفرغُ قائمةً بصمتٍ.

/** الشيفرةُ بلا تعليقاتَ ولا نصوصٍ: التعليقُ «@» كي يبقى الجسمُ غيرَ فارغٍ، والنصُّ مسافاتٌ. */
function codeOnly(source: string): string {
    let out = '';
    let i = 0;
    while (i < source.length) {
        const c = source[i];
        const next = source[i + 1];
        if (c === '/' && next === '/') {
            while (i < source.length && source[i] !== '\n') i++;
            out += '@';
            continue;
        }
        if (c === '/' && next === '*') {
            i += 2;
            out += '@';
            while (i < source.length && !(source[i] === '*' && source[i + 1] === '/')) {
                if (source[i] === '\n') out += '\n';
                i++;
            }
            i += 2;
            continue;
        }
        if (c === '"' || c === "'" || c === '`') {
            const quote = c;
            i++;
            while (i < source.length) {
                if (source[i] === '\\') { i += 2; continue; }
                if (source[i] === quote) { i++; break; }
                out += source[i] === '\n' ? '\n' : ' ';
                i++;
            }
            continue;
        }
        out += c;
        i++;
    }
    return out;
}

function sourcesIn(...dirs: string[]): string[] {
    const root = resolve(process.cwd(), 'src');
    const found: string[] = [];
    const walk = (dir: string) => {
        for (const entry of readdirSync(dir)) {
            const full = join(dir, entry);
            if (statSync(full).isDirectory()) { walk(full); continue; }
            if (!/\.(ts|tsx)$/.test(entry) || /\.test\.(ts|tsx)$/.test(entry)) continue;
            // المخزنُ نفسُهُ ليس شاهداً: شرحُهُ للنمطِ في تعليقِهِ لا يُعدُّ خرقاً.
            if (entry === 'readState.ts') continue;
            found.push(full);
        }
    };
    dirs.forEach((d) => walk(join(root, d)));
    return found;
}

describe('readState', () => {
    beforeEach(() => { clearUnreadLists(); });

    it('يسمّي القائمةَ التي لم تصلْ مرةً واحدةً وإن تكرّرَ فشلُها', () => {
        noteUnread('الصناديق', new Error('503'));
        noteUnread('الصناديق', new Error('503'));
        expect(getUnreadLists()).toEqual(['الصناديق']);
    });

    it('القراءةُ الناجحةُ تُسقطُ التسميةَ، فلا يبقى تحذيرٌ بعدَ أن وصلتْ بياناتٌ', () => {
        noteUnread('الفروع');
        noteRead('الفروع');
        expect(getUnreadLists()).toEqual([]);
    });

    it('لا يُغيّرُ مرجعَ الحالةِ حين لا شيءَ تغيّرَ، وإلا أعادَ الخطَّافُ الرسمَ بلا سببٍ', () => {
        const before = getUnreadLists();
        noteRead('لم تُسمَّ يوماً');
        expect(getUnreadLists()).toBe(before);
        noteUnread('');
        expect(getUnreadLists()).toBe(before);
    });

    it('لا يسمّي الرفضَ بسبب الدور عطباً: 403 جوابٌ معروفٌ والشاشةُ تشرحُ دورَها', () => {
        noteUnread('الصناديق', { response: { status: 403 } });
        expect(getUnreadLists()).toEqual([]);
        noteUnread('الصناديق', { response: { status: 500 } });
        expect(getUnreadLists()).toEqual(['الصناديق']);
    });

    it('يفصلُ الأسماءَ العربيةَ بالواوِ فلا يبدو العطلُ سطراً واحداً', () => {
        expect(unreadListsText(['الصناديق'])).toBe('الصناديق');
        expect(unreadListsText(['الصناديق', 'الفروع'])).toBe('الصناديق والفروع');
        expect(unreadListsText(['الصناديق', 'الفروع', 'الأبراج'])).toBe('الصناديق، الفروع والأبراج');
    });

    it('يُبلِغُ الخطَّافُ الشاشةَ عندَ التسميةِ والإسقاطِ، فلا يتجمّدُ التحذيرُ', () => {
        const Banner = () => createElement('div', { 'data-testid': 'banner' }, useUnreadLists().join('، '));
        render(createElement(Banner));
        expect(screen.getByTestId('banner').textContent).toBe('');
        act(() => { noteUnread('الصناديق'); });
        expect(screen.getByTestId('banner').textContent).toBe('الصناديق');
        act(() => { noteRead('الصناديق'); });
        expect(screen.getByTestId('banner').textContent).toBe('');
    });

    it('حاجزٌ: لا يُفرَّغُ منتقًى في الواجهةِ بلا تسميةٍ، فالفراغُ قرارٌ لا انتظارٌ', () => {
        const silent = /catch\s*\(\s*\(\s*\)\s*=>\s*(?:set[A-Za-z0-9_]+\s*\(|\{\s*\})/;
        const offenders: string[] = [];
        for (const file of sourcesIn('pages', 'components', 'services')) {
            const code = codeOnly(readFileSync(file, 'utf8'));
            code.split('\n').forEach((line, index) => {
                if (silent.test(line)) offenders.push(`${file.replace(/\\/g, '/')}:${index + 1}`);
            });
        }
        expect(offenders, `قوائمُ تُفرَّغُ بلا تسميةٍ: ${offenders.join('، ')}`).toEqual([]);
    });

    it('التحذيرُ يُعرَضُ في الهيكلِ لا في كلِّ صفحةٍ على حدةٍ', () => {
        const layout = readFileSync(resolve(process.cwd(), 'src/components/Layout.tsx'), 'utf8');
        expect(layout).toContain('useUnreadLists(');
        expect(layout).toContain('لم تصلْ قوائم مساندة');
    });
});
