import { useEffect, useMemo, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import {
  Alert, Box, Button, Chip, CircularProgress, Collapse, Dialog, DialogActions, DialogContent,
  DialogTitle, Divider, FormControlLabel, Grid, IconButton, InputAdornment, LinearProgress,
  MenuItem, Paper, Switch, Table, TableBody, TableCell, TableHead, TableRow, TextField,
  Tooltip, Typography,
} from '@mui/material';
import {
  Add as AddIcon, Bolt as PowerIcon, CellTower as AirIcon, Close as CloseIcon, Delete as DeleteIcon,
  Edit as EditIcon, Info as InfoIcon, PlayArrow as ReadIcon, Radar as RadioIcon, Refresh as RefreshIcon,
  Save as SaveIcon, Tune as TuneIcon, Visibility as PreviewIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';

const VENDORS = ['MikroTik', 'Ubiquiti', 'Mimosa', 'Cambium', 'TaRdya', 'Generic'];
const ROLES = [{ value: 'Unknown', label: 'لم يُحدّد' }, { value: 'Transmitter', label: 'مرسِل' }, { value: 'Receiver', label: 'مستقبِل' }];
const KINDS = ['Unknown', 'PtP', 'Sector', 'Omni', 'CPE', 'Dish'];
const CATEGORIES = [
  { value: 'all', label: 'كل الأجهزة' },
  { value: 'ptp', label: 'PTP' },
  { value: 'transmitters', label: 'المرسِلات' },
  { value: 'receivers', label: 'المستقبِلات' },
];
const LIFECYCLES = [
  { value: 'Approved', label: 'معتمد' },
  { value: 'Pending', label: 'قيد المراجعة' },
  { value: 'Rejected', label: 'مرفوض' },
];
const LIFECYCLE_LABEL: Record<string, string> = {
  Approved: 'معتمد', Pending: 'قيد المراجعة', Rejected: 'مرفوض',
};
const STATUS_COLOR: Record<string, 'default' | 'success' | 'error' | 'warning' | 'info'> = {
  Online: 'success', Unreachable: 'error', Rejected: 'warning', Unknown: 'info', NeedsConfig: 'warning',
};
const STATUS_LABEL: Record<string, string> = {
  Online: 'حيّ', Unreachable: 'تعذّر الوصول', Rejected: 'رُفض الدخول', Unknown: 'لم تُقرأ', NeedsConfig: 'يلزم إعداد الوصول',
};

const emptyCard: any = {
  name: '', vendor: 'MikroTik', role: 'Transmitter', kind: 'PtP', model: '', serialNumber: '',
  macAddress: '', managementIp: '', port: '', useTls: false, username: '', password: '',
  radioName: '', templateId: '', towerSiteId: '', clientId: '', notes: '',
  parentDeviceId: '', lifecycle: 'Approved',
};

const emptySettings: any = {
  radioEnabled: '', frequencyMHz: '', channelWidthMHz: '', txPowerDbm: '', ssid: '',
  mode: '', polarity: '', guardInterval: '',
};

const num = (v: any) => (v === '' || v == null ? null : Number(v));
const when = (v?: string) => (v ? new Date(v).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');

// المنفذُ وTLS وجهٌ واحدٌ لا خانيتانِ مستقلّتانِ: httpsٌ على 80 وhttpٌ على 443
// يُخرجانِ «تعذّرَ الوصول» على علبةٍ حيّةٍ — فالشاشةُ تقولُها قبلَ الحفظِ لا بعدَهُ.
export const tlsClash = (port: any, useTls: any): string => {
  const p = String(port ?? '').trim();
  if (!p) return '';
  if (useTls && p === '80') return 'المنفذُ 80 يقدّم صفحةً بلا TLS — أطفئ TLS أو اجعل المنفذ 443';
  if (!useTls && p === '443') return 'المنفذُ 443 يعملُ بـ TLS عادةً — فعّل TLS أو اجعل المنفذ 80';
  return '';
};

export default function RadioDevices() {
  const ask = useConfirm();
  // عمقُ الرابط من شاشة البرج: /radios?towerId=7 يفتح السجل على أجهزة ذلك البرج وحده.
  const [params] = useSearchParams();
  const [radios, setRadios] = useState<any[]>([]);
  const [towers, setTowers] = useState<any[]>([]);
  const [clients, setClients] = useState<any[]>([]);
  const [templates, setTemplates] = useState<any[]>([]);
  const [gate, setGate] = useState<any>({ controlEnabled: false, drivers: [] });
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(0);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [search, setSearch] = useState('');
  // التصفيةُ تجري على الكتابة لا على زرّ الإدخال وحده — شاشات هذا التطبيق كلها
  // تُصفّي بأول حرفٍ، والراديو قائمةٌ صغيرة تُحجم بالبحث. تسبقها ثلاثمئة
  // مللي ثانية كي لا يُدفع نداءٌ لكل keystroke.
  const [q, setQ] = useState('');
  const [towerFilter, setTowerFilter] = useState(params.get('towerId') || '');
  const [vendorFilter, setVendorFilter] = useState('');
  const [modelFilter, setModelFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [lifecycleFilter, setLifecycleFilter] = useState('');
  const [ipFilter, setIpFilter] = useState('');
  const [category, setCategory] = useState(params.get('category') || 'all');
  const [meta, setMeta] = useState<any>({ vendors: [], models: [], statuses: [], kinds: [], roles: [], lifecycles: [] });
  const [transmitters, setTransmitters] = useState<any[]>([]);
  const [refreshRows, setRefreshRows] = useState<any[] | null>(null);

  const [detail, setDetail] = useState<any>(null);
  const [detailLoading, setDetailLoading] = useState(false);

  const [card, setCard] = useState<any>(null);
  const [form, setForm] = useState<any>(emptyCard);
  const [clearSecret, setClearSecret] = useState(false);
  const [saving, setSaving] = useState(false);

  const [panel, setPanel] = useState<any>(null);
  const [desired, setDesired] = useState<any>(emptySettings);
  const [preview, setPreview] = useState<any>(null);
  const [working, setWorking] = useState(false);

  const [tplDialog, setTplDialog] = useState<any>(null);

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get('/radios', {
        params: {
          towerId: towerFilter || undefined, vendor: vendorFilter || undefined,
          model: modelFilter || undefined,
          status: statusFilter || undefined, search: q || undefined,
          lifecycle: lifecycleFilter || undefined,
          ipRange: ipFilter.trim() || undefined,
          category: category && category !== 'all' ? category : undefined,
        },
      });
      setRadios(res.data?.data ?? []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل أجهزة الراديو');
    } finally {
      setLoading(false);
    }
  };

  const loadGate = async () => {
    try {
      const res = await api.get('/radios/gate');
      setGate(res.data?.data ?? { controlEnabled: false, drivers: [] });
    } catch { /* البوابة تُقرأ من الردّ نفسه إن فشل سببها */ }
  };

  const loadRefs = async () => {
    const [t, c, tpl, m, tx] = await Promise.all([
      api.get('/network/towers')
        .then((r) => { noteRead('الأبراج'); return r; })
        .catch((err) => { noteUnread('الأبراج', err); return null; }),
      // خفيفٌ متعمّد: /clients يدفع ثقل جدول كامل ويسقفه بمئتَي صفّ، فيظنّ الموظف
      // أن لا غير ويُعيد خلق المكرَّر. options يعطي كل الدفتر بأربع خانات.
      api.get('/clients/options')
        .then((r) => { noteRead('المشتركون'); return r; })
        .catch((err) => { noteUnread('المشتركون', err); return null; }),
      api.get('/radios/templates')
        .then((r) => { noteRead('قوالب الراديو'); return r; })
        .catch((err) => { noteUnread('قوالب الراديو', err); return null; }),
      api.get('/radios/meta')
        .then((r) => r?.data?.data ?? null)
        .catch(() => null),
      api.get('/radios', { params: { category: 'transmitters' } })
        .then((r) => r?.data?.data ?? [])
        .catch(() => []),
    ]);
    setTowers(t?.data?.data ?? []);
    setClients((c?.data?.data ?? []).map((x: any) => ({ id: x.id, fullName: x.fullName })));
    setTemplates(tpl?.data?.data ?? []);
    setMeta(m && typeof m === 'object' && !Array.isArray(m)
      ? { vendors: m.vendors ?? [], models: m.models ?? [], statuses: m.statuses ?? [], kinds: m.kinds ?? [], roles: m.roles ?? [], lifecycles: m.lifecycles ?? [] }
      : { vendors: [], models: [], statuses: [], kinds: [], roles: [], lifecycles: [] });
    setTransmitters(Array.isArray(tx) ? tx : []);
  };

  useEffect(() => {
    const t = setTimeout(() => setQ(search.trim()), 300);
    return () => clearTimeout(t);
  }, [search]);

  useEffect(() => { load(); }, [towerFilter, vendorFilter, modelFilter, statusFilter, lifecycleFilter, ipFilter, category, q]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { loadGate(); loadRefs(); }, []);

  const counts = useMemo(() => radios.reduce((a: any, r) => {
    a[r.status] = (a[r.status] || 0) + 1;
    return a;
  }, {} as Record<string, number>), [radios]);

  // ==== البطاقة ====

  const openCreate = () => { setForm(emptyCard); setClearSecret(false); setCard({ id: 0 }); };

  const openEdit = (r: any) => {
    setForm({
      ...emptyCard,
      ...Object.fromEntries(Object.keys(emptyCard).map((k) => [k, r[k] ?? emptyCard[k]])),
      password: '',
      towerSiteId: r.towerSiteId ?? '', clientId: r.clientId ?? '', templateId: r.templateId ?? '',
      parentDeviceId: r.parentDeviceId ?? '',
      lifecycle: r.lifecycle || 'Approved',
      port: r.port ?? '',
    });
    setClearSecret(false);
    setCard(r);
  };

  const openDetail = async (r: any) => {
    setDetailLoading(true);
    setError('');
    try {
      const res = await api.get(`/radios/${r.id}/detail`);
      setDetail(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل تفاصيل الجهاز');
    } finally {
      setDetailLoading(false);
    }
  };

  const saveCard = async () => {
    if (!form.name.trim()) { setError('اسم الجهاز مطلوب'); return; }
    const clash = tlsClash(form.port, form.useTls);
    if (clash) return;   // الحقلُ نفسُهُ يقولُ السببَ تحتَه: لا حاجةَ لصرخةٍ ثانيةٍ أعلى النموذجِ
    setSaving(true);
    setError('');
    const payload = {
      ...form,
      port: num(form.port),
      // السرُّ كتابةٌ فقط: null = لا تغيير، "" = حذف ما هو محفوظ
      password: clearSecret ? '' : (form.password || null),
      towerSiteId: num(form.towerSiteId), clientId: num(form.clientId), templateId: num(form.templateId),
      parentDeviceId: form.role === 'Receiver' ? num(form.parentDeviceId) : null,
      lifecycle: form.lifecycle || null,
    };
    try {
      if (card.id) await api.put(`/radios/${card.id}`, payload);
      else await api.post('/radios', payload);
      setSuccess(card.id ? 'تم تحديث البطاقة' : 'أُضيف جهاز الراديو');
      setCard(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    } finally {
      setSaving(false);
    }
  };

  const removeCard = async (r: any) => {
    if (!(await ask(`حذف بطاقة «${r.name}» من السجل؟\nالجهازُ على البرج لن يُمسّ.`))) return;
    try {
      await api.delete(`/radios/${r.id}`);
      setSuccess('حُذفت البطاقة');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  // ==== القراءة والتحكم ====

  const readOne = async (r: any) => {
    setBusy(r.id);
    setError('');
    try {
      const res = await api.post(`/radios/${r.id}/read`);
      const fresh = res.data?.data;
      if (fresh) {
        setRadios((list) => list.map((x) => (x.id === fresh.id ? fresh : x)));
        setPanel((p: any) => (p && p.id === fresh.id ? fresh : p));
      }
      setSuccess(`قُرئت إعدادات ${fresh?.name || r.name}`);
    } catch (e: any) {
      // «load» تُصفّر الخطأ في أول سطرٍ لها: لو سبق setError لَمَا قرأ أحدٌ
      // سبب السقوط، وبقيت البطاقة «Unreachable» بلا تفسير.
      load();
      setError(e.response?.data?.message || 'تعذّرت قراءة الجهاز');
    } finally {
      setBusy(0);
    }
  };

  const refreshAll = async () => {
    setBusy(-1);
    setError('');
    try {
      const res = await api.post('/radios/refresh', null, {
        params: { towerId: towerFilter || undefined, search: q || undefined },
      });
      setRefreshRows(res.data?.data ?? []);
      setSuccess(res.data?.message || 'انتهت الجولة');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التحديث الشامل');
    } finally {
      setBusy(0);
    }
  };

  const openPanel = (r: any) => {
    setPanel(r);
    setDesired(emptySettings);
    setPreview(null);
    setError('');
  };

  const doPreview = async () => {
    setWorking(true);
    setError('');
    setPreview(null);
    try {
      const res = await api.post(`/radios/${panel.id}/preview`, toSettings(desired));
      setPreview(res.data?.data);
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّرت المعاينة');
    } finally {
      setWorking(false);
    }
  };

  const doApply = async () => {
    const changed = (preview?.rows ?? []).filter((r: any) => r.changed);
    const accepted = await ask(
      `تنفيذ على «${panel.name}» (${panel.managementIp})؟\n`
      + changed.map((r: any) => `${r.label}: ${r.current} ← ${r.desired}`).join('\n')
      + (preview?.warning ? `\n\n${preview.warning}` : ''),
      { danger: changed.some((r: any) => r.field === 'radioEnabled' && r.desired === 'مفصول'), confirmText: 'نفّذ على الهواء' },
    );
    if (!accepted) return;

    setWorking(true);
    setError('');
    try {
      const res = await api.post(`/radios/${panel.id}/apply`, toSettings(desired), { params: { confirm: true } });
      setPanel(res.data?.data);
      setDesired(emptySettings);
      setPreview(null);
      setSuccess('نُفِّذت الإعدادات — والقيم المعروضة ما قرأه البرنامج من الجهاز بعدها');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التنفيذ');
    } finally {
      setWorking(false);
    }
  };

  const setPower = async (enabled: boolean) => {
    const accepted = await ask(
      enabled
        ? `وصل الراديو على «${panel.name}»؟`
        : `فصل الراديو عن «${panel.name}»؟\nسيفقد كل مشتركٍ خلف هذه العلبة الخدمة حتى تُعاد الوصل.`,
      { danger: !enabled, confirmText: enabled ? 'وصل' : 'فصل' },
    );
    if (!accepted) return;

    setWorking(true);
    setError('');
    try {
      const res = await api.post(`/radios/${panel.id}/power`, null, { params: { enabled, confirm: true } });
      setPanel(res.data?.data);
      setSuccess(enabled ? 'وُصل الراديو' : 'فُصل الراديو');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الأمر');
    } finally {
      setWorking(false);
    }
  };

  // ==== القوالب ====

  const saveTemplate = async () => {
    setWorking(true);
    setError('');
    try {
      if (tplDialog.id) await api.put(`/radios/templates/${tplDialog.id}`, tplDialog);
      else await api.post('/radios/templates', tplDialog);
      setSuccess('حُفظ القالب');
      setTplDialog(null);
      loadRefs();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل حفظ القالب');
    } finally {
      setWorking(false);
    }
  };

  const toSettings = (d: any) => ({
    radioEnabled: d.radioEnabled === '' ? null : d.radioEnabled === 'on',
    frequencyMHz: num(d.frequencyMHz),
    channelWidthMHz: num(d.channelWidthMHz),
    txPowerDbm: num(d.txPowerDbm),
    ssid: d.ssid || null,
    mode: d.mode || null,
    polarity: d.polarity || null,
    guardInterval: d.guardInterval || null,
  });

  const valueOf = (v: any) => (v == null ? '—' : String(v));

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" fontWeight={700} display="flex" alignItems="center" gap={1}>
            <RadioIcon color="action" /> أجهزة الراديو
          </Typography>
          <Typography variant="body2" color="text.secondary">
            المرسلات والمستقبلات على الأبراج: قراءةٌ حيّة، وتغيير ترددٍ وقدرةٍ ووصلٍ وفصل من داخل البرنامج
          </Typography>
        </Box>
        <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
          <TextField size="small" placeholder="بحث بالاسم أو IP أو الموديل" value={search}
            onChange={(e) => setSearch(e.target.value)} onKeyDown={(e) => e.key === 'Enter' && load()} />
          <IconButton onClick={load} aria-label="إعادة تحميل القائمة"><RefreshIcon /></IconButton>
          <Button variant="outlined" startIcon={busy === -1 ? <CircularProgress size={16} /> : <RefreshIcon />}
            disabled={busy !== 0} onClick={refreshAll}>تحديث الكل</Button>
          <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>جهاز جديد</Button>
        </Box>
      </Box>

      {!gate.controlEnabled && (
        <Alert severity="info" sx={{ mb: 2 }}>
          القراءةُ عاملة، والكتابة على الهواء مغلقة (Radio:Control:Enabled=false).
          للتعديل وقت الصيانة فعّل المفتاح من البيئة ثم أطفئه بعده.
        </Alert>
      )}
      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Box display="flex" gap={1} mb={1.5} flexWrap="wrap" alignItems="center">
        {CATEGORIES.map((c) => (
          <Chip key={c.value} label={c.label} clickable
            color={category === c.value ? 'primary' : 'default'}
            variant={category === c.value ? 'filled' : 'outlined'}
            onClick={() => setCategory(c.value)} />
        ))}
      </Box>

      <Box display="flex" gap={1} mb={2} flexWrap="wrap">
        {['', ...Object.keys(STATUS_COLOR)].map((s) => (
          <Chip key={s || 'all'} label={s ? `${STATUS_LABEL[s] ?? s} ${counts[s] || 0}` : `الكل ${radios.length}`}
            color={STATUS_COLOR[s] || 'primary'}
            variant={statusFilter === s ? 'filled' : 'outlined'} onClick={() => setStatusFilter(s)} />
        ))}
        <TextField select size="small" label="البرج" value={towerFilter} sx={{ minWidth: 160 }}
          InputLabelProps={{ shrink: true }}
          onChange={(e) => setTowerFilter(e.target.value)}>
          <MenuItem value="">كل الأبراج</MenuItem>
          {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
        </TextField>
        <TextField select size="small" label="الشركة" value={vendorFilter} sx={{ minWidth: 140 }}
          InputLabelProps={{ shrink: true }}
          onChange={(e) => setVendorFilter(e.target.value)}>
          <MenuItem value="">كل الشركات</MenuItem>
          {(meta.vendors.length ? meta.vendors : VENDORS).map((v: string) => <MenuItem key={v} value={v}>{v}</MenuItem>)}
        </TextField>
        <TextField select size="small" label="الموديل" value={modelFilter} sx={{ minWidth: 150 }}
          InputLabelProps={{ shrink: true }}
          onChange={(e) => setModelFilter(e.target.value)}>
          <MenuItem value="">كل الموديلات</MenuItem>
          {(meta.models || []).map((m: string) => <MenuItem key={m} value={m}>{m}</MenuItem>)}
        </TextField>
        <TextField select size="small" label="الاعتماد" value={lifecycleFilter} sx={{ minWidth: 140 }}
          InputLabelProps={{ shrink: true }}
          onChange={(e) => setLifecycleFilter(e.target.value)}>
          <MenuItem value="">كل حالات الاعتماد</MenuItem>
          {LIFECYCLES.map((l) => <MenuItem key={l.value} value={l.value}>{l.label}</MenuItem>)}
        </TextField>
        <TextField size="small" label="نطاق IP" value={ipFilter} sx={{ minWidth: 190 }}
          placeholder="10.0.0.0/24 أو 10.0.0.1-10.0.0.50"
          InputLabelProps={{ shrink: true }}
          onChange={(e) => setIpFilter(e.target.value)} />
        <Button size="small" variant="text" startIcon={<SaveIcon />}
          onClick={() => setTplDialog({ id: 0, name: '', description: '', loginPath: '/login', loginBody: '{"username":"${user}","password":"${pass}"}', readPath: '/', writeVerb: 'POST', writePath: '', writeBody: '', enablePath: '', disablePath: '', fieldMap: '{}', isActive: true })}>
          قوالب الأوامر ({templates.length})
        </Button>
      </Box>

      {refreshRows && (
        <Paper variant="outlined" sx={{ p: 1.5, mb: 2, borderRadius: 2 }}>
          <Box display="flex" justifyContent="space-between" alignItems="center">
            <Typography variant="subtitle2">نتيجة جولة التحديث ({refreshRows.filter((r) => r.ok).length} من {refreshRows.length})</Typography>
            <IconButton size="small" aria-label="إغلاق نتيجة الجولة" onClick={() => setRefreshRows(null)}><CloseIcon fontSize="small" /></IconButton>
          </Box>
          {refreshRows.filter((r) => !r.ok).slice(0, 8).map((r) => (
            <Typography key={r.id} variant="caption" display="block" color="error.main">
              {r.name} — {r.message}
            </Typography>
          ))}
          {refreshRows.every((r) => r.ok) && (
            <Typography variant="caption" color="text.secondary">كل العلَب أجابت في هذه الجولة.</Typography>
          )}
        </Paper>
      )}

      <Paper sx={{ borderRadius: 3 }}>
        {loading ? <Box p={4}><LinearProgress /></Box> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الجهاز</TableCell>
                <TableCell>الدخول</TableCell>
                <TableCell>الراديو</TableCell>
                <TableCell align="right">حيٌّ</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>آخر قراءة</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {radios.length === 0 ? (
                <TableRow><TableCell colSpan={7} align="center">لا أجهزة مطابقة — أضف بطاقةً أولاً</TableCell></TableRow>
              ) : radios.map((r) => (
                <TableRow key={r.id} hover>
                  <TableCell>
                    <Typography variant="body2" fontWeight={600}>{r.name}</Typography>
                    <Box display="flex" gap={0.5} mt={0.25} flexWrap="wrap">
                      <Chip size="small" variant="outlined" label={r.vendor} />
                      <Chip size="small" variant="outlined"
                        label={ROLES.find((x) => x.value === r.role)?.label || r.role} />
                      {r.kind && <Chip size="small" variant="outlined" label={r.kind === 'Unknown' ? 'نوع غير محدّد' : r.kind} />}
                      {r.towerSiteName && <Chip size="small" label={r.towerSiteName} color="info" />}
                      {r.clientName && <Chip size="small" label={r.clientName} />}
                      {r.parentDeviceName && <Chip size="small" label={`مرتبط بـ ${r.parentDeviceName}`} color="secondary" />}
                      {r.lifecycle && r.lifecycle !== 'Approved' && (
                        <Chip size="small" color={r.lifecycle === 'Rejected' ? 'error' : 'warning'}
                          label={LIFECYCLE_LABEL[r.lifecycle] || r.lifecycle} />
                      )}
                      {r.needsRelationReview && <Chip size="small" color="warning" variant="outlined" label="يحتاج مراجعة" />}
                    </Box>
                  </TableCell>
                  <TableCell>
                    <Typography variant="caption" display="block">{r.managementIp}:{r.port} {r.useTls ? 'https' : 'http'}</Typography>
                    <Typography variant="caption" color="text.secondary">
                      {r.username || '—'} {r.hasPassword ? '· سرٌّ محفوظ' : '· بلا سر'}
                    </Typography>
                  </TableCell>
                  <TableCell>
                    <Typography variant="caption">
                      {[valueOf(r.frequencyMHz) !== '—' ? `${r.frequencyMHz} MHz` : null,
                        valueOf(r.channelWidthMHz) !== '—' ? `${r.channelWidthMHz}-wide` : null,
                        valueOf(r.txPowerDbm) !== '—' ? `${r.txPowerDbm} dBm` : null].filter(Boolean).join(' · ') || '—'}
                    </Typography>
                    <Typography variant="caption" color="text.secondary" display="block">
                      {r.ssid || '—'}{r.mode ? ` · ${r.mode}` : ''}
                    </Typography>
                  </TableCell>
                  <TableCell align="right">
                    <Typography variant="caption" display="block">
                      {r.signalDbm == null ? '—' : `${r.signalDbm} dBm`}
                    </Typography>
                    <Typography variant="caption" color="text.secondary">
                      {r.connectedClients == null ? '—' : `${r.connectedClients} جهاز`}
                    </Typography>
                  </TableCell>
                  <TableCell>
                    <Tooltip title={r.lastError || 'بلا أخطاء'}>
                      <span><Chip size="small" color={STATUS_COLOR[r.status] || 'default'} label={STATUS_LABEL[r.status] ?? r.status} /></span>
                    </Tooltip>
                    {r.radioEnabled === false && <Chip size="small" color="warning" label="مفصول" sx={{ ml: 0.5 }} />}
                  </TableCell>
                  <TableCell>
                    <Typography variant="caption" color={r.isStale ? 'text.secondary' : 'success.main'}>
                      {when(r.configReadAt)}
                    </Typography>
                  </TableCell>
                  <TableCell align="center">
                    <Tooltip title="تفاصيل الجهاز وعلاقاته"><span>
                      <IconButton size="small" aria-label="تفاصيل الجهاز" onClick={() => openDetail(r)}>
                        <InfoIcon fontSize="small" />
                      </IconButton>
                    </span></Tooltip>
                    <Tooltip title="قراءة حيّة"><span>
                      <IconButton size="small" aria-label="قراءة حيّة" onClick={() => readOne(r)} disabled={busy !== 0}>
                        {busy === r.id ? <CircularProgress size={16} /> : <ReadIcon fontSize="small" />}
                      </IconButton>
                    </span></Tooltip>
                    <Tooltip title="تحرير الإعدادات"><span>
                      <IconButton size="small" color="primary" aria-label="تحرير الإعدادات" onClick={() => openPanel(r)}>
                        <TuneIcon fontSize="small" />
                      </IconButton>
                    </span></Tooltip>
                    <Tooltip title="بطاقة الجهاز"><span>
                      <IconButton size="small" aria-label="بطاقة الجهاز" onClick={() => openEdit(r)}>
                        <EditIcon fontSize="small" />
                      </IconButton>
                    </span></Tooltip>
                    <Tooltip title="حذف البطاقة — لا يلمس العلبة"><span>
                      <IconButton size="small" color="error" aria-label="حذف البطاقة" onClick={() => removeCard(r)}>
                        <DeleteIcon fontSize="small" />
                      </IconButton>
                    </span></Tooltip>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Paper>

      {/* بطاقة الجهاز */}
      <Dialog open={!!card} onClose={() => setCard(null)} maxWidth="md" fullWidth scroll="body">
        <DialogTitle>{card?.id ? `بطاقة راديو: ${card.name}` : 'جهاز راديو جديد'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="اسم يُنطق في الميدان" value={form.name}
                helperText="مثال: برج المزة — قطاع ٣، أو راوتر أبو فلان"
                onChange={(e) => setForm({ ...form, name: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="الماركة" value={form.vendor}
                onChange={(e) => setForm({ ...form, vendor: e.target.value })}>
                {VENDORS.map((v) => <MenuItem key={v} value={v}>{v}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="الدور" value={form.role}
                onChange={(e) => setForm({ ...form, role: e.target.value, parentDeviceId: e.target.value === 'Receiver' ? form.parentDeviceId : '' })}>
                {ROLES.map((r) => <MenuItem key={r.value} value={r.value}>{r.label}</MenuItem>)}
              </TextField>
            </Grid>

            {form.role === 'Receiver' && (
              <Grid item xs={12} md={6}>
                <TextField select fullWidth label="المرسِل المرتبط" value={form.parentDeviceId}
                  helperText="لا يُخمَّن تلقائياً: إن لم تُحدَّد العلاقة يظهر الجهاز للمراجعة"
                  onChange={(e) => setForm({ ...form, parentDeviceId: e.target.value })}>
                  <MenuItem value="">— غير محدَّدة (للمراجعة) —</MenuItem>
                  {transmitters.filter((t: any) => t.id !== card?.id).map((t: any) => (
                    <MenuItem key={t.id} value={t.id}>{t.name}{t.managementIp ? ` — ${t.managementIp}` : ''}</MenuItem>
                  ))}
                </TextField>
              </Grid>
            )}
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="حالة الاعتماد" value={form.lifecycle || 'Approved'}
                onChange={(e) => setForm({ ...form, lifecycle: e.target.value })}>
                {LIFECYCLES.map((l) => <MenuItem key={l.value} value={l.value}>{l.label}</MenuItem>)}
              </TextField>
            </Grid>

            <Grid item xs={6} md={3}>
              <TextField fullWidth label="IP الإدارة" value={form.managementIp} placeholder="10.20.0.7"
                onChange={(e) => setForm({ ...form, managementIp: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={2}>
              <TextField fullWidth label="المنفذ" value={form.port} placeholder="443 / 8728"
                error={!!tlsClash(form.port, form.useTls)}
                helperText={tlsClash(form.port, form.useTls) || undefined}
                onChange={(e) => setForm({ ...form, port: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField fullWidth label="اسم المستخدم" value={form.username}
                onChange={(e) => setForm({ ...form, username: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={2}>
              <FormControlLabel control={<Switch checked={!!form.useTls}
                onChange={(e) => setForm({ ...form, useTls: e.target.checked })} />} label="TLS" />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth type="password" autoComplete="new-password" label="كلمة المرور"
                value={form.password} helperText="تُخزَّن مشفّرة ولا تُقرأ من أي شاشة"
                onChange={(e) => setForm({ ...form, password: e.target.value })}
                InputProps={{
                  endAdornment: card?.hasPassword && (
                    <InputAdornment position="end">
                      <Chip size="small" color={clearSecret ? 'error' : 'success'}
                        label={clearSecret ? 'سيُحذف' : 'محفوظ'}
                        onClick={() => setClearSecret(!clearSecret)} />
                    </InputAdornment>
                  ),
                }} />
            </Grid>

            <Grid item xs={6} md={3}>
              <TextField fullWidth label="اسم الراديو داخل الجهاز" value={form.radioName} placeholder="wlan1 / radio0 / 0"
                onChange={(e) => setForm({ ...form, radioName: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="النوع" value={form.kind}
                onChange={(e) => setForm({ ...form, kind: e.target.value })}>
                {KINDS.map((k) => <MenuItem key={k} value={k}>{k === 'Unknown' ? 'لم يُحدّد' : k}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="البرج" value={form.towerSiteId}
                onChange={(e) => setForm({ ...form, towerSiteId: e.target.value })}>
                <MenuItem value="">— بلا برج —</MenuItem>
                {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="مشترك يقف عنده" value={form.clientId}
                onChange={(e) => setForm({ ...form, clientId: e.target.value })}>
                <MenuItem value="">—</MenuItem>
                {clients.map((c) => <MenuItem key={c.id} value={c.id}>{c.fullName}</MenuItem>)}
              </TextField>
            </Grid>

            <Grid item xs={12} md={6}>
              <TextField select fullWidth label="قالب الأوامر (للماركات بلا مشغّل)" value={form.templateId}
                helperText={form.templateId ? '' : 'يُختار المشغّل تلقائياً حسب الماركة'}
                onChange={(e) => setForm({ ...form, templateId: e.target.value })}>
                <MenuItem value="">— تلقائي —</MenuItem>
                {templates.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12} md={3}>
              <TextField fullWidth label="الموديل" value={form.model}
                onChange={(e) => setForm({ ...form, model: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={3}>
              <TextField fullWidth label="الرقم التسلسلي" value={form.serialNumber}
                onChange={(e) => setForm({ ...form, serialNumber: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="MAC" value={form.macAddress}
                onChange={(e) => setForm({ ...form, macAddress: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={8}>
              <TextField fullWidth label="ملاحظات" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setCard(null)} color="inherit">إلغاء</Button>
          <Button variant="contained" disabled={saving} onClick={saveCard}>{saving ? 'حفظ…' : 'حفظ'}</Button>
        </DialogActions>
      </Dialog>

      {/* تفاصيل الجهاز وعلاقاته */}
      <Dialog open={detailLoading || !!detail} onClose={() => { if (!detailLoading) setDetail(null); }} maxWidth="md" fullWidth scroll="body">
        <DialogTitle>{detail?.device?.name ? `تفاصيل الجهاز: ${detail.device.name}` : 'تفاصيل الجهاز'}</DialogTitle>
        <DialogContent>
          {detailLoading ? <LinearProgress /> : detail && (
            <>
              {(detail.reviewNotes || []).length > 0 && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                  {(detail.reviewNotes || []).map((n: string, i: number) => (
                    <Typography key={i} variant="body2">{n}</Typography>
                  ))}
                </Alert>
              )}

              <Typography variant="subtitle2" gutterBottom>بيانات الجهاز</Typography>
              <Grid container spacing={1.5} sx={{ mb: 2 }}>
                {(() => {
                  const d = detail.device || {};
                  const rows: [string, any][] = [
                    ['الاسم', d.name],
                    ['الدور', ROLES.find((x) => x.value === d.role)?.label || d.role],
                    ['النوع', d.kind === 'Unknown' ? 'نوع غير محدّد' : d.kind],
                    ['الشركة', d.vendor],
                    ['الموديل', d.model || '—'],
                    ['الرقم التسلسلي', d.serialNumber || '—'],
                    ['MAC', d.macAddress || '—'],
                    ['IP الإدارة', `${d.managementIp || '—'}:${d.port ?? '—'} ${d.useTls ? 'https' : 'http'}`],
                    ['اسم المستخدم', d.username || '—'],
                    ['السر', d.hasPassword ? 'محفوظ مشفّراً' : 'غير محفوظ'],
                    ['البرج', d.towerSiteName || '—'],
                    ['المشترك', d.clientName || '—'],
                    ['المرسِل المرتبط', d.parentDeviceName || '—'],
                    ['حالة الاعتماد', LIFECYCLE_LABEL[d.lifecycle] || d.lifecycle || '—'],
                    ['مصدر التسجيل', d.discoverySource || '—'],
                    ['الحالة', STATUS_LABEL[d.status] ?? d.status ?? '—'],
                    ['آخر قراءة', when(d.configReadAt)],
                    ['التردد', d.frequencyMHz == null ? '—' : `${d.frequencyMHz} MHz`],
                    ['عرض القناة', d.channelWidthMHz == null ? '—' : `${d.channelWidthMHz} MHz`],
                    ['القدرة', d.txPowerDbm == null ? '—' : `${d.txPowerDbm} dBm`],
                    ['SSID', d.ssid || '—'],
                    ['الوضع', d.mode || '—'],
                    ['الاستقطاب', d.polarity || '—'],
                    ['فاصل الحماية', d.guardInterval || '—'],
                    ['الإشارة', d.signalDbm == null ? '—' : `${d.signalDbm} dBm`],
                    ['الضوضاء', d.noiseDbm == null ? '—' : `${d.noiseDbm} dBm`],
                    ['نسبة الإشارة للضوضاء', d.snrDb == null ? '—' : `${d.snrDb} dB`],
                    ['مدة التشغيل', d.uptimeSeconds == null ? '—' : `${d.uptimeSeconds} ثانية`],
                    ['حمل المعالج', d.cpuLoadPercent == null ? '—' : `${d.cpuLoadPercent}%`],
                    ['ذاكرة مستعملة', d.memoryUsedPercent == null ? '—' : `${d.memoryUsedPercent}%`],
                    ['الأجهزة المتصلة', d.connectedClients == null ? '—' : `${d.connectedClients} جهاز`],
                    ['ملاحظات', d.notes || '—'],
                  ];
                  return rows.map(([label, value]) => (
                    <Grid item xs={6} md={4} key={label}>
                      <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
                      <Typography variant="body2">{value === '' || value == null ? '—' : String(value)}</Typography>
                    </Grid>
                  ));
                })()}
              </Grid>

              <Divider sx={{ my: 1.5 }} />
              <Typography variant="subtitle2" gutterBottom>العلاقات</Typography>
              <Typography variant="body2" sx={{ mb: 0.5 }}>
                <strong>المرسِل المرتبط:</strong>{' '}
                {detail.parent ? `${detail.parent.name} (${detail.parent.managementIp || '—'})` : 'غير محدَّد'}
              </Typography>
              <Typography variant="body2" sx={{ mb: 0.5 }}>
                <strong>المستقبِلات التابعة:</strong>{' '}
                {(detail.children || []).length === 0
                  ? 'لا شيء'
                  : (detail.children || []).map((c: any) => `${c.name} (${c.managementIp || '—'})`).join('، ')}
              </Typography>
              <Box mt={1}>
                <Typography variant="body2" gutterBottom><strong>وصلات PTP المرتبطة:</strong></Typography>
                {(detail.ptpLinks || []).length === 0 ? (
                  <Typography variant="body2" color="text.secondary">لا وصلات مرتبطة بهذا الجهاز</Typography>
                ) : (
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        <TableCell>الوصلة</TableCell>
                        <TableCell>الطرف الآخر</TableCell>
                        <TableCell>من ← إلى</TableCell>
                        <TableCell>الحالة</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {(detail.ptpLinks || []).map((l: any) => (
                        <TableRow key={`${l.linkId}-${l.side}`}>
                          <TableCell>{l.name}</TableCell>
                          <TableCell>{l.peerDeviceName || (l.peerTowerName || '—')}</TableCell>
                          <TableCell>{l.fromTowerName || '—'} ← {l.toTowerName || '—'}</TableCell>
                          <TableCell>
                            {STATUS_LABEL[l.status] ?? l.status}
                            {(!l.fromLinked || !l.toLinked) && (
                              <Chip size="small" color="warning" variant="outlined" label="طرف غير مرتبط" sx={{ ml: 0.5 }} />
                            )}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </Box>
            </>
          )}
        </DialogContent>
        <DialogActions sx={{ flexWrap: 'wrap' }}>
          {detail?.device?.id && <>
            <Button href={`/radios/history?deviceId=${detail.device.id}`}>السجل التاريخي</Button>
            <Button href={`/radios/impact?deviceId=${detail.device.id}`}>تأثير العطل</Button>
            <Button href={`/radios/firmware?deviceId=${detail.device.id}`}>النسخة والقدرات</Button>
            <Button href={`/radios/alerts?deviceId=${detail.device.id}`}>التنبيهات</Button>
          </>}
          <Button onClick={() => setDetail(null)} color="inherit">إغلاق</Button>
        </DialogActions>
      </Dialog>

      {/* لوحة التحكم */}
      <Dialog open={!!panel} onClose={() => setPanel(null)} maxWidth="md" fullWidth scroll="body">
        {panel && (
          <>
            <DialogTitle>
              التحكم بـ «{panel.name}»
              <Typography variant="caption" display="block" color="text.secondary">
                {panel.vendor} · {panel.managementIp}:{panel.port} · مشغّل: {panel.driver || '—'} · آخر قراءة {when(panel.configReadAt)}
              </Typography>
            </DialogTitle>
            <DialogContent>
              {!panel.configReadAt && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                  لا قراءة محفوظة لهذا الجهاز: الأرقام المعروضة من السجل لا من الهواء. اقرأه أولاً.
                </Alert>
              )}
              <Box display="flex" gap={1} mb={2} flexWrap="wrap">
                <Button variant="outlined" size="small" startIcon={busy === panel.id ? <CircularProgress size={16} /> : <ReadIcon />}
                  disabled={busy !== 0 || working} onClick={() => readOne(panel)}>
                  قراءة حيّة
                </Button>
                <Button size="small" color="success" variant="outlined" startIcon={<PowerIcon />}
                  disabled={!gate.controlEnabled || working} onClick={() => setPower(true)}>وصل الراديو</Button>
                <Button size="small" color="error" variant="outlined" startIcon={<PowerIcon />}
                  disabled={!gate.controlEnabled || working} onClick={() => setPower(false)}>فصل الراديو</Button>
              </Box>

              <Grid container spacing={2}>
                <Grid item xs={12} md={4}>
                  <TextField select fullWidth size="small" label="الراديو" value={desired.radioEnabled}
                    InputLabelProps={{ shrink: true }}
                    helperText={`على الهواء: ${panel.radioEnabled == null ? 'مجهول' : panel.radioEnabled ? 'موصول' : 'مفصول'}`}
                    onChange={(e) => setDesired({ ...desired, radioEnabled: e.target.value })}>
                    <MenuItem value="">لا يُمسّ</MenuItem>
                    <MenuItem value="on">موصول</MenuItem>
                    <MenuItem value="off">مفصول</MenuItem>
                  </TextField>
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" type="number" label="التردد (MHz)" value={desired.frequencyMHz}
                    helperText={`الآن: ${valueOf(panel.frequencyMHz)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, frequencyMHz: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" type="number" label="عرض القناة (MHz)" value={desired.channelWidthMHz}
                    helperText={`الآن: ${valueOf(panel.channelWidthMHz)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, channelWidthMHz: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" type="number" label="القدرة (dBm)" value={desired.txPowerDbm}
                    helperText={`الآن: ${valueOf(panel.txPowerDbm)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, txPowerDbm: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" label="SSID" value={desired.ssid}
                    helperText={`الآن: ${valueOf(panel.ssid)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, ssid: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" label="الوضع" value={desired.mode} placeholder="AP / Station"
                    helperText={`الآن: ${valueOf(panel.mode)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, mode: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" label="الاستقطاب" value={desired.polarity} placeholder="V / H"
                    helperText={`الآن: ${valueOf(panel.polarity)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, polarity: e.target.value })} />
                </Grid>
                <Grid item xs={6} md={4}>
                  <TextField fullWidth size="small" label="فاصل الحماية" value={desired.guardInterval} placeholder="short / long / 800ns"
                    helperText={`الآن: ${valueOf(panel.guardInterval)}`} InputLabelProps={{ shrink: true }}
                    onChange={(e) => setDesired({ ...desired, guardInterval: e.target.value })} />
                </Grid>
              </Grid>

              <Typography variant="caption" color="text.secondary" display="block" mt={1}>
                الخانة الفارغة لا تُكتب: ما تملؤه وحدَه يصل إلى الجهاز.
              </Typography>

              <Divider sx={{ my: 2 }} />

              <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
                <Button variant="outlined" startIcon={working ? <CircularProgress size={16} /> : <PreviewIcon />}
                  disabled={working} onClick={doPreview}>معاينة الفرق على الجهاز</Button>
                <Button variant="contained" startIcon={<AirIcon />}
                  disabled={!gate.controlEnabled || !preview?.hasChanges || working} onClick={doApply}>
                  تنفيذ على الهواء
                </Button>
                {!gate.controlEnabled && <Chip size="small" label="الكتابة مغلقة" color="warning" />}
              </Box>

              {preview && (
                <Paper variant="outlined" sx={{ mt: 2, p: 1.5, borderRadius: 2 }}>
                  <Typography variant="subtitle2" gutterBottom>
                    {preview.hasChanges ? 'ما سيكتب على الهواء:' : 'لا فرق — الجهاز يطابق ما طلبته'}
                  </Typography>
                  {preview.warning && <Alert severity="warning" sx={{ mb: 1 }}>{preview.warning}</Alert>}
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        <TableCell>الحقل</TableCell>
                        <TableCell>على الجهاز</TableCell>
                        <TableCell>المطلوب</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {preview.rows.filter((r: any) => r.changed || r.desired !== 'لا يتغيّر').map((r: any) => (
                        <TableRow key={r.field}>
                          <TableCell>{r.label}</TableCell>
                          <TableCell>
                            {r.current}
                            {r.unknown && <Chip size="small" color="warning" label="مجهول" sx={{ ml: 0.5 }} />}
                          </TableCell>
                          <TableCell sx={{ fontWeight: r.changed ? 700 : 400 }}>{r.desired}</TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </Paper>
              )}

              <Collapse in={!!panel.lastError}>
                <Alert severity="error" sx={{ mt: 2 }}>{panel.lastError}</Alert>
              </Collapse>
            </DialogContent>
            <DialogActions>
              <Button onClick={() => setPanel(null)} color="inherit">إغلاق</Button>
            </DialogActions>
          </>
        )}
      </Dialog>

      {/* قالب الأوامر */}
      <Dialog open={!!tplDialog} onClose={() => setTplDialog(null)} maxWidth="md" fullWidth scroll="body">
        <DialogTitle>قوالب الأوامر — للماركات بلا مشغّل</DialogTitle>
        <DialogContent>
          <Typography variant="body2" color="text.secondary" gutterBottom>
            القالبُ لا يحمل عنواناً ولا كلمة مرور: تُؤخذ من بطاقة الجهاز وقت الإرسال. المسارات التي تعيد
            تشغيل الجهاز أو تمسح إعداداته مرفوضة عند الحفظ.
          </Typography>
          <Box display="flex" gap={1} flexWrap="wrap" sx={{ my: 1 }}>
            {templates.map((t) => (
              <Chip key={t.id} label={`${t.name}${t.usedByCount ? ` (${t.usedByCount})` : ''}`}
                color={t.isActive ? 'primary' : 'default'} variant="outlined"
                onClick={() => setTplDialog({ ...t })} />
            ))}
            <Chip icon={<AddIcon />} label="جديد" onClick={() => setTplDialog({
              id: 0, name: '', description: '', loginPath: '', loginBody: '', readPath: '',
              writeVerb: 'POST', writePath: '', writeBody: '', enablePath: '', disablePath: '',
              fieldMap: '{"frequency":"radio.channel","power":"radio.txPower"}', isActive: true,
            })} />
          </Box>
          <Grid container spacing={1.5}>
            <Grid item xs={12} md={5}>
              <TextField fullWidth size="small" label="اسم القالب" value={tplDialog?.name || ''}
                onChange={(e) => setTplDialog({ ...tplDialog, name: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={7}>
              <TextField fullWidth size="small" label="وصف" value={tplDialog?.description || ''}
                onChange={(e) => setTplDialog({ ...tplDialog, description: e.target.value })} />
            </Grid>
            {(['loginPath', 'readPath', 'writePath', 'enablePath', 'disablePath'] as const).map((k) => (
              <Grid item xs={12} md={4} key={k}>
                <TextField fullWidth size="small" label={k} value={tplDialog?.[k] || ''}
                  onChange={(e) => setTplDialog({ ...tplDialog, [k]: e.target.value })} />
              </Grid>
            ))}
            <Grid item xs={6} md={2}>
              <TextField select fullWidth size="small" label="writeVerb" value={tplDialog?.writeVerb || 'POST'}
                onChange={(e) => setTplDialog({ ...tplDialog, writeVerb: e.target.value })}>
                {['POST', 'PUT', 'PATCH', 'GET'].map((v) => <MenuItem key={v} value={v}>{v}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth size="small" multiline minRows={2} label="loginBody" value={tplDialog?.loginBody || ''}
                helperText="${user} و${pass} تُستبدل وقت الإرسال"
                onChange={(e) => setTplDialog({ ...tplDialog, loginBody: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth size="small" multiline minRows={2} label="writeBody" value={tplDialog?.writeBody || ''}
                helperText="${frequency} ${width} ${power} ${ssid} ${mode} ${polarity} ${guard}"
                onChange={(e) => setTplDialog({ ...tplDialog, writeBody: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth size="small" multiline minRows={2} label="fieldMap (JSON)" value={tplDialog?.fieldMap || ''}
                helperText='مفاتيح: frequency width power ssid mode polarity guard enabled signal clients model serial firmware mac — والقيمة مسارٌ مثل "radio.assoc"'
                onChange={(e) => setTplDialog({ ...tplDialog, fieldMap: e.target.value })} />
            </Grid>
            <Grid item xs={12} md={6}>
              <FormControlLabel control={<Switch checked={tplDialog?.isActive !== false}
                onChange={(e) => setTplDialog({ ...tplDialog, isActive: e.target.checked })} />} label="مفعّل" />
              {(tplDialog?.warnings || []).map((w: string, i: number) => (
                <Alert key={i} severity="warning" sx={{ mt: 1 }}>{w}</Alert>
              ))}
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          {tplDialog?.id ? (
            <Button color="error" onClick={async () => {
              if (!(await ask(`حذف قالب «${tplDialog.name}»؟`, { danger: true }))) return;
              try {
                await api.delete(`/radios/templates/${tplDialog.id}`);
                setSuccess('حُذف القالب');
                setTplDialog(null);
                loadRefs();
              } catch (e: any) {
                setError(e.response?.data?.message || 'فشل الحذف');
              }
            }}>حذف</Button>
          ) : null}
          <Button color="inherit" onClick={() => setTplDialog(null)}>إغلاق</Button>
          <Button variant="contained" disabled={working} onClick={saveTemplate}>حفظ القالب</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
