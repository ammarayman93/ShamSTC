// الدفاترُ بالليرة، والمستندُ قد يكون بدولارٍ أو بشام كاش: الواجهة تعرض الرقم
// بعملةِ المستند وتحته قيمتُه الليرية، ولا تقرأ سعرَ اليوم عند العرض — الفاتورة
// تُخزّن سعرها لحظة صدورها، وإلّا تغيّر رقمُ فاتورةٍ قديمة بتغيّر السوق.
import { useEffect, useState } from 'react';
import api from './api';
import { noteRead, noteUnread } from './readState';

export const CURRENCIES = [
  { value: 'SYP', label: 'ليرة سورية', symbol: 'ل.س' },
  { value: 'USD', label: 'دولار أمريكي', symbol: '$' },
  { value: 'EUR', label: 'يورو', symbol: '€' },
  { value: 'TRY', label: 'ليرة تركية', symbol: '₺' },
];

export const CHANNELS = [
  { value: 'Cash', label: 'نقداً في الصندوق' },
  { value: 'ShamCash', label: 'الشام كاش' },
  { value: 'Bank', label: 'تحويل مصرفي' },
  { value: 'Card', label: 'بطاقة' },
];

// عملتان تُقام بهما البضاعةُ والرواتب فقط: اليورو والتركية عملتا صناديقَ لا أسعارَ رفّ،
// ودخولهما في بطاقة مادةٍ يترك فاتورةً لا تُقوَّم بسعرٍ واحد — نفس الحارس في الخادم.
export const PRICE_CURRENCIES = ['USD', 'SYP'];
export const SALARY_CURRENCIES = ['USD', 'SYP'];

// شام كاش محفظتان: الليرة في 1104 والدولار في 1105. الواجهة تقول أين يرسو المال
// قبل الحفظ، لا بعده — وإلا ظنّ الموظّف أنّ دولاره دخل جيب الليرة.
export const walletTarget = (channel?: string, currency?: string): string => {
  if ((channel || 'Cash') !== 'ShamCash') return '';
  return isForeign(currency)
    ? 'يُقيَّد في «محفظة الشام كاش بالدولار» (1105)'
    : 'يُقيَّد في «محفظة الشام كاش بالليرة» (1104)';
};

export const currencyLabel = (c?: string) =>
  (CURRENCIES.find((x) => x.value === (c || 'SYP')) || CURRENCIES[0]).label;

export const currencySymbol = (c?: string) =>
  (CURRENCIES.find((x) => x.value === (c || 'SYP')) || CURRENCIES[0]).symbol;

export const channelLabel = (c?: string) =>
  (CHANNELS.find((x) => x.value === (c || 'Cash')) || CHANNELS[0]).label;

export const isForeign = (c?: string) => (c || 'SYP') !== 'SYP';

export function amount(n: number | string | null | undefined, digits = 2): string {
  return Number(n || 0).toLocaleString('ar-SY', {
    minimumFractionDigits: digits, maximumFractionDigits: digits,
  });
}

// رقمٌ ورمزُ عملتِه معاً: عددٌ بلا عملةٍ يُقرأ ليرةً في دفترٍ ليرِيّ، وهو أخطأ ما
// يقع على بطاقةِ بضاعةٍ صار سعرُها دولاراً.
export function priced(n: number | string | null | undefined, currency?: string | null): string {
  return `${Number(n || 0).toLocaleString('ar-SY')} ${currencySymbol(currency)}`;
}

// الليرةُ بحكمِ التعريفِ لا بالحسبة: دفترُ القيودِ والإيراداتُ والمصروفاتُ والباقاتُ
// وأرصدةُ الموزعينَ كلُّها ليرِيٌّ لا يُخزَّنُ معهُ عملةٌ. الأرقامُ تُترجمُ بحروفٍ لاتينيةٍ
// ثابتةٍ لأنَّ شاشةً تقرأُ لغةَ المتصفِّحِ تعرضُ الرقمَ الواحدَ شكليْنِ على جهازيْن.
// رمزُ العملةِ لا يُكتبُ في شاشةٍ بيدِها: إما lira وإما priced — وإلا وُسمَ دولارٌ بليرةٍ
// في وجهِ من يدفع.
export function lira(n: number | string | null | undefined): string {
  return `${Number(n || 0).toLocaleString('en-US', { maximumFractionDigits: 2 })} ل.س`;
}

// ما يراه الموظّف في سطر الإجمالي: رقمُ العملة الأصلية، والليرة تحته إن اختلفتا.
export function dualValue(foreign: number, base: number, currency?: string): string {
  const main = `${amount(foreign)} ${currencySymbol(currency)}`;
  return isForeign(currency) ? `${main}  (${amount(base)} ل.س)` : main;
}

// سعرُ آخر سجلٍّ لعملة؛ null يعني لا سجلّ — وعندها يحقّ للموظّف أن يُدخله يدوياً
// ولا يحقّ للنظام أن يخمّن فيرحّل فاتورةً بتقييمٍ لم يرضَ هو به.
// لكنَّ null هذهِ تغطِّي حالتينِ: سجلٌ غيرُ موجودٍ، ورحلةٌ لم تصلْ — والثانيةُ
// تعني أنَّ السعرَ قد يكونُ موجوداً ولا يُعرَفُ، فلتُسمَّ قبلَ أن يُخمَّنَ رقمٌ.
export function useLatestRate(currency?: string) {
  const [rate, setRate] = useState<number | null>(null);
  const [loading, setLoading] = useState(false);
  useEffect(() => {
    const cur = currency || 'SYP';
    if (cur === 'SYP') { setRate(1); return undefined; }
    let alive = true;
    setLoading(true);
    api.get('/accounting/exchange-rates/latest', { params: { currency: cur } })
      .then((r) => {
        if (!alive) return;
        const d = r.data?.data ?? r.data;
        setRate(d && d.rate ? Number(d.rate) : null);
        noteRead('سعر الصرف');
      })
      .catch((err) => {
        if (alive) { noteUnread('سعر الصرف', err); setRate(null); }
      })
      .finally(() => { if (alive) setLoading(false); });
    return () => { alive = false; };
  }, [currency]);
  return { rate, loading };
}

// صندوقٌ كما يصل من /cash-boxes أو /hr/payroll/cashboxes. بلا currency يعني صندوقاً
// قديماً بالليرة — والاختيار الأعمى عن العملة هو ما كان يخصم دولار الموظّف من جيب الليرة.
export interface BoxLite {
  id: number;
  name: string;
  code?: string | null;
  balance?: number | null;
  currency?: string | null;
  branchId?: number | null;
  custodianUserId?: number | null;
}

export const boxCurrency = (b?: Pick<BoxLite, 'currency'> | null) =>
  (b?.currency || 'SYP').toUpperCase();

// اسمُ الصندوق وحده كان يُقنع الموظّف أنه يعرف أين يرسو المال.
export const boxLabel = (b: BoxLite, withBalance = false) => {
  const cur = boxCurrency(b);
  const base = `${b.name} — ${currencyLabel(cur)}`;
  return withBalance && b.balance != null ? `${base} · ${amount(b.balance, cur === 'SYP' ? 0 : 2)} ${currencySymbol(cur)}` : base;
};

/** قوائم الصناديق تُطلب في أربع شاشات على الأقل، ومرةً واحدة تُقرأ عملتُها هنا. */
export function useCashBoxes(path = '/cash-boxes') {
  const [boxes, setBoxes] = useState<BoxLite[]>([]);
  const [loading, setLoading] = useState(false);
  const load = () => {
    setLoading(true);
    return api.get(path)
      .then((r) => {
        const d = r.data?.data ?? r.data;
        const rows = Array.isArray(d) ? d : (d?.items || d?.rows || d?.data || []);
        setBoxes(Array.isArray(rows) ? rows : []);
        noteRead('الصناديق');
      })
      // صندوقٌ لم يُعرَفْ غيرُ صندوقٍ لا وجودَ لهُ: البيعُ بلا صندوقٍ يُسنِدُ الخادمُ
      // مالَهُ إلى الافتراضيِّ، فيُخصَمُ الدولارُ من جيبِ الليرةِ لأنَّ الرحلةَ تعثّرتْ.
      .catch((err) => { noteUnread('الصناديق', err); setBoxes([]); })
      .finally(() => setLoading(false));
  };
  useEffect(() => { load(); }, [path]);
  return { boxes, loading, reload: load };
}

// «أي جيبٍ تطلب؟» — القيمُ صريحةٌ بالعملة (لا فراغَ يُخمَّن): الخادمُ يقرأ عملةَ التسوية
// كما هي، ومن أرسل عملةً غيرَ عملةِ الصندوق الذي سمّاه يُرفض، فلتكن القيمةُ مطابقةً
// لما يقوله الحقل في الشاشة.
export const SETTLEMENT_CHOICES = [
  { value: 'SYP', label: 'ليرةٌ سورية — صندوق الليرة' },
  { value: 'USD', label: 'دولارٌ أمريكي — صندوق الدولار' },
];

// اليورو والليرة التركية عملتا صناديقَ، ومن سمّى جيباً بهما فقد سمّى التسوية:
// القائمةُ تُوسَّم بالقيمةِ لا تُقوَّم بها، وإلا بدا الحقلُ فارغاً تحت صندوقٍ مسمّى.
export const settleChoices = (current?: string | null) => {
  const cur = (current || 'SYP').toUpperCase();
  return SETTLEMENT_CHOICES.some((c) => c.value === cur)
    ? SETTLEMENT_CHOICES
    : [...SETTLEMENT_CHOICES, { value: cur, label: currencyLabel(cur) }];
};

// سطرٌ صادقٌ تحت الزر: كم خرج من الجيب وبأي سعر، لا ما كُتب على المستند.
export function settleNote(pay?: {
  amount?: number | null;
  settlementCurrency?: string | null;
  settlementRate?: number | null;
  settlementAmount?: number | null;
} | null): string {
  if (!pay) return '';
  const cur = (pay.settlementCurrency || 'SYP').toUpperCase();
  const lira = Number(pay.amount || 0);
  if (cur === 'SYP' || !pay.settlementAmount) return `${amount(lira, 0)} ل.س`;
  return `${amount(Number(pay.settlementAmount), 2)} ${currencySymbol(cur)}`
    + (pay.settlementRate ? ` بسعر ${amount(Number(pay.settlementRate), 0)}` : '')
    + ` (${amount(lira, 0)} ل.س)`;
}
