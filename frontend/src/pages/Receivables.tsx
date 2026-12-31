import { Fragment, useCallback, useEffect, useState } from 'react';
import {
  Alert, Box, Button, Chip, CircularProgress, Divider, Grid, IconButton, Link, MenuItem,
  Paper, Select, Table, TableBody, TableCell, TableHead, TableRow, TextField,
  Toolbar, Typography,
} from '@mui/material';
import { ExpandLess, ExpandMore, Search as SearchIcon } from '@mui/icons-material';
import { Link as RouterLink } from 'react-router-dom';
import api from '../services/api';
import { useDebouncedValue } from '../services/debounce';
import { priced } from '../services/money';

// الذممُ قراءةٌ خالصةٌ: لا زرَّ حفظٍ في هذه الشاشةِ، لأنَّ ما يُبرِئُ سطراً متأخراً
// قبضٌ يُسجَّلُ في موضِعِهِ لا رقمٌ يُعدَّلُ هنا.
const BUCKETS = [
  { value: 'all', label: 'كل السلال' },
  { value: '0', label: 'لم يستحق بعد' },
  { value: '1', label: 'متأخر 1–30 يوماً' },
  { value: '2', label: 'متأخر 31–60 يوماً' },
  { value: '3', label: 'متأخر 61–90 يوماً' },
  { value: '4', label: 'متأخر أكثر من 90 يوماً' },
];

const BASKETS = [
  { key: 'notDue', label: 'لم يستحق', tone: 'text.primary' },
  { key: 'd1To30', label: '1 – 30 يوماً', tone: 'warning.main' },
  { key: 'd31To60', label: '31 – 60 يوماً', tone: 'warning.main' },
  { key: 'd61To90', label: '61 – 90 يوماً', tone: 'error.main' },
  { key: 'over90', label: 'أكثر من 90 يوماً', tone: 'error.main' },
] as const;

const day = (value?: string | null) => (value ? new Date(value).toLocaleDateString('en-GB') : '—');

export default function Receivables() {
  const [aging, setAging] = useState<any>(null);
  const [search, setSearch] = useState('');
  const [bucket, setBucket] = useState('all');
  const [open, setOpen] = useState<number[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const settled = useDebouncedValue(search);

  const load = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const params: Record<string, string> = {};
      if (settled.trim()) params.search = settled.trim();
      if (bucket !== 'all') params.bucket = bucket;
      const r = await api.get('/receivables/aging', { params });
      setAging(r.data?.data ?? r.data);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل الذمم');
      setAging(null);
    } finally {
      setLoading(false);
    }
  }, [settled, bucket]);

  useEffect(() => { load(); }, [load]);

  const toggle = (clientId: number) =>
    setOpen((prev) => (prev.includes(clientId) ? prev.filter((x) => x !== clientId) : [...prev, clientId]));

  const rows: any[] = aging?.rows ?? [];
  const currency = aging?.currency || 'SYP';
  const gaps = (aging?.excluded ?? []) as string[];

  return (
    <Box>
      <Toolbar disableGutters sx={{ gap: 1, flexWrap: 'wrap', mb: 2 }}>
        <Typography variant="h4" fontWeight={700} sx={{ mr: 'auto' }}>
          الذمم والمطالبات
        </Typography>
        <TextField
          size="small"
          placeholder="اسم المشترك أو رقم الفاتورة"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          InputProps={{ startAdornment: <SearchIcon sx={{ mr: 1, color: 'text.secondary' }} /> }}
          sx={{ minWidth: 260 }}
        />
        <Select size="small" value={bucket} onChange={(e) => setBucket(String(e.target.value))}
          SelectDisplayProps={{ 'aria-label': 'سلّة الاستحقاق' }} sx={{ minWidth: 200 }}>
          {BUCKETS.map((b) => <MenuItem key={b.value} value={b.value}>{b.label}</MenuItem>)}
        </Select>
        <Button variant="outlined" onClick={load} disabled={loading}>تحديث</Button>
      </Toolbar>

      {error && <Alert severity="error" sx={{ mb: 2 }}>{error}</Alert>}

      {loading && !aging ? (
        <Box p={6} textAlign="center"><CircularProgress /></Box>
      ) : aging && (
        <>
          <Grid container spacing={2} sx={{ mb: 2 }}>
            <Grid item xs={12} md={2}>
              <Paper sx={{ p: 2, borderRadius: 3, bgcolor: 'primary.main', color: '#fff', height: '100%' }}>
                <Typography fontWeight={700}>إجمالي الذمم</Typography>
                <Typography variant="h5" fontWeight={800} mt={1}>
                  {priced(aging.total, currency)}
                </Typography>
                <Typography variant="caption" sx={{ opacity: 0.85 }}>
                  {aging.clientCount} مشتركاً · {aging.invoiceCount} فاتورة مفتوحة
                </Typography>
              </Paper>
            </Grid>
            {BASKETS.map((b) => (
              <Grid item xs={12} sm={6} md={2} key={b.key}>
                <Paper sx={{ p: 2, borderRadius: 3, height: '100%' }}>
                  <Typography variant="body2" color="text.secondary">{b.label}</Typography>
                  <Typography variant="h6" fontWeight={800} color={b.tone} mt={0.5}>
                    {priced(aging[b.key], currency)}
                  </Typography>
                </Paper>
              </Grid>
            ))}
          </Grid>

          {/* الفجواتُ معلنةٌ لا محسوبةٌ بصمتٍ: من يقرأُ المجموعَ يجبُ أن يعرفَ ما لم يدخلْهُ. */}
          {(aging.coveredButUnmarked > 0 || aging.homelessInvoices > 0 || gaps.length > 0) && (
            <Alert severity="info" sx={{ mb: 2 }}>
              <Box fontWeight={700} mb={0.5}>ما لا يراهُ المجموعُ</Box>
              {aging.coveredButUnmarked > 0 && (
                <Box>
                  {aging.coveredButUnmarked} فاتورةٌ قُبِضَ لها كاملُها ولم تُعلَّمْ مدفوعةً،
                  بقيمة {priced(aging.coveredButUnmarkedAmount, currency)} — لا تُطلَبُ من أحدٍ وهي ليست في الذمم.
                </Box>
              )}
              {aging.homelessInvoices > 0 && (
                <Box>
                  {aging.homelessInvoices} فاتورةٌ بلا بطاقةِ مشتركٍ، بقيمة{' '}
                  {priced(aging.homelessAmount, currency)} — داخلةٌ في الإجماليِ لا خارجَهُ،
                  لكنَّ لا أحدَ تُطلَبُ منهُ، فلا سبيلَ إلى مطالبةٍ ولا رابطٍ إلى بطاقةٍ مُحِيَتْ.
                </Box>
              )}
              {gaps.map((g) => <Box key={g}>غير مشمولٍ: {g}</Box>)}
            </Alert>
          )}

          {aging.truncated && (
            <Alert severity="warning" sx={{ mb: 2 }}>
              القائمةُ مقتطعةٌ عند أعلى {aging.limit} سطرٍ؛ أرقامُ الخلاصةِ لكلِّ الذممِ لا للمعروضِ وحدَهُ.
            </Alert>
          )}

          <Paper sx={{ borderRadius: 3, overflowX: 'auto' }}>
            <Table size="small">
              <TableHead>
                <TableRow>
                  <TableCell />
                  <TableCell>المشترك</TableCell>
                  <TableCell>الهاتف</TableCell>
                  <TableCell align="right">فواتير</TableCell>
                  {BASKETS.map((b) => <TableCell key={b.key} align="right">{b.label}</TableCell>)}
                  <TableCell align="right">الإجمالي</TableCell>
                  <TableCell>أقدم تأخير</TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.length === 0 ? (
                  <TableRow><TableCell colSpan={11} align="center">لا ذممَ في هذا النطاقِ</TableCell></TableRow>
                ) : rows.map((r) => (
                  <Fragment key={r.clientId}>
                    <TableRow>
                      <TableCell padding="checkbox">
                        <IconButton size="small" onClick={() => toggle(r.clientId)}
                          aria-label={open.includes(r.clientId) ? 'إخفاء الفواتير' : 'عرض الفواتير'}>
                          {open.includes(r.clientId) ? <ExpandLess /> : <ExpandMore />}
                        </IconButton>
                      </TableCell>
                      <TableCell>
                        <Box fontWeight={700}>{r.fullName || '—'}</Box>
                        {r.hasClient ? (
                          <Link component={RouterLink} to={`/clients/${r.clientId}/overview`} variant="caption">
                            {r.username || '—'}
                          </Link>
                        ) : (
                          // الرابطُ إلى بطاقةٍ مُحِيَتْ صفحةٌ خطأً لا بطاقةٌ: السطرُ يبقى
                          // في الذممِ لأنَّ الدَّينَ باقٍ، لكنَّ لا موضِعَ يُنقَلُ إليهِ.
                          <Typography variant="caption" display="block" color="text.secondary">
                            بطاقةُ هذا المشتركِ مُحِيَتْ — لا صفحةَ تُفتَحُ
                          </Typography>
                        )}
                      </TableCell>
                      <TableCell>{r.phone || '—'}</TableCell>
                      <TableCell align="right">{r.invoiceCount}</TableCell>
                      <TableCell align="right">{priced(r.notDue, currency)}</TableCell>
                      <TableCell align="right">{priced(r.d1To30, currency)}</TableCell>
                      <TableCell align="right">{priced(r.d31To60, currency)}</TableCell>
                      <TableCell align="right">{priced(r.d61To90, currency)}</TableCell>
                      <TableCell align="right">{priced(r.over90, currency)}</TableCell>
                      <TableCell align="right"><Box fontWeight={800}>{priced(r.total, currency)}</Box></TableCell>
                      <TableCell>
                        {r.oldestDaysOverdue > 0
                          ? <Chip size="small" color="error" label={`${r.oldestDaysOverdue} يوماً`} />
                          : <Chip size="small" label="لم يتأخر" />}
                      </TableCell>
                    </TableRow>
                    {open.includes(r.clientId) && (
                      <TableRow>
                        <TableCell colSpan={11} sx={{ p: 0, bgcolor: 'action.hover' }}>
                          <Divider />
                          <Box p={2}>
                            <Typography variant="subtitle2" gutterBottom>الفواتيرُ المفتوحةُ</Typography>
                            <Table size="small">
                              <TableHead>
                                <TableRow>
                                  <TableCell>الفاتورة</TableCell>
                                  <TableCell>تاريخها</TableCell>
                                  <TableCell>الاستحقاق</TableCell>
                                  <TableCell>الحالة</TableCell>
                                  <TableCell align="right">المطلوب</TableCell>
                                  <TableCell align="right">المقبوض</TableCell>
                                  <TableCell align="right">الباقي</TableCell>
                                  <TableCell align="right">التأخير</TableCell>
                                </TableRow>
                              </TableHead>
                              <TableBody>
                                {(r.invoices as any[]).map((i) => (
                                  <TableRow key={i.invoiceId}>
                                    <TableCell>{i.invoiceNumber}</TableCell>
                                    <TableCell>{day(i.date)}</TableCell>
                                    <TableCell>{day(i.dueDate)}</TableCell>
                                    <TableCell>{i.status}</TableCell>
                                    <TableCell align="right">{priced(i.total, currency)}</TableCell>
                                    <TableCell align="right">{priced(i.paid, currency)}</TableCell>
                                    <TableCell align="right" sx={{ fontWeight: 700 }}>{priced(i.outstanding, currency)}</TableCell>
                                    <TableCell align="right">{i.daysOverdue > 0 ? `${i.daysOverdue} يوماً` : '—'}</TableCell>
                                  </TableRow>
                                ))}
                              </TableBody>
                            </Table>
                          </Box>
                        </TableCell>
                      </TableRow>
                    )}
                  </Fragment>
                ))}
              </TableBody>
            </Table>
          </Paper>
        </>
      )}
    </Box>
  );
}
