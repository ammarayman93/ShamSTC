import { createTheme, alpha } from '@mui/material/styles';
import type { Components, Theme } from '@mui/material/styles';

// لوحة الألوان المتقدمة
// مقاسة من الشعار نفسه (SHAM TECH): ذهبي #ECB212 · فضي #BFC0C4 · خلف أسود.
export const colors = {
  // الألوان الأساسية
  primary: {
    main: '#ECB212',      // ذهبي الشعار — لون العلامة الأساسي
    light: '#F0D063',
    dark: '#855300',
    contrastText: '#1A1200', // الذهبي فاتح، فالنص فوقه يجب أن يكون داكناً
  },
  secondary: {
    main: '#BFC0C4',      // فضي الشعار
    light: '#E4E5E8',
    dark: '#6A6B6F',
    contrastText: '#141416',
  },

  // الألوان الداعمة
  success: {
    main: '#10b981',
    light: '#34d399',
    dark: '#059669',
  },
  warning: {
    main: '#f97316',      // برتقالي: تحذير لا يلبس لبس اللون الذهبي للعلامة
    light: '#fb923c',
    dark: '#c2410c',
  },
  error: {
    main: '#ef4444',
    light: '#f87171',
    dark: '#dc2626',
  },
  info: {
    main: '#3b82f6',
    light: '#60a5fa',
    dark: '#2563eb',
  },

  // الألوان المحايدة
  neutral: {
    50: '#f9fafb',
    100: '#f3f4f6',
    200: '#e5e7eb',
    300: '#d1d5db',
    400: '#9ca3af',
    500: '#6b7280',
    600: '#4b5563',
    700: '#374151',
    800: '#1f2937',
    900: '#111827',
  },

  // خلفيات
  background: {
    light: '#f7f7f5',
    dark: '#0b0b0d',
  },
};

// الأنماط المشتركة
// كل قيمة تُشتق من الـ palette لا من hex ثابت، وإلا يسري لون الوضع الفاتح على الداكن.
// الذهبي سطحٌ ممتاز (زرٌ نصّه داكن) لكنه باهت كنصّ فوق الأبيض — فالمكتوب بلون العلامة يسحب العنبري الداكن
const accentText = (theme: any) => (theme.palette.mode === 'light' ? theme.palette.primary.dark : theme.palette.primary.main);

const sharedComponents: Components<Omit<Theme, 'components'>> = {
  MuiCssBaseline: {
    styleOverrides: {
      html: { scrollBehavior: 'smooth' },
      '::selection': { background: alpha('#ECB212', 0.28) },
      // حلقة تركيز مرئية: التنقل بالكيبورد سمة لوحة احترافية
      ':focus-visible': {
        outline: '2px solid #ECB212',
        outlineOffset: '2px',
      },
    },
  },
  MuiButton: {
    defaultProps: { disableElevation: true },
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 12,
        padding: '10px 20px',
        fontWeight: 600,
        textTransform: 'none' as const,
        // لا letter-spacing للنص العربي: الحروف تتفكك
        letterSpacing: 0,
        transition: theme.transitions.create(['background-color', 'border-color', 'box-shadow'], {
          duration: theme.transitions.duration.short,
        }),
        '&:disabled': {
          opacity: 0.55,
        },
      }),
      contained: {
        boxShadow: 'none',
        '&:hover': { boxShadow: 'none' },
      },
      containedPrimary: ({ theme }: any) => ({
        '&:hover': { backgroundColor: theme.palette.primary.dark, color: '#FFF8E1' },
      }),
      textPrimary: ({ theme }: any) => ({ color: accentText(theme) }),
      outlinedPrimary: ({ theme }: any) => ({
        color: accentText(theme),
        borderColor: alpha(theme.palette.primary.main, 0.55),
      }),
      sizeSmall: { padding: '6px 14px', borderRadius: 10 },
      // اللوحةُ كلُّها من اليمينِ، فالهامشُ يُقاسُ من جهةِ البدايةِ لا من اليسارِ:
      // «marginRight: 8» كانت تدفعُ الأيقونةَ إلى طرفِ الزرِّ وتُلصِقُ الكلمةَ بها.
      startIcon: { marginInlineStart: 0, marginInlineEnd: 8 },
    },
  },
  MuiIconButton: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        color: theme.palette.text.secondary,
        '&:hover': {
          backgroundColor: alpha(theme.palette.primary.main, 0.1),
          color: theme.palette.primary.main,
        },
      }),
    },
  },
  MuiCard: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 16,
        border: `1px solid ${theme.palette.divider}`,
        boxShadow: 'none',
        transition: theme.transitions.create(['border-color', 'box-shadow'], {
          duration: theme.transitions.duration.short,
        }),
        // كان يرفع البطاقة 4 بكسل عند المرور: كل اللوحة تهتز. احترافي = ثابت.
        '&:hover': {
          borderColor: alpha(theme.palette.primary.main, 0.45),
        },
      }),
    },
  },
  MuiPaper: {
    styleOverrides: {
      root: {
        borderRadius: 16,
        backgroundImage: 'none',
      },
      outlined: { borderColor: 'rgba(128,128,128,0.22)' },
    },
  },
  MuiTable: {
    styleOverrides: {
      root: { borderCollapse: 'separate' as const, borderSpacing: 0 },
    },
  },
  MuiTableCell: {
    defaultProps: { size: 'medium' as const },
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderBottom: `1px solid ${theme.palette.divider}`,
        padding: '13px 16px',
        fontSize: '0.875rem',
        // أرقام مالية بمسافات ثابتة = أعمدة تصطفّ للعين
        fontVariantNumeric: 'tabular-nums',
      }),
      head: ({ theme }: any) => ({
        // رأس الجدول ثابت أثناء التمرير داخل الحاوية
        position: 'sticky',
        top: 0,
        zIndex: 2,
        backgroundColor: alpha(theme.palette.text.primary, theme.palette.mode === 'light' ? 0.04 : 0.06),
        color: theme.palette.text.secondary,
        fontWeight: 700,
        fontSize: '0.78rem',
        whiteSpace: 'nowrap',
      }),
    },
  },
  MuiTableRow: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        transition: theme.transitions.create('background-color', { duration: 120 }),
        '&:hover': { backgroundColor: alpha(theme.palette.primary.main, 0.05) },
        '&:last-child td': { borderBottom: 0 },
      }),
    },
  },
  MuiTableContainer: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 16,
        border: `1px solid ${theme.palette.divider}`,
        backgroundColor: theme.palette.background.paper,
        overflowX: 'auto',
      }),
    },
  },
  MuiChip: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 8,
        fontWeight: 600,
        fontSize: '0.75rem',
        height: 26,
        letterSpacing: 0,
        '&.MuiChip-outlinedDefault': { borderColor: theme.palette.divider },
      }),
      label: { paddingLeft: 8, paddingRight: 8 },
    },
  },
  MuiInputBase: {
    styleOverrides: {
      root: { borderRadius: 12, fontSize: '0.9rem' },
      input: { letterSpacing: 0 },
    },
  },
  MuiOutlinedInput: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 12,
        '&:hover .MuiOutlinedInput-notchedOutline': { borderColor: alpha(theme.palette.primary.main, 0.7) },
        '&.Mui-focused .MuiOutlinedInput-notchedOutline': {
          borderColor: theme.palette.primary.main,
          borderWidth: 2,
        },
      }),
    },
  },
  MuiInputLabel: {
    styleOverrides: { root: ({ theme }: any) => ({ letterSpacing: 0, color: theme.palette.text.secondary }) },
  },
  MuiFormHelperText: {
    // نفسُ سببِ الأيقونةِ: النصُّ المساعدُ يبدأُ من حافّةِ السطرِ لا من موضعِ
    // الكلمةِ داخلَ الصندوقِ، فالإزاحةُ من جهةِ البدايةِ لا من جهةِ اليسارِ.
    styleOverrides: { root: { letterSpacing: 0, marginInlineStart: 12 } },
  },
  MuiDialog: {
    styleOverrides: {
      paper: ({ theme }: any) => ({
        borderRadius: 20,
        border: `1px solid ${theme.palette.divider}`,
        boxShadow: theme.palette.mode === 'dark'
          ? '0 24px 60px rgba(0,0,0,0.55)'
          : '0 24px 60px rgba(15,23,42,0.16)',
      }),
    },
  },
  MuiDialogTitle: {
    styleOverrides: { root: ({ theme }: any) => ({ fontSize: '1.1rem', fontWeight: 700, padding: '20px 24px 8px' }) },
  },
  MuiDialogContent: {
    styleOverrides: { root: { padding: '12px 24px' } },
  },
  MuiDialogActions: {
    styleOverrides: { root: ({ theme }: any) => ({ padding: '16px 24px 20px', gap: 8, borderTop: `1px solid ${theme.palette.divider}` }) },
  },
  MuiMenu: {
    styleOverrides: {
      paper: ({ theme }: any) => ({ borderRadius: 14, border: `1px solid ${theme.palette.divider}` }),
    },
  },
  MuiMenuItem: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 10,
        margin: '2px 6px',
        minWidth: 180,
        '&:hover': { backgroundColor: alpha(theme.palette.primary.main, 0.1) },
        '&.Mui-selected': { backgroundColor: alpha(theme.palette.primary.main, 0.16) },
      }),
    },
  },
  MuiDrawer: {
    styleOverrides: {
      paper: ({ theme }: any) => ({ border: `1px solid ${theme.palette.divider}` }),
    },
  },
  MuiListItemButton: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        borderRadius: 12,
        '&:hover': { backgroundColor: alpha(theme.palette.primary.main, 0.08) },
      }),
    },
  },
  MuiAlert: {
    styleOverrides: {
      root: ({ theme }: any) => ({ borderRadius: 12, fontSize: '0.875rem', border: `1px solid ${theme.palette.divider}` }),
      standardSuccess: ({ theme }: any) => ({ backgroundColor: alpha(theme.palette.success.main, 0.1) }),
      standardError: ({ theme }: any) => ({ backgroundColor: alpha(theme.palette.error.main, 0.1) }),
      standardWarning: ({ theme }: any) => ({ backgroundColor: alpha(theme.palette.warning.main, 0.1) }),
      standardInfo: ({ theme }: any) => ({ backgroundColor: alpha(theme.palette.info.main, 0.1) }),
    },
  },
  MuiTooltip: {
    styleOverrides: {
      tooltip: ({ theme }: any) => ({
        backgroundColor: theme.palette.mode === 'dark' ? '#26262a' : '#17181a',
        color: '#fff',
        fontSize: '0.75rem',
        borderRadius: 8,
        letterSpacing: 0,
        padding: '6px 10px',
      }),
      arrow: ({ theme }: any) => ({ color: theme.palette.mode === 'dark' ? '#26262a' : '#17181a' }),
    },
  },
  MuiLinearProgress: {
    styleOverrides: {
      root: ({ theme }: any) => ({ borderRadius: '999px', height: 6, backgroundColor: alpha(theme.palette.primary.main, 0.14) }),
      bar: { borderRadius: '999px' },
    },
  },
  MuiCircularProgress: {
    defaultProps: { disableShrink: true },
  },
  MuiAvatar: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        fontFamily: theme.typography.fontFamily,
        fontWeight: 700,
        boxShadow: `inset 0 0 0 1px ${alpha(theme.palette.common.black, 0.08)}`,
      }),
    },
  },
  MuiAccordion: {
    styleOverrides: { root: ({ theme }: any) => ({ border: `1px solid ${theme.palette.divider}`, borderRadius: 12, '&:before': { display: 'none' } }) },
  },
  MuiTab: {
    styleOverrides: {
      root: ({ theme }: any) => ({
        letterSpacing: 0,
        minHeight: 44,
        '&.Mui-selected': { color: accentText(theme) },
      }),
    },
  },
  MuiTabs: {
    styleOverrides: { indicator: ({ theme }: any) => ({ backgroundColor: theme.palette.primary.main, height: 3, borderRadius: 3 }) },
  },
  MuiSwitch: {
    styleOverrides: { colorPrimary: { color: '#ECB212' } },
  },
  MuiCheckbox: { styleOverrides: { colorPrimary: { color: '#ECB212' } } },
  MuiRadio: { styleOverrides: { colorPrimary: { color: '#ECB212' } } },
  MuiSlider: {
    styleOverrides: { colorPrimary: { backgroundColor: '#ECB212' }, rail: { color: alpha('#ECB212', 0.35) } },
  },
  MuiSkeleton: { defaultProps: { animation: 'wave' as const }, styleOverrides: { root: { borderRadius: 10 } } },
};

const typography = {
  fontFamily: '"Inter", "Cairo", "Segoe UI", sans-serif',
  // لا letter-spacing على النصوص العربية (يُفكك وصل الحروف)؛ التباعد يُترك للعناصر اللاتينية فقط
  h1: { fontSize: '2.35rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.25 },
  h2: { fontSize: '1.9rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.3 },
  h3: { fontSize: '1.55rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.35 },
  h4: { fontSize: '1.3rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.4 },
  h5: { fontSize: '1.1rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.45 },
  h6: { fontSize: '0.98rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.5 },
  subtitle1: { fontSize: '1rem', fontWeight: 500, letterSpacing: 0, lineHeight: 1.55 },
  subtitle2: { fontSize: '0.875rem', fontWeight: 600, letterSpacing: 0, lineHeight: 1.5 },
  body1: { fontSize: '0.95rem', fontWeight: 400, letterSpacing: 0, lineHeight: 1.6 },
  body2: { fontSize: '0.875rem', fontWeight: 400, letterSpacing: 0, lineHeight: 1.6 },
  button: { textTransform: 'none' as const, fontWeight: 600, letterSpacing: 0 },
  caption: { fontSize: '0.78rem', fontWeight: 500, letterSpacing: 0, lineHeight: 1.5 },
  overline: { fontSize: '0.72rem', fontWeight: 700, letterSpacing: 0, lineHeight: 1.6 },
};

const shadows = [
  'none',
  '0px 1px 2px rgba(0,0,0,0.05)',
  '0px 1px 3px rgba(0,0,0,0.08)',
  '0px 2px 6px rgba(0,0,0,0.06)',
  '0px 4px 10px rgba(0,0,0,0.06)',
  '0px 6px 16px rgba(0,0,0,0.07)',
  '0px 8px 20px rgba(0,0,0,0.07)',
  '0px 10px 24px rgba(0,0,0,0.08)',
  '0px 12px 28px rgba(0,0,0,0.08)',
  '0px 14px 32px rgba(0,0,0,0.09)',
  '0px 16px 36px rgba(0,0,0,0.09)',
  '0px 18px 40px rgba(0,0,0,0.10)',
  '0px 20px 44px rgba(0,0,0,0.10)',
  '0px 22px 48px rgba(0,0,0,0.11)',
  '0px 24px 52px rgba(0,0,0,0.11)',
  '0px 26px 56px rgba(0,0,0,0.12)',
  '0px 28px 60px rgba(0,0,0,0.12)',
  '0px 30px 64px rgba(0,0,0,0.13)',
  '0px 32px 68px rgba(0,0,0,0.13)',
  '0px 34px 72px rgba(0,0,0,0.14)',
  '0px 36px 76px rgba(0,0,0,0.14)',
  '0px 38px 80px rgba(0,0,0,0.15)',
  '0px 40px 84px rgba(0,0,0,0.15)',
  '0px 42px 88px rgba(0,0,0,0.16)',
  '0px 44px 92px rgba(0,0,0,0.16)',
] as any;

// الثيم الفاتح (المضيء)
export const lightTheme = createTheme({
  direction: 'rtl',
  palette: {
    mode: 'light',
    primary: colors.primary,
    // الفضّي الفاتح يختفي فوق الأبيض، فالوضع الفاتح يلبس درجة الفضّي الداكنة
    secondary: { main: '#6A6B6F', light: '#8b8c90', dark: '#4a4b4e', contrastText: '#ffffff' },
    success: colors.success,
    warning: colors.warning,
    error: colors.error,
    info: colors.info,
    background: {
      default: colors.background.light,
      paper: '#ffffff',
    },
    text: {
      primary: '#17181a',
      secondary: '#55575c',
      disabled: '#a4a6ab',
    },
    divider: '#e6e6e3',
  },
  typography,
  shape: { borderRadius: 14 },
  shadows,
  components: {
    ...sharedComponents,
    MuiAppBar: {
      styleOverrides: {
        root: {
          backdropFilter: 'blur(12px)',
          backgroundColor: 'rgba(255,255,255,0.86)',
          boxShadow: 'none',
          borderBottom: '1px solid #e6e6e3',
          color: '#17181a',
        },
      },
    },
  },
});

// الثيم الداكن (المظلم) — خلفية العلامة السوداء
export const darkTheme = createTheme({
  direction: 'rtl',
  palette: {
    mode: 'dark',
    primary: colors.primary,
    secondary: colors.secondary,
    success: colors.success,
    warning: colors.warning,
    error: colors.error,
    info: colors.info,
    background: {
      default: colors.background.dark,
      paper: '#171719',
    },
    text: {
      primary: '#f2f2f3',
      secondary: '#b9babd',
      disabled: '#6f7074',
    },
    divider: '#2a2a2e',
  },
  typography,
  shape: { borderRadius: 14 },
  shadows,
  components: {
    ...sharedComponents,
    MuiAppBar: {
      styleOverrides: {
        root: {
          backgroundColor: 'rgba(15,15,17,0.86)',
          backdropFilter: 'blur(12px)',
          borderBottom: '1px solid rgba(255,255,255,0.07)',
        },
      },
    },
  },
});
