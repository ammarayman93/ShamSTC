import { useEffect, useState } from 'react';
import { Alert, Box, Chip, LinearProgress, Typography } from '@mui/material';
import api from '../services/api';
import RadioSeriesChart from './RadioSeriesChart';
import { SERIES_WINDOWS, clock } from '../services/radioMeta';

type Props = {
  deviceId: number;
  height?: number;
  offlineNote?: string;
};

export default function RadioDeviceHistory({ deviceId, height = 240, offlineNote }: Props) {
  const [span, setSpan] = useState<string>('24h');
  const [series, setSeries] = useState<any>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    let current = true;
    setLoading(true);
    setSeries(null);
    setError('');
    api.get(`/radios/${deviceId}/series`, { params: { window: span } })
      .then((res) => {
        if (res.data?.success === false || res.data?.data == null) throw new Error('تعذّرت قراءة السجل التاريخي');
        if (current) setSeries(res.data.data);
      })
      .catch((e) => {
        if (current) setError(e?.response?.data?.message || 'تعذّرت قراءة السجل التاريخي');
      })
      .finally(() => { if (current) setLoading(false); });
    return () => { current = false; };
  }, [deviceId, span]);

  const downBuckets = (series?.points ?? []).filter((p: any) => p.isUp === false).length;

  return (
    <Box>
      <Box display="flex" gap={1} flexWrap="wrap" alignItems="center" mb={1}>
        {SERIES_WINDOWS.map((w) => (
          <Chip key={w.value} size="small" label={w.label} onClick={() => setSpan(w.value)}
            color={w.value === span ? 'primary' : 'default'}
            variant={w.value === span ? 'filled' : 'outlined'} />
        ))}
        {loading && <LinearProgress sx={{ flex: 1, minWidth: 60, borderRadius: 1 }} />}
      </Box>

      {error && <Alert severity="warning" sx={{ mb: 1 }}>{offlineNote || error}</Alert>}

      {!error && series && (
        <Typography variant="caption" color="text.secondary" display="block" mb={0.5}>
          قطعٌ كلَّ {series.stepMinutes} دقيقة · {Number(series.samples ?? 0).toLocaleString('ar-SY')} عيّنةٍ من
          {' '}{clock(series.from)} إلى {clock(series.to)}
          {downBuckets > 0 && <> · ظهرَ انقطاعٌ في {downBuckets.toLocaleString('ar-SY')} دلوًا</>}
        </Typography>
      )}

      {!loading && !error && <RadioSeriesChart series={series} height={height}
        emptyNote={series?.samples === 0 ? 'لا عينات محفوظة في هذه النافذة' : undefined} />}
    </Box>
  );
}
