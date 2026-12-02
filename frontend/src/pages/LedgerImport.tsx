import { useCallback, useMemo, useRef, useState } from 'react';

import {
    Alert, Box, Button, Checkbox, Chip, CircularProgress, Collapse, Dialog, DialogActions,
    DialogContent, DialogTitle, FormControlLabel, Grid, IconButton, Paper,
    Stack, Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TextField,
    Tooltip, Typography, alpha, useTheme,
} from '@mui/material';

import {
    CloudUpload as UploadIcon, Download as DownloadIcon, History as HistoryIcon,
    Close as CloseIcon, PlayArrow as ApplyIcon, Undo as UndoIcon,
} from '@mui/icons-material';
import { useNavigate } from 'react-router-dom';
import api from '../services/api';
import InlineError from '../components/InlineError';

interface Issue {
    row: number;
    ref?: string | null;
    severity: 'Error' | 'Warning';
    code: string;
    message: string;
}

interface PreviewEntry {
    ref: string;
    importRef: string;
    date: string;
    description?: string;
    lines: number;
    debit: number;
    credit: number;
    alreadyImported: boolean;
}

interface Plan {
    batch: string;
    prefix: string;
    rowCount: number;
    entryCount: number;
    lineCount: number;
    willCreate: number;
    willSkip: number;
    totalDebit: number;
    totalCredit: number;
    canApply: boolean;
    newAccounts: string[];
    remapped: string[];
    issues: Issue[];
    errorCount: number;
    warningCount: number;
    preview: PreviewEntry[];
}

interface ImportResult {
    batch: string;
    createdEntries: number;
    createdLines: number;
    skippedExisting: number;
    createdAccounts: number;
    deletedEntries: number;
    totalDebit: number;
    sampleRefs: string[];
}

const money = (v: unknown) => Number(v ?? 0).toLocaleString('en-US', {
    minimumFractionDigits: 2, maximumFractionDigits: 2,
});

// ملف دفاتر نموذجي أقل من كيلوبايت، والتقريب إلى عدد صحيح كان يُظهره «0 ك.ب»
const sizeLabel = (bytes: number) => (bytes < 1024
    ? `${bytes} بايت`
    : bytes < 1024 * 1024
        ? `${(bytes / 1024).toFixed(1)} ك.ب`
        : `${(bytes / (1024 * 1024)).toFixed(1)} ميغابايت`);

const CODE_LABELS: Record<string, string> = {
    format: 'صيغة الملف',
    no_ref: 'بلا مرجع',
    too_long: 'مرجع طويل',
    single_line: 'قيد بسطر واحد',
    bad_date: 'تاريخ',
    bad_amount: 'مبلغ',
    negative_amount: 'مبلغ سالب',
    both_sides: 'مدين ودائن معاً',
    zero_amount: 'سطر بصفر',
    no_account: 'بلا حساب',
    unknown_account: 'حساب غير موجود',
    inactive_account: 'حساب معطّل',
    unpostable_account: 'حساب غير قابل للتقييد',
    duplicate_account_code: 'كود مكرر',
    unbalanced: 'غير متوازن',
    existing_ref: 'مستورد سابقاً',
    existing_ref_summary: 'خلاصة المستورد سابقاً',
    nothing_new: 'لا جديد',
    bad_batch: 'اسم الدفعة',
};

export default function LedgerImport() {
    const theme = useTheme();
    const navigate = useNavigate();
    const ledgerInput = useRef<HTMLInputElement>(null);
    const accountsInput = useRef<HTMLInputElement>(null);

    const [ledger, setLedger] = useState<File | null>(null);
    const [accountsFile, setAccountsFile] = useState<File | null>(null);
    const [batch, setBatch] = useState(() => `pos${new Date().getFullYear()}`);
    const [createMissing, setCreateMissing] = useState(false);

    const [plan, setPlan] = useState<Plan | null>(null);
    const [result, setResult] = useState<ImportResult | null>(null);
    const [busy, setBusy] = useState<'preview' | 'apply' | 'undo' | ''>('');
    const [error, setError] = useState('');
    const [confirmApply, setConfirmApply] = useState(false);
    const [undoBatch, setUndoBatch] = useState('');
    const [showPreview, setShowPreview] = useState(false);

    const query = useMemo(() => ({
        batch,
        createMissingAccounts: createMissing ? 'true' : 'false',
    }), [batch, createMissing]);

    const formData = useCallback(() => {
        const fd = new FormData();
        if (ledger) fd.append('file', ledger, ledger.name);
        if (accountsFile) fd.append('accounts', accountsFile, accountsFile.name);
        return fd;
    }, [ledger, accountsFile]);

    const fail = (e: any, fallback: string) =>
        setError(e?.response?.data?.message || (e?.message ? `فشل الاتصال: ${e.message}` : fallback));

    const doPreview = async () => {
        if (!ledger) { setError('اختر ملف الدفاتر أولاً'); return; }
        setBusy('preview'); setError(''); setResult(null);
        try {
            const res = await api.post('/ledger-import/preview', formData(), {
                params: query, headers: { 'Content-Type': 'multipart/form-data' }, timeout: 600000,
            });
            setPlan(res?.data?.data ?? null);
        } catch (e: any) {
            setPlan(null);
            fail(e, 'فشلت المعاينة');
        } finally {
            setBusy('');
        }
    };

    const doApply = async () => {
        if (!ledger) return;
        setBusy('apply'); setError('');
        try {
            const res = await api.post('/ledger-import/apply', formData(), {
                params: { ...query, confirm: 'true' },
                headers: { 'Content-Type': 'multipart/form-data' }, timeout: 600000,
            });
            setResult(res?.data?.data ?? null);
            setConfirmApply(false);
            setPlan(null);
        } catch (e: any) {
            fail(e, 'فشلت عملية الاستيراد');
        } finally {
            setBusy('');
        }
    };

    const doUndo = async () => {
        if (!undoBatch) { setError('اكتب اسم الدفعة المراد التراجع عنها'); return; }
        setBusy('undo'); setError('');
        try {
            const res = await api.post('/ledger-import/undo', null, {
                params: { batch: undoBatch, confirm: 'true' }, timeout: 600000,
            });
            setResult(res?.data?.data ?? null);
            setPlan(null);
        } catch (e: any) {
            fail(e, 'فشل التراجع');
        } finally {
            setBusy('');
        }
    };

    const downloadTemplate = async () => {
        try {
            const res = await api.get('/ledger-import/template', { responseType: 'blob' });
            const url = URL.createObjectURL(res.data as Blob);
            const a = document.createElement('a');
            a.href = url;
            a.download = 'ledger-import-template.csv';
            a.click();
            URL.revokeObjectURL(url);
        } catch (e: any) {
            const data = e?.response?.data;
            if (data instanceof Blob) {
                let text = '';
                try {
                    text = await data.text();
                    const body = JSON.parse(text);
                    setError(body?.message || body?.Message || 'تعذّر تنزيل النموذج');
                } catch {
                    setError(text && text.length <= 300 && !text.trimStart().startsWith('<')
                        ? text
                        : 'تعذّر تنزيل النموذج');
                }
                return;
            }
            fail(e, 'تعذّر تنزيل النموذج');
        }
    };

    const errors = (plan?.issues ?? []).filter((i) => i.severity === 'Error');
    const warnings = (plan?.issues ?? []).filter((i) => i.severity === 'Warning');

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
            <input
                ref={ledgerInput} type="file" hidden
                accept=".csv,.tsv,.txt,.xlsx,.json"
                onChange={(e) => { setLedger(e.target.files?.[0] ?? null); setPlan(null); }}
            />
            <input
                ref={accountsInput} type="file" hidden
                accept=".csv,.tsv,.txt,.xlsx,.json"
                onChange={(e) => { setAccountsFile(e.target.files?.[0] ?? null); setPlan(null); }}
            />

            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>استيراد الدفاتر</Typography>
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<DownloadIcon />} onClick={downloadTemplate}>
                    تنزيل النموذج
                </Button>
                <Button size="small" startIcon={<HistoryIcon />} onClick={() => navigate('/journal')}>
                    دفتر اليومية
                </Button>
                <Button size="small" variant="outlined" onClick={() => navigate('/ledger-reports')}>
                    ميزان المراجعة
                </Button>
            </Stack>

            <Alert severity="info" sx={{ mb: 2 }}>
                الملف مسطّح بسطر لكل طرف من أطراف القيد: <b>ref, date, description, account, debit, credit</b>.
                التجميع بالمرجع (<span style={{ direction: 'ltr' }}>ref</span>) لا بالترتيب، والربط بـ
                <b>كود الحساب</b> لا برقمه. المعاينة لا تكتب شيئاً، والتطبيق يحتاج تأكيداً، وكل دفعة تحمل
                بادئة <span style={{ direction: 'ltr' }}>IMP-&#123;batch&#125;-</span> وتُتخطّى قيودها إن استُوردت سابقاً.
            </Alert>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Grid container spacing={2} sx={{ mb: 2 }}>
                <Grid item xs={12} md={7}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>الملفات</Typography>
                        <FilePicker
                            label="ملف القيود"
                            file={ledger}
                            onPick={() => ledgerInput.current?.click()}
                            onClear={() => { setLedger(null); setPlan(null); }}
                        />
                        <Box sx={{ mt: 1 }}>
                            <FilePicker
                                label="ورقة الحسابات (اختيارية: تسمّي الحسابات الجديدة وتعيد توجيه الأكواد القديمة)"
                                file={accountsFile}
                                onPick={() => accountsInput.current?.click()}
                                onClear={() => { setAccountsFile(null); setPlan(null); }}
                                optional
                            />
                        </Box>
                        <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                            الصيغ المقبولة: csv / tsv / txt / xlsx / json — حتى 20 ميغابايت.
                        </Typography>
                    </Paper>
                </Grid>
                <Grid item xs={12} md={5}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>الدفعة</Typography>
                        <TextField
                            size="small" fullWidth label="اسم الدفعة" value={batch}
                            onChange={(e) => { setBatch(e.target.value); setPlan(null); }}
                            helperText="أحرف لاتينية وأرقام و. و-، حتى 16 محرفاً. يصبح مرجع القيد IMP-{batch}-{ref}"
                            InputProps={{
                                startAdornment: (
                                    <Typography variant="body2" color="text.secondary"
                                        sx={{ direction: 'ltr', ml: 0.5 }}>IMP-</Typography>
                                ),
                                endAdornment: (
                                    <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr' }}>-…</Typography>
                                ),
                            }}
                        />
                        <FormControlLabel
                            sx={{ mt: 1 }}
                            control={
                                <Checkbox size="small" checked={createMissing}
                                    onChange={(e) => { setCreateMissing(e.target.checked); setPlan(null); }} />
                            }
                            label={<Typography variant="body2">أنشئ الحسابات الناقصة من الدليل</Typography>}
                        />
                        <Button
                            fullWidth variant="contained" sx={{ mt: 1.5 }}
                            startIcon={busy === 'preview' ? <CircularProgress size={16} color="inherit" /> : <UploadIcon />}
                            onClick={doPreview} disabled={!ledger || busy !== ''}
                        >
                            معاينة بلا كتابة
                        </Button>
                    </Paper>
                </Grid>
            </Grid>

            {plan && (
                <Paper variant="outlined" sx={{ p: 1.5, mb: 2 }}>
                    <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap sx={{ mb: 1.5 }}>
                        <Typography variant="subtitle1" fontWeight={800}>نتيجة المعاينة</Typography>
                        <Chip size="small"
                            color={plan.canApply ? 'success' : 'error'}
                            label={plan.canApply ? 'جاهز للتطبيق' : `موانع: ${plan.errorCount}`}
                            sx={{ fontWeight: 700 }} />
                        <Chip size="small" variant="outlined" label={`${plan.rowCount} سطراً`} />
                        <Chip size="small" variant="outlined" label={`${plan.entryCount} قيداً`} />
                        <Chip size="small" variant="outlined" label={`يُضاف ${plan.willCreate}`} />
                        <Chip size="small" variant="outlined" color={plan.willSkip ? 'warning' : 'default'}
                            label={`يُتخطّى ${plan.willSkip}`} />
                        <Chip size="small" variant="outlined" label={`مدين ${money(plan.totalDebit)}`} />
                        <Chip size="small" variant="outlined" label={`دائن ${money(plan.totalCredit)}`} />
                        {plan.newAccounts?.length ? (
                            <Chip size="small" color="info" label={`حسابات جديدة: ${plan.newAccounts.join('، ')}`} />
                        ) : null}
                        {plan.remapped?.length ? (
                            <Chip size="small" color="warning" label={`إعادة توجيه: ${plan.remapped.join('، ')}`} />
                        ) : null}
                        <Box sx={{ flexGrow: 1 }} />
                        <Tooltip title={plan.canApply ? '' : 'لا يمكن التطبيق والمعاينة تحمل موانع'}>
                            <span>
                                <Button variant="contained" color="warning" startIcon={<ApplyIcon />}
                                    disabled={!plan.canApply || busy !== ''} onClick={() => setConfirmApply(true)}>
                                    تطبيق الدفعة
                                </Button>
                            </span>
                        </Tooltip>
                    </Stack>

                    {errors.length > 0 && (
                        <IssueTable title={`موانع (${errors.length})`} issues={errors} tone="error" />
                    )}
                    {warnings.length > 0 && (
                        <Box sx={{ mt: errors.length ? 1.5 : 0 }}>
                            <IssueTable title={`تنبيهات (${warnings.length})`} issues={warnings} tone="warning" />
                        </Box>
                    )}

                    <Button size="small" sx={{ mt: 1.5 }} onClick={() => setShowPreview((v) => !v)}>
                        {showPreview ? 'إخفاء' : 'عرض'} أول {Math.min(plan.preview?.length ?? 0, 50)} قيداً
                    </Button>
                    <Collapse in={showPreview}>
                        <TableContainer component={Paper} variant="outlined" sx={{ mt: 1 }}>
                            <Table size="small">
                                <TableHead>
                                    <TableRow>
                                        <TableCell sx={{ width: 110 }}>التاريخ</TableCell>
                                        <TableCell sx={{ width: 230 }}>المرجع المستورد</TableCell>
                                        <TableCell>البيان</TableCell>
                                        <TableCell align="center" sx={{ width: 80 }}>أسطر</TableCell>
                                        <TableCell align="right" sx={{ width: 130 }}>مدين</TableCell>
                                        <TableCell align="right" sx={{ width: 130 }}>دائن</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {(plan.preview ?? []).map((p) => (
                                        <TableRow key={p.importRef} hover
                                            sx={p.alreadyImported ? { opacity: 0.55 } : undefined}>
                                            <TableCell>{(p.date || '').slice(0, 10) || '—'}</TableCell>
                                            <TableCell>
                                                <Typography variant="caption" fontFamily="monospace"
                                                    sx={{ direction: 'ltr', textAlign: 'right', display: 'block' }}>
                                                    {p.importRef}
                                                </Typography>
                                            </TableCell>
                                            <TableCell>{p.description || '—'}</TableCell>
                                            <TableCell align="center">{p.lines}</TableCell>
                                            <TableCell align="right">{money(p.debit)}</TableCell>
                                            <TableCell align="right">{money(p.credit)}</TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        </TableContainer>
                    </Collapse>
                </Paper>
            )}

            {result && (
                <Alert
                    severity={result.deletedEntries ? 'warning' : 'success'}
                    sx={{ mb: 2 }} onClose={() => setResult(null)}
                >
                    <Stack direction="row" spacing={2} flexWrap="wrap" useFlexGap alignItems="center">
                        <Typography variant="body2" fontWeight={700}>دفعة {result.batch}</Typography>
                        {result.createdEntries > 0 && (
                            <Typography variant="body2">
                                أُنشئ {result.createdEntries} قيداً ({result.createdLines} سطراً) بمدين {money(result.totalDebit)}
                            </Typography>
                        )}
                        {result.createdAccounts > 0 && (
                            <Typography variant="body2">حسابات جديدة: {result.createdAccounts}</Typography>
                        )}
                        {result.skippedExisting > 0 && (
                            <Typography variant="body2">تُخطّي {result.skippedExisting}</Typography>
                        )}
                        {result.deletedEntries > 0 && (
                            <Typography variant="body2">حُذف {result.deletedEntries} قيداً وأُعيد احتساب الأرصدة</Typography>
                        )}
                        {(result.sampleRefs ?? []).length > 0 && (
                            <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr' }}>
                                {result.sampleRefs.slice(0, 3).join('، ')}…
                            </Typography>
                        )}
                        <Button size="small" onClick={() => navigate('/ledger-reports')}>افتح الميزان</Button>
                    </Stack>
                </Alert>
            )}

            <Paper variant="outlined" sx={{ p: 1.5 }}>
                <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>
                    التراجع عن دفعة كاملة
                </Typography>
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1 }}>
                    يحذف كل قيد مرجعه يبدأ بـ IMP-&#123;الدفعة&#125;- ثم يعيد احتساب أرصدة الدليل. هذا الاستثناء
                    الوحيد من قاعدة «القيود لا تُحذف»، وسببه أن دفعة خاطئة يجب أن تزول بلا أثر.
                </Typography>
                <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
                    <TextField
                        size="small" label="اسم الدفعة" value={undoBatch}
                        onChange={(e) => setUndoBatch(e.target.value)}
                        helperText="مثال: pos2026" sx={{ width: 240 }}
                    />
                    <Tooltip title="الاسم كما استُخدم في الاستيراد، بلا بادئة ولا شرطة">
                        <span>
                            <Button variant="outlined" color="error" startIcon={busy === 'undo'
                                ? <CircularProgress size={16} color="inherit" /> : <UndoIcon />}
                                disabled={!undoBatch || busy !== ''} onClick={doUndo}>
                                تراجع
                            </Button>
                        </span>
                    </Tooltip>
                </Stack>
            </Paper>

            <Dialog open={confirmApply} onClose={busy === 'apply' ? undefined : () => setConfirmApply(false)}
                maxWidth="sm" fullWidth>
                <DialogTitle fontWeight={800}>تأكيد الاستيراد على الدفاتر الحيّة</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Stack spacing={1}>
                        <Typography variant="body2">
                            سيُضاف <b>{plan?.willCreate ?? 0}</b> قيداً ({plan?.lineCount ?? 0} سطراً) بمدين
                            إجمالي <b>{money(plan?.totalDebit)}</b> إلى دفعة
                            <b> <span style={{ direction: 'ltr' }}>{plan?.batch}</span></b>.
                        </Typography>
                        {!!plan?.newAccounts?.length && (
                            <Alert severity="warning" variant="outlined">
                                ستُنشأ حسابات جديدة في الدليل: {plan.newAccounts.join('، ')}
                            </Alert>
                        )}
                        <Typography variant="body2" color="text.secondary">
                            العملية كلها في معاملة واحدة: إن فشل أي قيد تراجع كله. وللاسترجاع لاحقاً استخدم
                            «التراجع عن دفعة كاملة» بنفس الاسم.
                        </Typography>
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmApply(false)} disabled={busy === 'apply'}>إلغاء</Button>
                    <Button variant="contained" color="warning" onClick={doApply} disabled={busy === 'apply'}>
                        {busy === 'apply' ? <CircularProgress size={18} /> : 'استيراد الآن'}
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}

function FilePicker({ label, file, onPick, onClear, optional }: {
    label: string; file: File | null; onPick: () => void; onClear: () => void; optional?: boolean;
}) {
    return (
        <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
            <Button variant={file ? 'outlined' : 'contained'} size="small" onClick={onPick}
                startIcon={<UploadIcon />}>
                {file ? 'تبديل' : 'اختيار'}
            </Button>
            <Box sx={{ minWidth: 0, flexGrow: 1 }}>
                <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
                {file ? (
                    <Typography variant="body2" fontWeight={700} noWrap>
                        {file.name} <span style={{ direction: 'ltr' }}>({sizeLabel(file.size)})</span>
                    </Typography>
                ) : (
                    <Typography variant="body2" color={optional ? 'text.secondary' : 'error.main'}>
                        {optional ? 'غير محدد' : 'غير محدد — مطلوب'}
                    </Typography>
                )}
            </Box>
            {file && <IconButton size="small" onClick={onClear}><CloseIcon fontSize="small" /></IconButton>}
        </Stack>
    );
}

function IssueTable({ title, issues, tone }: {
    title: string; issues: Issue[]; tone: 'error' | 'warning';
}) {
    const theme = useTheme();
    return (
        <TableContainer component={Paper} variant="outlined" sx={{ maxHeight: 300 }}>
            <Table size="small" stickyHeader>
                <TableHead>
                    <TableRow>
                        <TableCell sx={{ width: 80, bgcolor: alpha(theme.palette[tone].main, 0.1) }}>
                            <Typography variant="caption" fontWeight={800}>{title.split(' ')[0]}</Typography>
                        </TableCell>
                        <TableCell sx={{ width: 90 }}>سطر</TableCell>
                        <TableCell sx={{ width: 180 }}>النوع</TableCell>
                        <TableCell>التفصيل</TableCell>
                    </TableRow>
                </TableHead>
                <TableBody>
                    {issues.map((i, idx) => (
                        <TableRow key={idx}>
                            <TableCell>
                                <Chip size="small" color={tone} label={i.severity === 'Error' ? 'مانع' : 'تنبيه'} />
                            </TableCell>
                            <TableCell>{i.row > 0 ? i.row : 'الملف'}</TableCell>
                            <TableCell>
                                <Typography variant="caption" fontWeight={700}>
                                    {CODE_LABELS[i.code] || i.code}
                                </Typography>
                            </TableCell>
                            <TableCell>
                                <Typography variant="body2">{i.message}</Typography>
                                {i.ref && (
                                    <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr' }}>
                                        {i.ref}
                                    </Typography>
                                )}
                            </TableCell>
                        </TableRow>
                    ))}
                </TableBody>
            </Table>
        </TableContainer>
    );
}
