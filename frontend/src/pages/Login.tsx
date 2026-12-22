import React, { useState } from 'react';
import {
  Box,
  TextField,
  Button,
  Paper,
  Alert,
  CircularProgress,
  IconButton,
  InputAdornment,
  Tab,
  Tabs,
  Typography,
  Tooltip,
} from '@mui/material';
import {
  Visibility,
  VisibilityOff,
  Person,
  Lock,
  People,
  ReceiptLong,
  Hub,
  DarkMode,
  LightMode,
} from '@mui/icons-material';
import { useAuth, LoginChallengeError } from '../context/AuthContext';
import { useTheme as useAppTheme } from '../context/ThemeContext';
import { useNavigate } from 'react-router-dom';
import { alpha, keyframes, useTheme } from '@mui/material/styles';
import type { SxProps, Theme } from '@mui/material/styles';
import { BrandMark, BrandTagline } from '../components/Brand';
import AnimatedBackdrop from '../components/AnimatedBackdrop';

const rise = keyframes`
  from { opacity: 0; transform: translateY(16px) scale(0.985); }
  to   { opacity: 1; transform: none; }
`;

// نمطُ الحقلِ الخطّيّ مشتركٌ بينَ اسمِ المستخدم وكلمةِ المرور، فوضعُه في مكانٍ واحدٍ
// يمنعُ أن يتباعدا عندَ أولِ تعديل. ارتفاعُ اللمسِ أربعونَ بكسلًا لأنّ الخطَّ وحدَه ضئيلٌ على الهاتف.
const fieldSx: SxProps<Theme> = {
  mb: 3,
  '& .MuiInputBase-root': { minHeight: 44 },
  '& .MuiInputBase-root::before': {
    borderBottom: '1px solid',
    borderBottomColor: (t: Theme) => (t.palette.mode === 'dark' ? 'rgba(255,255,255,0.24)' : 'rgba(0,0,0,0.22)'),
  },
  '& .MuiInputBase-root:hover::before': { borderBottomColor: (t: Theme) => t.palette.primary.main },
  '& .MuiInputBase-root.Mui-focused::after': {
    borderBottom: '2px solid',
    borderBottomColor: (t: Theme) => t.palette.primary.main,
    // ظلُّ التوهّجِ من اللونِ الأساسيِّ نفسه، فلا يتباعَدُ عن العلامةِ عندَ تعديلِ اللوحة
    filter: (t: Theme) => `drop-shadow(0 7px 11px ${alpha(t.palette.primary.main, 0.45)})`,
  },
  '& .MuiInputLabel-root': { color: (t: Theme) => (t.palette.mode === 'dark' ? 'rgba(255,255,255,0.56)' : t.palette.text.secondary) },
  '& .MuiInputLabel-root.Mui-focused': { color: (t: Theme) => t.palette.primary.main },
};

// زرُّ الختمِ واحدٌ في الحالاتِ الثلاثِ (دخولٌ، ورقةُ سُلَّمٍ، رمزُ توثيقٍ): من تكرّرَ
// تنسيقُهُ في الشيفرةِ تباعَدَ عندَ أولِ تعديلٍ، وصارَ لكلِّ خطوةٍ زرٌّ بلونٍ مختلف.
const submitSx: SxProps<Theme> = {
  mt: 3.5,
  mb: 1,
  py: 1.35,
  borderRadius: '999px',
  borderWidth: 1.6,
  borderColor: 'primary.main',
  // الفاتحُ يلبسُ درجةَ العلامةِ الداكنةَ ليقرأَ فوقَ الأبيض، والداكنُ يلبسُ الفاتحة:
  // كلاهما من اللوحةِ نفسها، فمسارُ accentText المشتركُ في theme.ts هو المتَّبَع هنا.
  color: (t) => (t.palette.mode === 'dark' ? t.palette.primary.light : t.palette.primary.dark),
  fontWeight: 800,
  fontSize: '.98rem',
  letterSpacing: 0,
  transition: 'background-color .2s ease, box-shadow .2s ease',
  '&:hover': {
    borderWidth: 1.6,
    bgcolor: 'primary.main',
    color: 'primary.contrastText',
    boxShadow: (t) => `0 16px 34px -16px ${alpha(t.palette.primary.main, 0.85)}`,
  },
};

const highlights = [
  { icon: <People sx={{ fontSize: 19 }} />, label: 'المشتركون والباقات والتجديدات' },
  { icon: <ReceiptLong sx={{ fontSize: 19 }} />, label: 'الفواتير والمحصّلة اليومية' },
  { icon: <Hub sx={{ fontSize: 19 }} />, label: 'مراقبة الروابط والأبراج' },
];

// الحوافُّ النيونيةُ لا تُرسمُ كإطارٍ كامل، بل قوسانِ عند زاويتين فقط: ذهبيٌّ عند زاويةِ بدايةِ
// القراءة، حيث يبدأُ الناطقُ بالعربية، وفضيٌّ عند زاويةِ نهايتِها. التدرّجُ يمشي على القطر لأنّ مجموعَ
// الإحداثيّتين يزدادُ رتيبًا على طولِ المسار، فيكونُ الذروةُ عندَ الزاويةِ والطرفانِ ذابلان.
// نصفُ قطرِ القوسِ أكبرٌ من تقويرِ البطاقةِ ومتعمَّدٌ ذلك: القوسُ يسبقُ الحافّةَ قليلًا عند
// الزاويةِ فيبدو مرسومًا حولَها لا عليها، وحينَ يصغرُ عنها ينغرسُ داخلَها وتُنقصَمُ السلسلة.
const ARC = 200;
const ARC_PATH_A = 'M 26 0 H 168 A 32 32 0 0 1 200 32 V 174';
const ARC_PATH_B = 'M 0 26 V 168 A 32 32 0 0 0 32 200 H 174';

function EdgeArcs() {
  const theme = useTheme();
  // الإحداثيَّاتُ منطقيَّةٌ لا فيزيائيَّة: القوسُ الذهبيُّ يسكنُ حافَّةَ بدايةِ القراءة، والفضيُّ
  // حافَّةَ نهايتِها، فينقلِبُ موضِعُهما مع الاتجاهِ بلا شرط. لكنَّ نصَّ الـ path مكتوبٌ بإحداثيَّاتٍ
  // فيزيائيَّةٍ لا تعرفُ الاتجاه، فتُقلَّبُ لوحةُ الـ svg أفقيًّا في اللاتينيَّة وحدَها كي تعودَ
  // الزاويةُ المنحنيةُ إلى رأسِ البطاقة؛ وهكذا يبقى المنظرُ العربيُّ مطابقًا تمامًا لما كان.
  const mirror = theme.direction === 'ltr' ? 'scaleX(-1)' : 'none';

  const arc = (d: string, id: string, tone: string, pos: Record<string, string | number>) => (
    <Box sx={{ position: 'absolute', width: ARC, height: ARC, ...pos }}>
      <Box
        component="svg"
        viewBox={`0 0 ${ARC} ${ARC}`}
        sx={{
          position: 'absolute',
          inset: 0,
          width: '100%',
          height: '100%',
          overflow: 'visible',
          transform: mirror,
          filter: `drop-shadow(0 0 6px ${alpha(tone, 0.4)})`,
        }}
      >
        <defs>
          <linearGradient id={id} gradientUnits="userSpaceOnUse" x1="0" y1="0" x2={ARC} y2={ARC}>
            <stop offset="0" stopColor={tone} stopOpacity="0" />
            <stop offset="0.42" stopColor={tone} stopOpacity="1" />
            <stop offset="0.58" stopColor={tone} stopOpacity="1" />
            <stop offset="1" stopColor={tone} stopOpacity="0" />
          </linearGradient>
        </defs>
        <path d={d} fill="none" stroke={`url(#${id})`} strokeWidth="2.4" strokeLinecap="round" />
      </Box>
    </Box>
  );

  return (
    <Box aria-hidden="true" sx={{ position: 'absolute', inset: 0, pointerEvents: 'none', zIndex: 2 }}>
      {arc(ARC_PATH_A, 'shamArcGold', theme.palette.primary.main, { top: 0, insetInlineStart: 0 })}
      {arc(ARC_PATH_B, 'shamArcSilver', theme.palette.secondary.light, { bottom: 0, insetInlineEnd: 0 })}
    </Box>
  );
}

export default function Login() {
  const { login, clientLogin, verifyTwoFactor } = useAuth();
  const { isDarkMode, toggleTheme } = useAppTheme();
  const navigate = useNavigate();
  const [portal, setPortal] = useState(false);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);
  // ورقةُ السُلَّمِ (البندُ 4.6): رقمُها وصورتُها ومرحلتُها. لا تُحفَظُ في حالةٍ عامةٍ
  // لأنَّ الورقةَ تُلزَمُ باسمٍ وعنوانٍ، وتبديلُ الاسمِ يجعلُ الجوابَ عنها لا عنها.
  const [captcha, setCaptcha] = useState<{ id: string; svg: string; stage?: string } | null>(null);
  const [answer, setAnswer] = useState('');
  // ورقةُ البابِ الثاني: كلمةُ السرِّ صحّتْ والجلسةُ لم تُصدَرْ، فهذهِ الورقةُ هي البرهانُ.
  const [twoFa, setTwoFa] = useState<{ challenge: string; expiresInSeconds?: number } | null>(null);
  const [code, setCode] = useState('');

  const goHome = () => navigate(portal ? '/portal' : '/dashboard');

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      const captchaAnswer = captcha ? { captchaId: captcha.id, answer } : undefined;
      if (portal) await clientLogin(username, password, captchaAnswer);
      else await login(username, password, captchaAnswer);
      goHome();
    } catch (err: any) {
      if (err instanceof LoginChallengeError) {
        const c = err.challenge;
        if (c.captchaRequired && c.captchaId && c.captcha) {
          setCaptcha({ id: c.captchaId, svg: c.captcha, stage: c.stage });
          setAnswer('');
        } else if (c.twoFactorRequired && c.challenge) {
          setCaptcha(null);
          setTwoFa({ challenge: c.challenge, expiresInSeconds: c.expiresInSeconds });
          setCode('');
        } else {
          setError(err.message || 'فشل تسجيل الدخول');
        }
      } else {
        // رسالة الخادم عربية، ورسالة axios إنكليزية تقنية لا يفهمها العميل
        setError(err?.response?.data?.message || err?.message || 'فشل تسجيل الدخول');
      }
    } finally {
      setLoading(false);
    }
  };

  const submitCode = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!twoFa) return;
    setError('');
    setLoading(true);
    try {
      await verifyTwoFactor(twoFa.challenge, code);
      goHome();
    } catch (err: any) {
      const message = err?.response?.data?.message || err?.message || 'لم يُقبَلْ الرمزُ';
      setError(message);
      // الورقةُ مستهلَكةٌ أو بائتةٌ: لا معنى لأن تبقى الشاشةُ تطلبُ رمزاً على طلبٍ مات.
      if (err?.response?.status === 401) setTwoFa(null);
    } finally {
      setLoading(false);
    }
  };

  const svgDataUri = captcha
    ? `data:image/svg+xml;charset=utf-8,${encodeURIComponent(captcha.svg)}`
    : '';

  return (
    <Box
      minHeight="100vh"
      display="flex"
      alignItems="center"
      justifyContent="center"
      px={2}
      py={4}
      sx={{ position: 'relative' }}
    >
      <AnimatedBackdrop />

      {/* الوسيطُ يحملُ الحوافَّ خارجَ البطاقة، لأنّ overflow:hidden يقصُّ التوهّجَ عند الزوايا */}
      <Box
        sx={{
          position: 'relative',
          zIndex: 1,
          width: '100%',
          maxWidth: 1020,
          animation: `${rise} 0.5s cubic-bezier(0.2, 0.75, 0.25, 1) both`,
          '@media (prefers-reduced-motion: reduce)': { animation: 'none' },
        }}
      >
        <Paper
          elevation={0}
          sx={{
            display: 'flex',
            width: '100%',
            overflow: 'hidden',
            borderRadius: 6,
            // الحافُّ والظلُّ من اللوحةِ لا من أسودَ ثابت: الظلُّ الثقيلُ صالحٌ على داكنٍ،
            // أمّا على خلفيةٍ فاتحةٍ فيجبُ أن يبقى أعمقَ من الورقِ قليلًا لا بقعةً سوداء.
            border: (t) => `1px solid ${
              t.palette.mode === 'dark'
                ? alpha(t.palette.common.white, 0.1)
                : alpha(t.palette.common.black, 0.07)
            }`,
            boxShadow: (t) => (t.palette.mode === 'dark'
              ? `0 40px 100px ${alpha(t.palette.common.black, 0.62)}`
              : `0 30px 76px -30px ${alpha(t.palette.common.black, 0.3)}`),
          }}
        >
          {/* لوحة العلامة تبقى داكنة في الوضعين، فالشعار مصمَّم على أسود */}
          <Box
            sx={{
              display: { xs: 'none', md: 'flex' },
              flexDirection: 'column',
              justifyContent: 'space-between',
              gap: 4,
              flex: '0 0 44%',
              p: 5,
              color: '#fff',
              position: 'relative',
              background: 'linear-gradient(158deg, #0b0b0f 0%, #06060a 48%, #171104 100%)',
              // الفاصلُ بينَ اللوحتين على الحافّةِ المنطقيّةِ النهائيّة: هو اليسارُ في العربيةِ واليمينُ
              // في اللاتينية، لأنَّ لوحةَ العلامةِ تسبقُ لوحةَ النموذجِ في ترتيبِ القراءة.
              borderInlineEnd: '1px solid rgba(255,255,255,0.07)',
              '&::after': {
                content: '""',
                position: 'absolute',
                inset: 0,
                pointerEvents: 'none',
                background: (t) =>
                  `radial-gradient(560px 380px at 88% 2%, ${alpha(t.palette.primary.main, 0.22)}, transparent 66%)`,
              },
            }}
          >
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, position: 'relative', zIndex: 1 }}>
              <Box
                component="img"
                src="/favicon.png"
                alt="SHAM TECH"
                sx={{ width: 42, height: 42, borderRadius: 2.25 }}
              />
              <BrandMark onDark sx={{ fontSize: '1.25rem', letterSpacing: '0.04em' }} />
            </Box>

            <Box sx={{ position: 'relative', zIndex: 1 }}>
              {/* اللوحةُ داكنةٌ في الوضعين، فدرجةُ العلامةِ عليها هي primary.main في كليهما */}
              <Typography sx={{ fontSize: '.72rem', fontWeight: 700, letterSpacing: '.14em', color: 'primary.main', mb: 1 }}>
                نظام إدارة مزوّد الخدمة
              </Typography>
              <Typography variant="h4" sx={{ color: '#fff', fontWeight: 800, mb: 1 }}>
                مرحبًا بك من جديد
              </Typography>
              <Typography variant="body2" sx={{ color: 'rgba(255,255,255,0.62)', maxWidth: 340 }}>
                اشتراكاتك، فواتيرك، وشبكتك في لوحة واحدة — ادخل ببيانات حسابك.
              </Typography>

              <Box sx={{ mt: 3.5, display: 'grid', gap: 1.5 }}>
                {highlights.map((item) => (
                  <Box key={item.label} sx={{ display: 'flex', alignItems: 'center', gap: 1.5 }}>
                    <Box
                      sx={{
                        display: 'grid',
                        placeItems: 'center',
                        width: 34,
                        height: 34,
                        borderRadius: 2,
                        color: 'primary.main',
                        // الأرضيةُ والحافُّ درجتانِ من اللونِ نفسِه بـ alpha، لا رقمانِ ثابتانِ يتبعانِ العلامة
                        bgcolor: (t) => alpha(t.palette.primary.main, 0.12),
                        border: (t) => `1px solid ${alpha(t.palette.primary.main, 0.22)}`,
                      }}
                    >
                      {item.icon}
                    </Box>
                    <Typography variant="body2" sx={{ color: 'rgba(255,255,255,0.8)' }}>
                      {item.label}
                    </Typography>
                  </Box>
                ))}
              </Box>
            </Box>

            <Box sx={{ position: 'relative', zIndex: 1 }}>
              <BrandTagline onDark sx={{ display: 'block' }} />
            </Box>
          </Box>

          {/* لوحة النموذج تتبع وضع المستخدم ليظلّ التباين مضمونًا */}
          <Box
            sx={{
              flex: 1,
              p: { xs: 3, sm: 4, md: 5 },
              display: 'flex',
              flexDirection: 'column',
              bgcolor: (t) => t.palette.background.paper,
            }}
          >
            <Box sx={{ textAlign: 'center', mb: 2.5, display: { md: 'none' } }}>
              <Box
                component="img"
                src="/favicon.png"
                alt="SHAM TECH"
                sx={{ width: 56, height: 56, mb: 1, borderRadius: 2.5 }}
              />
              <BrandMark sx={{ display: 'block', fontSize: '1.4rem', letterSpacing: '0.05em' }} />
              <BrandTagline sx={{ display: 'block', mt: 0.75 }} />
            </Box>

            {/* بوابتان على جدولَي مستخدمين مختلفين: الدمج في طلب واحد يجعل كلمة
                مرور الموظف تُجرَّب على حسابات العملاء والعكس، ويحرق حدّ المحاولات. */}
            <Tabs
              value={portal ? 1 : 0}
              onChange={(_, v) => { setPortal(v === 1); setError(''); setCaptcha(null); setTwoFa(null); }}
              variant="fullWidth"
              sx={{ mb: 2, '& .MuiTab-root': { minHeight: 44, fontSize: '.88rem' } }}
            >
              <Tab label="الموظفون" />
              <Tab label="العملاء" />
            </Tabs>

            {error && (
              <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                {error}
              </Alert>
            )}

            {/* الحقولُ خطٌّ سفليٌّ لا صناديق: هذا ما يجعل البطاقةَ تتنفّس. الخطُّ يذوبُ في
                الخلفيةِ حتى اللمس، لأنّ خطًّا رماديًّا كاملًا على داكنٍ يجعلُ الحقلَ يبدو معطّلًا. */}
            {/* الحالاتُ الثلاثُ في نموذجٍ واحدٍ لا ثلاثةٌ: من انفصلتِ الورقةُ عن حقولِ
                الاسمِ والكلمةِ ضاعَ السياقُ الذي فُتِحَتْ لأجلِهِ، صارَ على المستخدمِ أن
                يُعيدَ كتابةَ ما كتَبَ، ومن ضاعَ السياقُ في البابِ الثاني عادَ لقائمةِ الدخولِ. */}
            <Box component="form" onSubmit={twoFa ? submitCode : handleSubmit} sx={{ flex: 1 }}>
              {twoFa ? (
                <Box key={twoFa.challenge}>
                  <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                    كلمةُ المرورِ صحيحة، لكنَّ هذا الحسابَ مُفعَّلٌ بالتوثيقِ الثنائيِّ —
                    أدخلْ رمزَ التطبيقِ المؤلَّفَ من ستّةِ أرقامٍ، أو رمزَ استرجاعٍ من عُهدتِكَ إن ضاعَ الجوال.
                  </Typography>
                  <TextField
                    required
                    fullWidth
                    variant="standard"
                    margin="normal"
                    label="رمز التطبيق أو الاسترجاع"
                    inputMode="text"
                    autoComplete="one-time-code"
                    autoFocus
                    value={code}
                    onChange={(e) => setCode(e.target.value)}
                    sx={fieldSx}
                    InputProps={{
                      startAdornment: (
                        <InputAdornment position="start">
                          <Lock fontSize="small" sx={{ color: 'primary.main' }} />
                        </InputAdornment>
                      ),
                    }}
                  />
                  {twoFa.expiresInSeconds ? (
                    <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                      ينتهي هذا الطلبُ بعدَ {Math.ceil(twoFa.expiresInSeconds / 60)} دقيقة؛
                      إن مضتْ فأعِدِ الدخولَ من البداية.
                    </Typography>
                  ) : null}
                </Box>
              ) : (
                <Box>
                  <TextField
                    required
                    fullWidth
                    variant="standard"
                    margin="normal"
                    label="اسم المستخدم"
                    autoComplete="username"
                    autoFocus
                    value={username}
                    onChange={(e) => {
                      setUsername(e.target.value);
                      // الورقةُ سُئِلَتْ لهذا الاسمِ عندَ هذه العثرةِ: من بدّلَ الاسمَ بقيَتْ
                      // أمامَهُ صورةٌ لا يسألُ عنها البابُ الجديدُ، فأجابَ وجوابُهُ لا عن سؤالٍ.
                      if (captcha) { setCaptcha(null); setAnswer(''); }
                    }}
                    sx={fieldSx}
                    InputProps={{
                      startAdornment: (
                        <InputAdornment position="start">
                          <Person fontSize="small" sx={{ color: 'primary.main' }} />
                        </InputAdornment>
                      ),
                    }}
                  />
                  <TextField
                    required
                    fullWidth
                    variant="standard"
                    margin="normal"
                    label="كلمة المرور"
                    type={showPassword ? 'text' : 'password'}
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    sx={fieldSx}
                    InputProps={{
                      startAdornment: (
                        <InputAdornment position="start">
                          <Lock fontSize="small" sx={{ color: 'primary.main' }} />
                        </InputAdornment>
                      ),
                      endAdornment: (
                        <InputAdornment position="end">
                          <IconButton onClick={() => setShowPassword(!showPassword)} edge="end" aria-label="إظهار كلمة المرور">
                            {showPassword ? <VisibilityOff /> : <Visibility />}
                          </IconButton>
                        </InputAdornment>
                      ),
                    }}
                  />

                  {/* الورقةُ صورةٌ لا نصّاً، فمن قرأَ السؤالَ من DOMِ آلةً قرأَهُ من هنا.
                      direction:ltr لأنَّ الرسمَ مكتوبٌ بإحداثيَّاتٍ فيزيائيَّةٍ على كلِّ حال. */}
                  {captcha ? (
                    <Box
                      sx={{
                        mt: 1,
                        p: 2,
                        borderRadius: 3,
                        border: (t) => `1px dashed ${alpha(t.palette.primary.main, 0.45)}`,
                        bgcolor: (t) => alpha(t.palette.primary.main, 0.05),
                      }}
                    >
                      <Typography variant="caption" sx={{ display: 'block', mb: 1.5, color: 'text.secondary' }}>
                        {captcha.stage === 'retry'
                          ? 'لم يُقبَلْ الجوابُ السابق — هذهِ ورقةٌ جديدةٌ، اكتبْ ناتجَها.'
                          : 'تكرّرتِ المحاولاتُ الخاطئة على هذا الاسم، فاكتبْ ناتجَ السؤالِ في الصورة.'}
                      </Typography>
                      <Box
                        component="img"
                        src={svgDataUri}
                        alt="سؤال التحقق: اكتب ناتج العملية الظاهرة"
                        sx={{
                          display: 'block',
                          direction: 'ltr',
                          width: 230,
                          maxWidth: '100%',
                          height: 'auto',
                          mb: 1.5,
                          borderRadius: 1.5,
                        }}
                      />
                      <TextField
                        required
                        fullWidth
                        variant="standard"
                        margin="none"
                        label="ناتج السؤال"
                        inputMode="numeric"
                        autoComplete="off"
                        value={answer}
                        onChange={(e) => setAnswer(e.target.value)}
                        sx={{ ...fieldSx, mb: 0 }}
                      />
                    </Box>
                  ) : null}
                </Box>
              )}

              <Button
                type="submit"
                fullWidth
                variant="outlined"
                sx={submitSx}
                disabled={loading}
              >
                {loading
                  ? <CircularProgress size={22} color="inherit" />
                  : twoFa ? 'تحقّق من الرمز' : captcha ? 'إتمام الدخول' : 'تسجيل الدخول'}
              </Button>

              {twoFa ? (
                <Button
                  type="button"
                  fullWidth
                  size="small"
                  onClick={() => { setTwoFa(null); setCode(''); setPassword(''); setError(''); }}
                  sx={{ color: 'text.secondary', fontWeight: 600 }}
                >
                  رجوعٌ إلى بدايةِ الدخول
                </Button>
              ) : null}
            </Box>

            <Box
              sx={{
                mt: 3,
                pt: 2.5,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'space-between',
                borderTop: (t) => `1px solid ${t.palette.divider}`,
              }}
            >
              <Typography variant="caption" color="text.secondary">
                {portal ? 'دخول بوابة العميل' : 'دخول موظفي اللوحة'}
              </Typography>
              <Tooltip title={isDarkMode ? 'الوضع الفاتح' : 'الوضع الداكن'}>
                <IconButton onClick={toggleTheme} aria-label="تبديل مظهر اللوحة">
                  {isDarkMode ? <LightMode fontSize="small" /> : <DarkMode fontSize="small" />}
                </IconButton>
              </Tooltip>
            </Box>
          </Box>
        </Paper>
        <EdgeArcs />
      </Box>
    </Box>
  );
}
