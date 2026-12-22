import { useCallback, useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Grid, Button, TextField, MenuItem, Alert, Snackbar,
  CircularProgress, Chip, IconButton, Table, TableHead, TableRow, TableCell,
  TableBody, TablePagination, Tooltip, Dialog, DialogTitle, DialogContent,
  DialogActions, FormControlLabel, Checkbox, Tabs, Tab, LinearProgress,
} from '@mui/material';
import {
  Refresh as RefreshIcon, AccountBalance as BankIcon, Undo as UndoIcon,
  Savings as SaveIcon, Send as RequestIcon, CheckCircleOutline as ApproveIcon,
  Close as RejectIcon, AddCard as AdvanceIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { boxCurrency, currencyLabel, currencySymbol, priced } from '../services/money';

interface BoxRow {
  id: number;
  code: string;
  name: string;
  balance: number;
  currency?: string | null;
  branchId?: number | null;
  branchName?: string | null;
  custodianUserId?: number | null;
  custodianName?: string | null;
  kind: 'Custodian' | 'Branch';
  settled?: number | null;
  settlable: boolean;
  settlableReason?: string | null;
  hasPending?: boolean;
}

interface Options {
  mainBox?: { id: number; code: string; name: string; balance: number; currency?: string | null } | null;
  boxes: BoxRow[];
  branches: Array<{ id: number; name: string; code?: string }>;
  canSettle: boolean;
  pendingCount?: number;
  reason?: string | null;
}

interface Row {
  id: number;
  number: string;
  kind: string;
  branchId?: number | null;
  branchName?: string | null;
  custodianUserId?: number | null;
  custodianName?: string | null;
  fromCashBoxName?: string | null;
  toCashBoxName?: string | null;
  amount: number;
  currency?: string | null;
  balanceBefore?: number;
  balanceAfter?: number;
  countedAmount?: number | null;
  shortageAmount?: number;
  surplusAmount?: number;
  approvedByUserId?: number | null;
  approvedByName?: string | null;
  approvedAt?: string | null;
  status: string;
  date: string;
  method?: string | null;
  notes?: string | null;
  createdByName?: string | null;
  undoneAt?: string | null;
  undoneBy?: string | null;
}

interface Statement {
  branch?: string | null;
  branchId: number;
  period?: { from?: string | null; to?: string | null };
  boxes: Array<{
    id: number; code: string; name: string; isMain: boolean; currency?: string | null;
    custodianUserId?: number | null; custodianName?: string | null;
    balance: number; collected: number; paidOut: number; settled?: number | null;
  }>;
  // لا يجمعُ الخادمُ الليرةَ مع الدولار في رقم، فالواجهةُ لا تخترعه من نفسه:
  // كلُّ عملةٍ مفتاحٌ في الخانة، والشريحةُ تُعرَض وحدها.
  totals: { inBoxes: Record<string, number>; settled: Record<string, number>; reverted: Record<string, number> };
  settlements: Row[];
}

const KIND_LABEL: Record<string, string> = { Custodian: 'عهدة موظف', Branch: 'مركز' };
const METHOD_LABEL: Record<string, string> = { Cash: 'نقداً', Bank: 'قباض/بنك', Wire: 'حوالة' };
const STATUS_LABEL: Record<string, string> = {
  Pending: 'بانتظار الاعتماد', Settled: 'مصفّاة', Rejected: 'مرفوضة', Reverted: 'متراجع عنها',
};
const STATUS_COLOR: Record<string, 'warning' | 'success' | 'error' | 'default'> = {
  Pending: 'warning', Settled: 'success', Rejected: 'error', Reverted: 'default',
};

/** تفريغُ خرائط العملات من الخادم: الصفرُ لا شريحةَ له، والخريطة الفارغة ليرةٌ صفرية. */
function currencyParts(totals: Record<string, number> | undefined): Array<[string, number]> {
  const entries = Object.entries(totals || {})
    .map(([c, v]) => [c.toUpperCase(), Number(v || 0)] as [string, number])
    .filter(([, v]) => v !== 0);
  return entries.length > 0 ? entries : [['SYP', 0]];
}

/** شريحةٌ لكل عملة: لا يجمعُ رقمٌ واحدٌ ليرةً ودولاراً، والعملةُ تُسمّى حين تختلط. */
function groupChips(
  label: string,
  parts: Array<[string, number]>,
  color: 'primary' | 'warning' | 'success' | 'info' | 'default',
  variant?: 'outlined',
) {
  const mixed = parts.length > 1;
  return parts.map(([cur, sum]) => (
    <Chip key={cur} color={color} variant={variant}
      label={`${label}${mixed ? ` بـ${currencyLabel(cur)}` : ''}: ${priced(sum, cur)}`} />
  ));
}

/**
 * شاشةُ التصفية: المالُ في صناديق المراكز وعهدِ الموظفين نقدٌ للشركة في جيوبٍ أخرى،
 * والتصفيةُ تنقله إلى الصندوق الرئيسي مع سندٍ يُراجع. الأرقامُ كلها من الـ API — لا
 * تجمعُ الشاشة نصفاً وتسمّيه رصيداً.
 */
export default function Settlements() {
  const { isAdmin, hasPermission } = useAuth();
  // التصفيةُ عهدٌ لا إدارة: حاملُ الصندوق يردّ ما في يده (cashboxes.settle)، ومن
  // يدير الصناديق يصفّي أيضاً. والتراجعُ قرارٌ إشرافيٌّ لا يمرّ من هذه الصلاحية.
  const canSettle = isAdmin || hasPermission('cashboxes.settle') || hasPermission('cashboxes.manage');
  const canUndo = isAdmin || hasPermission('cashboxes.manage');
  const canApprove = isAdmin || hasPermission('cashboxes.manage');

  const [tab, setTab] = useState(0);
  const [options, setOptions] = useState<Options | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [rowsPerPage, setRowsPerPage] = useState(25);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [filters, setFilters] = useState({ branchId: '', status: '', from: '', to: '' });

  const [settleOpen, setSettleOpen] = useState(false);
  const [settleForm, setSettleForm] = useState({
    fromCashBoxId: '', full: true, amount: '', method: 'Cash', notes: '',
  });
  const [undoRow, setUndoRow] = useState<Row | null>(null);
  const [undoReason, setUndoReason] = useState('');

  const [requestOpen, setRequestOpen] = useState(false);
  const [requestForm, setRequestForm] = useState({ cashBoxId: '', amount: '', notes: '' });
  const [approveRow, setApproveRow] = useState<Row | null>(null);
  const [approveForm, setApproveForm] = useState({ countedAmount: '', method: 'Cash', notes: '' });
  const [rejectRow, setRejectRow] = useState<Row | null>(null);
  const [rejectReason, setRejectReason] = useState('');
  const [advanceOpen, setAdvanceOpen] = useState(false);
  const [advanceForm, setAdvanceForm] = useState({ cashBoxId: '', amount: '', notes: '' });

  const [stmtBranch, setStmtBranch] = useState('');
  const [stmt, setStmt] = useState<Statement | null>(null);
  const [stmtLoading, setStmtLoading] = useState(false);

  useEffect(() => {
    if (!success) return;
    const t = setTimeout(() => setSuccess(''), 5000);
    return () => clearTimeout(t);
  }, [success]);

  const loadOptions = useCallback(async () => {
    try {
      const res = await api.get('/settlements/options');
      const data = res.data?.data ?? null;
      if (data) {
        setOptions(data);
        // كشفُ المركز يحتاج مركزاً مختاراً، والقائمةُ مرشَّحةٌ بنطاق الحاسب نفسه: أولُها
        // هو مركزُ الموظّف المُقيَّد، فلا شاشةٌ فارغة عند أول دخول.
        setStmtBranch((cur) => (cur || (data.branches?.[0]?.id ? String(data.branches[0].id) : '')));
      }
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل صناديق التصفية');
    }
  }, []);

  const loadRows = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get('/settlements', {
        params: {
          page: page + 1, pageSize: rowsPerPage,
          branchId: filters.branchId ? Number(filters.branchId) : undefined,
          status: filters.status || undefined,
          from: filters.from || undefined,
          to: filters.to || undefined,
        },
      });
      const data = res.data?.data ?? {};
      setRows(Array.isArray(data.items) ? data.items : []);
      setTotal(data.total ?? 0);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل سندات التصفية');
    } finally {
      setLoading(false);
    }
  }, [page, rowsPerPage, filters]);

  useEffect(() => { loadOptions(); }, [loadOptions]);
  useEffect(() => { loadRows(); }, [loadRows]);

  useEffect(() => {
    if (tab !== 1 || !stmtBranch) { setStmt(null); return; }
    (async () => {
      setStmtLoading(true);
      try {
        const res = await api.get(`/settlements/statement/${Number(stmtBranch)}`);
        setStmt(res.data?.data ?? null);
      } catch (e: any) {
        setError(e.response?.data?.message || 'فشل تحميل كشف المركز');
        setStmt(null);
      } finally {
        setStmtLoading(false);
      }
    })();
  }, [tab, stmtBranch]);

  const selectedBox = options?.boxes.find((b) => String(b.id) === String(settleForm.fromCashBoxId));
  const mainCurrency = options?.mainBox ? boxCurrency(options.mainBox) : null;
  // التصفيةُ تحويلٌ نقديٌّ بين الصندوقين، والعملتان لا تلتقيان: الشاشةُ تُعلن الرفض
  // قبل الإرسال بدل أن تترك المحاسبَ يضغط «تصفية» على صندوقٍ دولارٍ في جيبٍ ليرِيّ.
  const currencyClash = !!selectedBox && !!mainCurrency && boxCurrency(selectedBox) !== mainCurrency;
  const previewAmount = settleForm.full
    ? Number(selectedBox?.balance ?? 0)
    : Number(settleForm.amount || 0);
  const branchBoxes = (options?.boxes ?? []).filter((b) => b.kind === 'Branch');
  const custodyBoxes = (options?.boxes ?? []).filter((b) => b.kind === 'Custodian');
  const requestBox = options?.boxes.find((b) => String(b.id) === String(requestForm.cashBoxId));
  const requestCurrencyClash = !!requestBox && !!mainCurrency && boxCurrency(requestBox) !== mainCurrency;
  const requestBook = Number(requestBox?.balance ?? 0);
  const requestAmountRaw = String(requestForm.amount ?? '');
  const requestAmount = Number(requestAmountRaw || 0);
  const requestKeeps = Math.max(Math.round((requestBook - requestAmount) * 100) / 100, 0);
  const requestAmountBad = requestAmountRaw !== '' &&
    (Number.isNaN(requestAmount) || requestAmount <= 0 || requestAmount > requestBook);
  const advanceBox = options?.boxes.find((b) => String(b.id) === String(advanceForm.cashBoxId));
  const approveBook = Number(approveRow?.balanceBefore ?? 0);
  // سندُ التفريغ الجزئيِّ يحملُ المطلوبَ في amount وهو معلّقٌ، والمُخرَجُ هو المطلوبُ لا
  // الكتابيُّ كلُّهُ: العجزُ والزيادةُ يُقاسانِ عليهِ حتى لا يُحمَلَ الباقي في العهدةِ فرقاً.
  const approveRequested = Number(approveRow?.amount ?? 0);
  const approveOut = approveRequested > 0 ? Math.min(approveRequested, approveBook) : approveBook;
  const approveCounted = Number(approveForm.countedAmount || 0);
  const approveShortage = approveOut > approveCounted ? approveOut - approveCounted : 0;
  const approveSurplus = approveCounted > approveOut ? approveCounted - approveOut : 0;

  const openApprove = (r: Row) => {
    setApproveRow(r);
    const requested = Number(r.amount ?? 0);
    const book = Number(r.balanceBefore ?? 0);
    setApproveForm({
      countedAmount: String(requested > 0 ? Math.min(requested, book) : book),
      method: 'Cash',
      notes: '',
    });
  };

  const submitSettle = async () => {
    if (!selectedBox) return;
    try {
      const res = await api.post('/settlements', {
        fromCashBoxId: selectedBox.id,
        full: settleForm.full,
        amount: settleForm.full ? 0 : Number(settleForm.amount || 0),
        kind: selectedBox.kind,
        branchId: selectedBox.branchId ?? null,
        custodianUserId: selectedBox.custodianUserId ?? null,
        method: settleForm.method,
        notes: settleForm.notes || null,
      });
      setSuccess(res.data?.message || 'تمت التصفية');
      setSettleOpen(false);
      setSettleForm({ fromCashBoxId: '', full: true, amount: '', method: 'Cash', notes: '' });
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت التصفية');
    }
  };

  const submitUndo = async () => {
    if (!undoRow) return;
    try {
      const res = await api.post(`/settlements/${undoRow.id}/undo`, { reason: undoReason });
      setSuccess(res.data?.message || 'تم التراجع عن التصفية');
      setUndoRow(null);
      setUndoReason('');
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التراجع');
    }
  };

  const submitRequest = async () => {
    if (!requestBox || requestAmountBad) return;
    try {
      const res = await api.post('/settlements/request', {
        cashBoxId: requestBox.id,
        amount: requestAmountRaw === '' ? null : requestAmount,
        notes: requestForm.notes || null,
      });
      setSuccess(res.data?.message || 'تم إرسال طلب تفريغ العهدة');
      setRequestOpen(false);
      setRequestForm({ cashBoxId: '', amount: '', notes: '' });
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل إرسال طلب التفريغ');
    }
  };

  const submitApprove = async () => {
    if (!approveRow) return;
    try {
      const res = await api.post(`/settlements/${approveRow.id}/approve`, {
        countedAmount: Number(approveForm.countedAmount || 0),
        method: approveForm.method,
        notes: approveForm.notes || null,
      });
      setSuccess(res.data?.message || 'تم اعتماد استلام العهدة');
      setApproveRow(null);
      setApproveForm({ countedAmount: '', method: 'Cash', notes: '' });
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل اعتماد الاستلام');
    }
  };

  const submitReject = async () => {
    if (!rejectRow) return;
    try {
      const res = await api.post(`/settlements/${rejectRow.id}/reject`, { reason: rejectReason });
      setSuccess(res.data?.message || 'تم رفض طلب تفريغ العهدة');
      setRejectRow(null);
      setRejectReason('');
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل رفض الطلب');
    }
  };

  const submitAdvance = async () => {
    if (!advanceBox) return;
    try {
      const res = await api.post('/settlements/advance', {
        cashBoxId: advanceBox.id,
        amount: Number(advanceForm.amount || 0),
        notes: advanceForm.notes,
      });
      setSuccess(res.data?.message || 'سُجّلت السلفة/العهدة الإضافية');
      setAdvanceOpen(false);
      setAdvanceForm({ cashBoxId: '', amount: '', notes: '' });
      await Promise.all([loadOptions(), loadRows()]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تسجيل السلفة/العهدة الإضافية');
    }
  };

  const held = (options?.boxes ?? []).reduce<Record<string, number>>((acc, b) => {
    const cur = boxCurrency(b);
    acc[cur] = (acc[cur] || 0) + Number(b.balance || 0);
    return acc;
  }, {});

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" fontWeight={700}>تصفية العُهد</Typography>
          <Typography variant="body2" color="text.secondary">
            نقدُ المراكز وعهدُ الموظفين يُسلَّم إلى الصندوق الرئيسي بسندٍ قابل للتراجع.
          </Typography>
        </Box>
        <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
          <IconButton onClick={() => { loadOptions(); loadRows(); }}><RefreshIcon /></IconButton>
          {canApprove && (
            <Button variant="outlined" startIcon={<AdvanceIcon />}
              disabled={custodyBoxes.length === 0}
              onClick={() => {
                setAdvanceOpen(true);
                setAdvanceForm({ cashBoxId: '', amount: '', notes: '' });
              }}>
              سلفة/عهدة إضافية
            </Button>
          )}
          <Button variant="contained" startIcon={<RequestIcon />}
            disabled={!canSettle || !options?.canSettle || custodyBoxes.length === 0}
            onClick={() => {
              setRequestOpen(true);
              setRequestForm({ cashBoxId: '', amount: '', notes: '' });
            }}>
            طلب تفريغ عهدة
          </Button>
          <Button variant="outlined" startIcon={<SaveIcon />}
            disabled={!canSettle || !options?.canSettle || branchBoxes.length === 0}
            onClick={() => setSettleOpen(true)}>
            تصفية مركز
          </Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      <Snackbar open={!!success} autoHideDuration={5000} onClose={() => setSuccess('')}
        message={success} anchorOrigin={{ vertical: 'top', horizontal: 'center' }} />

      {options && !options.mainBox && (
        <Alert severity="warning" sx={{ mb: 2 }}>
          {options.reason || 'لا صندوق رئيسي نشط — حدّد صندوق الشركة الرئيسي في شاشة الصناديق قبل التصفية.'}
        </Alert>
      )}
      {options?.mainBox && (
        <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
          <Chip icon={<BankIcon />} color="primary"
            label={`الوجهة: ${options.mainBox.name} — ${currencyLabel(boxCurrency(options.mainBox))} · ${priced(options.mainBox.balance, options.mainBox.currency)}`} />
          {groupChips('في صناديق المراكز والعُهد', currencyParts(held), 'warning', 'outlined')}
          <Chip variant="outlined" label={`عدد ما يُصفّى اليوم: ${(options.boxes ?? []).filter((b) => b.settlable).length}`} />
          {(options.pendingCount ?? 0) > 0 && (
            <Chip color="warning" variant="outlined" label={`بانتظار الاعتماد: ${options.pendingCount}`} />
          )}
          {(options.boxes ?? []).filter((b) => !b.settlable).length > 0 && (
            <Chip color="error" variant="outlined"
              label={`غير قابلٍ للتصفية الآن: ${(options.boxes ?? []).filter((b) => !b.settlable).length}`} />
          )}
        </Box>
      )}
      {/* السببُ من الخادمِ لا من تخمينِ الشاشةِ: زرٌّ يُعطَّلُ بلا جملةٍ يترك الموظفَ
          يظنُّ أنَّ نظامَهُ معطوبٌ وهوَ في الحقيقةِ ينتظرُ سلفةً أو عدَّ محاسبٍ. */}
      {options?.mainBox && options.reason && (
        <Alert severity="warning" sx={{ mb: 2 }}>{options.reason}</Alert>
      )}
      {!canSettle && !canUndo && (
        <Alert severity="info" sx={{ mb: 2 }}>
          أنت هنا للقراءة: ترى سنداتِ مراكزك، والتصفيةُ والتراجعُ للمحاسبة والإدارة.
        </Alert>
      )}
      {canSettle && !canUndo && (
        <Alert severity="info" sx={{ mb: 2 }}>
          تصفيةُ عهدتك متاحةٌ هنا؛ والتراجعُ عن سندٍ بعد الترحيل قرارُ المحاسبة والإدارة.
        </Alert>
      )}

      <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
        <Tab label="سندات التصفية" />
        <Tab label="كشف المركز" />
      </Tabs>

      {tab === 0 && (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
          <Grid container spacing={1.5} sx={{ mb: 1.5 }}>
            <Grid item xs={6} md={3}>
              <TextField fullWidth select size="small" label="المركز"
                value={filters.branchId} onChange={(e) => { setFilters({ ...filters, branchId: e.target.value }); setPage(0); }}>
                <MenuItem value="">كل المراكز</MenuItem>
                {(options?.branches ?? []).map((b) => <MenuItem key={b.id} value={b.id}>{b.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} md={2}>
              <TextField fullWidth select size="small" label="الحالة"
                value={filters.status} onChange={(e) => { setFilters({ ...filters, status: e.target.value }); setPage(0); }}>
                <MenuItem value="">الكل</MenuItem>
                <MenuItem value="Pending">بانتظار الاعتماد</MenuItem>
                <MenuItem value="Settled">مصفّاة</MenuItem>
                <MenuItem value="Rejected">مرفوضة</MenuItem>
                <MenuItem value="Reverted">متراجع عنها</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={6} md={2}>
              <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                value={filters.from} onChange={(e) => { setFilters({ ...filters, from: e.target.value }); setPage(0); }} />
            </Grid>
            <Grid item xs={6} md={2}>
              <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                value={filters.to} onChange={(e) => { setFilters({ ...filters, to: e.target.value }); setPage(0); }} />
            </Grid>
            <Grid item xs={12} md={3}>
              <Button size="small" onClick={() => setFilters({ branchId: '', status: '', from: '', to: '' })}>
                مسح الفلاتر
              </Button>
            </Grid>
          </Grid>

          {loading ? <LinearProgress sx={{ borderRadius: 1 }} /> : (
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>السند</TableCell>
                  <TableCell>التاريخ</TableCell>
                  <TableCell>الصفة</TableCell>
                  <TableCell>الجهة</TableCell>
                  <TableCell>من ← إلى</TableCell>
                  <TableCell align="right">المبلغ</TableCell>
                  <TableCell>الحالة</TableCell>
                  <TableCell width={90} />
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.length === 0 ? (
                  <TableRow><TableCell colSpan={8} align="center" sx={{ py: 4 }}>
                    لا سندات في هذا النطاق — التصفيةُ تُنشأ من صندوقٍ فيه رصيد.
                  </TableCell></TableRow>
                ) : rows.map((r) => (
                  <TableRow key={r.id} hover sx={{ opacity: r.status === 'Reverted' || r.status === 'Rejected' ? 0.65 : 1 }}>
                    <TableCell>{r.number}</TableCell>
                    <TableCell>{new Date(r.date).toLocaleString('ar-EG')}</TableCell>
                    <TableCell>
                      <Chip size="small" color={r.kind === 'Custodian' ? 'warning' : 'info'}
                        label={KIND_LABEL[r.kind] || r.kind} />
                    </TableCell>
                    <TableCell>{r.kind === 'Custodian' ? (r.custodianName || '—') : (r.branchName || '—')}</TableCell>
                    <TableCell>{`${r.fromCashBoxName || '—'} ← ${r.toCashBoxName || '—'}`}</TableCell>
                    <TableCell align="right">
                      <Tooltip title={
                        `الرصيد قبل: ${priced(r.balanceBefore ?? 0, r.currency)} ← بعد: ${priced(r.balanceAfter ?? 0, r.currency)}` +
                        (r.countedAmount != null ? ` · المعدود: ${priced(r.countedAmount, r.currency)}` : '')
                      }>
                        <span>{r.status === 'Pending' && !(Number(r.amount || 0) > 0)
                          ? priced(r.balanceBefore ?? 0, r.currency)
                          : priced(r.amount, r.currency)}</span>
                      </Tooltip>
                      {r.status === 'Pending' && (
                        <Typography variant="caption" color="text.secondary" display="block">
                          {Number(r.amount || 0) > 0
                            ? `جزئيٌّ من رصيدٍ دفتريٍّ ${priced(r.balanceBefore ?? 0, r.currency)}`
                            : 'الرصيد الدفتري عند الطلب'}
                        </Typography>
                      )}
                      {r.status === 'Settled' && Number(r.balanceAfter || 0) > 0 && (
                        <Typography variant="caption" color="text.secondary" display="block">
                          بقيَ في العهدة: {priced(r.balanceAfter || 0, r.currency)}
                        </Typography>
                      )}
                      {Number(r.shortageAmount || 0) > 0 && (
                        <Typography variant="caption" color="error.main" display="block">
                          عجز: {priced(r.shortageAmount || 0, r.currency)}
                        </Typography>
                      )}
                      {Number(r.surplusAmount || 0) > 0 && (
                        <Typography variant="caption" color="success.main" display="block">
                          زيادة: {priced(r.surplusAmount || 0, r.currency)}
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell>
                      <Box display="flex" gap={0.5} alignItems="center" flexWrap="wrap">
                        <Chip size="small" color={STATUS_COLOR[r.status] || 'default'}
                          label={STATUS_LABEL[r.status] || r.status} />
                        {r.method && <Typography variant="caption" color="text.secondary">{METHOD_LABEL[r.method] || r.method}</Typography>}
                      </Box>
                      {r.approvedByName && (
                        <Typography variant="caption" color="text.secondary" display="block">
                          اعتماد: {r.approvedByName}
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell>
                      <Box display="flex" gap={0.5} alignItems="center">
                        {r.status === 'Pending' && canApprove && (
                          <>
                            <Tooltip title="اعتماد الاستلام بعد العدّ الفعلي">
                              <IconButton size="small" color="success" onClick={() => openApprove(r)}>
                                <ApproveIcon fontSize="small" />
                              </IconButton>
                            </Tooltip>
                            <Tooltip title="رفض طلب التفريغ">
                              <IconButton size="small" color="error"
                                onClick={() => { setRejectRow(r); setRejectReason(''); }}>
                                <RejectIcon fontSize="small" />
                              </IconButton>
                            </Tooltip>
                          </>
                        )}
                        {r.status === 'Settled' && canUndo && (
                          <Tooltip title="تراجع — يعود المبلغ للصندوق ويُبطَل القيد">
                            <IconButton size="small" onClick={() => { setUndoRow(r); setUndoReason(''); }}>
                              <UndoIcon fontSize="small" />
                            </IconButton>
                          </Tooltip>
                        )}
                      </Box>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
          <TablePagination component="div" count={total} page={page} onPageChange={(_, p) => setPage(p)}
            rowsPerPage={rowsPerPage} onRowsPerPageChange={(e) => { setRowsPerPage(Number(e.target.value)); setPage(0); }}
            rowsPerPageOptions={[25, 50, 100]} labelRowsPerPage="صفوف:"
            labelDisplayedRows={({ from, to, count }) => `${from}–${to} من ${count}`} />
        </Paper>
      )}

      {tab === 1 && (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
          <Grid container spacing={1.5} alignItems="center" sx={{ mb: 1.5 }}>
            <Grid item xs={12} md={4}>
              <TextField fullWidth select size="small" label="المركز" value={stmtBranch}
                onChange={(e) => setStmtBranch(e.target.value)}>
                {(options?.branches ?? []).map((b) => <MenuItem key={b.id} value={b.id}>{b.name}</MenuItem>)}
              </TextField>
            </Grid>
            {!stmtBranch && (
              <Grid item xs={12}>
                <Alert severity="info">لا مركزَ في نطاقك يُعرض — الإسنادُ من شاشة الموظفين أو المراكز.</Alert>
              </Grid>
            )}
          </Grid>

          {stmtLoading && <LinearProgress sx={{ borderRadius: 1, mb: 1.5 }} />}
          {stmt && (
            <>
              <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
                {groupChips('في صناديقه الآن', currencyParts(stmt.totals.inBoxes), 'warning')}
                {groupChips('مصفّى', currencyParts(stmt.totals.settled), 'success', 'outlined')}
                {groupChips('متراجع عنه', currencyParts(stmt.totals.reverted), 'default', 'outlined')}
              </Box>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    <TableCell>الصندوق</TableCell>
                    <TableCell>حاملُ العهدة</TableCell>
                    <TableCell align="right">وارد تشغيلي</TableCell>
                    <TableCell align="right">صادر تشغيلي</TableCell>
                    <TableCell align="right">مصفّى</TableCell>
                    <TableCell align="right">الرصيد</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {stmt.boxes.length === 0 ? (
                    <TableRow><TableCell colSpan={6} align="center" sx={{ py: 3 }}>
                      لا صناديق لهذا المركز — الرصيدُ في الصندوق الرئيسي المشترك لا يُنسب لمركز.
                    </TableCell></TableRow>
                  ) : stmt.boxes.map((b) => (
                    <TableRow key={b.id}>
                      <TableCell>
                        <Box display="flex" gap={0.75} alignItems="center">
                          <Typography variant="body2" fontWeight={700}>{b.name}</Typography>
                          {b.isMain && <Chip size="small" color="primary" label="رئيسي" />}
                        </Box>
                        <Typography variant="caption" color="text.secondary">
                          {`${b.code} — ${currencyLabel(boxCurrency(b))}`}
                        </Typography>
                      </TableCell>
                      <TableCell>{b.custodianName || '—'}</TableCell>
                      <TableCell align="right">{priced(b.collected, b.currency)}</TableCell>
                      <TableCell align="right">{priced(b.paidOut, b.currency)}</TableCell>
                      <TableCell align="right">{priced(b.settled ?? 0, b.currency)}</TableCell>
                      <TableCell align="right">{priced(b.balance, b.currency)}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </>
          )}
        </Paper>
      )}

      <Dialog open={settleOpen} onClose={() => setSettleOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>تصفية صندوق مركز إلى الصندوق الرئيسي</DialogTitle>
        <DialogContent>
          {options && (
            <Grid container spacing={2} sx={{ mt: 0.5 }}>
              <Grid item xs={12}>
                <TextField fullWidth select size="small" label="صندوق المركز المُصفَّى" value={settleForm.fromCashBoxId}
                  onChange={(e) => setSettleForm({ ...settleForm, fromCashBoxId: e.target.value, amount: '' })}>
                  {branchBoxes.map((b) => (
                    <MenuItem key={b.id} value={b.id}
                      disabled={!!mainCurrency && boxCurrency(b) !== mainCurrency}>
                      {`${b.name}${b.branchName ? ` (${b.branchName})` : ''} · ${currencyLabel(boxCurrency(b))} · ${priced(b.balance, b.currency)}`}
                    </MenuItem>
                  ))}
                </TextField>
              </Grid>
              {branchBoxes.length === 0 && (
                <Grid item xs={12}>
                  <Alert severity="info">
                    لا صناديق مراكز في نطاقك — تفريغ عهدة الموظف يمرّ بسندٍ من مرحلتين: «طلب تفريغ عهدة» ثم اعتماد المحاسب.
                  </Alert>
                </Grid>
              )}
              {selectedBox && (
                <Grid item xs={12}>
                  <Alert severity={currencyClash ? 'error' : selectedBox.settlable ? 'info' : 'warning'}>
                    {currencyClash
                      ? `لا تُصفّى عملةٌ في صندوقٍ بعملةٍ غيرها: هذا ${currencyLabel(boxCurrency(selectedBox))} والوجهةُ ${currencyLabel(mainCurrency || 'SYP')} — اجعلها حركةَ صرفٍ مستقلة من شاشة الصناديق.`
                      : selectedBox.settlable
                        ? `الرصيدُ الحالي ${priced(selectedBox.balance, selectedBox.currency)} — يُصفّى إلى ${options.mainBox?.name || 'الصندوق الرئيسي'} بـ${currencyLabel(mainCurrency || 'SYP')}.`
                        : selectedBox.settlableReason
                          || 'رصيدُ هذا الصندوق صفر: التصفيةُ الجزئية تُرفض، والتصفيةُ الكاملة لا تُنشئ سنداً فارغاً.'}
                  </Alert>
                </Grid>
              )}
              <Grid item xs={12}>
                <FormControlLabel
                  control={<Checkbox checked={settleForm.full}
                    onChange={(e) => setSettleForm({ ...settleForm, full: e.target.checked })} />}
                  label="تصفية كاملة لكل ما في الصندوق" />
              </Grid>
              {!settleForm.full && (
                <Grid item xs={6}>
                  <TextField fullWidth size="small" type="number"
                    label={`المبلغ (${currencySymbol(selectedBox ? boxCurrency(selectedBox) : 'SYP')})`}
                    inputProps={{ min: 0, step: selectedBox && boxCurrency(selectedBox) !== 'SYP' ? 1 : 100 }}
                    value={settleForm.amount}
                    onChange={(e) => setSettleForm({ ...settleForm, amount: e.target.value })}
                    helperText="المبلغُ بعملةِ الصندوق المُصفَّى، والدفترُ قيّمُه بالليرة لحظةَ الحفظ" />
                </Grid>
              )}
              <Grid item xs={6}>
                <TextField fullWidth select size="small" label="الوسيلة" value={settleForm.method}
                  onChange={(e) => setSettleForm({ ...settleForm, method: e.target.value })}>
                  <MenuItem value="Cash">نقداً</MenuItem>
                  <MenuItem value="Bank">قباض/بنك</MenuItem>
                  <MenuItem value="Wire">حوالة</MenuItem>
                </TextField>
              </Grid>
              <Grid item xs={12}>
                <TextField fullWidth size="small" multiline minRows={2} label="ملاحظات"
                  inputProps={{ maxLength: 300 }} value={settleForm.notes}
                  onChange={(e) => setSettleForm({ ...settleForm, notes: e.target.value })} />
              </Grid>
            </Grid>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setSettleOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submitSettle}
            disabled={!selectedBox || currencyClash || !previewAmount || (!settleForm.full && previewAmount > Number(selectedBox.balance))}>
            تصفية {previewAmount ? `(${priced(previewAmount, selectedBox?.currency)})` : ''}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={requestOpen} onClose={() => setRequestOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>طلب تفريغ عهدة</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            يُرسَل الطلب إلى المحاسب ليراجع ويعُدّ المبلغ فعلياً ثم يعتمده؛ ولا يتغيّر رصيد صندوقك قبل الاعتماد.
          </Typography>
          <Grid container spacing={2} sx={{ mt: 0.25 }}>
            <Grid item xs={12}>
              <TextField fullWidth select size="small" label="صندوق العهدة" value={requestForm.cashBoxId}
                onChange={(e) => setRequestForm({ ...requestForm, cashBoxId: e.target.value })}>
                {custodyBoxes.map((b) => (
                  <MenuItem key={b.id} value={b.id} disabled={!b.settlable}>
                    {`${b.name}${b.custodianName ? ` (${b.custodianName})` : ''} · ${currencyLabel(boxCurrency(b))} · ${priced(b.balance, b.currency)}`}
                    {!b.settlable ? ` — ${b.settlableReason || 'غير قابلٍ للتصفية'}` : ''}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            {custodyBoxes.length === 0 && (
              <Grid item xs={12}>
                <Alert severity="info">لا صناديق عهدة في نطاقك.</Alert>
              </Grid>
            )}
            {requestBox && (
              <Grid item xs={12} sm={6}>
                <TextField fullWidth size="small" type="number"
                  label={`مبلغ التصفية (${currencySymbol(boxCurrency(requestBox))})`}
                  inputProps={{ min: 0, step: boxCurrency(requestBox) !== 'SYP' ? 1 : 100 }}
                  value={requestForm.amount}
                  onChange={(e) => setRequestForm({ ...requestForm, amount: e.target.value })}
                  error={requestAmountBad}
                  helperText="اتركهُ فارغاً لتفريغِ الصندوق كلِّهِ؛ ورقمٌ أصغرُ يتركُ الباقي في عهدتك للدورةِ القادمةِ" />
              </Grid>
            )}
            {requestBox && (
              <Grid item xs={12}>
                <Alert severity={requestCurrencyClash || requestAmountBad ? 'error' : requestBox.settlable ? 'info' : 'warning'}>
                  {requestCurrencyClash
                    ? `لا تُصفّى عملةٌ في صندوقٍ بعملةٍ غيرها: هذا ${currencyLabel(boxCurrency(requestBox))} والوجهةُ ${currencyLabel(mainCurrency || 'SYP')}.`
                    : requestAmountBad
                      ? (requestAmount > requestBook
                        ? `مبلغُ التفريغِ ${priced(requestAmount, requestBox.currency)} أعلى من رصيدِ «${requestBox.name}» (${priced(requestBook, requestBox.currency)}) — اتركهُ فارغاً لتفريغِ كلِّ ما في العهدةِ.`
                        : 'مبلغُ التفريغِ إن ذُكرَ يجبُ أن يكونَ أكبرَ من صفرٍ — اتركهُ فارغاً لتفريغِ كلِّ ما في العهدةِ.')
                      : requestBox.settlable
                        ? (requestAmount > 0
                          ? `يُطلبُ تفريغُ ${priced(requestAmount, requestBox.currency)} ويبقى ${priced(requestKeeps, requestBox.currency)} في العهدةِ للدورةِ القادمةِ؛ يعتمدُ المحاسبُ ما يُعَدُّ فعلياً، والفارقُ على المُخرَجِ وحدَهُ يُسجَّل عجزاً أو زيادةً.`
                          : `الرصيدُ الدفتري الآن ${priced(requestBox.balance, requestBox.currency)}؛ يُعتمد المبلغُ المعدودُ فعلياً عند الاستلام، والفارقُ يُسجَّل عجزاً على الموظف أو زيادةً مسجَّلة.`)
                        : requestBox.settlableReason || 'لا يمكن تفريغُ هذا الصندوق الآن.'}
                </Alert>
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth size="small" multiline minRows={2} label="ملاحظات (اختياري)"
                inputProps={{ maxLength: 300 }} value={requestForm.notes}
                onChange={(e) => setRequestForm({ ...requestForm, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setRequestOpen(false)}>إلغاء</Button>
          <Button variant="contained" startIcon={<RequestIcon />} onClick={submitRequest}
            disabled={!requestBox || !requestBox.settlable || requestCurrencyClash || requestAmountBad}>
            {requestAmount > 0 && !requestAmountBad
              ? `طلب تفريغ ${priced(requestAmount, requestBox?.currency)}`
              : 'إرسال الطلب'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!approveRow} onClose={() => setApproveRow(null)} maxWidth="sm" fullWidth>
        <DialogTitle>اعتماد استلام عهدة — سند {approveRow?.number}</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            {approveRow?.custodianName ? `${approveRow.custodianName} · ` : ''}
            {approveRow?.fromCashBoxName || 'صندوق العهدة'} ← {approveRow?.toCashBoxName || 'الصندوق الرئيسي'}
            {' · '}الرصيدُ الدفتري {priced(approveBook, approveRow?.currency)}
            {approveRequested > 0 &&
              ` · المطلوبُ تفريغُهُ ${priced(approveOut, approveRow?.currency)}، ويبقى في العهدةِ ${priced(Math.max(approveBook - approveOut, 0), approveRow?.currency)}`}
          </Typography>
          <Grid container spacing={2} sx={{ mt: 0.25 }}>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth size="small" type="number" required
                label={`المبلغ المعدود فعلياً (${currencySymbol(approveRow?.currency || 'SYP')})`}
                inputProps={{ min: 0, step: approveRow?.currency && approveRow.currency !== 'SYP' ? 1 : 100 }}
                value={approveForm.countedAmount}
                onChange={(e) => setApproveForm({ ...approveForm, countedAmount: e.target.value })}
                helperText={approveRequested > 0
                  ? 'عُدَّ ما خرجَ من العهدةِ في هذا السندِ وحدَهُ، لا رصيدَ الصندوقِ كلَّهُ'
                  : 'أدخل ما عُدَّ نقداً بيد المحاسب، لا الرصيد الدفتري'} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth select size="small" label="الوسيلة" value={approveForm.method}
                onChange={(e) => setApproveForm({ ...approveForm, method: e.target.value })}>
                <MenuItem value="Cash">نقداً</MenuItem>
                <MenuItem value="Bank">قباض/بنك</MenuItem>
                <MenuItem value="Wire">حوالة</MenuItem>
              </TextField>
            </Grid>
            {approveShortage > 0 && (
              <Grid item xs={12}>
                <Alert severity="error">
                  عجزٌ في العهدة: {priced(approveShortage, approveRow?.currency)} — يُقيَّد ذمةً على الموظف (حساب ذمم الموظفين / عجز الصندوق)
                  {approveRequested > 0
                    ? `، ويُخرَجُ من العهدةِ ${priced(approveOut, approveRow?.currency)} فقط.`
                    : ' ويُفرَّغ الصندوق بكامل رصيده الدفتري.'}
                </Alert>
              </Grid>
            )}
            {approveSurplus > 0 && (
              <Grid item xs={12}>
                <Alert severity="warning">
                  زيادةٌ في العهدة: {priced(approveSurplus, approveRow?.currency)} — تُسجَّل في حساب زيادة الصندوق (فروقات نقدية)
                  ويُضاف المعدودُ كاملاً إلى الصندوق الرئيسي.
                </Alert>
              </Grid>
            )}
            {approveRequested > 0 && approveShortage === 0 && (
              <Grid item xs={12}>
                <Alert severity="info">
                  سندٌ جزئيٌّ: يُخصَمُ {priced(approveOut, approveRow?.currency)} من «{approveRow?.fromCashBoxName}»
                  ويبقى {priced(Math.max(approveBook - approveOut, 0), approveRow?.currency)} عهدَةً للدورةِ القادمةِ.
                </Alert>
              </Grid>
            )}
            <Grid item xs={12}>
              <TextField fullWidth size="small" multiline minRows={2} label="ملاحظات العدّ (اختياري)"
                inputProps={{ maxLength: 300 }} value={approveForm.notes}
                onChange={(e) => setApproveForm({ ...approveForm, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setApproveRow(null)}>إلغاء</Button>
          <Button variant="contained" color="success" startIcon={<ApproveIcon />} onClick={submitApprove}
            disabled={approveForm.countedAmount === '' || Number.isNaN(approveCounted) || approveCounted < 0}>
            اعتماد الاستلام ({priced(approveCounted, approveRow?.currency)})
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!rejectRow} onClose={() => setRejectRow(null)} maxWidth="xs" fullWidth>
        <DialogTitle>رفض طلب تفريغ العهدة — سند {rejectRow?.number}</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            يبقى المالُ في صندوق {rejectRow?.custodianName || 'الموظف'}، ويُسجَّل سببُ الرفض في السند.
          </Typography>
          <TextField fullWidth size="small" multiline minRows={2} margin="normal" label="سبب الرفض" required
            inputProps={{ maxLength: 240 }} value={rejectReason} onChange={(e) => setRejectReason(e.target.value)} />
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setRejectRow(null)}>إلغاء</Button>
          <Button color="error" variant="contained" startIcon={<RejectIcon />} onClick={submitReject}
            disabled={rejectReason.trim().length < 2}>رفض الطلب</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={advanceOpen} onClose={() => setAdvanceOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>سلفة/عهدة إضافية لموظف</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            حركةٌ واردةٌ صريحةٌ إلى صندوق العهدة مقابل ذمةٍ في حساب ذمم الموظفين / عجز الصندوق (1402)، تُقيَّد في الصندوق والدفتر مباشرةً.
          </Typography>
          <Grid container spacing={2} sx={{ mt: 0.25 }}>
            <Grid item xs={12}>
              <TextField fullWidth select size="small" label="صندوق العهدة" value={advanceForm.cashBoxId}
                onChange={(e) => setAdvanceForm({ ...advanceForm, cashBoxId: e.target.value })}>
                {custodyBoxes.map((b) => (
                  <MenuItem key={b.id} value={b.id}>
                    {`${b.name}${b.custodianName ? ` (${b.custodianName})` : ''} · ${currencyLabel(boxCurrency(b))} · ${priced(b.balance, b.currency)}`}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            {custodyBoxes.length === 0 && (
              <Grid item xs={12}>
                <Alert severity="info">لا صناديق عهدة في نطاقك.</Alert>
              </Grid>
            )}
            <Grid item xs={12} sm={6}>
              <TextField fullWidth size="small" type="number" required
                label={`المبلغ (${currencySymbol(advanceBox ? boxCurrency(advanceBox) : 'SYP')})`}
                inputProps={{ min: 0, step: advanceBox && boxCurrency(advanceBox) !== 'SYP' ? 1 : 100 }}
                value={advanceForm.amount}
                onChange={(e) => setAdvanceForm({ ...advanceForm, amount: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth size="small" multiline minRows={2} required label="البيان / سبب السلفة"
                inputProps={{ maxLength: 300 }} value={advanceForm.notes}
                onChange={(e) => setAdvanceForm({ ...advanceForm, notes: e.target.value })}
                helperText="البيان إلزامي ويُسجَّل في حركة الصندوق وقيد الدفتر" />
            </Grid>
            {advanceBox && Number(advanceForm.amount || 0) > 0 && (
              <Grid item xs={12}>
                <Alert severity="info">
                  بعد التسجيل: رصيد {advanceBox.name} يصبح {priced(Number(advanceBox.balance) + Number(advanceForm.amount || 0), advanceBox.currency)}
                  {' '}وتُسجَّل ذمةٌ في حساب ذمم الموظفين / عجز الصندوق بمقدار {priced(Number(advanceForm.amount || 0), advanceBox.currency)}.
                </Alert>
              </Grid>
            )}
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setAdvanceOpen(false)}>إلغاء</Button>
          <Button variant="contained" startIcon={<AdvanceIcon />} onClick={submitAdvance}
            disabled={!advanceBox || Number(advanceForm.amount || 0) <= 0 || advanceForm.notes.trim().length < 2}>
            تسجيل السلفة/العهدة
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!undoRow} onClose={() => setUndoRow(null)} maxWidth="xs" fullWidth>
        <DialogTitle>التراجع عن سند {undoRow?.number}</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            {undoRow?.countedAmount != null
              ? `يعود ${priced(Math.max(Number(undoRow?.balanceBefore ?? 0) - Number(undoRow?.balanceAfter ?? 0), 0), undoRow?.currency)} إلى «${undoRow?.fromCashBoxName}»، ويُخصم ${priced(undoRow?.countedAmount ?? 0, undoRow?.currency)} من الوجهة، ويُعكس قيد العجز/الزيادة.` +
                (Number(undoRow?.balanceAfter ?? 0) > 0
                  ? ` ويبقى ${priced(undoRow?.balanceAfter ?? 0, undoRow?.currency)} في العهدةِ لأنَّ السندَ كانَ تفريغاً جزئياً.`
                  : '')
              : `يعود ${priced(undoRow?.amount ?? 0, undoRow?.currency)} إلى «${undoRow?.fromCashBoxName}» ويُبطل القيد.`}
            {' '}السببُ يُخزَن لأن الوصلَ الملغى يبقى شاهداً.
          </Typography>
          <TextField fullWidth size="small" multiline minRows={2} margin="normal" label="سبب التراجع"
            inputProps={{ maxLength: 240 }} value={undoReason} onChange={(e) => setUndoReason(e.target.value)} />
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setUndoRow(null)}>إلغاء</Button>
          <Button color="warning" variant="contained" onClick={submitUndo}
            disabled={undoReason.trim().length < 3}>تراجع</Button>
        </DialogActions>
      </Dialog>

      {loading && tab === 0 && <Box sx={{ mt: 1 }}><CircularProgress size={18} /></Box>}
    </Box>
  );
}
