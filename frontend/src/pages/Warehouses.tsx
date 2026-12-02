import { useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Grid, Card, CardContent, Button, TextField, MenuItem,
  Dialog, DialogTitle, DialogContent, DialogActions, Alert,
  CircularProgress, Chip, IconButton, Tooltip,
} from '@mui/material';
import {
  Warehouse as WarehouseIcon, Add, Edit as EditIcon, Delete as DeleteIcon,
  Refresh as RefreshIcon, Storefront as StorefrontIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';
import { priced } from '../services/money';
import MoneyTotals from '../components/MoneyTotals';

interface Warehouse {
  id: number;
  code: string;
  name: string;
  branchId?: number | null;
  branchName?: string | null;
  isMain: boolean;
  isActive: boolean;
  notes?: string | null;
  productCount: number;
  totalUnits: number;
  stockValue: number;
  // رفٌّ كلُّه دولارٌ له رقمٌ دولارِيّ، ورفٌّ مختلطٌ بلا سعرٍ محفوظٍ لا رقمَ له:
  // null تعني «لم يُقيَّم»، لا «صفر».
  stockValueCurrency?: string | null;
}

interface Branch {
  id: number;
  name: string;
}

const emptyForm = { code: '', name: '', branchId: '', notes: '' };

export default function Warehouses() {
  const ask = useConfirm();
  const { isAdmin, hasPermission } = useAuth();
  const canManage = isAdmin || hasPermission('warehouses.manage');

  const [rows, setRows] = useState<Warehouse[]>([]);
  const [branches, setBranches] = useState<Branch[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [busy, setBusy] = useState(false);
  const [open, setOpen] = useState(false);
  const [editing, setEditing] = useState<Warehouse | null>(null);
  const [form, setForm] = useState(emptyForm);

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/warehouses');
      const data = res.data?.data ?? res.data ?? [];
      setRows(Array.isArray(data) ? data : []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل المستودعات');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    load();
    (async () => {
      try {
        const res = await api.get('/branches');
        const data = res.data?.data ?? res.data ?? [];
        setBranches(Array.isArray(data) ? data : []);
        noteRead('الفروع');
      } catch (err) {
        noteUnread('الفروع', err);
        setBranches([]);
      }
    })();
  }, []);

  const openCreate = () => {
    setEditing(null);
    setForm(emptyForm);
    setOpen(true);
  };

  const openEdit = (w: Warehouse) => {
    setEditing(w);
    setForm({
      code: w.code,
      name: w.name,
      branchId: w.branchId ? String(w.branchId) : '',
      notes: w.notes || '',
    });
    setOpen(true);
  };

  const submit = async () => {
    if (!form.name.trim()) {
      setError('اسم المستودع مطلوب');
      return;
    }
    setBusy(true);
    setError('');
    try {
      const branchId = form.branchId ? Number(form.branchId) : null;
      if (editing) {
        await api.put(`/warehouses/${editing.id}`, {
          name: form.name.trim(), branchId, notes: form.notes || null,
        });
        setSuccess('تم تحديث المستودع');
      } else {
        if (!form.code.trim()) {
          setError('الرمز مطلوب للمستودع الجديد — هو ما يُقرأ على البطاقة لا الاسم');
          setBusy(false);
          return;
        }
        await api.post('/warehouses', {
          code: form.code.trim(), name: form.name.trim(), branchId, notes: form.notes || null,
        });
        setSuccess('تم إنشاء المستودع');
      }
      setOpen(false);
      load();
      setTimeout(() => setSuccess(''), 3500);
    } catch (e: any) {
      setError(e.response?.data?.message || 'حفظ المستودع لم يكتمل');
    } finally {
      setBusy(false);
    }
  };

  const remove = async (w: Warehouse) => {
    const sure = await ask(
      w.totalUnits > 0
        ? `«${w.name}» فيه ${w.totalUnits} وحدة. الحذف يُعطّله إن كانت له حركة — تابع؟`
        : `حذف مستودع «${w.name}»؟`,
      { danger: true }
    );
    if (!sure) return;
    try {
      const res = await api.delete(`/warehouses/${w.id}`);
      setSuccess(res.data?.message || 'تم');
      load();
      setTimeout(() => setSuccess(''), 4000);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  // الجمعُ لا يعبرُ العملاتِ: رفٌّ دولارِيٌّ في مجموعٍ ليرِيٍّ يُولّدُ ثروةً من فرقِ
  // السعرين، فتُجمَعُ كلُّ عملةٍ على حدةٍ ويُعلَنُ الرفُّ الذي لم يُقيَّم.
  const totals = rows.reduce(
    (acc, w) => ({ units: acc.units + w.totalUnits }),
    { units: 0 },
  );
  const valueByCurrency = Object.values(
    rows.reduce<Record<string, { currency: string; total: number }>>((acc, w) => {
      const currency = (w.stockValueCurrency || '').toUpperCase();
      if (!currency) return acc;
      const row = acc[currency] || (acc[currency] = { currency, total: 0 });
      row.total += Number(w.stockValue) || 0;
      return acc;
    }, {}),
  ).sort((a, b) => a.currency.localeCompare(b.currency));
  const unvalued = rows.filter((w) => !w.stockValueCurrency && w.productCount > 0).length;

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
        <Box>
          <Typography variant="h4" fontWeight={700}>المستودعات</Typography>
          <Typography variant="body2" color="text.secondary">
            الرصيد يُقرأ من سجل الحركة — لا يوجد «تعديل رصيد» في هذه الشاشة.
          </Typography>
        </Box>
        <Box display="flex" gap={1}>
          <IconButton onClick={load}><RefreshIcon /></IconButton>
          {canManage && (
            <Button variant="contained" startIcon={<Add />} onClick={openCreate}>مستودع جديد</Button>
          )}
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Grid container spacing={2} mb={3}>
        <Grid item xs={12} sm={4}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'primary.main', color: 'primary.contrastText' }}>
            <Typography variant="body2">عدد المستودعات</Typography>
            <Typography variant="h5">{rows.length}</Typography>
          </Paper>
        </Grid>
        <Grid item xs={12} sm={4}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'secondary.main', color: 'secondary.contrastText' }}>
            <Typography variant="body2">الوحدات على الرفوف</Typography>
            <Typography variant="h5">{totals.units.toLocaleString()}</Typography>
          </Paper>
        </Grid>
        <Grid item xs={12} sm={4}>
          <Paper sx={{ p: 2, textAlign: 'center', bgcolor: 'success.main', color: 'success.contrastText' }}>
            <Typography variant="body2">قيمة المخزون حسب العملة</Typography>
            <MoneyTotals rows={valueByCurrency} />
            {unvalued > 0 && (
              <Typography variant="caption" sx={{ display: 'block', mt: 0.5 }}>
                {`رفٌّ واحد أو ${unvalued} رفوفٌ مختلطةٌ لم تُقيَّم: لا سعر صرفٍ محفوظٍ لها.`}
              </Typography>
            )}
          </Paper>
        </Grid>
      </Grid>

      {loading ? (
        <Box textAlign="center" p={4}><CircularProgress /></Box>
      ) : rows.length === 0 ? (
        <Alert severity="info">لا مستودعات — أنشئ مستودعاً ثم رحّل الأرصدة من /api/stock/reconcile.</Alert>
      ) : (
        <Grid container spacing={2}>
          {rows.map((w) => (
            <Grid item xs={12} sm={6} md={4} key={w.id}>
              <Card sx={{
                borderRadius: 3, height: '100%',
                border: w.isMain ? 2 : 0, borderColor: 'primary.main',
                opacity: w.isActive ? 1 : 0.6,
              }}>
                <CardContent>
                  <Box display="flex" alignItems="center" gap={1} mb={1}>
                    <WarehouseIcon color={w.isActive ? 'primary' : 'disabled'} />
                    <Typography fontWeight={700} noWrap title={w.name}>{w.name}</Typography>
                    {w.isMain && <Chip size="small" color="primary" label="رئيسي" />}
                    {!w.isActive && <Chip size="small" label="معطّل" />}
                    <Box flexGrow={1} />
                    {canManage && !w.isMain && (
                      <Box>
                        <IconButton size="small" onClick={() => openEdit(w)}><EditIcon fontSize="small" /></IconButton>
                        <Tooltip title="يُعطَّل بدل الحذف إن كانت له حركة">
                          <IconButton size="small" color="error" onClick={() => remove(w)}>
                            <DeleteIcon fontSize="small" />
                          </IconButton>
                        </Tooltip>
                      </Box>
                    )}
                    {canManage && w.isMain && (
                      <IconButton size="small" onClick={() => openEdit(w)}><EditIcon fontSize="small" /></IconButton>
                    )}
                  </Box>
                  <Typography variant="caption" color="text.secondary" display="block">
                    {w.code}{w.branchName ? ` · ${w.branchName}` : ''}
                  </Typography>
                  <Box display="flex" gap={2} mt={1.5}>
                    <Box>
                      <Typography variant="caption" color="text.secondary">مواد</Typography>
                      <Typography fontWeight={700}>{w.productCount}</Typography>
                    </Box>
                    <Box>
                      <Typography variant="caption" color="text.secondary">وحدات</Typography>
                      <Typography fontWeight={700}>{w.totalUnits.toLocaleString()}</Typography>
                    </Box>
                    <Box>
                      <Typography variant="caption" color="text.secondary">بالقيمة</Typography>
                      <Typography fontWeight={700}>
                        {w.stockValueCurrency ? priced(w.stockValue, w.stockValueCurrency) : 'لم يُقيَّم'}
                      </Typography>
                    </Box>
                  </Box>
                  {w.notes && (
                    <Typography variant="body2" color="text.secondary" mt={1} noWrap title={w.notes}>{w.notes}</Typography>
                  )}
                </CardContent>
              </Card>
            </Grid>
          ))}
        </Grid>
      )}

      <Paper sx={{ p: 2, mt: 3, borderRadius: 3 }}>
        <Box display="flex" alignItems="center" gap={1}>
          <StorefrontIcon color="action" />
          <Typography variant="body2" color="text.secondary">
            كل فاتورة شراء أو بيع تحمل مستودعها، والتحويل بين مستودعين يُسجَّل بحركتين
            متقابلتين لا بتعديل الرقم — فلوحة الأرصدة في «أرصدة المستودعات».
          </Typography>
        </Box>
      </Paper>

      <Dialog open={open} onClose={() => setOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>{editing ? `تعديل: ${editing.name}` : 'مستودع جديد'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12} sm={5}>
              <TextField
                fullWidth label="الرمز *" value={form.code} disabled={!!editing}
                helperText={editing ? 'الرمز ثابت: الوثائق القديمة تشير به' : 'مثل MAIN أو BRANCH-1'}
                onChange={(e) => setForm({ ...form, code: e.target.value })}
              />
            </Grid>
            <Grid item xs={12} sm={7}>
              <TextField fullWidth label="الاسم *" value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth select label="الفرع" value={form.branchId}
                onChange={(e) => setForm({ ...form, branchId: e.target.value })}>
                <MenuItem value="">— بلا فرع —</MenuItem>
                {branches.map((b) => <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" multiline rows={2} value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
          </Grid>
          {!editing && (
            <Typography variant="caption" color="text.secondary" display="block" mt={1}>
              المستودع الرئيسي يُنشأ وحده عند أول إقلاع، وهو ملاذ الأرصدة القديمة التي لا مستودع لها.
            </Typography>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submit} disabled={busy}>
            {busy ? <CircularProgress size={22} /> : 'حفظ'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
