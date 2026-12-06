import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
    DialogTitle, FormControl, FormControlLabel, InputLabel, MenuItem, Paper, Select,
    Stack, Switch, Tab, Table, TableBody, TableCell, TableContainer, TableHead, TableRow,
    Tabs, TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Add as AddIcon, Build as BuildIcon, CheckCircle as OkIcon, Cancel as FailIcon,
    PersonAdd as RegisterIcon, Refresh as RefreshIcon, Router as RouterIcon,
    Save as SaveIcon, Search as SearchIcon, VisibilityOff as IgnoreIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { useConfirm } from '../components/Confirm';

interface DiscoveredRow {
    id: number;
    address?: string;
    apiPort: number;
    macAddress?: string;
    identity?: string;
    model?: string;
    version?: string;
    source: string;
    status: string;
    deviceId?: number;
    deviceName?: string;
    viaDeviceName?: string;
    viaInterface?: string;
    firstSeenAt: string;
    lastSeenAt: string;
    seenCount: number;
    notes?: string;
    isPending: boolean;
    isFresh: boolean;
    isAddressless: boolean;
}

interface Profile {
    id: number;
    name: string;
    description?: string;
    commands: string;
    lineCount: number;
    isDefault: boolean;
    isActive: boolean;
    updatedAt?: string;
    lastAppliedAt?: string;
    lastAppliedBy?: string;
}

interface ApplyResult {
    total: number;
    succeeded: number;
    failed: number;
    results: { command: string; ok: boolean; error?: string }[];
}

interface DiscoveryStatus {
    apiEnabled: boolean;
    autoSweep: boolean;
    intervalMinutes: number;
    freshWindowMinutes: number;
}

const mono = { direction: 'ltr', fontFamily: 'ui-monospace, monospace', fontSize: 13 } as const;

const blankRegister = {
    name: '', region: '', ipAddress: '', apiPort: 8728, connectionType: 'Direct',
    username: 'admin', password: '', radiusSecret: '', notes: '', profileId: 0,
};

/** زمنٌ يُقرأ بالعين لا بالساعة: «قبل دقيقتين» يقول للجديد أكثر من 14:32:07. */
function ago(iso: string, now: number) {
    const t = new Date(iso).getTime();
    if (!Number.isFinite(t)) return '—';
    const s = Math.max(0, Math.round((now - t) / 1000));
    if (s < 60) return 'الآن';
    const m = Math.round(s / 60);
    if (m < 60) return `قبل ${m} د`;
    const h = Math.round(m / 60);
    if (h < 24) return `قبل ${h} س`;
    return new Date(iso).toLocaleDateString('ar', { day: 'numeric', month: 'short' });
}

/** نتائج دفعةٍ سطراً سطراً — «تم» وحدها لا تخبر الفنيّ أيُّ أمرٍ فشل ولماذا. */
function Results({ data }: { data: ApplyResult }) {
    return (
        <TableContainer component={Paper} variant="outlined" sx={{ mt: 2, maxHeight: 260 }}>
            <Table size="small">
                <TableHead>
                    <TableRow>
                        <TableCell width={44}>الحال</TableCell>
                        <TableCell>الأمر</TableCell>
                        <TableCell>رسالة الراوتر</TableCell>
                    </TableRow>
                </TableHead>
                <TableBody>
                    {data.results.map((r, i) => (
                        <TableRow key={i}>
                            <TableCell>{r.ok ? <OkIcon color="success" fontSize="small" /> : <FailIcon color="error" fontSize="small" />}</TableCell>
                            <TableCell sx={mono}>{r.command}</TableCell>
                            <TableCell sx={{ color: r.ok ? undefined : 'error.main', fontSize: 13 }}>{r.error || ''}</TableCell>
                        </TableRow>
                    ))}
                </TableBody>
            </Table>
        </TableContainer>
    );
}

export default function MikroTikDiscovery() {
    const { isAdmin } = useAuth();
    const ask = useConfirm();
    const [tab, setTab] = useState(0);
    const [rows, setRows] = useState<DiscoveredRow[]>([]);
    const [profiles, setProfiles] = useState<Profile[]>([]);
    const [status, setStatus] = useState<DiscoveryStatus | null>(null);
    const [loading, setLoading] = useState(true);
    const [sweeping, setSweeping] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');
    const [statusFilter, setStatusFilter] = useState('New');
    const [query, setQuery] = useState('');
    const [now, setNow] = useState(Date.now());

    // ---- حوار تسجيل بطاقة ----
    const [regRow, setRegRow] = useState<DiscoveredRow | null>(null);
    const [regForm, setRegForm] = useState(blankRegister);
    const [regResult, setRegResult] = useState<ApplyResult | null>(null);

    // ---- حوار الفحص/الإضافة اليدوية ----
    const [probeOpen, setProbeOpen] = useState(false);
    const [probeForm, setProbeForm] = useState({ address: '', port: 8728, username: 'admin', password: '' });
    const [probeResult, setProbeResult] = useState<string>('');
    // undefined = لم يُفحص بعدُ، null = فُحص ولم تُقرأ الإعدادات، [] = جاهزٌ بلا ملاحظات
    const [probeWarnings, setProbeWarnings] = useState<string[] | null | undefined>(undefined);

    // ---- حوار التجاهل ----
    const [ignoreRow, setIgnoreRow] = useState<DiscoveredRow | null>(null);
    const [ignoreNote, setIgnoreNote] = useState('');

    // ---- محرّر القالب ----
    const [editor, setEditor] = useState<Profile | { id: 0, name: '', description: '', commands: '', isDefault: false, isActive: true, lineCount: 0 } | null>(null);
    const [editorError, setEditorError] = useState('');

    // ---- تطبيق قالب ----
    const [applyFor, setApplyFor] = useState<{ profile: Profile; deviceId: number | string; address: string; port: number; username: string; password: string } | null>(null);
    const [applyResult, setApplyResult] = useState<ApplyResult | null>(null);

    const tick = useRef<number | undefined>(undefined);

    const load = useCallback(async (quiet = false) => {
        if (!quiet) setLoading(true);
        setError('');
        try {
            const [list, prof, st] = await Promise.all([
                api.get('/mikrotik-discovery?status=all'),
                api.get('/mikrotik-profiles'),
                api.get('/mikrotik-discovery/status'),
            ]);
            const pick = (r: any) => r.data?.data ?? r.data;
            setRows(Array.isArray(pick(list)) ? pick(list) : []);
            setProfiles(Array.isArray(pick(prof)) ? pick(prof) : []);
            setStatus(pick(st));
            setNow(Date.now());
        } catch (err: any) {
            setError(err.response?.data?.message || err.message || 'تعذّر تحميل المكتشفين');
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => {
        load();
        // تجديدٌ صامت: التبويبةُ تُفتح وتُنسى، والجهازُ الجديد يجب أن يظهر فيها
        // وحده دون أن يضغط أحدٌ زراً كل دقيقة.
        tick.current = window.setInterval(() => load(true), 20000);
        return () => window.clearInterval(tick.current);
    }, [load]);

    const visible = useMemo(() => {
        const q = query.trim().toLowerCase();
        return rows
            .filter((r) => statusFilter === 'all' || r.status === statusFilter)
            .filter((r) => !q || [r.address, r.macAddress, r.identity, r.model, r.viaDeviceName]
                .some((v) => (v || '').toLowerCase().includes(q)))
            .sort((a, b) => (b.isFresh ? 1 : 0) - (a.isFresh ? 1 : 0)
                || new Date(b.lastSeenAt).getTime() - new Date(a.lastSeenAt).getTime());
    }, [rows, statusFilter, query]);

    const freshCount = rows.filter((r) => r.isFresh).length;

    const runSweep = async () => {
        setSweeping(true);
        setError('');
        setNotice('');
        try {
            const res = await api.post('/mikrotik-discovery/sweep');
            const data = res.data?.data ?? res.data;
            setNotice(res.data?.message || 'اكتمل المسح');
            if (data?.errors?.length) setNotice(`${res.data?.message} — ${data.errors.join(' | ')}`);
            await load(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر المسح');
        } finally {
            setSweeping(false);
        }
    };

    const openRegister = (row: DiscoveredRow) => {
        setRegRow(row);
        setRegResult(null);
        setRegForm({
            ...blankRegister,
            name: row.identity || row.deviceName || (row.address ? `جهاز ${row.address}` : (row.macAddress || '')),
            region: row.viaDeviceName || '',
            ipAddress: row.address || '',
            apiPort: row.apiPort || 8728,
            profileId: profiles.find((p) => p.isDefault)?.id || 0,
        });
    };

    const submitRegister = async () => {
        if (!regRow) return;
        setBusy(true);
        setError('');
        try {
            const res = await api.post(`/mikrotik-discovery/${regRow.id}/register`, {
                name: regForm.name,
                region: regForm.region || null,
                ipAddress: regForm.ipAddress,
                apiPort: regForm.apiPort,
                connectionType: regForm.connectionType,
                username: regForm.username,
                password: regForm.password,
                radiusSecret: regForm.radiusSecret || null,
                notes: regForm.notes || null,
                profileId: regForm.profileId > 0 ? regForm.profileId : null,
            });
            const data = res.data?.data ?? res.data;
            setRegResult(data?.apply || null);
            // بطاقةٌ سُوِّجت والقالبُ فشل نجاحٌ جزئي لا خطأ: الحوارُ يُغلق والسطرُ
            // يصبح مسجّلاً وعلى «طبّق قالباً» أن يعيد الكرّة من مكانٍ واحد.
            if (data?.applyError) setError(`البطاقة سُجِّلت، لكن القالب لم يُطبَّق: ${data.applyError}`);
            else setNotice(res.data?.message || 'سُجّل الجهاز');
            await load(true);
            if (!data?.apply) setRegRow(null);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر تسجيل الجهاز');
        } finally {
            setBusy(false);
        }
    };

    const submitProbe = async () => {
        setBusy(true);
        setError('');
        setProbeResult('');
        setProbeWarnings(undefined);
        try {
            const res = await api.post('/mikrotik-discovery/probe', probeForm);
            const d = res.data?.data ?? res.data;
            setProbeResult(res.data?.message || 'متصل');
            const warnings = d?.radiusWarnings as string[] | null | undefined;
            setProbeWarnings(warnings ?? null);
            const readiness = warnings?.length ? ` — ${warnings.join(' | ')}`
                : warnings === undefined || warnings === null
                    ? ' — لم تُقرأ إعدادات الراديوس'
                    : '';
            setNotice(`فحصٌ ناجح: ${d?.identity || 'بدون اسم'} — ${d?.version || 'إصدار غير معروف'}${readiness}`);
            await load(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الفحص');
        } finally {
            setBusy(false);
        }
    };

    const setIgnored = async (row: DiscoveredRow, next: 'Ignored' | 'New') => {
        if (next === 'Ignored') {
            setIgnoreRow(row);
            setIgnoreNote('');
            return;
        }
        setError('');
        try {
            await api.post(`/mikrotik-discovery/${row.id}/restore`);
            await load(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّرت الإعادة');
        }
    };

    const confirmIgnore = async () => {
        if (!ignoreRow) return;
        setBusy(true);
        try {
            await api.post(`/mikrotik-discovery/${ignoreRow.id}/ignore`, { notes: ignoreNote || null });
            setIgnoreRow(null);
            await load(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر التجاهل');
        } finally {
            setBusy(false);
        }
    };

    const validateProfile = async () => {
        if (!editor) return;
        setEditorError('');
        try {
            const res = await api.post('/mikrotik-profiles/validate', { commands: editor.commands });
            const d = res.data?.data ?? res.data;
            setNotice(res.data?.message || `${d?.commands} أمراً صالحة`);
        } catch (err: any) {
            setEditorError(err.response?.data?.message || 'القالب غير صالح');
        }
    };

    const saveProfile = async () => {
        if (!editor) return;
        setBusy(true);
        setEditorError('');
        try {
            await api.post('/mikrotik-profiles', {
                id: editor.id || null,
                name: editor.name,
                description: editor.description || null,
                commands: editor.commands,
                isDefault: editor.isDefault,
                isActive: editor.isActive,
            });
            setNotice('حُفظ القالب');
            setEditor(null);
            await load(true);
        } catch (err: any) {
            setEditorError(err.response?.data?.message || 'تعذّر حفظ القالب');
        } finally {
            setBusy(false);
        }
    };

    const deleteProfile = async (p: Profile) => {
        if (!await ask(`حذف قالب «${p.name}»؟ البطاقاتُ المسجّلة لا تتأثر، بل يفقد المشغّل هذا النص الجاهز فقط.`,
            { title: 'حذف قالب', danger: true, confirmText: 'احذفه' })) return;
        setError('');
        try {
            await api.delete(`/mikrotik-profiles/${p.id}`);
            await load(true);
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر الحذف');
        }
    };

    const submitApply = async () => {
        if (!applyFor) return;
        setBusy(true);
        setError('');
        setApplyResult(null);
        try {
            const useCard = String(applyFor.deviceId || '').trim() !== '';
            const res = await api.post('/mikrotik-profiles/apply', {
                profileId: applyFor.profile.id,
                deviceId: useCard ? Number(applyFor.deviceId) : null,
                address: useCard ? null : applyFor.address,
                port: useCard ? null : applyFor.port,
                username: useCard ? null : applyFor.username,
                password: useCard ? null : applyFor.password,
            });
            const d = res.data?.data ?? res.data;
            setApplyResult(d);
            setNotice(res.data?.message || 'انتهى التطبيق');
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر تطبيق القالب');
        } finally {
            setBusy(false);
        }
    };

    return (
        <Box p={{ xs: 1, md: 2 }}>
            <Stack direction={{ xs: 'column', md: 'row' }} spacing={1} alignItems={{ md: 'center' }} mb={2}>
                <RouterIcon color="action" />
                <Typography variant="h5" sx={{ flexGrow: 1 }}>
                    المايكروتيك الجديد
                    {freshCount > 0 && <Chip size="small" color="success" label={`${freshCount} ظهر حديثاً`} sx={{ mr: 1, ml: 1 }} />}
                </Typography>
                <Button variant="outlined" startIcon={sweeping ? <CircularProgress size={16} /> : <RefreshIcon />}
                    onClick={runSweep} disabled={sweeping || !isAdmin}>
                    مسحٌ الآن
                </Button>
                <Button startIcon={<SearchIcon />} disabled={!isAdmin}
                    onClick={() => { setProbeOpen(true); setProbeResult(''); setProbeWarnings(undefined); setError(''); }}>
                    افحص عنواناً
                </Button>
            </Stack>

            {error && <Alert severity="error" onClose={() => setError('')} sx={{ mb: 2 }}>{error}</Alert>}
            {notice && <Alert severity="success" onClose={() => setNotice('')} sx={{ mb: 2 }}>{notice}</Alert>}

            {status && !status.apiEnabled && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                    لم يُسمح للنظام بلمس أي راوتر بعد (MikroTik:Enabled=false)، فلا مسحَ ولا فحصَ يعمل.
                    أشعل المفتاح من الإعدادات حين تريد وصلاً حقيقياً.
                </Alert>
            )}
            {status?.apiEnabled && !status.autoSweep && (
                <Alert severity="info" sx={{ mb: 2 }}>
                    المسحُ التلقائي مطفأ: الجهازُ الجديد لن يظهر وحده — اضغط «مسحٌ الآن» أو شغّل
                    MikroTikDiscovery:Enabled من الإعدادات كل {status.intervalMinutes} دقائق.
                </Alert>
            )}

            <Tabs value={tab} onChange={(_, v) => setTab(v)} sx={{ mb: 2 }}>
                <Tab label={`المكتشفة (${rows.length})`} />
                <Tab label={`قوالب الضبط (${profiles.length})`} />
            </Tabs>

            {tab === 0 && (
                <>
                    <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1} alignItems={{ sm: 'center' }} mb={2}>
                        <FormControl size="small" sx={{ minWidth: 150 }}>
                            <InputLabel>الحالة</InputLabel>
                            <Select label="الحالة" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)}>
                                <MenuItem value="New">بانتظار التسجيل</MenuItem>
                                <MenuItem value="Registered">مسجّلة</MenuItem>
                                <MenuItem value="Ignored">متجاهَلة</MenuItem>
                                <MenuItem value="all">الكل</MenuItem>
                            </Select>
                        </FormControl>
                        <TextField size="small" label="بحث بالعنوان أو الماك أو الهوية" value={query}
                            onChange={(e) => setQuery(e.target.value)} sx={{ minWidth: 260 }} />
                        <Typography variant="caption" color="text.secondary">
                            آخرُ رؤيةٍ لكل سطر، والتجديدُ كل عشرين ثانية.
                        </Typography>
                    </Stack>

                    <TableContainer component={Paper}>
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>الجهاز</TableCell>
                                    <TableCell>العنوان</TableCell>
                                    <TableCell>من رآه</TableCell>
                                    <TableCell>الحال</TableCell>
                                    <TableCell align="right">الإجراءات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {loading && (
                                    <TableRow><TableCell colSpan={5}><CircularProgress size={20} /></TableCell></TableRow>
                                )}
                                {!loading && visible.length === 0 && (
                                    <TableRow>
                                        <TableCell colSpan={5}>
                                            <Typography variant="body2" color="text.secondary" sx={{ py: 2 }}>
                                                لا أحدَ في هذه القائمة. وصلةُ الجهاز الجديد تظهر هنا حين يراه
                                                راوترٌ مسجّل — أو افحص عنوانه بنفسك من «افحص عنواناً».
                                            </Typography>
                                        </TableCell>
                                    </TableRow>
                                )}
                                {visible.map((r) => (
                                    <TableRow key={r.id} hover>
                                        <TableCell>
                                            <Stack direction="row" spacing={1} alignItems="center">
                                                <Typography fontWeight={600}>{r.identity || 'بلا اسم'}</Typography>
                                                {r.isFresh && <Chip size="small" color="success" label="جديد" />}
                                            </Stack>
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {r.model || 'موديل غير معروف'}{r.version ? ` · ${r.version}` : ''}
                                                {r.macAddress ? ` · ${r.macAddress}` : ''}
                                            </Typography>
                                        </TableCell>
                                        <TableCell sx={mono}>
                                            {r.isAddressless ? 'بلا عنوان' : `${r.address}:${r.apiPort}`}
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {r.source === 'Neighbor' ? 'جارٌ لراوتر' : r.source === 'Probe' ? 'فحصَناه' : 'أُضيف يدوياً'}
                                            </Typography>
                                        </TableCell>
                                        <TableCell>
                                            {r.viaDeviceName || '—'}
                                            {r.viaInterface && (
                                                <Typography variant="caption" color="text.secondary" display="block">
                                                    على {r.viaInterface}
                                                </Typography>
                                            )}
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {ago(r.lastSeenAt, now)} · {r.seenCount} رؤية
                                            </Typography>
                                        </TableCell>
                                        <TableCell>
                                            {r.status === 'Registered' ? (
                                                <Chip size="small" color="primary" label={r.deviceName || (r.deviceId ? `بطاقة ${r.deviceId}` : 'مسجّل سابقاً')} />
                                            ) : r.status === 'Ignored' ? (
                                                <Tooltip title={r.notes || 'بلا سبب مكتوب'}><Chip size="small" label="متجاهَل" /></Tooltip>
                                            ) : (
                                                <Chip size="small" color="warning" label="بانتظار التسجيل" />
                                            )}
                                        </TableCell>
                                        <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>
                                            {isAdmin && r.status !== 'Registered' && (
                                                <>
                                                    <Button size="small" startIcon={<RegisterIcon />} onClick={() => openRegister(r)}>
                                                        تسجيل
                                                    </Button>
                                                    {r.status === 'New' ? (
                                                        <Button size="small" startIcon={<IgnoreIcon />} onClick={() => setIgnored(r, 'Ignored')}>
                                                            تجاهل
                                                        </Button>
                                                    ) : (
                                                        <Button size="small" onClick={() => setIgnored(r, 'New')}>إعادة</Button>
                                                    )}
                                                </>
                                            )}
                                            {r.deviceId && (
                                                <Button size="small" onClick={() => setApplyFor({
                                                    profile: profiles.find((p) => p.isDefault) || profiles[0],
                                                    deviceId: r.deviceId as number, address: '', port: 8728, username: 'admin', password: '',
                                                })} disabled={!isAdmin || profiles.length === 0}>
                                                    طبّق قالباً
                                                </Button>
                                            )}
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </TableContainer>
                </>
            )}

            {tab === 1 && (
                <>
                    <Stack direction="row" spacing={1} alignItems="center" mb={2}>
                        <Button variant="outlined" startIcon={<AddIcon />} onClick={() => {
                            setEditor({ id: 0, name: '', description: '', commands: '', isDefault: false, isActive: true, lineCount: 0 });
                            setEditorError('');
                        }} disabled={!isAdmin}>
                            قالب جديد
                        </Button>
                        <Typography variant="caption" color="text.secondary">
                            سطرٌ لكل أمرٍ كما تكتبه في تيرمنال الراوتر — لا كلمات مرور هنا، فالوصولُ يُدفع وقتَ التطبيق.
                        </Typography>
                    </Stack>

                    <TableContainer component={Paper}>
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>القالب</TableCell>
                                    <TableCell>الأوامر</TableCell>
                                    <TableCell>آخر تطبيق</TableCell>
                                    <TableCell align="right">إجراءات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {profiles.length === 0 && (
                                    <TableRow><TableCell colSpan={4}>لا قالب بعد — أنشئ واحداً لتضغط الضبط على كل صندوقٍ جديد بزرةٍ واحدة.</TableCell></TableRow>
                                )}
                                {profiles.map((p) => (
                                    <TableRow key={p.id} hover>
                                        <TableCell>
                                            <Stack direction="row" spacing={1} alignItems="center">
                                                <Typography fontWeight={600}>{p.name}</Typography>
                                                {p.isDefault && <Chip size="small" color="primary" label="مفتَرَض" />}
                                                {!p.isActive && <Chip size="small" label="معطّل" />}
                                            </Stack>
                                            {p.description && (
                                                <Typography variant="caption" color="text.secondary" display="block">{p.description}</Typography>
                                            )}
                                        </TableCell>
                                        <TableCell>{p.lineCount} أمراً</TableCell>
                                        <TableCell>
                                            <Typography variant="caption" color="text.secondary">
                                                {p.lastAppliedAt ? `${ago(p.lastAppliedAt, now)}${p.lastAppliedBy ? ` · ${p.lastAppliedBy}` : ''}` : 'لم يُطبَّق بعد'}
                                            </Typography>
                                        </TableCell>
                                        <TableCell align="right" sx={{ whiteSpace: 'nowrap' }}>
                                            <Button size="small" startIcon={<BuildIcon />} onClick={() => {
                                                setApplyResult(null);
                                                setApplyFor({ profile: p, deviceId: '', address: '', port: 8728, username: 'admin', password: '' });
                                            }} disabled={!isAdmin || !p.isActive}>تطبيق</Button>
                                            <Button size="small" onClick={() => { setEditor({ ...p }); setEditorError(''); }} disabled={!isAdmin}>تحرير</Button>
                                            <Button size="small" color="error" onClick={() => deleteProfile(p)} disabled={!isAdmin}>حذف</Button>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </TableContainer>
                </>
            )}

            {/* ——— حوار التسجيل ——— */}
            <Dialog open={!!regRow} onClose={() => !busy && setRegRow(null)} fullWidth maxWidth="sm">
                <DialogTitle>تسجيل {(regRow?.identity || regRow?.address || 'الجهاز')} بطاقةً</DialogTitle>
                <DialogContent dividers>
                    <Typography variant="body2" color="text.secondary" mb={2}>
                        الاكتشافُ لا يعرف كلمة مرور أحد: اكتبها هنا فتُحفظ مشفّرةً في البطاقة وحدها،
                        ولا تظهر في أي ردٍّ أو سجل.
                    </Typography>
                    <Stack spacing={1.5}>
                        <TextField label="اسم الجهاز" value={regForm.name} size="small"
                            onChange={(e) => setRegForm({ ...regForm, name: e.target.value })} />
                        <TextField label="المنطقة/الفرع" value={regForm.region} size="small"
                            onChange={(e) => setRegForm({ ...regForm, region: e.target.value })} />
                        <Stack direction="row" spacing={1}>
                            <TextField label="عنوان الوصول" value={regForm.ipAddress} size="small" sx={{ flex: 2 }}
                                InputProps={{ style: mono }} onChange={(e) => setRegForm({ ...regForm, ipAddress: e.target.value })} />
                            <TextField label="منفذ API" type="number" value={regForm.apiPort} size="small" sx={{ flex: 1 }}
                                onChange={(e) => setRegForm({ ...regForm, apiPort: Number(e.target.value) || 8728 })} />
                        </Stack>
                        <Stack direction="row" spacing={1}>
                            <TextField label="مستخدم API" value={regForm.username} size="small" sx={{ flex: 1 }}
                                onChange={(e) => setRegForm({ ...regForm, username: e.target.value })} />
                            <TextField label="كلمة مرور API" type="password" value={regForm.password} size="small"
                                autoComplete="new-password" sx={{ flex: 1 }}
                                onChange={(e) => setRegForm({ ...regForm, password: e.target.value })} />
                        </Stack>
                        <FormControl size="small">
                            <InputLabel>نوع الاتصال</InputLabel>
                            <Select label="نوع الاتصال" value={regForm.connectionType} sx={{ minWidth: 180 }}
                                onChange={(e) => setRegForm({ ...regForm, connectionType: e.target.value })}>
                                <MenuItem value="Direct">مباشر</MenuItem>
                                <MenuItem value="WireGuard">WireGuard</MenuItem>
                                <MenuItem value="L2TP">L2TP</MenuItem>
                            </Select>
                        </FormControl>
                        <TextField label="سر RADIUS لهذا الراوتر (اختياري)" value={regForm.radiusSecret} size="small"
                            type="password" autoComplete="new-password"
                            onChange={(e) => setRegForm({ ...regForm, radiusSecret: e.target.value })} />
                        <FormControl size="small">
                            <InputLabel>قالب الضبط</InputLabel>
                            <Select label="قالب الضبط" value={regForm.profileId} sx={{ minWidth: 180 }}
                                onChange={(e) => setRegForm({ ...regForm, profileId: Number(e.target.value) })}>
                                <MenuItem value={0}>بدون قالب — اضبطه بنفسك لاحقاً</MenuItem>
                                {profiles.filter((p) => p.isActive).map((p) => (
                                    <MenuItem key={p.id} value={p.id}>{p.name} ({p.lineCount} أمراً)</MenuItem>
                                ))}
                            </Select>
                        </FormControl>
                        {regResult && (
                            <Alert severity={regResult.failed === 0 ? 'success' : 'warning'}>
                                سُجّلت البطاقة، ونُفّذ {regResult.succeeded} من {regResult.total} أمراً.
                                {regResult.failed > 0 && ' — الأوامرُ الفاشلة لا تُرجع البطاقة إلى الوراء.'}
                            </Alert>
                        )}
                        {regResult && <Results data={regResult} />}
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setRegRow(null)} disabled={busy}>{regResult ? 'إغلاق' : 'إلغاء'}</Button>
                    <Button variant="contained" onClick={submitRegister} disabled={busy || !regForm.name.trim() || !regForm.password}>
                        {busy ? <CircularProgress size={18} /> : 'سجّل واضبط'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ——— حوار الفحص ——— */}
            <Dialog open={probeOpen} onClose={() => !busy && setProbeOpen(false)} fullWidth maxWidth="xs">
                <DialogTitle>فحص عنوان</DialogTitle>
                <DialogContent dividers>
                    <Typography variant="body2" color="text.secondary" mb={2}>
                        لا نجرّب دخولاً على أحد: اكتب العنوان والاعتماديات التي تعرفها، ونقرأ هوية الجهاز فقط.
                    </Typography>
                    <Stack spacing={1.5}>
                        <TextField label="العنوان أو الاسم" size="small" InputProps={{ style: mono }}
                            value={probeForm.address} onChange={(e) => setProbeForm({ ...probeForm, address: e.target.value })} />
                        <TextField label="منفذ API" type="number" size="small"
                            value={probeForm.port} onChange={(e) => setProbeForm({ ...probeForm, port: Number(e.target.value) || 8728 })} />
                        <TextField label="مستخدم API" size="small" value={probeForm.username}
                            onChange={(e) => setProbeForm({ ...probeForm, username: e.target.value })} />
                        <TextField label="كلمة المرور" type="password" size="small" autoComplete="new-password"
                            value={probeForm.password} onChange={(e) => setProbeForm({ ...probeForm, password: e.target.value })} />
                        {probeResult && <Alert severity="success">{probeResult}</Alert>}
                        {probeWarnings !== undefined && probeWarnings !== null && probeWarnings.length > 0 && (
                            <Alert severity="warning">
                                {probeWarnings.map((w) => (
                                    <Typography key={w} variant="body2">{w}</Typography>
                                ))}
                            </Alert>
                        )}
                        {probeWarnings === null && (
                            <Alert severity="warning">لم تُقرأ إعدادات الراديوس من الجهاز — لا حكمَ على جاهزيّتهِ</Alert>
                        )}
                    </Stack>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setProbeOpen(false)} disabled={busy}>إغلاق</Button>
                    <Button variant="contained" onClick={submitProbe} disabled={busy || !probeForm.address.trim()}>
                        {busy ? <CircularProgress size={18} /> : 'افحص'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ——— حوار التجاهل ——— */}
            <Dialog open={!!ignoreRow} onClose={() => !busy && setIgnoreRow(null)} fullWidth maxWidth="xs">
                <DialogTitle>تجاهل الجهاز</DialogTitle>
                <DialogContent dividers>
                    <Typography variant="body2" color="text.secondary" mb={1}>
                        لن يُحذف شيء: السطرُ يبقى بشاهدِه ويخرج من قائمة الجديد. اكتب لماذا حتى يعرف من يأتي بعدك.
                    </Typography>
                    <TextField label="السبب" multiline minRows={2} fullWidth size="small" value={ignoreNote}
                        onChange={(e) => setIgnoreNote(e.target.value)} />
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setIgnoreRow(null)} disabled={busy}>إلغاء</Button>
                    <Button variant="contained" onClick={confirmIgnore} disabled={busy}>تجاهل</Button>
                </DialogActions>
            </Dialog>

            {/* ——— محرّر القالب ——— */}
            <Dialog open={!!editor} onClose={() => !busy && setEditor(null)} fullWidth maxWidth="md">
                <DialogTitle>{editor?.id ? 'تحرير قالب الضبط' : 'قالب ضبط جديد'}</DialogTitle>
                <DialogContent dividers>
                    {editor && (
                        <Stack spacing={1.5}>
                            {editorError && <Alert severity="error">{editorError}</Alert>}
                            <Stack direction="row" spacing={1}>
                                <TextField label="الاسم" size="small" sx={{ flex: 2 }} value={editor.name}
                                    onChange={(e) => setEditor({ ...editor, name: e.target.value })} />
                                <TextField label="وصفٌ قصير" size="small" sx={{ flex: 3 }} value={editor.description || ''}
                                    onChange={(e) => setEditor({ ...editor, description: e.target.value })} />
                            </Stack>
                            <TextField label="الأوامر" size="small" fullWidth multiline minRows={12}
                                value={editor.commands} InputProps={{ style: mono }}
                                onChange={(e) => setEditor({ ...editor, commands: e.target.value })}
                                helperText={'سطرٌ لكل أمرٍ كامل، كما في التيرمنال:\n/ip address add address=10.50.0.2/24 interface=bridge1\n# والتعليق يبدأ بـ # — تُطبَّق الأوامر بالترتيب، وكلُّ سطرٍ تُعرض نتيجتُه وحده.'}
                            />
                            <Stack direction="row" spacing={2} alignItems="center">
                                <FormControlLabel control={<Switch checked={editor.isDefault}
                                    onChange={(e) => setEditor({ ...editor, isDefault: e.target.checked })} />}
                                    label="القالب المفتَرَض للجديد" />
                                <FormControlLabel control={<Switch checked={editor.isActive}
                                    onChange={(e) => setEditor({ ...editor, isActive: e.target.checked })} />}
                                    label="مفعّل" />
                            </Stack>
                        </Stack>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setEditor(null)} disabled={busy}>إلغاء</Button>
                    <Button onClick={validateProfile} disabled={busy}>تحقّق</Button>
                    <Button variant="contained" startIcon={<SaveIcon />} onClick={saveProfile}
                        disabled={busy || !editor?.name.trim()}>حفظ</Button>
                </DialogActions>
            </Dialog>

            {/* ——— تطبيق قالب ——— */}
            <Dialog open={!!applyFor} onClose={() => !busy && setApplyFor(null)} fullWidth maxWidth="sm">
                <DialogTitle>تطبيق «{applyFor?.profile.name}»</DialogTitle>
                <DialogContent dividers>
                    {applyFor && (
                        <Stack spacing={1.5}>
                            <FormControl size="small">
                                <InputLabel>الهدف</InputLabel>
                                <Select label="الهدف" value={applyFor.deviceId}
                                    onChange={(e) => setApplyFor({ ...applyFor, deviceId: e.target.value })}>
                                    <MenuItem value="">عنوانٌ لم يُسجَّل بعد</MenuItem>
                                    {rows.filter((r) => r.status === 'Registered' && r.deviceId)
                                        .map((r) => <MenuItem key={r.id} value={r.deviceId as number}>{r.deviceName || r.identity || r.address}</MenuItem>)}
                                </Select>
                            </FormControl>
                            {String(applyFor.deviceId) === '' && (
                                <>
                                    <Stack direction="row" spacing={1}>
                                        <TextField label="العنوان" size="small" sx={{ flex: 2 }} InputProps={{ style: mono }}
                                            value={applyFor.address} onChange={(e) => setApplyFor({ ...applyFor, address: e.target.value })} />
                                        <TextField label="المنفذ" type="number" size="small" sx={{ flex: 1 }}
                                            value={applyFor.port} onChange={(e) => setApplyFor({ ...applyFor, port: Number(e.target.value) || 8728 })} />
                                    </Stack>
                                    <Stack direction="row" spacing={1}>
                                        <TextField label="مستخدم API" size="small" sx={{ flex: 1 }} value={applyFor.username}
                                            onChange={(e) => setApplyFor({ ...applyFor, username: e.target.value })} />
                                        <TextField label="كلمة المرور" type="password" size="small" autoComplete="new-password" sx={{ flex: 1 }}
                                            value={applyFor.password} onChange={(e) => setApplyFor({ ...applyFor, password: e.target.value })} />
                                    </Stack>
                                    <Typography variant="caption" color="text.secondary">
                                        تُكتب في الطلب وتُرمى معه — لا تخزّنها هذه الشاشة ولا القاعدة.
                                    </Typography>
                                </>
                            )}
                            <Alert severity="warning">
                                هذه كتابةٌ على راوترٍ حيّ. {applyFor.profile.lineCount} أمراً ستُنفَّذ بالترتيب،
                                والراوترُ يردّ على الخطأ بأمره وحده ويكمل ما بعده.
                            </Alert>
                            {applyResult && <Results data={applyResult} />}
                        </Stack>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setApplyFor(null)} disabled={busy}>إغلاق</Button>
                    <Button variant="contained" onClick={submitApply}
                        disabled={busy || (!!applyFor && String(applyFor.deviceId) === '' && !applyFor.address.trim())}>
                        {busy ? <CircularProgress size={18} /> : 'طبّق الآن'}
                    </Button>
                </DialogActions>
            </Dialog>

            {loading && rows.length === 0 && (
                <Box textAlign="center" py={4}><CircularProgress /></Box>
            )}
        </Box>
    );
}
