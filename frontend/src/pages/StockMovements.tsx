import { useCallback, useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Grid, Button, TextField, MenuItem, Tabs, Tab, Alert,
  CircularProgress, Chip, IconButton, Table, TableHead, TableRow, TableCell,
  TableBody, TablePagination, Tooltip, Dialog, DialogTitle, DialogContent, DialogActions,
} from '@mui/material';
import {
  Refresh as RefreshIcon, Undo as UndoIcon, SwapHoriz, ArrowUpward, ArrowDownward,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';

interface Movement {
  id: number;
  productId: number;
  productName: string;
  productCode?: string | null;
  unit?: string | null;
  warehouseId: number;
  warehouseName: string;
  direction: string;
  quantity: number;
  balanceAfter: number;
  referenceType: string;
  referenceLabel?: string | null;
  referenceId?: number | null;
  unitCost?: number | null;
  date: string;
  notes?: string | null;
  createdByName?: string | null;
}

interface Transfer {
  id: number;
  fromWarehouseId: number;
  fromWarehouseName: string;
  toWarehouseId: number;
  toWarehouseName: string;
  notes?: string | null;
  status: string;
  createdByName?: string | null;
  createdAt: string;
  undoneAt?: string | null;
  undoneBy?: string | null;
  lineCount: number;
  totalUnits: number;
  movements?: Movement[];
}

/** مفرداتُ التصفيةِ وحدَها: صاحبُ الاسمِ سجلُّ الأبوابِ «Services/StockDoors.cs» وسطرُ الحركةِ يُسمَّى من الخادمِ، فلا تُعَدَّلُ تسميةٌ هنا وحدَها. */
const REFERENCES: Array<[string, string]> = [
  ['Opening', 'رصيد افتتاحي'],
  ['Import', 'استيراد ShamTechPOS'],
  ['PurchaseInvoice', 'فاتورة مشتريات'],
  ['PurchaseInvoiceCancel', 'إلغاء فاتورة مشتريات'],
  ['SalesInvoice', 'فاتورة مبيعات'],
  ['SalesInvoiceCancel', 'إلغاء فاتورة مبيعات'],
  ['Purchase', 'مشتريات'],
  ['PurchaseCancel', 'إلغاء مشتريات'],
  ['Sale', 'مبيعات'],
  ['SaleCancel', 'إلغاء بيع'],
  ['Transfer', 'تحويل بين المستودعات'],
  ['TransferUndo', 'تراجع عن تحويل'],
  ['Adjust', 'تسوية جرد'],
  ['CardAdjust', 'تسوية من بطاقة المادة'],
  ['Manual', 'حركة يدوية'],
  ['Reconcile', 'ترميم انحراف'],
];

export default function StockMovements() {
  const ask = useConfirm();
  const { isAdmin, hasPermission } = useAuth();
  // التراجعُ حركةٌ يدويةٌ معاكسةٌ لا إنشاءُ تحويلٍ، فبابُهُ «stock.adjust» لا «stock.transfer».
  const canUndo = isAdmin || hasPermission('stock.adjust');

  const [tab, setTab] = useState(0);
  const [warehouses, setWarehouses] = useState<Array<{ id: number; name: string }>>([]);

  const [rows, setRows] = useState<Movement[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [rowsPerPage, setRowsPerPage] = useState(50);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [filters, setFilters] = useState({ search: '', warehouseId: '', direction: '', referenceType: '', from: '', to: '' });

  const [transfers, setTransfers] = useState<Transfer[]>([]);
  const [transferLoading, setTransferLoading] = useState(false);
  const [openTicket, setOpenTicket] = useState<Transfer | null>(null);

  useEffect(() => {
    (async () => {
      try {
        const res = await api.get('/warehouses');
        const data = res.data?.data ?? [];
        setWarehouses(Array.isArray(data) ? data.map((w: any) => ({ id: w.id, name: w.name })) : []);
        noteRead('المستودعات');
      } catch (err) {
        noteUnread('المستودعات', err);
        setWarehouses([]);
      }
    })();
  }, []);

  useEffect(() => {
    if (!success) return;
    const t = setTimeout(() => setSuccess(''), 4000);
    return () => clearTimeout(t);
  }, [success]);

  const loadMovements = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get('/stock/movements', {
        params: {
          page: page + 1, pageSize: rowsPerPage,
          search: filters.search || undefined,
          warehouseId: filters.warehouseId ? Number(filters.warehouseId) : undefined,
          direction: filters.direction || undefined,
          referenceType: filters.referenceType || undefined,
          from: filters.from || undefined,
          to: filters.to || undefined,
        },
      });
      const data = res.data?.data ?? {};
      setRows(Array.isArray(data.data) ? data.data : []);
      setTotal(data.total ?? 0);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل السجل');
    } finally {
      setLoading(false);
    }
  }, [page, rowsPerPage, filters]);

  const loadTransfers = useCallback(async () => {
    setTransferLoading(true);
    try {
      const res = await api.get('/stock/transfers', { params: { take: 100 } });
      const data = res.data?.data ?? [];
      setTransfers(Array.isArray(data) ? data : []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل تذاكر التحويل');
    } finally {
      setTransferLoading(false);
    }
  }, []);

  useEffect(() => {
    if (tab === 0) loadMovements();
    else loadTransfers();
  }, [tab, loadMovements, loadTransfers]);

  /** القائمة تعطي رأس التذكرة فقط. الأسطر في التفصيل: بغير هذه الرحلة يبقى
   *  جدولُ «أسطر الحركة في التذكرة» فارغاً ولو حُوِّلت ألفُ وحدة. */
  const showTicket = async (t: Transfer) => {
    setOpenTicket(t);
    try {
      const res = await api.get(`/stock/transfers/${t.id}`);
      const d = res.data?.data;
      if (!d) return;
      setOpenTicket((prev) => {
        if (!prev || prev.id !== t.id) return prev;
        return {
          ...prev,
          movements: d.movements ?? [],
          status: d.status ?? prev.status,
          undoneAt: d.undoneAt ?? prev.undoneAt,
          undoneBy: d.undoneBy ?? prev.undoneBy,
        };
      });
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل أسطر التذكرة');
    }
  };

  const undo = async (t: Transfer) => {
    if (!(await ask(`تراجع عن التحويل #${t.id}؟ تُكتب حركاتٌ معاكسة، ولا يُمحى الأصل.`, { danger: true }))) return;
    try {
      await api.post(`/stock/transfers/${t.id}/undo`);
      setSuccess(`تم التراجع عن التحويل #${t.id}`);
      loadTransfers();
      setOpenTicket(null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'التراجع مرفوض');
    }
  };

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2}>
        <Box>
          <Typography variant="h4" fontWeight={700}>سجل حركة المادة</Typography>
          <Typography variant="body2" color="text.secondary">
            السجل لا يُحذف ولا يُعدَّل: التراجع حركةٌ معاكسة تُقرأ بعده.
          </Typography>
        </Box>
        <IconButton onClick={() => (tab === 0 ? loadMovements() : loadTransfers())}>
          <RefreshIcon />
        </IconButton>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Tabs value={tab} onChange={(_, v) => { setTab(v); setPage(0); }} sx={{ mb: 2 }}>
        <Tab label="الحركات" />
        <Tab label="تذاكر التحويل" />
      </Tabs>

      {tab === 0 ? (
        <>
          <Paper sx={{ p: 2, mb: 2, borderRadius: 3 }}>
            <Grid container spacing={2}>
              <Grid item xs={12} md={4}>
                <TextField fullWidth label="بحث بالمادة أو الملاحظة" value={filters.search}
                  onChange={(e) => { setFilters({ ...filters, search: e.target.value }); setPage(0); }} />
              </Grid>
              <Grid item xs={6} md={2}>
                <TextField fullWidth select label="المستودع" value={filters.warehouseId}
                  onChange={(e) => { setFilters({ ...filters, warehouseId: e.target.value }); setPage(0); }}>
                  <MenuItem value="">الكل</MenuItem>
                  {warehouses.map((w) => <MenuItem key={w.id} value={String(w.id)}>{w.name}</MenuItem>)}
                </TextField>
              </Grid>
              <Grid item xs={6} md={2}>
                <TextField fullWidth select label="الاتجاه" value={filters.direction}
                  onChange={(e) => { setFilters({ ...filters, direction: e.target.value }); setPage(0); }}>
                  <MenuItem value="">الكل</MenuItem>
                  <MenuItem value="In">وارد</MenuItem>
                  <MenuItem value="Out">صادر</MenuItem>
                </TextField>
              </Grid>
              <Grid item xs={12} md={4}>
                <TextField fullWidth select label="المصدر" value={filters.referenceType}
                  onChange={(e) => { setFilters({ ...filters, referenceType: e.target.value }); setPage(0); }}>
                  <MenuItem value="">كل المصادر</MenuItem>
                  {REFERENCES.map(([code, label]) => <MenuItem key={code} value={code}>{label}</MenuItem>)}
                </TextField>
              </Grid>
              <Grid item xs={6}>
                <TextField fullWidth type="date" label="من" InputLabelProps={{ shrink: true }} value={filters.from}
                  onChange={(e) => { setFilters({ ...filters, from: e.target.value }); setPage(0); }} />
              </Grid>
              <Grid item xs={6}>
                <TextField fullWidth type="date" label="إلى" InputLabelProps={{ shrink: true }} value={filters.to}
                  onChange={(e) => { setFilters({ ...filters, to: e.target.value }); setPage(0); }} />
              </Grid>
            </Grid>
          </Paper>

          <Paper sx={{ borderRadius: 3, overflowX: 'auto' }}>
            <Table size="small" sx={{ minWidth: 860 }}>
              <TableHead>
                <TableRow>
                  <TableCell>التاريخ</TableCell>
                  <TableCell>المادة</TableCell>
                  <TableCell>المستودع</TableCell>
                  <TableCell align="center">الحركة</TableCell>
                  <TableCell align="right">الكمية</TableCell>
                  <TableCell align="right">الرصيد بعد</TableCell>
                  <TableCell>المصدر</TableCell>
                  <TableCell>المستخدم</TableCell>
                  <TableCell>ملاحظات</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {loading ? (
                  <TableRow><TableCell colSpan={9} align="center"><CircularProgress size={26} /></TableCell></TableRow>
                ) : rows.length === 0 ? (
                  <TableRow><TableCell colSpan={9} align="center">لا حركات بهذه الفلاتر</TableCell></TableRow>
                ) : rows.map((m) => (
                  <TableRow key={m.id} hover>
                    <TableCell sx={{ whiteSpace: 'nowrap' }}>{new Date(m.date).toLocaleString('ar-EG')}</TableCell>
                    <TableCell>
                      <Typography variant="body2" fontWeight={600} noWrap title={m.productName}>{m.productName}</Typography>
                      <Typography variant="caption" color="text.secondary">{m.productCode || '—'}</Typography>
                    </TableCell>
                    <TableCell>{m.warehouseName}</TableCell>
                    <TableCell align="center">
                      <Chip size="small" color={m.direction === 'In' ? 'success' : 'error'}
                        icon={m.direction === 'In' ? <ArrowUpward /> : <ArrowDownward />}
                        label={m.direction === 'In' ? 'وارد' : 'صادر'} />
                    </TableCell>
                    <TableCell align="right">{m.quantity.toLocaleString()} {m.unit || ''}</TableCell>
                    <TableCell align="right">{m.balanceAfter.toLocaleString()}</TableCell>
                    <TableCell>
                      <Tooltip title={m.referenceId ? `مرجع #${m.referenceId}` : ''}>
                        <Chip size="small" variant="outlined" label={m.referenceLabel || m.referenceType} />
                      </Tooltip>
                    </TableCell>
                    <TableCell>{m.createdByName || 'النظام'}</TableCell>
                    <TableCell sx={{ maxWidth: 260 }}>
                      <Typography variant="caption" noWrap title={m.notes || ''}>{m.notes || '—'}</Typography>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            <TablePagination
              component="div" count={total} page={page} rowsPerPage={rowsPerPage}
              onPageChange={(_, p) => setPage(p)}
              onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value)); setPage(0); }}
              labelRowsPerPage="صفوف:"
            />
          </Paper>
        </>
      ) : (
        <Paper sx={{ borderRadius: 3, overflowX: 'auto' }}>
          <Table size="small" sx={{ minWidth: 760 }}>
            <TableHead>
              <TableRow>
                <TableCell>#</TableCell>
                <TableCell>التاريخ</TableCell>
                <TableCell>من</TableCell>
                <TableCell>إلى</TableCell>
                <TableCell align="right">سطور</TableCell>
                <TableCell align="right">وحدات</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>أنشأه</TableCell>
                <TableCell width={120}>إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {transferLoading ? (
                <TableRow><TableCell colSpan={9} align="center"><CircularProgress size={26} /></TableCell></TableRow>
              ) : transfers.length === 0 ? (
                <TableRow><TableCell colSpan={9} align="center">لا تذاكر تحويل بعد</TableCell></TableRow>
              ) : transfers.map((t) => (
                <TableRow key={t.id} hover>
                  <TableCell>{t.id}</TableCell>
                  <TableCell sx={{ whiteSpace: 'nowrap' }}>{new Date(t.createdAt).toLocaleString('ar-EG')}</TableCell>
                  <TableCell>{t.fromWarehouseName}</TableCell>
                  <TableCell>{t.toWarehouseName}</TableCell>
                  <TableCell align="right">{t.lineCount}</TableCell>
                  <TableCell align="right">{t.totalUnits.toLocaleString()}</TableCell>
                  <TableCell>
                    <Chip size="small" color={t.status === 'Active' ? 'success' : 'default'}
                      label={t.status === 'Active' ? 'نافذ' : 'متراجَع عنه'} />
                    {t.undoneBy && (
                      <Typography variant="caption" display="block" color="text.secondary">
                        {t.undoneBy}
                      </Typography>
                    )}
                  </TableCell>
                  <TableCell>{t.createdByName || '—'}</TableCell>
                  <TableCell>
                    <Tooltip title="أسطر الحركة في التذكرة">
                      <IconButton size="small" onClick={() => showTicket(t)}><SwapHoriz fontSize="small" /></IconButton>
                    </Tooltip>
                    {canUndo && t.status === 'Active' && (
                      <Tooltip title="تراجع بحركات معاكسة">
                        <IconButton size="small" color="warning" onClick={() => undo(t)}><UndoIcon fontSize="small" /></IconButton>
                      </Tooltip>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Paper>
      )}

      <Dialog open={!!openTicket} onClose={() => setOpenTicket(null)} maxWidth="md" fullWidth>
        <DialogTitle>
          {openTicket ? `تذكرة تحويل #${openTicket.id}: ${openTicket.fromWarehouseName} ← ${openTicket.toWarehouseName}` : ''}
        </DialogTitle>
        <DialogContent>
          {openTicket?.notes && (
            <Alert severity="info" sx={{ mb: 1.5 }}>{openTicket.notes}</Alert>
          )}
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>المادة</TableCell>
                <TableCell>المستودع</TableCell>
                <TableCell align="center">الحركة</TableCell>
                <TableCell align="right">الكمية</TableCell>
                <TableCell align="right">الرصيد بعد</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {(openTicket?.movements ?? []).map((m) => (
                <TableRow key={m.id}>
                  <TableCell>{m.productName}</TableCell>
                  <TableCell>{m.warehouseName}</TableCell>
                  <TableCell align="center">
                    <Chip size="small" color={m.direction === 'In' ? 'success' : 'error'}
                      label={m.direction === 'In' ? 'وارد' : 'صادر'} />
                  </TableCell>
                  <TableCell align="right">{m.quantity}</TableCell>
                  <TableCell align="right">{m.balanceAfter}</TableCell>
                </TableRow>
              ))}
              {(openTicket?.movements ?? []).length === 0 && (
                <TableRow><TableCell colSpan={5} align="center">لا حركات محفوظة لهذه التذكرة</TableCell></TableRow>
              )}
            </TableBody>
          </Table>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpenTicket(null)}>إغلاق</Button>
          {canUndo && openTicket?.status === 'Active' && (
            <Button color="warning" startIcon={<UndoIcon />} onClick={() => undo(openTicket)}>تراجع عن التحويل</Button>
          )}
        </DialogActions>
      </Dialog>
    </Box>
  );
}
