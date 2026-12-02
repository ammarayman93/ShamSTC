import { useEffect, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress, Chip,
  Table, TableHead, TableRow, TableCell, TableBody, IconButton, Tabs, Tab,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, Switch,
  FormControlLabel, Tooltip, Divider,
} from '@mui/material';
import { Add, Refresh, Edit, Delete, Link, Business, LinkOff } from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';

interface Branch {
  id: number;
  code?: string;
  name: string;
  city?: string;
  area?: string;
  address?: string;
  phone?: string;
  manager?: string;
  isActive: boolean;
  notes?: string;
  clientCount: number;
  activeClientCount: number;
  towerCount: number;
}

interface CityRow {
  city: string;
  clients: number;
  towers: number;
  branches: number;
  needsBranch: boolean;
  variants: { raw: string; count: number }[];
}

const emptyForm = {
  name: '', code: '', city: '', area: '', address: '', phone: '', manager: '',
  notes: '', isActive: true,
};

export default function Branches() {
  const [tab, setTab] = useState(0);
  const [branches, setBranches] = useState<Branch[]>([]);
  const [cities, setCities] = useState<CityRow[]>([]);
  const [citySummary, setCitySummary] = useState({ clientsWithoutCity: 0, clientsWithoutBranch: 0 });
  const [towers, setTowers] = useState<any[]>([]);
  const [search, setSearch] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [formOpen, setFormOpen] = useState(false);
  const [editing, setEditing] = useState<Branch | null>(null);
  const [form, setForm] = useState(emptyForm);
  const [detail, setDetail] = useState<any>(null);
  const [assign, setAssign] = useState<Record<string, number>>({});
  const [addTower, setAddTower] = useState(0);

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/branches', { params: { search: search || undefined } });
      const data = res.data?.data ?? res.data ?? [];
      setBranches(Array.isArray(data) ? data : []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الفروع');
    } finally {
      setLoading(false);
    }
  };

  const loadCities = async () => {
    try {
      const res = await api.get('/branches/cities');
      const p = res.data?.data ?? {};
      setCities(p.rows ?? []);
      setCitySummary({
        clientsWithoutCity: p.clientsWithoutCity ?? 0,
        clientsWithoutBranch: p.clientsWithoutBranch ?? 0,
      });
      noteRead('المدن');
    } catch (err) {
      noteUnread('المدن', err);
      setCities([]);
    }
  };

  const loadTowers = async () => {
    try {
      const res = await api.get('/network/towers');
      const data = res.data?.data ?? res.data ?? [];
      setTowers(Array.isArray(data) ? data : []);
      noteRead('الأبراج');
    } catch (err) {
      noteUnread('الأبراج', err);
      setTowers([]);
    }
  };

  useEffect(() => {
    load();
    loadCities();
    loadTowers();
  }, []);

  const openCreate = () => {
    setEditing(null);
    setForm(emptyForm);
    setFormOpen(true);
  };

  const openEdit = (b: Branch) => {
    setEditing(b);
    setForm({
      name: b.name || '', code: b.code || '', city: b.city || '', area: b.area || '',
      address: b.address || '', phone: b.phone || '', manager: b.manager || '',
      notes: b.notes || '', isActive: b.isActive,
    });
    setFormOpen(true);
  };

  const submit = async () => {
    try {
      if (editing) await api.put(`/branches/${editing.id}`, form);
      else await api.post('/branches', form);
      setSuccess(editing ? 'تم تحديث الفرع' : 'تم إنشاء الفرع');
      setFormOpen(false);
      load();
      loadCities();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    }
  };

  const remove = async (b: Branch) => {
    try {
      await api.delete(`/branches/${b.id}`);
      setSuccess('تم حذف الفرع');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر حذف الفرع');
    }
  };

  const openDetail = async (b: Branch) => {
    setAddTower(0);
    try {
      const res = await api.get(`/branches/${b.id}`);
      setDetail(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الفرع');
    }
  };

  const linkCity = async (city: string) => {
    const branchId = assign[city];
    if (!branchId) {
      setError('اختر فرعاً للإلحاق به');
      return;
    }
    try {
      const res = await api.post(`/branches/${branchId}/link-clients`, { city });
      setSuccess(res.data?.message || 'تم الإلحاق');
      loadCities();
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الإلحاق');
    }
  };

  const moveTowers = async (towerIds: number[], unlink: boolean) => {
    if (!detail || towerIds.length === 0) return;
    try {
      const res = await api.post(`/branches/${detail.id}/link-towers`, { towerIds, unlink });
      setSuccess(res.data?.message || 'تم');
      const refreshed = await api.get(`/branches/${detail.id}`);
      setDetail(refreshed.data?.data ?? null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل نقل الأبراج');
    }
  };

  const multiCities = cities.filter((c) => c.variants.length > 1);

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Typography variant="h4" fontWeight={700}>الفروع والمدن</Typography>
        <Box display="flex" gap={1}>
          <Button variant="outlined" startIcon={<Refresh />} onClick={() => { load(); loadCities(); }}>تحديث</Button>
          <Button variant="contained" startIcon={<Add />} onClick={openCreate}>فرع جديد</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Grid container spacing={2} sx={{ mb: 2 }}>
        <Grid item xs={6} md={3}>
          <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
            <Typography variant="h4" fontWeight={800}>{branches.length}</Typography>
            <Typography variant="body2" color="text.secondary">الفروع</Typography>
          </Paper>
        </Grid>
        <Grid item xs={6} md={3}>
          <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
            <Typography variant="h4" fontWeight={800}>{branches.filter((b) => b.isActive).length}</Typography>
            <Typography variant="body2" color="text.secondary">فروع نشطة</Typography>
          </Paper>
        </Grid>
        <Grid item xs={6} md={3}>
          <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
            <Typography variant="h4" fontWeight={800} color={citySummary.clientsWithoutBranch ? 'warning.main' : 'success.main'}>
              {citySummary.clientsWithoutBranch}
            </Typography>
            <Typography variant="body2" color="text.secondary">عملاء بلا فرع</Typography>
          </Paper>
        </Grid>
        <Grid item xs={6} md={3}>
          <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
            <Typography variant="h4" fontWeight={800} color={multiCities.length ? 'warning.main' : 'success.main'}>
              {multiCities.length}
            </Typography>
            <Typography variant="body2" color="text.secondary">مدن بأكثر من صيغة</Typography>
          </Paper>
        </Grid>
      </Grid>

      <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
        <Tab label="الفروع" />
        <Tab label="المدن" />
      </Tabs>

      {tab === 0 && (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
          <TextField
            size="small" label="بحث" value={search} sx={{ mb: 2, minWidth: 260 }}
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter') load(); }}
          />
          {loading ? (
            <Box textAlign="center" p={4}><CircularProgress /></Box>
          ) : branches.length === 0 ? (
            <Typography color="text.secondary" textAlign="center" py={4}>
              لا فروع مسجّلة — ابدأ بـ «فرع جديد»، ثم الحق عملاء المدينة من تبويب المدن.
            </Typography>
          ) : (
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>الفرع</TableCell>
                  <TableCell>الرمز</TableCell>
                  <TableCell>المدينة</TableCell>
                  <TableCell>المدير</TableCell>
                  <TableCell align="right">العملاء</TableCell>
                  <TableCell align="right">الأبراج</TableCell>
                  <TableCell>الحالة</TableCell>
                  <TableCell align="right">إجراءات</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {branches.map((b) => (
                  <TableRow key={b.id} hover>
                    <TableCell>
                      <Typography fontWeight={700}>{b.name}</Typography>
                      {b.area && <Typography variant="caption" color="text.secondary">{b.area}</Typography>}
                    </TableCell>
                    <TableCell>{b.code || '—'}</TableCell>
                    <TableCell>{b.city || '—'}</TableCell>
                    <TableCell>{b.manager || '—'}</TableCell>
                    <TableCell align="right">
                      <Tooltip title={`${b.activeClientCount} نشط من ${b.clientCount}`}>
                        <span>
                          <Chip size="small" label={`${b.clientCount}`}
                            color={b.clientCount > 0 ? 'primary' : 'default'}
                            onClick={() => openDetail(b)} />
                        </span>
                      </Tooltip>
                    </TableCell>
                    <TableCell align="right">{b.towerCount}</TableCell>
                    <TableCell>
                      <Chip size="small" label={b.isActive ? 'نشط' : 'معطّل'}
                        color={b.isActive ? 'success' : 'default'} />
                    </TableCell>
                    <TableCell align="right">
                      <IconButton size="small" onClick={() => openDetail(b)} title="تفاصيل"><Business /></IconButton>
                      <IconButton size="small" onClick={() => openEdit(b)} title="تحرير"><Edit /></IconButton>
                      <IconButton size="small" color="error" onClick={() => remove(b)} title="حذف"><Delete /></IconButton>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </Paper>
      )}

      {tab === 1 && (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
          <Alert severity="info" sx={{ mb: 2 }}>
            أسماء المدن في سجل العملاء نصٌّ حرّ. الصف الواحد مدينةٌ واحدة بعد توحيد المسافات
            وحالة الأحرف، والصيغ تحتها كما كُتبت — الدمج بين «دمشق» و«دمشق القديمة» قرارٌ بشري.
            {citySummary.clientsWithoutCity > 0 && ` ${citySummary.clientsWithoutCity} عميل بلا مدينة إطلاقاً.`}
          </Alert>
          {cities.length === 0 ? (
            <Typography color="text.secondary" textAlign="center" py={4}>لا مدن مسجّلة بعد</Typography>
          ) : (
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>المدينة</TableCell>
                  <TableCell align="right">عملاء</TableCell>
                  <TableCell align="right">أبراج</TableCell>
                  <TableCell align="right">فروع</TableCell>
                  <TableCell>الصيغ المكتوبة</TableCell>
                  <TableCell>إلحاق بفرع</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {cities.map((c) => (
                  <TableRow key={c.city} hover>
                    <TableCell sx={{ fontWeight: 700 }}>{c.city}</TableCell>
                    <TableCell align="right">{c.clients}</TableCell>
                    <TableCell align="right">{c.towers}</TableCell>
                    <TableCell align="right">
                      <Chip size="small" label={c.branches}
                        color={c.branches > 0 ? 'success' : (c.needsBranch ? 'warning' : 'default')} />
                    </TableCell>
                    <TableCell>
                      {c.variants.map((v) => (
                        <Chip key={v.raw} size="small" sx={{ ml: 0.5, mb: 0.5 }}
                          variant={c.variants.length > 1 ? 'outlined' : 'filled'}
                          label={`${v.raw || '—'} (${v.count})`} />
                      ))}
                    </TableCell>
                    <TableCell>
                      <Box display="flex" gap={1} alignItems="center">
                        <TextField select size="small" value={assign[c.city] ?? ''} sx={{ minWidth: 150 }}
                          onChange={(e) => setAssign({ ...assign, [c.city]: Number(e.target.value) })}>
                          {branches.filter((b) => b.isActive).map((b) => (
                            <MenuItem key={b.id} value={b.id}>{b.name}</MenuItem>
                          ))}
                        </TextField>
                        <Button size="small" variant="outlined" startIcon={<Link />}
                          onClick={() => linkCity(c.city)}>إلحاق</Button>
                      </Box>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </Paper>
      )}

      <Dialog open={formOpen} onClose={() => setFormOpen(false)} maxWidth="sm" fullWidth>
        <DialogTitle>{editing ? 'تحرير الفرع' : 'فرع جديد'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12} sm={8}>
              <TextField fullWidth required label="اسم الفرع" value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={4}>
              <TextField fullWidth label="الرمز" value={form.code}
                helperText="فريد، يُحفظ أحرفاً لاتينية كبيرة"
                onChange={(e) => setForm({ ...form, code: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth label="المدينة" value={form.city}
                onChange={(e) => setForm({ ...form, city: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth label="الحي/المنطقة" value={form.area}
                onChange={(e) => setForm({ ...form, area: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="العنوان" value={form.address}
                onChange={(e) => setForm({ ...form, address: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth label="الهاتف" value={form.phone}
                onChange={(e) => setForm({ ...form, phone: e.target.value })} />
            </Grid>
            <Grid item xs={12} sm={6}>
              <TextField fullWidth label="مدير الفرع" value={form.manager}
                onChange={(e) => setForm({ ...form, manager: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth multiline minRows={2} label="ملاحظات" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <FormControlLabel
                control={<Switch checked={form.isActive}
                  onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />}
                label="فرع نشط"
              />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setFormOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={submit} disabled={!form.name.trim()}>حفظ</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!detail} onClose={() => setDetail(null)} maxWidth="md" fullWidth>
        <DialogTitle>
          {detail?.name}
          {detail?.code && <Chip size="small" sx={{ ml: 1 }} label={detail.code} />}
        </DialogTitle>
        <DialogContent>
          <Grid container spacing={1} sx={{ mb: 1 }}>
            <Grid item xs={6} sm={3}><Typography variant="caption" color="text.secondary">المدينة</Typography>
              <Typography>{detail?.city || '—'}</Typography></Grid>
            <Grid item xs={6} sm={3}><Typography variant="caption" color="text.secondary">المدير</Typography>
              <Typography>{detail?.manager || '—'}</Typography></Grid>
            <Grid item xs={6} sm={3}><Typography variant="caption" color="text.secondary">الهاتف</Typography>
              <Typography>{detail?.phone || '—'}</Typography></Grid>
            <Grid item xs={6} sm={3}><Typography variant="caption" color="text.secondary">الحالة</Typography>
              <Typography>{detail?.isActive ? 'نشط' : 'معطّل'}</Typography></Grid>
          </Grid>

          <Divider sx={{ my: 1 }} />
          <Box display="flex" justifyContent="space-between" alignItems="center">
            <Typography variant="h6">الأبراج ({detail?.towers?.length ?? 0})</Typography>
            <Box display="flex" gap={1} alignItems="center">
              <TextField select size="small" label="أضف برجاً" value={addTower} sx={{ minWidth: 180 }}
                onChange={(e) => setAddTower(Number(e.target.value))}>
                {(towers || []).filter((t) => !(detail?.towers ?? []).some((d: any) => d.id === t.id)).map((t) => (
                  <MenuItem key={t.id} value={t.id}>{t.name}{t.region ? ` — ${t.region}` : ''}</MenuItem>
                ))}
              </TextField>
              <Button size="small" variant="outlined" disabled={!addTower}
                onClick={() => moveTowers([addTower], false)}>إلحاق</Button>
            </Box>
          </Box>
          <Table size="small" sx={{ mb: 2 }}>
            <TableBody>
              {(detail?.towers ?? []).length === 0 ? (
                <TableRow><TableCell align="center">لا أبراج ملحقَة بالفرع</TableCell></TableRow>
              ) : (detail?.towers ?? []).map((t: any) => (
                <TableRow key={t.id}>
                  <TableCell>{t.name}</TableCell>
                  <TableCell>{t.code || '—'}</TableCell>
                  <TableCell>{t.region || '—'}</TableCell>
                  <TableCell align="right">
                    <IconButton size="small" title="فصل عن الفرع"
                      onClick={() => moveTowers([t.id], true)}><LinkOff /></IconButton>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>

          <Divider sx={{ my: 1 }} />
          <Typography variant="h6" gutterBottom>
            العملاء ({detail?.clients?.length ?? 0}{(detail?.clientCount ?? 0) > (detail?.clients?.length ?? 0) ? ' من أحدث 200' : ''})
          </Typography>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الاسم</TableCell>
                <TableCell>الهاتف</TableCell>
                <TableCell>المدينة</TableCell>
                <TableCell>الحالة</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {(detail?.clients ?? []).length === 0 ? (
                <TableRow><TableCell colSpan={4} align="center">لا عملاء ملحقين بهذا الفرع</TableCell></TableRow>
              ) : (detail?.clients ?? []).slice(0, 25).map((c: any) => (
                <TableRow key={c.id}>
                  <TableCell>{c.fullName}</TableCell>
                  <TableCell>{c.phone || '—'}</TableCell>
                  <TableCell>{c.city || '—'}</TableCell>
                  <TableCell>
                    <Chip size="small" label={c.status === 'Active' ? 'نشط' : 'موقوف'}
                      color={c.status === 'Active' ? 'success' : 'default'} />
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setDetail(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
