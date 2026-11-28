import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  Box, Typography, Paper, Button, Grid, Alert, Chip, CircularProgress, Switch,
  FormControlLabel, Table, TableHead, TableRow, TableCell, TableBody, LinearProgress,
  Divider, Stack, Tooltip,
} from '@mui/material';
import {
  Refresh as RefreshIcon, PendingActions as DayIcon, Bolt as UrgentIcon,
  CellTower as TowerIcon, Cable as LinkIcon, EventBusy as LateIcon,
  Inventory as StockIcon, Wallet as WalletIcon, Timer as TimerIcon,
} from '@mui/icons-material';
import api from '../services/api';

const money = (v: any) => `${Number(v || 0).toLocaleString('en-US')} ل.س`;
const when = (v?: string) => (v ? new Date(v).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');
const hm = (v: number) => (v < 1 ? 'الآن' : v < 24 ? `قبل ${Math.round(v)} س` : `قبل ${Math.round(v / 24)} يوم`);
// القوائم تُقصّ عند سقف في الـ API؛ العنوان يذكر الكامل كي لا يُقرأ السقف كجردة
const shown = (n: number, total?: number) => (total && total > n ? `${n} من ${total}` : `${n}`);

const PRIORITY_COLOR: Record<string, any> = { Urgent: 'error', High: 'warning', Medium: 'info', Low: 'default' };
const TOWER_COLOR: Record<string, any> = { Critical: 'error', Offline: 'error', Degraded: 'warning', Unknown: 'info', Online: 'success', Disabled: 'default' };

function StatCard({ icon, label, value, tone, hint }: any) {
  return (
    <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%', borderRight: `4px solid`, borderColor: 'transparent', borderRightColor: tone || 'divider' }}>
      <Stack direction="row" spacing={1} alignItems="center">
        <Box sx={{ color: tone || 'text.secondary', display: 'flex' }}>{icon}</Box>
        <Typography variant="caption" color="text.secondary">{label}</Typography>
      </Stack>
      <Typography variant="h5" fontWeight={800} sx={{ mt: 0.5, fontVariantNumeric: 'tabular-nums' }}>{value}</Typography>
      {hint && <Typography variant="caption" color="text.secondary" display="block">{hint}</Typography>}
    </Paper>
  );
}

function Title({ children, path, label }: any) {
  const nav = useNavigate();
  return (
    <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between" sx={{ mb: 1 }}>
      <Typography variant="subtitle1" fontWeight={700}>{children}</Typography>
      {path && <Button size="small" onClick={() => nav(path)}>{label}</Button>}
    </Stack>
  );
}

export default function OpsBoard() {
  const nav = useNavigate();
  const [data, setData] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [mine, setMine] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get('/ops/today', { params: mine ? { mine: true } : {} });
      setData(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل غرفة العمليات');
    } finally {
      setLoading(false);
    }
  }, [mine]);

  useEffect(() => { load(); }, [load]);

  const c = data?.counters || {};
  const visits: any[] = data?.visitsToday || [];
  const late: any[] = data?.visitsOverdue || [];
  const tickets: any[] = data?.ticketsWaiting || [];
  const workload: any[] = data?.workload || [];
  const towers: any[] = data?.towersAttention || [];
  const pools: any[] = data?.poolsNearFull || [];
  const expiring: any[] = data?.expiringSoon || [];
  const stock: any[] = data?.lowStock || [];

  return (
    <Box sx={{ p: 2 }}>
      <Stack direction="row" spacing={1.5} alignItems="center" justifyContent="space-between" sx={{ mb: 2, flexWrap: 'wrap', gap: 1 }}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>غرفة العمليات — اليوم</Typography>
          <Typography variant="body2" color="text.secondary">
            ما يجب اليوم في مكان واحد: الميدان والتذاكر والشبكة والمال والمخزون.
            {data?.generatedAt ? ` · آخر تحديث ${when(data.generatedAt)}` : ''}
          </Typography>
        </Box>
        <Stack direction="row" spacing={1} alignItems="center">
          <Tooltip title="يُظهر ما هو مسند لك أنت فقط">
            <FormControlLabel
              control={<Switch checked={mine} onChange={(e) => setMine(e.target.checked)} size="small" />}
              label="عملي اليوم"
            />
          </Tooltip>
          <Button variant="outlined" size="small" startIcon={<RefreshIcon />} onClick={load}>تحديث</Button>
        </Stack>
      </Stack>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {loading && !data && <Box sx={{ display: 'flex', justifyContent: 'center', py: 6 }}><CircularProgress /></Box>}

      {data && (
        <>
          <Grid container spacing={1.5} sx={{ mb: 2 }}>
            <Grid item xs={6} md={3}><StatCard icon={<DayIcon />} tone="primary.main" label="زيارات مجدولة اليوم" value={c.visitsToday ?? 0} hint={`${c.visitsUnassigned ?? 0} طلب بلا فنّي`} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<LateIcon />} tone={(c.visitsOverdue ?? 0) > 0 ? 'error.main' : 'success.main'} label="زيارات متأخرة عن موعدها" value={c.visitsOverdue ?? 0} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<UrgentIcon />} tone={(c.ticketsUrgent ?? 0) > 0 ? 'error.main' : 'info.main'} label="تذاكر عاجلة مفتوحة" value={c.ticketsUrgent ?? 0} hint={`${c.ticketsUnassigned ?? 0} بلا مسؤول`} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<WalletIcon />} tone="success.main" label="تحصيل اليوم" value={money(c.collectedToday)} hint={`${c.overdueInvoices ?? 0} فاتورة متأخرة`} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<TowerIcon />} tone={(c.towersAttn ?? 0) > 0 ? 'warning.main' : 'success.main'} label="أبراج تحتاج انتباهاً" value={c.towersAttn ?? 0} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<TimerIcon />} tone="warning.main" label="اشتراكات تنتهي اليوم" value={c.subsExpiringToday ?? 0} hint={`${c.subsExpired ?? 0} منتهية الآن`} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<LinkIcon />} tone={(c.poolsNearFull ?? 0) > 0 ? 'error.main' : 'success.main'} label="نطاقات IP ≥ 75%" value={c.poolsNearFull ?? 0} /></Grid>
            <Grid item xs={6} md={3}><StatCard icon={<StockIcon />} tone={(c.lowStock ?? 0) > 0 ? 'warning.main' : 'success.main'} label="مواد تحت حدّ الطلب" value={c.lowStock ?? 0} /></Grid>
          </Grid>

          <Grid container spacing={2}>
            <Grid item xs={12} lg={6}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title path="/requests" label="شاشة الطلبات">زيارات اليوم ({shown(visits.length, c.visitsToday)})</Title>
                {visits.length === 0
                  ? <Typography variant="body2" color="text.secondary">لا زيارة مجدولة اليوم{mine ? ' لك' : ''}.</Typography>
                  : visits.map((v) => (
                    <Box key={v.id} sx={{ py: 1, borderBottom: '1px solid', borderColor: 'divider' }}>
                      <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between">
                        <Typography variant="body2" fontWeight={700}>{when(v.scheduledDate)} — {v.clientName || v.contactName || v.requestNumber}</Typography>
                        <Chip size="small" label={v.assignedName || 'بلا فنّي'} color={v.assignedName ? 'default' : 'warning'} />
                      </Stack>
                      <Typography variant="caption" color="text.secondary" display="block">{v.address}</Typography>
                      <Stack direction="row" spacing={1} sx={{ mt: 0.5 }}>
                        <Chip size="small" variant="outlined" label={v.requestNumber} onClick={() => nav('/requests')} />
                        {v.phone && <Chip size="small" variant="outlined" label={v.phone} />}
                      </Stack>
                    </Box>
                  ))}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={6}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title>متأخرة عن موعدها ({shown(late.length, c.visitsOverdue)})</Title>
                {late.length === 0
                  ? <Alert severity="success" sx={{ py: 0.5 }}>لا شيء متأخر — المواعيد محترمة.</Alert>
                  : late.map((v) => (
                    <Box key={v.id} sx={{ py: 1, borderBottom: '1px solid', borderColor: 'divider' }}>
                      <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between">
                        <Typography variant="body2" fontWeight={700}>{v.clientName || v.contactName || v.requestNumber}</Typography>
                        <Chip size="small" color="error" label={`تأخّر ${hm(Math.abs(v.overdueHours))}`} />
                      </Stack>
                      <Typography variant="caption" color="text.secondary" display="block">
                        الموعد {when(v.scheduledDate)} · {v.assignedName || 'بلا فنّي'} · {v.address}
                      </Typography>
                    </Box>
                  ))}
              </Paper>
            </Grid>

            <Grid item xs={12}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2 }}>
                <Title path="/tickets" label="شاشة التذاكر">تذاكر تنتظر عملاً ({shown(tickets.length, c.ticketsWaiting)})</Title>
                {tickets.length === 0
                  ? <Typography variant="body2" color="text.secondary">لا تذكرة عاجلة أو بلا مسؤول{mine ? ' لك' : ''}.</Typography>
                  : (
                    <Table size="small">
                      <TableHead>
                        <TableRow>
                          <TableCell>التذكرة</TableCell><TableCell>العميل</TableCell><TableCell>الأولوية</TableCell>
                          <TableCell>الحالة</TableCell><TableCell>المسؤول</TableCell><TableCell>عمرها</TableCell>
                        </TableRow>
                      </TableHead>
                      <TableBody>
                        {tickets.map((t) => (
                          <TableRow key={t.id} hover sx={{ cursor: 'pointer' }} onClick={() => nav('/tickets')}>
                            <TableCell sx={{ maxWidth: 320 }}><Typography variant="body2" noWrap>{t.title}</Typography></TableCell>
                            <TableCell>{t.clientName || '—'}</TableCell>
                            <TableCell><Chip size="small" color={PRIORITY_COLOR[t.priority] || 'default'} label={t.priority} /></TableCell>
                            <TableCell>{t.status}</TableCell>
                            <TableCell>{t.unassigned ? <Chip size="small" color="warning" label="بلا مسؤول" /> : (t.assignedName || '—')}</TableCell>
                            <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>{hm(t.ageHours)}</TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  )}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={6}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title>حمولة الفنيين</Title>
                {workload.length === 0
                  ? <Typography variant="body2" color="text.secondary">لا شيء مسنَد لأحد حالياً.</Typography>
                  : (
                    <Table size="small">
                      <TableHead>
                        <TableRow><TableCell>الفني</TableCell><TableCell align="center">اليوم</TableCell>
                          <TableCell align="center">مفتوح</TableCell><TableCell align="center">أنجز</TableCell><TableCell align="center">تذاكر</TableCell></TableRow>
                      </TableHead>
                      <TableBody>
                        {workload.map((w) => (
                          <TableRow key={w.userId}>
                            <TableCell>{w.name}</TableCell>
                            <TableCell align="center"><Chip size="small" label={w.visitsToday} color={w.visitsToday ? 'primary' : 'default'} /></TableCell>
                            <TableCell align="center">{w.visitsOpen}</TableCell>
                            <TableCell align="center" sx={{ color: 'success.main', fontWeight: 700 }}>{w.visitsDoneToday}</TableCell>
                            <TableCell align="center">{w.ticketsOpen}</TableCell>
                          </TableRow>
                        ))}
                      </TableBody>
                    </Table>
                  )}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={6}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title path="/towers" label="تقرير 360">الشبكة تحتاج انتباهاً ({shown(towers.length, c.towersAttn)})</Title>
                {towers.length === 0
                  ? <Alert severity="success" sx={{ py: 0.5 }}>كل الأبراج ضمن الحدّ الآمن.</Alert>
                  : towers.map((t) => (
                    <Box key={t.id} sx={{ py: 0.75, borderBottom: '1px solid', borderColor: 'divider' }}>
                      <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between">
                        <Typography variant="body2" fontWeight={700}>{t.name} <Typography component="span" variant="caption" color="text.secondary">{t.code}</Typography></Typography>
                        <Chip size="small" color={TOWER_COLOR[t.status] || 'default'} label={t.status} />
                      </Stack>
                      <Stack direction="row" spacing={0.5} sx={{ flexWrap: 'wrap', gap: 0.5, mt: 0.5 }}>
                        <Chip size="small" variant="outlined" label={`راوتر ${t.routersOnline}/${t.routerCount}`} />
                        <Chip size="small" variant="outlined" label={`AP ${t.apsOnline}/${t.apCount}`} />
                        {t.linksDown > 0 && <Chip size="small" color="error" label={`وصلات متوقفة ${t.linksDown}`} />}
                        {t.weakSignals > 0 && <Chip size="small" color="warning" label={`إشارة ضعيفة ${t.weakSignals}`} />}
                        {t.openTickets > 0 && <Chip size="small" color="warning" label={`تذاكر ${t.openTickets}`} />}
                        {t.staleTelemetry && <Chip size="small" label="تلمترية قديمة" />}
                      </Stack>
                    </Box>
                  ))}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={4}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title>نطاقات تقترب من الامتلاء ({shown(pools.length, c.poolsNearFull)})</Title>
                {pools.length === 0
                  ? <Typography variant="body2" color="text.secondary">كل النطاقات في متّسع.</Typography>
                  : pools.map((p) => (
                    <Box key={p.id} sx={{ mb: 1.25 }}>
                      <Stack direction="row" justifyContent="space-between" alignItems="center">
                        <Typography variant="body2" fontWeight={700}>{p.name}</Typography>
                        <Typography variant="caption" color="text.secondary">{p.assigned}/{p.usable}</Typography>
                      </Stack>
                      <LinearProgress variant="determinate" value={Math.min(100, p.usedPercent)}
                        color={p.usedPercent >= 90 ? 'error' : 'warning'} sx={{ height: 7, borderRadius: 4, my: 0.5 }} />
                      <Typography variant="caption" color="text.secondary">{p.subnet}{p.towerName ? ` · ${p.towerName}` : ''}</Typography>
                    </Box>
                  ))}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={4}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title path="/clients" label="شاشة العملاء">تنتهي خلال ثلاثة أيام ({expiring.length})</Title>
                {expiring.length === 0
                  ? <Typography variant="body2" color="text.secondary">لا اشتراك على وشك الانتهاء.</Typography>
                  : expiring.map((e, i) => (
                    <Stack key={`${e.clientId}-${i}`} direction="row" spacing={1} alignItems="center" justifyContent="space-between"
                      sx={{ py: 0.6, borderBottom: '1px solid', borderColor: 'divider' }}>
                      <Box sx={{ minWidth: 0 }}>
                        <Typography variant="body2" noWrap>{e.clientName || `عميل ${e.clientId}`}</Typography>
                        <Typography variant="caption" color="text.secondary">{e.planName || '—'} · {when(e.endDate)}</Typography>
                      </Box>
                      <Chip size="small" color={e.daysLeft <= 1 ? 'error' : 'warning'} label={e.daysLeft <= 0 ? 'اليوم' : `${e.daysLeft} يوم`} />
                    </Stack>
                  ))}
              </Paper>
            </Grid>

            <Grid item xs={12} lg={4}>
              <Paper variant="outlined" sx={{ p: 1.5, borderRadius: 2, height: '100%' }}>
                <Title path="/inventory" label="المخزون">مواد تحت حدّ الطلب ({shown(stock.length, c.lowStock)})</Title>
                {stock.length === 0
                  ? <Typography variant="body2" color="text.secondary">المخزون فوق الحدود.</Typography>
                  : stock.map((s) => (
                    <Stack key={s.id} direction="row" spacing={1} alignItems="center" justifyContent="space-between" sx={{ py: 0.5 }}>
                      <Typography variant="body2" noWrap>{s.name}</Typography>
                      <Chip size="small" color={s.quantity <= 0 ? 'error' : 'warning'} label={`${s.quantity} ${s.unit || ''}`} />
                    </Stack>
                  ))}
                <Divider sx={{ my: 1 }} />
                <Typography variant="caption" color="text.secondary">
                  المستحقات المتأخرة: <b>{money(c.overdueAmount)}</b>
                </Typography>
              </Paper>
            </Grid>
          </Grid>
        </>
      )}
    </Box>
  );
}
