// EAN-13: ترميزٌ بلا مكتبة خارجية. الملصقة تُطبع في المتجر على ورقٍ لاصق، فأيُّ
// خطأٍ في رقم التحقق يعني ماسحاً يرفض بضاعته أو — أسوأ — يبيع بضاعةَ غيره.
// البادئة 200–299 داخلية بحسب GS1: تتولّد من معرّف المادة، فلا يتغيّر رقمُها إذا
// ضاعت الملصقة وأعيد طبعها.
import { currencySymbol } from './money';

const L = ['0001101', '0011001', '0010011', '0111101', '0100011',
           '0110001', '0101111', '0111011', '0110111', '0001011'];

// R = معكوس L بتبديل البتّات، و G = L معكوسة الترتيب
const R = L.map((p) => p.split('').map((b) => (b === '0' ? '1' : '0')).join(''));
const G = R.map((p) => p.split('').reverse().join(''));

// نمص النصف الأيسر حسب الرقم الأول
const PATTERNS = ['LLLLLL', 'LLGLGG', 'LLGGLG', 'LLGGGL', 'LGLLGG',
                  'LGGLLG', 'LGGGLL', 'LGLGLG', 'LGLGGL', 'LGGLGL'];

export const INTERNAL_PREFIXES = ['200', '201', '202', '203', '204', '205',
                                  '206', '207', '208', '209'];

export function ean13CheckDigit(twelve: string): number {
  const body = (twelve || '').replace(/\D/g, '').slice(0, 12);
  if (body.length !== 12) return -1;
  let sum = 0;
  for (let i = 0; i < 12; i += 1) sum += Number(body[i]) * (i % 2 === 0 ? 1 : 3);
  return (10 - (sum % 10)) % 10;
}

export function completeEan13(twelve: string): string | null {
  const body = (twelve || '').replace(/\D/g, '');
  if (body.length !== 12) return null;
  return body + String(ean13CheckDigit(body));
}

export function isValidEan13(code: string): boolean {
  const digits = (code || '').replace(/\D/g, '');
  if (digits.length !== 13) return false;
  return ean13CheckDigit(digits.slice(0, 12)) === Number(digits[12]);
}

export function isInternalBarcode(code: string): boolean {
  const digits = (code || '').replace(/\D/g, '');
  return digits.length === 13 && INTERNAL_PREFIXES.indexOf(digits.slice(0, 3)) >= 0;
}

// من معرّف المادة إلى EAN-13: "200" + تسعة أرقام + رقم التحقق — نفس قاعدة الخادم.
export function barcodeForProductId(id: number): string {
  const body = ('200' + String(Math.max(0, Math.trunc(id))).padStart(9, '0')).slice(0, 12);
  return completeEan13(body) || '';
}

// الأشرطة as widths: [الأسود، الأبيض] بالوحدات، من قاعدة الترميز التسعة وأربعين.
export function ean13Bars(code: string): number[] {
  const digits = (code || '').replace(/\D/g, '');
  if (digits.length !== 13 || !isValidEan13(digits)) return [];
  const bits = '101'
    + digits.slice(1, 7).split('').map((d, i) => (PATTERNS[Number(digits[0])][i] === 'L' ? L[+d] : G[+d])).join('')
    + '01010'
    + digits.slice(7, 13).split('').map((d) => R[+d]).join('')
    + '101';

  const bars: number[] = [];
  let color = bits[0] === '1';
  let run = 0;
  for (let i = 0; i < bits.length; i += 1) {
    if ((bits[i] === '1') === color) {
      run += 1;
    } else {
      bars.push(run);
      color = !color;
      run = 1;
    }
  }
  bars.push(run);
  return bars;
}

// SVG جاهزٌ للإدراج في صفحة الطباعة. العرض بالمليمتر يُترك للمتصل، فالماسحُ
// يقرأ نسبةَ العرض إلى الارتفاع لا العرض نفسه.
export function ean13Svg(code: string, height = 30): string {
  const bars = ean13Bars(code);
  if (!bars.length) return '';
  const total = bars.reduce((s, w) => s + w, 0);
  let x = 0;
  let rects = '';
  bars.forEach((w, i) => {
    if (i % 2 === 0) rects += `<rect x="${x}" y="0" width="${w}" height="${height}"/>`;
    x += w;
  });
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${total} ${height}" `
    + `preserveAspectRatio="none" shape-rendering="crispEdges" style="width:100%;height:${height}mm">${rects}</svg>`;
}

const GROUPS = (code: string) => `${code.slice(0, 1)} ${code.slice(1, 7)} ${code.slice(7, 13)}`;

// ملصقةٌ واحدة: البند والسعرُ ورقمٌ يُقرأ بالعين قبل أن يُقرأ بالماسح.
export function priceLabelText(item: {
  name?: string; code?: string; barcode: string; price?: number; currencyLabel?: string;
  currency?: string;
}): string {
  const price = Number(item.price || 0).toLocaleString('ar-SY');
  // رمزُ العملة من بطاقةِ المادة لا من عادةِ الطابع: ملصقةٌ تكتب سعرَ رفٍّ بالدولار
  // وتلصقُ تحته «ل.س» بيعٌ بخسارةٍ لا يفسّره أحد حتى يُجرَّد الصندوق.
  const symbol = item.currencyLabel || currencySymbol(item.currency);
  return `<div class="lbl-name">${item.name || ''}</div>`
    + `<div class="lbl-code">${item.code || ''}</div>`
    + `<div class="lbl-bars">${ean13Svg(item.barcode, 14)}</div>`
    + `<div class="lbl-digits">${GROUPS(item.barcode)}</div>`
    + `<div class="lbl-price">${price} ${symbol}</div>`;
}
