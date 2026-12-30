import { useState, useEffect } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer, TableHead, TableRow,
    Button, IconButton, Dialog, DialogTitle, DialogContent, DialogActions, TextField,
    Grid, Alert, Chip, CircularProgress, InputAdornment, TablePagination, Tooltip,
} from '@mui/material';
import { Add as AddIcon, Edit as EditIcon, Delete as DeleteIcon, Refresh as RefreshIcon, Search as SearchIcon, QrCodeScanner } from '@mui/icons-material';
import api from '../services/api';
import { useConfirm } from '../components/Confirm';
import ImageThumbnail from '../components/ImageThumbnail';
import BarcodeScanner from '../components/BarcodeScanner';
import { currencyLabel, currencySymbol, priced as priceText } from '../services/money';

interface Product {
    id: number;
    name: string;
    modelNumber?: string;
    serialNumber?: string;
    costPrice: number;
    // «Unknown» و«Confirmed» و«Estimated»: الفراغُ مجهولٌ، والشاشةُ تسمِّي الجهلَ بدلَ
    // أن تجمعه معَ مجانٍ في خانةِ قيمةٍ واحدةٍ.
    costConfidence?: string | null;
    sellPrice: number;
    // null/قديم = ليرة؛ الخادم يُرجعها صريحةً في القائمة.
    priceCurrency?: string | null;
    quantity: number;
    description?: string;
    minStockAlert?: number;
    isActive?: boolean;
    isLowStock?: boolean;
    hasImage?: boolean;
}

export default function Inventory() {
    const ask = useConfirm();
    const [products, setProducts] = useState<Product[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(25);
    const [search, setSearch] = useState('');
    const [loading, setLoading] = useState(true);
    const [dialogOpen, setDialogOpen] = useState(false);
    const [editingProduct, setEditingProduct] = useState<Product | null>(null);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [submitting, setSubmitting] = useState(false);
    const [scanOpen, setScanOpen] = useState(false);

    // المسحُ هنا سؤالٌ عن الرقمِ لا مطالعةُ بطاقة: /products يبحثُ في الاسمِ والموديلِ
    // والسيريال وحدَها (ProductService.cs:31)، فرقمُ باركودٍ لا يظهرُ في أحدِها لا يُوجَدُ
    // ولو كانَ في الرفِّ — والرسالةُ تقولُ ذلكَ بدلَ أن تَعِدَ بما لا يقع.
    const onScan = (code: string) => {
        setScanOpen(false);
        setError('');
        setSuccess(`بحثٌ عن «${code}» في الاسمِ أو الموديلِ أو السيريال`);
        setSearch(code);
        setPage(0);
    };

    const [formData, setFormData] = useState({
        name: '',
        modelNumber: '',
        serialNumber: '',
        costPrice: '',
        sellPrice: '',
        quantity: '',
        description: '',
        minStockAlert: '5',
    });

    useEffect(() => {
        fetchProducts();
    }, [page, rowsPerPage, search]);

    const fetchProducts = async () => {
        setLoading(true);
        try {
            const res = await api.get('/products', {
                params: { page: page + 1, pageSize: rowsPerPage, search },
            });
            if (res.data?.success) {
                setProducts(res.data.data.data || []);
                setTotal(res.data.data.total || 0);
                setError('');
            } else if (Array.isArray(res.data)) {
                setProducts(res.data);
                setTotal(res.data.length);
                setError('');
            } else {
                setProducts([]);
                setTotal(0);
                setError(res.data?.message || 'تعذّر تحميل المواد.');
            }
        } catch (err: any) {
            // جدولٌ فارغٌ بلا رسالة يُقرأ «لا مواد في المخزن» وهو في الحقيقة انقطاع.
            console.error(err);
            setProducts([]);
            setTotal(0);
            setError(err?.response?.data?.message || 'تعذّر الاتصال بالسيرفر، فلا مواد معروضة.');
        } finally {
            setLoading(false);
        }
    };

    const openCreate = () => {
        setEditingProduct(null);
        setFormData({
            name: '', modelNumber: '', serialNumber: '',
            costPrice: '', sellPrice: '', quantity: '', description: '', minStockAlert: '5',
        });
        setDialogOpen(true);
    };

    const openEdit = (p: Product) => {
        setEditingProduct(p);
        setFormData({
            name: p.name,
            modelNumber: p.modelNumber || '',
            serialNumber: p.serialNumber || '',
            // صفرُ البطاقةِ القديمةِ جهلٌ لا مجانٌ، فلا يُعبَّأُ رقماً يبدو مقصوداً:
            // الفارغُ معناهُ «لم تُكتَبْ»، والمكتوبُ وحدَهُ ما يذهَبُ إلى الدفترِ.
            costPrice: Number(p.costPrice) > 0 ? String(p.costPrice) : '',
            sellPrice: p.sellPrice.toString(),
            quantity: p.quantity.toString(),
            description: p.description || '',
            minStockAlert: (p.minStockAlert ?? 5).toString(),
        });
        setDialogOpen(true);
    };

    const handleSubmit = async () => {
        if (!formData.name.trim()) {
            setError('اسم المنتج مطلوب');
            return;
        }
        setSubmitting(true);
        setError('');
        try {
            // التكلفةُ لا تُرسَلُ إلا مكتوبةً: الخانةُ الفارغةُ «لم تُدرَجْ» لا «صفرٌ»،
            // فمَن مسحَ رقمَ بطاقةٍ محفوظةٍ يُمحو شاهدَها، وذلكَ إجراءٌ يُؤكَّدُ لا إهمالُ
            // مربّعٍ. البطاقةُ الجديدةُ بلا رقمٍ تبقى مجهولةَ الثمنِ كما يقرؤُها الدفترُ.
            const statedCost = formData.costPrice.trim();
            const parsedCost = parseFloat(statedCost);
            const typedCost = statedCost === '' || !Number.isFinite(parsedCost) ? null : parsedCost;
            const storedCost = Number(editingProduct?.costPrice) || 0;
            const wipingCost = !!editingProduct && storedCost > 0 && typedCost === null;
            if (wipingCost && !(await ask(
                `بطاقةُ «${editingProduct?.name}» تحملُ تكلفةَ ${priceText(storedCost, editingProduct?.priceCurrency || 'SYP')} ومربّعُها فارغٌ. ` +
                'حفظُها كذلكَ يُمحو الرقمَ من الدفترِ ويصيرُ ثمنُها مجهولاً لا مجاناً، فلا يُبنى عليهِ ربحٌ ولا تقييمُ رفٍّ.',
                { danger: true, title: 'محوُ تكلفةٍ محفوظةٍ', confirmText: 'امحُ وسمِّها مجهولةً' },
            ))) {
                setSubmitting(false);
                return;
            }
            const data: Record<string, unknown> = {
                name: formData.name.trim(),
                modelNumber: formData.modelNumber.trim() || null,
                serialNumber: formData.serialNumber.trim() || null,
                sellPrice: parseFloat(formData.sellPrice) || 0,
                quantity: parseInt(formData.quantity) || 0,
                description: formData.description || null,
                minStockAlert: parseInt(formData.minStockAlert) || 5,
            };
            if (typedCost !== null) data.costPrice = typedCost;
            else if (wipingCost) data.costPrice = 0;

            if (editingProduct) {
                await api.put(`/products/${editingProduct.id}`, data);
                setSuccess('تم تحديث المنتج بنجاح');
            } else {
                await api.post('/products', data);
                setSuccess('تم إضافة المنتج بنجاح');
            }
            setDialogOpen(false);
            fetchProducts();
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر حفظ المادة، فلم يتغيّر المخزون.');
        } finally {
            setSubmitting(false);
        }
    };

    const handleDelete = async (id: number) => {
        if (!(await ask('هل أنت متأكد من حذف/تعطيل هذا المنتج؟', { danger: true }))) return;
        try {
            await api.delete(`/products/${id}`);
            setSuccess('تم حذف/تعطيل المنتج');
            fetchProducts();
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الحذف');
        }
    };

    // جمعُ ليرةٍ مع دولارٍ في خانةٍ واحدة يُخرج رقماً لا يساوي شيئاً: القيمةُ تُعرض
    // لكل عملةٍ من عملات البطاقات المعروضة على حدة.
    const valueByCurrency = products.reduce<Record<string, number>>((acc, p) => {
        const cur = (p.priceCurrency || 'SYP').toUpperCase();
        acc[cur] = (acc[cur] || 0) + p.quantity * p.costPrice;
        return acc;
    }, {});
    // بطاقةٌ لا ثمنَ لها لا تُجمَعُ معَ بطاقةٍ مجاناً: صفرُ البطاقةِ القديمةِ جهلٌ،
    // فعدُّها في القيمةِ يُنقصُ المخزونَ رقماً لم يقلْهُ أحدٌ. تُعرَضُ وحدَها مسمّاةً.
    const unpriced = products.filter((p) => !(Number(p.costPrice) > 0));
    const unpricedUnits = unpriced.reduce((s, p) => s + (Number(p.quantity) || 0), 0);
    const valueCurrencies = Object.keys(valueByCurrency);
    const lowStock = products.filter((p) => p.quantity <= (p.minStockAlert ?? 5));
    // شاشةُ المنتجات تكتب في بطاقةِ المواد نفسها، والبطاقةُ الجديدة تُفتح بالدولار كما
    // يقرّر الخادم: فالأمانةُ أن تُسمّي الشاشةُ عملتَها بدل أن تكتب «ل.س» فوق رقمٍ دولاريّ.
    const formCurrency = (editingProduct?.priceCurrency || 'USD').toUpperCase();

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
                <Box>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>المخزون</Typography>
                    <Typography variant="body2" color="text.secondary">
                        بطاقات المواد وأرصدة رفوفها وأسعارها.
                    </Typography>
                </Box>
                <Box>
                    <Button variant="outlined" startIcon={<RefreshIcon />} onClick={fetchProducts} sx={{ mr: 1 }}>تحديث</Button>
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>منتج جديد</Button>
                </Box>
            </Box>

            {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Grid container spacing={2} mb={3}>
                <Grid item xs={12} md={4}>
                    <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'primary.main', color: 'primary.contrastText' }}>
                        <Typography variant="body2">قيمة المخزون (بهذه البطاقات)</Typography>
                        <Typography variant="h5">
                            {valueCurrencies.length === 0
                                ? `0 ${currencySymbol('SYP')}`
                                : valueCurrencies.map((c) =>
                                    `${valueByCurrency[c].toLocaleString('ar-SY')} ${currencySymbol(c)}`).join(' + ')}
                        </Typography>
                        {unpriced.length > 0 && (
                            <Typography variant="caption" component="div" sx={{ mt: 0.5, opacity: 0.92 }}>
                                {`${unpriced.length} بطاقةٌ بلا ثمنِ شراءٍ (${unpricedUnits.toLocaleString('ar-SY')} وحدةٌ) لا تدخلُ القيمةَ`}
                            </Typography>
                        )}
                    </Paper>
                </Grid>
                <Grid item xs={12} md={4}>
                    <Paper sx={{ p: 2, textAlign: 'center', bgcolor: lowStock.length > 0 ? 'error.main' : 'success.main', color: lowStock.length > 0 ? 'error.contrastText' : 'success.contrastText' }}>
                        <Typography variant="body2">منخفض المخزون</Typography>
                        <Typography variant="h5">{lowStock.length}</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={12} md={4}>
                    <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'secondary.main', color: 'secondary.contrastText' }}>
                        <Typography variant="body2">إجمالي المنتجات</Typography>
                        <Typography variant="h5">{total}</Typography>
                    </Paper>
                </Grid>
            </Grid>

            <Paper sx={{ p: 2, mb: 2 }}>
                <TextField
                    fullWidth
                    placeholder="بحث بالاسم أو الموديل أو السيريال..."
                    value={search}
                    onChange={(e) => { setSearch(e.target.value); setPage(0); }}
                    InputProps={{
                        startAdornment: <InputAdornment position="start"><SearchIcon /></InputAdornment>,
                        endAdornment: (
                            <InputAdornment position="end">
                                <Tooltip title="التقاط بالكاميرا (سيريال أو موديل)">
                                    <IconButton color="primary" aria-label="التقاط بالكاميرا" onClick={() => setScanOpen(true)}>
                                        <QrCodeScanner />
                                    </IconButton>
                                </Tooltip>
                            </InputAdornment>
                        ),
                    }}
                />
            </Paper>

            <TableContainer component={Paper}>
                <Table>
                    <TableHead>
                        <TableRow>
                            <TableCell>#</TableCell>
                            <TableCell>اسم المنتج</TableCell>
                            <TableCell>الموديل</TableCell>
                            <TableCell>السيريال</TableCell>
                            <TableCell>سعر الشراء</TableCell>
                            <TableCell>سعر المبيع</TableCell>
                            <TableCell>الكمية</TableCell>
                            <TableCell>الحالة</TableCell>
                            <TableCell>إجراءات</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {loading ? (
                            <TableRow><TableCell colSpan={9} align="center"><CircularProgress /></TableCell></TableRow>
                        ) : products.length === 0 ? (
                            // «لا توجد منتجات» كذبٌ عندَ بحثٍ جارٍ: الجوابُ أنَّ لا شيءَ
                            // يُطابِقُ هذا الرقمَ في الاسمِ والموديلِ والسيريال.
                            <TableRow><TableCell colSpan={9} align="center">{search.trim() ? `لا منتجٍ باسمٍ أو موديلَ أو سيريالَ يحملُ «${search.trim()}»` : 'لا توجد منتجات'}</TableCell></TableRow>
                        ) : (
                                    products.map((p, idx) => (
                                        <TableRow key={p.id} hover>
                                            <TableCell>{idx + 1 + page * rowsPerPage}</TableCell>
                                            <TableCell>
                                                <Box display="flex" alignItems="center" gap={1}>
                                                    <ImageThumbnail id={p.id} hasImage={p.hasImage} size={44} />
                                                    <Typography noWrap title={p.name}>{p.name}</Typography>
                                                </Box>
                                            </TableCell>
                                            <TableCell>{p.modelNumber || '-'}</TableCell>
                                            <TableCell>{p.serialNumber || '-'}</TableCell>
                                            <TableCell>{priceText(p.costPrice, p.priceCurrency)}</TableCell>
                                            <TableCell>{priceText(p.sellPrice, p.priceCurrency)}</TableCell>
                                            <TableCell>{p.quantity}</TableCell>
                                            <TableCell>
                                                <Chip
                                                    label={p.quantity <= (p.minStockAlert ?? 5) ? 'منخفض' : 'متوفر'}
                                                    color={p.quantity <= (p.minStockAlert ?? 5) ? 'error' : 'success'}
                                                    size="small"
                                                />
                                            </TableCell>
                                            <TableCell>
                                                <IconButton size="small" onClick={() => openEdit(p)}><EditIcon fontSize="small" /></IconButton>
                                                <IconButton size="small" color="error" onClick={() => handleDelete(p.id)}><DeleteIcon fontSize="small" /></IconButton>
                                            </TableCell>
                                        </TableRow>
                                    ))
                                )}
                    </TableBody>
                </Table>
                <TablePagination
                    component="div"
                    count={total}
                    page={page}
                    rowsPerPage={rowsPerPage}
                    onPageChange={(_, p) => setPage(p)}
                    onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value)); setPage(0); }}
                    labelRowsPerPage="صفوف:"
                />
            </TableContainer>

            <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editingProduct ? 'تعديل منتج' : 'منتج جديد'}</DialogTitle>
                <DialogContent>
                    {error && (
                        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                            {error}
                        </Alert>
                    )}
                    <TextField fullWidth label="اسم المنتج *" margin="normal" value={formData.name}
                        onChange={(e) => setFormData({ ...formData, name: e.target.value })} />
                    <TextField fullWidth label="رقم الموديل" margin="normal" value={formData.modelNumber}
                        onChange={(e) => setFormData({ ...formData, modelNumber: e.target.value })} />
                    <TextField fullWidth label="سيريال نمبر" margin="normal" value={formData.serialNumber}
                        onChange={(e) => setFormData({ ...formData, serialNumber: e.target.value })} />
                    <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                        السعران بـ{currencyLabel(formCurrency)} كما في بطاقة المادة —
                        تغييرُ عملة البطاقة وتسعيرُها بالليرة من شاشة «المواد»، فالخلطُ بين العملتين تقييمٌ لا يرضاه الدفتر.
                    </Typography>
                    <Grid container spacing={2}>
                        <Grid item xs={6}>
                            <TextField fullWidth label="سعر الشراء" type="number" margin="normal" value={formData.costPrice}
                                onChange={(e) => setFormData({ ...formData, costPrice: e.target.value })}
                                helperText="فارغٌ = ثمنٌ لم يُسجَّلْ، لا بضاعةٌ مجاناً"
                                InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol(formCurrency)}</InputAdornment> }} />
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth label="سعر المبيع" type="number" margin="normal" value={formData.sellPrice}
                                onChange={(e) => setFormData({ ...formData, sellPrice: e.target.value })}
                                InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol(formCurrency)}</InputAdornment> }} />
                        </Grid>
                    </Grid>
                    <Grid container spacing={2}>
                        <Grid item xs={6}>
                            <TextField fullWidth label="الكمية" type="number" margin="normal" value={formData.quantity}
                                onChange={(e) => setFormData({ ...formData, quantity: e.target.value })} />
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth label="تنبيه عند انخفاض الكمية" type="number" margin="normal" value={formData.minStockAlert}
                                onChange={(e) => setFormData({ ...formData, minStockAlert: e.target.value })} />
                        </Grid>
                    </Grid>
                    <TextField fullWidth label="وصف" margin="normal" multiline rows={2} value={formData.description}
                        onChange={(e) => setFormData({ ...formData, description: e.target.value })} />
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
                    <Button onClick={handleSubmit} variant="contained" disabled={submitting}>
                        {submitting ? <CircularProgress size={22} /> : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            <BarcodeScanner open={scanOpen} onClose={() => setScanOpen(false)} onDetected={onScan} />
        </Box>
    );
}