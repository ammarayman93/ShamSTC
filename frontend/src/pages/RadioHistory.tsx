import { useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { Alert, Box, Button, LinearProgress, MenuItem, Paper, TextField, Typography } from '@mui/material';
import api from '../services/api';
import RadioDeviceHistory from '../components/RadioDeviceHistory';
import { clock } from '../services/radioMeta';

// خمسُ حالاتٍ لا اثنتانِ: «مطفوءٌ بإعدادِ المالكِ» خبرٌ مختلفٌ عن «مفعولٌ وسكتَتِ الدورةُ»،
// وتلوينُ هذا بذا يُرسلُ ناظراً إلى وصلةٍ سليمةٍ أو يُبقِيهِ ساكتاً عن جمعٍ لا يقطر.
const TONE: Record<string, 'success' | 'info' | 'warning' | 'error'> = {
  Running: 'success', Off: 'info', NoTarget: 'warning', NoCycle: 'warning', Stalled: 'error',
};

export default function RadioHistory() {
  const [params, setParams] = useSearchParams();
  const deviceId = Number(params.get('deviceId'));
  const [devices, setDevices] = useState<any[]>([]);
  const [status, setStatus] = useState<any>(null);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(true);
  useEffect(() => {
    let current = true;
    Promise.all([api.get('/radios'), api.get('/radios/telemetry/status')])
      .then(([inventory, telemetry]) => {
        if (!current) return;
        if (inventory.data?.success === false || telemetry.data?.success === false) throw new Error('تعذّر تحميل بيانات السجل');
        setDevices(inventory.data?.data ?? []);
        setStatus(telemetry.data?.data ?? null);
      })
      .catch((e) => { if (current) setError(e?.response?.data?.message || 'تعذّر تحميل بيانات السجل'); })
      .finally(() => { if (current) setLoading(false); });
    return () => { current = false; };
  }, []);
  return <Box>
    <Typography variant="h4" fontWeight={700} mb={1}>سجل قياسات الراديو</Typography>
    <Typography color="text.secondary" mb={2}>قراءة من العينات المحفوظة فقط؛ لا اتصال بالأجهزة ولا تغيير لإعداداتها.</Typography>
    {loading && <LinearProgress />}
    {error && <Alert severity="error">{error}</Alert>}
    {status && <Alert severity={TONE[status.state] ?? 'info'} sx={{ mb: 2 }}>
      {status.note}
      <Typography variant="caption" display="block">آخر دورة: {clock(status.lastCycleAt)} · الاحتفاظ: {status.sampleRetentionDays} يوماً</Typography>
    </Alert>}
    <TextField select label="الجهاز" value={Number.isInteger(deviceId) && deviceId > 0 ? deviceId : ''}
      sx={{ minWidth: 260, mb: 2 }} onChange={(e) => setParams({ deviceId: e.target.value })}>
      <MenuItem value="">اختر جهازاً</MenuItem>
      {devices.map((d) => <MenuItem key={d.id} value={d.id}>{d.name}</MenuItem>)}
      {deviceId > 0 && !devices.some((d) => d.id === deviceId) && <MenuItem value={deviceId}>الجهاز المطلوب</MenuItem>}
    </TextField>
    {Number.isInteger(deviceId) && deviceId > 0 ? <Paper sx={{ p: 2, borderRadius: 3 }}>
      <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
        <Button href={`/radios/impact?deviceId=${deviceId}`}>تأثير العطل</Button>
        <Button href={`/radios/alerts?deviceId=${deviceId}`}>التنبيهات</Button>
        <Button href={`/radios/firmware?deviceId=${deviceId}`}>النسخة والقدرات</Button>
      </Box>
      <RadioDeviceHistory deviceId={deviceId} height={300} />
    </Paper> : <Alert severity="info">اختر جهازاً لعرض سجله التاريخي.</Alert>}
  </Box>;
}
