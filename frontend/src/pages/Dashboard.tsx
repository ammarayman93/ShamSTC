import { useState, useEffect, useRef } from 'react';
import {
  Box,
  Typography,
  CircularProgress,
  Alert,
  Chip,
  ToggleButton,
  ToggleButtonGroup,
} from '@mui/material';
import {
  People as PeopleIcon,
  Wifi as WifiIcon,
  AttachMoney as MoneyIcon,
  Receipt as ReceiptIcon,
  Refresh as RefreshIcon,
  Person as PersonIcon,
  PanToolAlt as StaticIcon,
  SwapHoriz as AxisIcon,
} from '@mui/icons-material';
import { alpha } from '@mui/material/styles';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { lira } from '../services/money';
import { useAuth } from '../context/AuthContext';

/** المحورُ كما يسمّيهِ الخادمُ في حقلِ `axis`. */
type AxisKind = 'mine' | 'branch';

const AXIS_TEXT: Record<AxisKind, string> = {
  branch: 'كلُّ مركزي',
  mine: 'عملي أنا',
};

/**
 * أقسامٌ لا تتحرّكُ مع المفتاحِ لأنَّ لا يدَ معلنةً لسطرِها: `Client.CreatedBy` لا
 * يكتبُهُ مسارُ إنشاءٍ، والجلسةَ تصنعُها العلبةُ لا الموظفُ. تسميتُها على الشاشةِ
 * تمنعُ أن يُقرأَ ثباتُ الرقمِ دليلاً على أنَّ لا عملَ لهُ.
 */
const STATIC_ON_AXIS = ['إجمالي العملاء', 'العملاء المتصلين'];

interface DashboardData {
  axis?: string;
  clients: {
    total: number;
    active: number;
    online: number;
    expiringToday: number;
    expiringSoon: number;
    /** عبارةُ النافذة كما عدَّ بها الخادمُ («٥ أيام» / «يومين») — لا تُختَرَعُ على الشاشةِ. */
    expiringSoonWindow?: string;
    expired: number;
  };
  financial?: {
    todayRevenue: number;
    monthRevenue: number;
    monthExpenses: number;
    monthCashSurplus: number;
    overdueInvoices?: number;
    overdueAmount?: number;
  };
}

type Tone = 'primary' | 'secondary' | 'success' | 'warning' | 'error' | 'info';

/**
 * الرفضُ المسمّي: ٤٠٣ من `HasPermissionAttribute` يحملُ `required` (قائمةَ الرموزِ)،
 * و٤٠٠ من اللوحةِ يحملُ سبباً واحداً — طلبُ هويّةِ موظفٍ لا يحملُها الطلبُ. النوعُ
 * يُفرَزُ لأنَّ الجزأينِ يُلزمانِ الشاشةَ أمرينِ مختلفينِ: الأوّلُ يسكتُ إلى أبدِ
 * الجلسةِ، والثاني يعودُ بمجرّدِ أن يرجعَ المفتاحُ إلى «كلُّ مركزي».
 */
type RefusalKind = 'permission' | 'identity';

interface Refusal {
  kind: RefusalKind;
  text: string;
  codes: string[];
}

const PERMISSION_CODE = 'dashboard.view';

function readRefusal(err: any): { kind: RefusalKind | null; text: string; codes: string[] } {
  const status = err?.response?.status;
  const body = err?.response?.data;
  const payload = body?.data ?? body?.Data ?? body;
  const text = String(payload?.message ?? body?.message ?? body?.Message ?? err?.message ?? '').trim();
  if (status === 403) {
    const codes = Array.isArray(payload?.required) ? payload.required.map(String) : [];
    return { kind: 'permission', text: text || 'اللوحةُ مقفولةٌ عن دورِكَ', codes };
  }
  if (status === 400) {
    return {
      kind: 'identity',
      text: text || 'محوَرُ «عملي أنا» يطلبُ هويّةَ موظفٍ في الطلبِ، وهذا الطلبُ لا يحملُها',
      codes: [],
    };
  }
  return { kind: null, text: text || 'فشل تحميل لوحة التحكم', codes: [] };
}

/** لا يُصدَّقُ الحقلُ المجهولُ: إمّا «mine» أو «branch»، وما سوى ذلكَ عدمُ إعلانٍ. */
function readAxis(raw: unknown): AxisKind | null {
  return raw === 'mine' || raw === 'branch' ? raw : null;
}

type PillProps = {
  label: string;
  value: string | number;
  icon: React.ReactNode;
  tone: Tone;
};

function StatPill({ label, value, icon, tone }: PillProps) {
  return (
    <Box
      sx={{
        flex: '1 1 180px',
        minWidth: 160,
        maxWidth: 280,
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 2,
        px: 2.5,
        py: 2,
        borderRadius: '999px',
        bgcolor: 'background.paper',
        border: (t) => `1px solid ${t.palette.divider}`,
      }}
    >
      <Box>
        <Typography variant="caption" sx={{ color: 'text.secondary', fontWeight: 600, display: 'block' }}>
          {label}
        </Typography>
        <Typography variant="h5" fontWeight={800} sx={{ color: 'text.primary', lineHeight: 1.2, fontVariantNumeric: 'tabular-nums' }}>
          {value}
        </Typography>
      </Box>
      <Box
        sx={{
          width: 48,
          height: 48,
          borderRadius: '50%',
          bgcolor: (t) => alpha(t.palette[tone].main, 0.14),
          color: (t) => t.palette[tone].main,
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          flexShrink: 0,
        }}
      >
        {icon}
      </Box>
    </Box>
  );
}

export default function Dashboard() {
  const { isAdmin, permissions } = useAuth();
  const [data, setData] = useState<DashboardData | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [lastUpdate, setLastUpdate] = useState<Date | null>(null);
  const [mine, setMine] = useState(false);
  // المحورُ المُعلَنُ في الجوابِ لا قيمةُ المفتاحِ: الشاشةُ تسمّي اليدَ التي جُمِعتَ منها
  // الأرقامُ المعروضةُ فعلاً، فبينَ الضغطِ والوصولِ يبقى الرقمُ القديمُ بعنوانِهِ.
  const [shownAxis, setShownAxis] = useState<AxisKind | null>(null);
  const [refusal, setRefusal] = useState<Refusal | null>(null);

  // رقمُ الطلبِ يمنعُ جواباً سابقاً يصلُ متأخّراً من أن يُنسَبَ للمفتاحِ الجديدِ،
  // وحبسُ الجرسِ يبقى خارجَ الحالةِ لأنَّ القرارَ «لا تُعِدْ سؤالاً مضمونَ الرفضِ».
  const seq = useRef(0);
  const halted = useRef(false);

  const fetchDashboard = async (silent = false) => {
    const asking = ++seq.current;
    const askingMine = mine;
    if (!silent) setLoading(true);
    setError('');
    try {
      const response = await api.get('/dashboard', { params: { mine: askingMine } });
      if (asking !== seq.current) return;
      const body = response.data;
      const payload = body?.data ?? body?.Data ?? body;

      if (payload?.clients) {
        setData(payload as DashboardData);
      } else {
        setData({
          clients: {
            total: Number(payload?.totalClients ?? payload?.total ?? 0),
            active: Number(payload?.activeClients ?? payload?.active ?? 0),
            online: Number(payload?.onlineClients ?? payload?.online ?? 0),
            expiringToday: Number(payload?.expiringToday ?? 0),
            expiringSoon: Number(payload?.expiringSoon ?? 0),
            expired: Number(payload?.expired ?? payload?.expiredClients ?? 0),
          },
          financial: payload?.financial ?? {
            todayRevenue: 0,
            monthRevenue: Number(payload?.monthRevenue ?? 0),
            monthExpenses: 0,
            monthCashSurplus: 0,
            overdueInvoices: Number(payload?.overdueInvoices ?? 0),
          },
        });
      }
      setShownAxis(readAxis(payload?.axis ?? payload?.Axis));
      setRefusal(null);
      halted.current = false;
      setLastUpdate(new Date());
    } catch (err: any) {
      if (asking !== seq.current) return;
      const r = readRefusal(err);
      if (r.kind) {
        // العنوانُ لا يتغيّرُ بفشلِ الطلبِ: ما على الشاشةِ من محورٍ يبقى مُسمّى بهِ،
        // والجرسُ يسكتُ لأنَّ كلَّ دورةٍ بعدَهُ تُعيدُ الطلبَ الذي رُدَّ بالبابِ المُغلقِ.
        setRefusal({ kind: r.kind, text: r.text, codes: r.codes });
        halted.current = true;
      } else {
        console.error('Dashboard error:', err);
        setError(r.text);
      }
    } finally {
      if (!silent && asking === seq.current) setLoading(false);
    }
  };

  const chooseAxis = (next: AxisKind) => {
    if (next === (mine ? 'mine' : 'branch')) return;
    setMine(next === 'mine');
    if (refusal?.kind !== 'permission') {
      halted.current = false;
      if (refusal?.kind === 'identity') setRefusal(null);
    }
  };

  useEffect(() => {
    fetchDashboard();
    return startIdlePoll(() => {
      if (!halted.current) fetchDashboard(true);
    }, 15000);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mine]);

  if (loading && !data) {
    return (
      <Box display="flex" justifyContent="center" alignItems="center" minHeight={240}>
        <CircularProgress />
      </Box>
    );
  }

  const c = data?.clients ?? {
    total: 0,
    active: 0,
    online: 0,
    expiringToday: 0,
    expiringSoon: 0,
    expired: 0,
  };

  // تسميةُ العدّادِ كانت رقماً تكتبُهُ الشاشةُ، بينما العدُّ في الخادمِ من `expiry_days`
  // الذي يديرُهُ المديرُ: نافذةٌ سبعةٌ تُعرَضُ بثلاثةٍ. فالبندُ يُسمَّى بما عادَ به
  // الجوابُ، وحينَ لا يسمّيهِ الجوابُ يُسمَّى «قريباً» — لا بنافذةٍ مختَرَعةٍ.
  const soonWindow = typeof c.expiringSoonWindow === 'string' ? c.expiringSoonWindow.trim() : '';
  const soonLabel = soonWindow ? `ينتهي خلال ${soonWindow}` : 'ينتهي قريباً';

  const monthRevenue = data?.financial?.monthRevenue ?? 0;
  const overdueInvoices = data?.financial?.overdueInvoices ?? 0;
  const requested: AxisKind = mine ? 'mine' : 'branch';

  return (
    <Box sx={{ direction: 'rtl' }}>
      <Box
        display="flex"
        justifyContent="space-between"
        alignItems="center"
        mb={3}
        flexWrap="wrap"
        gap={1}
      >
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>
            لوحة التحكم
          </Typography>
          <Typography variant="body2" color="text.secondary">
            نظرة سريعة على العملاء والاتصالات والإيرادات
          </Typography>
        </Box>
        <Box display="flex" alignItems="center" gap={1} flexWrap="wrap">
          <ToggleButtonGroup
            exclusive
            size="small"
            value={mine ? 'mine' : 'branch'}
            onChange={(_, next: AxisKind | null) => next && chooseAxis(next)}
            aria-label="محوَرُ اللوحةِ"
          >
            <ToggleButton value="branch">{AXIS_TEXT.branch}</ToggleButton>
            <ToggleButton value="mine">{AXIS_TEXT.mine}</ToggleButton>
          </ToggleButtonGroup>
          {(data || refusal) && (
            <Chip
              icon={<AxisIcon />}
              size="small"
              color={shownAxis && shownAxis !== requested ? 'warning' : shownAxis ? 'default' : 'warning'}
              label={shownAxis
                ? `${shownAxis !== requested ? 'المحورُ الفعليُ' : 'المحورُ'}: ${AXIS_TEXT[shownAxis]}`
                : 'لا محورَ معلنًا في الجوابِ'}
              sx={{ borderRadius: '999px' }}
            />
          )}
          <Chip
            icon={<RefreshIcon />}
            label={refusal ? 'التحديثُ الدوريُ موقوفٌ' : 'تحديث كل 15 ثانية'}
            size="small"
            variant="outlined"
            onClick={() => fetchDashboard()}
            sx={{ borderRadius: '999px', cursor: 'pointer' }}
          />
          {lastUpdate && (
            <Typography variant="caption" color="text.secondary">
              {lastUpdate.toLocaleTimeString('ar-SY')}
            </Typography>
          )}
        </Box>
      </Box>

      {error && (
        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
          {error}
        </Alert>
      )}

      {refusal && (
        <Alert
          severity={refusal.kind === 'identity' ? 'info' : 'warning'}
          sx={{ mb: 2 }}
          onClose={() => { setRefusal(null); halted.current = false; }}
        >
          <Typography variant="body2" fontWeight={700}>{refusal.text}</Typography>
          {refusal.kind === 'permission' && (
            <Typography variant="caption" display="block">
              {`الأبوابُ المطلوبةُ: ${(refusal.codes.length ? refusal.codes : [PERMISSION_CODE]).join('، ')}. `
                + (isAdmin
                  ? 'أنتَ مديرٌ فتجاوزُ الفحصِ معمولٌ بهِ في الخادمِ: الرفضُ من طبقةٍ أخرى لا من البابِ.'
                  : permissions.some((p) => p.toLowerCase() === PERMISSION_CODE)
                    ? 'قائمتُكَ المحفوظةُ تحملُ الرمزَ: الصلاحياتُ تحرّرتْ بعدَ دخولِكَ فاعملْ خروجاً ودخولاً.'
                    : 'قائمتُكَ المحفوظةُ لا تحملُ الرمزَ — دورُكَ لا يقرَأُ اللوحةَ.')
                + (data
                  ? ' ما تحتَ هذا السطرِ قراءةٌ سابقةٌ بمحورِها لا بهذا الطلبِ، والجرسُ موقوفٌ حتى يفتحَ البابُ.'
                  : ' لم تُقرَأْ أرقامٌ بعدَ هذا الرفضِ، والجرسُ موقوفٌ حتى يفتحَ البابَ.')}
            </Typography>
          )}
          {refusal.kind === 'identity' && (
            <Typography variant="caption" display="block">
              «عملي أنا» محوَرُ عرضٍ لا صلاحيةٌ: بلا هويّةِ موظفٍ في الطلبِ لا يدَ تُسألُ،
              فلا تُعرَضُ أرقامُ المركزِ بعنوانِ يَدَيكَ. أعدِ المفتاحَ إلى «كلُّ مركزي».
            </Typography>
          )}
        </Alert>
      )}

      {/* أرقامٌ بلا محورٍ معلنٍ تُعرَضُ أصفاراً فتُقرَأُ «لا عملاءَ» — والصوابُ أنَّ
          القراءةَ لم تقعْ، فلا تُرسمُ البطاقاتُ إلا لما عُرفتَ يدُهُ. */}
      {data && (
        <>
          {/* الصف الرئيسي — بنفس أسلوب الصورة + بطاقة المتصلين */}
          <Box
            display="flex"
            flexWrap="wrap"
            gap={2}
            justifyContent="stretch"
            mb={3}
          >
            <StatPill
              label="إجمالي العملاء"
              value={c.total}
              icon={<PeopleIcon />}
              tone="secondary"
            />
            <StatPill
              label="عملاء نشطين"
              value={c.active}
              icon={<PersonIcon />}
              tone="success"
            />
            <StatPill
              label="العملاء المتصلين"
              value={c.online}
              icon={<WifiIcon />}
              tone="info"
            />
            <StatPill
              label="إيرادات الشهر"
              value={lira(monthRevenue)}
              icon={<MoneyIcon />}
              tone="primary"
            />
            <StatPill
              label="فواتير متأخرة"
              value={overdueInvoices}
              icon={<ReceiptIcon />}
              tone="error"
            />
          </Box>

          {/* صف ثانٍ اختياري — انتهاء الاشتراكات */}
          <Box display="flex" flexWrap="wrap" gap={2} mb={shownAxis === 'mine' ? 2 : 0}>
            <StatPill
              label="ينتهي اليوم"
              value={c.expiringToday}
              icon={<ReceiptIcon />}
              tone="warning"
            />
            <StatPill
              label={soonLabel}
              value={c.expiringSoon}
              icon={<ReceiptIcon />}
              tone="warning"
            />
            <StatPill
              label="منتهي الاشتراك"
              value={c.expired}
              icon={<PeopleIcon />}
              tone="error"
            />
          </Box>

          {shownAxis === 'mine' && (
            <Box display="flex" alignItems="flex-start" gap={1}>
              <StaticIcon fontSize="small" sx={{ color: 'text.disabled', mt: 0.25 }} />
              <Typography variant="caption" color="text.secondary">
                {`المفتاحُ يقلّصُ ولا يوسّعُ. لا يتحرّكُ مع «عملي أنا»: ${STATIC_ON_AXIS.join('، ')} — `
                  + 'لا يدَ معلنةً لسطرِ العميلِ ولا لجلسةٍ تصنعُها العلبةُ، فثباتُهما ليسَ جواباً عن سؤالِكَ.'}
              </Typography>
            </Box>
          )}
        </>
      )}
    </Box>
  );
}
