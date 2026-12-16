import { useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import {
  Alert, Box, Button, Chip, LinearProgress, Paper, Table, TableBody, TableCell,
  TableContainer, TableHead, TableRow, TextField, Typography,
} from '@mui/material';
import api from '../services/api';
import { CHART_SERIES, STATUS_COLORS } from '../theme/charts';
import {
  CAPABILITY_SOURCE, FLEET_STATE, MATCH_LEVEL, clock, featureLabel,
} from '../services/radioMeta';

type FleetRow = {
  deviceId: number;
  name: string;
  vendor: string | null;
  model: string | null;
  tower: string | null;
  firmware: string | null;
  seenAt: string | null;
  recommended: string | null;
  isRecommendedRow: boolean;
  state: string;
  proven: number;
  denied: number;
  unknown: number;
  source: string | null;
  matched: boolean;
};

type Gaps = {
  profiles: {
    vendor: string | null;
    model: string | null;
    devices: number;
    firmwares: number;
    unknown: number;
    denied: number;
    unreported: number;
    behind: number;
  }[];
  tracked?: string[];
};

type CapabilityProfile = {
  vendor: string | null;
  model: string | null;
  firmware: string | null;
  matched: boolean;
  matchLevel: string;
  source: string | null;
  evidence: string | null;
  recommended: boolean;
  baselineVersion: string | null;
  reference: string | null;
  capabilities: Record<string, string | null>;
  unproven: string[];
};

function useReadOnly<T>(url: string | null, failure: string) {
  const [result, setResult] = useState<{
    url: string | null; data: T | null; loading: boolean; error: string;
  }>({ url, data: null, loading: !!url, error: '' });

  useEffect(() => {
    let active = true;
    setResult({ url, data: null, loading: !!url, error: '' });
    if (url) {
      api.get(url).then((response) => {
        const body = response.data;
        if (body?.success === false) throw new Error(failure);
        const data = body && typeof body === 'object' && 'data' in body ? body.data : body;
        if (data == null) throw new Error(failure);
        if (active) setResult({ url, data, loading: false, error: '' });
      }).catch(() => {
        // لا نعرض رسالة الاستثناء أو تفاصيل الطلب القادمة من الخادم.
        if (active) setResult({ url, data: null, loading: false, error: failure });
      });
    }
    return () => { active = false; };
  }, [url, failure]);

  // لا تُنسب نتيجة الجهاز السابق إلى الجهاز المختار، حتى قبل تشغيل الأثر.
  return result.url === url ? result : { url, data: null, loading: !!url, error: '' };
}

const sourceLabel = (source: string | null) =>
  CAPABILITY_SOURCE[(source ?? '').toLowerCase()] || 'مصدر غير معروف';

const fleetColor = (state: string) => {
  switch (state) {
    case 'Current': return STATUS_COLORS.online;
    case 'Behind': return STATUS_COLORS.degraded;
    case 'Ahead': return CHART_SERIES[2];
    case 'Unreported': return STATUS_COLORS.stale;
    default: return STATUS_COLORS.unknown;
  }
};

function Verdict({ value }: { value: string | null | undefined }) {
  // حرفياً فقط: YES وtrue والفراغ ليست إثباتاً، ولا ننظّف القيمة لتصبح yes/no.
  const label = value === 'yes' ? 'دعم مثبت' : value === 'no' ? 'عدم دعم مثبت' : 'غير معروف';
  const color = value === 'yes' ? STATUS_COLORS.online
    : value === 'no' ? STATUS_COLORS.offline : STATUS_COLORS.unknown;
  return <Chip size="small" variant="outlined" label={label} sx={{ color, borderColor: color }} />;
}

function ReadError({ message }: { message: string }) {
  return message ? (
    <Alert severity="error" variant="outlined" icon={false}
      sx={{ color: STATUS_COLORS.offline, borderColor: STATUS_COLORS.offline }}>
      {message}
    </Alert>
  ) : null;
}

export default function RadioFirmware() {
  const [params, setParams] = useSearchParams();
  const rawId = params.get('deviceId') ?? '';
  const parsedId = Number(rawId);
  const deviceId = /^\d+$/.test(rawId) && Number.isSafeInteger(parsedId) && parsedId > 0
    ? String(parsedId) : '';
  const fleet = useReadOnly<FleetRow[]>('/radios/firmware/fleet', 'تعذّر تحميل أسطول البرامج الثابتة');
  const gaps = useReadOnly<Gaps>('/radios/firmware/gaps', 'تعذّر تحميل فجوات القدرات');
  const tracked = gaps.data?.tracked;
  const meta = useReadOnly<{ features: string[] }>(
    !gaps.loading && !tracked?.length ? '/radios/meta' : null,
    'تعذّر تحميل أسماء القدرات المتتبعة',
  );
  const profile = useReadOnly<CapabilityProfile>(
    deviceId ? `/radios/${deviceId}/capabilities` : null,
    'تعذّر تحميل قدرات الجهاز',
  );
  const rows = Array.isArray(fleet.data) ? fleet.data : [];
  const features = [...new Set(tracked?.length ? tracked : meta.data?.features ?? [])];
  const selected = rows.find((row) => String(row.deviceId) === deviceId);
  const capability = profile.data;

  const selectDevice = (id: string) => {
    const next = new URLSearchParams(params);
    if (id) next.set('deviceId', id);
    else next.delete('deviceId');
    setParams(next, { replace: true });
  };

  return (
    <Box dir="rtl" sx={{ display: 'flex', flexDirection: 'column', gap: 2 }}>
      <Typography variant="h4" component="h1">أسطول البرامج الثابتة والقدرات</Typography>
      <Typography>
        عرض للقراءة فقط للنسخ والقدرات المثبتة؛ لا تتضمن هذه الصفحة تغيير برامج الأجهزة أو إعداداتها.
      </Typography>

      <Paper component="section" aria-label="أسطول البرامج الثابتة" sx={{ p: 2 }}>
        <Typography variant="h6" component="h2" sx={{ mb: 2 }}>نسخ الأجهزة</Typography>
        {fleet.loading && <LinearProgress aria-label="تحميل الأسطول" />}
        <ReadError message={fleet.error} />
        {fleet.data && (
          <>
            <Typography sx={{ mb: 1 }}>الأجهزة في النطاق: {rows.length}</Typography>
            <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 1, mb: 2 }}>
              {Object.keys(FLEET_STATE).map((state) => (
                <Chip key={state} variant="outlined"
                  label={`${FLEET_STATE[state].label}: ${rows.filter((row) => row.state === state).length}`}
                  sx={{ color: fleetColor(state), borderColor: fleetColor(state) }} />
              ))}
            </Box>
            <TableContainer>
              <Table size="small" aria-label="نسخ الأجهزة">
                <TableHead>
                  <TableRow>
                    {['الجهاز', 'الشركة', 'الطراز', 'البرج', 'النسخة المقروءة', 'وقت قراءة النسخة',
                      'النسخة المرجعية الموصى بها', 'سطر موصى به', 'حالة النسخة', 'الدعم المثبت',
                      'عدم الدعم المثبت', 'غير المعروف', 'المصدر', 'المطابقة', 'القدرات'].map((label) => (
                      <TableCell key={label}>{label}</TableCell>
                    ))}
                  </TableRow>
                </TableHead>
                <TableBody>
                  {rows.map((row) => (
                    <TableRow key={row.deviceId}
                      sx={{ borderInlineStart: deviceId === String(row.deviceId) ? `3px solid ${CHART_SERIES[0]}` : undefined }}>
                      <TableCell component="th" scope="row">{row.name}</TableCell>
                      <TableCell>{row.vendor || '—'}</TableCell>
                      <TableCell>{row.model || '—'}</TableCell>
                      <TableCell>{row.tower || '—'}</TableCell>
                      <TableCell><bdi>{row.firmware || '—'}</bdi></TableCell>
                      <TableCell>{clock(row.seenAt)}</TableCell>
                      <TableCell><bdi>{row.recommended || '—'}</bdi></TableCell>
                      <TableCell>{row.isRecommendedRow ? 'نعم' : 'لا'}</TableCell>
                      <TableCell>
                        <Chip size="small" variant="outlined"
                          label={FLEET_STATE[row.state]?.label || 'حالة غير معروفة'}
                          sx={{ color: fleetColor(row.state), borderColor: fleetColor(row.state) }} />
                      </TableCell>
                      <TableCell>{row.proven}</TableCell>
                      <TableCell>{row.denied}</TableCell>
                      <TableCell>{row.unknown}</TableCell>
                      <TableCell>{sourceLabel(row.source)}</TableCell>
                      <TableCell>{row.matched ? 'سطر مطابق' : 'لا سطر مطابق'}</TableCell>
                      <TableCell>
                        <Button color="inherit" onClick={() => selectDevice(String(row.deviceId))}
                          aria-label={`عرض قدرات ${row.name}`}>عرض القدرات</Button>
                      </TableCell>
                    </TableRow>
                  ))}
                  {!rows.length && <TableRow><TableCell colSpan={15}>لا أجهزة في النطاق</TableCell></TableRow>}
                </TableBody>
              </Table>
            </TableContainer>
          </>
        )}
      </Paper>

      <Paper component="section" aria-label="فجوات القدرات" sx={{ p: 2 }}>
        <Typography variant="h6" component="h2">فجوات القدرات حسب الشركة والطراز</Typography>
        <Typography sx={{ my: 1 }}>
          غير المعروف وعدم الدعم المثبت هما أكبر عدد قدرات على جهاز واحد في المجموعة، وليسا مجموع الأجهزة.
          عدد النسخ يحصي النسخ المبلّغ عنها فقط.
        </Typography>
        {gaps.loading && <LinearProgress aria-label="تحميل الفجوات" />}
        <ReadError message={gaps.error} />
        {gaps.data && (
          <TableContainer>
            <Table size="small" aria-label="فجوات القدرات">
              <TableHead><TableRow>
                {['الشركة', 'الطراز', 'عدد الأجهزة', 'عدد النسخ', 'أكبر عدد غير معروف',
                  'أكبر عدد عدم دعم مثبت', 'أجهزة بلا نسخة مبلّغ عنها', 'أجهزة خلف المرجع'].map((label) => (
                  <TableCell key={label}>{label}</TableCell>
                ))}
              </TableRow></TableHead>
              <TableBody>
                {gaps.data.profiles.map((gap, index) => (
                  <TableRow key={`${gap.vendor}-${gap.model}-${index}`}>
                    <TableCell component="th" scope="row">{gap.vendor || '—'}</TableCell>
                    <TableCell>{gap.model || '—'}</TableCell>
                    <TableCell>{gap.devices}</TableCell>
                    <TableCell>{gap.firmwares}</TableCell>
                    <TableCell>{gap.unknown}</TableCell>
                    <TableCell>{gap.denied}</TableCell>
                    <TableCell>{gap.unreported}</TableCell>
                    <TableCell>{gap.behind}</TableCell>
                  </TableRow>
                ))}
                {!gaps.data.profiles.length && <TableRow><TableCell colSpan={8}>لا فجوات مسجلة</TableCell></TableRow>}
              </TableBody>
            </Table>
          </TableContainer>
        )}
      </Paper>

      <Paper component="section" aria-label="قدرات الجهاز" sx={{ p: 2 }}>
        <Typography variant="h6" component="h2" sx={{ mb: 2 }}>قدرات الجهاز</Typography>
        <TextField select label="الجهاز" value={deviceId} SelectProps={{ native: true }}
          onChange={(event) => selectDevice(event.target.value)} sx={{ minWidth: 240, mb: 2 }}>
          <option value="">اختر جهازاً</option>
          {deviceId && !selected && <option value={deviceId}>جهاز رقم {deviceId}</option>}
          {rows.map((row) => <option key={row.deviceId} value={String(row.deviceId)}>{row.name}</option>)}
        </TextField>
        {!deviceId && <Typography>اختر جهازاً لعرض نطاق المطابقة ودليل القدرات.</Typography>}
        {profile.loading && <LinearProgress aria-label="تحميل قدرات الجهاز" />}
        <ReadError message={profile.error} />
        <ReadError message={meta.error} />
        {capability && (
          <>
            <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: 'auto 1fr', gap: 1,
              '& dt': { fontWeight: 600 }, '& dd': { m: 0, overflowWrap: 'anywhere' } }}>
              <dt>الجهاز المختار</dt><dd>{selected?.name || `جهاز رقم ${deviceId}`}</dd>
              <dt>الشركة</dt><dd>{capability.vendor || '—'}</dd>
              <dt>الطراز</dt><dd>{capability.model || '—'}</dd>
              <dt>النسخة</dt><dd><bdi>{capability.firmware || '—'}</bdi></dd>
              <dt>المطابقة</dt><dd>{capability.matched ? 'سطر مطابق' : 'لا سطر مطابق'}</dd>
              <dt>نطاق المطابقة</dt><dd>{MATCH_LEVEL[capability.matchLevel] || 'نطاق غير معروف'}</dd>
              <dt>المصدر</dt><dd>{sourceLabel(capability.source)}</dd>
              <dt>الدليل</dt><dd>{capability.evidence || 'لا دليل مسجل'}</dd>
              <dt>سطر موصى به</dt><dd>{capability.recommended ? 'نعم' : 'لا'}</dd>
              <dt>نسخة الأساس</dt><dd><bdi>{capability.baselineVersion || '—'}</bdi></dd>
              <dt>النسخة المرجعية</dt><dd><bdi>{capability.reference || '—'}</bdi></dd>
            </Box>
            <Typography sx={{ my: 2 }}>
              نعرض الدعم أو عدم الدعم عند وجود إثبات صريح فقط؛ كل قيمة أخرى غير معروفة.
            </Typography>
            {meta.loading && <LinearProgress aria-label="تحميل أسماء القدرات" />}
            {features.length ? (
              <TableContainer>
                <Table size="small" aria-label="مصفوفة قدرات الجهاز">
                  <TableHead><TableRow>{features.map((feature) => (
                    <TableCell key={feature}>{featureLabel(feature)}</TableCell>
                  ))}</TableRow></TableHead>
                  <TableBody><TableRow>{features.map((feature) => (
                    <TableCell key={feature}><Verdict value={capability.capabilities?.[feature]} /></TableCell>
                  ))}</TableRow></TableBody>
                </Table>
              </TableContainer>
            ) : !meta.loading && <Typography>لا قائمة قدرات متتبعة متاحة؛ لا تُفترض أعمدة من الواجهة.</Typography>}
            <Typography variant="subtitle1" component="h3" sx={{ mt: 2 }}>قدرات لم يثبت دعمها</Typography>
            <Typography>تشمل عدم الدعم المثبت وغير المعروف؛ ليست قائمة بالمجهول وحده.</Typography>
            {capability.unproven?.length ? (
              <Box component="ul" sx={{ my: 1 }}>
                {capability.unproven.map((feature) => <li key={feature}>{featureLabel(feature)}</li>)}
              </Box>
            ) : <Typography>لا قدرات مدرجة ضمن غير المثبت دعمها.</Typography>}
          </>
        )}
      </Paper>
    </Box>
  );
}
