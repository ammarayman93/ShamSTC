import { describe, expect, it } from 'vitest';
import {
    onlineColors, onlineLabels, onlineNote, onlineTone, readingAgeText, towerClockText,
    towerStateColors, towerStateLabels, towerStateOf, usageText,
} from './liveState';

// «غيرُ متصلٍ» و«لا يُعلَمُ» جملتانِ مختلفتانِ: الأولى تعني أنَّ لا سطرَ جلسةٍ،
// والثانيةُ أنَّ أحداً لم يُجِبْ. الشاشةُ التي تخلطُهما ترسلُ فريقَ صيانةٍ إلى برجٍ سليمٍ.
describe('liveState', () => {
    it('يُسمّي الحالاتِ الثلاثَ ولا يجعلُ الصمتَ خروجًا', () => {
        expect(onlineTone({ isOnline: true })).toBe('online');
        expect(onlineTone({ isOnline: false, routerChecked: true })).toBe('offline');
        expect(onlineTone({ isOnline: false, onlineUnknown: true })).toBe('unknown');
        expect(onlineTone(undefined)).toBe('unknown');
    });

    it('يفرّقُ ألوانَ الحالةِ الثالثةِ عن لونِ الخروجِ', () => {
        expect(onlineColors.unknown).not.toBe(onlineColors.offline);
        expect(onlineLabels.unknown).not.toBe(onlineLabels.offline);
    });

    it('لا يخترعُ سببًا حينَ لا تقولُ الخلفيةُ شيئًا', () => {
        expect(onlineNote({ onlineNote: 'الراوترُ قالَ قائمةً فارغةً' })).toBe('الراوترُ قالَ قائمةً فارغةً');
        expect(onlineNote({})).toContain('لم تُقرَأْ');
    });

    it('لا يقرأُ الصفرَ استهلاكًا لم يُقسْ', () => {
        expect(usageText({ radUsageRead: false }, undefined)).toContain('لم تُقرَأْ');
        expect(usageText({ radUsageRead: true }, '1.2 GB')).toBe('1.2 GB');
        expect(usageText({}, undefined)).toBe('—');
    });

    // «تلمتريةٌ قديمةٌ» لا تحملُ قراراً: ستَّ عشرةَ دقيقةً غيرُ أربعةِ أيامٍ،
    // والواجهةُ تسمّي عمرَ آخرِ إجابةٍ فعليةٍ كما تعطيهِ الخلفيةُ بالدقائقِ.
    it('تَعُدُّ العمرَ بلا أن تُربِكَ القديمَ بالحديثِ', () => {
        expect(readingAgeText(null)).toBe('لم تُقرَأْ بعدُ');
        expect(readingAgeText(undefined)).toBe('لم تُقرَأْ بعدُ');
        expect(readingAgeText(0)).toBe('قبلَ أقلَّ من دقيقةٍ');
        expect(readingAgeText(1)).toBe('قبلَ دقيقة');
        expect(readingAgeText(5)).toBe('قبلَ 5 دقائق');
        expect(readingAgeText(26)).toBe('قبلَ 26 دقيقة');
        expect(readingAgeText(4320)).toBe('قبلَ 3 أيام');
    });

    it('تسمّي الحالاتِ الأربعَ ولا تجعلُ المجهولَ قطعاً', () => {
        expect(towerStateOf('Online')).toBe('Online');
        expect(towerStateOf('Unreachable')).toBe('Unreachable');
        expect(towerStateOf('Whatever')).toBe('Unknown');
        expect(towerStateOf(undefined)).toBe('Unknown');
        expect(towerStateLabels.Unknown).toBe('لا أعرفُ');
        expect(towerStateLabels.Unreachable).not.toBe(towerStateLabels.Unknown);
        expect(towerStateColors.Online).not.toBe(towerStateColors.Unknown);
    });

    it('تنسبُ الساعةَ إلى قناةِ صاحبِها وتصمتُ حينَ لا قراءةَ', () => {
        expect(towerClockText(undefined)).toContain('لم تُقرَأْ');
        expect(towerClockText({ lastReadingAt: null })).toContain('لم تُقرَأْ');
        expect(towerClockText({ lastReadingAt: '2026-12-23T10:00:00', ageMinutes: 3, source: 'SNMP' }))
            .toBe('آخرُ قراءةٍ قبلَ 3 دقائق · SNMP');
        expect(towerClockText({ lastReadingAt: '2026-12-23T10:00:00', ageMinutes: 3, source: 'API' }))
            .toContain('فحصُ API');
        // «None» قناةٌ لا اسمَ لها: قولُها على الشاشةِ يُوهمُ أنَّ أحداً سُمّي.
        expect(towerClockText({ lastReadingAt: '2026-12-23T10:00:00', ageMinutes: 3, source: 'None' }))
            .toBe('آخرُ قراءةٍ قبلَ 3 دقائق');
    });
});
