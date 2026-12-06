import { useCallback, useEffect, useState } from 'react';

import {
    Box, Typography, Paper, Button, TextField, Alert, CircularProgress, Divider,
    Table, TableHead, TableRow, TableCell, TableBody, Chip, IconButton, Checkbox,
    Dialog, DialogTitle, DialogContent, DialogActions, Radio, Tooltip,
} from '@mui/material';

import {
    Refresh as RefreshIcon, MergeType as MergeIcon, FactCheck as FactIcon,
    Undo as UndoIcon, Launch as LaunchIcon,
} from '@mui/icons-material';
import { useNavigate } from 'react-router-dom';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import InlineError from '../components/InlineError';

interface Brief {
    id: number;
    username: string;
    fullName?: string;
    phone?: string;
    nationalId?: string;
    city?: string;
    area?: string;
    status?: string;
    verificationStatus?: string;
    branchName?: string;
    createdAt?: string;
    subscriptions: number;
    activeSubscriptions: number;
    invoices: number;
    unpaidTotal: number;
    payments: number;
    paidTotal: number;
    tickets: number;
    recordWeight: number;
}

interface Group {
    matchValue: string;
    primaryReason: string;
    primaryReasonLabel: string;
    reasons: string[];
    reasonLabels: string[];
    confidence: 'high' | 'medium';
    suggestedWinnerId: number;
    clients: Brief[];
}

interface Move { tableName: string; label: string; count: number }

interface Plan {
    loserId: number;
    winnerId: number;
    loser?: Brief;
    winner?: Brief;
    moves: Move[];
    totalRows: number;
    blockers: string[];
    notes: string[];
    requiresForce: boolean;
    loserHasRadiusAccount: boolean;
    radiusKnown: boolean;
}

interface MergeRow {
    id: number;
    loserClientId: number;
    winnerClientId: number;
    loserName?: string;
    winnerName?: string;
    rowsMoved: number;
    forced: boolean;
    forceReason?: string;
    performedBy?: string;
    status: string;
    createdAt: string;
    undoneAt?: string;
    undoneBy?: string;
}

const VER_LABEL: Record<string, string> = { Verified: 'موثّق', Rejected: 'مرفوض', Unverified: 'لم يُوثَّق' };

const fmtDate = (s?: string) => (s ? new Date(s).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');

// مئة وعشرون مجموعة تُرسم كلها تعني آلاف العناصر على خيط الرسم الواحد، فالشاشة
// تُحجب قبل أن تظهر. تُعرض منها دفعات، والبيانات كلها تصل في رحلةٍ واحدة فلم يزد
// «اعرض المزيد» طلباً جديداً — فقط رسماً على قدر ما ينظر إليه المدير.
const GROUPS_PER_BATCH = 25;

export default function ClientDuplicates() {
    const { hasPermission, isAdmin } = useAuth();
    const canSee = hasPermission('clients.duplicates');
    const navigate = useNavigate();

    const [groups, setGroups] = useState<Group[]>([]);
    const [report, setReport] = useState<any>(null);
    const [merges, setMerges] = useState<MergeRow[]>([]);
    const [shown, setShown] = useState(GROUPS_PER_BATCH);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');

    // الباقي المختار لكل مجموعة: الاقتراح المحسوب هو الافتراضي لا ترتيب الظهور
    const [winner, setWinner] = useState<Record<string, number>>({});
    const [plan, setPlan] = useState<{ loser: Brief; winner: Brief; plan: Plan } | null>(null);
    const [force, setForce] = useState(false);
    const [reason, setReason] = useState('');
    const [busy, setBusy] = useState(false);
    const [undoFor, setUndoFor] = useState<MergeRow | null>(null);

    const load = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const [d, m] = await Promise.all([
                api.get('/clients/duplicates', { params: { maxGroups: 120 } }),
                api.get('/clients/merges', { params: { take: 50 } }),
            ]);
            const rep = d.data?.data ?? {};
            const list: Group[] = rep.groups ?? [];
            setReport(rep);
            setGroups(list);
            setMerges(m.data?.data?.items ?? []);
        } catch (e: any) {
            setError(e.response?.data?.message || 'فشل فحص التكرار');
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => { if (canSee) load(); }, [canSee, load]);

    const openPreview = async (loser: Brief, winnerId: number) => {
        setError('');
        setForce(false);
        setReason('');
        try {
            const res = await api.post(`/clients/${loser.id}/merge-into/${winnerId}`, { dryRun: true });
            const p = res.data?.data;
            if (!p) { setError('لم تُرجَع خطة'); return; }
            setPlan({ loser, winner: p.winner as Brief, plan: p });
        } catch (e: any) {
            setError(e.response?.data?.message || 'تعذّرت معاينة الدمج');
        }
    };

    const applyMerge = async () => {
        if (!plan) return;
        setBusy(true);
        setError('');
        try {
            const res = await api.post(`/clients/${plan.plan.loserId}/merge-into/${plan.plan.winnerId}`, {
                dryRun: false, force: plan.plan.requiresForce ? force : false, reason: reason.trim(),
            });
            const moved = res.data?.data?.merge?.rowsMoved ?? plan.plan.totalRows;
            setSuccess(res.data?.message || `دُمج ونُقلت ${moved} صفاً`);
            setPlan(null);
            await load();
        } catch (e: any) {
            setError(e.response?.data?.message || 'رُفض الدمج');
            // الحاجز مسموع: تبقى المعاينة مفتوحة ليقرأ المدير السبب ويقرّر
        } finally {
            setBusy(false);
        }
    };

    const applyUndo = async () => {
        if (!undoFor) return;
        setBusy(true);
        try {
            const res = await api.post(`/clients/merges/${undoFor.id}/undo`, null, { params: { confirm: true } });
            setSuccess(res.data?.message || 'أُعيدت الصفوف');
            setUndoFor(null);
            await load();
        } catch (e: any) {
            setError(e.response?.data?.message || 'تعذّر التراجع');
        } finally {
            setBusy(false);
        }
    };

    if (!canSee) {
        return (
            <Alert severity="warning" sx={{ m: 3 }}>
                هذه الشاشة تحتاج صلاحية «كشف العملاء المكرّرين».
            </Alert>
        );
    }

    const membersOf = (g: Group) => g.clients || [];
    // مفتاح المجموعة ثابت على وجه التطابق نفسه، فيبقى الاختيار بعد إعادة الفحص
    const groupKey = (g: Group) => `${g.primaryReason}:${g.matchValue}`;
    const chosenWinner = (g: Group) => winner[groupKey(g)] ?? g.suggestedWinnerId;

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>المكرّرون ودمج الحسابات</Typography>
                    <Typography variant="body2" color="text.secondary">
                        وجهٌ وطني، أو هاتف، أو جذر اسم مستخدم، أو اسمٌ ومنطقة — الدمج ينقل السجلات ولا يقطع الإنترنت.
                    </Typography>
                </Box>
                <Button variant="outlined" startIcon={<RefreshIcon />} onClick={load}>إعادة الفحص</Button>
            </Box>

            {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            {report && (
                <Paper sx={{ p: 2, mb: 2 }}>
                    <Box display="flex" gap={1} flexWrap="wrap" alignItems="center">
                        <Chip size="small" icon={<FactIcon />} label={`${report.groupCount ?? 0} مجموعة`} color="primary" />
                        <Chip size="small" variant="outlined" label={`${report.clientsInGroups ?? 0} عميلٌ في مجموعة`} />
                        <Chip size="small" variant="outlined" label={`${report.scannedClients ?? 0} عميلٌ فُحص`} />
                        {report.truncated && <Chip size="small" color="warning" label="القائمة مقطوعة — ارفع maxGroups" />}
                    </Box>
                    {report.note && (
                        <Typography variant="caption" color="text.secondary" sx={{ mt: 1, display: 'block' }}>
                            {report.note}
                        </Typography>
                    )}
                </Paper>
            )}

            {!isAdmin && (
                <Alert severity="info" sx={{ mb: 2 }}>
                    الكشف والتوثيق متاحان لك؛ تنفيذ الدمج وتراجعه محصوران بالإدارة.
                </Alert>
            )}

            {loading ? (
                <Box display="flex" justifyContent="center" py={6}><CircularProgress /></Box>
            ) : groups.length === 0 ? (
                <Alert severity="success">لا مكرّرين ظاهرين بالوجوه الأربعة.</Alert>
            ) : (
                <Box display="grid" gap={2}>
                    {groups.slice(0, shown).map((g, gi) => {
                        const win = chosenWinner(g);
                        return (
                            <Paper key={`${g.primaryReason}-${gi}-${g.matchValue}`} sx={{ p: 2 }}>
                                <Box display="flex" alignItems="center" gap={1} flexWrap="wrap" mb={1}>
                                    <Chip size="small" color={g.confidence === 'high' ? 'error' : 'warning'}
                                        label={g.confidence === 'high' ? 'تطابق قوي' : 'تطابق محتمل'} />
                                    <Typography variant="subtitle1" fontWeight={700}>{g.primaryReasonLabel}</Typography>
                                    <Typography variant="body2" dir="ltr" color="text.secondary">
                                        {g.matchValue || '—'}
                                    </Typography>
                                    {(g.reasonLabels || []).map((l) => (
                                        <Chip key={l} size="small" variant="outlined" label={l} />
                                    ))}
                                </Box>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell align="center">الباقي</TableCell>
                                            <TableCell>اسم المستخدم</TableCell>
                                            <TableCell>الاسم والعنوان</TableCell>
                                            <TableCell>هاتف / وطني</TableCell>
                                            <TableCell align="right">اشتراك/فاتورة/دفعة/تذكرة</TableCell>
                                            <TableCell align="center">التوثيق</TableCell>
                                            <TableCell align="center">الحالة</TableCell>
                                            <TableCell align="center">دمج</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {membersOf(g).map((c) => (
                                            <TableRow key={c.id} hover>
                                                <TableCell align="center">
                                                    <Radio
                                                        checked={win === c.id}
                                                        onChange={() => setWinner((w) => ({ ...w, [groupKey(g)]: c.id }))}
                                                        name={`winner-${gi}`}
                                                        disabled={membersOf(g).length < 2}
                                                    />
                                                </TableCell>
                                                <TableCell>
                                                    <Tooltip title={`رقم ${c.id} · أُنشئ ${fmtDate(c.createdAt)}`}>
                                                        <Typography variant="body2" fontWeight={600} dir="ltr">{c.username}</Typography>
                                                    </Tooltip>
                                                    {c.branchName && (
                                                        <Typography variant="caption" color="text.secondary">{c.branchName}</Typography>
                                                    )}
                                                </TableCell>
                                                <TableCell>
                                                    <Typography variant="body2">{c.fullName || '—'}</Typography>
                                                    <Typography variant="caption" color="text.secondary">
                                                        {[c.city, c.area].filter(Boolean).join(' · ') || '—'}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>
                                                    <Typography variant="body2" dir="ltr">{c.phone || '—'}</Typography>
                                                    <Typography variant="caption" color="text.secondary" dir="ltr">{c.nationalId || '—'}</Typography>
                                                </TableCell>
                                                <TableCell align="right">
                                                    <Typography variant="body2" dir="ltr">
                                                        {c.subscriptions}/{c.invoices}/{c.payments}/{c.tickets}
                                                    </Typography>
                                                    <Typography variant="caption" color="text.secondary">
                                                        الثقل {c.recordWeight} · غير مدفوع {Number(c.unpaidTotal || 0).toLocaleString('ar-EG')}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" variant="outlined"
                                                        color={c.verificationStatus === 'Verified' ? 'success' : c.verificationStatus === 'Rejected' ? 'error' : 'default'}
                                                        label={VER_LABEL[c.verificationStatus || 'Unverified'] || c.verificationStatus} />
                                                </TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" label={c.status || '—'}
                                                        color={c.status === 'Active' ? 'success' : 'default'} />
                                                    {c.activeSubscriptions > 0 && (
                                                        <Typography variant="caption" display="block" color="warning.main">
                                                            {c.activeSubscriptions} نشط
                                                        </Typography>
                                                    )}
                                                </TableCell>
                                                <TableCell align="center">
                                                    {c.id !== win && (
                                                        <Button size="small" variant="outlined" startIcon={<MergeIcon />}
                                                            onClick={() => openPreview(c, win)}>
                                                            معاينة
                                                        </Button>
                                                    )}
                                                    <IconButton size="small" onClick={() => navigate(`/clients/${c.id}/overview`)} title="نظرة 360">
                                                        <LaunchIcon fontSize="small" />
                                                    </IconButton>
                                                </TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            </Paper>
                        );
                    })}
                    {groups.length > shown && (
                        <Box display="flex" justifyContent="center" alignItems="center" gap={1} flexWrap="wrap">
                            <Typography variant="caption" color="text.secondary">
                                تُعرض {shown} من {groups.length} مجموعة — الباقي مذكورٌ في العدّ أعلى الصفحة.
                            </Typography>
                            <Button size="small" variant="outlined" onClick={() => setShown((s) => s + GROUPS_PER_BATCH)}>
                                اعرض {GROUPS_PER_BATCH} مجموعة أخرى
                            </Button>
                        </Box>
                    )}
                </Box>
            )}

            {/* ========== سجل الدمج ========== */}
            <Paper sx={{ p: 2, mt: 3 }}>
                <Typography variant="h6" gutterBottom>سجل الدمج</Typography>
                <Typography variant="caption" color="text.secondary" display="block" mb={1}>
                    كل دمجٍ يبقى شاهداً باسم مَن نفّذه وسببه؛ التراجع يعيد كل صفٍّ إلى صاحبه ويُحيي المغادر.
                </Typography>
                {merges.length === 0 ? (
                    <Typography variant="body2" color="text.secondary">لا دمج بعد.</Typography>
                ) : (
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>#</TableCell>
                                <TableCell>المُدمَج (غادر)</TableCell>
                                <TableCell>إلى (الباقي)</TableCell>
                                <TableCell align="right">صفوف</TableCell>
                                <TableCell>بتصريح</TableCell>
                                <TableCell>المنفّذ</TableCell>
                                <TableCell>التاريخ</TableCell>
                                <TableCell align="center">الحالة</TableCell>
                                <TableCell align="center">تراجع</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {merges.map((m) => (
                                <TableRow key={m.id} hover>
                                    <TableCell>{m.id}</TableCell>
                                    <TableCell>{m.loserName || `عميل ${m.loserClientId}`}</TableCell>
                                    <TableCell>{m.winnerName || `عميل ${m.winnerClientId}`}</TableCell>
                                    <TableCell align="right">{m.rowsMoved}</TableCell>
                                    <TableCell>
                                        {m.forced
                                            ? <Tooltip title={m.forceReason || ''}><Chip size="small" color="warning" variant="outlined" label="تجاوز" /></Tooltip>
                                            : <Typography variant="body2" color="text.secondary">—</Typography>}
                                    </TableCell>
                                    <TableCell>{m.performedBy || '—'}</TableCell>
                                    <TableCell>{fmtDate(m.createdAt)}</TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" label={m.status === 'Undone' ? 'متراجَع عنه' : 'مطبَّق'}
                                            color={m.status === 'Undone' ? 'default' : 'success'}
                                            title={m.status === 'Undone' ? `${m.undoneBy || ''} ${fmtDate(m.undoneAt)}` : ''} />
                                    </TableCell>
                                    <TableCell align="center">
                                        {m.status !== 'Undone' && (
                                            <IconButton size="small" disabled={!isAdmin} onClick={() => setUndoFor(m)} title="تراجع عن الدمج">
                                                <UndoIcon fontSize="small" />
                                            </IconButton>
                                        )}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
            </Paper>

            {/* ========== المعاينة والتنفيذ ========== */}
            <Dialog open={!!plan} onClose={() => setPlan(null)} maxWidth="md" fullWidth>
                <DialogTitle>
                    {plan ? `دمج «${plan.loser.username}» في «${plan.winner?.username || '#' + plan.plan.winnerId}»` : ''}
                </DialogTitle>
                <DialogContent>
                    <InlineError message={error} onClear={() => setError('')} />
                    {plan && (
                        <Box>
                            <Alert severity={plan.plan.blockers.length ? 'error' : 'success'} sx={{ mb: 2 }}>
                                {plan.plan.blockers.length
                                    ? 'المعاينة وجدت حواجز — لا يُنفَّذ إلا بتصريحٍ صريح وسبب مكتوب.'
                                    : `لا حواجز: ${plan.plan.totalRows} صفاً سينتقل.`}
                            </Alert>
                            {plan.plan.blockers.map((b, i) => (
                                <Typography key={i} variant="body2" color="error.main" sx={{ mb: 0.5 }}>• {b}</Typography>
                            ))}
                            <Divider sx={{ my: 1.5 }} />
                            <Box display="grid" gridTemplateColumns={{ xs: '1fr 1fr', md: '1fr 1fr 1fr 1fr' }} gap={1}>
                                {(plan.plan.moves || []).map((mv) => (
                                    <Chip key={mv.tableName} size="small" variant={mv.count ? 'filled' : 'outlined'}
                                        color={mv.count ? 'primary' : 'default'}
                                        label={`${mv.label}: ${mv.count}`} />
                                ))}
                            </Box>
                            <Typography variant="subtitle2" fontWeight={700} sx={{ mt: 2, mb: 0.5 }}>
                                ما لا يلمسه الدمج
                            </Typography>
                            {(plan.plan.notes || []).map((n, i) => (
                                <Typography key={i} variant="caption" display="block" color="text.secondary">• {n}</Typography>
                            ))}
                            {plan.plan.requiresForce && (
                                <Box mt={2}>
                                    <Box display="flex" alignItems="center" gap={1}>
                                        <Checkbox checked={force} onChange={(e) => setForce(e.target.checked)} size="small" />
                                        <Typography variant="body2">
                                            أصرّح بتجاوز الحواجز أعرف أنّ حساب RADIUS يبقى على الراوتر
                                        </Typography>
                                    </Box>
                                    <TextField
                                        fullWidth size="small" sx={{ mt: 1 }} label="سبب التجاوز (لازم)"
                                        helperText="يُحفظ في سجل الدمج والتدقيق ويُعرض على مَن يسأل لاحقاً"
                                        value={reason} onChange={(e) => setReason(e.target.value)}
                                    />
                                </Box>
                            )}
                        </Box>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setPlan(null)}>إغلاق</Button>
                    <Button
                        variant="contained" color="warning" disabled={!isAdmin || busy
                            || (plan?.plan.requiresForce === true && (!force || !reason.trim()))}
                        onClick={applyMerge} startIcon={<MergeIcon />}>
                        {busy ? 'جارٍ التنفيذ…' : 'تنفيذ الدمج'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== تأكيد التراجع ========== */}
            <Dialog open={!!undoFor} onClose={() => setUndoFor(null)} maxWidth="xs" fullWidth>
                <DialogTitle>التراجع عن الدمج #{undoFor?.id}</DialogTitle>
                <DialogContent>
                    <InlineError message={error} onClear={() => setError('')} />
                    <Typography variant="body2" gutterBottom>
                        سيُعاد {undoFor?.rowsMoved} صفاً إلى «{undoFor?.loserName}» ويُحيي حسابه في القائمة
                        وبوابة العميل. قد يكون صاحبُه دفع اشتراكه باسم الباقي خلال هذه المدّة.
                    </Typography>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setUndoFor(null)}>إلغاء</Button>
                    <Button variant="contained" color="error" disabled={busy} onClick={applyUndo} startIcon={<UndoIcon />}>
                        تراجع نهائي
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}
