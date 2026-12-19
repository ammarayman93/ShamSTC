import { useMemo, useState } from 'react';
import { Box, Chip, Typography } from '@mui/material';
import { alpha, useTheme } from '@mui/material/styles';
import {
  CartesianGrid, ComposedChart, Legend, Line, ResponsiveContainer, Tooltip as ChartTip, XAxis, YAxis,
} from 'recharts';
import { CHART_SERIES, axisTick, gridStroke } from '../theme/charts';
import { METRIC_UNIT, SERIES_FIELD, SERIES_GROUPS, SERIES_SCALE, formatMetric, humanBytes, humanDuration, metricLabel } from '../services/radioMeta';

type Props = {
  series?: any;
  height?: number;
  emptyNote?: string;
};

const timeLabel = (v?: string, window?: string) => {
  if (!v) return '';
  const d = new Date(v);
  if (Number.isNaN(d.getTime())) return v;
  if (window === '30d' || window === '7d') return d.toLocaleDateString('ar-SY', { day: 'numeric', month: 'numeric' });
  return d.toLocaleTimeString('ar-SY', { hour: '2-digit', minute: '2-digit' });
};

export default function RadioSeriesChart({ series, height = 260, emptyNote }: Props) {
  const theme = useTheme();
  const points: any[] = series?.points ?? [];
  const known = SERIES_GROUPS.filter((g) => g.series.some((s) =>
    points.some((p) => p[SERIES_FIELD[s.key]] != null)));
  const [groupValue, setGroupValue] = useState<string>('');
  const group = known.find((g) => g.value === groupValue) ?? known[0];

  const visible = (group?.series ?? []).filter((s) => points.some((p) => p[SERIES_FIELD[s.key]] != null));
  const rows = useMemo(() => points.map((p) => {
    const row: Record<string, any> = { label: timeLabel(p.at, series?.window), samples: p.samples };
    (group?.series ?? []).forEach((s) => {
      const value = p[SERIES_FIELD[s.key]];
      const num = value == null ? null : typeof value === 'boolean' ? Number(value) : Number(value);
      const scale = SERIES_SCALE[s.key];
      row[s.key] = num == null ? null : scale ? num / scale : num;
    });
    return row;
  }), [points, group, series?.window]);

  if (!group) {
    return (
      <Typography variant="body2" color="text.secondary">
        {emptyNote || 'لا عيّناتٍ مقروءةٍ في هذه النافذة'}
      </Typography>
    );
  }

  const leftUnit = group.unit;
  const right = visible.find((s) => s.axis === 'right');
  const keyByName = new Map(visible.map((s) => [metricLabel(s.key), s.key]));
  // المحورُ يُرسمُ بوحدةٍ مقروءة، والفقرةُ تُجيبُ بالرقمِ كما هو في العلبة: ثلاثُ ساعاتٍ
  // وأربعَ عشرةَ دقيقةً لا «٣٫٢٣٦٧».
  const formatPoint = (key: string, scaled: number): string => {
    const scale = SERIES_SCALE[key];
    const raw = scale ? scaled * scale : scaled;
    if (key === 'uptime') return humanDuration(raw);
    if (key === 'trafficIn' || key === 'trafficOut') return humanBytes(raw);
    if (key === 'availability') return raw >= 0.5 ? 'متاح' : 'منقطع';
    const unit = METRIC_UNIT[key];
    return unit ? `${formatMetric(scaled)} ${unit}` : formatMetric(scaled);
  };

  return (
    <Box>
      {known.length > 1 && (
        <Box display="flex" gap={1} flexWrap="wrap" mb={1}>
          {known.map((g) => (
            <Chip key={g.value} size="small" onClick={() => setGroupValue(g.value)}
              label={g.label} color={g.value === group.value ? 'primary' : 'default'}
              variant={g.value === group.value ? 'filled' : 'outlined'} />
          ))}
        </Box>
      )}
      <Box dir="ltr" sx={{ height }}>
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart data={rows} margin={{ top: 6, right: 8, left: 0, bottom: 0 }}>
            <CartesianGrid strokeDasharray="3 3" stroke={gridStroke(theme)} />
            <XAxis dataKey="label" tick={axisTick(theme)} minTickGap={22}
              stroke={alpha(theme.palette.text.primary, 0.35)} />
            <YAxis yAxisId="left" tick={axisTick(theme)} width={44} tickFormatter={formatMetric}
              label={leftUnit ? { value: leftUnit, angle: -90, position: 'insideLeft', fontSize: 11 } : undefined} />
            {right && (
              <YAxis yAxisId="right" orientation="right" tick={axisTick(theme)} width={40} tickFormatter={formatMetric}
                label={{ value: METRIC_UNIT[right.key] || metricLabel(right.key), angle: -90, position: 'insideRight', fontSize: 11 }} />
            )}
            <ChartTip
              formatter={(v: any, n: any) => {
                const key = keyByName.get(String(n));
                return [typeof v === 'number' && key ? formatPoint(key, v) : '—', String(n)];
              }}
              labelFormatter={(l) => String(l)}
              contentStyle={{ direction: 'rtl', fontFamily: theme.typography.fontFamily, fontSize: 12.5 }} />
            <Legend wrapperStyle={{ fontSize: 12 }} formatter={(v: any) => String(v)} />
            {visible.map((s, i) => (
              <Line key={s.key} yAxisId={s.axis} type="monotone" dataKey={s.key} name={metricLabel(s.key)}
                stroke={CHART_SERIES[i % CHART_SERIES.length]} strokeWidth={2} dot={false}
                connectNulls={false} isAnimationActive={false} />
            ))}
          </ComposedChart>
        </ResponsiveContainer>
      </Box>
      {(series?.emptyBuckets ?? 0) > 0 && (
        <Typography variant="caption" color="text.secondary" display="block">
          {series.emptyBuckets.toLocaleString('ar-SY')} دلوًا بلا عيّنةٍ في هذه النافذة — الفجوةُ في الرسمِ
          غيابُ قراءةٍ لا صفرُ قياس.
        </Typography>
      )}
    </Box>
  );
}
