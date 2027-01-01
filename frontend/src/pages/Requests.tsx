import { useCallback, useEffect, useState } from 'react';
import {
  Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
  Divider, Grid, IconButton, MenuItem, Paper, Stack, Tab, Tabs, Table, TableBody, TableCell,
  TableContainer, TableHead, TableRow, TextField, Typography,
} from '@mui/material';
import { Search as SearchIcon, Visibility as VisibilityIcon } from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import { CHANNELS, boxCurrency, currencyLabel, currencySymbol, isForeign, lira, priced, settleChoices, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT, walletTarget } from '../services/money';

interface OrderSummary {
  id: number;
  orderNumber: string;
  status: string;
  total: number;
  // عملةُ مواد الطلب تصل من الخادم (ClientOrderSummaryDto.Currency)؛ بلاها يُقرأ
  // الدولارُ ليرةً في شاشةٍ تجمع العملتين.
  currency?: string | null;
  itemsCount: number;
  createdAt: string;
  handledAt?: string | null;
  invoiceNumber?: string | null;
}

interface OrderLine {
  productId: number;
  productName?: string | null;
  quantity: number;
  unitPrice: number;
  lineTotal: number;
  available?: number | null;
}

interface OrderDetail extends OrderSummary {
  subTotal?: number;
  notes?: string | null;
  staffNotes?: string | null;
  clientId?: number;
  clientName?: string | null;
  clientPhone?: string | null;
  handledByName?: string | null;
  salesInvoiceId?: number | null;
  items?: OrderLine[];
}

interface InstallSummary {
  id: number;
  requestNumber: string;
  status: string;
  contactName?: string | null;
  phone?: string | null;
  address?: string | null;
  createdAt: string;
  scheduledDate?: string | null;
  preferredDate?: string | null;
  assignedName?: string | null;
}

interface InstallDetail extends InstallSummary {
  clientId?: number;
  clientName?: string | null;
  description?: string | null;
  staffNotes?: string | null;
  assignedTo?: number | null;
  closedAt?: string | null;
}

interface Staff {
  id: number;
  fullName?: string;
  username?: string;
  role?: string;
}

interface ShamCashRow {
  id: number;
  number: string;
  clientId: number;
  clientName?: string | null;
  targetType: string;
  targetId?: number | null;
  targetLabel?: string | null;
  amount: number;
  currency: string;
  currencyLabel?: string | null;
  exchangeRate: number;
  amountBase: number;
  dueAmount: number;
  difference: number;
  status: string;
  transactionRef?: string | null;
  createdAt: string;
  handledAt?: string | null;
  handledByName?: string | null;
  invoiceNumber?: string | null;
  salesInvoiceId?: number | null;
  paymentId?: number | null;
}

interface ShamCashDetail extends ShamCashRow {
  clientPhone?: string | null;
  clientNotes?: string | null;
  staffNotes?: string | null;
  subscriptionId?: number | null;
  planName?: string | null;
  linkedDocumentDeleted?: boolean;
}

const ORDER_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' | 'error' }> = {
  New: { label: 'جديد', tone: 'info' },
  Accepted: { label: 'مقبول', tone: 'warning' },
  Converted: { label: 'محوَّل إلى فاتورة', tone: 'success' },
  Rejected: { label: 'مرفوض', tone: 'error' },
  Cancelled: { label: 'ملغى', tone: 'default' },
};

const INSTALL_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' }> = {
  New: { label: 'بانتظار الجدولة', tone: 'info' },
  Scheduled: { label: 'مجدول', tone: 'warning' },
  Done: { label: 'منجز', tone: 'success' },
  Cancelled: { label: 'ملغى', tone: 'default' },
};

const OPEN_ORDERS = ['New', 'Accepted'];
const OPEN_INSTALLS = ['New', 'Scheduled'];
const OPEN_PAYS = ['Pending'];
const PAGE_SIZE = 20;

// «معلّق» = مالٌ لم يدخل الدفتر بعد ولا خدمة فُعِّلت؛ «مؤكَّد» = للسطر وثيقة.
// الشاشة تعرض الفرقَ بينهما لا الألوان فقط، لأن التأكيد زرٌّ يكتب مالاً.
const PAY_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' | 'error' }> = {
  Pending: { label: 'بانتظار التحقّق', tone: 'warning' },
  Confirmed: { label: 'مؤكَّد', tone: 'success' },
  Rejected: { label: 'مرفوض', tone: 'error' },
  Cancelled: { label: 'ملغى من العميل', tone: 'default' },
};

const day = (s?: string | null) => (s ? new Intl.DateTimeFormat('ar-SY', { dateStyle: 'medium' }).format(new Date(s)) : '—');
const when = (s?: string | null) =>
  (s ? new Intl.DateTimeFormat('ar-SY', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(s)) : '—');
const dash = (v?: string | number | null) => (v === null || v === undefined || v === '' ? '—' : String(v));

const errorMessage = (err: any, fallback: string) => err?.response?.data?.message || fallback;

/** datetime-local يقبل "YYYY-MM-DDTHH:mm" فقط، والقيمة المخزنة UTC. */
const toLocalInput = (iso?: string | null) => {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
};

export default function Requests() {
  const [tab, setTab] = useState(0);
  const [orders, setOrders] = useState<OrderSummary[]>([]);
  const [installs, setInstalls] = useState<InstallSummary[]>([]);
  const [orderTotal, setOrderTotal] = useState(0);
  const [installTotal, setInstallTotal] = useState(0);
  const [orderCounts, setOrderCounts] = useState<Record<string, number>>({});
  const [installCounts, setInstallCounts] = useState<Record<string, number>>({});
  const [page, setPage] = useState(1);
  const [statusFilter, setStatusFilter] = useState('all');
  const [searchInput, setSearchInput] = useState('');
  const [search, setSearch] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [staff, setStaff] = useState<Staff[]>([]);
  const [cashBoxes, setCashBoxes] = useState<any[]>([]);

  const [order, setOrder] = useState<OrderDetail | null>(null);
  const [orderLoading, setOrderLoading] = useState(false);
  const [nextStatus, setNextStatus] = useState('');
  const [staffNotes, setStaffNotes] = useState('');
  const [saving, setSaving] = useState(false);
  const [convertOpen, setConvertOpen] = useState(false);
  const [convertForm, setConvertForm] = useState({
    paymentStatus: 'Paid', paidAmount: '', discount: '0', tax: '0', cashBoxId: '',
    paymentChannel: 'Cash', paymentReference: '', exchangeRate: '', settlementCurrency: '', notes: '',
  });

  const [install, setInstall] = useState<InstallDetail | null>(null);
  const [installLoading, setInstallLoading] = useState(false);
  const [instForm, setInstForm] = useState({ status: 'New', scheduledDate: '', assignedTo: '', staffNotes: '' });

  const [pays, setPays] = useState<ShamCashRow[]>([]);
  const [payTotal, setPayTotal] = useState(0);
  const [payCounts, setPayCounts] = useState<Record<string, number>>({});
  const [pay, setPay] = useState<ShamCashDetail | null>(null);
  const [payLoading, setPayLoading] = useState(false);
  const [payNotes, setPayNotes] = useState('');
  const [payBoxId, setPayBoxId] = useState('');

  const { hasPermission } = useAuth();
  const canManage = hasPermission('requests.manage');
  // التحويل يمسّ المخزون والصندوق، فلا يكفي requests.manage: الخادم يطلب الكودين معاً.
  const canConvert = canManage && hasPermission('sales.manage');
  // تأكيدُ السداد قبضٌ حقيقي: يُقيَّم مالٌ في المحفظة ويكتب فاتورةً أو تجديدًا،
  // فبوّابتُه كبوّابة التحصيل لا كبوّابة قراءة الطلبات.
  const canConfirmPay = canManage && (hasPermission('payments.create') || hasPermission('sales.manage'));

  const load = useCallback(async () => {
    setLoading(true);
    setError('');
    const params: any = { page, pageSize: PAGE_SIZE };
    if (statusFilter !== 'all') params.status = statusFilter;
    if (search.trim()) params.search = search.trim();
    try {
      if (tab === 0) {
        const res = await api.get('/client-requests/orders', { params });
        const p = res.data?.data ?? {};
        setOrders(Array.isArray(p.data) ? p.data : []);
        setOrderTotal(Number(p.total || 0));
        const map: Record<string, number> = {};
        (p.counts || []).forEach((c: any) => { map[c.status] = Number(c.count || 0); });
        setOrderCounts(map);
      } else if (tab === 1) {
        const res = await api.get('/client-requests/installations', { params });
        const p = res.data?.data ?? {};
        setInstalls(Array.isArray(p.data) ? p.data : []);
        setInstallTotal(Number(p.total || 0));
        const map: Record<string, number> = {};
        (p.counts || []).forEach((c: any) => { map[c.status] = Number(c.count || 0); });
        setInstallCounts(map);
      } else {
        const res = await api.get('/shamcash-payments', { params });
        const p = res.data?.data ?? {};
        setPays(Array.isArray(p.data) ? p.data : []);
        setPayTotal(Number(p.total || 0));
        const map: Record<string, number> = {};
        (p.counts || []).forEach((c: any) => { map[c.status] = Number(c.count || 0); });
        setPayCounts(map);
      }
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر تحميل الطلبات'));
    } finally {
      setLoading(false);
    }
  }, [tab, page, statusFilter, search]);

  useEffect(() => {
    setPage(1);
  }, [tab, statusFilter, search]);

  useEffect(() => {
    load();
  }, [load]);

  // صلاحيات الموظف مختلفة: من لا يملك users.view أو cashboxes.view يرى القائمة فارغة
  // ويحوَّل بلا صندوق (الخادم يختار صندوق المبيعات الافتراضي) أو بلا فني.
  useEffect(() => {
    let alive = true;
    Promise.all([
      api.get('/users', { params: { pageSize: 200 } })
        .then((r) => { noteRead('الموظفون'); return r; })
        .catch((err) => { noteUnread('الموظفون', err); return null; }),
      api.get('/cash-boxes')
        .then((r) => { noteRead('الصناديق'); return r; })
        .catch((err) => { noteUnread('الصناديق', err); return null; }),
    ]).then(([u, b]) => {
      if (!alive) return;
      const ud = u?.data?.data?.data ?? u?.data?.data ?? [];
      setStaff(Array.isArray(ud) ? ud : []);
      const bd = b?.data?.data ?? b?.data ?? [];
      const boxes = Array.isArray(bd) ? bd : [];
      setCashBoxes(boxes);
      // التحويلُ بلا صندوقٍ محددٍ يتركُ الخادمَ يختارُ «صندوقَ المبيعاتِ الافتراضيَّ»:
      // قرارٌ ماليٌّ يُتَّخذُ لأنَّ الرحلةَ سقطتْ، لا لأنَّ الموظفَ أرادَ ذلكَ.
      const sales = boxes.find((x: any) => x.code === 'SALES');
      if (sales) setConvertForm((f) => ({ ...f, cashBoxId: String(sales.id) }));
    });
    return () => { alive = false; };
  }, []);

  const openOrder = async (id: number) => {
    setOrderLoading(true);
    setError('');
    setOrder({ id } as OrderDetail);
    setStaffNotes('');
    try {
      const res = await api.get(`/client-requests/orders/${id}`);
      const d: OrderDetail = res.data?.data ?? null;
      setOrder(d);
      setNextStatus(d?.status || 'New');
      setStaffNotes(d?.staffNotes || '');
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر فتح الطلب'));
      setOrder(null);
    } finally {
      setOrderLoading(false);
    }
  };

  const saveOrderStatus = async () => {
    if (!order) return;
    setSaving(true);
    setError('');
    try {
      const res = await api.put(`/client-requests/orders/${order.id}/status`, {
        status: nextStatus,
        staffNotes: staffNotes.trim() || null,
      });
      setOrder(res.data?.data ?? null);
      setSuccess(res.data?.message || 'تم تحديث حالة الطلب');
      load();
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر تحديث حالة الطلب'));
    } finally {
      setSaving(false);
    }
  };

  const openConvert = () => {
    setError('');
    const total = Number(order?.total || 0);
    // صندوقُ المبيعات المُهيّأ قد يكون جيبَ ليرةٍ وطلبُ اليوم دولاراً: الخادمُ يرفض
    // الجيبَ مخالفَ العملة، فالشاشةُ تُخليه ويُختارُ تلقائياً بدل أن تُفاجئ بالخطأ.
    const cur = (order?.currency || 'SYP').toUpperCase();
    const preselected = cashBoxes.find((b: any) => String(b.id) === String(convertForm.cashBoxId));
    const box = preselected && boxCurrency(preselected) !== cur ? '' : convertForm.cashBoxId;
    setConvertForm({
      paymentStatus: 'Paid',
      paidAmount: String(total),
      discount: '0',
      tax: '0',
      cashBoxId: box,
      paymentChannel: 'Cash',
      paymentReference: '',
      exchangeRate: '',
      settlementCurrency: '',
      notes: '',
    });
    setConvertOpen(true);
  };

  const submitConvert = async () => {
    if (!order) return;
    setSaving(true);
    setError('');
    try {
      const res = await api.post(`/client-requests/orders/${order.id}/convert`, {
        paymentStatus: convertForm.paymentStatus,
        paidAmount: convertForm.paymentStatus === 'Unpaid' ? null : Number(convertForm.paidAmount) || 0,
        discount: Number(convertForm.discount) || 0,
        tax: Number(convertForm.tax) || 0,
        cashBoxId: convertForm.cashBoxId ? Number(convertForm.cashBoxId) : null,
        paymentChannel: convertForm.paymentChannel,
        paymentReference: convertForm.paymentReference.trim() || null,
        // صفرٌ = «آخرُ سعرٍ مسجَّل» عند الخادم، وبلا سعرٍ مسجَّل يرفضُ التحويل كلَّه:
        // الشاشةُ تترك للموظّف أن يسمّيَ السعرَ بدل أن يُفاجأ بالرفضِ بعد الضغط.
        exchangeRate: Number(convertForm.exchangeRate) || 0,
        // عملةُ المالِ لا عملةُ المستند: الخادمُ يقرأُها تسويةً، وإهمالُها يترك
        // الفاتورةَ تُقيَّم في أيِّ جيبٍ يختارُه هو.
        currency: convertSettleCur,
        notes: convertForm.notes.trim() || null,
      });
      const invoiceNumber = res.data?.data?.invoiceNumber;
      setConvertOpen(false);
      setOrder(null);
      setSuccess(invoiceNumber ? `أُنشئت الفاتورة ${invoiceNumber}` : res.data?.message || 'تم التحويل');
      load();
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر تحويل الطلب إلى فاتورة'));
    } finally {
      setSaving(false);
    }
  };

  // عملةُ مواد الطلب هي عملةُ الفاتورة المولّدة، والصندوقُ هو جيبُ المال: الخادمُ
  // يرفض جيباً بعملةٍ مخالفة، فتُقال هنا قبل الضغط لا بعدَه.
  const orderCurrency = (order?.currency || 'SYP').toUpperCase();
  const convertBox = cashBoxes.find((b: any) => String(b.id) === String(convertForm.cashBoxId));
  const convertClash = !!convertBox && boxCurrency(convertBox) !== orderCurrency;
  // الجيبُ يسيرُ خلف الصندوق: بلاهُ تبقى التسويةُ عملةَ المستند كما يقرّر الخادم،
  // ومن سمّى صندوقاً فقد سمّى جيبَه — فلا تُعرض عليه عملةٌ يخالفها فيُرفض التحويل.
  const convertSettleCur = convertBox
    ? boxCurrency(convertBox)
    : (convertForm.settlementCurrency || orderCurrency).toUpperCase();
  const showConvertSettle = isForeign(orderCurrency) || convertSettleCur !== orderCurrency;
  const { rate: orderDocRate } = useLatestRate(orderCurrency);
  // الطلبُ يتحوّلُ فاتورةً بسعرِ الدفترِ، إلا على يدٍ تسمّي رمزَ التسعيرِ.
  const maySetRate = useRateAuthority();

  const openInstall = async (id: number) => {
    setInstallLoading(true);
    setError('');
    setInstall({ id } as InstallDetail);
    try {
      const res = await api.get(`/client-requests/installations/${id}`);
      const d: InstallDetail = res.data?.data ?? null;
      setInstall(d);
      setInstForm({
        status: d?.status || 'New',
        scheduledDate: toLocalInput(d?.scheduledDate),
        assignedTo: d?.assignedTo ? String(d.assignedTo) : '',
        staffNotes: d?.staffNotes || '',
      });
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر فتح طلب التركيب'));
      setInstall(null);
    } finally {
      setInstallLoading(false);
    }
  };

  const saveInstall = async () => {
    if (!install) return;
    setSaving(true);
    setError('');
    try {
      // وقت بالمساء المحلي لا UTC: الخادم يخزّن ما يصله كما هو، فـ toISOString()
      // كانت تنقص الموعد ثلاث ساعات بين ما يختاره الموظف وما يراه العميل.
      const res = await api.put(`/client-requests/installations/${install.id}`, {
        status: instForm.status,
        scheduledDate: instForm.scheduledDate ? `${instForm.scheduledDate.slice(0, 16)}:00` : null,
        assignedTo: instForm.assignedTo ? Number(instForm.assignedTo) : null,
        staffNotes: instForm.staffNotes.trim() || null,
      });
      setInstall(res.data?.data ?? null);
      if (res.data?.data) setInstForm((f) => ({ ...f, status: res.data.data.status || f.status }));
      setSuccess(res.data?.message || 'تم تحديث طلب التركيب');
      load();
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر تحديث طلب التركيب'));
    } finally {
      setSaving(false);
    }
  };

  const walletBoxId = (code: string) => String(cashBoxes.find((b: any) => b.code === code)?.id || '');

  const openPay = async (id: number) => {
    setPayLoading(true);
    setError('');
    setPay({ id } as ShamCashDetail);
    setPayNotes('');
    setPayBoxId('');
    try {
      const res = await api.get(`/shamcash-payments/${id}`);
      const d: ShamCashDetail | null = res.data?.data ?? null;
      setPay(d);
      // الصندوقُ المُقترَح هو جيبُ المحفظة المطابق لعملتها؛ تركُه فارغاً يعطي القرار
      // للخدمة فتُقيَّم القيمةَ في حساب المحفظة مباشرةً بلا حركةِ صندوق.
      if (d) setPayBoxId(d.currency === 'USD' ? walletBoxId('SHAMCASH-USD') : walletBoxId('SHAMCASH'));
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر فتح طلب السداد'));
      setPay(null);
    } finally {
      setPayLoading(false);
    }
  };

  const confirmPay = async () => {
    if (!pay) return;
    setSaving(true);
    setError('');
    try {
      const res = await api.post(`/shamcash-payments/${pay.id}/confirm`, {
        notes: payNotes.trim() || null,
        cashBoxId: payBoxId ? Number(payBoxId) : null,
      });
      setPay(null);
      setSuccess(res.data?.message || 'أُكِّد السداد ودخل الدفتر');
      load();
    } catch (err: any) {
      // الرفضُ رسالةٌ عربية من الخادم لا رمز حالة: «سبقك موظّفٌ آخر» يجب أن تُقرأ.
      // لذا بعد load، لا قبلها — فتلك تبدأ بسطرٍ يمسح كل رسالة.
      load();
      setError(errorMessage(err, 'تعذّر تأكيد السداد'));
    } finally {
      setSaving(false);
    }
  };

  const rejectPay = async () => {
    if (!pay) return;
    if (payNotes.trim().length < 3) {
      setError('اكتب سبب الرفض — يظهر للمشترك في بوابته');
      return;
    }
    setSaving(true);
    setError('');
    try {
      const res = await api.post(`/shamcash-payments/${pay.id}/reject`, { notes: payNotes.trim() });
      setPay(null);
      setSuccess(res.data?.message || 'رُفض طلب السداد');
      load();
    } catch (err: any) {
      setError(errorMessage(err, 'تعذّر رفض طلب السداد'));
    } finally {
      setSaving(false);
    }
  };

  const openOrderCount = OPEN_ORDERS.reduce((s, k) => s + (orderCounts[k] || 0), 0);
  const openInstallCount = OPEN_INSTALLS.reduce((s, k) => s + (installCounts[k] || 0), 0);
  const openPayCount = OPEN_PAYS.reduce((s, k) => s + (payCounts[k] || 0), 0);
  const total = tab === 0 ? orderTotal : tab === 1 ? installTotal : payTotal;
  const statusMap: Record<string, { label: string; tone: any }> =
    tab === 0 ? ORDER_STATUS : tab === 1 ? INSTALL_STATUS : PAY_STATUS;

  return (
    <Box>
      <Stack direction="row" spacing={2} alignItems="center" sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>طلبات العملاء</Typography>
          <Typography variant="body2" color="text.secondary">
            طلبات الشراء والتركيب الواردة من بوابة العميل، ووعود السداد بشام كاش بانتظار التحقّق.
          </Typography>
        </Box>
        <Box sx={{ flexGrow: 1 }} />
        <TextField
          size="small"
          label={tab === 0 ? 'رقم الطلب أو العميل' : tab === 1 ? 'رقم الطلب أو العميل أو الهاتف' : 'رقم السداد أو رقم العملية أو العميل'}
          value={searchInput}
          onChange={(e) => setSearchInput(e.target.value)}
          onKeyDown={(e) => { if (e.key === 'Enter') setSearch(searchInput.trim()); }}
          sx={{ minWidth: { xs: 220, sm: 300 } }}
          InputProps={{
            startAdornment: (
              <IconButton edge="start" size="small" onClick={() => setSearch(searchInput.trim())} aria-label="بحث">
                <SearchIcon fontSize="small" />
              </IconButton>
            ),
          }}
        />
        <TextField
          select
          size="small"
          label="الحالة"
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value)}
          sx={{ minWidth: 170 }}
        >
          <MenuItem value="all">كل الحالات</MenuItem>
          {Object.entries(statusMap).map(([value, meta]) => (
            <MenuItem key={value} value={value}>{meta.label}</MenuItem>
          ))}
        </TextField>
      </Stack>

      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

      <Paper>
        <Tabs
          value={tab}
          onChange={(_, v: number) => setTab(v)}
          variant="scrollable"
          scrollButtons="auto"
          sx={{ borderBottom: 1, borderColor: 'divider' }}
        >
          <Tab label={openOrderCount ? `طلبات الشراء (${openOrderCount})` : 'طلبات الشراء'} />
          <Tab label={openInstallCount ? `طلبات التركيب (${openInstallCount})` : 'طلبات التركيب'} />
          <Tab label={openPayCount ? `سداد شام كاش (${openPayCount})` : 'سداد شام كاش'} />
        </Tabs>

        {tab === 0 ? (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>رقم الطلب</TableCell>
                  <TableCell>المواد</TableCell>
                  <TableCell align="right">المبلغ</TableCell>
                  <TableCell>الحالة</TableCell>
                  <TableCell>الفاتورة</TableCell>
                  <TableCell>التاريخ</TableCell>
                  <TableCell width={64} align="center">إجراء</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {loading ? (
                  <TableRow>
                    <TableCell colSpan={7} align="center"><CircularProgress size={22} /></TableCell>
                  </TableRow>
                ) : orders.length === 0 ? (
                  <TableRow>
                    <TableCell colSpan={7} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                      لا طلبات شراء مطابقة
                    </TableCell>
                  </TableRow>
                ) : orders.map((o) => (
                  <TableRow key={o.id} hover>
                    <TableCell sx={{ fontWeight: 700 }}>{o.orderNumber}</TableCell>
                    <TableCell>{o.itemsCount}</TableCell>
                    <TableCell align="right" sx={{ fontVariantNumeric: 'tabular-nums' }}>{priced(o.total, o.currency)}</TableCell>
                    <TableCell>
                      <Chip size="small" label={ORDER_STATUS[o.status]?.label || o.status} color={ORDER_STATUS[o.status]?.tone || 'default'} />
                    </TableCell>
                    <TableCell>{dash(o.invoiceNumber)}</TableCell>
                    <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{day(o.createdAt)}</TableCell>
                    <TableCell align="center">
                      <IconButton size="small" onClick={() => openOrder(o.id)} aria-label={`عرض ${o.orderNumber}`}>
                        <VisibilityIcon fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        ) : tab === 1 ? (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>رقم الطلب</TableCell>
                  <TableCell>العميل / الهاتف</TableCell>
                  <TableCell>العنوان</TableCell>
                  <TableCell>الحالة</TableCell>
                  <TableCell>يناسب العميل</TableCell>
                  <TableCell>موعد الفريق</TableCell>
                  <TableCell>الفني</TableCell>
                  <TableCell width={64} align="center">إجراء</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {loading ? (
                  <TableRow>
                    <TableCell colSpan={8} align="center"><CircularProgress size={22} /></TableCell>
                  </TableRow>
                ) : installs.length === 0 ? (
                  <TableRow>
                    <TableCell colSpan={8} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                      لا طلبات تركيب مطابقة
                    </TableCell>
                  </TableRow>
                ) : installs.map((r) => (
                  <TableRow key={r.id} hover>
                    <TableCell sx={{ fontWeight: 700 }}>{r.requestNumber}</TableCell>
                    <TableCell>
                      {dash(r.contactName)}
                      <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                        {dash(r.phone)}
                      </Typography>
                    </TableCell>
                    <TableCell sx={{ maxWidth: 260 }}>{dash(r.address)}</TableCell>
                    <TableCell>
                      <Chip size="small" label={INSTALL_STATUS[r.status]?.label || r.status} color={INSTALL_STATUS[r.status]?.tone || 'default'} />
                    </TableCell>
                    <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{day(r.preferredDate)}</TableCell>
                    <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{when(r.scheduledDate)}</TableCell>
                    <TableCell>{dash(r.assignedName)}</TableCell>
                    <TableCell align="center">
                      <IconButton size="small" onClick={() => openInstall(r.id)} aria-label={`عرض ${r.requestNumber}`}>
                        <VisibilityIcon fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        ) : (
          <TableContainer>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>رقم السداد</TableCell>
                  <TableCell>العميل</TableCell>
                  <TableCell>يُسَدَّد لـ</TableCell>
                  <TableCell align="right">المبلغ</TableCell>
                  <TableCell>رقم العملية</TableCell>
                  <TableCell>الحالة</TableCell>
                  <TableCell>التاريخ</TableCell>
                  <TableCell width={64} align="center">إجراء</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {loading ? (
                  <TableRow>
                    <TableCell colSpan={8} align="center"><CircularProgress size={22} /></TableCell>
                  </TableRow>
                ) : pays.length === 0 ? (
                  <TableRow>
                    <TableCell colSpan={8} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                      لا طلبات سداد مطابقة — لا مالَ هنا قبل أن يرفع مشتركٌ إيصالاً.
                    </TableCell>
                  </TableRow>
                ) : pays.map((p) => (
                  <TableRow key={p.id} hover>
                    <TableCell sx={{ fontWeight: 700 }}>{p.number}</TableCell>
                    <TableCell>{dash(p.clientName)}</TableCell>
                    <TableCell>{dash(p.targetLabel)}</TableCell>
                    <TableCell align="right" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                      {priced(p.amount, p.currency)}
                      {p.currency !== 'SYP' && (
                        <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                          = {lira(p.amountBase)} بسعر {Number(p.exchangeRate || 0).toLocaleString('en-US')}
                        </Typography>
                      )}
                      {/* الفرقُ يظهر حين تغيّر المستحقُّ بعد الوعد: قبل التأكيد لا بعدَه. */}
                      {p.status === 'Pending' && Math.abs(Number(p.difference || 0)) > 1 && (
                        <Typography variant="caption" color="error" sx={{ display: 'block' }}>
                          فرق {lira(p.difference)} عن المستحقّ
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell sx={{ direction: 'ltr', textAlign: 'right' }}>{dash(p.transactionRef)}</TableCell>
                    <TableCell>
                      <Chip size="small" label={PAY_STATUS[p.status]?.label || p.status} color={PAY_STATUS[p.status]?.tone || 'default'} />
                      {p.handledByName && (
                        <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                          {p.handledByName}
                        </Typography>
                      )}
                      {p.invoiceNumber && (
                        <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                          {p.invoiceNumber}
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{day(p.createdAt)}</TableCell>
                    <TableCell align="center">
                      <IconButton size="small" onClick={() => openPay(p.id)} aria-label={`عرض ${p.number}`}>
                        <VisibilityIcon fontSize="small" />
                      </IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>
        )}

        <Stack direction="row" spacing={1} alignItems="center" sx={{ p: 1.5, justifyContent: 'center' }}>
          <Button size="small" disabled={page <= 1 || loading} onClick={() => setPage((p) => p - 1)}>السابق</Button>
          <Typography variant="body2" color="text.secondary">
            {total ? `${(page - 1) * PAGE_SIZE + 1}–${Math.min(page * PAGE_SIZE, total)} من ${total}` : 'لا نتائج'}
          </Typography>
          <Button size="small" disabled={page * PAGE_SIZE >= total || loading} onClick={() => setPage((p) => p + 1)}>التالي</Button>
        </Stack>
      </Paper>

      {/* تفاصيل طلب الشراء */}
      <Dialog open={!!order || orderLoading} onClose={() => setOrder(null)} maxWidth="md" fullWidth>
        <DialogTitle>
          <Stack direction="row" spacing={1.5} alignItems="center" sx={{ flexWrap: 'wrap', gap: 1.5 }}>
            <Typography variant="h6" component="span" fontWeight={800}>{order?.orderNumber || 'الطلب'}</Typography>
            {order?.status && (
              <Chip size="small" label={ORDER_STATUS[order.status]?.label || order.status} color={ORDER_STATUS[order.status]?.tone || 'default'} />
            )}
            {order?.invoiceNumber && <Chip size="small" color="success" variant="outlined" label={`فاتورة ${order.invoiceNumber}`} />}
          </Stack>
        </DialogTitle>
        <DialogContent>
          {orderLoading || !order ? (
            <Box sx={{ py: 4, textAlign: 'center' }}><CircularProgress size={24} /></Box>
          ) : (
            <Box>
              <Grid container spacing={2} sx={{ mb: 1 }}>
                <Grid item xs={12} sm={4}>
                  <Typography variant="caption" color="text.secondary">العميل</Typography>
                  <Typography variant="body2" fontWeight={700}>{dash(order.clientName)}</Typography>
                </Grid>
                <Grid item xs={6} sm={4}>
                  <Typography variant="caption" color="text.secondary">هاتف العميل</Typography>
                  <Typography variant="body2">{dash(order.clientPhone)}</Typography>
                </Grid>
                <Grid item xs={6} sm={4}>
                  <Typography variant="caption" color="text.secondary">تاريخ الطلب</Typography>
                  <Typography variant="body2">{when(order.createdAt)}</Typography>
                </Grid>
                <Grid item xs={6} sm={4}>
                  <Typography variant="caption" color="text.secondary">آخر معالجة</Typography>
                  <Typography variant="body2">
                    {order.handledAt ? `${when(order.handledAt)}${order.handledByName ? ` — ${order.handledByName}` : ''}` : 'لم تُعالج بعد'}
                  </Typography>
                </Grid>
                <Grid item xs={6} sm={4}>
                  <Typography variant="caption" color="text.secondary">الإجمالي</Typography>
                  <Typography variant="body2" fontWeight={800} color="primary.main">{priced(order.total, order.currency)}</Typography>
                </Grid>
                <Grid item xs={12} sm={4}>
                  <Typography variant="caption" color="text.secondary">ملاحظة العميل</Typography>
                  <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>{order.notes?.trim() || 'لا شيء'}</Typography>
                </Grid>
              </Grid>

              <Divider sx={{ my: 1.5 }} />
              <TableContainer sx={{ border: '1px solid', borderColor: 'divider', borderRadius: 1 }}>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>المادة</TableCell>
                      <TableCell align="center">الكمية</TableCell>
                      <TableCell align="right">السعر</TableCell>
                      <TableCell align="right">الإجمالي</TableCell>
                      <TableCell align="center">المتوفر</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {(order.items || []).map((l) => {
                      const short = l.available != null && Number(l.quantity) > Number(l.available);
                      return (
                        <TableRow key={l.productId}>
                          <TableCell>{dash(l.productName)}</TableCell>
                          <TableCell align="center">{Number(l.quantity)}</TableCell>
                          <TableCell align="right">{priced(l.unitPrice, order.currency)}</TableCell>
                          <TableCell align="right">{priced(l.lineTotal, order.currency)}</TableCell>
                          <TableCell align="center">
                            <Chip
                              size="small"
                              variant={short ? 'filled' : 'outlined'}
                              color={short ? 'warning' : 'default'}
                              label={l.available == null ? '—' : String(l.available)}
                            />
                          </TableCell>
                        </TableRow>
                      );
                    })}
                    {(order.items || []).length === 0 && (
                      <TableRow>
                        <TableCell colSpan={5} align="center" sx={{ py: 2, color: 'text.secondary' }}>
                          الطلب بلا مواد
                        </TableCell>
                      </TableRow>
                    )}
                  </TableBody>
                </Table>
              </TableContainer>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                «المتوفر» لحظة العرض: نقصه يعني أن التحويل سيُرفض حتى تُدخل المخزون.
              </Typography>

              {canManage && (
                <Grid container spacing={2} sx={{ mt: 0.5 }}>
                  <Grid item xs={12} sm={4}>
                    <TextField
                      select
                      fullWidth
                      size="small"
                      label="الحالة"
                      value={nextStatus}
                      onChange={(e) => setNextStatus(e.target.value)}
                    >
                      {Object.entries(ORDER_STATUS)
                        .filter(([key]) => key !== 'Converted' || order.status === 'Converted')
                        .map(([value, meta]) => (
                          <MenuItem key={value} value={value}>{meta.label}</MenuItem>
                        ))}
                    </TextField>
                  </Grid>
                  <Grid item xs={12} sm={8}>
                    <TextField
                      fullWidth
                      size="small"
                      multiline
                      minRows={2}
                      maxRows={4}
                      label="ردّ الإدارة (يظهر للعميل)"
                      value={staffNotes}
                      onChange={(e) => setStaffNotes(e.target.value)}
                      inputProps={{ maxLength: 1000 }}
                    />
                  </Grid>
                </Grid>
              )}
            </Box>
          )}
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2, flexWrap: 'wrap', gap: 1 }}>
          <Button onClick={() => setOrder(null)}>إغلاق</Button>
          {canManage && order && order.status !== 'Converted' && (
            <Button
              variant="outlined"
              onClick={saveOrderStatus}
              disabled={saving || (nextStatus === order.status && staffNotes.trim() === (order.staffNotes || '').trim())}
            >
              حفظ الحالة
            </Button>
          )}
          {canConvert && order && order.status !== 'Converted' && (
            <Button variant="contained" onClick={openConvert} disabled={saving}>
              تحويل إلى فاتورة بيع
            </Button>
          )}
        </DialogActions>
      </Dialog>

      {/* تحويل الطلب فاتورةً */}
      <Dialog open={convertOpen} onClose={() => setConvertOpen(false)} maxWidth="xs" fullWidth>
        <DialogTitle>فاتورة للطلب {order?.orderNumber}</DialogTitle>
        <DialogContent>
          <Alert severity="info" sx={{ mb: 1.5 }}>
            التحويل يُنقص المخزون ويكتب قيداً ويُسجّل تحجيماً في الصندوق — لا رجوع تلقائي عند حذف الفاتورة.
          </Alert>
          <Stack spacing={1.5}>
            <TextField
              select
              fullWidth
              size="small"
              label="حالة الدفع"
              value={convertForm.paymentStatus}
              onChange={(e) => {
                const v = e.target.value;
                setConvertForm({
                  ...convertForm,
                  paymentStatus: v,
                  paidAmount: v === 'Paid' ? String(Number(order?.total || 0)) : v === 'Unpaid' ? '' : convertForm.paidAmount,
                });
              }}
            >
              <MenuItem value="Paid">مدفوعة</MenuItem>
              <MenuItem value="Partial">جزئية</MenuItem>
              <MenuItem value="Unpaid">غير مدفوعة</MenuItem>
            </TextField>
            {convertForm.paymentStatus !== 'Unpaid' && (
              <TextField
                fullWidth
                size="small"
                type="number"
                label={`المبلغ المدفوع (${currencySymbol(order?.currency)})`}
                value={convertForm.paidAmount}
                onChange={(e) => setConvertForm({ ...convertForm, paidAmount: e.target.value })}
                inputProps={{ min: 0, max: Number(order?.total || 0) }}
              />
            )}
            <TextField
              select
              fullWidth
              size="small"
              label="طريقة الدفع"
              value={convertForm.paymentChannel}
              onChange={(e) => setConvertForm({ ...convertForm, paymentChannel: e.target.value })}
              helperText={walletTarget(convertForm.paymentChannel, order?.currency)}
            >
              {CHANNELS.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
            </TextField>
            {convertForm.paymentChannel !== 'Cash' && (
              <TextField
                fullWidth
                size="small"
                label="رقم العملية الخارجي"
                value={convertForm.paymentReference}
                onChange={(e) => setConvertForm({ ...convertForm, paymentReference: e.target.value })}
                inputProps={{ maxLength: 80 }}
                helperText="يُطبع في الفاتورة للرجوع إليه"
              />
            )}
            {cashBoxes.length > 0 && (
              <TextField
                select
                fullWidth
                size="small"
                label="الصندوق"
                value={convertForm.cashBoxId}
                helperText="اتركه على «الافتراضي» ليُختار صندوقُ عملةِ الطلب تلقائياً"
                onChange={(e) => setConvertForm({ ...convertForm, cashBoxId: e.target.value })}
              >
                <MenuItem value="">الافتراضي (صندوق المبيعات)</MenuItem>
                {cashBoxes.map((b: any) => (
                  <MenuItem key={b.id} value={String(b.id)} disabled={boxCurrency(b) !== orderCurrency}>
                    {`${b.name || b.code} — ${currencyLabel(boxCurrency(b))}`}
                  </MenuItem>
                ))}
              </TextField>
            )}
            {showConvertSettle && (
              <TextField
                select
                fullWidth
                size="small"
                label="تسوية بـ"
                value={convertSettleCur}
                disabled={!!convertBox}
                helperText={convertBox ? 'عملةُ الصندوق المختار' : 'جيبُ المالِ الذي يدخله ثمنُ الطلب'}
                onChange={(e) => setConvertForm({ ...convertForm, settlementCurrency: e.target.value })}
              >
                {settleChoices(convertSettleCur).map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
              </TextField>
            )}
            {isForeign(orderCurrency) && (
              <TextField
                fullWidth
                size="small"
                type="number"
                label={`سعر ${currencySymbol(orderCurrency)} يومَ التحويل`}
                value={convertForm.exchangeRate}
                disabled={!maySetRate}
                onChange={(e) => setConvertForm({ ...convertForm, exchangeRate: e.target.value })}
                placeholder={orderDocRate ? String(orderDocRate) : ''}
                helperText={maySetRate
                  ? (orderDocRate ? 'من آخر سعرٍ مسجَّل — يُبقي الدفترُ عليه لحظةَ التحويل' : 'لا سعرٌ مسجَّل — أدخله وإلا رُفض التحويل')
                  : (orderDocRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)}
              />
            )}
            <Grid container spacing={1.5}>
              <Grid item xs={6}>
                <TextField
                  fullWidth
                  size="small"
                  type="number"
                  label={`خصم (${currencySymbol(order?.currency)})`}
                  value={convertForm.discount}
                  onChange={(e) => setConvertForm({ ...convertForm, discount: e.target.value })}
                  inputProps={{ min: 0 }}
                />
              </Grid>
              <Grid item xs={6}>
                <TextField
                  fullWidth
                  size="small"
                  type="number"
                  label={`ضريبة (${currencySymbol(order?.currency)})`}
                  value={convertForm.tax}
                  onChange={(e) => setConvertForm({ ...convertForm, tax: e.target.value })}
                  inputProps={{ min: 0 }}
                />
              </Grid>
            </Grid>
            <TextField
              fullWidth
              size="small"
              multiline
              minRows={2}
              maxRows={4}
              label="ملاحظة (تظهر للعميل كردّ الإدارة)"
              value={convertForm.notes}
              onChange={(e) => setConvertForm({ ...convertForm, notes: e.target.value })}
              inputProps={{ maxLength: 1000 }}
            />
            {convertClash && (
              <Alert severity="error">
                {`الصندوقُ بـ${currencyLabel(boxCurrency(convertBox))} وموادُ الطلبِ بـ${currencyLabel(orderCurrency)} — `
                    + 'اختر صندوقَ عملتِه أو اتركه على «الافتراضي».'}
              </Alert>
            )}
            <Typography variant="body2" fontWeight={700}>
              {`الإجمالي بعد الخصم والضريبة: ${priced(
                Math.max(0, Number(order?.total || 0) + (Number(convertForm.tax) || 0) - (Number(convertForm.discount) || 0)),
                order?.currency,
              )}`}
            </Typography>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setConvertOpen(false)}>إلغاء</Button>
          <Button onClick={submitConvert} variant="contained" disabled={saving || convertClash}>
            {saving ? 'جارٍ الإنشاء…' : 'إنشاء الفاتورة'}
          </Button>
        </DialogActions>
      </Dialog>

      {/* تفاصيل طلب التركيب */}
      <Dialog open={!!install || installLoading} onClose={() => setInstall(null)} maxWidth="sm" fullWidth>
        <DialogTitle>
          <Stack direction="row" spacing={1.5} alignItems="center" sx={{ flexWrap: 'wrap', gap: 1.5 }}>
            <Typography variant="h6" component="span" fontWeight={800}>{install?.requestNumber || 'طلب التركيب'}</Typography>
            {install?.status && (
              <Chip size="small" label={INSTALL_STATUS[install.status]?.label || install.status} color={INSTALL_STATUS[install.status]?.tone || 'default'} />
            )}
          </Stack>
        </DialogTitle>
        <DialogContent>
          {installLoading || !install ? (
            <Box sx={{ py: 4, textAlign: 'center' }}><CircularProgress size={24} /></Box>
          ) : (
            <Box>
              <Grid container spacing={2}>
                <Grid item xs={12} sm={6}>
                  <Typography variant="caption" color="text.secondary">العميل</Typography>
                  <Typography variant="body2" fontWeight={700}>{dash(install.clientName)}</Typography>
                </Grid>
                <Grid item xs={6} sm={3}>
                  <Typography variant="caption" color="text.secondary">المسؤول</Typography>
                  <Typography variant="body2">{dash(install.contactName)}</Typography>
                </Grid>
                <Grid item xs={6} sm={3}>
                  <Typography variant="caption" color="text.secondary">الهاتف</Typography>
                  <Typography variant="body2">{dash(install.phone)}</Typography>
                </Grid>
                <Grid item xs={12}>
                  <Typography variant="caption" color="text.secondary">العنوان</Typography>
                  <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>{dash(install.address)}</Typography>
                </Grid>
                <Grid item xs={12}>
                  <Typography variant="caption" color="text.secondary">وصف الطلب</Typography>
                  <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>{install.description?.trim() || 'لا وصف.'}</Typography>
                </Grid>
                <Grid item xs={6}>
                  <Typography variant="caption" color="text.secondary">تاريخ الطلب</Typography>
                  <Typography variant="body2">{when(install.createdAt)}</Typography>
                </Grid>
                <Grid item xs={6}>
                  <Typography variant="caption" color="text.secondary">موعد يناسب العميل</Typography>
                  <Typography variant="body2">{day(install.preferredDate)}</Typography>
                </Grid>
              </Grid>

              {canManage && (
                <>
                  <Divider sx={{ my: 2 }} />
                  <Grid container spacing={2}>
                    <Grid item xs={12} sm={6}>
                      <TextField
                        select
                        fullWidth
                        size="small"
                        label="الحالة"
                        value={instForm.status}
                        onChange={(e) => setInstForm({ ...instForm, status: e.target.value })}
                      >
                        {Object.entries(INSTALL_STATUS).map(([value, meta]) => (
                          <MenuItem key={value} value={value}>{meta.label}</MenuItem>
                        ))}
                      </TextField>
                    </Grid>
                    <Grid item xs={12} sm={6}>
                      <TextField
                        fullWidth
                        size="small"
                        type="datetime-local"
                        label="موعد الفريق"
                        value={instForm.scheduledDate}
                        onChange={(e) => setInstForm({ ...instForm, scheduledDate: e.target.value })}
                        InputLabelProps={{ shrink: true }}
                      />
                    </Grid>
                    <Grid item xs={12} sm={6}>
                      <TextField
                        select
                        fullWidth
                        size="small"
                        label="الفني"
                        value={instForm.assignedTo}
                        onChange={(e) => setInstForm({ ...instForm, assignedTo: e.target.value })}
                      >
                        <MenuItem value="">غير معيَّن</MenuItem>
                        {staff.length === 0 && <MenuItem value="" disabled>لا يمكن قراءة قائمة الموظفين</MenuItem>}
                        {staff.map((s) => (
                          <MenuItem key={s.id} value={String(s.id)}>
                            {s.fullName || s.username} {s.role ? `· ${s.role}` : ''}
                          </MenuItem>
                        ))}
                      </TextField>
                    </Grid>
                    <Grid item xs={12}>
                      <TextField
                        fullWidth
                        size="small"
                        multiline
                        minRows={2}
                        maxRows={4}
                        label="ملاحظة للفريق (يرى العميل نصّها في بوابته)"
                        value={instForm.staffNotes}
                        onChange={(e) => setInstForm({ ...instForm, staffNotes: e.target.value })}
                        inputProps={{ maxLength: 1000 }}
                      />
                    </Grid>
                  </Grid>
                  <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                    الجدولة تحتاج موعداً: «مجدول» بلا موعد يرفضه الخادم، والعودة إلى «جديد» تُمسح الموعد.
                  </Typography>
                </>
              )}
            </Box>
          )}
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2 }}>
          <Button onClick={() => setInstall(null)}>إغلاق</Button>
          {canManage && install && (
            <Button variant="contained" onClick={saveInstall} disabled={saving}>
              {saving ? 'جارٍ الحفظ…' : 'حفظ'}
            </Button>
          )}
        </DialogActions>
      </Dialog>

      {/* قرارٌ مالي لا معاينة: التأكيد يكتب الفاتورة أو التجديد ويقيّم المحفظة في
          الدفتر، فالحوار يُري رقمَ العملية والمستحقَّ قبل أن يلمس أحدٌ الزرَّ. */}
      <Dialog open={!!pay || payLoading} onClose={() => setPay(null)} maxWidth="sm" fullWidth>
        <DialogTitle>{pay ? `سداد شام كاش ${pay.number}` : 'سداد شام كاش'}</DialogTitle>
        <DialogContent>
          {payLoading || !pay ? (
            <Box sx={{ py: 4, textAlign: 'center' }}>
              <CircularProgress size={28} />
            </Box>
          ) : (
            <Box>
              <Stack direction="row" spacing={1} sx={{ mb: 2 }} alignItems="center">
                <Chip
                  size="small"
                  label={PAY_STATUS[pay.status]?.label || pay.status}
                  color={PAY_STATUS[pay.status]?.tone || 'default'}
                />
                <Typography variant="body2" color="text.secondary">{dash(pay.targetLabel)}</Typography>
              </Stack>

              <Grid container spacing={1.5}>
                {[
                  ['العميل', dash(pay.clientName)],
                  ['الهاتف', dash(pay.clientPhone)],
                  ['المبلغ في التطبيق', priced(pay.amount, pay.currency)],
                  ['قيمته في الدفتر', `${lira(pay.amountBase)}${pay.currency !== 'SYP' ? ` (سعر ${Number(pay.exchangeRate || 0).toLocaleString('en-US')})` : ''}`],
                  ['المستحقّ لحظة الوعد', lira(pay.dueAmount)],
                  ['رقم العملية', dash(pay.transactionRef)],
                  ['أُرسل', when(pay.createdAt)],
                  ['عُولج', pay.handledAt ? `${when(pay.handledAt)}${pay.handledByName ? ` — ${pay.handledByName}` : ''}` : '—'],
                  ['وثيقة مرتبطة', dash(pay.invoiceNumber) === '—' && pay.paymentId ? `دفعة #${pay.paymentId}` : dash(pay.invoiceNumber)],
                ].map(([label, value]) => (
                  <Grid item xs={12} sm={6} key={String(label)}>
                    <Typography variant="overline" color="text.secondary">{label}</Typography>
                    <Typography variant="body2" sx={{ fontWeight: 600, ...(label === 'رقم العملية' ? { direction: 'ltr', textAlign: 'right' } : {}) }}>
                      {value}
                    </Typography>
                  </Grid>
                ))}
              </Grid>

              {pay.clientNotes && (
                <Alert severity="info" icon={false} sx={{ mt: 2 }}>
                  <Typography variant="caption" color="text.secondary">ملاحظة المشترك</Typography>
                  <Typography variant="body2">{pay.clientNotes}</Typography>
                </Alert>
              )}

              {pay.status === 'Pending' && Math.abs(Number(pay.difference || 0)) > 1 && (
                <Alert severity="warning" sx={{ mt: 2 }}>
                  تغيّر المستحقُّ منذ الوعد بـ {lira(pay.difference)} — لا تؤكّد قبل أن يسدّد الفرق أو يُلغى الطلب.
                </Alert>
              )}

              {pay.linkedDocumentDeleted && (
                <Alert severity="error" sx={{ mt: 2 }}>
                  حُذفت الوثيقة المرتبطة بهذا السداد: السطر يبقى شاهداً بلا أثرٍ في الدفتر.
                </Alert>
              )}

              {pay.status === 'Pending' && (
                <>
                  <Divider sx={{ my: 2 }} />
                  <TextField
                    fullWidth
                    size="small"
                    multiline
                    minRows={2}
                    label="ملاحظة (سبب الرفض يظهر للمشترك)"
                    value={payNotes}
                    onChange={(e) => setPayNotes(e.target.value)}
                    inputProps={{ maxLength: 500 }}
                  />
                  <TextField
                    select
                    fullWidth
                    size="small"
                    label="صندوق/محفظة القبض"
                    value={payBoxId}
                    onChange={(e) => setPayBoxId(e.target.value)}
                    sx={{ mt: 1.5 }}
                    helperText="اتركه على المحفظة: الليرةُ تدخل صندوقها، والأجنبية تُقيَّم في حساب المحفظة بلا حركة صندوق."
                  >
                    <MenuItem value="">محفظة شام كاش (افتراضي)</MenuItem>
                    {cashBoxes
                      .filter((b: any) => String(b.code || '').startsWith('SHAMCASH'))
                      .map((b: any) => (
                        <MenuItem key={b.id} value={String(b.id)}>{b.name || b.code}</MenuItem>
                      ))}
                  </TextField>
                  <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1.5 }}>
                    لا تؤكّد قبل أن ترى هذا الرقم في تطبيق شام كاش: التأكيدُ قبضٌ ونَفَذَ، والتراجعُ عنه يحتاج قيدَ عكس.
                  </Typography>
                </>
              )}
            </Box>
          )}
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2 }}>
          <Button onClick={() => setPay(null)}>إغلاق</Button>
          {pay?.status === 'Pending' && canManage && (
            <Button color="error" onClick={rejectPay} disabled={saving}>رفض</Button>
          )}
          {pay?.status === 'Pending' && canConfirmPay && (
            <Button variant="contained" onClick={confirmPay} disabled={saving}>
              {saving ? 'جارٍ التأكيد…' : 'تأكيد القبض'}
            </Button>
          )}
        </DialogActions>
      </Dialog>
    </Box>
  );
}
