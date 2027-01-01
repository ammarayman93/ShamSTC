import { useEffect, useRef, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress,
  Table, TableHead, TableRow, TableCell, TableBody, Chip, IconButton, Tooltip,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, Divider,
} from '@mui/material';
import { Add, Refresh, Delete, Visibility, Print, ContentCopy, QrCodeScanner } from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import BarcodeScanner from '../components/BarcodeScanner';
import DeleteReasonDialog, { type DeletionTarget } from '../components/DeleteReasonDialog';
import { CURRENCIES, CHANNELS, settleChoices, currencySymbol, boxCurrency, channelLabel, walletTarget, isForeign, amount, lira, priced, LINE_SNAPSHOT_MISSING, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT } from '../services/money';
import PriceMirror from '../components/PriceMirror';
import { printHtml, receiptHtml } from '../services/printing';

interface Line {
  productId: string;
  quantity: string;
  unitPrice: string;
}

const blankLine = (): Line => ({ productId: '', quantity: '1', unitPrice: '0' });

export default function SalesInvoices() {
  const ask = useConfirm();
  const [list, setList] = useState<any[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [materials, setMaterials] = useState<any[]>([]);
  const [clients, setClients] = useState<any[]>([]);
  const [cashBoxes, setCashBoxes] = useState<any[]>([]);
  const [createOpen, setCreateOpen] = useState(false);
  const [viewOpen, setViewOpen] = useState(false);
  const [detail, setDetail] = useState<any>(null);
  const [deletion, setDeletion] = useState<DeletionTarget | null>(null);

  const [form, setForm] = useState({
    invoiceNumber: '',
    clientId: '',
    clientName: '',
    clientPhone: '',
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
  const [lines, setLines] = useState<Line[]>([blankLine()]);
  const [scan, setScan] = useState('');
  const [scanBusy, setScanBusy] = useState(false);
  const [scanOpen, setScanOpen] = useState(false);
  const scanRef = useRef<HTMLInputElement | null>(null);
  const { rate: latestRate } = useLatestRate(form.currency);
  // الصندوقُ المختار هو الجيبُ المدفوعُ منه، فمن يختار صندوقاً ويُرسل تسويةً بعملةٍ
  // غيره يرفضها الخادم بعد الضغط. الشاشةُ تُرسل عملةَ الجيبِ الذي سمّاه الموظّف.
  const selectedBox = cashBoxes.find((b) => String(b.id) === String(form.cashBoxId));
  const settleCur = selectedBox ? boxCurrency(selectedBox) : form.settlementCurrency;
  const { rate: settleRate } = useLatestRate(settleCur);
  // من لا يملكُ رمزَ التسعيرِ لا يكتبُ سعرًا: المستطيلُ للعرضِ، والقيمةُ تُرسَلُ صفرًا
  // ليأخذَ الخادمُ سعرَ الدفترِ نفسِهِ الذي تعرضُهُ الشاشةُ.
  const maySetRate = useRateAuthority();

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/sales-invoices', { params: { page, pageSize: 20 } });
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
    const [m, c, b] = await Promise.all([
      api.get('/materials', { params: { pageSize: 200 } })
        .then((r) => { noteRead('المواد'); return r; })
        .catch((err) => { noteUnread('المواد', err); return null; }),
      // /clients/options: كل الدفتر، وسقف /clients 200 صفاً لا أكثر.
      api.get('/clients/options')
        .then((r) => { noteRead('المشتركون'); return r; })
        .catch((err) => { noteUnread('المشتركون', err); return null; }),
      api.get('/cash-boxes')
        .then((r) => { noteRead('الصناديق'); return r; })
        .catch((err) => { noteUnread('الصناديق', err); return null; }),
    ]);
    const md = m?.data?.data?.data ?? m?.data?.data ?? [];
    setMaterials(Array.isArray(md) ? md : []);
    const cd = c?.data?.data ?? [];
    setClients(Array.isArray(cd) ? cd : []);
    const bd = b?.data?.data ?? b?.data ?? [];
    const boxes = Array.isArray(bd) ? bd : [];
    setCashBoxes(boxes);
    const sales = boxes.find((x: any) => x.code === 'SALES');
    if (sales) setForm((f) => ({ ...f, cashBoxId: String(sales.id) }));
  };

  useEffect(() => { load(); loadLookups(); }, [page]);

  const subTotal = lines.reduce((s, l) => s + (Number(l.quantity) || 0) * (Number(l.unitPrice) || 0), 0);
  const grand = Math.max(0, subTotal + (Number(form.tax) || 0) - (Number(form.discount) || 0));
  const rate = Number(form.exchangeRate) || Number(latestRate) || 0;
  const grandBase = isForeign(form.currency) ? grand * rate : grand;

  // سعرُ الرفِّ قد يكون ليرةً أو دولاراً (بحسب بطاقة المادة)، فإذا بدّل الموظّف
  // عملةَ الفاتورة وبقي السعرُ كما نُسخ من قائمةٍ بعملةٍ أخرى صار الراوترُ بمئةٍ
  // وعشرين ألف دولارٍ أو بعشرة آلاف ليرة. التحذيرُ يعدّ الأسطرَ المأخوذة حرفياً
  // من قائمةٍ بعملةٍ مختلفة، والتحويلُ لا يحدث إلا بنقرةٍ صريحة.
  const isShelfPrice = (l: Line) => {
    if (!l.productId) return false;
    const m = materials.find((x) => String(x.id) === String(l.productId));
    if (!m || Number(m.sellPrice) <= 0) return false;
    const mCur = (m.priceCurrency || 'SYP').toUpperCase();
    const fCur = (form.currency || 'SYP').toUpperCase();
    return mCur !== fCur && Number(l.unitPrice) === Number(m.sellPrice);
  };
  const shelfLines = lines.filter(isShelfPrice);

  const convertShelfPrices = () =>
    setLines((prev) => prev.map((l) => {
      if (!isShelfPrice(l)) return l;
      const m = materials.find((x) => String(x.id) === String(l.productId));
      const mCur = (m.priceCurrency || 'SYP').toUpperCase();
      const fCur = (form.currency || 'SYP').toUpperCase();
      // USD → SYP: × rate. SYP → USD: ÷ rate.
      const converted = mCur === 'USD' && fCur === 'SYP'
        ? Number(l.unitPrice) * rate
        : mCur === 'SYP' && fCur === 'USD'
          ? Number(l.unitPrice) / rate
          : Number(l.unitPrice);
      return { ...l, unitPrice: String(Math.round(converted * 100) / 100) };
    }));

  // المسحُ يضيف سطراً ولا يفتح بطاقة: الماسحُ يمرّ على عشر بضعفاتٍ في الدقيقة،
  // وكلُّ قفزةٍ إلى بطاقةٍ يعني يدًا على الفأرة في نهاية الطابور.
  // والكاميراُ تُمرَّر رقمَها مباشرةً، لأنَّ تمريرَ حدثِ النقرِ مكانَ الرمزِ كان
  // يجعلُ «code» كائناً ويعرضُ رسالةَ فشلٍ عن مادةٍ اسمُها [object Object].
  const scanAdd = async (codeArg?: string) => {
    const code = (codeArg ?? scan).trim();
    if (!code) return;
    setScanBusy(true);
    try {
      const res = await api.get(`/materials/by-barcode/${encodeURIComponent(code)}`);
      const m = res.data?.data ?? res.data;
      if (!m?.id) { setError(`لا مادة بالباركود «${code}»`); return; }
      // قائمةُ الموادِ محمولةٌ حدَّها 200، فمادةٌ خارجُها كانت ستُضافُ سطراً
      // بلا اسمٍ لأنَّ المستطيلَ يقرأُ منها لا من جوابِ الماسحِ وحدَهُ.
      setMaterials((prev) => (prev.some((x) => String(x.id) === String(m.id)) ? prev : [...prev, m]));
      setLines((prev) => {
        const at = prev.findIndex((l) => String(l.productId) === String(m.id));
        if (at >= 0) {
          const next = [...prev];
          next[at] = { ...next[at], quantity: String((Number(next[at].quantity) || 0) + 1) };
          return next;
        }
        const fresh: Line = { productId: String(m.id), quantity: '1', unitPrice: String(m.sellPrice ?? 0) };
        return prev.every((l) => !l.productId) ? [fresh] : [...prev, fresh];
      });
      setScan('');
      setError('');
    } catch (e: any) {
      setError(e.response?.data?.message || `لا مادة بالباركود «${code}»`);
    } finally {
      setScanBusy(false);
      scanRef.current?.focus();
    }
  };

  const save = async () => {
    try {
      await api.post('/sales-invoices', {
        invoiceNumber: form.invoiceNumber || null,
        clientId: form.clientId ? Number(form.clientId) : null,
        clientName: form.clientName || null,
        clientPhone: form.clientPhone || null,
        tax: Number(form.tax) || 0,
        discount: Number(form.discount) || 0,
        paymentStatus: form.paymentStatus,
        paidAmount: form.paymentStatus === 'Partial' ? Number(form.paidAmount) || 0 : null,
        cashBoxId: form.cashBoxId ? Number(form.cashBoxId) : null,
        notes: form.notes || null,
        currency: form.currency,
        exchangeRate: Number(form.exchangeRate) || 0,
        paymentChannel: form.paymentChannel,
        paymentReference: form.paymentReference || null,
        settlementCurrency: settleCur || null,
        settlementRate: Number(form.settlementRate) || null,
        items: lines.filter((l) => l.productId).map((l) => ({
          productId: Number(l.productId),
          quantity: Number(l.quantity),
          unitPrice: Number(l.unitPrice),
        })),
      });
      setSuccess('تم حفظ فاتورة المبيعات');
      setCreateOpen(false);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    }
  };

  const view = async (id: number) => {
    try {
      const res = await api.get(`/sales-invoices/${id}`);
      setDetail(res.data?.data ?? res.data);
      setViewOpen(true);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل العرض');
    }
  };

  const erase = async (id: number, reason?: string) => {
    try {
      await api.delete(`/sales-invoices/${id}${reason ? `?reason=${encodeURIComponent(reason)}` : ''}`);
      setSuccess('تم الحذف');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  // المسودّةُ التي لم تُخلِّفْ سطراً في الدفترِ تذهبُ بنقرةِ تأكيدٍ واحدةٍ، أمّا المرحلةُ
  // فحذفُها محوٌ للشاهدِ: لا تُبعَثُ إلا بسببٍ يُنسبُ لصاحبِهِ، لأنَّ الخادمَ يرفضُ بلاهُ
  // والرفضُ بعدَ الضغطِ رسالةُ خطأٍ لا قرارٌ يُتَّخذُ بقناعةٍ.
  const remove = async (row: any) => {
    if (!row.hasLedgerEffect) {
      if (await ask('حذف الفاتورة وإرجاع الكميات للمخزون؟', { danger: true }))
        await erase(row.id);
      return;
    }
    setDeletion({ id: row.id, number: row.invoiceNumber });
  };

  const receiptOf = (d: any, width: '80mm' | 'a4') => printHtml(receiptHtml({
    title: 'فاتورة مبيعات',
    number: d.invoiceNumber,
    date: new Date(d.date).toLocaleString('ar-EG'),
    partyLabel: 'العميل',
    party: d.clientName,
    phone: d.clientPhone,
    lines: (d.items || []).map((i: any) => ({ name: i.productName, qty: i.quantity, price: i.unitPrice, total: i.lineTotal })),
    subTotal: d.subTotal, tax: d.tax, discount: d.discount, grand: d.total, paid: d.paidAmount,
    currency: d.currency, rate: d.exchangeRate, base: d.totalBase,
    channelLabel: d.paymentChannel && d.paymentChannel !== 'Cash'
      ? (d.paymentChannelLabel || channelLabel(d.paymentChannel)) : '',
    reference: d.paymentReference, cashBox: d.cashBoxName, notes: d.notes,
    footer: d.totalBase && d.currency !== 'SYP' ? `تُحتسب الدفاترُ بالليرة: ${lira(d.totalBase)}` : '',
    settle: d.settlementCurrency && d.settlementCurrency !== 'SYP'
      ? { currency: d.settlementCurrency, rate: d.settlementRate, amount: d.settlementAmount }
      : undefined,
  }), width);

  const duplicate = async (id: number) => {
    try {
      const res = await api.get(`/sales-invoices/${id}`);
      const d = res.data?.data ?? res.data;
      setForm({
        invoiceNumber: '', clientId: d.clientId ? String(d.clientId) : '',
        clientName: d.clientName || '', clientPhone: d.clientPhone || '',
        tax: String(d.tax || 0), discount: String(d.discount || 0),
        paymentStatus: d.paymentStatus || 'Paid', paidAmount: '',
        cashBoxId: d.cashBoxId ? String(d.cashBoxId) : form.cashBoxId,
        notes: '', currency: d.currency || 'SYP',
        // ومن ينسخُ فاتورةً لا ينسخُ سوقَها: سعرُ الأمسِ رقمٌ في الطلبِ، فمن لا يملكُ
        // رمزَ التسعيرِ يُترَكُ المستطيلُ فارغًا ليقرَأَ الخادمُ سعرَ الدفترِ يومَ التنفيذِ.
        exchangeRate: maySetRate && d.exchangeRate && d.currency !== 'SYP' ? String(d.exchangeRate) : '',
        paymentChannel: d.paymentChannel || 'Cash', paymentReference: '',
        settlementCurrency: d.settlementCurrency || 'SYP',
        settlementRate: maySetRate && d.settlementRate ? String(d.settlementRate) : '',
      });
      setLines((d.items || []).map((i: any) => ({
        productId: String(i.productId), quantity: String(i.quantity), unitPrice: String(i.unitPrice),
      })));
      if (!lines.length) setLines([blankLine()]);
      setViewOpen(false);
      setCreateOpen(true);
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر تكرار الفاتورة');
    }
  };

  const statusColor = (s: string) =>
    s === 'Paid' ? 'success' : s === 'Partial' ? 'warning' : 'default';

  const statusLabel = (s: string) =>
    s === 'Paid' ? 'مدفوع' : s === 'Partial' ? 'جزئي' : 'غير مدفوع';

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" mb={3}>
        <Typography variant="h4" fontWeight={700}>فواتير المبيعات</Typography>
        <Box display="flex" gap={1}>
          <IconButton onClick={load}><Refresh /></IconButton>
          <Button variant="contained" startIcon={<Add />} onClick={() => {
            setLines([blankLine()]);
            setCreateOpen(true);
            setTimeout(() => scanRef.current?.focus(), 120);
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
                <TableCell>العميل</TableCell>
                <TableCell>التاريخ</TableCell>
                <TableCell align="right">الإجمالي</TableCell>
                <TableCell>الدفع</TableCell>
                <TableCell>الصندوق</TableCell>
                <TableCell>بنود</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {list.length === 0 ? (
                <TableRow><TableCell colSpan={8} align="center">لا توجد فواتير</TableCell></TableRow>
              ) : list.map((r) => (
                <TableRow key={r.id} hover>
                  <TableCell>{r.invoiceNumber}</TableCell>
                  <TableCell>{r.clientName || '—'}</TableCell>
                  <TableCell>{new Date(r.date).toLocaleDateString('ar-EG')}</TableCell>
                  <TableCell align="right">
                    <Tooltip title={isForeign(r.currency) ? lira(r.totalBase) : ''}>
                      <span>{Number(r.total).toLocaleString()}
                        {isForeign(r.currency) && <Chip size="small" label={r.currency} sx={{ mr: 0.5 }} />}
                        {r.paymentChannel === 'ShamCash' && <Chip size="small" color="info" label="شام كاش" sx={{ mr: 0.5 }} />}
                      </span>
                    </Tooltip>
                  </TableCell>
                  <TableCell><Chip size="small" color={statusColor(r.paymentStatus) as any} label={statusLabel(r.paymentStatus)} /></TableCell>
                  <TableCell>{r.cashBoxName || '—'}</TableCell>
                  <TableCell>{r.itemsCount}</TableCell>
                  <TableCell align="center">
                    <IconButton size="small" title="عرض الفاتورة" onClick={() => view(r.id)}><Visibility fontSize="small" /></IconButton>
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

      <Dialog open={createOpen} onClose={() => setCreateOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>فاتورة مبيعات جديدة</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={4}>
              <TextField fullWidth label="رقم الفاتورة" value={form.invoiceNumber}
                onChange={(e) => setForm({ ...form, invoiceNumber: e.target.value })} helperText="فارغ = تلقائي" />
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth select label="عميل من النظام" value={form.clientId}
                onChange={(e) => {
                  const id = e.target.value;
                  const cl = clients.find((c: any) => String(c.id) === id);
                  setForm({
                    ...form,
                    clientId: id,
                    clientName: cl?.fullName || cl?.name || form.clientName,
                    clientPhone: cl?.phone || form.clientPhone,
                  });
                }}>
                <MenuItem value="">— يدوي —</MenuItem>
                {clients.map((c: any) => (
                  <MenuItem key={c.id} value={c.id}>{c.fullName || c.name || c.username}</MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth label="اسم العميل" value={form.clientName}
                onChange={(e) => setForm({ ...form, clientName: e.target.value })} />
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth label="هاتف العميل" value={form.clientPhone}
                onChange={(e) => setForm({ ...form, clientPhone: e.target.value })} />
            </Grid>

            <Grid item xs={12}>
              <Box display="flex" gap={1} alignItems="center">
                <TextField
                  inputRef={scanRef}
                  value={scan}
                  onChange={(e) => setScan(e.target.value)}
                  onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); scanAdd(); } }}
                  placeholder="امسح باركود المادة أو اكتب رقمها ثم Enter"
                  size="small"
                  sx={{ flex: 1 }}
                  InputProps={{
                    startAdornment: scanBusy ? <CircularProgress size={18} /> : <QrCodeScanner color="action" />,
                  }}
                  helperText="الماسحُ يضيف سطراً ويرفع الكمية إن كانت المادة مذكورة"
                />
                <Tooltip title="التقاط باركود المادة بالكاميرا">
                  <IconButton aria-label="التقاط باركود المادة" onClick={() => setScanOpen(true)}>
                    <QrCodeScanner />
                  </IconButton>
                </Tooltip>
                <Button onClick={() => scanAdd()} disabled={scanBusy || !scan.trim()}>إضافة</Button>
              </Box>
            </Grid>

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
                        unitPrice: mat ? String(mat.sellPrice ?? 0) : next[idx].unitPrice,
                      };
                      setLines(next);
                    }}>
                    {materials.map((m) => (
                      <MenuItem key={m.id} value={String(m.id)}>
                        {m.code ? `${m.code} — ` : ''}{m.name} (متوفر: {m.quantity})
                      </MenuItem>
                    ))}
                  </TextField>
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth type="number" label="الكمية" value={line.quantity}
                    onChange={(e) => { const n = [...lines]; n[idx].quantity = e.target.value; setLines(n); }} />
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth type="number" label="سعر البيع" value={line.unitPrice}
                    onChange={(e) => { const n = [...lines]; n[idx].unitPrice = e.target.value; setLines(n); }}
                    onKeyDown={(e) => {
                      // Enter في آخر خانةٍ يفتح سطراً فارغاً ويضع المؤشّر عليه:
                      // فاتورةُ عشر مواد تُكتب بعشر ضرباتٍ على الماسح بلا فأرة.
                      if (e.key !== 'Enter') return;
                      e.preventDefault();
                      if (idx === lines.length - 1) setLines([...lines, blankLine()]);
                    }} />
                </Grid>
                <Grid item xs={2}>
                  <TextField fullWidth label="الإجمالي"
                    value={amount((Number(line.quantity) || 0) * (Number(line.unitPrice) || 0))}
                    InputProps={{ readOnly: true }} />
                </Grid>
                <Grid item xs={1}>
                  <Button color="error" disabled={lines.length <= 1}
                    onClick={() => setLines(lines.filter((_, i) => i !== idx))}>حذف</Button>
                </Grid>
                {(() => {
                  const m = materials.find((x) => x.id === Number(line.productId));
                  const short = m && Number(line.quantity) > 0 && Number(line.quantity) > Number(m.quantity);
                  return short ? (
                    <Grid item xs={12}>
                      <Alert severity="warning" sx={{ py: 0.25 }}>
                        الكميةُ أوفى من المتوفر في الرفّ ({m.quantity}) — الحفظُ قد يُرفض،
                        أو يُصرف من رفٍّ آخر بتحويلِ بضاعة.
                      </Alert>
                    </Grid>
                  ) : null;
                })()}
              </Grid>
            ))}

            <Grid item xs={12}>
              <Button onClick={() => setLines([...lines, blankLine()])}>+ بند</Button>
            </Grid>

            <Grid item xs={12}><Divider /></Grid>
            <Grid item xs={3}><TextField fullWidth type="number" label="ضريبة" value={form.tax} onChange={(e) => setForm({ ...form, tax: e.target.value })} /></Grid>
            <Grid item xs={3}><TextField fullWidth type="number" label="خصم" value={form.discount} onChange={(e) => setForm({ ...form, discount: e.target.value })} /></Grid>
            <Grid item xs={3}><TextField fullWidth label={`المجموع (${currencySymbol(form.currency)})`}
              value={amount(grand)}
              helperText={isForeign(form.currency) ? `= ${lira(grandBase)}` : ''}
              InputProps={{ readOnly: true }} /></Grid>
            <Grid item xs={3}>
              <TextField fullWidth select label="حالة الدفع" value={form.paymentStatus}
                onChange={(e) => setForm({ ...form, paymentStatus: e.target.value })}>
                <MenuItem value="Paid">مدفوع</MenuItem>
                <MenuItem value="Partial">جزئي</MenuItem>
                <MenuItem value="Unpaid">غير مدفوع</MenuItem>
              </TextField>
            </Grid>
            {form.paymentStatus === 'Partial' && (
              <Grid item xs={4}>
                <TextField fullWidth type="number" label="المبلغ المدفوع" value={form.paidAmount}
                  onChange={(e) => setForm({ ...form, paidAmount: e.target.value })} />
              </Grid>
            )}
            <Grid item xs={4}>
              <TextField fullWidth select label="الصندوق" value={form.cashBoxId}
                onChange={(e) => setForm({ ...form, cashBoxId: e.target.value })}>
                {cashBoxes.map((b) => <MenuItem key={b.id} value={b.id}>{b.name} — {currencySymbol(boxCurrency(b))}</MenuItem>)}
              </TextField>
            </Grid>
            {(() => {
              // من سمّى الصندوق بنفسه فقد سمّى الجيب: لا يُسأل عن currency وإلا
              // خالف عملتَه فرُفض الحفظ بعد الضغط. بلا صندوقٍ تسألُ الشاشةُ أيَّ جيبٍ يُلتقط.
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
            <Grid item xs={2}>
              <TextField fullWidth select label="العملة" value={form.currency}
                onChange={(e) => setForm({ ...form, currency: e.target.value, exchangeRate: '' })}>
                {CURRENCIES.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            </Grid>
            {isForeign(form.currency) && (
              <Grid item xs={2}>
                <TextField fullWidth type="number" label="سعر الصرف" value={form.exchangeRate}
                  disabled={!maySetRate}
                  onChange={(e) => setForm({ ...form, exchangeRate: e.target.value })}
                  placeholder={latestRate ? String(latestRate) : ''}
                  helperText={maySetRate
                    ? (latestRate ? 'من آخر سعرٍ مسجَّل' : 'لا سعرٌ مسجَّل — أعدّه')
                    : (latestRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
              </Grid>
            )}
            <Grid item xs={isForeign(form.currency) ? 3 : 6}>
              <TextField fullWidth select label="طريقة الدفع" value={form.paymentChannel}
                onChange={(e) => setForm({ ...form, paymentChannel: e.target.value })}
                helperText={walletTarget(form.paymentChannel, form.currency)}>
                {CHANNELS.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            </Grid>
            {form.paymentChannel !== 'Cash' && (
              <Grid item xs={6}>
                <TextField fullWidth label="مرجع التحويل" value={form.paymentReference}
                  onChange={(e) => setForm({ ...form, paymentReference: e.target.value })}
                  helperText="رقم عملية الشام كاش أو سند المصرف — يُطبع مع الفاتورة" />
              </Grid>
            )}
            {isForeign(form.currency) && (
              <Grid item xs={12}>
                <Alert severity={rate > 0 ? 'info' : 'warning'} sx={{ py: 0.25 }}>
                  {rate > 0
                    ? `تُحتسب الدفاترُ بالليرة: ${amount(grand)} ${currencySymbol(form.currency)} × ${amount(rate)} = ${lira(grandBase)}`
                    : `لا سعرِ صرفٍ لـ${form.currency} — سجّله هنا أو من شاشة الصناديق قبل الحفظ`}
                </Alert>
              </Grid>
            )}
            {shelfLines.length > 0 && (
              <Grid item xs={12}>
                <Alert severity="error" sx={{ py: 0.25 }}
                  action={
                    <Button color="inherit" size="small" disabled={rate <= 0} onClick={convertShelfPrices}>
                      حوّل الأسعار
                    </Button>
                  }>
                  {`${shelfLines.length} ${shelfLines.length === 1 ? 'سطرٌ' : 'أسطرٌ'} ما زال سعرها بعملةِ قائمة المادة`}
                  {rate > 0
                    ? ` — إن كان المقصود بيعها بـ${form.currency} فثمنُها يُحوَّل بسعر ${amount(rate)}`
                    : ' — سجّل سعر الصرف ثم اضغط التحويل'}
                </Alert>
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCreateOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={save}>حفظ الفاتورة</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={viewOpen} onClose={() => setViewOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>فاتورة {detail?.invoiceNumber}</DialogTitle>
        <DialogContent>
          {detail && (
            <Box>
              <Typography>العميل: {detail.clientName || '—'}</Typography>
              <Typography>التاريخ: {new Date(detail.date).toLocaleString('ar-EG')}</Typography>
              <Typography>الإجمالي: {priced(detail.total, detail.currency)}</Typography>
              {isForeign(detail.currency) && (
                <Typography color="text.secondary">
                  بالليرة: {lira(detail.totalBase)} (سعر {amount(detail.exchangeRate)})
                </Typography>
              )}
              <Typography>
                الدفع: {statusLabel(detail.paymentStatus)} ({Number(detail.paidAmount).toLocaleString()})
                {detail.paymentChannel && detail.paymentChannel !== 'Cash'
                  && ` — ${detail.paymentChannelLabel || channelLabel(detail.paymentChannel)}`}
              </Typography>
              {detail.paymentReference && (
                <Typography color="text.secondary">مرجع التحويل: {detail.paymentReference}</Typography>
              )}
              <Typography>الصندوق: {detail.cashBoxName || '—'}</Typography>
              <Table size="small" sx={{ mt: 2 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>المادة</TableCell>
                    <TableCell align="right">كمية</TableCell>
                    <TableCell align="right">سعر</TableCell>
                    <TableCell align="right">إجمالي</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {/* الليرةُ تحتَ السطرِ من لقطةِ السطرِ لا من سوقِ اليومِ: سطرٌ وُقِّعَ
                      على سعرٍ يبقى على ما قُوِّمَ به، ولو تحرَّكَ السوقُ بعدَ عامٍ.
                      بلا لقطةٍ تُسمِّي الشاشةُ الغيابَ ولا تخمِّنُ رقماً لفاتورةٍ قديمةٍ. */}
                  {(detail.items || []).map((it: any) => (
                    <TableRow key={it.id}>
                      <TableCell>{it.productCode ? `${it.productCode} — ` : ''}{it.productName}</TableCell>
                      <TableCell align="right">{it.quantity}</TableCell>
                      <TableCell align="right">
                        <PriceMirror
                          price={it.unitPrice}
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
          <Button startIcon={<ContentCopy />} onClick={() => duplicate(detail.id)}>تكرار</Button>
          <Button startIcon={<Print />} onClick={() => receiptOf(detail, '80mm')}>إيصال 80mm</Button>
          <Button startIcon={<Print />} onClick={() => receiptOf(detail, 'a4')}>A4</Button>
          <Button onClick={() => setViewOpen(false)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      <DeleteReasonDialog
        target={deletion}
        partyLabel="العميل"
        onCancel={() => setDeletion(null)}
        onConfirm={async (id, reason) => { setDeletion(null); await erase(id, reason); }}
      />

      {/* فوقَ نافذةِ الفاتورةِ لا داخلَ مستطيلِ المحتوى: نافذةٌ داخلَ نافذةٍ تتقاذفُ
          معَها التركيز، والكاميرا تُفتَحُ بعدَ الفاتورةِ فتعلوها برتبةِ الطبقة. */}
      <BarcodeScanner
        open={scanOpen}
        onClose={() => setScanOpen(false)}
        onDetected={(code) => { setScanOpen(false); void scanAdd(code); }}
      />
    </Box>
  );
}
