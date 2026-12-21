import { useCallback, useEffect, useState } from 'react';
import {
  Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
  DialogTitle, Grid, IconButton, LinearProgress, MenuItem, Paper, Snackbar, Table, TableBody,
  TableCell, TableHead, TablePagination, TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import {
  Chat as ChatIcon, ContentCopy as CopyIcon, Refresh as RefreshIcon,
  Send as SendIcon, Verified as VerifiedIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { useConfirm } from '../components/Confirm';

interface Row {
  id: number;
  kind: string;
  kindLabel: string;
  clientId?: number | null;
  subscriptionId?: number | null;
  clientName?: string | null;
  phone?: string | null;
  phoneE164?: string | null;
  body: string;
  whatsappLink?: string | null;
  provider: string;
  status: string;
  statusLabel: string;
  attempts: number;
  error?: string | null;
  createdBy?: string | null;
  dedupeKey?: string | null;
  createdAt: string;
  sentAt?: string | null;
}

interface State {
  enabled: boolean;
  welcome: boolean;
  expiry: boolean;
  activation: boolean;
  provider: string;
  expiryDays: number;
  httpConfigured: boolean;
  note?: string | null;
}

interface Preview {
  kind?: string;
  kindLabel?: string;
  clientName?: string;
  phone?: string;
  phoneE164?: string;
  body?: string;
  whatsappLink?: string;
  dedupeKey?: string;
  reason?: string;
}

const STATUS_COLOR: Record<string, 'success' | 'warning' | 'error' | 'default'> = {
  Sent: 'success', Pending: 'warning', Failed: 'error', Skipped: 'default', Expired: 'default',
};

const KIND_LABEL: Record<string, string> = {
  Welcome: 'ترحيب', Expiry: 'تنبيه انتهاء', Expired: 'انتهاء اشتراك',
  Activation: 'إشعار تفعيل', Renewal: 'تجديد', Invoice: 'فاتورة',
};

/**
 * صندوقُ الرسائل الخارجة. لا زرَّ هنا يكتب رسالةً من الصفر: كلُّ سطرٍ ثمرةُ حدثٍ وقع
 * فعلًا — حسابٌ فُتح، أو دورةٌ قاربت على الانتهاء، أو باقةٌ فُعِّلت. القناةُ الافتراضية
 * رابطُ واتساب يُبنى لحظة النقر، فالفصلُ بين «خرجت» و«لم تخرج» يبقى بيد الموظّف لا
 * بوعدٍ من النظام على تسليمٍ لا يعرفه.
 */
export default function Messages() {
  const { isAdmin, hasPermission } = useAuth();
  const ask = useConfirm();
  const canWrite = isAdmin || hasPermission('messaging.manage');

  const [rows, setRows] = useState<Row[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [rowsPerPage, setRowsPerPage] = useState(25);
  const [statusCounts, setStatusCounts] = useState<Record<string, number>>({});
  const [kindCounts, setKindCounts] = useState<Record<string, number>>({});
  const [state, setState] = useState<State | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [busy, setBusy] = useState(0);
  const [filters, setFilters] = useState({ kind: '', status: '', search: '' });
  const [detail, setDetail] = useState<Row | null>(null);
  const [preview, setPreview] = useState<Preview | null>(null);

  useEffect(() => {
    if (!success) return;
    const t = setTimeout(() => setSuccess(''), 4500);
    return () => clearTimeout(t);
  }, [success]);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get('/messaging', {
        params: {
          page: page + 1,
          pageSize: rowsPerPage,
          kind: filters.kind || undefined,
          status: filters.status || undefined,
          search: filters.search || undefined,
        },
      });
      const data = res.data?.data ?? {};
      setRows(Array.isArray(data.items) ? data.items : []);
      setTotal(data.total ?? 0);
      setStatusCounts(data.statusCounts ?? {});
      setKindCounts(data.kindCounts ?? {});
      setState(data.state ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل صندوق الرسائل');
    } finally {
      setLoading(false);
    }
  }, [page, rowsPerPage, filters]);

  useEffect(() => { load(); }, [load]);

  const markSent = async (row: Row) => {
    const ok = await ask(
      `إقرارٌ بأن هذه الرسالة (${row.kindLabel}) خرجت إلى ${row.clientName || 'المشترك'}.`,
      { confirmText: 'نعم، أُرسلت', title: 'تعليم كمرسلة' },
    );
    if (!ok) return;
    setBusy(row.id);
    try {
      const res = await api.post(`/messaging/${row.id}/mark-sent`, { note: null });
      setSuccess(res.data?.message || 'تم التعليم');
      if (res.data?.data) setDetail(res.data.data);
      await load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل التعليم');
    } finally {
      setBusy(0);
    }
  };

  const retry = async (row: Row) => {
    setBusy(row.id);
    try {
      const res = await api.post(`/messaging/${row.id}/retry`);
      setSuccess(res.data?.message || 'أُعيدت المحاولة');
      if (res.data?.data) setDetail(res.data.data);
      await load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشلت إعادة المحاولة');
    } finally {
      setBusy(0);
    }
  };

  const showPreview = async (row: Row) => {
    if (!row.clientId) return;
    setBusy(row.id);
    try {
      const res = await api.get('/messaging/preview', {
        params: { kind: row.kind, clientId: row.clientId },
      });
      setPreview(res.data?.data ?? null);
    } catch (e: any) {
      setError(e.response?.data?.message || 'لم تُبنَ العاينة');
    } finally {
      setBusy(0);
    }
  };

  const copy = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      setSuccess('نُسخ نص الرسالة');
    } catch {
      setError('المتصفح منع النسخ — انسخ النص يدويًا');
    }
  };

  const pending = state && !state.enabled;

  return (
    <Box sx={{ direction: 'rtl', maxWidth: 1500, mx: 'auto' }}>
      <Box display="flex" justifyContent="space-between" alignItems="flex-start" gap={1.5} flexWrap="wrap" mb={2}>
        <Box>
          <Box display="flex" alignItems="center" gap={1}>
            <ChatIcon color="primary" />
            <Typography variant="h4" sx={{ fontWeight: 700 }}>رسائل المشتركين</Typography>
          </Box>
          <Typography variant="body2" color="text.secondary" sx={{ maxWidth: 780 }}>
            ترحيبُ مشتركٍ جديد، وتنبيهٌ قبل الانتهاء، وإشعارٌ عند التفعيل — تُكتب في الصندوق
            عند وقوع الحدث، وتخرج برابط واتساب أو ببوابةٍ إن ضُبطت في البيئة.
          </Typography>
        </Box>
        <Button size="small" startIcon={loading ? <CircularProgress size={16} /> : <RefreshIcon />} onClick={load}>
          تحديث
        </Button>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      <Snackbar open={!!success} autoHideDuration={4500} onClose={() => setSuccess('')}
        message={success} anchorOrigin={{ vertical: 'top', horizontal: 'center' }} />

      {state && (
        <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
          <Chip size="small" color={state.enabled ? 'success' : 'default'} variant="outlined"
            label={state.enabled ? 'الرسائل مفعّلة' : 'الرسائل متوقفة (المفتاح الرئيسي)'} />
          <Chip size="small" variant="outlined" label={`ترحيب: ${state.welcome ? 'نعم' : 'لا'}`} />
          <Chip size="small" variant="outlined" label={`انتهاء: ${state.expiry ? `قبل ${state.expiryDays} أيام` : 'لا'}`} />
          <Chip size="small" variant="outlined" label={`تفعيل: ${state.activation ? 'نعم' : 'لا'}`} />
          <Chip size="small" variant="outlined"
            label={state.provider === 'Http'
              ? (state.httpConfigured ? 'بوابة HTTP جاهزة' : 'بوابة HTTP بلا عنوان — لا يُرسل شيء')
              : 'قناة واتساب (روابط)'} />
        </Box>
      )}
      {pending && (
        <Alert severity="info" sx={{ mb: 2 }}>
          {state?.note || 'المفتاح الرئيسي معطّل من شاشة الإعدادات، فلا أسطر جديدة تُكتب.'}
        </Alert>
      )}
      {!canWrite && (
        <Alert severity="info" sx={{ mb: 2 }}>
          أنت هنا للقراءة: ترى الرسائل وروابطها، والتعليمُ بأنها خرجت والإعادةُ لمن يملك حقّ إدارة الرسائل.
        </Alert>
      )}

      <Paper sx={{ p: 2, borderRadius: 3, mb: 2 }}>
        <Grid container spacing={1.5} alignItems="center">
          <Grid item xs={12} md={3}>
            <TextField fullWidth size="small" label="ابحث باسم المشترك أو الرقم"
              value={filters.search}
              onChange={(e) => { setFilters({ ...filters, search: e.target.value }); setPage(0); }} />
          </Grid>
          <Grid item xs={6} md={2}>
            <TextField fullWidth select size="small" label="النوع"
              value={filters.kind}
              onChange={(e) => { setFilters({ ...filters, kind: e.target.value }); setPage(0); }}>
              <MenuItem value="">كل الأنواع</MenuItem>
              {Object.keys(kindCounts).length ? Object.keys(kindCounts).map((k) => (
                <MenuItem key={k} value={k}>{KIND_LABEL[k] || k} ({kindCounts[k]})</MenuItem>
              )) : (
                <>
                  <MenuItem value="Welcome">ترحيب</MenuItem>
                  <MenuItem value="Expiry">تنبيه انتهاء</MenuItem>
                  <MenuItem value="Expired">انتهاء اشتراك</MenuItem>
                  <MenuItem value="Activation">إشعار تفعيل</MenuItem>
                  <MenuItem value="Renewal">تجديد</MenuItem>
                  <MenuItem value="Invoice">فاتورة</MenuItem>
                </>
              )}
            </TextField>
          </Grid>
          <Grid item xs={6} md={2}>
            <TextField fullWidth select size="small" label="الحالة"
              value={filters.status}
              onChange={(e) => { setFilters({ ...filters, status: e.target.value }); setPage(0); }}>
              <MenuItem value="">الكل</MenuItem>
              <MenuItem value="Pending">بانتظار الإرسال ({statusCounts.Pending || 0})</MenuItem>
              <MenuItem value="Sent">مرسلة ({statusCounts.Sent || 0})</MenuItem>
              <MenuItem value="Failed">فاشلة ({statusCounts.Failed || 0})</MenuItem>
              <MenuItem value="Skipped">بلا رقم ({statusCounts.Skipped || 0})</MenuItem>
              <MenuItem value="Expired">انقضت صلاحيتها ({statusCounts.Expired || 0})</MenuItem>
            </TextField>
          </Grid>
          <Grid item xs={12} md={5}>
            <Button size="small" onClick={() => { setFilters({ kind: '', status: '', search: '' }); setPage(0); }}>
              مسح الفلاتر
            </Button>
          </Grid>
        </Grid>
      </Paper>

      <Paper sx={{ p: 1, borderRadius: 3 }}>
        {loading ? <LinearProgress sx={{ borderRadius: 1 }} /> : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell>النوع</TableCell>
                <TableCell>المشترك</TableCell>
                <TableCell>الهاتف</TableCell>
                <TableCell>النص</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell>التاريخ</TableCell>
                <TableCell width={190}>إجراء</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {rows.length === 0 ? (
                <TableRow><TableCell colSpan={7} align="center" sx={{ py: 4 }}>
                  لا رسائل في هذا النطاق — تُكتب الرسالةُ عند إنشاء حسابٍ أو تفعيلٍ أو اقتراب انتهاء.
                </TableCell></TableRow>
              ) : rows.map((r) => (
                <TableRow key={r.id} hover sx={{ opacity: (r.status === 'Skipped' || r.status === 'Expired') ? 0.6 : 1 }}>
                  <TableCell><Chip size="small" variant="outlined" label={r.kindLabel} /></TableCell>
                  <TableCell>
                    <Box onClick={() => setDetail(r)} sx={{ cursor: 'pointer' }}>{r.clientName || '—'}</Box>
                  </TableCell>
                  <TableCell>{r.phoneE164 || r.phone || '—'}</TableCell>
                  <TableCell sx={{ maxWidth: 320 }}>
                    <Tooltip title={r.body} placement="top-start">
                      <Box sx={{
                        whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis',
                        fontSize: 13, color: 'text.secondary',
                      }}>
                        {r.body}
                      </Box>
                    </Tooltip>
                  </TableCell>
                  <TableCell>
                    <Chip size="small" color={STATUS_COLOR[r.status] || 'default'}
                      label={r.statusLabel}
                      icon={r.status === 'Sent' && busy !== r.id ? <VerifiedIcon /> : undefined} />
                    {r.attempts > 1 && <Typography variant="caption" display="block">{r.attempts} محاولات</Typography>}
                  </TableCell>
                  <TableCell sx={{ whiteSpace: 'nowrap' }}>{new Date(r.createdAt).toLocaleString('ar-EG')}</TableCell>
                  <TableCell>
                    <Box display="flex" gap={0.5} alignItems="center">
                      {r.whatsappLink ? (
                        <Button size="small" variant="outlined" startIcon={<SendIcon />}
                          href={r.whatsappLink} target="_blank" rel="noopener noreferrer">
                          واتساب
                        </Button>
                      ) : (
                        <Tooltip title={r.error || 'لا رابط — لا رقم صالح أو القناة بوابة HTTP'}>
                          <Chip size="small" label="بلا رابط" variant="outlined" />
                        </Tooltip>
                      )}
                      {r.status !== 'Sent' && canWrite && (
                        <IconButton size="small" disabled={busy === r.id} onClick={() => markSent(r)}
                          title="أُرسلت من واتساب">
                          {busy === r.id ? <CircularProgress size={16} /> : <VerifiedIcon fontSize="small" />}
                        </IconButton>
                      )}
                      {r.status === 'Failed' && canWrite && r.provider === 'Http' && (
                        <IconButton size="small" disabled={busy === r.id} onClick={() => retry(r)} title="إعادة المحاولة">
                          <RefreshIcon fontSize="small" />
                        </IconButton>
                      )}
                    </Box>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <TablePagination
          component="div" count={total} page={page} onPageChange={(_, p) => setPage(p)}
          rowsPerPage={rowsPerPage}
          onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value, 10)); setPage(0); }}
          rowsPerPageOptions={[25, 50, 100, 200]}
          labelRowsPerPage="صفوف"
        />
      </Paper>

      <Dialog open={!!detail} onClose={() => { setDetail(null); setPreview(null); }} maxWidth="sm" fullWidth>
        <DialogTitle>{detail?.kindLabel} — {detail?.clientName}</DialogTitle>
        <DialogContent>
          {detail && (
            <Box sx={{ direction: 'rtl' }}>
              <Box display="flex" gap={1} flexWrap="wrap" mb={1.5}>
                <Chip size="small" color={STATUS_COLOR[detail.status] || 'default'} label={detail.statusLabel} />
                <Chip size="small" variant="outlined" label={detail.provider === 'Http' ? 'بوابة HTTP' : 'رابط واتساب'} />
                {detail.subscriptionId && <Chip size="small" variant="outlined" label={`اشتراك #${detail.subscriptionId}`} />}
              </Box>
              <Paper variant="outlined" sx={{ p: 1.5, mb: 1.5, whiteSpace: 'pre-wrap', fontSize: 14 }}>
                {detail.body}
              </Paper>
              <Typography variant="caption" color="text.secondary" display="block">
                كُتبت {new Date(detail.createdAt).toLocaleString('ar-EG')}
                {detail.sentAt ? ` — أُقرّ بإرسالها ${new Date(detail.sentAt).toLocaleString('ar-EG')}` : ''}
                {detail.createdBy ? ` — بواسطة ${detail.createdBy}` : ''}
              </Typography>
              <Typography variant="caption" color="text.secondary" display="block" sx={{ fontFamily: 'monospace' }}>
                مفتَاحُ التمييز: {detail.dedupeKey}
              </Typography>
              {detail.error && (
                <Alert severity={detail.status === 'Sent' ? 'info' : 'warning'} sx={{ mt: 1 }}>{detail.error}</Alert>
              )}
              {preview && (
                <Alert severity="info" sx={{ mt: 1.5 }}
                  action={<Button size="small" color="inherit" onClick={() => setPreview(null)}>إخفاء</Button>}>
                  <strong>{preview.reason || 'هكذا تُركَّب الرسالة.'}</strong>
                  <Box component="div" sx={{ whiteSpace: 'pre-wrap', mt: 0.5 }}>{preview.body}</Box>
                  {preview.dedupeKey && (
                    <Typography component="div" variant="caption" sx={{ fontFamily: 'monospace', mt: 0.5 }}>
                      تحت مفتَاحُ التمييز: {preview.dedupeKey}
                    </Typography>
                  )}
                </Alert>
              )}
            </Box>
          )}
        </DialogContent>
        <DialogActions sx={{ flexWrap: 'wrap', gap: 0.5 }}>
          <Button color="inherit" onClick={() => setDetail(null)}>إغلاق</Button>
          {detail && <Button startIcon={<CopyIcon />} onClick={() => copy(detail.body)}>نسخ النص</Button>}
          {detail?.clientId && (
            <Button startIcon={<ChatIcon />} onClick={() => showPreview(detail)}>عاينة التركيب</Button>
          )}
          {detail?.whatsappLink && (
            <Button variant="outlined" startIcon={<SendIcon />} href={detail.whatsappLink}
              target="_blank" rel="noopener noreferrer">
              فتح في واتساب
            </Button>
          )}
          {detail && detail.status !== 'Sent' && canWrite && (
            <Button variant="contained" startIcon={<VerifiedIcon />} disabled={busy === detail.id}
              onClick={() => markSent(detail)}>
              أُرسلت
            </Button>
          )}
        </DialogActions>
      </Dialog>
    </Box>
  );
}
