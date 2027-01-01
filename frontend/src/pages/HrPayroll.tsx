import { useCallback, useEffect, useMemo, useState } from 'react';

import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
    Divider, FormControlLabel, Grid, IconButton, MenuItem, Paper, Stack, Switch, Tab, Table,
    TableBody, TableCell, TableHead, TablePagination, TableRow, Tabs, TextField, Tooltip,
    Typography,
} from '@mui/material';

import {
    Add as AddIcon, CheckCircle as ApprovedIcon, Delete as DeleteIcon, Edit as EditIcon,
    EventAvailable as GenerateIcon, Paid as PaidIcon, Refresh as RefreshIcon, Undo as UndoIcon,
    Visibility as ViewIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import {
    ADJUSTMENT_CATEGORIES, MONTHS_AR, RUN_STATUS, adjustmentLabel, apiError, fmtDateTime, fmtDay,
    fmtNum, runStatusLabel, todayIso,
} from '../services/hrMeta';
import { SETTLEMENT_CHOICES, currencyLabel, currencySymbol, boxCurrency, isForeign, priced, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT } from '../services/money';
import { ConfirmDialog } from './HrEmployees';
import InlineError from '../components/InlineError';

interface RunRow {
    id: number; year: number; month: number; status: string; employeeCount: number;
    baseTotal: number; additionsTotal: number; deductionsTotal: number; netTotal: number;
    currency?: string | null; settlementCurrency?: string | null;
    cashBoxId?: number | null; cashBoxName?: string | null;
    createdAt?: string; approvedAt?: string | null; paidAt?: string | null; notes?: string | null;
}

interface RunItem {
    id: number; employeeId: number; employeeName: string; jobTitle?: string | null;
    baseSalary: number; additions: number; deductions: number; net: number;
    presentDays: number; absentDays: number; lateMinutes: number; overtimeMinutes: number;
    notes?: string | null;
}

interface RunAdjustment {
    id: number; employeeId: number; employeeName: string; type: string; category: string;
    amount: number; reason?: string; date: string; isAuto?: boolean;
}

interface AdjustmentRow {
    id: number; employeeId: number; employeeName: string; type: string; category: string;
    amount: number; reason?: string; date: string; payrollRunId?: number | null; createdAt?: string;
}

interface EmployeeLite { id: number; fullName: string; salaryCurrency?: string | null }
interface BoxLite { id: number; name: string; balance: number; currency?: string | null }

const emptyAdjustment = {
    employeeId: '', type: 'Addition', category: 'Bonus', amount: '', reason: '', date: todayIso(),
};

export default function HrPayroll() {
    const { hasPermission } = useAuth();
    const canManage = hasPermission('hr.payroll.manage');
    const canPay = hasPermission('hr.payroll.pay');

    const [tab, setTab] = useState(0);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [saving, setSaving] = useState(false);

    const now = new Date();
    const [employees, setEmployees] = useState<EmployeeLite[]>([]);

    // ===== المسيرات =====
    const [yearFilter, setYearFilter] = useState<string>(String(now.getFullYear()));
    const [runs, setRuns] = useState<RunRow[]>([]);
    const [runsLoading, setRunsLoading] = useState(true);

    const [generateOpen, setGenerateOpen] = useState(false);
    const [genForm, setGenForm] = useState({
        year: String(now.getFullYear()), month: String(now.getMonth() + 1),
        deductForAbsence: true, deductForLate: false, payOvertime: false, overtimeMultiplier: '1.25',
    });

    const [runDetail, setRunDetail] = useState<(RunRow & { items: RunItem[]; adjustments: RunAdjustment[] }) | null>(null);
    const [detailLoading, setDetailLoading] = useState(false);
    const [payFor, setPayFor] = useState<RunRow | null>(null);
    const [payBox, setPayBox] = useState('');
    const [boxes, setBoxes] = useState<BoxLite[]>([]);
    const [paySettlementCurrency, setPaySettlementCurrency] = useState('SYP');
    const [paySettlementRate, setPaySettlementRate] = useState('');
    const [payExchangeRate, setPayExchangeRate] = useState('');
    // الجيبُ المختار هو عملةُ التسوية عند الخادم، ومن يُرسل عملةً غيرَ عملةِ الصندوق
    // يُرفض بعد الضغط: فالشاشةُ تسألُ الصندوقَ لا الموظفَ حين يكون قد اختاره.
    const selectedPayBox = boxes.find((b) => String(b.id) === payBox);
    const payCurrency = (payFor?.currency || 'SYP').toUpperCase();
    const paySettleCur = selectedPayBox ? boxCurrency(selectedPayBox) : paySettlementCurrency;
    const { rate: settleRate } = useLatestRate(paySettleCur);
    const { rate: payDocRate } = useLatestRate(payCurrency);
    // راتبٌ بالدولار يُدفَعُ من جيبٍ بالليرة بسعرِ الدفترِ، لا بسعرٍ يكتبُهُ من يضغطُ
    // «صرف»: المستطيلُ للعرضِ إلا بيدٍ تسمّي رمزَ التسعيرِ.
    const maySetRate = useRateAuthority();
    const [confirm, setConfirm] = useState<{ title: string; message: string; runId: number; action: 'approve' | 'cancel' } | null>(null);

    // ===== الإضافات والخصومات =====
    const [adjustments, setAdjustments] = useState<AdjustmentRow[]>([]);
    const [adjTotal, setAdjTotal] = useState(0);
    const [adjPage, setAdjPage] = useState(0);
    const [adjRowsPerPage, setAdjRowsPerPage] = useState(50);
    const [adjSums, setAdjSums] = useState({ additions: 0, deductions: 0 });
    const [adjLoading, setAdjLoading] = useState(false);
    const [adjFilter, setAdjFilter] = useState({ employeeId: '', type: '', from: '', to: '', unassigned: false });
    const [adjOpen, setAdjOpen] = useState(false);
    const [adjEditing, setAdjEditing] = useState<AdjustmentRow | null>(null);
    const [adjForm, setAdjForm] = useState({ ...emptyAdjustment });
    const [confirmAdj, setConfirmAdj] = useState<AdjustmentRow | null>(null);

    const notify = (msg: string) => { setSuccess(msg); setError(''); };
    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 5000);
        return () => clearTimeout(t);
    }, [success]);

    // الحركةُ الرواتبيةُ بلا عملةٍ في صفِّها: الخادمُ يقرأُها بعملةِ راتبِ الموظف،
    // فالشاشةُ تُسمّي تلك العملةَ بدل أن تكتب «ل.س» تحت رقمٍ هو دولارٌ في البطاقة.
    const salaryCurrencyOf = (employeeId?: number | string | null) =>
        (employees.find((e) => String(e.id) === String(employeeId))?.salaryCurrency || 'SYP').toUpperCase();

    // المجموعُ عند الخادم جمعُ أرقامٍ كما كُتبت، فلا عملةَ في صفِّ الحركة: إن مزجت
    // التصفيةُ عاملَ ليرةٍ بعاملِ دولارٍ فلا اسمَ للناتج، وتسميتُه ليرةً كذبٌ في الميزان.
    const adjCurrencies = Array.from(new Set(adjustments.map((a) => salaryCurrencyOf(a.employeeId))));
    const adjMixed = adjCurrencies.length > 1;
    const adjCurrency = adjFilter.employeeId
        ? salaryCurrencyOf(adjFilter.employeeId)
        : (adjCurrencies[0] || 'SYP');

    const loadEmployees = useCallback(async () => {
        try {
            const res = await api.get('/hr/employees', { params: { pageSize: 200 } });
            setEmployees(res?.data?.data?.items ?? []);
            noteRead('الموظفون');
        } catch (err) {
            // فارغٌ هنا يعني رواتبَ صفرٌ في كشفٍ يُعتمَدُ: الفرقُ بين «لا موظفَ» و«لم
            // تصلِ القائمةُ» قرارٌ إداريٌّ، فلا يُترَكُ صمتاً.
            noteUnread('الموظفون', err);
            setEmployees([]);
        }
    }, []);

    const loadRuns = useCallback(async () => {
        setRunsLoading(true);
        try {
            const res = await api.get('/hr/payroll', {
                params: { year: yearFilter ? Number(yearFilter) : undefined, pageSize: 36 },
            });
            setRuns(res?.data?.data ?? []);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل المسيرات'));
        } finally {
            setRunsLoading(false);
        }
    }, [yearFilter]);

    const loadAdjustments = useCallback(async () => {
        setAdjLoading(true);
        try {
            const res = await api.get('/hr/payroll/adjustments', {
                params: {
                    employeeId: adjFilter.employeeId ? Number(adjFilter.employeeId) : undefined,
                    type: adjFilter.type || undefined,
                    from: adjFilter.from || undefined,
                    to: adjFilter.to || undefined,
                    unassigned: adjFilter.unassigned ? true : undefined,
                    page: adjPage + 1,
                    pageSize: adjRowsPerPage,
                },
            });
            const data = res?.data?.data ?? {};
            setAdjustments(data.items ?? []);
            setAdjTotal(data.total ?? 0);
            setAdjSums(data.sums ?? { additions: 0, deductions: 0 });
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الإضافات والخصومات'));
        } finally {
            setAdjLoading(false);
        }
    }, [adjFilter, adjPage, adjRowsPerPage]);

    useEffect(() => { loadEmployees(); }, [loadEmployees]);
    useEffect(() => { loadRuns(); }, [loadRuns]);
    useEffect(() => { if (tab === 1) loadAdjustments(); }, [tab, loadAdjustments]);

    const years = useMemo(() => {
        const current = new Date().getFullYear();
        return Array.from({ length: 6 }, (_, i) => current - i);
    }, []);

    const openRun = async (id: number) => {
        setDetailLoading(true);
        try {
            const res = await api.get(`/hr/payroll/${id}`);
            setRunDetail(res?.data?.data ?? null);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل تفاصيل المسير'));
        } finally {
            setDetailLoading(false);
        }
    };

    const generate = async () => {
        setSaving(true);
        try {
            const res = await api.post('/hr/payroll/generate', {
                year: Number(genForm.year),
                month: Number(genForm.month),
                deductForAbsence: genForm.deductForAbsence,
                deductForLate: genForm.deductForLate,
                payOvertime: genForm.payOvertime,
                overtimeMultiplier: Number(genForm.overtimeMultiplier) || 1,
            });
            notify(res?.data?.message || 'تم توليد المسير');
            setGenerateOpen(false);
            setYearFilter(genForm.year);
            await loadRuns();
            if (runDetail) await openRun(runDetail.id);
        } catch (e: any) {
            setError(apiError(e, 'فشل توليد المسير'));
        } finally {
            setSaving(false);
        }
    };

    const runAction = async (runId: number, action: 'approve' | 'cancel') => {
        try {
            const res = await api.post(`/hr/payroll/${runId}/${action}`);
            notify(res?.data?.message || 'تم');
            setConfirm(null);
            await loadRuns();
            if (runDetail?.id === runId) await openRun(runId);
        } catch (e: any) {
            setError(apiError(e, 'فشلت العملية'));
            setConfirm(null);
        }
    };

    const openPay = async (run: RunRow) => {
        setPayFor(run);
        setPayBox('');
        setPaySettlementCurrency('SYP');
        setPaySettlementRate('');
        setPayExchangeRate('');
        try {
            const res = await api.get('/hr/payroll/cashboxes');
            const list = res?.data?.data ?? [];
            setBoxes(list);
            // الرصيدُ يُقارَن برصيدِ عمله، لا برصيدٍ آخر: صندوقٌ ليرِيٌّ وافٍ لا يفي
            // بمسيرٍ دولاري، والواجهةُ التي تُوهم خلاف ذلك تُدخل الموظفَ رفضَ الخادم.
            const runCurrency = (run.currency || 'SYP').toUpperCase();
            const fits = (b: BoxLite) => Number(b.balance) >= Number(run.netTotal);
            const sameCur = (b: BoxLite) => boxCurrency(b) === runCurrency;
            const chosen = list.find((b: BoxLite) => sameCur(b) && fits(b))
                ?? list.find((b: BoxLite) => sameCur(b))
                ?? list.find(fits);
            if (chosen) setPayBox(String(chosen.id));
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الصناديق'));
            setBoxes([]);
        }
    };

    const payRun = async () => {
        if (!payFor || !payBox) { setError('اختر صندوق الصرف'); return; }
        setSaving(true);
        try {
            const res = await api.post(`/hr/payroll/${payFor.id}/pay`, {
                cashBoxId: Number(payBox),
                settlementCurrency: paySettleCur || null,
                exchangeRate: Number(payExchangeRate) || null,
                settlementRate: Number(paySettlementRate) || null,
            });
            notify(res?.data?.message || 'تم صرف الرواتب');
            setPayFor(null);
            await loadRuns();
        } catch (e: any) {
            setError(apiError(e, 'فشل الصرف'));
        } finally {
            setSaving(false);
        }
    };

    const openAdjustmentCreate = () => {
        setAdjEditing(null);
        setAdjForm({ ...emptyAdjustment, date: todayIso(), employeeId: adjFilter.employeeId || '' });
        setAdjOpen(true);
    };

    const openAdjustmentEdit = (a: AdjustmentRow) => {
        setAdjEditing(a);
        setAdjForm({
            employeeId: String(a.employeeId),
            type: a.type,
            category: a.category || 'Other',
            amount: String(a.amount ?? ''),
            reason: a.reason || '',
            date: fmtDay(a.date),
        });
        setAdjOpen(true);
    };

    const saveAdjustment = async () => {
        if (!adjForm.employeeId) { setError('اختر الموظف'); return; }
        if (!adjForm.reason.trim()) { setError('السبب مطلوب — الخصم والإضافي بلا سبب مرفوضان'); return; }
        if (!(Number(adjForm.amount) > 0)) { setError('المبلغ يجب أن يكون أكبر من صفر'); return; }
        setSaving(true);
        try {
            const body = {
                employeeId: Number(adjForm.employeeId),
                type: adjForm.type,
                category: adjForm.category,
                amount: Number(adjForm.amount),
                reason: adjForm.reason.trim(),
                date: adjForm.date,
            };
            const res = adjEditing
                ? await api.put(`/hr/payroll/adjustments/${adjEditing.id}`, body)
                : await api.post('/hr/payroll/adjustments', body);
            notify(res?.data?.message || 'تم حفظ الحركة');
            setAdjOpen(false);
            await loadAdjustments();
            if (runDetail) await openRun(runDetail.id);
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ الحركة'));
        } finally {
            setSaving(false);
        }
    };

    const deleteAdjustment = async () => {
        if (!confirmAdj) return;
        try {
            await api.delete(`/hr/payroll/adjustments/${confirmAdj.id}`);
            notify('تم حذف الحركة');
            setConfirmAdj(null);
            await loadAdjustments();
        } catch (e: any) {
            setError(apiError(e, 'فشل حذف الحركة'));
            setConfirmAdj(null);
        }
    };

    // عملةُ المسير تُقرأ من الخادم لا تُخمَّن: مسيرُ دولارٍ لا يُقارَن صافيه برصيدٍ ليرِيّ،
    // فالفرقُ بين العملتين سعرُ صرفٍ يحسبه الدفتر لحظةَ الصرف لا هذه الشاشة.
    const paySameCurrency = !selectedPayBox || boxCurrency(selectedPayBox) === payCurrency;
    const payShortfall = payFor && selectedPayBox && paySameCurrency
        ? Number(payFor.netTotal) - Number(selectedPayBox.balance)
        : 0;

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1320, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>مسير الرواتب</Typography>
                <Chip size="small" label={`${runs.length} مسير`} />
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<RefreshIcon />}
                    onClick={() => { loadRuns(); if (tab === 1) loadAdjustments(); }}>تحديث</Button>
                {canManage && tab === 0 && (
                    <Button variant="contained" startIcon={<GenerateIcon />} onClick={() => setGenerateOpen(true)}>
                        توليد مسير
                    </Button>
                )}
                {canManage && tab === 1 && (
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openAdjustmentCreate}>
                        حركة جديدة
                    </Button>
                )}
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label="المسيرات الشهرية" />
                <Tab label="الإضافات والخصومات" />
            </Tabs>

            {/* ================= المسيرات ================= */}
            {tab === 0 && (
                <>
                    <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                        <Stack direction="row" spacing={2} alignItems="center">
                            <TextField size="small" select label="السنة" value={yearFilter} sx={{ minWidth: 130 }}
                                onChange={(e) => setYearFilter(e.target.value)}>
                                <MenuItem value="">كل السنوات</MenuItem>
                                {years.map((y) => <MenuItem key={y} value={String(y)}>{y}</MenuItem>)}
                            </TextField>
                            <Typography variant="caption" color="text.secondary">
                                التوليد يعيد حساب المسودة فقط، ولا يمس مسيراً معتمداً أو مدفوعاً.
                            </Typography>
                        </Stack>
                    </Paper>

                    <Paper variant="outlined">
                        {runsLoading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <Table size="small">
                                <TableHead>
                                    <TableRow>
                                        <TableCell>الشهر</TableCell>
                                        <TableCell align="center">الموظفون</TableCell>
                                        <TableCell align="right">الرواتب الأساسية</TableCell>
                                        <TableCell align="right">إضافات</TableCell>
                                        <TableCell align="right">خصومات</TableCell>
                                        <TableCell align="right">الصافي</TableCell>
                                        <TableCell align="center">الحالة</TableCell>
                                        <TableCell>الصندوق</TableCell>
                                        <TableCell align="center">إجراءات</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {runs.length === 0 && (
                                        <TableRow>
                                            <TableCell colSpan={9} align="center">
                                                <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                    لا مسيرات — احسب الدوام من صفحة الموظفين ثم ولّد مسير الشهر
                                                </Typography>
                                            </TableCell>
                                        </TableRow>
                                    )}
                                    {runs.map((r) => (
                                        <TableRow key={r.id} hover>
                                            <TableCell>
                                                <Typography variant="body2" fontWeight={700}>
                                                    {MONTHS_AR[r.month - 1]} {r.year}
                                                </Typography>
                                                <Typography variant="caption" color="text.secondary" display="block">
                                                    {r.paidAt ? `صرف ${fmtDateTime(r.paidAt)}`
                                                        : r.approvedAt ? `اعتمد ${fmtDateTime(r.approvedAt)}`
                                                            : `أنشئ ${fmtDateTime(r.createdAt)}`}
                                                </Typography>
                                            </TableCell>
                                            <TableCell align="center">{r.employeeCount}</TableCell>
                                            <TableCell align="right">{priced(r.baseTotal, r.currency)}</TableCell>
                                            <TableCell align="right">
                                                <Typography variant="body2" color="success.main">{fmtNum(r.additionsTotal)}</Typography>
                                            </TableCell>
                                            <TableCell align="right">
                                                <Typography variant="body2" color="error.main">{fmtNum(r.deductionsTotal)}</Typography>
                                            </TableCell>
                                            <TableCell align="right">
                                                <Typography variant="body2" fontWeight={800}>{priced(r.netTotal, r.currency)}</Typography>
                                            </TableCell>
                                            <TableCell align="center">
                                                <Chip size="small" color={RUN_STATUS[r.status]?.tone as any || 'default'}
                                                    label={runStatusLabel(r.status)} />
                                            </TableCell>
                                            <TableCell>{r.cashBoxName || '—'}</TableCell>
                                            <TableCell align="center">
                                                <Stack direction="row" spacing={0.5} justifyContent="center">
                                                    <Tooltip title="تفاصيل المسير">
                                                        <IconButton size="small" onClick={() => openRun(r.id)}><ViewIcon fontSize="small" /></IconButton>
                                                    </Tooltip>
                                                    {canManage && r.status === 'Draft' && (
                                                        <Tooltip title="اعتماد">
                                                            <IconButton size="small" color="primary"
                                                                onClick={() => setConfirm({
                                                                    runId: r.id, action: 'approve', title: 'اعتماد المسير',
                                                                    message: `بعد الاعتماد لا يمكن إعادة توليد مسير ${MONTHS_AR[r.month - 1]} ${r.year}، ولا تعديل أيام دوامه من المسيرات.`,
                                                                })}>
                                                                <ApprovedIcon fontSize="small" />
                                                            </IconButton>
                                                        </Tooltip>
                                                    )}
                                                    {canPay && r.status === 'Approved' && (
                                                        <Tooltip title="صرف من صندوق">
                                                            <IconButton size="small" color="success" onClick={() => openPay(r)}>
                                                                <PaidIcon fontSize="small" />
                                                            </IconButton>
                                                        </Tooltip>
                                                    )}
                                                    {canManage && r.status !== 'Paid' && r.status !== 'Cancelled' && (
                                                        <Tooltip title="إلغاء">
                                                            <IconButton size="small" color="error"
                                                                onClick={() => setConfirm({
                                                                    runId: r.id, action: 'cancel', title: 'إلغاء المسير',
                                                                    message: `تُلغى أسطر ${MONTHS_AR[r.month - 1]} ${r.year} وتعود حركات الموظفين غير موزّعة، فيمكن توليد المسير من جديد.`,
                                                                })}>
                                                                <UndoIcon fontSize="small" />
                                                            </IconButton>
                                                        </Tooltip>
                                                    )}
                                                </Stack>
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        )}
                    </Paper>
                </>
            )}

            {/* ================= الإضافات والخصومات ================= */}
            {tab === 1 && (
                <>
                    <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                        <Grid container spacing={2} alignItems="center">
                            <Grid item xs={12} sm={3}>
                                <TextField fullWidth select size="small" label="الموظف" value={adjFilter.employeeId}
                                    onChange={(e) => { setAdjFilter({ ...adjFilter, employeeId: e.target.value }); setAdjPage(0); }}>
                                    <MenuItem value="">كل الموظفين</MenuItem>
                                    {employees.map((emp) => (
                                    <MenuItem key={emp.id} value={String(emp.id)}>
                                        {emp.fullName}{isForeign(salaryCurrencyOf(emp.id)) ? ` — ${currencySymbol(salaryCurrencyOf(emp.id))}` : ''}
                                    </MenuItem>
                                ))}
                                </TextField>
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth select size="small" label="النوع" value={adjFilter.type}
                                    onChange={(e) => { setAdjFilter({ ...adjFilter, type: e.target.value }); setAdjPage(0); }}>
                                    <MenuItem value="">الكل</MenuItem>
                                    <MenuItem value="Addition">إضافة</MenuItem>
                                    <MenuItem value="Deduction">خصم</MenuItem>
                                </TextField>
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="من" InputLabelProps={{ shrink: true }}
                                    value={adjFilter.from}
                                    onChange={(e) => { setAdjFilter({ ...adjFilter, from: e.target.value }); setAdjPage(0); }} />
                            </Grid>
                            <Grid item xs={6} sm={2}>
                                <TextField fullWidth size="small" type="date" label="إلى" InputLabelProps={{ shrink: true }}
                                    value={adjFilter.to}
                                    onChange={(e) => { setAdjFilter({ ...adjFilter, to: e.target.value }); setAdjPage(0); }} />
                            </Grid>
                            <Grid item xs={6} sm={3}>
                                <FormControlLabel
                                    control={<Switch checked={adjFilter.unassigned}
                                        onChange={(e) => { setAdjFilter({ ...adjFilter, unassigned: e.target.checked }); setAdjPage(0); }} />}
                                    label="خارج المسيرات فقط"
                                />
                            </Grid>
                            <Grid item xs={12}>
                                <Stack direction="row" spacing={1}>
                                    <Chip size="small" color="success"
                                        label={adjMixed ? `إضافات: ${fmtNum(adjSums.additions)} — عملاتٌ مختلفة`
                                            : `إضافات: ${priced(adjSums.additions, adjCurrency)}`} />
                                    <Chip size="small" color="error"
                                        label={adjMixed ? `خصومات: ${fmtNum(adjSums.deductions)} — عملاتٌ مختلفة`
                                            : `خصومات: ${priced(adjSums.deductions, adjCurrency)}`} />
                                    <Chip size="small" variant="outlined" label={`${adjTotal} حركة`} />
                                </Stack>
                            </Grid>
                        </Grid>
                    </Paper>

                    <Paper variant="outlined">
                        {adjLoading ? (
                            <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                        ) : (
                            <>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>التاريخ</TableCell>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell align="center">النوع</TableCell>
                                            <TableCell>التصنيف</TableCell>
                                            <TableCell align="right">المبلغ</TableCell>
                                            <TableCell>السبب</TableCell>
                                            <TableCell align="center">المسير</TableCell>
                                            {canManage && <TableCell align="center">إجراءات</TableCell>}
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {adjustments.length === 0 && (
                                            <TableRow>
                                                <TableCell colSpan={canManage ? 8 : 7} align="center">
                                                    <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                        لا حركات مطابقة — الحركة التي تُضاف لشهر مسيرُه مسودة تُدخل فيه فوراً
                                                    </Typography>
                                                </TableCell>
                                            </TableRow>
                                        )}
                                        {adjustments.map((a) => (
                                            <TableRow key={a.id} hover>
                                                <TableCell sx={{ direction: 'ltr' }}>{fmtDay(a.date)}</TableCell>
                                                <TableCell>{a.employeeName}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={a.type === 'Addition' ? 'success' : 'error'}
                                                        label={a.type === 'Addition' ? 'إضافة' : 'خصم'} />
                                                </TableCell>
                                                <TableCell>{adjustmentLabel(a.category)}</TableCell>
                                                <TableCell align="right">{priced(a.amount, salaryCurrencyOf(a.employeeId))}</TableCell>
                                                <TableCell>{a.reason || '—'}</TableCell>
                                                <TableCell align="center">
                                                    <Typography variant="caption">
                                                        {a.payrollRunId ? `#${a.payrollRunId}` : 'غير موزّعة'}
                                                    </Typography>
                                                </TableCell>
                                                {canManage && (
                                                    <TableCell align="center">
                                                        <Stack direction="row" spacing={0.5} justifyContent="center">
                                                            <Tooltip title="تعديل">
                                                                <IconButton size="small" onClick={() => openAdjustmentEdit(a)}>
                                                                    <EditIcon fontSize="small" />
                                                                </IconButton>
                                                            </Tooltip>
                                                            <Tooltip title="حذف">
                                                                <IconButton size="small" color="error" onClick={() => setConfirmAdj(a)}>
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
                                    component="div" count={adjTotal}
                                    rowsPerPageOptions={[25, 50, 100, 250]} rowsPerPage={adjRowsPerPage} page={adjPage}
                                    onPageChange={(_, p) => setAdjPage(p)}
                                    onRowsPerPageChange={(e) => { setAdjRowsPerPage(parseInt(e.target.value, 10)); setAdjPage(0); }}
                                    labelRowsPerPage="عدد الصفوف:"
                                />
                            </>
                        )}
                    </Paper>
                </>
            )}

            {/* ===== توليد مسير ===== */}
            <Dialog open={generateOpen} onClose={() => setGenerateOpen(false)} maxWidth="xs" fullWidth>
                <DialogTitle>توليد مسير رواتب</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={6}>
                            <TextField fullWidth size="small" select label="الشهر" value={genForm.month}
                                onChange={(e) => setGenForm({ ...genForm, month: e.target.value })}>
                                {MONTHS_AR.map((m, i) => <MenuItem key={m} value={String(i + 1)}>{m}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth size="small" select label="السنة" value={genForm.year}
                                onChange={(e) => setGenForm({ ...genForm, year: e.target.value })}>
                                {years.map((y) => <MenuItem key={y} value={String(y)}>{y}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" type="number" label="معامل الساعة الإضافية"
                                inputProps={{ min: 1, max: 3, step: 0.05 }}
                                value={genForm.overtimeMultiplier}
                                onChange={(e) => setGenForm({ ...genForm, overtimeMultiplier: e.target.value })}
                                helperText="1 = مثل الأجر العادي، 1.25 = ربع زيادة" />
                        </Grid>
                        <Grid item xs={12}>
                            <FormControlLabel
                                control={<Switch checked={genForm.deductForAbsence}
                                    onChange={(e) => setGenForm({ ...genForm, deductForAbsence: e.target.checked })} />}
                                label="خصم أيام الغياب (راتب يومي × أيام الغياب)"
                            />
                            <FormControlLabel
                                control={<Switch checked={genForm.deductForLate}
                                    onChange={(e) => setGenForm({ ...genForm, deductForLate: e.target.checked })} />}
                                label="خصم دقائق التأخير (أجر ساعي × دقائق)"
                            />
                            <FormControlLabel
                                control={<Switch checked={genForm.payOvertime}
                                    onChange={(e) => setGenForm({ ...genForm, payOvertime: e.target.checked })} />}
                                label="دفع ساعات إضافية على أيام الدوام"
                            />
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info">
                                حساب الراتب: اليومي = الأساسي ÷ 30، والساعي = اليومي ÷ 8. أي مسير معتمد أو مدفوع
                                لهذا الشهر يمنع التوليد حتى يُلغى.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setGenerateOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={generate} disabled={saving}>
                        {saving ? 'جارٍ الحساب…' : 'توليد'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== تفاصيل المسير ===== */}
            <Dialog open={!!runDetail} onClose={() => setRunDetail(null)} maxWidth="lg" fullWidth fullScreen={false}>
                <DialogTitle>
                    {runDetail ? `مسير ${MONTHS_AR[runDetail.month - 1]} ${runDetail.year}` : ''}
                    {runDetail && (
                        <Chip size="small" sx={{ mr: 1 }} color={RUN_STATUS[runDetail.status]?.tone as any || 'default'}
                            label={runStatusLabel(runDetail.status)} />
                    )}
                </DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    {detailLoading ? (
                        <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                    ) : runDetail && (
                        <>
                            <Grid container spacing={2} sx={{ mb: 2 }}>
                                <Grid item xs={6} sm={3}>
                                    <Summary label="الموظفون" value={String(runDetail.employeeCount)} />
                                </Grid>
                                <Grid item xs={6} sm={3}>
                                    <Summary label="الأساسي" value={priced(runDetail.baseTotal, runDetail.currency)} />
                                </Grid>
                                <Grid item xs={6} sm={3}>
                                    <Summary label="الإضافات" value={priced(runDetail.additionsTotal, runDetail.currency)} />
                                </Grid>
                                <Grid item xs={6} sm={3}>
                                    <Summary label="الخصومات" value={priced(runDetail.deductionsTotal, runDetail.currency)} />
                                </Grid>
                                <Grid item xs={12} sm={4}>
                                    <Summary label="الصافي" value={priced(runDetail.netTotal, runDetail.currency)} strong />
                                </Grid>
                                <Grid item xs={12} sm={8}>
                                    <Summary label="التاريخ"
                                        value={`أنشئ ${fmtDay(runDetail.createdAt)}${runDetail.approvedAt ? ` · اعتمد ${fmtDay(runDetail.approvedAt)}` : ''}${runDetail.paidAt ? ` · صرف ${fmtDay(runDetail.paidAt)}` : ''}`} />
                                </Grid>
                            </Grid>

                            {/* المسيرُ كلُّه بعملةٍ واحدة (الخادمُ يرفضُ مزجَ الليرةِ بالدولار
                                في صافٍ واحد)، فتُسمّى مرةً واحدةً فوق الجدولين. */}
                            <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mb: 1 }}>
                                {`الأرقامُ في هذا المسير بـ${currencyLabel(runDetail.currency)} — الأساسي والإضافات والخصومات والصافي.`}
                            </Typography>

                            <Table size="small">
                                <TableHead>
                                    <TableRow>
                                        <TableCell>الموظف</TableCell>
                                        <TableCell align="right">أساسي</TableCell>
                                        <TableCell align="right">إضافات</TableCell>
                                        <TableCell align="right">خصومات</TableCell>
                                        <TableCell align="right">الصافي</TableCell>
                                        <TableCell align="center">حضور</TableCell>
                                        <TableCell align="center">غياب</TableCell>
                                        <TableCell align="center">تأخير</TableCell>
                                        <TableCell align="center">إضافي</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {runDetail.items.map((i) => (
                                        <TableRow key={i.id} hover>
                                            <TableCell>
                                                <Typography variant="body2" fontWeight={700}>{i.employeeName}</Typography>
                                                <Typography variant="caption" color="text.secondary" display="block">{i.jobTitle || '—'}</Typography>
                                            </TableCell>
                                            <TableCell align="right">{fmtNum(i.baseSalary)}</TableCell>
                                            <TableCell align="right">{fmtNum(i.additions)}</TableCell>
                                            <TableCell align="right">{fmtNum(i.deductions)}</TableCell>
                                            <TableCell align="right">
                                                <Typography variant="body2" fontWeight={800}>{fmtNum(i.net)}</Typography>
                                            </TableCell>
                                            <TableCell align="center">{i.presentDays}</TableCell>
                                            <TableCell align="center">{i.absentDays}</TableCell>
                                            <TableCell align="center">{i.lateMinutes}د</TableCell>
                                            <TableCell align="center">{i.overtimeMinutes}د</TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>

                            <Divider sx={{ my: 2 }} />
                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>
                                حركات هذا المسير ({runDetail.adjustments.length})
                            </Typography>
                            {runDetail.adjustments.length === 0 ? (
                                <Typography variant="body2" color="text.secondary">بلا حركات يدوية — الخصومات هنا تلقائية من الدوام</Typography>
                            ) : (
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell align="center">النوع</TableCell>
                                            <TableCell>التصنيف</TableCell>
                                            <TableCell align="right">المبلغ</TableCell>
                                            <TableCell>السبب</TableCell>
                                            <TableCell align="center">مصدرها</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {runDetail.adjustments.map((a) => (
                                            <TableRow key={a.id}>
                                                <TableCell>{a.employeeName}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" color={a.type === 'Addition' ? 'success' : 'error'}
                                                        label={a.type === 'Addition' ? 'إضافة' : 'خصم'} />
                                                </TableCell>
                                                <TableCell>{adjustmentLabel(a.category)}</TableCell>
                                                <TableCell align="right">{fmtNum(a.amount)}</TableCell>
                                                <TableCell>{a.reason || '—'}</TableCell>
                                                <TableCell align="center">
                                                    <Typography variant="caption">
                                                        {a.isAuto ? 'من الدوام' : 'إدخال موظف'}
                                                    </Typography>
                                                </TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Box sx={{ flexGrow: 1, textAlign: 'right' }}>
                        {canManage && runDetail?.status === 'Draft' && (
                            <Button size="small" startIcon={<GenerateIcon />}
                                onClick={() => {
                                    setGenForm({
                                        ...genForm,
                                        year: String(runDetail.year), month: String(runDetail.month),
                                    });
                                    setGenerateOpen(true);
                                }}>
                                إعادة التوليد
                            </Button>
                        )}
                    </Box>
                    {canManage && runDetail?.status === 'Draft' && (
                        <Button color="primary" onClick={() => setConfirm({
                            runId: runDetail.id, action: 'approve', title: 'اعتماد المسير',
                            message: `لن يمكن توليد ${MONTHS_AR[runDetail.month - 1]} ${runDetail.year} بعد الاعتماد. تأكد من الأرقام أولاً.`,
                        })}>
                            اعتماد
                        </Button>
                    )}
                    {canPay && runDetail?.status === 'Approved' && (
                        <Button variant="contained" color="success" onClick={() => { openPay(runDetail); }}>
                            صرف من صندوق
                        </Button>
                    )}
                    {canManage && runDetail && runDetail.status !== 'Paid' && runDetail.status !== 'Cancelled' && (
                        <Button color="error" onClick={() => setConfirm({
                            runId: runDetail.id, action: 'cancel', title: 'إلغاء المسير',
                            message: 'تُلغى الأسطر وتعود الحركات غير موزّعة فيمكن التوليد من جديد.',
                        })}>
                            إلغاء المسير
                        </Button>
                    )}
                    <Button onClick={() => setRunDetail(null)}>إغلاق</Button>
                </DialogActions>
            </Dialog>

            {/* ===== صرف ===== */}
            <Dialog open={!!payFor} onClose={() => setPayFor(null)} maxWidth="sm" fullWidth>
                <DialogTitle>صرف رواتب {payFor ? `${MONTHS_AR[payFor.month - 1]} ${payFor.year}` : ''}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Stack spacing={2}>
                        <Typography variant="body2">
                            تخرج حركة واحدة لكل موظف من الصندوق المختار، وتُرحَّل تلقائياً إلى دفتر القيد المزدوج
                            على حساب مصروف الرواتب (5301) مقابل الصندوق.
                        </Typography>
                        <TextField fullWidth select size="small" label="صندوق الصرف" value={payBox}
                            onChange={(e) => setPayBox(e.target.value)}>
                            {boxes.length === 0 && <MenuItem value="" disabled>لا صناديق مفعّلة</MenuItem>}
                            {boxes.map((b) => (
                                <MenuItem key={b.id} value={String(b.id)}>
                                    {b.name} — {currencyLabel(boxCurrency(b))} · {priced(b.balance, b.currency)}
                                </MenuItem>
                            ))}
                        </TextField>
                        {isForeign(payCurrency) && (
                            <Grid container spacing={2}>
                                <Grid item xs={6}>
                                    <TextField fullWidth size="small" type="number"
                                        label={`سعر ${currencySymbol(payCurrency)} في الدفتر`} value={payExchangeRate}
                                        disabled={!maySetRate}
                                        onChange={(e) => setPayExchangeRate(e.target.value)}
                                        placeholder={payDocRate ? String(payDocRate) : ''}
                                        helperText={maySetRate
                                          ? (payDocRate ? 'من آخر سعرٍ مسجَّل — يُبقي الدفترُ عليه لحظة الصرف' : 'لا سعرٌ مسجَّل — أدخله وإلا رُفض الصرف')
                                          : (payDocRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
                                </Grid>
                            </Grid>
                        )}
                        {(() => {
                            // التسويةُ تُطلب حين لا يطابق الجيبُ عملةَ المسير، لا حين لا يطابق الدولار:
                            // مسيرٌ ليرِيٌّ من صندوقِ دولارٍ تسويةٌ أيضاً، وعكسُها يقيّم الليرةَ بدولار.
                            // ومع صندوقٍ مختارٍ تكون التسويةُ بعملةِ الصندوق نفسه — لا سؤالَ هنا.
                            const needsSettle = paySettleCur !== payCurrency;
                            return needsSettle ? (
                                <Grid container spacing={2} alignItems="center">
                                    {!selectedPayBox && (
                                        <Grid item xs={6}>
                                            <TextField fullWidth size="small" select label="تسوية بـ" value={paySettlementCurrency}
                                                onChange={(e) => { setPaySettlementCurrency(e.target.value); setPaySettlementRate(''); }}>
                                                {SETTLEMENT_CHOICES.map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
                                            </TextField>
                                        </Grid>
                                    )}
                                    {isForeign(paySettleCur) && (
                                        <Grid item xs={6}>
                                            <TextField fullWidth size="small" type="number" label="سعر التسوية" value={paySettlementRate}
                                                disabled={!maySetRate}
                                                onChange={(e) => setPaySettlementRate(e.target.value)}
                                                placeholder={settleRate ? String(settleRate) : ''}
                                                helperText={maySetRate
                                                  ? (settleRate ? 'من آخر سعرٍ مسجَّل' : 'لا سعرٌ مسجَّل')
                                                  : (settleRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
                                        </Grid>
                                    )}
                                </Grid>
                            ) : null;
                        })()}
                        <Summary label={`الصافي المطلوب (${currencySymbol(payCurrency)})`}
                            value={priced(payFor?.netTotal, payCurrency)} strong />
                        {payShortfall > 0 && (
                            <Alert severity="warning">
                                رصيد الصندوق أقل من الصافي بمقدار {priced(payShortfall, payCurrency)} — اشحن الصندوق أولاً
                                من صفحة الصناديق، وإلا رُفضت الحركة.
                            </Alert>
                        )}
                        {!paySameCurrency && selectedPayBox && (
                            <Alert severity="info">
                                {`الصندوقُ بـ${currencyLabel(boxCurrency(selectedPayBox))} والمسيرُ بـ${currencyLabel(payCurrency)}: `
                                    + 'يُقيَّم الصرفُ بسعرِ يومِه في الدفتر، فلا تُقارَن الرصيدُ بالصافي هنا.'}
                            </Alert>
                        )}
                        {paySameCurrency && payShortfall <= 0 && selectedPayBox && (
                            <Alert severity="info">
                                يبقى في الصندوق بعد الصرف {priced(Number(selectedPayBox.balance) - Number(payFor?.netTotal || 0), selectedPayBox.currency)}.
                            </Alert>
                        )}
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setPayFor(null)}>إلغاء</Button>
                    <Button variant="contained" color="success" onClick={payRun} disabled={saving || !payBox}>
                        {saving ? 'جارٍ الصرف…' : 'تأكيد الصرف'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== حركة إضافة/خصم ===== */}
            <Dialog open={adjOpen} onClose={() => setAdjOpen(false)} maxWidth="xs" fullWidth>
                <DialogTitle>{adjEditing ? 'تعديل حركة' : 'إضافة أو خصم'}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12}>
                            <TextField fullWidth required select size="small" label="الموظف" value={adjForm.employeeId}
                                onChange={(e) => setAdjForm({ ...adjForm, employeeId: e.target.value })}>
                                <MenuItem value="" disabled>اختر الموظف</MenuItem>
                                {employees.map((emp) => (
                                    <MenuItem key={emp.id} value={String(emp.id)}>
                                        {emp.fullName}{isForeign(salaryCurrencyOf(emp.id)) ? ` — ${currencySymbol(salaryCurrencyOf(emp.id))}` : ''}
                                    </MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth required select size="small" label="النوع" value={adjForm.type}
                                onChange={(e) => setAdjForm({ ...adjForm, type: e.target.value })}>
                                <MenuItem value="Addition">إضافة</MenuItem>
                                <MenuItem value="Deduction">خصم</MenuItem>
                            </TextField>
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth select size="small" label="التصنيف" value={adjForm.category}
                                onChange={(e) => setAdjForm({ ...adjForm, category: e.target.value })}>
                                {ADJUSTMENT_CATEGORIES.map((c) => (
                                    <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth required size="small" type="number"
                                label={`المبلغ (${currencySymbol(salaryCurrencyOf(adjForm.employeeId))})`}
                                inputProps={{ min: 0.01, step: isForeign(salaryCurrencyOf(adjForm.employeeId)) ? 1 : 100 }}
                                helperText="يُقرأ بعملةِ راتبِ الموظف — لا عملةَ تُرسلُ مع الحركة"
                                value={adjForm.amount} onChange={(e) => setAdjForm({ ...adjForm, amount: e.target.value })} />
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth size="small" type="date" label="التاريخ" InputLabelProps={{ shrink: true }}
                                value={adjForm.date} onChange={(e) => setAdjForm({ ...adjForm, date: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth required size="small" label="السبب" value={adjForm.reason}
                                onChange={(e) => setAdjForm({ ...adjForm, reason: e.target.value })}
                                inputProps={{ maxLength: 250 }}
                                helperText="السبب إلزامي — يبقى ظاهراً في المسير وسجل التدقيق" />
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info">
                                الحركة بتاريخ داخل شهر مسيرُه مسودة تُضاف إليه وتُعاد حسابته فوراً. غير ذلك تبقى
                                غير موزّعة حتى يُولّد مسير الشهر.
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setAdjOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={saveAdjustment} disabled={saving || !canManage}>حفظ</Button>
                </DialogActions>
            </Dialog>

            <ConfirmDialog
                open={!!confirm}
                title={confirm?.title || ''}
                message={confirm?.message || ''}
                onCancel={() => setConfirm(null)}
                onConfirm={() => confirm && runAction(confirm.runId, confirm.action)}
            />
            <ConfirmDialog
                open={!!confirmAdj}
                title="حذف الحركة"
                message={`ستُحذف ${confirmAdj ? (confirmAdj.type === 'Addition' ? 'إضافة' : 'خصم') : ''} ${priced(confirmAdj?.amount, salaryCurrencyOf(confirmAdj?.employeeId))} عن ${confirmAdj?.employeeName || ''}. إن كانت ضمن مسودة فسيُعاد حساب المسير.`}
                onCancel={() => setConfirmAdj(null)}
                onConfirm={deleteAdjustment}
            />
        </Box>
    );
}

function Summary({ label, value, strong }: { label: string; value: string; strong?: boolean }) {
    return (
        <Box>
            <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
            <Typography variant={strong ? 'h6' : 'body2'} fontWeight={strong ? 800 : 600}>{value}</Typography>
        </Box>
    );
}
