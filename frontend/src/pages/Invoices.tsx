import { useState, useEffect } from 'react';
import {
  Box,
  Typography,
  Paper,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TablePagination,
  Button,
  IconButton,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  TextField,
  Grid,
  Alert,
  Chip,
  CircularProgress,
  MenuItem,
  FormControl,
  InputLabel,
  Select,
  InputAdornment,
  Divider,
  Tooltip,
} from '@mui/material';

import { alpha } from '@mui/material/styles';
import {
  Receipt as ReceiptIcon,
  Download as DownloadIcon,
  Print as PrintIcon,
  Visibility as VisibilityIcon,
  Paid as PaidIcon,
  Refresh as RefreshIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { printHtml, receiptHtml, type PaperWidth } from '../services/printing';
import { currencySymbol, boxCurrency, isForeign, lira, settleChoices, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT } from '../services/money';
import InlineError from '../components/InlineError';

interface Client {
  id: number;
  username: string;
  fullName: string;
  phone: string;
}

interface Invoice {
  id: number;
  invoiceNumber: string;
  clientId: number;
  clientName: string;
  branchId?: number | null;
  total: number;
  date: string;
  dueDate: string;
  isPaid: boolean;
  status: string;
  // حقولٌ يحملها /invoices أو /invoices/{id}: الطباعةُ تأخذها كما هي، فلا تُشتَقّ رقمٌ في المتصفّح.
  clientUsername?: string;
  clientPhone?: string;
  planName?: string;
  planSpeed?: string;
  subTotal?: number;
  tax?: number;
  discount?: number;
  paidAmount?: number;
  paidAt?: string | null;
  notes?: string | null;
  cashBoxName?: string | null;
}

export default function Invoices() {
  const ask = useConfirm();
  // عرضٌ لا قرارٌ: الحصرُ بيدِ الخادمِ في InvoiceService، والشاشةُ تشرحُ سببَ السطورِ
  // الناقصةِ فقط — ومن لا يعرفُ صلاحياتِهِ بعدُ لا يُعلَنُ لهُ شيء.
  const { isAdmin, hasPermission, permissionsUnknown } = useAuth();
  const seesAllInvoices = isAdmin || hasPermission('invoices.view.all');
  const [invoices, setInvoices] = useState<Invoice[]>([]);
  const [clients, setClients] = useState<Client[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [rowsPerPage, setRowsPerPage] = useState(25);
  const [summary, setSummary] = useState({ count: 0, paidAmount: 0, unpaidAmount: 0, overdueCount: 0 });
  const [loading, setLoading] = useState(true);
  const [dialogOpen, setDialogOpen] = useState(false);
  const [viewDialogOpen, setViewDialogOpen] = useState(false);
  const [selectedInvoice, setSelectedInvoice] = useState<Invoice | null>(null);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [branches, setBranches] = useState<any[]>([]);
  const [seeAllBranches, setSeeAllBranches] = useState(false);
  const [branchFilter, setBranchFilter] = useState('');
  const [cashBoxes, setCashBoxes] = useState<any[]>([]);
  const [payOpen, setPayOpen] = useState(false);
  const [payInvoice, setPayInvoice] = useState<Invoice | null>(null);
  const [payForm, setPayForm] = useState({ cashBoxId: '', settlementCurrency: 'SYP', settlementRate: '' });
  // الصندوقُ المسمّى هو الجيبُ المقبوضُ فيه، ومن سمّاه ثم أرسل عملةً غيرَ عملته
  // يُرفض بعد الضغط: الشاشةُ تسألُ الجيبَ الذي اختاره الموظف، لا تفترضُ ليرةً فيه.
  const paySelectedBox = cashBoxes.find((b) => String(b.id) === String(payForm.cashBoxId));
  const paySettleCur = paySelectedBox ? boxCurrency(paySelectedBox) : payForm.settlementCurrency;
  const { rate: settleRate } = useLatestRate(paySettleCur);
  // التحصيلُ يُقبَضُ بسعرِ الدفترِ، والمستطيلُ للعرضِ إلا بيدٍ تسمّي رمزَها.
  const maySetRate = useRateAuthority();

  const [formData, setFormData] = useState({
    clientId: '',
    amount: '',
    dueDate: '',
  });

  useEffect(() => {
    fetchInvoices();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [page, rowsPerPage, branchFilter]);

  useEffect(() => {
    fetchBranchScope();
    fetchClients();
    fetchCashBoxes();
  }, []);

  const fetchBranchScope = async () => {
    try {
      // النطاقُ مع القائمة: المالكُ ينتقي مركزاً أو «بلا مركز»، والموظفُ المقصور على
      // مراكزه لا يُعرض عليه ما يُرفض طلبه.
      const res = await api.get('/branches/scope');
      const data = res.data?.data ?? {};
      setBranches(Array.isArray(data.options) ? data.options : []);
      setSeeAllBranches(data.unrestricted === true);
      noteRead('الفروع');
    } catch (err) {
      noteUnread('الفروع', err);
      setBranches([]);
    }
  };

  const branchName = (id?: number | null) =>
    branches.find((b) => String(b.id) === String(id))?.name || null;

  const fetchInvoices = async () => {
    setLoading(true);
    try {
      const response = await api.get('/invoices', {
        params: {
          page: page + 1, pageSize: rowsPerPage,
          branchId: branchFilter === '' ? undefined : Number(branchFilter),
        },
      });
      const payload = response.data?.data;
      if (payload) {
        setInvoices(payload.data || []);
        setTotal(payload.total ?? 0);
        setSummary(payload.summary ?? { count: 0, paidAmount: 0, unpaidAmount: 0, overdueCount: 0 });
        setError('');
      } else {
        setInvoices([]);
        setTotal(0);
        setError(response.data?.message || 'تعذّر تحميل الفواتير.');
      }
    } catch (error: any) {
      // جدولٌ بلا صفوف ورسالتُه في الـ console: المحاسب يظن أنه لا فواتير في النطاق.
      console.error('Error fetching invoices:', error);
      setInvoices([]);
      setTotal(0);
      setError(error?.response?.data?.message || 'تعذّر الاتصال بالسيرفر، فالفواتير المعروضة ليست كاملة.');
    } finally {
      setLoading(false);
    }
  };

  const fetchClients = async () => {
    try {
      // /clients/options يحمل كل الدفتر بأربع خانات. /clients نفسه مُرقَّم (عشرة
      // صفوف افتراضياً وسقفها 200) ويُثري كل صفّ بحالة الاتصال — فكان المنتقي
      // يعرض عشرة أسماء فقط ويحجب بقيّة العملاء عن المحاسب.
      const response = await api.get('/clients/options');
      if (response.data && response.data.success) {
        setClients(response.data.data || []);
      } else {
        setClients([]);
        setError(response.data?.message || 'تعذّر تحميل أسماء العملاء، فمنتقي الفاتورة فارغ.');
      }
    } catch (error: any) {
      console.error('Error fetching clients:', error);
      setClients([]);
      setError(error?.response?.data?.message || 'تعذّر تحميل أسماء العملاء، فمنتقي الفاتورة فارغ.');
    }
  };

  const fetchCashBoxes = async () => {
    try {
      const res = await api.get('/cash-boxes');
      const d = res.data?.data ?? res.data;
      setCashBoxes(Array.isArray(d) ? d : []);
      noteRead('الصناديق');
    } catch (err) {
      noteUnread('الصناديق', err);
      setCashBoxes([]);
    }
  };

  const handleSubmit = async () => {
    setSubmitting(true);
    setError('');
    try {
      const data = {
        clientId: parseInt(formData.clientId),
        total: parseFloat(formData.amount),
        dueDate: formData.dueDate,
      };

      await api.post('/invoices', data);
      setSuccess('تم إنشاء الفاتورة بنجاح');
      setDialogOpen(false);
      fetchInvoices();
      setTimeout(() => setSuccess(''), 3000);
    } catch (err: any) {
      setError(err.response?.data?.message || 'تعذّر إنشاء الفاتورة، فلم تُسجَّل أي حركة.');
    } finally {
      setSubmitting(false);
    }
  };

  const openPayDialog = (inv: Invoice) => {
    setPayInvoice(inv);
    setPayForm({ cashBoxId: '', settlementCurrency: 'SYP', settlementRate: '' });
    setPayOpen(true);
  };

  const handlePaySubmit = async () => {
    if (!payInvoice) return;
    setSubmitting(true);
    setError('');
    try {
      await api.put(`/invoices/${payInvoice.id}/pay`, {
        cashBoxId: payForm.cashBoxId ? Number(payForm.cashBoxId) : null,
        settlementCurrency: paySettleCur || null,
        settlementRate: Number(payForm.settlementRate) || null,
      });
      setSuccess('تم تحصيل الفاتورة');
      setPayOpen(false);
      fetchInvoices();
      setTimeout(() => setSuccess(''), 3000);
    } catch (error: any) {
      setError(error?.response?.data?.message || 'تعذّر تحصيل الفاتورة، فلم يُسجَّل دفع.');
    } finally {
      setSubmitting(false);
    }
  };

  const openInvoicePdf = async (id: number) => {
    setError('');
    try {
      const res = await api.get(`/invoices/${id}/pdf`, { responseType: 'blob' });
      const url = URL.createObjectURL(new Blob([res.data], { type: 'application/pdf' }));
      window.open(url, '_blank', 'noopener');
      // التحريرُ بعد دقيقة: النافذة الجديدة تحتاج الرابط حيّاً حتى يطبع المشغّل ورقته.
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (error: any) {
      // الرفضُ يصل ثنائياً فرسالته العربية مدفونة في الجسم: بلا قراءة يبقى الزر صامتاً.
      const body = error?.response?.data;
      if (body instanceof Blob) {
        body.text().then((t) => {
          let m = 'تعذّر فتح نسخة PDF من الفاتورة.';
          try { m = JSON.parse(t)?.message || m; } catch { /* جسم ثنائي بلا رسالة */ }
          setError(m);
        });
      } else {
        setError(body?.message || 'تعذّر فتح نسخة PDF من الفاتورة.');
      }
    }
  };

  // الطباعةُ تُعاد قراءتُها من السجلّ لا من الصفحة: دفعةٌ قد تُسجَّل بعد آخر تحميل فتخرج الورقةُ بمتبقٍّ قديم.
  const detailForPrint = async (id: number): Promise<Invoice | null> => {
    setError('');
    try {
      const res = await api.get(`/invoices/${id}`);
      const d: any = res.data?.data ?? res.data;
      const row = invoices.find((i) => i.id === id) || ({} as Invoice);
      const inv: any = d?.invoice ?? {};
      const pays = Array.isArray(d?.payments) ? d.payments : null;
      return {
        ...row,
        ...inv,
        clientName: inv?.client?.fullName || row.clientName,
        clientUsername: inv?.client?.username || row.clientUsername,
        clientPhone: inv?.client?.phone,
        planName: inv?.subscription?.plan?.name || row.planName,
        planSpeed: inv?.subscription?.plan?.speed || row.planSpeed,
        // بلا دفعاتٍ في الردّ يبقى محصَّلُ الصفحة: صِفْرٌ مختلَقٌ أسوأُ من رقمٍ محفوظ.
        paidAmount: pays ? pays.reduce((s: number, p: any) => s + Number(p?.amount || 0), 0) : (row.paidAmount ?? 0),
      };
    } catch (error: any) {
      setError(error?.response?.data?.message || 'فشلت الطباعة، فلم تُرسَل الورقة للطابعة.');
      return null;
    }
  };

  const receiptOf = (inv: Invoice, width: PaperWidth) => {
    // سطرٌ واحدٌ بالفاتورة: لا أصنافَ في فاتورة اشتراك، وصفْرُ الأساسي يعني المبلغَ كلَّه على السطر.
    const net = Number(inv.subTotal) || Number(inv.total);
    return printHtml(receiptHtml({
      title: 'فاتورة اشتراك',
      number: inv.invoiceNumber,
      date: new Date(inv.date).toLocaleString('ar-EG'),
      partyLabel: 'العميل',
      party: inv.clientUsername ? `${inv.clientName} (${inv.clientUsername})` : inv.clientName,
      phone: inv.clientPhone,
      lines: [{
        name: inv.planName ? `اشتراك ${inv.planName}${inv.planSpeed ? ` — ${inv.planSpeed}` : ''}` : 'اشتراك الخدمة',
        qty: 1, price: net, total: net,
      }],
      subTotal: net,
      tax: Number(inv.tax ?? 0),
      discount: Number(inv.discount ?? 0),
      grand: Number(inv.total),
      // مدفوعةٌ كاملةٌ أو محصَّلُها المسجَّل: المتبقّي يُحسب في الإيصال من هذين لا من الشاشة.
      paid: inv.isPaid ? Number(inv.total) : Number(inv.paidAmount ?? 0),
      cashBox: inv.isPaid ? (inv.cashBoxName || undefined) : undefined,
      notes: inv.notes || undefined,
      footer: inv.isPaid ? undefined : `تاريخ الاستحقاق: ${new Date(inv.dueDate).toLocaleDateString('ar-EG')}`,
    }), width);
  };

  // سندُ التحصيل سطرٌ واحدٌ بالمحصَّل: فاتورةُ الاشتراك تُسدَّد كاملةً بزرّ «تحصيل».
  const payVoucherOf = (inv: Invoice) => {
    const paid = inv.isPaid ? Number(inv.total) : Number(inv.paidAmount ?? 0);
    return printHtml(receiptHtml({
      title: 'سند تحصيل',
      number: inv.invoiceNumber,
      date: new Date(inv.paidAt || inv.date).toLocaleString('ar-EG'),
      partyLabel: 'المستلِم منه',
      party: inv.clientName,
      phone: inv.clientPhone,
      lines: [{ name: `تحصيل الفاتورة ${inv.invoiceNumber}`, qty: 1, price: paid, total: paid }],
      subTotal: paid, tax: 0, discount: 0, grand: paid, paid,
      cashBox: inv.cashBoxName || undefined,
    }), '80mm');
  };

  const printRow = async (id: number, width: PaperWidth) => {
    const inv = await detailForPrint(id);
    if (inv) receiptOf(inv, width);
  };

  const printVoucher = async (id: number) => {
    const inv = await detailForPrint(id);
    if (inv) payVoucherOf(inv);
  };

  // البطاقات من خلاصة الخادم لا من الصف المعروض: مجموع الصفحة كان سيكتب «25» في
  // دفتر فيه آلاف الفواتير، فيبقى المحاسب يظن أن هذا كل ما لديه.
  const totalPaid = summary.paidAmount;
  const totalUnpaid = summary.unpaidAmount;
  const overdueInvoices = summary.overdueCount;

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>الفواتير</Typography>
          <Typography variant="body2" color="text.secondary">
            ما طُلب من المشتركين، محصّله ومتأخّره حسب المركز.
          </Typography>
        </Box>
        <Box display="flex" alignItems="center" gap={1}>
          <FormControl size="small" sx={{ minWidth: 200 }}>
            <InputLabel>المركز</InputLabel>
            <Select label="المركز" value={branchFilter}
              onChange={(e) => { setBranchFilter(e.target.value); setPage(0); }}>
              <MenuItem value="">كل المراكز</MenuItem>
              {branches.map((b) => (
                <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>
              ))}
              {seeAllBranches && <MenuItem value="0">بلا مركز</MenuItem>}
            </Select>
          </FormControl>
          <Button variant="outlined" startIcon={<RefreshIcon />} onClick={fetchInvoices} sx={{ mr: 1 }}>
            تحديث
          </Button>
          <Button variant="contained" startIcon={<ReceiptIcon />} onClick={() => setDialogOpen(true)}>
            فاتورة جديدة
          </Button>
        </Box>
      </Box>

      {branchFilter !== '' && !seeAllBranches && (
        <Alert severity="info" sx={{ mb: 2 }}>
          هذه فواتيرُ مراكزك أنت — لا خيارَ «بلا مركز» عندك، لأن فواتيرَ من لا مركزَ له خارج نطاقك.
        </Alert>
      )}

      {!seesAllInvoices && !permissionsUnknown && (
        <Alert severity="info" sx={{ mb: 2 }}>
          القائمةُ ما صدرَ عن يدِكَ في مراكزِكَ، إضافةً إلى ما لا صاحبَ له من السطورِ القديمةِ
          أو ما أصدرَهُ المؤقّتُ. فواتيرُ زملائِكَ في المركزِ نفسِهِ لا تظهرُ هنا — ولها صلاحيةٌ
          مستقلةٌ باسمِ «عرض كل الفواتير» يمنحُها المديرُ من شاشةِ الموظفين.
        </Alert>
      )}

      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

      <Grid container spacing={2} mb={3}>
        <Grid item xs={12} md={3}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'success.main', color: 'success.contrastText' }}>
            <Typography variant="body2">المدفوع</Typography>
            <Typography variant="h5">{lira(totalPaid)}</Typography>
          </Paper>
        </Grid>
        <Grid item xs={12} md={3}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'error.main', color: 'error.contrastText' }}>
            <Typography variant="body2">غير المدفوع</Typography>
            <Typography variant="h5">{lira(totalUnpaid)}</Typography>
          </Paper>
        </Grid>
        <Grid item xs={12} md={3}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'warning.main', color: 'warning.contrastText' }}>
            <Typography variant="body2">فواتير متأخرة</Typography>
            <Typography variant="h5">{overdueInvoices}</Typography>
          </Paper>
        </Grid>
        <Grid item xs={12} md={3}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'info.main', color: 'info.contrastText' }}>
            <Typography variant="body2">إجمالي الفواتير</Typography>
            <Typography variant="h5">{total}</Typography>
          </Paper>
        </Grid>
      </Grid>

      <TableContainer component={Paper}>
        <Table>
          <TableHead>
            <TableRow>
              <TableCell>#</TableCell>
              <TableCell>رقم الفاتورة</TableCell>
              <TableCell>العميل</TableCell>
              <TableCell>المركز</TableCell>
              <TableCell>المبلغ</TableCell>
              <TableCell>تاريخ الإنشاء</TableCell>
              <TableCell>تاريخ الاستحقاق</TableCell>
              <TableCell>الحالة</TableCell>
              <TableCell>الإجراءات</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {invoices.map((invoice, idx) => (
              <TableRow
                key={invoice.id}
                hover
                sx={(t) => ({
                  bgcolor: !invoice.isPaid && new Date(invoice.dueDate) < new Date()
                    ? alpha(t.palette.error.main, 0.08)
                    : 'transparent',
                })}
              >
                <TableCell>{page * rowsPerPage + idx + 1}</TableCell>
                <TableCell>{invoice.invoiceNumber}</TableCell>
                <TableCell>{invoice.clientName}</TableCell>
                <TableCell>
                  {invoice.branchId ? (branchName(invoice.branchId) || '—') : (
                    <Chip size="small" variant="outlined" color="warning" label="بلا مركز"
                      title="بطاقةُ صاحبِ الفاتورة لم تُنسب لمركز: تُرى للمالك والمحاسبة وحدهما" />
                  )}
                </TableCell>
                <TableCell>{lira(invoice.total)}</TableCell>
                <TableCell>{new Date(invoice.date).toLocaleDateString('ar-EG')}</TableCell>
                <TableCell>{new Date(invoice.dueDate).toLocaleDateString('ar-EG')}</TableCell>
                <TableCell>
                  <Chip 
                    label={invoice.isPaid ? 'مدفوعة' : (new Date(invoice.dueDate) < new Date() ? 'متأخرة' : 'غير مدفوعة')}
                    color={invoice.isPaid ? 'success' : (new Date(invoice.dueDate) < new Date() ? 'error' : 'warning')}
                    size="small"
                  />
                </TableCell>
                <TableCell>
                  <Tooltip title="عرض الفاتورة">
                    <IconButton size="small" onClick={() => { setSelectedInvoice(invoice); setViewDialogOpen(true); }}>
                      <VisibilityIcon fontSize="small" />
                    </IconButton>
                  </Tooltip>
                  {!invoice.isPaid && (
                    <Tooltip title="تحصيل الفاتورة">
                      <IconButton size="small" color="success" onClick={() => openPayDialog(invoice)}>
                        <PaidIcon fontSize="small" />
                      </IconButton>
                    </Tooltip>
                  )}
                  <Tooltip title="طباعة الإيصال الحراري">
                    <IconButton size="small" onClick={() => printRow(invoice.id, '80mm')}>
                      <PrintIcon fontSize="small" />
                    </IconButton>
                  </Tooltip>
                  <Tooltip title="نسخة PDF">
                    <IconButton size="small" onClick={() => openInvoicePdf(invoice.id)}>
                      <DownloadIcon fontSize="small" />
                    </IconButton>
                  </Tooltip>
                </TableCell>
              </TableRow>
            ))}
            {invoices.length === 0 && (
              <TableRow>
                <TableCell colSpan={9} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                  {error ? 'لا فواتير معروضة لأن التحميل لم ينجح.' : 'لا فواتير في هذا النطاق.'}
                </TableCell>
              </TableRow>
            )}
          </TableBody>
        </Table>

        <TablePagination
          rowsPerPageOptions={[10, 25, 50, 100]}
          component="div"
          count={total}
          rowsPerPage={rowsPerPage}
          page={page}
          onPageChange={(_, newPage) => setPage(newPage)}
          onRowsPerPageChange={(e) => {
            setRowsPerPage(parseInt(e.target.value, 10));
            setPage(0);
          }}
          labelRowsPerPage="عدد الصفوف:"
        />
      </TableContainer>

      {/* نافذة إنشاء فاتورة */}
      <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>فاتورة جديدة</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 1 }}>
            <Grid item xs={12}>
              <FormControl fullWidth>
                <InputLabel>العميل</InputLabel>
                <Select value={formData.clientId} onChange={(e) => setFormData({ ...formData, clientId: e.target.value })} label="العميل">
                  {clients.map((c) => (
                    <MenuItem key={c.id} value={c.id}>{c.fullName} - {c.username}</MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="المبلغ" type="number" value={formData.amount} onChange={(e) => setFormData({ ...formData, amount: e.target.value })} InputProps={{ startAdornment: <InputAdornment position="start">{currencySymbol('SYP')}</InputAdornment> }} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="تاريخ الاستحقاق" type="date" value={formData.dueDate} onChange={(e) => setFormData({ ...formData, dueDate: e.target.value })} InputLabelProps={{ shrink: true }} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
          <Button onClick={handleSubmit} variant="contained" disabled={submitting}>
            {submitting ? <CircularProgress size={24} /> : 'إنشاء الفاتورة'}
          </Button>
        </DialogActions>
      </Dialog>

      {/* نافذة عرض الفاتورة */}
      <Dialog open={viewDialogOpen} onClose={() => setViewDialogOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>تفاصيل الفاتورة</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          {selectedInvoice && (
            <Box>
              <Grid container spacing={2}>
                <Grid item xs={6}>
                  <Typography variant="body2" color="textSecondary">رقم الفاتورة</Typography>
                  <Typography variant="h6">{selectedInvoice.invoiceNumber}</Typography>
                </Grid>
                <Grid item xs={6}>
                  <Typography variant="body2" color="textSecondary">التاريخ</Typography>
                  <Typography variant="h6">{new Date(selectedInvoice.date).toLocaleDateString('ar-EG')}</Typography>
                </Grid>
                <Grid item xs={6}>
                  <Typography variant="body2" color="textSecondary">العميل</Typography>
                  <Typography>{selectedInvoice.clientName}</Typography>
                </Grid>
                <Grid item xs={6}>
                  <Typography variant="body2" color="textSecondary">تاريخ الاستحقاق</Typography>
                  <Typography>{new Date(selectedInvoice.dueDate).toLocaleDateString('ar-EG')}</Typography>
                </Grid>
                <Grid item xs={12}>
                  <Divider sx={{ my: 2 }} />
                  <Typography variant="body2" color="textSecondary">المبلغ</Typography>
                  <Typography variant="h4" color="primary">{lira(selectedInvoice.total)}</Typography>
                </Grid>
                <Grid item xs={12}>
                  <Typography variant="body2" color="textSecondary">الحالة</Typography>
                  <Chip label={selectedInvoice.isPaid ? 'مدفوعة' : 'غير مدفوعة'} color={selectedInvoice.isPaid ? 'success' : 'warning'} />
                </Grid>
              </Grid>
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          {selectedInvoice && (
            <>
              <Button startIcon={<PrintIcon />} onClick={() => printRow(selectedInvoice.id, '80mm')}>إيصال 80mm</Button>
              <Button startIcon={<PrintIcon />} onClick={() => printRow(selectedInvoice.id, 'a4')}>A4</Button>
              {(selectedInvoice.isPaid || Number(selectedInvoice.paidAmount) > 0) && (
                <Button startIcon={<PaidIcon />} onClick={() => printVoucher(selectedInvoice.id)}>سند تحصيل</Button>
              )}
            </>
          )}
          <Button onClick={() => setViewDialogOpen(false)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      {/* نافذة تحصيل الفاتورة */}
      <Dialog open={payOpen} onClose={() => setPayOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>تحصيل فاتورة {payInvoice?.invoiceNumber}</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          {payInvoice && (
            <Grid container spacing={2} sx={{ mt: 1 }}>
              <Grid item xs={12}>
                <Typography variant="body2" color="text.secondary">
                  المبلغ: {lira(payInvoice.total)}
                </Typography>
              </Grid>
              <Grid item xs={12}>
                <TextField fullWidth select label="الصندوق" value={payForm.cashBoxId}
                  onChange={(e) => setPayForm({ ...payForm, cashBoxId: e.target.value })}>
                  <MenuItem value="">— اختر صندوقاً —</MenuItem>
                  {cashBoxes.map((b) => (
                    <MenuItem key={b.id} value={b.id}>{b.name} — {currencySymbol(boxCurrency(b))}</MenuItem>
                  ))}
                </TextField>
              </Grid>
              <Grid item xs={6}>
                <TextField fullWidth select label="تسوية بـ" value={paySettleCur}
                  onChange={(e) => setPayForm({ ...payForm, settlementCurrency: e.target.value, settlementRate: '' })}
                  disabled={!!paySelectedBox}
                  helperText={paySelectedBox
                    ? 'عملةُ الصندوق المختار'
                    : 'اترك الصندوق ليُختار جيبُ هذه العملة'}>
                  {settleChoices(paySettleCur).map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
                </TextField>
              </Grid>
              {/* الفاتورةُ ليرةٌ دائماً، فلا معنى لسعرِ تسويةٍ بليرةٍ إلى ليرة. */}
              {isForeign(paySettleCur) && (
                <Grid item xs={6}>
                  <TextField fullWidth type="number" label="سعر التسوية" value={payForm.settlementRate}
                    disabled={!maySetRate}
                    onChange={(e) => setPayForm({ ...payForm, settlementRate: e.target.value })}
                    placeholder={settleRate ? String(settleRate) : ''}
                    helperText={maySetRate
                      ? (settleRate ? 'من آخر سعرٍ مسجَّل' : 'لا سعرٌ مسجَّل')
                      : (settleRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
                </Grid>
              )}
            </Grid>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPayOpen(false)}>إلغاء</Button>
          <Button onClick={handlePaySubmit} variant="contained" disabled={submitting}>
            {submitting ? <CircularProgress size={24} /> : 'تحصيل'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}