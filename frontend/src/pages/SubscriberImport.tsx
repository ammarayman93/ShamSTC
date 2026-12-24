import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Collapse, Dialog, DialogActions,
    DialogContent, DialogTitle, Divider, FormControl, Grid, IconButton, InputLabel,
    MenuItem, Paper, Select, Stack, Table, TableBody, TableCell, TableContainer,
    TableHead, TableRow, TextField, Tooltip, Typography, alpha, useTheme,
} from '@mui/material';
import {
    CloudUpload as UploadIcon, Download as DownloadIcon,
    Close as CloseIcon, PlayArrow as ApplyIcon, Undo as UndoIcon, Refresh as RefreshIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { lira } from '../services/money';
import { useAuth } from '../context/AuthContext';

interface ApiResponse<T> {
    message: string;
    data: T;
}

interface Issue {
    row: number;
    sourceId?: string | null;
    severity: 'Error' | 'Warning';
    code: string;
    message: string;
}

interface PreviewRow {
    sourceId: string;
    sourceUsername: string;
    appliedUsername: string;
    status: string;
    accessAllowed: boolean;
    expireDate?: string | null;
    rawSpeed: string;
    normalizedSpeed: string;
    currency: string;
    dueAmount: number;
    radiusAction: string;
    alreadyImported: boolean;
    syntheticUsername: boolean;
}

interface ImportPlan {
    batch: string;
    sourceSystem: string;
    sourceHash: string;
    rowCount: number;
    willCreate: number;
    willSkip: number;
    activeCount: number;
    suspendedCount: number;
    expiredCount: number;
    archivedCount: number;
    radiusCreateCount: number;
    radiusRejectCount: number;
    planCount: number;
    canApply: boolean;
    newPlans: string[];
    issues: Issue[];
    preview: PreviewRow[];
}

interface ImportResult {
    batch: string;
    alreadyApplied: boolean;
    createdClients: number;
    createdSubscriptions: number;
    createdPlans: number;
    createdRadiusAccounts: number;
    rejectedRadiusAccounts: number;
    skippedExisting: number;
    deletedClients: number;
    deletedSubscriptions: number;
    deletedPlans: number;
    deletedRadiusAccounts: number;
}

interface ImportBatch {
    batch: string;
    status: string;
    sourceSystem: string;
    sourceHash: string;
    recordCount: number;
    createdAt: string;
    createdBy: string;
    appliedAt?: string | null;
    undoneAt?: string | null;
    undoneBy?: string | null;
}

type Busy = '' | 'preview' | 'apply' | 'undo' | 'template' | 'export';
type ResultAction = 'apply' | 'undo';
type TemplateFormat = 'json' | 'csv' | 'xlsx';
type ExportFormat = 'csv' | 'xlsx';

const ISSUE_LIMIT = 50;
const MAX_FILE_BYTES = 20 * 1024 * 1024;

// الامتداداتُ المقبولُ هنا هي امتداداتُ الخادمِ في AllowedExtensions، لا أكثر:
// قبولُ صيغةٍ لا يقرؤُها الباكندُ يرفعُ ملفاً إلى رسالةِ خطأٍ غامضةٍ بعدَ انتظارِ الرفع.
const ACCEPTED_EXTENSIONS = ['.json', '.csv', '.tsv', '.txt', '.xlsx'];
const extensionOf = (name: string) => {
    const lower = (name || '').toLowerCase();
    const dot = lower.lastIndexOf('.');
    return dot < 0 ? '' : lower.slice(dot);
};
const ACCEPT_LABEL = ACCEPTED_EXTENSIONS.join(' أو ');

const EXPORT_STATUS_OPTIONS: Array<{ value: string; label: string }> = [
    { value: 'all', label: 'كل الحالات' },
    { value: 'Active', label: 'نشط' },
    { value: 'Suspended', label: 'موقوف' },
    { value: 'Expired', label: 'منتهي' },
    { value: 'Archived', label: 'مؤرشف' },
];

const STATUS_LABELS: Record<string, string> = {
    Active: 'نشط',
    Suspended: 'موقوف',
    Expired: 'منتهي',
    Archived: 'مؤرشف',
    Applied: 'مطبّقة',
    Undone: 'متراجعة',
};

const defaultBatch = () => {
    const now = new Date();
    return `legacy-${now.getFullYear()}${String(now.getMonth() + 1).padStart(2, '0')}${String(now.getDate()).padStart(2, '0')}`;
};

// وسْمٌ محليٌّ على وزنِ اسمِ ملفِ الخادمِ (yyyyMMdd-HHmm): لا يُستعملُ إلا إذا غابت
// ترويسةُ التنزيلِ، فيبقى الملفُّ النازلُ قابلاً للتمييزِ بالعينِ لا بالوقتِ فقط.
const stampNow = () => {
    const now = new Date();
    const two = (value: number) => String(value).padStart(2, '0');
    return `${now.getFullYear()}${two(now.getMonth() + 1)}${two(now.getDate())}-${two(now.getHours())}${two(now.getMinutes())}`;
};

const numberLabel = (value: unknown) => Number(value ?? 0).toLocaleString('en-US', {
    minimumFractionDigits: 0, maximumFractionDigits: 2,
});

const sizeLabel = (bytes: number) => bytes < 1024
    ? `${bytes} بايت`
    : bytes < 1024 * 1024
        ? `${(bytes / 1024).toFixed(1)} ك.ب`
        : `${(bytes / (1024 * 1024)).toFixed(1)} ميغابايت`;

const dateTimeLabel = (value?: string | null) => {
    if (!value) return '—';
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? value : date.toLocaleString('ar-EG');
};

const isRecord = (value: unknown): value is Record<string, unknown> =>
    typeof value === 'object' && value !== null;

const messageFrom = (data: unknown) => {
    if (!isRecord(data)) return '';
    const message = data.message ?? data.Message;
    return typeof message === 'string' ? message.trim() : '';
};

// رسائل الخادم عربية. ونقرأ أيضاً Blob لأن تنزيل النموذج قد يرجع الخطأ كملف.
const errorMessage = async (error: unknown, fallback: string) => {
    if (isRecord(error) && isRecord(error.response)) {
        let data: unknown = error.response.data;
        if (data instanceof Blob && data.size <= 64 * 1024) {
            try {
                data = JSON.parse(await data.text()) as unknown;
            } catch {
                data = null;
            }
        }
        const message = messageFrom(data);
        if (message) return message;
    }
    if (error instanceof Error && error.message) return `فشل الاتصال: ${error.message}`;
    return fallback;
};

const dispositionOf = (headers: unknown) =>
    isRecord(headers) && typeof headers['content-disposition'] === 'string'
        ? headers['content-disposition']
        : '';

// اسمُ الملفِ من ترويسةِ الخادمِ إن وصلَ: التصديرُ يحملُ في اسمِهِ وسْمَ الوقتِ
// فلا يُخلَطُ ملفٌ مُصدَّرٌ اليومَ بملفِ الأسبوعِ الماضي. الاسمُ المحليُّ احتياطٌ فقط.
const fileNameOf = (disposition: string, fallback: string) => {
    const named = /filename="?([^";]+)"?/i.exec(disposition)?.[1]?.trim();
    return named && named.length ? named : fallback;
};

const saveBlob = (blob: Blob, fallbackName: string, disposition: string) => {
    const url = URL.createObjectURL(blob);
    try {
        const link = document.createElement('a');
        link.href = url;
        link.download = fileNameOf(disposition, fallbackName);
        document.body.appendChild(link);
        link.click();
        link.remove();
    } finally {
        URL.revokeObjectURL(url);
    }
};

export default function SubscriberImport() {
    const { user, isAdmin } = useAuth();
    const admin = isAdmin || (user?.role || '').toLowerCase() === 'admin';
    const fileInput = useRef<HTMLInputElement>(null);

    const [file, setFile] = useState<File | null>(null);
    const [batch, setBatch] = useState(defaultBatch);
    const [plan, setPlan] = useState<ImportPlan | null>(null);
    const [result, setResult] = useState<ImportResult | null>(null);
    const [resultAction, setResultAction] = useState<ResultAction>('apply');
    const [busy, setBusy] = useState<Busy>('');
    const [error, setError] = useState('');
    const [showPreview, setShowPreview] = useState(false);
    const [confirmApply, setConfirmApply] = useState(false);
    const [batches, setBatches] = useState<ImportBatch[]>([]);
    const [batchesLoading, setBatchesLoading] = useState(false);
    const [batchesError, setBatchesError] = useState('');
    const [undoBatch, setUndoBatch] = useState('');
    const [confirmUndo, setConfirmUndo] = useState(false);
    const [templateFormat, setTemplateFormat] = useState<TemplateFormat>('json');
    const [exportFormat, setExportFormat] = useState<ExportFormat>('csv');
    const [exportBatch, setExportBatch] = useState('');
    const [exportStatus, setExportStatus] = useState('all');

    const loadBatches = useCallback(async () => {
        if (!admin) return;
        setBatchesLoading(true);
        setBatchesError('');
        try {
            const res = await api.get<ApiResponse<ImportBatch[]>>('/subscriber-import/batches');
            setBatches(Array.isArray(res.data.data) ? res.data.data : []);
        } catch (e: unknown) {
            setBatchesError(await errorMessage(e, 'تعذّر تحميل الدفعات الأخيرة'));
        } finally {
            setBatchesLoading(false);
        }
    }, [admin]);

    useEffect(() => {
        void loadBatches();
    }, [loadBatches]);

    const errors = useMemo(() => (plan?.issues ?? []).filter((issue) => issue.severity === 'Error'), [plan]);
    const warnings = useMemo(() => (plan?.issues ?? []).filter((issue) => issue.severity === 'Warning'), [plan]);
    const selectedBatch = batches.find((item) => item.batch === undoBatch);
    const selectedCanUndo = selectedBatch?.status === 'Applied';

    const clearStale = () => {
        setPlan(null);
        setResult(null);
        setConfirmApply(false);
        setShowPreview(false);
        setError('');
    };

    const formData = useCallback((importFile: File) => {
        const fd = new FormData();
        fd.append('file', importFile, importFile.name);
        return fd;
    }, []);

    const doPreview = async () => {
        if (!file) { setError(`اختر ملف مشتركين أولاً (${ACCEPT_LABEL})`); return; }
        if (!batch.trim()) { setError('اكتب اسم الدفعة أولاً'); return; }
        clearStale();
        setBusy('preview');
        try {
            const res = await api.post<ApiResponse<ImportPlan>>('/subscriber-import/preview', formData(file), {
                params: { batch: batch.trim() },
                headers: { 'Content-Type': 'multipart/form-data' },
                timeout: 600000,
            });
            if (!res.data.data) {
                setPlan(null);
                setError('لم تُرجع الخادم خطة معاينة.');
                return;
            }
            setPlan(res.data.data);
        } catch (e: unknown) {
            setPlan(null);
            setError(await errorMessage(e, 'فشلت المعاينة'));
        } finally {
            setBusy('');
        }
    };

    const doApply = async () => {
        if (!file || !plan?.canApply) return;
        setBusy('apply');
        setError('');
        try {
            const res = await api.post<ApiResponse<ImportResult>>('/subscriber-import/apply', formData(file), {
                params: { batch: batch.trim(), confirm: true },
                headers: { 'Content-Type': 'multipart/form-data' },
                timeout: 600000,
            });
            if (!res.data.data) {
                setError('لم يُرجع الخادم نتيجة الاستيراد.');
                return;
            }
            setResult(res.data.data);
            setResultAction('apply');
            setConfirmApply(false);
            setPlan(null);
            setShowPreview(false);
            await loadBatches();
        } catch (e: unknown) {
            setError(await errorMessage(e, 'فشلت عملية الاستيراد'));
        } finally {
            setBusy('');
        }
    };

    const doUndo = async () => {
        if (!undoBatch) return;
        setBusy('undo');
        setError('');
        try {
            const res = await api.post<ApiResponse<ImportResult>>('/subscriber-import/undo', null, {
                params: { batch: undoBatch, confirm: true },
                timeout: 600000,
            });
            if (!res.data.data) {
                setError('لم يُرجع الخادم نتيجة التراجع.');
                return;
            }
            setResult(res.data.data);
            setResultAction('undo');
            setConfirmUndo(false);
            setUndoBatch('');
            setPlan(null);
            setShowPreview(false);
            await loadBatches();
        } catch (e: unknown) {
            setError(await errorMessage(e, 'فشل التراجع عن الدفعة'));
        } finally {
            setBusy('');
        }
    };

    const downloadTemplate = async () => {
        setBusy('template');
        setError('');
        try {
            const res = await api.get<Blob>('/subscriber-import/template', {
                params: { format: templateFormat },
                responseType: 'blob',
            });
            saveBlob(res.data, `subscriber-import-template.${templateFormat}`, dispositionOf(res.headers));
        } catch (e: unknown) {
            setError(await errorMessage(e, 'تعذّر تنزيل النموذج'));
        } finally {
            setBusy('');
        }
    };

    // التصديرُ قراءةٌ فقط من جهةِ القاعدةِ، لكنهُ كتابةٌ في سجلِّ التدقيقِ وحملٌ لبياناتِ
    // عملاءَ على قرصٍ خارجِ النظامِ: فلا يُنزَّلُ إلا بطلبٍ صريحٍ من زرٍّ، ولا يُصفّى صامتاً.
    const doExport = async () => {
        setBusy('export');
        setError('');
        try {
            const res = await api.get<Blob>('/subscriber-import/export', {
                params: {
                    format: exportFormat,
                    batch: exportBatch.trim() || undefined,
                    status: exportStatus || undefined,
                },
                responseType: 'blob',
                timeout: 600000,
            });
            saveBlob(res.data, `subscribers-${stampNow()}.${exportFormat}`, dispositionOf(res.headers));
        } catch (e: unknown) {
            setError(await errorMessage(e, 'تعذّر بناء ملف التصدير'));
        } finally {
            setBusy('');
        }
    };

    if (!admin) {
        return (
            <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
                <Alert severity="error">هذه الصفحة متاحة لمدير النظام فقط.</Alert>
            </Box>
        );
    }

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
            <input
                ref={fileInput}
                type="file"
                hidden
                accept={ACCEPTED_EXTENSIONS.join(',')}
                disabled={busy !== ''}
                onChange={(event) => {
                    const input = event.currentTarget;
                    const selected = input.files?.[0] ?? null;
                    input.value = '';
                    clearStale();
                    setFile(null);
                    if (!selected) return;
                    if (!ACCEPTED_EXTENSIONS.includes(extensionOf(selected.name))) {
                        setError(`صيغةُ الملفِ غيرُ مقبولةٍ: أرسِلُ ${ACCEPT_LABEL} — نزِّلِ القالبَ من الزرِّ أعلاه إن كنتَ تهيّئُ جدولاً.`);
                        return;
                    }
                    if (selected.size > MAX_FILE_BYTES) {
                        setError('حجم الملف يتجاوز 20 ميغابايت؛ قسّمه على دفعات.');
                        return;
                    }
                    setFile(selected);
                }}
            />

            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>استيراد المشتركين</Typography>
                <Chip size="small" color="warning" variant="outlined" label="لمدير النظام فقط" />
                <Box sx={{ flexGrow: 1 }} />
                <FormControl size="small" sx={{ minWidth: 128 }}>
                    <InputLabel id="template-format-label">صيغة النموذج</InputLabel>
                    <Select
                        labelId="template-format-label"
                        label="صيغة النموذج"
                        value={templateFormat}
                        disabled={busy !== ''}
                        onChange={(event) => setTemplateFormat(event.target.value as TemplateFormat)}
                    >
                        <MenuItem value="json">JSON</MenuItem>
                        <MenuItem value="csv">CSV</MenuItem>
                        <MenuItem value="xlsx">XLSX</MenuItem>
                    </Select>
                </FormControl>
                <Button
                    size="small"
                    startIcon={busy === 'template' ? <CircularProgress size={16} color="inherit" /> : <DownloadIcon />}
                    onClick={downloadTemplate}
                    disabled={busy !== ''}
                >
                    {busy === 'template' ? 'جارٍ التنزيل…' : 'تنزيل النموذج'}
                </Button>
            </Stack>

            <Alert severity="warning" sx={{ mb: 1.5 }}>
                <Typography variant="body2" fontWeight={800} sx={{ mb: 0.5 }}>تنبيه: الملف يحتوي على بيانات اعتماد</Typography>
                <Typography variant="body2">
                    ملف الاستيراد — بأيِّ صيغةٍ — يحملُ أسماء المستخدمين وكلمات المرور. يبقى محلياً على جهازك ولا يُرفع إلى خدمات خارجية؛
                    يُرسل فقط إلى خادم النظام عند المعاينة أو التطبيق. هذه الصفحة لا تعرض كلمات المرور ولا تسجّل محتوى الملف.
                    أما ملف التصدير فلا يحتوي كلمات مرورٍ إطلاقاً: اللوحةُ تخزُنُ بصمةً مشفّرةً لا النصَّ.
                </Typography>
            </Alert>
            <Alert severity="info" sx={{ mb: 2 }}>
                المعاينة لا تكتب أي بيانات. راجع الموانع والتنبيهات والعدّادات قبل تأكيد التطبيق، ويمكن التراجع عن الدفعة كاملة لاحقاً.
            </Alert>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Grid container spacing={2} sx={{ mb: 2 }}>
                <Grid item xs={12} md={7}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>ملف المشتركين</Typography>
                        <FilePicker
                            file={file}
                            disabled={busy !== ''}
                            onPick={() => fileInput.current?.click()}
                            onClear={() => { setFile(null); clearStale(); }}
                        />
                        <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                            الصيغ المقبولة: {ACCEPT_LABEL} — حتى 20 ميغابايت. القالبُ الجاهزُ من زرِّ «تنزيل النموذج» فوق.
                            تغيير الملف أو الدفعة يمسح المعاينة السابقة.
                        </Typography>
                    </Paper>
                </Grid>
                <Grid item xs={12} md={5}>
                    <Paper variant="outlined" sx={{ p: 1.5, height: '100%' }}>
                        <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 1 }}>الدفعة والمعاينة</Typography>
                        <TextField
                            size="small"
                            fullWidth
                            label="اسم الدفعة"
                            value={batch}
                            disabled={busy !== ''}
                            onChange={(event) => { setBatch(event.target.value); clearStale(); }}
                            inputProps={{ maxLength: 16, dir: 'ltr' }}
                            helperText="حروف لاتينية وأرقام و. و-، حتى 16 محرفاً. الافتراضي: legacy-YYYYMMDD"
                        />
                        <Button
                            fullWidth
                            variant="contained"
                            sx={{ mt: 1.5 }}
                            startIcon={busy === 'preview' ? <CircularProgress size={16} color="inherit" /> : <UploadIcon />}
                            onClick={doPreview}
                            disabled={!file || !batch.trim() || busy !== ''}
                        >
                            {busy === 'preview' ? 'جارٍ فحص الملف…' : 'معاينة بلا كتابة'}
                        </Button>
                    </Paper>
                </Grid>
            </Grid>

            {plan && (
                <Paper variant="outlined" sx={{ p: 1.5, mb: 2 }}>
                    <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap sx={{ mb: 1.5 }}>
                        <Typography variant="subtitle1" fontWeight={800}>نتيجة المعاينة</Typography>
                        <Chip size="small" color={plan.canApply ? 'success' : 'error'} sx={{ fontWeight: 700 }}
                            label={plan.canApply ? 'جاهز للتطبيق' : `موانع: ${errors.length}`} />
                        <Chip size="small" color={warnings.length ? 'warning' : 'default'} variant="outlined"
                            label={`تنبيهات: ${warnings.length}`} />
                        <Chip size="small" variant="outlined" label={<span dir="ltr">{plan.sourceSystem}</span>} />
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

                    <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap sx={{ mb: 1.5 }}>
                        <Chip size="small" variant="outlined" label={`${plan.rowCount} صفاً`} />
                        <Chip size="small" color="success" variant="outlined" label={`يُضاف: ${plan.willCreate}`} />
                        {!plan.canApply && errors.length > 0 && (
                            <Chip size="small" color="error" label={`${errors.length} مانعاً — التطبيقُ معطَّلٌ`} />
                        )}
                        <Chip size="small" color={plan.willSkip ? 'warning' : 'default'} variant="outlined"
                            label={`يُتخطّى: ${plan.willSkip}`} />
                        <Chip size="small" variant="outlined" label={`نشط: ${plan.activeCount}`} />
                        <Chip size="small" variant="outlined" label={`موقوف: ${plan.suspendedCount}`} />
                        <Chip size="small" variant="outlined" label={`منتهي: ${plan.expiredCount}`} />
                        <Chip size="small" variant="outlined" label={`مؤرشف: ${plan.archivedCount}`} />
                        <Chip size="small" color="info" variant="outlined" label={`RADIUS جديد: ${plan.radiusCreateCount}`} />
                        <Chip size="small" color={plan.radiusRejectCount ? 'warning' : 'default'} variant="outlined"
                            label={`RADIUS مرفوض: ${plan.radiusRejectCount}`} />
                        <Chip size="small" variant="outlined" label={`باقات: ${plan.planCount}`} />
                    </Stack>

                    <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap sx={{ mb: 1 }}>
                        <Typography variant="caption" color="text.secondary">
                            الدفعة: <b dir="ltr">{plan.batch}</b>
                        </Typography>
                        <Tooltip title={plan.sourceHash}>
                            <Typography variant="caption" color="text.secondary" dir="ltr">
                                بصمة المصدر: {plan.sourceHash ? `${plan.sourceHash.slice(0, 16)}…` : '—'}
                            </Typography>
                        </Tooltip>
                        {plan.newPlans.length > 0 && (
                            <Typography variant="caption" color="text.secondary">
                                باقات جديدة: <b dir="ltr">{plan.newPlans.join('، ')}</b>
                            </Typography>
                        )}
                    </Stack>

                    {errors.length > 0 && <IssueList title={`موانع (${errors.length})`} issues={errors} tone="error" />}
                    {warnings.length > 0 && (
                        <Box sx={{ mt: errors.length ? 1.5 : 0 }}>
                            <IssueList title={`تنبيهات (${warnings.length})`} issues={warnings} tone="warning" />
                        </Box>
                    )}

                    <Button size="small" sx={{ mt: 1.5 }} onClick={() => setShowPreview((value) => !value)}>
                        {showPreview ? 'إخفاء' : 'عرض'} عينة الخادم ({plan.preview.length})
                    </Button>
                    <Collapse in={showPreview}>
                        <TableContainer component={Paper} variant="outlined" sx={{ mt: 1, maxHeight: 480 }}>
                            <Table size="small" stickyHeader>
                                <TableHead>
                                    <TableRow>
                                        <TableCell>المعرّف المصدر</TableCell>
                                        <TableCell>اسم المستخدم المصدر</TableCell>
                                        <TableCell>اسم المستخدم المطبّق</TableCell>
                                        <TableCell>الحالة</TableCell>
                                        <TableCell align="center">الوصول</TableCell>
                                        <TableCell>الانتهاء</TableCell>
                                        <TableCell>السرعة الأصلية</TableCell>
                                        <TableCell>السرعة الموحّدة</TableCell>
                                        <TableCell align="right">المستحق</TableCell>
                                        <TableCell>RADIUS</TableCell>
                                        <TableCell align="center">مستورد</TableCell>
                                        <TableCell align="center">اسم مُولّد</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {plan.preview.map((row, index) => (
                                        <TableRow key={`${row.sourceId}-${index}`} hover
                                            sx={row.alreadyImported ? { opacity: 0.55 } : undefined}>
                                            <TableCell><CodeText value={row.sourceId} /></TableCell>
                                            <TableCell><CodeText value={row.sourceUsername} /></TableCell>
                                            <TableCell>
                                                <CodeText value={row.appliedUsername} />
                                                {row.syntheticUsername && (
                                                    <Chip size="small" color="info" label="مُولّد" sx={{ ml: 0.5 }} />
                                                )}
                                            </TableCell>
                                            <TableCell>{STATUS_LABELS[row.status] || row.status || '—'}</TableCell>
                                            <TableCell align="center">
                                                <Chip size="small" color={row.accessAllowed ? 'success' : 'default'}
                                                    label={row.accessAllowed ? 'مسموح' : 'ممنوع'} />
                                            </TableCell>
                                            <TableCell>{dateTimeLabel(row.expireDate)}</TableCell>
                                            <TableCell><CodeText value={row.rawSpeed} /></TableCell>
                                            <TableCell><CodeText value={row.normalizedSpeed} /></TableCell>
                                            <TableCell align="right">
                                                <span dir="ltr">{lira(row.dueAmount)} {row.currency}</span>
                                            </TableCell>
                                            <TableCell>{row.radiusAction || '—'}</TableCell>
                                            <TableCell align="center">
                                                <Chip size="small" color={row.alreadyImported ? 'warning' : 'default'}
                                                    label={row.alreadyImported ? 'نعم' : 'لا'} />
                                            </TableCell>
                                            <TableCell align="center">{row.syntheticUsername ? 'نعم' : 'لا'}</TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        </TableContainer>
                        <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
                            هذه عينة محدودة يرسلها الخادم وليست كل الصفوف، ولا تتضمن كلمات المرور.
                        </Typography>
                    </Collapse>
                </Paper>
            )}

            {result && (
                <Alert
                    severity={result.deletedClients > 0 ? 'warning' : result.alreadyApplied ? 'info' : 'success'}
                    sx={{ mb: 2 }}
                    onClose={() => setResult(null)}
                >
                    <Typography variant="body2" fontWeight={800} sx={{ mb: 1 }}>
                        {resultAction === 'undo' ? 'نتيجة التراجع' : 'نتيجة الاستيراد'} — الدفعة
                        <b dir="ltr"> {result.batch}</b>
                    </Typography>
                    {result.alreadyApplied && (
                        <Typography variant="body2" sx={{ mb: 1 }}>الدفعة مطبّقة مسبقاً بالملف نفسه؛ لم يُضف شيء.</Typography>
                    )}
                    {resultAction === 'undo' && !result.alreadyApplied && (
                        <Typography variant="body2" sx={{ mb: 1 }}>
                            {result.deletedClients > 0
                                ? 'حُذفت بيانات الدفعة وحسابات RADIUS التابعة لها.'
                                : 'الدفعة متراجعة مسبقاً أو لا تحتوي عملاء.'}
                        </Typography>
                    )}
                    <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                        <Chip size="small" label={`عملاء مضافون: ${result.createdClients}`} />
                        <Chip size="small" label={`اشتراكات: ${result.createdSubscriptions}`} />
                        <Chip size="small" label={`باقات: ${result.createdPlans}`} />
                        <Chip size="small" label={`RADIUS مضاف: ${result.createdRadiusAccounts}`} />
                        <Chip size="small" color={result.rejectedRadiusAccounts ? 'warning' : 'default'}
                            label={`RADIUS مرفوض: ${result.rejectedRadiusAccounts}`} />
                        <Chip size="small" label={`متخطّى: ${result.skippedExisting}`} />
                        <Chip size="small" color={result.deletedClients ? 'warning' : 'default'}
                            label={`عملاء محذوفون: ${result.deletedClients}`} />
                        <Chip size="small" label={`اشتراكات محذوفة: ${result.deletedSubscriptions}`} />
                        <Chip size="small" label={`باقات محذوفة: ${result.deletedPlans}`} />
                        <Chip size="small" label={`RADIUS محذوف: ${result.deletedRadiusAccounts}`} />
                    </Stack>
                </Alert>
            )}

            <Paper variant="outlined" sx={{ p: 1.5, mb: 2 }}>
                <Typography variant="subtitle2" fontWeight={700} sx={{ mb: 0.5 }}>تصدير حالة المشتركين</Typography>
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1.5 }}>
                    ملفٌ للمقارنةِ أو للنقلِ إلى نظامٍ آخرَ: إعادةُ إدخالِهِ في هذه اللوحةِ لا تُطبَّقُ، لأنَّ كلمةَ المرورِ
                    لا تخرجُ معَ التصديرِ وللعملاءِ الموجودينَ موانعُ استيرادٍ. لنقلٍ إلى نظامٍ جديدٍ أضفْ كلماتِ المرورِ
                    يدوياً وأزِلِ المتعارضينَ قبلَ التطبيقِ. الاستحقاقُ من الفواتيرِ غيرِ المدفوعةِ، والرصيدُ من آخرِ
                    استيرادٍ لهذا العميلِ، ولا كلمةَ مرورٍ في الملفِ: اللوحةُ تخزُنُ بصمةً مشفّرةً لا النصَّ.
                    إن تجاوزتِ اللوحةُ سقفَ الدفعةِ يرفضُ الخادمُ ويطلبُ تصفيةً أضيقَ — لا يُقطَعُ الملفُ صامتاً.
                </Typography>
                <Stack direction="row" spacing={1.5} alignItems="center" flexWrap="wrap" useFlexGap>
                    <TextField
                        size="small"
                        label="دفعة التصفية (اختياري)"
                        value={exportBatch}
                        disabled={busy !== ''}
                        onChange={(event) => setExportBatch(event.target.value)}
                        inputProps={{ maxLength: 16, dir: 'ltr' }}
                        helperText="اتركهُ فارغاً لكلِ اللوحةِ، أو اكتبِ اسماً من قائمةِ الدفعاتِ أدناه."
                        sx={{ minWidth: 230 }}
                    />
                    <FormControl size="small" sx={{ minWidth: 150 }}>
                        <InputLabel id="export-status-label">الحالة</InputLabel>
                        <Select
                            labelId="export-status-label"
                            label="الحالة"
                            value={exportStatus}
                            disabled={busy !== ''}
                            onChange={(event) => setExportStatus(event.target.value)}
                        >
                            {EXPORT_STATUS_OPTIONS.map((option) => (
                                <MenuItem key={option.value} value={option.value}>{option.label}</MenuItem>
                            ))}
                        </Select>
                    </FormControl>
                    <FormControl size="small" sx={{ minWidth: 130 }}>
                        <InputLabel id="export-format-label">الصيغة</InputLabel>
                        <Select
                            labelId="export-format-label"
                            label="الصيغة"
                            value={exportFormat}
                            disabled={busy !== ''}
                            onChange={(event) => setExportFormat(event.target.value as ExportFormat)}
                        >
                            <MenuItem value="csv">CSV</MenuItem>
                            <MenuItem value="xlsx">XLSX</MenuItem>
                        </Select>
                    </FormControl>
                    <Button
                        variant="outlined"
                        startIcon={busy === 'export' ? <CircularProgress size={16} color="inherit" /> : <DownloadIcon />}
                        onClick={doExport}
                        disabled={busy !== ''}
                    >
                        {busy === 'export' ? 'جارٍ البناء…' : 'تنزيل ملف التصدير'}
                    </Button>
                </Stack>
            </Paper>

            <Paper variant="outlined" sx={{ p: 1.5 }}>
                <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 1 }}>
                    <Typography variant="subtitle2" fontWeight={700}>الدفعات الأخيرة والتراجع</Typography>
                    <Box sx={{ flexGrow: 1 }} />
                    <Tooltip title="تحديث الدفعات">
                        <span>
                            <IconButton size="small" onClick={() => void loadBatches()} disabled={busy !== '' || batchesLoading}>
                                {batchesLoading ? <CircularProgress size={18} /> : <RefreshIcon fontSize="small" />}
                            </IconButton>
                        </span>
                    </Tooltip>
                </Stack>
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1 }}>
                    اختر دفعة مطبّقة ثم أكّد التراجع. يحذف التراجع عملاء واشتراكات وباقات وحسابات RADIUS التابعة لتلك الدفعة فقط.
                </Typography>

                {batchesError && (
                    <Alert severity="error" sx={{ mb: 1 }} onClose={() => setBatchesError('')}>{batchesError}</Alert>
                )}
                {batchesLoading && batches.length === 0 ? (
                    <Stack direction="row" spacing={1} alignItems="center" sx={{ py: 2 }}>
                        <CircularProgress size={20} />
                        <Typography variant="body2" color="text.secondary">جارٍ تحميل الدفعات…</Typography>
                    </Stack>
                ) : batches.length === 0 ? (
                    <Alert severity="info">لا توجد دفعات استيراد مسجّلة بعد.</Alert>
                ) : (
                    <TableContainer sx={{ maxHeight: 420 }}>
                        <Table size="small" stickyHeader>
                            <TableHead>
                                <TableRow>
                                    <TableCell>الدفعة</TableCell>
                                    <TableCell>الحالة</TableCell>
                                    <TableCell>المصدر</TableCell>
                                    <TableCell align="center">السجلات</TableCell>
                                    <TableCell>الإنشاء</TableCell>
                                    <TableCell>التطبيق / التراجع</TableCell>
                                    <TableCell align="center">الاختيار</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {batches.map((item) => (
                                    <TableRow key={item.batch} hover selected={item.batch === undoBatch}>
                                        <TableCell><CodeText value={item.batch} /></TableCell>
                                        <TableCell>
                                            <Chip size="small"
                                                color={item.status === 'Applied' ? 'success' : 'default'}
                                                label={STATUS_LABELS[item.status] || item.status} />
                                        </TableCell>
                                        <TableCell>
                                            <CodeText value={item.sourceSystem} />
                                            {item.sourceHash && (
                                                <Tooltip title={item.sourceHash}>
                                                    <Typography variant="caption" color="text.secondary" dir="ltr" display="block">
                                                        {item.sourceHash.slice(0, 12)}…
                                                    </Typography>
                                                </Tooltip>
                                            )}
                                        </TableCell>
                                        <TableCell align="center">{numberLabel(item.recordCount)}</TableCell>
                                        <TableCell>
                                            <Typography variant="caption" display="block">{dateTimeLabel(item.createdAt)}</Typography>
                                            <Typography variant="caption" color="text.secondary" display="block">{item.createdBy || '—'}</Typography>
                                        </TableCell>
                                        <TableCell>
                                            {item.appliedAt && (
                                                <Typography variant="caption" display="block">طُبّقت: {dateTimeLabel(item.appliedAt)}</Typography>
                                            )}
                                            {item.undoneAt && (
                                                <Typography variant="caption" display="block">
                                                    تُراجعت: {dateTimeLabel(item.undoneAt)} — {item.undoneBy || '—'}
                                                </Typography>
                                            )}
                                        </TableCell>
                                        <TableCell align="center">
                                            <Button
                                                size="small"
                                                variant={item.batch === undoBatch ? 'contained' : 'outlined'}
                                                disabled={item.status !== 'Applied' || busy !== ''}
                                                onClick={() => { setUndoBatch(item.batch); setError(''); }}
                                            >
                                                {item.batch === undoBatch ? 'محددة' : item.status === 'Applied' ? 'اختيار' : 'غير متاحة'}
                                            </Button>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </TableContainer>
                )}

                <Divider sx={{ my: 1.5 }} />
                <Stack direction="row" spacing={1.5} alignItems="center" flexWrap="wrap" useFlexGap>
                    <Typography variant="body2">
                        الدفعة المحددة: <b dir="ltr">{undoBatch || '—'}</b>
                    </Typography>
                    <Box sx={{ flexGrow: 1 }} />
                    <Tooltip title={undoBatch && !selectedCanUndo ? 'اختر دفعة مطبّقة قابلة للتراجع' : ''}>
                        <span>
                            <Button
                                variant="outlined"
                                color="error"
                                startIcon={busy === 'undo' ? <CircularProgress size={16} color="inherit" /> : <UndoIcon />}
                                disabled={!undoBatch || !selectedCanUndo || busy !== ''}
                                onClick={() => setConfirmUndo(true)}
                            >
                                تراجع عن الدفعة
                            </Button>
                        </span>
                    </Tooltip>
                </Stack>
            </Paper>

            <Dialog
                open={confirmApply}
                onClose={busy === 'apply' ? undefined : () => setConfirmApply(false)}
                maxWidth="sm"
                fullWidth
                dir="rtl"
            >
                <DialogTitle fontWeight={800}>تأكيد تطبيق دفعة المشتركين</DialogTitle>
                <DialogContent dividers>
                    <Stack spacing={1.5}>
                        <Alert severity="warning" variant="outlined">
                            سيُنشئ هذا الزر عملاء واشتراكات وباقات وحسابات RADIUS حقيقية. المعاينة وحدها لم تكتب شيئاً.
                        </Alert>
                        <Typography variant="body2">
                            الدفعة: <b dir="ltr">{plan?.batch}</b> — الملف: <b dir="ltr">{file?.name}</b>
                        </Typography>
                        <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                            <Chip size="small" color="success" label={`يُضاف: ${plan?.willCreate ?? 0}`} />
                            <Chip size="small" label={`يُتخطّى: ${plan?.willSkip ?? 0}`} />
                            <Chip size="small" label={`إجمالي الصفوف: ${plan?.rowCount ?? 0}`} />
                            <Chip size="small" label={`باقات: ${plan?.planCount ?? 0}`} />
                            <Chip size="small" color="info" label={`RADIUS جديد: ${plan?.radiusCreateCount ?? 0}`} />
                            <Chip size="small" color="warning" label={`RADIUS مرفوض: ${plan?.radiusRejectCount ?? 0}`} />
                            <Chip size="small" label={`نشط: ${plan?.activeCount ?? 0}`} />
                            <Chip size="small" label={`موقوف: ${plan?.suspendedCount ?? 0}`} />
                            <Chip size="small" label={`منتهي: ${plan?.expiredCount ?? 0}`} />
                            <Chip size="small" label={`مؤرشف: ${plan?.archivedCount ?? 0}`} />
                        </Stack>
                        {!!plan?.newPlans.length && (
                            <Typography variant="body2">باقات جديدة: <b dir="ltr">{plan.newPlans.join('، ')}</b></Typography>
                        )}
                        <Typography variant="body2" color="text.secondary">
                            يمكنك التراجع عن الدفعة كاملة من «الدفعات الأخيرة». لا تُغلق الصفحة أثناء تنفيذ التطبيق.
                        </Typography>
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmApply(false)} disabled={busy === 'apply'}>إلغاء</Button>
                    <Button variant="contained" color="warning" onClick={doApply} disabled={busy === 'apply'}
                        startIcon={busy === 'apply' ? <CircularProgress size={16} color="inherit" /> : <ApplyIcon />}>
                        {busy === 'apply' ? 'جارٍ الاستيراد…' : 'تأكيد الاستيراد'}
                    </Button>
                </DialogActions>
            </Dialog>

            <Dialog
                open={confirmUndo}
                onClose={busy === 'undo' ? undefined : () => setConfirmUndo(false)}
                maxWidth="sm"
                fullWidth
                dir="rtl"
            >
                <DialogTitle fontWeight={800}>تأكيد التراجع عن الدفعة</DialogTitle>
                <DialogContent dividers>
                    <Stack spacing={1.5}>
                        <Alert severity="error" variant="outlined">
                            هذا إجراء حذف نهائي لبيانات الاستيراد. سيُحذف كل ما أنشأته الدفعة، بما في ذلك حسابات RADIUS.
                        </Alert>
                        <Typography variant="body2">
                            الدفعة: <b dir="ltr">{selectedBatch?.batch ?? undoBatch}</b>
                        </Typography>
                        <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                            <Chip size="small" label={`السجلات: ${selectedBatch?.recordCount ?? 0}`} />
                            <Chip size="small" label={`المصدر: ${selectedBatch?.sourceSystem || '—'}`} />
                            <Chip size="small" label={`أنشأها: ${selectedBatch?.createdBy || '—'}`} />
                            <Chip size="small" label={`طُبّقت: ${dateTimeLabel(selectedBatch?.appliedAt)}`} />
                        </Stack>
                        <Typography variant="body2" color="text.secondary">
                            لن تعاد الدفعة تلقائياً، ولا يمكن إعادة استخدام اسمها لاستيراد جديد بعد التراجع.
                        </Typography>
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmUndo(false)} disabled={busy === 'undo'}>إلغاء</Button>
                    <Button variant="contained" color="error" onClick={doUndo} disabled={busy === 'undo'}
                        startIcon={busy === 'undo' ? <CircularProgress size={16} color="inherit" /> : <UndoIcon />}>
                        {busy === 'undo' ? 'جارٍ التراجع…' : 'تأكيد التراجع'}
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}

function FilePicker({ file, disabled, onPick, onClear }: {
    file: File | null; disabled: boolean; onPick: () => void; onClear: () => void;
}) {
    return (
        <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
            <Button variant={file ? 'outlined' : 'contained'} size="small" onClick={onPick} disabled={disabled}
                startIcon={<UploadIcon />}>
                {file ? 'تبديل الملف' : 'اختيار ملف مشتركين'}
            </Button>
            <Box sx={{ minWidth: 0, flexGrow: 1 }}>
                {file ? (
                    <Typography variant="body2" fontWeight={700} noWrap>
                        <span dir="ltr">{file.name}</span> <span dir="ltr">({sizeLabel(file.size)})</span>
                    </Typography>
                ) : (
                    <Typography variant="body2" color="error.main">غير محدد — مطلوب</Typography>
                )}
            </Box>
            {file && (
                <IconButton size="small" aria-label="مسح الملف" onClick={onClear} disabled={disabled}>
                    <CloseIcon fontSize="small" />
                </IconButton>
            )}
        </Stack>
    );
}

function CodeText({ value }: { value?: string | null }) {
    return (
        <Typography variant="caption" fontFamily="monospace" dir="ltr"
            sx={{ textAlign: 'start', display: 'block', overflowWrap: 'anywhere' }}>
            {value || '—'}
        </Typography>
    );
}

function IssueList({ title, issues, tone }: {
    title: string; issues: Issue[]; tone: 'error' | 'warning';
}) {
    const theme = useTheme();
    return (
        <Box>
            <Typography variant="subtitle2" fontWeight={800} sx={{ mb: 0.5 }}>{title}</Typography>
            <TableContainer component={Paper} variant="outlined" sx={{ maxHeight: 300 }}>
                <Table size="small" stickyHeader>
                    <TableHead>
                        <TableRow>
                            <TableCell sx={{ width: 90, bgcolor: alpha(theme.palette[tone].main, 0.1) }}>الدرجة</TableCell>
                            <TableCell sx={{ width: 80 }}>السطر</TableCell>
                            <TableCell sx={{ width: 170 }}>المعرّف المصدر</TableCell>
                            <TableCell sx={{ width: 160 }}>الرمز</TableCell>
                            <TableCell>التفصيل</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {issues.slice(0, ISSUE_LIMIT).map((issue, index) => (
                            <TableRow key={`${issue.row}-${issue.sourceId}-${issue.code}-${index}`}>
                                <TableCell>
                                    <Chip size="small" color={tone} label={issue.severity === 'Error' ? 'مانع' : 'تنبيه'} />
                                </TableCell>
                                <TableCell>{issue.row > 0 ? issue.row : 'الملف'}</TableCell>
                                <TableCell><CodeText value={issue.sourceId} /></TableCell>
                                <TableCell><CodeText value={issue.code} /></TableCell>
                                <TableCell>{issue.message}</TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
            </TableContainer>
            {issues.length > ISSUE_LIMIT && (
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
                    يُعرض أول {ISSUE_LIMIT} من إجمالي {issues.length}؛ أصلح الملف ثم أعد المعاينة لعرض الباقي.
                </Typography>
            )}
        </Box>
    );
}
