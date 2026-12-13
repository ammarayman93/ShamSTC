import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  Alert,
  AppBar,
  Avatar,
  Box,
  Button,
  Card,
  CardContent,
  Chip,
  CircularProgress,
  Container,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Divider,
  Grid,
  IconButton,
  InputAdornment,
  LinearProgress,
  Menu,
  MenuItem,
  Paper,
  Stack,
  Tab,
  Tabs,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TextField,
  Toolbar,
  Tooltip,
  Typography,
  useTheme,
} from '@mui/material';
import {
  AccountBalanceWalletOutlined,
  DarkModeOutlined,
  ImageOutlined,
  LightModeOutlined,
  LockOutlined,
  Logout as LogoutIcon,
  OpenInNewOutlined,
  Search as SearchIcon,
  SendOutlined,
  ShoppingBagOutlined,
  StorefrontOutlined,
  SupportAgentOutlined,
  Visibility,
  VisibilityOff,
  WifiOutlined,
} from '@mui/icons-material';
import { BrandMark } from '../components/Brand';
import { useTheme as useAppTheme } from '../context/ThemeContext';
import { useAuth } from '../context/AuthContext';
import api from '../services/api';
import { localDay } from '../services/localDate';
import { currencySymbol, isForeign, lira, priced } from '../services/money';

interface Subscription {
  id: number;
  planName?: string | null;
  speed?: string | null;
  startDate: string;
  endDate: string;
  isActive: boolean;
  status: string;
  daysRemaining: number;
}

interface Invoice {
  id: number;
  invoiceNumber: string;
  total: number;
  date: string;
  dueDate: string;
  isPaid: boolean;
  isOverdue?: boolean;
}

interface Ticket {
  id: number;
  title: string;
  status: string;
  priority: string;
  category: string;
  createdAt: string;
  resolvedAt?: string | null;
}

interface TicketReply {
  id: number;
  message: string;
  isClient: boolean;
  authorName?: string | null;
  createdAt: string;
}

interface TicketDetails extends Ticket {
  description?: string | null;
  resolution?: string | null;
  replies: TicketReply[];
}

interface Product {
  id: number;
  name: string;
  category?: string | null;
  unit?: string | null;
  description?: string | null;
  price: number;
  // سعرُ الرفِّ اليومَ بالدولارِ ما لم تُبدِّلْهُ البطاقة، فالكتالوجُ كلُّهُ يُقيَّمُ
  // بعملةِ المادةِ لا بعملةِ شاشةِ المشترك: بلا هذا الحقلِ تُسمِّي الشاشةُ دولاراً ليرة.
  currency?: string | null;
  inStock: boolean;
  hasImage?: boolean;
}

interface OrderLine {
  productId: number;
  productName: string;
  quantity: number;
  unitPrice: number;
  lineTotal: number;
}

interface ClientOrder {
  id: number;
  orderNumber: string;
  status: string;
  subTotal?: number;
  total: number;
  // عملةُ أسطرِ الطلبِ واحدةٌ بحارسِ الخادم: موادُ ليرِيّةٌ ودولاريّةٌ لا تجتمعُ في
  // طلبٍ واحد، فعملةُ الرأسِ تُسمِّي كلَّ أسطرِه ولا يحتاجُ السطرُ عملةً مستقلّة.
  currency?: string | null;
  itemsCount?: number;
  createdAt: string;
  handledAt?: string | null;
  invoiceNumber?: string | null;
  notes?: string | null;
  staffNotes?: string | null;
  items?: OrderLine[];
}

interface InstallationRequest {
  id: number;
  requestNumber: string;
  status: string;
  contactName?: string | null;
  phone?: string | null;
  address?: string | null;
  createdAt: string;
  preferredDate?: string | null;
  scheduledDate?: string | null;
  assignedName?: string | null;
  description?: string | null;
  staffNotes?: string | null;
}

interface ShamCashQuote {
  targetType: string;
  targetId?: number | null;
  targetLabel?: string | null;
  dueBase: number;
  currency: string;
  exchangeRate: number;
  dueForeign: number;
  rateAvailable: boolean;
  note?: string | null;
}

interface ShamCashPayment {
  id: number;
  number: string;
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
  staffNotes?: string | null;
  clientNotes?: string | null;
}

const STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' }> = {
  Open: { label: 'مفتوحة', tone: 'info' },
  InProgress: { label: 'قيد المعالجة', tone: 'warning' },
  Resolved: { label: 'محلولة', tone: 'success' },
  Closed: { label: 'مغلقة', tone: 'default' },
};

const PRIORITY: Record<string, { label: string; tone: 'default' | 'info' | 'warning' | 'error' }> = {
  Low: { label: 'منخفضة', tone: 'default' },
  Medium: { label: 'متوسطة', tone: 'info' },
  High: { label: 'عالية', tone: 'warning' },
  Urgent: { label: 'عاجلة', tone: 'error' },
};

const CATEGORY: Record<string, string> = {
  Technical: 'تقني',
  Billing: 'فوترة',
  General: 'عام',
  Other: 'أخرى',
};

// الطلبات كيانات مستقلة (ClientOrder / InstallationRequest) لا تذاكر بعناوين مُهيّأة:
// تُحوَّل الطلبات فواتيرَ بيع من شاشة الموظف، ويظهر رقم الفاتورة للعميل هنا.
const ORDER_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' | 'error' }> = {
  New: { label: 'بانتظار الرد', tone: 'info' },
  Accepted: { label: 'قُبل', tone: 'warning' },
  Converted: { label: 'فوترة', tone: 'success' },
  Rejected: { label: 'مرفوض', tone: 'error' },
  Cancelled: { label: 'ملغى', tone: 'default' },
};

const INSTALL_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' }> = {
  New: { label: 'بانتظار الجدولة', tone: 'info' },
  Scheduled: { label: 'مجدول', tone: 'warning' },
  Done: { label: 'تمّ التركيب', tone: 'success' },
  Cancelled: { label: 'ملغى', tone: 'default' },
};

// السداد وعدٌ حتى يراه موظّف: «معلّق» يعني أن الخدمة لم تُفعَّل بعد، و«مؤكَّد» يعني
// أن للسطر وثيقةً في الدفاتر. لا حالة وسطى تُبيع هواءً برقمٍ مكتوب.
const PAY_STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' | 'error' }> = {
  Pending: { label: 'بانتظار التحقّق', tone: 'warning' },
  Confirmed: { label: 'تمّ التفعيل', tone: 'success' },
  Rejected: { label: 'مرفوض', tone: 'error' },
  Cancelled: { label: 'ملغى', tone: 'default' },
};

// محفظة شام كاش لها جيبان لا واحد: ليرةٌ ودولار، والدولار يحتاج سعرَ يومٍ مسجّلاً.
const PAY_CURRENCIES: { code: string; label: string }[] = [
  { code: 'SYP', label: 'شام كاش ليرة' },
  { code: 'USD', label: 'شام كاش دولار' },
];

const PAGE_SIZE = 24;

const arDate = (s?: string | null) =>
  s ? new Intl.DateTimeFormat('ar-SY', { dateStyle: 'medium' }).format(new Date(s)) : '—';
// الموعد الذي يحدّده الفريق ساعةٌ لا يوماً: بلا ساعة يفتح العميل باباً انتظاراً طواله.
const arDateTime = (s?: string | null) =>
  s ? new Intl.DateTimeFormat('ar-SY', { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(s)) : '—';
const text = (v: unknown) => (v == null || v === '' ? '—' : String(v));

const errorMessage = (err: any, fallback: string) => err?.response?.data?.message || fallback;

// صور المواد لا تركب في استجابة الكتالوج (أربع وعشرون صورة تعني عشرات الميغابايت
// في أول فتح)، فتُطلب البطاقة وحدها — ومتى نزلت البطاقة إلى الشاشة.
function CatalogImage({ id }: { id: number }) {
  const box = useRef<HTMLDivElement>(null);
  const [near, setNear] = useState(false);
  const [src, setSrc] = useState('');

  useEffect(() => {
    const el = box.current;
    if (!el || near) return undefined;
    const io = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) {
          setNear(true);
          io.disconnect();
        }
      },
      { rootMargin: '240px' },
    );
    io.observe(el);
    return () => io.disconnect();
  }, [near]);

  useEffect(() => {
    if (!near) return undefined;
    let url = '';
    let alive = true;
    api.get(`/client-portal/catalog/${id}/image`, { responseType: 'blob' })
      .then((res) => {
        if (!alive) return;
        url = URL.createObjectURL(res.data as Blob);
        setSrc(url);
      })
      .catch(() => undefined);
    return () => {
      alive = false;
      if (url) URL.revokeObjectURL(url);
    };
  }, [near, id]);

  return (
    <Box
      ref={box}
      sx={{
        height: 132,
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        bgcolor: 'action.hover',
        borderBottom: 1,
        borderColor: 'divider',
      }}
    >
      {src ? (
        <Box component="img" src={src} alt="" sx={{ width: '100%', height: '100%', objectFit: 'contain' }} />
      ) : (
        <ImageOutlined sx={{ color: 'text.disabled', fontSize: 30 }} />
      )}
    </Box>
  );
}

function PwdField(props: {
  label: string;
  value: string;
  visible: boolean;
  autoComplete: string;
  autoFocus?: boolean;
  onChange: (value: string) => void;
  onToggleVisible: () => void;
}) {
  return (
    <TextField
      fullWidth
      margin="normal"
      type={props.visible ? 'text' : 'password'}
      label={props.label}
      value={props.value}
      autoComplete={props.autoComplete}
      autoFocus={props.autoFocus}
      onChange={(e) => props.onChange(e.target.value)}
      InputProps={{
        endAdornment: (
          <InputAdornment position="end">
            <IconButton size="small" onClick={props.onToggleVisible} aria-label="إظهار كلمة المرور">
              {props.visible ? <VisibilityOff /> : <Visibility />}
            </IconButton>
          </InputAdornment>
        ),
      }}
    />
  );
}

export default function ClientPortal() {
  const { user, logout } = useAuth();
  const { isDarkMode, toggleTheme } = useAppTheme();
  const theme = useTheme();
  const navigate = useNavigate();

  // رابطُ الفاتورة في رسائل واتساب يصل وفيه ?tab=invoices — يفتح مباشرةً على تبويب
  // الفواتير لا على «الاشتراك» ويترك العميل يبحث عن فاتورته بين خمسة تبويبات.
  const [tabValue, setTabValue] = useState(() =>
    new URLSearchParams(window.location.search).get('tab') === 'invoices' ? 2 : 0);
  const [subscription, setSubscription] = useState<Subscription | null>(null);
  const [invoices, setInvoices] = useState<Invoice[]>([]);
  const [tickets, setTickets] = useState<Ticket[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');

  const [products, setProducts] = useState<Product[]>([]);
  const [catalogTotal, setCatalogTotal] = useState(0);
  const [catalogPage, setCatalogPage] = useState(0);
  const [catalogLoading, setCatalogLoading] = useState(false);
  const [searchInput, setSearchInput] = useState('');

  const [formOpen, setFormOpen] = useState(false);
  const [sending, setSending] = useState(false);
  const [form, setForm] = useState({ title: '', description: '', priority: 'Medium', category: 'Technical' });
  const [details, setDetails] = useState<TicketDetails | null>(null);
  const [detailsLoading, setDetailsLoading] = useState(false);
  const [replyText, setReplyText] = useState('');
  const [replyBusy, setReplyBusy] = useState(false);

  const [orders, setOrders] = useState<ClientOrder[]>([]);
  const [installs, setInstalls] = useState<InstallationRequest[]>([]);
  const [cart, setCart] = useState<Record<number, number>>({});
  const [cartMeta, setCartMeta] = useState<Record<number, { name: string; price: number; unit?: string | null; currency?: string | null }>>({});
  const [cartOpen, setCartOpen] = useState(false);
  const [orderBusy, setOrderBusy] = useState(false);
  const [orderNotes, setOrderNotes] = useState('');
  const [orderDetails, setOrderDetails] = useState<ClientOrder | null>(null);
  const [instOpen, setInstOpen] = useState(false);
  const [instBusy, setInstBusy] = useState(false);
  const [instForm, setInstForm] = useState({ contactName: '', phone: '', address: '', preferredDate: '', description: '' });

  const [pwdOpen, setPwdOpen] = useState(false);
  const [pwdSaving, setPwdSaving] = useState(false);
  const [pwdError, setPwdError] = useState('');
  const [pwdVisible, setPwdVisible] = useState(false);
  const [pwdForm, setPwdForm] = useState({ current: '', fresh: '', confirm: '' });

  // سداد شام كاش: المبلغُ يُحسب في الخادم ولا يُترك لما يكتبه المتصفّح، والسطرُ
  // يبقى معلَّقاً حتى يؤكّد موظّفٌ أنه رأى الإيصال في التطبيق.
  const [payments, setPayments] = useState<ShamCashPayment[]>([]);
  const [payOpen, setPayOpen] = useState(false);
  const [payBusy, setPayBusy] = useState(false);
  const [payQuoting, setPayQuoting] = useState(false);
  const [payQuote, setPayQuote] = useState<ShamCashQuote | null>(null);
  const [payTarget, setPayTarget] = useState<{ type: 'Subscription' | 'ClientOrder'; id?: number; label: string }>({
    type: 'Subscription',
    label: 'تجديد الاشتراك',
  });
  const [payForm, setPayForm] = useState({ currency: 'SYP', amount: '', ref: '', notes: '' });

  const [menuAnchor, setMenuAnchor] = useState<null | HTMLElement>(null);

  const loadCore = useCallback(async () => {
    setLoading(true);
    // allSettled لا Promise.all: تعذّر الفواتير مثلاً يجب ألّا يُفرّغ بقية التبويبات.
    const [subRes, invRes, tickRes, ordRes, insRes, payRes] = await Promise.allSettled([
      api.get('/subscriptions/client'),
      api.get('/invoices/client'),
      api.get('/tickets/client'),
      api.get('/client-portal/orders'),
      api.get('/client-portal/installations'),
      api.get('/client-portal/shamcash'),
    ]);
    let failed = 0;
    if (subRes.status === 'fulfilled') setSubscription(subRes.value.data?.data ?? null);
    else failed += 1;
    if (invRes.status === 'fulfilled') setInvoices(invRes.value.data?.data ?? []);
    else failed += 1;
    if (tickRes.status === 'fulfilled') setTickets(tickRes.value.data?.data ?? []);
    else failed += 1;
    if (ordRes.status === 'fulfilled') setOrders(ordRes.value.data?.data ?? []);
    else failed += 1;
    if (insRes.status === 'fulfilled') setInstalls(insRes.value.data?.data ?? []);
    else failed += 1;
    if (payRes.status === 'fulfilled') setPayments(payRes.value.data?.data ?? []);
    else failed += 1;
    setError(failed ? 'تعذّر تحميل بعض بياناتك — حدّث الصفحة' : '');
    setLoading(false);
  }, []);

  const loadCatalog = useCallback(
    async (page: number, query: string, append: boolean) => {
      setCatalogLoading(true);
      try {
        const res = await api.get('/client-portal/catalog', {
          params: { page, pageSize: PAGE_SIZE, search: query || undefined },
        });
        const data = res.data?.data;
        const items: Product[] = data?.items ?? [];
        setProducts((prev) => (append ? [...prev, ...items] : items));
        setCatalogTotal(Number(data?.total ?? items.length));
        setCatalogPage(page);
      } catch (err) {
        setError(errorMessage(err, 'تعذّر تحميل المتجر'));
      } finally {
        setCatalogLoading(false);
      }
    },
    []
  );

  useEffect(() => {
    loadCore();
  }, [loadCore]);

  useEffect(() => {
    if (tabValue === 3 && catalogPage === 0 && !catalogLoading) loadCatalog(1, '', false);
  }, [tabValue, catalogPage, catalogLoading, loadCatalog]);

  const openTicketForm = () => {
    setForm({ title: '', description: '', priority: 'Medium', category: 'Technical' });
    setSuccess('');
    setError('');
    setFormOpen(true);
  };

  // السلة تُخزّن نسخة من الاسم والسعر لا مرجعاً في قائمة المتجر: الصفحة التالية من
  // الكتالوج تستبدل المنتجات، والسلة يجب أن تبقى مقروءة أثناء إتمام الطلب.
  const addToCart = (item: Product) => {
    setCart((prev) => ({ ...prev, [item.id]: (prev[item.id] || 0) + 1 }));
    setCartMeta((prev) => (prev[item.id] ? prev : { ...prev, [item.id]: { name: item.name, price: Number(item.price || 0), unit: item.unit, currency: item.currency } }));
    setError('');
  };

  const setCartQty = (id: number, qty: number) => {
    setCart((prev) => {
      const next = { ...prev };
      if (qty <= 0) delete next[id];
      else next[id] = Math.min(9999, Math.floor(qty));
      return next;
    });
  };

  const cartLines = useMemo(
    () => Object.entries(cart).map(([id, qty]) => ({
      id: Number(id), qty, currency: 'SYP' as string | undefined, ...(cartMeta[Number(id)] || { name: `مادة ${id}`, price: 0 }),
    })),
    [cart, cartMeta],
  );
  const cartCount = cartLines.reduce((sum, l) => sum + l.qty, 0);
  // السلةُ تُجمَعُ داخلَ كلِّ عملةٍ لا عبرَها: الخادمُ يرفضُ طلباً يمزجُ دولارَ رفٍّ
  // بليرتَه، فالإنذارُ هنا يسبقُ الرفضَ هناك بدلَ أن يلاحقَه بعدَ ضياعِ الطلب.
  const lineCurrency = (l: { currency?: string | null }) => (l.currency || 'SYP').toUpperCase();
  const cartTotalByCurrency = useMemo(() => {
    const keys = Array.from(new Set(cartLines.map(lineCurrency))).sort();
    return keys.map((currency) => ({
      currency,
      total: cartLines
        .filter((l) => lineCurrency(l) === currency)
        .reduce((sum, l) => sum + l.qty * Number(l.price || 0), 0),
    }));
  }, [cartLines]);
  const cartMixed = cartTotalByCurrency.length > 1;
  const cartTotalText = cartTotalByCurrency.map((x) => priced(x.total, x.currency)).join(' + ');

  const submitOrder = async () => {
    if (cartLines.length === 0) {
      setError('السلة فارغة — أضف مادة من المتجر');
      return;
    }
    setOrderBusy(true);
    setError('');
    try {
      const res = await api.post('/client-portal/orders', {
        items: cartLines.map((l) => ({ productId: l.id, quantity: l.qty })),
        notes: orderNotes.trim() || undefined,
      });
      setCart({});
      setCartMeta({});
      setOrderNotes('');
      setCartOpen(false);
      setSuccess(res.data?.message || `أُرسل الطلب ${res.data?.data?.orderNumber || ''}`);
      setTabValue(1);
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إرسال الطلب'));
    } finally {
      setOrderBusy(false);
    }
  };

  const cancelOrder = async (id: number) => {
    setError('');
    try {
      const res = await api.post(`/client-portal/orders/${id}/cancel`, {});
      setSuccess(res.data?.message || 'تم إلغاء الطلب');
      setOrderDetails(null);
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إلغاء الطلب'));
    }
  };

  const openOrderDetails = async (id: number) => {
    setError('');
    try {
      const res = await api.get(`/client-portal/orders/${id}`);
      setOrderDetails(res.data?.data ?? null);
    } catch (err) {
      setError(errorMessage(err, 'تعذّر فتح الطلب'));
    }
  };

  const openInstallForm = () => {
    setInstForm({
      contactName: user?.fullName || '',
      phone: '',
      address: '',
      preferredDate: '',
      description: '',
    });
    setSuccess('');
    setError('');
    setInstOpen(true);
  };

  const submitInstallation = async () => {
    const f = instForm;
    if (f.phone.trim().length < 6) { setError('رقم الهاتف قصير — أدخل رقماً يمكن الاتصال به'); return; }
    if (f.address.trim().length < 5) { setError('اكتب العنوان بالكامل (الحي والشارع)'); return; }
    if (f.description.trim().length < 10) { setError('صف طلبك بعشرة أحرف على الأقل'); return; }
    setInstBusy(true);
    setError('');
    try {
      const res = await api.post('/client-portal/installations', {
        contactName: f.contactName.trim() || undefined,
        phone: f.phone.trim(),
        address: f.address.trim(),
        // مساء محلي لا UTC: الخادم يقارن التاريخ بـ DateTime.Now، فـ toISOString()
        // كانت تُسقط التاريخ يوماً لمن اختار اليوم نفسه قبل منتصف الليل المحلي.
        preferredDate: f.preferredDate ? `${f.preferredDate}T09:00:00` : undefined,
        description: f.description.trim(),
      });
      setInstOpen(false);
      setSuccess(res.data?.message || 'أُرسل طلب التركيب');
      setTabValue(1);
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إرسال طلب التركيب'));
    } finally {
      setInstBusy(false);
    }
  };

  const cancelInstallation = async (id: number) => {
    setError('');
    try {
      const res = await api.post(`/client-portal/installations/${id}/cancel`, {});
      setSuccess(res.data?.message || 'تم إلغاء طلب التركيب');
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إلغاء طلب التركيب'));
    }
  };

  const loadQuote = useCallback(async (target: { type: 'Subscription' | 'ClientOrder'; id?: number }, currency: string) => {
    setPayQuoting(true);
    setPayQuote(null);
    try {
      const res = await api.get('/client-portal/shamcash/quote', {
        params: { targetType: target.type, targetId: target.id, currency },
      });
      const q: ShamCashQuote | null = res.data?.data ?? null;
      setPayQuote(q);
      // المبلغُ يُملأ من المستحقّ لا من خيال المشترك: تعديله يدوياً يبقى متاحاً،
      // والخادم يرفض ما خالف المستحقّ برسالةٍ تقول كم ينبغي.
      if (q?.rateAvailable) setPayForm((f) => ({ ...f, amount: String(q.currency === 'SYP' ? q.dueBase : q.dueForeign) }));
      return q;
    } catch (err) {
      setError(errorMessage(err, 'تعذّر حساب المستحقّ'));
      return null;
    } finally {
      setPayQuoting(false);
    }
  }, []);

  const openPay = (
    type: 'Subscription' | 'ClientOrder',
    label: string,
    id?: number,
  ) => {
    const target = { type, id, label };
    setPayTarget(target);
    setPayForm({ currency: 'SYP', amount: '', ref: '', notes: '' });
    setSuccess('');
    setError('');
    setPayOpen(true);
    loadQuote(target, 'SYP');
  };

  const payCurrency = (currency: string) => {
    setPayForm((f) => ({ ...f, currency }));
    loadQuote(payTarget, currency);
  };

  const submitPayment = async () => {
    if (!payQuote) {
      setError('انتظر حساب المستحقّ ثم أرسل الطلب');
      return;
    }
    if (!payQuote.rateAvailable) {
      setError(payQuote.note || 'لا يمكن السداد بهذه العملة الآن');
      return;
    }
    const ref = payForm.ref.trim();
    if (ref.length < 6) {
      setError('اكتب رقم عملية شام كاش كما ظهر في تطبيقك — 6 خانات فأكثر');
      return;
    }
    const amount = Number(String(payForm.amount).replace(/[^\d.]/g, ''));
    if (!(amount > 0)) {
      setError('اكتب المبلغ الذي دفعه التطبيق فعلاً');
      return;
    }
    setPayBusy(true);
    setError('');
    try {
      const res = await api.post('/client-portal/shamcash', {
        targetType: payTarget.type,
        targetId: payTarget.id,
        currency: payQuote.currency,
        amount,
        transactionRef: ref,
        notes: payForm.notes.trim() || undefined,
      });
      setPayOpen(false);
      setSuccess(res.data?.message || 'أُرسل طلب السداد');
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إرسال طلب السداد'));
    } finally {
      setPayBusy(false);
    }
  };

  const cancelPayment = async (id: number) => {
    setError('');
    try {
      const res = await api.post(`/client-portal/shamcash/${id}/cancel`, {});
      setSuccess(res.data?.message || 'تم إلغاء طلب السداد');
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إلغاء طلب السداد'));
    }
  };

  const submitTicket = async () => {
    if (!form.title.trim() || form.description.trim().length < 5) {
      setError('العنوان والوصف مطلوبان (الوصف 5 أحرف على الأقل)');
      return;
    }
    setSending(true);
    setError('');
    try {
      // بلا clientId: الخادم يشتقّه من التوكن، فلو أرسل المتصفح معرف عميل آخر يُتجاهل.
      await api.post('/tickets', {
        title: form.title.trim(),
        description: form.description.trim(),
        priority: form.priority,
        category: form.category,
      });
      setFormOpen(false);
      setSuccess('تم إرسال التذكرة — تتابعها الإدارة من تبويب التذاكر');
      setTabValue(4);
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إرسال الطلب'));
    } finally {
      setSending(false);
    }
  };

  const openDetails = async (id: number) => {
    setDetailsLoading(true);
    setReplyText('');
    setError('');
    try {
      const res = await api.get(`/tickets/${id}`);
      setDetails(res.data?.data ?? null);
    } catch (err) {
      setError(errorMessage(err, 'تعذّر فتح التذكرة'));
    } finally {
      setDetailsLoading(false);
    }
  };

  const submitReply = async () => {
    if (!details || replyText.trim().length < 2) {
      setError('اكتب ردّاً قبل إرساله');
      return;
    }
    setReplyBusy(true);
    setError('');
    try {
      await api.post(`/tickets/${details.id}/reply`, { message: replyText.trim() });
      setReplyText('');
      const res = await api.get(`/tickets/${details.id}`);
      setDetails(res.data?.data ?? null);
      loadCore();
    } catch (err) {
      setError(errorMessage(err, 'تعذّر إرسال الرد'));
    } finally {
      setReplyBusy(false);
    }
  };

  const openPasswordDialog = () => {
    setMenuAnchor(null);
    setPwdForm({ current: '', fresh: '', confirm: '' });
    setPwdError('');
    setPwdVisible(false);
    setSuccess('');
    setPwdOpen(true);
  };

  // نفس قواعد الخادم، لكن الغرض منها توفير رحلة ذهاب وإياب لطلب سيُرفض لا أكثر:
  // الخادم يبقى الحاجز، والرسالة المعروضة تبقى رسالة الخادم عندما يصل الطلب إليه.
  const validatePassword = () => {
    const { current, fresh, confirm } = pwdForm;
    if (!current) return 'أدخل كلمة المرور الحالية';
    if (fresh.length < 8 || fresh.length > 64) return 'كلمة المرور الجديدة بين 8 و64 حرفاً';
    if (!/^[A-Za-z0-9._@#-]+$/.test(fresh)) return 'كلمة المرور: حروف إنكليزية وأرقام و ._@#- فقط';
    if (!/[A-Za-z]/.test(fresh) || !/\d/.test(fresh)) return 'كلمة المرور يجب أن تحتوي حرفاً ورقماً';
    if (fresh === current) return 'كلمة المرور الجديدة مطابقة للحالية';
    if (fresh !== confirm) return 'تأكيد كلمة المرور لا يطابق الجديدة';
    return '';
  };

  const submitPassword = async () => {
    const problem = validatePassword();
    if (problem) {
      setPwdError(problem);
      return;
    }
    setPwdSaving(true);
    setPwdError('');
    try {
      const res = await api.post('/client-portal/change-password', {
        currentPassword: pwdForm.current,
        newPassword: pwdForm.fresh,
        confirmPassword: pwdForm.confirm,
      });
      setPwdOpen(false);
      // كلمة الإنترنت تغيّرت معناها: لا نُبقي العميل يظن أنّ الجلسة القديمة صالحة.
      setSuccess(`${res.data?.message || 'تم تغيير كلمة المرور'} — استخدمها في الدخول القادم.`);
    } catch (err: any) {
      // 429 يرد بلا غلاف ApiResponse (جاء من طبقة الحدّ لا من النقطة)، فبدون هذا
      // الشرط يرى العميل رسالة عامة بينما الانتظار هو الحل الوحيد المتاح له.
      setPwdError(
        err?.response?.status === 429
          ? 'كثّرت المحاولات — انتظر خمس دقائق ثم أعد المحاولة'
          : errorMessage(err, 'تعذّر تغيير كلمة المرور')
      );
    } finally {
      setPwdSaving(false);
    }
  };

  const handleLogout = () => {
    setMenuAnchor(null);
    logout();
    navigate('/login', { replace: true });
  };

  const unpaid = invoices.filter((i) => !i.isPaid);
  const unpaidTotal = unpaid.reduce((sum, i) => sum + Number(i.total || 0), 0);
  const openTickets = tickets.filter((t) => t.status === 'Open' || t.status === 'InProgress').length;
  const openOrders = orders.filter((o) => o.status === 'New' || o.status === 'Accepted').length;
  const openInstalls = installs.filter((r) => r.status === 'New' || r.status === 'Scheduled').length;
  const pendingRequests = openOrders + openInstalls;
  const openPayments = payments.filter((p) => p.status === 'Pending').length;

  if (loading) {
    return (
      <Box sx={{ minHeight: '60vh', display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
        <CircularProgress />
      </Box>
    );
  }

  return (
    <Box dir="rtl" sx={{ minHeight: '100vh', bgcolor: 'background.default' }}>
      {/* البوابةُ طريقٌ مستقلٌّ لا يغلّفهُ Layout: الشريطُ المثبّتُ بلا حاجزٍ يبتلعُ
          التحيّةَ والأزرارَ تحتَهُ، فليكنْ لاصقاً بأولِ الشاشةِ لا طافياً فوقَها. */}
      <AppBar
        position="sticky"
        elevation={0}
        color="default"
        sx={{ bgcolor: 'background.paper', borderBottom: `1px solid ${theme.palette.divider}` }}
      >
        <Toolbar>
          <BrandMark sx={{ fontSize: { xs: '1.05rem', sm: '1.3rem' }, letterSpacing: '0.06em' }} />
          <Chip size="small" label="بوابة العميل" color="primary" sx={{ marginInlineStart: 1.5, fontWeight: 700 }} />
          <Box sx={{ flexGrow: 1 }} />
          <Tooltip title={isDarkMode ? 'الوضع الفاتح' : 'الوضع المظلم'}>
            <IconButton onClick={toggleTheme} size="small">
              {isDarkMode ? <LightModeOutlined /> : <DarkModeOutlined />}
            </IconButton>
          </Tooltip>
          <Tooltip title="الحساب">
            <IconButton onClick={(e) => setMenuAnchor(e.currentTarget)} size="small" sx={{ marginInlineStart: 0.5 }}>
              <Avatar sx={{ width: 34, height: 34, bgcolor: 'primary.main', fontSize: '0.95rem', fontWeight: 700 }}>
                {(user?.fullName || user?.username || '؟').trim().charAt(0)}
              </Avatar>
            </IconButton>
          </Tooltip>
        </Toolbar>
      </AppBar>

      <Menu anchorEl={menuAnchor} open={!!menuAnchor} onClose={() => setMenuAnchor(null)}>
        <MenuItem disabled>
          <Box>
            <Typography variant="body2" fontWeight={700}>
              {text(user?.fullName)}
            </Typography>
            <Typography variant="caption" color="text.secondary">
              {text(user?.username)}
            </Typography>
          </Box>
        </MenuItem>
        <Divider />
        <MenuItem onClick={openPasswordDialog}>
          <LockOutlined fontSize="small" sx={{ marginInlineEnd: 1, color: 'action.active' }} />
          تغيير كلمة المرور
        </MenuItem>
        <MenuItem onClick={handleLogout}>
          <LogoutIcon fontSize="small" sx={{ marginInlineEnd: 1, color: 'error.main' }} />
          خروج
        </MenuItem>
      </Menu>

      <Container maxWidth="lg" sx={{ pt: 4, pb: 8 }}>
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2} alignItems={{ sm: 'center' }} sx={{ mb: 3 }}>
          <Box sx={{ flexGrow: 1 }}>
            <Typography variant="h4" fontWeight={800}>
              أهلاً {user?.fullName || user?.username}
            </Typography>
            <Typography variant="body2" color="text.secondary">
              اشتراكك، فواتيرك، طلباتك ومتجر المواد في مكان واحد.
            </Typography>
          </Box>
          <Stack direction="row" spacing={1}>
            <Button variant="outlined" startIcon={<SupportAgentOutlined />} onClick={openTicketForm}>
              تذكرة دعم
            </Button>
            <Button variant="contained" startIcon={<WifiOutlined />} onClick={openInstallForm}>
              طلب تركيب
            </Button>
          </Stack>
        </Stack>

        {(error || success) && (
          <Stack spacing={1.5} sx={{ mb: 2.5 }}>
            {error && (
              <Alert severity="error" onClose={() => setError('')}>
                {error}
              </Alert>
            )}
            {success && (
              <Alert severity="success" onClose={() => setSuccess('')}>
                {success}
              </Alert>
            )}
          </Stack>
        )}

        <Grid container spacing={2.5} sx={{ mb: 3 }}>
          <Grid item xs={12} sm={4}>
            <Card variant="outlined">
              <CardContent>
                <Stack direction="row" spacing={1.5} alignItems="center">
                  <Box sx={{ color: 'primary.main' }}>
                    <WifiOutlined />
                  </Box>
                  <Typography variant="overline" color="text.secondary">
                    الباقة الحالية
                  </Typography>
                </Stack>
                <Typography variant="h5" fontWeight={800} sx={{ mt: 1 }}>
                  {text(subscription?.planName)}
                </Typography>
                <Typography variant="body2" color="text.secondary">
                  {subscription?.speed ? `السرعة: ${subscription.speed}` : 'لا يوجد اشتراك مسجل'}
                </Typography>
              </CardContent>
            </Card>
          </Grid>
          <Grid item xs={12} sm={4}>
            <Card variant="outlined">
              <CardContent>
                <Stack direction="row" spacing={1.5} alignItems="center">
                  <Box sx={{ color: 'primary.main' }}>
                    <AccountBalanceWalletOutlined />
                  </Box>
                  <Typography variant="overline" color="text.secondary">
                    المتبقي على الاشتراك
                  </Typography>
                </Stack>
                <Typography
                  variant="h5"
                  fontWeight={800}
                  sx={{
                    mt: 1,
                    color: !subscription
                      ? 'text.primary'
                      : subscription.daysRemaining <= 3
                        ? 'error.main'
                        : 'success.main',
                  }}
                >
                  {subscription ? (subscription.daysRemaining > 0 ? `${subscription.daysRemaining} يوم` : 'منتهي') : '—'}
                </Typography>
                <Typography variant="body2" color="text.secondary">
                  {subscription ? `ينتهي في ${arDate(subscription.endDate)}` : 'راجع الإدارة لتفعيل اشتراك'}
                </Typography>
              </CardContent>
            </Card>
          </Grid>
          <Grid item xs={12} sm={4}>
            <Card variant="outlined">
              <CardContent>
                <Stack direction="row" spacing={1.5} alignItems="center">
                  <Box sx={{ color: 'primary.main' }}>
                    <StorefrontOutlined />
                  </Box>
                  <Typography variant="overline" color="text.secondary">
                    فواتير غير مدفوعة
                  </Typography>
                </Stack>
                <Typography variant="h5" fontWeight={800} sx={{ mt: 1 }} color={unpaid.length ? 'warning.main' : 'success.main'}>
                  {/* الفاتورةُ ليرةٌ دائماً: لا عملةَ في سجلِّها، فالتسميةُ هنا صادقةٌ
                      بلا حقلٍ يحملُها. */}
                  {lira(unpaidTotal)}
                </Typography>
                <Typography variant="body2" color="text.secondary">
                  {unpaid.length ? `${unpaid.length} فاتورة` : 'لا مستحقات عليك'}
                </Typography>
              </CardContent>
            </Card>
          </Grid>
        </Grid>

        <Paper variant="outlined">
          <Tabs value={tabValue} onChange={(_, v) => setTabValue(v)} variant="scrollable" scrollButtons="auto">
            <Tab id="portal-tab-0" aria-controls="portal-panel-0" label="الاشتراك" />
            <Tab
              id="portal-tab-1"
              aria-controls="portal-panel-1"
              label={pendingRequests ? `طلباتي (${pendingRequests})` : 'طلباتي'}
            />
            <Tab id="portal-tab-2" aria-controls="portal-panel-2" label="الفواتير" />
            <Tab
              id="portal-tab-3"
              aria-controls="portal-panel-3"
              label={cartCount ? `المتجر (${cartCount})` : 'المتجر'}
            />
            <Tab
              id="portal-tab-4"
              aria-controls="portal-panel-4"
              label={openTickets ? `التذاكر (${openTickets})` : 'التذاكر'}
            />
            <Tab
              id="portal-tab-5"
              aria-controls="portal-panel-5"
              label={openPayments ? `السداد (${openPayments})` : 'السداد'}
            />
          </Tabs>
          {catalogLoading && tabValue === 3 && <LinearProgress />}

          {tabValue === 0 && (
            <Box role="tabpanel" id="portal-panel-0" aria-labelledby="portal-tab-0" p={3}>
              {subscription ? (
                <Box>
                  <Grid container spacing={2.5}>
                    {[
                      ['اسم الباقة', text(subscription.planName)],
                      ['السرعة', text(subscription.speed)],
                      ['تاريخ البدء', arDate(subscription.startDate)],
                      ['تاريخ الانتهاء', arDate(subscription.endDate)],
                      ['حالة الاشتراك', subscription.isActive ? 'نشط' : text(subscription.status)],
                      ['الأيام المتبقية', subscription.daysRemaining > 0 ? `${subscription.daysRemaining} يوم` : 'انتهت المدة'],
                    ].map(([label, value]) => (
                      <Grid item xs={12} sm={6} md={4} key={label}>
                        <Typography variant="overline" color="text.secondary">
                          {label}
                        </Typography>
                        <Typography variant="body1" fontWeight={700}>
                          {value}
                        </Typography>
                      </Grid>
                    ))}
                  </Grid>
                  {/* التجديدُ يُدفع لا يُطلب: الزرُّ يفتح سداداً بشام كاش لا ينتظر موافقة أحد. */}
                  <Stack direction="row" spacing={1.5} sx={{ mt: 3 }}>
                    <Button
                      variant="outlined"
                      startIcon={<AccountBalanceWalletOutlined />}
                      onClick={() => openPay('Subscription', `تجديد باقة «${text(subscription.planName)}»`)}
                    >
                      تجديد بشام كاش
                    </Button>
                  </Stack>
                </Box>
              ) : (
                <Alert severity="info">لا يوجد اشتراك مسجل على هذا الحساب. اضغط «طلب تركيب» وسيتابع معك فريق التركيب.</Alert>
              )}
            </Box>
          )}

          {tabValue === 1 && (
            <Box role="tabpanel" id="portal-panel-1" aria-labelledby="portal-tab-1" p={3}>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mb: 2.5 }}>
                <Button variant="contained" startIcon={<ShoppingBagOutlined />} onClick={() => setTabValue(3)}>
                  طلب شراء من المتجر
                </Button>
                <Button variant="outlined" startIcon={<WifiOutlined />} onClick={openInstallForm}>
                  طلب تركيب
                </Button>
              </Stack>

              <Typography variant="overline" color="text.secondary">
                طلبات الشراء
              </Typography>
              <TableContainer sx={{ mb: 3 }}>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>رقم الطلب</TableCell>
                      <TableCell>المواد</TableCell>
                      <TableCell>المبلغ</TableCell>
                      <TableCell>الحالة</TableCell>
                      <TableCell>فاتورة</TableCell>
                      <TableCell>التاريخ</TableCell>
                      <TableCell align="right">إجراء</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {orders.length === 0 && (
                      <TableRow>
                        <TableCell colSpan={7}>
                          <Typography variant="body2" color="text.secondary" align="center" py={2}>
                            لا طلبات شراء بعد — تصفّح المتجر وأضف ما تحتاجه.
                          </Typography>
                        </TableCell>
                      </TableRow>
                    )}
                    {orders.map((o) => {
                      const st = ORDER_STATUS[o.status];
                      const cancellable = o.status === 'New' || o.status === 'Accepted';
                      return (
                        <TableRow key={o.id} hover>
                          <TableCell sx={{ fontWeight: 600 }}>{o.orderNumber}</TableCell>
                          <TableCell>{o.itemsCount ?? o.items?.length ?? 0}</TableCell>
                          <TableCell>{priced(o.total, o.currency)}</TableCell>
                          <TableCell>
                            <Chip size="small" color={st?.tone || 'default'} label={st?.label || o.status} />
                          </TableCell>
                          <TableCell>{text(o.invoiceNumber)}</TableCell>
                          <TableCell>{arDate(o.createdAt)}</TableCell>
                          <TableCell align="right">
                            <IconButton size="small" onClick={() => openOrderDetails(o.id)} aria-label={`عرض ${o.orderNumber}`}>
                              <OpenInNewOutlined fontSize="small" />
                            </IconButton>
                            {cancellable && !o.invoiceNumber && (
                              <Button
                                size="small"
                                onClick={() => openPay('ClientOrder', `الطلب ${o.orderNumber}`, o.id)}
                              >
                                سداد
                              </Button>
                            )}
                            {cancellable && (
                              <Button size="small" color="error" onClick={() => cancelOrder(o.id)}>
                                إلغاء
                              </Button>
                            )}
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </TableContainer>

              <Typography variant="overline" color="text.secondary">
                طلبات التركيب
              </Typography>
              <TableContainer>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>رقم الطلب</TableCell>
                      <TableCell>الحالة</TableCell>
                      <TableCell>الموعد المتاح</TableCell>
                      <TableCell>موعد الفريق</TableCell>
                      <TableCell>الفني</TableCell>
                      <TableCell align="right">إجراء</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {installs.length === 0 && (
                      <TableRow>
                        <TableCell colSpan={6}>
                          <Typography variant="body2" color="text.secondary" align="center" py={2}>
                            لا طلبات تركيب بعد.
                          </Typography>
                        </TableCell>
                      </TableRow>
                    )}
                    {installs.map((r) => {
                      const st = INSTALL_STATUS[r.status];
                      return (
                        <TableRow key={r.id} hover>
                          <TableCell sx={{ fontWeight: 600 }}>{r.requestNumber}</TableCell>
                          <TableCell>
                            <Chip size="small" color={st?.tone || 'default'} label={st?.label || r.status} />
                          </TableCell>
                          <TableCell>{arDate(r.preferredDate)}</TableCell>
                          <TableCell>{arDateTime(r.scheduledDate)}</TableCell>
                          <TableCell>{text(r.assignedName)}</TableCell>
                          <TableCell align="right">
                            {(r.status === 'New' || r.status === 'Scheduled') && (
                              <Button size="small" color="error" onClick={() => cancelInstallation(r.id)}>
                                إلغاء
                              </Button>
                            )}
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </TableContainer>
              {installs.some((r) => r.staffNotes) && (
                <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1.5 }}>
                  ملاحظات الفريق تظهر لك في تفاصيل الطلب عند جدولته.
                </Typography>
              )}
            </Box>
          )}

          {tabValue === 2 && (
            <Box role="tabpanel" id="portal-panel-2" aria-labelledby="portal-tab-2" p={3}>
              <TableContainer>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>رقم الفاتورة</TableCell>
                      <TableCell>المبلغ</TableCell>
                      <TableCell>التاريخ</TableCell>
                      <TableCell>الاستحقاق</TableCell>
                      <TableCell>الحالة</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {invoices.length === 0 && (
                      <TableRow>
                        <TableCell colSpan={5}>
                          <Typography variant="body2" color="text.secondary" align="center" py={2}>
                            لا فواتير على هذا الحساب.
                          </Typography>
                        </TableCell>
                      </TableRow>
                    )}
                    {invoices.map((inv) => (
                      <TableRow key={inv.id} hover>
                        <TableCell sx={{ fontWeight: 600 }}>{inv.invoiceNumber}</TableCell>
                        <TableCell>{lira(inv.total)}</TableCell>
                        <TableCell>{arDate(inv.date)}</TableCell>
                        <TableCell>{arDate(inv.dueDate)}</TableCell>
                        <TableCell>
                          <Chip
                            size="small"
                            label={inv.isPaid ? 'مدفوعة' : inv.isOverdue ? 'متأخرة' : 'غير مدفوعة'}
                            color={inv.isPaid ? 'success' : inv.isOverdue ? 'error' : 'warning'}
                          />
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </TableContainer>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1.5 }}>
                الدفع يتم لدى مندوب الشركة أو في مركز الخدمة، أو بنفسك من تبويب «السداد» عبر تطبيق شام كاش؛
                الفاتورة هنا للاطلاع فقط.
              </Typography>
            </Box>
          )}

          {tabValue === 3 && (
            <Box role="tabpanel" id="portal-panel-3" aria-labelledby="portal-tab-3" p={3}>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mb: 2.5 }}>
                <TextField
                  size="small"
                  placeholder="ابحث بالاسم أو الرمز أو الباركود"
                  value={searchInput}
                  onChange={(e) => setSearchInput(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') loadCatalog(1, searchInput.trim(), false);
                  }}
                  sx={{ flexGrow: 1, maxWidth: { sm: 380 } }}
                  InputProps={{
                    startAdornment: (
                      <InputAdornment position="start">
                        <SearchIcon fontSize="small" />
                      </InputAdornment>
                    ),
                  }}
                />
                <Button variant="outlined" onClick={() => loadCatalog(1, searchInput.trim(), false)} disabled={catalogLoading}>
                  بحث
                </Button>
                <Box sx={{ flexGrow: 1 }} />
                <Typography variant="body2" color="text.secondary" sx={{ alignSelf: 'center' }}>
                  {catalogTotal ? `${products.length} من ${catalogTotal} مادة` : 'لا نتائج مطابقة'}
                </Typography>
              </Stack>

              {catalogLoading && products.length === 0 ? (
                <Box sx={{ py: 6, textAlign: 'center' }}>
                  <CircularProgress size={28} />
                </Box>
              ) : (
                <Grid container spacing={2}>
                  {products.map((p) => (
                    <Grid item xs={12} sm={6} md={4} lg={3} key={p.id}>
                      <Card variant="outlined" sx={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
                        {p.hasImage && <CatalogImage id={p.id} />}
                        <CardContent sx={{ flexGrow: 1 }}>
                          <Stack direction="row" spacing={1} alignItems="flex-start" justifyContent="space-between">
                            <Typography variant="subtitle2" fontWeight={800} sx={{ lineHeight: 1.4 }}>
                              {p.name}
                            </Typography>
                            <Chip
                              size="small"
                              label={p.inStock ? 'متوفر' : 'غير متوفر'}
                              color={p.inStock ? 'success' : 'default'}
                              variant={p.inStock ? 'filled' : 'outlined'}
                            />
                          </Stack>
                          <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.5 }}>
                            {text(p.category)}
                            {p.unit ? ` · الوحدة: ${p.unit}` : ''}
                          </Typography>
                          {p.description && (
                            <Typography
                              variant="body2"
                              color="text.secondary"
                              sx={{
                                mt: 1,
                                display: '-webkit-box',
                                WebkitLineClamp: 2,
                                WebkitBoxOrient: 'vertical',
                                overflow: 'hidden',
                              }}
                            >
                              {p.description}
                            </Typography>
                          )}
                          <Typography variant="h6" fontWeight={800} sx={{ mt: 1.5 }} color="primary.main">
                            {priced(p.price, p.currency)}
                          </Typography>
                        </CardContent>
                        <Box sx={{ px: 2, pb: 2 }}>
                          <Button
                            fullWidth
                            size="small"
                            variant={cart[p.id] ? 'outlined' : 'contained'}
                            startIcon={<ShoppingBagOutlined />}
                            disabled={!p.inStock}
                            onClick={() => addToCart(p)}
                          >
                            {cart[p.id] ? `في السلة: ${cart[p.id]}` : 'أضف إلى السلة'}
                          </Button>
                        </Box>
                      </Card>
                    </Grid>
                  ))}
                </Grid>
              )}

              {products.length < catalogTotal && (
                <Box sx={{ textAlign: 'center', mt: 3 }}>
                  <Button variant="outlined" disabled={catalogLoading} onClick={() => loadCatalog(catalogPage + 1, searchInput.trim(), true)}>
                    {catalogLoading ? 'جارٍ التحميل…' : 'تحميل المزيد'}
                  </Button>
                </Box>
              )}

              {cartCount > 0 && (
                <Paper
                  elevation={4}
                  sx={{
                    position: 'sticky',
                    bottom: 12,
                    mt: 3,
                    p: 1.5,
                    display: 'flex',
                    alignItems: 'center',
                    gap: 1.5,
                    flexWrap: 'wrap',
                    bgcolor: 'background.paper',
                  }}
                >
                  <ShoppingBagOutlined color="primary" />
                  <Typography variant="body2" fontWeight={700} color={cartMixed ? 'warning.main' : 'text.primary'}>
                    {`${cartCount} قطعة في السلة · ${cartTotalText}${cartMixed ? ' — عملتان في سلة واحدة' : ''}`}
                  </Typography>
                  <Box sx={{ flexGrow: 1 }} />
                  <Button
                    size="small"
                    variant="text"
                    onClick={() => {
                      setCart({});
                      setCartMeta({});
                    }}
                  >
                    تفريغ
                  </Button>
                  <Button size="small" variant="contained" onClick={() => setCartOpen(true)}>
                    مراجعة السلة والإرسال
                  </Button>
                </Paper>
              )}
            </Box>
          )}

          {tabValue === 4 && (
            <Box role="tabpanel" id="portal-panel-4" aria-labelledby="portal-tab-4" p={3}>
              <Button variant="contained" startIcon={<SupportAgentOutlined />} sx={{ mb: 2 }} onClick={openTicketForm}>
                تذكرة جديدة
              </Button>
              <TableContainer>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>#</TableCell>
                      <TableCell>العنوان</TableCell>
                      <TableCell>التصنيف</TableCell>
                      <TableCell>الأولوية</TableCell>
                      <TableCell>الحالة</TableCell>
                      <TableCell>التاريخ</TableCell>
                      <TableCell align="right">تفاصيل</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {tickets.length === 0 && (
                      <TableRow>
                        <TableCell colSpan={7}>
                          <Typography variant="body2" color="text.secondary" align="center" py={2}>
                            لا تذاكر بعد.
                          </Typography>
                        </TableCell>
                      </TableRow>
                    )}
                    {tickets.map((t, idx) => (
                      <TableRow key={t.id} hover>
                        <TableCell>{idx + 1}</TableCell>
                        <TableCell sx={{ fontWeight: 600 }}>{t.title}</TableCell>
                        <TableCell>{CATEGORY[t.category] || text(t.category)}</TableCell>
                        <TableCell>
                          <Chip
                            size="small"
                            variant="outlined"
                            color={PRIORITY[t.priority]?.tone || 'default'}
                            label={PRIORITY[t.priority]?.label || text(t.priority)}
                          />
                        </TableCell>
                        <TableCell>
                          <Chip size="small" color={STATUS[t.status]?.tone || 'default'} label={STATUS[t.status]?.label || t.status} />
                        </TableCell>
                        <TableCell>{arDate(t.createdAt)}</TableCell>
                        <TableCell align="right">
                          <IconButton size="small" onClick={() => openDetails(t.id)} aria-label={`عرض التذكرة ${t.id}`}>
                            <OpenInNewOutlined fontSize="small" />
                          </IconButton>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </TableContainer>
            </Box>
          )}

          {tabValue === 5 && (
            <Box role="tabpanel" id="portal-panel-5" aria-labelledby="portal-tab-5" p={3}>
              <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mb: 2.5 }}>
                <Button
                  variant="contained"
                  startIcon={<AccountBalanceWalletOutlined />}
                  onClick={() => openPay('Subscription', 'تجديد الاشتراك')}
                >
                  تجديد الباقة بشام كاش
                </Button>
                <Button variant="outlined" onClick={() => setTabValue(1)}>
                  سداد طلب شراء
                </Button>
              </Stack>

              <TableContainer>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>رقم الطلب</TableCell>
                      <TableCell>ما يُسَدَّد</TableCell>
                      <TableCell>المبلغ</TableCell>
                      <TableCell>رقم العملية</TableCell>
                      <TableCell>الحالة</TableCell>
                      <TableCell>التاريخ</TableCell>
                      <TableCell align="right">إجراء</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {payments.length === 0 && (
                      <TableRow>
                        <TableCell colSpan={7}>
                          <Typography variant="body2" color="text.secondary" align="center" py={2}>
                            لا طلبات سداد بعد — ادفع من تطبيق شام كاش ثم أرسل رقم العملية هنا.
                          </Typography>
                        </TableCell>
                      </TableRow>
                    )}
                    {payments.map((p) => {
                      const st = PAY_STATUS[p.status];
                      return (
                        <TableRow key={p.id} hover>
                          <TableCell sx={{ fontWeight: 600 }}>{p.number}</TableCell>
                          <TableCell>{text(p.targetLabel)}</TableCell>
                          <TableCell>
                            {priced(p.amount, p.currency)}
                            {isForeign(p.currency) && (
                              <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                                ≈ {lira(p.amountBase)} بسعر {Number(p.exchangeRate || 0).toLocaleString('en-US')}
                              </Typography>
                            )}
                          </TableCell>
                          <TableCell sx={{ direction: 'ltr', textAlign: 'right' }}>{text(p.transactionRef)}</TableCell>
                          <TableCell>
                            <Tooltip title={p.status === 'Rejected' ? text(p.staffNotes) : p.invoiceNumber || ''}>
                              <span>
                                <Chip size="small" color={st?.tone || 'default'} label={st?.label || p.status} />
                              </span>
                            </Tooltip>
                            {p.status === 'Confirmed' && p.invoiceNumber && (
                              <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                                {p.invoiceNumber}
                              </Typography>
                            )}
                          </TableCell>
                          <TableCell>{arDate(p.createdAt)}</TableCell>
                          <TableCell align="right">
                            {p.status === 'Pending' && (
                              <Button size="small" color="error" onClick={() => cancelPayment(p.id)}>
                                إلغاء
                              </Button>
                            )}
                          </TableCell>
                        </TableRow>
                      );
                    })}
                  </TableBody>
                </Table>
              </TableContainer>

              <Alert severity="info" sx={{ mt: 2 }}>
                إرسالُ رقم العملية لا يُفعِّل الباقة ولا يصرف المادة: يتحقّق موظّفٌ من الإيصال في التطبيق خلال
                ساعات العمل، وتظهر الوثيقة هنا حين يُؤكَّد. لا تُلغِ طلباً مؤكَّداً من هنا — راجع الإدارة.
              </Alert>
            </Box>
          )}
        </Paper>
      </Container>

      <Dialog open={formOpen} onClose={() => setFormOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>تذكرة دعم جديدة</DialogTitle>
        <DialogContent>
          <TextField
            fullWidth
            label="العنوان"
            value={form.title}
            onChange={(e) => setForm({ ...form, title: e.target.value })}
            margin="normal"
            required
          />
          <TextField
            fullWidth
            label="الوصف"
            multiline
            rows={5}
            value={form.description}
            onChange={(e) => setForm({ ...form, description: e.target.value })}
            margin="normal"
            required
          />
          <Grid container spacing={2}>
            <Grid item xs={12} sm={6}>
              <TextField
                select
                fullWidth
                label="التصنيف"
                value={form.category}
                onChange={(e) => setForm({ ...form, category: e.target.value })}
                margin="normal"
              >
                {Object.entries(CATEGORY).map(([key, label]) => (
                  <MenuItem key={key} value={key}>
                    {label}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField
                select
                fullWidth
                label="الأولوية"
                value={form.priority}
                onChange={(e) => setForm({ ...form, priority: e.target.value })}
                margin="normal"
              >
                {Object.entries(PRIORITY).map(([key, meta]) => (
                  <MenuItem key={key} value={key}>
                    {meta.label}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setFormOpen(false)}>إلغاء</Button>
          <Button onClick={submitTicket} variant="contained" disabled={sending}>
            {sending ? 'جارٍ الإرسال…' : 'إرسال'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!details || detailsLoading} onClose={() => setDetails(null)} maxWidth="sm" fullWidth>
        <DialogTitle>{details?.title || 'التذكرة'}</DialogTitle>
        <DialogContent>
          {detailsLoading || !details ? (
            <Box sx={{ py: 4, textAlign: 'center' }}>
              <CircularProgress size={28} />
            </Box>
          ) : (
            <Box>
              <Stack direction="row" spacing={1} sx={{ mb: 2 }}>
                <Chip size="small" color={STATUS[details.status]?.tone || 'default'} label={STATUS[details.status]?.label || details.status} />
                <Chip size="small" variant="outlined" label={CATEGORY[details.category] || text(details.category)} />
                <Chip
                  size="small"
                  variant="outlined"
                  label={`الأولوية: ${PRIORITY[details.priority]?.label || text(details.priority)}`}
                />
              </Stack>
              <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>
                {text(details.description)}
              </Typography>
              {details.resolution && (
                <Alert severity="success" sx={{ mt: 2 }}>
                  الحل: {details.resolution}
                </Alert>
              )}
              <Divider sx={{ my: 2.5 }} />
              <Typography variant="overline" color="text.secondary">
                الردود ({details.replies.length})
              </Typography>
              {details.replies.length === 0 ? (
                <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                  لا ردود بعد.
                </Typography>
              ) : (
                <Stack spacing={1.5} sx={{ mt: 1.5 }}>
                  {details.replies.map((r) => (
                    <Paper key={r.id} variant="outlined" sx={{ p: 1.5 }}>
                      <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mb: 0.5 }}>
                        <Typography variant="caption" fontWeight={700}>
                          {r.isClient ? 'أنت' : text(r.authorName)}
                        </Typography>
                        <Typography variant="caption" color="text.secondary">
                          {arDate(r.createdAt)}
                        </Typography>
                      </Stack>
                      <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>
                        {r.message}
                      </Typography>
                    </Paper>
                  ))}
                </Stack>
              )}
              <Divider sx={{ my: 2.5 }} />
              <TextField
                fullWidth
                size="small"
                multiline
                rows={3}
                label="اكتب ردّاً للإدارة"
                value={replyText}
                onChange={(e) => setReplyText(e.target.value)}
                inputProps={{ maxLength: 4000 }}
              />
              <Button
                variant="contained"
                size="small"
                sx={{ mt: 1 }}
                startIcon={<SendOutlined />}
                disabled={replyBusy || replyText.trim().length < 2}
                onClick={submitReply}
              >
                {replyBusy ? 'جارٍ الإرسال…' : 'إرسال الرد'}
              </Button>
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setDetails(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={cartOpen} onClose={() => setCartOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>مراجعة طلب الشراء</DialogTitle>
        <DialogContent>
          {cartLines.length === 0 ? (
            <Alert severity="info" sx={{ mt: 1 }}>
              السلة فارغة — أضف مادة من تبويب المتجر أولاً.
            </Alert>
          ) : (
            <Box>
              <TableContainer sx={{ mt: 1 }}>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>المادة</TableCell>
                      <TableCell align="center">الكمية</TableCell>
                      <TableCell align="right">السعر</TableCell>
                      <TableCell align="right">الإجمالي</TableCell>
                      <TableCell />
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {cartLines.map((l) => (
                      <TableRow key={l.id}>
                        <TableCell sx={{ fontWeight: 600 }}>{l.name}</TableCell>
                        <TableCell align="center">
                          <TextField
                            size="small"
                            type="number"
                            value={l.qty}
                            onChange={(e) => setCartQty(l.id, Number(e.target.value))}
                            inputProps={{ min: 1, max: 9999, style: { width: 62, textAlign: 'center' } }}
                          />
                        </TableCell>
                        <TableCell align="right">{priced(l.price, lineCurrency(l))}</TableCell>
                        <TableCell align="right" sx={{ fontWeight: 700 }}>
                          {priced(l.qty * Number(l.price || 0), lineCurrency(l))}
                        </TableCell>
                        <TableCell align="right">
                          <Button size="small" color="error" onClick={() => setCartQty(l.id, 0)}>
                            إزالة
                          </Button>
                        </TableCell>
                      </TableRow>
                    ))}
                    <TableRow>
                      <TableCell colSpan={3}>
                        <Typography variant="subtitle2" fontWeight={800}>
                          الإجمالي
                        </Typography>
                      </TableCell>
                      <TableCell align="right" colSpan={2}>
                        <Typography variant="subtitle2" fontWeight={800} color={cartMixed ? 'warning.main' : 'primary.main'}>
                          {cartTotalText}
                        </Typography>
                      </TableCell>
                    </TableRow>
                  </TableBody>
                </Table>
                {cartMixed && (
                  <Alert severity="warning" sx={{ mt: 1 }}>
                    سلّتُك تجمعُ ليرةً ودولاراً، والطلبُ عندَنا بعملةٍ واحدة — أزلْ مادةً
                    من إحدى العملتينِ أو أرسلْ طلبينِ كلٌّ بعملتِه، وإلا رفضَ السيرفرُ الطلب.
                  </Alert>
                )}
              </TableContainer>
              <TextField
                fullWidth
                multiline
                rows={3}
                label="ملاحظات للفريق (اختياري)"
                value={orderNotes}
                onChange={(e) => setOrderNotes(e.target.value)}
                margin="normal"
                inputProps={{ maxLength: 1000 }}
              />
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                الطلب ليس فاتورة: لا يُحجز المخزون ولا يُطالب بمبلغ حتى تتحقق الإدارة، وبعدها تصدر الفاتورة برقمها.
              </Typography>
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCartOpen(false)}>إلغاء</Button>
          <Button onClick={submitOrder} variant="contained" disabled={orderBusy || cartLines.length === 0}>
            {orderBusy ? 'جارٍ الإرسال…' : 'إرسال الطلب'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={instOpen} onClose={() => setInstOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>طلب تركيب جديد</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0 }}>
            <Grid item xs={12} sm={6}>
              <TextField
                fullWidth
                label="اسم المسؤول"
                value={instForm.contactName}
                onChange={(e) => setInstForm({ ...instForm, contactName: e.target.value })}
                margin="dense"
                inputProps={{ maxLength: 100 }}
              />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField
                fullWidth
                label="رقم الهاتف"
                value={instForm.phone}
                onChange={(e) => setInstForm({ ...instForm, phone: e.target.value })}
                margin="dense"
                required
                inputProps={{ maxLength: 30 }}
              />
            </Grid>
            <Grid item xs={12}>
              <TextField
                fullWidth
                label="العنوان بالتفصيل"
                value={instForm.address}
                onChange={(e) => setInstForm({ ...instForm, address: e.target.value })}
                margin="dense"
                required
                inputProps={{ maxLength: 300 }}
              />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField
                fullWidth
                type="date"
                label="موعد يناسبك"
                value={instForm.preferredDate}
                onChange={(e) => setInstForm({ ...instForm, preferredDate: e.target.value })}
                margin="dense"
                InputLabelProps={{ shrink: true }}
                inputProps={{ min: localDay() }}
              />
            </Grid>
            <Grid item xs={12}>
              <TextField
                fullWidth
                multiline
                rows={4}
                label="ما الذي تحتاجه؟"
                value={instForm.description}
                onChange={(e) => setInstForm({ ...instForm, description: e.target.value })}
                margin="dense"
                required
                inputProps={{ maxLength: 1000 }}
              />
            </Grid>
          </Grid>
          <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
            حدّد التاريخ أولاً: لا يُقبل موعد في الماضي. جدولة الفريق وموعد الفني يظهران في «طلباتي».
          </Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setInstOpen(false)}>إلغاء</Button>
          <Button onClick={submitInstallation} variant="contained" disabled={instBusy}>
            {instBusy ? 'جارٍ الإرسال…' : 'إرسال طلب التركيب'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!orderDetails} onClose={() => setOrderDetails(null)} maxWidth="sm" fullWidth>
        <DialogTitle>{orderDetails?.orderNumber || 'الطلب'}</DialogTitle>
        <DialogContent>
          {orderDetails && (
            <Box>
              <Stack direction="row" spacing={1} sx={{ mb: 2 }} flexWrap="wrap">
                <Chip
                  size="small"
                  color={ORDER_STATUS[orderDetails.status]?.tone || 'default'}
                  label={ORDER_STATUS[orderDetails.status]?.label || orderDetails.status}
                />
                <Chip
                  size="small"
                  variant="outlined"
                  label={`المبلغ: ${priced(orderDetails.total, orderDetails.currency)}`}
                />
                {orderDetails.invoiceNumber && (
                  <Chip size="small" color="success" variant="outlined" label={`فاتورة ${orderDetails.invoiceNumber}`} />
                )}
              </Stack>
              <TableContainer>
                <Table size="small">
                  <TableHead>
                    <TableRow>
                      <TableCell>المادة</TableCell>
                      <TableCell align="center">الكمية</TableCell>
                      <TableCell align="right">السعر</TableCell>
                      <TableCell align="right">الإجمالي</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {(orderDetails.items || []).map((l) => (
                      <TableRow key={l.productId}>
                        <TableCell sx={{ fontWeight: 600 }}>{l.productName}</TableCell>
                        <TableCell align="center">{l.quantity}</TableCell>
                        <TableCell align="right">{priced(l.unitPrice, orderDetails.currency)}</TableCell>
                        <TableCell align="right">{priced(l.lineTotal, orderDetails.currency)}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </TableContainer>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1.5 }}>
                تاريخ الطلب: {arDate(orderDetails.createdAt)}
                {orderDetails.handledAt ? ` · عولج في ${arDate(orderDetails.handledAt)}` : ''}
              </Typography>
              {orderDetails.notes && (
                <Typography variant="body2" sx={{ mt: 1.5, whiteSpace: 'pre-wrap' }}>
                  ملاحظاتك: {orderDetails.notes}
                </Typography>
              )}
              {orderDetails.staffNotes && (
                <Alert severity="info" sx={{ mt: 1.5 }}>
                  ردّ الإدارة: {orderDetails.staffNotes}
                </Alert>
              )}
            </Box>
          )}
        </DialogContent>
        <DialogActions>
          {(orderDetails?.status === 'New' || orderDetails?.status === 'Accepted') && (
            <Button color="error" onClick={() => orderDetails && cancelOrder(orderDetails.id)}>
              إلغاء الطلب
            </Button>
          )}
          <Button onClick={() => setOrderDetails(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>

      {/* سدادٌ بشام كاش: المستحقُّ يُحسب في الخادم ويظهر هنا، والعميل ينسخ رقمَ
          العملية من إيصال تطبيقه. لا تُفعَّل خدمةٌ بهذا الحوار وحدَه. */}
      <Dialog open={payOpen} onClose={() => setPayOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>{`سداد بشام كاش — ${payTarget.label}`}</DialogTitle>
        <DialogContent>
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mt: 1 }}>
            {PAY_CURRENCIES.map((c) => (
              <Button
                key={c.code}
                variant={payForm.currency === c.code ? 'contained' : 'outlined'}
                onClick={() => payCurrency(c.code)}
                disabled={payQuoting}
                sx={{ flex: 1 }}
              >
                {c.label}
              </Button>
            ))}
          </Stack>

          {payQuoting ? (
            <Box sx={{ py: 3, textAlign: 'center' }}>
              <CircularProgress size={26} />
            </Box>
          ) : payQuote && !payQuote.rateAvailable ? (
            <Alert severity="warning" sx={{ mt: 2 }}>
              {payQuote.note || 'لا يمكن السداد بهذه العملة الآن — اختر الليرة أو راجع الإدارة'}
            </Alert>
          ) : payQuote ? (
            <Alert severity="info" sx={{ mt: 2 }}>
              المستحقّ {lira(payQuote.dueBase)}
              {isForeign(payQuote.currency) &&
                ` = ${priced(payQuote.dueForeign, payQuote.currency)} بسعر ${Number(payQuote.exchangeRate || 0).toLocaleString('en-US')}`}
              . ادفع هذا المبلغ في تطبيق شام كاش ثم انسخ رقم العملية.
            </Alert>
          ) : null}

          <TextField
            fullWidth
            label="المبلغ في التطبيق"
            value={payForm.amount}
            onChange={(e) => setPayForm({ ...payForm, amount: e.target.value })}
            margin="normal"
            InputProps={{
              endAdornment: (
                <InputAdornment position="end">
                  {currencySymbol(payQuote?.currency || payForm.currency)}
                </InputAdornment>
              ),
            }}
          />
          <TextField
            fullWidth
            label="رقم عملية شام كاش"
            value={payForm.ref}
            onChange={(e) => setPayForm({ ...payForm, ref: e.target.value })}
            margin="normal"
            required
            helperText="كما يظهر في إيصال التطبيق — أرقام وحروف وشرطة، 6 خانات فأكثر"
            sx={{ '& input': { direction: 'ltr', textAlign: 'right' } }}
          />
          <TextField
            fullWidth
            multiline
            minRows={2}
            label="ملاحظات للإدارة"
            value={payForm.notes}
            onChange={(e) => setPayForm({ ...payForm, notes: e.target.value })}
            margin="normal"
          />
          <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
            إرسالُ الطلب لا يُفعِّل الخدمة: يؤكّده موظّفٌ بعد مطابقة الإيصال، وتظهر الوثيقة في تبويب «السداد».
          </Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPayOpen(false)}>إلغاء</Button>
          <Button onClick={submitPayment} variant="contained" disabled={payBusy || payQuoting || !payQuote}>
            {payBusy ? 'جارٍ الإرسال…' : 'أرسل طلب السداد'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={pwdOpen} onClose={() => setPwdOpen(false)} maxWidth="xs" fullWidth>
        <DialogTitle>تغيير كلمة المرور</DialogTitle>
        <DialogContent>
          <Alert severity="info" sx={{ mt: 1 }}>
            كلمة واحدة تفتح البوابة وتوصِل الإنترنت: تغييرها يغيّر بيانات دخول الراوتر لديك.
            اتصالك الحالي لا ينقطع، لكن عند إعادة الاتصال أدخل الكلمة الجديدة في إعدادات الشبكة.
          </Alert>
          {pwdError && (
            <Alert severity="error" sx={{ mt: 2 }}>
              {pwdError}
            </Alert>
          )}
          <Box component="form" id="pwd-form" onSubmit={(e) => { e.preventDefault(); submitPassword(); }}>
            <PwdField
              label="كلمة المرور الحالية"
              value={pwdForm.current}
              visible={pwdVisible}
              autoComplete="current-password"
              autoFocus
              onChange={(v) => setPwdForm({ ...pwdForm, current: v })}
              onToggleVisible={() => setPwdVisible((s) => !s)}
            />
            <PwdField
              label="كلمة المرور الجديدة"
              value={pwdForm.fresh}
              visible={pwdVisible}
              autoComplete="new-password"
              onChange={(v) => setPwdForm({ ...pwdForm, fresh: v })}
              onToggleVisible={() => setPwdVisible((s) => !s)}
            />
            <PwdField
              label="تأكيد كلمة المرور"
              value={pwdForm.confirm}
              visible={pwdVisible}
              autoComplete="new-password"
              onChange={(v) => setPwdForm({ ...pwdForm, confirm: v })}
              onToggleVisible={() => setPwdVisible((s) => !s)}
            />
          </Box>
          <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
            8 إلى 64 حرفاً: حروف إنكليزية وأرقام و <b>._@#-</b>، وتتضمن حرفاً ورقماً على الأقل.
          </Typography>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setPwdOpen(false)}>إلغاء</Button>
          <Button type="submit" form="pwd-form" variant="contained" disabled={pwdSaving}>
            {pwdSaving ? 'جارٍ الحفظ…' : 'حفظ'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
