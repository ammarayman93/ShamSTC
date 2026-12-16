import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Link as RouterLink, useSearchParams } from 'react-router-dom';
import {
  Alert, Autocomplete, Box, Button, Chip, LinearProgress, Link, MenuItem, Paper,
  Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TextField,
  Typography,
} from '@mui/material';
import api from '../services/api';
import { STATUS_COLORS } from '../theme/charts';

// العقود من RadioDtos؛ التصنيف والحساب للخادم، لا لاستنتاج علاقات من الجرد.
export interface RadioImpactNode {
  deviceId: number;
  name: string | null;
  role: string | null;
  kind: string | null;
  lifecycle: string | null;
  status: string | null;
  towerSiteId: number | null;
  tower: string | null;
  depth: number;
  via: string | null;
  viaLinkId: number | null;
  viaLinkName: string | null;
  connectedClients: number | null;
  clientsReadAt: string | null;
  linkedClientName: string | null;
  reason: string | null;
}

export interface RadioImpactResponse {
  scope: 'device' | 'site' | 'simulate';
  deviceId: number | null;
  deviceName: string | null;
  siteId: number | null;
  siteName: string | null;
  at: string;
  failed: RadioImpactNode[];
  direct: RadioImpactNode[];
  transitive: RadioImpactNode[];
  surviving: RadioImpactNode[];
  needsReview: RadioImpactNode[];
  unlinked: RadioImpactNode[];
  detached: RadioImpactNode[];
  warnings: string[];
  loops: string[];
  devicesDown: number;
  pendingReview: number;
  subscribersFromCards: number;
  linkedClientRecords: number;
  subscribersFloor: number;
  nodesWithoutReading: number;
  staleReadings: number;
  feedRoots: number;
  ambiguousLinks: number;
}

export interface RadioGraphHealthResponse {
  devices: number;
  parentEdges: number;
  linkEdges: number;
  feedRoots: number;
  alive: number;
  detached: number;
  needsReview: number;
  unlinked: number;
  ambiguousLinks: number;
  linksMissingDevice: number;
  loops: string[];
  heads: { deviceId: number; name: string | null; tower: string | null; downstream: number; subscribersFloor: number }[];
  warnings: string[];
}

interface InventoryDevice {
  id: number;
  name: string;
  towerSiteId: number | null;
  towerSiteName: string | null;
}

type Classification = 'failed' | 'direct' | 'transitive' | 'surviving' | 'needsReview' | 'unlinked' | 'detached';
const classificationColor: Record<string, string> = {
  error: STATUS_COLORS.offline, warning: STATUS_COLORS.degraded,
  success: STATUS_COLORS.online, info: STATUS_COLORS.unknown, default: STATUS_COLORS.stale,
};
const classifications: { key: Classification; title: string; note: string; color: 'error' | 'warning' | 'success' | 'info' | 'default' }[] = [
  { key: 'failed', title: 'الأجهزة المفترضة متوقفة', color: 'error', note: 'الأجهزة المختارة في السيناريو، وليس أمراً بإيقافها أو تقريراً عن عطل حي.' },
  { key: 'direct', title: 'الأثر المباشر', color: 'error', note: 'أجهزة صنفها الخادم متأثرة مباشرة بفقد التغذية المسجلة.' },
  { key: 'transitive', title: 'الأثر المتسلسل', color: 'warning', note: 'أجهزة متأثرة عبر سلسلة علاقات مسجلة، وليست علاقات مفترضة من وجودها على البرج نفسه.' },
  { key: 'surviving', title: 'الأجهزة الناجية', color: 'success', note: 'بقي لها وصول إلى رأس تغذية في الحساب عبر طريق آخر؛ السبب والشاهد كما أعادهما الخادم.' },
  { key: 'needsReview', title: 'أجهزة تحتاج مراجعة', color: 'warning', note: 'أثر مسجل على أجهزة لم تعتمد بعد؛ لا تدمج مع المتأثرة المعتمدة ولا مع الأجهزة بلا علاقة.' },
  { key: 'unlinked', title: 'أجهزة بلا علاقة مسجلة', color: 'info', note: 'لا أب ولا وصلة مسجلة في نطاق السؤال. غياب العلاقة ليس إثباتاً لعدم وجود ارتباط ميداني ولا حالة تحتاج مراجعة بحد ذاتها.' },
  { key: 'detached', title: 'أجهزة منفصلة عن رأس التغذية', color: 'default', note: 'لم تكن تصلها تغذية مثبتة من رأس قبل السيناريو؛ لا تنسب إلى انقطاع سببه هذا السيناريو.' },
];

const labels: Record<string, string> = {
  Transmitter: 'مرسل', Receiver: 'مستقبل', Unknown: 'غير محدد',
  Approved: 'معتمد', Pending: 'قيد المراجعة', Rejected: 'مرفوض',
  Online: 'متصل وفق الحالة المسجلة', Offline: 'غير متصل وفق الحالة المسجلة',
  Unreachable: 'تعذر الوصول', NeedsConfig: 'يلزم إعداد الوصول',
};
const text = (value: string | null | undefined) => value || 'غير مسجل';
const label = (value: string | null) => value ? labels[value] || 'غير معروف' : 'غير مسجل';
const count = (value: number | null | undefined) => value == null ? 'غير متاح' : value.toLocaleString('ar-SY');
const clock = (value: string | null) => value && Number.isFinite(Date.parse(value))
  ? new Date(value).toLocaleString('ar-SY') : 'وقت غير مسجل أو غير صالح';
const deviceLabel = (device: InventoryDevice) => `${device.name} (#${device.id})`;

function readData<T>(response: { data?: { success?: boolean; data?: T } }): T {
  if (response.data?.success === false || response.data?.data == null) throw new Error('Missing radio response');
  return response.data.data;
}

function Messages({ title, items, empty }: { title: string; items: string[]; empty: string }) {
  return (
    <Box component="section" aria-label={title}>
      <Typography component="h3" variant="subtitle1">{title} ({count(items.length)})</Typography>
      {items.length > 0 ? (
        <Box component="ul" sx={{ m: 0, paddingInlineStart: 3 }}>
          {items.map((message, index) => <li key={index}>{message}</li>)}
        </Box>
      ) : <Typography color="text.secondary" variant="body2">{empty}</Typography>}
    </Box>
  );
}

function Metrics({ title, rows }: { title: string; rows: [string, number][] }) {
  return (
    <TableContainer>
      <Table size="small" aria-label={title}>
        <TableBody>
          {rows.map(([name, value]) => (
            <TableRow key={name}>
              <TableCell component="th" scope="row">{name}</TableCell>
              <TableCell align="right">{count(value)}</TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </TableContainer>
  );
}

function NodeTable({ classification, nodes, at }: { classification: typeof classifications[number]; nodes: RadioImpactNode[]; at: string }) {
  const reference = Number.isFinite(Date.parse(at)) ? Date.parse(at) : Date.now();
  return (
    <Paper component="section" variant="outlined" sx={{ p: 2 }} aria-labelledby={`impact-${classification.key}`}>
      <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 1 }}>
        <Typography id={`impact-${classification.key}`} component="h3" variant="h6">{classification.title}</Typography>
        <Chip size="small" variant="outlined" label={count(nodes.length)}
          sx={{ color: classificationColor[classification.color], borderColor: classificationColor[classification.color] }} />
      </Stack>
      <Typography color="text.secondary" variant="body2" sx={{ mb: 1 }}>{classification.note}</Typography>
      <TableContainer>
        <Table size="small" aria-label={classification.title} sx={{ minWidth: 1700 }}>
          <TableHead>
            <TableRow>
              {['رقم الجهاز', 'الاسم', 'الدور', 'النوع', 'الاعتماد', 'الحالة المسجلة', 'البرج', 'العمق',
                'شاهد التغذية', 'رقم الوصلة', 'اسم الوصلة', 'آخر عدد عملاء مقروء', 'وقت القراءة وحداثتها',
                'العميل المرتبط', 'السبب', 'التاريخ'].map((heading) => <TableCell key={heading}>{heading}</TableCell>)}
            </TableRow>
          </TableHead>
          <TableBody>
            {nodes.length === 0 && <TableRow><TableCell colSpan={16}>لا أجهزة في هذا التصنيف ضمن النتيجة.</TableCell></TableRow>}
            {nodes.map((node, index) => {
              const readAt = node.clientsReadAt ? Date.parse(node.clientsReadAt) : NaN;
              const stale = Number.isFinite(readAt) && reference - readAt > 24 * 60 * 60 * 1000;
              return (
                <TableRow key={`${node.deviceId}-${index}`}>
                  <TableCell>{count(node.deviceId)}</TableCell>
                  <TableCell component="th" scope="row">{text(node.name)}</TableCell>
                  <TableCell>{label(node.role)}</TableCell>
                  <TableCell>{node.kind ? ({ PtP: 'نقطة إلى نقطة', Sector: 'قطاع', Omni: 'متعدد الاتجاهات', CPE: 'جهاز مشترك', Dish: 'طبق', Unknown: 'غير محدد' } as Record<string, string>)[node.kind] || 'نوع غير محدد' : 'غير مسجل'}</TableCell>
                  <TableCell>{label(node.lifecycle)}</TableCell>
                  <TableCell>{label(node.status)}</TableCell>
                  <TableCell>{text(node.tower)}{node.towerSiteId != null && ` (#${node.towerSiteId})`}</TableCell>
                  <TableCell>{count(node.depth)}</TableCell>
                  <TableCell>{text(node.via)}</TableCell>
                  <TableCell>{node.viaLinkId == null ? 'غير مسجل' : count(node.viaLinkId)}</TableCell>
                  <TableCell>{text(node.viaLinkName)}</TableCell>
                  <TableCell>{node.connectedClients == null ? 'غير مقروء — ليس صفراً' : count(node.connectedClients)}</TableCell>
                  <TableCell>
                    {clock(node.clientsReadAt)}
                    {node.connectedClients != null && (
                      <Typography variant="caption" display="block" color={stale || !Number.isFinite(readAt) ? 'warning.main' : 'text.secondary'}>
                        {!Number.isFinite(readAt) ? 'العدد بلا وقت قراءة موثوق — حداثته غير مؤكدة'
                          : stale ? 'قراءة قديمة — أقدم من 24 ساعة' : 'آخر قراءة مسجلة — ليست عدداً لحظياً'}
                      </Typography>
                    )}
                  </TableCell>
                  <TableCell>{text(node.linkedClientName)}</TableCell>
                  <TableCell>{text(node.reason)}</TableCell>
                  <TableCell><Link component={RouterLink} to={`/radios/history?deviceId=${node.deviceId}`}>تاريخ الجهاز</Link></TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
      </TableContainer>
    </Paper>
  );
}

export default function RadioImpact() {
  const [params, setParams] = useSearchParams();
  const rawDeviceId = params.get('deviceId');
  const deviceId = rawDeviceId && /^\d+$/.test(rawDeviceId) && Number(rawDeviceId) > 0 && Number(rawDeviceId) <= 2147483647
    ? Number(rawDeviceId) : null;
  const [inventory, setInventory] = useState<InventoryDevice[]>([]);
  const [inventoryLoading, setInventoryLoading] = useState(true);
  const [inventoryError, setInventoryError] = useState('');
  const [health, setHealth] = useState<RadioGraphHealthResponse | null>(null);
  const [healthLoading, setHealthLoading] = useState(true);
  const [healthError, setHealthError] = useState('');
  const [reload, setReload] = useState(0);
  const [selected, setSelected] = useState<InventoryDevice[]>([]);
  const [siteId, setSiteId] = useState('');
  const [impact, setImpact] = useState<RadioImpactResponse | null>(null);
  const [impactLoading, setImpactLoading] = useState(false);
  const [impactError, setImpactError] = useState('');
  const requestId = useRef(0);

  useEffect(() => {
    let active = true;
    setInventoryLoading(true);
    setHealthLoading(true);
    setInventoryError('');
    setHealthError('');
    setHealth(null);
    api.get('/radios').then((response) => {
      const devices = readData<InventoryDevice[]>(response);
      if (!Array.isArray(devices)) throw new Error('Invalid inventory');
      if (active) setInventory(devices);
    }).catch(() => {
      if (active) {
        setInventory([]);
        setInventoryError('تعذر تحميل جرد أجهزة الراديو. أعد المحاولة؛ لا يمكن اختيار أجهزة للمحاكاة دون جرد.');
      }
    }).finally(() => { if (active) setInventoryLoading(false); });
    api.get('/radios/graph/health').then((response) => {
      const data = readData<RadioGraphHealthResponse>(response);
      if (active) setHealth(data);
    }).catch(() => {
      if (active) setHealthError('تعذر تحميل صحة العلاقات المسجلة. لا يمكن اعتبار غياب البيانات دليلاً على سلامة الشبكة.');
    }).finally(() => { if (active) setHealthLoading(false); });
    return () => { active = false; };
  }, [reload]);

  const loadImpact = useCallback(async (url: string, deviceIds?: number[]) => {
    const current = ++requestId.current;
    setImpactLoading(true);
    setImpactError('');
    setImpact(null);
    try {
      const response = deviceIds ? await api.post(url, { deviceIds }) : await api.get(url);
      const result = readData<RadioImpactResponse>(response);
      if (current === requestId.current) setImpact(result);
    } catch {
      if (current === requestId.current) setImpactError('تعذر حساب الأثر من السجل. أعد المحاولة؛ فشل الطلب لا يعني عدم وجود أثر.');
    } finally {
      if (current === requestId.current) setImpactLoading(false);
    }
  }, []);

  const invalidateImpact = useCallback(() => { ++requestId.current; }, []);
  useEffect(() => {
    if (deviceId != null) {
      void loadImpact(`/radios/${deviceId}/impact`);
    } else {
      invalidateImpact();
      setImpact(null);
      setImpactLoading(false);
      setImpactError('');
    }
    return invalidateImpact;
  }, [deviceId, loadImpact, invalidateImpact]);

  useEffect(() => {
    setSelected(inventory.filter((device) => device.id === deviceId));
  }, [deviceId, inventory]);

  const sites = useMemo(() => {
    const byId = new Map<number, string>();
    inventory.forEach((device) => {
      if (device.towerSiteId != null) byId.set(device.towerSiteId, device.towerSiteName || `موقع #${device.towerSiteId}`);
    });
    return Array.from(byId, ([id, name]) => ({ id, name }));
  }, [inventory]);
  const selectedIds = [...new Set(selected.map((device) => device.id))];
  const invalidSelection = selectedIds.length === 0 || selectedIds.length > 50;
  const selectDevice = (value: string) => {
    const next = new URLSearchParams(params);
    if (value) next.set('deviceId', value);
    else next.delete('deviceId');
    setSiteId('');
    setParams(next);
  };

  return (
    <Box dir="rtl" sx={{ p: { xs: 1, md: 3 }, color: 'text.primary' }}>
      <Stack spacing={2}>
        <Box>
          <Typography component="h1" variant="h4">دائرة أثر الراديو — ماذا لو؟</Typography>
          <Typography color="text.secondary">قراءة فقط · تتطلب صلاحية عرض الراديو · حساب للسجل دون أوامر للأجهزة أو تغيير إعداداتها.</Typography>
        </Box>
        <Alert severity="info">
          هذه محاكاة وليست حالة الشبكة الحية. نعتمد العلاقات المسجلة فقط؛ لا نستنتج وصلة من تشابه الأسماء أو اشتراك البرج.
          قد ينقذ طريق تغذية بديل جهازاً. عدد المشتركين حد أدنى تقديري وليس عدداً دقيقاً أو لحظياً، ولا نجمعه مع سجلات العملاء كي لا نكرر العد.
          القراءة القديمة أو الغائبة تعني نقص المعرفة، لا صفراً.
        </Alert>

        <Paper variant="outlined" sx={{ p: 2 }}>
          <Stack spacing={2}>
            <Typography component="h2" variant="h6">اختيار السيناريو</Typography>
            {inventoryLoading && <LinearProgress aria-label="تحميل جرد الأجهزة" />}
            {inventoryError && <Alert severity="error">{inventoryError}</Alert>}
            {!inventoryLoading && !inventoryError && inventory.length === 0 && <Alert severity="info">لا أجهزة في الجرد المسجل.</Alert>}
            {rawDeviceId != null && deviceId == null && <Alert severity="warning">رقم الجهاز في الرابط غير صالح. اختر جهازاً من الجرد.</Alert>}
            <Stack direction={{ xs: 'column', md: 'row' }} spacing={2}>
              <TextField select fullWidth label="الجهاز لعرض الأثر" value={deviceId == null ? '' : String(deviceId)}
                disabled={inventoryLoading || impactLoading} onChange={(event) => selectDevice(event.target.value)}>
                <MenuItem value="">اختر جهازاً</MenuItem>
                {deviceId != null && !inventory.some((device) => device.id === deviceId) && <MenuItem value={String(deviceId)}>جهاز #{deviceId} من الرابط</MenuItem>}
                {inventory.map((device) => <MenuItem key={device.id} value={String(device.id)}>{deviceLabel(device)}</MenuItem>)}
              </TextField>
              <Button variant="outlined" disabled={deviceId == null || impactLoading}
                onClick={() => { if (deviceId != null) void loadImpact(`/radios/${deviceId}/impact`); }} sx={{ minWidth: 160 }}>عرض أثر الجهاز</Button>
            </Stack>
            <Autocomplete multiple disableCloseOnSelect options={inventory} value={selected}
              disabled={inventoryLoading || !!inventoryError || impactLoading}
              getOptionLabel={deviceLabel} isOptionEqualToValue={(option, value) => option.id === value.id}
              onChange={(_, devices) => setSelected(devices)}
              renderInput={(input) => <TextField {...input} label="أجهزة المحاكاة" helperText="اختر من جهاز واحد إلى 50 جهازاً. تغيير الاختيار لا يرسل محاكاة؛ اضغط الزر صراحة." />} />
            {selectedIds.length > 50 && <Alert severity="warning">الحد الأقصى للمحاكاة 50 جهازاً.</Alert>}
            <Button variant="contained" disabled={invalidSelection || inventoryLoading || !!inventoryError || impactLoading}
              onClick={() => void loadImpact('/radios/impact/simulate', selectedIds)}>محاكاة الأجهزة المختارة</Button>
            {sites.length > 0 && (
              <Stack direction={{ xs: 'column', md: 'row' }} spacing={2}>
                <TextField select fullWidth label="الموقع لمحاكاة توقفه بالكامل" value={siteId} disabled={impactLoading || inventoryLoading}
                  onChange={(event) => setSiteId(event.target.value)} helperText="سؤال مستقل عن توقف كل الأجهزة المسجلة على الموقع، وليس مرشحاً للمحاكاة المتعددة.">
                  <MenuItem value="">اختر موقعاً</MenuItem>
                  {sites.map((site) => <MenuItem key={site.id} value={String(site.id)}>{site.name}</MenuItem>)}
                </TextField>
                <Button variant="outlined" disabled={!siteId || !sites.some((site) => String(site.id) === siteId) || impactLoading || inventoryLoading}
                  onClick={() => void loadImpact(`/radios/sites/${siteId}/impact`)} sx={{ minWidth: 160 }}>عرض أثر الموقع</Button>
              </Stack>
            )}
            <Button variant="text" disabled={inventoryLoading || healthLoading || impactLoading} onClick={() => setReload((value) => value + 1)}>إعادة تحميل الجرد وصحة العلاقات</Button>
          </Stack>
        </Paper>

        <Paper component="section" variant="outlined" sx={{ p: 2 }} aria-labelledby="graph-health-title">
          <Stack spacing={1}>
            <Typography id="graph-health-title" component="h2" variant="h6">صحة العلاقات المسجلة</Typography>
            {healthLoading && <LinearProgress aria-label="تحميل صحة العلاقات" />}
            {healthError && <Alert severity="warning">{healthError}</Alert>}
            {health && <>
              <Typography color="text.secondary" variant="body2">الوصول ورؤوس التغذية أوصاف للحساب على السجل، لا قياسات اتصال حية.</Typography>
              <Metrics title="مؤشرات صحة العلاقات" rows={[
                ['الأجهزة في السجل', health.devices], ['علاقات الأبوة المسجلة', health.parentEdges], ['أضلاع الوصلات المسجلة', health.linkEdges],
                ['رؤوس التغذية', health.feedRoots], ['أجهزة يصلها رأس وفق السجل', health.alive], ['أجهزة لا يصلها رأس', health.detached],
                ['أجهزة لم تعتمد بعد', health.needsReview], ['أجهزة بلا أب ولا وصلة', health.unlinked],
                ['وصلات مجهولة الاتجاه ومستبعدة', health.ambiguousLinks], ['وصلات بطرف جهاز مفقود', health.linksMissingDevice],
              ]} />
              <Typography component="h3" variant="subtitle1">رؤوس التغذية المعروضة</Typography>
              <TableContainer>
                <Table size="small" aria-label="رؤوس التغذية">
                  <TableHead><TableRow>{['الجهاز', 'البرج', 'الأجهزة التابعة', 'الحد الأدنى التقديري للمشتركين', 'التاريخ'].map((name) => <TableCell key={name}>{name}</TableCell>)}</TableRow></TableHead>
                  <TableBody>
                    {(health.heads ?? []).map((head) => <TableRow key={head.deviceId}>
                      <TableCell>{text(head.name)} (#{head.deviceId})</TableCell><TableCell>{text(head.tower)}</TableCell>
                      <TableCell>{count(head.downstream)}</TableCell><TableCell>{count(head.subscribersFloor)}</TableCell>
                      <TableCell><Link component={RouterLink} to={`/radios/history?deviceId=${head.deviceId}`}>تاريخ الجهاز</Link></TableCell>
                    </TableRow>)}
                    {!health.heads?.length && <TableRow><TableCell colSpan={5}>لا رؤوس تغذية معروضة في الرد.</TableCell></TableRow>}
                  </TableBody>
                </Table>
              </TableContainer>
              <Messages title="تحذيرات صحة العلاقات" items={health.warnings ?? []} empty="لا تحذيرات أعادها الخادم." />
              <Messages title="حلقات العلاقات المسجلة" items={health.loops ?? []} empty="لا حلقات أعادها الخادم." />
            </>}
          </Stack>
        </Paper>

        {impactLoading && <LinearProgress aria-label="حساب الأثر" />}
        {impactError && <Alert severity="error">{impactError}</Alert>}
        {!impact && !impactLoading && !impactError && <Typography color="text.secondary">اختر جهازاً لعرض أثره أو حدد أجهزة ثم اضغط المحاكاة. لم يحسب سيناريو بعد.</Typography>}
        {impact && <>
          <Paper component="section" variant="outlined" sx={{ p: 2 }} aria-labelledby="impact-summary-title">
            <Stack spacing={1}>
              <Typography id="impact-summary-title" component="h2" variant="h6">نتيجة السيناريو المحسوب</Typography>
              <Typography>
                {impact.scope === 'device' ? `أثر الجهاز: ${impact.deviceName || `#${impact.deviceId}`}`
                  : impact.scope === 'site' ? `أثر الموقع: ${impact.siteName || `#${impact.siteId}`}` : 'محاكاة توقف أجهزة معاً'}
                {' · '}{clock(impact.at)}
              </Typography>
              <Metrics title="مؤشرات الأثر" rows={[
                ['أجهزة متوقعة الانقطاع في السيناريو', impact.devicesDown], ['أثر ينتظر المراجعة', impact.pendingReview],
                ['مجموع آخر أعداد البطاقات', impact.subscribersFromCards], ['سجلات عملاء مرتبطة بلا عدد مقروء', impact.linkedClientRecords],
                ['الحد الأدنى التقديري للمشتركين المتأثرين', impact.subscribersFloor], ['بطاقات متأثرة بلا عدد ولا سجل عميل', impact.nodesWithoutReading],
                ['أعداد قديمة أو بلا وقت قراءة', impact.staleReadings], ['رؤوس التغذية في السجل', impact.feedRoots],
                ['وصلات مجهولة الاتجاه (مستبعدة)', impact.ambiguousLinks],
              ]} />
              <Messages title="تحذيرات الأثر" items={impact.warnings ?? []} empty="لا تحذيرات أعادها الخادم لهذا السيناريو." />
              <Messages title="حلقات الأثر المسجلة" items={impact.loops ?? []} empty="لا حلقات أعادها الخادم لهذا السيناريو." />
            </Stack>
          </Paper>
          {classifications.map((classification) => <NodeTable key={classification.key} classification={classification}
            nodes={impact[classification.key] ?? []} at={impact.at} />)}
        </>}
      </Stack>
    </Box>
  );
}
