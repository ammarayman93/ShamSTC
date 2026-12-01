// الطباعة من المتصفّح ومن جهاز Sunmi بنفس المسار: ورقةٌ مخفيّةٌ في iframe تُطبع
// بلا نافذةٍ منبثقة يحجبها المتصفّح. الطابع الحرارية لا تعرف A4، فكلُّ مستندٍ
// يختار عرضه: 80mm للإيصال اليومي وA4 للتقرير.
import { currencyLabel, currencySymbol } from './money';

export type PaperWidth = '80mm' | 'a4';

const BASE = `
  * { box-sizing: border-box; }
  body { margin: 0; padding: 10mm 4mm; color: #111;
         font-family: "Segoe UI", Tahoma, "Noto Naskh Arabic", sans-serif; direction: rtl; }
  h1,h2,h3 { margin: 0 0 2mm; font-weight: 700; }
  .doc-head { display:flex; justify-content:space-between; align-items:flex-start;
              border-bottom:1px solid #999; padding-bottom:3mm; margin-bottom:4mm; }
  .doc-brand { font-size: 15pt; font-weight: 800; }
  .doc-sub { font-size: 9pt; color:#555; }
  .doc-title { font-size: 12pt; font-weight: 700; text-align:center; margin: 2mm 0 4mm; }
  .kv { display:flex; flex-wrap:wrap; gap:1mm 6mm; font-size:9.5pt; margin-bottom:3mm; }
  .kv div { min-width: 34%; }
  .kv b { font-weight: 600; color:#444; }
  table { width:100%; border-collapse: collapse; font-size: 9.5pt; }
  th, td { padding: 1.4mm 1.6mm; border-bottom: 1px solid #ddd; text-align: right; }
  th { background:#f2f4f7; font-weight:700; }
  td.num, th.num { text-align: left; direction: ltr; unicode-bidi: plaintext; }
  tfoot td { font-weight: 700; border-top: 1.5px solid #333; border-bottom: none; }
  .totals { margin-top: 4mm; font-size: 10pt; }
  .totals div { display:flex; justify-content:space-between; padding: 1mm 0; }
  .grand { border-top: 1.5px solid #111; margin-top: 1.5mm; padding-top: 1.5mm; font-weight: 800; font-size: 11.5pt; }
  .muted { color:#666; font-size:8.5pt; }
  .sign { margin-top: 10mm; display:flex; justify-content:space-between; font-size:9pt; }
  .sign span { border-top: 1px solid #666; padding-top: 1.5mm; min-width: 38mm; display:inline-block; text-align:center; }
  .labels { display:grid; grid-template-columns: repeat(3, 1fr); gap: 3mm; }
  .label { border: 1px dashed #bbb; padding: 2.5mm; text-align:center; break-inside: avoid; }
  .lbl-name { font-weight: 700; font-size: 9pt; }
  .lbl-code { font-size: 7.5pt; color: #555; }
  .lbl-bars { margin: 2mm 0 1mm; }
  .lbl-digits { font-size: 8pt; letter-spacing: 1px; direction: ltr; }
  .lbl-price { font-weight: 800; font-size: 11pt; margin-top: 1mm; }
  .page-break { break-after: page; }
  .no-print { display: none !important; }
  @page { margin: 6mm; }
`;

const SIZES: Record<PaperWidth, string> = {
  '80mm': '@page { size: 80mm auto; margin: 3mm 2mm; } body{padding:2mm 1mm;font-size:9pt;} '
    + '.kv div{min-width:48%;} .labels{grid-template-columns:1fr;}',
  a4: '@page { size: A4; margin: 12mm; }',
};

function frame(doc: Document, extraStyles = '') {
  const f = document.createElement('iframe');
  f.setAttribute('aria-hidden', 'true');
  f.style.cssText = 'position:fixed;left:-10000px;top:0;width:0;height:0;border:0';
  document.body.appendChild(f);
  const d = f.contentDocument;
  if (!d) { document.body.removeChild(f); return null; }
  d.open();
  d.write('<!DOCTYPE html><html dir="rtl" lang="ar"><head><meta charset="utf-8">');
  d.write('<title>طباعة</title><style>' + BASE + extraStyles + '</style>');
  // أنماطُ التطبيق تُنسخ مع المحتوى: ورقةٌ مطبوعةٌ من جدولٍ على الشاشة بلا CSS
  // الخاصّة به تخرج أعمدةٌ ملتصقة، فيظنّ الموظّف أنّ الطابعة معطوبة.
  Array.from(document.querySelectorAll('style, link[rel="stylesheet"]')).forEach((el) => {
    d.write(el.outerHTML);
  });
  d.write('</head><body>');
  d.write(doc.body ? doc.body.innerHTML : '');
  d.write('</body></html>');
  d.close();
  return { frame: f, doc: d };
}

// المستندُ عقدةٌ في الصفحة (نفس تنسيق شاشة الموظّف) أو HTML جاهز.
export function printNode(node: HTMLElement, width: PaperWidth = '80mm', header = '') {
  const holder = document.implementation.createHTMLDocument('p');
  holder.body.innerHTML = header + node.innerHTML;
  const built = frame(holder, SIZES[width]);
  if (!built) return false;
  const fire = () => {
    try {
      built.frame.contentWindow?.focus();
      built.frame.contentWindow?.print();
    } finally {
      setTimeout(() => built.frame.remove(), 1500);
    }
  };
  if (built.doc.readyState === 'complete') setTimeout(fire, 60);
  else built.frame.onload = () => setTimeout(fire, 60);
  return true;
}

export function printHtml(html: string, width: PaperWidth = '80mm') {
  const holder = document.implementation.createHTMLDocument('p');
  holder.body.innerHTML = html;
  return printNode(holder.body, width);
}

export function money(n: number | string | null | undefined, fractionDigits = 2): string {
  const v = Number(n || 0);
  return v.toLocaleString('ar-SY', { minimumFractionDigits: fractionDigits, maximumFractionDigits: fractionDigits });
}

// إيصالُ بيعٍ أو شراء: رأسٌ بالهوية، سطورٌ بالعملة المحفوظة لا بسعرِ اليوم.
export function receiptHtml(opts: {
  title: string; number: string; date: string; partyLabel: string; party: string;
  phone?: string; lines: Array<{ name: string; qty: number; price: number; total: number }>;
  subTotal: number; tax: number; discount: number; grand: number; paid: number;
  currency?: string; rate?: number; base?: number; channelLabel?: string; reference?: string;
  cashBox?: string; notes?: string; footer?: string;
  // الجيبُ الذي دُفع منه حين يختلف عن عملة المستند: فاتورةٌ ليرِيّةٌ تُقْبَض دولاراً.
  settle?: { currency?: string | null; rate?: number | null; amount?: number | null };
}): string {
  const cur = opts.currency === 'SYP' || !opts.currency
    ? '' : ` ${currencySymbol(opts.currency)}`;
  const rows = opts.lines.map((l) =>
    `<tr><td>${l.name}</td><td class="num">${money(l.qty, 0)}</td>`
    + `<td class="num">${money(l.price)}</td><td class="num">${money(l.total)}</td></tr>`).join('');

  const extra: string[] = [];
  if (opts.rate && opts.currency && opts.currency !== 'SYP') {
    extra.push(`<div><b>سعر الصرف:</b> ${money(opts.rate)}</div>`);
    extra.push(`<div><b>بالليرة:</b> ${money(opts.base)} ل.س</div>`);
  }
  if (opts.settle?.currency && opts.settle.currency !== 'SYP' && opts.settle.amount) {
    extra.push(`<div><b>قُبِض في جيب ${currencyLabel(opts.settle.currency)}:</b> `
      + `${money(opts.settle.amount)}${currencySymbol(opts.settle.currency)}`
      + (opts.settle.rate ? ` بسعر ${money(opts.settle.rate)}` : '') + `</div>`);
  }
  if (opts.channelLabel) extra.push(`<div><b>طريقة الدفع:</b> ${opts.channelLabel}</div>`);
  if (opts.reference) extra.push(`<div><b>مرجع التحويل:</b> ${opts.reference}</div>`);

  return `<div class="doc-head">
      <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">نظام إدارة مزوّد الخدمة</div></div>
      <div class="doc-sub" style="text-align:left">${opts.number}<br>${opts.date}</div>
    </div>
    <div class="doc-title">${opts.title}</div>
    <div class="kv">
      <div><b>${opts.partyLabel}:</b> ${opts.party || '—'}</div>
      ${opts.phone ? `<div><b>الهاتف:</b> ${opts.phone}</div>` : ''}
      ${opts.cashBox ? `<div><b>الصندوق:</b> ${opts.cashBox}</div>` : ''}
      ${extra.join('')}
    </div>
    <table><thead><tr><th>المادة</th><th class="num">كمية</th><th class="num">سعر${cur}</th><th class="num">إجمالي${cur}</th></tr></thead>
    <tbody>${rows}</tbody></table>
    <div class="totals">
      <div><span>المجموع</span><span>${money(opts.subTotal)}${cur}</span></div>
      <div><span>الضريبة</span><span>${money(opts.tax)}${cur}</span></div>
      <div><span>الخصم</span><span>−${money(opts.discount)}${cur}</span></div>
      <div class="grand"><span>الإجمالي</span><span>${money(opts.grand)}${cur}</span></div>
      <div><span>المدفوع</span><span>${money(opts.paid)}${cur}</span></div>
      <div><span>المتبقّي</span><span>${money(Math.max(0, opts.grand - opts.paid))}${cur}</span></div>
    </div>
    ${opts.notes ? `<div class="muted" style="margin-top:3mm">ملاحظات: ${opts.notes}</div>` : ''}
    <div class="sign"><span>توقيع المستلم</span><span>توقيع المحاسب</span></div>
    ${opts.footer ? `<div class="muted" style="margin-top:5mm;text-align:center">${opts.footer}</div>` : ''}`;
}

// طباعةٌ عبر خادم PDF عند الحاجة (مرفقٌ رسمي يُرسَل بالبريد أو يُأرشف).
export async function printFromServer(path: string) {
  const w = window.open(path, '_blank');
  if (!w) {
    const a = document.createElement('a');
    a.href = path;
    a.target = '_blank';
    a.rel = 'noopener';
    a.click();
  }
}
