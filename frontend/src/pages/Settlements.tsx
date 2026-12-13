import { useCallback, useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Grid, Button, TextField, MenuItem, Alert, Snackbar,
  CircularProgress, Chip, IconButton, Table, TableHead, TableRow, TableCell,
  TableBody, TablePagination, Tooltip, Dialog, DialogTitle, DialogContent,
  DialogActions, FormControlLabel, Checkbox, Tabs, Tab, LinearProgress,
} from '@mui/material';
import {
  Refresh as RefreshIcon, AccountBalance as BankIcon, Undo as UndoIcon,
  Savings as SaveIcon,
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
}

interface Options {
  mainBox?: { id: number; code: string; name: string; balance: number; currency?: string | null } | null;
  boxes: BoxRow[];
  branches: Array<{ id: number; name: string; code?: string }>;
  canSettle: boolean;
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

  const selectedBox = options?.boxes.find((b) => String(b.id) === settleForm.fromCashBoxId);
  const mainCurrency = options?.mainBox ? boxCurrency(options.mainBox) : null;
  // التصفيةُ تحويلٌ نقديٌّ بين الصندوقين، والعملتان لا تلتقيان: الشاشةُ تُعلن الرفض
  // قبل الإرسال بدل أن تترك المحاسبَ يضغط «تصفية» على صندوقٍ دولارٍ في جيبٍ ليرِيّ.
  const currencyClash = !!selectedBox && !!mainCurrency && boxCurrency(selectedBox) !== mainCurrency;
  const previewAmount = settleForm.full
    ? Number(selectedBox?.balance ?? 0)
    : Number(settleForm.amount || 0);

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
        <Box display="flex" gap={1} alignItems="center">
          <IconButton onClick={() => { loadOptions(); loadRows(); }}><RefreshIcon /></IconButton>
          <Button variant="contained" startIcon={<SaveIcon />}
            disabled={!canSettle || !options?.canSettle}
            onClick={() => setSettleOpen(true)}>
            تصفية عهدة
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
          {(options.boxes ?? []).filter((b) => !b.settlable && Number(b.balance) > 0).length > 0 && (
            <Chip color="error" variant="outlined"
              label={`محتجَب بعملةٍ أو برصيد: ${(options.boxes ?? []).filter((b) => !b.settlable && Number(b.balance) > 0).length}`} />
          )}
        </Box>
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
                <MenuItem value="Settled">مصفّاة</MenuItem>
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
                  <TableCell width={60} />
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.length === 0 ? (
                  <TableRow><TableCell colSpan={8} align="center" sx={{ py: 4 }}>
                    لا سندات في هذا النطاق — التصفيةُ تُنشأ من صندوقٍ فيه رصيد.
                  </TableCell></TableRow>
                ) : rows.map((r) => (
                  <TableRow key={r.id} hover sx={{ opacity: r.status === 'Reverted' ? 0.65 : 1 }}>
                    <TableCell>{r.number}</TableCell>
                    <TableCell>{new Date(r.date).toLocaleString('ar-EG')}</TableCell>
                    <TableCell>
                      <Chip size="small" color={r.kind === 'Custodian' ? 'warning' : 'info'}
                        label={KIND_LABEL[r.kind] || r.kind} />
                    </TableCell>
                    <TableCell>{r.kind === 'Custodian' ? (r.custodianName || '—') : (r.branchName || '—')}</TableCell>
                    <TableCell>{`${r.fromCashBoxName || '—'} ← ${r.toCashBoxName || '—'}`}</TableCell>
                    <TableCell align="right">
                      <Tooltip title={r.balanceBefore != null
                        ? `الرصيد قبل: ${priced(r.balanceBefore, r.currency)} ← بعد: ${priced(r.balanceAfter ?? 0, r.currency)}`
                        : ''}>
                        <span>{priced(r.amount, r.currency)}</span>
                      </Tooltip>
                    </TableCell>
                    <TableCell>
                      <Box display="flex" gap={0.5} alignItems="center">
                        <Chip size="small" color={r.status === 'Settled' ? 'success' : 'default'}
                          label={r.status === 'Settled' ? 'مصفّاة' : 'متراجع عنها'} />
                        {r.method && <Typography variant="caption" color="text.secondary">{METHOD_LABEL[r.method] || r.method}</Typography>}
                      </Box>
                    </TableCell>
                    <TableCell>
                      {r.status === 'Settled' && canUndo && (
                        <Tooltip title="تراجع — يعود المبلغ للصندوق ويُبطَل القيد">
                          <IconButton size="small" onClick={() => { setUndoRow(r); setUndoReason(''); }}>
                            <UndoIcon fontSize="small" />
                          </IconButton>
                        </Tooltip>
                      )}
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
        <DialogTitle>تصفية عهدة إلى الصندوق الرئيسي</DialogTitle>
        <DialogContent>
          {options && (
            <Grid container spacing={2} sx={{ mt: 0.5 }}>
              <Grid item xs={12}>
                <TextField fullWidth select size="small" label="الصندوق المُصفَّى" value={settleForm.fromCashBoxId}
                  onChange={(e) => setSettleForm({ ...settleForm, fromCashBoxId: e.target.value, amount: '' })}>
                  {options.boxes.map((b) => (
                    <MenuItem key={b.id} value={b.id}
                      disabled={!!mainCurrency && boxCurrency(b) !== mainCurrency}>
                      {`${b.name} — ${KIND_LABEL[b.kind]}${b.kind === 'Custodian' ? ` (${b.custodianName || ''})` : ` (${b.branchName || ''})`} · ${currencyLabel(boxCurrency(b))} · ${priced(b.balance, b.currency)}`}
                    </MenuItem>
                  ))}
                </TextField>
              </Grid>
              {options.boxes.length === 0 && (
                <Grid item xs={12}>
                  <Alert severity="info">
                    لا صناديق عُهد في نطاقك: أنشئ صندوقاً لمركزٍ أو أسند عهدةً لموظفٍ من شاشة الصناديق.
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
                        : 'رصيدُ هذا الصندوق صفر: التصفيةُ الجزئية تُرفض، والتصفيةُ الكاملة لا تُنشئ سنداً فارغاً.'}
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

      <Dialog open={!!undoRow} onClose={() => setUndoRow(null)} maxWidth="xs" fullWidth>
        <DialogTitle>التراجع عن سند {undoRow?.number}</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            يعود {priced(undoRow?.amount ?? 0, undoRow?.currency)} إلى «{undoRow?.fromCashBoxName}» ويُبطل القيد.
            السببُ يُخزَن لأن الوصلَ الملغى يبقى شاهداً.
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
