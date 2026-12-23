import { useEffect, useState } from 'react';
import { useSearchParams, useNavigate } from 'react-router-dom';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress, Chip,
  Table, TableHead, TableRow, TableCell, TableBody, IconButton, Dialog, DialogTitle,
  DialogContent, DialogActions, MenuItem, Divider, LinearProgress, Tooltip,
  Checkbox, RadioGroup, Radio, FormControlLabel,
} from '@mui/material';
import {
  Add as AddIcon, Edit as EditIcon, Delete as DeleteIcon, Refresh as RefreshIcon,
  CellTower as TowerIcon, Hub as LinkIcon, Visibility as ReportIcon,
  NotificationsActive as BellIcon, Radar as RadioIcon, LinkOff as DisconnectIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useConfirm } from '../components/Confirm';
import { useAuth } from '../context/AuthContext';
import { lira } from '../services/money';
import { readingAgeText, towerClockText, towerStateColors, towerStateLabels, towerStateOf } from '../services/liveState';
import TowerRouterActions from '../components/TowerRouterActions';

const STATUS_COLOR: Record<string, 'default' | 'success' | 'error' | 'warning' | 'info'> = {
  Online: 'success', Offline: 'error', Critical: 'error', Degraded: 'warning',
  Disabled: 'default', Unknown: 'info', Unreachable: 'warning', NeedsConfig: 'warning',
};

// الشاشةُ تقولُ ما في القاعدةِ لا ما تُشبيهُهُ: «Unknown» لم تُقرأ، لا «أوفلاين»،
// فمَن يقرأُ «منقطعٌ» يرسلُ فنّيّاً إلى برجٍ سليمٍ لم يَصِلْهُ قياسٌ بعدُ.
const STATUS_LABEL: Record<string, string> = {
  Online: 'حيّ', Offline: 'منقطع', Critical: 'حرج', Degraded: 'متدهور',
  Disabled: 'موقوف', Unknown: 'لم تُقرأ', Unreachable: 'تعذّر الوصول', NeedsConfig: 'يلزم إعداد الوصول',
};

const ROLE_LABEL: Record<string, string> = {
  Backbone: 'عمود فقري', Distribution: 'توزيع', LastMile: 'وصلة نهائية', Unknown: 'لم يُحدّد',
};

const SEVERITY: Record<string, 'error' | 'warning' | 'info'> = {
  error: 'error', warning: 'warning', info: 'info',
};

const emptyTower = { name: '', code: '', region: '', location: '', latitude: '', longitude: '', notes: '', isActive: true };

const shortDate = (v?: string) => (v ? new Date(v).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');
const pct = (v?: number) => (v == null ? '—' : `${Math.round(v)}%`);

function HealthBadge({ health }: { health?: any }) {
  if (!health) return null;
  const color = health.grade === 'good' ? 'success' : health.grade === 'warn' ? 'warning' : 'error';
  return (
    <Tooltip title={`${health.errors} حرجة · ${health.warnings} تحذير`}>
      <Chip color={color as any} label={`صحة البرج ${health.score}/100`} />
    </Tooltip>
  );
}

function Section({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <Box sx={{ mt: 3 }}>
      <Typography variant="subtitle1" fontWeight={700} gutterBottom>{title}</Typography>
      {children}
    </Box>
  );
}

function StatChips({ label, value, color }: { label: string; value: React.ReactNode; color?: any }) {
  return (
    <Box sx={{ px: 1.5, py: 1, borderRadius: 2, bgcolor: 'background.default', minWidth: 110 }}>
      <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
      <Typography variant="body2" fontWeight={700} color={color}>{value}</Typography>
    </Box>
  );
}

function TowerReport({ id, onChanged }: { id: number; onChanged: () => void }) {
  const ask = useConfirm();
  const navigate = useNavigate();
  const { isAdmin } = useAuth();
  const [report, setReport] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [actionError, setActionError] = useState('');
  const [dropping, setDropping] = useState(0);

  // الفصلُ على راوتر هذا المشترك وحده: بلا MikroTikServerId تذهب الحزمة إلى كل NAS
  // مسجَّل، فيُفصل ما لا يخصّ البرج ويُظنّ أن العطل من هنا.
  const dropSession = async (c: any) => {
    const ok = await ask(
      `فصل جلسة «${c.clientName || c.clientUsername}» الآن؟\n`
      + 'يُرسل Disconnect-Request إلى راوتره فيُغلق PPPoE ويعيد الربط بالحساب نفسه؛ '
      + 'لا يُعطَّل الحساب ولا يُمسّ الاشتراك.',
      { danger: true },
    );
    if (!ok) return;
    setDropping(c.id);
    setActionError('');
    try {
      const res = await api.post('/device-control/disconnect', {
        username: c.clientUsername,
        mikroTikDeviceId: c.serverId ?? null,
      });
      const d = res.data?.data;
      // العددُ وحدَهُ يُخفي الصامتَ: «٠ من ٢» يقولُ «أُرسلَ»، والراوترُ الصامتُ لم
      // يُنزلْ اتصالاً — جملةُ الخادمِ تسمِّي السامعَ وغيرَ السامعِ وسطرَ radacct.
      setNotice(d?.message
        ?? (d?.acknowledgedCount != null
          ? `أكد الفصلَ ${d.acknowledgedCount} من ${d.nasCount} راوترات موجَّهة`
          : (res.data?.message || 'تم إرسال طلب الفصل')));
    } catch (e: any) {
      setActionError(e.response?.data?.message || 'فصل الجلسة لم يصل إلى الراوتر');
    } finally {
      setDropping(0);
    }
  };

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get(`/network/towers/${id}/report`);
      setReport(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل التقرير');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, [id]); // eslint-disable-line react-hooks/exhaustive-deps

  if (loading) return <Box p={4}><LinearProgress /></Box>;
  if (error) return <Alert severity="error" sx={{ m: 2 }}>{error}</Alert>;
  if (!report) return null;

  const s = report.summary || {};
  const cpe = report.cpeSummary || {};

  return (
    <Box sx={{ p: 2 }}>
      <Box display="flex" justifyContent="space-between" alignItems="center" flexWrap="wrap" gap={1}>
        <Box display="flex" alignItems="center" gap={1.5}>
          <TowerIcon color="primary" />
          <Typography variant="h6" fontWeight={700}>{report.tower.name}</Typography>
          {report.tower.code && <Chip size="small" label={report.tower.code} />}
          {!report.tower.isActive && <Chip size="small" color="default" label="معطّل" />}
          <HealthBadge health={s.health} />
        </Box>
        <Box display="flex" gap={1} alignItems="center">
          {/* «آخر تحديث» كانت تُقرأُ من لحظةِ رسمِ الصفحةِ، فتُحيّي أبراجاً قياسُها من
              أمسٍ وتُقنعُ القارئَ أنَّ ما أمامَهُ الآنَ — الساعةُ الآنَ آخرُ إجابةٍ. */}
          <Chip size="small" color={towerStateColors[towerStateOf(report.telemetry?.state)]}
            label={towerStateLabels[towerStateOf(report.telemetry?.state)]} />
          <Tooltip title={`رُسمَتِ الصفحةُ ${shortDate(report.generatedAt)}`}>
            <Typography variant="caption" color="text.secondary">{towerClockText(report.telemetry)}</Typography>
          </Tooltip>
          <Button size="small" startIcon={<RadioIcon />}
            onClick={() => navigate(`/radios?towerId=${report.tower.id}`)}>
            التحكم بالراديو
          </Button>
          <IconButton size="small" onClick={load}><RefreshIcon fontSize="small" /></IconButton>
        </Box>
      </Box>

      {report.tower.location && (
        <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
          {report.tower.region}{report.tower.region ? ' — ' : ''}{report.tower.location}
          {report.tower.latitude != null && report.tower.longitude != null
            ? ` · إحداثيات ${Number(report.tower.latitude).toFixed(5)}, ${Number(report.tower.longitude).toFixed(5)}`
            : ''}
        </Typography>
      )}

      {(notice || actionError) && (
        <Box sx={{ mt: 1.5 }}>
          {actionError
            ? <Alert severity="error" onClose={() => setActionError('')}>{actionError}</Alert>
            : <Alert severity="success" onClose={() => setNotice('')}>{notice}</Alert>}
        </Box>
      )}

      <Divider sx={{ mt: 2 }} />

      <Box display="flex" gap={1} flexWrap="wrap" sx={{ mt: 2 }}>
        <StatChips label="راوترات (حية)" value={`${s.routersOnline}/${s.routerCount}`} color={s.routerCount && !s.routersOnline ? 'error.main' : undefined} />
        <StatChips label="نقاط وصول (حية)" value={`${s.apsOnline}/${s.apCount}`} />
        <StatChips label="بطاقات راديو (حية)" value={`${s.radiosOnline}/${s.radioCount}`}
          color={s.radioCount && !s.radiosOnline ? 'warning.main' : undefined} />
        <StatChips label="جلسات نشطة" value={s.activeSessions} />
        <StatChips label="مشتركون" value={s.subscriberCount} />
        <StatChips label="اشتراكات عاملة" value={s.activeSubscriptions} />
        <StatChips label="تنتهي خلال ٣ أيام" value={s.expiringSoon} color={s.expiringSoon ? 'warning.main' : undefined} />
        <StatChips label="منتهية" value={s.expiredSubscriptions} color={s.expiredSubscriptions ? 'error.main' : undefined} />
        <StatChips label="وصلات (ساقطة)" value={`${s.linksDown}/${s.linkCount}`} color={s.linksDown ? 'error.main' : undefined} />
        <StatChips label="تذاكر مفتوحة" value={s.openTickets} color={s.openTickets ? 'warning.main' : undefined} />
        <StatChips label="تحصيل هذا الشهر" value={lira(s.monthCollected)} />
        <StatChips label="مستحقات" value={lira(s.outstanding)} color={s.outstanding ? 'warning.main' : undefined} />
        <StatChips label="فواتير متأخرة" value={s.overdueInvoices} color={s.overdueInvoices ? 'error.main' : undefined} />
        <StatChips label="أجهزة إشارة ضعيفة" value={cpe.weak} color={cpe.weak ? 'warning.main' : undefined} />
        <StatChips label="متوسط الإشارة" value={cpe.avgSignal == null ? '—' : `${cpe.avgSignal} dBm`} />
      </Box>

      {report.health?.issues?.length > 0 && (
        <Section title="نقاط تحتاج انتباهاً">
          <Box display="flex" flexDirection="column" gap={1}>
            {report.health.issues.map((i: any, k: number) => (
              <Alert key={k} severity={SEVERITY[i.severity] || 'info'} sx={{ py: 0.25 }}>{i.message}</Alert>
            ))}
          </Box>
        </Section>
      )}

      <Section title={`راوترات NAS (${report.routers.length})`}>
        {report.routers.length === 0 ? <Typography color="text.secondary">لا راوترات مسجّلة على هذا البرج</Typography> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الاسم</TableCell><TableCell>NAS-Identifier</TableCell>
                <TableCell>IP إدارة</TableCell><TableCell>نفق</TableCell>
                <TableCell>جهاز مسجّل</TableCell><TableCell>الحالة</TableCell>
                <TableCell align="right">CPU</TableCell><TableCell align="right">ذاكرة</TableCell>
                <TableCell align="right">جلسات</TableCell><TableCell>آخر وصول ناجح</TableCell>
                {isAdmin && <TableCell>قراءة من السيرفر</TableCell>}
              </TableRow>
            </TableHead>
            <TableBody>
              {report.routers.map((r: any) => (
                <TableRow key={r.id} hover>
                  <TableCell>{r.name}</TableCell>
                  <TableCell>{r.nasIdentifier || '—'}</TableCell>
                  <TableCell>{r.managementIp || '—'}</TableCell>
                  <TableCell>{r.vpnIp || '—'}</TableCell>
                  <TableCell>
                    {r.deviceName
                      ? <Chip size="small" color={r.deviceOnline === true ? 'success' : 'default'} label={`${r.deviceName}${r.deviceEnabled === false ? ' (موقوف)' : !r.deviceLastCheckedAt ? ' (لم يُفحص)' : r.deviceIsStale || r.deviceOnline == null ? ' (بلا فحص حديث)' : r.deviceOnline ? '' : ' (تعذّر فحص API)'}`} />
                      : <Chip size="small" color="warning" label="غير مربوط بسجل"/>}
                  </TableCell>
                  <TableCell>
                    <Chip size="small" color={STATUS_COLOR[r.status] || 'default'} label={r.status === 'Unknown' && r.lastSeenAt ? 'بلا قياس حديث' : STATUS_LABEL[r.status] ?? r.status} />
                    {r.isStale && <Typography variant="caption" color="text.secondary" display="block">مقاييس SNMP قديمة</Typography>}
                  </TableCell>
                  <TableCell align="right">{pct(r.cpuLoadPercent)}</TableCell>
                  <TableCell align="right">{pct(r.memoryUsedPercent)}</TableCell>
                  <TableCell align="right">{r.activeSessions ?? '—'}</TableCell>
                  <TableCell>{shortDate(r.lastSeenAt)}</TableCell>
                  {isAdmin && <TableCell>{r.deviceId ? <TowerRouterActions deviceId={r.deviceId} name={r.name}
                    onChanged={(message, failed) => {
                      setNotice(failed ? '' : message);
                      setActionError(failed ? message : '');
                      load(); onChanged();
                    }} /> : 'يلزم ربط بطاقة السيرفر أولاً'}</TableCell>}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Section>

      <Section title={`نقاط الوصول (${report.accessPoints.length})`}>
        {report.accessPoints.length === 0 ? <Typography color="text.secondary">لا نقاط وصول على هذا البرج</Typography> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الاسم</TableCell><TableCell>الموديل</TableCell><TableCell>SSID</TableCell>
                <TableCell>IP إدارة</TableCell><TableCell>الحالة</TableCell>
                <TableCell align="right">أجهزة</TableCell><TableCell align="right">حية</TableCell>
                <TableCell align="right">متوسط الإشارة</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {report.accessPoints.map((a: any) => (
                <TableRow key={a.id} hover>
                  <TableCell>{a.name}</TableCell>
                  <TableCell>{a.model || '—'}</TableCell>
                  <TableCell>{a.ssid || '—'}</TableCell>
                  <TableCell>{a.managementIp || '—'}</TableCell>
                  <TableCell><Chip size="small" color={STATUS_COLOR[a.status] || 'default'} label={STATUS_LABEL[a.status] ?? a.status} /></TableCell>
                  <TableCell align="right">{a.cpeCount}</TableCell>
                  <TableCell align="right">{a.cpeOnline}</TableCell>
                  <TableCell align="right">{a.avgSignal == null ? '—' : `${Math.round(a.avgSignal)} dBm`}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Section>

      <Section title={`أجهزة الراديو عند هذا البرج (${report.radios?.length ?? 0})`}>
        {(report.radios?.length ?? 0) === 0 ? (
          <Typography color="text.secondary">
            لا بطاقة وصول مسجّلة: الجرد يصف العلَب، والتحكمُ الحيّ يبدأ من شاشة أجهزة الراديو
          </Typography>
        ) : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الاسم</TableCell><TableCell>الماركة</TableCell><TableCell>الدور</TableCell>
                <TableCell>العنوان</TableCell><TableCell>التردد/العرض</TableCell>
                <TableCell align="right">القدرة</TableCell><TableCell align="right">الإشارة</TableCell>
                <TableCell align="right">موصولون</TableCell><TableCell>الحالة</TableCell>
                <TableCell>آخر قراءة</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {report.radios.map((r: any) => (
                <TableRow key={r.id} hover>
                  <TableCell>
                    {r.name}
                    <Typography variant="caption" color="text.secondary" display="block">
                      {r.owner === 'Tower' ? 'من جرد البرج' : `عند مشترك: ${r.clientName || r.clientId}`}
                    </Typography>
                  </TableCell>
                  <TableCell>{r.vendor}{r.model ? ` · ${r.model}` : ''}</TableCell>
                  <TableCell>{r.role === 'Receiver' ? 'مستقبِل' : r.role === 'Transmitter' ? 'مرسِل' : 'دور غير محدّد'} · {r.kind === 'Unknown' ? 'نوع غير محدّد' : r.kind}</TableCell>
                  <TableCell>{r.managementIp}:{r.port}</TableCell>
                  <TableCell>
                    {r.frequencyMHz == null ? '—' : `${r.frequencyMHz} MHz`}
                    {r.channelWidthMHz != null ? ` / ${r.channelWidthMHz}` : ''}
                    {r.radioEnabled === false && <Chip size="small" color="warning" label="مفصول" sx={{ mr: 0.5 }} />}
                  </TableCell>
                  <TableCell align="right">{r.txPowerDbm == null ? '—' : `${r.txPowerDbm} dBm`}</TableCell>
                  <TableCell align="right">{r.signalDbm == null ? '—' : `${r.signalDbm} dBm`}</TableCell>
                  <TableCell align="right">{r.connectedClients ?? '—'}</TableCell>
                  <TableCell>
                    <Chip size="small" color={STATUS_COLOR[r.status] || 'default'} label={STATUS_LABEL[r.status] ?? r.status} />
                    {r.isStale && <Typography variant="caption" color="text.secondary" display="block">بقايا قراءة</Typography>}
                    {r.lastError && (
                      <Tooltip title={r.lastError}>
                        <Typography variant="caption" color="error.main" display="block">سبب الفشل</Typography>
                      </Tooltip>
                    )}
                  </TableCell>
                  <TableCell>{shortDate(r.configReadAt)}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Section>

      <Section title={`وصلات PTP (${report.links.length})`}>
        {report.links.length === 0 ? <Typography color="text.secondary">لا وصلات تسند أو تخرج من هذا البرج</Typography> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الوصلة</TableCell><TableCell>الطرف الآخر</TableCell><TableCell>الدور</TableCell>
                <TableCell>التردد/العرض</TableCell><TableCell>المحاورة</TableCell>
                <TableCell align="right">المسافة</TableCell><TableCell align="right">السعة</TableCell>
                <TableCell>الحالة</TableCell><TableCell>آخر هبوط</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {report.links.map((l: any) => {
                const peer = l.fromTowerId === report.tower.id ? l.toTowerName : l.fromTowerName;
                return (
                  <TableRow key={l.id} hover>
                    <TableCell>
                      <Box display="flex" alignItems="center" gap={0.5}>
                        <LinkIcon fontSize="small" color="action" />{l.name}
                        {l.isBackup && <Chip size="small" variant="outlined" label="احتياطي" />}
                        {l.isExternalTower && <Chip size="small" color="warning" label="برج الغير" />}
                      </Box>
                    </TableCell>
                    <TableCell>{peer || '—'}</TableCell>
                    <TableCell>{ROLE_LABEL[l.linkRole] || l.linkRole}</TableCell>
                    <TableCell>{[l.band || l.frequency, l.channelWidth].filter(Boolean).join(' · ') || '—'}</TableCell>
                    <TableCell>{l.modulation || '—'}</TableCell>
                    <TableCell align="right">{l.distanceKm ? `${l.distanceKm} كم` : '—'}</TableCell>
                    <TableCell align="right">{l.capacityMbps ? `${l.capacityMbps} Mbps` : '—'}</TableCell>
                    <TableCell><Chip size="small" color={STATUS_COLOR[l.status] || 'default'} label={STATUS_LABEL[l.status] ?? l.status} /></TableCell>
                    <TableCell>{shortDate(l.lastDownAt)}</TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        )}
      </Section>

      <Section title={`نطاقات العناوين (${report.pools.length})`}>
        {report.pools.length === 0 ? <Typography color="text.secondary">لا نطاقات IP منسوبة لهذا البرج</Typography> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الاسم</TableCell><TableCell>النطاق</TableCell><TableCell>البوابة</TableCell>
                <TableCell>النوع</TableCell><TableCell>VLAN</TableCell>
                <TableCell align="right">مخصّص</TableCell><TableCell align="right">متاح</TableCell>
                <TableCell align="right">الإشغال</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {report.pools.map((p: any) => (
                <TableRow key={p.id} hover>
                  <TableCell>{p.name}</TableCell>
                  <TableCell>{p.subnet || '—'}</TableCell>
                  <TableCell>{p.gateway || '—'}</TableCell>
                  <TableCell>{p.poolType}</TableCell>
                  <TableCell>{p.vlanId ?? '—'}</TableCell>
                  <TableCell align="right">{p.assigned}</TableCell>
                  <TableCell align="right">{p.addressCount == null ? '—' : Math.max(0, p.addressCount - p.assigned)}</TableCell>
                  <TableCell align="right">
                    {p.usedPercent == null ? '—' : (
                      <Box display="flex" alignItems="center" gap={1} justifyContent="flex-end">
                        <Box sx={{ width: 70 }}>
                          <LinearProgress variant="determinate" value={Math.min(100, p.usedPercent)}
                            color={p.usedPercent >= 90 ? 'error' : p.usedPercent >= 75 ? 'warning' : 'success'} />
                        </Box>
                        <Typography variant="caption">{p.usedPercent}%</Typography>
                      </Box>
                    )}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
      </Section>

      <Section title={`أجهزة المشتركين (${cpe.total || 0})`}>
        <Box display="flex" gap={1} flexWrap="wrap" mb={1.5}>
          <Chip size="small" color="success" label={`حيّ ${cpe.online || 0}`} />
          <Chip size="small" color="error" label={`قاطع ${cpe.offline || 0}`} />
          <Chip size="small" label={`غير معروف ${cpe.unknown || 0}`} />
          {!!cpe.weak && <Chip size="small" color="warning" label={`إشارة ضعيفة ${cpe.weak}`} />}
        </Box>
        {cpe.weakest?.length > 0 && (
          <>
            <Typography variant="caption" color="text.secondary">أضعف الإشارات — أول عشرة تستحق زيارة</Typography>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>المشترك</TableCell><TableCell>الحساب</TableCell><TableCell>الهاتف</TableCell>
                  <TableCell>نقطة الوصول</TableCell><TableCell>الجهاز</TableCell>
                  <TableCell align="right">الإشارة</TableCell><TableCell>الحالة</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {cpe.weakest.map((c: any) => (
                  <TableRow key={c.id} hover>
                    <TableCell>{c.clientName || '—'}</TableCell>
                    <TableCell>{c.clientUsername || '—'}</TableCell>
                    <TableCell>{c.clientPhone || '—'}</TableCell>
                    <TableCell>{c.accessPointName || '—'}</TableCell>
                    <TableCell>{c.model || c.serialNumber || '—'}</TableCell>
                    <TableCell align="right">
                      <Typography variant="body2" color={c.signalLevel <= -75 ? 'error.main' : c.signalLevel <= -70 ? 'warning.main' : 'text.primary'}>
                        {c.signalLevel == null ? '—' : `${c.signalLevel} dBm`}
                      </Typography>
                    </TableCell>
                    <TableCell><Chip size="small" color={STATUS_COLOR[c.status] || 'default'} label={STATUS_LABEL[c.status] ?? c.status} /></TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </>
        )}
      </Section>

      {(report.planMix?.length > 0 || report.tickets?.length > 0) && (
        <Grid container spacing={2} sx={{ mt: 0.5 }}>
          {report.planMix?.length > 0 && (
            <Grid item xs={12} md={5}>
              <Section title="توزيع الباقات">
                <Box display="flex" gap={1} flexWrap="wrap">
                  {report.planMix.map((p: any) => (
                    <Chip key={p.plan} label={`${p.plan}${p.speed ? ` — ${p.speed}` : ''}: ${p.count}`} variant="outlined" />
                  ))}
                </Box>
              </Section>
            </Grid>
          )}
          {report.tickets?.length > 0 && (
            <Grid item xs={12} md={7}>
              <Section title="آخر التذاكر">
                <Table size="small">
                  <TableHead>
                    <TableRow><TableCell>#</TableCell><TableCell>المشترك</TableCell><TableCell>العنوان</TableCell><TableCell>الحالة</TableCell></TableRow>
                  </TableHead>
                  <TableBody>
                    {report.tickets.slice(0, 12).map((t: any) => (
                      <TableRow key={t.id} hover>
                        <TableCell>{t.id}</TableCell>
                        <TableCell>{t.clientName || '—'}</TableCell>
                        <TableCell>{t.title}</TableCell>
                        <TableCell>
                          <Chip size="small" color={t.isOpen ? 'warning' : 'default'}
                            label={`${t.isOpen ? '' : 'مغلقة '}${t.status}`} />
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Section>
            </Grid>
          )}
        </Grid>
      )}

      {report.cpes?.length > 0 && (
        <Section title="كل أجهزة البرج">
          <Typography variant="caption" color="text.secondary">
            {Math.min(report.cpes.length, 300)} من {report.cpes.length} جهازاً معروضة
          </Typography>
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>المشترك</TableCell><TableCell>الحساب</TableCell><TableCell>نقطة الوصول</TableCell>
                <TableCell>الموديل</TableCell><TableCell>الرقم التسلسلي</TableCell>
                <TableCell>IP</TableCell><TableCell align="right">الإشارة</TableCell><TableCell>الحالة</TableCell>
                {isAdmin && <TableCell align="right">الجلسة</TableCell>}
              </TableRow>
            </TableHead>
            <TableBody>
              {report.cpes.slice(0, 300).map((c: any) => (
                <TableRow key={c.id} hover>
                  <TableCell>{c.clientName || '—'}</TableCell>
                  <TableCell>{c.clientUsername || '—'}</TableCell>
                  <TableCell>{c.accessPointName || '—'}</TableCell>
                  <TableCell>{c.model || '—'}</TableCell>
                  <TableCell>{c.serialNumber || '—'}</TableCell>
                  <TableCell>{c.managementIp || '—'}</TableCell>
                  <TableCell align="right">{c.signalLevel == null ? '—' : `${c.signalLevel} dBm`}</TableCell>
                  <TableCell><Chip size="small" color={STATUS_COLOR[c.status] || 'default'} label={STATUS_LABEL[c.status] ?? c.status} /></TableCell>
                  {isAdmin && (
                    <TableCell align="right">
                      {c.clientUsername ? (
                        <Tooltip title={c.serverId
                          ? 'فصلُ جلسة PPPoE الحيّة على راوتره وحده'
                          : 'لا راوتر مسجَّل لهذا الحساب — يُوجَّه الطلب إلى كل NAS'}>
                          <span>
                            <IconButton size="small" color="error" disabled={dropping === c.id} onClick={() => dropSession(c)}>
                              {dropping === c.id ? <CircularProgress size={16} /> : <DisconnectIcon fontSize="small" />}
                            </IconButton>
                          </span>
                        </Tooltip>
                      ) : '—'}
                    </TableCell>
                  )}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Section>
      )}

      <Box display="flex" justifyContent="flex-end" mt={3}>
        <Button variant="outlined" onClick={() => { load(); onChanged(); }}>تحديث الجرد</Button>
      </Box>
    </Box>
  );
}

const ALERT_EVENTS = [
  { key: 'TowerFault', label: 'انقطاع' },
  { key: 'TowerRecovered', label: 'عودة' },
];

/// محددو التنبيه لا مُرسلوه: هذه الشاشة لا تُنشئ حدثاً، بل تقول فقط مَن يقرعه في جرسه.
function AlertTargetsDialog({ siteId, siteName, onClose, onSaved }:
  { siteId: number; siteName: string; onClose: () => void; onSaved: (msg: string) => void }) {
  const [scope, setScope] = useState<'tower' | 'any'>('tower');
  const [list, setList] = useState<any[]>([]);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');

  const showScope = siteId > 0;
  const tid = showScope && scope === 'tower' ? siteId : 0;

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      // حدثان مستقلّان: قراءتهما واحداً بعد الآخر تضاعف زمن فتح النافذة بلا سبب،
      // والدمج تحت ينتظر الجوابين معاً فيبقى ترتيب الأعمدة كما هو.
      const answers = await Promise.all(
        ALERT_EVENTS.map((ev) => api.get('/alerts/recipients', { params: { eventType: ev.key, towerSiteId: tid } })),
      );
      const merged = new Map<number, any>();
      answers.forEach((res, i) => {
        const ev = ALERT_EVENTS[i];
        for (const u of res.data?.data ?? []) {
          const row = merged.get(u.userId) || { userId: u.userId, fullName: u.fullName, username: u.username, role: u.role };
          row[ev.key] = !!u.isEnabled;
          row[`own_${ev.key}`] = !!u.scopedToTower;
          merged.set(u.userId, row);
        }
      });
      setList(Array.from(merged.values()));
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر قراءة المحدَّدين');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, [tid]); // eslint-disable-line react-hooks/exhaustive-deps

  const toggle = (ev: string, id: number) =>
    setList((prev) => prev.map((r) => (r.userId === id ? { ...r, [ev]: !r[ev] } : r)));

  const save = async () => {
    setSaving(true);
    setError('');
    try {
      for (const ev of ALERT_EVENTS) {
        await api.put('/alerts/recipients', {
          eventType: ev.key,
          towerSiteId: tid,
          userIds: list.filter((r) => r[ev.key]).map((r) => r.userId),
        });
      }
      onSaved('حُفظ من يُنبَّه');
      onClose();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    } finally {
      setSaving(false);
    }
  };

  const countOf = (ev: string) => list.filter((r) => r[ev]).length;

  return (
    <Dialog open onClose={onClose} maxWidth="sm" fullWidth scroll="body">
      <DialogTitle>مَن يُنبَّه عند خلل برج؟</DialogTitle>
      <DialogContent>
        <Typography variant="body2" color="text.secondary" gutterBottom>
          الإشعارُ يظهر في جرس التطبيق لدى من يُحدَّد هنا عند سقوط جهازٍ على البرج أو عودته.
          لا شيء في هذه الشاشة يُرسَل إلى أحدٍ في الخارج.
        </Typography>

        {showScope && (
          <RadioGroup row value={scope} onChange={(e) => setScope(e.target.value as any)} sx={{ my: 1 }}>
            <FormControlLabel value="tower" control={<Radio size="small" />} label={`هذا البرج: ${siteName}`} />
            <FormControlLabel value="any" control={<Radio size="small" />} label="كل الأبراج" />
          </RadioGroup>
        )}

        {error && <Alert severity="error" sx={{ mb: 1 }} onClose={() => setError('')}>{error}</Alert>}
        {loading ? <LinearProgress /> : (
          <>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell>الموظف</TableCell>
                  <TableCell>الدور</TableCell>
                  {ALERT_EVENTS.map((ev) => (
                    <TableCell key={ev.key} align="center" sx={{ whiteSpace: 'nowrap' }}>{ev.label}</TableCell>
                  ))}
                </TableRow>
              </TableHead>
              <TableBody>
                {list.map((r) => (
                  <TableRow key={r.userId} hover>
                    <TableCell>
                      {r.fullName}
                      <Typography variant="caption" color="text.secondary" display="block">{r.username}</Typography>
                    </TableCell>
                    <TableCell><Chip size="small" variant="outlined" label={r.role} /></TableCell>
                    {ALERT_EVENTS.map((ev) => (
                      <TableCell key={ev.key} align="center" sx={{ p: 0 }}>
                        <Checkbox size="small" checked={!!r[ev.key]} onChange={() => toggle(ev.key, r.userId)}
                          // إرثٌ من «كل الأبراج» لا قرارٌ لهذا البرج: يُعرض مموَّهاً لأن
                          // تفعيله أو إطفاؤه هنا يكتبان قراراً صريحاً جديداً.
                          sx={r[`own_${ev.key}`] ? undefined : { opacity: 0.55 }} />
                      </TableCell>
                    ))}
                  </TableRow>
                ))}
                {list.length === 0 && (
                  <TableRow><TableCell colSpan={4} align="center">لا موظفين نشطين في النظام</TableCell></TableRow>
                )}
              </TableBody>
            </Table>
            <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
              {`انقطاع: ${countOf('TowerFault')} · عودة: ${countOf('TowerRecovered')} — `}
              بلا أي تحديدٍ يبقى الأدمن مستلِمَ التنبيه تلقائياً حتى لا يسقط الانقطاع بلا أن يسمعه أحد.
              {showScope && scope === 'tower' && ' الصفّ المموَّه قرارٌ من «كل الأبراج» يسري هنا ما لم تُغيّره.'}
            </Typography>
          </>
        )}
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose}>إلغاء</Button>
        <Button variant="contained" disabled={saving || loading} onClick={save}>
          {saving ? 'جارٍ الحفظ…' : 'حفظ'}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

export default function Towers() {
  const ask = useConfirm();
  const { hasPermission } = useAuth();
  const [params, setParams] = useSearchParams();
  const [rows, setRows] = useState<any[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [filter, setFilter] = useState('');
  const [editing, setEditing] = useState<any>(null);
  const [form, setForm] = useState<any>(emptyTower);
  const [saving, setSaving] = useState(false);
  const [reportFor, setReportFor] = useState<number | null>(null);
  const [alertFor, setAlertFor] = useState<{ id: number; name: string } | null>(null);
  const canDesignate = hasPermission('settings.manage');

  const load = async () => {
    setLoading(true);
    setError('');
    try {
      const res = await api.get('/network/towers/board');
      setRows(res.data?.data ?? []);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الأبراج');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, []);

  // وجهتُ الجرس (/towers?site=7) تفتح تقرير البرج وحده: نقرةُ إشعارٍ يجب أن تصل
  // إلى المكان الذي فيه الخبر، لا إلى قائمةٍ يبحث فيها صاحبُها عن البرج.
  // المعالِمُ يُمحى مهما كان الجرس: بقاؤه يوحي بأن الشاشة مُفلترة على برجٍ وهي ليست كذلك.
  useEffect(() => {
    const site = Number(params.get('site') || 0);
    if (!site || loading) return;
    if (rows.length > 0) setReportFor(site);
    params.delete('site');
    setParams(params, { replace: true });
  }, [params, rows, loading]); // eslint-disable-line react-hooks/exhaustive-deps

  const visible = rows.filter((r) => {
    if (!filter.trim()) return true;
    const t = r.tower || {};
    const q = filter.trim().toLowerCase();
    return [t.name, t.code, t.region, t.location].some((v: any) => String(v || '').toLowerCase().includes(q));
  });

  const totals = rows.reduce((a, r) => ({
    towers: a.towers + 1,
    routers: a.routers + r.routerCount,
    aps: a.aps + r.apCount,
    radios: a.radios + (r.radioCount || 0),
    cpe: a.cpe + r.cpeCount,
    online: a.online + r.cpeOnline,
    links: a.links + r.linkCount,
    down: a.down + r.linksDown,
    weak: a.weak + r.weakSignals,
    tickets: a.tickets + r.openTickets,
    sessions: a.sessions + r.activeSessions,
  }), { towers: 0, routers: 0, aps: 0, radios: 0, cpe: 0, online: 0, links: 0, down: 0, weak: 0, tickets: 0, sessions: 0 });

  const openCreate = () => { setForm(emptyTower); setEditing({ id: 0 }); };
  const openEdit = (t: any) => {
    setForm({
      name: t.name || '', code: t.code || '', region: t.region || '', location: t.location || '',
      latitude: t.latitude ?? '', longitude: t.longitude ?? '', notes: t.notes || '', isActive: !!t.isActive,
    });
    setEditing({ id: t.id });
  };

  const save = async () => {
    if (!form.name.trim()) { setError('اسم البرج مطلوب'); return; }
    setSaving(true);
    setError('');
    const payload = {
      ...form,
      latitude: form.latitude === '' ? null : Number(form.latitude),
      longitude: form.longitude === '' ? null : Number(form.longitude),
    };
    try {
      if (editing.id) await api.put(`/network/towers/${editing.id}`, payload);
      else await api.post('/network/towers', payload);
      setSuccess(editing.id ? 'تم تحديث البرج' : 'تم إنشاء البرج');
      setEditing(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    } finally {
      setSaving(false);
    }
  };

  const remove = async (id: number) => {
    if (!(await ask('حذف البرج من الجرد؟', { danger: true }))) return;
    try {
      await api.delete(`/network/towers/${id}`);
      setSuccess('تم حذف البرج');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحذف');
    }
  };

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
        <Box>
          <Typography variant="h4" fontWeight={700}>الأبراج والجرد الشبكي</Typography>
          <Typography variant="body2" color="text.secondary">
            كل برج وما يحمله: راوترات، نقاط وصول، وصلات، مشتركون، وعائد
          </Typography>
        </Box>
        <Box display="flex" gap={1} alignItems="center">
          <TextField size="small" placeholder="بحث بالاسم أو الرمز أو المنطقة" value={filter}
            onChange={(e) => setFilter(e.target.value)} />
          <IconButton onClick={load}><RefreshIcon /></IconButton>
          {canDesignate && (
            <Button variant="outlined" startIcon={<BellIcon />} onClick={() => setAlertFor({ id: 0, name: 'كل الأبراج' })}>
              من يُنبَّه
            </Button>
          )}
          <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>برج جديد</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      {!loading && (
        <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
          <StatChips label="أبراج" value={totals.towers} />
          <StatChips label="راوترات" value={totals.routers} />
          <StatChips label="نقاط وصول" value={totals.aps} />
          <StatChips label="بطاقات راديو" value={totals.radios} color={totals.radios ? undefined : 'warning.main'} />
          <StatChips label="أجهزة حية" value={`${totals.online}/${totals.cpe}`} />
          <StatChips label="جلسات نشطة" value={totals.sessions} />
          <StatChips label="وصلات ساقطة" value={`${totals.down}/${totals.links}`} color={totals.down ? 'error.main' : undefined} />
          <StatChips label="إشارات ضعيفة" value={totals.weak} color={totals.weak ? 'warning.main' : undefined} />
          <StatChips label="تذاكر مفتوحة" value={totals.tickets} />
        </Box>
      )}

      {loading ? <LinearProgress /> : visible.length === 0 ? (
        <Paper sx={{ p: 4, textAlign: 'center', borderRadius: 3 }}>
          <Typography color="text.secondary">
            {rows.length === 0 ? 'لا أبراج في الجرد بعد — ابدأ بإضافة أول برج' : 'لا نتيجة للبحث'}
          </Typography>
        </Paper>
      ) : (
        <Grid container spacing={2}>
          {visible.map((r) => {
            const t = r.tower;
            return (
              <Grid item xs={12} md={6} lg={4} key={t.id}>
                <Paper sx={{ p: 2, borderRadius: 3, height: '100%', borderLeft: '4px solid',
                  borderColor: r.status === 'Critical' ? 'error.main' : r.status === 'Online' ? 'success.main' : 'divider' }}>
                  <Box display="flex" justifyContent="space-between" alignItems="flex-start">
                    <Box>
                      <Typography fontWeight={700}>{t.name}</Typography>
                      <Typography variant="caption" color="text.secondary">
                        {[t.code, t.region, t.location].filter(Boolean).join(' · ') || 'بلا تفاصيل'}
                      </Typography>
                    </Box>
                    <Chip size="small" color={STATUS_COLOR[r.status] || 'default'} label={r.status === 'Unknown' && r.telemetryEverRead ? 'بلا قياس حديث' : STATUS_LABEL[r.status] ?? r.status} />
                  </Box>

                  <Box display="flex" gap={0.5} flexWrap="wrap" sx={{ my: 1.5 }}>
                    <Chip size="small" variant="outlined" label={`راوتر ${r.routersOnline}/${r.routerCount}`} />
                    <Chip size="small" variant="outlined" label={`AP ${r.apsOnline}/${r.apCount}`} />
                    {r.radioCount > 0 && (
                      <Chip size="small" variant="outlined" label={`راديو ${r.radiosOnline}/${r.radioCount}`} />
                    )}
                    <Chip size="small" variant="outlined" label={`أجهزة ${r.cpeOnline}/${r.cpeCount}`} />
                    {!!r.activeSessions && <Chip size="small" variant="outlined" label={`جلسات ${r.activeSessions}`} />}
                    {!!r.linkCount && (
                      <Chip size="small" variant="outlined" color={r.linksDown ? 'error' : 'default'}
                        label={`وصلات ${r.linkCount - r.linksDown}/${r.linkCount}`} />
                    )}
                    {!!r.weakSignals && <Chip size="small" color="warning" label={`إشارة ${r.weakSignals}`} />}
                    {!!r.ipAssigned && <Chip size="small" variant="outlined" label={`IP ${r.ipAssigned}`} />}
                    {!!r.openTickets && <Chip size="small" color="info" label={`تذاكر ${r.openTickets}`} />}
                    {!r.hasCoords && <Chip size="small" label="بلا إحداثيات" />}
                    {/* رقمٌ واحدٌ يكفي: اللوحةُ كانت تقولُ «تلمتريةٌ قديمةٌ» ولا تقولُ
                        من كم، والقديمُ بعدَ ستَّ عشرةَ دقيقةً غيرُ القديمِ بعدَ أربعةِ أيامٍ. */}
                    {r.routerCount > 0 && (
                      <Tooltip title={`${towerStateLabels[towerStateOf(r.telemetryState)]}${r.telemetrySource && r.telemetrySource !== 'None' ? ` · ${r.telemetrySource}` : ''}`}>
                        <span>
                          <Chip size="small" variant="outlined"
                            color={towerStateColors[towerStateOf(r.telemetryState)]}
                            label={`آخرُ قراءةٍ ${readingAgeText(r.telemetryAgeMinutes)}`} />
                        </span>
                      </Tooltip>
                    )}
                    {r.routerCount > 0 && !r.telemetryEverRead && r.status !== 'Disabled' && (
                      <Chip size="small" color="info" label="لم يقيسها العاملُ بعدُ" />
                    )}
                  </Box>

                  <Box display="flex" justifyContent="space-between">
                    <Button size="small" startIcon={<ReportIcon />} onClick={() => setReportFor(t.id)}>تقرير 360</Button>
                    <Box>
                      {canDesignate && (
                        <Tooltip title="من يُنبَّه عند خلله">
                          <span><IconButton size="small" onClick={() => setAlertFor({ id: t.id, name: t.name })}><BellIcon fontSize="small" /></IconButton></span>
                        </Tooltip>
                      )}
                      <Tooltip title="تعديل"><span><IconButton size="small" onClick={() => openEdit(t)}><EditIcon fontSize="small" /></IconButton></span></Tooltip>
                      <Tooltip title="حذف"><span><IconButton size="small" color="error" onClick={() => remove(t.id)}><DeleteIcon fontSize="small" /></IconButton></span></Tooltip>
                    </Box>
                  </Box>
                </Paper>
              </Grid>
            );
          })}
        </Grid>
      )}

      <Dialog open={!!editing} onClose={() => setEditing(null)} maxWidth="sm" fullWidth>
        <DialogTitle>{editing?.id ? 'تعديل البرج' : 'برج جديد'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12}>
              <TextField fullWidth required label="اسم البرج" value={form.name}
                onChange={(e) => setForm({ ...form, name: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth label="رمز مختصر" value={form.code}
                helperText="مثل TW-MZ — يجب أن يكون فريداً"
                onChange={(e) => setForm({ ...form, code: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth label="المنطقة" value={form.region}
                onChange={(e) => setForm({ ...form, region: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="الموقع" value={form.location}
                helperText="شارع أو معلم قريب"
                onChange={(e) => setForm({ ...form, location: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth label="خط العرض" value={form.latitude}
                onChange={(e) => setForm({ ...form, latitude: e.target.value })} />
            </Grid>
            <Grid item xs={6}>
              <TextField fullWidth label="خط الطول" value={form.longitude}
                onChange={(e) => setForm({ ...form, longitude: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth multiline minRows={2} label="ملاحظات" value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </Grid>
            {editing?.id ? (
              <Grid item xs={12}>
                <TextField select fullWidth label="الحالة في الجرد" value={form.isActive ? 'active' : 'disabled'}
                  onChange={(e) => setForm({ ...form, isActive: e.target.value === 'active' })}>
                  <MenuItem value="active">عامل</MenuItem>
                  <MenuItem value="disabled">معطّل</MenuItem>
                </TextField>
              </Grid>
            ) : (
              <Grid item xs={12}>
                <Typography variant="caption" color="text.secondary">الأبراج الجديدة تُنشأ عاملة تلقائياً</Typography>
              </Grid>
            )}
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setEditing(null)}>إلغاء</Button>
          <Button variant="contained" disabled={saving} onClick={save}>
            {saving ? 'جارٍ الحفظ…' : 'حفظ'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={reportFor != null} onClose={() => setReportFor(null)} maxWidth="lg" fullWidth scroll="body">
        {reportFor != null && <TowerReport id={reportFor} onChanged={load} />}
      </Dialog>

      {alertFor && (
        <AlertTargetsDialog siteId={alertFor.id} siteName={alertFor.name}
          onClose={() => setAlertFor(null)} onSaved={setSuccess} />
      )}
    </Box>
  );
}
