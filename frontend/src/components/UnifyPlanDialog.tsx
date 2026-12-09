import { useEffect, useState } from 'react';
import {
    Alert, Box, Button, Checkbox, Chip, CircularProgress, Dialog, DialogActions,
    DialogContent, DialogTitle, Divider, FormControlLabel, Paper, Radio, RadioGroup, Stack,
    Table, TableBody, TableCell, TableContainer, TableHead, TableRow, Typography,
} from '@mui/material';
import { MergeType as MergeIcon } from '@mui/icons-material';
import api from '../services/api';
import InlineError from './InlineError';
import { useConfirm } from './Confirm';

interface SpeedGroup {
    speed: string;
    subscribers: number;
}

interface Report {
    targetPlanName?: string;
    targetSpeed?: string;
    matched: number;
    withSubscription: number;
    withoutSubscription: number;
    alreadyOnPlan: number;
    willChange: number;
    changed: number;
    preview: boolean;
    fromPlans: { planId: number; planName: string; subscribers: number }[];
}

const errMsg = (e: any, fallback: string) =>
    e?.response?.data?.message || e?.response?.data?.Message || fallback;

// الصيغةُ كما يقرؤُها الراوترُ حرفاً حرفاً: «4M» غيرُ «4M/4M»، فجمعُهما معاً كان
// يُوهِمُ المُسمِّيَ بأنَّ أهلَ أربعِ ميغا أقلُّ مما في الشبكةِ.
const sameSpeed = (a?: string, b?: string) =>
    (a || '').trim().toLowerCase() === (b || '').trim().toLowerCase();

function CountPill({ label, value, tone }: { label: string; value: number; tone?: 'success' | 'warning' | 'info' }) {
    return (
        <Chip
            size="small"
            color={tone}
            variant={tone ? 'filled' : 'outlined'}
            label={`${label}: ${value}`}
        />
    );
}

/**
 * توحيدُ مسمّى الباقةِ لأهلِ السرعةِ الواحدةِ. المجموعةُ تُقَرَأُ من بطاقةِ RADIUSِ لا من
 * دفترِ الباقاتِ، لأنَّ من غيَّرَ حِملَهُ من شاشةِ المشتركِ بقيَ في دفترِهِ على باقةٍ قديمةٍ
 * — والاسمُ الذي يريدهُ المُشغِّلُ هو ما يسحبُهُ صاحبُهُ فعلاً. المعاينةُ تسبقُ التنفيذَ
 * لأنَّ الأثرَ على مئاتِ البطاقاتِ، والدفعُ إلى الراديوسِ خيارٌ صريحٌ لا يُفعَّلُ وحدَهُ.
 */
export default function UnifyPlanDialog({
    open, plans, initialPlanId, onClose, onDone,
}: {
    open: boolean;
    plans: { id: number; name: string; speed: string }[];
    initialPlanId?: number | null;
    onClose: () => void;
    onDone?: () => void;
}) {
    const ask = useConfirm();
    const [groups, setGroups] = useState<SpeedGroup[]>([]);
    const [speed, setSpeed] = useState('');
    const [planId, setPlanId] = useState<number | null>(initialPlanId ?? null);
    const [pushRadius, setPushRadius] = useState(false);
    const [report, setReport] = useState<Report | null>(null);
    const [busy, setBusy] = useState<'' | 'groups' | 'preview' | 'apply'>('');
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');

    useEffect(() => {
        if (!open) return;
        let alive = true;
        setBusy('groups');
        setError('');
        setMessage('');
        setReport(null);
        api.get('/plans/speed-groups')
            .then((res) => {
                if (!alive) return;
                const items: SpeedGroup[] = res.data?.data?.items ?? [];
                setGroups(items);
                if (items.length > 0) setSpeed(items[0].speed);
            })
            .catch((e) => { if (alive) setError(errMsg(e, 'لم تُقرأْ مجموعاتُ السرعةِ من البطاقاتِ.')); })
            .finally(() => { if (alive) setBusy(''); });
        return () => { alive = false; };
    }, [open]);

    useEffect(() => {
        if (open) setPlanId(initialPlanId ?? null);
    }, [open, initialPlanId]);

    const target = plans.find((p) => p.id === planId) || null;

    // كلُّ تغييرٍ في القرارِ يُبطِلُ المعاينةَ: رقمٌ تحتَ زرٍّ يُلبَسُ قراراً آخرَ
    // خدعةُ شاشةٍ، ومن رأى «سبعةٌ» ثمَّ بدَّلَ الباقةَ ونفَّذَ فقد نقَّطَ على غيرِ ما قرأَ.
    const dropPreview = () => setReport(null);

    const runPreview = async () => {
        if (!target || !speed) return;
        setBusy('preview');
        setError('');
        setMessage('');
        try {
            const res = await api.post(`/plans/${target.id}/unify-clients`, { speed, preview: true });
            setReport(res.data?.data ?? null);
            if (res.data?.message) setMessage(res.data.message);
        } catch (e) {
            setError(errMsg(e, 'تعذّرتْ معاينةُ التوحيدِ.'));
            setReport(null);
        } finally {
            setBusy('');
        }
    };

    const applyUnify = async () => {
        if (!target || !speed || !report) return;
        const count = report.willChange;
        const ok = await ask(
            pushRadius
                ? `ستُنسَبُ ${count} بطاقةً إلى «${target.name}» وستُكتَبُ سرعتُها (${target.speed}) في RADIUSِ الآنَ. التكملةُ على الحِملِ الحيِّ: مَن كانَ على غيرِها تبدَّلَ حملُهُ.`
                : `ستُنسَبُ ${count} بطاقةٌ إلى «${target.name}» في الدفترِ وحدَهُ، وتبقى كلُّ بطاقةٍ في RADIUSِ على سرعتها كما هي.`,
            { danger: pushRadius },
        );
        if (!ok) return;

        setBusy('apply');
        setError('');
        try {
            const res = await api.post(`/plans/${target.id}/unify-clients`,
                { speed, preview: false, pushRadius });
            setReport(res.data?.data ?? null);
            setMessage(res.data?.message || 'وُحِّدَ المسمّى.');
            onDone?.();
        } catch (e) {
            setError(errMsg(e, 'التوحيدُ مرفوضٌ، ولم يتغيّرْ شيءٌ.'));
        } finally {
            setBusy('');
        }
    };

    const speedMismatch = !!target && !!speed && !sameSpeed(target.speed, speed);

    return (
        <Dialog open={open} onClose={onClose} fullWidth maxWidth="md">
            <DialogTitle sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
                <MergeIcon fontSize="small" />
                توحيدُ مسمّى الباقةِ لأهلِ السرعةِ الواحدةِ
            </DialogTitle>
            <DialogContent dividers>
                <InlineError message={error} onClear={() => setError('')} />
                {message && (
                    <Alert severity="success" sx={{ mb: 2 }} onClose={() => setMessage('')}>
                        {message}
                    </Alert>
                )}

                <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                    الأرقامُ هنا مقيسةٌ من سطرِ <b>Mikrotik-Rate-Limit</b> في بطاقةِ كلِّ مشتركٍ،
                    لا من دفترِ الباقاتِ: فمن رفعَ حِملَهُ من شاشةِ المشتركِ بقيَ باقتَهُ القديمةَ
                    اسمًا. التوحيدُ يُغيّرُ اسمَ الباقةِ في الاشتراكِ الحاكمِ فقط.
                </Typography>

                {busy === 'groups' ? (
                    <Box sx={{ display: 'flex', justifyContent: 'center', py: 4 }}>
                        <CircularProgress size={26} />
                    </Box>
                ) : groups.length === 0 ? (
                    <Alert severity="info" sx={{ mb: 2 }}>
                        لا سطرَ سرعةٍ في بطاقاتِ RADIUSِ، فلا مجموعةً تُوحَّدُ. أمّا اختيارُ
                        المشتركين واحداً واحداً فهو من صفحةِ العملاءِ.
                    </Alert>
                ) : (
                    <>
                        <Typography variant="subtitle2" sx={{ mb: 1 }}>مَن تُوحَّدُ باقتُهم؟</Typography>
                        <RadioGroup value={speed} onChange={(e) => { setSpeed(e.target.value); dropPreview(); }}>
                            <Box sx={{ maxHeight: 190, overflow: 'auto', px: 1 }}>
                                {groups.map((g) => (
                                    <FormControlLabel
                                        key={g.speed}
                                        value={g.speed}
                                        control={<Radio size="small" />}
                                        label={
                                            <Stack direction="row" spacing={1} alignItems="center">
                                                <Typography variant="body2" sx={{ fontFamily: 'monospace' }}>
                                                    {g.speed}
                                                </Typography>
                                                <Chip size="small" variant="outlined" label={`${g.subscribers} مشتركاً`} />
                                            </Stack>
                                        }
                                    />
                                ))}
                            </Box>
                        </RadioGroup>

                        <Divider sx={{ my: 2 }} />

                        <Typography variant="subtitle2" sx={{ mb: 1 }}>إلى أيِّ باقةٍ في الدفترِ؟</Typography>
                        <RadioGroup value={planId ?? ''} onChange={(e) => { setPlanId(Number(e.target.value)); dropPreview(); }}>
                            <Box sx={{ maxHeight: 170, overflow: 'auto', px: 1 }}>
                                {plans.map((p) => (
                                    <FormControlLabel
                                        key={p.id}
                                        value={p.id}
                                        control={<Radio size="small" />}
                                        label={
                                            <Stack direction="row" spacing={1} alignItems="center">
                                                <Typography variant="body2">{p.name}</Typography>
                                                <Chip size="small" variant="outlined" label={p.speed || 'بلا سرعةٍ'} />
                                            </Stack>
                                        }
                                    />
                                ))}
                            </Box>
                        </RadioGroup>

                        {speedMismatch && (
                            <Alert severity="warning" sx={{ mt: 1 }}>
                                الباقةُ «{target?.name}» مكتوبةٌ بسرعةِ {target?.speed || '—'} في الدفترِ،
                                والمجموعةُ المختارةُ تسحبُ {speed}. الاسمُ سيتوحَّدُ والحِملُ يبقى
                                مختلفاً: صحّحْ سرعةَ الباقةِ أو اخترْ باقةً أخرى إن أردتَ تطابقاً.
                            </Alert>
                        )}

                        <FormControlLabel
                            sx={{ mt: 1.5 }}
                            control={
                                <Checkbox
                                    size="small"
                                    checked={pushRadius}
                                    disabled={!target || !target.speed}
                                    onChange={(e) => { setPushRadius(e.target.checked); dropPreview(); }}
                                />
                            }
                            label={
                                <Typography variant="body2">
                                    ادفعْ سرعةَ الباقةِ إلى البطاقاتِ بعدَ التسميةِ
                                    {target?.speed ? ` (${target.speed})` : ' — تحتاجُ سرعةً مكتوبةً في الباقةِ'}
                                </Typography>
                            }
                        />
                        <Typography variant="caption" color="text.secondary" display="block" sx={{ mr: 4.5 }}>
                            مطفأٌ افتراضياً: تغييرُ الاسمِ قرارُ دفترٍ، وتغييرُ الحِملِ قرارُ شبكةٍ
                            يمسُّ ما يسحبُهُ المشتركُ الآنَ.
                        </Typography>

                        <Box sx={{ mt: 2 }}>
                            <Button
                                variant="outlined"
                                onClick={runPreview}
                                disabled={!target || !speed || busy !== ''}
                                startIcon={busy === 'preview' ? <CircularProgress size={16} /> : undefined}
                            >
                                معاينةٌ قبلَ التنفيذِ
                            </Button>
                        </Box>
                    </>
                )}

                {report && (
                    <>
                        <Divider sx={{ my: 2 }} />
                        <Typography variant="subtitle2" sx={{ mb: 1 }}>
                            {report.preview ? 'ما سيحدثُ لو نفّذتَ:' : 'ما فُعِلَ:'}
                        </Typography>
                        <Stack direction="row" spacing={1} sx={{ flexWrap: 'wrap', gap: 1, mb: 2 }}>
                            <CountPill label="مقصودٌ بالسرعةِ" value={report.matched} />
                            <CountPill label="سيبرحُ باقتَهُ" value={report.willChange} tone="warning" />
                            <CountPill label="على الباقةِ سلفاً" value={report.alreadyOnPlan} />
                            <CountPill label="أُسنِدَ الآنَ" value={report.changed} tone="success" />
                            {report.withoutSubscription > 0 && (
                                <CountPill label="بلا اشتراكٍ في الدفترِ" value={report.withoutSubscription} tone="info" />
                            )}
                        </Stack>

                        {report.fromPlans?.length > 0 && (
                            <TableContainer component={Paper} variant="outlined" sx={{ mb: 1 }}>
                                <Table size="small">
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>من باقةٍ</TableCell>
                                            <TableCell align="right">كم مشتركاً</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {report.fromPlans.map((r) => (
                                            <TableRow key={r.planId}>
                                                <TableCell>{r.planName}</TableCell>
                                                <TableCell align="right">{r.subscribers}</TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            </TableContainer>
                        )}
                    </>
                )}
            </DialogContent>
            <DialogActions>
                <Button onClick={onClose}>إغلاق</Button>
                <Button
                    variant="contained"
                    onClick={applyUnify}
                    disabled={!report || !report.preview || report.willChange === 0 || busy !== ''}
                    startIcon={busy === 'apply' ? <CircularProgress size={16} /> : <MergeIcon />}
                >
                    نفّذِ التوحيدَ
                </Button>
            </DialogActions>
        </Dialog>
    );
}
