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
} from '@mui/material';
import { Visibility, VisibilityOff } from '@mui/icons-material';
import { useAuth } from '../context/AuthContext';
import { useNavigate } from 'react-router-dom';
import { BrandMark, BrandTagline } from '../components/Brand';
import { brandRibbon } from '../theme/charts';

export default function Login() {
  const { login, clientLogin } = useAuth();
  const navigate = useNavigate();
  const [portal, setPortal] = useState(false);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setLoading(true);
    try {
      if (portal) {
        await clientLogin(username, password);
        navigate('/portal');
      } else {
        await login(username, password);
        navigate('/dashboard');
      }
    } catch (err: any) {
      // رسالة الخادم عربية، ورسالة axios إنكليزية تقنية لا يفهمها العميل
      setError(err?.response?.data?.message || err?.message || 'فشل تسجيل الدخول');
    } finally {
      setLoading(false);
    }
  };

  return (
    <Box
      minHeight="100vh"
      display="flex"
      alignItems="center"
      justifyContent="center"
      px={2}
      sx={{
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
          maxWidth: 420,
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
          <Box
            component="img"
            src="/favicon.png"
            alt="SHAM TECH"
            sx={{ width: 64, height: 64, mb: 1.5, borderRadius: 2.5 }}
          />
          <BrandMark sx={{ display: 'block', fontSize: '1.7rem', letterSpacing: '0.05em' }} />
          <BrandTagline sx={{ display: 'block', mt: 0.75 }} />
        </Box>

        {/* بوابتان على جدولَي مستخدمين مختلفين: الدمج في طلب واحد يجعل كلمة
            مرور الموظف تُجرَّب على حسابات العملاء والعكس، ويحرق حدّ المحاولات. */}
        <Tabs
          value={portal ? 1 : 0}
          onChange={(_, v) => { setPortal(v === 1); setError(''); }}
          variant="fullWidth"
          sx={{ mb: 1, '& .MuiTab-root': { minHeight: 42, fontSize: '.88rem' } }}
        >
          <Tab label="الموظفون" />
          <Tab label="العملاء" />
        </Tabs>

        {error && (
          <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
            {error}
          </Alert>
        )}

        <Box component="form" onSubmit={handleSubmit}>
          <TextField
            margin="normal"
            required
            fullWidth
            label="اسم المستخدم"
            autoComplete="username"
            autoFocus
            value={username}
            onChange={(e) => setUsername(e.target.value)}
          />
          <TextField
            margin="normal"
            required
            fullWidth
            label="كلمة المرور"
            type={showPassword ? 'text' : 'password'}
            autoComplete="current-password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            InputProps={{
              endAdornment: (
                <InputAdornment position="end">
                  <IconButton onClick={() => setShowPassword(!showPassword)} edge="end" aria-label="إظهار كلمة المرور">
                    {showPassword ? <VisibilityOff /> : <Visibility />}
                  </IconButton>
                </InputAdornment>
              ),
            }}
          />
          <Button
            type="submit"
            fullWidth
            variant="contained"
            sx={{ mt: 3, mb: 1, py: 1.2 }}
            disabled={loading}
          >
            {loading ? <CircularProgress size={22} color="inherit" /> : 'تسجيل الدخول'}
          </Button>
        </Box>
      </Paper>
    </Box>
  );
}
