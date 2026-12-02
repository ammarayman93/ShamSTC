import { useCallback, useEffect, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
    Divider, FormControlLabel, Grid, IconButton, MenuItem, Paper, Stack, Switch, Tab, Table,
    TableBody, TableCell, TableHead, TablePagination, TableRow, Tabs, TextField, Tooltip,
    Typography,
} from '@mui/material';
import {
    Add as AddIcon, Check as CheckIcon, Close as CloseIcon, Delete as DeleteIcon,
    Edit as EditIcon, Refresh as RefreshIcon, Search as SearchIcon, Visibility as ViewIcon,
    Block as BlockIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import {
    LEAVE_STATUS, LEAVE_STATUS_TONE, LEAVE_TYPES, LEAVE_TYPE, apiError, fmtDateTime, fmtDay,
    fmtNum, isoDate, todayIso,
} from '../services/hrMeta';

interface LeaveRow {
    id: number;
    employeeId: number;
    employeeName: string;
    employeeStatus?: string;
    annualLeaveDays?: number;
    type: string;
    typeLabel: string;
    startDate: string;
    endDate: string;
    calendarDays: number;
    days: number;
    status: string;
    statusLabel: string;
    reason?: string | null;
    decisionNote?: string | null;
    decidedByName?: string | null;
    decidedAt?: string | null;
    createdAt?: string;
}

interface LeaveDetail extends LeaveRow {
    employeeShift?: string | null;
    workDays?: string | null;
    createdByName?: string | null;
    annualUsed?: number | null;
    annualPending?: number | null;
    writtenDays?: { checkDate: string; status: string; source: string; notes?: string | null }[];
}

interface BalanceRow {
    id: number;
    fullName: string;
    jobTitle?: string | null;
    departmentId?: number | null;
    departmentName?: string | null;
    entitled: number;
    used: number;
    pending: number;
    remaining: number;
    sick: number;
    unpaid: number;
    onLeaveToday: boolean;
    requests: number;
    shiftName?: string | null;
}

interface Option { id: number; label: string }

const firstOfMonth = () => isoDate(new Date(new Date().getFullYear(), new Date().getMonth(), 1));
const endOfMonth = () => isoDate(new Date(new Date().getFullYear(), new Date().getMonth() + 1, 0));

const emptyForm = {
    employeeId: '', type: 'Annual', startDate: todayIso(), endDate: todayIso(), reason: '',
};

export default function HrLeaves() {
    const { hasPermission } = useAuth();
    const canManage = hasPermission('hr.leaves.manage');
    const canApprove = hasPermission('hr.leaves.approve');

    const [tab, setTab] = useState(0);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');

    const [rows, setRows] = useState<LeaveRow[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(25);
    const [loading, setLoading] = useState(true);
    const [search, setSearch] = useState('');
    const [statusFilter, setStatusFilter] = useState('');
    const [typeFilter, setTypeFilter] = useState('');
    const [employeeFilter, setEmployeeFilter] = useState('');
    const [from, setFrom] = useState(firstOfMonth());
    const [to, setTo] = useState(endOfMonth());

    const [employees, setEmployees] = useState<Option[]>([]);
    const [departments, setDepartments] = useState<Option[]>([]);
    const [badge, setBadge] = useState({ pending: 0, onLeave: 0 });

    const [balances, setBalances] = useState<BalanceRow[]>([]);
    const [balanceSummary, setBalanceSummary] = useState({ year: new Date().getFullYear(), onLeaveCount: 0, pendingCount: 0 });
    const [balanceYear, setBalanceYear] = useState(new Date().getFullYear());
    const [balanceDept, setBalanceDept] = useState('');
    const [balanceLoading, setBalanceLoading] = useState(false);

    const [formOpen, setFormOpen] = useState(false);
    const [form, setForm] = useState({ ...emptyForm });
    const [saving, setSaving] = useState(false);
    const [detail, setDetail] = useState<LeaveDetail | null>(null);
    const [note, setNote] = useState('');
    const [force, setForce] = useState(false);
    const [confirmDelete, setConfirmDelete] = useState<LeaveRow | null>(null);

    const notify = (msg: string) => { setSuccess(msg); setError(''); };
    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 5000);
        return () => clearTimeout(t);
    }, [success]);

    const load = useCallback(async () => {
        setLoading(true);
        try {
            const res = await api.get('/hr/leaves', {
                params: {
                    search: search || undefined,
                    status: statusFilter || undefined,
                    type: typeFilter || undefined,
                    employeeId: employeeFilter ? Number(employeeFilter) : undefined,
                    from: from || undefined,
                    to: to || undefined,
                    page: page + 1,
                    pageSize: rowsPerPage,
                },
            });
            const data = res?.data?.data ?? {};
            setRows(data.items ?? []);
            setTotal(data.total ?? 0);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الطلبات'));
        } finally {
            setLoading(false);
        }
    }, [search, statusFilter, typeFilter, employeeFilter, from, to, page, rowsPerPage]);

    const loadBadge = useCallback(async () => {
        try {
            const res = await api.get('/hr/leaves/pending-count');
            setBadge(res?.data?.data ?? { pending: 0, onLeave: 0 });
        } catch { /* الجرس تكميلي */ }
    }, []);

    const loadBalances = useCallback(async () => {
        setBalanceLoading(true);
        try {
            const res = await api.get('/hr/leaves/balances', {
                params: { year: balanceYear, departmentId: balanceDept ? Number(balanceDept) : undefined },
            });
            const data = res?.data?.data ?? {};
            setBalances(data.items ?? []);
            setBalanceSummary({
                year: data.year ?? balanceYear,
                onLeaveCount: data.onLeaveCount ?? 0,
                pendingCount: data.pendingCount ?? 0,
            });
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الأرصدة'));
        } finally {
            setBalanceLoading(false);
        }
    }, [balanceYear, balanceDept]);

    useEffect(() => { load(); }, [load]);
    useEffect(() => { loadBadge(); }, [loadBadge]);
    useEffect(() => { if (tab === 1) loadBalances(); }, [tab, loadBalances]);

    useEffect(() => {
        api.get('/hr/employees', { params: { pageSize: 500 } })
            .then((res) => {
                setEmployees((res?.data?.data?.items ?? []).map((e: any) => ({
                    id: e.id, label: e.jobTitle ? `${e.fullName} — ${e.jobTitle}` : e.fullName,
                })));
                noteRead('الموظفون');
            })
            // طلبُ إجازةٍ لموظفٍ «غيرِ موجودٍ» يُرفَضُ ظلماً: الفارغُ هنا قد يكونُ
            // رحلةَ `/hr/employees` الساقطةَ، لا خلوَّ السجلِّ من أسماءٍ.
            .catch((err) => { noteUnread('الموظفون', err); setEmployees([]); });
        api.get('/hr/departments/options')
            .then((res) => {
                setDepartments((res?.data?.data ?? []).map((d: any) => ({ id: d.id, label: d.name })));
                noteRead('الأقسام');
            })
            .catch((err) => { noteUnread('الأقسام', err); setDepartments([]); });
    }, []);

    const refreshAll = () => { load(); loadBadge(); if (tab === 1) loadBalances(); };

    const openCreate = () => {
        setForm({ ...emptyForm, employeeId: employeeFilter || '' });
        setFormOpen(true);
    };

    const submit = async () => {
        if (!form.employeeId) { setError('اختر الموظف'); return; }
        if (form.endDate < form.startDate) { setError('تاريخ النهاية قبل البداية'); return; }
        setSaving(true);
        try {
            const res = await api.post('/hr/leaves', {
                employeeId: Number(form.employeeId),
                type: form.type,
                startDate: form.startDate,
                endDate: form.endDate,
                reason: form.reason.trim() || null,
            });
            notify(res?.data?.message || 'سُجِّل الطلب');
            setFormOpen(false);
            setForm({ ...emptyForm });
            refreshAll();
        } catch (e: any) {
            setError(apiError(e, 'فشل تسجيل الطلب'));
        } finally {
            setSaving(false);
        }
    };

    const openDetail = async (row: LeaveRow) => {
        setNote(row.decisionNote || '');
        setForce(false);
        try {
            const res = await api.get(`/hr/leaves/${row.id}`);
            setDetail(res?.data?.data ?? null);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الطلب'));
        }
    };

    const decide = async (id: number, decision: 'approve' | 'reject' | 'cancel', withForce = false) => {
        try {
            const res = await api.post(`/hr/leaves/${id}/${decision}`, { note: note.trim() || null, force: withForce });
            notify(res?.data?.message || 'تم');
            setDetail(null);
            refreshAll();
        } catch (e: any) {
            setError(apiError(e, 'فشل تنفيذ القرار'));
            if (decision === 'approve' && detail) {
                const res = await api.get(`/hr/leaves/${detail.id}`).catch(() => null);
                setDetail((res as any)?.data?.data ?? detail);
            }
        }
    };

    const remove = async () => {
        if (!confirmDelete) return;
        try {
            await api.delete(`/hr/leaves/${confirmDelete.id}`);
            notify('تم حذف الطلب');
            setConfirmDelete(null);
            refreshAll();
        } catch (e: any) {
            setError(apiError(e, 'تعذّر حذف الطلب'));
        }
    };

    // العجز بأرقام السيرفر لا بتقدير الواجهة: «مستهلك + هذا الطلب > المستحق».
    const annualGap = detail?.type === 'Annual' && Number(detail?.annualLeaveDays ?? 0) > 0
        ? Number(detail?.annualUsed ?? 0) + Number(detail?.days ?? 0) - Number(detail.annualLeaveDays ?? 0)
        : 0;
    const overBudget = annualGap > 0;

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>إجازات الموظفين</Typography>
                    <Typography variant="body2" color="text.secondary">
                        الطلب المعتمد يكتب أيامه في الدوام: السنوية «إجازة» لا تُخصم، وبدون أجر «غياب» يُخصم.
                    </Typography>
                </Box>
                <Box display="flex" gap={1}>
                    <Button variant="outlined" startIcon={<RefreshIcon />} onClick={refreshAll}>تحديث</Button>
                    {canManage && <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>طلب إجازة</Button>}
                </Box>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

            <Grid container spacing={2} sx={{ mb: 2 }}>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800} color={badge.pending ? 'warning.main' : 'text.primary'}>
                            {badge.pending}
                        </Typography>
                        <Typography variant="body2" color="text.secondary">طلبات معلّقة</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800} color="info.main">{badge.onLeave}</Typography>
                        <Typography variant="body2" color="text.secondary">في إجازة اليوم</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800}>{total}</Typography>
                        <Typography variant="body2" color="text.secondary">طلبات بالفلتر الحالي</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800} color={balances.filter((b) => b.remaining < 0).length ? 'error.main' : 'success.main'}>
                            {tab === 1 ? balances.filter((b) => b.remaining < 0).length : '—'}
                        </Typography>
                        <Typography variant="body2" color="text.secondary">رصيد تجاوز صفراً (تبويب الأرصدة)</Typography>
                    </Paper>
                </Grid>
            </Grid>

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label={`الطلبات${badge.pending ? ` (${badge.pending})` : ''}`} />
                <Tab label="أرصدة السنوية" />
            </Tabs>

            {tab === 0 && (
                <Paper sx={{ p: 2, borderRadius: 3 }}>
                    <Stack direction="row" spacing={1} divider={<Divider orientation="vertical" flexItem />}
                        sx={{ mb: 2, flexWrap: 'wrap', gap: 1 }}>
                        <TextField size="small" label="بحث بالاسم" value={search} sx={{ minWidth: 190 }}
                            onChange={(e) => { setSearch(e.target.value); setPage(0); }}
                            onKeyDown={(e) => { if (e.key === 'Enter') load(); }}
                            InputProps={{ endAdornment: <IconButton size="small" onClick={load}><SearchIcon /></IconButton> }} />
                        <TextField size="small" select label="الموظف" value={employeeFilter} sx={{ minWidth: 190 }}
                            onChange={(e) => { setEmployeeFilter(e.target.value); setPage(0); }}>
                            <MenuItem value="">كل الموظفين</MenuItem>
                            {employees.map((e) => <MenuItem key={e.id} value={String(e.id)}>{e.label}</MenuItem>)}
                        </TextField>
                        <TextField size="small" select label="الحالة" value={statusFilter} sx={{ minWidth: 150 }}
                            onChange={(e) => { setStatusFilter(e.target.value); setPage(0); }}>
                            <MenuItem value="">الكل</MenuItem>
                            {Object.entries(LEAVE_STATUS).map(([v, l]) => <MenuItem key={v} value={v}>{l}</MenuItem>)}
                        </TextField>
                        <TextField size="small" select label="النوع" value={typeFilter} sx={{ minWidth: 140 }}
                            onChange={(e) => { setTypeFilter(e.target.value); setPage(0); }}>
                            <MenuItem value="">الكل</MenuItem>
                            {LEAVE_TYPES.map((t) => <MenuItem key={t.value} value={t.value}>{t.label}</MenuItem>)}
                        </TextField>
                        <TextField size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                            value={from} onChange={(e) => { setFrom(e.target.value); setPage(0); }} />
                        <TextField size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                            value={to} onChange={(e) => { setTo(e.target.value); setPage(0); }} />
                        <Button size="small" onClick={() => {
                            setSearch(''); setStatusFilter(''); setTypeFilter(''); setEmployeeFilter('');
                            setFrom(firstOfMonth()); setTo(endOfMonth()); setPage(0);
                        }}>تصفير الفلاتر</Button>
                    </Stack>

                    {loading ? (
                        <Box textAlign="center" p={4}><CircularProgress /></Box>
                    ) : (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>الموظف</TableCell>
                                    <TableCell>النوع</TableCell>
                                    <TableCell>الفترة</TableCell>
                                    <TableCell align="center">أيام عمل</TableCell>
                                    <TableCell align="center">تقويمية</TableCell>
                                    <TableCell align="center">الحالة</TableCell>
                                    <TableCell>القرار</TableCell>
                                    <TableCell align="center">إجراءات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {rows.length === 0 && (
                                    <TableRow>
                                        <TableCell colSpan={8} align="center">
                                            <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                لا طلبات في هذا المدى — غيّر الفلاتر أو سجّل طلباً جديداً
                                            </Typography>
                                        </TableCell>
                                    </TableRow>
                                )}
                                {rows.map((r) => (
                                    <TableRow key={r.id} hover>
                                        <TableCell>
                                            <Typography variant="body2" fontWeight={700}>{r.employeeName}</Typography>
                                            {r.reason && (
                                                <Typography variant="caption" color="text.secondary" display="block">
                                                    {r.reason}
                                                </Typography>
                                            )}
                                        </TableCell>
                                        <TableCell>
                                            <Chip size="small" variant="outlined" label={r.typeLabel || LEAVE_TYPE[r.type] || r.type}
                                                color={r.type === 'Unpaid' ? 'error' : 'default'} />
                                        </TableCell>
                                        <TableCell sx={{ direction: 'ltr', whiteSpace: 'nowrap' }}>
                                            {fmtDay(r.startDate)} ← {fmtDay(r.endDate)}
                                        </TableCell>
                                        <TableCell align="center">{fmtNum(r.days)}</TableCell>
                                        <TableCell align="center">{r.calendarDays}</TableCell>
                                        <TableCell align="center">
                                            <Chip size="small" label={r.statusLabel || LEAVE_STATUS[r.status] || r.status}
                                                color={LEAVE_STATUS_TONE[r.status] || 'default'} />
                                        </TableCell>
                                        <TableCell>
                                            <Typography variant="caption" display="block">{r.decidedByName || '—'}</Typography>
                                            {r.decisionNote && (
                                                <Tooltip title={r.decisionNote}>
                                                    <Typography variant="caption" color="text.secondary" display="block"
                                                        sx={{ maxWidth: 180, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                                                        {r.decisionNote}
                                                    </Typography>
                                                </Tooltip>
                                            )}
                                        </TableCell>
                                        <TableCell align="center" sx={{ whiteSpace: 'nowrap' }}>
                                            <IconButton size="small" title="تفاصيل" onClick={() => openDetail(r)}><ViewIcon /></IconButton>
                                            {canApprove && r.status === 'Pending' && (
                                                <>
                                                    <IconButton size="small" color="success" title="اعتماد"
                                                        onClick={() => { setNote(''); decide(r.id, 'approve'); }}><CheckIcon /></IconButton>
                                                    <IconButton size="small" color="error" title="رفض"
                                                        onClick={() => { setNote(''); decide(r.id, 'reject'); }}><CloseIcon /></IconButton>
                                                </>
                                            )}
                                            {canApprove && r.status === 'Approved' && (
                                                <IconButton size="small" title="تراجع عن الاعتماد"
                                                    onClick={() => { setNote(''); decide(r.id, 'cancel'); }}><BlockIcon /></IconButton>
                                            )}
                                            {canManage && r.status !== 'Approved' && (
                                                <IconButton size="small" title="حذف" color="error"
                                                    onClick={() => setConfirmDelete(r)}><DeleteIcon /></IconButton>
                                            )}
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    )}
                    <TablePagination component="div" count={total} page={page} onPageChange={(_, p) => setPage(p)}
                        rowsPerPage={rowsPerPage} onRowsPerPageChange={(e) => { setRowsPerPage(+e.target.value); setPage(0); }}
                        rowsPerPageOptions={[10, 25, 50, 100]} labelRowsPerPage="صفوف" />
                </Paper>
            )}

            {tab === 1 && (
                <Paper sx={{ p: 2, borderRadius: 3 }}>
                    <Stack direction="row" spacing={1} sx={{ mb: 2, flexWrap: 'wrap', gap: 1 }} alignItems="center">
                        <TextField size="small" type="number" label="السنة" value={balanceYear} sx={{ minWidth: 110 }}
                            inputProps={{ min: 2000, max: 2100, style: { direction: 'ltr' } }}
                            onChange={(e) => setBalanceYear(Number(e.target.value) || new Date().getFullYear())} />
                        <TextField size="small" select label="القسم" value={balanceDept} sx={{ minWidth: 200 }}
                            onChange={(e) => setBalanceDept(e.target.value)}>
                            <MenuItem value="">كل الأقسام</MenuItem>
                            {departments.map((d) => <MenuItem key={d.id} value={String(d.id)}>{d.label}</MenuItem>)}
                        </TextField>
                        <Button size="small" variant="outlined" onClick={loadBalances}>تحديث</Button>
                        <Typography variant="body2" color="text.secondary">
                            {balanceSummary.year}: {balanceSummary.pendingCount} طلب معلّق، {balanceSummary.onLeaveCount} في إجازة اليوم
                        </Typography>
                    </Stack>
                    {balanceLoading ? (
                        <Box textAlign="center" p={4}><CircularProgress /></Box>
                    ) : (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>الموظف</TableCell>
                                    <TableCell>القسم</TableCell>
                                    <TableCell align="center">مستحق</TableCell>
                                    <TableCell align="center">مستهلك</TableCell>
                                    <TableCell align="center">قيد المراجعة</TableCell>
                                    <TableCell align="center">المتبقي</TableCell>
                                    <TableCell align="center">مرضية</TableCell>
                                    <TableCell align="center">بدون أجر</TableCell>
                                    <TableCell align="center">اليوم</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {balances.length === 0 && (
                                    <TableRow>
                                        <TableCell colSpan={9} align="center">
                                            <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                لا موظفين نشطين مطابقين — الرصيد يُقرأ من الطلبات المعتمدة لا من التقويم
                                            </Typography>
                                        </TableCell>
                                    </TableRow>
                                )}
                                {balances.map((b) => (
                                    <TableRow key={b.id} hover>
                                        <TableCell>
                                            <Typography variant="body2" fontWeight={700}>{b.fullName}</Typography>
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {b.jobTitle || '—'}{b.shiftName ? ` · ${b.shiftName}` : ' · بلا وردية'}
                                            </Typography>
                                        </TableCell>
                                        <TableCell>{b.departmentName || '—'}</TableCell>
                                        <TableCell align="center">{b.entitled}</TableCell>
                                        <TableCell align="center">{fmtNum(b.used)}</TableCell>
                                        <TableCell align="center">
                                            {b.pending > 0
                                                ? <Chip size="small" color="warning" label={fmtNum(b.pending)} />
                                                : <Typography variant="body2">—</Typography>}
                                        </TableCell>
                                        <TableCell align="center">
                                            <Chip size="small" label={fmtNum(b.remaining)}
                                                color={b.remaining < 0 ? 'error' : b.remaining === 0 ? 'warning' : 'success'} />
                                        </TableCell>
                                        <TableCell align="center">{b.sick ? fmtNum(b.sick) : '—'}</TableCell>
                                        <TableCell align="center">{b.unpaid ? fmtNum(b.unpaid) : '—'}</TableCell>
                                        <TableCell align="center">
                                            {b.onLeaveToday
                                                ? <Chip size="small" color="info" label="في إجازة" />
                                                : <Typography variant="body2" color="text.secondary">—</Typography>}
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    )}
                </Paper>
            )}

            {/* ===== طلب جديد ===== */}
            <Dialog open={formOpen} onClose={() => setFormOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>طلب إجازة</DialogTitle>
                <DialogContent dividers>
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12}>
                            <TextField fullWidth required size="small" select label="الموظف" value={form.employeeId}
                                onChange={(e) => setForm({ ...form, employeeId: e.target.value })}>
                                {employees.map((e) => <MenuItem key={e.id} value={String(e.id)}>{e.label}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" select label="النوع" value={form.type}
                                onChange={(e) => setForm({ ...form, type: e.target.value })}
                                helperText="«بدون أجر» تُكتب أيامه غياباً فيخصم من الراتب">
                                {LEAVE_TYPES.map((t) => <MenuItem key={t.value} value={t.value}>{t.label}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                                value={form.startDate} onChange={(e) => setForm({ ...form, startDate: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                                value={form.endDate} onChange={(e) => setForm({ ...form, endDate: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" multiline minRows={2} label="السبب" value={form.reason}
                                onChange={(e) => setForm({ ...form, reason: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info">
                                عدد الأيام يُحسب من وردية الموظف: أيام العمل فقط، لا أيام التقويم.
                                الطلب لا يلمس الدوام ولا الراتب حتى يُعتمد.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setFormOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={submit} disabled={saving || !form.employeeId}>
                        {saving ? 'جارٍ الحفظ…' : 'تسجيل الطلب'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== تفاصيل الطلب والقرار ===== */}
            <Dialog open={!!detail} onClose={() => setDetail(null)} maxWidth="sm" fullWidth>
                <DialogTitle>
                    {detail?.employeeName} — {detail?.typeLabel || LEAVE_TYPE[detail?.type || ''] || detail?.type}
                    <Chip size="small" sx={{ mr: 1 }} label={detail?.statusLabel || LEAVE_STATUS[detail?.status || '']}
                        color={LEAVE_STATUS_TONE[detail?.status || ''] || 'default'} />
                </DialogTitle>
                <DialogContent dividers>
                    {detail && (
                        <>
                            <Grid container spacing={1.5}>
                                <Grid item xs={6}><Meta label="الفترة" value={`${fmtDay(detail.startDate)} ← ${fmtDay(detail.endDate)}`} /></Grid>
                                <Grid item xs={6}><Meta label="الوردية" value={detail.employeeShift || 'بلا وردية'} /></Grid>
                                <Grid item xs={6}><Meta label="أيام العمل (المطلوبة)" value={fmtNum(detail.days)} /></Grid>
                                <Grid item xs={6}><Meta label="أيام التقويم" value={String(detail.calendarDays)} /></Grid>
                                <Grid item xs={6}><Meta label="السنوية: مستحق / مستهلك"
                                    value={`${detail.annualLeaveDays ?? '—'} / ${fmtNum(detail.annualUsed ?? 0)}`} /></Grid>
                                <Grid item xs={6}><Meta label="سُجِّل بواسطة" value={detail.createdByName || '—'} /></Grid>
                                <Grid item xs={6}><Meta label="القرار" value={detail.decidedByName || '—'} /></Grid>
                                <Grid item xs={6}><Meta label="تاريخ القرار" value={fmtDateTime(detail.decidedAt)} /></Grid>
                            </Grid>
                            {overBudget && detail.status === 'Pending' && (
                                <Alert severity="warning" sx={{ mt: 1.5 }}>
                                    هذا الطلب يتجاوز الرصيد السنوي بمقدار {fmtNum(annualGap)} يوم.
                                    الاعتماد العادي مرفوض؛ فعّل «رغم الرصيد» إن كان القرار متعمَّداً.
                                </Alert>
                            )}
                            {detail.reason && (
                                <Box sx={{ mt: 1.5 }}>
                                    <Typography variant="caption" color="text.secondary">السبب</Typography>
                                    <Typography variant="body2">{detail.reason}</Typography>
                                </Box>
                            )}
                            {detail.decisionNote && (
                                <Box sx={{ mt: 1 }}>
                                    <Typography variant="caption" color="text.secondary">ملاحظة القرار</Typography>
                                    <Typography variant="body2">{detail.decisionNote}</Typography>
                                </Box>
                            )}

                            <Divider sx={{ my: 2 }} />
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>
                                أيام كُتبت في الدوام ({detail.writtenDays?.length ?? 0})
                            </Typography>
                            {(detail.writtenDays?.length ?? 0) === 0 ? (
                                <Typography variant="body2" color="text.secondary">
                                    لا أيام مكتوبة — الاعتماد وحده ما يكتبها
                                </Typography>
                            ) : (
                                <Table size="small">
                                    <TableBody>
                                        {detail.writtenDays!.map((d) => (
                                            <TableRow key={d.checkDate}>
                                                <TableCell sx={{ direction: 'ltr' }}>{fmtDay(d.checkDate)}</TableCell>
                                                <TableCell>
                                                    <Chip size="small" label={d.status}
                                                        color={d.status === 'Leave' ? 'info' : d.status === 'Absent' ? 'error' : 'default'} />
                                                </TableCell>
                                                <TableCell sx={{ direction: 'ltr' }}>{d.source}</TableCell>
                                                <TableCell>{d.notes || '—'}</TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}

                            {canApprove && detail.status === 'Approved' && (
                                <Alert severity="info" sx={{ mt: 2 }}>
                                    ألغيت؟ التراجع يحذف أيام هذه الإجازة فقط، ولا يمسّ بصمة موظف صحّحها أحد.
                                </Alert>
                            )}
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDetail(null)}>إغلاق</Button>
                    {canApprove && detail?.status === 'Pending' && (
                        <>
                            <TextField size="small" placeholder="ملاحظة القرار (اختياري)" value={note}
                                onChange={(e) => setNote(e.target.value)} sx={{ flex: 1, minWidth: 160 }} />
                            <Button color="error" variant="outlined" onClick={() => decide(detail!.id, 'reject')}>رفض</Button>
                            {detail?.type === 'Annual' && (
                                <Tooltip title="للمواقف المتعمَّدة فقط: اعتماد رغم أن الأيام تتجاوز رصيد الموظف السنوي">
                                    <FormControlLabel
                                        control={<Switch checked={force} onChange={(e) => setForce(e.target.checked)} size="small" />}
                                        label="رغم الرصيد"
                                    />
                                </Tooltip>
                            )}
                            <Button variant="contained" onClick={() => decide(detail!.id, 'approve', force)}>
                                {overBudget && force ? 'اعتماد رغم الرصيد' : 'اعتماد'}
                            </Button>
                        </>
                    )}
                    {canApprove && detail?.status === 'Approved' && (
                        <>
                            <TextField size="small" placeholder="سبب التراجع (اختياري)" value={note}
                                onChange={(e) => setNote(e.target.value)} sx={{ flex: 1, minWidth: 160 }} />
                            <Button variant="outlined" color="warning" onClick={() => decide(detail!.id, 'cancel')}>
                                تراجع عن الاعتماد
                            </Button>
                        </>
                    )}
                    {canManage && detail && detail.status !== 'Approved' && (
                        <Button color="error" startIcon={<DeleteIcon />}
                            onClick={() => { setConfirmDelete(detail); setDetail(null); }}>حذف</Button>
                    )}
                </DialogActions>
            </Dialog>

            <Dialog open={!!confirmDelete} onClose={() => setConfirmDelete(null)}>
                <DialogTitle>حذف طلب الإجازة؟</DialogTitle>
                <DialogContent>
                    <Typography variant="body2">
                        {confirmDelete?.employeeName} — {fmtDay(confirmDelete?.startDate)} ← {fmtDay(confirmDelete?.endDate)}
                        ({fmtNum(confirmDelete?.days)} يوم). الطلب المحذوف يختفي من الأرصدة، ولا يُقبل حذفه إن كان
                        مسير أحد أشهره معتمداً.
                    </Typography>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmDelete(null)}>إلغاء</Button>
                    <Button color="error" variant="contained" onClick={remove}>حذف</Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}

function Meta({ label, value }: { label: string; value?: string | null }) {
    return (
        <>
            <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
            <Typography variant="body2">{value || '—'}</Typography>
        </>
    );
}
