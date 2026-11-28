// الدفاترُ بالليرة، والمستندُ قد يكون بدولارٍ أو بشام كاش: الواجهة تعرض الرقم
// بعملةِ المستند وتحته قيمتُه الليرية، ولا تقرأ سعرَ اليوم عند العرض — الفاتورة
// تُخزّن سعرها لحظة صدورها، وإلّا تغيّر رقمُ فاتورةٍ قديمة بتغيّر السوق.
import { useEffect, useState } from 'react';
import api from './api';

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

// ما يراه الموظّف في سطر الإجمالي: رقمُ العملة الأصلية، والليرة تحته إن اختلفتا.
export function dualValue(foreign: number, base: number, currency?: string): string {
  const main = `${amount(foreign)} ${currencySymbol(currency)}`;
  return isForeign(currency) ? `${main}  (${amount(base)} ل.س)` : main;
}

// سعرُ آخر سجلٍّ لعملة؛ null يعني لا سجلّ — وعندها يحقّ للموظّف أن يُدخله يدوياً
// ولا يحقّ للنظام أن يخمّن فيرحّل فاتورةً بتقييمٍ لم يرضَ هو به.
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
      })
      .catch(() => { if (alive) setRate(null); })
      .finally(() => { if (alive) setLoading(false); });
    return () => { alive = false; };
  }, [currency]);
  return { rate, loading };
}
