import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle,
  FormControlLabel, LinearProgress, MenuItem, Paper, Stack, Switch, Table,
  TableBody, TableCell, TableContainer, TableHead, TableRow, TextField, Typography,
} from '@mui/material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { useConfirm } from '../components/Confirm';
import { ALERT_STATUS, CLOSE_REASON, SEVERITY, clock, metricLabel, severityLabel } from '../services/radioMeta';
import { STATUS_COLORS } from '../theme/charts';

type AlertStatus = 'open' | 'acknowledged' | 'closed';
type Severity = 'info' | 'warning' | 'critical';
interface RadioAlert {
  id: number;
  deviceId: number;
  deviceName: string;
  ruleId: number | null;
  ruleName: string;
  kind: string;
  severity: string;
  status: string;
  title: string;
  details: string;
  observedValue: number | null;
  threshold: number | null;
  sampleCount: number;
  startedAt: string;
  lastSeenAt: string;
  acknowledgedAt: string | null;
  acknowledgedByUserId: number | null;
  closedAt: string | null;
  closeReason: string | null;
}
interface RuleBody {
  name: string;
  metric: string;
  operator: '<' | '>';
  threshold: number;
  consecutiveSamples: number;
  severity: Severity;
  vendorScope: string | null;
  kindScope: string | null;
  enabled: boolean;
  description: string | null;
}
interface Rule extends RuleBody {
  id: number;
  isSystem: boolean;
  openAlerts: number;
  lastTriggeredAt: string | null;
}
interface RuleForm {
  name: string;
  metric: string;
  operator: '<' | '>';
  threshold: string;
  consecutiveSamples: string;
  severity: Severity;
  vendorScope: string;
  kindScope: string;
  enabled: boolean;
  description: string;
}
interface Envelope<T> { success?: boolean; message?: string; data?: T }
interface Evaluation { rules: number; evaluated: number; opened: number; updated: number; closed: number }

const STATES: { value: AlertStatus; label: string }[] = [
  { value: 'open', label: 'مفتوحة' },
  { value: 'acknowledged', label: 'معترف بها' },
  { value: 'closed', label: 'مغلقة' },
];
const severityColor = (value: string) => SEVERITY[value.toLowerCase()]?.color || STATUS_COLORS.unknown;
const positiveInteger = (value: string) => /^\d+$/.test(value) && Number.isSafeInteger(Number(value)) && Number(value) > 0;
const errorText = (error: unknown, fallback: string) => {
  const message = (error as { response?: { data?: { message?: unknown } } })?.response?.data?.message;
  return typeof message === 'string' && message.trim() ? message : fallback;
};
const checked = <T,>(body: Envelope<T>): Envelope<T> => {
  if (body?.success === false) throw { response: { data: body } };
  return body;
};
const emptyForm = (metric: string): RuleForm => ({
  name: '', metric, operator: '<', threshold: '', consecutiveSamples: '3', severity: 'warning',
  vendorScope: '', kindScope: '', enabled: true, description: '',
});
const evidenceNumber = (value: number | null | undefined) => value == null ? 'غير متوفر' : String(value);

export default function RadioAlerts() {
  const { isAdmin, hasPermission } = useAuth();
  const canMutate = isAdmin || hasPermission('radio.alerts');
  const mutationAllowed = useRef(canMutate);
  mutationAllowed.current = canMutate;
  const ask = useConfirm();
  const [params] = useSearchParams();
  const initialStatus = params.get('status');
  const initialDevice = params.get('deviceId') || '';
  const initialLimit = params.get('limit') || '100';
  const [filters, setFilters] = useState({
    status: STATES.some(s => s.value === initialStatus) ? initialStatus as AlertStatus : 'open' as AlertStatus,
    deviceId: positiveInteger(initialDevice) ? Number(initialDevice) : undefined,
    limit: positiveInteger(initialLimit) ? Math.min(Number(initialLimit), 500) : 100,
  });
  const [deviceInput, setDeviceInput] = useState(filters.deviceId?.toString() || '');
  const [limitInput, setLimitInput] = useState(String(filters.limit));
  const [filterError, setFilterError] = useState('');
  const [alerts, setAlerts] = useState<RadioAlert[]>([]);
  const [rules, setRules] = useState<Rule[]>([]);
  const [metrics, setMetrics] = useState<string[]>([]);
  const [alertsLoading, setAlertsLoading] = useState(true);
  const [rulesLoading, setRulesLoading] = useState(true);
  const [metaLoading, setMetaLoading] = useState(true);
  const [alertsError, setAlertsError] = useState('');
  const [rulesError, setRulesError] = useState('');
  const [metaError, setMetaError] = useState('');
  const [mutationError, setMutationError] = useState('');
  const [success, setSuccess] = useState('');
  const [busy, setBusy] = useState(false);
  const mutationLock = useRef(false);
  const alertsRequest = useRef(0);
  const [editor, setEditor] = useState<{ id?: number; isSystem: boolean } | null>(null);
  const [form, setForm] = useState<RuleForm>(() => emptyForm(''));
  const [formError, setFormError] = useState('');

  const loadAlerts = useCallback(async () => {
    const request = ++alertsRequest.current;
    setAlertsLoading(true);
    setAlertsError('');
    try {
      const response = await api.get<Envelope<RadioAlert[]>>('/radios/alerts', { params: filters });
      const body = checked(response.data);
      if (request === alertsRequest.current) setAlerts(body.data ?? []);
    } catch (error) {
      if (request === alertsRequest.current) setAlertsError(errorText(error, 'تعذّر تحميل التنبيهات؛ البيانات المعروضة قديمة إن وجدت'));
    } finally {
      if (request === alertsRequest.current) setAlertsLoading(false);
    }
  }, [filters]);

  const loadRules = useCallback(async () => {
    setRulesLoading(true);
    setRulesError('');
    try {
      const response = await api.get<Envelope<Rule[]>>('/radios/alert-rules');
      setRules(checked(response.data).data ?? []);
    } catch (error) {
      setRulesError(errorText(error, 'تعذّر تحميل قواعد التنبيه؛ البيانات المعروضة قديمة إن وجدت'));
    } finally { setRulesLoading(false); }
  }, []);

  const loadMeta = useCallback(async () => {
    setMetaLoading(true);
    setMetaError('');
    try {
      const response = await api.get<Envelope<{ metrics: string[] }>>('/radios/meta');
      const available = checked(response.data).data?.metrics;
      setMetrics(Array.isArray(available) ? [...new Set(available.filter(m => typeof m === 'string' && m.trim()))] : []);
    } catch (error) {
      setMetrics([]);
      setMetaError(errorText(error, 'تعذّر تحميل المقاييس المتاحة؛ لا يمكن حفظ قاعدة قبل قراءتها'));
    } finally { setMetaLoading(false); }
  }, []);

  useEffect(() => {
    void loadAlerts();
    return () => { alertsRequest.current++; };
  }, [loadAlerts]);
  useEffect(() => { void loadRules(); void loadMeta(); }, [loadRules, loadMeta]);

  const mutate = async (
    request: () => Promise<{ data: Envelope<unknown> }>,
    fallback: string,
    done: (body: Envelope<unknown>) => void,
    confirm?: () => Promise<boolean>,
  ) => {
    if (!mutationAllowed.current || mutationLock.current) return;
    mutationLock.current = true;
    setBusy(true);
    setMutationError('');
    setSuccess('');
    try {
      if (confirm && !await confirm()) return;
      // قد تُسحب الصلاحية بينما حوار التأكيد مفتوح.
      if (!mutationAllowed.current) return;
      const response = await request();
      done(checked(response.data));
      await Promise.all([loadAlerts(), loadRules()]);
    } catch (error) {
      const message = errorText(error, fallback);
      setMutationError(message);
      if (editor) setFormError(message);
    } finally {
      mutationLock.current = false;
      setBusy(false);
    }
  };

  const evaluate = () => mutate(
    () => api.post('/radios/alerts/evaluate'), 'تعذّر تقييم التنبيهات',
    body => {
      const summary = body.data as Evaluation | undefined;
      setSuccess(body.message || (summary
        ? `اكتمل التقييم: فُتح ${summary.opened}، وحُدّث ${summary.updated}، وأُغلق ${summary.closed}`
        : 'اكتمل تقييم التنبيهات'));
    },
  );
  const acknowledge = (alert: RadioAlert) => {
    if (alert.status.toLowerCase() !== 'open') return;
    void mutate(() => api.post(`/radios/alerts/${alert.id}/acknowledge`), 'تعذّر الاعتراف بالتنبيه',
      body => setSuccess(body.message || 'تم الاعتراف بالتنبيه'));
  };
  const closeAlert = (alert: RadioAlert) => {
    if (!['open', 'acknowledged'].includes(alert.status.toLowerCase())) return;
    void mutate(() => api.post(`/radios/alerts/${alert.id}/close`), 'تعذّر إغلاق التنبيه',
      body => setSuccess(body.message || 'أُغلق التنبيه يدوياً'),
      () => ask(`إغلاق التنبيه «${alert.title}» يدوياً؟ سيبقى السجل محفوظاً، ولا يعني الإغلاق أن الجهاز تعافى.`,
        { title: 'إغلاق التنبيه', confirmText: 'إغلاق', danger: true }));
  };
  const deleteRule = (rule: Rule) => {
    void mutate(() => api.delete(`/radios/alert-rules/${rule.id}`), 'تعذّر حذف قاعدة التنبيه',
      body => setSuccess(body.message || 'حُذفت القاعدة وأُغلقت تنبيهاتها الحيّة'),
      () => ask(`حذف القاعدة «${rule.name}»؟ ستُغلق تنبيهاتها الحيّة (${rule.openAlerts}) وتبقى التنبيهات القديمة محفوظة.`,
        { title: 'حذف قاعدة التنبيه', confirmText: 'حذف', danger: true }));
  };
  const openEditor = (rule?: Rule) => {
    if (!canMutate || busy) return;
    setFormError('');
    setMutationError('');
    setEditor({ id: rule?.id, isSystem: rule?.isSystem ?? false });
    setForm(rule ? {
      name: rule.name, metric: rule.metric, operator: rule.operator,
      threshold: String(rule.threshold), consecutiveSamples: String(rule.consecutiveSamples),
      severity: rule.severity, vendorScope: rule.vendorScope ?? '', kindScope: rule.kindScope ?? '',
      enabled: rule.enabled, description: rule.description ?? '',
    } : emptyForm(metrics[0] || ''));
  };
  const saveRule = () => {
    if (!canMutate || !editor || busy) return;
    if (!form.name.trim() || form.name.trim().length > 120) {
      setFormError('اسم القاعدة مطلوب ولا يتجاوز ١٢٠ حرفاً'); return;
    }
    if (!metrics.includes(form.metric)) { setFormError('اختر مقياساً متاحاً من الخادم'); return; }
    if (!form.threshold.trim() || !Number.isFinite(Number(form.threshold))) {
      setFormError('الحد يجب أن يكون رقماً صالحاً'); return;
    }
    if (!positiveInteger(form.consecutiveSamples) || Number(form.consecutiveSamples) > 24) {
      setFormError('عدد العينات المتتالية يجب أن يكون عدداً صحيحاً بين ١ و٢٤'); return;
    }
    const body: RuleBody = {
      name: form.name.trim(), metric: form.metric, operator: form.operator,
      threshold: Number(form.threshold), consecutiveSamples: Number(form.consecutiveSamples),
      severity: form.severity, vendorScope: form.vendorScope.trim() || null,
      kindScope: form.kindScope.trim() || null, enabled: form.enabled,
      description: form.description.trim() || null,
    };
    setFormError('');
    void mutate(() => editor.id ? api.put(`/radios/alert-rules/${editor.id}`, body) : api.post('/radios/alert-rules', body),
      'تعذّر حفظ قاعدة التنبيه', response => {
        setEditor(null);
        setSuccess(response.message || 'حُفظت قاعدة التنبيه');
      });
  };
  const applyFilters = () => {
    if (deviceInput.trim() && !positiveInteger(deviceInput.trim())) {
      setFilterError('رقم الجهاز يجب أن يكون عدداً صحيحاً موجباً'); return;
    }
    if (!positiveInteger(limitInput) || Number(limitInput) > 500) {
      setFilterError('عدد النتائج يجب أن يكون بين ١ و٥٠٠'); return;
    }
    setFilterError('');
    setFilters(current => ({ ...current, deviceId: deviceInput.trim() ? Number(deviceInput) : undefined, limit: Number(limitInput) }));
  };
  const refresh = () => { void loadAlerts(); void loadRules(); void loadMeta(); };

  return (
    <Box dir="rtl">
      <Stack spacing={2}>
        <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2} alignItems="center" justifyContent="space-between">
          <Typography component="h1" variant="h5">تنبيهات الراديو</Typography>
          <Stack direction="row" spacing={1}>
            <Button onClick={refresh} disabled={alertsLoading || rulesLoading || metaLoading || busy}>تحديث</Button>
            {canMutate && <Button variant="contained" onClick={evaluate} disabled={busy}>تقييم التنبيهات</Button>}
          </Stack>
        </Stack>
        <Typography color="text.secondary">التقييم يقرأ القياسات المحفوظة ولا يغيّر إعدادات الأجهزة. الاعتراف لا يعني التعافي.</Typography>
        {!canMutate && <Alert severity="info">هذه الشاشة للقراءة فقط؛ تغيير التنبيهات والقواعد يحتاج صلاحية إدارة التنبيهات.</Alert>}
        {mutationError && <Alert severity="error">{mutationError}</Alert>}
        {success && <Alert severity="success">{success}</Alert>}
        {busy && <LinearProgress aria-label="جار تنفيذ العملية" />}
        <Paper sx={{ p: 2 }}>
          <Stack direction="row" spacing={1} sx={{ mb: 2 }}>
            {STATES.map(state => <Button key={state.value} variant={filters.status === state.value ? 'contained' : 'outlined'}
              aria-pressed={filters.status === state.value} disabled={busy}
              onClick={() => { setSuccess(''); setFilters(current => ({ ...current, status: state.value })); }}>
              {state.label}
            </Button>)}
          </Stack>
          <Box component="form" onSubmit={event => { event.preventDefault(); applyFilters(); }}>
            <Stack direction={{ xs: 'column', sm: 'row' }} spacing={2}>
              <TextField label="رقم الجهاز" value={deviceInput} onChange={event => setDeviceInput(event.target.value)}
                size="small" inputProps={{ inputMode: 'numeric' }} helperText="فارغ لعرض جميع الأجهزة" />
              <TextField label="عدد النتائج" value={limitInput} onChange={event => setLimitInput(event.target.value)}
                size="small" inputProps={{ inputMode: 'numeric' }} helperText="بين ١ و٥٠٠" />
              <Button type="submit" disabled={busy}>تطبيق المرشحات</Button>
            </Stack>
          </Box>
          {filterError && <Alert severity="error" sx={{ mt: 1 }}>{filterError}</Alert>}
        </Paper>
        {alertsLoading && <LinearProgress aria-label="جار تحميل التنبيهات" />}
        {alertsError && <Alert severity="error">{alertsError}</Alert>}
        {!alertsLoading && !alertsError && alerts.length === 0 && <Alert severity="info">لا توجد تنبيهات مطابقة للمرشحات.</Alert>}
        {!alertsLoading && alerts.map(alert => {
          const state = alert.status.toLowerCase();
          const stateKey = state === 'open' ? 'Open' : state === 'acknowledged' ? 'Acknowledged' : state === 'closed' ? 'Closed' : '';
          return <Paper key={alert.id} component="article" aria-label={alert.title} sx={{ p: 2 }}>
            <Stack spacing={1}>
              <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap">
                <Typography component="h2" variant="h6">{alert.title}</Typography>
                <Chip size="small" variant="outlined" label={severityLabel(alert.severity)}
                  sx={{ color: severityColor(alert.severity), borderColor: severityColor(alert.severity) }} />
                <Chip size="small" label={ALERT_STATUS[stateKey] || 'حالة غير معروفة'} />
              </Stack>
              <Typography>الجهاز: {alert.deviceName} — القاعدة: {alert.ruleName || 'غير متوفرة'}{alert.ruleId == null ? ' (حُذفت القاعدة)' : ` (${alert.ruleId})`}</Typography>
              <Typography sx={{ whiteSpace: 'pre-wrap' }}>{alert.details || 'لا توجد تفاصيل إضافية'}</Typography>
              <Typography>الدليل: {metricLabel(alert.kind)} — القيمة المرصودة: {evidenceNumber(alert.observedValue)} — الحد: {evidenceNumber(alert.threshold)} — العينات المتتالية: {alert.sampleCount}</Typography>
              <Typography variant="body2">بداية التنبيه: {clock(alert.startedAt)} — آخر رصد: {clock(alert.lastSeenAt)}</Typography>
              <Typography variant="body2">وقت الاعتراف: {clock(alert.acknowledgedAt)} — رقم الموظف: {evidenceNumber(alert.acknowledgedByUserId)}</Typography>
              <Typography variant="body2">وقت الإغلاق: {clock(alert.closedAt)} — السبب: {alert.closeReason ? CLOSE_REASON[alert.closeReason] || 'سبب غير معروف' : '—'}</Typography>
              <Stack direction="row" spacing={1} flexWrap="wrap">
                <Button component={Link} to={`/radios/history?deviceId=${alert.deviceId}`}>تاريخ الجهاز</Button>
                <Button component={Link} to={`/radios/impact?deviceId=${alert.deviceId}`}>دائرة الأثر</Button>
                {canMutate && state === 'open' && <Button disabled={busy} onClick={() => acknowledge(alert)} aria-label={`الاعتراف بالتنبيه ${alert.id}`}>الاعتراف</Button>}
                {canMutate && ['open', 'acknowledged'].includes(state) && <Button color="error" disabled={busy}
                  onClick={() => closeAlert(alert)} aria-label={`إغلاق التنبيه ${alert.id}`}>إغلاق</Button>}
              </Stack>
            </Stack>
          </Paper>;
        })}
        <Stack direction="row" justifyContent="space-between" alignItems="center">
          <Typography component="h2" variant="h6">قواعد التنبيه</Typography>
          {canMutate && <Button onClick={() => openEditor()} disabled={busy || metaLoading || metrics.length === 0}>قاعدة جديدة</Button>}
        </Stack>
        {metaLoading && <LinearProgress aria-label="جار تحميل المقاييس" />}
        {metaError && <Alert severity="error">{metaError}</Alert>}
        {!metaLoading && !metaError && metrics.length === 0 && <Alert severity="warning">لم يوفّر الخادم مقاييس للقواعد؛ إنشاء القواعد وحفظها غير متاح.</Alert>}
        {rulesLoading && <LinearProgress aria-label="جار تحميل القواعد" />}
        {rulesError && <Alert severity="error">{rulesError}</Alert>}
        {!rulesLoading && !rulesError && rules.length === 0 && <Alert severity="info">لا توجد قواعد تنبيه.</Alert>}
        {!rulesLoading && rules.length > 0 && <TableContainer component={Paper}>
          <Table aria-label="قواعد التنبيه">
            <TableHead><TableRow>
              <TableCell>القاعدة</TableCell><TableCell>شرط التنبيه</TableCell><TableCell>النطاق</TableCell>
              <TableCell>الحالة والشدة</TableCell><TableCell>التنبيهات الحيّة وآخر تشغيل</TableCell>
              {canMutate && <TableCell>الإجراءات</TableCell>}
            </TableRow></TableHead>
            <TableBody>{rules.map(rule => <TableRow key={rule.id}>
              <TableCell>{rule.name}{rule.isSystem && <Chip size="small" label="قاعدة النظام" sx={{ m: 1 }} />}
                <Typography variant="body2" color="text.secondary">{rule.description || 'بلا وصف'}</Typography>
              </TableCell>
              <TableCell>{metricLabel(rule.metric)} {rule.operator === '>' ? 'أكبر من' : 'أقل من'} {rule.threshold}
                <Typography variant="body2">العينات المتتالية: {rule.consecutiveSamples}</Typography>
              </TableCell>
              <TableCell>الشركة: {rule.vendorScope || 'كل الشركات'}<br />النوع: {rule.kindScope || 'كل الأنواع'}</TableCell>
              <TableCell>{rule.enabled ? 'مفعّلة' : 'معطّلة'}<br />{severityLabel(rule.severity)}</TableCell>
              <TableCell>{rule.openAlerts}<br />{clock(rule.lastTriggeredAt)}</TableCell>
              {canMutate && <TableCell>
                <Button disabled={busy} onClick={() => openEditor(rule)} aria-label={`تعديل القاعدة ${rule.name}`}>تعديل</Button>
                <Button color="error" disabled={busy} onClick={() => deleteRule(rule)} aria-label={`حذف القاعدة ${rule.name}`}>حذف</Button>
              </TableCell>}
            </TableRow>)}</TableBody>
          </Table>
        </TableContainer>}
      </Stack>
      <Dialog open={canMutate && !!editor} onClose={() => { if (!busy) setEditor(null); }} maxWidth="sm" fullWidth dir="rtl" aria-labelledby="radio-rule-title">
        <DialogTitle id="radio-rule-title">{editor?.id ? 'تعديل قاعدة التنبيه' : 'قاعدة تنبيه جديدة'}</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            {/* علامة النظام وصفية في العقد الحالي وليست حقلاً قابلاً للإرسال. */}
            {editor?.isSystem && <Alert severity="info">هذه قاعدة من قواعد النظام الجاهزة.</Alert>}
            {formError && <Alert severity="error">{formError}</Alert>}
            {(metaLoading || !metrics.includes(form.metric)) && <Alert severity="warning">اختر مقياساً من المقاييس المتاحة قبل الحفظ.</Alert>}
            <TextField label="اسم القاعدة" value={form.name} disabled={busy} inputProps={{ maxLength: 120 }}
              onChange={event => setForm(current => ({ ...current, name: event.target.value }))} />
            <TextField select label="المقياس" value={metrics.includes(form.metric) ? form.metric : ''} disabled={busy || metaLoading || metrics.length === 0}
              onChange={event => setForm(current => ({ ...current, metric: event.target.value }))}>
              {metrics.map(metric => <MenuItem key={metric} value={metric}>{metricLabel(metric)}</MenuItem>)}
            </TextField>
            <TextField select label="المقارنة" value={form.operator} disabled={busy}
              onChange={event => setForm(current => ({ ...current, operator: event.target.value as '<' | '>' }))}>
              <MenuItem value="<">أقل من</MenuItem><MenuItem value=">">أكبر من</MenuItem>
            </TextField>
            <TextField label="الحد" type="number" value={form.threshold} disabled={busy} inputProps={{ step: 'any' }}
              onChange={event => setForm(current => ({ ...current, threshold: event.target.value }))} />
            <TextField label="العينات المتتالية" type="number" value={form.consecutiveSamples} disabled={busy} inputProps={{ min: 1, max: 24, step: 1 }}
              helperText="عدد صحيح بين ١ و٢٤" onChange={event => setForm(current => ({ ...current, consecutiveSamples: event.target.value }))} />
            <TextField select label="الشدة" value={form.severity} disabled={busy}
              onChange={event => setForm(current => ({ ...current, severity: event.target.value as Severity }))}>
              {(['info', 'warning', 'critical'] as const).map(severity => <MenuItem key={severity} value={severity}>{severityLabel(severity)}</MenuItem>)}
            </TextField>
            <TextField label="نطاق الشركة" value={form.vendorScope} disabled={busy} inputProps={{ maxLength: 24 }} helperText="فارغ لكل الشركات"
              onChange={event => setForm(current => ({ ...current, vendorScope: event.target.value }))} />
            <TextField label="نطاق النوع" value={form.kindScope} disabled={busy} inputProps={{ maxLength: 16 }} helperText="فارغ لكل أنواع الأجهزة"
              onChange={event => setForm(current => ({ ...current, kindScope: event.target.value }))} />
            <TextField label="الوصف" value={form.description} multiline minRows={2} disabled={busy} inputProps={{ maxLength: 400 }}
              onChange={event => setForm(current => ({ ...current, description: event.target.value }))} />
            <FormControlLabel label="القاعدة مفعّلة" control={<Switch checked={form.enabled} disabled={busy}
              onChange={event => setForm(current => ({ ...current, enabled: event.target.checked }))} />} />
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button disabled={busy} onClick={() => setEditor(null)}>تراجع</Button>
          {canMutate && <Button variant="contained" disabled={busy || metaLoading || !metrics.includes(form.metric)} onClick={saveRule}>حفظ القاعدة</Button>}
        </DialogActions>
      </Dialog>
    </Box>
  );
}
