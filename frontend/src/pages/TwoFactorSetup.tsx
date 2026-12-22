import { useCallback, useEffect, useState } from 'react';
import {
    Alert, Box, Button, Card, CardContent, Chip, CircularProgress, Divider,
    Stack, TextField, Typography,
} from '@mui/material';
import {
    Key as KeyIcon, QrCode2 as QrIcon, ContentCopy as CopyIcon,
    Download as DownloadIcon, Refresh as RefreshIcon, Shield as ShieldIcon,
    LockOpen as UnlockIcon,
} from '@mui/icons-material';
import { QRCodeSVG } from 'qrcode.react';
import api from '../services/api';
import InlineError from '../components/InlineError';

interface Status {
    enabled: boolean;
    enabledAt?: string | null;
    recoveryRemaining: number;
    recoveryTotal: number;
    issuer?: string;
}

interface Setup {
    secret: string;
    uri: string;
    issuer?: string;
    message?: string;
}

interface CodesIssued {
    codes: string[];
    message?: string;
}

type Action = '' | 'start' | 'confirm' | 'disable' | 'reset';

/** الجوابُ ApiResponseٌ مُغلَّفٌ في axios: طبقتانِ عندَ الجملةِ الواحدةِ لا ثلاثٌ، فالحرفُ يبقى حرفاً. */
const payload = (response: any) => response?.data?.data ?? response?.data ?? response;

const errText = (err: any, fallback: string) =>
    err?.response?.data?.message || err?.message || fallback;

/**
 * تاريخٌ يُقرأُ بالعربية على لوحةٍ عربيةٍ، وبلا استثناءٍ إن رُمِيَتْ يدٌ بخامٍ في الجواب.
 */
function when(value?: string | null) {
    if (!value) return 'غير مُسجَّل';
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return value;
    return date.toLocaleString('ar', { dateStyle: 'long', timeStyle: 'short' });
}

/**
 * صفحةُ البابِ الثاني لحسابِ الموظفِ نفسِه. لا صلاحيةٍ فيها ولا قائمةِ أسماء:
 * كلُّ منفذٍ يقرأُ صاحبَ الجلسةِ من التوكنِ، فلا معنى لشاشةٍ تُديرُ حسابَ غيرِها.
 *
 * السرُّ ورموزُ الاسترجاعِ تُرى مرةً واحدةً في هذهِ الرحلةِ لا في كلِّ فتحٍ للصفحة:
 * الخادمُ لا يخزّنُها نصّاً (بصماتٌ فقط)، فلو ضاعَت الشاشةُ فلا سبيلَ إلى استرجاعِها
 * إلا بإلغاءٍ وإعادةِ تفعيلٍ — وهذا مقصودٌ، وإلا صارتِ الصفحةُ ملفّاً مكشوفاً على الشاشة.
 */
export default function TwoFactorSetup() {
    const [status, setStatus] = useState<Status | null>(null);
    const [setup, setSetup] = useState<Setup | null>(null);
    const [codes, setCodes] = useState<CodesIssued | null>(null);
    const [note, setNote] = useState('');
    const [error, setError] = useState('');
    const [loading, setLoading] = useState(true);
    const [busy, setBusy] = useState<Action>('');
    const [confirmCode, setConfirmCode] = useState('');
    const [proofCode, setProofCode] = useState('');

    const loadStatus = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const response = await api.get('/auth/2fa/status');
            setStatus(payload(response) as Status);
        } catch (err: any) {
            setError(errText(err, 'لم تُقرَأْ حالةُ التوثيقِ الخطويِّ لهذا الحساب.'));
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => { void loadStatus(); }, [loadStatus]);

    const start = async () => {
        setBusy('start');
        setError('');
        setNote('');
        try {
            const response = await api.post('/auth/2fa/setup', {});
            const body = payload(response);
            // uri هو ما يقرؤُهُ التطبيقَ، وسِجلُّ QR لا يُخزَّن: من مسحَ رمزاً قديمًا
            // علِقَ على سرٍّ ماتَ في إعادةِ المحاولة.
            setSetup({ secret: body?.secret ?? '', uri: body?.uri ?? '', issuer: body?.issuer });
            setConfirmCode('');
            setCodes(null);
        } catch (err: any) {
            setError(errText(err, 'لم يبدأْ تفعيلُ التوثيقِ الخطويِّ.'));
        } finally {
            setBusy('');
        }
    };

    const confirm = async (event: React.FormEvent) => {
        event.preventDefault();
        setBusy('confirm');
        setError('');
        try {
            const response = await api.post('/auth/2fa/setup/confirm', { code: confirmCode.trim() });
            const body = payload(response);
            setCodes({ codes: body?.codes ?? [], message: body?.message });
            setSetup(null);
            setConfirmCode('');
            setNote(body?.message ?? 'فُعِّلَ التوثيقُ الخطويُّ.');
            await loadStatus();
        } catch (err: any) {
            setError(errText(err, 'لم يُقبَلِ الرمزُ — تأكدْ من وقتِ الهاتفِ ثم أعدِ المحاولة.'));
        } finally {
            setBusy('');
        }
    };

    /** إلغاءٌ وتجديدٌ برهانٌ واحدٌ لهما: رمزٌ حيٌّ أو رمزُ استرجاع، فلا يُفتحُ بابٌ بتوكنٍ مسروق. */
    const runWithProof = async (action: 'disable' | 'reset') => {
        setBusy(action);
        setError('');
        setNote('');
        try {
            const path = action === 'disable' ? '/auth/2fa/disable' : '/auth/2fa/recovery/reset';
            const response = await api.post(path, { code: proofCode.trim() });
            const body = payload(response);
            if (action === 'disable') {
                setCodes(null);
                setSetup(null);
                setNote(typeof body === 'string' ? body : (body?.message ?? 'أُلغيَ التوثيقُ الخطويُّ.'));
            } else {
                setCodes({ codes: body?.codes ?? [], message: body?.message });
                setNote('');
            }
            setProofCode('');
            await loadStatus();
        } catch (err: any) {
            setError(errText(err, action === 'disable'
                ? 'لم يُلغَ التوثيقُ الخطويُّ — يحتاجُ إلغاءٌ إلى رمزٍ حيٍّ أو رمزِ استرجاع.'
                : 'لم تتجدَّدْ رموزُ الاسترجاع.'));
        } finally {
            setBusy('');
        }
    };

    const copy = async (text: string) => {
        try {
            await navigator.clipboard.writeText(text);
            setError('');
            setNote('نُسِخَ إلى الحافظة — لا تتركْها مفتوحةً في مكانٍ عام.');
        } catch {
            setNote('');
            setError('المتصفحُ منعَ النسخَ التلقائيَّ، فاقرأِ القيمةَ وانقلْها بيدِك.');
        }
    };

    const download = () => {
        if (!codes?.codes?.length) return;
        const blob = new Blob([codes.codes.join('\n') + '\n'], { type: 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url;
        link.download = 'shamstc-recovery-codes.txt';
        link.click();
        URL.revokeObjectURL(url);
    };

    const enabled = !!status?.enabled;
    const lowRecovery = enabled && (status?.recoveryRemaining ?? 0) <= 2;

    return (
        <Box p={{ xs: 2, sm: 3 }}>
            <Stack direction="row" spacing={2} alignItems="center" sx={{ mb: 3 }}>
                <ShieldIcon sx={{ color: 'primary.main' }} />
                <Box sx={{ flex: 1 }}>
                    <Typography variant="h5" sx={{ fontWeight: 800 }}>التوثيقُ الخطويّ</Typography>
                    <Typography variant="body2" color="text.secondary">
                    بابٌ ثانٍ لحسابِكَ: كلمةُ السرِّ وحدَها لا تكفي، والبرهانُ رمزٌ يتجدَّدُ كلَّ ثلاثينَ ثانيةً في تطبيقِ المصادقة.
                </Typography>
                </Box>
                {loading
                    ? <CircularProgress size={22} />
                    : (
                        <Chip
                            size="small"
                            color={enabled ? 'success' : 'warning'}
                            label={enabled ? 'مُفعَّل' : 'غيرُ مُفعَّل'}
                        />
                    )}
            </Stack>

            <InlineError message={error} onClear={() => setError('')} />
            {note && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setNote('')}>{note}</Alert>}

            {loading && !status ? (
                <Box display="flex" justifyContent="center" py={6}><CircularProgress /></Box>
            ) : (
                <Stack spacing={2.5} sx={{ maxWidth: 780 }}>
                    <Card>
                        <CardContent>
                            <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 1.5 }}>حالةُ الحساب</Typography>
                            <Stack spacing={0.75}>
                                <Typography variant="body2">
                                    الحالة: {enabled ? 'مُفعَّلٌ منذ ' + when(status?.enabledAt) : 'الدخولُ بكلمةِ السرِّ وحدَها'}
                                </Typography>
                                {enabled && (
                                    <Typography variant="body2">
                                        رموزُ الاسترجاعُ المتبقّية: {status?.recoveryRemaining ?? 0} من {status?.recoveryTotal ?? 10}
                                    </Typography>
                                )}
                                {status?.issuer && (
                                    <Typography variant="body2" color="text.secondary">
                                        المُصدِرُ في التطبيق: {status.issuer}
                                    </Typography>
                                )}
                            </Stack>
                            {lowRecovery && (
                                <Alert severity="warning" sx={{ mt: 2 }}>
                                    رموزُ الاسترجاعِ على وشكِ النفاد. من ضاعَ جوالُ ولم يبقَ رمزٌ لا سبيلَ إلى حسابِه إلا بتدخُّلِ الإدارة.
                                </Alert>
                            )}
                        </CardContent>
                    </Card>

                    {!enabled && !setup && (
                        <Card>
                            <CardContent>
                                <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 1 }}>
                                    لم يبدأِ التفعيل
                                </Typography>
                                <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                                    اضغطْ «بدءُ التفعيل»: يظهرُ رمزٌ تُصوّرُهُ بتطبيقِ المصادقةِ (Google Authenticator، FreeOTP، Authy…)
                                    ثم تُؤكِّدُ الخطوةَ برمزٍ حيّ. لا يفتحُ الحسابُ بابَهُ الثاني قبلَ أن تُبرهِنَ أنّكَ تستطيعُ فتحَه.
                                </Typography>
                                <Button
                                    variant="contained"
                                    startIcon={busy === 'start' ? <CircularProgress size={18} color="inherit" /> : <QrIcon />}
                                    disabled={busy !== ''}
                                    onClick={start}
                                >
                                    بدءُ التفعيل
                                </Button>
                            </CardContent>
                        </Card>
                    )}

                    {setup && (
                        <Card>
                            <CardContent>
                                <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 2 }}>
                                    أضِفْ حسابَكَ إلى تطبيقِ المصادقة
                                </Typography>
                                <Stack direction={{ xs: 'column', sm: 'row' }} spacing={3} alignItems="flex-start">
                                    <Box sx={{ p: 1.5, bgcolor: '#fff', borderRadius: 2, border: '1px solid rgba(0,0,0,0.08)' }}>
                                        {setup.uri
                                            ? <QRCodeSVG value={setup.uri} size={168} marginSize={1} title="رمزُ QR للتطبيقِ المصادق" />
                                            : <Typography variant="caption" color="error">لم يصلْ رمزُ QR — انقلِ السرَّ يدويّاً.</Typography>}
                                    </Box>
                                    <Box sx={{ minWidth: 0, flex: 1 }}>
                                        <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                                            أو أدخلِ السرَّ يدويّاً (Base32):
                                        </Typography>
                                        <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 2 }}>
                                            <Typography
                                                component="code"
                                                sx={{
                                                    fontFamily: 'monospace', fontSize: '.95rem', fontWeight: 700, letterSpacing: '.06em',
                                                    px: 1, py: .5, bgcolor: 'action.hover', borderRadius: 1, wordBreak: 'break-all',
                                                }}
                                            >
                                                {setup.secret}
                                            </Typography>
                                            <Button size="small" startIcon={<CopyIcon />} onClick={() => copy(setup.secret)}>
                                                نسخ
                                            </Button>
                                        </Stack>
                                        <Box component="form" onSubmit={confirm}>
                                            <TextField
                                                label="رمز التطبيق الآن"
                                                inputMode="numeric"
                                                autoComplete="one-time-code"
                                                value={confirmCode}
                                                onChange={(e) => setConfirmCode(e.target.value)}
                                                size="small"
                                                sx={{ maxWidth: 220, mb: 2, direction: 'ltr' }}
                                            />
                                            <Stack direction="row" spacing={1}>
                                                <Button
                                                    type="submit"
                                                    variant="contained"
                                                    disabled={busy !== '' || confirmCode.trim().length < 4}
                                                    startIcon={busy === 'confirm' ? <CircularProgress size={18} color="inherit" /> : <KeyIcon />}
                                                >
                                                    تأكيدُ التفعيل
                                                </Button>
                                                <Button
                                                    type="button"
                                                    color="inherit"
                                                    onClick={() => { setSetup(null); setConfirmCode(''); }}
                                                >
                                                    إلغاءُ هذه المحاولة
                                                </Button>
                                            </Stack>
                                        </Box>
                                    </Box>
                                </Stack>
                            </CardContent>
                        </Card>
                    )}

                    {codes && codes.codes.length > 0 && (
                        <Card>
                            <CardContent>
                                <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 1 }}>
                                    رموزُ الاسترجاعِ — تُرى مرةً واحدة
                                </Typography>
                                <Alert severity="warning" sx={{ mb: 2 }}>
                                    احفظْها في مكانٍ آمنٍ (مديرُ كلماتِ السرِّ أفضلُ من لقطةِ شاشة). لن تُعرَضَ هذهِ الرموزُ نصّاً
                                    بعدَ الآن، ولا تُستعمَلُ إلا مرةً واحدةً كلُّها عندَ ضياعِ الجوال.
                                </Alert>
                                <Box
                                    sx={{
                                        display: 'grid', gap: 1,
                                        gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' },
                                        fontFamily: 'monospace', direction: 'ltr', textAlign: 'start',
                                    }}
                                >
                                    {codes.codes.map((code) => (
                                        <Typography key={code} variant="body2" sx={{ px: 1, py: .5, bgcolor: 'action.hover', borderRadius: 1 }}>
                                            {code}
                                        </Typography>
                                    ))}
                                </Box>
                                <Stack direction="row" spacing={1} sx={{ mt: 2 }}>
                                    <Button size="small" startIcon={<CopyIcon />} onClick={() => copy(codes.codes.join('\n'))}>
                                        نسخُ الكل
                                    </Button>
                                    <Button size="small" startIcon={<DownloadIcon />} onClick={download}>
                                        تنزيلُ ملفٍّ نصّيّ
                                    </Button>
                                    <Button size="small" color="inherit" onClick={() => setCodes(null)}>
                                        حفظتُها — أخفِها
                                    </Button>
                                </Stack>
                            </CardContent>
                        </Card>
                    )}

                    {enabled && (
                        <Card>
                            <CardContent>
                                <Typography variant="subtitle2" sx={{ fontWeight: 800, mb: 2 }}>إدارةُ البابِ الثاني</Typography>
                                <TextField
                                    label="رمز التطبيق أو رمزُ استرجاع"
                                    inputMode="numeric"
                                    autoComplete="one-time-code"
                                    value={proofCode}
                                    onChange={(e) => setProofCode(e.target.value)}
                                    size="small"
                                    sx={{ maxWidth: 260, mb: 2, direction: 'ltr' }}
                                />
                                <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1}>
                                    <Button
                                        variant="outlined"
                                        disabled={busy !== '' || proofCode.trim().length < 4}
                                        startIcon={busy === 'reset' ? <CircularProgress size={18} color="inherit" /> : <RefreshIcon />}
                                        onClick={() => runWithProof('reset')}
                                    >
                                        تجديدُ رموزِ الاسترجاع
                                    </Button>
                                    <Button
                                        variant="outlined"
                                        color="error"
                                        disabled={busy !== '' || proofCode.trim().length < 4}
                                        startIcon={busy === 'disable' ? <CircularProgress size={18} color="inherit" /> : <UnlockIcon />}
                                        onClick={() => runWithProof('disable')}
                                    >
                                        إلغاءُ التوثيقِ الخطويّ
                                    </Button>
                                </Stack>
                                <Divider sx={{ my: 2 }} />
                                <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                                    التجديدُ يُمحِي العشرةَ القديمةَ كلَّها ويصدرُ عشرةً جديدة؛ والإلغاءُ يمحوُ السرَّ والبطاقةَ معاً،
                                    فمن استرجعَ جوالَهُ بعدَ إلغاءٍ يبدأُ من رمزِ QR جديدٍ لا على سرٍّ نصفِ منسيّ.
                                </Typography>
                            </CardContent>
                        </Card>
                    )}
                </Stack>
            )}
        </Box>
    );
}
