import { Box, Chip, Divider, Grid, Table, TableBody, TableCell, TableHead, TableRow, Typography, useTheme } from '@mui/material';
import { alpha } from '@mui/material/styles';
import { STATUS_COLORS } from '../theme/charts';
import { clock, humanBytes, humanDuration } from '../services/radioMeta';

type Props = {
  detail: any;
  statusLabel?: Record<string, string>;
  lifecycleLabel?: Record<string, string>;
  roleLabel?: (role?: string | null) => string;
};

/** حيٌّ أم بقِيَتْ من جولةٍ ساقطة: الرقمُ نفسُهُ معنىً آخرَ حين يتقدّمُ عليه عمرُهُ. */
const LiveChip = ({ live, note }: { live: boolean; note?: string }) => (
  <Chip size="small" variant="outlined" label={live ? 'حيّ' : (note || 'بقية قراءة سابقة')}
    sx={{ borderColor: alpha(live ? STATUS_COLORS.online : STATUS_COLORS.stale, 0.6), color: live ? STATUS_COLORS.online : 'text.secondary' }} />
);

const Section = ({ title, hint, live, children }: { title: string; hint?: string; live?: boolean; children: React.ReactNode }) => (
  <Box sx={{ mb: 2 }}>
    <Box display="flex" alignItems="center" gap={1} flexWrap="wrap" mb={0.5}>
      <Typography variant="subtitle2">{title}</Typography>
      {live !== undefined && <LiveChip live={live} />}
      {hint && <Typography variant="caption" color="text.secondary">{hint}</Typography>}
    </Box>
    <Divider sx={{ mb: 1 }} />
    {children}
  </Box>
);

const dash = (v: any) => (v === '' || v == null ? '—' : String(v));
const withUnit = (v: any, unit: string, dashText = '—') => (v == null || v === '' ? dashText : `${v} ${unit}`);

const Field = ({ label, value, strong }: { label: string; value: any; strong?: boolean }) => (
  <Grid item xs={6} md={4}>
    <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
    <Typography variant="body2" sx={strong ? { fontWeight: 600 } : undefined} dir="auto">{dash(value)}</Typography>
  </Grid>
);

export default function RadioDeviceProfile({ detail, statusLabel = {}, lifecycleLabel = {}, roleLabel }: Props) {
  const theme = useTheme();
  const d = detail?.device || {};
  const live = !d.isStale && !!d.configReadAt;
  const teleLive = !d.isTelemetryStale && !!d.telemetryReadAt;
  const links: any[] = detail?.ptpLinks || [];
  // مُفعَّلةٌ في الإعداد، عاملةٌ على الهواء: الجوابانِ مختلفان، وأحدُهما يُطمئنُ باطلاً.
  const running = d.radioRunning == null ? null : (d.radioRunning ? 'عاملة' : 'راقدة');
  const stalled = d.radioEnabled === true && d.radioRunning === false;

  return (
    <Box>
      <Section title="الهوية">
        <Grid container spacing={1.5}>
          <Field label="الاسم" value={d.name} strong />
          <Field label="الدور" value={roleLabel ? roleLabel(d.role) : d.role} />
          <Field label="النوع" value={d.kind === 'Unknown' ? 'نوع غير محدّد' : d.kind} />
          <Field label="الشركة" value={d.vendor} />
          <Field label="الموديل" value={d.model} />
          <Field label="الرقم التسلسلي" value={d.serialNumber} />
          <Field label="MAC" value={d.macAddress} />
          <Field label="عنوان الإدارة" value={`${d.managementIp || '—'}:${d.port ?? '—'} · ${d.useTls ? 'https' : 'http'}`} />
          <Field label="اسم المستخدم" value={d.username} />
          <Field label="كلمة المرور" value={d.hasPassword ? 'محفوظة مشفّرة' : 'غير محفوظة'} />
          <Field label="اسم الراديو على العلبة" value={d.radioName} />
          <Field label="المشغّل المستخدم" value={d.driver} />
          <Field label="البرج" value={d.towerSiteName} />
          <Field label="المشترك" value={d.clientName} />
          <Field label="قالب الإعداد" value={d.templateName} />
          <Field label="حالة الاعتماد" value={lifecycleLabel[d.lifecycle] || d.lifecycle} />
          <Field label="مصدر التسجيل" value={d.discoverySource} />
          <Field label="ملاحظات" value={d.notes} />
        </Grid>
      </Section>

      <Section title="اللاسلكي" live={live}
        hint={live ? 'من قراءةِ هذه الساعة' : (d.configReadAt ? `من آخرِ قراءةٍ ${clock(d.configReadAt)}` : 'لم تُقرأ العلبةُ بعد')}>
        <Grid container spacing={1.5}>
          <Field label="التردد" value={withUnit(d.frequencyMHz, 'MHz')} />
          <Field label="النطاق" value={d.band} />
          <Field label="عرض القناة" value={withUnit(d.channelWidthMHz, 'MHz')} />
          <Field label="قدرة الإرسال" value={withUnit(d.txPowerDbm, 'dBm')} />
          <Field label="الوضع" value={d.mode} />
          <Field label="الاستقطاب" value={d.polarity} />
          <Field label="فاصل الحماية" value={d.guardInterval} />
          <Field label="SSID" value={d.ssid} />
          <Field label="المُردِّد مفعّل" value={d.radioEnabled == null ? 'لم تُجِب العلبة' : (d.radioEnabled ? 'نعم' : 'لا')} />
          <Field label="واجهة الراديو عاملة" value={running ?? 'لم تُجِب العلبة'} />
          <Field label="بلد التنظيم" value={d.country} />
          <Field label="لهجة المشغّل" value={d.dialect} />
        </Grid>
        {stalled && (
          <Typography variant="caption" color="warning.main" display="block" sx={{ mt: 0.5 }}>
            المُردِّدُ مُفعَّلٌ في الإعدادِ والواجهةُ راقدةٌ على الهواء: العلبةُ حيّةٌ وطرفُ الوصلةِ ساقط، فلا يطمئنَّ إليها رقمُ التوفّر.
          </Typography>
        )}
        {d.band && (
          <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
            النطاقُ باسمِ العلبةِ إن أسمعتْهُ، وإلا استنتاجٌ من الترددِ وفقَ مخصّصاتِ الاتحادِ الدوليِّ للاتصالات.
          </Typography>
        )}
        {(d.country || d.dialect || running) && (
          <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
            وبلدُ التنظيمِ واللهجةُ والنطاقُ وحالةُ الواجهةِ آخرُ ما أجابَت به العلبة: تسكتُ في جولةٍ فلا تُمحى، وتُجِبْ فيُستبدَل.
          </Typography>
        )}
      </Section>

      <Section title="الأداء" live={teleLive} hint={d.telemetryReadAt ? `آخر قياس ${clock(d.telemetryReadAt)}` : 'لا قياس محفوظ'}>
        <Grid container spacing={1.5}>
          <Field label="الإشارة" value={withUnit(d.signalDbm, 'dBm')} />
          <Field label="الضوضاء" value={withUnit(d.noiseDbm, 'dBm')} />
          <Field label="نسبة الإشارة إلى الضوضاء" value={withUnit(d.snrDb, 'dB')} />
          <Field label="سرعة الإرسال" value={withUnit(d.txMbps, 'Mbps')} />
          <Field label="سرعة الاستقبال" value={withUnit(d.rxMbps, 'Mbps')} />
          <Field label="الأجهزة المتصلة" value={d.connectedClients == null ? '—' : `${d.connectedClients} جهاز`} />
          <Field label="حمل المعالج" value={withUnit(d.cpuLoadPercent, '%')} />
          <Field label="الذاكرة المستعملة" value={withUnit(d.memoryUsedPercent, '%')} />
          <Field label="مدة التشغيل" value={d.uptimeSeconds == null ? '—' : humanDuration(d.uptimeSeconds)} />
          <Field label="المرور الداخل" value={humanBytes(d.trafficInBytes)} />
          <Field label="المرور الخارج" value={humanBytes(d.trafficOutBytes)} />
          <Field label="آخر خطأ" value={d.lastError} />
        </Grid>
      </Section>

      <Section title="الموثوقية">
        <Grid container spacing={1.5}>
          <Field label="الحالة" value={statusLabel[d.status] ?? d.status} strong />
          <Field label="آخر قراءة للإعداد" value={clock(d.configReadAt)} />
          <Field label="آخر صعود" value={clock(d.lastUpAt)} />
          <Field label="آخر هبوط" value={clock(d.lastDownAt)} />
          <Field label="التوفر خلال ثلاثين يوماً" value={d.availability30d == null ? '—' : `${d.availability30d}%`} />
          <Field label="عدد الانقطاعات خلال ثلاثين يوماً" value={d.outages30d == null ? '—' : String(d.outages30d)} />
          {d.isUnreachableConfig && (
            <Grid item xs={12}>
              <Chip size="small" color="error" variant="outlined" label="بلا عنوان إدارة: الجهاز لا يُقرأ ولا يُكتب" />
            </Grid>
          )}
        </Grid>
      </Section>

      <Section title="البرنامج">
        <Grid container spacing={1.5}>
          <Field label="النسخة المقروءة" value={d.firmware} strong />
          <Field label="مرجع الأسطول" value={d.firmwareBaseline} />
          <Field label="آخر رؤية للنسخة" value={clock(d.firmwareSeenAt)} />
          <Field label="تغيّرت في" value={clock(d.firmwareChangedAt)} />
          <Grid item xs={12}>
            {d.firmwareDrift ? (
              <Chip size="small" color="warning" label="النسخة خارج المرجع الموصوف" />
            ) : d.firmwareBaseline && d.firmware ? (
              <Chip size="small" variant="outlined" label="مطابقة لمرجع الأسطول"
                sx={{ borderColor: alpha(theme.palette.success.main, 0.5), color: theme.palette.success.main }} />
            ) : (
              <Typography variant="caption" color="text.secondary">لا مرجع موصوف لهذه العلبة</Typography>
            )}
          </Grid>
        </Grid>
      </Section>

      <Section title="العلاقات">
        <Typography variant="body2" sx={{ mb: 0.5 }}>
          <strong>المرسِل المرتبط:</strong>{' '}
          {detail?.parent ? `${detail.parent.name} (${detail.parent.managementIp || '—'})` : 'غير محدّد'}
        </Typography>
        <Typography variant="body2" sx={{ mb: 1 }}>
          <strong>التابعة:</strong>{' '}
          {(detail?.children || []).length === 0
            ? 'لا شيء'
            : (detail.children || []).map((c: any) => `${c.name} (${c.managementIp || '—'})`).join('، ')}
        </Typography>

        <Typography variant="body2" gutterBottom><strong>وصلات PTP المرتبطة:</strong></Typography>
        {links.length === 0 ? (
          <Typography variant="body2" color="text.secondary">لا وصلات مرتبطة بهذا الجهاز</Typography>
        ) : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>الوصلة</TableCell>
                <TableCell>الطرف الآخر</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>التردد / النطاق</TableCell>
                <TableCell>السعة</TableCell>
                <TableCell>إرسال / استقبال</TableCell>
                <TableCell>الإشغال</TableCell>
                <TableCell>الإشارة</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {links.map((l: any) => (
                <TableRow key={`${l.linkId}-${l.side}`}>
                  <TableCell>
                    {l.name}
                    {l.isBackup && <Chip size="small" variant="outlined" label="احتياطية" sx={{ ml: 0.5 }} />}
                    {l.isExternal && <Chip size="small" color="warning" variant="outlined" label="برج الغير" sx={{ ml: 0.5 }} />}
                  </TableCell>
                  <TableCell>{l.peerDeviceName || (l.peerTowerName || '—')}</TableCell>
                  <TableCell>
                    {statusLabel[l.status] ?? l.status ?? '—'}
                    {(!l.fromLinked || !l.toLinked) && (
                      <Chip size="small" color="warning" variant="outlined" label="طرف غير مرتبط" sx={{ ml: 0.5 }} />
                    )}
                    {l.hasTelemetry && l.isStale && (
                      <Chip size="small" variant="outlined" label="بقية قياس" sx={{ ml: 0.5 }} />
                    )}
                  </TableCell>
                  <TableCell dir="auto">{`${l.frequency || '—'}${l.band ? ` · ${l.band}` : ''}`}</TableCell>
                  <TableCell dir="auto">{l.capacityMbps == null ? '—' : `${l.capacityMbps} Mbps`}</TableCell>
                  <TableCell dir="auto">
                    {l.txMbps == null && l.rxMbps == null ? '—' : `${l.txMbps ?? '—'} / ${l.rxMbps ?? '—'} Mbps`}
                  </TableCell>
                  <TableCell dir="auto">{l.utilizationPercent == null ? '—' : `${l.utilizationPercent}%`}</TableCell>
                  <TableCell dir="auto">{l.signalDbm == null ? '—' : `${l.signalDbm} dBm`}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
          أرقام الوصلة مشتقّة من بطاقتي طرفَيها بعد آخر قراءة؛ الفراغ يعني أن أحداً لم يسأل بعد.
        </Typography>
      </Section>
    </Box>
  );
}
