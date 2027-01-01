import { useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress,
  Table, TableHead, TableRow, TableCell, TableBody, TablePagination, Chip, IconButton,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, Divider,
} from '@mui/material';
import { Add, Refresh, Delete, Visibility, Autorenew } from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { CHANNELS, amount, boxCurrency, currencyLabel, currencySymbol, isForeign, priced, settleChoices, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT, walletTarget } from '../services/money';

interface Line {
  productId: string;
  quantity: string;
  unitPrice: string;
}

const STATUS_LABEL: Record<string, string> = {
  Draft: 'مسودة', Sent: 'مرسل', Accepted: 'مقبول', Rejected: 'مرفوض', Converted: 'محوّل',
};

const STATUS_COLOR: Record<string, 'default' | 'info' | 'success' | 'error' | 'primary'> = {
  Draft: 'default', Sent: 'info', Accepted: 'success', Rejected: 'error', Converted: 'primary',
};

const emptyForm = {
  clientId: '', clientName: '', validUntil: '', tax: '0', discount: '0', notes: '',
};

export default function Quotations() {
  const ask = useConfirm();
  const [list, setList] = useState<any[]>([]);
  const [counts, setCounts] = useState<Record<string, number>>({});
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [status, setStatus] = useState('');
  const [search, setSearch] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [materials, setMaterials] = useState<any[]>([]);
  const [clients, setClients] = useState<any[]>([]);
  const [cashBoxes, setCashBoxes] = useState<any[]>([]);
  const [createOpen, setCreateOpen] = useState(false);
  const [detail, setDetail] = useState<any>(null);
  const [convertFor, setConvertFor] = useState<any>(null);
  const [form, setForm] = useState(emptyForm);
  const [convert, setConvert] = useState({ paymentStatus: 'Paid', paidAmount: '', cashBoxId: '', paymentChannel: 'Cash', exchangeRate: '', settlementCurrency: '', notes: '' });
  const [lines, setLines] = useState<Line[]>([{ productId: '', quantity: '1', unitPrice: '0' }]);

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/quotations', { params: { status: status || undefined, search: search || undefined, page: page + 1, pageSize: 20 } });
      const p = res.data?.data ?? {};
      setList(p.data ?? []);
      setTotal(p.total ?? 0);
      const c: Record<string, number> = {};
      (p.counts ?? []).forEach((x: any) => { c[x.status] = x.count; });
      setCounts(c);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحميل');
    } finally {
      setLoading(false);
    }
  };

  const loadLookups = async () => {
    // اللوائحُ اختياريةٌ في الشاشةِ، لا في القرارِ: ساقطٌ واحدٌ يُفرِغُ الثلاثةَ معاً،
    // فيُخيَّلُ إلى الموظفِ أنَّ لا موادَ ولا مشتركَ ولا صندوقاً. كلُّ رجلٍ يُسمَّى وحدَهُ.
    const [m, c, b] = await Promise.all([
      api.get('/materials', { params: { pageSize: 200 } })
        .then((r) => { noteRead('المواد'); return r; })
        .catch((err) => { noteUnread('المواد', err); return null; }),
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
    if (sales) setConvert((f) => ({ ...f, cashBoxId: String(sales.id) }));
  };

  useEffect(() => { load(); }, [page, status]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { loadLookups(); }, []);

  const subTotal = lines.reduce((s, l) => s + (Number(l.quantity) || 0) * (Number(l.unitPrice) || 0), 0);
  const grand = Math.max(0, subTotal + (Number(form.tax) || 0) - (Number(form.discount) || 0));

  // عملةُ العرض لا تُختار هنا: الخادمُ يقرؤها من بطاقات المواد ويرفض خلطَها،
  // فالأصدقُ أن تُرى قبل الحفظ لا أن تُقرأ في رسالة خطأٍ بعده.
  const lineCurrency = (l: Line) => {
    const m = materials.find((x: any) => String(x.id) === String(l.productId));
    return (m?.priceCurrency || 'SYP').toUpperCase();
  };
  const distinctCurrencies = Array.from(new Set(lines.filter((l) => l.productId).map(lineCurrency)));
  const draftCurrency = distinctCurrencies.length === 1 ? distinctCurrencies[0] : null;
  const mixedLines = distinctCurrencies.length > 1;

  // الفاتورةُ المولّدة تُختم بعملةِ أسطر العرض، والصندوقُ المحدَّد هو جيبُ المال:
  // الخادمُ يرفض صندوقاً بعملةٍ غير العملة المطلوبة، فالشاشةُ تقول ذلك قبل الإرسال.
  const convertCurrency = (convertFor?.currency || 'SYP').toUpperCase();
  const convertBox = cashBoxes.find((b: any) => String(b.id) === String(convert.cashBoxId));
  const convertClash = !!convertBox && boxCurrency(convertBox) !== convertCurrency;
  // الفاتورةُ المولّدة تُقيَّم بسعرِ يومِها: بلا سعرٍ مسجَّل يرفضُ الخادمُ التحويل،
  // فلا مناصَ من أن يُدخله الموظّفُ هنا لا أن يُفاجأ بالرفضِ بعد الضغط.
  const { rate: convertDocRate } = useLatestRate(convertCurrency);
  // تحويلُ العرضِ فاتورةً يقبلُ سعراً من الطلبِ، والحارسُ في الخادمِ يأباهُ إلا على يدٍ
  // تملكُ الرمزَ — فالمستطيلُ للعرضِ إلا ليدٍ تملكُهُ، فلا رقمٌ على الشاشةِ يُفاجَأُ بهِ الدفترُ.
  const maySetRate = useRateAuthority();
  // الجيبُ يسيرُ خلف الصندوق: بلاهُ التسويةُ عملةُ العرض كما يقرّرُها الخادم، ومن
  // سمّى صندوقاً فقد سمّى جيبَه — فلا يُعرضُ عليه ما يخالفُه فيُرفضَ بعد الضغط.
  const convertSettleCur = convertBox
    ? boxCurrency(convertBox)
    : (convert.settlementCurrency || convertCurrency).toUpperCase();
  const showConvertSettle = isForeign(convertCurrency) || convertSettleCur !== convertCurrency;

  const save = async () => {
    try {
      await api.post('/quotations', {
        clientId: form.clientId ? Number(form.clientId) : null,
        clientName: form.clientName || null,
        validUntil: form.validUntil || null,
        tax: Number(form.tax) || 0,
        discount: Number(form.discount) || 0,
        notes: form.notes || null,
        items: lines.filter((l) => l.productId).map((l) => ({
          productId: Number(l.productId),
          quantity: Number(l.quantity),
          unitPrice: Number(l.unitPrice),
        })),
      });
      setSuccess('تم حفظ عرض السعر');
      setCreateOpen(false);
      setForm(emptyForm);
      setLines([{ productId: '', quantity: '1', unitPrice: '0' }]);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    }
  };

  const open = async (id: number) => {
    try {
      const res = await api.get(`/quotations/${id}`);
      setDetail(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل العرض');
    }
  };

  const setStatusFor = async (id: number, next: string) => {
    try {
      const res = await api.put(`/quotations/${id}/status`, { status: next });
      setDetail(res.data?.data ?? null);
      setSuccess(`الحالة الآن ${STATUS_LABEL[next] ?? next}`);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحديث الحالة');
    }
  };

  const doConvert = async () => {
    if (!convertFor) return;
    try {
      const res = await api.post(`/quotations/${convertFor.id}/convert`, {
        paymentStatus: convert.paymentStatus,
        paidAmount: convert.paymentStatus === 'Partial' ? Number(convert.paidAmount) || 0 : null,
        cashBoxId: convert.cashBoxId ? Number(convert.cashBoxId) : null,
        // القناةُ تُقرّر أيَّ جيبٍ يَدين به الخادمُ حين لا يُسمّى جيب: بلا إرسالها
        // يرسو دفعُ الشام كاش في صندوق المبيعات النقدي فيُجبر صاحبه على جردٍ كاذب.
        paymentChannel: convert.paymentChannel,
        // صفرٌ = «استخدم آخرَ سعرٍ مسجَّل» عند الخادم؛ المسمّى يُقيّم الفاتورةَ به.
        exchangeRate: Number(convert.exchangeRate) || 0,
        // عملةُ الجيبِ لا عملةُ المستند: الخادمُ يقرؤها تسويةً، وإهمالُها يترك
        // الفاتورةَ تُقيَّم في أيِّ رفٍّ يختارُه هو.
        currency: convertSettleCur,
        notes: convert.notes || null,
      });
      setSuccess(res.data?.message || 'تم التحويل');
      setConvertFor(null);
      setDetail(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحويل إلى فاتورة');
    }
  };

  // الصندوقُ المُهيّأ سلفاً قد يكون جيبَ ليرةٍ وعرضُ اليوم دولاراً: لا تُفتَح الشاشة
  // على خطأٍ معروف، بل يُترك الاختيار للخادم فيلتقط صندوقَ العملة الصحيحة.
  const openConvert = (q: any) => {
    const cur = (q?.currency || 'SYP').toUpperCase();
    const preselected = cashBoxes.find((b: any) => String(b.id) === String(convert.cashBoxId));
    setConvert((f) => ({
      ...f,
      cashBoxId: preselected && boxCurrency(preselected) !== cur ? '' : f.cashBoxId,
      exchangeRate: '',
      settlementCurrency: '',
    }));
    setConvertFor(q);
    setDetail(null);
  };

  const remove = async (id: number) => {
    if (!(await ask('حذف عرض السعر؟', { danger: true }))) return;
    try {
      await api.delete(`/quotations/${id}`);
      setSuccess('تم الحذف');
      setDetail(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  const expired = (q: any) => q?.validUntil && new Date(q.validUntil).getTime() < new Date(new Date().toDateString()).getTime();

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3} flexWrap="wrap" gap={1}>
        <Typography variant="h4" fontWeight={700}>عروض الأسعار</Typography>
        <Box display="flex" gap={1} alignItems="center">
          <TextField size="small" placeholder="بحث بالرقم أو الاسم" value={search}
            onChange={(e) => setSearch(e.target.value)} onKeyDown={(e) => e.key === 'Enter' && (setPage(0), load())} />
          <IconButton onClick={load}><Refresh /></IconButton>
          <Button variant="contained" startIcon={<Add />} onClick={() => {
            setForm(emptyForm);
            setLines([{ productId: '', quantity: '1', unitPrice: '0' }]);
            setCreateOpen(true);
          }}>عرض جديد</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Box display="flex" gap={1} mb={2} flexWrap="wrap">
        <Chip label={`الكل ${total}`} variant={status === '' ? 'filled' : 'outlined'} color="primary"
          onClick={() => { setStatus(''); setPage(0); }} />
        {Object.keys(STATUS_LABEL).map((s) => (
          <Chip key={s} color={STATUS_COLOR[s]} label={`${STATUS_LABEL[s]} ${counts[s] || 0}`}
            variant={status === s ? 'filled' : 'outlined'} onClick={() => { setStatus(s); setPage(0); }} />
        ))}
      </Box>

      <Paper sx={{ borderRadius: 3 }}>
        {loading ? <Box p={4} textAlign="center"><CircularProgress /></Box> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الرقم</TableCell>
                <TableCell>العميل</TableCell>
                <TableCell>التاريخ</TableCell>
                <TableCell>صالح حتى</TableCell>
                <TableCell align="right">الإجمالي</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>الفاتورة</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {list.length === 0 ? (
                <TableRow><TableCell colSpan={8} align="center">لا توجد عروض</TableCell></TableRow>
              ) : list.map((r) => (
                <TableRow key={r.id} hover>
                  <TableCell>{r.number}</TableCell>
                  <TableCell>{r.clientName || '—'}</TableCell>
                  <TableCell>{new Date(r.date).toLocaleDateString('ar-EG')}</TableCell>
                  <TableCell>
                    {r.validUntil ? (
                      <Typography variant="body2" color={expired(r) ? 'error.main' : 'text.primary'}>
                        {new Date(r.validUntil).toLocaleDateString('ar-EG')}
                      </Typography>
                    ) : '—'}
                  </TableCell>
                  <TableCell align="right">{priced(r.total, r.currency)}</TableCell>
                  <TableCell><Chip size="small" color={STATUS_COLOR[r.status] || 'default'} label={STATUS_LABEL[r.status] || r.status} /></TableCell>
                  <TableCell>{r.invoiceNumber || (r.status === 'Converted' ? 'حُذفت الفاتورة' : '—')}</TableCell>
                  <TableCell align="center">
                    <IconButton size="small" onClick={() => open(r.id)}><Visibility fontSize="small" /></IconButton>
                    {r.status !== 'Converted' && (
                      <IconButton size="small" color="primary" onClick={() => openConvert(r)}><Autorenew fontSize="small" /></IconButton>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <TablePagination
          component="div" count={total} page={page} onPageChange={(_, p) => setPage(p)}
          rowsPerPage={20} rowsPerPageOptions={[20]}
        />
      </Paper>

      <Dialog open={createOpen} onClose={() => setCreateOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>عرض سعر جديد</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={5}>
              <TextField fullWidth select label="عميل من النظام" value={form.clientId}
                onChange={(e) => {
                  const id = e.target.value;
                  const cl = clients.find((c: any) => String(c.id) === id);
                  setForm({ ...form, clientId: id, clientName: cl?.fullName || cl?.name || form.clientName });
                }}>
                <MenuItem value="">— زبون نقدي بالاسم —</MenuItem>
                {clients.map((c: any) => (
                  <MenuItem key={c.id} value={c.id}>{c.fullName || c.name || c.username}</MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField fullWidth label="اسم صاحب العرض" value={form.clientName} disabled={!!form.clientId}
                onChange={(e) => setForm({ ...form, clientName: e.target.value })} />
            </Grid>
            <Grid item xs={3}>
              <TextField fullWidth type="date" label="صالح حتى" InputLabelProps={{ shrink: true }} value={form.validUntil}
                onChange={(e) => setForm({ ...form, validUntil: e.target.value })} />
            </Grid>

            <Grid item xs={12}><Divider /></Grid>
            {lines.map((line, idx) => (
              <Grid item xs={12} key={idx}>
                <Grid container spacing={1}>
                  <Grid item xs={5}>
                    <TextField fullWidth select label="المادة" value={line.productId}
                      onChange={(e) => {
                        const id = e.target.value;
                        const m = materials.find((x: any) => String(x.id) === id);
                        const n = [...lines];
                        n[idx] = { ...n[idx], productId: id, unitPrice: m ? String(m.sellPrice ?? 0) : n[idx].unitPrice };
                        setLines(n);
                      }}>
                        {materials.map((m: any) => (
                          <MenuItem key={m.id} value={m.id}>
                            {`${m.code ? `${m.code} — ` : ''}${m.name} (${currencySymbol(m.priceCurrency)})`}
                          </MenuItem>
                        ))}
                      </TextField>
                  </Grid>
                  <Grid item xs={2}>
                    <TextField fullWidth type="number" label="الكمية" value={line.quantity}
                      onChange={(e) => { const n = [...lines]; n[idx].quantity = e.target.value; setLines(n); }} />
                  </Grid>
                  <Grid item xs={2}>
                    <TextField fullWidth type="number"
                      label={line.productId ? `سعر الوحدة (${currencySymbol(lineCurrency(line))})` : 'سعر الوحدة'}
                      value={line.unitPrice}
                      onChange={(e) => { const n = [...lines]; n[idx].unitPrice = e.target.value; setLines(n); }} />
                  </Grid>
                  <Grid item xs={2}>
                    <TextField fullWidth
                      label={draftCurrency ? `الإجمالي (${currencySymbol(draftCurrency)})` : 'الإجمالي'}
                      value={amount((Number(line.quantity) || 0) * (Number(line.unitPrice) || 0))}
                      InputProps={{ readOnly: true }} />
                  </Grid>
                  <Grid item xs={1}>
                    <Button color="error" disabled={lines.length <= 1}
                      onClick={() => setLines(lines.filter((_, i) => i !== idx))}>حذف</Button>
                  </Grid>
                </Grid>
              </Grid>
            ))}
            <Grid item xs={12}>
              <Button onClick={() => setLines([...lines, { productId: '', quantity: '1', unitPrice: '0' }])}>+ بند</Button>
            </Grid>

            <Grid item xs={12}><Divider /></Grid>
            {mixedLines && (
              <Grid item xs={12}>
                <Alert severity="error">
                  {`أسعار هذه المواد ليست بعملةٍ واحدة (${distinctCurrencies.map((c) => currencyLabel(c)).join(' و')}) — `
                    + 'الخادمُ يرفض العرضَ المخلوط، ففرّق الموادَ في عرضَين أو حوّل سعرَ المادة من بطاقتها.'}
                </Alert>
              </Grid>
            )}
            <Grid item xs={3}>
              <TextField fullWidth type="number"
                label={draftCurrency ? `ضريبة (${currencySymbol(draftCurrency)})` : 'ضريبة'}
                value={form.tax} onChange={(e) => setForm({ ...form, tax: e.target.value })} />
            </Grid>
            <Grid item xs={3}>
              <TextField fullWidth type="number"
                label={draftCurrency ? `خصم (${currencySymbol(draftCurrency)})` : 'خصم'}
                value={form.discount} onChange={(e) => setForm({ ...form, discount: e.target.value })} />
            </Grid>
            <Grid item xs={3}>
              <TextField fullWidth
                label={draftCurrency ? `المطلوب (${currencySymbol(draftCurrency)})` : 'المطلوب'}
                value={amount(grand)} InputProps={{ readOnly: true }} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth multiline minRows={2} label="ملاحظات تظهر للعميل" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCreateOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={save} disabled={mixedLines}>حفظ العرض</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!detail} onClose={() => setDetail(null)} maxWidth="md" fullWidth>
        <DialogTitle>عرض سعر {detail?.number}</DialogTitle>
        <DialogContent>
          {detail && (
            <Box>
              <Grid container spacing={1}>
                <Grid item xs={4}><Typography>العميل: {detail.clientName || '—'}</Typography></Grid>
                <Grid item xs={4}><Typography>التاريخ: {new Date(detail.date).toLocaleDateString('ar-EG')}</Typography></Grid>
                <Grid item xs={4}>
                  <Typography color={expired(detail) ? 'error' : 'text.primary'}>
                    صالح حتى: {detail.validUntil ? new Date(detail.validUntil).toLocaleDateString('ar-EG') : 'بلا مدة'}
                  </Typography>
                </Grid>
                <Grid item xs={4}><Typography>الإجمالي: {priced(detail.total, detail.currency)}</Typography></Grid>
                <Grid item xs={4}><Typography>أنشأه: {detail.createdByName || '—'}</Typography></Grid>
                <Grid item xs={4}>
                  <Chip size="small" color={STATUS_COLOR[detail.status] || 'default'} label={STATUS_LABEL[detail.status] || detail.status} />
                </Grid>
              </Grid>

              <Table size="small" sx={{ mt: 2 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>المادة</TableCell>
                    <TableCell align="right">كمية</TableCell>
                    <TableCell align="right">{`سعر (${currencySymbol(detail.currency)})`}</TableCell>
                    <TableCell align="right">{`إجمالي (${currencySymbol(detail.currency)})`}</TableCell>
                    <TableCell align="right">المتوفر</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {(detail.items || []).map((it: any, i: number) => (
                    <TableRow key={i}>
                      <TableCell>{it.productCode ? `${it.productCode} — ` : ''}{it.productName}</TableCell>
                      <TableCell align="right">{it.quantity}</TableCell>
                      <TableCell align="right">{Number(it.unitPrice).toLocaleString()}</TableCell>
                      <TableCell align="right">{Number(it.lineTotal).toLocaleString()}</TableCell>
                      <TableCell align="right">
                        {it.available == null ? '—' : (
                          <Typography variant="body2" color={it.available < it.quantity ? 'error.main' : 'text.primary'}>
                            {it.available}
                          </Typography>
                        )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>

              {detail.notes && <Typography variant="body2" sx={{ mt: 1 }}>ملاحظات: {detail.notes}</Typography>}
              {detail.invoiceNumber && <Typography variant="body2" color="primary.main" sx={{ mt: 1 }}>فاتورة البيع: {detail.invoiceNumber}</Typography>}
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          {detail?.status !== 'Converted' && (
            <>
              <Button onClick={() => setStatusFor(detail.id, 'Sent')}>مرسل للعميل</Button>
              <Button color="success" onClick={() => setStatusFor(detail.id, 'Accepted')}>قبول</Button>
              <Button color="error" onClick={() => setStatusFor(detail.id, 'Rejected')}>رفض</Button>
              <Button color="primary" onClick={() => openConvert(detail)}>تحويل لفاتورة</Button>
              <IconButton color="error" onClick={() => remove(detail.id)}><Delete fontSize="small" /></IconButton>
            </>
          )}
          <Button onClick={() => setDetail(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!convertFor} onClose={() => setConvertFor(null)} maxWidth="xs" fullWidth>
        <DialogTitle>تحويل {convertFor?.number} إلى فاتورة بيع</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
            {`تُكتب الفاتورة بأسعار العرض نفسها بـ${currencyLabel(convertCurrency)}، وتُنقص الكميات من المخزون الآن.`}
          </Typography>
          <Grid container spacing={2}>
            <Grid item xs={12}>
              <TextField fullWidth select label="الحالة" value={convert.paymentStatus}
                onChange={(e) => setConvert({ ...convert, paymentStatus: e.target.value })}>
                <MenuItem value="Paid">مدفوعة</MenuItem>
                <MenuItem value="Partial">جزئية</MenuItem>
                <MenuItem value="Unpaid">غير مدفوعة</MenuItem>
              </TextField>
            </Grid>
            {convert.paymentStatus === 'Partial' && (
              <Grid item xs={12}>
                <TextField fullWidth type="number"
                  label={`المدفوع (${currencySymbol(convertCurrency)})`} value={convert.paidAmount}
                  onChange={(e) => setConvert({ ...convert, paidAmount: e.target.value })} />
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth select label="طريقة الدفع" value={convert.paymentChannel}
                onChange={(e) => setConvert({ ...convert, paymentChannel: e.target.value })}
                helperText={walletTarget(convert.paymentChannel, convertCurrency)}>
                {CHANNELS.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth select label="الصندوق" value={convert.cashBoxId}
                helperText="اتركه فارغاً ليُختار صندوقُ العملة تلقائياً"
                onChange={(e) => setConvert({ ...convert, cashBoxId: e.target.value })}>
                {cashBoxes.map((b: any) => (
                  <MenuItem key={b.id} value={b.id} disabled={boxCurrency(b) !== convertCurrency}>
                    {`${b.name} — ${currencyLabel(boxCurrency(b))}`}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            {showConvertSettle && (
              <Grid item xs={12}>
                <TextField fullWidth select label="تسوية بـ" value={convertSettleCur}
                  disabled={!!convertBox}
                  helperText={convertBox ? 'عملةُ الصندوق المختار' : 'جيبُ المالِ الذي يدخله ثمنُ العرض'}
                  onChange={(e) => setConvert({ ...convert, settlementCurrency: e.target.value })}>
                  {settleChoices(convertSettleCur).map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
                </TextField>
              </Grid>
            )}
            {isForeign(convertCurrency) && (
              <Grid item xs={12}>
                <TextField fullWidth type="number" label={`سعر ${currencySymbol(convertCurrency)} يومَ التحويل`}
                  value={convert.exchangeRate}
                  disabled={!maySetRate}
                  onChange={(e) => setConvert({ ...convert, exchangeRate: e.target.value })}
                  placeholder={convertDocRate ? String(convertDocRate) : ''}
                  helperText={maySetRate
                    ? (convertDocRate ? 'من آخر سعرٍ مسجَّل — يُبقي الدفترُ عليه لحظةَ التحويل' : 'لا سعرٌ مسجَّل — أدخله وإلا رُفض التحويل')
                    : (convertDocRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
              </Grid>
            )}
            {convertClash && (
              <Grid item xs={12}>
                <Alert severity="error">
                  {`الصندوقُ المختار بـ${currencyLabel(boxCurrency(convertBox))} والعرضُ بـ${currencyLabel(convertCurrency)} — `
                    + 'اختر صندوقَ عملتِه أو اتركه ليُختار تلقائياً.'}
                </Alert>
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظة للفاتورة" value={convert.notes}
                onChange={(e) => setConvert({ ...convert, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setConvertFor(null)}>إلغاء</Button>
          <Button variant="contained" onClick={doConvert} disabled={convertClash}>تحويل</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
