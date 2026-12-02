import { useEffect, useMemo, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, Chip, IconButton, MenuItem,
  Table, TableHead, TableRow, TableCell, TableBody, TableContainer, Dialog, DialogTitle,
  DialogContent, DialogActions, FormControlLabel, Switch, LinearProgress, Tooltip,
} from '@mui/material';
import {
  Add as AddIcon, Edit as EditIcon, Delete as DeleteIcon, Refresh as RefreshIcon,
  Hub as PointIcon,
} from '@mui/icons-material';
import { useNavigate } from 'react-router-dom';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';

const emptyForm: any = {
  name: '', towerSiteId: '', region: '', boxCount: '', isActive: true, notes: '',
};

const num = (v: any) => (v === '' || v == null ? null : Number(v));

/**
 * نقاط التوزيع — العلَبُ التي يُمدّ منها المشتركون. الشاشةُ تُدير الأسماء لأن
 * بطاقةَ المشترك تنتقي الاسم وحده: اسمٌ حرٌّ مكتوبٌ في كل فرعٍ بمعنى يترك
 * «نقطة 3» سؤالاً له جوابان، والفنيّ في الميدان يسأل بالنقطة لا بالمعرّف.
 */
export default function DistributionPoints() {
  const ask = useConfirm();
  const navigate = useNavigate();
  const [points, setPoints] = useState<any[]>([]);
  const [towers, setTowers] = useState<any[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [search, setSearch] = useState('');
  const [towerFilter, setTowerFilter] = useState('');
  const [editing, setEditing] = useState<any>(null);
  const [form, setForm] = useState<any>(emptyForm);
  const [saving, setSaving] = useState(false);

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get('/network/distribution-points', {
        params: { towerId: towerFilter || undefined, search: search || undefined },
      });
      setPoints(res.data?.data ?? []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل نقاط التوزيع');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, [towerFilter]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    api.get('/network/towers')
      // الأبراجُ في العمودِ مرشِّحٌ لا نتائجُ: فارغٌ لأنَّ الرحلةَ سقطتْ يبدو كأنَّ
      // لا أبراجَ في الشبكةِ، فيُترَكُ الفلترُ على «الكلِّ» ونقاطٌ تُعدَّلُ في غيرِ برجِها.
      .then((res) => { setTowers(res.data?.data ?? []); noteRead('الأبراج'); })
      .catch((err) => { noteUnread('الأبراج', err); setTowers([]); });
  }, []);

  const totals = useMemo(() => ({
    clients: points.reduce((s, p) => s + Number(p.clientCount || 0), 0),
    boxes: points.reduce((s, p) => s + Number(p.boxCount || 0), 0),
  }), [points]);

  const openCreate = () => {
    setForm(emptyForm);
    setEditing({ id: 0 });
  };

  const openEdit = (p: any) => {
    setForm({
      ...emptyForm,
      name: p.name ?? '',
      towerSiteId: p.towerSiteId ?? '',
      region: p.region ?? '',
      boxCount: p.boxCount ?? '',
      isActive: p.isActive !== false,
      notes: p.notes ?? '',
    });
    setEditing(p);
  };

  const save = async () => {
    if (!form.name.trim()) { setError('اسم النقطة مطلوب'); return; }
    setSaving(true);
    setError('');
    try {
      const payload = { ...form, towerSiteId: num(form.towerSiteId), boxCount: num(form.boxCount) ?? 0 };
      if (editing.id) await api.put(`/network/distribution-points/${editing.id}`, payload);
      else await api.post('/network/distribution-points', payload);
      setSuccess(editing.id ? 'تم تحديث النقطة' : 'تمت إضافة النقطة');
      setEditing(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    } finally {
      setSaving(false);
    }
  };

  const remove = async (p: any) => {
    if (Number(p.clientCount) > 0) {
      setError(`لا يمكن حذف «${p.name}»: عليها ${p.clientCount} من المشتركين — انقلهم إلى نقطة أخرى أولاً`);
      return;
    }
    if (!(await ask(`حذف نقطة التوزيع «${p.name}» من الجرد؟`))) return;
    try {
      await api.delete(`/network/distribution-points/${p.id}`);
      setSuccess('تم حذف النقطة');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  return (
    <Box sx={{ direction: 'rtl' }}>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h5" fontWeight={800}>نقاط التوزيع</Typography>
          <Typography variant="body2" color="text.secondary">
            العلَبُ التي يُمدّ منها المشتركون: اسمُ النقطة يظهر في بطاقة كل مشترك، ورقمُ العلبة يليه
          </Typography>
        </Box>
        <Box display="flex" gap={1}>
          <Button startIcon={<RefreshIcon />} onClick={load}>تحديث</Button>
          <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>نقطة جديدة</Button>
        </Box>
      </Box>

      {loading && <LinearProgress sx={{ mb: 2, borderRadius: 1 }} />}

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Grid container spacing={2} mb={2}>
        <Grid item xs={12} md={4}>
          <TextField
            fullWidth size="small" label="بحث" value={search}
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') load(); }}
          />
        </Grid>
        <Grid item xs={12} md={3}>
          <TextField fullWidth size="small" select label="البرج" value={towerFilter}
            onChange={(e) => setTowerFilter(e.target.value)}>
            <MenuItem value="">كل الأبراج</MenuItem>
            {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
          </TextField>
        </Grid>
        <Grid item xs={12} md={5}>
          <Paper variant="outlined" sx={{ p: 1.5, height: '100%', display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
            <Chip size="small" icon={<PointIcon />} label={`نقاط: ${points.length}`} />
            <Chip size="small" color="info" variant="outlined" label={`علب معدودة: ${totals.boxes}`} />
            <Chip size="small" color="success" variant="outlined" label={`مشتركون من علبة: ${totals.clients}`} />
          </Paper>
        </Grid>
      </Grid>

      <TableContainer component={Paper} variant="outlined">
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>النقطة</TableCell>
              <TableCell>البرج</TableCell>
              <TableCell>المنطقة</TableCell>
              <TableCell align="center">العلب</TableCell>
              <TableCell align="center">المشتركون</TableCell>
              <TableCell>الحالة</TableCell>
              <TableCell width={90} />
            </TableRow>
          </TableHead>
          <TableBody>
            {points.length === 0 && !loading && (
              <TableRow>
                <TableCell colSpan={7}>
                  <Typography variant="body2" color="text.secondary" sx={{ py: 2, textAlign: 'center' }}>
                    لا نقاط بعد — أضف أول نقطة توزيع ليُنتقى اسمها عند تسجيل المشترك
                  </Typography>
                </TableCell>
              </TableRow>
            )}
            {points.map((p) => (
              <TableRow key={p.id} hover>
                <TableCell>
                  <Typography fontWeight={700}>{p.name}</Typography>
                  {p.notes && <Typography variant="caption" color="text.secondary">{p.notes}</Typography>}
                </TableCell>
                <TableCell>
                  {p.towerName
                    ? (
                      <Tooltip title="تقرير البرج 360">
                        <Chip size="small" variant="outlined" label={p.towerName} onClick={() => navigate('/towers')} />
                      </Tooltip>
                    )
                    : <Typography variant="body2" color="text.secondary">—</Typography>}
                </TableCell>
                <TableCell>{p.region || '—'}</TableCell>
                <TableCell align="center">{Number(p.boxCount) > 0 ? p.boxCount : '—'}</TableCell>
                <TableCell align="center">
                  <Chip
                    size="small"
                    color={Number(p.clientCount) > 0 ? 'success' : 'default'}
                    label={p.clientCount ?? 0}
                    onClick={() => navigate('/clients')}
                  />
                </TableCell>
                <TableCell>
                  <Chip size="small" color={p.isActive ? 'success' : 'default'} label={p.isActive ? 'فعّالة' : 'موقوفة'} />
                </TableCell>
                <TableCell align="left">
                  <Tooltip title="تعديل النقطة">
                    <IconButton size="small" onClick={() => openEdit(p)}><EditIcon fontSize="small" /></IconButton>
                  </Tooltip>
                  <Tooltip title="حذف النقطة">
                    <IconButton size="small" color="error" onClick={() => remove(p)}><DeleteIcon fontSize="small" /></IconButton>
                  </Tooltip>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </TableContainer>

      <Dialog open={!!editing} onClose={() => setEditing(null)} maxWidth="sm" fullWidth>
        <DialogTitle>{editing?.id ? `تعديل «${editing.name}»` : 'نقطة توزيع جديدة'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0 }}>
            <Grid item xs={12}>
              <TextField
                fullWidth size="small" label="اسم النقطة *" value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })}
                helperText="كما يُنطق في الميدان — مثال: نقطة صحنايا — بلوك 3"
              />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth size="small" select label="البرج" value={form.towerSiteId}
                onChange={(e) => setForm({ ...form, towerSiteId: e.target.value })}
                helperText="اختياري — نقطةٌ قد تُمدّ من موزّع خارج الجرد">
                <MenuItem value="">— بدون برج —</MenuItem>
                {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}{t.code ? ` (${t.code})` : ''}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12} md={3}>
              <TextField fullWidth size="small" label="المنطقة" value={form.region}
                onChange={(e) => setForm({ ...form, region: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={3}>
              <TextField fullWidth size="small" type="number" label="عدد العلب" value={form.boxCount}
                onChange={(e) => setForm({ ...form, boxCount: e.target.value })}
                helperText="للتذكير فقط — لا يحدّ أرقام العلب" />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth size="small" label="ملاحظات" value={form.notes} multiline minRows={2}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <FormControlLabel
                control={<Switch checked={form.isActive} color="success"
                  onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />}
                label="نقطة عاملة — تظهر في منتقي بطاقة المشترك"
              />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setEditing(null)}>إلغاء</Button>
          <Button variant="contained" disabled={saving || !form.name.trim()} onClick={save}>
            {saving ? 'جاري الحفظ...' : 'حفظ'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
