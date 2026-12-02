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
