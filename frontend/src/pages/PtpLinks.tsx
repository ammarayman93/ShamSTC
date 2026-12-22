import { useEffect, useMemo, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, Chip, IconButton, MenuItem,
  Table, TableHead, TableRow, TableCell, TableBody, Dialog, DialogTitle, DialogContent,
  DialogActions, Divider, Accordion, AccordionSummary, AccordionDetails, LinearProgress,
  InputAdornment, Tooltip,
} from '@mui/material';
import {
  Add as AddIcon, Edit as EditIcon, Delete as DeleteIcon, Refresh as RefreshIcon,
  ExpandMore as ExpandIcon, Cable as LinkIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useConfirm } from '../components/Confirm';

const STATUS_COLOR: Record<string, 'default' | 'success' | 'error' | 'warning' | 'info'> = {
  Online: 'success', Offline: 'error', Degraded: 'warning', Unknown: 'info',
};

const STATUS_LABEL: Record<string, string> = {
  Online: 'حيّ', Offline: 'منقطع', Degraded: 'متدهور', Unknown: 'لم تُقرأ',
};

// بطاقةُ الراديو تجيبُ بأسماءِ حالتِها لا بأسماءِ الوصلة: «Unreachable» غيرُ «Offline»،
// فالأولى انقطاعُ قراءةٍ والثانية انقطاعُ هواءٍ — تمزيقُهُما كذبةٌ على الشاشةِ.
const DEVICE_LABEL: Record<string, string> = {
  Online: 'حيّ', Unreachable: 'لا يُجاب', Rejected: 'مرفوض', NeedsConfig: 'بلا إعداد', Unknown: 'لم تُقرأ',
};

const DEVICE_COLOR: Record<string, 'default' | 'success' | 'error' | 'warning' | 'info'> = {
  Online: 'success', Unreachable: 'error', Rejected: 'warning', NeedsConfig: 'warning', Unknown: 'info',
};

const ROLES = [
  { value: 'Unknown', label: 'لم يُحدّد' },
  { value: 'Backbone', label: 'عمود فقري — بين الأبراج' },
  { value: 'Distribution', label: 'توزيع — يغذي نقطة وصول' },
  { value: 'LastMile', label: 'وصلة نهائية — حتى المشترك' },
];

const BANDS = ['5 GHz', '6 GHz', '11 GHz', '18 GHz', '23 GHz', '60 GHz', 'أخرى'];
const STATUSES = ['Online', 'Offline', 'Degraded', 'Unknown'];

const emptyForm: any = {
  name: '', fromTowerSiteId: '', toTowerSiteId: '', fromDeviceId: '', toDeviceId: '',
  fromEndpoint: '', toEndpoint: '',
  isExternalTower: false, isBackup: false, linkRole: 'Backbone',
  band: '', frequency: '', channelWidth: '', modulation: '', distanceKm: '', capacityMbps: '',
  status: 'Unknown', notes: '',
  fromModel: '', fromIp: '', fromMac: '', fromSerial: '', fromPort: '', fromUsername: '', fromPassword: '', fromUnlockKey: '',
  toModel: '', toIp: '', toMac: '', toSerial: '', toPort: '', toUsername: '', toPassword: '', toUnlockKey: '',
};

const num = (v: any) => (v === '' || v == null ? null : Number(v));
const shortDate = (v?: string) => (v ? new Date(v).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');

export default function PtpLinks() {
  const ask = useConfirm();
  const [links, setLinks] = useState<any[]>([]);
  const [towers, setTowers] = useState<any[]>([]);
  const [radios, setRadios] = useState<any[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [towerFilter, setTowerFilter] = useState('');
  const [editing, setEditing] = useState<any>(null);
  const [form, setForm] = useState<any>(emptyForm);
  const [clear, setClear] = useState<any>({});
  const [saving, setSaving] = useState(false);
  const [candidates, setCandidates] = useState<any[]>([]);
  const [candSummary, setCandSummary] = useState<any>(null);
  const [candLoading, setCandLoading] = useState(false);
  const [onlyUnlinked, setOnlyUnlinked] = useState(false);

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get('/network/ptp-links', {
        params: { towerId: towerFilter || undefined, status: status || undefined, search: search || undefined },
      });
      setLinks(res.data?.data ?? []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الوصلات');
    } finally {
      setLoading(false);
    }
  };

  const loadTowers = async () => {
    try {
      const res = await api.get('/network/towers');
      setTowers(res.data?.data ?? []);
      noteRead('الأبراج');
    } catch (err) {
      noteUnread('الأبراج', err);
      setTowers([]);
    }
  };

  const loadRadioOptions = async () => {
    try {
      const res = await api.get('/radios');
      const data = res.data?.data;
      setRadios(Array.isArray(data) ? data : []);
    } catch (err) {
      noteUnread('أجهزة الراديو', err);
      setRadios([]);
    }
  };

  // الاكتشافُ قراءةٌ فقط: السيرفرُ يَعرض ما في البطاقةِ وما أجابت به العلبةُ، ولا يَصنعُ
  // وصلةً ولا يقرنُ بطاقتينِ — الاقترانُ قرارُ مشغّلٍ لأنَّ اسمَي طرفٍ متقاربينِ لا يبرهنانِ
  // أنَّهما موجّهانِ أحدهما نحو الآخر.
  const loadCandidates = async () => {
    setCandLoading(true);
    try {
      const res = await api.get('/network/ptp-links/discover', {
        params: {
          towerId: towerFilter || undefined,
          search: search || undefined,
          onlyUnlinked: onlyUnlinked || undefined,
        },
      });
      const d = res.data?.data;
      setCandidates(Array.isArray(d?.devices) ? d.devices : []);
      setCandSummary(d?.summary ?? null);
    } catch (e: any) {
      setCandidates([]);
      setCandSummary(null);
      setError(e.response?.data?.message || 'فشل اكتشاف أجهزة PTP');
    } finally {
      setCandLoading(false);
    }
  };

  useEffect(() => { load(); }, [towerFilter, status]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { loadCandidates(); }, [towerFilter, onlyUnlinked]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { loadTowers(); loadRadioOptions(); }, []);

  const reload = () => { load(); loadCandidates(); };

  const counts = useMemo(() => links.reduce((a: any, l) => {
    a[l.status] = (a[l.status] || 0) + 1;
    return a;
  }, {} as Record<string, number>), [links]);

  const openCreate = () => {
    setForm(emptyForm);
    setClear({});
    setEditing({ id: 0 });
  };

  const openEdit = (l: any) => {
    setForm({
      ...emptyForm,
      ...Object.fromEntries(Object.keys(emptyForm).map((k) => [k, l[k] ?? emptyForm[k]])),
      name: l.name, fromTowerSiteId: l.fromTowerId ?? '', toTowerSiteId: l.toTowerId ?? '',
      fromDeviceId: l.fromDeviceId ?? '', toDeviceId: l.toDeviceId ?? '',
      fromEndpoint: l.fromTowerName && !l.fromTowerId ? l.fromTowerName : '',
      toEndpoint: l.toTowerName && !l.toTowerId ? l.toTowerName : '',
      fromPassword: '', toPassword: '', fromUnlockKey: '', toUnlockKey: '',
      distanceKm: l.distanceKm ?? '', capacityMbps: l.capacityMbps ?? '',
    });
    setClear({
      fromPassword: false, toPassword: false, fromUnlockKey: false, toUnlockKey: false,
    });
    setEditing(l);
  };

  // من المرشّحِ إلى النموذجِ: نُعبّئُ الطرفَ الأولَ بما تعرفه البطاقةُ فقط، ويظلُّ الطرفُ
  // الثاني والسعةُ والمسافةُ كتابةَ مشغّلٍ — لا يستنتجُ السيرفرُ وصلةً لم يرها.
  const startFromCandidate = (c: any) => {
    openCreate();
    setForm((f: any) => ({
      ...f,
      name: f.name || `${c.name} ← `,
      fromDeviceId: c.deviceId ?? '',
      fromTowerSiteId: c.towerSiteId ?? '',
      fromModel: c.model ?? '',
      fromIp: c.managementIp ?? '',
    }));
    setSuccess('');
  };

  const secretField = (key: string, label: string, saved: boolean) => (
    <TextField
      fullWidth size="small" type="password" label={label} autoComplete="new-password" value={form[key]}
      onChange={(e) => setForm({ ...form, [key]: e.target.value })}
      InputProps={{
        endAdornment: saved && (
          <InputAdornment position="end">
            <Tooltip title={clear[key] ? 'سيُحذف السر عند الحفظ' : 'محفوظ مشفّراً — اتركه فارغاً للإبقاء'}>
              <Chip size="small" color={clear[key] ? 'error' : 'success'}
                label={clear[key] ? 'سيُحذف' : 'محفوظ'}
                onClick={() => setClear({ ...clear, [key]: !clear[key] })} />
            </Tooltip>
          </InputAdornment>
        ),
      }}
    />
  );

  const save = async () => {
    if (!form.name.trim()) { setError('اسم الوصلة مطلوب'); return; }
    setSaving(true);
    setError('');

    const payload: any = {
      ...form,
      fromTowerSiteId: num(form.fromTowerSiteId),
      toTowerSiteId: num(form.toTowerSiteId),
      fromDeviceId: num(form.fromDeviceId),
      toDeviceId: num(form.toDeviceId),
      distanceKm: num(form.distanceKm),
      capacityMbps: num(form.capacityMbps),
      fromEndpoint: form.fromEndpoint || null,
      toEndpoint: form.toEndpoint || null,
    };
    // عقد الأسرار: null = لا تغيير، "" = حذف السر المخزَّن
    for (const k of ['fromPassword', 'toPassword', 'fromUnlockKey', 'toUnlockKey']) {
      payload[k] = clear[k] ? '' : (form[k] ? form[k] : null);
    }

    try {
      if (editing.id) await api.put(`/network/ptp-links/${editing.id}`, payload);
      else await api.post('/network/ptp-links', payload);
      setSuccess(editing.id ? 'تم تحديث الوصلة' : 'تمت إضافة الوصلة');
      setEditing(null);
      reload();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    } finally {
      setSaving(false);
    }
  };

  const remove = async (id: number) => {
    if (!(await ask('حذف الوصلة من الجرد؟', { danger: true }))) return;
    try {
      await api.delete(`/network/ptp-links/${id}`);
      setSuccess('تم حذف الوصلة');
      reload();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  const sideSelect = (idKey: string, deviceKey: string, label: string, endpointKey: string) => (
    <>
      <TextField select fullWidth size="small" label={label} value={form[idKey]}
        helperText="أو اكتب اسماً حراً بالأسفل لغير المسجّل"
        onChange={(e) => setForm({ ...form, [idKey]: e.target.value })}>
        <MenuItem value="">— برج حر / غير مسجّل —</MenuItem>
        {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}{t.code ? ` (${t.code})` : ''}</MenuItem>)}
      </TextField>
      <TextField select fullWidth size="small" label={`${label} — جهاز مسجَّل`} value={form[deviceKey]}
        helperText="رابطٌ ببطاقة جهاز راديو؛ اتركه فارغاً إن لم تتأكّد العلاقة"
        onChange={(e) => setForm({ ...form, [deviceKey]: e.target.value })}>
        <MenuItem value="">— غير مرتبط (للمراجعة) —</MenuItem>
        {radios.filter((r: any) => String(r.id) !== String(deviceKey === 'fromDeviceId' ? form.toDeviceId : form.fromDeviceId))
          .map((r: any) => (
            <MenuItem key={r.id} value={r.id}>
              {r.name}{r.managementIp ? ` — ${r.managementIp}` : ''}
            </MenuItem>
          ))}
      </TextField>
      <TextField fullWidth size="small" label="اسم الطرف" value={form[endpointKey]}
        onChange={(e) => setForm({ ...form, [endpointKey]: e.target.value })} />
    </>
  );

  // شريحة «محفوظ» تعكس has* الفعلي من الـ API، لا مجرد وجود الوصلة
  const savedOf = (prefix: 'from' | 'to') =>
    [`${prefix}Password`, `${prefix}UnlockKey`]
      .filter((k) => !!editing?.[`has${k.charAt(0).toUpperCase()}${k.slice(1)}`]);

  const sideFields = (prefix: 'from' | 'to', title: string, savedFlags: string[]) => (    <Grid item xs={12} md={6}>
      <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
        <Typography variant="subtitle2" gutterBottom>{title}</Typography>
        <Grid container spacing={1}>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="الموديل" value={form[`${prefix}Model`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Model`]: e.target.value })} />
          </Grid>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="IP إدارة" value={form[`${prefix}Ip`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Ip`]: e.target.value })} />
          </Grid>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="MAC" value={form[`${prefix}Mac`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Mac`]: e.target.value })} />
          </Grid>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="الرقم التسلسلي" value={form[`${prefix}Serial`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Serial`]: e.target.value })} />
          </Grid>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="منفذ الراوتر" value={form[`${prefix}Port`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Port`]: e.target.value })} />
          </Grid>
          <Grid item xs={6}>
            <TextField fullWidth size="small" label="مستخدم الراديو" value={form[`${prefix}Username`]}
              onChange={(e) => setForm({ ...form, [`${prefix}Username`]: e.target.value })} />
          </Grid>
          <Grid item xs={12}>
            <Accordion disableGutters elevation={0}>
              <AccordionSummary expandIcon={<ExpandIcon />}>
                <Typography variant="body2">أسرار الراديو (تُخزَّن مشفّرة)</Typography>
              </AccordionSummary>
              <AccordionDetails>
                <Grid container spacing={1}>
                  <Grid item xs={12}>{secretField(`${prefix}Password`, 'كلمة المرور', savedFlags.includes(`${prefix}Password`))}</Grid>
                  <Grid item xs={12}>{secretField(`${prefix}UnlockKey`, 'مفتاح الترخيص', savedFlags.includes(`${prefix}UnlockKey`))}</Grid>
                </Grid>
              </AccordionDetails>
            </Accordion>
          </Grid>
        </Grid>
      </Paper>
    </Grid>
  );

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" fontWeight={700}>وصلات PTP</Typography>
          <Typography variant="body2" color="text.secondary">
            العمود الفقري اللاسلكي بين الأبراج: عتاد كل طرف، مواصفات الراديو، والمسارات البديلة
          </Typography>
        </Box>
        <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
          <TextField select size="small" label="برج" value={towerFilter} sx={{ minWidth: 170 }}
            onChange={(e) => setTowerFilter(e.target.value)}>
            <MenuItem value="">كل الأبراج</MenuItem>
            {towers.map((t) => <MenuItem key={t.id} value={t.id}>{t.name}</MenuItem>)}
          </TextField>
          <TextField size="small" placeholder="بحث بالاسم أو IP أو الرقم التسلسلي" value={search}
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && reload()} />
          <IconButton onClick={reload}><RefreshIcon /></IconButton>
          <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>وصلة جديدة</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Box display="flex" gap={1} mb={2} flexWrap="wrap">
        <Chip label={`الكل ${links.length}`} variant={status === '' ? 'filled' : 'outlined'} color="primary"
          onClick={() => setStatus('')} />
        {STATUSES.map((s) => (
          <Chip key={s} color={STATUS_COLOR[s]} label={`${STATUS_LABEL[s]} ${counts[s] || 0}`}
            variant={status === s ? 'filled' : 'outlined'} onClick={() => setStatus(s)} />
        ))}
      </Box>

      <Paper sx={{ borderRadius: 3, mb: 2 }}>
        <Box display="flex" justifyContent="space-between" alignItems="center" px={2} pt={1.5} flexWrap="wrap" gap={1}>
          <Box>
            <Typography variant="subtitle1" fontWeight={700}>أجهزة PTP المكتشَفة</Typography>
            <Typography variant="caption" color="text.secondary">
              {candSummary
                ? `${candSummary.total} بطاقةٌ تصلح طرفاً لوصلة — منها ${candSummary.unlinked} بلا وصلة، `
                  + `و${candSummary.readFromBox} أجابتِ العلبةُ نفسُها بوضع PTP، و${candSummary.stale} بلا قراءةٍ حديثة`
                : 'لم تُقرأ البطاقاتُ بعد'}
            </Typography>
          </Box>
          <Box display="flex" gap={1} alignItems="center">
            <Chip size="small" color="info" label="بلا وصلة فقط"
              variant={onlyUnlinked ? 'filled' : 'outlined'} onClick={() => setOnlyUnlinked(!onlyUnlinked)} />
            <Button size="small" startIcon={<RefreshIcon />} onClick={loadCandidates}>إعادة الاكتشاف</Button>
          </Box>
        </Box>
        {candLoading ? <Box p={2}><LinearProgress /></Box> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الجهاز</TableCell>
                <TableCell>البرج</TableCell>
                <TableCell>الوضع من العلبة</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>آخر قراءة</TableCell>
                <TableCell>الوصلات المسجَّلة</TableCell>
                <TableCell>لماذا يظهر</TableCell>
                <TableCell align="center">إجراء</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {candidates.length === 0 ? (
                <TableRow><TableCell colSpan={8} align="center">
                  {candLoading ? 'جارٍ القراءة…' : 'لا بطاقاتُ تُصلح أطرافاً لوصلة PTP'}
                </TableCell></TableRow>
              ) : candidates.map((c) => (
                <TableRow key={c.deviceId} hover>
                  <TableCell>
                    <Typography variant="body2" fontWeight={600}>{c.name}</Typography>
                    <Typography variant="caption" color="text.secondary" display="block">
                      {[c.vendor, c.model, c.managementIp].filter(Boolean).join(' · ') || '—'}
                    </Typography>
                    {c.parentDeviceId && (
                      <Typography variant="caption" color="text.secondary" display="block">
                        يتبع {c.parentDeviceName || '—'}{c.parentTowerName ? ` على ${c.parentTowerName}` : ''}
                      </Typography>
                    )}
                  </TableCell>
                  <TableCell>{c.towerName || <Chip size="small" color="warning" label="بلا برج" />}</TableCell>
                  <TableCell>{c.mode || '—'}</TableCell>
                  <TableCell><Chip size="small" color={DEVICE_COLOR[c.status] || 'default'} label={DEVICE_LABEL[c.status] || c.status} /></TableCell>
                  <TableCell>
                    <Typography variant="caption">{shortDate(c.lastReadAt)}</Typography>
                    {c.isStale && (
                      <Typography variant="caption" color="text.secondary" display="block">قديمة — تُقرأ العلبةُ من جديد</Typography>
                    )}
                  </TableCell>
                  <TableCell>
                    {c.links?.length ? c.links.map((k: any) => (
                      <Box key={k.linkId} display="flex" gap={0.5} alignItems="center">
                        <Typography variant="caption">{k.side === 'From' ? '→' : '←'} {k.peerName || k.linkName}</Typography>
                        <Chip size="small" variant="outlined" color={STATUS_COLOR[k.status] || 'default'}
                          label={STATUS_LABEL[k.status] || k.status} />
                      </Box>
                    )) : <Typography variant="caption" color="text.secondary">لا شيء</Typography>}
                  </TableCell>
                  <TableCell><Typography variant="caption">{c.reason}</Typography></TableCell>
                  <TableCell align="center">
                    <Button size="small" onClick={() => startFromCandidate(c)}>ابدأ وصلةً منه</Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Paper>

      <Paper sx={{ borderRadius: 3 }}>
        {loading ? <Box p={4}><LinearProgress /></Box> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الوصلة</TableCell>
                <TableCell>من ← إلى</TableCell>
                <TableCell>الدور</TableCell>
                <TableCell>الراديو</TableCell>
                <TableCell align="right">المسافة</TableCell>
                <TableCell align="right">السعة</TableCell>
                <TableCell align="right">الأحمال</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>آخر هبوط</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {links.length === 0 ? (
                <TableRow><TableCell colSpan={10} align="center">لا وصلات مطابقة</TableCell></TableRow>
              ) : links.map((l) => (
                <TableRow key={l.id} hover>
                  <TableCell>
                    <Box display="flex" alignItems="center" gap={0.75}>
                      <LinkIcon fontSize="small" color="action" />
                      <Box>
                        <Typography variant="body2" fontWeight={600}>{l.name}</Typography>
                        <Box display="flex" gap={0.5} mt={0.25}>
                          {l.isBackup && <Chip size="small" variant="outlined" label="احتياطي" />}
                          {l.isExternalTower && <Chip size="small" color="warning" label="برج الغير" />}
                          {l.stale && <Chip size="small" label="بلا قياس" />}
                          {(!l.fromTowerName || !l.toTowerName) && <Chip size="small" color="warning" label="طرف غير مؤكّد" />}
                          {l.relationReview && <Chip size="small" color="warning" variant="outlined" label="يحتاج مراجعة" />}
                        </Box>
                      </Box>
                    </Box>
                  </TableCell>
                  <TableCell>
                    <Typography variant="body2">{l.fromDeviceName || l.fromTowerName || '—'} ← {l.toDeviceName || l.toTowerName || '—'}</Typography>
                    {(l.fromDeviceName || l.toDeviceName) && (
                      <Typography variant="caption" color="text.secondary" display="block">
                        {l.fromTowerName || '—'} ← {l.toTowerName || '—'}
                      </Typography>
                    )}
                    <Box display="flex" gap={0.5} flexWrap="wrap">
                      {['from', 'to'].map((side) => l[`${side}Linked`] && l[`${side}DeviceId`] ? (
                        <Box key={side}>
                          <Button size="small" href={`/radios/history?deviceId=${l[`${side}DeviceId`]}`}>
                            سجل {side === 'from' ? 'الطرف الأول' : 'الطرف الثاني'}
                          </Button>
                          <Button size="small" href={`/radios/impact?deviceId=${l[`${side}DeviceId`]}`}>
                            تأثير {side === 'from' ? 'الطرف الأول' : 'الطرف الثاني'}
                          </Button>
                        </Box>
                      ) : <Typography key={side} variant="caption" color="text.secondary">
                        {side === 'from' ? 'الطرف الأول' : 'الطرف الثاني'} غير مرتبط — لا يُفترض له جهاز
                      </Typography>)}
                    </Box>
                  </TableCell>
                  <TableCell>{ROLES.find((r) => r.value === l.linkRole)?.label.split(' —')[0] || l.linkRole}</TableCell>
                  <TableCell>
                    <Typography variant="caption">
                      {[l.band || l.frequency, l.channelWidth, l.modulation].filter(Boolean).join(' · ') || '—'}
                    </Typography>
                    <Typography variant="caption" color="text.secondary" display="block">
                      {l.fromModel || '—'} ⇄ {l.toModel || '—'}
                    </Typography>
                  </TableCell>
                  <TableCell align="right">{l.distanceKm ? `${l.distanceKm} كم` : '—'}</TableCell>
                  <TableCell align="right">{l.capacityMbps ? `${l.capacityMbps} Mbps` : '—'}</TableCell>
                  <TableCell align="right">
                    {l.txMbps == null && l.rxMbps == null ? '—' : (
                      <Tooltip title={`الإشغال ${l.utilizationPercent == null ? 'غير معروف' : l.utilizationPercent + '%'}`}>
                        <Typography variant="body2">{l.txMbps ?? 0} ⇅ {l.rxMbps ?? 0}</Typography>
                      </Tooltip>
                    )}
                  </TableCell>
                  <TableCell><Chip size="small" color={STATUS_COLOR[l.status] || 'default'} label={STATUS_LABEL[l.status] || l.status} /></TableCell>
                  <TableCell>{shortDate(l.lastDownAt)}</TableCell>
                  <TableCell align="center">
                    <IconButton size="small" onClick={() => openEdit(l)}><EditIcon fontSize="small" /></IconButton>
                    <IconButton size="small" color="error" onClick={() => remove(l.id)}><DeleteIcon fontSize="small" /></IconButton>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Paper>

      <Dialog open={!!editing} onClose={() => setEditing(null)} maxWidth="lg" fullWidth scroll="body">
        <DialogTitle>{editing?.id ? `تعديل الوصلة: ${editing.name}` : 'وصلة PTP جديدة'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="اسم الوصلة" value={form.name}
                helperText="مثال: المزة ← صحنايا"
                onChange={(e) => setForm({ ...form, name: e.target.value })} />
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="الدور" value={form.linkRole}
                onChange={(e) => setForm({ ...form, linkRole: e.target.value })}>
                {ROLES.map((r) => <MenuItem key={r.value} value={r.value}>{r.label}</MenuItem>)}
              </TextField>
            </Grid>
            <Grid item xs={6} md={3}>
              <TextField select fullWidth label="الحالة" value={form.status}
                onChange={(e) => setForm({ ...form, status: e.target.value })}>
                {STATUSES.map((s) => <MenuItem key={s} value={s}>{STATUS_LABEL[s]}</MenuItem>)}
              </TextField>
            </Grid>

            <Grid item xs={12} md={3}>
              {sideSelect('fromTowerSiteId', 'fromDeviceId', 'البرج الأول', 'fromEndpoint')}
            </Grid>
            <Grid item xs={12} md={3}>
              {sideSelect('toTowerSiteId', 'toDeviceId', 'البرج الثاني', 'toEndpoint')}
            </Grid>
            <Grid item xs={12} md={6}>
              <Grid container spacing={1}>
                <Grid item xs={6}>
                  <TextField select fullWidth size="small" label="النطاق" value={form.band}
                    onChange={(e) => setForm({ ...form, band: e.target.value })}>
                    <MenuItem value="">—</MenuItem>
                    {BANDS.map((b) => <MenuItem key={b} value={b}>{b}</MenuItem>)}
                  </TextField>
                </Grid>
                <Grid item xs={6}>
                  <TextField fullWidth size="small" label="التردد" value={form.frequency}
                    onChange={(e) => setForm({ ...form, frequency: e.target.value })} />
                </Grid>
                <Grid item xs={6}>
                  <TextField fullWidth size="small" label="عرض القناة" value={form.channelWidth}
                    placeholder="40 MHz"
                    onChange={(e) => setForm({ ...form, channelWidth: e.target.value })} />
                </Grid>
                <Grid item xs={6}>
                  <TextField fullWidth size="small" label="المحاورة" value={form.modulation}
                    placeholder="1024 QAM"
                    onChange={(e) => setForm({ ...form, modulation: e.target.value })} />
                </Grid>
                <Grid item xs={6}>
                  <TextField fullWidth size="small" label="المسافة (كم)" value={form.distanceKm}
                    onChange={(e) => setForm({ ...form, distanceKm: e.target.value })} />
                </Grid>
                <Grid item xs={6}>
                  <TextField fullWidth size="small" label="السعة (Mbps)" value={form.capacityMbps}
                    onChange={(e) => setForm({ ...form, capacityMbps: e.target.value })} />
                </Grid>
                <Grid item xs={12}>
                  <Box display="flex" gap={1} flexWrap="wrap">
                    <Chip color={form.isBackup ? 'info' : 'default'} label="مسار احتياطي"
                      onClick={() => setForm({ ...form, isBackup: !form.isBackup })} />
                    <Chip color={form.isExternalTower ? 'warning' : 'default'} label="برج غير مملوك"
                      onClick={() => setForm({ ...form, isExternalTower: !form.isExternalTower })} />
                  </Box>
                </Grid>
              </Grid>
            </Grid>

            <Grid item xs={12}><Divider /></Grid>

            {sideFields('from', 'الطرف الأول', savedOf('from'))}
            {sideFields('to', 'الطرف الثاني', savedOf('to'))}

            <Grid item xs={12}>
              <TextField fullWidth multiline minRows={2} label="ملاحظات" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setEditing(null)}>إلغاء</Button>
          <Button variant="contained" disabled={saving} onClick={save}>
            {saving ? 'جارٍ الحفظ…' : 'حفظ'}
          </Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
