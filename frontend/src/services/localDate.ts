// تواريخُ الشاشةِ تُقرأ بالتوقيتِ المحليِّ لا بغرينتش: في دمشقَ ما بينَ نصفِ الليلِ
// والثالثةِ فجراً يكونُ toISOString().slice(0,10) هو الأمسَ لا اليومَ، فتُفتَحُ
// القائمةُ على تاريخٍ خاطئ، ويرفضُ حقلُ التاريخِ قيمتَهُ لأنَّ حدَّهُ الأدنى سبقَها.
export function localDay(d: Date = new Date()): string {
  const y = d.getFullYear();
  const m = `${d.getMonth() + 1}`.padStart(2, '0');
  const day = `${d.getDate()}`.padStart(2, '0');
  return `${y}-${m}-${day}`;
}

// إضافةُ أيامٍ بالتقويمِ المحليِّ: التاريخُ يُبنى من السنةِ والشهرِ واليومِ لا من
// طرحِ Millis، فلا يَنقُصُ يومٌ عندَ عبورِ منتصفِ الليلِ أو عندَ تغييرِ الساعة.
export function localDayOffset(days: number, from: Date = new Date()): string {
  const d = new Date(from.getFullYear(), from.getMonth(), from.getDate() + days);
  return localDay(d);
}
