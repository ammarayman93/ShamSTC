// «غيرُ متصلٍ» و«لم نقرأْ» حقيقتانِ مختلفتانِ: الأولى سببُها أنَّ لا سطرَ جلسةٍ،
// والثانيةُ سببُها أنَّ أحداً لم يُجِبْ — والخلطُ بينهما يرسلُ فريقَ صيانةٍ إلى برجٍ
// سليمٍ. الخلفيةُ تقرأُ القنواتِ (MikroTik ثم radacct) وتقولُ أيَّتَها سُئِلَتْ.

export type OnlineTone = 'online' | 'offline' | 'unknown';

export function onlineTone(live: any): OnlineTone {
    if (live?.isOnline) return 'online';
    // لا لقطةَ بعدُ: الشاشةُ لم تسألْ أحداً، فليسَ «خارجٌ» جوابًا مُتاحًا.
    if (!live || live.onlineUnknown) return 'unknown';
    return 'offline';
}

export const onlineLabels: Record<OnlineTone, string> = {
    online: 'متصل الآن',
    offline: 'غير متصل',
    unknown: 'لا يُعلَمُ',
};

export const onlineColors: Record<OnlineTone, 'success' | 'default' | 'warning'> = {
    online: 'success',
    offline: 'default',
    unknown: 'warning',
};

// السطرُ الذي يُشرحُ بهُ اللونُ: الخلفيةُ تعرفُ أيَّ قناةٍ سُئِلَتْ، والواجهةُ لا
// تُؤلّفُ سببًا مكانَهَا — وإلا صارَ «لا يُعلَمُ» زينةً بلا معنًى.
export function onlineNote(live: any): string {
    return live?.onlineNote ?? 'لم تُقرَأْ حالةُ الاتصالِ بعدُ: لا راوترٌ سُئِلَ ولا radacctُ.';
}

// «٠ B» قياسٌ أم عدمُ معرفةٍ؟ أرقامُ radacct إنْ لم تُقرَأْ فليسَ الصفرُ جوابًا.
export function usageText(live: any, value?: string): string {
    if (value) return value;
    return live?.radUsageRead === false ? 'لم تُقرَأْ من radacct' : '—';
}

// ساعةُ البرجِ: «تلمتريةٌ قديمةٌ» وحدها لا تحملُ قراراً — أربعةُ أيامٍ غيرُ
// ستَّ عشرةَ دقيقةً، والفارقُ بينهما يُرسِلُ فنّيّاً أو يُبقيهِ في مكانِهِ.
// الخلفيةُ تعطي عمرَ آخرِ إجابةٍ فعليةٍ وقناةَها، والواجهةُ تسمّيه فقط.
export type TowerStateKey = 'Online' | 'Unreachable' | 'Disabled' | 'Unknown';

export const towerStateLabels: Record<TowerStateKey, string> = {
    Online: 'متصلٌ',
    Unreachable: 'منقطعٌ',
    Disabled: 'موقوفٌ',
    Unknown: 'لا أعرفُ',
};

export const towerStateColors: Record<TowerStateKey, 'success' | 'error' | 'default' | 'warning'> = {
    Online: 'success',
    Unreachable: 'error',
    Disabled: 'default',
    Unknown: 'warning',
};

// حالةٌ لا تعرفُها الشاشةُ حالةٌ لم تُقرأْ: لونُ «متصلٌ» على كلمةٍ مجهولةٍ
// يرسلُ أحداً إلى برجٍ وهو يظنُّ أنَّ أحداً أجابَ عنهُ.
export function towerStateOf(state?: string | null): TowerStateKey {
    return state === 'Online' || state === 'Unreachable' || state === 'Disabled' ? state : 'Unknown';
}

function count(n: number, unit: 'دقيقة' | 'ساعة' | 'يوم'): string {
    const two = { دقيقة: 'دقيقتين', ساعة: 'ساعتين', يوم: 'يومين' }[unit];
    const few = { دقيقة: 'دقائق', ساعة: 'ساعات', يوم: 'أيام' }[unit];
    if (n === 1) return unit;
    if (n === 2) return two;
    if (n >= 3 && n <= 10) return `${n} ${few}`;
    return `${n} ${unit}`;
}

export function readingAgeText(age?: number | null): string {
    if (age == null) return 'لم تُقرَأْ بعدُ';
    if (age < 1) return 'قبلَ أقلَّ من دقيقةٍ';
    const minutes = Math.round(age);
    if (minutes < 60) return `قبلَ ${count(minutes, 'دقيقة')}`;
    const hours = Math.round(minutes / 60);
    if (hours < 24) return `قبلَ ${count(hours, 'ساعة')}`;
    return `قبلَ ${count(Math.round(hours / 24), 'يوم')}`;
}

// القناةُ تُسمّى لأنَّ وقتَ فحصِ APIٍ ليسَ وقتَ تكلُّمِ الراوترِ: ساعةٌ بلا
// صاحبٍ تُقنعُ القارئَ أنَّ المقاييسَ حيّةٌ وما حيَّ منها إلا بابُ الإدارةِ.
const towerSourceNames: Record<string, string> = {
    SNMP: 'SNMP', API: 'فحصُ API', NAS: 'الراوترُ',
};

export function towerClockText(tele?: any): string {
    if (!tele || tele.lastReadingAt == null) return 'لم تُقرَأْ قياساتُ هذا البرجِ بعدُ';
    const source = towerSourceNames[tele.source];
    return `آخرُ قراءةٍ ${readingAgeText(tele.ageMinutes)}${source ? ` · ${source}` : ''}`;
}
