import { useState, useEffect } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer, TableHead, TableRow,
    Button, Dialog, DialogTitle, DialogContent, DialogActions, TextField,
    Grid, Alert, CircularProgress, MenuItem, FormControl, InputLabel, Select, InputAdornment,
    TablePagination, Autocomplete, IconButton, Tooltip,
} from '@mui/material';
import { Add as AddIcon, Refresh as RefreshIcon, QrCodeScanner } from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { currencySymbol, priced } from '../services/money';
import MoneyTotals from '../components/MoneyTotals';
import BarcodeScanner from '../components/BarcodeScanner';

interface Product {
    id: number;
    name: string;
    modelNumber?: string;
    sellPrice: number;
    // سعرُ البطاقةٍ يُحفَظ بعملةِ المادةِ لا بعملةِ الشاشةِ، والافتراضيُّ دولارٌ.
    priceCurrency?: string | null;
    quantity: number;
}

interface ClientOption {
    id: number;
    fullName: string;
    username: string;
}

interface Sale {
    id: number;
    productId: number;
    productName: string;
    modelNumber?: string;
    quantity: number;
    unitSellPrice: number;
    total: number;
    // السطرُ يحملُ عملةَ بطاقةِ المادةِ التي بيعتْ: رقمٌ هنا بلا هذه التسميةِ يُقرأُ
    // ليرةً وهو في الحقيقةِ دولارٌ.
    currency?: string | null;
    clientId?: number;
    clientName?: string;
    serialNumber?: string;
    date: string;
    notes?: string;
}

export default function Sales() {
    const [sales, setSales] = useState<Sale[]>([]);
    const [products, setProducts] = useState<Product[]>([]);
    const [clients, setClients] = useState<ClientOption[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(25);
    const [loading, setLoading] = useState(true);
    const [dialogOpen, setDialogOpen] = useState(false);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [submitting, setSubmitting] = useState(false);
    const [scanOpen, setScanOpen] = useState(false);

    const [formData, setFormData] = useState({
        productId: '',
        quantity: '',
        unitSellPrice: '',
        clientId: null as number | null,
        clientName: '',
        serialNumber: '',
        notes: '',
    });

    useEffect(() => {
        fetchSales();
        fetchProducts();
        fetchClients();
    }, [page, rowsPerPage]);

    const fetchSales = async () => {
        setLoading(true);
        try {
            const res = await api.get('/sales', { params: { page: page + 1, pageSize: rowsPerPage } });
            if (res.data?.success) {
                setSales(res.data.data.data || []);
                setTotal(res.data.data.total || 0);
                setError('');
            } else if (Array.isArray(res.data)) {
                setSales(res.data);
                setTotal(res.data.length);
                setError('');
            } else {
                setSales([]);
                setTotal(0);
                setError(res.data?.message || 'تعذّر تحميل الفواتير.');
            }
        } catch (err: any) {
            // صمتُ الفشل يجعل الجدول الفارغ يبدو «لا مبيعات» لا «انقطع الاتصال».
            console.error(err);
            setSales([]);
            setTotal(0);
            setError(err?.response?.data?.message || 'تعذّر الاتصال بالسيرفر، فالفواتير المعروضة ليست كاملة.');
        } finally {
            setLoading(false);
        }
    };

    const fetchProducts = async () => {
        try {
            const res = await api.get('/products', { params: { pageSize: 500 } });
            const list = res.data?.success ? res.data.data.data : res.data;
            setProducts(Array.isArray(list) ? list : []);
            noteRead('المنتجات');
        } catch (err) {
            noteUnread('المنتجات', err);
            setProducts([]);
        }
    };

    const fetchClients = async () => {
        try {
            // /clients/options: كل الدفتر. سقف /clients نفسه 200 صفاً مهما طلبت.
            const res = await api.get('/clients/options');
            const list = res.data?.success ? res.data.data : res.data;
            setClients(Array.isArray(list) ? list : []);
            noteRead('المشتركون');
        } catch (err) {
            noteUnread('المشتركون', err);
            setClients([]);
        }
    };

    const handleProductChange = (productId: string) => {
        const p = products.find((x) => x.id === parseInt(productId));
        setFormData({
            ...formData,
            productId,
            unitSellPrice: p ? p.sellPrice.toString() : formData.unitSellPrice,
        });
    };

    // المسحُ هنا اختيارٌ للمادةِ لا إضافةُ سطرٍ: قائمةُ /products محمولةٌ حدَّها 500،
    // فمادةٌ صحيحةٌ خارجَها كانت ستُختارُ ثم تظهرُ في المستطيلٍ فارغةً. تُدرَجُ في
    // القائمةِ أولاً ثم تُنتقى، لأنَّ العرضَ يقرأُ منها لا من جوابِ الماسحِ وحدَهُ.
    const onScan = async (code: string) => {
        setScanOpen(false);
        setError('');
        try {
            const res = await api.get(`/materials/by-barcode/${encodeURIComponent(code)}`);
            const m = res.data?.data ?? res.data;
            if (!m?.id) {
                setError(`لا مادة بالرقم ${code} — اخترها من القائمة أو أمسح بطاقةً أخرى`);
                return;
            }
            if (Number(m.quantity) <= 0) {
                setError(`«${m.name}» معروفةٌ بالرقم ${code} لكن رصيدها صفرٌ — لا تُباع`);
                return;
            }
            const known = products.some((p) => p.id === m.id);
            if (!known) {
                setProducts((prev) => [...prev, {
                    id: m.id, name: m.name, modelNumber: m.modelNumber,
                    sellPrice: m.sellPrice, priceCurrency: m.priceCurrency, quantity: m.quantity,
                }]);
            }
            setFormData((prev) => ({
                ...prev,
                productId: String(m.id),
                unitSellPrice: String(m.sellPrice ?? prev.unitSellPrice),
            }));
            setSuccess(known
                ? `«${m.name}» من المسح — متوفر: ${m.quantity}`
                : `«${m.name}» من المسح — أُدرِجت في القائمة لأنها خارج المحمَّل`);
        } catch (err: any) {
            setError(err?.response?.data?.message || `لا مادة بالرقم ${code}`);
        }
    };

    const handleSubmit = async () => {
        setSubmitting(true);
        setError('');
        try {
            const productId = parseInt(formData.productId);
            const quantity = parseInt(formData.quantity);
            if (!productId) throw new Error('اختر منتجاً');
            if (!quantity || quantity <= 0) throw new Error('الكمية غير صالحة');

            const selected = products.find((p) => p.id === productId);
            if (selected && quantity > selected.quantity) {
                throw new Error(`الكمية المتوفرة فقط ${selected.quantity}`);
            }

            const data = {
                productId,
                quantity,
                unitSellPrice: formData.unitSellPrice ? parseFloat(formData.unitSellPrice) : null,
                clientId: formData.clientId || null,
                clientName: formData.clientName || null,
                serialNumber: formData.serialNumber || null,
                notes: formData.notes || null,
            };

            await api.post('/sales/sell', data);
            setSuccess('تم تسجيل عملية البيع بنجاح');
            setDialogOpen(false);
            fetchSales();
            fetchProducts();
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err.response?.data?.message || err.message || 'تعذّر تسجيل عملية البيع، فلم يَنقُص مخزون ولا صدرت فاتورة.');
        } finally {
            setSubmitting(false);
        }
    };

    // المجموعُ لا يعبرُ العملاتِ: الجمعُ المباشرُ يُلقي دولارَ سطرٍ في رقمٍ ليرِيٍّ،
    // فتُجمَعُ كلُّ عملةٍ على حدةٍ وتُسمَّى.
    const totalByCurrency = Array.from(
        new Set(sales.map((s) => (s.currency || 'SYP').toUpperCase()))
    )
        .sort()
        .map((currency) => ({
            currency,
            total: sales
                .filter((s) => (s.currency || 'SYP').toUpperCase() === currency)
                .reduce((sum, s) => sum + Number(s.total || 0), 0),
        }));
    const priceCurrency = products.find((p) => p.id === parseInt(formData.productId))?.priceCurrency;

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
                <Box>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>المبيعات</Typography>
                    <Typography variant="body2" color="text.secondary">
                        عمليات بيع المواد من المخزون، مع فواتيرها وحالة دفعها.
                    </Typography>
                </Box>
                <Box>
                    <Button variant="outlined" startIcon={<RefreshIcon />} onClick={fetchSales} sx={{ mr: 1 }}>تحديث</Button>
                    <Button variant="contained" color="success" startIcon={<AddIcon />} onClick={() => {
                        setFormData({
                            productId: '', quantity: '', unitSellPrice: '',
                            clientId: null, clientName: '', serialNumber: '', notes: '',
                        });
                        setDialogOpen(true);
                    }}>
                        عملية بيع جديدة
          </Button>
                </Box>
            </Box>

            {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Grid container spacing={2} mb={3}>
                <Grid item xs={12} md={4}>
                    <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'primary.main', color: 'primary.contrastText' }}>
                        <Typography variant="body2">إجمالي المبيعات حسب العملة</Typography>
                        <MoneyTotals rows={totalByCurrency} />
                    </Paper>
                </Grid>
                <Grid item xs={12} md={4}>
                    <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'info.main', color: 'info.contrastText' }}>
                        <Typography variant="body2">عدد العمليات</Typography>
                        <Typography variant="h5">{total}</Typography>
                    </Paper>
                </Grid>
            </Grid>

            <TableContainer component={Paper}>
                <Table>
                    <TableHead>
                        <TableRow>
                            <TableCell>#</TableCell>
                            <TableCell>اسم المنتج</TableCell>
                            <TableCell>الموديل</TableCell>
                            <TableCell>الكمية</TableCell>
                            <TableCell>سعر المبيع</TableCell>
                            <TableCell>الإجمالي</TableCell>
                            <TableCell>اسم العميل</TableCell>
                            <TableCell>السيريال</TableCell>
                            <TableCell>التاريخ</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {loading ? (
                            <TableRow><TableCell colSpan={9} align="center"><CircularProgress /></TableCell></TableRow>
                        ) : sales.length === 0 ? (
                            <TableRow><TableCell colSpan={9} align="center">لا توجد مبيعات</TableCell></TableRow>
                        ) : (
                                    sales.map((s, idx) => (
                                        <TableRow key={s.id} hover>
                                            <TableCell>{idx + 1 + page * rowsPerPage}</TableCell>
                                            <TableCell>{s.productName}</TableCell>
                                            <TableCell>{s.modelNumber || '-'}</TableCell>
                                            <TableCell>{s.quantity}</TableCell>
                                            <TableCell>{priced(s.unitSellPrice ?? s.total / s.quantity, s.currency)}</TableCell>
                                            <TableCell>{priced(s.total, s.currency)}</TableCell>
                                            <TableCell>{s.clientName || '-'}</TableCell>
                                            <TableCell>{s.serialNumber || '-'}</TableCell>
                                            <TableCell>{new Date(s.date).toLocaleDateString('ar-EG')}</TableCell>
                                        </TableRow>
                                    ))
                                )}
                    </TableBody>
                </Table>
                <TablePagination
                    component="div" count={total} page={page} rowsPerPage={rowsPerPage}
                    onPageChange={(_, p) => setPage(p)}
                    onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value)); setPage(0); }}
                    labelRowsPerPage="صفوف:"
                />
            </TableContainer>

            <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>عملية بيع جديدة</DialogTitle>
                <DialogContent>
                    {/* تنبيهاتُ الصفحةِ تسقطُ خلفَ portal الحوارِ: بلا هذا السطرِ يفشلُ
                        البيعُ ولا يرى أحدٌ أنَّ المخزونَ لم ينقُصْ والفاتورةَ لم تصدرْ. */}
                    {error && (
                        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                            {error}
                        </Alert>
                    )}
                    <Box display="flex" gap={0.5} alignItems="flex-start">
                        <FormControl fullWidth margin="normal">
                            {/* بلا labelId لا اسمَ للقارئِ الشاشةِ: خانةٌ تُختارُ منها
                                المادةُ وتُنطقُ «combobox, empty» لمن يسمعُ لا لمن يرى. */}
                            <InputLabel id="sale-product-label">المنتج *</InputLabel>
                            <Select labelId="sale-product-label" id="sale-product-select" value={formData.productId} label="المنتج *" onChange={(e) => handleProductChange(e.target.value as string)}>
                                {products.filter((p) => p.quantity > 0).map((p) => (
                                    <MenuItem key={p.id} value={p.id}>
                                        {p.name} {p.modelNumber ? `(${p.modelNumber})` : ''} — {priced(p.sellPrice, p.priceCurrency)} — متوفر: {p.quantity}
                                    </MenuItem>
                                ))}
                            </Select>
                        </FormControl>
                        <Tooltip title="التقاط باركود المادة بالكاميرا">
                            <IconButton aria-label="التقاط باركود المادة" onClick={() => setScanOpen(true)} sx={{ mt: 1.5 }}>
                                <QrCodeScanner />
                            </IconButton>
                        </Tooltip>
                    </Box>

                    <Grid container spacing={2}>
                        <Grid item xs={6}>
                            <TextField fullWidth label="الكمية *" type="number" margin="normal" value={formData.quantity}
                                onChange={(e) => setFormData({ ...formData, quantity: e.target.value })} />
                        </Grid>
                        <Grid item xs={6}>
                            {/* المبلغُ يُحفَظُ بعملةِ بطاقةِ المادةِ لا بعملةِ هذهِ الشاشةِ:
                                تسميةُ الخانةِ ليرةً تدعو المستخدمَ إلى كتابةِ سعرِ دولارٍ ليرياً. */}
                            <TextField fullWidth label="سعر المبيع للوحدة" type="number" margin="normal" value={formData.unitSellPrice}
                                onChange={(e) => setFormData({ ...formData, unitSellPrice: e.target.value })}
                                InputProps={{
                                    endAdornment: priceCurrency ? (
                                        <InputAdornment position="end">{currencySymbol(priceCurrency)}</InputAdornment>
                                    ) : undefined
                                }}
                                helperText="اتركه فارغاً لاستخدام سعر المنتج — العملة من بطاقة المادة" />
                        </Grid>
                    </Grid>

                    <Autocomplete
                        options={clients}
                        getOptionLabel={(c) => `${c.fullName} (${c.username})`}
                        onChange={(_, value) => setFormData({
                            ...formData,
                            clientId: value?.id || null,
                            clientName: value?.fullName || formData.clientName,
                        })}
                        renderInput={(params) => (
                            <TextField {...params} label="اختر عميلاً (اختياري)" margin="normal" />
                        )}
                    />

                    <TextField fullWidth label="اسم العميل (يدوي)" margin="normal" value={formData.clientName}
                        onChange={(e) => setFormData({ ...formData, clientName: e.target.value })}
                        helperText="إذا لم تختر عميلاً من القائمة" />

                    <TextField fullWidth label="سيريال نمبر (إن وجد)" margin="normal" value={formData.serialNumber}
                        onChange={(e) => setFormData({ ...formData, serialNumber: e.target.value })} />

                    <TextField fullWidth label="ملاحظات" margin="normal" multiline rows={2} value={formData.notes}
                        onChange={(e) => setFormData({ ...formData, notes: e.target.value })} />
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
                    <Button onClick={handleSubmit} variant="contained" color="success" disabled={submitting}>
                        {submitting ? <CircularProgress size={22} /> : 'تأكيد البيع'}
                    </Button>
                </DialogActions>
            </Dialog>

            <BarcodeScanner open={scanOpen} onClose={() => setScanOpen(false)} onDetected={onScan} />
        </Box>
    );
}