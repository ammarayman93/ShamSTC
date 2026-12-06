import { useCallback, useEffect, useState } from 'react';

import {
    Alert, Box, Button, Checkbox, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
    Divider, FormControlLabel, Grid, IconButton, MenuItem, Paper, Stack, Switch, Tab, Table,
    TableBody, TableCell, TableHead, TablePagination, TableRow, Tabs, TextField, Tooltip,
    Typography,
} from '@mui/material';

import {
    Add as AddIcon, Badge as BadgeIcon, Delete as DeleteIcon, Edit as EditIcon,
    Refresh as RefreshIcon, Schedule as ScheduleIcon, Search as SearchIcon, Visibility as ViewIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import {
    DAY_LABELS, LEAVE_STATUS, LEAVE_TYPE, apiError, fmtDay, fmtNum, shiftLabel, todayIso, workDaysLabel,
} from '../services/hrMeta';
import { SALARY_CURRENCIES, currencySymbol, currencyLabel, priced, useLatestRate } from '../services/money';
import InlineError from '../components/InlineError';

interface EmployeeRow {
    id: number;
    fullName: string;
    phone?: string | null;
    jobTitle?: string | null;
    department?: string | null;
    departmentId?: number | null;
    departmentName?: string | null;
    managerId?: number | null;
    managerName?: string | null;
    annualLeaveDays?: number;
    hireDate: string;
    baseSalary: number;
    salaryCurrency?: string | null;
    dailySalary: number;
    status: string;
    shiftId?: number | null;
    shiftName?: string | null;
    fingerprintPin?: string | null;
    userId?: number | null;
    username?: string | null;
}

interface EmployeeDetail extends EmployeeRow {
    nationalId?: string | null;
    notes?: string | null;
    createdAt?: string;
    thisMonth: { status: string; days: number }[];
    leaveBalance?: { entitled: number; used: number; pending: number };
    leaves?: {
        id: number; type: string; startDate: string; endDate: string;
        days: number; status: string; reason?: string | null;
    }[];
    adjustments: {
        id: number; type: string; category: string; amount: number;
        reason?: string; date: string; payrollRunId?: number | null;
    }[];
}

interface ShiftRow {
    id: number;
    name: string;
    startTime: string;
    endTime: string;
    graceMinutes: number;
    workDays: string;
    isActive: boolean;
    scheduledMinutes: number;
    employeeCount: number;
}

interface Option { id: number; label: string }

const emptyEmployee = {
    fullName: '', nationalId: '', phone: '', jobTitle: '', department: '',
    departmentId: '', managerId: '', annualLeaveDays: '21',
    hireDate: todayIso(), baseSalary: '', salaryCurrency: 'USD', shiftId: '', userId: '',
    fingerprintPin: '', status: 'Active', notes: '',
};

const emptyShift = {
    name: '', startTime: '08:00', endTime: '16:00', graceMinutes: '10',
    workDays: '1111100', isActive: true,
};

export default function HrEmployees() {
    const { hasPermission } = useAuth();
    const canManage = hasPermission('hr.employees.manage');

    const [tab, setTab] = useState(0);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');

    // ===== الموظفون =====
    const [rows, setRows] = useState<EmployeeRow[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(25);
    const [search, setSearch] = useState('');
    const [statusFilter, setStatusFilter] = useState('');
    const [shiftFilter, setShiftFilter] = useState('');
    const [loading, setLoading] = useState(true);

    const [shifts, setShifts] = useState<ShiftRow[]>([]);
    const [users, setUsers] = useState<Option[]>([]);
    const [departments, setDepartments] = useState<Option[]>([]);
    const [managers, setManagers] = useState<Option[]>([]);

    const [formOpen, setFormOpen] = useState(false);
    const [editing, setEditing] = useState<EmployeeRow | null>(null);
    const [form, setForm] = useState({ ...emptyEmployee });
    const [saving, setSaving] = useState(false);
    // تغييرُ عملة الراتب تحويلٌ لا إعادةُ قراءة: ثمانمئةُ ألفِ ليرةٍ تُقرأ ثمانمئةَ
    // ألفِ دولار ترفع تكلفةَ العمل ثلاثينَ ألفَ مرّةٍ ولا تظهر إلا في مسيرِ الشهر،
    // فالشاشة لا ترسل العملة الجديدة إلا ومعها سعرُ صرفٍ أو تصريحٌ بالكتابة بها.
    const [salaryConversion, setSalaryConversion] = useState('');
    const [salariesRewritten, setSalariesRewritten] = useState(false);
    const [savedCurrency, setSavedCurrency] = useState('USD');
    const { rate: marketRate } = useLatestRate(form.salaryCurrency);
    const currencyChanged = !!editing && form.salaryCurrency !== savedCurrency;

    const [detail, setDetail] = useState<EmployeeDetail | null>(null);
    const [confirmDelete, setConfirmDelete] = useState<EmployeeRow | null>(null);

    // ===== الورديات =====
    const [shiftOpen, setShiftOpen] = useState(false);
    const [shiftEditing, setShiftEditing] = useState<ShiftRow | null>(null);
    const [shiftForm, setShiftForm] = useState({ ...emptyShift });
    const [confirmShiftDelete, setConfirmShiftDelete] = useState<ShiftRow | null>(null);

    const notify = (msg: string) => { setSuccess(msg); setError(''); };
    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 4000);
        return () => clearTimeout(t);
    }, [success]);

    const loadShifts = useCallback(async () => {
        try {
            const res = await api.get('/hr/shifts');
            setShifts(res?.data?.data ?? []);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الورديات'));
        }
    }, []);

    // الأقسام والمدير من شاشتين بأكود صلاحية قد لا يملكها المحاسب، فتُترَكُ بلا صرخةٍ:
    // الـ 403 جوابٌ معروفٌ لا عطلٌ، أما السقوطُ الآخرُ فيُسمَّى في التنبيهِ لا في المنتقَى.
    const loadOrgOptions = useCallback(async () => {
        // رحلتان لا تحتاج إحداهما الأخرى: أسماء الأقسام تُبنى من جوابها وحده، وقائمة
        // المديرين تجيب منها. تسلسلهما يضيف زمن رحلةٍ كاملاً إلى انتظار الشاشة.
        const departments = api.get('/hr/departments/options')
            .then((res) => {
                const opts = res?.data?.data ?? [];
                const nameOf = new Map(opts.map((d: any) => [d.id, d.name]));
                setDepartments(opts.map((d: any) => ({
                    // اسم الأب داخل البند: «الدعم» وحدها قد تكون تحت الشبكة أو تحت الإدارة.
                    id: d.id,
                    label: d.parentId && nameOf.has(d.parentId) ? `${d.name} — تحت ${nameOf.get(d.parentId)}` : d.name,
                })));
                noteRead('الأقسام');
            })
            .catch((err) => { noteUnread('الأقسام', err); setDepartments([]); });

        const managers = api.get('/hr/employees', { params: { status: 'Active', pageSize: 500 } })
            .then((res) => {
                setManagers((res?.data?.data?.items ?? []).map((e: any) => ({
                    id: e.id, label: e.jobTitle ? `${e.fullName} — ${e.jobTitle}` : e.fullName,
                })));
                noteRead('الموظفون');
            })
            .catch((err) => { noteUnread('الموظفون', err); setManagers([]); });

        await Promise.all([departments, managers]);
    }, []);

    const loadEmployees = useCallback(async () => {
        setLoading(true);
        try {
            const res = await api.get('/hr/employees', {
                params: {
                    search: search || undefined,
                    status: statusFilter || undefined,
                    shiftId: shiftFilter ? Number(shiftFilter) : undefined,
                    page: page + 1,
                    pageSize: rowsPerPage,
                },
            });
            const data = res?.data?.data ?? {};
            setRows(data.items ?? []);
            setTotal(data.total ?? 0);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الموظفين'));
        } finally {
            setLoading(false);
        }
    }, [search, statusFilter, shiftFilter, page, rowsPerPage]);

    useEffect(() => { loadShifts(); loadOrgOptions(); }, [loadShifts, loadOrgOptions]);
    useEffect(() => { loadEmployees(); }, [loadEmployees]);

    useEffect(() => {
        // ربط حساب الدخول اختياري، وقائمة المستخدمين تحتاج users.view غير الممنوحة للمحاسب
        if (!hasPermission('users.view')) return;
        api.get('/users', { params: { page: 1, pageSize: 500 } })
            .then((res) => {
                const data = res?.data?.data ?? {};
                const list = data.data ?? data.items ?? [];
                setUsers(list.map((u: any) => ({ id: u.id, label: `${u.fullName || u.username} (${u.username})` })));
                noteRead('حسابات الدخول');
            })
            // ربطُ الموظفِ بحسابِ دخولٍ اختيارٌ إن لم تُقرأْ القائمةُ صارَ نفياً:
            // «لا حساباتٍ» تعني عندَ الشاشةِ أنَّ أحداً لم يُنشَأْ بعدَ، لا أنَّ أحداً لم يصلْ.
            .catch((err) => { noteUnread('حسابات الدخول', err); setUsers([]); });
    }, [hasPermission]);

    const openCreate = () => {
        setEditing(null);
        setForm({ ...emptyEmployee, hireDate: todayIso() });
        setSavedCurrency(emptyEmployee.salaryCurrency);
        setSalaryConversion('');
        setSalariesRewritten(false);
        setFormOpen(true);
    };

    const openEdit = async (row: EmployeeRow) => {
        try {
            // التعديل استبدال كامل: نقرأ التفاصيل كلها حتى لا تُمسح الهوية والملاحظات
            const res = await api.get(`/hr/employees/${row.id}`);
            const d = res?.data?.data;
            if (!d) return;
            setEditing(row);
            const currency = (d.salaryCurrency || 'USD').toUpperCase();
            setSavedCurrency(currency);
            setSalaryConversion('');
            setSalariesRewritten(false);
            setForm({
                fullName: d.fullName || '',
                nationalId: d.nationalId || '',
                phone: d.phone || '',
                jobTitle: d.jobTitle || '',
                department: d.department || '',
                departmentId: d.departmentId ? String(d.departmentId) : '',
                managerId: d.managerId ? String(d.managerId) : '',
                annualLeaveDays: String(d.annualLeaveDays ?? 21),
                hireDate: fmtDay(d.hireDate),
                baseSalary: String(d.baseSalary ?? ''),
                salaryCurrency: currency,
                shiftId: d.shiftId ? String(d.shiftId) : '',
                userId: d.userId ? String(d.userId) : '',
                fingerprintPin: d.fingerprintPin || '',
                status: d.status || 'Active',
                notes: d.notes || '',
            });
            setFormOpen(true);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل بيانات الموظف'));
        }
    };

    const saveEmployee = async () => {
        if (!form.fullName.trim()) { setError('اسم الموظف مطلوب'); return; }
        setSaving(true);
        try {
            const body: Record<string, unknown> = {
                fullName: form.fullName.trim(),
                nationalId: form.nationalId.trim() || null,
                phone: form.phone.trim() || null,
                jobTitle: form.jobTitle.trim() || null,
                department: form.department.trim() || null,
                departmentId: form.departmentId === '' ? null : Number(form.departmentId),
                managerId: form.managerId === '' ? null : Number(form.managerId),
                annualLeaveDays: form.annualLeaveDays === '' ? null : Number(form.annualLeaveDays),
                hireDate: form.hireDate || todayIso(),
                baseSalary: Number(form.baseSalary) || 0,
                salaryCurrency: form.salaryCurrency || 'USD',
                shiftId: form.shiftId === '' ? null : Number(form.shiftId),
                userId: form.userId === '' ? null : Number(form.userId),
                fingerprintPin: form.fingerprintPin.trim() || null,
                status: form.status,
                notes: form.notes.trim() || null,
            };
            if (currencyChanged) {
                if (salariesRewritten) body.salariesRewritten = true;
                else body.salaryConversionRate = Number(salaryConversion) || null;
            }
            if (editing) {
                await api.put(`/hr/employees/${editing.id}`, body);
                notify('تم تحديث بيانات الموظف');
            } else {
                await api.post('/hr/employees', body);
                notify('تم إضافة الموظف');
            }
            setFormOpen(false);
            await loadEmployees();
            await loadShifts();
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ الموظف'));
        } finally {
            setSaving(false);
        }
    };

    const deleteEmployee = async () => {
        if (!confirmDelete) return;
        try {
            await api.delete(`/hr/employees/${confirmDelete.id}`);
            notify('تم حذف الموظف');
            setConfirmDelete(null);
            await loadEmployees();
        } catch (e: any) {
            setError(apiError(e, 'فشل حذف الموظف'));
            setConfirmDelete(null);
        }
    };

    const openDetail = async (row: EmployeeRow) => {
        try {
            const res = await api.get(`/hr/employees/${row.id}`);
            setDetail(res?.data?.data ?? null);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الملف'));
        }
    };

    // ===== الورديات: حفظ/حذف =====
    const openShiftCreate = () => {
        setShiftEditing(null);
        setShiftForm({ ...emptyShift });
        setShiftOpen(true);
    };

    const openShiftEdit = (s: ShiftRow) => {
        setShiftEditing(s);
        setShiftForm({
            name: s.name,
            startTime: s.startTime,
            endTime: s.endTime,
            graceMinutes: String(s.graceMinutes ?? 0),
            workDays: s.workDays && s.workDays.length === 7 ? s.workDays : '1111100',
            isActive: s.isActive,
        });
        setShiftOpen(true);
    };

    const toggleDay = (index: number) => {
        setShiftForm((f) => {
            const days = f.workDays.split('');
            days[index] = days[index] === '1' ? '0' : '1';
            return { ...f, workDays: days.join('') };
        });
    };

    const saveShift = async () => {
        if (!shiftForm.name.trim()) { setError('اسم الوردية مطلوب'); return; }
        setSaving(true);
        try {
            const body = {
                name: shiftForm.name.trim(),
                startTime: shiftForm.startTime,
                endTime: shiftForm.endTime,
                graceMinutes: Number(shiftForm.graceMinutes) || 0,
                workDays: shiftForm.workDays,
                isActive: shiftForm.isActive,
            };
            if (shiftEditing) {
                await api.put(`/hr/shifts/${shiftEditing.id}`, body);
                notify('تم تحديث الوردية');
            } else {
                await api.post('/hr/shifts', body);
                notify('تم إضافة الوردية');
            }
            setShiftOpen(false);
            await loadShifts();
            await loadEmployees();
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ الوردية'));
        } finally {
            setSaving(false);
        }
    };

    const deleteShift = async () => {
        if (!confirmShiftDelete) return;
        try {
            await api.delete(`/hr/shifts/${confirmShiftDelete.id}`);
            notify('تم حذف الوردية');
            setConfirmShiftDelete(null);
            await loadShifts();
        } catch (e: any) {
            setError(apiError(e, 'فشل حذف الوردية'));
            setConfirmShiftDelete(null);
        }
    };

    // جمعُ الليرةِ مع الدولارِ في خانةٍ واحدة رقمٌ لا في صندوقٍ ولا في دفتر، كما
    // يرفض الخادمُ مسيراً بعملتين — فكلُ عملةٍ تُعرض وحدَها.
    const salaryTotals = rows.reduce<Record<string, number>>((acc, r) => {
        const cur = (r.salaryCurrency || 'SYP').toUpperCase();
        acc[cur] = (acc[cur] || 0) + Number(r.baseSalary || 0);
        return acc;
    }, {});

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1320, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>الموظفون</Typography>
                <Chip size="small" label={`${total} موظف`} />
                {tab === 0 && Object.entries(salaryTotals).map(([cur, sum]) => (
                    <Chip key={cur} size="small" color="info" variant="outlined"
                        label={`رواتب المعروض (${currencyLabel(cur)}): ${priced(sum, cur)}`} />
                ))}
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<RefreshIcon />}
                    onClick={() => { loadEmployees(); loadShifts(); }}>تحديث</Button>
                {canManage && tab === 0 && (
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>موظف جديد</Button>
                )}
                {canManage && tab === 1 && (
                    <Button variant="contained" startIcon={<ScheduleIcon />} onClick={openShiftCreate}>وردية جديدة</Button>
                )}
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label="الملفات والرواتب" />
                <Tab label="الورديات" />
            </Tabs>

            {tab === 0 && (
                <>
                    <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                        <Grid container spacing={2}>
                            <Grid item xs={12} sm={5}>
                                <TextField
                                    fullWidth size="small" value={search}
                                    onChange={(e) => { setSearch(e.target.value); setPage(0); }}
                                    placeholder="بحث بالاسم أو الهاتف أو المسمى أو رقم البصمة"
                                    InputProps={{ startAdornment: <SearchIcon fontSize="small" sx={{ ml: 1 }} /> }}
                                />
                            </Grid>
                            <Grid item xs={6} sm={3}>
                                <TextField fullWidth select size="small" label="الحالة"
                                    value={statusFilter} onChange={(e) => { setStatusFilter(e.target.value); setPage(0); }}>
                                    <MenuItem value="">الكل</MenuItem>
                                    <MenuItem value="Active">نشط</MenuItem>
                                    <MenuItem value="Inactive">غير نشط</MenuItem>
                                </TextField>
                            </Grid>
                            <Grid item xs={6} sm={3}>
                                <TextField fullWidth select size="small" label="الوردية"
                                    value={shiftFilter} onChange={(e) => { setShiftFilter(e.target.value); setPage(0); }}>
                                    <MenuItem value="">كل الورديات</MenuItem>
                                    {shifts.map((s) => <MenuItem key={s.id} value={String(s.id)}>{s.name}</MenuItem>)}
                                </TextField>
                            </Grid>
                        </Grid>
                    </Paper>

                    <Paper variant="outlined">
                        {loading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell>المسمى / القسم</TableCell>
                                            <TableCell>الوردية</TableCell>
                                            <TableCell align="center">التعيين</TableCell>
                                            <TableCell align="right">الراتب الأساسي</TableCell>
                                            <TableCell align="right">يومي</TableCell>
                                            <TableCell align="center">البصمة</TableCell>
                                            <TableCell align="center">الحالة</TableCell>
                                            <TableCell align="center">إجراءات</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {rows.length === 0 && (
                                            <TableRow>
                                                <TableCell colSpan={9} align="center">
                                                    <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                        لا يوجد موظفون مطابقون — ابدأ بـ«موظف جديد» ثم عيّن له وردية
                                                    </Typography>
                                                </TableCell>
                                            </TableRow>
                                        )}
                                        {rows.map((r) => (
                                            <TableRow key={r.id} hover>
                                                <TableCell>
                                                    <Typography variant="body2" fontWeight={700}>{r.fullName}</Typography>
                                                    <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                        {r.phone || '—'}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>
                                                    <Typography variant="body2">{r.jobTitle || '—'}</Typography>
                                                    <Typography variant="caption" color="text.secondary" display="block">
                                                        {r.departmentName || r.department || '—'}
                                                        {r.managerName ? ` · مديره: ${r.managerName}` : ''}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>{r.shiftName || <Chip size="small" variant="outlined" label="بلا وردية" />}</TableCell>
                                                <TableCell align="center">
                                                    <Typography variant="body2" sx={{ direction: 'ltr' }}>{fmtDay(r.hireDate)}</Typography>
                                                </TableCell>
                                                <TableCell align="right">{priced(r.baseSalary, r.salaryCurrency)}</TableCell>
                                                <TableCell align="right">{fmtNum(r.dailySalary)}</TableCell>
                                                <TableCell align="center">
                                                    <Typography variant="caption" sx={{ direction: 'ltr' }}>{r.fingerprintPin || '—'}</Typography>
                                                </TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={r.status === 'Active' ? 'success' : 'default'}
                                                        label={r.status === 'Active' ? 'نشط' : 'غير نشط'} />
                                                </TableCell>
                                                <TableCell align="center">
                                                    <Stack direction="row" spacing={0.5} justifyContent="center">
                                                        <Tooltip title="الملف">
                                                            <IconButton size="small" onClick={() => openDetail(r)}><ViewIcon fontSize="small" /></IconButton>
                                                        </Tooltip>
                                                        {canManage && (
                                                            <Tooltip title="تعديل">
                                                                <IconButton size="small" onClick={() => openEdit(r)}><EditIcon fontSize="small" /></IconButton>
                                                            </Tooltip>
                                                        )}
                                                        {canManage && (
                                                            <Tooltip title="حذف">
                                                                <IconButton size="small" color="error" onClick={() => setConfirmDelete(r)}>
                                                                    <DeleteIcon fontSize="small" />
                                                                </IconButton>
                                                            </Tooltip>
                                                        )}
                                                    </Stack>
                                                </TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                                <TablePagination
                                    component="div" count={total}
                                    rowsPerPageOptions={[10, 25, 50, 100]}
                                    rowsPerPage={rowsPerPage} page={page}
                                    onPageChange={(_, p) => setPage(p)}
                                    onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value, 10)); setPage(0); }}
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

            {tab === 1 && (
                <Paper variant="outlined">
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>الوردية</TableCell>
                                <TableCell align="center">الدوام</TableCell>
                                <TableCell align="center">سماحية التأخير</TableCell>
                                <TableCell align="center">مدته</TableCell>
                                <TableCell>أيام العمل</TableCell>
                                <TableCell align="center">الموظفون</TableCell>
                                <TableCell align="center">الحالة</TableCell>
                                {canManage && <TableCell align="center">إجراءات</TableCell>}
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {shifts.length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={canManage ? 8 : 7} align="center">
                                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                            لا توجد ورديات — أنشئ وردية حتى تُحسب ساعات العمل الإضافي والتأخير
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {shifts.map((s) => (
                                <TableRow key={s.id} hover>
                                    <TableCell>
                                        <Typography variant="body2" fontWeight={700}>{s.name}</Typography>
                                    </TableCell>
                                    <TableCell align="center">
                                        <Typography variant="body2" sx={{ direction: 'ltr' }}>{s.startTime} – {s.endTime}</Typography>
                                    </TableCell>
                                    <TableCell align="center">{s.graceMinutes} د</TableCell>
                                    <TableCell align="center">
                                        {s.scheduledMinutes > 0
                                            ? `${(s.scheduledMinutes / 60).toFixed(1)} ساعة`
                                            : <Chip size="small" variant="outlined" label="عبور منتصف الليل" />}
                                    </TableCell>
                                    <TableCell>
                                        <Stack direction="row" spacing={0.5} flexWrap="wrap" useFlexGap>
                                            {DAY_LABELS.map((d, i) => s.workDays?.[i] === '1' ? (
                                                <Chip key={d} size="small" label={d} variant="outlined" />
                                            ) : null)}
                                        </Stack>
                                    </TableCell>
                                    <TableCell align="center">{s.employeeCount}</TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" color={s.isActive ? 'success' : 'default'}
                                            label={s.isActive ? 'مفعّلة' : 'معطلة'} />
                                    </TableCell>
                                    {canManage && (
                                        <TableCell align="center">
                                            <Stack direction="row" spacing={0.5} justifyContent="center">
                                                <Tooltip title="تعديل">
                                                    <IconButton size="small" onClick={() => openShiftEdit(s)}><EditIcon fontSize="small" /></IconButton>
                                                </Tooltip>
                                                <Tooltip title="حذف">
                                                    <IconButton size="small" color="error" onClick={() => setConfirmShiftDelete(s)}>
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
                </Paper>
            )}

            {/* ===== ملف الموظف: إنشاء / تعديل ===== */}
            <Dialog open={formOpen} onClose={() => setFormOpen(false)} maxWidth="md" fullWidth>
                <DialogTitle>{editing ? `تعديل: ${editing.fullName}` : 'موظف جديد'}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth required size="small" label="الاسم الكامل"
                                value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" label="رقم الهوية" inputProps={{ style: { direction: 'ltr' } }}
                                value={form.nationalId} onChange={(e) => setForm({ ...form, nationalId: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" label="الهاتف" inputProps={{ style: { direction: 'ltr' } }}
                                value={form.phone} onChange={(e) => setForm({ ...form, phone: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" label="المسمى الوظيفي"
                                value={form.jobTitle} onChange={(e) => setForm({ ...form, jobTitle: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" select label="القسم (الهيكل التنظيمي)"
                                value={form.departmentId} onChange={(e) => setForm({ ...form, departmentId: e.target.value })}
                                helperText="لا يُلغي نص القسم القديم: الشجرة للهيكل، والنص للشريط السريع">
                                <MenuItem value="">بدون قسم</MenuItem>
                                {departments.map((d) => <MenuItem key={d.id} value={String(d.id)}>{d.label}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" select label="المدير المباشر"
                                value={form.managerId} onChange={(e) => setForm({ ...form, managerId: e.target.value })}>
                                <MenuItem value="">بدون مدير</MenuItem>
                                {managers.filter((m) => m.id !== editing?.id).map((m) => (
                                    <MenuItem key={m.id} value={String(m.id)}>{m.label}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" label="القسم (نص)"
                                value={form.department} onChange={(e) => setForm({ ...form, department: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth required size="small" type="date" label="تاريخ التعيين"
                                InputLabelProps={{ shrink: true }}
                                value={form.hireDate} onChange={(e) => setForm({ ...form, hireDate: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <TextField fullWidth required size="small" type="number"
                                label={`الراتب الأساسي (${currencySymbol(form.salaryCurrency)})`}
                                inputProps={{ min: 0, step: form.salaryCurrency === 'USD' ? 50 : 1000 }}
                                value={form.baseSalary} onChange={(e) => setForm({ ...form, baseSalary: e.target.value })}
                                helperText="اليومي = الأساسي ÷ 30، والساعي = اليومي ÷ 8" />
                        </Grid>
                        <Grid item xs={12} sm={2}>
                            <TextField fullWidth size="small" select label="عملة الراتب"
                                value={form.salaryCurrency} onChange={(e) => {
                                    setForm({ ...form, salaryCurrency: e.target.value });
                                    setSalariesRewritten(false);
                                }}
                                helperText={currencyChanged
                                    ? `الملف محفوظ بـ${currencyLabel(savedCurrency)} — لا تُحفظ العملة الجديدة بلا تحويلٍ أو تصريح`
                                    : 'الرواتبُ بالدولار أو الليرة، والدفاترُ كلها ليرة'}>
                                {SALARY_CURRENCIES.map((c) => <MenuItem key={c} value={c}>{currencyLabel(c)}</MenuItem>)}
                            </TextField>
                        </Grid>
                        {currencyChanged && (
                            <>
                                <Grid item xs={12} sm={3}>
                                    <TextField fullWidth size="small" type="number"
                                        label="ليرةٌ لكل دولار (تحويلُ الراتب)"
                                        value={salaryConversion} disabled={salariesRewritten}
                                        onChange={(e) => setSalaryConversion(e.target.value)}
                                        placeholder={marketRate ? String(marketRate) : ''}
                                        helperText={marketRate
                                            ? `آخر سعرٍ مسجَّل: ${Number(marketRate).toLocaleString('ar-SY')}`
                                            : 'سجّله من شاشة الصناديق أولاً'} />
                                </Grid>
                                <Grid item xs={12} sm={4}>
                                    <FormControlLabel
                                        control={<Checkbox checked={salariesRewritten}
                                            onChange={(e) => setSalariesRewritten(e.target.checked)} />}
                                        label={`الراتبُ بالأعلى مكتوبٌ أصلاً بـ${currencyLabel(form.salaryCurrency)}، فلا تضربه في سعرِ صرف`}
                                    />
                                </Grid>
                            </>
                        )}
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" select label="الوردية"
                                value={form.shiftId} onChange={(e) => setForm({ ...form, shiftId: e.target.value })}
                                helperText="بلا وردية = لا تأخير ولا إضافي محسوب">
                                <MenuItem value="">بدون وردية</MenuItem>
                                {shifts.filter((s) => s.isActive).map((s) => (
                                    <MenuItem key={s.id} value={String(s.id)}>{shiftLabel(s)}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" type="number" label="رصيد السنوية المستحق (يوم)"
                                inputProps={{ min: 0, max: 366, style: { direction: 'ltr' } }}
                                value={form.annualLeaveDays}
                                onChange={(e) => setForm({ ...form, annualLeaveDays: e.target.value })}
                                helperText="يُستهلك بالأيام المعتمدة فقط — التجاوز يحتاج قراراً صريحاً" />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" label="رقم البصمة على الجهاز"
                                inputProps={{ style: { direction: 'ltr' } }}
                                value={form.fingerprintPin} onChange={(e) => setForm({ ...form, fingerprintPin: e.target.value })}
                                helperText="الرقم الذي يختم به الموظف — لا يتكرر لموظفين" />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" select label="الحالة"
                                value={form.status} onChange={(e) => setForm({ ...form, status: e.target.value })}>
                                <MenuItem value="Active">نشط</MenuItem>
                                <MenuItem value="Inactive">غير نشط</MenuItem>
                            </TextField>
                        </Grid>
                        {users.length > 0 && (
                            <Grid item xs={12} sm={4}>
                                <TextField fullWidth size="small" select label="حساب الدخول المرتبط"
                                    value={form.userId} onChange={(e) => setForm({ ...form, userId: e.target.value })}>
                                    <MenuItem value="">غير مرتبط</MenuItem>
                                    {users.map((u) => <MenuItem key={u.id} value={String(u.id)}>{u.label}</MenuItem>)}
                                </TextField>
                            </Grid>
                        )}
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" multiline minRows={2} label="ملاحظات"
                                value={form.notes} onChange={(e) => setForm({ ...form, notes: e.target.value })} />
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setFormOpen(false)}>إلغاء</Button>
                    {canManage && (
                        <Button variant="contained" onClick={saveEmployee} disabled={saving}>
                            {saving ? 'جارٍ الحفظ…' : 'حفظ'}
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* ===== عرض الملف ===== */}
            <Dialog open={!!detail} onClose={() => setDetail(null)} maxWidth="sm" fullWidth>
                <DialogTitle>{detail?.fullName}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    {detail && (
                        <>
                            <Grid container spacing={1.5}>
                                <Grid item xs={6}><Field label="المسمى" value={detail.jobTitle} /></Grid>
                                <Grid item xs={6}><Field label="القسم" value={detail.departmentName || detail.department} /></Grid>
                                <Grid item xs={6}><Field label="المدير المباشر" value={detail.managerName} /></Grid>
                                <Grid item xs={6}><Field label="رصيد السنوية" value={`${detail.leaveBalance?.used ?? 0} من ${detail.leaveBalance?.entitled ?? detail.annualLeaveDays ?? 0} مستهلك${(detail.leaveBalance?.pending ?? 0) > 0 ? ` (+${detail.leaveBalance?.pending} قيد المراجعة)` : ''}`} /></Grid>
                                <Grid item xs={6}><Field label="الهاتف" value={detail.phone} ltr /></Grid>
                                <Grid item xs={6}><Field label="رقم الهوية" value={detail.nationalId} ltr /></Grid>
                                <Grid item xs={6}><Field label="تاريخ التعيين" value={fmtDay(detail.hireDate)} ltr /></Grid>
                                <Grid item xs={6}><Field label="الوردية" value={detail.shiftName} /></Grid>
                                <Grid item xs={6}><Field label="الراتب الأساسي" value={priced(detail.baseSalary, detail.salaryCurrency)} /></Grid>
                                <Grid item xs={6}><Field label="اليومي" value={priced(detail.dailySalary, detail.salaryCurrency)} /></Grid>
                                <Grid item xs={6}><Field label="رقم البصمة" value={detail.fingerprintPin} ltr /></Grid>
                                <Grid item xs={6}><Field label="حساب الدخول" value={detail.username} ltr /></Grid>
                            </Grid>
                            {detail.notes && (
                                <Box sx={{ mt: 2 }}>
                                    <Typography variant="caption" color="text.secondary">ملاحظات</Typography>
                                    <Typography variant="body2">{detail.notes}</Typography>
                                </Box>
                            )}

                            <Divider sx={{ my: 2 }} />
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>دوام هذا الشهر</Typography>
                            {detail.thisMonth.length === 0 ? (
                                <Typography variant="body2" color="text.secondary">لا سجلات هذا الشهر بعد</Typography>
                            ) : (
                                <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                                    {detail.thisMonth.map((a) => (
                                        <Chip key={a.status} size="small" icon={<BadgeIcon />}
                                            label={`${a.status}: ${a.days}`} />
                                    ))}
                                </Stack>
                            )}

                            <Divider sx={{ my: 2 }} />
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>آخر طلبات الإجازة</Typography>
                            {(detail.leaves ?? []).length === 0 ? (
                                <Typography variant="body2" color="text.secondary">لا طلبات إجازة</Typography>
                            ) : (
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>النوع</TableCell>
                                            <TableCell>الفترة</TableCell>
                                            <TableCell align="center">أيام</TableCell>
                                            <TableCell align="center">الحالة</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {(detail.leaves ?? []).slice(0, 8).map((l) => (
                                            <TableRow key={l.id}>
                                                <TableCell>{LEAVE_TYPE[l.type] || l.type}</TableCell>
                                                <TableCell sx={{ direction: 'ltr', whiteSpace: 'nowrap' }}>
                                                    {fmtDay(l.startDate)} ← {fmtDay(l.endDate)}
                                                </TableCell>
                                                <TableCell align="center">{fmtNum(l.days)}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={l.status === 'Approved' ? 'success'
                                                        : l.status === 'Pending' ? 'warning' : 'default'}
                                                        label={LEAVE_STATUS[l.status] || l.status} />
                                                </TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}

                            <Divider sx={{ my: 2 }} />
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>آخر الإضافات والخصومات</Typography>
                            {detail.adjustments.length === 0 ? (
                                <Typography variant="body2" color="text.secondary">لا حركات</Typography>
                            ) : (
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>التاريخ</TableCell>
                                            <TableCell>النوع</TableCell>
                                            <TableCell>التصنيف</TableCell>
                                            <TableCell align="right">المبلغ</TableCell>
                                            <TableCell>السبب</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {detail.adjustments.map((a) => (
                                            <TableRow key={a.id}>
                                                <TableCell sx={{ direction: 'ltr' }}>{fmtDay(a.date)}</TableCell>
                                                <TableCell>
                                                    <Chip size="small" color={a.type === 'Addition' ? 'success' : 'error'}
                                                        label={a.type === 'Addition' ? 'إضافة' : 'خصم'} />
                                                </TableCell>
                                                <TableCell>{a.category}</TableCell>
                                                <TableCell align="right">{priced(a.amount, detail.salaryCurrency)}</TableCell>
                                                <TableCell>{a.reason || '—'}</TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDetail(null)}>إغلاق</Button>
                    {canManage && detail && (
                        <Button variant="outlined" onClick={() => { const row = detail; setDetail(null); openEdit(row); }}>
                            تعديل
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* ===== إنشاء / تعديل وردية ===== */}
            <Dialog open={shiftOpen} onClose={() => setShiftOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{shiftEditing ? `تعديل: ${shiftEditing.name}` : 'وردية جديدة'}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12}>
                            <TextField fullWidth required size="small" label="اسم الوردية"
                                value={shiftForm.name} onChange={(e) => setShiftForm({ ...shiftForm, name: e.target.value })} />
                        </Grid>
                        <Grid item xs={6} sm={3}>
                            <TextField fullWidth size="small" type="time" label="بداية الدوام" InputLabelProps={{ shrink: true }}
                                value={shiftForm.startTime} onChange={(e) => setShiftForm({ ...shiftForm, startTime: e.target.value })} />
                        </Grid>
                        <Grid item xs={6} sm={3}>
                            <TextField fullWidth size="small" type="time" label="نهاية الدوام" InputLabelProps={{ shrink: true }}
                                value={shiftForm.endTime} onChange={(e) => setShiftForm({ ...shiftForm, endTime: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <TextField fullWidth size="small" type="number" label="سماحية التأخير (دقيقة)"
                                inputProps={{ min: 0, max: 240 }}
                                value={shiftForm.graceMinutes}
                                onChange={(e) => setShiftForm({ ...shiftForm, graceMinutes: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <FormControlLabel
                                control={<Switch checked={shiftForm.isActive}
                                    onChange={(e) => setShiftForm({ ...shiftForm, isActive: e.target.checked })} />}
                                label="مفعّلة"
                            />
                        </Grid>
                        <Grid item xs={12}>
                            <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1 }}>
                                أيام العمل — الضغط على اليوم يبدّل حالته
                            </Typography>
                            <Stack direction="row" spacing={0.5} flexWrap="wrap" useFlexGap>
                                {DAY_LABELS.map((d, i) => {
                                    const on = shiftForm.workDays[i] === '1';
                                    return (
                                        <Chip key={d} label={d} size="small" onClick={() => canManage && toggleDay(i)}
                                            color={on ? 'primary' : 'default'} variant={on ? 'filled' : 'outlined'} />
                                    );
                                })}
                            </Stack>
                            <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                                {workDaysLabel(shiftForm.workDays)}
                            </Typography>
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info">
                                وردية تنتهي قبل أن تبدأ تُحسب بعد منتصف الليل، فلا يُحتسب عملها ساعات إضافية.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setShiftOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={saveShift} disabled={saving}>
                        {saving ? 'جارٍ الحفظ…' : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            <ConfirmDialog
                open={!!confirmDelete}
                title="حذف الموظف"
                message={`سيُحذف ملف ${confirmDelete?.fullName || ''}. الموظف الذي له بصمات أو أسطر في مسير لا يمكن حذفه — اجعله غير نشط بدل ذلك.`}
                onCancel={() => setConfirmDelete(null)}
                onConfirm={deleteEmployee}
            />
            <ConfirmDialog
                open={!!confirmShiftDelete}
                title="حذف الوردية"
                message={`ستُحذف وردية ${confirmShiftDelete?.name || ''}. إن كان موظفون مرتبطون بها فسيُرفض الحذف حتى تعيد ربطهم.`}
                onCancel={() => setConfirmShiftDelete(null)}
                onConfirm={deleteShift}
            />
        </Box>
    );
}

function Field({ label, value, ltr }: { label: string; value?: string | null; ltr?: boolean }) {
    return (
        <Box>
            <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
            <Typography variant="body2" sx={ltr ? { direction: 'ltr', textAlign: 'right' } : undefined}>
                {value || '—'}
            </Typography>
        </Box>
    );
}

export function ConfirmDialog({ open, title, message, onCancel, onConfirm }: {
    open: boolean;
    title: string;
    message: string;
    onCancel: () => void;
    onConfirm: () => void;
}) {
    return (
        <Dialog open={open} onClose={onCancel} maxWidth="xs" fullWidth>
            <DialogTitle>{title}</DialogTitle>
            <DialogContent>
                <Typography variant="body2">{message}</Typography>
            </DialogContent>
            <DialogActions>
                <Button onClick={onCancel}>تراجع</Button>
                <Button color="error" variant="contained" onClick={onConfirm}>تأكيد</Button>
            </DialogActions>
        </Dialog>
    );
}
