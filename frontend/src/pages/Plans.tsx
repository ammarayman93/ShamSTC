import { useState, useEffect } from 'react';
import {
  Box,
  Typography,
  Paper,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  Button,
  IconButton,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  TextField,
  Chip,
  Alert,
  CircularProgress,
  Switch,
  Tooltip,
} from '@mui/material';
import {
  Add as AddIcon,
  Edit as EditIcon,
  Delete as DeleteIcon,
  Refresh as RefreshIcon,
  ArrowUpward as UpIcon,
  ArrowDownward as DownIcon,
  MergeType as MergeIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { currencySymbol } from '../services/money';
import { useConfirm } from '../components/Confirm';
import UnifyPlanDialog from '../components/UnifyPlanDialog';
import { useAuth } from '../context/AuthContext';

interface Plan {
  id: number;
  name: string;
  speed: string;
  price: number;
  durationDays: number;
  isActive: boolean;
  sortOrder: number;
  quotaGB: number | null;
}

// سقفٌ منطقيٌّ للعرض: ما فوقَهُ رقمٌ كُتِبَ سهواً لا باقة، والخادمُ يرفضُهُ أيضاً.
const MAX_QUOTA_GB = 102400;

function quotaLabel(quotaGB?: number | null) {
  return quotaGB && quotaGB > 0 ? `${quotaGB} GB` : 'غير محدودة';
}

export default function Plans() {
  const ask = useConfirm();
  const { isAdmin } = useAuth();
  const [plans, setPlans] = useState<Plan[]>([]);
  const [loading, setLoading] = useState(true);
  const [dialogOpen, setDialogOpen] = useState(false);
  const [editingPlan, setEditingPlan] = useState<Plan | null>(null);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [submitting, setSubmitting] = useState(false);
  // سطرٌ واحدٌ تحت الطلبِ: مقعدٌ يُحرَّكُ أو مصباحٌ يُقلَّبُ — فلو سُمِحَ لنقرتينِ
  // على سطرينِ معاً عادَ الأخيرُ بترتيبٍ قرأَهُ قبلَ أن ينتهيَ الأولُ.
  const [busyRow, setBusyRow] = useState<number | null>(null);
  // التوحيدُ قرارٌ على دفعةٍ لا على سطرٍ: يُفتَحُ من رأسِ الصفحةِ على العمومِ، ومن السطرِ
  // على هذهِ الباقةِ بعينِها — لأنَّ من صحَّحَ اسمَ باقةٍ يريدُ أن يلمَّ أهلَها معها.
  const [unifyOpen, setUnifyOpen] = useState(false);
  const [unifyPlanId, setUnifyPlanId] = useState<number | null>(null);
  
  const [formData, setFormData] = useState({
    name: '',
    speed: '',
    price: '',
    durationDays: '30',
    quotaGB: '',
  });

  useEffect(() => {
    fetchPlans();
  }, []);

    // الهدوءُ للقراءَةِ التي تلي طلباً: إعادةُ ترتيبٍ لا تعني صفحةً بيضاءَ نصفَ ثانيةٍ،
    // بل قائمةٌ تعودُ بأرقامِها كما رآها الخادمُ.
    const fetchPlans = async (quiet = false) => {
        if (!quiet) setLoading(true);

        try {
            const response = await api.get('/plans');

            if (response.data?.success) {
                setPlans(response.data.data || []);
            } else {
                setPlans([]);
                setError('فشل في تحميل الباقات');
            }
        } catch (error) {
            console.error('Error fetching plans:', error);
            setError('فشل في تحميل الباقات');
            setPlans([]);
        } finally {
            if (!quiet) setLoading(false);
        }
    };

  // 🧭 المقعدُ يُقرأُ من الجوابِ لا من الشاشةِ: الطلبُ يُجيبُ «مقعدُها الآنَ كذا من ن»،
  // والقائمةُ تُعادُ هادئةً حتى لا يبقى رقمٌ على الشاشةِ لا يوافقُ ما في القاعدةِ.
  const movePlan = async (plan: Plan, direction: 'up' | 'down') => {
    setBusyRow(plan.id);
    setError('');
    try {
      const response = await api.post(`/plans/${plan.id}/move`, null, { params: { direction } });
      const data = response.data?.data;
      if (data?.message) {
        setSuccess(data.message);
      } else {
        setError('لم يُجبِ الخادمُ بمقعدٍ جديدٍ — حدِّثِ القائمةَ قبلَ أن تعيدَ المحاولةَ.');
      }
      await fetchPlans(true);
      setTimeout(() => setSuccess(''), 4000);
    } catch (err: any) {
      setError(err.response?.data?.message || 'لم يتغيّرِ الترتيبُ: لم يصلِ الطلبُ إلى الخادمِ.');
      // الفشلُ يعني أنَّ أرقامَ الشاشةِ قد تكونُ من زمنٍ آخرَ: تُعادُ القراءةُ هادئةً
      // حتى لا يبقى مقعدٌ معروضٌ لم يكتبْهُ أحدٌ.
      await fetchPlans(true);
    } finally {
      setBusyRow(null);
    }
  };

  // 💡 الحالةُ كاتبُها هذا الزرُّ وحدَهُ: لا تُرسَلُ مع البطاقةِ ولا تُقلَّبُ محليّاً،
  // فمَن أطفأَ باقةً يريدُ أن يرى كم اشتراكاً حيّاً بقيَ عليها لا أن يقرأَ «تمَّ» فقط.
  const setPlanActive = async (plan: Plan, value: boolean) => {
    setBusyRow(plan.id);
    setError('');
    try {
      const response = await api.post(`/plans/${plan.id}/active`, null, { params: { value } });
      const data = response.data?.data;
      if (data && typeof data.changed === 'boolean') {
        setSuccess(data.message ?? 'لم يتركِ الخادمُ كلمةً، فحدِّثِ القائمةَ لتقرأَ الحقيقةَ.');
      } else {
        setError('لم يُجبِ الخادمُ عن الحالةِ — حدِّثِ القائمةَ قبلَ أيِّ محاولةٍ أخرى.');
      }
      await fetchPlans(true);
      setTimeout(() => setSuccess(''), 4000);
    } catch (err: any) {
      setError(err.response?.data?.message || 'لم تُكتبِ الحالةُ: لم يصلِ الطلبُ إلى الخادمِ.');
      await fetchPlans(true);
    } finally {
      setBusyRow(null);
    }
  };

  const handleOpenDialog = (plan?: Plan) => {
    if (plan) {
      // للتعديل - تعبئة الحقول بالبيانات الموجودة
      setEditingPlan(plan);
      setFormData({
        name: plan.name,
        speed: plan.speed,
        price: plan.price.toString(),
        durationDays: plan.durationDays.toString(),
        quotaGB: plan.quotaGB ? plan.quotaGB.toString() : '',
      });
    } else {
      // للإضافة - تعبئة حقول فارغة
      setEditingPlan(null);
      setFormData({
        name: '',
        speed: '',
        price: '',
        durationDays: '30',
        quotaGB: '',
      });
    }
    setDialogOpen(true);
  };

  const handleCloseDialog = () => {
    setDialogOpen(false);
    setEditingPlan(null);
    setFormData({
      name: '',
      speed: '',
      price: '',
      durationDays: '30',
      quotaGB: '',
    });
    setError('');
  };

  const handleSubmit = async () => {
    // التحقق من صحة البيانات
    if (!formData.name.trim()) {
      setError('اسم الباقة مطلوب');
      return;
    }
    if (!formData.speed.trim()) {
      setError('السرعة مطلوبة');
      return;
    }
    if (!formData.price || parseFloat(formData.price) <= 0) {
      setError('السعر يجب أن يكون أكبر من صفر');
      return;
    }
    if (!formData.durationDays || parseInt(formData.durationDays) <= 0) {
      setError('المدة يجب أن تكون أكبر من صفر');
      return;
    }
    // الفراغُ معنىً صالحٌ (غير محدودة)، أمّا صفرٌ أو سالبٌ أو كسرٌ فلا: تُترَكُ الخانةُ
    // كما كتبَها الموظفُ لتُرفَضَ في الخادمِ بدلَ أن تُقلَّبَ صامتةً إلى سقفٍ آخر.
    const quotaText = formData.quotaGB.trim();
    if (quotaText !== '') {
      const q = Number(quotaText);
      if (!Number.isInteger(q) || q <= 0) {
        setError('الحصةُ عددٌ صحيحٌ من الغيغابايت، أو اتركها فارغةً لتصبح الباقة غير محدودة');
        return;
      }
      if (q > MAX_QUOTA_GB) {
        setError(`الحصةُ معقولةٌ حتى ${MAX_QUOTA_GB} GB — راجع الرقم قبل الحفظ`);
        return;
      }
    }

    setSubmitting(true);
    setError('');

    try {
      const data = {
        name: formData.name,
        speed: formData.speed,
        price: parseFloat(formData.price),
        durationDays: parseInt(formData.durationDays),
        quotaGB: quotaText === '' ? null : parseInt(quotaText, 10),
        // لا مقعدَ ولا حالةَ في هذهِ الرسالةِ: البطاقةُ تكتبُ السعرَ والسرعةَ والمدةَ
        // والحصةَ، أمّا الرتبةُ فزرُّها والاشتعالُ زرُّه — فبطاقةٌ حُمِلَت قبلَ أن
        // يُعيدَ زميلٌ الترتيبَ لا تنكسُ قرارَهُ حينَ تُحفظُ.
      };

      if (editingPlan) {
        // تعديل
        await api.put(`/plans/${editingPlan.id}`, data);
        setSuccess('تم تعديل الباقة بنجاح');
      } else {
        // إضافة جديدة
        await api.post('/plans', data);
        setSuccess('تم إضافة الباقة بنجاح');
      }
      
      handleCloseDialog();
      fetchPlans();
      
      setTimeout(() => setSuccess(''), 3000);
    } catch (err: any) {
      setError(err.response?.data?.message || 'حدث خطأ أثناء حفظ الباقة');
    } finally {
      setSubmitting(false);
    }
  };

  const handleDelete = async (id: number, name: string) => {
    if (await ask(`هل أنت متأكد من حذف الباقة "${name}"؟`, { danger: true })) {
      try {
        await api.delete(`/plans/${id}`);
        setSuccess('تم حذف الباقة بنجاح');
        fetchPlans();
        setTimeout(() => setSuccess(''), 3000);
      } catch (err: any) {
        setError(err.response?.data?.message || 'حدث خطأ أثناء الحذف');
        setTimeout(() => setError(''), 3000);
      }
    }
  };

  if (loading) {
    return (
      <Box display="flex" justifyContent="center" alignItems="center" minHeight="200px">
        <CircularProgress />
      </Box>
    );
  }

  // القائمةُ كما أعادَها الخادمُ مرتَّبةً هي المرجعُ: الرقمانِ في رأسِ كلِّ سطرٍ
  // ومقعدُها في القاعدةِ شيءٌ واحدٌ بعدَ أولِ حركةٍ، لأنَّ /move يُعيدُ ترقيمَ الكلِّ 1..ن.
  const ordered = Array.isArray(plans) ? plans : [];

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>الباقات والاشتراكات</Typography>
          <Typography variant="body2" color="text.secondary">
            السعر والسعة اللذان تُبنى عليهما كل فاتورة وكل جلسة راديوس. الرقمُ مقعدُ الباقةِ
            في كلِّ قائمةِ بيعٍ، والزرُّ يبيعُها أو يُطفئُها دونَ أن يمسَّ سعراً ولا شرحاً.
          </Typography>
        </Box>
        <Box>
          <Button variant="outlined" startIcon={<RefreshIcon />} onClick={() => fetchPlans()} sx={{ mr: 1 }}>
            تحديث
          </Button>
          {isAdmin && (
            <Button
              variant="outlined"
              color="secondary"
              startIcon={<MergeIcon />}
              onClick={() => { setUnifyPlanId(null); setUnifyOpen(true); }}
              sx={{ mr: 1 }}
            >
              توحيدُ المسمّى
            </Button>
          )}
          <Button variant="contained" startIcon={<AddIcon />} onClick={() => handleOpenDialog()}>
            باقة جديدة
          </Button>
        </Box>
      </Box>

      {success && (
        <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>
          {success}
        </Alert>
      )}
      
      {error && (
        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
          {error}
        </Alert>
      )}

      <TableContainer component={Paper}>
        <Table>
          <TableHead>
            <TableRow>
              <TableCell>الترتيب</TableCell>
              <TableCell>اسم الباقة</TableCell>
              <TableCell>السرعة</TableCell>
              <TableCell>السعر ({currencySymbol('SYP')})</TableCell>
              <TableCell>المدة (يوم)</TableCell>
              <TableCell>حصة البيانات</TableCell>
              <TableCell>الحالة</TableCell>
              <TableCell>الإجراءات</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {ordered.map((plan, idx) => (
              <TableRow key={plan.id} hover>
                <TableCell>
                  <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                    <Chip size="small" variant="outlined" label={idx + 1} />
                    {isAdmin && (
                      busyRow === plan.id ? (
                        <CircularProgress size={16} />
                      ) : (
                        <>
                          <Tooltip title="تصعيدٌ إلى صدرِ القائمةِ">
                            <span>
                              <IconButton
                                size="small"
                                disabled={idx === 0 || busyRow !== null}
                                onClick={() => movePlan(plan, 'up')}
                                aria-label={`تصعيدُ ${plan.name}`}
                              >
                                <UpIcon fontSize="small" />
                              </IconButton>
                            </span>
                          </Tooltip>
                          <Tooltip title="إنزالٌ مقعداً واحداً">
                            <span>
                              <IconButton
                                size="small"
                                disabled={idx === ordered.length - 1 || busyRow !== null}
                                onClick={() => movePlan(plan, 'down')}
                                aria-label={`إنزالُ ${plan.name}`}
                              >
                                <DownIcon fontSize="small" />
                              </IconButton>
                            </span>
                          </Tooltip>
                        </>
                      )
                    )}
                  </Box>
                </TableCell>
                <TableCell>{plan.name}</TableCell>
                <TableCell>{plan.speed}</TableCell>
                <TableCell>{plan.price.toLocaleString()}</TableCell>
                <TableCell>{plan.durationDays}</TableCell>
                <TableCell>
                  <Chip
                    size="small"
                    variant={plan.quotaGB ? 'filled' : 'outlined'}
                    color={plan.quotaGB ? 'info' : 'default'}
                    label={quotaLabel(plan.quotaGB)}
                  />
                </TableCell>
                <TableCell>
                  <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                    <Chip
                      label={plan.isActive ? 'نشطة' : 'مطفأة'}
                      color={plan.isActive ? 'success' : 'default'}
                      size="small"
                    />
                    {isAdmin && (
                      <Tooltip title={plan.isActive ? 'أطفئِ الباقةَ: لا تُباعُ ولا تُجدَّدُ' : 'أعِدِ الباقةَ إلى البيعِ'}>
                        <span>
                          <Switch
                            size="small"
                            checked={plan.isActive}
                            disabled={busyRow !== null}
                            onChange={() => setPlanActive(plan, !plan.isActive)}
                            inputProps={{ 'aria-label': `حالةُ ${plan.name}` }}
                          />
                        </span>
                      </Tooltip>
                    )}
                  </Box>
                </TableCell>
                <TableCell>
                  <IconButton size="small" onClick={() => handleOpenDialog(plan)} title="تعديل">
                    <EditIcon fontSize="small" />
                  </IconButton>
                  {isAdmin && (
                    <IconButton
                      size="small"
                      color="secondary"
                      onClick={() => { setUnifyPlanId(plan.id); setUnifyOpen(true); }}
                      title="لمّ أهلُ السرعةِ الواحدةِ تحت هذا الاسمِ"
                      aria-label={`توحيدُ مسمّى ${plan.name}`}
                    >
                      <MergeIcon fontSize="small" />
                    </IconButton>
                  )}
                  <IconButton size="small" color="error" onClick={() => handleDelete(plan.id, plan.name)} title="حذف">
                    <DeleteIcon fontSize="small" />
                  </IconButton>
                </TableCell>
              </TableRow>
            ))}
            {ordered.length === 0 && (
              <TableRow>
                <TableCell colSpan={8} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                  {error ? 'لا باقات معروضة لأن التحميل لم ينجح.' : 'لا باقات بعد — أول باقة تُضاف تظهر في الفوترة والاشتراكات.'}
                </TableCell>
              </TableRow>
            )}
          </TableBody>
        </Table>
      </TableContainer>

      {/* نافذة إضافة/تعديل باقة */}
      <Dialog open={dialogOpen} onClose={handleCloseDialog} maxWidth="sm" fullWidth>
        <DialogTitle>
          {editingPlan ? 'تعديل باقة' : 'إضافة باقة جديدة'}
        </DialogTitle>
        <DialogContent>
          {error && (
            <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
              {error}
            </Alert>
          )}
          <Box sx={{ mt: 2 }}>
            <TextField
              fullWidth
              label="اسم الباقة"
              value={formData.name}
              onChange={(e) => setFormData({ ...formData, name: e.target.value })}
              margin="normal"
              required
              placeholder="مثال: 4Mb/s (Damascus) 2025"
            />
            <TextField
              fullWidth
              label="السرعة (رفع/تنزيل)"
              value={formData.speed}
              onChange={(e) => setFormData({ ...formData, speed: e.target.value })}
              margin="normal"
              required
              placeholder="مثال: 5M/20M"
              helperText="وفق صيغة MikroTik: القيمة الأولى لرفع العميل والثانية لتنزيله. تُقبل 10M و5M/20M و2Mb/s، وما لا يُقرأ يُرفض عند الحفظ."
            />
            <TextField
              fullWidth
              label={`السعر (${currencySymbol('SYP')})`}
              type="number"
              value={formData.price}
              onChange={(e) => setFormData({ ...formData, price: e.target.value })}
              margin="normal"
              required
              InputProps={{ inputProps: { min: 0 } }}
            />
            <TextField
              fullWidth
              label="المدة (يوم)"
              type="number"
              value={formData.durationDays}
              onChange={(e) => setFormData({ ...formData, durationDays: e.target.value })}
              margin="normal"
              required
              InputProps={{ inputProps: { min: 1 } }}
            />
            <TextField
              fullWidth
              label="حصة البيانات (GB)"
              type="number"
              value={formData.quotaGB}
              onChange={(e) => setFormData({ ...formData, quotaGB: e.target.value })}
              margin="normal"
              placeholder="اتركها فارغة = غير محدودة"
              InputProps={{ inputProps: { min: 1, step: 1 } }}
              helperText={`باقةٌ محدودةٌ بحصةٍ: تُكتَبُ الحصةُ في radreply عندَ كلِّ تفعيلٍ أو تجديدٍ، والرقيبُ يقيسُ الاستهلاكَ من جلساتِ RADIUS على دورةِ الاشتراكِ لا على الجلسةِ الواحدةِ — فإذا أُكِلَت قطَع. القطعُ نفسُهُ يعملُ فقط بعدَ فتحِ Quota:EnforceEnabled في النشرِ، وإلا كانَ الرقمُ عرضاً. الحدُّ الأقصى ${MAX_QUOTA_GB} GB.`}
            />
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={handleCloseDialog}>إلغاء</Button>
          <Button onClick={handleSubmit} variant="contained" disabled={submitting}>
            {submitting ? <CircularProgress size={24} /> : (editingPlan ? 'تحديث' : 'إضافة')}
          </Button>
        </DialogActions>
      </Dialog>

      <UnifyPlanDialog
        open={unifyOpen}
        plans={ordered.map((p) => ({ id: p.id, name: p.name, speed: p.speed }))}
        initialPlanId={unifyPlanId}
        onClose={() => setUnifyOpen(false)}
        onDone={() => fetchPlans(true)}
      />
    </Box>
  );
}