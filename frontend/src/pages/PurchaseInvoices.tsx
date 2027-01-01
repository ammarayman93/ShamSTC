import { useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress,
  Table, TableHead, TableRow, TableCell, TableBody, Chip, IconButton,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, Divider, Tooltip,
} from '@mui/material';
import { Add, Refresh, Delete, Visibility, Print, ContentCopy } from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import {
  CURRENCIES, CHANNELS, settleChoices, currencyLabel, currencySymbol, boxCurrency, channelLabel,
  walletTarget, isForeign, amount, dualValue, lira, priced, LINE_SNAPSHOT_MISSING, useLatestRate,
  useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT,
} from '../services/money';
import PriceMirror from '../components/PriceMirror';
import DeleteReasonDialog, { type DeletionTarget } from '../components/DeleteReasonDialog';
import { printHtml, receiptHtml, type PaperWidth } from '../services/printing';

interface Line {
  productId: string;
  quantity: string;
  unitCost: string;
}

export default function PurchaseInvoices() {
  const ask = useConfirm();
  const { user } = useAuth();
  const [list, setList] = useState<any[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [materials, setMaterials] = useState<any[]>([]);
  const [cashBoxes, setCashBoxes] = useState<any[]>([]);
  const [createOpen, setCreateOpen] = useState(false);
  const [viewOpen, setViewOpen] = useState(false);
  const [detail, setDetail] = useState<any>(null);
  const [deletion, setDeletion] = useState<DeletionTarget | null>(null);

  const [form, setForm] = useState({
    invoiceNumber: '',
    supplierName: '',
    supplierPhone: '',
    tax: '0',
    discount: '0',
    paymentStatus: 'Paid',
    paidAmount: '',
    cashBoxId: '',
    notes: '',
    currency: 'USD',
    exchangeRate: '',
    paymentChannel: 'Cash',
    paymentReference: '',
    settlementCurrency: 'SYP',
    settlementRate: '',
  });
  const [lines, setLines] = useState<Line[]>([{ productId: '', quantity: '1', unitCost: '0' }]);

  const { rate: latestRate, loading: rateLoading } = useLatestRate(form.currency);
  // الصندوقُ المختار هو الجيبُ المدفوعُ منه: تسويةٌ بعملةٍ غيرِ عملتِه يرفضها الخادم،
  // فتُرسل عملتُه هو حين يكون الموظّف قد سمّاه.
  const selectedBox = cashBoxes.find((b) => String(b.id) === String(form.cashBoxId));
  const settleCur = selectedBox ? boxCurrency(selectedBox) : form.settlementCurrency;
  const { rate: settleRate } = useLatestRate(settleCur);
  // السعرُ يُقرَأُ من الدفترِ ويُعرضُ، ولا يُحرَّرُ إلا بيدٍ تسمّي رمزَها: فمن لا يملكُ
  // «cashboxes.rate.override» يُرسَلُ لهُ سعرُ الدفترِ لا رقمٌ كتبَهُ المتصفّحُ.
  const maySetRate = useRateAuthority();

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/purchase-invoices', { params: { page, pageSize: 20 } });
      const p = res.data?.data ?? res.data;
      setList(p?.data ?? []);
      setTotal(p?.total ?? 0);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحميل');
    } finally {
      setLoading(false);
    }
  };

  const loadLookups = async () => {
    const [m, c] = await Promise.all([
      api.get('/materials', { params: { pageSize: 200 } })
        .then((r) => { noteRead('المواد'); return r; })
        .catch((err) => { noteUnread('المواد', err); return null; }),
      api.get('/cash-boxes')
        .then((r) => { noteRead('الصناديق'); return r; })
        .catch((err) => { noteUnread('الصناديق', err); return null; }),
    ]);
    const md = m?.data?.data?.data ?? m?.data?.data ?? [];
    setMaterials(Array.isArray(md) ? md : []);
    const cd = c?.data?.data ?? c?.data ?? [];
    const boxes = Array.isArray(cd) ? cd : [];
    setCashBoxes(boxes);
  };

  useEffect(() => { load(); loadLookups(); }, [page]);

  // الصندوق الافتراضي: عهدة المنفّذ إن كانت له عهدة نشطة (الليرة أولاً لمطابقة
  // عملة التسوية الافتراضية)، وإلا صندوق المشتريات العام كما كان.
  useEffect(() => {
    if (cashBoxes.length === 0) return;
    setForm((f) => {
      if (f.cashBoxId) return f;
      const mine = cashBoxes.find((x: any) => user?.id != null && x.custodianUserId === user.id && boxCurrency(x) === (f.settlementCurrency || 'SYP'))
        || cashBoxes.find((x: any) => user?.id != null && x.custodianUserId === user.id);
      const pur = cashBoxes.find((x: any) => x.code === 'PUR');
      const pick = mine || pur;
      return pick ? { ...f, cashBoxId: String(pick.id) } : f;
    });
  }, [cashBoxes, user]);

  const subTotal = lines.reduce((s, l) => s + (Number(l.quantity) || 0) * (Number(l.unitCost) || 0), 0);
  const grand = Math.max(0, subTotal + (Number(form.tax) || 0) - (Number(form.discount) || 0));

  // سعرُ المستند يُدوَّن معه لا بسعر اليوم، وإلا تغيّر رقمُ فاتورةٍ قديمة بتغيّر السوق.
  const rateInput = form.exchangeRate !== '' ? form.exchangeRate : (latestRate ? String(latestRate) : '');
  const rate = Number(rateInput) || 0;
  const grandBase = isForeign(form.currency) ? grand * rate : grand;
  const noRate = isForeign(form.currency) && !rateLoading && rate === 0;

  // تكلفةُ الرفّ قد تكون ليرةً أو دولاراً (بحسب بطاقة المادة)، فإذا بدّل الموظّف
  // عملةَ الفاتورة وبقيت التكلفة كما نُسخَت من قائمةٍ بعملةٍ أخرى صار الراوترُ بمئةٍ
  // وعشرين ألف دولارٍ أو بعشرة آلاف ليرة. التحذيرُ يعدّ الأسطرَ المأخوذة حرفياً
  // من قائمةٍ بعملةٍ مختلفة، والتحويلُ لا يحدث إلا بنقرةٍ صريحة.
  const isShelfCost = (l: Line) => {
    if (!l.productId) return false;
    const m = materials.find((x) => String(x.id) === String(l.productId));
    if (!m || Number(m.costPrice) <= 0) return false;
    const mCur = (m.priceCurrency || 'SYP').toUpperCase();
    const fCur = (form.currency || 'SYP').toUpperCase();
    return mCur !== fCur && Number(l.unitCost) === Number(m.costPrice);
  };
  const shelfLines = lines.filter(isShelfCost);
  const convertShelfCosts = () =>
    setLines((prev) => prev.map((l) => {
      if (!isShelfCost(l)) return l;
      const m = materials.find((x) => String(x.id) === String(l.productId));
      const mCur = (m.priceCurrency || 'SYP').toUpperCase();
      const fCur = (form.currency || 'SYP').toUpperCase();
      // USD → SYP: × rate. SYP → USD: ÷ rate.
      const converted = mCur === 'USD' && fCur === 'SYP'
        ? Number(l.unitCost) * rate
        : mCur === 'SYP' && fCur === 'USD'
          ? Number(l.unitCost) / rate
          : Number(l.unitCost);
      return { ...l, unitCost: String(Math.round(converted * 100) / 100) };
    }));

  const save = async () => {
    try {
      await api.post('/purchase-invoices', {
        invoiceNumber: form.invoiceNumber || null,
        supplierName: form.supplierName,
        supplierPhone: form.supplierPhone || null,
        tax: Number(form.tax) || 0,
        discount: Number(form.discount) || 0,
        paymentStatus: form.paymentStatus,
        paidAmount: form.paymentStatus === 'Partial' ? Number(form.paidAmount) || 0 : null,
        cashBoxId: form.cashBoxId ? Number(form.cashBoxId) : null,
        notes: form.notes || null,
        currency: form.currency,
        // صفرٌ = لا يُرسل: الخادم يجلب آخر سعرٍ مسجَّل، فلا يُرحَّل مستندٌ بتقييمٍ خمّنه المتصفّح.
        ...(isForeign(form.currency) && rate > 0 ? { exchangeRate: rate } : {}),
        paymentChannel: form.paymentChannel,
        paymentReference: form.paymentReference || null,
        settlementCurrency: settleCur || null,
        settlementRate: Number(form.settlementRate) || null,
        items: lines.filter((l) => l.productId).map((l) => ({
          productId: Number(l.productId),
          quantity: Number(l.quantity),
          unitCost: Number(l.unitCost),
        })),
      });
      setSuccess('تم حفظ فاتورة المشتريات');
      setCreateOpen(false);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    }
  };

  const view = async (id: number) => {
    try {
      const res = await api.get(`/purchase-invoices/${id}`);
      setDetail(res.data?.data ?? res.data);
      setViewOpen(true);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل العرض');
    }
  };

  const printRow = async (id: number, width: PaperWidth) => {
    try {
      const res = await api.get(`/purchase-invoices/${id}`);
      receiptOf(res.data?.data ?? res.data, width);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت الطباعة');
    }
  };

  // تكرارُ فاتورة مورّدٍ يتكرّر أسبوعياً بلا إعادة كتابة أسطر: تبقى التكلفةُ كما حُفظت،
  // ويُترَك الرقمُ فارغاً ليولّده الخادم، والمرجعُ الدفعيّ لا يُنسح من سندٍ سابق.
  const duplicate = () => {
    if (!detail) return;
    setForm({
      invoiceNumber: '',
      supplierName: detail.supplierName || '',
      supplierPhone: detail.supplierPhone || '',
      tax: String(detail.tax || 0),
      discount: String(detail.discount || 0),
      paymentStatus: 'Paid',
      paidAmount: '',
      cashBoxId: detail.cashBoxId ? String(detail.cashBoxId) : form.cashBoxId,
      notes: '',
      currency: detail.currency || 'SYP',
      // النسخةُ تُكرِّرُ البضاعةَ لا سوقَها: سعرُ المستندِ القديمِ رقمٌ في الطلبِ، فمن لا
      // يملكُ رمزَ التسعيرِ يُترَكُ ليأخذَ الخادمُ سعرَ الدفترِ يومَ التنفيذِ.
      exchangeRate: maySetRate && detail.exchangeRate && detail.currency !== 'SYP' ? String(detail.exchangeRate) : '',
      paymentChannel: detail.paymentChannel || 'Cash',
      paymentReference: '',
      settlementCurrency: detail.settlementCurrency || 'SYP',
      settlementRate: maySetRate && detail.settlementRate ? String(detail.settlementRate) : '',
    });
    const copied = (detail.items || []).map((it: any) => ({
      productId: String(it.productId), quantity: String(it.quantity), unitCost: String(it.unitCost),
    }));
    setLines(copied.length ? copied : [{ productId: '', quantity: '1', unitCost: '0' }]);
    setViewOpen(false);
    setCreateOpen(true);
  };

  const erase = async (id: number, reason?: string) => {
    try {
      await api.delete(`/purchase-invoices/${id}${reason ? `?reason=${encodeURIComponent(reason)}` : ''}`);
      setSuccess('تم الحذف');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  // الاستلامُ الذي دفعَ جزئياً خلَّفَ قيدَ موردونَ وحركةَ صندوقٍ، فمحوُهُ بضغطَةِ زرٍّ
  // يُسقطُ الدفترَ كلَّهُ. المسودّةُ البكرُ تذهبُ بتأكيدٍ واحدٍ، والمرحَّلةُ تنتظرُ
  // سبباً يُنسبُ لصاحبِهِ لأنَّ الخادمَ يرفضُ بلاهُ.
  const remove = async (row: any) => {
    if (!row.hasLedgerEffect) {
      if (await ask('حذف الفاتورة وعكس الكميات؟', { danger: true })) await erase(row.id);
      return;
    }
    setDeletion({ id: row.id, number: row.invoiceNumber });
  };

  const statusColor = (s: string) =>
    s === 'Paid' ? 'success' : s === 'Partial' ? 'warning' : 'default';

  // الطباعةُ ممّا حُفظ لا ممّا على الشاشة: الأسعارُ وقتَ الشراء لا أسعارَ اليوم،
  // والمجمَعُ الليري يظهر تحت الأجنبي لأن الدفاترَ كلَّها بالليرة.
  const receiptOf = (d: any, width: PaperWidth) => printHtml(receiptHtml({
    title: 'فاتورة مشتريات',
    number: d.invoiceNumber,
    date: new Date(d.date).toLocaleString('ar-EG'),
    partyLabel: 'المورد',
    party: d.supplierName,
    phone: d.supplierPhone,
    lines: (d.items || []).map((it: any) => ({
      name: `${it.productCode ? `${it.productCode} — ` : ''}${it.productName}`,
      qty: Number(it.quantity), price: Number(it.unitCost), total: Number(it.lineTotal),
    })),
    subTotal: Number(d.subTotal ?? 0), tax: Number(d.tax ?? 0), discount: Number(d.discount ?? 0),
    grand: Number(d.total ?? 0), paid: Number(d.paidAmount ?? 0),
    currency: d.currency, rate: Number(d.exchangeRate ?? 0), base: Number(d.totalBase ?? 0),
    channelLabel: d.paymentChannel && d.paymentChannel !== 'Cash'
      ? (d.paymentChannelLabel || channelLabel(d.paymentChannel)) : undefined,
    reference: d.paymentReference,
    cashBox: d.cashBoxName,
    notes: d.notes,
    settle: d.settlementCurrency && d.settlementCurrency !== 'SYP'
      ? { currency: d.settlementCurrency, rate: d.settlementRate, amount: d.settlementAmount }
      : undefined,
  }), width);

  const statusLabel = (s: string) =>
    s === 'Paid' ? 'مدفوع' : s === 'Partial' ? 'جزئي' : 'غير مدفوع';

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" mb={3}>
        <Typography variant="h4" fontWeight={700}>فواتير المشتريات</Typography>
        <Box display="flex" gap={1}>
          <IconButton onClick={load}><Refresh /></IconButton>
          <Button variant="contained" startIcon={<Add />} onClick={() => {
            setLines([{ productId: '', quantity: '1', unitCost: '0' }]);
            setCreateOpen(true);
          }}>فاتورة جديدة</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Paper sx={{ borderRadius: 3 }}>
        {loading ? <Box p={4} textAlign="center"><CircularProgress /></Box> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الرقم</TableCell>
                <TableCell>المورد</TableCell>
                <TableCell>التاريخ</TableCell>
                <TableCell align="right">الإجمالي</TableCell>
                <TableCell>العملة</TableCell>
                <TableCell>الدفع</TableCell>
                <TableCell>الصندوق</TableCell>
                <TableCell>المنفّذ</TableCell>
                <TableCell>بنود</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {list.length === 0 ? (
                <TableRow><TableCell colSpan={10} align="center">لا توجد فواتير</TableCell></TableRow>
              ) : list.map((r) => (
                <TableRow key={r.id} hover>
                  <TableCell>{r.invoiceNumber}</TableCell>
                  <TableCell>{r.supplierName}</TableCell>
                  <TableCell>{new Date(r.date).toLocaleDateString('ar-EG')}</TableCell>
                  <TableCell align="right">{Number(r.total).toLocaleString()}</TableCell>
                  {/* غيرُ الليرة يُعلَّم بشارة؛ والأسطر الليرية تبقى بعرضها بلا زيادة. */}
                  <TableCell sx={{ width: 1, whiteSpace: 'nowrap' }}>
                    {isForeign(r.currency) && (
                      <Tooltip title={r.exchangeRate ? `سعر الصرف: ${amount(r.exchangeRate)}` : 'بلا سعرٍ مسجَّل'}>
                        <Chip size="small" variant="outlined" label={r.currency} />
                      </Tooltip>
                    )}
                  </TableCell>
                  <TableCell><Chip size="small" color={statusColor(r.paymentStatus) as any} label={statusLabel(r.paymentStatus)} /></TableCell>
                  <TableCell>{r.cashBoxName || '—'}</TableCell>
                  <TableCell>{r.createdByName || '—'}</TableCell>
                  <TableCell>{r.itemsCount}</TableCell>
                  <TableCell align="center">
                    <IconButton size="small" title="عرض الفاتورة" onClick={() => view(r.id)}><Visibility fontSize="small" /></IconButton>
                    <Tooltip title="طباعة الإيصال">
                      <IconButton size="small" onClick={() => printRow(r.id, '80mm')}><Print fontSize="small" /></IconButton>
                    </Tooltip>
                    <IconButton
                      size="small"
                      color="error"
                      title={r.hasLedgerEffect ? 'فاتورةٌ مرحَّلةٌ: حذفٌ بمسؤوليَّةٍ' : 'حذف'}
                      onClick={() => remove(r)}
                    ><Delete fontSize="small" /></IconButton>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <Box p={2} display="flex" justifyContent="space-between">
          <Typography variant="body2">الإجمالي: {total}</Typography>
          <Box>
            <Button disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>السابق</Button>
            <Button disabled={page * 20 >= total} onClick={() => setPage((p) => p + 1)}>التالي</Button>
          </Box>
        </Box>
      </Paper>

      {/* إنشاء */}
      <Dialog open={createOpen} onClose={() => setCreateOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>فاتورة مشتريات جديدة</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={4}><TextField fullWidth label="رقم الفاتورة" value={form.invoiceNumber} onChange={(e) => setForm({ ...form, invoiceNumber: e.target.value })} helperText="فارغ = تلقائي" /></Grid>
            <Grid item xs={5}><TextField fullWidth required label="المورد" value={form.supplierName} onChange={(e) => setForm({ ...form, supplierName: e.target.value })} /></Grid>
            <Grid item xs={3}><TextField fullWidth label="هاتف المورد" value={form.supplierPhone} onChange={(e) => setForm({ ...form, supplierPhone: e.target.value })} /></Grid>

            <Grid item xs={4}>
              <TextField fullWidth select label="العملة" value={form.currency}
                onChange={(e) => setForm({ ...form, currency: e.target.value, exchangeRate: '' })}>
                {CURRENCIES.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth select label="طريقة الدفع" value={form.paymentChannel} onChange={(e) => setForm({ ...form, paymentChannel: e.target.value })}
                helperText={walletTarget(form.paymentChannel, form.currency)}>
                {CHANNELS.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            </Grid>
            {isForeign(form.currency) && (
              <Grid item xs={4}>
                <TextField fullWidth type="number" label="سعر الصرف" value={rateInput}
                  disabled={!maySetRate}
                  onChange={(e) => setForm({ ...form, exchangeRate: e.target.value })}
                  error={noRate}
                  helperText={noRate
                    ? (maySetRate
                      ? `لا سعرٍ مسجَّلٍ لـ${form.currency} — أعدّه أو سجّّله من شاشة الصناديق`
                      : MISSING_BOOKED_RATE_HINT)
                    : (maySetRate
                      ? 'من آخر سعرٍ مسجَّل — عدّله إن كان سعر صفقتك غير ذلك'
                      : BOOKED_RATE_HINT)} />
              </Grid>
            )}

            {shelfLines.length > 0 && (
              <Grid item xs={12}>
                <Alert severity="error" sx={{ py: 0.25 }}
                  action={
                    <Button color="inherit" size="small" disabled={rate <= 0} onClick={convertShelfCosts}>
                      حوّل الأسعار
                    </Button>
                  }>
                  {`${shelfLines.length} ${shelfLines.length === 1 ? 'سطرٌ' : 'أسطرٌ'} ما زالت تكلفتها بعملةِ قائمة المادة`}
                  {rate > 0
                    ? ` — إن كان المقصود شراؤها بـ${form.currency} فالثمنُ يُحوَّل بسعر ${amount(rate)}`
                    : ' — سجّل سعر الصرف ثم اضغط التحويل'}
                </Alert>
              </Grid>
            )}

            {lines.map((line, idx) => (
              <Grid item xs={12} key={idx} container spacing={1}>
                <Grid item xs={5}>
                  <TextField fullWidth select label="المادة" value={line.productId}
                    onChange={(e) => {
                      const v = e.target.value;
                      const mat = materials.find((m) => m.id === Number(v));
                      const next = [...lines];
                      next[idx] = {
                        ...next[idx],
                        productId: v,
                        unitCost: mat ? String(mat.costPrice ?? 0) : next[idx].unitCost,
                      };
                      setLines(next);
                    }}>
                    {materials.map((m) => (
                      <MenuItem key={m.id} value={String(m.id)}>{m.code ? `${m.code} — ` : ''}{m.name}</MenuItem>
                    ))}
                  </TextField>
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth type="number" label="الكمية" value={line.quantity}
                    onChange={(e) => { const n = [...lines]; n[idx].quantity = e.target.value; setLines(n); }} />
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth type="number" label="التكلفة" value={line.unitCost}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' && idx === lines.length - 1) {
                        e.preventDefault();
                        setLines([...lines, { productId: '', quantity: '1', unitCost: '0' }]);
                      }
                    }}
                    onChange={(e) => { const n = [...lines]; n[idx].unitCost = e.target.value; setLines(n); }} />
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth label={`الإجمالي (${currencySymbol(form.currency)})`} value={amount((Number(line.quantity) || 0) * (Number(line.unitCost) || 0))} InputProps={{ readOnly: true }} />
                </Grid>
                <Grid item xs={1}>
                  <Button color="error" disabled={lines.length <= 1} onClick={() => setLines(lines.filter((_, i) => i !== idx))}>حذف</Button>
                </Grid>
              </Grid>
            ))}

            <Grid item xs={12}>
              <Button onClick={() => setLines([...lines, { productId: '', quantity: '1', unitCost: '0' }])}>+ بند</Button>
            </Grid>

            <Grid item xs={12}><Divider /></Grid>
            <Grid item xs={3}><TextField fullWidth type="number" label="ضريبة" value={form.tax} onChange={(e) => setForm({ ...form, tax: e.target.value })} /></Grid>
            <Grid item xs={3}><TextField fullWidth type="number" label="خصم" value={form.discount} onChange={(e) => setForm({ ...form, discount: e.target.value })} /></Grid>
            <Grid item xs={3}><TextField fullWidth label={`المجموع (${currencySymbol(form.currency)})`} value={amount(grand)} InputProps={{ readOnly: true }} /></Grid>
            <Grid item xs={3}>
              <TextField fullWidth select label="حالة الدفع" value={form.paymentStatus} onChange={(e) => setForm({ ...form, paymentStatus: e.target.value })}>
                <MenuItem value="Paid">مدفوع</MenuItem>
                <MenuItem value="Partial">جزئي</MenuItem>
                <MenuItem value="Unpaid">غير مدفوع</MenuItem>
              </TextField>
            </Grid>
            {isForeign(form.currency) && rate > 0 && (
              <Grid item xs={12}>
                <Typography variant="body2" color="text.secondary">{dualValue(grand, grandBase, form.currency)}</Typography>
              </Grid>
            )}
            {form.paymentStatus === 'Partial' && (
              <Grid item xs={4}><TextField fullWidth type="number" label="المبلغ المدفوع" value={form.paidAmount} onChange={(e) => setForm({ ...form, paidAmount: e.target.value })} /></Grid>
            )}
            <Grid item xs={4}>
              <TextField fullWidth select label="الصندوق" value={form.cashBoxId} onChange={(e) => setForm({ ...form, cashBoxId: e.target.value })}
                helperText={user?.id != null && cashBoxes.some((b) => b.custodianUserId === user.id)
                  ? 'الافتراضي عهدتك، ويُسجَّل المنفّذ على الفاتورة.'
                  : 'يُسجَّل المنفّذ على الفاتورة.'}>
                {cashBoxes.map((b) => <MenuItem key={b.id} value={b.id}>{b.name} — {currencySymbol(boxCurrency(b))}</MenuItem>)}
              </TextField>
            </Grid>
            {(() => {
              // من سمّى الصندوق فقد سمّى الجيب: لا يُسأل عن عملة التسوية وإلا خالف
              // عملتَه فرُفض الحفظ بعد الضغط.
              const needsSettle = (settleCur || 'SYP').toUpperCase() !== (form.currency || 'SYP').toUpperCase();
              return needsSettle ? (
                <>
                  <Grid item xs={2}>
                    <TextField fullWidth select label="تسوية بـ" value={settleCur} disabled={!!selectedBox}
                      onChange={(e) => setForm({ ...form, settlementCurrency: e.target.value, settlementRate: '' })}
                      helperText={selectedBox ? 'عملةُ الصندوق المختار' : 'اترك الصندوق فارغاً ليُختار جيبُ هذه العملة'}>
                      {settleChoices(settleCur).map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
                    </TextField>
                  </Grid>
                  {isForeign(settleCur) && (
                    <Grid item xs={2}>
                      <TextField fullWidth type="number" label="سعر التسوية" value={form.settlementRate}
                        disabled={!maySetRate}
                        onChange={(e) => setForm({ ...form, settlementRate: e.target.value })}
                        placeholder={settleRate ? String(settleRate) : ''}
                        helperText={maySetRate
                          ? (settleRate ? 'من آخر سعرٍ مسجَّل' : 'لا سعرٌ مسجَّل')
                          : (settleRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
                    </Grid>
                  )}
                </>
              ) : null;
            })()}
            {form.paymentChannel !== 'Cash' && (
              <Grid item xs={4}>
                <TextField fullWidth label="مرجع التحويل" value={form.paymentReference}
                  onChange={(e) => setForm({ ...form, paymentReference: e.target.value })}
                  helperText="رقم عملية الشام كاش أو رقم التحويل" />
              </Grid>
            )}
            <Grid item xs={12}><TextField fullWidth label="ملاحظات" value={form.notes} onChange={(e) => setForm({ ...form, notes: e.target.value })} /></Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCreateOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={save}>حفظ الفاتورة</Button>
        </DialogActions>
      </Dialog>

      {/* عرض */}
      <Dialog open={viewOpen} onClose={() => setViewOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>فاتورة {detail?.invoiceNumber}</DialogTitle>
        <DialogContent>
          {detail && (
            <Box>
              <Typography>المورد: {detail.supplierName}</Typography>
              <Typography>التاريخ: {new Date(detail.date).toLocaleString('ar-EG')}</Typography>
              <Typography>العملة: {currencyLabel(detail.currency)}{isForeign(detail.currency) ? ` (${detail.currency})` : ''}</Typography>
              <Typography>الإجمالي: {priced(detail.total, detail.currency)}</Typography>
              {isForeign(detail.currency) && (
                <>
                  <Typography>سعر الصرف: {priced(detail.exchangeRate, 'SYP')}</Typography>
                  <Typography>الإجمالي بالليرة: {lira(detail.totalBase)}</Typography>
                </>
              )}
              <Typography>الدفع: {statusLabel(detail.paymentStatus)} ({Number(detail.paidAmount).toLocaleString()})</Typography>
              <Typography>الصندوق: {detail.cashBoxName || '—'}</Typography>
              <Typography>المنفّذ: {detail.createdByName || '—'}</Typography>
              {(detail.paymentChannel && detail.paymentChannel !== 'Cash') || detail.paymentReference ? (
                <Typography>
                  طريقة الدفع: {detail.paymentChannelLabel || channelLabel(detail.paymentChannel)}
                  {detail.paymentReference ? ` — المرجع: ${detail.paymentReference}` : ''}
                </Typography>
              ) : null}
              <Table size="small" sx={{ mt: 2 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>المادة</TableCell>
                    <TableCell align="right">كمية</TableCell>
                    <TableCell align="right">تكلفة</TableCell>
                    <TableCell align="right">إجمالي</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {/* التكلفةُ تُقرَأُ بعملةِ الفاتورةِ، وتحتَها ليرةُ السطرِ كما وُقِّعَت
                      ساعةَ الشراءِ. سوقُ اليومِ لا يُعادُ به تقييمُ سطرٍ قديمٍ: الفاتورةُ
                      التي دُفِعَت على ١٢٠٠٠ تبقى ١٢٠٠٠، وإلا كذَبَ دفترُ المخزونِ كلَّ صباحٍ. */}
                  {(detail.items || []).map((it: any) => (
                    <TableRow key={it.id}>
                      <TableCell>{it.productCode ? `${it.productCode} — ` : ''}{it.productName}</TableCell>
                      <TableCell align="right">{it.quantity}</TableCell>
                      <TableCell align="right">
                        <PriceMirror
                          price={it.unitCost}
                          currency={detail.currency}
                          liraValue={it.priceSyp}
                          exchangeRate={it.exchangeRate}
                          missing={LINE_SNAPSHOT_MISSING}
                        />
                      </TableCell>
                      <TableCell align="right">{priced(it.lineTotal, detail.currency)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          {detail && (
            <>
              <Button startIcon={<Print />} onClick={() => receiptOf(detail, '80mm')}>إيصال 80mm</Button>
              <Button startIcon={<Print />} onClick={() => receiptOf(detail, 'a4')}>A4</Button>
              <Button startIcon={<ContentCopy />} onClick={duplicate}>تكرار</Button>
            </>
          )}
          <Button onClick={() => setViewOpen(false)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      <DeleteReasonDialog
        target={deletion}
        partyLabel="المورد"
        onCancel={() => setDeletion(null)}
        onConfirm={async (id, reason) => { setDeletion(null); await erase(id, reason); }}
      />
    </Box>
  );
}
