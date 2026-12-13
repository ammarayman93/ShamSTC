import { useEffect, useRef, useState } from 'react';

import {
  Box, Typography, Paper, Grid, Card, CardContent, Button, TextField,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, Alert,
  CircularProgress, Table, TableHead, TableRow, TableCell, TableBody,
  Chip, IconButton, Menu,
} from '@mui/material';

import {
  AccountBalanceWallet, Refresh as RefreshIcon, SwapHoriz, Add,
  CurrencyExchange, Delete as DeleteIcon, Print as PrintIcon, Verified,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { noteRead, noteUnread } from '../services/readState';
import { printHtml, printNode, receiptHtml, money, type PaperWidth } from '../services/printing';
import { boxCurrency, currencyLabel, currencySymbol, lira, priced } from '../services/money';
import InlineError from '../components/InlineError';

interface CashBox {
  id: number;
  code: string;
  name: string;
  balance: number;
  currency?: string | null;
  isActive: boolean;
  accountName?: string;
  isMain?: boolean;
  branchId?: number | null;
  branchName?: string | null;
  custodianUserId?: number | null;
  custodianName?: string | null;
  createdAt?: string;
}

function totalsByCurrency(rows: CashBox[]): Array<[string, number]> {
  const acc: Record<string, number> = {};
  for (const b of rows) {
    const cur = boxCurrency(b);
    acc[cur] = (acc[cur] || 0) + Number(b.balance || 0);
  }
  return Object.entries(acc).map(([c, v]) => [c, Math.round(v * 100) / 100]);
}

/**
 * صفةُ المالك تُقرأ من الأعمدة لا من الاسم: الصندوق الرئيسي هو وجهّة التحصيل، والعهدةُ تُقدَّم
 * على المركز لأن التصفية تُنسب لحاملها إن وُجد — نفس القاعدة في خدمة التصفية.
 */
function ownerOf(b: CashBox): { label: string; color: 'primary' | 'info' | 'warning'; who?: string } {
  if (b.isMain) return { label: 'رئيسي', color: 'primary', who: 'خزينة الشركة' };
  if (b.custodianUserId) return { label: 'عهدة', color: 'warning', who: b.custodianName || 'موظف محدد' };
  if (b.branchId) return { label: 'مركز', color: 'info', who: b.branchName || 'مركز بدون موظف' };
  return { label: 'مشترك', color: 'info', who: 'بلا إسناد' };
}

interface Tx {
  id: number;
  direction: string;
  amount: number;
  currency?: string | null;
  baseAmount?: number | null;
  exchangeRate?: number | null;
  balanceAfter: number;
  date: string;
  notes?: string;
  referenceType?: string;
  referenceId?: number | null;
  accountName?: string | null;
}

interface Rate {
  id: number;
  currency: string;
  rate: number;
  effectiveDate: string;
  source?: string;
  notes?: string;
}

interface FxEntry {
  id: number;
  currency: string;
  foreignAmount: number;
  exchangeRate: number;
  sypAmount: number;
  direction: string;
  notes?: string;
  source?: string;
  reference?: string | null;
  createdAt: string;
}

// الخادم يعيد الصفحة الأولى من الحركات لا الدفتر كلّه، فيُكتب هذا السقف في رأس
// المطبوع وإلا قُرئت صفحةٌ مقطوعة أنها كشفٌ كامل.
const TX_PAGE_SIZE = 50;

const REF_LABELS: Record<string, string> = {
  Manual: 'حركة يدوية على الصندوق',
  Transfer: 'تحويل بين الصناديق',
  Settlement: 'تصفية عهدة إلى الصندوق الرئيسي',
  Invoice: 'تحصيل فاتورة اشتراك',
  SalesInvoice: 'تحصيل فاتورة مبيعات',
  Payment: 'دفعة محصَّلة',
  Renewal: 'تجديد اشتراك',
  Activation: 'تفعيل اشتراك',
  SpeedBoost: 'رفع سرعة',
  Expense: 'صرف مصروف',
  Payroll: 'صرف رواتب',
  PurchaseInvoice: 'دفعة فاتورة شراء',
};

// ملاحظاتُ الموظف ورموزُ المراجع نصٌّ حرّ: حرفٌ مثل < يكسر ورقة الطباعة.
const esc = (v: any) => String(v ?? '').replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c] as string));

// طرفُ التحويل صندوقٌ آخر لا عميل، واسمُه داخل ملاحظة الخادم نفسها فلا يُختلق بديلٌ له.
const transferParty = (notes?: string) => {
  const m = /^تحويل (?:من|إلى)\s+([^:]+)/.exec(notes || '');
  return m ? m[1].trim() : '';
};

// ملاحظةُ التحصيل التي يكتبها الخادم على هذا النحو «… SI-2026-00042 — AlphaClient (نقداً)»:
// اسمُ العميل وقناةُ الدفع داخلها، فانتزاعُهما منها خيرٌ من سندٍ يُسلَّم للعميل بلا طرف.
const noteParty = (notes?: string) => {
  const m = / — ([^—(]+?)(?:\s*\(|$)/.exec(notes || '');
  return m ? m[1].trim() : '';
};
const noteChannel = (notes?: string) => {
  const m = /\(([^()]+)\)\s*$/.exec(notes || '');
  return m ? m[1].trim() : '';
};

/** صفٌّ في تدقيقِ الأرصدةِ: رقمٌ محفوظٌ، ومجموعُ الحركاتِ، وحالٌ لا يخلطُ «لم تُحسَبْ» بـ«سليم». */
interface AuditRow {
  boxId: number;
  code: string;
  name: string;
  currency?: string | null;
  stored: number;
  computed: number | null;
  delta: number | null;
  movements: number;
  state: string;
  note?: string | null;
}

export default function CashBoxes() {
  const { isAdmin } = useAuth();
  const [boxes, setBoxes] = useState<CashBox[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [selected, setSelected] = useState<CashBox | null>(null);
  const [txs, setTxs] = useState<Tx[]>([]);
  const [moveOpen, setMoveOpen] = useState(false);
  const [transferOpen, setTransferOpen] = useState(false);
  const [auditOpen, setAuditOpen] = useState(false);
  const [auditRows, setAuditRows] = useState<AuditRow[]>([]);
  const [auditMessage, setAuditMessage] = useState('');
  const [auditBusy, setAuditBusy] = useState(false);

  const [moveForm, setMoveForm] = useState({ cashBoxId: '', direction: 'In', amount: '', notes: '' });
  const [transferForm, setTransferForm] = useState({ fromCashBoxId: '', toCashBoxId: '', amount: '', notes: '' });

  const [rates, setRates] = useState<Rate[]>([]);
  const [current, setCurrent] = useState<Record<string, number>>({});
  const [fxEntries, setFxEntries] = useState<FxEntry[]>([]);
  const [rateOpen, setRateOpen] = useState(false);
  const [fxOpen, setFxOpen] = useState(false);
  const [rateForm, setRateForm] = useState({ currency: 'USD', rate: '', notes: '' });
  const [fxForm, setFxForm] = useState({
    currency: 'USD', direction: 'In', amount: '', rate: '', counter: '4101', notes: '',
  });

  const bodyRef = useRef<HTMLDivElement>(null);
  const [stmtAnchor, setStmtAnchor] = useState<null | HTMLElement>(null);
  const [txMenu, setTxMenu] = useState<{ el: HTMLElement; row: Tx } | null>(null);
  const [fxMenu, setFxMenu] = useState<{ el: HTMLElement; row: FxEntry } | null>(null);

  const loadFx = async () => {
    // سجلّ الأسعار وقيود الصناديق جوابان لا ينتظر أحدهما الآخر؛ تراتبهما كان يضيف
    // زمن رحلةٍ كاملاً إلى فتحة الشاشة.
    const rates = api.get('/accounting/exchange-rates?take=60')
      .then((res) => {
        const data = res.data?.data ?? {};
        setRates(Array.isArray(data.rows) ? data.rows : []);
        setCurrent(data.current ?? {});
        noteRead('سجل أسعار الصرف');
      })
      .catch((err) => {
        noteUnread('سجل أسعار الصرف', err);
        setRates([]);
        setCurrent({});
      });

    const entries = api.get('/accounting/cash-box-entries?take=40')
      .then((res) => {
        const data = res.data?.data ?? res.data ?? [];
        setFxEntries(Array.isArray(data) ? data : []);
        noteRead('قيود الصناديق');
      })
      .catch((err) => {
        noteUnread('قيود الصناديق', err);
        setFxEntries([]);
      });

    await Promise.all([rates, entries]);
  };

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/cash-boxes');
      const data = res.data?.data ?? res.data ?? [];
      setBoxes(Array.isArray(data) ? data : []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الصناديق');
    } finally {
      setLoading(false);
    }
  };

  const loadTx = async (id: number) => {
    try {
      const res = await api.get(`/cash-boxes/${id}/transactions`);
      const data = res.data?.data ?? res.data ?? [];
      setTxs(Array.isArray(data) ? data : []);
      noteRead('حركات الصندوق');
    } catch (err) {
      noteUnread('حركات الصندوق', err);
      setTxs([]);
    }
  };

  useEffect(() => {
    load();
    loadFx();
  }, []);

  const selectBox = (b: CashBox) => {
    setSelected(b);
    loadTx(b.id);
  };

  // جمعُ الليرةِ مع الدولارِ في خانةٍ واحدةٍ رقمٌ لا يصدّقه دفتر: كلُ عملةٍ تُجمَع
  // وحدها وتُعرَض وحدها، والاسمُ يظهر حين تتعدّد العملات فقط حتى لا يثقل الصف.
  const groupChips = (
    label: string, rows: CashBox[],
    color: 'primary' | 'info' | 'warning', variant?: 'outlined',
  ) => {
    const groups = totalsByCurrency(rows);
    if (groups.length === 0) groups.push(['SYP', 0]);
    const mixed = groups.length > 1;
    return groups.map(([cur, sum]) => (
      <Chip key={cur} color={color} variant={variant}
        label={`${label}${mixed ? ` بـ${currencyLabel(cur)}` : ''}: ${sum.toLocaleString()} ${currencySymbol(cur)}`} />
    ));
  };

  // التحويلُ نقدٌ ينتقل بين جيبين، لا عملتان تلتقيان في سطرٍ واحد: الخادم يرفض
  // اختلافَ العملتين، والشاشة تقول ذلك قبل الإرسال لا بعد رفضه.
  const transferFrom = boxes.find((b) => String(b.id) === String(transferForm.fromCashBoxId));
  const transferTo = boxes.find((b) => String(b.id) === String(transferForm.toCashBoxId));
  const moveBox = boxes.find((b) => String(b.id) === String(moveForm.cashBoxId));
  const transferClash = !!transferFrom && !!transferTo
    && transferFrom.id !== transferTo.id
    && boxCurrency(transferFrom) !== boxCurrency(transferTo);

  const submitMove = async () => {
    try {
      await api.post('/cash-boxes/movement', {
        cashBoxId: Number(moveForm.cashBoxId),
        direction: moveForm.direction,
        amount: Number(moveForm.amount),
        notes: moveForm.notes || null,
      });
      setSuccess('تمت الحركة');
      setMoveOpen(false);
      load();
      if (selected) loadTx(selected.id);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت الحركة');
    }
  };

  const submitTransfer = async () => {
    try {
      await api.post('/cash-boxes/transfer', {
        fromCashBoxId: Number(transferForm.fromCashBoxId),
        toCashBoxId: Number(transferForm.toCashBoxId),
        amount: Number(transferForm.amount),
        notes: transferForm.notes || null,
      });
      setSuccess('تم التحويل');
      setTransferOpen(false);
      load();
      if (selected) loadTx(selected.id);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحويل');
    }
  };

  // الرصيدُ المحفوظُ عددٌ متراكمٌ لا شاهدَ عليه: التدقيقُ يسألُ الحركاتِ نفسَها،
  // والمعاينةُ قراءةٌ قبلَ أن تكونَ الكتابةُ قراراً.
  const runAudit = async (apply: boolean) => {
    setAuditBusy(true);
    try {
      const res = await api.post('/cash-boxes/audit-balances', null, { params: { apply } });
      const data = res.data?.data ?? {};
      setAuditRows(Array.isArray(data.rows) ? data.rows : []);
      setAuditMessage(data.message || '');
      if (apply) {
        load();
        if (selected) loadTx(selected.id);
      }
      noteRead('تدقيق الأرصدة');
    } catch (err: any) {
      noteUnread('تدقيق الأرصدة', err);
      setAuditRows([]);
      setAuditMessage(err?.response?.data?.message || 'لم تُقرأْ أرصدةُ الصناديق');
    } finally {
      setAuditBusy(false);
    }
  };

  const auditDrift = auditRows.filter((r) => r.state === 'منحرف').length;

  const openFx = () => {
    const cur = fxForm.currency || 'USD';
    setFxForm({ ...fxForm, rate: String(current[cur] ?? '') });
    setFxOpen(true);
  };

  const submitRate = async () => {
    try {
      const res = await api.post('/accounting/exchange-rates', {
        currency: rateForm.currency, rate: Number(rateForm.rate), notes: rateForm.notes || null,
      });
      setSuccess(res.data?.message || 'تم تسجيل السعر');
      setRateOpen(false);
      setRateForm({ currency: rateForm.currency, rate: '', notes: '' });
      loadFx();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تسجيل السعر');
    }
  };

  const removeRate = async (r: Rate) => {
    try {
      await api.delete(`/accounting/exchange-rates/${r.id}`);
      setSuccess('حُذف السعر — الحركات المسجّلة به تبقى كما رحّلت');
      loadFx();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  const submitFx = async () => {
    try {
      const res = await api.post('/accounting/cash-box-entries', {
        currency: fxForm.currency,
        direction: fxForm.direction,
        foreignAmount: Number(fxForm.amount),
        exchangeRate: Number(fxForm.rate) || 0,
        counterAccountCode: fxForm.counter,
        notes: fxForm.notes || null,
      });
      setSuccess(res.data?.message || 'تمت حركة العملة');
      setFxOpen(false);
      setFxForm({ ...fxForm, amount: '', notes: '' });
      load();
      loadFx();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت حركة العملة');
    }
  };

  // كشفُ الحركة يُطبع من الجدول المعروض بحذافيره — لا من لقطةٍ ثانية لا يراها الموظّف.
  const printStatement = (width: PaperWidth) => {
    setStmtAnchor(null);
    if (!selected || !bodyRef.current) return;
    if (txs.length === 0) { setError('لا حركة على الشاشة ليُطبع كشفها.'); return; }
    const owner = ownerOf(selected);
    const cur = boxCurrency(selected);
    const sym = currencySymbol(cur);
    const sum = (dir: string) => txs.filter((t) => t.direction === dir).reduce((s, x) => s + Number(x.amount || 0), 0);
    const cut = txs.length >= TX_PAGE_SIZE;
    const header = `<div class="doc-head">
        <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">كشف حركة الصندوق</div></div>
        <div class="doc-sub" style="text-align:left">${new Date().toLocaleString('ar-EG')}</div>
      </div>
      <div class="kv">
        <div><b>الصندوق:</b> ${esc(selected.name)} (${esc(selected.code)})</div>
        <div><b>الصفة:</b> ${owner.label}${owner.who ? ` — ${esc(owner.who)}` : ''}</div>
        <div><b>المركز:</b> ${esc(selected.branchName || 'بلا مركز')}</div>
        <div><b>عملةُ الصندوق:</b> ${currencyLabel(cur)}</div>
        <div><b>الرصيد عند الطباعة:</b> ${money(selected.balance)} ${sym}</div>
        <div><b>الفترة:</b> كلُّ المحمَّل — الشاشة لا تُرشِّح بالتاريخ</div>
        <div><b>وارد المعروض:</b> ${money(sum('In'))} ${sym}</div>
        <div><b>صادر المعروض:</b> ${money(sum('Out'))} ${sym}</div>
      </div>
      <div class="muted" style="margin-bottom:3mm">الصفوف المطبوعة ${txs.length}${cut
        ? ` — الخادم يعيد أحدث ${TX_PAGE_SIZE} حركةً فقط، فالكشفُ ما على الشاشة لا الدفتر كلّه`
        : ' — هذه كلُّ الحركات المُحمَّلة لهذا الصندوق'}.</div>`;
    printNode(bodyRef.current, width, header);
  };

  // سندٌ لسطرٍ واحد: الطرفُ يُنتزع من ملاحظة الخادم نفسها، ولا اسمَ يُختلق حين لا ذكرَ له فيها.
  const voucherOf = (t: Tx, width: PaperWidth) => {
    setTxMenu(null);
    const isIn = t.direction === 'In';
    const ref = (t.referenceType || '').trim();
    const paired = ref === 'Transfer' || ref === 'Settlement';
    const amt = Number(t.amount || 0);
    const cur = boxCurrency(selected);
    const sym = currencySymbol(cur);
    printHtml(receiptHtml({
      title: isIn ? 'سند قبض' : 'سند صرف',
      number: `${selected?.code ?? 'CB'}-${t.id}`,
      date: new Date(t.date).toLocaleString('ar-EG'),
      partyLabel: isIn ? 'المستلِم منه' : 'المدفوع إليه',
      party: esc(paired ? transferParty(t.notes) : noteParty(t.notes)),
      channelLabel: esc(noteChannel(t.notes)) || undefined,
      cashBox: esc(selected?.name),
      lines: [{
        name: (REF_LABELS[ref] || (isIn ? 'وارد نقدي' : 'صادر نقدي')) + (t.referenceId ? ` (#${t.referenceId})` : ''),
        qty: 1, price: amt, total: amt,
      }],
      subTotal: amt, tax: 0, discount: 0, grand: amt, paid: amt,
      currency: cur, rate: Number(t.exchangeRate || 0), base: Number(t.baseAmount || 0),
      notes: t.notes ? esc(t.notes) : undefined,
      footer: `الرصيد بعد الحركة: ${money(t.balanceAfter)} ${sym}`
        + (paired ? ' — الطرفُ الآخر صندوقٌ لا عميل' : '')
        + (t.accountName ? ` — الحساب المقابل: ${esc(t.accountName)}` : '')
        + (ref && !REF_LABELS[ref] ? ` — مرجعُ السجل: ${esc(ref)}` : ''),
    }), width);
  };

  const fxVoucherOf = (t: FxEntry, width: PaperWidth) => {
    setFxMenu(null);
    const isIn = t.direction !== 'Out';
    const foreign = Number(t.foreignAmount || 0);
    printHtml(receiptHtml({
      title: isIn ? 'سند قبض — عملة أجنبية' : 'سند صرف — عملة أجنبية',
      number: `FX-${t.id}`,
      date: new Date(t.createdAt).toLocaleString('ar-EG'),
      partyLabel: isIn ? 'المستلِم منه' : 'المدفوع إليه',
      party: '',
      cashBox: 'صندوق العملات (1103)',
      lines: [{ name: `حركة ${esc(t.currency)} على صندوق العملات`, qty: 1, price: foreign, total: foreign }],
      subTotal: foreign, tax: 0, discount: 0, grand: foreign, paid: foreign,
      currency: t.currency, rate: Number(t.exchangeRate || 0), base: Number(t.sypAmount || 0),
      reference: t.reference ? esc(t.reference) : undefined,
      notes: t.notes ? esc(t.notes) : undefined,
      footer: `التقييم لحظة الترحيل: ${lira(t.sypAmount)} — ${currencySymbol(t.currency)} = ${money(t.exchangeRate)}`
        + ` — المصدر: ${esc(t.source || 'Manual')}، وبلا طرفٍ مسجَّل لأن الحركةَ تقييدُ عملةٍ لا تحصيلُ عميل`,
    }), width);
  };

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
        <Typography variant="h4" fontWeight={700}>الصناديق</Typography>
        <Box display="flex" gap={1}>
          <IconButton onClick={() => { load(); loadFx(); }}><RefreshIcon /></IconButton>
          {isAdmin && (
            <Button variant="outlined" startIcon={<Verified />}
              onClick={() => { setAuditOpen(true); runAudit(false); }}>تدقيق الأرصدة</Button>
          )}
          <Button variant="outlined" startIcon={<SwapHoriz />} onClick={() => setTransferOpen(true)}>تحويل</Button>
          <Button variant="contained" startIcon={<Add />} onClick={() => setMoveOpen(true)}>حركة يدوية</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      {loading ? (
        <Box textAlign="center" p={4}><CircularProgress /></Box>
      ) : (
        <>
          <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
            {groupChips('النقدية بيد الشركة', boxes.filter((b) => b.isMain), 'primary')}
            {groupChips('صناديق المراكز', boxes.filter((b) => !b.isMain && !b.custodianUserId && b.branchId), 'info', 'outlined')}
            {groupChips('عهد الموظفين', boxes.filter((b) => !b.isMain && b.custodianUserId), 'warning', 'outlined')}
          </Box>
          <Grid container spacing={2} mb={3}>
            {boxes.map((b) => {
              const owner = ownerOf(b);
              return (
                <Grid item xs={12} sm={6} md={4} key={b.id}>
                  <Card
                    sx={{
                      borderRadius: 3,
                      cursor: 'pointer',
                      border: selected?.id === b.id ? 2 : 0,
                      borderColor: 'primary.main',
                      opacity: b.isActive ? 1 : 0.72,
                    }}
                    onClick={() => selectBox(b)}
                  >
                    <CardContent>
                      <Box display="flex" alignItems="center" gap={1} mb={1} flexWrap="wrap">
                        <AccountBalanceWallet color="primary" />
                        <Typography fontWeight={700}>{b.name}</Typography>
                        <Chip size="small" color={owner.color} label={owner.label} />
                        {!b.isActive && <Chip size="small" label="معطل" />}
                      </Box>
                      <Typography variant="caption" color="text.secondary">{b.code}</Typography>
                      <Typography variant="h5" fontWeight={800} mt={1}>
                        {Number(b.balance).toLocaleString()} {currencySymbol(b.currency)}
                      </Typography>
                      <Typography variant="caption" color="text.secondary" display="block" mt={0.5}>
                        {b.branchName ? `مركز: ${b.branchName}` : 'بلا مركز'}
                        {' · '}
                        {b.custodianName ? `عهدة: ${b.custodianName}` : 'بلا حامل عهدة'}
                      </Typography>
                    </CardContent>
                  </Card>
                </Grid>
              );
            })}
          </Grid>
        </>
      )}

      {selected && (
        <Paper sx={{ p: 2, borderRadius: 3 }} ref={bodyRef}>
          <Box display="flex" justifyContent="space-between" alignItems="center" gap={1} flexWrap="wrap" mb={2} className="no-print">
            <Typography variant="h6">حركات: {selected.name}</Typography>
            <Button size="small" variant="outlined" startIcon={<PrintIcon />}
              onClick={(e) => setStmtAnchor(e.currentTarget)}>طباعة الكشف</Button>
            <Menu anchorEl={stmtAnchor} open={Boolean(stmtAnchor)} onClose={() => setStmtAnchor(null)}>
              <MenuItem onClick={() => printStatement('a4')}>كشف الحركة — ورقة A4</MenuItem>
              <MenuItem onClick={() => printStatement('80mm')}>كشف الحركة — شريط حراري 80mm</MenuItem>
            </Menu>
          </Box>
          {selected.custodianUserId && selected.createdAt && (
            <Alert severity="info" sx={{ mb: 1.5 }} className="no-print">
              عهدةُ هذا الصندوق بدأت في {new Date(selected.createdAt).toLocaleString('ar-EG')}؛
              وحركاتُ ما قبل التفعيل مسجّلةٌ على صندوق الشركة بلا حامل عهدة، ولا تُنسَب لهذا الصندوق.
            </Alert>
          )}
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>التاريخ</TableCell>
                <TableCell>الاتجاه</TableCell>
                <TableCell align="right">المبلغ</TableCell>
                <TableCell align="right">الرصيد بعد</TableCell>
                <TableCell>المرجع</TableCell>
                <TableCell>ملاحظات</TableCell>
                <TableCell width={54} align="center" className="no-print">سند</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {txs.length === 0 ? (
                <TableRow><TableCell colSpan={7} align="center">لا توجد حركات</TableCell></TableRow>
              ) : txs.map((t) => (
                <TableRow key={t.id}>
                  <TableCell>{new Date(t.date).toLocaleString('ar-EG')}</TableCell>
                  <TableCell>
                    <Chip size="small" color={t.direction === 'In' ? 'success' : 'error'}
                      label={t.direction === 'In' ? 'وارد' : 'صادر'} />
                  </TableCell>
                  <TableCell align="right">{Number(t.amount).toLocaleString()} {currencySymbol(t.currency || boxCurrency(selected))}</TableCell>
                  <TableCell align="right">{Number(t.balanceAfter).toLocaleString()} {currencySymbol(t.currency || boxCurrency(selected))}</TableCell>
                  <TableCell>{t.referenceType || '—'}</TableCell>
                  <TableCell>{t.notes || '—'}</TableCell>
                  <TableCell align="center" className="no-print">
                    <IconButton size="small" onClick={(e) => setTxMenu({ el: e.currentTarget, row: t })}>
                      <PrintIcon fontSize="small" />
                    </IconButton>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
          <Menu anchorEl={txMenu?.el ?? null} open={Boolean(txMenu)} onClose={() => setTxMenu(null)}>
            {txMenu && (
              <>
                <MenuItem onClick={() => voucherOf(txMenu.row, '80mm')}>
                  {txMenu.row.direction === 'In' ? 'سند قبض' : 'سند صرف'} — شريط حراري 80mm
                </MenuItem>
                <MenuItem onClick={() => voucherOf(txMenu.row, 'a4')}>
                  {txMenu.row.direction === 'In' ? 'سند قبض' : 'سند صرف'} — ورقة A4
                </MenuItem>
              </>
            )}
          </Menu>
        </Paper>
      )}

      <Grid container spacing={2} mt={0.5}>
        <Grid item xs={12} md={5}>
          <Paper sx={{ p: 2, borderRadius: 3, height: '100%' }}>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={1.5}>
              <Box display="flex" alignItems="center" gap={1}>
                <CurrencyExchange color="primary" />
                <Typography variant="h6">أسعار الصرف</Typography>
              </Box>
              <Button size="small" variant="contained" startIcon={<Add />} onClick={() => setRateOpen(true)}>سعر اليوم</Button>
            </Box>
            {Object.keys(current).length === 0 ? (
              <Alert severity="warning" sx={{ mb: 1.5 }}>
                لا سعر مسجَّل — حركة العملة تُرفض حتى يُسجَّل، فلا يُقيَّم الدولار 1:1 بالخطأ.
              </Alert>
            ) : (
              <Box display="flex" gap={1} flexWrap="wrap" mb={1.5}>
                {Object.entries(current).map(([c, v]) => (
                  <Chip key={c} color="primary" variant="outlined"
                    label={`${c} = ${priced(v, c)}`} />
                ))}
              </Box>
            )}
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>العملة</TableCell>
                  <TableCell>التاريخ</TableCell>
                  <TableCell align="right">السعر</TableCell>
                  <TableCell width={40} />
                </TableRow>
              </TableHead>
              <TableBody>
                {rates.length === 0 ? (
                  <TableRow><TableCell colSpan={4} align="center">لا سجل أسعار بعد</TableCell></TableRow>
                ) : rates.map((r) => (
                  <TableRow key={r.id}>
                    <TableCell>{r.currency}</TableCell>
                    <TableCell>{new Date(r.effectiveDate).toLocaleDateString('ar-EG')}</TableCell>
                    <TableCell align="right">{Number(r.rate).toLocaleString()}</TableCell>
                    <TableCell>
                      <IconButton size="small" onClick={() => removeRate(r)}><DeleteIcon fontSize="small" /></IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Paper>
        </Grid>

        <Grid item xs={12} md={7}>
          <Paper sx={{ p: 2, borderRadius: 3, height: '100%' }}>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={1.5}>
              <Typography variant="h6">حركات العملات (صندوق 1103)</Typography>
              <Button size="small" variant="outlined" startIcon={<Add />} onClick={openFx}>حركة عملة</Button>
            </Box>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>التاريخ</TableCell>
                  <TableCell>الاتجاه</TableCell>
                  <TableCell align="right">بالعملة</TableCell>
                  <TableCell align="right">السعر</TableCell>
                  <TableCell align="right">بالليرة</TableCell>
                  <TableCell>ملاحظات</TableCell>
                  <TableCell width={54} align="center">سند</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {fxEntries.length === 0 ? (
                  <TableRow><TableCell colSpan={7} align="center">لا حركات عملة</TableCell></TableRow>
                ) : fxEntries.map((t) => (
                  <TableRow key={t.id}>
                    <TableCell>{new Date(t.createdAt).toLocaleString('ar-EG')}</TableCell>
                    <TableCell>
                      <Chip size="small" color={t.direction === 'In' ? 'success' : 'error'}
                        label={t.direction === 'In' ? 'وارد' : 'صادر'} />
                    </TableCell>
                    <TableCell align="right">{Number(t.foreignAmount).toLocaleString()} {t.currency}</TableCell>
                    <TableCell align="right">{Number(t.exchangeRate).toLocaleString()}</TableCell>
                    <TableCell align="right">{Number(t.sypAmount).toLocaleString()}</TableCell>
                    <TableCell>{t.notes || '—'}</TableCell>
                    <TableCell align="center">
                      <IconButton size="small" onClick={(e) => setFxMenu({ el: e.currentTarget, row: t })}>
                        <PrintIcon fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            <Menu anchorEl={fxMenu?.el ?? null} open={Boolean(fxMenu)} onClose={() => setFxMenu(null)}>
              {fxMenu && (
                <>
                  <MenuItem onClick={() => fxVoucherOf(fxMenu.row, '80mm')}>
                    {fxMenu.row.direction === 'Out' ? 'سند صرف' : 'سند قبض'} — شريط حراري 80mm
                  </MenuItem>
                  <MenuItem onClick={() => fxVoucherOf(fxMenu.row, 'a4')}>
                    {fxMenu.row.direction === 'Out' ? 'سند صرف' : 'سند قبض'} — ورقة A4
                  </MenuItem>
                </>
              )}
            </Menu>
          </Paper>
        </Grid>
      </Grid>

      <Dialog open={rateOpen} onClose={() => setRateOpen(false)} maxWidth="xs" fullWidth>
        <DialogTitle>سعر صرف جديد</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={6}>
              <TextField fullWidth select label="العملة" value={rateForm.currency}
                onChange={(e) => setRateForm({ ...rateForm, currency: e.target.value })}>
                <MenuItem value="USD">دولار USD</MenuItem>
                <MenuItem value="EUR">يورو EUR</MenuItem>
                <MenuItem value="TRY">ليرة تركية TRY</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth type="number" label="كم ليرة للوحدة" value={rateForm.rate}
                onChange={(e) => setRateForm({ ...rateForm, rate: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={rateForm.notes}
                onChange={(e) => setRateForm({ ...rateForm, notes: e.target.value })} />
            </Grid>
          </Grid>
          <Typography variant="caption" color="text.secondary" display="block" mt={1}>
            سعر اليوم الواحد سطرٌ واحد: إعادة الحفظ تعدّله بدل أن تُضيف سعراً ثانياً يتناوب «الجارِي».
          </Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setRateOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitRate} disabled={!Number(rateForm.rate)}>حفظ</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={fxOpen} onClose={() => setFxOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>حركة عملة أجنبية</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={4}>
              <TextField fullWidth select label="العملة" value={fxForm.currency}
                onChange={(e) => setFxForm({ ...fxForm, currency: e.target.value, rate: String(current[e.target.value] ?? '') })}>
                <MenuItem value="USD">USD</MenuItem>
                <MenuItem value="EUR">EUR</MenuItem>
                <MenuItem value="TRY">TRY</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth select label="الاتجاه" value={fxForm.direction}
                onChange={(e) => setFxForm({ ...fxForm, direction: e.target.value })}>
                <MenuItem value="In">وارد</MenuItem>
                <MenuItem value="Out">صادر</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth type="number" label="المبلغ" value={fxForm.amount}
                onChange={(e) => setFxForm({ ...fxForm, amount: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth type="number" label="السعر (ليرة)" value={fxForm.rate}
                onChange={(e) => setFxForm({ ...fxForm, rate: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth select label="الحساب المقابل" value={fxForm.counter}
                onChange={(e) => setFxForm({ ...fxForm, counter: e.target.value })}>
                <MenuItem value="4101">4101 إيرادات المبيعات</MenuItem>
                <MenuItem value="4103">4103 إيرادات الاشتراكات</MenuItem>
                <MenuItem value="1201">1201 المخزون السلعي</MenuItem>
                <MenuItem value="2101">2101 الموردون</MenuItem>
                <MenuItem value="1101">1101 الصندوق / النقدية</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={fxForm.notes}
                onChange={(e) => setFxForm({ ...fxForm, notes: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <Alert severity="info">
                تُرحَّل {lira((Number(fxForm.amount) || 0) * (Number(fxForm.rate) || 0))}
                ({(Number(fxForm.amount) || 0).toLocaleString()} {fxForm.currency} @ {(Number(fxForm.rate) || 0).toLocaleString()})
              </Alert>
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setFxOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitFx} disabled={!Number(fxForm.amount)}>حفظ وترحيل</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={moveOpen} onClose={() => setMoveOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>حركة يدوية</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12}>
              <TextField fullWidth select label="الصندوق" value={moveForm.cashBoxId}
                onChange={(e) => setMoveForm({ ...moveForm, cashBoxId: e.target.value })}>
                {boxes.map((b) => (
                  <MenuItem key={b.id} value={b.id}>
                    {b.name} — {currencyLabel(boxCurrency(b))} · {Number(b.balance).toLocaleString()} {currencySymbol(boxCurrency(b))}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth select label="الاتجاه" value={moveForm.direction}
                onChange={(e) => setMoveForm({ ...moveForm, direction: e.target.value })}>
                <MenuItem value="In">وارد</MenuItem>
                <MenuItem value="Out">صادر</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth type="number"
                label={`المبلغ (${currencySymbol(boxCurrency(moveBox))})`}
                value={moveForm.amount}
                onChange={(e) => setMoveForm({ ...moveForm, amount: e.target.value })}
                helperText="المبلغُ بعملةِ الصندوق نفسه، والدفترُ يُقيّمه لحظةَ الحفظ" />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={moveForm.notes}
                onChange={(e) => setMoveForm({ ...moveForm, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setMoveOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitMove}>حفظ</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={transferOpen} onClose={() => setTransferOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>تحويل بين الصناديق</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12}>
              <TextField fullWidth select label="من صندوق" value={transferForm.fromCashBoxId}
                onChange={(e) => setTransferForm({ ...transferForm, fromCashBoxId: e.target.value })}>
                {boxes.map((b) => (
                  <MenuItem key={b.id} value={b.id}>
                    {b.name} — {ownerOf(b).label} · {currencyLabel(boxCurrency(b))}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth select label="إلى صندوق" value={transferForm.toCashBoxId}
                onChange={(e) => setTransferForm({ ...transferForm, toCashBoxId: e.target.value })}>
                {boxes.map((b) => (
                  <MenuItem key={b.id} value={b.id}
                    disabled={!!transferFrom && boxCurrency(b) !== boxCurrency(transferFrom)}>
                    {b.name} — {ownerOf(b).label} · {currencyLabel(boxCurrency(b))}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth type="number"
                label={`المبلغ (${currencySymbol(boxCurrency(transferFrom))})`} value={transferForm.amount}
                onChange={(e) => setTransferForm({ ...transferForm, amount: e.target.value })} />
            </Grid>
            {transferClash && (
              <Grid item xs={12}>
                <Alert severity="warning">
                  لا يُحوَّل المال بين صندوقين بعملتين مختلفتين — اجعل الطرفَين بالليرة أو بالدولار،
                  وحرِّك الفرق بحركةِ صرفٍ مستقلة من «حركات العملات».
                </Alert>
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={transferForm.notes}
                onChange={(e) => setTransferForm({ ...transferForm, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setTransferOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitTransfer} disabled={transferClash}>تحويل</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={auditOpen} onClose={() => setAuditOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>أرصدةُ الصناديقِ مقابلَ حركاتِها</DialogTitle>
        <DialogContent>
          {auditMessage && (
            <Alert severity={auditDrift > 0 ? 'warning' : 'info'} sx={{ mb: 2 }}>{auditMessage}</Alert>
          )}
          {auditBusy ? (
            <Box textAlign="center" p={3}><CircularProgress /></Box>
          ) : (
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>الصندوق</TableCell>
                  <TableCell align="right">المحفوظ</TableCell>
                  <TableCell align="right">مجموعُ الحركاتِ</TableCell>
                  <TableCell align="right">الفرق</TableCell>
                  <TableCell>الحالُ</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {auditRows.map((r) => (
                  <TableRow key={r.boxId}>
                    <TableCell>{r.name} <Typography component="span" variant="caption">({r.code})</Typography></TableCell>
                    <TableCell align="right">{Number(r.stored || 0).toLocaleString()} {currencySymbol(r.currency)}</TableCell>
                    <TableCell align="right">
                      {r.computed === null || r.computed === undefined
                        ? 'لم تُحسَبْ'
                        : `${Number(r.computed).toLocaleString()} ${currencySymbol(r.currency)}`}
                    </TableCell>
                    <TableCell align="right">{r.delta ? Number(r.delta).toLocaleString() : '—'}</TableCell>
                    <TableCell>
                      <Chip size="small" color={r.state === 'سليم' ? 'success' : r.state === 'منحرف' ? 'error' : 'default'}
                        label={r.state} />
                      {r.note && <Typography variant="caption" display="block">{r.note}</Typography>}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setAuditOpen(false)}>إغلاق</Button>
          <Button onClick={() => runAudit(false)} disabled={auditBusy}>إعادةُ القراءةِ</Button>
          <Button variant="contained" color="warning" disabled={auditBusy || auditDrift === 0}
            onClick={() => runAudit(true)}>
            تصحيحُ الأرصدةِ المحفوظةِ
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
