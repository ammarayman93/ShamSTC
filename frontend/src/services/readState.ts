// «لا صناديقَ» و«لم نقرأْ الصناديقَ» جملتانِ مختلفتانِ، لكنَّ الشاشةَ التي تفعلُ
// `catch(() => setBoxes([]))` تقولُ الأولى دائماً. القرارُ المبنيُّ على قائمةٍ فارغةٍ
// خطأٌ مكلفٌ: إضافةُ صندوقٍ أو فرعٍ أو نقطةِ توزيعٍ يظنُّ الموظفُ أنَّ لا أحدَ وضعَ
// واحداً، بينما الطلبُ هو الذي سقطَ في نصفِ ثانيةٍ من انقطاعِ الخدمةِ.
// هنا تُسمَّى كلُّ قائمةٍ لم تُقرَأْ، وتقولُ الشاشةُ ذلكَ مرّةً واحدةً بدلَ أن تسكتَ
// في كلِّ منتقًى على حدةٍ — فتختفي الإشارةُ حين تنجحُ إعادةُ القراءةِ، وإغلاقُها يُنسيها
// حتى يفشلَ شيءٌ جديدٌ، لأنَّ الحالَ هو الدليلُ لا الزمنُ.

import { useSyncExternalStore } from 'react';

const EMPTY: string[] = [];
const listeners = new Set<() => void>();

let unread: string[] = EMPTY;

function replace(next: string[]): void {
    const same = next.length === unread.length && next.every((name, i) => name === unread[i]);
    if (same) return;
    unread = next;
    listeners.forEach((notify) => notify());
}

/**
 * قائمةٌ مساندةٌ لم تُقرأْ: اسمُها يظهرُ في التنبيهِ، والفارغُ في منتقًى لم يعدْ دليلاً.
 * الـ 403 مستثنًى: الخادمُ أجابَ «ليس هذا دورَكَ» لا «لم أستطعْ»، والشاشةُ تملِكُ أنْ
 * تقولَ ذلكَ بنفسِها؛ تسميتُها كانتْ تُبقي التحذيرَ معلَّقاً لكلِّ موظفٍ مُقيَّدِ الصلاحياتِ.
 */
export function noteUnread(list: string, error?: unknown): void {
    if (!list || unread.includes(list)) return;
    if ((error as any)?.response?.status === 403) return;
    replace([...unread, list]);
}

/** قراءةٌ نجحتْ: سقوطُ القائمةِ السابقُ لم يعدْ قائماً، فالتنبيهُ يُثبَتُ بالحالِ لا بالزمنِ. */
export function noteRead(list: string): void {
    if (!unread.includes(list)) return;
    replace(unread.filter((name) => name !== list));
}

/** تنبيهٌ مُغلَقٌ: تُنسى التسمياتُ، وأيُّ فشلٍ جديدٍ يُعيدُها لأنَّ القراءةَ لم تنجحْ بعدَها. */
export function clearUnreadLists(): void {
    if (unread.length === 0) return;
    replace(EMPTY);
}

function subscribe(notify: () => void): () => void {
    listeners.add(notify);
    return () => { listeners.delete(notify); };
}

function getSnapshot(): string[] {
    return unread;
}

/** القراءةُ بلا خطَّافٍ: للاختباراتِ ولأيِّ سطرٍ يحتاجُ الحالَ خارجَ مكوِّنٍ. */
export function getUnreadLists(): string[] {
    return unread;
}

export function useUnreadLists(): string[] {
    return useSyncExternalStore(subscribe, getSnapshot, () => EMPTY);
}

/** الأسماءُ العربيةُ تُفصَلُ بالواو حتى لا يبدوَ العطلُ قائمةً من سطرٍ واحدٍ. */
export function unreadListsText(lists: string[]): string {
    if (lists.length <= 1) return lists[0] ?? '';
    return `${lists.slice(0, -1).join('، ')} و${lists[lists.length - 1]}`;
}
