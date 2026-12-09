import { useState } from 'react';
import {
  Alert, Box, Button, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
  Table, TableBody, TableCell, TableHead, TableRow, Typography,
} from '@mui/material';
import api from '../services/api';
import { useConfirm } from './Confirm';

interface ConfigurationSection {
  key: string;
  title: string;
  fields: string[];
  rows: Record<string, string>[];
  error?: string;
  truncated: boolean;
}

interface Configuration {
  readAt: string;
  sections: ConfigurationSection[];
}

const labels: Record<string, string> = {
  name: 'الاسم', version: 'الإصدار', 'board-name': 'الموديل', uptime: 'مدة التشغيل',
  'cpu-load': 'المعالج', 'free-memory': 'الذاكرة الحرة', 'total-memory': 'الذاكرة الكلية',
  type: 'النوع', 'mac-address': 'عنوان الجهاز', mtu: 'حجم الحزمة', running: 'يعمل',
  disabled: 'معطّل', interface: 'الواجهة', bridge: 'الجسر', pvid: 'الشبكة الافتراضية الأصلية',
  inactive: 'غير نشط', 'vlan-id': 'رقم الشبكة الافتراضية', address: 'العنوان', network: 'الشبكة',
  dynamic: 'ديناميكي', 'dst-address': 'الوجهة', gateway: 'البوابة', distance: 'الأولوية',
  active: 'نشط', ranges: 'النطاقات', 'next-pool': 'المجمّع التالي', 'local-address': 'العنوان المحلي',
  'remote-address': 'العنوان البعيد', 'rate-limit': 'حد السرعة', 'only-one': 'جلسة واحدة',
  'dns-server': 'خادم الأسماء', 'use-radius': 'استخدام الراديوس', accounting: 'المحاسبة',
  'interim-update': 'دورية المحاسبة', 'service-name': 'اسم الخدمة', 'default-profile': 'البروفايل الافتراضي',
  authentication: 'المصادقة', 'one-session-per-host': 'جلسة واحدة للجهاز', service: 'الخدمة',
  'authentication-port': 'منفذ المصادقة', 'accounting-port': 'منفذ المحاسبة', timeout: 'المهلة',
  accept: 'استقبال الأوامر', port: 'المنفذ', 'radius-accounting': 'محاسبة الراديوس',
  'radius-interim-update': 'دورية محاسبة الراديوس', 'login-by': 'طرق الدخول', 'address-pool': 'مجمّع العناوين',
  'lease-time': 'مدة منح العنوان', servers: 'الخوادم', 'dynamic-servers': 'الخوادم الديناميكية',
  'allow-remote-requests': 'السماح بالطلبات الواردة',
};

export default function TowerRouterActions({ deviceId, name, onChanged }: {
  deviceId: number; name: string; onChanged: (message: string, failed: boolean) => void;
}) {
  const ask = useConfirm();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState<'scan' | 'configuration' | null>(null);
  const [configuration, setConfiguration] = useState<Configuration | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const readConfiguration = async () => {
    setOpen(true);
    setBusy('configuration');
    setError('');
    setConfiguration(null);
    try {
      const response = await api.get(`/mikrotik-devices/${deviceId}/configuration`, { timeout: 60000 });
      setConfiguration(response.data.data);
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّرت قراءة إعدادات السيرفر');
    } finally {
      setBusy(null);
    }
  };

  const scan = async () => {
    if (!await ask('قراءة تجهيزات هذا السيرفر وإضافتها إلى الجرد؟ لا تتغير إعدادات الراوتر، وتبقى تعديلاتك والعناصر المحذوفة محفوظة.')) return;
    setBusy('scan');
    setError('');
    setNotice('');
    try {
      const response = await api.post(`/mikrotik-devices/${deviceId}/scan-tower`, {}, { timeout: 120000 });
      const result = response.data.data;
      if (result?.readFailure) setError(result.readFailure);
      else setNotice(response.data.message || 'اكتملت قراءة الجرد');
      onChanged(result?.readFailure || response.data.message || 'اكتملت قراءة الجرد', !!result?.readFailure);
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّرت قراءة تجهيزات السيرفر');
    } finally {
      setBusy(null);
    }
  };

  return <Box>
    <Box display="flex" gap={1} flexWrap="wrap">
      <Button size="small" disabled={busy !== null} onClick={scan}>قراءة التجهيزات</Button>
      <Button size="small" disabled={busy !== null} onClick={readConfiguration}>إعدادات السيرفر</Button>
      {busy === 'scan' && <CircularProgress size={18} />}
    </Box>
    {!open && error && <Alert severity="error">{error}</Alert>}
    {notice && <Alert severity="info">{notice}</Alert>}
    <Dialog open={open} onClose={() => setOpen(false)} maxWidth="lg" fullWidth>
      <DialogTitle>إعدادات السيرفر — {name}</DialogTitle>
      <DialogContent>
        <Alert severity="info" sx={{ mb: 2 }}>قراءة فقط من السيرفر؛ لا تُعرض كلمات المرور أو السكربتات، ولا تُعدّل إعداداته.</Alert>
        {busy === 'configuration' && <CircularProgress aria-label="قراءة الإعدادات" />}
        {error && <Alert severity="error">{error}</Alert>}
        {configuration && <>
          <Typography variant="caption">وقت القراءة: {new Date(configuration.readAt).toLocaleString('ar-EG')}</Typography>
          {configuration.sections.map(section => <Box key={section.key} sx={{ mt: 2 }}>
            <Typography variant="subtitle1" fontWeight={700}>{section.title}</Typography>
            {section.error ? <Alert severity="warning">{section.error}</Alert>
              : section.rows.length === 0 ? <Typography color="text.secondary">لا سجلات في هذا القسم</Typography>
              : <Box sx={{ overflowX: 'auto' }}><Table size="small">
                <TableHead><TableRow>{section.fields.map(field => <TableCell key={field}>{labels[field] || field}</TableCell>)}</TableRow></TableHead>
                <TableBody>{section.rows.map((row, index) => <TableRow key={index}>
                  {section.fields.map(field => <TableCell key={field} sx={{ whiteSpace: 'nowrap' }}>{row[field] ?? '—'}</TableCell>)}
                </TableRow>)}</TableBody>
              </Table></Box>}
            {section.truncated && <Alert severity="warning">يُعرض أول ٥٠٠ سجل فقط من هذا القسم.</Alert>}
          </Box>)}
        </>}
      </DialogContent>
      <DialogActions>
        <Button disabled={busy !== null} onClick={readConfiguration}>إعادة القراءة</Button>
        <Button onClick={() => setOpen(false)}>إغلاق</Button>
      </DialogActions>
    </Dialog>
  </Box>;
}
