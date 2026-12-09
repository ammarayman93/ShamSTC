import { useCallback, useEffect, useMemo, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Divider, Drawer, Grid, IconButton,
    InputAdornment, MenuItem, Paper, Stack, Table, TableBody, TableCell, TableContainer,
    TableHead, TablePagination, TableRow, TextField, Tooltip, Typography, useTheme, alpha,
} from '@mui/material';
import {
    Close as CloseIcon, Refresh as RefreshIcon, Search as SearchIcon,
    Security as SecurityIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useDebouncedValue } from '../services/debounce';
import { localDay, localDayOffset } from '../services/localDate';
import { noteRead, noteUnread } from '../services/readState';

interface AuditRow {
    id: number;
    date?: string;
    action?: string;
    entity?: string;
    entityId?: number;
    username?: string;
    userId?: number | null;
    role?: string;
    ipAddress?: string;
    endpoint?: string;
    method?: string;
    outcome?: string;
    details?: string;
}

interface SecuritySummary {
    windowHours: number;
    byOutcome: { outcome?: string; count: number }[];
    topTargets: { target?: string; attempts: number }[];
    topIps: { ip?: string; attempts: number }[];
    recentEvents: AuditRow[];
}

const OUTCOMES = ['Success', 'Failed', 'Denied', 'Info'];

const outcomeColor = (o?: string): 'success' | 'error' | 'warning' | 'default' => {
    if (o === 'Success') return 'success';
    if (o === 'Failed') return 'error';
    if (o === 'Denied') return 'warning';
    return 'default';
};

const outcomeLabel = (o?: string) =>
    o === 'Success' ? 'نجاح' : o === 'Failed' ? 'فشل' : o === 'Denied' ? 'مرفوض' : o || '—';

const fmtDateTime = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'medium' });
};


export default function AuditTrail() {
    const theme = useTheme();

    const [rows, setRows] = useState<AuditRow[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(50);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');

    const [actions, setActions] = useState<string[]>([]);
    const [entities, setEntities] = useState<string[]>([]);

    const [from, setFrom] = useState(() => localDayOffset(-7));
    const [to, setTo] = useState(() => localDay());
    const [username, setUsername] = useState('');
    const [action, setAction] = useState('');
    const [entity, setEntity] = useState('');
    const [outcome, setOutcome] = useState('');
    const [q, setQ] = useState('');
    // حرفٌ واحدٌ في سجلٍّ يعدُّ الملايينَ لا يُسألُ عنهُ الخادمُ كلَّ مرة.
    const settledQ = useDebouncedValue(q);

    const [security, setSecurity] = useState<SecuritySummary | null>(null);
    const [securityLoading, setSecurityLoading] = useState(false);
    const [selected, setSelected] = useState<AuditRow | null>(null);

    const params = useMemo(() => ({
        from: from || undefined,
        to: to || undefined,
        username: username || undefined,
        action: action || undefined,
        entity: entity || undefined,
        outcome: outcome || undefined,
        q: settledQ || undefined,
    }), [from, to, username, action, entity, outcome, settledQ]);

    const load = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/audit', {
                params: { ...params, page: page + 1, pageSize: rowsPerPage },
            });
            const data = res?.data?.data ?? {};
            setRows(data.items ?? []);
            setTotal(data.total ?? 0);
            setActions(data.actions ?? []);
            setEntities(data.entities ?? []);
        } catch (e: any) {
            setError(e?.response?.status === 403
                ? 'لا صلاحية لعرض سجل التدقيق (audit.view)'
                : e?.response?.data?.message || 'فشل تحميل سجل التدقيق');
        } finally {
            setLoading(false);
        }
    }, [params, page, rowsPerPage]);

    const loadSecurity = useCallback(async () => {
        setSecurityLoading(true);
        try {
            const res = await api.get('/audit/security', { params: { hours: 24 } });
            setSecurity(res?.data?.data ?? null);
            noteRead('أحداث الأمان');
        } catch (err) {
            // «لا اختراقاتَ في ٢٤ ساعةً» حكمٌ أمنيٌّ: لا يُقالُ إنَّ الرحلةَ لم تصلْ.
            noteUnread('أحداث الأمان', err);
            setSecurity(null);
        } finally {
            setSecurityLoading(false);
        }
    }, []);

    useEffect(() => { load(); }, [load]);
    useEffect(() => { loadSecurity(); }, [loadSecurity]);

    // الفلاتر تغيّر النتيجة كلها: نعود للصفحة الأولى بدلاً من صفحة فارغة
    useEffect(() => { setPage(0); }, [params]);

    const failedCount = (security?.byOutcome ?? [])
        .filter((b) => b.outcome === 'Failed' || b.outcome === 'Denied')
        .reduce((sum, b) => sum + (b.count || 0), 0);

    const reset = () => {
        setFrom(localDayOffset(-7));
        setTo(localDay());
        setUsername(''); setAction(''); setEntity(''); setOutcome(''); setQ('');
    };

    const chipSx = (tone: 'ok' | 'bad') => ({
        bgcolor: alpha(theme.palette[tone === 'ok' ? 'success' : 'error'].main, 0.1),
        color: theme.palette[tone === 'ok' ? 'success' : 'error'].main,
        fontWeight: 700,
    });

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>سجل التدقيق</Typography>
                <Chip size="small" label={`${total.toLocaleString('ar-SY')} حدث`} />
                <Tooltip title="محاولات الفشل والرفض خلال آخر 24 ساعة">
                    <Chip
                        size="small"
                        icon={<SecurityIcon />}
                        label={`آخر 24 ساعة: ${failedCount} محاولة فاشلة`}
                        sx={chipSx(failedCount > 0 ? 'bad' : 'ok')}
                    />
                </Tooltip>
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<RefreshIcon />} onClick={load} disabled={loading}>تحديث</Button>
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            {/* ===== الملخّص الأمني ===== */}
            <Grid container spacing={2} sx={{ mb: 2 }}>
                <Grid item xs={12} md={4}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>
                            حسب النتيجة (24 ساعة)
                        </Typography>
                        {securityLoading ? (
                            <CircularProgress size={18} />
                        ) : (security?.byOutcome ?? []).length === 0 ? (
                            <Typography variant="caption" color="text.secondary">لا أحداث بعد</Typography>
                        ) : (
                            <Stack direction="row" spacing={0.75} flexWrap="wrap" useFlexGap>
                                {(security?.byOutcome ?? []).map((b) => (
                                    <Chip
                                        key={b.outcome || 'none'}
                                        size="small"
                                        color={outcomeColor(b.outcome)}
                                        variant="outlined"
                                        label={`${outcomeLabel(b.outcome)}: ${b.count}`}
                                    />
                                ))}
                            </Stack>
                        )}
                    </Paper>
                </Grid>
                <Grid item xs={12} md={4}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>
                            أكثر العناوين محاولة فاشلة
                        </Typography>
                        {(security?.topIps ?? []).slice(0, 5).map((t) => (
                            <Stack key={t.ip || '-'} direction="row" justifyContent="space-between" sx={{ py: 0.25 }}>
                                <Typography variant="body2" sx={{ direction: 'ltr' }}>{t.ip || 'غير معروف'}</Typography>
                                <Chip size="small" label={t.attempts} color="error" variant="outlined" />
                            </Stack>
                        ))}
                        {(security?.topIps ?? []).length === 0 && (
                            <Typography variant="caption" color="text.secondary">لا محاولات فاشلة — جيد</Typography>
                        )}
                    </Paper>
                </Grid>
                <Grid item xs={12} md={4}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>
                            أكثر الحسابات استهدافاً
                        </Typography>
                        {(security?.topTargets ?? []).slice(0, 5).map((t) => (
                            <Stack key={t.target || '-'} direction="row" justifyContent="space-between" sx={{ py: 0.25 }}>
                                <Typography variant="body2" sx={{ direction: 'ltr' }}>{t.target || 'غير معروف'}</Typography>
                                <Chip size="small" label={t.attempts} color="warning" variant="outlined" />
                            </Stack>
                        ))}
                        {(security?.topTargets ?? []).length === 0 && (
                            <Typography variant="caption" color="text.secondary">لا استهدافاً بعد</Typography>
                        )}
                    </Paper>
                </Grid>
            </Grid>

            {/* ===== الفلاتر ===== */}
            <Paper variant="outlined" sx={{ p: 1.5, mb: 2 }}>
                <Grid container spacing={1.5} alignItems="center">
                    <Grid item xs={6} md={2}>
                        <TextField
                            label="من تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }}
                            value={from} onChange={(e) => setFrom(e.target.value)}
                        />
                    </Grid>
                    <Grid item xs={6} md={2}>
                        <TextField
                            label="إلى تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }}
                            value={to} onChange={(e) => setTo(e.target.value)}
                        />
                    </Grid>
                    <Grid item xs={6} md={2}>
                        <TextField
                            label="المستخدم" size="small" fullWidth value={username}
                            onChange={(e) => setUsername(e.target.value)} placeholder="ammar"
                        />
                    </Grid>
                    <Grid item xs={6} md={2}>
                        <TextField
                            select size="small" fullWidth label="العملية" value={action}
                            onChange={(e) => setAction(e.target.value)}
                        >
                            <MenuItem value="">كل العمليات</MenuItem>
                            {actions.map((a) => <MenuItem key={a} value={a}>{a}</MenuItem>)}
                        </TextField>
                    </Grid>
                    <Grid item xs={6} md={2}>
                        <TextField
                            select size="small" fullWidth label="الكيان" value={entity}
                            onChange={(e) => setEntity(e.target.value)}
                        >
                            <MenuItem value="">كل الكيانات</MenuItem>
                            {entities.map((en) => <MenuItem key={en} value={en}>{en}</MenuItem>)}
                        </TextField>
                    </Grid>
                    <Grid item xs={6} md={2}>
                        <TextField
                            select size="small" fullWidth label="النتيجة" value={outcome}
                            onChange={(e) => setOutcome(e.target.value)}
                        >
                            <MenuItem value="">كل النتائج</MenuItem>
                            {OUTCOMES.map((o) => (
                                <MenuItem key={o} value={o}>{outcomeLabel(o)}</MenuItem>
                            ))}
                        </TextField>
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <TextField
                            size="small" fullWidth value={q} onChange={(e) => setQ(e.target.value)}
                            placeholder="بحث في التفاصيل والمسار وعنوان IP…"
                            InputProps={{ startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment> }}
                        />
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <Stack direction="row" spacing={1} justifyContent="flex-end">
                            <Button size="small" onClick={reset}>إعادة ضبط</Button>
                            <Button size="small" variant="outlined" startIcon={<RefreshIcon />} onClick={loadSecurity}>
                                الملخّص الأمني
                            </Button>
                            <Button size="small" variant="contained" onClick={load}>تطبيق</Button>
                        </Stack>
                    </Grid>
                </Grid>
            </Paper>

            {/* ===== الجدول ===== */}
            <TableContainer component={Paper} variant="outlined">
                {loading ? (
                    <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                ) : (
                    <Table size="small" stickyHeader>
                        <TableHead>
                            <TableRow>
                                <TableCell sx={{ width: 150 }}>التاريخ</TableCell>
                                <TableCell sx={{ width: 150 }}>المستخدم</TableCell>
                                <TableCell sx={{ width: 130 }}>العملية</TableCell>
                                <TableCell sx={{ width: 150 }}>الكيان</TableCell>
                                <TableCell sx={{ width: 90 }} align="center">النتيجة</TableCell>
                                <TableCell>المسار</TableCell>
                                <TableCell sx={{ width: 130 }}>IP</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {rows.length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={7} align="center">
                                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                            لا أحداث تطابق الفلاتر
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {rows.map((r) => (
                                <TableRow
                                    key={r.id}
                                    hover
                                    onClick={() => setSelected(r)}
                                    sx={{ cursor: 'pointer' }}
                                >
                                    <TableCell>{fmtDateTime(r.date)}</TableCell>
                                    <TableCell>
                                        <Typography variant="body2" fontWeight={700} sx={{ direction: 'ltr', textAlign: 'right' }}>
                                            {r.username || '—'}
                                        </Typography>
                                        {r.role && (
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {r.role}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Chip size="small" variant="outlined" label={r.action || '—'} />
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="body2">{r.entity || '—'}</Typography>
                                        {r.entityId ? (
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                #{r.entityId}
                                            </Typography>
                                        ) : null}
                                    </TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" color={outcomeColor(r.outcome)} label={outcomeLabel(r.outcome)} />
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="caption" sx={{ direction: 'ltr', display: 'block' }} noWrap>
                                            {r.method ? `${r.method} ` : ''}{r.endpoint || '—'}
                                        </Typography>
                                        {r.details && (
                                            <Typography variant="caption" color="text.secondary" noWrap display="block">
                                                {r.details}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="caption" sx={{ direction: 'ltr' }}>{r.ipAddress || '—'}</Typography>
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
                <TablePagination
                    component="div"
                    count={total}
                    page={page}
                    onPageChange={(_, p) => setPage(p)}
                    rowsPerPage={rowsPerPage}
                    onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value, 10)); setPage(0); }}
                    rowsPerPageOptions={[25, 50, 100, 200]}
                />
            </TableContainer>

            {/* ===== تفاصيل حدث ===== */}
            <Drawer anchor="left" open={!!selected} onClose={() => setSelected(null)}>
                <Box sx={{ width: 420, p: 2, direction: 'rtl' }}>
                    <Stack direction="row" alignItems="center" spacing={1} sx={{ mb: 1.5 }}>
                        <Typography variant="h6" fontWeight={800}>تفاصيل الحدث</Typography>
                        <Box sx={{ flexGrow: 1 }} />
                        <IconButton size="small" onClick={() => setSelected(null)}><CloseIcon /></IconButton>
                    </Stack>
                    {selected && (
                        <>
                            <Field label="التاريخ" value={fmtDateTime(selected.date)} />
                            <Field label="المستخدم" value={selected.username || '—'} ltr />
                            <Field label="الدور" value={selected.role || '—'} />
                            <Field label="معرّف الحساب" value={selected.userId ? String(selected.userId) : '—'} />
                            <Field label="العملية" value={selected.action || '—'} ltr />
                            <Field label="الكيان" value={`${selected.entity || '—'}${selected.entityId ? ` #${selected.entityId}` : ''}`} />
                            <Field label="النتيجة" value={outcomeLabel(selected.outcome)} />
                            <Field label="المسار" value={`${selected.method || ''} ${selected.endpoint || '—'}`} ltr />
                            <Field label="عنوان IP" value={selected.ipAddress || '—'} ltr />
                            <Divider sx={{ my: 1 }} />
                            <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 0.5 }}>التفاصيل</Typography>
                            <Paper variant="outlined" sx={{ p: 1.25, bgcolor: alpha(theme.palette.grey[500], 0.06) }}>
                                <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap', wordBreak: 'break-word' }}>
                                    {selected.details || 'لا تفاصيل مسجّلة'}
                                </Typography>
                            </Paper>
                            <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1.5 }}>
                                السجل للقراءة فقط — لا يحذف من هذه الشاشة.
                            </Typography>
                        </>
                    )}
                </Box>
            </Drawer>
        </Box>
    );
}

function Field({ label, value, ltr }: { label: string; value: string; ltr?: boolean }) {
    return (
        <Box sx={{ mb: 1 }}>
            <Typography variant="caption" color="text.secondary">{label}</Typography>
            <Typography variant="body2" fontWeight={600} sx={ltr ? { direction: 'ltr', textAlign: 'right' } : undefined}>
                {value}
            </Typography>
        </Box>
    );
}
