import { useEffect, useMemo, useRef, useState } from 'react';

import {
  Box, Typography, Paper, Grid, Button, TextField, MenuItem, Switch, FormControlLabel,
  Dialog, DialogTitle, DialogContent, DialogActions, Alert, CircularProgress, Chip,
  Table, TableHead, TableRow, TableCell, TableBody, TablePagination, IconButton,
  InputAdornment, Tooltip, Autocomplete,
} from '@mui/material';

import {
  Search as SearchIcon, Refresh as RefreshIcon, SwapHoriz, Add, Difference, FactCheck,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';
import ImageThumbnail from '../components/ImageThumbnail';
import InlineError from '../components/InlineError';
import { currencySymbol, priced } from '../services/money';

interface WarehouseQty {
  warehouseId: number;
  warehouseName: string;
  quantity: number;
}

interface StockLine {
  productId: number;
  code?: string | null;
  name: string;
  unit?: string | null;
  category?: string | null;
  hasImage?: boolean;
  total: number;
  minStockAlert?: number | null;
  isLowStock: boolean;
  costPrice: number;
  sellPrice: number;
  // التكلفةُ على البطاقةِ بعملةِ المادةِ، فلا يُجمعُ رقمُها مع الليرةِ في خانةٍ.
  priceCurrency?: string | null;
  allocated: number;
  hasDrift: boolean;
  stocks: WarehouseQty[];
}

interface BoardWarehouse {
  id: number;
  code: string;
  name: string;
  isMain: boolean;
  isActive: boolean;
  totalUnits: number;
  stockValue: number;
  productCount: number;
}

interface DriftLine {
  productId: number;
  productName: string;
  cardQuantity: number;
  allocated: number;
  ledgerNet: number;
  stockGap: number;
  ledgerGap: number;
}

interface ReconcileReport {
  scanned: number;
  drifted: number;
  repaired: number;
  applied: boolean;
  capReached: boolean;
  sample: DriftLine[];
  message?: string | null;
}

export default function StockBoard() {
  const ask = useConfirm();
  const { isAdmin, hasPermission } = useAuth();
  // الحركةُ اليدويةُ بابٌ وحدهُ («stock.adjust»): من يقرأُ الحركاتِ لا يديرُ أرصدةَ الرفوفِ.
  const canMove = isAdmin || hasPermission('stock.adjust');
  const canTransfer = isAdmin || hasPermission('stock.transfer');
  // الميزانُ بابٌ برمزِهِ لا بالعضويةِ: /api/stock/reconcile محكومٌ بـ «stock.reconcile»،
  // فبوّابةُ isAdmin وحدها تُظهرُ زراً يردُّ الخادمُ على صاحبِهِ ٤٠٣، والعكسُ يُخفي قراءةً
  // يملِكُها موظفٌ. الرمزُ لا في قالبِ دورٍ اليومَ (المحاسبُ مُستثًى عمداً)، فلا اتساعَ.
  const canReconcile = isAdmin || hasPermission('stock.reconcile');

  const [lines, setLines] = useState<StockLine[]>([]);
  const [warehouses, setWarehouses] = useState<BoardWarehouse[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [rowsPerPage, setRowsPerPage] = useState(25);
  const [search, setSearch] = useState('');
  const [warehouseId, setWarehouseId] = useState('');
  const [lowOnly, setLowOnly] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');

  const [moveOpen, setMoveOpen] = useState(false);
  const [transferOpen, setTransferOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [moveForm, setMoveForm] = useState({ productId: '', warehouseId: '', direction: 'In', quantity: '', unitCost: '', notes: '' });
  const [transferForm, setTransferForm] = useState({ fromWarehouseId: '', toWarehouseId: '', productId: '', quantity: '', notes: '' });
  const [moveSeed, setMoveSeed] = useState<StockLine | null>(null);
  const [transferSeed, setTransferSeed] = useState<StockLine | null>(null);

  const [report, setReport] = useState<ReconcileReport | null>(null);
  const [checking, setChecking] = useState(false);

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/stock', {
        params: {
          page: page + 1, pageSize: rowsPerPage,
          search: search || undefined,
          warehouseId: warehouseId ? Number(warehouseId) : undefined,
          lowOnly: lowOnly || undefined,
        },
      });
      const data = res.data?.data ?? {};
      setLines(Array.isArray(data.data) ? data.data : []);
      setTotal(data.total ?? 0);
      setWarehouses(Array.isArray(data.warehouses) ? data.warehouses : []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الأرصدة');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, [page, rowsPerPage, search, warehouseId, lowOnly]);

  useEffect(() => {
    if (!success) return;
    const t = setTimeout(() => setSuccess(''), 4000);
    return () => clearTimeout(t);
  }, [success]);

  // الأعمدة من المستودعات الظاهرة لا من كل مستودع: فلترٌ على رفٍّ واحد
  // يترك خمسة أعمدة فارغة تشتت القارئ عن العمود الذي يسأله.
  const columns = useMemo(() => {
    if (warehouseId) return warehouses;
    const seen = new Map<number, BoardWarehouse>();
    warehouses.forEach((w) => seen.set(w.id, w));
    lines.forEach((l) => l.stocks.forEach((s) => {
      if (!seen.has(s.warehouseId)) {
        seen.set(s.warehouseId, {
          id: s.warehouseId, code: '', name: s.warehouseName,
          isMain: false, isActive: true, totalUnits: 0, stockValue: 0, productCount: 0,
        });
      }
    }));
    return [...seen.values()].sort((a, b) => a.id - b.id);
  }, [warehouses, lines, warehouseId]);

  const openMove = (line?: StockLine) => {
    setMoveSeed(line ?? null);
    setMoveForm({
      productId: line ? String(line.productId) : '',
      warehouseId: warehouseId || String(warehouses[0]?.id ?? ''),
      direction: 'In', quantity: '', unitCost: line ? String(line.costPrice) : '', notes: '',
    });
    setMoveOpen(true);
  };

  const openTransfer = (line?: StockLine) => {
    const from = warehouseId || String(warehouses[0]?.id ?? '');
    const to = warehouses.find((w) => w.id !== Number(from))?.id ?? '';
    setTransferSeed(line ?? null);
    setTransferForm({
      fromWarehouseId: from, toWarehouseId: String(to),
      productId: line ? String(line.productId) : '', quantity: '', notes: '',
    });
    setTransferOpen(true);
  };

  const submitMove = async () => {
    if (!moveForm.productId || !Number(moveForm.quantity)) {
      setError('حدِّد المادة واكتب كمية أكبر من صفر');
      return;
    }
    setBusy(true);
    try {
      await api.post('/stock/movement', {
        productId: Number(moveForm.productId),
        warehouseId: moveForm.warehouseId ? Number(moveForm.warehouseId) : null,
        direction: moveForm.direction,
        quantity: Number(moveForm.quantity),
        unitCost: Number(moveForm.unitCost) || null,
        notes: moveForm.notes || null,
      });
      setSuccess('سُجِّلت الحركة في السجل وحُدِّثت البطاقة معها');
      setMoveOpen(false);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت الحركة');
    } finally {
      setBusy(false);
    }
  };

  const submitTransfer = async () => {
    if (!transferForm.fromWarehouseId || !transferForm.toWarehouseId) {
      setError('اختر المستودعين');
      return;
    }
    if (transferForm.fromWarehouseId === transferForm.toWarehouseId) {
      setError('لا تحويل إلى المستودع نفسه');
      return;
    }
    if (!transferForm.productId || !Number(transferForm.quantity)) {
      setError('حدِّد المادة والكمية');
      return;
    }
    setBusy(true);
    try {
      await api.post('/stock/transfer', {
        fromWarehouseId: Number(transferForm.fromWarehouseId),
        toWarehouseId: Number(transferForm.toWarehouseId),
        items: [{ productId: Number(transferForm.productId), quantity: Number(transferForm.quantity) }],
        notes: transferForm.notes || null,
      });
      setSuccess('تم التحويل — حركتان متقابلتان، والبطاقة لم تتغيّر');
      setTransferOpen(false);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحويل');
    } finally {
      setBusy(false);
    }
  };

  const reconcile = async (apply: boolean) => {
    if (apply && !(await ask('الترميم يكتب حركاتٍ تُساوي الرفوف مع البطاقة. تابع؟', { danger: true }))) return;
    setChecking(true);
    setError('');
    try {
      const res = await api.post('/stock/reconcile', null, { params: { apply, take: 2000 } });
      const data = (res.data?.data ?? {}) as ReconcileReport;
      setReport(data);
      if (apply) {
        setSuccess(data.repaired > 0 ? `تم ترميم ${data.repaired} مادة` : 'لا انحراف ليُرمَّم');
        load();
      }
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الفحص');
    } finally {
      setChecking(false);
    }
  };

  const drifted = lines.filter((l) => l.hasDrift).length;
  // عملةُ التكلفةِ تُقرأُ من بطاقةِ المادةِ لا من افتراضِ الشاشةِ.
  const moveCurrency = lines.find((l) => l.productId === Number(moveForm.productId))?.priceCurrency;

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" fontWeight={700}>أرصدة المستودعات</Typography>
          <Typography variant="body2" color="text.secondary">
            البطاقة = مجموع الرفوف = صافي السجل. الفرق يعني مساراً كتب الكمية خارج السجل.
          </Typography>
        </Box>
        <Box display="flex" gap={1} flexWrap="wrap">
          <IconButton onClick={load}><RefreshIcon /></IconButton>
          {canReconcile && (
            <Button variant="outlined" startIcon={checking ? <CircularProgress size={18} /> : <FactCheck />}
              onClick={() => reconcile(false)} disabled={checking}>فحص الميزان</Button>
          )}
          {canTransfer && (
            <Button variant="outlined" startIcon={<SwapHoriz />} onClick={() => openTransfer()}>تحويل بين مستودعين</Button>
          )}
          {canMove && (
            <Button variant="contained" startIcon={<Add />} onClick={() => openMove()}>حركة يدوية</Button>
          )}
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      {report && (
        <Alert
          severity={report.drifted === 0 ? 'success' : report.applied ? 'success' : 'warning'}
          sx={{ mb: 2 }} onClose={() => setReport(null)}
        >
          <Typography variant="body2" fontWeight={700}>
            {report.applied
              ? `فُحص ${report.scanned} مادة، الانحراف ${report.drifted}، رُمِّم ${report.repaired}`
              : `فُحص ${report.scanned} مادة — انحراف ${report.drifted} (لم يُلمس شيء: الفحص قراءة فقط)`}
          </Typography>
          {report.capReached && (
            <Typography variant="caption" display="block">
              الفحص توقّف عند السقف: قد وراءه انحرافٌ لم يُرَ.
            </Typography>
          )}
          {report.sample?.length > 0 && (
            <Table size="small" sx={{ mt: 1, bgcolor: 'background.paper' }}>
              <TableHead>
                <TableRow>
                  <TableCell>المادة</TableCell>
                  <TableCell align="right">البطاقة</TableCell>
                  <TableCell align="right">الرفوف</TableCell>
                  <TableCell align="right">صافي السجل</TableCell>
                  <TableCell align="right">فرق الرف</TableCell>
                  <TableCell align="right">فرق السجل</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {report.sample.slice(0, 15).map((d) => (
                  <TableRow key={d.productId}>
                    <TableCell>{d.productName}</TableCell>
                    <TableCell align="right">{d.cardQuantity}</TableCell>
                    <TableCell align="right">{d.allocated}</TableCell>
                    <TableCell align="right">{d.ledgerNet}</TableCell>
                    <TableCell align="right" sx={{ color: 'error.main' }}>{d.stockGap}</TableCell>
                    <TableCell align="right" sx={{ color: 'error.main' }}>{d.ledgerGap}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
          {report.message && <Typography variant="caption" display="block" mt={0.5}>{report.message}</Typography>}
          {!report.applied && report.drifted > 0 && canReconcile && (
            <Button size="small" variant="contained" sx={{ mt: 1 }} onClick={() => reconcile(true)} disabled={checking}>
              ترميم الآن
            </Button>
          )}
        </Alert>
      )}

      <Paper sx={{ p: 2, mb: 2, borderRadius: 3 }}>
        <Grid container spacing={2} alignItems="center">
          <Grid item xs={12} md={5}>
            <TextField
              fullWidth placeholder="بحث بالاسم أو الرمز أو الباركود..."
              value={search} onChange={(e) => { setSearch(e.target.value); setPage(0); }}
              InputProps={{ startAdornment: <InputAdornment position="start"><SearchIcon /></InputAdornment> }}
            />
          </Grid>
          <Grid item xs={12} md={3}>
            <TextField fullWidth select label="المستودع" value={warehouseId}
              onChange={(e) => { setWarehouseId(e.target.value); setPage(0); }}>
              <MenuItem value="">كل المستودعات</MenuItem>
              {warehouses.map((w) => (
                <MenuItem key={w.id} value={String(w.id)}>{w.name}{w.isMain ? ' (رئيسي)' : ''}</MenuItem>
              ))}
            </TextField>
          </Grid>
          <Grid item xs={12} md={4}>
            <Box display="flex" alignItems="center" gap={2} flexWrap="wrap">
              <FormControlLabel
                control={<Switch checked={lowOnly} onChange={(e) => { setLowOnly(e.target.checked); setPage(0); }} />}
                label="المنخفض فقط"
              />
              <Chip icon={<Difference />} color={drifted > 0 ? 'error' : 'default'}
                label={`منحرف: ${drifted}`} />
              {drifted > 0 && (
                <Typography variant="caption" color="error">
                  الرقمان لا يتساويان — افحص الميزان واعرف المسار قبل أن ترمّم.
                </Typography>
              )}
            </Box>
          </Grid>
        </Grid>
      </Paper>

      <StockTable loading={loading} lines={lines} columns={columns}
        onMove={canMove ? openMove : undefined}
        onTransfer={canTransfer ? openTransfer : undefined}
      />

      <TablePagination
        component="div" count={total} page={page} rowsPerPage={rowsPerPage}
        onPageChange={(_, p) => setPage(p)}
        onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value)); setPage(0); }}
        labelRowsPerPage="صفوف:"
      />

      <Dialog open={moveOpen} onClose={() => setMoveOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>حركة يدوية على رفّ</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12}>
              <ProductPicker value={moveForm.productId} seed={moveSeed} onChange={(v) => setMoveForm({ ...moveForm, productId: v })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth select label="المستودع" value={moveForm.warehouseId}
                onChange={(e) => setMoveForm({ ...moveForm, warehouseId: e.target.value })}>
                {warehouses.map((w) => <MenuItem key={w.id} value={String(w.id)}>{w.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} sm={3}>
              <TextField fullWidth select label="الاتجاه" value={moveForm.direction}
                onChange={(e) => setMoveForm({ ...moveForm, direction: e.target.value })}>
                <MenuItem value="In">وارد</MenuItem>
                <MenuItem value="Out">صادر</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={6} sm={3}>
              <TextField fullWidth type="number" label="الكمية *" value={moveForm.quantity}
                onChange={(e) => setMoveForm({ ...moveForm, quantity: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth type="number" label="تكلفة الوحدة" value={moveForm.unitCost}
                onChange={(e) => setMoveForm({ ...moveForm, unitCost: e.target.value })}
                InputProps={{
                  endAdornment: moveCurrency ? (
                    <InputAdornment position="end">{currencySymbol(moveCurrency)}</InputAdornment>
                  ) : undefined
                }} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="السبب — يُقرأ في سجل الحركة" value={moveForm.notes} multiline rows={2}
                placeholder="جرّة تالفة، عهدة موزع، هدية..."
                onChange={(e) => setMoveForm({ ...moveForm, notes: e.target.value })} />
            </Grid>
            {moveForm.direction === 'Out' && (
              <Grid item xs={12}>
                <Alert severity="info">
                  الصادر محجوبٌ بالمتوفر في الرفّ المُسمّى وحده: لا يخرج من سجلٍّ ما ليس على رفّه.
                </Alert>
              </Grid>
            )}
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setMoveOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitMove} disabled={busy}>
            {busy ? <CircularProgress size={22} /> : 'ترحيل الحركة'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={transferOpen} onClose={() => setTransferOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>تحويل بين مستودعين</DialogTitle>
        <DialogContent>
          <InlineError message={error} onClear={() => setError('')} />
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth select label="من مستودع" value={transferForm.fromWarehouseId}
                onChange={(e) => setTransferForm({ ...transferForm, fromWarehouseId: e.target.value })}>
                {warehouses.map((w) => <MenuItem key={w.id} value={String(w.id)}>{w.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth select label="إلى مستودع" value={transferForm.toWarehouseId}
                onChange={(e) => setTransferForm({ ...transferForm, toWarehouseId: e.target.value })}>
                {warehouses.map((w) => <MenuItem key={w.id} value={String(w.id)}>{w.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <ProductPicker value={transferForm.productId} seed={transferSeed}
                onChange={(v) => setTransferForm({ ...transferForm, productId: v })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth type="number" label="الكمية *" value={transferForm.quantity}
                onChange={(e) => setTransferForm({ ...transferForm, quantity: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={transferForm.notes}
                onChange={(e) => setTransferForm({ ...transferForm, notes: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <Alert severity="info">
                التحويل تذكرةٌ بحركتين: يتراجع عنه من «سجل الحركة → تذاكر التحويل» بقرارٍ واحد،
                ويزداد عددُ الوحدات في الوجهة بقدر ما نقص من المنبع.
              </Alert>
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setTransferOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitTransfer} disabled={busy}>
            {busy ? <CircularProgress size={22} /> : 'تحويل'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}

/** البحث عند الخادم، فلا نُعيد تصفية نتائجه على الحرف المكتوب. */
const keepServerHits = (opts: StockLine[]) => opts;
/** getOptionLabel تُستدعى بقيمةٍ فارغة عند التصفير، ويجب أن تثبت هويتها: لو أُنشئت
 *  مع كل رسمٍ أعادت MUI كتابةَ اسم المادة المحدَّدة فوق ما يكتبه المستخدم في المربّع. */
const productOptionLabel = (o: StockLine | null) =>
  (o && o.productId ? `${o.name}${o.code ? ` (${o.code})` : ''}` : '');

/** المواد تُختار بالاسم: قائمةٌ من مئات لا تُقرأ، ومن يبحث عن «راوتر» لا يذكر رقمه. */
function ProductPicker({ value, onChange, seed }: {
  value: string;
  onChange: (v: string) => void;
  seed?: StockLine | null;
}) {
  // البذرة = السطر الذي فُتح الحوار منه. الخيارات أول ثلاثين مادة، فسطرٌ في
  // الصفحة الثانية ليس فيها: يظهر الحقل فارغاً مع أن المادة محدَّدة، فتُرحَّل
  // الحركة على مادة يظنّ المستخدم أنها سطرَه وهي غيرها. اسمُها يُلبَس بحثاً
  // أوليّاً لا نصّاً مفروضاً على المربّع، حتى يبقى ما يكتبه هو ما يُرى.
  const seeded = seed && String(seed.productId) === value ? seed : null;
  const [query, setQuery] = useState(() => (seeded ? seeded.name : ''));
  const [options, setOptions] = useState<StockLine[]>([]);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    const t = setTimeout(async () => {
      try {
        const res = await api.get('/stock', { params: { page: 1, pageSize: 30, search: query || undefined } });
        const data = res.data?.data ?? {};
        if (!cancelled) { setOptions(Array.isArray(data.data) ? data.data : []); noteRead('المخزون'); }
      } catch (err) {
        if (!cancelled) { noteUnread('المخزون', err); setOptions([]); }
      } finally {
        if (!cancelled) setLoading(false);
      }
    }, 250);
    return () => { cancelled = true; clearTimeout(t); };
  }, [query]);

  // الهوية ميزانٌ عند MUI: كلُّ رحلةِ بحثٍ تولد نسخةً جديدة من المادة نفسها،
  // فلو مرّت لعدَّها MUI تغييرَ اختيارٍ وكتب اسمَ المحدَّد فوق ما يكتبه المستخدم.
  const found = options.find((o) => String(o.productId) === value) ?? seeded ?? null;
  const pickedRef = useRef<StockLine | null>(null);
  if ((found?.productId ?? 0) !== (pickedRef.current?.productId ?? 0)) pickedRef.current = found;
  const chosen = pickedRef.current;

  const list = seeded && !options.some((o) => o.productId === seeded.productId)
    ? [seeded, ...options]
    : options;

  return (
    <Autocomplete
      options={list}
      getOptionLabel={productOptionLabel}
      // التصفية عند الخادم لا هنا: إن صفّت MUI النتائجَ ثانيةً بما كُتب، فرغت
      // القائمة لحظةَ كل حرف ثم امتلأت، وأغلقت تلك اللحظةَ المنسدلةَ فأرجعت
      // النصَّ المكتوب إلى اسم المادة المحدَّدة — أي لا يُكتب ما يراه المستخدم.
      filterOptions={keepServerHits}
      value={chosen}
      onInputChange={(_, v, reason) => {
        // نصٌّ تعرضه MUI نفسها، ونحن لا نمسكه: لو أمسكناه صار ما نكتبه وما يُرى
        // حالتين تختلفان عند كل اختيار. اختيارُ مادة يكتب «اسم (رمز)» أيضاً،
        // وهو عرضٌ لا سؤال بحث: فلو استُعمل مفتاحاً للرحلة التالية صارت
        // القائمة فارغة بعد كل اختيار.
        if (reason === 'input' || v === '') setQuery(v);
      }}
      onChange={(_, o) => onChange(o ? String(o.productId) : '')}
      isOptionEqualToValue={(o, v) => o.productId === v?.productId}
      loading={loading}
      noOptionsText={loading ? 'جارٍ البحث...' : 'لا مادة بهذا الاسم'}
      renderOption={(props, o) => (
        <li {...props} key={o.productId}>
          <Box display="flex" alignItems="center" gap={1} width="100%">
            <ImageThumbnail id={o.productId} hasImage={o.hasImage} size={26} />
            <Box flexGrow={1}>
              <Typography variant="body2">{o.name}</Typography>
              <Typography variant="caption" color="text.secondary">
                {o.code || '—'} · الرصيد {o.total} {o.unit || ''}
              </Typography>
            </Box>
          </Box>
        </li>
      )}
      renderInput={(params) => (
        <TextField {...params} label="المادة *"
          InputProps={{ ...params.InputProps, endAdornment: <>{params.InputProps.endAdornment}{loading && <CircularProgress size={16} />}</> }} />
      )}
    />
  );
}

function StockTable({ loading, lines, columns, onMove, onTransfer }: {
  loading: boolean;
  lines: StockLine[];
  columns: BoardWarehouse[];
  onMove?: (l: StockLine) => void;
  onTransfer?: (l: StockLine) => void;
}) {
  const colCount = 5 + columns.length + ((onMove || onTransfer) ? 1 : 0);

  return (
    <Paper sx={{ borderRadius: 3, overflowX: 'auto' }}>
      <Table size="small" sx={{ minWidth: 700 }}>
        <TableHead>
          <TableRow>
            <TableCell width={44} />
            <TableCell>المادة</TableCell>
            <TableCell align="right">البطاقة</TableCell>
            {columns.map((w) => (
              <TableCell key={w.id} align="right">
                <Tooltip title={w.isMain ? 'المستودع الرئيسي' : w.code || ''}>
                  <Box>{w.name}</Box>
                </Tooltip>
              </TableCell>
            ))}
            <TableCell align="right">مجموع الرفوف</TableCell>
            <TableCell align="right">القيمة</TableCell>
            {(onMove || onTransfer) && <TableCell width={110}>إجراءات</TableCell>}
          </TableRow>
        </TableHead>
        <TableBody>
          {loading ? (
            <TableRow><TableCell colSpan={colCount} align="center"><CircularProgress size={26} /></TableCell></TableRow>
          ) : lines.length === 0 ? (
            <TableRow><TableCell colSpan={colCount} align="center">لا مواد مطابقة</TableCell></TableRow>
          ) : lines.map((l) => {
            const byId = new Map(l.stocks.map((s) => [s.warehouseId, s.quantity]));
            return (
              <TableRow key={l.productId} hover>
                <TableCell><ImageThumbnail id={l.productId} hasImage={l.hasImage} size={32} /></TableCell>
                <TableCell>
                  <Box display="flex" alignItems="center" gap={1}>
                    <Box>
                      <Typography variant="body2" fontWeight={600} noWrap title={l.name}>{l.name}</Typography>
                      <Typography variant="caption" color="text.secondary">
                        {l.code || '—'}{l.category ? ` · ${l.category}` : ''}
                      </Typography>
                    </Box>
                    {l.isLowStock && <Chip size="small" color="error" label="منخفض" />}
                    {l.hasDrift && (
                      <Tooltip title={`البطاقة ${l.total} مقابل الرفوف ${l.allocated}`}>
                        <Chip size="small" color="warning" icon={<Difference />} label="انحراف" />
                      </Tooltip>
                    )}
                  </Box>
                </TableCell>
                <TableCell align="right">
                  <Typography fontWeight={700} color={l.isLowStock ? 'error.main' : 'text.primary'}>
                    {l.total}
                  </Typography>
                </TableCell>
                {columns.map((w) => {
                  const q = byId.get(w.id) ?? 0;
                  return (
                    <TableCell key={w.id} align="right">
                      <Typography variant="body2"
                        fontWeight={q > 0 ? 600 : 400}
                        sx={{ color: q === 0 ? 'text.disabled' : 'text.primary' }}>
                        {q.toLocaleString()}
                      </Typography>
                    </TableCell>
                  );
                })}
                <TableCell align="right" sx={{ color: l.hasDrift ? 'error.main' : 'text.secondary' }}>{l.allocated}</TableCell>
                <TableCell align="right">{priced(l.total * Number(l.costPrice), l.priceCurrency)}</TableCell>
                {(onMove || onTransfer) && (
                  <TableCell>
                    {onMove && (
                      <Tooltip title="حركة يدوية وارد/صادر">
                        <IconButton size="small" onClick={() => onMove(l)}><Add fontSize="small" /></IconButton>
                      </Tooltip>
                    )}
                    {onTransfer && (
                      <Tooltip title="تحويل إلى مستودع آخر">
                        <IconButton size="small" onClick={() => onTransfer(l)}><SwapHoriz fontSize="small" /></IconButton>
                      </Tooltip>
                    )}
                  </TableCell>
                )}
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </Paper>
  );
}
