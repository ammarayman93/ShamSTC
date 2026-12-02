import { describe, expect, it } from 'vitest';
import { onlineColors, onlineLabels, onlineNote, onlineTone, usageText } from './liveState';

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
});
