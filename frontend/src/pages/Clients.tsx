// frontend/src/pages/Clients.tsx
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
    TablePagination,
    TextField,
    Button,
    Chip,
    IconButton,
    InputAdornment,
    Menu,
    MenuItem,
    ListItemIcon,
    ListItemText,
    Dialog,
    DialogTitle,
    DialogContent,
    DialogActions,
    Alert,
    CircularProgress,
    Divider,
    FormControl,
    InputLabel,
    Select,
    Grid,
    Checkbox,
} from '@mui/material';
import {
    Add as AddIcon,
    Search as SearchIcon,
    Edit as EditIcon,
    Delete as DeleteIcon,
    Refresh as RefreshIcon,
    MoreVert as MoreVertIcon,
    PlayArrow as ActivateIcon,
    Pause as SuspendIcon,
    DeleteForever as DeleteForeverIcon,
    Save as SaveIcon,
    Close as CloseIcon,
    Autorenew as RenewIcon,
    Speed as SpeedIcon,
    VpnKey as PasswordIcon,
    Visibility as VisibilityIcon,
    VisibilityOff as VisibilityOffIcon,
    VerifiedUser as VerifyIcon,
    CopyAll as CopyAllIcon,
    Event as EventIcon,
    Schedule as ScheduleIcon,
    DriveFileMove as MoveIcon,
    Pageview as OverviewIcon,
    Link as LinkIcon,
    ContentCopy as CopyIcon,
    History as UndoRenewIcon,
} from '@mui/icons-material';
import { useNavigate } from 'react-router-dom';
import api from '../services/api';
import { useDebouncedValue } from '../services/debounce';
import { noteRead, noteUnread } from '../services/readState';
import { ReceivePointFields } from '../components/ReceivePointFields';
import UndoRenewalDialog from '../components/UndoRenewalDialog';
import { useAuth } from '../context/AuthContext';
import { boxCurrency, currencySymbol, isForeign, lira, priced, settleChoices, settleNote, useCashBoxes, useLatestRate, useRateAuthority, BOOKED_RATE_HINT, MISSING_BOOKED_RATE_HINT } from '../services/money';

interface Plan {
    id: number;
    name: string;
    speed: string;
    price: number;
    durationDays: number;
}

interface Subscription {
    id: number;
    planId?: number;
    planName: string;
    planSpeed?: string;
    startDate?: string;
    endDate: string;
    isActive: boolean;
    daysRemaining?: number;
    // أيام «تفعيل 24 ساعة» المعلَّقة، وما ستُضيفه الدورة التالية بعد خصمها.
    tempDaysGranted?: number;
    tempRenewalDays?: number;
}

interface Client {
    id: number;
    username: string;
    fullName: string;
    phone: string;
    email: string;
    status: string;
    nationalId: string;
    macAddress: string;
    ipAddress: string;
    address?: string;
    city?: string;
    area?: string;
    branchId?: number;
    branchName?: string;
    paymentStatus?: string;
    dataUsed?: string;
    createdAt?: string;
    isOnline?: boolean;
    connectionState?: 'online' | 'offline' | 'unread';
    onlineIp?: string;
    onlineMac?: string;
    onlineSince?: string;
    activeSubscription?: Subscription;
    verificationStatus?: string;
    verifiedAt?: string;
    verifiedByName?: string;
    verificationNote?: string;
    mergedIntoId?: number | null;
}

export default function Clients() {
    const [clients, setClients] = useState<Client[]>([]);
    const [total, setTotal] = useState(0);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(10);
    const [search, setSearch] = useState('');
    // الصفحةُ تُطلبُ بالبحثِ الساكنِ لا بحرفِ الكيبوردِ: عشرةُ أحرفٍ كانت عشرةَ
    // استعلاماتٍ يتسابقُ ردُّها، والباحثُ يرى نتيجةَ أولِ كلمتينِ وهو يكتبُ الثالثة.
    const settledSearch = useDebouncedValue(search);
    const [loading, setLoading] = useState(true);
    const [anchorEl, setAnchorEl] = useState<null | HTMLElement>(null);
    const [selectedClient, setSelectedClient] = useState<Client | null>(null);

    // Dialogs
    const [editDialogOpen, setEditDialogOpen] = useState(false);
    const [activateDialogOpen, setActivateDialogOpen] = useState(false);
    const [suspendDialogOpen, setSuspendDialogOpen] = useState(false);
    const [deleteDialogOpen, setDeleteDialogOpen] = useState(false);
    const [permanentDeleteDialogOpen, setPermanentDeleteDialogOpen] = useState(false);
    const [renewDialogOpen, setRenewDialogOpen] = useState(false);
    // الرجوعُ عن تجديدٍ حدثٌ نادرٌ ومالٌ ذاهبٌ آتٍ، فحوارُهُ مستقلٌّ عن حوارِ التجديدِ
    // ولا يُفتَحُ إلا لمن لهُ clients.renew.undo.
    const [undoRenewalsOpen, setUndoRenewalsOpen] = useState(false);
    // شريطُ النجاحِ بعدَ التجديدِ يحملُ يدَ الرجوعِ معه: الخطأُ يظهرُ لحظةَ وقوعِهِ،
    // لا بعدَ تنقُّبٍ في قائمةٍ منقطةٍ لا يعرفُها الموظفُ وقتَ الذُّهولِ.
    const [renewJustDone, setRenewJustDone] = useState(false);
    const [plans, setPlans] = useState<Plan[]>([]);
    const [branches, setBranches] = useState<any[]>([]);
    const [seeAllBranches, setSeeAllBranches] = useState(false);
    const [branchFilter, setBranchFilter] = useState('');
    const [statusFilter, setStatusFilter] = useState('');
    const [verificationFilter, setVerificationFilter] = useState('');
    // فلاترُ الاتصالِ والاشتراكِ والباقةِ تُرسلُ للخادمِ لا للصفحةِ: موظفٌ يرسمُ
    // قائمةَ «المنتهيِّ على باقةِ الكابلِ» من الذاكرةِ يُعيدُ تسجيلَ من لا يراهُ.
    const [connectionFilter, setConnectionFilter] = useState('');
    const [subscriptionFilter, setSubscriptionFilter] = useState('');
    const [planFilter, setPlanFilter] = useState('');
    const [verifyDialogOpen, setVerifyDialogOpen] = useState(false);
    const [verifyForm, setVerifyForm] = useState({ status: 'verified', note: '' });
    const [renewPlanId, setRenewPlanId] = useState<number | ''>('');
    // التجديدُ ليرةٌ في المستند وجيبٌ في الواقع: الخادمُ يقرأ الصندوقَ والتسويةَ
    // والسعرَ من هذا الطلب، وبلا إرسالِها يرسو المالُ حيث شاءَ رمزُ «ACT» وحده.
    const [renewPay, setRenewPay] = useState({ cashBoxId: '', settlementCurrency: 'SYP', settlementRate: '' });
    const { boxes: cashBoxes } = useCashBoxes();
    const [speedDialogOpen, setSpeedDialogOpen] = useState(false);
    const [resetPasswordDialogOpen, setResetPasswordDialogOpen] = useState(false);
    const [linkDialogOpen, setLinkDialogOpen] = useState(false);
    const [linkForm, setLinkForm] = useState({ hours: 72, notes: '' });
    const [linkResult, setLinkResult] = useState<any>(null);

    // Forms / state
    const [editFormData, setEditFormData] = useState<any>({});
    // إظهارُ الكلمةِ المكتوبةِ يدويّاً لا قراءتُها من مكانٍ ما: الخطأُ في حرفٍ يُرى قبلَ أن
    // يُدفَعَ صاحبُهُ إلى صالةٍ لا بابَ له فيها.
    const [pwVisible, setPwVisible] = useState(false);
    const [detailLoading, setDetailLoading] = useState(false);
    const [subDates, setSubDates] = useState({ startDate: '', endDate: '' });
    // تواريخُ الاشتراكِ إجراءٌ مستقلٌّ عن بطاقةِ البياناتِ: تعديلُها يمسُّ RADIUS
    // والجلسةَ الحيّةَ في الخادم، فلا يُخلَطُ بحفظِ الاسمِ والهاتفِ في نموذجٍ واحد.
    const [datesDialogOpen, setDatesDialogOpen] = useState(false);
    const [savingDates, setSavingDates] = useState(false);
    // مدى تاريخِ التفعيلِ والانتهاءِ يُرسَلُ للخادمِ: قائمةُ «مَن فعّلَ هذا الشهر»
    // تُصنَعُ من الدفترِ كلِّهِ لا من الصفحةِ المعروضةِ وحدَها.
    const [activatedFrom, setActivatedFrom] = useState('');
    const [activatedTo, setActivatedTo] = useState('');
    const [expiresFrom, setExpiresFrom] = useState('');
    const [expiresTo, setExpiresTo] = useState('');
    // التحديدُ الجماعيُّ لإسنادِ مركزٍ: مدرسةٌ أو حيٌّ يُنقل بكاملِهِ لا اسماً اسماً.
    // لا يُعرضُ إلا للمالكِ (نطاقٌ غيرُ مُقيَّد) — النقلُ بين المراكز قرارُه.
    const [selectedIds, setSelectedIds] = useState<number[]>([]);
    const [bulkBranchOpen, setBulkBranchOpen] = useState(false);
    const [bulkBranchId, setBulkBranchId] = useState('');
    // تفعيلُ 24 ساعة: يومٌ مجانيٌّ يُسجَّلُ ديناً يُخصَمُ من التجديدِ المدفوعِ القادم.
    const [activate24Open, setActivate24Open] = useState(false);
    const [activate24Loading, setActivate24Loading] = useState(false);
    const [detailMode, setDetailMode] = useState<'view' | 'edit'>('view');
    const [speedPlanId, setSpeedPlanId] = useState<number | ''>('');
    const [generatedPassword, setGeneratedPassword] = useState<string | null>(null);

    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [submitting, setSubmitting] = useState(false);

    const navigate = useNavigate();
    const { hasPermission, isAdmin } = useAuth();
    const canVerify = hasPermission('clients.verify');
    const canSeeDuplicates = hasPermission('clients.duplicates');
    const canLink = hasPermission('clients.password.reset');
    const canUndoRenewals = hasPermission('clients.renew.undo');
    const canRenew = hasPermission('clients.renew');
    // بابُ السقفِ للمديرِ وحدَهُ لا لكلِ من حُمِّلَ الصلاحيةَ، كما في الخادمِ: زرٌّ يظهرُ
    // لموظفٍ ثم يردُّهُ الطلبُ 403َ أصدقُ أن يُخبَّأَ منه.
    const canChangeSpeed = isAdmin;

    useEffect(() => {
        // التحديدُ لا يعبر الصفحةَ ولا ترشيحاً: صفٌّ اختفى من العين لا يُنقل بيدٍ ثانية.
        setSelectedIds([]);
        fetchClients();
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [page, rowsPerPage, settledSearch, branchFilter, statusFilter, verificationFilter,
        connectionFilter, subscriptionFilter, planFilter,
        activatedFrom, activatedTo, expiresFrom, expiresTo]);

    useEffect(() => {
        fetchPlans();
        fetchBranches();
    }, []);

    const fetchBranches = async () => {
        try {
            // النطاقُ مع القائمة: «بلا مركز» خيارٌ يملكه المالك وحده، فموظّفُ مركزٍ
            // لا يرى بطاقاتٍ لا مركزَ لها أصلاً — وعرضُ الخيارِ له بابٌ إلى رفض.
            const response = await api.get('/branches/scope');
            const data = response.data?.data ?? {};
            const list = Array.isArray(data.options) ? data.options : [];
            setBranches(list);
            setSeeAllBranches(data.unrestricted === true);
            noteRead('الفروع');
        } catch (err) {
            noteUnread('الفروع', err);
            setBranches([]);
        }
    };

    const fetchPlans = async () => {
        try {
            const response = await api.get('/plans');
            const body = response.data;
            const list = Array.isArray(body) ? body : body?.data ?? body?.Data ?? [];
            setPlans(Array.isArray(list) ? list : []);
            noteRead('الباقات');
        } catch (err) {
            noteUnread('الباقات', err);
            setPlans([]);
        }
    };

    const fetchClients = async () => {
        setLoading(true);
        setError('');
        try {
            const response = await api.get('/clients', {
                params: {
                    page: page + 1, pageSize: rowsPerPage, search: settledSearch,
                    branchId: branchFilter || undefined,
                    status: statusFilter || undefined,
                    verification: verificationFilter || undefined,
                    connection: connectionFilter || undefined,
                    subscription: subscriptionFilter || undefined,
                    planId: planFilter ? Number(planFilter) : undefined,
                    activatedFrom: activatedFrom || undefined,
                    activatedTo: activatedTo || undefined,
                    expiresFrom: expiresFrom || undefined,
                    expiresTo: expiresTo || undefined,
                },
            });

            // يدعم success أو Success
            const body = response.data;
            const ok = body?.success === true || body?.Success === true;
            const payload = body?.data ?? body?.Data;

            if (ok && payload) {
                const list = payload.data ?? payload.Data ?? [];
                const totalCount = payload.total ?? payload.Total ?? 0;
                // توحيد حقول الاتصال مهما كان شكل الـ JSON
                const normalized = (Array.isArray(list) ? list : []).map((c: any) => ({
                    ...c,
                    isOnline: c.isOnline === true || c.IsOnline === true,
                    connectionState: c.connectionState ?? c.ConnectionState,
                    onlineIp: c.onlineIp ?? c.OnlineIp ?? null,
                    onlineMac: c.onlineMac ?? c.OnlineMac ?? null,
                    onlineSince: c.onlineSince ?? c.OnlineSince ?? null,
                    paymentStatus: c.paymentStatus ?? c.PaymentStatus ?? 'Pending',
                    createdAt: c.createdAt ?? c.CreatedAt,
                    activeSubscription: c.activeSubscription ?? c.ActiveSubscription
                        ? {
                            ...(c.activeSubscription ?? c.ActiveSubscription),
                            planId: (c.activeSubscription ?? c.ActiveSubscription).planId
                                ?? (c.activeSubscription ?? c.ActiveSubscription).PlanId,
                            planName: (c.activeSubscription ?? c.ActiveSubscription).planName
                                ?? (c.activeSubscription ?? c.ActiveSubscription).PlanName,
                            planSpeed: (c.activeSubscription ?? c.ActiveSubscription).planSpeed
                                ?? (c.activeSubscription ?? c.ActiveSubscription).PlanSpeed,
                            endDate: (c.activeSubscription ?? c.ActiveSubscription).endDate
                                ?? (c.activeSubscription ?? c.ActiveSubscription).EndDate,
                            isActive: (c.activeSubscription ?? c.ActiveSubscription).isActive
                                ?? (c.activeSubscription ?? c.ActiveSubscription).IsActive,
                            daysRemaining: (c.activeSubscription ?? c.ActiveSubscription).daysRemaining
                                ?? (c.activeSubscription ?? c.ActiveSubscription).DaysRemaining,
                            startDate: (c.activeSubscription ?? c.ActiveSubscription).startDate
                                ?? (c.activeSubscription ?? c.ActiveSubscription).StartDate,
                            tempDaysGranted: (c.activeSubscription ?? c.ActiveSubscription).tempDaysGranted
                                ?? (c.activeSubscription ?? c.ActiveSubscription).TempDaysGranted,
                            tempRenewalDays: (c.activeSubscription ?? c.ActiveSubscription).tempRenewalDays
                                ?? (c.activeSubscription ?? c.ActiveSubscription).TempRenewalDays,
                        }
                        : null,
                }));
                setClients(normalized);
                setTotal(totalCount);
            } else {
                setClients([]);
                setTotal(0);
                setError(body?.message || body?.Message || 'فشل تحميل العملاء');
            }
        } catch (err: any) {
            console.error('fetchClients error:', err);
            setClients([]);
            setTotal(0);
            setError(
                err.response?.data?.message ||
                err.response?.data?.Message ||
                err.message ||
                'خطأ في الاتصال بالخادم'
            );
        } finally {
            setLoading(false);
        }
    };

    const handleMenuOpen = (event: React.MouseEvent<HTMLElement>, client: Client) => {
        setAnchorEl(event.currentTarget);
        setSelectedClient(client);
    };

    const handleMenuClose = () => setAnchorEl(null);

    // ========== Edit ==========
    const openClientDetail = async (mode: 'view' | 'edit') => {
        if (!selectedClient) return;
        handleMenuClose();
        setDetailMode(mode);
        setDetailLoading(true);
        setEditDialogOpen(true);
        setError('');
        try {
            const res = await api.get(`/clients/${selectedClient.id}`);
            const body = res.data;
            const d = body?.data ?? body?.Data ?? body;
            setEditFormData({
                id: d.id ?? d.Id,
                username: d.username ?? d.Username ?? '',
                // لا تُقرأُ الكلمةُ ولا تُعادُ إلى الشاشةِ: الحقلُ للكتابةِ وحدَها،
                // فالحالةُ الفارغةُ عندَ كلِّ فتحٍ هي التي تعني «لا تُغيّرْ شيئاً».
                newPassword: '',
                fullName: d.fullName ?? d.FullName ?? '',
                firstName: d.firstName ?? d.FirstName ?? '',
                lastName: d.lastName ?? d.LastName ?? '',
                displayName: d.displayName ?? d.DisplayName ?? '',
                title: d.title ?? d.Title ?? '',
                phone: d.phone ?? d.Phone ?? '',
                secondaryPhone: d.secondaryPhone ?? d.SecondaryPhone ?? '',
                email: d.email ?? d.Email ?? '',
                nationalId: d.nationalId ?? d.NationalId ?? '',
                status: d.status ?? d.Status ?? '',
                address: d.address ?? d.Address ?? '',
                city: d.city ?? d.City ?? '',
                area: d.area ?? d.Area ?? '',
                street: d.street ?? d.Street ?? '',
                apartment: d.apartment ?? d.Apartment ?? '',
                fatherName: d.fatherName ?? d.FatherName ?? '',
                motherName: d.motherName ?? d.MotherName ?? '',
                gender: d.gender ?? d.Gender ?? '',
                birthDate: (d.birthDate ?? d.BirthDate ?? '').toString().slice(0, 10),
                birthPlace: d.birthPlace ?? d.BirthPlace ?? '',
                contractNumber: d.contractNumber ?? d.ContractNumber ?? '',
                notes: d.notes ?? d.Notes ?? '',
                paymentStatus: d.paymentStatus ?? d.PaymentStatus ?? 'Pending',
                macAddress: d.macAddress ?? d.MacAddress ?? '',
                ipAddress: d.ipAddress ?? d.IpAddress ?? '',
                idFrontImage: d.idFrontImage ?? d.IdFrontImage ?? '',
                idBackImage: d.idBackImage ?? d.IdBackImage ?? '',
                contractFrontImage: d.contractFrontImage ?? d.ContractFrontImage ?? '',
                contractBackImage: d.contractBackImage ?? d.ContractBackImage ?? '',
                branchId: d.branchId ?? d.BranchId ?? '',
                receiveType: d.receiveType ?? d.ReceiveType ?? '',
                dishIp: d.dishIp ?? d.DishIp ?? '',
                distributionPointId: d.distributionPointId ?? d.DistributionPointId ?? '',
                boxNumber: d.boxNumber ?? d.BoxNumber ?? '',
                branchName: d.branchName ?? d.BranchName ?? '',
                isOnline: d.isOnline ?? d.IsOnline ?? false,
                onlineIp: d.onlineIp ?? d.OnlineIp ?? '',
                activeSubscription: d.activeSubscription ?? d.ActiveSubscription ?? null,
                hasFreeSubscription: d.hasFreeSubscription ?? d.HasFreeSubscription ?? false,
                freeSpeed: d.freeSpeed ?? d.FreeSpeed ?? '',
                createdAt: d.createdAt ?? d.CreatedAt ?? '',
                verificationStatus: d.verificationStatus ?? d.VerificationStatus ?? '',
                verifiedAt: (d.verifiedAt ?? d.VerifiedAt ?? '').toString(),
                verifiedByName: d.verifiedByName ?? d.VerifiedByName ?? '',
                verificationNote: d.verificationNote ?? d.VerificationNote ?? '',
                mergedIntoId: d.mergedIntoId ?? d.MergedIntoId ?? null,
                mergedIntoName: d.mergedIntoName ?? d.MergedIntoName ?? '',
            });
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل تحميل بيانات العميل');
        } finally {
            setDetailLoading(false);
        }
    };

    // تواريخُ الاشتراكِ من بطاقةِ القائمةِ لحظةَ فتحِ الحوار؛ وكلُّ تعديلٍ يحدّثُ
    // القائمةَ فوراً، فلا تُقرأ تواريخُ جلسةٍ مرَّ عليها التجديدُ.
    const openDatesDialog = () => {
        if (!selectedClient) return;
        const sub = selectedClient.activeSubscription;
        setSubDates({
            startDate: (sub?.startDate ?? '').toString().slice(0, 10),
            endDate: (sub?.endDate ?? '').toString().slice(0, 10),
        });
        setDatesDialogOpen(true);
        handleMenuClose();
    };

    const handleSaveSubDates = async () => {
        const id = selectedClient?.id ?? editFormData?.id;
        if (!id) return;
        if (!subDates.startDate || !subDates.endDate) {
            setError('أدخل تاريخ البداية والنهاية');
            return;
        }
        setSavingDates(true);
        setError('');
        try {
            const response = await api.put(`/clients/${id}/subscription-dates`, {
                startDate: subDates.startDate,
                endDate: subDates.endDate,
            });
            const body = response.data?.data ?? response.data?.Data ?? response.data;
            // «فُصلت» قولٌ قابل للتكذيب: إن بقيت حلقةٌ في radacct مفتوحةً فالبطاقةُ
            // معلّقةٌ والخطُّ ما زال حيّاً، فلا تُخبَرُ الشاشةُ بالنجاحِ المجرّد.
            // والجلسةُ الحيّةُ على الراوترِ لا تُدرَكُ من «sessionKicked» وحدَها:
            // false تجمعُ «لا جلسةَ» و«بقيتْ» و«لم نُجِبْ»، فلا بديلَ عن جملةِ الخادمِ.
            setSuccess(body?.message
                || ((!body?.isActive
                    ? (body?.sessionKicked
                        ? 'تم تحديث التواريخ وتعليق الاشتراك وفصل الجلسة'
                        : 'تم تحديث التواريخ وتعليق الاشتراك؛ لا جلسة حيّة لفصلها')
                    : 'تم تحديث تواريخ الاشتراك')
                    // تاريخُ اللوحةِ لا يعني شيئاً للشارعِ: إن لم يُكتَبْ سطرُ Expirationِ
                    // فالبطاقةُ باقِيَةٌ على حِزامِها القديمِ رغمَ السطرِ الأخضرِ هنا.
                    + (body?.radiusDateApplied === false
                        ? ' — لكن سطرَ التاريخِ في RADIUS لم يُكتَبْ، فأعِدِ المحاولةَ أو افصلْهُ من البطاقةِ'
                        : '')));
            setTimeout(() => setSuccess(''), 3000);
            setDatesDialogOpen(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || err.response?.data?.Message || 'فشل تحديث التواريخ');
        } finally {
            setSavingDates(false);
        }
    };

    const handleEditClick = () => openClientDetail('edit');
    const handleViewClick = () => openClientDetail('view');

    // ========== تفعيل 24 ساعة ==========
    const openActivate24 = () => {
        setActivate24Open(true);
        handleMenuClose();
    };

    const handleActivate24Confirm = async () => {
        if (!selectedClient) return;
        setActivate24Loading(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/activate-24h`);
            const d = res.data?.data ?? res.data?.Data ?? res.data;
            setSuccess(d?.message || 'فُعِّلَ العميلُ 24 ساعة');
            setTimeout(() => setSuccess(''), 6000);
            setActivate24Open(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || err.response?.data?.Message || 'فشل تفعيل 24 ساعة');
        } finally {
            setActivate24Loading(false);
        }
    };

    // ========== إسناد مركز لمجموعة مختارة ==========
    const toggleSelect = (id: number) =>
        setSelectedIds((prev) => prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]);

    const allOnPageSelected = clients.length > 0 && clients.every((c) => selectedIds.includes(c.id));

    const toggleSelectAllOnPage = () =>
        setSelectedIds((prev) => allOnPageSelected
            ? prev.filter((id) => !clients.some((c) => c.id === id))
            : Array.from(new Set([...prev, ...clients.map((c) => c.id)])));

    const openBulkBranch = () => {
        setBulkBranchId('');
        setBulkBranchOpen(true);
    };

    const handleBulkBranchConfirm = async () => {
        if (selectedIds.length === 0) {
            setError('حدّد عميلاً واحداً على الأقل');
            return;
        }
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post('/clients/bulk-branch', {
                clientIds: selectedIds,
                branchId: bulkBranchId ? Number(bulkBranchId) : 0,
            });
            const body = res.data;
            setSuccess(body?.message || body?.Message || 'أُسند المركز للمجموعة المختارة');
            setTimeout(() => setSuccess(''), 5000);
            setBulkBranchOpen(false);
            setSelectedIds([]);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || err.response?.data?.Message || 'فشل إسناد المركز');
        } finally {
            setSubmitting(false);
        }
    };



    const handleSaveEdit = async () => {
        if (!selectedClient && !editFormData?.id) return;
        const id = selectedClient?.id ?? editFormData.id;
        const newPass = String(editFormData.newPassword ?? '').trim();
        const newUsername = String(editFormData.username ?? '').trim();
        if (!newUsername) {
            setError('اسم المستخدم مطلوب');
            return;
        }
        // الحدُّ يُقالُ هنا لا بعدَ أن يضيعَ نصفُ العملِ في طلبٍ مرفوض.
        if (newPass && (newPass.length < 4 || newPass.length > 64)) {
            setError('كلمة المرور يجب أن تكون بين 4 و64 محرفاً');
            return;
        }
        setSubmitting(true);
        setError('');
        let dataSaved = false;
        try {
            const payload = {
                username: newUsername,
                fullName: editFormData.fullName,
                firstName: editFormData.firstName,
                lastName: editFormData.lastName,
                displayName: editFormData.displayName,
                title: editFormData.title,
                phone: editFormData.phone,
                secondaryPhone: editFormData.secondaryPhone,
                email: editFormData.email,
                address: editFormData.address,
                city: editFormData.city,
                area: editFormData.area,
                street: editFormData.street,
                apartment: editFormData.apartment,
                fatherName: editFormData.fatherName,
                motherName: editFormData.motherName,
                gender: editFormData.gender,
                birthDate: editFormData.birthDate || null,
                clearBirthDate: !editFormData.birthDate,
                birthPlace: editFormData.birthPlace,
                contractNumber: editFormData.contractNumber,
                notes: editFormData.notes,
                paymentStatus: editFormData.paymentStatus,
                nationalId: editFormData.nationalId,
                macAddress: editFormData.macAddress || '',
                ipAddress: editFormData.ipAddress || '',
                idFrontImage: editFormData.idFrontImage || '',
                idBackImage: editFormData.idBackImage || '',
                contractFrontImage: editFormData.contractFrontImage || '',
                contractBackImage: editFormData.contractBackImage || '',
                // 0 = فصل العميل عن فرعه (null تُقرأ «لم يُرسَل الحقل» في الـ DTO)
                branchId: editFormData.branchId ? Number(editFormData.branchId) : 0,
                // نقطةُ الاستقبال تُرسَل كاملةً: 0 و"" يعنيان «لا شيء بهذا النوع»،
                // فلا يبقى عنوانُ صحنٍ على بطاقةٍ صارت علبةً.
                receiveType: editFormData.receiveType || '',
                dishIp: editFormData.receiveType === 'Dish' ? (editFormData.dishIp || '') : '',
                distributionPointId: editFormData.receiveType === 'Box' ? Number(editFormData.distributionPointId || 0) : 0,
                boxNumber: editFormData.receiveType === 'Box' ? (editFormData.boxNumber || '') : '',
            };
            const saved = await api.put(`/clients/${id}`, payload);
            dataSaved = true;
            // الكلمةُ تُرسَلُ بعدَ البياناتِ وبمنفذِها الخاصِّ لا داخلَ نفسِ الطلبِ: ذلكَ
            // المسارُ هو الذي يكتبُ radcheck ويبلّغُ إن لم يُكتَبْ، فخلطُها ببطاقةِ العميلِ
            // يُضيّعُ الخبرَ الأهمَّ — «البوابةُ تعرفُ كلمةً والإنترنتُ لا يعرفُها».
            let note = saved?.data?.message || 'تم تحديث بيانات العميل بنجاح';
            if (newPass) {
                const pr = await api.put(`/clients/${id}/password`, { password: newPass });
                note = `${note} — ${pr.data?.message || 'تم ضبط كلمة المرور'}`;
            }
            setSuccess(note);
            setTimeout(() => setSuccess(''), 5000);
            setEditDialogOpen(false);
            setPwVisible(false);
            fetchClients();
        } catch (err: any) {
            const raw = err.response?.data?.message || err.response?.data?.Message || 'حدث خطأ أثناء التحديث';
            setError(dataSaved ? `حُفِظَت البياناتُ لكنَّ كلمةَ المرورِ لم تُضبَطْ: ${raw}` : raw);
            if (dataSaved) fetchClients();
        } finally {
            setSubmitting(false);
        }
    };

    const setEditField = (key: string, value: any) =>
        setEditFormData((prev: any) => ({ ...prev, [key]: value }));

    // ========== Suspend ==========
    const handleSuspendClick = () => {
        setSuspendDialogOpen(true);
        handleMenuClose();
    };

    const handleSuspendConfirm = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/suspend`);
            const d = res.data?.data ?? {};
            setSuspendDialogOpen(false);
            fetchClients();
            // الكتابةُ بعدَ fetchClients لأنَّ أوَّلَ سطرٍ فيهِ يمسحُ الخطأَ:
            // «أُوقفَ» أخضرُ وبطاقةٌ تَقبلُ الدخولَ أو جلسةٌ لم تُغلَقْ هو الصمتُ نفسُهُ.
            if (d.radiusDisabled === false || d.radacctClosed === false) {
                setError(d.message || 'لم تُغلَقْ بطاقةُ RADIUS بالكامل — أعِدِ الإيقافَ من هنا.');
            } else {
                setSuccess(d.message || 'تم إيقاف العميل وتعطيله في RADIUS بنجاح');
                setTimeout(() => setSuccess(''), 5000);
            }
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل إيقاف العميل');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Activate ==========
    const handleActivateClick = () => {
        setActivateDialogOpen(true);
        handleMenuClose();
    };

    const handleActivateConfirm = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/activate`);
            const d = res.data?.data ?? {};
            setActivateDialogOpen(false);
            fetchClients();
            // أخضرُ يقولُ «مفعّلٌ» وبطاقةٌ ترفضُ الدخولَ هو الصمتُ نفسُهُ الذي
            // كانَ يتركُ المشتركُ في الشارعِ، فالنقصُ يُعلَنُ حمراً. والكتابةُ بعدَ
            // fetchClients لأنَّ أوَّلَ سطرٍ فيهِ يمسحُ الخطأَ.
            if (d.radiusEnabled === false) {
                setError(d.message || 'لم تُمحَ بطاقةُ RADIUS — أعِدِ التفعيلَ من هنا.');
            } else {
                setSuccess(d.message || 'تم تفعيل العميل في النظام وRADIUS بنجاح');
                setTimeout(() => setSuccess(''), 5000);
            }
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل تفعيل العميل');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Renew ==========
    // من سمّى الصندوقَ فقد سمّى الجيب: الشاشةُ تُرسلُ عملةَ الصندوقِ نفسه فتختفي
    // إمكانيةُ أن يقبضَ موظفٌ ليرةً في جيبٍ دولارٍ ويُرَفَضَ الحفظُ بعد الضغط.
    const renewSelectedBox = cashBoxes.find((b) => String(b.id) === String(renewPay.cashBoxId));
    const renewSettleCur = renewSelectedBox ? boxCurrency(renewSelectedBox) : renewPay.settlementCurrency;
    const renewPlan = plans.find((p) => String(p.id) === String(renewPlanId));
    const { rate: renewSettleRate } = useLatestRate(renewSettleCur);
    // تجديدٌ بسعرٍ من المتصفّحِ ≠ تجديدٌ بسعرِ الدفترِ: المستطيلُ يقبلُ الكتابةَ بيدٍ
    // تسمّي رمزَها، وغيرُها يُرسَلُ بلا سعرٍ ليُحاسَبَ على الدفترِ.
    const maySetRate = useRateAuthority();
    // أيامُ «24 ساعة» المعلَّقةُ على العميل: تُقصَرُ بها الدورةُ المدفوعةُ القادمة.
    const tempDaysPending = selectedClient?.activeSubscription?.tempDaysGranted ?? 0;
    const renewPlanDays = renewPlan?.durationDays || 30;
    const renewDaysAfterDebt = Math.max(1, renewPlanDays - tempDaysPending);

    const handleRenewClick = () => {
        const currentPlanId = selectedClient?.activeSubscription?.planId;
        setRenewPlanId(currentPlanId && currentPlanId > 0 ? currentPlanId : '');
        setRenewPay({ cashBoxId: '', settlementCurrency: 'SYP', settlementRate: '' });
        setRenewDialogOpen(true);
        handleMenuClose();
    };

    const handleRenewConfirm = async () => {
        if (!selectedClient) return;
        if (!renewPlanId) {
            setError('يجب اختيار باقة للتجديد');
            return;
        }
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/renew`, {
                planId: Number(renewPlanId),
                cashBoxId: renewPay.cashBoxId ? Number(renewPay.cashBoxId) : null,
                settlementCurrency: renewSettleCur || null,
                settlementRate: Number(renewPay.settlementRate) || null,
            });
            const d = res.data?.data ?? {};
            const paid = Number(d.amount || 0) > 0;
            const cardFixed = d.radiusDateApplied !== false && d.radiusEnabled !== false;
            setSuccess(
                (paid
                    ? `تم تجديد الاشتراك وقُبِض ${settleNote({
                        amount: d.amount,
                        settlementCurrency: d.settlementCurrency,
                        settlementRate: d.settlementRate,
                        settlementAmount: d.settlementAmount,
                    })} في ${d.cashBox || 'صندوق القبض'}`
                    : 'تم تجديد الاشتراك (باقةٌ بلا ثمن)')
                    + (cardFixed
                        ? ''
                        : ' — لكن بطاقةَ RADIUS لم تُحدَّثْ بالكامل، فأعِدِ التفعيلَ من هنا قبلَ أن يعودَ المشتركُ إلى البيتِ'),
            );
            setRenewJustDone(canUndoRenewals);
            // خمسةُ آلافِ جزءٍ من الثانيةِ لا تكفي يدَ من أخطأَ الباقةَ ليقرأَ ويقرّرَ الرجوعَ
            setTimeout(() => { setSuccess(''); setRenewJustDone(false); }, 15000);
            setRenewDialogOpen(false);
            setRenewPlanId('');
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || err.response?.data?.Message || 'فشل تجديد الاشتراك');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Speed ==========
    const handleSpeedClick = () => {
        // المفتتحُ على باقةِ البطاقةِ نفسها: لا يُتركُ المُشغِّلُ يخمّنُ أيَّ سقفٍ سيبدلُ.
        setSpeedPlanId(selectedClient?.activeSubscription?.planId ?? '');
        setSpeedDialogOpen(true);
        handleMenuClose();
    };

    const handleSpeedConfirm = async () => {
        if (!selectedClient || !speedPlanId) return;
        setSubmitting(true);
        setError('');
        try {
            const response = await api.put(`/clients/${selectedClient.id}/speed`, {
                planId: speedPlanId,
            });
            const d = response.data?.data ?? response.data?.Data ?? response.data;
            // السطرُ في radcheck جديدٌ والجلسةُ قد تكونُ قديمةً: «sessionKicked=false»
            // ليستْ «لا جلسةَ»، فلا تُختَرَعْ الجملةُ في المتصفحِ حينَ يقولُ الخادمُ الحقيقةَ.
            setSuccess(d?.message
                ?? (d?.sessionKicked
                    ? 'تم حفظ السرعة وفصل الجلسة لتُطبّق عند إعادة الاتصال'
                    : 'تم حفظ السرعة؛ لم تُفصلْ جلسةٌ حيّةٌ، فتبقى السرعةُ القديمةُ حتى يُعادَ الاتصالَ'));
            setTimeout(() => setSuccess(''), 3000);
            setSpeedDialogOpen(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل تحديث السرعة');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Reset Password ==========
    const handleResetPasswordClick = () => {
        setGeneratedPassword(null);
        setResetPasswordDialogOpen(true);
        handleMenuClose();
    };

    
    const handleViewPassword = async () => {
        if (!selectedClient) return;
        handleMenuClose();
        setError('');
        try {
            const res = await api.get(`/clients/${selectedClient.id}/password`);
            const body = res.data;
            const payload = body?.data ?? body?.Data ?? body;
            const pass = payload?.password ?? payload?.Password;
            if (pass) {
                setGeneratedPassword(String(pass));
                setResetPasswordDialogOpen(true);
                setSuccess(`كلمة مرور العميل: ${selectedClient.username}`);
            } else {
                setError('لم يتم العثور على كلمة المرور في RADIUS');
            }
        } catch (err: any) {
            setError(err.response?.data?.message || err.response?.data?.Message || 'فشل جلب كلمة المرور');
        }
    };

const handleResetPasswordConfirm = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/reset-password`);
            const data = res.data?.data || res.data;
            setGeneratedPassword(data.password);
            // رسالة الخادم تقول أكثر من «تم»: هل فُكّ قفلٌ كان مغلقاً، وهل وصلت
            // الكلمة إلى RADIUS — ومن يظنّ أن الكلمة تعني الإنترنت لا يُقال له «تم» فقط.
            setSuccess(res.data?.message || 'تم إعادة تعيين كلمة المرور بنجاح');
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل إعادة تعيين كلمة المرور');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== رابط التفعيل: كلمةٌ يضعها الزبون بنفسه لا كلمةٌ تمرّ على الموزّع ==========
    const openLinkDialog = () => {
        setLinkForm({ hours: 72, notes: '' });
        setLinkResult(null);
        setLinkDialogOpen(true);
        handleMenuClose();
    };

    const handleCreateLink = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/activation-link`, linkForm);
            const d = res.data?.data ?? {};
            setLinkResult({ ...d, url: `${window.location.origin}${d.path}` });
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل إصدار رابط التفعيل');
        } finally {
            setSubmitting(false);
        }
    };

    const copyLink = async () => {
        const url = linkResult?.url;
        if (!url) return;
        try {
            await navigator.clipboard.writeText(url);
            setSuccess('نُسخ الرابط — أرسله لصاحب الحساب');
        } catch {
            setError('تعذّر النسخ التلقائي، انسخ الرابط من المربّع يدوياً');
        }
    };

    // ========== توثيق الهوية: قرارٌ منسوب لا خانة زينة ==========
    const openVerifyDialog = () => {
        if (!selectedClient) return;
        setVerifyForm({
            status: (selectedClient.verificationStatus || 'verified').toLowerCase(),
            note: selectedClient.verificationNote || '',
        });
        setVerifyDialogOpen(true);
        handleMenuClose();
    };

    const handleVerifySave = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            const res = await api.post(`/clients/${selectedClient.id}/verification`, verifyForm);
            const d = res.data?.data ?? res.data;
            setSelectedClient((c: Client | null) => (c ? {
                ...c,
                verificationStatus: d?.verificationStatus,
                verificationNote: d?.verificationNote,
                verifiedAt: d?.verifiedAt ?? c.verifiedAt,
            } : c));
            setSuccess(res.data?.message || 'سُجِّل قرار التوثيق');
            setVerifyDialogOpen(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل حفظ قرار التوثيق');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Delete (soft) ==========
    const handleDeleteClick = () => {
        setDeleteDialogOpen(true);
        handleMenuClose();
    };

    const handleDeleteConfirm = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            await api.delete(`/clients/${selectedClient.id}`);
            setSuccess('تم حذف العميل بنجاح');
            setTimeout(() => setSuccess(''), 3000);
            setDeleteDialogOpen(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الحذف');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Permanent Delete ==========
    const handlePermanentDeleteClick = () => {
        setPermanentDeleteDialogOpen(true);
        handleMenuClose();
    };

    const handlePermanentDeleteConfirm = async () => {
        if (!selectedClient) return;
        setSubmitting(true);
        setError('');
        try {
            await api.delete(`/clients/${selectedClient.id}/permanent`);
            setSuccess('تم حذف العميل نهائياً من النظام وRADIUS');
            setTimeout(() => setSuccess(''), 3000);
            setPermanentDeleteDialogOpen(false);
            fetchClients();
        } catch (err: any) {
            setError(err.response?.data?.message || 'فشل الحذف النهائي');
        } finally {
            setSubmitting(false);
        }
    };

    // ========== Helpers ==========
    const formatDate = (dateString?: string) => {
        if (!dateString) return '-';
        return new Date(dateString).toLocaleDateString('ar-EG');
    };

    const getDaysRemaining = (endDate?: string) => {
        if (!endDate) return null;
        const diff = new Date(endDate).getTime() - Date.now();
        return Math.ceil(diff / (1000 * 60 * 60 * 24));
    };

    const getStatusChip = (status: string) => {
        switch (status) {
            case 'Active':
                return <Chip label="نشط" color="success" size="small" />;
            case 'Suspended':
                return <Chip label="موقوف" color="warning" size="small" />;
            case 'Expired':
                return <Chip label="منتهي" color="error" size="small" />;
            default:
                return <Chip label={status} size="small" />;
        }
    };

    const getVerifyChip = (client: Client) => {
        const s = (client.verificationStatus || 'Unverified').toLowerCase();
        if (s === 'verified') {
            return (
                <Chip size="small" color="success" variant="outlined" label="موثّق"
                    icon={<VerifyIcon />}
                    title={`${client.verifiedByName ? 'بواسطة ' + client.verifiedByName : ''}${client.verifiedAt ? ' — ' + formatDate(client.verifiedAt) : ''}`} />
            );
        }
        if (s === 'rejected') {
            return <Chip size="small" color="error" variant="outlined" label="مرفوض" title={client.verificationNote || ''} />;
        }
        return <Chip size="small" variant="outlined" label="لم يُوثَّق" />;
    };

    return (
        <Box>
            {/* Header */}
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={3}>
                <Box>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>العملاء</Typography>
                    <Typography variant="body2" color="text.secondary">
                        دفاتر المشتركين وحالة جلساتهم، ضمن المركز الذي يسمح به نطاقك.
                    </Typography>
                </Box>
                <Box>
                    <Button
                        variant="outlined"
                        startIcon={<RefreshIcon />}
                        onClick={fetchClients}
                        sx={{ mr: 1 }}
                    >
                        تحديث
                    </Button>
                    <Button
                        variant="contained"
                        startIcon={<AddIcon />}
                        onClick={() => navigate('/clients/new')}
                    >
                        عميل جديد
                    </Button>
                </Box>
            </Box>

            {success && (
                <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}
                    action={renewJustDone ? (
                        <Button size="small" color="inherit" startIcon={<UndoRenewIcon />}
                            onClick={() => setUndoRenewalsOpen(true)}>
                            تراجعٌ عن تجديدٍ
                        </Button>
                    ) : undefined}>
                    {success}
                </Alert>
            )}
            {error && (
                <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                    {error}
                </Alert>
            )}

            {/* Search */}
            <Paper sx={{ p: 2, mb: 2 }}>
                <TextField
                    fullWidth
                    variant="outlined"
                    placeholder="بحث باسم المستخدم، الاسم، الهاتف، أو الرقم الوطني..."
                    value={search}
                    onChange={(e) => {
                        setSearch(e.target.value);
                        setPage(0);
                    }}
                    InputProps={{
                        startAdornment: (
                            <InputAdornment position="start">
                                <SearchIcon />
                            </InputAdornment>
                        ),
                    }}
                />
                <Box display="flex" alignItems="center" gap={1} mt={1.5} flexWrap="wrap">
                    <Typography variant="body2" color="text.secondary">الفرع:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={branchFilter}
                        onChange={(e) => { setBranchFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => (v === '' ? 'كل الفروع'
                            : v === '0' ? 'بلا مركز'
                            : (branches.find((b) => String(b.id) === String(v))?.name ?? 'كل الفروع')) as string}
                        sx={{ minWidth: 200 }}
                    >
                        <MenuItem value="">كل الفروع</MenuItem>
                        {branches.map((b) => (
                            <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>
                        ))}
                        {seeAllBranches && (
                            <MenuItem value="0">بلا مركز (لم يُسند بعد)</MenuItem>
                        )}
                    </Select>

                    <Typography variant="body2" color="text.secondary">الحالة:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={statusFilter}
                        onChange={(e) => { setStatusFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => ({
                            Active: 'نشط', Suspended: 'موقوف', Expired: 'منتهي', Merged: 'مدموج (شاهد)',
                        }[v as string] ?? 'كل الحالات') as string}
                        sx={{ minWidth: 150 }}
                    >
                        <MenuItem value="">كل الحالات</MenuItem>
                        <MenuItem value="Active">نشط</MenuItem>
                        <MenuItem value="Suspended">موقوف</MenuItem>
                        <MenuItem value="Expired">منتهي</MenuItem>
                        <MenuItem value="Merged">مدموج (شاهد)</MenuItem>
                    </Select>

                    <Typography variant="body2" color="text.secondary">التوثيق:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={verificationFilter}
                        onChange={(e) => { setVerificationFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => ({
                            verified: 'موثّق', rejected: 'مرفوض', unverified: 'لم يُوثَّق',
                        }[v as string] ?? 'الكل') as string}
                        sx={{ minWidth: 140 }}
                    >
                        <MenuItem value="">الكل</MenuItem>
                        <MenuItem value="verified">موثّق</MenuItem>
                        <MenuItem value="rejected">مرفوض</MenuItem>
                        <MenuItem value="unverified">لم يُوثَّق</MenuItem>
                    </Select>

                    <Typography variant="body2" color="text.secondary">الاتصال:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={connectionFilter}
                        onChange={(e) => { setConnectionFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => ({
                            online: 'متصلون الآن', offline: 'غير متصلين', unread: 'لم تُقرأ حالتهم',
                        }[v as string] ?? 'الكل') as string}
                        sx={{ minWidth: 150 }}
                        title="يُقرأُ من الراوترِ ولوحةِ راديوسَ لحظةَ الطلبِ، لا من عمودٍ في البطاقةِ"
                    >
                        <MenuItem value="">الكل</MenuItem>
                        <MenuItem value="online">متصلون الآن</MenuItem>
                        <MenuItem value="offline">غير متصلين</MenuItem>
                        <MenuItem value="unread">لم تُقرأ حالتهم</MenuItem>
                    </Select>

                    <Typography variant="body2" color="text.secondary">الاشتراك:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={subscriptionFilter}
                        onChange={(e) => { setSubscriptionFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => ({
                            active: 'سارٍ', expired: 'منتهٍ أو موقوف', none: 'بلا اشتراك',
                        }[v as string] ?? 'الكل') as string}
                        sx={{ minWidth: 150 }}
                        title="سارٍ: بطاقةٌ نشطةٌ لم يحنْ قطعُها. منتهٍ أو موقوف: له بطاقةٌ ولا ساريةَ له"
                    >
                        <MenuItem value="">الكل</MenuItem>
                        <MenuItem value="active">سارٍ</MenuItem>
                        <MenuItem value="expired">منتهٍ أو موقوف</MenuItem>
                        <MenuItem value="none">بلا اشتراك</MenuItem>
                    </Select>

                    <Typography variant="body2" color="text.secondary">الباقة:</Typography>
                    <Select
                        size="small"
                        displayEmpty
                        value={planFilter}
                        onChange={(e) => { setPlanFilter(e.target.value); setPage(0); }}
                        renderValue={(v) => (v === '' ? 'كل الباقات'
                            : (plans.find((p) => String(p.id) === String(v))?.name ?? 'كل الباقات')) as string}
                        sx={{ minWidth: 160 }}
                        title="باقةُ الاشتراكِ الجاريِ لا كلُّ من مرَّ على الباقةِ: من غادرَها لا يُعدُّ ضمنَ أهلِها"
                    >
                        <MenuItem value="">كل الباقات</MenuItem>
                        {plans.map((p) => (
                            <MenuItem key={p.id} value={String(p.id)}>{p.name}</MenuItem>
                        ))}
                    </Select>

                    <Divider orientation="vertical" flexItem sx={{ mx: 0.5 }} />
                    <TextField
                        size="small" type="date" label="تفعيل من" InputLabelProps={{ shrink: true }}
                        value={activatedFrom}
                        onChange={(e) => { setActivatedFrom(e.target.value); setPage(0); }}
                        sx={{ width: 150 }}
                    />
                    <TextField
                        size="small" type="date" label="تفعيل إلى" InputLabelProps={{ shrink: true }}
                        value={activatedTo}
                        onChange={(e) => { setActivatedTo(e.target.value); setPage(0); }}
                        sx={{ width: 150 }}
                    />
                    <TextField
                        size="small" type="date" label="انتهاء من" InputLabelProps={{ shrink: true }}
                        value={expiresFrom}
                        onChange={(e) => { setExpiresFrom(e.target.value); setPage(0); }}
                        sx={{ width: 150 }}
                    />
                    <TextField
                        size="small" type="date" label="انتهاء إلى" InputLabelProps={{ shrink: true }}
                        value={expiresTo}
                        onChange={(e) => { setExpiresTo(e.target.value); setPage(0); }}
                        sx={{ width: 150 }}
                    />
                    {(activatedFrom || activatedTo || expiresFrom || expiresTo) && (
                        <Button size="small" onClick={() => {
                            setActivatedFrom(''); setActivatedTo('');
                            setExpiresFrom(''); setExpiresTo(''); setPage(0);
                        }}>
                            مسح تواريخ البحث
                        </Button>
                    )}

                    {canSeeDuplicates && (
                        <Button size="small" variant="outlined" startIcon={<VerifyIcon />}
                            onClick={() => navigate('/clients/duplicates')}>
                            المكرّرون والدمج
                        </Button>
                    )}
                </Box>
            </Paper>

            {/* شريطُ التحديدِ الجماعي: للمالكِ وحدَهُ — النقلُ بين المراكزِ قرارُه */}
            {seeAllBranches && (
                <Paper sx={{ p: 1, mb: 1, display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
                    <Typography variant="body2" color="text.secondary">
                        {selectedIds.length > 0
                            ? `محدَّد: ${selectedIds.length} عميل`
                            : 'حدّد عملاء من الجدول لإسناد مركزٍ لهم دفعةً واحدة'}
                    </Typography>
                    {selectedIds.length > 0 && (
                        <>
                            <Button size="small" variant="contained" startIcon={<MoveIcon />} onClick={openBulkBranch}>
                                إسناد مركز للمحدَّد
                            </Button>
                            <Button size="small" onClick={() => setSelectedIds([])}>إلغاء التحديد</Button>
                        </>
                    )}
                </Paper>
            )}

            {/* Table */}
            <TableContainer component={Paper}>
                <Table size="small">
                    <TableHead>
                        <TableRow>
                            {seeAllBranches && (
                                <TableCell padding="checkbox">
                                    <Checkbox
                                        size="small"
                                        checked={allOnPageSelected}
                                        indeterminate={selectedIds.length > 0 && !allOnPageSelected}
                                        onChange={toggleSelectAllOnPage}
                                        inputProps={{ 'aria-label': 'تحديد كل عملاء الصفحة' }}
                                    />
                                </TableCell>
                            )}
                            <TableCell>اسم المستخدم</TableCell>
                            <TableCell>الاسم الكامل</TableCell>
                            <TableCell>الحالة</TableCell>
                            <TableCell>توثيق الهوية</TableCell>
                            <TableCell>اسم الباقة</TableCell>
                            <TableCell>تاريخ انتهاء الباقة</TableCell>
                            <TableCell>تاريخ الإنشاء</TableCell>
                            <TableCell>البيانات المستهلكة</TableCell>
                            <TableCell>حالة الدفع</TableCell>
                            <TableCell align="center">الإجراءات</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {loading ? (
                            <TableRow>
                                <TableCell colSpan={seeAllBranches ? 11 : 10} align="center">
                                    <CircularProgress size={32} />
                                </TableCell>
                            </TableRow>
                        ) : clients.length === 0 ? (
                            <TableRow>
                                <TableCell colSpan={seeAllBranches ? 11 : 10} align="center">
                                    لا يوجد عملاء
                                </TableCell>
                            </TableRow>
                        ) : (
                                    clients.map((client) => {
                                        const days = getDaysRemaining(
                                            client.activeSubscription?.endDate
                                        );
                                        const payStatus = client.paymentStatus || 'Pending';
                                        const payLabel =
                                            payStatus === 'Paid' ? 'مدفوع' :
                                            payStatus === 'Overdue' ? 'متأخر' : 'قيد الانتظار';
                                        const payColor =
                                            payStatus === 'Paid' ? 'success' :
                                            payStatus === 'Overdue' ? 'error' : 'warning';
                                        return (
                                            <TableRow key={client.id} hover
                                                selected={seeAllBranches && selectedIds.includes(client.id)}>
                                                {seeAllBranches && (
                                                    <TableCell padding="checkbox">
                                                        <Checkbox
                                                            size="small"
                                                            checked={selectedIds.includes(client.id)}
                                                            onChange={() => toggleSelect(client.id)}
                                                            inputProps={{ 'aria-label': `تحديد ${client.username}` }}
                                                        />
                                                    </TableCell>
                                                )}
                                                <TableCell>
                                                    <Typography variant="body2" fontWeight={600} dir="ltr">
                                                        {client.username}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>
                                                    <Typography variant="body2">{client.fullName}</Typography>
                                                    {client.branchName ? (
                                                        <Typography variant="caption" color="text.secondary">
                                                            {client.branchName}
                                                        </Typography>
                                                    ) : (
                                                        <Chip size="small" color="warning" variant="outlined" label="بلا مركز"
                                                            title="بطاقةٌ لم تُنسب لأي مركز: لا يراها موظّفو المراكز، وفوترتها تُرحَّل للصندوق المشترك" />
                                                    )}
                                                </TableCell>
                                                <TableCell>
                                                    <Box display="flex" gap={0.5} flexWrap="wrap">
                                                        {getStatusChip(client.status)}
                                                        {client.connectionState === 'online' ? (
                                                            <Chip label="متصل" color="success" size="small" title={client.onlineIp || ''} />
                                                        ) : client.connectionState === 'unread' ? (
                                                            <Chip label="لم تُقرأ حالته" color="default" size="small" variant="outlined"
                                                                title="لا راوترٌ استجابَ ولا سجلُّ راديوسَ قُرِئَ: الجهلُ هنا ليس انقطاعاً، فلا تُغلقَ بطاقةً على هذا" />
                                                        ) : (
                                                            <Chip label="غير متصل" size="small" variant="outlined" />
                                                        )}
                                                    </Box>
                                                </TableCell>
                                                <TableCell>{getVerifyChip(client)}</TableCell>
                                                <TableCell>
                                                    {client.activeSubscription ? (
                                                        <Box>
                                                            <Typography variant="body2">
                                                                {client.activeSubscription.planName}
                                                            </Typography>
                                                            {client.activeSubscription.planSpeed && (
                                                                <Typography variant="caption" color="text.secondary">
                                                                    {client.activeSubscription.planSpeed}
                                                                </Typography>
                                                            )}
                                                        </Box>
                                                    ) : (
                                                        <Typography variant="body2" color="text.secondary">—</Typography>
                                                    )}
                                                </TableCell>
                                                <TableCell>
                                                    {client.activeSubscription?.endDate ? (
                                                        <Box>
                                                            <Typography variant="body2">
                                                                {formatDate(client.activeSubscription.endDate)}
                                                            </Typography>
                                                            {days !== null && days > 0 && (
                                                                <Chip
                                                                    label={`${days} يوم`}
                                                                    size="small"
                                                                    color={days <= 3 ? 'warning' : 'info'}
                                                                    sx={{ mt: 0.5 }}
                                                                />
                                                            )}
                                                            {days !== null && days <= 0 && (
                                                                <Chip label="منتهي" size="small" color="error" sx={{ mt: 0.5 }} />
                                                            )}
                                                        </Box>
                                                    ) : '—'}
                                                </TableCell>
                                                <TableCell>
                                                    {client.createdAt ? formatDate(client.createdAt) : '—'}
                                                </TableCell>
                                                <TableCell>
                                                    <Typography variant="body2" color="text.secondary">
                                                        {client.dataUsed || '—'}
                                                    </Typography>
                                                </TableCell>
                                                <TableCell>
                                                    <Chip label={payLabel} color={payColor as any} size="small" variant="outlined" />
                                                </TableCell>
                                                <TableCell align="center">
                                                    <IconButton
                                                        size="small"
                                                        onClick={(e) => handleMenuOpen(e, client)}
                                                    >
                                                        <MoreVertIcon />
                                                    </IconButton>
                                                </TableCell>
                                            </TableRow>
                                        );
                                    })
                                )}
                    </TableBody>
                </Table>

                <TablePagination
                    rowsPerPageOptions={[5, 10, 25, 50]}
                    component="div"
                    count={total}
                    rowsPerPage={rowsPerPage}
                    page={page}
                    onPageChange={(_, newPage) => setPage(newPage)}
                    onRowsPerPageChange={(e) => {
                        setRowsPerPage(parseInt(e.target.value, 10));
                        setPage(0);
                    }}
                    labelRowsPerPage="عدد الصفوف:"
                    labelDisplayedRows={({ from, to, count }) =>
                        `${from}–${to} من ${count !== -1 ? count : `أكثر من ${to}`}`
                    }
                />
            </TableContainer>

            {/* ========== Menu ========== */}
            <Menu
                anchorEl={anchorEl}
                open={Boolean(anchorEl)}
                onClose={handleMenuClose}
            >
                <MenuItem
                    onClick={() => {
                        const id = selectedClient?.id;
                        handleMenuClose();
                        if (id) navigate(`/clients/${id}/overview`);
                    }}
                >
                    <ListItemIcon>
                        <OverviewIcon fontSize="small" color="secondary" />
                    </ListItemIcon>
                    <ListItemText>نظرة 360</ListItemText>
                </MenuItem>
                <Divider />
                {canVerify && (
                    <MenuItem onClick={openVerifyDialog}>
                        <ListItemIcon>
                            <VerifyIcon fontSize="small" color="primary" />
                        </ListItemIcon>
                        <ListItemText>قرار توثيق الهوية</ListItemText>
                    </MenuItem>
                )}
                {canSeeDuplicates && (
                    <MenuItem
                        onClick={() => {
                            handleMenuClose();
                            navigate('/clients/duplicates');
                        }}
                    >
                        <ListItemIcon>
                            <CopyAllIcon fontSize="small" color="warning" />
                        </ListItemIcon>
                        <ListItemText>كرار هذا العميل؟</ListItemText>
                    </MenuItem>
                )}
                <MenuItem onClick={handleEditClick}>
                    <ListItemIcon>
                        <EditIcon fontSize="small" />
                    </ListItemIcon>
                    <ListItemText>تعديل البيانات</ListItemText>
                </MenuItem>
                <MenuItem onClick={openDatesDialog}>
                    <ListItemIcon>
                        <EventIcon fontSize="small" color="info" />
                    </ListItemIcon>
                    <ListItemText>تواريخ الاشتراك</ListItemText>
                </MenuItem>
                {isAdmin && (
                    // الجوابُ كلمةُ مرورٍ نصّاً وبابُهُ «Admin» نصّاً، والرمزُ أوسعُ منهُ: للموظفِ قائمةُ صلاحياتٍ لا طريقٌ.
                    <MenuItem onClick={handleViewPassword}>
                        <ListItemIcon><VisibilityIcon fontSize="small" /></ListItemIcon>
                        <ListItemText>عرض كلمة المرور</ListItemText>
                    </MenuItem>
                )}

                <MenuItem onClick={handleRenewClick}>
                    <ListItemIcon>
                        <RenewIcon fontSize="small" color="primary" />
                    </ListItemIcon>
                    <ListItemText>تجديد الاشتراك</ListItemText>
                </MenuItem>

                {canRenew && (
                    <MenuItem onClick={openActivate24}>
                        <ListItemIcon>
                            <ScheduleIcon fontSize="small" color="success" />
                        </ListItemIcon>
                        <ListItemText>تفعيل 24 ساعة</ListItemText>
                    </MenuItem>
                )}

                {canUndoRenewals && (
                    <MenuItem onClick={() => { setUndoRenewalsOpen(true); handleMenuClose(); }}>
                        <ListItemIcon>
                            <UndoRenewIcon fontSize="small" color="warning" />
                        </ListItemIcon>
                        <ListItemText>تراجعٌ عن تجديدٍ</ListItemText>
                    </MenuItem>
                )}

                {canChangeSpeed && (
                    <MenuItem onClick={handleSpeedClick}>
                        <ListItemIcon>
                            <SpeedIcon fontSize="small" color="info" />
                        </ListItemIcon>
                        <ListItemText>تغيير السرعة</ListItemText>
                    </MenuItem>
                )}

                <MenuItem onClick={handleResetPasswordClick}>
                    <ListItemIcon>
                        <PasswordIcon fontSize="small" color="secondary" />
                    </ListItemIcon>
                    <ListItemText>إعادة تعيين كلمة المرور</ListItemText>
                </MenuItem>

                {canLink && (
                    <MenuItem onClick={openLinkDialog}>
                        <ListItemIcon>
                            <LinkIcon fontSize="small" color="success" />
                        </ListItemIcon>
                        <ListItemText>رابط تفعيل للعميل</ListItemText>
                    </MenuItem>
                )}

                <Divider />

                {selectedClient?.status !== 'Active' && (
                    <MenuItem onClick={handleActivateClick}>
                        <ListItemIcon>
                            <ActivateIcon fontSize="small" color="success" />
                        </ListItemIcon>
                        <ListItemText>تفعيل العميل</ListItemText>
                    </MenuItem>
                )}

                {selectedClient?.status === 'Active' && (
                    <MenuItem onClick={handleSuspendClick}>
                        <ListItemIcon>
                            <SuspendIcon fontSize="small" color="warning" />
                        </ListItemIcon>
                        <ListItemText>إيقاف العميل</ListItemText>
                    </MenuItem>
                )}

                <Divider />

                <MenuItem onClick={handleDeleteClick}>
                    <ListItemIcon>
                        <DeleteIcon fontSize="small" color="error" />
                    </ListItemIcon>
                    <ListItemText>حذف</ListItemText>
                </MenuItem>

                <MenuItem onClick={handlePermanentDeleteClick}>
                    <ListItemIcon>
                        <DeleteForeverIcon fontSize="small" color="error" />
                    </ListItemIcon>
                    <ListItemText>حذف نهائي (من RADIUS أيضاً)</ListItemText>
                </MenuItem>
            </Menu>

            {/* ========== قرار توثيق الهوية ========== */}
            <Dialog open={verifyDialogOpen} onClose={() => setVerifyDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>توثيق هوية العميل</DialogTitle>
                <DialogContent>
                    <Typography variant="body2" fontWeight={600} dir="ltr" gutterBottom>
                        {selectedClient?.username}
                    </Typography>
                    <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                        {selectedClient?.fullName} — {selectedClient?.nationalId || 'بلا رقم وطني'} · {selectedClient?.phone || 'بلا هاتف'}
                    </Typography>
                    {selectedClient?.verifiedAt && (
                        <Alert severity="info" sx={{ mb: 2 }}>
                            آخر قرار: {selectedClient.verifiedByName || 'غير معروف'} بتاريخ {formatDate(selectedClient.verifiedAt)}
                            {selectedClient.verificationNote ? ` — ${selectedClient.verificationNote}` : ''}
                        </Alert>
                    )}
                    <Box display="flex" gap={2} flexDirection="column">
                        <FormControl fullWidth size="small">
                            <InputLabel>الحالة</InputLabel>
                            <Select
                                label="الحالة"
                                value={verifyForm.status}
                                onChange={(e) => setVerifyForm((f) => ({ ...f, status: e.target.value }))}
                            >
                                <MenuItem value="verified">موثّق — البطاقة مطابقة</MenuItem>
                                <MenuItem value="rejected">مرفوض — صورة أو بيان غير مطابق</MenuItem>
                                <MenuItem value="unverified">لم يُوثَّق — إلغاء القرار السابق</MenuItem>
                            </Select>
                        </FormControl>
                        <TextField
                            fullWidth size="small" multiline minRows={2} label="ملاحظة القرار"
                            helperText="تُحفظ مع اسم الموثِّق في سجل التدقيق — ماذا رأيت ولماذا؟"
                            value={verifyForm.note}
                            onChange={(e) => setVerifyForm((f) => ({ ...f, note: e.target.value }))}
                        />
                    </Box>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setVerifyDialogOpen(false)} startIcon={<CloseIcon />}>إلغاء</Button>
                    <Button onClick={handleVerifySave} variant="contained" disabled={submitting} startIcon={<VerifyIcon />}>
                        حفظ القرار
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== عرض / تعديل بيانات العميل ========== */}
            <Dialog
                open={editDialogOpen}
                onClose={() => setEditDialogOpen(false)}
                maxWidth="md"
                fullWidth
            >
                <DialogTitle>
                    {detailMode === 'edit' ? 'تعديل بيانات العميل' : 'عرض بيانات العميل'}
                    {editFormData?.username && (
                        <Typography variant="body2" color="text.secondary" component="span" sx={{ mr: 2 }}>
                            {' — '}{editFormData.username}
                        </Typography>
                    )}
                </DialogTitle>
                <DialogContent dividers>
                    {detailLoading ? (
                        <Box display="flex" justifyContent="center" p={4}>
                            <CircularProgress />
                        </Box>
                    ) : (
                        <Box sx={{ direction: 'rtl' }}>
                            {/* حالة سريعة */}
                            <Box display="flex" gap={1} flexWrap="wrap" mb={2}>
                                <Chip
                                    size="small"
                                    label={editFormData.status === 'Active' ? 'نشط' : editFormData.status || '—'}
                                    color={editFormData.status === 'Active' ? 'success' : 'default'}
                                />
                                <Chip
                                    size="small"
                                    label={editFormData.isOnline ? `متصل ${editFormData.onlineIp || ''}` : 'غير متصل'}
                                    color={editFormData.isOnline ? 'success' : 'default'}
                                    variant="outlined"
                                />
                                {editFormData.activeSubscription && (
                                    <Chip
                                        size="small"
                                        label={`الباقة: ${editFormData.activeSubscription.planName || editFormData.activeSubscription.PlanName || '—'} | ينتهي: ${formatDate(editFormData.activeSubscription.endDate || editFormData.activeSubscription.EndDate)}`}
                                        color="info"
                                        variant="outlined"
                                    />
                                )}
                                {editFormData.hasFreeSubscription && (
                                    <Chip size="small" label={`مجاني ${editFormData.freeSpeed || ''}`} color="warning" />
                                )}
                            </Box>

                            {/* أثر التوثيق: القرار ومن أخذه ومتى */}
                            <Paper variant="outlined" sx={{ p: 2, mb: 2 }}>
                                <Box display="flex" alignItems="center" gap={1} flexWrap="wrap">
                                    <Typography variant="subtitle2" fontWeight={700}>توثيق الهوية</Typography>
                                    {getVerifyChip(editFormData as Client)}
                                    {editFormData.verifiedByName && (
                                        <Typography variant="caption" color="text.secondary">
                                            {editFormData.verifiedByName} — {formatDate(editFormData.verifiedAt)}
                                        </Typography>
                                    )}
                                    {editFormData.mergedIntoId && (
                                        <Chip size="small" color="warning" variant="outlined"
                                            label={`شاهد: دُمج في ${editFormData.mergedIntoName || 'العميل ' + editFormData.mergedIntoId}`} />
                                    )}
                                </Box>
                                {editFormData.verificationNote && (
                                    <Typography variant="body2" sx={{ mt: 1 }}>{editFormData.verificationNote}</Typography>
                                )}
                            </Paper>

                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>الحساب</Typography>
                            <Box display="grid" gridTemplateColumns={{ xs: '1fr', sm: '1fr 1fr' }} gap={2} mb={2}>
                                <TextField
                                    fullWidth size="small"
                                    label="اسم المستخدم"
                                    value={editFormData.username || ''}
                                    onChange={(e) => setEditField('username', e.target.value)}
                                    InputProps={{ readOnly: detailMode === 'view' }}
                                    error={detailMode === 'edit' && !String(editFormData.username ?? '').trim()}
                                    helperText={
                                        detailMode === 'edit'
                                            ? 'تغييره ينقل الحساب في RADIUS ويفصل الجلسة الحيّة — حدّثه في جهاز العميل بعد الحفظ'
                                            : undefined
                                    }
                                />
                                {/* الحقلُ للمديرِ وحدَهُ لا للواجهةِ: منفذُ الضبطِ Adminٌ، فحقلٌ
                                    يراهُ الموظفُ ثم يردُّهُ «ممنوعٌ» خانةٌ تُضيّعُ وقتَ الصالة. */}
                                {detailMode === 'edit' && isAdmin ? (
                                    <TextField
                                        fullWidth size="small"
                                        label="كلمة المرور"
                                        type={pwVisible ? 'text' : 'password'}
                                        value={editFormData.newPassword || ''}
                                        autoComplete="new-password"
                                        onChange={(e) => setEditField('newPassword', e.target.value)}
                                        helperText={
                                            (editFormData.newPassword || '').length > 0
                                                ? 'تُحفظُ هذه وتُرسَلُ إلى RADIUS عندَ الضغطِ على «حفظ» — اتركها فارغةً إن لم تُردْ تغييرَها'
                                                : 'فارغةٌ = لا تغيّرْ شيئاً (بين 4 و64 محرفاً)'
                                        }
                                        error={!!editFormData.newPassword && (String(editFormData.newPassword).trim().length < 4 || String(editFormData.newPassword).trim().length > 64)}
                                        InputProps={{
                                            endAdornment: (
                                                <InputAdornment position="end">
                                                    <IconButton
                                                        size="small"
                                                        onClick={() => setPwVisible((v) => !v)}
                                                        aria-label={pwVisible ? 'أخفِ كلمة المرور' : 'أظهر كلمة المرور'}
                                                        edge="end"
                                                    >
                                                        {pwVisible ? <VisibilityOffIcon fontSize="small" /> : <VisibilityIcon fontSize="small" />}
                                                    </IconButton>
                                                </InputAdornment>
                                            ),
                                        }}
                                    />
                                ) : null}
                                <TextField fullWidth size="small" label="الرقم الوطني" value={editFormData.nationalId || ''}
                                    onChange={(e) => setEditField('nationalId', e.target.value)}
                                    InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الحالة" value={editFormData.status || '—'}
                                    InputProps={{ readOnly: true }}
                                    helperText="التفعيل والإيقاف من أزرارهما الخاصة لمزامنة RADIUS" />
                                <TextField fullWidth size="small" select label="حالة الدفع" value={editFormData.paymentStatus || 'Pending'}
                                    onChange={(e) => setEditField('paymentStatus', e.target.value)}
                                    disabled={detailMode === 'view'}>
                                    <MenuItem value="Pending">قيد الانتظار</MenuItem>
                                    <MenuItem value="Paid">مدفوع</MenuItem>
                                    <MenuItem value="Overdue">متأخر</MenuItem>
                                </TextField>
                            </Box>

                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>البيانات الشخصية</Typography>
                            <Box display="grid" gridTemplateColumns={{ xs: '1fr', sm: '1fr 1fr' }} gap={2} mb={2}>
                                <TextField fullWidth size="small" label="الاسم الأول" value={editFormData.firstName || ''}
                                    onChange={(e) => setEditField('firstName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الاسم الأخير" value={editFormData.lastName || ''}
                                    onChange={(e) => setEditField('lastName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الاسم الكامل" value={editFormData.fullName || ''}
                                    onChange={(e) => setEditField('fullName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الاسم الظاهر" value={editFormData.displayName || ''}
                                    onChange={(e) => setEditField('displayName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="اللقب" value={editFormData.title || ''}
                                    onChange={(e) => setEditField('title', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" select label="الجنس" value={editFormData.gender || ''}
                                    onChange={(e) => setEditField('gender', e.target.value)} disabled={detailMode === 'view'}>
                                    <MenuItem value="">—</MenuItem>
                                    <MenuItem value="ذكر">ذكر</MenuItem>
                                    <MenuItem value="أنثى">أنثى</MenuItem>
                                </TextField>
                                <TextField fullWidth size="small" label="اسم الأب" value={editFormData.fatherName || ''}
                                    onChange={(e) => setEditField('fatherName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="اسم الأم" value={editFormData.motherName || ''}
                                    onChange={(e) => setEditField('motherName', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" type="date" label="تاريخ الولادة" value={editFormData.birthDate || ''}
                                    onChange={(e) => setEditField('birthDate', e.target.value)} InputLabelProps={{ shrink: true }}
                                    InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="محل الولادة" value={editFormData.birthPlace || ''}
                                    onChange={(e) => setEditField('birthPlace', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الهاتف" value={editFormData.phone || ''}
                                    onChange={(e) => setEditField('phone', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="هاتف ثانوي" value={editFormData.secondaryPhone || ''}
                                    onChange={(e) => setEditField('secondaryPhone', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="البريد" value={editFormData.email || ''}
                                    onChange={(e) => setEditField('email', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="رقم العقد" value={editFormData.contractNumber || ''}
                                    onChange={(e) => setEditField('contractNumber', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                            </Box>

                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>العنوان</Typography>
                            <Box display="grid" gridTemplateColumns={{ xs: '1fr', sm: '1fr 1fr' }} gap={2} mb={2}>
                                <TextField fullWidth size="small" label="المدينة" value={editFormData.city || ''}
                                    onChange={(e) => setEditField('city', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <FormControl fullWidth size="small">
                                    <InputLabel id="client-branch-label">الفرع</InputLabel>
                                    <Select
                                        labelId="client-branch-label"
                                        label="الفرع"
                                        displayEmpty
                                        disabled={detailMode === 'view'}
                                        value={editFormData.branchId ? String(editFormData.branchId) : ''}
                                        onChange={(e) => setEditField('branchId', e.target.value)}
                                    >
                                        <MenuItem value="">بدون فرع</MenuItem>
                                        {branches.map((b) => (
                                            <MenuItem key={b.id} value={String(b.id)}>
                                                {b.name}{b.city ? ` — ${b.city}` : ''}
                                            </MenuItem>
                                        ))}
                                    </Select>
                                </FormControl>
                                <TextField fullWidth size="small" label="المنطقة" value={editFormData.area || editFormData.apartment || ''}
                                    onChange={(e) => { setEditField('area', e.target.value); setEditField('apartment', e.target.value); }}
                                    InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="الشارع" value={editFormData.street || ''}
                                    onChange={(e) => setEditField('street', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="العنوان الكامل" value={editFormData.address || ''}
                                    onChange={(e) => setEditField('address', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="MAC" value={editFormData.macAddress || ''}
                                    onChange={(e) => setEditField('macAddress', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                                <TextField fullWidth size="small" label="IP" value={editFormData.ipAddress || ''}
                                    onChange={(e) => setEditField('ipAddress', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }} />
                            </Box>

                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>نقطة الاستقبال</Typography>
                            <Box mb={2}>
                                <ReceivePointFields
                                    disabled={detailMode === 'view'}
                                    value={{
                                        receiveType: editFormData.receiveType || '',
                                        dishIp: editFormData.dishIp || '',
                                        distributionPointId: editFormData.distributionPointId || '',
                                        boxNumber: editFormData.boxNumber || '',
                                    }}
                                    onChange={(patch) => setEditFormData((prev: any) => ({ ...prev, ...patch }))}
                                />
                            </Box>

                            <TextField fullWidth size="small" label="ملاحظات" multiline minRows={2} value={editFormData.notes || ''}
                                onChange={(e) => setEditField('notes', e.target.value)} InputProps={{ readOnly: detailMode === 'view' }}
                                sx={{ mb: 2 }} />

                            <Typography variant="subtitle2" fontWeight={700} gutterBottom>صور الهوية والعقد</Typography>
                            <Box display="grid" gridTemplateColumns={{ xs: '1fr', sm: '1fr 1fr' }} gap={2}>
                                {[
                                    ['idFrontImage', 'هوية أمامي'],
                                    ['idBackImage', 'هوية خلفي'],
                                    ['contractFrontImage', 'عقد أمامي'],
                                    ['contractBackImage', 'عقد خلفي'],
                                ].map(([key, label]) => (
                                    <Paper key={key} variant="outlined" sx={{ p: 1, minHeight: 120, textAlign: 'center' }}>
                                        <Typography variant="caption" display="block" mb={0.5}>{label}</Typography>
                                        {editFormData[key] ? (
                                            <Box component="img" src={editFormData[key]} alt={label}
                                                sx={{ maxHeight: 140, maxWidth: '100%', objectFit: 'contain' }} />
                                        ) : (
                                            <Typography variant="body2" color="text.secondary">لا توجد صورة</Typography>
                                        )}
                                        {detailMode === 'edit' && (
                                            <Button size="small" component="label" sx={{ mt: 1 }}>
                                                رفع / استبدال
                                                <input type="file" accept="image/*" hidden onChange={(e) => {
                                                    const file = e.target.files?.[0];
                                                    if (!file) return;
                                                    const reader = new FileReader();
                                                    reader.onload = () => setEditField(key, String(reader.result || ''));
                                                    reader.readAsDataURL(file);
                                                }} />
                                            </Button>
                                        )}
                                    </Paper>
                                ))}
                            </Box>
                        </Box>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setEditDialogOpen(false)} startIcon={<CloseIcon />}>
                        إغلاق
                    </Button>
                    {detailMode === 'view' ? (
                        <Button variant="contained" startIcon={<EditIcon />} onClick={() => setDetailMode('edit')}>
                            تعديل
                        </Button>
                    ) : (
                        <Button onClick={handleSaveEdit} variant="contained" disabled={submitting || detailLoading} startIcon={<SaveIcon />}>
                            {submitting ? <CircularProgress size={20} /> : 'حفظ التعديلات'}
                        </Button>
                    )}
                </DialogActions>
            </Dialog>


            {/* ========== تواريخ الاشتراك: إجراءٌ مستقلٌّ عن بطاقةِ البيانات ========== */}
            <Dialog
                open={datesDialogOpen}
                onClose={() => setDatesDialogOpen(false)}
                maxWidth="sm"
                fullWidth
            >
                <DialogTitle>تواريخ الاشتراك</DialogTitle>
                <DialogContent>
                    <Typography variant="body2" fontWeight={600} dir="ltr" gutterBottom>
                        {selectedClient?.username}
                    </Typography>
                    <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                        {selectedClient?.fullName}
                    </Typography>
                    {!selectedClient?.activeSubscription && (
                        <Alert severity="warning" sx={{ mb: 2 }}>
                            لا اشتراكَ لهذا العميل — أنشئ باقةً له أولاً ثمَّ عدّل تواريخَها.
                        </Alert>
                    )}
                    <Box display="grid" gridTemplateColumns={{ xs: '1fr', sm: '1fr 1fr' }} gap={2}>
                        <TextField
                            fullWidth size="small" type="date" label="تاريخ البداية"
                            InputLabelProps={{ shrink: true }}
                            value={subDates.startDate}
                            onChange={(e) => setSubDates((p) => ({ ...p, startDate: e.target.value }))}
                        />
                        <TextField
                            fullWidth size="small" type="date" label="تاريخ النهاية"
                            InputLabelProps={{ shrink: true }}
                            value={subDates.endDate}
                            onChange={(e) => setSubDates((p) => ({ ...p, endDate: e.target.value }))}
                        />
                    </Box>
                    <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1.5 }}>
                        تاريخُ النهاية يُثبَّتُ على الظهر (12:00). إن مرَّ على الماضي عُلِّق الاشتراكُ وفُصلت الجلسةُ الحيّة،
                        وإن عاد سارياً فُعِّل الحسابُ في RADIUS من جديد.
                    </Typography>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDatesDialogOpen(false)} startIcon={<CloseIcon />}>إلغاء</Button>
                    <Button
                        onClick={handleSaveSubDates}
                        variant="contained"
                        disabled={savingDates || !subDates.startDate || !subDates.endDate || !selectedClient?.activeSubscription}
                        startIcon={<SaveIcon />}
                    >
                        {savingDates ? <CircularProgress size={18} /> : 'حفظ التواريخ'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== تفعيل 24 ساعة ========== */}
            <Dialog
                open={activate24Open}
                onClose={() => setActivate24Open(false)}
                maxWidth="xs"
                fullWidth
            >
                <DialogTitle>تفعيل 24 ساعة</DialogTitle>
                <DialogContent>
                    <Typography sx={{ mb: 1 }}>
                        العميل: <strong>{selectedClient?.fullName}</strong>
                    </Typography>
                    <Typography variant="body2" color="text.secondary">
                        يُضاف يومٌ واحدٌ إلى الاشتراك الآن ويُفعَّل الحسابُ في RADIUS، بلا قبضٍ ولا فاتورة.
                        هذا اليومُ دَينٌ يُخصَمُ من مدّة التجديد المدفوع القادم: كلُّ تفعيلِ 24 ساعةٍ يقصُرُ الدورةَ التالية يوماً واحداً.
                    </Typography>
                    {tempDaysPending > 0 && (
                        <Alert severity="warning" sx={{ mt: 2 }}>
                            أيامٌ مجانيةٌ معلَّقةٌ حالياً: {tempDaysPending}
                            {selectedClient?.activeSubscription?.tempRenewalDays != null
                                ? ` — التجديدُ القادمُ سيمنح ${selectedClient?.activeSubscription?.tempRenewalDays} يوماً بدل مدّة الباقة.`
                                : ' — تُخصَمُ من التجديد القادم.'}
                        </Alert>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setActivate24Open(false)}>إلغاء</Button>
                    <Button
                        onClick={handleActivate24Confirm}
                        variant="contained"
                        color="success"
                        disabled={activate24Loading}
                        startIcon={<ScheduleIcon />}
                    >
                        {activate24Loading ? <CircularProgress size={18} /> : 'تفعيل 24 ساعة'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== إسناد مركز لمجموعة مختارة ========== */}
            <Dialog
                open={bulkBranchOpen}
                onClose={() => setBulkBranchOpen(false)}
                maxWidth="xs"
                fullWidth
            >
                <DialogTitle>إسناد مركز للمجموعة</DialogTitle>
                <DialogContent>
                    <Typography variant="body2" sx={{ mb: 2 }}>
                        سيُنسب {selectedIds.length} عميلاً إلى المركز المختار.
                    </Typography>
                    <FormControl fullWidth size="small">
                        <InputLabel>المركز</InputLabel>
                        <Select
                            label="المركز"
                            value={bulkBranchId}
                            onChange={(e) => setBulkBranchId(e.target.value)}
                        >
                            <MenuItem value="">— بلا مركز —</MenuItem>
                            {branches.map((b) => (
                                <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>
                            ))}
                        </Select>
                    </FormControl>
                    {bulkBranchId === '' && (
                        <Alert severity="info" sx={{ mt: 2 }}>
                            «بلا مركز» تسحبُ المركزَ من المحدَّدين، فلا يراهم موظّفو المراكز وتُرحَّل فوترتُهم للصندوق المشترك.
                        </Alert>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setBulkBranchOpen(false)}>إلغاء</Button>
                    <Button
                        onClick={handleBulkBranchConfirm}
                        variant="contained"
                        disabled={submitting}
                        startIcon={<MoveIcon />}
                    >
                        {submitting ? <CircularProgress size={18} /> : 'إسناد'}
                    </Button>
                </DialogActions>
            </Dialog>

{/* ========== Renew Dialog ========== */}
            <Dialog
                open={renewDialogOpen}
                onClose={() => setRenewDialogOpen(false)}
                fullWidth
                maxWidth="sm"
            >
                <DialogTitle>تجديد الاشتراك</DialogTitle>
                <DialogContent>
                    <Typography>
                        تجديد اشتراك العميل{' '}
                        <strong>{selectedClient?.fullName}</strong>
                    </Typography>
                    <Typography variant="body2" color="text.secondary" sx={{ mt: 1, mb: 2 }}>
                        اختر الباقة (السرعة) وجيبَ القبض. سيتم التمديد حتى الساعة 12 ظهراً في يوم الانتهاء،
                        ويُضاف ثمنُ الباقة ليراتِها إلى الصندوق الذي تسمّيه.
                    </Typography>
                    <FormControl fullWidth>
                        <InputLabel>الباقة / السرعة</InputLabel>
                        <Select
                            label="الباقة / السرعة"
                            value={renewPlanId}
                            onChange={(e) => setRenewPlanId(e.target.value === '' ? '' : Number(e.target.value))}
                        >
                            {plans.map((plan) => (
                                <MenuItem key={plan.id} value={plan.id}>
                                    {plan.name} — {plan.speed} — {lira(plan.price)}
                                    {plan.durationDays ? ` — ${plan.durationDays} يوم` : ''}
                                </MenuItem>
                            ))}
                        </Select>
                    </FormControl>
                    <Grid container spacing={2} sx={{ mt: 0.5 }}>
                        <Grid item xs={6}>
                            <TextField fullWidth select size="small" label="صندوق القبض" value={renewPay.cashBoxId}
                                onChange={(e) => setRenewPay({ ...renewPay, cashBoxId: e.target.value })}>
                                <MenuItem value="">— يُختار بجيبِ العملة —</MenuItem>
                                {cashBoxes.map((b) => (
                                    <MenuItem key={b.id} value={String(b.id)}>{b.name} — {currencySymbol(boxCurrency(b))}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={6}>
                            <TextField fullWidth select size="small" label="تسوية بـ" value={renewSettleCur}
                                disabled={!!renewSelectedBox}
                                onChange={(e) => setRenewPay({ ...renewPay, settlementCurrency: e.target.value, settlementRate: '' })}
                                helperText={renewSelectedBox
                                    ? 'عملةُ الصندوق المختار'
                                    : 'اترك الصندوق ليُختار جيبُ هذه العملة'}>
                                {settleChoices(renewSettleCur).map((c) => <MenuItem key={c.value} value={c.value}>{c.label}</MenuItem>)}
                            </TextField>
                        </Grid>
                        {isForeign(renewSettleCur) && (
                            <Grid item xs={6}>
                                <TextField fullWidth size="small" type="number" label="سعر التسوية"
                                    value={renewPay.settlementRate}
                                    disabled={!maySetRate}
                                    onChange={(e) => setRenewPay({ ...renewPay, settlementRate: e.target.value })}
                                    placeholder={renewSettleRate ? String(renewSettleRate) : ''}
                                    helperText={maySetRate
                                      ? (renewSettleRate ? 'من آخر سعرٍ مسجَّل' : 'لا سعرٌ مسجَّل — أدخله وإلا رُفض التجديد')
                                      : (renewSettleRate ? BOOKED_RATE_HINT : MISSING_BOOKED_RATE_HINT)} />
                            </Grid>
                        )}
                    </Grid>
                    {renewPlan && Number(renewPlan.price) > 0 && (
                        <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                            {`يُدفع ${lira(renewPlan.price)} في الفاتورة والدفعة،`}
                            {isForeign(renewSettleCur)
                                ? `وتُقبَض قيمتُها في جيبٍ بـ${currencySymbol(renewSettleCur)} بسعرِ يومِها.`
                                : 'وهي الليرةُ نفسها التي تدخل الصندوق.'}
                        </Typography>
                    )}
                    {tempDaysPending > 0 && (
                        <Alert severity="warning" sx={{ mt: 2 }}>
                            لهذا العميل {tempDaysPending} يوماً من «تفعيل 24 ساعة» معلَّقة —
                            {renewPlan
                                ? ` ستُخصَم من الباقة المختارة فيُضاف ${renewDaysAfterDebt} يوماً بدل ${renewPlanDays}.`
                                : ' تُخصَم من مدّة الباقة المختارة عند التجديد.'}
                        </Alert>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setRenewDialogOpen(false)}>
                        إلغاء
                    </Button>
                    <Button
                        onClick={handleRenewConfirm}
                        variant="contained"
                        color="primary"
                        disabled={submitting || !renewPlanId}
                    >
                        {submitting ? (
                            <CircularProgress size={20} />
                        ) : (
                                'تأكيد التجديد'
                            )}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== تراجعٌ عن تجديدٍ بالخطأِ ========== */}
            <UndoRenewalDialog
                open={undoRenewalsOpen}
                clientId={selectedClient?.id ?? null}
                clientName={selectedClient?.fullName ?? selectedClient?.username}
                onClose={() => setUndoRenewalsOpen(false)}
                onUndone={fetchClients}
            />

            {/* ========== Speed Dialog ========== */}
            <Dialog
                open={speedDialogOpen}
                onClose={() => setSpeedDialogOpen(false)}
                maxWidth="xs"
                fullWidth
            >
                <DialogTitle>تغيير سرعة العميل</DialogTitle>
                <DialogContent>
                    <Typography sx={{ mb: 2 }}>
                        العميل: <strong>{selectedClient?.fullName}</strong>
                    </Typography>
                    <TextField
                        fullWidth
                        select
                        label="الباقة / السرعة"
                        value={speedPlanId}
                        onChange={(e) => setSpeedPlanId(e.target.value === '' ? '' : Number(e.target.value))}
                    >
                        <MenuItem value="">— اخترِ الباقةَ —</MenuItem>
                        {plans.map((plan) => (
                            <MenuItem key={plan.id} value={plan.id}>
                                {plan.name} — {plan.speed}
                            </MenuItem>
                        ))}
                    </TextField>
                    <Typography variant="caption" color="text.secondary" sx={{ mt: 1, display: 'block' }}>
                        السرعةُ باقةٌ مسجَّلةٌ لا رقمٌ حرٌّ: تُكتبُ الباقةُ في بطاقةِ العميلِ وفي سقفِ
                        RADIUS معاً، ويبقَى تاريخُ الانتهاءِ كما هو. تُفصلُ الجلسةُ الحيّةُ لتُطبَّقَ.
                    </Typography>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setSpeedDialogOpen(false)}>
                        إلغاء
                    </Button>
                    <Button
                        onClick={handleSpeedConfirm}
                        variant="contained"
                        color="info"
                        disabled={submitting || !speedPlanId}
                    >
                        {submitting ? (
                            <CircularProgress size={20} />
                        ) : (
                                'حفظ السرعة'
                            )}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== Reset Password Dialog ========== */}
            <Dialog
                open={resetPasswordDialogOpen}
                onClose={() => {
                    setResetPasswordDialogOpen(false);
                    setGeneratedPassword(null);
                }}
                maxWidth="sm"
                fullWidth
            >
                <DialogTitle>إعادة تعيين كلمة المرور</DialogTitle>
                <DialogContent>
                    {!generatedPassword ? (
                        <Typography>
                            سيتم إنشاء كلمة مرور جديدة للعميل{' '}
                            <strong>{selectedClient?.fullName}</strong> وتحديثها
                            في RADIUS. هل تريد المتابعة؟
                        </Typography>
                    ) : (
                            <Alert severity="success" sx={{ mt: 1 }}>
                                <Typography variant="body1">
                                    <strong>اسم المستخدم:</strong>{' '}
                                    {selectedClient?.username}
                                </Typography>
                                <Typography variant="body1" sx={{ mt: 1 }}>
                                    <strong>كلمة المرور الجديدة:</strong>{' '}
                                    <Box
                                        component="span"
                                        sx={{
                                            fontFamily: 'monospace',
                                            fontSize: '1.3rem',
                                            fontWeight: 'bold',
                                            letterSpacing: 1,
                                        }}
                                    >
                                        {generatedPassword}
                                    </Box>
                                </Typography>
                                <Typography
                                    variant="caption"
                                    color="text.secondary"
                                    sx={{ mt: 1.5, display: 'block' }}
                                >
                                    انسخ كلمة المرور الآن، لن تظهر مرة أخرى.
                            </Typography>
                            </Alert>
                        )}
                </DialogContent>
                <DialogActions>
                    <Button
                        onClick={() => {
                            setResetPasswordDialogOpen(false);
                            setGeneratedPassword(null);
                        }}
                    >
                        إغلاق
                    </Button>
                    {!generatedPassword && (
                        <Button
                            onClick={handleResetPasswordConfirm}
                            variant="contained"
                            color="secondary"
                            disabled={submitting}
                        >
                            {submitting ? (
                                <CircularProgress size={20} />
                            ) : (
                                    'إعادة التعيين'
                                )}
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* ========== Activation Link Dialog ========== */}
            <Dialog
                open={linkDialogOpen}
                onClose={() => setLinkDialogOpen(false)}
                maxWidth="sm"
                fullWidth
            >
                <DialogTitle>رابط تفعيل للحساب</DialogTitle>
                <DialogContent dividers>
                    <Typography variant="body2" fontWeight={700} gutterBottom>
                        {selectedClient?.fullName}
                    </Typography>
                    <Typography variant="body2" color="text.secondary" dir="ltr" sx={{ textAlign: 'right', mb: 1.5 }}>
                        {selectedClient?.username}
                    </Typography>

                    {!linkResult ? (
                        <>
                            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                                الرابط يفتح صفحة يضع فيها العميل كلمته بنفسه، ثم يمضي بعد استخدامه —
                                فلا تُرسل كلمة مرور نصّية عبر الموزّع أو الواتساب.
                            </Typography>
                            <Grid container spacing={2}>
                                <Grid item xs={12} sm={5}>
                                    <FormControl fullWidth size="small">
                                        <InputLabel>مدة الصلاحية</InputLabel>
                                        <Select
                                            label="مدة الصلاحية"
                                            value={linkForm.hours}
                                            onChange={(e) => setLinkForm((f) => ({ ...f, hours: Number(e.target.value) }))}
                                        >
                                            <MenuItem value={24}>يوم واحد</MenuItem>
                                            <MenuItem value={72}>ثلاثة أيام</MenuItem>
                                            <MenuItem value={168}>أسبوع</MenuItem>
                                            <MenuItem value={336}>أسبوعان</MenuItem>
                                        </Select>
                                    </FormControl>
                                </Grid>
                                <Grid item xs={12} sm={7}>
                                    <TextField
                                        fullWidth size="small" label="ملاحظة (اختياري)"
                                        placeholder="أُرسل إلى 0996…"
                                        value={linkForm.notes}
                                        onChange={(e) => setLinkForm((f) => ({ ...f, notes: e.target.value }))}
                                    />
                                </Grid>
                            </Grid>
                            {selectedClient?.status !== 'Active' && (
                                <Alert severity="warning" sx={{ mt: 2 }}>
                                    الحساب غير نشط — فعّله أولاً، وإلا رُفض إصدار الرابط.
                                </Alert>
                            )}
                        </>
                    ) : (
                        <>
                            <Alert severity="success" sx={{ mb: 2 }}>
                                الرابط جاهز — صلاحيته حتى{' '}
                                {new Date(linkResult.expiresAt).toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' })}.
                                يُستهلك بأول تفعيل ناجح.
                            </Alert>
                            <TextField
                                fullWidth
                                multiline
                                minRows={2}
                                size="small"
                                autoFocus
                                value={linkResult.url}
                                onFocus={(e) => e.target.select()}
                                inputProps={{ readOnly: true }}
                                InputProps={{ sx: { direction: 'ltr', fontFamily: 'monospace', fontSize: '.82rem' } }}
                            />
                            <Button sx={{ mt: 1.5 }} variant="outlined" startIcon={<CopyIcon />} onClick={copyLink}>
                                نسخ الرابط
                            </Button>
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setLinkDialogOpen(false)} startIcon={<CloseIcon />}>إغلاق</Button>
                    <Box sx={{ flexGrow: 1 }} />
                    {!linkResult ? (
                        <Button onClick={handleCreateLink} variant="contained" disabled={submitting}>
                            {submitting ? <CircularProgress size={20} /> : 'إصدار الرابط'}
                        </Button>
                    ) : (
                        <Button onClick={() => setLinkResult(null)} variant="outlined">
                            رابط جديد لهذا الحساب
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* ========== Suspend Dialog ========== */}
            <Dialog
                open={suspendDialogOpen}
                onClose={() => setSuspendDialogOpen(false)}
            >
                <DialogTitle>تأكيد إيقاف العميل</DialogTitle>
                <DialogContent>
                    هل تريد إيقاف العميل{' '}
                    <strong>{selectedClient?.fullName}</strong>؟
                    <br />
                    سيتم تعطيله في RADIUS ولن يتمكن من الاتصال.
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setSuspendDialogOpen(false)}>
                        إلغاء
                    </Button>
                    <Button
                        onClick={handleSuspendConfirm}
                        color="warning"
                        variant="contained"
                        disabled={submitting}
                    >
                        {submitting ? <CircularProgress size={20} /> : 'إيقاف'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== Activate Dialog ========== */}
            <Dialog
                open={activateDialogOpen}
                onClose={() => setActivateDialogOpen(false)}
            >
                <DialogTitle>تأكيد تفعيل العميل</DialogTitle>
                <DialogContent>
                    هل تريد تفعيل العميل{' '}
                    <strong>{selectedClient?.fullName}</strong>؟
                    <br />
                    يجب أن يكون لديه اشتراك نشط.
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setActivateDialogOpen(false)}>
                        إلغاء
                    </Button>
                    <Button
                        onClick={handleActivateConfirm}
                        color="success"
                        variant="contained"
                        disabled={submitting}
                    >
                        {submitting ? <CircularProgress size={20} /> : 'تفعيل'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== Delete Dialog ========== */}
            <Dialog
                open={deleteDialogOpen}
                onClose={() => setDeleteDialogOpen(false)}
            >
                <DialogTitle>تأكيد الحذف</DialogTitle>
                <DialogContent>
                    {error && (
                        <Alert severity="error" sx={{ mb: 2 }}>
                            {error}
                        </Alert>
                    )}
                    هل تريد حذف العميل{' '}
                    <strong>{selectedClient?.fullName}</strong>؟
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDeleteDialogOpen(false)}>
                        إلغاء
                    </Button>
                    <Button
                        onClick={handleDeleteConfirm}
                        color="error"
                        variant="contained"
                        disabled={submitting}
                    >
                        {submitting ? <CircularProgress size={20} /> : 'حذف'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ========== Permanent Delete Dialog ========== */}
            <Dialog
                open={permanentDeleteDialogOpen}
                onClose={() => setPermanentDeleteDialogOpen(false)}
            >
                <DialogTitle sx={{ color: 'error.main' }}>
                    حذف نهائي
                </DialogTitle>
                <DialogContent>
                    <Alert severity="error" sx={{ mb: 2 }}>
                        هذا الإجراء لا يمكن التراجع عنه!
                    </Alert>
                    سيتم حذف العميل{' '}
                    <strong>{selectedClient?.fullName}</strong> نهائياً من:
                    <ul>
                        <li>قاعدة بيانات النظام</li>
                        <li>خادم RADIUS</li>
                        <li>كل الاشتراكات والفواتير والمدفوعات المرتبطة</li>
                    </ul>
                </DialogContent>
                <DialogActions>
                    <Button
                        onClick={() => setPermanentDeleteDialogOpen(false)}
                    >
                        إلغاء
                    </Button>
                    <Button
                        onClick={handlePermanentDeleteConfirm}
                        color="error"
                        variant="contained"
                        disabled={submitting}
                    >
                        {submitting ? (
                            <CircularProgress size={20} />
                        ) : (
                                'حذف نهائي'
                            )}
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}