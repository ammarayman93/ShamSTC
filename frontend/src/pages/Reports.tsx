import { useState, useEffect, useRef } from 'react';
import {
  Box,
  Typography,
  Paper,
  Grid,
  Card,
  CardContent,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  Button,
  Chip,
  CircularProgress,
  TextField,
  Alert,
} from '@mui/material';
import {
  Download as DownloadIcon,
  Print as PrintIcon,
} from '@mui/icons-material';
import {
  LineChart,
  Line,
  BarChart,
  Bar,
  XAxis,
  YAxis,
  CartesianGrid,
  Tooltip,
  Legend,
  ResponsiveContainer,
  PieChart,
  Pie,
  Cell,
} from 'recharts';
import api from '../services/api';
import { printNode, type PaperWidth } from '../services/printing';
import { lira, priced } from '../services/money';
import { CHART_SERIES } from '../theme/charts';

const COLORS = CHART_SERIES;

// خلاصةُ سطرٍ واحدٍ في جدول: رقمٌ لكلِّ عملةٍ إلى جانبِ رقمِه، لا رقمٌ مجموعٌ
// عبرَ العملاتِ ثمَّ يُسمَّى ليرةً لأنَّ الليرةَ عملةُ الدفاتر.
const byCurrencyText = (rows: any[] | undefined) =>
  (rows || []).map((r) => priced(Number(r.total || 0), r.currency)).join(' + ');

export default function Reports() {
  const [reportType, setReportType] = useState('subscriptions');
  const [period, setPeriod] = useState('month');
  const [data, setData] = useState<any>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  // «الفترة» كانت زينة: الطلب يُرسل بلا تواريخ فيحسب شهراً ثابتاً مهما بدّلتَ
  // أسبوعاً أو سنة. النافذة الآن تُرسل، والتقرير اللحظي (العملاء) لا يوهم بأنها تهمّه.
  const PERIOD_DAYS: Record<string, number> = { week: 7, month: 31, quarter: 92, year: 366 };
  const hasPeriod = reportType !== 'clients';

  useEffect(() => {
    fetchReport();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [reportType, period]);

  const fetchReport = async () => {
    setLoading(true);
    setError('');
    const end = new Date();
    const start = new Date();
    start.setDate(end.getDate() - (PERIOD_DAYS[period] ?? 31));
    const range = { startDate: start.toISOString(), endDate: end.toISOString() };
    try {
      let response;
      switch (reportType) {
        case 'subscriptions':
          response = await api.get('/reports/subscriptions', { params: range });
          break;
        case 'clients':
          response = await api.get('/reports/clients');
          break;
        case 'products':
          response = await api.get('/reports/products', { params: range });
          break;
        case 'margin':
          response = await api.get('/reports/goods-margin', { params: range });
          break;
        default:
          return;
      }
      if (response.data.success) {
        setData(response.data.data);
      } else {
        setData(null);
        setError(response.data.message || 'تعذّر بناء التقرير.');
      }
    } catch (e: any) {
      setData(null);
      setError(e?.response?.data?.message || 'تعذّر الاتصال بالسيرفر، فالتقرير المعروض إن وُجد ليس محدّثاً.');
    } finally {
      setLoading(false);
    }
  };

  const exportCsv = () => {
    const sheets: Array<{ name: string; head: string[]; rows: any[] }> = [];
    if (reportType === 'subscriptions') {
      // إيرادُ الباقةِ ليرِيٌّ بحكمِ التعريف: الاشتراكُ يخزّنُ PaidAmount بالليرةِ لا
      // بخزائنِ العملات، فالملفُ يقولُ ذلكَ في اسمِ العمودِ بدلَ أن يتركَه لفمِ القارئ.
      sheets.push({
        name: 'byPlan',
        head: ['plan', 'count', 'revenueSyp'],
        rows: (data?.byPlan || []).map((p: any) => ({ ...p, revenueSyp: p.revenue })),
      });
    } else if (reportType === 'clients') {
      sheets.push({ name: 'byStatus', head: ['status', 'count'], rows: data?.byStatus || [] });
    } else if (reportType === 'products') {
      // ورقةُ عملةٍ لا عمودُ «إيراداتٍ» واحد: ملفٌ يجمعُ دولارَ السطرِ وليرتَه في خانةٍ
      // واحدةٍ يُفتحُ في Excel على أنَّه رقمٌ، والمرقُّ لا يفرقُ بينَ ١٠٠$ و١٠٠ ل.س.
      sheets.push({ name: 'topProducts', head: ['productName', 'quantitySold'], rows: data?.topProducts || [] });
      sheets.push({
        name: 'revenueByCurrency',
        head: ['productName', 'currency', 'total'],
        rows: (data?.topProducts || []).flatMap((p: any) =>
          (p.revenueByCurrency || []).map((r: any) => ({ productName: p.productName, currency: r.currency, total: r.total }))),
      });
      sheets.push({ name: 'lowStock', head: ['name', 'quantity', 'sellPrice', 'priceCurrency'], rows: data?.lowStockProducts || [] });
      // قيمةُ المخزونِ في الملفِ كما هي على الشاشةِ: يقينٌ وتقديرٌ وجهلٌ وثمنٌ لا يُعرَفُ،
      // فملفٌ يحملُ «total» وحدهُ يوقعُ عليهِ المحاسبُ وهو لا يدرِي أيُّ نصفٍ رقمٌ لم
      // تسألْهُ بطاقةٌ قطُّ.
      sheets.push({
        name: 'stockValueByCurrency',
        head: ['currency', 'confirmed', 'estimated', 'unverified', 'total', 'unpricedUnits', 'unpricedLines'],
        rows: data?.stockValueByCurrency || [],
      });
    } else if (reportType === 'margin') {
      sheets.push({
        name: 'marginByConfidence',
        head: ['confidenceArabic', 'lines', 'units', 'revenueSyp', 'costSyp', 'marginSyp'],
        rows: data?.classes || [],
      });
      sheets.push({
        name: 'summary',
        head: ['revenueSyp', 'costConfirmedSyp', 'costPendingSyp', 'marginConfirmedSyp',
          'marginPendingSyp', 'unpricedLines', 'isFinal'],
        rows: [data],
      });
    }
    const esc = (v: any) => `"${String(v ?? '').replace(/"/g, '""')}"`;
    const csv = '\uFEFF' + sheets
      .flatMap((s) => [s.head.join(','), ...s.rows.map((r: any) => s.head.map((k) => esc(r[k])).join(',')), ''])
      .join('\r\n');
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = `${reportType}-report.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const bodyRef = useRef<HTMLDivElement>(null);

  const TITLES: Record<string, string> = {
    subscriptions: 'تقرير الاشتراكات', clients: 'تقرير العملاء', products: 'تقرير المنتجات',
    margin: 'هامش البضاعة ويقين التكلفة',
  };
  const PERIODS: Record<string, string> = { week: 'أسبوع', month: 'شهر', quarter: 'ربع سنة', year: 'سنة' };

  // الطباعةُ من الجدول المعروض نفسه، لا من لقطة الشاشة: الموظّفُ يطبع ما رأى
  // بالضبط — بلا قائمةٍ جانبية ولا أزرار — على ورقٍ نظامي أو شريط السوق الحراري.
  const handlePrint = (width: PaperWidth = 'a4') => {
    if (!bodyRef.current) return;
    const header = `<div class="doc-head">
        <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">${TITLES[reportType] || 'تقرير'}</div></div>
        <div class="doc-sub" style="text-align:left">${new Date().toLocaleString('ar-EG')}`
      + `${hasPeriod ? `<br>الفترة: ${PERIODS[period] || period}` : ''}</div>
      </div>`;
    printNode(bodyRef.current, width, header);
  };

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>التقارير والإحصائيات</Typography>
          <Typography variant="body2" color="text.secondary">
            {hasPeriod
              ? 'أرقامٌ تُبنى من النافذة الزمنية التي تختارها، ضمن نطاق المركز الحالي.'
              : 'لقطةٌ لحظية لا تتأثر بالنافذة الزمنية.'}
          </Typography>
        </Box>
        {loading && <CircularProgress size={22} />}
      </Box>

      {error && (
        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
          {error}
        </Alert>
      )}

      <Paper sx={{ p: 3, mb: 3 }}>
        <Grid container spacing={2} alignItems="center">
          <Grid item xs={12} md={4}>
            <FormControl fullWidth>
              <InputLabel>نوع التقرير</InputLabel>
              <Select
                value={reportType}
                onChange={(e) => setReportType(e.target.value)}
                label="نوع التقرير"
              >
                <MenuItem value="subscriptions">تقرير الاشتراكات</MenuItem>
                <MenuItem value="clients">تقرير العملاء</MenuItem>
                <MenuItem value="products">تقرير المنتجات</MenuItem>
                <MenuItem value="margin">هامش البضاعة ويقين التكلفة</MenuItem>
              </Select>
            </FormControl>
          </Grid>
          <Grid item xs={12} md={4}>
            <FormControl fullWidth disabled={!hasPeriod}>
              <InputLabel>الفترة</InputLabel>
              <Select
                value={period}
                onChange={(e) => setPeriod(e.target.value)}
                label="الفترة"
              >
                <MenuItem value="week">أسبوع</MenuItem>
                <MenuItem value="month">شهر</MenuItem>
                <MenuItem value="quarter">ربع سنة</MenuItem>
                <MenuItem value="year">سنة</MenuItem>
              </Select>
            </FormControl>
          </Grid>
          <Grid item xs={12} md={4}>
            <Button
              fullWidth
              variant="contained"
              onClick={fetchReport}
              disabled={loading}
            >
              {loading ? 'يُبنى التقرير…' : 'إعادة حساب'}
            </Button>
          </Grid>
        </Grid>
      </Paper>

      {data && (
        <>
          <Paper sx={{ p: 3, mb: 3 }} ref={bodyRef}>
            <Box display="flex" justifyContent="flex-end" gap={2} mb={2} className="no-print">
              <Button variant="outlined" startIcon={<PrintIcon />} onClick={() => handlePrint('a4')}>
                طباعة A4
              </Button>
              <Button variant="outlined" startIcon={<PrintIcon />} onClick={() => handlePrint('80mm')}>
                حراري
              </Button>
              <Button variant="outlined" startIcon={<DownloadIcon />} onClick={exportCsv}>
                تصدير
              </Button>
            </Box>

            {reportType === 'subscriptions' && (
              <>
                <Grid container spacing={3}>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">اشتراكات جديدة</Typography>
                        <Typography variant="h3" color="success.main">
                          {data.summary?.newSubscriptions || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">اشتراكات منتهية</Typography>
                        <Typography variant="h3" color="error.main">
                          {data.summary?.expiredSubscriptions || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">اشتراكات نشطة</Typography>
                        <Typography variant="h3" color="primary.main">
                          {data.summary?.activeSubscriptions || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">نسبة التجديد</Typography>
                        <Typography variant="h3">
                          {data.summary?.renewalRate || 0}%
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                </Grid>

                <Typography variant="h6" sx={{ mt: 3 }}>
                  الاشتراكات حسب الباقة
                </Typography>
                <TableContainer component={Paper} variant="outlined" sx={{ mt: 2 }}>
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        <TableCell>الباقة</TableCell>
                        <TableCell align="right">عدد الاشتراكات</TableCell>
                        <TableCell align="right">الإيرادات</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {data.byPlan?.map((plan: any) => (
                        <TableRow key={plan.plan}>
                          <TableCell>{plan.plan}</TableCell>
                          <TableCell align="right">{plan.count}</TableCell>
                          <TableCell align="right">{lira(plan.revenue)}</TableCell>
                        </TableRow>
                      ))}
                      {(data.byPlan || []).length === 0 && (
                        <TableRow>
                          <TableCell colSpan={3} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                            لا اشتراكات بدأت في هذه الفترة
                          </TableCell>
                        </TableRow>
                      )}
                    </TableBody>
                  </Table>
                </TableContainer>
              </>
            )}

            {reportType === 'clients' && (
              <>
                <Grid container spacing={3}>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">إجمالي العملاء</Typography>
                        <Typography variant="h3" color="primary.main">
                          {data.totalClients || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">عملاء نشطين</Typography>
                        <Typography variant="h3" color="success.main">
                          {data.activeClients || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">عملاء جدد هذا الشهر</Typography>
                        <Typography variant="h3" color="info.main">
                          {data.newClientsThisMonth || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                  <Grid item xs={12} md={3}>
                    <Card>
                      <CardContent>
                        <Typography variant="h6">عملاء غير نشطين</Typography>
                        <Typography variant="h3" color="error.main">
                          {data.inactiveClients || 0}
                        </Typography>
                      </CardContent>
                    </Card>
                  </Grid>
                </Grid>

                <Typography variant="h6" sx={{ mt: 3 }}>
                  العملاء حسب الحالة
                </Typography>
                <Box display="flex" justifyContent="center" mt={2}>
                  {(data.byStatus || []).length === 0 ? (
                    <Box sx={{ height: 300, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                      <Typography color="text.secondary">لا عملاء في الشركة بعد ليُقسَّموا حسب الحالة.</Typography>
                    </Box>
                  ) : (
                  <ResponsiveContainer width="100%" height={300}>
                    <PieChart>
                      <Pie
                        data={data.byStatus || []}
                        cx="50%"
                        cy="50%"
                        labelLine={false}
                        label={({ status, count }) => `${status}: ${count}`}
                        outerRadius={100}
                        fill={CHART_SERIES[0]}
                        dataKey="count"
                        nameKey="status"
                      >
                        {(data.byStatus || []).map((_: any, index: number) => (
                          <Cell key={`cell-${index}`} fill={COLORS[index % COLORS.length]} />
                        ))}
                      </Pie>
                      <Tooltip />
                    </PieChart>
                  </ResponsiveContainer>
                  )}
                </Box>
              </>
            )}

            {reportType === 'products' && (
              <>
                <Grid container spacing={3}>
                  <Grid item xs={12} md={6}>
                    <Typography variant="h6">المنتجات الأكثر مبيعاً</Typography>
                    <TableContainer component={Paper} variant="outlined" sx={{ mt: 2 }}>
                      <Table size="small">
                        <TableHead>
                          <TableRow>
                            <TableCell>المنتج</TableCell>
                            <TableCell align="right">الكمية المباعة</TableCell>
                            <TableCell align="right">الإيرادات</TableCell>
                          </TableRow>
                        </TableHead>
                        <TableBody>
                          {(data.topProducts || []).map((product: any) => (
                            <TableRow key={product.productId}>
                              <TableCell>{product.productName}</TableCell>
                              <TableCell align="right">{product.quantitySold}</TableCell>
                              <TableCell align="right">{byCurrencyText(product.revenueByCurrency)}</TableCell>
                            </TableRow>
                          ))}
                          {(data.topProducts || []).length === 0 && (
                            <TableRow>
                              <TableCell colSpan={3} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                                لا مبيعات في هذه الفترة
                              </TableCell>
                            </TableRow>
                          )}
                        </TableBody>
                      </Table>
                    </TableContainer>
                  </Grid>

                  <Grid item xs={12} md={6}>
                    <Typography variant="h6">منتجات منخفضة المخزون</Typography>
                    <TableContainer component={Paper} variant="outlined" sx={{ mt: 2 }}>
                      <Table size="small">
                        <TableHead>
                          <TableRow>
                            <TableCell>المنتج</TableCell>
                            <TableCell align="right">المتبقي</TableCell>
                            <TableCell align="right">سعر البيع</TableCell>
                          </TableRow>
                        </TableHead>
                        <TableBody>
                          {(data.lowStockProducts || []).map((product: any) => (
                            <TableRow key={product.id}>
                              <TableCell>{product.name}</TableCell>
                              <TableCell align="right">
                                <Chip
                                  label={product.quantity}
                                  color={product.quantity <= 5 ? 'error' : 'warning'}
                                  size="small"
                                />
                              </TableCell>
                              <TableCell align="right">{priced(product.sellPrice, product.priceCurrency)}</TableCell>
                            </TableRow>
                          ))}
                          {(data.lowStockProducts || []).length === 0 && (
                            <TableRow>
                              <TableCell colSpan={3} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                                لا منتج نزل رصيده عند الحد
                              </TableCell>
                            </TableRow>
                          )}
                        </TableBody>
                      </Table>
                    </TableContainer>
                  </Grid>
                </Grid>

                <Card sx={{ mt: 3 }}>
                  <CardContent>
                    {/* اليقينُ أعمدةٌ لا حاشيةٌ: رقمٌ واحدٌ باسمِ «قيمةِ المخزونِ» يساوي
                        بطاقاتٍ لها فواتيرُ وأخرى لم تسألْها بطاقةٌ قطُّ، والمحاسبُ يوقِّعُ
                        على المجموعِ لا على الحاشيةِ. */}
                    <Typography variant="h6">قيمة المخزون حسب العملة ويقين ثمنها</Typography>
                    <TableContainer sx={{ mt: 1 }}>
                      <Table size="small">
                        <TableHead>
                          <TableRow>
                            <TableCell>العملة</TableCell>
                            <TableCell align="right">ثمن مؤكد بمستند</TableCell>
                            <TableCell align="right">ثمن تقديري</TableCell>
                            <TableCell align="right">ثمن لم تسأله بطاقة</TableCell>
                            <TableCell align="right">مجموع ما له رقم</TableCell>
                            <TableCell align="right">رصيد بلا ثمن شراء</TableCell>
                          </TableRow>
                        </TableHead>
                        <TableBody>
                          {(data.stockValueByCurrency || []).map((r: any) => (
                            <TableRow key={r.currency}>
                              <TableCell>{r.currency}</TableCell>
                              <TableCell align="right">{priced(Number(r.confirmed || 0), r.currency)}</TableCell>
                              <TableCell align="right">{priced(Number(r.estimated || 0), r.currency)}</TableCell>
                              <TableCell align="right">{priced(Number(r.unverified || 0), r.currency)}</TableCell>
                              <TableCell align="right">{priced(Number(r.total || 0), r.currency)}</TableCell>
                              <TableCell align="right">
                                {`${Number(r.unpricedUnits || 0)} وحدة في ${Number(r.unpricedLines || 0)} سطراً`}
                              </TableCell>
                            </TableRow>
                          ))}
                          {(data.stockValueByCurrency || []).length === 0 && (
                            <TableRow>
                              <TableCell colSpan={6} align="center" sx={{ py: 4, color: 'text.secondary' }}>
                                لا بطاقاتِ في النطاقِ
                              </TableCell>
                            </TableRow>
                          )}
                        </TableBody>
                      </Table>
                    </TableContainer>
                    {(Number(data.unpricedMaterials || 0)) > 0 && (
                      <Alert severity="warning" sx={{ mt: 2 }}>
                        {data.unpricedMaterials} مادةٌ في النطاقِ بلا ثمنِ شراءٍ: قيمتُها مجهولةٌ
                        لا صفرٌ، فلا تُجمَلْ معَ ما فوقَها في رقمٍ واحدٍ يوقَّعُ عليهِ.
                      </Alert>
                    )}
                  </CardContent>
                </Card>
              </>
            )}

            {reportType === 'margin' && data && (
              <>
                <Alert severity={!data.hasSales ? 'info' : data.isFinal ? 'success' : 'warning'} sx={{ mb: 2 }}>
                  {!data.hasSales
                    ? 'لا سطورَ بيعٍ في الفترةِ: لا ربحَ هنا ولا خسارةَ، والفراغُ لا يُقرَأُ صفراً مؤكَّداً.'
                    : data.isFinal
                      ? 'كلُّ سطرٍ في الفترةِ خرجَ بثمنٍ لهُ مستندٌ — ما أدناهَ يُوقَّعُ عليهِ.'
                      : `ربحٌ غيرُ نهائيٍّ: ${data.marginUnknownLines} سطراً بيعَ بلا ثمنِ شراءٍ،`
                        + ` وهامشٌ بمقدار ${lira(data.marginPendingSyp)} بثمنٍ لا مستندَ خلفَهُ`
                        + ` (${data.confirmedRevenueShare}٪ من الإيرادِ لهُ تكلفةٌ مؤكَّدةٌ).`}
                </Alert>

                <TableContainer>
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        <TableCell>حالة التكلفة</TableCell>
                        <TableCell align="right">السطور</TableCell>
                        <TableCell align="right">الوحدات</TableCell>
                        <TableCell align="right">الإيراد</TableCell>
                        <TableCell align="right">التكلفة</TableCell>
                        <TableCell align="right">الهامش</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {(data.classes || []).map((c: any) => (
                        <TableRow key={c.confidence}>
                          <TableCell>{c.confidenceArabic}</TableCell>
                          <TableCell align="right">{c.lines}</TableCell>
                          <TableCell align="right">{Number(c.units || 0)}</TableCell>
                          <TableCell align="right">{lira(c.revenueSyp)}</TableCell>
                          <TableCell align="right">
                            {c.confidence === 'Unpriced' ? 'لا ثمنَ مدوَّناً' : lira(c.costSyp)}
                          </TableCell>
                          <TableCell align="right">
                            {c.confidence === 'Unpriced' ? 'مجهولٌ' : lira(c.marginSyp)}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TableContainer>

                <Grid container spacing={2} sx={{ mt: 1 }}>
                  {[
                    { label: 'إيراد السطور', value: lira(data.revenueSyp) },
                    { label: 'تكلفة مؤكدة', value: lira(data.costConfirmedSyp) },
                    { label: 'تكلفة معلقة', value: lira(data.costPendingSyp) },
                    { label: 'ربح مؤكد', value: lira(data.marginConfirmedSyp) },
                    { label: 'ربح معلق', value: lira(data.marginPendingSyp) },
                    { label: 'فارق الرأس عن السطور', value: lira(data.documentAdjustmentSyp) },
                  ].map((row) => (
                    <Grid item xs={6} md={2} key={row.label}>
                      <Card>
                        <CardContent>
                          <Typography variant="body2" color="text.secondary">{row.label}</Typography>
                          <Typography variant="h6">{row.value}</Typography>
                        </CardContent>
                      </Card>
                    </Grid>
                  ))}
                </Grid>
              </>
            )}
          </Paper>
        </>
      )}
    </Box>
  );
}