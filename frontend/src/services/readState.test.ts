import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { createElement } from 'react';
import { act, render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import * as ts from 'typescript';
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

/** أجسامُ كتلِ catch بصيغتِها الأمريةِ، مع سطرِ بدايتِها ليقالَ أينَ الخرقُ. */
function catchBlocks(code: string): { line: number; body: string }[] {
    const blocks: { line: number; body: string }[] = [];
    const re = /\bcatch\b[^\n{]*\{/g;
    let m: RegExpExecArray | null;
    while ((m = re.exec(code))) {
        let depth = 1;
        let i = m.index + m[0].length;
        const start = i;
        while (i < code.length && depth > 0) {
            if (code[i] === '{') depth++;
            else if (code[i] === '}') depth--;
            i++;
        }
        blocks.push({ line: code.slice(0, m.index).split('\n').length, body: code.slice(start, i - 1) });
        re.lastIndex = i;
    }
    return blocks;
}

/** جسمُ الكتلةِ التي تبدأُ من '{' معطًى، بامتلاءِ الأقواسِ. */
function braceBody(code: string, open: number): string {
    if (open < 0) return '';
    let depth = 0;
    for (let i = open; i < code.length; i++) {
        if (code[i] === '{') depth++;
        else if (code[i] === '}') {
            depth--;
            if (depth === 0) return code.slice(open, i + 1);
        }
    }
    return code.slice(open);
}

function silentCatchLines(source: string): number[] {
    return catchBlocks(codeOnly(source)).filter(({ body }) => {
        if (/\b(?:noteUnread|set[A-Za-z0-9_]*Error)\s*\(/.test(body)) return false;
        if (/^[@\s]*$/.test(body)) return false;
        return /\bset[A-Za-z0-9_]+\s*\(\s*\[\s*\]/.test(body);
    }).map(({ line }) => line);
}

type WrapperFunction = ts.ArrowFunction | ts.FunctionExpression;

function awaitsBeforeCallback(wrapper: WrapperFunction, requestIndex: number, callbackIndex: number, checker: ts.TypeChecker): boolean {
    if (!wrapper.modifiers?.some(m => m.kind === ts.SyntaxKind.AsyncKeyword) || !ts.isBlock(wrapper.body)) return false;
    if (wrapper.parameters.some(p => !ts.isIdentifier(p.name) || p.initializer || p.dotDotDotToken)) return false;
    const parameterCall = (index: number): ts.CallExpression | undefined => {
        const parameter = wrapper.parameters[index];
        if (!parameter) return;
        const symbol = checker.getSymbolAtLocation(parameter.name);
        if (!symbol) return;
        const references: ts.Identifier[] = [];
        const visit = (node: ts.Node) => {
            if (ts.isIdentifier(node) && checker.getSymbolAtLocation(node) === symbol) references.push(node);
            ts.forEachChild(node, visit);
        };
        visit(wrapper.body);
        if (references.length !== 1) return;
        const reference = references[0];
        return ts.isCallExpression(reference.parent) && reference.parent.expression === reference ? reference.parent : undefined;
    };
    const request = parameterCall(requestIndex);
    const callback = parameterCall(callbackIndex);
    if (!request || request.arguments.length || !callback || !ts.isAwaitExpression(request.parent)) return false;
    const awaited = request.parent;
    let requestStatement: ts.Node = awaited.parent;
    if (ts.isVariableDeclaration(requestStatement) && requestStatement.initializer === awaited) {
        const list = requestStatement.parent;
        if (!ts.isVariableDeclarationList(list) || !(list.flags & ts.NodeFlags.Const) || list.declarations.length !== 1) return false;
        requestStatement = list.parent;
        if (!ts.isVariableStatement(requestStatement)) return false;
    } else if (!ts.isExpressionStatement(requestStatement)) return false;
    const callbackStatement = callback.parent;
    if (!ts.isExpressionStatement(callbackStatement)) return false;
    let block = requestStatement.parent;
    if (block !== callbackStatement.parent || !ts.isBlock(block) || requestStatement.end > callbackStatement.getStart()) return false;
    while (block !== wrapper.body) {
        const parent = block.parent;
        if (ts.isTryStatement(parent) && parent.tryBlock === block) block = parent.parent;
        else if (ts.isBlock(parent)) block = parent;
        else return false;
        if (!ts.isBlock(block)) return false;
    }
    return true;
}

function isWriteCall(node: ts.Node): node is ts.CallExpression {
    return ts.isCallExpression(node) && ts.isPropertyAccessExpression(node.expression)
        && ts.isIdentifier(node.expression.expression) && node.expression.expression.text === 'api'
        && /^(post|put|delete|patch)$/.test(node.expression.name.text);
}

function writeCalls(node: ts.Node): ts.CallExpression[] {
    const calls: ts.CallExpression[] = [];
    const visit = (child: ts.Node) => {
        if (isWriteCall(child)) calls.push(child);
        ts.forEachChild(child, visit);
    };
    visit(node);
    return calls;
}

function returnedWrites(expression: ts.Expression): ts.CallExpression[] {
    if (ts.isParenthesizedExpression(expression) || ts.isAwaitExpression(expression)) return returnedWrites(expression.expression);
    if (ts.isConditionalExpression(expression)) {
        const whenTrue = returnedWrites(expression.whenTrue);
        const whenFalse = returnedWrites(expression.whenFalse);
        return whenTrue.length && whenFalse.length ? [...whenTrue, ...whenFalse] : [];
    }
    return isWriteCall(expression) ? [expression] : [];
}

function awaitedCallbackRanges(source: string): { request: [number, number]; callback: [number, number] }[] {
    const name = 'مصدر.tsx';
    const file = ts.createSourceFile(name, source, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
    const host: ts.CompilerHost = {
        getSourceFile: path => path === name ? file : undefined,
        getDefaultLibFileName: () => '',
        writeFile: () => {},
        getCurrentDirectory: () => '',
        getCanonicalFileName: path => path,
        useCaseSensitiveFileNames: () => true,
        getNewLine: () => '\n',
        fileExists: path => path === name,
        readFile: path => path === name ? source : undefined,
    };
    const program = ts.createProgram([name], { noLib: true, noResolve: true, jsx: ts.JsxEmit.Preserve }, host);
    if (program.getSyntacticDiagnostics(file).length) return [];
    const checker = program.getTypeChecker();
    const ranges: { request: [number, number]; callback: [number, number] }[] = [];
    const span = (node: ts.Node): [number, number] => [
        codeOnly(source.slice(0, node.getStart(file))).length,
        codeOnly(source.slice(0, node.end)).length,
    ];
    const inlineFunction = (node: ts.Node): node is WrapperFunction => ts.isArrowFunction(node) || ts.isFunctionExpression(node);
    const visit = (node: ts.Node) => {
        if (ts.isCallExpression(node) && ts.isIdentifier(node.expression)) {
            const declaration = checker.getSymbolAtLocation(node.expression)?.valueDeclaration;
            if (declaration && ts.isVariableDeclaration(declaration) && declaration.initializer
                && ts.isVariableDeclarationList(declaration.parent) && declaration.parent.flags & ts.NodeFlags.Const
                && inlineFunction(declaration.initializer)) {
                const wrapper = declaration.initializer;
                node.arguments.forEach((request, requestIndex) => {
                    if (!inlineFunction(request)) return;
                    const result = ts.isBlock(request.body)
                        ? request.body.statements.length === 1 && ts.isReturnStatement(request.body.statements[0])
                            ? request.body.statements[0].expression : undefined
                        : request.body;
                    const returned = result ? returnedWrites(result) : [];
                    if (!returned.length || writeCalls(request.body).some(call => !returned.includes(call))) return;
                    node.arguments.forEach((callback, callbackIndex) => {
                        if (callbackIndex === requestIndex || !inlineFunction(callback) || writeCalls(callback.body).length) return;
                        if (awaitsBeforeCallback(wrapper, requestIndex, callbackIndex, checker)) {
                            ranges.push({ request: span(request), callback: span(callback) });
                        }
                    });
                });
            }
        }
        ts.forEachChild(node, visit);
    };
    visit(file);
    return ranges;
}

function prematureSuccessLines(source: string): number[] {
    const code = codeOnly(source);
    const emits = /\b(?:flash|setToast|setMessage|setSuccess|setDone|notify)\s*\(/g;
    const writes = /\bapi\.(post|put|delete|patch)\s*\(/g;
    const candidates: { at: number; index: number; line: number }[] = [];
    for (const m of code.matchAll(emits)) {
        const window = code.slice(Math.max(0, m.index - 500), m.index);
        const found = [...window.matchAll(writes)];
        if (!found.length) continue;
        const at = Math.max(0, m.index - 500) + found[found.length - 1].index;
        const head = code.slice(Math.max(0, at - 60), at);
        if (/await[^;{}]{0,30}$/.test(head)) continue;
        if (/\.then\s*\(/.test(code.slice(at, m.index))) continue;
        candidates.push({ at, index: m.index, line: code.slice(0, m.index).split('\n').length });
    }
    if (!candidates.length) return [];
    const awaited = awaitedCallbackRanges(source);
    return candidates.filter(({ at, index }) => !awaited.some(({ request, callback }) =>
        at >= request[0] && at < request[1] && index >= callback[0] && index < callback[1],
    )).map(({ line }) => line);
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

    it('حاجزٌ: صيغةُ الأمرِ catch {} لا تُفلتُ مما أفلتَتْهُ صيغةُ الخطِّ', () => {
        // try/catch Statementُ كانَ يسمّرُ ما تسمّيه السلسلةُ: `catch { setRows([]) }`
        // لا يقعونِ تحتَ خطِّ الـ .catch، فبقيَ الفراغُ بلا اسمٍ في عشرينَ شاشةً.
        // الشاشةُ التي تقولُ «فشلَ التحميلُ» بنفسِها مُعفًى: المطلوبُ ألا يسكتَ فراغٌ.
        const offenders: string[] = [];
        for (const file of sourcesIn('pages', 'components', 'services')) {
            for (const line of silentCatchLines(readFileSync(file, 'utf8'))) {
                offenders.push(`${file.replace(/\\/g, '/')}:${line}`);
            }
        }
        expect(offenders, `قوائمُ تُفرَّغُ بلا تسميةٍ في صيغةِ الأمرِ: ${offenders.join('، ')}`).toEqual([]);
    });

    it('يرفض تفريغ القائمة الصامت ويقبل التفريغ المصحوب بخطأ مسمى', () => {
        expect(silentCatchLines('try {} catch { setRows([]); }')).toEqual([1]);
        expect(silentCatchLines('try {} catch { setRows([]); resetMetaError(); }')).toEqual([1]);
        expect(silentCatchLines('try {} catch { setRows([]); setErrorRows([]); }')).toEqual([1]);
        for (const setter of ['setError', 'setMetaError', 'setInventoryError']) {
            expect(silentCatchLines(`try {} catch (error) { setRows([]); ${setter}('تعذّر التحميل'); }`)).toEqual([]);
            expect(silentCatchLines(`load().catch(() => { setRows([]); ${setter}('تعذّر التحميل'); });`)).toEqual([]);
        }
        expect(silentCatchLines("try {} catch { setRows([]); noteUnread('القائمة'); }")).toEqual([]);
    });

    it('التحذيرُ يُعرَضُ في الهيكلِ لا في كلِّ صفحةٍ على حدةٍ', () => {
        const layout = readFileSync(resolve(process.cwd(), 'src/components/Layout.tsx'), 'utf8');
        expect(layout).toContain('useUnreadLists(');
        expect(layout).toContain('لم تصلْ قوائم مساندة');
    });

    it('حاجزٌ: فشلُ «تعليمِ الإشعاراتِ مقروءةً» له مكانٌ يُرى فيهِ', () => {
        // القائمةُ تُعلَّمُ في الجهازِ فورَ النقرِ، فالسقوطُ في السجلِّ لا يُرى إلا إنْ
        // كُتِبَ: وإلا كانَ الصمتُ إخباراً كاذباً بأنَّ الخبرَ طُويَ من كلِّ مكانٍ.
        const layout = readFileSync(resolve(process.cwd(), 'src/components/Layout.tsx'), 'utf8');
        expect(layout).toMatch(/setAlertMarkFail\(markReadFailure\(e\)\)/);
        expect(layout).toContain('<Snackbar');
        expect(layout).toContain('alertMarkFail');
    });

    it('حاجزٌ: فشلُ الحفظِ داخلَ الحوارِ يُعرَضُ داخلَ الحوارِ لا خلفَ ستارتِهِ', () => {
        // الـ Dialog بوابةٌ فوقَ الصفحةِ (z-index 1300): تبقى تنبيهاتُ أعلى الصفحةِ
        // خلفَ الستارةِ، فينقرُ الموظفُ «حفظ» على الجهازِ الحراريِّ فلا يرى أنَّ البيعَ
        // لم يُسجَّلْ ولا أنَّ الاسمَ مطلوبٌ. Snackbar وحدَهُ يُرى فوقَ الحوارِ (1400).
        const offenders: string[] = [];
        for (const file of sourcesIn('pages', 'components')) {
            const src = readFileSync(file, 'utf8');
            const spans: string[] = [];
            let from = 0;
            for (;;) {
                const open = src.indexOf('<Dialog', from);
                if (open < 0) break;
                const close = src.indexOf('</Dialog', open);
                if (close < 0) break;
                spans.push(src.slice(open, close));
                from = close + 5;
            }
            if (!spans.length) continue;
            const dialog = spans.join('\n');
            if (/severity="error"|<InlineError/.test(dialog) || /<Snackbar/.test(src)) continue;
            const names = new Set<string>();
            for (const m of dialog.matchAll(/\b((?:handle|save|submit|apply|do)[A-Z]\w*)\b/g)) names.add(m[1]);
            const writesFailure = [...names].some((name) => {
                const at = src.search(new RegExp(`\\b(?:const|function)\\s+${name}\\b`));
                if (at < 0) return false;
                const body = braceBody(src, src.indexOf('{', at));
                if (/\bapi\.(post|put|delete)\s*\(/.test(body)) return true;
                return [...body.matchAll(/\bset[A-Za-z0-9_]*Error\w*\s*\(\s*([^)]{0,120}?)\s*\)/g)]
                    .some((m) => m[1].replace(/["'`\s+]/g, '') !== '');
            });
            if (writesFailure) offenders.push(file.replace(/\\/g, '/'));
        }
        expect(offenders, `حواراتٌ تُخفي فشلَ الحفظِ خلفَ ستارتِها: ${offenders.join('، ')}`).toEqual([]);
    });

    it('حاجزٌ: لا كتابةَ تُرمى في الفراغِ', () => {
        // القراءةُ الساقطةُ تُرى «لا وجودَ» (#234)، والكتابةُ الساقطةُ أسوأُ: الموظفُ
        // يرى فعلَهُ نافذاً وهو لم ينفذْ — تعليمُ إشعارٍ مقروءٍ يبقى في الجهازِ وحدَهُ،
        // فيعودُ الإشعارُ من الحاسوبِ الآخرِ بلا سببٍ يسمّيهِ أحدٌ.
        const offenders: string[] = [];
        for (const file of sourcesIn('pages', 'components', 'services')) {
            const raw = readFileSync(file, 'utf8');
            const code = codeOnly(raw);
            const rel = file.replace(/\\/g, '/');
            for (const m of code.matchAll(/\.catch\s*\(/g)) {
                const before = code.slice(Math.max(0, m.index - 300), m.index);
                if (!/\bapi\.(post|put|delete|patch)\s*\(/.test(before)) continue;
                if (!/^(?:\(\)|\([^)]*\)|[\w$]+)?\s*(?:=>)?\s*(?:undefined|\(\s*\)|\{\s*[@\s]*\})/.test(code.slice(m.index + 6, m.index + 60))) continue;
                offenders.push(`${rel}:${code.slice(0, m.index).split('\n').length} سلسلةٌ ترمي فشلَ الكتابةِ`);
            }
            for (const m of code.matchAll(/\btry\s*\{/g)) {
                const open = code.indexOf('{', m.index);
                const body = braceBody(code, open);
                if (!/\bapi\.(post|put|delete|patch)\s*\(/.test(body)) continue;
                const after = code.slice(open + body.length);
                const cm = after.match(/^\s*catch\s*(?:\([^)]*\))?\s*\{/);
                if (!cm) continue;
                const catchBody = braceBody(after, after.indexOf('{', cm.index));
                if (/^[\s@]*$/.test(catchBody)) offenders.push(`${rel}:${code.slice(0, m.index).split('\n').length} حفظٌ في try بلا كلمةٍ في catch`);
            }
        }
        expect(offenders, `كتاباتٌ تُخطئُ صامتةً: ${offenders.join('، ')}`).toEqual([]);
    });

    it('يقبل بشارة دالة الرد عندما ينتظر الغلاف الطلب المزوّد قبل استدعائها', () => {
        const source = `
            const finish = async (
                send: () => Promise<{ data: unknown }>,
                fallback: string,
                accept: (body: unknown) => void,
            ) => {
                if (!allowed) return;
                try {
                    const response = await send();
                    accept(checked(response.data));
                    await refresh();
                } catch (error) { setError(fallback); }
            };
            finish(() => api.post('/طلب'), 'تعذّر الحفظ', body => {
                setSuccess('تم الحفظ');
            });
            finish(() => editing ? api.put('/طلب') : api.post('/طلب'), 'تعذّر الحفظ',
                body => setToast('تم الحفظ'));
        `;
        expect(prematureSuccessLines(source)).toEqual([]);
    });

    it('يرفض بشارة الرد المبكر أو انتظار طلب آخر أو انتظاراً لا يشمل كل مسارات الرد', () => {
        for (const body of [
            'accept(); const response = await send();',
            'const response = send(); accept(response);',
            'await other(); accept(); send();',
            'if (allowed) await send(); accept();',
            'try { await send(); } catch {} accept();',
            'const later = async () => { await send(); }; accept();',
            'accept(); const response = await send(); accept(response);',
        ]) {
            const source = `const finish = async (send, accept) => { ${body} };\nfinish(() => api.post('/طلب'), () => setSuccess('تم الحفظ'));`;
            expect(prematureSuccessLines(source)).toEqual([2]);
        }
    });

    it('لا يعفي غلافاً محجوباً باسم مماثل ولا طلباً مرمياً ولا كتابة جديدة داخل الرد', () => {
        const wrapper = 'const finish = async (send, accept) => { const response = await send(); accept(response); };';
        expect(prematureSuccessLines(`${wrapper}\n{
            const finish = async (send, accept) => { accept(); await send(); };
            finish(() => api.post('/طلب'), () => setSuccess('تم الحفظ'));
        }`)).toEqual([4]);
        expect(prematureSuccessLines(`${wrapper}\nfinish(() => { api.post('/طلب'); }, () => setSuccess('تم الحفظ'));`)).toEqual([2]);
        expect(prematureSuccessLines(`${wrapper}\nfinish(() => api.post('/طلب', api.delete('/آخر')), () => setSuccess('تم الحفظ'));`)).toEqual([2]);
        expect(prematureSuccessLines(`${wrapper}\nfinish(() => api.post('/طلب'), () => { api.delete('/طلب'); setSuccess('تم الحفظ'); });`)).toEqual([2]);
        expect(prematureSuccessLines(`${wrapper}\nfinish(() => api.post('/طلب'), () => { setSuccess('تم الحفظ'); api.delete('/طلب'); });`)).toEqual([2]);
        expect(prematureSuccessLines(`${wrapper}\nfinish(() => api.post('/طلب'), setSuccess('تم الحفظ'));`)).toEqual([2]);
    });

    it('يبقي الكتابة المباشرة غير المنتظرة مرفوضة والرد المنتظر مقبولاً', () => {
        expect(prematureSuccessLines("api.post('/طلب'); setSuccess('تم الحفظ');")).toEqual([1]);
        expect(prematureSuccessLines("await api.post('/طلب'); setSuccess('تم الحفظ');")).toEqual([]);
        expect(prematureSuccessLines("api.post('/طلب').then(() => setSuccess('تم الحفظ'));")).toEqual([]);
    });

    it('حاجزٌ: لا بشارةَ نجاحٍ قبلَ أن يردَّ الطلبُ', () => {
        // عكسُ الكتابةِ الصامتةِ: شاشةٌ تكتبُ «تمَّ البيعُ» ثمَّ تُرسلُ الطلبَ — أو
        // تُرسلُهُ ولا تنتظرُهُ — تكونُ قد بشّرتْ بنجاحٍ لم يقعْ، فيطبعُ الموظفُ
        // الفاتورةَ ويطوي الصندوقَ والمبلغُ لم يُسجَّلْ. النجاحُ يُقالُ بعدَ await
        // أو في ردٍّ مُنتظَرٍ لا في سطرٍ سابقٍ عليهِ.
        const offenders: string[] = [];
        for (const file of sourcesIn('pages', 'components', 'services')) {
            for (const line of prematureSuccessLines(readFileSync(file, 'utf8'))) {
                offenders.push(`${file.replace(/\\/g, '/')}:${line}`);
            }
        }
        expect(offenders, `نجاحٌ يُبشَّرُ بهِ قبلَ الردِّ: ${offenders.join('، ')}`).toEqual([]);
    });
});
