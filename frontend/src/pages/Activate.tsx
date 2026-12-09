import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Alert, Box, Button, Chip, CircularProgress, Divider, IconButton, InputAdornment,
  Paper, Stack, TextField, Typography,
} from '@mui/material';
import { CheckCircle as CheckIcon, Visibility, VisibilityOff, HourglassBottom as HourIcon } from '@mui/icons-material';
import { useLocation, useSearchParams } from 'react-router-dom';
import api from '../services/api';
import { BrandMark, BrandTagline } from '../components/Brand';
import { brandRibbon } from '../theme/charts';

interface LinkInfo {
  valid: boolean;
  status?: string;
  fullName?: string | null;
  username?: string | null;
  expiresAt?: string | null;
}

const SHAPE = /^[A-Za-z0-9._@#-]+$/;

// نفس قواعد الخادم حرفياً: من كُتب له النموذج ثم رُفضت كلمته فقد استهلك محاولة
// من حدّ الرابط على كلمةٍ كان يمكن أن تُرى خاطئةً قبل إرسالها.
function problem(fresh: string, username?: string | null): string | null {
  if (!fresh) return 'كلمة المرور مطلوبة';
  if (fresh.length < 8 || fresh.length > 64) return 'كلمة المرور بين 8 و64 حرفاً';
  if (!SHAPE.test(fresh)) return 'كلمة المرور: حروف إنكليزية وأرقام و ._@#- فقط';
  if (!/[A-Za-z]/.test(fresh) || !/\d/.test(fresh)) return 'كلمة المرور يجب أن تحتوي حرفاً ورقماً';
  if (username && fresh.toLowerCase() === username.toLowerCase()) return 'كلمة المرور لا يمكن أن تكون اسم المستخدم';
  return null;
}

const fmtDate = (v?: string | null) => {
  if (!v) return '—';
  const d = new Date(v);
  return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};

export default function Activate() {
  const [params] = useSearchParams();
  const location = useLocation();

  // التوكنُ في المُقسَّمِ لا في الاستعلامِ منذ صيغةِ الرابطِ الجديدة: ما بعدَ ‎# لا
  // يسافرُ إلى سجلِّ كادي ولا إلى أيِّ وسيطٍ بينَ الزبونِ واللوحة. والاستعلامُ يبقى
  // مقروءاً لأنَّ روابطَ صدرتْ قبلَ التغييرِ في يدِ الزبائنِ الآن.
  const token = useMemo(() => {
    const fromHash = new URLSearchParams(location.hash.replace(/^#\/?/, '')).get('token');
    return fromHash || params.get('token') || '';
  }, [location.hash, params]);

  const [info, setInfo] = useState<LinkInfo | null>(null);
  const [checking, setChecking] = useState(true);
  const [message, setMessage] = useState('');
  const [error, setError] = useState('');

  const [fresh, setFresh] = useState('');
  const [confirm, setConfirm] = useState('');
  const [show, setShow] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [done, setDone] = useState(false);

  useEffect(() => {
    let alive = true;
    (async () => {
      if (!token) {
        setChecking(false);
        setInfo({ valid: false, status: 'unknown' });
        setMessage('لا رابط في هذا العنوان — اطلب رابطاً جديداً من الإدارة');
        return;
      }
      try {
        const res = await api.post('/client-portal/activation/check', { token });
        if (!alive) return;
        const d = res?.data?.data ?? {};
        setInfo(d);
        setMessage(res?.data?.message || '');
      } catch (err: any) {
        if (!alive) return;
        setInfo({ valid: false, status: 'unknown' });
        setMessage(err?.response?.status === 429
          ? 'كثرت المحاولات على هذا الرابط — انتظر قليلاً ثم أعد المحاولة'
          : err?.response?.data?.message || 'تعذّر التحقق من الرابط — راجع الإدارة');
      } finally {
        if (alive) setChecking(false);
      }
    })();
    return () => { alive = false; };
  }, [token]);

  const ruleError = useMemo(() => (fresh ? problem(fresh, info?.username) : null), [fresh, info?.username]);

  const submit = useCallback(async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    if (!token || !info?.valid) return;
    if (problem(fresh, info.username)) return;
    if (fresh !== confirm) return;
    setSubmitting(true);
    try {
      const res = await api.post('/client-portal/activation', { token, password: fresh, confirmPassword: confirm });
      setDone(true);
      setMessage(res?.data?.message || 'تم التفعيل');
    } catch (err: any) {
      setError(err?.response?.status === 429
        ? 'كثرت المحاولات — انتظر دقائق ثم أعد المحاولة أو اطلب رابطاً جديداً'
        : err?.response?.data?.message || 'تعذّر إتمام التفعيل — راجع الإدارة');
    } finally {
      setSubmitting(false);
    }
  }, [token, info, fresh, confirm]);

  return (
    <Box
      minHeight="100vh"
      display="flex"
      alignItems="center"
      justifyContent="center"
      px={2}
      sx={{
        direction: 'rtl',
        background: (t) => t.palette.mode === 'dark'
          ? `radial-gradient(1100px 520px at 50% -12%, rgba(236,178,18,0.12), transparent 60%), ${t.palette.background.default}`
          : `radial-gradient(1100px 520px at 50% -12%, rgba(236,178,18,0.10), transparent 60%), ${t.palette.background.default}`,
      }}
    >
      <Paper
        elevation={0}
        sx={{
          p: { xs: 3, sm: 4 },
          width: '100%',
          maxWidth: 460,
          border: (t) => `1px solid ${t.palette.divider}`,
          boxShadow: (t) => (t.palette.mode === 'dark'
            ? '0 28px 70px rgba(0,0,0,0.55)'
            : '0 28px 70px rgba(15,23,42,0.12)'),
          position: 'relative',
          overflow: 'hidden',
          '&::before': {
            content: '""',
            position: 'absolute',
            inset: '0 0 auto 0',
            height: 3,
            background: (t) => brandRibbon(t),
          },
        }}
      >
        <Box sx={{ textAlign: 'center', mb: 3 }}>
          <Box component="img" src="/favicon.png" alt="SHAM TECH" sx={{ width: 64, height: 64, mb: 1.5, borderRadius: 2.5 }} />
          <BrandMark sx={{ display: 'block', fontSize: '1.7rem', letterSpacing: '0.05em' }} />
          <BrandTagline sx={{ display: 'block', mt: 0.75 }} />
        </Box>

        {checking ? (
          <Stack alignItems="center" spacing={1.5} sx={{ py: 4 }}>
            <CircularProgress size={26} thickness={4} />
            <Typography variant="body2" color="text.secondary">جارٍ التحقق من الرابط…</Typography>
          </Stack>
        ) : done ? (
          <Stack spacing={2} sx={{ py: 1 }}>
            <Stack direction="row" spacing={1.25} alignItems="center">
              <CheckIcon color="success" />
              <Typography variant="h6" fontWeight={800}>تم التفعيل</Typography>
            </Stack>
            <Typography variant="body2" color="text.secondary">
              {message || 'كلمة مرورك الآن تفتح البوابة والإنترنت معاً.'}
            </Typography>
            <Typography variant="body2" fontWeight={700}>
              {info?.username}
            </Typography>
            <Button variant="contained" fullWidth sx={{ py: 1.2 }} href="/login">
              تسجيل الدخول
            </Button>
          </Stack>
        ) : !info?.valid ? (
          <Stack spacing={2}>
            <Alert severity="warning" variant="outlined" sx={{ fontWeight: 600 }}>
              {message || 'الرابط غير صالح — راجع الإدارة'}
            </Alert>
            <Typography variant="caption" color="text.secondary" display="block">
              رابط التفعيل يُستهلك مرة واحدة، ولا يمكن إعادة استعماله — اطلب رابطاً جديداً من الإدارة.
            </Typography>
            <Button variant="text" fullWidth href="/login">
              العودة إلى تسجيل الدخول
            </Button>
          </Stack>
        ) : (
          <>
            <Typography variant="subtitle1" fontWeight={800}>تفعيل حسابك</Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>
              اختر كلمة مرور لحسابك. هي الكلمة نفسها للبوابة وللاتصال بالإنترنت.
            </Typography>

            <Paper variant="outlined" sx={{ p: 1.25, mb: 2, bgcolor: 'action.hover' }}>
              <Stack spacing={0.5}>
                <Typography variant="body2" fontWeight={700}>{info.fullName || '—'}</Typography>
                <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr', textAlign: 'right' }}>
                  {info.username}
                </Typography>
                <Stack direction="row" alignItems="center" spacing={0.75}>
                  <Chip
                    size="small"
                    variant="outlined"
                    icon={<HourIcon />}
                    label={`صالح حتى ${fmtDate(info.expiresAt)}`}
                  />
                </Stack>
              </Stack>
            </Paper>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Box component="form" onSubmit={submit}>
              <TextField
                margin="normal"
                required
                fullWidth
                label="كلمة المرور الجديدة"
                type={show ? 'text' : 'password'}
                autoComplete="new-password"
                autoFocus
                value={fresh}
                onChange={(e) => setFresh(e.target.value)}
                error={!!fresh && !!ruleError}
                helperText={ruleError || '8 أحرف على الأقل، حرف إنكليزي ورقم، و ._@#- فقط'}
                InputProps={{
                  endAdornment: (
                    <InputAdornment position="end">
                      <IconButton onClick={() => setShow((s) => !s)} edge="end" aria-label={show ? 'إخفاء كلمة المرور' : 'إظهار كلمة المرور'} size="small">
                        {show ? <VisibilityOff /> : <Visibility />}
                      </IconButton>
                    </InputAdornment>
                  ),
                }}
              />
              <TextField
                margin="normal"
                required
                fullWidth
                label="تأكيد كلمة المرور"
                type={show ? 'text' : 'password'}
                autoComplete="new-password"
                value={confirm}
                onChange={(e) => setConfirm(e.target.value)}
                error={!!confirm && confirm !== fresh}
                helperText={confirm && confirm !== fresh ? 'التأكيد لا يطابق الجديدة' : ' '}
              />
              <Divider sx={{ mt: 1 }} />
              <Button
                type="submit"
                fullWidth
                variant="contained"
                sx={{ mt: 2, mb: 1, py: 1.2 }}
                disabled={submitting || !!ruleError || confirm !== fresh}
              >
                {submitting ? <CircularProgress size={22} color="inherit" /> : 'تفعيل الحساب'}
              </Button>
            </Box>
          </>
        )}
      </Paper>
    </Box>
  );
}
