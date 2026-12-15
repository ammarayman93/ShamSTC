import { useState, useEffect, useRef } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import {
  Box,
  Typography,
  Paper,
  TextField,
  Button,
  Grid,
  MenuItem,
  Alert,
  CircularProgress,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  Switch,
  FormControlLabel,
  Divider,
  IconButton,
  Chip,
  InputAdornment,
  Checkbox,
  Stepper,
  Step,
  StepLabel,
} from '@mui/material';
import {
  CloudUpload as UploadIcon,
  Delete as DeleteIcon,
  Visibility,
  VisibilityOff,
  ArrowBack,
  ArrowForward,
  PersonAdd,
  Save as SaveIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { lira } from '../services/money';
import { noteRead, noteUnread } from '../services/readState';
import {
  ReceivePointFields, emptyReceivePoint, isIPv4,
} from '../components/ReceivePointFields';

interface Plan {
  id: number;
  name: string;
  speed: string;
  price: number;
  durationDays?: number;
}

interface ServerDevice {
  id: number;
  name: string;
  region: string;
  isEnabled: boolean;
  isOnline: boolean;
  status: string;
}

type ImageKey = 'idFrontImage' | 'idBackImage' | 'contractFrontImage' | 'contractBackImage';

interface FormState {
  nationalId: string;
  firstName: string;
  lastName: string;
  displayName: string;
  title: string;
  fatherName: string;
  motherName: string;
  gender: string;
  birthDate: string;
  birthPlace: string;
  phone: string;
  secondaryPhone: string;
  email: string;
  macAddress: string;
  ipAddress: string;
  city: string;
  area: string;
  street: string;
  apartment: string;
  address: string;
  contractNumber: string;
  notes: string;
  username: string;
  password: string;
  passwordConfirm: string;
  planId: number | '';
  isActive: boolean;
  freeSubscription: boolean;
  freeSpeed: string;
  freeDays: number;
  idFrontImage: string;
  idBackImage: string;
  contractFrontImage: string;
  contractBackImage: string;
  /** معرف سيرفر MikroTik المرتبط بالمنطقة المختارة */
  mikroTikServerId: number | '';
  /** الفرع الإداري الذي يخدم العميل — لا علاقة له بالسيرفر */
  branchId: number | '';
  /** نقطة الاستقبال: صحنٌ بعنوانه (receiveType=Dish) أو علبةٌ في نقطة توزيع (Box) */
  receiveType: string;
  dishIp: string;
  distributionPointId: number | '';
  boxNumber: string;
}

const empty: FormState = {
  nationalId: '',
  firstName: '',
  lastName: '',
  displayName: '',
  title: '',
  fatherName: '',
  motherName: '',
  gender: 'ذكر',
  birthDate: '',
  birthPlace: '',
  phone: '',
  secondaryPhone: '',
  email: '',
  macAddress: '',
  ipAddress: '',
  city: '',
  area: '',
  street: '',
  apartment: '',
  address: '',
  contractNumber: '',
  notes: '',
  username: '',
  password: '',
  passwordConfirm: '',
  planId: '',
  isActive: true,
  freeSubscription: false,
  freeSpeed: '2M/2M',
  freeDays: 30,
  idFrontImage: '',
  idBackImage: '',
  contractFrontImage: '',
  contractBackImage: '',
  mikroTikServerId: '',
  branchId: '',
  ...emptyReceivePoint,
};

function ImageBox({
  label,
  required,
  value,
  onChange,
  onClear,
}: {
  label: string;
  required?: boolean;
  value: string;
  onChange: (v: string) => void;
  onClear: () => void;
}) {
  const ref = useRef<HTMLInputElement>(null);
  const [note, setNote] = useState('');
  const handle = (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    if (file.size > 10 * 1024 * 1024) {
      // صندوقُ المتصفح يقطع النافذة ويختفي أثره بعد الإغلاق: الرسالةُ تبقى عند المربع
      // الذي رُفض ملفه، فيعرف أيّ صورةٍ يبدّل ولو عاد بعد دقيقة.
      setNote(`حجم الملف ${(file.size / 1024 / 1024).toFixed(1)} ميجابايت — الحدّ 10 ميجابايت`);
      return;
    }
    setNote('');
    const reader = new FileReader();
    reader.onload = () => onChange(String(reader.result || ''));
    reader.readAsDataURL(file);
  };
  return (
    <Paper
      variant="outlined"
      onClick={() => ref.current?.click()}
      sx={{
        p: 2,
        minHeight: 150,
        borderStyle: 'dashed',
        borderColor: required && !value ? 'error.light' : value ? 'primary.main' : 'divider',
        bgcolor: required && !value ? 'error.50' : value ? 'action.hover' : 'background.paper',
        display: 'flex',
        flexDirection: 'column',
        alignItems: 'center',
        justifyContent: 'center',
        cursor: 'pointer',
        position: 'relative',
      }}
    >
      <input ref={ref} type="file" accept="image/jpeg,image/png,image/gif,image/webp" hidden onChange={handle} />
      {value ? (
        <>
          <Box component="img" src={value} alt={label} sx={{ maxHeight: 110, maxWidth: '100%', objectFit: 'contain' }} />
          <IconButton size="small" color="error" sx={{ position: 'absolute', top: 4, left: 4 }}
            onClick={(e) => { e.stopPropagation(); setNote(''); onClear(); }}>
            <DeleteIcon fontSize="small" />
          </IconButton>
        </>
      ) : (
        <>
          <Typography variant="body2" color={required ? 'error' : 'text.secondary'} fontWeight={600} mb={0.5}>
            {label}{required ? ' *' : ''}
          </Typography>
          <Typography variant="body2" color="text.secondary">انقر لاختيار صورة (JPEG/PNG حتى 10 م.ب)</Typography>
        </>
      )}
      {note && (
        <Typography variant="caption" color="error" sx={{ mt: 1, textAlign: 'center' }}>
          {note}
        </Typography>
      )}
    </Paper>
  );
}

export default function ClientForm() {
  const navigate = useNavigate();
  const { id } = useParams<{ id: string }>();
  const routeId = id?.trim() ?? '';
  const editId = Number(routeId);
  const editing = /^\d+$/.test(routeId) && Number.isSafeInteger(editId) && editId > 0;
  const invalidEditRoute = routeId.length > 0 && !editing;
  const [step, setStep] = useState(editing ? 1 : 0); // 0 = رقم وطني, 1 = بيانات
  const [form, setForm] = useState<FormState>(empty);
  const [plans, setPlans] = useState<Plan[]>([]);
  const [regions, setRegions] = useState<string[]>([]);
  const [servers, setServers] = useState<ServerDevice[]>([]);
  const [branches, setBranches] = useState<{ id: number; name: string; city: string }[]>([]);
  const [loading, setLoading] = useState(false);
  const [clientLoading, setClientLoading] = useState(editing);
  const [identifiersLoading, setIdentifiersLoading] = useState(false);
  const [error, setError] = useState('');
  const [showPass, setShowPass] = useState(false);
  const [successOpen, setSuccessOpen] = useState(false);
  const [created, setCreated] = useState<any>(null);
  const [welcomeLink, setWelcomeLink] = useState('');
  const [cardMissing, setCardMissing] = useState(false);
  const [saved, setSaved] = useState(false);
  const [savedMessage, setSavedMessage] = useState('تم حفظ تعديلات العميل بنجاح');

  useEffect(() => {
    // الباقاتُ تُقرأُ قبلَ أن يُسمِّيَ أحدٌ «لا باقاتٍ»: فارغٌ هنا يعني مشتركاً بلا
    // سرعةٍ مُعلَنةٍ، أمَّا سقوطُ الطلبِ فيعني أنَّ السرعةَ مجهولةٌ لا أنَّها معدومةٌ.
    api.get('/plans').then((res) => {
      const body = res.data;
      const list = Array.isArray(body) ? body : body?.data ?? body?.Data ?? [];
      setPlans(Array.isArray(list) ? list : []);
      noteRead('الباقات');
    }).catch((err) => { noteUnread('الباقات', err); setPlans([]); });

    // السيرفرات + المدن من MikroTik
    api.get('/mikrotik-devices').then((res) => {
      const body = res.data;
      const list = Array.isArray(body) ? body : body?.data ?? body?.Data ?? [];
      const devices = Array.isArray(list) ? list : [];
      const normalized: ServerDevice[] = devices.map((d: any) => ({
        id: Number(d.id ?? d.Id),
        name: String(d.name ?? d.Name ?? ''),
        region: String(d.region ?? d.Region ?? d.location ?? d.Location ?? '').trim(),
        isEnabled: d.isEnabled === true || d.IsEnabled === true,
        isOnline: d.isOnline === true || d.IsOnline === true || d.status === 'Online' || d.Status === 'Online',
        status: String(d.status ?? d.Status ?? ''),
      })).filter((d: ServerDevice) => d.id > 0 && d.region.length > 0);

      setServers(normalized);
      const unique = Array.from(new Set(normalized.map((d) => d.region)))
        .sort((a, b) => a.localeCompare(b, 'ar'));
      setRegions(unique);
      noteRead('السيرفرات');
    }).catch((err) => {
      // بلا راوترٍ معروفٍ لا يُختارَ برجٌ، وتسميةُ القائمةِ فارغةً تُنسي الموظفَ أنَّ
      // السببَ رحلةٌ ساقطةٌ لا شبكةٌ خاليةٌ — فيُبدِّلَ البرجَ بدلَ أن يُعيدَ المحاولةَ.
      noteUnread('السيرفرات', err);
      setServers([]);
      setRegions([]);
    });

    api.get('/branches/options').then((res) => {
      const body = res.data;
      const list = Array.isArray(body) ? body : body?.data ?? body?.Data ?? [];
      setBranches((Array.isArray(list) ? list : [])
        .filter((b: any) => b.isActive !== false)
        .map((b: any) => ({ id: Number(b.id), name: String(b.name ?? ''), city: String(b.city ?? '').trim() })));
      noteRead('الفروع');
    }).catch((err) => { noteUnread('الفروع', err); setBranches([]); });
  }, []);

  useEffect(() => {
    if (!editing) {
      setClientLoading(false);
      return;
    }
    let active = true;
    setClientLoading(true);
    setError('');
    api.get(`/clients/${editId}`).then((res) => {
      if (!active) return;
      const body = res.data;
      if (body?.success === false) throw new Error(body?.message || 'تعذّر تحميل العميل');
      const data = body?.data ?? body;
      const fullName = String(data.fullName ?? data.FullName ?? '').trim();
      const nameParts = fullName.split(/\s+/);
      setForm({
        ...empty,
        nationalId: String(data.nationalId ?? ''),
        firstName: String(data.firstName ?? nameParts[0] ?? ''),
        lastName: String(data.lastName ?? nameParts.slice(1).join(' ') ?? ''),
        displayName: String(data.displayName ?? fullName),
        title: String(data.title ?? ''),
        fatherName: String(data.fatherName ?? ''),
        motherName: String(data.motherName ?? ''),
        gender: String(data.gender ?? 'ذكر'),
        birthDate: String(data.birthDate ?? '').slice(0, 10),
        birthPlace: String(data.birthPlace ?? ''),
        phone: String(data.phone ?? ''),
        secondaryPhone: String(data.secondaryPhone ?? ''),
        email: String(data.email ?? ''),
        macAddress: String(data.macAddress ?? ''),
        ipAddress: String(data.ipAddress ?? ''),
        city: String(data.city ?? ''),
        area: String(data.area ?? ''),
        apartment: String(data.apartment ?? ''),
        street: String(data.street ?? ''),
        address: String(data.address ?? ''),
        contractNumber: String(data.contractNumber ?? ''),
        notes: String(data.notes ?? ''),
        username: String(data.username ?? ''),
        planId: Number(data.activeSubscription?.planId ?? data.ActiveSubscription?.PlanId) || '',
        isActive: String(data.status ?? 'Active') === 'Active',
        freeSubscription: data.hasFreeSubscription === true,
        freeSpeed: String(data.freeSpeed ?? '2M/2M'),
        idFrontImage: String(data.idFrontImage ?? ''),
        idBackImage: String(data.idBackImage ?? ''),
        contractFrontImage: String(data.contractFrontImage ?? ''),
        contractBackImage: String(data.contractBackImage ?? ''),
        mikroTikServerId: Number(data.mikroTikServerId ?? data.MikroTikServerId) || '',
        branchId: Number(data.branchId ?? data.BranchId) || '',
        receiveType: data.receiveType === 'Dish' || data.receiveType === 'Box' ? data.receiveType : '',
        dishIp: String(data.dishIp ?? ''),
        distributionPointId: Number(data.distributionPointId ?? data.DistributionPointId) || '',
        boxNumber: String(data.boxNumber ?? ''),
      });
      setStep(1);
    }).catch((err: any) => {
      if (active) setError(err.response?.data?.message || err.message || 'تعذّر تحميل بيانات العميل');
    }).finally(() => {
      if (active) setClientLoading(false);
    });
    return () => { active = false; };
  }, [editId, editing]);

  /** اختيار أفضل سيرفر في المنطقة: مفعّل + أونلاين إن أمكن */
  const pickServerForRegion = (region: string): number | '' => {
    const inRegion = servers.filter((s) => s.region === region);
    if (!inRegion.length) return '';
    const preferred =
      inRegion.find((s) => s.isEnabled && s.isOnline) ||
      inRegion.find((s) => s.isEnabled) ||
      inRegion[0];
    return preferred?.id ?? '';
  };

  const handleCityChange = (city: string) => {
    setSaved(false);
    const serverId = city ? pickServerForRegion(city) : '';
    // المدينة هي سبب الانتساب للفرع، فتغييرها يُعيد الاشتقاق لا يُبقي فرعاً قديماً
    const autoBranch = branches.find((b) => b.city && b.city === city.trim())?.id ?? '';
    setForm((prev) => ({
      ...prev,
      city,
      mikroTikServerId: serverId,
      branchId: autoBranch,
    }));
  };

  /**
   * أرقامٌ عشوائية فقط، ثمانيةٌ منها — مثل ما ينتجه الخادم حين يُنشئ مشتركاً بلا
   * كلمة مرور. Math.random لا يُستعمل هنا لأن تسلسله قابل للتنبؤ، ورفضُ القيم
   * فوق 249 يبقي الأرقام متساوية الاحتمال بدل تحيّزٍ لصالح بعضها.
   */
  const generatePassword = () => {
    let out = '';
    const bytes = new Uint8Array(16);
    while (out.length < 8) {
      crypto.getRandomValues(bytes);
      for (const b of bytes) {
        if (b < 250) out += String(b % 10);
        if (out.length === 8) break;
      }
    }
    return out;
  };

  /**
   * عند إدخال رقم وطني صالح:
   * - جلب اسم المستخدم التالي (03310011711-2@sham.net إن وُجد -1)
   * - توليد رقم عقد فريد
   * - توليد كلمة مرور ووضعها أيضاً في تأكيد كلمة المرور
   */
  const loadNextIdentifiers = async (nationalId: string) => {
    setIdentifiersLoading(true);
    setError('');
    try {
      const res = await api.get('/clients/next-identifiers', { params: { nationalId } });
      const body = res.data;
      const data = body?.data ?? body?.Data ?? body;
      const username = data?.username ?? data?.Username ?? `${nationalId}-1@sham.net`;
      const contractNumber = data?.contractNumber ?? data?.ContractNumber ?? '';
      const password = generatePassword();

      setForm((prev) => ({
        ...prev,
        nationalId,
        username,
        contractNumber,
        password,
        passwordConfirm: password, // نفس كلمة المرور المولّدة
      }));
    } catch (err: any) {
      // احتياطي محلي إن فشل الـ API
      const password = generatePassword();
      setForm((prev) => ({
        ...prev,
        nationalId,
        username: `${nationalId}-1@sham.net`,
        contractNumber: String(Math.floor(1 + Math.random() * 999999)).padStart(6, '0'),
        password,
        passwordConfirm: password,
      }));
      const msg = err.response?.data?.message || err.response?.data?.Message;
      if (msg) setError(msg);
    } finally {
      setIdentifiersLoading(false);
    }
  };

  const set = (key: keyof FormState, value: any) => {
    setSaved(false);
    setForm((prev) => {
      const next = { ...prev, [key]: value };
      // عند تغيير كلمة المرور يدوياً — مزامنة التأكيد تلقائياً إن كان مطابقاً للقيمة السابقة
      if (key === 'password') {
        next.passwordConfirm = value;
      }
      return next;
    });
  };

  const validateStep0 = () => {
    if (!/^\d{11}$/.test(form.nationalId)) {
      setError('الرقم الوطني يجب أن يكون 11 خانة رقمية فقط');
      return false;
    }
    setError('');
    return true;
  };

  const goToStep1 = async () => {
    if (!validateStep0()) return;
    await loadNextIdentifiers(form.nationalId);
    setStep(1);
  };

  const validateStep1 = () => {
    if (!form.firstName.trim()) return setError('الاسم الأول مطلوب'), false;
    if (!form.lastName.trim()) return setError('الاسم الأخير مطلوب'), false;
    if (!form.phone.trim()) return setError('الهاتف مطلوب'), false;
    if (editing && !form.username.trim()) return setError('اسم المستخدم مطلوب'), false;
    if (!editing) {
      if (!form.fatherName.trim()) return setError('اسم الأب مطلوب'), false;
      if (!form.motherName.trim()) return setError('اسم الأم مطلوب'), false;
      if (!form.birthDate) return setError('تاريخ الولادة مطلوب'), false;
      if (!form.birthPlace.trim()) return setError('محل الولادة مطلوب'), false;
      if (!form.gender) return setError('الجنس مطلوب'), false;
      if (!form.city.trim()) return setError('المدينة مطلوبة (من مناطق السيرفرات)'), false;
      if (regions.length > 0 && !regions.includes(form.city))
        return setError('اختر مدينة من قائمة مناطق السيرفرات فقط'), false;
      if (!form.mikroTikServerId)
        return setError('لا يوجد سيرفر MikroTik مرتبط بهذه المنطقة — أضف سيرفرًا للمنطقة أولاً'), false;
      if (!form.idFrontImage || !form.idBackImage) return setError('صور الهوية للوجهين مطلوبة'), false;
      if (!form.freeSubscription && !form.planId) return setError('يجب اختيار باقة أو تفعيل اشتراك مجاني'), false;
      if (!form.password || form.password !== form.passwordConfirm)
        return setError('كلمة المرور وتأكيدها مطلوبتان ومتطابقتان'), false;
    }
    // نقطةُ الاستقبال تُرفض هنا لا بعد الحفظ: الخادمُ يرفضها هو أيضاً، والرسالةُ
    // التي تصل بعد ضياع الصور أسوأ من رسالةٍ تصل قبل الضغط.
    if (form.receiveType === 'Dish' && !isIPv4(form.dishIp))
      return setError(form.dishIp ? 'عنوان IP الصحن غير صالح — أربع خانات بفواصل' : 'عنوان IP الصحن مطلوب'), false;
    if (form.receiveType === 'Box' && (!form.distributionPointId || !form.boxNumber.trim()))
      return setError('حدّد اسم النقطة ورقم العلبة — أو اختر «لم تُحدَّد»'), false;
    setError('');
    return true;
  };

  const handleSubmit = async () => {
    if (!validateStep1()) return;
    setLoading(true);
    setError('');
    setSaved(false);
    try {
      const fullName = `${form.firstName} ${form.lastName}`.trim();
      const optionalText = (value: string) => editing ? value : (value.trim() || null);
      const common = {
        nationalId: form.nationalId,
        firstName: form.firstName,
        lastName: form.lastName,
        fullName,
        displayName: form.displayName || fullName,
        title: optionalText(form.title),
        fatherName: optionalText(form.fatherName),
        motherName: optionalText(form.motherName),
        gender: form.gender,
        birthDate: form.birthDate || null,
        clearBirthDate: editing && !form.birthDate,
        birthPlace: optionalText(form.birthPlace),
        phone: form.phone,
        secondaryPhone: optionalText(form.secondaryPhone),
        email: optionalText(form.email),
        macAddress: form.macAddress.trim() || (editing ? '' : null),
        ipAddress: form.ipAddress.trim() || (editing ? '' : null),
        city: optionalText(form.city),
        area: optionalText(form.area),
        street: optionalText(form.street),
        apartment: optionalText(form.apartment),
        address: optionalText(form.address),
        contractNumber: optionalText(form.contractNumber),
        notes: optionalText(form.notes),
        idFrontImage: form.idFrontImage,
        idBackImage: form.idBackImage,
        contractFrontImage: optionalText(form.contractFrontImage),
        contractBackImage: optionalText(form.contractBackImage),
        mikroTikServerId: form.mikroTikServerId ? Number(form.mikroTikServerId) : (editing ? 0 : null),
        branchId: form.branchId ? Number(form.branchId) : (editing ? 0 : null),
        receiveType: form.receiveType || (editing ? '' : null),
        dishIp: form.receiveType === 'Dish' ? form.dishIp.trim() : null,
        distributionPointId: form.receiveType === 'Box'
          ? Number(form.distributionPointId)
          : (editing ? 0 : null),
        boxNumber: form.receiveType === 'Box' ? form.boxNumber.trim() : null,
      };
      const payload = editing ? { ...common, username: form.username.trim() } : {
        ...common,
        username: form.username || null,
        password: form.password || null,
        isActive: form.isActive,
        planId: form.freeSubscription ? (form.planId || null) : Number(form.planId),
        freeSubscription: form.freeSubscription,
        freeSpeed: form.freeSpeed,
        freeDays: form.freeDays,
        paymentMethod: form.freeSubscription ? 'Free' : 'Cash',
        paymentStatus: form.freeSubscription ? 'Paid' : 'Pending',
      };
      const res = editing
        ? await api.put(`/clients/${editId}`, payload)
        : await api.post('/clients', payload);
      const body = res.data;
      const ok = body?.success === true || body?.Success === true;
      if (!ok) {
        setError(body?.message || body?.Message || (editing ? 'فشل تحديث العميل' : 'فشل إنشاء العميل'));
        return;
      }
      if (editing) {
        setSavedMessage(body?.message || body?.Message || 'تم حفظ تعديلات العميل بنجاح');
        setSaved(true);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        return;
      }
      setCreated(body?.data?.client ?? body?.data);
      // البطاقةُ تُكتَبُ في اتصالٍ آخرَ غيرَ معاملةِ القاعدةِ: نجاحُ الردِّ لا يعني أنَّ
      // السطرَ وصلَ، فاللوحةُ الخضراءُ وحدها كانت تُخفي مشتركاً لا يدخلُ الشبكةَ.
      setCardMissing(body?.data?.radiusApplied === false);
      // الرابطُ يُمنح لهذا الردّ مرةً واحدة: السطرُ المحفوظ في الصندوق يبقى مموّهَ الكلمة.
      setWelcomeLink(body?.data?.welcomeWhatsappLink || '');
      setSuccessOpen(true);
    } catch (err: any) {
      setError(err.response?.data?.message || err.response?.data?.Message || err.message || 'خطأ في الحفظ');
    } finally {
      setLoading(false);
    }
  };

  if (invalidEditRoute) {
    return (
      <Box sx={{ direction: 'rtl', maxWidth: 640, mx: 'auto', mt: 4 }}>
        <Alert severity="error" sx={{ mb: 2 }}>معرّف العميل في الرابط غير صالح</Alert>
        <Button startIcon={<ArrowBack />} onClick={() => navigate('/clients')}>قائمة العملاء</Button>
      </Box>
    );
  }

  if (clientLoading) {
    return (
      <Box sx={{ display: 'flex', justifyContent: 'center', alignItems: 'center', minHeight: 320 }}>
        <CircularProgress />
      </Box>
    );
  }

  return (
    <Box sx={{ direction: 'rtl', maxWidth: 1100, mx: 'auto' }}>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2}>
        <Typography variant="h4" sx={{ fontWeight: 700 }}>
          {editing ? 'تعديل بيانات العميل' : 'أضف عميل جديد'}
        </Typography>
        {step === 1 && !editing && (
          <Button onClick={() => setStep(0)}>تغيير الرقم الوطني</Button>
        )}
      </Box>

      {!editing && (
        <Box display="flex" justifyContent="flex-end" gap={1} mb={2}>
          <Chip label="رقم وطني" color={step === 0 ? 'success' : 'default'} />
          <Typography color="text.secondary">›</Typography>
          <Chip label="بيانات العميل" color={step === 1 ? 'warning' : 'default'} />
        </Box>
      )}

      {saved && <Alert severity="success" sx={{ mb: 2 }}>{savedMessage}</Alert>}

      {error && (
        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>
      )}

      {/* ========== الخطوة 0: الرقم الوطني ========== */}
      {step === 0 && (
        <Paper sx={{ p: 4, textAlign: 'center' }}>
          <Alert severity="info" sx={{ mb: 3, justifyContent: 'center' }}>
            أدخل الرقم الوطني المكوّن من 11 خانة للبدء بإنشاء المشترك وحساب Radius
          </Alert>
          <TextField
            label="الرقم الوطني *"
            value={form.nationalId}
            onChange={(e) => set('nationalId', e.target.value.replace(/\D/g, '').slice(0, 11))}
            inputProps={{ maxLength: 11, inputMode: 'numeric', style: { textAlign: 'center', fontSize: 22, letterSpacing: 4 } }}
            helperText={`${form.nationalId.length}/11 خانة`}
            error={form.nationalId.length > 0 && form.nationalId.length !== 11}
            sx={{ maxWidth: 360 }}
            fullWidth
          />
          <Box mt={3}>
            <Button
              variant="contained"
              size="large"
              endIcon={identifiersLoading ? <CircularProgress size={18} color="inherit" /> : <ArrowForward />}
              disabled={form.nationalId.length !== 11 || identifiersLoading}
              onClick={goToStep1}
            >
              {identifiersLoading ? 'جاري التوليد...' : 'متابعة إلى بيانات العميل'}
            </Button>
          </Box>
        </Paper>
      )}

      {/* ========== الخطوة 1: البيانات الكاملة ========== */}
      {step === 1 && (
        <Paper sx={{ p: 3 }}>
          <Alert severity="info" sx={{ mb: 3 }}>
            {editing
              ? 'تعديل البيانات الأساسية والعنوان ونقطة الاستقبال. تغيير اسم المستخدم ينقل الحساب في RADIUS ويفصل الجلسة الحيّة، فحدّثه في جهاز العميل بعد الحفظ. الباقة وكلمة المرور والحالة تُدار من أزرارها الخاصة حتى تبقى متزامنة مع RADIUS.'
              : 'مشترك جديد: أكمل جميع الحقول المطلوبة وصور الهوية لإنشاء المستخدم المحلي وحساب Radius.'}
            <Chip label={form.nationalId} size="small" sx={{ ml: 1 }} color="error" variant="outlined" />
          </Alert>

          {/* معلومات الاشتراك */}
          <Typography variant="subtitle1" fontWeight={700} mb={2}>معلومات الاشتراك</Typography>
          <Grid container spacing={2} mb={3}>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="اسم المستخدم" value={form.username}
                onChange={(e) => set('username', e.target.value)}
                error={editing && !form.username.trim()}
                helperText={editing
                  ? 'تغييره ينقله في RADIUS ويفصل الجلسة الحيّة — حدّثه في جهاز العميل بعد الحفظ'
                  : 'تلقائي: الرقم الوطني-التسلسل@sham.net (يزيد إن وُجد حساب سابق)'} />
            </Grid>
            {!editing && (
              <>
                <Grid item xs={12} md={6}>
                  <TextField fullWidth select label="الباقة" value={form.planId}
                    disabled={form.freeSubscription}
                    onChange={(e) => set('planId', e.target.value === '' ? '' : Number(e.target.value))}>
                    <MenuItem value="">— اختر باقة —</MenuItem>
                    {plans.map((p) => (
                      <MenuItem key={p.id} value={p.id}>{p.name} — {p.speed} — {lira(p.price)}</MenuItem>
                    ))}
                  </TextField>
                </Grid>
                <Grid item xs={12} md={6}>
                  <TextField fullWidth label="كلمة المرور" type={showPass ? 'text' : 'password'} value={form.password}
                    onChange={(e) => set('password', e.target.value)}
                    helperText="مولَّدة تلقائياً — التعديل يحدّث التأكيد أيضاً"
                    InputProps={{
                      endAdornment: (
                        <InputAdornment position="end">
                          <IconButton onClick={() => setShowPass((s) => !s)} edge="end">
                            {showPass ? <VisibilityOff /> : <Visibility />}
                          </IconButton>
                        </InputAdornment>
                      ),
                    }}
                  />
                </Grid>
                <Grid item xs={12} md={6}>
                  <TextField fullWidth label="تأكيد كلمة المرور" type={showPass ? 'text' : 'password'}
                    value={form.passwordConfirm}
                    onChange={(e) => set('passwordConfirm', e.target.value)}
                    helperText="يُملأ تلقائياً بنفس كلمة المرور المولَّدة"
                  />
                </Grid>
              </>
            )}
            <Grid item xs={12} md={4}>
              <TextField
                fullWidth
                label="رقم العقد"
                value={form.contractNumber}
                onChange={(e) => set('contractNumber', e.target.value)}
                helperText="يُولَّد تلقائياً وبشكل فريد — يمكن تعديله"
                InputProps={{ readOnly: false }}
              />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField
                fullWidth
                select
                required={!editing}
                label={editing ? 'المدينة' : 'المدينة *'}
                value={form.city}
                onChange={(e) => handleCityChange(e.target.value)}
                helperText={
                  form.city && form.mikroTikServerId
                    ? `مرتبط بالسيرفر: ${servers.find((s) => s.id === form.mikroTikServerId)?.name || form.mikroTikServerId}`
                    : regions.length
                      ? 'مناطق السيرفرات — اختر الراوتر صراحةً عند الحاجة'
                      : 'لا توجد مناطق — أضف سيرفرات MikroTik أولاً'
                }
              >
                <MenuItem value="">— اختر المدينة —</MenuItem>
                {editing && form.city && !regions.includes(form.city) && (
                  <MenuItem value={form.city}>{form.city}</MenuItem>
                )}
                {regions.map((r) => (
                  <MenuItem key={r} value={r}>{r}</MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField
                fullWidth
                select
                required={!editing}
                label={editing ? 'راوتر MikroTik' : 'راوتر MikroTik *'}
                value={form.mikroTikServerId}
                onChange={(e) => set('mikroTikServerId', e.target.value === '' ? '' : Number(e.target.value))}
                helperText="الجهاز الذي يخدم العميل — مستقل عن الفرع الإداري"
              >
                <MenuItem value="">— بدون راوتر —</MenuItem>
                {form.mikroTikServerId && !servers.some((s) => s.id === form.mikroTikServerId) && (
                  <MenuItem value={form.mikroTikServerId}>الراوتر الحالي (#{form.mikroTikServerId})</MenuItem>
                )}
                {servers.map((s) => (
                  <MenuItem key={s.id} value={s.id}>
                    {s.name} — {s.region}{s.isEnabled ? (s.isOnline ? ' — متصل' : ' — غير متصل') : ' — معطل'}
                  </MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField
                fullWidth
                select
                label="الفرع"
                value={form.branchId}
                onChange={(e) => set('branchId', e.target.value === '' ? '' : Number(e.target.value))}
                helperText={
                  branches.length
                    ? 'مكانٌ إداري يتبع له العميل — غير سيرفر المنطقة'
                    : 'لا فروع بعد — أنشئها من «الفروع والمدن»'
                }
              >
                <MenuItem value="">— بدون فرع —</MenuItem>
                {form.branchId && !branches.some((b) => b.id === form.branchId) && (
                  <MenuItem value={form.branchId}>الفرع الحالي (#{form.branchId})</MenuItem>
                )}
                {branches.map((b) => (
                  <MenuItem key={b.id} value={b.id}>{b.name}{b.city ? ` — ${b.city}` : ''}</MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="الشقة / المنطقة" value={form.apartment || form.area}
                onChange={(e) => { set('apartment', e.target.value); set('area', e.target.value); }} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="الشارع" value={form.street} onChange={(e) => set('street', e.target.value)} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="العنوان الكامل" value={form.address} onChange={(e) => set('address', e.target.value)} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={form.notes} onChange={(e) => set('notes', e.target.value)} multiline minRows={2} />
            </Grid>

            {/* نقطة الاستقبال: صحنٌ بعنوانه أو علبةٌ في نقطة توزيعٍ مسجَّلة */}
            <Grid item xs={12}>
              <ReceivePointFields
                value={{
                  receiveType: form.receiveType,
                  dishIp: form.dishIp,
                  distributionPointId: form.distributionPointId,
                  boxNumber: form.boxNumber,
                }}
                onChange={(patch) => {
                  setSaved(false);
                  setForm((prev) => ({ ...prev, ...patch }));
                }}
              />
            </Grid>

            {/* اشتراك مجاني */}
            {!editing && (
              <Grid item xs={12}>
                <Paper variant="outlined" sx={{ p: 2, bgcolor: form.freeSubscription ? 'success.50' : 'background.paper' }}>
                  <FormControlLabel
                    control={
                      <Checkbox
                        checked={form.freeSubscription}
                        onChange={(e) => set('freeSubscription', e.target.checked)}
                        color="success"
                      />
                    }
                    label={<Typography fontWeight={700}>طلب اشتراك مجاني (باقة مجانية بسرعة محددة)</Typography>}
                  />
                  {form.freeSubscription && (
                    <Grid container spacing={2} mt={0.5}>
                      <Grid item xs={12} md={6}>
                        <TextField fullWidth label="سرعة الاشتراك المجاني" value={form.freeSpeed}
                          onChange={(e) => set('freeSpeed', e.target.value)}
                          helperText="مثال: 2M/2M أو 5M/5M" />
                      </Grid>
                      <Grid item xs={12} md={6}>
                        <TextField fullWidth type="number" label="المدة بالأيام" value={form.freeDays}
                          onChange={(e) => set('freeDays', Number(e.target.value) || 30)} />
                      </Grid>
                    </Grid>
                  )}
                </Paper>
              </Grid>
            )}
          </Grid>

          <Divider sx={{ my: 3 }} />

          {/* معلومات المشترك */}
          <Box display="flex" justifyContent="space-between" alignItems="center" mb={2}>
            <Typography variant="subtitle1" fontWeight={700}>معلومات المشترك</Typography>
            {!editing && (
              <FormControlLabel
                control={<Switch checked={form.isActive} onChange={(e) => set('isActive', e.target.checked)} color="error" />}
                label="الحالة"
              />
            )}
          </Box>
          <Grid container spacing={2} mb={3}>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="الاسم الظاهر" value={form.displayName} onChange={(e) => set('displayName', e.target.value)} />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth select label="اللقب / الكنية" value={form.title} onChange={(e) => set('title', e.target.value)}>
                <MenuItem value="">—</MenuItem>
                <MenuItem value="السيد">السيد</MenuItem>
                <MenuItem value="السيدة">السيدة</MenuItem>
                <MenuItem value="الآنسة">الآنسة</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth select label={editing ? 'الجنس' : 'الجنس *'} value={form.gender}
                onChange={(e) => set('gender', e.target.value)} required={!editing}>
                <MenuItem value="ذكر">ذكر</MenuItem>
                <MenuItem value="أنثى">أنثى</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="الاسم الأول *" value={form.firstName} onChange={(e) => set('firstName', e.target.value)} required />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="الاسم الأخير *" value={form.lastName} onChange={(e) => set('lastName', e.target.value)} required />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="الهاتف *" value={form.phone} onChange={(e) => set('phone', e.target.value)} required />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label="البريد الإلكتروني" value={form.email} onChange={(e) => set('email', e.target.value)} />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="هاتف إضافي" value={form.secondaryPhone}
                onChange={(e) => set('secondaryPhone', e.target.value)} inputProps={{ inputMode: 'tel' }} />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="عنوان MAC" value={form.macAddress}
                onChange={(e) => set('macAddress', e.target.value)}
                helperText="اختياري — مثال 00:11:22:33:44:55"
                inputProps={{ dir: 'ltr', style: { textAlign: 'right' } }} />
            </Grid>
            <Grid item xs={12} md={4}>
              <TextField fullWidth label="عنوان IP" value={form.ipAddress}
                onChange={(e) => set('ipAddress', e.target.value)}
                helperText="اختياري — عنوان العميل على الشبكة"
                inputProps={{ dir: 'ltr', style: { textAlign: 'right' } }} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label={editing ? 'اسم الأب' : 'اسم الأب *'} value={form.fatherName}
                onChange={(e) => set('fatherName', e.target.value)} required={!editing} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label={editing ? 'اسم الأم' : 'اسم الأم *'} value={form.motherName}
                onChange={(e) => set('motherName', e.target.value)} required={!editing} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth type="date" label={editing ? 'تاريخ الولادة' : 'تاريخ الولادة *'} value={form.birthDate}
                onChange={(e) => set('birthDate', e.target.value)} InputLabelProps={{ shrink: true }} required={!editing} />
            </Grid>
            <Grid item xs={12} md={6}>
              <TextField fullWidth label={editing ? 'محل الولادة' : 'محل الولادة *'} value={form.birthPlace}
                onChange={(e) => set('birthPlace', e.target.value)} required={!editing} />
            </Grid>
          </Grid>

          <Divider sx={{ my: 3 }} />

          {/* الهوية */}
          <Typography variant="subtitle1" fontWeight={700} mb={0.5}>
            الهوية الشخصية{!editing ? ' *' : ''}
          </Typography>
          <Typography variant="caption" color="text.secondary" display="block" mb={2}>
            {editing ? 'يمكن تحديث الصور أو إبقاء المرفقات الحالية' : 'صورتا الهوية مطلوبتان — '}
            JPEG أو PNG أو GIF أو WebP — بحد أقصى 10 ميجابايت
          </Typography>
          <Grid container spacing={2} mb={3}>
            <Grid item xs={12} md={6}>
              <ImageBox label="الوجه الأمامي للهوية الوطنية" required={!editing} value={form.idFrontImage}
                onChange={(v) => set('idFrontImage', v)} onClear={() => set('idFrontImage', '')} />
            </Grid>
            <Grid item xs={12} md={6}>
              <ImageBox label="الوجه الخلفي للهوية الوطنية" required={!editing} value={form.idBackImage}
                onChange={(v) => set('idBackImage', v)} onClear={() => set('idBackImage', '')} />
            </Grid>
          </Grid>

          {/* العقد */}
          <Typography variant="subtitle1" fontWeight={700} mb={0.5}>مستندات العقد</Typography>
          <Typography variant="caption" color="text.secondary" display="block" mb={2}>اختياري</Typography>
          <Grid container spacing={2} mb={3}>
            <Grid item xs={12} md={6}>
              <ImageBox label="صورة العقد (الوجه الأمامي)" value={form.contractFrontImage}
                onChange={(v) => set('contractFrontImage', v)} onClear={() => set('contractFrontImage', '')} />
            </Grid>
            <Grid item xs={12} md={6}>
              <ImageBox label="صورة العقد (الوجه الخلفي)" value={form.contractBackImage}
                onChange={(v) => set('contractBackImage', v)} onClear={() => set('contractBackImage', '')} />
            </Grid>
          </Grid>

          <Box display="flex" justifyContent="space-between" mt={2}>
            <Button startIcon={<ArrowBack />} onClick={() => editing ? navigate('/clients') : setStep(0)}>
              {editing ? 'قائمة العملاء' : 'رجوع'}
            </Button>
            <Button
              variant="contained"
              color="error"
              size="large"
              startIcon={loading
                ? <CircularProgress size={18} color="inherit" />
                : editing ? <SaveIcon /> : <PersonAdd />}
              disabled={loading}
              onClick={handleSubmit}
            >
              {loading ? 'جاري الحفظ...' : editing ? 'حفظ التعديلات' : 'أضف عميل جديد'}
            </Button>
          </Box>
        </Paper>
      )}

      {/* نجاح + عرض كلمة المرور */}
      <Dialog open={successOpen} onClose={() => navigate('/clients')} maxWidth="sm" fullWidth>
        <DialogTitle>تم إنشاء العميل بنجاح</DialogTitle>
        <DialogContent>
          <Alert severity="success" sx={{ mb: 2 }}>
            احفظ بيانات الدخول — كلمة المرور تُعرض هنا مرة واحدة
          </Alert>
          {cardMissing && (
            <Alert severity="warning" sx={{ mb: 2 }}>
              أُنشئ العميل في النظام، لكن بطاقةَ RADIUS لم تُكتَبْ — لن يدخلَ الشبكةَ حتى تُصلَحَ
              البطاقةُ بالتفعيلِ أو التجديدِ بعدَ إصلاحِ وصولِ التطبيقِ إلى قاعدةِ RADIUS.
            </Alert>
          )}
          <Paper variant="outlined" sx={{ p: 2 }}>
            <Typography><strong>المعرّف / المستخدم:</strong> {created?.username}</Typography>
            <Typography sx={{ mt: 1 }}>
              <strong>كلمة المرور:</strong>{' '}
              <Box component="span" sx={{ color: 'error.main', fontSize: 22, fontWeight: 800, fontFamily: 'monospace' }}>
                {created?.password}
              </Box>
            </Typography>
            <Typography sx={{ mt: 1 }}><strong>رقم العقد:</strong> {created?.contractNumber ?? form.contractNumber}</Typography>
            <Typography sx={{ mt: 1 }}><strong>الاسم:</strong> {created?.fullName}</Typography>
            <Typography><strong>الرقم الوطني:</strong> {created?.nationalId}</Typography>
            <Typography><strong>الهاتف:</strong> {created?.phone}</Typography>
            <Typography><strong>المدينة:</strong> {created?.city ?? form.city}</Typography>
            <Typography>
              <strong>السيرفر:</strong>{' '}
              {servers.find((s) => s.id === (created?.mikroTikServerId ?? form.mikroTikServerId))?.name
                || created?.mikroTikServerId
                || form.mikroTikServerId
                || '—'}
            </Typography>
          </Paper>
        </DialogContent>
        {welcomeLink && (
          <Typography variant="caption" color="text.secondary" sx={{ px: 2 }}>
            رسالةُ الترحيب جاهزة في «رسائل المشتركين» — الرابطُ يحمل كلمة المرور مرةً واحدة، فلا يُعاد نشره.
          </Typography>
        )}
        <DialogActions>
          {welcomeLink && (
            <Button href={welcomeLink} target="_blank" rel="noopener noreferrer" color="success">
              إرسال الترحيب في واتساب
            </Button>
          )}
          <Button variant="contained" onClick={() => navigate('/clients')}>إلى قائمة العملاء</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
