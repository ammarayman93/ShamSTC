import { useEffect, useState } from 'react';

/**
 * كلُّ حرفٍ في مربّعِ البحثِ كان يطلبُ صفحةً من الخادمِ: خمسةُ أحرفٍ يعني خمسةَ
 * استعلاماتٍ يتسابقُ ردُّها، وقد يظهرُ للناظرِ نتيجةُ ما كتبَهُ قبلَ ثلاثٍ بينما
 * هو يقرأُ الرابعة. القيمةُ المنطقيّةُ تُنسخُ بعدَ سكونِ الكاتبِ بمهلَةٍ قصيرة،
 * ونبضُ الشاشةِ يبقى فوريّاً لأنَّهُ لا يُبنى على هذه النسخة.
 */
export function useDebouncedValue<T>(value: T, delayMs = 350): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const t = setTimeout(() => setSettled(value), delayMs);
    return () => clearTimeout(t);
  }, [value, delayMs]);
  return settled;
}
