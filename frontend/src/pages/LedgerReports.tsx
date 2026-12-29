import { useCallback, useEffect, useRef, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Grid, Paper, Stack, Tab, Table,
    TableBody, TableCell, TableContainer, TableHead, TablePagination, TableRow,
    Tabs, TextField, Tooltip, Typography, alpha, useTheme,
} from '@mui/material';
import { Print as PrintIcon, Refresh as RefreshIcon } from '@mui/icons-material';
import api from '../services/api';
import { lira } from '../services/money';
import { printNode, type PaperWidth } from '../services/printing';

const toInputDate = (d: Date) => {
    const pad = (n: number) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
};

const typeLabels: Record<string, string> = {
    Asset: 'أصول', Liability: 'خصوم', Equity: 'حقوق ملكية',
    Revenue: 'إيرادات', Expense: 'مصروفات', Cost: 'تكاليف',
};

interface TrialRow {
    code: string;
    name: string;
    type: string;
    totalDebit: number;
    totalCredit: number;
    debit: number;
    credit: number;
    balance: number;
}

interface StatementRow { code: string; name: string; amount: number }
interface SheetRow { code: string; name: string; balance: number }

export default function LedgerReports() {
    const theme = useTheme();
    const now = new Date();
    const [tab, setTab] = useState(0);
    const [from, setFrom] = useState(() => toInputDate(new Date(now.getFullYear(), 0, 1)));
    const [to, setTo] = useState(() => toInputDate(now));

    const [trial, setTrial] = useState<{
        rows: TrialRow[]; totalDebit: number; totalCredit: number; isBalanced: boolean;
    } | null>(null);
    const [income, setIncome] = useState<{
        revenues: StatementRow[]; expenses: StatementRow[];
        totalRevenue: number; totalExpenses: number; netIncome: number; netIncomeLabel?: string;
        // اليقينُ يُطلَبُ معَ الرقمِ: صافيٌ بُنيَ على تكلفةٍ لم تُوقَّعْ بطاقتُها ليس
        // حكماً نهائياً، والسطرُ الذي لا ثمنَ لهُ أبداً خرجَ من الرفِّ بلا تكلفةٍ في الدفترِ.
        netIncomeIsFinal?: boolean; costAssuranceNote?: string | null;
        costConfirmedSyp?: number; costPendingSyp?: number;
        unpricedSalesLines?: number; unpricedSalesRevenueSyp?: number;
    } | null>(null);
    const [sheet, setSheet] = useState<{
        assets: SheetRow[]; liabilities: SheetRow[]; equity: SheetRow[];
        totalAssets: number; totalLiabilities: number; totalEquity: number;
        yearToDateNetIncome: number; totalLiabilitiesAndEquity: number; isBalanced: boolean;
        yearToDateNetIncomeIsFinal?: boolean; yearToDateAssuranceNote?: string | null;
    } | null>(null);

    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(50);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [pending, setPending] = useState<Record<string, boolean>>({});
    const bodyRef = useRef<HTMLDivElement>(null);

    const load = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const range = { from: from || undefined, to: to || undefined };
            const [tb, is, bs] = await Promise.all([
                api.get('/accounting/trial-balance', { params: range }),
                api.get('/accounting/income-statement', { params: range }),
                api.get('/accounting/balance-sheet', { params: { asOf: to || undefined } }),
            ]);
            setTrial(tb?.data?.data ?? null);
            setIncome(is?.data?.data ?? null);
            setSheet(bs?.data?.data ?? null);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل تحميل التقارير');
        } finally {
            setLoading(false);
        }
    }, [from, to]);

    useEffect(() => { load(); }, [load]);
    useEffect(() => { setPage(0); }, [from, to, tab]);

    const recalculate = async () => {
        setPending((p) => ({ ...p, recalc: true }));
        try {
            await api.post('/accounting/recalculate-balances');
            await load();
            setPending((p) => ({ ...p, recalc: false }));
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشلت إعادة الاحتساب');
            setPending((p) => ({ ...p, recalc: false }));
        }
    };

    const postOpenings = async () => {
        setPending((p) => ({ ...p, open: true }));
        setNotice('');
        try {
            const r = await api.post('/accounting/opening-balances');
            const body = r?.data ?? {};
            setNotice(body.message || 'تمت معالجة الأرصدة الافتتاحية');
            await load();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل ترحيل الأرصدة الافتتاحية');
        } finally {
            setPending((p) => ({ ...p, open: false }));
        }
    };

    const balanceChip = (ok: boolean, okText: string, badText: string) => (
        <Chip
            size="small"
            color={ok ? 'success' : 'error'}
            label={ok ? okText : badText}
            sx={{ fontWeight: 700 }}
        />
    );

    const rows = (trial?.rows ?? []).slice(page * rowsPerPage, page * rowsPerPage + rowsPerPage);

    const tabTitles = ['ميزان المراجعة', 'قائمة الدخل', 'الميزانية العمومية'];

    // المطبوعُ هو المعروضُ على الشاشة بحذافيره، فميزانٌ مقسومٌ على صفحات يُذكر رقمُ صفحته في الرأس كي لا تُقرأ ورقةٌ ناقصة كأنها الدفتر كلّه.
    const handlePrint = (width: PaperWidth) => {
        if (!bodyRef.current) return;
        const total = tab === 0 ? (trial?.rows?.length ?? 0)
            : tab === 1 ? (income?.revenues?.length ?? 0) + (income?.expenses?.length ?? 0)
            : (sheet?.assets?.length ?? 0) + (sheet?.liabilities?.length ?? 0) + (sheet?.equity?.length ?? 0);
        const pages = tab === 0 ? Math.ceil(total / rowsPerPage) : 1;
        const balanced = tab === 0 ? trial?.isBalanced : tab === 2 ? sheet?.isBalanced : undefined;
        const header = `<div class="doc-head">
            <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">${tabTitles[tab]}</div></div>
            <div class="doc-sub" style="text-align:left">${new Date().toLocaleString('ar-EG')}<br>
            ${tab === 2 ? `كما في: ${to || '—'}` : `الفترة: ${from || 'البداية'} – ${to || 'اليوم'}`}<br>
            ${tab === 0 ? 'الحسابات' : 'البنود'}: ${total}${pages > 1 ? ` — الصفحة الحالية ${page + 1} من ${pages} (${rows.length} من ${total})` : ''}
            ${balanced === undefined ? '' : ` — ${balanced ? 'متوازن' : 'غير متوازن'}`}</div>
          </div>`;
        printNode(bodyRef.current, width, header);
    };

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }} ref={bodyRef}>
            <Stack direction="row" alignItems="center" spacing={1.5} className="no-print"
                sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>تقارير الدفاتر</Typography>
                <Box sx={{ flexGrow: 1 }} />
                <Tooltip title="إعادة احتساب أرصدة الدليل من القيود نفسها — آمنة ولا تضيف قيوداً">
                    {/* زر معطّل ما بيلقّف أحداث الماوس، فالـ Tooltip بلا مغلّف span ما بيطلع */}
                    <Box component="span" sx={{ display: 'inline-flex' }}>
                        <Button
                            size="small" variant="outlined" onClick={recalculate}
                            disabled={!!pending.recalc || loading}
                        >
                            {pending.recalc ? <CircularProgress size={16} sx={{ ml: 1 }} /> : <RefreshIcon />}
                            إعادة احتساب الأرصدة
                        </Button>
                    </Box>
                </Tooltip>
                <Tooltip title="ترحيل الفرق بين الرصيد الافتتاحي المدوَّن في الدليل وما في القيود — قيد لكل حساب، والتكرار لا يضيف شيئاً">
                    <Box component="span" sx={{ display: 'inline-flex' }}>
                        <Button
                            size="small" variant="outlined" onClick={postOpenings}
                            disabled={!!pending.open || loading}
                        >
                            {pending.open ? <CircularProgress size={16} sx={{ ml: 1 }} /> : <RefreshIcon />}
                            ترحيل الأرصدة الافتتاحية
                        </Button>
                    </Box>
                </Tooltip>
                <Button size="small" variant="outlined" startIcon={<PrintIcon />} onClick={() => handlePrint('a4')}
                    disabled={loading}>
                    طباعة A4
                </Button>
                <Button size="small" variant="contained" startIcon={<RefreshIcon />} onClick={load} disabled={loading}>
                    تحديث
                </Button>
            </Stack>

            {error && <Alert severity="error" className="no-print" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {notice && <Alert severity="success" className="no-print" sx={{ mb: 2 }} onClose={() => setNotice('')}>{notice}</Alert>}

            <Paper variant="outlined" className="no-print" sx={{ p: 1.5, mb: 2 }}>
                <Grid container spacing={1.5} alignItems="center">
                    <Grid item xs={6} md={3}>
                        <TextField label="من تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }} value={from}
                            onChange={(e) => setFrom(e.target.value)} />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField label="إلى تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }} value={to}
                            onChange={(e) => setTo(e.target.value)} />
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                            {balanceChip(!!trial?.isBalanced, 'ميزان المراجعة متوازن', 'ميزان المراجعة غير متوازن')}
                            {balanceChip(!!sheet?.isBalanced, 'الميزانية متوازنة', 'الميزانية غير متوازنة')}
                        </Stack>
                    </Grid>
                </Grid>
            </Paper>

            <Tabs value={tab} onChange={(_, v) => setTab(v)} className="no-print" sx={{ mb: 2 }}>
                <Tab label="ميزان المراجعة" />
                <Tab label="قائمة الدخل" />
                <Tab label="الميزانية العمومية" />
            </Tabs>

            {loading && !trial ? (
                <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
            ) : tab === 0 ? (
                <TableContainer component={Paper} variant="outlined">
                    <Table size="small" stickyHeader>
                        <TableHead>
                            <TableRow>
                                <TableCell sx={{ width: 110 }}>الكود</TableCell>
                                <TableCell>الحساب</TableCell>
                                <TableCell sx={{ width: 120 }} align="center">النوع</TableCell>
                                <TableCell align="right">حركة مدين</TableCell>
                                <TableCell align="right">حركة دائن</TableCell>
                                <TableCell align="right">رصيد مدين</TableCell>
                                <TableCell align="right">رصيد دائن</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {(trial?.rows ?? []).length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={7}>
                                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }} align="center">
                                            لا حركة على أي حساب في هذه الفترة
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {rows.map((r) => (
                                <TableRow key={r.code} hover>
                                    <TableCell>
                                        <Typography variant="body2" fontFamily="monospace"
                                            sx={{ direction: 'ltr', textAlign: 'right' }}>{r.code}</Typography>
                                    </TableCell>
                                    <TableCell>{r.name}</TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" variant="outlined" label={typeLabels[r.type] || r.type} />
                                    </TableCell>
                                    <TableCell align="right">{lira(r.totalDebit)}</TableCell>
                                    <TableCell align="right">{lira(r.totalCredit)}</TableCell>
                                    <TableCell align="right" sx={{ fontWeight: r.debit ? 700 : 400 }}>{r.debit ? lira(r.debit) : '—'}</TableCell>
                                    <TableCell align="right" sx={{ fontWeight: r.credit ? 700 : 400 }}>{r.credit ? lira(r.credit) : '—'}</TableCell>
                                </TableRow>
                            ))}
                            <TableRow sx={{ bgcolor: alpha(theme.palette.primary.main, 0.07) }}>
                                <TableCell colSpan={3}><b>الإجمالي</b></TableCell>
                                <TableCell align="right">{lira(trial?.totalDebit)}</TableCell>
                                <TableCell align="right">{lira(trial?.totalCredit)}</TableCell>
                                <TableCell align="right"><b>{lira(trial?.totalDebit)}</b></TableCell>
                                <TableCell align="right"><b>{lira(trial?.totalCredit)}</b></TableCell>
                            </TableRow>
                        </TableBody>
                    </Table>
                    <TablePagination
                        component="div"
                        className="no-print"
                        count={trial?.rows?.length ?? 0}
                        page={page}
                        onPageChange={(_, p) => setPage(p)}
                        rowsPerPage={rowsPerPage}
                        onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value, 10)); setPage(0); }}
                        rowsPerPageOptions={[25, 50, 100, 250]}
                    />
                </TableContainer>
            ) : tab === 1 ? (
                <Grid container spacing={2}>
                    <Grid item xs={12} md={6}>
                        <StatementCard title="الإيرادات" rows={income?.revenues ?? []} tone="success" />
                    </Grid>
                    <Grid item xs={12} md={6}>
                        <StatementCard title="المصروفات والتكاليف" rows={income?.expenses ?? []} tone="error" />
                    </Grid>
                    <Grid item xs={12}>
                        <Paper variant="outlined" sx={{ p: 2 }}>
                            <Stack direction="row" spacing={3} alignItems="center" flexWrap="wrap" useFlexGap>
                                <Typography variant="body2">إيراد: <b>{lira(income?.totalRevenue)}</b></Typography>
                                <Typography variant="body2">مصروف: <b>{lira(income?.totalExpenses)}</b></Typography>
                                <Typography variant="h6" fontWeight={800}
                                    color={(income?.netIncome ?? 0) >= 0 ? 'success.main' : 'error.main'}>
                                    {income?.netIncomeLabel || 'صافي'} {lira(Math.abs(income?.netIncome ?? 0))}
                                </Typography>
                            </Stack>
                            <Assurance note={income?.costAssuranceNote} isFinal={income?.netIncomeIsFinal} confirmed={income?.costConfirmedSyp} pending={income?.costPendingSyp} />
                        </Paper>
                    </Grid>
                </Grid>
            ) : (
                <Grid container spacing={2}>
                    <Grid item xs={12} md={4}>
                        <BalanceCard title="الأصول" rows={sheet?.assets ?? []} total={sheet?.totalAssets ?? 0} />
                    </Grid>
                    <Grid item xs={12} md={4}>
                        <BalanceCard title="الخصوم" rows={sheet?.liabilities ?? []} total={sheet?.totalLiabilities ?? 0} />
                    </Grid>
                    <Grid item xs={12} md={4}>
                        <BalanceCard
                            title="حقوق الملكية"
                            rows={[
                                ...(sheet?.equity ?? []),
                                { code: '—', name: 'نتيجة الفترة (أرباح محتجزة)', balance: sheet?.yearToDateNetIncome ?? 0 },
                            ]}
                            total={sheet?.totalEquity ?? 0}
                        />
                        <Chip
                            size="small"
                            color={sheet?.isBalanced ? 'success' : 'error'}
                            sx={{ mt: 1 }}
                            label={`خصوم + حقوق = ${lira(sheet?.totalLiabilitiesAndEquity)} مقابل أصول ${lira(sheet?.totalAssets)}`}
                        />
                        <Assurance note={sheet?.yearToDateAssuranceNote} isFinal={sheet?.yearToDateNetIncomeIsFinal} />
                    </Grid>
                </Grid>
            )}
        </Box>
    );
}

// طباعةُ اليقينِ لا تُخفَى عندَ الإخراجِ الورقيّ: ورقةٌ تُوقَّعُ وتُحفظُ يجبُ أن تحملَ
// تحذيرَها معها، وإلّا صارَ الصافيُ المبدئيُّ حكماً نهائياً بمجرّدِ خروجِهِ من الطابعةِ.
function Assurance({ note, isFinal, confirmed, pending }: {
    note?: string | null; isFinal?: boolean; confirmed?: number; pending?: number;
}) {
    if (isFinal === undefined || isFinal) return null;
    return (
        <Alert severity="warning" sx={{ mt: 1.5 }}>
            <Typography variant="body2" fontWeight={700}>{note || 'صافي مبدئيٌّ — تكلفة بعض الأسطر غير مؤكدة.'}</Typography>
            {(confirmed !== undefined || pending !== undefined) && (
                <Typography variant="body2" sx={{ mt: 0.5 }}>
                    تكلفة مؤكدة: <b>{lira(confirmed ?? 0)}</b> — تكلفة معلّقة: <b>{lira(pending ?? 0)}</b>
                </Typography>
            )}
        </Alert>
    );
}

function StatementCard({ title, rows, tone }: {
    title: string; rows: StatementRow[]; tone: 'success' | 'error';
}) {
    const theme = useTheme();
    const total = rows.reduce((t, r) => t + Number(r.amount || 0), 0);
    return (
        <Paper variant="outlined" sx={{ height: '100%' }}>
            <Typography variant="subtitle1" fontWeight={800} sx={{ p: 1.5, pb: 1 }}>{title}</Typography>
            <Table size="small">
                <TableBody>
                    {rows.length === 0 && (
                        <TableRow>
                            <TableCell>
                                <Typography variant="body2" color="text.secondary">لا بنود</Typography>
                            </TableCell>
                        </TableRow>
                    )}
                    {rows.map((r) => (
                        <TableRow key={r.code}>
                            <TableCell sx={{ width: 90 }}>
                                <Typography variant="body2" fontFamily="monospace" sx={{ direction: 'ltr', textAlign: 'right' }}>
                                    {r.code}
                                </Typography>
                            </TableCell>
                            <TableCell>{r.name}</TableCell>
                            <TableCell align="right">{lira(r.amount)}</TableCell>
                        </TableRow>
                    ))}
                    <TableRow sx={{ bgcolor: alpha(theme.palette[tone].main, 0.08) }}>
                        <TableCell colSpan={2}><b>الإجمالي</b></TableCell>
                        <TableCell align="right"><b>{lira(total)}</b></TableCell>
                    </TableRow>
                </TableBody>
            </Table>
        </Paper>
    );
}

function BalanceCard({ title, rows, total }: { title: string; rows: SheetRow[]; total: number }) {
    return (
        <Paper variant="outlined" sx={{ height: '100%' }}>
            <Typography variant="subtitle1" fontWeight={800} sx={{ p: 1.5, pb: 1 }}>{title}</Typography>
            <Table size="small">
                <TableBody>
                    {rows.length === 0 && (
                        <TableRow><TableCell>
                            <Typography variant="body2" color="text.secondary">لا أرصدة</Typography>
                        </TableCell></TableRow>
                    )}
                    {rows.map((r) => (
                        <TableRow key={`${r.code}-${r.name}`}>
                            <TableCell sx={{ width: 90 }}>
                                <Typography variant="body2" fontFamily="monospace" sx={{ direction: 'ltr', textAlign: 'right' }}>
                                    {r.code}
                                </Typography>
                            </TableCell>
                            <TableCell>{r.name}</TableCell>
                            <TableCell align="right">{lira(r.balance)}</TableCell>
                        </TableRow>
                    ))}
                    <TableRow>
                        <TableCell colSpan={2}><b>الإجمالي</b></TableCell>
                        <TableCell align="right"><b>{lira(total)}</b></TableCell>
                    </TableRow>
                </TableBody>
            </Table>
        </Paper>
    );
}
