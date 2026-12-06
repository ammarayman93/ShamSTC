import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer, TableHead,
    TableRow, Button, Chip, IconButton, Alert, CircularProgress, Tooltip, Stack, Divider,
    Autocomplete, TextField, Card, CardContent,
} from '@mui/material';
import {
    Refresh as RefreshIcon, Visibility as ShowIcon, VisibilityOff as HideIcon,
    Key as KeyIcon, ContentCopy as CopyIcon, Link as LinkIcon,
} from '@mui/icons-material';
import { Link as RouterLink } from 'react-router-dom';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';

/** ما يقوله /secrets/state عن صنفٍ واحدٍ من الأصناف الأربعة. */
interface SecretClass {
    key: string;
    label: string;
    revealable: boolean;
    where: string;
    count: number;
    note?: string;
}

interface State {
    revealEnabled: boolean;
    gateVariable: string;
    gateKey: string;
    globalSecretConfigured: boolean;
    globalSecretLength: number;
    readClientsFromNas: boolean;
    nas: { readable: boolean; rows: number; withSecret: number };
    devices: { total: number; withLoginPassword: number; withRadiusSecret: number };
    classes: SecretClass[];
}

/** سطر nas معروَضٌ — القيمُ أطوالٌ ومصادرُ، والسرُّ لا يخرجُ إلا من منفذِ الكشفِ. */
interface NasRow {
    nasId?: number | null;
    name?: string;
    host?: string;
    registered: boolean;
    secretFrom?: string;
    secretLength: number;
}

interface DeviceRow {
    id: number;
    name: string;
    ipAddress?: string;
    username?: string;
    hasPassword?: boolean;
    hasRadiusSecret?: boolean;
}

interface ClientOption {
    id: number;
    fullName?: string;
    username?: string;
}

/** سطرٌ واحدٌ مكشوفٌ: قيمةٌ وسببُها. لا تُجمَعُ القيمُ في الصفحةِ دفعةً واحدةً. */
interface RevealedLine {
    label: string;
    value: string;
    hint?: string;
}

interface Revealed {
    /** مفتاحٌ فريدٌ لكلِّ كشفٍ: هو ما يميّزُ «اُكشفَ هذا» عن «اُكشفَ غيرُه». */
    token: string;
    title: string;
    lines: RevealedLine[];
}

/**
 * المدةُ التي يبقىَ فيها المكشوفُ على الشاشةِ قبلَ أن يُخفيَ نفسَهُ. لا شيءَ في المتصفحِ
 * يمسحُ ذاكرةَ الشاشةِ ولا سجلَّ التمريرِ، فهذه مساعدةٌ على عادةِ الحذرِ لا ضمانٌ أمنيّ؛
 * الضمانُ في الخادمِ: سجلُّ التدقيقِ لا يرى القيمة، والردُّ no-store.
 */
const AUTO_HIDE_MS = 30_000;

export default function Secrets() {
    const { isAdmin } = useAuth();
    const [state, setState] = useState<State | null>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState('');
    const [revealed, setRevealed] = useState<Revealed | null>(null);
    const [copied, setCopied] = useState('');

    const [nasRows, setNasRows] = useState<NasRow[] | null>(null);
    const [nasReadable, setNasReadable] = useState(true);
    const [devices, setDevices] = useState<DeviceRow[] | null>(null);
    const [clients, setClients] = useState<ClientOption[] | null>(null);
    const [picked, setPicked] = useState<ClientOption | null>(null);

    // المؤقّتُ في مرجعٍ: كلُّ كشفٍ جديدٍ يلغي عدَّادَ ما قبلَهُ، وإلا أخفاهُ عدَّادٌ قديمٌ قبلَ أوانِهِ.
    const timer = useRef<number | null>(null);

    const hide = useCallback(() => {
        if (timer.current !== null) {
            window.clearTimeout(timer.current);
            timer.current = null;
        }
        setRevealed(null);
    }, []);

    const show = useCallback((next: Revealed) => {
        if (timer.current !== null) window.clearTimeout(timer.current);
        setRevealed(next);
        timer.current = window.setTimeout(() => {
            timer.current = null;
            setRevealed(null);
        }, AUTO_HIDE_MS);
    }, []);

    useEffect(() => hide, [hide]);

    const message = (err: any, fallback: string) =>
        err?.response?.data?.message || err?.response?.data?.Message || fallback;

    const fetchState = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/secrets/state');
            const payload = res.data?.data ?? res.data;
            setState({
                revealEnabled: payload?.revealEnabled === true,
                gateVariable: payload?.gateVariable || 'SECRETS_REVEAL_ENABLED',
                gateKey: payload?.gateKey || 'Secrets:RevealEnabled',
                globalSecretConfigured: payload?.globalSecretConfigured === true,
                globalSecretLength: payload?.globalSecretLength ?? 0,
                readClientsFromNas: payload?.readClientsFromNas === true,
                nas: {
                    readable: payload?.nas?.readable === true,
                    rows: payload?.nas?.rows ?? 0,
                    withSecret: payload?.nas?.withSecret ?? 0,
                },
                devices: {
                    total: payload?.devices?.total ?? 0,
                    withLoginPassword: payload?.devices?.withLoginPassword ?? 0,
                    withRadiusSecret: payload?.devices?.withRadiusSecret ?? 0,
                },
                classes: Array.isArray(payload?.classes) ? payload.classes : [],
            });
            noteRead('جردُ الأسرار');
        } catch (err: any) {
            noteUnread('جردُ الأسرار', err);
            setError(message(err, 'تعذّر قراءة جرد الأسرار من الخادم'));
        } finally {
            setLoading(false);
        }
    }, []);

    /** الجردُ وحدَهُ يكفي للشرح، والقوائمُ تجلبُها صفحتُها: هنا أسماءُ وعناوينُ بلا قيم. */
    const fetchLists = useCallback(async () => {
        try {
            const res = await api.get('/radius/nas');
            const payload = res.data?.data ?? res.data;
            setNasReadable(payload?.readable === true);
            setNasRows(Array.isArray(payload?.rows) ? payload.rows : []);
            noteRead('سطور جدول nas');
        } catch (err: any) {
            setNasRows(null);
            noteUnread('سطور جدول nas', err);
        }
        try {
            const res = await api.get('/mikrotik-devices');
            const payload = res.data?.data ?? res.data;
            setDevices(Array.isArray(payload) ? payload : []);
            noteRead('بطاقات أجهزة المايكروتيك');
        } catch (err: any) {
            setDevices(null);
            noteUnread('بطاقات أجهزة المايكروتيك', err);
        }
        try {
            const res = await api.get('/clients/options');
            const payload = res.data?.data ?? res.data;
            setClients(Array.isArray(payload) ? payload : []);
            noteRead('قائمة العملاء');
        } catch (err: any) {
            setClients(null);
            noteUnread('قائمة العملاء', err);
        }
    }, []);

    useEffect(() => {
        if (!isAdmin) {
            setLoading(false);
            return;
        }
        fetchState();
        fetchLists();
    }, [isAdmin, fetchState, fetchLists]);

    /**
     * الرفضُ لا يسقطُ في الحافةِ: 403ٍ يسمّي البابَ يعني أنه مُطفأٌ في هذه البيئةٍ مهما
     * قالَ الجردُ قبلَ لحظة، فتُقلبُ لافتتُها هنا. الأزرارُ تُتركُ عامدةً كي يسمعَ الناقرُ
     * شرحَ الخادمِ لا زرّاً مُعطَّلاً بلا سببٍ — والرفضُ غيرُ المشمولِ بالبابِ لا يلمسُها.
     */
    const onRefusal = (err: any) => {
        const text = message(err, 'تعذّر الكشف');
        const namesTheGate = text.includes('Secrets:RevealEnabled') || text.includes('SECRETS_REVEAL_ENABLED');
        if (err?.response?.status === 403 && namesTheGate) {
            setState((s) => (s ? { ...s, revealEnabled: false } : s));
        }
        setError(text);
        hide();
    };

    const revealNas = async (row: NasRow) => {
        if (row.nasId == null) return;
        setBusy(`nas-${row.nasId}`);
        setError('');
        try {
            const res = await api.get(`/secrets/nas/${row.nasId}`);
            const d = res.data?.data ?? res.data;
            const secret = String(d?.secret ?? '');
            show({
                token: `nas-${row.nasId}`,
                title: `سرُّ RADIUS لسطرِ nas رقم ${row.nasId} — ${d?.nasName || row.host || ''}`,
                lines: [{
                    label: 'nas.secret',
                    value: secret,
                    hint: secret.length === 0
                        ? 'السطرُ لا يحملُ سرّاً: الراوترُ يُصادقُ على السرِّ العام.'
                        : d?.source,
                }],
            });
        } catch (err: any) {
            onRefusal(err);
        } finally {
            setBusy('');
        }
    };

    const revealDevice = async (device: DeviceRow) => {
        setBusy(`dev-${device.id}`);
        setError('');
        try {
            const res = await api.get(`/secrets/mikrotik/${device.id}`);
            const d = res.data?.data ?? res.data;
            const login = String(d?.password ?? '');
            const radius = String(d?.radiusSecret ?? '');
            show({
                token: `dev-${device.id}`,
                title: `بطاقةُ السيرفر ${d?.name || device.name} — ${d?.ipAddress || device.ipAddress || ''}`,
                lines: [
                    {
                        label: 'كلمة دخول RouterOS',
                        value: login,
                        hint: login.length === 0 ? 'فارغةٌ: لم تُضبط في البطاقة أو ضاعت حلقةُ المفاتيح.' : undefined,
                    },
                    {
                        label: 'سرُّ RADIUS للجهاز',
                        value: radius,
                        hint: d?.note || undefined,
                    },
                ],
            });
        } catch (err: any) {
            onRefusal(err);
        } finally {
            setBusy('');
        }
    };

    const revealClient = async () => {
        if (!picked) return;
        setBusy(`client-${picked.id}`);
        setError('');
        try {
            const res = await api.get(`/clients/${picked.id}/password`);
            const d = res.data?.data ?? res.data?.Data ?? res.data;
            const pass = d?.password ?? d?.Password;
            if (!pass) {
                setError('لم يجدِ الخادمُ كلمةَ مرورٍ نصّيّةٍ لهذا المستخدم في radcheck');
                return;
            }
            show({
                token: `client-${picked.id}`,
                title: `كلمة مرور المشترك في RADIUS — ${d?.username || picked.username || picked.fullName || ''}`,
                lines: [{
                    label: 'radcheck.Cleartext-Password',
                    value: String(pass),
                    hint: 'هي نفسها التي يقارنُها RADIUS عندَ كلِّ اتصال.',
                }],
            });
        } catch (err: any) {
            onRefusal(err);
        } finally {
            setBusy('');
        }
    };

    const revealGlobal = async () => {
        setBusy('global');
        setError('');
        try {
            const res = await api.get('/secrets/radius/global');
            const d = res.data?.data ?? res.data;
            const secret = String(d?.secret ?? '');
            show({
                token: 'global',
                title: 'السرُّ العامُّ لـ RADIUS',
                lines: [{ label: d?.from || 'RadiusServer:Secret', value: secret, hint: d?.note }],
            });
        } catch (err: any) {
            onRefusal(err);
        } finally {
            setBusy('');
        }
    };

    const copy = async (line: RevealedLine) => {
        try {
            await navigator.clipboard.writeText(line.value);
            setCopied(line.label);
            window.setTimeout(() => setCopied(''), 2500);
        } catch {
            setError('تعذّر النسخُ إلى الحافظة — انسخهُ بيدِكَ من الشاشةِ قبلَ أن يُخفى');
        }
    };

    const gateOff = state !== null && !state.revealEnabled;
    const clientOptions = useMemo(
        () => (clients ?? []).map((c) => ({
            ...c,
            label: `${c.fullName || '—'} · ${c.username || ''}`,
        })),
        [clients],
    );

    if (!isAdmin) {
        return (
            <Box sx={{ direction: 'rtl' }}>
                <Alert severity="warning">
                    هذه الشاشةُ للأدمنِ وحدَهُ، وأنتَ لستَ كذلك — لا تُجرِبْ بها طريقاً آخر.
                    كلمةُ مرورِ حسابِكَ تُعادُ تعيينُها من شاشةِ المستخدمين.
                </Alert>
            </Box>
        );
    }

    return (
        <Box sx={{ direction: 'rtl' }}>
            <Stack direction={{ xs: 'column', md: 'row' }} spacing={1.5}
                alignItems={{ md: 'center' }} justifyContent="space-between" sx={{ mb: 2 }}>
                <Box>
                    <Typography variant="h5" fontWeight={700}>الأسرار وكلمات السر</Typography>
                    <Typography variant="body2" color="text.secondary">
                        أربعُ عائلاتٍ من كلمةِ السرِّ في هذا النظام، لكلٍّ منها مكانٌ وحكمٌ.
                        الشاشةُ تشرحُ الأربعةَ وتكشفُ منها واحداً بيدِكَ، سطراً سطراً لا دفعةً واحدة.
                    </Typography>
                </Box>
                <Button startIcon={loading ? <CircularProgress size={18} /> : <RefreshIcon />}
                    onClick={() => { fetchState(); fetchLists(); }} disabled={loading}>
                    تحديث
                </Button>
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            {state && (
                <Alert severity={state.revealEnabled ? 'warning' : 'info'} sx={{ mb: 2 }}>
                    {state.revealEnabled
                        ? `البابُ مفتوحٌ في هذه البيئة (${state.gateKey} = true): كلُّ كشفٍ هنا سطرٌ في `
                          + 'سجلِّ التدقيقِ بالطولِ والمصدرِ لا بالقيمة. أُطفئْهُ بعدَ الحاجةِ إلى false.'
                        : `الكشفُ مطفأٌ في هذه البيئة. البابُ ${state.gateKey} — متغيّرُ البيئةِ `
                          + `${state.gateVariable} — false افتراضياً، لأنَّ كشفَ الأسرارِ صلاحيةٌ `
                          + 'ميدانيّةٌ لا حالةُ شاشةٍ دائمة. اضبطْهُ true وأعدْ إنشاءَ حاويةِ backend، '
                          + 'ثمَّ ارجعْ فأطفئْهُ. الجردُ الذي أمامَكَ يعملُ بلا بابٍ لأنَّهُ بلا قيم. '
                          + 'مدى هذا البابِ شاشةُ الأسرارِ وحدَها: كلمةُ مرورِ المشتركِ لها مسارٌ '
                          + 'قديمٌ في صفحةِ العملاءِ، للأدمنِ، لا يفتحُهُ هذا البابُ ولا يغلقُهُ.'}
                </Alert>
            )}

            <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.5} sx={{ mb: 3 }}>
                {state?.classes.map((c) => (
                    <Card key={c.key} variant="outlined" sx={{ flex: 1, borderRadius: 3 }}>
                        <CardContent>
                            <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 0.5 }}>
                                <Typography fontWeight={700}>{c.label}</Typography>
                                <Chip size="small" color={c.revealable ? 'success' : 'default'}
                                    label={c.revealable ? 'قابلةٌ للكشفِ' : 'لا تُكشفُ'} />
                            </Stack>
                            <Typography variant="caption" color="text.secondary" display="block" dir="ltr" sx={{ textAlign: 'right' }}>
                                {c.where}
                            </Typography>
                            <Typography variant="body2" sx={{ mt: 1 }}>{c.note}</Typography>
                        </CardContent>
                    </Card>
                ))}
            </Stack>

            <Paper sx={{ p: 2, mb: 3, borderRadius: 3, boxShadow: 2 }}>
                <Stack direction="row" spacing={1} alignItems="center">
                    <KeyIcon fontSize="small" />
                    <Typography fontWeight={700}>كلمة مرور مشتركٍ في RADIUS</Typography>
                    <Box sx={{ flexGrow: 1 }} />
                    <Button size="small" component={RouterLink} to="/clients" color="inherit" startIcon={<LinkIcon />}>
                        صفحة العملاء
                    </Button>
                </Stack>
                <Divider sx={{ my: 1 }} />
                <Stack direction={{ xs: 'column', md: 'row' }} spacing={1} alignItems={{ md: 'flex-end' }}>
                    <Autocomplete
                        sx={{ flex: 1, minWidth: 260 }}
                        options={clientOptions}
                        getOptionLabel={(o: any) => o.label || ''}
                        value={picked ? clientOptions.find((o) => o.id === picked.id) || null : null}
                        onChange={(_, v: any) => { setPicked(v || null); hide(); }}
                        isOptionEqualToValue={(o: any, v: any) => o.id === v?.id}
                        loading={clients === null}
                        disabled={clients === null}
                        noOptionsText={clients === null ? 'لم تُقرأ قائمةُ العملاء بعدُ' : 'لا عميلَ بهذا الاسم'}
                        renderInput={(params) => (
                            <TextField {...params} label="المشترك"
                                helperText={clients === null
                                    ? 'لم تُقرأ قائمةُ العملاء — هذا ليس «لا مشتركين».'
                                    : 'الحقلُ للعنوانِ فقط؛ كلمةُ المرورِ لا تُعرَضُ في أيِّ قائمة.'} />
                        )}
                    />
                    <Button variant="contained" disabled={!picked || busy === `client-${picked?.id}`}
                        onClick={revealClient}
                        startIcon={busy === `client-${picked?.id}` ? <CircularProgress size={18} /> : <ShowIcon />}>
                        اكشف كلمة المرور
                    </Button>
                </Stack>
                {gateOff && (
                    <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                        الأزرارُ تعملُ لكنَّ الخادمَ سيرفضُ ما دامَ البابُ مُطفأً — والرفضُ يقولُ اسمَ المتغيّر.
                    </Typography>
                )}
            </Paper>

            <Paper sx={{ p: 2, mb: 3, borderRadius: 3, boxShadow: 2 }}>
                <Typography fontWeight={700} sx={{ mb: 1 }}>سرُّ RADIUS لكلِّ راوتر (جدول nas)</Typography>
                {!nasReadable && (
                    <Alert severity="warning" sx={{ mb: 1 }}>
                        لم تُقرأ قاعدةُ RADIUS، فلا سطرَ هنا يُقالُ عنهُ شيء: لا «فارغ» ولا «بلا سرّ».
                    </Alert>
                )}
                {nasRows === null ? (
                    <Typography variant="body2" color="text.secondary">لم تُقرأ بعدُ.</Typography>
                ) : nasRows.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">
                        {nasReadable
                            ? 'جدول nas فارغٌ فعلاً — لا راوترَ مسجَّلٌ عميلاً في RADIUS.'
                            : 'لا سطورَ مقروءة: الجدولُ لم يُقرأ.'}
                    </Typography>
                ) : (
                    <TableContainer>
                        <Table size="small">
                            <TableHead>
                                <TableRow sx={{ bgcolor: 'action.hover' }}>
                                    <TableCell sx={{ fontWeight: 700 }}>nasname</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }}>السيرفر</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }} align="center">الطولُ والمصدر</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }} align="center">كشف</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {nasRows.map((r, i) => (
                                    <TableRow key={`${r.host || 'بدون'}-${r.nasId ?? i}`} hover>
                                        <TableCell>
                                            <Typography variant="body2" fontFamily="monospace" dir="ltr">
                                                {r.host || '—'}
                                            </Typography>
                                        </TableCell>
                                        <TableCell>{r.name || (r.registered ? '' : 'سجلٌّ بلا بطاقة')}</TableCell>
                                        <TableCell align="center">
                                            <Chip size="small"
                                                color={r.secretFrom === 'بلا سرّ' ? 'error' : 'default'}
                                                label={r.secretFrom ? `${r.secretFrom} · ${r.secretLength}` : '—'} />
                                        </TableCell>
                                        <TableCell align="center">
                                            {r.nasId == null ? (
                                                <Typography variant="caption" color="text.secondary">لا سطر</Typography>
                                            ) : (
                                                <Tooltip title="يُقرأُ عمودُ secret لهذا السطرِ وحدَهُ، ويُسطَّرُ في السجل.">
                                                    <span>
                                                        <IconButton size="small" disabled={busy === `nas-${r.nasId}`}
                                                            aria-label={`اكشف سرَّ السطر ${r.nasId}`}
                                                            onClick={() => revealNas(r)}>
                                                            {busy === `nas-${r.nasId}`
                                                                ? <CircularProgress size={16} /> : <ShowIcon fontSize="small" />}
                                                        </IconButton>
                                                    </span>
                                                </Tooltip>
                                            )}
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </TableContainer>
                )}
            </Paper>

            <Paper sx={{ p: 2, mb: 3, borderRadius: 3, boxShadow: 2 }}>
                <Typography fontWeight={700} sx={{ mb: 1 }}>دخول الراوتر نفسه (RouterOS)</Typography>
                {devices === null ? (
                    <Typography variant="body2" color="text.secondary">لم تُقرأ بطاقاتُ الأجهزة بعدُ.</Typography>
                ) : devices.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">لا بطاقةَ جهازٍ في المنصّة.</Typography>
                ) : (
                    <TableContainer>
                        <Table size="small">
                            <TableHead>
                                <TableRow sx={{ bgcolor: 'action.hover' }}>
                                    <TableCell sx={{ fontWeight: 700 }}>الاسم</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }}>العنوان</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }}>المستخدم</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }} align="center">مضبوط؟</TableCell>
                                    <TableCell sx={{ fontWeight: 700 }} align="center">كشف</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {devices.map((d) => (
                                    <TableRow key={d.id} hover>
                                        <TableCell>{d.name}</TableCell>
                                        <TableCell>
                                            <Typography variant="body2" fontFamily="monospace" dir="ltr">
                                                {d.ipAddress || '—'}
                                            </Typography>
                                        </TableCell>
                                        <TableCell>{d.username || '—'}</TableCell>
                                        <TableCell align="center">
                                            <Tooltip title="لا قيمةَ هنا: «مضبوط» تعني أنّ العمودَ يحملُ شيئاً بعدُ، و«لا» تعني لم يُضبط أو ضاعت حلقتُه.">
                                                <Stack direction="row" spacing={0.5} justifyContent="center">
                                                    <Chip size="small" variant="outlined"
                                                        color={d.hasPassword ? 'default' : 'warning'}
                                                        label={`دخول: ${d.hasPassword ? 'مضبوط' : 'لا'}`} />
                                                    <Chip size="small" variant="outlined"
                                                        color={d.hasRadiusSecret ? 'default' : 'warning'}
                                                        label={`RADIUS: ${d.hasRadiusSecret ? 'مضبوط' : 'لا'}`} />
                                                </Stack>
                                            </Tooltip>
                                        </TableCell>
                                        <TableCell align="center">
                                            <Tooltip title="يفكُّ تشفيرَ البطاقةِ عندَ الطلبِ لا أكثر.">
                                                <span>
                                                    <IconButton size="small" disabled={busy === `dev-${d.id}`}
                                                        aria-label={`اكشف سرَّ ${d.name}`}
                                                        onClick={() => revealDevice(d)}>
                                                        {busy === `dev-${d.id}`
                                                            ? <CircularProgress size={16} /> : <ShowIcon fontSize="small" />}
                                                    </IconButton>
                                                </span>
                                            </Tooltip>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    </TableContainer>
                )}
            </Paper>

            <Paper sx={{ p: 2, borderRadius: 3, boxShadow: 2 }}>
                <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
                    <Typography fontWeight={700}>السرُّ العامُّ (clients.conf)</Typography>
                    <Chip size="small"
                        label={state
                            ? (state.globalSecretConfigured
                                ? `مضبوطٌ · ${state.globalSecretLength} محرفاً`
                                : 'غير مضبوطٍ في بيئةِ الخادم')
                            : 'لم يُقرأ'} />
                    <Box sx={{ flexGrow: 1 }} />
                    <Button variant="outlined" onClick={revealGlobal} disabled={busy === 'global'}
                        startIcon={busy === 'global' ? <CircularProgress size={18} /> : <ShowIcon />}>
                        اكشف السرَّ العام
                    </Button>
                </Stack>
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                    هو الذي تقرأُهُ حاويةُ radius؛ اختلافُ راوترٍ عنهُ يعني أنَّ طلباتِهِ تُرفضُ
                    وإن خضِرَّ سطرُهُ في جدول nas.
                </Typography>
            </Paper>

            {revealed && (
                <Paper sx={{ mt: 3, p: 2, borderRadius: 3, boxShadow: 3, bgcolor: 'action.selected' }}>
                    <Stack direction="row" spacing={1} alignItems="center">
                        <Typography fontWeight={700}>{revealed.title}</Typography>
                        <Box sx={{ flexGrow: 1 }} />
                        <Button size="small" onClick={hide} startIcon={<HideIcon />}>أخفِ الآن</Button>
                    </Stack>
                    <Divider sx={{ my: 1 }} />
                    {revealed.lines.map((line) => (
                        <Stack key={line.label} direction="row" spacing={1} alignItems="center"
                            flexWrap="wrap" useFlexGap sx={{ mb: 1 }}>
                            <Typography variant="caption" color="text.secondary" sx={{ minWidth: 140 }}>
                                {line.label}
                            </Typography>
                            <Typography component="span" fontFamily="monospace" dir="ltr"
                                sx={{ wordBreak: 'break-all', bgcolor: 'background.paper', px: 1, py: 0.5, borderRadius: 1 }}>
                                {line.value.length === 0 ? '— فارغة —' : line.value}
                            </Typography>
                            <IconButton size="small" onClick={() => copy(line)}
                                aria-label={`انسخ ${line.label}`}>
                                <CopyIcon fontSize="small" />
                            </IconButton>
                            {copied === line.label && (
                                <Chip size="small" color="success" label="نُسِخ إلى الحافظة" />
                            )}
                            {line.hint && (
                                <Typography variant="caption" color="text.secondary" display="block" sx={{ width: '100%' }}>
                                    {line.hint}
                                </Typography>
                            )}
                        </Stack>
                    ))}
                    <Typography variant="caption" color="text.secondary" display="block">
                        يُخفيكَ هذا الصندوقُ نفسَهُ بعدَ نصفِ دقيقة، لكنَّهُ لا يمسحُ ذاكرةَ الشاشةِ
                        ولا الحافظةَ ولا سجلَّ التمريرِ — لا تتركْهُ مفتوحاً على شاشةٍ فيها غيرُك.
                    </Typography>
                </Paper>
            )}
        </Box>
    );
}
