import { useCallback, useEffect, useMemo, useState } from 'react';

import {
    Alert, Box, Button, Checkbox, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
    DialogContentText, DialogTitle, Divider, FormControlLabel, Grid, IconButton, MenuItem, Paper,
    Stack, Switch, Tab, Table, TableBody, TableCell, TableHead, TablePagination, TableRow, Tabs,
    TextField, Tooltip, Typography,
} from '@mui/material';

import {
    Add as AddIcon, Autorenew as RebuildIcon, CloudUpload as ImportIcon, Delete as DeleteIcon,
    Edit as EditIcon, Link as LinkIcon, Refresh as RefreshIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import {
    ATTENDANCE_STATUS, ATTENDANCE_STATUS_ORDER, DAY_SHORT, MONTHS_AR, apiError, attendanceLabel,
    dayKey, fmtDateTime, fmtDay, fmtMinutes, fmtTime, lastMonthBounds, parsePunchText, punchTypeLabel,
    toServerMoment, todayIso,
} from '../services/hrMeta';
import { ConfirmDialog } from './HrEmployees';
import InlineError from '../components/InlineError';

interface EmployeeLite { id: number; fullName: string; shiftName?: string | null; fingerprintPin?: string | null }
interface DeviceLite { id: number; name: string }

interface MatrixCell {
    date: string; status?: string | null; checkIn?: string | null; checkOut?: string | null;
    lateMinutes: number; overtimeMinutes: number; source?: string | null;
    notes?: string | null;
}
interface MatrixRow {
    employeeId: number; fullName: string; jobTitle?: string | null; shiftName?: string | null;
    cells: MatrixCell[];
    totals: { present: number; absent: number; leave: number; lateMinutes: number; overtimeMinutes: number };
}
interface MatrixDay { date: string; dow: string }

interface AttendanceRecord {
    id: number; employeeId: number; employeeName: string; checkDate: string;
    firstCheckIn?: string | null; lastCheckOut?: string | null;
    workedMinutes: number; lateMinutes: number; earlyLeaveMinutes: number;
    overtimeMinutes?: number | null; status: string; source?: string | null; notes?: string | null;
}

interface PunchRow {
    id: number; pin: string; punchTime: string; punchType: string;
    employeeId?: number | null; employeeName?: string | null;
    deviceId?: number | null; deviceName?: string | null; isProcessed: boolean;
}

const DOW_INDEX: Record<string, number> = {
    Sunday: 0, Monday: 1, Tuesday: 2, Wednesday: 3, Thursday: 4, Friday: 5, Saturday: 6,
};

const SOURCE_LABEL: Record<string, string> = {
    Device: 'من الجهاز', Manual: 'تصحيح يدوي', Auto: 'غياب تلقائي', Friday: 'راحة أسبوعية',
};

const emptyDayForm = {
    employeeId: '', date: todayIso(), checkIn: '', checkOut: '', status: '',
    overtimeMinutes: '', notes: '',
};

export default function HrAttendance() {
    const { hasPermission } = useAuth();
    const canManage = hasPermission('hr.attendance.manage');

    const [tab, setTab] = useState(0);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');

    const [employees, setEmployees] = useState<EmployeeLite[]>([]);
    const [devices, setDevices] = useState<DeviceLite[]>([]);

    // ===== المصفوفة =====
    const now = new Date();
    const [year, setYear] = useState(now.getFullYear());
    const [month, setMonth] = useState(now.getMonth() + 1);
    const [days, setDays] = useState<MatrixDay[]>([]);
    const [matrixRows, setMatrixRows] = useState<MatrixRow[]>([]);
    const [matrixLoading, setMatrixLoading] = useState(true);

    // ===== السجلات =====
    const bounds = useMemo(() => lastMonthBounds(), []);
    const [records, setRecords] = useState<AttendanceRecord[]>([]);
    const [recTotal, setRecTotal] = useState(0);
    const [recPage, setRecPage] = useState(0);
    const [recRowsPerPage, setRecRowsPerPage] = useState(50);
    const [recFilter, setRecFilter] = useState({ employeeId: '', from: bounds.from, to: bounds.to, status: '' });
    const [recLoading, setRecLoading] = useState(false);
    const [confirmRecord, setConfirmRecord] = useState<AttendanceRecord | null>(null);

    // ===== يوم واحد =====
    const [dayOpen, setDayOpen] = useState(false);
    const [dayForm, setDayForm] = useState({ ...emptyDayForm });
    const [dayEditing, setDayEditing] = useState<AttendanceRecord | null>(null);
    const [saving, setSaving] = useState(false);

    // ===== إعادة الاحتساب =====
    const [rebuildOpen, setRebuildOpen] = useState(false);
    const [rebuildForm, setRebuildForm] = useState({
        from: bounds.from, to: bounds.to, employeeId: '', markMissingDaysAbsent: false,
    });
    const [rebuilding, setRebuilding] = useState(false);

    // ===== البصمات الخام =====
    const [punches, setPunches] = useState<PunchRow[]>([]);
    const [pTotal, setPTotal] = useState(0);
    const [pPage, setPPage] = useState(0);
    const [pRowsPerPage, setPRowsPerPage] = useState(100);
    const [pLoading, setPLoading] = useState(false);
    const [pFilter, setPFilter] = useState({ deviceId: '', employeeId: '', from: bounds.from, to: bounds.to, unassigned: false });
    const [importOpen, setImportOpen] = useState(false);
    const [importForm, setImportForm] = useState({ deviceId: '', text: '' });
    const [assignFor, setAssignFor] = useState<PunchRow | null>(null);
    const [assignEmployee, setAssignEmployee] = useState('');

    const notify = (msg: string) => { setSuccess(msg); setError(''); };
    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 5000);
        return () => clearTimeout(t);
    }, [success]);

    const loadEmployees = useCallback(async () => {
        try {
            const res = await api.get('/hr/employees', { params: { pageSize: 200, status: 'Active' } });
            setEmployees(res?.data?.data?.items ?? []);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الموظفين'));
        }
    }, []);

    const loadDevices = useCallback(async () => {
        try {
            // قائمة الأجهزة تحتاج hr.devices.view — المحاسب يراها بلا فلتر جهاز
            const res = await api.get('/hr/devices');
            setDevices(res?.data?.data ?? []);
            noteRead('أجهزة البصمة');
        } catch (err) {
            noteUnread('أجهزة البصمة', err);
            setDevices([]);
        }
    }, []);

    const loadMatrix = useCallback(async () => {
        setMatrixLoading(true);
        try {
            const res = await api.get('/hr/attendance/matrix', { params: { year, month } });
            const data = res?.data?.data ?? {};
            setDays(data.days ?? []);
            setMatrixRows(data.rows ?? []);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل مصفوفة الدوام'));
        } finally {
            setMatrixLoading(false);
        }
    }, [year, month]);

    const loadRecords = useCallback(async () => {
        setRecLoading(true);
        try {
            const res = await api.get('/hr/attendance', {
                params: {
                    employeeId: recFilter.employeeId ? Number(recFilter.employeeId) : undefined,
                    from: recFilter.from || undefined,
                    to: recFilter.to || undefined,
                    status: recFilter.status || undefined,
                    page: recPage + 1,
                    pageSize: recRowsPerPage,
                },
            });
            const data = res?.data?.data ?? {};
            setRecords(data.items ?? []);
            setRecTotal(data.total ?? 0);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل سجلات الدوام'));
        } finally {
            setRecLoading(false);
        }
    }, [recFilter, recPage, recRowsPerPage]);

    const loadPunches = useCallback(async () => {
        setPLoading(true);
        try {
            const res = await api.get('/hr/punches', {
                params: {
                    deviceId: pFilter.deviceId ? Number(pFilter.deviceId) : undefined,
                    employeeId: pFilter.employeeId ? Number(pFilter.employeeId) : undefined,
                    from: pFilter.from || undefined,
                    to: pFilter.to || undefined,
                    unassigned: pFilter.unassigned ? true : undefined,
                    page: pPage + 1,
                    pageSize: pRowsPerPage,
                },
            });
            const data = res?.data?.data ?? {};
            setPunches(data.items ?? []);
            setPTotal(data.total ?? 0);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل البصمات'));
        } finally {
            setPLoading(false);
        }
    }, [pFilter, pPage, pRowsPerPage]);

    useEffect(() => { loadEmployees(); loadDevices(); }, [loadEmployees, loadDevices]);
    useEffect(() => { loadMatrix(); }, [loadMatrix]);
    useEffect(() => { if (tab === 1) loadRecords(); }, [tab, loadRecords]);
    useEffect(() => { if (tab === 2) loadPunches(); }, [tab, loadPunches]);

    const refreshAll = () => {
        loadMatrix();
        if (tab === 1) loadRecords();
        if (tab === 2) loadPunches();
    };

    // ===== يوم واحد =====
    const openDayCreate = () => {
        if (employees.length === 0) { setError('أضف موظفاً نشطاً أولاً'); return; }
        setDayEditing(null);
        setDayForm({ ...emptyDayForm, date: todayIso(), employeeId: '' });
        setDayOpen(true);
    };

    const openDayFromMatrix = (row: MatrixRow, cell: MatrixCell) => {
        setDayEditing(null);
        setDayForm({
            employeeId: String(row.employeeId),
            date: cell.date,
            checkIn: cell.checkIn || '',
            checkOut: cell.checkOut || '',
            status: cell.status || '',
            overtimeMinutes: cell.overtimeMinutes ? String(cell.overtimeMinutes) : '',
            notes: cell.notes || '',
        });
        setDayOpen(true);
    };

    const openDayEdit = (rec: AttendanceRecord) => {
        setDayEditing(rec);
        setDayForm({
            employeeId: String(rec.employeeId),
            date: dayKey(rec.checkDate),
            checkIn: rec.firstCheckIn ? fmtTime(rec.firstCheckIn) : '',
            checkOut: rec.lastCheckOut ? fmtTime(rec.lastCheckOut) : '',
            status: rec.status || '',
            overtimeMinutes: rec.overtimeMinutes != null ? String(rec.overtimeMinutes) : '',
            notes: rec.notes || '',
        });
        setDayOpen(true);
    };

    const saveDay = async () => {
        if (!dayForm.employeeId) { setError('اختر الموظف'); return; }
        setSaving(true);
        try {
            const res = await api.post('/hr/attendance', {
                employeeId: Number(dayForm.employeeId),
                date: dayForm.date,
                checkIn: dayForm.checkIn || null,
                checkOut: dayForm.checkOut || null,
                status: dayForm.status || null,
                overtimeMinutes: dayForm.overtimeMinutes === '' ? null : Number(dayForm.overtimeMinutes),
                notes: dayForm.notes || null,
            });
            notify(res?.data?.message || 'تم حفظ سجل الدوام');
            setDayOpen(false);
            loadMatrix();
            if (tab === 1) loadRecords();
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ الدوام'));
        } finally {
            setSaving(false);
        }
    };

    const deleteRecord = async () => {
        if (!confirmRecord) return;
        try {
            await api.delete(`/hr/attendance/${confirmRecord.id}`);
            notify('تم حذف السجل');
            setConfirmRecord(null);
            loadRecords();
            loadMatrix();
        } catch (e: any) {
            setError(apiError(e, 'فشل حذف السجل'));
            setConfirmRecord(null);
        }
    };

    // ===== إعادة الاحتساب =====
    const runRebuild = async () => {
        const span = (new Date(rebuildForm.to).getTime() - new Date(rebuildForm.from).getTime()) / 86400000;
        if (!(span >= 0) || span > 62) { setError('الفترة مقلوبة أو أطول من شهرين — قسّمها'); return; }
        setRebuilding(true);
        try {
            const res = await api.post('/hr/attendance/rebuild', {
                from: rebuildForm.from,
                to: rebuildForm.to,
                employeeId: rebuildForm.employeeId ? Number(rebuildForm.employeeId) : null,
                markMissingDaysAbsent: rebuildForm.markMissingDaysAbsent,
            });
            notify(res?.data?.message || 'تمت إعادة الاحتساب');
            setRebuildOpen(false);
            loadMatrix();
            if (tab === 1) loadRecords();
        } catch (e: any) {
            setError(apiError(e, 'فشلت إعادة الاحتساب'));
        } finally {
            setRebuilding(false);
        }
    };

    // ===== البصمات =====
    const parsedPunches = useMemo(() => {
        const rows = parsePunchText(importForm.text);
        // السطر الناقص أو غير المفهوم يسقط داخل المُحلِّل، لذا العدّ من النص الخام نفسه
        const nonEmpty = importForm.text.split(/\r?\n/).filter((l) => l.trim() !== '').length;
        const valid = rows
            .map((r) => ({ ...r, moment: toServerMoment(r.time) }))
            .filter((r) => r.moment !== null);
        return { rejected: Math.max(0, nonEmpty - valid.length), valid };
    }, [importForm.text]);

    const importPunches = async () => {
        if (parsedPunches.valid.length === 0) { setError('لم يُفهم أي سطر — الصيغة: رقم البصمة, 2026-11-20 08:05, In'); return; }
        const deviceId = importForm.deviceId ? Number(importForm.deviceId) : null;
        setSaving(true);
        try {
            const res = await api.post('/hr/punches/import', {
                deviceId,
                punches: parsedPunches.valid.map((p) => ({
                    pin: p.pin,
                    time: p.moment as string,
                    type: p.type || null,
                    // معرّف ثابت لكل سطر يمنع تكراره عند إعادة اللصق من نفس الجهاز
                    externalId: deviceId ? `MANUAL-${deviceId}-${p.pin}-${p.moment}-${p.type || 'X'}` : (p.externalId || null),
                })),
            });
            const body = res?.data;
            notify(body?.message || 'تم استيراد البصمات');
            if (parsedPunches.rejected > 0) {
                setError('تم تجاهل بعض الأسطر غير المفهومة — الصيغة: رقم البصمة، تاريخ ووقت، النوع In/Out');
            }
            // البصمات الجديدة قد تكون خارج الشهر المعروض، فتبدو كأنها لم تُحفظ.
            // تحديث الفلتر يُغيّر هويته فيُعيد useEffect تحميل القائمة وحده.
            const days = parsedPunches.valid.map((p) => (p.moment as string).slice(0, 10)).sort();
            if (days.length) {
                const first = days[0];
                const last = days[days.length - 1];
                setPFilter((f) => ({
                    ...f,
                    from: !f.from || first < f.from ? first : f.from,
                    to: !f.to || last > f.to ? last : f.to,
                }));
            } else {
                loadPunches();
            }
            setImportOpen(false);
            setImportForm({ deviceId: importForm.deviceId, text: '' });
        } catch (e: any) {
            setError(apiError(e, 'فشل استيراد البصمات'));
        } finally {
            setSaving(false);
        }
    };

    const assignPunch = async () => {
        if (!assignFor || !assignEmployee) { setError('اختر الموظف'); return; }
        try {
            await api.post(`/hr/punches/${assignFor.id}/assign`, null, {
                params: { employeeId: Number(assignEmployee) },
            });
            notify('تم ربط البصمة بالموظف');
            setAssignFor(null);
            setAssignEmployee('');
            loadPunches();
        } catch (e: any) {
            setError(apiError(e, 'فشل ربط البصمة'));
        }
    };

    const years = useMemo(() => {
        const current = new Date().getFullYear();
        return Array.from({ length: 6 }, (_, i) => current - i);
    }, []);

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>الدوام والحضور</Typography>
                <Chip size="small" label={`${MONTHS_AR[month - 1]} ${year}`} />
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<RefreshIcon />} onClick={refreshAll}>تحديث</Button>
                {canManage && (
                    <Button size="small" startIcon={<RebuildIcon />} onClick={() => setRebuildOpen(true)}>
                        احتساب من البصمات
                    </Button>
                )}
                {canManage && (
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openDayCreate}>تسجيل يوم</Button>
                )}
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label="مصفوفة الشهر" />
                <Tab label="سجلات الأيام" />
                <Tab label="البصمات الخام" />
            </Tabs>

            {/* ================= مصفوفة الشهر ================= */}
            {tab === 0 && (
                <Paper variant="outlined" sx={{ p: 2 }}>
                    <Stack direction="row" spacing={2} alignItems="center" sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                        <TextField size="small" select label="الشهر" value={month}
                            onChange={(e) => setMonth(Number(e.target.value))}>
                            {MONTHS_AR.map((m, i) => <MenuItem key={m} value={i + 1}>{m}</MenuItem>)}
                        </TextField>
                        <TextField size="small" select label="السنة" value={year}
                            onChange={(e) => setYear(Number(e.target.value))}>
                            {years.map((y) => <MenuItem key={y} value={y}>{y}</MenuItem>)}
                        </TextField>
                        <Box sx={{ flexGrow: 1 }} />
                        <Stack direction="row" spacing={0.5} flexWrap="wrap" useFlexGap>
                            {ATTENDANCE_STATUS_ORDER.map((s) => (
                                <Chip key={s} size="small" color={ATTENDANCE_STATUS[s].tone as any}
                                    label={`${ATTENDANCE_STATUS[s].short} = ${ATTENDANCE_STATUS[s].label}`} />
                            ))}
                        </Stack>
                    </Stack>

                    {matrixLoading ? (
                        <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                    ) : matrixRows.length === 0 ? (
                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }} textAlign="center">
                            لا موظفين نشطين تعيينهم قبل نهاية هذا الشهر
                        </Typography>
                    ) : (
                        <Box sx={{ overflowX: 'auto' }}>
                            <Table size="small" sx={{ '& td, & th': { px: 0.5, py: 0.25, whiteSpace: 'nowrap' } }}>
                                <TableHead>
                                    <TableRow>
                                        <TableCell sx={{ position: 'sticky', right: 0, bgcolor: 'background.paper', zIndex: 2, minWidth: 190 }}>
                                            الموظف
                                        </TableCell>
                                        {days.map((d, i) => {
                                            const weekend = (DOW_INDEX[d.dow] ?? 0) >= 5;
                                            return (
                                                <TableCell key={d.date} align="center"
                                                    sx={{ bgcolor: weekend ? 'action.hover' : 'transparent', minWidth: 34 }}>
                                                    <Typography variant="caption" fontWeight={700}>{i + 1}</Typography>
                                                    <Typography variant="caption" display="block" color="text.secondary" sx={{ fontSize: 9 }}>
                                                        {DAY_SHORT[DOW_INDEX[d.dow] ?? 0]}
                                                    </Typography>
                                                </TableCell>
                                            );
                                        })}
                                        <TableCell align="center">حضور</TableCell>
                                        <TableCell align="center">غياب</TableCell>
                                        <TableCell align="center">إجازة</TableCell>
                                        <TableCell align="center">تأخير</TableCell>
                                        <TableCell align="center">إضافي</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {matrixRows.map((row) => (
                                        <TableRow key={row.employeeId} hover>
                                            <TableCell sx={{ position: 'sticky', right: 0, bgcolor: 'background.paper', zIndex: 1 }}>
                                                <Typography variant="body2" fontWeight={700}>{row.fullName}</Typography>
                                                <Typography variant="caption" color="text.secondary" display="block">
                                                    {row.shiftName || 'بلا وردية'}
                                                </Typography>
                                            </TableCell>
                                            {row.cells.map((cell) => {
                                                const meta = cell.status ? ATTENDANCE_STATUS[cell.status] : undefined;
                                                return (
                                                    <TableCell key={cell.date} align="center" onClick={() => canManage && openDayFromMatrix(row, cell)}
                                                        sx={{ cursor: canManage ? 'pointer' : 'default' }}>
                                                        <Tooltip title={
                                                            `${fmtDay(cell.date)} — ${attendanceLabel(cell.status)}` +
                                                            `${cell.checkIn ? ` | دخول ${cell.checkIn}` : ''}` +
                                                            `${cell.checkOut ? ` | خروج ${cell.checkOut}` : ''}` +
                                                            `${cell.lateMinutes ? ` | تأخير ${cell.lateMinutes}د` : ''}` +
                                                            `${cell.overtimeMinutes ? ` | إضافي ${cell.overtimeMinutes}د` : ''}` +
                                                            `${cell.source ? ` | ${SOURCE_LABEL[cell.source] || cell.source}` : ''}`
                                                        }>
                                                            <Box sx={{
                                                                width: 24, height: 24, mx: 'auto', borderRadius: 1,
                                                                display: 'flex', alignItems: 'center', justifyContent: 'center',
                                                                fontSize: 12, fontWeight: 800,
                                                                color: !meta ? 'text.disabled'
                                                                    : meta.tone === 'default' ? 'text.secondary' : 'common.white',
                                                                bgcolor: !meta ? 'transparent'
                                                                    : meta.tone === 'default' ? 'action.disabledBackground' : (`${meta.tone}.main` as any),
                                                                '&:hover': { outline: '1px solid', outlineColor: 'primary.main' },
                                                            }}>
                                                                {meta ? meta.short : '·'}
                                                            </Box>
                                                        </Tooltip>
                                                    </TableCell>
                                                );
                                            })}
                                            <TableCell align="center">{row.totals.present}</TableCell>
                                            <TableCell align="center">{row.totals.absent}</TableCell>
                                            <TableCell align="center">{row.totals.leave}</TableCell>
                                            <TableCell align="center">{row.totals.lateMinutes}د</TableCell>
                                            <TableCell align="center">{row.totals.overtimeMinutes}د</TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        </Box>
                    )}
                    <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                        اضغط أي خانة لتسجيل يوم هذا الموظف أو تعديله. الضغط لا يحفظ شيئاً قبل تأكيد النافذة.
                    </Typography>
                </Paper>
            )}

            {/* ================= سجلات الأيام ================= */}
            {tab === 1 && (
                <>
                    <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                        <Grid container spacing={2}>
                            <Grid item xs={12} sm={3}>
                                <TextField fullWidth select size="small" label="الموظف" value={recFilter.employeeId}
                                    onChange={(e) => { setRecFilter({ ...recFilter, employeeId: e.target.value }); setRecPage(0); }}>
                                    <MenuItem value="">كل الموظفين</MenuItem>
                                    {employees.map((emp) => <MenuItem key={emp.id} value={String(emp.id)}>{emp.fullName}</MenuItem>)}
                                </TextField>
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                                    value={recFilter.from}
                                    onChange={(e) => { setRecFilter({ ...recFilter, from: e.target.value }); setRecPage(0); }} />
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                                    value={recFilter.to}
                                    onChange={(e) => { setRecFilter({ ...recFilter, to: e.target.value }); setRecPage(0); }} />
                            </Grid>
                            <Grid item xs={12} sm={3}>
                                <TextField fullWidth select size="small" label="الحالة" value={recFilter.status}
                                    onChange={(e) => { setRecFilter({ ...recFilter, status: e.target.value }); setRecPage(0); }}>
                                    <MenuItem value="">كل الحالات</MenuItem>
                                    {ATTENDANCE_STATUS_ORDER.map((s) => (
                                        <MenuItem key={s} value={s}>{ATTENDANCE_STATUS[s].label}</MenuItem>
                                    ))}
                                </TextField>
                            </Grid>
                        </Grid>
                    </Paper>

                    <Paper variant="outlined">
                        {recLoading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>اليوم</TableCell>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell align="center">دخول</TableCell>
                                            <TableCell align="center">خروج</TableCell>
                                            <TableCell align="center">عمل</TableCell>
                                            <TableCell align="center">تأخير</TableCell>
                                            <TableCell align="center">إضافي</TableCell>
                                            <TableCell align="center">الحالة</TableCell>
                                            <TableCell align="center">المصدر</TableCell>
                                            {canManage && <TableCell align="center">إجراءات</TableCell>}
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {records.length === 0 && (
                                            <TableRow>
                                                <TableCell colSpan={canManage ? 10 : 9} align="center">
                                                    <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                        لا سجلات في هذه الفترة — استورد البصمات ثم اضغط «احتساب من البصمات»
                                                    </Typography>
                                                </TableCell>
                                            </TableRow>
                                        )}
                                        {records.map((r) => (
                                            <TableRow key={r.id} hover>
                                                <TableCell sx={{ direction: 'ltr' }}>{fmtDay(r.checkDate)}</TableCell>
                                                <TableCell>{r.employeeName}</TableCell>
                                                <TableCell align="center" sx={{ direction: 'ltr' }}>{fmtTime(r.firstCheckIn)}</TableCell>
                                                <TableCell align="center" sx={{ direction: 'ltr' }}>{fmtTime(r.lastCheckOut)}</TableCell>
                                                <TableCell align="center">{fmtMinutes(r.workedMinutes)}</TableCell>
                                                <TableCell align="center">{r.lateMinutes ? `${r.lateMinutes}د` : '—'}</TableCell>
                                                <TableCell align="center">{r.overtimeMinutes ? `${r.overtimeMinutes}د` : '—'}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={ATTENDANCE_STATUS[r.status]?.tone as any || 'default'}
                                                        label={attendanceLabel(r.status)} />
                                                </TableCell>
                                                <TableCell align="center">
                                                    <Typography variant="caption">{SOURCE_LABEL[r.source || ''] || r.source || '—'}</Typography>
                                                </TableCell>
                                                {canManage && (
                                                    <TableCell align="center">
                                                        <Stack direction="row" spacing={0.5} justifyContent="center">
                                                            <Tooltip title="تعديل">
                                                                <IconButton size="small" onClick={() => openDayEdit(r)}><EditIcon fontSize="small" /></IconButton>
                                                            </Tooltip>
                                                            <Tooltip title="حذف">
                                                                <IconButton size="small" color="error" onClick={() => setConfirmRecord(r)}>
                                                                    <DeleteIcon fontSize="small" />
                                                                </IconButton>
                                                            </Tooltip>
                                                        </Stack>
                                                    </TableCell>
                                                )}
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                                <TablePagination
                                    component="div" count={recTotal}
                                    rowsPerPageOptions={[25, 50, 100, 250]} rowsPerPage={recRowsPerPage} page={recPage}
                                    onPageChange={(_, p) => setRecPage(p)}
                                    onRowsPerPageChange={(e) => { setRecRowsPerPage(parseInt(e.target.value, 10)); setRecPage(0); }}
                                    labelRowsPerPage="عدد الصفوف:"
                                    labelDisplayedRows={({ from, to, count }) =>
                                        `${from}–${to} من ${count !== -1 ? count : `أكثر من ${to}`}`
                                    }
                                />
                            </>
                        )}
                    </Paper>
                </>
            )}

            {/* ================= البصمات الخام ================= */}
            {tab === 2 && (
                <>
                    <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                        <Grid container spacing={2} alignItems="center">
                            <Grid item xs={12} sm={3}>
                                <TextField fullWidth select size="small" label="الجهاز" value={pFilter.deviceId}
                                    onChange={(e) => { setPFilter({ ...pFilter, deviceId: e.target.value }); setPPage(0); }}>
                                    <MenuItem value="">كل الأجهزة</MenuItem>
                                    {devices.map((d) => <MenuItem key={d.id} value={String(d.id)}>{d.name}</MenuItem>)}
                                </TextField>
                            </Grid>
                            <Grid item xs={12} sm={3}>
                                <TextField fullWidth select size="small" label="الموظف" value={pFilter.employeeId}
                                    onChange={(e) => { setPFilter({ ...pFilter, employeeId: e.target.value }); setPPage(0); }}>
                                    <MenuItem value="">الكل</MenuItem>
                                    {employees.map((emp) => <MenuItem key={emp.id} value={String(emp.id)}>{emp.fullName}</MenuItem>)}
                                </TextField>
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                                    value={pFilter.from}
                                    onChange={(e) => { setPFilter({ ...pFilter, from: e.target.value }); setPPage(0); }} />
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                                    value={pFilter.to}
                                    onChange={(e) => { setPFilter({ ...pFilter, to: e.target.value }); setPPage(0); }} />
                            </Grid>
                            <Grid item xs={12} sm={2}>
                                <FormControlLabel
                                    control={<Switch checked={pFilter.unassigned}
                                        onChange={(e) => { setPFilter({ ...pFilter, unassigned: e.target.checked }); setPPage(0); }} />}
                                    label="بلا موظف"
                                />
                            </Grid>
                            {canManage && (
                                <Grid item xs={12}>
                                    <Button size="small" variant="outlined" startIcon={<ImportIcon />} onClick={() => setImportOpen(true)}>
                                        لصق بصمات من برنامج الجهاز
                                    </Button>
                                </Grid>
                            )}
                        </Grid>
                    </Paper>

                    <Paper variant="outlined">
                        {pLoading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>الوقت</TableCell>
                                            <TableCell align="center">PIN</TableCell>
                                            <TableCell align="center">النوع</TableCell>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell>الجهاز</TableCell>
                                            <TableCell align="center">احتُسب</TableCell>
                                            {canManage && <TableCell align="center">إجراء</TableCell>}
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {punches.length === 0 && (
                                            <TableRow>
                                                <TableCell colSpan={canManage ? 7 : 6} align="center">
                                                    <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                        لا بصمات في هذه الفترة
                                                    </Typography>
                                                </TableCell>
                                            </TableRow>
                                        )}
                                        {punches.map((p) => (
                                            <TableRow key={p.id} hover>
                                                <TableCell sx={{ direction: 'ltr' }}>{fmtDateTime(p.punchTime)}</TableCell>
                                                <TableCell align="center" sx={{ direction: 'ltr' }}>{p.pin}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" variant="outlined" color={p.punchType === 'In' ? 'success' : 'default'}
                                                        label={punchTypeLabel(p.punchType)} />
                                                </TableCell>
                                                <TableCell>{p.employeeName || <Chip size="small" color="warning" label="غير مسندة" />}</TableCell>
                                                <TableCell>{p.deviceName || '—'}</TableCell>
                                                <TableCell align="center">{p.isProcessed ? '✓' : '—'}</TableCell>
                                                {canManage && (
                                                    <TableCell align="center">
                                                        {!p.employeeId && (
                                                            <Button size="small" startIcon={<LinkIcon />} onClick={() => setAssignFor(p)}>
                                                                إسناد
                                                            </Button>
                                                        )}
                                                    </TableCell>
                                                )}
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                                <TablePagination
                                    component="div" count={pTotal}
                                    rowsPerPageOptions={[50, 100, 250, 500]} rowsPerPage={pRowsPerPage} page={pPage}
                                    onPageChange={(_, p) => setPPage(p)}
                                    onRowsPerPageChange={(e) => { setPRowsPerPage(parseInt(e.target.value, 10)); setPPage(0); }}
                                    labelRowsPerPage="عدد الصفوف:"
                                    labelDisplayedRows={({ from, to, count }) =>
                                        `${from}–${to} من ${count !== -1 ? count : `أكثر من ${to}`}`
                                    }
                                />
                            </>
                        )}
                    </Paper>
                </>
            )}

            {/* ===== نافذة يوم ===== */}
            <Dialog open={dayOpen} onClose={() => setDayOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{dayEditing ? 'تعديل يوم دوام' : 'تسجيل يوم دوام'}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12} sm={7}>
                            <TextField fullWidth required select size="small" label="الموظف" value={dayForm.employeeId}
                                onChange={(e) => setDayForm({ ...dayForm, employeeId: e.target.value })}>
                                <MenuItem value="" disabled>اختر الموظف</MenuItem>
                                {employees.map((emp) => (
                                    <MenuItem key={emp.id} value={String(emp.id)}>{emp.fullName}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={5}>
                            <TextField fullWidth required size="small" type="date" label="اليوم" InputLabelProps={{ shrink: true }}
                                value={dayForm.date} onChange={(e) => setDayForm({ ...dayForm, date: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth select size="small" label="الحالة" value={dayForm.status}
                                onChange={(e) => setDayForm({ ...dayForm, status: e.target.value })}
                                helperText="اتركها فارغة ليحددها النظام من الأوقات والوردية">
                                <MenuItem value="">تلقائي من الأوقات</MenuItem>
                                {ATTENDANCE_STATUS_ORDER.map((s) => (
                                    <MenuItem key={s} value={s}>{ATTENDANCE_STATUS[s].label}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={6} sm={3}>
                            <TextField fullWidth size="small" type="time" label="دخول" InputLabelProps={{ shrink: true }}
                                value={dayForm.checkIn} onChange={(e) => setDayForm({ ...dayForm, checkIn: e.target.value })} />
                        </Grid>
                        <Grid item xs={6} sm={3}>
                            <TextField fullWidth size="small" type="time" label="خروج" InputLabelProps={{ shrink: true }}
                                value={dayForm.checkOut} onChange={(e) => setDayForm({ ...dayForm, checkOut: e.target.value })} />
                        </Grid>
                        <Grid item xs={6} sm={3}>
                            <TextField fullWidth size="small" type="number" label="إضافي (دقيقة)" inputProps={{ min: 0, max: 600 }}
                                value={dayForm.overtimeMinutes}
                                onChange={(e) => setDayForm({ ...dayForm, overtimeMinutes: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" label="ملاحظات" value={dayForm.notes}
                                onChange={(e) => setDayForm({ ...dayForm, notes: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info">
                                الحالة غياب أو إجازة أو عطلة تمسح أوقات الدخول والخروج. اليدوي هنا يبقى بعد أي
                                إعادة احتساب من البصمات، فلا يضيع تصحيحك.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDayOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={saveDay} disabled={saving || !canManage}>حفظ</Button>
                </DialogActions>
            </Dialog>

            {/* ===== إعادة الاحتساب ===== */}
            <Dialog open={rebuildOpen} onClose={() => setRebuildOpen(false)} maxWidth="xs" fullWidth>
                <DialogTitle>احتساب الأيام من البصمات</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={6}>
                            <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                                value={rebuildForm.from} onChange={(e) => setRebuildForm({ ...rebuildForm, from: e.target.value })} />
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                                value={rebuildForm.to} onChange={(e) => setRebuildForm({ ...rebuildForm, to: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth select size="small" label="موظف محدد" value={rebuildForm.employeeId}
                                onChange={(e) => setRebuildForm({ ...rebuildForm, employeeId: e.target.value })}
                                helperText="فارغ = كل الموظفين النشطين">
                                <MenuItem value="">كل الموظفين النشطين</MenuItem>
                                {employees.map((emp) => <MenuItem key={emp.id} value={String(emp.id)}>{emp.fullName}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12}>
                            <FormControlLabel
                                control={<Checkbox checked={rebuildForm.markMissingDaysAbsent}
                                    onChange={(e) => setRebuildForm({ ...rebuildForm, markMissingDaysAbsent: e.target.checked })} />}
                                label="سجّل أيام العمل بلا بصمة كغياب"
                            />
                            <DialogContentText variant="caption" component="p">
                                لا تشغّلها إلا إذا كان الموظفون يختمون الدخول والخروج معاً: من ينسَ ختم الخروج
                                سيتحوّل إلى غائب ويُخصم راتبه.
                            </DialogContentText>
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="warning">
                                الحد الأقصى للفترة شهران. كل مسودة رواتب على أشهر هذه الفترة تُعاد حسابها تلقائياً.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setRebuildOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={runRebuild} disabled={rebuilding}>
                        {rebuilding ? 'جارٍ الاحتساب…' : 'احتساب'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== استيراد البصمات ===== */}
            <Dialog open={importOpen} onClose={() => setImportOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>لصق بصمات من برنامج الجهاز</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12}>
                            <TextField fullWidth select size="small" label="الجهاز المصدر" value={importForm.deviceId}
                                onChange={(e) => setImportForm({ ...importForm, deviceId: e.target.value })}
                                helperText="اختيار الجهاز يمنع تكرار السطر نفسه عند إعادة اللصق">
                                <MenuItem value="">بلا جهاز محدد</MenuItem>
                                {devices.map((d) => <MenuItem key={d.id} value={String(d.id)}>{d.name}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth multiline minRows={8} size="small"
                                label="الأسطر"
                                sx={{ '& textarea': { direction: 'ltr', fontFamily: 'monospace', fontSize: 13 } }}
                                placeholder={'101, 2026-11-20 08:03, In\n101, 2026-11-20 17:05, Out\n102, 2026-11-20 08:11'}
                                value={importForm.text}
                                onChange={(e) => setImportForm({ ...importForm, text: e.target.value })} />
                            <Typography variant="caption" color="text.secondary">
                                سطر لكل بصمة: رقم البصمة، الوقت، النوع (In/Out اختياري). الفاصلة أو الفاصلة المنقوطة أو التبويب.
                            </Typography>
                        </Grid>
                        <Grid item xs={12}>
                            <Stack direction="row" spacing={1}>
                                <Chip size="small" color="primary" label={`${parsedPunches.valid.length} سطراً صالحاً`} />
                                {parsedPunches.rejected > 0 && (
                                    <Chip size="small" color="warning" label={`${parsedPunches.rejected} غير مفهوم`} />
                                )}
                            </Stack>
                        </Grid>
                        <Divider flexItem />
                        <Grid item xs={12}>
                            <Alert severity="info">
                                بصمة برقم لا يطابق موظفاً تُحفظ ولا تضيع — تُظهرها قائمة «بلا موظف» لترابطها لاحقاً.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setImportOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={importPunches} disabled={saving}>
                        {saving ? 'جارٍ الحفظ…' : 'استيراد'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== إسناد بصمة ===== */}
            <Dialog open={!!assignFor} onClose={() => setAssignFor(null)} maxWidth="xs" fullWidth>
                <DialogTitle>إسناد البصمة لموظف</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Typography variant="body2" sx={{ mb: 2 }}>
                        البصمة PIN <b>{assignFor?.pin}</b> بتاريخ {fmtDateTime(assignFor?.punchTime)} غير مرتبطة بأحد.
                    </Typography>
                    <TextField fullWidth select size="small" label="الموظف" value={assignEmployee}
                        onChange={(e) => setAssignEmployee(e.target.value)}>
                        {employees.map((emp) => (
                            <MenuItem key={emp.id} value={String(emp.id)}>
                                {emp.fullName}{emp.fingerprintPin ? ` — ${emp.fingerprintPin}` : ''}
                            </MenuItem>
                        ))}
                    </TextField>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setAssignFor(null)}>إلغاء</Button>
                    <Button variant="contained" onClick={assignPunch}>ربط</Button>
                </DialogActions>
            </Dialog>

            <ConfirmDialog
                open={!!confirmRecord}
                title="حذف سجل يوم"
                message={`سيُحذف يوم ${fmtDay(confirmRecord?.checkDate)} لـ${confirmRecord?.employeeName || ''}. الأوقات الأصلية تبقى في البصمات الخام ويمكن إعادة احتسابها.`}
                onCancel={() => setConfirmRecord(null)}
                onConfirm={deleteRecord}
            />
        </Box>
    );
}
