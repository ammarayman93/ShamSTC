import { useState, useEffect, useRef } from 'react';
import {
  Box,
  Typography,
  Grid,
  Card,
  CardContent,
  Paper,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  Chip,
  Tabs,
  Tab,
  TextField,
  Button,
  MenuItem,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  IconButton,
  Alert,
} from '@mui/material';
import {
  AttachMoney as MoneyIcon,
  TrendingUp as TrendingUpIcon,
  TrendingDown as TrendingDownIcon,
  Receipt as ReceiptIcon,
  Add as AddIcon,
  Download as DownloadIcon,
  Refresh as RefreshIcon,
  Print as PrintIcon,
} from '@mui/icons-material';
import {
  LineChart,
  Line,
  BarChart,
  Bar,
  PieChart,
  Pie,
  Cell,
  XAxis,
  YAxis,
  CartesianGrid,
  Tooltip,
  Legend,
  ResponsiveContainer,
} from 'recharts';
import api from '../services/api';
import { boxCurrency, currencyLabel, lira, useCashBoxes } from '../services/money';
import { useAuth } from '../context/AuthContext';
import { printNode, type PaperWidth } from '../services/printing';
import { CHART_SERIES, MONEY_SERIES } from '../theme/charts';
import { DashboardSkeleton } from '../components/SkeletonLoader';

interface DashboardData {
  todayRevenue: number;
  weekRevenue: number;
  monthRevenue: number;
  yearRevenue: number;
  totalRevenue: number;
  todayExpenses: number;
  monthExpenses: number;
  totalExpenses: number;
  // الفوائضُ النقديةُ لا الأرباحُ: تحصيلٌ في دفترِ الدفعاتِ ناقصَ مصروفاتٍ مسجَّلةٍ،
  // وثمنُ ما خرجَ من الرفوفِ ليس في هذا الرقمِ إطلاقاً.
  todaySurplus: number;
  monthSurplus: number;
  totalSurplus: number;
  // هامشُ بضاعةِ الشهرِ على قدرِ يقينِ ثمنِها: المؤكَّدُ ما لهُ مستندٌ، والمعلَّقُ ما
  // كُتِبَ رقمُهُ ولم تُوقَّعْ بطاقتُهُ، والسطرُ بلا ثمنٍ لا هامشَ لهُ يُعرَفُ.
  monthMarginConfirmedSyp: number;
  monthMarginPendingSyp: number;
  monthMarginUnpricedLines: number;
  goodsMarginIsFinal: boolean;
  totalInvoices: number;
  paidInvoices: number;
  unpaidInvoices: number;
  overdueInvoices: number;
  overdueAmount: number;
  totalPayments: number;
  averagePayment: number;
  monthlyRevenue: Array<{ month: string; revenue: number; expenses: number; surplus: number }>;
  expensesByCategory: Array<{ category: string; amount: number; percentage: number }>;
}

const COLORS = CHART_SERIES;

export default function Financial() {
  const [data, setData] = useState<DashboardData | null>(null);
  const [loading, setLoading] = useState(true);
  const [tabValue, setTabValue] = useState(0);
  const bodyRef = useRef<HTMLDivElement | null>(null);
  const [expenseDialogOpen, setExpenseDialogOpen] = useState(false);
  const [expenseError, setExpenseError] = useState('');
  const [pageError, setPageError] = useState('');
  const [savingExpense, setSavingExpense] = useState(false);
  const [expenseForm, setExpenseForm] = useState({
    amount: '',
    reason: '',
    category: '',
    notes: '',
  });

  // المبلغُ يُقرأ بعملةِ الصندوق الذي سيُخصم منه، لا بليرة الدفاتر: صندوقُ «EXP»
  // دولاريٌّ عند بعض المراكز، فارقةُ ليرةٍ فيه تُصرف منها خمسمئة دولار.
  // والعهدةُ الشخصيةُ للمنفّذ أولى من صندوق المصروفات العام حين توجد، مطابقةً لما
  // يختاره الخادم افتراضياً: الليرةُ أولاً ثم أي عهدةٍ نشطة.
  const { user } = useAuth();
  const { boxes } = useCashBoxes();
  const ownCustody = boxes.find((b) => user?.id != null && b.custodianUserId === user.id && boxCurrency(b) === 'SYP')
    || boxes.find((b) => user?.id != null && b.custodianUserId === user.id);
  const expenseBox = ownCustody || boxes.find((b) => (b.code || '').toUpperCase() === 'EXP');
  const expenseCurrency = boxCurrency(expenseBox);

  useEffect(() => {
    fetchData();
  }, []);

  const fetchData = async () => {
    setLoading(true);
    try {
      const response = await api.get('/financial/dashboard');
      if (response.data.success) {
        setData(response.data.data);
        setPageError('');
      } else {
        setPageError(response.data.message || 'تعذّر تحميل الأرقام المالية.');
      }
    } catch (error: any) {
      // الصمتُ هنا يعني لوحةً بأصفارٍ تُقرأ صحّةً: الفشلُ يجب أن يُرى.
      console.error('Error fetching financial data:', error);
      setPageError(error?.response?.data?.message || 'تعذّر الاتصال بالسيرفر، فالأرقام المعروضة ليست محدّثة.');
    } finally {
      setLoading(false);
    }
  };

  const handleAddExpense = async () => {
    const amount = parseFloat(expenseForm.amount);
    if (!(amount > 0)) {
      setExpenseError('أدخل مبلغاً أكبر من صفر');
      return;
    }
    setSavingExpense(true);
    setExpenseError('');
    try {
      await api.post('/financial/expense', {
        amount,
        reason: expenseForm.reason,
        category: expenseForm.category,
        notes: expenseForm.notes,
      });
      setExpenseDialogOpen(false);
      setExpenseForm({ amount: '', reason: '', category: '', notes: '' });
      fetchData();
    } catch (error: any) {
      // الرفض صار معناه شيئاً مسموعاً: صندوق المصاريف لا يحمل ما يكفي، ولم يُسجَّل
      // شيء إطلاقاً. كان الخطأ يبتلعه console فيظن الموظف أن السند مرَّ.
      setExpenseError(error?.response?.data?.message || 'تعذّر تسجيل المصروف');
    } finally {
      setSavingExpense(false);
    }
  };

  const handleExportReport = async () => {
    try {
      const response = await api.get('/reports/export/financial', {
        responseType: 'blob',
      });
      const url = window.URL.createObjectURL(new Blob([response.data]));
      const link = document.createElement('a');
      link.href = url;
      link.setAttribute('download', 'financial_report.csv');
      document.body.appendChild(link);
      link.click();
      link.remove();
    } catch (error: any) {
      console.error('Error exporting report:', error);
      const body = error?.response?.data;
      if (body instanceof Blob) {
        body.text().then((t) => {
          let m = 'تعذّر تصدير التقرير.';
          try { m = JSON.parse(t)?.message || m; } catch { /* حملٌ ثنائي بلا رسالة */ }
          setPageError(m);
        });
      } else {
        setPageError(body?.message || 'تعذّر تصدير التقرير.');
      }
    }
  };

  if (loading) {
    // البياضُ المفاجئ يُقرأ «لا بيانات»: الهيكلُ العظمي يقول إن الأرقام لم تصل بعد.
    return <DashboardSkeleton />;
  }

  const summaryCards = [
    {
      title: 'إجمالي الإيرادات',
      value: lira(data?.totalRevenue),
      icon: <TrendingUpIcon sx={{ fontSize: 40 }} />,
      color: 'success.main',
    },
    {
      title: 'إجمالي المصروفات',
      value: lira(data?.totalExpenses),
      icon: <TrendingDownIcon sx={{ fontSize: 40 }} />,
      color: 'error.main',
    },
    {
      // الاسمُ يسمّي مصدرَ الرقمِ: من قرَأَ «صافي الربحِ» فوقَ تحصيلٍ ومصروفاتٍ بنى
      // قراراً على رقمٍ لا يعرفُ كم كلفَتِ البضاعةُ التي بيعتْ فيهِ.
      title: 'الفائض النقدي',
      value: lira(data?.totalSurplus),
      icon: <MoneyIcon sx={{ fontSize: 40 }} />,
      color: 'primary.main',
    },
    {
      title: 'ربح بضاعة الشهر المؤكَّد',
      value: lira(data?.monthMarginConfirmedSyp),
      icon: <TrendingUpIcon sx={{ fontSize: 40 }} />,
      color: data?.goodsMarginIsFinal ? 'success.main' : 'warning.main',
    },
    {
      title: 'الفواتير المتأخرة',
      value: `${data?.overdueInvoices || 0}`,
      icon: <ReceiptIcon sx={{ fontSize: 40 }} />,
      color: 'warning.main',
    },
  ];

  const TAB_TITLES = ['الإيرادات الشهرية', 'المصروفات حسب الفئة', 'الفواتير'];

  // اللوحةُ تُطبع كما تُرى: البطاقاتُ الأربع والتبويبُ المفتوح، بلا شريطِ أدواتٍ ولا تبويبات.
  const handlePrint = (width: PaperWidth = 'a4') => {
    if (!bodyRef.current) return;
    const header = `<div class="doc-head">
        <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">التبويبة المالية — ${TAB_TITLES[tabValue]}</div></div>
        <div class="doc-sub" style="text-align:left">${new Date().toLocaleString('ar-EG')}</div>
      </div>`;
    printNode(bodyRef.current, width, header);
  };

  return (
    <Box ref={bodyRef}>
      {pageError && (
        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setPageError('')} className="no-print">
          {pageError}
        </Alert>
      )}
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3} className="no-print">
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>التبويبة المالية</Typography>
          <Typography variant="body2" color="text.secondary">
            ما دخل الصندوق وما خرج منه — الأرقام تتبع الفرع المختار في الأعلى.
          </Typography>
        </Box>
        <Box>
          <Button
            variant="outlined"
            startIcon={<RefreshIcon />}
            onClick={fetchData}
            sx={{ mr: 1 }}
          >
            تحديث
          </Button>
          <Button
            variant="outlined"
            startIcon={<DownloadIcon />}
            onClick={handleExportReport}
            sx={{ mr: 1 }}
          >
            تصدير
          </Button>
          <Button
            variant="outlined"
            startIcon={<PrintIcon />}
            onClick={() => handlePrint('a4')}
            sx={{ mr: 1 }}
          >
            طباعة A4
          </Button>
          <Button
            variant="contained"
            startIcon={<AddIcon />}
            onClick={() => setExpenseDialogOpen(true)}
          >
            إضافة مصروف
          </Button>
        </Box>
      </Box>

      <Grid container spacing={3}>
        {summaryCards.map((card, index) => (
          <Grid item xs={12} sm={6} md={3} key={index}>
            <Card>
              <CardContent>
                <Box display="flex" justifyContent="space-between" alignItems="center">
                  <Box>
                    <Typography color="textSecondary" gutterBottom>
                      {card.title}
                    </Typography>
                    <Typography variant="h5">{card.value}</Typography>
                  </Box>
                  <Box sx={{ color: card.color }}>{card.icon}</Box>
                </Box>
              </CardContent>
            </Card>
          </Grid>
        ))}
      </Grid>

      {/* اليقينُ يُعلَنُ تحتَ الرقمِ لا معَهُ: بطاقةٌ واحدةٌ بلا ثمنٍ موقَّعٍ تسحبُ
          صفةَ «النهائيِّ» عن ربحِ الشهرِ كلِّهِ، ومن كُتِبَ لهُ الرقمُ وحدَهُ قرَأَ
          ميزاناً لم يكتملْ. */}
      {data && !data.goodsMarginIsFinal && (
        <Alert severity="warning" sx={{ mt: 2 }} className="no-print">
          ربحُ البضاعةِ أعلاه قراءةٌ أوليّةٌ لا ميزانٌ: {data.monthMarginUnpricedLines} سطراً
          بيعَ بلا ثمنِ شراءٍ، وهامشٌ بمقدار {lira(data.monthMarginPendingSyp)} بثمنٍ لا
          مستندَ خلفَهُ. أكْمِلِ التكاليفَ من بطاقةِ المادةِ ليُجمَلَ الرقمُ.
        </Alert>
      )}

      <Paper sx={{ mt: 3 }}>
        <Tabs value={tabValue} onChange={(_, v) => setTabValue(v)} className="no-print">
          <Tab label="الإيرادات الشهرية" />
          <Tab label="المصروفات حسب الفئة" />
          <Tab label="الفواتير" />
        </Tabs>

        <Box sx={{ p: 3 }}>
          {tabValue === 0 && (
            (data?.monthlyRevenue || []).length === 0 ? (
              <Box sx={{ height: 400, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                <Typography color="text.secondary">
                  لا إيرادات مسجّلة بعد — أول فاتورة مدفوعة تظهر هنا من تلقاء نفسها.
                </Typography>
              </Box>
            ) : (
              <ResponsiveContainer width="100%" height={400}>
                <BarChart data={data?.monthlyRevenue || []}>
                  <CartesianGrid strokeDasharray="3 3" />
                  <XAxis dataKey="month" />
                  <YAxis />
                  <Tooltip />
                  <Legend />
                  <Bar dataKey="revenue" fill={MONEY_SERIES.revenue} name="الإيرادات" />
                  <Bar dataKey="expenses" fill={MONEY_SERIES.expenses} name="المصروفات" />
                  <Bar dataKey="surplus" fill={MONEY_SERIES.surplus} name="الفائض النقدي" />
                </BarChart>
              </ResponsiveContainer>
            )
          )}

          {tabValue === 1 && (
            <Grid container spacing={3}>
              <Grid item xs={12} md={6}>
                {(data?.expensesByCategory || []).length === 0 ? (
                  <Box sx={{ height: 300, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                    <Typography color="text.secondary">
                      لا مصروفات مسجّلة بعد ليُقسَّم شيء حسب الفئة.
                    </Typography>
                  </Box>
                ) : (
                  <ResponsiveContainer width="100%" height={300}>
                    <PieChart>
                      <Pie
                        data={data?.expensesByCategory || []}
                        cx="50%"
                        cy="50%"
                        labelLine={false}
                        label={({ category, percentage }) => `${category}: ${percentage}%`}
                        outerRadius={80}
                        fill={CHART_SERIES[0]}
                        dataKey="amount"
                      >
                        {(data?.expensesByCategory || []).map((_, index) => (
                          <Cell key={`cell-${index}`} fill={COLORS[index % COLORS.length]} />
                        ))}
                      </Pie>
                      <Tooltip />
                    </PieChart>
                  </ResponsiveContainer>
                )}
              </Grid>
              <Grid item xs={12} md={6}>
                <TableContainer component={Paper} variant="outlined">
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        <TableCell>الفئة</TableCell>
                        <TableCell align="right">المبلغ</TableCell>
                        <TableCell align="right">النسبة</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {(data?.expensesByCategory || []).map((cat) => (
                        <TableRow key={cat.category}>
                          <TableCell>{cat.category}</TableCell>
                          <TableCell align="right">{lira(cat.amount)}</TableCell>
                          <TableCell align="right">{cat.percentage}%</TableCell>
                        </TableRow>
                      ))}
                      {(data?.expensesByCategory || []).length === 0 && (
                        <TableRow>
                          <TableCell colSpan={3} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                            لا مصروفات في الفترات المحسوبة
                          </TableCell>
                        </TableRow>
                      )}
                    </TableBody>
                  </Table>
                </TableContainer>
              </Grid>
            </Grid>
          )}

          {tabValue === 2 && (
            <Grid container spacing={3}>
              <Grid item xs={12} md={4}>
                <Card variant="outlined">
                  <CardContent>
                    <Typography variant="h6">ملخص الفواتير</Typography>
                    <Box display="flex" justifyContent="space-between" mt={2}>
                      <Typography>إجمالي الفواتير:</Typography>
                      <Typography fontWeight="bold">{data?.totalInvoices || 0}</Typography>
                    </Box>
                    <Box display="flex" justifyContent="space-between" mt={1}>
                      <Typography>مدفوعة:</Typography>
                      <Chip label={data?.paidInvoices || 0} color="success" size="small" />
                    </Box>
                    <Box display="flex" justifyContent="space-between" mt={1}>
                      <Typography>غير مدفوعة:</Typography>
                      <Chip label={data?.unpaidInvoices || 0} color="warning" size="small" />
                    </Box>
                    <Box display="flex" justifyContent="space-between" mt={1}>
                      <Typography>متأخرة:</Typography>
                      <Chip label={data?.overdueInvoices || 0} color="error" size="small" />
                    </Box>
                    <Box display="flex" justifyContent="space-between" mt={2} pt={2} borderTop={(t) => `1px solid ${t.palette.divider}`}>
                      <Typography>قيمة المتأخرات:</Typography>
                      <Typography fontWeight="bold" color="error">
                        {lira(data?.overdueAmount)}
                      </Typography>
                    </Box>
                  </CardContent>
                </Card>
              </Grid>
              <Grid item xs={12} md={8}>
                <Card variant="outlined">
                  <CardContent>
                    <Typography variant="h6">متوسط الدفع</Typography>
                    <Typography variant="h3" color="primary">
                      {lira(data?.averagePayment)}
                    </Typography>
                    <Typography color="textSecondary">
                      إجمالي عدد المدفوعات: {data?.totalPayments || 0}
                    </Typography>
                  </CardContent>
                </Card>
              </Grid>
            </Grid>
          )}
        </Box>
      </Paper>

      {/* إضافة مصروف Dialog */}
      <Dialog open={expenseDialogOpen} onClose={() => { setExpenseDialogOpen(false); setExpenseError(''); }} maxWidth="sm" fullWidth>
        <DialogTitle>إضافة مصروف جديد</DialogTitle>
        <DialogContent>
          <TextField
            fullWidth
            label={`المبلغ بـ${currencyLabel(expenseCurrency)}`}
            type="number"
            value={expenseForm.amount}
            onChange={(e) => setExpenseForm({ ...expenseForm, amount: e.target.value })}
            margin="normal"
            helperText={ownCustody
              ? 'يُخصم من عهدتك الافتراضية ويُسجَّل المنفّذ على السند، ويُحفظ ما يعادله بالليرة بسعر الصرف المسجَّل.'
              : 'يُخصم من صندوق المصروفات، ويُحفظ ما يعادله بالليرة بسعر الصرف المسجَّل.'}
            required
          />
          <TextField
            fullWidth
            label="السبب"
            value={expenseForm.reason}
            onChange={(e) => setExpenseForm({ ...expenseForm, reason: e.target.value })}
            margin="normal"
            required
          />
          <TextField
            fullWidth
            select
            label="الفئة"
            value={expenseForm.category}
            onChange={(e) => setExpenseForm({ ...expenseForm, category: e.target.value })}
            margin="normal"
            required
          >
            <MenuItem value="Salaries">رواتب</MenuItem>
            <MenuItem value="Rent">إيجار</MenuItem>
            <MenuItem value="Equipment">معدات</MenuItem>
            <MenuItem value="Marketing">تسويق</MenuItem>
            <MenuItem value="Utilities">فواتير</MenuItem>
            <MenuItem value="Other">أخرى</MenuItem>
          </TextField>
          <TextField
            fullWidth
            label="ملاحظات"
            value={expenseForm.notes}
            onChange={(e) => setExpenseForm({ ...expenseForm, notes: e.target.value })}
            margin="normal"
            multiline
            rows={3}
          />
          {expenseError && (
            <Alert severity="error" sx={{ mt: 2 }} onClose={() => setExpenseError('')}>
              {expenseError}
            </Alert>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setExpenseDialogOpen(false)}>إلغاء</Button>
          <Button onClick={handleAddExpense} variant="contained" disabled={!expenseForm.amount || !expenseForm.reason || savingExpense}>
            {savingExpense ? 'جارٍ الحفظ…' : 'إضافة'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}